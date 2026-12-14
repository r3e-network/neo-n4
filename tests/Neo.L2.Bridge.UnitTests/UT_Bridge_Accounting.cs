using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Neo.IO;

namespace Neo.L2.Bridge.UnitTests;

public partial class UT_Bridge
{
    private static void ClearAddress(UInt160 address)
    {
        var reader = new MemoryReader(new byte[UInt160.Length]);
        address.Deserialize(ref reader);
    }

    private static void ClearHash(UInt256 hash)
    {
        var reader = new MemoryReader(new byte[UInt256.Length]);
        hash.Deserialize(ref reader);
    }

    private static SharedBridgeDepositRecord Record(ulong nonce, UInt160? asset = null) => new()
    {
        Nonce = nonce,
        Asset = asset ?? GasL1,
        Sender = Sender,
        Recipient = Recipient,
        Amount = 10,
    };

    private static WithdrawalRequest Withdrawal(ulong nonce) => new()
    {
        ChainId = LocalChain,
        EmittingContract = new UInt160(Sender.GetSpan()),
        L2Sender = new UInt160(Sender.GetSpan()),
        L1Recipient = new UInt160(Recipient.GetSpan()),
        L1Asset = new UInt160(GasL1.GetSpan()),
        L2Asset = new UInt160(GasL2.GetSpan()),
        Amount = 10,
        Nonce = nonce,
    };

    [TestMethod]
    public void WithdrawalProcessor_RejectsReservedSourceBeforeStaging()
    {
        var pending = new WithdrawalProcessor(0, RegistryWithGas());
        Assert.ThrowsExactly<InvalidOperationException>(() => pending.Stage(Withdrawal(1) with { ChainId = 0 }));
        Assert.ThrowsExactly<InvalidOperationException>(() => pending.Stage(Withdrawal(1)));
        Assert.AreEqual(0, pending.StagedCount);
        Assert.AreEqual(UInt256.Zero, pending.SealBatch().Root);
    }

    [TestMethod]
    public async Task WithdrawalProcessor_RacingStageAndSealPreserveEachSenderNonceExactlyOnce()
    {
        var processor = new WithdrawalProcessor(LocalChain, RegistryWithGas());
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writers = Enumerable.Range(0, 96).Select(async i =>
        {
            await start.Task;
            var request = Withdrawal((ulong)(i % 24 + 1)) with { Amount = i + 1 };
            try { return processor.Stage(request); }
            catch (InvalidOperationException) { return null; }
        }).ToArray();
        var sealers = Enumerable.Range(0, 4).Select(async _ =>
        {
            await start.Task;
            return processor.SealBatch();
        }).ToArray();
        start.SetResult();
        var accepted = (await Task.WhenAll(writers)).OfType<UInt256>().ToArray();
        var batches = (await Task.WhenAll(sealers)).Append(processor.SealBatch());
        var leaves = new List<UInt256>();
        var seen = new HashSet<ulong>();
        foreach (var (root, tree) in batches)
        {
            for (var i = 0; i < tree.Count; i++)
            {
                var request = tree.GetWithdrawal(i);
                Assert.IsTrue(seen.Add(request.Nonce));
                var proof = tree.GetProof(i);
                Assert.IsTrue(proof.Verify(root));
                Assert.AreEqual(MessageHasher.HashWithdrawal(request), proof.Leaf);
                leaves.Add(proof.Leaf);
                Assert.ThrowsExactly<InvalidOperationException>(() => processor.Stage(request));
            }
        }
        Assert.AreEqual(24, seen.Count);
        CollectionAssert.AreEquivalent(accepted, leaves);
        Assert.AreEqual(0, processor.StagedCount);
    }

    [TestMethod]
    [DataRow("source")]
    [DataRow("hash")]
    [DataRow("zero nonce")]
    public void DepositProcessor_RejectsInvalidEnvelopeBeforeClaimingNonce(string field)
    {
        var processor = new DepositProcessor(LocalChain, RegistryWithGas());
        var valid = Record(7).ToCrossChainMessage(LocalChain, GasL2);
        var message = field switch
        {
            "source" => valid with { SourceChainId = LocalChain + 1 },
            "zero nonce" => valid with { Nonce = 0 },
            _ => valid with { MessageHash = UInt256.Zero },
        };
        if (field != "hash") message = message with { MessageHash = MessageHasher.HashMessage(message) };
        if (field == "hash")
            Assert.ThrowsExactly<InvalidDataException>(() => processor.Process(message));
        else
            Assert.ThrowsExactly<ArgumentException>(() => processor.Process(message));
        Assert.AreEqual(0, processor.ConsumedCount);
        Assert.AreEqual(7UL, processor.Process(valid).SourceNonce);
    }

