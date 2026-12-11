using System.Diagnostics;
using System.Security.Cryptography;
using Amazon;
using Amazon.KeyManagementService;
using Amazon.KeyManagementService.Model;
using Neo.Cryptography;
using Neo.Cryptography.ECC;
using Neo.Extensions.VM;
using Neo.L2.Telemetry;
using Neo.Network.P2P;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.VM;
using ECCurve = Neo.Cryptography.ECC.ECCurve;
using ECPoint = Neo.Cryptography.ECC.ECPoint;

namespace Neo.L2.Settlement.Rpc;

/// <summary>
/// AWS Cloud KMS transaction signer for production secp256r1 custody workflows.
/// </summary>
/// <remarks>
/// See doc.md §14.2. Uses <c>ECC_NIST_P256</c> (<c>secp256r1</c>) via AWS KMS
/// <c>SigningAlgorithmSpec.ECDSA_SHA_256</c> over <c>SHA256(transaction.GetSignData(network))</c>,
/// converts ASN.1 DER signatures to 64-byte IEEE P1363 <c>(r || s)</c>, verifies locally against the
/// resolved KMS public key, and emits a standard single-sig Neo witness (<c>PUSHDATA1(sig64)</c>).
/// Excluded from default offline builds until <c>AWSSDK.KeyManagementService</c> is provisioned.
/// </remarks>
public sealed class AwsKmsTransactionSigner : INeoTransactionSigner, IDisposable
{
    private readonly IAmazonKeyManagementService _kmsClient;
    private readonly string _keyId;
    private readonly bool _ownsKmsClient;
    private readonly UInt160 _account;
    private readonly ECPoint _publicKey;
    private readonly WitnessScope _scope;
    private readonly IL2Metrics _metrics;
    private int _disposed;

    /// <summary>Environment variable for AWS region configuration.</summary>
    public const string DefaultRegionEnvironmentVariable = "AWS_REGION";

    /// <summary>Construct using default AWS credential chain.</summary>
    public AwsKmsTransactionSigner(
        string keyId,
        RegionEndpoint? region = null,
        WitnessScope scope = WitnessScope.CalledByEntry,
        IL2Metrics? metrics = null)
        : this(
            new AmazonKeyManagementServiceClient(region ?? ReadRegionFromEnvironment()),
            keyId,
            scope,
            ownsKmsClient: true,
            metrics)
    {
    }

    /// <summary>Construct with a caller-provided KMS client instance.</summary>
    public AwsKmsTransactionSigner(
        IAmazonKeyManagementService kmsClient,
        string keyId,
        WitnessScope scope = WitnessScope.CalledByEntry,
        bool ownsKmsClient = false,
        IL2Metrics? metrics = null)
    {
        ArgumentNullException.ThrowIfNull(kmsClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);

        _kmsClient = kmsClient;
        _keyId = keyId;
        _ownsKmsClient = ownsKmsClient;
        _scope = scope;
        _metrics = metrics ?? NoOpMetrics.Instance;

        _publicKey = ResolvePublicKeyAsync(CancellationToken.None).GetAwaiter().GetResult();
        _account = Contract.CreateSignatureRedeemScript(_publicKey).ToScriptHash();
    }

    private static RegionEndpoint ReadRegionFromEnvironment()
    {
        var region = Environment.GetEnvironmentVariable(DefaultRegionEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(region))
        {
            try { return RegionEndpoint.GetBySystemName(region); }
            catch (ArgumentException) { }
        }
        return RegionEndpoint.USEast1;
    }

    private async ValueTask<ECPoint> ResolvePublicKeyAsync(CancellationToken cancellationToken)
    {
        var request = new GetPublicKeyRequest { KeyId = _keyId };
        var response = await _kmsClient.GetPublicKeyAsync(request, cancellationToken).ConfigureAwait(false);
        var spki = response.PublicKey?.ToArray()
            ?? throw new InvalidOperationException("AWS KMS returned an empty public key");

        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(spki, out _);
        var parameters = ecdsa.ExportParameters(includePrivateParameters: false);
        var x = parameters.Q.X ?? throw new InvalidOperationException("Missing EC X coordinate");
        var y = parameters.Q.Y ?? throw new InvalidOperationException("Missing EC Y coordinate");
        if (x.Length != 32 || y.Length != 32)
            throw new InvalidOperationException("AWS KMS key is not a 256-bit NIST P-256 key");

        var uncompressed = new byte[65];
        uncompressed[0] = 0x04;
        x.CopyTo(uncompressed, 1);
        y.CopyTo(uncompressed, 33);
        var point = ECPoint.DecodePoint(uncompressed, ECCurve.Secp256r1);
        if (point.IsInfinity)
            throw new InvalidOperationException("AWS KMS resolved an infinity EC point");
        _metrics.SafeIncrementCounter(MetricNames.KeyResolutionCount, 1, ("signer_type", "aws_kms"));
        return point;
    }

