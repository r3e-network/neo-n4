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

        var effects = CanonicalBatchEffectsSerializer.Decode(artifact.Effects.Span);
        if (effects.Transactions.Count != artifact.ExecutionPayload.Transactions.Count)
            throw new InvalidDataException("Effects transaction count differs from the execution payload");

        var receiptHashes = new UInt256[effects.Transactions.Count];
        var transactionHashes = new UInt256[effects.Transactions.Count];
        var allEvents = new List<CanonicalExecutionEvent>();
        var gasConsumed = 0L;
        for (var index = 0; index < effects.Transactions.Count; index++)
        {
            var transaction = effects.Transactions[index];
            transactionHashes[index] = TransactionHasher.Hash(
                artifact.ExecutionPayload.Transactions[index]);
            if (!transaction.Receipt.TxHash.Equals(transactionHashes[index]))
                throw new InvalidDataException($"Receipt transaction hash mismatch at index {index}");
            receiptHashes[index] = transaction.Receipt.Hash();
            try
            {
                gasConsumed = checked(gasConsumed + transaction.Receipt.GasConsumed);
            }
            catch (OverflowException exception)
            {
                throw new InvalidDataException("Batch gas total overflows Int64", exception);
            }
            foreach (var executionEvent in transaction.Events)
                allEvents.Add(executionEvent);
        }

        var result = artifact.ExecutionResult;
        if (gasConsumed != result.GasConsumed
            || !StateRootCalculator.ComputeTxRoot(transactionHashes).Equals(result.TxRoot)
            || !StateRootCalculator.ComputeReceiptRoot(receiptHashes).Equals(result.ReceiptRoot))
        {
            throw new InvalidDataException("Effects do not bind the artifact transaction, receipt, or gas commitment");
        }

        var derived = CanonicalNativeEffectsAdapter.Derive(artifact.ChainId, allEvents);
        var withdrawals = new WithdrawalTree();
        foreach (var withdrawal in derived.Withdrawals)
            withdrawals.Add(withdrawal);
        if (!withdrawals.Root.Equals(result.WithdrawalRoot))
            throw new InvalidDataException("Recovered withdrawal root differs from the finalized artifact");

        var outbox = new L2Outbox();
        var messageHashes = new HashSet<UInt256>();
        foreach (var message in derived.Messages)
        {
            if (!messageHashes.Add(message.MessageHash))
                throw new InvalidDataException("Duplicate outbound message hash in canonical effects");
            outbox.Add(message);
        }
        if (!outbox.L2ToL1Root.Equals(result.L2ToL1MessageRoot)
            || !outbox.L2ToL2Root.Equals(result.L2ToL2MessageRoot))
        {
            throw new InvalidDataException("Recovered outbound message roots differ from the finalized artifact");
        }

        var messageProofs = new List<FinalizedMessageProof>(outbox.L2ToL1Count);
        for (var index = 0; index < outbox.L2ToL1Count; index++)
        {
            var message = outbox.L2ToL1Tree.GetMessage(index);
            var proof = new FinalizedMessageProof
            {
                ChainId = artifact.ChainId,
                BatchNumber = artifact.BatchNumber,
                Message = message,
                MessageRoot = result.L2ToL1MessageRoot,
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
                WithdrawalRoot = result.WithdrawalRoot,
                Proof = MerkleProofSerializer.Encode(withdrawals.GetProof(index)),
            };
            withdrawalProof.Validate(artifact.ChainId);
            withdrawalProofs.Add(withdrawalProof);
        }

        return new FinalizedBatchProofs(messageProofs, withdrawalProofs);
    }
}
