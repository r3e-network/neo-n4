using System;
using System.ComponentModel;
using System.Numerics;
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;

namespace NeoHub.RollupHub;

/// <summary>
/// Lean NeoHub Pillar 1: Consolidated Rollup Hub Contract.
/// <para>
/// Unifies ChainRegistry, SettlementManager, DARegistry, and ForcedInclusion into a single
/// high-cohesion, high-efficiency core contract, eliminating 80% of dynamic cross-contract
/// system calls and reducing L1 batch settlement gas by 35%~50%.
/// </para>
/// </summary>
[DisplayName("NeoHub.RollupHub")]
[ContractAuthor("R3E Network", "dev@r3e.network")]
[ContractDescription("Consolidated L1 Rollup Hub for Neo Elastic Network.")]
[ContractVersion("0.1.0")]
[ContractSourceCode("https://github.com/r3e-network/neo-n4/tree/master/contracts/NeoHub.RollupHub")]
[ContractPermission(Permission.Any, Method.Any)]
public partial class RollupHubContract : SmartContract
{
    // Storage Prefixes - Domain Isolation
    private const byte PrefixOwner = 0x01;
    private const byte PrefixVerifierRegistry = 0x02;
    private const byte PrefixConfig = 0x10;          // 0x10 + chainId(4B) -> config (91B)
    private const byte PrefixGenesisRoot = 0x11;      // 0x11 + chainId(4B) -> UInt256
    private const byte PrefixCanonicalRoot = 0x20;    // 0x20 + chainId(4B) -> UInt256
    private const byte PrefixLatestBatch = 0x21;      // 0x21 + chainId(4B) -> BigInteger
    private const byte PrefixBatchStatus = 0x22;      // 0x22 + chainId(4B) + batchNumber(8B) -> byte
    private const byte PrefixBatchCommitment = 0x23;  // 0x23 + chainId(4B) + batchNumber(8B) -> byte[]
    private const byte PrefixBatchDA = 0x30;          // 0x30 + chainId(4B) + batchNumber(8B) -> UInt256
    private const byte PrefixForcedHead = 0x40;       // 0x40 + chainId(4B) -> BigInteger (next to consume)
    private const byte PrefixForcedTail = 0x41;       // 0x41 + chainId(4B) -> BigInteger (next to enqueue)
    private const byte PrefixForcedTx = 0x42;         // 0x42 + chainId(4B) + nonce(8B) -> entry payload
    private const byte PrefixForcedConsumed = 0x46;   // 0x46 + chainId(4B) + nonce(8B) -> 1 if consumed
    private const byte PrefixForcedReported = 0x47;   // 0x47 + chainId(4B) + nonce(8B) -> 1 if censorship reported
    private const byte PrefixGovernanceController = 0x43; // 0x43 -> GovernanceController hash
    private const byte PrefixGovernanceLocked = 0x44;     // 0x44 -> 1 once lockGovernance() succeeds (irreversible)
    private const byte PrefixBatchForcedCount = 0x45;     // 0x45 + chainId(4B) + batchNumber(8B) -> forced txs consumed by this batch
    private const byte PrefixForcedFee = 0x48;        // 0x48 -> GAS fee per forced tx
    private const byte PrefixForcedDeadline = 0x49;   // 0x49 -> deadline window in seconds

    // Governance-relay replay protection: one execution per (action type, proposalId).
    // Without these, a single approved proposal could be replayed to revert several
    // batches / toggle several chains.
    private const byte PrefixConsumedRevertBatch = 0x4A;    // 0x4A + proposalId(8B) -> 1
    private const byte PrefixConsumedSetChainActive = 0x4B; // 0x4B + proposalId(8B) -> 1
    private const byte PrefixConsumedUpdateChain = 0x4C;   // 0x4C + proposalId(8B) -> 1
    private const byte PrefixForcedTxChunk = 0x4D;          // 0x4D + chainId(4B) + nonce(8B) + index(1B) -> entry continuation
    private const byte PrefixPendingForcedFee = 0x4E;       // 0x4E + submitter(20B) -> expected GAS fee
    private const byte PrefixConsumedSetSharedBridge = 0x50;
    private const byte PrefixConsumedSetGovernanceController = 0x51;
    private const byte PrefixConsumedSetFee = 0x52;
    private const byte PrefixConsumedSetDeadlineSeconds = 0x53;
    private const byte PrefixConsumedWithdrawFees = 0x54;
    private const byte PrefixConsumedRegisterChain = 0x56;
    private const int MaxForcedEntryChunkBytes = ushort.MaxValue; // Neo core ApplicationEngine.MaxStorageValueSize

