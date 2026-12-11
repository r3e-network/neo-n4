using System;
using System.ComponentModel;
using System.Numerics;
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;
using UInt160 = Neo.SmartContract.Framework.UInt160;

namespace NeoHub.GovernanceController;

/// <summary>
/// L1 governance controller. Holds the council, verifier-upgrade timelock, L2 admission
/// policy, and proposal lifecycle for cross-cutting NeoHub changes. See doc.md §16
/// (Governance) and §17 (verifier upgrade attack mitigations).
/// </summary>
[DisplayName("NeoHub.GovernanceController")]
[ContractAuthor("R3E Network", "dev@r3e.network")]
[ContractDescription("Governance controller for the Neo Elastic Network: council, timelocks, admission policy.")]
[ContractVersion("0.1.0")]
[ContractSourceCode("https://github.com/r3e-network/neo-n4/tree/master/contracts/NeoHub.GovernanceController")]
[ContractPermission(Permission.Any, Method.Any)]
public partial class GovernanceControllerContract : SmartContract
{
    private const byte PrefixCouncilMember = 0x01;       // 0x01 + memberKey(33B) → 1
    private const byte KeyCouncilCount = 0x02;
    private const byte KeyCouncilThreshold = 0x03;
    private const byte KeyTimelockSeconds = 0x04;
    private const byte KeyAdmissionMode = 0x05;          // 0=permissioned 1=semi-permissionless 2=permissionless
    private const byte PrefixProposal = 0x06;             // 0x06 + proposalId(8B) → encoded proposal
    private const byte PrefixApproval = 0x07;             // 0x07 + proposalId(8B) + memberKey(33B) → 1
    private const byte KeyNextProposalId = 0x08;
    private const byte PrefixApprovalCount = 0x09;        // 0x09 + proposalId(8B) → BigInteger count
    private const byte PrefixApprovedVerifier = 0x0A;    // 0x0A + verifierHash(20B) → 1   (§16.1 semi-permissionless gate)
    private const byte PrefixApprovedBridge = 0x0B;      // 0x0B + bridgeHash(20B) → 1     (§16.1 semi-permissionless gate)
    private const byte PrefixApprovedAt = 0x0C;           // 0x0C + proposalId(8B) → BigInteger unix-seconds when threshold first hit
    private const byte PrefixImmutableFlag = 0x0D;        // 0x0D + flagId(1B) → 1 (once set, never cleared — ZKsync PermanentRestriction equivalent)
    private const byte PrefixConsumedSetImmutable = 0x0E; // 0x0E + proposalId(8B) → 1 (replay protection for SetImmutableFlagViaProposal)
    private const byte KeyUpgradeNoticeSeconds = 0x0F;
    private const byte KeyUpgradeExecutionWindowSeconds = 0x10;
    private const byte KeyUpgradeCooldownSeconds = 0x11;
    private const byte PrefixProposalExecutedAt = 0x12;   // 0x12 + proposalId(8B) → Runtime.Time ms
    private const byte PrefixConsumedSetAdmissionMode = 0x13; // 0x13 + proposalId(8B) → 1 (replay protection for SetAdmissionModeViaProposal)
    private const byte PrefixProposalVetoed = 0x14;        // 0x14 + proposalId(8B) → 1 (council/owner brake; IsApprovedAndTimelocked returns false once set)
    private const byte KeyCouncilEpoch = 0x15;
    private const byte PrefixProposalEpoch = 0x16;         // 0x16 + proposalId(8B) → council epoch at creation
    private const byte PrefixConsumedRotateCouncil = 0x17; // 0x17 + proposalId(8B) → 1
    private const byte PrefixProposalMarkedExecutedAt = 0x18; // 0x18 + proposalId(8B) → advisory Runtime.Time ms

    // Emergency pause & Sequencer registry/bond integration
    private const byte KeyEmergencyCouncil = 0x30;
    private const byte KeyGlobalPaused = 0x31;
    private const byte PrefixChainPaused = 0x32;           // 0x32 + chainId(4B) → 1
    private const byte PrefixSequencer = 0x40;             // 0x40 + chainId(4B) + pubkey(33B) → 20B address

    // Governance relay: contracts whose owner is transferred to this GovernanceController
    // (RollupHub, SharedBridge) need a way for an approved proposal to reach them.
    //
    // `Runtime.CheckWitness(governanceControllerHash)` succeeds when the CALLER IS this
    // contract (see ApplicationEngine.CheckWitnessInternal: `if (hash.Equals(CallingScriptHash))
    // return true;`). A transaction signed by an EOA can never satisfy it. So without an
    // outbound relay the governance-locked contracts' privileged entry points are
    // permanently unreachable — the system would enter an unrecoverable state the moment
    // governance is locked.
    private const byte KeyGovernanceTargetCount = 0x50;    // number of registered relay targets
    private const byte PrefixGovernanceTarget = 0x51;      // 0x51 + index(1B) → 20B target hash
    private const byte PrefixConsumedRelay = 0x52;          // 0x52 + targetIndex(1B) + proposalId(8B) → 1
    private const byte PrefixGovernanceTargetIndex = 0x53; // 0x53 + target(20B) → index
    private const byte PrefixSequencerBond = 0x42;         // 0x42 + chainId(4B) + sequencer(20B) → BigInteger
    private const byte KeyMinBond = 0x43;
    private const byte PrefixPendingBondTransfer = 0x44;   // 0x44 + sequencer(20B) → expected amount
    private const byte PrefixSequencerActiveCount = 0x45;  // 0x45 + chainId(4B) + address(20B) → active key count
    private const byte PrefixConsumedUnpause = 0x54;
    private const byte PrefixConsumedUnpauseChain = 0x55;
    private const byte PrefixConsumedSlashSequencer = 0x56;
    private const byte PrefixConsumedRegisterSequencer = 0x57;
    private const byte PrefixConsumedUnregisterSequencer = 0x58;

