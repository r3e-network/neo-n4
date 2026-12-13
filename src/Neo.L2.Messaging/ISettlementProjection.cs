namespace Neo.L2.Messaging;

/// <summary>Maintains queryable settlement data across execution, finalization and governance rollback.</summary>
/// <remarks>See doc.md §10.1, §11, §14.1 and §15.1.</remarks>
public interface ISettlementProjection : IFinalizedBatchSink
{
    /// <summary>Return Hash256 of the complete published finalized commitment when available.</summary>
    UInt256? GetFinalizedCommitmentHash(ulong batchNumber) => null;

    /// <summary>Index L1 deposits after the corresponding execution state is durable.</summary>
    void RecordCommittedDeposits(uint chainId, IReadOnlyList<(ulong Nonce, ulong BatchNumber)> deposits);

    /// <summary>Retract the quarantined suffix and its exact proof bytes. Replays must be idempotent.</summary>
    void RevertBatches(
        uint chainId, ulong firstBatchNumber, ulong lastBatchNumber,
        IReadOnlyList<FinalizedMessageProof> messages, IReadOnlyList<FinalizedWithdrawalProof> withdrawals);
}
