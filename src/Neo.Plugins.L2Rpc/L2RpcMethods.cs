using System.Globalization;
using Neo.Json;
using Neo.L2;
using Neo.L2.Batch;
using Neo.L2.Telemetry;

namespace Neo.Plugins.L2Rpc;

/// <summary>
/// All L2 RPC methods listed in doc.md §14.1, implemented as plain methods that take
/// <see cref="JArray"/> params and return <see cref="JToken"/> — exactly the shape Neo's
/// <c>RpcServer</c> dispatcher expects.
/// </summary>
/// <remarks>
/// Held separately from <c>RpcServer</c> integration so the methods can be unit-tested without
/// spinning up a node. <c>L2RpcServerAdapter</c> exposes the production
/// <c>[RpcMethod]</c>-attributed entry points and <c>L2RpcPlugin</c> registers them with the
/// official <c>RpcServerPlugin</c> for the active network.
/// </remarks>
public sealed class L2RpcMethods
{
    private readonly IL2RpcStore _store;
    private readonly IL2Metrics _metrics;

    /// <summary>Construct against a backing store, optionally wired to a metrics sink.</summary>
    public L2RpcMethods(IL2RpcStore store, IL2Metrics? metrics = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _metrics = metrics ?? NoOpMetrics.Instance;
    }

    /// <summary>RPC: <c>getl2batch</c>.</summary>
    public JToken? GetL2Batch(JArray @params) => Time("getl2batch", @params, 2, () =>
    {
        var (chainId, batchNumber) = ReadChainAndBatch(@params);
        AssertOurChain(chainId);
        if (_store is InMemoryL2RpcStore indexed)
            return indexed.RenderBatch<JToken>(batchNumber, EncodeBatch);
        var batch = _store.GetBatch(batchNumber);
        return batch is null ? JToken.Null : EncodeBatch(batch, BatchSerializer.Encode(batch));
    });

    /// <summary>RPC: <c>getl2batchstatus</c>.</summary>
    public JToken? GetL2BatchStatus(JArray @params) => Time("getl2batchstatus", @params, 3, () =>
    {
        var (chainId, batchNumber) = ReadChainAndBatch(@params);
        AssertOurChain(chainId);
        var includeHash = @params.Count == 3 && (RequireParam(@params, 2) is JBoolean option
            ? option.AsBoolean()
            : throw new ArgumentException("param[2] must be a boolean includeCommitmentHash", nameof(@params)));
        var (status, hash) = includeHash
            ? _store.GetBatchStatusWithCommitmentHash(batchNumber)
            : (_store.GetBatchStatus(batchNumber), null);
        if (!Enum.IsDefined(status) || (includeHash &&
            (status is BatchStatus.Unknown or BatchStatus.Reverted) != (hash is null)))
            throw new InvalidDataException($"Invalid status or commitment hash for batch {chainId}/{batchNumber}");
        var obj = new JObject();
        obj["chainId"] = chainId;
        obj["batchNumber"] = ULongWire(batchNumber);
        obj["status"] = (byte)status;
        obj["statusName"] = status.ToString();
        if (includeHash)
            obj["commitmentHash"] = hash is null ? JToken.Null : new JString(hash.ToString());
        return obj;
    });

    /// <summary>RPC: <c>getlatestbatchnumber</c>.</summary>
    public JToken? GetLatestBatchNumber(JArray @params) => Time("getlatestbatchnumber", @params, 1, () =>
    {
        var chainId = ReadUInt(@params, 0);
        AssertOurChain(chainId);
        var latest = _store.GetLatestBatchNumber();
        var obj = new JObject();
        obj["chainId"] = chainId;
        obj["latestBatchNumber"] = latest.HasValue ? ULongWire(latest.Value) : JToken.Null;
        return obj;
    });

    /// <summary>RPC: <c>getl2stateroot</c>. Optional batch param; otherwise latest.</summary>
    public JToken? GetL2StateRoot(JArray @params) => Time("getl2stateroot", @params, 2, () =>
    {
        var chainId = ReadUInt(@params, 0);
        AssertOurChain(chainId);
        if (@params.Count == 2)
        {
            var batchNumber = ReadULong(@params, 1);
            // An UNKNOWN batch must be distinguishable from "this batch exists and its
            // state root is the zero hash". The zero root is a legal value (a genesis
            // batch), so returning it for a batch that does not exist would let an
            // inclusion check silently pass. `null` matches how `getl2batch` reports an
            // unknown batch.
            if (!_store.TryGetStateRootAtBatch(batchNumber, out var stateRoot))
                return JToken.Null;
            return (JToken?)new JString(stateRoot.ToString());
        }
        return (JToken?)new JString(_store.GetLatestStateRoot().ToString());
    });

