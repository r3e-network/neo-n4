using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Neo.L2.Persistence;

namespace Neo.L2.ForcedInclusion.UnitTests;

/// <summary>
/// Tests for <see cref="ForcedQueueChanges"/>, the guard that turns a selected set of
/// forced-inclusion entries into one durable queue mutation.
/// </summary>
/// <remarks>
/// Both halves are safety-critical: <c>Capture</c> detects a selection that changed under the
/// caller or contains a duplicate nonce, and <c>Apply</c> must not partially write when a
/// record moved underneath it. A silent pass here would let a censored transaction be dropped
/// or applied twice.
/// </remarks>
[TestClass]
public class UT_ForcedQueueChanges
{
    private static UInt256 Root(byte seed)
    {
        var bytes = new byte[UInt256.Length];
        for (var i = 0; i < bytes.Length; i++) bytes[i] = (byte)(seed + i);
        return new UInt256(bytes);
    }

    private static byte[] Key(string name) => System.Text.Encoding.ASCII.GetBytes(name);

    private static (ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? Value) Put(string key, byte[] value)
        => (Key(key), value);

    private static (ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? Expected) Expect(string key, byte[]? value)
        // The explicit cast matters: a null byte[] converts to default(ReadOnlyMemory<byte>),
        // which is a present empty expectation rather than "expect this key to be absent".
        => (Key(key), value is null ? (ReadOnlyMemory<byte>?)null : new ReadOnlyMemory<byte>(value));

    [TestMethod]
    public void Capture_CollectsEveryNonceAndCopiesTheHash()
    {
        var entries = new[] { (Nonce: 1UL, Hash: Root(0x10)), (Nonce: 2UL, Hash: Root(0x20)) };

        var captured = ForcedQueueChanges.Capture(entries, static e => (e.Nonce, e.Hash));

        Assert.AreEqual(2, captured.Count);
        Assert.AreEqual(Root(0x10), captured[1]);
        Assert.AreEqual(Root(0x20), captured[2]);
    }

    [TestMethod]
    public void Capture_AcceptsAnEmptySelection()
    {
        var captured = ForcedQueueChanges.Capture(
            Array.Empty<(ulong, UInt256)>(), static e => (e.Item1, e.Item2));

        Assert.AreEqual(0, captured.Count);
    }

    [TestMethod]
    public void Capture_RejectsDuplicateNonces()
    {
        var entries = new[] { (Nonce: 7UL, Hash: Root(0x10)), (Nonce: 7UL, Hash: Root(0x20)) };

        var exception = Assert.ThrowsExactly<InvalidDataException>(
            () => ForcedQueueChanges.Capture(entries, static e => (e.Nonce, e.Hash)));
        StringAssert.Contains(exception.Message, "Duplicate forced-inclusion nonce 7");
    }

    [TestMethod]
    public void Capture_RejectsANullEntry()
    {
        var entries = new string?[] { "present", null };

        Assert.ThrowsExactly<ArgumentNullException>(
            () => ForcedQueueChanges.Capture(entries, static e => (1UL, Root(0x10))));
    }

    [TestMethod]
    public void Capture_RejectsANullHash()
    {
        var entries = new[] { 1UL };

        Assert.ThrowsExactly<ArgumentNullException>(
            () => ForcedQueueChanges.Capture(entries, static _ => (1UL, (UInt256)null!)));
    }

    [TestMethod]
    public void Capture_RejectsASelectionThatYieldsMoreEntriesThanItReported()
    {
        // The count guard exists for a selection that grows while it is being read. A list that
        // reports one entry but enumerates two must be refused rather than partially captured.
        var lying = new MisreportingList<(ulong, UInt256)>([(1UL, Root(0x10)), (2UL, Root(0x20))], reportedCount: 1);

        var exception = Assert.ThrowsExactly<InvalidDataException>(
            () => ForcedQueueChanges.Capture(lying, static e => (e.Item1, e.Item2)));
        StringAssert.Contains(exception.Message, "exceeded its reported count");
    }

    [TestMethod]
    public void Apply_WithNoChangesTouchesNothing()
    {
        using var store = new NonAtomicStore();

        ForcedQueueChanges.Apply(store, []);

        Assert.AreEqual(0, store.Count);
        Assert.AreEqual(0, store.WriteCount);
    }

    [TestMethod]
    public void Apply_OnAnAtomicStoreCommitsThroughCompareExchangeBatch()
    {
        using var store = new InMemoryKeyValueStore();
        store.Put(Key("a"), [1]);

        ForcedQueueChanges.Apply(
            store,
            [Put("a", [2]), Put("b", [3])],
            [Expect("a", [1])]);

        CollectionAssert.AreEqual(new byte[] { 2 }, store.Get(Key("a")));
        CollectionAssert.AreEqual(new byte[] { 3 }, store.Get(Key("b")));
    }

    [TestMethod]
    public void Apply_OnAnAtomicStoreRejectsAConditionMismatchWithoutWriting()
    {
        using var store = new InMemoryKeyValueStore();
        store.Put(Key("a"), [1]);

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => ForcedQueueChanges.Apply(
            store,
            [Put("a", [2]), Put("b", [3])],
            [Expect("a", [9])]));
        StringAssert.Contains(exception.Message, "changed during the queue update");

