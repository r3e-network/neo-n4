using System.Runtime.InteropServices;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;

namespace Neo.L2.ForcedInclusion.UnitTests;

public partial class UT_RpcForcedInclusionSource
{
    private static ForcedInclusionEntry MakeEntry(ulong nonce, uint id = 7)
    {
        var tx = RealTransaction(id);
        return new ForcedInclusionEntry
        {
            Nonce = nonce,
            Sender = new UInt160(RegistryHash.GetSpan()),
            TxHash = TxHash(tx),
            SerializedTx = tx,
            DeadlineUnixSeconds = 123,
        };
    }

    private static void Erase(UInt256 hash)
    {
        var reader = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
        hash.Deserialize(ref reader);
    }

    private static void Erase(UInt160 hash)
    {
        var reader = new Neo.IO.MemoryReader(new byte[UInt160.Length]);
        hash.Deserialize(ref reader);
    }

    private static void Mutate(ForcedInclusionEntry entry)
    {
        Erase(entry.Sender);
        Erase(entry.TxHash);
        if (MemoryMarshal.TryGetArray(entry.SerializedTx, out var bytes))
            bytes.AsSpan().Clear();
    }

    [TestMethod]
    public async Task QueueSnapshot_LocalQueueOwnsInputAndDrainResults()
    {
        using var source = new InMemoryForcedInclusionSource(TestChainId);
        var original = MakeEntry(7);
        source.Enqueue(original);
        Mutate(original);
        var first = (await source.DrainAsync(1)).Single();
        Assert.AreEqual(MakeEntry(7), first);
        Mutate(first);
        Assert.AreEqual(MakeEntry(7), (await source.DrainAsync(1)).Single());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task QueueSnapshot_DrainCannotMutateNextRpcPageOrBatch(bool batchFirst)
    {
        var (source, stub, rpc) = Build(TimeSpan.FromHours(1), 7, 8);
        using var _ = rpc;
        using var queue = source;
        var entry = MakeEntry(7);
        var bytes = EncodeEntry(entry.Sender, entry.TxHash, entry.SerializedTx.ToArray(), entry.DeadlineUnixSeconds);
        stub.Register((method, _, _) => method switch
        {
            "getNextForcedNonce" => QueueHead(7),
            "isConsumed" => StubRpcHandler.Boolean(false),
            "getForcedInclusion" => StubRpcHandler.ByteArrayBase64(bytes),
            _ => null,
        });

        var initial = batchFirst ? await source.DrainForBatchAsync(2) : await source.DrainAsync(2);
        Mutate(initial[0]);
        Mutate(initial[1]);
        var head = (await source.DrainAsync(1)).Single();
        Assert.AreEqual(entry, head);
        Mutate(head);
        var batch = await source.DrainForBatchAsync(2);
        Assert.AreEqual(entry, batch[0]);
        Assert.AreEqual(entry with { Nonce = 8 }, batch[1]);
        Assert.AreEqual(2, stub.Captured.Count(call => call.Method == "getForcedInclusion"));
        Assert.AreEqual(2, stub.Captured.Count(call => call.Method == "isConsumed"));
    }

    [TestMethod]
    public async Task QueueSnapshot_RpcOwnsRestoredHashAndContract()
    {
        var stub = new StubRpcHandler();
        using var rpc = new JsonRpcClient(new Uri(Endpoint), new HttpClient(stub));
        var registry = new UInt160(RegistryHash.GetSpan());
        using var source = new RpcForcedInclusionSource(rpc, registry, TestChainId, []);
        var expected = MakeEntry(7);
        var hash = new UInt256(expected.TxHash.GetSpan());
        source.RestoreRevertedTransactions(TestChainId, [(7, hash)]);
        Erase(hash);
        Erase(registry);
        var encoded = EncodeEntry(expected.Sender, expected.TxHash, expected.SerializedTx.ToArray(), 123);
        stub.Register((method, _, _) => method == "isConsumed"
            ? StubRpcHandler.Boolean(false) : StubRpcHandler.ByteArrayBase64(encoded));
        Assert.AreEqual(expected, (await source.DrainAsync(1)).Single());
        Assert.IsTrue(stub.Captured.All(call => call.Hash == RegistryHash.ToString()));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void QueueSnapshot_MismatchedScannerRejectedBeforeSeeding(bool wrongChain)
    {
        using var rpc = new JsonRpcClient(Endpoint);
        using var store = new InMemoryKeyValueStore();
        var otherHash = UInt160.Parse("0x" + new string('b', 40));
        using var scanner = new RpcForcedInclusionEventScanner(rpc, wrongChain ? RegistryHash : otherHash,
            wrongChain ? TestChainId + 1 : TestChainId, store, 1);
        Assert.ThrowsExactly<ArgumentException>(() => new RpcForcedInclusionSource(
            rpc, RegistryHash, TestChainId, [7], eventScanner: scanner));
        Assert.AreEqual(0L, store.Count);
    }

    [TestMethod]
    public async Task QueueSnapshot_LargePositiveCacheLifetimeDoesNotOverflow()
    {
        var (source, stub, rpc) = Build(TimeSpan.MaxValue, 7);
        using var _ = rpc;
        using var queue = source;
        var tx = RealTransaction(7);
        var bytes = EncodeEntry(RegistryHash, TxHash(tx), tx, 123);
        stub.Register((method, _, _) => method == "isConsumed"
            ? StubRpcHandler.Boolean(false) : StubRpcHandler.ByteArrayBase64(bytes));
        Assert.AreEqual(1, (await source.DrainAsync(1)).Count);
        Assert.AreEqual(1, (await source.DrainAsync(1)).Count);
        Assert.AreEqual(2, stub.Captured.Count);
        Assert.IsTrue(source.HasOverdueCachedEntry(123));
    }

    [TestMethod]
    public void QueueSnapshot_RpcRejectsNegativeTtlBeforeRegistration()
    {
        using var rpc = new JsonRpcClient(Endpoint);
        using var store = new InMemoryKeyValueStore();
        using var scanner = new RpcForcedInclusionEventScanner(rpc, RegistryHash, TestChainId, store, 1);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RpcForcedInclusionSource(
            rpc, RegistryHash, TestChainId, [7], TimeSpan.FromTicks(-1), eventScanner: scanner));
        Assert.AreEqual(0L, store.Count);
    }
}
