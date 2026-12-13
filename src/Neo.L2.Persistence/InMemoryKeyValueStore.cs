using Neo.L2;
using Neo.L2.State;

namespace Neo.L2.Persistence;

/// <summary>
/// In-process <see cref="IL2KeyValueStore"/> backed by a sorted dictionary keyed on
/// lexicographic byte comparison. Suitable for tests, dev-nets, and single-node demos.
/// Production wires <see cref="RocksDbKeyValueStore"/> for durable persistence.
/// </summary>
/// <remarks>
/// See doc.md §7.3 and §8. Concurrent access uses a single lock — adequate for the moderate write rate L2
/// stores see in tests + dev-nets. Production traffic patterns are served better by
/// RocksDB's per-column-family locking, which is why this class is not the production
/// default.
/// </remarks>
public sealed class InMemoryKeyValueStore : IAtomicL2KeyValueStore, IRevisionCheckedStore
{
    private readonly Lock _gate = new();
    private bool _frozen;
    private KeyPrefixRevisions _revisions;

    long IKeyPrefixRevisionSource.GetPrefixRevision(ReadOnlySpan<byte> prefix)
    {
        lock (_gate) return _revisions.Observe(prefix);
    }

    private SortedDictionary<byte[], byte[]> _data = new(LexicographicByteArrayComparer.Instance);

    // A batch seals its private store before computing the post-state root.
    // The same gate covers the last write and all later publication attempts.
    internal void Freeze()
    {
        lock (_gate) _frozen = true;
    }

    private void EnsureWritable()
    {
        if (_frozen) throw new InvalidOperationException("The staged execution state is frozen");
    }

    /// <inheritdoc />
    public long Count
    {
        get { lock (_gate) return _data.Count; }
    }

    /// <inheritdoc />
    public void Put(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
    {
        if (key.Length == 0)
            throw new ArgumentOutOfRangeException(nameof(key), "key must be non-empty");
        var keyArr = key.ToArray();
        var valArr = value.ToArray();
        lock (_gate)
        {
            EnsureWritable();
            _revisions.Changed(keyArr);
            _data[keyArr] = valArr;
        }
    }

    /// <inheritdoc />
    public bool TryPut(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
    {
        if (key.Length == 0)
            throw new ArgumentOutOfRangeException(nameof(key), "key must be non-empty");
        var keyArr = key.ToArray();
        var valueArr = value.ToArray();
        lock (_gate)
        {
            EnsureWritable();
            if (_data.ContainsKey(keyArr)) return false;
            _revisions.Changed(keyArr);
            _data.Add(keyArr, valueArr);
            return true;
        }
    }

    /// <inheritdoc />
    public bool CompareExchange(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> expectedValue,
        ReadOnlySpan<byte> newValue)
    {
        if (key.Length == 0)
            throw new ArgumentOutOfRangeException(nameof(key), "key must be non-empty");
        var keyArr = key.ToArray();
        lock (_gate)
        {
            EnsureWritable();
            if (!_data.TryGetValue(keyArr, out var current)
                || !current.AsSpan().SequenceEqual(expectedValue))
                return false;
            _revisions.Changed(keyArr);
            _data[keyArr] = newValue.ToArray();
            return true;
        }
    }

    /// <inheritdoc />
    public byte[]? Get(ReadOnlySpan<byte> key)
    {
        var keyArr = key.ToArray();
        lock (_gate)
        {
            return _data.TryGetValue(keyArr, out var value) ? (byte[])value.Clone() : null;
        }
    }

    /// <inheritdoc />
    public bool Delete(ReadOnlySpan<byte> key)
    {
        var keyArr = key.ToArray();
        lock (_gate)
        {
            EnsureWritable();
            if (!_data.Remove(keyArr)) return false;
            _revisions.Changed(keyArr);
            return true;
        }
    }

    /// <inheritdoc />
    public bool Contains(ReadOnlySpan<byte> key)
    {
        var keyArr = key.ToArray();
        lock (_gate) return _data.ContainsKey(keyArr);
    }

    /// <inheritdoc />
    public bool CompareExchangeBatch(
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? ExpectedValue)> conditions,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? Value)> mutations)
        => CompareExchangeCore(default, null, conditions, mutations);