    [TestMethod]
    public void ProcessReady_FailedMappingLeavesWholeSelectionRetryable()
    {
        var registry = RegistryWithGas();
        var metrics = new InMemoryMetrics();
        var processor = new DepositProcessor(LocalChain, registry, metrics);
        var source = new InMemorySharedBridgeDepositSource(LocalChain, GasL2);
        source.Enqueue(Record(1));
        source.Enqueue(Record(2, NeoL1));
        source.Enqueue(Record(3));

        Assert.ThrowsExactly<InvalidOperationException>(() => processor.ProcessReady(source, 2));
        Assert.AreEqual(0, processor.ConsumedCount);
        Assert.AreEqual(0L, metrics.GetCounter(MetricNames.DepositsProcessed));
        Assert.AreEqual(1L, metrics.GetCounter(MetricNames.DepositsRejected));
        registry.Register(PlatformAssets.CreateNeoMapping(NeoL1, LocalChain) with { L2Asset = NeoL2 });

        var first = processor.ProcessReady(source, 2);
        CollectionAssert.AreEqual(new ulong[] { 1, 2 }, first.Select(m => m.SourceNonce).ToArray());
        Assert.AreEqual(1_000_000_000, (int)first[1].Amount);
        Assert.AreEqual(3UL, processor.ProcessReady(source, 1).Single().SourceNonce);
        Assert.AreEqual(0, processor.ProcessReady(source, 1).Count);
        Assert.AreEqual(3, processor.ConsumedCount);
        Assert.AreEqual(3L, metrics.GetCounter(MetricNames.DepositsProcessed));
        Assert.AreEqual(3, source.Peek(3).Count);
        Assert.AreEqual(3, source.Drain(3).Count);
    }

    [TestMethod]
    public void ProcessReady_SparsePrefixDoesNotCopyPreviouslyIssuedDeposits()
    {
        var source = new InMemorySharedBridgeDepositSource(LocalChain, GasL2);
        var processor = new DepositProcessor(LocalChain, RegistryWithGas());
        for (ulong i = 1; i <= 8208; i++) source.Enqueue(Record(19 * i));
        Assert.AreEqual(8192, processor.ProcessReady(source, 8192).Count);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var tail = processor.ProcessReady(source, 16);
        var empty = processor.ProcessReady(source, int.MaxValue);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(16, tail.Count);
        Assert.AreEqual(8193UL * 19, tail[0].SourceNonce);
        Assert.AreEqual(0, empty.Count);
        Assert.IsTrue(allocated < 128 * 1024, $"Tail and empty read allocated {allocated} bytes");
        Assert.AreEqual(8208, source.Drain(int.MaxValue).Count);
    }

    [TestMethod]
    public void ProcessReady_RevisitsEarlierReleasesRestoresAndLateArrivals()
    {
        var source = new InMemorySharedBridgeDepositSource(LocalChain, GasL2);
        var processor = new DepositProcessor(LocalChain, RegistryWithGas());
        var first = source.Enqueue(Record(1));
        source.Enqueue(Record(7));
        source.Enqueue(Record(ulong.MaxValue));
        Assert.AreEqual(2, source.Drain(2).Count);
        source.ConfirmConsumed(1);
        Assert.AreEqual(ulong.MaxValue, processor.ProcessReady(source, 1).Single().SourceNonce);
        Assert.AreEqual(0, processor.ProcessReady(source, 1).Count);

        source.ReleaseReservations([7]);
        Assert.AreEqual(7UL, processor.ProcessReady(source, 1).Single().SourceNonce);
        source.Enqueue(Record(3));
        ((IRevertibleL1MessageSource)source).RestoreRevertedMessages(LocalChain, [first]);
        CollectionAssert.AreEqual(new ulong[] { 1, 3 },
            processor.ProcessReady(source, 2).Select(m => m.SourceNonce).ToArray());
        Assert.AreEqual(0, processor.ProcessReady(source, 2).Count);
        var other = new DepositProcessor(LocalChain, RegistryWithGas());
        Assert.AreEqual(1UL, other.ProcessReady(source, 1).Single().SourceNonce);
        Assert.AreEqual(0, processor.ProcessReady(source, 1).Count);
        CollectionAssert.AreEqual(new ulong[] { 3, 7, ulong.MaxValue },
            other.ProcessReady(source, int.MaxValue).Select(m => m.SourceNonce).ToArray());
    }

