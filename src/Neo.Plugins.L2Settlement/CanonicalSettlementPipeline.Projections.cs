using Neo.L2;
using Neo.L2.Batch;
using Neo.L2.Executor.ProofWitness;
using Neo.L2.Messaging;
using Neo.L2.Persistence;

namespace Neo.Plugins.L2;

public sealed partial class CanonicalSettlementPipeline
{
    private List<(ulong Nonce, ulong BatchNumber)>? BeginDepositRestore(long? revision) =>
        _projections.Length != 0 && (!revision.HasValue || revision != _restoredDepositRevision) ? [] : null;

    private async ValueTask CompleteDepositRestoreAsync(
        List<(ulong Nonce, ulong BatchNumber)>? deposits, long? revision, CancellationToken cancellationToken)
    {
        if (deposits is null) return;
        if (deposits.Count != 0)
        {
            var snapshot = deposits.AsReadOnly();
            foreach (var projection in _projections)
            {
                projection.RecordCommittedDeposits(_profile.ChainId, snapshot);
                await EnsureCheckpointCurrentAsync(revision, cancellationToken).ConfigureAwait(false);
            }
        }
        _restoredDepositRevision = revision;
    }

    private void PublishCommittedDeposits(ProofWitnessArtifactV1 artifact)
    {
        if (_projections.Length == 0 || artifact.ExecutionPayload.L1Messages.Count == 0) return;
        var deposits = new List<(ulong Nonce, ulong BatchNumber)>();
        CollectDeposits(artifact, deposits);
        PublishDeposits(deposits);
    }

    private static void CollectDeposits(
        ProofWitnessArtifactV1 artifact, List<(ulong Nonce, ulong BatchNumber)> deposits)
    {
        // ExecutionPayloadSerializer already checks L1 routing and canonical message hashes.
        foreach (var message in artifact.ExecutionPayload.L1Messages)
            if (message.MessageType == MessageType.Deposit)
                deposits.Add((message.Nonce, artifact.BatchNumber));
    }

    private void PublishDeposits(List<(ulong Nonce, ulong BatchNumber)> deposits)
    {
        if (deposits.Count == 0) return;
        var snapshot = deposits.AsReadOnly();
        foreach (var projection in _projections)
            projection.RecordCommittedDeposits(_profile.ChainId, snapshot);
    }

    private sealed record RollbackPlan(
        long? Revision, SealedBatchCheckpoint? Retained,
        List<CrossChainMessage> Inbound, List<(ulong Nonce, UInt256 TxHash)> Forced,
        List<FinalizedMessageProof> Messages, List<FinalizedWithdrawalProof> Withdrawals);

