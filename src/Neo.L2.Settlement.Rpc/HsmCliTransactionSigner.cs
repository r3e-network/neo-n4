using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace Neo.L2.Settlement.Rpc;

/// <summary>
/// Command-line HSM transaction signer for external hardware security modules.
/// </summary>
/// <remarks>
/// See doc.md §14.2. Communicates over stdin/stdout JSON without a shell, using
/// explicit <see cref="ProcessStartInfo.ArgumentList"/> entries, bounded concurrent stdout/stderr
/// reads, whole-process-tree timeout termination, Neo <c>GetSignData</c> payload signing, and
/// pre-return ECDSA signature verification against the configured secp256r1 public key.
/// </remarks>
public sealed class HsmCliTransactionSigner : INeoTransactionSigner, IDisposable
{
    /// <summary>Environment variable for HSM command path.</summary>
    public const string HsmCommandEnvVar = "NEO_N4_HSM_COMMAND";

    /// <summary>Environment variable for HSM output directory.</summary>
    public const string HsmOutputDirEnvVar = "NEO_N4_HSM_OUTPUT_DIR";

    /// <summary>Default command execution timeout (5 seconds).</summary>
    public static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Maximum allowed stdout/stderr bytes read from the child HSM process.</summary>
    public const int MaxOutputBytes = 64 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly ProcessStartInfo? _processStartInfo;
    private readonly Func<Process>? _processFactory;
    private readonly byte[]? _expectedCommandSha256;
    private readonly UInt160 _account;
    private readonly byte[] _publicKeyBytes;
    private readonly ECPoint _publicKey;
    private readonly WitnessScope _scope;
    private readonly TimeSpan _commandTimeout;
    private readonly IL2Metrics _metrics;
    private int _disposed;

    /// <summary>Construct with an HSM executable path and discrete argument list.</summary>
    public HsmCliTransactionSigner(
        string hsmCommand,
        IReadOnlyList<string>? args,
        byte[] publicKeyBytes,
        WitnessScope scope = WitnessScope.CalledByEntry,
        TimeSpan? commandTimeout = null,
        ReadOnlyMemory<byte> expectedCommandSha256 = default,
        IL2Metrics? metrics = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hsmCommand);
        ValidatePublicKey(publicKeyBytes, out _publicKeyBytes, out _publicKey);
        var timeout = ValidateTimeout(commandTimeout);

        if (!expectedCommandSha256.IsEmpty)
        {
            if (expectedCommandSha256.Length != SHA256.HashSizeInBytes
                || expectedCommandSha256.Span.SequenceEqual(stackalloc byte[SHA256.HashSizeInBytes]))
            {
                throw new ArgumentException(
                    "expectedCommandSha256 must be a non-zero 32-byte SHA-256 digest",
                    nameof(expectedCommandSha256));
            }
            _expectedCommandSha256 = expectedCommandSha256.ToArray();
        }

        var psi = new ProcessStartInfo
        {
            FileName = hsmCommand,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Environment.CurrentDirectory,
        };
        if (args is not null)
        {
            foreach (var arg in args)
            {
                if (arg is null)
                    throw new ArgumentException("HSM arguments must not contain null elements", nameof(args));
                psi.ArgumentList.Add(arg);
            }
        }

