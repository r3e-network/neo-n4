using Neo.L2.Executor.Effects;
using Neo.L2.Executor.State;
using Neo.L2.Persistence;

namespace Neo.L2.Executor.UnitTests;

/// <summary>Tests for the shared read-through state transaction seam.</summary>
[TestClass]
public class UT_ExecutionStateTransaction
{
    [TestMethod]
    public void Constructor_RejectsNullBackingStore()
    {
        Assert.ThrowsExactly<ArgumentNullException>(
            () => new ExecutionStateTransaction(null!));
    }

    [TestMethod]
    public void Overlay_ReadsBackingAndKeepsWritesIsolatedUntilCommit()
    {
        using var store = new InMemoryKeyValueStore();
        store.Put([0x01], [0x10]);
        using var transaction = new ExecutionStateTransaction(store);

        CollectionAssert.AreEqual(new byte[] { 0x10 }, transaction.Get([0x01]));
        transaction.Put([0x01], [0x11]);
        transaction.Put([0x02], [0x20]);

        CollectionAssert.AreEqual(new byte[] { 0x10 }, store.Get([0x01]));
        Assert.IsNull(store.Get([0x02]));
        transaction.Commit();
        CollectionAssert.AreEqual(new byte[] { 0x11 }, store.Get([0x01]));
        CollectionAssert.AreEqual(new byte[] { 0x20 }, store.Get([0x02]));
    }

    [TestMethod]
    public void Rollback_DiscardsPutAndDelete()
    {
        using var store = new InMemoryKeyValueStore();
        store.Put([0x01], [0x10]);
        using var transaction = new ExecutionStateTransaction(store);
        transaction.Delete([0x01]);
        transaction.Put([0x02], [0x20]);

        transaction.Rollback();

        CollectionAssert.AreEqual(new byte[] { 0x10 }, store.Get([0x01]));
        Assert.IsNull(store.Get([0x02]));
    }

    [TestMethod]
    public void Changes_AreSortedAndBindBeforeAndAfterImages()
    {
        using var store = new InMemoryKeyValueStore();
        store.Put([0x02], [0x20]);
        using var transaction = new ExecutionStateTransaction(store);
        transaction.Put([0x02], [0x21]);
        transaction.Put([0x01], [0x10]);

        var changes = transaction.GetChanges();

        Assert.AreEqual(2, changes.Count);
        CollectionAssert.AreEqual(new byte[] { 0x01 }, changes[0].Key.ToArray());
        Assert.IsFalse(changes[0].OldValue.HasValue);
        CollectionAssert.AreEqual(new byte[] { 0x10 }, changes[0].NewValue!.Value.ToArray());
        Assert.AreEqual(CanonicalStorageOperation.Add, changes[0].Operation);
        CollectionAssert.AreEqual(new byte[] { 0x20 }, changes[1].OldValue!.Value.ToArray());
        CollectionAssert.AreEqual(new byte[] { 0x21 }, changes[1].NewValue!.Value.ToArray());
        Assert.AreEqual(CanonicalStorageOperation.Update, changes[1].Operation);
    }

    [TestMethod]
    public void Changes_CollapseNetNoOpAndClassifyDelete()
    {
        using var store = new InMemoryKeyValueStore();
        store.Put([0x01], [0x10]);
        store.Put([0x02], [0x20]);
        using var transaction = new ExecutionStateTransaction(store);
        transaction.Put([0x01], [0x11]);
        transaction.Put([0x01], [0x10]);
        transaction.Delete([0x02]);

        var changes = transaction.GetChanges();

        Assert.AreEqual(1, changes.Count);
        CollectionAssert.AreEqual(new byte[] { 0x02 }, changes[0].Key.ToArray());
        Assert.AreEqual(CanonicalStorageOperation.Delete, changes[0].Operation);
    }

