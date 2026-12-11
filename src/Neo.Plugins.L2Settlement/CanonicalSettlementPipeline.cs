using Neo.Cryptography;
using Neo.L2;
using Neo.L2.Batch;
using Neo.L2.Executor.ProofWitness;
using Neo.L2.Messaging;
using Neo.L2.Persistence;
using Neo.L2.Proving.RiscVZk;
using Neo.L2.State;
using Neo.L2.Telemetry;

namespace Neo.Plugins.L2;

/// <summary>Operator-facing durable settlement queue and poison status.</summary>
/// <remarks>See doc.md §7.5, §15.1, and §17.</remarks>
public sealed record SettlementRecoveryStatus
{
    /// <summary>Number of canonical artifacts not fully reconciled on L1.</summary>
    public required int PendingCount { get; init; }

    /// <summary>Number of canonical batches not yet finalized through L1 settlement state.</summary>
    public required int ConfirmationLagBatches { get; init; }

    /// <summary>Retry or poison state of the earliest failed artifact.</summary>
    public SettlementRecoveryState? State { get; init; }

    /// <summary>Batch number of the earliest failed artifact.</summary>
    public ulong? BlockedBatchNumber { get; init; }

    /// <summary>Content hash of the earliest failed artifact.</summary>
    public UInt256? ArtifactContentHash { get; init; }

    /// <summary>Consecutive failed reconciliation attempts.</summary>
    public required int RetryCount { get; init; }

    /// <summary>Most recent durable failure.</summary>
    public string? LastError { get; init; }

    /// <summary>UTC Unix milliseconds of the first consecutive failure.</summary>
    public long? FirstFailureAtUnixMilliseconds { get; init; }

    /// <summary>UTC Unix milliseconds of the most recent failure.</summary>
    public long? LastFailureAtUnixMilliseconds { get; init; }
}

/// <summary>Raised when durable settlement is quarantined pending operator remediation.</summary>
/// <remarks>See doc.md §7.5, §15.1, and §17.</remarks>
public sealed class SettlementPoisonedException : InvalidOperationException
{
    /// <summary>Create an exception bound to the exact durable poison checkpoint.</summary>
    public SettlementPoisonedException(SettlementRecoveryCheckpoint recovery)
        : base(BuildMessage(recovery))
    {
        Recovery = recovery;
    }

    /// <summary>Exact durable recovery checkpoint that blocked reconciliation.</summary>
    public SettlementRecoveryCheckpoint Recovery { get; }

    private static string BuildMessage(SettlementRecoveryCheckpoint recovery)
    {
        ArgumentNullException.ThrowIfNull(recovery);
        return $"settlement batch {recovery.BatchNumber} is poisoned after " +
            $"{recovery.RetryCount} failures; inspect settlement status and call " +
            "RecoverPoisonedBatchAsync after remediation";
    }
}

/// <summary>Explicit proof and DA profile for the canonical settlement pipeline.</summary>
/// <remarks>See doc.md §7.4, §7.5, §8, and §15.1.</remarks>
public sealed record ProofWitnessPipelineProfile
{
    /// <summary>L2 chain handled by this pipeline instance.</summary>
    public required uint ChainId { get; init; }

    /// <summary>Settlement proof type.</summary>
    public required ProofType ProofType { get; init; }

    /// <summary>ZK backend, or <see cref="WitnessProofSystem.None"/> for legacy profiles.</summary>
    public required WitnessProofSystem ProofSystem { get; init; }

    /// <summary>Verification-key identifier, or zero for legacy profiles.</summary>
    public required UInt256 VerificationKeyId { get; init; }

    /// <summary>Immutable authenticated state root that batch 1 must build on.</summary>
    public required UInt256 GenesisStateRoot { get; init; }

    /// <summary>Require a public production DA writer rather than local/simulated durability.</summary>
    public required bool RequireProductionDA { get; init; }

    /// <summary>Require non-zero finalized height, timestamps, committee hash, and network.</summary>
    public required bool RequireCanonicalBlockContext { get; init; }

    /// <summary>Create a production ZK profile.</summary>
    public static ProofWitnessPipelineProfile Zk(
        uint chainId,
        WitnessProofSystem proofSystem,
        UInt256 verificationKeyId,
        UInt256 genesisStateRoot) => new()
        {
            ChainId = chainId,
            ProofType = ProofType.Zk,
            ProofSystem = proofSystem,
            VerificationKeyId = verificationKeyId,
            GenesisStateRoot = genesisStateRoot,
            RequireProductionDA = true,
            RequireCanonicalBlockContext = true,
        };

