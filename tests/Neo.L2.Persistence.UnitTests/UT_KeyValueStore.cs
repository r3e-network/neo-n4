namespace Neo.L2.Persistence.UnitTests;

/// <summary>
/// Shared contract tests for <see cref="IL2KeyValueStore"/>. Run against both
/// <see cref="InMemoryKeyValueStore"/> and <see cref="RocksDbKeyValueStore"/> so any
/// future backend (e.g., LevelDB, SQLite) just needs to add a TestClass that inherits
/// from <see cref="KeyValueStoreContractTests{T}"/> and provides a Create() factory.
/// </summary>
[TestClass]
public class UT_InMemoryKeyValueStore : KeyValueStoreContractTests
{
    protected override IL2KeyValueStore Create() => new InMemoryKeyValueStore();

    [TestMethod]
    public void Fork_DetachesExistingBuffersAndRetainedStagingStoreAfterCommit()
    {
        using var store = new InMemoryKeyValueStore();
        store.Put([0x01], [0xaa]);
        store.Put([0x02], []);
        var (staged, commit) = store.Fork();
        var row = staged.EnumeratePrefix([]).First();
        row.Key[0] = 0xff;
        row.Value[0] = 0xff;
        CollectionAssert.AreEqual(new byte[] { 0xaa }, staged.Get([0x01]));
        Assert.IsTrue(staged.CompareExchange([0x01], [0xaa], [0xbb]));
        Assert.IsTrue(staged.Delete([0x02]));
        Assert.IsTrue(staged.TryPut([0x03], []));
        CollectionAssert.AreEqual(new byte[] { 0xaa }, store.Get([0x01]));
        Assert.IsTrue(store.Contains([0x02]));
        Assert.IsFalse(store.Contains([0x03]));

        Assert.IsTrue(commit());
        staged.Put([0x01], [0xff]);
        staged.Delete([0x03]);
        CollectionAssert.AreEqual(new byte[] { 0xbb }, store.Get([0x01]));
        Assert.IsFalse(store.Contains([0x02]));
        Assert.IsNotNull(store.Get([0x03]));
        Assert.IsFalse(commit());
    }

    [TestMethod]
    public void Freeze_RejectsAllMutationPathsIncludingOutstandingForks()
    {
        using var store = new InMemoryKeyValueStore();
        store.Put([0x01], [0x02]);
        var (pending, commit) = store.Fork();
        pending.Delete([0x01]);
        store.Freeze();
        Assert.ThrowsExactly<InvalidOperationException>(() => store.Put([0x01], []));
        Assert.ThrowsExactly<InvalidOperationException>(() => store.TryPut([0x02], []));
        Assert.ThrowsExactly<InvalidOperationException>(() => store.CompareExchange([0x01], [0x02], []));
        Assert.ThrowsExactly<InvalidOperationException>(() => store.Delete([0x01]));
        Assert.ThrowsExactly<InvalidOperationException>(() => store.CompareExchangeBatch(
            [], [(new byte[] { 0x01 }, null)]));
        Assert.ThrowsExactly<InvalidOperationException>(() => store.ReplaceAll([]));
        Assert.ThrowsExactly<InvalidOperationException>(() => store.CompareExchangeAll(
            [(new byte[] { 0x01 }, new byte[] { 0x02 })], []));
        Assert.ThrowsExactly<InvalidOperationException>(() => commit());
        Assert.AreEqual(1L, store.Count);
        CollectionAssert.AreEqual(new byte[] { 0x02 }, store.Get([0x01]));
    }

    [TestMethod]
    public void Fork_OnlyOneCompetingSnapshotCanPublishAndLoserKeepsItsView()
    {
        using var store = new InMemoryKeyValueStore();
        store.Put([0x01], []);
        var (first, publishFirst) = store.Fork();
        var (second, publishSecond) = store.Fork();
        first.Put([0x02], [0x21]);
        second.Put([0x03], [0x31]);
        Assert.IsTrue(publishSecond());
        Assert.IsFalse(first.Contains([0x03]));
        Assert.IsFalse(publishFirst());
        Assert.IsFalse(store.Contains([0x02]));
        CollectionAssert.AreEqual(new byte[] { 0x31 }, store.Get([0x03]));
    }

}

[TestClass]
public class UT_RocksDbKeyValueStore : KeyValueStoreContractTests
{
    private string? _tempDir;

