using System.IO.Compression;
using System.Security.Cryptography;

namespace Neo.Stack.Cli.Commands;

internal static class RocksdbArchive
{
    internal const int MaxEntries = 100_000;
    internal const long MaxBytes = 64L * 1024 * 1024 * 1024;

    internal static string DatabasePath(string[] args, string parentOption)
    {
        var parent = ArgUtil.Get(args, parentOption, "");
        var exact = ArgUtil.Get(args, "--database-dir", "");
        if ((parent.Length == 0) == (exact.Length == 0))
            throw new ArgumentException($"Specify exactly one of {parentOption} <node-path> or --database-dir <database-path>.");
        if (parent.Length > 0 && File.Exists(Path.Combine(parent, "CURRENT")))
            throw new ArgumentException($"'{parent}' appears to be a database. Use --database-dir for its exact path.");
        var path = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(exact.Length > 0 ? exact : Path.Combine(parent, "rocksdb")));
        if (Path.GetDirectoryName(path) is null)
            throw new ArgumentException("The database directory cannot be a filesystem root.");
        if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new ArgumentException($"Use the actual database directory instead of a link: '{path}'.");
        return path;
    }

    internal static void RequireSeparatePath(string database, string path)
    {
        var relative = Path.GetRelativePath(database, path);
        if (!Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException($"Backup storage must be outside the database directory '{database}'.");
    }

    internal static bool HasMetadata(string path) =>
        File.Exists(Path.Combine(path, "CURRENT")) &&
        Directory.EnumerateFiles(path, "MANIFEST-*", SearchOption.TopDirectoryOnly).Any();

    internal static string Compress(string directory, string path)
    {
        long bytes = 0;
        var count = 0;
        foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        {
            if (item is FileInfo file) bytes = checked(bytes + file.Length);
            if (++count > MaxEntries || bytes > MaxBytes)
                throw new InvalidDataException($"Checkpoint exceeds the restore limit of {MaxEntries} entries or {MaxBytes} bytes.");
        }

        using var output = CreatePrivateFile(path);
        using var sha = SHA256.Create();
        using (var stream = new CryptoStream(output, sha, CryptoStreamMode.Write, leaveOpen: true))
            ZipFile.CreateFromDirectory(directory, stream, CompressionLevel.Optimal, includeBaseDirectory: false);
        output.Flush(flushToDisk: true);
        return Convert.ToHexStringLower(sha.Hash!);
    }

    internal static FileStream CreatePrivateFile(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    internal static void VerifyDigest(FileStream archive, string expected)
    {
        var sidecar = archive.Name + ".sha256";
        string? recorded = null;
        if (File.Exists(sidecar))
        {
            if (new FileInfo(sidecar).Length > 128)
                throw new InvalidDataException($"Invalid SHA-256 file '{sidecar}'.");
            recorded = File.ReadAllText(sidecar).Trim();
            if (recorded.Length != 64 || !recorded.All(Uri.IsHexDigit))
                throw new InvalidDataException($"Invalid SHA-256 file '{sidecar}'.");
        }
        if (expected.Length == 0 && recorded is null)
        {
            Console.WriteLine("  No archive SHA-256 supplied. Checking the legacy RocksDB checkpoint directly.");
            return;
        }
        if (expected.Length != 0 && (expected.Length != 64 || !expected.All(Uri.IsHexDigit)))
            throw new ArgumentException("--expected-sha256 requires 64 hexadecimal digits.");

        var actual = Convert.ToHexStringLower(SHA256.HashData(archive));
        if ((recorded is not null && !actual.Equals(recorded, StringComparison.OrdinalIgnoreCase)) ||
            (expected.Length != 0 && !actual.Equals(expected, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Snapshot SHA-256 mismatch. Check the archive and its recorded digest.");
        archive.Position = 0;
        Console.WriteLine($"  verified SHA-256: {actual}");
    }
}