    [TestMethod]
    public void ProcessReady_MixedDirectClaimsLeaveHolesSelectable()
    {
        var source = new InMemorySharedBridgeDepositSource(LocalChain, GasL2);
        var processor = new DepositProcessor(LocalChain, RegistryWithGas());
        for (ulong nonce = 1; nonce <= 8; nonce++)
        {
            var input = source.Enqueue(Record(nonce));
            if (nonce % 2 == 1) processor.Process(input);
        }
        CollectionAssert.AreEqual(new ulong[] { 2, 4, 6 },
            processor.ProcessReady(source, 3).Select(m => m.SourceNonce).ToArray());
        Assert.AreEqual(8UL, processor.ProcessReady(source, 3).Single().SourceNonce);
        Assert.AreEqual(8, source.Peek(8).Count);
    }

    private sealed class PrefixSource(params CrossChainMessage[] entries) : ISharedBridgeDepositSource
    {
        public uint ChainId => LocalChain;
        public int Scans { get; private set; }
        public ValueTask<int> ScanAsync(System.Threading.CancellationToken cancellationToken = default)
            => ValueTask.FromResult(++Scans);
        public IReadOnlyList<CrossChainMessage> Peek(int maxMessages) => entries.Take(maxMessages).ToArray();
        public IReadOnlyList<CrossChainMessage> Drain(int maxMessages) => throw new NotSupportedException();
        public void ConfirmConsumed(ulong nonce) => throw new NotSupportedException();
        public void ReleaseReservations(IEnumerable<ulong> nonces) => throw new NotSupportedException();
    }

    [TestMethod]
    public async Task ProcessReady_CustomSourceExpandsPrefixAndRejectsDuplicateSelection()
    {
        var processor = new DepositProcessor(LocalChain, RegistryWithGas());
        var deposits = Enumerable.Range(1, 12)
            .Select(i => Record((ulong)i).ToCrossChainMessage(LocalChain, GasL2)).ToArray();
        var source = new PrefixSource(deposits);
        foreach (var message in deposits.Take(9)) processor.Process(message);
        var invalid = new PrefixSource(deposits[9], deposits[9]);
        Assert.ThrowsExactly<InvalidDataException>(() => processor.ProcessReady(invalid, 2));
        Assert.AreEqual(9, processor.ConsumedCount);
        var selected = await processor.ScanAndProcessReadyAsync(source, 2);
        CollectionAssert.AreEqual(new ulong[] { 10, 11 }, selected.Select(m => m.SourceNonce).ToArray());
        Assert.AreEqual(1, source.Scans);
        Assert.AreEqual(12UL, processor.ProcessReady(source, 2).Single().SourceNonce);
        Assert.AreEqual(0, processor.ProcessReady(source, 2).Count);
    }

