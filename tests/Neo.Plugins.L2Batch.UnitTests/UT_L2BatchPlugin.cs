using System.Collections.Immutable;
using Neo.Cryptography;
using Neo.L2;
using Neo.L2.Batch;
using Neo.L2.ForcedInclusion;
using Neo.L2.Messaging;
using Neo.L2.Telemetry;
using Neo.Plugins.L2;

namespace Neo.Plugins.L2Batch.UnitTests;

[TestClass]
public class UT_L2BatchPlugin
{
    private static SealedBatch SampleBatch() => new(
        1001,
        1,
        0,
        0,
        UInt256.Zero,
        Array.Empty<ReadOnlyMemory<byte>>(),
        Array.Empty<CrossChainMessage>(),
        new BatchBlockContext
        {
            L1FinalizedHeight = 1,
            FirstBlockTimestamp = 1,
            LastBlockTimestamp = 1,
            SequencerCommitteeHash = UInt256.Zero,
            Network = 1,
        });

    private sealed class IncompleteHistory(CrossChainMessage call) : IReadOnlyList<CrossChainMessage>
    {
        public int Count => 2;
        public CrossChainMessage this[int index] => call;
        public IEnumerator<CrossChainMessage> GetEnumerator() { yield return call; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [TestMethod]
    public void RecoveryIndex_TruncatedEnumerationDoesNotConfirmAPrefix()
    {
        using var router = new InMemoryMessageRouter();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WireL1MessageInbox(1001, () => 1, () => CommitteeHash, messageRouter: router);
        var sink = new DurableSink
        {
            Checkpoint = new SealedBatchCheckpoint(1, 1, DurableSink.RootFor(1)),
            DurableOverride = new IncompleteHistory(L1CallMessage(1)),
        };
        Assert.ThrowsExactly<InvalidDataException>(() => plugin.WithSealedBatchSink(sink, 1001));
        Assert.AreEqual(0, router.Inbox.ConsumedCount);
        Assert.IsFalse(plugin.HasSealedBatchSink);
    }

    [TestMethod]
    public void RecoveryIndex_WrongRpcChainRejectedBeforeBindingOrConfirmingDeposits()
    {
        using var rpc = new Neo.L2.Settlement.Rpc.JsonRpcClient("http://127.0.0.1:1");
        using var router = new RpcMessageRouter(rpc, L2BridgeHash, 1002, []);
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var deposits = new ScanGatedDepositSource(1001, L2BridgeHash);
        Assert.ThrowsExactly<ArgumentException>(() =>
            plugin.WireL1MessageInbox(1001, () => 1, () => CommitteeHash, deposits, router));
        Assert.IsFalse(plugin.HasMessageRouter);
        Assert.IsFalse(plugin.HasDepositSource);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RecoveryIndex_ConfirmedCallsOwnHashesAndSupportSparseNonces(bool remote)
    {
        using var rpc = new Neo.L2.Settlement.Rpc.JsonRpcClient("http://127.0.0.1:1");
        using var memory = new InMemoryMessageRouter();
        using var router = new RpcMessageRouter(rpc, L2BridgeHash, 1001, [63, 64, ulong.MaxValue]);
        IMessageRouter source = remote ? router : memory;
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WireL1MessageInbox(1001, () => 1, () => CommitteeHash, messageRouter: source);
        var nonces = new ulong[] { 1, 63, 64, 127, 128, 1UL << 63, ulong.MaxValue };
        var history = nonces.Select(L1CallMessage).ToArray();
        var sink = new DurableSink
        {
            Checkpoint = new SealedBatchCheckpoint(1, 1, DurableSink.RootFor(1)),
            DurableOverride = history,
        };
        plugin.WithSealedBatchSink(sink, 1001);
        foreach (var message in history)
        {
            var reader = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
            message.MessageHash.Deserialize(ref reader);
            System.Runtime.InteropServices.MemoryMarshal.AsMemory(message.Payload).Span.Clear();
        }
        Assert.AreEqual(nonces.Length, remote ? router.ConsumedInboundNonceCount : memory.Inbox.ConsumedCount);
        Assert.AreEqual(0, remote ? router.KnownInboundNonceCount : memory.Inbox.PendingCount);
        source.ConfirmL1MessagesConsumed(nonces.Select(L1CallMessage).ToArray());
        Assert.ThrowsExactly<InvalidDataException>(() =>
            source.ConfirmL1MessagesConsumed([L1CallMessage(1) with { MessageHash = new UInt256() }]));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RecoveryIndex_ConflictWithForgedReadyOrReservedCallPreservesWholeInbox(bool reserved)
    {
        using var router = new InMemoryMessageRouter();
        var call = L1CallMessage(2);
        router.Inbox.Enqueue(call with { Payload = new byte[] { 99 } });
        if (reserved) router.Inbox.Dequeue(1);
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WireL1MessageInbox(1001, () => 1, () => CommitteeHash, messageRouter: router);
        var sink = new DurableSink
        {
            Checkpoint = new SealedBatchCheckpoint(1, 1, DurableSink.RootFor(1)),
            DurableOverride = [L1CallMessage(1), call],
        };
        Assert.ThrowsExactly<InvalidDataException>(() => plugin.WithSealedBatchSink(sink, 1001));
        Assert.AreEqual(0, router.Inbox.ConsumedCount);
        Assert.AreEqual(reserved ? 1 : 0, router.Inbox.ReservedCount);
        Assert.AreEqual(reserved ? 0 : 1, router.Inbox.PendingCount);
        Assert.IsFalse(plugin.HasSealedBatchSink);
    }

    [TestMethod]
    public void RecoveryIndex_CustomRouterRetainsFullValidatedCalls()
    {
        var deposits = new ScanGatedDepositSource(1001, L2BridgeHash);
        deposits.Stage(DepositRecord(1, 100));
        deposits.ScanAsync().GetAwaiter().GetResult();
        var call = L1CallMessage(1);
        var history = new[] { deposits.Peek(1).Single(), call, L1CallMessage(2) };
        deposits.BeforeConfirm = () =>
        {
            System.Runtime.InteropServices.MemoryMarshal.AsMemory(call.Payload).Span.Clear();
            history[2] = L1CallMessage(8);
        };
        var router = new RecordingRouter();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WireL1MessageInbox(1001, () => 1, () => CommitteeHash, deposits, router);
        plugin.WithSealedBatchSink(new DurableSink
        {
            Checkpoint = new SealedBatchCheckpoint(1, 1, DurableSink.RootFor(1)),
            DurableOverride = history,
        }, 1001);
        CollectionAssert.AreEqual(new[] { L1CallMessage(1), L1CallMessage(2) }, router.Calls.ToArray());
    }

    private sealed class RecordingRouter : IMessageRouter
    {
        public IReadOnlyList<CrossChainMessage> Calls { get; private set; } = [];
        public void ConfirmL1MessagesConsumed(IReadOnlyList<CrossChainMessage> messages) => Calls = messages;
        public ValueTask<IReadOnlyList<CrossChainMessage>> DequeueL1MessagesAsync(
            uint chainId, int maxMessages, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void ReleaseL1MessageReservations(IReadOnlyList<CrossChainMessage> messages) => throw new NotSupportedException();
        public ValueTask EnqueueOutboundAsync(IReadOnlyList<CrossChainMessage> messages,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<ReadOnlyMemory<byte>?> GetMessageProofAsync(UInt256 messageHash,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("height")]
    [DataRow("number")]
    public void CheckpointGuard_InvalidRecoveryLeavesInboxUntouched(string condition)
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        using var router = new InMemoryMessageRouter();
        var message = L1CallMessage(1);
        router.Inbox.Enqueue(message);
        plugin.WireL1MessageInbox(1001, () => 1, () => CommitteeHash, messageRouter: router);
        var sink = new DurableSink
        {
            DurableOverride = [message],
            Checkpoint = condition switch
            {
                "missing" => null,
                "height" => new SealedBatchCheckpoint(1, ulong.MaxValue, new UInt256()),
                _ => new SealedBatchCheckpoint(ulong.MaxValue - 1, 10, new UInt256()),
            },
        };
        if (condition == "missing")
            Assert.ThrowsExactly<InvalidDataException>(() => plugin.WithSealedBatchSink(sink, 1001));
        else
            Assert.ThrowsExactly<ArgumentException>(() => plugin.WithSealedBatchSink(sink, 1001));
        Assert.IsFalse(plugin.HasSealedBatchSink);
        Assert.IsFalse(router.Inbox.HasConsumed(0, 1));
        sink.Checkpoint = new SealedBatchCheckpoint(1, 1, DurableSink.RootFor(1));
        plugin.WithSealedBatchSink(sink, 1001);
        Assert.IsTrue(router.Inbox.HasConsumed(0, 1));
        Assert.AreEqual(2UL, plugin.NextExpectedBlock);
    }

    [TestMethod]
    [DataRow("chain")]
    [DataRow("root")]
    [DataRow("number")]
    public void CheckpointGuard_InvalidRollbackPreservesOpenBatchAndReservations(string condition)
    {
        using var plugin = new L2BatchPlugin(TwoBlockSettings());
        using var router = new InMemoryMessageRouter();
        router.Inbox.Enqueue(L1CallMessage(1));
        plugin.WireL1MessageInbox(1001, () => 1, () => CommitteeHash, messageRouter: router);
        var sink = new DurableSink();
        plugin.WithSealedBatchSink(sink, 1001);
        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        Assert.AreEqual(1, router.Inbox.ReservedCount);
        void Rollback()
        {
            var retained = condition switch
            {
                "root" => new SealedBatchCheckpoint(1, 1, DurableSink.RootFor(1)),
                "number" => new SealedBatchCheckpoint(0, 0, new UInt256()),
                _ => null,
            };
            plugin.RestoreAfterRollback(condition == "chain" ? 1002u : 1001u, new UInt256(), retained, [], []);
        }
        if (condition == "number") Assert.ThrowsExactly<ArgumentException>(Rollback);
        else Assert.ThrowsExactly<InvalidDataException>(Rollback);
        Assert.IsTrue(plugin.HasOpenBatch);
        Assert.AreEqual(1, router.Inbox.ReservedCount);
        plugin.ProcessCommittedBlock(2, 1001, 11, NoTxs());
        Assert.AreEqual(1, sink.PersistedBatches.Count);
        Assert.IsTrue(router.Inbox.HasConsumed(0, 1));
    }

    private static Exception? RunCallback(Action action)
    {
        try { action(); return null; }
        catch (Exception ex) { return ex; }
    }

    [TestMethod]
    [DataRow("retry")]
    [DataRow("feed")]
    [DataRow("detach")]
    public void Callback_PersistenceCannotRecursivelyChangeBatch(string operation)
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var sink = new DurableSink();
        plugin.WithSealedBatchSink(sink, 1001);
        var notifications = 0;
        plugin.OnBatchSealed += (_, _) => notifications++;
        Exception? nested = null;
        ulong? observed = null;
        sink.BeforePersist = () =>
        {
            sink.BeforePersist = null;
            observed = plugin.PendingSealedBatchNumber;
            nested = RunCallback(() =>
            {
                if (operation == "retry") plugin.TryRetryPendingSealedBatch();
                else if (operation == "feed") plugin.ProcessCommittedBlock(2, 1001, 11, NoTxs());
                else plugin.RemoveSealedBatchSink(sink);
            });
        };

        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        Assert.IsInstanceOfType<InvalidOperationException>(nested);
        Assert.AreEqual(1UL, observed);
        Assert.AreEqual(1, sink.AttemptedBatchNumbers.Count);
        Assert.AreEqual(1, notifications);
        Assert.IsTrue(plugin.HasSealedBatchSink);
        Assert.AreEqual(2UL, plugin.NextExpectedBlock);
        plugin.ProcessCommittedBlock(2, 1001, 11, NoTxs());
        Assert.AreEqual(2, notifications);
    }

    [TestMethod]
    public void Callback_ConfirmCannotAcknowledgeAndNotifyTwice()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var deposits = new ScanGatedDepositSource(1001, L2BridgeHash);
        deposits.Stage(DepositRecord(1, 100));
        plugin.WithDepositSource(deposits);
        var sink = new DurableSink();
        plugin.WithSealedBatchSink(sink, 1001);
        Exception? nested = null;
        deposits.BeforeConfirm = () =>
        {
            deposits.BeforeConfirm = null;
            nested = RunCallback(() => plugin.TryRetryPendingSealedBatch());
        };
        var notifications = 0;
        plugin.OnBatchSealed += (_, _) => notifications++;
        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        Assert.AreEqual(1, notifications);
        Assert.IsInstanceOfType<InvalidOperationException>(nested);
        Assert.AreEqual(1, sink.AttemptedBatchNumbers.Count);
    }

    [TestMethod]
    public void Callback_RecoveryCannotInstallAnotherSinkOrInbox()
    {
        var deposits = new ScanGatedDepositSource(1001, L2BridgeHash);
        deposits.Stage(DepositRecord(1, 100));
        deposits.ScanAsync().GetAwaiter().GetResult();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        using var router = new InMemoryMessageRouter();
        plugin.WithDepositSource(deposits);
        var sink = new DurableSink
        {
            Checkpoint = new SealedBatchCheckpoint(1, 1, DurableSink.RootFor(1)),
            DurableOverride = deposits.Peek(1),
        };
        Exception? binding = null, replacement = null;
        deposits.BeforeConfirm = () =>
        {
            binding = RunCallback(() => plugin.WireL1MessageInbox(1001, () => 1, () => CommitteeHash, null, router));
            replacement = RunCallback(() => plugin.WithSealedBatchSink(new DurableSink(), 1001));
        };
        plugin.WithSealedBatchSink(sink, 1001);
        Assert.IsInstanceOfType<InvalidOperationException>(binding);
        Assert.IsInstanceOfType<InvalidOperationException>(replacement);
        Assert.IsFalse(plugin.HasMessageRouter);
        plugin.ProcessCommittedBlock(2, 1001, 11, NoTxs());
        Assert.AreEqual(2UL, sink.AttemptedBatchNumbers.Single());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Callback_AsyncSinkWorkCannotWaitForItsOwnOperation(bool query)
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var sink = new DurableSink();
        plugin.WithSealedBatchSink(sink, 1001);
        var finished = false;
        Task<Exception?>? nested = null;
        sink.BeforePersist = () =>
        {
            sink.BeforePersist = null;
            nested = Task.Run(() => RunCallback(() =>
            {
                if (query) _ = plugin.LastAcknowledgedBlock;
                else plugin.TryRetryPendingSealedBatch();
            }));
            finished = nested.Wait(TimeSpan.FromSeconds(2));
        };
        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        Assert.IsNotNull(nested);
        var error = await nested.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(finished, "Callback waited for the blocked submitting thread");
        Assert.IsInstanceOfType<InvalidOperationException>(error);
        Assert.AreEqual(1UL, plugin.LastAcknowledgedBlock);
    }

    [TestMethod]
    public async Task Callback_IndependentFeedWaitsForSinkThenAdvances()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var sink = new DurableSink();
        plugin.WithSealedBatchSink(sink, 1001);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sink.BeforePersist = () =>
        {
            sink.BeforePersist = null;
            entered.SetResult();
            release.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        };
        var first = Task.Run(() => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        Task second;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            second = Task.Run(() =>
            {
                ready.SetResult();
                plugin.ProcessCommittedBlock(2, 1001, 11, NoTxs());
            });
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { release.TrySetResult(); }
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        CollectionAssert.AreEqual(new ulong[] { 1, 2 }, sink.AttemptedBatchNumbers);
        Assert.AreEqual(3UL, plugin.NextExpectedBlock);
    }

    [TestMethod]
    public async Task Callback_DeferredChildCanSubmitAfterParentReturns()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var sink = new DurableSink();
        plugin.WithSealedBatchSink(sink, 1001);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? child = null;
        sink.BeforePersist = () =>
        {
            sink.BeforePersist = null;
            child = Task.Run(async () =>
            {
                await release.Task.WaitAsync(TimeSpan.FromSeconds(5));
                plugin.ProcessCommittedBlock(2, 1001, 11, NoTxs());
            });
        };
        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        release.SetResult();
        Assert.IsNotNull(child);
        await child.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(2UL, plugin.LastAcknowledgedBlock);
    }

    [TestMethod]
    public void Callback_BranchCannotChangeDuringSourceConfirmation()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var deposits = new ScanGatedDepositSource(1001, L2BridgeHash);
        deposits.Stage(DepositRecord(1, 100));
        plugin.WithDepositSource(deposits);
        var sink = new DurableSink();
        plugin.WithSealedBatchSink(sink, 1001);
        Exception? nested = null;
        deposits.BeforeConfirm = () =>
        {
            nested = RunCallback(() => plugin.RestoreAfterRollback(1001, new UInt256(), null, [], []));
        };
        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        Assert.IsInstanceOfType<InvalidOperationException>(nested);
        Assert.AreEqual(2UL, plugin.NextExpectedBlock);
        Assert.AreEqual(0, deposits.Peek(1).Count);
    }

    [TestMethod]
    public void Callback_ThrownNestedRetryKeepsPendingAndUnlocksForOperator()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var sink = new DurableSink();
        plugin.WithSealedBatchSink(sink, 1001);
        sink.BeforePersist = () =>
        {
            sink.BeforePersist = null;
            plugin.TryRetryPendingSealedBatch();
        };
        Assert.ThrowsExactly<InvalidOperationException>(() => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        Assert.AreEqual(1UL, plugin.PendingSealedBatchNumber);
        Assert.AreEqual(0, sink.PersistedBatches.Count);
        Assert.IsTrue(plugin.TryRetryPendingSealedBatch());
        Assert.AreEqual(1, sink.PersistedBatches.Count);
        Assert.AreEqual(1UL, plugin.LastAcknowledgedBatchNumber);
    }

    [TestMethod]
    public void Callback_SealedEventRunsOutsideMutationScope()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var sink = new DurableSink();
        plugin.WithSealedBatchSink(sink, 1001);
        var events = new List<ulong>();
        plugin.OnBatchSealed += (_, batch) =>
        {
            events.Add(batch.BatchNumber);
            if (batch.BatchNumber == 1) plugin.ProcessCommittedBlock(2, 1001, 11, NoTxs());
        };
        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        CollectionAssert.AreEqual(new ulong[] { 1, 2 }, events);
        Assert.AreEqual(2UL, plugin.LastAcknowledgedBlock);
    }

