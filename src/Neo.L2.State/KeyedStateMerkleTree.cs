using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Neo.Cryptography;

namespace Neo.L2.State;

/// <summary>
/// Binary Merkle tree over sorted-key (key, value) pairs. The L2 state-root
/// commitment used by <see cref="L2BatchCommitment.PostStateRoot"/> when running
/// the production <c>MerkleStateBatchExecutor</c>.
/// </summary>
/// <remarks>
/// <para>
/// Same cryptographic primitive as the production L2s use (ZKsync, Polygon zkEVM,
/// Optimism) for state roots — not Ethereum mainnet's MPT. Real Merkle commitments
/// over sorted (key, value) pairs hashed pairwise up to a single root. Inclusion
/// proofs are canonical sibling lists in leaf-to-root order.
/// </para>
/// <para>
/// Wire format of a leaf: <c>Hash256([4B keyLen LE][keyBytes][4B valueLen LE][valueBytes])</c>.
/// Length-prefixing prevents the (key, value) ↔ (key+suffix, value-suffix) ambiguity
/// that flat concatenation would introduce.
/// </para>
/// <para>
/// No domain-separation tags: leaves and internal nodes share the bare
/// <c>Hash256</c> primitive with no 0x00 leaf / 0x01 node prefix. This is a deliberate
/// choice, not an oversight — the on-chain <c>NeoHub.SettlementManager.VerifyStateLeafWithProof</c>
/// verifier uses the identical untagged construction, and the length-prefixed leaf preimage
/// (whose first 4 bytes are a small keyLen) already constrains forging an internal-node
/// preimage that also parses as a leaf. Any future revision that adds leaf/node domain tags
/// MUST change both this off-chain tree and the on-chain verifier together, or state proofs
/// will stop verifying.
/// </para>
/// <para>
/// Tree composition delegates to <see cref="MerkleTree"/> (Neo classic Hash256 with
/// odd-leaf duplication). This convention matches the on-chain
/// <c>NeoHub.SettlementManager.VerifyStateLeafWithProof</c> verifier byte-for-byte:
/// every level has a sibling (the trailing odd leaf is paired with itself), and the
/// verifier folds leaf-to-root using the leaf-index's low bit at level i to decide
/// whether the running hash sits left (bit=0) or right (bit=1) of the sibling.
/// </para>
/// <para>
/// Determinism contract: same set of (key, value) pairs → byte-identical root,
/// regardless of insertion order. Iteration order at leaf level is canonical
/// (lexicographic on key bytes).
/// </para>
/// </remarks>
public static class KeyedStateMerkleTree
{
    /// <summary>Maximum key size in bytes. Rejects keys above this to prevent memory exhaustion.</summary>
    public const int MaxKeySize = 1 * 1024; // 1 KiB

    /// <summary>Maximum value size in bytes. Rejects values above this to prevent OOM.</summary>
    public const int MaxValueSize = 1 * 1024 * 1024; // 1 MiB

