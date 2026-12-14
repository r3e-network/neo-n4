using System.Buffers.Binary;
using Neo.Cryptography;

namespace Neo.L2.Persistence.UnitTests;

/// <summary>
/// Covers the settlement rollback checkpoint codec. This checkpoint is what a governance
/// rollback leaves behind so a restarted node can restore the authenticated pre-state, so a
/// silent codec defect would strand the chain after a rollback rather than fail loudly.
/// </summary>
[TestClass]
public class UT_SettlementRollbackCheckpointSerializer
{
    // Protocol constants, written out literally so a change to either the layout or the hash
    // domain fails here instead of silently invalidating every previously written checkpoint.
    private const int BodySize = 128;
    private const int EncodedSize = BodySize + 32;
    private const int ChainIdOffset = 12;
    private const int FirstBatchOffset = 16;
    private const int LastBatchOffset = 24;
    private const int RevertedHashOffset = 32;
    private const int ExpectedRootOffset = 64;
    private const int TargetRootOffset = 96;

    private static ReadOnlySpan<byte> Magic => "NEO4SRBK"u8;
    private static ReadOnlySpan<byte> HashDomain => "neo-n4/settlement-rollback/v1\0"u8;

    private static UInt256 Root(byte seed)
    {
        var bytes = new byte[UInt256.Length];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)(seed + i);
        return new UInt256(bytes);
    }

    private static SettlementRollbackCheckpoint Sample() => new()
    {
        ChainId = 1099,
        FirstBatchNumber = 40,
        LastBatchNumber = 47,
        RevertedArtifactContentHash = Root(0x10),
        ExpectedCurrentStateRoot = Root(0x40),
        TargetStateRoot = Root(0x70),
    };

    private static UInt256 ContentHash(ReadOnlySpan<byte> body)
    {
        var bound = new byte[HashDomain.Length + body.Length];
        HashDomain.CopyTo(bound);
        body.CopyTo(bound.AsSpan(HashDomain.Length));
        return new UInt256(Crypto.Hash256(bound));
    }

    /// <summary>Re-seal a tampered body so only the field validation can reject it.</summary>
    private static byte[] Reseal(byte[] encoded)
    {
        var resealed = (byte[])encoded.Clone();
        ContentHash(resealed.AsSpan(0, BodySize)).GetSpan().CopyTo(resealed.AsSpan(BodySize));
        return resealed;
    }

    [TestMethod]
    public void Encode_WritesTheDocumentedFixedLayout()
    {
        var checkpoint = Sample();

        var encoded = SettlementRollbackCheckpointSerializer.Encode(checkpoint);

        Assert.AreEqual(EncodedSize, encoded.Length);
        CollectionAssert.AreEqual(Magic.ToArray(), encoded[..8]);
        Assert.AreEqual((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(encoded.AsSpan(8, 2)));
        Assert.AreEqual((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(encoded.AsSpan(10, 2)));
        Assert.AreEqual(checkpoint.ChainId, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(ChainIdOffset, 4)));
        Assert.AreEqual(checkpoint.FirstBatchNumber, BinaryPrimitives.ReadUInt64LittleEndian(encoded.AsSpan(FirstBatchOffset, 8)));
        Assert.AreEqual(checkpoint.LastBatchNumber, BinaryPrimitives.ReadUInt64LittleEndian(encoded.AsSpan(LastBatchOffset, 8)));
        CollectionAssert.AreEqual(checkpoint.RevertedArtifactContentHash.GetSpan().ToArray(), encoded[RevertedHashOffset..ExpectedRootOffset]);
        CollectionAssert.AreEqual(checkpoint.ExpectedCurrentStateRoot.GetSpan().ToArray(), encoded[ExpectedRootOffset..TargetRootOffset]);
        CollectionAssert.AreEqual(checkpoint.TargetStateRoot.GetSpan().ToArray(), encoded[TargetRootOffset..BodySize]);

        // The trailing hash must be the domain-separated digest of the body, computed here
        // independently of the serializer.
        CollectionAssert.AreEqual(
            ContentHash(encoded.AsSpan(0, BodySize)).GetSpan().ToArray(),
            encoded[BodySize..]);
    }

    [TestMethod]
    public void EncodeDecode_RoundTripsEveryField()
    {
        var checkpoint = Sample();

        var decoded = SettlementRollbackCheckpointSerializer.Decode(
            SettlementRollbackCheckpointSerializer.Encode(checkpoint));

        Assert.AreEqual(checkpoint, decoded);
    }

    [TestMethod]
    public void Decode_RejectsWrongLength()
    {
        var encoded = SettlementRollbackCheckpointSerializer.Encode(Sample());

        Assert.ThrowsExactly<InvalidDataException>(
            () => SettlementRollbackCheckpointSerializer.Decode(encoded.AsSpan(0, EncodedSize - 1)));
        Assert.ThrowsExactly<InvalidDataException>(
            () => SettlementRollbackCheckpointSerializer.Decode(ReadOnlySpan<byte>.Empty));
        Assert.ThrowsExactly<InvalidDataException>(
            () => SettlementRollbackCheckpointSerializer.Decode(new byte[EncodedSize + 1]));

        // The exact encoded length is the only accepted one.
        Assert.AreEqual(Sample(), SettlementRollbackCheckpointSerializer.Decode(encoded));
    }

    [TestMethod]
    public void Decode_RejectsCorruptMagic()
    {
        var encoded = SettlementRollbackCheckpointSerializer.Encode(Sample());
        encoded[0] ^= 0xFF;

        var exception = Assert.ThrowsExactly<InvalidDataException>(
            () => SettlementRollbackCheckpointSerializer.Decode(encoded));
        StringAssert.Contains(exception.Message, "magic");
    }

    [TestMethod]
    public void Decode_RejectsUnsupportedVersion()
    {
        var encoded = SettlementRollbackCheckpointSerializer.Encode(Sample());
        BinaryPrimitives.WriteUInt16LittleEndian(encoded.AsSpan(8, 2), 2);

        var exception = Assert.ThrowsExactly<InvalidDataException>(
            () => SettlementRollbackCheckpointSerializer.Decode(Reseal(encoded)));
        StringAssert.Contains(exception.Message, "version");
    }

    [TestMethod]
    public void Decode_RejectsNonZeroReservedBytes()
    {
        var encoded = SettlementRollbackCheckpointSerializer.Encode(Sample());
        encoded[10] = 1;

        var exception = Assert.ThrowsExactly<InvalidDataException>(
            () => SettlementRollbackCheckpointSerializer.Decode(Reseal(encoded)));
        StringAssert.Contains(exception.Message, "reserved");
    }

    [TestMethod]
    public void Decode_RejectsContentHashMismatch()
    {
        var encoded = SettlementRollbackCheckpointSerializer.Encode(Sample());
        encoded[FirstBatchOffset] ^= 0x01;

        var exception = Assert.ThrowsExactly<InvalidDataException>(
            () => SettlementRollbackCheckpointSerializer.Decode(encoded));
        StringAssert.Contains(exception.Message, "content hash");
    }

    [TestMethod]
    public void Decode_RejectsTrailingBytesBeforeInterpretingAnyField()
    {
        var encoded = SettlementRollbackCheckpointSerializer.Encode(Sample());
        var extended = new byte[EncodedSize + 1];
        encoded.CopyTo(extended, 0);

        // The length guard fires first: an appended byte is rejected as a length problem, not
        // as a content-hash mismatch or a trailing-bytes error from EnsureEnd.
        var exception = Assert.ThrowsExactly<InvalidDataException>(
            () => SettlementRollbackCheckpointSerializer.Decode(extended));
        StringAssert.Contains(exception.Message, "invalid length");
    }

    [TestMethod]
    public void Decode_RejectsFieldsThatFailValidationEvenWithAValidHash()
    {
        // A writer that skipped validation could persist a checkpoint whose content hash is
        // correct but whose fields are inconsistent. Decode must still refuse it, and must
        // surface InvalidDataException rather than leaking the ArgumentException from Validate.
        var zeroChainId = SettlementRollbackCheckpointSerializer.Encode(Sample());
        BinaryPrimitives.WriteUInt32LittleEndian(zeroChainId.AsSpan(ChainIdOffset, 4), 0);
        var zeroChainIdException = Assert.ThrowsExactly<InvalidDataException>(
            () => SettlementRollbackCheckpointSerializer.Decode(Reseal(zeroChainId)));
        StringAssert.Contains(zeroChainIdException.Message, "fields are inconsistent");

        var invertedRange = SettlementRollbackCheckpointSerializer.Encode(Sample());
        BinaryPrimitives.WriteUInt64LittleEndian(invertedRange.AsSpan(LastBatchOffset, 8), 39);
        var invertedRangeException = Assert.ThrowsExactly<InvalidDataException>(
            () => SettlementRollbackCheckpointSerializer.Decode(Reseal(invertedRange)));
        StringAssert.Contains(invertedRangeException.Message, "fields are inconsistent");

        var zeroRoot = SettlementRollbackCheckpointSerializer.Encode(Sample());
        zeroRoot.AsSpan(TargetRootOffset, UInt256.Length).Clear();
        var zeroRootException = Assert.ThrowsExactly<InvalidDataException>(
            () => SettlementRollbackCheckpointSerializer.Decode(Reseal(zeroRoot)));
        StringAssert.Contains(zeroRootException.Message, "fields are inconsistent");
    }

    [TestMethod]
    public void Encode_RejectsNullCheckpointAndNullRoots()
    {
        Assert.ThrowsExactly<ArgumentNullException>(
            () => SettlementRollbackCheckpointSerializer.Encode(null!));

        var nullRoot = Sample() with { TargetStateRoot = null! };
        Assert.ThrowsExactly<ArgumentNullException>(
            () => SettlementRollbackCheckpointSerializer.Encode(nullRoot));

        var nullExpected = Sample() with { ExpectedCurrentStateRoot = null! };
        Assert.ThrowsExactly<ArgumentNullException>(
            () => SettlementRollbackCheckpointSerializer.Encode(nullExpected));

        var nullHash = Sample() with { RevertedArtifactContentHash = null! };
        Assert.ThrowsExactly<ArgumentNullException>(
            () => SettlementRollbackCheckpointSerializer.Encode(nullHash));
    }

    [TestMethod]
    public void Encode_RejectsInconsistentFields()
    {
        Assert.ThrowsExactly<ArgumentException>(
            () => SettlementRollbackCheckpointSerializer.Encode(Sample() with { ChainId = 0 }));
        Assert.ThrowsExactly<ArgumentException>(
            () => SettlementRollbackCheckpointSerializer.Encode(Sample() with { FirstBatchNumber = 0 }));
        Assert.ThrowsExactly<ArgumentException>(
            () => SettlementRollbackCheckpointSerializer.Encode(Sample() with { LastBatchNumber = 39 }));
        Assert.ThrowsExactly<ArgumentException>(
            () => SettlementRollbackCheckpointSerializer.Encode(
                Sample() with { RevertedArtifactContentHash = UInt256.Zero }));
        Assert.ThrowsExactly<ArgumentException>(
            () => SettlementRollbackCheckpointSerializer.Encode(
                Sample() with { ExpectedCurrentStateRoot = UInt256.Zero }));
        Assert.ThrowsExactly<ArgumentException>(
            () => SettlementRollbackCheckpointSerializer.Encode(
                Sample() with { TargetStateRoot = UInt256.Zero }));
    }

    [TestMethod]
    public void Encode_AcceptsASingleBatchRange()
    {
        // LastBatchNumber == FirstBatchNumber is the boundary of the range rule and must stay
        // valid: a rollback of exactly one batch is a normal governance outcome.
        var single = Sample() with { FirstBatchNumber = 40, LastBatchNumber = 40 };

        var decoded = SettlementRollbackCheckpointSerializer.Decode(
            SettlementRollbackCheckpointSerializer.Encode(single));

        Assert.AreEqual(single, decoded);
    }
}