    /// <inheritdoc />
    public UInt160 Account => _account;

    /// <inheritdoc />
    public WitnessScope Scope => _scope;

    /// <inheritdoc />
    public Witness CreatePlaceholderWitness()
    {
        ThrowIfDisposed();
        return new Witness
        {
            InvocationScript = Array.Empty<byte>(),
            VerificationScript = Contract.CreateSignatureRedeemScript(_publicKey),
        };
    }

    /// <inheritdoc />
    public async ValueTask<Witness> SignAsync(
        Transaction transaction,
        uint network,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(transaction);
        cancellationToken.ThrowIfCancellationRequested();

        var sw = Stopwatch.StartNew();
        try
        {
            var signData = transaction.GetSignData(network);
            var digest = SHA256.HashData(signData);
            using var digestStream = new MemoryStream(digest, writable: false);
            var request = new SignRequest
            {
                KeyId = _keyId,
                MessageType = MessageType.DIGEST,
                Message = digestStream,
                SigningAlgorithm = SigningAlgorithmSpec.ECDSA_SHA_256,
            };

            var response = await _kmsClient.SignAsync(request, cancellationToken).ConfigureAwait(false);
            var derSig = response.Signature?.ToArray()
                ?? throw new InvalidOperationException("AWS KMS returned null signature");
            var p1363Sig = DerToP1363(derSig);

            if (!Crypto.VerifySignature(signData, p1363Sig, _publicKey))
                throw new InvalidOperationException(
                    "AWS KMS signature failed local verification against resolved public key");

            using var builder = new ScriptBuilder();
            builder.EmitPush(p1363Sig);
            _metrics.SafeIncrementCounter(MetricNames.SignSuccess, 1, ("signer_type", "aws_kms"));
            _metrics.SafeRecordHistogram(MetricNames.SignLatencyMs, sw.Elapsed.TotalMilliseconds, ("signer_type", "aws_kms"));

            return new Witness
            {
                InvocationScript = builder.ToArray(),
                VerificationScript = Contract.CreateSignatureRedeemScript(_publicKey),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _metrics.SafeIncrementCounter(MetricNames.SignFailures, 1, ("signer_type", "aws_kms"), ("error_type", ex.GetType().Name));
            Log.Error("AWS KMS signing failed", ex, ("keyId", _keyId));
            throw;
        }
    }

    private static byte[] DerToP1363(ReadOnlySpan<byte> der)
    {
        var reader = new System.Formats.Asn1.AsnReader(der.ToArray(), System.Formats.Asn1.AsnEncodingRules.DER);
        var seq = reader.ReadSequence();
        reader.ThrowIfNotEmpty();
        var r = seq.ReadIntegerBytes().Span;
        var s = seq.ReadIntegerBytes().Span;
        seq.ThrowIfNotEmpty();

        var sig64 = new byte[64];
        CopyPositiveInt256(r, sig64.AsSpan(0, 32));
        CopyPositiveInt256(s, sig64.AsSpan(32, 32));
        return sig64;
    }

    private static void CopyPositiveInt256(ReadOnlySpan<byte> bigEndian, Span<byte> dst32)
    {
        if (bigEndian.Length > 0 && bigEndian[0] == 0x00)
            bigEndian = bigEndian[1..];
        if (bigEndian.Length == 0 || bigEndian.Length > 32)
            throw new InvalidOperationException("Invalid ECDSA scalar length in DER signature");
        bigEndian.CopyTo(dst32[(32 - bigEndian.Length)..]);
    }

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_ownsKmsClient && _kmsClient is IDisposable disposable)
            disposable.Dispose();
    }
}
