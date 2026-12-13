namespace Neo.L2.Persistence;

/// <summary>
/// Optional in-process change tracking for derived indexes. A read registers
/// the prefix under the backend's write lock. Each subsequent mutation of a
/// matching key advances its revision once, including each key in an atomic
/// batch. Whole-store replacements invalidate every observed prefix.
/// </summary>
/// <remarks>
/// Revisions are local to one store instance and never persisted. A failed
/// write may invalidate a revision but must never hide a successful write.
/// </remarks>
internal interface IKeyPrefixRevisionSource
{
    long GetPrefixRevision(ReadOnlySpan<byte> prefix);
}

/// <summary>Check a derived index revision under the same lock as the conditional write.</summary>
/// <remarks>See doc.md §7.5 and §10.1.</remarks>
internal interface IRevisionCheckedStore : IKeyPrefixRevisionSource, IAtomicL2KeyValueStore
{
    bool CompareExchangeAtRevision(
        ReadOnlySpan<byte> prefix, long revision,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? ExpectedValue)> conditions,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? Value)> mutations);
}

// All accesses use the backend's existing writer lock. Stores without an
// active consumer allocate no counters and skip prefix comparisons.
internal struct KeyPrefixRevisions
{
    private sealed class Counter(byte[] prefix)
    {
        internal readonly byte[] Prefix = prefix;
        internal long Revision;
    }

    private List<Counter>? _counters;

    internal long Observe(ReadOnlySpan<byte> prefix)
    {
        _counters ??= [];
        foreach (var counter in _counters)
            if (prefix.SequenceEqual(counter.Prefix)) return counter.Revision;
        _counters.Add(new Counter(prefix.ToArray()));
        return 0;
    }

    internal readonly void Changed(ReadOnlySpan<byte> key)
    {
        if (_counters is null) return;
        foreach (var counter in _counters)
            if (key.StartsWith(counter.Prefix)) counter.Revision++;
    }

    internal readonly void Replaced()
    {
        if (_counters is null) return;
        foreach (var counter in _counters) counter.Revision++;
    }
}