    /// <summary>
    /// Compute the root of a binary Merkle tree over <paramref name="pairs"/>.
    /// Empty input → <see cref="UInt256.Zero"/>.
    /// </summary>
    public static UInt256 ComputeRoot(IEnumerable<(byte[] Key, byte[] Value)> pairs)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        var leaves = SortAndHash(pairs.Select(static p => ((ReadOnlyMemory<byte>)p.Key, (ReadOnlyMemory<byte>)p.Value)));
        return MerkleTree.ComputeRoot(leaves);
    }

    /// <summary>
    /// Compute the root of a binary Merkle tree over <paramref name="pairs"/> without copying key/value buffers.
    /// Empty input → <see cref="UInt256.Zero"/>.
    /// </summary>
    public static UInt256 ComputeRoot(IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> pairs)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        var leaves = SortAndHash(pairs);
        return MerkleTree.ComputeRoot(leaves);
    }

    /// <summary>
    /// Compute the canonical sibling-list inclusion proof for the leaf at
    /// <paramref name="leafIndex"/> in a tree built from <paramref name="pairs"/>
    /// (sorted lexicographically by key).
    /// </summary>
    /// <returns>Sibling hashes in leaf-to-root order — i.e. element 0 pairs with
    /// the leaf at level 0, element 1 pairs with the result at level 1, etc.
    /// Matches the order consumed by the on-chain <c>VerifyStateLeafWithProof</c>
    /// fold loop.</returns>
    public static IReadOnlyList<UInt256> Prove(IEnumerable<(byte[] Key, byte[] Value)> pairs, int leafIndex)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        var leaves = SortAndHash(pairs.Select(static p => ((ReadOnlyMemory<byte>)p.Key, (ReadOnlyMemory<byte>)p.Value)));
        if (leafIndex < 0 || leafIndex >= leaves.Length)
            throw new ArgumentOutOfRangeException(nameof(leafIndex), $"leafIndex {leafIndex} out of [0, {leaves.Length})");
        if (leaves.Length <= 1) return Array.Empty<UInt256>();

        var tree = new MerkleTree(leaves);
        var proof = tree.GetProof(leafIndex);
        return proof.Siblings;
    }

    /// <summary>
    /// Verify a leaf inclusion proof. <see langword="true"/> iff hashing the
    /// leaf up through <paramref name="siblings"/> in leaf-to-root order, using
    /// the leaf-index bits to decide left/right pairing at each level, reproduces
    /// <paramref name="root"/>. Fold logic matches <c>SettlementManager.VerifyStateLeafWithProof</c>
    /// byte-for-byte.
    /// </summary>
    public static bool Verify(UInt256 root, byte[] key, byte[] value, int leafIndex, int totalLeaves, IReadOnlyList<UInt256> siblings)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(siblings);
        if (totalLeaves <= 0) return false;
        if (leafIndex < 0 || leafIndex >= totalLeaves) return false;
        if (key.Length > MaxKeySize || value.Length > MaxValueSize) return false;
        if (totalLeaves == 1) return siblings.Count == 0 && HashLeaf(key, value) == root;
        if (siblings.Count > 64) return false;
        var expectedDepth = System.Numerics.BitOperations.Log2((uint)totalLeaves - 1u) + 1;
        if (siblings.Count != expectedDepth) return false;

        // Neo classic walk: leaf-to-root, every level has a sibling, idx bit
        // decides left/right. Same loop the on-chain verifier runs.
        var current = HashLeaf(key, value);
        var idx = (ulong)leafIndex;
        for (var i = 0; i < siblings.Count; i++)
        {
            var sib = siblings[i];
            if (sib is null) return false;
            current = ((idx & 1UL) == 0UL)
                ? HashPair(current, sib)
                : HashPair(sib, current);
            idx >>= 1;
        }
        return idx == 0UL && current == root;
    }

    /// <summary>Hash one leaf with length-prefixed key + value (canonical, unambiguous).</summary>
    public static UInt256 HashLeaf(byte[] key, byte[] value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        return HashLeaf(key.AsSpan(), value.AsSpan());
    }

    /// <summary>Hash one leaf with length-prefixed key + value without allocating for small leaves.</summary>
    public static UInt256 HashLeaf(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
    {
        if (key.Length > MaxKeySize)
            throw new ArgumentException($"Key exceeds max size {MaxKeySize} (got {key.Length})", nameof(key));
        if (value.Length > MaxValueSize)
            throw new ArgumentException($"Value exceeds max size {MaxValueSize} (got {value.Length})", nameof(value));
        var size = checked(4 + key.Length + 4 + value.Length);
        byte[]? rented = size > 512 ? System.Buffers.ArrayPool<byte>.Shared.Rent(size) : null;
        try
        {
            Span<byte> buf = rented is null ? stackalloc byte[size] : rented.AsSpan(0, size);
            BinaryPrimitives.WriteInt32LittleEndian(buf.Slice(0, 4), key.Length);
            key.CopyTo(buf.Slice(4));
            BinaryPrimitives.WriteInt32LittleEndian(buf.Slice(4 + key.Length, 4), value.Length);
            value.CopyTo(buf.Slice(8 + key.Length));
            Span<byte> first = stackalloc byte[32];
            Span<byte> second = stackalloc byte[32];
            System.Security.Cryptography.SHA256.HashData(buf, first);
            System.Security.Cryptography.SHA256.HashData(first, second);
            return new UInt256(second);
        }
        finally
        {
            if (rented is not null)
                System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static UInt256[] SortAndHash(IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> pairs)
    {
        var sorted = pairs.ToArray();
        Array.Sort(sorted, static (left, right) => left.Key.Span.SequenceCompareTo(right.Key.Span));
        for (var i = 1; i < sorted.Length; i++)
        {
            if (sorted[i - 1].Key.Span.SequenceEqual(sorted[i].Key.Span))
                throw new ArgumentException("Duplicate key in state Merkle tree input.", nameof(pairs));
        }
        var leaves = new UInt256[sorted.Length];
        for (var i = 0; i < sorted.Length; i++)
            leaves[i] = HashLeaf(sorted[i].Key.Span, sorted[i].Value.Span);
        return leaves;
    }

    private static UInt256 HashPair(UInt256 left, UInt256 right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        Span<byte> buf = stackalloc byte[64];
        left.GetSpan().CopyTo(buf);
        right.GetSpan().CopyTo(buf[32..]);
        Span<byte> first = stackalloc byte[32];
        Span<byte> second = stackalloc byte[32];
        System.Security.Cryptography.SHA256.HashData(buf, first);
        System.Security.Cryptography.SHA256.HashData(first, second);
        return new UInt256(second);
    }
}
