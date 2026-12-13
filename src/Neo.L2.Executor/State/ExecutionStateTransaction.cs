using System.Runtime.CompilerServices;
using Neo.L2.Executor.Effects;
using Neo.L2.Persistence;

namespace Neo.L2.Executor.State;

/// <summary>
/// Read-through transaction overlay for an <see cref="IL2KeyValueStore"/>. Mutations remain
/// isolated until <see cref="Commit"/> and are discarded by <see cref="Rollback"/>.
/// </summary>
/// <remarks>See <c>doc.md</c> §7.3 and §8.1.</remarks>
public sealed class ExecutionStateTransaction : IL2KeyValueStore
{
    private static readonly ConditionalWeakTable<IL2KeyValueStore, object> CommitGates = new();

    private readonly IL2KeyValueStore _backing;
    private readonly SortedDictionary<byte[], PendingChange> _changes = new(LexicographicByteArrayComparer.Instance);
    private readonly object _gate = new();
    private TransactionStatus _status;

    /// <summary>Create an isolated transaction over <paramref name="backing"/>.</summary>
    public ExecutionStateTransaction(IL2KeyValueStore backing)
    {
        ArgumentNullException.ThrowIfNull(backing);
        _backing = backing;
    }

    /// <summary>Number of keys visible through the overlay.</summary>
    public long Count
    {
        get
        {
            lock (_gate)
            {
                EnsureReadable();
                if (_changes.Count == 0) return _backing.Count;
                return Merge(_backing.EnumeratePrefix([]), [], []).LongCount();
            }
        }
    }

    /// <summary>True after storage changes have been committed.</summary>
    public bool IsCommitted
    {
        get { lock (_gate) return _status == TransactionStatus.Committed; }
    }

