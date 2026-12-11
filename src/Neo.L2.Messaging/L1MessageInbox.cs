namespace Neo.L2.Messaging;

/// <summary>
/// In-memory L1 → L2 message inbox used by tests and the devnet boot path.
/// </summary>
/// <remarks>
/// Per doc.md §15.1, the L2 batch must include each L1 message at most once. Dequeue reserves
/// messages; only <see cref="ConfirmConsumed"/> retires them, while
/// <see cref="ReleaseReservations"/> returns them to the deterministic ready set.
/// </remarks>
public sealed class L1MessageInbox
{
    private readonly Lock _gate = new();
    private readonly Queue<CrossChainMessage> _pending = new();
    private readonly HashSet<(uint, ulong)> _pendingKeys = new();
    private readonly Dictionary<(uint, ulong), CrossChainMessage> _reserved = new();
    private readonly Dictionary<(uint, ulong), UInt256> _consumed = new();

    /// <summary>Number of ready messages currently buffered.</summary>
    public int PendingCount
    {
        get { lock (_gate) return _pending.Count; }
    }

    /// <summary>Number of messages reserved for an unfinished sealed batch.</summary>
    public int ReservedCount
    {
        get { lock (_gate) return _reserved.Count; }
    }

    /// <summary>Number of messages confirmed from durable batches.</summary>
    public int ConsumedCount
    {
        get { lock (_gate) return _consumed.Count; }
    }

    /// <summary>Append a fresh inbound message. Throws if the same (source, nonce) already arrived.</summary>
    public void Enqueue(CrossChainMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        lock (_gate)
        {
            var key = (message.SourceChainId, message.Nonce);
            if (_consumed.ContainsKey(key))
                throw new InvalidOperationException($"Message ({key.SourceChainId},{key.Nonce}) was already consumed");
            if (_reserved.ContainsKey(key))
                throw new InvalidOperationException($"Message ({key.SourceChainId},{key.Nonce}) is already reserved");
            if (!_pendingKeys.Add(key))
                throw new InvalidOperationException($"Message ({key.SourceChainId},{key.Nonce}) is already pending");
            _pending.Enqueue(message);
        }
    }

    /// <summary>Reserve up to <paramref name="max"/> messages for a sealed batch.</summary>
    /// <remarks>
    /// The lowest-ordered <paramref name="max"/> messages (by source chain ID, then nonce
    /// ascending) are selected across the <em>entire</em> ready set, not just the FIFO front.
    /// This guarantees that two L2 nodes reconstructing the same batch from the same set of
    /// pending L1 messages select the same subset and produce the same <c>L1MessageHash</c>,
    /// regardless of arrival timing.
    /// </remarks>
    public IReadOnlyList<CrossChainMessage> Dequeue(int max)
    {
        if (max < 0) throw new ArgumentOutOfRangeException(nameof(max));
        if (max == 0) return Array.Empty<CrossChainMessage>();
        lock (_gate)
        {
            var pendingCount = _pending.Count;
            var n = Math.Min(max, pendingCount);
            if (n == 0) return Array.Empty<CrossChainMessage>();

            var fifo = _pending.ToArray();
            var sorted = (CrossChainMessage[])fifo.Clone();
            Array.Sort(sorted, static (a, b) =>
            {
                var chainCompare = a.SourceChainId.CompareTo(b.SourceChainId);
                return chainCompare != 0 ? chainCompare : a.Nonce.CompareTo(b.Nonce);
            });

            var result = new CrossChainMessage[n];
            var selected = new HashSet<(uint, ulong)>();
            for (var i = 0; i < n; i++)
            {
                result[i] = sorted[i];
                var key = (result[i].SourceChainId, result[i].Nonce);
                selected.Add(key);
                _pendingKeys.Remove(key);
                _reserved.Add(key, result[i]);
            }

            _pending.Clear();
            if (n < pendingCount)
            {
                foreach (var msg in fifo)
                {
                    if (!selected.Contains((msg.SourceChainId, msg.Nonce)))
                        _pending.Enqueue(msg);
                }
            }
            return result;
        }
    }