        _processStartInfo = psi;
        _account = Contract.CreateSignatureRedeemScript(_publicKey).ToScriptHash();
        _scope = scope;
        _commandTimeout = timeout;
        _metrics = metrics ?? NoOpMetrics.Instance;
    }

    /// <summary>Construct with a custom process factory (primarily for tests/custom hosts).</summary>
    public HsmCliTransactionSigner(
        Func<Process> processFactory,
        byte[] publicKeyBytes,
        WitnessScope scope = WitnessScope.CalledByEntry,
        TimeSpan? commandTimeout = null,
        IL2Metrics? metrics = null)
    {
        ArgumentNullException.ThrowIfNull(processFactory);
        ValidatePublicKey(publicKeyBytes, out _publicKeyBytes, out _publicKey);
        _processFactory = processFactory;
        _account = Contract.CreateSignatureRedeemScript(_publicKey).ToScriptHash();
        _scope = scope;
        _commandTimeout = ValidateTimeout(commandTimeout);
        _metrics = metrics ?? NoOpMetrics.Instance;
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
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_commandTimeout);

        try
        {
            var signData = transaction.GetSignData(network);
            var requestJson = BuildSigningRequest(signData, network);
            using var process = StartProcess();

            try
            {
                var stdoutTask = ReadBoundedAsync(process.StandardOutput, MaxOutputBytes, timeoutCts.Token);
                var stderrTask = ReadBoundedAsync(process.StandardError, MaxOutputBytes, timeoutCts.Token);

                await process.StandardInput.WriteLineAsync(requestJson.AsMemory(), timeoutCts.Token)
                    .ConfigureAwait(false);
                await process.StandardInput.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
                process.StandardInput.Close();

                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                var stdout = await stdoutTask.ConfigureAwait(false);
                var stderr = await stderrTask.ConfigureAwait(false);

                if (process.ExitCode != 0)
                    throw new InvalidOperationException(
                        $"HSM process exited with code {process.ExitCode}: {stderr.Trim()}");

                var response = ParseSigningResponse(stdout);
                if (!response.Success)
                    throw new InvalidOperationException(
                        string.IsNullOrWhiteSpace(response.Error) ? "HSM signing failed" : response.Error);
                if (string.IsNullOrWhiteSpace(response.Signature))
                    throw new InvalidOperationException("HSM response omitted signature");

                byte[] sig64;
                try
                {
                    sig64 = Convert.FromBase64String(response.Signature);
                }
                catch (FormatException ex)
                {
                    throw new InvalidOperationException("HSM signature is not valid base64", ex);
                }
                if (sig64.Length != 64)
                    throw new InvalidOperationException(
                        $"HSM signature length {sig64.Length} != 64");
                if (!Crypto.VerifySignature(signData, sig64, _publicKey))
                    throw new InvalidOperationException(
                        "HSM returned signature failed local verification against configured public key");

                using var builder = new ScriptBuilder();
                builder.EmitPush(sig64);
                var witness = new Witness
                {
                    InvocationScript = builder.ToArray(),
                    VerificationScript = Contract.CreateSignatureRedeemScript(_publicKey),
                };

                _metrics.SafeIncrementCounter(MetricNames.SignSuccess, 1, ("signer_type", "hsm_cli"));
                _metrics.SafeRecordHistogram(MetricNames.SignLatencyMs, sw.Elapsed.TotalMilliseconds, ("signer_type", "hsm_cli"));
                return witness;
            }
            catch
            {
                TryKillProcessTree(process);
                throw;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _metrics.SafeIncrementCounter(MetricNames.SignFailures, 1, ("signer_type", "hsm_cli"), ("error_type", nameof(TimeoutException)));
            throw new TimeoutException($"HSM signing timed out after {_commandTimeout.TotalMilliseconds}ms");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _metrics.SafeIncrementCounter(MetricNames.SignFailures, 1, ("signer_type", "hsm_cli"), ("error_type", ex.GetType().Name));
            Log.Error("HSM CLI signing failed", ex, ("account", _account.ToString()));
            throw;
        }
    }

    internal static string BuildSigningRequest(byte[] signData, uint network)
    {
        ArgumentNullException.ThrowIfNull(signData);
        var request = new SigningRequest
        {
            SignData = Convert.ToBase64String(signData),
            Network = network,
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        };
        return JsonSerializer.Serialize(request, JsonOptions);
    }

    internal static SigningResponse ParseSigningResponse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<SigningResponse>(json, JsonOptions)
                ?? throw new JsonException("Failed to deserialize HSM response");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Invalid HSM response format: {ex.Message}", ex);
        }
    }

    private Process StartProcess()
    {
        if (_processFactory is not null)
        {
            var created = _processFactory()
                ?? throw new InvalidOperationException("HSM process factory returned null");
            if (!created.StartInfo.RedirectStandardInput
                || !created.StartInfo.RedirectStandardOutput
                || !created.StartInfo.RedirectStandardError)
            {
                try { created.Dispose(); } catch { }
                throw new InvalidOperationException("HSM factory process must redirect stdio");
            }
            if (!created.Start())
            {
                created.Dispose();
                throw new InvalidOperationException("Failed to start factory HSM process");
            }
            return created;
        }

        if (_expectedCommandSha256 is not null)
            VerifyCommandPin(_processStartInfo!.FileName, _expectedCommandSha256);

        var process = new Process { StartInfo = _processStartInfo! };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException($"Failed to start HSM process '{_processStartInfo!.FileName}'");
        }
        return process;
    }

    private static void VerifyCommandPin(string path, byte[] expectedSha256)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new FileNotFoundException("Pinned HSM executable does not exist", full);
        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Pinned HSM executable must not be a symlink or reparse point");
        using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
        var actual = SHA256.HashData(fs);
        if (!actual.AsSpan().SequenceEqual(expectedSha256))
            throw new InvalidDataException("HSM executable SHA-256 does not match pinned digest");
    }

    private static async Task<string> ReadBoundedAsync(
        StreamReader reader,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        var charBuf = ArrayPool<char>.Shared.Rent(4096);
        var totalBytes = 0;
        try
        {
            while (true)
            {
                var read = await reader.ReadAsync(charBuf.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                totalBytes += Encoding.UTF8.GetByteCount(charBuf.AsSpan(0, read));
                if (totalBytes > maxBytes)
                    throw new InvalidOperationException($"HSM process output exceeded {maxBytes} bytes");
                sb.Append(charBuf, 0, read);
            }
            return sb.ToString();
        }
        finally
        {
            ArrayPool<char>.Shared.Return(charBuf);
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch { }
    }

    private static void ValidatePublicKey(
        byte[] publicKeyBytes,
        out byte[] copy,
        out ECPoint point)
    {
        ArgumentNullException.ThrowIfNull(publicKeyBytes);
        if (publicKeyBytes.Length == 0)
            throw new ArgumentException("publicKeyBytes must not be empty", nameof(publicKeyBytes));
        try
        {
            point = ECPoint.DecodePoint(publicKeyBytes, ECCurve.Secp256r1);
        }
        catch (Exception ex)
        {
            throw new ArgumentException($"Invalid secp256r1 public key: {ex.Message}", nameof(publicKeyBytes), ex);
        }
        if (point.IsInfinity)
            throw new ArgumentException("HSM public key must not be infinity", nameof(publicKeyBytes));
        copy = point.EncodePoint(true);
    }

    private static TimeSpan ValidateTimeout(TimeSpan? timeout)
    {
        var resolved = timeout ?? DefaultCommandTimeout;
        if (resolved <= TimeSpan.Zero || resolved > TimeSpan.FromMinutes(10))
            throw new ArgumentOutOfRangeException(
                nameof(timeout), "commandTimeout must be in (0, 10 minutes]");
        return resolved;
    }

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    /// <inheritdoc />
    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
    }

    /// <summary>HSM signing request format written as a single JSON line to stdin.</summary>
    internal sealed record SigningRequest
    {
        public string SignData { get; init; } = string.Empty;
        public uint Network { get; init; }
        public long Timestamp { get; init; }
    }

    /// <summary>HSM signing response format read as JSON from stdout.</summary>
    internal sealed record SigningResponse
    {
        public bool Success { get; init; }
        public string? Signature { get; init; }
        public string? Error { get; init; }
    }
}
