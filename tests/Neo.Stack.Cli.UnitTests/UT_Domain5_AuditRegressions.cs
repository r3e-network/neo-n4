using JsonSerializer = System.Text.Json.JsonSerializer;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.Stack.Cli.Commands;

namespace Neo.Stack.Cli.UnitTests;

[TestClass]
public class UT_Domain5_AuditRegressions
{
    private string _tempDir = null!;

    [TestInitialize]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "neo-n4-stack-dom5-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    [TestMethod]
    public void CreateChain_RejectsUnknownVmAndUnknownTemplate()
    {
        Assert.AreEqual(1, CreateChainCommand.Run(["--chain-id", "1099", "--vm", "bad\"vm", "--output", _tempDir]));
        Assert.AreEqual(1, CreateChainCommand.Run(["--chain-id", "1099", "--template", "bad\"tpl", "--output", _tempDir]));
    }

    [TestMethod]
    [DataRow("99")]
    [DataRow("2")]
    [DataRow("SidechainMode,L2RollupMode")]
    public void ValidateChainConfig_RejectsNonLabelChainMode(string invalidMode)
    {
        var path = Path.Combine(_tempDir, "chain.config.json");
        var valid = new
        {
            chainId = 1099,
            vm = "neovm2-riscv",
            chainMode = "L2RollupMode",
            daMode = "NeoFS",
            proofType = "Optimistic",
            securityLevel = "Optimistic",
            sequencerModel = "DbftCommittee",
            exitModel = "Delayed",
            gatewayEnabled = false,
            permissionlessExit = true,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(valid));
        Assert.AreEqual(0, ValidateChainConfigCommand.Run([path]));
        File.WriteAllText(path, JsonSerializer.Serialize(valid with { chainMode = invalidMode }));
        Assert.AreEqual(2, ValidateChainConfigCommand.Run([path]));
    }

    [TestMethod]
    public async Task OperatorTransactionBroadcaster_RejectsNonLoopbackHttpWithoutOptIn()
    {
        var rc = await OperatorTransactionBroadcaster.BroadcastAsync(
            ["--rpc", "http://remote.example.com:10332", "--expected-network", "1"],
            new byte[] { 0x40 },
            "op");
        Assert.AreEqual(10, rc);
    }

    [TestMethod]
    public void OperatorTransactionSignerFactory_PropagatesWitnessScopeToExternalSigner()
    {
        var cmdPath = Path.Combine(_tempDir, "dummy-signer.cmd");
        File.WriteAllText(cmdPath, "@echo off\r\n");
        var key = new Neo.Wallets.KeyPair(Enumerable.Repeat((byte)0x11, 32).ToArray());
        var verScript = Contract.CreateSignatureRedeemScript(key.PublicKey);
        var account = verScript.ToScriptHash();
        var placeholder = new byte[66];

        var ok = OperatorTransactionSignerFactory.TryCreate(
            [
                "--signer-command", cmdPath,
                "--signer-account", account.ToString(),
                "--signer-verification-script", Convert.ToHexString(verScript),
                "--signer-placeholder-invocation-script", Convert.ToHexString(placeholder),
                "--witness-scope", "Global",
            ],
            "",
            null,
            out var signer,
            out var err);

        Assert.IsTrue(ok, err);
        Assert.AreEqual(WitnessScope.Global, signer.Scope);
    }

    [TestMethod]
    public void ScaffoldExecutor_SupportsNameContainingExecutor()
    {
        var outDir = Path.Combine(_tempDir, "MyExecutorExecutor");
        var rc = ScaffoldExecutorCommand.Run(["--name", "MyExecutor", "--chain-id", "1234", "--output", outDir, "--with-tests"]);
        Assert.AreEqual(0, rc);
        Assert.IsTrue(File.Exists(Path.Combine(outDir, "IMyExecutorState.cs")));
        Assert.IsTrue(File.Exists(Path.Combine(outDir, "MyExecutorTxBuilder.cs")));
    }

    [TestMethod]
    public void OperatorExecutableResolver_HandlesAltDirectorySeparatorOnWindows()
    {
        var sub = Path.Combine(_tempDir, "sub");
        Directory.CreateDirectory(sub);
        var exe = Path.Combine(sub, "tool.bin");
        File.WriteAllText(exe, "x");
        Assert.IsTrue(OperatorExecutableResolver.TryResolve("sub/tool.bin", "UNUSED_ENV", _tempDir, out var resolved, out _));
        Assert.AreEqual(Path.GetFullPath(exe), resolved.FileName);
    }

    [TestMethod]
    public void BootstrapGenesis_ForceClearsPriorRocksDbState()
    {
        Assert.AreEqual(0, CreateChainCommand.Run(["--chain-id", "1099", "--output", _tempDir]));
        var stateDir = Path.Combine(_tempDir, "data", "state");
        Directory.CreateDirectory(stateDir);
        using (var store = new Neo.L2.Persistence.RocksDbKeyValueStore(stateDir))
        {
            store.Put("dirty:leftover:key"u8, "value"u8);
        }
        var rc = BootstrapGenesisCommand.Run(["--chain-id", "1099", "--path", _tempDir, "--force"]);
        Assert.AreEqual(0, rc);

        using var cleanCheck = new Neo.L2.Persistence.RocksDbKeyValueStore(stateDir);
        Assert.IsNull(cleanCheck.Get("dirty:leftover:key"u8));
        var backup = Directory.GetDirectories(Path.Combine(_tempDir, "data"), "state.before-genesis-*").Single();
        using var previous = new Neo.L2.Persistence.RocksDbKeyValueStore(backup);
        CollectionAssert.AreEqual("value"u8.ToArray(), previous.Get("dirty:leftover:key"u8));
    }
}
