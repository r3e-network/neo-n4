using System.IO;
using System.Threading.Channels;
using Neo.L2.Persistence;
using Neo.Plugins.L2Rpc;

namespace Neo.Plugins.L2Settlement.UnitTests;

public sealed partial class UT_CanonicalSettlementPipeline
{
    [TestMethod]
    public async Task FinalityWatch_RewindsMultipleHeightsBeforeSubmittingTheSuccessor()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient();
        var executor = new TestExecutor(SafeSemantic);
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        using var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client, finalizedBatchSinks: [rpc]);
        for (ulong height = 1; height <= 3; height++)
        {
            await pipeline.PersistAsync(BuildBatch(height, nonce: height));
            await pipeline.ReconcileAsync();
            await pipeline.ReconcileAsync();
        }
        Assert.AreEqual(3UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        await pipeline.PersistAsync(BuildBatch(4, nonce: 4));
        client.SetStatus(ChainId, 3, BatchStatus.Reverted);
        client.SetStatus(ChainId, 2, BatchStatus.Reverted);
        await pipeline.ReconcileAsync();
        Assert.AreEqual(3, client.SubmitCount);
        Assert.AreEqual(1, executor.RollbackCount);
        Assert.AreEqual(1UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        Assert.AreEqual(1UL, rpc.GetLatestBatchNumber());
        Assert.IsNull(await store.GetAsync(ChainId, 2));
        Assert.IsNull(await store.GetAsync(ChainId, 4));
        Assert.AreEqual(1, rpc.DepositCount);
    }

    [TestMethod]
    public async Task FinalityWatch_UnchangedPrefixOnlyChecksTheLastReconciledHeight()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient();
        using var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client);
        for (ulong height = 1; height <= 8; height++)
        {
            await pipeline.PersistAsync(BuildBatch(height, nonce: height));
            await pipeline.ReconcileAsync();
            await pipeline.ReconcileAsync();
        }
        var reads = client.BatchStatusReadCount;
        var commitmentReads = client.CommitmentReadCount;
        var rootReads = client.CanonicalStateRootReadCount;
        await pipeline.ReconcileAsync();
        Assert.AreEqual(reads + 2, client.BatchStatusReadCount, "Split reads must bracket the one commitment lookup.");
        Assert.AreEqual(commitmentReads + 1, client.CommitmentReadCount);
        Assert.AreEqual(rootReads, client.CanonicalStateRootReadCount);
        Assert.AreEqual(8, client.SubmitCount);

        var tip = client.LastCommitment!;
        client.SetCommitment(tip with { DACommitment = H(0x88) });
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.ReconcileAsync());
        Assert.AreEqual(8UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        Assert.IsNotNull(await store.GetAsync(ChainId, 8));
    }

    [TestMethod]
    public async Task FinalityWatch_ReplacementSurvivesRevertedStatusUntilAccepted()
    {
        using var backend = new InMemoryKeyValueStore();
        var client = new RecordingSettlementClient();
        var replacement = BuildBatch(nonce: 8);
        using (var store = new KeyValueProofWitnessStore(backend))
        using (var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client))
        {
            await pipeline.PersistAsync(BuildBatch());
            await pipeline.ReconcileAsync();
            await pipeline.ReconcileAsync();
            client.SetStatus(ChainId, 1, BatchStatus.Reverted);
            client.CanonicalStateRoot = H(1);
            Assert.IsNull(await pipeline.GetLatestCheckpointAsync());
            await pipeline.PersistAsync(replacement);
        }
        using var reopened = new KeyValueProofWitnessStore(backend);
        using var restarted = CreateZkPipeline(reopened, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client);
        Assert.IsNotNull(await restarted.GetLatestCheckpointAsync());
        await restarted.PersistAsync(replacement);
        await restarted.ReconcileAsync();
        Assert.AreEqual(2, client.SubmitCount);
        client.SetStatus(ChainId, 1, BatchStatus.Reverted);
        client.CanonicalStateRoot = H(1);
        await restarted.ReconcileAsync();
        Assert.AreEqual(2, client.SubmitCount);
        Assert.IsNotNull(await reopened.GetAsync(ChainId, 1));
        client.SetStatus(ChainId, 1, BatchStatus.Finalized);
        client.CanonicalStateRoot = H(3);
        await restarted.ReconcileAsync();
        Assert.AreEqual(1UL, await reopened.GetFullyReconciledWatermarkAsync(ChainId));
    }
    [TestMethod]
    public async Task FinalityWatch_IdlePollRecoversFromReadFailuresAndStopsOnDispose()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var batcher = CreateTwoBlockBatcher();
        var clock = new WatchClock();
        var client = new RecordingSettlementClient();
        var executor = new TestExecutor(SafeSemantic);
        using (var settlement = new L2SettlementPlugin { ReconciliationClock = clock })
        {
            settlement.Wire(batcher, executor, new ProductionDaWriter(), store,
                new RecordingZkProver(SafeSemantic), client, ZkProfile());
            await clock.WaitForArmAsync();
            await settlement.EnqueueAsync(BuildBatch());
            await clock.WaitForArmAsync();
            Assert.AreEqual(1, client.SubmitCount);
            clock.Fire();
            await clock.WaitForArmAsync();
            Assert.AreEqual(1UL, await store.GetFullyReconciledWatermarkAsync(ChainId));

            client.SetStatus(ChainId, 1, BatchStatus.Unknown);
            clock.Fire();
            await clock.WaitForArmAsync();
            client.SetStatus(ChainId, 1, BatchStatus.Reverted);
            client.CanonicalStateRoot = H(0x55);
            clock.Fire();
            await clock.WaitForArmAsync();
            Assert.AreEqual(0, executor.RollbackCount);
            Assert.IsNotNull(await store.GetAsync(ChainId, 1));

            client.CanonicalStateRoot = H(1);
            clock.Fire();
            await clock.WaitForArmAsync();
            Assert.IsNull(await store.GetAsync(ChainId, 1));
            Assert.AreEqual(1, executor.RollbackCount);
            Assert.AreEqual(1, client.SubmitCount);
        }
        Assert.IsTrue(clock.Disposed);
        clock.Fire();
        Assert.AreEqual(1, clock.Created);
    }

    [TestMethod]
    public async Task FinalityWatch_RepeatedRevertsPreserveDistinctSubmissionManifests()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient();
        using var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client);
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            await pipeline.PersistAsync(BuildBatch());
            await pipeline.ReconcileAsync();
            var artifact = (await store.GetAsync(ChainId, 1))!;
            var manifest = (await store.GetProofAsync(artifact.ContentHash))!;
            client.SetTransactionStatus(manifest.L1TransactionHash!, SettlementTransactionStatus.Confirmed);
            if (attempt == 1) await pipeline.ReconcileAsync();
            client.SetStatus(ChainId, 1, BatchStatus.Reverted);
            client.CanonicalStateRoot = H(1);
            await pipeline.ReconcileAsync();
            Assert.IsNull(await store.GetAsync(ChainId, 1));
            Assert.AreEqual(0UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
            Assert.AreEqual(attempt, client.SubmitCount);
        }
        Assert.AreEqual(1, backend.EnumeratePrefix("PWQA"u8).Count());
        Assert.AreEqual(2, backend.EnumeratePrefix("PWQP"u8).Count());
    }

    [TestMethod]
    public async Task FinalityWatch_RechecksCommitmentBeforeRetryingForcedConsumption()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient();
        var finalizer = new RecordingForcedInclusionFinalizer { FailNextConsume = true };
        using var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client, finalizer);
        await pipeline.PersistAsync(BuildForcedBatch());
        await pipeline.ReconcileAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => pipeline.ReconcileAsync());
        var original = client.LastCommitment!;
        client.SetCommitment(original with { DACommitment = H(0x88) });
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.ReconcileAsync());
        Assert.AreEqual(1, finalizer.ConsumeCount);
        Assert.AreEqual(0UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        client.SetCommitment(original);
        await pipeline.ReconcileAsync();
        Assert.AreEqual(2, finalizer.ConsumeCount);
    }

    private sealed class WatchClock : global::System.TimeProvider, ITimer
    {
        private readonly Channel<(TimeSpan Delay, TimeSpan Period)> _arms =
            Channel.CreateUnbounded<(TimeSpan, TimeSpan)>();
        private Action? _tick;
        public bool Disposed { get; private set; }
        public int Created { get; private set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Created++;
            _tick = () => callback(state);
            Change(dueTime, period);
            return this;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != Timeout.InfiniteTimeSpan) _arms.Writer.TryWrite((dueTime, period));
            return true;
        }

        public async Task WaitForArmAsync()
        {
            var arm = await _arms.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(TimeSpan.FromSeconds(15), arm.Delay);
            Assert.AreEqual(Timeout.InfiniteTimeSpan, arm.Period);
        }

        public void Fire() => _tick!();
        public void Dispose() => Disposed = true;
        public ValueTask DisposeAsync() { Dispose(); return default; }
    }
}