    private const byte KeyGovernanceLocked = 0xFE;
    private const byte KeyOwner = 0xFF;

    private const uint MaxCouncilMembers = 64;

    /// <summary>
    /// Hard cap on registered governance relay targets. The target index is embedded in a
    /// single key byte (<see cref="GovernanceTargetKey"/> / <see cref="RelayConsumedKey"/>),
    /// so indices beyond 255 would truncate and collide — see RegisterGovernanceTarget.
    /// </summary>
    private const uint MaxGovernanceTargets = 256;
    private const ulong InitialCouncilEpoch = 1;

    public const byte StagePending = 0;
    public const byte StageNotice = 1;
    public const byte StageExecutable = 2;
    public const byte StageCooldown = 3;
    public const byte StageComplete = 4;
    public const byte StageExpired = 5;
    public const byte StageVetoed = 6;

    /// <summary>Emitted whenever a proposal is registered.</summary>
    [DisplayName("ProposalCreated")]
    public static event Action<ulong, byte[]> OnProposalCreated = default!;

    /// <summary>Emitted whenever a council member approves a proposal.</summary>
    [DisplayName("ProposalApproved")]
    public static event Action<ulong, ECPoint> OnProposalApproved = default!;

    /// <summary>Emitted the first time an immutable flag is set. Re-setting an already-set flag is a no-op and does not re-emit.</summary>
    [DisplayName("ImmutableFlagSet")]
    public static event Action<byte> OnImmutableFlagSet = default!;

    /// <summary>Emitted when staged-upgrade timing windows are changed.</summary>
    [DisplayName("UpgradeWindowsSet")]
    public static event Action<uint, uint, uint> OnUpgradeWindowsSet = default!;

    /// <summary>Emitted when a proposal is marked executed and enters cool-down.</summary>
    [DisplayName("ProposalExecuted")]
    public static event Action<ulong, ulong> OnProposalExecuted = default!;

    /// <summary>Emitted the first time a proposal is vetoed via <c>CancelProposal</c>. Re-vetoing is a no-op and does not re-emit.</summary>
    [DisplayName("ProposalVetoed")]
    public static event Action<ulong> OnProposalVetoed = default!;

    /// <summary>Emitted after an atomic council rotation advances the governance epoch.</summary>
    [DisplayName("CouncilRotated")]
    public static event Action<ulong, ulong, ulong, uint, uint> OnCouncilRotated = default!;

    /// <summary>Emitted when the admission mode changes.</summary>
    [DisplayName("AdmissionModeChanged")]
    public static event Action<byte> OnAdmissionModeChanged = default!;

    /// <summary>Emitted when a verifier is approved for semi-permissionless admission.</summary>
    [DisplayName("VerifierApproved")]
    public static event Action<UInt160> OnVerifierApproved = default!;

    /// <summary>Emitted when a verifier is revoked from the semi-permissionless set.</summary>
    [DisplayName("VerifierRevoked")]
    public static event Action<UInt160> OnVerifierRevoked = default!;

    /// <summary>Emitted when a bridge adapter is approved for semi-permissionless admission.</summary>
    [DisplayName("BridgeAdapterApproved")]
    public static event Action<UInt160> OnBridgeAdapterApproved = default!;

    /// <summary>Emitted when a bridge adapter is revoked from the semi-permissionless set.</summary>
    [DisplayName("BridgeAdapterRevoked")]
    public static event Action<UInt160> OnBridgeAdapterRevoked = default!;

    /// <summary>Emitted when ownership is transferred.</summary>
    [DisplayName("OwnerChanged")]
    public static event Action<UInt160, UInt160> OnOwnerChanged = default!;

    [DisplayName("EmergencyPaused")]
    public static event Action OnEmergencyPaused = default!;

    [DisplayName("EmergencyUnpaused")]
    public static event Action OnEmergencyUnpaused = default!;

    [DisplayName("ChainPaused")]
    public static event Action<uint> OnChainPaused = default!;

    [DisplayName("ChainUnpaused")]
    public static event Action<uint> OnChainUnpaused = default!;

    [DisplayName("EmergencyCouncilChanged")]
    public static event Action<UInt160> OnEmergencyCouncilChanged = default!;

    [DisplayName("SequencerRegistered")]
    public static event Action<uint, ECPoint, UInt160> OnSequencerRegistered = default!;

    [DisplayName("SequencerUnregistered")]
    public static event Action<uint, ECPoint> OnSequencerUnregistered = default!;

