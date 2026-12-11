using System;
using System.Numerics;
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;
using UInt160 = Neo.SmartContract.Framework.UInt160;

namespace NeoHub.GovernanceController;

public partial class GovernanceControllerContract
{
    private const byte PrefixConsumedApproveVerifier = 0x59;
    private const byte PrefixConsumedRevokeVerifier = 0x5A;
    private const byte PrefixConsumedApproveBridge = 0x5B;
    private const byte PrefixConsumedRevokeBridge = 0x5C;
    private const byte PrefixConsumedSetUpgradeWindows = 0x5E;

    private static readonly byte[] ActionTagSetImmutableFlag = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'I', (byte)'m', (byte)'m', (byte)'u', (byte)'t', (byte)'a', (byte)'b', (byte)'l', (byte)'e',
        (byte)'F', (byte)'l', (byte)'a', (byte)'g'
    };

    private static readonly byte[] ActionTagApproveVerifier = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'a', (byte)'p', (byte)'p', (byte)'r', (byte)'o', (byte)'v', (byte)'e',
        (byte)'V', (byte)'e', (byte)'r', (byte)'i', (byte)'f', (byte)'i', (byte)'e', (byte)'r'
    };

    private static readonly byte[] ActionTagRevokeVerifier = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'r', (byte)'e', (byte)'v', (byte)'o', (byte)'k', (byte)'e',
        (byte)'V', (byte)'e', (byte)'r', (byte)'i', (byte)'f', (byte)'i', (byte)'e', (byte)'r'
    };

    private static readonly byte[] ActionTagApproveBridge = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'a', (byte)'p', (byte)'p', (byte)'r', (byte)'o', (byte)'v', (byte)'e',
        (byte)'B', (byte)'r', (byte)'i', (byte)'d', (byte)'g', (byte)'e'
    };

    private static readonly byte[] ActionTagRevokeBridge = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'r', (byte)'e', (byte)'v', (byte)'o', (byte)'k', (byte)'e',
        (byte)'B', (byte)'r', (byte)'i', (byte)'d', (byte)'g', (byte)'e'
    };

    private static readonly byte[] ActionTagSetUpgradeWindows = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'U', (byte)'p', (byte)'g', (byte)'r', (byte)'a', (byte)'d', (byte)'e',
        (byte)'W', (byte)'i', (byte)'n', (byte)'d', (byte)'o', (byte)'w', (byte)'s'
    };

    // ─────────────────────────────────────────────────────────────────────────
    // Staged-upgrade lifecycle (notice → execution → cooldown).
    //
    // ADVISORY / OBSERVABILITY ONLY. The methods below model a richer proposal
    // lifecycle (notice window, bounded execution window, post-execution cooldown,
    // single-execution marker) for off-chain dashboards / operator runbooks. They
    // are NOT part of the enforced execution gate: every *ViaProposal consumer in the
    // system (SetImmutableFlagViaProposal, SetAdmissionModeViaProposal, and the relay)
    // gates SOLELY on isApprovedAndTimelocked + matchesProposalPayload + its own
    // per-proposalId consumed/replay flag (plus the CancelProposal veto).
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>Set staged-upgrade timing windows (advisory). Owner only (pre-lock).</summary>
    public static void SetUpgradeWindows(uint noticeSeconds, uint executionWindowSeconds, uint cooldownSeconds)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        SetUpgradeWindowsInternal(noticeSeconds, executionWindowSeconds, cooldownSeconds);
    }

    /// <summary>Set staged-upgrade timing windows via an approved + timelocked council proposal.</summary>
    public static void SetUpgradeWindowsViaProposal(
        uint noticeSeconds, uint executionWindowSeconds, uint cooldownSeconds, ulong proposalId)
    {
        ConsumeGovernanceProposal(
            PrefixConsumedSetUpgradeWindows,
            proposalId,
            BuildSetUpgradeWindowsAction(noticeSeconds, executionWindowSeconds, cooldownSeconds));
        SetUpgradeWindowsInternal(noticeSeconds, executionWindowSeconds, cooldownSeconds);
    }

    /// <summary>Canonical proposal action bytes for <see cref="SetUpgradeWindowsViaProposal"/>.</summary>
    [Safe]
    public static byte[] BuildSetUpgradeWindowsAction(
        uint noticeSeconds, uint executionWindowSeconds, uint cooldownSeconds)
    {
        ExecutionEngine.Assert(noticeSeconds > 0, "notice must be positive");
        ExecutionEngine.Assert(executionWindowSeconds > 0, "execution window must be positive");
        ExecutionEngine.Assert(cooldownSeconds > 0, "cooldown must be positive");
        var buf = new byte[ActionTagSetUpgradeWindows.Length + 12];
        var pos = 0;
        for (var i = 0; i < ActionTagSetUpgradeWindows.Length; i++) buf[pos++] = ActionTagSetUpgradeWindows[i];
        WriteUInt32LittleEndian(buf, pos, noticeSeconds); pos += 4;
        WriteUInt32LittleEndian(buf, pos, executionWindowSeconds); pos += 4;
        WriteUInt32LittleEndian(buf, pos, cooldownSeconds);
        return buf;
    }

    private static void SetUpgradeWindowsInternal(uint noticeSeconds, uint executionWindowSeconds, uint cooldownSeconds)
    {
        ExecutionEngine.Assert(noticeSeconds > 0, "notice must be positive");
        ExecutionEngine.Assert(executionWindowSeconds > 0, "execution window must be positive");
        ExecutionEngine.Assert(cooldownSeconds > 0, "cooldown must be positive");
        Storage.Put(new byte[] { KeyUpgradeNoticeSeconds }, (BigInteger)noticeSeconds);
        Storage.Put(new byte[] { KeyUpgradeExecutionWindowSeconds }, (BigInteger)executionWindowSeconds);
        Storage.Put(new byte[] { KeyUpgradeCooldownSeconds }, (BigInteger)cooldownSeconds);
        OnUpgradeWindowsSet(noticeSeconds, executionWindowSeconds, cooldownSeconds);
    }

    /// <summary>Notice period, in seconds, after a proposal reaches threshold.</summary>
    [Safe]
    public static uint GetUpgradeNoticeSeconds()
    {
        var raw = Storage.Get(new byte[] { KeyUpgradeNoticeSeconds });
        return raw == null ? GetTimelockSeconds() : (uint)(BigInteger)raw;
    }

    /// <summary>Execution window length, in seconds, after notice completes.</summary>
    [Safe]
    public static uint GetUpgradeExecutionWindowSeconds()
    {
        var raw = Storage.Get(new byte[] { KeyUpgradeExecutionWindowSeconds });
        return raw == null ? GetTimelockSeconds() : (uint)(BigInteger)raw;
    }

    /// <summary>Post-execution cool-down window, in seconds.</summary>
    [Safe]
    public static uint GetUpgradeCooldownSeconds()
    {
        var raw = Storage.Get(new byte[] { KeyUpgradeCooldownSeconds });
        return raw == null ? GetTimelockSeconds() : (uint)(BigInteger)raw;
    }

    /// <summary>Runtime.Time ms at which the proposal was marked executed, or 0.</summary>
    [Safe]
    public static ulong GetProposalExecutedAt(ulong proposalId)
    {
        var raw = Storage.Get(ProposalIdKey(PrefixProposalExecutedAt, proposalId));
        return raw == null ? 0UL : (ulong)(BigInteger)raw;
    }

    /// <summary>
    /// Current staged-upgrade phase:
    /// 0=pending, 1=notice, 2=executable, 3=cooldown, 4=complete, 5=expired.
    /// </summary>
    [Safe]
    public static byte GetProposalStage(ulong proposalId)
    {
        if (Storage.Get(ProposalKey(proposalId)) == null) return StagePending;
        if (IsVetoed(proposalId)) return StageVetoed;
        if (GetProposalEpoch(proposalId) != GetCouncilEpoch()) return StageExpired;
        var approvedAt = GetApprovedAt(proposalId);
        if (approvedAt == 0UL) return StagePending;

        var noticeEnd = approvedAt + (ulong)GetUpgradeNoticeSeconds() * 1000UL;
        if (Runtime.Time < noticeEnd) return StageNotice;

        var executedAt = GetProposalExecutedAt(proposalId);
        if (executedAt == 0UL)
        {
            var markedRaw = Storage.Get(ProposalIdKey(PrefixProposalMarkedExecutedAt, proposalId));
            if (markedRaw != null) executedAt = (ulong)(BigInteger)markedRaw;
        }
        if (executedAt > 0UL)
        {
            var cooldownEnd = executedAt + (ulong)GetUpgradeCooldownSeconds() * 1000UL;
            return Runtime.Time < cooldownEnd ? StageCooldown : StageComplete;
        }

        var executionEnd = noticeEnd + (ulong)GetUpgradeExecutionWindowSeconds() * 1000UL;
        return Runtime.Time <= executionEnd ? StageExecutable : StageExpired;
    }

    /// <summary>True when a proposal is approved and currently inside its execution window.</summary>
    [Safe]
    public static bool IsInExecutionWindow(ulong proposalId)
    {
        return GetProposalStage(proposalId) == StageExecutable;
    }

    /// <summary>
    /// Advisory marker: record that a proposal was executed so the staged-upgrade stage view
    /// (<see cref="GetProposalStage"/>) reports cooldown/complete for dashboards. Owner only.
    /// Does not write <see cref="PrefixProposalExecutedAt"/> so advisory markers can never suppress <see cref="CancelProposal"/>.
    /// </summary>
    public static void MarkProposalExecuted(ulong proposalId)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        ExecutionEngine.Assert(IsInExecutionWindow(proposalId), "proposal not executable");
        ExecutionEngine.Assert(GetProposalExecutedAt(proposalId) == 0UL, "proposal already executed");
        var key = ProposalIdKey(PrefixProposalMarkedExecutedAt, proposalId);
        ExecutionEngine.Assert(Storage.Get(key) == null, "proposal already executed");
        Storage.Put(key, (BigInteger)Runtime.Time);
        OnProposalExecuted(proposalId, Runtime.Time);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // §16.1 semi-permissionless admission gate: approved verifier + bridge sets
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>Approve a verifier contract for §16.1 semi-permissionless admission. Owner only (pre-lock).</summary>
    public static void ApproveVerifier(UInt160 verifier)
    {
        ExecutionEngine.Assert(verifier.IsValid && !verifier.IsZero, "invalid verifier");
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        ApproveVerifierInternal(verifier);
    }

    /// <summary>Approve a verifier contract via an approved + timelocked council proposal.</summary>
    public static void ApproveVerifierViaProposal(UInt160 verifier, ulong proposalId)
    {
        ConsumeGovernanceProposal(PrefixConsumedApproveVerifier, proposalId, BuildApproveVerifierAction(verifier));
        ApproveVerifierInternal(verifier);
    }

    /// <summary>Canonical proposal action bytes for <see cref="ApproveVerifierViaProposal"/>.</summary>
    [Safe]
    public static byte[] BuildApproveVerifierAction(UInt160 verifier)
    {
        ExecutionEngine.Assert(verifier.IsValid && !verifier.IsZero, "invalid verifier");
        return BuildAddressAction(ActionTagApproveVerifier, verifier);
    }

    private static void ApproveVerifierInternal(UInt160 verifier)
    {
        Storage.Put(VerifierKey(verifier), new byte[] { 1 });
        OnVerifierApproved(verifier);
    }

    /// <summary>Revoke a previously-approved verifier. Owner only (pre-lock).</summary>
    public static void RevokeVerifier(UInt160 verifier)
    {
        ExecutionEngine.Assert(verifier.IsValid && !verifier.IsZero, "invalid verifier");
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        RevokeVerifierInternal(verifier);
    }

    /// <summary>Revoke an approved verifier via an approved + timelocked council proposal.</summary>
    public static void RevokeVerifierViaProposal(UInt160 verifier, ulong proposalId)
    {
        ConsumeGovernanceProposal(PrefixConsumedRevokeVerifier, proposalId, BuildRevokeVerifierAction(verifier));
        RevokeVerifierInternal(verifier);
    }

    /// <summary>Canonical proposal action bytes for <see cref="RevokeVerifierViaProposal"/>.</summary>
    [Safe]
    public static byte[] BuildRevokeVerifierAction(UInt160 verifier)
    {
        ExecutionEngine.Assert(verifier.IsValid && !verifier.IsZero, "invalid verifier");
        return BuildAddressAction(ActionTagRevokeVerifier, verifier);
    }

    private static void RevokeVerifierInternal(UInt160 verifier)
    {
        Storage.Delete(VerifierKey(verifier));
        OnVerifierRevoked(verifier);
    }

    /// <summary>True if <paramref name="verifier"/> is in the approved-verifier set.</summary>
    [Safe]
    public static bool IsApprovedVerifier(UInt160 verifier)
    {
        return Storage.Get(VerifierKey(verifier)) != null;
    }

    /// <summary>Approve a bridge-adapter contract for §16.1 semi-permissionless admission. Owner only (pre-lock).</summary>
    public static void ApproveBridgeAdapter(UInt160 bridge)
    {
        ExecutionEngine.Assert(bridge.IsValid && !bridge.IsZero, "invalid bridge");
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        ApproveBridgeAdapterInternal(bridge);
    }

    /// <summary>Approve a bridge-adapter contract via an approved + timelocked council proposal.</summary>
    public static void ApproveBridgeAdapterViaProposal(UInt160 bridge, ulong proposalId)
    {
        ConsumeGovernanceProposal(PrefixConsumedApproveBridge, proposalId, BuildApproveBridgeAdapterAction(bridge));
        ApproveBridgeAdapterInternal(bridge);
    }

    /// <summary>Canonical proposal action bytes for <see cref="ApproveBridgeAdapterViaProposal"/>.</summary>
    [Safe]
    public static byte[] BuildApproveBridgeAdapterAction(UInt160 bridge)
    {
        ExecutionEngine.Assert(bridge.IsValid && !bridge.IsZero, "invalid bridge");
        return BuildAddressAction(ActionTagApproveBridge, bridge);
    }

    private static void ApproveBridgeAdapterInternal(UInt160 bridge)
    {
        Storage.Put(BridgeKey(bridge), new byte[] { 1 });
        OnBridgeAdapterApproved(bridge);
    }

    /// <summary>Revoke a previously-approved bridge adapter. Owner only (pre-lock).</summary>
    public static void RevokeBridgeAdapter(UInt160 bridge)
    {
        ExecutionEngine.Assert(bridge.IsValid && !bridge.IsZero, "invalid bridge");
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        RevokeBridgeAdapterInternal(bridge);
    }

    /// <summary>Revoke a bridge-adapter contract via an approved + timelocked council proposal.</summary>
    public static void RevokeBridgeAdapterViaProposal(UInt160 bridge, ulong proposalId)
    {
        ConsumeGovernanceProposal(PrefixConsumedRevokeBridge, proposalId, BuildRevokeBridgeAdapterAction(bridge));
        RevokeBridgeAdapterInternal(bridge);
    }

    /// <summary>Canonical proposal action bytes for <see cref="RevokeBridgeAdapterViaProposal"/>.</summary>
    [Safe]
    public static byte[] BuildRevokeBridgeAdapterAction(UInt160 bridge)
    {
        ExecutionEngine.Assert(bridge.IsValid && !bridge.IsZero, "invalid bridge");
        return BuildAddressAction(ActionTagRevokeBridge, bridge);
    }

    private static void RevokeBridgeAdapterInternal(UInt160 bridge)
    {
        Storage.Delete(BridgeKey(bridge));
        OnBridgeAdapterRevoked(bridge);
    }

    /// <summary>True if <paramref name="bridge"/> is in the approved-bridge-adapter set.</summary>
    [Safe]
    public static bool IsApprovedBridgeAdapter(UInt160 bridge)
    {
        return Storage.Get(BridgeKey(bridge)) != null;
    }

    /// <summary>Set a permanent restriction flag. Once set, the flag can never be cleared. Owner only (pre-lock).</summary>
    public static void SetImmutableFlag(byte flagId)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        var key = ImmutableFlagKey(flagId);
        if (Storage.Get(key) == null)
        {
            Storage.Put(key, new byte[] { 1 });
            OnImmutableFlagSet(flagId);
        }
    }

    /// <summary>Council-approved + timelocked path for setting a permanent restriction flag.</summary>
    public static void SetImmutableFlagViaProposal(byte flagId, ulong proposalId)
    {
        ConsumeGovernanceProposal(PrefixConsumedSetImmutable, proposalId, BuildSetImmutableFlagAction(flagId));
        var key = ImmutableFlagKey(flagId);
        if (Storage.Get(key) == null)
        {
            Storage.Put(key, new byte[] { 1 });
            OnImmutableFlagSet(flagId);
        }
    }

    /// <summary>Canonical proposal action bytes for <see cref="SetImmutableFlagViaProposal"/>.</summary>
    [Safe]
    public static byte[] BuildSetImmutableFlagAction(byte flagId)
    {
        var buf = new byte[ActionTagSetImmutableFlag.Length + 1];
        for (var i = 0; i < ActionTagSetImmutableFlag.Length; i++) buf[i] = ActionTagSetImmutableFlag[i];
        buf[ActionTagSetImmutableFlag.Length] = flagId;
        return buf;
    }

    /// <summary>True if <paramref name="flagId"/> has been set as a permanent restriction.</summary>
    [Safe]
    public static bool IsImmutable(byte flagId)
    {
        return Storage.Get(ImmutableFlagKey(flagId)) != null;
    }

    private static byte[] ImmutableFlagKey(byte flagId) => new byte[] { PrefixImmutableFlag, flagId };

    private static byte[] VerifierKey(UInt160 verifier)
    {
        var k = new byte[1 + 20];
        k[0] = PrefixApprovedVerifier;
        var b = (byte[])verifier;
        for (var i = 0; i < 20; i++) k[1 + i] = b[i];
        return k;
    }

    private static byte[] BridgeKey(UInt160 bridge)
    {
        var k = new byte[1 + 20];
        k[0] = PrefixApprovedBridge;
        var b = (byte[])bridge;
        for (var i = 0; i < 20; i++) k[1 + i] = b[i];
        return k;
    }
}
