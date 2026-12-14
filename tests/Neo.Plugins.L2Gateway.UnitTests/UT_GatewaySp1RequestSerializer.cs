using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.L2;
using Neo.L2.Batch;
using Neo.Plugins.L2Gateway;

namespace Neo.Plugins.L2Gateway.UnitTests;

/// <summary>
/// Byte-equivalence tests for the single-pass <see cref="GatewaySp1RequestSerializer"/>.
/// </summary>
/// <remarks>
/// See doc.md §4. The serializer was rewritten from a two-pass shape (encode each
/// constituent into its own array, then copy into the request) to a single pass that
/// writes straight into the final buffer via <see cref="BatchSerializer.WriteTo"/>.
/// The framing is consumed by the Rust Gateway guest, so the rewrite is pinned here
/// against an independent reference implementation of the original layout rather
/// than against itself.
/// </remarks>
[TestClass]
public class UT_GatewaySp1RequestSerializer
{
    private static ReadOnlySpan<byte> Magic => "NEO4GWP1"u8;

    [TestMethod]
    public void Encode_MatchesTheOriginalTwoPassFraming_ForOneConstituent()
        => AssertMatchesReference(1, proofBytes: 356);

    [TestMethod]
    public void Encode_MatchesTheOriginalTwoPassFraming_ForManyConstituents()
        => AssertMatchesReference(7, proofBytes: 356);

    [TestMethod]
    public void Encode_MatchesTheOriginalTwoPassFraming_ForMaximalProofs()
        => AssertMatchesReference(3, proofBytes: 64 * 1024);

    [TestMethod]
    public void Encode_MatchesTheOriginalTwoPassFraming_ForVariableProofLengths()
    {
        // Lengths around the 321-byte fixed header keep the length prefix honest.
        foreach (var proofBytes in new[] { 1, 2, 3, 255, 256, 257, 4096 })
            AssertMatchesReference(2, proofBytes);
    }

    [TestMethod]
    public void Encode_RejectsConstituentsWhoseProofIsNotZk()
    {
        var constituents = BuildConstituents(1, proofBytes: 356);
        var nonZk = constituents[0] with { ProofType = ProofType.Multisig };
        var binding = BuildBinding([nonZk]);
        Assert.ThrowsExactly<ArgumentException>(
            () => GatewaySp1RequestSerializer.Encode(binding, [nonZk]));
    }

    [TestMethod]
    public void Encode_RejectsConstituentsWithAnEmptyProof()
    {
        var constituents = BuildConstituents(1, proofBytes: 356);
        var empty = constituents[0] with { Proof = ReadOnlyMemory<byte>.Empty };
        var binding = BuildBinding([empty]);
        Assert.ThrowsExactly<ArgumentException>(
            () => GatewaySp1RequestSerializer.Encode(binding, [empty]));
    }

    [TestMethod]
    public void Encode_RejectsARequestThatExceedsTheSizeCeiling()
    {
        // Each proof is capped at 1 MiB by BatchSerializer, so the 64 MiB request
        // ceiling is only reachable with many maximal constituents. 70 × 1 MiB
        // crosses it while every individual commitment stays valid.
        var constituents = BuildConstituents(70, proofBytes: 1024 * 1024);
        var binding = BuildBinding(constituents);
        Assert.ThrowsExactly<ArgumentException>(
            () => GatewaySp1RequestSerializer.Encode(binding, constituents));
    }

    [TestMethod]
    public void Encode_AcceptsARequestJustUnderTheSizeCeiling()
    {
        // 60 × 1 MiB stays under 64 MiB, pinning the boundary from the other side.
        var constituents = BuildConstituents(60, proofBytes: 1024 * 1024);
        var binding = BuildBinding(constituents);
        var request = GatewaySp1RequestSerializer.Encode(binding, constituents);
        Assert.IsTrue(request.Length <= GatewaySp1RequestSerializer.MaxRequestBytes);
    }