    bool IRevisionCheckedStore.CompareExchangeAtRevision(
        ReadOnlySpan<byte> prefix, long revision,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? ExpectedValue)> conditions,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? Value)> mutations)
        => CompareExchangeCore(prefix, revision, conditions, mutations);

    private bool CompareExchangeCore(
        ReadOnlySpan<byte> prefix, long? revision,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? ExpectedValue)> conditions,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? Value)> mutations)
    {
        var expected = AtomicBatchValidator.Materialize(conditions, nameof(conditions));
        var replacement = AtomicBatchValidator.Materialize(mutations, nameof(mutations));
        lock (_gate)
        {
            EnsureWritable();
            if (revision.HasValue && _revisions.Observe(prefix) != revision.Value)
                throw new InvalidOperationException("Store history changed before the conditional write");
            foreach (var condition in expected)
            {
                var exists = _data.TryGetValue(condition.Key, out var current);
                if (condition.Value is null)
                {
                    if (exists) return false;
                }
                else if (!exists || !current!.AsSpan().SequenceEqual(condition.Value))
                {
                    return false;
                }
            }
            foreach (var mutation in replacement)
            {
                _revisions.Changed(mutation.Key);
                if (mutation.Value is null)
                    _data.Remove(mutation.Key);
                else
                    _data[mutation.Key] = mutation.Value;
            }
            return true;
        }
    }

    /// <inheritdoc />
    public void ReplaceAll(
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> entries)
    {
        var replacement = AtomicReplacementValidator.Materialize(entries);
        lock (_gate)
        {
            EnsureWritable();
            _revisions.Replaced();
            _data = replacement;
        }
    }

    /// <inheritdoc />
    public bool CompareExchangeAll(
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> expectedEntries,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> replacementEntries)
    {
        var expected = AtomicReplacementValidator.Materialize(expectedEntries);
        var replacement = AtomicReplacementValidator.Materialize(replacementEntries);
        lock (_gate)
        {
            EnsureWritable();
            if (!AtomicReplacementValidator.ContentEquals(_data, expected)) return false;
            _revisions.Replaced();
            _data = replacement;
            return true;
        }
    }

    // Stored buffers never escape and writes replace them instead of mutating
    // them. Copy the tree structure for each owner while sharing immutable bytes.
    private SortedDictionary<byte[], byte[]> CopyTree()
    {
        lock (_gate) return new SortedDictionary<byte[], byte[]>(_data, _data.Comparer);
    }

    internal static (InMemoryKeyValueStore State, Func<bool> TryCommit) ForkFrom(
        RocksDbKeyValueStore source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var staged = new InMemoryKeyValueStore();
        // Only the built-in RocksDB iterator guarantees fresh, privately owned
        // buffers. Never adopt arrays from a caller-supplied store or enumerable.
        foreach (var (key, value) in source.EnumeratePrefix([]))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (key.Length == 0) throw new InvalidDataException("Empty key in RocksDB execution state");
            staged._data.Add(key, value);
        }

        var before = staged.CopyTree();
        bool TryCommit()
        {
            staged.Freeze();
            return source.CompareExchangeSnapshot(before, staged._data, cancellationToken);
        }
        return (staged, TryCommit);
    }

    internal (InMemoryKeyValueStore State, Func<bool> TryCommit) Fork()
    {
        var before = CopyTree();
        var staged = new InMemoryKeyValueStore
        {
            _data = new SortedDictionary<byte[], byte[]>(before, before.Comparer),
        };

        bool TryCommit()
        {
            // A component may retain its staged store. Detach the tree before
            // publication so later writes to that instance cannot change live state.
            var after = staged.CopyTree();
            lock (_gate)
            {
                EnsureWritable();
                if (!AtomicReplacementValidator.ContentEquals(_data, before)) return false;
                _revisions.Replaced();
                _data = after;
                return true;
            }
        }

        return (staged, TryCommit);
    }

    /// <inheritdoc />
    public IEnumerable<(byte[] Key, byte[] Value)> EnumeratePrefix(ReadOnlySpan<byte> prefix)
        // Materialize the span on the heap before delegating to the iterator — a
        // ReadOnlySpan<byte> can't cross a yield boundary.
        => EnumerateSnapshot(prefix.ToArray());

    /// <inheritdoc />
    public IEnumerable<byte[]> EnumeratePrefixKeys(ReadOnlySpan<byte> prefix)
        => EnumerateSnapshot(prefix.ToArray(), keysOnly: true).Select(static pair => pair.Key);

    /// <inheritdoc />
    public IEnumerable<(byte[] Key, byte[] Value)> EnumerateRange(
        ReadOnlySpan<byte> startInclusive,
        ReadOnlySpan<byte> endExclusive)
        => EnumerateRangeSnapshot(startInclusive.ToArray(), endExclusive.ToArray());

    /// <inheritdoc />
    public IEnumerable<(byte[] Key, byte[] Value)> EnumerateReverse(ReadOnlySpan<byte> startInclusive)
        => EnumerateReverseSnapshot(startInclusive.ToArray());

    private IEnumerable<(byte[] Key, byte[] Value)> EnumerateReverseSnapshot(byte[] startInclusive)
    {
        List<KeyValuePair<byte[], byte[]>> snapshot = [];
        lock (_gate)
        {
            foreach (var kv in _data)
            {
                if (startInclusive.Length > 0
                    && kv.Key.AsSpan().SequenceCompareTo(startInclusive) > 0)
                {
                    break;
                }
                snapshot.Add(kv);
            }
        }
        for (var i = snapshot.Count - 1; i >= 0; i--)
            yield return ((byte[])snapshot[i].Key.Clone(), (byte[])snapshot[i].Value.Clone());
    }

    // Only the canonical reducer receives these buffers. Public enumerators
    // always return copies, even when a store is frozen.
    internal UInt256 ComputeMerkleRoot(CancellationToken cancellationToken)
        => KeyedStateMerkleTree.ComputeSortedRoot(EntriesForHashing(), cancellationToken);

    internal UInt256 ComputeStoreRoot(CancellationToken cancellationToken)
        => KeyedStateMerkleTree.ComputeSortedStoreRoot(EntriesForHashing(), cancellationToken);

    internal IReadOnlyList<UInt256>? ProveByKey(ReadOnlyMemory<byte> key)
        => KeyedStateMerkleTree.ProveSortedByKey(EntriesForHashing(), key);

    private IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> EntriesForHashing()
    {
        IEnumerable<KeyValuePair<byte[], byte[]>> snapshot;
        lock (_gate) snapshot = _frozen ? _data : _data.ToArray();
        foreach (var pair in snapshot) yield return (pair.Key, pair.Value);
    }

    private IEnumerable<(byte[] Key, byte[] Value)> EnumerateSnapshot(byte[] prefix, bool keysOnly = false)
    {
        // Snapshot under the lock to avoid holding it across the yield boundary; defensive
        // copies on every yielded entry so caller mutations can't reach the store.
        if (prefix.Length == 0)
        {
            KeyValuePair<byte[], byte[]>[] entries;
            lock (_gate) entries = _data.ToArray();
            foreach (var entry in entries)
                yield return ((byte[])entry.Key.Clone(), keysOnly ? [] : (byte[])entry.Value.Clone());
            yield break;
        }

        List<KeyValuePair<byte[], byte[]>> snapshot = [];
        lock (_gate)
        {
            foreach (var entry in _data)
            {
                if (entry.Key.AsSpan().SequenceCompareTo(prefix) < 0) continue;
                if (!entry.Key.AsSpan().StartsWith(prefix)) break;
                snapshot.Add(entry);
            }
        }
        foreach (var kv in snapshot)
            yield return ((byte[])kv.Key.Clone(), keysOnly ? [] : (byte[])kv.Value.Clone());
    }

    private IEnumerable<(byte[] Key, byte[] Value)> EnumerateRangeSnapshot(
        byte[] startInclusive,
        byte[] endExclusive)
    {
        List<KeyValuePair<byte[], byte[]>> snapshot = [];
        lock (_gate)
        {
            foreach (var kv in _data)
            {
                if (startInclusive.Length > 0
                    && kv.Key.AsSpan().SequenceCompareTo(startInclusive) < 0)
                {
                    continue;
                }
                if (endExclusive.Length > 0
                    && kv.Key.AsSpan().SequenceCompareTo(endExclusive) >= 0)
                {
                    break;
                }
                snapshot.Add(kv);
            }
        }
        foreach (var kv in snapshot)
            yield return ((byte[])kv.Key.Clone(), (byte[])kv.Value.Clone());
    }

    /// <inheritdoc />
    public void Dispose() { /* no-op for the in-memory backend */ }
}
