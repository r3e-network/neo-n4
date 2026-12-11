using System.Buffers.Binary;
using System.ComponentModel;
using System.Numerics;
using Neo;
using Neo.Extensions;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;

namespace NeoHub.Contracts.VmTests;

/// <summary>
/// VM-level tests for NeoHub.ZkVerifier (Pillar 3). These pin the fail-closed registry and lock
/// semantics against the compiled contract: verification keys are scoped per proof system, a
/// configuration lock supersedes the registry (every key except the locked one stops verifying),
/// and locking atomically disables envelope-only acceptance.
/// </summary>
[TestClass]
public class UT_ZkVerifier_Vm
{
    private const byte ProofSystemSp1 = 1;
    private const byte ProofSystemRiscZero = 2;

    private const int OffPublicInputHash = 284, OffProofType = 316, OffProofLen = 317, ProofBytesOffset = 321;

    private static UInt256 Vk(byte fill) => new(R(fill));

    private static byte[] R(byte fill) { var b = new byte[32]; for (var i = 0; i < 32; i++) b[i] = fill; return b; }

    private static (TestEngine engine, NeoHubZkVerifier verifier, UInt160 owner) Deploy()
    {
        var engine = new TestEngine(true);
        var owner = engine.Sender;
        // Load the CHECKED-IN compiled artifact (TestingArtifacts/NeoHubZkVerifier.artifacts.cs)
        // instead of `contracts/NeoHub.ZkVerifier/bin/sc/`.
        //
        // `bin/` is excluded by .gitignore, so a fresh checkout never contains it and every
        // test in this class failed with DirectoryNotFoundException — the ZK verification path
        // had ZERO effective coverage in CI. The checked-in artifact is the same NEF the CI
        // compiles, and a CI gate re-compiles and compares the SHA-256 to keep it honest.
        var verifier = engine.Deploy<NeoHubZkVerifier>(NeoHubZkVerifier.Nef, NeoHubZkVerifier.Manifest, owner);
        return (engine, verifier, owner);
    }

    private static byte[] BuildCommitmentBytes(byte proofSystem, UInt256 vkId, byte proofType = 3)
    {
        var innerProof = new byte[] { 0x01, 0x02, 0x03, 0x04 };
        var proofLen = 38 + innerProof.Length;
        var c = new byte[ProofBytesOffset + proofLen];
        R(0x10).CopyTo(c.AsSpan(0, 32));
        R(0x20).CopyTo(c.AsSpan(32, 32));
        R(0xA1).CopyTo(c.AsSpan(OffPublicInputHash, 32));
        c[OffProofType] = proofType;
        BinaryPrimitives.WriteInt32LittleEndian(c.AsSpan(OffProofLen, 4), proofLen);

        c[ProofBytesOffset] = 1; // ZkPayloadVersion
        c[ProofBytesOffset + 1] = proofSystem;
        vkId.GetSpan().ToArray().CopyTo(c.AsSpan(ProofBytesOffset + 2, 32));
        BinaryPrimitives.WriteInt32LittleEndian(
            c.AsSpan(ProofBytesOffset + 34, 4), innerProof.Length);
        innerProof.CopyTo(c.AsSpan(ProofBytesOffset + 38, innerProof.Length));
        return c;
    }

    [TestMethod]
    public void Deploy_InitializesOwner()
    {
        var (_, verifier, owner) = Deploy();
        Assert.AreEqual(owner, verifier.Owner);
    }

    [TestMethod]
    public void VerificationKeyRegistry_IsScopedPerProofSystem()
    {
        // The storage key must encode the proof system: the same 32-byte id under SP1 and
        // RiscZero is two independent registry entries, never one shared slot.
        var (_, verifier, _) = Deploy();
        var vk = Vk(0x71);

        verifier.RegisterVerificationKey(ProofSystemSp1, vk, true);
        Assert.IsTrue(verifier.IsVerificationKeyRegistered(ProofSystemSp1, vk)!.Value);
        Assert.IsFalse(verifier.IsVerificationKeyRegistered(ProofSystemRiscZero, vk)!.Value);

        verifier.RegisterVerificationKey(ProofSystemRiscZero, vk, true);
        verifier.RegisterVerificationKey(ProofSystemSp1, vk, false);
        Assert.IsFalse(verifier.IsVerificationKeyRegistered(ProofSystemSp1, vk)!.Value);
        Assert.IsTrue(verifier.IsVerificationKeyRegistered(ProofSystemRiscZero, vk)!.Value);
    }

    [TestMethod]
    public void VerifyProof_AcceptsEnvelopeOnlyForRegisteredKey()
    {
        var (_, verifier, _) = Deploy();
        var vk = Vk(0x72);
        verifier.RegisterVerificationKey(ProofSystemSp1, vk, true);

        var commitment = BuildCommitmentBytes(ProofSystemSp1, vk);
        Assert.IsFalse(verifier.VerifyProof(commitment)!.Value,
            "without envelope-only or real verification parameters, fail closed");

        verifier.SetEnvelopeOnlyAllowed(ProofSystemSp1, true);
        Assert.IsTrue(verifier.VerifyProof(commitment)!.Value);
    }

