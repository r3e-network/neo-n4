using Neo.L2;
using Neo.L2.Batch;
using Neo.L2.Messaging;
using Neo.L2.Persistence;
using Neo.L2.State;
using Neo.L2.Telemetry;

namespace Neo.Plugins.L2;

public sealed partial class CanonicalSettlementPipeline
{
    /// <summary>
    /// Recover committed artifacts in order, prove missing manifests, reconcile L1 state, and
    /// submit batches that are still unknown to settlement.
    /// </summary>
    public async Task ReconcileAsync(
        int maximumBatches = int.MaxValue,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (maximumBatches <= 0)
            throw new ArgumentOutOfRangeException(nameof(maximumBatches));
        await _reconcileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsurePendingRollbackCompletedAsync(cancellationToken).ConfigureAwait(false);
            var processed = 0;
            var watermark = await _store.GetFullyReconciledWatermarkAsync(
                _profile.ChainId, cancellationToken).ConfigureAwait(false);
            var expectedBatchNumber = checked(watermark + 1);
            await foreach (var artifact in _store.EnumerateCommittedFromAsync(
                _profile.ChainId, expectedBatchNumber, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var recovery = await _store.GetSettlementRecoveryAsync(
                    artifact.ContentHash, cancellationToken).ConfigureAwait(false);
                if (recovery?.State == SettlementRecoveryState.Poisoned)
                {
                    await EmitRecoveryMetricsAsync(cancellationToken).ConfigureAwait(false);
                    throw new SettlementPoisonedException(recovery);
                }

                try
                {
                    if (artifact.BatchNumber != expectedBatchNumber)
                        throw new InvalidDataException(
                            $"durable settlement is non-contiguous: expected batch " +
                            $"{expectedBatchNumber}, got {artifact.BatchNumber}");
                    if (expectedBatchNumber == ulong.MaxValue)
                        throw new InvalidDataException(
                            "durable settlement cannot advance beyond the maximum batch number");
                    expectedBatchNumber++;
                    ValidateCommittedArtifact(artifact);
                    await ValidateDaReceiptAsync(
                        artifact.DAReceipt,
                        ExecutionPayloadSerializer.ComputeCommitment(artifact.ExecutionPayload),
                        cancellationToken).ConfigureAwait(false);
                    var manifest = await _store.GetProofAsync(
                        artifact.ContentHash, cancellationToken).ConfigureAwait(false);
                    if (manifest is null)
                        manifest = await ProveCommittedArtifactAsync(
                            artifact, cancellationToken).ConfigureAwait(false);
                    ValidateManifest(artifact, manifest);
                    var hasForcedNonces =
                        artifact.ExecutionPayload.ForcedInclusions.Count != 0;
                    var needsSettlement = !manifest.SettlementFinalized;
                    var needsForcedFinalization =
                        hasForcedNonces && !manifest.ForcedInclusionFinalized;
                    if (!needsSettlement && !needsForcedFinalization)
                    {
                        await PublishFinalizedOutputsAsync(
                            artifact, cancellationToken).ConfigureAwait(false);
                        await AcknowledgeProofArtifactsAsync(
                            artifact, cancellationToken).ConfigureAwait(false);
                        await ClearRecoveryAsync(artifact, cancellationToken).ConfigureAwait(false);
                        if (CanAdvanceReconciledWatermark(artifact) && artifact.BatchNumber > watermark)
                        {
                            await _store.SetFullyReconciledWatermarkAsync(
                                _profile.ChainId, artifact.BatchNumber, cancellationToken).ConfigureAwait(false);
                            watermark = artifact.BatchNumber;
                        }
                        continue;
                    }

                    BatchStatus? status = null;
                    if (needsSettlement)
                    {
                        status = await _client.GetBatchStatusAsync(
                            artifact.ChainId,
                            artifact.BatchNumber,
                            cancellationToken).ConfigureAwait(false);
                        if (status == BatchStatus.Reverted)
                        {
                            await RollBackRevertedTailAsync(artifact, cancellationToken)
                                .ConfigureAwait(false);
                            processed++;
                            break;
                        }
                        if (status != BatchStatus.Unknown)
                        {
                            await ValidateRecordedBatchCommitmentAsync(
                                artifact, status.Value, cancellationToken).ConfigureAwait(false);
                        }
                        if (status == BatchStatus.Unknown)
                        {
                            if (manifest.SettlementObserved)
                                throw new InvalidOperationException(
                                    "previously observed settlement batch is now unknown; automatic resubmission is disabled");
                            manifest = await ReconcileUnknownSubmissionAsync(
                                artifact, manifest, cancellationToken).ConfigureAwait(false);
                        }
                        else if (status == BatchStatus.Finalized)
                        {
                            await _store.MarkSettlementFinalizedAsync(
                                artifact.ContentHash, cancellationToken).ConfigureAwait(false);
                            manifest = await ReadManifestAsync(
                                artifact.ContentHash, cancellationToken).ConfigureAwait(false);
                        }
                        else if (status is BatchStatus.Pending or BatchStatus.Challengeable)
                        {
                            status = await FinalizeExpiredWindowAsync(
                                artifact,
                                status.Value,
                                cancellationToken).ConfigureAwait(false);
                            if (status == BatchStatus.Reverted)
                            {
                                await RollBackRevertedTailAsync(artifact, cancellationToken)
                                    .ConfigureAwait(false);
                                processed++;
                                break;
                            }
                            if (status == BatchStatus.Finalized)
                            {
                                await ValidateRecordedBatchCommitmentAsync(
                                    artifact, status.Value, cancellationToken).ConfigureAwait(false);
                                await _store.MarkSettlementFinalizedAsync(
                                    artifact.ContentHash, cancellationToken).ConfigureAwait(false);
                            }
                            else
                            {
                                await _store.MarkSubmissionObservedAsync(
                                    artifact.ContentHash, cancellationToken).ConfigureAwait(false);
                            }
                            manifest = await ReadManifestAsync(
                                artifact.ContentHash, cancellationToken).ConfigureAwait(false);
                        }
                        else
                        {
                            throw new InvalidDataException(
                                $"settlement client returned unknown batch status {status}");
                        }

                        if (!manifest.SettlementFinalized)
                        {
                            await ClearRecoveryAsync(artifact, cancellationToken).ConfigureAwait(false);
                            processed++;
                            break;
                        }
                    }

                    var forcedFinalizedNow = false;
                    if (hasForcedNonces && !manifest.ForcedInclusionFinalized)
                    {
                        status ??= await _client.GetBatchStatusAsync(
                            artifact.ChainId,
                            artifact.BatchNumber,
                            cancellationToken).ConfigureAwait(false);
                        if (status == BatchStatus.Reverted)
                        {
                            await RollBackRevertedTailAsync(artifact, cancellationToken)
                                .ConfigureAwait(false);
                            processed++;
                            break;
                        }
                        if (status == BatchStatus.Finalized)
                        {
                            var finalizer = _forcedInclusionFinalizer
                                ?? throw new InvalidOperationException(
                                    "finalized forced-inclusion batch requires an L1 finalization client");
                            await finalizer.ConsumeAndConfirmAsync(
                                artifact.ChainId,
                                artifact.BatchNumber,
                                artifact.ExecutionPayload.ForcedInclusions,
                                cancellationToken).ConfigureAwait(false);
                            await _store.MarkForcedInclusionFinalizedAsync(
                                artifact.ContentHash, cancellationToken).ConfigureAwait(false);
                            forcedFinalizedNow = true;
                        }
                    }

                    var isFullyReconciled = manifest.SettlementFinalized
                        && (!hasForcedNonces || manifest.ForcedInclusionFinalized || forcedFinalizedNow);
                    if (manifest.SettlementFinalized)
                    {
                        await PublishFinalizedOutputsAsync(
                            artifact, cancellationToken).ConfigureAwait(false);
                        await AcknowledgeProofArtifactsAsync(
                            artifact, cancellationToken).ConfigureAwait(false);
                    }
                    await ClearRecoveryAsync(artifact, cancellationToken).ConfigureAwait(false);
                    if (CanAdvanceReconciledWatermark(artifact) && isFullyReconciled && artifact.BatchNumber > watermark)
                    {
                        await _store.SetFullyReconciledWatermarkAsync(
                            _profile.ChainId, artifact.BatchNumber, cancellationToken).ConfigureAwait(false);
                        watermark = artifact.BatchNumber;
                    }
                    processed++;
                    if (processed >= maximumBatches) break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException
                    and not StackOverflowException)
                {
                    if (await _store.GetSettlementRollbackAsync(
                        _profile.ChainId, cancellationToken).ConfigureAwait(false) is null)
                    {
                        await RecordFailureAsync(artifact, exception, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    throw;
                }
            }
            await EmitRecoveryMetricsAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ReleaseReconcileGate();
        }
    }

    private async ValueTask<BatchStatus> FinalizeExpiredWindowAsync(
        ProofWitnessArtifactV1 artifact,
        BatchStatus status,
        CancellationToken cancellationToken)
    {
        if (status != BatchStatus.Challengeable || _settlementWindowFinalizer is null)
            return status;
        if (!await _settlementWindowFinalizer.IsWindowExpiredAsync(
                artifact.ChainId, artifact.BatchNumber, cancellationToken).ConfigureAwait(false))
            return status;
        await _settlementWindowFinalizer.FinalizeIfPastWindowAsync(
            artifact.ChainId, artifact.BatchNumber, cancellationToken).ConfigureAwait(false);
        var refreshed = await _client.GetBatchStatusAsync(
            artifact.ChainId, artifact.BatchNumber, cancellationToken).ConfigureAwait(false);
        return refreshed is BatchStatus.Finalized or BatchStatus.Reverted ? refreshed : status;
    }

    /// <summary>Count committed artifacts that have not been observed on L1.</summary>
    public async ValueTask<int> GetPendingCountAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var watermark = await _store.GetFullyReconciledWatermarkAsync(
            _profile.ChainId, cancellationToken).ConfigureAwait(false);
        var count = 0;
        await foreach (var artifact in _store.EnumerateCommittedFromAsync(
            _profile.ChainId, checked(watermark + 1), cancellationToken))
        {
            var manifest = await _store.GetProofAsync(
                artifact.ContentHash, cancellationToken).ConfigureAwait(false);
            if (manifest?.SettlementFinalized != true
                || (artifact.ExecutionPayload.ForcedInclusions.Count != 0
                    && manifest.ForcedInclusionFinalized != true))
                count++;
        }
        return count;
    }

    /// <summary>Read durable pending, retry, and poison state for operators and health checks.</summary>
    public async ValueTask<SettlementRecoveryStatus> GetRecoveryStatusAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return await ReadRecoveryStatusAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<SettlementRecoveryStatus> ReadRecoveryStatusAsync(
        CancellationToken cancellationToken)
    {
        var watermark = await _store.GetFullyReconciledWatermarkAsync(
            _profile.ChainId, cancellationToken).ConfigureAwait(false);
        var pendingCount = 0;
        var confirmationLagBatches = 0;
        SettlementRecoveryCheckpoint? earliestRecovery = null;
        await foreach (var artifact in _store.EnumerateCommittedFromAsync(
            _profile.ChainId, checked(watermark + 1), cancellationToken))
        {
            var manifest = await _store.GetProofAsync(
                artifact.ContentHash, cancellationToken).ConfigureAwait(false);
            if (manifest?.SettlementFinalized != true)
                confirmationLagBatches++;
            var pending = manifest?.SettlementFinalized != true
                || (artifact.ExecutionPayload.ForcedInclusions.Count != 0
                    && manifest.ForcedInclusionFinalized != true);
            if (!pending) continue;
            pendingCount++;
            earliestRecovery ??= await _store.GetSettlementRecoveryAsync(
                artifact.ContentHash, cancellationToken).ConfigureAwait(false);
        }

        return new SettlementRecoveryStatus
        {
            PendingCount = pendingCount,
            ConfirmationLagBatches = confirmationLagBatches,
            State = earliestRecovery?.State,
            BlockedBatchNumber = earliestRecovery?.BatchNumber,
            ArtifactContentHash = earliestRecovery?.ArtifactContentHash,
            RetryCount = earliestRecovery?.RetryCount ?? 0,
            LastError = earliestRecovery?.LastError,
            FirstFailureAtUnixMilliseconds = earliestRecovery?.FirstFailureAtUnixMilliseconds,
            LastFailureAtUnixMilliseconds = earliestRecovery?.LastFailureAtUnixMilliseconds,
        };
    }

    /// <summary>
    /// Reset the exact poisoned artifact after the operator corrects its prover, DA, RPC, or L1
    /// state. The canonical artifact and proof/submission reconciliation state are retained.
    /// </summary>
    public async Task RecoverPoisonedBatchAsync(
        ulong batchNumber,
        UInt256 artifactContentHash,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(artifactContentHash);
        await _reconcileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var artifact = await _store.GetAsync(
                _profile.ChainId, batchNumber, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException(
                    $"No canonical settlement artifact exists for batch {batchNumber}");
            if (!artifact.ContentHash.Equals(artifactContentHash))
                throw new InvalidOperationException(
                    "Operator recovery content hash does not match the canonical artifact");
            await _store.ResetSettlementRecoveryAsync(
                artifact.ChainId,
                artifact.BatchNumber,
                artifact.ContentHash,
                cancellationToken).ConfigureAwait(false);
            await EmitRecoveryMetricsAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ReleaseReconcileGate();
        }
    }

    /// <summary>Return forced-inclusion nonces tracked by durable artifacts.</summary>
    public ValueTask<IReadOnlyCollection<ulong>> GetTrackedForcedInclusionNoncesAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return _store.GetTrackedForcedInclusionNoncesAsync(
            _profile.ChainId, cancellationToken);
    }

