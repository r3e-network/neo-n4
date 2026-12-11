using System.Buffers.Binary;
using Neo;
using Neo.L2.Bridge.Cli.Commands;
using Neo.L2.State;

namespace Neo.L2.Bridge.Cli.UnitTests;

[TestClass]
public class UT_Domain5_AuditRegressions
{
    private static UInt160 Addr(byte b) => new(Enumerable.Repeat(b, 20).ToArray());

    [TestMethod]
    public void InvocationBuilder_RejectsZeroHashesAndZeroBatchNumber()
    {
        var valid = Addr(0x11);
        Assert.ThrowsExactly<ArgumentException>(() => InvocationBuilder.BuildDeposit(UInt160.Zero, valid, 1, 1001, valid));
        Assert.ThrowsExactly<ArgumentException>(() => InvocationBuilder.BuildDeposit(valid, UInt160.Zero, 1, 1001, valid));
        Assert.ThrowsExactly<ArgumentException>(() => InvocationBuilder.BuildDeposit(valid, valid, 1, 1001, UInt160.Zero));

        var req = new WithdrawalRequest
        {
            ChainId = 1001,
            EmittingContract = valid,
            L2Sender = valid,
            L1Recipient = valid,
            L2Asset = valid,
            L1Asset = valid,
            Amount = 1,
            Nonce = 1,
        };
        var leaf = MessageHasher.HashWithdrawal(req);
        Assert.ThrowsExactly<ArgumentException>(() => InvocationBuilder.BuildFinalizeWithdrawalWithProof(
            UInt160.Zero, 1001, 1, leaf, Array.Empty<UInt256>(), 0, valid, valid, valid, 1, valid, valid, 1));
        Assert.ThrowsExactly<ArgumentException>(() => InvocationBuilder.BuildFinalizeWithdrawalWithProof(
            valid, 1001, 0, leaf, Array.Empty<UInt256>(), 0, valid, valid, valid, 1, valid, valid, 1));
        Assert.ThrowsExactly<ArgumentException>(() => InvocationBuilder.BuildFinalizeWithdrawalWithProof(
            valid, 1001, 1, leaf, Array.Empty<UInt256>(), 0, UInt160.Zero, valid, valid, 1, valid, valid, 1));
    }

    [TestMethod]
    public void MerkleProofDecoder_DecodeWithHeader_ValidatesPathBitmapAndReturnsLeafAndIndex()
    {
        var sib = new UInt256(Enumerable.Repeat((byte)0xAB, 32).ToArray());
        var leaf = new UInt256(Enumerable.Repeat((byte)0xCD, 32).ToArray());
        var valid = new MerkleProof
        {
            Leaf = leaf,
            LeafIndex = 1,
            PathBitmap = 1,
            Siblings = [sib],
        };
        var bytes = MerkleProofSerializer.Encode(valid);
        var decoded = MerkleProofDecoder.DecodeWithHeader(bytes);
        Assert.AreEqual(leaf, decoded.Leaf);
        Assert.AreEqual(1, decoded.LeafIndex);
        Assert.AreEqual(1UL, decoded.PathBitmap);

        // Corrupt pathBitmap -> rejected
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(36, 8), 0UL);
        Assert.ThrowsExactly<InvalidDataException>(() => MerkleProofDecoder.DecodeWithHeader(bytes));
    }
}
