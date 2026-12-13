using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Neo.L2.State;

namespace Neo.L2.Messaging.UnitTests;

[TestClass]
public sealed class UT_Outbox
{
    private static UInt160 Addr(byte tag) => new(Enumerable.Repeat(tag, UInt160.Length).ToArray());

    private static CrossChainMessage Call(ulong nonce, uint target = 0, uint source = 1001, byte sender = 1,
        byte payload = 42) => MessageBuilder.Build(source, target, nonce, Addr(sender), Addr(2),
            MessageType.Call, new byte[] { payload });

    [TestMethod]
    public async Task EnqueueOutbound_InvalidTailPreservesBothRootsCountsAndMetrics()
    {
        var metrics = new InMemoryMetrics();
        var box = new L2Outbox(metrics);
        using var router = new InMemoryMessageRouter(outbox: box);
        await router.EnqueueOutboundAsync([Call(1), Call(2, 2002)]);
        var first = box.L2ToL1Root;
        var second = box.L2ToL2Root;
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() =>
            router.EnqueueOutboundAsync([Call(3), Call(4, 2002), null!]).AsTask());
        Assert.AreEqual(1, box.L2ToL1Count);
        Assert.AreEqual(1, box.L2ToL2Count);
        Assert.AreEqual(first, box.L2ToL1Root);
        Assert.AreEqual(second, box.L2ToL2Root);
        Assert.AreEqual(2L, metrics.GetCounter(MetricNames.MessagesEmitted));

