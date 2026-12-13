namespace Neo.L2.Bridge;

/// <summary>
/// In-process <see cref="ISharedBridgeDepositSource"/> for tests and the local devnet.
/// Operators inject pre-built <see cref="SharedBridgeDepositRecord"/> values the same way
/// production materializes them from <c>GetDeposit</c>.
/// </summary>
public sealed class InMemorySharedBridgeDepositSource : IIndexedDepositSource, IRevertibleL1MessageSource
{
    private readonly UInt160 _l2BridgeHash;
    private readonly SharedBridgeDepositQueue _queue;

    /// <summary>Construct for one L2 chain.</summary>
    public InMemorySharedBridgeDepositSource(uint chainId, UInt160 l2BridgeHash)
    {
        ArgumentNullException.ThrowIfNull(l2BridgeHash);
        if (chainId == 0)
            throw new ArgumentOutOfRangeException(nameof(chainId), "chain id 0 is reserved for L1");
        if (l2BridgeHash.Equals(UInt160.Zero))
            throw new ArgumentException("L2 bridge hash must be non-zero", nameof(l2BridgeHash));
        ChainId = chainId;
        _l2BridgeHash = new UInt160(l2BridgeHash.GetSpan());
        _queue = new SharedBridgeDepositQueue(chainId, _l2BridgeHash);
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
        if (!_queue.TryEnqueue(message))
            throw new InvalidOperationException(
                $"deposit nonce {record.Nonce} is already tracked for chain {ChainId}");
        return message.Snapshot();
    }

    /// <inheritdoc />
    public ValueTask<int> ScanAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(0);
    }

    IReadOnlyList<CrossChainMessage> IIndexedDepositSource.PeekUnprocessed(DepositProcessor processor, int maxMessages)
    {
        return _queue.Read(maxMessages, reserve: false, processor);
    }

    /// <inheritdoc />
    public IReadOnlyList<CrossChainMessage> Peek(int maxMessages)
    {
        return _queue.Read(maxMessages, reserve: false);
    }

    /// <inheritdoc />
    public IReadOnlyList<CrossChainMessage> Drain(int maxMessages)
    {
        return _queue.Read(maxMessages, reserve: true);
    }

    /// <inheritdoc />
    public void ConfirmConsumed(ulong nonce)
    {
        _queue.Confirm(nonce);
    }

    /// <inheritdoc />
    public void ReleaseReservations(IEnumerable<ulong> nonces)
    {
        _queue.Release(nonces);
    }

    void IRevertibleL1MessageSource.RestoreRevertedMessages(uint chainId, IReadOnlyList<CrossChainMessage> messages)
    {
        _queue.Restore(chainId, messages);
    }
}
