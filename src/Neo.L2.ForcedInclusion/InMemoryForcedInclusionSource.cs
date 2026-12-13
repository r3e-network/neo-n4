using System.Buffers.Binary;
using Neo.L2.Batch;
using Neo.L2.Persistence;
using Neo.L2.Telemetry;

namespace Neo.L2.ForcedInclusion;

/// <summary>A local forced queue with durable consumption and rollback records.</summary>
/// <remarks>
/// See doc.md §15.4. Ordinary pending entries must be seeded again after a restart.
/// Reverted entries retain their original sender, transaction and deadline.
/// </remarks>
public sealed class InMemoryForcedInclusionSource : IRevertibleForcedInclusionSource, IDisposable
{
    private readonly Lock _gate = new();
    private readonly SortedDictionary<ulong, ForcedInclusionEntry> _pending = new();
    private readonly IL2KeyValueStore _consumed;
    private readonly bool _ownsConsumed;
    private readonly IL2Metrics _metrics;
    private bool _disposed;

    /// <inheritdoc />
    public uint ChainId { get; }

    /// <summary>Construct with an in-memory consumed-nonce store. Suitable for tests + devnets.</summary>
    public InMemoryForcedInclusionSource(uint chainId, IL2Metrics? metrics = null)
        : this(chainId, new InMemoryKeyValueStore(), ownsConsumed: true, metrics) { }

    /// <summary>
    /// Construct with a caller-supplied IL2KeyValueStore for the consumed-nonce set —
    /// production wires <see cref="RocksDbKeyValueStore"/> here.
    /// </summary>
    public InMemoryForcedInclusionSource(uint chainId, IL2KeyValueStore consumed, bool ownsConsumed = false, IL2Metrics? metrics = null)
    {
        ArgumentNullException.ThrowIfNull(consumed);
        ChainId = ChainIdValidator.ValidateL2(chainId);
        _consumed = consumed;
        _ownsConsumed = ownsConsumed;
        _metrics = metrics ?? NoOpMetrics.Instance;
        var prefix = QueuePrefix("FIRQ"u8);
        foreach (var (key, value) in _consumed.EnumeratePrefix(prefix))
        {
            if (key.Length == sizeof(ulong)) continue; // A legacy bare nonce can equal the prefix.
            if (key.Length != prefix.Length + sizeof(ulong) || value.Length != UInt256.Length)
                throw new InvalidDataException("Malformed restored forced-inclusion record");
            var nonce = BinaryPrimitives.ReadUInt64LittleEndian(key.AsSpan(prefix.Length));
            if (!_consumed.Contains(NonceKey(nonce)))
                _pending.Add(nonce, ReadArchived(nonce, new UInt256(value)));
        }
    }