    /// <summary>Create an explicitly isolated multisig or optimistic compatibility profile.</summary>
    public static ProofWitnessPipelineProfile Legacy(
        uint chainId,
        ProofType proofType,
        UInt256 genesisStateRoot,
        bool requireProductionDA = false) => new()
        {
            ChainId = chainId,
            ProofType = proofType,
            ProofSystem = WitnessProofSystem.None,
            VerificationKeyId = UInt256.Zero,
            GenesisStateRoot = genesisStateRoot,
            RequireProductionDA = requireProductionDA,
            RequireCanonicalBlockContext = false,
        };

    /// <summary>
    /// Build a Multisig/Optimistic (non-ZK) profile from a chain working directory after
    /// <c>bootstrap-genesis</c> and <c>init-l2 --from-deploy-report</c>.
    /// </summary>
    /// <remarks>
    /// Reads <c>chainId</c>/<c>ProofType</c> from settlement plugin config and the genesis root
    /// from <c>genesis-manifest.json</c>. ZK chains must use
    /// <see cref="Sp1SettlementExecutionStack.Create"/> instead.
    /// </remarks>
    public static ProofWitnessPipelineProfile LegacyFromChainDirectory(
        string chainDirectory,
        bool requireProductionDA = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chainDirectory);
        var settings = L2SettlementSettings.FromChainDirectory(chainDirectory);
        if (settings.ChainId == 0)
            throw new InvalidDataException(
                "settlement plugin config ChainId is unset — run init-l2 --from-deploy-report first");
        var proofType = ProofTypeExtensions.Resolve(settings.ProofType);
        if (proofType == ProofType.Zk)
            throw new InvalidOperationException(
                "LegacyFromChainDirectory does not support ProofType=Zk — use "
                + "Sp1SettlementExecutionStack.CreateFromChainDirectory (or Create) with "
                + "OpenStateFromChainDirectory after bootstrap-genesis for the validity path");
        var genesis = L2GenesisManifest.ReadInitialStateRootFromChainDirectory(chainDirectory);
        return Legacy(settings.ChainId, proofType, genesis, requireProductionDA);
    }

    internal void Validate()
    {
        ChainIdValidator.ValidateL2(ChainId);
        ArgumentNullException.ThrowIfNull(VerificationKeyId);
        ArgumentNullException.ThrowIfNull(GenesisStateRoot);
        if (GenesisStateRoot.Equals(UInt256.Zero))
            throw new ArgumentException("settlement profile requires a non-zero genesis state root");
        if (ProofType == ProofType.Zk)
        {
            if (ProofSystem == WitnessProofSystem.None || !Enum.IsDefined(ProofSystem))
                throw new ArgumentException("ZK profile requires a concrete proof system");
            if (VerificationKeyId.Equals(UInt256.Zero))
                throw new ArgumentException("ZK profile requires a non-zero verification key");
            if (!RequireProductionDA || !RequireCanonicalBlockContext)
                throw new ArgumentException(
                    "ZK profile requires production DA and canonical block context");
            return;
        }

        if (ProofType is not (ProofType.Multisig or ProofType.Optimistic)
            || ProofSystem != WitnessProofSystem.None
            || !VerificationKeyId.Equals(UInt256.Zero))
            throw new ArgumentException(
                "Legacy profile must be explicit multisig/optimistic with no ZK backend or VK");
    }
}

/// <summary>
/// The single durable execution, DA, witness, proving, and settlement coordinator.
/// </summary>
/// <remarks>
/// See doc.md §7.2, §7.4, §7.5, §8, §12, and §15.1. The committed
/// <see cref="IProofWitnessStore"/> is the queue of record; no in-memory commitment queue is
/// authoritative.
/// </remarks>
public sealed partial class CanonicalSettlementPipeline : IDisposable
{
    private const int DefaultMaxAutomaticRetries = 3;
    private readonly IProofWitnessBatchExecutor _executor;
    private readonly IDAWriter _daWriter;
    private readonly IProofWitnessStore _store;
    private readonly IL2Prover _prover;
    private readonly ISettlementClient _client;
    private readonly IForcedInclusionFinalizationClient? _forcedInclusionFinalizer;
    private readonly ISettlementWindowFinalizer? _settlementWindowFinalizer;
    private readonly IReadOnlyList<IFinalizedMessageProofSink> _finalizedMessageProofSinks;
    private readonly IReadOnlyList<IFinalizedBatchSink> _finalizedBatchSinks;
    private readonly ProofWitnessPipelineProfile _profile;
    private readonly int _maxAutomaticRetries;
    private readonly SemaphoreSlim _reconcileGate = new(1, 1);
    private readonly Lock _checkpointCacheGate = new();
    private SealedBatchCheckpoint? _cachedDurableCheckpoint;
    private bool _hasCachedDurableCheckpoint;
    private IL2Metrics _metrics;
    private bool _disposed;

