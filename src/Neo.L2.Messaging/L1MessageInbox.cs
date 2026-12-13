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
    // ValueTuple compares the unsigned source first and the nonce second.
    private readonly SortedDictionary<(uint Source, ulong Nonce), CrossChainMessage> _pending = new();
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
            if (!_pending.TryAdd(key, message.Snapshot()))
                throw new InvalidOperationException($"Message ({key.SourceChainId},{key.Nonce}) is already pending");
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
            var n = Math.Min(max, _pending.Count);
            if (n == 0) return Array.Empty<CrossChainMessage>();

            var drainAll = n == _pending.Count;
            var result = new CrossChainMessage[n];
            var index = 0;
            foreach (var pair in _pending)
            {
                result[index++] = pair.Value;
                if (index == n) break;
            }
            foreach (var message in result)
            {
                var key = (message.SourceChainId, message.Nonce);
                if (!drainAll) _pending.Remove(key);
                _reserved.Add(key, message.Snapshot());
            }
            if (drainAll) _pending.Clear();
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
                if (_pending.TryGetValue(key, out var pending) && !pending.Equals(message))
                    throw new InvalidDataException(
                        $"L1 message ({key.Item1},{key.Item2}) differs from its ready entry");

                toConsume.Add((key, new UInt256(message.MessageHash.GetSpan()), pending is not null));
            }

            foreach (var (key, messageHash, wasPending) in toConsume)
            {
                if (wasPending) _pending.Remove(key);
                _reserved.Remove(key);
                _consumed.Add(key, messageHash);
            }
        }
    }

    internal void ConfirmValidatedCalls(ValidatedL1Calls calls)
    {
        lock (_gate)
        {
            var additions = 0;
            foreach (var (nonce, hash) in calls.Items)
            {
                var key = (0u, nonce);
                if (_consumed.TryGetValue(key, out var prior))
                {
                    if (!prior.Equals(hash))
                        throw new InvalidDataException($"L1 message (0,{nonce}) conflicts with its consumed hash");
                    continue;
                }

                // The public in-memory inbox accepts synthetic messages. Their
                // declared hash alone cannot establish equality with a durable call.
                if ((_reserved.TryGetValue(key, out var current) || _pending.TryGetValue(key, out current))
                    && (!current.MessageHash.Equals(hash) || !State.MessageHasher.HashMessage(current).Equals(hash)))
                    throw new InvalidDataException($"L1 message (0,{nonce}) conflicts with the inbox");
                additions++;
            }

            if (additions == 0) return;
            _consumed.EnsureCapacity(checked(_consumed.Count + additions));
            foreach (var (nonce, hash) in calls.Items)
            {
                var key = (0u, nonce);
                if (_pending.Count != 0) _pending.Remove(key);
                _reserved.Remove(key);
                _consumed.TryAdd(key, hash);
            }
        }
    }

    internal void RestoreRevertedCalls(uint chainId, IReadOnlyList<CrossChainMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var snapshot = messages.ToArray();
        lock (_gate)
        {
            var seen = new HashSet<ulong>();
            for (var i = 0; i < snapshot.Length; i++)
            {
                var message = snapshot[i];
                if (message is null || message.SourceChainId != 0 || message.TargetChainId != chainId
                    || message.MessageType != MessageType.Call || !seen.Add(message.Nonce)
                    || !State.MessageHasher.HashMessage(message).Equals(message.MessageHash))
                    throw new InvalidDataException("Invalid or duplicate reverted L1 call");
                var key = (message.SourceChainId, message.Nonce);
                if ((_consumed.TryGetValue(key, out var hash) && !hash.Equals(message.MessageHash))
                    || (_reserved.TryGetValue(key, out var reserved) && !reserved.Equals(message))
                    || (_pending.TryGetValue(key, out var pending) && !pending.Equals(message)))
                    throw new InvalidDataException($"Reverted call {message.Nonce} conflicts with the inbox");
                snapshot[i] = message.Snapshot();
            }
            foreach (var message in snapshot)
            {
                var key = (message.SourceChainId, message.Nonce);
                _consumed.Remove(key);
                _reserved.Remove(key);
                _pending.TryAdd(key, message);
            }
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
                if (_pending.ContainsKey(key))
                    throw new InvalidOperationException(
                        $"L1 message ({key.Item1},{key.Item2}) is already ready");
                toRelease.Add((key, reserved));
            }

            foreach (var (key, reserved) in toRelease)
            {
                _reserved.Remove(key);
                _pending.Add(key, reserved);
            }
        }
    }

    /// <summary>True if a (source, nonce) pair was confirmed from a durable batch.</summary>
    public bool HasConsumed(uint sourceChainId, ulong nonce)
    {
        lock (_gate)
            return _consumed.ContainsKey((sourceChainId, nonce));
    }
}