    [DisplayName("BondDeposited")]
    public static event Action<uint, UInt160, BigInteger> OnBondDeposited = default!;

    [DisplayName("BondSlashed")]
    public static event Action<uint, UInt160, BigInteger, UInt160> OnBondSlashed = default!;

    [DisplayName("BondWithdrawn")]
    public static event Action<uint, UInt160, BigInteger> OnBondWithdrawn = default!;

    [DisplayName("GovernanceTargetRegistered")]
    public static event Action<UInt160> OnGovernanceTargetRegistered = default!;

    [DisplayName("GovernanceTargetUnregistered")]
    public static event Action<UInt160> OnGovernanceTargetUnregistered = default!;

    [DisplayName("GovernanceActionRelayed")]
    public static event Action<UInt160, ulong> OnGovernanceActionRelayed = default!;

    [DisplayName("GovernanceLocked")]
    public static event Action OnGovernanceLocked = default!;

    /// <summary>
    /// Set the initial council, threshold, timelock, and governance epoch. Council replacement is
    /// available only through the epoch-bound, approved, timelocked <see cref="RotateCouncil"/>
    /// operation. Timelock remains deployment-fixed.
    /// </summary>
    public static void _deploy(object data, bool update)
    {
        if (update) return;
        var arr = (object[])data;
        var owner = (UInt160)arr[0];
        var members = (ECPoint[])arr[1];
        var threshold = (uint)(BigInteger)arr[2];
        var timelockSeconds = (uint)(BigInteger)arr[3];
        ExecutionEngine.Assert(owner.IsValid && !owner.IsZero, "invalid owner");
        ExecutionEngine.Assert(members.Length > 0, "council must be non-empty");
        ExecutionEngine.Assert(members.Length <= MaxCouncilMembers, "council exceeds maximum size");
        ExecutionEngine.Assert(threshold > 0, "threshold must be positive");
        ExecutionEngine.Assert(threshold <= members.Length, "threshold exceeds committee size");
        // A zero timelock means proposals execute instantly — defeats the point of a
        // timelock. Surface the misconfig at deploy time.
        ExecutionEngine.Assert(timelockSeconds > 0, "timelock must be positive");
        AssertDistinctMembers(members);

        Storage.Put(new byte[] { KeyOwner }, owner);
        Storage.Put(new byte[] { KeyCouncilCount }, (BigInteger)members.Length);
        Storage.Put(new byte[] { KeyCouncilThreshold }, (BigInteger)threshold);
        Storage.Put(new byte[] { KeyTimelockSeconds }, (BigInteger)timelockSeconds);
        Storage.Put(new byte[] { KeyUpgradeNoticeSeconds }, (BigInteger)timelockSeconds);
        Storage.Put(new byte[] { KeyUpgradeExecutionWindowSeconds }, (BigInteger)timelockSeconds);
        Storage.Put(new byte[] { KeyUpgradeCooldownSeconds }, (BigInteger)timelockSeconds);
        Storage.Put(new byte[] { KeyAdmissionMode }, new byte[] { 0 }); // start permissioned
        Storage.Put(new byte[] { KeyNextProposalId }, (BigInteger)1);
        Storage.Put(new byte[] { KeyCouncilEpoch }, (BigInteger)InitialCouncilEpoch);

        for (var i = 0; i < members.Length; i++)
            Storage.Put(CouncilMemberKey(members[i]), new byte[] { 1 });
    }

    /// <summary>Owner — controls admission policy, upgrade windows, and allowlisted verifier/bridge sets.</summary>
    [Safe]
    public static UInt160 GetOwner()
    {
        var raw = Storage.Get(new byte[] { KeyOwner });
        return raw == null ? UInt160.Zero : (UInt160)raw;
    }

    /// <summary>True once <see cref="LockGovernance"/> has irreversibly retired direct owner privileges.</summary>
    [Safe]
    public static bool IsGovernanceLocked()
    {
        return Storage.Get(new byte[] { KeyGovernanceLocked }) != null;
    }

