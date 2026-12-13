using Neo.L2.State;

namespace Neo.L2.Batch;

/// <summary>
/// In-progress batch state: blocks, transactions, withdrawals, and messages collected while
/// the L2 sequencer accumulates work. <see cref="BatchBuilder"/> mutates this; once sealed it
/// is converted to an immutable <see cref="SealedBatch"/>.
/// </summary>
/// <remarks>
/// See doc.md §7.2 (Batcher inputs/outputs). Adding an item captures its bytes
/// and addresses. Each collection view covers only the prefix present when
/// obtained. Read the property again to see later appends.
/// </remarks>
public sealed class L2Batch
{
    /// <summary>L2 chain identifier.</summary>
    public uint ChainId { get; }

    /// <summary>Sequence number of this batch on its chain.</summary>
    public ulong BatchNumber { get; }

    /// <summary>State root the executor must start from.</summary>
    public UInt256 PreStateRoot => new(_preStateRoot.GetSpan());

    /// <summary>Inclusive index of the first L2 block.</summary>
    public ulong FirstBlock { get; private set; }

    /// <summary>Inclusive index of the last L2 block; equals <see cref="FirstBlock"/> when only one block has been added.</summary>
    public ulong LastBlock { get; private set; }

    /// <summary>Block context committed at sealing time.</summary>
    public BatchBlockContext? BlockContext
    {
        get => _blockContext?.Snapshot();
        internal set
        {
            EnsureNotSealed();
            ArgumentNullException.ThrowIfNull(value);
            _blockContext = value.Snapshot();
        }
    }

    /// <summary>Ordered transactions that the executor will replay deterministically.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> Transactions =>
        _transactions.Count == 0 ? [] : new BatchItems<ReadOnlyMemory<byte>>(_transactions, static bytes => bytes.ToArray());

    /// <summary>L1 inbox messages that this batch consumes.</summary>
    public IReadOnlyList<CrossChainMessage> L1MessagesConsumed =>
        _l1Messages.Count == 0 ? [] : new BatchItems<CrossChainMessage>(_l1Messages, static message => message.Snapshot());

    /// <summary>
    /// Per-block attribution of <see cref="Transactions"/> in execution order. Transactions added
    /// before the first <see cref="AddBlock"/> call (forced-inclusion entries) are attributed to
    /// the first block.
    /// </summary>
    /// <remarks>See doc.md §7.2.</remarks>
    public IReadOnlyList<L2BatchBlock> BlockTimeline => BuildBlockTimeline();

    /// <summary>Withdrawals emitted in this batch (inserted into the withdrawal Merkle tree).</summary>
    public IReadOnlyList<WithdrawalRequest> Withdrawals =>
        _withdrawals.Count == 0 ? [] : new BatchItems<WithdrawalRequest>(_withdrawals, WithdrawalTree.Snapshot);

    /// <summary>L2 → L1 messages emitted in this batch.</summary>
    public IReadOnlyList<CrossChainMessage> L2ToL1Messages =>
        _l2ToL1.Count == 0 ? [] : new BatchItems<CrossChainMessage>(_l2ToL1, static message => message.Snapshot());

    /// <summary>L2 → L2 messages emitted in this batch.</summary>
    public IReadOnlyList<CrossChainMessage> L2ToL2Messages =>
        _l2ToL2.Count == 0 ? [] : new BatchItems<CrossChainMessage>(_l2ToL2, static message => message.Snapshot());

    private readonly UInt256 _preStateRoot;
    private BatchBlockContext? _blockContext;
    private readonly List<ReadOnlyMemory<byte>> _transactions = new();
    private readonly List<CrossChainMessage> _l1Messages = new();
    private readonly List<WithdrawalRequest> _withdrawals = new();
    private readonly List<CrossChainMessage> _l2ToL1 = new();
    private readonly List<CrossChainMessage> _l2ToL2 = new();
    private readonly List<(ulong Index, ulong Timestamp, int FirstTxPos)> _blockRuns = new();
    private bool _sealed;

    /// <summary>
    /// Construct a new in-progress batch at <paramref name="firstBlock"/> with starting
    /// <paramref name="preStateRoot"/>.
    /// </summary>
    public L2Batch(uint chainId, ulong batchNumber, ulong firstBlock, UInt256 preStateRoot)
    {
        ArgumentNullException.ThrowIfNull(preStateRoot);
        ChainId = chainId;
        BatchNumber = batchNumber;
        FirstBlock = firstBlock;
        LastBlock = firstBlock;
        _preStateRoot = new UInt256(preStateRoot.GetSpan());
    }

    /// <summary>True once <see cref="Seal"/> has been invoked. After sealing, no more content can be added.</summary>
    public bool IsSealed => _sealed;

    /// <summary>Number of transactions accumulated so far.</summary>
    public int TransactionCount => _transactions.Count;

