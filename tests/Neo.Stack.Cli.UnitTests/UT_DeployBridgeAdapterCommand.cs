using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Neo.L2;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.Stack.Cli.Commands;

namespace Neo.Stack.Cli.UnitTests;

/// <summary>
/// Tests offline plans, staged signing, dual-chain submission and mapping readback.
/// </summary>
[TestClass]
[DoNotParallelize]
public class UT_DeployBridgeAdapterCommand
{
    private string _tempDir = null!;

    [TestInitialize]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "neo-n4-deploybridge-test-" + Guid.NewGuid().ToString("N"));
    }

    [TestCleanup]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    [TestMethod]
    public async Task DeployBridge_NoChainDir_ChainIdOnly_ExitsZero()
    {
        // Without --output / --path, the command keeps its original chain-id-only
        // behavior — emits a generic plan that's not tied to a specific chain dir.
        var rc = await DeployBridgeAdapterCommand.RunAsync(new[]
        {
            "--chain-id", "1099",
        });
        Assert.AreEqual(0, rc);
    }

    [TestMethod]
    public async Task DeployBridge_WithOutput_ConfigExists_ExitsZero()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), """{"chainId":1099}""");

        var rc = await DeployBridgeAdapterCommand.RunAsync(new[]
        {
            "--chain-id", "1099",
            "--output", _tempDir,
        });
        Assert.AreEqual(0, rc, "config-present preflight passes");
    }

    [TestMethod]
    public async Task DeployBridge_WithOutput_ConfigMissing_ExitsTwo()
    {
        // Operator passed --output ./my-l2 but forgot to run create-chain first.
        // Pin exit 2 so a CI script catches the misconfig instead of a plan
        // that doesn't apply to anything real.
        Directory.CreateDirectory(_tempDir);
        var rc = await DeployBridgeAdapterCommand.RunAsync(new[]
        {
            "--chain-id", "1099",
            "--output", _tempDir,
        });
        Assert.AreEqual(2, rc, "missing chain.config.json must exit 2");
    }

    [TestMethod]
    public async Task DeployBridge_AcceptsPathFlag_BackwardsCompat()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), """{"chainId":1099}""");

        var rc = await DeployBridgeAdapterCommand.RunAsync(new[]
        {
            "--chain-id", "1099",
            "--path", _tempDir,
        });
        Assert.AreEqual(0, rc);
    }

    [TestMethod]
    public async Task DeployBridge_OutputTakesPrecedenceOverPath()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), """{"chainId":1099}""");

        var bogusPath = Path.Combine(_tempDir, "bogus");
        var rc = await DeployBridgeAdapterCommand.RunAsync(new[]
        {
            "--chain-id", "1099",
            "--output", _tempDir,
            "--path", bogusPath,
        });
        Assert.AreEqual(0, rc, "--output wins; bogus --path doesn't poison the run");
    }

    [TestMethod]
    public async Task DeployBridge_NonNumericChainId_ExitsOne()
    {
        var rc = await DeployBridgeAdapterCommand.RunAsync(new[]
        {
            "--chain-id", "not-a-number",
        });
        Assert.AreEqual(1, rc);
    }

    [TestMethod]
    public async Task DeployBridge_ChainIdZero_Throws()
    {
        await Assert.ThrowsExactlyAsync<System.IO.InvalidDataException>(async () =>
            await DeployBridgeAdapterCommand.RunAsync(new[]
            {
                "--chain-id", "0",
            }));
    }

    [TestMethod]
    public async Task DeployBridge_BroadcastRequiresCanonicalMappingFields()
    {
        var rc = await DeployBridgeAdapterCommand.RunAsync(new[]
        {
            "--chain-id", "1099",
            "--broadcast",
        });

        Assert.AreEqual(3, rc);
    }

    [TestMethod]
    public async Task DeployBridge_BroadcastRejectsUnknownSide()
    {
        var rc = await DeployBridgeAdapterCommand.RunAsync(MappingArgs(
            "--side", "unknown"));

        Assert.AreEqual(4, rc);
    }

    [TestMethod]
    public async Task DeployBridge_L1BroadcastRequiresTokenRegistry()
    {
        var rc = await DeployBridgeAdapterCommand.RunAsync(MappingArgs(
            "--side", "l1"));

        Assert.AreEqual(5, rc);
    }

    [TestMethod]
    public async Task DeployBridge_L2ConfigureRequiresBothAccounts()
    {
        var rc = await DeployBridgeAdapterCommand.RunAsync(MappingArgs(
            "--side", "l2",
            "--l2-owner", "0x" + new string('3', 40)));

        Assert.AreEqual(6, rc);
    }

    [TestMethod]
    public async Task DeployBridge_BroadcastWithInvalidRpcUrl_FailsClosed()
    {
        // Preflight validation must reject malformed RPC endpoints before any L1/L2 submission
        var rc = await DeployBridgeAdapterCommand.RunAsync(MappingArgs(
            "--side", "both",
            "--l1-rpc", "file:///invalid-local-file",
            "--l1-expected-network", "894710606",
            "--bridge", "0x" + new string('f', 40),
            "--l2-owner", "0x" + new string('a', 40),
            "--l2-system-account", "0x" + new string('b', 40)));

        Assert.AreEqual(10, rc);
    }

    [TestMethod]
    public async Task DeployBridge_EmptyHexRejected()
    {
        // Empty hex values are rejected with clear error messages
        var rc = await DeployBridgeAdapterCommand.RunAsync(new[]
        {
            "--chain-id", "1099",
            "--broadcast",
            "--l1-asset", "0x",
            "--l2-asset", PlatformAssets.L2UsdtAsset.ToString(),
            "--asset-type", "PlatformUsdt",
            "--l1-decimals", "6",
            "--l2-decimals", "6",
        });

        Assert.AreEqual(3, rc, "Empty hex asset addresses must be rejected");
    }

    [TestMethod]
    [DataRow("--side", "unknown", 4)]
    [DataRow("--l1-asset", "0x1111111111111111111111111111111111111111", 3)]
    [DataRow("--l2-owner", "0x1111111111111111111111111111111111111111", 6)]
    [DataRow("--bridge", "0x00", 5)]
    [DataRow("--l2-expected-network", "-1", 11)]
    [DataRow("--l1-rpc", "file:///invalid", 10)]
    [DataRow("--l2-witness-scope", "128", 12)]
    [DataRow("--l1-signer-command", "missing-command-file", 12)]
    [DataRow("--l1-signer-account", "0x1111111111111111111111111111111111111111", 12)]
    [DataRow("--rpc", "https://localhost", 1)]
    [DataRow("--side", "--broadcast", 1)]
    [DataRow("--chain-id", " ", 1)]
    public async Task DeployBridge_PreviewRejectsInvalidOptions(string option, string value, int expected)
    {
        Assert.AreEqual(expected, await DeployBridgeAdapterCommand.RunAsync(["--dry-run", option, value]));
    }

    [TestMethod]
    [DataRow("--asset-type", "5")]
    [DataRow("--asset-type", "Neo,Rwa")]
    [DataRow("--asset-type", "Nep17")]
    [DataRow("--l1-decimals", "8")]
    [DataRow("--l2-decimals", "18")]
    [DataRow("--l2-asset", "0x2222222222222222222222222222222222222222")]
    public async Task DeployBridge_RejectsIncorrectPlatformMappingInBothModes(string option, string value)
    {
        var args = MappingArgs();
        args[Array.IndexOf(args, option) + 1] = value;
        Assert.AreEqual(3, await DeployBridgeAdapterCommand.RunAsync(args));
        Assert.AreEqual(3, await DeployBridgeAdapterCommand.RunAsync([.. args.Where(a => a != "--broadcast")]));
    }

    [TestMethod]
    public async Task DeployBridge_PreviewUsesCanonicalBytesWithoutSignerOrRpc()
    {
        using var handler = new BridgeRpc();
        using var http = new HttpClient(handler);
        var args = MappingArgs("--side=l2", "--l2-wif-env", "NEO_N4_TEST_MISSING_WIF");
        var original = Console.Out;
        using var text = new StringWriter();
        try
        {
            Console.SetOut(text);
            Assert.AreEqual(0, await DeployBridgeAdapterCommand.RunAsync(
                ["--dry-run", .. args.Where(a => a != "--broadcast")], http, runner: handler));
        }
        finally { Console.SetOut(original); }
        Assert.Contains(Convert.ToHexStringLower(BridgeRpc.Bytes), text.ToString());
        Assert.Contains("side=l2", text.ToString());
        Assert.DoesNotContain("L1 SharedBridge:", text.ToString());
        Assert.IsEmpty(handler.Events);
    }

    [TestMethod]
    [DataRow("both")]
    [DataRow("l1")]
    [DataRow("l2")]
    public async Task DeployBridge_SignsAfterAllPreflightsAndVerifiesEachSelectedSide(string side)
    {
        using var handler = new BridgeRpc();
        using var http = new HttpClient(handler);
        var args = BroadcastArgs(side);
        Assert.AreEqual(0, await DeployBridgeAdapterCommand.RunAsync(args, http, runner: handler));
        var chains = side == "both" ? new[] { "l1", "l2" } : [side];
        var expected = new List<string>();
        foreach (var chain in chains)
            expected.AddRange([$"{chain}:getversion", $"{chain}:invokescript", $"{chain}:getblockcount", $"{chain}:calculatenetworkfee"]);
        foreach (var chain in chains) expected.Add($"{chain}:sign");
        foreach (var chain in chains)
        {
            expected.AddRange([$"{chain}:getversion", $"{chain}:sendrawtransaction", $"{chain}:getapplicationlog"]);
            if (chain == "l1") expected.AddRange(["l1:getMapping", "l1:getL1Asset"]);
            else expected.AddRange(["l2:getL2Asset", "l2:getL1Asset", "l2:getL1Decimals", "l2:getL2Decimals"]);
        }
        CollectionAssert.AreEqual(expected, handler.Events);
        if (side != "l1") Assert.Contains("configure", handler.L2Script);
    }

    [TestMethod]
    [DataRow("l2:getversion")]
    [DataRow("l2:invokescript")]
    [DataRow("l2:calculatenetworkfee")]
    [DataRow("l2:sign")]
    public async Task DeployBridge_SecondSideFailureStopsBeforeEitherSend(string failure)
    {
        using var handler = new BridgeRpc(failure);
        using var http = new HttpClient(handler);
        Assert.AreEqual(13, await DeployBridgeAdapterCommand.RunAsync(BroadcastArgs("both"), http, runner: handler));
        Assert.AreEqual(failure, handler.Events.Last());
        Assert.IsFalse(handler.Events.Any(e => e.EndsWith(":sendrawtransaction")));
        if (failure != "l2:sign") Assert.IsFalse(handler.Events.Any(e => e.EndsWith(":sign")));
    }

    [TestMethod]
    [DataRow("l1:getMapping", 14)]
    [DataRow("l1:getL1Asset", 14)]
    [DataRow("l1:getapplicationlog", 13)]
    [DataRow("l2:getapplicationlog", 13)]
    [DataRow("l2:getL2Asset", 14)]
    [DataRow("l2:getL1Asset", 14)]
    [DataRow("l2:getL1Decimals", 14)]
    [DataRow("l2:getL2Decimals", 14)]
    public async Task DeployBridge_StopsOnFaultOrReadbackMismatch(string failure, int rc)
    {
        using var handler = new BridgeRpc(failure);
        using var http = new HttpClient(handler);
        var original = Console.Error;
        using var errors = new StringWriter();
        try
        {
            Console.SetError(errors);
            Assert.AreEqual(rc, await DeployBridgeAdapterCommand.RunAsync(BroadcastArgs("both"), http, runner: handler));
        }
        finally { Console.SetError(original); }
        Assert.AreEqual(failure, handler.Events.Last());
        var second = failure.StartsWith("l2:");
        Assert.AreEqual(second ? 2 : 1, handler.Events.Count(e => e.EndsWith(":sendrawtransaction")));
        Assert.Contains(second ? "--side l2" : "L2 transaction was not sent", errors.ToString());
    }

    [TestMethod]
    public async Task DeployBridge_RejectsBadSecondEndpointOrCancellationBeforeAnyRpc()
    {
        using var handler = new BridgeRpc();
        using var http = new HttpClient(handler);
        var args = BroadcastArgs("both");
        args[Array.IndexOf(args, "--l2-rpc") + 1] = "invalid";
        Assert.AreEqual(10, await DeployBridgeAdapterCommand.RunAsync(args, http, runner: handler));
        Assert.AreEqual(130, await DeployBridgeAdapterCommand.RunAsync(BroadcastArgs("both"), http,
            new CancellationToken(true), handler));
        Assert.IsEmpty(handler.Events);
    }

    [TestMethod]
    public async Task DeployBridge_RejectsConflictingFlagsAndAliases()
    {
        Assert.AreEqual(1, await DeployBridgeAdapterCommand.RunAsync(MappingArgs("--dry-run")));
        Assert.AreEqual(1, await DeployBridgeAdapterCommand.RunAsync(MappingArgs("--l1-decimals", "6")));
        Assert.AreEqual(5, await DeployBridgeAdapterCommand.RunAsync(MappingArgs(
            "--bridge", BridgeRpc.Bridge, "--token-registry", BridgeRpc.Bridge)));
    }

    [TestMethod]
    public async Task DeployBridge_PreviewAcceptsGenericAssetWithAsymmetricDecimals()
    {
        Assert.AreEqual(0, await DeployBridgeAdapterCommand.RunAsync([
            "--l1-asset", "0x" + new string('1', 40), "--l2-asset", "0x" + new string('2', 40),
            "--asset-type", "nep17", "--l1-decimals", "0", "--l2-decimals", "18", "--dry-run"
        ]));
    }

    private static string[] BroadcastArgs(string side)
    {
        var args = MappingArgs("--side", side).ToList();
        foreach (var chain in new[] { "l1", "l2" })
        {
            if (side != "both" && side != chain) continue;
            args.AddRange([
                $"--{chain}-rpc", $"https://{chain}.example",
                $"--{chain}-expected-network", chain == "l1" ? "101" : "202",
                $"--{chain}-signer-command", Environment.ProcessPath!,
                $"--{chain}-signer-account", new byte[] { 0x11 }.ToScriptHash().ToString(),
                $"--{chain}-signer-verification-script", "11",
                $"--{chain}-signer-placeholder-invocation-script", "10"
            ]);
            if (chain == "l1") args.AddRange(["--bridge", BridgeRpc.Bridge]);
            else args.AddRange(["--l2-owner", "0x" + new string('3', 40), "--l2-system-account", "0x" + new string('4', 40)]);
        }
        return args.ToArray();
    }

    private sealed class BridgeRpc(string failure = "") : HttpMessageHandler, IExternalSignerCommandRunner
    {
        internal static readonly string Bridge = "0x" + new string('f', 40);
        private static readonly AssetMapping Mapping = PlatformAssets.CreateUsdtMapping(UInt160.Parse("0x" + new string('1', 40)), 1099);
        internal static readonly byte[] Bytes = AssetMappingSerializer.Encode(Mapping);
        public List<string> Events { get; } = [];
        public string L2Script { get; private set; } = "";

        public Task<ReadOnlyMemory<byte>> SignAsync(ExternalSignerCommand command, ExternalSignerCommandRequest request,
            CancellationToken cancellationToken)
        {
            Events.Add(request.Network == 101 ? "l1:sign" : "l2:sign");
            if (Events.Last() == failure) throw new InvalidOperationException("Signing declined.");
            return Task.FromResult<ReadOnlyMemory<byte>>(new byte[] { 0x10 });
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var chain = request.RequestUri!.Host.Split('.')[0];
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var body = doc.RootElement;
            var method = body.GetProperty("method").GetString();
            var args = body.GetProperty("params");
            var op = method == "invokefunction" ? args[1].GetString() : method;
            Events.Add($"{chain}:{op}");
            var fail = failure == Events.Last();
            var state = fail ? "FAULT" : "HALT";
            if (method == "invokescript")
            {
                var script = args[0].GetBytesFromBase64();
                if (chain == "l1") Assert.IsTrue(script.AsSpan().IndexOf(Bytes) >= 0);
                else L2Script = Encoding.UTF8.GetString(script);
            }
            object result = method switch
            {
                "getversion" => new { protocol = new { network = fail ? 999 : chain == "l1" ? 101 : 202 } },
                "invokescript" => new { state, gasconsumed = "1000000" },
                "getblockcount" => 100,
                "calculatenetworkfee" => new { networkfee = fail ? "9999999999" : "1000" },
                "sendrawtransaction" => true,
                "getapplicationlog" => new { executions = new[] { new { vmstate = state } } },
                "invokefunction" => Read(chain, op!, args, fail),
                _ => throw new InvalidOperationException(method)
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { jsonrpc = "2.0", id = body.GetProperty("id"), result }),
                    Encoding.UTF8, "application/json")
            };
        }

        private static object Read(string chain, string op, JsonElement args, bool fail)
        {
            Assert.AreEqual(chain == "l1" ? Bridge : NativeContract.L2Bridge.Hash.ToString(), args[0].GetString());
            var source = op == "getL1Asset" ? Mapping.L2Asset : Mapping.L1Asset;
            Assert.AreEqual(source.ToString(), args[2][0].GetProperty("value").GetString());
            if (chain == "l1") Assert.AreEqual("1099", args[2][1].GetProperty("value").GetString());
            var integer = op.EndsWith("Decimals");
            var value = op switch
            {
                "getMapping" => Convert.ToBase64String(fail ? new byte[50] : Bytes),
                "getL1Asset" => Convert.ToBase64String((fail ? UInt160.Zero : Mapping.L1Asset).GetSpan()),
                "getL2Asset" => Convert.ToBase64String((fail ? UInt160.Zero : Mapping.L2Asset).GetSpan()),
                _ => fail ? "8" : "6"
            };
            return new { state = "HALT", stack = new[] { new { type = integer ? "Integer" : "ByteString", value } } };
        }
    }

    private static string[] MappingArgs(params string[] additional)
    {
        return new[]
        {
            "--chain-id", "1099",
            "--broadcast",
            "--l1-asset", "0x" + new string('1', 40),
            "--l2-asset", PlatformAssets.L2UsdtAsset.ToString(),
            "--asset-type", "PlatformUsdt",
            "--l1-decimals", "6",
            "--l2-decimals", "6",
        }.Concat(additional).ToArray();
    }
}
