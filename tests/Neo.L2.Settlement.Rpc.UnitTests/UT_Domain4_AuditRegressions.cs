using System.Net;
using System.Text;
using Neo.Json;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.Wallets;

namespace Neo.L2.Settlement.Rpc.UnitTests;

[TestClass]
public class UT_Domain4_AuditRegressions
{
    private const uint Network = 894_710_606;
    private static readonly Uri Endpoint = new("http://localhost:10332");

    private static LocalKeyTransactionSigner CreateSigner()
    {
        var key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        return new LocalKeyTransactionSigner(new KeyPair(key));
    }

    [TestMethod]
    public void RpcTransactionSenderOptions_RejectsNonPositiveFeeCaps()
    {
        using var http = new HttpClient(new StaticRpcHandler(Network));
        using var rpc = new JsonRpcClient(Endpoint, http);
        using var signer = CreateSigner();

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RpcTransactionSender(
            rpc, signer, new RpcTransactionSenderOptions { ExpectedNetwork = Network, MaxSystemFee = 0 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RpcTransactionSender(
            rpc, signer, new RpcTransactionSenderOptions { ExpectedNetwork = Network, MaxNetworkFee = 0 }));
    }

    [TestMethod]
    public async Task RpcTransactionSender_RejectsInflatedSystemOrNetworkFeeBeforeSigning()
    {
        using var signer = CreateSigner();
        var countingSigner = new CountingSigner(signer);

        // Inflated system fee
        using (var http = new HttpClient(new StaticRpcHandler(Network) { GasConsumed = "2.00000000" }))
        using (var rpc = new JsonRpcClient(Endpoint, http))
        {
            var sender = new RpcTransactionSender(rpc, countingSigner, new RpcTransactionSenderOptions
            {
                ExpectedNetwork = Network,
                MaxSystemFee = 100_000_000L, // 1 GAS
                ConfirmationTimeout = TimeSpan.FromSeconds(1),
                ConfirmationPollInterval = TimeSpan.FromMilliseconds(1),
            });
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                async () => await sender.BuildSignedInvocationAsync(new byte[] { 0x40 }));
            Assert.AreEqual(0, countingSigner.SignCalls);
        }

        // Inflated network fee
        using (var http = new HttpClient(new StaticRpcHandler(Network) { NetworkFee = "2.00000000" }))
        using (var rpc = new JsonRpcClient(Endpoint, http))
        {
            var sender = new RpcTransactionSender(rpc, countingSigner, new RpcTransactionSenderOptions
            {
                ExpectedNetwork = Network,
                MaxNetworkFee = 100_000_000L, // 1 GAS
                ConfirmationTimeout = TimeSpan.FromSeconds(1),
                ConfirmationPollInterval = TimeSpan.FromMilliseconds(1),
            });
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                async () => await sender.BuildSignedInvocationAsync(new byte[] { 0x40 }));
            Assert.AreEqual(0, countingSigner.SignCalls);
        }
    }

    [TestMethod]
    public async Task RpcSettlementClient_AppLogLagReturnsPending_AndOwnsRpcFalsePreservesClient()
    {
        var handler = new AppLogLagHandler();
        using var http = new HttpClient(handler);
        using var rpc = new JsonRpcClient(Endpoint, http);
        var settlement = new RpcSettlementClient(
            rpc,
            UInt160.Parse("0x" + new string('1', 40)),
            (_, _, _, _, _, _, _) => new ValueTask<UInt256>(UInt256.Zero),
            ownsRpc: false);

        var status = await settlement.GetTransactionStatusAsync(UInt256.Parse("0x" + new string('a', 64)));
        Assert.AreEqual(SettlementTransactionStatus.Pending, status);

        settlement.Dispose();
        // Shared RPC client must still be usable after settlement.Dispose() when ownsRpc: false
        var ping = await rpc.CallAsync("ping", new JArray());
        Assert.IsTrue(ping!.AsBoolean());
    }

    [TestMethod]
    public async Task LocalKeyTransactionSigner_ConcurrentSignAndDisposeDoesNotCorruptOrCrash()
    {
        var signer = CreateSigner();
        var tx = new Transaction
        {
            Version = 0,
            Nonce = 1,
            SystemFee = 1,
            NetworkFee = 1,
            ValidUntilBlock = 100,
            Signers = [new Signer { Account = signer.Account, Scopes = WitnessScope.CalledByEntry }],
            Attributes = [],
            Script = new byte[] { 0x40 },
            Witnesses = [],
        };

        var signTask = Task.Run(async () =>
        {
            for (var i = 0; i < 50; i++)
            {
                try
                {
                    await signer.SignAsync(tx, Network);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
            }
        });
        var disposeTask = Task.Run(() => signer.Dispose());
        await Task.WhenAll(signTask, disposeTask);
    }

    private sealed class CountingSigner(INeoTransactionSigner inner) : INeoTransactionSigner
    {
        public int SignCalls { get; private set; }
        public UInt160 Account => inner.Account;
        public WitnessScope Scope => inner.Scope;
        public Witness CreatePlaceholderWitness() => inner.CreatePlaceholderWitness();
        public ValueTask<Witness> SignAsync(Transaction tx, uint network, CancellationToken cancellationToken = default)
        {
            SignCalls++;
            return inner.SignAsync(tx, network, cancellationToken);
        }
    }

    private sealed class StaticRpcHandler(uint network) : HttpMessageHandler
    {
        public string GasConsumed { get; init; } = "0.10000000";
        public string NetworkFee { get; init; } = "0.01000000";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            var env = (JObject)JToken.Parse(body)!;
            var method = env["method"]!.AsString();
            var res = new JObject { ["jsonrpc"] = "2.0", ["id"] = env["id"] };
            res["result"] = method switch
            {
                "getversion" => new JObject { ["protocol"] = new JObject { ["network"] = network } },
                "invokescript" => new JObject { ["state"] = "HALT", ["gasconsumed"] = GasConsumed },
                "getblockcount" => 100,
                "calculatenetworkfee" => new JObject { ["networkfee"] = NetworkFee },
                _ => throw new InvalidOperationException($"Unexpected method {method}"),
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(res.ToString(), Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class AppLogLagHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            var env = (JObject)JToken.Parse(body)!;
            var method = env["method"]!.AsString();
            var res = new JObject { ["jsonrpc"] = "2.0", ["id"] = env["id"] };
            if (method == "getrawtransaction")
            {
                res["result"] = new JObject
                {
                    ["hash"] = "0x" + new string('a', 64),
                    ["blockhash"] = "0x" + new string('b', 64),
                };
            }
            else if (method == "getapplicationlog")
            {
                res["error"] = new JObject { ["code"] = -100, ["message"] = "Unknown transaction" };
            }
            else if (method == "ping")
            {
                res["result"] = true;
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(res.ToString(), Encoding.UTF8, "application/json"),
            };
        }
    }
}