        await router.EnqueueOutboundAsync([Call(3), Call(4, 2002)]);
        Assert.AreEqual(4L, metrics.GetCounter(MetricNames.MessagesEmitted));
        Assert.IsTrue(box.L2ToL1Tree.GetProof(1).Verify(box.L2ToL1Root));
        Assert.IsTrue(box.L2ToL2Tree.GetProof(1).Verify(box.L2ToL2Root));
    }

    [TestMethod]
    public async Task EnqueueOutbound_CancellationDuringSelectionCannotPublishAPrefix()
    {
        using var router = new InMemoryMessageRouter();
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            router.EnqueueOutboundAsync(new CancellingList(cancel), cancel.Token).AsTask());
        Assert.AreEqual(0, router.Outbox.L2ToL1Count);
        Assert.AreEqual(0, router.Outbox.L2ToL2Count);
    }

    private sealed class CancellingList(CancellationTokenSource cancel) : IReadOnlyList<CrossChainMessage>
    {
        public int Count => 2;
        public CrossChainMessage this[int index]
        {
            get
            {
                if (index == 1) cancel.Cancel();
                return Call((ulong)index + 1);
            }
        }
        public IEnumerator<CrossChainMessage> GetEnumerator()
        {
            for (var i = 0; i < Count; i++) yield return this[i];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [TestMethod]
    [DataRow("source")]
    [DataRow("self")]
    [DataRow("nonce")]
    [DataRow("sender")]
    [DataRow("receiver")]
    [DataRow("hash")]
    public void Add_InvalidOutboundIdentityDoesNotChangeTheTree(string field)
    {
        var box = new L2Outbox();
        var invalid = field switch
        {
            "source" => Call(1, 2002, source: 0),
            "self" => Call(1) with { TargetChainId = 1001 },
            "nonce" => Call(0),
            "sender" => Call(1) with { Sender = UInt160.Zero },
            "receiver" => Call(1) with { Receiver = UInt160.Zero },
            _ => Call(1) with { Payload = new byte[] { 99 } },
        };
        if (field != "hash") invalid = invalid with { MessageHash = MessageHasher.HashMessage(invalid) };
        Assert.ThrowsExactly<InvalidDataException>(() => box.Add(invalid));
        Assert.AreEqual(0, box.L2ToL1Count + box.L2ToL2Count);
        Assert.AreEqual(0, box.Add(Call(1)));
    }

    [TestMethod]
    public async Task EnqueueOutbound_DuplicateAndConflictingSlotsLeaveOriginalIndexIntact()
    {
        using var router = new InMemoryMessageRouter();
        var box = router.Outbox;
        var first = Call(1);
        box.Add(first);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            router.EnqueueOutboundAsync([Call(2), first]).AsTask());
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            router.EnqueueOutboundAsync([Call(2), Call(2, payload: 71)]).AsTask());
        Assert.ThrowsExactly<InvalidDataException>(() => box.Add(Call(1, payload: 11)));
        Assert.AreEqual(1, box.L2ToL1Count);
        Assert.IsTrue(box.L2ToL1Tree.TryGetIndex(first.MessageHash, out var index));
        Assert.AreEqual(0, index);
        Assert.AreEqual(first.MessageHash, box.L2ToL1Root);
        await router.EnqueueOutboundAsync([Call(1, 2002), Call(1, sender: 2)]);
        Assert.AreEqual(2, box.L2ToL1Count);
        Assert.AreEqual(1, box.L2ToL2Count);
    }

    [TestMethod]
    public async Task EnqueueOutbound_MixedSourceFailureDoesNotBindAFreshOutbox()
    {
        using var router = new InMemoryMessageRouter();
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            router.EnqueueOutboundAsync([Call(1), Call(2, source: 1002)]).AsTask());
        var box = router.Outbox;
        Assert.AreEqual(0, box.Add(Call(1, source: 1002)));
        Assert.ThrowsExactly<InvalidDataException>(() => box.Add(Call(2)));
    }

    [TestMethod]
    public async Task EnqueueOutbound_ConcurrentWritersPublishMatchingOrderedTrees()
    {
        const int writers = 32;
        var metrics = new InMemoryMetrics();
        var box = new L2Outbox(1001, metrics);
        using var router = new InMemoryMessageRouter(outbox: box);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobs = Enumerable.Range(1, writers).Select(async n =>
        {
            var nonce = 2UL * (ulong)n;
            var messages = new[] { Call(nonce), Call(nonce, 22), Call(nonce + 1), Call(nonce + 1, 22) };
            await start.Task;
            await router.EnqueueOutboundAsync(messages);
            return box.GetSnapshot();
        }).ToArray();
        start.SetResult();
        var snapshots = await Task.WhenAll(jobs);

        var l1 = box.L2ToL1Tree;
        var l2 = box.L2ToL2Tree;
        Assert.AreEqual(writers * 2, l1.Count);
        Assert.AreEqual(writers * 2, l2.Count);
        Assert.AreEqual(writers * 4L, metrics.GetCounter(MetricNames.MessagesEmitted));
        var hashes1 = new List<UInt256>();
        var hashes2 = new List<UInt256>();
        var seen = new HashSet<ulong>();
        for (var i = 0; i < l1.Count; i++)
        {
            var first = l1.GetMessage(i);
            var second = l2.GetMessage(i);
            Assert.IsTrue(seen.Add(first.Nonce));
            Assert.AreEqual(first.Nonce, second.Nonce);
            if (i % 2 == 1) Assert.AreEqual(l1.GetMessage(i - 1).Nonce + 1, first.Nonce);
            hashes1.Add(first.MessageHash);
            hashes2.Add(second.MessageHash);
            Assert.IsTrue(l1.GetProof(i).Verify(l1.Root));
            Assert.IsTrue(l2.GetProof(i).Verify(l2.Root));
        }
        foreach (var view in snapshots)
        {
            Assert.AreEqual(view.L2ToL1Count, view.L2ToL2Count);
            Assert.AreEqual(0, view.L2ToL1Count % 2);
            Assert.AreEqual(MerkleTree.ComputeRoot(hashes1.Take(view.L2ToL1Count).ToArray()), view.L2ToL1Root);
            Assert.AreEqual(MerkleTree.ComputeRoot(hashes2.Take(view.L2ToL2Count).ToArray()), view.L2ToL2Root);
        }
    }

    [TestMethod]
    public async Task EnqueueOutbound_OverlappingWritesCommitExactlyOneWholeGroup()
    {
        var box = new L2Outbox(1001);
        using var router = new InMemoryMessageRouter(outbox: box);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writers = Enumerable.Range(1, 24).Select(async n =>
        {
            await start.Task;
            try
            {
                await router.EnqueueOutboundAsync([Call((ulong)n, 22), Call(1, payload: (byte)n)]);
                return n;
            }
            catch (InvalidDataException)
            {
                return 0;
            }
        }).ToArray();
        start.SetResult();
        var winner = (await Task.WhenAll(writers)).Single(n => n != 0);
        Assert.AreEqual(new L2OutboxSnapshot(1, 1, Call(1, payload: (byte)winner).MessageHash,
            Call((ulong)winner, 22).MessageHash), box.GetSnapshot());
    }

    [TestMethod]
    public void AddRange_PublishedSnapshotsCannotChangeReplayKeysOrRoots()
    {
        var box = new L2Outbox();
        var input = Call(11);
        box.AddRange([input, Call(12, 22)]);
        var expected = box.GetSnapshot();
        var edited = box.GetSnapshot();
        var reader = new Neo.IO.MemoryReader(new byte[UInt160.Length + 3 * UInt256.Length]);
        input.Sender.Deserialize(ref reader);
        input.MessageHash.Deserialize(ref reader);
        edited.L2ToL1Root.Deserialize(ref reader);
        edited.L2ToL2Root.Deserialize(ref reader);
        Assert.ThrowsExactly<InvalidDataException>(() => box.Add(Call(11, payload: 99)));
        Assert.AreEqual(expected, box.GetSnapshot());
        Assert.AreEqual(Call(11), box.L2ToL1Tree.GetMessage(0));
    }

    [TestMethod]
    public void Outbox_ProofViewsCannotBypassRoutingAndAccounting()
    {
        var box = new L2Outbox();
        Assert.ThrowsExactly<InvalidOperationException>(() => box.L2ToL1Tree.Add(Call(1, 2002)));
        Assert.ThrowsExactly<InvalidOperationException>(() => box.L2ToL2Tree.Add(Call(2)));
        Assert.AreEqual(0, box.L2ToL1Count + box.L2ToL2Count);
    }
}
