using Neo.L2.State;

namespace Neo.L2.Bridge;

/// <summary>SharedBridge deposit reservation and rollback state for one L2 chain.</summary>
/// <remarks>See doc.md §10.1 and §11. The scanner owns the durable nonce index.</remarks>
internal sealed class SharedBridgeDepositQueue(
    uint chainId, UInt160 receiver, RpcSharedBridgeDepositScanner? scanner = null)
{
    private const int MaxConsumedCache = 100_000;
    private readonly Lock _gate = new();
    private readonly Dictionary<ulong, CrossChainMessage> _ready = new();
    private readonly Dictionary<ulong, CrossChainMessage> _reserved = new();
    private readonly Dictionary<ulong, UInt256?> _consumed = new();
    private readonly Queue<ulong> _consumedOrder = new();
    // Each word remembers 64 evicted nonces. Retiring a fingerprint must
    // never allow a late replay from a restored event cursor.
    private readonly NonceBitmap<uint> _retired = new();
    // RPC discovery can run far ahead of materialization. Synchronous reads
    // only visit ready entries, while RPC reads must respect every known gap.
    private readonly NonceIndex _discovered = new();
    private readonly NonceIndex _readyOrder = new();

    private sealed class NonceIndex
    {
        private readonly SortedSet<ulong> _nonces = new();
        private WeakReference<DepositProcessor>? _reader;
        private ulong _candidate;

        internal int Count => _nonces.Count;
        internal bool Contains(ulong nonce) => _nonces.Contains(nonce);
        internal void Remove(ulong nonce) => _nonces.Remove(nonce);

        internal void Track(ulong nonce)
        {
            if (_nonces.Add(nonce)) _candidate = Math.Min(_candidate, nonce);
        }

        internal IEnumerable<ulong> Candidates(DepositProcessor? processor) =>
            processor is null ? _nonces : Unprocessed(processor);

        // Only skip a prefix already claimed by this processor. A late arrival
        // rewinds the lower bound. Failed validation leaves the first gap open.
        // The queue lock precedes the short processor membership check.
        private IEnumerable<ulong> Unprocessed(DepositProcessor processor)
        {
            if (_reader is null || !_reader.TryGetTarget(out var previous) || previous != processor)
            {
                _reader = new(processor);
                _candidate = 0;
            }
            var inPrefix = true;
            foreach (var nonce in _nonces.GetViewBetween(_candidate, ulong.MaxValue))
            {
                if (inPrefix) _candidate = nonce;
                if (processor.HasConsumed(0, nonce)) continue;
                inPrefix = false;
                yield return nonce;
            }
        }
    }

    internal int ReadyCount { get { lock (_gate) return _ready.Count; } }
    internal int ReservedCount { get { lock (_gate) return _reserved.Count; } }
    internal int ConsumedCount { get { lock (_gate) return _consumed.Count; } }

    private bool IsConsumed(ulong nonce)
        => _consumed.ContainsKey(nonce) || _retired.Contains(chainId, nonce);

    internal void Discover(ulong nonce)
    {
        lock (_gate)
        {
            if (IsConsumed(nonce))
            {
                scanner?.ForgetNonce(nonce);
                return;
            }
            if (!_reserved.ContainsKey(nonce)) _discovered.Track(nonce);
        }
    }

    internal ulong[] PendingReads(int maxMessages, DepositProcessor? processor = null)
    {
        lock (_gate)
        {
            // Released and restored messages already occupy slots in the prefix.
            return _discovered.Candidates(processor).Take(maxMessages)
                .Where(nonce => !_ready.ContainsKey(nonce)).ToArray();
        }
    }

    internal bool TryEnqueue(CrossChainMessage message)
    {
        lock (_gate)
        {
            if (IsConsumed(message.Nonce) || _reserved.ContainsKey(message.Nonce)) return false;
            if (scanner is not null && !_discovered.Contains(message.Nonce)) return false;
            _readyOrder.Track(message.Nonce);
            return _ready.TryAdd(message.Nonce, message);
        }
    }

    internal IReadOnlyList<CrossChainMessage> Read(int maxMessages, bool reserve, DepositProcessor? processor = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxMessages);
        if (maxMessages == 0) return [];
        lock (_gate)
            return Select(_readyOrder, maxMessages, reserve, processor)
                ?? throw new InvalidOperationException("Ready index refers to a missing deposit");
    }

    // Verify the complete RPC selection and reserve it under the same lock.
    // Missing records require another fetch before any entry can move.
    internal IReadOnlyList<CrossChainMessage>? TryReadPrefix(int maxMessages, DepositProcessor? processor)
    {
        lock (_gate)
            return Select(_discovered, maxMessages, reserve: processor is null, processor);
    }

    private IReadOnlyList<CrossChainMessage>? Select(
        NonceIndex index, int maxMessages, bool reserve, DepositProcessor? processor)
    {
        if (index.Count == 0) return [];
        var selected = new List<CrossChainMessage>(processor is null ? Math.Min(index.Count, maxMessages) : 0);
        foreach (var nonce in index.Candidates(processor))
        {
            if (!_ready.TryGetValue(nonce, out var message)) return null;
            selected.Add(message.Snapshot());
            if (selected.Count == maxMessages) break;
        }
        if (reserve)
        {
            foreach (var message in selected)
            {
                _discovered.Remove(message.Nonce);
                _readyOrder.Remove(message.Nonce);
                if (!_ready.Remove(message.Nonce, out var original))
                    throw new InvalidOperationException("Selected deposit disappeared during reservation");
                _reserved.Add(message.Nonce, original);
            }
        }
        return selected;
    }

    internal void Confirm(ulong nonce)
    {
        lock (_gate)
        {
            scanner?.ForgetNonce(nonce);
            _discovered.Remove(nonce);
            if (IsConsumed(nonce)) return;
            _reserved.Remove(nonce, out var reserved);
            _readyOrder.Remove(nonce);
            _ready.Remove(nonce, out var ready);
            // Offline replay can confirm a nonce before its record is materialized.
            _consumed.Add(nonce, (reserved ?? ready)?.MessageHash);
            if (scanner is null) return;
            _consumedOrder.Enqueue(nonce);
            if (_consumed.Count <= MaxConsumedCache) return;
            var oldest = _consumedOrder.Dequeue();
            _consumed.Remove(oldest);
            _retired.Add(chainId, oldest);
        }
    }

    internal void Release(IEnumerable<ulong> nonces)
    {
        ArgumentNullException.ThrowIfNull(nonces);
        lock (_gate)
        {
            foreach (var nonce in nonces)
            {
                if (!_reserved.Remove(nonce, out var message)) continue;
                if (scanner is not null) _discovered.Track(nonce);
                _readyOrder.Track(nonce);
                _ready.Add(nonce, message);
            }
        }
    }

    internal void Restore(uint targetChainId, IReadOnlyList<CrossChainMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (targetChainId != chainId) throw new InvalidDataException("Deposit rollback belongs to another chain");
        if (messages.Count == 0) return;
        var deposits = messages.ToArray();
        var seen = new HashSet<ulong>();
        for (var i = 0; i < deposits.Length; i++)
        {
            var message = deposits[i];
            if (message is null || message.SourceChainId != 0 || message.TargetChainId != chainId
                || message.MessageType != MessageType.Deposit || !receiver.Equals(message.Receiver)
                || message.Nonce == 0 || !seen.Add(message.Nonce)
                || !MessageHasher.HashMessage(message).Equals(message.MessageHash))
                throw new InvalidDataException("Invalid or duplicate reverted SharedBridge deposit");
            _ = DepositPayload.Decode(message.Payload.Span);
            deposits[i] = message.Snapshot();
        }

        lock (_gate)
        {
            foreach (var message in deposits)
            {
                var nonce = message.Nonce;
                if ((_ready.TryGetValue(nonce, out var ready) && !ready.Equals(message))
                    || (_reserved.TryGetValue(nonce, out var reserved) && !reserved.Equals(message))
                    || (_consumed.TryGetValue(nonce, out var hash) && hash is not null && !hash.Equals(message.MessageHash)))
                    throw new InvalidDataException($"Reverted deposit {nonce} conflicts with the source");
            }
            // The cursor may have advanced beyond these events. Restore durable
            // tracking before exposing any of them to the batcher.
            foreach (var message in deposits) scanner?.TrackNonce(message.Nonce);
            foreach (var message in deposits)
            {
                _retired.Remove(chainId, message.Nonce);
                if (scanner is not null) _discovered.Track(message.Nonce);
                _readyOrder.Track(message.Nonce);
                _consumed.Remove(message.Nonce);
                _reserved.Remove(message.Nonce);
                _ready[message.Nonce] = message;
            }
            // Remove retired generations before the same nonce can be confirmed again.
            var count = _consumedOrder.Count;
            for (var i = 0; i < count; i++)
            {
                var nonce = _consumedOrder.Dequeue();
                if (_consumed.ContainsKey(nonce)) _consumedOrder.Enqueue(nonce);
            }
        }
    }
}
