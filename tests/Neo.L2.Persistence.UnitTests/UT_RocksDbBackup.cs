namespace Neo.L2.Persistence.UnitTests;

[TestClass]
public sealed class UT_RocksDbBackup
{
    private string _tempDir = null!;

    [TestInitialize]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "neo-l2-rocks-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task CreateSnapshotAsync_ReopensWithPointInTimeData()
    {
        var sourcePath = Path.Combine(_tempDir, "source");
        var snapshotPath = Path.Combine(_tempDir, "snapshot");
        using var source = new RocksDbKeyValueStore(sourcePath);
        source.Put(new byte[] { 0x01 }, new byte[] { 0xAA });

        var createdPath = await source.CreateSnapshotAsync(snapshotPath);

        source.Put(new byte[] { 0x01 }, new byte[] { 0xBB });
        source.Put(new byte[] { 0x02 }, new byte[] { 0xCC });

        Assert.AreEqual(Path.GetFullPath(snapshotPath), createdPath);
        using var snapshot = new RocksDbKeyValueStore(snapshotPath);
        CollectionAssert.AreEqual(new byte[] { 0xAA }, snapshot.Get(new byte[] { 0x01 }));
        Assert.IsNull(snapshot.Get(new byte[] { 0x02 }));
        Assert.AreEqual(1L, snapshot.Count);
    }

    [TestMethod]
    public async Task CompactRangeAsync_PreservesLiveDataWithoutMarkerKeys()
    {
        var sourcePath = Path.Combine(_tempDir, "source");
        using var source = new RocksDbKeyValueStore(sourcePath);
        source.Put(new byte[] { 0x01 }, new byte[] { 0xAA });
        source.Put(new byte[] { 0x02 }, new byte[] { 0xBB });
        Assert.IsTrue(source.Delete(new byte[] { 0x02 }));

        await source.CompactRangeAsync();

        CollectionAssert.AreEqual(new byte[] { 0xAA }, source.Get(new byte[] { 0x01 }));
        Assert.IsNull(source.Get(new byte[] { 0x02 }));
        Assert.IsFalse(source.Contains("__compact_trigger"u8));
        Assert.AreEqual(1L, source.Count);
    }

    [TestMethod]
    public void OpenReadOnly_RequiresExistingStoreAndRejectsWrites()
    {
        var path = Path.Combine(_tempDir, "offline");
        Assert.ThrowsExactly<RocksDbSharp.RocksDbException>(() => RocksDbKeyValueStore.OpenReadOnly(path));
        Assert.IsFalse(Directory.Exists(path));
        using (var store = new RocksDbKeyValueStore(path))
            store.Put("key"u8, "value"u8);
        using var inspect = RocksDbKeyValueStore.OpenReadOnly(path);
        Assert.ThrowsExactly<RocksDbSharp.RocksDbException>(() => inspect.Put("key"u8, "other"u8));
        CollectionAssert.AreEqual("value"u8.ToArray(), inspect.Get("key"u8));
    }

    [TestMethod]
    public void VerifyCheckpoint_MissingPathDoesNotCreateDatabase()
    {
        var missing = Path.Combine(_tempDir, "absent");
        Assert.ThrowsExactly<RocksDbSharp.RocksDbException>(() => RocksDbKeyValueStore.VerifyCheckpoint(missing));
        Assert.IsFalse(Directory.Exists(missing));
    }

    [TestMethod]
    public async Task VerifyCheckpoint_ReadOnlyVerificationKeepsFilesIntact()
    {
        var path = Path.Combine(_tempDir, "checkpoint & 快照");
        using var source = new RocksDbKeyValueStore(Path.Combine(_tempDir, "source"));
        source.Put("key"u8, "value"u8);
        await source.CreateSnapshotAsync(path);
        var files = Directory.GetFiles(path).ToDictionary(p => p, File.ReadAllBytes);
        Assert.AreEqual(1L, RocksDbKeyValueStore.VerifyCheckpoint(path));
        Assert.AreEqual(files.Count, Directory.GetFiles(path).Length);
        foreach (var (file, bytes) in files)
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(file), file);
    }

    [TestMethod]
    public async Task CorruptTable_ScansAndFullStateWritesFailInsteadOfAcceptingTruncatedSnapshot()
    {
        var path = Path.Combine(_tempDir, "damaged");
        using (var source = new RocksDbKeyValueStore(path))
        {
            var random = new Random(42);
            var value = new byte[512];
            random.NextBytes(value);
            source.Put("original"u8, value);
            await source.CompactRangeAsync();
        }
        var table = Directory.GetFiles(path, "*.sst").Single();
        var bytes = File.ReadAllBytes(table);
        bytes[100] ^= 0x55;
        File.WriteAllBytes(table, bytes);

        Assert.ThrowsExactly<RocksDbSharp.RocksDbException>(() => RocksDbKeyValueStore.VerifyCheckpoint(path));
        using var damaged = new RocksDbKeyValueStore(path);
        Assert.ThrowsExactly<RocksDbSharp.RocksDbException>(() => _ = damaged.Count);
        Assert.ThrowsExactly<RocksDbSharp.RocksDbException>(() => damaged.EnumeratePrefix([]).ToArray());
        Assert.ThrowsExactly<RocksDbSharp.RocksDbException>(() => damaged.EnumerateRange([], []).ToArray());
        Assert.ThrowsExactly<RocksDbSharp.RocksDbException>(() => damaged.EnumerateReverse([]).ToArray());
        (ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)[] replacement =
            [("replacement"u8.ToArray(), "value"u8.ToArray())];
        Assert.ThrowsExactly<RocksDbSharp.RocksDbException>(() => damaged.CompareExchangeAll([], replacement));
        Assert.ThrowsExactly<RocksDbSharp.RocksDbException>(() => damaged.ReplaceAll(replacement));
        Assert.IsNull(damaged.Get("replacement"u8));
    }

    [TestMethod]
    public async Task VerifyConsistencyAsync_CheckpointCanBeOpenedAndRead()
    {
        var sourcePath = Path.Combine(_tempDir, "source");
        using var source = new RocksDbKeyValueStore(sourcePath);
        source.Put(new byte[] { 0x01 }, new byte[] { 0xAA });

        await source.VerifyConsistencyAsync();
        var snapshotPath = await source.CreateSnapshotAsync(Path.Combine(_tempDir, "verified"));

        using var snapshot = new RocksDbKeyValueStore(snapshotPath);
        CollectionAssert.AreEqual(new byte[] { 0xAA }, snapshot.Get(new byte[] { 0x01 }));
    }
}
