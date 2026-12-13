using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Neo;
using Neo.L2.State;

namespace Neo.L2.State.UnitTests;

[TestClass]
public class UT_KeyedStateMerkleTree
{
    private static (byte[] Key, byte[] Value)[] Pairs(int count)
    {
        var p = new (byte[], byte[])[count];
        for (var i = 0; i < count; i++)
        {
            p[i] = (new byte[] { (byte)(0x10 + i) }, new byte[] { (byte)(0xA0 + i) });
        }
        return p;
    }

    [TestMethod]
    public void EmptySet_RootIsZero()
    {
        Assert.AreEqual(UInt256.Zero, KeyedStateMerkleTree.ComputeRoot(Array.Empty<(byte[], byte[])>()));
    }

    [TestMethod]
    public void SingleLeaf_RootIsLeafHash()
    {
        var pairs = Pairs(1);
        var root = KeyedStateMerkleTree.ComputeRoot(pairs);
        var leaf = KeyedStateMerkleTree.HashLeaf(pairs[0].Key, pairs[0].Value);
        Assert.AreEqual(leaf, root);
    }

    [TestMethod]
    public void Determinism_SameInputDifferentOrder_SameRoot()
    {
        // Pin: insertion order doesn't affect the root — sorted-key canonicalization.
        var pairs = Pairs(8);
        var rev = pairs.Reverse().ToArray();
        Assert.AreEqual(KeyedStateMerkleTree.ComputeRoot(pairs), KeyedStateMerkleTree.ComputeRoot(rev));
    }