    [TestMethod]
    [DataRow(37)]
    [DataRow(1001)]
    [DataRow(2026)]
    public void ProcessReady_InterleavedQueueOperationsMatchOrderedModel(int seed)
    {
        var random = new Random(seed);
        var source = new InMemorySharedBridgeDepositSource(LocalChain, GasL2);
        var processor = new DepositProcessor(LocalChain, RegistryWithGas());
        var ready = new SortedSet<ulong>();
        var reserved = new HashSet<ulong>();
        var confirmed = new HashSet<ulong>();
        var issued = new HashSet<ulong>();
        for (var step = 0; step < 600; step++)
        {
            var nonce = (ulong)random.Next(1, 81) * 37;
            var quota = random.Next(1, 6);
            switch (random.Next(8))
            {
                case 0 or 1:
                    if (!reserved.Contains(nonce) && !confirmed.Contains(nonce) && ready.Add(nonce))
                        source.Enqueue(Record(nonce));
                    break;
                case 2:
                    var taken = ready.Take(quota).ToArray();
                    CollectionAssert.AreEqual(taken, source.Drain(quota).Select(m => m.Nonce).ToArray());
                    ready.ExceptWith(taken);
                    reserved.UnionWith(taken);
                    break;
                case 3:
                    source.ReleaseReservations([nonce]);
                    if (reserved.Remove(nonce)) ready.Add(nonce);
                    break;
                case 4:
                    source.ConfirmConsumed(nonce);
                    confirmed.Add(nonce);
                    reserved.Remove(nonce);
                    ready.Remove(nonce);
                    break;
                case 5:
                    if (!confirmed.Remove(nonce)) break;
                    ((IRevertibleL1MessageSource)source).RestoreRevertedMessages(LocalChain,
                        [Record(nonce).ToCrossChainMessage(LocalChain, GasL2)]);
                    ready.Add(nonce);
                    break;
                default:
                    var expected = ready.Where(n => !issued.Contains(n)).Take(quota).ToArray();
                    var result = processor.ProcessReady(source, quota);
                    CollectionAssert.AreEqual(expected, result.Select(i => i.SourceNonce).ToArray(), $"step {step}");
                    issued.UnionWith(expected);
                    break;
            }
            CollectionAssert.AreEqual(ready.ToArray(), source.Peek(int.MaxValue).Select(m => m.Nonce).ToArray());
            Assert.AreEqual(issued.Count, processor.ConsumedCount);
        }
    }

    [TestMethod]
    public async Task ProcessReady_ConcurrentCallersReturnEachInstructionOnce()
    {
        var metrics = new InMemoryMetrics();
        var processor = new DepositProcessor(LocalChain, RegistryWithGas(), metrics);
        var source = new InMemorySharedBridgeDepositSource(LocalChain, GasL2);
        for (ulong nonce = 1; nonce <= 128; nonce++) source.Enqueue(Record(nonce));
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readers = Enumerable.Range(0, 16).Select(async _ =>
        {
            await start.Task;
            return processor.ProcessReady(source, 10);
        }).ToArray();
        start.SetResult();
        var results = await Task.WhenAll(readers);
        CollectionAssert.AreEqual(Enumerable.Range(1, 128).Select(i => (ulong)i).ToArray(),
            results.SelectMany(r => r).Select(m => m.SourceNonce).Order().ToArray());
        Assert.AreEqual(128L, metrics.GetCounter(MetricNames.DepositsProcessed));
        Assert.AreEqual(0L, metrics.GetCounter(MetricNames.DepositsRejected));
        Assert.AreEqual(128, source.Peek(200).Count);
    }

    [TestMethod]
    public void ProcessReady_RejectsAnotherSourceChainAndNegativeLimitBeforeClaim()
    {
        var processor = new DepositProcessor(LocalChain, RegistryWithGas());
        var wrong = new InMemorySharedBridgeDepositSource(LocalChain + 1, GasL2);
        Assert.ThrowsExactly<ArgumentException>(() => processor.ProcessReady(wrong, 1));
        var local = new InMemorySharedBridgeDepositSource(LocalChain, GasL2);
        local.Enqueue(Record(1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => processor.ProcessReady(local, -1));
        Assert.AreEqual(0, processor.ProcessReady(local, 0).Count);
        Assert.AreEqual(0, processor.ConsumedCount);
    }

    [TestMethod]
    public void Processors_TrackSparseNoncesAndIndependentSendersAcrossWordBoundaries()
    {
        var registry = RegistryWithGas();
        var deposits = new DepositProcessor(LocalChain, registry);
        var withdrawals = new WithdrawalProcessor(LocalChain, registry);
        ulong[] nonces = [1, 63, 64, 65, 127, 128, 1UL << 63, ulong.MaxValue];
        foreach (var nonce in nonces)
        {
            deposits.Process(Record(nonce).ToCrossChainMessage(LocalChain, GasL2));
            withdrawals.Stage(Withdrawal(nonce));
            withdrawals.Stage(Withdrawal(nonce) with { L2Sender = Recipient });
        }
        Assert.AreEqual(nonces.Length * 2, withdrawals.SealBatch().Tree.Count);
        foreach (var nonce in nonces)
        {
            Assert.IsTrue(deposits.HasConsumed(0, nonce));
            Assert.IsFalse(deposits.HasConsumed(1, nonce));
            Assert.ThrowsExactly<InvalidOperationException>(() => withdrawals.Stage(Withdrawal(nonce)));
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                withdrawals.Stage(Withdrawal(nonce) with { L2Sender = Recipient }));
        }
        Assert.IsFalse(deposits.HasConsumed(0, ulong.MaxValue - 1));
        Assert.AreEqual(0, withdrawals.StagedCount);
    }