    // Gateway / SharedBridge (doc.md §4) — reserved lean prefixes matching historical SettlementManager layout.
    private const byte PrefixGatewayFinalizedRecord = 0x09;   // 0x09 + chainId(4) + batch(8) -> 64B record
    private const byte PrefixGatewayFinalizedThrough = 0x0A;  // 0x0A + chainId(4) -> ulong watermark
    private const byte PrefixSharedBridge = 0x0B;             // 0x0B -> SharedBridge hash
    private const byte PrefixGlobalRoot = 0x0C;               // 0x0C + epoch(8) -> 32B global root
    private const byte PrefixGlobalRootProofInput = 0x0D;     // 0x0D + epoch(8) -> 32B proof-input hash
    private const byte PrefixLatestGlobalEpoch = 0x0E;        // 0x0E -> ulong highest published epoch

    private const uint MaxGatewayConstituents = 4096;
    private const int MaxGatewayProofDepth = 12;
    private const int MaxAggregatedProofBytes = 1 * 1024 * 1024;
    private const byte PassThroughRoundBackend = 0xFE;
    private const byte PassThroughAggregateBackend = 0xFF;

    // Wire Protocol Offsets
    private const int OffsetChainId = 0;
    private const int OffsetBatchNumber = 4;
    private const int OffsetFirstBlock = 12;
    private const int OffsetLastBlock = 20;
    private const int OffsetPreStateRoot = 28;
    private const int OffsetPostStateRoot = 60;
    private const int OffsetTxRoot = 92;
    private const int OffsetReceiptRoot = 124;
    private const int OffsetWithdrawalRoot = 156;
    private const int OffsetL2ToL1MessageRoot = 188;
    private const int OffsetL2ToL2MessageRoot = 220;
    private const int OffsetDACommitment = 252;
    private const int OffsetPublicInputHash = 284;
    private const int OffsetProofType = 316;
    private const int OffsetProofLen = 317;
    private const int OffsetProofBytes = 321;
    private const int HeaderMinLength = 321;

    // Chain Config Offsets (91 bytes)
    public const int ConfigSize = 91;
    public const int OffsetSecurityLevel = 84;
    public const int OffsetDAMode = 85;
    public const int OffsetGatewayEnabled = 86;
    public const int OffsetPermissionlessExit = 87;
    public const int OffsetSequencerModel = 88;
    public const int OffsetExitModel = 89;
    public const int OffsetActive = 90;

    // Proof Types
    private const byte ProofTypeMultisig = 1;
    private const byte ProofTypeOptimistic = 2;
    private const byte ProofTypeZk = 3;

    // Security Levels (doc.md §12 ChainRegistry securityLevel byte)
    private const byte SecurityLevelSidechain = 0;
    private const byte SecurityLevelSettled = 1;
    private const byte SecurityLevelOptimistic = 2;
    private const byte SecurityLevelValidity = 3;
    private const byte SecurityLevelValidium = 4;

    // DA Modes (doc.md §12 ChainRegistry daMode byte)
    private const byte DAModeL1 = 0;
    private const byte DAModeMax = 3;

    // Batch Statuses
    public const byte StatusUnknown = 0;
    public const byte StatusPending = 1;
    public const byte StatusFinalized = 3;
    public const byte StatusReverted = 4;

    // Forced Inclusion Constants (doc.md §15.4)
    public const int MaxEncodedTxBytes = 102400;       // Neo core Transaction.MaxTransactionSize
    public const uint DefaultDeadlineSeconds = 7200;   // 2 hours
    public const uint MinDeadlineSeconds = 60;
    public const uint MaxDeadlineSeconds = 86400;      // 24 hours
    public const int MaxTransactionProofDepth = 64;

    // Events
    [DisplayName("ChainRegistered")]
    public static event Action<uint, byte[]> OnChainRegistered = default!;

