namespace Neo.L2.Executor;

/// <summary>
/// Tracks in-flight transactions and the most recent receipts on one executor instance.
/// This window is local to the process and is independent of durable inbox replay checks.
/// </summary>
/// <remarks>See <c>doc.md</c> §7.2 and §8.1.</remarks>
internal sealed class TransactionNonceWindow(int capacity = 100_000)
{
    private readonly int _capacity = capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));
    private readonly Lock _gate = new();
    // Null marks a completed receipt. A live reservation identifies its batch.
    private readonly Dictionary<(UInt160 Sender, uint Nonce), Reservation?> _known = [];
    private readonly Queue<(UInt160 Sender, uint Nonce)> _completed = new();

    public Reservation? TryReserve(UInt160 sender, uint nonce, NeoBatchTransaction? batch = null)
    {
        // A transaction adapter may retain and reuse the sender after this
        // reservation. Dictionary and FIFO keys must remain stable until eviction.
        var key = (new UInt160(sender.GetSpan()), nonce);
        lock (_gate)
        {
            if (_known.TryGetValue(key, out var current))
            {
                // An overlapping attempt may still abort. Its provisional nonce
                // cannot determine a consensus receipt in a different batch.
                if (batch is not null && current is not null && !current.BelongsTo(batch))
                    throw new InvalidOperationException("sender nonce is reserved by another in-flight execution");
                return null;
            }
            var reservation = new Reservation(this, key, batch);
            _known.Add(key, reservation);
            return reservation;
        }
    }

    private void Finish((UInt160 Sender, uint Nonce) key, bool consumed)
    {
        lock (_gate)
        {
            if (!consumed)
            {
                _known.Remove(key);
                return;
            }

            // Only finished receipts enter the FIFO. A cancelled attempt must never
            // evict its own retry, and an active attempt must stay reserved.
            _known[key] = null;
            _completed.Enqueue(key);
            if (_completed.Count > _capacity)
                _known.Remove(_completed.Dequeue());
        }
    }

    internal sealed class Reservation(
        TransactionNonceWindow owner, (UInt160 Sender, uint Nonce) key, NeoBatchTransaction? batch) : IDisposable
    {
        private TransactionNonceWindow? _owner = owner;
        private bool _consumed;

        internal bool BelongsTo(NeoBatchTransaction candidate) => ReferenceEquals(batch, candidate);

        public void Consume()
        {
            batch?.Hold(this);
            _consumed = true;
        }

        public void Dispose()
        {
            if (!_consumed || batch is null) Finish(_consumed);
        }

        internal void Finish(bool consumed) => Interlocked.Exchange(ref _owner, null)?.Finish(key, consumed);
    }
}
