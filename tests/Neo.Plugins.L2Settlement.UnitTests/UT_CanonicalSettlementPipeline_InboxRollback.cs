using System.IO;
using Neo.L2.Messaging;
using Neo.L2.Persistence;

namespace Neo.Plugins.L2Settlement.UnitTests;

public sealed partial class UT_CanonicalSettlementPipeline
{
    [TestMethod]
    public async Task BatcherStartup_ReopensWitnessAndEventStoresWithoutReplayingConfirmedCalls()
    {
        var folder = Directory.CreateTempSubdirectory("n4-inbox-recovery-");
        try
        {
            var witnessPath = Path.Combine(folder.FullName, "witness");
            var eventPath = Path.Combine(folder.FullName, "events");
            var contract = new UInt160(Enumerable.Repeat((byte)0x77, 20).ToArray());
            var client = new RecordingSettlementClient();
            using var rpc = new Neo.L2.Settlement.Rpc.JsonRpcClient("http://127.0.0.1:1");
            using (var backend = new RocksDbKeyValueStore(witnessPath))
            using (var store = new KeyValueProofWitnessStore(backend))
            using (var writer = CreateZkPipeline(store, new TestExecutor(SafeSemantic),
                new ProductionDaWriter(), new RecordingZkProver(SafeSemantic), client))
            {
                for (ulong number = 1; number <= 65; number++)
                    await writer.PersistAsync(BuildBatch(number, nonce: number, messageType: MessageType.Call));
            }
            using (var events = new RocksDbKeyValueStore(eventPath))
            using (var scanner = new RpcMessageRouterEventScanner(rpc, contract, ChainId, events, 1))
            {
                foreach (var nonce in new ulong[] { 1, 63, 64, 65, 66 }) scanner.TrackNonce(nonce);
            }

            for (var restart = 0; restart < 2; restart++)
            {
                using var backend = new RocksDbKeyValueStore(witnessPath);
                using var store = new KeyValueProofWitnessStore(backend);
                using var observed = new InstrumentedWitnessStore(store);
                using var events = new RocksDbKeyValueStore(eventPath);
                var scanner = new RpcMessageRouterEventScanner(rpc, contract, ChainId, events, 1);
                using var router = new RpcMessageRouter(rpc, contract, ChainId, [], eventScanner: scanner);
                using var batcher = CreateTwoBlockBatcher();
                using var settlement = new L2SettlementPlugin(new L2SettlementSettings { Enabled = false });
                var reads = client.BatchStatusReadCount;
                settlement.Wire(batcher, new TestExecutor(SafeSemantic), new ProductionDaWriter(), observed,
                    new RecordingZkProver(SafeSemantic), client, ZkProfile(),
                    messageRouter: router, l1FinalizedHeight: () => 900, sequencerCommitteeHash: () => H(2));

                Assert.AreEqual(1, observed.HistoryReads);
                Assert.AreEqual(65UL, batcher.LastAcknowledgedBatchNumber);
                Assert.AreEqual(75UL, batcher.NextExpectedBlock);
                Assert.AreEqual(65, router.ConsumedInboundNonceCount);
                Assert.AreEqual(1, router.KnownInboundNonceCount);
                Assert.IsFalse(router.RegisterInboundNonce(64));
                CollectionAssert.AreEqual(new ulong[] { 66 }, scanner.LoadTrackedNonces().ToArray());
                Assert.AreEqual(reads, client.BatchStatusReadCount);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task BatcherStartup_RestoresBothNonceSpacesAndTipInOneOfflinePass()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient();
        using (var writer = CreateZkPipeline(store, new TestExecutor(SafeSemantic),
            new ProductionDaWriter(), new RecordingZkProver(SafeSemantic), client))
        {
            for (ulong number = 1; number <= 32; number++)
                await writer.PersistAsync(BuildBatch(number, nonce: (number + 1) / 2,
                    messageType: number % 2 == 1 ? MessageType.Deposit : MessageType.Call));
        }

        using var observed = new InstrumentedWitnessStore(store);
        using var batcher = CreateTwoBlockBatcher();
        using var router = new InMemoryMessageRouter();
        // Isolate offline wiring from the immediate background reconciliation.
        using var settlement = new L2SettlementPlugin(new L2SettlementSettings { Enabled = false });
        var statusReads = client.BatchStatusReadCount;
        settlement.Wire(batcher, new TestExecutor(SafeSemantic), new ProductionDaWriter(), observed,
            new RecordingZkProver(SafeSemantic), client, ZkProfile(),
            messageRouter: router, l1FinalizedHeight: () => 900, sequencerCommitteeHash: () => H(2));

        Assert.AreEqual(32UL, batcher.LastAcknowledgedBatchNumber);
        Assert.AreEqual(42UL, batcher.NextExpectedBlock);
        Assert.AreEqual(16, router.Inbox.ConsumedCount);
        Assert.AreEqual(statusReads, client.BatchStatusReadCount);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => settlement.GetDurableL1MessagesAsync(ChainId + 1).AsTask());
        Assert.AreEqual(1, observed.HistoryReads);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task BatcherStartup_RejectsDuplicateSlotsBeforeRestoringExecutionState(bool withRouter)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient();
        using (var writer = CreateZkPipeline(store, new TestExecutor(SafeSemantic),
            new ProductionDaWriter(), new RecordingZkProver(SafeSemantic), client))
        {
            await writer.PersistAsync(BuildBatch(1, messageType: MessageType.Call));
            await store.CommitAsync(await MakeSuccessorAsync(7, MessageType.Call));
        }
        var executor = new DurabilityCheckingExecutor(store);
        using var batcher = CreateTwoBlockBatcher();
        using var router = new InMemoryMessageRouter();
        using var settlement = new L2SettlementPlugin();
        Assert.ThrowsExactly<InvalidDataException>(() => settlement.Wire(
            batcher, executor, new ProductionDaWriter(), store,
            new RecordingZkProver(SafeSemantic), client, ZkProfile(),
            messageRouter: withRouter ? router : null, l1FinalizedHeight: () => 900, sequencerCommitteeHash: () => H(2)));
        Assert.AreEqual(0, executor.StateCommitCount);
        Assert.AreEqual(0, router.Inbox.ConsumedCount);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DurableL1Messages_RejectsMissingPrefixOrDuplicateSlots(bool duplicate)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic),
            new ProductionDaWriter(), new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        await pipeline.PersistAsync(BuildBatch(1));
        if (duplicate) await store.CommitAsync(await MakeSuccessorAsync(7, MessageType.Deposit));
        else await pipeline.PersistAsync(BuildBatch(2, nonce: 8));
        if (!duplicate)
        {
            Assert.IsTrue(backend.Delete(backend.EnumeratePrefix("PWIT"u8).First().Key));
            Assert.IsTrue(backend.Delete(backend.EnumeratePrefix("PWI2"u8).First().Key));
        }
        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => pipeline.GetDurableL1MessagesAsync().AsTask());
    }

    [TestMethod]
    public async Task InboxRollback_ResealsFromSurvivingPrefixAndRestoresBothSources()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient();
        var bridge = new UInt160(Enumerable.Repeat((byte)0x22, 20).ToArray());
        var deposits = new InMemorySharedBridgeDepositSource(ChainId, bridge);
        using var router = new InMemoryMessageRouter();
        using var batcher = CreateTwoBlockBatcher();
        using var settlement = new L2SettlementPlugin();
        settlement.Wire(batcher, MessageExecutor(), new ProductionDaWriter(), store,
            new RecordingZkProver(SafeSemantic), client, ZkProfile(),
            depositSource: deposits, messageRouter: router, l1FinalizedHeight: () => 900,
            sequencerCommitteeHash: () => H(2));

        void Enqueue(ulong nonce)
        {
            deposits.Enqueue(new SharedBridgeDepositRecord
            {
                Nonce = nonce,
                Asset = bridge,
                Sender = bridge,
                Recipient = bridge,
                Amount = 100,
            });
            router.Inbox.Enqueue(MessageBuilder.Build(0, ChainId, nonce, bridge, bridge,
                MessageType.Call, new byte[] { 0x42 }));
        }

        for (uint number = 1; number <= 2; number++)
        {
            Enqueue(number);
            batcher.ProcessCommittedBlock(2 * number - 1, 100 * number, 860833102, []);
            batcher.ProcessCommittedBlock(2 * number, 100 * number + 1, 860833102, [SampleSignedTransaction(number).ToArray()]);
            await settlement.ReconcileAsync();
            await settlement.ReconcileAsync();
        }
        Assert.AreEqual(2UL, batcher.LastAcknowledgedBatchNumber);
        Assert.AreEqual(2, router.Inbox.ConsumedCount);
        Enqueue(3);
        batcher.ProcessCommittedBlock(5, 300, 860833102, []);
        Assert.AreEqual(2, batcher.OpenBatchL1MessageCount);
        client.SetStatus(ChainId, 2, BatchStatus.Reverted);
        var checkpoint = await settlement.GetLatestCheckpointAsync();
        Assert.AreEqual(1UL, checkpoint!.BatchNumber);
        Assert.AreEqual(1UL, batcher.LastAcknowledgedBatchNumber);
        Assert.AreEqual(3UL, batcher.NextExpectedBlock);
        Assert.IsFalse(batcher.HasOpenBatch);
        Assert.AreEqual(1, router.Inbox.ConsumedCount);
        Assert.IsTrue(router.Inbox.HasConsumed(0, 1));
        Assert.AreEqual(0, router.Inbox.ReservedCount);
        Assert.AreEqual(2, router.Inbox.PendingCount);
        CollectionAssert.AreEqual(new ulong[] { 2, 3 }, deposits.Peek(10).Select(m => m.Nonce).ToArray());

        batcher.ProcessCommittedBlock(3, 200, 860833102, []);
        batcher.ProcessCommittedBlock(4, 201, 860833102, [SampleSignedTransaction(2).ToArray()]);
        await settlement.ReconcileAsync();
        var replaced = (await store.GetAsync(ChainId, 2))!;
        Assert.AreEqual(checkpoint.PostStateRoot, replaced.ExecutionPayload.PreStateRoot);
        Assert.AreEqual(4, replaced.ExecutionPayload.L1Messages.Count);
        Assert.AreEqual(3, router.Inbox.ConsumedCount);
        Assert.AreEqual(0, deposits.Peek(10).Count);
        Assert.AreEqual(5UL, batcher.NextExpectedBlock);
    }

    [TestMethod]
    public async Task InboxRollback_InterruptedRollbackRestoresMessagesDuringOfflineWiring()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient();
        var bridge = new UInt160(Enumerable.Repeat((byte)0x22, 20).ToArray());
        var executor = MessageExecutor();
        var record = new SharedBridgeDepositRecord
        {
            Nonce = 4,
            Asset = bridge,
            Sender = bridge,
            Recipient = bridge,
            Amount = 100,
        };
        var call = MessageBuilder.Build(0, ChainId, 4, bridge, bridge, MessageType.Call, new byte[] { 0x42 });
        var clock = new WatchClock();
        using (var router = new InMemoryMessageRouter())
        using (var batcher = CreateTwoBlockBatcher())
        using (var settlement = new L2SettlementPlugin { ReconciliationClock = clock })
        {
            var deposits = new InMemorySharedBridgeDepositSource(ChainId, bridge);
            deposits.Enqueue(record);
            router.Inbox.Enqueue(call);
            settlement.Wire(batcher, executor, new ProductionDaWriter(), store,
                new RecordingZkProver(SafeSemantic), client, ZkProfile(),
                depositSource: deposits, messageRouter: router, l1FinalizedHeight: () => 900,
                sequencerCommitteeHash: () => H(2));
            await clock.WaitForArmAsync();
            batcher.ProcessCommittedBlock(1, 100, 860833102, []);
            batcher.ProcessCommittedBlock(2, 101, 860833102, [SampleSignedTransaction(1).ToArray()]);
            await clock.WaitForArmAsync();
            await settlement.ReconcileAsync();
            client.SetStatus(ChainId, 1, BatchStatus.Reverted);
            client.CanonicalStateRoot = H(1);
            executor.FailNextRollback = true;
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                async () => await settlement.GetLatestCheckpointAsync());
            Assert.IsNotNull(await store.GetSettlementRollbackAsync(ChainId));
        }

        var reopened = new InMemorySharedBridgeDepositSource(ChainId, bridge);
        using var calls = new InMemoryMessageRouter();
        using var restarted = CreateTwoBlockBatcher();
        using var recovered = new L2SettlementPlugin();
        var reads = client.BatchStatusReadCount;
        recovered.Wire(restarted, executor, new ProductionDaWriter(), store,
            new RecordingZkProver(SafeSemantic), client, ZkProfile(),
            depositSource: reopened, messageRouter: calls, l1FinalizedHeight: () => 900,
            sequencerCommitteeHash: () => H(2));
        Assert.AreEqual(reads, client.BatchStatusReadCount);
        Assert.IsNull(await store.GetSettlementRollbackAsync(ChainId));
        Assert.AreEqual(1UL, restarted.NextBatchNumber);
        Assert.AreEqual(1UL, restarted.NextExpectedBlock);
        Assert.AreEqual(record.ToCrossChainMessage(ChainId, bridge), reopened.Peek(2).Single());
        Assert.AreEqual(call, calls.Inbox.Dequeue(2).Single());
    }

    [TestMethod]
    public async Task InboxRollback_DuringSealRetiresStaleBuilderWithoutWaitingForItsCallback()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient();
        var executor = MessageExecutor();
        using var router = new InMemoryMessageRouter();
        using var batcher = CreateTwoBlockBatcher();
        using var settlement = new L2SettlementPlugin();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sealCount = 0;
        UInt256 Committee()
        {
            if (Interlocked.Increment(ref sealCount) == 2)
            {
                entered.TrySetResult();
                resume.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            }
            return H(2);
        }
        settlement.Wire(batcher, executor, new ProductionDaWriter(), store,
            new RecordingZkProver(SafeSemantic), client, ZkProfile(),
            messageRouter: router, l1FinalizedHeight: () => 900, sequencerCommitteeHash: Committee);
        batcher.ProcessCommittedBlock(1, 100, 860833102, []);
        batcher.ProcessCommittedBlock(2, 101, 860833102, [SampleSignedTransaction(1).ToArray()]);
        await settlement.ReconcileAsync();
        await settlement.ReconcileAsync();

        var call = BuildBatch(messageType: MessageType.Call).L1Messages.Single();
        router.Inbox.Enqueue(call);
        batcher.ProcessCommittedBlock(3, 200, 860833102, []);
        var feed = Task.Run(() => batcher.ProcessCommittedBlock(4, 201, 860833102, [SampleSignedTransaction(2).ToArray()]));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(1, router.Inbox.ReservedCount);
            client.SetStatus(ChainId, 1, BatchStatus.Reverted);
            client.CanonicalStateRoot = H(1);
            var rollback = Task.Run(async () => await settlement.GetLatestCheckpointAsync());
            Assert.IsNull(await rollback.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { resume.TrySetResult(); }
        var ex = await Assert.ThrowsExactlyAsync<RevertedBatchException>(() => feed);
        Assert.AreEqual(1UL, ex.NextExpectedBlock);
        Assert.AreEqual(1, executor.ApplyCount);
        Assert.IsNull(await store.GetAsync(ChainId, 2));
        Assert.IsFalse(batcher.HasPendingSealedBatch);
        Assert.AreEqual(1UL, batcher.NextExpectedBlock);
        Assert.AreEqual(0, router.Inbox.ReservedCount);
        Assert.AreEqual(call, router.Inbox.Dequeue(2).Single());
    }

    [TestMethod]
    public async Task InboxRollback_RetryInsidePersistenceRejectsTheSupersededHandoff()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient();
        var executor = MessageExecutor();
        using var router = new InMemoryMessageRouter();
        using var batcher = CreateTwoBlockBatcher();
        var clock = new WatchClock();
        using var settlement = new L2SettlementPlugin { ReconciliationClock = clock };
        settlement.Wire(batcher, executor, new ProductionDaWriter(), store,
            new RecordingZkProver(SafeSemantic), client, ZkProfile(),
            messageRouter: router, l1FinalizedHeight: () => 900, sequencerCommitteeHash: () => H(2));
        await clock.WaitForArmAsync();
        batcher.ProcessCommittedBlock(1, 100, 860833102, []);
        batcher.ProcessCommittedBlock(2, 101, 860833102, [SampleSignedTransaction(1).ToArray()]);
        await clock.WaitForArmAsync();
        await settlement.ReconcileAsync();
        var call = BuildBatch(messageType: MessageType.Call).L1Messages.Single();
        router.Inbox.Enqueue(call);
        batcher.ProcessCommittedBlock(3, 200, 860833102, []);
        client.SetStatus(ChainId, 1, BatchStatus.Reverted);
        client.CanonicalStateRoot = H(1);
        executor.FailNextRollback = true;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await settlement.GetLatestCheckpointAsync());
        Assert.IsNotNull(await store.GetSettlementRollbackAsync(ChainId));
        var stale = await Assert.ThrowsExactlyAsync<RevertedBatchException>(() =>
            Task.Run(() => batcher.ProcessCommittedBlock(4, 201, 860833102, [SampleSignedTransaction(2).ToArray()]))
                .WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.AreEqual(1UL, stale.NextExpectedBlock);
        Assert.AreEqual(1, executor.ApplyCount);
        Assert.IsNull(await store.GetSettlementRollbackAsync(ChainId));
        Assert.IsNull(await store.GetAsync(ChainId, 2));
        Assert.IsFalse(batcher.HasPendingSealedBatch);
        Assert.AreEqual(0, router.Inbox.ReservedCount);
        Assert.AreEqual(call, router.Inbox.Dequeue(2).Single());
    }

    private static L2BatchPlugin CreateTwoBlockBatcher()
    {
        var folder = Directory.CreateTempSubdirectory("neo-n4-batcher-");
        try
        {
            var config = Path.Combine(folder.FullName, L2BatchSettings.RelativePluginConfigPath);
            Directory.CreateDirectory(Path.GetDirectoryName(config)!);
            File.WriteAllText(config, """{"PluginConfiguration":{"ChainId":1001,"MaxBlocksPerBatch":2}}""");
            return L2BatchPlugin.CreateFromChainDirectory(folder.FullName);
        }
        finally { folder.Delete(recursive: true); }
    }
}
