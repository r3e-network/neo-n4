using System;
using System.Numerics;
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;
using UInt160 = Neo.SmartContract.Framework.UInt160;

namespace NeoHub.GovernanceController;

public partial class GovernanceControllerContract
{
    private const byte PrefixConsumedSetMinBond = 0x5D;
    private const byte PrefixConsumedSetEmergencyCouncil = 0x5F;
    private const byte PrefixConsumedRegisterGovernanceTarget = 0x60;
    private const byte PrefixConsumedUnregisterGovernanceTarget = 0x61;
    private const byte PrefixGovernanceTargetDisabled = 0x62;

    private static readonly byte[] ActionTagUnpause = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'u', (byte)'n', (byte)'p', (byte)'a', (byte)'u', (byte)'s', (byte)'e'
    };

    private static readonly byte[] ActionTagUnpauseChain = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'u', (byte)'n', (byte)'p', (byte)'a', (byte)'u', (byte)'s', (byte)'e',
        (byte)'C', (byte)'h', (byte)'a', (byte)'i', (byte)'n'
    };

    private static readonly byte[] ActionTagSlashSequencer = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'s', (byte)'l', (byte)'a', (byte)'s', (byte)'h',
        (byte)'S', (byte)'e', (byte)'q', (byte)'u', (byte)'e', (byte)'n', (byte)'c', (byte)'e', (byte)'r'
    };

    private static readonly byte[] ActionTagRegisterSequencer = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'r', (byte)'e', (byte)'g', (byte)'i', (byte)'s', (byte)'t', (byte)'e', (byte)'r',
        (byte)'S', (byte)'e', (byte)'q', (byte)'u', (byte)'e', (byte)'n', (byte)'c', (byte)'e', (byte)'r'
    };

    private static readonly byte[] ActionTagUnregisterSequencer = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'u', (byte)'n', (byte)'r', (byte)'e', (byte)'g', (byte)'i', (byte)'s', (byte)'t', (byte)'e', (byte)'r',
        (byte)'S', (byte)'e', (byte)'q', (byte)'u', (byte)'e', (byte)'n', (byte)'c', (byte)'e', (byte)'r'
    };

    private static readonly byte[] ActionTagSetMinBond = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'M', (byte)'i', (byte)'n', (byte)'B', (byte)'o', (byte)'n', (byte)'d'
    };

    private static readonly byte[] ActionTagSetEmergencyCouncil = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'E', (byte)'m', (byte)'e', (byte)'r', (byte)'g', (byte)'e', (byte)'n', (byte)'c', (byte)'y',
        (byte)'C', (byte)'o', (byte)'u', (byte)'n', (byte)'c', (byte)'i', (byte)'l'
    };

    private static readonly byte[] ActionTagRegisterGovernanceTarget = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'r', (byte)'e', (byte)'g', (byte)'i', (byte)'s', (byte)'t', (byte)'e', (byte)'r',
        (byte)'T', (byte)'a', (byte)'r', (byte)'g', (byte)'e', (byte)'t'
    };

    private static readonly byte[] ActionTagUnregisterGovernanceTarget = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'u', (byte)'n', (byte)'r', (byte)'e', (byte)'g', (byte)'i', (byte)'s', (byte)'t', (byte)'e', (byte)'r',
        (byte)'T', (byte)'a', (byte)'r', (byte)'g', (byte)'e', (byte)'t'
    };

    private static void AssertOwnerOrEmergencyCouncilWitness()
    {
        var council = GetEmergencyCouncil();
        var councilIsAccount = council != UInt160.Zero
            && council != Runtime.ExecutingScriptHash
            && Runtime.CallingScriptHash != council
            && ContractManagement.GetContract(council) == null
            && Runtime.CheckWitness(council);
        var ownerAuthorized = !IsGovernanceLocked() && Runtime.CheckWitness(GetOwner());
        ExecutionEngine.Assert(ownerAuthorized || councilIsAccount, "not authorized");
    }

    #region Emergency Manager Integration

    /// <summary>Configure the emergency council account (non-contract). Owner only (pre-lock).</summary>
    public static void SetEmergencyCouncil(UInt160 council)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        SetEmergencyCouncilInternal(council);
    }

    /// <summary>Configure or rotate the emergency council via an approved + timelocked council proposal.</summary>
    public static void SetEmergencyCouncilViaProposal(UInt160 council, ulong proposalId)
    {
        ConsumeGovernanceProposal(
            PrefixConsumedSetEmergencyCouncil,
            proposalId,
            BuildSetEmergencyCouncilAction(council));
        SetEmergencyCouncilInternal(council);
    }

    /// <summary>Canonical proposal action bytes for <see cref="SetEmergencyCouncilViaProposal"/>.</summary>
    [Safe]
    public static byte[] BuildSetEmergencyCouncilAction(UInt160 council)
    {
        ExecutionEngine.Assert(council.IsValid && !council.IsZero, "invalid council");
        return BuildAddressAction(ActionTagSetEmergencyCouncil, council);
    }

    private static void SetEmergencyCouncilInternal(UInt160 council)
    {
        ExecutionEngine.Assert(council.IsValid && !council.IsZero, "invalid council");
        ExecutionEngine.Assert(council != Runtime.ExecutingScriptHash && ContractManagement.GetContract(council) == null,
            "emergency council must not be a contract");
        Storage.Put(new byte[] { KeyEmergencyCouncil }, council);
        OnEmergencyCouncilChanged(council);
    }

    [Safe]
    public static UInt160 GetEmergencyCouncil()
    {
        var raw = Storage.Get(new byte[] { KeyEmergencyCouncil });
        return raw == null ? UInt160.Zero : (UInt160)raw;
    }

    public static void Pause()
    {
        AssertOwnerOrEmergencyCouncilWitness();
        Storage.Put(new byte[] { KeyGlobalPaused }, new byte[] { 1 });
        OnEmergencyPaused();
    }

    public static void Unpause()
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized to unpause");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        Storage.Delete(new byte[] { KeyGlobalPaused });
        OnEmergencyUnpaused();
    }

    public static void UnpauseViaProposal(ulong proposalId)
    {
        ConsumeGovernanceProposal(PrefixConsumedUnpause, proposalId, BuildUnpauseAction());
        Storage.Delete(new byte[] { KeyGlobalPaused });
        OnEmergencyUnpaused();
    }

    [Safe]
    public static byte[] BuildUnpauseAction() => ActionTagUnpause;

    [Safe]
    public static bool IsPaused()
    {
        return Storage.Get(new byte[] { KeyGlobalPaused }) != null;
    }

    public static void PauseChain(uint chainId)
    {
        AssertOwnerOrEmergencyCouncilWitness();
        Storage.Put(ChainPausedKey(chainId), new byte[] { 1 });
        OnChainPaused(chainId);
    }

    public static void UnpauseChain(uint chainId)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized to unpause chain");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        Storage.Delete(ChainPausedKey(chainId));
        OnChainUnpaused(chainId);
    }

    public static void UnpauseChainViaProposal(uint chainId, ulong proposalId)
    {
        ConsumeGovernanceProposal(PrefixConsumedUnpauseChain, proposalId, BuildUnpauseChainAction(chainId));
        Storage.Delete(ChainPausedKey(chainId));
        OnChainUnpaused(chainId);
    }

    [Safe]
    public static byte[] BuildUnpauseChainAction(uint chainId)
    {
        var buf = new byte[ActionTagUnpauseChain.Length + 4];
        for (var i = 0; i < ActionTagUnpauseChain.Length; i++) buf[i] = ActionTagUnpauseChain[i];
        WriteUInt32LittleEndian(buf, ActionTagUnpauseChain.Length, chainId);
        return buf;
    }

    [Safe]
    public static bool IsChainPaused(uint chainId)
    {
        if (IsPaused()) return true;
        return Storage.Get(ChainPausedKey(chainId)) != null;
    }

    // ─────────────── governance relay ───────────────

    /// <summary>
    /// Register a contract that this GovernanceController may relay approved proposals to. Owner only (pre-lock).
    /// </summary>
    public static void RegisterGovernanceTarget(UInt160 target)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        RegisterGovernanceTargetInternal(target);
    }

    /// <summary>Register a governance relay target via an approved + timelocked council proposal.</summary>
    public static void RegisterGovernanceTargetViaProposal(UInt160 target, ulong proposalId)
    {
        ConsumeGovernanceProposal(
            PrefixConsumedRegisterGovernanceTarget,
            proposalId,
            BuildRegisterGovernanceTargetAction(target));
        RegisterGovernanceTargetInternal(target);
    }

    /// <summary>Canonical proposal action bytes for <see cref="RegisterGovernanceTargetViaProposal"/>.</summary>
    [Safe]
    public static byte[] BuildRegisterGovernanceTargetAction(UInt160 target)
    {
        ExecutionEngine.Assert(target.IsValid && !target.IsZero, "invalid governance target");
        return BuildAddressAction(ActionTagRegisterGovernanceTarget, target);
    }

    private static void RegisterGovernanceTargetInternal(UInt160 target)
    {
        ExecutionEngine.Assert(target.IsValid && !target.IsZero, "invalid governance target");
        var existingIdxRaw = Storage.Get(GovernanceTargetReverseKey(target));
        if (existingIdxRaw != null)
        {
            var existingIdx = (uint)(BigInteger)existingIdxRaw;
            var disabledKey = GovernanceTargetDisabledKey(existingIdx);
            if (Storage.Get(disabledKey) != null)
            {
                Storage.Delete(disabledKey);
                OnGovernanceTargetRegistered(target);
            }
            return;
        }
        var count = GetGovernanceTargetCount();
        ExecutionEngine.Assert(count < MaxGovernanceTargets, "governance target registry full (256)");
        Storage.Put(GovernanceTargetKey(count), (byte[])target);
        Storage.Put(GovernanceTargetReverseKey(target), (BigInteger)count);
        Storage.Put(new byte[] { KeyGovernanceTargetCount }, (BigInteger)(count + 1));
        OnGovernanceTargetRegistered(target);
    }

    public static void UnregisterGovernanceTarget(uint targetIndex)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        UnregisterGovernanceTargetInternal(targetIndex);
    }

    public static void UnregisterGovernanceTargetViaProposal(uint targetIndex, ulong proposalId)
    {
        ConsumeGovernanceProposal(
            PrefixConsumedUnregisterGovernanceTarget,
            proposalId,
            BuildUnregisterGovernanceTargetAction(targetIndex));
        UnregisterGovernanceTargetInternal(targetIndex);
    }

    [Safe]
    public static byte[] BuildUnregisterGovernanceTargetAction(uint targetIndex)
    {
        var buf = new byte[ActionTagUnregisterGovernanceTarget.Length + 4];
        for (var i = 0; i < ActionTagUnregisterGovernanceTarget.Length; i++) buf[i] = ActionTagUnregisterGovernanceTarget[i];
        WriteUInt32LittleEndian(buf, ActionTagUnregisterGovernanceTarget.Length, targetIndex);
        return buf;
    }

    private static void UnregisterGovernanceTargetInternal(uint targetIndex)
    {
        ExecutionEngine.Assert(targetIndex < GetGovernanceTargetCount(), "governance target index out of range");
        var target = GetGovernanceTarget(targetIndex);
        ExecutionEngine.Assert(target.IsValid && !target.IsZero, "governance target not registered");
        var disabledKey = GovernanceTargetDisabledKey(targetIndex);
        if (Storage.Get(disabledKey) == null)
        {
            Storage.Put(disabledKey, new byte[] { 1 });
            OnGovernanceTargetUnregistered(target);
        }
    }

    [Safe]
    public static bool IsGovernanceTargetEnabled(uint index)
    {
        if (index >= GetGovernanceTargetCount()) return false;
        var target = GetGovernanceTarget(index);
        if (!target.IsValid || target.IsZero) return false;
        return Storage.Get(GovernanceTargetDisabledKey(index)) == null;
    }

    [Safe]
    public static uint GetGovernanceTargetCount()
    {
        var raw = Storage.Get(new byte[] { KeyGovernanceTargetCount });
        return raw == null ? 0 : (uint)(BigInteger)raw;
    }

    [Safe]
    public static UInt160 GetGovernanceTarget(uint index)
    {
        if (index >= GetGovernanceTargetCount()) return UInt160.Zero;
        var raw = Storage.Get(GovernanceTargetKey(index));
        return raw == null ? UInt160.Zero : (UInt160)raw;
    }

    public static void RelayGovernanceAction(uint targetIndex, byte[] action, ulong proposalId)
    {
        ExecutionEngine.Assert(action != null, "action required");
        var act = action!;
        ExecutionEngine.Assert(targetIndex < GetGovernanceTargetCount(), "governance target index out of range");
        var target = GetGovernanceTarget(targetIndex);
        ExecutionEngine.Assert(target.IsValid && !target.IsZero, "governance target not registered");
        ExecutionEngine.Assert(Storage.Get(GovernanceTargetDisabledKey(targetIndex)) == null, "governance target unregistered");

        ConsumeGovernanceProposal(PrefixConsumedRelay, targetIndex, proposalId, act);
        Contract.Call(target, "executeGovernanceProposal", CallFlags.All, act, proposalId);
        OnGovernanceActionRelayed(target, proposalId);
    }

    private static byte[] GovernanceTargetReverseKey(UInt160 target)
    {
        var k = new byte[1 + 20];
        k[0] = PrefixGovernanceTargetIndex;
        var b = (byte[])target;
        for (var i = 0; i < 20; i++) k[1 + i] = b[i];
        return k;
    }

    private static byte[] GovernanceTargetKey(uint index)
    {
        var k = new byte[2];
        k[0] = PrefixGovernanceTarget;
        k[1] = (byte)index;
        return k;
    }

    private static byte[] GovernanceTargetDisabledKey(uint index)
    {
        var k = new byte[2];
        k[0] = PrefixGovernanceTargetDisabled;
        k[1] = (byte)index;
        return k;
    }

    private static byte[] RelayConsumedKey(uint targetIndex, ulong proposalId)
    {
        var k = new byte[10];
        k[0] = PrefixConsumedRelay;
        k[1] = (byte)targetIndex;
        WriteUInt64LittleEndian(k, 2, proposalId);
        return k;
    }

    private static byte[] ChainPausedKey(uint chainId)
    {
        return new byte[] {
            PrefixChainPaused,
            (byte)chainId,
            (byte)(chainId >> 8),
            (byte)(chainId >> 16),
            (byte)(chainId >> 24)
        };
    }

    #endregion

    #region Sequencer Registry & Bond Integration

    public static void RegisterSequencer(uint chainId, ECPoint sequencerKey, UInt160 sequencerAddress)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        RegisterSequencerInternal(chainId, sequencerKey, sequencerAddress);
    }

    public static void RegisterSequencerViaProposal(
        uint chainId, ECPoint sequencerKey, UInt160 sequencerAddress, ulong proposalId)
    {
        ConsumeGovernanceProposal(
            PrefixConsumedRegisterSequencer,
            proposalId,
            BuildRegisterSequencerAction(chainId, sequencerKey, sequencerAddress));
        RegisterSequencerInternal(chainId, sequencerKey, sequencerAddress);
    }

    [Safe]
    public static byte[] BuildRegisterSequencerAction(uint chainId, ECPoint sequencerKey, UInt160 sequencerAddress)
    {
        var pk = (byte[])sequencerKey;
        ExecutionEngine.Assert(pk.Length == 33, "sequencer key must be 33-byte compressed ECPoint");
        ExecutionEngine.Assert(sequencerAddress.IsValid && !sequencerAddress.IsZero, "invalid sequencer address");
        var buf = new byte[ActionTagRegisterSequencer.Length + 4 + 33 + 20];
        var pos = 0;
        for (var i = 0; i < ActionTagRegisterSequencer.Length; i++) buf[pos++] = ActionTagRegisterSequencer[i];
        WriteUInt32LittleEndian(buf, pos, chainId); pos += 4;
        for (var i = 0; i < 33; i++) buf[pos++] = pk[i];
        var addr = (byte[])sequencerAddress;
        for (var i = 0; i < 20; i++) buf[pos++] = addr[i];
        return buf;
    }

    private static void RegisterSequencerInternal(uint chainId, ECPoint sequencerKey, UInt160 sequencerAddress)
    {
        ExecutionEngine.Assert(chainId > 0, "chainId 0 is reserved for L1");
        ExecutionEngine.Assert(sequencerAddress.IsValid && !sequencerAddress.IsZero, "invalid sequencer address");

        var key = SequencerKey(chainId, sequencerKey);
        var existingRaw = Storage.Get(key);
        if (existingRaw != null)
        {
            var oldAddr = (UInt160)existingRaw;
            if (!oldAddr.Equals(sequencerAddress))
            {
                AdjustSequencerActiveCount(chainId, oldAddr, -1);
                AdjustSequencerActiveCount(chainId, sequencerAddress, 1);
            }
        }
        else
        {
            AdjustSequencerActiveCount(chainId, sequencerAddress, 1);
        }

        Storage.Put(key, sequencerAddress);
        OnSequencerRegistered(chainId, sequencerKey, sequencerAddress);
    }

    public static void UnregisterSequencer(uint chainId, ECPoint sequencerKey)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        UnregisterSequencerInternal(chainId, sequencerKey);
    }

    public static void UnregisterSequencerViaProposal(uint chainId, ECPoint sequencerKey, ulong proposalId)
    {
        ConsumeGovernanceProposal(
            PrefixConsumedUnregisterSequencer,
            proposalId,
            BuildUnregisterSequencerAction(chainId, sequencerKey));
        UnregisterSequencerInternal(chainId, sequencerKey);
    }

    [Safe]
    public static byte[] BuildUnregisterSequencerAction(uint chainId, ECPoint sequencerKey)
    {
        var pk = (byte[])sequencerKey;
        ExecutionEngine.Assert(pk.Length == 33, "sequencer key must be 33-byte compressed ECPoint");
        var buf = new byte[ActionTagUnregisterSequencer.Length + 4 + 33];
        var pos = 0;
        for (var i = 0; i < ActionTagUnregisterSequencer.Length; i++) buf[pos++] = ActionTagUnregisterSequencer[i];
        WriteUInt32LittleEndian(buf, pos, chainId); pos += 4;
        for (var i = 0; i < 33; i++) buf[pos++] = pk[i];
        return buf;
    }

    private static void UnregisterSequencerInternal(uint chainId, ECPoint sequencerKey)
    {
        var key = SequencerKey(chainId, sequencerKey);
        var existingRaw = Storage.Get(key);
        ExecutionEngine.Assert(existingRaw != null, "sequencer not registered");
        var oldAddr = (UInt160)existingRaw!;
        Storage.Delete(key);
        AdjustSequencerActiveCount(chainId, oldAddr, -1);
        OnSequencerUnregistered(chainId, sequencerKey);
    }

    [Safe]
    public static bool IsSequencerRegistered(uint chainId, ECPoint sequencerKey)
    {
        return Storage.Get(SequencerKey(chainId, sequencerKey)) != null;
    }

    /// <summary>Returns true iff every compressed sequencer public key is registered for <paramref name="chainId"/>.</summary>
    [Safe]
    public static bool AreSequencersRegistered(uint chainId, ECPoint[] sequencerKeys)
    {
        if (chainId == 0 || sequencerKeys == null || sequencerKeys.Length == 0) return false;
        for (var i = 0; i < sequencerKeys.Length; i++)
        {
            if (Storage.Get(SequencerKey(chainId, sequencerKeys[i])) == null) return false;
        }
        return true;
    }

    [Safe]
    public static UInt160 GetSequencerAddress(uint chainId, ECPoint sequencerKey)
    {
        var raw = Storage.Get(SequencerKey(chainId, sequencerKey));
        return raw == null ? UInt160.Zero : (UInt160)raw;
    }

    /// <summary>Lock real GAS tokens to the contract as sequencer bond.</summary>
    public static void DepositBond(uint chainId, UInt160 sequencer, BigInteger amount)
    {
        ExecutionEngine.Assert(chainId > 0, "chainId 0 is reserved for L1");
        ExecutionEngine.Assert(sequencer.IsValid && !sequencer.IsZero, "invalid sequencer");
        ExecutionEngine.Assert(amount > 0, "amount must be positive");
        ExecutionEngine.Assert(Runtime.CheckWitness(sequencer), "sequencer must witness deposit");

        var pendingKey = PendingBondTransferKey(sequencer);
        ExecutionEngine.Assert(Storage.Get(pendingKey) == null, "bond transfer already in flight");
        Storage.Put(pendingKey, amount);

        ExecutionEngine.Assert(GAS.Transfer(sequencer, Runtime.ExecutingScriptHash, amount, null),
            "GAS transfer failed (insufficient balance or transfer rejected)");
        ExecutionEngine.Assert(Storage.Get(pendingKey) == null, "bond payment callback did not complete");

        var key = SequencerBondKey(chainId, sequencer);
        var cur = Storage.Get(key);
        var newBalance = cur == null ? amount : (BigInteger)cur! + amount;
        Storage.Put(key, newBalance);
        OnBondDeposited(chainId, sequencer, amount);
    }

    /// <summary>Accept only native GAS transfers initiated by <see cref="DepositBond"/>.</summary>
    public static void OnNEP17Payment(UInt160 from, BigInteger amount, object? data)
    {
        ExecutionEngine.Assert(Runtime.CallingScriptHash == GAS.Hash, "only native GAS accepted");
        ExecutionEngine.Assert(from.IsValid && !from.IsZero, "invalid payer");
        var pendingKey = PendingBondTransferKey(from);
        var expectedRaw = Storage.Get(pendingKey);
        ExecutionEngine.Assert(expectedRaw != null, "unsolicited GAS transfer rejected; use depositBond()");
        ExecutionEngine.Assert(amount == (BigInteger)expectedRaw!, "bond transfer amount mismatch");
        Storage.Delete(pendingKey);
    }

    /// <summary>Withdraw sequencer bond back to the sequencer.</summary>
    public static bool WithdrawBond(uint chainId, UInt160 sequencer, BigInteger amount)
    {
        ExecutionEngine.Assert(chainId > 0, "chainId 0 is reserved for L1");
        ExecutionEngine.Assert(sequencer.IsValid && !sequencer.IsZero, "invalid sequencer");
        ExecutionEngine.Assert(amount > 0, "amount must be positive");
        var ownerAuthorized = !IsGovernanceLocked() && Runtime.CheckWitness(GetOwner());
        ExecutionEngine.Assert(Runtime.CheckWitness(sequencer) || ownerAuthorized, "not authorized");

        var key = SequencerBondKey(chainId, sequencer);
        var cur = Storage.Get(key);
        ExecutionEngine.Assert(cur != null, "no bond recorded");
        var curBal = (BigInteger)cur!;
        ExecutionEngine.Assert(curBal >= amount, "insufficient bond balance");

        if (GetSequencerActiveCount(chainId, sequencer) > 0)
        {
            var minBond = GetMinBond();
            ExecutionEngine.Assert(curBal - amount >= minBond, "withdrawal would drop below minimum bond");
        }

        var contractBalance = GAS.BalanceOf(Runtime.ExecutingScriptHash);
        ExecutionEngine.Assert(contractBalance >= amount, "contract lacks GAS escrow");

        var newBal = curBal - amount;
        if (newBal == 0) Storage.Delete(key);
        else Storage.Put(key, newBal);

        ExecutionEngine.Assert(GAS.Transfer(Runtime.ExecutingScriptHash, sequencer, amount, null),
            "GAS transfer failed");

        OnBondWithdrawn(chainId, sequencer, amount);
        return true;
    }

    /// <summary>Slash sequencer bond by transferring GAS to recipient. Owner only (pre-lock).</summary>
    public static void SlashSequencer(uint chainId, UInt160 sequencer, BigInteger amount, UInt160 recipient)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized to slash");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        SlashSequencerInternal(chainId, sequencer, amount, recipient);
    }

    public static void SlashSequencerViaProposal(
        uint chainId, UInt160 sequencer, BigInteger amount, UInt160 recipient, ulong proposalId)
    {
        ConsumeGovernanceProposal(
            PrefixConsumedSlashSequencer,
            proposalId,
            BuildSlashSequencerAction(chainId, sequencer, amount, recipient));
        SlashSequencerInternal(chainId, sequencer, amount, recipient);
    }

    [Safe]
    public static byte[] BuildSlashSequencerAction(
        uint chainId, UInt160 sequencer, BigInteger amount, UInt160 recipient)
    {
        ExecutionEngine.Assert(chainId > 0, "chainId 0 is reserved for L1");
        ExecutionEngine.Assert(sequencer.IsValid && !sequencer.IsZero, "invalid sequencer");
        ExecutionEngine.Assert(recipient.IsValid && !recipient.IsZero, "invalid recipient");
        ExecutionEngine.Assert(amount > 0, "amount must be positive");
        var amtBytes = ToUnsignedLittleEndian(amount);
        var buf = new byte[ActionTagSlashSequencer.Length + 4 + 20 + 20 + 4 + amtBytes.Length];
        var pos = 0;
        for (var i = 0; i < ActionTagSlashSequencer.Length; i++) buf[pos++] = ActionTagSlashSequencer[i];
        WriteUInt32LittleEndian(buf, pos, chainId); pos += 4;
        var seqBytes = (byte[])sequencer;
        for (var i = 0; i < 20; i++) buf[pos++] = seqBytes[i];
        var recBytes = (byte[])recipient;
        for (var i = 0; i < 20; i++) buf[pos++] = recBytes[i];
        WriteUInt32LittleEndian(buf, pos, (uint)amtBytes.Length); pos += 4;
        for (var i = 0; i < amtBytes.Length; i++) buf[pos++] = amtBytes[i];
        return buf;
    }

    private static void SlashSequencerInternal(uint chainId, UInt160 sequencer, BigInteger amount, UInt160 recipient)
    {
        ExecutionEngine.Assert(chainId > 0, "chainId 0 is reserved for L1");
        ExecutionEngine.Assert(sequencer.IsValid && !sequencer.IsZero, "invalid sequencer");
        ExecutionEngine.Assert(recipient.IsValid && !recipient.IsZero, "invalid recipient");
        ExecutionEngine.Assert(amount > 0, "amount must be positive");

        var key = SequencerBondKey(chainId, sequencer);
        var cur = Storage.Get(key);
        ExecutionEngine.Assert(cur != null, "no bond recorded");
        var curBal = (BigInteger)cur!;
        ExecutionEngine.Assert(curBal >= amount, "slash exceeds balance");

        var contractBalance = GAS.BalanceOf(Runtime.ExecutingScriptHash);
        ExecutionEngine.Assert(contractBalance >= amount, "contract lacks GAS escrow");

        var newBal = curBal - amount;
        if (newBal == 0) Storage.Delete(key);
        else Storage.Put(key, newBal);

        ExecutionEngine.Assert(GAS.Transfer(Runtime.ExecutingScriptHash, recipient, amount, null),
            "GAS transfer failed");

        OnBondSlashed(chainId, sequencer, amount, recipient);
    }

    private static void AdjustSequencerActiveCount(uint chainId, UInt160 address, int delta)
    {
        var countKey = SequencerActiveCountKey(chainId, address);
        var raw = Storage.Get(countKey);
        var cur = raw == null ? 0 : (BigInteger)raw;
        var next = cur + delta;
        if (next <= 0) Storage.Delete(countKey);
        else Storage.Put(countKey, next);
    }

    private static BigInteger GetSequencerActiveCount(uint chainId, UInt160 address)
    {
        var raw = Storage.Get(SequencerActiveCountKey(chainId, address));
        return raw == null ? 0 : (BigInteger)raw;
    }

    private static byte[] SequencerActiveCountKey(uint chainId, UInt160 address)
    {
        var res = new byte[1 + 4 + 20];
        res[0] = PrefixSequencerActiveCount;
        WriteUInt32LittleEndian(res, 1, chainId);
        var b = (byte[])address;
        for (var i = 0; i < 20; i++) res[5 + i] = b[i];
        return res;
    }

    private static byte[] PendingBondTransferKey(UInt160 sequencer)
    {
        var res = new byte[1 + 20];
        res[0] = PrefixPendingBondTransfer;
        var b = (byte[])sequencer;
        for (var i = 0; i < 20; i++) res[1 + i] = b[i];
        return res;
    }

    [Safe]
    public static BigInteger GetSequencerBond(uint chainId, UInt160 sequencer)
    {
        var raw = Storage.Get(SequencerBondKey(chainId, sequencer));
        return raw == null ? 0 : (BigInteger)raw;
    }

    [Safe]
    public static bool HasMinBond(uint chainId, UInt160 sequencer)
    {
        var bond = GetSequencerBond(chainId, sequencer);
        var minBond = GetMinBond();
        return bond >= minBond;
    }

    [Safe]
    public static BigInteger GetMinBond()
    {
        var raw = Storage.Get(new byte[] { KeyMinBond });
        return raw == null ? 0 : (BigInteger)raw;
    }

    /// <summary>Set the minimum required sequencer bond. Owner only (pre-lock).</summary>
    public static void SetMinBond(BigInteger minBond)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        SetMinBondInternal(minBond);
    }

    /// <summary>Set the minimum required sequencer bond via an approved + timelocked council proposal.</summary>
    public static void SetMinBondViaProposal(BigInteger minBond, ulong proposalId)
    {
        ConsumeGovernanceProposal(PrefixConsumedSetMinBond, proposalId, BuildSetMinBondAction(minBond));
        SetMinBondInternal(minBond);
    }

    /// <summary>Canonical proposal action bytes for <see cref="SetMinBondViaProposal"/>.</summary>
    [Safe]
    public static byte[] BuildSetMinBondAction(BigInteger minBond)
    {
        ExecutionEngine.Assert(minBond >= 0, "min bond must be non-negative");
        var amtBytes = minBond == 0 ? new byte[0] : ToUnsignedLittleEndian(minBond);
        var buf = new byte[ActionTagSetMinBond.Length + 4 + amtBytes.Length];
        var pos = 0;
        for (var i = 0; i < ActionTagSetMinBond.Length; i++) buf[pos++] = ActionTagSetMinBond[i];
        WriteUInt32LittleEndian(buf, pos, (uint)amtBytes.Length); pos += 4;
        for (var i = 0; i < amtBytes.Length; i++) buf[pos++] = amtBytes[i];
        return buf;
    }

    private static void SetMinBondInternal(BigInteger minBond)
    {
        ExecutionEngine.Assert(minBond >= 0, "min bond must be non-negative");
        Storage.Put(new byte[] { KeyMinBond }, minBond);
    }

    private static byte[] SequencerKey(uint chainId, ECPoint pubkey)
    {
        var b = (byte[])pubkey;
        ExecutionEngine.Assert(b.Length == 33, "sequencer key must be 33-byte compressed ECPoint");
        var res = new byte[1 + 4 + 33];
        res[0] = PrefixSequencer;
        res[1] = (byte)chainId;
        res[2] = (byte)(chainId >> 8);
        res[3] = (byte)(chainId >> 16);
        res[4] = (byte)(chainId >> 24);
        for (var i = 0; i < 33; i++) res[5 + i] = b[i];
        return res;
    }

    private static byte[] SequencerBondKey(uint chainId, UInt160 sequencer)
    {
        var res = new byte[1 + 4 + 20];
        res[0] = PrefixSequencerBond;
        res[1] = (byte)chainId;
        res[2] = (byte)(chainId >> 8);
        res[3] = (byte)(chainId >> 16);
        res[4] = (byte)(chainId >> 24);
        var b = (byte[])sequencer;
        for (var i = 0; i < 20; i++) res[5 + i] = b[i];
        return res;
    }

    #endregion
}
