using System.Buffers.Binary;
using System.ComponentModel;
using System.Numerics;
using System.Security.Cryptography;
using Moq;
using Neo;
using Neo.L2.TestInfra;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;

namespace NeoHub.Contracts.VmTests;

[TestClass]
public class UT_RollupHub_Vm
{
    private const uint ChainId = 1001;
    private static byte[] GenesisState => R(0x10);
    private static UInt256 GenesisStateRoot => new(GenesisState);

    private const int OffChainId = 0, OffBatch = 4, OffFirstBlock = 12, OffLastBlock = 20;
    private const int OffPreState = 28, OffPostState = 60, OffTxRoot = 92, OffReceiptRoot = 124;
    private const int OffWithdrawal = 156, OffL2ToL1 = 188, OffL2ToL2 = 220, OffDaCommitment = 252;
    private const int OffPublicInputHash = 284, OffProofType = 316, OffProofLen = 317, ProofBytesOffset = 321;

    /// <summary>Arbitrary address the stub verifier is mocked at; the hub only needs a
    /// non-zero registry target whose <c>verifyProof</c> answers.</summary>
    private static readonly UInt160 VerifierHash = UInt160.Parse("0x" + new string('5', 40));

    /// <summary>
    /// Hash256 of the shared canonical public-inputs preimage
    /// (tests/Shared/canonical_encoding_vectors.hex, exported to the Rust lane from
    /// canonical_encoding_parity.rs). The vector's l1MessageHash (b1×32) and daCommitment (09×32)
    /// are distinct, so any encoder that swaps their tail positions computes a different digest.
    /// </summary>
    private const string CanonicalPublicInputHashHex =
        "e39cc50e4aaae615ddfad843af68fdde16c9fb49aa0644f2d21410c85469c9b7";

    /// <summary>Digest of the same shared bytes assembled in the pre-fix (swapped) tail order
    /// header ‖ daCommitment ‖ l1MessageHash ‖ blockContextHash — computed independently of both
    /// the contract and BatchSerializer, and pinned here so a regression to that layout fails a
    /// test instead of silently re-forking the protocol.</summary>
    private const string SwappedPublicInputHashHex =
        "8d68e62ccddbc753fad17dc3e61486b6c28765576456839a60453382e524bb9a";

    /// <summary>Use Neo core's own signed transaction and canonical identifier as the fixture.</summary>
    private static (byte[] Bytes, UInt256 Hash) RealTransaction(
        uint nonce,
        byte witnessByte = 0,
        int signerCount = 1,
        Neo.Network.P2P.Payloads.TransactionAttribute[]? attributes = null,
        bool duplicateSigners = false)
    {
        var signers = new Neo.Network.P2P.Payloads.Signer[signerCount];
        var witnesses = new Neo.Network.P2P.Payloads.Witness[signerCount];
        for (var index = 0; index < signerCount; index++)
        {
            signers[index] = new Neo.Network.P2P.Payloads.Signer
            {
                Account = UInt160.Parse("0x" + (duplicateSigners ? 1 : index + 1).ToString("x40")),
                Scopes = Neo.Network.P2P.Payloads.WitnessScope.CalledByEntry,
            };
            witnesses[index] = new Neo.Network.P2P.Payloads.Witness
            {
                InvocationScript = witnessByte == 0 ? Array.Empty<byte>() : new byte[] { witnessByte },
                VerificationScript = Array.Empty<byte>(),
            };
        }
        var transaction = new Neo.Network.P2P.Payloads.Transaction
        {
            Nonce = nonce,
            SystemFee = 1_000_000,
            NetworkFee = 1_000_000,
            ValidUntilBlock = 1_000,
            Signers = signers,
            Attributes = attributes ?? Array.Empty<Neo.Network.P2P.Payloads.TransactionAttribute>(),
            Script = new byte[] { 0x01 },
            Witnesses = witnesses,
        };
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            ((Neo.IO.ISerializable)transaction).Serialize(writer);
        return (stream.ToArray(), transaction.Hash);
    }

    private static byte[] R(byte fill) { var b = new byte[32]; for (var i = 0; i < 32; i++) b[i] = fill; return b; }
    private static byte[] Hash256(byte[] x) => SHA256.HashData(SHA256.HashData(x));

    private static (TestEngine engine, NeoHubRollupHub hub, UInt160 owner) Deploy(bool verifierAccepts = true)
    {
        var engine = new TestEngine(true);
        engine.Fee = 100_000_000_000L;
        var owner = engine.Sender;
        engine.FromHash<StubVerifier>(VerifierHash, mock =>
            mock.Setup(v => v.VerifyProof(It.IsAny<byte[]>())).Returns(verifierAccepts),
            checkExistence: false);
        var hub = engine.Deploy<NeoHubRollupHub>(NeoHubRollupHub.Nef, NeoHubRollupHub.Manifest,
            new object[] { owner, VerifierHash });
        return (engine, hub, owner);
    }

    private static (byte[] commitment, byte[] l1msg, byte[] blkctx) BuildCommitment(
        ulong batch,
        byte[] preState,
        byte[] postState,
        byte proofType = 3,
        byte[]? proof = null,
        uint forcedInclusionCount = 0,
        byte[]? txRoot = null,
        byte[]? forcedQueueBinding = null)
    {
        proof ??= [0x01, 0x02, 0x03];
        var c = new byte[ProofBytesOffset + proof.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(c.AsSpan(OffChainId, 4), ChainId);
        BinaryPrimitives.WriteUInt64LittleEndian(c.AsSpan(OffBatch, 8), batch);
        BinaryPrimitives.WriteUInt64LittleEndian(c.AsSpan(OffFirstBlock, 8), (batch - 1) * 10 + 1);
        BinaryPrimitives.WriteUInt64LittleEndian(c.AsSpan(OffLastBlock, 8), batch * 10);
        preState.CopyTo(c.AsSpan(OffPreState, 32));
        postState.CopyTo(c.AsSpan(OffPostState, 32));
        (txRoot ?? R(0xAA)).CopyTo(c.AsSpan(OffTxRoot, 32));
        R(0xBB).CopyTo(c.AsSpan(OffReceiptRoot, 32));
        R(0xCC).CopyTo(c.AsSpan(OffWithdrawal, 32));
        R(0xDD).CopyTo(c.AsSpan(OffL2ToL1, 32));
        R(0xEE).CopyTo(c.AsSpan(OffL2ToL2, 32));
        R(0xDA).CopyTo(c.AsSpan(OffDaCommitment, 32));
        c[OffProofType] = proofType;
        BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(OffProofLen, 4), proof.Length);
        proof.CopyTo(c.AsSpan(ProofBytesOffset, proof.Length));

        var l1msg = new byte[32];
        var blkctx = new byte[32];
        var pubInputHash = Hash256(BuildPublicInputsBuffer(
            c, l1msg, blkctx, forcedInclusionCount, forcedQueueBinding));
        pubInputHash.CopyTo(c.AsSpan(OffPublicInputHash, 32));

        return (c, l1msg, blkctx);
    }

