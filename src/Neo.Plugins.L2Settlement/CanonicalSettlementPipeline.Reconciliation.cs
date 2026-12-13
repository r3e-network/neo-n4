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
    public Task ReconcileAsync(
        int maximumBatches = int.MaxValue,
        CancellationToken cancellationToken = default)
        => ReconcileCoreAsync(maximumBatches, 0, cancellationToken);

    internal async Task ReconcileCoreAsync(
        int maximumBatches, ulong throughBatch, CancellationToken cancellationToken)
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
            if (watermark != 0 &&
                await ReadFinalizedOrRecoverRollbackAsync(watermark, cancellationToken).ConfigureAwait(false) is null)
                return;
            var expectedBatchNumber = checked(watermark + 1);
            await foreach (var artifact in _store.EnumerateCommittedFromAsync(
                _profile.ChainId, expectedBatchNumber, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var historyRevision = _store.CanonicalHistoryRevision;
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
                    L2BatchCommitment? recorded;
                    if (!needsSettlement)
                    {
                        // A pending forced-inclusion acknowledgment or proof sink can
                        // hold the watermark behind a locally finalized batch.
                        recorded = await ReadFinalizedOrRecoverRollbackAsync(
                            artifact.BatchNumber, cancellationToken, artifact).ConfigureAwait(false);
                        if (recorded is null) return;
                    }
                    else
                    {
                        var view = await ReadSettlementBatchAsync(
                            artifact.ChainId,
                            artifact.BatchNumber,
                            cancellationToken).ConfigureAwait(false);
                        SettlementTransactionStatus? replacementTransaction = null;
                        var wasReverted = view.Status == BatchStatus.Reverted;
                        if (wasReverted)
                        {
                            (view, replacementTransaction) = await ResolveRevertedHeightAsync(
                                artifact, manifest, cancellationToken).ConfigureAwait(false);
                        }
                        if (view.Status == BatchStatus.Unknown)
                        {
                            if (manifest.SettlementObserved)
                                throw new InvalidOperationException(
                                    "previously observed settlement batch is now unknown; automatic resubmission is disabled");
                            var firstSubmission = manifest.SubmissionState == ProofSubmissionState.ProofReady;
                            if (wasReverted && (firstSubmission || replacementTransaction is
                                SettlementTransactionStatus.Dropped or SettlementTransactionStatus.Reverted))
                            {
                                var root = await _client.GetCanonicalStateRootAsync(artifact.ChainId, cancellationToken)
                                    .ConfigureAwait(false);
                                if (!artifact.ExecutionPayload.PreStateRoot.Equals(root))
                                    throw new InvalidDataException("Replacement batch does not extend the current L1 root");
                            }
                            manifest = await ReconcileUnknownSubmissionAsync(
                                artifact, manifest, cancellationToken, replacementTransaction).ConfigureAwait(false);

                            // One background wakeup can cover many durable batches. Probe
                            // a fresh submission once when a successor is waiting. Only
                            // verified finality allows the scan to continue to that batch.
                            if (firstSubmission && !wasReverted && artifact.BatchNumber < throughBatch)
                                view = await ReadSettlementBatchAsync(
                                    artifact.ChainId, artifact.BatchNumber, cancellationToken).ConfigureAwait(false);
                        }
                        if (view.Status == BatchStatus.Reverted)
                        {
                            await RefreshAfterReversionAsync(cancellationToken).ConfigureAwait(false);
                            return;
                        }
                        recorded = ValidateRecordedBatchCommitment(artifact, view);
                        if (view.Status == BatchStatus.Finalized)
                        {
                            await ConfirmFinalityAsync(artifact, recorded!, cancellationToken).ConfigureAwait(false);
                            manifest = await ReadManifestAsync(
                                artifact.ContentHash, cancellationToken).ConfigureAwait(false);
                        }
                        else if (view.Status is BatchStatus.Pending or BatchStatus.Challengeable)
                        {
                            if (!manifest.SettlementObserved)
                                await _store.MarkSubmissionObservedAsync(
                                    artifact.ContentHash, cancellationToken).ConfigureAwait(false);
                            view = view.Status == BatchStatus.Pending
                                ? await FinalizePendingAsync(artifact, view, cancellationToken).ConfigureAwait(false)
                                : await FinalizeExpiredWindowAsync(artifact, view, cancellationToken).ConfigureAwait(false);
                            if (view.Status == BatchStatus.Reverted)
                            {
                                await RefreshAfterReversionAsync(cancellationToken).ConfigureAwait(false);
                                return;
                            }
                            if (view.Status == BatchStatus.Finalized)
                            {
                                if (recorded != view.Commitment)
                                    throw new InvalidDataException(
                                        $"L1 commitment for batch {artifact.ChainId}/{artifact.BatchNumber} changed during finalization");
                                await ConfirmFinalityAsync(artifact, recorded!, cancellationToken).ConfigureAwait(false);
                            }
                            manifest = await ReadManifestAsync(
                                artifact.ContentHash, cancellationToken).ConfigureAwait(false);
                        }
                        else if (view.Status != BatchStatus.Unknown)
                        {
                            throw new InvalidDataException(
                                $"settlement client returned unknown batch status {view.Status}");
                        }

                        if (!manifest.SettlementFinalized)
                        {
                            await ClearRecoveryAsync(artifact, cancellationToken).ConfigureAwait(false);
                            processed++;
                            break;
                        }
                    }

                    if (recorded is null)
                        throw new InvalidDataException("Finalized settlement requires the recorded L1 commitment");
                    if (needsForcedFinalization)
                    {
                        var finalizer = _forcedInclusionFinalizer
                            ?? throw new InvalidOperationException(
                                "finalized forced-inclusion batch requires an L1 finalization client");
                        await finalizer.ConsumeAndConfirmAsync(
                            BuildCommitment(artifact, default),
                            artifact.ExecutionPayload.ForcedInclusions,
                            cancellationToken).ConfigureAwait(false);
                        if (Batcher?.ForcedInclusionSource is { } source)
                            await source.AcknowledgeFinalizedAsync(
                                artifact.ExecutionPayload.ForcedInclusions, cancellationToken).ConfigureAwait(false);
                        await _store.MarkForcedInclusionFinalizedAsync(
                            artifact.ContentHash, cancellationToken).ConfigureAwait(false);
                    }

                    EnsurePublicationCurrent(historyRevision);
                    await PublishFinalizedOutputsAsync(artifact, manifest, recorded.Proof, cancellationToken).ConfigureAwait(false);
                    EnsurePublicationCurrent(historyRevision);
                    await AcknowledgeProofArtifactsAsync(artifact, cancellationToken).ConfigureAwait(false);
                    EnsurePublicationCurrent(historyRevision);
                    await ClearRecoveryAsync(artifact, cancellationToken).ConfigureAwait(false);
                    if (artifact.BatchNumber == watermark + 1 && CanAdvanceReconciledWatermark(artifact))
                    {
                        if (_store is KeyValueProofWitnessStore { SupportsRevisionCheckedCommits: true } kv)
                            await kv.SetFullyReconciledWatermarkAtRevisionAsync(
                                _profile.ChainId, artifact.BatchNumber, historyRevision, cancellationToken).ConfigureAwait(false);
                        else
                            await _store.SetFullyReconciledWatermarkAsync(
                                _profile.ChainId, artifact.BatchNumber, cancellationToken).ConfigureAwait(false);
                        watermark = artifact.BatchNumber;
                        _reconciledIdentity = recorded;
                    }
                    if ((needsSettlement || needsForcedFinalization) && ++processed >= maximumBatches) break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException
                    and not StackOverflowException)
                {
                    if (historyRevision == _store.CanonicalHistoryRevision &&
                        await _store.GetSettlementRollbackAsync(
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

    private void EnsurePublicationCurrent(long? revision)
    {
        if (revision != _store.CanonicalHistoryRevision)
            throw new InvalidOperationException("Canonical history changed during settlement output publication");
    }

    private L2BatchCommitment? _reconciledIdentity;

    private async ValueTask<L2BatchCommitment?> ReadFinalizedOrRecoverRollbackAsync(
        ulong number, CancellationToken cancellationToken, ProofWitnessArtifactV1? artifact = null)
    {
        var view = await ReadSettlementBatchAsync(_profile.ChainId, number, cancellationToken)
            .ConfigureAwait(false);
        var status = view.Status;
        if (status == BatchStatus.Reverted)
        {
            await RefreshAfterReversionAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        if (status != BatchStatus.Finalized)
            throw new InvalidDataException($"L1 no longer confirms finalized batch {number} (status {status})");

        // A revert and replacement may both happen between polls at the same height.
        if (artifact is null && _reconciledIdentity is { } prior && prior.BatchNumber == number)
        {
            if (prior != view.Commitment)
                throw new InvalidDataException(
                    $"L1 commitment for batch {_profile.ChainId}/{number} differs from the reconciled commitment");
            return prior;
        }

        var committed = artifact ?? await _store.GetAsync(_profile.ChainId, number, cancellationToken)
            .ConfigureAwait(false) ?? throw new InvalidDataException($"Missing reconciled batch {number}");
        var recorded = ValidateRecordedBatchCommitment(committed, view)!;
        await ConfirmFinalityAsync(committed, recorded, cancellationToken).ConfigureAwait(false);
        if (artifact is null) _reconciledIdentity = recorded;
        return recorded;
    }

    private async ValueTask RefreshAfterReversionAsync(CancellationToken cancellationToken)
    {
        // RollupHub only reverts a suffix. Verify the retained prefix and L1 root
        // before changing local state, even when several heights disappeared.
        await RefreshSettlementLifecycleForCheckpointAsync(cancellationToken).ConfigureAwait(false);
        await EmitRecoveryMetricsAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<SettlementBatchSnapshot> FinalizePendingAsync(
        ProofWitnessArtifactV1 artifact, SettlementBatchSnapshot view, CancellationToken cancellationToken)
    {
        if (artifact.ProofType is not (ProofType.Zk or ProofType.Multisig)
            || _client.PendingBatchFinalizer is not { } finalizer)
            return view;

        // The recorded proof can differ from our manifest. RollupHub requires its exact bytes.
        try
        {
            var inputs = artifact.PublicInputs;
            var detachedInputs = BatchSerializer.DecodePublicInputs(inputs.ForcedQueueBinding is null
                ? BatchSerializer.EncodePublicInputsV1(inputs)
                : BatchSerializer.EncodePublicInputs(inputs));
            await finalizer.FinalizePendingBatchAsync(
                view.Commitment!.Snapshot(), detachedInputs, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException or StackOverflowException))
        {
            // Another finalizer or a governance rollback may have won the race.
            var current = await ReadSettlementBatchAsync(artifact.ChainId, artifact.BatchNumber, cancellationToken)
                .ConfigureAwait(false);
            if (current.Status is BatchStatus.Finalized or BatchStatus.Reverted)
                return current;
            throw;
        }

        var refreshed = await ReadSettlementBatchAsync(artifact.ChainId, artifact.BatchNumber, cancellationToken)
            .ConfigureAwait(false);
        if (refreshed.Status is not (BatchStatus.Finalized or BatchStatus.Reverted))
            throw new InvalidDataException(
                $"Expected confirmed finality for batch {artifact.ChainId}/{artifact.BatchNumber}, found {refreshed.Status}");
        return refreshed;
    }

    private async ValueTask<SettlementBatchSnapshot> FinalizeExpiredWindowAsync(
        ProofWitnessArtifactV1 artifact,
        SettlementBatchSnapshot view,
        CancellationToken cancellationToken)
    {
        if (view.Status != BatchStatus.Challengeable || _settlementWindowFinalizer is null)
            return view;
        if (!await _settlementWindowFinalizer.IsWindowExpiredAsync(
                artifact.ChainId, artifact.BatchNumber, cancellationToken).ConfigureAwait(false))
            return view;
        await _settlementWindowFinalizer.FinalizeIfPastWindowAsync(
            artifact.ChainId, artifact.BatchNumber, cancellationToken).ConfigureAwait(false);
        var refreshed = await ReadSettlementBatchAsync(
            artifact.ChainId, artifact.BatchNumber, cancellationToken).ConfigureAwait(false);
        if (refreshed.Status is BatchStatus.Unknown or BatchStatus.Pending)
            throw new InvalidDataException($"Challengeable batch {artifact.BatchNumber} regressed to {refreshed.Status}");
        if (refreshed.Status == BatchStatus.Challengeable)
            ValidateRecordedBatchCommitment(artifact, refreshed);
        return refreshed;
    }

    private static bool IsSettlementPending(ProofWitnessArtifactV1 artifact, ProofResultManifest? manifest)
        => manifest?.SettlementFinalized != true
            || (artifact.ExecutionPayload.ForcedInclusions.Count != 0 && !manifest.ForcedInclusionFinalized);

    /// <summary>Count artifacts awaiting settlement or forced-inclusion finality.</summary>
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
            if (IsSettlementPending(artifact, manifest))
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
            var pending = IsSettlementPending(artifact, manifest);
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
            if (await _store.GetSettlementRollbackAsync(_profile.ChainId, cancellationToken)
                    .ConfigureAwait(false) is not null)
                throw new InvalidOperationException("durable messages unavailable during execution state rollback");
            var messages = new List<CrossChainMessage>();
            await ReadDurableCheckpointAsync(cancellationToken, restoreState: false, messages).ConfigureAwait(false);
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
        var metrics = _metrics;
        // The status query reads every manifest above the reconciled watermark.
        if (metrics is NoOpMetrics) return;
        var status = await ReadRecoveryStatusAsync(cancellationToken).ConfigureAwait(false);
        metrics.SafeSetGauge(MetricNames.SettlementPending, status.PendingCount);
        metrics.SafeSetGauge(
            MetricNames.SettlementConfirmationLagBatches,
            status.ConfirmationLagBatches);
        metrics.SafeSetGauge(
            MetricNames.SettlementPoisoned,
            status.State == SettlementRecoveryState.Poisoned ? 1 : 0);
    }

    // RollupHub retains Reverted at a vacated height until the next submission.
    // A confirmed transaction or a recorded observation belongs to the current
    // generation, so its reversion must still roll back the active branch.
    private async ValueTask<(SettlementBatchSnapshot Batch, SettlementTransactionStatus? Transaction)> ResolveRevertedHeightAsync(
        ProofWitnessArtifactV1 artifact, ProofResultManifest? manifest, CancellationToken cancellationToken)
    {
        if (manifest?.SettlementObserved == true || manifest?.SettlementFinalized == true
            || !await _store.HasQuarantinedBatchAsync(artifact.ChainId, artifact.BatchNumber, cancellationToken)
                .ConfigureAwait(false))
            return (new(BatchStatus.Reverted, null), null);
        if (manifest is null || manifest.SubmissionState == ProofSubmissionState.ProofReady)
            return (new(BatchStatus.Unknown, null), null);
        if (manifest.L1TransactionHash is null || _client is not ISettlementTransactionStatusClient transactions)
            throw new InvalidOperationException("Cannot reconcile the replacement submission transaction");
        var tx = await transactions.GetTransactionStatusAsync(manifest.L1TransactionHash, cancellationToken)
            .ConfigureAwait(false);
        if (tx != SettlementTransactionStatus.Confirmed) return (new(BatchStatus.Unknown, null), tx);

        // The replacement may have landed between reading the old status and checking its transaction.
        var current = await ReadSettlementBatchAsync(artifact.ChainId, artifact.BatchNumber, cancellationToken)
            .ConfigureAwait(false);
        return (current, tx);
    }

    private async ValueTask<ProofResultManifest> ReconcileUnknownSubmissionAsync(
        ProofWitnessArtifactV1 artifact,
        ProofResultManifest manifest,
        CancellationToken cancellationToken,
        SettlementTransactionStatus? knownTransactionStatus = null)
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

        var transactionStatus = knownTransactionStatus ?? await transactionClient.GetTransactionStatusAsync(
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