    /// <summary>Create a canonical pipeline from explicit production seams.</summary>
    public CanonicalSettlementPipeline(
        IProofWitnessBatchExecutor executor,
        IDAWriter daWriter,
        IProofWitnessStore store,
        IL2Prover prover,
        ISettlementClient client,
        ProofWitnessPipelineProfile profile,
        IL2Metrics? metrics = null,
        IForcedInclusionFinalizationClient? forcedInclusionFinalizer = null,
        int maxAutomaticRetries = DefaultMaxAutomaticRetries,
        ISettlementWindowFinalizer? settlementWindowFinalizer = null,
        IEnumerable<IFinalizedMessageProofSink>? finalizedMessageProofSinks = null,
        IEnumerable<IFinalizedBatchSink>? finalizedBatchSinks = null)
    {
        ArgumentNullException.ThrowIfNull(executor);
        ArgumentNullException.ThrowIfNull(daWriter);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(prover);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate();
        if (prover.Kind != profile.ProofType)
            throw new ArgumentException(
                $"prover kind {prover.Kind} does not match profile {profile.ProofType}",
                nameof(prover));
        if (daWriter.ReceiptKind == DAReceiptKind.Unspecified)
            throw new ArgumentException(
                "DA writer must declare a receipt evidence kind", nameof(daWriter));
        if (profile.RequireProductionDA && daWriter is not IProductionDAWriter)
            throw new ArgumentException(
                "profile requires an IProductionDAWriter", nameof(daWriter));
        if (maxAutomaticRetries is < 1 or > 100)
            throw new ArgumentOutOfRangeException(
                nameof(maxAutomaticRetries), "maxAutomaticRetries must be in [1, 100]");

        _executor = executor;
        _daWriter = daWriter;
        _store = store;
        _prover = prover;
        _client = client;
        _forcedInclusionFinalizer = forcedInclusionFinalizer;
        _settlementWindowFinalizer = settlementWindowFinalizer;
        _finalizedMessageProofSinks = finalizedMessageProofSinks?.ToArray() ?? [];
        if (_finalizedMessageProofSinks.Any(static sink => sink is null))
            throw new ArgumentException("finalized message proof sinks must not contain null", nameof(finalizedMessageProofSinks));

        var explicitBatchSinks = finalizedBatchSinks?.ToArray() ?? [];
        if (explicitBatchSinks.Any(static sink => sink is null))
            throw new ArgumentException("finalized batch sinks must not contain null", nameof(finalizedBatchSinks));
        var combinedBatchSinks = new List<IFinalizedBatchSink>(explicitBatchSinks);
        foreach (var messageSink in _finalizedMessageProofSinks)
        {
            if (messageSink is IFinalizedBatchSink batchSink
                && !combinedBatchSinks.Contains(batchSink, ReferenceEqualityComparer.Instance))
            {
                combinedBatchSinks.Add(batchSink);
            }
        }
        _finalizedBatchSinks = combinedBatchSinks;

        _profile = profile;
        _maxAutomaticRetries = maxAutomaticRetries;
        _metrics = metrics ?? NoOpMetrics.Instance;
        ValidateProverProfile();
    }

    /// <summary>Replace the telemetry sink without changing durable pipeline state.</summary>
    public void WithMetrics(IL2Metrics metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        _metrics = metrics;
    }

    /// <summary>
    /// Execute a sealed batch once, publish its payload, create the canonical artifact, and
    /// atomically persist it before returning the post-state root.
    /// </summary>
    public async ValueTask<UInt256> PersistAsync(
        SealedBatch batch,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(batch);
        await _reconcileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsurePendingRollbackCompletedAsync(cancellationToken).ConfigureAwait(false);
            return await PersistUnderGateAsync(batch, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ReleaseReconcileGate();
        }
    }

