using System;
using System.IO;
using System.Threading.Tasks;
using Neo;
using Neo.Json;
using Neo.L2;
using Neo.SmartContract;
using Neo.Stack.Cli.Commands;

namespace Neo.Stack.Cli.UnitTests;

/// <summary>
/// Tests for <see cref="RegisterChainCommand"/> — the wallet-gated L1 registration
/// plan-printer. Pins the argument-validation paths + the --output / --path flag
/// precedence (mirroring InitL2 + StartCommandPreflight). Exit-code contract:
/// 0 = plan printed; 1 = caller error (bad chain-id); 2 = config missing; 3 = config
/// unreadable; 4 = config decode failure (when the four hash flags are supplied).
/// </summary>
[TestClass]
[DoNotParallelize]
public class UT_RegisterChainCommand
{
    private const string GenesisStateRoot =
        "0x0101010101010101010101010101010101010101010101010101010101010101";
    private string _tempDir = null!;

    [TestMethod]
    public async Task RegisterChain_RejectsConflictingModesAndHonorsCancellationBeforeReadingConfig()
    {
        Assert.AreEqual(1, await RegisterChainCommand.RunAsync(["--dry-run", "--broadcast"]));
        Assert.AreEqual(130, await RegisterChainCommand.RunAsync(["--dry-run"], new CancellationToken(true)));
    }

