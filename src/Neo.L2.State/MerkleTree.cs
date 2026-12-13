using System.Numerics;
using System.Security.Cryptography;

namespace Neo.L2.State;

/// <summary>
/// Binary Merkle tree with inclusion-proof support, matching Neo's hashing convention
/// (<c>Hash256</c> over the concatenated children, odd-leaf duplication).
/// </summary>
/// <remarks>
/// See doc.md §7.3. Uses the same root construction as <see cref="Neo.Cryptography.MerkleTree"/> so the
/// roots produced here match what Neo's existing MerkleTree.ComputeRoot would produce.
/// We add proof generation and verification, which Neo's tree does not expose.
/// </remarks>
public sealed class MerkleTree
{
    private readonly UInt256[][] _levels;

    /// <summary>Root of the tree (or <see cref="UInt256.Zero"/> when empty).</summary>
    public UInt256 Root => LeafCount == 0 ? new UInt256() : new UInt256(_levels[^1][0].GetSpan());

    /// <summary>Number of leaves the tree was built from.</summary>
    public int LeafCount => _levels[0].Length;

    /// <summary>Depth of the tree (number of edges from leaf to root, 0 for single-leaf).</summary>
    public int Depth => _levels.Length - 1;

    /// <summary>
    /// Build a Merkle tree from <paramref name="leaves"/>. The order of leaves is preserved.
    /// </summary>
    public MerkleTree(IReadOnlyList<UInt256> leaves) : this(leaves, copyHashes: true) { }

    // MessageTree and WithdrawalTree already own private copies of all leaves.
    internal static MerkleTree FromOwnedLeaves(List<UInt256> leaves) => new(leaves, copyHashes: false);

    private MerkleTree(IReadOnlyList<UInt256> leaves, bool copyHashes)
    {
        ArgumentNullException.ThrowIfNull(leaves);
        var current = new UInt256[leaves.Count];
        for (var i = 0; i < current.Length; i++)
        {
            var leaf = leaves[i] ?? throw new ArgumentException($"leaves[{i}] is null", nameof(leaves));
            current[i] = copyHashes ? new UInt256(leaf.GetSpan()) : leaf;
        }
        var levels = new List<UInt256[]> { current };

        while (current.Length > 1)
        {
            var next = new UInt256[current.Length / 2 + current.Length % 2];
            for (var i = 0; i < next.Length; i++)
            {
                var left = current[i * 2];
                var right = (i * 2 + 1 < current.Length) ? current[i * 2 + 1] : left;
                next[i] = CombineHash(left, right);
            }
            levels.Add(next);
            current = next;
        }

        _levels = [.. levels];
    }

    /// <summary>Compute only the root, without retaining intermediate levels.</summary>
    public static UInt256 ComputeRoot(IReadOnlyList<UInt256> leaves)
    {
        ArgumentNullException.ThrowIfNull(leaves);
        var count = leaves.Count;
        if (count == 0) return new UInt256();
        if (count == 1)
        {
            var leaf = leaves[0] ?? throw new ArgumentException("leaves[0] is null", nameof(leaves));
            return new UInt256(leaf.GetSpan());
        }

        var tree = new Accumulator(stackalloc byte[Accumulator.WorkspaceSize]);
        for (var i = 0; i < count; i++)
        {
            var leaf = leaves[i] ?? throw new ArgumentException($"leaves[{i}] is null", nameof(leaves));
            tree.Append(leaf.GetSpan());
        }
        return tree.Finish();
    }

    // Async callers need to keep pending subtrees across awaits. Only the
    // workspace and leaf count survive between calls to the same reducer.
    internal sealed class StreamingRoot
    {
        private readonly byte[] _workspace;
        private readonly int _leafCount;
        private UInt256? _single;
        private int _count;

        internal StreamingRoot(int leafCount)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(leafCount);
            _leafCount = leafCount;
            var depth = BitOperations.Log2(BitOperations.RoundUpToPowerOf2((uint)leafCount));
            _workspace = leafCount <= 1 ? [] : new byte[(depth + 2) * UInt256.Length];
        }