    [TestMethod]
    public void ReservationLifecycle_DepositOnlyWiringDrainsWithoutContextProviders()
    {
        var deposits = new InMemorySharedBridgeDepositSource(1001, L2BridgeHash);
        deposits.Enqueue(DepositRecord(1, 100));
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithDepositSource(deposits);
        var sink = new DurableSink();
        plugin.WithSealedBatchSink(sink, 1001);
        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        Assert.AreEqual(1UL, sink.PersistedBatches.Single().L1Messages.Single().Nonce);
        Assert.AreEqual(0, deposits.Peek(10).Count);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ReservationLifecycle_IncrementalWiringRetainsBothSources(bool routerFirst)
    {
        var deposits = new InMemorySharedBridgeDepositSource(1001, L2BridgeHash);
        deposits.Enqueue(DepositRecord(1, 100));
        using var router = new InMemoryMessageRouter();
        router.Inbox.Enqueue(L1CallMessage(1));
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        if (!routerFirst) plugin.WithDepositSource(deposits);
        plugin.WireL1MessageInbox(1001, () => 1, () => CommitteeHash, messageRouter: router);
        if (routerFirst) plugin.WithDepositSource(deposits);
        var sink = new DurableSink();
        plugin.WithSealedBatchSink(sink, 1001);
        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        var messages = sink.PersistedBatches.Single().L1Messages;
        CollectionAssert.AreEquivalent(new[] { MessageType.Deposit, MessageType.Call },
            messages.Select(m => m.MessageType).ToArray());
        Assert.IsTrue(messages.All(m => m.Nonce == 1));
        Assert.AreEqual(1, router.Inbox.ConsumedCount);
        Assert.AreEqual(0, deposits.Peek(10).Count);
    }

    [TestMethod]
    public void ReservationLifecycle_ConflictingRouterDoesNotInstallNewDepositSource()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        using var first = new InMemoryMessageRouter();
        using var second = new InMemoryMessageRouter();
        plugin.WireL1MessageInbox(1001, () => 1, () => CommitteeHash, messageRouter: first);
        var deposits = new InMemorySharedBridgeDepositSource(1001, L2BridgeHash);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            plugin.WireL1MessageInbox(1001, () => 2, () => CommitteeHash, deposits, second));
        Assert.AreSame(first, plugin.MessageRouter);
        Assert.IsFalse(plugin.HasDepositSource);
    }

