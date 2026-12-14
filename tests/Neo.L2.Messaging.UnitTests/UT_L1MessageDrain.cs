using Neo.L2.Bridge;
using Neo.L2.State;

namespace Neo.L2.Messaging.UnitTests;

[TestClass]
public class UT_L1MessageDrain
{
    private static CrossChainMessage Msg(
        uint source,
        ulong nonce,
        byte tag = 1,
        MessageType type = MessageType.Deposit)
    {
        var message = new CrossChainMessage
        {
            SourceChainId = source,
            TargetChainId = 1001,
            Nonce = nonce,
            Sender = UInt160.Parse("0x" + new string('1', 40)),
            Receiver = UInt160.Parse("0x" + new string('2', 40)),
            MessageType = type,
            Payload = new byte[] { tag },
            MessageHash = UInt256.Zero,
        };
        return message with { MessageHash = MessageHasher.HashMessage(message) };
    }

    [TestMethod]
    public async Task Callback_AsyncSourceCannotWaitForItsOwnDrain()
    {
        Func<int, IReadOnlyList<CrossChainMessage>>? drain = null;
        Task<bool>? nested = null;
        var finished = false;
        var calls = 0;
        drain = L1MessageDrain.CombineWithRollback((_ =>
        {
            if (++calls == 1)
            {
                nested = Task.Run(() =>
                {
                    try { drain!(1); return false; }
                    catch (InvalidOperationException) { return true; }
                });
                finished = nested.Wait(TimeSpan.FromSeconds(2));
            }
            return [Msg(0, 1)];
        }, null));
        Assert.AreEqual(1, drain(1).Count);
        Assert.IsNotNull(nested);
        var rejected = await nested.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(finished, "Source waited for the blocked draining thread");
        Assert.IsTrue(rejected);
        Assert.AreEqual(1, calls);
        Assert.AreEqual(1, drain(1).Count);
        Assert.AreEqual(2, calls);
    }

    private sealed class BrokenSelection(CrossChainMessage item, int count) : IReadOnlyList<CrossChainMessage>
    {
        public int Count => count;
        public CrossChainMessage this[int index] => throw new IOException("index unavailable");
        public IEnumerator<CrossChainMessage> GetEnumerator() { yield return item; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [TestMethod]
    public void CombinedDrain_RegistersReleaseBeforeReadingSourceItems()
    {
        var item = Msg(0, 1);
        var released = new List<CrossChainMessage>();
        var count = int.MaxValue;
        var drain = L1MessageDrain.CombineWithRollback(
            (_ => new BrokenSelection(item, count), released.AddRange));
        Assert.ThrowsExactly<InvalidOperationException>(() => drain(1));
        count = 1;
        Assert.ThrowsExactly<IOException>(() => drain(1));
        CollectionAssert.AreEqual(new[] { item, item }, released);
    }

    [TestMethod]
    public void FromRouter_ValidatesQuotaBeforePolling()
    {
        var router = new InMemoryMessageRouter();
        var drain = L1MessageDrain.FromRouter(router, 1001);
        router.Dispose();
        Assert.AreEqual(0, drain(0).Count);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => drain(-1));
        Assert.ThrowsExactly<ObjectDisposedException>(() => drain(1));
    }

    [TestMethod]
    public void CombinedDrain_SnapshotsEachSourceBeforePollingNext()
    {
        var first = Msg(0, 4);
        var drain = L1MessageDrain.Combine(
            _ => [first],
            _ =>
            {
                System.Runtime.InteropServices.MemoryMarshal.AsMemory(first.Payload).Span.Clear();
                return [Msg(0, 5)];
            });
        var messages = drain(4);
        Assert.AreEqual(Msg(0, 4), messages[0]);
        Assert.AreEqual(MessageHasher.HashMessage(messages[0]), messages[0].MessageHash);
    }

    [TestMethod]
    public void CombinedDrain_RollbackUsesIndependentReservationIdentities()
    {
        var batch = new[] { Msg(0, 4) };
        CrossChainMessage? released = null;
        var drain = L1MessageDrain.CombineWithRollback(
            (_ => batch, messages => released = messages.Single()),
            (_ =>
            {
                System.Runtime.InteropServices.MemoryMarshal.AsMemory(batch[0].Payload).Span.Clear();
                batch[0] = Msg(0, 8);
                throw new InvalidOperationException("reader");
            }, null));
        Assert.ThrowsExactly<InvalidOperationException>(() => drain(2));
        Assert.AreEqual(Msg(0, 4), released);
    }

