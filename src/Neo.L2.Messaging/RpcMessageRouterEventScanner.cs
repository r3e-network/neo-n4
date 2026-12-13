using System.Text;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;

namespace Neo.L2.Messaging;

/// <summary>
/// Durable Neo L1 event scanner for SharedBridge <c>L1ToL2Enqueued</c> events.
/// </summary>
/// <remarks>
/// See doc.md §10 / §15.1. Each observed inbound nonce is persisted before the block cursor
/// advances so a crash can only replay a finalized block; it cannot skip an undiscovered
/// L1→L2 message. The scanner verifies the persisted block hash before resuming and fails
/// closed on a reorg. Event shape: <c>(targetChainId, nonce, sender, receiver)</c>.
/// Consumed markers are reconciled from durable batch artifacts before the batcher accepts blocks.
/// </remarks>
public sealed class RpcMessageRouterEventScanner : IDisposable
{
    private const byte EncodingVersion = 1;
    private const byte CursorTag = 0;
    private const byte NonceTag = 1;
    private const string EventName = "L1ToL2Enqueued";
    private static readonly byte[] Namespace = Encoding.ASCII.GetBytes("neo-n4:message-router-l1-to-l2:v1:");

    private readonly uint _chainId;
    private readonly byte[] _noncePrefix;
    private readonly L1BlockEventScannerCore _core;

    /// <summary>
    /// Construct a durable scanner over a key-value store.
    /// When <paramref name="ownsStore"/> is true, <see cref="Dispose"/> disposes the store.
    /// </summary>
    public RpcMessageRouterEventScanner(
        JsonRpcClient rpc,
        UInt160 contractHash,
        uint chainId,
        IL2KeyValueStore store,
        uint startHeight,
        uint finalityDepth = 1,
        int maximumBlocksPerScan = 256,
        bool ownsStore = false)
    {
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentNullException.ThrowIfNull(contractHash);
        ArgumentNullException.ThrowIfNull(store);
        if (contractHash.Equals(UInt160.Zero))
            throw new ArgumentException("L1→L2 messaging contract hash must not be zero", nameof(contractHash));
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
            "message-router L1→L2 scan",
            ownsStore);
    }

    internal bool Matches(UInt160 contractHash, uint chainId)
        => chainId == _chainId && _core.ContractHash.Equals(contractHash);

    /// <summary>Load all discovered, not-yet-confirmed-consumed nonces from durable state.</summary>
    public IReadOnlyList<ulong> LoadTrackedNonces()
        => _core.LoadTrackedNonces(_noncePrefix, "message-router L1→L2");

    /// <summary>Persist a nonce before exposing it to the MessageRouter known-nonce set.</summary>
    public void TrackNonce(ulong nonce)
        => _core.TrackNonce(_noncePrefix, nonce, EncodingVersion);

    /// <summary>Forget a nonce after the L2 batcher has locally consumed the inbound message.</summary>
    public void ForgetNonce(ulong nonce)
        => _core.ForgetNonce(_noncePrefix, nonce);

    /// <summary>
    /// Scan finalized blocks from the durable cursor and register matching inbound message nonces.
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
                if (values.Count != 4)
                    throw new InvalidDataException(
                        $"{EventName} in {transactionHash} has a non-canonical state payload");
                var eventChainId = L1BlockEventScannerCore.ParseStackUInt32(values[0], "L1ToL2Enqueued.targetChainId");
                var nonce = L1BlockEventScannerCore.ParseStackUInt64(values[1], "L1ToL2Enqueued.nonce");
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
