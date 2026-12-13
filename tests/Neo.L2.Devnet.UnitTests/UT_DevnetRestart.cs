using Neo.L2.Persistence;
using Neo.Plugins.L2Rpc;
using Runner = Neo.L2.Devnet.Program;

namespace Neo.L2.Devnet.UnitTests;

[TestClass]
[DoNotParallelize]
public sealed class UT_DevnetRestart
{
    private string _root = null!;

    [TestInitialize]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("neo-devnet-restart-").FullName;

    [TestCleanup]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    private string Data => Path.Combine(_root, "data");

    private Task<int> Run(string count, string mode = "reference") =>
        Runner.Main(["--data-dir", Data, count, $"--executor={mode}"]);

    private RocksDbKeyValueStore Open(string name) => new(Path.Combine(Data, name));

    private InMemoryL2RpcStore OpenRpc() =>
        new(1001, SecurityLevel.Optimistic, Open("rpc-proofs"), ownsProofs: true);

    [TestMethod]
    [DataRow("reference")]
    [DataRow("counter")]
    [DataRow("neovm")]
    public async Task Restart_AppendsContiguousBlocksAndMatchesUninterruptedRun(string mode)
    {
        Assert.AreEqual(0, await Run("2", mode));
        Assert.AreEqual(0, await Run("0", mode));
        Assert.AreEqual(0, await Run("1", mode));

        using var rpc = OpenRpc();
        Assert.AreEqual(3UL, rpc.GetLatestBatchNumber());
        for (ulong number = 1; number <= 3; number++)
        {
            var batch = rpc.GetBatch(number)!;
            Assert.AreEqual(number, batch.FirstBlock);
            Assert.AreEqual(number, batch.LastBlock);
            Assert.AreEqual(BatchStatus.Finalized, rpc.GetBatchStatus(number));
            Assert.AreEqual(new DepositStatus(0, number, true, number), rpc.GetL1DepositStatus(0, number));
            Assert.AreEqual(number == 1 ? UInt256.Zero : rpc.GetBatch(number - 1)!.PostStateRoot, batch.PreStateRoot);
        }
        string other = Path.Combine(_root, "uninterrupted");
        Assert.AreEqual(0, await Runner.Main(["3", "--data-dir", other, "--executor", mode]));
        using var expected = new InMemoryL2RpcStore(1001, SecurityLevel.Optimistic,
            new RocksDbKeyValueStore(Path.Combine(other, "rpc-proofs")), ownsProofs: true);
        Assert.AreEqual(expected.GetBatch(3)!.PublicInputHash, rpc.GetBatch(3)!.PublicInputHash);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Restart_RecoversPendingBatchOnEitherSideOfStateCommit(bool stateCommitted)
    {
        Assert.AreEqual(0, await Run("1", "counter"));
        // Simulate interruption between durable pending publication and RPC finalization.
        using (var backing = Open("rpc-proofs"))
        {
            var (key, value) = backing.EnumeratePrefix(new byte[] { 0x03 }).Single();
            value[0] = (byte)BatchStatus.Pending;
            backing.Put(key, value);
            backing.Delete(backing.EnumeratePrefix([0x01]).Single().Key);
            backing.Delete(backing.EnumeratePrefix(new byte[] { 0x04 }).Single().Key);
        }
        if (!stateCommitted)
        {
            using var state = Open("state");
            state.ReplaceAll([]);
        }
        Assert.AreEqual(1, await Run("0", "counter"));
        if (!stateCommitted)
        {
            Assert.AreEqual(1, await Run("1", "reference"));
            using var state = Open("state");
            Assert.AreEqual(0L, state.Count);
        }
        Assert.AreEqual(0, await Run("1", "counter"));
        Assert.AreEqual(0, await Run("0", "counter"));
        using var rpc = OpenRpc();
        Assert.AreEqual(stateCommitted ? 2UL : 1UL, rpc.GetLatestBatchNumber());
        Assert.IsNotNull(rpc.GetWithdrawalProof(rpc.GetBatch(1)!.WithdrawalRoot));
        Assert.AreEqual(stateCommitted ? 2L : 1L, rpc.CountWithdrawalProofs());
        Assert.AreEqual(BatchStatus.Finalized, rpc.GetBatchStatus(1));
        Assert.AreEqual(new DepositStatus(0, 1, true, 1), rpc.GetL1DepositStatus(0, 1));
    }

    [TestMethod]
    [DataRow("state")]
    [DataRow("sequencer")]
    [DataRow("rpc-proofs")]
    [DataRow("da")]
    public async Task Restart_MissingStoreIsNotRecreated(string directory)
    {
        Assert.AreEqual(1, await Run("0"));
        Assert.IsFalse(Directory.Exists(Data));
        Assert.AreEqual(0, await Run("1"));
        var path = Path.Combine(Data, directory);
        Directory.Move(path, Path.Combine(_root, "saved"));
        Assert.AreEqual(1, await Run("0"));
        Assert.AreEqual(1, await Run("1"));
        Assert.IsFalse(Directory.Exists(path));
    }

    [TestMethod]
    public async Task Verify_UsesSavedHeadWithoutBootstrappingAnotherExecutor()
    {
        Assert.AreEqual(0, await Run("1"));
        Assert.AreEqual(0, await Run("0", "neovm"));
        Assert.IsFalse(Directory.Exists(Path.Combine(Data, "neovm-state")));
    }

    [TestMethod]
    public async Task Verify_RequiresSavedDataAndLeavesFilesIntact()
    {
        Assert.AreEqual(1, await Runner.Main(["0"]));
        Assert.AreEqual(0, await Run("2", "neovm"));
        var files = Directory.GetFiles(Data, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, path => (File.GetLastWriteTimeUtc(path), File.ReadAllBytes(path)));
        Assert.AreEqual(0, await Run("0"));
        Assert.AreEqual(files.Count, Directory.GetFiles(Data, "*", SearchOption.AllDirectories).Length);
        foreach (var (path, (timestamp, bytes)) in files)
        {
            Assert.AreEqual(timestamp, File.GetLastWriteTimeUtc(path), path);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path), path);
        }
    }

    [TestMethod]
    [DataRow("reference", "counter")]
    [DataRow("counter", "neovm")]
    [DataRow("neovm", "reference")]
    public async Task Restart_RejectsExecutorChange(string original, string other)
    {
        Assert.AreEqual(0, await Run("1", original));
        Assert.AreEqual(1, await Run("1", other));
        Assert.AreEqual(original == "neovm", Directory.Exists(Path.Combine(Data, "neovm-state")));
        using var rpc = OpenRpc();
        Assert.AreEqual(1UL, rpc.GetLatestBatchNumber());
    }

    [TestMethod]
    [DataRow("NeoFS", true, "Local", "LocalPersistence")]
    [DataRow("NeoFS", false, "NeoFS", "SemanticSimulation")]
    [DataRow("Local", false, "Local", "LocalPersistence")]
    [DataRow("L1", false, "NeoFS", "SemanticSimulation")]
    public async Task Preview_ShowsConfiguredLabelAndActualDaStorage(
        string configured, bool persistent, string mode, string kind)
    {
        var config = Path.Combine(_root, "chain.config.json");
        File.WriteAllText(config, $$"""{"daMode":"{{configured}}"}""");
        var arguments = new List<string> { "1", "--config", config };
        if (persistent) arguments.AddRange(["--data-dir", Data]);
        var original = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            Assert.AreEqual(0, await Runner.Main(arguments.ToArray()));
            var text = output.ToString();
            var label = text.Split('\n').Single(line => line.Contains("[configured preview] getsecuritylabel:"));
            StringAssert.Contains(label, $"daMode={configured}");
            var storage = persistent ? "RocksDB" : "memory";
            var runtime = $"devnet DA: mode={mode} receiptKind={kind} storage={storage}";
            StringAssert.Contains(text, runtime);
            if (persistent)
            {
                output.GetStringBuilder().Clear();
                arguments[0] = "0";
                Assert.AreEqual(0, await Runner.Main(arguments.ToArray()));
                StringAssert.Contains(output.ToString(), runtime);
            }
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    [TestMethod]
    public async Task Restart_BindsEffectiveLabelsAcrossConfigFiles()
    {
        var first = Path.Combine(_root, "first.json");
        var second = Path.Combine(_root, "other.json");
        File.WriteAllText(first, """{"daMode":"L1","gatewayEnabled":true}""");
        File.WriteAllText(second, """{"chainId":1001,"gatewayEnabled":true,"daMode":"L1"}""");
        Assert.AreEqual(0, await Runner.Main(["1", "--data-dir", Data, "--config", first]));
        Assert.AreEqual(1, await Run("0"));
        Assert.AreEqual(1, await Run("1"));
        Assert.AreEqual(0, await Runner.Main(["1", "--data-dir", Data, "--config", second]));
        using var rpc = OpenRpc();
        Assert.AreEqual(2UL, rpc.GetLatestBatchNumber());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Restart_RejectsMissingOrAlteredNativeStateBeforeFinalizing(bool missing)
    {
        Assert.AreEqual(0, await Run("1", "neovm"));
        using (var backing = Open("rpc-proofs"))
        {
            var (key, value) = backing.EnumeratePrefix([0x03]).Single();
            value[0] = (byte)BatchStatus.Pending;
            backing.Put(key, value);
            backing.Delete(backing.EnumeratePrefix([0x01]).Single().Key);
            backing.Delete(backing.EnumeratePrefix([0x04]).Single().Key);
        }
        var path = Path.Combine(Data, "neovm-state");
        if (missing)
            Directory.Move(path, Path.Combine(_root, "saved"));
        else
        {
            using var store = Open("neovm-state");
            store.Put("unexpected"u8, "value"u8);
        }
        Assert.AreEqual(1, await Run("0"));
        Assert.AreEqual(1, await Run("1", "neovm"));
        Assert.AreEqual(!missing, Directory.Exists(path));
        using var rpc = OpenRpc();
        Assert.AreEqual(BatchStatus.Pending, rpc.GetBatchStatus(1));
        Assert.IsNull(rpc.GetL1DepositStatus(0, 1));
    }

    [TestMethod]
    [DataRow("batch")]
    [DataRow("deposit")]
    [DataRow("proof")]
    [DataRow("da")]
    public async Task Restart_ChecksHistoryBeyondPredecessor(string damaged)
    {
        Assert.AreEqual(0, await Run("3"));
        if (damaged == "da")
        {
            using var rpc = OpenRpc();
            using var store = Open("da");
            Assert.IsTrue(store.Delete(rpc.GetBatch(1)!.DACommitment.GetSpan()));
        }
        else
        {
            using var backing = Open("rpc-proofs");
            var (key, value) = backing.EnumeratePrefix(damaged == "deposit" ? [0x04] : [0x03]).First();
            if (damaged == "proof")
            {
                value[^1] ^= 1;
                backing.Put(key, value);
            }
            else Assert.IsTrue(backing.Delete(key));
        }
        Assert.AreEqual(1, await Run("0"));
        Assert.AreEqual(1, await Run("1"));
        using var saved = OpenRpc();
        Assert.AreEqual(3UL, saved.GetLatestBatchNumber());
    }

    [TestMethod]
    [DataRow("counter")]
    [DataRow("neovm")]
    public async Task Restart_MigratesLegacyProfileOnlyOnCompatibleAppend(string mode)
    {
        Assert.AreEqual(0, await Run("1", mode));
        using (var store = Open("rpc-proofs"))
            Assert.IsTrue(store.Delete(Runner.ProfileKey));
        Assert.AreEqual(0, await Run("0"));
        Assert.AreEqual(1, await Run("1"));
        using (var store = Open("rpc-proofs"))
            Assert.IsFalse(store.Contains(Runner.ProfileKey));
        Assert.AreEqual(0, await Run("1", mode));
        using (var store = Open("rpc-proofs"))
            Assert.IsTrue(store.Contains(Runner.ProfileKey));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Restart_RejectsOrphanedDeposits(bool withHead)
    {
        Assert.AreEqual(0, await Run("1"));
        using (var rpc = OpenRpc())
            rpc.RecordDeposit(new DepositStatus(0, 2, true, 2));
        if (!withHead)
        {
            using var backing = Open("rpc-proofs");
            backing.Delete(backing.EnumeratePrefix([0x03]).Single().Key);
            using var state = Open("state");
            state.ReplaceAll([]);
        }

        Assert.AreEqual(1, await Run("0"));
        Assert.AreEqual(1, await Run("1"));
        using var restored = OpenRpc();
        Assert.AreEqual(withHead ? 1UL : (ulong?)null, restored.GetLatestBatchNumber());
    }

    [TestMethod]
    public async Task Restart_RejectsIncompleteSavedProfile()
    {
        Assert.AreEqual(0, await Run("1"));
        using (var store = Open("rpc-proofs"))
            store.Put(Runner.ProfileKey, "{}"u8);
        Assert.AreEqual(1, await Run("0"));
        Assert.AreEqual(1, await Run("1"));
        using var rpc = OpenRpc();
        Assert.AreEqual(1UL, rpc.GetLatestBatchNumber());
    }

    [TestMethod]
    public async Task Metrics_ChecksAuditedHeadOverHttpAfterRestart()
    {
        Assert.AreEqual(0, await Run("2"));
        Assert.AreEqual(0, await Runner.Main(["1", "--data-dir", Data, "--metrics-port", "0"]));
        using var rpc = OpenRpc();
        Assert.AreEqual(3UL, rpc.GetLatestBatchNumber());
        Assert.AreEqual(BatchStatus.Finalized, rpc.GetBatchStatus(3));
    }

    [TestMethod]
    public async Task Counter_ChoosesAnotherDestinationForChain1002()
    {
        var config = Path.Combine(_root, "chain.config.json");
        File.WriteAllText(config, """{"chainId":1002}""");
        Assert.AreEqual(0, await Runner.Main(["1", "--config", config, "--executor", "counter"]));
    }

    [TestMethod]
    [DataRow("state")]
    [DataRow("sequencer")]
    [DataRow("da")]
    public async Task Restart_InconsistentStorageStopsBeforeAppending(string directory)
    {
        Assert.AreEqual(0, await Run("1"));
        using (var store = Open(directory))
            store.ReplaceAll([]);
        Assert.AreEqual(1, await Run("0"));
        Assert.AreEqual(1, await Run("1"));
        using var rpc = OpenRpc();
        Assert.AreEqual(1UL, rpc.GetLatestBatchNumber());
    }

    [TestMethod]
    [DataRow("""{"chainId":5000,"chainId":1001}""")]
    [DataRow("""{"securityLevel":"Optmistic"}""")]
    [DataRow("""{"proofType":"1"}""")]
    [DataRow("""{"daMode":"Local, NeoFS"}""")]
    [DataRow("""{"sequencerModel":false}""")]
    [DataRow("""{"exitModel":null}""")]
    public async Task Run_RejectsAmbiguousOrInvalidPreviewLabels(string json)
    {
        var config = Path.Combine(_root, "chain.config.json");
        File.WriteAllText(config, json);
        Assert.AreEqual(1, await Runner.Main(["1", "--config", config, "--data-dir", Data]));
        Assert.IsFalse(Directory.Exists(Data));
    }

    [TestMethod]
    public async Task Run_InvalidExplicitConfigDoesNotCreateStores()
    {
        var config = Path.Combine(_root, "chain.config.json");
        string[] args = ["--config", config, "--data-dir", Data];
        Assert.AreEqual(1, await Runner.Main(args));
        File.WriteAllText(config, "{");
        Assert.AreEqual(1, await Runner.Main(args));
        File.WriteAllText(config, """{"chainId":0}""");
        Assert.AreEqual(1, await Runner.Main(args));
        Assert.IsFalse(Directory.Exists(Data));
    }
}
