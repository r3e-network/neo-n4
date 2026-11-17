using System;
using System.IO;
using System.IO.Compression;
using Neo.L2.Persistence;

namespace Neo.Stack.Cli.Commands;

/// <summary>
/// <c>rocksdb-restore</c> — restores RocksDB data from a compressed snapshot archive.
/// </summary>
internal static class RocksdbRestoreCommand
{
    public static int Run(string[] args)
    {
        var snapshotFile = ArgUtil.Get(args, "--snapshot-file", "");
        var targetDir = ArgUtil.Get(args, "--target-dir", "");

        if (string.IsNullOrWhiteSpace(snapshotFile) || string.IsNullOrWhiteSpace(targetDir))
        {
            Console.Error.WriteLine("Usage: neo-stack rocksdb-restore --snapshot-file <path> --target-dir <path>");
            return 1;
        }

        if (!File.Exists(snapshotFile))
        {
            Console.Error.WriteLine($"Error: Snapshot file does not exist: {snapshotFile}");
            return 1;
        }

        string? tempExtractDir = null;
        string? stagedDatabaseDir = null;
        try
        {
            var fullTargetDir = Path.GetFullPath(targetDir);
            Directory.CreateDirectory(fullTargetDir);
            tempExtractDir = Path.Combine(fullTargetDir, $".rocksdb-restore-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempExtractDir);

            Console.WriteLine("Restoring from ZIP archive...");
            Console.WriteLine("  extracting archive...");
            ZipFile.ExtractToDirectory(snapshotFile, tempExtractDir, overwriteFiles: false);

            var extractedDatabaseDir = LocateCheckpoint(tempExtractDir);
            Console.WriteLine("  verifying extracted checkpoint...");
            VerifyDatabase(extractedDatabaseDir);

            stagedDatabaseDir = Path.Combine(fullTargetDir, $".rocksdb-staged-{Guid.NewGuid():N}");
            Directory.Move(extractedDatabaseDir, stagedDatabaseDir);

            Console.WriteLine("  installing restored database...");
            Console.WriteLine("  The node must remain stopped throughout the restore.");
            var preRestoreBackup = InstallDatabase(stagedDatabaseDir, fullTargetDir);
            stagedDatabaseDir = null;

            var sizeMB = new FileInfo(snapshotFile).Length / (1024.0 * 1024.0);
            Console.WriteLine();
            Console.WriteLine("✓ Restore completed successfully");
            Console.WriteLine($"  source: {snapshotFile} ({sizeMB:F2} MB)");
            Console.WriteLine($"  target: {fullTargetDir}");
            Console.WriteLine($"  backup: {preRestoreBackup ?? "(none)"}");
            Console.WriteLine();
            Console.WriteLine("Start the node to begin serving requests.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Restore failed: {ex.Message}");
            if (ex.InnerException != null)
            {
                Console.Error.WriteLine($"  inner: {ex.InnerException.Message}");
            }
            return 1;
        }
        finally
        {
            TryDeleteDirectory(tempExtractDir);
            TryDeleteDirectory(stagedDatabaseDir);
        }
    }

    private static string LocateCheckpoint(string extractDir)
    {
        if (HasCheckpointMetadata(extractDir)) return extractDir;

        var nestedPath = Path.Combine(extractDir, "rocksdb");
        if (HasCheckpointMetadata(nestedPath)) return nestedPath;

        throw new InvalidDataException(
            "Archive does not contain a RocksDB checkpoint with CURRENT and MANIFEST files " +
            "at its root or under 'rocksdb'.");
    }

    private static bool HasCheckpointMetadata(string path)
        => File.Exists(Path.Combine(path, "CURRENT"))
            && Directory.GetFiles(path, "MANIFEST-*", SearchOption.TopDirectoryOnly).Length > 0;

    private static void VerifyDatabase(string databasePath)
    {
        if (!HasCheckpointMetadata(databasePath))
            throw new InvalidDataException($"RocksDB checkpoint metadata is missing at '{databasePath}'.");

        try
        {
            using var store = new RocksDbKeyValueStore(databasePath);
            _ = store.Count;
        }
        catch (Exception ex)
        {
            throw new IOException($"Database integrity check failed: {ex.Message}", ex);
        }
    }

    internal static string? InstallDatabase(string stagedDatabaseDir, string targetDir)
    {
        var targetDatabaseDir = Path.Combine(targetDir, "rocksdb");
        if (File.Exists(targetDatabaseDir))
            throw new IOException($"Cannot restore over a file at '{targetDatabaseDir}'.");

        string? preRestoreBackup = null;
        var existingMoved = false;
        var restoredInstalled = false;
        try
        {
            if (Directory.Exists(targetDatabaseDir))
            {
                preRestoreBackup = Path.Combine(
                    targetDir,
                    $"rocksdb.pre-restore-backup-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}");
                Console.WriteLine($"  backing up existing database to {preRestoreBackup}");
                Directory.Move(targetDatabaseDir, preRestoreBackup);
                existingMoved = true;
            }

            Directory.Move(stagedDatabaseDir, targetDatabaseDir);
            restoredInstalled = true;
            Console.WriteLine("  verifying installed database...");
            VerifyDatabase(targetDatabaseDir);
            return preRestoreBackup;
        }
        catch (Exception restoreError)
        {
            try
            {
                if (restoredInstalled && Directory.Exists(targetDatabaseDir))
                    Directory.Delete(targetDatabaseDir, recursive: true);
                if (existingMoved
                    && preRestoreBackup is not null
                    && Directory.Exists(preRestoreBackup)
                    && !Directory.Exists(targetDatabaseDir))
                {
                    Directory.Move(preRestoreBackup, targetDatabaseDir);
                }
            }
            catch (Exception rollbackError)
            {
                throw new IOException(
                    $"Restore failed and rollback was incomplete. The original database remains at " +
                    $"'{preRestoreBackup ?? "(unavailable)"}'.",
                    new AggregateException(restoreError, rollbackError));
            }
            throw;
        }
    }

    private static void TryDeleteDirectory(string? path)
    {
        if (path is null) return;
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch { /* Ignore cleanup */ }
    }
}