    [TestMethod]
    public void CombinedDrain_RetriesOnlyFailedReleasesBeforeReservingAgain()
    {
        var calls = new List<string>();
        var fail = true;
        var drain = L1MessageDrain.CombineWithRollback(
            (_ => { calls.Add("first"); return [Msg(0, 1)]; }, _ => calls.Add("released-first")),
            (_ => { calls.Add("second"); return [Msg(0, 2)]; }, items =>
            {
                calls.Add($"release-{items[0].Payload.Span[0]}");
                System.Runtime.InteropServices.MemoryMarshal.AsMemory(items[0].Payload).Span.Clear();
                if (fail) throw new System.IO.IOException("release");
            }
        ),
            (_ => fail ? throw new InvalidDataException("poll") : [], null));

        var error = Assert.ThrowsExactly<AggregateException>(() => drain(6));
        CollectionAssert.AreEqual(new[] { "poll", "release" },
            error.InnerExceptions.Select(e => e.Message).ToArray());
        Assert.ThrowsExactly<AggregateException>(() => drain(6));
        Assert.AreEqual(0, drain(0).Count);
        fail = false;
        Assert.AreEqual(2, drain(6).Count);
        CollectionAssert.AreEqual(
            new[] { "first", "second", "release-1", "released-first", "release-1", "release-1", "first", "second" },
            calls);
    }

    [TestMethod]
    public void Combine_NeverOverfetchesReservedCapacity()
    {
        var requested = new List<int>();
        var drain = L1MessageDrain.Combine(
            max => { requested.Add(max); return Enumerable.Range(1, max).Select(n => Msg(0, (ulong)n)).ToArray(); },
            max => { requested.Add(max); return Enumerable.Range(100, max).Select(n => Msg(0, (ulong)n, type: MessageType.Call)).ToArray(); });

        var result = drain(5);
        Assert.AreEqual(5, result.Count);
        Assert.AreEqual(5, requested.Sum(), "combined reservation requests must not exceed global capacity");
    }

    [TestMethod]
    public void Combine_MergesSortsAndCaps()
    {
        var drain = L1MessageDrain.Combine(
            max => new[] { Msg(0, 3), Msg(0, 1) }.OrderBy(static m => m.Nonce).Take(max).ToArray(),
            max => new[] { Msg(0, 2) }.OrderBy(static m => m.Nonce).Take(max).ToArray());

        var result = drain(2);
        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(1UL, result[0].Nonce);
        Assert.AreEqual(2UL, result[1].Nonce);
    }

    [TestMethod]
    public void Combine_RejectsForgedMessageHash()
    {
        var forged = Msg(0, 9) with { MessageHash = UInt256.Parse("0x" + new string('f', 64)) };
        var drain = L1MessageDrain.Combine(_ => new[] { forged });
        Assert.ThrowsExactly<InvalidDataException>(() => drain(1));
    }

    [TestMethod]
    public void Combine_RejectsNullDrainResult()
    {
        var drain = L1MessageDrain.Combine(_ => null!);
        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => drain(1));
        StringAssert.Contains(ex.Message, "returned null");
    }

    [TestMethod]
    public void Combine_AcceptsDepositAndRouterAtSameNonce()
    {
        // SharedBridge and MessageRouter each start their own per-chain counter at 1, so equal
        // nonces under sourceChainId=0 are normal and must not halt the chain (C1).
        var deposit = Msg(0, 1, tag: 0xD0);
        var routed = Msg(0, 1, tag: 0xA1, type: MessageType.Call);

        var result = L1MessageDrain.Combine(_ => new[] { deposit }, _ => new[] { routed })(10);

        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(MessageType.Deposit, result[0].MessageType);
        Assert.AreEqual(MessageType.Call, result[1].MessageType);
    }

