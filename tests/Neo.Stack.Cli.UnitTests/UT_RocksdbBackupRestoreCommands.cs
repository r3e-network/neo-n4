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
    public void BackupRestore_ExactStoreWithUnicodePathRetainsPreviousDatabase()
    {
        var source = Path.Combine(_tempDir, "链 & data", "state");
        var backup = Path.Combine(_tempDir, "archives & 备份");
        var target = Path.Combine(_tempDir, "还原", "state");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(target);
        using (var db = new RocksDbKeyValueStore(source))
            db.Put("key"u8, "source"u8);
        using (var db = new RocksDbKeyValueStore(target))
            db.Put("key"u8, "previous"u8);
        Assert.AreEqual(0, RocksdbBackupCommand.Run(
            ["--database-dir", source, "--backup-dir", backup, "--retention-days", "4294967295"]));
        var zip = Directory.GetFiles(backup, "backup-*.zip").Single();
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(zip)));
        Assert.AreEqual(digest.ToLowerInvariant(), File.ReadAllText(zip + ".sha256").Trim());
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(backup, "manifest.json")));
        Assert.AreEqual(uint.MaxValue, manifest.RootElement.GetProperty("RetentionDays").GetUInt32());
        Assert.AreEqual(source, manifest.RootElement.GetProperty("SourceDirectory").GetString());

        Assert.AreEqual(0, RocksdbRestoreCommand.Run(
            ["--database-dir", target + Path.DirectorySeparatorChar, "--snapshot-file", zip, "--expected-sha256", digest]));
        Assert.IsFalse(Directory.Exists(Path.Combine(target, "rocksdb")));
        using var restored = new RocksDbKeyValueStore(target);
        CollectionAssert.AreEqual("source"u8.ToArray(), restored.Get("key"u8));
        var previous = Directory.GetDirectories(Path.GetDirectoryName(target)!, "state.pre-restore-backup-*").Single();
        using var original = new RocksDbKeyValueStore(previous);
        CollectionAssert.AreEqual("previous"u8.ToArray(), original.Get("key"u8));
    }

    [TestMethod]
    public void Backup_LeavesOldArchivesAndUnrelatedManifestsAlone()
    {
        var source = Path.Combine(_tempDir, "source");
        var backup = Directory.CreateDirectory(Path.Combine(_tempDir, "archives")).FullName;
        WriteEntry(source, [1], [2]);
        var old = Path.Combine(backup, "backup-other-service.zip");
        File.WriteAllText(old, "keep");
        var time = DateTime.UtcNow.AddYears(-1);
        if (OperatingSystem.IsWindows()) File.SetCreationTimeUtc(old, time);
        File.SetLastWriteTimeUtc(old, time);
        string[] args = ["--node-data-dir", source, "--backup-dir", backup, "--retention-days", "1"];
        Assert.AreEqual(0, RocksdbBackupCommand.Run(args));
        Assert.AreEqual("keep", File.ReadAllText(old));
        var manifest = Path.Combine(backup, "manifest.json");
        File.WriteAllText(manifest, """{"otherService":true}""");
        Assert.AreEqual(1, RocksdbBackupCommand.Run(args));
        Assert.AreEqual(2, Directory.GetFiles(backup, "*.zip").Length);
        Assert.AreEqual("""{"otherService":true}""", File.ReadAllText(manifest));
    }

    [TestMethod]
    public void BackupRestore_RejectsAmbiguousOrOverlappingPathsBeforeChangingData()
    {
        var source = Path.Combine(_tempDir, "node");
        WriteEntry(source, [1], [2]);
        var database = Path.Combine(source, "rocksdb");
        var backup = Path.Combine(_tempDir, "archives");
        string[] args = ["--node-data-dir", source, "--backup-dir", backup];
        Assert.AreEqual(1, RocksdbBackupCommand.Run([.. args, "--database-dir", database]));
        Assert.AreEqual(1, RocksdbBackupCommand.Run([.. args, "--backup-dir", backup]));
        Assert.AreEqual(1, RocksdbBackupCommand.Run([.. args, "--retention-days"]));
        Assert.AreEqual(1, RocksdbBackupCommand.Run([.. args, "--retain-days", "10"]));
        Assert.AreEqual(1, RocksdbBackupCommand.Run(["--database-dir", database, "--backup-dir", database]));
        Assert.AreEqual(1, RocksdbBackupCommand.Run(
            ["--database-dir", database, "--backup-dir", Path.Combine(database, "subdir")]));
        Assert.IsFalse(Directory.Exists(Path.Combine(database, "subdir")));
        Assert.IsFalse(Directory.Exists(backup));

        var zip = Path.Combine(database, "accidental.zip");
        File.WriteAllText(zip, "preserve");
        Assert.AreEqual(1, RocksdbRestoreCommand.Run(["--snapshot-file", zip, "--database-dir", database]));
        Assert.AreEqual(1, RocksdbRestoreCommand.Run(["--snapshot-file", zip, "--target-dir", database]));
        Assert.AreEqual(1, RocksdbRestoreCommand.Run(
            ["--snapshot-file", zip, "--database-dir", database, "--target-dir", source]));
        Assert.IsFalse(Directory.Exists(Path.Combine(database, "rocksdb")));
        Assert.AreEqual("preserve", File.ReadAllText(zip));
    }

    [TestMethod]
    [DataRow("digest")]
    [DataRow("explicit")]
    [DataRow("malformed")]
    [DataRow("archive")]
    public void Restore_DigestFailureDoesNotReplaceTarget(string damage)
    {
        var source = Path.Combine(_tempDir, "node");
        var backup = Path.Combine(_tempDir, "backup");
        var target = Path.Combine(_tempDir, "target");
        WriteEntry(source, [1], [2]);
        WriteEntry(target, [1], [3]);
        Assert.AreEqual(0, RocksdbBackupCommand.Run(["--node-data-dir", source, "--backup-dir", backup]));
        var zip = Directory.GetFiles(backup, "*.zip").Single();
        string[] args = ["--snapshot-file", zip, "--target-dir", target];
        switch (damage)
        {
            case "digest": File.WriteAllText(zip + ".sha256", new string('a', 64)); break;
            case "explicit": args = [.. args, "--expected-sha256", new string('b', 64)]; break;
            case "malformed": File.WriteAllText(zip + ".sha256", "unknown"); break;
            case "archive": File.AppendAllText(zip, "changed"); break;
        }
        Assert.AreEqual(1, RocksdbRestoreCommand.Run(args));
        Assert.AreEqual(1, Directory.GetFileSystemEntries(target).Length);
        using var db = new RocksDbKeyValueStore(Path.Combine(target, "rocksdb"));
        CollectionAssert.AreEqual(new byte[] { 3 }, db.Get([1]));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Restore_LegacyNestedCheckpointChecksTableIntegrity(bool damage)
    {
        var src = Path.Combine(_tempDir, "src");
        var target = Path.Combine(_tempDir, "target");
        var archive = Path.Combine(_tempDir, "legacy.zip");
        var payload = new byte[512];
        new Random(42).NextBytes(payload);
        var folder = Path.Combine(_tempDir, "original");
        var backup = Path.Combine(_tempDir, "backup");
        WriteEntry(folder, [1], payload);
        Assert.AreEqual(0, RocksdbBackupCommand.Run(["--node-data-dir", folder, "--backup-dir", backup]));
        ZipFile.ExtractToDirectory(Directory.GetFiles(backup, "*.zip").Single(), Path.Combine(src, "rocksdb"));
        if (damage)
        {
            var table = Directory.GetFiles(src, "*.sst", SearchOption.AllDirectories).Single();
            var bytes = File.ReadAllBytes(table);
            bytes[100] ^= 0x55;
            File.WriteAllBytes(table, bytes);
        }
        ZipFile.CreateFromDirectory(src, archive);
        WriteEntry(target, [1], [3]);
        var result = RocksdbRestoreCommand.Run(["--snapshot-file", archive, "--target-dir", target]);
        Assert.AreEqual(damage ? 1 : 0, result);
        Assert.AreEqual(damage ? 1 : 2, Directory.GetFileSystemEntries(target).Length);
        using var db = new RocksDbKeyValueStore(Path.Combine(target, "rocksdb"));
        CollectionAssert.AreEqual(damage ? new byte[] { 3 } : payload, db.Get([1]));
    }

    [TestMethod]
    public void Restore_RejectsUnrelatedDirectTargetAndAmbiguousCheckpoint()
    {
        var source = Path.Combine(_tempDir, "source");
        var target = Path.Combine(_tempDir, "target");
        var backup = Path.Combine(_tempDir, "backup");
        WriteEntry(source, [1], [2]);
        Assert.AreEqual(0, RocksdbBackupCommand.Run(["--node-data-dir", source, "--backup-dir", backup]));
        var zip = Directory.GetFiles(backup, "*.zip").Single();
        Directory.CreateDirectory(target);
        var unrelated = Path.Combine(target, "valuable.txt");
        File.WriteAllText(unrelated, "keep");
        Assert.AreEqual(1, RocksdbRestoreCommand.Run(["--snapshot-file", zip, "--database-dir", target]));
        Assert.AreEqual("keep", File.ReadAllText(unrelated));
        Assert.AreEqual(1, Directory.GetFileSystemEntries(target).Length);

        var layout = Path.Combine(_tempDir, "ambiguous");
        ZipFile.ExtractToDirectory(zip, layout);
        ZipFile.ExtractToDirectory(zip, Path.Combine(layout, "rocksdb"));
        var ambiguous = Path.Combine(_tempDir, "two.zip");
        ZipFile.CreateFromDirectory(layout, ambiguous);
        Assert.AreEqual(1, RocksdbRestoreCommand.Run(["--snapshot-file", ambiguous, "--target-dir", target]));
        Assert.AreEqual(1, Directory.GetFileSystemEntries(target).Length);
    }

    [TestMethod]
    public void Restore_RefusesHeldDatabaseLockOnWindows()
    {
        // POSIX advisory locks are per-process, so this same-process test is Windows-only.
        if (!OperatingSystem.IsWindows()) return;
        var source = Path.Combine(_tempDir, "source");
        var target = Path.Combine(_tempDir, "target");
        var backup = Path.Combine(_tempDir, "backup");
        WriteEntry(source, [1], [2]);
        WriteEntry(target, [1], [3]);
        Assert.AreEqual(0, RocksdbBackupCommand.Run(["--node-data-dir", source, "--backup-dir", backup]));
        var zip = Directory.GetFiles(backup, "*.zip").Single();
        using var live = new RocksDbKeyValueStore(Path.Combine(target, "rocksdb"));
        Assert.AreEqual(1, RocksdbRestoreCommand.Run(["--snapshot-file", zip, "--target-dir", target]));
        CollectionAssert.AreEqual(new byte[] { 3 }, live.Get([1]));
        Assert.AreEqual(1, Directory.GetFileSystemEntries(target).Length);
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

    [TestMethod]
    public void ExtractArchiveSafely_RejectsZipSlipPathTraversal()
    {
        var archivePath = Path.Combine(_tempDir, "traversal.zip");
        var destDir = Path.Combine(_tempDir, "extract");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("../../escape.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("malicious");
        }

        var ex = Assert.ThrowsExactly<InvalidDataException>(
            () => RocksdbRestoreCommand.ExtractArchiveSafely(archivePath, destDir));
        StringAssert.Contains(ex.Message, "escapes target directory");
    }

    [TestMethod]
    public void ExtractArchiveSafely_RejectsDecompressedSizeOverLimit()
    {
        var archivePath = Path.Combine(_tempDir, "bomb.zip");
        var destDir = Path.Combine(_tempDir, "extract-bomb");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("payload.bin");
            using var stream = entry.Open();
            stream.Write(new byte[2048]);
        }

        var ex = Assert.ThrowsExactly<InvalidDataException>(
            () => RocksdbRestoreCommand.ExtractArchiveSafely(archivePath, destDir, maxTotalBytes: 512));
        StringAssert.Contains(ex.Message, "exceeds maximum allowed");
    }

    [TestMethod]
    public async Task ExternalCommandSigner_ReadBoundedAsync_RejectsOversizedOutput()
    {
        using var reader = new StringReader(new string('A', 256));
        using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(new string('A', 256)));
        using var sr = new StreamReader(ms);

        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => SystemExternalSignerCommandRunner.ReadBoundedAsync(sr, 64, "stdout", CancellationToken.None));
        StringAssert.Contains(ex.Message, "exceeded 64 byte limit");
    }

    private static void WriteEntry(string nodeDataDir, byte[] key, byte[] value)
    {
        var databaseDir = Path.Combine(nodeDataDir, "rocksdb");
        Directory.CreateDirectory(databaseDir);
        using var store = new RocksDbKeyValueStore(databaseDir);
        store.Put(key, value);
    }
}
