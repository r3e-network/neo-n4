using Neo.Json;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;

namespace Neo.L2.ForcedInclusion.UnitTests;

public partial class UT_RpcForcedInclusionSource
{
    [TestMethod]
    [DataRow("batch-tail")]
    [DataRow("discovery-cache")]
    [DataRow("overdue")]
    [DataRow("consumed-after-hole")]
    public async Task ConsumptionRead_MissingTrackedEntryCannotBeCachedOrCommitted(string mode)
    {
        var (source, stub, rpc) = Build(TimeSpan.MaxValue, 7, 8);
        using var _ = rpc;
        using var queue = source;
        var tx = RealTransaction(7);
        var bytes = EncodeEntry(RegistryHash, TxHash(tx), tx, 123);
        var missing = true;
        var late = mode == "consumed-after-hole";
        stub.Register((method, _, args) =>
        {
            if (method == "getNextForcedNonce") return QueueHead(late && missing ? 9UL : 7UL);
            var second = args[1]!["value"]!.AsString() == "8";
            if (method == "isConsumed") return StubRpcHandler.Boolean(missing && late && second);
            return StubRpcHandler.ByteArrayBase64(missing && second != late ? [] : bytes);
        });
        switch (mode)
        {
            case "discovery-cache":
                Assert.AreEqual(7UL, (await source.DrainAsync(2)).Single().Nonce);
                break;
            case "batch-tail":
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => source.DrainForBatchAsync(2).AsTask());
                break;
            case "overdue":
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => source.HasOverdueEntryAsync(120).AsTask());
                break;
            default:
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => source.DrainAsync(2).AsTask());
                break;
        }
        Assert.AreEqual(2, source.KnownNonceCount);
        missing = false;
        Assert.AreEqual(2, (await source.DrainForBatchAsync(2)).Count);
    }

    [TestMethod]
    [DataRow("drain", false)]
    [DataRow("overdue", false)]
    [DataRow("confirm", false)]
    [DataRow("drain", true)]
    [DataRow("overdue", true)]
    [DataRow("confirm", true)]
    public async Task ConsumptionRead_ContradictionPreservesIdentityForBatchAfterRestart(string path, bool restored)
    {
        var directory = Directory.CreateTempSubdirectory("forced-read-");
        try
        {
            var stub = new StubRpcHandler();
            using var rpc = new JsonRpcClient(new Uri(Endpoint), new HttpClient(stub));
            stub.RegisterRpc((method, _) => method == "getblockcount" ? new JNumber(1) : null);
            var original = MakeEntry(7);
            var consumed = true;
            var current = original;
            stub.Register((method, _, _) => method switch
            {
                "getNextForcedNonce" => QueueHead(7),
                "isConsumed" => StubRpcHandler.Boolean(consumed),
                _ => StubRpcHandler.ByteArrayBase64(EncodeEntry(
                    current.Sender, current.TxHash, current.SerializedTx.ToArray(), current.DeadlineUnixSeconds)),
            });
            using (var store = new RocksDbKeyValueStore(directory.FullName))
            using (var scanner = new RpcForcedInclusionEventScanner(rpc, RegistryHash, TestChainId, store, 10))
            using (var source = new RpcForcedInclusionSource(rpc, RegistryHash, TestChainId, [7], eventScanner: scanner))
            {
                if (restored) source.RestoreRevertedTransactions(TestChainId, [(7, original.TxHash)]);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => path switch
                {
                    "drain" => (Task)source.DrainAsync(1).AsTask(),
                    "overdue" => source.HasOverdueEntryAsync(100).AsTask(),
                    _ => source.ConfirmConsumedAsync(7).AsTask(),
                });
                Assert.AreEqual(1, source.KnownNonceCount);
                Assert.AreEqual(7UL, scanner.LoadTrackedNonces().Single());
            }
            consumed = false;
            using var reopened = new RocksDbKeyValueStore(directory.FullName);
            using var scanner2 = new RpcForcedInclusionEventScanner(rpc, RegistryHash, TestChainId, reopened, 10);
            using var recovered = new RpcForcedInclusionSource(rpc, RegistryHash, TestChainId, [], eventScanner: scanner2);
            if (restored)
            {
                current = MakeEntry(7, 9);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => recovered.DrainForBatchAsync(1).AsTask());
            }
            current = original;
            Assert.AreEqual(original, (await recovered.DrainForBatchAsync(1)).Single());
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow("cancel")]
    [DataRow("malformed")]
    [DataRow("rollback")]
    [DataRow("dispose")]
    public async Task ConsumptionRead_ConfirmationRequiresSuccessfulHeadRead(string action)
    {
        var (source, stub, rpc) = Build(TimeSpan.MaxValue, 7);
        using var _ = rpc;
        using var queue = source;
        using var cancel = new CancellationTokenSource();
        var entry = MakeEntry(7);
        stub.Register((method, _, _) =>
        {
            if (method == "isConsumed") return StubRpcHandler.Boolean(true);
            if (action == "cancel") cancel.Cancel();
            if (action == "malformed") return StubRpcHandler.Boolean(true);
            if (action == "rollback") source.RestoreRevertedTransactions(TestChainId, [(7, entry.TxHash)]);
            if (action == "dispose") source.Dispose();
            return QueueHead(8);
        });
        Task Confirm() => source.ConfirmConsumedAsync(7, cancel.Token).AsTask();
        switch (action)
        {
            case "cancel": await Assert.ThrowsAsync<OperationCanceledException>(Confirm); break;
            case "malformed": await Assert.ThrowsExactlyAsync<InvalidDataException>(Confirm); break;
            case "rollback": await Assert.ThrowsExactlyAsync<InvalidOperationException>(Confirm); break;
            default: await Assert.ThrowsExactlyAsync<ObjectDisposedException>(Confirm); return;
        }
        Assert.AreEqual(1, source.KnownNonceCount);
    }

    [TestMethod]
    public async Task ConsumptionRead_StatusReadCannotForgetLaterNonceBeforePendingHead()
    {
        var (source, stub, rpc) = Build(TimeSpan.MaxValue, 7, 8);
        using var _ = rpc;
        using var queue = source;
        var tx = RealTransaction(7);
        stub.Register((method, _, args) => method switch
        {
            "getNextForcedNonce" => QueueHead(9),
            "isConsumed" => StubRpcHandler.Boolean(args[1]!["value"]!.AsString() == "8"),
            _ => StubRpcHandler.ByteArrayBase64(EncodeEntry(RegistryHash, TxHash(tx), tx, 123)),
        });
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => source.HasOverdueEntryAsync(124).AsTask());
        Assert.AreEqual(2, source.KnownNonceCount);
        Assert.IsFalse(source.HasOverdueCachedEntry(124));
    }
}
