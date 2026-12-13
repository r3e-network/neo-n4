using Neo.L2.State;

namespace Neo.L2.Batch;

/// <summary>
/// Immutable executable batch produced before execution, DA publication, proving, or settlement.
/// </summary>
/// <remarks>
/// See doc.md §7.2, §8.1, and §15.1. All variable byte fields are deep-copied so the
/// execution payload cannot change after sealing.
/// </remarks>
public sealed class SealedBatch
{
    private readonly UInt256 _preStateRoot;
    private readonly BatchBlockContext _blockContext;
    private readonly BatchItems<ReadOnlyMemory<byte>> _transactions;
    private readonly IReadOnlyList<CrossChainMessage> _l1Messages;
    private readonly BatchItems<ForcedInclusionConsumptionProof> _forcedInclusions;
    private readonly IReadOnlyList<L2BatchBlock>? _blockTimeline;
    private readonly IReadOnlyList<WithdrawalRequest>? _withdrawals;
    private readonly IReadOnlyList<CrossChainMessage>? _l2ToL1Messages;
    private readonly IReadOnlyList<CrossChainMessage>? _l2ToL2Messages;

    /// <summary>L2 chain identifier.</summary>
    public uint ChainId { get; }

    /// <summary>Monotonic batch number.</summary>
    public ulong BatchNumber { get; }

    /// <summary>Inclusive first L2 block.</summary>
    public ulong FirstBlock { get; }

    /// <summary>Inclusive last L2 block.</summary>
    public ulong LastBlock { get; }

    /// <summary>Canonical state root before execution.</summary>
    public UInt256 PreStateRoot => new(_preStateRoot.GetSpan());

    /// <summary>Ordered canonical transaction bytes.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> Transactions => _transactions;

    /// <summary>Ordered L1 inbox messages consumed before transactions.</summary>
    public IReadOnlyList<CrossChainMessage> L1Messages => _l1Messages;

    /// <summary>Forced-inclusion transaction positions and Merkle proof material.</summary>
    public IReadOnlyList<ForcedInclusionConsumptionProof> ForcedInclusions => _forcedInclusions;

    /// <summary>Forced-inclusion nonces durably tracked from sealing through L1 consumption.</summary>
    public IReadOnlyList<ulong> ForcedInclusionNonces
    {
        get
        {
            if (_forcedInclusions.Count == 0) return [];
            var nonces = new ulong[_forcedInclusions.Count];
            for (var i = 0; i < nonces.Length; i++) nonces[i] = _forcedInclusions.ReadOwned(i).Nonce;
            return nonces;
        }
    }

    /// <summary>Deterministic block context consumed by execution.</summary>
    public BatchBlockContext BlockContext => _blockContext.Snapshot();

    /// <summary>
    /// Withdrawals the batcher staged for the withdrawal Merkle tree; the leaf material behind
    /// <c>WithdrawalRoot</c>. <c>null</c> only for instances reconstructed from decoded payloads,
    /// which carry no message side.
    /// </summary>
    public IReadOnlyList<WithdrawalRequest>? Withdrawals => _withdrawals;

    /// <summary>
    /// L2 → L1 messages the batcher staged; the leaf material behind <c>L2ToL1MessageRoot</c>.
    /// <c>null</c> only for instances reconstructed from decoded payloads, which carry no
    /// message side.
    /// </summary>
    public IReadOnlyList<CrossChainMessage>? L2ToL1Messages => _l2ToL1Messages;

    /// <summary>
    /// L2 → L2 messages the batcher staged; the leaf material behind <c>L2ToL2MessageRoot</c>.
    /// <c>null</c> only for instances reconstructed from decoded payloads, which carry no
    /// message side.
    /// </summary>
    public IReadOnlyList<CrossChainMessage>? L2ToL2Messages => _l2ToL2Messages;

    /// <summary>
    /// Per-block execution timeline, when this batch was sealed by a batcher that attributed its
    /// transactions to blocks. <c>null</c> only for instances reconstructed from decoded payloads,
    /// which cannot re-derive block attribution; <see cref="ToExecutionRequest"/> refuses those.
    /// </summary>
    public IReadOnlyList<L2BatchBlock>? BlockTimeline => _blockTimeline;

