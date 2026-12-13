namespace Neo.L2.Messaging;

/// <summary>Retain unfinished L1 releases across attempts on one sequential drain.</summary>
/// <remarks>See doc.md §10.1 and §15.2. The owning drain serializes calls.</remarks>
internal sealed class L1ReservationRollback
{
    private readonly List<(Action<IReadOnlyList<CrossChainMessage>> Release,
        IReadOnlyList<CrossChainMessage> Items, bool Owned)> _pending = [];

    // Register before reading Count or indexing a provider-owned collection.
    // A rejected quota must not trigger an allocation based on that count.
    internal void Track(IReadOnlyList<CrossChainMessage> selection,
        Action<IReadOnlyList<CrossChainMessage>> release)
        => _pending.Add((release, selection, false));

    internal CrossChainMessage[] Capture(IReadOnlyList<CrossChainMessage> selection,
        Action<IReadOnlyList<CrossChainMessage>>? release, int quota, int source)
    {
        if (release is not null) Track(selection, release);
        var count = selection.Count;
        if (count < 0 || count > quota)
            throw new InvalidOperationException(
                $"L1 message drain[{source}] returned {count}, maximum is {quota}");
        var items = count == 0 ? Array.Empty<CrossChainMessage>() : new CrossChainMessage[count];
        for (var i = 0; i < items.Length; i++)
            items[i] = Copy(selection[i]);
        if (release is not null) _pending[^1] = (release, items, true);
        return items;
    }

    internal void Accept() => _pending.Clear();

    internal void Release(Exception? original = null)
    {
        List<Exception>? failures = null;
        for (var i = _pending.Count - 1; i >= 0; i--)
        {
            var (callback, items, owned) = _pending[i];
            try
            {
                if (!owned)
                {
                    items = items.Where(static item => item is not null).Select(Copy).ToArray();
                    _pending[i] = (callback, items, true);
                }
                var selection = items.Where(static item => item is not null).Select(Copy).ToArray();
                if (selection.Length != 0) callback(selection);
                _pending.RemoveAt(i);
            }
            catch (Exception error)
            {
                (failures ??= []).Add(error);
            }
        }
        if (failures is null) return;
        if (original is not null) failures.Insert(0, original);
        throw new AggregateException("L1 reservation release failed. Retry before polling new messages.", failures);
    }

    // Preserve malformed identities for the source's cleanup callback. Normal
    // validation still rejects them before a batch can be published.
    private static CrossChainMessage Copy(CrossChainMessage item)
    {
        if (item is null) return null!;
        if (item.Sender is not null && item.Receiver is not null && item.MessageHash is not null)
            return item.Snapshot();
        return item with
        {
            Sender = item.Sender is null ? null! : new UInt160(item.Sender.GetSpan()),
            Receiver = item.Receiver is null ? null! : new UInt160(item.Receiver.GetSpan()),
            MessageHash = item.MessageHash is null ? null! : new UInt256(item.MessageHash.GetSpan()),
            Payload = item.Payload.ToArray(),
        };
    }
}
