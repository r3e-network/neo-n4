namespace Neo.L2.Messaging;

/// <summary>Publishes a finalized commitment and all its outbound L1 proofs together.</summary>
/// <remarks>
/// See doc.md §7.5, §10.2, §11 and §14.1. A sink registered for proof supply receives
/// one call in place of individual proof and batch calls. Identical retries must be safe.
/// </remarks>
public interface IAtomicFinalizedOutputSink : IFinalizedBatchSink, IFinalizedMessageProofSink, IFinalizedWithdrawalProofSink
{
    /// <summary>Commit both complete proof lists in execution order with their source batch, or leave all unchanged.</summary>
    ValueTask PublishFinalizedOutputsAsync(
        L2BatchCommitment commitment,
        IReadOnlyList<FinalizedMessageProof> messages,
        IReadOnlyList<FinalizedWithdrawalProof> withdrawals,
        CancellationToken cancellationToken = default);
}
