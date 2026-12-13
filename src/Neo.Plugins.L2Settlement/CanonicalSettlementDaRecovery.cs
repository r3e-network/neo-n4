using Neo.L2;
using Neo.L2.Batch;
using Neo.L2.Executor.ProofWitness;
using Neo.L2.Persistence;
using Neo.L2.State;

namespace Neo.Plugins.L2;

/// <summary>Independent production-DA reconstruction for the canonical settlement pipeline.</summary>
/// <remarks>See doc.md §7.4, §7.5, §8, §12, and §15.1.</remarks>
public sealed partial class CanonicalSettlementPipeline
{
    /// <summary>
    /// Retrieve one canonical execution payload through an independently operated production DA
    /// reader, replay it through the configured executor, and immutably commit the complete witness
    /// artifact. If L1 already records this batch, every commitment field except proof bytes must
    /// match the replayed artifact. Existing local artifacts are never replaced.
    /// </summary>
    /// <remarks>
    /// Unknown batches become ordinary unproved settlement candidates. Pending, Challengeable, and
    /// Finalized batches fail closed unless <see cref="ISettlementBatchCommitmentClient"/> is wired.
    /// This is a batch artifact/state-replay primitive, not a claim of complete historical-state
    /// reconstruction or a substitute for funded production disaster-recovery drills.
    /// </remarks>
    public async ValueTask<UInt256> RecoverFromDaAsync(
        DAReceipt receipt,
        IProductionDAReader daReader,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(daReader);
        await _reconcileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsurePendingRollbackCompletedAsync(cancellationToken).ConfigureAwait(false);
            return await RecoverFromDaUnderGateAsync(
                receipt, daReader, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ReleaseReconcileGate();
        }
    }