    /// <summary>RPC: <c>getl2withdrawalproof</c>.</summary>
    public JToken? GetL2WithdrawalProof(JArray @params) => Time("getl2withdrawalproof", @params, 2, () =>
    {
        var chainId = ReadUInt(@params, 0);
        AssertOurChain(chainId);
        var leaf = ReadUInt256(@params, 1);
        var proof = _store.GetWithdrawalProof(leaf);
        return proof is null ? JToken.Null : new JString(Convert.ToHexString(proof.Value.Span));
    });

    /// <summary>RPC: <c>getl2messageproof</c>.</summary>
    public JToken? GetL2MessageProof(JArray @params) => Time("getl2messageproof", @params, 2, () =>
    {
        var chainId = ReadUInt(@params, 0);
        AssertOurChain(chainId);
        var msgHash = ReadUInt256(@params, 1);
        var proof = _store.GetMessageProof(msgHash);
        return proof is null ? JToken.Null : new JString(Convert.ToHexString(proof.Value.Span));
    });

    /// <summary>RPC: <c>getl1depositstatus</c>.</summary>
    public JToken? GetL1DepositStatus(JArray @params) => Time("getl1depositstatus", @params, 2, () =>
    {
        var sourceChainId = ReadUInt(@params, 0);
        var nonce = ReadULong(@params, 1);
        var status = _store.GetL1DepositStatus(sourceChainId, nonce);
        if (status is null) return JToken.Null;
        var s = status.Value;
        var obj = new JObject();
        obj["sourceChainId"] = s.SourceChainId;
        obj["nonce"] = ULongWire(s.Nonce);
        obj["consumedOnL2"] = s.ConsumedOnL2;
        obj["includedInBatch"] = s.IncludedInBatch.HasValue
            ? ULongWire(s.IncludedInBatch.Value)
            : JToken.Null;
        return obj;
    });

    /// <summary>RPC: <c>getcanonicalasset</c>.</summary>
    public JToken? GetCanonicalAsset(JArray @params) => Time("getcanonicalasset", @params, 1, () =>
    {
        var l2Asset = ReadUInt160(@params, 0);
        var l1 = _store.GetCanonicalAsset(l2Asset);
        return l1 is null ? JToken.Null : new JString(l1.ToString());
    });

    /// <summary>RPC: <c>getbridgedasset</c>.</summary>
    public JToken? GetBridgedAsset(JArray @params) => Time("getbridgedasset", @params, 2, () =>
    {
        var l1Asset = ReadUInt160(@params, 0);
        var chainId = ReadUInt(@params, 1);
        AssertOurChain(chainId);
        var l2 = _store.GetBridgedAsset(l1Asset);
        return l2 is null ? JToken.Null : new JString(l2.ToString());
    });

    /// <summary>RPC: <c>getsecuritylevel</c>.</summary>
    public JToken? GetSecurityLevel(JArray @params) => Time("getsecuritylevel", @params, 1, () =>
    {
        var chainId = ReadUInt(@params, 0);
        AssertOurChain(chainId);
        var lvl = _store.SecurityLevel;
        var obj = new JObject();
        obj["chainId"] = chainId;
        obj["level"] = (byte)lvl;
        obj["levelName"] = lvl.ToString();
        return obj;
    });

    /// <summary>RPC: <c>getsecuritylabel</c> — full 5-dimension §16.2 label.</summary>
    /// <remarks>
    /// doc.md §16.2 mandates each L2 publish 5 security label dimensions so users + bridges
    /// can assess trust posture at a glance. <c>getsecuritylevel</c> returns only the chainType
    /// dimension; this method exposes all five (security level / DA mode / gateway-enabled /
    /// sequencer model / exit model). Mirrors the on-chain <c>ChainRegistry.getSequencerModel</c>
    /// + <c>getExitModel</c> readers.
    /// </remarks>
    public JToken? GetSecurityLabel(JArray @params) => Time("getsecuritylabel", @params, 1, () =>
    {
        var chainId = ReadUInt(@params, 0);
        AssertOurChain(chainId);
        var obj = new JObject();
        obj["chainId"] = chainId;
        obj["securityLevel"] = (byte)_store.SecurityLevel;
        obj["securityLevelName"] = _store.SecurityLevel.ToString();
        obj["daMode"] = (byte)_store.DAMode;
        obj["daModeName"] = _store.DAMode.ToString();
        obj["gatewayEnabled"] = _store.GatewayEnabled;
        obj["sequencer"] = (byte)_store.Sequencer;
        obj["sequencerName"] = _store.Sequencer.ToString();
        obj["exit"] = (byte)_store.Exit;
        obj["exitName"] = _store.Exit.ToString();
        if (!string.IsNullOrWhiteSpace(_store.ExecutionProfile))
            obj["executionProfile"] = _store.ExecutionProfile;
        return obj;
    });