    // Builder inputs have queue identities but no proofs yet. Generate the
    // canonical paths once, using exactly the transaction bytes retained here.
    internal SealedBatch(L2Batch batch, IReadOnlyList<(ulong Nonce, UInt256 TxHash)> staged)
        : this(batch.ChainId, batch.BatchNumber, batch.FirstBlock, batch.LastBlock, batch.PreStateRoot,
            batch.Transactions, batch.L1MessagesConsumed,
            batch.BlockContext ?? throw new InvalidOperationException("BlockContext must be set before sealing"),
            null, batch.BlockTimeline, batch.Withdrawals, batch.L2ToL1Messages, batch.L2ToL2Messages)
    {
        if (staged.Count > 0) _forcedInclusions = BuildForcedProofs(staged, null);
    }

    /// <summary>Create an immutable sealed batch.</summary>
    public SealedBatch(
        uint chainId,
        ulong batchNumber,
        ulong firstBlock,
        ulong lastBlock,
        UInt256 preStateRoot,
        IReadOnlyList<ReadOnlyMemory<byte>> transactions,
        IReadOnlyList<CrossChainMessage> l1Messages,
        BatchBlockContext blockContext,
        IReadOnlyList<ForcedInclusionConsumptionProof>? forcedInclusions = null,
        IReadOnlyList<L2BatchBlock>? blockTimeline = null,
        IReadOnlyList<WithdrawalRequest>? withdrawals = null,
        IReadOnlyList<CrossChainMessage>? l2ToL1Messages = null,
        IReadOnlyList<CrossChainMessage>? l2ToL2Messages = null)
    {
        ArgumentNullException.ThrowIfNull(preStateRoot);
        ArgumentNullException.ThrowIfNull(transactions);
        ArgumentNullException.ThrowIfNull(l1Messages);
        ArgumentNullException.ThrowIfNull(blockContext);
        ArgumentNullException.ThrowIfNull(blockContext.SequencerCommitteeHash);
        if (lastBlock < firstBlock)
            throw new ArgumentOutOfRangeException(
                nameof(lastBlock), "lastBlock must not precede firstBlock");
        ChainId = chainId;
        BatchNumber = batchNumber;
        FirstBlock = firstBlock;
        LastBlock = lastBlock;
        _preStateRoot = new UInt256(preStateRoot.GetSpan());
        _blockContext = blockContext.Snapshot();
        _transactions = BatchItems<ReadOnlyMemory<byte>>.Capture(
            transactions, static bytes => bytes.ToArray(), nameof(transactions));
        if (blockTimeline is not null)
        {
            // Validate the same entries that will be used by the executor.
            _blockTimeline = new BatchItems<L2BatchBlock>(blockTimeline.ToArray(), static entry => entry);
            BlockTimelineValidator.Validate(
                _blockTimeline, _transactions.Count, firstBlock, lastBlock, _blockContext);
        }

        _forcedInclusions = forcedInclusions is { Count: > 0 }
            ? BuildForcedProofs(null, forcedInclusions)
            : BatchItems<ForcedInclusionConsumptionProof>.Empty;
        _l1Messages = CopyMessages(l1Messages, nameof(l1Messages));
        _withdrawals = withdrawals is null ? null :
            BatchItems<WithdrawalRequest>.Capture(withdrawals, WithdrawalTree.Snapshot, nameof(withdrawals));
        _l2ToL1Messages = l2ToL1Messages is null ? null : CopyMessages(l2ToL1Messages, nameof(l2ToL1Messages));
        _l2ToL2Messages = l2ToL2Messages is null ? null : CopyMessages(l2ToL2Messages, nameof(l2ToL2Messages));
    }

