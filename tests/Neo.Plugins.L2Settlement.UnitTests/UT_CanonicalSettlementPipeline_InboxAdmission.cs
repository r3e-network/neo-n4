using System.IO;
using Neo.L2.Batch;
using Neo.L2.Persistence;
using Neo.L2.SoftSeal.TestSupport;
using Neo.L2.State;

namespace Neo.Plugins.L2Settlement.UnitTests;

public sealed partial class UT_CanonicalSettlementPipeline
{
    [TestMethod]
    [DataRow(MessageType.Call, false)]
    [DataRow(MessageType.Deposit, false)]
    [DataRow(MessageType.Call, true)]
    [DataRow(MessageType.Deposit, true)]
    public async Task InboxAdmission_DuplicateAcrossBatchesFailsBeforeExecutionOrPublication(
        MessageType kind, bool changePayload)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var executor = new TestExecutor(SafeSemantic);
        var writer = new ProductionDaWriter();
        using var pipeline = CreateZkPipeline(store, executor, writer, new RecordingZkProver(SafeSemantic),
            new RecordingSettlementClient());
        var first = BuildBatch(1, nonce: ulong.MaxValue, messageType: kind);
        await pipeline.PersistAsync(first);
        var second = BuildBatch(2, nonce: ulong.MaxValue,
            messageType: kind == MessageType.Call ? MessageType.Deposit : MessageType.Call);
        await pipeline.PersistAsync(second);
        await pipeline.PersistAsync(second);
        var duplicate = BuildBatch(3, nonce: ulong.MaxValue, messageType: kind);
        if (changePayload)
        {
            var altered = duplicate.L1Messages.Single() with { Payload = new byte[] { 0x77 } };
            altered = altered with { MessageHash = MessageHasher.HashMessage(altered) };
            duplicate = new SealedBatch(ChainId, 3, 12, 12, H(3), duplicate.Transactions, [altered], duplicate.BlockContext);
        }
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.PersistAsync(duplicate).AsTask());
        Assert.AreEqual(2, executor.ApplyCount);
        Assert.AreEqual(2, writer.PublishCount);
        Assert.IsNull(await store.GetAsync(ChainId, 3));
        await pipeline.PersistAsync(BuildBatch(3, nonce: 64, messageType: kind));
        Assert.AreEqual(3, executor.ApplyCount);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InboxAdmission_ReopenedAndExternalHistoriesCannotReuseSlots(bool versioned)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var other = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        await other.PersistAsync(BuildBatch(1, nonce: 63));
        using var observed = new InstrumentedWitnessStore(store) { ReportRevision = versioned };
        var executor = new TestExecutor(SafeSemantic);
        using var pipeline = CreateZkPipeline(observed, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => pipeline.PersistAsync(BuildBatch(2, nonce: 63)).AsTask());
        await other.PersistAsync(BuildBatch(2, nonce: 64));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => pipeline.PersistAsync(BuildBatch(3, nonce: 64)).AsTask());
        Assert.AreEqual(0, executor.ApplyCount);
        Assert.IsNull(await store.GetAsync(ChainId, 3));
    }

    [TestMethod]
    public async Task InboxAdmission_DaRecoveryRejectsEarlierSlotBeforeReplay()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var executor = new TestExecutor(SafeSemantic);
        using var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        await pipeline.PersistAsync(BuildBatch(1, nonce: 7));
        var da = new RecordingProductionDaWriter(DAMode.External, DAReceiptKind.ExternalPublication);
        var candidate = await MakeSuccessorAsync(7, MessageType.Deposit, da);
        var reader = new RecordingProductionDaReader(da);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => pipeline.RecoverFromDaAsync(candidate.DAReceipt, reader).AsTask());
        Assert.AreEqual(1, executor.ApplyCount);
        Assert.IsNull(await store.GetAsync(ChainId, 2));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InboxAdmission_MalformedMessageNeverReachesExecutor(bool wrongTarget)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var executor = new TestExecutor(SafeSemantic);
        var writer = new ProductionDaWriter();
        using var pipeline = CreateZkPipeline(store, executor, writer, new RecordingZkProver(SafeSemantic),
            new RecordingSettlementClient());
        var original = BuildBatch();
        var message = original.L1Messages.Single() with { MessageHash = new UInt256() };
        if (wrongTarget)
        {
            message = message with { TargetChainId = ChainId + 1 };
            message = message with { MessageHash = MessageHasher.HashMessage(message) };
        }
        var candidate = new SealedBatch(ChainId, 1, 10, 10, H(1), original.Transactions, [message], original.BlockContext);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => pipeline.PersistAsync(candidate).AsTask());
        Assert.AreEqual(0, executor.ApplyCount);
        Assert.AreEqual(0, writer.PublishCount);
        Assert.IsNull(await store.GetAsync(ChainId, 1));
    }

    [TestMethod]
    public async Task InboxAdmission_ChangedPredecessorRevisionRejectsBeforeExecution()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var observed = new InstrumentedWitnessStore(store) { ReportRevision = true };
        var executor = new TestExecutor(SafeSemantic);
        using var pipeline = CreateZkPipeline(observed, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        await pipeline.PersistAsync(BuildBatch(1));
        var first = backend.EnumeratePrefix("PWIT"u8).Single();
        observed.AfterArtifactRead = number =>
        {
            if (number == 1) backend.Put(first.Key, first.Value);
        };
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => pipeline.PersistAsync(BuildBatch(2)).AsTask());
        Assert.AreEqual(1, executor.ApplyCount);
        Assert.IsNull(await store.GetAsync(ChainId, 2));
        observed.AfterArtifactRead = null;
        await pipeline.PersistAsync(BuildBatch(2));
        Assert.AreEqual(2, executor.ApplyCount);
    }

    [TestMethod]
    public async Task InboxAdmission_RevisionChangeDuringPublicationCannotCommitStaleArtifact()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var executor = new DurabilityCheckingExecutor(store);
        var writer = new ProductionDaWriter();
        using var pipeline = CreateZkPipeline(store, executor, writer, new RecordingZkProver(SafeSemantic),
            new RecordingSettlementClient());
        await pipeline.PersistAsync(BuildBatch(1));
        var first = backend.EnumeratePrefix("PWIT"u8).Single();
        writer.DuringPublish = () => backend.Put(first.Key, first.Value);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => pipeline.PersistAsync(BuildBatch(2)).AsTask());
        Assert.AreEqual(2, writer.PublishCount);
        Assert.AreEqual(1, executor.StateCommitCount);
        Assert.IsNull(await store.GetAsync(ChainId, 2));
        writer.DuringPublish = null;
        await pipeline.PersistAsync(BuildBatch(2));
        Assert.AreEqual(2, executor.StateCommitCount);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InboxAdmission_ExtendsVerifiedPrefixWithoutRescanningEveryAppend(bool disk)
    {
        var folder = Directory.CreateTempSubdirectory("neo-inbox-index-");
        try
        {
            using IL2KeyValueStore backend = disk ? new RocksDbKeyValueStore(folder.FullName) : new InMemoryKeyValueStore();
            using var store = new KeyValueProofWitnessStore(backend);
            var executor = new TestExecutor(SafeSemantic);
            using var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(),
                new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
            await pipeline.PersistAsync(BuildBatch(1));
            var genesisReads = executor.InitialRootReads;
            for (ulong n = 2; n <= 128; n++)
                await pipeline.PersistAsync(BuildBatch(n));
            Assert.AreEqual(genesisReads, executor.InitialRootReads);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(
                () => pipeline.PersistAsync(BuildBatch(129, nonce: 7)).AsTask());
            Assert.AreEqual(genesisReads, executor.InitialRootReads);
            Assert.AreEqual(128, executor.ApplyCount);
            Assert.IsNull(await store.GetAsync(ChainId, 129));
        }
        finally { folder.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task InboxAdmission_DuplicateImportedHistoryBlocksRetriesAndCheckpointReads()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var executor = new DurabilityCheckingExecutor(store);
        using var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        await pipeline.PersistAsync(BuildBatch(1));
        await store.CommitAsync(await MakeSuccessorAsync(7, MessageType.Deposit));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.GetLatestDurableCheckpointAsync().AsTask());
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.GetLatestCheckpointAsync().AsTask());
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.GetCheckpointForStatusAsync().AsTask());
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.PersistAsync(BuildBatch(2, nonce: 7)).AsTask());
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.PersistAsync(BuildBatch(3)).AsTask());
        Assert.AreEqual(1, executor.StateCommitCount);
        Assert.AreEqual(1, executor.ApplyCount);
    }

    [TestMethod]
    public async Task InboxAdmission_DaRecoveryAddsOnlyCommittedSlotsAndRetryKeepsOwnership()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var executor = new TestExecutor(SafeSemantic);
        var writer = new ProductionDaWriter();
        using var pipeline = CreateZkPipeline(store, executor, writer, new RecordingZkProver(SafeSemantic),
            new RecordingSettlementClient());
        await pipeline.PersistAsync(BuildBatch(1, nonce: 7));
        var da = new RecordingProductionDaWriter(DAMode.External, DAReceiptKind.ExternalPublication);
        var candidate = await MakeSuccessorAsync(64, MessageType.Call, da);
        var reader = new RecordingProductionDaReader(da);
        await pipeline.RecoverFromDaAsync(candidate.DAReceipt, reader);
        await pipeline.RecoverFromDaAsync(candidate.DAReceipt, reader);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            pipeline.PersistAsync(BuildBatch(3, nonce: 64, messageType: MessageType.Call)).AsTask());
        Assert.AreEqual(2, executor.ApplyCount);
        Assert.AreEqual(1, writer.PublishCount);
        await pipeline.PersistAsync(BuildBatch(3, nonce: 64, messageType: MessageType.Deposit));
        Assert.AreEqual(3, executor.ApplyCount);
        Assert.AreEqual(2, writer.PublishCount);
    }

    [TestMethod]
    public async Task InboxAdmission_PublicationFailureDoesNotReserveNextSlot()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var executor = new TestExecutor(SafeSemantic);
        var writer = new ProductionDaWriter();
        using var pipeline = CreateZkPipeline(store, executor, writer, new RecordingZkProver(SafeSemantic),
            new RecordingSettlementClient());
        await pipeline.PersistAsync(BuildBatch(1));
        writer.DuringPublish = () => throw new IOException("publication unavailable");
        await Assert.ThrowsExactlyAsync<IOException>(() => pipeline.PersistAsync(BuildBatch(2)).AsTask());
        Assert.IsNull(await store.GetAsync(ChainId, 2));
        writer.DuringPublish = null;
        await pipeline.PersistAsync(BuildBatch(2));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            pipeline.PersistAsync(BuildBatch(3, nonce: 8)).AsTask());
        Assert.AreEqual(3, executor.ApplyCount);
        Assert.AreEqual(3, writer.PublishCount);
    }

    // Create a valid artifact against a different first batch with the same
    // post-state root. Direct store import models history predating admission checks.
    private static async Task<ProofWitnessArtifactV1> MakeSuccessorAsync(
        ulong nonce, MessageType kind, RecordingProductionDaWriter? writer = null)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic),
            writer ?? new RecordingProductionDaWriter(DAMode.External, DAReceiptKind.ExternalPublication), new RecordingZkProver(SafeSemantic),
            new RecordingSettlementClient());
        await pipeline.PersistAsync(BuildBatch(1, nonce: nonce ^ 1, messageType: kind));
        await pipeline.PersistAsync(BuildBatch(2, nonce: nonce, messageType: kind));
        return (await store.GetAsync(ChainId, 2))!;
    }
}
