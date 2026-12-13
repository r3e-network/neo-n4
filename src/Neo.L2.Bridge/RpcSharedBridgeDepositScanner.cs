using System.Text;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;

namespace Neo.L2.Bridge;

/// <summary>
/// Durable Neo L1 event scanner for <c>NeoHub.SharedBridge.DepositEnqueued</c>.
/// </summary>
/// <remarks>
/// See doc.md §15.2. Each observed nonce is persisted before the block cursor advances so a
/// crash can only replay a finalized block; it cannot skip an undiscovered deposit.
/// </remarks>
public sealed class RpcSharedBridgeDepositScanner : IDisposable
{
    private const byte EncodingVersion = 1;
    private const byte CursorTag = 0;
    private const byte NonceTag = 1;
    private const string EventName = "DepositEnqueued";
    private static readonly byte[] Namespace = Encoding.ASCII.GetBytes("neo-n4:shared-bridge-deposits:v1:");

    private readonly uint _chainId;
    private readonly byte[] _noncePrefix;
    private readonly L1BlockEventScannerCore _core;

    /// <summary>Construct a durable scanner over a caller-owned key-value store.</summary>
    public RpcSharedBridgeDepositScanner(
        JsonRpcClient rpc,
        UInt160 contractHash,
        uint chainId,
        IL2KeyValueStore store,
        uint startHeight,
        uint finalityDepth = 1,
        int maximumBlocksPerScan = 256)
    {
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentNullException.ThrowIfNull(contractHash);
        ArgumentNullException.ThrowIfNull(store);
        if (contractHash.Equals(UInt160.Zero))
            throw new ArgumentException("SharedBridge contract hash must not be zero", nameof(contractHash));
        if (chainId == 0)
            throw new ArgumentOutOfRangeException(nameof(chainId), "chain id must be non-zero");

        _chainId = chainId;
        var baseKey = L1BlockEventScannerCore.BuildBaseKey(Namespace, contractHash, chainId);
        var cursorKey = L1BlockEventScannerCore.AppendTag(baseKey, CursorTag);
        _noncePrefix = L1BlockEventScannerCore.AppendTag(baseKey, NonceTag);
        _core = new L1BlockEventScannerCore(
            rpc,
            contractHash,
            store,
            cursorKey,
            startHeight,
            finalityDepth,
            maximumBlocksPerScan,
            "shared-bridge deposit scan",
            ownsStore: false);
    }

    internal long? TrackedNonceRevision =>
        (_core.Store as IKeyPrefixRevisionSource)?.GetPrefixRevision(_noncePrefix);

    /// <summary>Load all discovered, not-yet-confirmed-consumed nonces from durable state.</summary>
    public IReadOnlyList<ulong> LoadTrackedNonces()
        => _core.LoadTrackedNonces(_noncePrefix, "shared-bridge deposit");

    /// <summary>Persist a nonce before exposing it to the in-memory deposit source.</summary>
    public void TrackNonce(ulong nonce)
        => _core.TrackNonce(_noncePrefix, nonce, EncodingVersion);

    /// <summary>Forget a nonce only after the local batcher confirmed inclusion.</summary>
    public void ForgetNonce(ulong nonce)
        => _core.ForgetNonce(_noncePrefix, nonce);

    /// <summary>
    /// Scan finalized blocks from the durable cursor and register matching deposit nonces.
    /// Returns the number of blocks committed to the cursor during this call.
    /// </summary>
    public ValueTask<int> ScanAsync(
        Action<ulong> registerNonce,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(registerNonce);
        return _core.ScanAsync(
            static eventName => string.Equals(eventName, EventName, StringComparison.Ordinal),
            (transactionHash, _, values, _) =>
            {
                if (values.Count != 5)
                    throw new InvalidDataException(
                        $"{EventName} in {transactionHash} has a non-canonical state payload");
                var eventChainId = L1BlockEventScannerCore.ParseStackUInt32(values[0], "DepositEnqueued.targetChainId");
                var nonce = L1BlockEventScannerCore.ParseStackUInt64(values[1], "DepositEnqueued.nonce");
                if (eventChainId == _chainId)
                {
                    TrackNonce(nonce);
                    registerNonce(nonce);
                }
                return ValueTask.CompletedTask;
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose() => _core.Dispose();
}
