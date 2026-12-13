using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace Neo.Hub.Deploy;

/// <summary>
/// <c>neo-hub-deploy verify</c> — confirm planned contracts have their build artifacts
/// on disk before an operator pipes them to a Neo wallet's deploy flow. Each step's
/// <c>.nef</c> + <c>.manifest.json</c> must exist; a missing artifact aborts the deploy
/// with a non-zero exit so CI scripts treat it as a hard fail. Operators that also want
/// post-deploy "is the contract live at the expected hash?" verification supply
/// <c>--live</c> (and optional <c>--report &lt;report.json&gt;</c>) to query <c>getversion</c>
/// and <c>getcontractstate</c> against <c>--rpc &lt;l1-url&gt;</c>.
/// </summary>
/// <remarks>
/// <para>
/// Exit codes:
/// </para>
/// <list type="bullet">
///   <item><description><c>0</c> — every step's nef + manifest are present (and live RPC checks passed when <c>--live</c> is set).</description></item>
///   <item><description><c>1</c> — caller error (missing <c>--rpc</c>, unreadable plan, or invalid <c>--report</c>).</description></item>
///   <item><description><c>2</c> — at least one step's nef/manifest is missing or live on-chain verification failed.</description></item>
/// </list>
/// </remarks>
public static class VerifyCommand
{
    /// <summary>Run the verify command. Public so tests can exercise it directly.</summary>
    public static Task<int> RunAsync(string[] args)
        => RunInternalAsync(args, rpcClientOverride: null);

    internal static async Task<int> RunInternalAsync(
        string[] args,
        LiveDeployCommand.ILiveRpcClient? rpcClientOverride)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!ArgUtil.ValidateOptions(args, ["--plan", "--rpc", "--report"], "--live")) return 1;
        var planPath = ArgUtil.Get(args, "--plan", "deploy-plan.json");
        var rpcUrl = ArgUtil.Get(args, "--rpc", "");
        var live = ArgUtil.HasFlag(args, "--live");
        var reportPath = ArgUtil.Get(args, "--report", "");
        if (string.IsNullOrEmpty(rpcUrl))
        {
            Console.Error.WriteLine("--rpc <url> is required");
            return 1;
        }
        if (!Uri.TryCreate(rpcUrl, UriKind.Absolute, out var rpcUri)
            || (rpcUri.Scheme != Uri.UriSchemeHttp && rpcUri.Scheme != Uri.UriSchemeHttps))
        {
            Console.Error.WriteLine("--rpc must be a valid HTTP(S) URL.");
            return 1;
        }
        var reportedRpc = LiveDeployCommand.RedactRpcEndpoint(rpcUri);

        if (!File.Exists(planPath))
        {
            Console.Error.WriteLine($"plan file not found: {planPath}");
            return 1;
        }

        DeployPlan plan;
        try
        {
            plan = DeployPlan.FromJson(File.ReadAllText(planPath));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"failed to parse {planPath}: {ex.Message}");
            return 1;
        }

        Dictionary<string, UInt160>? deployedHashes = null;
        if (!string.IsNullOrEmpty(reportPath))
        {
            if (!File.Exists(reportPath))
            {
                Console.Error.WriteLine($"report file not found: {reportPath}");
                return 1;
            }
            try
            {
                deployedHashes = LoadDeployedHashesFromReport(reportPath);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"failed to parse {reportPath}: {ex.Message}");
                return 1;
            }
        }

        var planDir = Path.GetDirectoryName(Path.GetFullPath(planPath)) ?? Directory.GetCurrentDirectory();
        Console.WriteLine($"Verifying {plan.Steps.Count} steps against {reportedRpc}...");
        var missing = 0;
        var resolvedArtifacts = new List<(string Name, string NefPath, string ManifestPath)>(plan.Steps.Count);
        foreach (var step in plan.Steps)
        {
            var nefPath = ResolveArtifactPath(planDir, step.NefPath);
            var manifestPath = ResolveArtifactPath(planDir, step.ManifestPath);
            var nefExists = File.Exists(nefPath);
            var manifestExists = File.Exists(manifestPath);
            var ok = nefExists && manifestExists;
            if (!ok) missing++;
            resolvedArtifacts.Add((step.Name, nefPath, manifestPath));
            Console.WriteLine($"  [{(ok ? "ok" : "missing")}] {step.Name}");
        }
        Console.WriteLine();
        Console.WriteLine($"  {plan.Steps.Count - missing} ok / {missing} missing of {plan.Steps.Count} total");
        if (missing != 0)
            return 2;

        if (!live)
        {
            await Task.Yield();
            return 0;
        }

        using var ownedRpc = rpcClientOverride is null ? new LiveDeployCommand.LiveRpcClient(rpcUrl) : null;
        var rpc = rpcClientOverride ?? ownedRpc!;
        try
        {
            _ = await rpc.CallAsync("getversion");
            if (deployedHashes is not null)
            {
                foreach (var (name, nefPath, manifestPath) in resolvedArtifacts)
                {
                    if (!deployedHashes.TryGetValue(name, out var expectedHash))
                    {
                        Console.Error.WriteLine($"  [report-missing] {name} is absent from deployment report");
                        return 2;
                    }
                    var remoteState = await LiveDeployCommand.TryGetContractStateAsync(rpc, expectedHash);
                    if (remoteState is null)
                    {
                        Console.Error.WriteLine($"  [live-missing] {name} at {expectedHash}");
                        return 2;
                    }
                    var nefBytes = await File.ReadAllBytesAsync(nefPath);
                    var manifestJson = await File.ReadAllTextAsync(manifestPath);
                    LiveDeployCommand.ValidateRemoteContractState(
                        name, expectedHash, nefBytes, manifestJson, remoteState.Value);
                    Console.WriteLine($"  [live-ok] {name} at {expectedHash}");
                }
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"live verification failed: {ex.Message}");
            return 2;
        }
    }

    private static Dictionary<string, UInt160> LoadDeployedHashesFromReport(string reportPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(reportPath));
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("deployment report root must be a JSON object");
        if (doc.RootElement.TryGetProperty("dryRun", out var dryRunEl)
            && dryRunEl.ValueKind == JsonValueKind.True)
        {
            throw new InvalidDataException("deployment report is a dry-run and cannot pass live verification");
        }
        if (!doc.RootElement.TryGetProperty("records", out var records)
            || records.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("deployment report is missing a valid 'records' array");
        }
        var hashes = new Dictionary<string, UInt160>(StringComparer.Ordinal);
        foreach (var record in records.EnumerateArray())
        {
            var category = record.TryGetProperty("category", out var c) ? c.GetString() : null;
            if (!string.Equals(category, "deploy", StringComparison.Ordinal))
                continue;
            var status = record.TryGetProperty("status", out var st) ? st.GetString() : null;
            if (!string.Equals(status, "deployed", StringComparison.Ordinal)
                && !string.Equals(status, "reused", StringComparison.Ordinal))
            {
                continue;
            }
            var name = record.TryGetProperty("name", out var n) ? n.GetString() : null;
            var hashStr = record.TryGetProperty("contractHash", out var h) ? h.GetString() : null;
            if (!string.IsNullOrWhiteSpace(name)
                && !string.IsNullOrWhiteSpace(hashStr)
                && UInt160.TryParse(hashStr, out var hash))
            {
                hashes[name] = hash;
            }
        }
        return hashes;
    }

    private static string ResolveArtifactPath(string planDir, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || File.Exists(path))
            return path;
        return Path.GetFullPath(Path.Combine(planDir, path));
    }
}