    protected override IL2KeyValueStore Create()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "neo-l2-rocks-" + Guid.NewGuid().ToString("N"));
        return new RocksDbKeyValueStore(_tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (_tempDir is not null && Directory.Exists(_tempDir))
        {
            // RocksDB drops some files even after Dispose; best-effort cleanup so the
            // temp dir doesn't accumulate across test runs.
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void ForkFrom_MixedPrefixChangesSurviveReopenAndReadOnlyNoOp()
    {
        using (var live = (RocksDbKeyValueStore)Create())
        {
            live.Put([0x00, 0x00], [0xaa]);
            live.Put([0x80], []);
            live.Put([0xff], [0xbb]);
            var (staged, commit) = InMemoryKeyValueStore.ForkFrom(live, CancellationToken.None);
            var first = staged.EnumeratePrefix([]).First();
            first.Key[0] = 0xff;
            first.Value[0] = 0xff;
            staged.Put([0x00], []);
            staged.Delete([0x80]);
            staged.Put([0x80, 0x00], [0x01]);
            staged.Put([0xff], []);
            staged.Put([0xff, 0xff], [0x02]);
            Assert.AreEqual(3L, live.Count);
            Assert.IsTrue(commit());
            Assert.ThrowsExactly<InvalidOperationException>(() => staged.Delete([0x00]));
            Assert.IsFalse(commit());
        }

        using var reopened = RocksDbKeyValueStore.OpenReadOnly(_tempDir!);
        Assert.AreEqual(5L, reopened.Count);
        CollectionAssert.AreEqual(Array.Empty<byte>(), reopened.Get([0x00]));
        CollectionAssert.AreEqual(new byte[] { 0xaa }, reopened.Get([0x00, 0x00]));
        Assert.IsNull(reopened.Get([0x80]));
        CollectionAssert.AreEqual(new byte[] { 0x01 }, reopened.Get([0x80, 0x00]));
        CollectionAssert.AreEqual(Array.Empty<byte>(), reopened.Get([0xff]));
        CollectionAssert.AreEqual(new byte[] { 0x02 }, reopened.Get([0xff, 0xff]));
        var (_, noOp) = InMemoryKeyValueStore.ForkFrom(reopened, CancellationToken.None);
        Assert.IsTrue(noOp());
    }

    [TestMethod]
    public void ForkFrom_UnrelatedSuffixInvalidatesWritesAndNoOp()
    {
        using var live = (RocksDbKeyValueStore)Create();
        live.Put([0x01], [0x10]);
        var (staged, commit) = InMemoryKeyValueStore.ForkFrom(live, CancellationToken.None);
        var (_, noOp) = InMemoryKeyValueStore.ForkFrom(live, CancellationToken.None);
        staged.Delete([0x01]);
        staged.Put([0x02], [0x20]);
        live.Put([0xff], []);

        Assert.IsFalse(noOp());
        Assert.IsFalse(commit());
        CollectionAssert.AreEqual(new byte[] { 0x10 }, live.Get([0x01]));
        Assert.IsNull(live.Get([0x02]));
        Assert.IsTrue(live.Contains([0xff]));
    }

    [TestMethod]
    public void ForkFrom_CancellationPreservesOriginalAndAllowsRetry()
    {
        using var live = (RocksDbKeyValueStore)Create();
        using var cancellation = new CancellationTokenSource();
        var (staged, commit) = InMemoryKeyValueStore.ForkFrom(live, cancellation.Token);
        staged.Put([0x01], []);
        cancellation.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => commit());
        Assert.ThrowsExactly<OperationCanceledException>(
            () => InMemoryKeyValueStore.ForkFrom(live, cancellation.Token));
        Assert.AreEqual(0L, live.Count);
        var (retry, publish) = InMemoryKeyValueStore.ForkFrom(live, CancellationToken.None);
        retry.Put([0x01], []);
        Assert.IsTrue(publish());
        Assert.IsTrue(live.Contains([0x01]));
    }

    [TestMethod]
    public async Task ForkFrom_ConcurrentDisjointWritersCannotPublishTheSamePreStateTwice()
    {
        using var live = (RocksDbKeyValueStore)Create();
        live.Put([0x10], [0xaa]);
        var (first, commitFirst) = InMemoryKeyValueStore.ForkFrom(live, CancellationToken.None);
        var (second, commitSecond) = InMemoryKeyValueStore.ForkFrom(live, CancellationToken.None);
        first.Put([0x11], []);
        second.Put([0x12], []);
        var winners = await Task.WhenAll(Task.Run(commitFirst), Task.Run(commitSecond));
        Assert.AreNotEqual(winners[0], winners[1]);
        Assert.AreEqual(winners[0], live.Contains([0x11]));
        Assert.AreEqual(winners[1], live.Contains([0x12]));
        Assert.AreEqual(2L, live.Count);
    }

    [TestMethod]
    public void Persistence_DataSurvivesReopen()
    {
        // The whole point of using RocksDB instead of in-memory: data survives the
        // process. Pin it. (Run only against the RocksDB backend; in-memory has no
        // disk so this test wouldn't apply.)
        var dir = Path.Combine(Path.GetTempPath(), "neo-l2-rocks-persist-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var s1 = new RocksDbKeyValueStore(dir))
            {
                s1.Put(new byte[] { 0x01 }, new byte[] { 0xAA, 0xBB });
            }
            // Reopen — same path, fresh handle.
            using (var s2 = new RocksDbKeyValueStore(dir))
            {
                var bytes = s2.Get(new byte[] { 0x01 });
                Assert.IsNotNull(bytes);
                CollectionAssert.AreEqual(new byte[] { 0xAA, 0xBB }, bytes);
            }
        }
        finally
        {
            if (Directory.Exists(dir)) try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    [DataRow("prefix")]
    [DataRow("range")]
    [DataRow("reverse")]
    public async Task Dispose_ActiveScanKeepsItsEntireSnapshot(string mode)
    {
        using var store = Create();
        for (byte i = 1; i <= 4; i++) store.Put([0x80, i], [i]);
        var scan = mode switch
        {
            "prefix" => store.EnumeratePrefix([0x80]),
            "range" => store.EnumerateRange([0x80, 1], [0x80, 5]),
            _ => store.EnumerateReverse([0x80, 4]),
        };
        using var iterator = scan.GetEnumerator();
        Assert.IsTrue(iterator.MoveNext());
        var seen = new List<byte> { iterator.Current.Value[0] };
        store.Put([0x80, 2], [0xff]);
        await Task.Run(store.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.ThrowsExactly<ObjectDisposedException>(() => store.EnumeratePrefix([]));
        while (iterator.MoveNext()) seen.Add(iterator.Current.Value[0]);
        CollectionAssert.AreEqual(mode == "reverse" ? new byte[] { 4, 3, 2, 1 } : new byte[] { 1, 2, 3, 4 },
            seen.ToArray());
        using var reopened = new RocksDbKeyValueStore(_tempDir!);
        CollectionAssert.AreEqual(new byte[] { 0xff }, reopened.Get([0x80, 2]));
    }

    [TestMethod]
    public async Task Dispose_DoesNotWaitForCallerOwnedIterators()
    {
        using var store = Create();
        store.Put([1], [1]);
        store.Put([2], [2]);
        using var first = store.EnumeratePrefix([]).GetEnumerator();
        using var last = store.EnumerateReverse([]).GetEnumerator();
        var delayed = store.EnumeratePrefix([]);
        Assert.IsTrue(first.MoveNext());
        Assert.IsTrue(last.MoveNext());
        await Task.Run(store.Dispose).WaitAsync(TimeSpan.FromSeconds(5));
        store.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => delayed.ToArray());
        Assert.ThrowsExactly<ObjectDisposedException>(() => store.Put([3], [3]));
        first.Dispose();
        Assert.IsTrue(last.MoveNext());
        Assert.AreEqual((byte)1, last.Current.Key[0]);
        last.Dispose();
        using var reopened = new RocksDbKeyValueStore(_tempDir!);
        Assert.AreEqual(2L, reopened.Count);
    }

    [TestMethod]
    public void Constructor_RejectsEmptyDataDirectory()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new RocksDbKeyValueStore(""));
    }

    [TestMethod]
    public void Constructor_ReportsFriendlyMessageWhenAnotherProcessHoldsTheLock()
    {
        // RocksDB enforces a single-writer LOCK on dataDirectory. The wrapper translates
        // RocksDb's opaque "IO error: While lock file ..." into an actionable
        // InvalidOperationException so misconfigured operators (two daemons sharing one
        // --data-dir) can find the cause in a log line.
        var dir = Path.Combine(Path.GetTempPath(), "neo-l2-rocks-lock-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var first = new RocksDbKeyValueStore(dir);
            var ex = Assert.ThrowsExactly<InvalidOperationException>(() => new RocksDbKeyValueStore(dir));
            StringAssert.Contains(ex.Message, "already in use",
                "wrapper must call out the dual-instance scenario in the message");
            StringAssert.Contains(ex.Message, dir,
                "wrapper must include the offending data directory");
            Assert.IsNotNull(ex.InnerException, "underlying RocksDB exception must be preserved as InnerException");
        }
        finally
        {
            if (Directory.Exists(dir)) try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void DataDirectory_ExposesConfiguredPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "neo-l2-rocks-path-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var store = new RocksDbKeyValueStore(dir);
            Assert.AreEqual(dir, store.DataDirectory);
        }
        finally
        {
            if (Directory.Exists(dir)) try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}

/// <summary>Backend-independent contract tests, instantiated by per-backend TestClass.</summary>
public abstract class KeyValueStoreContractTests
{
    protected abstract IL2KeyValueStore Create();

    [TestMethod]
    public void InboxAdmission_StaleRevisionRefusesEntireBatchAndIgnoresUnrelatedPrefixes()
    {
        using var store = Create();
        var guarded = (IRevisionCheckedStore)store;
        var revision = guarded.GetPrefixRevision("PWI"u8);
        store.Put("PWRF"u8, [1]);
        var first = "PWIT"u8.ToArray();
        var second = "PWI2"u8.ToArray();
        Assert.IsTrue(guarded.CompareExchangeAtRevision("PWI"u8, revision,
            [(first, null), (second, null)], [(first, new byte[] { 2 }), (second, Array.Empty<byte>())]));
        Assert.ThrowsExactly<InvalidOperationException>(() => guarded.CompareExchangeAtRevision(
            "PWI"u8, revision, [], [(first, null), (second, null)]));
        CollectionAssert.AreEqual(new byte[] { 2 }, store.Get(first));
        Assert.IsTrue(store.Contains(second));
        Assert.AreEqual(revision + 2, guarded.GetPrefixRevision("PWI"u8));
    }

    [TestMethod]
    public void RecoveryIndex_DeletingAnAbsentMarkerDoesNotChangePrefixRevision()
    {
        using var store = Create();
        var revisions = (IKeyPrefixRevisionSource)store;
        long Revision() => revisions.GetPrefixRevision("L1"u8);
        Assert.AreEqual(0L, Revision());
        Assert.IsFalse(store.Delete("L1:missing"u8));
        Assert.AreEqual(0L, Revision());
        store.Put("L1:present"u8, []);
        Assert.IsTrue(store.Delete("L1:present"u8));
        Assert.IsFalse(store.Delete("L1:present"u8));
        Assert.AreEqual(2L, Revision());
    }

    [TestMethod]
    public void PrefixRevisions_TrackMatchingMutationsUnderTheStoreLock()
    {
        using var store = Create();
        var atomic = (IAtomicL2KeyValueStore)store;
        var revisions = (IKeyPrefixRevisionSource)store;
        long WitnessRevision() => revisions.GetPrefixRevision("PWI"u8);
        var prefix = "PWI"u8.ToArray();
        Assert.AreEqual(0L, revisions.GetPrefixRevision(prefix));
        prefix[0] = 0;
        Assert.AreEqual(0L, revisions.GetPrefixRevision("PW"u8));
        store.Put("PWRF"u8, [1]);
        Assert.AreEqual(0L, WitnessRevision());
        Assert.IsTrue(store.TryPut("PWIT"u8, [1]));
        Assert.IsFalse(store.TryPut("PWIT"u8, [2]));
        Assert.IsFalse(store.CompareExchange("PWIT"u8, [2], [3]));
        Assert.AreEqual(1L, WitnessRevision());
        Assert.IsTrue(store.CompareExchange("PWIT"u8, [1], [2]));
        store.Put("PWI2"u8, []);
        Assert.AreEqual(3L, WitnessRevision());
        var key = "PWIT"u8.ToArray();
        var index = "PWI2"u8.ToArray();
        Assert.IsFalse(atomic.CompareExchangeBatch([(key, null)], [(key, null)]));
        Assert.AreEqual(3L, WitnessRevision());
        Assert.IsTrue(atomic.CompareExchangeBatch([], [(key, null), (index, new byte[] { 3 })]));
        Assert.AreEqual(5L, WitnessRevision());
        Assert.IsTrue(store.Delete(index));
        Assert.AreEqual(6L, WitnessRevision());
        Assert.AreEqual(7L, revisions.GetPrefixRevision("PW"u8));
        atomic.ReplaceAll([(key, new byte[] { 4 })]);
        Assert.AreEqual(7L, WitnessRevision());
        Assert.IsTrue(atomic.CompareExchangeAll([(key, new byte[] { 4 })], []));
        Assert.AreEqual(8L, WitnessRevision());
    }

    [TestMethod]
    public void Empty_CountIsZero()
    {
        using var s = Create();
        Assert.AreEqual(0L, s.Count);
    }

    [TestMethod]
    public void PutGet_RoundTrips()
    {
        using var s = Create();
        s.Put(new byte[] { 0x01 }, new byte[] { 0xAA, 0xBB });
        var got = s.Get(new byte[] { 0x01 });
        Assert.IsNotNull(got);
        CollectionAssert.AreEqual(new byte[] { 0xAA, 0xBB }, got);
    }

    [TestMethod]
    public void Get_AbsentReturnsNull()
    {
        using var s = Create();
        Assert.IsNull(s.Get(new byte[] { 0xFF }));
    }

    [TestMethod]
    public void Put_OverwritesExisting()
    {
        using var s = Create();
        s.Put(new byte[] { 0x01 }, new byte[] { 0xAA });
        s.Put(new byte[] { 0x01 }, new byte[] { 0xBB });
        CollectionAssert.AreEqual(new byte[] { 0xBB }, s.Get(new byte[] { 0x01 }));
        Assert.AreEqual(1L, s.Count);
    }

    [TestMethod]
    public void TryPut_InsertsOnlyWhenAbsent()
    {
        using var s = Create();
        Assert.IsTrue(s.TryPut(new byte[] { 0x01 }, new byte[] { 0xAA }));
        Assert.IsFalse(s.TryPut(new byte[] { 0x01 }, new byte[] { 0xBB }));
        CollectionAssert.AreEqual(new byte[] { 0xAA }, s.Get(new byte[] { 0x01 }));
    }

    [TestMethod]
    public void TryPut_IsAtomicUnderConcurrency()
    {
        using var s = Create();
        var successes = 0;
        Parallel.For(0, 64, index =>
        {
            if (s.TryPut(new byte[] { 0x01 }, BitConverter.GetBytes(index)))
                Interlocked.Increment(ref successes);
        });
        Assert.AreEqual(1, successes);
        Assert.AreEqual(1L, s.Count);
    }

    [TestMethod]
    public void CompareExchange_ReplacesOnlyExpectedBytes()
    {
        using var s = Create();
        s.Put(new byte[] { 0x01 }, new byte[] { 0xAA });
        Assert.IsFalse(s.CompareExchange(
            new byte[] { 0x01 },
            new byte[] { 0xBB },
            new byte[] { 0xCC }));
        CollectionAssert.AreEqual(new byte[] { 0xAA }, s.Get(new byte[] { 0x01 }));
        Assert.IsTrue(s.CompareExchange(
            new byte[] { 0x01 },
            new byte[] { 0xAA },
            new byte[] { 0xCC }));
        CollectionAssert.AreEqual(new byte[] { 0xCC }, s.Get(new byte[] { 0x01 }));
    }

    [TestMethod]
    public void ConditionalWrites_RejectEmptyKey()
    {
        using var s = Create();
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => s.TryPut(ReadOnlySpan<byte>.Empty, new byte[] { 0x01 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => s.CompareExchange(
                ReadOnlySpan<byte>.Empty,
                new byte[] { 0x01 },
                new byte[] { 0x02 }));
    }

    [TestMethod]
    public void Delete_RemovesEntry()
    {
        using var s = Create();
        s.Put(new byte[] { 0x01 }, new byte[] { 0xAA });
        Assert.IsTrue(s.Delete(new byte[] { 0x01 }));
        Assert.IsFalse(s.Delete(new byte[] { 0x01 }), "second delete returns false (already gone)");
        Assert.IsNull(s.Get(new byte[] { 0x01 }));
        Assert.AreEqual(0L, s.Count);
    }

    [TestMethod]
    public void Contains_TracksPresence()
    {
        using var s = Create();
        Assert.IsFalse(s.Contains(new byte[] { 0x01 }));
        s.Put(new byte[] { 0x01 }, new byte[] { 0xAA });
        Assert.IsTrue(s.Contains(new byte[] { 0x01 }));
    }

    [TestMethod]
    public void Put_RejectsEmptyKey()
    {
        using var s = Create();
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => s.Put(ReadOnlySpan<byte>.Empty, new byte[] { 0xAA }));
    }

    [TestMethod]
    public void EnumeratePrefixKeys_StableOrderedSnapshotWithDefensiveCopies()
    {
        using var store = Create();
        store.Put([0xa0, 0xff], [1]);
        store.Put([0xa0, 0], [2]);
        store.Put([0xa1], [3]);
        byte[] prefix = [0xa0];
        var keys = store.EnumeratePrefixKeys(prefix);
        prefix[0] = 0xff;
        using var iterator = keys.GetEnumerator();
        Assert.IsTrue(iterator.MoveNext());
        CollectionAssert.AreEqual(new byte[] { 0xa0, 0 }, iterator.Current);
        iterator.Current[0] = 1;
        Assert.IsTrue(store.Contains([0xa0, 0]));
        store.Put([0xa0, 1], [4]);
        Assert.IsTrue(iterator.MoveNext());
        CollectionAssert.AreEqual(new byte[] { 0xa0, 0xff }, iterator.Current);
        Assert.IsFalse(iterator.MoveNext());
        Assert.AreEqual(4, store.EnumeratePrefixKeys([]).Count());
    }

    [TestMethod]
    public void EnumeratePrefix_FiltersByPrefix()
    {
        using var s = Create();
        s.Put(new byte[] { 0x10, 0x01 }, new byte[] { 0xA1 });
        s.Put(new byte[] { 0x10, 0x02 }, new byte[] { 0xA2 });
        s.Put(new byte[] { 0x20, 0x01 }, new byte[] { 0xB1 });

        var prefix10 = s.EnumeratePrefix(new byte[] { 0x10 }).Select(kv => kv.Value[0]).ToArray();
        Assert.AreEqual(2, prefix10.Length);
        CollectionAssert.AreEquivalent(new[] { (byte)0xA1, (byte)0xA2 }, prefix10);

        var prefix20 = s.EnumeratePrefix(new byte[] { 0x20 }).Select(kv => kv.Value[0]).ToArray();
        Assert.AreEqual(1, prefix20.Length);
        Assert.AreEqual((byte)0xB1, prefix20[0]);
    }

    [TestMethod]
    public void EnumeratePrefix_EmptyPrefixReturnsAll()
    {
        using var s = Create();
        s.Put(new byte[] { 0x01 }, new byte[] { 0xAA });
        s.Put(new byte[] { 0x02 }, new byte[] { 0xBB });
        var all = s.EnumeratePrefix(ReadOnlySpan<byte>.Empty).ToList();
        Assert.AreEqual(2, all.Count);
    }

    [TestMethod]
    public void EnumeratePrefix_DefensiveCopy_MutationDoesNotCorruptStore()
    {
        using var s = Create();
        s.Put(new byte[] { 0x05 }, new byte[] { 0x42 });
        foreach (var (key, value) in s.EnumeratePrefix(ReadOnlySpan<byte>.Empty))
        {
            key[0] = 0xFF;
            value[0] = 0xFF;
        }
        var roundtrip = s.Get(new byte[] { 0x05 });
        Assert.IsNotNull(roundtrip);
        Assert.AreEqual((byte)0x42, roundtrip[0], "stored bytes survive caller mutations");
    }

    [TestMethod]
    public void Get_DefensiveCopy_MutationDoesNotCorruptStore()
    {
        using var s = Create();
        s.Put(new byte[] { 0x05 }, new byte[] { 0x42 });
        var first = s.Get(new byte[] { 0x05 })!;
        first[0] = 0xFF;
        var second = s.Get(new byte[] { 0x05 })!;
        Assert.AreEqual((byte)0x42, second[0]);
    }

    [TestMethod]
    public void Count_ReflectsLifecycle()
    {
        using var s = Create();
        Assert.AreEqual(0L, s.Count);
        s.Put(new byte[] { 0x01 }, new byte[] { 0xAA });
        s.Put(new byte[] { 0x02 }, new byte[] { 0xBB });
        Assert.AreEqual(2L, s.Count);
        s.Delete(new byte[] { 0x01 });
        Assert.AreEqual(1L, s.Count);
    }

    [TestMethod]
    public void ReplaceAll_ReplacesCompleteSnapshotAtomically()
    {
        using var store = Create();
        var atomicStore = (IAtomicL2KeyValueStore)store;
        store.Put(new byte[] { 0x01 }, new byte[] { 0xAA });
        atomicStore.ReplaceAll(
        [
            (new byte[] { 0x02 }, new byte[] { 0xBB }),
            (new byte[] { 0x03 }, new byte[] { 0xCC }),
        ]);

        Assert.IsNull(store.Get(new byte[] { 0x01 }));
        CollectionAssert.AreEqual(new byte[] { 0xBB }, store.Get(new byte[] { 0x02 }));
        CollectionAssert.AreEqual(new byte[] { 0xCC }, store.Get(new byte[] { 0x03 }));
        Assert.AreEqual(2L, store.Count);
    }

    [TestMethod]
    public void CompareExchangeBatch_AppliesOnlyWhenEveryKeyConditionMatches()
    {
        using var store = Create();
        var atomicStore = (IAtomicL2KeyValueStore)store;
        store.Put(new byte[] { 0x01 }, new byte[] { 0xAA });

        Assert.IsTrue(atomicStore.CompareExchangeBatch(
        [
            (new byte[] { 0x01 }, new byte[] { 0xAA }),
            (new byte[] { 0x02 }, null),
        ],
        [
            (new byte[] { 0x01 }, null),
            (new byte[] { 0x02 }, new byte[] { 0xBB }),
        ]));

        Assert.IsNull(store.Get(new byte[] { 0x01 }));
        CollectionAssert.AreEqual(new byte[] { 0xBB }, store.Get(new byte[] { 0x02 }));
        Assert.IsFalse(atomicStore.CompareExchangeBatch(
        [
            (new byte[] { 0x01 }, null),
            (new byte[] { 0x02 }, new byte[] { 0xCC }),
        ],
        [
            (new byte[] { 0x03 }, new byte[] { 0xDD }),
        ]));
        Assert.IsNull(store.Get(new byte[] { 0x03 }));
    }

    [TestMethod]
    public void CompareExchangeBatch_CompetingGuardAndTargetCannotBothCommit()
    {
        using var store = Create();
        var atomicStore = (IAtomicL2KeyValueStore)store;
        var gate = new Barrier(2);
        var target = new byte[] { 0x10 };
        var guard = new byte[] { 0x20 };
        var targetTask = Task.Run(() =>
        {
            gate.SignalAndWait();
            return atomicStore.CompareExchangeBatch(
                [(target, null), (guard, null)],
                [(target, new byte[] { 0xAA })]);
        });
        var guardTask = Task.Run(() =>
        {
            gate.SignalAndWait();
            return atomicStore.CompareExchangeBatch(
                [(target, null), (guard, null)],
                [(guard, new byte[] { 0xBB })]);
        });

        Task.WaitAll(targetTask, guardTask);

        Assert.AreEqual(1, new[] { targetTask.Result, guardTask.Result }.Count(static x => x));
        Assert.AreEqual(1L, store.Count);
        Assert.AreNotEqual(store.Contains(target), store.Contains(guard));
    }

    [TestMethod]
    public void ReplaceAll_InvalidSnapshotPreservesExistingState()
    {
        using var store = Create();
        var atomicStore = (IAtomicL2KeyValueStore)store;
        store.Put(new byte[] { 0x01 }, new byte[] { 0xAA });

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => atomicStore.ReplaceAll(
        [
            (ReadOnlyMemory<byte>.Empty, new byte[] { 0xBB }),
        ]));
        Assert.ThrowsExactly<InvalidDataException>(() => atomicStore.ReplaceAll(
        [
            (new byte[] { 0x02 }, new byte[] { 0xBB }),
            (new byte[] { 0x02 }, new byte[] { 0xCC }),
        ]));

        CollectionAssert.AreEqual(new byte[] { 0xAA }, store.Get(new byte[] { 0x01 }));
        Assert.AreEqual(1L, store.Count);
    }

    [TestMethod]
    public void ReplaceAll_DefensivelyCopiesSnapshot()
    {
        using var store = Create();
        var atomicStore = (IAtomicL2KeyValueStore)store;
        var key = new byte[] { 0x02 };
        var value = new byte[] { 0xBB };
        atomicStore.ReplaceAll([(key, value)]);

        key[0] = 0xFF;
        value[0] = 0xFF;

        CollectionAssert.AreEqual(new byte[] { 0xBB }, store.Get(new byte[] { 0x02 }));
        Assert.IsNull(store.Get(new byte[] { 0xFF }));
    }

    [TestMethod]
    public void CompareExchangeAll_UnsortedMixedEditsMatchCompleteReplacement()
    {
        using var store = (IAtomicL2KeyValueStore)Create();
        var random = new Random(4096);
        (ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)[] before = [];
        for (var round = 0; round < 32; round++)
        {
            var after = new List<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)>();
            for (var i = 63; i >= 0 && round % 8 != 7; i--)
            {
                if (random.Next(3) == 0) continue;
                byte[] key = i % 2 == 0 ? [(byte)(4 * i)] : [(byte)(4 * (i - 1)), 0xff];
                byte[] value = i % 3 == 0 ? [] : [(byte)i, (byte)random.Next(3)];
                after.Add((key, value));
            }

            Assert.IsTrue(store.CompareExchangeAll(before, after));
            Assert.AreEqual((long)after.Count, store.Count);
            foreach (var (key, value) in after)
                CollectionAssert.AreEqual(value.ToArray(), store.Get(key.Span));
            before = after.ToArray();
        }
    }

    [TestMethod]
    public void CompareExchangeAll_ReplacesOnlyExactCompleteSnapshot()
    {
        using var store = Create();
        var atomicStore = (IAtomicL2KeyValueStore)store;
        store.Put(new byte[] { 0x01 }, new byte[] { 0xAA });
        store.Put(new byte[] { 0x02 }, new byte[] { 0xBB });

        Assert.IsTrue(atomicStore.CompareExchangeAll(
        [
            (new byte[] { 0x01 }, new byte[] { 0xAA }),
            (new byte[] { 0x02 }, new byte[] { 0xBB }),
        ],
        [
            (new byte[] { 0x03 }, new byte[] { 0xCC }),
        ]));

        Assert.IsNull(store.Get(new byte[] { 0x01 }));
        Assert.IsNull(store.Get(new byte[] { 0x02 }));
        CollectionAssert.AreEqual(new byte[] { 0xCC }, store.Get(new byte[] { 0x03 }));
    }

    [TestMethod]
    public void CompareExchangeAll_MismatchPreservesCompleteSnapshot()
    {
        using var store = Create();
        var atomicStore = (IAtomicL2KeyValueStore)store;
        store.Put(new byte[] { 0x01 }, new byte[] { 0xAA });

        Assert.IsFalse(atomicStore.CompareExchangeAll(
        [
            (new byte[] { 0x01 }, new byte[] { 0xBB }),
        ],
        [
            (new byte[] { 0x02 }, new byte[] { 0xCC }),
        ]));

        CollectionAssert.AreEqual(new byte[] { 0xAA }, store.Get(new byte[] { 0x01 }));
        Assert.IsNull(store.Get(new byte[] { 0x02 }));
    }

    [TestMethod]
    public void CompareExchangeAll_OnlyOneConcurrentTransitionWins()
    {
        using var store = Create();
        var atomicStore = (IAtomicL2KeyValueStore)store;
        store.Put(new byte[] { 0x01 }, new byte[] { 0xAA });
        var successes = 0;

        Parallel.For(0, 32, index =>
        {
            if (atomicStore.CompareExchangeAll(
                [
                    (new byte[] { 0x01 }, new byte[] { 0xAA }),
                ],
                [
                    (new byte[] { 0x02 }, BitConverter.GetBytes(index)),
                ]))
                Interlocked.Increment(ref successes);
        });

        Assert.AreEqual(1, successes);
        Assert.IsNull(store.Get(new byte[] { 0x01 }));
        Assert.IsNotNull(store.Get(new byte[] { 0x02 }));
        Assert.AreEqual(1L, store.Count);
    }

    [TestMethod]
    public void EnumerateReverse_AndConcurrentDispose_DoNotCrashOrCorrupt()
    {
        var dir = Path.Combine(Path.GetTempPath(), "neo4-rocks-dispose-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new RocksDbKeyValueStore(dir);
            for (byte i = 1; i <= 5; i++)
                store.Put([i], [i]);
            var rev = store.EnumerateReverse([0x04]).Select(kv => kv.Key[0]).ToArray();
            CollectionAssert.AreEqual(new byte[] { 4, 3, 2, 1 }, rev);

            using var started = new ManualResetEventSlim(false);
            using var releaseIter = new ManualResetEventSlim(false);
            var iterTask = Task.Run(() =>
            {
                using var e = store.EnumeratePrefix(ReadOnlySpan<byte>.Empty).GetEnumerator();
                Assert.IsTrue(e.MoveNext());
                started.Set();
                releaseIter.Wait();
                while (e.MoveNext()) { }
            });
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(5)));
            var disposeTask = Task.Run(() => store.Dispose());
            Thread.Sleep(50);
            releaseIter.Set();
            Task.WaitAll(new[] { iterTask, disposeTask }, TimeSpan.FromSeconds(10));
            Assert.ThrowsExactly<ObjectDisposedException>(() => store.Get([0x01]));
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }
}