    private async ValueTask<UInt256> RecoverFromDaUnderGateAsync(
        DAReceipt receipt,
        IProductionDAReader daReader,
        CancellationToken cancellationToken)
    {
        if (daReader.Mode != _daWriter.Mode
            || daReader.ReceiptKind != _daWriter.ReceiptKind
            || !receipt.HasRequiredMetadata(_daWriter.Mode, _daWriter.ReceiptKind))
        {
            throw new InvalidDataException(
                "DA recovery reader or receipt does not match the configured production DA profile");
        }

        var retrieved = await daReader.ReadAsync(receipt, cancellationToken).ConfigureAwait(false);
        if (retrieved is not { } encodedPayload || encodedPayload.IsEmpty)
            throw new InvalidDataException("production DA reader returned no execution payload");
        if (!receipt.Commitment.Equals(
                ExecutionPayloadSerializer.ComputeCommitment(encodedPayload.Span)))
        {
            throw new InvalidDataException(
                "DA receipt commitment does not match the independently retrieved bytes");
        }

        var payload = ExecutionPayloadSerializer.Decode(encodedPayload.Span);
        if (!ExecutionPayloadSerializer.Encode(payload).AsSpan().SequenceEqual(encodedPayload.Span))
            throw new InvalidDataException("retrieved execution payload is not canonical");
        if (payload.ChainId != _profile.ChainId)
        {
            throw new InvalidDataException(
                $"DA payload chain {payload.ChainId} does not match pipeline chain {_profile.ChainId}");
        }

        var batch = new SealedBatch(
            payload.ChainId,
            payload.BatchNumber,
            payload.FirstBlock,
            payload.LastBlock,
            payload.PreStateRoot,
            payload.Transactions,
            payload.L1Messages,
            payload.BlockContext,
            payload.ForcedInclusions);
        var history = await GetInboxHistoryAsync(cancellationToken).ConfigureAwait(false);
        await ValidateBatchContinuityAsync(batch, cancellationToken).ConfigureAwait(false);
        var view = await ReadSettlementBatchAsync(
            batch.ChainId, batch.BatchNumber, cancellationToken).ConfigureAwait(false);
        var existing = await _store.GetAsync(
            batch.ChainId, batch.BatchNumber, cancellationToken).ConfigureAwait(false);
        if (view.Status == BatchStatus.Reverted && existing is not null)
        {
            var prior = await _store.GetProofAsync(existing.ContentHash, cancellationToken).ConfigureAwait(false);
            (view, _) = await ResolveRevertedHeightAsync(existing, prior, cancellationToken).ConfigureAwait(false);
        }
        var status = view.Status;
        if (status == BatchStatus.Reverted)
            throw new InvalidDataException("cannot recover a reverted settlement batch as canonical");

        CheckInboxAdmission(history, batch, existing is not null);
        ProofWitnessArtifactV1 artifact;
        if (existing is not null)
        {
            if (!existing.ExecutionPayload.Equals(payload) || !existing.DAReceipt.Equals(receipt))
                throw new InvalidOperationException(
                    "existing canonical artifact conflicts with the independently recovered DA payload");
            artifact = existing;
        }
        else
        {
            var execution = await _executor.ApplyBatchWithWitnessAsync(batch, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException("IProofWitnessBatchExecutor returned null");
            ValidateExecution(batch, execution);
            artifact = CreateCanonicalArtifact(batch, execution, receipt);
        }

        var artifactBytes = ValidateCommittedArtifact(artifact);
        var recorded = ValidateRecordedBatchCommitment(artifact, view);
        var finalizedHash = status == BatchStatus.Finalized
            ? await ValidateFinalizedIdentityAsync(artifact, recorded!, cancellationToken).ConfigureAwait(false)
            : null;
        var manifest = await _store.GetProofAsync(artifact.ContentHash, cancellationToken)
            .ConfigureAwait(false);
        if (manifest is not null)
        {
            ValidateManifest(artifact, manifest);
            if (manifest.SettlementObserved && status == BatchStatus.Unknown)
                throw new InvalidDataException("locally observed settlement is missing from L1 during DA recovery");
            if (manifest.SettlementFinalized && status != BatchStatus.Finalized)
                throw new InvalidDataException("L1 settlement status regressed after local finalization");
        }

        if (existing is null)
            artifact = await CommitCanonicalArtifactAsync(
                artifact, artifactBytes, history, cancellationToken).ConfigureAwait(false);
        else
            EnsureHistoryCurrent(history);

        // A previous attempt can stop after any durable operation. The artifact
        // alone says nothing about state replay, proof retention or output supply.
        await EnsureExecutionStateCommittedAsync(artifact, cancellationToken).ConfigureAwait(false);
        PublishCommittedDeposits(artifact);
        if (recorded is not null)
        {
            await RecoverObservedProofAsync(artifact, recorded, manifest, finalizedHash, cancellationToken)
                .ConfigureAwait(false);
        }
        await EmitRecoveryMetricsAsync(cancellationToken).ConfigureAwait(false);
        return artifact.ExecutionResult.PostStateRoot;
    }

    private async ValueTask RecoverObservedProofAsync(
        ProofWitnessArtifactV1 artifact,
        L2BatchCommitment recorded,
        ProofResultManifest? manifest,
        UInt256? finalizedHash,
        CancellationToken cancellationToken)
    {
        var finalized = finalizedHash is not null;
        if (manifest is null && !recorded.Proof.IsEmpty)
        {
            manifest = new ProofResultManifest
            {
                ProofType = artifact.ProofType,
                ChainId = artifact.ChainId,
                BatchNumber = artifact.BatchNumber,
                ArtifactContentHash = artifact.ContentHash,
                PublicInputHash = recorded.PublicInputHash,
                VerificationKeyId = artifact.VerificationKeyId,
                ProofSystem = artifact.ProofSystem,
                ExecutionSemanticId = artifact.ExecutionSemanticId,
                Proof = recorded.Proof.ToArray(),
                PublicValues = ReadOnlyMemory<byte>.Empty,
                SubmissionState = ProofSubmissionState.SettlementObserved,
                SettlementFinalized = false,
                ForcedInclusionFinalized = false,
            };
            ValidateManifest(artifact, manifest);
            await _store.PutProofAsync(manifest, cancellationToken).ConfigureAwait(false);
        }
        manifest ??= await ProveCommittedArtifactAsync(artifact, cancellationToken).ConfigureAwait(false);
        if (finalizedHash is not null)
            await _store.MarkSettlementFinalizedWithCommitmentAsync(
                artifact.ContentHash, finalizedHash, cancellationToken).ConfigureAwait(false);
        else if (!manifest.SettlementObserved)
            await _store.MarkSubmissionObservedAsync(artifact.ContentHash, cancellationToken).ConfigureAwait(false);

        var persisted = await ReadManifestAsync(artifact.ContentHash, cancellationToken).ConfigureAwait(false);
        ValidateManifest(artifact, persisted);
        if (!persisted.SettlementObserved || persisted.SettlementFinalized != finalized
            || !persisted.Proof.Span.SequenceEqual(manifest.Proof.Span))
            throw new InvalidDataException("persisted proof manifest differs from the recovered settlement");

        if (finalized)
        {
            var revision = _store.CanonicalHistoryRevision;
            await PublishFinalizedOutputsAsync(artifact, persisted, recorded.Proof, cancellationToken).ConfigureAwait(false);
            EnsurePublicationCurrent(revision);
            await AcknowledgeProofArtifactsAsync(artifact, cancellationToken).ConfigureAwait(false);
        }
    }

    private ProofWitnessArtifactV1 CreateCanonicalArtifact(
        SealedBatch batch,
        ProofWitnessExecutionResult execution,
        DAReceipt receipt)
    {
        var publicInputs = BuildPublicInputs(
            batch, execution.ExecutionResult, receipt.Commitment);
        return ProofWitnessArtifactV1.Create(
            _profile.ProofType,
            _profile.ProofSystem,
            _profile.VerificationKeyId,
            execution.ExecutionSemanticId,
            execution.WitnessAuthenticated,
            batch.ChainId,
            batch.BatchNumber,
            batch.FirstBlock,
            batch.LastBlock,
            batch.ToExecutionPayload(),
            execution.StateWitness,
            execution.ExecutionResult,
            execution.Effects,
            receipt,
            publicInputs);
    }
}