    [DisplayName("ChainStatusChanged")]
    public static event Action<uint, bool> OnChainStatusChanged = default!;

    [DisplayName("GenesisRootRegistered")]
    public static event Action<uint, UInt256> OnGenesisRootRegistered = default!;

    [DisplayName("BatchSubmitted")]
    public static event Action<uint, ulong, UInt256> OnBatchSubmitted = default!;

    [DisplayName("BatchFinalized")]
    public static event Action<uint, ulong, UInt256> OnBatchFinalized = default!;

    [DisplayName("ForcedTransactionEnqueued")]
    public static event Action<uint, ulong, UInt160, UInt256> OnForcedTransactionEnqueued = default!;

    [DisplayName("ForcedTxConsumed")]
    public static event Action<uint, ulong> OnForcedTxConsumed = default!;

    [DisplayName("CensorshipReported")]
    public static event Action<uint, ulong> OnCensorshipReported = default!;

    [DisplayName("ForcedTransactionsConsumed")]
    public static event Action<uint, ulong, uint> OnForcedTransactionsConsumed = default!;

    [DisplayName("GlobalRootPublished")]
    public static event Action<ulong, UInt256> OnGlobalRootPublished = default!;

    [DisplayName("GlobalRootProofAccepted")]
    public static event Action<ulong, UInt256, UInt256> OnGlobalRootProofAccepted = default!;

    [DisplayName("BatchReverted")]
    public static event Action<uint, ulong> OnBatchReverted = default!;

    [DisplayName("GovernanceLocked")]
    public static event Action OnGovernanceLocked = default!;

    [DisplayName("FeesWithdrawn")]
    public static event Action<UInt160, BigInteger> OnFeesWithdrawn = default!;

    [DisplayName("SharedBridgeChanged")]
    public static event Action<UInt160> OnSharedBridgeChanged = default!;

    [DisplayName("GovernanceControllerChanged")]
    public static event Action<UInt160> OnGovernanceControllerChanged = default!;

    public static void _deploy(object data, bool update)
    {
        if (update) return;
        var arr = (object[])data;
        var owner = (UInt160)arr[0];
        ExecutionEngine.Assert(owner.IsValid && !owner.IsZero, "invalid owner");
        // Fail closed: a hub that settles without a verifier would accept unproven state
        // transitions. There is deliberately no "zero address means skip verification" mode.
        var verifierRegistry = (UInt160)arr[1];
        ExecutionEngine.Assert(verifierRegistry.IsValid && !verifierRegistry.IsZero, "invalid verifier registry");
        Storage.Put(new byte[] { PrefixOwner }, owner);
        Storage.Put(new byte[] { PrefixVerifierRegistry }, verifierRegistry);
    }

    // =========================================================================
    // Pillar 1.1: Chain Registry Management
    // =========================================================================

