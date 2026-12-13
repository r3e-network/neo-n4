using System.Text;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;

namespace Neo.L2.ForcedInclusion;

/// <summary>
/// Durable Neo L1 event scanner for <c>RollupHub.ForcedTransactionEnqueued</c> and legacy <c>ForcedTxEnqueued</c>.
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

    internal bool Matches(UInt160 contractHash, uint chainId)
        => _chainId == chainId && _core.ContractHash.Equals(contractHash);

    /// <summary>Load all discovered, not-yet-confirmed-consumed nonces from durable state.</summary>
    public IReadOnlyList<ulong> LoadTrackedNonces()
        => _core.LoadTrackedNonces(_noncePrefix, "forced-inclusion");

    /// <summary>Persist a nonce before exposing it to the in-memory batch source.</summary>
    public void TrackNonce(ulong nonce)
        => _core.TrackNonce(_noncePrefix, nonce, EncodingVersion);

    // Ordinary records keep the single-byte v1 marker. Restored records also
    // retain the transaction identity from the quarantined witness.
    internal IEnumerable<(ulong Nonce, UInt256? ExpectedHash)> LoadTrackedEntries()
    {
        foreach (var (key, value) in _core.Store.EnumeratePrefix(_noncePrefix))
        {
            var nonce = L1BlockEventScannerCore.DecodeNonceKey(key, _noncePrefix, "forced-inclusion");
            if (value.Length == 1 && value[0] == EncodingVersion)
                yield return (nonce, null);
            else if (value.Length == 1 + UInt256.Length && value[0] == 2)
                yield return (nonce, new UInt256(value.AsSpan(1)));
            else
                throw new InvalidDataException($"Invalid forced-inclusion tracking record for nonce {nonce}");
        }
    }

    private static byte[] RestoredValue(UInt256 hash) => [2, .. hash.GetSpan()];

    internal void RestoreNonces(IReadOnlyDictionary<ulong, UInt256> transactions)
    {
        var changes = new List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?)>(transactions.Count);
        var conditions = new List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?)>(transactions.Count);
        foreach (var (nonce, hash) in transactions)
        {
            var key = L1BlockEventScannerCore.BuildNonceKey(_noncePrefix, nonce);
            var current = _core.Store.Get(key);
            var value = RestoredValue(hash);
            if (current is not null and not [EncodingVersion] && !current.AsSpan().SequenceEqual(value))
                throw new InvalidDataException($"Conflicting durable forced-inclusion identity for nonce {nonce}");
            conditions.Add((key, current is null ? (ReadOnlyMemory<byte>?)null : current));
            changes.Add((key, value));
        }
        ForcedQueueChanges.Apply(_core.Store, changes, conditions);
    }

    // A late confirmation from an older source must not delete a newer
    // rollback identity, including one written by another scanner instance.
    internal void ForgetNonces(IReadOnlyList<ulong> nonces, IReadOnlyDictionary<ulong, UInt256?> known)
    {
        var changes = new List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?)>(nonces.Count);
        var conditions = new List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?)>(nonces.Count);
        foreach (var nonce in nonces)
        {
            if (!known.TryGetValue(nonce, out var hash)) continue;
            var key = L1BlockEventScannerCore.BuildNonceKey(_noncePrefix, nonce);
            byte[] expected = hash is null ? [EncodingVersion] : RestoredValue(hash);
            conditions.Add((key, expected));
            changes.Add((key, null));
        }
        ForcedQueueChanges.Apply(_core.Store, changes, conditions);
    }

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
