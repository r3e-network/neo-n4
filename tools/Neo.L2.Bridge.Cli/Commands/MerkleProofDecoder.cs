using System;
using System.Collections.Generic;
using System.IO;
using Neo.L2.State;

namespace Neo.L2.Bridge.Cli.Commands;

/// <summary>Decode canonical §11 proofs and report malformed RPC bytes as data errors.</summary>
internal static class MerkleProofDecoder
{
    public const int HeaderSize = MerkleProofSerializer.HeaderSize;
    public const int MaxSiblings = MerkleProofSerializer.MaxDepth;

    public static IReadOnlyList<UInt256> Decode(ReadOnlyMemory<byte> bytes) => DecodeProof(bytes).Siblings;

    public static MerkleProof DecodeWithHeader(ReadOnlyMemory<byte> bytes)
    {
        var proof = DecodeProof(bytes);
        if (!MerkleProof.IsValidPath(proof.LeafIndex, proof.PathBitmap, proof.Siblings.Count))
            throw new InvalidDataException(
                $"Merkle proof pathBitmap 0x{proof.PathBitmap:x} does not match leafIndex {proof.LeafIndex} at depth {proof.Siblings.Count}.");
        return proof;
    }

    private static MerkleProof DecodeProof(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length < HeaderSize)
            throw new InvalidDataException($"Merkle proof bytes too short ({bytes.Length} < {HeaderSize}).");
        try
        {
            return MerkleProofSerializer.Decode(bytes.Span);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException($"Invalid Merkle proof. {ex.Message}", ex);
        }
    }
}
