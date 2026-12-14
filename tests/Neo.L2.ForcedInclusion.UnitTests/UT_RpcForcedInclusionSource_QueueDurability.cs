using System.Collections;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;

namespace Neo.L2.ForcedInclusion.UnitTests;

public partial class UT_RpcForcedInclusionSource
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task QueueDurability_SupersededScannerCannotEraseRestoredIdentity(bool explicitConfirmation)
    {
        using var store = new InMemoryKeyValueStore();
        var stub = new StubRpcHandler();
        using var rpc = new JsonRpcClient(new Uri(Endpoint), new HttpClient(stub));
        stub.RegisterRpc((method, _) => method == "getblockcount" ? new Neo.Json.JNumber(1) : null);
        stub.Register((method, _, _) => method switch
        {
            "getNextForcedNonce" => QueueHead(9),
            "isConsumed" => StubRpcHandler.Boolean(true),
            _ => StubRpcHandler.ByteArrayBase64([]),
        });

        using var oldScanner = new RpcForcedInclusionEventScanner(rpc, RegistryHash, TestChainId, store, 10);
        using var earlier = new RpcForcedInclusionSource(rpc, RegistryHash, TestChainId, [7, 8], eventScanner: oldScanner);
        using var currentScanner = new RpcForcedInclusionEventScanner(rpc, RegistryHash, TestChainId, store, 10);
        using var recovered = new RpcForcedInclusionSource(rpc, RegistryHash, TestChainId, [], eventScanner: currentScanner);
        recovered.RestoreRevertedTransactions(TestChainId, [(8, MakeEntry(8).TxHash)]);

        if (explicitConfirmation)
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => earlier.ConfirmConsumedAsync(8).AsTask());
        else
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => earlier.DrainForBatchAsync(2).AsTask());
        CollectionAssert.AreEqual(new ulong[] { 7, 8 }, currentScanner.LoadTrackedNonces().ToArray());
        Assert.AreEqual(2, earlier.KnownNonceCount);
    }

    [TestMethod]
    public void QueueDurability_ConflictingRestorationDoesNotPublishPartialSet()
    {
        using var store = new InMemoryKeyValueStore();
        using var rpc = new JsonRpcClient(Endpoint);
        using var first = new RpcForcedInclusionEventScanner(rpc, RegistryHash, TestChainId, store, 10);
        using var stale = new RpcForcedInclusionSource(rpc, RegistryHash, TestChainId, [], eventScanner: first);
        using var second = new RpcForcedInclusionEventScanner(rpc, RegistryHash, TestChainId, store, 10);
        using var current = new RpcForcedInclusionSource(rpc, RegistryHash, TestChainId, [], eventScanner: second);
        var original = MakeEntry(8).TxHash;
        current.RestoreRevertedTransactions(TestChainId, [(8, original)]);
        Assert.ThrowsExactly<InvalidDataException>(() => stale.RestoreRevertedTransactions(
            TestChainId, [(7, MakeEntry(7).TxHash), (8, MakeEntry(8, 9).TxHash)]));
        Assert.AreEqual(0, stale.KnownNonceCount);
        Assert.AreEqual(8UL, first.LoadTrackedNonces().Single());
        using var reopened = new RpcForcedInclusionSource(rpc, RegistryHash, TestChainId, [],
            eventScanner: new RpcForcedInclusionEventScanner(rpc, RegistryHash, TestChainId, store, 10));
        reopened.RestoreRevertedTransactions(TestChainId, [(8, original)]);
    }

    [TestMethod]
    public void QueueDurability_DuplicateRestoreNeverChangesDurableOrCachedIdentity()
    {
        using var store = new InMemoryKeyValueStore();
        using var rpc = new JsonRpcClient(Endpoint);
        using var scanner = new RpcForcedInclusionEventScanner(rpc, RegistryHash, TestChainId, store, 10);
        using var source = new RpcForcedInclusionSource(rpc, RegistryHash, TestChainId, [], eventScanner: scanner);
        Assert.ThrowsExactly<InvalidDataException>(() => source.RestoreRevertedTransactions(
            TestChainId, [(7, MakeEntry(7).TxHash), (7, MakeEntry(7, 9).TxHash)]));
        Assert.AreEqual(0L, store.Count);
        Assert.AreEqual(0, source.KnownNonceCount);
    }

    [TestMethod]
    public void QueueDurability_RestoreUsesOnlyTheValidatedSnapshot()
    {
        using var rpc = new JsonRpcClient(Endpoint);
        using var source = new RpcForcedInclusionSource(rpc, RegistryHash, TestChainId, []);
        var original = MakeEntry(7).TxHash;
        var selection = new ChangingSelection<(ulong Nonce, UInt256 TxHash)>((7, original), (7, MakeEntry(7, 9).TxHash));
        source.RestoreRevertedTransactions(TestChainId, selection);
        Assert.AreEqual(1, selection.Passes);
        source.RestoreRevertedTransactions(TestChainId, [(7, original)]);
    }

    [TestMethod]
    public async Task QueueDurability_AcknowledgmentCannotConsumeAnUnvalidatedNonce()
    {
        using var store = new InMemoryKeyValueStore();
        using var source = new InMemoryForcedInclusionSource(TestChainId, store);
        var first = MakeEntry(7);
        var second = MakeEntry(8, 8);
        source.Enqueue(first);
        source.Enqueue(second);
        var selection = new ChangingSelection<ForcedInclusionConsumptionProof>(Proof(first), Proof(second));
        await source.AcknowledgeFinalizedAsync(selection);
        Assert.AreEqual(second, (await source.DrainAsync(2)).Single());
        Assert.AreEqual(1, selection.Passes);
        await source.AcknowledgeFinalizedAsync([Proof(first)]);
        Assert.AreEqual(1, source.PendingCount);
    }

    [TestMethod]
    public async Task QueueDurability_DuplicateAcknowledgmentDoesNotDropPendingEntries()
    {
        using var source = new InMemoryForcedInclusionSource(TestChainId);
        var entry = MakeEntry(7);
        source.Enqueue(entry);
        var proof = Proof(entry);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => source.AcknowledgeFinalizedAsync([proof, proof]).AsTask());
        Assert.AreEqual(entry, (await source.DrainAsync(1)).Single());
    }

    [TestMethod]
    public async Task QueueDurability_EmptyResponseForTrackedNonceCannotSkipPendingHead()
    {
        var (source, stub, rpc) = Build(TimeSpan.FromMinutes(5), 0);
        using var _ = rpc;
        using var queue = source;
        var tx = RealTransaction(0);
        var bytes = EncodeEntry(RegistryHash, TxHash(tx), tx, 10);
        var missing = true;
        stub.Register((method, _, _) => method switch
        {
            "getNextForcedNonce" => QueueHead(0),
            "isConsumed" => StubRpcHandler.Boolean(false),
            _ => StubRpcHandler.ByteArrayBase64(missing ? [] : bytes),
        });
        Assert.IsEmpty(await source.DrainAsync(1));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => source.DrainForBatchAsync(1).AsTask());
        Assert.AreEqual(1, source.KnownNonceCount);
        missing = false;
        Assert.AreEqual(0UL, (await source.DrainForBatchAsync(1)).Single().Nonce);
    }

    [TestMethod]
    public void QueueDurability_LocalQueueRejectsReservedChain()
    {
        using var store = new InMemoryKeyValueStore();
        Assert.ThrowsExactly<InvalidDataException>(() => new InMemoryForcedInclusionSource(0, store));
    }

    [TestMethod]
    public async Task QueueDurability_RocksDbRestoresAndAcknowledgesWholeSelectionAcrossRestarts()
    {
        var directory = Directory.CreateTempSubdirectory("n4-forced-replay-");
        try
        {
            var first = MakeEntry(7);
            var second = MakeEntry(8, 8);
            using (var store = new RocksDbKeyValueStore(directory.FullName))
            using (var queue = new InMemoryForcedInclusionSource(TestChainId, store))
            {
                queue.Enqueue(first);
                queue.Enqueue(second);
                await queue.AcknowledgeFinalizedAsync([Proof(first), Proof(second)]);
                Assert.AreEqual(0, queue.PendingCount);
                queue.RestoreRevertedTransactions(TestChainId, [(8, second.TxHash), (7, first.TxHash)]);
            }
            using (var store = new RocksDbKeyValueStore(directory.FullName))
            using (var queue = new InMemoryForcedInclusionSource(TestChainId, store))
            {
                CollectionAssert.AreEqual(new[] { first, second }, (await queue.DrainAsync(2)).ToArray());
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => queue.AcknowledgeFinalizedAsync(
                    [Proof(first), Proof(second) with { TxHash = first.TxHash }]).AsTask());
                Assert.AreEqual(2, queue.PendingCount);
            }
            using (var store = new RocksDbKeyValueStore(directory.FullName))
            using (var queue = new InMemoryForcedInclusionSource(TestChainId, store))
            {
                CollectionAssert.AreEqual(new[] { first, second }, (await queue.DrainAsync(2)).ToArray());
                await queue.AcknowledgeFinalizedAsync([Proof(first), Proof(second)]);
                await queue.AcknowledgeFinalizedAsync([Proof(first), Proof(second)]);
            }
            using (var store = new RocksDbKeyValueStore(directory.FullName))
            using (var queue = new InMemoryForcedInclusionSource(TestChainId, store))
            {
                Assert.AreEqual(0, queue.PendingCount);
                Assert.ThrowsExactly<InvalidOperationException>(() => queue.Enqueue(first));
                Assert.ThrowsExactly<InvalidOperationException>(() => queue.Enqueue(second));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static ForcedInclusionConsumptionProof Proof(ForcedInclusionEntry entry) => new()
    {
        Nonce = entry.Nonce,
        TxHash = entry.TxHash,
        LeafIndex = 0,
        Siblings = [],
    };

    private sealed class ChangingSelection<T>(T first, T second) : IReadOnlyList<T>
    {
        public int Passes { get; private set; }
        public int Count => 1;
        public T this[int index] => index == 0 ? first : throw new ArgumentOutOfRangeException(nameof(index));
        public IEnumerator<T> GetEnumerator()
        {
            yield return ++Passes == 1 ? first : second;
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
