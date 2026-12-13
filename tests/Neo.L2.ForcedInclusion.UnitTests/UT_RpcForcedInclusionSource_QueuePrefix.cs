namespace Neo.L2.ForcedInclusion.UnitTests;

public partial class UT_RpcForcedInclusionSource
{
    [TestMethod]
    [DataRow("head-behind")]
    [DataRow("malformed")]
    [DataRow("all-consumed")]
    [DataRow("late-consumption")]
    [DataRow("missing-middle")]
    public async Task QueuePrefix_InconsistentBatchReadPreservesRegistrationsForRetry(string scenario)
    {
        var (queue, stub, rpc) = Build(TimeSpan.FromHours(1), 7, 8, 9);
        using var _ = rpc;
        using var source = queue;
        var tx = RealTransaction(7);
        var encoded = EncodeEntry(RegistryHash, TxHash(tx), tx, 10);
        var retry = false;
        stub.Register((method, _, args) =>
        {
            if (method == "getNextForcedNonce")
                return !retry && scenario == "malformed" ? StubRpcHandler.Boolean(false) : QueueHead(7);
            var nonce = args[1]!["value"]!.AsString();
            var consumed = scenario switch
            {
                "all-consumed" => true,
                "late-consumption" => nonce == "9",
                "missing-middle" => false,
                _ => nonce == "7",
            };
            return method == "isConsumed" ? StubRpcHandler.Boolean(!retry && consumed)
                : StubRpcHandler.ByteArrayBase64(!retry && nonce == "8" && scenario == "missing-middle" ? [] : encoded);
        });

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => source.DrainForBatchAsync(3).AsTask());
        Assert.AreEqual(3, source.KnownNonceCount);
        retry = true;
        var recovered = await source.DrainForBatchAsync(3);
        CollectionAssert.AreEqual(new ulong[] { 7, 8, 9 }, recovered.Select(e => e.Nonce).ToArray());
    }

    [TestMethod]
    public async Task QueuePrefix_AllConsumedNeedsHeadBeyondLastBeforeForgetting()
    {
        var (queue, stub, rpc) = Build(TimeSpan.FromHours(1), 0, 1);
        using var _ = rpc;
        using var source = queue;
        stub.Register((method, _, _) => method switch
        {
            "getNextForcedNonce" => QueueHead(2),
            "isConsumed" => StubRpcHandler.Boolean(true),
            _ => StubRpcHandler.ByteArrayBase64([]),
        });
        Assert.IsEmpty(await source.DrainForBatchAsync(2));
        Assert.AreEqual(0, source.KnownNonceCount);
        Assert.AreEqual(1, stub.Captured.Count(call => call.Method == "getNextForcedNonce"));
        var reads = stub.Captured.Count;
        Assert.IsEmpty(await source.DrainForBatchAsync(2));
        Assert.AreEqual(reads, stub.Captured.Count);
    }

    [TestMethod]
    public async Task QueuePrefix_CancelledHeadReadPreservesEarlierConsumption()
    {
        var (queue, stub, rpc) = Build(TimeSpan.FromHours(1), 0, 1);
        using var _ = rpc;
        using var source = queue;
        using var cancellation = new CancellationTokenSource();
        var tx = RealTransaction(7);
        var encoded = EncodeEntry(RegistryHash, TxHash(tx), tx, 10);
        stub.Register((method, _, args) =>
        {
            if (method == "getNextForcedNonce")
            {
                cancellation.Cancel();
                return QueueHead(1);
            }
            return method == "isConsumed" ? StubRpcHandler.Boolean(args[1]!["value"]!.AsString() == "0")
                : StubRpcHandler.ByteArrayBase64(encoded);
        });
        await Assert.ThrowsAsync<OperationCanceledException>(() => source.DrainForBatchAsync(2, cancellation.Token).AsTask());
        Assert.AreEqual(2, source.KnownNonceCount);
        Assert.IsFalse(source.HasOverdueCachedEntry(100));
        Assert.AreEqual(1UL, (await source.DrainForBatchAsync(2)).Single().Nonce);
        Assert.AreEqual(1, source.KnownNonceCount);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task QueuePrefix_BoundsRepeatedInvalidationAndReleasesGate(bool duringHead)
    {
        var (queue, stub, rpc) = Build(TimeSpan.FromHours(1), 7);
        using var _ = rpc;
        using var source = queue;
        var tx = RealTransaction(7);
        var encoded = EncodeEntry(RegistryHash, TxHash(tx), tx, 10);
        var changes = 0;
        var stable = false;
        stub.Register((method, _, _) =>
        {
            if (!stable && method == (duringHead ? "getNextForcedNonce" : "isConsumed") && ++changes <= 10)
                source.InvalidateCache();
            return method switch
            {
                "isConsumed" => StubRpcHandler.Boolean(false),
                "getNextForcedNonce" => QueueHead(7),
                _ => StubRpcHandler.ByteArrayBase64(encoded),
            };
        });
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => duringHead
            ? source.DrainForBatchAsync(1).AsTask() : source.DrainAsync(1).AsTask());
        Assert.AreEqual(8, changes);
        stable = true;
        Assert.AreEqual(7UL, (await source.DrainForBatchAsync(1)).Single().Nonce);
    }
}
