using Neo.L2.Batch;
using Neo.L2.Bridge;
using Neo.L2.Executor.State;
using Neo.L2.Persistence;
using Neo.L2.Proving.RiscVZk;
using Neo.L2.Sequencer;
using Neo.L2.State;
using Neo.Plugins.L2Rpc;
using Runner = Neo.L2.Devnet.Program;

namespace Neo.L2.Devnet.UnitTests;

[TestClass]
[DoNotParallelize]
public sealed class UT_DevnetCommitments
{
    private string _data = null!;
    private string Config => Path.Combine(_data, "chain.config.json");

    [TestInitialize]
    public void SetUp()
    {
        _data = Directory.CreateTempSubdirectory("neo-devnet-commitments-").FullName;
        File.WriteAllText(Config, """{"chainId":1002,"securityLevel":"Validity","proofType":"Zk"}""");
    }

    [TestCleanup]
    public void TearDown() => Directory.Delete(_data, recursive: true);

    private Task<int> Run(string count, string mode = "reference") =>
        Runner.Main([count, "--data-dir", _data, "--config", Config, "--executor", mode]);

    private RocksDbKeyValueStore Open(string name) => new(Path.Combine(_data, name));
    private InMemoryL2RpcStore OpenRpc() => new(1002, SecurityLevel.Validity, Open("rpc-proofs"), ownsProofs: true);

    [TestMethod]
    public async Task Restart_OnlyRepairsMissingProofsAfterCompleteWritableValidation()
    {
        Assert.AreEqual(0, await Run("3"));
        using (var store = Open("rpc-proofs"))
            Assert.IsTrue(store.Delete(store.EnumeratePrefix([0x01]).First().Key));
        Assert.AreEqual(0, await Run("0"));
        using (var rpc = OpenRpc()) Assert.AreEqual(2L, rpc.CountWithdrawalProofs());

        using (var state = Open("state")) state.Put("unexpected"u8, [1]);
        Assert.AreEqual(1, await Run("1"));
        using (var rpc = OpenRpc()) Assert.AreEqual(2L, rpc.CountWithdrawalProofs());
        using (var state = Open("state")) Assert.IsTrue(state.Delete("unexpected"u8));

        Assert.AreEqual(0, await Run("1"));
        using var saved = OpenRpc();
        Assert.AreEqual(4L, saved.CountWithdrawalProofs());
        for (ulong n = 1; n <= 4; n++)
        {
            var root = saved.GetBatch(n)!.WithdrawalRoot;
            var bytes = saved.GetWithdrawalProof(root);
            Assert.IsNotNull(bytes);
            Assert.IsTrue(MerkleProofSerializer.Decode(bytes.Value.Span).Verify(root));
        }
    }

    [TestMethod]
    [DataRow("damaged")]
    [DataRow("orphan")]
    [DataRow("pending")]
    public async Task Restart_RejectsInvalidProofIndexBeforeAnyWrites(string defect)
    {
        Assert.AreEqual(0, await Run("2"));
        using (var store = Open("rpc-proofs"))
        {
            var (key, value) = store.EnumeratePrefix([0x01]).First();
            if (defect == "pending")
            {
                (key, value) = store.EnumeratePrefix([0x03]).Last();
                value[0] = (byte)BatchStatus.Pending;
            }
            else if (defect == "orphan") key[^1] ^= 1;
            else value[^1] ^= 1;
            store.Put(key, value);
        }

        Assert.AreEqual(1, await Run("0"));
        Assert.AreEqual(1, await Run("1"));
        using var rpc = OpenRpc();
        Assert.AreEqual(2UL, rpc.GetLatestBatchNumber());
        Assert.AreEqual(defect == "pending" ? BatchStatus.Pending : BatchStatus.Finalized, rpc.GetBatchStatus(2));
        Assert.AreEqual(defect == "orphan" ? 3L : 2L, rpc.CountWithdrawalProofs());
    }

    [TestMethod]
    public async Task Restart_RejectsStateDriftEvenWithMatchingHeadAndProof()
    {
        Assert.AreEqual(0, await Run("1", "counter"));
        using (var state = Open("state")) state.Put("unexpected"u8, [1]);
        await ReplaceFirstCommitment("state");
        Assert.AreEqual(1, await Run("0"));
        Assert.AreEqual(1, await Run("1", "counter"));
        using var rpc = OpenRpc();
        Assert.AreEqual(1UL, rpc.GetLatestBatchNumber());
    }

    [TestMethod]
    public async Task Restart_LegacyZeroEmitterRemainsHistoricalAfterAppend()
    {
        Assert.AreEqual(0, await Run("2", "counter"));
        using (var rpc = OpenRpc())
            Assert.IsNotNull(rpc.GetWithdrawalProof(rpc.GetBatch(1)!.WithdrawalRoot));
        await ReplaceFirstCommitment("legacy");
        Assert.AreEqual(0, await Run("0"));
        Assert.AreEqual(0, await Run("1", "counter"));
        Assert.AreEqual(0, await Run("0"));
        using var saved = OpenRpc();
        Assert.AreEqual(2L, saved.CountWithdrawalProofs());
        Assert.IsNull(saved.GetWithdrawalProof(saved.GetBatch(1)!.WithdrawalRoot));
        Assert.IsNotNull(saved.GetWithdrawalProof(saved.GetBatch(3)!.WithdrawalRoot));
    }

