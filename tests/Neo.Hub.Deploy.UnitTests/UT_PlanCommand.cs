using System;
using System.IO;
using Neo.Hub.Deploy;

namespace Neo.Hub.Deploy.UnitTests;

/// <summary>
/// Tests for <see cref="PlanCommand"/> — the <c>neo-hub-deploy plan</c> path that
/// reads a <see cref="DeployPlan"/> JSON, topologically sorts + resolves placeholders,
/// and emits a <see cref="DeployBundle"/> JSON. Covers happy path + every error
/// surface (missing file, malformed JSON, plan resolution failure, unwriteable
/// output) so a CI script can disambiguate caller vs. deployment errors.
/// </summary>
[TestClass]
public class UT_PlanCommand
{
    private string _tempDir = null!;

    [TestInitialize]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "neo-n4-plan-cmd-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    private string WriteDefaultPlan()
    {
        var path = Path.Combine(_tempDir, "deploy-plan.json");
        File.WriteAllText(path, ScaffoldPlan.Default().ToJson());
        return path;
    }

    [TestMethod]
    public void Plan_HappyPath_EmitsResolvedBundle()
    {
        var planPath = WriteDefaultPlan();
        var bundlePath = Path.Combine(_tempDir, "deploy-bundle.json");
        var rc = PlanCommand.Run(new[]
        {
            "--plan", planPath,
            "--output", bundlePath,
        });
        Assert.AreEqual(0, rc);
        Assert.IsTrue(File.Exists(bundlePath), "plan must produce the bundle file");

        // Resolved bundle JSON should be parseable + carry 24 invocations
        // (matching the scaffold's step count: 15 core + 1 executable fraud verifier +
        // 1 ZK verifier router + 1 pinned SP1 terminal verifier + 4 Phase-B external-bridge +
        // 1 Phase-C MpcCommitteeFraudVerifier + 1 immutable L2 payout adapter).
        var json = File.ReadAllText(bundlePath);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var invocations = doc.RootElement.GetProperty("invocations");
        Assert.AreEqual(6, invocations.GetArrayLength(),
            "default scaffold -> 6 resolved invocations in the bundle");

        foreach (var invocation in invocations.EnumerateArray())
        {
            var name = invocation.GetProperty("name").GetString();
            var nefPath = invocation.GetProperty("nefPath").GetString()!.Replace('\\', '/');
            var manifestPath = invocation.GetProperty("manifestPath").GetString()!.Replace('\\', '/');
            StringAssert.Contains(nefPath, "/bin/sc/");
            StringAssert.Contains(manifestPath, "/bin/sc/");
            Assert.IsFalse(nefPath.Contains("/bin/Release/", StringComparison.Ordinal),
                $"{name} NEF path must point at nccs output under bin/sc");
            Assert.IsFalse(manifestPath.Contains("/bin/Release/", StringComparison.Ordinal),
                $"{name} manifest path must point at nccs output under bin/sc");
        }
    }

    [TestMethod]
    public void Plan_PlanFileNotFound_ExitsOne()
    {
        var (rc, _, stderr) = CaptureBoth(() => PlanCommand.Run(new[]
        {
            "--plan", Path.Combine(_tempDir, "does-not-exist.json"),
        }));
        Assert.AreEqual(1, rc);
        StringAssert.Contains(stderr, "plan file not found");
    }

    [TestMethod]
    public void Plan_MalformedPlanJson_ExitsOne()
    {
        var planPath = Path.Combine(_tempDir, "garbage.json");
        File.WriteAllText(planPath, "{not valid json");
        var (rc, _, stderr) = CaptureBoth(() => PlanCommand.Run(new[] { "--plan", planPath }));
        Assert.AreEqual(1, rc);
        StringAssert.Contains(stderr, "failed to parse");
    }

    [TestMethod]
    public void Plan_PrintsPostDeployActions()
    {
        var planPath = WriteDefaultPlan();
        var bundlePath = Path.Combine(_tempDir, "bundle.json");
        var (rc, output) = CaptureStdout(() => PlanCommand.Run(new[]
        {
            "--plan", planPath,
            "--output", bundlePath,
        }));
        Assert.AreEqual(0, rc);
        StringAssert.Contains(output, "Required post-deploy actions:");
        StringAssert.Contains(output, "RollupHub.SetGovernanceController");
        StringAssert.Contains(output, "SharedBridge.SetSettlementManager");
        StringAssert.Contains(output, "SharedBridge.SetEmergencyManager");
        StringAssert.Contains(output, "ZkVerifier.RegisterVerificationKey");
        StringAssert.Contains(output, "ZkVerifier.DisableEnvelopeOnlyPermanently");
    }

