using Neo.Cryptography.ECC;
using Neo.IO;
using Neo.Network.P2P.Payloads;

namespace Neo.L2.Batch.UnitTests;

/// <summary>Checks independently constructed transaction bytes against the actual N4 core fork.</summary>
/// <remarks>See doc.md §15.4. This project has no N3 contract-testing package and references
/// external/neo transitively, so these assertions measure the production core parser.</remarks>
[TestClass]
public sealed class UT_NeoCoreTransactionParserVectors
{
    [TestMethod]
    public void NeoCoreEcPoint_RejectsNonCurveCompressedXCoordinateOne()
    {
        var point = new byte[33];
        point[0] = 2;
        point[32] = 1;
        Assert.ThrowsExactly<ArithmeticException>(() => ECPoint.DecodePoint(point, ECCurve.Secp256r1));
    }

    [TestMethod]
    public void IndependentP256Math_XCoordinateOneIsNonResidue()
    {
        var p = new System.Numerics.BigInteger(Convert.FromHexString(
            "00FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF"), true, true);
        var b = new System.Numerics.BigInteger(Convert.FromHexString(
            "005AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B"), true, true);
        var rhs = b - 2;
        Assert.AreEqual(p - 1, System.Numerics.BigInteger.ModPow(rhs, (p - 1) / 2, p));
        var candidate = System.Numerics.BigInteger.ModPow(rhs, (p >> 2) + 1, p);
        Assert.AreNotEqual(rhs, candidate * candidate % p);
    }

    [TestMethod]
    public void NeoCoreTransactionParser_MatchesIndependentGoldenVectors()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestingVectors", "neo_transaction_parser_vectors.hex");
        var count = 0;
        foreach (var line in File.ReadLines(path).Where(line => line.Length > 0 && !line.StartsWith('#')))
        {
            var columns = line.Split('|');
            var name = columns[0];
            var accepted = columns[1] == "true";
            var bytes = Convert.FromHexString(columns[3]);
            if (accepted)
            {
                Parse(bytes);
            }
            else if (name.StartsWith("invalid_", StringComparison.Ordinal))
            {
                Assert.ThrowsExactly<ArithmeticException>(() => Parse(bytes), name);
            }
            else
            {
                Assert.ThrowsExactly<FormatException>(() => Parse(bytes), name);
            }
            count++;
        }
        Assert.AreEqual(9, count);
    }

    [TestMethod]
    public void TransactionHasher_FollowsN4ColumnOfSharedRustVectors()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestingVectors", "neo_transaction_parser_vectors.hex");
        var count = 0;
        foreach (var line in File.ReadLines(path).Where(line => line.Length > 0 && !line.StartsWith('#')))
        {
            var columns = line.Split('|');
            var bytes = Convert.FromHexString(columns[3]);
            if (columns[2] == "true")
                Assert.AreEqual(Parse(bytes).Hash, TransactionHasher.Hash(bytes), columns[0]);
            else
                Assert.ThrowsExactly<ArgumentException>(() => TransactionHasher.Hash(bytes), columns[0]);
            count++;
        }
        Assert.AreEqual(9, count);
    }

    private static Transaction Parse(byte[] bytes)
    {
        var transaction = new Transaction { Signers = [], Attributes = [], Witnesses = [] };
        var reader = new MemoryReader(bytes);
        ((ISerializable)transaction).Deserialize(ref reader);
        Assert.AreEqual(bytes.Length, reader.Position);
        return transaction;
    }
}
