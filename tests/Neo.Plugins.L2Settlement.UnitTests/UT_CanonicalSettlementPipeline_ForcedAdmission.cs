using System.IO;
using Neo.L2.Batch;
using Neo.L2.Persistence;
using Neo.L2.SoftSeal.TestSupport;
using Neo.L2.State;

namespace Neo.Plugins.L2Settlement.UnitTests;

public sealed partial class UT_CanonicalSettlementPipeline
{
    private static SealedBatch ForcedRange(ulong number, ulong start, int count = 1)
    {
        var block = number + 9;
        var builder = new BatchBuilder(ChainId, number, block, number == 1 ? H(1) : H(3))
            .AddBlock(block, 1_700_000_000);
        for (var i = 0; i < count; i++)
        {
            var tx = SampleSignedTransaction(checked((uint)(number * 100 + (ulong)i)));
            builder.AddForcedTransaction(checked(start + (ulong)i), TransactionHasher.Hash(tx), tx);
        }
        return builder.WithBlockContext(BuildBatch(number).BlockContext).SealArtifact();
    }

    [TestMethod]
    [DataRow(42, false)]
    [DataRow(43, false)]
    [DataRow(44, true)]
    [DataRow(43, true)]
    public async Task ForcedAdmission_RejectsReusedOrEarlierQueueRangeBeforeExecution(int start, bool restart)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var executor = new TestExecutor(SafeSemantic);
        var da = new ProductionDaWriter();
        var client = new RecordingSettlementClient();
        using var writer = CreateZkPipeline(store, executor, da, new RecordingZkProver(SafeSemantic), client);
        var first = ForcedRange(1, 43, 2);
        await writer.PersistAsync(first);
        await writer.PersistAsync(BuildBatch(2, nonce: 44));
        using var reopened = CreateZkPipeline(store, executor, da, new RecordingZkProver(SafeSemantic), client);
        var candidate = restart ? reopened : writer;
        await candidate.PersistAsync(first);
        var invalid = ForcedRange(3, (ulong)start, 2);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => candidate.PersistAsync(invalid).AsTask());
        Assert.AreEqual(2, executor.ApplyCount);
        Assert.AreEqual(2, da.PublishCount);
        Assert.IsNull(await store.GetAsync(ChainId, 3));
        await candidate.PersistAsync(ForcedRange(3, 45));
        Assert.AreEqual(3, executor.ApplyCount);
    }

    [TestMethod]
    public async Task ForcedAdmission_DaRejectsReusedNonceBeforeReplay()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var executor = new TestExecutor(SafeSemantic);
        using var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        await pipeline.PersistAsync(ForcedRange(1, 44));
        var da = new RecordingProductionDaWriter(DAMode.External, DAReceiptKind.ExternalPublication);
        var duplicate = await CreateForcedSuccessorAsync(da);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.RecoverFromDaAsync(
            duplicate.DAReceipt, new RecordingProductionDaReader(da)).AsTask());
        Assert.AreEqual(1, executor.ApplyCount);
        Assert.IsNull(await store.GetAsync(ChainId, 2));
    }

    private static async Task<ProofWitnessArtifactV1> CreateForcedSuccessorAsync(RecordingProductionDaWriter da)
    {
        using var alternate = new KeyValueProofWitnessStore(new InMemoryKeyValueStore(), ownsStore: true);
        using var writer = CreateZkPipeline(alternate, new TestExecutor(SafeSemantic), da,
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        await writer.PersistAsync(BuildBatch(1));
        await writer.PersistAsync(ForcedRange(2, 44));
        return (await alternate.GetAsync(ChainId, 2))!;
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ForcedAdmission_DamagedPrefixBlocksRecoveryAndRollback(bool rollback)
    {
        using var store = new KeyValueProofWitnessStore(new InMemoryKeyValueStore(), ownsStore: true);
        using var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        await pipeline.PersistAsync(ForcedRange(1, 44));
        var tail = await CreateForcedSuccessorAsync(
            new RecordingProductionDaWriter(DAMode.External, DAReceiptKind.ExternalPublication));
        await store.CommitAsync(tail);
        if (rollback) await store.QuarantineRevertedTailAsync(ChainId, 2, tail.ContentHash);
        var executor = new TestExecutor(SafeSemantic, currentStateRoot: H(3));
        using var reader = CreateZkPipeline(store, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => reader.GetLatestDurableCheckpointAsync().AsTask());
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => reader.GetLatestCheckpointAsync().AsTask());
        Assert.AreEqual(0, executor.RollbackCount);
        if (rollback) Assert.IsNotNull(await store.GetSettlementRollbackAsync(ChainId));
        else await Assert.ThrowsExactlyAsync<InvalidDataException>(() => reader.GetCheckpointForStatusAsync().AsTask());
    }

    [TestMethod]
    public async Task ForcedAdmission_RollbackMakesOnlyArchivedRangeAvailableAgain()
    {
        using var store = new KeyValueProofWitnessStore(new InMemoryKeyValueStore(), ownsStore: true);
        using var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        await pipeline.PersistAsync(ForcedRange(1, 43));
        var second = ForcedRange(2, 44);
        await pipeline.PersistAsync(second);
        var tail = (await store.GetAsync(ChainId, 2))!;
        await store.QuarantineRevertedTailAsync(ChainId, 2, tail.ContentHash);
        Assert.AreEqual(1UL, (await pipeline.GetLatestDurableCheckpointAsync())!.BatchNumber);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.PersistAsync(ForcedRange(2, 43)).AsTask());
        await pipeline.PersistAsync(second);
        Assert.AreEqual(tail.ContentHash, (await store.GetAsync(ChainId, 2))!.ContentHash);
    }
}