    private async ValueTask<UInt256> PersistUnderGateAsync(
        SealedBatch batch,
        CancellationToken cancellationToken)
    {
        if (batch.ChainId != _profile.ChainId)
            throw new InvalidOperationException(
                $"sealed batch chain {batch.ChainId} does not match pipeline chain {_profile.ChainId}");
        ValidateBlockContext(batch.BlockContext);
        await ValidateBatchContinuityAsync(batch, cancellationToken).ConfigureAwait(false);

        var existing = await _store.GetAsync(
            batch.ChainId, batch.BatchNumber, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            ValidateCommittedArtifact(existing);
            await ValidateDaReceiptAsync(
                existing.DAReceipt,
                ExecutionPayloadSerializer.ComputeCommitment(existing.ExecutionPayload),
                cancellationToken).ConfigureAwait(false);
            if (!existing.ExecutionPayload.Equals(batch.ToExecutionPayload()))
                throw new InvalidOperationException(
                    "persisted artifact payload conflicts with the sealed batch");
            await EnsureExecutionStateCommittedAsync(existing, cancellationToken)
                .ConfigureAwait(false);
            return existing.ExecutionResult.PostStateRoot;
        }

        var execution = await _executor
            .ApplyBatchWithWitnessAsync(batch, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "IProofWitnessBatchExecutor returned null");
        ValidateExecution(batch, execution);

        var payload = batch.ToExecutionPayload();
        var payloadBytes = ExecutionPayloadSerializer.Encode(payload);
        var expectedDaCommitment = ExecutionPayloadSerializer.ComputeCommitment(payloadBytes);
        var receipt = await _daWriter.PublishAsync(new DAPublishRequest
        {
            ChainId = batch.ChainId,
            BatchNumber = batch.BatchNumber,
            Payload = payloadBytes,
        }, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("IDAWriter.PublishAsync returned null");
        await ValidateDaReceiptAsync(
            receipt, expectedDaCommitment, cancellationToken).ConfigureAwait(false);

        var artifact = CreateCanonicalArtifact(batch, execution, receipt);
        ValidateCommittedArtifact(artifact);
        var artifactBytes = ProofWitnessArtifactSerializer.Encode(artifact);
        if (artifactBytes.Length == 0)
            throw new InvalidOperationException("canonical artifact bytes are empty");

        await _store.CommitAsync(artifact, cancellationToken).ConfigureAwait(false);
        var persisted = await _store.GetAsync(
            artifact.ChainId, artifact.BatchNumber, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "proof witness store did not return the committed artifact");
        ValidateCommittedArtifact(persisted);
        if (!persisted.ContentHash.Equals(artifact.ContentHash)
            || !ProofWitnessArtifactSerializer.Encode(persisted).AsSpan().SequenceEqual(artifactBytes))
            throw new InvalidOperationException(
                "persisted artifact differs from the canonical committed bytes");
        await EnsureExecutionStateCommittedAsync(persisted, cancellationToken)
            .ConfigureAwait(false);
        UpdateCachedDurableCheckpoint(new SealedBatchCheckpoint(
            persisted.BatchNumber,
            persisted.LastBlock,
            new UInt256(persisted.ExecutionResult.PostStateRoot.GetSpan())));
        await EmitRecoveryMetricsAsync(cancellationToken).ConfigureAwait(false);
        return persisted.ExecutionResult.PostStateRoot;
    }

    private void UpdateCachedDurableCheckpoint(SealedBatchCheckpoint? checkpoint)
    {
        lock (_checkpointCacheGate)
        {
            _cachedDurableCheckpoint = checkpoint;
            _hasCachedDurableCheckpoint = true;
        }
    }

    private void InvalidateCachedDurableCheckpoint()
    {
        lock (_checkpointCacheGate)
        {
            _cachedDurableCheckpoint = null;
            _hasCachedDurableCheckpoint = false;
        }
    }

    private bool TryGetCachedDurableCheckpoint(out SealedBatchCheckpoint? checkpoint)
    {
        lock (_checkpointCacheGate)
        {
            checkpoint = _cachedDurableCheckpoint;
            return _hasCachedDurableCheckpoint;
        }
    }

    private void ReleaseReconcileGate()
    {
        try
        {
            _reconcileGate.Release();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(CanonicalSettlementPipeline));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _reconcileGate.Dispose();
    }
}
