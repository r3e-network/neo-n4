using System.Net;
using System.Text;
using Neo.Extensions;
using Neo.Json;
using Neo.Network.P2P.Payloads;
using Neo.Wallets;

namespace Neo.L2.Settlement.Rpc.UnitTests;

[TestClass]
public class UT_RpcTransactionSender
{
    private const uint Network = 894_710_606;
    private static readonly Uri Endpoint = new("http://localhost:10332");

    [TestMethod]
    public void NeoGas_ParsesCurrentAndLegacyRpcFormats()
    {
        Assert.AreEqual(42L, NeoGas.ParseRpcValue("42"));
        Assert.AreEqual(10_000_000L, NeoGas.ParseRpcValue("0.1"));
        Assert.ThrowsExactly<FormatException>(() => NeoGas.ParseRpcValue("0.000000001"));
        Assert.ThrowsExactly<FormatException>(() => NeoGas.ParseRpcValue("-1"));
    }

    [TestMethod]
    public async Task SimulateUnsigned_CapturesExactScriptAndNeverRequestsASignerOrBroadcast()
    {
        var script = new byte[] { 0x40 };
        var handler = new ScriptedRpcHandler(Network) { OnRequest = _ => script[0] = 0x00 };
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        await RpcTransactionSender.SimulateUnsignedAsync(rpc, Network, script);
        CollectionAssert.AreEqual(new[] { "getversion", "invokescript" }, handler.Methods);
        var parameters = (JArray)handler.Requests[1]["params"]!;
        Assert.AreEqual(1, parameters.Count);
        Assert.AreEqual("QA==", parameters[0]!.AsString());
    }