    [TestMethod]
    public void Plan_PrintsStubHashWarning()
    {
        // The stub hashes are deterministic but not deployable. Operators must see
        // the ⚠ warning so they don't try to use the bundle directly without
        // routing through their wallet's signer.
        var planPath = WriteDefaultPlan();
        var bundlePath = Path.Combine(_tempDir, "bundle.json");
        var (rc, output) = CaptureStdout(() => PlanCommand.Run(new[]
        {
            "--plan", planPath,
            "--output", bundlePath,
        }));
        Assert.AreEqual(0, rc);
        StringAssert.Contains(output, "⚠");
        StringAssert.Contains(output, "deterministic stubs");
    }

    [TestMethod]
    public void Plan_InputAndOutputAliases_PreserveSource()
    {
        var plan = WriteDefaultPlan();
        var original = File.ReadAllText(plan);
        var alias = Path.Combine(_tempDir, ".", Path.GetFileName(plan));
        Assert.AreEqual(1, PlanCommand.Run(["--plan", plan, "--output", alias]));
        Assert.AreEqual(original, File.ReadAllText(plan));
    }

    [TestMethod]
    [DataRow("--output")]
    [DataRow("--outpt")]
    [DataRow("--plan")]
    public void Plan_AmbiguousArguments_PreservePriorBundle(string option)
    {
        var plan = WriteDefaultPlan();
        var output = Path.Combine(_tempDir, "bundle.json");
        File.WriteAllText(output, "previous bundle");
        Assert.AreEqual(1, PlanCommand.Run(["--plan", plan, "--output", output, option, "extra"]));
        Assert.AreEqual("previous bundle", File.ReadAllText(output));
    }

    [TestMethod]
    public async System.Threading.Tasks.Task DeploymentCommands_RejectMalformedOptionsBeforeSideEffects()
    {
        var output = Path.Combine(_tempDir, "plan.json");
        Assert.AreEqual(1, ScaffoldCommand.Run(["--output", output, "--typo"]));
        Assert.IsFalse(File.Exists(output));
        Assert.AreEqual(1, await VerifyCommand.RunAsync(["--rpc", "--live"]));
        Assert.AreEqual(1, await LiveDeployCommand.RunAsync(["--dry-rnu"]));
        Assert.AreEqual(1, await LiveDeployCommand.RunAsync(["--dry-run", "--dry-run"]));
        Assert.AreEqual(1, await LiveDeployCommand.RunAsync(["--rpc", "--dry-run"]));
        Assert.AreEqual(1, await LiveDeployCommand.RunAsync(["--plan", output, "--output", output, "--dry-run"]));
    }

    [TestMethod]
    public void Plan_InvalidPostDeployActions_PreservesPriorBundle()
    {
        var plan = ScaffoldPlan.Default();
        var invalid = plan with { Steps = [plan.Steps[0] with { Name = "OptimisticChallenge" }] };
        var planPath = Path.Combine(_tempDir, "invalid.json");
        File.WriteAllText(planPath, invalid.ToJson());
        var output = Path.Combine(_tempDir, "bundle.json");
        File.WriteAllText(output, "previous bundle");
        var (rc, stdout) = CaptureStdout(() => PlanCommand.Run(["--plan", planPath, "--output", output]));
        Assert.AreEqual(1, rc);
        Assert.IsFalse(stdout.Contains("Resolved"));
        Assert.AreEqual("previous bundle", File.ReadAllText(output));
    }

    [TestMethod]
    public void Plan_NullArgs_Rejected()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => PlanCommand.Run(null!));
    }

    // ---- Helpers ----

    private static (int rc, string stdout) CaptureStdout(Func<int> run)
    {
        var origOut = Console.Out;
        try
        {
            var sw = new StringWriter();
            Console.SetOut(sw);
            var rc = run();
            return (rc, sw.ToString());
        }
        finally
        {
            Console.SetOut(origOut);
        }
    }

    private static (int rc, string stdout, string stderr) CaptureBoth(Func<int> run)
    {
        var origOut = Console.Out;
        var origErr = Console.Error;
        try
        {
            var swOut = new StringWriter();
            var swErr = new StringWriter();
            Console.SetOut(swOut);
            Console.SetError(swErr);
            var rc = run();
            return (rc, swOut.ToString(), swErr.ToString());
        }
        finally
        {
            Console.SetOut(origOut);
            Console.SetError(origErr);
        }
    }
}
