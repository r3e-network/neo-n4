using Neo.L2.Batch;
using Neo.L2.Executor.Effects;
using Neo.L2.Messaging;
using Neo.L2.State;

namespace Neo.L2.Executor.ProofWitness;

/// <summary>Rebuilt canonical L2→L1 message and withdrawal inclusion proofs from one finalized batch artifact.</summary>
/// <remarks>See <c>doc.md</c> §7.5, §10.2, and §11.</remarks>
public sealed record FinalizedBatchProofs(
    IReadOnlyList<FinalizedMessageProof> Messages,
    IReadOnlyList<FinalizedWithdrawalProof> Withdrawals);

/// <summary>Rebuilds canonical L2→L1 message and withdrawal proofs from a committed artifact's complete effects.</summary>
/// <remarks>
/// See <c>doc.md</c> §7.5, §10.2, and §11. The DA payload does not carry outbound event leaves; the
/// authenticated <c>NEO4EFX1</c> artifact section does. No DA, public-input, proof, guest, ELF, or VK
/// format changes are required. Generated proofs are local relayer/RPC material, not L1 delivery.
/// </remarks>
public static class FinalizedMessageProofGenerator
{
    /// <summary>
    /// Validate transaction, receipt, withdrawal, and both outbound-message commitments, then return
    /// one canonical proof for each L2→L1 message in execution order.
    /// </summary>
    public static IReadOnlyList<FinalizedMessageProof> Generate(ProofWitnessArtifactV1 artifact)
        => GenerateBatchProofs(artifact).Messages;

    /// <summary>
    /// Validate transaction, receipt, withdrawal, and both outbound-message commitments, then return
    /// both finalized L2→L1 message proofs and withdrawal inclusion proofs in execution order.
    /// </summary>
    public static FinalizedBatchProofs GenerateBatchProofs(ProofWitnessArtifactV1 artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        _ = ProofWitnessArtifactSerializer.Encode(artifact);
        if (artifact.ChainId == 0 || artifact.BatchNumber == 0
            || artifact.ExecutionPayload.ChainId != artifact.ChainId
            || artifact.ExecutionPayload.BatchNumber != artifact.BatchNumber)
        {
            throw new InvalidDataException("Artifact identity is invalid or inconsistent");
        }

        var result = artifact.ExecutionResult;
        var (withdrawals, outbox) = CanonicalBatchEffectsValidator.Validate(
            artifact.ExecutionPayload, result, artifact.Effects.Span);

        var messageProofs = new List<FinalizedMessageProof>(outbox.L2ToL1Count);
        for (var index = 0; index < outbox.L2ToL1Count; index++)
        {
            var message = outbox.L2ToL1Tree.GetMessage(index);
            var proof = new FinalizedMessageProof
            {
                ChainId = artifact.ChainId,
                BatchNumber = artifact.BatchNumber,
                Message = message,
                MessageRoot = new UInt256(result.L2ToL1MessageRoot.GetSpan()),
                Proof = MerkleProofSerializer.Encode(outbox.L2ToL1Tree.GetProof(index)),
            };
            proof.Validate(artifact.ChainId);
            messageProofs.Add(proof);
        }

        var withdrawalProofs = new List<FinalizedWithdrawalProof>(withdrawals.Count);
        for (var index = 0; index < withdrawals.Count; index++)
        {
            var withdrawal = withdrawals.GetWithdrawal(index);
            var withdrawalProof = new FinalizedWithdrawalProof
            {
                ChainId = artifact.ChainId,
                BatchNumber = artifact.BatchNumber,
                Withdrawal = withdrawal,
                LeafHash = MessageHasher.HashWithdrawal(withdrawal),
                WithdrawalRoot = new UInt256(result.WithdrawalRoot.GetSpan()),
                Proof = MerkleProofSerializer.Encode(withdrawals.GetProof(index)),
            };
            withdrawalProof.Validate(artifact.ChainId);
            withdrawalProofs.Add(withdrawalProof);
        }

        return new FinalizedBatchProofs(messageProofs, withdrawalProofs);
    }
}
