using System.IO;
using Neo.L2.Batch;
using Neo.L2.Persistence;
using Neo.Plugins.L2Rpc;

namespace Neo.Plugins.L2Settlement.UnitTests;

public sealed partial class UT_CanonicalSettlementPipeline
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task RollbackValidation_IncompleteArchivePreservesStateAndCanBeRepaired(
        bool withProjection, bool corruptHashList)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await SeedCheckpointAsync(store);
        await store.CommitAsync(await MakeSuccessorAsync(8, MessageType.Deposit));
        var first = (await store.GetAsync(ChainId, 1))!;
        var checkpoint = await store.QuarantineRevertedTailAsync(ChainId, 1, first.ContentHash);
        var damaged = corruptHashList
            ? backend.EnumeratePrefix("PWRD"u8).Single()
            : backend.EnumeratePrefix("PWQA"u8).Single(pair =>
                ProofWitnessArtifactSerializer.Decode(pair.Value).BatchNumber == 2);
        if (corruptHashList) backend.Put(damaged.Key, [0xff]);
        else backend.Delete(damaged.Key);

        var executor = new TestExecutor(SafeSemantic, currentStateRoot: checkpoint.ExpectedCurrentStateRoot);
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        var before = new DepositStatus(0, 8, true, 2);
        rpc.RecordDeposit(before);
        using var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient(),
            finalizedBatchSinks: withProjection ? [rpc] : null);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.GetLatestDurableCheckpointAsync().AsTask());
        Assert.AreEqual(0, executor.RollbackCount);
        Assert.AreEqual(checkpoint.ExpectedCurrentStateRoot, await executor.GetCurrentStateRootAsync());
        Assert.AreEqual(before, rpc.GetL1DepositStatus(0, 8));
        Assert.AreEqual(checkpoint, await store.GetSettlementRollbackAsync(ChainId));

        backend.Put(damaged.Key, damaged.Value);
        Assert.IsNull(await pipeline.GetLatestDurableCheckpointAsync());
        Assert.AreEqual(1, executor.RollbackCount);
        Assert.AreEqual(checkpoint.TargetStateRoot, await executor.GetCurrentStateRootAsync());
        Assert.IsNull(await store.GetSettlementRollbackAsync(ChainId));
        if (withProjection) Assert.IsNull(rpc.GetL1DepositStatus(0, 8));
    }

    [TestMethod]
    [DataRow(1, false)]
    [DataRow(2, false)]
    [DataRow(1, true)]
    [DataRow(2, true)]
    public async Task RollbackValidation_RejectsDuplicateSlotOrBlockGapAcrossEntireBranch(
        int firstReverted, bool blockGap)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using (var writer = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient()))
        {
            await writer.PersistAsync(BuildBatch(1, firstBlock: blockGap ? 8UL : 10UL));
        }
        await store.CommitAsync(await MakeSuccessorAsync(blockGap ? 8UL : 7UL, MessageType.Deposit));
        var start = (await store.GetAsync(ChainId, (ulong)firstReverted))!;
        var checkpoint = await store.QuarantineRevertedTailAsync(ChainId, start.BatchNumber, start.ContentHash);
        var executor = new TestExecutor(SafeSemantic, currentStateRoot: checkpoint.ExpectedCurrentStateRoot);
        using var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.GetLatestDurableCheckpointAsync().AsTask());
        Assert.AreEqual(0, executor.RollbackCount);
        Assert.AreEqual(checkpoint, await store.GetSettlementRollbackAsync(ChainId));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RollbackValidation_InvalidRetainedHistoryCannotRetractDeposits(bool missingPrefix)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        if (!missingPrefix) await SeedCheckpointAsync(store);
        await store.CommitAsync(await MakeSuccessorAsync(7, MessageType.Deposit));
        using (var alternate = new KeyValueProofWitnessStore(new InMemoryKeyValueStore(), ownsStore: true))
        using (var writer = CreateZkPipeline(alternate, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient()))
        {
            for (ulong i = 1; i <= 3; i++) await writer.PersistAsync(BuildBatch(i));
            await store.CommitAsync((await alternate.GetAsync(ChainId, 3))!);
        }
        var tail = (await store.GetAsync(ChainId, 3))!;
        var checkpoint = await store.QuarantineRevertedTailAsync(ChainId, 3, tail.ContentHash);
        var executor = new TestExecutor(SafeSemantic, currentStateRoot: checkpoint.ExpectedCurrentStateRoot);
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        var before = new DepositStatus(0, 9, true, 3);
        rpc.RecordDeposit(before);
        using var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient(), finalizedBatchSinks: [rpc]);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.GetLatestDurableCheckpointAsync().AsTask());
        Assert.AreEqual(0, executor.RollbackCount);
        Assert.AreEqual(before, rpc.GetL1DepositStatus(0, 9));
        Assert.AreEqual(checkpoint, await store.GetSettlementRollbackAsync(ChainId));
    }

    [TestMethod]
    public async Task RollbackValidation_SameNonceInIndependentFamiliesRestoresRetainedPrefix()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await SeedCheckpointAsync(store);
        var tail = await MakeSuccessorAsync(7, MessageType.Call);
        await store.CommitAsync(tail);
        var rollback = await store.QuarantineRevertedTailAsync(ChainId, 2, tail.ContentHash);
        var executor = new TestExecutor(SafeSemantic, currentStateRoot: rollback.ExpectedCurrentStateRoot);
        using var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());

        Assert.AreEqual(1UL, (await pipeline.GetLatestDurableCheckpointAsync())!.BatchNumber);
        Assert.AreEqual(MessageType.Deposit, (await pipeline.GetDurableL1MessagesAsync()).Single().MessageType);
        Assert.AreEqual(1, executor.RollbackCount);
        Assert.IsNull(await store.GetSettlementRollbackAsync(ChainId));
    }

    [TestMethod]
    [DataRow("PWRD")]
    [DataRow("PWQA")]
    [DataRow("PWI")]
    public async Task RollbackValidation_ChangeDuringStateRestoreStopsBeforeRpcAndPreservesCheckpoint(string family)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await SeedCheckpointAsync(store);
        await store.CommitAsync(await MakeSuccessorAsync(8, MessageType.Deposit));
        var first = (await store.GetAsync(ChainId, 1))!;
        var checkpoint = await store.QuarantineRevertedTailAsync(ChainId, 1, first.ContentHash);
        var pair = backend.EnumeratePrefix(System.Text.Encoding.ASCII.GetBytes(family)).First();
        var executor = new TestExecutor(SafeSemantic, currentStateRoot: checkpoint.ExpectedCurrentStateRoot);
        executor.AfterRollback = () => backend.Put(pair.Key, pair.Value);
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        var before = new DepositStatus(0, 8, true, 2);
        rpc.RecordDeposit(before);
        using var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient(), finalizedBatchSinks: [rpc]);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => pipeline.GetLatestDurableCheckpointAsync().AsTask());
        Assert.AreEqual(1, executor.RollbackCount);
        Assert.AreEqual(checkpoint, await store.GetSettlementRollbackAsync(ChainId));
        Assert.AreEqual(before, rpc.GetL1DepositStatus(0, 8));
        executor.AfterRollback = null;
        Assert.IsNull(await pipeline.GetLatestDurableCheckpointAsync());
        Assert.IsNull(await store.GetSettlementRollbackAsync(ChainId));
        Assert.IsNull(rpc.GetL1DepositStatus(0, 8));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RollbackValidation_RechecksPendingMarkerAndCancellationBeforeStateRepair(bool cancel)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await SeedCheckpointAsync(store);
        var first = (await store.GetAsync(ChainId, 1))!;
        var rollback = await store.QuarantineRevertedTailAsync(ChainId, 1, first.ContentHash);
        using var observed = new InstrumentedWitnessStore(store);
        var executor = new TestExecutor(SafeSemantic, currentStateRoot: rollback.ExpectedCurrentStateRoot);
        using var pipeline = CreateZkPipeline(observed, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        using var cancellation = new CancellationTokenSource();
        observed.AfterHistoryRead = () =>
        {
            if (cancel) cancellation.Cancel();
            else store.CompleteSettlementRollbackAsync(rollback).GetAwaiter().GetResult();
        };
        Task Recover() => pipeline.GetLatestDurableCheckpointAsync(cancellation.Token).AsTask();
        if (cancel) await Assert.ThrowsExactlyAsync<OperationCanceledException>(Recover);
        else await Assert.ThrowsExactlyAsync<InvalidOperationException>(Recover);
        Assert.AreEqual(0, executor.RollbackCount);
        Assert.AreEqual(rollback.ExpectedCurrentStateRoot, await executor.GetCurrentStateRootAsync());
        Assert.AreEqual(cancel, await store.GetSettlementRollbackAsync(ChainId) is not null);
    }

    [TestMethod]
    public async Task RollbackValidation_RestartRepairsLegacyRetainedIndexBeforeSamplingRevision()
    {
        var directory = Directory.CreateTempSubdirectory("n4-rollback-validation-");
        try
        {
            using (var database = new RocksDbKeyValueStore(directory.FullName))
            using (var store = new KeyValueProofWitnessStore(database))
            {
                await SeedCheckpointAsync(store);
                var tail = await MakeSuccessorAsync(8, MessageType.Deposit);
                await store.CommitAsync(tail);
                await store.QuarantineRevertedTailAsync(ChainId, 2, tail.ContentHash);
                database.Delete(database.EnumeratePrefix("PWI2"u8).Single().Key);
                database.Delete(database.EnumeratePrefix("PWIM"u8).Single().Key);
            }
            using var reopened = new RocksDbKeyValueStore(directory.FullName);
            using var recovered = new KeyValueProofWitnessStore(reopened);
            var executor = new TestExecutor(SafeSemantic, currentStateRoot: H(3));
            using var pipeline = CreateZkPipeline(recovered, executor, new ProductionDaWriter(),
                new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
            Assert.AreEqual(1UL, (await pipeline.GetLatestDurableCheckpointAsync())!.BatchNumber);
            Assert.AreEqual(1, executor.RollbackCount);
            Assert.IsNull(await recovered.GetSettlementRollbackAsync(ChainId));
            Assert.AreEqual(1, reopened.EnumeratePrefix("PWI2"u8).Count());
        }
        finally { directory.Delete(recursive: true); }
    }
}
