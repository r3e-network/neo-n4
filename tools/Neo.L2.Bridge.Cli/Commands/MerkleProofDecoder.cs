using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Neo;

namespace Neo.L2.Bridge.Cli.Commands;

/// <summary>
/// Decodes the canonical Merkle-proof byte format emitted by
/// <c>Neo.L2.State.MerkleProofSerializer</c> + served via the
/// <c>getl2withdrawalproof</c> RPC method into the per-level sibling list the
/// <c>SharedBridge.FinalizeWithdrawalWithProof</c> contract expects.
/// </summary>
/// <remarks>
/// Wire layout (matches <c>Neo.L2.State.MerkleProofSerializer.Encode</c>):
/// <list type="bullet">
///   <item><c>[32B leaf]</c></item>
///   <item><c>[4B leafIndex LE]</c></item>
///   <item><c>[8B pathBitmap LE]</c></item>
///   <item><c>[4B siblingCount LE]</c></item>
///   <item><c>[32B*N siblings]</c> in leaf-to-root order (siblings[0] pairs with the leaf)</item>
/// </list>
/// Total size = 48 + 32×N bytes. Sibling order is leaf-to-root because the on-chain
/// <c>SettlementManager.VerifyWithdrawalLeafWithProof</c> consumes them in that order
/// (walks <c>leafIndex</c>'s bit at each level low-to-high).
/// </remarks>
internal sealed record DecodedMerkleProof(
    UInt256 Leaf,
    int LeafIndex,
    ulong PathBitmap,
    IReadOnlyList<UInt256> Siblings);

internal static class MerkleProofDecoder
{
    /// <summary>Header byte size before the sibling array (32 + 4 + 8 + 4 = 48).</summary>
    public const int HeaderSize = 32 + 4 + 8 + 4;
    public const int MaxSiblings = 64;

    /// <summary>Decode the proof bytes into the canonical sibling list (leaf-to-root order).</summary>
    public static IReadOnlyList<UInt256> Decode(ReadOnlyMemory<byte> proofBytes)
        => DecodeCore(proofBytes, validatePathBitmap: false).Siblings;

    /// <summary>Decode and validate the full Merkle proof header and sibling list.</summary>
    public static DecodedMerkleProof DecodeWithHeader(ReadOnlyMemory<byte> proofBytes)
        => DecodeCore(proofBytes, validatePathBitmap: true);

    private static DecodedMerkleProof DecodeCore(ReadOnlyMemory<byte> proofBytes, bool validatePathBitmap)
    {
        var span = proofBytes.Span;
        if (span.Length < HeaderSize)
            throw new InvalidDataException($"merkle proof bytes too short ({span.Length} < {HeaderSize})");
        var leaf = new UInt256(span.Slice(0, 32).ToArray());
        var rawLeafIndex = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(32, 4));
        if (rawLeafIndex > int.MaxValue)
            throw new InvalidDataException($"merkle proof leaf index {rawLeafIndex} exceeds int.MaxValue");
        var leafIndex = (int)rawLeafIndex;
        var pathBitmap = BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(36, 8));
        var siblingCount = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(44, 4));
        if (siblingCount < 0 || siblingCount > MaxSiblings)
            throw new InvalidDataException($"merkle proof sibling count {siblingCount} out of bounds [0, {MaxSiblings}]");
        var expected = checked(HeaderSize + siblingCount * 32);
        if (span.Length != expected)
            throw new InvalidDataException(
                $"merkle proof byte size {span.Length} != expected {expected} for {siblingCount} siblings");

        if (validatePathBitmap)
        {
            var expectedBitmap = 0UL;
            var residual = (ulong)leafIndex;
            for (var i = 0; i < siblingCount; i++)
            {
                if ((residual & 1UL) != 0UL)
                    expectedBitmap |= 1UL << i;
                residual >>= 1;
            }
            if (residual != 0 || pathBitmap != expectedBitmap)
            {
                throw new InvalidDataException(
                    $"merkle proof pathBitmap 0x{pathBitmap:x} does not match leafIndex {leafIndex} at depth {siblingCount}");
            }
        }

        var siblings = new UInt256[siblingCount];
        for (var i = 0; i < siblingCount; i++)
        {
            siblings[i] = new UInt256(span.Slice(HeaderSize + i * 32, 32).ToArray());
        }
        return new DecodedMerkleProof(leaf, leafIndex, pathBitmap, siblings);
    }
}
