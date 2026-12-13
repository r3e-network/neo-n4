using System;
using System.Buffers;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Neo.Json;
using Neo.L2;
using Neo.L2.Batch;

namespace Neo.L2.Sdk;

/// <summary>
/// App-developer-facing typed client for an L2 node's RPC endpoint. Wraps the 10
/// RPC methods listed in <c>doc.md §14.1</c> and the latest-batch extension implemented by
/// <c>Neo.Plugins.L2Rpc.L2RpcMethods</c>. Each method returns a strongly-typed
/// record (no <see cref="JArray"/> / <see cref="JObject"/> in the public API).
/// </summary>
/// <remarks>
/// <para>
/// Construction is cheap; thread-safe for concurrent calls (each call gets its own
/// monotonic JSON-RPC <c>id</c>). Disposes the internal <see cref="HttpClient"/>
/// when constructed without a caller-supplied one.
/// </para>
/// <para>
/// The <see cref="ChainId"/> the client carries is checked against every RPC response
/// that includes a <c>chainId</c> field; a mismatch surfaces as
/// <see cref="L2RpcMismatchedChainIdException"/> rather than a silently-wrong response.
/// </para>
/// </remarks>
public sealed class L2RpcClient : IDisposable
{
    private const int MaxResponseBytes = 16 * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly Uri _endpoint;
    private readonly bool _ownsHttp;
    private readonly KeyValuePair<string, string>[] _defaultHeaders;
    private long _nextId;

    /// <summary>The L2 chain id this client is bound to. Server responses must match.</summary>
    public uint ChainId { get; }

    /// <summary>The endpoint URL this client targets.</summary>
    public Uri Endpoint => _endpoint;

    /// <summary>Construct against an HTTP/HTTPS endpoint URL + the L2 chain id this node serves.</summary>
    /// <param name="endpoint">RPC endpoint URL (e.g. <c>http://node.example:30332</c>).</param>
    /// <param name="chainId">Expected chain id the endpoint serves; cross-checked on every response with a <c>chainId</c> field.</param>
    /// <param name="httpClient">
    /// Optional caller-owned <see cref="HttpClient"/>. When supplied, the SDK does not dispose it on
    /// <see cref="Dispose"/> — caller manages the lifetime. Leave <c>null</c> for the default behavior.
    /// </param>
    /// <param name="defaultHeaders">Optional HTTP headers attached to every JSON-RPC POST request.</param>
    public L2RpcClient(
        string endpoint,
        uint chainId,
        HttpClient? httpClient = null,
        IReadOnlyDictionary<string, string>? defaultHeaders = null)
        : this(ParseEndpoint(endpoint), chainId, httpClient, defaultHeaders)
    { }