    private static void AssertMatchesReference(int constituentCount, int proofBytes)
    {
        var constituents = BuildConstituents(constituentCount, proofBytes);
        var binding = BuildBinding(constituents);

        var actual = GatewaySp1RequestSerializer.Encode(binding, constituents);
        var expected = ReferenceEncode(binding, constituents);

        CollectionAssert.AreEqual(
            expected, actual,
            $"single-pass framing diverged for {constituentCount} constituent(s) " +
            $"with {proofBytes}-byte proofs");
    }

    /// <summary>
    /// The original two-pass framing, reimplemented independently so the test does
    /// not share code with the implementation it guards.
    /// </summary>
    private static byte[] ReferenceEncode(
        GatewayProofBinding binding, IReadOnlyList<L2BatchCommitment> constituents)
    {
        var encoded = new byte[constituents.Count][];
        var totalLength = GatewaySp1RequestSerializer.HeaderSize;
        for (var index = 0; index < constituents.Count; index++)
        {
            encoded[index] = BatchSerializer.Encode(constituents[index]);
            totalLength += 4 + encoded[index].Length;
        }

        var request = new byte[totalLength];
        var span = request.AsSpan();
        var position = 0;
        Magic.CopyTo(span);
        position += Magic.Length;
        var bindingBytes = GatewayProofBindingSerializer.Encode(binding);
        bindingBytes.CopyTo(span.Slice(position, GatewayProofBindingSerializer.EncodedSize));
        position += GatewayProofBindingSerializer.EncodedSize;
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(position, 4), (uint)constituents.Count);
        position += 4;
        foreach (var bytes in encoded)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(position, 4), (uint)bytes.Length);
            position += 4;
            bytes.CopyTo(span.Slice(position, bytes.Length));
            position += bytes.Length;
        }
        return request;
    }

    private static IReadOnlyList<L2BatchCommitment> BuildConstituents(int count, int proofBytes)
    {
        var random = new Random(1234);
        var constituents = new List<L2BatchCommitment>(count);
        for (var index = 0; index < count; index++)
        {
            var proof = new byte[proofBytes];
            random.NextBytes(proof);
            // Distinct (chainId, batchNumber) pairs satisfy the canonical order rule.
            var chainId = (uint)(1 + index / 3);
            var batchNumber = (ulong)(1 + index % 3);
            constituents.Add(new L2BatchCommitment
            {
                ChainId = chainId,
                BatchNumber = batchNumber,
                FirstBlock = 1000,
                LastBlock = 1099,
                PreStateRoot = RandomUInt256(random),
                PostStateRoot = RandomUInt256(random),
                TxRoot = RandomUInt256(random),
                ReceiptRoot = RandomUInt256(random),
                WithdrawalRoot = RandomUInt256(random),
                L2ToL1MessageRoot = RandomUInt256(random),
                L2ToL2MessageRoot = RandomUInt256(random),
                DACommitment = RandomUInt256(random),
                PublicInputHash = RandomUInt256(random),
                ProofType = ProofType.Zk,
                Proof = proof,
            });
        }
        return constituents;
    }

    private static GatewayProofBinding BuildBinding(IReadOnlyList<L2BatchCommitment> constituents)
    {
        var commitment = new AggregatedCommitment
        {
            Constituents = constituents,
            ConstituentCommitmentsRoot =
                GatewayProofBindingSerializer.ComputeConstituentCommitmentsRoot(constituents),
            GlobalMessageRoot = Sp1RecursiveRoundProver.ComputeGlobalMessageRoot(constituents),
            AggregatedProof = ReadOnlyMemory<byte>.Empty,
            BackendId = 1,
        };
        var router = new byte[20];
        for (var i = 0; i < router.Length; i++) router[i] = (byte)(i + 1);
        return GatewayProofBindingSerializer.Create(
            messageRouter: new UInt160(router),
            replayDomain: RandomUInt256(new Random(7)),
            batchEpoch: 42,
            commitment: commitment,
            proofSystem: 3,
            verificationKeyId: RandomUInt256(new Random(9)));
    }

    private static UInt256 RandomUInt256(Random random)
    {
        var bytes = new byte[32];
        random.NextBytes(bytes);
        // Keep the value non-zero so binding validation does not reject it.
        bytes[0] |= 1;
        return new UInt256(bytes);
    }
}
