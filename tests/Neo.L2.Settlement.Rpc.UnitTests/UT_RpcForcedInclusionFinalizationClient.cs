using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Neo.Cryptography;
using Neo.Extensions.VM;
using Neo.SmartContract;
using Neo.VM;

namespace Neo.L2.Settlement.Rpc.UnitTests;

[TestClass]
public partial class UT_RpcForcedInclusionFinalizationClient
{
    private static readonly Uri FakeEndpoint = new("http://localhost/jsonrpc");
    private static readonly UInt160 SettlementManager = UInt160.Parse("0x" + new string('1', 40));
    private static readonly UInt160 ForcedInclusion = UInt160.Parse("0x" + new string('2', 40));

    [TestMethod]
    public async Task ConsumeAndConfirm_ValidProofBroadcastsCanonicalInvocationAndReadsBack()
    {
        var proof = CreateProof(1, Hash(0x11));
        using var handler = new QueueHandler(
            RootResponse(proof.TxHash),
            BooleanResponse(false),
            StackResponse("Integer", "1"),
            BooleanResponse(true),
            StackResponse("Integer", "2"));
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        byte[]? submittedScript = null;
        var client = CreateClient(rpc, (script, _) =>
        {
            submittedScript = script.ToArray();
            return ValueTask.FromResult(HaltReceipt());
        });

        await client.ConsumeAndConfirmAsync(1001, 7, [proof]);

        Assert.IsNotNull(submittedScript);
        using var expected = new ScriptBuilder();
        expected.EmitDynamicCall(
            ForcedInclusion,
            "consume",
            CallFlags.All,
            1001u,
            7UL,
            1UL,
            new ContractParameter(ContractParameterType.Array)
            {
                Value = new List<ContractParameter>(),
            },
            0UL);
        CollectionAssert.AreEqual(expected.ToArray(), submittedScript);
        Assert.AreEqual(5, handler.RequestBodies.Count);
        StringAssert.Contains(handler.RequestBodies[0], "getFinalizedTxRoot");
        StringAssert.Contains(handler.RequestBodies[1], "isConsumed");
        StringAssert.Contains(handler.RequestBodies[2], "getNextForcedNonce");
        StringAssert.Contains(handler.RequestBodies[3], "isConsumed");
        StringAssert.Contains(handler.RequestBodies[4], "getNextForcedNonce");
    }

    [TestMethod]
    public async Task ConsumeAndConfirm_AlreadyConsumedIsIdempotent()
    {
        var proof = CreateProof(1, Hash(0x22));
        using var handler = new QueueHandler(RootResponse(proof.TxHash), BooleanResponse(true),
            StackResponse("Integer", "2"));
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var broadcasts = 0;
        var client = CreateClient(rpc, (_, _) =>
        {
            broadcasts++;
            return ValueTask.FromResult(HaltReceipt());
        });

        await client.ConsumeAndConfirmAsync(1001, 7, [proof]);

        Assert.AreEqual(0, broadcasts);
        Assert.AreEqual(3, handler.RequestBodies.Count);
    }

    [TestMethod]
    public async Task ConsumeAndConfirm_PartialPriorSuccessOnlySubmitsRemainingNonce()
    {
        var left = Hash(0x31);
        var right = Hash(0x32);
        var root = HashPair(left, right);
        var first = CreateProof(1, left, 0, right);
        var second = CreateProof(2, right, 1, left);
        using var handler = new QueueHandler(
            RootResponse(root),
            BooleanResponse(true),
            BooleanResponse(false),
            StackResponse("Integer", "2"),
            BooleanResponse(true),
            StackResponse("Integer", "3"));
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var broadcasts = 0;
        var client = CreateClient(rpc, (_, _) =>
        {
            broadcasts++;
            return ValueTask.FromResult(HaltReceipt());
        });

        await client.ConsumeAndConfirmAsync(1001, 7, [first, second]);

        Assert.AreEqual(1, broadcasts);
        Assert.AreEqual(6, handler.RequestBodies.Count);
    }