    /// <summary>
    /// Confirm exact messages from a durable batch. Unknown messages are accepted as recovery
    /// tombstones so startup reconciliation also removes matching ready entries.
    /// </summary>
    public void ConfirmConsumed(IReadOnlyList<CrossChainMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        lock (_gate)
        {
            var seenKeys = new HashSet<(uint, ulong)>();
            var pendingLookup = _pending.ToDictionary(m => (m.SourceChainId, m.Nonce));
            var toConsume = new List<((uint, ulong) Key, UInt256 MessageHash, bool WasPending)>(messages.Count);

            foreach (var message in messages)
            {
                ArgumentNullException.ThrowIfNull(message);
                ArgumentNullException.ThrowIfNull(message.MessageHash);
                var key = (message.SourceChainId, message.Nonce);
                if (!seenKeys.Add(key))
                    throw new InvalidDataException($"Duplicate L1 message ({key.Item1},{key.Item2}) in confirm batch");
                if (_consumed.TryGetValue(key, out var consumedHash))
                {
                    if (!consumedHash.Equals(message.MessageHash))
                        throw new InvalidDataException(
                            $"L1 message ({key.Item1},{key.Item2}) conflicts with its consumed hash");
                    continue;
                }
                if (_reserved.TryGetValue(key, out var reserved) && !reserved.Equals(message))
                    throw new InvalidDataException(
                        $"L1 message ({key.Item1},{key.Item2}) differs from its reservation");
                if (pendingLookup.TryGetValue(key, out var pending) && !pending.Equals(message))
                    throw new InvalidDataException(
                        $"L1 message ({key.Item1},{key.Item2}) differs from its ready entry");

                toConsume.Add((key, message.MessageHash, pending is not null));
            }

            var removePending = false;
            foreach (var (key, messageHash, wasPending) in toConsume)
            {
                removePending |= wasPending;
                _pendingKeys.Remove(key);
                _reserved.Remove(key);
                _consumed.Add(key, messageHash);
            }
            if (removePending) RebuildPendingFromKeys();
        }
    }

    /// <summary>Release exact reservations after a failed seal without consuming them.</summary>
    public void ReleaseReservations(IReadOnlyList<CrossChainMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        lock (_gate)
        {
            var seenKeys = new HashSet<(uint, ulong)>();
            var toRelease = new List<((uint, ulong) Key, CrossChainMessage Reserved)>(messages.Count);

            foreach (var message in messages)
            {
                ArgumentNullException.ThrowIfNull(message);
                ArgumentNullException.ThrowIfNull(message.MessageHash);
                var key = (message.SourceChainId, message.Nonce);
                if (!seenKeys.Add(key))
                    throw new InvalidDataException($"Duplicate L1 message ({key.Item1},{key.Item2}) in release batch");
                if (_consumed.TryGetValue(key, out var consumedHash))
                {
                    if (!consumedHash.Equals(message.MessageHash))
                        throw new InvalidDataException(
                            $"L1 message ({key.Item1},{key.Item2}) conflicts with its consumed hash");
                    continue;
                }
                if (!_reserved.TryGetValue(key, out var reserved)) continue;
                if (!reserved.Equals(message))
                    throw new InvalidDataException(
                        $"L1 message ({key.Item1},{key.Item2}) differs from its reservation");
                if (_pendingKeys.Contains(key))
                    throw new InvalidOperationException(
                        $"L1 message ({key.Item1},{key.Item2}) is already ready");
                toRelease.Add((key, reserved));
            }

            foreach (var (key, reserved) in toRelease)
            {
                _reserved.Remove(key);
                _pendingKeys.Add(key);
                _pending.Enqueue(reserved);
            }
        }
    }

    /// <summary>True if a (source, nonce) pair was confirmed from a durable batch.</summary>
    public bool HasConsumed(uint sourceChainId, ulong nonce)
    {
        lock (_gate)
            return _consumed.ContainsKey((sourceChainId, nonce));
    }

    private void RebuildPendingFromKeys()
    {
        var remaining = _pending
            .Where(message => _pendingKeys.Contains((message.SourceChainId, message.Nonce)))
            .ToArray();
        _pending.Clear();
        foreach (var message in remaining) _pending.Enqueue(message);
    }
}
