using System;
using System.IO;

namespace Neo.L2.Devnet;

/// <summary>
/// §16.2 security-label dimensions read from an operator's <c>chain.config.json</c>
/// (typically a <c>neo-stack create-chain --template &lt;X&gt;</c> output) and applied
/// to the devnet's <c>Neo.Plugins.L2.InMemoryL2RpcStore</c> and proof route. Defaults match
/// the NeoFS-backed defaults; operators supply <c>--config</c> to preview a
/// template-specific label end-to-end.
/// </summary>
/// <remarks>See doc.md §14.2 and §16.2.</remarks>
public readonly record struct DevnetLabelOverrides(
    SecurityLevel SecurityLevel,
    ProofType ProofKind,
    DAMode DAMode,
    bool GatewayEnabled,
    SequencerModel Sequencer,
    ExitModel Exit)
{
    /// <summary>
    /// Devnet defaults (matches <c>InMemoryL2RpcStore</c> sane defaults — Optimistic / NeoFS / DbftCommittee / Permissionless / gateway off). The proof kind is the floor route
    /// <see cref="ProofRouting.AcceptedProofTypes"/> allows for the default label, so the
    /// label and the commitment never disagree even without a config.
    /// </summary>
    public static DevnetLabelOverrides Defaults { get; } = new(
        SecurityLevel.Optimistic, ProofType.Optimistic, DAMode.NeoFS, false,
        SequencerModel.DbftCommittee, ExitModel.Permissionless)
    {
        ChainId = 1001,
    };

    /// <summary>L2 chainId from config (default 1001).</summary>
    public uint ChainId { get; init; } = 1001;

    /// <summary>
    /// Read the §16.2 label overrides from <paramref name="configPath"/>. When
    /// <paramref name="configPath"/> is null, returns <see cref="Defaults"/>. When the
    /// file doesn't exist or is malformed, emits a warning to <c>Console.Error</c> +
    /// returns <see cref="Defaults"/> — devnet should still run rather than abort, so
    /// an operator hits a clear "falling back" diagnostic instead of a stack trace.
    /// </summary>
    public static DevnetLabelOverrides ReadFromConfig(string? configPath) =>
        ReadFromConfig(configPath, requireReadable: false);

    internal static DevnetLabelOverrides ReadFromConfig(string? configPath, bool requireReadable)
    {
        if (configPath is null) return Defaults;

        if (!File.Exists(configPath))
        {
            if (requireReadable) throw new FileNotFoundException($"--config '{configPath}' not found");
            Console.Error.WriteLine($"--config '{configPath}' not found; falling back to defaults");
            return Defaults;
        }
        try
        {
            var json = File.ReadAllText(configPath);
            using var doc = System.Text.Json.JsonDocument.Parse(json, L2ChainConfigJsonReader.DocumentOptions);
            var root = doc.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object)
                throw new InvalidOperationException($"expected JSON object root, got {root.ValueKind}");

            // A partial preview may omit labels. Explicit CLI values must be valid.
            T Label<T>(string field, T fallback) where T : struct, Enum
            {
                if (!requireReadable) return ParseEnumOrDefault(root, field, fallback);
                return root.TryGetProperty(field, out _)
                    ? L2ChainConfigJsonReader.ParseEnum<T>(root, field)
                    : fallback;
            }

            var chainId = Defaults.ChainId;
            if (root.TryGetProperty("chainId", out var cid))
            {
                if (cid.ValueKind != System.Text.Json.JsonValueKind.Number || !cid.TryGetUInt32(out chainId) || chainId == 0)
                    throw new InvalidOperationException($"chainId must be a positive unsigned 32-bit integer, got {cid}");
            }
            var securityLevel = Label("securityLevel", Defaults.SecurityLevel);
            var gatewayEnabled = false;
            if (root.TryGetProperty("gatewayEnabled", out var ge))
            {
                if (ge.ValueKind is not (System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False))
                    throw new InvalidOperationException($"gatewayEnabled must be a JSON boolean, got {ge.ValueKind}");
                gatewayEnabled = ge.GetBoolean();
            }
            return new DevnetLabelOverrides(
                securityLevel,
                Label("proofType", FloorRoute(securityLevel)),
                Label("daMode", Defaults.DAMode),
                gatewayEnabled,
                Label("sequencerModel", Defaults.Sequencer),
                Label("exitModel", Defaults.Exit))
            {
                ChainId = chainId,
            };
        }
        catch (Exception ex)
        {
            if (requireReadable) throw new InvalidDataException($"Cannot load --config '{configPath}': {ex.Message}", ex);
            Console.Error.WriteLine($"--config parse failed ({ex.Message}); falling back to defaults");
            return Defaults;
        }
    }

    /// <summary>
    /// The minimum <see cref="ProofType"/> the shared routing table allows for
    /// <paramref name="securityLevel"/> — the route a chain with no declared
    /// <c>proofType</c> previews.
    /// </summary>
    private static ProofType FloorRoute(SecurityLevel securityLevel)
    {
        var accepted = ProofRouting.AcceptedProofTypes(securityLevel);
        return accepted.Length > 0 ? accepted[0] : Defaults.ProofKind;
    }

    /// <summary>
    /// Per-field enum parser: missing field → fallback; field present but value
    /// doesn't parse → fallback. Matches the legacy devnet's permissive-fallback
    /// semantics — operators get the warning above, not a hard abort, so partial
    /// configs still let the devnet run.
    /// </summary>
    public static T ParseEnumOrDefault<T>(System.Text.Json.JsonElement root, string field, T fallback)
        where T : struct, Enum
    {
        if (!root.TryGetProperty(field, out var prop)) return fallback;
        if (prop.ValueKind != System.Text.Json.JsonValueKind.String) return fallback;
        var name = prop.GetString();
        return L2ChainConfigJsonReader.TryParseLabel<T>(name, out var value)
            ? value
            : fallback;
    }
}
