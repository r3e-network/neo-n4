using System;

namespace Neo.L2.Devnet;

/// <summary>
/// Argument-parsing helpers for the in-process devnet runner. Public so unit tests
/// can exercise each flag's parsing + validation behavior directly without
/// subprocess-invoking the binary.
/// </summary>
/// <remarks>See doc.md §14.2 and §20.</remarks>
public static class DevnetArgs
{
    /// <summary>Validate the complete command before opening any persistent store.</summary>
    internal static int ParseBatchCount(string[] args)
    {
        int? count = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                if (count.HasValue || !int.TryParse(arg, out int number) || number < 0)
                    throw new ArgumentException($"Expected one non-negative batch count, got '{arg}'");
                count = number;
                continue;
            }

            var separator = arg.IndexOf('=');
            var name = separator < 0 ? arg : arg[..separator];
            if (name is not ("--config" or "--data-dir" or "--metrics-port" or "--executor"))
                throw new ArgumentException($"Unknown option '{name}'. Run neo-l2-devnet --help for usage.");
            if (!seen.Add(name))
                throw new ArgumentException($"Duplicate option '{name}'");
            var value = separator >= 0 ? arg[(separator + 1)..] : ++i < args.Length ? args[i] : null;
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"{name} requires a value");
            if (name == "--metrics-port" && !int.TryParse(value, out _))
                throw new ArgumentException("--metrics-port must be an integer from 0 to 65535");
            if (name == "--executor" && NormalizeExecutor(value) is null)
                throw new ArgumentException($"Unknown --executor '{value}'. Valid values: {ExecutorNames}.");
        }
        return count ?? 3;
    }

    private const string ExecutorNames = "reference, counter, riscv, neovm2-riscv, neovm, riscv2";

    private static string? NormalizeExecutor(string value) => value switch
    {
        "reference" or "counter" or "neovm" => value,
        "riscv" or "neovm2-riscv" or "riscv2" => "riscv",
        _ => null,
    };

    /// <summary>
    /// Parse <c>--metrics-port &lt;port&gt;</c>. Returns null when the flag is absent
    /// or the value is non-numeric. Throws <see cref="System.IO.InvalidDataException"/>
    /// for out-of-range ports (validated via <c>Neo.L2.Telemetry.PortValidator</c>) so
    /// a bogus port surfaces a clear error here instead of a stack trace from
    /// <c>IPEndPoint</c> construction deep in the wiring path.
    /// </summary>
    public static int? ParseMetricsPort(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (TryGetFlagValue(args, "--metrics-port", out var raw) && int.TryParse(raw, out var port))
            return Telemetry.PortValidator.Validate(port, "--metrics-port");
        return null;
    }

    /// <summary>Parse <c>--data-dir &lt;path&gt;</c>. Returns null when absent.</summary>
    public static string? ParseDataDir(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return TryGetFlagValue(args, "--data-dir", out var value) ? value : null;
    }

    /// <summary>Parse <c>--config &lt;path&gt;</c>. Returns null when absent.</summary>
    public static string? ParseConfigPath(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return TryGetFlagValue(args, "--config", out var value) ? value : null;
    }

    /// <summary>
    /// Parse <c>--executor &lt;kind&gt;</c>. Defaults to <c>reference</c> for legacy
    /// compatibility. Recognizes <c>reference</c> (no-op default) and <c>counter</c>
    /// (the <c>Sample.CounterChainExecutor</c> demo). Unknown values fall back to
    /// <c>reference</c> with a warning emitted to <c>Console.Error</c> so a typo
    /// doesn't silently swap executors.
    /// </summary>
    public static string ParseExecutor(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!TryGetFlagValue(args, "--executor", out var value))
            return "reference";
        if (NormalizeExecutor(value) is { } normalized) return normalized;
        Console.Error.WriteLine(
            $"--executor '{value}' not recognized; falling back to 'reference'. " +
            $"Valid values: {ExecutorNames}.");
        return "reference";
    }

    private static bool TryGetFlagValue(string[] args, string name, out string value)
    {
        var prefix = name + "=";
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == name && i + 1 < args.Length)
            {
                value = args[i + 1];
                return true;
            }
            if (args[i].StartsWith(prefix, StringComparison.Ordinal))
            {
                value = args[i][prefix.Length..];
                return true;
            }
        }
        value = string.Empty;
        return false;
    }
}