    /// <summary>Irreversibly lock direct owner overrides so council + timelock govern exclusively.</summary>
    public static void LockGovernance()
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance already locked");
        ExecutionEngine.Assert(GetCouncilCount() > 0 && GetThreshold() > 0, "council not configured");
        Storage.Put(new byte[] { KeyGovernanceLocked }, new byte[] { 1 });
        OnGovernanceLocked();
    }

    /// <summary>Transfer governance ownership. Owner only (before <see cref="LockGovernance"/>).</summary>
    public static void SetOwner(UInt160 newOwner)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        ExecutionEngine.Assert(newOwner.IsValid && !newOwner.IsZero, "invalid new owner");
        var oldOwner = GetOwner();
        Storage.Put(new byte[] { KeyOwner }, newOwner);
        OnOwnerChanged(oldOwner, newOwner);
    }

    /// <summary>True if the given key is a current council member.</summary>
    [Safe]
    public static bool IsCouncilMember(ECPoint memberKey)
    {
        return Storage.Get(CouncilMemberKey(memberKey)) != null;
    }

    /// <summary>Number of registered council members.</summary>
    [Safe]
    public static uint GetCouncilCount()
    {
        var raw = Storage.Get(new byte[] { KeyCouncilCount });
        return raw == null ? 0u : (uint)(BigInteger)raw;
    }

    /// <summary>M-of-N threshold of approvals required to execute a proposal.</summary>
    [Safe]
    public static uint GetThreshold()
    {
        var raw = Storage.Get(new byte[] { KeyCouncilThreshold });
        return raw == null ? 0u : (uint)(BigInteger)raw;
    }

    /// <summary>Monotonic council generation. Every successful rotation increments it once.</summary>
    [Safe]
    public static ulong GetCouncilEpoch()
    {
        var raw = Storage.Get(new byte[] { KeyCouncilEpoch });
        return raw == null ? InitialCouncilEpoch : (ulong)(BigInteger)raw;
    }

    /// <summary>Timelock applied to verifier and bridge upgrades, in seconds.</summary>
    [Safe]
    public static uint GetTimelockSeconds()
    {
        var raw = Storage.Get(new byte[] { KeyTimelockSeconds });
        return raw == null ? 0u : (uint)(BigInteger)raw;
    }

    /// <summary>L2 admission policy: 0=permissioned, 1=semi-permissionless, 2=permissionless.</summary>
    [Safe]
    public static byte GetAdmissionMode()
    {
        var raw = Storage.Get(new byte[] { KeyAdmissionMode });
        return raw == null ? (byte)0 : ((byte[])raw)[0];
    }

    /// <summary>
    /// Tighten the admission mode. Owner only. The instant owner-witness path may only make
    /// admission MORE restrictive (lower or equal numeric mode: 2=permissionless &gt;
    /// 1=semi-permissionless &gt; 0=permissioned) — a compromised or rogue owner key cannot
    /// instantly open the network up. Loosening admission (e.g. switching to permissionless)
    /// is security-relevant and must go through the council-gated, timelocked
    /// <see cref="SetAdmissionModeViaProposal"/> path, consistent with the treatment of
    /// other security-relevant upgrades (verifier swaps, immutable-flag locks).
    /// </summary>
    public static void SetAdmissionMode(byte mode)
    {
        ExecutionEngine.Assert(mode <= 2, "invalid admission mode");
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        // Only allow tightening (toward permissioned). Loosening must go through the
        // approved + timelocked proposal path so opening admission is council-gated + delayed.
        ExecutionEngine.Assert(mode <= GetAdmissionMode(),
            "instant SetAdmissionMode may only tighten admission; use SetAdmissionModeViaProposal to loosen");
        Storage.Put(new byte[] { KeyAdmissionMode }, new byte[] { mode });
        OnAdmissionModeChanged(mode);
    }

    /// <summary>
    /// Council-veto path for changing the admission mode (the only way to LOOSEN admission,
    /// e.g. switch to semi-permissionless or permissionless). The proposalId must be
    /// approved by the council multisig AND have cleared the timelock; the call is then
    /// replay-protected per proposalId and bound to the exact target mode so council
    /// members vote on the precise transition, not opaque bytes.
    /// </summary>
    public static void SetAdmissionModeViaProposal(byte mode, ulong proposalId)
    {
        ExecutionEngine.Assert(mode <= 2, "invalid admission mode");
        var consumedKey = ProposalIdKey(PrefixConsumedSetAdmissionMode, proposalId);
        ExecutionEngine.Assert(Storage.Get(consumedKey) == null, "proposal already consumed");
        ExecutionEngine.Assert(IsApprovedAndTimelocked(proposalId), "proposal not approved + timelocked");
        // Bind the proposal payload to the target mode. Without this, an approved proposal
        // could be applied with ANY mode — the council vote becomes a one-time blank check.
        AssertProposalBinding(proposalId, BuildSetAdmissionModeAction(mode));
        Storage.Put(consumedKey, new byte[] { 1 });
        RecordProposalExecutedIfUnset(proposalId);
        Storage.Put(new byte[] { KeyAdmissionMode }, new byte[] { mode });
        OnAdmissionModeChanged(mode);
    }

    /// <summary>
    /// Canonical encoding for a "set admission mode" action — what the council votes on when
    /// they create the proposal that <see cref="SetAdmissionModeViaProposal"/> executes.
    /// Off-chain tooling computes this and submits it as the proposal payload via
    /// <see cref="CreateProposal"/>; the execution call re-derives the same bytes from its
    /// args and asserts byte-equality. Layout:
    /// <c>"neo4-gov:setAdmissionMode" || mode(1B)</c> = 26 bytes. The "neo4-gov:" prefix +
    /// distinct method id prevents cross-method payload reuse.
    /// </summary>
    [Safe]
    public static byte[] BuildSetAdmissionModeAction(byte mode)
    {
        var buf = new byte[ActionTagSetAdmissionMode.Length + 1];
        for (var i = 0; i < ActionTagSetAdmissionMode.Length; i++) buf[i] = ActionTagSetAdmissionMode[i];
        buf[ActionTagSetAdmissionMode.Length] = mode;
        return buf;
    }

    // ASCII bytes for the "neo4-gov:setAdmissionMode" action tag (25 bytes). Kept as a const
    // byte[] (not a string) so the on-chain bytecode is the literal byte sequence — same
    // idiom as ActionTagSetImmutableFlag.
    private static readonly byte[] ActionTagSetAdmissionMode = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'A', (byte)'d', (byte)'m', (byte)'i', (byte)'s', (byte)'s', (byte)'i', (byte)'o', (byte)'n',
        (byte)'M', (byte)'o', (byte)'d', (byte)'e'
    };

    private static readonly byte[] ActionTagRotateCouncil = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'g', (byte)'o', (byte)'v', (byte)':',
        (byte)'r', (byte)'o', (byte)'t', (byte)'a', (byte)'t', (byte)'e',
        (byte)'C', (byte)'o', (byte)'u', (byte)'n', (byte)'c', (byte)'i', (byte)'l',
        (byte)':', (byte)'v', (byte)'1'
    };

    /// <summary>
    /// Atomically replace the complete council set and threshold after the current council's
    /// epoch-bound proposal has reached threshold and cleared the timelock.
    /// </summary>
    public static void RotateCouncil(
        ECPoint[] oldMembers,
        ECPoint[] newMembers,
        uint newThreshold,
        ulong proposalId)
    {
        var consumedKey = ProposalIdKey(PrefixConsumedRotateCouncil, proposalId);
        ExecutionEngine.Assert(Storage.Get(consumedKey) == null, "proposal already consumed");

        var currentCount = GetCouncilCount();
        ExecutionEngine.Assert(oldMembers.Length == currentCount,
            "oldMembers must be the complete current council");
        ExecutionEngine.Assert(oldMembers.Length > 0, "old council must be non-empty");
        ExecutionEngine.Assert(oldMembers.Length <= MaxCouncilMembers, "old council exceeds maximum size");
        AssertDistinctMembers(oldMembers);
        for (var i = 0; i < oldMembers.Length; i++)
            ExecutionEngine.Assert(IsCouncilMember(oldMembers[i]), "oldMembers is not the current council");

        ExecutionEngine.Assert(newMembers.Length > 0, "new council must be non-empty");
        ExecutionEngine.Assert(newMembers.Length <= MaxCouncilMembers, "new council exceeds maximum size");
        ExecutionEngine.Assert(newThreshold > 0, "threshold must be positive");
        ExecutionEngine.Assert(newThreshold <= newMembers.Length, "threshold exceeds new council size");
        AssertDistinctMembers(newMembers);

        var currentEpoch = GetCouncilEpoch();
        ExecutionEngine.Assert(currentEpoch < ulong.MaxValue, "council epoch exhausted");
        ExecutionEngine.Assert(GetProposalEpoch(proposalId) == currentEpoch, "proposal council epoch expired");
        ExecutionEngine.Assert(IsApprovedAndTimelocked(proposalId), "proposal not approved + timelocked");
        AssertProposalBinding(proposalId, BuildRotateCouncilAction(newMembers, newThreshold));

        Storage.Put(consumedKey, new byte[] { 1 });
        RecordProposalExecutedIfUnset(proposalId);
        for (var i = 0; i < oldMembers.Length; i++)
            Storage.Delete(CouncilMemberKey(oldMembers[i]));
        for (var i = 0; i < newMembers.Length; i++)
            Storage.Put(CouncilMemberKey(newMembers[i]), new byte[] { 1 });

        var newEpoch = currentEpoch + 1;
        Storage.Put(new byte[] { KeyCouncilCount }, (BigInteger)newMembers.Length);
        Storage.Put(new byte[] { KeyCouncilThreshold }, (BigInteger)newThreshold);
        Storage.Put(new byte[] { KeyCouncilEpoch }, (BigInteger)newEpoch);
        OnCouncilRotated(proposalId, currentEpoch, newEpoch, (uint)newMembers.Length, newThreshold);
    }

    /// <summary>
    /// Build the canonical versioned rotation action for the current epoch. Layout:
    /// <c>tag || epoch(8B LE) || threshold(4B LE) || count(4B LE) || ordered member keys</c>.
    /// </summary>
    [Safe]
    public static byte[] BuildRotateCouncilAction(ECPoint[] newMembers, uint newThreshold)
    {
        ExecutionEngine.Assert(newMembers.Length > 0, "new council must be non-empty");
        ExecutionEngine.Assert(newMembers.Length <= MaxCouncilMembers, "new council exceeds maximum size");
        ExecutionEngine.Assert(newThreshold > 0, "threshold must be positive");
        ExecutionEngine.Assert(newThreshold <= newMembers.Length, "threshold exceeds new council size");
        AssertDistinctMembers(newMembers);

        var buf = new byte[ActionTagRotateCouncil.Length + 8 + 4 + 4 + newMembers.Length * 33];
        var pos = 0;
        for (var i = 0; i < ActionTagRotateCouncil.Length; i++) buf[pos++] = ActionTagRotateCouncil[i];

        var epoch = GetCouncilEpoch();
        WriteUInt64LittleEndian(buf, pos, epoch);
        pos += 8;
        WriteUInt32LittleEndian(buf, pos, newThreshold);
        pos += 4;
        WriteUInt32LittleEndian(buf, pos, (uint)newMembers.Length);
        pos += 4;

        for (var i = 0; i < newMembers.Length; i++)
        {
            var member = (byte[])newMembers[i];
            for (var j = 0; j < 33; j++) buf[pos++] = member[j];
        }
        return buf;
    }

    /// <summary>Council member submits a proposal payload (opaque bytes, semantics owned by caller).</summary>
    public static ulong CreateProposal(ECPoint signer, byte[] payload)
    {
        ExecutionEngine.Assert(IsCouncilMember(signer), "not a council member");
        ExecutionEngine.Assert(Runtime.CheckWitness(signer), "not authorized");
        // An empty payload is meaningless — Approve() can't tell what's being voted on.
        // Without this guard, a council member typo could waste a proposal id and
        // collect approvals for "vote on nothing".
        ExecutionEngine.Assert(payload.Length > 0, "empty proposal payload");
        var idRaw = Storage.Get(new byte[] { KeyNextProposalId });
        var id = idRaw == null ? 1UL : (ulong)(BigInteger)idRaw;
        ExecutionEngine.Assert(id < ulong.MaxValue, "proposal id exhausted");
        Storage.Put(new byte[] { KeyNextProposalId }, (BigInteger)(id + 1));
        Storage.Put(ProposalKey(id), payload);
        Storage.Put(ProposalIdKey(PrefixProposalEpoch, id), (BigInteger)GetCouncilEpoch());
        OnProposalCreated(id, payload);
        return id;
    }

    /// <summary>Approve an existing proposal. One vote per member.</summary>
    public static uint Approve(ulong proposalId, ECPoint memberKey)
    {
        ExecutionEngine.Assert(Storage.Get(ProposalKey(proposalId)) != null, "unknown proposal");
        ExecutionEngine.Assert(!IsVetoed(proposalId), "proposal vetoed");
        ExecutionEngine.Assert(GetProposalEpoch(proposalId) == GetCouncilEpoch(), "proposal council epoch expired");
        ExecutionEngine.Assert(IsCouncilMember(memberKey), "not a council member");
        ExecutionEngine.Assert(Runtime.CheckWitness(memberKey), "not authorized");

        var aKey = ApprovalKey(proposalId, memberKey);
        ExecutionEngine.Assert(Storage.Get(aKey) == null, "already approved");
        Storage.Put(aKey, new byte[] { 1 });
        OnProposalApproved(proposalId, memberKey);
        return IncrementAndCountApprovals(proposalId);
    }

    /// <summary>Look up the encoded payload of a proposal (or empty bytes).</summary>
    [Safe]
    public static byte[] GetProposal(ulong proposalId)
    {
        var raw = Storage.Get(ProposalKey(proposalId));
        return raw == null ? new byte[0] : (byte[])raw;
    }

    /// <summary>Council epoch captured when the proposal was created, or zero if unknown.</summary>
    [Safe]
    public static ulong GetProposalEpoch(ulong proposalId)
    {
        var raw = Storage.Get(ProposalIdKey(PrefixProposalEpoch, proposalId));
        return raw == null ? 0UL : (ulong)(BigInteger)raw;
    }

    /// <summary>
    /// Increment the per-proposal approval counter by 1 and return the new value.
    /// Also records <c>approvedAt</c> on the first crossing of <see cref="GetThreshold"/>
    /// so <see cref="IsApprovedAndTimelocked"/> can enforce the council-veto window.
    /// </summary>
    /// <remarks>
    /// Bump-and-return semantics — NOT a pure read. The pure-read companion is the
    /// <see cref="GetApprovalCount"/> public method (added so wallets / dashboards can
    /// render "M of N approvals" UI without bumping the counter).
    /// </remarks>
    private static uint IncrementAndCountApprovals(ulong proposalId)
    {
        // Iteration over all members would require Find; we track a counter bumped on
        // each new approval instead. The same counter is exposed read-only via
        // GetApprovalCount for UI / observability paths.
        var counterKey = ProposalIdKey(PrefixApprovalCount, proposalId);
        var raw = Storage.Get(counterKey);
        var current = raw == null ? 0u : (uint)(BigInteger)raw;
        var next = current + 1;
        Storage.Put(counterKey, (BigInteger)next);

        // §16-council-veto: when the count first crosses the threshold, record the
        // wall-clock time so IsApprovedAndTimelocked can enforce the configured timelock.
        // Only record on the *first* threshold-reach (current < threshold && next >= threshold)
        // so a later vote past threshold can't reset the timer.
        var threshold = GetThreshold();
        if (threshold > 0 && current < threshold && next >= threshold)
        {
            var approvedAtKey = ProposalIdKey(PrefixApprovedAt, proposalId);
            if (Storage.Get(approvedAtKey) == null)
            {
                // Runtime.Time is in milliseconds since unix epoch; we store the same
                // unit so IsApprovedAndTimelocked can compare directly. Timelock seconds
                // is converted to ms there.
                Storage.Put(approvedAtKey, (BigInteger)Runtime.Time);
            }
        }
        return next;
    }

    /// <summary>
    /// Wall-clock time (Runtime.Time, ms since epoch) at which the proposal first reached
    /// <see cref="GetThreshold"/> approvals. Returns 0 if never crossed. Used by
    /// <see cref="IsApprovedAndTimelocked"/> to gate verifier / bridge upgrade execution.
    /// </summary>
    [Safe]
    public static ulong GetApprovedAt(ulong proposalId)
    {
        var raw = Storage.Get(ProposalIdKey(PrefixApprovedAt, proposalId));
        return raw == null ? 0UL : (ulong)(BigInteger)raw;
    }

    /// <summary>
    /// Current approval count for <paramref name="proposalId"/>. Returns 0 for unknown
    /// proposals. Operators / wallets / dashboards consult this to render
    /// "M of N approvals" UI without bumping the counter.
    /// </summary>
    /// <remarks>
    /// Pure read — does NOT increment. The internal <c>CountApprovals</c> private helper
    /// is misleadingly named (it bumps + returns); this <see cref="GetApprovalCount"/>
    /// is the safe public read.
    /// </remarks>
    [Safe]
    public static uint GetApprovalCount(ulong proposalId)
    {
        var raw = Storage.Get(ProposalIdKey(PrefixApprovalCount, proposalId));
        return raw == null ? 0u : (uint)(BigInteger)raw;
    }

    /// <summary>
    /// True iff the proposal has reached the M-of-N approval threshold AND the configured
    /// timelock has elapsed since first-threshold-reach AND it has not been vetoed. Verifier /
    /// bridge upgrades on other contracts call this via <c>Contract.Call</c> as the §16
    /// council-veto gate.
    /// </summary>
    /// <remarks>
    /// Threshold reach without elapsed timelock returns false — that's the delay window. The
    /// timelock is a pure delay, but it is NOT inert: during (and after) it the governance
    /// owner can call <see cref="CancelProposal"/> to veto an approved-but-malicious proposal,
    /// which permanently flips this method to false for that proposalId. So the window is the
    /// on-chain brake the security council uses to stop a bad-but-approved proposal before it
    /// executes.
    /// </remarks>
    [Safe]
    public static bool IsApprovedAndTimelocked(ulong proposalId)
    {
        if (GetProposalEpoch(proposalId) != GetCouncilEpoch()) return false;
        if (IsVetoed(proposalId)) return false;
        var approvedAt = GetApprovedAt(proposalId);
        if (approvedAt == 0UL) return false;
        var timelockSeconds = GetTimelockSeconds();
        // Runtime.Time is ms; timelock is seconds → multiply to compare on the same scale.
        ulong timelockMs = (ulong)timelockSeconds * 1000UL;
        return Runtime.Time >= approvedAt + timelockMs;
    }

    /// <summary>
    /// Veto / cancel an approved-but-not-yet-executed proposal. Governance owner only — the
    /// on-chain brake referenced by <see cref="IsApprovedAndTimelocked"/>. Once vetoed, a
    /// proposalId can never satisfy the timelock gate, so any *ViaProposal consumer that
    /// re-checks <c>isApprovedAndTimelocked</c> (verifier swap, immutable-flag lock, admission
    /// loosening, external bridge upgrades) will refuse to apply it. The veto is permanent and
    /// replay-safe: re-vetoing is a no-op. A vetoed proposal cannot be revived; the council
    /// must create a fresh proposal to re-attempt the action.
    /// </summary>
    public static void CancelProposal(ulong proposalId)
    {
        AssertOwnerOrEmergencyCouncilWitness();
        ExecutionEngine.Assert(Storage.Get(ProposalKey(proposalId)) != null, "unknown proposal");
        // Refuse to veto a proposal that already executed — the cool-down / completed state
        // is terminal and a late veto would be misleading.
        ExecutionEngine.Assert(GetProposalExecutedAt(proposalId) == 0UL, "proposal already executed");
        var key = ProposalIdKey(PrefixProposalVetoed, proposalId);
        if (Storage.Get(key) == null)
        {
            Storage.Put(key, new byte[] { 1 });
            OnProposalVetoed(proposalId);
        }
    }

    /// <summary>True if <paramref name="proposalId"/> has been vetoed via <see cref="CancelProposal"/>.</summary>
    [Safe]
    public static bool IsVetoed(ulong proposalId)
    {
        return Storage.Get(ProposalIdKey(PrefixProposalVetoed, proposalId)) != null;
    }

    private static void ConsumeGovernanceProposal(byte consumedPrefix, ulong proposalId, byte[] expectedAction)
    {
        var consumedKey = ProposalIdKey(consumedPrefix, proposalId);
        ExecutionEngine.Assert(Storage.Get(consumedKey) == null, "proposal already consumed");
        ExecutionEngine.Assert(IsApprovedAndTimelocked(proposalId), "proposal not approved + timelocked");
        AssertProposalBinding(proposalId, expectedAction);
        Storage.Put(consumedKey, new byte[] { 1 });
        RecordProposalExecutedIfUnset(proposalId);
    }

    private static void ConsumeGovernanceProposal(
        byte consumedPrefix, uint targetIndex, ulong proposalId, byte[] expectedAction)
    {
        var consumedKey = consumedPrefix == PrefixConsumedRelay
            ? RelayConsumedKey(targetIndex, proposalId)
            : ProposalIdKey(consumedPrefix, proposalId);
        ExecutionEngine.Assert(Storage.Get(consumedKey) == null, "proposal already consumed");
        ExecutionEngine.Assert(IsApprovedAndTimelocked(proposalId), "proposal not approved + timelocked");
        AssertProposalBinding(proposalId, expectedAction);
        Storage.Put(consumedKey, new byte[] { 1 });
        RecordProposalExecutedIfUnset(proposalId);
    }

    private static byte[] BuildAddressAction(byte[] tag, UInt160 address)
    {
        var buf = new byte[tag.Length + 20];
        for (var i = 0; i < tag.Length; i++) buf[i] = tag[i];
        var addr = (byte[])address;
        for (var i = 0; i < 20; i++) buf[tag.Length + i] = addr[i];
        return buf;
    }

    private static void RecordProposalExecutedIfUnset(ulong proposalId)
    {
        var key = ProposalIdKey(PrefixProposalExecutedAt, proposalId);
        if (Storage.Get(key) == null)
        {
            Storage.Put(key, (BigInteger)Runtime.Time);
            OnProposalExecuted(proposalId, Runtime.Time);
        }
    }

    private static byte[] ProposalIdKey(byte prefix, ulong id)
    {
        var k = new byte[1 + 8];
        k[0] = prefix;
        WriteUInt64LittleEndian(k, 1, id);
        return k;
    }

    private static byte[] ProposalKey(ulong id)
    {
        return ProposalIdKey(PrefixProposal, id);
    }

    private static byte[] ApprovalKey(ulong id, ECPoint memberKey)
    {
        var k = new byte[1 + 8 + 33];
        k[0] = PrefixApproval;
        WriteUInt64LittleEndian(k, 1, id);
        var pk = (byte[])memberKey;
        for (var j = 0; j < 33; j++) k[9 + j] = pk[j];
        return k;
    }

    private static byte[] CouncilMemberKey(ECPoint memberKey)
    {
        var key = new byte[1 + 33];
        key[0] = PrefixCouncilMember;
        var member = (byte[])memberKey;
        ExecutionEngine.Assert(member.Length == 33, "council member key must be compressed");
        for (var i = 0; i < 33; i++) key[i + 1] = member[i];
        return key;
    }

    private static void AssertDistinctMembers(ECPoint[] members)
    {
        for (var i = 0; i < members.Length; i++)
        {
            var left = (byte[])members[i];
            ExecutionEngine.Assert(left.Length == 33, "council member key must be compressed");
            for (var j = i + 1; j < members.Length; j++)
            {
                var right = (byte[])members[j];
                ExecutionEngine.Assert(right.Length == 33, "council member key must be compressed");
                ExecutionEngine.Assert(!MemberKeysEqual(left, right), "duplicate council member");
            }
        }
    }

    private static bool MemberKeysEqual(byte[] left, byte[] right)
    {
        for (var i = 0; i < 33; i++)
            if (left[i] != right[i]) return false;
        return true;
    }

    private static void WriteUInt32LittleEndian(byte[] destination, int offset, uint value)
    {
        destination[offset] = (byte)value;
        destination[offset + 1] = (byte)(value >> 8);
        destination[offset + 2] = (byte)(value >> 16);
        destination[offset + 3] = (byte)(value >> 24);
    }

    private static void WriteUInt64LittleEndian(byte[] destination, int offset, ulong value)
    {
        destination[offset] = (byte)value;
        destination[offset + 1] = (byte)(value >> 8);
        destination[offset + 2] = (byte)(value >> 16);
        destination[offset + 3] = (byte)(value >> 24);
        destination[offset + 4] = (byte)(value >> 32);
        destination[offset + 5] = (byte)(value >> 40);
        destination[offset + 6] = (byte)(value >> 48);
        destination[offset + 7] = (byte)(value >> 56);
    }

    /// <summary>Read the stored payload for <paramref name="proposalId"/> and assert it equals <paramref name="expectedAction"/> byte-for-byte.</summary>
    [Safe]
    public static bool MatchesProposalPayload(ulong proposalId, byte[] expectedAction)
    {
        var stored = Storage.Get(ProposalKey(proposalId));
        if (stored == null) return false;
        var bytes = (byte[])stored;
        if (bytes.Length != expectedAction.Length) return false;
        for (var i = 0; i < bytes.Length; i++)
            if (bytes[i] != expectedAction[i]) return false;
        return true;
    }

    private static void AssertProposalBinding(ulong proposalId, byte[] expectedAction)
    {
        ExecutionEngine.Assert(MatchesProposalPayload(proposalId, expectedAction),
            "proposal payload does not match action args (council voted on different bytes)");
    }

    private static byte[] ToUnsignedLittleEndian(BigInteger value)
    {
        var signed = value.ToByteArray();
        if (signed.Length > 1 && signed[signed.Length - 1] == 0)
        {
            var trimmed = new byte[signed.Length - 1];
            for (var i = 0; i < trimmed.Length; i++) trimmed[i] = signed[i];
            return trimmed;
        }
        return signed;
    }
}
