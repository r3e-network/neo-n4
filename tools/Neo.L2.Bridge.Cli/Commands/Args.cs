using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Numerics;
using Neo.L2.Sdk;

namespace Neo.L2.Bridge.Cli.Commands;

/// <summary>
/// Shared argument-parsing helpers. Every subcommand surfaces parse errors via
/// <see cref="Console.Error"/> + returns <see langword="null"/> so the caller can
/// fail with the right exit code without scattering try/catch.
/// </summary>
internal static class Args
{
    /// <summary>Validate options that each take exactly one value, in either supported syntax.</summary>
    public static bool ValidateValueOptions(string[] args, params string[] allowed)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            var equals = token.IndexOf('=');
            var name = equals < 0 ? token : token[..equals];
            if (Array.IndexOf(allowed, name) < 0)
            {
                Console.Error.WriteLine($"Unknown option '{name}'.");
                return false;
            }
            if (!seen.Add(name))
            {
                Console.Error.WriteLine($"Duplicate option {name}.");
                return false;
            }
            var value = equals >= 0 ? token[(equals + 1)..] : ++i < args.Length ? args[i] : null;
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal))
            {
                Console.Error.WriteLine($"Missing value for {name}.");
                return false;
            }
        }
        return true;
    }

    public static L2RpcClient? CreateClient(string endpoint, uint chainId, HttpClient? httpClient)
    {
        if (chainId == 0)
        {
            Console.Error.WriteLine("--chain-id must be positive. Chain 0 is reserved for L1.");
            return null;
        }
        var uri = ParseEndpoint(endpoint);
        return uri is null ? null : new L2RpcClient(uri, chainId, httpClient);
    }

    public static Uri? ParseEndpoint(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
        {
            Console.Error.WriteLine("Use an absolute HTTP or HTTPS RPC URL without user information or a fragment.");
            return null;
        }
        return uri;
    }

    public static bool TryGetWithdrawalRoot(string[] args, out UInt256? root)
    {
        root = null;
        if (Get(args, "--withdrawal-root") is null) return true;
        root = RequireUInt256(args, "--withdrawal-root");
        if (root is null) return false;
        if (root != UInt256.Zero) return true;
        Console.Error.WriteLine("--withdrawal-root must be non-zero.");
        return false;
    }

    public static string? Get(string[] args, string name)
    {
        var prefix = name + "=";
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--") break;
            if (arg == name && i + 1 < args.Length) return args[i + 1];
            if (arg.StartsWith(prefix, StringComparison.Ordinal)) return arg[prefix.Length..];
        }
        return null;
    }

    public static string? RequireString(string[] args, string name)
    {
        var v = Get(args, name);
        if (v is null) Console.Error.WriteLine($"❌ missing {name}");
        return v;
    }

    public static UInt160? RequireUInt160(string[] args, string name)
    {
        var raw = RequireString(args, name);
        if (raw is null) return null;
        try { return UInt160.Parse(raw); }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"❌ {name} '{raw}' is not a valid UInt160: {ex.Message}");
            return null;
        }
    }

    public static UInt256? RequireUInt256(string[] args, string name)
    {
        var raw = RequireString(args, name);
        if (raw is null) return null;
        try { return UInt256.Parse(raw); }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"❌ {name} '{raw}' is not a valid UInt256: {ex.Message}");
            return null;
        }
    }

    public static uint? RequireUInt(string[] args, string name)
    {
        var raw = RequireString(args, name);
        if (raw is null) return null;
        if (!uint.TryParse(raw, out var v))
        {
            Console.Error.WriteLine($"❌ {name} '{raw}' is not a valid uint");
            return null;
        }
        return v;
    }

    public static ulong? RequireULong(string[] args, string name)
    {
        var raw = RequireString(args, name);
        if (raw is null) return null;
        if (!ulong.TryParse(raw, out var v))
        {
            Console.Error.WriteLine($"❌ {name} '{raw}' is not a valid ulong");
            return null;
        }
        return v;
    }

    public static BigInteger? RequireBigInteger(string[] args, string name)
    {
        var raw = RequireString(args, name);
        if (raw is null) return null;
        if (!BigInteger.TryParse(raw, out var v))
        {
            Console.Error.WriteLine($"❌ {name} '{raw}' is not a valid integer");
            return null;
        }
        if (v < 0)
        {
            Console.Error.WriteLine($"❌ {name} must be non-negative, got {v}");
            return null;
        }
        return v;
    }
}
