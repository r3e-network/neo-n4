using System;
using System.IO;
using Neo.L2;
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
        public uint RetentionDays { get; set; }
    }

    public static int Run(string[] args)
    {
        if (!ArgUtil.ValidateOptions(args, ["--node-data-dir", "--database-dir", "--backup-dir", "--retention-days"]))
            return 1;
        var retentionDaysArg = ArgUtil.Get(args, "--retention-days", "30");
        if (!uint.TryParse(retentionDaysArg, out var retentionDays))
        {
            Console.Error.WriteLine($"--retention-days must be a non-negative integer, got '{retentionDaysArg}'");
            return 1;
        }
        string? tempSnapshotDir = null;
        string? tempArchivePath = null;
        string? tempManifestPath = null;
        string? tempDigestPath = null;
        try
        {
            var rocksDbPath = RocksdbArchive.DatabasePath(args, "--node-data-dir");
            var backupDir = Path.GetFullPath(ArgUtil.Get(args, "--backup-dir", "./backups"));
            RocksdbArchive.RequireSeparatePath(rocksDbPath, backupDir);
            if (!RocksdbArchive.HasMetadata(rocksDbPath))
                throw new InvalidDataException($"Expected CURRENT and MANIFEST-* at '{rocksDbPath}'. " +
                    "Use --database-dir for a database such as data/state.");

            Directory.CreateDirectory(backupDir);
            var manifestPath = Path.Combine(backupDir, "manifest.json");
            if (Directory.Exists(manifestPath))
                throw new IOException($"Expected a file at '{manifestPath}'.");
            if (File.Exists(manifestPath))
            {
                using var existing = JsonDocument.Parse(File.ReadAllText(manifestPath), L2ChainConfigJsonReader.DocumentOptions);
                var root = existing.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("Version", out var version) || version.ValueKind != JsonValueKind.String ||
                    !version.ValueEquals("1.0") ||
                    !root.TryGetProperty("ArchivePath", out var archive) || archive.ValueKind != JsonValueKind.String ||
                    !root.TryGetProperty("SourceDirectory", out var source) || source.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException($"Unrecognized backup manifest at '{manifestPath}'. Use a separate backup directory.");
            }
            tempSnapshotDir = Path.Combine(backupDir, $".rocksdb-snapshot-{Guid.NewGuid():N}");
            var archiveName = $"backup-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}.zip";
            var archivePath = Path.Combine(backupDir, archiveName);
            tempArchivePath = archivePath + ".tmp";

            Console.WriteLine("Creating RocksDB backup...");
            Console.WriteLine($"  source: {rocksDbPath}");
            Console.WriteLine($"  destination: {archivePath}");
            Console.WriteLine("  The node must be stopped; RocksDB permits only one open writer.");

            Console.WriteLine("  creating native checkpoint...");
            using (var store = RocksDbKeyValueStore.OpenExisting(rocksDbPath))
            {
                store.CreateSnapshotAsync(tempSnapshotDir).GetAwaiter().GetResult();
            }
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(tempSnapshotDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            Console.WriteLine("  verifying checkpoint...");
            var entries = RocksDbKeyValueStore.VerifyCheckpoint(tempSnapshotDir);
            Console.WriteLine($"  verified entries: {entries}");

            Console.WriteLine("  compressing archive...");
            var digest = RocksdbArchive.Compress(tempSnapshotDir, tempArchivePath);
            var digestPath = archivePath + ".sha256";
            tempDigestPath = digestPath + ".tmp";
            WriteMetadata(tempDigestPath, digest + Environment.NewLine);

            var manifest = new BackupManifest
            {
                SourceDirectory = Path.GetFullPath(rocksDbPath),
                ArchivePath = archivePath,
                RetentionDays = retentionDays
            };
            var manifestJson = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
            tempManifestPath = manifestPath + $".tmp-{Guid.NewGuid():N}";
            WriteMetadata(tempManifestPath, manifestJson);

            File.Move(tempDigestPath, digestPath);
            tempDigestPath = null;
            try
            {
                File.Move(tempArchivePath, archivePath);
                tempArchivePath = null;
            }
            catch
            {
                File.Delete(digestPath);
                throw;
            }
            try
            {
                File.Move(tempManifestPath, manifestPath, overwrite: true);
                tempManifestPath = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Archive and checksum published at '{archivePath}', " +
                    $"but the latest manifest could not be updated: {ex.Message}");
                return 1;
            }

            var size = new FileInfo(archivePath).Length / 1024.0;

            Console.WriteLine("✓ Backup completed successfully");
            Console.WriteLine($"  archive: {archivePath} ({size:F2} KB)");
            Console.WriteLine($"  SHA-256: {digest}");
            Console.WriteLine($"  retention: {retentionDays} days (metadata only, no archives deleted)");
            Console.WriteLine();
            Console.WriteLine($"Restore with: neo-stack rocksdb-restore --snapshot-file {ArgUtil.QuotePath(archivePath)} " +
                $"--expected-sha256 {digest} --database-dir <destination-database>");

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
            try { if (tempDigestPath is not null) File.Delete(tempDigestPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            try { if (tempManifestPath is not null && File.Exists(tempManifestPath)) File.Delete(tempManifestPath); }
            catch { /* Ignore cleanup */ }
            try { if (tempArchivePath is not null && File.Exists(tempArchivePath)) File.Delete(tempArchivePath); }
            catch { /* Ignore cleanup */ }
            try { if (tempSnapshotDir is not null && Directory.Exists(tempSnapshotDir)) Directory.Delete(tempSnapshotDir, recursive: true); }
            catch { /* Ignore cleanup */ }
        }
    }

    private static void WriteMetadata(string path, string text)
    {
        using var stream = RocksdbArchive.CreatePrivateFile(path);
        using var writer = new StreamWriter(stream);
        writer.Write(text);
        writer.Flush();
        stream.Flush(flushToDisk: true);
    }
}