        internal void Append(ReadOnlySpan<byte> hash)
        {
            if ((uint)_count >= (uint)_leafCount)
                throw new InvalidOperationException("Merkle tree already contains all expected leaves");
            if (hash.Length != UInt256.Length)
                throw new ArgumentException("Expected a 32-byte leaf hash", nameof(hash));
            if (_leafCount == 1)
            {
                _single = new UInt256(hash);
                _count = 1;
                return;
            }
            var tree = new Accumulator(_workspace, (uint)_count);
            tree.Append(hash);
            _count++;
        }

        internal UInt256 Finish()
        {
            if (_count != _leafCount)
                throw new InvalidOperationException("Merkle tree is incomplete or already finalized");
            var tree = new Accumulator(_workspace, (uint)_count);
            _count = -1;
            return _single ?? tree.Finish();
        }
    }

    // One complete subtree for each set bit of the leaf count. A carry merges
    // the older (left) subtree and the new (right) subtree, just like the full tree.
    internal ref struct Accumulator(Span<byte> workspace, uint count = 0)
    {
        // An int-sized input can reach level 31 after padding the right edge.
        internal const int WorkspaceSize = 33 * UInt256.Length;
        private readonly Span<byte> _workspace = workspace;
        private uint _count = count;
        private uint _proofIndex;
        private List<UInt256>? _siblings;

        // The next leaf may be identified by its key during a single ordered scan.
        // All previously merged subtrees are to its left and still available as siblings.
        internal void TrackNextLeaf(List<UInt256> siblings)
        {
            _proofIndex = _count;
            _siblings = siblings;
        }

        // Store higher levels first. During a carry the slot immediately after
        // the left hash is free for its right sibling. Level -1 is scratch space.
        private Span<byte> Node(int level, int length = 1)
            => _workspace.Slice(_workspace.Length - (level + 2) * UInt256.Length, length * UInt256.Length);

        internal void Append(scoped ReadOnlySpan<byte> hash)
        {
            if (_count == int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(hash), "Merkle tree exceeds the supported leaf count.");
            AddSubtree(hash, 0);
        }

        private void AddSubtree(scoped ReadOnlySpan<byte> hash, int level)
        {
            var size = 1u << level;
            if ((_count & size) == 0)
            {
                hash.CopyTo(Node(level));
                _count += size;
                return;
            }
            hash.CopyTo(Node(level - 1));
            while ((_count & (1u << level)) != 0)
            {
                // Both children share a parent with the target exactly when their
                // indices agree above this level. Save only the opposite child.
                if (_siblings is not null && (_proofIndex >> (level + 1)) == (_count >> (level + 1)))
                {
                    var sibling = (_proofIndex & (1u << level)) == 0 ? level - 1 : level;
                    _siblings.Add(new UInt256(Node(sibling)));
                }
                var pair = Node(level, 2);
                Hash256(pair, pair[..UInt256.Length]);
                level++;
            }
            Node(level - 1).CopyTo(Node(level));
            _count += size;
        }

        internal UInt256 Finish()
        {
            if (_count == 0) return new UInt256();
            while (!BitOperations.IsPow2(_count))
            {
                // Duplicate the last unpaired subtree at its own level, including
                // any earlier padding. Repeating the last leaf would differ for N=6.
                var level = BitOperations.TrailingZeroCount(_count);
                AddSubtree(Node(level), level);
            }
            return new UInt256(Node(BitOperations.Log2(_count)));
        }
    }

    /// <summary>Generate an inclusion proof for the leaf at <paramref name="leafIndex"/>.</summary>
    public MerkleProof GetProof(int leafIndex)
    {
        if ((uint)leafIndex >= (uint)LeafCount)
            throw new ArgumentOutOfRangeException(nameof(leafIndex));

        var siblings = new UInt256[Depth];
        var idx = leafIndex;
        for (var d = 0; d < Depth; d++)
        {
            var level = _levels[d];
            var sibling = idx ^ 1;
            siblings[d] = new UInt256(level[sibling < level.Length ? sibling : idx].GetSpan());
            idx >>= 1;
        }

        return new MerkleProof
        {
            Leaf = new UInt256(_levels[0][leafIndex].GetSpan()),
            LeafIndex = leafIndex,
            Siblings = siblings,
            PathBitmap = (ulong)leafIndex,
        };
    }

    /// <summary>Verify a proof against an expected root.</summary>
    public static bool Verify(MerkleProof proof, UInt256 expectedRoot)
    {
        ArgumentNullException.ThrowIfNull(proof);
        ArgumentNullException.ThrowIfNull(proof.Leaf);
        ArgumentNullException.ThrowIfNull(proof.Siblings);
        var depth = proof.Siblings.Count;
        if (depth > MerkleProofSerializer.MaxDepth)
            throw new ArgumentException("Path depth exceeds 64", nameof(proof));
        if (!MerkleProof.IsValidPath(proof.LeafIndex, proof.PathBitmap, depth)) return false;

        Span<byte> current = stackalloc byte[UInt256.Length];
        proof.Leaf.GetSpan().CopyTo(current);
        for (var d = 0; d < depth; d++)
        {
            var sibling = proof.Siblings[d] ?? throw new ArgumentException(
                $"Siblings[{d}] is null", nameof(proof));
            var siblingIsLeft = ((proof.PathBitmap >> d) & 1UL) == 1UL;
            if (siblingIsLeft) HashPair(sibling.GetSpan(), current, current);
            else HashPair(current, sibling.GetSpan(), current);
        }
        return expectedRoot is not null && current.SequenceEqual(expectedRoot.GetSpan());
    }

    private static UInt256 CombineHash(UInt256 left, UInt256 right)
    {
        Span<byte> result = stackalloc byte[UInt256.Length];
        HashPair(left.GetSpan(), right.GetSpan(), result);
        return new UInt256(result);
    }

    internal static void HashPair(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, Span<byte> destination)
    {
        Span<byte> pair = stackalloc byte[2 * UInt256.Length];
        left.CopyTo(pair);
        right.CopyTo(pair[UInt256.Length..]);
        Hash256(pair, destination);
    }

    internal static void Hash256(ReadOnlySpan<byte> data, Span<byte> destination)
    {
        Span<byte> first = stackalloc byte[UInt256.Length];
        SHA256.HashData(data, first);
        SHA256.HashData(first, destination);
    }
}