    [TestMethod]
    public void Registry_ChangesToPublishedAddressesCannotRepointAssets()
    {
        var registry = new AssetRegistry();
        var input = GasMapping() with { L1Asset = new UInt160(GasL1.GetSpan()), L2Asset = new UInt160(GasL2.GetSpan()) };
        registry.Register(input);
        ClearAddress(input.L1Asset);
        ClearAddress(input.L2Asset);
        Assert.IsTrue(registry.TryGetByL1(GasL1, LocalChain, out var forward));
        ClearAddress(forward!.L2Asset);
        Assert.IsTrue(registry.TryGetByL2(GasL2, LocalChain, out var reverse));
        ClearAddress(reverse!.L1Asset);
        ClearAddress(registry.Snapshot().Single().L2Asset);
        var processor = new DepositProcessor(LocalChain, registry);
        var mint = processor.Process(Record(1).ToCrossChainMessage(LocalChain, GasL2));
        ClearAddress(mint.L2Asset);
        Assert.AreEqual(GasMapping(), registry.Snapshot().Single());
        Assert.AreEqual(GasL2, processor.Process(Record(2).ToCrossChainMessage(LocalChain, GasL2)).L2Asset);
    }

    [TestMethod]
    public void WithdrawalProcessor_StageKeepsOriginalLeafAndSenderIdentity()
    {
        var processor = new WithdrawalProcessor(LocalChain, RegistryWithGas());
        var request = Withdrawal(1);
        var expected = MessageHasher.HashWithdrawal(request);
        var returned = processor.Stage(request);
        ClearAddress(request.L2Sender);
        ClearAddress(request.L1Recipient);
        ClearHash(returned);
        var (root, tree) = processor.SealBatch();
        Assert.AreEqual(expected, root);
        Assert.AreEqual(Withdrawal(1), tree.GetWithdrawal(0));
        Assert.ThrowsExactly<InvalidOperationException>(() => processor.Stage(Withdrawal(1)));
    }

    [TestMethod]
    public void WithdrawalProcessor_SealedProofAndRecordAreIndependentCopies()
    {
        var processor = new WithdrawalProcessor(LocalChain, RegistryWithGas());
        processor.Stage(Withdrawal(1));
        processor.Stage(Withdrawal(2));
        var (root, tree) = processor.SealBatch();
        var expected = new UInt256(root.GetSpan());
        ClearHash(root);
        ClearHash(tree.Root);
        var proof = tree.GetProof(0);
        ClearHash(proof.Leaf);
        ClearHash(proof.Siblings[0]);
        ClearAddress(tree.GetWithdrawal(0).L1Asset);
        Assert.AreEqual(expected, tree.Root);
        for (int i = 0; i < 2; i++)
        {
            var fresh = tree.GetProof(i);
            Assert.AreEqual(Withdrawal((ulong)i + 1), tree.GetWithdrawal(i));
            Assert.AreEqual(MessageHasher.HashWithdrawal(tree.GetWithdrawal(i)), fresh.Leaf);
            Assert.IsTrue(Neo.L2.State.MerkleTree.Verify(fresh, expected));
        }
    }

    [TestMethod]
    public void WithdrawalProcessor_SealedTreeCannotAcceptAnotherLeaf()
    {
        var processor = new WithdrawalProcessor(LocalChain, RegistryWithGas());
        processor.Stage(Withdrawal(1));
        var (root, tree) = processor.SealBatch();
        Assert.ThrowsExactly<InvalidOperationException>(() => tree.Add(Withdrawal(2)));
        Assert.AreEqual(1, tree.Count);
        Assert.AreEqual(root, tree.Root);
        processor.Stage(Withdrawal(2));
        Assert.AreEqual(1, processor.StagedCount);
    }
}
