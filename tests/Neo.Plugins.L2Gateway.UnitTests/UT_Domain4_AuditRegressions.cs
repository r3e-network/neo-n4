using System.Buffers.Binary;
using Neo.Cryptography.ECC;
using Neo.L2.Batch;
using Neo.L2.Persistence;
using Neo.L2.Proving.Attestation;
using Neo.Wallets;

namespace Neo.Plugins.L2Gateway.UnitTests;

[TestClass]
public class UT_Domain4_AuditRegressions
{
    private static UInt256 H(byte b) => new(Enumerable.Repeat(b, 32).ToArray());

    private static L2BatchCommitment MakeBatch(uint chainId, ulong batchNumber, byte proof = 0x11) => new()
    {
        ChainId = chainId,
        BatchNumber = batchNumber,
        FirstBlock = batchNumber * 10,
        LastBlock = batchNumber * 10 + 9,
        PreStateRoot = H(0x01),
        PostStateRoot = H(0x02),
        TxRoot = H(0x03),
        ReceiptRoot = H(0x04),
        WithdrawalRoot = H(0x05),
        L2ToL1MessageRoot = H(0x06),
        L2ToL2MessageRoot = H(0x07),
        DACommitment = H(0x08),
        PublicInputHash = H(0x09),
        ProofType = ProofType.Multisig,
        Proof = new byte[] { proof },
    };