    [TestMethod]
    [DataRow("match", 0)]
    [DataRow("inactive", 15)]
    [DataRow("other-root", 16)]
    [DataRow("other-operator", 18)]
    [DataRow("other-gateway", 18)]
    [DataRow("other-exit", 18)]
    [DataRow("no-config", 18)]
    [DataRow("short-config", 17)]
    [DataRow("wrong-type", 17)]
    [DataRow("extra-result", 17)]
    [DataRow("fault", 17)]
    [DataRow("cancel", 130)]
    public async Task Register_ConfirmsExactConfigInOneReadOnlyInvocation(string scenario, int expected)
    {
        Directory.CreateDirectory(_tempDir);
        var json = MinimalConfigJson(1099);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), json);
        string Hash(char value) => "0x" + new string(value, 40);
        var config = L2ChainConfigJsonReader.FromJson(1099, json, Hash('a'), Hash('b'), Hash('c'), Hash('d'));
        var bytes = L2ChainConfigSerializer.Encode(config);
        var observed = scenario switch
        {
            "other-operator" => L2ChainConfigSerializer.Encode(config with { OperatorManager = UInt160.Parse(Hash('9')) }),
            "other-gateway" => L2ChainConfigSerializer.Encode(config with { GatewayEnabled = !config.GatewayEnabled }),
            "other-exit" => L2ChainConfigSerializer.Encode(config with { Exit = ExitModel.OperatorAssisted }),
            "no-config" => Array.Empty<byte>(),
            "short-config" => bytes[..^1],
            _ => bytes,
        };

        using var cancel = new CancellationTokenSource();
        var handler = new RpcHandler
        {
            Readback = () =>
            {
                if (scenario == "cancel")
                {
                    cancel.Cancel();
                    cancel.Token.ThrowIfCancellationRequested();
                }
                var root = scenario == "other-root" ? UInt256.Zero : UInt256.Parse(GenesisStateRoot);
                var results = new JArray
                {
                    new JObject { ["type"] = "Boolean", ["value"] = scenario != "inactive" },
                    new JObject { ["type"] = "ByteString", ["value"] = Convert.ToBase64String(root.GetSpan()) },
                    new JObject { ["type"] = scenario == "wrong-type" ? "Integer" : "Buffer",
                        ["value"] = Convert.ToBase64String(observed) },
                };
                if (scenario == "extra-result") results.Add(new JObject());
                return new JObject
                {
                    ["state"] = scenario == "fault" ? "FAULT" : "HALT",
                    ["stack"] = new JArray { new JObject { ["type"] = "Array", ["value"] = results } },
                };
            },
        };
        using var http = new HttpClient(handler);
        var initialOut = Console.Out;
        var initialErr = Console.Error;
        using var log = new StringWriter();
        using var errors = new StringWriter();
        try
        {
            Console.SetOut(log);
            Console.SetError(errors);
            var rc = await RegisterChainCommand.RunAsync([
                "--chain-id", "1099", "--output", _tempDir, "--operator", Hash('a'), "--verifier", Hash('b'),
                "--bridge", Hash('c'), "--message", Hash('d'), "--genesis-state-root", GenesisStateRoot,
                "--broadcast", "--rollup-hub", Hash('e'), "--rpc", "https://example.invalid", "--expected-network", "894710606",
                "--signer-command", Environment.ProcessPath!, "--signer-account", new byte[] { 0x11 }.ToScriptHash().ToString(),
                "--signer-verification-script", "11", "--signer-placeholder-invocation-script", "10"
            ], cancel.Token, http, new TestSigner());
            Assert.AreEqual(expected, rc, errors.ToString());
        }
        finally
        {
            Console.SetOut(initialOut);
            Console.SetError(initialErr);
        }
        CollectionAssert.AreEqual(new[] { "getversion", "invokescript", "getblockcount", "calculatenetworkfee",
            "getversion", "sendrawtransaction", "getapplicationlog", "invokescript" }, handler.Methods);
        Assert.IsTrue(handler.PreflightScript.AsSpan().IndexOf(bytes) >= 0);
        Assert.Contains("getChainConfig", handler.LastScript!);
        Assert.Contains("getGenesisStateRoot", handler.LastScript!);
        Assert.Contains("isActive", handler.LastScript!);
        Assert.AreEqual(expected == 0, log.ToString().Contains("91 configuration bytes matched"));
        if (expected != 0) Assert.Contains("Check transaction", errors.ToString());
    }

    private sealed class TestSigner : IExternalSignerCommandRunner
    {
        public Task<ReadOnlyMemory<byte>> SignAsync(ExternalSignerCommand command, ExternalSignerCommandRequest request,
            CancellationToken cancellationToken) => Task.FromResult<ReadOnlyMemory<byte>>(new byte[] { 0x10 });
    }

    [TestInitialize]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "neo-n4-register-test-" + Guid.NewGuid().ToString("N"));
    }

    [TestCleanup]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    private static string MinimalConfigJson(uint chainId) => $@"{{
        ""chainId"": {chainId},
        ""template"": ""rollup"",
        ""vm"": ""neovm2-riscv"",
        ""chainMode"": ""L2RollupMode"",
        ""daMode"": ""L1"",
        ""proofType"": ""Optimistic"",
        ""securityLevel"": ""Optimistic"",
        ""sequencerModel"": ""DbftCommittee"",
        ""exitModel"": ""Delayed"",
        ""gatewayEnabled"": false,
        ""permissionlessExit"": true,
        ""milestonePerBlockMs"": 5000,
        ""validators"": []
    }}";

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Register_PreviewUsesResolvedRootAndActualPaths(bool fromManifest)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_tempDir, "Lotus & chain")).FullName;
        File.WriteAllText(Path.Combine(dir, "chain.config.json"), MinimalConfigJson(1099));
        string[] args = ["--chain-id=1099", "--output", dir];
        var manifest = Path.Combine(dir, BootstrapGenesisCommand.ManifestFileName);
        if (fromManifest)
            File.WriteAllText(manifest, $$"""{"chainId":1099,"initialStateRoot":"{{GenesisStateRoot}}"}""");
        else
            args = [.. args, "--genesis-state-root", GenesisStateRoot];

        var saved = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            Assert.AreEqual(0, await RegisterChainCommand.RunAsync(args));
        }
        finally
        {
            Console.SetOut(saved);
        }
        var plan = output.ToString();
        StringAssert.Contains(plan, $"genesisStateRoot={GenesisStateRoot}");
        StringAssert.Contains(plan, $"--chain-id 1099 --output {ArgUtil.QuotePath(dir)}");
        StringAssert.Contains(plan, fromManifest
            ? $"--genesis-manifest {ArgUtil.QuotePath(manifest)}" : $"--genesis-state-root {GenesisStateRoot}");
        Assert.IsFalse(plan.Contains("bootstrap-genesis", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("\"L1\"", "\"Local\"")]
    [DataRow("5000", "0")]
    [DataRow("5000", "\"1000\"")]
    [DataRow("5000", "4294967296")]
    [DataRow("[]", "{}")]
    [DataRow("[]", "[null]")]
    [DataRow("[]", "[\" \"]")]
    [DataRow("\"Optimistic\"", "\"1\"")]
    [DataRow("\"Optimistic\"", "\"Optimistic, Zk\"")]
    [DataRow("false", "\"false\"")]
    public async Task ChainCommands_RejectInvalidLaunchFieldsBeforeWriting(string original, string invalid)
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "chain.config.json");
        File.WriteAllText(path, MinimalConfigJson(1099).Replace(original, invalid));
        string[] args = ["--chain-id", "1099", "--output", _tempDir];
        Assert.AreEqual(2, ValidateChainConfigCommand.Run([path]));
        Assert.AreEqual(4, await RegisterChainCommand.RunAsync(args));
        Assert.AreEqual(2, InitL2Command.Run(args));
        Assert.AreEqual(2, BootstrapGenesisCommand.Run(args));
        Assert.AreEqual(1, Directory.GetFileSystemEntries(_tempDir).Length);
    }

    [TestMethod]
    public async Task Register_RejectsIncompleteBroadcastAndMalformedOptions()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), MinimalConfigJson(1099));
        string[] args = ["--chain-id", "1099", "--output", _tempDir];
        Assert.AreEqual(4, await RegisterChainCommand.RunAsync([.. args, "--broadcast"]));
        var hash = "0x" + new string('1', 40);
        Assert.AreEqual(4, await RegisterChainCommand.RunAsync([.. args, "--bridge", hash]));
        Assert.AreEqual(1, await RegisterChainCommand.RunAsync([.. args, "--rollup-hub", hash, "--chain-registry", hash]));
        Assert.AreEqual(1, await RegisterChainCommand.RunAsync([.. args, "--genesis-manifest"]));
        Assert.AreEqual(1, await RegisterChainCommand.RunAsync([.. args, "--chain-id=1001"]));
        Assert.AreEqual(1, await RegisterChainCommand.RunAsync([.. args, "--genesis-state-root="]));
        Assert.AreEqual(1, await RegisterChainCommand.RunAsync([.. args, "--brodcast"]));
    }

    [TestMethod]
    public async Task Register_HappyPath_PlanOnly_ExitsZero()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), MinimalConfigJson(1099));

        var rc = await RegisterChainCommand.RunAsync(new[]
        {
            "--chain-id", "1099",
            "--output", _tempDir,
        });
        Assert.AreEqual(0, rc, "plan-only (no --operator/--verifier/--bridge/--message) must exit 0");
    }

    [TestMethod]
    [DataRow("5000")]
    [DataRow("1099")]
    public async Task ChainCommands_RejectDuplicateIdBeforePreparingArtifacts(string extraId)
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "chain.config.json");
        File.WriteAllText(path, MinimalConfigJson(1099).Insert(1, $"\"chainId\": {extraId},"));
        string[] args = ["--chain-id", "1099", "--output", _tempDir];
        Assert.AreEqual(2, ValidateChainConfigCommand.Run([path]));
        Assert.AreEqual(4, await RegisterChainCommand.RunAsync(args));
        Assert.AreEqual(2, InitL2Command.Run(args));
        Assert.AreEqual(2, await DeployBridgeAdapterCommand.RunAsync(args));
        Assert.AreEqual(3, StartCommandPreflight.Verify(args, "prover", out _, out _, out _));
        Assert.AreEqual(1, Directory.GetFileSystemEntries(_tempDir).Length);
    }

    [TestMethod]
    public async Task Register_RejectsWrongChainEvenForPlanOnly()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), MinimalConfigJson(1099));
        string[] args = ["--chain-id", "1100", "--output", _tempDir];
        Assert.AreEqual(4, await RegisterChainCommand.RunAsync(args));
        Assert.AreEqual(2, InitL2Command.Run(args));
        Assert.AreEqual(2, await DeployBridgeAdapterCommand.RunAsync(args));
        Assert.AreEqual(3, StartCommandPreflight.Verify(args, "sequencer", out _, out _, out _));
        Assert.AreEqual(1, Directory.GetFileSystemEntries(_tempDir).Length);
    }

    [TestMethod]
    public async Task Register_NonNumericChainId_ExitsOne()
    {
        var rc = await RegisterChainCommand.RunAsync(new[]
        {
            "--chain-id", "abc",
            "--output", _tempDir,
        });
        Assert.AreEqual(1, rc);
    }

    [TestMethod]
    public async Task Register_ChainIdZero_Throws()
    {
        await Assert.ThrowsExactlyAsync<System.IO.InvalidDataException>(async () =>
            await RegisterChainCommand.RunAsync(new[]
            {
                "--chain-id", "0",
                "--output", _tempDir,
            }));
    }

    [TestMethod]
    public async Task Register_MissingConfig_ExitsTwo()
    {
        // Chain dir exists but no chain.config.json — operator forgot create-chain.
        Directory.CreateDirectory(_tempDir);
        var rc = await RegisterChainCommand.RunAsync(new[]
        {
            "--chain-id", "1099",
            "--output", _tempDir,
        });
        Assert.AreEqual(2, rc, "missing chain.config.json must exit 2 with a 'run create-chain first' diagnostic");
    }

    [TestMethod]
    public async Task Register_AcceptsPathFlag_BackwardsCompat()
    {
        // Original flag was --path; preserved for operator scripts predating --output.
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), MinimalConfigJson(1099));

        var rc = await RegisterChainCommand.RunAsync(new[]
        {
            "--chain-id", "1099",
            "--path", _tempDir,
        });
        Assert.AreEqual(0, rc, "--path must continue to work (backwards-compat pin)");
    }

    [TestMethod]
    public async Task Register_OutputTakesPrecedenceOverPath()
    {
        // When both supplied, --output wins. Same precedence as InitL2 + start-*.
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), MinimalConfigJson(1099));

        var bogusPath = Path.Combine(_tempDir, "bogus");
        var rc = await RegisterChainCommand.RunAsync(new[]
        {
            "--chain-id", "1099",
            "--output", _tempDir,
            "--path", bogusPath,
        });
        Assert.AreEqual(0, rc, "--output wins over --path; bogus --path doesn't poison the run");
    }

    [TestMethod]
    public async Task Register_WithFourHashes_EmitsConfigBytesHex()
    {
        // When all four UInt160 flags are supplied, the command emits the canonical
        // 91-byte configBytes hex. Pin via stdout capture.
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), MinimalConfigJson(1099));

        var origOut = Console.Out;
        try
        {
            var sw = new StringWriter();
            Console.SetOut(sw);
            var rc = await RegisterChainCommand.RunAsync(new[]
            {
                "--chain-id", "1099",
                "--output", _tempDir,
                "--operator", "0x" + new string('a', 40),
                "--verifier", "0x" + new string('b', 40),
                "--bridge",   "0x" + new string('c', 40),
                "--message",  "0x" + new string('d', 40),
                "--genesis-state-root", GenesisStateRoot,
            });
            Assert.AreEqual(0, rc);
            var output = sw.ToString();
            // 91-byte canonical encoding → 182 hex chars.
            StringAssert.Contains(output, "configBytes (hex, copy-pasteable):");
            StringAssert.Contains(output, "configBytes=<91 bytes>");
        }
        finally
        {
            Console.SetOut(origOut);
        }
    }

    [TestMethod]
    public async Task Register_WithFourHashes_EmittedHex_DecodesBackToValidConfig()
    {
        // Stronger pin than the previous test's StringAssert.Contains: extract the
        // emitted hex from stdout, decode via L2ChainConfigSerializer, and verify
        // the decoded ChainId / SecurityLevel match the input. Catches a refactor
        // that breaks the operator-pasteable round-trip (e.g. hex casing changes,
        // accidental separators, byte ordering bugs) — the current StringAssert
        // tests would still pass even if the hex itself were wrong.
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), MinimalConfigJson(1099));

        var origOut = Console.Out;
        try
        {
            var sw = new StringWriter();
            Console.SetOut(sw);
            var rc = await RegisterChainCommand.RunAsync(new[]
            {
                "--chain-id", "1099",
                "--output", _tempDir,
                "--operator", "0x" + new string('a', 40),
                "--verifier", "0x" + new string('b', 40),
                "--bridge",   "0x" + new string('c', 40),
                "--message",  "0x" + new string('d', 40),
                "--genesis-state-root", GenesisStateRoot,
            });
            Assert.AreEqual(0, rc);
            var output = sw.ToString();

            // Extract the hex line: '0x' followed by 182 lowercase hex chars (91 bytes).
            var match = System.Text.RegularExpressions.Regex.Match(
                output, @"\b0x([0-9a-f]{182})\b");
            Assert.IsTrue(match.Success, "must emit a 91-byte (182-hex-char) lowercase configBytes line");
            var hexBody = match.Groups[1].Value;
            var bytes = Convert.FromHexString(hexBody);
            Assert.AreEqual(91, bytes.Length, "L2ChainConfig wire format is exactly 91 bytes");

            // Round-trip decode + verify the chainId and §16.2 dimensions came through.
            var decoded = Neo.L2.L2ChainConfigSerializer.Decode(bytes);
            Assert.AreEqual(1099u, decoded.ChainId, "round-trip preserves chainId");
            Assert.AreEqual(Neo.L2.SecurityLevel.Optimistic, decoded.SecurityLevel,
                "rollup template default → SecurityLevel.Optimistic");
            Assert.AreEqual(Neo.L2.DAMode.L1, decoded.DAMode, "rollup template default → DAMode.L1");
            Assert.AreEqual(Neo.L2.SequencerModel.DbftCommittee, decoded.Sequencer);
            Assert.AreEqual(Neo.L2.ExitModel.Delayed, decoded.Exit);
            Assert.IsFalse(decoded.GatewayEnabled);
            Assert.IsTrue(decoded.PermissionlessExit);

            // The four UInt160 hashes round-trip too: operator=0xaa..., verifier=0xbb...,
            // bridge=0xcc..., message=0xdd... — all 20 bytes of repeating-byte fills.
            Assert.AreEqual((byte)0xaa, decoded.OperatorManager.GetSpan()[0], "operator hash[0] = 0xaa");
            Assert.AreEqual((byte)0xbb, decoded.Verifier.GetSpan()[0], "verifier hash[0] = 0xbb");
            Assert.AreEqual((byte)0xcc, decoded.BridgeAdapter.GetSpan()[0], "bridge hash[0] = 0xcc");
            Assert.AreEqual((byte)0xdd, decoded.MessageAdapter.GetSpan()[0], "message hash[0] = 0xdd");
        }
        finally
        {
            Console.SetOut(origOut);
        }
    }

    [TestMethod]
    public async Task Register_BroadcastRequiresChainRegistry()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), MinimalConfigJson(1099));

        var rc = await RegisterChainCommand.RunAsync(new[]
        {
            "--chain-id", "1099",
            "--output", _tempDir,
            "--operator", "0x" + new string('a', 40),
            "--verifier", "0x" + new string('b', 40),
            "--bridge", "0x" + new string('c', 40),
            "--message", "0x" + new string('d', 40),
            "--genesis-state-root", GenesisStateRoot,
            "--broadcast",
        });

        Assert.AreEqual(5, rc);
    }

    [TestMethod]
    public async Task Register_WithFourHashesRequiresNonZeroGenesisStateRoot()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), MinimalConfigJson(1099));
        string[] baseArgs =
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--operator", "0x" + new string('a', 40),
            "--verifier", "0x" + new string('b', 40),
            "--bridge", "0x" + new string('c', 40),
            "--message", "0x" + new string('d', 40),
        ];

        Assert.AreEqual(4, await RegisterChainCommand.RunAsync(baseArgs));
        Assert.AreEqual(4, await RegisterChainCommand.RunAsync(
            [.. baseArgs, "--genesis-state-root", UInt256.Zero.ToString()]));
    }

    private string SeedDeployReport()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), MinimalConfigJson(20260716));
        var reportPath = Path.Combine(_tempDir, "deploy-report.json");
        File.WriteAllText(reportPath, """
            {
              "rpc": "https://n3seed1.ngd.network:20332/",
              "network": 894710606,
              "ownerAddress": "NLtL2v28d7TyMEaXcPqtekunkFRksJ7wxu",
              "ownerScriptHash": "0x13ef519c362973f9a34648a9eac5b71250b2a80a",
              "l2ChainId": 20260716,
              "records": [
                {"category":"deploy","name":"ChainRegistry","status":"deployed","contractHash":"0x65201c5415f6fc13093ad7169c556351c2392d23"},
                {"category":"deploy","name":"VerifierRegistry","status":"deployed","contractHash":"0xe058ea01d6933f38bad1321d0407f514112016b1"},
                {"category":"deploy","name":"SharedBridge","status":"deployed","contractHash":"0xf2f5114b83dd6fed4ddcac0ff9966fd22a77b241"},
                {"category":"deploy","name":"MessageRouter","status":"deployed","contractHash":"0x3caf3c6e160b5aec2e07672dc37662b5998afe90"},
                {"category":"deploy","name":"SettlementManager","status":"deployed","contractHash":"0x11448868f1c14422506b9c2360051df34bcbbb51"},
                {"category":"deploy","name":"ForcedInclusion","status":"deployed","contractHash":"0x962829ae28e7f89e5de4b4672b167c8ae2ba55a9"}
              ]
            }
            """);
        return reportPath;
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Register_DryRunEvidenceAllowsOnlyPreview(bool reportFlag)
    {
        var path = SeedDeployReport();
        var json = File.ReadAllText(path);
        File.WriteAllText(path, reportFlag
            ? json.Insert(1, "\"dryRun\":true,")
            : json.Replace("\"deployed\"", "\"dry-run\""));
        string[] args = ["--chain-id", "20260716", "--output", _tempDir, "--from-deploy-report", path];
        Assert.AreEqual(4, InitL2Command.Run(args));
        string[] plan = [.. args, "--genesis-state-root", GenesisStateRoot];
        Assert.AreEqual(0, await RegisterChainCommand.RunAsync(plan));
        Assert.AreEqual(4, await RegisterChainCommand.RunAsync([.. plan, "--broadcast"]));
        Assert.AreEqual(2, Directory.GetFileSystemEntries(_tempDir).Length);
    }

    [TestMethod]
    public async Task Register_ExplicitDryRunWithLiveReportOnlyPrintsConfig()
    {
        var report = SeedDeployReport();
        var rc = await RegisterChainCommand.RunAsync([
            "--chain-id", "20260716", "--output", _tempDir, "--from-deploy-report", report,
            "--genesis-state-root", GenesisStateRoot, "--dry-run",
            "--expected-network", "894710606", "--rollup-hub", "0x65201c5415f6fc13093ad7169c556351c2392d23"]);
        Assert.AreEqual(0, rc);
        Assert.AreEqual(2, Directory.GetFileSystemEntries(_tempDir).Length);
    }

    [TestMethod]
    [DataRow("--expected-network", "12345", 4)]
    [DataRow("--rollup-hub", "0x1111111111111111111111111111111111111111", 4)]
    [DataRow("--bridge", "0x1111111111111111111111111111111111111111", 4)]
    [DataRow("--message", "0x1111111111111111111111111111111111111111", 4)]
    [DataRow("--verifier", "0x1111111111111111111111111111111111111111", 4)]
    [DataRow("--rpc", "file:///invalid", 10)]
    [DataRow("--signer-account", "0x1111111111111111111111111111111111111111", 12)]
    public async Task Register_ReportConflictsStopBeforeImport(string option, string value, int expected)
    {
        var report = SeedDeployReport();
        Assert.AreEqual(expected, await RegisterChainCommand.RunAsync([
            "--chain-id", "20260716", "--output", _tempDir, "--from-deploy-report", report,
            "--genesis-state-root", GenesisStateRoot, option, value]));
        Assert.AreEqual(2, Directory.GetFileSystemEntries(_tempDir).Length);
    }

    [TestMethod]
    public void InitL2_RejectsFileInLayoutBeforeDeployReportImport()
    {
        var report = SeedDeployReport();
        var logs = Path.Combine(_tempDir, "logs");
        File.WriteAllText(logs, "preserve");
        Assert.AreEqual(3, InitL2Command.Run(
            ["--chain-id", "20260716", "--output", _tempDir, "--from-deploy-report", report]));
        Assert.AreEqual("preserve", File.ReadAllText(logs));
        Assert.AreEqual(3, Directory.GetFileSystemEntries(_tempDir).Length);
    }

    [TestMethod]
    public async Task Register_EditedPluginConfigPreventsPartialImportForBothCommands()
    {
        var path = SeedDeployReport();
        string[] args = ["--chain-id", "20260716", "--output", _tempDir, "--from-deploy-report", path];
        var metrics = Directory.CreateDirectory(Path.Combine(_tempDir, "batcher-node", "Plugins", "Neo.Plugins.L2Metrics"));
        var edited = Path.Combine(metrics.FullName, "config.json");
        File.WriteAllText(edited, """{"PluginConfiguration":{"Port":18102}}""");
        Assert.AreEqual(4, InitL2Command.Run([.. args, "--node-config", path]));
        Assert.AreEqual(4, await RegisterChainCommand.RunAsync([.. args, "--genesis-state-root", GenesisStateRoot]));
        Assert.IsFalse(Directory.Exists(Path.Combine(_tempDir, "node")));
        Assert.IsFalse(Directory.Exists(Path.Combine(_tempDir, "data")));
        Assert.AreEqual(3, Directory.GetFiles(_tempDir, "*", SearchOption.AllDirectories).Length);
        StringAssert.Contains(File.ReadAllText(edited), "18102");
    }

    [TestMethod]
    public async Task Register_FromDeployReport_MaterializesArtifactsAndConfigBytes()
    {
        var reportPath = SeedDeployReport();
        var origOut = Console.Out;
        try
        {
            var sw = new StringWriter();
            Console.SetOut(sw);
            var rc = await RegisterChainCommand.RunAsync(
            [
                "--chain-id", "20260716",
                "--output", _tempDir,
                "--from-deploy-report", reportPath,
                "--genesis-state-root", GenesisStateRoot,
            ]);
            Assert.AreEqual(0, rc);
            var output = sw.ToString();
            StringAssert.Contains(output, "l1.deployed.json");
            StringAssert.Contains(output, "L1 network magic: 894710606");
            Assert.DoesNotContain("neo-n3-testnet", output);
            StringAssert.Contains(output, "Report registry : 0x65201c5415f6fc13093ad7169c556351c2392d23");
            StringAssert.Contains(output, "0xe058ea01d6933f38bad1321d0407f514112016b1");
            Assert.IsTrue(File.Exists(Path.Combine(_tempDir, "l1.deployed.json")));
            Assert.IsTrue(File.Exists(Path.Combine(
                _tempDir, "Plugins", "Neo.Plugins.L2Settlement", "config.json")));
            Assert.IsTrue(File.Exists(Path.Combine(
                _tempDir, "Plugins", "Neo.Plugins.L2Batch", "config.json")));
        }
        finally
        {
            Console.SetOut(origOut);
        }
    }

    [TestMethod]
    public async Task Register_FromDeployReport_ChainIdMismatch_FailsClosed()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), MinimalConfigJson(1099));
        var reportPath = Path.Combine(_tempDir, "deploy-report.json");
        File.WriteAllText(reportPath, """
            {
              "rpc": "https://example/",
              "network": 1,
              "ownerAddress": "NLtL2v28d7TyMEaXcPqtekunkFRksJ7wxu",
              "ownerScriptHash": "0x13ef519c362973f9a34648a9eac5b71250b2a80a",
              "l2ChainId": 20260716,
              "records": [
                {"category":"deploy","name":"ChainRegistry","status":"deployed","contractHash":"0x65201c5415f6fc13093ad7169c556351c2392d23"},
                {"category":"deploy","name":"VerifierRegistry","status":"deployed","contractHash":"0xe058ea01d6933f38bad1321d0407f514112016b1"},
                {"category":"deploy","name":"SharedBridge","status":"deployed","contractHash":"0xf2f5114b83dd6fed4ddcac0ff9966fd22a77b241"},
                {"category":"deploy","name":"MessageRouter","status":"deployed","contractHash":"0x3caf3c6e160b5aec2e07672dc37662b5998afe90"},
                {"category":"deploy","name":"SettlementManager","status":"deployed","contractHash":"0x11448868f1c14422506b9c2360051df34bcbbb51"},
                {"category":"deploy","name":"ForcedInclusion","status":"deployed","contractHash":"0x962829ae28e7f89e5de4b4672b167c8ae2ba55a9"}
              ]
            }
            """);

        var rc = await RegisterChainCommand.RunAsync(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--from-deploy-report", reportPath,
            "--genesis-state-root", GenesisStateRoot,
        ]);
        Assert.AreEqual(4, rc);
    }

    [TestMethod]
    public async Task Register_BroadcastRequiresAllWalletParameters()
    {
        // Test complete wallet integration path: WIF/signer-command + RPC + network magic + contract hash
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), MinimalConfigJson(1099));

        var rc = await RegisterChainCommand.RunAsync(new[]
        {
            "--chain-id", "1099",
            "--output", _tempDir,
            "--operator", "0x" + new string('a', 40),
            "--verifier", "0x" + new string('b', 40),
            "--bridge", "0x" + new string('c', 40),
            "--message", "0x" + new string('d', 40),
            "--genesis-state-root", GenesisStateRoot,
            "--broadcast",
            // Missing --chain-registry
        });

        Assert.AreEqual(5, rc, "Missing chain-registry must fail with exit code 5");
    }

    [TestMethod]
    public async Task Register_BroadcastRejectsInvalidRpcUrl()
    {
        // Preflight validation catches malformed RPC endpoints before any submission attempt
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), MinimalConfigJson(1099));

        var rc = await RegisterChainCommand.RunAsync(new[]
        {
            "--chain-id", "1099",
            "--output", _tempDir,
            "--operator", "0x" + new string('a', 40),
            "--verifier", "0x" + new string('b', 40),
            "--bridge", "0x" + new string('c', 40),
            "--message", "0x" + new string('d', 40),
            "--genesis-state-root", GenesisStateRoot,
            "--broadcast",
            "--rollup-hub", "0x" + new string('e', 40),
            "--rpc", "not-a-valid-url", // Invalid URL format
            "--expected-network", "894710606",
        });

        Assert.AreEqual(10, rc);
    }
}