    [TestMethod]
    public void Commit_RejectsConcurrentBeforeImageChange()
    {
        using var store = new InMemoryKeyValueStore();
        store.Put([0x01], [0x10]);
        using var transaction = new ExecutionStateTransaction(store);
        transaction.Put([0x01], [0x11]);
        store.Put([0x01], [0x12]);

        Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Commit());
        CollectionAssert.AreEqual(new byte[] { 0x12 }, store.Get([0x01]));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Commit_UsesTheValueObservedByTheConditionalWrite(bool insert)
    {
        using var store = new FaultInjectingStore();
        if (!insert) store.Seed([1], [10]);
        using var transaction = new ExecutionStateTransaction(store);
        store.AfterRead = () => store.Seed([1], [99]);

        Assert.IsTrue(insert ? transaction.TryPut([1], [11]) : transaction.CompareExchange([1], [10], [11]));
        Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Commit());
        Assert.IsFalse(transaction.IsCommitted);
        CollectionAssert.AreEqual(new byte[] { 99 }, store.Get([1]));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Commit_NetNoOpPreservesTheConditionWithoutPublishingAnEffect(bool insert)
    {
        using var store = new InMemoryKeyValueStore();
        using var transaction = new ExecutionStateTransaction(store);
        if (insert)
        {
            Assert.IsTrue(transaction.TryPut([1], []));
            Assert.IsTrue(transaction.Delete([1]));
        }
        else
        {
            store.Put([1], []);
            Assert.IsTrue(transaction.CompareExchange([1], [], []));
        }

        Assert.AreEqual(0, transaction.GetChanges().Count);
        transaction.Put([2], [12]);
        store.Put([1], [99]);
        Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Commit());
        Assert.IsNull(store.Get([2]));
        CollectionAssert.AreEqual(new byte[] { 99 }, store.Get([1]));
    }

    [TestMethod]
    public void Overlay_AtomicOperationsEnumerationAndCountReflectNetState()
    {
        using var store = new InMemoryKeyValueStore();
        store.Put([0x01, 0x01], [0x10]);
        store.Put([0x02, 0x01], [0x20]);
        using var transaction = new ExecutionStateTransaction(store);

        Assert.AreEqual(2, transaction.Count);
        Assert.IsTrue(transaction.Contains([0x01, 0x01]));
        Assert.IsFalse(transaction.TryPut([0x01, 0x01], [0x11]));
        Assert.IsTrue(transaction.TryPut([0x01, 0x02], [0x12]));
        transaction.Put([0x01, 0x02], [0x13]);
        Assert.IsFalse(transaction.CompareExchange([0x01, 0x03], [], [0x14]));
        Assert.IsFalse(transaction.CompareExchange([0x01, 0x01], [0x99], [0x14]));
        Assert.IsTrue(transaction.CompareExchange([0x01, 0x01], [0x10], [0x14]));
        Assert.IsFalse(transaction.Delete([0x01, 0x03]));
        Assert.IsTrue(transaction.Delete([0x01, 0x02]));
        transaction.Put([0x02, 0x01], [0x21]);
        Assert.IsTrue(transaction.Delete([0x02, 0x01]));

        var rows = transaction.EnumeratePrefix([0x01]).ToArray();

        Assert.AreEqual(1, transaction.Count);
        Assert.AreEqual(1, rows.Length);
        CollectionAssert.AreEqual(new byte[] { 0x01, 0x01 }, rows[0].Key);
        CollectionAssert.AreEqual(new byte[] { 0x14 }, rows[0].Value);
        rows[0].Key[0] = 0xFF;
        rows[0].Value[0] = 0xFF;
        CollectionAssert.AreEqual(new byte[] { 0x14 }, transaction.Get([0x01, 0x01]));
    }

    [TestMethod]
    public void Operations_RejectEmptyKeysAndInvalidLifecycle()
    {
        using var store = new InMemoryKeyValueStore();
        using (var transaction = new ExecutionStateTransaction(store))
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => transaction.Put([], [0x01]));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => transaction.TryPut([], [0x01]));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(
                () => transaction.CompareExchange([], [], [0x01]));
            Assert.IsFalse(transaction.Delete([]));
            transaction.Put([0x01], [0x10]);
            transaction.Commit();
            Assert.IsTrue(transaction.IsCommitted);
            transaction.Rollback();
            Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Put([0x02], [0x20]));
            CollectionAssert.AreEqual(new byte[] { 0x10 }, transaction.Get([0x01]));
        }

        using var rolledBack = new ExecutionStateTransaction(store);
        rolledBack.Put([0x02], [0x20]);
        rolledBack.Rollback();
        rolledBack.Rollback();
        Assert.ThrowsExactly<InvalidOperationException>(() => rolledBack.Get([0x01]));
        Assert.ThrowsExactly<InvalidOperationException>(() => rolledBack.Contains([0x01]));
        Assert.ThrowsExactly<InvalidOperationException>(
            () => rolledBack.EnumeratePrefix([]).ToArray());
        Assert.ThrowsExactly<InvalidOperationException>(() => rolledBack.GetChanges());
    }

    [TestMethod]
    public void Commit_FailureRestoresEveryAppliedBeforeImage()
    {
        using var store = new FaultInjectingStore(3);
        store.Seed([0x02], [0x20]);
        store.Seed([0x03], [0x30]);
        using var transaction = new ExecutionStateTransaction(store);
        transaction.Put([0x01], [0x10]);
        transaction.Put([0x02], [0x21]);
        transaction.Delete([0x03]);

        Assert.ThrowsExactly<InvalidOperationException>(() => transaction.Commit());

        Assert.IsNull(store.Get([0x01]));
        CollectionAssert.AreEqual(new byte[] { 0x20 }, store.Get([0x02]));
        CollectionAssert.AreEqual(new byte[] { 0x30 }, store.Get([0x03]));
    }

    [TestMethod]
    public void Commit_AndCompensationFailurePreserveBothErrors()
    {
        using var store = new FaultInjectingStore(2, 3);
        store.Seed([0x02], [0x20]);
        using var transaction = new ExecutionStateTransaction(store);
        transaction.Put([0x01], [0x10]);
        transaction.Put([0x02], [0x21]);

        var error = Assert.ThrowsExactly<AggregateException>(() => transaction.Commit());

        Assert.AreEqual(2, error.InnerExceptions.Count);
        Assert.IsTrue(store.Contains([0x01]));
        CollectionAssert.AreEqual(new byte[] { 0x20 }, store.Get([0x02]));
    }

    [TestMethod]
    public void Commit_CompensatesRemainingKeysAfterARestoreFails()
    {
        using var store = new FaultInjectingStore(4, 5, 6);
        using var transaction = new ExecutionStateTransaction(store);
        for (byte i = 1; i <= 4; i++) transaction.Put([i], [i]);

        var error = Assert.ThrowsExactly<AggregateException>(() => transaction.Commit());
        Assert.IsFalse(store.Contains([1]));
        Assert.IsTrue(store.Contains([2]));
        Assert.IsTrue(store.Contains([3]));
        Assert.IsFalse(store.Contains([4]));
        CollectionAssert.AreEqual(new[] { "injected mutation failure 4", "injected mutation failure 5",
            "injected mutation failure 6" }, error.InnerExceptions.Select(e => e.Message).ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Overlay_ScansMatchCommittedViewAcrossKeyBoundaries(bool rocks)
    {
        var path = Directory.CreateTempSubdirectory("neo-overlay-").FullName;
        try
        {
            using IL2KeyValueStore backing = rocks ? new RocksDbKeyValueStore(path) : new InMemoryKeyValueStore();
            using var reference = new InMemoryKeyValueStore();
            using var overlay = new ExecutionStateTransaction(backing);
            byte[][] keys = [[0], [0, 0], [0, 0xff], [1], [0x7f], [0x80], [0x80, 0], [0x80, 1],
                [0xfe], [0xff], [0xff, 0xff], [0xff, 0xff, 0]];
            for (int i = 0; i < keys.Length; i += 2)
            {
                backing.Put(keys[i], keys[i]);
                reference.Put(keys[i], keys[i]);
            }
            var random = new Random(8127);
            for (int round = 0; round < 80; round++)
            {
                var key = keys[random.Next(keys.Length)];
                byte[] value = round % 5 == 0 ? [] : [(byte)round];
                switch (random.Next(4))
                {
                    case 0:
                        Assert.AreEqual(reference.Delete(key), overlay.Delete(key));
                        break;
                    case 1:
                        Assert.AreEqual(reference.TryPut(key, value), overlay.TryPut(key, value));
                        break;
                    case 2:
                        var expected = reference.Get(key) ?? [];
                        Assert.AreEqual(reference.CompareExchange(key, expected, value),
                            overlay.CompareExchange(key, expected, value));
                        break;
                    default:
                        reference.Put(key, value);
                        overlay.Put(key, value);
                        break;
                }
                Assert.AreEqual(reference.Count, overlay.Count);
                byte[] start = round % 7 == 0 ? [] : keys[random.Next(keys.Length)];
                byte[] end = round % 9 == 0 ? [] : keys[random.Next(keys.Length)];
                AssertRows(reference.EnumeratePrefix(start), overlay.EnumeratePrefix(start));
                AssertRows(reference.EnumerateRange(start, end), overlay.EnumerateRange(start, end));
                AssertRows(reference.EnumerateReverse(start), overlay.EnumerateReverse(start));
            }
            using var expectedStore = new KeyedStateStore(reference);
            using var actualStore = new KeyedStateStore(overlay);
            Assert.AreEqual(expectedStore.ComputeRoot(), actualStore.ComputeRoot());
            overlay.Commit();
            AssertRows(reference.EnumeratePrefix([]), backing.EnumeratePrefix([]));
        }
        finally { Directory.Delete(path, recursive: true); }
    }

    private static void AssertRows(IEnumerable<(byte[] Key, byte[] Value)> expected,
        IEnumerable<(byte[] Key, byte[] Value)> actual)
    {
        var rows = actual.ToArray();
        var reference = expected.ToArray();
        Assert.AreEqual(reference.Length, rows.Length);
        for (int i = 0; i < rows.Length; i++)
        {
            CollectionAssert.AreEqual(reference[i].Key, rows[i].Key);
            CollectionAssert.AreEqual(reference[i].Value, rows[i].Value);
        }
    }

    [TestMethod]
    public void Get_ProtectsBackingAndStagedValuesFromCallerMutation()
    {
        using var store = new InMemoryKeyValueStore();
        store.Put([1], [10]);
        using var transaction = new ExecutionStateTransaction(store);
        transaction.Get([1])![0] = 0;
        CollectionAssert.AreEqual(new byte[] { 10 }, store.Get([1]));

        byte[] replacement = [11];
        Assert.IsTrue(transaction.CompareExchange([1], [10], replacement));
        replacement[0] = 0;
        transaction.Get([1])![0] = 0;
        CollectionAssert.AreEqual(new byte[] { 11 }, transaction.Get([1]));

        transaction.Commit();
        CollectionAssert.AreEqual(new byte[] { 11 }, store.Get([1]));
    }

    [TestMethod]
    public void Commit_UnchangedConditionalWriteOnReadOnlySnapshotChecksWithoutWriting()
    {
        var path = Directory.CreateTempSubdirectory("neo-overlay-readonly-").FullName;
        try
        {
            using (var store = new RocksDbKeyValueStore(path))
                store.Put([1], []);
            using var snapshot = RocksDbKeyValueStore.OpenReadOnly(path);
            using var transaction = new ExecutionStateTransaction(snapshot);
            Assert.IsTrue(transaction.CompareExchange([1], [], []));
            Assert.IsTrue(transaction.TryPut([2], []));
            Assert.IsTrue(transaction.Delete([2]));
            transaction.Commit();
            Assert.IsTrue(transaction.IsCommitted);
            Assert.AreEqual(0, transaction.GetChanges().Count);
            Assert.IsTrue(snapshot.Contains([1]));
            Assert.IsFalse(snapshot.Contains([2]));
        }
        finally { Directory.Delete(path, recursive: true); }
    }

    [TestMethod]
    public void EnumeratePrefix_MergesWithoutCloningTheBackingValuesTwice()
    {
        using var store = new InMemoryKeyValueStore();
        const int rowCount = 128;
        var payload = new byte[8192];
        for (int i = 0; i < rowCount; i++)
            store.Put([(byte)i], payload);
        using var overlay = new ExecutionStateTransaction(store);
        overlay.Put([0xff], [1]);
        _ = overlay.EnumeratePrefix([]).Count();

        long before = GC.GetAllocatedBytesForCurrentThread();
        var rows = overlay.EnumeratePrefix([]);
        Assert.AreEqual(rowCount + 1, rows.Count());
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        // Allow the required caller-owned values plus ample space for keys and
        // snapshot metadata, but never a second full copy of the 1 MiB payload.
        Assert.IsTrue(allocated < rowCount * payload.Length * 3 / 2, $"Allocated {allocated} bytes");
    }

    [TestMethod]
    public void Scans_AreDefensiveSnapshotsEvenAfterRollback()
    {
        using var store = new InMemoryKeyValueStore();
        store.Put([1], [10]);
        store.Put([2], [20]);
        using var transaction = new ExecutionStateTransaction(store);
        transaction.Put([2], [21]);
        transaction.Put([3], [31]);
        var snapshot = transaction.EnumerateRange([], []);
        var reverse = transaction.EnumerateReverse([2]);
        foreach (var row in transaction.EnumeratePrefix([]))
        {
            row.Key[0] = 0xff;
            row.Value[0] = 0xff;
        }
        CollectionAssert.AreEqual(new byte[] { 10 }, store.Get([1]));
        CollectionAssert.AreEqual(new byte[] { 21 }, transaction.Get([2]));
        CollectionAssert.AreEqual(new byte[] { 31 }, transaction.Get([3]));
        transaction.Put([3], [32]);
        store.Put([1], [11]);
        transaction.Rollback();
        AssertRows([([1], [10]), ([2], [21]), ([3], [31])], snapshot);
        AssertRows([([2], [21]), ([1], [10])], reverse);
        Assert.ThrowsExactly<InvalidOperationException>(() => transaction.EnumerateReverse([]));
        Assert.ThrowsExactly<InvalidOperationException>(() => _ = transaction.Count);
    }

    private sealed class FaultInjectingStore(params int[] failingMutations) : IL2KeyValueStore
    {
        private readonly InMemoryKeyValueStore _inner = new();
        private readonly HashSet<int> _failingMutations = failingMutations.ToHashSet();
        private int _mutationCount;

        public long Count => _inner.Count;

        public void Seed(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => _inner.Put(key, value);

        public void Put(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
        {
            FailIfConfigured();
            _inner.Put(key, value);
        }

        public bool TryPut(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) =>
            _inner.TryPut(key, value);

        public bool CompareExchange(
            ReadOnlySpan<byte> key,
            ReadOnlySpan<byte> expectedValue,
            ReadOnlySpan<byte> newValue) =>
            _inner.CompareExchange(key, expectedValue, newValue);

        public Action? AfterRead { get; set; }

        public byte[]? Get(ReadOnlySpan<byte> key)
        {
            var observed = _inner.Get(key);
            var callback = AfterRead;
            AfterRead = null;
            callback?.Invoke();
            return observed;
        }

        public bool Delete(ReadOnlySpan<byte> key)
        {
            FailIfConfigured();
            return _inner.Delete(key);
        }

        public bool Contains(ReadOnlySpan<byte> key) => _inner.Contains(key);

        public IEnumerable<(byte[] Key, byte[] Value)> EnumeratePrefix(ReadOnlySpan<byte> prefix) =>
            _inner.EnumeratePrefix(prefix);

        public IEnumerable<(byte[] Key, byte[] Value)> EnumerateRange(
            ReadOnlySpan<byte> startInclusive,
            ReadOnlySpan<byte> endExclusive) =>
            _inner.EnumerateRange(startInclusive, endExclusive);

        public void Dispose() => _inner.Dispose();

        private void FailIfConfigured()
        {
            _mutationCount++;
            if (_failingMutations.Contains(_mutationCount))
                throw new InvalidOperationException($"injected mutation failure {_mutationCount}");
        }
    }
}
