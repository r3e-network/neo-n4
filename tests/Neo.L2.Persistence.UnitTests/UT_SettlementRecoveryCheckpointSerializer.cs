using System.Buffers.Binary;
using System.Text;

namespace Neo.L2.Persistence.UnitTests;

/// <summary>
/// Covers the settlement recovery checkpoint codec — the durable record that decides whether a
/// blocked settlement artifact is retried, poisoned, or reset.
/// </summary>
/// <remarks>
/// The decoder's range guards exist because the wire format uses unsigned fields for values the
/// model stores as signed: a crafted record that skipped them would wrap a huge retry count or
/// timestamp into a negative number and slip past the field validation. Each guard is
/// exercised here with a record whose bytes are otherwise well formed.
/// </remarks>
[TestClass]
public class UT_SettlementRecoveryCheckpointSerializer
{
    private const int FixedSize = 80;
    private const int MaxErrorBytes = 4096;

    private static ReadOnlySpan<byte> Magic => "NEO4SRCV"u8;

    private static UInt256 Root(byte seed)
    {
        var bytes = new byte[UInt256.Length];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)(seed + i);
        return new UInt256(bytes);
    }

    private static SettlementRecoveryCheckpoint Failed() => new()
    {
        ChainId = 1099,
        BatchNumber = 42,
        ArtifactContentHash = Root(0x10),
        State = SettlementRecoveryState.Retrying,
        RetryCount = 3,
        FirstFailureAtUnixMilliseconds = 1_700_000_000_000,
        LastFailureAtUnixMilliseconds = 1_700_000_060_000,
        LastError = "rpc timeout",
    };

    private static SettlementRecoveryCheckpoint Reset() => new()
    {
        ChainId = 1099,
        BatchNumber = 42,
        ArtifactContentHash = Root(0x10),
        State = SettlementRecoveryState.Retrying,
        RetryCount = 0,
        FirstFailureAtUnixMilliseconds = 0,
        LastFailureAtUnixMilliseconds = 0,
        LastError = null,
    };

    [TestMethod]
    public void EncodeDecode_RoundTripsAFailedCheckpoint()
    {
        var checkpoint = Failed();

        var decoded = SettlementRecoveryCheckpointSerializer.Decode(
            SettlementRecoveryCheckpointSerializer.Encode(checkpoint));

        Assert.AreEqual(checkpoint, decoded);
    }

    [TestMethod]
    public void EncodeDecode_RoundTripsAResetCheckpoint()
    {
        var checkpoint = Reset();

        var decoded = SettlementRecoveryCheckpointSerializer.Decode(
            SettlementRecoveryCheckpointSerializer.Encode(checkpoint));

        Assert.AreEqual(checkpoint, decoded);
    }

    [TestMethod]
    public void Encode_WritesTheDocumentedFixedHeader()
    {
        var encoded = SettlementRecoveryCheckpointSerializer.Encode(Failed());

        CollectionAssert.AreEqual(Magic.ToArray(), encoded[..8]);
        Assert.AreEqual((byte)1, encoded[8]);
        Assert.AreEqual((byte)SettlementRecoveryState.Retrying, encoded[9]);
        Assert.AreEqual((byte)0, encoded[10]);
        Assert.AreEqual((byte)0, encoded[11]);
        Assert.AreEqual(FixedSize + Encoding.UTF8.GetByteCount("rpc timeout"), encoded.Length);
    }

    [TestMethod]
    public void Encode_TruncatesAnOversizedErrorOnAUtf8Boundary()
    {
        // A multi-byte character straddling the cap must not be split into invalid UTF-8.
        var error = new string('a', MaxErrorBytes - 1) + "é" + new string('b', 64);
        var checkpoint = Failed() with { LastError = error };

        var encoded = SettlementRecoveryCheckpointSerializer.Encode(checkpoint);
        var decoded = SettlementRecoveryCheckpointSerializer.Decode(encoded);

        Assert.IsNotNull(decoded.LastError);
        Assert.IsTrue(Encoding.UTF8.GetByteCount(decoded.LastError) <= MaxErrorBytes);
        // Round-tripping the truncated text must not throw and must not grow.
        Assert.AreEqual(decoded.LastError, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(decoded.LastError)));
    }

    [TestMethod]
    public void Decode_RejectsLengthsOutsideTheFixedWindow()
    {
        Assert.ThrowsExactly<InvalidDataException>(
            () => SettlementRecoveryCheckpointSerializer.Decode(new byte[FixedSize - 1]));
        Assert.ThrowsExactly<InvalidDataException>(
            () => SettlementRecoveryCheckpointSerializer.Decode(new byte[FixedSize + MaxErrorBytes + 1]));
        Assert.ThrowsExactly<InvalidDataException>(
            () => SettlementRecoveryCheckpointSerializer.Decode(ReadOnlySpan<byte>.Empty));
    }

    [TestMethod]
    public void Decode_RejectsCorruptMagicVersionReservedAndState()
    {
        var encoded = SettlementRecoveryCheckpointSerializer.Encode(Failed());

        var badMagic = (byte[])encoded.Clone();
        badMagic[0] ^= 0xFF;
        StringAssert.Contains(
            Assert.ThrowsExactly<InvalidDataException>(
                () => SettlementRecoveryCheckpointSerializer.Decode(badMagic)).Message,
            "magic");

        var badVersion = (byte[])encoded.Clone();
        badVersion[8] = 2;
        StringAssert.Contains(
            Assert.ThrowsExactly<InvalidDataException>(
                () => SettlementRecoveryCheckpointSerializer.Decode(badVersion)).Message,
            "version");

        var badReserved = (byte[])encoded.Clone();
        badReserved[10] = 1;
        StringAssert.Contains(
            Assert.ThrowsExactly<InvalidDataException>(
                () => SettlementRecoveryCheckpointSerializer.Decode(badReserved)).Message,
            "reserved");

        var badState = (byte[])encoded.Clone();
        badState[9] = 99;
        StringAssert.Contains(
            Assert.ThrowsExactly<InvalidDataException>(
                () => SettlementRecoveryCheckpointSerializer.Decode(badState)).Message,
            "state");
    }

    [TestMethod]
    public void Decode_RejectsUnsignedFieldsThatWouldOverflowTheSignedModel()
    {
        // Retry count sits at offset 32 (magic 8 + version 1 + state 1 + reserved 2 +
        // chain id 4 + batch number 8 + artifact hash 32 = 56? no: see layout below).
        const int RetryCountOffset = 8 + 1 + 1 + 2 + 4 + 8 + 32;
        const int FirstFailureOffset = RetryCountOffset + 4;
        const int LastFailureOffset = FirstFailureOffset + 8;

        var retryOverflow = SettlementRecoveryCheckpointSerializer.Encode(Failed());
        BinaryPrimitives.WriteUInt32LittleEndian(retryOverflow.AsSpan(RetryCountOffset, 4), uint.MaxValue);
        StringAssert.Contains(
            Assert.ThrowsExactly<InvalidDataException>(
                () => SettlementRecoveryCheckpointSerializer.Decode(retryOverflow)).Message,
            "retry count");

        var firstOverflow = SettlementRecoveryCheckpointSerializer.Encode(Failed());
        BinaryPrimitives.WriteUInt64LittleEndian(firstOverflow.AsSpan(FirstFailureOffset, 8), ulong.MaxValue);
        StringAssert.Contains(
            Assert.ThrowsExactly<InvalidDataException>(
                () => SettlementRecoveryCheckpointSerializer.Decode(firstOverflow)).Message,
            "first failure");

        var lastOverflow = SettlementRecoveryCheckpointSerializer.Encode(Failed());
        BinaryPrimitives.WriteUInt64LittleEndian(lastOverflow.AsSpan(LastFailureOffset, 8), ulong.MaxValue);
        StringAssert.Contains(
            Assert.ThrowsExactly<InvalidDataException>(
                () => SettlementRecoveryCheckpointSerializer.Decode(lastOverflow)).Message,
            "last failure");
    }

    [TestMethod]
    public void Decode_RejectsFieldsThatFailValidation()
    {
        // A poisoned checkpoint with no retries is unreachable through Encode, so it is built
        // here by rewriting the state byte of a valid record.
        const int StateOffset = 9;
        var poisonedWithoutRetries = SettlementRecoveryCheckpointSerializer.Encode(
            Failed() with { RetryCount = 1 });
        poisonedWithoutRetries[StateOffset] = (byte)SettlementRecoveryState.Poisoned;

        // RetryCount is still 1, so this one is valid; corrupt it to zero to reach the guard.
        var invalid = (byte[])poisonedWithoutRetries.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(invalid.AsSpan(8 + 1 + 1 + 2 + 4 + 8 + 32, 4), 0);
        var exception = Assert.ThrowsExactly<InvalidDataException>(
            () => SettlementRecoveryCheckpointSerializer.Decode(invalid));
        StringAssert.Contains(exception.Message, "fields are inconsistent");
    }

    [TestMethod]
    public void Encode_RejectsInconsistentStates()
    {
        Assert.ThrowsExactly<ArgumentNullException>(
            () => SettlementRecoveryCheckpointSerializer.Encode(null!));
        Assert.ThrowsExactly<ArgumentNullException>(
            () => SettlementRecoveryCheckpointSerializer.Encode(Failed() with { ArtifactContentHash = null! }));

        // Poisoned without any retry.
        Assert.ThrowsExactly<ArgumentException>(() => SettlementRecoveryCheckpointSerializer.Encode(
            Failed() with { State = SettlementRecoveryState.Poisoned, RetryCount = 0 }));

        // Reset state must clear every failure detail.
        Assert.ThrowsExactly<ArgumentException>(() => SettlementRecoveryCheckpointSerializer.Encode(
            Reset() with { LastError = "stale" }));
        Assert.ThrowsExactly<ArgumentException>(() => SettlementRecoveryCheckpointSerializer.Encode(
            Reset() with { FirstFailureAtUnixMilliseconds = 5 }));
        Assert.ThrowsExactly<ArgumentException>(() => SettlementRecoveryCheckpointSerializer.Encode(
            Reset() with { LastFailureAtUnixMilliseconds = 5 }));

        // A failed state must carry timestamps in order and a non-blank error.
        Assert.ThrowsExactly<ArgumentException>(() => SettlementRecoveryCheckpointSerializer.Encode(
            Failed() with { FirstFailureAtUnixMilliseconds = 0 }));
        Assert.ThrowsExactly<ArgumentException>(() => SettlementRecoveryCheckpointSerializer.Encode(
            Failed() with { LastFailureAtUnixMilliseconds = 1_699_999_999_999 }));
        Assert.ThrowsExactly<ArgumentException>(() => SettlementRecoveryCheckpointSerializer.Encode(
            Failed() with { LastError = null }));
        Assert.ThrowsExactly<ArgumentException>(() => SettlementRecoveryCheckpointSerializer.Encode(
            Failed() with { LastError = "   " }));
        Assert.ThrowsExactly<ArgumentException>(() => SettlementRecoveryCheckpointSerializer.Encode(
            Failed() with { RetryCount = -1 }));
        Assert.ThrowsExactly<ArgumentException>(() => SettlementRecoveryCheckpointSerializer.Encode(
            Failed() with { State = (SettlementRecoveryState)99 }));
    }

    [TestMethod]
    public void Encode_AcceptsAPoisonedCheckpointWithRetries()
    {
        var poisoned = Failed() with { State = SettlementRecoveryState.Poisoned };

        var decoded = SettlementRecoveryCheckpointSerializer.Decode(
            SettlementRecoveryCheckpointSerializer.Encode(poisoned));

        Assert.AreEqual(poisoned, decoded);
    }
}
