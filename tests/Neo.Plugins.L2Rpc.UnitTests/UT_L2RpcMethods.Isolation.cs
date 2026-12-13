using System.Runtime.InteropServices;
using Neo.Json;
using Neo.L2.Batch;
using Neo.L2.Persistence;

namespace Neo.Plugins.L2Rpc.UnitTests;

public partial class UT_L2RpcMethods
{
    private static void ClearHash(UInt256 hash)
    {
        var reader = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
        hash.Deserialize(ref reader);
    }

    private static void ClearAsset(UInt160 asset)
    {
        var reader = new Neo.IO.MemoryReader(new byte[UInt160.Length]);
        asset.Deserialize(ref reader);
    }

    private static void ChangeBatch(L2BatchCommitment batch)
    {
        foreach (var hash in new[] { batch.PreStateRoot, batch.PostStateRoot, batch.TxRoot, batch.ReceiptRoot,
            batch.WithdrawalRoot, batch.L2ToL1MessageRoot, batch.L2ToL2MessageRoot, batch.DACommitment,
            batch.PublicInputHash })
            ClearHash(hash);
        if (MemoryMarshal.TryGetArray(batch.Proof, out var proof)) proof.AsSpan().Clear();
    }

    [TestMethod]
    [DataRow("input", BatchStatus.Pending)]
    [DataRow("input", BatchStatus.Finalized)]
    [DataRow("output", BatchStatus.Pending)]
    [DataRow("output", BatchStatus.Finalized)]
    [DataRow("reopened", BatchStatus.Pending)]
    [DataRow("reopened", BatchStatus.Finalized)]
    public void RpcIsolation_BatchAndWireBytesStayConsistent(string source, BatchStatus status)
    {
        using var backing = new InMemoryKeyValueStore();
        using var writer = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, backing);
        var original = SampleBatch(7);
        var expected = SampleBatch(7);
        writer.AddBatch(original, status);
        using var reopened = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, backing);
        var store = source == "reopened" ? reopened : writer;
        ChangeBatch(source == "input" ? original : store.GetBatch(7)!);
        var rpc = new L2RpcMethods(store);
        var result = rpc.GetL2Batch(new JArray { 1001, "7" })!;
        Assert.AreEqual(Convert.ToHexString(BatchSerializer.Encode(expected)), result["encoded"]!.AsString());
        Assert.AreEqual(Convert.ToHexString(expected.Proof.Span), result["proof"]!.AsString());
        Assert.AreEqual(expected.PostStateRoot.ToString(), result["postStateRoot"]!.AsString());
        Assert.AreEqual(expected, store.GetBatch(7));
        Assert.AreEqual(expected.PostStateRoot, store.GetStateRootAtBatch(7));
        if (status == BatchStatus.Pending) store.Finalize(7);
        Assert.AreEqual(expected.PostStateRoot, store.GetLatestStateRoot());
        store.AddBatch(expected, BatchStatus.Finalized);
        using var restored = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, backing);
        Assert.AreEqual(expected, restored.GetBatch(7));
        Assert.AreEqual(BatchStatus.Finalized, restored.GetBatchStatus(7));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(3)]
    [DataRow(60000)]
    public void RpcIsolation_OptimizedAndCustomStoresRenderIdenticalCommitments(int size)
    {
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Settled);
        var batch = SampleBatch(7) with { Proof = Enumerable.Repeat((byte)0x8F, size).ToArray() };
        store.AddBatch(batch, BatchStatus.Pending);
        var custom = new L2RpcMethods(new MinimalRpcStore { Batch = batch });
        var indexed = new L2RpcMethods(store);
        var request = new JArray { 1001, "7" };
        var expected = custom.GetL2Batch(request)!.ToString();
        Assert.AreEqual(expected, indexed.GetL2Batch(request)!.ToString());
        store.Finalize(7);
        Assert.AreEqual(expected, indexed.GetL2Batch(request)!.ToString());
    }

    [TestMethod]
    public void RpcIsolation_ProofReadCannotChangeFinalizationBaseline()
    {
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Settled);
        store.AddBatch(SampleBatch(7), BatchStatus.Pending);
        if (MemoryMarshal.TryGetArray(store.GetBatch(7)!.Proof, out var bytes))
            bytes.AsSpan().Fill(0xFE);
        store.Finalize(7);
        Assert.AreEqual(SampleBatch(7), store.GetBatch(7));
        Assert.AreEqual(BatchStatus.Finalized, store.GetBatchStatus(7));
    }

    [TestMethod]
    [DataRow("latest")]
    [DataRow("at")]
    [DataRow("try")]
    public void RpcIsolation_StateRootsAreIndependent(string source)
    {
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Settled);
        store.AddBatch(SampleBatch(7), BatchStatus.Finalized);
        Assert.IsTrue(store.TryGetStateRootAtBatch(7, out var value));
        ClearHash(source switch
        {
            "latest" => store.GetLatestStateRoot(),
            "at" => store.GetStateRootAtBatch(7),
            _ => value,
        });
        var expected = SampleBatch(7);
        Assert.AreEqual(expected.PostStateRoot, store.GetLatestStateRoot());
        Assert.AreEqual(expected.PostStateRoot, store.GetStateRootAtBatch(7));
        Assert.AreEqual(expected, store.GetBatch(7));
    }

    [TestMethod]
    public void RpcIsolation_EmptyRootsNeverExposeSharedZero()
    {
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Settled);
        Assert.IsFalse(store.TryGetStateRootAtBatch(7, out var value));
        foreach (var root in new[] { store.GetLatestStateRoot(), store.GetStateRootAtBatch(7), value })
        {
            Assert.AreEqual(UInt256.Zero, root);
            Assert.AreNotSame(UInt256.Zero, root);
        }
    }

    [TestMethod]
    [DataRow("inputL1")]
    [DataRow("inputL2")]
    [DataRow("outputL1")]
    [DataRow("outputL2")]
    [DataRow("reopenedL1")]
    [DataRow("reopenedL2")]
    public void RpcIsolation_AssetsRetainBothDirectionsAndCanBeReassigned(string source)
    {
        using var backing = new InMemoryKeyValueStore();
        using var writer = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, backing);
        var l1 = UInt160.Parse("0x" + new string('1', 40));
        var l2 = UInt160.Parse("0x" + new string('2', 40));
        var original = new UInt160(l1.GetSpan());
        var bridged = new UInt160(l2.GetSpan());
        writer.RegisterAsset(l1, l2);
        using var reopened = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, backing);
        var store = source.StartsWith("reopened", StringComparison.Ordinal) ? reopened : writer;
        ClearAsset(source switch
        {
            "inputL1" => l1,
            "inputL2" => l2,
            "outputL1" or "reopenedL1" => store.GetCanonicalAsset(bridged)!,
            _ => store.GetBridgedAsset(original)!,
        });
        Assert.AreEqual(original, store.GetCanonicalAsset(bridged));
        Assert.AreEqual(bridged, store.GetBridgedAsset(original));
        var replacement = UInt160.Parse("0x" + new string('3', 40));
        store.RegisterAsset(replacement, bridged);
        using var restored = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, backing);
        Assert.IsNull(restored.GetBridgedAsset(original));
        Assert.AreEqual(bridged, restored.GetBridgedAsset(replacement));
        Assert.AreEqual(replacement, restored.GetCanonicalAsset(bridged));
    }
}