    [TestMethod]
    [DataRow("executor")]
    [DataRow("missing")]
    [DataRow("extra")]
    [DataRow("receiver")]
    public void Seal_RejectsUnaccountedWithdrawals(string defect)
    {
        var expected = Runner.CreateWithdrawal(1002, 1);
        var registry = new AssetRegistry();
        registry.Register(PlatformAssets.CreateGasMapping(expected.L1Asset, 1002));
        var bridge = new WithdrawalProcessor(1002, registry);
        if (defect != "missing")
            bridge.Stage(defect == "receiver" ? expected with { L1Recipient = expected.L2Sender } : expected);
        if (defect == "extra") bridge.Stage(Runner.CreateWithdrawal(1002, 2));
        var transactionRoot = defect == "executor" ? MessageHasher.HashWithdrawal(expected) : UInt256.Zero;
        Assert.ThrowsExactly<InvalidDataException>(() => Runner.SealDemoWithdrawal(bridge, 1, transactionRoot));
        if (defect == "executor") Assert.AreEqual(1, bridge.StagedCount);
    }

    [TestMethod]
    [DataRow("reference")]
    [DataRow("counter")]
    [DataRow("neovm")]
    public async Task Run_ServesCanonicalWithdrawalProofsAfterRestart(string mode)
    {
        Assert.AreEqual(0, await Run("2", mode));
        Assert.AreEqual(0, await Run("1", mode));
        using var rpc = OpenRpc();
        var methods = new L2RpcMethods(rpc);
        for (ulong n = 1; n <= 3; n++)
        {
            var batch = rpc.GetBatch(n)!;
            var leaf = batch.WithdrawalRoot;
            Assert.AreEqual(BatchStatus.Finalized, rpc.GetBatchStatus(n));
            var bytes = rpc.GetWithdrawalProof(leaf);
            Assert.IsNotNull(bytes);
            var proof = MerkleProofSerializer.Decode(bytes.Value.Span);
            Assert.AreEqual(0, proof.LeafIndex);
            Assert.AreEqual(0, proof.Siblings.Count);
            Assert.AreEqual(leaf, proof.Leaf);
            Assert.IsTrue(proof.Verify(batch.WithdrawalRoot));
            var result = methods.GetL2WithdrawalProof(new Neo.Json.JArray { 1002, leaf.ToString() });
            Assert.AreEqual(Convert.ToHexString(bytes.Value.Span), result!.AsString());
        }
    }

    [TestMethod]
    [DataRow("withdrawal")]
    [DataRow("receipt")]
    [DataRow("transaction")]
    [DataRow("message-l1")]
    [DataRow("message-l2")]
    public async Task Restart_RejectsMismatchedRootEvenWhenPreviewProofVerifies(string field)
    {
        Assert.AreEqual(0, await Run("3", "counter"));
        await ReplaceFirstCommitment(field);
        Assert.AreEqual(1, await Run("0"));
        Assert.AreEqual(1, await Run("1", "counter"));
        using var rpc = OpenRpc();
        Assert.AreEqual(3UL, rpc.GetLatestBatchNumber());
    }

    private async Task ReplaceFirstCommitment(string field)
    {
        L2BatchCommitment original;
        using (var rpc = OpenRpc()) original = rpc.GetBatch(1)!;
        var changed = new UInt256(Enumerable.Repeat((byte)0x77, 32).ToArray());
        if (field == "state")
        {
            using var state = new KeyedStateStore(Open("state"), ownsBacking: true);
            changed = state.ComputeRoot();
        }
        var batch = field switch
        {
            "legacy" => original with { WithdrawalRoot = MessageHasher.HashWithdrawal(Runner.CreateWithdrawal(1002, 1, legacy: true)) },
            "receipt" => original with { ReceiptRoot = changed },
            "state" => original with { PostStateRoot = changed },
            "withdrawal" => original with { WithdrawalRoot = changed },
            "transaction" => original with { TxRoot = changed },
            "message-l1" => original with { L2ToL1MessageRoot = changed },
            _ => original with { L2ToL2MessageRoot = changed },
        };
        using var sequencer = Open("sequencer");
        using var provider = new InMemorySequencerCommitteeProvider(1002, sequencer, ownsStore: false, maxCommitteeSize: 7);
        var committee = SequencerCommitteeHasher.Compute(await provider.GetActiveCommitteeAsync());
        var inputs = Runner.CreatePublicInputs(batch, Runner.CreateContext(1, committee),
            [Runner.CreateDeposit(1).ToCrossChainMessage(1002, UInt160.Parse("0x" + new string('e', 40)))]);
        var vk = new UInt256(Enumerable.Repeat((byte)0x5A, 32).ToArray());
        var proof = await new MockRiscVProver(vk).ProveAsync(new ProofRequest
        {
            Kind = ProofType.Zk,
            PublicInputs = inputs,
            Witness = ReadOnlyMemory<byte>.Empty,
        });
        Assert.IsTrue((await new MockRiscVVerifier(vk).VerifyAsync(inputs, proof.Proof)).Valid);
        batch = batch with { Proof = proof.Proof, PublicInputHash = proof.PublicInputHash };
        using var store = Open("rpc-proofs");
        if (field is "legacy" or "withdrawal")
        {
            var expected = MerkleProofSerializer.Encode(new MerkleTree([original.WithdrawalRoot]).GetProof(0));
            var record = store.EnumeratePrefix([0x01]).Single(pair => pair.Value.AsSpan().SequenceEqual(expected));
            Assert.IsTrue(store.Delete(record.Key));
        }
        var (key, _) = store.EnumeratePrefix([0x03]).First();
        store.Put(key, [(byte)BatchStatus.Finalized, .. BatchSerializer.Encode(batch)]);
    }
}
