using System;
using System.Numerics;
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

namespace NeoHub.SharedBridge;

public partial class SharedBridgeContract
{
    #region Asset Mapping (former TokenRegistry)

    public static void RegisterMapping(byte[] mappingBytes)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        AssertValidMapping(mappingBytes);
        StoreValidatedMapping(mappingBytes);
    }

    private static void AssertValidMapping(byte[] mappingBytes)
    {
        ExecutionEngine.Assert(mappingBytes != null, "mapping bytes required");
        ExecutionEngine.Assert(mappingBytes!.Length == MappingSize, "mapping size mismatch");

        var l1Asset = ReadUInt160(mappingBytes, 0);
        var chainId = ReadUInt32(mappingBytes, 20);
        var l2Asset = ReadUInt160(mappingBytes, 24);
        var assetType = mappingBytes[44];
        var l1Decimals = mappingBytes[47];
        var l2Decimals = mappingBytes[48];

        ExecutionEngine.Assert(l1Asset.IsValid && !l1Asset.IsZero, "invalid L1 asset");
        ExecutionEngine.Assert(l2Asset.IsValid && !l2Asset.IsZero, "invalid L2 asset");
        ExecutionEngine.Assert(chainId > 0, "chainId 0 is reserved for L1");
        ExecutionEngine.Assert(l1Decimals <= 18 && l2Decimals <= 18, "invalid decimals");
        ExecutionEngine.Assert(assetType <= AssetTypePlatformBtc, "unknown asset type");
        ExecutionEngine.Assert(mappingBytes[45] <= 1, "mintBurn flag must be 0 or 1");
        ExecutionEngine.Assert(mappingBytes[46] <= 1, "lockMint flag must be 0 or 1");
        ExecutionEngine.Assert(mappingBytes[49] <= 1, "active flag must be 0 or 1");
        if (assetType == AssetTypeNeo)
        {
            ExecutionEngine.Assert(l1Decimals == 0, "L1 NEO decimals must be 0");
            ExecutionEngine.Assert(l2Decimals == 8, "L2 NEO decimals must be 8");
        }
        else if (assetType == AssetTypeGas || assetType == AssetTypePlatformBtc)
        {
            ExecutionEngine.Assert(l1Decimals == 8 && l2Decimals == 8, "GAS and platform BTC decimals must be 8");
        }
        else if (assetType == AssetTypePlatformUsdt || assetType == AssetTypePlatformUsdc)
        {
            ExecutionEngine.Assert(l1Decimals == 6 && l2Decimals == 6, "platform USDT and USDC decimals must be 6");
        }
    }

    private static void StoreValidatedMapping(byte[] mappingBytes)
    {
        var l1Asset = ReadUInt160(mappingBytes, 0);
        var chainId = ReadUInt32(mappingBytes, 20);
        var l2Asset = ReadUInt160(mappingBytes, 24);
        var reverseKey = ReverseMappingKey(l2Asset, chainId);
        var reverseRaw = Storage.Get(reverseKey);
        if (reverseRaw != null)
            ExecutionEngine.Assert(((UInt160)reverseRaw).Equals(l1Asset), "l2Asset already mapped to a different l1Asset");

        var key = MappingKey(l1Asset, chainId);
        var existingRaw = Storage.Get(key);
        if (existingRaw != null)
        {
            var existing = (byte[])existingRaw;
            ExecutionEngine.Assert(ReadUInt160(existing, 24).Equals(l2Asset), "cannot mutate l2Asset of existing mapping");
            ExecutionEngine.Assert(existing[44] == mappingBytes[44], "cannot mutate assetType of existing mapping");
            ExecutionEngine.Assert(existing[47] == mappingBytes[47] && existing[48] == mappingBytes[48],
                "cannot mutate decimals of existing mapping");
        }
        Storage.Put(key, mappingBytes);
        Storage.Put(reverseKey, (byte[])l1Asset);
        OnMappingRegistered(l1Asset, chainId, l2Asset);
    }

    public static void SetActive(UInt160 l1Asset, uint chainId, bool active)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        SetMappingActiveInternal(l1Asset, chainId, active);
    }

    private static void SetMappingActiveInternal(UInt160 l1Asset, uint chainId, bool active)
    {
        var key = MappingKey(l1Asset, chainId);
        var raw = Storage.Get(key);
        ExecutionEngine.Assert(raw != null, "mapping not found");

        var buf = (byte[])raw!;
        buf[49] = active ? (byte)1 : (byte)0;
        Storage.Put(key, buf);
        OnMappingActiveChanged(l1Asset, chainId, active);
    }

    [Safe]
    public static byte[]? GetMapping(UInt160 l1Asset, uint chainId)
    {
        var raw = Storage.Get(MappingKey(l1Asset, chainId));
        return raw == null ? null : (byte[])raw;
    }

    [Safe]
    public static UInt160 GetL2Asset(UInt160 l1Asset, uint chainId)
    {
        var raw = Storage.Get(MappingKey(l1Asset, chainId));
        if (raw != null) return ReadUInt160((byte[])raw, 24);
        return UInt160.Zero;
    }

    [Safe]
    public static bool IsActive(UInt160 l1Asset, uint chainId)
    {
        var raw = Storage.Get(MappingKey(l1Asset, chainId));
        if (raw != null) return ((byte[])raw)[49] == 1;
        return false;
    }

    [Safe]
    public static BigInteger GetL1Decimals(UInt160 l1Asset, uint chainId)
    {
        var raw = Storage.Get(MappingKey(l1Asset, chainId));
        return raw == null ? -1 : ((byte[])raw)[47];
    }

    [Safe]
    public static UInt160 GetL1Asset(UInt160 l2Asset, uint sourceChainId)
    {
        var raw = Storage.Get(ReverseMappingKey(l2Asset, sourceChainId));
        return raw == null ? UInt160.Zero : (UInt160)raw;
    }

    [Safe]
    public static ulong GetDepositNonce(uint chainId)
    {
        var raw = Storage.Get(DepositNonceKey(chainId));
        return raw == null ? 0 : (ulong)(BigInteger)raw;
    }

    [Safe]
    public static bool IsWithdrawalConsumed(uint chainId, UInt256 leafHash)
    {
        return Storage.Get(WithdrawalKey(chainId, leafHash)) != null;
    }

    [Safe]
    public static BigInteger GetL2Decimals(UInt160 l1Asset, uint chainId)
    {
        var raw = Storage.Get(MappingKey(l1Asset, chainId));
        return raw == null ? -1 : ((byte[])raw)[48];
    }

    #endregion
}
