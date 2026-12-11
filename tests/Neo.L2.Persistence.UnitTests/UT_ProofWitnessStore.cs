using System.Buffers.Binary;
using Neo.Cryptography;
using Neo.L2.Batch;
using Neo.L2.State;

namespace Neo.L2.Persistence.UnitTests;

[TestClass]
public class UT_ProofWitnessStore
{
    [TestMethod]
    public async Task CommitGet_IsIdempotentAndUsesCanonicalKeyLayout()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var artifact = SampleArtifact();

        await store.CommitAsync(artifact);
        await store.CommitAsync(artifact);

        Assert.AreEqual(artifact, await store.GetAsync(artifact.ChainId, artifact.BatchNumber));
        Assert.AreEqual(2L, backend.Count);
        var (key, value) = backend.EnumeratePrefix("PWIT"u8).Single();
        CollectionAssert.AreEqual("PWIT"u8.ToArray(), key[..4]);
        Assert.AreEqual(artifact.ChainId, BinaryPrimitives.ReadUInt32LittleEndian(key.AsSpan(4, 4)));
        Assert.AreEqual(artifact.BatchNumber, BinaryPrimitives.ReadUInt64LittleEndian(key.AsSpan(8, 8)));
        Assert.AreEqual(artifact, ProofWitnessArtifactSerializer.Decode(value));
        var (orderedKey, _) = backend.EnumeratePrefix("PWI2"u8).Single();
        Assert.AreEqual(artifact.ChainId, BinaryPrimitives.ReadUInt32BigEndian(orderedKey.AsSpan(4, 4)));
        Assert.AreEqual(artifact.BatchNumber, BinaryPrimitives.ReadUInt64BigEndian(orderedKey.AsSpan(8, 8)));
    }

    [TestMethod]
    public async Task Commit_ConflictingContentFailsClosed()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var original = SampleArtifact();
        var conflicting = Rebuild(original, new byte[] { 0xde, 0xad });

        await store.CommitAsync(original);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => store.CommitAsync(conflicting).AsTask());
        Assert.AreEqual(original, await store.GetAsync(original.ChainId, original.BatchNumber));
    }

    [TestMethod]
    public async Task Commit_ConcurrentConflictPersistsExactlyOneArtifact()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var first = SampleArtifact();
        var second = Rebuild(first, new byte[] { 0xfa, 0xce });
        var outcomes = await Task.WhenAll(
            TryCommitAsync(store, first),
            TryCommitAsync(store, second));

        Assert.AreEqual(1, outcomes.Count(static result => result));
        Assert.AreEqual(1, outcomes.Count(static result => !result));
        var persisted = await store.GetAsync(first.ChainId, first.BatchNumber);
        Assert.IsNotNull(persisted);
        Assert.IsTrue(
            persisted.ContentHash.Equals(first.ContentHash)
            || persisted.ContentHash.Equals(second.ContentHash));
    }

    [TestMethod]
    public async Task EnumerateCommitted_SortsLittleEndianKeysByBatchNumber()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await store.CommitAsync(SampleArtifact(256));
        await store.CommitAsync(SampleArtifact(2));
        await store.CommitAsync(SampleArtifact(1));

        var batches = new List<ulong>();
        await foreach (var artifact in store.EnumerateCommittedAsync(SampleChainId))
            batches.Add(artifact.BatchNumber);
        CollectionAssert.AreEqual(new ulong[] { 1, 2, 256 }, batches);
    }

    [TestMethod]
    public async Task ProofManifest_IsBoundIdempotentAndSubmissionIsCompareExchanged()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var artifact = SampleArtifact();
        var manifest = SampleManifest(artifact);
        var l1TransactionHash = H(0x70);

        await store.CommitAsync(artifact);
        await store.PutProofAsync(manifest);
        await store.PutProofAsync(manifest);
        Assert.AreEqual(manifest, await store.GetProofAsync(artifact.ContentHash));

        await store.MarkSubmittedAsync(artifact.ContentHash, l1TransactionHash);
        await store.MarkSubmittedAsync(artifact.ContentHash, l1TransactionHash);
        var submitted = await store.GetProofAsync(artifact.ContentHash);
        Assert.IsNotNull(submitted);
        Assert.AreEqual(l1TransactionHash, submitted.L1TransactionHash);
        Assert.AreEqual(ProofSubmissionState.Submitted, submitted.SubmissionState);
        Assert.IsTrue(submitted.Submitted);
        Assert.IsFalse(submitted.SettlementObserved);
        Assert.IsFalse(submitted.SettlementFinalized);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => store.MarkSubmittedAsync(artifact.ContentHash, H(0x71)).AsTask());
        var conflictingManifest = manifest with { Proof = new byte[] { 0xff } };
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => store.PutProofAsync(conflictingManifest).AsTask());
    }

    [TestMethod]
    public async Task SubmittedTransaction_ReplacementRequiresExpectedHashAndUnobservedState()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var artifact = SampleArtifact();
        var first = H(0x72);
        var replacement = H(0x73);
        await store.CommitAsync(artifact);
        await store.PutProofAsync(SampleManifest(artifact));
        await store.MarkSubmittedAsync(artifact.ContentHash, first);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => store.ReplaceSubmittedTransactionAsync(
                artifact.ContentHash, H(0x74), replacement).AsTask());
        await store.ReplaceSubmittedTransactionAsync(
            artifact.ContentHash, first, replacement);
        Assert.AreEqual(
            replacement,
            (await store.GetProofAsync(artifact.ContentHash))!.L1TransactionHash);

        await store.MarkSubmissionObservedAsync(artifact.ContentHash);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => store.ReplaceSubmittedTransactionAsync(
                artifact.ContentHash, replacement, H(0x75)).AsTask());
    }

    [TestMethod]
    public async Task ProofManifest_RejectsUnknownArtifactAndBindingMismatch()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var artifact = SampleArtifact();
        var manifest = SampleManifest(artifact);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => store.PutProofAsync(manifest).AsTask());

        await store.CommitAsync(artifact);
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => store.PutProofAsync(manifest with { PublicInputHash = H(0x99) }).AsTask());
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => store.PutProofAsync(manifest with { ArtifactContentHash = H(0x97) }).AsTask());
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => store.PutProofAsync(manifest with { VerificationKeyId = H(0x98) }).AsTask());
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => store.PutProofAsync(manifest with { ProofSystem = WitnessProofSystem.Halo2 }).AsTask());
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => store.PutProofAsync(manifest with { ProofType = ProofType.Optimistic }).AsTask());
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => store.PutProofAsync(manifest with { ExecutionSemanticId = H(0x96) }).AsTask());
    }

    [TestMethod]
    public async Task MarkSubmissionObserved_RoundTripsWithoutInventingTransactionHash()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var artifact = SampleArtifact();
        await store.CommitAsync(artifact);
        await store.PutProofAsync(SampleManifest(artifact));

        await store.MarkSubmissionObservedAsync(artifact.ContentHash);
        await store.MarkSubmissionObservedAsync(artifact.ContentHash);

        var observed = await store.GetProofAsync(artifact.ContentHash);
        Assert.IsNotNull(observed);
        Assert.IsTrue(observed.SettlementObserved);
        Assert.IsFalse(observed.SettlementFinalized);
        Assert.IsNull(observed.L1TransactionHash);

        await store.MarkSettlementFinalizedAsync(artifact.ContentHash);
        await store.MarkSettlementFinalizedAsync(artifact.ContentHash);
        var finalized = await store.GetProofAsync(artifact.ContentHash);
        Assert.IsNotNull(finalized);
        Assert.IsTrue(finalized.SettlementObserved);
        Assert.IsTrue(finalized.SettlementFinalized);
    }

    [TestMethod]
    public async Task ForcedInclusionReservation_PersistsUntilConfirmedFinalization()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var artifact = SampleArtifact(forcedInclusion: true);
        var manifest = SampleManifest(artifact);
        await store.CommitAsync(artifact);

        CollectionAssert.AreEqual(
            new ulong[] { 42 },
            (await store.GetTrackedForcedInclusionNoncesAsync(artifact.ChainId)).ToArray());
        await store.PutProofAsync(manifest);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => store.MarkForcedInclusionFinalizedAsync(artifact.ContentHash).AsTask());
        await store.MarkSubmittedAsync(artifact.ContentHash, H(0x75));
        CollectionAssert.AreEqual(
            new ulong[] { 42 },
            (await store.GetTrackedForcedInclusionNoncesAsync(artifact.ChainId)).ToArray());

        await store.MarkSubmissionObservedAsync(artifact.ContentHash);
        await store.MarkSettlementFinalizedAsync(artifact.ContentHash);
        await store.MarkForcedInclusionFinalizedAsync(artifact.ContentHash);
        await store.MarkForcedInclusionFinalizedAsync(artifact.ContentHash);

        CollectionAssert.AreEqual(
            new ulong[] { 42 },
            (await store.GetTrackedForcedInclusionNoncesAsync(artifact.ChainId)).ToArray());
        Assert.IsTrue((await store.GetProofAsync(artifact.ContentHash))!.ForcedInclusionFinalized);
    }

    [TestMethod]
    public async Task QuarantineRevertedTail_AtomicallyArchivesTailAndAllowsResubmissionAfterCompletion()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var first = SampleArtifact(1);
        var second = SampleArtifact(2);
        await store.CommitAsync(first);
        await store.CommitAsync(second);
        await store.PutProofAsync(SampleManifest(first));
        await store.PutProofAsync(SampleManifest(second));
        await store.RecordSettlementFailureAsync(
            second.ChainId,
            second.BatchNumber,
            second.ContentHash,
            "retry before L1 rollback",
            maxAutomaticRetries: 3,
            failedAtUnixMilliseconds: 1_000);

        var checkpoint = await store.QuarantineRevertedTailAsync(
            first.ChainId, first.BatchNumber, first.ContentHash);
        var repeated = await store.QuarantineRevertedTailAsync(
            first.ChainId, first.BatchNumber, first.ContentHash);

        Assert.AreEqual(checkpoint, repeated);
        Assert.AreEqual(first.ChainId, checkpoint.ChainId);
        Assert.AreEqual(first.BatchNumber, checkpoint.FirstBatchNumber);
        Assert.AreEqual(second.BatchNumber, checkpoint.LastBatchNumber);
        Assert.AreEqual(first.ContentHash, checkpoint.RevertedArtifactContentHash);
        Assert.AreEqual(checkpoint.ExpectedCurrentStateRoot, second.ExecutionResult.PostStateRoot);
        Assert.AreEqual(first.ExecutionPayload.PreStateRoot, checkpoint.TargetStateRoot);
        Assert.AreEqual(checkpoint, await store.GetSettlementRollbackAsync(first.ChainId));
        Assert.IsNull(await store.GetAsync(first.ChainId, first.BatchNumber));
        Assert.IsNull(await store.GetAsync(second.ChainId, second.BatchNumber));
        Assert.IsNull(await store.GetProofAsync(first.ContentHash));
        Assert.IsNull(await store.GetProofAsync(second.ContentHash));
        Assert.IsNull(await store.GetSettlementRecoveryAsync(second.ContentHash));
        Assert.AreEqual(first, await store.GetQuarantinedArtifactAsync(first.ContentHash));
        Assert.AreEqual(second, await store.GetQuarantinedArtifactAsync(second.ContentHash));
        Assert.AreEqual(2, backend.EnumeratePrefix("PWQA"u8).Count());
        Assert.AreEqual(2, backend.EnumeratePrefix("PWQP"u8).Count());
        Assert.AreEqual(1, backend.EnumeratePrefix("PWRB"u8).Count());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => store.CommitAsync(first).AsTask());
        var mismatchedCheckpoint = checkpoint with
        {
            LastBatchNumber = checkpoint.LastBatchNumber + 1,
        };
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => store.CompleteSettlementRollbackAsync(mismatchedCheckpoint).AsTask());
        Assert.AreEqual(checkpoint, await store.GetSettlementRollbackAsync(first.ChainId));

        await store.CompleteSettlementRollbackAsync(checkpoint);
        await store.CompleteSettlementRollbackAsync(checkpoint);

        Assert.IsNull(await store.GetSettlementRollbackAsync(first.ChainId));
        await store.CommitAsync(first);
        Assert.AreEqual(first, await store.GetAsync(first.ChainId, first.BatchNumber));
    }

    [TestMethod]
    public async Task ReconciledWatermark_SkipsEarlierBatchesAndRewindsOnTailQuarantine()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var b1 = SampleArtifact(1);
        var b2 = SampleArtifact(2);
        var b3 = SampleArtifact(3);
        await store.CommitAsync(b1);
        await store.CommitAsync(b2);
        await store.CommitAsync(b3);

        Assert.AreEqual(0UL, await store.GetFullyReconciledWatermarkAsync(b1.ChainId));
        await store.SetFullyReconciledWatermarkAsync(b1.ChainId, 2);
        Assert.AreEqual(2UL, await store.GetFullyReconciledWatermarkAsync(b1.ChainId));

        var tail = new List<ulong>();
        await foreach (var item in store.EnumerateCommittedFromAsync(b1.ChainId, 3))
            tail.Add(item.BatchNumber);
        CollectionAssert.AreEqual(new[] { 3UL }, tail);

        var checkpoint = await store.QuarantineRevertedTailAsync(b2.ChainId, 2, b2.ContentHash);
        Assert.AreEqual(2UL, checkpoint.FirstBatchNumber);
        Assert.AreEqual(1UL, await store.GetFullyReconciledWatermarkAsync(b1.ChainId));
        Assert.IsNotNull(await store.GetAsync(b1.ChainId, 1));
        Assert.IsNull(await store.GetAsync(b2.ChainId, 2));
        Assert.IsNull(await store.GetAsync(b3.ChainId, 3));
    }

    [TestMethod]
    public async Task QuarantineRevertedTail_RacingCreatorsNeverLeaveActiveRecords()
    {
        for (var iteration = 0; iteration < 16; iteration++)
        {
            using var backend = new InMemoryKeyValueStore();
            using var writer = new KeyValueProofWitnessStore(backend);
            using var rollback = new KeyValueProofWitnessStore(backend);
            var first = SampleArtifact(1);
            var second = SampleArtifact(2);
            await writer.CommitAsync(first);
            using var start = new Barrier(4);

            var proofTask = Task.Run(async () =>
            {
                start.SignalAndWait();
                try { await writer.PutProofAsync(SampleManifest(first)); }
                catch (InvalidOperationException) { }
            });
            var recoveryTask = Task.Run(async () =>
            {
                start.SignalAndWait();
                try
                {
                    await writer.RecordSettlementFailureAsync(
                        first.ChainId,
                        first.BatchNumber,
                        first.ContentHash,
                        "concurrent failure",
                        maxAutomaticRetries: 3,
                        failedAtUnixMilliseconds: 1_000);
                }
                catch (InvalidOperationException) { }
            });
            var descendantTask = Task.Run(async () =>
            {
                start.SignalAndWait();
                try { await writer.CommitAsync(second); }
                catch (InvalidOperationException) { }
            });
            var rollbackTask = Task.Run(async () =>
            {
                start.SignalAndWait();
                return await rollback.QuarantineRevertedTailAsync(
                    first.ChainId, first.BatchNumber, first.ContentHash);
            });

            await Task.WhenAll(proofTask, recoveryTask, descendantTask, rollbackTask);

            Assert.IsNotNull(await rollback.GetSettlementRollbackAsync(first.ChainId));
            Assert.AreEqual(0, backend.EnumeratePrefix("PWIT"u8).Count());
            Assert.AreEqual(0, backend.EnumeratePrefix("PWRF"u8).Count());
            Assert.AreEqual(0, backend.EnumeratePrefix("PWRC"u8).Count());
        }
    }

    [TestMethod]
    public async Task CorruptedArtifactFailsClosedOnRead()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var artifact = SampleArtifact();
        await store.CommitAsync(artifact);
        var (key, value) = backend.EnumeratePrefix("PWIT"u8).Single();
        value[16] ^= 0x80;
        backend.Put(key, value);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => store.GetAsync(artifact.ChainId, artifact.BatchNumber).AsTask());
    }

    [TestMethod]
    public async Task SettlementRecovery_RestartPersistsPoisonResetAndClearWithoutArtifactLoss()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "neo-l2-settlement-recovery-" + Guid.NewGuid().ToString("N"));
        var artifact = SampleArtifact();
        try
        {
            using (var backend = new RocksDbKeyValueStore(directory))
            using (var store = new KeyValueProofWitnessStore(backend))
            {
                await store.CommitAsync(artifact);
                var first = await store.RecordSettlementFailureAsync(
                    artifact.ChainId,
                    artifact.BatchNumber,
                    artifact.ContentHash,
                    "first failure",
                    maxAutomaticRetries: 3,
                    failedAtUnixMilliseconds: 1000);
                var second = await store.RecordSettlementFailureAsync(
                    artifact.ChainId,
                    artifact.BatchNumber,
                    artifact.ContentHash,
                    "second failure",
                    maxAutomaticRetries: 3,
                    failedAtUnixMilliseconds: 2000);
                Assert.AreEqual(SettlementRecoveryState.Retrying, first.State);
                Assert.AreEqual(2, second.RetryCount);
            }

            using (var backend = new RocksDbKeyValueStore(directory))
            using (var store = new KeyValueProofWitnessStore(backend))
            {
                var recovered = await store.GetSettlementRecoveryAsync(artifact.ContentHash);
                Assert.IsNotNull(recovered);
                Assert.AreEqual(2, recovered.RetryCount);
                var poisoned = await store.RecordSettlementFailureAsync(
                    artifact.ChainId,
                    artifact.BatchNumber,
                    artifact.ContentHash,
                    "permanent failure",
                    maxAutomaticRetries: 3,
                    failedAtUnixMilliseconds: 3000);
                Assert.AreEqual(SettlementRecoveryState.Poisoned, poisoned.State);
                Assert.AreEqual(3, poisoned.RetryCount);
                Assert.AreEqual("permanent failure", poisoned.LastError);
            }

            using (var backend = new RocksDbKeyValueStore(directory))
            using (var store = new KeyValueProofWitnessStore(backend))
            {
                var poisoned = await store.GetSettlementRecoveryAsync(artifact.ContentHash);
                Assert.IsNotNull(poisoned);
                Assert.AreEqual(SettlementRecoveryState.Poisoned, poisoned.State);
                Assert.AreEqual(artifact, await store.GetAsync(
                    artifact.ChainId, artifact.BatchNumber));

                await store.ResetSettlementRecoveryAsync(
                    artifact.ChainId, artifact.BatchNumber, artifact.ContentHash);
                var reset = await store.GetSettlementRecoveryAsync(artifact.ContentHash);
                Assert.IsNotNull(reset);
                Assert.AreEqual(SettlementRecoveryState.Retrying, reset.State);
                Assert.AreEqual(0, reset.RetryCount);
                Assert.IsNull(reset.LastError);

                await store.ClearSettlementRecoveryAsync(
                    artifact.ChainId, artifact.BatchNumber, artifact.ContentHash);
                Assert.IsNull(await store.GetSettlementRecoveryAsync(artifact.ContentHash));
                Assert.AreEqual(artifact, await store.GetAsync(
                    artifact.ChainId, artifact.BatchNumber));
            }
        }
        finally
        {
            if (Directory.Exists(directory))
                try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task RocksDb_ReopenRecoversArtifactProofAndSubmission()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "neo-l2-proof-witness-" + Guid.NewGuid().ToString("N"));
        var artifact = SampleArtifact();
        var manifest = SampleManifest(artifact);
        var l1TransactionHash = H(0x77);
        try
        {
            using (var backend = new RocksDbKeyValueStore(directory))
            using (var store = new KeyValueProofWitnessStore(backend))
            {
                await store.CommitAsync(artifact);
                await store.PutProofAsync(manifest);
                await store.MarkSubmittedAsync(artifact.ContentHash, l1TransactionHash);
            }

            using (var backend = new RocksDbKeyValueStore(directory))
            using (var store = new KeyValueProofWitnessStore(backend))
            {
                Assert.AreEqual(
                    artifact,
                    await store.GetAsync(artifact.ChainId, artifact.BatchNumber));
                var recoveredProof = await store.GetProofAsync(artifact.ContentHash);
                Assert.IsNotNull(recoveredProof);
                Assert.AreEqual(l1TransactionHash, recoveredProof.L1TransactionHash);
                Assert.AreEqual(ProofSubmissionState.Submitted, recoveredProof.SubmissionState);
                Assert.IsFalse(recoveredProof.SettlementObserved);
                var recovered = new List<ProofWitnessArtifactV1>();
                await foreach (var item in store.EnumerateCommittedAsync(artifact.ChainId))
                    recovered.Add(item);
                Assert.AreEqual(1, recovered.Count);
                Assert.AreEqual(artifact, recovered[0]);
            }
        }
        finally
        {
            if (Directory.Exists(directory))
                try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void ProofResultManifest_RoundTripsAndRejectsMalformedInput()
    {
        var artifact = SampleArtifact();
        var manifest = SampleManifest(artifact);
        var canonical = ProofResultManifestSerializer.Encode(manifest);
        Assert.AreEqual(manifest, ProofResultManifestSerializer.Decode(canonical));

        for (var index = 0; index < canonical.Length; index++)
        {
            var tampered = canonical.ToArray();
            tampered[index] ^= 0x01;
            Assert.ThrowsExactly<InvalidDataException>(
                () => ProofResultManifestSerializer.Decode(tampered),
                $"tamper at byte {index} must be rejected");
        }

        var magic = canonical.ToArray();
        magic[0] = 0;
        Assert.ThrowsExactly<InvalidDataException>(() => ProofResultManifestSerializer.Decode(magic));

        var version = canonical.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(version.AsSpan(8, 2), 4);
        Assert.ThrowsExactly<InvalidDataException>(() => ProofResultManifestSerializer.Decode(version));

        var flags = canonical.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(flags.AsSpan(10, 2), 0x8000);
        Assert.ThrowsExactly<InvalidDataException>(() => ProofResultManifestSerializer.Decode(flags));

        var proofSystem = canonical.ToArray();
        proofSystem[13] = 0xff;
        Assert.ThrowsExactly<InvalidDataException>(
            () => ProofResultManifestSerializer.Decode(proofSystem));

        var reserved = canonical.ToArray();
        reserved[14] = 1;
        Assert.ThrowsExactly<InvalidDataException>(() => ProofResultManifestSerializer.Decode(reserved));

        Assert.ThrowsExactly<InvalidDataException>(
            () => ProofResultManifestSerializer.Decode([.. canonical, 0x00]));

        var badLength = canonical.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(badLength.AsSpan(156, 4), uint.MaxValue);
        Assert.ThrowsExactly<InvalidDataException>(() => ProofResultManifestSerializer.Decode(badLength));
    }

    [TestMethod]
    public void ProofResultManifest_V1BroadcastStateMigratesToSubmittedNotObserved()
    {
        var artifact = SampleArtifact();
        var transactionHash = H(0x79);
        var submitted = SampleManifest(artifact) with
        {
            SubmissionState = ProofSubmissionState.Submitted,
            L1TransactionHash = transactionHash,
        };
        var legacy = ProofResultManifestSerializer.Encode(submitted);
        BinaryPrimitives.WriteUInt16LittleEndian(legacy.AsSpan(8, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(legacy.AsSpan(10, 2), 3);
        var body = legacy.AsSpan(0, legacy.Length - UInt256.Length);
        var bound = new byte["neo-n4/proof-result/v1\0"u8.Length + body.Length];
        "neo-n4/proof-result/v1\0"u8.CopyTo(bound);
        body.CopyTo(bound.AsSpan("neo-n4/proof-result/v1\0"u8.Length));
        Crypto.Hash256(bound).CopyTo(legacy.AsSpan(body.Length));

        var migrated = ProofResultManifestSerializer.Decode(legacy);

        Assert.AreEqual(ProofSubmissionState.Submitted, migrated.SubmissionState);
        Assert.AreEqual(transactionHash, migrated.L1TransactionHash);
        Assert.IsFalse(migrated.SettlementObserved);
    }

    [TestMethod]
    public void ProofResultManifest_V2RejectsConflictingSubmittedAndObservedFlags()
    {
        var version2 = ProofResultManifestSerializer.Encode(
            SampleManifest(SampleArtifact()));
        BinaryPrimitives.WriteUInt16LittleEndian(version2.AsSpan(8, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(version2.AsSpan(10, 2), 3);
        var bodyLength = version2.Length - UInt256.Length;
        var domain = "neo-n4/proof-result/v2\0"u8.ToArray();
        var bound = new byte[domain.Length + bodyLength];
        domain.CopyTo(bound, 0);
        version2.AsSpan(0, bodyLength).CopyTo(bound.AsSpan(domain.Length));
        Crypto.Hash256(bound).CopyTo(version2.AsSpan(bodyLength));

        Assert.ThrowsExactly<InvalidDataException>(
            () => ProofResultManifestSerializer.Decode(version2));
    }

    private const uint SampleChainId = 0x1122_3344;

    private static async Task<bool> TryCommitAsync(
        IProofWitnessStore store,
        ProofWitnessArtifactV1 artifact)
    {
        try
        {
            await store.CommitAsync(artifact);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static ProofWitnessArtifactV1 Rebuild(
        ProofWitnessArtifactV1 artifact,
        ReadOnlyMemory<byte> stateWitness)
        => ProofWitnessArtifactV1.Create(
            artifact.ProofType,
            artifact.ProofSystem,
            artifact.VerificationKeyId,
            artifact.ExecutionSemanticId,
            artifact.ExecutionWitnessAuthenticated,
            artifact.ChainId,
            artifact.BatchNumber,
            artifact.FirstBlock,
            artifact.LastBlock,
            artifact.ExecutionPayload,
            stateWitness,
            artifact.ExecutionResult,
            artifact.Effects,
            artifact.DAReceipt,
            artifact.PublicInputs);

    private static ProofResultManifest SampleManifest(ProofWitnessArtifactV1 artifact)
        => new()
        {
            ProofType = artifact.ProofType,
            ChainId = artifact.ChainId,
            BatchNumber = artifact.BatchNumber,
            ArtifactContentHash = artifact.ContentHash,
            PublicInputHash = new UInt256(
                Crypto.Hash256(BatchSerializer.EncodePublicInputs(artifact.PublicInputs))),
            VerificationKeyId = artifact.VerificationKeyId,
            ProofSystem = artifact.ProofSystem,
            ExecutionSemanticId = artifact.ExecutionSemanticId,
            Proof = new byte[] { 0x01, 0x02, 0x03 },
            PublicValues = new byte[] { 0x04, 0x05 },
            SubmissionState = ProofSubmissionState.ProofReady,
            SettlementFinalized = false,
        };

    private static ProofWitnessArtifactV1 SampleArtifact(
        ulong batchNumber = 257,
        bool forcedInclusion = false)
    {
        // Decode-time validation re-derives forced-inclusion leaves from the transaction bytes
        // (TransactionHasher), so a forced artifact must carry a parseable transaction and its
        // canonical id; non-forced artifacts never hit that path and keep opaque bytes.
        ReadOnlyMemory<byte> transaction;
        UInt256 transactionHash;
        if (forcedInclusion)
        {
            transaction = SampleSignedTransaction();
            transactionHash = TransactionHasher.Hash(transaction);
        }
        else
        {
            transaction = new byte[] { 0x01, 0x02, 0x03 };
            transactionHash = new UInt256(Crypto.Hash256(transaction.Span));
        }
        var payload = new ExecutionPayloadV1
        {
            ChainId = SampleChainId,
            BatchNumber = batchNumber,
            FirstBlock = 10,
            LastBlock = 11,
            PreStateRoot = H(0x10),
            BlockContext = new BatchBlockContext
            {
                L1FinalizedHeight = 99,
                FirstBlockTimestamp = 1_700_000_000,
                LastBlockTimestamp = 1_700_000_001,
                SequencerCommitteeHash = H(0x20),
                Network = 860_833_102,
            },
            L1Messages = [],
            ForcedInclusions = forcedInclusion
                ? new ForcedInclusionConsumptionProof[]
                {
                    new()
                    {
                        Nonce = 42,
                        LeafIndex = 0,
                        TxHash = transactionHash,
                        Siblings = Array.Empty<UInt256>(),
                    },
                }
                : Array.Empty<ForcedInclusionConsumptionProof>(),
            Transactions = [transaction],
        };
        var result = new BatchExecutionResult
        {
            PostStateRoot = H(0x31),
            TxRoot = H(0x32),
            ReceiptRoot = H(0x33),
            WithdrawalRoot = H(0x34),
            L2ToL1MessageRoot = H(0x35),
            L2ToL2MessageRoot = H(0x36),
            GasConsumed = 1_234,
        };
        var daReceipt = new DAReceipt
        {
            Layer = DAMode.NeoFS,
            Commitment = ExecutionPayloadSerializer.ComputeCommitment(payload),
            Pointer = new byte[] { 0xa1 },
            Kind = DAReceiptKind.NeoFSObject,
            Evidence = new byte[] { 0xa2 },
        };
        var inputs = new PublicInputs
        {
            ChainId = payload.ChainId,
            ForcedInclusionCount = checked((uint)payload.ForcedInclusions.Count),
            ForcedQueueBinding = ForcedQueueBinding.FromProofs(payload.ChainId, payload.ForcedInclusions),
            BatchNumber = payload.BatchNumber,
            FirstBlock = payload.FirstBlock,
            LastBlock = payload.LastBlock,
            PreStateRoot = payload.PreStateRoot,
            PostStateRoot = result.PostStateRoot,
            TxRoot = result.TxRoot,
            ReceiptRoot = result.ReceiptRoot,
            WithdrawalRoot = result.WithdrawalRoot,
            L2ToL1MessageRoot = result.L2ToL1MessageRoot,
            L2ToL2MessageRoot = result.L2ToL2MessageRoot,
            L1MessageHash = UInt256.Zero,
            DACommitment = daReceipt.Commitment,
            BlockContextHash = StateRootCalculator.HashBlockContext(payload.BlockContext),
        };
        return ProofWitnessArtifactV1.Create(
            ProofType.Zk,
            WitnessProofSystem.Sp1,
            H(0x41),
            H(0x42),
            true,
            payload.ChainId,
            payload.BatchNumber,
            payload.FirstBlock,
            payload.LastBlock,
            payload,
            new byte[] { 0xb1, 0xb2 },
            result,
            new byte[] { 0xc1 },
            daReceipt,
            inputs);
    }

    private static UInt256 H(byte value)
        => new(Enumerable.Repeat(value, UInt256.Length).ToArray());

    private static ReadOnlyMemory<byte> SampleSignedTransaction()
    {
        var transaction = new Neo.Network.P2P.Payloads.Transaction
        {
            Nonce = 42,
            SystemFee = 1_000_000,
            NetworkFee = 1_000_000,
            ValidUntilBlock = 1_000,
            Signers =
            [
                new Neo.Network.P2P.Payloads.Signer
                {
                    Account = new UInt160(Enumerable.Repeat((byte)0x33, UInt160.Length).ToArray()),
                    Scopes = Neo.Network.P2P.Payloads.WitnessScope.CalledByEntry,
                },
            ],
            Attributes = Array.Empty<Neo.Network.P2P.Payloads.TransactionAttribute>(),
            Script = new byte[] { 0x01 },
            Witnesses =
            [
                new Neo.Network.P2P.Payloads.Witness
                {
                    InvocationScript = Array.Empty<byte>(),
                    VerificationScript = Array.Empty<byte>(),
                },
            ],
        };
        return Neo.Extensions.IO.ISerializableExtensions.ToArray(transaction);
    }

    [TestMethod]
    public async Task EnumerateCommittedFromAsync_UsesRangeSeekAndBackfillsLegacyKeys()
    {
        using var inner = new InMemoryKeyValueStore();
        var counting = new RangeCountingStore(inner);
        using var store = new KeyValueProofWitnessStore(counting);

        var b1 = SampleArtifact(batchNumber: 1);
        var b2 = SampleArtifact(batchNumber: 2);
        var b3 = SampleArtifact(batchNumber: 3);

        // Simulate legacy PWIT-only entry for batch 1 before PWI2 existed.
        var legacyKey = new byte[4 + 4 + 8];
        "PWIT"u8.CopyTo(legacyKey);
        BinaryPrimitives.WriteUInt32LittleEndian(legacyKey.AsSpan(4, 4), b1.ChainId);
        BinaryPrimitives.WriteUInt64LittleEndian(legacyKey.AsSpan(8, 8), b1.BatchNumber);
        inner.Put(legacyKey, ProofWitnessArtifactSerializer.Encode(b1));

        // Commit batches 2 and 3 normally (writes PWIT + PWI2).
        await store.CommitAsync(b2);
        await store.CommitAsync(b3);

        counting.ResetCounters();
        var all = new List<ulong>();
        await foreach (var item in store.EnumerateCommittedFromAsync(b1.ChainId, 1))
            all.Add(item.BatchNumber);
        CollectionAssert.AreEqual(new ulong[] { 1, 2, 3 }, all);
        Assert.AreEqual(1, counting.EnumeratePrefixCalls, "legacy backfill scans PWIT once");
        Assert.AreEqual(1, counting.EnumerateRangeCalls);

        counting.ResetCounters();
        var tail = new List<ulong>();
        await foreach (var item in store.EnumerateCommittedFromAsync(b1.ChainId, 3))
            tail.Add(item.BatchNumber);
        CollectionAssert.AreEqual(new ulong[] { 3 }, tail);
        Assert.AreEqual(0, counting.EnumeratePrefixCalls, "subsequent queries must seek via EnumerateRange only");
        Assert.AreEqual(1, counting.EnumerateRangeCalls);
    }

    private sealed class RangeCountingStore(InMemoryKeyValueStore inner) : IAtomicL2KeyValueStore
    {
        public int EnumeratePrefixCalls { get; private set; }
        public int EnumerateRangeCalls { get; private set; }
        public void ResetCounters() { EnumeratePrefixCalls = 0; EnumerateRangeCalls = 0; }
        public long Count => inner.Count;
        public bool Contains(ReadOnlySpan<byte> key) => inner.Contains(key);
        public byte[]? Get(ReadOnlySpan<byte> key) => inner.Get(key);
        public void Put(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => inner.Put(key, value);
        public bool TryPut(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => inner.TryPut(key, value);
        public bool CompareExchange(ReadOnlySpan<byte> key, ReadOnlySpan<byte> expectedValue, ReadOnlySpan<byte> newValue)
            => inner.CompareExchange(key, expectedValue, newValue);
        public bool CompareExchangeBatch(
            IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? ExpectedValue)> conditions,
            IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? Value)> mutations)
            => inner.CompareExchangeBatch(conditions, mutations);
        public bool CompareExchangeAll(
            IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> expected,
            IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> replacement)
            => inner.CompareExchangeAll(expected, replacement);
        public void ReplaceAll(IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> entries)
            => inner.ReplaceAll(entries);
        public bool Delete(ReadOnlySpan<byte> key) => inner.Delete(key);
        public IEnumerable<(byte[] Key, byte[] Value)> EnumeratePrefix(ReadOnlySpan<byte> prefix)
        {
            EnumeratePrefixCalls++;
            return inner.EnumeratePrefix(prefix);
        }
        public IEnumerable<(byte[] Key, byte[] Value)> EnumerateRange(
            ReadOnlySpan<byte> startInclusive,
            ReadOnlySpan<byte> endExclusive)
        {
            EnumerateRangeCalls++;
            return inner.EnumerateRange(startInclusive, endExclusive);
        }
        public void Dispose() { }
    }
}