    [TestMethod]
    public void DifferentValues_DifferentRoot()
    {
        var pairs1 = Pairs(4);
        var pairs2 = Pairs(4);
        // Mutate one value
        pairs2[2] = (pairs2[2].Key, new byte[] { 0xFF });
        Assert.AreNotEqual(KeyedStateMerkleTree.ComputeRoot(pairs1), KeyedStateMerkleTree.ComputeRoot(pairs2));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    [DataRow(5)]
    [DataRow(7)]
    [DataRow(8)]
    [DataRow(15)]
    [DataRow(16)]
    public void EveryLeaf_InclusionProofVerifies(int count)
    {
        var pairs = Pairs(count);
        var root = KeyedStateMerkleTree.ComputeRoot(pairs);
        var sorted = pairs.OrderBy(p => p.Key, BCmp.Instance).ToArray();
        for (var i = 0; i < count; i++)
        {
            var siblings = KeyedStateMerkleTree.Prove(pairs, i);
            Assert.IsTrue(
                KeyedStateMerkleTree.Verify(root, sorted[i].Key, sorted[i].Value, i, count, siblings),
                $"leaf {i} of {count} must verify");
        }
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(6)]
    [DataRow(11)]
    [DataRow(31)]
    [DataRow(32)]
    [DataRow(33)]
    [DataRow(65)]
    [DataRow(129)]
    public void StreamingTree_MatchesEveryFullTreeProofByte(int count)
    {
        var pairs = Pairs(count);
        var entries = pairs.Select(p => ((ReadOnlyMemory<byte>)p.Key, (ReadOnlyMemory<byte>)p.Value));
        var leaves = pairs.Select(p => Neo.L2.Executor.State.KeyedStateStore.HashEntry(p.Key, p.Value)).ToArray();
        var full = new MerkleTree(leaves);
        Assert.AreEqual(full.Root, MerkleTree.ComputeRoot(leaves));
        Assert.AreEqual(full.Root, KeyedStateMerkleTree.ComputeSortedRoot(entries));
        Assert.AreEqual(full.Root, KeyedStateMerkleTree.ComputeRoot(entries.Reverse()));
        var reversed = pairs.Reverse().ToArray();
        for (var i = 0; i < count; i++)
        {
            var expected = full.GetProof(i);
            var bytes = MerkleProofSerializer.Encode(expected);
            var byIndex = KeyedStateMerkleTree.Prove(reversed, i);
            var byKey = KeyedStateMerkleTree.ProveSortedByKey(entries, pairs[i].Key);
            Assert.IsNotNull(byKey);
            CollectionAssert.AreEqual(bytes, MerkleProofSerializer.Encode(expected with { Siblings = byIndex }));
            CollectionAssert.AreEqual(bytes, MerkleProofSerializer.Encode(expected with { Siblings = byKey }));
            Assert.IsTrue(KeyedStateMerkleTree.Verify(full.Root, pairs[i].Key, pairs[i].Value, i, count, byKey));
        }
        CollectionAssert.AreEqual(pairs.Reverse().ToArray(), reversed);
        Assert.IsNull(KeyedStateMerkleTree.ProveSortedByKey(entries, new byte[] { 0xff }));
    }

    [TestMethod]
    public void StreamingTree_ConsumesSinglePassInputWithSlicedBuffers()
    {
        var enumerations = 0;
        IEnumerable<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>)> Entries()
        {
            Assert.AreEqual(1, ++enumerations);
            yield return (new byte[] { 0, 0x7f }.AsMemory(1), ReadOnlyMemory<byte>.Empty);
            yield return (new byte[] { 0x80, 0 }.AsMemory(0, 1), new byte[609].AsMemory(9));
            yield return (new byte[] { 0x80, 0 }, new byte[] { 0, 1, 2 }.AsMemory(1, 1));
        }
        var expected = KeyedStateMerkleTree.ComputeRoot(new (byte[], byte[])[]
        {
            ([0x80, 0], [1]), ([0x7f], []), ([0x80], new byte[600]),
        });
        Assert.AreEqual(expected, KeyedStateMerkleTree.ComputeSortedRoot(Entries()));
        Assert.AreEqual(1, enumerations);
        Assert.AreEqual(UInt256.Zero, KeyedStateMerkleTree.ComputeSortedRoot([]));
        Assert.IsNull(KeyedStateMerkleTree.ProveSortedByKey([], new byte[] { 1 }));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public void StreamingTree_RejectsDuplicateOrDescendingKeyEvenAfterTarget(int last)
    {
        var entries = new (ReadOnlyMemory<byte>, ReadOnlyMemory<byte>)[]
        {
            (new byte[] { 1 }, new byte[] { 10 }),
            (new byte[] { (byte)last }, new byte[] { 20 }),
        };
        Assert.ThrowsExactly<ArgumentException>(() => KeyedStateMerkleTree.ComputeSortedRoot(entries));
        Assert.ThrowsExactly<ArgumentException>(() =>
            KeyedStateMerkleTree.ProveSortedByKey(entries, new byte[] { 1 }));
    }

    [TestMethod]
    public void ComputeRoot_RejectsSeparatedDuplicatesWithoutReorderingCallerArray()
    {
        var pairs = Pairs(3);
        pairs[2] = (pairs[0].Key.ToArray(), [0xff]);
        var original = pairs.ToArray();
        Assert.ThrowsExactly<ArgumentException>(() => KeyedStateMerkleTree.ComputeRoot(pairs));
        Assert.ThrowsExactly<ArgumentException>(() => KeyedStateMerkleTree.Prove(pairs, 0));
        CollectionAssert.AreEqual(original, pairs);
    }

    [TestMethod]
    public void StreamingTree_CancellationStopsAndDisposesEnumerator()
    {
        using var cancellation = new CancellationTokenSource();
        var disposed = false;
        IEnumerable<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>)> Entries()
        {
            try
            {
                yield return (new byte[] { 1 }, new byte[] { 1 });
                cancellation.Cancel();
                yield return (new byte[] { 2 }, new byte[] { 2 });
                Assert.Fail("Cancelled scan advanced to another entry.");
            }
            finally { disposed = true; }
        }
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            KeyedStateMerkleTree.ComputeSortedRoot(Entries(), cancellation.Token));
        Assert.IsTrue(disposed);
    }

    [TestMethod]
    public void StreamingTree_AllocationDoesNotScaleWithIntermediateNodes()
    {
        var pairs = Enumerable.Range(0, 4097)
            .Select(i => (Key: new byte[] { (byte)(i >> 8), (byte)i }, Value: new byte[] { 42 }))
            .ToArray();
        var leaves = pairs.Select(p => KeyedStateMerkleTree.HashLeaf(p.Key, p.Value)).ToArray();
        var root = new MerkleTree(leaves).Root;
        _ = MerkleTree.ComputeRoot(leaves);
        _ = KeyedStateMerkleTree.ComputeRoot(pairs);
        _ = KeyedStateMerkleTree.Prove(pairs, 0);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var byHash = MerkleTree.ComputeRoot(leaves);
        var byKey = KeyedStateMerkleTree.ComputeRoot(pairs);
        var path = KeyedStateMerkleTree.Prove(pairs, 4096);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(root, byHash);
        Assert.AreEqual(root, byKey);
        Assert.AreEqual(13, path.Count);
        // One copied reference array alone would exceed 32 KiB on a 64-bit runtime.
        Assert.IsTrue(allocated < 16 * 1024, $"Unexpected tree allocations: {allocated} bytes");
    }

    [TestMethod]
    public void Verify_RejectsAlteredValue()
    {
        var pairs = Pairs(4);
        var root = KeyedStateMerkleTree.ComputeRoot(pairs);
        var siblings = KeyedStateMerkleTree.Prove(pairs, 1);
        Assert.IsFalse(
            KeyedStateMerkleTree.Verify(root, pairs[1].Key, new byte[] { 0xFF }, 1, 4, siblings),
            "altered value must fail inclusion verification");
    }

    [TestMethod]
    [DataRow(4, 3, 2)]
    [DataRow(8, 6, 5)]
    [DataRow(16, 12, 10)]
    public void Verify_RequiresDuplicatedTrailingSubtreeForDeclaredWidth(int count, int declaredWidth, int index)
    {
        var pairs = Pairs(count);
        var root = KeyedStateMerkleTree.ComputeRoot(pairs);
        var path = KeyedStateMerkleTree.Prove(pairs, index);
        var (key, value) = pairs[index];
        Assert.IsTrue(KeyedStateMerkleTree.Verify(root, key, value, index, count, path));
        Assert.IsFalse(KeyedStateMerkleTree.Verify(root, key, value, index, declaredWidth, path));
    }

    [TestMethod]
    public void Verify_RejectsWrongIndex()
    {
        var pairs = Pairs(4);
        var root = KeyedStateMerkleTree.ComputeRoot(pairs);
        var sorted = pairs.OrderBy(p => p.Key, BCmp.Instance).ToArray();
        var siblings = KeyedStateMerkleTree.Prove(pairs, 2);
        Assert.IsTrue(KeyedStateMerkleTree.Verify(root, sorted[2].Key, sorted[2].Value, 2, 4, siblings));
        // Same leaf claimed at index 0 must fail.
        Assert.IsFalse(KeyedStateMerkleTree.Verify(root, sorted[2].Key, sorted[2].Value, 0, 4, siblings));
    }

    [TestMethod]
    public void Prove_OutOfRange_Throws()
    {
        var pairs = Pairs(4);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => KeyedStateMerkleTree.Prove(pairs, -1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => KeyedStateMerkleTree.Prove(pairs, 4));
    }

    [TestMethod]
    public void HashLeaf_Deterministic_LengthPrefixedAvoidsAmbiguity()
    {
        // Pin: HashLeaf("ab", "c") != HashLeaf("a", "bc"). Without length prefixing,
        // the two would hash the same bytes.
        var ab_c = KeyedStateMerkleTree.HashLeaf(new byte[] { 0x61, 0x62 }, new byte[] { 0x63 });
        var a_bc = KeyedStateMerkleTree.HashLeaf(new byte[] { 0x61 }, new byte[] { 0x62, 0x63 });
        Assert.AreNotEqual(ab_c, a_bc);
    }

    [TestMethod]
    public void Verify_RejectsTruncatedSiblingsAndExcessDepth()
    {
        var pairs = Pairs(4);
        var sorted = pairs.OrderBy(p => p.Key, BCmp.Instance).ToArray();
        var root = KeyedStateMerkleTree.ComputeRoot(pairs);
        var validSiblings = KeyedStateMerkleTree.Prove(pairs, 3);

        // Truncated proof leaves idx > 0 when folding stops early: must reject.
        Assert.IsFalse(KeyedStateMerkleTree.Verify(
            root, sorted[3].Key, sorted[3].Value, 3, 4, validSiblings.Take(1).ToArray()));

        // Excess depth (> 64 siblings) must fail closed without OOM/DoS.
        var padded = new UInt256[65];
        Array.Fill(padded, UInt256.Zero);
        Assert.IsFalse(KeyedStateMerkleTree.Verify(
            root, sorted[0].Key, sorted[0].Value, 0, 4, padded));
    }

    private sealed class BCmp : IComparer<byte[]>
    {
        public static readonly BCmp Instance = new();
        public int Compare(byte[]? x, byte[]? y)
        {
            if (x is null || y is null) return (x is null ? 0 : 1) - (y is null ? 0 : 1);
            var min = Math.Min(x.Length, y.Length);
            for (var i = 0; i < min; i++) { var d = x[i] - y[i]; if (d != 0) return d; }
            return x.Length - y.Length;
        }
    }
}