    [TestMethod]
    public void VerifyProof_RejectsUnregisteredKeyEvenInEnvelopeOnly()
    {
        var (_, verifier, _) = Deploy();
        verifier.SetEnvelopeOnlyAllowed(ProofSystemSp1, true);

        var commitment = BuildCommitmentBytes(ProofSystemSp1, Vk(0x73));
        Assert.IsFalse(verifier.VerifyProof(commitment)!.Value);
    }

    [TestMethod]
    public void VerifyProof_RejectsWrongProofTypeAndWrongProofSystemScope()
    {
        var (_, verifier, _) = Deploy();
        var vk = Vk(0x74);
        verifier.RegisterVerificationKey(ProofSystemSp1, vk, true);
        verifier.SetEnvelopeOnlyAllowed(ProofSystemSp1, true);

        Assert.IsFalse(verifier.VerifyProof(BuildCommitmentBytes(ProofSystemSp1, vk, proofType: 2))!.Value,
            "non-ZK commitments are not this contract's input");

        // Registered under SP1 only: the RiscZero envelope must not verify.
        var riscEnvelope = BuildCommitmentBytes(ProofSystemRiscZero, vk);
        Assert.IsFalse(verifier.VerifyProof(riscEnvelope)!.Value);
    }

    [TestMethod]
    public void Lock_PinsVerificationToTheLockedKey()
    {
        var (_, verifier, _) = Deploy();
        var lockedVk = Vk(0x75);
        var strayVk = Vk(0x76);
        verifier.RegisterVerificationKey(ProofSystemSp1, lockedVk, true);
        verifier.RegisterVerificationKey(ProofSystemSp1, strayVk, true);
        verifier.SetEnvelopeOnlyAllowed(ProofSystemSp1, true);

        Assert.ThrowsExactly<TestException>(
            () => verifier.LockProofSystemConfiguration(ProofSystemSp1, lockedVk));
        Assert.IsFalse(verifier.IsProofSystemConfigurationLocked(ProofSystemSp1)!.Value);
        Assert.IsTrue(verifier.IsEnvelopeOnlyAllowed(ProofSystemSp1)!.Value);
    }

    [TestMethod]
    public void Lock_IsIrreversible()
    {
        var (engine, verifier, _) = Deploy();
        var external = UInt160.Parse("0x" + new string('6', 40));
        engine.FromHash<ExternalZkVerifier>(external, checkExistence: false);
        verifier.RegisterProofVerifier(ProofSystemSp1, external, true);
        var vk = Vk(0x78);
        verifier.RegisterVerificationKey(ProofSystemSp1, vk, true);
        verifier.LockProofSystemConfiguration(ProofSystemSp1, vk);

        Assert.IsTrue(verifier.IsProofSystemConfigurationLocked(ProofSystemSp1)!.Value);
        Assert.IsFalse(verifier.IsEnvelopeOnlyAllowed(ProofSystemSp1)!.Value);
        Assert.IsTrue(verifier.IsEnvelopeOnlyLocked(ProofSystemSp1)!.Value);
        Assert.ThrowsExactly<TestException>(
            () => verifier.LockProofSystemConfiguration(ProofSystemSp1, vk));
        Assert.ThrowsExactly<TestException>(
            () => verifier.SetEnvelopeOnlyAllowed(ProofSystemSp1, true));
    }

    [TestMethod]
    public void SetOwner_RejectsZeroAddress()
    {
        var (_, verifier, _) = Deploy();
        Assert.ThrowsExactly<TestException>(() => verifier.Owner = UInt160.Zero);
    }