        // Neither mutation may have landed.
        CollectionAssert.AreEqual(new byte[] { 1 }, store.Get(Key("a")));
        Assert.IsNull(store.Get(Key("b")));
    }

    [TestMethod]
    public void Apply_OnANonAtomicStoreChecksEveryConditionBeforeWriting()
    {
        using var store = new NonAtomicStore();
        store.Put(Key("a"), [1]);
        store.Put(Key("b"), [1]);
        var baseline = store.WriteCount;

        Assert.ThrowsExactly<InvalidOperationException>(() => ForcedQueueChanges.Apply(
            store,
            [Put("a", [2]), Put("b", [2])],
            [Expect("a", [1]), Expect("b", [9])]));

        // The first condition matched but the second did not, so no write may have happened.
        CollectionAssert.AreEqual(new byte[] { 1 }, store.Get(Key("a")));
        CollectionAssert.AreEqual(new byte[] { 1 }, store.Get(Key("b")));
        Assert.AreEqual(baseline, store.WriteCount);
    }

    [TestMethod]
    public void Apply_OnANonAtomicStoreTreatsANullExpectationAsAbsence()
    {
        using var store = new NonAtomicStore();
        store.Put(Key("a"), [1]);
        var baseline = store.WriteCount;

        // Expecting absence for a key that exists must fail closed.
        Assert.ThrowsExactly<InvalidOperationException>(() => ForcedQueueChanges.Apply(
            store,
            [Put("a", [2])],
            [Expect("a", null)]));

        // Expecting a value for an absent key must fail closed too.
        Assert.ThrowsExactly<InvalidOperationException>(() => ForcedQueueChanges.Apply(
            store,
            [Put("missing", [2])],
            [Expect("missing", [1])]));

        Assert.AreEqual(baseline, store.WriteCount);
        Assert.IsNull(store.Get(Key("missing")));
    }

    [TestMethod]
    public void Apply_OnANonAtomicStoreWritesAndDeletesWhenConditionsHold()
    {
        using var store = new NonAtomicStore();
        store.Put(Key("keep"), [1]);
        store.Put(Key("drop"), [1]);
        var baseline = store.WriteCount;

        ForcedQueueChanges.Apply(
            store,
            [Put("keep", [2]), (Key("drop"), null), Put("added", [3])],
            [Expect("keep", [1]), Expect("drop", [1]), Expect("added", null)]);

        CollectionAssert.AreEqual(new byte[] { 2 }, store.Get(Key("keep")));
        Assert.IsNull(store.Get(Key("drop")));
        CollectionAssert.AreEqual(new byte[] { 3 }, store.Get(Key("added")));
        Assert.AreEqual(baseline + 3, store.WriteCount);
    }

    [TestMethod]
    public void Apply_OnANonAtomicStoreWithoutConditionsWritesUnconditionally()
    {
        using var store = new NonAtomicStore();

        ForcedQueueChanges.Apply(store, [Put("a", [1]), (Key("b"), null)]);

        CollectionAssert.AreEqual(new byte[] { 1 }, store.Get(Key("a")));
        Assert.IsNull(store.Get(Key("b")));
    }

    /// <summary>A store without the atomic batch capability, to exercise the checked-write path.</summary>
    private sealed class NonAtomicStore : IL2KeyValueStore
    {
        private readonly SortedDictionary<byte[], byte[]> _entries = new(LexicographicByteArrayComparer.Instance);

        public int WriteCount { get; private set; }

        public long Count => _entries.Count;

        public void Put(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
        {
            WriteCount++;
            _entries[key.ToArray()] = value.ToArray();
        }

        public bool TryPut(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
        {
            var copy = key.ToArray();
            if (_entries.ContainsKey(copy)) return false;
            _entries[copy] = value.ToArray();
            WriteCount++;
            return true;
        }

        public bool CompareExchange(ReadOnlySpan<byte> key, ReadOnlySpan<byte> expectedValue, ReadOnlySpan<byte> newValue)
        {
            var copy = key.ToArray();
            if (!_entries.TryGetValue(copy, out var current) || !current.AsSpan().SequenceEqual(expectedValue))
                return false;
            _entries[copy] = newValue.ToArray();
            WriteCount++;
            return true;
        }

        public byte[]? Get(ReadOnlySpan<byte> key)
            => _entries.TryGetValue(key.ToArray(), out var value) ? (byte[])value.Clone() : null;

        public bool Delete(ReadOnlySpan<byte> key)
        {
            WriteCount++;
            return _entries.Remove(key.ToArray());
        }

        public bool Contains(ReadOnlySpan<byte> key) => _entries.ContainsKey(key.ToArray());

        public IEnumerable<(byte[] Key, byte[] Value)> EnumeratePrefix(ReadOnlySpan<byte> prefix)
            => EnumeratePrefixCore(prefix.ToArray());

        private IEnumerable<(byte[] Key, byte[] Value)> EnumeratePrefixCore(byte[] prefix)
        {
            foreach (var kv in _entries)
            {
                if (kv.Key.AsSpan().StartsWith(prefix))
                    yield return ((byte[])kv.Key.Clone(), (byte[])kv.Value.Clone());
            }
        }

        public IEnumerable<(byte[] Key, byte[] Value)> EnumerateRange(
            ReadOnlySpan<byte> startInclusive, ReadOnlySpan<byte> endExclusive)
            => EnumerateRangeCore(startInclusive.ToArray(), endExclusive.ToArray());

        private IEnumerable<(byte[] Key, byte[] Value)> EnumerateRangeCore(byte[] start, byte[] end)
        {
            foreach (var kv in _entries)
            {
                if (kv.Key.AsSpan().SequenceCompareTo(start) < 0) continue;
                if (end.Length > 0 && kv.Key.AsSpan().SequenceCompareTo(end) >= 0) continue;
                yield return ((byte[])kv.Key.Clone(), (byte[])kv.Value.Clone());
            }
        }

        public void Dispose() { }
    }

    /// <summary>Reports a smaller <see cref="Count"/> than the number of items it enumerates.</summary>
    private sealed class MisreportingList<T>(T[] items, int reportedCount) : IReadOnlyList<T>
    {
        public int Count => reportedCount;

        public T this[int index] => items[index];

        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)items).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
