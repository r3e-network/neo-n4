using Neo.L2;
using Neo.L2.Batch;

namespace Neo.Plugins.L2;

public sealed partial class CanonicalSettlementPipeline
{
    private async ValueTask<SettlementBatchSnapshot> ReadSettlementBatchAsync(
        uint chainId, ulong number, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SettlementBatchSnapshot snapshot;
        if (_client is ISettlementBatchSnapshotClient reader)
        {
            snapshot = await reader.GetBatchSnapshotAsync(chainId, number, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException($"Null settlement snapshot for {chainId}/{number}");
        }
        else
        {
            // Split adapters cannot guarantee an atomic view. Reject a visible
            // lifecycle change instead of assigning the first status to a new batch.
            var status = await _client.GetBatchStatusAsync(chainId, number, cancellationToken).ConfigureAwait(false);
            L2BatchCommitment? recorded = null;
            if (status is BatchStatus.Pending or BatchStatus.Challengeable or BatchStatus.Finalized)
            {
                if (_client is not ISettlementBatchCommitmentClient commitments)
                    throw new InvalidOperationException(
                        "L1 reports this batch as present, but the settlement client cannot read its canonical commitment");
                recorded = await commitments.GetBatchCommitmentAsync(chainId, number, cancellationToken)
                    .ConfigureAwait(false) ?? throw new InvalidDataException("Settlement client returned a null batch commitment");
                BatchSerializer.Validate(recorded);
                recorded = recorded.Snapshot();
                var after = await _client.GetBatchStatusAsync(chainId, number, cancellationToken).ConfigureAwait(false);
                if (status != after)
                    throw new InvalidDataException($"Batch {chainId}/{number} changed from {status} to {after} during commitment read");
            }
            snapshot = new(status, recorded);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (snapshot.Status is BatchStatus.Unknown or BatchStatus.Reverted)
        {
            if (snapshot.Commitment is not null)
                throw new InvalidDataException($"Unexpected commitment for {snapshot.Status} batch {chainId}/{number}");
        }
        else if (snapshot.Status is not (BatchStatus.Pending or BatchStatus.Challengeable or BatchStatus.Finalized)
            || snapshot.Commitment is not { } batch || batch.ChainId != chainId || batch.BatchNumber != number)
        {
            throw new InvalidDataException($"Invalid settlement snapshot for batch {chainId}/{number} ({snapshot.Status})");
        }
        else if (_client is ISettlementBatchSnapshotClient)
        {
            // An adapter can reuse its buffers while the caller awaits persistence.
            BatchSerializer.Validate(batch);
            snapshot = snapshot with { Commitment = batch.Snapshot() };
        }
        return snapshot;
    }

    private static L2BatchCommitment? ValidateRecordedBatchCommitment(
        ProofWitnessArtifactV1 artifact, SettlementBatchSnapshot snapshot)
    {
        if (snapshot.Status == BatchStatus.Unknown) return null;
        return ValidateRecordedCommitment(BuildCommitment(artifact, default), snapshot);
    }

    private async ValueTask ConfirmFinalityAsync(
        ProofWitnessArtifactV1 artifact, L2BatchCommitment recorded, CancellationToken cancellationToken)
    {
        var hash = await ValidateFinalizedIdentityAsync(artifact, recorded, cancellationToken).ConfigureAwait(false);
        await _store.MarkSettlementFinalizedWithCommitmentAsync(
            artifact.ContentHash, hash, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<UInt256> ValidateFinalizedIdentityAsync(
        ProofWitnessArtifactV1 artifact, L2BatchCommitment recorded, CancellationToken cancellationToken)
    {
        if (_reconciledIdentity is { } prior && prior.BatchNumber == recorded.BatchNumber)
        {
            if (prior != recorded)
                throw new InvalidDataException(
                    $"L1 commitment for batch {_profile.ChainId}/{recorded.BatchNumber} differs from the reconciled commitment");
        }

        // A locally generated proof can differ from the accepted proof. Compare
        // independent copies of the L1 identity, including partial publications.
        var digest = BatchSerializer.ComputeCommitmentHash(recorded);
        foreach (var projection in _projections)
        {
            var published = projection.GetFinalizedCommitmentHash(recorded.BatchNumber);
            if (published is null) continue;
            if (!digest.Equals(published))
                throw new InvalidOperationException(
                    $"L1 commitment for batch {_profile.ChainId}/{recorded.BatchNumber} differs from the published commitment");
        }
        var previous = await _store.GetFinalizedCommitmentHashAsync(
            artifact.ContentHash, cancellationToken).ConfigureAwait(false);
        if (previous is not null && !digest.Equals(previous))
            throw new InvalidDataException(
                $"L1 commitment for batch {_profile.ChainId}/{recorded.BatchNumber} differs from the finalized witness");
        return digest;
    }

    private static L2BatchCommitment ValidateRecordedCommitment(
        L2BatchCommitment identity, SettlementBatchSnapshot snapshot)
    {
        var recorded = snapshot.Commitment
            ?? throw new InvalidDataException($"Missing L1 commitment for {identity.ChainId}/{identity.BatchNumber}");
        var expected = identity with { Proof = recorded.Proof };
        if (!expected.Equals(recorded))
            throw new InvalidDataException(
                $"L1 commitment for batch {identity.ChainId}/{identity.BatchNumber} differs from the recovered artifact");
        return recorded;
    }
}