    [TestMethod]
    public void LockRegistry_AndGatewayDomainSeparation_C6_C7_H2()
    {
        var (engine, verifier, _) = Deploy();
        var batchVk = Vk(0x81);
        var gatewayVk = Vk(0x82);
        var external = UInt160.Parse("0x" + new string('6', 40));
        engine.FromHash<ExternalZkVerifier>(external, mock =>
        {
            mock.Setup(v => v.VerifyZkProof(ProofSystemSp1, Moq.It.IsAny<byte[]?>(), Moq.It.IsAny<byte[]?>(), Moq.It.IsAny<byte[]?>()))
                .Returns(true);
            mock.Setup(v => v.VerifyGatewayZkProof(ProofSystemSp1, Moq.It.IsAny<byte[]?>(), Moq.It.IsAny<byte[]?>(), Moq.It.IsAny<byte[]?>()))
                .Returns(true);
        }, checkExistence: false);

        // C6: proofSystem > 4 is rejected.
        Assert.ThrowsExactly<TestException>(() => verifier.RegisterProofVerifier(5, external, true));
        Assert.ThrowsExactly<TestException>(() => verifier.RegisterVerificationKey(5, batchVk, true));

        verifier.RegisterProofVerifier(ProofSystemSp1, external, true);
        verifier.RegisterVerificationKey(ProofSystemSp1, batchVk, true);
        verifier.RegisterVerificationKey(ProofSystemSp1, gatewayVk, true);
        verifier.LockProofSystemConfiguration(ProofSystemSp1, batchVk);
        verifier.LockGatewayProofSystemConfiguration(ProofSystemSp1, gatewayVk);

        // C7: batch proof accepts only batchVk; gateway proof accepts only gatewayVk.
        var batchCommitment = BuildCommitmentBytes(ProofSystemSp1, batchVk);
        Assert.IsTrue(verifier.VerifyProof(batchCommitment)!.Value);
        Assert.IsFalse(verifier.VerifyProof(BuildCommitmentBytes(ProofSystemSp1, gatewayVk))!.Value);
        // H2: trailing byte on commitment rejected.
        Assert.IsFalse(verifier.VerifyProof(batchCommitment.Concat(new byte[] { 0x00 }).ToArray())!.Value);

        Assert.IsTrue(verifier.VerifyZkProof(ProofSystemSp1, gatewayVk.ToArray(), R(0xCC), [0x01, 0x02])!.Value);
        Assert.IsFalse(verifier.VerifyZkProof(ProofSystemSp1, batchVk.ToArray(), R(0xCC), [0x01, 0x02])!.Value);

        // C6: LockRegistry permanently freezes all mutations.
        verifier.LockRegistry();
        Assert.IsTrue(verifier.IsRegistryLocked!.Value);
        Assert.ThrowsExactly<TestException>(() => verifier.RegisterProofVerifier(ProofSystemRiscZero, external, true));
        Assert.ThrowsExactly<TestException>(() => verifier.RegisterMultisigVerifier(external, true));
        Assert.ThrowsExactly<TestException>(() => verifier.Owner = UInt160.Parse("0x" + new string('1', 40)));
    }

    [TestMethod]
    public void GetLockedKeys_AndGatewayRegistrationAfterBatchLock_Succeed()
    {
        var (engine, verifier, _) = Deploy();
        var batchVk = Vk(0x91);
        var gatewayVk = Vk(0x92);
        var external = UInt160.Parse("0x" + new string('7', 40));
        engine.FromHash<ExternalZkVerifier>(external, _ => { }, checkExistence: false);

        Assert.AreEqual(UInt256.Zero, verifier.GetLockedVerificationKey(ProofSystemSp1));
        Assert.AreEqual(UInt256.Zero, verifier.GetLockedGatewayVerificationKey(ProofSystemSp1));

        verifier.RegisterProofVerifier(ProofSystemSp1, external, true);
        verifier.RegisterVerificationKey(ProofSystemSp1, batchVk, true);
        verifier.LockProofSystemConfiguration(ProofSystemSp1, batchVk);
        Assert.AreEqual(batchVk, verifier.GetLockedVerificationKey(ProofSystemSp1));

        // Batch VK cannot be revoked once locked, while Gateway VK can still be registered before gateway lock.
        Assert.ThrowsExactly<TestException>(() => verifier.RegisterVerificationKey(ProofSystemSp1, batchVk, false));
        verifier.RegisterVerificationKey(ProofSystemSp1, gatewayVk, true);
        verifier.LockGatewayProofSystemConfiguration(ProofSystemSp1, gatewayVk);
        Assert.AreEqual(gatewayVk, verifier.GetLockedGatewayVerificationKey(ProofSystemSp1));

        // Once both batch and gateway locks are set, no further VK registrations are permitted.
        Assert.ThrowsExactly<TestException>(() => verifier.RegisterVerificationKey(ProofSystemSp1, Vk(0x93), true));

        // LockRegistry irreversibly blocks LockProofSystemConfiguration / LockGatewayProofSystemConfiguration / DisableEnvelopeOnlyPermanently.
        var (e2, v2, _) = Deploy();
        var verifier2 = UInt160.Parse("0x" + new string('8', 40));
        e2.FromHash<ExternalZkVerifier>(verifier2, _ => { }, checkExistence: false);
        v2.RegisterProofVerifier(ProofSystemSp1, verifier2, true);
        v2.RegisterVerificationKey(ProofSystemSp1, batchVk, true);
        v2.LockRegistry();
        Assert.ThrowsExactly<TestException>(() => v2.LockProofSystemConfiguration(ProofSystemSp1, batchVk));
        Assert.ThrowsExactly<TestException>(() => v2.LockGatewayProofSystemConfiguration(ProofSystemSp1, batchVk));
        Assert.ThrowsExactly<TestException>(() => v2.DisableEnvelopeOnlyPermanently(ProofSystemSp1));
    }
}

public abstract class ExternalZkVerifier(SmartContractInitialize initialize) : SmartContract(initialize)
{
    [DisplayName("verifyZkProof")]
    public abstract bool VerifyZkProof(BigInteger? proofSystem, byte[]? verificationKeyId, byte[]? publicInputHash, byte[]? proofBytes);

    [DisplayName("verifyGatewayZkProof")]
    public abstract bool VerifyGatewayZkProof(BigInteger? proofSystem, byte[]? verificationKeyId, byte[]? publicInputHash, byte[]? proofBytes);
}

