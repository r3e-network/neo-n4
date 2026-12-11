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
        await ValidateBatchContinuityAsync(
            batch, cancellationToken, validateL1GenesisAnchor: false).ConfigureAwait(false);
        var status = await _client.GetBatchStatusAsync(
            batch.ChainId, batch.BatchNumber, cancellationToken).ConfigureAwait(false);
        if (status == BatchStatus.Reverted)
            throw new InvalidDataException("cannot recover a reverted settlement batch as canonical");
        if (status != BatchStatus.Unknown && _client is not ISettlementBatchCommitmentClient)
        {
            throw new InvalidOperationException(
                "L1 reports this batch as present, but the settlement client cannot read its canonical commitment");
        }

        var existing = await _store.GetAsync(
            batch.ChainId, batch.BatchNumber, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            ValidateCommittedArtifact(existing);
            if (!existing.ExecutionPayload.Equals(payload) || !existing.DAReceipt.Equals(receipt))
            {
                throw new InvalidOperationException(
                    "existing canonical artifact conflicts with the independently recovered DA payload");
            }
            await ValidateRecordedBatchCommitmentAsync(
                existing, status, cancellationToken).ConfigureAwait(false);
            await EnsureExecutionStateCommittedAsync(existing, cancellationToken)
                .ConfigureAwait(false);
            if (status == BatchStatus.Finalized)
            {
                await PublishFinalizedOutputsAsync(existing, cancellationToken)
                    .ConfigureAwait(false);
            }
            return existing.ExecutionResult.PostStateRoot;
        }

        var execution = await _executor.ApplyBatchWithWitnessAsync(batch, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("IProofWitnessBatchExecutor returned null");
        ValidateExecution(batch, execution);
        var artifact = CreateCanonicalArtifact(batch, execution, receipt);
        ValidateCommittedArtifact(artifact);
        var recordedCommitment = await ValidateRecordedBatchCommitmentAsync(
            artifact, status, cancellationToken).ConfigureAwait(false);

        var artifactBytes = ProofWitnessArtifactSerializer.Encode(artifact);
        await _store.CommitAsync(artifact, cancellationToken).ConfigureAwait(false);
        var persisted = await _store.GetAsync(
            artifact.ChainId, artifact.BatchNumber, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "proof witness store did not return the recovered artifact");
        if (!persisted.ContentHash.Equals(artifact.ContentHash)
            || !ProofWitnessArtifactSerializer.Encode(persisted).AsSpan().SequenceEqual(artifactBytes))
        {
            throw new InvalidOperationException(
                "persisted artifact differs from the canonical recovered bytes");
        }
        await EnsureExecutionStateCommittedAsync(persisted, cancellationToken).ConfigureAwait(false);
        InvalidateCachedDurableCheckpoint();
        if (status is BatchStatus.Pending or BatchStatus.Challengeable or BatchStatus.Finalized)
        {
            var existingManifest = await _store.GetProofAsync(
                persisted.ContentHash, cancellationToken).ConfigureAwait(false);
            if (existingManifest is null)
            {
                if (recordedCommitment is not null && !recordedCommitment.Proof.IsEmpty)
                {
                    var recoveredManifest = new ProofResultManifest
                    {
                        ProofType = persisted.ProofType,
                        ChainId = persisted.ChainId,
                        BatchNumber = persisted.BatchNumber,
                        ArtifactContentHash = persisted.ContentHash,
                        PublicInputHash = recordedCommitment.PublicInputHash,
                        VerificationKeyId = persisted.VerificationKeyId,
                        ProofSystem = persisted.ProofSystem,
                        ExecutionSemanticId = persisted.ExecutionSemanticId,
                        Proof = recordedCommitment.Proof.ToArray(),
                        PublicValues = ReadOnlyMemory<byte>.Empty,
                        SubmissionState = ProofSubmissionState.SettlementObserved,
                        SettlementFinalized = status == BatchStatus.Finalized,
                        ForcedInclusionFinalized = false,
                    };
                    ValidateManifest(persisted, recoveredManifest);
                    await _store.PutProofAsync(recoveredManifest, cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    await ProveCommittedArtifactAsync(persisted, cancellationToken)
                        .ConfigureAwait(false);
                    if (status == BatchStatus.Finalized)
                    {
                        await _store.MarkSettlementFinalizedAsync(
                            persisted.ContentHash, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await _store.MarkSubmissionObservedAsync(
                            persisted.ContentHash, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
        if (status == BatchStatus.Finalized)
        {
            await PublishFinalizedOutputsAsync(persisted, cancellationToken)
                .ConfigureAwait(false);
            await AcknowledgeProofArtifactsAsync(persisted, cancellationToken)
                .ConfigureAwait(false);
        }
        await EmitRecoveryMetricsAsync(cancellationToken).ConfigureAwait(false);
        return persisted.ExecutionResult.PostStateRoot;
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

    private async ValueTask<L2BatchCommitment?> ValidateRecordedBatchCommitmentAsync(
        ProofWitnessArtifactV1 artifact,
        BatchStatus status,
        CancellationToken cancellationToken)
    {
        if (status == BatchStatus.Unknown) return null;
        if (status is not (BatchStatus.Pending or BatchStatus.Challengeable or BatchStatus.Finalized))
            throw new InvalidDataException($"cannot validate batch commitment for status {status}");
        if (_client is not ISettlementBatchCommitmentClient commitmentClient)
        {
            throw new InvalidOperationException(
                "L1 reports this batch as present, but the settlement client cannot read its canonical commitment");
        }

        var recorded = await commitmentClient.GetBatchCommitmentAsync(
            artifact.ChainId, artifact.BatchNumber, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("settlement client returned a null batch commitment");
        var expected = new L2BatchCommitment
        {
            ChainId = artifact.ChainId,
            BatchNumber = artifact.BatchNumber,
            FirstBlock = artifact.FirstBlock,
            LastBlock = artifact.LastBlock,
            PreStateRoot = artifact.ExecutionPayload.PreStateRoot,
            PostStateRoot = artifact.ExecutionResult.PostStateRoot,
            TxRoot = artifact.ExecutionResult.TxRoot,
            ReceiptRoot = artifact.ExecutionResult.ReceiptRoot,
            WithdrawalRoot = artifact.ExecutionResult.WithdrawalRoot,
            L2ToL1MessageRoot = artifact.ExecutionResult.L2ToL1MessageRoot,
            L2ToL2MessageRoot = artifact.ExecutionResult.L2ToL2MessageRoot,
            DACommitment = artifact.DAReceipt.Commitment,
            PublicInputHash = StateRootCalculator.HashPublicInputs(artifact.PublicInputs),
            ProofType = artifact.ProofType,
            Proof = recorded.Proof,
        };
        if (!expected.Equals(recorded))
        {
            throw new InvalidDataException(
                $"L1 commitment for batch {artifact.ChainId}/{artifact.BatchNumber} differs from the recovered artifact");
        }
        return recorded;
    }
}
