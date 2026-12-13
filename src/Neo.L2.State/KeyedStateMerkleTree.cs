using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Neo.L2.State;

/// <summary>
/// Binary Merkle tree over sorted-key (key, value) pairs. The L2 state-root
/// commitment used by <see cref="L2BatchCommitment.PostStateRoot"/> when running
/// the production <c>MerkleStateBatchExecutor</c>.
/// </summary>
/// <remarks>
/// See doc.md §7.3 and §8. The canonical order is unsigned lexicographic key order.
/// <para>
/// Wire format of a leaf: <c>Hash256([4B keyLen LE][keyBytes][4B valueLen LE][valueBytes])</c>.
/// Length-prefixing prevents the (key, value) ↔ (key+suffix, value-suffix) ambiguity
/// that flat concatenation would introduce.
/// </para>
/// <para>
/// The leaf and internal-node encodings both use the existing untagged Hash256.
/// <see cref="MerkleTree"/> duplicates a trailing unpaired node at each level.
/// Paths list sibling hashes from the leaf to the root. Any format change requires
/// coordination with the matching contracts and proof runtimes.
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
        var sorted = SortIfNeeded(pairs, static (a, b) => a.Key.AsSpan().SequenceCompareTo(b.Key));
        return Reduce(sorted);
    }

    /// <summary>Compute the root without copying key/value buffers. Empty input yields the zero root.</summary>
    public static UInt256 ComputeRoot(IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> pairs)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        var sorted = SortIfNeeded(pairs, static (a, b) => a.Key.Span.SequenceCompareTo(b.Key.Span));
        return ComputeSortedRoot(sorted);
    }

    /// <summary>
    /// Consume a strictly key-ordered snapshot once, retaining only the previous key and one hash per level.
    /// </summary>
    /// <remarks>See doc.md §7.3 and §8. The source must keep the previous key stable between iterations.</remarks>
    public static UInt256 ComputeSortedRoot(
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> pairs,
        CancellationToken cancellationToken = default)
        => ReduceSorted(pairs, null, out _, cancellationToken, enforceWitnessLimits: true);

    // General-purpose storage predates witness size limits. Keep its compatibility
    // path separate from every public proof, root and verification entry point.
    internal static UInt256 ComputeSortedStoreRoot(
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> pairs,
        CancellationToken cancellationToken)
        => ReduceSorted(pairs, null, out _, cancellationToken, enforceWitnessLimits: false);

    /// <summary>Collect the path to a key during one ordered scan, or return null if the key is absent.</summary>
    /// <remarks>See doc.md §7.3. The ordering requirements match <see cref="ComputeSortedRoot"/>.</remarks>
    public static IReadOnlyList<UInt256>? ProveSortedByKey(
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> pairs,
        ReadOnlyMemory<byte> key, CancellationToken cancellationToken = default)
    {
        ReduceSorted(pairs, key, out var path, cancellationToken, enforceWitnessLimits: true);
        return path;
    }

    private static UInt256 ReduceSorted(
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> pairs,
        ReadOnlyMemory<byte>? target, out List<UInt256>? path, CancellationToken cancellationToken,
        bool enforceWitnessLimits)
    {
        path = null;
        ArgumentNullException.ThrowIfNull(pairs);
        cancellationToken.ThrowIfCancellationRequested();
        var tree = new MerkleTree.Accumulator(stackalloc byte[MerkleTree.Accumulator.WorkspaceSize]);
        Span<byte> hash = stackalloc byte[UInt256.Length];
        ReadOnlyMemory<byte>? previous = null;
        foreach (var (key, value) in pairs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (previous is { } prior && prior.Span.SequenceCompareTo(key.Span) >= 0)
                throw new ArgumentException("State keys must be in strictly increasing byte order.", nameof(pairs));
            if (target.HasValue && path is null && key.Span.SequenceEqual(target.Value.Span))
            {
                path = [];
                tree.TrackNextLeaf(path);
            }
            if (enforceWitnessLimits) HashLeaf(key.Span, value.Span, hash);
            else HashStoreEntry(key.Span, value.Span, hash);
            tree.Append(hash);
            previous = key;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return tree.Finish();
    }

    /// <summary>
    /// Compute the canonical sibling-list inclusion proof for the leaf at
    /// <paramref name="leafIndex"/> in a tree built from <paramref name="pairs"/>
    /// (sorted lexicographically by key).
    /// </summary>
    /// <returns>Sibling hashes in leaf-to-root order — i.e. element 0 pairs with
    /// the leaf at level 0, element 1 pairs with the result at level 1, etc.
    /// This is the same order as <see cref="MerkleTree.GetProof"/>.</returns>
    public static IReadOnlyList<UInt256> Prove(IEnumerable<(byte[] Key, byte[] Value)> pairs, int leafIndex)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        var sorted = SortIfNeeded(pairs, static (a, b) => a.Key.AsSpan().SequenceCompareTo(b.Key));
        if ((uint)leafIndex >= (uint)sorted.Length)
            throw new ArgumentOutOfRangeException(nameof(leafIndex), $"leafIndex {leafIndex} out of [0, {sorted.Length})");
        var path = new List<UInt256>(Depth(sorted.Length));
        Reduce(sorted, leafIndex, path);
        return path;
    }

    private static int Depth(int count) => 32 - BitOperations.LeadingZeroCount((uint)(count - 1));

    private static UInt256 Reduce((byte[] Key, byte[] Value)[] sorted, int index = -1, List<UInt256>? path = null)
    {
        var tree = new MerkleTree.Accumulator(stackalloc byte[MerkleTree.Accumulator.WorkspaceSize]);
        Span<byte> hash = stackalloc byte[UInt256.Length];
        for (var i = 0; i < sorted.Length; i++)
        {
            if (i == index && path is not null) tree.TrackNextLeaf(path);
            HashLeaf(sorted[i].Key, sorted[i].Value, hash);
            tree.Append(hash);
        }
        return tree.Finish();
    }

    /// <summary>
    /// Verify a leaf inclusion proof. <see langword="true"/> iff hashing the
    /// leaf up through <paramref name="siblings"/> in leaf-to-root order, using
    /// the leaf-index bits to decide left/right pairing at each level, reproduces
    /// <paramref name="root"/>. Check the declared width wherever the path encounters
    /// an unpaired node. A single path cannot establish the size of unrelated subtrees.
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
        var expectedDepth = Depth(totalLeaves);
        if (siblings.Count != expectedDepth) return false;

        // Neo classic walk: leaf-to-root, every level has a sibling, idx bit
        // decides left/right. Same loop the on-chain verifier runs.
        Span<byte> current = stackalloc byte[UInt256.Length];
        HashLeaf(key, value, current);
        var idx = leafIndex;
        var width = totalLeaves;
        for (var i = 0; i < siblings.Count; i++)
        {
            var sib = siblings[i];
            if (sib is null) return false;
            if ((idx ^ 1) >= width && !current.SequenceEqual(sib.GetSpan())) return false;
            if ((idx & 1) == 0) MerkleTree.HashPair(current, sib.GetSpan(), current);
            else MerkleTree.HashPair(sib.GetSpan(), current, current);
            idx >>= 1;
            width = width / 2 + width % 2;
        }
        return current.SequenceEqual(root.GetSpan());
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
        Span<byte> hash = stackalloc byte[UInt256.Length];
        HashLeaf(key, value, hash);
        return new UInt256(hash);
    }

    private static void HashLeaf(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value, Span<byte> hash)
    {
        if (key.Length > MaxKeySize)
            throw new ArgumentException($"Key exceeds max size {MaxKeySize} (got {key.Length})", nameof(key));
        if (value.Length > MaxValueSize)
            throw new ArgumentException($"Value exceeds max size {MaxValueSize} (got {value.Length})", nameof(value));
        HashStoreEntry(key, value, hash);
    }

    internal static UInt256 HashStoreEntry(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
    {
        Span<byte> hash = stackalloc byte[UInt256.Length];
        HashStoreEntry(key, value, hash);
        return new UInt256(hash);
    }

    private static void HashStoreEntry(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value, Span<byte> hash)
    {
        var size = checked(4 + key.Length + 4 + value.Length);
        byte[]? rented = size > 512 ? System.Buffers.ArrayPool<byte>.Shared.Rent(size) : null;
        try
        {
            Span<byte> buf = rented is null ? stackalloc byte[size] : rented.AsSpan(0, size);
            BinaryPrimitives.WriteInt32LittleEndian(buf.Slice(0, 4), key.Length);
            key.CopyTo(buf.Slice(4));
            BinaryPrimitives.WriteInt32LittleEndian(buf.Slice(4 + key.Length, 4), value.Length);
            value.CopyTo(buf.Slice(8 + key.Length));
            MerkleTree.Hash256(buf, hash);
        }
        finally
        {
            if (rented is not null)
                System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static T[] SortIfNeeded<T>(IEnumerable<T> pairs, Comparison<T> compare)
    {
        // Already ordered arrays are borrowed read-only. Materialize a one-shot
        // source once and sort that private copy only if we encounter an inversion.
        var borrowed = pairs as T[];
        var sorted = borrowed ?? pairs.ToArray();
        for (var i = 1; i < sorted.Length; i++)
        {
            var order = compare(sorted[i - 1], sorted[i]);
            if (order == 0)
                throw new ArgumentException("Duplicate key in state Merkle tree input.", nameof(pairs));
            if (order < 0) continue;

            if (borrowed is not null) sorted = (T[])borrowed.Clone();
            Array.Sort(sorted, compare);
            for (var j = 1; j < sorted.Length; j++)
                if (compare(sorted[j - 1], sorted[j]) == 0)
                    throw new ArgumentException("Duplicate key in state Merkle tree input.", nameof(pairs));
            break;
        }
        return sorted;
    }
}
