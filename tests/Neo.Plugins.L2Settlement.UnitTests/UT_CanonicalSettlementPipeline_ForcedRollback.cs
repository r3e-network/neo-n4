using Neo.L2.Batch;
using Neo.L2.ForcedInclusion;
using Neo.L2.Persistence;

namespace Neo.Plugins.L2Settlement.UnitTests;

public sealed partial class UT_CanonicalSettlementPipeline
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ForcedRollback_RecoversConsumedHeadAndResealsBeforeNextNonce(bool restart)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var consumed = new InMemoryKeyValueStore();
        var client = new RecordingSettlementClient();
        var executor = new TestExecutor(SafeSemantic);
        var finalizer = new RecordingForcedInclusionFinalizer();
        var clock = new WatchClock();
        var first = QueueEntry(0);
        using (var source = new InMemoryForcedInclusionSource(ChainId, consumed))
        using (var batcher = CreateTwoBlockBatcher())
        using (var settlement = new L2SettlementPlugin { ReconciliationClock = clock })
        {
            source.Enqueue(first);
            settlement.Wire(batcher, executor, new ProductionDaWriter(), store,
                new RecordingZkProver(SafeSemantic), client, ZkProfile(), finalizer, source,
                l1FinalizedHeight: () => 900, sequencerCommitteeHash: () => H(2));
            await clock.WaitForArmAsync();
            SealForced(batcher);
            await clock.WaitForArmAsync();
            await settlement.ReconcileAsync();
            Assert.AreEqual(1, finalizer.ConsumeCount);
            var context = (await store.GetAsync(ChainId, 1))!.ExecutionPayload.BlockContext;
            Assert.AreEqual(900U, context.L1FinalizedHeight);
            Assert.AreEqual(H(2), context.SequencerCommitteeHash);
            Assert.AreEqual(0, source.PendingCount);

            client.SetStatus(ChainId, 1, BatchStatus.Reverted);
            client.CanonicalStateRoot = H(1);
            if (restart)
            {
                executor.FailNextRollback = true;
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    async () => await settlement.GetLatestCheckpointAsync());
                Assert.IsNotNull(await store.GetSettlementRollbackAsync(ChainId));
            }
            else
            {
                await settlement.ReconcileAsync();
                Assert.AreEqual(first, (await source.DrainAsync(2)).Single());
                Assert.AreEqual(1UL, batcher.NextExpectedBlock);
            }
        }

        if (restart)
        {
            // An incomplete host configuration must not silently acknowledge
            // the interrupted rollback before the queue can be restored.
            using var missingQueue = new L2SettlementPlugin();
            using var incomplete = CreateTwoBlockBatcher();
            var previousRollbacks = executor.RollbackCount;
            Assert.ThrowsExactly<InvalidOperationException>(() => missingQueue.Wire(
                incomplete, executor, new ProductionDaWriter(), store,
                new RecordingZkProver(SafeSemantic), client, ZkProfile()));
            Assert.AreEqual(previousRollbacks, executor.RollbackCount);
            Assert.IsNotNull(await store.GetSettlementRollbackAsync(ChainId));
        }

        var reads = client.BatchStatusReadCount;
        using var reopened = new InMemoryForcedInclusionSource(ChainId, consumed);
        using var restarted = CreateTwoBlockBatcher();
        using var recovered = new L2SettlementPlugin { ReconciliationClock = new WatchClock() };
        recovered.Wire(restarted, executor, new ProductionDaWriter(), store,
            new RecordingZkProver(SafeSemantic), client, ZkProfile(), finalizer, reopened,
            l1FinalizedHeight: () => 900, sequencerCommitteeHash: () => H(2));
        Assert.AreEqual(reads, client.BatchStatusReadCount);
        Assert.IsNull(await store.GetSettlementRollbackAsync(ChainId));
        reopened.Enqueue(QueueEntry(1));
        CollectionAssert.AreEqual(new ulong[] { 0, 1 },
            (await reopened.DrainAsync(2)).Select(entry => entry.Nonce).ToArray());
        SealForced(restarted);
        await recovered.ReconcileAsync();
        await recovered.ReconcileAsync();
        Assert.AreEqual(2, finalizer.ConsumeCount);
        CollectionAssert.AreEqual(new ulong[] { 0, 1 }, finalizer.LastProofs.Select(p => p.Nonce).ToArray());
        Assert.AreEqual(first.TxHash, finalizer.LastProofs[0].TxHash);
        Assert.AreEqual(2, client.SubmitCount);
        Assert.AreEqual(0, reopened.PendingCount);
        reopened.Enqueue(QueueEntry(2));
        restarted.ProcessCommittedBlock(3, 102, 860833102, []);
        Assert.AreEqual(1, restarted.OpenBatchForcedInclusionCount);
    }

    [TestMethod]
    public async Task ForcedRollback_SourceAcknowledgmentSurvivesFailureBeforeManifestUpdate()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var failing = new InstrumentedWitnessStore(store) { FailNextForcedMark = true };
        var client = new RecordingSettlementClient();
        var finalizer = new RecordingForcedInclusionFinalizer();
        var clock = new WatchClock();
        var folder = Directory.CreateTempSubdirectory("neo-n4-forced-ack-");
        try
        {
            using (var consumed = new RocksDbKeyValueStore(folder.FullName))
            using (var source = new InMemoryForcedInclusionSource(ChainId, consumed))
            using (var batcher = CreateTwoBlockBatcher())
            using (var settlement = new L2SettlementPlugin { ReconciliationClock = clock })
            {
                source.Enqueue(QueueEntry(0));
                settlement.Wire(batcher, new TestExecutor(SafeSemantic), new ProductionDaWriter(), failing,
                    new RecordingZkProver(SafeSemantic), client, ZkProfile(), finalizer, source,
                    l1FinalizedHeight: () => 900, sequencerCommitteeHash: () => H(2));
                await clock.WaitForArmAsync();
                SealForced(batcher);
                await clock.WaitForArmAsync();
                Assert.AreEqual(1, source.PendingCount);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => settlement.ReconcileAsync());
                Assert.AreEqual(0, source.PendingCount);
                var artifact = (await store.GetAsync(ChainId, 1))!;
                Assert.IsFalse((await store.GetProofAsync(artifact.ContentHash))!.ForcedInclusionFinalized);
            }
            using var reopened = new RocksDbKeyValueStore(folder.FullName);
            using var queue = new InMemoryForcedInclusionSource(ChainId, reopened);
            using var recoveredBatcher = CreateTwoBlockBatcher();
            var retryClock = new WatchClock();
            using var recovered = new L2SettlementPlugin { ReconciliationClock = retryClock };
            recovered.Wire(recoveredBatcher, new TestExecutor(SafeSemantic), new ProductionDaWriter(), store,
                new RecordingZkProver(SafeSemantic), client, ZkProfile(), finalizer, queue,
                l1FinalizedHeight: () => 900, sequencerCommitteeHash: () => H(2));
            await retryClock.WaitForArmAsync();
            Assert.AreEqual(0, await recovered.GetPendingCountAsync());
            Assert.AreEqual(1, client.SubmitCount);
            Assert.ThrowsExactly<InvalidOperationException>(() => queue.Enqueue(QueueEntry(0)));
            client.SetStatus(ChainId, 1, BatchStatus.Reverted);
            client.CanonicalStateRoot = H(1);
            await recovered.ReconcileAsync();
            Assert.AreEqual(QueueEntry(0), (await queue.DrainAsync(1)).Single());
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void SealForced(L2BatchPlugin batcher)
    {
        batcher.ProcessCommittedBlock(1, 100, 860833102, []);
        batcher.ProcessCommittedBlock(2, 101, 860833102, [SampleSignedTransaction(99).ToArray()]);
    }

    private static ForcedInclusionEntry QueueEntry(uint nonce)
    {
        var bytes = SampleSignedTransaction(nonce + 44);
        return new ForcedInclusionEntry
        {
            Nonce = nonce,
            Sender = new UInt160(Enumerable.Repeat((byte)0x22, 20).ToArray()),
            TxHash = TransactionHasher.Hash(bytes),
            SerializedTx = bytes,
            DeadlineUnixSeconds = 1_700_000_010,
        };
    }
}
