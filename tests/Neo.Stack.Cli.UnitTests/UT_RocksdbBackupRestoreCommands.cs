using System.IO.Compression;
using Neo.L2.Persistence;
using Neo.Stack.Cli.Commands;

namespace Neo.Stack.Cli.UnitTests;

[TestClass]
public sealed class UT_RocksdbBackupRestoreCommands
{
    private string _tempDir = null!;

    [TestInitialize]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "neo-stack-rocksdb-test-" + Guid.NewGuid().ToString("N"));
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
    public void BackupRestore_RoundTripsDatabaseAtNodeDataDirectory()
    {
        var sourceNodeDir = Path.Combine(_tempDir, "source-node");
        var backupDir = Path.Combine(_tempDir, "backups");
        var restoredNodeDir = Path.Combine(_tempDir, "restored-node");
        WriteEntry(sourceNodeDir, new byte[] { 0x01 }, new byte[] { 0xAA, 0xBB });

        var backupResult = RocksdbBackupCommand.Run(
        [
            "--node-data-dir", sourceNodeDir,
            "--backup-dir", backupDir,
        ]);
        Assert.AreEqual(0, backupResult);
        var archivePath = Directory.GetFiles(backupDir, "backup-*.zip").Single();

        var restoreResult = RocksdbRestoreCommand.Run(
        [
            "--snapshot-file", archivePath,
            "--target-dir", restoredNodeDir,
        ]);

        Assert.AreEqual(0, restoreResult);
        using var restored = new RocksDbKeyValueStore(Path.Combine(restoredNodeDir, "rocksdb"));
        CollectionAssert.AreEqual(new byte[] { 0xAA, 0xBB }, restored.Get(new byte[] { 0x01 }));
        Assert.AreEqual(1L, restored.Count);
    }

    [TestMethod]
    public void Restore_InvalidArchivePreservesExistingDatabase()
    {
        var targetNodeDir = Path.Combine(_tempDir, "target-node");
        WriteEntry(targetNodeDir, new byte[] { 0x01 }, new byte[] { 0xAA });
        var archivePath = Path.Combine(_tempDir, "invalid.zip");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("not-a-database.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("not a RocksDB checkpoint");
        }

        var restoreResult = RocksdbRestoreCommand.Run(
        [
            "--snapshot-file", archivePath,
            "--target-dir", targetNodeDir,
        ]);

        Assert.AreEqual(1, restoreResult);
        using var existing = new RocksDbKeyValueStore(Path.Combine(targetNodeDir, "rocksdb"));
        CollectionAssert.AreEqual(new byte[] { 0xAA }, existing.Get(new byte[] { 0x01 }));
        Assert.AreEqual(1L, existing.Count);
    }

    [TestMethod]
    public void InstallDatabase_FailedFinalVerificationRestoresOriginalDatabase()
    {
        var targetNodeDir = Path.Combine(_tempDir, "target-node");
        var stagedDatabaseDir = Path.Combine(_tempDir, "staged");
        WriteEntry(targetNodeDir, new byte[] { 0x01 }, new byte[] { 0xAA });
        Directory.CreateDirectory(stagedDatabaseDir);
        File.WriteAllText(Path.Combine(stagedDatabaseDir, "CURRENT"), "MANIFEST-000001\n");
        File.WriteAllText(Path.Combine(stagedDatabaseDir, "MANIFEST-000001"), "corrupt");

        Assert.ThrowsExactly<IOException>(
            () => RocksdbRestoreCommand.InstallDatabase(stagedDatabaseDir, targetNodeDir));

        using var existing = new RocksDbKeyValueStore(Path.Combine(targetNodeDir, "rocksdb"));
        CollectionAssert.AreEqual(new byte[] { 0xAA }, existing.Get(new byte[] { 0x01 }));
        Assert.AreEqual(1L, existing.Count);
    }

    [TestMethod]
    public void Restore_ReplacesOnlyDatabaseAndRetainsPreRestoreBackup()
    {
        var sourceNodeDir = Path.Combine(_tempDir, "source-node");
        var backupDir = Path.Combine(_tempDir, "backups");
        var targetNodeDir = Path.Combine(_tempDir, "target-node");
        WriteEntry(sourceNodeDir, new byte[] { 0x01 }, new byte[] { 0xBB });
        WriteEntry(targetNodeDir, new byte[] { 0x01 }, new byte[] { 0xAA });
        var unrelatedFile = Path.Combine(targetNodeDir, "chain.config.json");
        File.WriteAllText(unrelatedFile, "preserve me");
        Assert.AreEqual(0, RocksdbBackupCommand.Run(
        [
            "--node-data-dir", sourceNodeDir,
            "--backup-dir", backupDir,
        ]));
        var archivePath = Directory.GetFiles(backupDir, "backup-*.zip").Single();

        var restoreResult = RocksdbRestoreCommand.Run(
        [
            "--snapshot-file", archivePath,
            "--target-dir", targetNodeDir,
        ]);

        Assert.AreEqual(0, restoreResult);
        Assert.AreEqual("preserve me", File.ReadAllText(unrelatedFile));
        using (var restored = new RocksDbKeyValueStore(Path.Combine(targetNodeDir, "rocksdb")))
        {
            CollectionAssert.AreEqual(new byte[] { 0xBB }, restored.Get(new byte[] { 0x01 }));
        }
        var preRestoreDir = Directory.GetDirectories(targetNodeDir, "rocksdb.pre-restore-backup-*").Single();
        using var previous = new RocksDbKeyValueStore(preRestoreDir);
        CollectionAssert.AreEqual(new byte[] { 0xAA }, previous.Get(new byte[] { 0x01 }));
    }

    [TestMethod]
    public void Backup_EmptyDatabaseDirectoryIsRejectedWithoutCreatingDatabaseOrArchive()
    {
        var sourceNodeDir = Path.Combine(_tempDir, "source-node");
        var databaseDir = Path.Combine(sourceNodeDir, "rocksdb");
        var backupDir = Path.Combine(_tempDir, "backups");
        Directory.CreateDirectory(databaseDir);

        var result = RocksdbBackupCommand.Run(
        [
            "--node-data-dir", sourceNodeDir,
            "--backup-dir", backupDir,
        ]);

        Assert.AreEqual(1, result);
        Assert.AreEqual(0, Directory.GetFiles(databaseDir).Length);
        Assert.IsFalse(Directory.Exists(backupDir));
    }

    [TestMethod]
    public void Backup_ConsecutiveRunsCreateDistinctArchives()
    {
        var sourceNodeDir = Path.Combine(_tempDir, "source-node");
        var backupDir = Path.Combine(_tempDir, "backups");
        WriteEntry(sourceNodeDir, new byte[] { 0x01 }, new byte[] { 0xAA });
        string[] arguments =
        [
            "--node-data-dir", sourceNodeDir,
            "--backup-dir", backupDir,
        ];

        Assert.AreEqual(0, RocksdbBackupCommand.Run(arguments));
        Assert.AreEqual(0, RocksdbBackupCommand.Run(arguments));

        Assert.AreEqual(2, Directory.GetFiles(backupDir, "backup-*.zip").Length);
    }

    private static void WriteEntry(string nodeDataDir, byte[] key, byte[] value)
    {
        var databaseDir = Path.Combine(nodeDataDir, "rocksdb");
        Directory.CreateDirectory(databaseDir);
        using var store = new RocksDbKeyValueStore(databaseDir);
        store.Put(key, value);
    }
}
