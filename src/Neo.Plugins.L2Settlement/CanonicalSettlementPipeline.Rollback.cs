using Neo.L2;
using Neo.L2.Batch;
using Neo.L2.Executor.ProofWitness;
using Neo.L2.Messaging;
using Neo.L2.Persistence;

namespace Neo.Plugins.L2;

public sealed partial class CanonicalSettlementPipeline
{
    /// <summary>Return the authenticated state root preceding batch 1.</summary>
    public async ValueTask<UInt256> GetInitialStateRootAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        if (_executor is IInitialStateRootProvider provider)
        {
            var executorRoot = await provider.GetInitialStateRootAsync(cancellationToken)
                .ConfigureAwait(false);
            ArgumentNullException.ThrowIfNull(executorRoot);
            if (!executorRoot.Equals(_profile.GenesisStateRoot))
                throw new InvalidDataException(
                    "executor initial state root differs from the settlement profile genesis root");
        }
        else if (_profile.ProofType == ProofType.Zk)
        {
            throw new InvalidOperationException(
                "ZK execution requires an IInitialStateRootProvider");
        }
        return new UInt256(_profile.GenesisStateRoot.GetSpan());
    }

    /// <summary>
    /// Recover the latest continuously committed batch checkpoint from canonical artifacts,
    /// after refreshing L1 settlement lifecycle (funded RPC).
    /// </summary>
    public async ValueTask<SealedBatchCheckpoint?> GetLatestCheckpointAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _reconcileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsurePendingRollbackCompletedAsync(cancellationToken).ConfigureAwait(false);
            return await RefreshSettlementLifecycleForCheckpointAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            ReleaseReconcileGate();
        }
    }

    /// <summary>
    /// Restore pending local rollback and execution state when the gate is available.
    /// Concurrent probes read the durable checkpoint without waiting for reconciliation.
    /// Neither path refreshes the L1 settlement lifecycle.
    /// </summary>
    public async ValueTask<SealedBatchCheckpoint?> GetLatestDurableCheckpointAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        var acquired = false;
        try
        {
            acquired = await _reconcileGate.WaitAsync(0, cancellationToken).ConfigureAwait(false);
            if (acquired)
            {
                await EnsurePendingRollbackCompletedAsync(cancellationToken).ConfigureAwait(false);
                return (await ReadDurableCheckpointAsync(cancellationToken, restoreState: true)
                    .ConfigureAwait(false)).Checkpoint;
            }
            return await GetCheckpointForStatusAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (acquired) ReleaseReconcileGate();
        }
    }

    // UInt256.Deserialize can mutate the root on a checkpoint returned to a caller.
    private static SealedBatchCheckpoint? CopyCheckpoint(SealedBatchCheckpoint? checkpoint)
        => checkpoint is null ? null : checkpoint with { PostStateRoot = new UInt256(checkpoint.PostStateRoot.GetSpan()) };

    // Probes never run execution-state repair or wait for an in-flight proof.
    // A tip written by PersistAsync only proves its immediate predecessor. Only
    // a full traversal at a stable store revision can populate this cache.
    internal async ValueTask<SealedBatchCheckpoint?> GetCheckpointForStatusAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var cached = Volatile.Read(ref _verifiedCheckpoint);
        var current = await IsCheckpointCurrentAsync(cached?.Revision, cancellationToken).ConfigureAwait(false);
        if (cached is not null && current)
            return CopyCheckpoint(cached.Checkpoint);
        return (await ReadDurableCheckpointAsync(cancellationToken, restoreState: false).ConfigureAwait(false)).Checkpoint;
    }

    internal async ValueTask<(SealedBatchCheckpoint? Checkpoint, IReadOnlyList<CrossChainMessage> Messages)>
        RestoreBatcherAsync(bool includeL1Messages, CancellationToken cancellationToken,
            ValidatedL1Calls.Recovery? recovery = null)
    {
        ThrowIfDisposed();
        await _reconcileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsurePendingRollbackCompletedAsync(cancellationToken).ConfigureAwait(false);
            List<CrossChainMessage>? messages = includeL1Messages ? [] : null;
            var (checkpoint, _) = await ReadDurableCheckpointAsync(cancellationToken, restoreState: true, messages, recovery)
                .ConfigureAwait(false);
            return (checkpoint, messages ?? []);
        }
        finally
        {
            ReleaseReconcileGate();
        }
    }

    private const int MaxCheckpointAttempts = 8;

    // The pending rollback marker is independent of the history revision.
    // Check it even for unversioned stores, including after the last yield.
    private async ValueTask<bool> IsCheckpointCurrentAsync(long? revision, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (await _store.GetSettlementRollbackAsync(_profile.ChainId, cancellationToken)
                .ConfigureAwait(false) is not null)
            throw new InvalidOperationException("durable checkpoint unavailable during execution state rollback");
        cancellationToken.ThrowIfCancellationRequested();
        return revision == _store.CanonicalHistoryRevision;
    }

    private async ValueTask EnsureCheckpointCurrentAsync(long? revision, CancellationToken cancellationToken)
    {
        if (!await IsCheckpointCurrentAsync(revision, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("canonical history changed while applying checkpoint recovery");
    }

    private InboxHistory RememberCheckpoint(
        long? revision, SealedBatchCheckpoint? latest, InboxIndex index, bool cacheInbox)
    {
        var history = new InboxHistory(revision, latest?.BatchNumber ?? 0, index);
        if (revision.HasValue)
        {
            Volatile.Write(ref _verifiedCheckpoint, new VerifiedCheckpoint(revision.Value, CopyCheckpoint(latest)));
            // Only recovery under the reconciliation gate may supply the mutable admission index.
            if (cacheInbox) _inboxHistory = history;
        }
        return history;
    }

    private async ValueTask<(SealedBatchCheckpoint? Checkpoint, InboxHistory History)> ReadDurableCheckpointAsync(
        CancellationToken cancellationToken, bool restoreState, List<CrossChainMessage>? messages = null,
        ValidatedL1Calls.Recovery? recovery = null)
    {
        var initialStateRoot = await GetInitialStateRootAsync(cancellationToken).ConfigureAwait(false);
        for (var attempt = 0; attempt < MaxCheckpointAttempts; attempt++)
        {
            var revision = _store.CanonicalHistoryRevision;
            var deposits = restoreState ? BeginDepositRestore(revision) : null;
            var index = new InboxIndex(recovery?.CapturedSlots);
            SealedBatchCheckpoint? latest = null;
            ProofWitnessArtifactV1? latestArtifact = null;
            await foreach (var artifact in _store.EnumerateCommittedAsync(_profile.ChainId, cancellationToken))
            {
                latest = AdvanceCheckpoint(latest, artifact, initialStateRoot);
                latestArtifact = artifact;
                if (deposits is not null) CollectDeposits(artifact, deposits);
                index.Record(artifact.ExecutionPayload, recovery, messages);
            }

            // First use can also change the revision by repairing the ordered index.
            if (!await IsCheckpointCurrentAsync(revision, cancellationToken).ConfigureAwait(false))
            {
                messages?.Clear();
                recovery?.RestartCapture();
                continue;
            }
            if (restoreState)
                await ApplyCheckpointStateAsync(latestArtifact, initialStateRoot, deposits, revision, cancellationToken)
                    .ConfigureAwait(false);
            return (latest, RememberCheckpoint(revision, latest, index, cacheInbox: restoreState));
        }
        throw new InvalidOperationException("canonical history changed repeatedly during checkpoint recovery");
    }

    private async ValueTask ApplyCheckpointStateAsync(
        ProofWitnessArtifactV1? latestArtifact, UInt256 initialStateRoot,
        List<(ulong Nonce, ulong BatchNumber)>? deposits, long? revision, CancellationToken cancellationToken)
    {
        // Once state repair starts, do not retry side effects in this invocation.
        await RestoreCheckpointStateAsync(latestArtifact, initialStateRoot, cancellationToken).ConfigureAwait(false);
        await EnsureCheckpointCurrentAsync(revision, cancellationToken).ConfigureAwait(false);
        await CompleteDepositRestoreAsync(deposits, revision, cancellationToken).ConfigureAwait(false);
    }

    private SealedBatchCheckpoint AdvanceCheckpoint(
        SealedBatchCheckpoint? latest, ProofWitnessArtifactV1 artifact, UInt256 initialStateRoot)
    {
        var expectedBatchNumber = latest is null ? 1UL : checked(latest.BatchNumber + 1);
        ValidateCommittedArtifact(artifact);
        if (artifact.BatchNumber != expectedBatchNumber)
            throw new InvalidDataException(
                $"durable batch checkpoint is non-contiguous: expected batch {expectedBatchNumber}, got {artifact.BatchNumber}");
        if (latest is null
            && !artifact.ExecutionPayload.PreStateRoot.Equals(initialStateRoot))
            throw new InvalidDataException(
                "durable first batch does not link the authenticated genesis state root");
        if (latest is not null)
        {
            if (latest.LastBlock == ulong.MaxValue)
                throw new InvalidDataException(
                    "durable block checkpoint cannot advance beyond the maximum block number");
            var expectedFirstBlock = latest.LastBlock + 1;
            if (artifact.FirstBlock != expectedFirstBlock)
                throw new InvalidDataException(
                    $"durable block checkpoint is non-contiguous: expected block {expectedFirstBlock}, got {artifact.FirstBlock}");
            if (!artifact.ExecutionPayload.PreStateRoot.Equals(latest.PostStateRoot))
                throw new InvalidDataException(
                    "durable state checkpoint does not link the prior post-state root to the next pre-state root");
        }
        if (artifact.BatchNumber == ulong.MaxValue)
            throw new InvalidDataException(
                "durable batch checkpoint cannot advance beyond the maximum batch number");
        return new SealedBatchCheckpoint(
            artifact.BatchNumber,
            artifact.LastBlock,
            new UInt256(artifact.ExecutionResult.PostStateRoot.GetSpan()));
    }

    private async ValueTask RestoreCheckpointStateAsync(
        ProofWitnessArtifactV1? latestArtifact, UInt256 initialStateRoot, CancellationToken cancellationToken)
    {
        if (latestArtifact is not null)
        {
            await EnsureExecutionStateCommittedAsync(latestArtifact, cancellationToken)
                .ConfigureAwait(false);
        }
        else if (_executor is ICurrentStateRootProvider currentStateRootProvider)
        {
            var currentStateRoot = await currentStateRootProvider
                .GetCurrentStateRootAsync(cancellationToken).ConfigureAwait(false);
            ArgumentNullException.ThrowIfNull(currentStateRoot);
            if (!currentStateRoot.Equals(initialStateRoot))
                throw new InvalidDataException(
                    "execution state advanced without a durable proof artifact");
        }
    }

    // Usually the manifest already contains the exact on-chain proof. Keep additional
    // bytes only for batches finalized with a different proof of the same execution.
    private readonly record struct CheckpointObservation(
        ulong BatchNumber, UInt256 ContentHash, UInt256? FinalizedHash = null, byte[]? ProofOverride = null);

    private async ValueTask<SealedBatchCheckpoint?> RefreshSettlementLifecycleForCheckpointAsync(
        CancellationToken cancellationToken)
    {
        var unstableReads = 0;
        while (unstableReads < MaxCheckpointAttempts)
        {
            var revision = _store.CanonicalHistoryRevision;
            var initialStateRoot = await GetInitialStateRootAsync(cancellationToken).ConfigureAwait(false);
            var encounteredUnfinalizedBatch = false;
            var expectedCanonicalRoot = initialStateRoot;
            SealedBatchCheckpoint? latest = null;
            ProofWitnessArtifactV1? latestArtifact = null;
            // Retain identities only. No lifecycle marker or output may escape
            // until the full chain and the L1 finalized prefix agree.
            var observations = new List<CheckpointObservation>();
            var index = new InboxIndex();
            var deposits = BeginDepositRestore(revision);
            ProofWitnessArtifactV1? revertedArtifact = null;

            await foreach (var artifact in _store.EnumerateCommittedAsync(
                _profile.ChainId, cancellationToken))
            {
                latest = AdvanceCheckpoint(latest, artifact, initialStateRoot);
                index.Record(artifact.ExecutionPayload);
                latestArtifact = artifact;
                if (revertedArtifact is not null) continue;
                if (deposits is not null) CollectDeposits(artifact, deposits);
                var manifest = await _store.GetProofAsync(
                    artifact.ContentHash, cancellationToken).ConfigureAwait(false);
                var view = await ReadSettlementBatchAsync(
                    artifact.ChainId, artifact.BatchNumber, cancellationToken).ConfigureAwait(false);
                if (view.Status == BatchStatus.Reverted)
                    (view, _) = await ResolveRevertedHeightAsync(artifact, manifest, cancellationToken)
                        .ConfigureAwait(false);
                var status = view.Status;
                if (status == BatchStatus.Reverted)
                {
                    revertedArtifact = artifact;
                    continue;
                }
                var recorded = ValidateRecordedBatchCommitment(artifact, view);
                if (manifest is null)
                {
                    if (status != BatchStatus.Unknown)
                        throw new InvalidDataException(
                            "L1 settlement contains a batch without its durable local proof manifest");
                    encounteredUnfinalizedBatch = true;
                    continue;
                }
                ValidateManifest(artifact, manifest);
                switch (status)
                {
                    case BatchStatus.Finalized:
                        if (encounteredUnfinalizedBatch)
                            throw new InvalidDataException(
                                "L1 settlement finality is not a contiguous batch prefix");
                        var hash = await ValidateFinalizedIdentityAsync(artifact, recorded!, cancellationToken)
                            .ConfigureAwait(false);
                        var proof = recorded!.Proof;
                        observations.Add(new(artifact.BatchNumber, artifact.ContentHash, hash,
                            ProofOverride: proof.Span.SequenceEqual(manifest.Proof.Span) ? null : proof.ToArray()));
                        expectedCanonicalRoot = artifact.ExecutionResult.PostStateRoot;
                        break;
                    case BatchStatus.Pending:
                    case BatchStatus.Challengeable:
                        if (manifest.SettlementFinalized)
                            throw new InvalidDataException(
                                "L1 settlement status regressed after local finalization");
                        if (!manifest.SettlementObserved)
                            observations.Add(new(artifact.BatchNumber, artifact.ContentHash));
                        encounteredUnfinalizedBatch = true;
                        break;
                    case BatchStatus.Unknown:
                        if (manifest.SettlementObserved || manifest.SettlementFinalized)
                            throw new InvalidDataException(
                                "locally observed settlement is missing from L1 during checkpoint recovery");
                        encounteredUnfinalizedBatch = true;
                        break;
                    default:
                        throw new InvalidDataException(
                            $"settlement client returned unknown batch status {status}");
                }
            }

            if (!await IsCheckpointCurrentAsync(revision, cancellationToken).ConfigureAwait(false))
            {
                unstableReads++;
                continue;
            }
            var l1CanonicalRoot = await _client.GetCanonicalStateRootAsync(
                _profile.ChainId, cancellationToken).ConfigureAwait(false);
            if (!await IsCheckpointCurrentAsync(revision, cancellationToken).ConfigureAwait(false))
            {
                unstableReads++;
                continue;
            }
            ArgumentNullException.ThrowIfNull(l1CanonicalRoot);
            if (!l1CanonicalRoot.Equals(expectedCanonicalRoot))
                throw new InvalidDataException(
                    "L1 canonical state root differs from the latest finalized local artifact");
            if (revertedArtifact is not null)
            {
                await RollBackRevertedTailAsync(revertedArtifact, latestArtifact!, revision, cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }

            await ApplyCheckpointStateAsync(latestArtifact, initialStateRoot, deposits, revision, cancellationToken)
                .ConfigureAwait(false);
            foreach (var observation in observations)
            {
                await ApplyCheckpointObservationAsync(observation, revision, cancellationToken).ConfigureAwait(false);
                await EnsureCheckpointCurrentAsync(revision, cancellationToken).ConfigureAwait(false);
            }
            RememberCheckpoint(revision, latest, index, cacheInbox: true);
            return latest;
        }
        throw new InvalidOperationException("canonical history changed repeatedly during checkpoint recovery");
    }

    private async ValueTask ApplyCheckpointObservationAsync(
        CheckpointObservation observation, long? revision, CancellationToken cancellationToken)
    {
        if (observation.FinalizedHash is null)
        {
            await _store.MarkSubmissionObservedAsync(
                observation.ContentHash, cancellationToken).ConfigureAwait(false);
            return;
        }

        var artifact = await _store.GetAsync(
            _profile.ChainId, observation.BatchNumber, cancellationToken).ConfigureAwait(false);
        if (artifact is null || !artifact.ContentHash.Equals(observation.ContentHash))
            throw new InvalidDataException("canonical artifact changed during checkpoint recovery");
        await EnsureCheckpointCurrentAsync(revision, cancellationToken).ConfigureAwait(false);
        await _store.MarkSettlementFinalizedWithCommitmentAsync(
            observation.ContentHash, observation.FinalizedHash, cancellationToken).ConfigureAwait(false);
        var manifest = await ReadManifestAsync(observation.ContentHash, cancellationToken).ConfigureAwait(false);
        await EnsureCheckpointCurrentAsync(revision, cancellationToken).ConfigureAwait(false);
        await PublishFinalizedOutputsAsync(artifact, manifest, observation.ProofOverride ?? manifest.Proof,
            cancellationToken).ConfigureAwait(false);
    }

    private ValueTask EnsureExecutionStateCommittedAsync(
        ProofWitnessArtifactV1 artifact,
        CancellationToken cancellationToken)
        => _executor is ICommittedProofWitnessStateSink stateSink
            ? stateSink.EnsureStateCommittedAsync(_store, artifact, cancellationToken)
            : ValueTask.CompletedTask;

    private async ValueTask RollBackRevertedTailAsync(
        ProofWitnessArtifactV1 revertedArtifact, ProofWitnessArtifactV1 latestArtifact,
        long? revision, CancellationToken cancellationToken)
    {
        // Use the tail already validated by the same full traversal as the reverted batch.
        await EnsureExecutionStateCommittedAsync(latestArtifact, cancellationToken).ConfigureAwait(false);
        await EnsureCheckpointCurrentAsync(revision, cancellationToken).ConfigureAwait(false);
        if (revision.HasValue && _store is KeyValueProofWitnessStore { SupportsRevisionCheckedCommits: true } kv)
        {
            await kv.QuarantineRevertedTailAtRevisionAsync(revertedArtifact.ChainId, revertedArtifact.BatchNumber,
                revertedArtifact.ContentHash, revision, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await _store.QuarantineRevertedTailAsync(revertedArtifact.ChainId, revertedArtifact.BatchNumber,
                revertedArtifact.ContentHash, cancellationToken).ConfigureAwait(false);
        }
        _reconciledIdentity = null;
        await EnsurePendingRollbackCompletedAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask EnsurePendingRollbackCompletedAsync(
        CancellationToken cancellationToken)
    {
        var checkpoint = await _store.GetSettlementRollbackAsync(
            _profile.ChainId, cancellationToken).ConfigureAwait(false);
        if (checkpoint is null) return;
        if (_executor is not IRevertibleCommittedProofWitnessStateSink stateSink)
            throw new InvalidOperationException(
                "reverted settlement requires an execution-state rollback sink");
        var plan = await PrepareRollbackAsync(checkpoint, cancellationToken).ConfigureAwait(false);
        await stateSink.EnsureStateRolledBackAsync(_store, checkpoint, cancellationToken).ConfigureAwait(false);
        await EnsureRollbackCurrentAsync(checkpoint, plan, cancellationToken).ConfigureAwait(false);
        await RevertProjectionsAsync(checkpoint, plan, cancellationToken).ConfigureAwait(false);
        if (plan.Revision.HasValue && _store is KeyValueProofWitnessStore { SupportsRevisionCheckedCommits: true } kv)
            await kv.CompleteSettlementRollbackAtRevisionAsync(checkpoint, plan.Revision, cancellationToken)
                .ConfigureAwait(false);
        else
            await _store.CompleteSettlementRollbackAsync(checkpoint, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask ValidateBatchContinuityAsync(
        SealedBatch batch,
        CancellationToken cancellationToken)
    {
        if (batch.L1Messages.Count > 1)
        {
            var slots = new HashSet<(uint Source, MessageType Type, ulong Nonce)>();
            foreach (var message in batch.L1Messages)
                if (!slots.Add((message.SourceChainId, message.MessageType, message.Nonce)))
                    throw new InvalidDataException($"Duplicate L1 {message.MessageType} nonce {message.Nonce}");
        }
        if (batch.BatchNumber == 0)
            throw new InvalidDataException(
                "batch number 0 is reserved for genesis; settlement batches start at 1");
        if (batch.BatchNumber == 1)
        {
            var initialStateRoot = await GetInitialStateRootAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!batch.PreStateRoot.Equals(initialStateRoot))
                throw new InvalidDataException(
                    "batch 1 pre-state root differs from the authenticated genesis state root");
            return;
        }

        var predecessor = await _store.GetAsync(
            batch.ChainId, batch.BatchNumber - 1, cancellationToken).ConfigureAwait(false);
        if (predecessor is null)
            throw new InvalidDataException(
                $"batch {batch.BatchNumber} cannot persist before predecessor " +
                $"batch {batch.BatchNumber - 1}");
        ValidateCommittedArtifact(predecessor);
        if (predecessor.LastBlock == ulong.MaxValue)
            throw new InvalidDataException(
                "predecessor block range cannot advance beyond the maximum block number");
        var expectedFirstBlock = predecessor.LastBlock + 1;
        if (batch.FirstBlock != expectedFirstBlock)
            throw new InvalidDataException(
                $"batch block chain is non-contiguous: expected block " +
                $"{expectedFirstBlock}, got {batch.FirstBlock}");
        if (!batch.PreStateRoot.Equals(predecessor.ExecutionResult.PostStateRoot))
            throw new InvalidDataException(
                "batch pre-state root does not match the predecessor post-state root");
    }
}
