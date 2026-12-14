using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using Neo.Json;
using Neo.L2.Batch;

namespace Neo.L2.Settlement.Rpc.UnitTests;

public partial class UT_RpcForcedInclusionFinalizationClient
{
    private static string SnapshotResponse(UInt256 root, ulong head, bool[] flags,
        ulong batch = 7, int status = 3, string state = "HALT", bool replaceState = false)
    {
        var bytes = ConsolidatedCommitment(1001, batch, root);
        if (replaceState)
        {
            var commitment = BatchSerializer.Decode(bytes);
            bytes = BatchSerializer.Encode(commitment with { PostStateRoot = Hash(0x99) });
        }
        var items = new List<object>
        {
            new { type = "Integer", value = status.ToString() },
            new { type = "ByteString", value = Convert.ToBase64String(bytes) },
            new { type = "Integer", value = head.ToString() },
        };
        items.AddRange(flags.Select(flag => new { type = "Boolean", value = flag }));
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 1,
            result = new { state, stack = new[] { new { type = "Array", value = items } } },
        });
    }

    [TestMethod]
    [DataRow("earlier-head")]
    [DataRow("later-head")]
    [DataRow("false-positive")]
    [DataRow("missing")]
    [DataRow("extra")]
    [DataRow("batch")]
    [DataRow("status")]
    [DataRow("fault")]
    [DataRow("root")]
    public async Task ConsumptionSnapshot_RejectsDisagreementBeforeSubmission(string scenario)
    {
        var proof = CreateProof(7, Hash(0x61));
        var root = proof.TxHash;
        var response = scenario switch
        {
            "earlier-head" => SnapshotResponse(root, 6, [false]),
            "later-head" => SnapshotResponse(root, 8, [false]),
            "false-positive" => SnapshotResponse(root, 7, [true]),
            "missing" => SnapshotResponse(root, 7, []),
            "extra" => SnapshotResponse(root, 7, [false, false]),
            "batch" => SnapshotResponse(root, 7, [false], batch: 8),
            "status" => SnapshotResponse(root, 7, [false], status: 1),
            "fault" => SnapshotResponse(root, 7, [false], state: "FAULT"),
            _ => SnapshotResponse(Hash(0x62), 8, [true]),
        };
        using var handler = new QueueHandler(response);
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var sends = 0;
        var client = new RpcForcedInclusionFinalizationClient(rpc, SettlementManager, SettlementManager,
            (_, _) => { sends++; return ValueTask.FromResult(HaltReceipt()); });
        Task Consume() => client.ConsumeAndConfirmAsync(1001, 7, [proof]).AsTask();
        if (scenario is "status" or "fault" or "root")
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(Consume);
        else
            await Assert.ThrowsExactlyAsync<InvalidDataException>(Consume);
        Assert.AreEqual(0, sends);
        StringAssert.Contains(handler.RequestBodies.Single(), "invokescript");
    }

    [TestMethod]
    [DataRow("changed-root")]
    [DataRow("changed-state")]
    [DataRow("rollback")]
    [DataRow("ambiguous")]
    public async Task ConsumptionSnapshot_RechecksBranchAfterBroadcast(string outcome)
    {
        var proof = CreateProof(7, Hash(0x67));
        var root = proof.TxHash;
        var final = outcome switch
        {
            "rollback" => SnapshotResponse(root, 7, [false]),
            "changed-root" => SnapshotResponse(Hash(0x68), 8, [true]),
            "changed-state" => SnapshotResponse(root, 8, [true], replaceState: true),
            _ => SnapshotResponse(root, 8, [true]),
        };
        using var handler = new QueueHandler(SnapshotResponse(root, 7, [false]), BooleanResponse(true), final);
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var sends = 0;
        var client = new RpcForcedInclusionFinalizationClient(rpc, SettlementManager, SettlementManager,
            (_, _) =>
            {
                sends++;
                if (outcome == "ambiguous") throw new IOException("lost response");
                return ValueTask.FromResult(HaltReceipt());
            });
        Task Consume() => client.ConsumeAndConfirmAsync(1001, 7, [proof]).AsTask();
        if (outcome == "ambiguous") await Consume();
        else await Assert.ThrowsExactlyAsync<InvalidDataException>(Consume);
        Assert.AreEqual(1, sends);
        Assert.AreEqual(3, handler.RequestBodies.Count);
        StringAssert.Contains(handler.RequestBodies[2], "invokescript");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ConsumptionSnapshot_RequiresWitnessIdentityEvenWhenAllConsumed(bool replacement)
    {
        var proof = CreateProof(7, Hash(0x67));
        var expected = BatchSerializer.Decode(ConsolidatedCommitment(1001, 7, proof.TxHash))
            with
        { Proof = new byte[] { 1, 2, 3 } };
        using var handler = new QueueHandler(SnapshotResponse(proof.TxHash, 8, [true], replaceState: replacement));
        handler.OnRequest = () =>
        {
            var reader = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
            expected.PostStateRoot.Deserialize(ref reader);
        };
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        IForcedInclusionFinalizationClient client = new RpcForcedInclusionFinalizationClient(
            rpc, SettlementManager, SettlementManager, (_, _) => throw new AssertFailedException());
        Task Consume() => client.ConsumeAndConfirmAsync(expected, [proof]).AsTask();
        if (replacement) await Assert.ThrowsExactlyAsync<InvalidDataException>(Consume);
        else await Consume();
        StringAssert.Contains(handler.RequestBodies.Single(), "invokescript");
    }

    [TestMethod]
    public async Task ConsumptionSnapshot_OneReadForFullyConsumedMaximumBatch()
    {
        var tree = new Neo.L2.State.MerkleTree(Enumerable.Range(0, ForcedQueueBinding.MaxEntriesPerBatch)
            .Select(i => Hash((byte)(i % 255 + 1))).ToArray());
        var proofs = Enumerable.Range(0, tree.LeafCount).Select(i =>
        {
            var path = tree.GetProof(i);
            return CreateProof((ulong)i, path.Leaf, (uint)i, path.Siblings.ToArray());
        }).ToArray();
        using var handler = new QueueHandler(SnapshotResponse(tree.Root, (ulong)proofs.Length,
            Enumerable.Repeat(true, proofs.Length).ToArray()));
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var client = new RpcForcedInclusionFinalizationClient(rpc, SettlementManager, SettlementManager,
            (_, _) => throw new AssertFailedException());
        await client.ConsumeAndConfirmAsync(1001, 7, proofs);
        StringAssert.Contains(handler.RequestBodies.Single(), "invokescript");
    }

    [TestMethod]
    [DataRow("gap")]
    [DataRow("reverse")]
    [DataRow("leaf")]
    [DataRow("repeat-leaf")]
    [DataRow("mixed-depth")]
    [DataRow("too-many")]
    [DataRow("short-page")]
    [DataRow("long-page")]
    [DataRow("short-path")]
    [DataRow("long-path")]
    public async Task ConsumptionProof_RejectsInvalidRangeBeforeRpc(string failure)
    {
        var left = Hash(0x61);
        var right = Hash(0x62);
        var first = CreateProof(7, left, 0, right);
        var second = CreateProof(8, right, 1, left);
        IReadOnlyList<ForcedInclusionConsumptionProof> proofs = failure switch
        {
            "gap" => [first, second with { Nonce = 9 }],
            "reverse" => [first, second with { Nonce = 6 }],
            "leaf" => [second],
            "repeat-leaf" => [first, second with { LeafIndex = 0 }],
            "mixed-depth" => [first, second with { Siblings = [left, right] }],
            "too-many" => Enumerable.Range(0, ForcedQueueBinding.MaxEntriesPerBatch + 1)
                .Select(i => CreateProof((ulong)i, left, (uint)i, Enumerable.Repeat(right, 9).ToArray())).ToArray(),
            "short-page" => new OneItem<ForcedInclusionConsumptionProof>(first, 2),
            "long-page" => new OneItem<ForcedInclusionConsumptionProof>(first, 0),
            "short-path" => [first with { Siblings = new OneItem<UInt256>(right, 2) }],
            _ => [first with { Siblings = new OneItem<UInt256>(right, 0) }],
        };
        using var handler = new QueueHandler();
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var client = CreateClient(rpc, (_, _) => throw new AssertFailedException());
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.ConsumeAndConfirmAsync(1001, 7, proofs).AsTask());
        Assert.IsEmpty(handler.RequestBodies);
    }

    private sealed class OneItem<T>(T item, int count) : IReadOnlyList<T>
    {
        public int Count => count;
        public T this[int index] => item;
        public IEnumerator<T> GetEnumerator() { yield return item; }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [TestMethod]
    [DataRow("already")]
    [DataRow("before")]
    [DataRow("after")]
    [DataRow("ambiguous")]
    public async Task ConsumptionProof_SplitContractsRequireConsistentHead(string stage)
    {
        var proof = CreateProof(7, Hash(0x33));
        string[] reads = stage switch
        {
            "already" => [BooleanResponse(true), StackResponse("Integer", "7")],
            "before" => [BooleanResponse(false), StackResponse("Integer", "6")],
            _ => [BooleanResponse(false), StackResponse("Integer", "7"), BooleanResponse(true), StackResponse("Integer", "7")],
        };
        using var handler = new QueueHandler([RootResponse(proof.TxHash), .. reads]);
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var sends = 0;
        var client = CreateClient(rpc, (_, _) =>
        {
            sends++;
            if (stage == "ambiguous") throw new IOException("lost response");
            return ValueTask.FromResult(HaltReceipt());
        });
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            client.ConsumeAndConfirmAsync(1001, 7, [proof]).AsTask());
        Assert.AreEqual(stage is "before" or "already" ? 0 : 1, sends);
        StringAssert.Contains(handler.RequestBodies.Last(), "getNextForcedNonce");
    }

    [TestMethod]
    public async Task ConsumptionProof_OwnsProofsAndContractHashesAcrossReads()
    {
        var left = Hash(0x61);
        var right = Hash(0x62);
        var root = HashPair(left, right);
        var proofs = new[] { CreateProof(7, left, 0, right), CreateProof(8, right, 1, left) };
        var hub = new UInt160(SettlementManager.GetSpan());
        var registry = new UInt160(ForcedInclusion.GetSpan());
        using var handler = new QueueHandler(RootResponse(root), BooleanResponse(true),
            BooleanResponse(false), StackResponse("Integer", "8"), BooleanResponse(true), StackResponse("Integer", "9"));
        handler.OnRequest = () =>
        {
            if (handler.RequestBodies.Count != 1) return;
            var reader = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
            left.Deserialize(ref reader);
            proofs[1] = CreateProof(12, Hash(0x7F));
        };
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        byte[]? submitted = null;
        var client = new RpcForcedInclusionFinalizationClient(rpc, hub, registry, (script, _) =>
        {
            submitted = script.ToArray();
            return ValueTask.FromResult(HaltReceipt());
        });
        var reset = new Neo.IO.MemoryReader(new byte[2 * UInt160.Length]);
        hub.Deserialize(ref reset);
        registry.Deserialize(ref reset);
        await client.ConsumeAndConfirmAsync(1001, 7, proofs);
        Assert.IsNotNull(submitted);
        Assert.IsTrue(submitted.AsSpan().IndexOf(Hash(0x61).GetSpan()) >= 0);
        StringAssert.Contains(handler.RequestBodies[0], SettlementManager.ToString());
        StringAssert.Contains(handler.RequestBodies[1], ForcedInclusion.ToString());
        StringAssert.Contains(handler.RequestBodies[2], "\"8\"");
        Assert.AreEqual(6, handler.RequestBodies.Count);
    }

    [TestMethod]
    [DataRow("Integer", "2")]
    [DataRow("Integer", "-1")]
    [DataRow("ByteString", "Ag==")]
    [DataRow("ByteString", "1")]
    [DataRow("Array", "1")]
    [DataRow("Any", "")]
    [DataRow("Boolean", "1")]
    public void ConsumptionFlag_RejectsMalformedReadBack(string type, string value)
    {
        var item = new JObject { ["type"] = type, ["value"] = value };
        Assert.ThrowsExactly<InvalidOperationException>(() => RpcContractReader.ParseBoolean(item));
    }

    [TestMethod]
    [DataRow("Boolean", "true", true)]
    [DataRow("Boolean", "false", false)]
    [DataRow("Integer", "0", false)]
    [DataRow("Integer", "1", true)]
    [DataRow("ByteString", "", false)]
    [DataRow("Buffer", "AA==", false)]
    [DataRow("ByteArray", "AQ==", true)]
    public void ConsumptionFlag_AcceptsSupportedRepresentations(string type, string value, bool expected)
    {
        var item = new JObject { ["type"] = type, ["value"] = value };
        Assert.AreEqual(expected, RpcContractReader.ParseBoolean(item));
    }
}
