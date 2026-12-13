using System.Globalization;
using Neo.Extensions.VM;
using Neo.L2;
using Neo.L2.Settlement.Rpc;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;

namespace Neo.Stack.Cli.Commands;

internal static class DeployBridgeAdapterCommand
{
    private static readonly string[] MappingOptions =
        ["--l1-asset", "--l2-asset", "--asset-type", "--l1-decimals", "--l2-decimals"];

    private static readonly (AssetType Type, UInt160 Asset, byte L1, byte L2)[] Platform =
    [
        (AssetType.Neo, PlatformAssets.L2NeoAsset, PlatformAssets.L1NeoDecimals, PlatformAssets.L2NeoDecimals),
        (AssetType.Gas, PlatformAssets.L2GasAsset, PlatformAssets.L1GasDecimals, PlatformAssets.L2GasDecimals),
        (AssetType.PlatformUsdt, PlatformAssets.L2UsdtAsset, PlatformAssets.L1UsdtDecimals, PlatformAssets.L2UsdtDecimals),
        (AssetType.PlatformUsdc, PlatformAssets.L2UsdcAsset, PlatformAssets.L1UsdcDecimals, PlatformAssets.L2UsdcDecimals),
        (AssetType.PlatformBtc, PlatformAssets.L2BtcAsset, PlatformAssets.L1BtcDecimals, PlatformAssets.L2BtcDecimals),
    ];

