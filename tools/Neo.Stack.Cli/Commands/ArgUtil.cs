using System;

namespace Neo.Stack.Cli.Commands;

internal static class ArgUtil
{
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
