using Neo.Stack.Cli.Commands;

namespace Neo.Stack.Cli.UnitTests;

/// <summary>
/// The single assertion behind the three guards that pin "a shipped template or sample is internally
/// consistent": <c>create-chain</c> per template, <c>new-l2</c> per template, and the walk over
/// <c>samples/*.config.json</c>.
/// </summary>
internal static class ShippedConfigWarningPolicy
{
    public static IEnumerable<object[]> Templates =>
        TemplateCatalog.All.Select(template => new object[] { template.Name });

    public static void AssertConsistent(string name, string output)
    {
        Assert.IsFalse(output.Contains("⚠"), $"{name} emits a cross-field warning. Output: {output}");
        StringAssert.Contains(output, "Default NeoHub verifier", $"{name} must have a supported proof route.");
    }
}