    [TestMethod]
    public void Combine_RejectsDuplicateDepositSlotAcrossDrains()
    {
        var drain = L1MessageDrain.Combine(
            _ => new[] { Msg(0, 7, tag: 1) },
            _ => new[] { Msg(0, 7, tag: 2) });
        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => drain(10));
        StringAssert.Contains(ex.Message, "claim slot (0, 7)");
    }

    [TestMethod]
    public void Combine_RejectsConflictingCallSlotsAndReleasesBothSources()
    {
        var released = new List<byte>();
        var drain = L1MessageDrain.CombineWithRollback(
            (_ => [Msg(0, 7, tag: 1, type: MessageType.Call)], items => released.Add(items[0].Payload.Span[0])),
            (_ => [Msg(0, 7, tag: 2, type: MessageType.Call)], items => released.Add(items[0].Payload.Span[0])));
        Assert.ThrowsExactly<InvalidOperationException>(() => drain(10));
        CollectionAssert.AreEqual(new byte[] { 2, 1 }, released);
    }

    [TestMethod]
    public void Combine_RejectsSameMessageFromTwoDrains()
    {
        var drain = L1MessageDrain.Combine(
            _ => new[] { Msg(0, 4, tag: 9) },
            _ => new[] { Msg(0, 4, tag: 9) });
        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => drain(10));
        StringAssert.Contains(ex.Message, "duplicate L1 inbox message");
    }

    [TestMethod]
    public void Combine_OrdersTiedNonceIndependentlyOfDrainOrder()
    {
        var deposit = Msg(0, 1, tag: 0xD0);
        var routed = Msg(0, 1, tag: 0xA1, type: MessageType.Call);
        var generic = Msg(0, 1, tag: 0xB0, type: MessageType.Event);

        var forward = L1MessageDrain.Combine(
            _ => new[] { deposit }, _ => new[] { routed }, _ => new[] { generic })(10);
        var reversed = L1MessageDrain.Combine(
            _ => new[] { generic }, _ => new[] { routed }, _ => new[] { deposit })(10);

        CollectionAssert.AreEqual(forward.ToArray(), reversed.ToArray(),
            "three same-slot messages must merge into one reproducible sequence");
    }

    [TestMethod]
    public void Combine_RejectsEmptyAndNullEntries()
    {
        Assert.ThrowsExactly<ArgumentException>(() => L1MessageDrain.Combine());
        Assert.ThrowsExactly<ArgumentNullException>(() => L1MessageDrain.Combine(null!));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => L1MessageDrain.Combine(max => Array.Empty<CrossChainMessage>(), null!));
    }

    [TestMethod]
    public void FromDeposits_ScansThenDrains()
    {
        // Seal-path composition must discover finalized deposits before reserving them.
        var source = new ScanGatedDepositSource(1001);
        source.Stage(Msg(0, 9, tag: 0xAB));
        Assert.AreEqual(0, source.Peek(10).Count, "staged deposits are invisible until Scan");

        var drain = L1MessageDrain.FromDeposits(source);
        var drained = drain(10);

        Assert.AreEqual(1, source.ScanCount);
        Assert.AreEqual(1, drained.Count);
        Assert.AreEqual(9UL, drained[0].Nonce);
        Assert.AreEqual(0, source.Peek(10).Count, "drain reserves after scan");
    }

    [TestMethod]
    public void FromDeposits_ZeroQuotaSkipsScanning()
    {
        var source = new ScanGatedDepositSource(1001);
        var drain = L1MessageDrain.FromDeposits(source);
        Assert.AreEqual(0, drain(0).Count);
        Assert.AreEqual(0, source.ScanCount);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => drain(-1));
        Assert.AreEqual(0, source.ScanCount);
    }

    [TestMethod]
    public void FromDeposits_RejectsNullSource()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => L1MessageDrain.FromDeposits(null!));
    }

    [TestMethod]
    public void CombineWithRollback_RollsBackPriorDrainsWhenLaterDrainThrows()
    {
        var rolledBack = new List<ulong>();
        var drain = L1MessageDrain.CombineWithRollback(
            (
                _ => new[] { Msg(0, 11), Msg(0, 12) },
                items => rolledBack.AddRange(items.Select(m => m.Nonce))
            ),
            (
                _ => throw new InvalidOperationException("second drain failed"),
                _ => Assert.Fail("second rollback must not be invoked when drain threw")
            ));

        Assert.ThrowsExactly<InvalidOperationException>(() => drain(10));
        CollectionAssert.AreEqual(new[] { 11UL, 12UL }, rolledBack);
    }

    /// <summary>
    /// Deposit source that only materializes staged messages on <see cref="ScanAsync"/>,
    /// matching production <c>RpcSharedBridgeDepositSource</c> discovery semantics.
    /// </summary>
    private sealed class ScanGatedDepositSource(uint chainId) : ISharedBridgeDepositSource
    {
        private readonly List<CrossChainMessage> _staged = new();
        private readonly List<CrossChainMessage> _ready = new();
        private readonly List<CrossChainMessage> _reserved = new();

        public uint ChainId { get; } = chainId;
        public int ScanCount { get; private set; }

        public void Stage(CrossChainMessage message) => _staged.Add(message);

        public ValueTask<int> ScanAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ScanCount++;
            _ready.AddRange(_staged);
            var count = _staged.Count;
            _staged.Clear();
            return ValueTask.FromResult(count);
        }

        public IReadOnlyList<CrossChainMessage> Peek(int maxMessages)
            => _ready.Take(maxMessages).ToArray();

        public IReadOnlyList<CrossChainMessage> Drain(int maxMessages)
        {
            var take = _ready.Take(maxMessages).ToArray();
            _ready.RemoveRange(0, take.Length);
            _reserved.AddRange(take);
            return take;
        }

        public void ConfirmConsumed(ulong nonce) { }

        public void ReleaseReservations(IEnumerable<ulong> nonces) { }
    }
}
