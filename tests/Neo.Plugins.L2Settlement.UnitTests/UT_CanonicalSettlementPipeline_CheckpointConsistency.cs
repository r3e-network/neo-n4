using System.IO;
using Neo.L2.Messaging;
using Neo.L2.Persistence;
using Neo.Plugins.L2Rpc;

namespace Neo.Plugins.L2Settlement.UnitTests;

public sealed partial class UT_CanonicalSettlementPipeline
{
    private static async Task SeedCheckpointAsync(KeyValueProofWitnessStore store, MessageType kind = MessageType.Deposit)
    {
        using var writer = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        await writer.PersistAsync(BuildBatch(messageType: kind));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CheckpointConsistency_RestoresOnlyStableTipAndDeposits(bool online)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await SeedCheckpointAsync(store);
        var next = await MakeSuccessorAsync(8, MessageType.Deposit);
        using var observed = new InstrumentedWitnessStore(store) { ReportRevision = true };
        var client = new RecordingSettlementClient();
        var executor = new DurabilityCheckingExecutor(observed);
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        using var pipeline = CreateZkPipeline(observed, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client, finalizedBatchSinks: [rpc]);
        void Append()
        {
            observed.AfterHistoryRead = client.AfterCanonicalRootRead = null;
            store.CommitAsync(next).GetAwaiter().GetResult();
        }
        if (online) client.AfterCanonicalRootRead = Append;
        else observed.AfterHistoryRead = Append;

        var tip = online ? await pipeline.GetLatestCheckpointAsync() : await pipeline.GetLatestDurableCheckpointAsync();
        Assert.AreEqual(2UL, tip!.BatchNumber);
        Assert.AreEqual(1, executor.StateCommitCount);
        Assert.AreEqual(next.ContentHash, executor.LastCommittedContentHash);
        Assert.AreEqual(new DepositStatus(0, 8, true, 2), rpc.GetL1DepositStatus(0, 8));
        Assert.AreEqual(2, observed.HistoryReads);
        Assert.AreEqual(2UL, (await pipeline.GetCheckpointForStatusAsync())!.BatchNumber);
        Assert.AreEqual(2, observed.HistoryReads);
    }

    [TestMethod]
    public async Task CheckpointConsistency_RetriesWithFreshMessageList()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await SeedCheckpointAsync(store);
        var next = await MakeSuccessorAsync(8, MessageType.Deposit);
        using var observed = new InstrumentedWitnessStore(store) { ReportRevision = true };
        using var pipeline = CreateZkPipeline(observed, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        observed.AfterHistoryRead = () =>
        {
            observed.AfterHistoryRead = null;
            store.CommitAsync(next).GetAwaiter().GetResult();
        };
        var messages = await pipeline.GetDurableL1MessagesAsync();
        CollectionAssert.AreEqual(new ulong[] { 7, 8 }, messages.Select(m => m.Nonce).ToArray());
    }