    /// <summary>Build either historical V1 (no binding) or V2 (explicit queue binding).</summary>
    private static byte[] BuildPublicInputsBuffer(
        byte[] commitment, byte[] l1msg, byte[] blkctx, uint forcedInclusionCount = 0,
        byte[]? forcedQueueBinding = null)
    {
        var buf = new byte[forcedQueueBinding is null ? 352 : 384];
        commitment.AsSpan(0, 252).CopyTo(buf.AsSpan(0, 252));
        l1msg.CopyTo(buf.AsSpan(252, 32));
        commitment.AsSpan(OffDaCommitment, 32).CopyTo(buf.AsSpan(284, 32));
        blkctx.CopyTo(buf.AsSpan(316, 32));
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(348, 4), forcedInclusionCount);
        forcedQueueBinding?.CopyTo(buf.AsSpan(352, 32));
        return buf;
    }

    /// <summary>Independent test encoder for the queue nonce / txHash binding.</summary>
    private static byte[] QueueBinding(
        uint chainId, ulong startNonce, params (ulong Nonce, UInt256 TxHash)[] entries)
    {
        var domain = "neo-n4/forced-queue/v1\0"u8.ToArray();
        var bytes = new byte[domain.Length + 16 + 40 * entries.Length];
        domain.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(23, 4), chainId);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(27, 8), startNonce);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(35, 4), (uint)entries.Length);
        for (var index = 0; index < entries.Length; index++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(39 + 40 * index, 8), entries[index].Nonce);
            entries[index].TxHash.GetSpan().CopyTo(bytes.AsSpan(47 + 40 * index, 32));
        }
        return Hash256(bytes);
    }

    private static byte[] BuildChainConfig(uint chainId, byte securityLevel = 3, bool active = true)
    {
        var cfg = new byte[91];
        BinaryPrimitives.WriteUInt32LittleEndian(cfg.AsSpan(0, 4), chainId);
        // operatorManager, verifier, bridgeAdapter, messageAdapter (each 20 bytes)
        for (var i = 4; i < 84; i++) cfg[i] = 0x01;
        cfg[84] = securityLevel;
        cfg[85] = 0;             // L1 DA = 0
        cfg[86] = 1;             // gatewayEnabled
        cfg[87] = 1;             // permissionlessExit
        cfg[88] = 1;             // DbftCommittee
        cfg[89] = 0;             // Permissionless
        cfg[90] = (byte)(active ? 1 : 0);
        return cfg;
    }

    /// <summary>
    /// The exact commitment of tests/Shared/canonical_encoding_vectors.hex: chainId 1001, batch 1,
    /// blocks 2–3, proofType Multisig (1), empty proof, and the ten vector roots. Building it here
    /// from raw offsets keeps the VmTests bundle dependency-free; the digest it carries is the
    /// shared file's, not anything this test computes.
    /// </summary>
    private static byte[] BuildSharedVectorCommitment(byte[] publicInputHash)
    {
        var c = new byte[ProofBytesOffset];
        BinaryPrimitives.WriteUInt32LittleEndian(c.AsSpan(OffChainId, 4), 1001);
        BinaryPrimitives.WriteUInt64LittleEndian(c.AsSpan(OffBatch, 8), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(c.AsSpan(OffFirstBlock, 8), 2);
        BinaryPrimitives.WriteUInt64LittleEndian(c.AsSpan(OffLastBlock, 8), 3);
        R(0x10).CopyTo(c.AsSpan(OffPreState, 32));
        R(0xA1).CopyTo(c.AsSpan(OffPostState, 32));
        R(0x03).CopyTo(c.AsSpan(OffTxRoot, 32));
        R(0x04).CopyTo(c.AsSpan(OffReceiptRoot, 32));
        Hex("cd6983836343f9205e1d9c2c90fd891e827ee366762018cd13c31920bde7469e")
            .CopyTo(c.AsSpan(OffWithdrawal, 32));
        R(0x06).CopyTo(c.AsSpan(OffL2ToL1, 32));
        R(0x07).CopyTo(c.AsSpan(OffL2ToL2, 32));
        R(0x09).CopyTo(c.AsSpan(OffDaCommitment, 32));
        publicInputHash.CopyTo(c.AsSpan(OffPublicInputHash, 32));
        c[OffProofType] = 1; // Multisig — accepted for a Settled chain
        BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(OffProofLen, 4), 0);
        return c;
    }

    [TestMethod]
    public void Deploy_InitializesOwnerAndVerifier()
    {
        var (_, hub, owner) = Deploy();
        Assert.AreEqual(owner, hub.Owner);
        Assert.AreEqual(VerifierHash, hub.VerifierRegistry);
    }

    [TestMethod]
    public void Deploy_RejectsZeroVerifierRegistry()
    {
        // Fail closed: without a verifier every batch would finalize unproven.
        var engine = new TestEngine(true);
        engine.Fee = 100_000_000_000L;
        Assert.ThrowsExactly<TestException>(() =>
            engine.Deploy<NeoHubRollupHub>(NeoHubRollupHub.Nef, NeoHubRollupHub.Manifest,
                new object[] { engine.Sender, UInt160.Zero }));
    }

    [TestMethod]
    public void RegisterChain_IsAtomic_ActiveAndIdempotent()
    {
        // RegisterChain is the single atomic entry (doc.md §3.2): config + immutable non-zero
        // genesis root land together, so no partially initialized chain is ever observable.
        var (_, hub, _) = Deploy();
        var config = BuildChainConfig(ChainId);
        hub.RegisterChain(ChainId, config, GenesisStateRoot);
        Assert.IsTrue(hub.IsActive(ChainId));
        Assert.AreEqual(GenesisStateRoot, hub.GetGenesisStateRoot(ChainId));

        // Zero root is rejected up front (no partial init).
        Assert.ThrowsExactly<TestException>(() =>
            hub.RegisterChain(ChainId, config, UInt256.Zero));
        // Re-registration may refresh config only with the unchanged genesis root.
        hub.RegisterChain(ChainId, config, GenesisStateRoot);
        Assert.IsTrue(hub.IsActive(ChainId));
        // A different immutable root is rejected.
        Assert.ThrowsExactly<TestException>(() =>
            hub.RegisterChain(ChainId, config, new UInt256(R(0x7E))));
        Assert.AreEqual(GenesisStateRoot, hub.GetGenesisStateRoot(ChainId));

        hub.PauseChain(ChainId);
        Assert.IsFalse(hub.IsActive(ChainId));
        hub.ResumeChain(ChainId);
        Assert.IsTrue(hub.IsActive(ChainId));
        hub.UpdateChain(config);
        Assert.IsTrue(hub.IsActive(ChainId));
    }

    [TestMethod]
    [DataRow(88, 3)]
    [DataRow(88, 255)]
    [DataRow(89, 3)]
    [DataRow(89, 255)]
    public void RegisterChain_RejectsUnknownModelsWithoutWritingState(int offset, int value)
    {
        var (_, hub, _) = Deploy();
        var invalid = BuildChainConfig(ChainId);
        invalid[offset] = (byte)value;
        Assert.ThrowsExactly<TestException>(() => hub.RegisterChain(ChainId, invalid, GenesisStateRoot));
        Assert.IsEmpty(hub.GetChainConfig(ChainId)!);
        Assert.AreEqual(UInt256.Zero, hub.GetGenesisStateRoot(ChainId));
        Assert.IsFalse(hub.IsActive(ChainId));

        var valid = BuildChainConfig(ChainId);
        valid[88] = valid[89] = 2;
        hub.RegisterChain(ChainId, valid, GenesisStateRoot);
        Assert.ThrowsExactly<TestException>(() => hub.UpdateChain(invalid));
        Assert.ThrowsExactly<TestException>(() => hub.UpdateChain(ChainId, invalid));
        Assert.ThrowsExactly<TestException>(() => hub.BuildUpdateChainAction(invalid));
        Assert.ThrowsExactly<TestException>(() => hub.RegisterChain(ChainId, invalid, GenesisStateRoot));
        CollectionAssert.AreEqual(valid, hub.GetChainConfig(ChainId));
        Assert.AreEqual(GenesisStateRoot, hub.GetGenesisStateRoot(ChainId));
        Assert.IsTrue(hub.IsActive(ChainId));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    public void RegisterChain_EnforcesPublicDaForEverySecurityLevel(int security)
    {
        var (_, hub, _) = Deploy();
        for (var da = 0; da <= 4; da++)
        {
            var chainId = ChainId + (uint)da;
            var config = BuildChainConfig(chainId, (byte)security);
            config[85] = (byte)da;
            var accepted = security switch
            {
                3 => da == 0,
                4 => da is >= 1 and <= 3,
                _ => da <= 3,
            };
            if (accepted)
            {
                hub.RegisterChain(chainId, config, GenesisStateRoot);
                CollectionAssert.AreEqual(config, hub.GetChainConfig(chainId));
                Assert.IsTrue(hub.IsActive(chainId));
            }
            else
            {
                Assert.ThrowsExactly<TestException>(() => hub.RegisterChain(chainId, config, GenesisStateRoot));
                Assert.IsEmpty(hub.GetChainConfig(chainId)!);
                Assert.AreEqual(UInt256.Zero, hub.GetGenesisStateRoot(chainId));
            }
        }
    }

    [TestMethod]
    public void RegisterChain_Atomic_Success()
    {
        var (_, hub, _) = Deploy();
        var config = BuildChainConfig(ChainId);

        hub.RegisterChain(ChainId, config, GenesisStateRoot);
        Assert.IsTrue(hub.IsActive(ChainId));
        Assert.AreEqual((BigInteger)3, hub.GetSecurityLevel(ChainId));
        Assert.AreEqual(GenesisStateRoot, hub.GetGenesisStateRoot(ChainId));
        Assert.AreEqual(GenesisStateRoot, hub.GetCanonicalStateRoot(ChainId));
    }

    [TestMethod]
    public void UpdateChain_ExplicitIdMatchesConfigAndPreservesGenesisAndLegacyCall()
    {
        var (_, hub, _) = Deploy();
        var first = BuildChainConfig(ChainId);
        var second = BuildChainConfig(ChainId + 1);
        var otherRoot = new UInt256(R(0x75));
        hub.RegisterChain(ChainId, first, GenesisStateRoot);
        hub.RegisterChain(ChainId + 1, second, otherRoot);
        var changed = BuildChainConfig(ChainId, active: false);
        Assert.ThrowsExactly<TestException>(() => hub.UpdateChain(ChainId + 1, changed));
        Assert.ThrowsExactly<TestException>(() => hub.UpdateChain(ChainId, changed[..^1]));
        Assert.ThrowsExactly<TestException>(() => hub.UpdateChain(ChainId + 2, BuildChainConfig(ChainId + 2)));
        Assert.ThrowsExactly<TestException>(() => hub.BuildUpdateChainAction(BuildChainConfig(0)));
        CollectionAssert.AreEqual(first, hub.GetChainConfig(ChainId));
        CollectionAssert.AreEqual(second, hub.GetChainConfig(ChainId + 1));
        hub.UpdateChain(ChainId, changed);
        Assert.IsFalse(hub.IsActive(ChainId));
        Assert.IsTrue(hub.IsActive(ChainId + 1));
        CollectionAssert.AreEqual(changed, hub.GetChainConfig(ChainId));
        hub.UpdateChain(first);
        Assert.IsTrue(hub.IsActive(ChainId));
        Assert.AreEqual(GenesisStateRoot, hub.GetGenesisStateRoot(ChainId));
        Assert.AreEqual(otherRoot, hub.GetGenesisStateRoot(ChainId + 1));
    }

    [TestMethod]
    public void Pause_And_Resume_Chain()
    {
        var (_, hub, _) = Deploy();
        var config = BuildChainConfig(ChainId);
        hub.RegisterChain(ChainId, config, GenesisStateRoot);
        Assert.IsTrue(hub.IsActive(ChainId));

        hub.PauseChain(ChainId);
        Assert.IsFalse(hub.IsActive(ChainId));

        hub.ResumeChain(ChainId);
        Assert.IsTrue(hub.IsActive(ChainId));
    }

    [TestMethod]
    public void ForcedInclusion_Enqueue_IncrementsPendingCountAndReturnsCanonicalEntry()
    {
        var (_, hub, owner) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        Assert.AreEqual((BigInteger)0, hub.GetPendingForcedCount(ChainId));
        Assert.AreEqual((BigInteger)0, hub.GetNextForcedNonce(ChainId));

        var transaction = RealTransaction(7, witnessByte: 0x51);
        var nonce = hub.EnqueueForcedTransaction(ChainId, transaction.Bytes, transaction.Hash);
        Assert.IsTrue(nonce.HasValue);
        var entry = hub.GetForcedInclusion(ChainId, (ulong)(long)nonce.Value);

        Assert.AreEqual((BigInteger)0, nonce.Value);
        Assert.AreEqual((BigInteger)1, hub.GetPendingForcedCount(ChainId));
        Assert.IsNotNull(entry);
        Assert.AreEqual(60 + transaction.Bytes.Length, entry.Length);
        CollectionAssert.AreEqual(owner.GetSpan().ToArray(), entry.AsSpan(0, 20).ToArray());
        CollectionAssert.AreEqual(transaction.Hash.GetSpan().ToArray(), entry.AsSpan(20, 32).ToArray());
        CollectionAssert.AreEqual(transaction.Bytes, entry.AsSpan(56, transaction.Bytes.Length).ToArray());
        Assert.AreEqual(0, hub.GetForcedInclusion(ChainId, 99)!.Length);
    }

    [TestMethod]
    public void ForcedInclusion_EnqueueRejectsTransactionsAboveNeoCoreSizeLimit()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var oversized = new byte[102401];

        var exception = Assert.ThrowsExactly<TestException>(() => hub.EnqueueForcedTransaction(
            ChainId, oversized, new UInt256(R(0xF1))));
        StringAssert.Contains(exception.Message, "tx too large");
        Assert.ThrowsExactly<TestException>(() => hub.EnqueueForcedTransaction(
            ChainId, null!, new UInt256(R(0xF2))));
        Assert.ThrowsExactly<TestException>(() => hub.EnqueueForcedTransaction(
            ChainId, Array.Empty<byte>(), new UInt256(R(0xF3))));
        Assert.AreEqual((BigInteger)0, hub.GetPendingForcedCount(ChainId));
    }

    [TestMethod]
    public void ForcedInclusion_TransactionId_ExcludesWitnessAndRejectsFullTransactionHash256()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var first = RealTransaction(8, witnessByte: 0x01);
        var changedWitness = RealTransaction(8, witnessByte: 0x02);
        Assert.AreEqual(first.Hash, changedWitness.Hash);
        Assert.AreNotEqual(first.Hash, new UInt256(Hash256(first.Bytes)));

        Assert.AreEqual((BigInteger)0, hub.EnqueueForcedTransaction(ChainId, first.Bytes, first.Hash));
        Assert.AreEqual((BigInteger)1, hub.EnqueueForcedTransaction(
            ChainId, changedWitness.Bytes, changedWitness.Hash));
        Assert.ThrowsExactly<TestException>(() => hub.EnqueueForcedTransaction(
            ChainId, first.Bytes, new UInt256(Hash256(first.Bytes))));
    }

    [TestMethod]
    public void ForcedInclusion_RejectsShortEncodedAttributeCountAboveLimit()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var transaction = RealTransaction(
            9,
            signerCount: 16,
            attributes: [new Neo.Network.P2P.Payloads.HighPriorityAttribute()]);

        // With 16 signers, one-byte attribute count 1 exceeds the remaining limit of zero.
        var exception = Assert.ThrowsExactly<TestException>(() => hub.EnqueueForcedTransaction(
            ChainId, transaction.Bytes, transaction.Hash));
        StringAssert.Contains(exception.Message, "transaction collection exceeds limit");
        Assert.AreEqual((BigInteger)0, hub.GetPendingForcedCount(ChainId));
    }

    [TestMethod]
    public void ForcedInclusion_RejectsDuplicateSignerAccounts()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var transaction = RealTransaction(10, signerCount: 2, duplicateSigners: true);

        var exception = Assert.ThrowsExactly<TestException>(() => hub.EnqueueForcedTransaction(
            ChainId, transaction.Bytes, transaction.Hash));
        StringAssert.Contains(exception.Message, "duplicate transaction signer");
        Assert.AreEqual((BigInteger)0, hub.GetPendingForcedCount(ChainId));
    }

    [TestMethod]
    public void ReportCensorship_RecordsOnlyAtDeadlineWithoutPausingOrConsuming()
    {
        var (engine, hub, owner) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var tx = RealTransaction(73);
        var deadline = (int)hub.DeadlineSeconds!.Value;
        Assert.AreEqual((BigInteger)0, hub.EnqueueForcedTransaction(ChainId, tx.Bytes, tx.Hash));

        engine.SetTransactionSigners(TestEngine.Bob);
        engine.PersistingBlock.Advance(TimeSpan.FromSeconds(deadline - 1));
        Assert.IsFalse(hub.ReportCensorship(ChainId, 0));
        Assert.IsFalse(hub.IsCensorshipReported(ChainId, 0));

        engine.PersistingBlock.Advance(TimeSpan.FromSeconds(1));
        Assert.IsTrue(hub.ReportCensorship(ChainId, 0));
        Assert.IsTrue(hub.IsCensorshipReported(ChainId, 0));
        Assert.IsTrue(hub.IsActive(ChainId));
        Assert.IsFalse(hub.IsConsumed(ChainId, 0));
        Assert.AreEqual((BigInteger)0, hub.GetNextForcedNonce(ChainId));
        Assert.AreEqual((BigInteger)1, hub.GetPendingForcedCount(ChainId));
        Assert.ThrowsExactly<TestException>(() => hub.ReportCensorship(ChainId, 0));
        Assert.ThrowsExactly<TestException>(() => hub.PauseChain(ChainId));
        Assert.IsTrue(hub.IsActive(ChainId));

        engine.SetTransactionSigners(owner);
        hub.PauseChain(ChainId);
        Assert.IsFalse(hub.IsActive(ChainId));
    }

    [TestMethod]
    public void ForcedInclusion_FeeDefaultsToZeroAndOnlyOwnerCanSetIt()
    {
        var (engine, hub, owner) = Deploy();
        Assert.AreEqual((BigInteger)0, hub.Fee);

        engine.SetTransactionSigners(TestEngine.Bob);
        Assert.ThrowsExactly<TestException>(() => hub.Fee = 1);
        engine.SetTransactionSigners(owner);

        Assert.ThrowsExactly<TestException>(() => hub.Fee = -1);
        hub.Fee = long.MaxValue;
        Assert.AreEqual((BigInteger)long.MaxValue, hub.Fee);
        hub.Fee = 0;
        Assert.AreEqual((BigInteger)0, hub.Fee);
    }

    [TestMethod]
    public void ForcedInclusion_EnqueueChargesNativeGasAndInsufficientFundsRollBackQueue()
    {
        var (engine, hub, owner) = Deploy();
        const long fee = 100_000;
        hub.Fee = fee;
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var senderBefore = engine.Native.GAS.BalanceOf(owner);
        var transaction = RealTransaction(70);

        Assert.AreEqual((BigInteger)0, hub.EnqueueForcedTransaction(
            ChainId, transaction.Bytes, transaction.Hash));
        Assert.AreEqual(senderBefore - fee, engine.Native.GAS.BalanceOf(owner));
        Assert.AreEqual((BigInteger)fee, engine.Native.GAS.BalanceOf(hub.Hash));
        Assert.AreEqual((BigInteger)1, hub.GetPendingForcedCount(ChainId));

        engine.SetTransactionSigners(TestEngine.Bob);
        var bobBefore = engine.Native.GAS.BalanceOf(TestEngine.Bob.Account);
        var unfundedTransaction = RealTransaction(71);
        var exception = Assert.ThrowsExactly<TestException>(() => hub.EnqueueForcedTransaction(
            ChainId, unfundedTransaction.Bytes, unfundedTransaction.Hash));
        StringAssert.Contains(exception.Message, "GAS fee transfer failed");
        engine.SetTransactionSigners(owner);
        Assert.AreEqual(bobBefore, engine.Native.GAS.BalanceOf(TestEngine.Bob.Account));
        Assert.AreEqual((BigInteger)fee, engine.Native.GAS.BalanceOf(hub.Hash));
        Assert.AreEqual((BigInteger)1, hub.GetPendingForcedCount(ChainId));
        Assert.AreEqual((BigInteger)0, hub.GetNextForcedNonce(ChainId)); // next to consume (head)
        Assert.AreEqual(0, hub.GetForcedInclusion(ChainId, 1)!.Length);
    }

    [TestMethod]
    public void ForcedInclusion_RejectsNonGasAndIncorrectFeePayments()
    {
        var (engine, hub, owner) = Deploy();
        const long fee = 100_000;
        hub.Fee = fee;
        var gasBefore = engine.Native.GAS.BalanceOf(owner);
        var neoBefore = engine.Native.NEO.BalanceOf(owner);

        var nonGas = Assert.ThrowsExactly<TestException>(() =>
            engine.Native.NEO.Transfer(owner, hub.Hash, BigInteger.One));
        StringAssert.Contains(nonGas.Message, "only native GAS fees accepted");
        var incorrectFee = Assert.ThrowsExactly<TestException>(() =>
            engine.Native.GAS.Transfer(owner, hub.Hash, fee - 1));
        StringAssert.Contains(incorrectFee.Message, "unsolicited GAS transfer rejected");
        var unsolicitedExactFee = Assert.ThrowsExactly<TestException>(() =>
            engine.Native.GAS.Transfer(owner, hub.Hash, fee));
        StringAssert.Contains(unsolicitedExactFee.Message, "unsolicited GAS transfer rejected");
        Assert.AreEqual(gasBefore, engine.Native.GAS.BalanceOf(owner));
        Assert.AreEqual(neoBefore, engine.Native.NEO.BalanceOf(owner));
        Assert.AreEqual((BigInteger)0, engine.Native.GAS.BalanceOf(hub.Hash));
    }

    private static (byte[] Bytes, UInt256 Hash) LargeTransaction(int size)
    {
        var transaction = RealTransaction(
            72,
            attributes:
            [
                new Neo.Network.P2P.Payloads.OracleResponse
                {
                    Id = 1,
                    Code = Neo.Network.P2P.Payloads.OracleResponseCode.Success,
                    Result = new byte[36_798],
                },
            ]);
        var full = ParseNeoTransaction(transaction.Bytes);
        byte[] Serialize()
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
                ((Neo.IO.ISerializable)full).Serialize(writer);
            return stream.ToArray();
        }

        // Both script lengths use a three-byte varint in this size range, so the
        // serialized maximum gives a direct, independently measured fixed overhead.
        full.Script = new byte[ushort.MaxValue];
        var fixedLength = Serialize().Length - ushort.MaxValue;
        full.Script = new byte[size - fixedLength];
        var bytes = Serialize();
        Assert.AreEqual(size, bytes.Length);
        Assert.AreNotEqual(transaction.Hash, full.Hash,
            "changing Script must invalidate Neo core's cached transaction id");
        return (bytes, full.Hash);
    }

    private static void AssertCanonicalEntry(NeoHubRollupHub hub, ulong nonce, (byte[] Bytes, UInt256 Hash) transaction)
    {
        var entry = hub.GetForcedInclusion(ChainId, nonce);
        Assert.IsNotNull(entry);
        Assert.AreEqual(60 + transaction.Bytes.Length, entry.Length);
        Assert.AreEqual(transaction.Bytes.Length, BinaryPrimitives.ReadInt32LittleEndian(entry.AsSpan(52, 4)));
        CollectionAssert.AreEqual(transaction.Hash.GetSpan().ToArray(), entry.AsSpan(20, 32).ToArray());
        CollectionAssert.AreEqual(transaction.Bytes, entry.AsSpan(56, transaction.Bytes.Length).ToArray());
    }

    [TestMethod]
    [DataRow(65_475)] // 60 + tx = Neo core's maximum 65535-byte storage value.
    [DataRow(65_476)] // The first entry that needs a continuation value.
    public void ForcedInclusion_StorageValueBoundary_RoundTripsCanonicalEntry(int size)
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var transaction = LargeTransaction(size);
        Assert.AreEqual((BigInteger)0, hub.EnqueueForcedTransaction(
            ChainId, transaction.Bytes, transaction.Hash));
        AssertCanonicalEntry(hub, 0, transaction);
        var expectedBinding = new UInt256(QueueBinding(ChainId, 0, (0, transaction.Hash)));
        Assert.AreEqual(expectedBinding, hub.ComputeForcedQueueBinding(ChainId, 0, 1));
        Assert.IsFalse(hub.ReportCensorship(ChainId, 0));
    }

    [TestMethod]
    public void ForcedInclusion_EnqueueAcceptsExactMaximumAndBoundsObservedGas()
    {
        var (engine, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var maximum = LargeTransaction(Neo.Network.P2P.Payloads.Transaction.MaxTransactionSize);
        Assert.AreEqual((BigInteger)0, hub.EnqueueForcedTransaction(
            ChainId, maximum.Bytes, maximum.Hash));
        var maximumGas = engine.FeeConsumed.Value;
        Assert.IsTrue(maximumGas > 0);
        Console.WriteLine($"102400-byte forced-inclusion enqueue consumed {maximumGas} datoshi in NeoVM.");
        AssertCanonicalEntry(hub, 0, maximum);
        var expectedBinding = new UInt256(QueueBinding(ChainId, 0, (0, maximum.Hash)));
        Assert.AreEqual(expectedBinding, hub.ComputeForcedQueueBinding(ChainId, 0, 1));
        Assert.IsFalse(hub.ReportCensorship(ChainId, 0));

        var small = RealTransaction(73);
        engine.Fee = 100_000_000_000L;
        Assert.AreEqual((BigInteger)1, hub.EnqueueForcedTransaction(
            ChainId, small.Bytes, small.Hash));
        var requiredGas = engine.FeeConsumed.Value;
        Assert.IsTrue(requiredGas > 1);
        Console.WriteLine($"Small forced-inclusion enqueue consumed {requiredGas} datoshi in NeoVM.");

        engine.Fee = requiredGas - 1;
        var exception = Assert.ThrowsExactly<TestException>(() => hub.EnqueueForcedTransaction(
            ChainId, small.Bytes, small.Hash));
        Assert.AreEqual(Neo.VM.VMState.FAULT, exception.State);
        engine.Fee = 100_000_000_000L;
        Assert.AreEqual((BigInteger)2, hub.GetPendingForcedCount(ChainId));
        Assert.AreEqual((BigInteger)0, hub.GetNextForcedNonce(ChainId));
        Assert.AreEqual(0, hub.GetForcedInclusion(ChainId, 2)!.Length);

        engine.Fee = requiredGas;
        Assert.AreEqual((BigInteger)2, hub.EnqueueForcedTransaction(
            ChainId, small.Bytes, small.Hash));
        Assert.AreEqual((BigInteger)3, hub.GetPendingForcedCount(ChainId));
        Assert.AreEqual((BigInteger)0, hub.GetNextForcedNonce(ChainId));
    }

    private static byte[] ParserVector(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestingVectors", "neo_transaction_parser_vectors.hex");
        var line = File.ReadLines(path)
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .Select(line => line.Split('|'))
            .Single(parts => parts[0] == name);
        return Convert.FromHexString(line[3]);
    }

    private static Neo.Network.P2P.Payloads.Transaction ParseNeoTransaction(byte[] bytes)
    {
        var transaction = new Neo.Network.P2P.Payloads.Transaction
        {
            Signers = [],
            Attributes = [],
            Witnesses = [],
        };
        var reader = new Neo.IO.MemoryReader(bytes);
        ((Neo.IO.ISerializable)transaction).Deserialize(ref reader);
        Assert.AreEqual(bytes.Length, reader.Position);
        return transaction;
    }

    [TestMethod]
    [DataRow("nested_depth_3", true)]
    [DataRow("nested_depth_4", false)]
    [DataRow("duplicate_allowed_contracts", true)]
    [DataRow("duplicate_allowed_groups", true)]
    [DataRow("invalid_allowed_group", false)]
    [DataRow("invalid_witness_group", false)]
    [DataRow("invalid_called_by_group", false)]
    [DataRow("truncated", false)]
    [DataRow("noncanonical_varint", false)]
    public void RollupHub_TransactionParserGoldenVectors_MatchNeoCore(string name, bool accepted)
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var bytes = ParserVector(name);
        if (accepted)
        {
            var transaction = ParseNeoTransaction(bytes);
            Assert.AreEqual((BigInteger)0, hub.EnqueueForcedTransaction(ChainId, bytes, transaction.Hash));
            CollectionAssert.AreEqual(bytes,
                hub.GetForcedInclusion(ChainId, 0)!.AsSpan(56, bytes.Length).ToArray());
            return;
        }
        var expectedError = name switch
        {
            "nested_depth_4" => "witness condition nesting too deep",
            "invalid_allowed_group" or "invalid_witness_group" or "invalid_called_by_group" =>
                "Failed to decompress ECPoint",
            "truncated" => "truncated transaction",
            "noncanonical_varint" => "non-canonical transaction varint",
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
        // These shared fixtures end in witnessCount=1 and two empty script lengths.
        // Compute the identifier directly so malformed signers can still reach the target check.
        var expectedHash = new UInt256(SHA256.HashData(bytes.AsSpan(0, bytes.Length - 3)));
        var exception = Assert.ThrowsExactly<TestException>(() => hub.EnqueueForcedTransaction(
            ChainId, bytes, expectedHash));
        StringAssert.Contains(exception.Message, expectedError);
        Assert.AreEqual((BigInteger)0, hub.GetPendingForcedCount(ChainId));
    }

    [TestMethod]
    public void Consume_RequiresQueueHeadAndRollbackRestoresEveryManualConsumption()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var first = RealTransaction(21);
        var second = RealTransaction(22);
        hub.EnqueueForcedTransaction(ChainId, first.Bytes, first.Hash);
        hub.EnqueueForcedTransaction(ChainId, second.Bytes, second.Hash);

        var pair = new byte[64];
        first.Hash.GetSpan().CopyTo(pair);
        second.Hash.GetSpan().CopyTo(pair.AsSpan(32));
        var transactionRoot = new UInt256(Hash256(pair));
        var (commitment, messageHash, contextHash) = BuildCommitment(1, GenesisState, R(0x27));
        transactionRoot.GetSpan().CopyTo(commitment.AsSpan(OffTxRoot, 32));
        Hash256(BuildPublicInputsBuffer(commitment, messageHash, contextHash))
            .CopyTo(commitment.AsSpan(OffPublicInputHash, 32));
        hub.SubmitAndFinalizeBatch(commitment, messageHash, contextHash, 0u);

        var exception = Assert.ThrowsExactly<TestException>(() => hub.Consume(
            ChainId, 1, 1, new object[] { first.Hash }, 1));
        StringAssert.Contains(exception.Message, "forced transaction queue order");
        Assert.IsFalse(hub.IsConsumed(ChainId, 1));
        Assert.AreEqual((BigInteger)0, hub.GetNextForcedNonce(ChainId));
        Assert.AreEqual((BigInteger)2, hub.GetPendingForcedCount(ChainId));

        hub.Consume(ChainId, 1, 0, new object[] { second.Hash }, 0);
        Assert.AreEqual((BigInteger)1, hub.GetNextForcedNonce(ChainId));
        Assert.AreEqual((BigInteger)1, hub.GetPendingForcedCount(ChainId));
        hub.Consume(ChainId, 1, 1, new object[] { first.Hash }, 1);
        Assert.AreEqual((BigInteger)0, hub.GetPendingForcedCount(ChainId));

        hub.RevertBatch(ChainId, 1);
        Assert.AreEqual((BigInteger)0, hub.GetNextForcedNonce(ChainId));
        Assert.AreEqual((BigInteger)2, hub.GetPendingForcedCount(ChainId));
        Assert.IsFalse(hub.IsConsumed(ChainId, 0));
        Assert.IsFalse(hub.IsConsumed(ChainId, 1));
    }

    private static void AssertQueueUnchanged(NeoHubRollupHub hub, int pendingCount, ulong batchNumber = 1)
    {
        Assert.AreEqual((BigInteger)0, hub.GetNextForcedNonce(ChainId));
        Assert.AreEqual((BigInteger)pendingCount, hub.GetPendingForcedCount(ChainId));
        for (ulong nonce = 0; nonce < (ulong)pendingCount; nonce++)
            Assert.IsFalse(hub.IsConsumed(ChainId, nonce));
        Assert.AreEqual((BigInteger)0, hub.GetBatchStatus(ChainId, batchNumber));
        Assert.AreEqual((BigInteger)0, hub.GetLatestFinalizedBatchNumber(ChainId));
        Assert.AreEqual(GenesisStateRoot, hub.GetCanonicalStateRoot(ChainId));
        Assert.IsFalse(hub.IsBatchDAAvailable(ChainId, batchNumber));
        Assert.AreEqual(UInt256.Zero, hub.GetBatchDACommitment(ChainId, batchNumber));
    }

    [TestMethod]
    public void SubmitAndFinalizeBatchV2_MaliciousProver_RejectsAttackerQueueIdentity()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var queuedFirst = RealTransaction(1);
        var queuedSecond = RealTransaction(2);
        hub.EnqueueForcedTransaction(ChainId, queuedFirst.Bytes, queuedFirst.Hash);
        hub.EnqueueForcedTransaction(ChainId, queuedSecond.Bytes, queuedSecond.Hash);

        // The stub deliberately accepts proof bytes: this isolates the L1 storage check and does
        // not claim that an attacker can forge an SP1 proof. The queue identity must fail closed.
        var attackerFirst = RealTransaction(101);
        var attackerSecond = RealTransaction(102);
        var pair = attackerFirst.Hash.GetSpan().ToArray()
            .Concat(attackerSecond.Hash.GetSpan().ToArray()).ToArray();
        var attackerBinding = QueueBinding(
            ChainId, 0, (0, attackerFirst.Hash), (1, attackerSecond.Hash));
        var (commitment, messageHash, contextHash) = BuildCommitment(
            1, GenesisState, R(0x20), forcedInclusionCount: 2, txRoot: Hash256(pair),
            forcedQueueBinding: attackerBinding);
        Assert.ThrowsExactly<TestException>(() =>
            hub.SubmitAndFinalizeBatchV2(commitment, messageHash, contextHash, 2u));

        AssertQueueUnchanged(hub, 2);
    }

    [TestMethod]
    public void SubmitAndFinalizeBatchV2_RejectsEveryMismatchedQueueBindingAtomically()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var first = RealTransaction(1);
        var second = RealTransaction(2);
        var unrelated = RealTransaction(101);
        hub.EnqueueForcedTransaction(ChainId, first.Bytes, first.Hash);
        hub.EnqueueForcedTransaction(ChainId, second.Bytes, second.Hash);

        var wrongBindings = new[]
        {
            QueueBinding(ChainId, 0, (0, unrelated.Hash), (1, second.Hash)),
            QueueBinding(ChainId, 0, (0, first.Hash), (2, second.Hash)),
            QueueBinding(ChainId, 1, (1, first.Hash), (2, second.Hash)),
            R(0x77),
        };
        foreach (var binding in wrongBindings)
        {
            var (commitment, messageHash, contextHash) = BuildCommitment(
                1, GenesisState, R(0x20), forcedInclusionCount: 2, forcedQueueBinding: binding);
            Assert.ThrowsExactly<TestException>(() =>
                hub.SubmitAndFinalizeBatchV2(commitment, messageHash, contextHash, 2u));
            AssertQueueUnchanged(hub, 2);
        }
    }

    [TestMethod]
    public void SubmitAndFinalizeBatchV2_ConsumesContiguousQueueAndV1CannotAdvanceIt()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);

        var first = RealTransaction(1);
        var second = RealTransaction(2);
        hub.EnqueueForcedTransaction(ChainId, first.Bytes, first.Hash);
        hub.EnqueueForcedTransaction(ChainId, second.Bytes, second.Hash);
        Assert.AreEqual((BigInteger)2, hub.GetPendingForcedCount(ChainId));

        var (legacy, legacyMessage, legacyContext) = BuildCommitment(
            1, GenesisState, R(0x20), forcedInclusionCount: 2);
        Assert.ThrowsExactly<TestException>(() =>
            hub.SubmitAndFinalizeBatch(legacy, legacyMessage, legacyContext, 2u));
        AssertQueueUnchanged(hub, 2);

        var binding = QueueBinding(ChainId, 0, (0, first.Hash), (1, second.Hash));
        Assert.AreEqual(new UInt256(binding), hub.ComputeForcedQueueBinding(ChainId, 0, 2));
        var (c, l1msg, blkctx) = BuildCommitment(
            1, GenesisState, R(0x20), forcedInclusionCount: 2, forcedQueueBinding: binding);
        hub.SubmitAndFinalizeBatchV2(c, l1msg, blkctx, 2u);
        Assert.AreEqual((BigInteger)0, hub.GetPendingForcedCount(ChainId));
        Assert.AreEqual((BigInteger)2, hub.GetNextForcedNonce(ChainId));
        Assert.AreEqual((BigInteger)3, hub.GetBatchStatus(ChainId, 1));
        Assert.IsTrue(hub.IsConsumed(ChainId, 0));
        Assert.IsTrue(hub.IsConsumed(ChainId, 1));
    }

    [TestMethod]
    public void ComputeForcedQueueBinding_RejectsUnderflowAndBatchLimit()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var empty = QueueBinding(ChainId, 0);
        Assert.AreEqual(new UInt256(empty), hub.ComputeForcedQueueBinding(ChainId, 0, 0));
        Assert.ThrowsExactly<TestException>(() => hub.ComputeForcedQueueBinding(ChainId, 1, 0));
        Assert.ThrowsExactly<TestException>(() => hub.ComputeForcedQueueBinding(ChainId, 0, 1));
        Assert.ThrowsExactly<TestException>(() => hub.ComputeForcedQueueBinding(ChainId, 0, 257));

        var first = RealTransaction(1);
        hub.EnqueueForcedTransaction(ChainId, first.Bytes, first.Hash);
        var expected = QueueBinding(ChainId, 0, (0, first.Hash));
        Assert.AreEqual(new UInt256(expected), hub.ComputeForcedQueueBinding(ChainId, 0, 1));
        Assert.ThrowsExactly<TestException>(() => hub.ComputeForcedQueueBinding(ChainId, 1, 1));
    }

    [TestMethod]
    public void SubmitAndFinalizeBatchV2_AcceptsTheSharedCanonicalEncodingVector()
    {
        // The shared 384-byte V2 preimage is also checked by BatchSerializer and the Rust lane.
        var (engine, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId, securityLevel: 1), new UInt256(R(0x10))); // Settled accepts Multisig

        var commitment = BuildSharedVectorCommitment(Hex(CanonicalPublicInputHashHex));
        hub.SubmitAndFinalizeBatchV2(commitment, R(0xB1), R(0xC2), 0u);

        Assert.AreEqual((BigInteger)3, hub.GetBatchStatus(ChainId, 1));
        Assert.AreEqual(new UInt256(R(0xA1)), hub.GetCanonicalStateRoot(ChainId));
    }

    [TestMethod]
    public void SubmitAndFinalizeBatch_RejectsTheSwappedPublicInputEncoding()
    {
        // The pre-fix contract copied the header straight through (daCommitment at 252) and
        // appended l1MessageHash at 284, so it accepted commitments carrying the swapped digest
        // and rejected canonical ones. Both directions must now fail closed.
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId, securityLevel: 1), new UInt256(R(0x10)));

        var swapped = BuildSharedVectorCommitment(Hex(SwappedPublicInputHashHex));
        Assert.ThrowsExactly<TestException>(
            () => hub.SubmitAndFinalizeBatch(swapped, R(0xB1), R(0xC2), 0u));
    }

    [TestMethod]
    public void SubmitAndFinalizeBatch_RejectsBatchWhenVerifierRejects()
    {
        var (_, hub, _) = Deploy(verifierAccepts: false);
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);

        var (c, l1msg, blkctx) = BuildCommitment(1, GenesisState, R(0x20), proofType: 3);

        Assert.ThrowsExactly<TestException>(() =>
            hub.SubmitAndFinalizeBatch(c, l1msg, blkctx, 0u));
        Assert.AreEqual((BigInteger)0, hub.GetLatestFinalizedBatchNumber(ChainId));
    }

    [TestMethod]
    public void SubmitAndFinalizeBatch_RejectsProofTypeBelowChainSecurityLevel()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId, securityLevel: 3), GenesisStateRoot); // Validity ⇒ ZK only

        var (c, l1msg, blkctx) = BuildCommitment(1, GenesisState, R(0x20), proofType: 1); // Multisig

        Assert.ThrowsExactly<TestException>(() =>
            hub.SubmitAndFinalizeBatch(c, l1msg, blkctx, 0u));
    }

    [TestMethod]
    public void SubmitBatch_RejectsOptimisticBatchWithoutChallengeWindow()
    {
        // The optimistic state machine (window, bonds, deadline finalization) is not wired in this
        // contract, so both settlement entries refuse optimistic batches instead of finalizing
        // them unprotected.
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId, securityLevel: 2), GenesisStateRoot); // Optimistic

        var (c, l1msg, blkctx) = BuildCommitment(1, GenesisState, R(0x20), proofType: 2);

        Assert.ThrowsExactly<TestException>(() => hub.SubmitBatch(c, l1msg, blkctx, 0u));
    }

    [TestMethod]
    public void SubmitAndFinalizeBatch_AtomicExecution_Success()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);

        var postState = R(0x20);
        var postStateRoot = new UInt256(postState);
        var (c, l1msg, blkctx) = BuildCommitment(1, GenesisState, postState, proofType: 3);

        // Submit and finalize atomically in 1 transaction!
        hub.SubmitAndFinalizeBatch(c, l1msg, blkctx, 0u);

        // Check finalized state
        Assert.AreEqual((BigInteger)3, hub.GetBatchStatus(ChainId, 1));
        Assert.AreEqual((BigInteger)1, hub.GetLatestFinalizedBatchNumber(ChainId));
        Assert.AreEqual(postStateRoot, hub.GetCanonicalStateRoot(ChainId));

        // Check DA availability recorded internally
        Assert.IsTrue(hub.IsBatchDAAvailable(ChainId, 1));
        Assert.AreEqual(new UInt256(R(0xDA)), hub.GetBatchDACommitment(ChainId, 1));
    }

    [TestMethod]
    public void SubmitAndFinalizeBatch_RejectsOptimisticBatch()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId, securityLevel: 2), GenesisStateRoot);

        var (c, l1msg, blkctx) = BuildCommitment(1, GenesisState, R(0x20), proofType: 2); // ProofTypeOptimistic = 2

        Assert.ThrowsExactly<TestException>(() =>
            hub.SubmitAndFinalizeBatch(c, l1msg, blkctx, 0u));
    }

    [TestMethod]
    public void SubmitBatch_TwoStepFlow_Success()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);

        var postState = R(0x20);
        var postStateRoot = new UInt256(postState);
        var (c, l1msg, blkctx) = BuildCommitment(1, GenesisState, postState, proofType: 3);

        // Step 1: Submit batch
        hub.SubmitBatch(c, l1msg, blkctx, 0u);
        Assert.AreEqual((BigInteger)1, hub.GetBatchStatus(ChainId, 1)); // StatusPending
        Assert.AreEqual((BigInteger)0, hub.GetLatestFinalizedBatchNumber(ChainId));

        // Step 2: Finalize batch
        hub.FinalizeBatch(ChainId, 1);
        Assert.AreEqual((BigInteger)3, hub.GetBatchStatus(ChainId, 1)); // StatusFinalized
        Assert.AreEqual((BigInteger)1, hub.GetLatestFinalizedBatchNumber(ChainId));
        Assert.AreEqual(postStateRoot, hub.GetCanonicalStateRoot(ChainId));
    }

    [TestMethod]
    public void PublishGatewayGlobalRoot_HappyPath_AdvancesWatermarkAndStoresRoot()
    {
        var sharedBridgeHash = UInt160.Parse("0x" + new string('7', 40));
        var engine = new TestEngine(true);
        engine.Fee = 100_000_000_000L;
        var owner = engine.Sender;
        engine.FromHash<StubVerifier>(VerifierHash, mock =>
        {
            mock.Setup(v => v.VerifyProof(It.IsAny<byte[]>())).Returns(true);
            mock.Setup(v => v.VerifyZkProof(
                    It.IsAny<BigInteger?>(),
                    It.IsAny<byte[]?>(),
                    It.IsAny<byte[]?>(),
                    It.IsAny<byte[]?>()))
                .Returns(true);
        }, checkExistence: false);
        engine.FromHash<StubSharedBridge>(sharedBridgeHash, mock =>
            mock.Setup(b => b.PublishMessageRoots(
                    It.IsAny<BigInteger?>(),
                    It.IsAny<BigInteger?>(),
                    It.IsAny<UInt256?>(),
                    It.IsAny<UInt256?>())),
            checkExistence: false);

        var hub = engine.Deploy<NeoHubRollupHub>(NeoHubRollupHub.Nef, NeoHubRollupHub.Manifest,
            new object[] { owner, VerifierHash });
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        hub.SharedBridge = sharedBridgeHash;

        var (c, l1msg, blkctx) = BuildCommitment(1, GenesisState, R(0x20), proofType: 3);
        hub.SubmitAndFinalizeBatch(c, l1msg, blkctx, 0u);
        Assert.AreEqual((BigInteger)0, hub.GetGatewayFinalizedThrough(ChainId));

        var references = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(references.AsSpan(0, 4), ChainId);
        BinaryPrimitives.WriteUInt64LittleEndian(references.AsSpan(4, 8), 1);
        var commitmentRoot = new UInt256(Hash256(c));
        var globalRoot = new UInt256(R(0xEE));
        var vk = new UInt256(R(0xA1));
        var replay = new UInt256(R(0xD1));

        Assert.IsTrue(hub.PublishGatewayGlobalRoot(
            42,
            references,
            globalRoot,
            commitmentRoot,
            1,
            2,
            1,
            vk,
            replay,
            [0xCA, 0xFE]));

        Assert.AreEqual((BigInteger)1, hub.GetGatewayFinalizedThrough(ChainId));
        Assert.AreEqual(globalRoot, hub.GetGlobalRoot(42));
        Assert.AreNotEqual(UInt256.Zero, hub.GetGlobalRootProofInputHash(42));
    }

    /// <summary>
    /// Level-by-level mirror of the Gateway frontier fold (the structure the Rust gateway
    /// guest uses). Anchored to the shared third-implementation vector, then used as the
    /// expected-root oracle for the 3-constituent end-to-end test below.
    /// </summary>
    private static byte[] MirrorFold(byte[][] leaves, bool promoteOdd)
    {
        var level = leaves.Select(l => (byte[])l).ToArray();
        while (level.Length > 1)
        {
            var next = new List<byte[]>();
            for (var i = 0; i < level.Length; i += 2)
            {
                if (i + 1 < level.Length)
                {
                    var pair = level[i].Concat(level[i + 1]).ToArray();
                    next.Add(Hash256(pair));
                }
                else
                {
                    // Odd node: promoted as-is, or Bitcoin-style duplicated.
                    next.Add(promoteOdd ? level[i] : Hash256(level[i].Concat(level[i]).ToArray()));
                }
            }
            level = next.ToArray();
        }
        return level[0];
    }

    [TestMethod]
    public void GatewayFrontierMirrorFold_MatchesTheSharedVector()
    {
        // The contract folds the SAME leaves two ways: constituent commitments with
        // odd-node DUPLICATION, global message roots with odd-node PROMOTION. The Rust
        // gateway guest implements both (merkle_root_duplicate_odd / merkle_root_promote_odd).
        // The asymmetry is invisible to a single-constituent test — both folds return the
        // leaf — so the shared vector uses THREE leaves (the smallest odd count where the
        // two folds diverge).
        var leaves = new[]
        {
            CanonicalEncodingVectors.GatewayLeaf0(),
            CanonicalEncodingVectors.GatewayLeaf1(),
            CanonicalEncodingVectors.GatewayLeaf2(),
        };

        var duplicateRoot = MirrorFold(leaves, promoteOdd: false);
        Assert.AreEqual(
            Convert.ToHexString(CanonicalEncodingVectors.GatewayRootDuplicateOdd()),
            Convert.ToHexString(duplicateRoot),
            "the mirror's duplicate-odd fold must reproduce the shared vector");

        var promoteRoot = MirrorFold(leaves, promoteOdd: true);
        Assert.AreEqual(
            Convert.ToHexString(CanonicalEncodingVectors.GatewayRootPromoteOdd()),
            Convert.ToHexString(promoteRoot),
            "the mirror's promote-odd fold must reproduce the shared vector");

        Assert.AreNotEqual(
            Convert.ToHexString(duplicateRoot),
            Convert.ToHexString(promoteRoot),
            "control: with three leaves the two folds MUST differ — if they equal, this "
            + "vector has stopped pinning the asymmetry");
    }

    [TestMethod]
    public void PublishGatewayGlobalRoot_ThreeConstituents_FoldsAsymmetrically()
    {
        // End-to-end: the deployed contract rebuilds BOTH roots through its incremental
        // frontier and must accept exactly the mirror-computed (shared-vector-anchored)
        // values. Three constituents is the smallest count where duplicate-odd and
        // promote-odd diverge, so passing the WRONG fold's root as either argument must
        // fault — that is the negative control proving the contract really implements the
        // asymmetric fold rather than agreeing with the oracle by coincidence.
        var sharedBridgeHash = UInt160.Parse("0x" + new string('7', 40));
        var engine = new TestEngine(true);
        engine.Fee = 100_000_000_000L;
        var owner = engine.Sender;
        engine.FromHash<StubVerifier>(VerifierHash, mock =>
        {
            mock.Setup(v => v.VerifyProof(It.IsAny<byte[]>())).Returns(true);
            mock.Setup(v => v.VerifyZkProof(
                    It.IsAny<BigInteger?>(),
                    It.IsAny<byte[]?>(),
                    It.IsAny<byte[]?>(),
                    It.IsAny<byte[]?>()))
                .Returns(true);
        }, checkExistence: false);
        engine.FromHash<StubSharedBridge>(sharedBridgeHash, mock =>
            mock.Setup(b => b.PublishMessageRoots(
                    It.IsAny<BigInteger?>(),
                    It.IsAny<BigInteger?>(),
                    It.IsAny<UInt256?>(),
                    It.IsAny<UInt256?>())),
            checkExistence: false);

        var hub = engine.Deploy<NeoHubRollupHub>(NeoHubRollupHub.Nef, NeoHubRollupHub.Manifest,
            new object[] { owner, VerifierHash });
        hub.SharedBridge = sharedBridgeHash;

        var chainIds = new[] { 1101u, 1102u, 1103u };
        var commitments = new byte[3][];
        for (var i = 0; i < chainIds.Length; i++)
        {
            hub.RegisterChain(chainIds[i], BuildChainConfig(chainIds[i]), GenesisStateRoot);
            var (c, l1msg, blkctx) = BuildCommitmentForChain(chainIds[i], 1, GenesisState, R(0x20));
            hub.SubmitAndFinalizeBatch(c, l1msg, blkctx, 0u);
            commitments[i] = c;
        }

        // Frontier leaves, exactly as RecordGatewayFinalizedBatch derives them:
        // commitment leaf = double-SHA256(commitment); message leaf = l2ToL2 root (R(0xEE)).
        var commitmentLeaves = commitments.Select(Hash256).ToArray();
        var messageLeaves = new[] { R(0xEE), R(0xEE), R(0xEE) };

        var expectedCommitmentRoot = new UInt256(MirrorFold(commitmentLeaves, promoteOdd: false));
        var expectedGlobalRoot = new UInt256(MirrorFold(messageLeaves, promoteOdd: true));

        var references = new byte[36];
        for (var i = 0; i < chainIds.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(references.AsSpan(i * 12, 4), chainIds[i]);
            BinaryPrimitives.WriteUInt64LittleEndian(references.AsSpan(i * 12 + 4, 8), 1UL);
        }

        var vk = new UInt256(R(0xA1));
        var replay = new UInt256(R(0xD1));

        Assert.IsTrue(hub.PublishGatewayGlobalRoot(
            42, references, expectedGlobalRoot, expectedCommitmentRoot, 3,
            2, 1, vk, replay, [0xCA, 0xFE]),
            "the contract's frontier must accept the shared-vector-anchored mirror roots");

        for (var i = 0; i < chainIds.Length; i++)
            Assert.AreEqual((BigInteger)1, hub.GetGatewayFinalizedThrough(chainIds[i]),
                $"watermark must advance for chain {chainIds[i]}");
        Assert.AreEqual(expectedGlobalRoot, hub.GetGlobalRoot(42));

        // NEGATIVE CONTROL 1: the duplicate-odd root is NOT the global message root.
        // A fresh epoch with the folds swapped must fault on the message-root assert.
        Assert.ThrowsExactly<TestException>(() =>
            hub.PublishGatewayGlobalRoot(
                43, references, expectedCommitmentRoot, expectedCommitmentRoot, 3,
                2, 1, vk, replay, [0xCA, 0xFE]),
            "passing the duplicate-odd fold as the global root must fault — the contract "
            + "promotes odd message leaves, and with three constituents the two folds differ");

        // NEGATIVE CONTROL 2: the promote-odd root is NOT the commitments root.
        Assert.ThrowsExactly<TestException>(() =>
            hub.PublishGatewayGlobalRoot(
                44, references, expectedGlobalRoot, expectedGlobalRoot, 3,
                2, 1, vk, replay, [0xCA, 0xFE]),
            "passing the promote-odd fold as the commitments root must fault — the contract "
            + "duplicates odd commitment leaves");
    }

    /// <summary>BuildCommitment variant that takes the chain id (the shared builder hardcodes
    /// <see cref="ChainId"/> into the commitment header, which SubmitBatchCore reads back).</summary>
    private static (byte[] commitment, byte[] l1msg, byte[] blkctx) BuildCommitmentForChain(
        uint chainId, ulong batch, byte[] preState, byte[] postState, byte proofType = 3)
    {
        var proof = new byte[] { 0x01, 0x02, 0x03 };
        var c = new byte[ProofBytesOffset + proof.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(c.AsSpan(OffChainId, 4), chainId);
        BinaryPrimitives.WriteUInt64LittleEndian(c.AsSpan(OffBatch, 8), batch);
        BinaryPrimitives.WriteUInt64LittleEndian(c.AsSpan(OffFirstBlock, 8), (batch - 1) * 10 + 1);
        BinaryPrimitives.WriteUInt64LittleEndian(c.AsSpan(OffLastBlock, 8), batch * 10);
        preState.CopyTo(c.AsSpan(OffPreState, 32));
        postState.CopyTo(c.AsSpan(OffPostState, 32));
        R(0xAA).CopyTo(c.AsSpan(OffTxRoot, 32));
        R(0xBB).CopyTo(c.AsSpan(OffReceiptRoot, 32));
        R(0xCC).CopyTo(c.AsSpan(OffWithdrawal, 32));
        R(0xDD).CopyTo(c.AsSpan(OffL2ToL1, 32));
        R(0xEE).CopyTo(c.AsSpan(OffL2ToL2, 32));
        R(0xDA).CopyTo(c.AsSpan(OffDaCommitment, 32));
        c[OffProofType] = proofType;
        BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(OffProofLen, 4), proof.Length);
        proof.CopyTo(c.AsSpan(ProofBytesOffset, proof.Length));

        var l1msg = new byte[32];
        var blkctx = new byte[32];
        var pubInputHash = Hash256(BuildPublicInputsBuffer(c, l1msg, blkctx, 0));
        pubInputHash.CopyTo(c.AsSpan(OffPublicInputHash, 32));
        return (c, l1msg, blkctx);
    }

    [TestMethod]
    public void LockGovernance_IsOneTimeAndBlocksOwnerSelfService()
    {
        var (_, hub, owner) = Deploy();
        var config = BuildChainConfig(ChainId);
        hub.RegisterChain(ChainId, config, GenesisStateRoot);
        hub.SharedBridge = VerifierHash; // any non-zero target satisfies the wiring precondition

        // Lock requires the governance controller wired first.
        Assert.ThrowsExactly<TestException>(() => hub.LockGovernance());
        hub.GovernanceController = VerifierHash;

        hub.LockGovernance();
        Assert.IsTrue(hub.IsGovernanceLocked!.Value);

        // Irreversible.
        Assert.ThrowsExactly<TestException>(() => hub.LockGovernance());

        // Post-lock the bootstrap owner can no longer self-service.
        Assert.ThrowsExactly<TestException>(() => hub.Owner = owner);
        Assert.ThrowsExactly<TestException>(() => hub.GovernanceController = owner);
        Assert.ThrowsExactly<TestException>(() => hub.SharedBridge = owner);
    }

    [TestMethod]
    public void RevertBatch_PendingBatch_DiscardsSlotForReplacement()
    {
        var (_, hub, owner) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);

        var postState = R(0x20);
        var (c, l1msg, blkctx) = BuildCommitment(1, GenesisState, postState, proofType: 3);
        hub.SubmitBatch(c, l1msg, blkctx, 0u);
        Assert.AreEqual((BigInteger)1, hub.GetBatchStatus(ChainId, 1)); // StatusPending

        hub.RevertBatch(ChainId, 1);
        Assert.AreEqual((BigInteger)4, hub.GetBatchStatus(ChainId, 1)); // StatusReverted
        Assert.AreEqual((BigInteger)0, hub.GetLatestFinalizedBatchNumber(ChainId));

        // The slot is free for a replacement batch 1.
        var replacement = R(0x2A);
        var (c2, l1msg2, blkctx2) = BuildCommitment(1, GenesisState, replacement, proofType: 3);
        hub.SubmitAndFinalizeBatch(c2, l1msg2, blkctx2, 0u);
        Assert.AreEqual((BigInteger)3, hub.GetBatchStatus(ChainId, 1)); // StatusFinalized
        Assert.AreEqual(new UInt256(replacement), hub.GetCanonicalStateRoot(ChainId));
    }

    [TestMethod]
    public void RevertBatch_LatestFinalized_RestoresPreStateRoot()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);

        var postState = R(0x20);
        var (c, l1msg, blkctx) = BuildCommitment(1, GenesisState, postState, proofType: 3);
        hub.SubmitAndFinalizeBatch(c, l1msg, blkctx, 0u);
        Assert.AreEqual((BigInteger)1, hub.GetLatestFinalizedBatchNumber(ChainId));

        hub.RevertBatch(ChainId, 1);
        Assert.AreEqual((BigInteger)4, hub.GetBatchStatus(ChainId, 1)); // StatusReverted
        Assert.AreEqual((BigInteger)0, hub.GetLatestFinalizedBatchNumber(ChainId));
        // Canonical root rewinds to the reverted batch's pre-state (== genesis for batch 1).
        Assert.AreEqual(GenesisStateRoot, hub.GetCanonicalStateRoot(ChainId));
    }

    [TestMethod]
    public void RevertBatch_GatewayPublishedBatch_IsIrreversible()
    {
        var sharedBridgeHash = UInt160.Parse("0x" + new string('7', 40));
        var engine = new TestEngine(true);
        engine.Fee = 100_000_000_000L;
        engine.FromHash<StubVerifier>(VerifierHash, mock =>
        {
            mock.Setup(v => v.VerifyProof(It.IsAny<byte[]>())).Returns(true);
            mock.Setup(v => v.VerifyZkProof(
                    It.IsAny<BigInteger?>(),
                    It.IsAny<byte[]?>(),
                    It.IsAny<byte[]?>(),
                    It.IsAny<byte[]?>()))
                .Returns(true);
        }, checkExistence: false);
        engine.FromHash<StubSharedBridge>(sharedBridgeHash, mock =>
            mock.Setup(b => b.PublishMessageRoots(
                    It.IsAny<BigInteger?>(),
                    It.IsAny<BigInteger?>(),
                    It.IsAny<UInt256?>(),
                    It.IsAny<UInt256?>())),
            checkExistence: false);
        var hub = engine.Deploy<NeoHubRollupHub>(NeoHubRollupHub.Nef, NeoHubRollupHub.Manifest,
            new object[] { engine.Sender, VerifierHash });
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        hub.SharedBridge = sharedBridgeHash;
        var (c, l1msg, blkctx) = BuildCommitment(1, GenesisState, R(0x20), proofType: 3);
        hub.SubmitAndFinalizeBatch(c, l1msg, blkctx, 0u);

        // Publish the epoch to the Gateway (advances the per-chain watermark past batch 1).
        var references = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(references.AsSpan(0, 4), ChainId);
        BinaryPrimitives.WriteUInt64LittleEndian(references.AsSpan(4, 8), 1);
        hub.PublishGatewayGlobalRoot(
            42, references, new UInt256(R(0xEE)), new UInt256(Hash256(c)), 1, 2, 1,
            new UInt256(R(0xA1)), new UInt256(R(0xD1)), [0xCA, 0xFE]);
        Assert.AreEqual((BigInteger)1, hub.GetGatewayFinalizedThrough(ChainId));

        Assert.ThrowsExactly<TestException>(() => hub.RevertBatch(ChainId, 1));
        Assert.AreEqual((BigInteger)3, hub.GetBatchStatus(ChainId, 1)); // still finalized
    }

    [TestMethod]
    public void RevertBatch_NonLatestFinalizedBatch_IsRejected()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var (c1, l1msg1, blkctx1) = BuildCommitment(1, GenesisState, R(0x20), proofType: 3);
        hub.SubmitAndFinalizeBatch(c1, l1msg1, blkctx1, 0u);
        var (c2, l1msg2, blkctx2) = BuildCommitment(2, R(0x20), R(0x30), proofType: 3);
        hub.SubmitAndFinalizeBatch(c2, l1msg2, blkctx2, 0u);

        // Batch 1 is no longer the latest finalized batch — reverting it would break the
        // canonical-root chain (batch 2's pre-state points at batch 1's post-state).
        Assert.ThrowsExactly<TestException>(() => hub.RevertBatch(ChainId, 1));
        Assert.AreEqual((BigInteger)2, hub.GetLatestFinalizedBatchNumber(ChainId));
    }

    [TestMethod]
    public void LockGovernance_PostLock_OwnerCannotRevertDirectly()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        // Submit while the governance controller is unwired (pause check skipped), then wire
        // the controller + bridge and lock.
        var (cL, mL, bL) = BuildCommitment(1, GenesisState, R(0x20), proofType: 3);
        hub.SubmitAndFinalizeBatch(cL, mL, bL, 0u);
        hub.GovernanceController = VerifierHash;
        hub.SharedBridge = VerifierHash;
        hub.LockGovernance();

        // Post-lock the bootstrap owner's witness no longer authorizes reverts — the relayed
        // council proposal (witnessed by the GovernanceController contract) is the only path.
        Assert.ThrowsExactly<TestException>(() => hub.RevertBatch(ChainId, 1));
        Assert.AreEqual((BigInteger)1, hub.GetLatestFinalizedBatchNumber(ChainId));
    }

    [TestMethod]
    public void RevertBatch_UnknownBatch_IsRejected()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        Assert.ThrowsExactly<TestException>(() => hub.RevertBatch(ChainId, 9));
    }

    [TestMethod]
    public void RevertBatch_RestoresConsumedForcedTransactions()
    {
        // Anti-censorship (doc.md §15): reverting a batch must return its consumed forced
        // transactions to the pending queue, so a governance rollback cannot silence users.
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);

        var first = RealTransaction(1);
        var second = RealTransaction(2);
        hub.EnqueueForcedTransaction(ChainId, first.Bytes, first.Hash);
        hub.EnqueueForcedTransaction(ChainId, second.Bytes, second.Hash);
        Assert.AreEqual((BigInteger)2, hub.GetPendingForcedCount(ChainId));

        var binding = QueueBinding(ChainId, 0, (0, first.Hash), (1, second.Hash));
        var postState = R(0x20);
        var (c, l1msg, blkctx) = BuildCommitment(1, GenesisState, postState, proofType: 3,
            forcedInclusionCount: 2, forcedQueueBinding: binding);
        hub.SubmitAndFinalizeBatchV2(c, l1msg, blkctx, 2u);
        Assert.AreEqual((BigInteger)0, hub.GetPendingForcedCount(ChainId)); // consumed

        hub.RevertBatch(ChainId, 1);
        Assert.AreEqual((BigInteger)2, hub.GetPendingForcedCount(ChainId)); // restored
        Assert.AreEqual((BigInteger)0, hub.GetNextForcedNonce(ChainId));    // head rewound

        // The replacement batch can re-consume the restored transactions.
        var replacement = R(0x30);
        var (c2, l1msg2, blkctx2) = BuildCommitment(1, GenesisState, replacement, proofType: 3,
            forcedInclusionCount: 2, forcedQueueBinding: binding);
        hub.SubmitAndFinalizeBatchV2(c2, l1msg2, blkctx2, 2u);
        Assert.AreEqual((BigInteger)0, hub.GetPendingForcedCount(ChainId));
        Assert.AreEqual(new UInt256(replacement), hub.GetCanonicalStateRoot(ChainId));
        Assert.IsTrue(hub.IsConsumed(ChainId, 0));
        Assert.IsTrue(hub.IsConsumed(ChainId, 1));
    }

    [TestMethod]
    public void RevertBatch_RestoresConsumedFlagsForEveryRestoredNonce()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var first = RealTransaction(11);
        var second = RealTransaction(12);
        hub.EnqueueForcedTransaction(ChainId, first.Bytes, first.Hash);
        hub.EnqueueForcedTransaction(ChainId, second.Bytes, second.Hash);
        var binding = QueueBinding(ChainId, 0, (0, first.Hash), (1, second.Hash));
        var postState = R(0x21);
        var (commitment, messageHash, contextHash) = BuildCommitment(
            1, GenesisState, postState, forcedInclusionCount: 2, forcedQueueBinding: binding);
        hub.SubmitAndFinalizeBatchV2(commitment, messageHash, contextHash, 2u);
        Assert.IsTrue(hub.IsConsumed(ChainId, 0));
        Assert.IsTrue(hub.IsConsumed(ChainId, 1));

        hub.RevertBatch(ChainId, 1);

        Assert.IsFalse(hub.IsConsumed(ChainId, 0));
        Assert.IsFalse(hub.IsConsumed(ChainId, 1));
        Assert.AreEqual((BigInteger)2, hub.GetPendingForcedCount(ChainId));
    }

    [TestMethod]
    public void RevertBatch_LatestFinalizedWithPendingSuccessor_RequiresNewestFirst()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var transaction = RealTransaction(13);
        hub.EnqueueForcedTransaction(ChainId, transaction.Bytes, transaction.Hash);
        var binding = QueueBinding(ChainId, 0, (0, transaction.Hash));
        var postState = R(0x22);
        var (finalized, messageHash, contextHash) = BuildCommitment(
            1, GenesisState, postState, forcedInclusionCount: 1, forcedQueueBinding: binding);
        hub.SubmitAndFinalizeBatchV2(finalized, messageHash, contextHash, 1u);
        var (pending, pendingMessageHash, pendingContextHash) = BuildCommitment(
            2, postState, R(0x32));
        hub.SubmitBatch(pending, pendingMessageHash, pendingContextHash, 0u);

        Assert.ThrowsExactly<TestException>(() => hub.RevertBatch(ChainId, 1));
        Assert.AreEqual((BigInteger)1, hub.GetLatestFinalizedBatchNumber(ChainId));
        Assert.AreEqual(new UInt256(postState), hub.GetCanonicalStateRoot(ChainId));
        Assert.AreEqual((BigInteger)1, hub.GetBatchStatus(ChainId, 2));
        Assert.IsTrue(hub.IsConsumed(ChainId, 0));

        hub.RevertBatch(ChainId, 2);
        hub.RevertBatch(ChainId, 1);
        Assert.IsFalse(hub.IsConsumed(ChainId, 0));
        Assert.AreEqual((BigInteger)0, hub.GetNextForcedNonce(ChainId));
    }

    [TestMethod]
    public void SubmitAndFinalizeBatchV2_FinalizesIdenticalPendingZkFrontRun_H1_AndRejectsTrailingBytes_H2()
    {
        var (_, hub, _) = Deploy();
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        var postState = R(0x20);
        var (c, l1msg, blkctx) = BuildCommitment(
            1, GenesisState, postState, proofType: 3, forcedQueueBinding: QueueBinding(ChainId, 0));

        // H2: trailing byte on commitment must be rejected.
        var padded = c.Concat(new byte[] { 0xFF }).ToArray();
        Assert.ThrowsExactly<TestException>(() => hub.SubmitAndFinalizeBatchV2(padded, l1msg, blkctx, 0u));

        // H1: unprivileged front-runner parks the identical ZK commitment in StatusPending.
        hub.SubmitBatchV2(c, l1msg, blkctx, 0u);
        Assert.AreEqual((BigInteger)1, hub.GetBatchStatus(ChainId, 1));

        // Sequencer's SubmitAndFinalizeBatchV2 still succeeds atomically without owner intervention.
        hub.SubmitAndFinalizeBatchV2(c, l1msg, blkctx, 0u);
        Assert.AreEqual((BigInteger)3, hub.GetBatchStatus(ChainId, 1));
        Assert.AreEqual(new UInt256(postState), hub.GetCanonicalStateRoot(ChainId));
    }

    [TestMethod]
    public void PublishGatewayGlobalRoot_EnforcesContiguity_AndIdempotentRetry_H5()
    {
        var sharedBridgeHash = UInt160.Parse("0x" + new string('7', 40));
        var engine = new TestEngine(true);
        engine.Fee = 100_000_000_000L;
        engine.FromHash<StubVerifier>(VerifierHash, mock =>
        {
            mock.Setup(v => v.VerifyProof(It.IsAny<byte[]>())).Returns(true);
            mock.Setup(v => v.VerifyZkProof(
                It.IsAny<BigInteger?>(), It.IsAny<byte[]?>(), It.IsAny<byte[]?>(), It.IsAny<byte[]?>()))
                .Returns(true);
        }, checkExistence: false);
        engine.FromHash<StubSharedBridge>(sharedBridgeHash, mock =>
            mock.Setup(b => b.PublishMessageRoots(
                It.IsAny<BigInteger?>(), It.IsAny<BigInteger?>(), It.IsAny<UInt256?>(), It.IsAny<UInt256?>())),
            checkExistence: false);

        var hub = engine.Deploy<NeoHubRollupHub>(NeoHubRollupHub.Nef, NeoHubRollupHub.Manifest,
            new object[] { engine.Sender, VerifierHash });
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        hub.SharedBridge = sharedBridgeHash;

        var (c1, m1, b1) = BuildCommitment(1, GenesisState, R(0x20), proofType: 3);
        hub.SubmitAndFinalizeBatch(c1, m1, b1, 0u);
        var (c2, m2, b2) = BuildCommitment(2, R(0x20), R(0x30), proofType: 3);
        hub.SubmitAndFinalizeBatch(c2, m2, b2, 0u);

        // Skipping batch 1 by trying to publish batch 2 directly must fault.
        var skipRefs = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(skipRefs.AsSpan(0, 4), ChainId);
        BinaryPrimitives.WriteUInt64LittleEndian(skipRefs.AsSpan(4, 8), 2);
        var vk = new UInt256(R(0xA1));
        var replay = new UInt256(R(0xD1));
        Assert.ThrowsExactly<TestException>(() => hub.PublishGatewayGlobalRoot(
            10, skipRefs, new UInt256(R(0xEE)), new UInt256(Hash256(c2)), 1, 2, 1, vk, replay, [0xCA, 0xFE]));

        // Publishing batch 1 succeeds, and exact epoch replay returns false (idempotent) instead of faulting.
        var okRefs = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(okRefs.AsSpan(0, 4), ChainId);
        BinaryPrimitives.WriteUInt64LittleEndian(okRefs.AsSpan(4, 8), 1);
        Assert.IsTrue(hub.PublishGatewayGlobalRoot(
            10, okRefs, new UInt256(R(0xEE)), new UInt256(Hash256(c1)), 1, 2, 1, vk, replay, [0xCA, 0xFE]));
        Assert.IsFalse(hub.PublishGatewayGlobalRoot(
            10, okRefs, new UInt256(R(0xEE)), new UInt256(Hash256(c1)), 1, 2, 1, vk, replay, [0xCA, 0xFE]));
    }

    [TestMethod]
    public void LockGovernance_BlocksDirectOwnerAdminMutations_C5()
    {
        var (_, hub, _) = Deploy();
        var config = BuildChainConfig(ChainId);
        hub.RegisterChain(ChainId, config, GenesisStateRoot);
        hub.GovernanceController = VerifierHash;
        hub.SharedBridge = VerifierHash;
        hub.LockGovernance();

        Assert.ThrowsExactly<TestException>(() => hub.RegisterChain(ChainId, config, GenesisStateRoot));
        Assert.ThrowsExactly<TestException>(() => hub.UpdateChain(config));
        Assert.ThrowsExactly<TestException>(() => hub.UpdateChain(ChainId, config));
        Assert.ThrowsExactly<TestException>(() => hub.PauseChain(ChainId));
        Assert.ThrowsExactly<TestException>(() => hub.ResumeChain(ChainId));
        Assert.ThrowsExactly<TestException>(() => hub.Fee = 100);
        Assert.ThrowsExactly<TestException>(() => hub.DeadlineSeconds = 3600);
        Assert.ThrowsExactly<TestException>(() => hub.RecordBatchDA(ChainId, 1, new UInt256(R(0xDA)), 1, 10));
        Assert.ThrowsExactly<TestException>(() => hub.FinalizeBatch(ChainId, 1));
    }

    [TestMethod]
    public void SubmitBatch_RejectsNonAdvancingBlockRange_AndVerifyEmergencyWithdrawalCombinesChecks()
    {
        var sharedBridgeHash = UInt160.Parse("0x" + new string('7', 40));
        var engine = new TestEngine(true);
        engine.Fee = 100_000_000_000L;
        var owner = engine.Sender;
        engine.FromHash<StubVerifier>(VerifierHash, mock =>
        {
            mock.Setup(v => v.VerifyProof(It.IsAny<byte[]>())).Returns(true);
            mock.Setup(v => v.VerifyZkProof(
                It.IsAny<BigInteger?>(),
                It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>())).Returns(true);
        }, checkExistence: false);
        engine.FromHash<StubSharedBridge>(sharedBridgeHash, mock =>
            mock.Setup(b => b.PublishMessageRoots(
                It.IsAny<BigInteger?>(),
                It.IsAny<BigInteger?>(),
                It.IsAny<UInt256?>(),
                It.IsAny<UInt256?>())),
            checkExistence: false);
        var hub = engine.Deploy<NeoHubRollupHub>(NeoHubRollupHub.Nef, NeoHubRollupHub.Manifest,
            new object[] { owner, VerifierHash });
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        hub.SharedBridge = sharedBridgeHash;

        // Batch 1 covers blocks 1..10.
        var leaf = new UInt256(R(0x55));
        var (c1, m1, b1) = BuildCommitment(1, GenesisState, R(0x20), proofType: 3);
        hub.SubmitAndFinalizeBatch(c1, m1, b1, 0u);

        // Batch 2 attempting to reuse block 10 (firstBlock <= prevLastBlock) must fail.
        var (cOverlap, mOverlap, bOverlap) = BuildCommitment(2, R(0x20), R(0x30), proofType: 3);
        BinaryPrimitives.WriteUInt64LittleEndian(cOverlap.AsSpan(OffFirstBlock, 8), 10);
        BinaryPrimitives.WriteUInt64LittleEndian(cOverlap.AsSpan(OffLastBlock, 8), 20);
        var pubOverlap = Hash256(BuildPublicInputsBuffer(cOverlap, mOverlap, bOverlap, 0, null));
        pubOverlap.CopyTo(cOverlap.AsSpan(OffPublicInputHash, 32));
        Assert.ThrowsExactly<TestException>(() => hub.SubmitAndFinalizeBatch(cOverlap, mOverlap, bOverlap, 0u));

        // VerifyEmergencyWithdrawalLeafWithProof stays false until gateway-finalized.
        Assert.IsFalse(hub.VerifyEmergencyWithdrawalLeafWithProof(ChainId, 1, leaf, new List<object>(), 0)!.Value);

        var references = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(references.AsSpan(0, 4), ChainId);
        BinaryPrimitives.WriteUInt64LittleEndian(references.AsSpan(4, 8), 1);
        Assert.IsTrue(hub.PublishGatewayGlobalRoot(
            1, references, new UInt256(R(0xEE)), new UInt256(Hash256(c1)), 1, 2, 1,
            new UInt256(R(0xA1)), new UInt256(R(0xD1)), [0xCA, 0xFE]));

        // Single-leaf withdrawal root R(0xCC) from BuildCommitment now verifies via combined emergency check.
        Assert.IsTrue(hub.VerifyEmergencyWithdrawalLeafWithProof(
            ChainId, 1, new UInt256(R(0xCC)), new List<object>(), 0)!.Value);
    }

    [TestMethod]
    public void RecordBatchDA_MatchingPreRecordAllowsSettlement_AndPostLockRegisterChainViaGovernance()
    {
        var sharedBridgeHash = UInt160.Parse("0x" + new string('7', 40));
        var engine = new TestEngine(true);
        engine.Fee = 100_000_000_000L;
        var owner = engine.Sender;
        engine.FromHash<StubVerifier>(VerifierHash, mock =>
            mock.Setup(v => v.VerifyProof(It.IsAny<byte[]>())).Returns(true),
            checkExistence: false);
        var hub = engine.Deploy<NeoHubRollupHub>(NeoHubRollupHub.Nef, NeoHubRollupHub.Manifest,
            new object[] { owner, VerifierHash });
        var gc = engine.Deploy<NeoHubGovernanceController>(NeoHubGovernanceController.Nef, NeoHubGovernanceController.Manifest,
            new object[] { owner, new Neo.Cryptography.ECC.ECPoint[] { Secp256r1Key(1) }, (BigInteger)1, (BigInteger)1 });
        hub.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        hub.SharedBridge = sharedBridgeHash;
        hub.GovernanceController = gc.Hash;

        // H5: pre-recording matching DA no longer bricks SubmitBatch/SubmitAndFinalizeBatch; mismatch still fails.
        var (c1, m1, b1) = BuildCommitment(1, GenesisState, R(0x20), proofType: 3);
        var da1 = new UInt256(c1.AsSpan(OffDaCommitment, 32).ToArray());
        hub.RecordBatchDA(ChainId, 1, da1, 1, 10);
        hub.SubmitAndFinalizeBatch(c1, m1, b1, 0u);
        Assert.AreEqual((BigInteger)3, hub.GetBatchStatus(ChainId, 1));

        // Wrong pre-recorded DA on batch 2 must reject mismatched settlement.
        var (c2, m2, b2) = BuildCommitment(2, R(0x20), R(0x30), proofType: 3);
        hub.RecordBatchDA(ChainId, 2, new UInt256(R(0x99)), 11, 20);
        Assert.ThrowsExactly<TestException>(() => hub.SubmitAndFinalizeBatch(c2, m2, b2, 0u));

        // H4: post-lock RegisterChain executes via GovernanceController relay.
        hub.LockGovernance();
        gc.RegisterGovernanceTarget(hub.Hash);
        const uint newChainId = ChainId + 55;
        var newCfg = BuildChainConfig(newChainId);
        var newRoot = new UInt256(R(0x5A));
        var action = hub.BuildRegisterChainAction(newChainId, newCfg, newRoot)!;
        var mKey = Secp256r1Key(1);
        engine.SetTransactionSigners(mKey);
        var pid = gc.CreateProposal(mKey, action)!.Value;
        gc.Approve(pid, mKey);
        engine.PersistingBlock.Advance(TimeSpan.FromSeconds(2));
        engine.SetTransactionSigners(owner);
        gc.RelayGovernanceAction(0, action, pid);
        Assert.AreEqual(newRoot, hub.GetGenesisStateRoot(newChainId));
        Assert.IsTrue(hub.IsActive(newChainId)!.Value);
    }

    [TestMethod]
    public void VerifyEmergencyWithdrawal_NonGatewayChainUsesLatestFinalizedBatch_AndGatewayEpochIsMonotonic()
    {
        var sharedBridgeHash = UInt160.Parse("0x" + new string('7', 40));
        var engine = new TestEngine(true);
        engine.Fee = 100_000_000_000L;
        engine.FromHash<StubVerifier>(VerifierHash, mock =>
        {
            mock.Setup(v => v.VerifyProof(It.IsAny<byte[]>())).Returns(true);
            mock.Setup(v => v.VerifyZkProof(
                It.IsAny<BigInteger?>(), It.IsAny<byte[]?>(), It.IsAny<byte[]?>(), It.IsAny<byte[]?>()))
                .Returns(true);
        }, checkExistence: false);
        engine.FromHash<StubSharedBridge>(sharedBridgeHash, mock =>
            mock.Setup(b => b.PublishMessageRoots(
                It.IsAny<BigInteger?>(), It.IsAny<BigInteger?>(), It.IsAny<UInt256?>(), It.IsAny<UInt256?>())),
            checkExistence: false);

        var hub = engine.Deploy<NeoHubRollupHub>(NeoHubRollupHub.Nef, NeoHubRollupHub.Manifest,
            new object[] { engine.Sender, VerifierHash });
        hub.SharedBridge = sharedBridgeHash;

        // Register a non-Gateway chain with permissionless exit enabled (e.g. default rollup).
        var nonGwConfig = BuildChainConfig(ChainId);
        nonGwConfig[86] = 0; // gatewayEnabled = false
        nonGwConfig[87] = 1; // permissionlessExit = true
        hub.RegisterChain(ChainId, nonGwConfig, GenesisStateRoot);
        var (c1, m1, b1) = BuildCommitment(1, GenesisState, R(0x20), proofType: 3);
        hub.SubmitAndFinalizeBatch(c1, m1, b1, 0u);

        Assert.IsTrue(hub.VerifyEmergencyWithdrawalLeafWithProof(
            ChainId, 1, new UInt256(R(0xCC)), new List<object>(), 0)!.Value);

        // Deploy a fresh engine/hub instance for a Gateway-enabled chain and verify monotonic batchEpoch checks.
        var engine2 = new TestEngine(true);
        engine2.Fee = 100_000_000_000L;
        engine2.FromHash<StubVerifier>(VerifierHash, mock =>
        {
            mock.Setup(v => v.VerifyProof(It.IsAny<byte[]>())).Returns(true);
            mock.Setup(v => v.VerifyZkProof(
                It.IsAny<BigInteger?>(), It.IsAny<byte[]?>(), It.IsAny<byte[]?>(), It.IsAny<byte[]?>()))
                .Returns(true);
        }, checkExistence: false);
        engine2.FromHash<StubSharedBridge>(sharedBridgeHash, mock =>
            mock.Setup(b => b.PublishMessageRoots(
                It.IsAny<BigInteger?>(), It.IsAny<BigInteger?>(), It.IsAny<UInt256?>(), It.IsAny<UInt256?>())),
            checkExistence: false);
        var hub2 = engine2.Deploy<NeoHubRollupHub>(NeoHubRollupHub.Nef, NeoHubRollupHub.Manifest,
            new object[] { engine2.Sender, VerifierHash });
        hub2.SharedBridge = sharedBridgeHash;
        hub2.RegisterChain(ChainId, BuildChainConfig(ChainId), GenesisStateRoot);
        hub2.SubmitAndFinalizeBatch(c1, m1, b1, 0u);
        var (c2, m2, b2) = BuildCommitment(2, R(0x20), R(0x30), proofType: 3);
        hub2.SubmitAndFinalizeBatch(c2, m2, b2, 0u);

        var r1 = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(r1.AsSpan(0, 4), ChainId);
        BinaryPrimitives.WriteUInt64LittleEndian(r1.AsSpan(4, 8), 1);
        var r2 = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(r2.AsSpan(0, 4), ChainId);
        BinaryPrimitives.WriteUInt64LittleEndian(r2.AsSpan(4, 8), 2);
        var vk = new UInt256(R(0xA1));
        var replay = new UInt256(R(0xD1));

        // Epoch 0 is rejected.
        Assert.ThrowsExactly<TestException>(() => hub2.PublishGatewayGlobalRoot(
            0, r1, new UInt256(R(0xEE)), new UInt256(Hash256(c1)), 1, 2, 1, vk, replay, [0xCA, 0xFE]));

        Assert.IsTrue(hub2.PublishGatewayGlobalRoot(
            5, r1, new UInt256(R(0xEE)), new UInt256(Hash256(c1)), 1, 2, 1, vk, replay, [0xCA, 0xFE])!.Value);
        Assert.AreEqual((BigInteger)5, hub2.LatestGlobalEpoch);

        // Skipping an epoch (5 -> 7) or regressing (5 -> 4) must fault; sequential 6 succeeds.
        Assert.ThrowsExactly<TestException>(() => hub2.PublishGatewayGlobalRoot(
            7, r2, new UInt256(R(0xEE)), new UInt256(Hash256(c2)), 1, 2, 1, vk, replay, [0xCA, 0xFE]));
        Assert.ThrowsExactly<TestException>(() => hub2.PublishGatewayGlobalRoot(
            4, r2, new UInt256(R(0xEE)), new UInt256(Hash256(c2)), 1, 2, 1, vk, replay, [0xCA, 0xFE]));
        Assert.IsTrue(hub2.PublishGatewayGlobalRoot(
            6, r2, new UInt256(R(0xEE)), new UInt256(Hash256(c2)), 1, 2, 1, vk, replay, [0xCA, 0xFE])!.Value);
    }

    private static Neo.Cryptography.ECC.ECPoint Secp256r1Key(byte scalarSeed)
    {
        var priv = new byte[32];
        priv[31] = scalarSeed;
        return new Neo.Wallets.KeyPair(priv).PublicKey;
    }

    private static byte[] Hex(string value)
    {
        var bytes = new byte[value.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = Convert.ToByte(value.Substring(i * 2, 2), 16);
        return bytes;
    }
}

/// <summary>Stand-in for the deployed verifier: answers <c>verifyProof</c> exactly as the test
/// wires it, so proof-acceptance and proof-rejection paths are exercised independently of any
/// concrete verifier build. Also answers Gateway <c>verifyZkProof</c>.</summary>
public abstract class StubVerifier(SmartContractInitialize initialize) : SmartContract(initialize)
{
    [DisplayName("verifyProof")]
    public abstract bool VerifyProof(byte[]? commitmentBytes);

    [DisplayName("verifyZkProof")]
    public abstract bool VerifyZkProof(
        BigInteger? proofSystem,
        byte[]? verificationKeyId,
        byte[]? publicInputHash,
        byte[]? proofBytes);
}

/// <summary>Minimal SharedBridge stand-in for Gateway <c>publishMessageRoots</c> fan-out.</summary>
public abstract class StubSharedBridge(SmartContractInitialize initialize) : SmartContract(initialize)
{
    [DisplayName("publishMessageRoots")]
    public abstract void PublishMessageRoots(
        BigInteger? chainId,
        BigInteger? batchNumber,
        UInt256? l2ToL1Root,
        UInt256? l2ToL2Root);
}
