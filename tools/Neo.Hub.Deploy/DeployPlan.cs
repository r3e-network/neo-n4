using Neo.Json;

namespace Neo.Hub.Deploy;

/// <summary>
/// Declarative description of what NeoHub (and optionally L2-native) contracts to deploy and
/// in what order, plus the <c>_deploy</c> parameters each contract expects.
/// </summary>
/// <remarks>
/// The deploy tool reads one of these from JSON, validates dependencies, then emits a deploy
/// bundle that a wallet-equipped runner consumes. Decoupling planning from signing keeps the
/// tool testable and avoids forcing a particular wallet dependency on the planner.
/// </remarks>
public sealed record DeployPlan
{
    /// <summary>The currently-supported plan format version. Bump together with FromJson's check.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Plan format version (currently <see cref="CurrentVersion"/>).</summary>
    public required int Version { get; init; }

    /// <summary>Human-readable network identifier (e.g. "neo-n3-testnet").</summary>
    public required string Network { get; init; }

    /// <summary>Contracts in deploy order.</summary>
    public required IReadOnlyList<DeployStep> Steps { get; init; }

    /// <summary>Encode to JSON.</summary>
    public string ToJson()
    {
        var obj = new JObject();
        obj["version"] = Version;
        obj["network"] = Network;
        var arr = new JArray();
        foreach (var s in Steps) arr.Add(s.ToJson());
        obj["steps"] = arr;
        return obj.ToString();
    }

    /// <summary>Parse from JSON.</summary>
    public static DeployPlan FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("deploy plan JSON is empty");
        var root = JToken.Parse(json);
        if (root is not JObject obj)
            throw new InvalidDataException("deploy plan root must be a JSON object");

        if (obj["version"] is not JNumber versionNum)
            throw new InvalidDataException("deploy plan 'version' must be an integer");
        var rawVersion = versionNum.AsNumber();
        if (!double.IsFinite(rawVersion) || rawVersion != Math.Truncate(rawVersion)
            || rawVersion < int.MinValue || rawVersion > int.MaxValue)
        {
            throw new InvalidDataException($"deploy plan 'version' is not a valid integer: {rawVersion}");
        }
        var version = (int)rawVersion;
        if (version != CurrentVersion)
            throw new InvalidDataException($"unsupported deploy-plan version {version}; expected {CurrentVersion}");

        if (obj["network"] is not JString networkStr || string.IsNullOrWhiteSpace(networkStr.AsString()))
            throw new InvalidDataException("deploy plan 'network' must be a non-empty string");
        if (obj["steps"] is not JArray stepsArr)
            throw new InvalidDataException("deploy plan 'steps' must be a JSON array");

        var steps = new DeployStep[stepsArr.Count];
        for (var i = 0; i < stepsArr.Count; i++)
        {
            if (stepsArr[i] is not JObject stepObj)
                throw new InvalidDataException($"deploy plan step[{i}] must be a JSON object");
            steps[i] = DeployStep.FromJson(stepObj);
        }
        return new DeployPlan { Version = version, Network = networkStr.AsString(), Steps = steps };
    }

    internal static void WriteAtomicText(string path, string content)
    {
        var fullPath = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        var tmp = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(tmp, content);
            File.Move(tmp, fullPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }
}

/// <summary>One contract-deploy step.</summary>
public sealed record DeployStep
{
    /// <summary>Symbolic name (used to reference this step from later steps' deploy data).</summary>
    public required string Name { get; init; }

    /// <summary>Path to the compiled <c>.nef</c> artifact (relative to plan file).</summary>
    public required string NefPath { get; init; }

    /// <summary>Path to the matching <c>.manifest.json</c>.</summary>
    public required string ManifestPath { get; init; }

    /// <summary>
    /// Deploy parameters as a JSON array. Strings of the form <c>$step:&lt;name&gt;</c> are
    /// resolved to the post-deploy contract hash of the named step before sending.
    /// </summary>
    public required JArray DeployData { get; init; }

    /// <summary>Symbolic dependencies — names of steps that must complete first.</summary>
    public required IReadOnlyList<string> DependsOn { get; init; }

    /// <summary>Encode to JSON.</summary>
    public JObject ToJson()
    {
        var obj = new JObject();
        obj["name"] = Name;
        obj["nefPath"] = NefPath;
        obj["manifestPath"] = ManifestPath;
        obj["deployData"] = DeployData;
        var deps = new JArray();
        foreach (var d in DependsOn) deps.Add(d);
        obj["dependsOn"] = deps;
        return obj;
    }

    /// <summary>Parse from JSON.</summary>
    public static DeployStep FromJson(JObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        if (obj["name"] is not JString nameStr || string.IsNullOrWhiteSpace(nameStr.AsString()))
            throw new InvalidDataException("deploy step 'name' must be a non-empty string");
        if (obj["nefPath"] is not JString nefStr || string.IsNullOrWhiteSpace(nefStr.AsString()))
            throw new InvalidDataException("deploy step 'nefPath' must be a non-empty string");
        if (obj["manifestPath"] is not JString manifestStr || string.IsNullOrWhiteSpace(manifestStr.AsString()))
            throw new InvalidDataException("deploy step 'manifestPath' must be a non-empty string");
        if (obj["deployData"] is not JArray deployData)
            throw new InvalidDataException("deploy step 'deployData' must be a JSON array");

        string[] depList;
        var depsToken = obj["dependsOn"];
        if (depsToken is null)
        {
            depList = Array.Empty<string>();
        }
        else if (depsToken is JArray depsArr)
        {
            depList = new string[depsArr.Count];
            for (var i = 0; i < depsArr.Count; i++)
            {
                if (depsArr[i] is not JString depStr || string.IsNullOrWhiteSpace(depStr.AsString()))
                    throw new InvalidDataException($"deploy step '{nameStr.AsString()}' dependsOn[{i}] must be a non-empty string");
                depList[i] = depStr.AsString();
            }
        }
        else
        {
            throw new InvalidDataException($"deploy step '{nameStr.AsString()}' 'dependsOn' must be a JSON array");
        }

        return new DeployStep
        {
            Name = nameStr.AsString(),
            NefPath = nefStr.AsString(),
            ManifestPath = manifestStr.AsString(),
            DeployData = deployData,
            DependsOn = depList,
        };
    }
}
