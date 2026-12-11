using System.Text.Json;
using Neo.Json;

namespace Neo.Hub.Deploy.UnitTests;

[TestClass]
public class UT_Domain5_AuditRegressions
{
    private string _tempDir = null!;

    [TestInitialize]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "neo-n4-hubdeploy-dom5-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    [TestMethod]
    public async Task VerifyCommand_RejectsDryRunMissingRecordsAndMissingSteps()
    {
        File.WriteAllText(Path.Combine(_tempDir, "A.nef"), "");
        File.WriteAllText(Path.Combine(_tempDir, "A.manifest.json"), "");
        var planPath = Path.Combine(_tempDir, "plan.json");
        File.WriteAllText(planPath, new JObject
        {
            ["version"] = 1,
            ["network"] = "test",
            ["steps"] = new JArray
            {
                new JObject
                {
                    ["name"] = "A",
                    ["nefPath"] = "A.nef",
                    ["manifestPath"] = "A.manifest.json",
                    ["dependsOn"] = new JArray(),
                    ["deployData"] = new JArray(),
                },
            },
        }.ToString());

        // Dry-run report rejected
        var dryReport = Path.Combine(_tempDir, "dry.json");
        File.WriteAllText(dryReport, """{"dryRun":true,"records":[]}""");
        Assert.AreEqual(1, await VerifyCommand.RunAsync(["--plan", planPath, "--rpc", "http://127.0.0.1:20332", "--live", "--report", dryReport]));

        // Report missing step A fails with exit code 2
        var incompleteReport = Path.Combine(_tempDir, "incomplete.json");
        File.WriteAllText(incompleteReport, """{"dryRun":false,"records":[]}""");
        var rcIncomplete = await VerifyCommand.RunInternalAsync(
            ["--plan", planPath, "--rpc", "http://127.0.0.1:20332", "--live", "--report", incompleteReport],
            new GetVersionStubRpc());
        Assert.AreEqual(2, rcIncomplete);

        // Failed deploy record ignored -> step missing -> exit code 2
        var failedReport = Path.Combine(_tempDir, "failed.json");
        File.WriteAllText(failedReport, """{"dryRun":false,"records":[{"category":"deploy","name":"A","status":"failed","contractHash":"0x0101010101010101010101010101010101010101"}]}""");
        var rcFailed = await VerifyCommand.RunInternalAsync(
            ["--plan", planPath, "--rpc", "http://127.0.0.1:20332", "--live", "--report", failedReport],
            new GetVersionStubRpc());
        Assert.AreEqual(2, rcFailed);
    }

    [TestMethod]
    public void DeployPlan_FromJson_RejectsFractionalVersionAndMalformedFields()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => DeployPlan.FromJson("[]"));
        Assert.ThrowsExactly<InvalidDataException>(() => DeployPlan.FromJson("""{"version":1.5,"network":"t","steps":[]}"""));
        Assert.ThrowsExactly<InvalidDataException>(() => DeployPlan.FromJson("""{"version":1,"network":123,"steps":[]}"""));
    }

    [TestMethod]
    public void BuildPostDeployCalls_WithMultisigVerifier_WiresAndLocksBothVerifiers()
    {
        var hashes = new Dictionary<string, UInt160>(StringComparer.Ordinal)
        {
            ["Owner"] = H(1),
            ["Gas"] = LiveDeployCommand.NativeGasHash,
            ["Sp1Groth16Verifier"] = H(2),
            ["ZkVerifier"] = H(3),
            ["MultisigVerifier"] = H(4),
            ["GovernanceController"] = H(5),
            ["RollupHub"] = H(6),
            ["SharedBridge"] = H(7),
        };
        var actions = LiveDeployCommand.BuildPostDeployCalls(
            hashes,
            LiveDeployCommand.NativeGasHash,
            100_000,
            U256(1),
            1001,
            U256(2),
            U256(3),
            U256(4),
            multisigMinQuorum: 3).Select(a => a.Name).ToArray();

        CollectionAssert.Contains(actions, "MultisigVerifier.SetGovernanceController");
        CollectionAssert.Contains(actions, "MultisigVerifier.SetMinQuorum");
        CollectionAssert.Contains(actions, "MultisigVerifier.LockGovernance");
        CollectionAssert.Contains(actions, "ZkVerifier.RegisterMultisigVerifier");
        CollectionAssert.Contains(actions, "ZkVerifier.LockRegistry");
        Assert.IsTrue(
            Array.IndexOf(actions, "ZkVerifier.RegisterMultisigVerifier") < Array.IndexOf(actions, "ZkVerifier.LockRegistry"),
            "MultisigVerifier must be registered before ZkVerifier locks its registry");
    }

    private static UInt160 H(byte b) => new(Enumerable.Repeat(b, 20).ToArray());
    private static UInt256 U256(byte b) => new(Enumerable.Repeat(b, 32).ToArray());

    private sealed class GetVersionStubRpc : LiveDeployCommand.ILiveRpcClient
    {
        public Task<JsonElement> CallAsync(string method, params object?[] parameters)
            => Task.FromResult(JsonDocument.Parse("""{"protocol":{"network":894710606}}""").RootElement.Clone());
    }
}
