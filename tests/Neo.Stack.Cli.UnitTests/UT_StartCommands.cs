using Neo;
using Neo.Stack.Cli.Commands;
using Neo.Wallets;
using Neo.Wallets.NEP6;
using System.Text.Json.Nodes;

namespace Neo.Stack.Cli.UnitTests;

[TestClass]
public class UT_StartCommands
{
    private const string ValidatorPrivateKey = "0102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f20";
    private const string AlternatePrivateKey = "202122232425262728292a2b2c2d2e2f303132333435363738393a3b3c3d3e3f";
    private const string CorruptReplacementPrivateKey = "303132333435363738393a3b3c3d3e3f404142434445464748494a4b4c4d4e4f";
    // Mirrors NodeOperatorCommand.OptionRejectedExitCode; asserted literally so a change to the
    // product constant has to be a deliberate, visible edit here too.
    private const int OptionRejectedExitCode = 7;
    private static readonly string Validator = new KeyPair(Convert.FromHexString(ValidatorPrivateKey)).PublicKey.ToString();
    private static readonly string RotatedValidator = new KeyPair(Convert.FromHexString(AlternatePrivateKey)).PublicKey.ToString();
    private string _tempDir = null!;
    private string _neoCli = null!;
    private string _batcherNeoCli = null!;
    private string _prover = null!;

