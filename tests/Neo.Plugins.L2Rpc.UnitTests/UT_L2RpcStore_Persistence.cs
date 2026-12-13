using Neo.L2;
using Neo.L2.Persistence;

namespace Neo.Plugins.L2Rpc.UnitTests;

/// <summary>
/// Tests for the IL2KeyValueStore-backed proof storage in
/// <see cref="InMemoryL2RpcStore"/>. Production wires <see cref="RocksDbKeyValueStore"/>
/// here so finalized inclusion proofs survive node restarts and remain queryable
/// indefinitely via getl2withdrawalproof + getl2messageproof RPC.
/// </summary>
[TestClass]
public class UT_L2RpcStore_Persistence
{
    [TestMethod]
    public void Constructor_RejectsNullProofStore()
    {
        Assert.ThrowsExactly<ArgumentNullException>(
            () => new InMemoryL2RpcStore(1001, SecurityLevel.Optimistic, null!));
    }

    [TestMethod]
    public void RocksDb_Backed_WithdrawalProofSurvivesReopen()
    {
        // The whole point: a withdrawal proof stored in node A must be queryable from
        // node B that opens the same RocksDB on disk. Without persistence, RPC clients
        // querying for the proof after a restart would get null and have to wait for
        // re-finalization — breaks the IL2RpcStore contract.
        var dir = Path.Combine(Path.GetTempPath(), "neo-l2-rpc-rocks-w-" + Guid.NewGuid().ToString("N"));
        var leaf = UInt256.Parse("0x" + new string('a', 64));
        var proof = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF };
        try
        {
            using (var rocks = new RocksDbKeyValueStore(dir))
            using (var store = new InMemoryL2RpcStore(1001, SecurityLevel.Optimistic, rocks))
            {
                store.RecordWithdrawalProof(leaf, proof);
            }
            using (var rocks = new RocksDbKeyValueStore(dir))
            using (var store = new InMemoryL2RpcStore(1001, SecurityLevel.Optimistic, rocks))
            {
                var got = store.GetWithdrawalProof(leaf);
                Assert.IsNotNull(got);
                CollectionAssert.AreEqual(proof, got.Value.ToArray());
            }
        }
        finally
        {
            if (Directory.Exists(dir)) try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void RocksDb_Backed_MessageProofSurvivesReopen()
    {
        var dir = Path.Combine(Path.GetTempPath(), "neo-l2-rpc-rocks-m-" + Guid.NewGuid().ToString("N"));
        var msg = UInt256.Parse("0x" + new string('b', 64));
        var proof = new byte[] { 0x01, 0x02, 0x03 };
        try
        {
            using (var rocks = new RocksDbKeyValueStore(dir))
            using (var store = new InMemoryL2RpcStore(1001, SecurityLevel.Optimistic, rocks))
            {
                store.RecordMessageProof(msg, proof);
            }
            using (var rocks = new RocksDbKeyValueStore(dir))
            using (var store = new InMemoryL2RpcStore(1001, SecurityLevel.Optimistic, rocks))
            {
                var got = store.GetMessageProof(msg);
                Assert.IsNotNull(got);
                CollectionAssert.AreEqual(proof, got.Value.ToArray());
            }
        }
        finally
        {
            if (Directory.Exists(dir)) try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void OpenFromChainDirectory_LoadsLabelsAndDurableProofs()
    {
        var chainDir = Path.Combine(Path.GetTempPath(), "neo-n4-rpc-cfd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(chainDir);
        try
        {
            File.WriteAllText(Path.Combine(chainDir, "chain.config.json"), """
                {
                  "chainId": 20260716,
                  "template": "zk-rollup",
                  "vm": "neovm2-riscv",
                  "chainMode": "L2RollupMode",
                  "daMode": "L1",
                  "proofType": "Zk",
                  "securityLevel": "Validity",
                  "sequencerModel": "DbftCommittee",
                  "exitModel": "Permissionless",
                  "gatewayEnabled": true,
                  "permissionlessExit": true,
                  "milestonePerBlockMs": 5000,
                  "validators": []
                }
                """);

            var leaf = UInt256.Parse("0x" + new string('c', 64));
            var proof = new byte[] { 0xCA, 0xFE };
            using (var store = InMemoryL2RpcStore.OpenFromChainDirectory(chainDir))
            {
                Assert.AreEqual(20260716u, store.ChainId);
                Assert.AreEqual(SecurityLevel.Validity, store.SecurityLevel);
                Assert.AreEqual(DAMode.L1, store.DAMode);
                Assert.IsTrue(store.GatewayEnabled);
                Assert.AreEqual(SequencerModel.DbftCommittee, store.Sequencer);
                Assert.AreEqual(ExitModel.Permissionless, store.Exit);
                Assert.IsTrue(Directory.Exists(Path.Combine(
                    chainDir, NeoHubDeployReport.RelativeRpcProofStoreDir)));
                store.RecordWithdrawalProof(leaf, proof);
            }

            using (var reopened = InMemoryL2RpcStore.OpenFromChainDirectory(chainDir))
            {
                var got = reopened.GetWithdrawalProof(leaf);
                Assert.IsNotNull(got);
                CollectionAssert.AreEqual(proof, got.Value.ToArray());
            }
        }
        finally
        {
            if (Directory.Exists(chainDir))
                try { Directory.Delete(chainDir, recursive: true); } catch { /* best-effort */ }
        }
    }

    [TestMethod]
    public void OpenFromChainDirectory_MissingConfig_FailsClosed()
    {
        var chainDir = Path.Combine(Path.GetTempPath(), "neo-n4-rpc-empty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(chainDir);
        try
        {
            Assert.ThrowsExactly<FileNotFoundException>(
                () => InMemoryL2RpcStore.OpenFromChainDirectory(chainDir));
        }
        finally
        {
            if (Directory.Exists(chainDir))
                Directory.Delete(chainDir, recursive: true);
        }
    }

    [TestMethod]
    public void WithdrawalAndMessageProofs_DoNotCollide()
    {
        // Same UInt256 hash used as both a withdrawal leaf and a message hash must store
        // independently. The internal prefix bytes (0x01 vs 0x02) prevent collisions —
        // pin so a refactor that drops the prefix surfaces here.
        using var rocks = new InMemoryKeyValueStore();
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Optimistic, rocks);

        var hash = UInt256.Parse("0x" + new string('5', 64));
        var withdrawalProof = new byte[] { 0x10 };
        var messageProof = new byte[] { 0x20 };

        store.RecordWithdrawalProof(hash, withdrawalProof);
        store.RecordMessageProof(hash, messageProof);

        var w = store.GetWithdrawalProof(hash);
        var m = store.GetMessageProof(hash);
        Assert.IsNotNull(w);
        Assert.IsNotNull(m);
        CollectionAssert.AreEqual(withdrawalProof, w.Value.ToArray());
        CollectionAssert.AreEqual(messageProof, m.Value.ToArray());
    }

    [TestMethod]
    public void Dispose_OwnsProofStore_FlowsThroughToBacking()
    {
        // Default ctor owns the proof store; disposing the L2RpcStore disposes it.
        var store = new InMemoryL2RpcStore(1001, SecurityLevel.Optimistic);
        store.RecordWithdrawalProof(
            UInt256.Parse("0x" + new string('1', 64)),
            new byte[] { 0x01 });
        store.Dispose();
        store.Dispose();  // double-dispose is safe
    }

    [TestMethod]
    public void Dispose_NotOwnsProofStore_LeavesBackingIntact()
    {
        using var rocks = new InMemoryKeyValueStore();
        var store = new InMemoryL2RpcStore(1001, SecurityLevel.Optimistic, rocks);  // ownsProofs=false
        store.Dispose();

        // rocks still works.
        rocks.Put(new byte[] { 0xFF }, new byte[] { 0x42 });
        Assert.AreEqual((byte)0x42, rocks.Get(new byte[] { 0xFF })![0]);
    }

    [TestMethod]
    public void DefaultCtor_StillWorks_BackwardCompat()
    {
        // Backward compat: the ctor signature without a KV store still works.
        var store = new InMemoryL2RpcStore(1001, SecurityLevel.Optimistic);
        var leaf = UInt256.Parse("0x" + new string('c', 64));
        store.RecordWithdrawalProof(leaf, new byte[] { 0x01 });
        Assert.IsNotNull(store.GetWithdrawalProof(leaf));
    }

    [TestMethod]
    public void AddBatch_FinalizedUpdatesLatestStateRoot_AndCoherenceCheckRejectsMismatch()
    {
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Validity);
        var root1 = UInt256.Parse("0x" + new string('1', 64));
        var commitment = new L2BatchCommitment
        {
            ChainId = 1001,
            BatchNumber = 1,
            FirstBlock = 1,
            LastBlock = 1,
            PreStateRoot = UInt256.Zero,
            PostStateRoot = root1,
            TxRoot = UInt256.Zero,
            ReceiptRoot = UInt256.Zero,
            WithdrawalRoot = UInt256.Zero,
            L2ToL1MessageRoot = UInt256.Zero,
            L2ToL2MessageRoot = UInt256.Zero,
            DACommitment = UInt256.Zero,
            PublicInputHash = UInt256.Zero,
            ProofType = ProofType.Zk,
            Proof = new byte[] { 0x01 },
        };
        store.AddBatch(commitment, BatchStatus.Finalized);
        Assert.AreEqual(root1, store.GetLatestStateRoot());

        var chainDir = Path.Combine(Path.GetTempPath(), "neo-n4-rpc-coherence-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(chainDir);
        try
        {
            File.WriteAllText(Path.Combine(chainDir, "chain.config.json"), """
                {
                  "chainId": 1001,
                  "securityLevel": "Validity",
                  "daMode": "L1",
                  "sequencerModel": "DbftCommittee",
                  "exitModel": "Permissionless",
                  "gatewayEnabled": true,
                  "permissionlessExit": false
                }
                """);
            Assert.ThrowsExactly<InvalidDataException>(
                () => InMemoryL2RpcStore.OpenFromChainDirectory(chainDir));

            // Delayed + permissionlessExit=true (default rollup/gaming/social/nft template) must open cleanly.
            File.WriteAllText(Path.Combine(chainDir, "chain.config.json"), """
                {
                  "chainId": 1001,
                  "securityLevel": "Validity",
                  "daMode": "L1",
                  "sequencerModel": "DbftCommittee",
                  "exitModel": "Delayed",
                  "gatewayEnabled": true,
                  "permissionlessExit": true
                }
                """);
            using (var delayedStore = InMemoryL2RpcStore.OpenFromChainDirectory(chainDir))
            {
                Assert.IsNotNull(delayedStore);
            }

            // OperatorAssisted + permissionlessExit=true contradicts ValidateChainConfigCommand and must fail.
            File.WriteAllText(Path.Combine(chainDir, "chain.config.json"), """
                {
                  "chainId": 1001,
                  "securityLevel": "Validity",
                  "daMode": "L1",
                  "sequencerModel": "DbftCommittee",
                  "exitModel": "OperatorAssisted",
                  "gatewayEnabled": false,
                  "permissionlessExit": true
                }
                """);
            Assert.ThrowsExactly<InvalidDataException>(
                () => InMemoryL2RpcStore.OpenFromChainDirectory(chainDir));
        }
        finally
        {
            if (Directory.Exists(chainDir))
                try { Directory.Delete(chainDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void RegisterAsset_ConflictingReassignmentLeavesBothIndexesAndStorageUnchanged()
    {
        using var backing = new InMemoryKeyValueStore();
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Optimistic, backing);
        var first = UInt160.Parse("0x" + new string('1', 40));
        var second = UInt160.Parse("0x" + new string('2', 40));
        var a = UInt160.Parse("0x" + new string('a', 40));
        var b = UInt160.Parse("0x" + new string('b', 40));
        var c = UInt160.Parse("0x" + new string('c', 40));
        store.RegisterAsset(first, a);
        store.RegisterAsset(second, b);
        using var stale = new InMemoryL2RpcStore(1001, SecurityLevel.Optimistic, backing);
        store.RegisterAsset(second, c);

        Assert.ThrowsExactly<InvalidOperationException>(() => stale.RegisterAsset(second, a));
        Assert.AreEqual(first, stale.GetCanonicalAsset(a));
        Assert.AreEqual(second, stale.GetCanonicalAsset(b));
        Assert.AreEqual(a, stale.GetBridgedAsset(first));
        Assert.AreEqual(b, stale.GetBridgedAsset(second));
        using (var reopened = new InMemoryL2RpcStore(1001, SecurityLevel.Optimistic, backing))
        {
            Assert.AreEqual(first, reopened.GetCanonicalAsset(a));
            Assert.AreEqual(second, reopened.GetCanonicalAsset(c));
            Assert.IsNull(reopened.GetCanonicalAsset(b));
        }

        store.RegisterAsset(second, a);
        store.RegisterAsset(second, a);
        using var final = new InMemoryL2RpcStore(1001, SecurityLevel.Optimistic, backing);
        Assert.AreEqual(second, final.GetCanonicalAsset(a));
        Assert.AreEqual(a, final.GetBridgedAsset(second));
        Assert.IsNull(final.GetCanonicalAsset(c));
        Assert.IsNull(final.GetBridgedAsset(first));
    }

    [TestMethod]
    public void RegisterAsset_RejectsZeroAddressesBeforePersistence()
    {
        using var backing = new InMemoryKeyValueStore();
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Optimistic, backing);
        var token = UInt160.Parse("0x" + new string('1', 40));
        Assert.ThrowsExactly<ArgumentException>(() => store.RegisterAsset(token, UInt160.Zero));
        Assert.ThrowsExactly<ArgumentException>(() => store.RegisterAsset(UInt160.Zero, token));
        Assert.AreEqual(0L, backing.Count);
    }

    [TestMethod]
    public void RocksDb_Backed_BatchesDepositsAndAssetsSurviveReopen()
    {
        var dir = Path.Combine(Path.GetTempPath(), "neo-l2-rpc-rocks-full-" + Guid.NewGuid().ToString("N"));
        var root1 = UInt256.Parse("0x" + new string('1', 64));
        var root2 = UInt256.Parse("0x" + new string('2', 64));
        var l1Old = UInt160.Parse("0x" + new string('a', 40));
        var l1New = UInt160.Parse("0x" + new string('b', 40));
        var l2Asset = UInt160.Parse("0x" + new string('c', 40));
        try
        {
            var batch1 = new L2BatchCommitment
            {
                ChainId = 1001,
                BatchNumber = 1,
                FirstBlock = 1,
                LastBlock = 5,
                PreStateRoot = UInt256.Zero,
                PostStateRoot = root1,
                TxRoot = UInt256.Zero,
                ReceiptRoot = UInt256.Zero,
                WithdrawalRoot = UInt256.Zero,
                L2ToL1MessageRoot = UInt256.Zero,
                L2ToL2MessageRoot = UInt256.Zero,
                DACommitment = UInt256.Zero,
                PublicInputHash = UInt256.Zero,
                ProofType = ProofType.Zk,
                Proof = new byte[] { 0x01 },
            };
            var batch2 = batch1 with
            {
                BatchNumber = 2,
                FirstBlock = 6,
                LastBlock = 10,
                PreStateRoot = root1,
                PostStateRoot = root2,
            };

            using (var rocks = new RocksDbKeyValueStore(dir))
            using (var store = new InMemoryL2RpcStore(1001, SecurityLevel.Validity, rocks))
            {
                store.AddBatch(batch1, BatchStatus.Pending);
                store.AddBatch(batch2, BatchStatus.Pending);
                store.Finalize(1);
                store.RecordDeposit(new DepositStatus(894710606, 42, ConsumedOnL2: true, IncludedInBatch: 1));
                store.RegisterAsset(l1Old, l2Asset);
                store.RegisterAsset(l1New, l2Asset);
            }

            using (var rocks = new RocksDbKeyValueStore(dir))
            using (var reopened = new InMemoryL2RpcStore(1001, SecurityLevel.Validity, rocks))
            {
                Assert.AreEqual(BatchStatus.Finalized, reopened.GetBatchStatus(1));
                Assert.AreEqual(BatchStatus.Pending, reopened.GetBatchStatus(2));
                Assert.AreEqual(root1, reopened.GetLatestStateRoot());
                Assert.AreEqual(root2, reopened.GetStateRootAtBatch(2));
                Assert.IsNotNull(reopened.GetBatch(2));

                var deposit = reopened.GetL1DepositStatus(894710606, 42);
                Assert.IsNotNull(deposit);
                Assert.IsTrue(deposit.Value.ConsumedOnL2);
                Assert.AreEqual(1UL, deposit.Value.IncludedInBatch);

                Assert.IsNull(reopened.GetBridgedAsset(l1Old));
                Assert.AreEqual(l2Asset, reopened.GetBridgedAsset(l1New));
                Assert.AreEqual(l1New, reopened.GetCanonicalAsset(l2Asset));
            }
        }
        finally
        {
            if (Directory.Exists(dir)) try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
