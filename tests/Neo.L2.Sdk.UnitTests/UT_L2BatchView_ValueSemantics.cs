using System;
using System.Collections.Generic;
using Neo;
using Neo.L2.Batch;

namespace Neo.L2.Sdk.UnitTests;

/// <summary>
/// Value-semantics tests for <see cref="L2BatchView"/>.
/// </summary>
/// <remarks>
/// The record hand-writes <c>Equals</c> and <c>GetHashCode</c> because the compiler-generated
/// versions compare the two <c>byte[]</c> members by reference, which would make two views of
/// the same batch unequal. Hand-written equality is exactly the kind of code that silently
/// diverges from its intent, so every field's contribution is asserted here, together with the
/// property that makes the override necessary in the first place: equal contents in distinct
/// arrays must compare equal.
/// </remarks>
[TestClass]
public class UT_L2BatchView_ValueSemantics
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

    private static L2BatchView Sample() => new(
        ChainId: 1099,
        BatchNumber: 42,
        FirstBlock: 1000,
        LastBlock: 1099,
        PreStateRoot: Root(0x01),
        PostStateRoot: Root(0x11),
        TxRoot: Root(0x21),
        ReceiptRoot: Root(0x31),
        WithdrawalRoot: Root(0x41),
        L2ToL1MessageRoot: Root(0x51),
        L2ToL2MessageRoot: Root(0x61),
        DACommitment: Root(0x71),
        PublicInputHash: Root(0x81),
        ProofType: ProofType.Zk,
        Proof: Bytes(0x90),
        EncodedWireFormat: Bytes(0xA0, 321));

    [TestMethod]
    public void EqualContentsInDistinctArrays_AreEqual()
    {
        // The reason the override exists: a fresh Sample() allocates new arrays, so the
        // compiler-generated record equality would report these as different.
        var left = Sample();
        var right = Sample();

        Assert.IsFalse(ReferenceEquals(left.Proof, right.Proof));
        Assert.IsFalse(ReferenceEquals(left.EncodedWireFormat, right.EncodedWireFormat));
        Assert.IsTrue(left.Equals(right));
        Assert.IsTrue(left == right);
        Assert.IsFalse(left != right);
        Assert.AreEqual(left.GetHashCode(), right.GetHashCode());
        Assert.IsTrue(left.Equals((object)right));
    }

    [TestMethod]
    public void SameInstance_IsEqualWithoutComparingFields()
    {
        var view = Sample();

        Assert.IsTrue(view.Equals(view));
        Assert.IsTrue(view.Equals((object)view));
        Assert.AreEqual(view.GetHashCode(), view.GetHashCode());
    }

    [TestMethod]
    public void Null_IsNotEqual()
    {
        var view = Sample();

        Assert.IsFalse(view.Equals(null));
        Assert.IsFalse(view.Equals((object?)null));
        Assert.IsFalse(view == null);
        Assert.IsTrue(view != null);
    }

    [TestMethod]
    public void EveryScalarFieldParticipatesInEquality()
    {
        var baseline = Sample();

        Assert.IsFalse(baseline.Equals(baseline with { ChainId = 1100 }));
        Assert.IsFalse(baseline.Equals(baseline with { BatchNumber = 43 }));
        Assert.IsFalse(baseline.Equals(baseline with { FirstBlock = 1001 }));
        Assert.IsFalse(baseline.Equals(baseline with { LastBlock = 1100 }));
        Assert.IsFalse(baseline.Equals(baseline with { PreStateRoot = Root(0x02) }));
        Assert.IsFalse(baseline.Equals(baseline with { PostStateRoot = Root(0x12) }));
        Assert.IsFalse(baseline.Equals(baseline with { TxRoot = Root(0x22) }));
        Assert.IsFalse(baseline.Equals(baseline with { ReceiptRoot = Root(0x32) }));
        Assert.IsFalse(baseline.Equals(baseline with { WithdrawalRoot = Root(0x42) }));
        Assert.IsFalse(baseline.Equals(baseline with { L2ToL1MessageRoot = Root(0x52) }));
        Assert.IsFalse(baseline.Equals(baseline with { L2ToL2MessageRoot = Root(0x62) }));
        Assert.IsFalse(baseline.Equals(baseline with { DACommitment = Root(0x72) }));
        Assert.IsFalse(baseline.Equals(baseline with { PublicInputHash = Root(0x82) }));
        Assert.IsFalse(baseline.Equals(baseline with { ProofType = ProofType.Optimistic }));
    }

    [TestMethod]
    public void ByteArrayMembers_AreComparedByContentNotReference()
    {
        var baseline = Sample();

        // Same length, one byte different.
        var proofAltered = Bytes(0x90);
        proofAltered[0] ^= 0xFF;
        Assert.IsFalse(baseline.Equals(baseline with { Proof = proofAltered }));

        var wireAltered = Bytes(0xA0, 321);
        wireAltered[320] ^= 0xFF;
        Assert.IsFalse(baseline.Equals(baseline with { EncodedWireFormat = wireAltered }));

        // A different length is unequal even when the shared prefix matches.
        Assert.IsFalse(baseline.Equals(baseline with { Proof = Bytes(0x90, 9) }));

        // The two byte[] members are not interchangeable.
        Assert.IsFalse(baseline.Equals(baseline with { Proof = baseline.EncodedWireFormat }));
        Assert.IsFalse(baseline.Equals(baseline with { EncodedWireFormat = baseline.Proof }));
    }

    [TestMethod]
    public void HashCode_MatchesForEqualContentsAndDiffersForDifferentContents()
    {
        var baseline = Sample();
        var twin = Sample();

        Assert.AreEqual(baseline.GetHashCode(), twin.GetHashCode());

        var altered = baseline with { Proof = Bytes(0x91) };
        Assert.AreNotEqual(baseline.GetHashCode(), altered.GetHashCode());
    }

    [TestMethod]
    public void EqualViews_CollapseInHashSetAndDictionary()
    {
        // The practical consequence of the override: callers may key caches by a view.
        var set = new HashSet<L2BatchView> { Sample(), Sample() };
        Assert.AreEqual(1, set.Count);

        var map = new Dictionary<L2BatchView, string> { [Sample()] = "first" };
        map[Sample()] = "second";
        Assert.AreEqual(1, map.Count);
        Assert.AreEqual("second", map[Sample()]);
    }

    [TestMethod]
    public void EncodedWireFormat_RoundTripsThroughBatchSerializer()
    {
        // The view keeps the canonical bytes for re-publish flows, so they must still decode
        // to the same commitment fields the view carries.
        var commitment = new L2BatchCommitment
        {
            ChainId = 1099,
            BatchNumber = 42,
            FirstBlock = 1000,
            LastBlock = 1099,
            PreStateRoot = Root(0x01),
            PostStateRoot = Root(0x11),
            TxRoot = Root(0x21),
            ReceiptRoot = Root(0x31),
            WithdrawalRoot = Root(0x41),
            L2ToL1MessageRoot = Root(0x51),
            L2ToL2MessageRoot = Root(0x61),
            DACommitment = Root(0x71),
            PublicInputHash = Root(0x81),
            ProofType = ProofType.Zk,
            Proof = Bytes(0x90),
        };

        var encoded = BatchSerializer.Encode(commitment);
        var view = new L2BatchView(
            commitment.ChainId,
            commitment.BatchNumber,
            commitment.FirstBlock,
            commitment.LastBlock,
            commitment.PreStateRoot,
            commitment.PostStateRoot,
            commitment.TxRoot,
            commitment.ReceiptRoot,
            commitment.WithdrawalRoot,
            commitment.L2ToL1MessageRoot,
            commitment.L2ToL2MessageRoot,
            commitment.DACommitment,
            commitment.PublicInputHash,
            commitment.ProofType,
            commitment.Proof.ToArray(),
            encoded);

        var decoded = BatchSerializer.Decode(view.EncodedWireFormat);

        Assert.AreEqual(view.ChainId, decoded.ChainId);
        Assert.AreEqual(view.BatchNumber, decoded.BatchNumber);
        Assert.AreEqual(view.ProofType, decoded.ProofType);
        CollectionAssert.AreEqual(view.Proof, decoded.Proof.ToArray());
    }
}