    // Validate the retained prefix and its archived successors before restoring
    // execution state, including when no batcher or projection is wired.
    private async ValueTask<RollbackPlan> PrepareRollbackAsync(
        SettlementRollbackCheckpoint checkpoint, CancellationToken cancellationToken)
    {
        if (checkpoint.ChainId != _profile.ChainId || checkpoint.FirstBatchNumber == 0
            || checkpoint.LastBatchNumber < checkpoint.FirstBatchNumber)
            throw new InvalidDataException("Invalid settlement rollback chain or batch range");

        var revision = _store is KeyValueProofWitnessStore kv
            ? kv.BeginRollbackValidation(checkpoint.ChainId, cancellationToken)
            : _store.CanonicalHistoryRevision;
        var initialRoot = await GetInitialStateRootAsync(cancellationToken).ConfigureAwait(false);
        var index = new InboxIndex();
        SealedBatchCheckpoint? tip = null;
        await foreach (var artifact in _store.EnumerateCommittedAsync(checkpoint.ChainId, cancellationToken))
        {
            tip = AdvanceCheckpoint(tip, artifact, initialRoot);
            index.Record(artifact.ExecutionPayload);
        }
        if ((tip?.BatchNumber ?? 0) != checkpoint.FirstBatchNumber - 1
            || !(tip?.PostStateRoot ?? initialRoot).Equals(checkpoint.TargetStateRoot))
            throw new InvalidDataException("Rollback target differs from the durable batch prefix");

        var hashes = await _store.GetRollbackArtifactHashesAsync(checkpoint, cancellationToken).ConfigureAwait(false);
        if (hashes.Count == 0 || (ulong)(hashes.Count - 1) != checkpoint.LastBatchNumber - checkpoint.FirstBatchNumber
            || !checkpoint.RevertedArtifactContentHash.Equals(hashes[0]))
            throw new InvalidDataException("Rollback branch does not match its checkpoint");

        var plan = new RollbackPlan(revision, tip, [], [], [], []);
        foreach (var hash in hashes)
        {
            var artifact = await _store.GetQuarantinedArtifactAsync(hash, cancellationToken).ConfigureAwait(false);
            if (artifact is null || !artifact.ContentHash.Equals(hash))
                throw new InvalidDataException("Rollback references a missing or mismatched archived artifact");
            tip = AdvanceCheckpoint(tip, artifact, initialRoot);
            index.Record(artifact.ExecutionPayload);
            if (Batcher is not null)
            {
                plan.Inbound.AddRange(artifact.ExecutionPayload.L1Messages);
                foreach (var proof in artifact.ExecutionPayload.ForcedInclusions)
                    plan.Forced.Add((proof.Nonce, proof.TxHash));
            }
            if ((_projections.Length == 0 && _proofRollbackSinks.Length == 0)
                || artifact.ProofType != ProofType.Zk
                || (artifact.ExecutionResult.L2ToL1MessageRoot.Equals(UInt256.Zero)
                    && artifact.ExecutionResult.WithdrawalRoot.Equals(UInt256.Zero))) continue;
            var proofs = FinalizedMessageProofGenerator.GenerateBatchProofs(artifact);
            plan.Messages.AddRange(proofs.Messages);
            plan.Withdrawals.AddRange(proofs.Withdrawals);
        }
        if (tip is null || tip.BatchNumber != checkpoint.LastBatchNumber
            || !tip.PostStateRoot.Equals(checkpoint.ExpectedCurrentStateRoot))
            throw new InvalidDataException("Quarantined settlement tail differs from its rollback checkpoint");
        Batcher?.ValidateRollback(checkpoint.ChainId, checkpoint.TargetStateRoot, plan.Retained, plan.Inbound, plan.Forced);
        await EnsureRollbackCurrentAsync(checkpoint, plan, cancellationToken).ConfigureAwait(false);
        return plan;
    }

    private async ValueTask EnsureRollbackCurrentAsync(
        SettlementRollbackCheckpoint checkpoint, RollbackPlan plan, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var pending = await _store.GetSettlementRollbackAsync(checkpoint.ChainId, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var revision = _store is KeyValueProofWitnessStore kv ? kv.RollbackRevision : _store.CanonicalHistoryRevision;
        if (pending != checkpoint || plan.Revision != revision)
            throw new InvalidOperationException("Settlement history changed during rollback recovery");
    }

    private async ValueTask RevertProjectionsAsync(
        SettlementRollbackCheckpoint checkpoint, RollbackPlan plan, CancellationToken cancellationToken)
    {
        for (var i = 0; i < _projections.Length; i++)
        {
            var last = i == _projections.Length - 1;
            _projections[i].RevertBatches(checkpoint.ChainId, checkpoint.FirstBatchNumber, checkpoint.LastBatchNumber,
                last && _proofRollbackSinks.Length == 0 ? plan.Messages : CopyMessages(plan.Messages),
                last ? plan.Withdrawals : CopyWithdrawals(plan.Withdrawals));
            await EnsureRollbackCurrentAsync(checkpoint, plan, cancellationToken).ConfigureAwait(false);
        }
        for (var i = 0; i < _proofRollbackSinks.Length; i++)
        {
            _proofRollbackSinks[i].RevertMessageProofs(checkpoint.ChainId,
                i == _proofRollbackSinks.Length - 1 ? plan.Messages : CopyMessages(plan.Messages));
            await EnsureRollbackCurrentAsync(checkpoint, plan, cancellationToken).ConfigureAwait(false);
        }
        if (Batcher is not null)
        {
            Batcher.RestoreAfterRollback(checkpoint.ChainId, checkpoint.TargetStateRoot,
                plan.Retained, plan.Inbound, plan.Forced);
            await EnsureRollbackCurrentAsync(checkpoint, plan, cancellationToken).ConfigureAwait(false);
        }
    }
}
