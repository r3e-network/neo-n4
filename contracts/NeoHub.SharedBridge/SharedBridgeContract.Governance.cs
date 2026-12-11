using System;
using System.Numerics;
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

namespace NeoHub.SharedBridge;

public partial class SharedBridgeContract
{
    private static readonly byte[] ActionTagSetSettlementManager = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'b', (byte)'r', (byte)'i', (byte)'d', (byte)'g', (byte)'e', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'S', (byte)'e', (byte)'t', (byte)'t', (byte)'l', (byte)'e', (byte)'m', (byte)'e', (byte)'n', (byte)'t', (byte)'M', (byte)'a', (byte)'n', (byte)'a', (byte)'g', (byte)'e', (byte)'r'
    };

    private static readonly byte[] ActionTagRegisterMapping = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'b', (byte)'r', (byte)'i', (byte)'d', (byte)'g', (byte)'e', (byte)':',
        (byte)'r', (byte)'e', (byte)'g', (byte)'i', (byte)'s', (byte)'t', (byte)'e', (byte)'r', (byte)'M', (byte)'a', (byte)'p', (byte)'p', (byte)'i', (byte)'n', (byte)'g'
    };

    private static readonly byte[] ActionTagSetMappingActive = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'b', (byte)'r', (byte)'i', (byte)'d', (byte)'g', (byte)'e', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'M', (byte)'a', (byte)'p', (byte)'p', (byte)'i', (byte)'n', (byte)'g', (byte)'A', (byte)'c', (byte)'t', (byte)'i', (byte)'v', (byte)'e'
    };

    private static readonly byte[] ActionTagSetEmergencyManager = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'b', (byte)'r', (byte)'i', (byte)'d', (byte)'g', (byte)'e', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'E', (byte)'m', (byte)'e', (byte)'r', (byte)'g', (byte)'e', (byte)'n', (byte)'c', (byte)'y', (byte)'M', (byte)'a', (byte)'n', (byte)'a', (byte)'g', (byte)'e', (byte)'r'
    };

    private static readonly byte[] ActionTagSetGovernanceController = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'b', (byte)'r', (byte)'i', (byte)'d', (byte)'g', (byte)'e', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'G', (byte)'o', (byte)'v', (byte)'e', (byte)'r', (byte)'n', (byte)'a', (byte)'n', (byte)'c', (byte)'e',
        (byte)'C', (byte)'o', (byte)'n', (byte)'t', (byte)'r', (byte)'o', (byte)'l', (byte)'l', (byte)'e', (byte)'r'
    };

    #region Owner & Administration

    [Safe]
    public static UInt160 GetOwner()
    {
        var raw = Storage.Get(new byte[] { KeyOwner });
        return raw == null ? UInt160.Zero : (UInt160)raw;
    }

    public static void SetOwner(UInt160 newOwner)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        ExecutionEngine.Assert(newOwner.IsValid && !newOwner.IsZero, "invalid new owner");
        var oldOwner = GetOwner();
        Storage.Put(new byte[] { KeyOwner }, newOwner);
        OnOwnerChanged(oldOwner, newOwner);
    }

    [Safe]
    public static bool IsGovernanceLocked()
    {
        var raw = Storage.Get(new byte[] { KeyGovernanceLocked });
        return raw != null && ((byte[])raw)[0] == 1;
    }

    /// <summary>
    /// Lock SharedBridge governance by transferring ownership to GovernanceController.
    /// </summary>
    public static void LockGovernance(UInt160 governanceController)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "already locked");
        ExecutionEngine.Assert(governanceController.IsValid && !governanceController.IsZero,
            "invalid governance controller");

        var sm = GetSettlementManager();
        ExecutionEngine.Assert(sm.IsValid && !sm.IsZero,
            "settlement manager must be configured before locking");

        Storage.Put(new byte[] { KeyGovernanceLocked }, new byte[] { 1 });
        var oldOwner = GetOwner();
        Storage.Put(new byte[] { KeyOwner }, governanceController);
        OnGovernanceLocked(governanceController);
        OnOwnerChanged(oldOwner, governanceController);
    }

    [Safe]
    public static UInt160 GetSettlementManager()
    {
        var raw = Storage.Get(new byte[] { PrefixSettlementManager });
        return raw == null ? UInt160.Zero : (UInt160)raw;
    }

    /// <summary>Governance-relay entry point: execute an approved, timelocked proposal.</summary>
    public static void ExecuteGovernanceProposal(byte[] action, ulong proposalId)
    {
        ExecutionEngine.Assert(action != null, "action required");
        var act = action!;
        ExecutionEngine.Assert(IsGovernanceLocked(), "governance not locked");
        var gov = GetOwner();
        ExecutionEngine.Assert(Runtime.CheckWitness(gov), "not authorized");

        var isApproved = (bool)Contract.Call(gov, "isApprovedAndTimelocked", CallFlags.ReadOnly, proposalId);
        ExecutionEngine.Assert(isApproved, "proposal not approved + timelocked");

        if (StartsWith(act, ActionTagSetSettlementManager))
        {
            ExecutionEngine.Assert(act.Length == ActionTagSetSettlementManager.Length + 20,
                "invalid setSettlementManager action size");
            var manager = ReadUInt160(act, ActionTagSetSettlementManager.Length);
            ExecutionEngine.Assert(manager.IsValid && !manager.IsZero, "invalid settlement manager");
            AssertActionEquals(act, BuildSetSettlementManagerAction(manager));
            AssertProposalNotConsumed(GovernanceConsumedKey(PrefixConsumedSetSettlementManager, proposalId));
            Storage.Put(GovernanceConsumedKey(PrefixConsumedSetSettlementManager, proposalId), new byte[] { 1 });
            Storage.Put(new byte[] { PrefixSettlementManager }, manager);
            OnSettlementManagerChanged(manager);
            return;
        }

        if (StartsWith(act, ActionTagSetEmergencyManager))
        {
            ExecutionEngine.Assert(act.Length == ActionTagSetEmergencyManager.Length + 20,
                "invalid setEmergencyManager action size");
            var manager = ReadUInt160(act, ActionTagSetEmergencyManager.Length);
            ExecutionEngine.Assert(manager.IsValid && !manager.IsZero, "invalid emergency manager");
            AssertActionEquals(act, BuildSetEmergencyManagerAction(manager));
            AssertProposalNotConsumed(GovernanceConsumedKey(PrefixConsumedSetEmergencyManager, proposalId));
            Storage.Put(GovernanceConsumedKey(PrefixConsumedSetEmergencyManager, proposalId), new byte[] { 1 });
            Storage.Put(new byte[] { PrefixEmergencyManager }, manager);
            OnEmergencyManagerChanged(manager);
            return;
        }

        if (StartsWith(act, ActionTagRegisterMapping))
        {
            var mappingBytes = act[ActionTagRegisterMapping.Length..];
            ExecutionEngine.Assert(mappingBytes.Length == MappingSize, "mapping size mismatch");
            AssertActionEquals(act, BuildRegisterMappingAction(mappingBytes));
            AssertProposalNotConsumed(GovernanceConsumedKey(PrefixConsumedRegisterMapping, proposalId));
            Storage.Put(GovernanceConsumedKey(PrefixConsumedRegisterMapping, proposalId), new byte[] { 1 });
            RegisterMappingInternal(mappingBytes);
            return;
        }

        if (StartsWith(act, ActionTagSetMappingActive))
        {
            ExecutionEngine.Assert(act.Length == ActionTagSetMappingActive.Length + 20 + 4 + 1,
                "invalid setMappingActive action size");
            var asset = ReadUInt160(act, ActionTagSetMappingActive.Length);
            var chainId = ReadUInt32(act, ActionTagSetMappingActive.Length + 20);
            var active = act[ActionTagSetMappingActive.Length + 24] != 0;
            AssertActionEquals(act, BuildSetMappingActiveAction(asset, chainId, active));
            AssertProposalNotConsumed(GovernanceConsumedKey(PrefixConsumedSetMappingActive, proposalId));
            Storage.Put(GovernanceConsumedKey(PrefixConsumedSetMappingActive, proposalId), new byte[] { 1 });
            SetMappingActiveInternal(asset, chainId, active);
            return;
        }

        if (StartsWith(act, ActionTagSetGovernanceController))
        {
            ExecutionEngine.Assert(act.Length == ActionTagSetGovernanceController.Length + 20,
                "invalid setGovernanceController action size");
            var controller = ReadUInt160(act, ActionTagSetGovernanceController.Length);
            ExecutionEngine.Assert(controller.IsValid && !controller.IsZero, "invalid governance controller");
            AssertActionEquals(act, BuildSetGovernanceControllerAction(controller));
            AssertProposalNotConsumed(GovernanceConsumedKey(PrefixConsumedSetGovernanceController, proposalId));
            Storage.Put(GovernanceConsumedKey(PrefixConsumedSetGovernanceController, proposalId), new byte[] { 1 });
            Storage.Put(new byte[] { KeyOwner }, controller);
            OnOwnerChanged(gov, controller);
            return;
        }

        ExecutionEngine.Assert(false, "unknown governance action");
    }

    [Safe]
    public static byte[] BuildSetSettlementManagerAction(UInt160 manager)
    {
        var buf = new byte[ActionTagSetSettlementManager.Length + 20];
        var pos = 0;
        for (var i = 0; i < ActionTagSetSettlementManager.Length; i++) buf[pos++] = ActionTagSetSettlementManager[i];
        WriteUInt160(buf, pos, manager);
        return buf;
    }

    [Safe]
    public static byte[] BuildSetEmergencyManagerAction(UInt160 manager)
    {
        var buf = new byte[ActionTagSetEmergencyManager.Length + 20];
        var pos = 0;
        for (var i = 0; i < ActionTagSetEmergencyManager.Length; i++) buf[pos++] = ActionTagSetEmergencyManager[i];
        WriteUInt160(buf, pos, manager);
        return buf;
    }

    [Safe]
    public static byte[] BuildRegisterMappingAction(byte[] mappingBytes)
    {
        ExecutionEngine.Assert(mappingBytes != null, "mapping bytes required");
        var buf = new byte[ActionTagRegisterMapping.Length + mappingBytes!.Length];
        var pos = 0;
        for (var i = 0; i < ActionTagRegisterMapping.Length; i++) buf[pos++] = ActionTagRegisterMapping[i];
        for (var i = 0; i < mappingBytes.Length; i++) buf[pos++] = mappingBytes[i];
        return buf;
    }

    [Safe]
    public static byte[] BuildSetMappingActiveAction(UInt160 l1Asset, uint chainId, bool active)
    {
        var buf = new byte[ActionTagSetMappingActive.Length + 20 + 4 + 1];
        var pos = 0;
        for (var i = 0; i < ActionTagSetMappingActive.Length; i++) buf[pos++] = ActionTagSetMappingActive[i];
        WriteUInt160(buf, pos, l1Asset); pos += 20;
        WriteUInt32(buf, pos, chainId); pos += 4;
        buf[pos] = active ? (byte)1 : (byte)0;
        return buf;
    }

    [Safe]
    public static byte[] BuildSetGovernanceControllerAction(UInt160 controller)
    {
        ExecutionEngine.Assert(controller.IsValid && !controller.IsZero, "invalid governance controller");
        var buf = new byte[ActionTagSetGovernanceController.Length + 20];
        var pos = 0;
        for (var i = 0; i < ActionTagSetGovernanceController.Length; i++) buf[pos++] = ActionTagSetGovernanceController[i];
        WriteUInt160(buf, pos, controller);
        return buf;
    }

    private static void AssertActionEquals(byte[] action, byte[] expected)
    {
        ExecutionEngine.Assert(action.Length == expected.Length, "governance action length mismatch");
        for (var i = 0; i < expected.Length; i++)
            ExecutionEngine.Assert(action[i] == expected[i], "governance action payload mismatch");
    }

    private static void AssertProposalNotConsumed(byte[] consumedKey)
    {
        ExecutionEngine.Assert(Storage.Get(consumedKey) == null, "proposal already consumed");
    }

    private static bool StartsWith(byte[] value, byte[] prefix)
    {
        if (value.Length < prefix.Length) return false;
        for (var i = 0; i < prefix.Length; i++)
            if (value[i] != prefix[i]) return false;
        return true;
    }

    private static byte[] GovernanceConsumedKey(byte prefix, ulong proposalId)
    {
        var k = new byte[9];
        k[0] = prefix;
        WriteUInt64(k, 1, proposalId);
        return k;
    }

    public static void SetSettlementManager(UInt160 settlementManager)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(settlementManager.IsValid && !settlementManager.IsZero, "invalid settlement manager");
        Storage.Put(new byte[] { PrefixSettlementManager }, settlementManager);
        OnSettlementManagerChanged(settlementManager);
    }

    [Safe]
    public static UInt160 GetTokenRegistry()
    {
        var raw = Storage.Get(new byte[] { PrefixTokenRegistry });
        return (raw == null || (UInt160)raw == UInt160.Zero) ? Runtime.ExecutingScriptHash : (UInt160)raw;
    }

    public static void SetTokenRegistry(UInt160 tokenRegistry)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        Storage.Put(new byte[] { PrefixTokenRegistry }, tokenRegistry);
    }

    [Safe]
    public static UInt160 GetEmergencyManager()
    {
        var raw = Storage.Get(new byte[] { PrefixEmergencyManager });
        return raw == null ? UInt160.Zero : (UInt160)raw;
    }

    public static void SetEmergencyManager(UInt160 emergencyManager)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        Storage.Put(new byte[] { PrefixEmergencyManager }, emergencyManager);
        OnEmergencyManagerChanged(emergencyManager);
    }

    private static bool IsPaused()
    {
        var em = GetEmergencyManager();
        if (em == UInt160.Zero) return false;
        return (bool)Contract.Call(em, "isPaused", CallFlags.ReadOnly, []);
    }

    private static bool IsChainPaused(uint chainId)
    {
        var em = GetEmergencyManager();
        if (em == UInt160.Zero) return false;
        return (bool)Contract.Call(em, "isChainPaused", CallFlags.ReadOnly, chainId);
    }

    private static void AssertTargetChainActive(uint targetChainId)
    {
        var sm = GetSettlementManager();
        if (sm.IsValid && !sm.IsZero)
        {
            ExecutionEngine.Assert(
                (bool)Contract.Call(sm, "isActive", CallFlags.ReadOnly, targetChainId),
                "target chain inactive or not registered");
        }
    }

    #endregion
}