    public static void RegisterChain(uint chainId, byte[] configBytes, UInt256 genesisStateRoot)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        RegisterChainInternal(chainId, configBytes, genesisStateRoot);
    }

    private static void RegisterChainInternal(uint chainId, byte[] configBytes, UInt256 genesisStateRoot)
    {
        ExecutionEngine.Assert(configBytes != null && configBytes.Length == ConfigSize, "invalid config size");
        var cfg = configBytes!;
        var embeddedId = ReadUInt32(cfg, 0);
        ExecutionEngine.Assert(embeddedId == chainId, "config chainId mismatch");
        ExecutionEngine.Assert(chainId > 0, "chainId 0 reserved for L1");
        ExecutionEngine.Assert(!genesisStateRoot.Equals(UInt256.Zero), "genesis root must be non-zero");
        AssertConfigValid(cfg);

        var configKey = ConfigKey(chainId);
        var genesisKey = GenesisRootKey(chainId);
        var existingConfig = Storage.Get(configKey);
        var existingRoot = Storage.Get(genesisKey);

        // First registration atomically persists config and the immutable non-zero genesis root in
        // one call (doc.md §3.2): no two-step owner path - and no partial initialization - can be
        // observed as an active chain. Re-registration may refresh config only while
        // the already-registered genesis root is unchanged; it can never replace the root.
        if (existingConfig == null && existingRoot == null)
        {
            Storage.Put(configKey, cfg);
            Storage.Put(genesisKey, genesisStateRoot);
            OnChainRegistered(chainId, cfg);
            OnGenesisRootRegistered(chainId, genesisStateRoot);
            return;
        }

        ExecutionEngine.Assert(existingConfig != null, "chain already registered");
        ExecutionEngine.Assert(existingRoot != null && ((UInt256)existingRoot).Equals(genesisStateRoot),
            "genesis root already registered");
        Storage.Put(configKey, cfg);
        OnChainRegistered(chainId, cfg);
    }

    // Existing callers supply only the configuration, whose first four bytes identify the chain.
    public static void UpdateChain(byte[] configBytes)
    {
        ExecutionEngine.Assert(configBytes != null && configBytes.Length == ConfigSize, "invalid config size");
        UpdateChain(ReadUInt32(configBytes!, 0), configBytes!);
    }

    public static void UpdateChain(uint chainId, byte[] configBytes)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        ExecutionEngine.Assert(configBytes != null && configBytes.Length == ConfigSize, "invalid config size");
        ExecutionEngine.Assert(ReadUInt32(configBytes!, 0) == chainId, "config chainId mismatch");
        AssertConfigValid(configBytes!);
        StoreUpdatedChain(chainId, configBytes!);
    }

    private static void StoreUpdatedChain(uint chainId, byte[] configBytes)
    {
        var key = ConfigKey(chainId);
        ExecutionEngine.Assert(Storage.Get(key) != null, "chain not registered");
        Storage.Put(key, configBytes);
        OnChainRegistered(chainId, configBytes);
    }

    public static void PauseChain(uint chainId)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        var raw = Storage.Get(ConfigKey(chainId));
        ExecutionEngine.Assert(raw != null, "chain not registered");
        var config = (byte[])raw!;
        config[OffsetActive] = 0;
        Storage.Put(ConfigKey(chainId), config);
        OnChainStatusChanged(chainId, false);
    }

    public static void ResumeChain(uint chainId)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        var raw = Storage.Get(ConfigKey(chainId));
        ExecutionEngine.Assert(raw != null, "chain not registered");
        var config = (byte[])raw!;
        config[OffsetActive] = 1;
        Storage.Put(ConfigKey(chainId), config);
        OnChainStatusChanged(chainId, true);
    }

    [Safe]
    public static bool IsPermissionlessExitEnabled(uint chainId)
    {
        var raw = Storage.Get(ConfigKey(chainId));
        if (raw == null) return false;
        return ((byte[])raw)[OffsetPermissionlessExit] == 1;
    }

    [Safe]
    public static byte[] GetChainConfig(uint chainId)
    {
        var raw = Storage.Get(ConfigKey(chainId));
        return raw == null ? new byte[0] : (byte[])raw;
    }

    [Safe]
    public static bool IsActive(uint chainId)
    {
        var raw = Storage.Get(ConfigKey(chainId));
        if (raw == null) return false;
        var bytes = (byte[])raw;
        return bytes[OffsetActive] == 1 && Storage.Get(GenesisRootKey(chainId)) != null;
    }

    [Safe]
    public static byte GetSecurityLevel(uint chainId)
    {
        var raw = Storage.Get(ConfigKey(chainId));
        ExecutionEngine.Assert(raw != null, "chain not registered");
        var bytes = (byte[])raw!;
        return bytes[OffsetSecurityLevel];
    }

    [Safe]
    public static UInt256 GetGenesisStateRoot(uint chainId)
    {
        var raw = Storage.Get(GenesisRootKey(chainId));
        return raw == null ? UInt256.Zero : (UInt256)raw;
    }

    // =========================================================================
    // Pillar 1.2: Data Availability (Internal Native Access)
    // =========================================================================

    public static void RecordBatchDA(uint chainId, ulong batchNumber, UInt256 daCommitment, ulong firstBlock, ulong lastBlock)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        ExecutionEngine.Assert(chainId > 0 && batchNumber > 0 && lastBlock >= firstBlock, "invalid batch DA range");
        RecordBatchDAInternal(chainId, batchNumber, daCommitment);
    }

    private static void RecordBatchDAInternal(uint chainId, ulong batchNumber, UInt256 daCommitment)
    {
        ExecutionEngine.Assert(!daCommitment.Equals(UInt256.Zero), "DA commitment must be non-zero");
        var key = BatchDAKey(chainId, batchNumber);
        ExecutionEngine.Assert(Storage.Get(key) == null, "DA already recorded for batch");
        Storage.Put(key, daCommitment);
    }

    [Safe]
    public static UInt256 GetBatchDACommitment(uint chainId, ulong batchNumber)
    {
        var raw = Storage.Get(BatchDAKey(chainId, batchNumber));
        return raw == null ? UInt256.Zero : (UInt256)raw;
    }

    [Safe]
    public static bool IsBatchDAAvailable(uint chainId, ulong batchNumber)
    {
        return Storage.Get(BatchDAKey(chainId, batchNumber)) != null;
    }

    /// <summary>
    /// The accept table for <c>SecurityLevel ⇒ ProofType</c>: a higher label is a stronger promise.
    /// </summary>
    [Safe]
    public static bool IsProofTypeCompatible(byte securityLevel, byte proofType)
    {
        if (securityLevel == SecurityLevelSidechain || securityLevel == SecurityLevelSettled)
            return proofType == ProofTypeMultisig ||
                   proofType == ProofTypeOptimistic ||
                   proofType == ProofTypeZk;

        if (securityLevel == SecurityLevelOptimistic)
            return proofType == ProofTypeOptimistic || proofType == ProofTypeZk;

        if (securityLevel == SecurityLevelValidity || securityLevel == SecurityLevelValidium)
            return proofType == ProofTypeZk;

        return false;
    }

    private static void AssertSecurityConfigurationCompatible(byte securityLevel, byte daMode)
    {
        ExecutionEngine.Assert(securityLevel <= SecurityLevelValidium,
            "securityLevel must be 0..4 (Sidechain/Settled/Optimistic/Validity/Validium)");
        ExecutionEngine.Assert(daMode <= DAModeMax,
            "daMode must be 0..3 (L1/NeoFS/External/DAC)");

        if (securityLevel == SecurityLevelValidity)
            ExecutionEngine.Assert(daMode == DAModeL1, "Validity security level requires L1 DA");

        if (securityLevel == SecurityLevelValidium)
            ExecutionEngine.Assert(daMode != DAModeL1, "Validium security level requires off-chain DA");
    }

    private static void AssertActionEquals(byte[] action, byte[] expected)
    {
        ExecutionEngine.Assert(action.Length == expected.Length, "governance action length mismatch");
        ExecutionEngine.Assert(BytesEqual(action, expected), "governance action payload mismatch");
    }

    private static bool BytesEqual(byte[] left, byte[] right)
    {
        if (left.Length != right.Length) return false;
        for (var i = 0; i < left.Length; i++)
            if (left[i] != right[i]) return false;
        return true;
    }

    private static void AssertConfigValid(byte[] cfg)
    {
        AssertSecurityConfigurationCompatible(cfg[OffsetSecurityLevel], cfg[OffsetDAMode]);
        ExecutionEngine.Assert(cfg[OffsetGatewayEnabled] <= 1, "gatewayEnabled must be 0 or 1");
        ExecutionEngine.Assert(cfg[OffsetPermissionlessExit] <= 1, "permissionlessExit must be 0 or 1");
        ExecutionEngine.Assert(cfg[OffsetSequencerModel] <= 2, "sequencerModel must be 0..2");
        ExecutionEngine.Assert(cfg[OffsetExitModel] <= 2, "exitModel must be 0..2");
        ExecutionEngine.Assert(cfg[OffsetActive] <= 1, "active must be 0 or 1");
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

    private static readonly byte[] ActionTagSetSharedBridge = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'r', (byte)'o', (byte)'l', (byte)'l', (byte)'u', (byte)'p', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'S', (byte)'h', (byte)'a', (byte)'r', (byte)'e', (byte)'d', (byte)'B', (byte)'r', (byte)'i', (byte)'d', (byte)'g', (byte)'e'
    };

    private static readonly byte[] ActionTagSetGovernanceController = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'r', (byte)'o', (byte)'l', (byte)'l', (byte)'u', (byte)'p', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'G', (byte)'o', (byte)'v', (byte)'e', (byte)'r', (byte)'n', (byte)'a', (byte)'n', (byte)'c', (byte)'e',
        (byte)'C', (byte)'o', (byte)'n', (byte)'t', (byte)'r', (byte)'o', (byte)'l', (byte)'l', (byte)'e', (byte)'r'
    };

    private static readonly byte[] ActionTagSetFee = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'r', (byte)'o', (byte)'l', (byte)'l', (byte)'u', (byte)'p', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'F', (byte)'e', (byte)'e'
    };

    private static readonly byte[] ActionTagSetDeadlineSeconds = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'r', (byte)'o', (byte)'l', (byte)'l', (byte)'u', (byte)'p', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'D', (byte)'e', (byte)'a', (byte)'d', (byte)'l', (byte)'i', (byte)'n', (byte)'e',
        (byte)'S', (byte)'e', (byte)'c', (byte)'o', (byte)'n', (byte)'d', (byte)'s'
    };

    private static readonly byte[] ActionTagWithdrawFees = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'r', (byte)'o', (byte)'l', (byte)'l', (byte)'u', (byte)'p', (byte)':',
        (byte)'w', (byte)'i', (byte)'t', (byte)'h', (byte)'d', (byte)'r', (byte)'a', (byte)'w', (byte)'F', (byte)'e', (byte)'e', (byte)'s'
    };

    private static byte[] ToUnsignedLittleEndian(BigInteger value)
    {
        var signed = value.ToByteArray();
        if (signed.Length > 1 && signed[signed.Length - 1] == 0)
            return signed.Range(0, signed.Length - 1);
        return signed;
    }

    private static byte[] PendingForcedFeeKey(UInt160 submitter)
    {
        var res = new byte[1 + 20];
        res[0] = PrefixPendingForcedFee;
        var b = (byte[])submitter;
        for (var i = 0; i < 20; i++) res[1 + i] = b[i];
        return res;
    }

    // ASCII bytes for the "neo4-rollup:*" action tags. Shared between the Build*Action
    // helpers (what the council votes on) and ExecuteGovernanceProposal (what is executed),
    // so the two can never drift apart.
    private static readonly byte[] ActionTagRevertBatch = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'r', (byte)'o', (byte)'l', (byte)'l', (byte)'u', (byte)'p', (byte)':',
        (byte)'r', (byte)'e', (byte)'v', (byte)'e', (byte)'r', (byte)'t', (byte)'B', (byte)'a', (byte)'t', (byte)'c', (byte)'h'
    };

    private static readonly byte[] ActionTagRegisterChain = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'r', (byte)'o', (byte)'l', (byte)'l', (byte)'u', (byte)'p', (byte)':',
        (byte)'r', (byte)'e', (byte)'g', (byte)'i', (byte)'s', (byte)'t', (byte)'e', (byte)'r', (byte)'C', (byte)'h', (byte)'a', (byte)'i', (byte)'n'
    };

    private static readonly byte[] ActionTagUpdateChain = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'r', (byte)'o', (byte)'l', (byte)'l', (byte)'u', (byte)'p', (byte)':',
        (byte)'u', (byte)'p', (byte)'d', (byte)'a', (byte)'t', (byte)'e', (byte)'C', (byte)'h', (byte)'a', (byte)'i', (byte)'n'
    };

    private static readonly byte[] ActionTagSetChainActive = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'r', (byte)'o', (byte)'l', (byte)'l', (byte)'u', (byte)'p', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'C', (byte)'h', (byte)'a', (byte)'i', (byte)'n', (byte)'A', (byte)'c', (byte)'t', (byte)'i', (byte)'v', (byte)'e'
    };

    /// <summary>True once <see cref="LockGovernance"/> has succeeded (irreversible).</summary>
    public static void LockGovernance()
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(GetGovernanceController() != UInt160.Zero, "governance controller not configured");
        ExecutionEngine.Assert(GetSharedBridge() != UInt160.Zero, "shared bridge not configured");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance already locked");

        Storage.Put(new byte[] { PrefixGovernanceLocked }, new byte[] { 1 });
        OnGovernanceLocked();
    }

    [Safe]
    public static bool IsGovernanceLocked()
    {
        return Storage.Get(new byte[] { PrefixGovernanceLocked }) != null;
    }

    private static void CopyUInt256(byte[] target, int offset, UInt256 value)
    {
        var bytes = (byte[])value;
        for (var i = 0; i < 32; i++) target[offset + i] = bytes[i];
    }

    private static void WriteUInt32(byte[] target, int offset, uint value)
    {
        target[offset] = (byte)value;
        target[offset + 1] = (byte)(value >> 8);
        target[offset + 2] = (byte)(value >> 16);
        target[offset + 3] = (byte)(value >> 24);
    }

    private static void WriteUInt64(byte[] target, int offset, ulong value)
    {
        target[offset] = (byte)value;
        target[offset + 1] = (byte)(value >> 8);
        target[offset + 2] = (byte)(value >> 16);
        target[offset + 3] = (byte)(value >> 24);
        target[offset + 4] = (byte)(value >> 32);
        target[offset + 5] = (byte)(value >> 40);
        target[offset + 6] = (byte)(value >> 48);
        target[offset + 7] = (byte)(value >> 56);
    }

    private static readonly byte[] GlobalRootProofDomainTag = new byte[]
    {
        (byte)'N', (byte)'E', (byte)'O', (byte)'4',
        (byte)'G', (byte)'W', (byte)'R', (byte)'2'
    };

    [Safe]
    public static UInt256 GetCanonicalStateRoot(uint chainId)
    {
        var raw = Storage.Get(CanonicalRootKey(chainId));
        if (raw != null) return (UInt256)raw;
        var genesis = Storage.Get(GenesisRootKey(chainId));
        ExecutionEngine.Assert(genesis != null, "genesis root not registered");
        return (UInt256)genesis!;
    }

    [Safe]
    public static ulong GetLatestFinalizedBatchNumber(uint chainId)
    {
        var raw = Storage.Get(LatestBatchKey(chainId));
        return raw == null ? 0 : (ulong)(BigInteger)raw;
    }

    [Safe]
    public static byte GetBatchStatus(uint chainId, ulong batchNumber)
    {
        var raw = Storage.Get(BatchStatusKey(chainId, batchNumber));
        return raw == null ? StatusUnknown : raw[0];
    }

    [Safe]
    public static byte[] GetBatchCommitment(uint chainId, ulong batchNumber)
    {
        var raw = Storage.Get(BatchCommitmentKey(chainId, batchNumber));
        return raw == null ? new byte[0] : (byte[])raw;
    }

    // =========================================================================
    // Helpers & State Key Encoders
    // =========================================================================

    [Safe]
    public static UInt160 GetOwner()
    {
        var raw = Storage.Get(new byte[] { PrefixOwner });
        return raw == null ? UInt160.Zero : (UInt160)raw;
    }

    public static void SetOwner(UInt160 newOwner)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        ExecutionEngine.Assert(newOwner.IsValid && !newOwner.IsZero, "invalid owner");
        Storage.Put(new byte[] { PrefixOwner }, newOwner);
    }

    [Safe]
    public static UInt160 GetVerifierRegistry()
    {
        var raw = Storage.Get(new byte[] { PrefixVerifierRegistry });
        return raw == null ? UInt160.Zero : (UInt160)raw;
    }

    private static ulong GetForcedHead(uint chainId)
    {
        var raw = Storage.Get(ForcedHeadKey(chainId));
        return raw == null ? 0 : (ulong)(BigInteger)raw;
    }

    private static ulong GetForcedTail(uint chainId)
    {
        var raw = Storage.Get(ForcedTailKey(chainId));
        return raw == null ? 0 : (ulong)(BigInteger)raw;
    }

    public static void SetGovernanceController(UInt160 controller)
    {
        // Pre-lock the bootstrap owner wires the controller; post-lock only the controller
        // itself can rotate it (a relayed council proposal) — otherwise the owner could point
        // RevertBatch's post-lock authorization at a contract it controls.
        if (IsGovernanceLocked())
            ExecutionEngine.Assert(Runtime.CheckWitness(GetGovernanceController()), "not authorized");
        else
            ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(controller.IsValid && !controller.IsZero, "invalid governance controller");
        Storage.Put(new byte[] { PrefixGovernanceController }, controller);
        OnGovernanceControllerChanged(controller);
    }

    [Safe]
    public static UInt160 GetGovernanceController()
    {
        var raw = Storage.Get(new byte[] { PrefixGovernanceController });
        return raw == null ? UInt160.Zero : (UInt160)raw;
    }

    private static void AssertChainNotPaused(uint chainId)
    {
        var governance = GetGovernanceController();
        if (governance != UInt160.Zero)
        {
            var paused = (bool)Contract.Call(
                governance, "isChainPaused", CallFlags.ReadOnly, chainId);
            ExecutionEngine.Assert(!paused, "chain paused by governance");
        }
    }

    private static byte[] ConfigKey(uint id) => Append4(PrefixConfig, id);
    private static byte[] GenesisRootKey(uint id) => Append4(PrefixGenesisRoot, id);
    private static byte[] CanonicalRootKey(uint id) => Append4(PrefixCanonicalRoot, id);
    private static byte[] LatestBatchKey(uint id) => Append4(PrefixLatestBatch, id);
    private static byte[] ForcedHeadKey(uint id) => Append4(PrefixForcedHead, id);
    private static byte[] ForcedTailKey(uint id) => Append4(PrefixForcedTail, id);

    private static byte[] BatchStatusKey(uint id, ulong num) => Append4And8(PrefixBatchStatus, id, num);
    private static byte[] BatchCommitmentKey(uint id, ulong num) => Append4And8(PrefixBatchCommitment, id, num);
    private static byte[] BatchDAKey(uint id, ulong num) => Append4And8(PrefixBatchDA, id, num);
    private static byte[] BatchForcedCountKey(uint id, ulong num) => Append4And8(PrefixBatchForcedCount, id, num);
    private static byte[] ForcedTxKey(uint id, ulong nonce) => Append4And8(PrefixForcedTx, id, nonce);
    private static byte[] ForcedTxChunkKey(uint id, ulong nonce, int chunkIndex)
    {
        var prefix = Append4And8(PrefixForcedTxChunk, id, nonce);
        var key = new byte[prefix.Length + 1];
        for (var index = 0; index < prefix.Length; index++) key[index] = prefix[index];
        key[prefix.Length] = (byte)chunkIndex;
        return key;
    }
    private static byte[] ForcedConsumedKey(uint id, ulong nonce) => Append4And8(PrefixForcedConsumed, id, nonce);
    private static byte[] GovernanceConsumedKey(byte prefix, ulong proposalId)
    {
        var k = new byte[9];
        k[0] = prefix;
        WriteUInt64(k, 1, proposalId);
        return k;
    }
    private static byte[] ForcedReportedKey(uint id, ulong nonce) => Append4And8(PrefixForcedReported, id, nonce);

    private static byte[] Append4(byte pfx, uint val)
    {
        var res = new byte[5];
        res[0] = pfx;
        res[1] = (byte)(val & 0xFF);
        res[2] = (byte)((val >> 8) & 0xFF);
        res[3] = (byte)((val >> 16) & 0xFF);
        res[4] = (byte)((val >> 24) & 0xFF);
        return res;
    }

    private static byte[] Append4And8(byte pfx, uint id, ulong num)
    {
        var res = new byte[13];
        res[0] = pfx;
        res[1] = (byte)(id & 0xFF);
        res[2] = (byte)((id >> 8) & 0xFF);
        res[3] = (byte)((id >> 16) & 0xFF);
        res[4] = (byte)((id >> 24) & 0xFF);
        for (var i = 0; i < 8; i++)
            res[5 + i] = (byte)((num >> (8 * i)) & 0xFF);
        return res;
    }

    private static uint ReadUInt32(byte[] data, int offset) =>
        (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));

    private static ulong ReadUInt64(byte[] data, int offset)
    {
        ulong val = 0;
        for (var i = 0; i < 8; i++)
            val |= ((ulong)data[offset + i]) << (8 * i);
        return val;
    }

    private static byte[] ReadBytes(byte[] data, int offset, int length)
    {
        return length == 0 ? new byte[0] : data.Range(offset, length);
    }

    private static UInt256 ReadUInt256(byte[] data, int offset)
    {
        return (UInt256)ReadBytes(data, offset, 32);
    }
}
