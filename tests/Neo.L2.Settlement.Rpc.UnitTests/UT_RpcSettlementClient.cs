using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Neo.Json;
using Neo.L2.Batch;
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
                    ? $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{{\"hash\":\"0x01\",\"blockhash\":\"0x02\"}}}}"
                    : $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{{\"hash\":\"0x01\"}}}}";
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
    public async Task SettlementClient_GetTransactionStatus_FaultedApplicationLogReturnsReverted()
    {
        var stub = new RoutingHandler((method, id) =>
        {
            if (method == "getrawtransaction")
                return $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{{\"hash\":\"0x01\",\"blockhash\":\"0x02\"}}}}";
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
