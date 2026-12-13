using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Neo.Cryptography;
using Neo.L2.Batch;

namespace Neo.L2.Persistence;

/// <summary><see cref="IL2KeyValueStore"/>-backed proof witness store.</summary>
/// <remarks>
/// See doc.md §7.5 and §8. Artifact keys are exactly
/// <c>"PWIT" | chainId:u32 LE | batchNumber:u64 LE</c>. Each value is one complete canonical
/// artifact. Production RocksDB commits use one guarded <c>CompareExchangeBatch</c>, so the
/// artifact, rollback guard, and related lifecycle preconditions share one crash-recovery point.
/// </remarks>
public sealed class KeyValueProofWitnessStore : IProofWitnessStore
{
    private const long AppendRevisionDelta = 2; // PWIT and PWI2
    private static ReadOnlySpan<byte> ArtifactPrefix => "PWIT"u8;
    private static ReadOnlySpan<byte> OrderedArtifactPrefix => "PWI2"u8;
    private static ReadOnlySpan<byte> OrderedIndexReadyPrefix => "PWIM"u8;
    private static ReadOnlySpan<byte> ReconciledWatermarkPrefix => "PWWK"u8;
    private static ReadOnlySpan<byte> ProofPrefix => "PWRF"u8;
    private static ReadOnlySpan<byte> SettlementRecoveryPrefix => "PWRC"u8;
    private static ReadOnlySpan<byte> QuarantinedArtifactPrefix => "PWQA"u8;
    private static ReadOnlySpan<byte> QuarantinedProofPrefix => "PWQP"u8;
    private static ReadOnlySpan<byte> SettlementRollbackPrefix => "PWRB"u8;

    private readonly IL2KeyValueStore _store;
    private readonly bool _ownsStore;
    private readonly Lock _mutationGate = new();
    private bool _disposed;
    private VerifiedIndex? _verifiedIndex;
    private sealed record VerifiedIndex(uint ChainId, long Revision);
    private ReservationSnapshot? _reservations;
    private sealed record ReservationSnapshot(uint ChainId, long Revision, ImmutableSortedSet<ulong> Nonces);