    [TestInitialize]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "neo-n4-start-test-" + Guid.NewGuid().ToString("N"));
    }

    [TestCleanup]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    [TestMethod]
    public async Task StartSequencer_DryRun_ValidatesProductionBundle()
    {
        SeedOperatorLayout();

        var result = await StartSequencerCommand.RunAsync(StartArgs("--dry-run"));

        Assert.AreEqual(0, result);
    }

    [TestMethod]
    public async Task StartBatcher_DryRun_ValidatesProductionBundle()
    {
        SeedOperatorLayout();

        var result = await StartBatcherCommand.RunAsync(BatcherArgs("--dry-run"));

        Assert.AreEqual(0, result);
    }

    [TestMethod]
    [DataRow("sequencer")]
    [DataRow("batcher")]
    public async Task StartNode_RejectsUnknownOptionBeforeSeparator(string role)
    {
        // Both node commands read their options with ArgUtil.Get/HasFlag, which return a default
        // for anything they do not recognise, and TryGetForwardedArguments only validates the
        // tail after `--`. A typo therefore used to be swallowed — and a typo in `--dry-run` is
        // the dangerous case: the operator believes they are previewing a launch vector while
        // the command starts a real Neo.CLI child process.
        SeedOperatorLayout();
        var runner = new CapturingRunner(0);

        var result = role == "sequencer"
            ? await StartSequencerCommand.RunAsync(StartArgs("--dry-runn"), runner)
            : await StartBatcherCommand.RunAsync(BatcherArgs("--dry-runn"), runner);

        Assert.AreEqual(OptionRejectedExitCode, result, "an unrecognised option must fail closed");
        Assert.IsNull(runner.Spec, "no child process may be launched for an unrecognised option");
    }

    [TestMethod]
    [DataRow("sequencer")]
    [DataRow("batcher")]
    public async Task StartNode_RejectsDuplicateOption(string role)
    {
        SeedOperatorLayout();
        var runner = new CapturingRunner(0);

        var result = role == "sequencer"
            ? await StartSequencerCommand.RunAsync(StartArgs("--data-dir", "a", "--data-dir", "b"), runner)
            : await StartBatcherCommand.RunAsync(BatcherArgs("--data-dir", "a", "--data-dir", "b"), runner);

        Assert.AreEqual(OptionRejectedExitCode, result);
        Assert.IsNull(runner.Spec);
    }

    [TestMethod]
    [DataRow("sequencer")]
    [DataRow("batcher")]
    public async Task StartNode_RejectsOptionMissingItsValue(string role)
    {
        SeedOperatorLayout();
        var runner = new CapturingRunner(0);

        var result = role == "sequencer"
            ? await StartSequencerCommand.RunAsync(StartArgs("--node-config"), runner)
            : await StartBatcherCommand.RunAsync(BatcherArgs("--shutdown-grace-seconds"), runner);

        Assert.AreEqual(OptionRejectedExitCode, result);
        Assert.IsNull(runner.Spec);
    }

    [TestMethod]
    [DataRow("sequencer")]
    [DataRow("batcher")]
    public async Task StartNode_RejectsDirectVerboseAndPointsAtTheSeparator(string role)
    {
        // `--verbose` only reaches Neo.CLI through the forwarded tail; nothing reads it before
        // `--`. Silently ignoring it meant an operator asking for verbose logs got a node at the
        // default level with no diagnostic.
        SeedOperatorLayout();
        var runner = new CapturingRunner(0);

        var result = role == "sequencer"
            ? await StartSequencerCommand.RunAsync(StartArgs("--verbose"), runner)
            : await StartBatcherCommand.RunAsync(BatcherArgs("--verbose"), runner);

        Assert.AreEqual(OptionRejectedExitCode, result);
        Assert.IsNull(runner.Spec);
    }

    [TestMethod]
    [DataRow("sequencer")]
    [DataRow("batcher")]
    public async Task StartNode_StillAcceptsForwardedVerbose(string role)
    {
        SeedOperatorLayout();
        var runner = new CapturingRunner(0);

        var result = role == "sequencer"
            ? await StartSequencerCommand.RunAsync(StartArgs("--", "--verbose", "Debug"), runner)
            : await StartBatcherCommand.RunAsync(BatcherArgs("--", "--verbose", "Debug"), runner);

        Assert.AreEqual(0, result);
        CollectionAssert.Contains(runner.Spec!.Arguments.ToArray(), "--verbose");
    }

    [TestMethod]
    [DataRow("sequencer")]
    [DataRow("batcher")]
    public async Task StartNode_AcceptsBroadcastAndSignerOptions(string role)
    {
        // The committee-sync path reaches OperatorTransactionBroadcaster, which reads its own
        // option set. The whitelist has to cover it or the fail-closed check would reject a
        // legitimate broadcast invocation.
        SeedOperatorLayout();
        var runner = new CapturingRunner(0);

        var extra = new[]
        {
            "--sync-committee", "--broadcast",
            "--rpc", "https://l2.example.invalid",
            "--expected-network", "0",
            "--allow-insecure-http",
            "--witness-scope", "CalledByEntry",
        };

        var result = role == "sequencer"
            ? await StartSequencerCommand.RunAsync(StartArgs(extra), runner)
            : await StartBatcherCommand.RunAsync(BatcherArgs(extra), runner);

        // start-batcher rejects committee sync on its own terms, and the seeded layout's network
        // is 123456789 so --expected-network 0 mismatches first for both roles. Neither may fail
        // with the option-validation code, and neither may launch a child.
        Assert.AreNotEqual(OptionRejectedExitCode, result, "signer/broadcast options must be accepted");
        Assert.AreNotEqual(0, result);
        Assert.IsNull(runner.Spec);
    }

    [TestMethod]
    [DataRow("Multisig", 3)]
    [DataRow("Optimistic", 3)]
    [DataRow("None", 3)]
    [DataRow("Zk", 0)]
    public async Task StartProver_DryRun_RequiresSp1WhenProofTypeIsConfigured(string proof, int expected)
    {
        SeedOperatorLayout();
        var path = Path.Combine(_tempDir, "chain.config.json");
        var config = JsonNode.Parse(File.ReadAllText(path))!;
        config["securityLevel"] = proof == "Multisig" ? "Sidechain" : "Optimistic";
        config["proofType"] = proof;
        File.WriteAllText(path, config.ToJsonString());
        var result = await StartProverCommand.RunAsync(
            ["--chain-id", "1099", "--output", _tempDir, "--prover", _prover, "--dry-run"]);
        Assert.AreEqual(expected, result);
    }

    [TestMethod]
    public async Task StartProver_DryRun_UsesDurableQueueDirectories()
    {
        SeedOperatorLayout();

        var result = await StartProverCommand.RunAsync(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--prover", _prover,
            "--dry-run",
        ]);

        Assert.AreEqual(0, result);
    }

    [TestMethod]
    public async Task StartProver_RejectsFixedQueueOverrideAfterSeparator()
    {
        SeedOperatorLayout();

        var result = await StartProverCommand.RunAsync(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--prover", _prover,
            "--dry-run",
            "--", "--watch=/tmp/untrusted",
        ]);

        Assert.AreEqual(7, result);
    }

    [TestMethod]
    public async Task StartProver_RejectsSharedWatchAndArchiveDirectory()
    {
        SeedOperatorLayout();
        var watch = Path.Combine(_tempDir, "prover", "inbox");

        var result = await StartProverCommand.RunAsync(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--prover", _prover,
            "--watch", watch,
            "--archive", watch,
            "--dry-run",
        ]);

        Assert.AreEqual(4, result);
    }

    [TestMethod]
    public async Task StartProver_AcceptsBoundedPollInterval()
    {
        SeedOperatorLayout();

        var result = await StartProverCommand.RunAsync(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--prover", _prover,
            "--dry-run",
            "--", "--poll-secs", "5",
        ]);

        Assert.AreEqual(0, result);
    }

    [TestMethod]
    public async Task StartProver_OmitsProveTimeoutUnlessRequested()
    {
        // The daemon's default is in-process proving with no deadline, so the supervisor must not
        // invent a deadline. Pin the absence, not just the presence case below.
        SeedOperatorLayout();
        var runner = new CapturingRunner(0);

        var result = await StartProverCommand.RunAsync(
            ["--chain-id", "1099", "--output", _tempDir, "--prover", _prover],
            runner);

        Assert.AreEqual(0, result);
        CollectionAssert.DoesNotContain(runner.Spec!.Arguments.ToArray(), "--prove-timeout-secs");
    }

    [TestMethod]
    public async Task StartProver_ForwardsDirectProveTimeoutToDaemon()
    {
        // `start-prover --help` advertises --poll-secs and --prove-timeout-secs as direct
        // options. Before this was wired, the direct form was read by nothing and silently
        // dropped, so an operator armed no watchdog and got no diagnostic.
        SeedOperatorLayout();
        var runner = new CapturingRunner(0);

        var result = await StartProverCommand.RunAsync(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--prover", _prover,
            "--prove-timeout-secs", "1800",
        ], runner);

        Assert.AreEqual(0, result);
        var arguments = runner.Spec!.Arguments.ToArray();
        var index = Array.IndexOf(arguments, "--prove-timeout-secs");
        Assert.IsTrue(index >= 0, $"--prove-timeout-secs must reach the daemon: {string.Join(' ', arguments)}");
        Assert.AreEqual("1800", arguments[index + 1]);
        Assert.IsTrue(
            Array.IndexOf(arguments, "daemon") < index,
            "forwarded prover options must follow the daemon subcommand");
    }

    [TestMethod]
    public async Task StartProver_ForwardsDirectPollAndForwardedProveTimeout()
    {
        SeedOperatorLayout();
        var runner = new CapturingRunner(0);

        var result = await StartProverCommand.RunAsync(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--prover", _prover,
            "--poll-secs", "5",
            "--", "--prove-timeout-secs", "900",
        ], runner);

        Assert.AreEqual(0, result);
        var arguments = runner.Spec!.Arguments.ToArray();
        Assert.AreEqual("5", arguments[Array.IndexOf(arguments, "--poll-secs") + 1]);
        Assert.AreEqual("900", arguments[Array.IndexOf(arguments, "--prove-timeout-secs") + 1]);
    }

    [TestMethod]
    public async Task StartProver_AcceptsExplicitUnboundedProveTimeout()
    {
        // 0 is the daemon's own default and must stay expressible so an operator can state the
        // unbounded choice deliberately rather than by omitting the flag.
        SeedOperatorLayout();
        var runner = new CapturingRunner(0);

        var result = await StartProverCommand.RunAsync(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--prover", _prover,
            "--prove-timeout-secs", "0",
        ], runner);

        Assert.AreEqual(0, result);
        var arguments = runner.Spec!.Arguments.ToArray();
        Assert.AreEqual("0", arguments[Array.IndexOf(arguments, "--prove-timeout-secs") + 1]);
    }

    [TestMethod]
    [DataRow("86401")]
    [DataRow("-1")]
    [DataRow("not-a-number")]
    public async Task StartProver_RejectsOutOfRangeProveTimeout(string value)
    {
        SeedOperatorLayout();

        var result = await StartProverCommand.RunAsync(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--prover", _prover,
            "--dry-run",
            "--prove-timeout-secs", value,
        ]);

        Assert.AreEqual(7, result);
    }

    [TestMethod]
    public async Task StartProver_RejectsProveTimeoutGivenInBothForms()
    {
        SeedOperatorLayout();

        var result = await StartProverCommand.RunAsync(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--prover", _prover,
            "--dry-run",
            "--prove-timeout-secs", "1800",
            "--", "--prove-timeout-secs", "900",
        ]);

        Assert.AreEqual(7, result);
    }

    [TestMethod]
    [DataRow("--max-queue-bytes", "1")]
    [DataRow("--gateway-sidecars", "/tmp/untrusted")]
    [DataRow("--poll-secsx", "5")]
    public async Task StartProver_RejectsUnadvertisedDirectOption(string name, string value)
    {
        // An unrecognised option used to be silently ignored, so a typo produced a daemon running
        // with defaults and no error. These are real daemon flags that this supervisor
        // deliberately does not expose, because it owns the queue and archive paths itself.
        SeedOperatorLayout();

        var result = await StartProverCommand.RunAsync(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--prover", _prover,
            "--dry-run",
            name, value,
        ]);

        Assert.AreEqual(7, result);
    }

    [TestMethod]
    public async Task StartProver_RejectsDirectOptionWithoutValue()
    {
        SeedOperatorLayout();

        var result = await StartProverCommand.RunAsync(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--prover", _prover,
            "--dry-run",
            "--poll-secs",
        ]);

        Assert.AreEqual(7, result);
    }

    [TestMethod]
    public async Task StartProver_RejectsDuplicateDirectOption()
    {
        SeedOperatorLayout();

        var result = await StartProverCommand.RunAsync(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--prover", _prover,
            "--dry-run",
            "--poll-secs", "5",
            "--poll-secs", "7",
        ]);

        Assert.AreEqual(7, result);
    }

    [TestMethod]
    public async Task StartSequencer_PropagatesExitCodeAndUsesArgumentList()
    {
        SeedOperatorLayout();
        var runner = new CapturingRunner(37);

        var result = await StartSequencerCommand.RunAsync(
            StartArgs("--", "--verbose", "Debug"),
            runner);

        Assert.AreEqual(37, result);
        Assert.IsNotNull(runner.Spec);
        CollectionAssert.Contains(runner.Spec.Arguments.ToArray(), "--verbose");
        CollectionAssert.Contains(runner.Spec.Arguments.ToArray(), "Debug");
        CollectionAssert.DoesNotContain(runner.Spec.Arguments.ToArray(), "--config");
        CollectionAssert.DoesNotContain(runner.Spec.Arguments.ToArray(), "--db-path");
    }

    [TestMethod]
    public void StartSequencer_OptionParsingStopsAtForwardSeparator()
    {
        Assert.IsFalse(ArgUtil.HasFlag(["--", "--dry-run"], "--dry-run"));
        Assert.AreEqual("fallback", ArgUtil.Get(["--", "--rpc", "attacker"], "--rpc", "fallback"));
    }

    [TestMethod]
    public async Task StartSequencer_SyncOnlyDryRunBuildsGovernanceTransaction()
    {
        SeedOperatorLayout();
        var originalOutput = Console.Out;
        try
        {
            var output = new StringWriter();
            Console.SetOut(output);

            var result = await StartSequencerCommand.RunAsync(
            [
                "--chain-id", "1099",
                "--output", _tempDir,
                "--sync-only",
                "--dry-run",
            ]);

            Assert.AreEqual(0, result);
            StringAssert.Contains(output.ToString(), "Committee update script: 0x");
        }
        finally
        {
            Console.SetOut(originalOutput);
        }
    }

    [TestMethod]
    public async Task StartSequencer_RejectsInvalidCommitteeActivationTimeoutBeforeSync()
    {
        SeedOperatorLayout();

        var result = await StartSequencerCommand.RunAsync(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--sync-only",
            "--dry-run",
            "--committee-activation-timeout-seconds", "0",
        ]);

        Assert.AreEqual(7, result);
    }

    [TestMethod]
    public async Task StartSequencer_RequiresExplicitBroadcastForCommitteeSync()
    {
        SeedOperatorLayout();

        var result = await StartSequencerCommand.RunAsync(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--sync-only",
        ]);

        Assert.AreEqual(7, result);
    }

    [TestMethod]
    public async Task StartSequencer_RejectsNetworkMismatch()
    {
        SeedOperatorLayout();

        var result = await StartSequencerCommand.RunAsync(StartArgs(
            "--expected-network", "999",
            "--dry-run"));

        Assert.AreEqual(4, result);
    }

    [TestMethod]
    public async Task StartSequencer_RotatedCommitteeRequiresMatchingFinalizedNativeState()
    {
        SeedOperatorLayout();
        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), $$"""
            {
              "chainId": 1099,
              "sequencerModel": "DbftCommittee",
              "milestonePerBlockMs": 5000,
              "validators": ["{{RotatedValidator}}"]
            }
            """);
        WriteTestWallet(
            Path.Combine(_tempDir, "node", "validator.json"),
            AlternatePrivateKey);
        var matchingReader = new FixedCommitteeReader(RotatedValidator);

        var matchingResult = await StartSequencerCommand.RunAsync(
            StartArgs("--rpc", "https://l2.invalid", "--dry-run"),
            committeeReader: matchingReader);
        var mismatchingResult = await StartSequencerCommand.RunAsync(
            StartArgs("--rpc", "https://l2.invalid", "--dry-run"),
            committeeReader: new FixedCommitteeReader(Validator));

        Assert.AreEqual(0, matchingResult);
        Assert.AreEqual(4, mismatchingResult);
    }

    [TestMethod]
    public async Task StartSequencer_RejectsMissingDbftPlugin()
    {
        SeedOperatorLayout();
        File.Delete(Path.Combine(_tempDir, "node", "Plugins", "DBFTPlugin", "DBFTPlugin.dll"));

        var result = await StartSequencerCommand.RunAsync(StartArgs("--dry-run"));

        Assert.AreEqual(6, result);
    }

    [TestMethod]
    public async Task StartSequencer_RejectsDisabledWalletAutoUnlock()
    {
        SeedOperatorLayout();
        var configPath = Path.Combine(_tempDir, "node", "config.json");
        File.WriteAllText(
            configPath,
            File.ReadAllText(configPath).Replace("\"IsActive\": true", "\"IsActive\": false", StringComparison.Ordinal));

        var result = await StartSequencerCommand.RunAsync(StartArgs("--dry-run"));

        Assert.AreEqual(4, result);
    }

    [TestMethod]
    public async Task StartSequencer_RejectsMalformedWallet()
    {
        SeedOperatorLayout();
        File.WriteAllText(Path.Combine(_tempDir, "node", "validator.json"), "{}");

        var result = await StartSequencerCommand.RunAsync(StartArgs("--dry-run"));

        Assert.AreEqual(4, result);
    }

    [TestMethod]
    public async Task StartSequencer_RejectsIncorrectWalletPassword()
    {
        SeedOperatorLayout();
        var configPath = Path.Combine(_tempDir, "node", "config.json");
        File.WriteAllText(
            configPath,
            File.ReadAllText(configPath).Replace("test-only", "incorrect", StringComparison.Ordinal));

        var result = await StartSequencerCommand.RunAsync(StartArgs("--dry-run"));

        Assert.AreEqual(4, result);
    }

    [TestMethod]
    public async Task StartSequencer_RejectsUnsupportedWalletFormat()
    {
        SeedOperatorLayout();
        var nodeDirectory = Path.Combine(_tempDir, "node");
        File.Copy(
            Path.Combine(nodeDirectory, "validator.json"),
            Path.Combine(nodeDirectory, "validator.hsm"));
        var configPath = Path.Combine(nodeDirectory, "config.json");
        File.WriteAllText(
            configPath,
            File.ReadAllText(configPath).Replace("validator.json", "validator.hsm", StringComparison.Ordinal));

        var result = await StartSequencerCommand.RunAsync(StartArgs("--dry-run"));

        Assert.AreEqual(4, result);
    }

    [TestMethod]
    public async Task StartSequencer_RejectsWalletWithoutCommitteeKey()
    {
        SeedOperatorLayout();
        WriteTestWallet(
            Path.Combine(_tempDir, "node", "validator.json"),
            AlternatePrivateKey);

        var result = await StartSequencerCommand.RunAsync(StartArgs("--dry-run"));

        Assert.AreEqual(4, result);
    }

    [TestMethod]
    public async Task StartSequencer_RejectsCommitteeAccountWhoseEncryptedKeyDoesNotMatch()
    {
        SeedOperatorLayout();
        WriteWalletWithMismatchedCommitteeKey(
            Path.Combine(_tempDir, "node", "validator.json"));

        var result = await StartSequencerCommand.RunAsync(StartArgs("--dry-run"));

        Assert.AreEqual(4, result);
    }

    [TestMethod]
    public async Task StartSequencer_RejectsDisabledDbftAutoStart()
    {
        SeedOperatorLayout();
        File.WriteAllText(
            Path.Combine(_tempDir, "node", "Plugins", "DBFTPlugin", "DBFTPlugin.json"),
            "{\"PluginConfiguration\":{\"AutoStart\":false}}");

        var result = await StartSequencerCommand.RunAsync(StartArgs("--dry-run"));

        Assert.AreEqual(6, result);
    }

    [TestMethod]
    public async Task StartBatcher_RejectsMismatchedPluginChainId()
    {
        SeedOperatorLayout();
        File.WriteAllText(
            Path.Combine(_tempDir, "batcher-node", "Plugins", "Neo.Plugins.L2Batch", "config.json"),
            "{\"PluginConfiguration\":{\"ChainId\":1100}}");

        var result = await StartBatcherCommand.RunAsync(BatcherArgs("--dry-run"));

        Assert.AreEqual(6, result);
    }

    [TestMethod]
    public async Task StartBatcher_RejectsSharedSequencerStorage()
    {
        SeedOperatorLayout();
        var configPath = Path.Combine(_tempDir, "batcher-node", "config.json");
        File.WriteAllText(
            configPath,
            File.ReadAllText(configPath).Replace("batcher-data", "data", StringComparison.Ordinal));

        var result = await StartBatcherCommand.RunAsync(BatcherArgs("--dry-run"));

        Assert.AreEqual(4, result);
    }

    [TestMethod]
    public async Task StartSequencer_RejectsUnsafeForwardedOptions()
    {
        SeedOperatorLayout();

        var result = await StartSequencerCommand.RunAsync(StartArgs(
            "--dry-run",
            "--",
            "--background"));

        Assert.AreEqual(7, result);
    }

    [TestMethod]
    public async Task SystemRunner_DoesNotInterpretShellMetacharacters()
    {
        if (!File.Exists("/bin/echo")) return;
        Directory.CreateDirectory(_tempDir);
        var marker = Path.Combine(_tempDir, "injected");
        var spec = new OperatorProcessSpec(
            "/bin/echo",
            new[] { $";touch {marker}" },
            _tempDir,
            TimeSpan.FromSeconds(1));

        var result = await new SystemOperatorProcessRunner().RunAsync(spec, CancellationToken.None);

        Assert.AreEqual(0, result);
        Assert.IsFalse(File.Exists(marker));
    }

    [TestMethod]
    public async Task SystemRunner_CancellationTerminatesChildAndReturns130()
    {
        if (!File.Exists("/bin/sleep")) return;
        Directory.CreateDirectory(_tempDir);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var spec = new OperatorProcessSpec(
            "/bin/sleep",
            new[] { "30" },
            _tempDir,
            TimeSpan.FromSeconds(1));

        var result = await new SystemOperatorProcessRunner().RunAsync(spec, cancellation.Token);

        Assert.AreEqual(130, result);
    }

    [TestMethod]
    public void Preflight_NonNumericChainId_ExitsOne()
    {
        var result = StartSequencerCommand.Run(
        [
            "--chain-id", "not-a-number",
            "--output", _tempDir,
        ]);

        Assert.AreEqual(1, result);
    }

    [TestMethod]
    public void Preflight_ChainIdZero_ExitsOne()
    {
        var result = StartSequencerCommand.Run(
        [
            "--chain-id", "0",
            "--output", _tempDir,
        ]);

        Assert.AreEqual(1, result);
    }

    [TestMethod]
    public void Preflight_MissingChainDir_ExitsTwo()
    {
        var result = StartSequencerCommand.Run(
        [
            "--chain-id", "1099",
            "--output", Path.Combine(_tempDir, "missing"),
        ]);

        Assert.AreEqual(2, result);
    }

    [TestMethod]
    public void Preflight_MissingChainConfig_ExitsThree()
    {
        Directory.CreateDirectory(_tempDir);

        var result = StartSequencerCommand.Run(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
        ]);

        Assert.AreEqual(3, result);
    }

    [TestMethod]
    public async Task Preflight_AcceptsPathAndOutputTakesPrecedence()
    {
        SeedOperatorLayout();

        var result = await StartSequencerCommand.RunAsync(
        [
            "--chain-id", "1099",
            "--output", _tempDir,
            "--path", Path.Combine(_tempDir, "bogus"),
            "--neo-cli", _neoCli,
            "--dry-run",
        ]);

        Assert.AreEqual(0, result);
    }

    private string[] StartArgs(params string[] extra)
    {
        return new[]
        {
            "--chain-id", "1099",
            "--output", _tempDir,
            "--neo-cli", _neoCli,
        }.Concat(extra).ToArray();
    }

    private void SeedOperatorLayout()
    {
        Directory.CreateDirectory(_tempDir);
        Directory.CreateDirectory(Path.Combine(_tempDir, "data"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "batcher-data"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "node", "Plugins", "DBFTPlugin"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "node", "Plugins", "Neo.Plugins.L2Batch"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "batcher-node", "Plugins", "Neo.Plugins.L2Batch"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "prover", "inbox"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "prover", "archive"));

        File.WriteAllText(Path.Combine(_tempDir, "chain.config.json"), $$"""
            {
              "chainId": 1099,
              "sequencerModel": "DbftCommittee",
              "milestonePerBlockMs": 5000,
              "validators": ["{{Validator}}"]
            }
            """);
        File.WriteAllText(Path.Combine(_tempDir, "node", "config.json"), $$"""
            {
              "ApplicationConfiguration": {
                "Storage": { "Path": {{System.Text.Json.JsonSerializer.Serialize(Path.Combine(_tempDir, "data"))}} },
                "UnlockWallet": {
                  "Path": "validator.json",
                  "Password": "test-only",
                  "IsActive": true
                }
              },
              "ProtocolConfiguration": {
                "Network": 123456789,
                "MillisecondsPerBlock": 5000,
                "ValidatorsCount": 1,
                "StandbyCommittee": ["{{Validator}}"]
              }
            }
            """);
        File.WriteAllText(Path.Combine(_tempDir, "batcher-node", "config.json"), $$"""
            {
              "ApplicationConfiguration": {
                "Storage": { "Path": {{System.Text.Json.JsonSerializer.Serialize(Path.Combine(_tempDir, "batcher-data"))}} }
              },
              "ProtocolConfiguration": {
                "Network": 123456789,
                "MillisecondsPerBlock": 5000,
                "ValidatorsCount": 1,
                "StandbyCommittee": ["{{Validator}}"]
              }
            }
            """);

        _neoCli = Path.Combine(_tempDir, "node", "Neo.CLI.dll");
        _batcherNeoCli = Path.Combine(_tempDir, "batcher-node", "Neo.CLI.dll");
        _prover = Path.Combine(_tempDir, "prover", "prove-batch.dll");
        File.WriteAllBytes(_neoCli, [0]);
        File.WriteAllBytes(_batcherNeoCli, [0]);
        File.WriteAllBytes(_prover, [0]);
        WriteTestWallet(Path.Combine(_tempDir, "node", "validator.json"), ValidatorPrivateKey);
        File.WriteAllBytes(Path.Combine(_tempDir, "node", "Plugins", "DBFTPlugin", "DBFTPlugin.dll"), [0]);
        File.WriteAllText(Path.Combine(_tempDir, "node", "Plugins", "DBFTPlugin", "DBFTPlugin.json"),
            "{\"PluginConfiguration\":{\"AutoStart\":true}}");
        File.WriteAllBytes(Path.Combine(_tempDir, "node", "Plugins", "Neo.Plugins.L2Batch", "Neo.Plugins.L2Batch.dll"), [0]);
        File.WriteAllText(Path.Combine(_tempDir, "node", "Plugins", "Neo.Plugins.L2Batch", "config.json"),
            "{\"PluginConfiguration\":{\"ChainId\":1099}}");
        File.WriteAllBytes(Path.Combine(_tempDir, "batcher-node", "Plugins", "Neo.Plugins.L2Batch", "Neo.Plugins.L2Batch.dll"), [0]);
        File.WriteAllText(Path.Combine(_tempDir, "batcher-node", "Plugins", "Neo.Plugins.L2Batch", "config.json"),
            "{\"PluginConfiguration\":{\"ChainId\":1099}}");
    }

    private static void WriteTestWallet(string path, string privateKey)
    {
        File.WriteAllText(
            path,
            """
            {"name":"validator","version":"1.0","scrypt":{"n":2,"r":1,"p":1},"accounts":[],"extra":null}
            """);
        var wallet = new NEP6Wallet(path, "test-only", ProtocolSettings.Default);
        wallet.CreateAccount(Convert.FromHexString(privateKey));
        wallet.Save();
    }

    private static void WriteWalletWithMismatchedCommitteeKey(string path)
    {
        File.WriteAllText(
            path,
            """
            {"name":"validator","version":"1.0","scrypt":{"n":2,"r":1,"p":1},"accounts":[],"extra":null}
            """);
        var wallet = new NEP6Wallet(path, "test-only", ProtocolSettings.Default);
        var unrelated = wallet.CreateAccount(Convert.FromHexString(AlternatePrivateKey));
        var validator = wallet.CreateAccount(Convert.FromHexString(ValidatorPrivateKey));
        var replacement = wallet.CreateAccount(Convert.FromHexString(CorruptReplacementPrivateKey));
        wallet.Save();

        var document = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var accounts = document["accounts"]!.AsArray();
        var validatorJson = accounts
            .Select(node => node!.AsObject())
            .Single(account => account["address"]!.GetValue<string>() == validator.Address);
        var replacementJson = accounts
            .Select(node => node!.AsObject())
            .Single(account => account["address"]!.GetValue<string>() == replacement.Address);
        validatorJson["key"] = replacementJson["key"]!.GetValue<string>();
        accounts.Remove(replacementJson);
        Assert.IsTrue(accounts.Any(node =>
            node!.AsObject()["address"]!.GetValue<string>() == unrelated.Address));
        File.WriteAllText(path, document.ToJsonString());
    }

    private string[] BatcherArgs(params string[] extra)
    {
        return new[]
        {
            "--chain-id", "1099",
            "--output", _tempDir,
            "--neo-cli", _batcherNeoCli,
            "--node-config", Path.Combine(_tempDir, "batcher-node", "config.json"),
        }.Concat(extra).ToArray();
    }

    private sealed class CapturingRunner(int exitCode) : IOperatorProcessRunner
    {
        public OperatorProcessSpec? Spec { get; private set; }

        public Task<int> RunAsync(OperatorProcessSpec spec, CancellationToken cancellationToken)
        {
            Spec = spec;
            return Task.FromResult(exitCode);
        }
    }

    private sealed class FixedCommitteeReader(string validator) : INativeSequencerCommitteeReader
    {
        public Task<IReadOnlyList<Neo.Cryptography.ECC.ECPoint>> ReadAsync(
            string rpcEndpoint,
            int expectedCount,
            CancellationToken cancellationToken)
        {
            IReadOnlyList<Neo.Cryptography.ECC.ECPoint> result =
            [
                Neo.Cryptography.ECC.ECPoint.Parse(
                    validator,
                    Neo.Cryptography.ECC.ECCurve.Secp256r1)
            ];
            return Task.FromResult(result);
        }
    }
}
