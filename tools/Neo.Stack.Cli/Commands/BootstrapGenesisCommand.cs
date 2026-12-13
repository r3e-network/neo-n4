using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Neo.L2;
using Neo.L2.Executor;
using Neo.L2.Executor.ProofWitness;
using Neo.L2.Persistence;
using Neo.L2.State;

namespace Neo.Stack.Cli.Commands;

/// <summary>
/// <c>bootstrap-genesis</c> — run Neo native-contract genesis + SP1 contract-binding
/// initialization against a durable (or ephemeral) L2 state store and persist the
/// authenticated non-zero initial state root for <c>register-chain</c>.
/// </summary>
/// <remarks>
/// See doc.md §8 / §14.2 and <c>docs/launching-an-l2.md</c>. The produced root is the
/// batch-1 trust anchor written into <c>ChainRegistry.registerChain</c>.
/// </remarks>
internal static class BootstrapGenesisCommand
{
    public const string ManifestFileName = L2GenesisManifest.RelativePath;
    public const string RelativeStateDir = "data/state";

    public static int Run(string[] args)
    {
        if (!ArgUtil.ValidateOptions(args, ["--chain-id", "--output", "--path"], "--force", "--ephemeral"))
            return 1;
        var rawChainId = ArgUtil.Get(args, "--chain-id", "1001");
        if (!uint.TryParse(rawChainId, out var parsedChainId))
        {
            Console.Error.WriteLine($"--chain-id must be a non-negative integer, got '{rawChainId}'");
            return 1;
        }
        var chainId = Neo.L2.ChainIdValidator.ValidateL2(parsedChainId, "--chain-id");
        var outputFlag = ArgUtil.Get(args, "--output", "");
        var path = outputFlag.Length > 0
            ? outputFlag
            : ArgUtil.Get(args, "--path", $"./chain-{chainId}");
        var force = ArgUtil.HasFlag(args, "--force");
        var ephemeral = ArgUtil.HasFlag(args, "--ephemeral");

        if (!Directory.Exists(path))
        {
            Console.Error.WriteLine($"Chain dir not found: {path}");
            Console.Error.WriteLine("Run `neo-stack create-chain --chain-id <id>` first.");
            return 1;
        }
        var configPath = Path.Combine(path, "chain.config.json");
        if (!File.Exists(configPath))
        {
            Console.Error.WriteLine($"Missing chain.config.json: {configPath}");
            Console.Error.WriteLine("Run `neo-stack create-chain --chain-id <id>` first.");
            return 2;
        }

        if (!ChainConfigPreflight.Matches(configPath, chainId)) return 2;

        var manifestPath = Path.Combine(path, ManifestFileName);
        var hadManifest = File.Exists(manifestPath);
        if (hadManifest && !force)
        {
            Console.Error.WriteLine($"Genesis manifest already exists: {manifestPath}");
            Console.Error.WriteLine("Use --force to recheck the original genesis. A chain with a manifest cannot be reset.");
            return 3;
        }

        var durablePath = Path.GetFullPath(Path.Combine(path, RelativeStateDir));
        var hasState = Directory.Exists(durablePath) && Directory.EnumerateFileSystemEntries(durablePath).Any();
        if (hasState && (ephemeral || !force || !File.Exists(Path.Combine(durablePath, "CURRENT"))))
        {
            Console.Error.WriteLine($"State directory is non-empty: {durablePath}. " +
                "Use --force without --ephemeral to verify existing RocksDB genesis, or choose a fresh chain directory.");
            return 3;
        }

        using var genesis = new InMemoryKeyValueStore();
        var initialRoot = Bootstrap(genesis);
        if (initialRoot.Equals(UInt256.Zero))
        {
            Console.Error.WriteLine("bootstrap produced a zero genesis state root");
            return 4;
        }

        if (hadManifest)
        {
            try
            {
                if (!L2GenesisManifest.ReadInitialStateRoot(manifestPath, chainId).Equals(initialRoot))
                    throw new InvalidDataException("Existing manifest differs from the configured genesis root.");
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Cannot reuse genesis manifest '{manifestPath}': {ex.Message}");
                return 3;
            }
        }

        var statePath = ephemeral ? "" : durablePath;
        var storeKind = ephemeral ? nameof(InMemoryKeyValueStore) : nameof(RocksDbKeyValueStore);
        if (!ephemeral)
        {
            Directory.CreateDirectory(statePath);
            using var rocks = new RocksDbKeyValueStore(statePath);
            var currentRoot = KeyedStateMerkleTree.ComputeRoot(rocks.EnumeratePrefix(ReadOnlySpan<byte>.Empty));
            if (!currentRoot.Equals(initialRoot))
            {
                var populated = rocks.Count != 0;
                if ((hasState || populated) && (!force || hadManifest || File.Exists(manifestPath)))
                {
                    Console.Error.WriteLine($"State at '{statePath}' differs from genesis. " +
                        "Preserving the existing state and manifest. Use a new chain directory to start over.");
                    return 3;
                }
                if (populated)
                {
                    // Keep a recoverable checkpoint of an unfinished, unmanifested bootstrap.
                    var backup = statePath + $".before-genesis-{Guid.NewGuid():N}";
                    rocks.CreateSnapshotAsync(backup).GetAwaiter().GetResult();
                    Console.WriteLine($"Previous unmanifested state saved to {backup}");
                }
                rocks.ReplaceAll(genesis.EnumeratePrefix(ReadOnlySpan<byte>.Empty)
                    .Select(static entry => ((ReadOnlyMemory<byte>)entry.Key, (ReadOnlyMemory<byte>)entry.Value)));
                _ = new Sp1StateWitnessSource(rocks, initialRoot).Capture(initialRoot);
            }
        }

        var manifest = new GenesisManifest(
            SchemaVersion: 1,
            ChainId: chainId,
            InitialStateRoot: initialRoot.ToString(),
            Profile: "NeoVMGenesisBootstrap+Sp1StateWitnessSource.InitializeGenesisContractBindings",
            StoreKind: storeKind,
            StateDirectory: string.IsNullOrEmpty(statePath) ? null : statePath,
            CreatedAtUtc: DateTime.UtcNow.ToString("o"));
        var manifestJson = JsonSerializer.Serialize(
                manifest,
                new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                })
            + Environment.NewLine;
        var tmpManifestPath = manifestPath + $".tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(tmpManifestPath, manifestJson);
            File.Move(tmpManifestPath, manifestPath, overwrite: hadManifest);
        }
        finally
        {
            try { if (File.Exists(tmpManifestPath)) File.Delete(tmpManifestPath); } catch { }
        }

        Console.WriteLine($"Bootstrapped genesis for chain {chainId}");
        Console.WriteLine($"  store            = {storeKind}");
        if (!string.IsNullOrEmpty(statePath))
            Console.WriteLine($"  state directory  = {statePath}");
        Console.WriteLine($"  initialStateRoot = {initialRoot}");
        Console.WriteLine($"  manifest         = {manifestPath}");
        Console.WriteLine();
        Console.WriteLine("Next:");
        Console.WriteLine($"  neo-stack register-chain --chain-id {chainId} --output {ArgUtil.QuotePath(path)} " +
            $"--from-deploy-report deploy-report.json --genesis-manifest {ArgUtil.QuotePath(manifestPath)}");
        return 0;
    }

    /// <summary>Read a previously written genesis-manifest.json and return the root.</summary>
    public static UInt256 ReadInitialStateRoot(string manifestPath)
        => L2GenesisManifest.ReadInitialStateRoot(manifestPath);

    internal static UInt256 Bootstrap(IL2KeyValueStore state)
    {
        ArgumentNullException.ThrowIfNull(state);
        NeoVMGenesisBootstrap.Run(state, NeoVMGenesisBootstrap.DefaultBootstrapSettings);
        return Sp1StateWitnessSource.InitializeGenesisContractBindings(state);
    }

    private sealed record GenesisManifest(
        int SchemaVersion,
        uint ChainId,
        string InitialStateRoot,
        string Profile,
        string StoreKind,
        string? StateDirectory,
        string CreatedAtUtc);
}
