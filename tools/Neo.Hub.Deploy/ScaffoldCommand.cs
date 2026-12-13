using System;
using System.IO;

namespace Neo.Hub.Deploy;

/// <summary>
/// <c>neo-hub-deploy scaffold</c> — write a starter <see cref="DeployPlan"/> JSON
/// covering the canonical NeoHub production bundle.
/// The output is operator-editable JSON;
/// operators replace the owner, council and threshold placeholders before piping it
/// through <c>plan</c>.
/// </summary>
/// <remarks>
/// Exit codes: 0 on success, 1 on caller error (unwriteable output path).
/// </remarks>
public static class ScaffoldCommand
{
    /// <summary>Run the scaffold subcommand. Public so tests can exercise it directly.</summary>
    public static int Run(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!ArgUtil.ValidateOptions(args, ["--output"])) return 1;
        var output = ArgUtil.Get(args, "--output", "deploy-plan.json");
        DeployPlan plan;
        try
        {
            plan = ScaffoldPlan.Default();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"failed to build default plan: {ex.Message}");
            return 1;
        }

        try
        {
            DeployPlan.WriteAtomicText(output, plan.ToJson());
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"failed to write {output}: {ex.Message}");
            return 1;
        }

        Console.WriteLine($"Wrote starter plan to {output}");
        Console.WriteLine($"  steps: {plan.Steps.Count}");
        return 0;
    }
}
