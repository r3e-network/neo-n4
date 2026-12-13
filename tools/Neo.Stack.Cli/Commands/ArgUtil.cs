using System;

namespace Neo.Stack.Cli.Commands;

internal static class ArgUtil
{
    // Creation and initialization must validate the complete command before writing files.
    public static bool ValidateOptions(string[] args, string[] values, params string[] switches)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            var separator = arg.IndexOf('=');
            var key = separator < 0 ? arg : arg[..separator];
            if (!seen.Add(key))
            {
                Console.Error.WriteLine($"Duplicate option '{key}'.");
                return false;
            }
            if (switches.Contains(key))
            {
                if (separator < 0) continue;
                Console.Error.WriteLine($"'{key}' does not take a value.");
                return false;
            }
            if (!values.Contains(key))
            {
                Console.Error.WriteLine($"Unexpected argument '{key}'. Run neo-stack --help for usage.");
                return false;
            }
            var value = separator >= 0 ? arg[(separator + 1)..] : ++i < args.Length ? args[i] : null;
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal))
            {
                Console.Error.WriteLine($"'{key}' requires a value.");
                return false;
            }
        }
        return true;
    }

    // Use literal argument quoting for the PowerShell and POSIX examples printed by the CLI.
    public static string QuotePath(string path)
    {
        if (path.All(c => char.IsLetterOrDigit(c) || c is '/' or '.' or '_' or '-' or ':' or '\\'))
            return path;
        return "'" + path.Replace("'", OperatingSystem.IsWindows() ? "''" : "'\\''") + "'";
    }

    public static string Get(string[] args, string name, string defaultValue)
    {
        var prefix = name + "=";
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--") break;
            if (arg == name && i + 1 < args.Length) return args[i + 1];
            if (arg.StartsWith(prefix, StringComparison.Ordinal)) return arg[prefix.Length..];
        }
        return defaultValue;
    }

    public static bool HasOption(string[] args, string name)
    {
        var prefix = name + "=";
        foreach (var arg in args)
        {
            if (arg == "--") break;
            if (arg == name || arg.StartsWith(prefix, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    public static bool HasFlag(string[] args, string name)
    {
        foreach (var a in args)
        {
            if (a == "--") break;
            if (a == name) return true;
        }
        return false;
    }

    public static string FirstNonEmpty(string preferred, string fallback)
        => preferred.Length > 0 ? preferred : fallback;
}
