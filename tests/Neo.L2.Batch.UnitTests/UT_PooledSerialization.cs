namespace Neo.L2.Batch.UnitTests;

[TestClass]
public class UT_PooledSerialization
{
    private static UInt256 H(char c) => UInt256.Parse("0x" + new string(c, 64));

    private static L2BatchCommitment MakeCommitment(int seed) => new()
    {
        ChainId = 1099,
        BatchNumber = 7,
        FirstBlock = 100,
        LastBlock = 200,
        PreStateRoot = H('a'),
        PostStateRoot = H('b'),
        TxRoot = H('c'),
        ReceiptRoot = H('d'),
        WithdrawalRoot = H('e'),
        L2ToL1MessageRoot = H('f'),
        L2ToL2MessageRoot = H('1'),
        DACommitment = H('2'),
        PublicInputHash = H('3'),
        ProofType = ProofType.Zk,
        Proof = new byte[1 + (seed % 64)],
    };

    [TestMethod]
    public void WriteTo_PreservesPrefixAndSuffixAndRejectsShortBuffersBeforeWriting()
    {
        var batch = MakeCommitment(3) with { Proof = new byte[] { 3, 4, 5 } };
        var expected = BatchSerializer.Encode(batch);
        var buffer = new byte[expected.Length + 2];
        Array.Fill(buffer, (byte)0xFF);
        Assert.ThrowsExactly<ArgumentException>(() => BatchSerializer.WriteTo(batch, buffer.AsSpan(1, expected.Length - 1)));
        Assert.IsTrue(Array.TrueForAll(buffer, b => b == 0xFF));
        Assert.AreEqual(expected.Length, BatchSerializer.WriteTo(batch, buffer.AsSpan(1)));
        CollectionAssert.AreEqual(expected, buffer[1..^1]);
        Assert.AreEqual((byte)0xFF, buffer[0]);
        Assert.AreEqual((byte)0xFF, buffer[^1]);
    }

    [TestMethod]
    public void PooledSerialize_MatchesBatchSerializer_ByteForByte()
    {
        // The pooled path is a pure allocation optimization: its output must be
        // byte-identical to the canonical (non-pooled) encoder.
        var commitment = MakeCommitment(3);
        var canonical = BatchSerializer.Encode(commitment);
        var pooled = PooledBatchSerializer.Serialize(commitment);
        CollectionAssert.AreEqual(canonical, pooled);
    }

    [TestMethod]
    public void PooledSerialize_PublicInputs_MatchesCanonicalEncoder()
    {
        var inputs = new PublicInputs
        {
            ChainId = 1099,
            ForcedQueueBinding = ForcedQueueBinding.Compute(1099, 0, []),
            BatchNumber = 7,
            FirstBlock = 1,
            LastBlock = 2,
            PreStateRoot = H('a'),
            PostStateRoot = H('b'),
            TxRoot = H('c'),
            ReceiptRoot = H('d'),
            WithdrawalRoot = H('e'),
            L2ToL1MessageRoot = H('f'),
            L2ToL2MessageRoot = H('1'),
            L1MessageHash = H('2'),
            DACommitment = H('3'),
            BlockContextHash = H('4'),
        };
        var canonical = BatchSerializer.EncodePublicInputs(inputs);
        var pooled = PooledBatchSerializer.Serialize(inputs);
        CollectionAssert.AreEqual(canonical, pooled);
    }

    [TestMethod]
    public void CopyToPooledBuffer_PreservesEachTransactionInOrder()
    {
        // The owner hands back one pooled memory per transaction (same count, same
        // order, same bytes) — the array-of-memories shape the executor consumes.
        var first = new ReadOnlyMemory<byte>(new byte[] { 1, 2, 3 });
        var second = new ReadOnlyMemory<byte>(new byte[] { 4, 5 });
        using var owner = PooledTransactionArrays.CopyToPooledBuffer(new[] { first, second });
        var copied = owner.Memory.ToArray();
        Assert.AreEqual(2, copied.Length);
        CollectionAssert.AreEqual(first.ToArray(), copied[0].ToArray());
        CollectionAssert.AreEqual(second.ToArray(), copied[1].ToArray());
    }

    [TestMethod]
    public void CopyToPooledBuffer_EmptyListProducesEmptyBuffer()
    {
        using var owner = PooledTransactionArrays.CopyToPooledBuffer(
            Array.Empty<ReadOnlyMemory<byte>>());
        Assert.AreEqual(0, owner.Memory.Length);
    }

    [TestMethod]
    public void WrapTransactionInPool_CopiesBytes()
    {
        var transaction = new byte[] { 9, 8, 7, 6 };
        using var owner = PooledTransactionArrays.WrapTransactionInPool(transaction);
        CollectionAssert.AreEqual(transaction, owner.Memory.ToArray());
        // Mutating the source after wrapping must not affect the pooled copy.
        transaction[0] = 0xFF;
        Assert.AreEqual(9, owner.Memory.Span[0]);
    }
}
