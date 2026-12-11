using Neo.L2;
using Neo.L2.Batch;
using Neo.L2.Executor.ProofWitness;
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
            await RefreshSettlementLifecycleForCheckpointAsync(cancellationToken)
                .ConfigureAwait(false);
            var latest = await GetLatestCheckpointUnderGateAsync(cancellationToken)
                .ConfigureAwait(false);
            UpdateCachedDurableCheckpoint(latest);
            return latest;
        }
        finally
        {
            ReleaseReconcileGate();
        }
    }

    /// <summary>
    /// Read the latest contiguous durable checkpoint from local proof artifacts only.
    /// Does not refresh L1 settlement lifecycle — safe for offline operator status.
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
                var checkpoint = await GetLatestCheckpointUnderGateAsync(cancellationToken)
                    .ConfigureAwait(false);
                UpdateCachedDurableCheckpoint(checkpoint);
                return checkpoint;
            }
            if (TryGetCachedDurableCheckpoint(out var cached))
                return cached;
            return await ReadDurableCheckpointReadOnlyAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (acquired) ReleaseReconcileGate();
        }
    }

    private async ValueTask<SealedBatchCheckpoint?> ReadDurableCheckpointReadOnlyAsync(
        CancellationToken cancellationToken)
    {
        var initialStateRoot = await GetInitialStateRootAsync(cancellationToken)
            .ConfigureAwait(false);
        SealedBatchCheckpoint? latest = null;
        var expectedBatchNumber = 1UL;
        await foreach (var artifact in _store.EnumerateCommittedAsync(
            _profile.ChainId, cancellationToken))
        {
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
                var expectedFirstBlock = checked(latest.LastBlock + 1);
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
            latest = new SealedBatchCheckpoint(
                artifact.BatchNumber,
                artifact.LastBlock,
                new UInt256(artifact.ExecutionResult.PostStateRoot.GetSpan()));
            expectedBatchNumber++;
        }
        return latest;
    }

    private async ValueTask<SealedBatchCheckpoint?> GetLatestCheckpointUnderGateAsync(
        CancellationToken cancellationToken)
    {
        var initialStateRoot = await GetInitialStateRootAsync(cancellationToken)
            .ConfigureAwait(false);
        SealedBatchCheckpoint? latest = null;
        ProofWitnessArtifactV1? latestArtifact = null;
        var expectedBatchNumber = 1UL;
        await foreach (var artifact in _store.EnumerateCommittedAsync(
            _profile.ChainId, cancellationToken))
        {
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
                var expectedFirstBlock = checked(latest.LastBlock + 1);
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
            latest = new SealedBatchCheckpoint(
                artifact.BatchNumber,
                artifact.LastBlock,
                new UInt256(artifact.ExecutionResult.PostStateRoot.GetSpan()));
            latestArtifact = artifact;
            expectedBatchNumber++;
        }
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
        return latest;
    }

    private async ValueTask RefreshSettlementLifecycleForCheckpointAsync(
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var encounteredUnfinalizedBatch = false;
            var expectedCanonicalRoot = _profile.GenesisStateRoot;
            ProofWitnessArtifactV1? revertedArtifact = null;

            await foreach (var artifact in _store.EnumerateCommittedAsync(
                _profile.ChainId, cancellationToken))
            {
                var manifest = await _store.GetProofAsync(
                    artifact.ContentHash, cancellationToken).ConfigureAwait(false);
                var status = await _client.GetBatchStatusAsync(
                    artifact.ChainId, artifact.BatchNumber, cancellationToken).ConfigureAwait(false);
                if (status == BatchStatus.Reverted)
                {
                    revertedArtifact = artifact;
                    break;
                }
                if (status != BatchStatus.Unknown)
                {
                    await ValidateRecordedBatchCommitmentAsync(
                        artifact, status, cancellationToken).ConfigureAwait(false);
                }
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
                        await _store.MarkSettlementFinalizedAsync(
                            artifact.ContentHash, cancellationToken).ConfigureAwait(false);
                        await PublishFinalizedOutputsAsync(
                            artifact, cancellationToken).ConfigureAwait(false);
                        expectedCanonicalRoot = artifact.ExecutionResult.PostStateRoot;
                        break;
                    case BatchStatus.Pending:
                    case BatchStatus.Challengeable:
                        if (manifest.SettlementFinalized)
                            throw new InvalidDataException(
                                "L1 settlement status regressed after local finalization");
                        await _store.MarkSubmissionObservedAsync(
                            artifact.ContentHash, cancellationToken).ConfigureAwait(false);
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

            if (revertedArtifact is not null)
            {
                await RollBackRevertedTailAsync(revertedArtifact, cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }

            var l1CanonicalRoot = await _client.GetCanonicalStateRootAsync(
                _profile.ChainId, cancellationToken).ConfigureAwait(false);
            ArgumentNullException.ThrowIfNull(l1CanonicalRoot);
            if (!l1CanonicalRoot.Equals(expectedCanonicalRoot))
                throw new InvalidDataException(
                    "L1 canonical state root differs from the latest finalized local artifact");
            return;
        }
    }

    private ValueTask EnsureExecutionStateCommittedAsync(
        ProofWitnessArtifactV1 artifact,
        CancellationToken cancellationToken)
        => _executor is ICommittedProofWitnessStateSink stateSink
            ? stateSink.EnsureStateCommittedAsync(_store, artifact, cancellationToken)
            : ValueTask.CompletedTask;

    private async ValueTask RollBackRevertedTailAsync(
        ProofWitnessArtifactV1 revertedArtifact,
        CancellationToken cancellationToken)
    {
        ProofWitnessArtifactV1? latestArtifact = null;
        await foreach (var artifact in _store.EnumerateCommittedFromAsync(
            revertedArtifact.ChainId, revertedArtifact.BatchNumber, cancellationToken))
        {
            latestArtifact = artifact;
        }
        if (latestArtifact is null)
            throw new InvalidOperationException(
                "reverted settlement tail has no canonical witness artifact");
        await EnsureExecutionStateCommittedAsync(latestArtifact, cancellationToken)
            .ConfigureAwait(false);
        await _store.QuarantineRevertedTailAsync(
            revertedArtifact.ChainId,
            revertedArtifact.BatchNumber,
            revertedArtifact.ContentHash,
            cancellationToken).ConfigureAwait(false);
        InvalidateCachedDurableCheckpoint();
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
        await stateSink.EnsureStateRolledBackAsync(
            _store, checkpoint, cancellationToken).ConfigureAwait(false);
        await _store.CompleteSettlementRollbackAsync(checkpoint, cancellationToken)
            .ConfigureAwait(false);
    }

    private async ValueTask ValidateBatchContinuityAsync(
        SealedBatch batch,
        CancellationToken cancellationToken,
        bool validateL1GenesisAnchor = true)
    {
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
            if (validateL1GenesisAnchor)
            {
                var l1CanonicalRoot = await _client.GetCanonicalStateRootAsync(
                    batch.ChainId, cancellationToken).ConfigureAwait(false);
                ArgumentNullException.ThrowIfNull(l1CanonicalRoot);
                if (!l1CanonicalRoot.Equals(initialStateRoot))
                    throw new InvalidDataException(
                        "L1 canonical state root differs from the settlement profile genesis root");
            }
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