    /// <inheritdoc />
    public void Put(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
        => StageWrite(key, value, WriteCondition.Unconditional);

    /// <inheritdoc />
    public bool TryPut(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
        => StageWrite(key, value, WriteCondition.Absent);

    /// <inheritdoc />
    public bool CompareExchange(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> expectedValue,
        ReadOnlySpan<byte> newValue)
        => StageWrite(key, newValue, WriteCondition.Equal, expectedValue);

    private bool StageWrite(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value,
        WriteCondition condition, ReadOnlySpan<byte> expected = default)
    {
        if (key.IsEmpty)
            throw new ArgumentOutOfRangeException(nameof(key), "key must be non-empty");
        lock (_gate)
        {
            EnsureActive();
            var keyBytes = key.ToArray();
            // A conditional write must guard the exact bytes it tested. A second
            // backing read could silently adopt another writer's intervening value.
            var current = Lookup(keyBytes, out var change);
            if (condition == WriteCondition.Absent && current is not null) return false;
            if (condition == WriteCondition.Equal && (current is null || !current.AsSpan().SequenceEqual(expected)))
                return false;
            if (change is null)
                _changes.Add(keyBytes, new PendingChange(current, value.ToArray()));
            else
                change.CurrentValue = value.ToArray();
            return true;
        }
    }

    /// <inheritdoc />
    public byte[]? Get(ReadOnlySpan<byte> key)
    {
        lock (_gate)
        {
            EnsureReadable();
            return _changes.Count != 0 && _changes.TryGetValue(key.ToArray(), out var change)
                ? change.CurrentValue?.ToArray()
                : _backing.Get(key);
        }
    }

    /// <inheritdoc />
    public bool Delete(ReadOnlySpan<byte> key)
    {
        if (key.IsEmpty) return false;
        lock (_gate)
        {
            EnsureActive();
            var keyBytes = key.ToArray();
            var current = Lookup(keyBytes, out var change);
            if (current is null) return false;
            if (change is null)
                _changes.Add(keyBytes, new PendingChange(current, null));
            else
                change.CurrentValue = null;
            return true;
        }
    }

    /// <inheritdoc />
    public bool Contains(ReadOnlySpan<byte> key)
    {
        lock (_gate)
        {
            EnsureReadable();
            return _changes.Count != 0 && _changes.TryGetValue(key.ToArray(), out var change)
                ? change.CurrentValue is not null
                : _backing.Contains(key);
        }
    }

    /// <inheritdoc />
    public IEnumerable<(byte[] Key, byte[] Value)> EnumeratePrefix(ReadOnlySpan<byte> prefix)
    {
        lock (_gate)
        {
            EnsureReadable();
            var rows = _backing.EnumeratePrefix(prefix);
            if (_changes.Count == 0) return rows.ToArray();
            return Merge(rows, prefix.ToArray(), [], matchPrefix: true).ToArray();
        }
    }

    /// <inheritdoc />
    public IEnumerable<(byte[] Key, byte[] Value)> EnumerateRange(
        ReadOnlySpan<byte> startInclusive,
        ReadOnlySpan<byte> endExclusive)
        => RangeSnapshot(startInclusive, endExclusive);

    /// <inheritdoc />
    public IEnumerable<(byte[] Key, byte[] Value)> EnumerateReverse(ReadOnlySpan<byte> startInclusive)
    {
        // Appending a zero byte gives the first key strictly greater than this
        // exact key. Longer keys with the same prefix must stay outside the scan.
        var end = startInclusive.IsEmpty ? [] : new byte[checked(startInclusive.Length + 1)];
        startInclusive.CopyTo(end);
        var snapshot = RangeSnapshot([], end);
        Array.Reverse(snapshot);
        return snapshot;
    }

    private (byte[] Key, byte[] Value)[] RangeSnapshot(
        ReadOnlySpan<byte> startInclusive, ReadOnlySpan<byte> endExclusive)
    {
        lock (_gate)
        {
            EnsureReadable();
            var rows = _backing.EnumerateRange(startInclusive, endExclusive);
            if (_changes.Count == 0) return rows.ToArray();
            return Merge(rows, startInclusive.ToArray(), endExclusive.ToArray()).ToArray();
        }
    }

    // Both inputs are in unsigned byte order. Consume this iterator under _gate
    // so the returned snapshot stays stable across subsequent writes and rollback.
    private IEnumerable<(byte[] Key, byte[] Value)> Merge(
        IEnumerable<(byte[] Key, byte[] Value)> rows, byte[] start, byte[] end, bool matchPrefix = false)
    {
        using var backing = rows.GetEnumerator();
        var hasRow = backing.MoveNext();
        foreach (var (key, change) in _changes)
        {
            if (key.AsSpan().SequenceCompareTo(start) < 0) continue;
            if (matchPrefix && !key.AsSpan().StartsWith(start)) break;
            if (end.Length > 0 && key.AsSpan().SequenceCompareTo(end) >= 0) break;

            while (hasRow && backing.Current.Key.AsSpan().SequenceCompareTo(key) < 0)
            {
                yield return backing.Current;
                hasRow = backing.MoveNext();
            }
            if (hasRow && backing.Current.Key.AsSpan().SequenceEqual(key))
                hasRow = backing.MoveNext();

            // Backing rows are already defensive copies. Only staged rows still
            // reference transaction-owned buffers.
            if (change.CurrentValue is { } value)
                yield return (key.ToArray(), value.ToArray());
        }
        while (hasRow)
        {
            yield return backing.Current;
            hasRow = backing.MoveNext();
        }
    }

    /// <summary>Snapshot canonical net transitions without committing them.</summary>
    public IReadOnlyList<CanonicalStorageChange> GetChanges()
    {
        lock (_gate)
        {
            EnsureReadable();
            return _changes
                .Where(static entry => entry.Value.HasNetChange)
                .Select(static entry => new CanonicalStorageChange
                {
                    Key = entry.Key.ToArray(),
                    Operation = Classify(entry.Value),
                    OldValue = CopyOptional(entry.Value.OriginalValue),
                    NewValue = CopyOptional(entry.Value.CurrentValue),
                })
                .ToArray();
        }
    }

    /// <summary>
    /// Recheck the first observed value of every staged key, even if later writes
    /// cancelled its net effect. Atomic stores check conditions and apply the net
    /// transitions together. Other stores use serialized validation and compensation.
    /// </summary>
    public void Commit()
    {
        lock (_gate)
        {
            EnsureActive();
            if (_changes.Count > 0)
            {
                var commitGate = CommitGates.GetValue(_backing, static _ => new object());
                lock (commitGate)
                {
                    if (_backing is IAtomicL2KeyValueStore atomic)
                    {
                        var conditions = _changes.Select(static entry =>
                            ((ReadOnlyMemory<byte>)entry.Key, Optional(entry.Value.OriginalValue)));
                        var mutations = _changes.Where(static entry => entry.Value.HasNetChange)
                            .Select(static entry => ((ReadOnlyMemory<byte>)entry.Key, Optional(entry.Value.CurrentValue)));
                        if (!atomic.CompareExchangeBatch(conditions, mutations))
                            throw new InvalidOperationException(
                                "execution state changed concurrently during atomic commit");
                    }
                    else
                    {
                        CommitWithCompensation();
                    }
                }
            }
            _status = TransactionStatus.Committed;
        }
    }

    private void CommitWithCompensation()
    {
        foreach (var (key, change) in _changes)
        {
            if (!BytesEqual(_backing.Get(key), change.OriginalValue))
                throw new InvalidOperationException(
                    $"execution state changed concurrently for key {Convert.ToHexString(key)}");
        }

        var changes = GetChanges();
        var applied = 0;
        try
        {
            for (; applied < changes.Count; applied++)
                Apply(changes[applied]);
        }
        catch (Exception commitError)
        {
            List<Exception>? errors = null;
            while (applied > 0)
            {
                try { Restore(changes[--applied]); }
                catch (Exception rollbackError)
                {
                    errors ??= [commitError];
                    errors.Add(rollbackError);
                }
            }
            if (errors is not null)
                throw new AggregateException("execution state commit and compensating rollback both failed", errors);
            throw;
        }
    }

    /// <summary>Discard every staged transition.</summary>
    public void Rollback()
    {
        lock (_gate)
        {
            if (_status != TransactionStatus.Active) return;
            _changes.Clear();
            _status = TransactionStatus.RolledBack;
        }
    }

    /// <inheritdoc />
    public void Dispose() => Rollback();

    private byte[]? Lookup(byte[] key, out PendingChange? change)
        => _changes.TryGetValue(key, out change) ? change.CurrentValue : _backing.Get(key);

    private void Apply(CanonicalStorageChange change)
    {
        if (change.Operation != CanonicalStorageOperation.Delete)
            _backing.Put(change.Key.Span, change.NewValue!.Value.Span);
        else
            _backing.Delete(change.Key.Span);
    }

    private void Restore(CanonicalStorageChange change)
    {
        if (change.OldValue.HasValue)
            _backing.Put(change.Key.Span, change.OldValue.Value.Span);
        else
            _backing.Delete(change.Key.Span);
    }

    private static bool BytesEqual(byte[]? left, byte[]? right)
        => left is null ? right is null : right is not null && left.AsSpan().SequenceEqual(right);

    private static ReadOnlyMemory<byte>? Optional(byte[]? value)
    {
        if (value is null) return null;
        return new ReadOnlyMemory<byte>(value);
    }

    private static ReadOnlyMemory<byte>? CopyOptional(byte[]? value)
    {
        if (value is null) return null;
        return new ReadOnlyMemory<byte>(value.ToArray());
    }

    private void EnsureActive()
    {
        if (_status != TransactionStatus.Active)
            throw new InvalidOperationException($"execution state transaction is {_status}");
    }

    private void EnsureReadable()
    {
        if (_status == TransactionStatus.RolledBack)
            throw new InvalidOperationException("execution state transaction was rolled back");
    }

    private static CanonicalStorageOperation Classify(PendingChange change)
    {
        if (change.OriginalValue is null) return CanonicalStorageOperation.Add;
        if (change.CurrentValue is null) return CanonicalStorageOperation.Delete;
        return CanonicalStorageOperation.Update;
    }

    private sealed class PendingChange(byte[]? originalValue, byte[]? currentValue)
    {
        public byte[]? OriginalValue { get; } = originalValue;
        public byte[]? CurrentValue { get; set; } = currentValue;
        public bool HasNetChange => !BytesEqual(OriginalValue, CurrentValue);
    }

    private enum WriteCondition : byte
    {
        Unconditional,
        Absent,
        Equal,
    }

    private enum TransactionStatus : byte
    {
        Active,
        Committed,
        RolledBack,
    }
}