    internal void AddBlock(ulong blockIndex, ulong blockTimestamp)
    {
        EnsureNotSealed();
        if (blockIndex < FirstBlock)
            throw new ArgumentOutOfRangeException(nameof(blockIndex), $"blockIndex {blockIndex} precedes FirstBlock {FirstBlock}");
        if (blockIndex < LastBlock)
            throw new ArgumentOutOfRangeException(nameof(blockIndex), $"blockIndex {blockIndex} is older than LastBlock {LastBlock}; blocks must be appended in order");
        if (_blockRuns.Count == 0)
        {
            if (blockIndex != LastBlock && (LastBlock == ulong.MaxValue || blockIndex != LastBlock + 1))
                throw new ArgumentOutOfRangeException(nameof(blockIndex),
                    $"blockIndex {blockIndex} is non-contiguous after {LastBlock}; blocks must be sequential with no gaps");
        }
        else if (LastBlock == ulong.MaxValue || blockIndex != LastBlock + 1)
        {
            throw new ArgumentOutOfRangeException(nameof(blockIndex),
                $"blockIndex {blockIndex} must be sequential ({LastBlock} -> next); duplicate or gapped blocks are rejected");
        }
        if (_blockRuns.Count > 0 && blockTimestamp < _blockRuns[^1].Timestamp)
            throw new ArgumentOutOfRangeException(nameof(blockTimestamp),
                $"blockTimestamp {blockTimestamp} precedes the previous block's timestamp {_blockRuns[^1].Timestamp}");
        LastBlock = blockIndex;
        _blockRuns.Add((blockIndex, blockTimestamp, _transactions.Count));
    }

    /// <summary>
    /// Materialize the per-block execution timeline. Transactions added before the first
    /// <see cref="AddBlock"/> call (forced-inclusion entries) fold into the first block's
    /// entry, so the first run spans from the start of the transaction list while later runs
    /// span from their first transaction position to the next run's (or the end of the batch).
    /// </summary>
    internal IReadOnlyList<L2BatchBlock> BuildBlockTimeline()
    {
        if (_blockRuns.Count == 0)
            return Array.Empty<L2BatchBlock>();
        var timeline = new L2BatchBlock[_blockRuns.Count];
        for (var index = 0; index < _blockRuns.Count; index++)
        {
            var run = _blockRuns[index];
            var lastPosition = index + 1 < _blockRuns.Count
                ? _blockRuns[index + 1].FirstTxPos
                : _transactions.Count;
            // FirstTxPos is the transaction count when AddBlock ran; the batcher marks the
            // block before feeding it its transactions, so run 0 must also swallow everything
            // appended before it (the forced-inclusion entries) or their count would vanish
            // from the timeline and the per-block counts could no longer sum to the batch's
            // transaction count.
            var firstPosition = index == 0 ? 0 : run.FirstTxPos;
            timeline[index] = new L2BatchBlock
            {
                BlockIndex = run.Index,
                BlockTimestamp = run.Timestamp,
                TransactionCount = lastPosition - firstPosition,
            };
        }
        return timeline;
    }

    // The sealer captures block bytes before polling external sources. Take
    // ownership of those copies without cloning every transaction a second time.
    internal void AppendOwnedTransactions(List<ReadOnlyMemory<byte>> transactions)
    {
        EnsureNotSealed();
        _transactions.AddRange(transactions);
    }

    // Only the sealer calls this, before publishing any view of a failed
    // continuation. Preserve all earlier runs, inbox entries and forced inputs.
    internal void UndoContinuation()
    {
        EnsureNotSealed();
        if (_blockRuns.Count < 2)
            throw new InvalidOperationException("Expected an appended block on an open batch");
        var first = _blockRuns[^1].FirstTxPos;
        _transactions.RemoveRange(first, _transactions.Count - first);
        _blockRuns.RemoveAt(_blockRuns.Count - 1);
        LastBlock = _blockRuns[^1].Index;
        _blockContext = null;
    }

    internal void AddTransaction(ReadOnlyMemory<byte> serializedTx)
    {
        EnsureNotSealed();
        _transactions.Add(serializedTx.ToArray());
    }

    internal void AddL1Message(CrossChainMessage message)
    {
        EnsureNotSealed();
        _l1Messages.Add(message.Snapshot());
    }

    internal void AddWithdrawal(WithdrawalRequest withdrawal)
    {
        EnsureNotSealed();
        _withdrawals.Add(WithdrawalTree.Snapshot(withdrawal));
    }

    internal void AddL2ToL1Message(CrossChainMessage message)
    {
        EnsureNotSealed();
        _l2ToL1.Add(message.Snapshot());
    }

    internal void AddL2ToL2Message(CrossChainMessage message)
    {
        EnsureNotSealed();
        _l2ToL2.Add(message.Snapshot());
    }

    internal void Seal() => _sealed = true;

    private void EnsureNotSealed()
    {
        if (_sealed)
            throw new InvalidOperationException("L2Batch is sealed; no more content can be added");
    }
}
