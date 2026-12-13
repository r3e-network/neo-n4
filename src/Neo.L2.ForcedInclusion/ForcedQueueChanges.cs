using Neo.L2.Persistence;

namespace Neo.L2.ForcedInclusion;

/// <summary>Capture one validated set of queue identities and apply its durable changes together.</summary>
/// <remarks>See doc.md §8.3 and §15.4.</remarks>
internal static class ForcedQueueChanges
{
    internal static Dictionary<ulong, UInt256> Capture<T>(
        IReadOnlyList<T> entries, Func<T, (ulong Nonce, UInt256 Hash)> identity)
    {
        var expected = entries.Count;
        var captured = new Dictionary<ulong, UInt256>();
        foreach (var item in entries)
        {
            if (captured.Count >= expected)
                throw new InvalidDataException("Forced-inclusion selection exceeded its reported count");
            ArgumentNullException.ThrowIfNull(item);
            var (nonce, hash) = identity(item);
            ArgumentNullException.ThrowIfNull(hash);
            if (!captured.TryAdd(nonce, new UInt256(hash.GetSpan())))
                throw new InvalidDataException($"Duplicate forced-inclusion nonce {nonce}");
        }
        if (captured.Count != expected)
            throw new InvalidDataException("Forced-inclusion selection changed during capture");
        return captured;
    }

    internal static void Apply(IL2KeyValueStore store,
        IReadOnlyList<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? Value)> changes,
        IReadOnlyList<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? Expected)>? conditions = null)
    {
        if (changes.Count == 0) return;
        if (store is IAtomicL2KeyValueStore atomic)
        {
            if (!atomic.CompareExchangeBatch(conditions ?? [], changes))
                throw new InvalidOperationException("Forced-inclusion records changed during the queue update");
            return;
        }

        // Custom non-atomic stores require an exclusive writer. Keep the replay
        // identity or consumption marker durable before removing its predecessor.
        if (conditions is not null)
        {
            foreach (var (key, expected) in conditions)
            {
                var actual = store.Get(key.Span);
                if (expected.HasValue
                    ? actual is null || !expected.Value.Span.SequenceEqual(actual)
                    : actual is not null)
                    throw new InvalidOperationException("Forced-inclusion records changed during the queue update");
            }
        }
        foreach (var (key, value) in changes)
        {
            if (value.HasValue) store.Put(key.Span, value.Value.Span);
            else store.Delete(key.Span);
        }
    }
}
