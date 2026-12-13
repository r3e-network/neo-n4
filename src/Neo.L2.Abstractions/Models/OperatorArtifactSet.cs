using System.Text.Json;

namespace Neo.L2;

/// <summary>Collect and check all deployment artifacts before installing missing files.</summary>
internal sealed class OperatorArtifactSet
{
    private readonly string _directory;
    private readonly List<string> _pluginRoots = ["Plugins"];
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);

    public OperatorArtifactSet(string directory, bool initializeNodePlugins)
    {
        _directory = Path.GetFullPath(directory);
        foreach (var node in new[] { "node", "batcher-node" })
        {
            var root = Path.Combine(node, "Plugins");
            if (initializeNodePlugins || Directory.Exists(Path.Combine(_directory, root)))
                _pluginRoots.Add(root);
        }
    }

    public void Add(string relative, string json) => _files.Add(relative, json);

    public void AddPlugin(string name, string json)
    {
        foreach (var root in _pluginRoots)
        {
            Add(Path.Combine(root, name, "config.json"), json);
            Add(Path.Combine(root, name, "config.from-deploy.json"), json);
        }
    }

    public IReadOnlyList<string> Install()
    {
        var missing = new List<(string Path, string Json)>();
        foreach (var (relative, json) in _files)
        {
            var path = Path.Combine(_directory, relative);
            if (Directory.Exists(path))
                throw new IOException($"Expected a deployment file but found a directory at '{path}'.");
            if (!File.Exists(path))
            {
                missing.Add((path, json));
                continue;
            }
            if (!Matches(path, json))
                throw new IOException($"Refusing to overwrite different deployment settings at '{path}'. " +
                    "Generate the deployment in a separate chain directory and review the differences.");
        }

        var directories = NeoHubDeployReport.EnsureSettlementStoreDirectories(_directory);
        var staged = new List<(string Temporary, string Destination)>();
        try
        {
            // Stage everything first so a write failure cannot expose truncated JSON.
            foreach (var (path, json) in missing)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + $".tmp-{Guid.NewGuid():N}";
                using var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                staged.Add((temp, path));
                using var writer = new StreamWriter(stream);
                writer.Write(json);
            }

            foreach (var (temp, path) in staged)
                File.Move(temp, path, overwrite: false);
        }
        finally
        {
            foreach (var (temp, _) in staged)
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return [.. directories.Select(d => d + Path.DirectorySeparatorChar), .. _files.Keys];
    }

    private static bool Matches(string path, string json)
    {
        var existing = File.ReadAllText(path);
        if (string.Equals(existing, json, StringComparison.Ordinal)) return true;
        try
        {
            using var current = JsonDocument.Parse(existing, L2ChainConfigJsonReader.DocumentOptions);
            using var expected = JsonDocument.Parse(json);
            return JsonElement.DeepEquals(current.RootElement, expected.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