    private BatchItems<ForcedInclusionConsumptionProof> BuildForcedProofs(
        IReadOnlyList<(ulong Nonce, UInt256 TxHash)>? staged,
        IReadOnlyList<ForcedInclusionConsumptionProof>? forcedInclusions)
    {
        var count = staged?.Count ?? forcedInclusions!.Count;
        if (count > _transactions.Count)
            throw new ArgumentException(
                "forced-inclusion nonce count exceeds transaction count", nameof(forcedInclusions));
        if (count > ForcedQueueBinding.MaxEntriesPerBatch)
            throw new ArgumentException("Forced queue entry count exceeds the batch limit", nameof(forcedInclusions));

        var hashes = new UInt256[_transactions.Count];
        for (var i = 0; i < hashes.Length; i++)
            hashes[i] = TransactionHasher.Hash(_transactions.ReadOwned(i));
        var tree = new MerkleTree(hashes);
        var proofs = new ForcedInclusionConsumptionProof[count];
        for (var index = 0; index < count; index++)
        {
            var canonical = tree.GetProof(index);
            ulong nonce;
            UInt256 hash;
            if (staged is not null)
            {
                (nonce, hash) = staged[index];
            }
            else
            {
                var supplied = forcedInclusions![index] ?? throw new ArgumentException(
                    $"forcedInclusions[{index}] is null", nameof(forcedInclusions));
                ArgumentNullException.ThrowIfNull(supplied.TxHash);
                ArgumentNullException.ThrowIfNull(supplied.Siblings);
                if (supplied.LeafIndex != (uint)index)
                    throw new ArgumentException(
                        "forced-inclusion transactions must occupy the leading transaction positions",
                        nameof(forcedInclusions));
                if (!canonical.Siblings.SequenceEqual(supplied.Siblings))
                    throw new ArgumentException(
                        $"forced-inclusion proof {index} is not canonical for the batch transaction root",
                        nameof(forcedInclusions));
                (nonce, hash) = (supplied.Nonce, supplied.TxHash);
            }

            if (!hash.Equals(canonical.Leaf))
                throw new ArgumentException(
                    $"forced-inclusion tx hash {index} does not match encoded transaction", nameof(forcedInclusions));
            proofs[index] = new ForcedInclusionConsumptionProof
            {
                Nonce = nonce,
                LeafIndex = checked((uint)index),
                TxHash = canonical.Leaf,
                Siblings = canonical.Siblings,
            };
        }
        // This shared validator also enforces uniqueness and contiguous nonces.
        _ = ForcedQueueBinding.FromProofs(ChainId, proofs);
        return new BatchItems<ForcedInclusionConsumptionProof>(proofs, static proof => proof with
        {
            TxHash = new UInt256(proof.TxHash.GetSpan()),
            Siblings = proof.Siblings.Select(static sibling => new UInt256(sibling.GetSpan())).ToArray(),
        });
    }

    private static IReadOnlyList<CrossChainMessage> CopyMessages(
        IReadOnlyList<CrossChainMessage> messages, string paramName)
        => BatchItems<CrossChainMessage>.Capture(messages, static message => message.Snapshot(), paramName);

    /// <summary>Build the exact executor request represented by this sealed batch.</summary>
    public BatchExecutionRequest ToExecutionRequest()
    {
        // Fail closed: a batch with transactions but no per-block attribution has no honest
        // execution header, and silently falling back to batch-level header values is the
        // defect this seam exists to remove. Payload-decoded instances carry no timeline.
        if (_blockTimeline is null && _transactions.Count > 0)
            throw new InvalidOperationException(
                "sealed batch carries transactions but no block timeline; execution requires per-block attribution");
        return new BatchExecutionRequest
        {
            ChainId = ChainId,
            BatchNumber = BatchNumber,
            PreStateRoot = PreStateRoot,
            Transactions = Transactions,
            L1MessagesConsumed = L1Messages,
            BlockTimeline = _blockTimeline ?? Array.Empty<L2BatchBlock>(),
            BlockContext = BlockContext,
        };
    }