    [TestMethod]
    public void BinaryTreeAggregator_CapsAggregateAt4096_AndRejectsConflictingDuplicates()
    {
        var agg = new BinaryTreeAggregator(new MerklePathRoundProver());
        for (ulong i = 1; i <= 4100; i++)
            agg.Submit(MakeBatch(1001, i));

        var first = agg.Aggregate()!;
        Assert.AreEqual(GatewayFinalityReferenceSerializer.MaxConstituents, first.Constituents.Count);
        Assert.AreEqual(4, agg.PendingCount);

        var second = agg.Aggregate()!;
        Assert.AreEqual(4, second.Constituents.Count);
        Assert.AreEqual(0, agg.PendingCount);

        var batch = MakeBatch(1001, 1, proof: 0x01);
        agg.Submit(batch);
        agg.Submit(batch); // Idempotent duplicate is allowed
        Assert.AreEqual(1, agg.PendingCount);

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            agg.Submit(MakeBatch(1001, 1, proof: 0x02)));
    }

    [TestMethod]
    public void PersistentGatewayOutbox_RejectsOverwritingConfirmedConstituents()
    {
        using var kv = new InMemoryKeyValueStore();
        using var outbox = new PersistentGatewayOutbox(kv, ownsStore: false);
        var b1 = MakeBatch(1001, 1);
        Assert.IsTrue(outbox.Enqueue(b1));

        var agg = new BinaryTreeAggregator(new MerklePathRoundProver());
        agg.Submit(b1);
        var commitment = agg.Aggregate()!;
        var binding = GatewayProofBindingSerializer.Create(
            UInt160.Parse("0x" + new string('a', 40)),
            H(0xD1),
            1,
            commitment,
            1,
            H(0xA1));
        var checkpoint = new GatewayPublicationCheckpoint
        {
            BatchEpoch = 1,
            Commitment = commitment,
            Binding = binding,
            Proof = Enumerable.Repeat((byte)0x5A, Sp1GatewayProofProver.Groth16ProofSize).ToArray(),
            State = GatewayOutboxState.Proving,
            RetryCount = 0,
            StartedAtUnixMilliseconds = 1_000,
        };
        outbox.SavePublication(checkpoint);
        outbox.MarkConfirmed(checkpoint);

        Assert.ThrowsExactly<InvalidOperationException>(() => outbox.SavePublication(checkpoint));
    }

    [TestMethod]
    public void MerklePathRoundProver_RejectsLengthOverflowAndTrailingBytes()
    {
        var overflowProof = new byte[1 + 8 + 4 + 4];
        overflowProof[0] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(overflowProof.AsSpan(9, 4), int.MaxValue);
        Assert.ThrowsExactly<InvalidDataException>(() =>
            MerklePathRoundProver.ProveLeaf(overflowProof, 0, 2));

        var valid = new MerklePathRoundProver().Combine(
            new RoundResult { MessageRootContribution = H(1), ProofBytes = Array.Empty<byte>() },
            new RoundResult { MessageRootContribution = H(2), ProofBytes = Array.Empty<byte>() });
        var withTrailing = valid.ProofBytes.ToArray().Concat(new byte[] { 0x99 }).ToArray();
        Assert.ThrowsExactly<InvalidDataException>(() =>
            MerklePathRoundProver.ProveLeaf(withTrailing, 0, 2));
    }

    [TestMethod]
    public void MultisigRoundProver_RejectsUnknownOrInvalidSignatures()
    {
        var kp1 = new KeyPair(Enumerable.Repeat((byte)0x11, 32).ToArray());
        var rogue = new KeyPair(Enumerable.Repeat((byte)0x22, 32).ToArray());
        var prover = new MultisigRoundProver(new BadSignerSet(kp1.PublicKey, rogue.PublicKey), 1);

        var left = new RoundResult { MessageRootContribution = H(1), ProofBytes = Array.Empty<byte>() };
        var right = new RoundResult { MessageRootContribution = H(2), ProofBytes = Array.Empty<byte>() };
        Assert.ThrowsExactly<InvalidOperationException>(() => prover.Combine(left, right));
    }

    [TestMethod]
    public async Task L2GatewayPlugin_PublishAggregateAsync_RollsBackPendingOnOutboxSaveFailure()
    {
        using var kv = new ThrowOnPublicationPutStore();
        using var outbox = new PersistentGatewayOutbox(kv, ownsStore: false);
        var aggregator = new BinaryTreeAggregator(new MerklePathRoundProver());
        using var plugin = new L2GatewayPlugin();
        plugin.UseAggregator(aggregator);
        plugin.UsePersistentOutbox(outbox, ownsOutbox: false);
        plugin.ConfigureGlobalRootPublication(
            new StubProver(),
            new StubPublisher(),
            UInt160.Parse("0x" + new string('a', 40)),
            H(0xD1),
            H(0xA1));

        plugin.ReceiveBatch(MakeBatch(1001, 1));
        Assert.AreEqual(1, aggregator.PendingCount);

        await Assert.ThrowsExactlyAsync<IOException>(async () => await plugin.PublishAggregateAsync(1));
        Assert.AreEqual(1, aggregator.PendingCount, "constituents must be restored on outbox failure");
    }

    private sealed class BadSignerSet(ECPoint validatorKey, ECPoint unknownKey) : ISignerSet
    {
        public IReadOnlyList<ECPoint> ValidatorKeys { get; } = [validatorKey];
        public ValueTask<IReadOnlyList<SignerSignature>> SignAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<SignerSignature> sigs =
            [
                new SignerSignature { PublicKey = unknownKey, Signature = new byte[64] },
                new SignerSignature { PublicKey = validatorKey, Signature = new byte[64] }, // invalid zero sig
            ];
            return ValueTask.FromResult(sigs);
        }
    }

    private sealed class StubProver : IGatewayProofProver
    {
        public byte ProofSystem => 1;
        public byte AggregationBackendId => MerklePathRoundProver.ConstBackendId;
        public ValueTask<ReadOnlyMemory<byte>> ProveAsync(GatewayProofBinding b, AggregatedCommitment c, CancellationToken ct = default)
            => ValueTask.FromResult<ReadOnlyMemory<byte>>(new byte[Sp1GatewayProofProver.Groth16ProofSize]);
    }

    private sealed class StubPublisher : IProofBoundGlobalRootPublisher
    {
        public ValueTask<UInt256> PublishGlobalRootAsync(GatewayProofBinding b, AggregatedCommitment c, ReadOnlyMemory<byte> p, CancellationToken ct = default)
            => ValueTask.FromResult(H(0xFF));
    }

    private sealed class ThrowOnPublicationPutStore : IL2KeyValueStore
    {
        private readonly InMemoryKeyValueStore _inner = new();
        public long Count => _inner.Count;
        public byte[]? Get(ReadOnlySpan<byte> key) => _inner.Get(key);
        public bool Contains(ReadOnlySpan<byte> key) => _inner.Contains(key);
        public void Put(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
        {
            if (System.Text.Encoding.UTF8.GetString(key) == "neo4:gateway:publication")
                throw new IOException("simulated disk failure");
            _inner.Put(key, value);
        }
        public bool TryPut(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
        {
            if (System.Text.Encoding.UTF8.GetString(key) == "neo4:gateway:publication")
                throw new IOException("simulated disk failure");
            return _inner.TryPut(key, value);
        }
        public bool CompareExchange(ReadOnlySpan<byte> key, ReadOnlySpan<byte> expectedValue, ReadOnlySpan<byte> newValue)
        {
            if (System.Text.Encoding.UTF8.GetString(key) == "neo4:gateway:publication")
                throw new IOException("simulated disk failure");
            return _inner.CompareExchange(key, expectedValue, newValue);
        }
        public bool Delete(ReadOnlySpan<byte> key) => _inner.Delete(key);
        public IEnumerable<(byte[] Key, byte[] Value)> EnumeratePrefix(ReadOnlySpan<byte> prefix) => _inner.EnumeratePrefix(prefix);
        public IEnumerable<(byte[] Key, byte[] Value)> EnumerateRange(ReadOnlySpan<byte> startInclusive, ReadOnlySpan<byte> endExclusive)
            => _inner.EnumerateRange(startInclusive, endExclusive);
        public void Dispose() => _inner.Dispose();
    }
}
