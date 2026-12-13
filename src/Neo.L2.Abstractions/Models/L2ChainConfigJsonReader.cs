using System.Text.Json;

namespace Neo.L2;

/// <summary>
/// Parse the JSON shape that <c>neo-stack create-chain</c> writes to <c>chain.config.json</c>
/// + the four operator-supplied L1 contract hashes (UInt160 hex) into a fully-populated
/// <see cref="L2ChainConfig"/> record ready to feed
/// <see cref="L2ChainConfigSerializer.Encode(L2ChainConfig)"/>.
/// </summary>
/// <remarks>
/// See doc.md §14.2 and §16.2.
/// Lives in <c>Neo.L2.Abstractions</c> (not the CLI) so the parser is unit-testable
/// without spawning a CLI process. Errors throw <see cref="ArgumentException"/> naming
/// the field that's missing or invalid — operators see "chain.config.json
/// 'securityLevel'='Foo' is not a valid SecurityLevel" instead of a generic
/// JsonException with no field hint.
/// </remarks>
public static class L2ChainConfigJsonReader
{
    /// <summary>Reject ambiguous operator input, including repeated keys in nested objects.</summary>
    public static JsonDocumentOptions DocumentOptions => new() { AllowDuplicateProperties = false };

    /// <summary>
    /// Build an <see cref="L2ChainConfig"/> from the create-chain JSON + four UInt160
    /// hex hashes. The chain is assumed active (<c>Active = true</c>); operators
    /// pause/resume via <c>ChainRegistry.PauseChain</c> after registration.
    /// </summary>
    /// <param name="chainId">Chain id (must match the JSON's <c>chainId</c> field; the
    /// CLI passes its own validated chainId here).</param>
    /// <param name="json">The full chain.config.json string.</param>
    /// <param name="operatorHash">UInt160 hex (with or without 0x prefix, 40 hex chars).</param>
    /// <param name="verifierHash">UInt160 hex.</param>
    /// <param name="bridgeHash">UInt160 hex.</param>
    /// <param name="messageHash">UInt160 hex.</param>
    public static L2ChainConfig FromJson(uint chainId, string json,
        string operatorHash, string verifierHash, string bridgeHash, string messageHash)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var doc = JsonDocument.Parse(json, DocumentOptions);
        var root = doc.RootElement;
        RequireChainId(root, chainId);
        var daMode = ParseEnum<DAMode>(root, "daMode");
        if (!daMode.IsPublic())
            throw new ArgumentException(
                $"chain.config.json 'daMode'='{daMode}' is local-only and cannot be registered");

        var security = ParseEnum<SecurityLevel>(root, "securityLevel");
        daMode.RequireRegistrableFor(security);
        return new L2ChainConfig
        {
            ChainId = chainId,
            OperatorManager = ParseHash(operatorHash, "--operator"),
            Verifier = ParseHash(verifierHash, "--verifier"),
            BridgeAdapter = ParseHash(bridgeHash, "--bridge"),
            MessageAdapter = ParseHash(messageHash, "--message"),
            SecurityLevel = security,
            DAMode = daMode,
            GatewayEnabled = ParseBool(root, "gatewayEnabled"),
            PermissionlessExit = ParseBool(root, "permissionlessExit"),
            Sequencer = ParseEnum<SequencerModel>(root, "sequencerModel"),
            Exit = ParseEnum<ExitModel>(root, "exitModel"),
            Active = true,
        };
    }

    /// <summary>Check the target chain before constructing a registration plan or encoding it.</summary>
    public static void RequireChainId(JsonElement root, uint expected)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("chainId", out var id)
            || id.ValueKind != JsonValueKind.Number || !id.TryGetUInt32(out var actual) || actual == 0)
            throw new ArgumentException("chain.config.json requires a non-zero uint32 'chainId'");
        if (actual != expected)
            throw new ArgumentException($"chain.config.json chainId {actual} differs from requested chainId {expected}");
    }

    /// <summary>Accept a single named config value. Enum.TryParse alone also accepts numbers and lists.</summary>
    public static bool TryParseLabel<T>(string? name, out T value, bool ignoreCase = false) where T : struct, Enum
    {
        return Enum.TryParse(name, ignoreCase, out value)
            && string.Equals(Enum.GetName(value), name, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>Require a string containing one named value for a chain configuration field.</summary>
    public static T ParseEnum<T>(JsonElement root, string field) where T : struct, Enum
    {
        if (!root.TryGetProperty(field, out var prop))
            throw new ArgumentException($"chain.config.json missing '{field}'");
        if (prop.ValueKind != JsonValueKind.String)
            throw new ArgumentException($"chain.config.json '{field}' must be a {typeof(T).Name} name");
        var name = prop.GetString();
        if (!TryParseLabel<T>(name, out var value))
            throw new ArgumentException($"chain.config.json '{field}'='{name}' is not a valid {typeof(T).Name} (expected one of: {string.Join(", ", Enum.GetNames<T>())}).");
        return value;
    }

    private static bool ParseBool(JsonElement root, string field)
    {
        if (!root.TryGetProperty(field, out var prop))
            throw new ArgumentException($"chain.config.json missing '{field}'");
        if (prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ArgumentException($"chain.config.json '{field}' must be a boolean");
        return prop.GetBoolean();
    }

    private static UInt160 ParseHash(string hex, string flag)
    {
        ArgumentNullException.ThrowIfNull(hex);
        try
        {
            return UInt160.Parse(hex);
        }
        catch (Exception ex)
        {
            throw new ArgumentException(
                $"{flag}='{hex}' is not a valid UInt160 (expected 0x + 40 hex chars): {ex.Message}");
        }
    }
}