    [TestMethod]
    public async Task SimulateUnsigned_InvalidInputsAndCancellationDoNotContactRpc()
    {
        var handler = new ScriptedRpcHandler(Network);
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        await Assert.ThrowsExactlyAsync<ArgumentException>(async () =>
            await RpcTransactionSender.SimulateUnsignedAsync(rpc, Network, ReadOnlyMemory<byte>.Empty));
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () =>
            await RpcTransactionSender.SimulateUnsignedAsync(rpc, Network, new byte[] { 0x40 }, new CancellationToken(true)));
        Assert.AreEqual(0, handler.Methods.Count);
    }

    [TestMethod]
    public async Task PrepareInvocation_DefersSigningAndCannotBeConsumedTwice()
    {
        var handler = new ScriptedRpcHandler(Network);
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var sender = CreateSender(rpc, signer);
        var script = new byte[] { 0x40 };
        var pending = await sender.PrepareInvocationAsync(script);
        script[0] = 0x00;
        CollectionAssert.AreEqual(new[] { "getversion", "invokescript", "getblockcount", "calculatenetworkfee" }, handler.Methods);
        var tx = await pending.SignAsync();
        Assert.AreEqual((byte)0x40, tx.Script.Span[0]);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await pending.SignAsync());
        Assert.AreEqual(4, handler.Methods.Count);
    }

    [TestMethod]
    public async Task PrepareInvocation_DoesNotCallSignerDuringFeeEstimation()
    {
        var handler = new ScriptedRpcHandler(Network);
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var sender = CreateSender(rpc, new ChangingSigner(signer, true));
        var pending = await sender.PrepareInvocationAsync(new byte[] { 0x40 });
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await pending.SignAsync());
        Assert.IsFalse(handler.Methods.Contains("sendrawtransaction"));
    }

    [TestMethod]
    public async Task SendInvocation_BuildsSignsBroadcastsAndConfirms()
    {
        var handler = new ScriptedRpcHandler(Network);
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var sender = CreateSender(rpc, signer);

        var receipt = await sender.SendInvocationAsync(new byte[] { 0x40 });

        Assert.AreEqual("HALT", receipt.VmState);
        Assert.AreEqual(12_000_000L, receipt.SystemFee);
        Assert.AreEqual(1_000_000L, receipt.NetworkFee);
        CollectionAssert.AreEqual(
            new[]
            {
                "getversion",
                "invokescript",
                "getblockcount",
                "calculatenetworkfee",
                "getversion",
                "sendrawtransaction",
                "getapplicationlog",
            },
            handler.Methods);
        Assert.AreEqual(signer.Account.ToString(),
            ((JObject)((JArray)handler.Requests[1]["params"]!)[1]![0]!)["account"]!.AsString());
    }

    [TestMethod]
    public void ApplicationLog_RequiresMatchingTransactionAndEveryExecutionToHalt()
    {
        var hash = UInt256.Parse("0x" + new string('a', 64));
        var executions = new JArray { new JObject { ["vmstate"] = "HALT" } };
        var log = new JObject { ["txid"] = hash.ToString(), ["executions"] = executions };
        Assert.AreEqual("HALT", RpcTransactionSender.ParseApplicationLog(log, hash).VmState);
        Assert.ThrowsExactly<InvalidOperationException>(() => RpcTransactionSender.ParseApplicationLog(log, UInt256.Zero));
        executions.Add(new JObject { ["vmstate"] = "FAULT", ["exception"] = "execution failed" });
        var result = RpcTransactionSender.ParseApplicationLog(log, hash);
        Assert.AreEqual("FAULT", result.VmState);
        Assert.AreEqual("execution failed", result.Exception);
    }

    [TestMethod]
    public async Task BuildSignedInvocation_CapturesScriptBeforeFirstRpc()
    {
        var source = new byte[] { 0x40 };
        var handler = new ScriptedRpcHandler(Network)
        {
            OnRequest = method => source[0] = method == "getversion" ? (byte)0x11 : (byte)0x12,
        };
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var tx = await CreateSender(rpc, signer).BuildSignedInvocationAsync(source);
        var invoked = Convert.FromBase64String(((JArray)handler.Requests[1]["params"]!)[0]!.AsString());
        CollectionAssert.AreEqual(new byte[] { 0x40 }, invoked);
        CollectionAssert.AreEqual(invoked, tx.Script.ToArray());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SendInvocation_RejectsChangedSigningResultBeforeBroadcast(bool changeLength)
    {
        var handler = new ScriptedRpcHandler(Network);
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var sender = CreateSender(rpc, new ChangingSigner(signer, changeLength));
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await sender.SendInvocationAsync(new byte[] { 0x40 }));
        StringAssert.Contains(error.Message, changeLength ? "length" : "transaction");
        Assert.IsFalse(handler.Methods.Contains("sendrawtransaction"));
    }

    [TestMethod]
    public async Task BroadcastAndWait_UsesOneSnapshotForBroadcastConfirmationAndFees()
    {
        Transaction? pending = null;
        var handler = new ScriptedRpcHandler(Network)
        {
            UseNeoHashObjectBroadcastResult = true,
            OnRequest = method =>
            {
                if (pending is null) return;
                if (method == "getversion") pending.Nonce ^= 1;
                if (method == "getapplicationlog") pending.NetworkFee++;
            },
        };
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var sender = CreateSender(rpc, signer);
        pending = await sender.BuildSignedInvocationAsync(new byte[] { 0x40 });
        var hash = pending.Hash;
        var fee = pending.NetworkFee;
        var receipt = await sender.BroadcastAndWaitAsync(pending);
        Assert.AreEqual(hash, receipt.TransactionHash);
        Assert.AreEqual(fee, receipt.NetworkFee);
        var send = handler.Requests.Single(request => request["method"]!.AsString() == "sendrawtransaction");
        var bytes = Convert.FromBase64String(((JArray)send["params"]!)[0]!.AsString());
        Assert.AreEqual(hash, bytes.AsSerializable<Transaction>().Hash);
        var query = handler.Requests.Last();
        Assert.AreEqual(hash.ToString(), ((JArray)query["params"]!)[0]!.AsString());
    }

    [TestMethod]
    public async Task BuildSignedInvocation_RejectsWrongNetworkBeforePreflight()
    {
        var handler = new ScriptedRpcHandler(Network + 1);
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var sender = CreateSender(rpc, signer);

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await sender.BuildSignedInvocationAsync(new byte[] { 0x40 }));

        StringAssert.Contains(error.Message, "network mismatch");
        CollectionAssert.AreEqual(new[] { "getversion" }, handler.Methods);
    }

    [TestMethod]
    public async Task BuildSignedInvocation_RejectsFaultedPreflight()
    {
        var handler = new ScriptedRpcHandler(Network) { PreflightState = "FAULT" };
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var sender = CreateSender(rpc, signer);

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await sender.BuildSignedInvocationAsync(new byte[] { 0x40 }));

        StringAssert.Contains(error.Message, "preflight faulted");
        CollectionAssert.AreEqual(new[] { "getversion", "invokescript" }, handler.Methods);
    }

    [TestMethod]
    public async Task BuildSignedInvocation_FailsClosedWhenNetworkFeeCannotBeCalculated()
    {
        var handler = new ScriptedRpcHandler(Network) { FailNetworkFee = true };
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var sender = CreateSender(rpc, signer);

        var error = await Assert.ThrowsExactlyAsync<JsonRpcException>(async () =>
            await sender.BuildSignedInvocationAsync(new byte[] { 0x40 }));

        Assert.AreEqual(-32603, error.Code);
        Assert.IsFalse(handler.Methods.Contains("sendrawtransaction"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task BroadcastAndWait_ConfirmationDeadlineCoversRpcAndPollDelay(bool stallRpc)
    {
        var handler = new ScriptedRpcHandler(Network)
        {
            StallLog = stallRpc,
            PendingApplicationLogs = 1,
        };
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var sender = new RpcTransactionSender(rpc, signer, new RpcTransactionSenderOptions
        {
            ExpectedNetwork = Network,
            ConfirmationPollInterval = TimeSpan.FromSeconds(30),
            ConfirmationTimeout = TimeSpan.FromMilliseconds(100),
        });
        var transaction = await sender.BuildSignedInvocationAsync(new byte[] { 0x40 });
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var error = await Assert.ThrowsExactlyAsync<TimeoutException>(
            async () => await sender.BroadcastAndWaitAsync(transaction, guard.Token));
        StringAssert.Contains(error.Message, transaction.Hash.ToString());
        Assert.AreEqual(1, handler.Methods.Count(method => method == "getapplicationlog"));
        Assert.AreEqual(1, handler.Methods.Count(method => method == "sendrawtransaction"));
    }

    [TestMethod]
    public async Task BroadcastAndWait_CallerCancellationDuringConfirmation_IsNotTimeout()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new ScriptedRpcHandler(Network)
        {
            StallLog = true,
            OnRequest = method =>
            {
                if (method == "getapplicationlog") cancellation.Cancel();
            },
        };
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var sender = CreateSender(rpc, signer);
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await sender.SendInvocationAsync(new byte[] { 0x40 }, cancellation.Token));
        Assert.IsTrue(cancellation.IsCancellationRequested);
    }

    [TestMethod]
    public async Task BroadcastAndWait_RequiresOneWitnessAndTheConfiguredScope()
    {
        var handler = new ScriptedRpcHandler(Network);
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var sender = CreateSender(rpc, signer);
        var tx = await sender.BuildSignedInvocationAsync(new byte[] { 0x40 });
        var original = tx.Witnesses;
        tx.Witnesses = [original[0], original[0]];
        await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await sender.BroadcastAndWaitAsync(tx));
        tx.Witnesses = original;
        tx.Signers[0].Scopes = WitnessScope.Global;
        await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await sender.BroadcastAndWaitAsync(tx));
        Assert.IsFalse(handler.Methods.Contains("sendrawtransaction"));
    }

    [TestMethod]
    public async Task BroadcastAndWait_RetriesPendingApplicationLog()
    {
        var handler = new ScriptedRpcHandler(Network) { PendingApplicationLogs = 1 };
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var sender = CreateSender(rpc, signer);

        var receipt = await sender.SendInvocationAsync(new byte[] { 0x40 });

        Assert.AreEqual("HALT", receipt.VmState);
        Assert.AreEqual(2, handler.Methods.Count(method => method == "getapplicationlog"));
    }

    [TestMethod]
    public async Task BroadcastAndWait_AlreadyKnownTransactionContinuesToConfirmation()
    {
        var handler = new ScriptedRpcHandler(Network)
        {
            BroadcastErrorMessage = "Transaction already exists in the memory pool",
        };
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var sender = CreateSender(rpc, signer);

        var receipt = await sender.SendInvocationAsync(new byte[] { 0x40 });

        Assert.AreEqual("HALT", receipt.VmState);
        Assert.IsTrue(handler.Methods.Contains("getapplicationlog"));
    }

    [TestMethod]
    public async Task BroadcastAndWait_RejectsFaultedConfirmedTransaction()
    {
        var handler = new ScriptedRpcHandler(Network) { ExecutionState = "FAULT" };
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var sender = CreateSender(rpc, signer);

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await sender.SendInvocationAsync(new byte[] { 0x40 }));

        StringAssert.Contains(error.Message, "faulted");
        StringAssert.Contains(error.Message, "test fault");
    }

    [TestMethod]
    public async Task BroadcastAndWait_RejectsUnexpectedBroadcastResponse()
    {
        var handler = new ScriptedRpcHandler(Network) { BroadcastResult = "unexpected" };
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var sender = CreateSender(rpc, signer);

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await sender.SendInvocationAsync(new byte[] { 0x40 }));

        StringAssert.Contains(error.Message, "unexpected result");
        Assert.IsFalse(handler.Methods.Contains("getapplicationlog"));
    }

    [TestMethod]
    public async Task BroadcastAndWait_AcceptsNeoRpcServerHashObject()
    {
        // Production Neo RpcServer returns {"hash":"<UInt256>"}, not a bare boolean.
        var handler = new ScriptedRpcHandler(Network) { UseNeoHashObjectBroadcastResult = true };
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();
        var sender = CreateSender(rpc, signer);

        var receipt = await sender.SendInvocationAsync(new byte[] { 0x40 });

        Assert.AreEqual("HALT", receipt.VmState);
        Assert.IsTrue(handler.Methods.Contains("sendrawtransaction"));
        Assert.IsTrue(handler.Methods.Contains("getapplicationlog"));
    }

    [TestMethod]
    public void Constructor_RejectsUnsafeOptions()
    {
        using var http = new HttpClient(new ScriptedRpcHandler(Network));
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RpcTransactionSender(
            rpc, signer, new RpcTransactionSenderOptions { ExpectedNetwork = Network, ConfirmationTimeout = TimeSpan.MaxValue }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RpcTransactionSender(
            rpc, signer, new RpcTransactionSenderOptions { ExpectedNetwork = Network, ConfirmationPollInterval = TimeSpan.MaxValue }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RpcTransactionSender(
            rpc,
            signer,
            new RpcTransactionSenderOptions
            {
                ExpectedNetwork = Network,
                ValidUntilBlockDelta = 0,
            }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RpcTransactionSender(
            rpc,
            signer,
            new RpcTransactionSenderOptions
            {
                ExpectedNetwork = Network,
                SystemFeeMarginBasisPoints = 100_001,
            }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RpcTransactionSender(
            rpc,
            signer,
            new RpcTransactionSenderOptions
            {
                ExpectedNetwork = Network,
                MinimumSystemFeeMargin = -1,
            }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RpcTransactionSender(
            rpc,
            signer,
            new RpcTransactionSenderOptions
            {
                ExpectedNetwork = Network,
                ConfirmationTimeout = TimeSpan.Zero,
            }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RpcTransactionSender(
            rpc,
            signer,
            new RpcTransactionSenderOptions
            {
                ExpectedNetwork = Network,
                ConfirmationPollInterval = TimeSpan.Zero,
            }));
    }

    private static LocalKeyTransactionSigner CreateSigner()
    {
        var privateKey = Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();
        return new LocalKeyTransactionSigner(new KeyPair(privateKey));
    }

    private static RpcTransactionSender CreateSender(JsonRpcClient rpc, INeoTransactionSigner signer)
    {
        return new RpcTransactionSender(
            rpc,
            signer,
            new RpcTransactionSenderOptions
            {
                ExpectedNetwork = Network,
                ConfirmationTimeout = TimeSpan.FromSeconds(1),
                ConfirmationPollInterval = TimeSpan.FromMilliseconds(1),
            });
    }

    private sealed class ChangingSigner(INeoTransactionSigner inner, bool changeLength) : INeoTransactionSigner
    {
        public UInt160 Account => inner.Account;
        public WitnessScope Scope => inner.Scope;
        public Witness CreatePlaceholderWitness() => inner.CreatePlaceholderWitness();

        public async ValueTask<Witness> SignAsync(Transaction transaction, uint network,
            CancellationToken cancellationToken = default)
        {
            if (!changeLength) transaction.NetworkFee++;
            var witness = await inner.SignAsync(transaction, network, cancellationToken);
            if (changeLength) witness.InvocationScript = witness.InvocationScript[1..];
            return witness;
        }
    }

    private sealed class ScriptedRpcHandler(uint network) : HttpMessageHandler
    {
        public Action<string>? OnRequest { get; init; }
        public List<string> Methods { get; } = [];
        public List<JObject> Requests { get; } = [];
        public string PreflightState { get; init; } = "HALT";
        public string ExecutionState { get; init; } = "HALT";
        public bool FailNetworkFee { get; init; }
        public bool StallLog { get; init; }
        public int PendingApplicationLogs { get; set; }
        public JToken BroadcastResult { get; init; } = true;
        public bool UseNeoHashObjectBroadcastResult { get; init; }
        public string? BroadcastErrorMessage { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var envelope = (JObject)JToken.Parse(body)!;
            var method = envelope["method"]!.AsString();
            Methods.Add(method);
            Requests.Add(envelope);
            OnRequest?.Invoke(method);
            if (StallLog && method == "getapplicationlog")
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

            var response = new JObject();
            response["jsonrpc"] = "2.0";
            response["id"] = envelope["id"];
            if (method == "calculatenetworkfee" && FailNetworkFee)
            {
                var error = new JObject();
                error["code"] = -32603;
                error["message"] = "fee service unavailable";
                response["error"] = error;
            }
            else if (method == "sendrawtransaction" && BroadcastErrorMessage is not null)
            {
                var error = new JObject();
                error["code"] = -501;
                error["message"] = BroadcastErrorMessage;
                response["error"] = error;
            }
            else if (method == "getapplicationlog" && PendingApplicationLogs-- > 0)
            {
                var error = new JObject();
                error["code"] = -100;
                error["message"] = "Unknown transaction";
                response["error"] = error;
            }
            else
            {
                response["result"] = Result(method, envelope);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(response.ToString(), Encoding.UTF8, "application/json"),
            };
        }

        private JToken Result(string method, JObject envelope)
        {
            return method switch
            {
                "getversion" => Version(),
                "invokescript" => InvokeResult(),
                "getblockcount" => 100,
                "calculatenetworkfee" => NetworkFee(),
                "sendrawtransaction" => SendRawTransactionResult(envelope),
                "getapplicationlog" => ApplicationLog(),
                _ => throw new InvalidOperationException($"Unexpected RPC method {method}"),
            };
        }

        private JToken SendRawTransactionResult(JObject envelope)
        {
            if (!UseNeoHashObjectBroadcastResult)
                return BroadcastResult;
            var base64 = ((JArray)envelope["params"]!)[0]!.AsString();
            var tx = Convert.FromBase64String(base64).AsSerializable<Transaction>();
            var obj = new JObject();
            obj["hash"] = tx.Hash.ToString();
            return obj;
        }

        private JObject Version()
        {
            var protocol = new JObject();
            protocol["network"] = network;
            var result = new JObject();
            result["protocol"] = protocol;
            return result;
        }

        private JObject InvokeResult()
        {
            var result = new JObject();
            result["state"] = PreflightState;
            result["script"] = ((JArray)Requests[^1]["params"]!)[0];
            result["gasconsumed"] = "0.10000000";
            result["exception"] = PreflightState == "HALT" ? null : "test preflight fault";
            return result;
        }

        private static JObject NetworkFee()
        {
            var result = new JObject();
            result["networkfee"] = "0.01000000";
            return result;
        }

        private JObject ApplicationLog()
        {
            var execution = new JObject();
            execution["vmstate"] = ExecutionState;
            execution["exception"] = ExecutionState == "HALT" ? null : "test fault";
            var result = new JObject();
            result["executions"] = new JArray { execution };
            return result;
        }
    }
}