    [TestMethod]
    public async Task ConsumeAndConfirm_AmbiguousBroadcastReconcilesConcurrentConsumption()
    {
        var proof = CreateProof(1, Hash(0x41));
        using var handler = new QueueHandler(
            RootResponse(proof.TxHash),
            BooleanResponse(false),
            StackResponse("Integer", "1"),
            BooleanResponse(true),
            StackResponse("Integer", "2"));
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var client = CreateClient(
            rpc,
            (_, _) => throw new InvalidOperationException("broadcast response lost"));

        await client.ConsumeAndConfirmAsync(1001, 7, [proof]);

        Assert.AreEqual(5, handler.RequestBodies.Count);
    }

    [TestMethod]
    public async Task ConsumeAndConfirm_WrongFinalizedRootRejectsBeforeBroadcast()
    {
        var proof = CreateProof(1, Hash(0x51));
        using var handler = new QueueHandler(RootResponse(Hash(0x52)));
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var broadcasts = 0;
        var client = CreateClient(rpc, (_, _) =>
        {
            broadcasts++;
            return ValueTask.FromResult(HaltReceipt());
        });

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await client.ConsumeAndConfirmAsync(1001, 7, [proof]));

        Assert.AreEqual(0, broadcasts);
        Assert.AreEqual(1, handler.RequestBodies.Count);
    }

    [TestMethod]
    public async Task ConsumeAndConfirm_ZeroFinalizedRootRejectsBeforeBroadcast()
    {
        var proof = CreateProof(1, Hash(0x61));
        using var handler = new QueueHandler(RootResponse(UInt256.Zero));
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var client = CreateClient(rpc, (_, _) => ValueTask.FromResult(HaltReceipt()));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await client.ConsumeAndConfirmAsync(1001, 7, [proof]));
    }

    [TestMethod]
    public async Task ConsumeAndConfirm_FalseReadbackRejectsConfirmedTransaction()
    {
        var proof = CreateProof(1, Hash(0x71));
        using var handler = new QueueHandler(
            RootResponse(proof.TxHash),
            BooleanResponse(false),
            StackResponse("Integer", "1"),
            BooleanResponse(false));
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var client = CreateClient(rpc, (_, _) => ValueTask.FromResult(HaltReceipt()));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await client.ConsumeAndConfirmAsync(1001, 7, [proof]));
    }

    [TestMethod]
    public async Task ConsumeAndConfirm_DuplicateNonceRejectsBeforeRpcOrBroadcast()
    {
        var proof = CreateProof(1, Hash(0x81));
        using var handler = new QueueHandler();
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var broadcasts = 0;
        var client = CreateClient(rpc, (_, _) =>
        {
            broadcasts++;
            return ValueTask.FromResult(HaltReceipt());
        });

        await Assert.ThrowsExactlyAsync<ArgumentException>(async () =>
            await client.ConsumeAndConfirmAsync(1001, 7, [proof, proof]));

        Assert.AreEqual(0, broadcasts);
        Assert.AreEqual(0, handler.RequestBodies.Count);
    }

    [TestMethod]
    public async Task ConsumeAndConfirm_NonCanonicalLeafIndexRejectsBeforeRpc()
    {
        var proof = CreateProof(1, Hash(0x91), leafIndex: 1);
        using var handler = new QueueHandler();
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var client = CreateClient(rpc, (_, _) => ValueTask.FromResult(HaltReceipt()));

        await Assert.ThrowsExactlyAsync<ArgumentException>(async () =>
            await client.ConsumeAndConfirmAsync(1001, 7, [proof]));

        Assert.AreEqual(0, handler.RequestBodies.Count);
    }

    [TestMethod]
    public async Task ConsumeAndConfirm_InvalidChainOrBatchRejects()
    {
        var proof = CreateProof(1, Hash(0xA1));
        using var handler = new QueueHandler();
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var client = CreateClient(rpc, (_, _) => ValueTask.FromResult(HaltReceipt()));

        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(async () =>
            await client.ConsumeAndConfirmAsync(0, 7, [proof]));
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(async () =>
            await client.ConsumeAndConfirmAsync(1001, 0, [proof]));
        Assert.AreEqual(0, handler.RequestBodies.Count);
    }

    [TestMethod]
    public async Task ConsumeAndConfirm_ConsolidatedRollupHubCommitment_AcceptsNonceZero()
    {
        var proof = CreateProof(0, Hash(0xA1));
        using var handler = new QueueHandler(
            MissingMethodResponse(SettlementManager, "getFinalizedTxRoot", 2),
            StackResponse("Integer", "3"),
            RootResponse(proof.TxHash, ConsolidatedCommitment(1001, 7, proof.TxHash)),
            BooleanResponse(false),
            StackResponse("Integer", "0"),
            BooleanResponse(true),
            StackResponse("Integer", "1"));
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var broadcasts = 0;
        var client = CreateClient(rpc, (_, _) =>
        {
            broadcasts++;
            return ValueTask.FromResult(HaltReceipt());
        });

        await client.ConsumeAndConfirmAsync(1001, 7, [proof]);

        Assert.AreEqual(1, broadcasts);
        Assert.AreEqual(7, handler.RequestBodies.Count);
        StringAssert.Contains(handler.RequestBodies[1], "getBatchStatus");
        StringAssert.Contains(handler.RequestBodies[2], "getBatchCommitment");
    }

    [TestMethod]
    public async Task ConsumeAndConfirm_ConsolidatedRollupHub_RejectsNonFinalizedBatch()
    {
        var proof = CreateProof(0, Hash(0xA2));
        using var handler = new QueueHandler(
            MissingMethodResponse(SettlementManager, "getFinalizedTxRoot", 2),
            StackResponse("Integer", "1"));
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var broadcasts = 0;
        var client = CreateClient(rpc, (_, _) =>
        {
            broadcasts++;
            return ValueTask.FromResult(HaltReceipt());
        });

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await client.ConsumeAndConfirmAsync(1001, 7, [proof]));
        Assert.AreEqual(0, broadcasts);
        Assert.AreEqual(2, handler.RequestBodies.Count);
    }

    [TestMethod]
    public async Task ConsumeAndConfirm_ConsolidatedRollupHub_RejectsWrongRootAndMismatchedIdentity()
    {
        var proof = CreateProof(0, Hash(0xA3));
        using var wrongRootHandler = new QueueHandler(
            MissingMethodResponse(SettlementManager, "getFinalizedTxRoot", 2),
            StackResponse("Integer", "3"),
            RootResponse(Hash(0xA4), ConsolidatedCommitment(1001, 7, Hash(0xA4))));
        using var wrongRootHttp = new HttpClient(wrongRootHandler);
        using var wrongRootRpc = new JsonRpcClient(FakeEndpoint, wrongRootHttp);
        var broadcasts = 0;
        var wrongRootClient = CreateClient(wrongRootRpc, (_, _) =>
        {
            broadcasts++;
            return ValueTask.FromResult(HaltReceipt());
        });
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await wrongRootClient.ConsumeAndConfirmAsync(1001, 7, [proof]));

        using var identityHandler = new QueueHandler(
            MissingMethodResponse(SettlementManager, "getFinalizedTxRoot", 2),
            StackResponse("Integer", "3"),
            RootResponse(proof.TxHash, ConsolidatedCommitment(1001, 8, proof.TxHash)));
        using var identityHttp = new HttpClient(identityHandler);
        using var identityRpc = new JsonRpcClient(FakeEndpoint, identityHttp);
        var identityClient = CreateClient(identityRpc, (_, _) =>
        {
            broadcasts++;
            return ValueTask.FromResult(HaltReceipt());
        });
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await identityClient.ConsumeAndConfirmAsync(1001, 7, [proof]));
        Assert.AreEqual(0, broadcasts);
    }

    [TestMethod]
    public async Task ConsumeAndConfirm_LegacyOtherFault_DoesNotFallBack()
    {
        var proof = CreateProof(0, Hash(0xA5));
        using var handler = new QueueHandler(
            FaultResponse("storage read failed"));
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        var broadcasts = 0;
        var client = CreateClient(rpc, (_, _) =>
        {
            broadcasts++;
            return ValueTask.FromResult(HaltReceipt());
        });

        await Assert.ThrowsExactlyAsync<RpcContractReadException>(async () =>
            await client.ConsumeAndConfirmAsync(1001, 7, [proof]));
        Assert.AreEqual(0, broadcasts);
        Assert.AreEqual(1, handler.RequestBodies.Count);
    }

    private static byte[] ConsolidatedCommitment(uint chainId, ulong batchNumber, UInt256 txRoot)
        => Neo.L2.Batch.BatchSerializer.Encode(new L2BatchCommitment
        {
            ChainId = chainId,
            BatchNumber = batchNumber,
            FirstBlock = 1,
            LastBlock = 1,
            PreStateRoot = Hash(0x01),
            PostStateRoot = Hash(0x02),
            TxRoot = txRoot,
            ReceiptRoot = Hash(0x03),
            WithdrawalRoot = Hash(0x04),
            L2ToL1MessageRoot = Hash(0x05),
            L2ToL2MessageRoot = Hash(0x06),
            DACommitment = Hash(0x07),
            PublicInputHash = Hash(0x08),
            ProofType = ProofType.Multisig,
            Proof = Array.Empty<byte>(),
        });

    private static string MissingMethodResponse(UInt160 contractHash, string method, int parameterCount)
        => FaultResponse(
            $"Method \"{method}\" with {parameterCount} parameter(s) doesn't exist in the contract {contractHash}.");

    private static string FaultResponse(string message)
        => "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"state\":\"FAULT\",\"exception\":" +
            System.Text.Json.JsonSerializer.Serialize(message) + ",\"stack\":[]}}";

    private static RpcForcedInclusionFinalizationClient CreateClient(
        JsonRpcClient rpc,
        RpcForcedInclusionFinalizationClient.SendInvocationAsync sendInvocation)
        => new(rpc, SettlementManager, ForcedInclusion, sendInvocation);

    private static ForcedInclusionConsumptionProof CreateProof(
        ulong nonce,
        UInt256 transactionHash,
        uint leafIndex = 0,
        params UInt256[] siblings)
        => new()
        {
            Nonce = nonce,
            LeafIndex = leafIndex,
            TxHash = transactionHash,
            Siblings = siblings,
        };

    private static UInt256 Hash(byte fill)
    {
        var bytes = new byte[32];
        Array.Fill(bytes, fill);
        return new UInt256(bytes);
    }

    private static UInt256 HashPair(UInt256 left, UInt256 right)
    {
        var pair = new byte[64];
        left.GetSpan().CopyTo(pair);
        right.GetSpan().CopyTo(pair.AsSpan(32));
        return new UInt256(Crypto.Hash256(pair));
    }

    private static RpcTransactionReceipt HaltReceipt()
        => new(Hash(0xF1), "HALT", null, 1, 1);

    private static string RootResponse(UInt256 root, byte[]? commitment = null)
        => StackResponse("ByteString", Convert.ToBase64String(commitment ?? root.GetSpan().ToArray()));

    private static string BooleanResponse(bool value)
        => StackResponse("Boolean", value ? "true" : "false");

    private static string StackResponse(string type, string value)
        => "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"state\":\"HALT\",\"stack\":[{\"type\":\"" +
            type + "\",\"value\":\"" + value + "\"}]}}";

    private sealed class QueueHandler : HttpMessageHandler
    {
        private readonly Queue<string> _responses;

        public QueueHandler(params string[] responses)
        {
            _responses = new Queue<string>(responses);
        }

        public List<string> RequestBodies { get; } = [];
        public Action? OnRequest { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            long requestId = 0;
            if (request.Content is not null)
            {
                var requestBody = await request.Content.ReadAsStringAsync(cancellationToken)
                    .ConfigureAwait(false);
                RequestBodies.Add(requestBody);
                OnRequest?.Invoke();
                using var requestJson = JsonDocument.Parse(requestBody);
                requestId = requestJson.RootElement.GetProperty("id").GetInt64();
            }

            if (_responses.Count == 0)
                throw new InvalidOperationException("No queued RPC response.");
            var responseBody = _responses.Dequeue().Replace(
                "\"id\":1",
                $"\"id\":{requestId}",
                StringComparison.Ordinal);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    responseBody,
                    Encoding.UTF8,
                    "application/json"),
            };
        }
    }
}
