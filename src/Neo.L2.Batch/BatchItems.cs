using System.Collections;

namespace Neo.L2.Batch;

/// <summary>
/// A fixed prefix of privately owned, append-only batch items. Public reads
/// copy just the requested element, including its mutable Neo fields.
/// </summary>
/// <remarks>See doc.md §7.2 and §8.1.</remarks>
internal sealed class BatchItems<T>(IReadOnlyList<T> owned, Func<T, T> copy) : IReadOnlyList<T>
{
    internal static BatchItems<T> Empty { get; } = new([], static item => item);

    public int Count { get; } = owned.Count;
    public T this[int index] => copy(ReadOwned(index));

    // Only for synchronous reads in the batch codec and transaction decoder.
    // Never pass an owned value to an adapter or retain it in a public result.
    internal T ReadOwned(int index)
    {
        if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
        return owned[index];
    }

    public IEnumerator<T> GetEnumerator()
    {
        for (var i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal static BatchItems<T> Capture(IReadOnlyList<T> source, Func<T, T> snapshot, string parameter)
    {
        if (source is BatchItems<T> captured) return captured;
        var count = source.Count;
        if (count == 0) return Empty;
        var items = new T[count];
        for (var i = 0; i < items.Length; i++)
        {
            var item = source[i];
            if (item is null) throw new ArgumentException($"{parameter}[{i}] is null", parameter);
            items[i] = snapshot(item);
        }
        return new BatchItems<T>(items, snapshot);
    }
}