    /// <summary>Construct with a parsed <see cref="Uri"/> endpoint.</summary>
    /// <param name="endpoint">RPC endpoint URI.</param>
    /// <param name="chainId">Expected chain id the endpoint serves.</param>
    /// <param name="httpClient">Optional caller-owned <see cref="HttpClient"/>.</param>
    /// <param name="defaultHeaders">Optional HTTP headers attached to every JSON-RPC POST request.</param>
    public L2RpcClient(Uri endpoint, uint chainId, HttpClient? httpClient = null, IReadOnlyDictionary<string, string>? defaultHeaders = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ChainIdValidator.ValidateL2(chainId, nameof(chainId));
        if (!endpoint.IsAbsoluteUri)
            throw new ArgumentException($"endpoint must be an absolute URI; got '{endpoint}'", nameof(endpoint));
        if (endpoint.Scheme is not ("http" or "https"))
            throw new ArgumentException($"endpoint scheme '{endpoint.Scheme}' must be http or https", nameof(endpoint));
        if (string.IsNullOrWhiteSpace(endpoint.Host))
            throw new ArgumentException($"endpoint must contain a host; got '{endpoint}'", nameof(endpoint));
        if (!string.IsNullOrEmpty(endpoint.UserInfo))
            throw new ArgumentException("endpoint URI must not contain userinfo credentials", nameof(endpoint));
        _defaultHeaders = NormalizeHeaders(defaultHeaders);
        _endpoint = endpoint;
        ChainId = chainId;
        if (httpClient is null)
        {
            _http = new HttpClient(
                new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                },
                disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(30),
            };
            _ownsHttp = true;
        }
        else
        {
            _http = httpClient;
            _ownsHttp = false;
        }
    }

    private static KeyValuePair<string, string>[] NormalizeHeaders(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null || headers.Count == 0)
            return [];
        var list = new List<KeyValuePair<string, string>>(headers.Count);
        foreach (var (key, value) in headers)
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new ArgumentException("header name cannot be null or whitespace", nameof(headers));
            if (value is null)
                throw new ArgumentException($"header '{key}' value cannot be null", nameof(headers));
            list.Add(new KeyValuePair<string, string>(key, value));
        }
        return [.. list];
    }

    private static Uri ParseEndpoint(string endpoint)
    {
        ArgumentException.ThrowIfNullOrEmpty(endpoint);
        return new Uri(endpoint);
    }

    /// <summary>
    /// <c>getl2batch</c> — fetch the full canonical batch commitment for <paramref name="batchNumber"/>.
    /// Returns <c>null</c> when the batch has not been sealed yet.
    /// </summary>
    public async Task<L2BatchView?> GetBatchAsync(ulong batchNumber, CancellationToken ct = default)
    {
        var p = new JArray { ChainId, ULongWire(batchNumber) };
        var result = await CallAsync("getl2batch", p, ct).ConfigureAwait(false);
        if (result is null) return null;
        if (result is not JObject obj)
            throw new L2RpcProtocolException("getl2batch", "expected object response");
        AssertResponseChainId(obj, "getl2batch");
        var batch = ParseBatch(obj, "getl2batch");
        if (batch.BatchNumber != batchNumber)
            throw new L2RpcProtocolException(
                "getl2batch",
                $"response batchNumber {batch.BatchNumber} does not match request {batchNumber}");
        return batch;
    }

    /// <summary>
    /// <c>getl2batchstatus</c> — pending / finalized / challenged / etc.
    /// </summary>
    public Task<BatchStatusResponse> GetBatchStatusAsync(ulong batchNumber, CancellationToken ct = default)
        => ReadBatchStatusAsync(batchNumber, null, ct);

    private async Task<BatchStatusResponse> ReadBatchStatusAsync(
        ulong batchNumber, string? expectedHash, CancellationToken ct)
    {
        var p = new JArray { ChainId, ULongWire(batchNumber) };
        if (expectedHash is not null) p.Add(true);
        var result = await CallAsync("getl2batchstatus", p, ct).ConfigureAwait(false);
        if (result is not JObject obj)
            throw new L2RpcProtocolException("getl2batchstatus", "expected object response");
        AssertResponseChainId(obj, "getl2batchstatus");
        var statusByte = ReadByteField(obj, "status", "getl2batchstatus");
        if (statusByte > (byte)BatchStatus.Reverted)
            throw new L2RpcProtocolException("getl2batchstatus", $"unknown batch status {statusByte}");
        var status = (BatchStatus)statusByte;
        var name = status.ToString();
        if (obj.Properties.TryGetValue("statusName", out var supplied)
            && (supplied is not JString text || text.AsString() != name))
            throw new L2RpcProtocolException("getl2batchstatus", $"statusName does not match status {statusByte} ({name})");
        var response = new BatchStatusResponse(
            ChainId: ReadUInt32Field(obj, "chainId", "getl2batchstatus"),
            BatchNumber: ReadUInt64Field(obj, "batchNumber", "getl2batchstatus"),
            Status: status,
            StatusName: name);
        if (response.BatchNumber != batchNumber)
            throw new L2RpcProtocolException(
                "getl2batchstatus",
                $"response batchNumber {response.BatchNumber} does not match request {batchNumber}");
        if (expectedHash is not null)
        {
            if (!obj.Properties.TryGetValue("commitmentHash", out var hash))
                throw new L2RpcProtocolException("getl2batchstatus", "missing commitmentHash for exact finality");
            if (status is BatchStatus.Unknown or BatchStatus.Reverted
                ? hash is not null
                : hash is not JString digest || !expectedHash.Equals(digest.AsString(), StringComparison.OrdinalIgnoreCase))
                throw new L2RpcProtocolException("getl2batchstatus", $"commitmentHash mismatch for batch {batchNumber}");
        }
        return response;
    }

    /// <summary>
    /// <c>getlatestbatchnumber</c> — highest known batch number on this node, or
    /// <c>null</c> before any batch has been sealed.
    /// </summary>
    public async Task<ulong?> GetLatestBatchNumberAsync(CancellationToken ct = default)
    {
        var p = new JArray { ChainId };
        var result = await CallAsync("getlatestbatchnumber", p, ct).ConfigureAwait(false);
        if (result is not JObject obj)
            throw new L2RpcProtocolException("getlatestbatchnumber", "expected object response");
        AssertResponseChainId(obj, "getlatestbatchnumber");
        if (!obj.ContainsProperty("latestBatchNumber"))
            throw new L2RpcProtocolException("getlatestbatchnumber", "missing latestBatchNumber");
        var latest = obj["latestBatchNumber"];
        if (latest is null) return null;
        return ReadUInt64Field(obj, "latestBatchNumber", "getlatestbatchnumber");
    }

    /// <summary>
    /// Polls <c>getl2batchstatus</c> until <paramref name="batchNumber"/> reaches
    /// <see cref="BatchStatus.Finalized"/>, or throws on timeout / revert / cancellation.
    /// </summary>
    public Task<BatchStatusResponse> WaitForBatchFinalityAsync(
        ulong batchNumber,
        TimeSpan? timeout = null,
        TimeSpan? pollInterval = null,
        CancellationToken ct = default)
        => WaitForFinalityAsync(batchNumber, null, timeout, pollInterval, ct);

    /// <summary>Wait for the exact commitment, including its proof, rejecting same-height replacements.</summary>
    /// <remarks>See doc.md §14.1. Requires atomic commitment hash support on the node.</remarks>
    public Task<BatchStatusResponse> WaitForCommitmentFinalityAsync(
        L2BatchView expected,
        TimeSpan? timeout = null,
        TimeSpan? pollInterval = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var digest = CommitmentHash(expected);
        return WaitForFinalityAsync(expected.BatchNumber, digest, timeout, pollInterval, ct);
    }

    /// <summary>Query status with an atomic identity check for a particular encoded batch.</summary>
    public Task<BatchStatusResponse> GetCommitmentStatusAsync(L2BatchView expected, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var digest = CommitmentHash(expected);
        return ReadBatchStatusAsync(expected.BatchNumber, digest, ct);
    }

    private string CommitmentHash(L2BatchView expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (expected.ChainId != ChainId)
            throw new L2RpcMismatchedChainIdException("getl2batch", expected: ChainId, got: expected.ChainId, subject: "batch");
        var canonical = ValidateEncoding(expected, "getl2batch");
        return new UInt256(Neo.Cryptography.Crypto.Hash256(canonical)).ToString();
    }

    private async Task<BatchStatusResponse> WaitForFinalityAsync(ulong batchNumber, string? expectedHash,
        TimeSpan? timeout, TimeSpan? pollInterval, CancellationToken ct)
    {
        var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(120);
        var effectivePoll = pollInterval ?? TimeSpan.FromMilliseconds(500);
        if (effectiveTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), "timeout must be positive");
        if (effectivePoll <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(pollInterval), "pollInterval must be positive");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(effectiveTimeout);
        var lastStatus = "no response";
        try
        {
            while (sw.Elapsed < effectiveTimeout)
            {
                deadline.Token.ThrowIfCancellationRequested();
                var status = await ReadBatchStatusAsync(batchNumber, expectedHash, deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                var remaining = effectiveTimeout - sw.Elapsed;
                if (remaining <= TimeSpan.Zero) break;
                if (status.Status == BatchStatus.Finalized)
                    return status;
                if (status.Status == BatchStatus.Reverted)
                    throw new L2RpcProtocolException(
                        "getl2batchstatus",
                        $"batch {batchNumber} reached status Reverted before finality");

                lastStatus = status.StatusName;
                // A fractional final delay can round down and cause an extra request.
                await Task.Delay(effectivePoll < remaining ? effectivePoll : Timeout.InfiniteTimeSpan, deadline.Token)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // The shared deadline covers both the HTTP operation and the delay between polls.
        }
        ct.ThrowIfCancellationRequested();
        throw new TimeoutException(
            $"Batch {batchNumber} did not reach Finalized within {effectiveTimeout} (last status {lastStatus})");
    }

    /// <summary>
    /// <c>getl2stateroot</c> — latest finalized state root. See
    /// <see cref="GetStateRootAtAsync(ulong, CancellationToken)"/> for a pinned-batch variant.
    /// </summary>
    public async Task<UInt256> GetLatestStateRootAsync(CancellationToken ct = default)
    {
        var p = new JArray { ChainId };
        var result = await CallAsync("getl2stateroot", p, ct).ConfigureAwait(false)
            ?? throw new L2RpcProtocolException("getl2stateroot", "null result");
        return ParseUInt256("getl2stateroot", result);
    }

    /// <summary>
    /// <c>getl2stateroot &lt;batch&gt;</c> — historical state root pinned to a specific batch number.
    /// Returns <c>null</c> when the batch is unknown.
    /// </summary>
    public async Task<UInt256?> GetStateRootOrNullAtAsync(ulong batchNumber, CancellationToken ct = default)
    {
        var p = new JArray { ChainId, ULongWire(batchNumber) };
        var result = await CallAsync("getl2stateroot", p, ct).ConfigureAwait(false);
        return result is null ? null : ParseUInt256("getl2stateroot", result);
    }

    /// <summary>
    /// <c>getl2stateroot &lt;batch&gt;</c> — historical state root pinned to a specific batch number.
    /// </summary>
    public async Task<UInt256> GetStateRootAtAsync(ulong batchNumber, CancellationToken ct = default)
    {
        var p = new JArray { ChainId, ULongWire(batchNumber) };
        var result = await CallAsync("getl2stateroot", p, ct).ConfigureAwait(false)
            ?? throw new L2RpcProtocolException("getl2stateroot", "null result");
        return ParseUInt256("getl2stateroot", result);
    }

    /// <summary>
    /// <c>getl2withdrawalproof</c> — canonical Merkle proof bytes for a withdrawal leaf;
    /// <c>null</c> if the leaf is unknown to this node. Pass the raw bytes to
    /// <c>NeoHub.SharedBridge.FinalizeWithdrawalWithProof</c> on L1.
    /// </summary>
    public async Task<byte[]?> GetWithdrawalProofAsync(UInt256 leaf, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(leaf);
        var p = new JArray { ChainId, leaf.ToString() };
        var result = await CallAsync("getl2withdrawalproof", p, ct).ConfigureAwait(false);
        return ParseOptionalHex("getl2withdrawalproof", result);
    }

    /// <summary>
    /// <c>getl2messageproof</c> — Merkle proof bytes for a cross-chain message; <c>null</c> if unknown.
    /// </summary>
    public async Task<byte[]?> GetMessageProofAsync(UInt256 messageHash, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(messageHash);
        var p = new JArray { ChainId, messageHash.ToString() };
        var result = await CallAsync("getl2messageproof", p, ct).ConfigureAwait(false);
        return ParseOptionalHex("getl2messageproof", result);
    }

    /// <summary>
    /// <c>getl1depositstatus</c> — has an L1 deposit (sourceChain, nonce) been consumed on this L2?
    /// Returns <c>null</c> when the deposit isn't tracked at all.
    /// </summary>
    public async Task<DepositStatusResponse?> GetDepositStatusAsync(uint sourceChainId, ulong nonce, CancellationToken ct = default)
    {
        var p = new JArray { sourceChainId, ULongWire(nonce) };
        var result = await CallAsync("getl1depositstatus", p, ct).ConfigureAwait(false);
        if (result is null) return null;
        if (result is not JObject obj)
            throw new L2RpcProtocolException("getl1depositstatus", "expected object response");
        var serverSourceChainId = ReadUInt32Field(obj, "sourceChainId", "getl1depositstatus");
        // Cross-check the requested source-chain matches what came back — a misbehaving
        // server returning another L1's deposit would otherwise sail through and the caller
        // would consume the wrong consumed/included status.
        if (serverSourceChainId != sourceChainId)
            throw new L2RpcMismatchedChainIdException("getl1depositstatus", sourceChainId, serverSourceChainId);
        ulong? includedInBatch = obj["includedInBatch"] is null
            ? null
            : ReadUInt64Field(obj, "includedInBatch", "getl1depositstatus");
        var response = new DepositStatusResponse(
            SourceChainId: serverSourceChainId,
            Nonce: ReadUInt64Field(obj, "nonce", "getl1depositstatus"),
            ConsumedOnL2: ReadBooleanField(obj, "consumedOnL2", "getl1depositstatus"),
            IncludedInBatch: includedInBatch);
        if (response.Nonce != nonce)
            throw new L2RpcProtocolException(
                "getl1depositstatus",
                $"response nonce {response.Nonce} does not match request {nonce}");
        return response;
    }

    /// <summary>
    /// <c>getcanonicalasset</c> — given an L2-side asset hash, return the canonical L1 asset; <c>null</c> if not bridged.
    /// </summary>
    public async Task<UInt160?> GetCanonicalAssetAsync(UInt160 l2Asset, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(l2Asset);
        var p = new JArray { l2Asset.ToString() };
        var result = await CallAsync("getcanonicalasset", p, ct).ConfigureAwait(false);
        if (result is null) return null;
        return ParseUInt160("getcanonicalasset", result);
    }

    /// <summary>
    /// <c>getbridgedasset</c> — given an L1 asset hash, return its L2-side bridged hash; <c>null</c> if not bridged.
    /// </summary>
    public async Task<UInt160?> GetBridgedAssetAsync(UInt160 l1Asset, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(l1Asset);
        var p = new JArray { l1Asset.ToString(), ChainId };
        var result = await CallAsync("getbridgedasset", p, ct).ConfigureAwait(false);
        if (result is null) return null;
        return ParseUInt160("getbridgedasset", result);
    }

    /// <summary>
    /// <c>getsecuritylevel</c> — single-dimension §16.2 chain-type label.
    /// Use <see cref="GetSecurityLabelAsync"/> for the full 5-dimension label.
    /// </summary>
    public async Task<SecurityLevelResponse> GetSecurityLevelAsync(CancellationToken ct = default)
    {
        var p = new JArray { ChainId };
        var result = await CallAsync("getsecuritylevel", p, ct).ConfigureAwait(false);
        if (result is not JObject obj)
            throw new L2RpcProtocolException("getsecuritylevel", "expected object response");
        AssertResponseChainId(obj, "getsecuritylevel");
        var lvlByte = ReadByteField(obj, "level", "getsecuritylevel");
        if (lvlByte > (byte)SecurityLevel.Validium)
            throw new L2RpcProtocolException("getsecuritylevel", $"unknown security level {lvlByte}");
        return new SecurityLevelResponse(
            ChainId: ReadUInt32Field(obj, "chainId", "getsecuritylevel"),
            Level: (SecurityLevel)lvlByte);
    }

    /// <summary>
    /// <c>getsecuritylabel</c> — full §16.2 5-dimension label
    /// (securityLevel / daMode / gatewayEnabled / sequencer / exit).
    /// </summary>
    public async Task<SecurityLabelResponse> GetSecurityLabelAsync(CancellationToken ct = default)
    {
        var p = new JArray { ChainId };
        var result = await CallAsync("getsecuritylabel", p, ct).ConfigureAwait(false);
        if (result is not JObject obj)
            throw new L2RpcProtocolException("getsecuritylabel", "expected object response");
        AssertResponseChainId(obj, "getsecuritylabel");
        var securityLevel = ReadByteField(obj, "securityLevel", "getsecuritylabel");
        var daMode = ReadByteField(obj, "daMode", "getsecuritylabel");
        var sequencer = ReadByteField(obj, "sequencer", "getsecuritylabel");
        var exit = ReadByteField(obj, "exit", "getsecuritylabel");
        if (securityLevel > (byte)SecurityLevel.Validium)
            throw new L2RpcProtocolException("getsecuritylabel", $"unknown security level {securityLevel}");
        if (daMode > (byte)DAMode.DAC && daMode != (byte)DAMode.Local)
            throw new L2RpcProtocolException("getsecuritylabel", $"unknown DA mode {daMode}");
        if (sequencer > (byte)SequencerModel.Decentralized)
            throw new L2RpcProtocolException("getsecuritylabel", $"unknown sequencer model {sequencer}");
        if (exit > (byte)ExitModel.OperatorAssisted)
            throw new L2RpcProtocolException("getsecuritylabel", $"unknown exit model {exit}");
        string? executionProfile = null;
        if (obj.ContainsProperty("executionProfile") && obj["executionProfile"] is not null)
        {
            if (obj["executionProfile"] is not JString epToken)
                throw new L2RpcProtocolException("getsecuritylabel", "field executionProfile must be a string");
            executionProfile = epToken.AsString();
        }
        return new SecurityLabelResponse(
            ChainId: ReadUInt32Field(obj, "chainId", "getsecuritylabel"),
            SecurityLevel: (SecurityLevel)securityLevel,
            DAMode: (DAMode)daMode,
            GatewayEnabled: ReadBooleanField(obj, "gatewayEnabled", "getsecuritylabel"),
            Sequencer: (SequencerModel)sequencer,
            Exit: (ExitModel)exit,
            ExecutionProfile: executionProfile);
    }

    private static L2BatchView ParseBatch(JObject obj, string method)
    {
        // The full encoded batch bytes round-trip via BatchSerializer if a caller wants
        // the canonical wire format. Decoding the structured fields here gives the SDK's
        // typed surface; the encoded bytes blob stays exposed for re-publish flows.
        var encoded = ParseOptionalHex(method, obj["encoded"])
            ?? throw new L2RpcProtocolException(method, "encoded batch is null");
        var proof = ParseOptionalHex(method, obj["proof"])
            ?? throw new L2RpcProtocolException(method, "proof is null");
        var view = new L2BatchView(
            ChainId: ReadUInt32Field(obj, "chainId", method),
            BatchNumber: ReadUInt64Field(obj, "batchNumber", method),
            FirstBlock: ReadUInt64Field(obj, "firstBlock", method),
            LastBlock: ReadUInt64Field(obj, "lastBlock", method),
            PreStateRoot: ReadUInt256Field(obj, "preStateRoot", method),
            PostStateRoot: ReadUInt256Field(obj, "postStateRoot", method),
            TxRoot: ReadUInt256Field(obj, "txRoot", method),
            ReceiptRoot: ReadUInt256Field(obj, "receiptRoot", method),
            WithdrawalRoot: ReadUInt256Field(obj, "withdrawalRoot", method),
            L2ToL1MessageRoot: ReadUInt256Field(obj, "l2ToL1MessageRoot", method),
            L2ToL2MessageRoot: ReadUInt256Field(obj, "l2ToL2MessageRoot", method),
            DACommitment: ReadUInt256Field(obj, "daCommitment", method),
            PublicInputHash: ReadUInt256Field(obj, "publicInputHash", method),
            ProofType: (ProofType)ReadProofType(obj, method),
            Proof: proof,
            EncodedWireFormat: encoded);
        ValidateEncoding(view, method);
        return view;
    }

    private static byte[] ValidateEncoding(L2BatchView view, string method)
    {
        byte[] canonical;
        try
        {
            canonical = BatchSerializer.Encode(new L2BatchCommitment
            {
                ChainId = view.ChainId,
                BatchNumber = view.BatchNumber,
                FirstBlock = view.FirstBlock,
                LastBlock = view.LastBlock,
                PreStateRoot = view.PreStateRoot,
                PostStateRoot = view.PostStateRoot,
                TxRoot = view.TxRoot,
                ReceiptRoot = view.ReceiptRoot,
                WithdrawalRoot = view.WithdrawalRoot,
                L2ToL1MessageRoot = view.L2ToL1MessageRoot,
                L2ToL2MessageRoot = view.L2ToL2MessageRoot,
                DACommitment = view.DACommitment,
                PublicInputHash = view.PublicInputHash,
                ProofType = view.ProofType,
                Proof = view.Proof,
            });
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
        {
            throw new L2RpcProtocolException(method, $"invalid canonical batch: {ex.Message}");
        }
        if (!canonical.AsSpan().SequenceEqual(view.EncodedWireFormat))
            throw new L2RpcProtocolException(method, "encoded batch does not match structured response fields");
        return canonical;
    }

    private void AssertResponseChainId(JObject obj, string method)
    {
        if (obj["chainId"] is not JNumber)
            throw new L2RpcProtocolException(method, "response chainId is missing or not numeric");
        var serverChainId = ReadUInt32Field(obj, "chainId", method);
        if (serverChainId != ChainId)
            throw new L2RpcMismatchedChainIdException(method, expected: ChainId, got: serverChainId);
    }

    private async Task<JToken?> CallAsync(string method, JArray @params, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _nextId);
        var envelope = new JObject();
        envelope["jsonrpc"] = "2.0";
        envelope["method"] = method;
        envelope["params"] = @params;
        envelope["id"] = id;

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = new StringContent(envelope.ToString(), Encoding.UTF8, "application/json"),
        };
        foreach (var header in _defaultHeaders)
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var body = await SendAndReadAsync(request, method, ct).ConfigureAwait(false);

        JToken? parsed;
        try { parsed = JToken.Parse(body); }
        catch (Exception ex) { throw new L2RpcProtocolException(method, $"parse error: {ex.Message}"); }
        if (parsed is not JObject responseObj)
            throw new L2RpcProtocolException(method, "non-object response");

        if (responseObj["jsonrpc"] is not JString version || version.AsString() != "2.0")
            throw new L2RpcProtocolException(method, "response jsonrpc must be '2.0'");

        if (responseObj["id"] is not JNumber responseIdToken)
            throw new L2RpcProtocolException(method, "response id must be a JSON number");
        var responseId = responseIdToken.AsNumber();
        if (!double.IsFinite(responseId) || Math.Truncate(responseId) != responseId || responseId != id)
            throw new L2RpcProtocolException(method, $"response id {responseId} does not match request id {id}");

        if (responseObj["error"] is { } errToken)
        {
            if (errToken is JObject err)
            {
                var code = -32603;
                if (err["code"] is JNumber cn)
                {
                    var d = cn.AsNumber();
                    if (double.IsFinite(d) && Math.Truncate(d) == d && d >= int.MinValue && d <= int.MaxValue)
                        code = (int)d;
                }
                var message = err["message"] is JString msgToken ? msgToken.AsString() : "rpc error";
                var errorData = err["data"] is { } dataToken
                    ? (dataToken is JString ds ? ds.AsString() : dataToken.ToString())
                    : null;
                throw new L2RpcServerException(method, code, message, errorData);
            }

            var scalarMsg = errToken is JString errStr ? errStr.AsString() : errToken.ToString();
            throw new L2RpcServerException(method, -32603, string.IsNullOrWhiteSpace(scalarMsg) ? "rpc error" : scalarMsg);
        }

        if (!responseObj.ContainsProperty("result"))
            throw new L2RpcProtocolException(method, "response is missing result");

        return responseObj["result"];
    }

    private static JString ULongWire(ulong value)
        => new(value.ToString(CultureInfo.InvariantCulture));

    private static byte[]? ParseOptionalHex(string method, JToken? result)
    {
        if (result is null)
            return null;
        if (result is not JString textToken)
            throw new L2RpcProtocolException(method, "expected hex string");
        var text = textToken.AsString();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            text = text[2..];
        try
        {
            return Convert.FromHexString(text);
        }
        catch (FormatException ex)
        {
            throw new L2RpcProtocolException(method, $"invalid hex: {ex.Message}");
        }
    }

    private static UInt256 ParseUInt256(string method, JToken result)
    {
        if (result is not JString textToken)
            throw new L2RpcProtocolException(method, "expected UInt256 string");
        try
        {
            return UInt256.Parse(textToken.AsString());
        }
        catch (FormatException ex)
        {
            throw new L2RpcProtocolException(method, $"invalid UInt256: {ex.Message}");
        }
    }

    private static UInt160 ParseUInt160(string method, JToken result)
    {
        if (result is not JString textToken)
            throw new L2RpcProtocolException(method, "expected UInt160 string");
        try
        {
            return UInt160.Parse(textToken.AsString());
        }
        catch (FormatException ex)
        {
            throw new L2RpcProtocolException(method, $"invalid UInt160: {ex.Message}");
        }
    }

    private static byte ReadByteField(JObject obj, string field, string method)
    {
        if (obj[field] is JNumber number)
        {
            var value = number.AsNumber();
            if (double.IsFinite(value) && value >= byte.MinValue && value <= byte.MaxValue
                && Math.Truncate(value) == value)
                return (byte)value;
        }
        throw new L2RpcProtocolException(method, $"field {field} must be a u8 JSON number");
    }

    private static byte ReadProofType(JObject obj, string method)
    {
        var value = ReadByteField(obj, "proofType", method);
        if (value > (byte)ProofType.Zk)
            throw new L2RpcProtocolException(method, $"unknown proof type {value}");
        return value;
    }

    private static uint ReadUInt32Field(JObject obj, string field, string method)
    {
        if (obj[field] is JNumber number)
        {
            var value = number.AsNumber();
            if (double.IsFinite(value) && value >= uint.MinValue && value <= uint.MaxValue
                && Math.Truncate(value) == value)
                return (uint)value;
        }
        throw new L2RpcProtocolException(method, $"field {field} must be a u32 JSON number");
    }

    private async Task<string> SendAndReadAsync(HttpRequestMessage request, string method, CancellationToken ct)
    {
        // With ResponseHeadersRead, HttpClient.Timeout ends as soon as the headers arrive.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_http.Timeout);
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .ConfigureAwait(false);
            var body = await ReadBodyAsync(response.Content, method, response.IsSuccessStatusCode, deadline.Token)
                .ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            if (response.IsSuccessStatusCode) return body;
            var snippet = body.Length <= 200 ? body : body[..200];
            throw new L2RpcTransportException(method, $"http {(int)response.StatusCode} {response.ReasonPhrase}: {snippet}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException ex) { throw new L2RpcTransportException(method, $"timeout: {ex.Message}"); }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            ct.ThrowIfCancellationRequested();
            throw new L2RpcTransportException(method, $"http request failed: {ex.Message}");
        }
    }

    private static async Task<string> ReadBodyAsync(
        HttpContent content, string method, bool success, CancellationToken ct)
    {
        if (success && content.Headers.ContentLength is > MaxResponseBytes)
            throw new L2RpcProtocolException(method, $"response exceeds {MaxResponseBytes} bytes");

        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        int chunkSize = success ? 16 * 1024 : 4096;
        var buffer = ArrayPool<byte>.Shared.Rent(chunkSize);
        try
        {
            // Small JSON responses and truncated HTTP diagnostics fit in the first buffer.
            int read = await stream.ReadAtLeastAsync(buffer.AsMemory(0, chunkSize), chunkSize,
                throwOnEndOfStream: false, cancellationToken: ct).ConfigureAwait(false);
            if (!success || read < chunkSize)
                return Encoding.UTF8.GetString(buffer, 0, read);

            using var body = new MemoryStream();
            while (read != 0)
            {
                if (body.Length + read > MaxResponseBytes)
                    throw new L2RpcProtocolException(method, $"response exceeds {MaxResponseBytes} bytes");
                body.Write(buffer, 0, read);
                int limit = Math.Min(chunkSize, MaxResponseBytes + 1 - (int)body.Length);
                read = await stream.ReadAsync(buffer.AsMemory(0, limit), ct).ConfigureAwait(false);
            }
            return Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool ReadBooleanField(JObject obj, string field, string method)
    {
        if (obj[field] is JBoolean boolean)
            return boolean.AsBoolean();
        throw new L2RpcProtocolException(method, $"field {field} must be a boolean");
    }

    private static UInt256 ReadUInt256Field(JObject obj, string field, string method)
    {
        var token = obj[field]
            ?? throw new L2RpcProtocolException(method, $"field {field} is missing");
        return ParseUInt256(method, token);
    }

    private static ulong ReadUInt64Field(JObject obj, string field, string method)
    {
        var token = obj[field];
        if (token is JString text && ulong.TryParse(
                text.AsString(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var parsed)
            && text.AsString() == parsed.ToString(CultureInfo.InvariantCulture))
            return parsed;
        throw new L2RpcProtocolException(method, $"field {field} must be a canonical decimal u64 string");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
