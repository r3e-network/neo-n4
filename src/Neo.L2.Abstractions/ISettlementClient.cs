namespace Neo.L2;

/// <summary>
/// L2-side client that submits sealed batches to <c>NeoHub.RollupHub</c> (or, when
/// <see cref="L2ChainConfig.GatewayEnabled"/> is true, to Neo Gateway for aggregation).
/// </summary>
/// <remarks>
/// See doc.md §3.2 (RollupHub), §4 (Neo Gateway), and §15.1 (transaction flow).
/// </remarks>
public interface ISettlementClient
{
    /// <summary>Optional confirmed finalizer for verified pending batches on this settlement target.
    /// Without one, reconciliation keeps polling the observed batch.</summary>
    ISettlementPendingBatchFinalizer? PendingBatchFinalizer => this as ISettlementPendingBatchFinalizer;

    /// <summary>
    /// Submit <paramref name="commitment"/> and the (raw) public-input bundle to the L1
    /// settlement target. The call must be idempotent on <c>(ChainId, BatchNumber)</c>.
    /// </summary>
    /// <returns>The L1 transaction hash that carried the submission.</returns>
    ValueTask<UInt256> SubmitBatchAsync(
        L2BatchCommitment commitment,
        PublicInputs publicInputs,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically submit and finalize <paramref name="commitment"/> and public inputs in a single L1 step.
    /// Used by Validity (ZK) and Multisig proofs on <c>NeoHub.RollupHub</c>. Default implementation calls <see cref="SubmitBatchAsync"/>.
    /// </summary>
    ValueTask<UInt256> SubmitAndFinalizeBatchAsync(
        L2BatchCommitment commitment,
        PublicInputs publicInputs,
        CancellationToken cancellationToken = default)
        => SubmitBatchAsync(commitment, publicInputs, cancellationToken);

    /// <summary>
    /// Read the canonical (finalized) state root recorded by NeoHub for a given chain.
    /// </summary>
    ValueTask<UInt256> GetCanonicalStateRootAsync(
        uint chainId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Look up the lifecycle status of a previously submitted batch.
    /// </summary>
    ValueTask<BatchStatus> GetBatchStatusAsync(
        uint chainId,
        ulong batchNumber,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Optional settlement capability that reads the exact canonical commitment recorded for a batch.
/// DA recovery and observed-settlement reconciliation require this capability whenever L1 reports
/// a batch as present; a status-only response is not evidence that the recorded content is ours.
/// </summary>
/// <remarks>See doc.md §3.2, §7.4, §7.5, §12, and §15.1.</remarks>
public interface ISettlementBatchCommitmentClient
{
    /// <summary>Read and canonically decode the commitment recorded at this exact chain/batch key.</summary>
    ValueTask<L2BatchCommitment> GetBatchCommitmentAsync(
        uint chainId,
        ulong batchNumber,
        CancellationToken cancellationToken = default);
}

/// <summary>Batch status and the commitment visible at the same instant.</summary>
/// <remarks>See doc.md §3.2 and §7.4. Unknown and reverted batches have no commitment.</remarks>
public sealed record SettlementBatchSnapshot(BatchStatus Status, L2BatchCommitment? Commitment);

/// <summary>Read the status and commitment together, including during same-height replacement.</summary>
/// <remarks>See doc.md §3.2, §7.4 and §15.1. Results must be independent of subsequent state changes.</remarks>
public interface ISettlementBatchSnapshotClient : ISettlementBatchCommitmentClient
{
    /// <summary>Read a single batch in one storage or VM snapshot.</summary>
    ValueTask<SettlementBatchSnapshot> GetBatchSnapshotAsync(
        uint chainId, ulong batchNumber, CancellationToken cancellationToken = default);
}

/// <summary>Optional capability for completing verified ZK and multisig batches already pending on L1.</summary>
/// <remarks>See doc.md §3.2, §7.4 and §15.1. The finalizer must check pending status and exact
/// commitment bytes at execution time. It must never create a missing or reverted batch.</remarks>
public interface ISettlementPendingBatchFinalizer
{
    /// <summary>Wait for confirmed execution. Reconciliation checks the resulting L1 snapshot.</summary>
    ValueTask FinalizePendingBatchAsync(
        L2BatchCommitment recorded,
        PublicInputs publicInputs,
        CancellationToken cancellationToken = default);
}

/// <summary>Optional client for the on-chain optimistic challenge lifecycle.</summary>
/// <remarks>See doc.md §17. Implementations must preserve idempotent retry semantics and expose the
/// on-chain deadline/status rather than treating local clock state as authoritative.</remarks>
public interface IOptimisticChallengeClient
{
    ValueTask<uint> GetChallengeDeadlineAsync(uint chainId, ulong batchNumber, CancellationToken cancellationToken = default);

    ValueTask SubmitChallengeAsync(
        uint chainId,
        ulong batchNumber,
        UInt160 challenger,
        ReadOnlyMemory<byte> fraudProofBytes,
        UInt160 fraudVerifier,
        CancellationToken cancellationToken = default);

    ValueTask FinalizeIfPastWindowAsync(
        uint chainId,
        ulong batchNumber,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Optional settlement capability for reconciling a persisted submission transaction when the
/// batch is not yet visible through <see cref="ISettlementClient.GetBatchStatusAsync"/>.
/// </summary>
/// <remarks>
/// See doc.md §7.5 and §15.1. The durable pipeline never replaces a persisted transaction unless
/// this capability explicitly reports it dropped or reverted.
/// </remarks>
public interface ISettlementTransactionStatusClient
{
    /// <summary>Look up the current L1 lifecycle of a submission transaction.</summary>
    ValueTask<SettlementTransactionStatus> GetTransactionStatusAsync(
        UInt256 transactionHash,
        CancellationToken cancellationToken = default);
}

/// <summary>L1 lifecycle of a settlement submission transaction.</summary>
/// <remarks>See doc.md §7.5 and §15.1.</remarks>
public enum SettlementTransactionStatus : byte
{
    /// <summary>The client cannot currently determine the transaction lifecycle.</summary>
    Unknown = 0,

    /// <summary>The transaction remains in a node or network mempool.</summary>
    Pending = 1,

    /// <summary>The transaction is included or otherwise confirmed by L1.</summary>
    Confirmed = 2,

    /// <summary>The transaction was dropped before confirmation.</summary>
    Dropped = 3,

    /// <summary>The transaction was included but reverted or rejected.</summary>
    Reverted = 4,
}

/// <summary>
/// Lifecycle of a batch submitted to NeoHub.
/// </summary>
public enum BatchStatus : byte
{
    /// <summary>NeoHub has no record of the batch.</summary>
    Unknown = 0,

    /// <summary>Submitted but not yet verified or finalized.</summary>
    Pending = 1,

    /// <summary>Inside the optimistic challenge window.</summary>
    Challengeable = 2,

    /// <summary>Verified and recorded as canonical state.</summary>
    Finalized = 3,

    /// <summary>Reverted due to fraud proof or governance action.</summary>
    Reverted = 4,
}