    /// <summary>Return L1 messages from canonical durable artifacts without an L1 refresh.</summary>
    public async ValueTask<IReadOnlyList<CrossChainMessage>> GetDurableL1MessagesAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _reconcileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var messages = new List<CrossChainMessage>();
            await foreach (var artifact in _store.EnumerateCommittedAsync(
                _profile.ChainId, cancellationToken))
            {
                ValidateCommittedArtifact(artifact);
                messages.AddRange(artifact.ExecutionPayload.L1Messages);
            }
            return messages;
        }
        finally
        {
            ReleaseReconcileGate();
        }
    }

    private async ValueTask RecordFailureAsync(
        ProofWitnessArtifactV1 artifact,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var message = string.IsNullOrWhiteSpace(exception.Message)
            ? exception.GetType().Name
            : $"{exception.GetType().Name}: {exception.Message}";
        await _store.RecordSettlementFailureAsync(
            artifact.ChainId,
            artifact.BatchNumber,
            artifact.ContentHash,
            message,
            _maxAutomaticRetries,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            cancellationToken).ConfigureAwait(false);
        _metrics.SafeIncrementCounter(MetricNames.SettlementRetries);
        await EmitRecoveryMetricsAsync(cancellationToken).ConfigureAwait(false);
    }

    private bool CanAdvanceReconciledWatermark(ProofWitnessArtifactV1 artifact)
    {
        var result = artifact.ExecutionResult;
        var hasMessages = !result.L2ToL1MessageRoot.Equals(UInt256.Zero)
            || !result.L2ToL2MessageRoot.Equals(UInt256.Zero);
        if (hasMessages && _finalizedMessageProofSinks.Count == 0)
            return false;
        var hasWithdrawals = !result.WithdrawalRoot.Equals(UInt256.Zero);
        if (hasWithdrawals && !_finalizedMessageProofSinks.Any(static s => s is IFinalizedWithdrawalProofSink))
            return false;
        return true;
    }

    private ValueTask ClearRecoveryAsync(
        ProofWitnessArtifactV1 artifact,
        CancellationToken cancellationToken)
        => _store.ClearSettlementRecoveryAsync(
            artifact.ChainId,
            artifact.BatchNumber,
            artifact.ContentHash,
            cancellationToken);

    private async ValueTask EmitRecoveryMetricsAsync(CancellationToken cancellationToken)
    {
        var status = await ReadRecoveryStatusAsync(cancellationToken).ConfigureAwait(false);
        _metrics.SafeSetGauge(MetricNames.SettlementPending, status.PendingCount);
        _metrics.SafeSetGauge(
            MetricNames.SettlementConfirmationLagBatches,
            status.ConfirmationLagBatches);
        _metrics.SafeSetGauge(
            MetricNames.SettlementPoisoned,
            status.State == SettlementRecoveryState.Poisoned ? 1 : 0);
    }

    private async ValueTask<ProofResultManifest> ReconcileUnknownSubmissionAsync(
        ProofWitnessArtifactV1 artifact,
        ProofResultManifest manifest,
        CancellationToken cancellationToken)
    {
        if (manifest.SubmissionState == ProofSubmissionState.ProofReady)
        {
            await BroadcastAndPersistAsync(
                artifact, manifest, null, cancellationToken).ConfigureAwait(false);
            return await ReadManifestAsync(
                artifact.ContentHash, cancellationToken).ConfigureAwait(false);
        }

        if (manifest.SubmissionState != ProofSubmissionState.Submitted
            || manifest.L1TransactionHash is null)
            throw new InvalidDataException(
                "unobserved proof manifest has an invalid durable submission state");
        if (_client is not ISettlementTransactionStatusClient transactionClient)
            throw new InvalidOperationException(
                "batch is unknown and a submission transaction is persisted, but the settlement " +
                "client cannot reconcile transaction status; automatic duplicate submission is disabled");

        var transactionStatus = await transactionClient.GetTransactionStatusAsync(
            manifest.L1TransactionHash, cancellationToken).ConfigureAwait(false);
        switch (transactionStatus)
        {
            case SettlementTransactionStatus.Pending:
                return manifest;
            case SettlementTransactionStatus.Dropped:
            case SettlementTransactionStatus.Reverted:
                await BroadcastAndPersistAsync(
                    artifact,
                    manifest,
                    manifest.L1TransactionHash,
                    cancellationToken).ConfigureAwait(false);
                return await ReadManifestAsync(
                    artifact.ContentHash, cancellationToken).ConfigureAwait(false);
            case SettlementTransactionStatus.Confirmed:
                throw new InvalidOperationException(
                    "submission transaction is confirmed but the settlement batch is unknown; " +
                    "automatic resubmission is disabled until L1 state is reconciled");
            case SettlementTransactionStatus.Unknown:
                throw new InvalidOperationException(
                    "submission transaction status is unknown; automatic resubmission is disabled");
            default:
                throw new InvalidDataException(
                    $"settlement client returned unknown transaction status {transactionStatus}");
        }
    }
}
