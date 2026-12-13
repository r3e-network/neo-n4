using System;
using System.IO;
using System.Linq;

namespace Neo.Hub.Deploy;

/// <summary>
/// <c>neo-hub-deploy plan</c> — read a <see cref="DeployPlan"/> JSON, topologically
/// sort + resolve <c>$step:&lt;name&gt;</c> placeholders against deterministic
/// per-name stub hashes, and emit a <see cref="DeployBundle"/> preview.
/// Validate the post-deployment checklist before publishing the bundle.
/// </summary>
/// <remarks>
/// Exit codes: 0 on success, 1 on caller error (missing/unparseable plan,
/// unwriteable output, plan resolution failure — cycle, missing dependency,
/// duplicate step name).
/// </remarks>
public static class PlanCommand
{
    /// <summary>Run the plan subcommand. Public so tests can exercise it directly.</summary>
    public static int Run(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!ArgUtil.ValidateOptions(args, ["--plan", "--output"])) return 1;
        var planPath = ArgUtil.Get(args, "--plan", "deploy-plan.json");
        var output = ArgUtil.Get(args, "--output", "deploy-bundle.json");

        if (!ArgUtil.HasDistinctOutput(planPath, output)) return 1;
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

        DeployBundle bundle;
        string[] postActions;
        try
        {
            bundle = DeployPlanner.Plan(plan, DeterministicStubHash);
            postActions = ScaffoldPlan.PostDeployActions(bundle).ToArray();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"plan resolution failed: {ex.Message}");
            return 1;
        }

        try
        {
            DeployPlan.WriteAtomicText(output, bundle.ToJson());
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"failed to write {output}: {ex.Message}");
            return 1;
        }

        Console.WriteLine($"Resolved {bundle.Invocations.Count} invocations → {output}");
        Console.WriteLine($"  network: {bundle.Network}");
        Console.WriteLine();
        Console.WriteLine("⚠ Hashes are deterministic stubs — resolve actual contract hashes before signing any deployment.");
        Console.WriteLine();

        if (postActions.Length > 0)
        {
            Console.WriteLine("Required post-deploy actions:");
            foreach (var a in postActions) Console.WriteLine($"  - {a}");
        }
        return 0;
    }

    private static UInt160 DeterministicStubHash(string stepName)
    {
        var digest = Neo.Cryptography.Crypto.Hash160(
            System.Text.Encoding.UTF8.GetBytes("neo-hub-deploy:" + stepName));
        return new UInt160(digest);
    }
}
