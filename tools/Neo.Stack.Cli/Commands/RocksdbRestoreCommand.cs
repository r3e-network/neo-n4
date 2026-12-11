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
            ExtractArchiveSafely(snapshotFile, tempExtractDir);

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

    internal static void ExtractArchiveSafely(
        string archivePath,
        string destinationDir,
        int maxEntries = 100_000,
        long maxTotalBytes = 64L * 1024 * 1024 * 1024)
    {
        var destRoot = Path.GetFullPath(destinationDir);
        var destRootWithSep = destRoot.EndsWith(Path.DirectorySeparatorChar)
            ? destRoot
            : destRoot + Path.DirectorySeparatorChar;
        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count > maxEntries)
            throw new InvalidDataException(
                $"Archive contains {archive.Entries.Count} entries, exceeding maximum allowed {maxEntries}.");

        long totalBytes = 0;
        var buffer = new byte[81_920];
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.Contains('\0'))
                throw new InvalidDataException("Archive entry contains null character.");

            var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000)
                throw new InvalidDataException($"Archive entry '{entry.FullName}' is a symbolic link, which is not permitted.");

            var targetPath = Path.GetFullPath(Path.Combine(destRoot, entry.FullName));
            var isDirectoryEntry = string.IsNullOrEmpty(entry.Name)
                || entry.FullName.EndsWith('/')
                || entry.FullName.EndsWith('\\');
            if (isDirectoryEntry && targetPath.Equals(destRoot, pathComparison))
                continue;

            if (!targetPath.StartsWith(destRootWithSep, pathComparison))
                throw new InvalidDataException($"Archive entry '{entry.FullName}' escapes target directory.");

            if (isDirectoryEntry)
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            var parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            using var input = entry.Open();
            using var output = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            while (true)
            {
                var read = input.Read(buffer, 0, buffer.Length);
                if (read == 0) break;
                totalBytes = checked(totalBytes + read);
                if (totalBytes > maxTotalBytes)
                    throw new InvalidDataException(
                        $"Archive decompressed size exceeds maximum allowed {maxTotalBytes} bytes.");
                output.Write(buffer, 0, read);
            }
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