/// <summary>
/// Inclusion proof for a single leaf in a Merkle tree.
/// </summary>
/// <remarks>
/// See doc.md §7.3 and §11. <see cref="PathBitmap"/> encodes for each level whether the sibling is the left child (bit set)
/// or the right child (bit clear). Bit 0 corresponds to the leaf level.
/// </remarks>
public sealed record MerkleProof
{
    /// <summary>Leaf hash this proof is for.</summary>
    public required UInt256 Leaf { get; init; }

    /// <summary>Index of the leaf within its level (0-based).</summary>
    public required int LeafIndex { get; init; }

    /// <summary>Sibling hashes from leaf level to root level.</summary>
    public required IReadOnlyList<UInt256> Siblings { get; init; }

    /// <summary>Bit <c>i</c> set means the level-<c>i</c> sibling is the left child.</summary>
    public required ulong PathBitmap { get; init; }

    /// <summary>Check the index and direction bits fit the canonical path, including depth zero.</summary>
    public static bool IsValidPath(int leafIndex, ulong pathBitmap, int depth) =>
        depth is >= 0 and <= MerkleProofSerializer.MaxDepth &&
        leafIndex >= 0 && pathBitmap == (ulong)leafIndex &&
        32 - BitOperations.LeadingZeroCount((uint)leafIndex) <= depth;

    /// <summary>Verify this proof reconstructs to <paramref name="expectedRoot"/>. Equivalent to <c>MerkleTree.Verify(this, expectedRoot)</c>.</summary>
    public bool Verify(UInt256 expectedRoot) => MerkleTree.Verify(this, expectedRoot);

    /// <inheritdoc />
    public bool Equals(MerkleProof? other) => other is not null
        && Equals(Leaf, other.Leaf)
        && LeafIndex == other.LeafIndex
        && PathBitmap == other.PathBitmap
        && (ReferenceEquals(Siblings, other.Siblings)
            || (Siblings is not null && other.Siblings is not null && Siblings.SequenceEqual(other.Siblings)));

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Leaf);
        hash.Add(LeafIndex);
        hash.Add(PathBitmap);
        if (Siblings is not null)
            foreach (var s in Siblings) hash.Add(s);
        return hash.ToHashCode();
    }
}
