using System;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using Neo.L2.Persistence;

namespace Neo.Stack.Cli.Commands;

/// <summary>
/// <c>rocksdb-backup</c> — creates compressed snapshot backups of RocksDB data directories.
/// </summary>
internal static class RocksdbBackupCommand
{
    private sealed class BackupManifest
    {
        public string Version => "1.0";
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
        public string SourceDirectory { get; set; } = null!;
        public long BlockHeight { get; set; }
        public string ArchivePath { get; set; } = null!;
        public int RetentionDays { get; set; } = 30;
    }

    public static int Run(string[] args)
    {
        var nodeDataDir = ArgUtil.Get(args, "--node-data-dir", "");
        var backupDir = ArgUtil.Get(args, "--backup-dir", "./backups");
        var retentionDaysArg = ArgUtil.Get(args, "--retention-days", "30");

        if (!uint.TryParse(retentionDaysArg, out var retentionDays))
        {
            Console.Error.WriteLine($"--retention-days must be a non-negative integer, got '{retentionDaysArg}'");
            return 1;
        }
        var retentionDaysInt = (int)Math.Min(retentionDays, int.MaxValue);

        if (string.IsNullOrWhiteSpace(nodeDataDir) || string.IsNullOrWhiteSpace(backupDir))
        {
            Console.Error.WriteLine("Usage: neo-stack rocksdb-backup --node-data-dir <path> --backup-dir <path> [--retention-days <N>]");
            return 1;
        }

        if (!Directory.Exists(nodeDataDir))
        {
            Console.Error.WriteLine($"Error: Data directory does not exist: {nodeDataDir}");
            return 1;
        }

        var rocksDbPath = Path.Combine(nodeDataDir, "rocksdb");
        if (!Directory.Exists(rocksDbPath))
        {
            Console.Error.WriteLine($"Error: RocksDB directory not found at {rocksDbPath}");
            return 1;
        }
        if (!File.Exists(Path.Combine(rocksDbPath, "CURRENT"))
            || Directory.GetFiles(rocksDbPath, "MANIFEST-*", SearchOption.TopDirectoryOnly).Length == 0)
        {
            Console.Error.WriteLine(
                $"Error: RocksDB metadata not found at {rocksDbPath}. " +
                "Expected CURRENT and MANIFEST-*; refusing to create or back up a new empty database.");
            return 1;
        }

        string? tempSnapshotDir = null;
        string? tempArchivePath = null;
        string? tempManifestPath = null;
        try
        {
            Directory.CreateDirectory(backupDir);
            tempSnapshotDir = Path.Combine(backupDir, $".rocksdb-snapshot-{Guid.NewGuid():N}");
            var archiveName = $"backup-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}.zip";
            var archivePath = Path.Combine(backupDir, archiveName);
            tempArchivePath = archivePath + ".tmp";

            Console.WriteLine("Creating RocksDB backup...");
            Console.WriteLine($"  source: {rocksDbPath}");
            Console.WriteLine($"  destination: {archivePath}");
            Console.WriteLine("  The node must be stopped; RocksDB permits only one open writer.");

            Console.WriteLine("  creating native checkpoint...");
            using (var store = new RocksDbKeyValueStore(rocksDbPath))
            {
                store.CreateSnapshotAsync(tempSnapshotDir).GetAwaiter().GetResult();
            }
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(tempSnapshotDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            Console.WriteLine("  verifying checkpoint...");
            using (var snapshot = new RocksDbKeyValueStore(tempSnapshotDir))
            {
                _ = snapshot.Count;
            }

            Console.WriteLine("  compressing archive...");
            ZipFile.CreateFromDirectory(tempSnapshotDir, tempArchivePath, CompressionLevel.Optimal, false);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(tempArchivePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tempArchivePath, archivePath);
            tempArchivePath = null;

            var manifest = new BackupManifest
            {
                SourceDirectory = Path.GetFullPath(rocksDbPath),
                ArchivePath = archivePath,
                RetentionDays = retentionDaysInt
            };
            var manifestJson = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
            var manifestPath = Path.Combine(backupDir, "manifest.json");
            tempManifestPath = manifestPath + $".tmp-{Guid.NewGuid():N}";
            File.WriteAllText(tempManifestPath, manifestJson);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(tempManifestPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tempManifestPath, manifestPath, overwrite: true);
            tempManifestPath = null;

            if (retentionDaysInt > 0)
            {
                var cutoffUtc = DateTime.UtcNow.AddDays(-retentionDaysInt);
                foreach (var oldBackup in Directory.GetFiles(backupDir, "backup-*.zip", SearchOption.TopDirectoryOnly))
                {
                    if (string.Equals(Path.GetFullPath(oldBackup), Path.GetFullPath(archivePath), StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (File.GetCreationTimeUtc(oldBackup) < cutoffUtc && File.GetLastWriteTimeUtc(oldBackup) < cutoffUtc)
                    {
                        try { File.Delete(oldBackup); }
                        catch { /* Ignore best-effort retention cleanup errors */ }
                    }
                }
            }

            var size = new FileInfo(archivePath).Length / 1024.0;

            Console.WriteLine("✓ Backup completed successfully");
            Console.WriteLine($"  archive: {archivePath} ({size:F2} KB)");
            Console.WriteLine($"  retention: {retentionDaysInt} days");
            Console.WriteLine();
            Console.WriteLine($"Restore with: neo-stack rocksdb-restore --snapshot-file {archivePath} --target-dir <path>");

            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Backup failed: {ex.Message}");
            if (ex.InnerException != null)
            {
                Console.Error.WriteLine($"  inner: {ex.InnerException.Message}");
            }
            return 1;
        }
        finally
        {
            try { if (tempManifestPath is not null && File.Exists(tempManifestPath)) File.Delete(tempManifestPath); }
            catch { /* Ignore cleanup */ }
            try { if (tempArchivePath is not null && File.Exists(tempArchivePath)) File.Delete(tempArchivePath); }
            catch { /* Ignore cleanup */ }
            try { if (tempSnapshotDir is not null && Directory.Exists(tempSnapshotDir)) Directory.Delete(tempSnapshotDir, recursive: true); }
            catch { /* Ignore cleanup */ }
        }
    }
}