    /// <summary>Build the exact versioned payload published to DA.</summary>
    public ExecutionPayloadV1 ToExecutionPayload() => new()
    {
        ChainId = ChainId,
        BatchNumber = BatchNumber,
        FirstBlock = FirstBlock,
        LastBlock = LastBlock,
        PreStateRoot = PreStateRoot,
        BlockContext = BlockContext,
        // The serializer makes several passes. Materialize each detached item once.
        L1Messages = L1Messages.ToArray(),
        ForcedInclusions = ForcedInclusions.ToArray(),
        Transactions = Transactions.ToArray(),
    };
}

/// <summary>Latest continuously persisted batch hand-off acknowledged by execution.</summary>
/// <param name="BatchNumber">Latest continuously persisted batch number.</param>
/// <param name="LastBlock">Last L2 block covered by that batch.</param>
/// <param name="PostStateRoot">Validated post-state root used by the next batch.</param>
/// <remarks>See doc.md §7.2, §7.5, and §15.1.</remarks>
public sealed record SealedBatchCheckpoint(
    ulong BatchNumber,
    ulong LastBlock,
    UInt256 PostStateRoot);

/// <summary>
/// Durable hand-off used by the batch plugin to persist a sealed batch before advancing its
/// pre-state root.
/// </summary>
/// <remarks>See doc.md §7.2, §7.5, and §15.1.</remarks>
public interface ISealedBatchSink
{
    /// <summary>
    /// Return the authenticated state root preceding batch 1. Legacy profiles default to zero;
    /// production ZK sinks override this with their committed genesis snapshot root.
    /// </summary>
    ValueTask<UInt256> GetInitialStateRootAsync(
        CancellationToken cancellationToken = default)
        => new(UInt256.Zero);

    /// <summary>
    /// Execute, publish, and atomically persist the batch, returning the validated post-state root.
    /// </summary>
    ValueTask<UInt256> PersistAsync(
        SealedBatch batch,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Recover the latest checkpoint after validating that committed artifacts form one
    /// continuous batch, block, and state-root chain. Production settlement may refresh
    /// L1 lifecycle (funded RPC) before reading durable artifacts.
    /// </summary>
    ValueTask<SealedBatchCheckpoint?> GetLatestCheckpointAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Latest contiguous durable checkpoint from local artifacts only — used by
    /// <c>L2BatchPlugin.WithSealedBatchSink</c> to restore the batcher tip offline without
    /// L1 lifecycle refresh. Default falls through to <see cref="GetLatestCheckpointAsync"/>
    /// for in-memory sinks; production settlement overrides to skip funded RPC.
    /// </summary>
    ValueTask<SealedBatchCheckpoint?> GetLatestDurableCheckpointAsync(
        CancellationToken cancellationToken = default)
        => GetLatestCheckpointAsync(cancellationToken);

    /// <summary>
    /// Restore the batcher tip and optional inbox from local history. Production settlement
    /// validates both in one pass. Independent sinks can reuse their existing readers.
    /// </summary>
    async ValueTask<(SealedBatchCheckpoint? Checkpoint, IReadOnlyList<CrossChainMessage> Messages)>
        RestoreBatcherAsync(uint chainId, bool includeL1Messages, CancellationToken cancellationToken = default)
    {
        var checkpoint = await GetLatestDurableCheckpointAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<CrossChainMessage> messages = includeL1Messages
            ? await GetDurableL1MessagesAsync(chainId, cancellationToken).ConfigureAwait(false)
            : [];
        return (checkpoint, messages);
    }

    /// <summary>
    /// Return every L1 message in contiguous durable batch artifacts. The batcher uses this
    /// authoritative execution input history to close crash windows in source-side consumption
    /// markers before accepting another block.
    /// </summary>
    ValueTask<IReadOnlyList<CrossChainMessage>> GetDurableL1MessagesAsync(
        uint chainId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Return forced-inclusion nonces already tracked by durable artifacts.
    /// </summary>
    ValueTask<IReadOnlyCollection<ulong>> GetTrackedForcedInclusionNoncesAsync(
        uint chainId,
        CancellationToken cancellationToken = default);
}
