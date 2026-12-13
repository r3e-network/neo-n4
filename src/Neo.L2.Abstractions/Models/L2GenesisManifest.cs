using System.Text.Json;

namespace Neo.L2;

/// <summary>
/// Reader for <c>genesis-manifest.json</c> written by <c>neo-stack bootstrap-genesis</c>.
/// </summary>
/// <remarks>
/// See doc.md §8 / §14.2. The <c>initialStateRoot</c> is the batch-1 trust anchor used by
/// <c>register-chain</c> and by <c>ProofWitnessPipelineProfile</c> / SP1 execution stacks.
/// </remarks>
public static class L2GenesisManifest
{
    /// <summary>Default relative path under a chain working directory.</summary>
    public const string RelativePath = "genesis-manifest.json";

    /// <summary>
    /// Read <c>initialStateRoot</c> (camelCase or PascalCase) from a genesis manifest file.
    /// Fails closed on missing file, missing field, zero root, or invalid UInt256.
    /// </summary>
    public static UInt256 ReadInitialStateRoot(string manifestPath) => Read(manifestPath, null);

    /// <summary>Read a genesis root only when the manifest identifies the expected L2 chain.</summary>
    public static UInt256 ReadInitialStateRoot(string manifestPath, uint expectedChainId)
        => Read(manifestPath, ChainIdValidator.ValidateL2(expectedChainId));

    private static UInt256 Read(string manifestPath, uint? expectedChainId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        var fullPath = Path.GetFullPath(manifestPath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("genesis manifest not found", fullPath);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllText(fullPath), L2ChainConfigJsonReader.DocumentOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Invalid genesis manifest JSON: {ex.Message}", ex);
        }
        using (document)
            return ReadFields(document.RootElement, expectedChainId);
    }

    private static UInt256 ReadFields(JsonElement manifest, uint? expectedChainId)
    {
        if (manifest.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Genesis manifest must be a JSON object");
        var schema = Field(manifest, "schemaVersion", "SchemaVersion");
        if (schema.ValueKind != JsonValueKind.Undefined &&
            (schema.ValueKind != JsonValueKind.Number || !schema.TryGetUInt32(out var version) || version != 1))
            throw new InvalidDataException("Unsupported genesis manifest schemaVersion. Expected 1.");

        var id = Field(manifest, "chainId", "ChainId");
        if (expectedChainId.HasValue || id.ValueKind != JsonValueKind.Undefined)
        {
            if (id.ValueKind != JsonValueKind.Number || !id.TryGetUInt32(out var chainId) || chainId == 0)
                throw new InvalidDataException("Genesis manifest requires a non-zero uint32 chainId");
            if (expectedChainId.HasValue && chainId != expectedChainId)
                throw new InvalidDataException($"Genesis manifest chainId {chainId} differs from expected chainId {expectedChainId}");
        }

        var rootEl = Field(manifest, "initialStateRoot", "InitialStateRoot");
        if (rootEl.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("genesis manifest missing initialStateRoot");

        var text = rootEl.GetString()
            ?? throw new InvalidDataException("genesis manifest initialStateRoot is null");
        if (string.IsNullOrWhiteSpace(text)
            || !UInt256.TryParse(text, out var root)
            || root is null
            || root.Equals(UInt256.Zero))
            throw new InvalidDataException(
                "genesis manifest initialStateRoot must be a non-zero UInt256");
        return root;
    }

    private static JsonElement Field(JsonElement manifest, string camel, string pascal)
    {
        var hasCamel = manifest.TryGetProperty(camel, out var value);
        if (!manifest.TryGetProperty(pascal, out var other)) return value;
        if (hasCamel) throw new InvalidDataException($"Ambiguous genesis manifest fields '{camel}' and '{pascal}'");
        return other;
    }

    /// <summary>Read a chain directory's genesis root and require a matching L2 identity.</summary>
    public static UInt256 ReadInitialStateRootFromChainDirectory(string chainDirectory, uint expectedChainId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chainDirectory);
        return ReadInitialStateRoot(Path.Combine(Path.GetFullPath(chainDirectory), RelativePath), expectedChainId);
    }

    /// <summary>
    /// Read <c>initialStateRoot</c> from <c>{chainDirectory}/genesis-manifest.json</c>.
    /// </summary>
    public static UInt256 ReadInitialStateRootFromChainDirectory(string chainDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chainDirectory);
        return ReadInitialStateRoot(
            Path.Combine(Path.GetFullPath(chainDirectory), RelativePath));
    }
}
