using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Neo.Json;
using Neo.L2.Batch;
using Neo.L2.State;
using Neo.L2.Telemetry;

namespace Neo.L2.Settlement.Rpc.UnitTests;

[TestClass]
public class UT_RpcSettlementClient
{
    /// <summary>HttpMessageHandler that captures the request body and replies with a canned response.</summary>
    private sealed class StubHandler : HttpMessageHandler
    {
        public string LastRequestBody { get; private set; } = "";
        public string ResponseBody { get; set; } = "";
        public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is not null)
            {
                LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            return new HttpResponseMessage(StatusCode)
            {
                Content = new StringContent(ResponseBody, Encoding.UTF8, "application/json"),
            };
        }
    }

    private static readonly Uri FakeEndpoint = new("http://localhost/jsonrpc");

    [TestMethod]
    public async Task JsonRpcClient_SendsCanonicalEnvelope()
    {
        var stub = new StubHandler { ResponseBody = "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":42}" };
        using var http = new HttpClient(stub);
        using var client = new JsonRpcClient(FakeEndpoint, http);

        var result = await client.CallAsync("ping", new JArray { 1, "hi" });
        Assert.AreEqual(42, (int)result!.AsNumber());

        StringAssert.Contains(stub.LastRequestBody, "\"jsonrpc\":\"2.0\"");
        StringAssert.Contains(stub.LastRequestBody, "\"method\":\"ping\"");
        StringAssert.Contains(stub.LastRequestBody, "\"id\":1");
    }

    [TestMethod]
    public async Task JsonRpcClient_NetworkError_WrappedAsJsonRpcException()
    {
        // SendAsync throws HttpRequestException (connection refused / DNS fail / TLS).
        // Wrap as JsonRpcException so callers see the uniform contract.
        var stub = new ThrowingHandler { ToThrow = new HttpRequestException("connection refused") };
        using var http = new HttpClient(stub);
        using var client = new JsonRpcClient(FakeEndpoint, http);

        var ex = await Assert.ThrowsExactlyAsync<JsonRpcException>(async () =>
            await client.CallAsync("ping", new JArray()));
        Assert.AreEqual(-32603, ex.Code);
        StringAssert.Contains(ex.Message, "connection refused");
    }

    [TestMethod]
    public async Task JsonRpcClient_CallerCancellation_PropagatesOperationCanceled()
    {
        // Caller-driven cancellation must NOT be wrapped — the caller expects
        // OperationCanceledException so they can distinguish their own cancel from a
        // server-side failure.
        var stub = new ThrowingHandler { ToThrow = new TaskCanceledException("cancelled") };
        using var http = new HttpClient(stub);
        using var client = new JsonRpcClient(FakeEndpoint, http);

        var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () =>
            await client.CallAsync("ping", new JArray(), cts.Token));
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        public Exception ToThrow { get; set; } = new InvalidOperationException();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw ToThrow;
        }
    }

    [TestMethod]
    public async Task JsonRpcClient_HttpError_ThrowsJsonRpcException()
    {
        // Symmetric with the malformed-JSON test: server returns HTTP 502. Used to leak
        // as HttpRequestException from EnsureSuccessStatusCode; now wraps as JsonRpcException
        // so callers see one exception type for all RPC failure modes.
        var stub = new StubHandler
        {
            ResponseBody = "Bad Gateway\n",
            StatusCode = HttpStatusCode.BadGateway,
        };
        using var http = new HttpClient(stub);
        using var client = new JsonRpcClient(FakeEndpoint, http);

        var ex = await Assert.ThrowsExactlyAsync<JsonRpcException>(async () =>
            await client.CallAsync("ping", new JArray()));
        Assert.AreEqual(-32603, ex.Code);
        StringAssert.Contains(ex.Message, "502");
    }

    [TestMethod]
    public async Task JsonRpcClient_MalformedJson_ThrowsJsonRpcException()
    {
        // Server returns malformed JSON (e.g. proxy error page in HTML, or truncated body).
        // The client must wrap this as a JsonRpcException so callers don't have to handle
        // disparate parser exceptions.
        var stub = new StubHandler { ResponseBody = "<html><body>502 Bad Gateway</body></html>" };
        using var http = new HttpClient(stub);
        using var client = new JsonRpcClient(FakeEndpoint, http);

        var ex = await Assert.ThrowsExactlyAsync<JsonRpcException>(async () =>
            await client.CallAsync("ping", new JArray()));
        Assert.AreEqual(-32700, ex.Code, "JSON-RPC 2.0 spec code for parse error");
    }

    [TestMethod]
    public async Task JsonRpcClient_SurfacesRpcError()
    {
        var stub = new StubHandler
        {
            ResponseBody = "{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":-32601,\"message\":\"method not found\"}}",
        };
        using var http = new HttpClient(stub);
        using var client = new JsonRpcClient(FakeEndpoint, http);

        var ex = await Assert.ThrowsExactlyAsync<JsonRpcException>(async () =>
            await client.CallAsync("missing", new JArray()));
        Assert.AreEqual(-32601, ex.Code);
    }

    [TestMethod]
    public async Task JsonRpcClient_ApplicationErrors_TripCircuitBreaker()
    {
        // HTTP 200 + JSON-RPC error / parse failure must count as endpoint failures so a
        // degraded node cannot keep the circuit closed forever under load.
        var stub = new StubHandler
        {
            ResponseBody = "{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":-32603,\"message\":\"internal\"}}",
        };
        using var http = new HttpClient(stub);
        var breaker = new CircuitBreaker("rpc-test", failureThreshold: 2, openTimeout: TimeSpan.FromHours(1));
        using var client = new JsonRpcClient(FakeEndpoint, http, breaker);

        await Assert.ThrowsExactlyAsync<JsonRpcException>(async () =>
            await client.CallAsync("ping", new JArray()));
        Assert.AreEqual(1, breaker.FailureCount);
        Assert.AreEqual(CircuitState.Closed, breaker.State);

        await Assert.ThrowsExactlyAsync<JsonRpcException>(async () =>
            await client.CallAsync("ping", new JArray()));
        Assert.AreEqual(CircuitState.Open, breaker.State);

        var open = await Assert.ThrowsExactlyAsync<JsonRpcException>(async () =>
            await client.CallAsync("ping", new JArray()));
        StringAssert.Contains(open.Message, "circuit breaker open");
    }

    [TestMethod]
    public async Task SettlementClient_GetCanonicalStateRoot_ParsesByteString()
    {
        var rootBytes = new byte[32];
        for (var i = 0; i < 32; i++) rootBytes[i] = (byte)(i + 1);
        var b64 = Convert.ToBase64String(rootBytes);
        var stub = new StubHandler
        {
            ResponseBody = "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"state\":\"HALT\",\"gasconsumed\":\"100\",\"stack\":[{\"type\":\"ByteString\",\"value\":\"" + b64 + "\"}]}}",
        };
        using var http = new HttpClient(stub);
        var rpc = new JsonRpcClient(FakeEndpoint, http);
        using var settlement = new RpcSettlementClient(
            rpc,
            UInt160.Parse("0x" + new string('1', 40)),
            (sm, method, bytes, l1h, bch, forced, ct) => new ValueTask<UInt256>(UInt256.Zero));

        var root = await settlement.GetCanonicalStateRootAsync(1001);
        Assert.AreEqual(new UInt256(rootBytes), root);
    }

    [TestMethod]
    [DataRow("Any", "")]
    [DataRow("Integer", "Aw==")]
    [DataRow("Array", "3")]
    [DataRow("ByteString", "Aw==")]
    [DataRow("Integer", "5")]
    [DataRow("Integer", "-1")]
    public async Task SettlementRead_StatusRejectsUnsupportedStackItems(string type, string value)
    {
        var stub = new StubHandler { ResponseBody = StatusResponse(type, value) };
        using var http = new HttpClient(stub);
        using var settlement = Reader(http);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => settlement.GetBatchStatusAsync(1001, 7).AsTask());
    }

    private static string StatusResponse(string type, string value)
        => System.Text.Json.JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 1,
            result = new { state = "HALT", stack = new[] { new { type, value } } },
        });

    private static RpcSettlementClient Reader(HttpClient http, UInt160? hub = null)
        => new(new JsonRpcClient(FakeEndpoint, http), hub ?? UInt160.Parse("0x" + new string('1', 40)),
            (_, _, _, _, _, _, _) => throw new AssertFailedException());

    [TestMethod]
    [DataRow("root")]
    [DataRow("commitment")]
    public async Task SettlementRead_RejectsNonByteStorage(string method)
    {
        var bytes = method == "root" ? new byte[32] : BatchSerializer.Encode(RpcCommitment(1001, 7));
        var stub = new StubHandler { ResponseBody = StatusResponse("Integer", Convert.ToBase64String(bytes)) };
        using var http = new HttpClient(stub);
        using var settlement = Reader(http);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => method == "root"
            ? (Task)settlement.GetCanonicalStateRootAsync(1001).AsTask()
            : settlement.GetBatchCommitmentAsync(1001, 7).AsTask());
    }

    [TestMethod]
    public async Task SettlementRead_HubAddressCannotBeRedirectedAfterConstruction()
    {
        var hub = UInt160.Parse("0x" + new string('1', 40));
        var address = hub.ToString();
        var stub = new StubHandler { ResponseBody = StatusResponse("Integer", "3") };
        using var http = new HttpClient(stub);
        using var settlement = Reader(http, hub);
        var reader = new Neo.IO.MemoryReader(Enumerable.Repeat((byte)0x22, UInt160.Length).ToArray());
        hub.Deserialize(ref reader);
        await settlement.GetBatchStatusAsync(1001, 7);
        StringAssert.Contains(stub.LastRequestBody, address);
    }

    private static string SnapshotBody(params object[] fields) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 1,
            result = new { state = "HALT", stack = new[] { new { type = "Array", value = fields } } },
        });

    [TestMethod]
    [DataRow(BatchStatus.Unknown)]
    [DataRow(BatchStatus.Pending)]
    [DataRow(BatchStatus.Challengeable)]
    [DataRow(BatchStatus.Finalized)]
    [DataRow(BatchStatus.Reverted)]
    public async Task SettlementRead_RpcSnapshotHasOneTypedPairPerHeight(BatchStatus status)
    {
        var expected = status is BatchStatus.Unknown or BatchStatus.Reverted ? null : RpcCommitment(1001, 7);
        var stub = new StubHandler
        {
            ResponseBody = SnapshotBody(
                new { type = "Integer", value = ((int)status).ToString() },
                new { type = "ByteString", value = expected is null ? "" : Convert.ToBase64String(BatchSerializer.Encode(expected)) }),
        };
        using var http = new HttpClient(stub);
        using var settlement = Reader(http);

        var snapshot = await settlement.GetBatchSnapshotAsync(1001, 7);
        Assert.AreEqual(status, snapshot.Status);
        Assert.AreEqual(expected, snapshot.Commitment);
        StringAssert.Contains(stub.LastRequestBody, "\"invokescript\"");
    }

    [TestMethod]
    [DataRow("array")]
    [DataRow("short")]
    [DataRow("extra")]
    [DataRow("status-type")]
    [DataRow("undefined")]
    [DataRow("missing")]
    [DataRow("unknown-with-commitment")]
    [DataRow("reverted-with-commitment")]
    [DataRow("wrong-id")]
    [DataRow("oversize")]
    [DataRow("truncated")]
    [DataRow("wrong-empty-type")]
    public async Task SettlementRead_RpcSnapshotRejectsInvalidPair(string failure)
    {
        var status = new { type = "Integer", value = "3" };
        var bytes = BatchSerializer.Encode(RpcCommitment(1001, 7));
        var item = new { type = "ByteString", value = Convert.ToBase64String(bytes) };
        var stub = new StubHandler
        {
            ResponseBody = failure switch
            {
                "array" => StatusResponse("Integer", "3"),
                "short" => SnapshotBody(status),
                "extra" => SnapshotBody(status, item, item),
                "status-type" => SnapshotBody(new { type = "ByteString", value = "Aw==" }, item),
                "undefined" => SnapshotBody(status with { value = "5" }, item),
                "missing" => SnapshotBody(status, item with { value = "" }),
                "unknown-with-commitment" => SnapshotBody(status with { value = "0" }, item),
                "reverted-with-commitment" => SnapshotBody(status with { value = "4" }, item),
                "wrong-id" => SnapshotBody(status, item with
                {
                    value = Convert.ToBase64String(BatchSerializer.Encode(RpcCommitment(1002, 7))),
                }),
                "truncated" => SnapshotBody(status, item with { value = "AQ==" }),
                "oversize" => SnapshotBody(status, item with { value = Convert.ToBase64String(new byte[65536]) }),
                _ => SnapshotBody(status with { value = "4" }, new { type = "Any", value = "" }),
            },
        };
        using var http = new HttpClient(stub);
        using var settlement = Reader(http);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => settlement.GetBatchSnapshotAsync(1001, 7).AsTask());
        StringAssert.Contains(stub.LastRequestBody, "\"invokescript\"");
    }

    [TestMethod]
    public async Task SettlementRead_SignerCannotChangeTheNextRollupHubDestination()
    {
        var hub = UInt160.Parse("0x" + new string('1', 40));
        var expected = new UInt160(hub.GetSpan());
        var reply = UInt256.Parse("0x" + new string('7', 64));
        var stub = new StubHandler();
        using var http = new HttpClient(stub);
        using var rpc = new JsonRpcClient(FakeEndpoint, http);
        using var client = new RpcSettlementClient(rpc, hub, (address, _, _, _, _, _, _) =>
        {
            Assert.AreEqual(expected, address);
            var reader = new Neo.IO.MemoryReader(new byte[UInt160.Length]);
            address.Deserialize(ref reader);
            return ValueTask.FromResult(reply);
        });
        var batch = RpcCommitment(1001, 7) with { ProofType = ProofType.Zk };
        var inputs = PublicInputs.FromCommitment(batch, UInt256.Zero, UInt256.Zero, 0,
            ForcedQueueBinding.Compute(1001, 0, []));
        batch = batch with { PublicInputHash = StateRootCalculator.HashPublicInputs(inputs) };
        var tx = await client.SubmitBatchAsync(batch, inputs);
        var clear = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
        tx.Deserialize(ref clear);
        Assert.AreEqual(expected, hub);
        Assert.AreNotEqual(UInt256.Zero, reply);
        Assert.AreEqual(reply, await client.SubmitAndFinalizeBatchAsync(batch, inputs));
    }

    [TestMethod]
    public async Task SettlementRead_TransactionLookupRetainsCallerIdentityAcrossBothReads()
    {
        var tx = UInt256.Parse("0x" + new string('a', 64));
        var original = tx.ToString();
        var block = UInt256.Parse("0x" + new string('b', 64));
        var stub = new RoutingHandler((method, id) =>
        {
            if (method == "getrawtransaction")
            {
                var clear = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
                tx.Deserialize(ref clear);
                return $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{{\"hash\":\"{original}\",\"blockhash\":\"{block}\"}}}}";
            }
            return $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{{\"txid\":\"{original}\",\"executions\":[{{\"vmstate\":\"HALT\"}}]}}}}";
        });
        using var http = new HttpClient(stub);
        using var settlement = Reader(http);
        Assert.AreEqual(SettlementTransactionStatus.Confirmed, await settlement.GetTransactionStatusAsync(tx));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SettlementRead_RejectsInvalidSnapshotKeysBeforeLookup(bool memory)
    {
        var stub = new StubHandler();
        using var http = new HttpClient(stub);
        using var rpc = Reader(http);
        ISettlementBatchSnapshotClient client = memory ? new InMemorySettlementClient() : rpc;
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => client.GetBatchSnapshotAsync(0, 1).AsTask());
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => client.GetBatchSnapshotAsync(1001, 0).AsTask());
        Assert.AreEqual("", stub.LastRequestBody);
    }

    [TestMethod]
    public async Task SettlementClient_GetBatchStatus_ParsesIntegerStack()
    {
        var stub = new StubHandler
        {
            ResponseBody = "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"state\":\"HALT\",\"gasconsumed\":\"100\",\"stack\":[{\"type\":\"Integer\",\"value\":\"3\"}]}}",
        };
        using var http = new HttpClient(stub);
        var rpc = new JsonRpcClient(FakeEndpoint, http);
        using var settlement = new RpcSettlementClient(
            rpc,
            UInt160.Parse("0x" + new string('1', 40)),
            (sm, method, bytes, l1h, bch, forced, ct) => new ValueTask<UInt256>(UInt256.Zero));

        var status = await settlement.GetBatchStatusAsync(1001, 7);
        Assert.AreEqual(BatchStatus.Finalized, status);
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("fault")]
    [DataRow("zero")]
    [DataRow("lowercase")]
    public async Task PendingFinality_RequiresConfirmedReceipt(string scenario)
    {
        var batch = RpcCommitment(1001, 7);
        var inputs = PublicInputs.FromCommitment(batch, UInt256.Zero, UInt256.Zero, 0,
            ForcedQueueBinding.Compute(1001, 0, []));
        batch = batch with { PublicInputHash = StateRootCalculator.HashPublicInputs(inputs) };
        var calls = 0;
        var client = new RpcPendingBatchFinalizer(UInt160.Parse("0x" + new string('1', 40)), (_, _) =>
        {
            calls++;
            var hash = scenario == "zero" ? UInt256.Zero : batch.PostStateRoot;
            var state = scenario switch { "fault" => "FAULT", "lowercase" => "halt", _ => "HALT" };
            return ValueTask.FromResult<RpcTransactionReceipt>(
                scenario == "null" ? null! : new RpcTransactionReceipt(hash, state, null, 1, 1));
        });
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await client.FinalizePendingBatchAsync(batch, inputs));
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    [DataRow("empty")]
    [DataRow("oversized")]
    [DataRow("optimistic")]
    [DataRow("none")]
    [DataRow("mismatch")]
    [DataRow("cancelled")]
    public async Task PendingFinality_RejectsInvalidInvocationBeforeSigning(string scenario)
    {
        var batch = RpcCommitment(1001, 7);
        var inputs = PublicInputs.FromCommitment(batch, UInt256.Zero, UInt256.Zero, 0,
            ForcedQueueBinding.Compute(1001, 0, []));
        batch = batch with { PublicInputHash = StateRootCalculator.HashPublicInputs(inputs) };
        batch = scenario switch
        {
            "empty" => batch with { Proof = default },
            "oversized" => batch with { Proof = new byte[ushort.MaxValue - BatchSerializer.CommitmentFixedSize + 1] },
            "optimistic" => batch with { ProofType = ProofType.Optimistic },
            "none" => batch with { ProofType = ProofType.None },
            "mismatch" => batch with { BatchNumber = 6 },
            _ => batch,
        };
        var client = new RpcPendingBatchFinalizer(UInt160.Parse("0x" + new string('1', 40)),
            (_, _) => throw new AssertFailedException("must not sign"));
        if (scenario == "cancelled")
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () =>
                await client.FinalizePendingBatchAsync(batch, inputs, new CancellationToken(true)));
        else
            await Assert.ThrowsExactlyAsync<ArgumentException>(async () =>
                await client.FinalizePendingBatchAsync(batch, inputs));
    }

    private static L2BatchCommitment RpcCommitment(uint chainId, ulong batchNumber) => new()
    {
        ChainId = chainId,
        BatchNumber = batchNumber,
        FirstBlock = 10,
        LastBlock = 12,
        PreStateRoot = UInt256.Zero,
        PostStateRoot = UInt256.Parse("0x" + new string('a', 64)),
        TxRoot = UInt256.Zero,
        ReceiptRoot = UInt256.Zero,
        WithdrawalRoot = UInt256.Zero,
        L2ToL1MessageRoot = UInt256.Zero,
        L2ToL2MessageRoot = UInt256.Zero,
        DACommitment = UInt256.Zero,
        PublicInputHash = UInt256.Zero,
        ProofType = ProofType.Multisig,
        Proof = new byte[] { 0xAB, 0xCD },
    };

    private static string ByteStringInvocationResponse(byte[] bytes) =>
        "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"state\":\"HALT\",\"gasconsumed\":\"100\",\"stack\":[{\"type\":\"ByteString\",\"value\":\"" +
        Convert.ToBase64String(bytes) + "\"}]}}";

    [TestMethod]
    public async Task SettlementClient_GetBatchCommitment_DecodesCanonicalBytesAndChecksRequest()
    {
        var expected = RpcCommitment(1001, 7);
        var stub = new StubHandler
        {
            ResponseBody = ByteStringInvocationResponse(BatchSerializer.Encode(expected)),
        };
        using var http = new HttpClient(stub);
        var rpc = new JsonRpcClient(FakeEndpoint, http);
        using var settlement = new RpcSettlementClient(
            rpc,
            UInt160.Parse("0x" + new string('1', 40)),
            (sm, method, bytes, l1h, bch, forced, ct) => new ValueTask<UInt256>(UInt256.Zero));

        var actual = await settlement.GetBatchCommitmentAsync(1001, 7);
        Assert.AreEqual(expected, actual);
        StringAssert.Contains(stub.LastRequestBody, "\"method\":\"invokefunction\"");
        StringAssert.Contains(stub.LastRequestBody, "getBatchCommitment");
    }

    [TestMethod]
    public async Task SettlementClient_GetBatchCommitment_RejectsMissingCommitment()
    {
        var stub = new StubHandler { ResponseBody = ByteStringInvocationResponse([]) };
        using var http = new HttpClient(stub);
        var rpc = new JsonRpcClient(FakeEndpoint, http);
        using var settlement = new RpcSettlementClient(
            rpc,
            UInt160.Parse("0x" + new string('1', 40)),
            (sm, method, bytes, l1h, bch, forced, ct) => new ValueTask<UInt256>(UInt256.Zero));

        var exception = await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await settlement.GetBatchCommitmentAsync(1001, 7));
        StringAssert.Contains(exception.Message, "1001/7");
    }

    [TestMethod]
    public async Task SettlementClient_GetBatchCommitment_RejectsMismatchedIdentity()
    {
        var stub = new StubHandler
        {
            ResponseBody = ByteStringInvocationResponse(
                BatchSerializer.Encode(RpcCommitment(2002, 8))),
        };
        using var http = new HttpClient(stub);
        var rpc = new JsonRpcClient(FakeEndpoint, http);
        using var settlement = new RpcSettlementClient(
            rpc,
            UInt160.Parse("0x" + new string('1', 40)),
            (sm, method, bytes, l1h, bch, forced, ct) => new ValueTask<UInt256>(UInt256.Zero));

        var exception = await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await settlement.GetBatchCommitmentAsync(1001, 7));
        StringAssert.Contains(exception.Message, "2002/8");
        StringAssert.Contains(exception.Message, "1001/7");
    }

    [TestMethod]
    public async Task Dispose_CallerOwnedHttpRejectsFurtherRpcAndSettlementCalls()
    {
        var stub = new StubHandler
        {
            ResponseBody = "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":true}",
        };
        using var http = new HttpClient(stub);
        var rpc = new JsonRpcClient(FakeEndpoint, http);
        var settlement = new RpcSettlementClient(
            rpc,
            UInt160.Parse("0x" + new string('1', 40)),
            (sm, method, bytes, l1h, bch, forced, ct) => new ValueTask<UInt256>(UInt256.Zero));

        settlement.Dispose();
        settlement.Dispose();

        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () =>
            await settlement.GetBatchStatusAsync(1001, 1));
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () =>
            await rpc.CallAsync("ping", new JArray()));
    }

    [TestMethod]
    public async Task SettlementClient_GetTransactionStatus_DistinguishesPendingAndConfirmed()
    {
        var confirmed = false;
        var stub = new RoutingHandler((method, id) =>
        {
            if (method == "getrawtransaction")
            {
                return confirmed
                    ? $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{{\"hash\":\"{UInt256.Zero}\",\"blockhash\":\"0x2222222222222222222222222222222222222222222222222222222222222222\"}}}}"
                    : $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{{\"hash\":\"{UInt256.Zero}\"}}}}";
            }
            if (method == "getapplicationlog")
            {
                return $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{{\"executions\":[{{\"vmstate\":\"HALT\"}}]}}}}";
            }
            throw new InvalidOperationException($"unexpected RPC method {method}");
        });
        using var http = new HttpClient(stub);
        var rpc = new JsonRpcClient(FakeEndpoint, http);
        using var settlement = new RpcSettlementClient(
            rpc,
            UInt160.Parse("0x" + new string('1', 40)),
            (sm, method, bytes, l1h, bch, forced, ct) => new ValueTask<UInt256>(UInt256.Zero));

        Assert.AreEqual(
            SettlementTransactionStatus.Pending,
            await settlement.GetTransactionStatusAsync(UInt256.Zero));

        confirmed = true;
        Assert.AreEqual(
            SettlementTransactionStatus.Confirmed,
            await settlement.GetTransactionStatusAsync(UInt256.Zero));
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("{\"executions\":[]}")]
    [DataRow("{\"executions\":[{}]}")]
    [DataRow("{\"executions\":[{\"vmstate\":\"HALT\"},{\"vmstate\":\"BREAK\"}]}")]
    [DataRow("{\"executions\":[{\"vmstate\":\"HALT\"}],\"txid\":\"invalid\"}")]
    public async Task SettlementClient_GetTransactionStatus_InconclusiveLogCannotConfirmOrRevert(string log)
    {
        var tx = UInt256.Parse("0x" + new string('a', 64));
        var block = UInt256.Parse("0x" + new string('b', 64));
        var stub = new RoutingHandler((method, id) =>
        {
            var body = method == "getrawtransaction"
                ? $"{{\"hash\":\"{tx}\",\"blockhash\":\"{block}\"}}" : log;
            return $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{body}}}";
        });
        using var http = new HttpClient(stub);
        using var settlement = new RpcSettlementClient(new JsonRpcClient(FakeEndpoint, http),
            UInt160.Parse("0x" + new string('1', 40)), (_, _, _, _, _, _, _) => throw new AssertFailedException());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await settlement.GetTransactionStatusAsync(tx));
    }

    [TestMethod]
    [DataRow("a", "invalid")]
    [DataRow("b", "valid")]
    public async Task SettlementClient_GetTransactionStatus_RejectsUnrelatedTransactionOrMalformedBlock(string digit, string block)
    {
        var returned = UInt256.Parse("0x" + new string(digit[0], 64));
        var blockHash = block == "valid" ? "0x" + new string('c', 64) : block;
        var stub = new RoutingHandler((method, id) =>
        {
            Assert.AreEqual("getrawtransaction", method);
            return $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{{\"hash\":\"{returned}\",\"blockhash\":\"{blockHash}\"}}}}";
        });
        using var http = new HttpClient(stub);
        using var settlement = new RpcSettlementClient(new JsonRpcClient(FakeEndpoint, http),
            UInt160.Parse("0x" + new string('1', 40)), (_, _, _, _, _, _, _) => throw new AssertFailedException());
        var tx = UInt256.Parse("0x" + new string('a', 64));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await settlement.GetTransactionStatusAsync(tx));
    }

    [TestMethod]
    public async Task SettlementClient_GetTransactionStatus_FaultedApplicationLogReturnsReverted()
    {
        var stub = new RoutingHandler((method, id) =>
        {
            if (method == "getrawtransaction")
                return $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{{\"hash\":\"{UInt256.Zero}\",\"blockhash\":\"0x2222222222222222222222222222222222222222222222222222222222222222\"}}}}";
            if (method == "getapplicationlog")
                return $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{{\"executions\":[{{\"vmstate\":\"FAULT\"}}]}}}}";
            throw new InvalidOperationException($"unexpected RPC method {method}");
        });
        using var http = new HttpClient(stub);
        var rpc = new JsonRpcClient(FakeEndpoint, http);
        using var settlement = new RpcSettlementClient(
            rpc,
            UInt160.Parse("0x" + new string('1', 40)),
            (sm, method, bytes, l1h, bch, forced, ct) => new ValueTask<UInt256>(UInt256.Zero));

        Assert.AreEqual(
            SettlementTransactionStatus.Reverted,
            await settlement.GetTransactionStatusAsync(UInt256.Zero));
    }

    [TestMethod]
    public async Task JsonRpcClient_UnknownTransactionDoesNotTripCircuitBreaker()
    {
        var breaker = new CircuitBreaker("unknown-tx-test", failureThreshold: 1, openTimeout: TimeSpan.FromMinutes(5));
        var stub = new StubHandler
        {
            ResponseBody = "{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":-100,\"message\":\"Unknown transaction\"}}",
        };
        using var http = new HttpClient(stub);
        using var rpc = new JsonRpcClient(FakeEndpoint, http, breaker);

        await Assert.ThrowsExactlyAsync<JsonRpcException>(async () =>
            await rpc.CallAsync("getrawtransaction", new JArray { "0x00" }));
        Assert.AreEqual(CircuitState.Closed, breaker.State);
        Assert.AreEqual(0, breaker.FailureCount);
    }

    [TestMethod]
    public async Task JsonRpcClient_CallerCancellationReleasesHalfOpenProbe()
    {
        var now = DateTimeOffset.UtcNow;
        var breaker = new CircuitBreaker(
            "cancel-probe-test",
            failureThreshold: 1,
            openTimeout: TimeSpan.FromSeconds(5),
            timeProvider: new FixedAdvanceTimeProvider(now, out var advance));
        breaker.RecordFailure();
        Assert.AreEqual(CircuitState.Open, breaker.State);
        advance(TimeSpan.FromSeconds(6));
        Assert.AreEqual(CircuitState.HalfOpen, breaker.State);

        var throwCancel = true;
        var stub = new RoutingHandler((_, id) =>
        {
            if (throwCancel) throw new TaskCanceledException("caller aborted");
            return $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":42}}";
        });
        using var http = new HttpClient(stub);
        using var rpc = new JsonRpcClient(FakeEndpoint, http, breaker);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () =>
            await rpc.CallAsync("ping", new JArray(), cts.Token));
        Assert.AreEqual(CircuitState.HalfOpen, breaker.State);

        throwCancel = false;
        var res = await rpc.CallAsync("ping", new JArray());
        Assert.AreEqual(42, (int)res!.AsNumber());
        Assert.AreEqual(CircuitState.Closed, breaker.State);
    }

    private sealed class RoutingHandler(Func<string, long, string> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var obj = (JObject)JToken.Parse(body)!;
            var method = obj["method"]!.AsString();
            var id = (long)obj["id"]!.AsNumber();
            var response = respond(method, id);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class FixedAdvanceTimeProvider : global::System.TimeProvider
    {
        private DateTimeOffset _now;
        public FixedAdvanceTimeProvider(DateTimeOffset start, out Action<TimeSpan> advance)
        {
            _now = start;
            advance = delta => _now += delta;
        }
        public override DateTimeOffset GetUtcNow() => _now;
    }

    [TestMethod]
    public async Task SettlementClient_GetTransactionStatus_UnknownTransactionFailsClosed()
    {
        var stub = new StubHandler
        {
            ResponseBody = "{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":-100,\"message\":\"Unknown transaction\"}}",
        };
        using var http = new HttpClient(stub);
        var rpc = new JsonRpcClient(FakeEndpoint, http);
        using var settlement = new RpcSettlementClient(
            rpc,
            UInt160.Parse("0x" + new string('1', 40)),
            (sm, method, bytes, l1h, bch, forced, ct) => new ValueTask<UInt256>(UInt256.Zero));

        Assert.AreEqual(
            SettlementTransactionStatus.Unknown,
            await settlement.GetTransactionStatusAsync(UInt256.Zero));
    }

    [TestMethod]
    public async Task SettlementClient_FaultedStateThrows()
    {
        var stub = new StubHandler
        {
            ResponseBody = "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"state\":\"FAULT\",\"gasconsumed\":\"100\",\"stack\":[]}}",
        };
        using var http = new HttpClient(stub);
        var rpc = new JsonRpcClient(FakeEndpoint, http);
        using var settlement = new RpcSettlementClient(
            rpc,
            UInt160.Parse("0x" + new string('1', 40)),
            (sm, method, bytes, l1h, bch, forced, ct) => new ValueTask<UInt256>(UInt256.Zero));

        var ex = await Assert.ThrowsExactlyAsync<RpcContractReadException>(async () =>
            await settlement.GetBatchStatusAsync(1001, 7));
        Assert.AreEqual("getBatchStatus", ex.ContractMethod);
        Assert.AreEqual("FAULT", ex.VmState);
        Assert.IsNull(ex.FaultMessage);
        Assert.IsFalse(ex.IsMissingMethod);
    }

    [TestMethod]
    public async Task SettlementClient_SubmitBatch_DelegatesToSigner()
    {
        var stub = new StubHandler { ResponseBody = "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":\"unused\"}" };
        using var http = new HttpClient(stub);
        var rpc = new JsonRpcClient(FakeEndpoint, http);
        var sentBytes = (byte[]?)null;
        var sentTo = (UInt160?)null;
        var sentMethod = (string?)null;
        var sentL1MessageHash = (byte[]?)null;
        var sentBlockContextHash = (byte[]?)null;
        var fakeTxHash = UInt256.Parse("0x" + new string('f', 64));

        using var settlement = new RpcSettlementClient(
            rpc,
            UInt160.Parse("0x" + new string('1', 40)),
            (sm, method, bytes, l1h, bch, forced, ct) =>
            {
                sentTo = sm;
                sentMethod = method;
                sentBytes = bytes;
                sentL1MessageHash = l1h;
                sentBlockContextHash = bch;
                return new ValueTask<UInt256>(fakeTxHash);
            });

        var commitment = new L2BatchCommitment
        {
            ChainId = 1001,
            BatchNumber = 5,
            FirstBlock = 100,
            LastBlock = 200,
            PreStateRoot = UInt256.Zero,
            PostStateRoot = UInt256.Parse("0x" + new string('a', 64)),
            TxRoot = UInt256.Zero,
            ReceiptRoot = UInt256.Zero,
            WithdrawalRoot = UInt256.Zero,
            L2ToL1MessageRoot = UInt256.Zero,
            L2ToL2MessageRoot = UInt256.Zero,
            DACommitment = UInt256.Zero,
            PublicInputHash = UInt256.Zero,
            ProofType = ProofType.Multisig,
            Proof = new byte[] { 0xAB },
        };
        var publicInputs = new PublicInputs
        {
            ChainId = 1001,
            ForcedQueueBinding = ForcedQueueBinding.Compute(1001, 0, []),
            BatchNumber = 5,
            FirstBlock = 100,
            LastBlock = 200,
            PreStateRoot = UInt256.Zero,
            PostStateRoot = commitment.PostStateRoot,
            TxRoot = UInt256.Zero,
            ReceiptRoot = UInt256.Zero,
            WithdrawalRoot = UInt256.Zero,
            L2ToL1MessageRoot = UInt256.Zero,
            L2ToL2MessageRoot = UInt256.Zero,
            L1MessageHash = UInt256.Parse("0x" + new string('b', 64)),
            DACommitment = UInt256.Zero,
            BlockContextHash = UInt256.Parse("0x" + new string('c', 64)),
        };

        commitment = commitment with { PublicInputHash = StateRootCalculator.HashPublicInputs(publicInputs) };
        var txHash = await settlement.SubmitBatchAsync(commitment, publicInputs);
        Assert.AreEqual(fakeTxHash, txHash);
        Assert.AreEqual("submitBatchV2", sentMethod);
        Assert.AreEqual(UInt160.Parse("0x" + new string('1', 40)), sentTo);
        Assert.IsNotNull(sentBytes);
        Assert.IsTrue(sentBytes!.Length > 0);
        // The two public-input hashes the contract binds must be forwarded verbatim to the signer.
        CollectionAssert.AreEqual(publicInputs.L1MessageHash.GetSpan().ToArray(), sentL1MessageHash);
        CollectionAssert.AreEqual(publicInputs.BlockContextHash.GetSpan().ToArray(), sentBlockContextHash);

        var finalizeHash = await settlement.SubmitAndFinalizeBatchAsync(commitment, publicInputs);
        Assert.AreEqual(fakeTxHash, finalizeHash);
        Assert.AreEqual("submitAndFinalizeBatchV2", sentMethod);
    }

    [TestMethod]
    public void SubmissionPreflight_ChecksRollupHubBoundsIndependentlyOfEncoding()
    {
        var c = RpcCommitment(1001, 1);
        var limit = ushort.MaxValue - BatchSerializer.CommitmentFixedSize;
        Assert.IsNull(RpcSettlementClient.GetSubmissionError(c with { Proof = new byte[limit] }));
        Assert.IsNotNull(RpcSettlementClient.GetSubmissionError(c with { Proof = new byte[limit + 1] }));
        Assert.IsNotNull(RpcSettlementClient.GetSubmissionError(c with { Proof = default }));
        Assert.IsNotNull(RpcSettlementClient.GetSubmissionError(c with { ChainId = 0 }));
        Assert.IsNotNull(RpcSettlementClient.GetSubmissionError(c with { BatchNumber = 0 }));
        Assert.IsNotNull(RpcSettlementClient.GetSubmissionError(c with { LastBlock = 9 }));
    }

    [TestMethod]
    public async Task Submit_MismatchedHeader_StopsBeforeSignerEvenWhenDigestMatches()
    {
        using var rpc = new JsonRpcClient(FakeEndpoint.AbsoluteUri);
        using var client = new RpcSettlementClient(rpc, UInt160.Parse("0x" + new string('1', 40)),
            (_, _, _, _, _, _, _) => throw new AssertFailedException("Signer invoked"));
        var c = RpcCommitment(1001, 1);
        var empty = ForcedQueueBinding.Compute(c.ChainId, 0, []);
        var inputs = PublicInputs.FromCommitment(c, UInt256.Zero, c.PostStateRoot, 0, empty);
        var changed = UInt256.Parse("0x" + new string('d', 64));
        (string field, PublicInputs inputs)[] cases =
        [
            ("ChainId", inputs with { ChainId = 1002 }),
            ("BatchNumber", inputs with { BatchNumber = 2 }),
            ("FirstBlock", inputs with { FirstBlock = 11 }),
            ("LastBlock", inputs with { LastBlock = 13 }),
            ("PreStateRoot", inputs with { PreStateRoot = changed }),
            ("PostStateRoot", inputs with { PostStateRoot = changed }),
            ("TxRoot", inputs with { TxRoot = changed }),
            ("ReceiptRoot", inputs with { ReceiptRoot = changed }),
            ("WithdrawalRoot", inputs with { WithdrawalRoot = changed }),
            ("L2ToL1MessageRoot", inputs with { L2ToL1MessageRoot = changed }),
            ("L2ToL2MessageRoot", inputs with { L2ToL2MessageRoot = changed }),
            ("DACommitment", inputs with { DACommitment = changed }),
            ("ForcedQueueBinding", inputs with { ForcedQueueBinding = changed }),
            ("ForcedQueueBinding", inputs with { ForcedInclusionCount = 1 }),
            ("ForcedInclusionCount", inputs with { ForcedInclusionCount = 257, ForcedQueueBinding = changed }),
        ];
        foreach (var (field, candidate) in cases)
        {
            var bound = c with { PublicInputHash = StateRootCalculator.HashPublicInputs(candidate) };
            var error = await Assert.ThrowsExactlyAsync<ArgumentException>(
                async () => await client.SubmitBatchAsync(bound, candidate));
            StringAssert.Contains(error.Message, field);
            Assert.AreEqual("publicInputs", error.ParamName);
        }
    }

    [TestMethod]
    public async Task SubmitAndFinalize_RequiresExactV2InputsAndQueueRange()
    {
        using var rpc = new JsonRpcClient(FakeEndpoint.AbsoluteUri);
        uint? signedCount = null;
        using var client = new RpcSettlementClient(rpc, UInt160.Parse("0x" + new string('1', 40)),
            (_, _, _, _, _, count, _) =>
            {
                signedCount = count;
                return ValueTask.FromResult(UInt256.Zero);
            });
        var c = RpcCommitment(1001, 1);
        var tx = c.PostStateRoot;
        var inputs = PublicInputs.FromCommitment(c, UInt256.Zero, tx, 1,
            ForcedQueueBinding.Compute(c.ChainId, 7, [(7, tx)]));
        c = c with { PublicInputHash = StateRootCalculator.HashPublicInputs(inputs) };
        foreach (var other in new[]
        {
            inputs with { ForcedQueueBinding = null },
            inputs with { ForcedQueueBinding = ForcedQueueBinding.Compute(c.ChainId, 8, [(8, tx)]) },
            inputs with { ForcedInclusionCount = 2 },
            inputs with { L1MessageHash = tx },
            inputs with { BlockContextHash = UInt256.Zero },
        })
        {
            var error = await Assert.ThrowsExactlyAsync<ArgumentException>(
                async () => await client.SubmitAndFinalizeBatchAsync(c, other));
            Assert.AreEqual("publicInputs", error.ParamName);
            Assert.IsNull(signedCount);
        }
        await client.SubmitAndFinalizeBatchAsync(c, inputs);
        Assert.AreEqual(1u, signedCount);
    }

    [TestMethod]
    public async Task Submit_UnsupportedProof_StopsBeforeSigningBothMethods()
    {
        using var rpc = new JsonRpcClient(FakeEndpoint.AbsoluteUri);
        using var client = new RpcSettlementClient(rpc, UInt160.Parse("0x" + new string('1', 40)),
            (_, _, _, _, _, _, _) => throw new AssertFailedException("Signer invoked"));
        var c = RpcCommitment(1001, 1) with { ProofType = ProofType.Optimistic };
        var inputs = new PublicInputs
        {
            ChainId = c.ChainId,
            BatchNumber = c.BatchNumber,
            FirstBlock = c.FirstBlock,
            LastBlock = c.LastBlock,
            PreStateRoot = c.PreStateRoot,
            PostStateRoot = c.PostStateRoot,
            TxRoot = c.TxRoot,
            ReceiptRoot = c.ReceiptRoot,
            WithdrawalRoot = c.WithdrawalRoot,
            DACommitment = c.DACommitment,
            L2ToL1MessageRoot = c.L2ToL1MessageRoot,
            L2ToL2MessageRoot = c.L2ToL2MessageRoot,
            BlockContextHash = c.PostStateRoot,
            L1MessageHash = UInt256.Zero,
            ForcedQueueBinding = ForcedQueueBinding.Compute(c.ChainId, 0, []),
        };
        var ex = await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await client.SubmitBatchAsync(c, inputs));
        StringAssert.Contains(ex.Message, "challenge window");
        await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await client.SubmitAndFinalizeBatchAsync(c, inputs));
    }

    [TestMethod]
    public void JsonRpcClient_Constructor_RejectsNullEndpoint()
        => Assert.ThrowsExactly<ArgumentNullException>(
            () => new JsonRpcClient((Uri)null!, httpClient: null));

    [TestMethod]
    public async Task JsonRpcClient_CallAsync_RejectsNullMethod()
    {
        // Pin JsonRpcClient.cs:63.
        using var client = new JsonRpcClient(new Uri("http://localhost"), httpClient: null);
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(
            async () => await client.CallAsync(null!, new JArray()));
    }

    [TestMethod]
    public async Task JsonRpcClient_CallAsync_RejectsNullParams()
    {
        // Pin JsonRpcClient.cs:64.
        using var client = new JsonRpcClient(new Uri("http://localhost"), httpClient: null);
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(
            async () => await client.CallAsync("foo", null!));
    }

    [TestMethod]
    public async Task SubmitBatchAsync_RejectsNullCommitment()
    {
        // Pin RpcSettlementClient.cs:46. Without it BatchSerializer.Encode(null) throws
        // with a generic ArgumentNullException naming "commitment" but BatchSerializer's
        // own line — naming the bad input directly at the API boundary is clearer.
        using var rpc = new JsonRpcClient(new Uri("http://localhost"), httpClient: null);
        var client = new RpcSettlementClient(rpc, UInt160.Zero, (sm, method, b, l1h, bch, forced, ct) => new ValueTask<UInt256>(UInt256.Zero));
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(
            async () => await client.SubmitBatchAsync(null!, new PublicInputs
            {
                ChainId = 1,
                ForcedQueueBinding = ForcedQueueBinding.Compute(1, 0, []),
                BatchNumber = 1,
                FirstBlock = 100,
                LastBlock = 200,
                PreStateRoot = UInt256.Zero,
                PostStateRoot = UInt256.Zero,
                TxRoot = UInt256.Zero,
                ReceiptRoot = UInt256.Zero,
                WithdrawalRoot = UInt256.Zero,
                L2ToL1MessageRoot = UInt256.Zero,
                L2ToL2MessageRoot = UInt256.Zero,
                L1MessageHash = UInt256.Zero,
                DACommitment = UInt256.Zero,
                BlockContextHash = UInt256.Zero,
            }));
    }

    [TestMethod]
    public void RpcSettlementClient_Constructor_RejectsNullRpc()
    {
        // Pin RpcSettlementClient.cs:36.
        Assert.ThrowsExactly<ArgumentNullException>(
            () => new RpcSettlementClient(null!, UInt160.Zero, (sm, method, b, l1h, bch, forced, ct) => new ValueTask<UInt256>(UInt256.Zero)));
    }

    [TestMethod]
    public void RpcSettlementClient_Constructor_RejectsNullSignAndSend()
    {
        // Pin RpcSettlementClient.cs:37.
        using var rpc = new JsonRpcClient(new Uri("http://localhost"), httpClient: null);
        Assert.ThrowsExactly<ArgumentNullException>(
            () => new RpcSettlementClient(rpc, UInt160.Zero, null!));
    }

    [TestMethod]
    public void JsonRpcClient_RejectsRelativeUri()
    {
        // Regression for iter 207: a relative URI's .Scheme access throws
        // InvalidOperationException("operation not supported on relative URI"). The
        // iter-206 scheme check would have surfaced that confusing message; now
        // we reject the relative URI at the ctor with a clear ArgumentException.
        var ex = Assert.ThrowsExactly<ArgumentException>(
            () => new JsonRpcClient(new Uri("/x", UriKind.Relative), httpClient: null));
        StringAssert.Contains(ex.Message, "absolute URI");
    }

    [TestMethod]
    public void JsonRpcClient_RejectsNonHttpScheme()
    {
        // Regression for iter 206: a misconfigured endpoint with file://, mailto:, ftp://
        // etc. would previously slip past the ctor and surface as an obscure HttpClient
        // SendAsync error at first request. Now caught at construction.
        Assert.ThrowsExactly<ArgumentException>(
            () => new JsonRpcClient(new Uri("file:///tmp/x"), httpClient: null));
        Assert.ThrowsExactly<ArgumentException>(
            () => new JsonRpcClient(new Uri("ftp://example.com"), httpClient: null));
        Assert.ThrowsExactly<ArgumentException>(
            () => new JsonRpcClient(new Uri("mailto:foo@bar"), httpClient: null));

        // Boundary: http and https must succeed.
        using var http1 = new JsonRpcClient(new Uri("http://localhost"), httpClient: null);
        using var http2 = new JsonRpcClient(new Uri("https://example.com"), httpClient: null);
    }

    [TestMethod]
    public async Task JsonRpcClient_OutOfRangeErrorCode_ClampedToInternalError()
    {
        // Regression for iter 204: a server-supplied error code outside int range
        // (e.g. 1e100) used to wrap silently to int.MinValue or undefined behavior.
        // Now: clamps out-of-range to the -32603 "internal error" sentinel.
        var stub = new StubHandler
        {
            ResponseBody = "{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":1e100,\"message\":\"insane code\"}}",
        };
        using var http = new HttpClient(stub);
        using var client = new JsonRpcClient(FakeEndpoint, http);

        var ex = await Assert.ThrowsExactlyAsync<JsonRpcException>(async () =>
            await client.CallAsync("ping", new JArray()));
        Assert.AreEqual(-32603, ex.Code);
        StringAssert.Contains(ex.Message, "insane code");
    }

    [TestMethod]
    public async Task SubmitBatchAsync_BuggySignAndSendReturnsNull_SurfacesContractViolation()
    {
        // Regression for iter 189: a buggy SignAndSendAsync delegate returning null
        // UInt256 would propagate as a NRE further downstream (e.g. an L1-tracker that
        // dereferences the tx hash). Now surfaced at the boundary as a clear
        // InvalidOperationException naming the delegate.
        using var rpc = new JsonRpcClient(FakeEndpoint, new HttpClient(new StubHandler { ResponseBody = "{}" }));
        using var settlement = new RpcSettlementClient(
            rpc,
            UInt160.Parse("0x" + new string('1', 40)),
            (sm, method, bytes, l1h, bch, forced, ct) => new ValueTask<UInt256>((UInt256)null!));

        var commitment = new L2BatchCommitment
        {
            ChainId = 1001,
            BatchNumber = 5,
            FirstBlock = 100,
            LastBlock = 200,
            PreStateRoot = UInt256.Zero,
            PostStateRoot = UInt256.Zero,
            TxRoot = UInt256.Zero,
            ReceiptRoot = UInt256.Zero,
            WithdrawalRoot = UInt256.Zero,
            L2ToL1MessageRoot = UInt256.Zero,
            L2ToL2MessageRoot = UInt256.Zero,
            DACommitment = UInt256.Zero,
            PublicInputHash = UInt256.Zero,
            ProofType = ProofType.Multisig,
            Proof = new byte[] { 0xAB },
        };
        var publicInputs = new PublicInputs
        {
            ChainId = 1001,
            ForcedQueueBinding = ForcedQueueBinding.Compute(1001, 0, []),
            BatchNumber = 5,
            FirstBlock = 100,
            LastBlock = 200,
            PreStateRoot = UInt256.Zero,
            PostStateRoot = UInt256.Zero,
            TxRoot = UInt256.Zero,
            ReceiptRoot = UInt256.Zero,
            WithdrawalRoot = UInt256.Zero,
            L2ToL1MessageRoot = UInt256.Zero,
            L2ToL2MessageRoot = UInt256.Zero,
            L1MessageHash = UInt256.Zero,
            DACommitment = UInt256.Zero,
            BlockContextHash = UInt256.Zero,
        };
        commitment = commitment with { PublicInputHash = StateRootCalculator.HashPublicInputs(publicInputs) };
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await settlement.SubmitBatchAsync(commitment, publicInputs));
        StringAssert.Contains(ex.Message, "SignAndSendAsync");
    }

    [TestMethod]
    public async Task JsonRpcClient_RejectsMismatchedResponseId()
    {
        // Regression for iter 182: JSON-RPC 2.0 §5 mandates response id == request id.
        // A buggy server / misconfigured proxy returning a response with the wrong id
        // would previously be accepted silently. Now caught as a contract violation.
        // The first call sends id=1; we craft a response with id=999 to force a mismatch.
        var stub = new StubHandler
        {
            ResponseBody = "{\"jsonrpc\":\"2.0\",\"id\":999,\"result\":42}",
        };
        using var http = new HttpClient(stub);
        using var client = new JsonRpcClient(FakeEndpoint, http);

        var ex = await Assert.ThrowsExactlyAsync<JsonRpcException>(async () =>
            await client.CallAsync("ping", new JArray()));
        Assert.AreEqual(-32603, ex.Code);
        StringAssert.Contains(ex.Message, "999");
        StringAssert.Contains(ex.Message, "request id");
    }

    [TestMethod]
    public void JsonRpcClient_RejectsEmbeddedUserInfo()
    {
        var ex = Assert.ThrowsExactly<ArgumentException>(
            () => new JsonRpcClient("https://user:secret@localhost:10332"));
        StringAssert.Contains(ex.Message, "userinfo");
    }

    [TestMethod]
    public async Task JsonRpcClient_RejectsOversizedResponseBody()
    {
        var huge = "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":\"" + new string('a', 512) + "\"}";
        var stub = new StubHandler { ResponseBody = huge };
        using var http = new HttpClient(stub);
        using var client = new JsonRpcClient(FakeEndpoint, http, maxResponseBytes: 128);

        var ex = await Assert.ThrowsExactlyAsync<JsonRpcException>(async () =>
            await client.CallAsync("ping", new JArray()));
        Assert.AreEqual(-32603, ex.Code);
        StringAssert.Contains(ex.Message, "byte limit");
    }

    [TestMethod]
    public async Task JsonRpcClient_RejectsFractionalResponseId()
    {
        var stub = new StubHandler
        {
            ResponseBody = "{\"jsonrpc\":\"2.0\",\"id\":1.5,\"result\":42}",
        };
        using var http = new HttpClient(stub);
        using var client = new JsonRpcClient(FakeEndpoint, http);

        var ex = await Assert.ThrowsExactlyAsync<JsonRpcException>(async () =>
            await client.CallAsync("ping", new JArray()));
        Assert.AreEqual(-32603, ex.Code);
        StringAssert.Contains(ex.Message, "request id");
    }
}
