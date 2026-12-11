using System.Collections.Concurrent;

namespace Neo.L2.Bridge;

/// <summary>
/// In-process <see cref="ISharedBridgeDepositSource"/> for tests and the local devnet.
/// Operators inject pre-built <see cref="SharedBridgeDepositRecord"/> values the same way
/// production materializes them from <c>GetDeposit</c>.
/// </summary>
public sealed class InMemorySharedBridgeDepositSource : ISharedBridgeDepositSource
{
    private readonly UInt160 _l2BridgeHash;
    private readonly SortedDictionary<ulong, CrossChainMessage> _ready = new();
    private readonly Dictionary<ulong, CrossChainMessage> _reserved = new();
    private readonly HashSet<ulong> _consumed = new();
    private readonly Lock _gate = new();

    /// <summary>Construct for one L2 chain.</summary>
    public InMemorySharedBridgeDepositSource(uint chainId, UInt160 l2BridgeHash)
    {
        ArgumentNullException.ThrowIfNull(l2BridgeHash);
        if (chainId == 0)
            throw new ArgumentOutOfRangeException(nameof(chainId), "chain id 0 is reserved for L1");
        if (l2BridgeHash.Equals(UInt160.Zero))
            throw new ArgumentException("L2 bridge hash must be non-zero", nameof(l2BridgeHash));
        ChainId = chainId;
        _l2BridgeHash = l2BridgeHash;
    }

    /// <inheritdoc />
    public uint ChainId { get; }

    /// <summary>
    /// Enqueue a deposit as if SharedBridge had just finalized it. Throws on nonce replay
    /// against ready, reserved, or consumed sets.
    /// </summary>
    public CrossChainMessage Enqueue(SharedBridgeDepositRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Nonce == 0)
            throw new ArgumentException("deposit nonce must be non-zero", nameof(record));

        var message = record.ToCrossChainMessage(ChainId, _l2BridgeHash);
        lock (_gate)
        {
            if (_consumed.Contains(record.Nonce)
                || _ready.ContainsKey(record.Nonce)
                || _reserved.ContainsKey(record.Nonce))
                throw new InvalidOperationException(
                    $"deposit nonce {record.Nonce} is already tracked for chain {ChainId}");
            _ready[record.Nonce] = message;
        }
        return message;
    }

    /// <inheritdoc />
    public ValueTask<int> ScanAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(0);
    }

    /// <inheritdoc />
    public IReadOnlyList<CrossChainMessage> Peek(int maxMessages)
    {
        if (maxMessages < 0)
            throw new ArgumentOutOfRangeException(nameof(maxMessages));
        if (maxMessages == 0)
            return Array.Empty<CrossChainMessage>();

        lock (_gate)
        {
            if (_ready.Count == 0) return Array.Empty<CrossChainMessage>();
            var count = Math.Min(maxMessages, _ready.Count);
            var result = new CrossChainMessage[count];
            var i = 0;
            foreach (var pair in _ready)
            {
                if (i == count) break;
                result[i++] = pair.Value;
            }
            return result;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<CrossChainMessage> Drain(int maxMessages)
    {
        if (maxMessages < 0)
            throw new ArgumentOutOfRangeException(nameof(maxMessages));
        if (maxMessages == 0)
            return Array.Empty<CrossChainMessage>();

        lock (_gate)
        {
            if (_ready.Count == 0) return Array.Empty<CrossChainMessage>();
            var count = Math.Min(maxMessages, _ready.Count);
            var result = new CrossChainMessage[count];
            var nonces = new ulong[count];
            var i = 0;
            foreach (var pair in _ready)
            {
                if (i == count) break;
                nonces[i] = pair.Key;
                result[i] = pair.Value;
                i++;
            }
            for (var j = 0; j < count; j++)
            {
                var nonce = nonces[j];
                _ready.Remove(nonce);
                _reserved[nonce] = result[j];
            }
            return result;
        }
    }

    /// <inheritdoc />
    public void ConfirmConsumed(ulong nonce)
    {
        lock (_gate)
        {
            _ready.Remove(nonce);
            _reserved.Remove(nonce);
            _consumed.Add(nonce);
        }
    }

    /// <inheritdoc />
    public void ReleaseReservations(IEnumerable<ulong> nonces)
    {
        ArgumentNullException.ThrowIfNull(nonces);
        lock (_gate)
        {
            foreach (var nonce in nonces)
            {
                if (_consumed.Contains(nonce))
                    continue;
                if (_reserved.Remove(nonce, out var message))
                    _ready[nonce] = message;
            }
        }
    }
}