    [TestMethod]
    public async Task CheckpointConsistency_BatcherDiscardsCallsFromRemovedBranch()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await SeedCheckpointAsync(store, MessageType.Call);
        await store.CommitAsync(await MakeSuccessorAsync(8, MessageType.Call));
        var tail = (await store.GetAsync(ChainId, 2))!;
        using var observed = new InstrumentedWitnessStore(store) { ReportRevision = true };
        observed.AfterHistoryRead = () =>
        {
            observed.AfterHistoryRead = null;
            var rollback = store.QuarantineRevertedTailAsync(ChainId, 2, tail.ContentHash).GetAwaiter().GetResult();
            store.CompleteSettlementRollbackAsync(rollback).GetAwaiter().GetResult();
        };
        using var batcher = CreateTwoBlockBatcher();
        using var router = new InMemoryMessageRouter();
        using var settlement = new L2SettlementPlugin(new L2SettlementSettings { Enabled = false });
        settlement.Wire(batcher, new TestExecutor(SafeSemantic), new ProductionDaWriter(), observed,
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient(), ZkProfile(),
            messageRouter: router, l1FinalizedHeight: () => 900, sequencerCommitteeHash: () => H(2));
        Assert.AreEqual(1UL, batcher.LastAcknowledgedBatchNumber);
        Assert.AreEqual(1, router.Inbox.ConsumedCount);
        Assert.AreEqual(2, observed.HistoryReads);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CheckpointConsistency_RejectsPendingRollbackEvenWithoutRevision(bool versioned)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await SeedCheckpointAsync(store);
        var first = (await store.GetAsync(ChainId, 1))!;
        using var observed = new InstrumentedWitnessStore(store) { ReportRevision = versioned };
        var executor = new DurabilityCheckingExecutor(observed);
        using var pipeline = CreateZkPipeline(observed, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        observed.AfterHistoryRead = () =>
        {
            observed.AfterHistoryRead = null;
            store.QuarantineRevertedTailAsync(ChainId, 1, first.ContentHash).GetAwaiter().GetResult();
        };
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => pipeline.GetLatestDurableCheckpointAsync().AsTask());
        Assert.AreEqual(0, executor.StateCommitCount);
        Assert.IsNotNull(await store.GetSettlementRollbackAsync(ChainId));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CheckpointConsistency_BoundsRetriesBeforeAnyStateCommit(bool online)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await SeedCheckpointAsync(store);
        var pair = backend.EnumeratePrefix("PWIT"u8).Single();
        using var observed = new InstrumentedWitnessStore(store) { ReportRevision = true };
        var executor = new DurabilityCheckingExecutor(observed);
        using var pipeline = CreateZkPipeline(observed, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        observed.AfterHistoryRead = () =>
        {
            if (observed.HistoryReads > 8) Assert.Fail("Unbounded history retry");
            backend.Put(pair.Key, pair.Value);
        };
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => online
            ? pipeline.GetLatestCheckpointAsync().AsTask() : pipeline.GetLatestDurableCheckpointAsync().AsTask());
        Assert.AreEqual(0, executor.StateCommitCount);
        Assert.AreEqual(8, observed.HistoryReads);
        observed.AfterHistoryRead = null;
        Assert.AreEqual(1UL, (await pipeline.GetLatestDurableCheckpointAsync())!.BatchNumber);
    }

    [TestMethod]
    public async Task CheckpointConsistency_CancellationAtEndOfScanPrecedesStateRepair()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await SeedCheckpointAsync(store);
        using var cancellation = new CancellationTokenSource();
        using var observed = new InstrumentedWitnessStore(store) { AfterHistoryRead = cancellation.Cancel };
        var executor = new DurabilityCheckingExecutor(observed);
        using var pipeline = CreateZkPipeline(observed, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => pipeline.GetLatestDurableCheckpointAsync(cancellation.Token).AsTask());
        Assert.AreEqual(0, executor.StateCommitCount);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CheckpointConsistency_DetectsChangeDuringRepairBeforePublishingDeposits(bool online)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await SeedCheckpointAsync(store);
        var next = await MakeSuccessorAsync(8, MessageType.Deposit);
        using var observed = new InstrumentedWitnessStore(store) { ReportRevision = true };
        var executor = new DurabilityCheckingExecutor(observed);
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        using var pipeline = CreateZkPipeline(observed, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient(), finalizedBatchSinks: [rpc]);
        observed.AfterArtifactRead = _ =>
        {
            observed.AfterArtifactRead = null;
            store.CommitAsync(next).GetAwaiter().GetResult();
        };
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => online
            ? pipeline.GetLatestCheckpointAsync().AsTask() : pipeline.GetLatestDurableCheckpointAsync().AsTask());
        Assert.AreEqual(1, executor.StateCommitCount);
        Assert.IsNull(rpc.GetL1DepositStatus(0, 7));
        Assert.AreEqual(2UL, (await pipeline.GetLatestDurableCheckpointAsync())!.BatchNumber);
        Assert.AreEqual(new DepositStatus(0, 8, true, 2), rpc.GetL1DepositStatus(0, 8));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CheckpointConsistency_DepositProjectionFollowsExternalAppend(bool versioned)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await SeedCheckpointAsync(store);
        using var observed = new InstrumentedWitnessStore(store) { ReportRevision = versioned };
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        var projection = new CheckpointProjection();
        using var pipeline = CreateZkPipeline(observed, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient(), finalizedBatchSinks: [rpc, projection]);
        Assert.AreEqual(1UL, (await pipeline.GetLatestDurableCheckpointAsync())!.BatchNumber);
        Assert.AreEqual(1UL, (await pipeline.GetLatestCheckpointAsync())!.BatchNumber);
        Assert.AreEqual(versioned ? 1 : 2, projection.DepositWrites);

        await store.CommitAsync(await MakeSuccessorAsync(8, MessageType.Deposit));
        Assert.AreEqual(2UL, (await pipeline.GetLatestDurableCheckpointAsync())!.BatchNumber);
        Assert.AreEqual(new DepositStatus(0, 8, true, 2), rpc.GetL1DepositStatus(0, 8));
    }

    [TestMethod]
    public async Task CheckpointConsistency_StopsBetweenDepositProjectionsAndAllowsRepair()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await SeedCheckpointAsync(store);
        var next = await MakeSuccessorAsync(8, MessageType.Deposit);
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        var projection = new CheckpointProjection();
        projection.AfterWrite = () =>
        {
            projection.AfterWrite = null;
            store.CommitAsync(next).GetAwaiter().GetResult();
        };
        using var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient(), finalizedBatchSinks: [projection, rpc]);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => pipeline.GetLatestDurableCheckpointAsync().AsTask());
        Assert.IsNull(rpc.GetL1DepositStatus(0, 7));
        Assert.AreEqual(2UL, (await pipeline.GetLatestDurableCheckpointAsync())!.BatchNumber);
        Assert.AreEqual(new DepositStatus(0, 7, true, 1), rpc.GetL1DepositStatus(0, 7));
        Assert.AreEqual(new DepositStatus(0, 8, true, 2), rpc.GetL1DepositStatus(0, 8));
    }

    [TestMethod]
    public async Task CheckpointConsistency_RereadsIdentityBeforeMarkingFinalized()
    {
        var (artifact, writer, client) = await CreateRecoverySourceAsync(BatchStatus.Finalized);
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await store.CommitAsync(artifact);
        await store.PutProofAsync(BuildManifest(artifact));
        var pair = backend.EnumeratePrefix("PWIT"u8).Single();
        using var observed = new InstrumentedWitnessStore(store) { ReportRevision = true };
        var sink = new RecordingFinalizedBatchSink();
        using var pipeline = CreateZkPipeline(observed, new TestExecutor(SafeSemantic), writer,
            new RecordingZkProver(SafeSemantic), client, finalizedBatchSinks: [sink]);
        observed.AfterArtifactRead = _ => backend.Put(pair.Key, pair.Value);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => pipeline.GetLatestCheckpointAsync().AsTask());
        Assert.IsFalse((await store.GetProofAsync(artifact.ContentHash))!.SettlementFinalized);
        Assert.IsEmpty(sink.Commitments);
        observed.AfterArtifactRead = null;
        Assert.AreEqual(1UL, (await pipeline.GetLatestCheckpointAsync())!.BatchNumber);
        Assert.HasCount(1, sink.Commitments);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CheckpointConsistency_ColdProbeChecksRollbackBeforeAndAfterTraversal(bool pendingAtStart)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await SeedCheckpointAsync(store);
        var first = (await store.GetAsync(ChainId, 1))!;
        using var observed = new InstrumentedWitnessStore(store);
        using var pipeline = CreateZkPipeline(observed, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        void BeginRollback() =>
            store.QuarantineRevertedTailAsync(ChainId, 1, first.ContentHash).GetAwaiter().GetResult();
        if (pendingAtStart) BeginRollback();
        else observed.AfterHistoryRead = BeginRollback;

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => pipeline.GetCheckpointForStatusAsync().AsTask());
        Assert.AreEqual(pendingAtStart ? 0 : 1, observed.HistoryReads);
    }

    [TestMethod]
    public async Task CheckpointConsistency_RocksDbReplacementDiscardsOldTipAndRepairsOrderedIndex()
    {
        var folder = Directory.CreateTempSubdirectory("n4-checkpoint-replacement-");
        try
        {
            using var backend = new RocksDbKeyValueStore(folder.FullName);
            using var store = new KeyValueProofWitnessStore(backend);
            await SeedCheckpointAsync(store);
            var pair = backend.EnumeratePrefix("PWIT"u8).Single();
            await store.CommitAsync(await MakeSuccessorAsync(8, MessageType.Deposit));
            using var observed = new InstrumentedWitnessStore(store) { ReportRevision = true };
            var executor = new DurabilityCheckingExecutor(observed);
            using var pipeline = CreateZkPipeline(observed, executor, new ProductionDaWriter(),
                new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
            observed.AfterHistoryRead = () =>
            {
                observed.AfterHistoryRead = null;
                backend.ReplaceAll([(pair.Key, pair.Value)]);
            };

            var restored = await pipeline.RestoreBatcherAsync(true, CancellationToken.None);
            Assert.AreEqual(1UL, restored.Checkpoint!.BatchNumber);
            Assert.AreEqual(7UL, restored.Messages.Single().Nonce);
            Assert.AreEqual(1, executor.StateCommitCount);
            Assert.AreEqual((await store.GetAsync(ChainId, 1))!.ContentHash, executor.LastCommittedContentHash);
            Assert.AreEqual(1, backend.EnumeratePrefix("PWI2"u8).Count());
            Assert.AreEqual(1UL, (await pipeline.GetCheckpointForStatusAsync())!.BatchNumber);
        }
        finally { folder.Delete(recursive: true); }
    }

    private sealed class CheckpointProjection : ISettlementProjection
    {
        public int DepositWrites { get; private set; }
        public Action? AfterWrite { get; set; }

        public void RecordCommittedDeposits(uint chainId, IReadOnlyList<(ulong Nonce, ulong BatchNumber)> deposits)
        {
            DepositWrites++;
            AfterWrite?.Invoke();
        }

        public void RevertBatches(uint chainId, ulong firstBatchNumber, ulong lastBatchNumber,
            IReadOnlyList<FinalizedMessageProof> messages, IReadOnlyList<FinalizedWithdrawalProof> withdrawals)
            => throw new NotSupportedException();

        public ValueTask PublishFinalizedBatchAsync(
            L2BatchCommitment commitment, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}