    public static async Task<int> RunAsync(string[] args, HttpClient? httpClient = null,
        CancellationToken cancellationToken = default, IExternalSignerCommandRunner? runner = null)
    {
        if (!ArgUtil.ValidateOptions(args,
            ["--chain-id", "--output", "--path", "--side", "--bridge", "--token-registry",
             "--l2-owner", "--l2-system-account", .. MappingOptions,
             .. OperatorTransactionBroadcaster.ValueOptions("l1"), .. OperatorTransactionBroadcaster.ValueOptions("l2")],
            "--dry-run", "--broadcast", "--l1-allow-insecure-http", "--l2-allow-insecure-http")) return 1;
        var broadcast = ArgUtil.HasFlag(args, "--broadcast");
        if (broadcast && ArgUtil.HasFlag(args, "--dry-run"))
        {
            Console.Error.WriteLine("--dry-run cannot be combined with --broadcast.");
            return 1;
        }
        if (cancellationToken.IsCancellationRequested) return 130;
        var rawChainId = ArgUtil.Get(args, "--chain-id", "1001");
        if (!uint.TryParse(rawChainId, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
        {
            Console.Error.WriteLine($"--chain-id must be a positive integer, got '{rawChainId}'");
            return 1;
        }
        var chainId = Neo.L2.ChainIdValidator.ValidateL2(parsed, "--chain-id");

        var outputFlag = ArgUtil.Get(args, "--output", "");
        var pathFlag = ArgUtil.Get(args, "--path", "");
        var chainDir = outputFlag.Length > 0 ? outputFlag : pathFlag;
        if (chainDir.Length > 0)
        {
            var configPath = System.IO.Path.Combine(chainDir, "chain.config.json");
            if (!System.IO.File.Exists(configPath))
            {
                Console.Error.WriteLine($"Missing config: {configPath}");
                Console.Error.WriteLine("Run `neo-stack create-chain --chain-id <id>` first.");
                return 2;
            }
            if (!ChainConfigPreflight.Matches(configPath, chainId)) return 2;
        }

        var side = ArgUtil.Get(args, "--side", "both").ToLowerInvariant();
        if (side is not ("l1" or "l2" or "both"))
        {
            Console.Error.WriteLine("--side must be l1, l2, or both");
            return 4;
        }
        var l1 = side != "l2";
        var l2 = side != "l1";
        AssetMapping? mapping = null;
        if ((broadcast || MappingOptions.Any(key => ArgUtil.HasOption(args, key)))
            && !TryBuildMapping(args, chainId, out mapping)) return 3;

        if (ArgUtil.HasOption(args, "--bridge") && ArgUtil.HasOption(args, "--token-registry"))
        {
            Console.Error.WriteLine("Specify only one of --bridge and its alias --token-registry.");
            return 5;
        }
        var target = ArgUtil.Get(args, "--bridge", ArgUtil.Get(args, "--token-registry", ""));
        var bridge = UInt160.Zero;
        if ((target.Length > 0 || (broadcast && l1))
            && !TryParseNonZeroHash(target, "--bridge", out bridge)) return 5;

        var configure = ArgUtil.HasOption(args, "--l2-owner") || ArgUtil.HasOption(args, "--l2-system-account");
        var owner = UInt160.Zero;
        var system = UInt160.Zero;
        if (configure && !l2)
        {
            Console.Error.WriteLine("L2 configuration requires --side l2 or both.");
            return 6;
        }
        if (configure && (!TryParseNonZeroHash(ArgUtil.Get(args, "--l2-owner", ""), "--l2-owner", out owner)
            || !TryParseNonZeroHash(ArgUtil.Get(args, "--l2-system-account", ""), "--l2-system-account", out system)))
            return 6;

        foreach (var prefix in new[] { "l1", "l2" })
        {
            var required = broadcast && (side == "both" || side == prefix);
            var rc = OperatorTransactionBroadcaster.ReadEndpoint(args, prefix, required, out _, out _);
            if (rc != 0) return rc;
            if (!broadcast && !OperatorTransactionSignerFactory.ValidatePreview(args, prefix, out var error))
            {
                Console.Error.WriteLine(error);
                return 12;
            }
        }

        Console.WriteLine($"Bridge adapter deployment plan for chain {chainId} (side={side})");
        if (l1) Console.WriteLine($"  L1 SharedBridge: {(bridge == UInt160.Zero ? "supply --bridge for broadcast" : bridge.ToString())}");
        if (l2) Console.WriteLine($"  L2 native bridge: {NativeContract.L2Bridge.Hash}");
        if (configure) Console.WriteLine($"  L2 configure: owner={owner} systemAccount={system}");
        if (mapping is null)
        {
            Console.WriteLine("  Required asset mappings (type, L2 asset, L1 and L2 decimals)");
            foreach (var item in Platform)
                Console.WriteLine($"    {item.Type,-14} {item.Asset}  {item.L1} -> {item.L2}");
            Console.WriteLine($"Preview one mapping with {string.Join(" ", MappingOptions)} and a value for each option.");
            return 0;
        }

        var bytes = AssetMappingSerializer.Encode(mapping);
        Console.WriteLine($"  {mapping.AssetType}: {mapping.L1Asset} -> {mapping.L2Asset}");
        Console.WriteLine($"  Decimals: L1={mapping.L1Decimals}, L2={mapping.L2Decimals}");
        Console.WriteLine($"  Canonical SharedBridge mapping: 0x{Convert.ToHexStringLower(bytes)}");
        if (!broadcast)
        {
            Console.WriteLine("Offline preview only. No RPC requests, signing or submission.");
            return 0;
        }

        var plans = new List<OperatorTransactionBroadcaster.Invocation>(2);
        if (l1)
        {
            using var script = new ScriptBuilder();
            script.EmitDynamicCall(bridge, "registerMapping", bytes);
            plans.Add(new("l1", script.ToArray(), $"L1 asset mapping for chain {chainId}", async (rpc, ct) =>
            {
                var item = await RpcContractReader.InvokeReadAsync(rpc, bridge, "getMapping",
                    [mapping.L1Asset, chainId], ct).ConfigureAwait(false);
                if (item?["type"]?.AsString() is not ("ByteString" or "Buffer")
                    || !RpcContractReader.ParseByteArray(item).AsSpan().SequenceEqual(bytes))
                    throw new InvalidOperationException("SharedBridge.getMapping differs from the submitted mapping.");
                var reverse = await RpcContractReader.InvokeReadAsync(rpc, bridge, "getL1Asset",
                    [mapping.L2Asset, chainId], ct).ConfigureAwait(false);
                if (RpcContractReader.ParseUInt160(reverse) != mapping.L1Asset)
                    throw new InvalidOperationException("SharedBridge.getL1Asset differs from the submitted mapping.");
            }, l2 ? "L2 transaction was not sent." : null));
        }
        if (l2)
        {
            using var script = new ScriptBuilder();
            if (configure) script.EmitDynamicCall(NativeContract.L2Bridge.Hash, "configure", owner, system);
            script.EmitDynamicCall(NativeContract.L2Bridge.Hash, "registerMapping",
                mapping.L1Asset, mapping.L2Asset, mapping.L1Decimals, mapping.L2Decimals);
            plans.Add(new("l2", script.ToArray(), $"L2 native bridge mapping for chain {chainId}",
                (rpc, ct) => VerifyNativeAsync(rpc, mapping, ct),
                l1 ? "L1 mapping already verified. If L2 is missing, retry only --side l2." : null));
        }
        return await OperatorTransactionBroadcaster.BroadcastAllAsync(args, plans, httpClient, cancellationToken, runner)
            .ConfigureAwait(false);
    }

    private static async ValueTask VerifyNativeAsync(JsonRpcClient rpc, AssetMapping mapping, CancellationToken ct)
    {
        ValueTask<Neo.Json.JToken?> Read(string method, UInt160 asset) =>
            RpcContractReader.InvokeReadAsync(rpc, NativeContract.L2Bridge.Hash, method, [asset], ct);

        if (RpcContractReader.ParseUInt160(await Read("getL2Asset", mapping.L1Asset)) != mapping.L2Asset
            || RpcContractReader.ParseUInt160(await Read("getL1Asset", mapping.L2Asset)) != mapping.L1Asset)
            throw new InvalidOperationException("Native bridge asset lookup differs from the submitted mapping.");
        foreach (var (method, expected) in new[] { ("getL1Decimals", mapping.L1Decimals), ("getL2Decimals", mapping.L2Decimals) })
        {
            var item = await Read(method, mapping.L1Asset);
            if (item?["type"]?.AsString() != "Integer"
                || !byte.TryParse(item["value"]?.AsString(), NumberStyles.None, CultureInfo.InvariantCulture, out var actual)
                || actual != expected)
                throw new InvalidOperationException($"Native bridge {method} does not match {expected}.");
        }
    }

    private static bool TryBuildMapping(string[] args, uint chainId, out AssetMapping mapping)
    {
        mapping = null!;
        if (!TryParseNonZeroHash(ArgUtil.Get(args, "--l1-asset", ""), "--l1-asset", out var l1Asset)
            || !TryParseNonZeroHash(ArgUtil.Get(args, "--l2-asset", ""), "--l2-asset", out var l2Asset))
        {
            return false;
        }
        var assetTypeValue = ArgUtil.Get(args, "--asset-type", "");
        if (!L2ChainConfigJsonReader.TryParseLabel<AssetType>(assetTypeValue, out var assetType, ignoreCase: true))
        {
            Console.Error.WriteLine("--asset-type must be a named AssetType value");
            return false;
        }
        if (!byte.TryParse(ArgUtil.Get(args, "--l1-decimals", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var l1Decimals)
            || l1Decimals > AssetAmount.MaxDecimals)
        {
            Console.Error.WriteLine($"--l1-decimals must be between 0 and {AssetAmount.MaxDecimals}");
            return false;
        }
        if (!byte.TryParse(ArgUtil.Get(args, "--l2-decimals", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var l2Decimals)
            || l2Decimals > AssetAmount.MaxDecimals)
        {
            Console.Error.WriteLine($"--l2-decimals must be between 0 and {AssetAmount.MaxDecimals}");
            return false;
        }
        foreach (var item in Platform)
        {
            if (assetType != item.Type && l2Asset != item.Asset) continue;
            if (assetType != item.Type || l2Asset != item.Asset || l1Decimals != item.L1 || l2Decimals != item.L2)
            {
                Console.Error.WriteLine($"Expected --asset-type {item.Type} --l2-asset {item.Asset} "
                    + $"--l1-decimals {item.L1} --l2-decimals {item.L2}.");
                return false;
            }
        }
        mapping = new AssetMapping
        {
            L1Asset = l1Asset,
            L2ChainId = chainId,
            L2Asset = l2Asset,
            AssetType = assetType,
            MintBurn = true,
            LockMint = true,
            L1Decimals = l1Decimals,
            L2Decimals = l2Decimals,
            Active = true,
        };
        return true;
    }

    private static bool TryParseNonZeroHash(string value, string option, out UInt160 hash)
    {
        if (UInt160.TryParse(value, out var parsed) && parsed is not null && parsed != UInt160.Zero)
        {
            hash = parsed;
            return true;
        }
        Console.Error.WriteLine($"{option} <non-zero UInt160> is required");
        hash = UInt160.Zero;
        return false;
    }
}
