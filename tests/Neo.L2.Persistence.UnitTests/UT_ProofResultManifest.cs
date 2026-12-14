using System;
using System.Collections.Generic;
using Neo.L2.Batch;

namespace Neo.L2.Persistence.UnitTests;

/// <summary>
/// Value-semantics and lifecycle-predicate tests for <see cref="ProofResultManifest"/>.
/// </summary>
/// <remarks>
/// The record hand-writes <c>Equals</c> and <c>GetHashCode</c> so the two byte members compare
/// by content, and its <c>Submitted</c> / <c>SettlementObserved</c> predicates decide whether a
/// reconciler will re-submit a proof. Both are places where a silent defect means a proof is
/// submitted twice or never — so they are asserted field by field rather than through one
/// happy-path round trip.
/// </remarks>
[TestClass]
public class UT_ProofResultManifest
{
    private static UInt256 Root(byte seed)
    {
        var bytes = new byte[UInt256.Length];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)(seed + i);
        return new UInt256(bytes);
    }

    private static byte[] Bytes(byte seed, int length = 8)
    {
        var bytes = new byte[length];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)(seed + i);
        return bytes;
    }

    private static ProofResultManifest Sample() => new()
    {
        ProofType = ProofType.Zk,
        ChainId = 1099,
        BatchNumber = 42,
        ArtifactContentHash = Root(0x01),
        PublicInputHash = Root(0x11),
        VerificationKeyId = Root(0x21),
        ProofSystem = WitnessProofSystem.Sp1,
        ExecutionSemanticId = Root(0x31),
        Proof = Bytes(0x40),
        PublicValues = Bytes(0x50),
        SubmissionState = ProofSubmissionState.ProofReady,
        SettlementFinalized = false,
    };

    [TestMethod]
    public void EqualContentsInDistinctArrays_AreEqual()
    {
        // Sample() allocates fresh byte arrays each time, so these two manifests carry equal
        // contents in distinct buffers — the case the hand-written equality exists for.
        var left = Sample();
        var right = Sample();

        Assert.IsTrue(left.Proof.Span.SequenceEqual(right.Proof.Span));
        Assert.IsTrue(left.Equals(right));
        Assert.IsTrue(left == right);
        Assert.AreEqual(left.GetHashCode(), right.GetHashCode());
        Assert.IsFalse(left.Equals(null));
        Assert.IsTrue(left.Equals(left));
    }

    [TestMethod]
    public void EveryFieldParticipatesInEquality()
    {
        var baseline = Sample();

        Assert.IsFalse(baseline.Equals(baseline with { ProofType = ProofType.Optimistic }));
        Assert.IsFalse(baseline.Equals(baseline with { ChainId = 1100 }));
        Assert.IsFalse(baseline.Equals(baseline with { BatchNumber = 43 }));
        Assert.IsFalse(baseline.Equals(baseline with { ArtifactContentHash = Root(0x02) }));
        Assert.IsFalse(baseline.Equals(baseline with { PublicInputHash = Root(0x12) }));
        Assert.IsFalse(baseline.Equals(baseline with { VerificationKeyId = Root(0x22) }));
        Assert.IsFalse(baseline.Equals(baseline with { ExecutionSemanticId = Root(0x32) }));
        Assert.IsFalse(baseline.Equals(baseline with { SubmissionState = ProofSubmissionState.Submitted }));
        Assert.IsFalse(baseline.Equals(baseline with { SettlementFinalized = true }));
        Assert.IsFalse(baseline.Equals(baseline with { ForcedInclusionFinalized = true }));
        Assert.IsFalse(baseline.Equals(baseline with { L1TransactionHash = Root(0x60) }));
    }

    [TestMethod]
    public void ByteMembers_AreComparedByContent()
    {
        var baseline = Sample();

        var proofAltered = Bytes(0x40);
        proofAltered[0] ^= 0xFF;
        Assert.IsFalse(baseline.Equals(baseline with { Proof = proofAltered }));

        var valuesAltered = Bytes(0x50);
        valuesAltered[7] ^= 0xFF;
        Assert.IsFalse(baseline.Equals(baseline with { PublicValues = valuesAltered }));

        Assert.IsFalse(baseline.Equals(baseline with { Proof = Bytes(0x40, 9) }));
        Assert.IsFalse(baseline.Equals(baseline with { Proof = baseline.PublicValues }));
    }

    [TestMethod]
    public void EqualManifests_CollapseInCollections()
    {
        var set = new HashSet<ProofResultManifest> { Sample(), Sample() };
        Assert.AreEqual(1, set.Count);
    }

    [TestMethod]
    public void Submitted_RequiresBothAStatePastProofReadyAndATransactionHash()
    {
        // Neither half is sufficient on its own: a state past ProofReady without a persisted
        // hash would let a reconciler believe a submission exists that no node can point at.
        Assert.IsFalse(Sample().Submitted);
        Assert.IsFalse((Sample() with { SubmissionState = ProofSubmissionState.ProofReady, L1TransactionHash = Root(0x60) }).Submitted);
        Assert.IsFalse((Sample() with { SubmissionState = ProofSubmissionState.Submitted, L1TransactionHash = null }).Submitted);

        Assert.IsTrue((Sample() with { SubmissionState = ProofSubmissionState.Submitted, L1TransactionHash = Root(0x60) }).Submitted);
        Assert.IsTrue((Sample() with { SubmissionState = ProofSubmissionState.SettlementObserved, L1TransactionHash = Root(0x60) }).Submitted);
    }

    [TestMethod]
    public void SettlementObserved_TracksTheStateAlone()
    {
        Assert.IsFalse(Sample().SettlementObserved);
        Assert.IsFalse((Sample() with { SubmissionState = ProofSubmissionState.Submitted }).SettlementObserved);
        Assert.IsTrue((Sample() with { SubmissionState = ProofSubmissionState.SettlementObserved }).SettlementObserved);

        // The predicate must not be inferable from the other flags.
        Assert.IsTrue((Sample() with
        {
            SubmissionState = ProofSubmissionState.SettlementObserved,
            SettlementFinalized = false,
            ForcedInclusionFinalized = false,
        }).SettlementObserved);
    }

    [TestMethod]
    public void Version_IsTheCurrentWireFormat()
    {
        // The manifest's serialized version is a persisted value; renumbering it would make
        // every previously written manifest unreadable.
        Assert.AreEqual((ushort)3, ProofResultManifest.Version);
    }
}