    /// <summary>Create a witness store over a shared key-value backend.</summary>
    public KeyValueProofWitnessStore(IL2KeyValueStore store, bool ownsStore = false)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _ownsStore = ownsStore;
    }

    /// <inheritdoc />
    public bool IsDurable => _store is IDurableL2KeyValueStore;

    /// <inheritdoc />
    public long? CanonicalHistoryRevision
    {
        get
        {
            ThrowIfDisposed();
            return (_store as IKeyPrefixRevisionSource)?.GetPrefixRevision("PWI"u8);
        }
    }

    /// <inheritdoc />
    public ValueTask CommitAsync(
        ProofWitnessArtifactV1 artifact,
        CancellationToken cancellationToken = default)
    {
        CommitCore(artifact, null, cancellationToken);
        return ValueTask.CompletedTask;
    }

    // A new canonical artifact writes one PWIT and one PWI2 key. Verify
    // admission against the live prefix under the backend's writer lock.
    internal long CommitAtRevision(ProofWitnessArtifactV1 artifact, long revision, CancellationToken cancellationToken)
    {
        if (_store is not IRevisionCheckedStore)
            throw new InvalidOperationException("Store does not support revision-checked commits");
        CommitCore(artifact, revision, cancellationToken);
        return unchecked(revision + AppendRevisionDelta);
    }

    internal bool SupportsRevisionCheckedCommits => _store is IRevisionCheckedStore;

    private void CommitCore(ProofWitnessArtifactV1 artifact, long? revision, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(artifact);
        ThrowIfDisposed();
        var key = ArtifactKey(artifact.ChainId, artifact.BatchNumber);
        var orderedKey = OrderedArtifactKey(artifact.ChainId, artifact.BatchNumber);
        var rollbackKey = SettlementRollbackKey(artifact.ChainId);
        var verified = Volatile.Read(ref _verifiedIndex);
        var snapshot = Volatile.Read(ref _reservations);
        if (snapshot?.ChainId != artifact.ChainId) snapshot = null;
        // Freeze the list used by both canonical encoding and the derived set.
        // The caller may retain the original array after commit.
        if (snapshot is not null)
        {
            ArgumentNullException.ThrowIfNull(artifact.ExecutionPayload);
            var proofs = artifact.ExecutionPayload.ForcedInclusions;
            ArgumentNullException.ThrowIfNull(proofs);
            if ((uint)proofs.Count > ForcedQueueBinding.MaxEntriesPerBatch)
                throw new ArgumentException("Forced queue entry count exceeds the batch limit", nameof(artifact));
            artifact = artifact with
            {
                ExecutionPayload = artifact.ExecutionPayload with { ForcedInclusions = proofs.ToArray() },
            };
        }
        var encoded = ProofWitnessArtifactSerializer.Encode(artifact);
        ReservationSnapshot? next = null;
        if (snapshot is not null)
        {
            var nonces = snapshot.Nonces;
            foreach (var proof in artifact.ExecutionPayload.ForcedInclusions)
                nonces = nonces.Add(proof.Nonce);
            // A successful commit touches exactly PWIT and PWI2. Any other
            // writer advances the revision further and forces a cold read.
            next = new(artifact.ChainId, unchecked(snapshot.Revision + AppendRevisionDelta), nonces);
        }

        for (var attempt = 0; attempt < 8; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryPutMutationsIfConditionsMatch(
                    [(key, encoded), (orderedKey, Array.Empty<byte>())],
                    [(rollbackKey, null), (key, null), (orderedKey, null)], revision))
            {
                if (verified?.ChainId == artifact.ChainId)
                    Interlocked.CompareExchange(ref _verifiedIndex,
                        verified with { Revision = unchecked(verified.Revision + AppendRevisionDelta) }, verified);
                if (next is not null)
                    Interlocked.CompareExchange(ref _reservations, next, snapshot);
                return;
            }
            if (_store.Get(rollbackKey) is not null)
                throw new InvalidOperationException(
                    "cannot commit a batch while reverted execution state is being restored");
            var currentBytes = _store.Get(key);
            if (currentBytes is null)
            {
                if (_store.Contains(orderedKey) && !_store.Contains(key))
                    throw new InvalidDataException(
                        $"Missing proof witness payload for chain {artifact.ChainId}, batch {artifact.BatchNumber}");
                continue;
            }
            var current = DecodeStoredArtifact(currentBytes, artifact.ChainId, artifact.BatchNumber);
            if (current.ContentHash.Equals(artifact.ContentHash))
            {
                if (!TryEnsureOrderedEntry(orderedKey, key, currentBytes))
                    throw new InvalidOperationException(
                        "Canonical proof witness changed during idempotent commit");
                return;
            }
            throw new InvalidOperationException(
                $"Conflicting proof witness for chain {artifact.ChainId}, batch {artifact.BatchNumber}: " +
                $"stored {HashHex(current.ContentHash)}, attempted {HashHex(artifact.ContentHash)}");
        }

        throw new InvalidOperationException(
            "Proof witness key changed repeatedly during atomic commit");
    }

    /// <inheritdoc />
    public ValueTask<ProofWitnessArtifactV1?> GetAsync(
        uint chainId,
        ulong batchNumber,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        var bytes = _store.Get(ArtifactKey(chainId, batchNumber));
        if (bytes is null) return new ValueTask<ProofWitnessArtifactV1?>((ProofWitnessArtifactV1?)null);
        return new ValueTask<ProofWitnessArtifactV1?>(DecodeStoredArtifact(bytes, chainId, batchNumber));
    }

    /// <inheritdoc />
    public IAsyncEnumerable<ProofWitnessArtifactV1> EnumerateCommittedAsync(
        uint chainId,
        CancellationToken cancellationToken = default)
        => EnumerateOrderedAsync(chainId, 0, cancellationToken);

    /// <inheritdoc />
    public IAsyncEnumerable<ProofWitnessArtifactV1> EnumerateCommittedFromAsync(
        uint chainId,
        ulong startingBatchNumber,
        CancellationToken cancellationToken = default)
        => EnumerateOrderedAsync(chainId, Math.Max(1UL, startingBatchNumber), cancellationToken);

    private async IAsyncEnumerable<ProofWitnessArtifactV1> EnumerateOrderedAsync(
        uint chainId, ulong first, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        EnsureOrderedIndexPopulated(chainId, cancellationToken);
        var startKey = first == 0 ? OrderedArtifactChainPrefix(chainId) : OrderedArtifactKey(chainId, first);
        // Release the database iterator before yielding to callers. Only the
        // batch numbers need to remain live across proof or settlement work.
        var numbers = new List<ulong>();
        foreach (var (key, value) in _store.EnumerateRange(startKey, OrderedArtifactChainEndKey(chainId)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            numbers.Add(ReadOrderedBatchNumber(key, value));
        }
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var number in numbers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryLoadIndexedArtifact(chainId, number, out var artifact, out _))
                yield break;
            yield return artifact!;
            await Task.Yield();
        }
    }

    /// <inheritdoc />
    public ValueTask<ulong> GetFullyReconciledWatermarkAsync(
        uint chainId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        var bytes = _store.Get(ReconciledWatermarkKey(chainId));
        if (bytes is null) return ValueTask.FromResult(0UL);
        if (bytes.Length != sizeof(ulong))
            throw new InvalidDataException("Malformed reconciled watermark length");
        return ValueTask.FromResult(BinaryPrimitives.ReadUInt64LittleEndian(bytes));
    }

    /// <inheritdoc />
    public ValueTask SetFullyReconciledWatermarkAsync(
        uint chainId,
        ulong batchNumber,
        CancellationToken cancellationToken = default)
        => SetFullyReconciledWatermarkAtRevisionAsync(chainId, batchNumber, null, cancellationToken);

    internal ValueTask SetFullyReconciledWatermarkAtRevisionAsync(
        uint chainId, ulong batchNumber, long? revision, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        if (batchNumber == 0) return ValueTask.CompletedTask;

        var artifactKey = ArtifactKey(chainId, batchNumber);
        var key = ReconciledWatermarkKey(chainId);
        var rollbackKey = SettlementRollbackKey(chainId);
        var nextBytes = new byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(nextBytes, batchNumber);

        for (var attempt = 0; attempt < 8; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (revision.HasValue && revision != CanonicalHistoryRevision)
                throw new InvalidOperationException("Canonical history changed before advancing the reconciled watermark");
            var artifactBytes = _store.Get(artifactKey)
                ?? throw new InvalidOperationException(
                    $"Cannot advance reconciled watermark to missing chain {chainId}, batch {batchNumber}");
            var currentBytes = _store.Get(key);
            if (currentBytes is not null)
            {
                if (currentBytes.Length != sizeof(ulong))
                    throw new InvalidDataException("Malformed reconciled watermark length");
                if (BinaryPrimitives.ReadUInt64LittleEndian(currentBytes) >= batchNumber)
                    return ValueTask.CompletedTask;
            }
            if (_store.Get(rollbackKey) is not null)
                throw new InvalidOperationException(
                    "cannot advance reconciled watermark while reverted execution state is being restored");

            if (_store is IAtomicL2KeyValueStore atomicStore)
            {
                if (TryWriteAtRevision(atomicStore, "PWI"u8, revision,
                    [
                        (rollbackKey, (ReadOnlyMemory<byte>?)null),
                        (artifactKey, (ReadOnlyMemory<byte>?)artifactBytes),
                        (key, AsExpected(currentBytes)),
                    ],
                    [(key, (ReadOnlyMemory<byte>?)nextBytes)]))
                {
                    return ValueTask.CompletedTask;
                }
            }
            else
            {
                lock (_mutationGate)
                {
                    if (_store.Get(rollbackKey) is not null)
                        throw new InvalidOperationException(
                            "cannot advance reconciled watermark while reverted execution state is being restored");
                    var actualArtifact = _store.Get(artifactKey);
                    if (actualArtifact is null || !actualArtifact.AsSpan().SequenceEqual(artifactBytes))
                        continue;
                    var actual = _store.Get(key);
                    var same = (actual is null && currentBytes is null)
                        || (actual is not null && currentBytes is not null && actual.AsSpan().SequenceEqual(currentBytes));
                    if (!same) continue;
                    _store.Put(key, nextBytes);
                    return ValueTask.CompletedTask;
                }
            }
        }

        throw new InvalidOperationException("Reconciled watermark changed repeatedly during update");
    }

    /// <inheritdoc />
    public ValueTask PutProofAsync(
        ProofResultManifest manifest,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(manifest);
        ThrowIfDisposed();
        var artifactKey = ArtifactKey(manifest.ChainId, manifest.BatchNumber);
        var rollbackKey = SettlementRollbackKey(manifest.ChainId);
        var key = ProofKey(manifest.ArtifactContentHash);
        var encoded = ProofResultManifestSerializer.Encode(manifest);
        for (var attempt = 0; attempt < 8; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var committedBytes = _store.Get(artifactKey)
                ?? throw new InvalidOperationException(
                    $"Cannot persist proof for unknown chain {manifest.ChainId}, batch {manifest.BatchNumber}");
            var committedArtifact = ProofWitnessArtifactSerializer.Decode(committedBytes);
            ValidateManifestBinding(manifest, committedArtifact);
            if (TryPutIfConditionsMatch(
                    key,
                    encoded,
                    [(rollbackKey, null), (artifactKey, committedBytes)]))
            {
                return ValueTask.CompletedTask;
            }
            if (_store.Get(rollbackKey) is not null)
                throw new InvalidOperationException(
                    "cannot persist a proof while reverted execution state is being restored");
            var currentBytes = _store.Get(key);
            if (currentBytes is null) continue;
            if (currentBytes.AsSpan().SequenceEqual(encoded)) return ValueTask.CompletedTask;
            throw new InvalidOperationException(
                $"Conflicting proof result for artifact {HashHex(manifest.ArtifactContentHash)}");
        }

        throw new InvalidOperationException("Proof result key changed repeatedly during atomic commit");
    }

    /// <inheritdoc />
    public ValueTask<ProofResultManifest?> GetProofAsync(
        UInt256 artifactContentHash,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(artifactContentHash);
        ThrowIfDisposed();
        var bytes = _store.Get(ProofKey(artifactContentHash));
        if (bytes is null) return new ValueTask<ProofResultManifest?>((ProofResultManifest?)null);
        var manifest = ProofResultManifestSerializer.Decode(bytes);
        if (!manifest.ArtifactContentHash.Equals(artifactContentHash))
            throw new InvalidDataException("Proof manifest identity does not match its storage key");
        return new ValueTask<ProofResultManifest?>(manifest);
    }

    /// <inheritdoc />
    public ValueTask MarkSubmittedAsync(
        UInt256 artifactContentHash,
        UInt256 l1TransactionHash,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(artifactContentHash);
        ArgumentNullException.ThrowIfNull(l1TransactionHash);
        if (l1TransactionHash.Equals(UInt256.Zero))
            throw new ArgumentException("L1 transaction hash must be non-zero", nameof(l1TransactionHash));
        ThrowIfDisposed();
        var key = ProofKey(artifactContentHash);

        for (var attempt = 0; attempt < 32; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentBytes = _store.Get(key)
                ?? throw new InvalidOperationException(
                    $"No proof result exists for artifact {HashHex(artifactContentHash)}");
            var current = ProofResultManifestSerializer.Decode(currentBytes);
            if (!current.ArtifactContentHash.Equals(artifactContentHash))
                throw new InvalidDataException("Proof manifest identity does not match its storage key");
            if (current.SubmissionState != ProofSubmissionState.ProofReady)
            {
                if (current.L1TransactionHash?.Equals(l1TransactionHash) == true)
                    return ValueTask.CompletedTask;
                throw new InvalidOperationException(
                    $"Artifact {HashHex(artifactContentHash)} is already bound to a different L1 transaction");
            }

            var updated = current with
            {
                SubmissionState = ProofSubmissionState.Submitted,
                L1TransactionHash = l1TransactionHash,
            };
            var updatedBytes = ProofResultManifestSerializer.Encode(updated);
            if (_store.CompareExchange(key, currentBytes, updatedBytes))
                return ValueTask.CompletedTask;
        }

        throw new InvalidOperationException(
            "Proof result changed repeatedly while marking it submitted");
    }

    /// <inheritdoc />
    public ValueTask ReplaceSubmittedTransactionAsync(
        UInt256 artifactContentHash,
        UInt256 expectedTransactionHash,
        UInt256 replacementTransactionHash,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(artifactContentHash);
        ArgumentNullException.ThrowIfNull(expectedTransactionHash);
        ArgumentNullException.ThrowIfNull(replacementTransactionHash);
        if (expectedTransactionHash.Equals(UInt256.Zero))
            throw new ArgumentException(
                "Expected L1 transaction hash must be non-zero", nameof(expectedTransactionHash));
        if (replacementTransactionHash.Equals(UInt256.Zero))
            throw new ArgumentException(
                "Replacement L1 transaction hash must be non-zero", nameof(replacementTransactionHash));
        ThrowIfDisposed();
        var key = ProofKey(artifactContentHash);

        for (var attempt = 0; attempt < 32; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentBytes = _store.Get(key)
                ?? throw new InvalidOperationException(
                    $"No proof result exists for artifact {HashHex(artifactContentHash)}");
            var current = ProofResultManifestSerializer.Decode(currentBytes);
            if (!current.ArtifactContentHash.Equals(artifactContentHash))
                throw new InvalidDataException(
                    "Proof manifest identity does not match its storage key");
            if (current.SettlementObserved)
                throw new InvalidOperationException(
                    "An observed settlement transaction cannot be replaced");
            if (current.SubmissionState != ProofSubmissionState.Submitted
                || current.L1TransactionHash?.Equals(expectedTransactionHash) != true)
                throw new InvalidOperationException(
                    "Persisted submission transaction differs from the expected replacement target");
            if (expectedTransactionHash.Equals(replacementTransactionHash))
                return ValueTask.CompletedTask;

            var updatedBytes = ProofResultManifestSerializer.Encode(current with
            {
                L1TransactionHash = replacementTransactionHash,
            });
            if (_store.CompareExchange(key, currentBytes, updatedBytes))
                return ValueTask.CompletedTask;
        }

        throw new InvalidOperationException(
            "Proof result changed repeatedly while replacing its submission transaction");
    }

    /// <inheritdoc />
    public ValueTask MarkSubmissionObservedAsync(
        UInt256 artifactContentHash,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(artifactContentHash);
        ThrowIfDisposed();
        var key = ProofKey(artifactContentHash);

        for (var attempt = 0; attempt < 32; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentBytes = _store.Get(key)
                ?? throw new InvalidOperationException(
                    $"No proof result exists for artifact {HashHex(artifactContentHash)}");
            var current = ProofResultManifestSerializer.Decode(currentBytes);
            if (!current.ArtifactContentHash.Equals(artifactContentHash))
                throw new InvalidDataException(
                    "Proof manifest identity does not match its storage key");
            if (current.SettlementObserved) return ValueTask.CompletedTask;
            var updatedBytes = ProofResultManifestSerializer.Encode(
                current with { SubmissionState = ProofSubmissionState.SettlementObserved });
            if (_store.CompareExchange(key, currentBytes, updatedBytes))
                return ValueTask.CompletedTask;
        }

        throw new InvalidOperationException(
            "Proof result changed repeatedly while reconciling submission");
    }

    /// <inheritdoc />
    public ValueTask MarkSettlementFinalizedAsync(
        UInt256 artifactContentHash,
        CancellationToken cancellationToken = default)
        => MarkFinalizedCore(artifactContentHash, null, cancellationToken);

    /// <inheritdoc />
    public ValueTask<UInt256?> GetFinalizedCommitmentHashAsync(
        UInt256 artifactContentHash, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(artifactContentHash);
        ThrowIfDisposed();
        var bytes = _store.Get(FinalizedCommitmentKey(artifactContentHash));
        if (bytes is not null && bytes.Length != UInt256.Length)
            throw new InvalidDataException("Malformed finalized commitment hash");
        return ValueTask.FromResult(bytes is null ? null : new UInt256(bytes));
    }

    /// <inheritdoc />
    public ValueTask MarkSettlementFinalizedWithCommitmentAsync(
        UInt256 artifactContentHash, UInt256 commitmentHash, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commitmentHash);
        return MarkFinalizedCore(artifactContentHash, commitmentHash, cancellationToken);
    }

    private ValueTask MarkFinalizedCore(
        UInt256 artifactContentHash, UInt256? commitmentHash, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(artifactContentHash);
        ThrowIfDisposed();
        var key = ProofKey(artifactContentHash);

        for (var attempt = 0; attempt < 32; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentBytes = _store.Get(key)
                ?? throw new InvalidOperationException(
                    $"No proof result exists for artifact {HashHex(artifactContentHash)}");
            var current = ProofResultManifestSerializer.Decode(currentBytes);
            if (!current.ArtifactContentHash.Equals(artifactContentHash))
                throw new InvalidDataException(
                    "Proof manifest identity does not match its storage key");
            var updatedBytes = current.SettlementFinalized ? currentBytes
                : ProofResultManifestSerializer.Encode(current with
                {
                    SubmissionState = ProofSubmissionState.SettlementObserved,
                    SettlementFinalized = true,
                });
            if (commitmentHash is null || _store is not IAtomicL2KeyValueStore atomic)
            {
                if (current.SettlementFinalized || _store.CompareExchange(key, currentBytes, updatedBytes))
                    return ValueTask.CompletedTask;
                continue;
            }

            var identityKey = FinalizedCommitmentKey(artifactContentHash);
            var previous = _store.Get(identityKey);
            if (previous is not null)
            {
                // A concurrent finalizer may have committed both keys between our reads.
                if (!current.SettlementFinalized && !currentBytes.AsSpan().SequenceEqual(_store.Get(key)))
                    continue;
                if (!current.SettlementFinalized || !previous.AsSpan().SequenceEqual(commitmentHash.GetSpan()))
                    throw new InvalidDataException("Conflicting finalized commitment for proof witness");
                return ValueTask.CompletedTask;
            }

            // The manifest CAS also guards against quarantine removing this artifact.
            var rollbackKey = SettlementRollbackKey(current.ChainId);
            if (atomic.CompareExchangeBatch(
                [
                    (rollbackKey, (ReadOnlyMemory<byte>?)null),
                    (key, currentBytes),
                    (identityKey, (ReadOnlyMemory<byte>?)null),
                ],
                [(key, updatedBytes), (identityKey, commitmentHash.GetSpan().ToArray())]))
                return ValueTask.CompletedTask;
            if (_store.Get(rollbackKey) is not null)
                throw new InvalidOperationException("Cannot finalize settlement during rollback");
        }

        throw new InvalidOperationException(
            "Proof result changed repeatedly while finalizing settlement");
    }

    /// <inheritdoc />
    public ValueTask MarkForcedInclusionFinalizedAsync(
        UInt256 artifactContentHash,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(artifactContentHash);
        ThrowIfDisposed();
        var key = ProofKey(artifactContentHash);

        for (var attempt = 0; attempt < 32; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentBytes = _store.Get(key)
                ?? throw new InvalidOperationException(
                    $"No proof result exists for artifact {HashHex(artifactContentHash)}");
            var current = ProofResultManifestSerializer.Decode(currentBytes);
            if (!current.ArtifactContentHash.Equals(artifactContentHash))
                throw new InvalidDataException(
                    "Proof manifest identity does not match its storage key");
            if (current.ForcedInclusionFinalized) return ValueTask.CompletedTask;
            if (!current.SettlementFinalized)
                throw new InvalidOperationException(
                    "forced inclusion cannot finalize before settlement is finalized");
            var artifactBytes = _store.Get(ArtifactKey(current.ChainId, current.BatchNumber))
                ?? throw new InvalidOperationException(
                    "proof manifest references a missing witness artifact");
            var artifact = ProofWitnessArtifactSerializer.Decode(artifactBytes);
            if (!artifact.ContentHash.Equals(artifactContentHash)
                || artifact.ExecutionPayload.ForcedInclusions.Count == 0)
                throw new InvalidOperationException(
                    "artifact has no matching forced-inclusion reservation to finalize");
            var updatedBytes = ProofResultManifestSerializer.Encode(
                current with { ForcedInclusionFinalized = true });
            if (_store.CompareExchange(key, currentBytes, updatedBytes))
                return ValueTask.CompletedTask;
        }

        throw new InvalidOperationException(
            "Proof result changed repeatedly while finalizing forced inclusion");
    }

    /// <inheritdoc />
    public ValueTask<SettlementRecoveryCheckpoint?> GetSettlementRecoveryAsync(
        UInt256 artifactContentHash,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(artifactContentHash);
        ThrowIfDisposed();
        var bytes = _store.Get(SettlementRecoveryKey(artifactContentHash));
        if (bytes is null)
            return new ValueTask<SettlementRecoveryCheckpoint?>((SettlementRecoveryCheckpoint?)null);
        var checkpoint = SettlementRecoveryCheckpointSerializer.Decode(bytes);
        if (!checkpoint.ArtifactContentHash.Equals(artifactContentHash))
            throw new InvalidDataException(
                "Settlement recovery identity does not match its storage key");
        return new ValueTask<SettlementRecoveryCheckpoint?>(checkpoint);
    }

    /// <inheritdoc />
    public ValueTask<SettlementRecoveryCheckpoint> RecordSettlementFailureAsync(
        uint chainId,
        ulong batchNumber,
        UInt256 artifactContentHash,
        string error,
        int maxAutomaticRetries,
        long failedAtUnixMilliseconds,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(artifactContentHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        if (maxAutomaticRetries is < 1 or > 100)
            throw new ArgumentOutOfRangeException(
                nameof(maxAutomaticRetries), "maxAutomaticRetries must be in [1, 100]");
        if (failedAtUnixMilliseconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(failedAtUnixMilliseconds));
        ThrowIfDisposed();
        var key = SettlementRecoveryKey(artifactContentHash);
        var artifactKey = ArtifactKey(chainId, batchNumber);
        var rollbackKey = SettlementRollbackKey(chainId);

        for (var attempt = 0; attempt < 32; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var artifactBytes = ValidateRecoveryArtifact(
                chainId, batchNumber, artifactContentHash);
            var currentBytes = _store.Get(key);
            SettlementRecoveryCheckpoint updated;
            if (currentBytes is null)
            {
                updated = new SettlementRecoveryCheckpoint
                {
                    ChainId = chainId,
                    BatchNumber = batchNumber,
                    ArtifactContentHash = artifactContentHash,
                    State = maxAutomaticRetries == 1
                        ? SettlementRecoveryState.Poisoned
                        : SettlementRecoveryState.Retrying,
                    RetryCount = 1,
                    FirstFailureAtUnixMilliseconds = failedAtUnixMilliseconds,
                    LastFailureAtUnixMilliseconds = failedAtUnixMilliseconds,
                    LastError = error,
                };
                var inserted = SettlementRecoveryCheckpointSerializer.Encode(updated);
                if (TryPutIfConditionsMatch(
                        key,
                        inserted,
                        [(rollbackKey, null), (artifactKey, artifactBytes)]))
                {
                    return ValueTask.FromResult(
                        SettlementRecoveryCheckpointSerializer.Decode(inserted));
                }
                if (_store.Get(rollbackKey) is not null)
                    throw new InvalidOperationException(
                        "cannot record settlement recovery while reverted execution state is being restored");
                continue;
            }

            var current = SettlementRecoveryCheckpointSerializer.Decode(currentBytes);
            ValidateRecoveryBinding(current, chainId, batchNumber, artifactContentHash);
            if (current.State == SettlementRecoveryState.Poisoned)
                return ValueTask.FromResult(current);
            var retryCount = checked(current.RetryCount + 1);
            updated = current with
            {
                State = retryCount >= maxAutomaticRetries
                    ? SettlementRecoveryState.Poisoned
                    : SettlementRecoveryState.Retrying,
                RetryCount = retryCount,
                FirstFailureAtUnixMilliseconds = current.RetryCount == 0
                    ? failedAtUnixMilliseconds
                    : current.FirstFailureAtUnixMilliseconds,
                LastFailureAtUnixMilliseconds = failedAtUnixMilliseconds,
                LastError = error,
            };
            var updatedBytes = SettlementRecoveryCheckpointSerializer.Encode(updated);
            if (_store.CompareExchange(key, currentBytes, updatedBytes))
                return ValueTask.FromResult(
                    SettlementRecoveryCheckpointSerializer.Decode(updatedBytes));
        }

        throw new InvalidOperationException(
            "Settlement recovery changed repeatedly while recording a failure");
    }

    /// <inheritdoc />
    public ValueTask ResetSettlementRecoveryAsync(
        uint chainId,
        ulong batchNumber,
        UInt256 artifactContentHash,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(artifactContentHash);
        ThrowIfDisposed();
        _ = ValidateRecoveryArtifact(chainId, batchNumber, artifactContentHash);
        var key = SettlementRecoveryKey(artifactContentHash);

        for (var attempt = 0; attempt < 32; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentBytes = _store.Get(key)
                ?? throw new InvalidOperationException(
                    "No settlement recovery checkpoint exists for the artifact");
            var current = SettlementRecoveryCheckpointSerializer.Decode(currentBytes);
            ValidateRecoveryBinding(current, chainId, batchNumber, artifactContentHash);
            if (current.State != SettlementRecoveryState.Poisoned)
                throw new InvalidOperationException(
                    "Settlement recovery checkpoint is not poisoned");
            var resetBytes = SettlementRecoveryCheckpointSerializer.Encode(current with
            {
                State = SettlementRecoveryState.Retrying,
                RetryCount = 0,
                FirstFailureAtUnixMilliseconds = 0,
                LastFailureAtUnixMilliseconds = 0,
                LastError = null,
            });
            if (_store.CompareExchange(key, currentBytes, resetBytes))
                return ValueTask.CompletedTask;
        }

        throw new InvalidOperationException(
            "Settlement recovery changed repeatedly while resetting poison state");
    }

    /// <inheritdoc />
    public ValueTask ClearSettlementRecoveryAsync(
        uint chainId,
        ulong batchNumber,
        UInt256 artifactContentHash,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(artifactContentHash);
        ThrowIfDisposed();
        var key = SettlementRecoveryKey(artifactContentHash);
        for (var attempt = 0; attempt < 8; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentBytes = _store.Get(key);
            if (currentBytes is null) return ValueTask.CompletedTask;
            var current = SettlementRecoveryCheckpointSerializer.Decode(currentBytes);
            ValidateRecoveryBinding(current, chainId, batchNumber, artifactContentHash);
            if (_store is IAtomicL2KeyValueStore atomicStore)
            {
                if (atomicStore.CompareExchangeBatch(
                    [(key, (ReadOnlyMemory<byte>?)currentBytes)],
                    [(key, (ReadOnlyMemory<byte>?)null)]))
                {
                    return ValueTask.CompletedTask;
                }
            }
            else
            {
                lock (_mutationGate)
                {
                    var actual = _store.Get(key);
                    if (actual is null) return ValueTask.CompletedTask;
                    if (!actual.AsSpan().SequenceEqual(currentBytes)) continue;
                    _store.Delete(key);
                    return ValueTask.CompletedTask;
                }
            }
        }
        throw new InvalidOperationException(
            "Settlement recovery changed repeatedly while clearing recovery state");
    }

    /// <inheritdoc />
    public ValueTask<SettlementRollbackCheckpoint> QuarantineRevertedTailAsync(
        uint chainId,
        ulong firstBatchNumber,
        UInt256 revertedArtifactContentHash,
        CancellationToken cancellationToken = default)
        => QuarantineRevertedTailAtRevisionAsync(
            chainId, firstBatchNumber, revertedArtifactContentHash, null, cancellationToken);

    internal ValueTask<SettlementRollbackCheckpoint> QuarantineRevertedTailAtRevisionAsync(
        uint chainId, ulong firstBatchNumber, UInt256 revertedArtifactContentHash,
        long? revision, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(revertedArtifactContentHash);
        if (firstBatchNumber == 0)
            throw new ArgumentOutOfRangeException(nameof(firstBatchNumber));
        ThrowIfDisposed();
        if (_store is not IAtomicL2KeyValueStore atomicStore)
            throw new InvalidOperationException(
                "reverted-tail quarantine requires an atomic proof witness store");

        lock (_mutationGate)
        {
            if (revision.HasValue && revision != CanonicalHistoryRevision)
                throw new InvalidOperationException("canonical history changed before reverted-tail quarantine");
            var rollbackKey = SettlementRollbackKey(chainId);
            var existingRollbackBytes = _store.Get(rollbackKey);
            if (existingRollbackBytes is not null)
            {
                var existingRollback = SettlementRollbackCheckpointSerializer.Decode(
                    existingRollbackBytes);
                if (existingRollback.ChainId != chainId
                    || existingRollback.FirstBatchNumber != firstBatchNumber
                    || !existingRollback.RevertedArtifactContentHash.Equals(
                        revertedArtifactContentHash))
                {
                    throw new InvalidOperationException(
                        "a different reverted-tail rollback is already pending");
                }
                return ValueTask.FromResult(existingRollback);
            }

            EnsureOrderedIndexPopulated(chainId, cancellationToken);

            for (var attempt = 0; attempt < 8; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var startKey = OrderedArtifactKey(chainId, firstBatchNumber);
                var endKey = OrderedArtifactChainEndKey(chainId);
                var tail = _store.EnumerateRange(startKey, endKey)
                    .Select(ordered =>
                    {
                        // Compare and archive exactly the bytes decoded for this checkpoint.
                        cancellationToken.ThrowIfCancellationRequested();
                        var number = ReadOrderedBatchNumber(ordered.Key, ordered.Value);
                        if (!TryLoadIndexedArtifact(chainId, number, out var artifact, out var pair))
                            throw new InvalidOperationException("Canonical witness tail changed during quarantine");
                        return (Pair: pair, OrderedKey: ordered.Key, Artifact: artifact!);
                    })
                    .ToArray();
                if (tail.Length == 0 || tail[0].Artifact.BatchNumber != firstBatchNumber)
                    throw new InvalidOperationException(
                        $"no canonical artifact exists for reverted batch {firstBatchNumber}");
                if (!tail[0].Artifact.ContentHash.Equals(revertedArtifactContentHash))
                    throw new InvalidOperationException(
                        "reverted artifact content hash differs from the canonical witness");
                for (var index = 1; index < tail.Length; index++)
                {
                    if (tail[index].Artifact.BatchNumber != tail[index - 1].Artifact.BatchNumber + 1)
                        throw new InvalidDataException(
                            "reverted settlement tail is not contiguous");
                }

                var checkpoint = new SettlementRollbackCheckpoint
                {
                    ChainId = chainId,
                    FirstBatchNumber = firstBatchNumber,
                    LastBatchNumber = tail[^1].Artifact.BatchNumber,
                    RevertedArtifactContentHash = revertedArtifactContentHash,
                    ExpectedCurrentStateRoot = new UInt256(
                        tail[^1].Artifact.ExecutionResult.PostStateRoot.GetSpan()),
                    TargetStateRoot = new UInt256(
                        tail[0].Artifact.ExecutionPayload.PreStateRoot.GetSpan()),
                };

                var expected = new List<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? ExpectedValue)>
                {
                    (rollbackKey, (ReadOnlyMemory<byte>?)null),
                };
                var mutations = new List<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? NewValue)>();

                var watermarkKey = ReconciledWatermarkKey(chainId);
                var watermarkBytes = _store.Get(watermarkKey);
                expected.Add((watermarkKey, AsExpected(watermarkBytes)));
                if (watermarkBytes is not null)
                {
                    if (watermarkBytes.Length != sizeof(ulong))
                        throw new InvalidDataException("Malformed reconciled watermark length");
                    var watermark = BinaryPrimitives.ReadUInt64LittleEndian(watermarkBytes);
                    if (watermark >= firstBatchNumber)
                    {
                        if (firstBatchNumber > 1)
                        {
                            var rewoundBytes = new byte[sizeof(ulong)];
                            BinaryPrimitives.WriteUInt64LittleEndian(rewoundBytes, firstBatchNumber - 1);
                            mutations.Add((watermarkKey, (ReadOnlyMemory<byte>?)rewoundBytes));
                        }
                        else
                        {
                            mutations.Add((watermarkKey, (ReadOnlyMemory<byte>?)null));
                        }
                    }
                }

                if (checkpoint.LastBatchNumber < ulong.MaxValue)
                {
                    expected.Add((ArtifactKey(chainId, checkpoint.LastBatchNumber + 1), (ReadOnlyMemory<byte>?)null));
                }

                foreach (var (pair, orderedKey, artifact) in tail)
                {
                    expected.Add((pair.Key, (ReadOnlyMemory<byte>?)pair.Value));
                    mutations.Add((pair.Key, (ReadOnlyMemory<byte>?)null));

                    var existingOrdered = _store.Get(orderedKey);
                    expected.Add((orderedKey, AsExpected(existingOrdered)));
                    if (existingOrdered is not null)
                        mutations.Add((orderedKey, (ReadOnlyMemory<byte>?)null));

                    var quarantinedArtifactKey = QuarantinedArtifactKey(artifact.ContentHash);
                    var existingQa = _store.Get(quarantinedArtifactKey);
                    expected.Add((quarantinedArtifactKey, AsExpected(existingQa)));
                    if (existingQa is not null && !existingQa.AsSpan().SequenceEqual(pair.Value))
                        throw new InvalidDataException("conflicting quarantined proof witness archive");
                    if (existingQa is null)
                        mutations.Add((quarantinedArtifactKey, (ReadOnlyMemory<byte>?)pair.Value));

                    var heightKey = QuarantinedHeightKey(chainId, artifact.BatchNumber);
                    expected.Add((heightKey, AsExpected(_store.Get(heightKey))));
                    mutations.Add((heightKey, artifact.ContentHash.GetSpan().ToArray()));

                    // Re-submission after rollback may reuse the artifact with another proof.
                    var identityKey = FinalizedCommitmentKey(artifact.ContentHash);
                    var identity = _store.Get(identityKey);
                    expected.Add((identityKey, AsExpected(identity)));
                    if (identity is not null) mutations.Add((identityKey, (ReadOnlyMemory<byte>?)null));

                    var proofKey = ProofKey(artifact.ContentHash);
                    var proofBytes = _store.Get(proofKey);
                    expected.Add((proofKey, AsExpected(proofBytes)));
                    if (proofBytes is not null)
                    {
                        mutations.Add((proofKey, (ReadOnlyMemory<byte>?)null));
                        var quarantinedProofKey = QuarantinedProofKey(artifact.ContentHash);
                        var existingQp = _store.Get(quarantinedProofKey);
                        expected.Add((quarantinedProofKey, AsExpected(existingQp)));
                        if (existingQp is null)
                            mutations.Add((quarantinedProofKey, (ReadOnlyMemory<byte>?)proofBytes));
                        else if (!existingQp.AsSpan().SequenceEqual(proofBytes))
                        {
                            // Re-executing the same artifact can produce a new proof or L1 transaction.
                            // Keep the first archive immutable and index subsequent manifests by digest.
                            ValidateManifestBinding(ProofResultManifestSerializer.Decode(existingQp), artifact);
                            ValidateManifestBinding(ProofResultManifestSerializer.Decode(proofBytes), artifact);
                            byte[] attemptKey = [.. quarantinedProofKey, .. Crypto.Hash256(proofBytes)];
                            var previous = _store.Get(attemptKey);
                            expected.Add((attemptKey, AsExpected(previous)));
                            if (previous is null) mutations.Add((attemptKey, proofBytes));
                            else if (!previous.AsSpan().SequenceEqual(proofBytes))
                                throw new InvalidDataException("conflicting quarantined proof manifest archive");
                        }
                    }

                    var recoveryKey = SettlementRecoveryKey(artifact.ContentHash);
                    var recoveryBytes = _store.Get(recoveryKey);
                    expected.Add((recoveryKey, AsExpected(recoveryBytes)));
                    if (recoveryBytes is not null)
                        mutations.Add((recoveryKey, (ReadOnlyMemory<byte>?)null));
                }

                // Preserve the exact branch across a crash, even when the archive contains
                // several reverted versions of the same batch height.
                if (tail.Length > 1)
                {
                    var hashes = new byte[checked((tail.Length - 1) * UInt256.Length)];
                    for (var i = 1; i < tail.Length; i++)
                        tail[i].Artifact.ContentHash.GetSpan().CopyTo(hashes.AsSpan((i - 1) * UInt256.Length));
                    var tailKey = RollbackDescendantsKey(chainId);
                    expected.Add((tailKey, (ReadOnlyMemory<byte>?)null));
                    mutations.Add((tailKey, hashes));
                }
                mutations.Add((rollbackKey, (ReadOnlyMemory<byte>?)SettlementRollbackCheckpointSerializer.Encode(checkpoint)));

                // State repair covered the tip from the checkpoint scan. An append
                // must not silently extend the branch being archived.
                if (TryWriteAtRevision(atomicStore, "PWI"u8, revision, expected, mutations))
                    return ValueTask.FromResult(checkpoint);
            }
        }

        throw new InvalidOperationException(
            "proof witness store changed repeatedly while quarantining reverted settlement");
    }

    /// <inheritdoc />
    public ValueTask<SettlementRollbackCheckpoint?> GetSettlementRollbackAsync(
        uint chainId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        var bytes = _store.Get(SettlementRollbackKey(chainId));
        if (bytes is null)
            return new ValueTask<SettlementRollbackCheckpoint?>((SettlementRollbackCheckpoint?)null);
        var checkpoint = SettlementRollbackCheckpointSerializer.Decode(bytes);
        if (checkpoint.ChainId != chainId)
            throw new InvalidDataException(
                "settlement rollback identity does not match its storage key");
        return new ValueTask<SettlementRollbackCheckpoint?>(checkpoint);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<UInt256>> GetRollbackArtifactHashesAsync(
        SettlementRollbackCheckpoint checkpoint, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(checkpoint);
        ThrowIfDisposed();
        var expected = SettlementRollbackCheckpointSerializer.Encode(checkpoint);
        var bytes = _store.Get(RollbackDescendantsKey(checkpoint.ChainId));
        if (!expected.AsSpan().SequenceEqual(_store.Get(SettlementRollbackKey(checkpoint.ChainId))))
            throw new InvalidOperationException("Rollback checkpoint changed during recovery");
        var descendants = checkpoint.LastBatchNumber - checkpoint.FirstBatchNumber;
        if (bytes is null && descendants != 0)
            return ValueTask.FromResult(RecoverLegacyRollbackHashes(checkpoint, cancellationToken));
        bytes ??= [];
        if (bytes.Length % UInt256.Length != 0 || (ulong)(bytes.Length / UInt256.Length) != descendants)
            throw new InvalidDataException("Missing or malformed settlement rollback descendant identities");
        var hashes = new UInt256[1 + bytes.Length / UInt256.Length];
        hashes[0] = checkpoint.RevertedArtifactContentHash;
        for (var i = 1; i < hashes.Length; i++)
            hashes[i] = new UInt256(bytes.AsSpan((i - 1) * UInt256.Length, UInt256.Length));
        return ValueTask.FromResult<IReadOnlyList<UInt256>>(hashes);
    }

    private IReadOnlyList<UInt256> RecoverLegacyRollbackHashes(
        SettlementRollbackCheckpoint checkpoint, CancellationToken cancellationToken)
    {
        // Older rollback checkpoints identify only the first artifact. Never guess
        // between archived branches at the same height.
        var descendants = new SortedDictionary<ulong, UInt256>();
        foreach (var (key, value) in _store.EnumeratePrefix(QuarantinedArtifactPrefix))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var artifact = ProofWitnessArtifactSerializer.Decode(value);
            if (artifact.ChainId != checkpoint.ChainId || artifact.BatchNumber <= checkpoint.FirstBatchNumber
                || artifact.BatchNumber > checkpoint.LastBatchNumber) continue;
            if (!key.AsSpan().SequenceEqual(QuarantinedArtifactKey(artifact.ContentHash))
                || !descendants.TryAdd(artifact.BatchNumber, artifact.ContentHash))
                throw new InvalidDataException("Ambiguous or inconsistent archived rollback descendants");
        }
        if ((ulong)descendants.Count != checkpoint.LastBatchNumber - checkpoint.FirstBatchNumber)
            throw new InvalidDataException("Incomplete archived rollback branch");
        return [checkpoint.RevertedArtifactContentHash, .. descendants.Values];
    }

    /// <inheritdoc />
    public async ValueTask<bool> HasQuarantinedBatchAsync(
        uint chainId, ulong batchNumber, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        var heightKey = QuarantinedHeightKey(chainId, batchNumber);
        var hash = _store.Get(heightKey);
        if (hash is null)
        {
            // Older archives have only content-addressed entries. Any authenticated
            // predecessor proves occupancy, without choosing a branch to restore.
            foreach (var (key, value) in _store.EnumeratePrefix(QuarantinedArtifactPrefix))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidate = ProofWitnessArtifactSerializer.Decode(value);
                if (candidate.ChainId != chainId || candidate.BatchNumber != batchNumber) continue;
                if (!key.AsSpan().SequenceEqual(QuarantinedArtifactKey(candidate.ContentHash)))
                    throw new InvalidDataException("Quarantined batch does not match its archive key");
                if (_store.TryPut(heightKey, candidate.ContentHash.GetSpan())) return true;
                hash = _store.Get(heightKey);
                break;
            }
            if (hash is null) return false;
        }
        if (hash.Length != UInt256.Length)
            throw new InvalidDataException("Malformed quarantined batch identity");
        var archived = await GetQuarantinedArtifactAsync(new UInt256(hash), cancellationToken).ConfigureAwait(false);
        if (archived is null || archived.ChainId != chainId || archived.BatchNumber != batchNumber)
            throw new InvalidDataException("Quarantined batch index does not match its archived artifact");
        return true;
    }

    /// <inheritdoc />
    public ValueTask<ProofWitnessArtifactV1?> GetQuarantinedArtifactAsync(
        UInt256 artifactContentHash,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(artifactContentHash);
        ThrowIfDisposed();
        var bytes = _store.Get(QuarantinedArtifactKey(artifactContentHash));
        if (bytes is null)
            return new ValueTask<ProofWitnessArtifactV1?>((ProofWitnessArtifactV1?)null);
        var artifact = ProofWitnessArtifactSerializer.Decode(bytes);
        if (!artifact.ContentHash.Equals(artifactContentHash))
            throw new InvalidDataException(
                "quarantined proof witness identity does not match its storage key");
        return new ValueTask<ProofWitnessArtifactV1?>(artifact);
    }

    // During rollback the committed index (PWI), archived witnesses (PWQA),
    // descendant list (PWRD) and pending marker (PWRB) must stay together.
    // Observe their common prefix only for rollback, not for normal admission.
    internal long? RollbackRevision => _store is IRevisionCheckedStore guarded
        ? guarded.GetPrefixRevision("PW"u8) : CanonicalHistoryRevision;

    internal long? BeginRollbackValidation(uint chainId, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        // Migration can itself write PWI2 and PWIM. Finish it before taking the revision.
        if (_store is not IKeyPrefixRevisionSource) return null;
        EnsureOrderedIndexPopulated(chainId, cancellationToken);
        return RollbackRevision;
    }

    /// <inheritdoc />
    public ValueTask CompleteSettlementRollbackAsync(
        SettlementRollbackCheckpoint checkpoint,
        CancellationToken cancellationToken = default)
        => CompleteSettlementRollbackAtRevisionAsync(checkpoint, null, cancellationToken);

    internal ValueTask CompleteSettlementRollbackAtRevisionAsync(
        SettlementRollbackCheckpoint checkpoint, long? revision, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(checkpoint);
        ThrowIfDisposed();
        if (_store is not IAtomicL2KeyValueStore atomicStore)
            throw new InvalidOperationException(
                "settlement rollback completion requires an atomic proof witness store");
        var expectedRollbackBytes = SettlementRollbackCheckpointSerializer.Encode(checkpoint);
        var rollbackKey = SettlementRollbackKey(checkpoint.ChainId);

        for (var attempt = 0; attempt < 8; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var persisted = _store.Get(rollbackKey);
            if (persisted is null)
            {
                if (revision.HasValue)
                    throw new InvalidOperationException("Settlement rollback changed before completion");
                return ValueTask.CompletedTask;
            }
            if (!persisted.AsSpan().SequenceEqual(expectedRollbackBytes))
                throw new InvalidOperationException(
                    "persisted settlement rollback differs from the completion target");
            if (TryWriteAtRevision(atomicStore, "PW"u8, revision,
                [(rollbackKey, (ReadOnlyMemory<byte>?)persisted)],
                [(rollbackKey, (ReadOnlyMemory<byte>?)null),
                 (RollbackDescendantsKey(checkpoint.ChainId), (ReadOnlyMemory<byte>?)null)]))
            {
                return ValueTask.CompletedTask;
            }
        }

        throw new InvalidOperationException(
            "proof witness store changed repeatedly while completing settlement rollback");
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyCollection<ulong>> GetTrackedForcedInclusionNoncesAsync(
        uint chainId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var revisions = _store as IKeyPrefixRevisionSource;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = Volatile.Read(ref _reservations);
            var revision = revisions?.GetPrefixRevision("PWI"u8);
            if (snapshot is not null && snapshot.ChainId == chainId && snapshot.Revision == revision)
                return ValueTask.FromResult<IReadOnlyCollection<ulong>>(snapshot.Nonces);

            EnsureOrderedIndexPopulated(chainId, cancellationToken);
            if (revisions?.GetPrefixRevision("PWI"u8) != revision) continue;

            var reserved = ImmutableSortedSet.CreateBuilder<ulong>();
            var complete = true;
            foreach (var (key, value) in _store.EnumerateRange(
                OrderedArtifactChainPrefix(chainId), OrderedArtifactChainEndKey(chainId)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var number = ReadOrderedBatchNumber(key, value);
                if (!TryLoadIndexedArtifact(chainId, number, out var artifact, out _))
                {
                    complete = false;
                    break;
                }
                foreach (var proof in artifact!.ExecutionPayload.ForcedInclusions)
                    reserved.Add(proof.Nonce);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!complete || revisions?.GetPrefixRevision("PWI"u8) != revision) continue;
            var nonces = reserved.ToImmutable();
            if (revision.HasValue)
                Interlocked.CompareExchange(ref _reservations, new(chainId, revision.Value, nonces), snapshot);
            return ValueTask.FromResult<IReadOnlyCollection<ulong>>(nonces);
        }

        throw new InvalidOperationException(
            $"Canonical witnesses changed repeatedly while reading forced reservations for chain {chainId}");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsStore) _store.Dispose();
    }

    private static void ValidateManifestBinding(
        ProofResultManifest manifest,
        ProofWitnessArtifactV1 artifact)
    {
        if (manifest.ChainId != artifact.ChainId || manifest.BatchNumber != artifact.BatchNumber)
            throw new ArgumentException(
                "Proof manifest identity does not match the committed artifact",
                nameof(manifest));
        if (!manifest.ArtifactContentHash.Equals(artifact.ContentHash))
            throw new ArgumentException(
                "Proof manifest content hash does not match the committed artifact",
                nameof(manifest));
        var publicInputHash = new UInt256(
            Crypto.Hash256(BatchSerializer.EncodePublicInputs(artifact.PublicInputs)));
        if (!manifest.PublicInputHash.Equals(publicInputHash))
            throw new ArgumentException(
                "Proof manifest public-input hash does not match the committed artifact",
                nameof(manifest));
        if (!manifest.VerificationKeyId.Equals(artifact.VerificationKeyId))
            throw new ArgumentException(
                "Proof manifest verification key does not match the committed artifact",
                nameof(manifest));
        if (manifest.ProofSystem != artifact.ProofSystem)
            throw new ArgumentException(
                "Proof manifest proof system does not match the committed artifact",
                nameof(manifest));
        if (manifest.ProofType != artifact.ProofType)
            throw new ArgumentException(
                "Proof manifest proof type does not match the committed artifact",
                nameof(manifest));
        if (!manifest.ExecutionSemanticId.Equals(artifact.ExecutionSemanticId))
            throw new ArgumentException(
                "Proof manifest execution semantic does not match the committed artifact",
                nameof(manifest));
    }

    private static byte[] ArtifactKey(uint chainId, ulong batchNumber)
    {
        var key = new byte[ArtifactPrefix.Length + 4 + 8];
        ArtifactPrefix.CopyTo(key);
        BinaryPrimitives.WriteUInt32LittleEndian(key.AsSpan(4, 4), chainId);
        BinaryPrimitives.WriteUInt64LittleEndian(key.AsSpan(8, 8), batchNumber);
        return key;
    }

    private static byte[] ArtifactChainPrefix(uint chainId)
    {
        var key = new byte[ArtifactPrefix.Length + 4];
        ArtifactPrefix.CopyTo(key);
        BinaryPrimitives.WriteUInt32LittleEndian(key.AsSpan(4, 4), chainId);
        return key;
    }

    private static byte[] OrderedArtifactKey(uint chainId, ulong batchNumber)
    {
        var key = new byte[OrderedArtifactPrefix.Length + sizeof(uint) + sizeof(ulong)];
        OrderedArtifactPrefix.CopyTo(key);
        BinaryPrimitives.WriteUInt32BigEndian(key.AsSpan(OrderedArtifactPrefix.Length, sizeof(uint)), chainId);
        BinaryPrimitives.WriteUInt64BigEndian(key.AsSpan(OrderedArtifactPrefix.Length + sizeof(uint), sizeof(ulong)), batchNumber);
        return key;
    }

    private static byte[] OrderedArtifactChainPrefix(uint chainId)
    {
        var key = new byte[OrderedArtifactPrefix.Length + sizeof(uint)];
        OrderedArtifactPrefix.CopyTo(key);
        BinaryPrimitives.WriteUInt32BigEndian(key.AsSpan(OrderedArtifactPrefix.Length, sizeof(uint)), chainId);
        return key;
    }

    private static byte[] OrderedArtifactChainEndKey(uint chainId)
    {
        if (chainId == uint.MaxValue)
        {
            var maxEnd = new byte[OrderedArtifactPrefix.Length + sizeof(uint)];
            OrderedArtifactPrefix.CopyTo(maxEnd);
            maxEnd[OrderedArtifactPrefix.Length - 1] = (byte)'3';
            return maxEnd;
        }
        return OrderedArtifactChainPrefix(chainId + 1);
    }

    private static byte[] OrderedIndexReadyKey(uint chainId)
    {
        var key = new byte[OrderedIndexReadyPrefix.Length + sizeof(uint)];
        OrderedIndexReadyPrefix.CopyTo(key);
        BinaryPrimitives.WriteUInt32BigEndian(key.AsSpan(OrderedIndexReadyPrefix.Length, sizeof(uint)), chainId);
        return key;
    }

    // Another store over the same backend may quarantine the witness after our
    // read. Repair an absent index only while the exact canonical payload exists.
    private bool TryEnsureOrderedEntry(byte[] orderedKey, byte[] artifactKey, byte[] encoded)
        => HasOrderedEntry(orderedKey)
            || TryPutIfConditionsMatch(orderedKey, [], [(artifactKey, encoded)])
            || HasOrderedEntry(orderedKey);

    private bool HasOrderedEntry(byte[] orderedKey) => _store.Get(orderedKey) switch
    {
        null => false,
        [] => true,
        _ => throw new InvalidDataException("Malformed ordered proof witness index value"),
    };

    private void EnsureOrderedIndexPopulated(uint chainId, CancellationToken cancellationToken)
    {
        lock (_mutationGate)
        {
            var revisions = _store as IKeyPrefixRevisionSource;
            var readyKey = OrderedIndexReadyKey(chainId);
            for (var attempt = 0; attempt < 8; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var revision = revisions?.GetPrefixRevision("PWI"u8);
                var verified = Volatile.Read(ref _verifiedIndex);
                if (verified is not null && verified.ChainId == chainId && verified.Revision == revision)
                    return;

                // PWIM records a completed migration. It cannot prove that a
                // restored database still contains every PWI2 entry.
                var ready = _store.Get(readyKey);
                if (ready is not null and not [1])
                    throw new InvalidDataException("Malformed ordered proof witness index marker");

                var missing = FindMissingIndexEntries(chainId, cancellationToken, out var orphan);
                if (revisions?.GetPrefixRevision("PWI"u8) != revision) continue;
                if (orphan.HasValue)
                    throw new InvalidDataException(
                        $"Missing proof witness payload for chain {chainId}, batch {orphan.Value}");

                if (!RepairMissingIndexEntries(chainId, missing, cancellationToken)) continue;
                cancellationToken.ThrowIfCancellationRequested();
                if (ready is null && !_store.TryPut(readyKey, [1])) continue;
                if (revision.HasValue)
                {
                    // Count only our conditional inserts. Retry if another
                    // writer changed the history at any point during repair.
                    var expected = unchecked(revision.Value + missing.Count + (ready is null ? 1 : 0));
                    if (revisions!.GetPrefixRevision("PWI"u8) != expected) continue;
                    Volatile.Write(ref _verifiedIndex, new VerifiedIndex(chainId, expected));
                }
                return;
            }
            throw new InvalidOperationException(
                $"Canonical witnesses changed repeatedly while verifying the index for chain {chainId}");
        }
    }

    private HashSet<ulong> FindMissingIndexEntries(
        uint chainId, CancellationToken cancellationToken, out ulong? orphan)
    {
        var missing = new HashSet<ulong>();
        foreach (var key in _store.EnumeratePrefixKeys(ArtifactChainPrefix(chainId)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (key.Length != ArtifactPrefix.Length + sizeof(uint) + sizeof(ulong))
                throw new InvalidDataException("Malformed proof witness storage key length");
            missing.Add(BinaryPrimitives.ReadUInt64LittleEndian(key.AsSpan(8)));
        }

        orphan = null;
        foreach (var (key, value) in _store.EnumeratePrefix(OrderedArtifactChainPrefix(chainId)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batchNumber = ReadOrderedBatchNumber(key, value);
            if (!missing.Remove(batchNumber))
            {
                orphan = batchNumber;
                break;
            }
        }
        return missing;
    }

    private bool RepairMissingIndexEntries(
        uint chainId, HashSet<ulong> missing, CancellationToken cancellationToken)
    {
        foreach (var batchNumber in missing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = ArtifactKey(chainId, batchNumber);
            var encoded = _store.Get(key);
            if (encoded is null) return false;
            DecodeStoredArtifact(encoded, chainId, batchNumber);
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryPutIfConditionsMatch(OrderedArtifactKey(chainId, batchNumber), [], [(key, encoded)]))
                return false;
        }
        return true;
    }

    private static ulong ReadOrderedBatchNumber(byte[] orderedKey, byte[] value)
    {
        if (value.Length != 0)
            throw new InvalidDataException("Malformed ordered proof witness index value");
        if (orderedKey.Length != OrderedArtifactPrefix.Length + sizeof(uint) + sizeof(ulong))
            throw new InvalidDataException("Malformed ordered proof witness storage key length");
        return BinaryPrimitives.ReadUInt64BigEndian(orderedKey.AsSpan(OrderedArtifactPrefix.Length + sizeof(uint)));
    }

    private static ProofWitnessArtifactV1 DecodeStoredArtifact(byte[] value, uint chainId, ulong batchNumber)
    {
        var artifact = ProofWitnessArtifactSerializer.Decode(value);
        if (artifact.ChainId != chainId || artifact.BatchNumber != batchNumber)
            throw new InvalidDataException("Proof witness value identity does not match its storage key");
        return artifact;
    }

    private bool TryLoadIndexedArtifact(
        uint chainId,
        ulong keyBatchNumber,
        out ProofWitnessArtifactV1? artifact,
        out (byte[] Key, byte[] Value) pair)
    {
        var key = ArtifactKey(chainId, keyBatchNumber);
        var value = _store.Get(key);
        if (value is null)
        {
            // If a concurrent QuarantineRevertedTailAsync deleted both the artifact and
            // its ordered index entry after our upfront key snapshot, terminate cleanly.
            if (!HasOrderedEntry(OrderedArtifactKey(chainId, keyBatchNumber)))
            {
                artifact = null;
                pair = default;
                return false;
            }
            throw new InvalidDataException(
                $"Missing proof witness payload for chain {chainId}, batch {keyBatchNumber}");
        }
        artifact = DecodeStoredArtifact(value, chainId, keyBatchNumber);
        pair = (key, value);
        return true;
    }

    private static ReadOnlyMemory<byte>? AsExpected(byte[]? bytes)
        => bytes is null ? (ReadOnlyMemory<byte>?)null : (ReadOnlyMemory<byte>)bytes;

    private static byte[] ReconciledWatermarkKey(uint chainId)
    {
        var key = new byte[ReconciledWatermarkPrefix.Length + sizeof(uint)];
        ReconciledWatermarkPrefix.CopyTo(key);
        BinaryPrimitives.WriteUInt32LittleEndian(
            key.AsSpan(ReconciledWatermarkPrefix.Length), chainId);
        return key;
    }

    private static byte[] FinalizedCommitmentKey(UInt256 artifactContentHash)
    {
        var key = ProofKey(artifactContentHash);
        "PWFC"u8.CopyTo(key);
        return key;
    }

    private static byte[] ProofKey(UInt256 artifactContentHash)
    {
        var key = new byte[ProofPrefix.Length + UInt256.Length];
        ProofPrefix.CopyTo(key);
        artifactContentHash.GetSpan().CopyTo(key.AsSpan(ProofPrefix.Length));
        return key;
    }

    private static byte[] SettlementRecoveryKey(UInt256 artifactContentHash)
    {
        var key = new byte[SettlementRecoveryPrefix.Length + UInt256.Length];
        SettlementRecoveryPrefix.CopyTo(key);
        artifactContentHash.GetSpan().CopyTo(key.AsSpan(SettlementRecoveryPrefix.Length));
        return key;
    }

    private static byte[] QuarantinedHeightKey(uint chainId, ulong batchNumber)
    {
        var key = ArtifactKey(chainId, batchNumber);
        "PWQH"u8.CopyTo(key);
        return key;
    }

    private static byte[] QuarantinedArtifactKey(UInt256 artifactContentHash)
    {
        var key = new byte[QuarantinedArtifactPrefix.Length + UInt256.Length];
        QuarantinedArtifactPrefix.CopyTo(key);
        artifactContentHash.GetSpan().CopyTo(key.AsSpan(QuarantinedArtifactPrefix.Length));
        return key;
    }

    private static byte[] QuarantinedProofKey(UInt256 artifactContentHash)
    {
        var key = new byte[QuarantinedProofPrefix.Length + UInt256.Length];
        QuarantinedProofPrefix.CopyTo(key);
        artifactContentHash.GetSpan().CopyTo(key.AsSpan(QuarantinedProofPrefix.Length));
        return key;
    }

    private static byte[] RollbackDescendantsKey(uint chainId) => RollbackKey("PWRD"u8, chainId);

    private static byte[] SettlementRollbackKey(uint chainId) => RollbackKey(SettlementRollbackPrefix, chainId);

    private static byte[] RollbackKey(ReadOnlySpan<byte> prefix, uint chainId)
    {
        var key = new byte[prefix.Length + sizeof(uint)];
        prefix.CopyTo(key);
        BinaryPrimitives.WriteUInt32LittleEndian(key.AsSpan(prefix.Length), chainId);
        return key;
    }

    private static bool IsArtifactKeyForChainAtOrAfter(
        byte[] key,
        uint chainId,
        ulong firstBatchNumber)
        => key.Length == ArtifactPrefix.Length + sizeof(uint) + sizeof(ulong)
            && key.AsSpan().StartsWith(ArtifactPrefix)
            && BinaryPrimitives.ReadUInt32LittleEndian(
                key.AsSpan(ArtifactPrefix.Length, sizeof(uint))) == chainId
            && BinaryPrimitives.ReadUInt64LittleEndian(
                key.AsSpan(ArtifactPrefix.Length + sizeof(uint), sizeof(ulong)))
                >= firstBatchNumber;

    private byte[] ValidateRecoveryArtifact(
        uint chainId,
        ulong batchNumber,
        UInt256 artifactContentHash)
    {
        var artifactBytes = _store.Get(ArtifactKey(chainId, batchNumber))
            ?? throw new InvalidOperationException(
                $"Cannot record settlement recovery for unknown chain {chainId}, batch {batchNumber}");
        var artifact = ProofWitnessArtifactSerializer.Decode(artifactBytes);
        if (!artifact.ContentHash.Equals(artifactContentHash))
            throw new InvalidOperationException(
                "Settlement recovery content hash does not match the committed artifact");
        return artifactBytes;
    }

    private bool TryPutIfConditionsMatch(
        byte[] key,
        byte[] value,
        IReadOnlyList<(byte[] Key, byte[]? ExpectedValue)> conditions)
        => TryPutMutationsIfConditionsMatch(
            [(key, value)],
            conditions.Append((key, (byte[]?)null)).ToArray());

    private static bool TryWriteAtRevision(
        IAtomicL2KeyValueStore store, ReadOnlySpan<byte> prefix, long? revision,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? ExpectedValue)> conditions,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? Value)> mutations)
    {
        if (!revision.HasValue) return store.CompareExchangeBatch(conditions, mutations);
        if (store is not IRevisionCheckedStore guarded)
            throw new InvalidOperationException("Store does not support revision-checked commits");
        return guarded.CompareExchangeAtRevision(prefix, revision.Value, conditions, mutations);
    }

    private bool TryPutMutationsIfConditionsMatch(
        IReadOnlyList<(byte[] Key, byte[] Value)> puts,
        IReadOnlyList<(byte[] Key, byte[]? ExpectedValue)> conditions,
        long? revision = null)
    {
        if (_store is IAtomicL2KeyValueStore atomicStore)
        {
            var expected = conditions
                .Select(static condition =>
                    (Key: (ReadOnlyMemory<byte>)condition.Key,
                     ExpectedValue: condition.ExpectedValue is null
                        ? (ReadOnlyMemory<byte>?)null
                        : condition.ExpectedValue));
            var mutations = puts
                .Select(static put =>
                    (Key: (ReadOnlyMemory<byte>)put.Key,
                     Value: (ReadOnlyMemory<byte>?)put.Value));
            return TryWriteAtRevision(atomicStore, "PWI"u8, revision, expected, mutations);
        }

        lock (_mutationGate)
        {
            foreach (var condition in conditions)
            {
                var current = _store.Get(condition.Key);
                if (condition.ExpectedValue is null)
                {
                    if (current is not null) return false;
                }
                else if (current is null
                    || !current.AsSpan().SequenceEqual(condition.ExpectedValue))
                {
                    return false;
                }
            }
            if (!_store.TryPut(puts[0].Key, puts[0].Value))
                return false;
            for (var index = 1; index < puts.Count; index++)
                _store.Put(puts[index].Key, puts[index].Value);
            return true;
        }
    }

    private static void ValidateRecoveryBinding(
        SettlementRecoveryCheckpoint checkpoint,
        uint chainId,
        ulong batchNumber,
        UInt256 artifactContentHash)
    {
        if (checkpoint.ChainId != chainId
            || checkpoint.BatchNumber != batchNumber
            || !checkpoint.ArtifactContentHash.Equals(artifactContentHash))
        {
            throw new InvalidDataException(
                "Settlement recovery checkpoint does not match the canonical artifact");
        }
    }

    private static string HashHex(UInt256 hash)
        => Convert.ToHexString(hash.GetSpan()).ToLowerInvariant();

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(KeyValueProofWitnessStore));
    }
}
