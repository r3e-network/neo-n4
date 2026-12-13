using System;

namespace Neo.Hub.Deploy;

internal static class ArgUtil
{
    // Reject ambiguous command lines before reading a wallet, contacting an RPC
    // endpoint or replacing a plan. Only named options are supported.
    public static bool ValidateOptions(string[] args, string[] values, params string[] flags)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var name = args[i];
            if (!flags.Contains(name) && !values.Contains(name))
            {
                var option = name.StartsWith("--", StringComparison.Ordinal) ? name.Split('=')[0] : $"at position {i + 1}";
                Console.Error.WriteLine($"Unexpected argument {option}. Run neo-hub-deploy --help for usage.");
                return false;
            }
            if (!seen.Add(name))
            {
                Console.Error.WriteLine($"Duplicate option {name}.");
                return false;
            }
            if (flags.Contains(name)) continue;
            if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal))
            {
                Console.Error.WriteLine($"{name} requires a value.");
                return false;
            }
        }
        return true;
    }

    public static bool HasDistinctOutput(string plan, string output)
    {
        if (plan.Length == 0) return true;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        try
        {
            if (!string.Equals(Path.GetFullPath(plan), Path.GetFullPath(output), comparison)) return true;
            Console.Error.WriteLine("--plan and --output must identify different files.");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            Console.Error.WriteLine($"Invalid --plan or --output path. {ex.Message}");
        }
        return false;
    }

    public static string Get(string[] args, string name, string defaultValue)
    {
        ArgumentNullException.ThrowIfNull(args);
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == name) return args[i + 1];
        }

        return defaultValue;
    }

    public static bool HasFlag(string[] args, string name)
    {
        ArgumentNullException.ThrowIfNull(args);
        foreach (var arg in args)
        {
            if (string.Equals(arg, name, StringComparison.Ordinal)) return true;
        }

        return false;
    }
}
