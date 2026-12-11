using System.Text;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;

namespace Neo.L2.ForcedInclusion;

/// <summary>
/// Durable Neo L1 event scanner for <c>NeoHub.ForcedInclusion.ForcedTxEnqueued</c>.
/// </summary>
/// <remarks>
/// See doc.md §15.4. Each observed nonce is synchronously persisted before the block cursor,
/// so a process crash can only replay a block; it cannot advance past an undiscoverable entry.
/// The scanner verifies the persisted block hash before resuming and fails closed on a reorg.
/// </remarks>
public sealed class RpcForcedInclusionEventScanner : IDisposable
{
    private const byte EncodingVersion = 1;
    private const byte CursorTag = 0;
    private const byte NonceTag = 1;
    private const string EventName = "ForcedTxEnqueued";
    private const string ConsolidatedEventName = "ForcedTransactionEnqueued";
    private static readonly byte[] Namespace = Encoding.ASCII.GetBytes("neo-n4:forced-inclusion-events:v1:");

    private readonly uint _chainId;
    private readonly byte[] _noncePrefix;
    private readonly L1BlockEventScannerCore _core;

    /// <summary>
    /// Construct a durable scanner over a key-value store.
    /// When <paramref name="ownsStore"/> is true, <see cref="Dispose"/> disposes the store.
    /// </summary>
    public RpcForcedInclusionEventScanner(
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
            throw new ArgumentException("forced-inclusion contract hash must not be zero", nameof(contractHash));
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
            "forced-inclusion scan",
            ownsStore);
    }

    /// <summary>Load all discovered, not-yet-confirmed-consumed nonces from durable state.</summary>
    public IReadOnlyList<ulong> LoadTrackedNonces()
        => _core.LoadTrackedNonces(_noncePrefix, "forced-inclusion");

    /// <summary>Persist a nonce before exposing it to the in-memory batch source.</summary>
    public void TrackNonce(ulong nonce)
        => _core.TrackNonce(_noncePrefix, nonce, EncodingVersion);

    /// <summary>Forget a nonce only after L1 confirms it consumed.</summary>
    public void ForgetNonce(ulong nonce)
        => _core.ForgetNonce(_noncePrefix, nonce);

    /// <summary>
    /// Scan finalized blocks from the durable cursor and register matching nonces.
    /// Returns the number of blocks committed to the cursor during this call.
    /// </summary>
    public ValueTask<int> ScanAsync(
        Action<ulong> registerNonce,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(registerNonce);
        return _core.ScanAsync(
            static eventName =>
                string.Equals(eventName, EventName, StringComparison.Ordinal)
                || string.Equals(eventName, ConsolidatedEventName, StringComparison.Ordinal),
            (transactionHash, eventName, values, _) =>
            {
                if (values.Count != 4)
                    throw new InvalidDataException(
                        $"{eventName} in {transactionHash} has a non-canonical state payload");
                var eventChainId = L1BlockEventScannerCore.ParseStackUInt32(values[0], $"{eventName}.chainId");
                var nonce = L1BlockEventScannerCore.ParseStackUInt64(values[1], $"{eventName}.nonce");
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
