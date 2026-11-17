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