    private byte[] QueuePrefix(ReadOnlySpan<byte> tag)
    {
        byte[] prefix = new byte[8];
        tag.CopyTo(prefix);
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(4), ChainId);
        return prefix;
    }

    private byte[] QueueKey(ReadOnlySpan<byte> tag, ulong nonce) => [.. QueuePrefix(tag), .. NonceKey(nonce)];

    private ForcedInclusionEntry ReadArchived(ulong nonce, UInt256 expected)
    {
        var bytes = _consumed.Get(QueueKey("FIQA"u8, nonce))
            ?? throw new InvalidDataException($"Missing archived forced transaction for nonce {nonce}");
        var entry = RpcForcedInclusionSource.DecodeEntry(nonce, bytes);
        if (!entry.TxHash.Equals(expected))
            throw new InvalidDataException($"Archived forced transaction differs at nonce {nonce}");
        return entry;
    }

    /// <inheritdoc />
    public void RestoreRevertedTransactions(uint chainId, IReadOnlyList<(ulong Nonce, UInt256 TxHash)> transactions)
    {
        ArgumentNullException.ThrowIfNull(transactions);
        if (chainId != ChainId) throw new ArgumentException("Forced-inclusion chain mismatch", nameof(chainId));
        var captured = ForcedQueueChanges.Capture(transactions, static item => item);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var restored = new List<ForcedInclusionEntry>(captured.Count);
            var changes = new List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?)>(checked(2 * captured.Count));
            foreach (var (nonce, hash) in captured)
            {
                var entry = ReadArchived(nonce, hash);
                if (_pending.TryGetValue(nonce, out var pending) && !entry.Equals(pending))
                    throw new InvalidDataException($"Conflicting pending forced transaction for nonce {nonce}");
                restored.Add(entry);
                changes.Add((QueueKey("FIRQ"u8, nonce), hash.GetSpan().ToArray()));
                changes.Add((NonceKey(nonce), null));
            }
            ForcedQueueChanges.Apply(_consumed, changes);
            foreach (var entry in restored) _pending[entry.Nonce] = entry;
        }
    }

    private static byte[] NonceKey(ulong nonce)
    {
        var key = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(key, nonce);
        // Defensive against an empty-key rejection: nonce 0 would yield 8 zero bytes,
        // which IL2KeyValueStore.Put accepts (it's only zero-LENGTH keys that are
        // rejected). Pin the assumption here so a refactor that changes the key
        // encoding has to reckon with it.
        return key;
    }

    /// <summary>Number of entries that have not yet been drained or consumed.</summary>
    public int PendingCount
    {
        get
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _pending.Count;
            }
        }
    }

    /// <summary>Add an entry to the queue (simulates an L1-side enqueue).</summary>
    public void Enqueue(ForcedInclusionEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(entry.Sender);
        ArgumentNullException.ThrowIfNull(entry.TxHash);
        if (entry.SerializedTx.Length is 0 or > TransactionHasher.MaxSerializedTransactionBytes)
            throw new ArgumentException("Invalid forced transaction length", nameof(entry));
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_consumed.Contains(NonceKey(entry.Nonce)))
                throw new InvalidOperationException($"nonce {entry.Nonce} already consumed");
            if (_pending.ContainsKey(entry.Nonce))
                throw new InvalidOperationException($"nonce {entry.Nonce} already pending");
            var snapshot = entry.Snapshot();
            var key = QueueKey("FIQA"u8, entry.Nonce);
            var bytes = snapshot.Encode();
            if (!_consumed.TryPut(key, bytes) && !bytes.AsSpan().SequenceEqual(_consumed.Get(key)))
                throw new InvalidDataException($"Conflicting archived forced transaction for nonce {entry.Nonce}");
            _pending.Add(entry.Nonce, snapshot);
        }
        // SafeIncrementCounter: the enqueue is committed before the metric fires; a
        // metric throw must not surface as a caller-visible "enqueue failed". See
        // iter-162/163 fix.
        _metrics.SafeIncrementCounter(MetricNames.ForcedInclusionObserved);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ForcedInclusionEntry>> DrainAsync(int max, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(max);
        ForcedInclusionEntry[] result;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (max == 0) return new ValueTask<IReadOnlyList<ForcedInclusionEntry>>(Array.Empty<ForcedInclusionEntry>());
            var n = Math.Min(max, _pending.Count);
            if (n == 0) return new ValueTask<IReadOnlyList<ForcedInclusionEntry>>(Array.Empty<ForcedInclusionEntry>());
            result = new ForcedInclusionEntry[n];
            var i = 0;
            foreach (var entry in _pending.Values)
            {
                result[i++] = entry;
                if (i == n) break;
            }
        }
        // The queue owns immutable copies. Release the lock before copying payloads.
        for (var i = 0; i < result.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result[i] = result[i].Snapshot();
        }
        return new ValueTask<IReadOnlyList<ForcedInclusionEntry>>(result);
    }

    /// <inheritdoc />
    public ValueTask ConfirmConsumedAsync(ulong nonce, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_pending.ContainsKey(nonce))
                throw new InvalidOperationException($"nonce {nonce} not pending");
            MarkConsumed([nonce]);
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask AcknowledgeFinalizedAsync(
        IReadOnlyList<ForcedInclusionConsumptionProof> proofs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proofs);
        cancellationToken.ThrowIfCancellationRequested();
        var captured = ForcedQueueChanges.Capture(proofs, static proof => (proof.Nonce, proof.TxHash));
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // After a restart the transient queue may be empty. Match the
            // archived transaction against the proof before acknowledging it.
            foreach (var (nonce, hash) in captured)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReadArchived(nonce, hash);
            }
            cancellationToken.ThrowIfCancellationRequested();
            MarkConsumed(captured.Keys);
        }
        return ValueTask.CompletedTask;
    }

    private void MarkConsumed(IReadOnlyCollection<ulong> nonces)
    {
        var changes = new List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?)>(checked(2 * nonces.Count));
        foreach (var nonce in nonces)
        {
            changes.Add((NonceKey(nonce), new byte[] { 1 }));
            changes.Add((QueueKey("FIRQ"u8, nonce), null));
        }
        ForcedQueueChanges.Apply(_consumed, changes);
        foreach (var nonce in nonces) _pending.Remove(nonce);
    }

    /// <inheritdoc />
    public ValueTask<bool> HasOverdueEntryAsync(uint nowUnixSeconds, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            foreach (var entry in _pending.Values)
            {
                if (nowUnixSeconds >= entry.DeadlineUnixSeconds) return new ValueTask<bool>(true);
            }
            return new ValueTask<bool>(false);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_ownsConsumed) _consumed.Dispose();
        }
    }
}
