using Neo.Cryptography;
using Neo.Json;
using Neo.L2.Batch;

namespace Neo.Plugins.L2Rpc.UnitTests;

public partial class UT_L2RpcMethods
{
    private static string Digest(L2BatchCommitment value) =>
        new UInt256(Crypto.Hash256(BatchSerializer.Encode(value))).ToString();

    [TestMethod]
    public void CommitmentFinality_ConcurrentReplacementsKeepStatusAndDigestTogether()
    {
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Settled);
        var first = SampleBatch(7);
        var second = first with { Proof = new byte[] { 0xBB, 0xCC } };
        var a = Digest(first);
        var b = Digest(second);
        Assert.AreNotEqual(a, b);
        store.AddBatch(first, BatchStatus.Pending);
        ClearHash(store.GetBatchStatusWithCommitmentHash(7).CommitmentHash!);
        Assert.AreEqual(a, store.GetBatchStatusWithCommitmentHash(7).CommitmentHash!.ToString());
        System.Threading.Tasks.Parallel.For(0, 512, i =>
        {
            if (i % 4 == 0) store.AddBatch(first, BatchStatus.Pending);
            if (i % 4 == 1) store.AddBatch(second, BatchStatus.Challengeable);
            var (status, digest) = store.GetBatchStatusWithCommitmentHash(7);
            Assert.AreEqual(status == BatchStatus.Pending ? a : b, digest!.ToString());
        });
    }

    [TestMethod]
    [DataRow(BatchStatus.Pending)]
    [DataRow(BatchStatus.Challengeable)]
    [DataRow(BatchStatus.Finalized)]
    public void CommitmentFinality_HashBelongsToExactStoredRecord(BatchStatus status)
    {
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Settled);
        var methods = new L2RpcMethods(store);
        var request = new JArray { 1001, ulong.MaxValue.ToString(), true };
        var first = SampleBatch(ulong.MaxValue);
        store.AddBatch(first, status);
        var value = (JObject)methods.GetL2BatchStatus(request)!;
        Assert.AreEqual(Digest(first), value["commitmentHash"]?.AsString());
        Assert.AreEqual(status.ToString(), value["statusName"]!.AsString());
        foreach (var legacy in new[] { new JArray { 1001, ulong.MaxValue.ToString() },
            new JArray { 1001, ulong.MaxValue.ToString(), false } })
            Assert.IsFalse(((JObject)methods.GetL2BatchStatus(legacy)!).ContainsProperty("commitmentHash"));
        store.Finalize(ulong.MaxValue);
        Assert.AreEqual(Digest(first), methods.GetL2BatchStatus(request)!["commitmentHash"]!.AsString());
        RevertRange(store, ulong.MaxValue, ulong.MaxValue);
        var reverted = (JObject)methods.GetL2BatchStatus(request)!;
        Assert.IsTrue(reverted.ContainsProperty("commitmentHash"));
        Assert.IsNull(reverted["commitmentHash"]);
        var replacement = first with { Proof = new byte[] { 0xFF } };
        store.AddBatch(replacement, BatchStatus.Finalized);
        Assert.AreNotEqual(Digest(first), Digest(replacement));
        Assert.AreEqual(Digest(replacement), methods.GetL2BatchStatus(request)!["commitmentHash"]!.AsString());
    }

    [TestMethod]
    public void CommitmentFinality_UnknownHasExplicitNullIdentity()
    {
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Settled);
        var value = (JObject)new L2RpcMethods(store).GetL2BatchStatus(new JArray { 1001, "7", true })!;
        Assert.IsTrue(value.ContainsProperty("commitmentHash"));
        Assert.IsNull(value["commitmentHash"]);
    }

    [TestMethod]
    public void CommitmentFinality_LegacyStoreCannotPretendToReadAtomically()
    {
        var rpc = new L2RpcMethods(new MinimalRpcStore());
        Assert.AreEqual("Unknown", rpc.GetL2BatchStatus(new JArray { 1001, "7" })!["statusName"]!.AsString());
        Assert.ThrowsExactly<NotSupportedException>(() => rpc.GetL2BatchStatus(new JArray { 1001, "7", true }));
    }

    [TestMethod]
    public void CommitmentFinality_NullHeightDoesNotSelectLatestRoot()
    {
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Settled);
        store.AddBatch(SampleBatch(7), BatchStatus.Finalized);
        var rpc = new L2RpcMethods(store);
        Assert.ThrowsExactly<ArgumentException>(() => rpc.GetL2StateRoot(new JArray { 1001, JToken.Null }));
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("1")]
    [DataRow("\"true\"")]
    public void CommitmentFinality_OptionMustBeBoolean(string json)
    {
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Settled);
        var rpc = new L2RpcMethods(store);
        Assert.ThrowsExactly<ArgumentException>(() => rpc.GetL2BatchStatus(new JArray { 1001, "7", JToken.Parse(json) }));
    }

    [TestMethod]
    [DataRow("getl2batch")]
    [DataRow("getl2batchstatus")]
    [DataRow("getlatestbatchnumber")]
    [DataRow("getl2stateroot")]
    [DataRow("getl2withdrawalproof")]
    [DataRow("getl2messageproof")]
    [DataRow("getl1depositstatus")]
    [DataRow("getcanonicalasset")]
    [DataRow("getbridgedasset")]
    [DataRow("getsecuritylevel")]
    [DataRow("getsecuritylabel")]
    public void CommitmentFinality_RejectsUnusedParameters(string method)
    {
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Settled);
        var rpc = new L2RpcMethods(store);
        var hash = UInt256.Zero.ToString();
        var asset = UInt160.Zero.ToString();
        var error = Assert.ThrowsExactly<ArgumentException>(() => _ = method switch
        {
            "getl2batch" => rpc.GetL2Batch(new JArray { 1001, "7", 1 }),
            "getl2batchstatus" => rpc.GetL2BatchStatus(new JArray { 1001, "7", true, 1 }),
            "getlatestbatchnumber" => rpc.GetLatestBatchNumber(new JArray { 1001, 1 }),
            "getl2stateroot" => rpc.GetL2StateRoot(new JArray { 1001, "7", 1 }),
            "getl2withdrawalproof" => rpc.GetL2WithdrawalProof(new JArray { 1001, hash, 1 }),
            "getl2messageproof" => rpc.GetL2MessageProof(new JArray { 1001, hash, 1 }),
            "getl1depositstatus" => rpc.GetL1DepositStatus(new JArray { 0, "7", 1 }),
            "getcanonicalasset" => rpc.GetCanonicalAsset(new JArray { asset, 1 }),
            "getbridgedasset" => rpc.GetBridgedAsset(new JArray { asset, 1001, 1 }),
            "getsecuritylevel" => rpc.GetSecurityLevel(new JArray { 1001, 1 }),
            "getsecuritylabel" => rpc.GetSecurityLabel(new JArray { 1001, 1 }),
            _ => throw new AssertFailedException(),
        });
        StringAssert.Contains(error.Message, method);
    }
}
