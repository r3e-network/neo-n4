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
        if (!ArgUtil.ValidateOptions(args, ["--target-dir", "--database-dir", "--snapshot-file", "--expected-sha256"]))
            return 1;
        var snapshotFile = ArgUtil.Get(args, "--snapshot-file", "");

        if (string.IsNullOrWhiteSpace(snapshotFile))
        {
            Console.Error.WriteLine("Usage: neo-stack rocksdb-restore --snapshot-file <zip> (--target-dir <node> | --database-dir <database>) [--expected-sha256 <hash>]");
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
            var databasePath = RocksdbArchive.DatabasePath(args, "--target-dir");
            var fullTargetDir = Path.GetDirectoryName(databasePath)!;
            snapshotFile = Path.GetFullPath(snapshotFile);
            RocksdbArchive.RequireSeparatePath(databasePath, snapshotFile);
            CheckDestination(databasePath);
            Console.WriteLine("Restoring from ZIP archive...");
            Console.WriteLine($"  destination: {databasePath}");
            Console.WriteLine("  The node must remain stopped throughout the restore.");
            long archiveLength;
            using (var input = File.OpenRead(snapshotFile))
            {
                archiveLength = input.Length;
                RocksdbArchive.VerifyDigest(input, ArgUtil.Get(args, "--expected-sha256", ""));
                Directory.CreateDirectory(fullTargetDir);
                tempExtractDir = Path.Combine(fullTargetDir, $".rocksdb-restore-{Guid.NewGuid():N}");
                if (OperatingSystem.IsWindows()) Directory.CreateDirectory(tempExtractDir);
                else Directory.CreateDirectory(tempExtractDir,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

                Console.WriteLine("  extracting archive...");
                ExtractArchiveSafely(input, tempExtractDir, RocksdbArchive.MaxEntries, RocksdbArchive.MaxBytes);
            }

            var extractedDatabaseDir = LocateCheckpoint(tempExtractDir);
            Console.WriteLine("  verifying extracted checkpoint...");
            VerifyDatabase(extractedDatabaseDir);

            stagedDatabaseDir = Path.Combine(fullTargetDir, $".rocksdb-staged-{Guid.NewGuid():N}");
            Directory.Move(extractedDatabaseDir, stagedDatabaseDir);

            Console.WriteLine("  installing restored database...");
            var preRestoreBackup = InstallAtPath(stagedDatabaseDir, databasePath);
            stagedDatabaseDir = null;

            var sizeMB = archiveLength / (1024.0 * 1024.0);
            Console.WriteLine();
            Console.WriteLine("✓ Restore completed successfully");
            Console.WriteLine($"  source: {snapshotFile} ({sizeMB:F2} MB)");
            Console.WriteLine($"  target: {databasePath}");
            Console.WriteLine($"  backup: {preRestoreBackup ?? "(none)"}");
            Console.WriteLine();
            Console.WriteLine("Check that all related stores are at a consistent height before restarting the node.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Restore failed: {ex.Message}");
            if (ex.InnerException is not null && !ex.Message.Contains(ex.InnerException.Message, StringComparison.Ordinal))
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
        int maxEntries = RocksdbArchive.MaxEntries,
        long maxTotalBytes = RocksdbArchive.MaxBytes)
    {
        using var input = File.OpenRead(archivePath);
        ExtractArchiveSafely(input, destinationDir, maxEntries, maxTotalBytes);
    }

    private static void ExtractArchiveSafely(Stream source, string destinationDir, int maxEntries, long maxTotalBytes)
    {
        var destRoot = Path.GetFullPath(destinationDir);
        var destRootWithSep = destRoot.EndsWith(Path.DirectorySeparatorChar)
            ? destRoot
            : destRoot + Path.DirectorySeparatorChar;
        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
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

            if (entry.Length > maxTotalBytes - totalBytes)
                throw new InvalidDataException($"Archive decompressed size exceeds maximum allowed {maxTotalBytes} bytes.");
            using var input = entry.Open();
            using var output = RocksdbArchive.CreatePrivateFile(targetPath);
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
            if (output.Position != entry.Length)
                throw new InvalidDataException($"Length mismatch for archive entry '{entry.FullName}'.");
        }
    }

    private static string LocateCheckpoint(string extractDir)
    {
        var nestedPath = Path.Combine(extractDir, "rocksdb");
        var atRoot = RocksdbArchive.HasMetadata(extractDir);
        var nested = RocksdbArchive.HasMetadata(nestedPath);
        if (atRoot && nested)
            throw new InvalidDataException("Archive contains multiple RocksDB checkpoints. Select a single database.");
        if (atRoot) return extractDir;
        if (nested) return nestedPath;

        throw new InvalidDataException(
            "Archive does not contain a RocksDB checkpoint with CURRENT and MANIFEST files " +
            "at its root or under 'rocksdb'.");
    }

    private static void VerifyDatabase(string databasePath)
    {
        if (!RocksdbArchive.HasMetadata(databasePath))
            throw new InvalidDataException($"RocksDB checkpoint metadata is missing at '{databasePath}'.");

        try
        {
            var count = RocksDbKeyValueStore.VerifyCheckpoint(databasePath);
            Console.WriteLine($"  verified entries: {count}");
        }
        catch (Exception ex)
        {
            throw new IOException($"Database integrity check failed: {ex.Message}", ex);
        }
    }

    internal static string? InstallDatabase(string stagedDatabaseDir, string targetDir)
        => InstallAtPath(stagedDatabaseDir, Path.Combine(targetDir, "rocksdb"));

    private static void CheckDestination(string path)
    {
        if (File.Exists(path))
            throw new IOException($"Cannot restore over a file at '{path}'.");
        if (!Directory.Exists(path)) return;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
            (!File.Exists(Path.Combine(path, "CURRENT")) &&
             !Directory.EnumerateFiles(path, "MANIFEST-*").Any() &&
             Directory.EnumerateFileSystemEntries(path).Any()))
            throw new IOException($"Refusing to replace an unrecognized directory at '{path}'. Choose a fresh database path.");

        var lockPath = Path.Combine(path, "LOCK");
        if (OperatingSystem.IsMacOS() || !File.Exists(lockPath)) return;
        try
        {
            using var file = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            file.Lock(0, 1);
            file.Unlock(0, 1);
        }
        catch (IOException ex)
        {
            throw new IOException($"Cannot obtain the database lock at '{path}'. Stop the node before restoring.", ex);
        }
    }

    private static string? InstallAtPath(string stagedDatabaseDir, string targetDatabaseDir)
    {
        CheckDestination(targetDatabaseDir);
        string? preRestoreBackup = null;
        var existingMoved = false;
        var restoredInstalled = false;
        try
        {
            if (Directory.Exists(targetDatabaseDir))
            {
                preRestoreBackup = $"{targetDatabaseDir}.pre-restore-backup-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}";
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
                    Directory.Move(targetDatabaseDir, stagedDatabaseDir);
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