    private JToken? Time(string method, JArray parameters, int maxParameters, Func<JToken?> body)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        JToken? result;
        try
        {
            ArgumentNullException.ThrowIfNull(parameters);
            if (parameters.Count > maxParameters)
                throw new ArgumentException(
                    $"{method} accepts at most {maxParameters} parameters, received {parameters.Count}", nameof(parameters));
            result = body();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            sw.Stop();
            _metrics.SafeIncrementCounter(MetricNames.RpcFailures, 1, ("method", method));
            throw;
        }
        sw.Stop();
        // Safe* outside the try: a metric throw here would otherwise be caught as an
        // RpcFailure — a false alarm where the body succeeded but the caller sees a
        // thrown exception, prompting a retry. Same iter-162/163/164 pattern.
        var tag = ("method", method);
        _metrics.SafeIncrementCounter(MetricNames.RpcCalls, 1, tag);
        _metrics.SafeRecordHistogram(MetricNames.RpcLatencyMs, sw.Elapsed.TotalMilliseconds, tag);
        return result;
    }

    private void AssertOurChain(uint chainId)
    {
        if (chainId != _store.ChainId)
            throw new ArgumentException($"chainId {chainId} differs from local {_store.ChainId}", nameof(chainId));
    }

    private static (uint chainId, ulong batchNumber) ReadChainAndBatch(JArray @params)
        => (ReadUInt(@params, 0), ReadULong(@params, 1));

    private static JToken RequireParam(JArray @params, int idx)
    {
        // Bounds-check BEFORE indexing — JArray's indexer is backed by List<T> which throws
        // ArgumentOutOfRangeException with a confusing message when idx >= Count. RPC callers
        // get a clearer "param[N] missing" instead.
        if (idx >= @params.Count)
            throw new ArgumentException($"param[{idx}] missing (only {@params.Count} provided)", nameof(@params));
        return @params[idx] ?? throw new ArgumentException($"param[{idx}] missing", nameof(@params));
    }

    private static ulong ReadULong(JArray @params, int idx)
    {
        var token = RequireParam(@params, idx);
        if (token is JString text
            && ulong.TryParse(text.AsString(), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            && text.AsString() == value.ToString(CultureInfo.InvariantCulture))
            return value;
        throw new ArgumentException($"param[{idx}] must be a canonical decimal u64 string", nameof(@params));
    }

    private static uint ReadUInt(JArray @params, int idx)
    {
        var token = RequireParam(@params, idx);
        if (token is JNumber number)
        {
            var value = number.AsNumber();
            if (double.IsFinite(value)
                && value >= uint.MinValue
                && value <= uint.MaxValue
                && Math.Truncate(value) == value)
                return (uint)value;
        }
        throw new ArgumentException($"param[{idx}] must be a u32 JSON number", nameof(@params));
    }

    private static UInt256 ReadUInt256(JArray @params, int idx)
    {
        var token = RequireParam(@params, idx);
        if (token is not JString text)
            throw new ArgumentException($"param[{idx}] must be a UInt256 string", nameof(@params));
        try { return UInt256.Parse(text.AsString()); }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            throw new ArgumentException($"param[{idx}] must be a valid UInt256 hex string", nameof(@params), ex);
        }
    }

    private static UInt160 ReadUInt160(JArray @params, int idx)
    {
        var token = RequireParam(@params, idx);
        if (token is not JString text)
            throw new ArgumentException($"param[{idx}] must be a UInt160 string", nameof(@params));
        try { return UInt160.Parse(text.AsString()); }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            throw new ArgumentException($"param[{idx}] must be a valid UInt160 hex string", nameof(@params), ex);
        }
    }

    private static JString ULongWire(ulong value) =>
        new(value.ToString(CultureInfo.InvariantCulture));

    private static JToken EncodeBatch(L2BatchCommitment batch, ReadOnlySpan<byte> bytes)
    {
        var obj = new JObject();
        obj["chainId"] = batch.ChainId;
        obj["batchNumber"] = ULongWire(batch.BatchNumber);
        obj["firstBlock"] = ULongWire(batch.FirstBlock);
        obj["lastBlock"] = ULongWire(batch.LastBlock);
        obj["preStateRoot"] = batch.PreStateRoot.ToString();
        obj["postStateRoot"] = batch.PostStateRoot.ToString();
        obj["txRoot"] = batch.TxRoot.ToString();
        obj["receiptRoot"] = batch.ReceiptRoot.ToString();
        obj["withdrawalRoot"] = batch.WithdrawalRoot.ToString();
        obj["l2ToL1MessageRoot"] = batch.L2ToL1MessageRoot.ToString();
        obj["l2ToL2MessageRoot"] = batch.L2ToL2MessageRoot.ToString();
        obj["daCommitment"] = batch.DACommitment.ToString();
        obj["publicInputHash"] = batch.PublicInputHash.ToString();
        obj["proofType"] = (byte)batch.ProofType;
        obj["proofTypeName"] = batch.ProofType.ToString();
        obj["proof"] = Convert.ToHexString(batch.Proof.Span);
        obj["encoded"] = Convert.ToHexString(bytes);
        return obj;
    }
}