    [TestMethod]
    public void ReservationLifecycle_LateRouterRejectedWithoutBinding()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithSealedBatchSink(new DurableSink(), 1001);
        using var router = new InMemoryMessageRouter();
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            plugin.WireL1MessageInbox(1001, () => 2, () => CommitteeHash, messageRouter: router));
        Assert.IsFalse(plugin.HasMessageRouter);
    }

    [TestMethod]
    public void ReservationLifecycle_InboxAndSinkChainsMustMatchBeforeRestore()
    {
        using var plugin = new L2BatchPlugin(new L2BatchSettings { ChainId = 0 });
        using var router = new InMemoryMessageRouter();
        plugin.WireL1MessageInbox(1001, () => 1, () => CommitteeHash, messageRouter: router);
        var sink = new DurableSink();
        Assert.ThrowsExactly<InvalidOperationException>(() => plugin.WithSealedBatchSink(sink, 1002));
        Assert.AreEqual(0, sink.CheckpointReadCount);
        plugin.WithSealedBatchSink(sink, 1001);
        Assert.ThrowsExactly<InvalidOperationException>(() => plugin.WithSealedBatchSink(sink, 1002));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ReservationLifecycle_RouterRejectsWrongFamilyOrTargetAndReleasesBoth(bool wrongTarget)
    {
        var deposits = new InMemorySharedBridgeDepositSource(1001, L2BridgeHash);
        deposits.Enqueue(DepositRecord(1, 100));
        using var router = new InMemoryMessageRouter();
        var bad = L1CallMessage(2) with
        {
            TargetChainId = wrongTarget ? 1002u : 1001u,
            MessageType = wrongTarget ? MessageType.Call : MessageType.Deposit,
        };
        router.Inbox.Enqueue(bad with { MessageHash = Neo.L2.State.MessageHasher.HashMessage(bad) });
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WireL1MessageInbox(1001, () => 1, () => CommitteeHash, deposits, router);
        var sink = new DurableSink();
        plugin.WithSealedBatchSink(sink, 1001);
        Assert.ThrowsExactly<InvalidDataException>(() => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        Assert.AreEqual(0, sink.PersistedBatches.Count);
        Assert.AreEqual(1, deposits.Peek(10).Count);
        Assert.AreEqual(1, router.Inbox.PendingCount);
        Assert.AreEqual(0, router.Inbox.ReservedCount);
    }

    [TestMethod]
    public void ReservationLifecycle_PersistFailureAttemptsEveryReleaseAndPreservesCause()
    {
        var deposits = new ScanGatedDepositSource(1001, L2BridgeHash) { RejectRelease = true };
        deposits.Stage(DepositRecord(1, 100));
        using var router = new InMemoryMessageRouter();
        router.Inbox.Enqueue(L1CallMessage(1));
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WireL1MessageInbox(1001, () => 1, () => CommitteeHash, deposits, router);
        var sink = new DurableSink { FailBeforePersistOnce = true };
        plugin.WithSealedBatchSink(sink, 1001);
        var error = Assert.ThrowsExactly<AggregateException>(() => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        CollectionAssert.AreEquivalent(new[] { "sink unavailable before persistence", "release unavailable" },
            error.Flatten().InnerExceptions.Select(e => e.Message).ToArray());
        Assert.AreEqual(1, router.Inbox.PendingCount);
        Assert.AreEqual(0, router.Inbox.ReservedCount);
        Assert.IsTrue(plugin.HasPendingSealedBatch);
        deposits.RejectRelease = false;
        Assert.IsTrue(plugin.TryRetryPendingSealedBatch());
        Assert.AreEqual(1, router.Inbox.ConsumedCount);
        Assert.AreEqual(0, deposits.Peek(10).Count);
        Assert.AreEqual(1, sink.PersistedBatches.Count);
    }

    [TestMethod]
    public void ReservationLifecycle_ConfirmationRetryDoesNotRepeatPersistence()
    {
        var deposits = new ScanGatedDepositSource(1001, L2BridgeHash);
        deposits.Stage(DepositRecord(1, 100));
        using var router = new InMemoryMessageRouter();
        router.Inbox.Enqueue(L1CallMessage(1));
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WireL1MessageInbox(1001, () => 1, () => CommitteeHash, deposits, router);
        var sink = new DurableSink();
        plugin.WithSealedBatchSink(sink, 1001);
        var notifications = 0;
        plugin.OnBatchSealed += (_, _) => notifications++;
        deposits.BeforeConfirm = () => throw new IOException("confirmation unavailable");
        Assert.ThrowsExactly<IOException>(() => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        Assert.IsTrue(plugin.HasPendingSealedBatch);
        Assert.AreEqual(1, router.Inbox.ReservedCount);
        Assert.ThrowsExactly<IOException>(() => plugin.TryRetryPendingSealedBatch());
        Assert.AreEqual(0, notifications);
        deposits.BeforeConfirm = null;
        Assert.IsTrue(plugin.TryRetryPendingSealedBatch());
        Assert.IsFalse(plugin.TryRetryPendingSealedBatch());
        Assert.AreEqual(1, notifications);
        Assert.AreEqual(1, sink.AttemptedBatchNumbers.Count);
        Assert.AreEqual(1UL, plugin.LastAcknowledgedBatchNumber);
        Assert.AreEqual(1, router.Inbox.ConsumedCount);
    }

    [TestMethod]
    public void ReservationLifecycle_RollbackInvalidatesPendingConfirmation()
    {
        var deposits = new ScanGatedDepositSource(1001, L2BridgeHash);
        deposits.Stage(DepositRecord(1, 100));
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithDepositSource(deposits);
        var sink = new DurableSink();
        plugin.WithSealedBatchSink(sink, 1001);
        deposits.BeforeConfirm = () => throw new IOException("confirmation unavailable");
        Assert.ThrowsExactly<IOException>(() => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));

        sink.Checkpoint = null;
        sink.PersistedBatches.Clear();
        plugin.RestoreAfterRollback(1001, new UInt256(), null, [], []);
        deposits.BeforeConfirm = null;
        Assert.IsFalse(plugin.TryRetryPendingSealedBatch());
        plugin.ProcessCommittedBlock(1, 1001, 11, NoTxs());
        Assert.AreEqual(2, sink.AttemptedBatchNumbers.Count);
        Assert.AreEqual(1UL, sink.PersistedBatches.Single().L1Messages.Single().Nonce);
    }

    [TestMethod]
    public void ReservationLifecycle_RollbackPreservesFailedFreshRelease()
    {
        var deposits = new ScanGatedDepositSource(1001, L2BridgeHash) { RejectRelease = true };
        deposits.Stage(DepositRecord(1, 100));
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var fail = true;
        plugin.WireL1MessageInbox(1001, () => fail ? throw new IOException("height unavailable") : 1u,
            () => CommitteeHash, deposits);
        var sink = new DurableSink();
        plugin.WithSealedBatchSink(sink, 1001);
        Assert.ThrowsExactly<AggregateException>(() => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        plugin.RestoreAfterRollback(1001, new UInt256(), null, [], []);
        fail = false;
        Assert.ThrowsExactly<AggregateException>(() => plugin.ProcessCommittedBlock(1, 1001, 11, NoTxs()));
        Assert.AreEqual(1, deposits.ScanCount);
        deposits.RejectRelease = false;
        plugin.ProcessCommittedBlock(1, 1001, 11, NoTxs());
        Assert.AreEqual(1UL, sink.PersistedBatches.Single().L1Messages.Single().Nonce);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ReservationLifecycle_InvalidHistoryConfirmsNothingAndCanBeCorrected(bool duplicate)
    {
        var deposits = new ScanGatedDepositSource(1001, L2BridgeHash);
        deposits.Stage(DepositRecord(1, 100));
        deposits.ScanAsync().GetAwaiter().GetResult();
        var valid = deposits.Peek(1).Single();
        var history = new[] { valid, duplicate ? valid : L1CallMessage(1) with { MessageHash = new UInt256() } };
        var sink = new DurableSink
        {
            Checkpoint = new SealedBatchCheckpoint(1, 1, DurableSink.RootFor(1)),
            DurableOverride = history,
        };
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithDepositSource(deposits);
        Assert.ThrowsExactly<InvalidDataException>(() => plugin.WithSealedBatchSink(sink, 1001));
        Assert.AreEqual(1, deposits.Peek(1).Count);
        history[1] = L1CallMessage(1);
        plugin.WithSealedBatchSink(sink, 1001);
        Assert.AreEqual(0, deposits.Peek(1).Count);
        Assert.AreEqual(1UL, plugin.LastAcknowledgedBatchNumber);
    }

    [TestMethod]
    public void ReservationLifecycle_RecoveryConfirmsOnlyValidatedSnapshot()
    {
        var deposits = new ScanGatedDepositSource(1001, L2BridgeHash);
        deposits.Stage(DepositRecord(1, 100));
        deposits.ScanAsync().GetAwaiter().GetResult();
        using var router = new InMemoryMessageRouter();
        router.Inbox.Enqueue(L1CallMessage(2));
        var history = new[] { deposits.Peek(1).Single(), L1CallMessage(2) };
        var sink = new DurableSink
        {
            Checkpoint = new SealedBatchCheckpoint(1, 1, DurableSink.RootFor(1)),
            DurableOverride = history,
        };
        deposits.BeforeConfirm = () => history[1] = L1CallMessage(9);
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WireL1MessageInbox(1001, () => 1, () => CommitteeHash, deposits, router);
        plugin.WithSealedBatchSink(sink, 1001);
        Assert.IsTrue(router.Inbox.HasConsumed(0, 2));
        Assert.IsFalse(router.Inbox.HasConsumed(0, 9));
    }

    [TestMethod]
    public void DispatchSealed_OneSubscriberThrows_OthersStillFire()
    {
        // Regression for iter 170: a buggy OnBatchSealed subscriber would previously
        // surface its exception to Neo's Blockchain.Committed via standard .NET event
        // semantics (first-throw aborts further dispatch). Now isolated so each
        // subscriber's failure is contained.
        var fired = new bool[3];
        EventHandler<SealedBatch>? handler = null;
        handler += (_, _) => fired[0] = true;
        handler += (_, _) => throw new InvalidOperationException("buggy subscriber");
        handler += (_, _) => fired[2] = true;

        var metrics = new InMemoryMetrics();
        L2BatchPlugin.DispatchSealed(this, handler, SampleBatch(), metrics);

        Assert.IsTrue(fired[0], "subscriber 0 must fire");
        Assert.IsTrue(fired[2], "subscriber 2 must fire even after subscriber 1 threw");
        Assert.AreEqual(1, metrics.GetCounter(MetricNames.BatchSealedSubscriberFailures),
            "subscriber failures must be counted");
    }

    [TestMethod]
    public void DispatchSealed_NoSubscribers_DoesNotThrow()
    {
        var metrics = new InMemoryMetrics();
        L2BatchPlugin.DispatchSealed(this, handler: null, SampleBatch(), metrics);
        Assert.AreEqual(0, metrics.GetCounter(MetricNames.BatchSealedSubscriberFailures));
    }

    [TestMethod]
    public void DispatchSealed_MultipleThrowsAllCounted()
    {
        EventHandler<SealedBatch>? handler = null;
        for (var i = 0; i < 4; i++)
            handler += (_, _) => throw new InvalidOperationException("nope");

        var metrics = new InMemoryMetrics();
        L2BatchPlugin.DispatchSealed(this, handler, SampleBatch(), metrics);
        Assert.AreEqual(4, metrics.GetCounter(MetricNames.BatchSealedSubscriberFailures));
    }

    [TestMethod]
    public void WithMetrics_RejectsNullMetrics()
    {
        // Pin L2BatchPlugin.cs:40. Symmetric to other plugin WithMetrics pins.
        using var plugin = new L2BatchPlugin();
        Assert.ThrowsExactly<ArgumentNullException>(() => plugin.WithMetrics(null!));
    }

    [TestMethod]
    public void Plugin_NameAndDescription_AreNonEmpty()
    {
        // Surfaced in plugin host startup logs; pin so a refactor doesn't accidentally
        // empty either. Same convention as UT_L2BridgePlugin / UT_L2GatewayPlugin /
        // UT_L2ProverPlugin.
        using var plugin = new L2BatchPlugin();
        Assert.IsFalse(string.IsNullOrWhiteSpace(plugin.Name));
        Assert.IsFalse(string.IsNullOrWhiteSpace(plugin.Description));
    }

    [TestMethod]
    public void WithMetrics_AfterSinkWiringUsesNewMetricsSink()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var sink = new DurableSink();
        var metrics = new InMemoryMetrics();
        plugin.WithSealedBatchSink(sink, 1001);

        plugin.WithMetrics(metrics);
        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());

        Assert.AreEqual(1, metrics.GetCounter(MetricNames.BatchesSealed));
    }

    [TestMethod]
    public void WithSealingInputs_RejectsNullAndBindsBlockContext()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        Func<int, IReadOnlyList<CrossChainMessage>> drain = _ => Array.Empty<CrossChainMessage>();
        Func<uint> finalizedHeight = () => 77;
        var committeeHash = DurableSink.RootFor(9);
        Func<UInt256> committee = () => committeeHash;

        Assert.ThrowsExactly<ArgumentNullException>(
            () => plugin.WithSealingInputs(null!, finalizedHeight, committee));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => plugin.WithSealingInputs(drain, null!, committee));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => plugin.WithSealingInputs(drain, finalizedHeight, null!));

        plugin.WithSealingInputs(drain, finalizedHeight, committee);
        var sink = new DurableSink();
        plugin.WithSealedBatchSink(sink, 1001);
        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());

        var context = sink.PersistedBatches.Single().BlockContext;
        Assert.AreEqual(77U, context.L1FinalizedHeight);
        Assert.AreEqual(committeeHash, context.SequencerCommitteeHash);
    }

    [TestMethod]
    public void WithSealingInputs_AfterSinkWiringFailsClosed()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithSealedBatchSink(new DurableSink(), 1001);

        Assert.ThrowsExactly<InvalidOperationException>(() => plugin.WithSealingInputs(
            _ => Array.Empty<CrossChainMessage>(),
            () => 0,
            () => UInt256.Zero));
    }

    [TestMethod]
    public void WithForcedInclusionSource_RejectsNullWrongChainAndLateWiring()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());

        Assert.ThrowsExactly<ArgumentNullException>(
            () => plugin.WithForcedInclusionSource(null!));
        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.WithForcedInclusionSource(new FakeForcedInclusionSource(1002)));

        plugin.WithSealedBatchSink(new DurableSink(), 1001);
        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.WithForcedInclusionSource(new FakeForcedInclusionSource(1001)));
    }

    [TestMethod]
    public void WithSealedBatchSink_RejectsInvalidArgumentsAndSettingsMismatch()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());

        Assert.ThrowsExactly<ArgumentNullException>(
            () => plugin.WithSealedBatchSink(null!, 1001));
        Assert.ThrowsExactly<InvalidDataException>(
            () => plugin.WithSealedBatchSink(new DurableSink(), 0));
        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.WithSealedBatchSink(new DurableSink(), 1002));
    }

    [TestMethod]
    public void WithSealedBatchSink_EnforcesOneImmutableSink()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var first = new DurableSink();
        var second = new DurableSink();
        plugin.WithSealedBatchSink(first, 1001);

        plugin.WithSealedBatchSink(first, 1001);
        Assert.AreEqual(1, first.CheckpointReadCount);
        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.WithSealedBatchSink(second, 1001));

        plugin.RemoveSealedBatchSink(first);
        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.WithSealedBatchSink(second, 1001));
    }

    [TestMethod]
    public void WithSealedBatchSink_UnboundSettingsAdoptChainAndRejectForcedSourceMismatch()
    {
        using (var unbound = new L2BatchPlugin())
        {
            unbound.WithSealedBatchSink(new DurableSink(), 1001);
            unbound.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        }

        using var mismatched = new L2BatchPlugin();
        mismatched.WithForcedInclusionSource(new FakeForcedInclusionSource(1002));
        Assert.ThrowsExactly<InvalidOperationException>(
            () => mismatched.WithSealedBatchSink(new DurableSink(), 1001));
    }

    [TestMethod]
    public void ProcessCommittedBlock_SinkFailureRetriesPendingBeforeLaterBlock()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var sink = new DurableSink { FailBeforePersistOnce = true };
        plugin.WithSealedBatchSink(sink, 1001);

        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        CollectionAssert.AreEqual(new ulong[] { 1 }, sink.AttemptedBatchNumbers.ToArray());
        Assert.AreEqual(0, sink.PersistedBatches.Count);

        plugin.ProcessCommittedBlock(2, 1100, 11, NoTxs());

        CollectionAssert.AreEqual(
            new ulong[] { 1, 1, 2 }, sink.AttemptedBatchNumbers.ToArray());
        Assert.AreEqual(2, sink.PersistedBatches.Count);
        Assert.AreEqual(1UL, sink.PersistedBatches[0].LastBlock);
        Assert.AreEqual(2UL, sink.PersistedBatches[1].FirstBlock);
        Assert.AreEqual(
            DurableSink.RootFor(1), sink.PersistedBatches[1].PreStateRoot);
    }

    [TestMethod]
    public void TryRetryPendingSealedBatch_RetriesWithoutNewBlock()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var sink = new DurableSink { FailBeforePersistOnce = true };
        plugin.WithSealedBatchSink(sink, 1001);

        Assert.IsFalse(plugin.TryRetryPendingSealedBatch());
        Assert.AreEqual(0UL, plugin.LastAcknowledgedBatchNumber);
        Assert.AreEqual(1UL, plugin.NextBatchNumber);
        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        Assert.IsTrue(plugin.HasPendingSealedBatch);
        Assert.AreEqual(1UL, plugin.PendingSealedBatchNumber);
        Assert.AreEqual(1UL, plugin.PendingSealedBatchLastBlock);
        Assert.IsTrue(plugin.IsEnabled);
        Assert.IsTrue(plugin.MaxBlocksPerBatch > 0);
        Assert.IsTrue(plugin.MaxForcedTransactionsPerBatch > 0);
        Assert.IsTrue(plugin.MaxL1MessagesPerBatch > 0);
        Assert.IsTrue(plugin.MaxTransactionsPerBatch > 0);
        Assert.IsTrue(plugin.MaxBatchAgeMillis > 0);
        Assert.IsFalse(plugin.HasOpenBatch);

        Assert.IsTrue(plugin.TryRetryPendingSealedBatch());
        Assert.IsFalse(plugin.HasPendingSealedBatch);
        Assert.IsNull(plugin.PendingSealedBatchNumber);
        Assert.AreEqual(1, sink.PersistedBatches.Count);
        Assert.AreEqual(1UL, sink.Checkpoint!.BatchNumber);
        Assert.AreEqual(1UL, plugin.LastAcknowledgedBatchNumber);
        Assert.AreEqual(1UL, plugin.LastAcknowledgedBlock);
        Assert.AreEqual(2UL, plugin.NextBatchNumber);
        Assert.IsFalse(plugin.TryRetryPendingSealedBatch());
    }

    [TestMethod]
    public void ProcessCommittedBlock_TwoBlockSettings_ReportsOpenBatchRange()
    {
        using var plugin = new L2BatchPlugin(TwoBlockSettings());
        plugin.WithSealedBatchSink(new DurableSink(), 1001);

        Assert.IsFalse(plugin.HasOpenBatch);
        Assert.AreEqual(0, plugin.OpenBatchBlockCount);
        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        Assert.IsTrue(plugin.HasOpenBatch);
        Assert.IsNotNull(plugin.OpenBatchAgeMillis);
        Assert.IsTrue(plugin.OpenBatchAgeMillis >= 0);
        Assert.IsFalse(plugin.IsOpenBatchPastMaxAge);
        Assert.AreEqual(1UL, plugin.OpenBatchFirstBlock);
        Assert.AreEqual(1UL, plugin.OpenBatchLastBlock);
        Assert.AreEqual(1, plugin.OpenBatchBlockCount);
        Assert.AreEqual(0, plugin.OpenBatchL1MessageCount);
        Assert.AreEqual(0, plugin.OpenBatchL2ToL1MessageCount);
        Assert.AreEqual(0, plugin.OpenBatchL2ToL2MessageCount);
        Assert.AreEqual(0, plugin.OpenBatchForcedInclusionCount);
        Assert.AreEqual(0, plugin.OpenBatchWithdrawalCount);
        Assert.AreEqual(1001u, plugin.ConfiguredChainId);
        Assert.IsFalse(plugin.HasPendingSealedBatch);
    }

    [TestMethod]
    public void ProcessCommittedBlock_RetryOfTriggerBlockPersistsPendingWithoutDuplicateBatch()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var sink = new DurableSink { FailBeforePersistOnce = true };
        plugin.WithSealedBatchSink(sink, 1001);

        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());

        Assert.AreEqual(1, sink.PersistedBatches.Count);
        Assert.AreEqual(1UL, sink.Checkpoint!.BatchNumber);
        Assert.AreEqual(1UL, sink.Checkpoint.LastBlock);
    }

    [TestMethod]
    public void ProcessCommittedBlock_OlderThanPendingBatchFailsAfterDurableRetry()
    {
        using var plugin = new L2BatchPlugin(TwoBlockSettings());
        var sink = new DurableSink { FailBeforePersistOnce = true };
        plugin.WithSealedBatchSink(sink, 1001);
        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedBlock(2, 1100, 11, NoTxs()));

        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));

        Assert.AreEqual(1, sink.PersistedBatches.Count);
        Assert.AreEqual(2UL, sink.Checkpoint!.LastBlock);
    }

    [TestMethod]
    public void ProcessCommittedEvent_SinkFaultRecoveredByPendingRetry_DoesNotPropagate()
    {
        // The commit handler's own failure path: metric, one pending-batch retry, no rethrow —
        // the core keeps the plugin running instead of stopping it or the node.
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var sink = new DurableSink { FailBeforePersistOnce = true };
        var metrics = new InMemoryMetrics();
        plugin.WithMetrics(metrics);
        plugin.WithSealedBatchSink(sink, 1001);

        plugin.ProcessCommittedEvent(() => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));

        Assert.AreEqual(1, metrics.GetCounter(MetricNames.BatchOnBlockCommittedError));
        Assert.AreEqual(1, sink.PersistedBatches.Count);
        Assert.AreEqual(1UL, sink.Checkpoint!.BatchNumber);
        Assert.IsFalse(plugin.HasPendingSealedBatch);
    }

    [TestMethod]
    public void ProcessCommittedEvent_RetryAlsoFails_RethrowsOriginalAndKeepsPending()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        var sink = new DurableSink { FailBeforePersistCount = 2 };
        var metrics = new InMemoryMetrics();
        plugin.WithMetrics(metrics);
        plugin.WithSealedBatchSink(sink, 1001);

        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedEvent(() => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs())));

        Assert.AreEqual(1, metrics.GetCounter(MetricNames.BatchOnBlockCommittedError));
        CollectionAssert.AreEqual(new ulong[] { 1, 1 }, sink.AttemptedBatchNumbers.ToArray());
        Assert.AreEqual(0, sink.PersistedBatches.Count);
        Assert.IsTrue(plugin.HasPendingSealedBatch);
    }

    [TestMethod]
    public void ProcessCommittedEvent_DisabledSettings_DoesNotInvokeWork()
    {
        using var plugin = new L2BatchPlugin(new L2BatchSettings
        {
            ChainId = 1001,
            MaxBlocksPerBatch = 1,
            MaxTransactionsPerBatch = 100,
            MaxBatchAgeMillis = int.MaxValue,
            Enabled = false,
        });
        var invoked = false;

        plugin.ProcessCommittedEvent(() => invoked = true);

        Assert.IsFalse(invoked);
    }

    [TestMethod]
    public void ExceptionPolicy_IsStopPluginNotStopNode()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());

        Assert.AreEqual(UnhandledExceptionPolicy.StopPlugin, plugin.CommittedExceptionPolicy);
    }

    [TestMethod]
    public void WireL1MessageInbox_Deposits_ConfirmAfterDurableSeal()
    {
        // Functional completeness: Drain reserves → seal persists → ConfirmConsumed.
        var deposits = new InMemorySharedBridgeDepositSource(1001, L2BridgeHash);
        deposits.Enqueue(DepositRecord(nonce: 7, amount: 1000));
        deposits.Enqueue(DepositRecord(nonce: 8, amount: 2000));

        var sink = new DurableSink();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WireL1MessageInbox(
            chainId: 1001,
            l1FinalizedHeight: static () => 42,
            sequencerCommitteeHash: static () => CommitteeHash,
            deposits: deposits);
        plugin.WithSealedBatchSink(sink, 1001);

        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());

        var batch = sink.PersistedBatches.Single();
        Assert.AreEqual(2, batch.L1Messages.Count);
        Assert.AreEqual(7UL, batch.L1Messages[0].Nonce);
        Assert.AreEqual(8UL, batch.L1Messages[1].Nonce);
        Assert.AreEqual(MessageType.Deposit, batch.L1Messages[0].MessageType);
        Assert.AreEqual(42U, batch.BlockContext.L1FinalizedHeight);
        Assert.AreEqual(0, deposits.Peek(10).Count, "confirmed deposits must leave ready set");
        Assert.AreEqual(0, deposits.Drain(10).Count, "confirmed deposits must not re-drain");
        Assert.AreSame(deposits, plugin.DepositSource);
    }

    [TestMethod]
    public void WireL1MessageInbox_Deposits_ReleaseOnPersistFailureAndRetrySucceeds()
    {
        // Persist failure must ReleaseReservations so the next seal re-includes deposits.
        var deposits = new InMemorySharedBridgeDepositSource(1001, L2BridgeHash);
        deposits.Enqueue(DepositRecord(nonce: 3, amount: 500));

        var sink = new DurableSink { FailBeforePersistOnce = true };
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WireL1MessageInbox(
            chainId: 1001,
            l1FinalizedHeight: static () => 1,
            sequencerCommitteeHash: static () => CommitteeHash,
            deposits: deposits);
        plugin.WithSealedBatchSink(sink, 1001);

        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        Assert.AreEqual(0, sink.PersistedBatches.Count);
        // After release, deposit is ready again (peek) even though not yet confirmed.
        Assert.AreEqual(1, deposits.Peek(10).Count);

        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        Assert.AreEqual(1, sink.PersistedBatches.Count);
        Assert.AreEqual(3UL, sink.PersistedBatches[0].L1Messages.Single().Nonce);
        Assert.AreEqual(0, deposits.Peek(10).Count);
    }

    [TestMethod]
    public void WireL1MessageInbox_RejectsEmptySourcesAndChainMismatch()
    {
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        Assert.ThrowsExactly<ArgumentException>(() =>
            plugin.WireL1MessageInbox(
                1001,
                static () => 1,
                static () => CommitteeHash,
                deposits: null,
                messageRouter: null));

        var wrongChain = new InMemorySharedBridgeDepositSource(2002, L2BridgeHash);
        Assert.ThrowsExactly<ArgumentException>(() =>
            plugin.WireL1MessageInbox(
                1001,
                static () => 1,
                static () => CommitteeHash,
                deposits: wrongChain));
    }

    [TestMethod]
    public void WireL1MessageInbox_Deposits_ScanAtSealDiscoversPending()
    {
        // Production RpcSharedBridgeDepositSource only materializes after ScanAsync.
        // Seal-path FromDeposits must Scan before Drain so L1-finalized deposits enter the batch
        // without a separate operator poll loop.
        var deposits = new ScanGatedDepositSource(1001, L2BridgeHash);
        deposits.Stage(DepositRecord(nonce: 11, amount: 777));
        Assert.AreEqual(0, deposits.Peek(10).Count);

        var sink = new DurableSink();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WireL1MessageInbox(
            chainId: 1001,
            l1FinalizedHeight: static () => 5,
            sequencerCommitteeHash: static () => CommitteeHash,
            deposits: deposits);
        plugin.WithSealedBatchSink(sink, 1001);

        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());

        Assert.IsTrue(deposits.ScanCount >= 1, "seal must scan deposits");
        var batch = sink.PersistedBatches.Single();
        Assert.AreEqual(1, batch.L1Messages.Count);
        Assert.AreEqual(11UL, batch.L1Messages[0].Nonce);
        Assert.AreEqual(0, deposits.Peek(10).Count, "confirmed after durable seal");
    }

    [TestMethod]
    public void WireL1MessageInbox_MessageRouter_SealsInboundMessages()
    {
        // MessageRouter traffic must enter the sealed batch L1 inbox via FromRouter.
        using var router = new InMemoryMessageRouter();
        router.Inbox.Enqueue(L1CallMessage(nonce: 3));
        router.Inbox.Enqueue(L1CallMessage(nonce: 4));

        var sink = new DurableSink();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WireL1MessageInbox(
            chainId: 1001,
            l1FinalizedHeight: static () => 9,
            sequencerCommitteeHash: static () => CommitteeHash,
            messageRouter: router);
        plugin.WithSealedBatchSink(sink, 1001);

        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());

        Assert.AreSame(router, plugin.MessageRouter);
        var batch = sink.PersistedBatches.Single();
        Assert.AreEqual(2, batch.L1Messages.Count);
        Assert.AreEqual(3UL, batch.L1Messages[0].Nonce);
        Assert.AreEqual(4UL, batch.L1Messages[1].Nonce);
        Assert.AreEqual(MessageType.Call, batch.L1Messages[0].MessageType);
        Assert.AreEqual(0, router.Inbox.PendingCount, "reserved messages leave the ready queue");
        Assert.AreEqual(0, router.Inbox.ReservedCount);
        Assert.AreEqual(2, router.Inbox.ConsumedCount, "durable persistence confirms both messages");
    }

    [TestMethod]
    public void WireL1MessageInbox_MessageRouter_ReleasesOnPersistFailureAndRetries()
    {
        using var router = new InMemoryMessageRouter();
        router.Inbox.Enqueue(L1CallMessage(nonce: 3));
        var sink = new DurableSink { FailBeforePersistOnce = true };
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WireL1MessageInbox(
            chainId: 1001,
            l1FinalizedHeight: static () => 9,
            sequencerCommitteeHash: static () => CommitteeHash,
            messageRouter: router);
        plugin.WithSealedBatchSink(sink, 1001);

        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        Assert.AreEqual(1, router.Inbox.PendingCount, "failed persistence must release the reservation");
        Assert.AreEqual(0, router.Inbox.ReservedCount);
        Assert.AreEqual(0, router.Inbox.ConsumedCount);

        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        Assert.AreEqual(3UL, sink.PersistedBatches.Single().L1Messages.Single().Nonce);
        Assert.AreEqual(0, router.Inbox.PendingCount);
        Assert.AreEqual(0, router.Inbox.ReservedCount);
        Assert.AreEqual(1, router.Inbox.ConsumedCount);
    }

    [TestMethod]
    public void WithSealedBatchSink_RestoresDurableConsumptionIntoFreshSources()
    {
        var sink = new DurableSink();
        using (var router = new InMemoryMessageRouter())
        {
            var deposits = new InMemorySharedBridgeDepositSource(1001, L2BridgeHash);
            deposits.Enqueue(DepositRecord(nonce: 2, amount: 100));
            router.Inbox.Enqueue(L1CallMessage(nonce: 3));
            using var plugin = new L2BatchPlugin(OneBlockSettings());
            plugin.WireL1MessageInbox(
                1001, static () => 9, static () => CommitteeHash,
                deposits: deposits, messageRouter: router);
            plugin.WithSealedBatchSink(sink, 1001);
            plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        }

        var restartedDeposits = new InMemorySharedBridgeDepositSource(1001, L2BridgeHash);
        restartedDeposits.Enqueue(DepositRecord(nonce: 2, amount: 100));
        using var restartedRouter = new InMemoryMessageRouter();
        restartedRouter.Inbox.Enqueue(L1CallMessage(nonce: 3));
        using var restartedPlugin = new L2BatchPlugin(OneBlockSettings());
        restartedPlugin.WireL1MessageInbox(
            1001, static () => 9, static () => CommitteeHash,
            deposits: restartedDeposits, messageRouter: restartedRouter);

        restartedPlugin.WithSealedBatchSink(sink, 1001);

        Assert.AreEqual(0, restartedDeposits.Peek(10).Count);
        Assert.AreEqual(0, restartedRouter.Inbox.PendingCount);
        Assert.AreEqual(0, restartedRouter.Inbox.ReservedCount);
        Assert.AreEqual(1, restartedRouter.Inbox.ConsumedCount);
        Assert.IsTrue(restartedRouter.Inbox.HasConsumed(0, 3));
        Assert.AreEqual(1UL, restartedPlugin.LastAcknowledgedBatchNumber);
    }

    [TestMethod]
    public void WireL1MessageInbox_DepositsAndMessageRouter_MergeSorted()
    {
        // Combined inbox: SharedBridge deposits + MessageRouter call messages, sorted by nonce.
        var deposits = new InMemorySharedBridgeDepositSource(1001, L2BridgeHash);
        deposits.Enqueue(DepositRecord(nonce: 2, amount: 100));
        deposits.Enqueue(DepositRecord(nonce: 5, amount: 200));
        using var router = new InMemoryMessageRouter();
        router.Inbox.Enqueue(L1CallMessage(nonce: 3));
        router.Inbox.Enqueue(L1CallMessage(nonce: 4));

        var sink = new DurableSink();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WireL1MessageInbox(
            chainId: 1001,
            l1FinalizedHeight: static () => 1,
            sequencerCommitteeHash: static () => CommitteeHash,
            deposits: deposits,
            messageRouter: router);
        plugin.WithSealedBatchSink(sink, 1001);

        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());

        var batch = sink.PersistedBatches.Single();
        CollectionAssert.AreEqual(
            new ulong[] { 2, 3, 4, 5 },
            batch.L1Messages.Select(m => m.Nonce).ToArray());
        Assert.AreEqual(MessageType.Deposit, batch.L1Messages[0].MessageType);
        Assert.AreEqual(MessageType.Call, batch.L1Messages[1].MessageType);
        Assert.AreSame(deposits, plugin.DepositSource);
        Assert.AreSame(router, plugin.MessageRouter);
        Assert.AreEqual(0, deposits.Peek(10).Count, "deposits confirmed after durable seal");
    }

    [TestMethod]
    public void WireL1MessageInbox_RejectsSecondDistinctMessageRouter()
    {
        using var first = new InMemoryMessageRouter();
        using var second = new InMemoryMessageRouter();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WireL1MessageInbox(
            1001, static () => 1, static () => CommitteeHash, messageRouter: first);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            plugin.WireL1MessageInbox(
                1001, static () => 1, static () => CommitteeHash, messageRouter: second));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ForcedCapture_ReservationLookupCannotReplaceValidatedTransactions(bool replaceHead)
    {
        var entries = new[] { ForcedEntry(5, 0xA1), ForcedEntry(6, 0xA2) };
        var expected = entries.Select(item => item.SerializedTx.ToArray()).ToArray();
        var source = new FakeForcedInclusionSource(1001) { Entries = entries };
        var sink = new DurableSink
        {
            TrackedForcedInclusionNonces = [4],
            OnReservationRead = () =>
            {
                if (replaceHead)
                {
                    entries[0] = ForcedEntry(4, 0xB1);
                    entries[1] = ForcedEntry(5, 0xB2);
                    return;
                }
                var reader = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
                entries[0].TxHash.Deserialize(ref reader);
                if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(entries[1].SerializedTx, out var bytes))
                    bytes.AsSpan().Clear();
            },
        };
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithForcedInclusionSource(source);
        plugin.WithSealedBatchSink(sink, 1001);
        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        var batch = sink.PersistedBatches.Single();
        CollectionAssert.AreEqual(new ulong[] { 5, 6 }, batch.ForcedInclusionNonces.ToArray());
        for (var i = 0; i < expected.Length; i++)
            CollectionAssert.AreEqual(expected[i], batch.Transactions[i].ToArray());
    }

    private sealed class InconsistentForcedPage<T>(int count, T item) : IReadOnlyList<T>
    {
        public int Count => count;
        public T this[int index] => item;
        public IEnumerator<T> GetEnumerator()
        {
            yield return this[0];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(2)]
    public void ForcedCapture_RejectsMisreportedCountBeforeReadingReservations(int reported)
    {
        var source = new FakeForcedInclusionSource(1001)
        {
            Entries = new InconsistentForcedPage<ForcedInclusionEntry>(reported, ForcedEntry(5, 0xA1)),
        };
        var sink = new DurableSink();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithForcedInclusionSource(source);
        plugin.WithSealedBatchSink(sink, 1001);
        Assert.ThrowsExactly<InvalidOperationException>(() => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        Assert.IsNull(sink.LastTrackedForcedInclusionChainId);
        Assert.IsEmpty(sink.PersistedBatches);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(2)]
    public void ForcedCapture_SealerRejectsMisreportedCountAndCanRetry(int reported)
    {
        var entry = ForcedEntry(5, 0xA1);
        var tx = (entry.Nonce, entry.TxHash, entry.SerializedTx);
        var page = new InconsistentForcedPage<(ulong, UInt256, ReadOnlyMemory<byte>)>(reported, tx);
        var retry = false;
        var sealer = new BatchSealer(OneBlockSettings(), new InMemoryMetrics(), () => 0L,
            forcedDrain: _ => retry ? [tx] : page);
        Assert.ThrowsExactly<InvalidOperationException>(() => sealer.OnBlockCommit(1, 1000, 11, NoTxs()));
        Assert.AreEqual(0, sealer.InProgressTxCount);
        retry = true;
        var batch = sealer.OnBlockCommit(1, 1000, 11, NoTxs());
        Assert.IsNotNull(batch);
        Assert.AreEqual(5UL, batch.ForcedInclusions.Single().Nonce);
    }

    [TestMethod]
    public void ForcedCapture_SourceChainMustStayBoundToBatchChain()
    {
        var source = new FakeForcedInclusionSource(1001) { Entries = [ForcedEntry(5, 0xA1)] };
        var sink = new DurableSink();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithForcedInclusionSource(source);
        plugin.WithSealedBatchSink(sink, 1001);
        source.ChainId = 1002;
        Assert.ThrowsExactly<InvalidOperationException>(() => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        Assert.IsNull(source.LastDrainMaximum);
        Assert.IsNull(sink.LastTrackedForcedInclusionChainId);
        Assert.IsEmpty(sink.PersistedBatches);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(102401)]
    public void ForcedCapture_RefusesInvalidLengthBeforeCopyingOrReadingReservations(int length)
    {
        var source = new FakeForcedInclusionSource(1001)
        {
            Entries = [ForcedEntry(5, 0xA1) with { SerializedTx = new byte[length] }],
        };
        var sink = new DurableSink { TrackedForcedInclusionNonces = [5] };
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithForcedInclusionSource(source);
        plugin.WithSealedBatchSink(sink, 1001);
        Assert.ThrowsExactly<InvalidOperationException>(() => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        Assert.IsNull(sink.LastTrackedForcedInclusionChainId);
        Assert.IsEmpty(sink.PersistedBatches);
    }

    [TestMethod]
    public void ForcedInclusion_EmptyQueueSkipsWitnessHistory()
    {
        var source = new FakeForcedInclusionSource(1001);
        var sink = new DurableSink();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithForcedInclusionSource(source);
        plugin.WithSealedBatchSink(sink, 1001);

        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());

        Assert.AreEqual(1, sink.PersistedBatches.Count);
        Assert.IsNull(sink.LastTrackedForcedInclusionChainId);
        Assert.AreEqual(0, source.ConfirmConsumedCount);
    }

    [TestMethod]
    public void ForcedInclusion_TrackedNonFinalHeadDefersWithoutSkippingOrEarlyConsumption()
    {
        var source = new FakeForcedInclusionSource(1001)
        {
            Entries =
            [
                ForcedEntry(1, 0xA1),
                ForcedEntry(2, 0xA2),
                ForcedEntry(3, 0xA3),
            ],
        };
        var sink = new DurableSink
        {
            TrackedForcedInclusionNonces = [1],
        };
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithForcedInclusionSource(source);
        plugin.WithSealedBatchSink(sink, 1001);

        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());

        Assert.AreEqual(1, sink.PersistedBatches.Count, "normal L2 batching may pipeline while head forced tx awaits finality");
        Assert.AreEqual(0, sink.PersistedBatches[0].ForcedInclusionNonces.Count);
        Assert.AreEqual(BatchSealer.MaxForcedTransactionsPerBatch, source.LastDrainMaximum);
        Assert.AreEqual(1001U, sink.LastTrackedForcedInclusionChainId);
        Assert.AreEqual(0, source.ConfirmConsumedCount);
    }

    [TestMethod]
    public void ForcedInclusion_TrackedNonHeadGapFailsClosedWithoutEarlyConsumption()
    {
        var source = new FakeForcedInclusionSource(1001)
        {
            Entries =
            [
                ForcedEntry(1, 0xA1),
                ForcedEntry(2, 0xA2),
            ],
        };
        var sink = new DurableSink
        {
            TrackedForcedInclusionNonces = [2],
        };
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithForcedInclusionSource(source);
        plugin.WithSealedBatchSink(sink, 1001);

        var error = Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));

        StringAssert.Contains(error.Message, "out of FIFO order");
        Assert.AreEqual(0, sink.PersistedBatches.Count);
        Assert.AreEqual(0, source.ConfirmConsumedCount);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ForcedInclusion_SortedReservationsRespectHeadAndRejectLaterGap(bool descending)
    {
        var comparer = descending
            ? Comparer<ulong>.Create((a, b) => b.CompareTo(a))
            : Comparer<ulong>.Default;
        var tracked = ImmutableSortedSet.Create<ulong>(comparer, 0, 2, 500);
        var source = new FakeForcedInclusionSource(1001) { Entries = [ForcedEntry(1, 0xA1)] };
        var sink = new DurableSink { TrackedForcedInclusionNonces = tracked };
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithForcedInclusionSource(source);
        plugin.WithSealedBatchSink(sink, 1001);

        var error = Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        StringAssert.Contains(error.Message, "out of FIFO order");
        Assert.AreEqual(0, sink.PersistedBatches.Count);
    }

    [TestMethod]
    public void ForcedInclusion_SortedReservationsDeferReservedHead()
    {
        var source = new FakeForcedInclusionSource(1001) { Entries = [ForcedEntry(2, 0xA2)] };
        var sink = new DurableSink { TrackedForcedInclusionNonces = ImmutableSortedSet.Create<ulong>(0, 2, 3) };
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithForcedInclusionSource(source);
        plugin.WithSealedBatchSink(sink, 1001);

        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        Assert.AreEqual(0, sink.PersistedBatches.Single().ForcedInclusionNonces.Count);
    }

    [TestMethod]
    public void ForcedInclusion_ReservationBeyondRequestedPrefixStillBlocksUnreservedHead()
    {
        var source = new FakeForcedInclusionSource(1001) { Entries = [ForcedEntry(1, 0xA1)] };
        var sink = new DurableSink { TrackedForcedInclusionNonces = [0, 500] };
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithForcedInclusionSource(source);
        plugin.WithSealedBatchSink(sink, 1001);

        var error = Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));

        StringAssert.Contains(error.Message, "out of FIFO order");
        Assert.AreEqual(0, sink.PersistedBatches.Count);
        Assert.AreEqual(0, source.ConfirmConsumedCount);
    }

    [TestMethod]
    [DataRow(1UL, 3UL)]
    [DataRow(2UL, 1UL)]
    [DataRow(2UL, 2UL)]
    [DataRow(ulong.MaxValue, 0UL)]
    public void ForcedInclusion_RejectsDiscontinuousSourceBeforeReservationLookup(ulong first, ulong next)
    {
        var source = new FakeForcedInclusionSource(1001)
        {
            Entries = [ForcedEntry(first, 0xA1), ForcedEntry(next, 0xA2)],
        };
        var sink = new DurableSink();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithForcedInclusionSource(source);
        plugin.WithSealedBatchSink(sink, 1001);

        Assert.ThrowsExactly<InvalidOperationException>(() => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        Assert.IsNull(sink.LastTrackedForcedInclusionChainId);
        Assert.AreEqual(0, sink.PersistedBatches.Count);
    }

    [TestMethod]
    public void ForcedInclusion_RejectsSourceExceedingLimitBeforeReservationLookup()
    {
        var source = new FakeForcedInclusionSource(1001)
        {
            Entries = Enumerable.Range(0, BatchSealer.MaxForcedTransactionsPerBatch + 1)
                .Select(n => ForcedEntry((ulong)n, 0xA1)).ToArray(),
        };
        var sink = new DurableSink();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithForcedInclusionSource(source);
        plugin.WithSealedBatchSink(sink, 1001);

        Assert.ThrowsExactly<InvalidOperationException>(() => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        Assert.IsNull(sink.LastTrackedForcedInclusionChainId);
        Assert.AreEqual(0, sink.PersistedBatches.Count);
    }

    [TestMethod]
    public void ForcedInclusion_NullEntryFailsClosedWithoutEarlyConsumption()
    {
        var source = new FakeForcedInclusionSource(1001)
        {
            Entries = [null!, ForcedEntry(2, 0xA2)],
        };
        var sink = new DurableSink();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithForcedInclusionSource(source);
        plugin.WithSealedBatchSink(sink, 1001);

        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        Assert.AreEqual(0, sink.PersistedBatches.Count);
        Assert.AreEqual(0, source.ConfirmConsumedCount);
    }

    [TestMethod]
    public void ForcedInclusion_NullDrainResultFailsClosed()
    {
        var source = new FakeForcedInclusionSource(1001) { Entries = null };
        var sink = new DurableSink();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithForcedInclusionSource(source);
        plugin.WithSealedBatchSink(sink, 1001);

        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        Assert.AreEqual(0, sink.PersistedBatches.Count);
    }

    [TestMethod]
    public void Wire_CrashAfterPersistBeforeAck_RestoresNumberBlockAndStateContinuity()
    {
        var sink = new DurableSink { FailAfterPersistOnce = true };
        using (var first = new L2BatchPlugin(OneBlockSettings()))
        {
            first.WithSealedBatchSink(sink, 1001);
            Assert.ThrowsExactly<InvalidOperationException>(
                () => first.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        }
        Assert.AreEqual(1UL, sink.Checkpoint!.BatchNumber);
        Assert.AreEqual(1UL, sink.Checkpoint.LastBlock);

        using var restarted = new L2BatchPlugin(OneBlockSettings());
        restarted.WithSealedBatchSink(sink, 1001);
        restarted.ProcessCommittedBlock(2, 1100, 11, NoTxs());

        Assert.AreEqual(2, sink.CheckpointReadCount);
        Assert.AreEqual(2, sink.PersistedBatches.Count);
        var recoveredBatch = sink.PersistedBatches[1];
        Assert.AreEqual(2UL, recoveredBatch.BatchNumber);
        Assert.AreEqual(2UL, recoveredBatch.FirstBlock);
        Assert.AreEqual(DurableSink.RootFor(1), recoveredBatch.PreStateRoot);
    }

    [TestMethod]
    public void Wire_RestoredCheckpointRejectsDuplicateAndDowntimeGapFailClosed()
    {
        var checkpointRoot = DurableSink.RootFor(3);
        var sink = new DurableSink
        {
            Checkpoint = new SealedBatchCheckpoint(3, 30, checkpointRoot),
        };
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithSealedBatchSink(sink, 1001);

        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedBlock(30, 1000, 11, NoTxs()));
        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedBlock(32, 1200, 11, NoTxs()));
        Assert.AreEqual(0, sink.AttemptedBatchNumbers.Count);

        plugin.ProcessCommittedBlock(31, 1100, 11, NoTxs());
        Assert.AreEqual(4UL, sink.PersistedBatches.Single().BatchNumber);
        Assert.AreEqual(checkpointRoot, sink.PersistedBatches.Single().PreStateRoot);
    }

    [TestMethod]
    public void Wire_EmptyCheckpointRequiresFirstNonGenesisBlock()
    {
        var sink = new DurableSink();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WithSealedBatchSink(sink, 1001);

        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedBlock(2, 1200, 11, NoTxs()));
        Assert.AreEqual(0, sink.AttemptedBatchNumbers.Count);

        plugin.ProcessCommittedBlock(1, 1100, 11, NoTxs());
        Assert.AreEqual(1UL, sink.Checkpoint!.BatchNumber);
        Assert.AreEqual(1UL, sink.Checkpoint.LastBlock);
    }

    [TestMethod]
    public void Wire_EmptyCheckpointUsesAuthenticatedInitialStateRoot()
    {
        var initialStateRoot = DurableSink.RootFor(9);
        var sink = new DurableSink { InitialStateRoot = initialStateRoot };
        using var plugin = new L2BatchPlugin(OneBlockSettings());

        plugin.WithSealedBatchSink(sink, 1001);
        plugin.ProcessCommittedBlock(1, 1100, 11, NoTxs());

        Assert.AreEqual(initialStateRoot, sink.PersistedBatches.Single().PreStateRoot);
    }

    [TestMethod]
    public void WireL1MessageInbox_ForcedDrainFailureAfterL1Drain_ReleasesReservationsAndRetries()
    {
        var deposits = new InMemorySharedBridgeDepositSource(1001, L2BridgeHash);
        deposits.Enqueue(DepositRecord(nonce: 3, amount: 50));
        using var router = new InMemoryMessageRouter();
        var l1Call = L1CallMessage(nonce: 8);
        router.Inbox.Enqueue(l1Call);
        var forced = new ThrowingOnceForcedInclusionSource(1001);
        var sink = new DurableSink();

        using var plugin = new L2BatchPlugin(OneBlockSettings());
        plugin.WireL1MessageInbox(
            1001,
            () => 42u,
            () => CommitteeHash,
            deposits,
            router);
        plugin.WithForcedInclusionSource(forced);
        plugin.WithSealedBatchSink(sink, 1001);

        Assert.ThrowsExactly<InvalidOperationException>(
            () => plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs()));
        Assert.IsFalse(plugin.HasOpenBatch);
        Assert.AreEqual(1, deposits.Peek(10).Count, "deposit reservation must be released after fresh-batch failure");

        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        Assert.AreEqual(1, sink.PersistedBatches.Count);
        Assert.AreEqual(2, sink.PersistedBatches[0].L1Messages.Count);
    }

    [TestMethod]
    public void OnBatchSealed_SubscriberCanReadPluginStatusWithoutLockRecursion()
    {
        var sink = new DurableSink();
        using var plugin = new L2BatchPlugin(OneBlockSettings());
        ulong observedAck = 0;
        bool observedPending = true;
        plugin.OnBatchSealed += (_, batch) =>
        {
            observedAck = plugin.LastAcknowledgedBatchNumber;
            observedPending = plugin.HasPendingSealedBatch;
            Assert.AreEqual(batch.BatchNumber, observedAck);
        };
        plugin.WithSealedBatchSink(sink, 1001);

        plugin.ProcessCommittedBlock(1, 1000, 11, NoTxs());
        Assert.AreEqual(1UL, observedAck);
        Assert.IsFalse(observedPending);
    }

    private sealed class ThrowingOnceForcedInclusionSource(uint chainId) : IForcedInclusionSource
    {
        private bool _threw;
        public uint ChainId { get; } = chainId;

        public ValueTask<IReadOnlyList<ForcedInclusionEntry>> DrainAsync(
            int max,
            CancellationToken cancellationToken = default)
        {
            if (!_threw)
            {
                _threw = true;
                throw new InvalidOperationException("forced inclusion RPC blip");
            }
            return ValueTask.FromResult<IReadOnlyList<ForcedInclusionEntry>>([]);
        }

        public ValueTask ConfirmConsumedAsync(ulong nonce, CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;

        public ValueTask<bool> HasOverdueEntryAsync(uint nowUnixSeconds, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(false);
    }

    private static readonly UInt160 L2BridgeHash = UInt160.Parse("0x" + new string('e', 40));
    private static readonly UInt160 AssetHash = UInt160.Parse("0x" + new string('a', 40));
    private static readonly UInt160 AliceHash = UInt160.Parse("0x" + new string('b', 40));
    private static readonly UInt256 CommitteeHash = UInt256.Parse("0x" + new string('c', 64));

    private static SharedBridgeDepositRecord DepositRecord(ulong nonce, int amount) => new()
    {
        Asset = AssetHash,
        Recipient = AliceHash,
        Sender = AliceHash,
        Nonce = nonce,
        Amount = amount,
    };

    private static CrossChainMessage L1CallMessage(ulong nonce) => MessageBuilder.Build(
        sourceChainId: 0,
        targetChainId: 1001,
        nonce: nonce,
        sender: AliceHash,
        receiver: L2BridgeHash,
        messageType: MessageType.Call,
        payload: new byte[] { 0xCA, (byte)nonce });

    private static L2BatchSettings OneBlockSettings() => new()
    {
        ChainId = 1001,
        MaxBlocksPerBatch = 1,
        MaxTransactionsPerBatch = 100,
        MaxBatchAgeMillis = int.MaxValue,
        Enabled = true,
    };

    private static L2BatchSettings TwoBlockSettings() => new()
    {
        ChainId = 1001,
        MaxBlocksPerBatch = 2,
        MaxTransactionsPerBatch = 100,
        MaxBatchAgeMillis = int.MaxValue,
        Enabled = true,
    };

    private static IEnumerable<byte[]> NoTxs() => Array.Empty<byte[]>();

    private static ForcedInclusionEntry ForcedEntry(ulong nonce, byte value)
    {
        // BatchBuilder validates the drain hash against the encoded bytes using the canonical
        // transaction id, so the entry must carry a parseable transaction and TransactionHasher's
        // digest over it.
        var transaction = new Neo.Network.P2P.Payloads.Transaction
        {
            Nonce = (uint)nonce,
            SystemFee = 1_000_000,
            NetworkFee = 1_000_000,
            ValidUntilBlock = 1_000,
            Signers =
            [
                new Neo.Network.P2P.Payloads.Signer
                {
                    Account = UInt160.Parse("0x" + new string('a', 40)),
                    Scopes = Neo.Network.P2P.Payloads.WitnessScope.CalledByEntry,
                },
            ],
            Attributes = Array.Empty<Neo.Network.P2P.Payloads.TransactionAttribute>(),
            Script = new[] { value },
            Witnesses =
            [
                new Neo.Network.P2P.Payloads.Witness
                {
                    InvocationScript = Array.Empty<byte>(),
                    VerificationScript = Array.Empty<byte>(),
                },
            ],
        };
        var serialized = Neo.Extensions.IO.ISerializableExtensions.ToArray(transaction);
        return new ForcedInclusionEntry
        {
            Nonce = nonce,
            Sender = UInt160.Zero,
            TxHash = TransactionHasher.Hash(serialized),
            SerializedTx = serialized,
            DeadlineUnixSeconds = 1000,
        };
    }

    private sealed class DurableSink : ISealedBatchSink
    {
        public IReadOnlyList<CrossChainMessage>? DurableOverride { get; init; }
        public Action? BeforePersist { get; set; }
        public bool FailBeforePersistOnce { get; init; }
        public int FailBeforePersistCount { get; init; }
        public bool FailAfterPersistOnce { get; init; }
        public SealedBatchCheckpoint? Checkpoint { get; set; }
        public int CheckpointReadCount { get; private set; }
        public List<ulong> AttemptedBatchNumbers { get; } = new();
        public List<SealedBatch> PersistedBatches { get; } = new();
        public IReadOnlyCollection<ulong> TrackedForcedInclusionNonces { get; init; } = [];
        public Action? OnReservationRead { get; init; }
        public UInt256 InitialStateRoot { get; init; } = UInt256.Zero;
        public uint? LastTrackedForcedInclusionChainId { get; private set; }

        private bool _failedBefore;
        private int _failuresBefore;
        private bool _failedAfter;

        public ValueTask<UInt256> GetInitialStateRootAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(InitialStateRoot);
        }

        public ValueTask<UInt256> PersistAsync(
            SealedBatch batch,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AttemptedBatchNumbers.Add(batch.BatchNumber);
            BeforePersist?.Invoke();
            if (FailBeforePersistOnce && !_failedBefore)
            {
                _failedBefore = true;
                throw new InvalidOperationException("sink unavailable before persistence");
            }
            if (_failuresBefore < FailBeforePersistCount)
            {
                _failuresBefore++;
                throw new InvalidOperationException("sink unavailable before persistence");
            }

            if (Checkpoint?.BatchNumber == batch.BatchNumber)
            {
                if (Checkpoint.LastBlock != batch.LastBlock)
                    throw new InvalidOperationException("idempotent batch retry changed block range");
                return ValueTask.FromResult(Checkpoint.PostStateRoot);
            }
            var expectedBatch = Checkpoint is null ? 1UL : Checkpoint.BatchNumber + 1;
            if (batch.BatchNumber != expectedBatch)
                throw new InvalidOperationException("sink observed a batch-number gap");
            if (Checkpoint is not null)
            {
                if (batch.FirstBlock != Checkpoint.LastBlock + 1)
                    throw new InvalidOperationException("sink observed a block gap");
                if (!batch.PreStateRoot.Equals(Checkpoint.PostStateRoot))
                    throw new InvalidOperationException("sink observed a state-root gap");
            }
            else if (!batch.PreStateRoot.Equals(InitialStateRoot))
            {
                throw new InvalidOperationException(
                    "sink observed a genesis state-root mismatch");
            }

            var postStateRoot = RootFor(batch.BatchNumber);
            PersistedBatches.Add(batch);
            Checkpoint = new SealedBatchCheckpoint(
                batch.BatchNumber, batch.LastBlock, postStateRoot);
            if (FailAfterPersistOnce && !_failedAfter)
            {
                _failedAfter = true;
                throw new InvalidOperationException("process stopped after persistence");
            }
            return ValueTask.FromResult(postStateRoot);
        }

        public ValueTask<SealedBatchCheckpoint?> GetLatestCheckpointAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CheckpointReadCount++;
            return ValueTask.FromResult(Checkpoint);
        }

        public ValueTask<IReadOnlyList<CrossChainMessage>> GetDurableL1MessagesAsync(
            uint chainId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyList<CrossChainMessage>>(
                DurableOverride ?? PersistedBatches.SelectMany(batch => batch.L1Messages).ToArray());
        }

        public ValueTask<IReadOnlyCollection<ulong>> GetTrackedForcedInclusionNoncesAsync(
            uint chainId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastTrackedForcedInclusionChainId = chainId;
            OnReservationRead?.Invoke();
            return ValueTask.FromResult(TrackedForcedInclusionNonces);
        }

        public static UInt256 RootFor(ulong batchNumber)
        {
            var bytes = new byte[UInt256.Length];
            bytes[0] = checked((byte)(0x60 + batchNumber));
            return new UInt256(bytes);
        }
    }

    private sealed class FakeForcedInclusionSource(uint chainId) : IForcedInclusionSource
    {
        public uint ChainId { get; set; } = chainId;

        public IReadOnlyList<ForcedInclusionEntry>? Entries { get; init; } = [];

        public int? LastDrainMaximum { get; private set; }

        public int ConfirmConsumedCount { get; private set; }

        public ValueTask<IReadOnlyList<ForcedInclusionEntry>> DrainAsync(
            int max,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastDrainMaximum = max;
            return ValueTask.FromResult(Entries!);
        }

        public ValueTask ConfirmConsumedAsync(
            ulong nonce,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ConfirmConsumedCount++;
            return ValueTask.CompletedTask;
        }

        public ValueTask<bool> HasOverdueEntryAsync(
            uint nowUnixSeconds,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(false);
        }
    }

    /// <summary>
    /// Staged deposits become ready only after <see cref="ScanAsync"/> — mirrors production
    /// event discovery without spinning an L1 RPC stub.
    /// </summary>
    private sealed class ScanGatedDepositSource : ISharedBridgeDepositSource
    {
        private readonly InMemorySharedBridgeDepositSource _inner;
        private readonly List<SharedBridgeDepositRecord> _staged = new();

        public ScanGatedDepositSource(uint chainId, UInt160 l2BridgeHash)
        {
            _inner = new InMemorySharedBridgeDepositSource(chainId, l2BridgeHash);
        }

        public uint ChainId => _inner.ChainId;
        public int ScanCount { get; private set; }

        public void Stage(SharedBridgeDepositRecord record) => _staged.Add(record);

        public ValueTask<int> ScanAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ScanCount++;
            foreach (var record in _staged)
                _inner.Enqueue(record);
            var count = _staged.Count;
            _staged.Clear();
            return ValueTask.FromResult(count);
        }

        public IReadOnlyList<CrossChainMessage> Peek(int maxMessages) => _inner.Peek(maxMessages);

        public IReadOnlyList<CrossChainMessage> Drain(int maxMessages) => _inner.Drain(maxMessages);

        public Action? BeforeConfirm { get; set; }
        public bool RejectRelease { get; set; }

        public void ConfirmConsumed(ulong nonce)
        {
            BeforeConfirm?.Invoke();
            _inner.ConfirmConsumed(nonce);
        }

        public void ReleaseReservations(IEnumerable<ulong> nonces)
        {
            if (RejectRelease) throw new IOException("release unavailable");
            _inner.ReleaseReservations(nonces);
        }
    }
}
