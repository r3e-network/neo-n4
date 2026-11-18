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
public class RollupHubContract : SmartContract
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
    private const int MaxForcedEntryChunkBytes = ushort.MaxValue; // Neo core ApplicationEngine.MaxStorageValueSize

    // Gateway / SharedBridge (doc.md §4) — reserved lean prefixes matching historical SettlementManager layout.
    private const byte PrefixGatewayFinalizedRecord = 0x09;   // 0x09 + chainId(4) + batch(8) -> 64B record
    private const byte PrefixGatewayFinalizedThrough = 0x0A;  // 0x0A + chainId(4) -> ulong watermark
    private const byte PrefixSharedBridge = 0x0B;             // 0x0B -> SharedBridge hash
    private const byte PrefixGlobalRoot = 0x0C;               // 0x0C + epoch(8) -> 32B global root
    private const byte PrefixGlobalRootProofInput = 0x0D;     // 0x0D + epoch(8) -> 32B proof-input hash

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
        ExecutionEngine.Assert(configBytes != null && configBytes.Length == ConfigSize, "invalid config size");
        var embeddedId = ReadUInt32(configBytes!, 0);
        ExecutionEngine.Assert(embeddedId == chainId, "config chainId mismatch");
        ExecutionEngine.Assert(chainId > 0, "chainId 0 reserved for L1");
        ExecutionEngine.Assert(!genesisStateRoot.Equals(UInt256.Zero), "genesis root must be non-zero");

        var configKey = ConfigKey(chainId);
        var genesisKey = GenesisRootKey(chainId);
        var existingConfig = Storage.Get(configKey);
        var existingRoot = Storage.Get(genesisKey);

        // First registration atomically persists config and the immutable non-zero genesis root in
        // one call (doc.md §3.2): no two-step owner path - and no partial initialization - can be
        // observed as an active chain. Re-registration is idempotent: it may refresh config only
        // while the already-registered genesis root is unchanged; it can never replace the root.
        if (existingConfig == null && existingRoot == null)
        {
            Storage.Put(configKey, configBytes!);
            Storage.Put(genesisKey, genesisStateRoot);
            OnChainRegistered(chainId, configBytes!);
            OnGenesisRootRegistered(chainId, genesisStateRoot);
            return;
        }

        ExecutionEngine.Assert(existingConfig != null, "chain already registered");
        ExecutionEngine.Assert(existingRoot != null && ((UInt256)existingRoot).Equals(genesisStateRoot),
            "genesis root already registered");
        Storage.Put(configKey, configBytes!);
        OnChainRegistered(chainId, configBytes!);
    }

    public static void UpdateChain(byte[] configBytes)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(configBytes != null && configBytes.Length == ConfigSize, "invalid config size");
        var chainId = ReadUInt32(configBytes!, 0);
        var existing = Storage.Get(ConfigKey(chainId));
        ExecutionEngine.Assert(existing != null, "chain not registered");
        Storage.Put(ConfigKey(chainId), configBytes!);
        OnChainRegistered(chainId, configBytes!);
    }

    public static void PauseChain(uint chainId)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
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
        var raw = Storage.Get(ConfigKey(chainId));
        ExecutionEngine.Assert(raw != null, "chain not registered");
        var config = (byte[])raw!;
        config[OffsetActive] = 1;
        Storage.Put(ConfigKey(chainId), config);
        OnChainStatusChanged(chainId, true);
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

    // =========================================================================
    // Pillar 1.3: Anti-Censorship / Forced Inclusion (Internal Native Access)
    // =========================================================================

    /// <summary>
    /// Enqueue a forced transaction with full anti-censorship guarantees (doc.md §15.4).
    /// Stores transaction bytes, submitter, deadline, and collects GAS fee.
    /// </summary>
    public static ulong EnqueueForcedTransaction(uint chainId, byte[] transactionBytes, UInt256 transactionHash)
    {
        ExecutionEngine.Assert(chainId > 0, "chainId 0 reserved for L1");
        // SIZE rejects null without comparing a potentially 102400-byte ByteString, whose
        // comparison would exceed NeoVM's 65536-byte comparable-item limit.
        ExecutionEngine.Assert(transactionBytes.Length > 0, "transaction empty");
        ExecutionEngine.Assert(transactionBytes.Length <= MaxEncodedTxBytes, "tx too large");
        ExecutionEngine.Assert(!transactionHash.Equals(UInt256.Zero), "transaction hash zero");
        ExecutionEngine.Assert(IsActive(chainId), "chain inactive");
        AssertChainNotPaused(chainId);

        var txBytes = transactionBytes!;
        var computedHash = HashTransaction(txBytes);
        ExecutionEngine.Assert(computedHash.Equals(transactionHash), "txHash does not match encodedTx");

        var submitter = Runtime.Transaction.Sender;
        ExecutionEngine.Assert(submitter.IsValid && !submitter.IsZero && Runtime.CheckWitness(submitter),
            "transaction sender must sign the forced-inclusion request");
        var nowSec = (uint)(Runtime.Time / 1000u);
        var deadline = GetDeadlineSeconds();
        var deadlineUnixSec = nowSec + deadline;
        ExecutionEngine.Assert(deadlineUnixSec >= nowSec, "forced-inclusion deadline overflow");

        var tail = GetForcedTail(chainId);
        var payload = EncodeForcedEntry(submitter, transactionHash, txBytes, deadlineUnixSec);
        StoreForcedEntry(chainId, tail, payload);
        Storage.Put(ForcedTailKey(chainId), (BigInteger)(tail + 1));

        var fee = GetFee();
        if (fee > 0)
        {
            ExecutionEngine.Assert((bool)GAS.Transfer(submitter, Runtime.ExecutingScriptHash, fee, null),
                "GAS fee transfer failed");
        }

        OnForcedTransactionEnqueued(chainId, tail, submitter, transactionHash);
        return tail;
    }

    /// <summary>
    /// Mark the current forced-queue head as consumed after Merkle proof verification.
    /// Requires the transaction to have been included in a finalized batch's txRoot. The
    /// consumption is charged to that proof's batch so reverting it restores the queue head.
    /// </summary>
    public static void Consume(
        uint chainId,
        ulong batchNumber,
        ulong nonce,
        byte[][] siblings,
        ulong leafIndex)
    {
        ExecutionEngine.Assert(chainId > 0, "chainId 0 is reserved for L1");
        // Manual proofs cannot leave consumed holes behind the head: a later count-based batch
        // would otherwise advance past an unconsumed transaction and suppress censorship reports.
        ExecutionEngine.Assert(nonce == GetForcedHead(chainId), "forced transaction queue order");
        ExecutionEngine.Assert(siblings != null, "siblings required");
        var proofSiblings = siblings!;
        ExecutionEngine.Assert(proofSiblings.Length <= MaxTransactionProofDepth, "proof too deep");

        var entry = Storage.Get(ForcedTxKey(chainId, nonce));
        ExecutionEngine.Assert(entry != null, "entry not found");
        var encodedEntry = (byte[])entry!;
        ValidateForcedEntryHeader(encodedEntry);
        var txHash = ReadUInt256(encodedEntry, 20);

        var key = ForcedConsumedKey(chainId, nonce);
        ExecutionEngine.Assert(Storage.Get(key) == null, "already consumed");
        Storage.Put(key, new byte[] { 1 });

        var commitment = Storage.Get(BatchCommitmentKey(chainId, batchNumber));
        ExecutionEngine.Assert(commitment != null, "batch not found");
        ExecutionEngine.Assert(GetBatchStatus(chainId, batchNumber) == StatusFinalized, "batch not finalized");
        var txRoot = (UInt256)ReadBytes((byte[])commitment!, OffsetTxRoot, 32);
        ExecutionEngine.Assert(!txRoot.Equals(UInt256.Zero), "batch has no transactions");
        ExecutionEngine.Assert(VerifyMerkleProof(txHash, txRoot, proofSiblings, leafIndex),
            "invalid forced-transaction proof");

        Storage.Put(ForcedHeadKey(chainId), (BigInteger)(nonce + 1));
        var countKey = BatchForcedCountKey(chainId, batchNumber);
        var rawCount = Storage.Get(countKey);
        ulong consumed = 0;
        if (rawCount != null) consumed = (ulong)(BigInteger)rawCount;
        Storage.Put(countKey, (BigInteger)(consumed + 1));
        OnForcedTxConsumed(chainId, nonce);
    }

    /// <summary>
    /// Report censorship when a forced transaction deadline has passed without inclusion.
    /// Returns true if deadline passed and report recorded, false if deadline not yet reached.
    /// </summary>
    public static bool ReportCensorship(uint chainId, ulong nonce)
    {
        ExecutionEngine.Assert(!IsConsumed(chainId, nonce), "already consumed");
        var reportedKey = ForcedReportedKey(chainId, nonce);
        ExecutionEngine.Assert(Storage.Get(reportedKey) == null, "censorship already reported");
        var entry = ReadForcedEntry(chainId, nonce);
        ExecutionEngine.Assert(entry.Length > 0, "entry not found");
        var deadline = ReadUInt32(entry, entry.Length - 4);
        var nowSec = (uint)(Runtime.Time / 1000u);
        if (nowSec < deadline) return false;

        // Record the censorship report FIRST, unconditionally.
        //
        // The report is the anti-censorship EVIDENCE: it must be recorded even when the
        // caller is not allowed to escalate to a pause. Recording it only inside the
        // privileged branch meant that a rejected report rolled back the evidence too, so
        // the censorship could never be proven.
        Storage.Put(reportedKey, new byte[] { 1 });
        OnCensorshipReported(chainId, nonce);

        // Escalation to a pause is a separate, PRIVILEGED step. An unprivileged report must
        // not be able to pause a chain — otherwise anyone could DoS a chain by reporting a
        // stale forced transaction.
        var governance = GetGovernanceController();
        if (governance.IsValid && !governance.IsZero)
        {
            var authorized = Runtime.CheckWitness(GetOwner()) || Runtime.CheckWitness(governance);
            if (authorized)
            {
                Contract.Call(governance, "pauseChain", CallFlags.All, chainId);
            }
        }

        return true;
    }

    /// <summary>
    /// Return the canonical encoded forced-inclusion entry, or an empty array when absent.
    /// Layout: 20-byte sender, 32-byte canonical transaction id, 4-byte LE transaction length,
    /// full signed transaction, and 4-byte LE absolute deadline. Large entries are transparently
    /// reconstructed from storage values bounded by Neo core's 65535-byte limit.
    /// </summary>
    [Safe]
    public static byte[] GetForcedInclusion(uint chainId, ulong nonce)
    {
        return ReadForcedEntry(chainId, nonce);
    }

    /// <summary>True if (chainId, nonce) has been marked consumed.</summary>
    [Safe]
    public static bool IsConsumed(uint chainId, ulong nonce)
    {
        return Storage.Get(ForcedConsumedKey(chainId, nonce)) != null;
    }

    /// <summary>True if (chainId, nonce) has already produced a censorship report.</summary>
    [Safe]
    public static bool IsCensorshipReported(uint chainId, ulong nonce)
    {
        return Storage.Get(ForcedReportedKey(chainId, nonce)) != null;
    }

    /// <summary>Get the GAS fee required to enqueue a forced transaction.</summary>
    [Safe]
    public static BigInteger GetFee()
    {
        var raw = Storage.Get(new byte[] { PrefixForcedFee });
        return raw == null ? 0 : (BigInteger)raw;
    }

    /// <summary>Set the GAS fee for forced transactions (owner only).</summary>
    public static void SetFee(BigInteger fee)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(fee >= 0, "fee must be non-negative");
        Storage.Put(new byte[] { PrefixForcedFee }, fee);
    }

    /// <summary>Accept only the exact native-GAS forced-inclusion fee paid by the transaction sender.</summary>
    public static void OnNEP17Payment(UInt160 from, BigInteger amount, object? data)
    {
        ExecutionEngine.Assert(Runtime.CallingScriptHash == GAS.Hash, "only native GAS fees accepted");
        var fee = GetFee();
        ExecutionEngine.Assert(fee > 0 && amount == fee, "incorrect forced-inclusion fee");
        ExecutionEngine.Assert(from == Runtime.Transaction.Sender, "fee payer must be transaction sender");
    }

    /// <summary>Get the deadline window in seconds for forced transaction inclusion.</summary>
    [Safe]
    public static uint GetDeadlineSeconds()
    {
        var raw = Storage.Get(new byte[] { PrefixForcedDeadline });
        return raw == null ? DefaultDeadlineSeconds : (uint)(BigInteger)raw;
    }

    /// <summary>Set the deadline window (owner only, must be within allowed range).</summary>
    public static void SetDeadlineSeconds(uint seconds)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(seconds >= MinDeadlineSeconds && seconds <= MaxDeadlineSeconds,
            "deadline out of range");
        Storage.Put(new byte[] { PrefixForcedDeadline }, (BigInteger)seconds);
    }

    private static byte[] EncodeForcedEntry(UInt160 sender, UInt256 txHash, byte[] tx, uint deadlineUnixSec)
    {
        // 20B sender + 32B txHash + 4B txLen + tx bytes + 4B deadline = 60 + tx.Length.
        var size = 20 + 32 + 4 + tx.Length + 4;
        var buf = new byte[size];
        var pos = 0;
        var s = (byte[])sender;
        for (var i = 0; i < 20; i++) buf[pos + i] = s[i];
        pos += 20;
        var h = (byte[])txHash;
        for (var i = 0; i < 32; i++) buf[pos + i] = h[i];
        pos += 32;
        buf[pos++] = (byte)tx.Length; buf[pos++] = (byte)(tx.Length >> 8);
        buf[pos++] = (byte)(tx.Length >> 16); buf[pos++] = (byte)(tx.Length >> 24);
        for (var i = 0; i < tx.Length; i++) buf[pos + i] = tx[i];
        pos += tx.Length;
        buf[pos++] = (byte)deadlineUnixSec; buf[pos++] = (byte)(deadlineUnixSec >> 8);
        buf[pos++] = (byte)(deadlineUnixSec >> 16); buf[pos++] = (byte)(deadlineUnixSec >> 24);
        return buf;
    }

    private static void StoreForcedEntry(uint chainId, ulong nonce, byte[] entry)
    {
        ExecutionEngine.Assert(entry.Length >= 60 && entry.Length <= 60 + MaxEncodedTxBytes,
            "entry size mismatch");
        var firstLength = entry.Length > MaxForcedEntryChunkBytes
            ? MaxForcedEntryChunkBytes
            : entry.Length;
        Storage.Put(ForcedTxKey(chainId, nonce), ReadBytes(entry, 0, firstLength));
        var offset = firstLength;
        for (var chunkIndex = 1; offset < entry.Length; chunkIndex++)
        {
            var remaining = entry.Length - offset;
            var length = remaining > MaxForcedEntryChunkBytes ? MaxForcedEntryChunkBytes : remaining;
            Storage.Put(ForcedTxChunkKey(chainId, nonce, chunkIndex), ReadBytes(entry, offset, length));
            offset += length;
        }
    }

    private static int ValidateForcedEntryHeader(byte[] entry)
    {
        ExecutionEngine.Assert(entry.Length >= 60, "entry malformed");
        var txLength = ReadUInt32(entry, 52);
        ExecutionEngine.Assert(txLength > 0 && txLength <= MaxEncodedTxBytes, "entry length mismatch");
        var fullLength = 60 + (int)txLength;
        var rootLength = fullLength > MaxForcedEntryChunkBytes ? MaxForcedEntryChunkBytes : fullLength;
        ExecutionEngine.Assert(entry.Length == rootLength, "entry length mismatch");
        return fullLength;
    }

    private static byte[] ReadForcedEntry(uint chainId, ulong nonce)
    {
        var raw = Storage.Get(ForcedTxKey(chainId, nonce));
        if (raw == null) return new byte[0];
        var first = (byte[])raw;
        var fullLength = ValidateForcedEntryHeader(first);
        if (first.Length == fullLength) return first;

        var entry = new byte[fullLength];
        for (var index = 0; index < first.Length; index++) entry[index] = first[index];
        var offset = first.Length;
        for (var chunkIndex = 1; offset < fullLength; chunkIndex++)
        {
            var rawChunk = Storage.Get(ForcedTxChunkKey(chainId, nonce, chunkIndex));
            ExecutionEngine.Assert(rawChunk != null, "entry chunk missing");
            var chunk = (byte[])rawChunk!;
            var remaining = fullLength - offset;
            var expectedLength = remaining > MaxForcedEntryChunkBytes ? MaxForcedEntryChunkBytes : remaining;
            ExecutionEngine.Assert(chunk.Length == expectedLength, "entry chunk length mismatch");
            for (var index = 0; index < chunk.Length; index++) entry[offset + index] = chunk[index];
            offset += chunk.Length;
        }
        return entry;
    }

    /// <summary>
    /// Recompute the canonical Neo transaction id: one SHA-256 over the unsigned transaction
    /// prefix, exactly as Neo core's Transaction.Hash and neo-execution-core do. Witnesses are
    /// parsed and checked structurally but deliberately excluded from the identifier.
    /// Nested parsers pass cursors explicitly, so their state is deterministic in the NeoVM artifact.
    /// </summary>
    private static UInt256 HashTransaction(byte[] tx)
    {
        ExecutionEngine.Assert(tx.Length <= 102400, "canonical transaction too large");
        var offset = 0;
        ExecutionEngine.Assert(ReadTransactionByte(tx, offset++) == 0, "unsupported transaction version");
        EnsureTransactionBytes(tx, offset, 4);
        offset += 4; // nonce
        var systemFee = ReadTransactionInt64(tx, offset);
        offset += 8;
        var networkFee = ReadTransactionInt64(tx, offset);
        offset += 8;
        EnsureTransactionBytes(tx, offset, 4);
        offset += 4; // validUntilBlock
        ExecutionEngine.Assert(systemFee >= 0 && networkFee >= 0 && systemFee <= long.MaxValue - networkFee,
            "invalid transaction fees");

        var packedCount = ReadTransactionCount(tx, offset, 16);
        var signerCount = (int)(packedCount & uint.MaxValue);
        offset = (int)(packedCount >> 32);
        ExecutionEngine.Assert(signerCount > 0, "transaction requires a signer");
        var signerOffsets = new int[signerCount];
        for (var index = 0; index < signerCount; index++)
        {
            for (var previous = 0; previous < index; previous++)
                ExecutionEngine.Assert(!TransactionFieldsEqual(tx, signerOffsets[previous], offset, 20),
                    "duplicate transaction signer");
            signerOffsets[index] = offset;
            offset = SkipTransactionSigner(tx, offset);
        }

        packedCount = ReadTransactionCount(tx, offset, 16 - signerCount);
        var attributeCount = (int)(packedCount & uint.MaxValue);
        offset = (int)(packedCount >> 32);
        var uniqueAttributes = 0;
        for (var index = 0; index < attributeCount; index++)
        {
            var packedAttribute = SkipTransactionAttribute(tx, offset, uniqueAttributes);
            uniqueAttributes = (int)(packedAttribute & uint.MaxValue);
            offset = (int)(packedAttribute >> 32);
        }

        packedCount = ReadTransactionCount(tx, offset, 65535);
        var scriptLength = (int)(packedCount & uint.MaxValue);
        offset = (int)(packedCount >> 32);
        ExecutionEngine.Assert(scriptLength > 0, "transaction script is empty");
        EnsureTransactionBytes(tx, offset, scriptLength);
        offset += scriptLength;
        var unsignedEnd = offset;

        packedCount = ReadTransactionCount(tx, offset, 16);
        var witnessCount = (int)(packedCount & uint.MaxValue);
        offset = (int)(packedCount >> 32);
        ExecutionEngine.Assert(witnessCount == signerCount, "transaction witness count mismatch");
        for (var index = 0; index < witnessCount; index++)
        {
            packedCount = ReadTransactionCount(tx, offset, 1024);
            var invocationLength = (int)(packedCount & uint.MaxValue);
            offset = (int)(packedCount >> 32);
            EnsureTransactionBytes(tx, offset, invocationLength);
            offset += invocationLength;
            packedCount = ReadTransactionCount(tx, offset, 1024);
            var verificationLength = (int)(packedCount & uint.MaxValue);
            offset = (int)(packedCount >> 32);
            EnsureTransactionBytes(tx, offset, verificationLength);
            offset += verificationLength;
        }
        ExecutionEngine.Assert(offset == tx.Length, "trailing transaction bytes");

        var unsigned = new byte[unsignedEnd];
        for (var index = 0; index < unsignedEnd; index++) unsigned[index] = tx[index];
        return (UInt256)CryptoLib.Sha256((ByteString)unsigned);
    }

    private static bool TransactionFieldsEqual(byte[] tx, int leftOffset, int rightOffset, int length)
    {
        for (var index = 0; index < length; index++)
        {
            if (tx[leftOffset + index] != tx[rightOffset + index]) return false;
        }
        return true;
    }

    private static int SkipTransactionSigner(byte[] tx, int offset)
    {
        EnsureTransactionBytes(tx, offset, 20);
        offset += 20;
        var scopes = ReadTransactionByte(tx, offset++);
        ExecutionEngine.Assert((scopes & 0x0E) == 0 && ((scopes & 0x80) == 0 || scopes == 0x80),
            "invalid transaction witness scopes");
        if ((scopes & 0x10) != 0)
        {
            var packedCount = ReadTransactionCount(tx, offset, 16);
            var count = (int)(packedCount & uint.MaxValue);
            offset = (int)(packedCount >> 32);
            EnsureTransactionBytes(tx, offset, count * 20);
            offset += count * 20;
        }
        if ((scopes & 0x20) != 0)
        {
            var packedCount = ReadTransactionCount(tx, offset, 16);
            var count = (int)(packedCount & uint.MaxValue);
            offset = (int)(packedCount >> 32);
            EnsureTransactionBytes(tx, offset, count * 33);
            for (var index = 0; index < count; index++)
                ValidateTransactionPoint(tx, offset + index * 33);
            offset += count * 33;
        }
        if ((scopes & 0x40) != 0)
        {
            var packedCount = ReadTransactionCount(tx, offset, 16);
            var ruleCount = (int)(packedCount & uint.MaxValue);
            offset = (int)(packedCount >> 32);
            for (var index = 0; index < ruleCount; index++)
            {
                ExecutionEngine.Assert(ReadTransactionByte(tx, offset++) <= 1,
                    "invalid witness rule action");
                offset = SkipTransactionCondition(tx, offset, 3);
            }
        }
        return offset;
    }

    private static int SkipTransactionCondition(byte[] tx, int offset, int remainingDepth)
    {
        ExecutionEngine.Assert(remainingDepth > 0, "witness condition nesting too deep");
        var type = ReadTransactionByte(tx, offset++);
        if (type == 0x00)
        {
            ExecutionEngine.Assert(ReadTransactionByte(tx, offset++) <= 1,
                "invalid boolean witness condition");
            return offset;
        }
        if (type == 0x01)
            return SkipTransactionCondition(tx, offset, remainingDepth - 1);
        if (type == 0x02 || type == 0x03)
        {
            var packedCount = ReadTransactionCount(tx, offset, 16);
            var count = (int)(packedCount & uint.MaxValue);
            offset = (int)(packedCount >> 32);
            ExecutionEngine.Assert(count > 0, "empty witness condition children");
            for (var index = 0; index < count; index++)
                offset = SkipTransactionCondition(tx, offset, remainingDepth - 1);
            return offset;
        }
        if (type == 0x18 || type == 0x28)
        {
            EnsureTransactionBytes(tx, offset, 20);
            return offset + 20;
        }
        if (type == 0x19 || type == 0x29)
        {
            EnsureTransactionBytes(tx, offset, 33);
            ValidateTransactionPoint(tx, offset);
            return offset + 33;
        }
        ExecutionEngine.Assert(type == 0x20, "unknown witness condition type");
        return offset;
    }

    private static void ValidateTransactionPoint(byte[] tx, int offset)
    {
        ExecutionEngine.Assert(tx[offset] == 0x02 || tx[offset] == 0x03, "invalid secp256r1 point");
        // The native ECPoint converter performs the complete SEC1 decode: prefix, field range,
        // curve equation and square-root existence. Account derivation itself is read-only;
        // do not duplicate P-256 arithmetic in NeoVM, whose signed integers cannot hold its modulus.
        Contract.CreateStandardAccount((ECPoint)ReadBytes(tx, offset, 33));
    }

    private static long SkipTransactionAttribute(byte[] tx, int offset, int uniqueAttributes)
    {
        var type = ReadTransactionByte(tx, offset++);
        var uniqueBit = 0;
        if (type == 0x01) uniqueBit = 1;
        else if (type == 0x11)
        {
            uniqueBit = 2;
            EnsureTransactionBytes(tx, offset, 8);
            offset += 8;
            var responseCode = ReadTransactionByte(tx, offset++);
            ExecutionEngine.Assert(
                responseCode == 0x00 || responseCode == 0x10 || responseCode == 0x12
                || responseCode == 0x14 || responseCode == 0x16 || responseCode == 0x18
                || responseCode == 0x1A || responseCode == 0x1C || responseCode == 0x1F
                || responseCode == 0xFF,
                "invalid oracle response code");
            var resultStart = offset;
            var packedCount = ReadTransactionCount(tx, offset, 65535);
            var resultLength = (int)(packedCount & uint.MaxValue);
            offset = (int)(packedCount >> 32);
            EnsureTransactionBytes(tx, offset, resultLength);
            offset += resultLength;
            ExecutionEngine.Assert(responseCode == 0 || offset == resultStart + 1,
                "non-success oracle response must have empty result");
        }
        else if (type == 0x20)
        {
            uniqueBit = 4;
            EnsureTransactionBytes(tx, offset, 4);
            offset += 4;
        }
        else if (type == 0x21)
        {
            EnsureTransactionBytes(tx, offset, 32);
            offset += 32;
        }
        else if (type == 0x22)
        {
            uniqueBit = 8;
            EnsureTransactionBytes(tx, offset, 1);
            offset += 1;
        }
        else ExecutionEngine.Assert(false, "unknown transaction attribute");
        ExecutionEngine.Assert(uniqueBit == 0 || (uniqueAttributes & uniqueBit) == 0,
            "duplicate non-repeatable transaction attribute");
        uniqueAttributes |= uniqueBit;
        return ((long)offset << 32) | (uint)uniqueAttributes;
    }

    private static long ReadTransactionCount(byte[] tx, int offset, int maximum)
    {
        var marker = ReadTransactionByte(tx, offset++);
        ulong value = marker;
        if (marker > 0xFC)
        {
            var byteCount = marker == 0xFD ? 2 : marker == 0xFE ? 4 : 8;
            EnsureTransactionBytes(tx, offset, byteCount);
            value = 0;
            for (var index = 0; index < byteCount; index++)
                value |= (ulong)ReadTransactionByte(tx, offset + index) << (index * 8);
            offset += byteCount;
            if (marker == 0xFD) ExecutionEngine.Assert(value >= 0xFD, "non-canonical transaction varint");
            else if (marker == 0xFE) ExecutionEngine.Assert(value > 65535, "non-canonical transaction varint");
            else ExecutionEngine.Assert(value > uint.MaxValue, "non-canonical transaction varint");
        }
        ExecutionEngine.Assert(value <= (ulong)maximum, "transaction collection exceeds limit");
        return ((long)offset << 32) | (uint)value;
    }

    private static long ReadTransactionInt64(byte[] tx, int offset)
    {
        EnsureTransactionBytes(tx, offset, 8);
        long value = 0;
        for (var index = 0; index < 8; index++)
            value |= (long)ReadTransactionByte(tx, offset + index) << (index * 8);
        return value;
    }

    private static byte ReadTransactionByte(byte[] tx, int offset)
    {
        ExecutionEngine.Assert(offset >= 0 && offset < tx.Length, "truncated transaction");
        return tx[offset];
    }

    private static void EnsureTransactionBytes(byte[] tx, int offset, int count)
    {
        ExecutionEngine.Assert(count >= 0, "negative transaction field length");
        ExecutionEngine.Assert(offset >= 0, "negative transaction offset");
        ExecutionEngine.Assert(offset <= tx.Length, "transaction offset exceeds input");
        ExecutionEngine.Assert(count <= tx.Length - offset, "transaction field exceeds remaining bytes");
    }

    private static bool VerifyMerkleProof(UInt256 leafHash, UInt256 root, byte[][] siblings, ulong leafIndex)
    {
        ExecutionEngine.Assert(siblings != null, "siblings required");
        var proofSiblings = siblings!;
        ExecutionEngine.Assert(proofSiblings.Length <= 64, "proof too deep");
        var current = (byte[])leafHash;
        var index = leafIndex;
        for (var i = 0; i < proofSiblings.Length; i++)
        {
            var sibling = proofSiblings[i];
            ExecutionEngine.Assert(sibling.Length == 32, "sibling must be 32 bytes");
            var combined = new byte[64];
            if ((index & 1UL) == 0UL)
            {
                for (var j = 0; j < 32; j++) combined[j] = current[j];
                for (var j = 0; j < 32; j++) combined[32 + j] = sibling[j];
            }
            else
            {
                for (var j = 0; j < 32; j++) combined[j] = sibling[j];
                for (var j = 0; j < 32; j++) combined[32 + j] = current[j];
            }
            var h1 = CryptoLib.Sha256((ByteString)combined);
            current = (byte[])CryptoLib.Sha256(h1);
            index = index >> 1;
        }
        if (index != 0UL) return false;
        return root.Equals((UInt256)current);
    }

    private static void ConsumeForcedTransactionsInternal(uint chainId, uint count)
    {
        if (count == 0) return;
        var head = GetForcedHead(chainId);
        var tail = GetForcedTail(chainId);
        ExecutionEngine.Assert(head + count <= tail, "forced transaction queue underflow");
        var newHead = head + count;
        Storage.Put(ForcedHeadKey(chainId), (BigInteger)newHead);
        // Mark each consumed nonce as consumed.
        //
        // Without this, `IsConsumed(chainId, nonce)` stays false for every transaction that
        // was included via the batch path, so anyone could later call ReportCensorship on
        // an already-included transaction and (via the governance pause) DoS the chain —
        // the anti-censorship mechanism could be turned against honest sequencers.
        // The `Consume` path already writes this flag; the batch path must do the same.
        for (var nonce = head; nonce < newHead; nonce++)
        {
            Storage.Put(ForcedConsumedKey(chainId, nonce), new byte[] { 1 });
        }
        OnForcedTransactionsConsumed(chainId, head, count);
    }

    [Safe]
    public static ulong GetNextForcedNonce(uint chainId) => GetForcedHead(chainId);

    [Safe]
    public static ulong GetPendingForcedCount(uint chainId)
    {
        var head = GetForcedHead(chainId);
        var tail = GetForcedTail(chainId);
        return tail >= head ? tail - head : 0;
    }

    // =========================================================================
    // Pillar 1.4: Zero-Hop High-Performance Batch Settlement
    // =========================================================================

    /// <summary>
    /// Atomically submits and finalizes a non-optimistic batch (ZK / Multisig) in a single L1 transaction.
    /// Eliminates all internal Contract.Calls to ChainRegistry, DARegistry, and ForcedInclusion.
    /// </summary>
    /// <param name="forcedInclusionCount">
    /// Contiguous forced-inclusion queue entries consumed by this batch (from current head).
    /// Legacy V1 permits zero only; V2 seals the count and storage-derived queue identity
    /// into the 384-byte public-input domain.
    /// </param>
    public static void SubmitAndFinalizeBatch(
        byte[] commitmentBytes,
        byte[] l1MessageHash,
        byte[] blockContextHash,
        uint forcedInclusionCount)
    {
        // V1 has no queue identity in its public-input hash. Keep zero-consumption batches
        // readable for migration, but never let a legacy proof advance the forced queue.
        ExecutionEngine.Assert(forcedInclusionCount == 0,
            "V1 cannot consume forced transactions; use submitAndFinalizeBatchV2");
        SubmitAndFinalizeBatchInternal(
            commitmentBytes, l1MessageHash, blockContextHash, 0, false);
    }

    public static void SubmitAndFinalizeBatchV2(
        byte[] commitmentBytes,
        byte[] l1MessageHash,
        byte[] blockContextHash,
        uint forcedInclusionCount)
        => SubmitAndFinalizeBatchInternal(
            commitmentBytes, l1MessageHash, blockContextHash, forcedInclusionCount, true);

    private static void SubmitAndFinalizeBatchInternal(
        byte[] commitmentBytes,
        byte[] l1MessageHash,
        byte[] blockContextHash,
        uint forcedInclusionCount,
        bool bindForcedQueue)
    {
        var chainId = ReadUInt32(commitmentBytes, OffsetChainId);
        var batchNumber = ReadUInt64(commitmentBytes, OffsetBatchNumber);
        SubmitBatchCore(
            commitmentBytes,
            l1MessageHash,
            blockContextHash,
            chainId,
            batchNumber,
            commitmentBytes[OffsetProofType],
            forcedInclusionCount,
            bindForcedQueue);
        FinalizeBatchInternal(
            chainId, batchNumber, (UInt256)ReadBytes(commitmentBytes, OffsetPostStateRoot, 32));
    }

    public static void SubmitBatch(
        byte[] commitmentBytes,
        byte[] l1MessageHash,
        byte[] blockContextHash,
        uint forcedInclusionCount)
    {
        ExecutionEngine.Assert(forcedInclusionCount == 0,
            "V1 cannot consume forced transactions; use submitBatchV2");
        SubmitBatchInternal(commitmentBytes, l1MessageHash, blockContextHash, 0, false);
    }

    public static void SubmitBatchV2(
        byte[] commitmentBytes,
        byte[] l1MessageHash,
        byte[] blockContextHash,
        uint forcedInclusionCount)
        => SubmitBatchInternal(
            commitmentBytes, l1MessageHash, blockContextHash, forcedInclusionCount, true);

    private static void SubmitBatchInternal(
        byte[] commitmentBytes,
        byte[] l1MessageHash,
        byte[] blockContextHash,
        uint forcedInclusionCount,
        bool bindForcedQueue)
    {
        var chainId = ReadUInt32(commitmentBytes, OffsetChainId);
        var batchNumber = ReadUInt64(commitmentBytes, OffsetBatchNumber);
        var proofType = commitmentBytes[OffsetProofType];
        SubmitBatchCore(
            commitmentBytes,
            l1MessageHash,
            blockContextHash,
            chainId,
            batchNumber,
            proofType,
            forcedInclusionCount,
            bindForcedQueue);
        var statusKey = BatchStatusKey(chainId, batchNumber);
        Storage.Put(statusKey, new byte[] { StatusPending });
        OnBatchSubmitted(
            chainId, batchNumber, (UInt256)ReadBytes(commitmentBytes, OffsetPostStateRoot, 32));
    }

    private static void SubmitBatchCore(
        byte[] commitmentBytes,
        byte[] l1MessageHash,
        byte[] blockContextHash,
        uint chainId,
        ulong batchNumber,
        byte proofType,
        uint forcedInclusionCount,
        bool bindForcedQueue)
    {
        ExecutionEngine.Assert(commitmentBytes.Length >= HeaderMinLength, "commitment header too short");
        ExecutionEngine.Assert(l1MessageHash != null && l1MessageHash.Length == 32, "l1MessageHash must be 32 bytes");
        ExecutionEngine.Assert(blockContextHash != null && blockContextHash.Length == 32, "blockContextHash must be 32 bytes");
        var l1MsgHash = l1MessageHash!;
        var ctxHash = blockContextHash!;
        ExecutionEngine.Assert(IsActive(chainId), "chain inactive");
        AssertChainNotPaused(chainId);
        // The optimistic state machine (challenge window, bonds, deadline finalization) is not
        // wired in this contract, so an optimistic batch here would finalize without any
        // challenge protection. Fail closed until the window pipeline exists.
        ExecutionEngine.Assert(proofType != ProofTypeOptimistic,
            "optimistic batches require a wired challenge window");

        var latestFinalized = GetLatestFinalizedBatchNumber(chainId);
        ExecutionEngine.Assert(batchNumber == latestFinalized + 1, "batch out of sequence");

        var preStateRoot = (UInt256)ReadBytes(commitmentBytes, OffsetPreStateRoot, 32);
        var canonicalPre = GetCanonicalStateRoot(chainId);
        ExecutionEngine.Assert(preStateRoot.Equals(canonicalPre), "pre-state root mismatch");

        // SecurityLevel / ProofType / DAMode are distinct protocol domains (doc.md §12): a
        // Validium chain must run ZK proofs over off-chain DA, a Validity chain ZK over L1 DA,
        // and no chain may settle under its advertised security label.
        var config = (byte[])Storage.Get(ConfigKey(chainId))!;
        var securityLevel = config[OffsetSecurityLevel];
        var daMode = config[OffsetDAMode];
        AssertSecurityConfigurationCompatible(securityLevel, daMode);
        ExecutionEngine.Assert(IsProofTypeCompatible(securityLevel, proofType),
            "proof type incompatible with chain's advertised security level");

        // Native Direct Storage DA recording (0 Contract.Call hops)
        var daCommitment = (UInt256)ReadBytes(commitmentBytes, OffsetDACommitment, 32);
        RecordBatchDAInternal(chainId, batchNumber, daCommitment);

        // V2 binds the exact queue range, not merely its count. The binding is rebuilt from
        // contract storage; an external prover cannot choose the queue identity it proves.
        var expectedPubInputHash = ComputePublicInputHash(
            commitmentBytes, l1MsgHash, ctxHash, forcedInclusionCount, bindForcedQueue, chainId);
        var committedPubInputHash = (UInt256)ReadBytes(commitmentBytes, OffsetPublicInputHash, 32);
        ExecutionEngine.Assert(expectedPubInputHash.Equals(committedPubInputHash), "public input hash mismatch");

        // Proof verification is unconditional: the verifier registry is mandatory at deploy and
        // settlement never degrades to unverifiable finalization.
        var verifierReg = GetVerifierRegistry();
        ExecutionEngine.Assert(verifierReg != UInt160.Zero, "verifier registry not configured");
        var verified = (bool)Contract.Call(verifierReg, "verifyProof", CallFlags.All, commitmentBytes);
        ExecutionEngine.Assert(verified, "proof verification failed");

        // Store commitment bytes
        Storage.Put(BatchCommitmentKey(chainId, batchNumber), commitmentBytes);

        // Advance the anti-censorship queue. Count is sealed into the public-input hash above;
        // it is also recorded per batch so RevertBatch can rewind the queue head (anti-censorship
        // requires the forced txs to survive a governance rollback of a bad batch).
        ConsumeForcedTransactionsInternal(chainId, forcedInclusionCount);
        if (forcedInclusionCount > 0)
            Storage.Put(BatchForcedCountKey(chainId, batchNumber), (BigInteger)forcedInclusionCount);
    }

    /// <summary>
    /// The accept table for <c>SecurityLevel ⇒ ProofType</c>: a higher label is a stronger promise,
    /// so a chain may over-deliver (an Optimistic chain submitting Zk is legal) but never
    /// under-deliver. Undefined <c>proofType</c> bytes (including 0) are rejected for every level.
    /// </summary>
    /// <remarks>
    /// See doc.md §12 and §17. Read-only so off-chain tooling asks this contract instead of
    /// carrying its own copy of the table.
    /// </remarks>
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

    public static void FinalizeBatch(uint chainId, ulong batchNumber)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(IsActive(chainId), "chain inactive");
        AssertChainNotPaused(chainId);
        var latestFinalized = GetLatestFinalizedBatchNumber(chainId);
        ExecutionEngine.Assert(batchNumber == latestFinalized + 1, "must finalize sequentially");

        var statusKey = BatchStatusKey(chainId, batchNumber);
        var currentStatus = Storage.Get(statusKey);
        ExecutionEngine.Assert(currentStatus != null && currentStatus[0] == StatusPending, "batch not pending");

        var rawCommitment = Storage.Get(BatchCommitmentKey(chainId, batchNumber));
        ExecutionEngine.Assert(rawCommitment != null, "missing commitment");
        var postStateRoot = (UInt256)ReadBytes((byte[])rawCommitment!, OffsetPostStateRoot, 32);

        FinalizeBatchInternal(chainId, batchNumber, postStateRoot);
    }

    private static void FinalizeBatchInternal(uint chainId, ulong batchNumber, UInt256 postStateRoot)
    {
        Storage.Put(BatchStatusKey(chainId, batchNumber), new byte[] { StatusFinalized });
        Storage.Put(LatestBatchKey(chainId), (BigInteger)batchNumber);
        Storage.Put(CanonicalRootKey(chainId), postStateRoot);

        var rawCommitment = Storage.Get(BatchCommitmentKey(chainId, batchNumber));
        ExecutionEngine.Assert(rawCommitment != null, "missing commitment");
        RecordGatewayFinalizedBatch(chainId, batchNumber, (byte[])rawCommitment!);

        OnBatchFinalized(chainId, batchNumber, postStateRoot);
    }

    /// <summary>
    /// Roll back a disputed batch (doc.md §3.2 <c>revertBatch</c>). Before
    /// <see cref="LockGovernance"/> only the bootstrap owner may call it; after the lock only
    /// the GovernanceController contract (a relayed council proposal that reached threshold and
    /// cleared its timelock) may. Gateway-published batches are irreversible.
    /// </summary>
    /// <remarks>
    /// Revertable targets, in decreasing recency: the pending batch
    /// (<c>batchNumber == latestFinalized + 1</c>) and the latest finalized batch — no earlier
    /// finalized batch can be reverted without breaking the canonical-root chain. Reverting the
    /// latest finalized batch restores the canonical state root to that batch's pre-state root
    /// and rewinds the finalized watermark; the batch's tombstone status (<see cref="StatusReverted"/>)
    /// stays for audit. The forced-inclusion transactions the batch consumed are RESTORED by
    /// rewinding the queue head (anti-censorship: users' forced txs must survive a governance
    /// rollback; safe because only the most recent batch can be reverted, so no later
    /// consumption can have advanced the head past the rewind point).
    /// </remarks>
    public static void RevertBatch(uint chainId, ulong batchNumber)
    {
        if (IsGovernanceLocked())
            ExecutionEngine.Assert(Runtime.CheckWitness(GetGovernanceController()), "not authorized");
        else
            ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");

        RevertBatchInternal(chainId, batchNumber);
        OnBatchReverted(chainId, batchNumber);
    }

    /// <summary>
    /// Post-lock version of <see cref="RevertBatch"/> that routes through GovernanceController.
    /// Requires an approved + timelocked proposal whose payload matches the action encoding.
    /// </summary>
    public static void RevertBatchViaProposal(uint chainId, ulong batchNumber, ulong proposalId)
    {
        ExecutionEngine.Assert(IsGovernanceLocked(), "governance not locked");
        var gov = GetGovernanceController();
        ExecutionEngine.Assert(Runtime.CheckWitness(gov), "not authorized");

        // Verify proposal is approved, timelocked, and matches the expected action
        var isApproved = (bool)Contract.Call(gov, "isApprovedAndTimelocked", CallFlags.ReadOnly, proposalId);
        ExecutionEngine.Assert(isApproved, "proposal not approved + timelocked");

        var expectedAction = BuildRevertBatchAction(chainId, batchNumber);
        var matches = (bool)Contract.Call(gov, "matchesProposalPayload", CallFlags.ReadOnly, proposalId, expectedAction);
        ExecutionEngine.Assert(matches, "proposal payload mismatch");

        // Execute the revert (reusing internal logic)
        RevertBatchInternal(chainId, batchNumber);
        OnBatchReverted(chainId, batchNumber);
    }

    /// <summary>
    /// Governance-relay entry point: execute an approved, timelocked proposal relayed by the
    /// GovernanceController.
    /// </summary>
    /// <remarks>
    /// The GovernanceController calls this method after verifying that the proposal is
    /// approved, timelocked, not vetoed, and that its payload matches
    /// <paramref name="action"/>. This method re-derives the expected action encoding from
    /// the action's own parameters and asserts byte-equality — so the council's exact vote
    /// is what executes, and a relayed action cannot smuggle different parameters.
    ///
    /// The per-action consumed flag below makes each proposal executable exactly once per
    /// action type. Without it a single approved proposal could be replayed to revert
    /// several batches.
    /// </remarks>
    public static void ExecuteGovernanceProposal(byte[] action, ulong proposalId)
    {
        ExecutionEngine.Assert(action != null, "action required");
        // Bind to a non-null local: `ExecutionEngine.Assert` does not tell the compiler
        // that `action` is non-null, so every later dereference would be a warning.
        var act = action!;
        ExecutionEngine.Assert(IsGovernanceLocked(), "governance not locked");
        var gov = GetGovernanceController();
        ExecutionEngine.Assert(Runtime.CheckWitness(gov), "not authorized");

        var isApproved = (bool)Contract.Call(gov, "isApprovedAndTimelocked", CallFlags.ReadOnly, proposalId);
        ExecutionEngine.Assert(isApproved, "proposal not approved + timelocked");

        // Dispatch on the action tag. Each branch re-derives the canonical encoding and
        // asserts it equals `action` — so the proposal payload and the executed action are
        // provably the same bytes.
        if (StartsWith(act, ActionTagRevertBatch))
        {
            var expectedSize = ActionTagRevertBatch.Length + 4 + 8;
            ExecutionEngine.Assert(act.Length == expectedSize, "invalid revertBatch action size");
            var chainId = ReadUInt32(act, ActionTagRevertBatch.Length);
            var batchNumber = ReadUInt64(act, ActionTagRevertBatch.Length + 4);
            AssertActionEquals(act, BuildRevertBatchAction(chainId, batchNumber));
            AssertProposalNotConsumed(GovernanceConsumedKey(PrefixConsumedRevertBatch, proposalId));
            Storage.Put(GovernanceConsumedKey(PrefixConsumedRevertBatch, proposalId), new byte[] { 1 });
            RevertBatchInternal(chainId, batchNumber);
            OnBatchReverted(chainId, batchNumber);
            return;
        }

        if (StartsWith(act, ActionTagSetChainActive))
        {
            var expectedSize = ActionTagSetChainActive.Length + 4 + 1;
            ExecutionEngine.Assert(act.Length == expectedSize, "invalid setChainActive action size");
            var chainId = ReadUInt32(act, ActionTagSetChainActive.Length);
            var active = act[ActionTagSetChainActive.Length + 4] != 0;
            AssertActionEquals(act, BuildSetChainActiveAction(chainId, active));
            AssertProposalNotConsumed(GovernanceConsumedKey(PrefixConsumedSetChainActive, proposalId));
            Storage.Put(GovernanceConsumedKey(PrefixConsumedSetChainActive, proposalId), new byte[] { 1 });
            var raw = Storage.Get(ConfigKey(chainId));
            ExecutionEngine.Assert(raw != null, "chain not registered");
            var config = (byte[])raw!;
            config[OffsetActive] = active ? (byte)1 : (byte)0;
            Storage.Put(ConfigKey(chainId), config);
            OnChainStatusChanged(chainId, active);
            return;
        }

        if (StartsWith(act, ActionTagUpdateChain))
        {
            var configBytes = act[ActionTagUpdateChain.Length..];
            ExecutionEngine.Assert(configBytes.Length == ConfigSize, "invalid config size");
            AssertActionEquals(act, BuildUpdateChainAction(configBytes));
            AssertProposalNotConsumed(GovernanceConsumedKey(PrefixConsumedUpdateChain, proposalId));
            Storage.Put(GovernanceConsumedKey(PrefixConsumedUpdateChain, proposalId), new byte[] { 1 });
            var chainId = ReadUInt32(configBytes, 0);
            var existing = Storage.Get(ConfigKey(chainId));
            ExecutionEngine.Assert(existing != null, "chain not registered");
            Storage.Put(ConfigKey(chainId), configBytes);
            OnChainRegistered(chainId, configBytes);
            return;
        }

        ExecutionEngine.Assert(false, "unknown governance action");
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

    /// <summary>
    /// Post-lock version of <see cref="UpdateChain"/> that routes through GovernanceController.
    /// </summary>
    public static void UpdateChainViaProposal(byte[] configBytes, ulong proposalId)
    {
        ExecutionEngine.Assert(IsGovernanceLocked(), "governance not locked");
        var gov = GetGovernanceController();
        ExecutionEngine.Assert(Runtime.CheckWitness(gov), "not authorized");

        var isApproved = (bool)Contract.Call(gov, "isApprovedAndTimelocked", CallFlags.ReadOnly, proposalId);
        ExecutionEngine.Assert(isApproved, "proposal not approved + timelocked");

        var expectedAction = BuildUpdateChainAction(configBytes);
        var matches = (bool)Contract.Call(gov, "matchesProposalPayload", CallFlags.ReadOnly, proposalId, expectedAction);
        ExecutionEngine.Assert(matches, "proposal payload mismatch");

        ExecutionEngine.Assert(configBytes != null && configBytes.Length == ConfigSize, "invalid config size");
        var chainId = ReadUInt32(configBytes!, 0);
        var existing = Storage.Get(ConfigKey(chainId));
        ExecutionEngine.Assert(existing != null, "chain not registered");
        Storage.Put(ConfigKey(chainId), configBytes!);
        OnChainRegistered(chainId, configBytes!);
    }

    /// <summary>
    /// Post-lock version of <see cref="PauseChain"/> / <see cref="ResumeChain"/> that routes
    /// through GovernanceController.
    /// </summary>
    public static void SetChainActiveViaProposal(uint chainId, bool active, ulong proposalId)
    {
        ExecutionEngine.Assert(IsGovernanceLocked(), "governance not locked");
        var gov = GetGovernanceController();
        ExecutionEngine.Assert(Runtime.CheckWitness(gov), "not authorized");

        var isApproved = (bool)Contract.Call(gov, "isApprovedAndTimelocked", CallFlags.ReadOnly, proposalId);
        ExecutionEngine.Assert(isApproved, "proposal not approved + timelocked");

        var expectedAction = BuildSetChainActiveAction(chainId, active);
        var matches = (bool)Contract.Call(gov, "matchesProposalPayload", CallFlags.ReadOnly, proposalId, expectedAction);
        ExecutionEngine.Assert(matches, "proposal payload mismatch");

        var raw = Storage.Get(ConfigKey(chainId));
        ExecutionEngine.Assert(raw != null, "chain not registered");
        var config = (byte[])raw!;
        config[OffsetActive] = active ? (byte)1 : (byte)0;
        Storage.Put(ConfigKey(chainId), config);
        OnChainStatusChanged(chainId, active);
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

    /// <summary>Canonical action encoding for RevertBatch governance proposal.</summary>
    [Safe]
    public static byte[] BuildRevertBatchAction(uint chainId, ulong batchNumber)
    {
        var tag = ActionTagRevertBatch;
        var buf = new byte[tag.Length + 4 + 8];
        var pos = 0;
        for (var i = 0; i < tag.Length; i++) buf[pos++] = tag[i];
        WriteUInt32(buf, pos, chainId); pos += 4;
        WriteUInt64(buf, pos, batchNumber);
        return buf;
    }

    /// <summary>Canonical action encoding for UpdateChain governance proposal.</summary>
    [Safe]
    public static byte[] BuildUpdateChainAction(byte[] configBytes)
    {
        var tag = ActionTagUpdateChain;
        var buf = new byte[tag.Length + configBytes.Length];
        var pos = 0;
        for (var i = 0; i < tag.Length; i++) buf[pos++] = tag[i];
        for (var i = 0; i < configBytes.Length; i++) buf[pos++] = configBytes[i];
        return buf;
    }

    /// <summary>Canonical action encoding for SetChainActive governance proposal.</summary>
    [Safe]
    public static byte[] BuildSetChainActiveAction(uint chainId, bool active)
    {
        var tag = ActionTagSetChainActive;
        var buf = new byte[tag.Length + 4 + 1];
        var pos = 0;
        for (var i = 0; i < tag.Length; i++) buf[pos++] = tag[i];
        WriteUInt32(buf, pos, chainId); pos += 4;
        buf[pos] = active ? (byte)1 : (byte)0;
        return buf;
    }

    /// <summary>Internal revert logic shared by RevertBatch and RevertBatchViaProposal.</summary>
    private static void RevertBatchInternal(uint chainId, ulong batchNumber)
    {
        var statusKey = BatchStatusKey(chainId, batchNumber);
        var currentStatus = Storage.Get(statusKey);
        ExecutionEngine.Assert(currentStatus != null, "batch not found");

        var latestFinalized = GetLatestFinalizedBatchNumber(chainId);
        if (batchNumber == latestFinalized)
        {
            ExecutionEngine.Assert(currentStatus![0] == StatusFinalized, "batch not finalized");
            ExecutionEngine.Assert(Storage.Get(BatchCommitmentKey(chainId, batchNumber + 1)) == null,
                "revert newer pending batch first");
            ExecutionEngine.Assert(batchNumber > GetGatewayFinalizedThrough(chainId),
                "batch already published by gateway");

            var rawCommitment = Storage.Get(BatchCommitmentKey(chainId, batchNumber));
            ExecutionEngine.Assert(rawCommitment != null, "missing commitment");
            var preStateRoot = (UInt256)ReadBytes((byte[])rawCommitment!, OffsetPreStateRoot, 32);

            Storage.Put(statusKey, new byte[] { StatusReverted });
            Storage.Delete(BatchCommitmentKey(chainId, batchNumber));
            Storage.Delete(GatewayFinalizedRecordKey(chainId, batchNumber));
            Storage.Delete(BatchDAKey(chainId, batchNumber));
            RestoreForcedHead(chainId, batchNumber);
            Storage.Put(CanonicalRootKey(chainId), preStateRoot);
            Storage.Put(LatestBatchKey(chainId), (BigInteger)(batchNumber - 1));
        }
        else if (batchNumber == latestFinalized + 1)
        {
            ExecutionEngine.Assert(currentStatus![0] == StatusPending, "batch not pending");
            Storage.Put(statusKey, new byte[] { StatusReverted });
            Storage.Delete(BatchCommitmentKey(chainId, batchNumber));
            Storage.Delete(BatchDAKey(chainId, batchNumber));
            RestoreForcedHead(chainId, batchNumber);
        }
        else
        {
            ExecutionEngine.Assert(false, "only the pending or latest finalized batch can be reverted");
        }
    }

    /// <summary>
    /// Rewind the forced-inclusion queue head by the count the reverted batch consumed,
    /// returning those transactions to the pending queue (doc.md §15 anti-censorship).
    /// </summary>
    private static void RestoreForcedHead(uint chainId, ulong batchNumber)
    {
        var countKey = BatchForcedCountKey(chainId, batchNumber);
        var raw = Storage.Get(countKey);
        Storage.Delete(countKey);
        if (raw == null) return;
        var consumed = (ulong)(BigInteger)raw;
        if (consumed == 0) return;
        var head = GetForcedHead(chainId);
        ExecutionEngine.Assert(head >= consumed, "forced head rewind underflow");
        var restoredHead = head - consumed;
        for (var nonce = restoredHead; nonce < head; nonce++)
            Storage.Delete(ForcedConsumedKey(chainId, nonce));
        Storage.Put(ForcedHeadKey(chainId), (BigInteger)restoredHead);
    }

    /// <summary>
    /// One-time, irreversible production lock (doc.md §3.2 <c>lockGovernance</c>). Requires the
    /// GovernanceController and SharedBridge to be wired first. After the lock the bootstrap
    /// owner can no longer transfer ownership or revert batches directly — batch reverts must be
    /// relayed through the GovernanceController, and <see cref="SetOwner"/> refuses.
    /// </summary>
    public static void LockGovernance()
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(GetGovernanceController() != UInt160.Zero, "governance controller not configured");
        ExecutionEngine.Assert(GetSharedBridge() != UInt160.Zero, "shared bridge not configured");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance already locked");

        Storage.Put(new byte[] { PrefixGovernanceLocked }, new byte[] { 1 });
        OnGovernanceLocked();
    }

    /// <summary>True once <see cref="LockGovernance"/> has succeeded (irreversible).</summary>
    [Safe]
    public static bool IsGovernanceLocked()
    {
        return Storage.Get(new byte[] { PrefixGovernanceLocked }) != null;
    }

    // =========================================================================
    // Pillar 1.5: Neo Gateway global-root publish (doc.md §4)
    // =========================================================================

    /// <summary>
    /// Atomically validate finalized Gateway constituents, verify the aggregation proof via
    /// ZkVerifier, store the epoch global root, advance per-chain watermarks, and publish
    /// message roots to SharedBridge in the same NeoVM transaction.
    /// </summary>
    /// <remarks>
    /// See doc.md §4 (Neo Gateway). ABI matches historical
    /// <c>SettlementManager.publishGatewayGlobalRoot</c> so
    /// <c>ProofBoundRpcGlobalRootPublisher</c> can retarget RollupHub without a wire change.
    /// Proof-input domain binds <see cref="Runtime.ExecutingScriptHash"/> (this RollupHub).
    /// </remarks>
    public static bool PublishGatewayGlobalRoot(
        ulong batchEpoch,
        byte[] constituentReferences,
        UInt256 globalRoot,
        UInt256 constituentCommitmentsRoot,
        uint constituentCount,
        byte aggregationBackendId,
        byte proofSystem,
        UInt256 verificationKeyId,
        UInt256 replayDomain,
        byte[] aggregatedProof)
    {
        ExecutionEngine.Assert(constituentReferences != null, "constituent references required");
        var references = constituentReferences!;
        ExecutionEngine.Assert(constituentCount > 0 && constituentCount <= MaxGatewayConstituents,
            "constituent count must be 1..4096");
        ExecutionEngine.Assert(references.Length == (int)constituentCount * 12,
            "constituent reference length mismatch");
        ExecutionEngine.Assert(!constituentCommitmentsRoot.Equals(UInt256.Zero),
            "constituent root must be non-zero");
        ExecutionEngine.Assert(IsProductionAggregationBackend(aggregationBackendId),
            "pass-through/reserved aggregation backend is not publishable");
        ExecutionEngine.Assert(proofSystem >= 1 && proofSystem <= 4, "proofSystem must be 1..4");
        ExecutionEngine.Assert(!verificationKeyId.Equals(UInt256.Zero),
            "verification key id must be non-zero");
        ExecutionEngine.Assert(!replayDomain.Equals(UInt256.Zero), "replay domain must be non-zero");
        ExecutionEngine.Assert(aggregatedProof != null && aggregatedProof.Length > 0,
            "aggregated proof required");
        ExecutionEngine.Assert(aggregatedProof!.Length <= MaxAggregatedProofBytes,
            "aggregated proof too large");

        var sharedBridge = GetSharedBridge();
        ExecutionEngine.Assert(sharedBridge.IsValid && !sharedBridge.IsZero,
            "shared bridge not wired");

        var commitmentFrontier = CreateGatewayFrontier();
        var messageFrontier = CreateGatewayFrontier();
        uint previousChainId = 0;
        ulong previousBatchNumber = 0;
        for (uint index = 0; index < constituentCount; index++)
        {
            var offset = (int)index * 12;
            var chainId = ReadUInt32(references, offset);
            var batchNumber = ReadUInt64(references, offset + 4);
            ExecutionEngine.Assert(chainId > 0, "Gateway chainId 0 is reserved for L1");
            if (index > 0)
            {
                ExecutionEngine.Assert(
                    chainId > previousChainId
                    || (chainId == previousChainId && batchNumber > previousBatchNumber),
                    "Gateway constituent references must be strictly ordered");
            }
            previousChainId = chainId;
            previousBatchNumber = batchNumber;

            ExecutionEngine.Assert(GetBatchStatus(chainId, batchNumber) == StatusFinalized,
                "Gateway constituent is not finalized");
            ExecutionEngine.Assert(IsGatewayEnabled(chainId), "Gateway disabled for constituent chain");
            ExecutionEngine.Assert(batchNumber > GetGatewayFinalizedThrough(chainId),
                "Gateway constituent was already published");

            var recordRaw = Storage.Get(GatewayFinalizedRecordKey(chainId, batchNumber));
            ExecutionEngine.Assert(recordRaw != null, "Gateway finalized record missing");
            var record = (byte[])recordRaw!;
            ExecutionEngine.Assert(record.Length == 64, "Gateway finalized record corrupt");
            var commitmentLeaf = new byte[32];
            var messageLeaf = new byte[32];
            for (var byteIndex = 0; byteIndex < 32; byteIndex++)
            {
                commitmentLeaf[byteIndex] = record[byteIndex];
                messageLeaf[byteIndex] = record[32 + byteIndex];
            }
            PushGatewayLeaf(commitmentFrontier, commitmentLeaf, index);
            PushGatewayLeaf(messageFrontier, messageLeaf, index);
        }

        var rebuiltCommitmentRoot = FinalizeGatewayFrontier(commitmentFrontier, duplicateOdd: true);
        var rebuiltGlobalRoot = FinalizeGatewayFrontier(messageFrontier, duplicateOdd: false);
        ExecutionEngine.Assert(constituentCommitmentsRoot.Equals((UInt256)rebuiltCommitmentRoot),
            "Gateway constituent commitment root mismatch");
        ExecutionEngine.Assert(globalRoot.Equals((UInt256)rebuiltGlobalRoot),
            "Gateway global message root mismatch");

        var proofInputHash = BuildGlobalRootProofInputHash(
            batchEpoch,
            globalRoot,
            constituentCommitmentsRoot,
            constituentCount,
            aggregationBackendId,
            proofSystem,
            verificationKeyId,
            replayDomain);

        var rootKey = GlobalRootKey(batchEpoch);
        var existingRoot = Storage.Get(rootKey);
        if (existingRoot != null)
        {
            var existingInput = Storage.Get(GlobalRootProofInputKey(batchEpoch));
            ExecutionEngine.Assert(
                ((UInt256)existingRoot).Equals(globalRoot)
                && existingInput != null
                && ((UInt256)existingInput).Equals(proofInputHash),
                "epoch already bound to a different global root statement");
            return false;
        }

        var verifierReg = GetVerifierRegistry();
        ExecutionEngine.Assert(verifierReg.IsValid && !verifierReg.IsZero,
            "verifier registry not configured");
        var verified = (bool)Contract.Call(
            verifierReg,
            "verifyZkProof",
            CallFlags.All,
            (BigInteger)proofSystem,
            (byte[])verificationKeyId,
            (byte[])proofInputHash,
            aggregatedProof);
        ExecutionEngine.Assert(verified, "gateway aggregate proof rejected");

        Storage.Put(rootKey, (byte[])globalRoot);
        Storage.Put(GlobalRootProofInputKey(batchEpoch), (byte[])proofInputHash);
        OnGlobalRootPublished(batchEpoch, globalRoot);
        OnGlobalRootProofAccepted(batchEpoch, constituentCommitmentsRoot, proofInputHash);

        for (uint index = 0; index < constituentCount; index++)
        {
            var offset = (int)index * 12;
            var chainId = ReadUInt32(references, offset);
            var batchNumber = ReadUInt64(references, offset + 4);
            if (batchNumber > GetGatewayFinalizedThrough(chainId))
                Storage.Put(GatewayFinalizedThroughKey(chainId), (BigInteger)batchNumber);

            var commitmentRaw = Storage.Get(BatchCommitmentKey(chainId, batchNumber));
            ExecutionEngine.Assert(commitmentRaw != null, "missing commitment");
            var commitment = (byte[])commitmentRaw!;
            var l2ToL1 = (UInt256)ReadBytes(commitment, OffsetL2ToL1MessageRoot, 32);
            var l2ToL2 = (UInt256)ReadBytes(commitment, OffsetL2ToL2MessageRoot, 32);
            Contract.Call(
                sharedBridge,
                "publishMessageRoots",
                CallFlags.All,
                chainId,
                batchNumber,
                l2ToL1,
                l2ToL2);
        }

        return true;
    }

    /// <summary>
    /// Highest Gateway-published batch for <paramref name="chainId"/>; published history is
    /// non-revertible.
    /// </summary>
    /// <remarks>See doc.md §4 (Neo Gateway).</remarks>
    [Safe]
    public static ulong GetGatewayFinalizedThrough(uint chainId)
    {
        var raw = Storage.Get(GatewayFinalizedThroughKey(chainId));
        return raw == null ? 0UL : (ulong)(BigInteger)raw;
    }

    /// <summary>Global aggregated message root for a Gateway epoch, or zero if unpublished.</summary>
    /// <remarks>See doc.md §4 (Neo Gateway).</remarks>
    [Safe]
    public static UInt256 GetGlobalRoot(ulong batchEpoch)
    {
        var raw = Storage.Get(GlobalRootKey(batchEpoch));
        return raw == null ? UInt256.Zero : (UInt256)raw;
    }

    /// <summary>Accepted canonical proof-input hash for an epoch, or zero when unpublished.</summary>
    /// <remarks>See doc.md §4 (Neo Gateway).</remarks>
    [Safe]
    public static UInt256 GetGlobalRootProofInputHash(ulong batchEpoch)
    {
        var raw = Storage.Get(GlobalRootProofInputKey(batchEpoch));
        return raw == null ? UInt256.Zero : (UInt256)raw;
    }

    /// <summary>Configured SharedBridge, or zero before wiring.</summary>
    [Safe]
    public static UInt160 GetSharedBridge()
    {
        var raw = Storage.Get(new byte[] { PrefixSharedBridge });
        return raw == null ? UInt160.Zero : (UInt160)raw;
    }

    /// <summary>Wire SharedBridge for Gateway <c>PublishMessageRoots</c> fan-out.</summary>
    /// <remarks>See doc.md §4 and §11.</remarks>
    public static void SetSharedBridge(UInt160 sharedBridge)
    {
        // Post-lock only the GovernanceController can rotate the bridge (a relayed proposal):
        // SharedBridge receives the per-epoch message-root fan-out, so leaving it
        // owner-changeable would let the bootstrap owner redirect custody after the lock.
        if (IsGovernanceLocked())
            ExecutionEngine.Assert(Runtime.CheckWitness(GetGovernanceController()), "not authorized");
        else
            ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(sharedBridge.IsValid && !sharedBridge.IsZero, "invalid shared bridge");
        Storage.Put(new byte[] { PrefixSharedBridge }, sharedBridge);
    }

    /// <summary>
    /// Canonical Hash256 public input for Gateway terminal verification. Domain binder is this
    /// RollupHub's <see cref="Runtime.ExecutingScriptHash"/> (not SharedBridge).
    /// </summary>
    /// <remarks>See doc.md §4. Layout matches historical MessageRouter <c>NEO4GWR2</c> preimage.</remarks>
    [Safe]
    public static UInt256 BuildGlobalRootProofInputHash(
        ulong batchEpoch,
        UInt256 globalRoot,
        UInt256 constituentCommitmentsRoot,
        uint constituentCount,
        byte aggregationBackendId,
        byte proofSystem,
        UInt256 verificationKeyId,
        UInt256 replayDomain)
    {
        var buffer = new byte[170];
        var tag = GlobalRootProofDomainTag;
        for (var i = 0; i < tag.Length; i++) buffer[i] = tag[i];
        var hub = (byte[])Runtime.ExecutingScriptHash;
        for (var i = 0; i < 20; i++) buffer[8 + i] = hub[i];
        CopyUInt256(buffer, 28, replayDomain);
        WriteUInt64(buffer, 60, batchEpoch);
        CopyUInt256(buffer, 68, globalRoot);
        CopyUInt256(buffer, 100, constituentCommitmentsRoot);
        WriteUInt32(buffer, 132, constituentCount);
        buffer[136] = aggregationBackendId;
        buffer[137] = proofSystem;
        CopyUInt256(buffer, 138, verificationKeyId);
        var first = CryptoLib.Sha256((ByteString)buffer);
        return (UInt256)(byte[])CryptoLib.Sha256(first);
    }

    private static void RecordGatewayFinalizedBatch(uint chainId, ulong batchNumber, byte[] commitment)
    {
        var first = CryptoLib.Sha256((ByteString)commitment);
        var commitmentHash = (byte[])CryptoLib.Sha256(first);
        var record = new byte[64];
        for (var index = 0; index < 32; index++)
        {
            record[index] = commitmentHash[index];
            record[32 + index] = commitment[OffsetL2ToL2MessageRoot + index];
        }
        Storage.Put(GatewayFinalizedRecordKey(chainId, batchNumber), record);
    }

    private static bool IsGatewayEnabled(uint chainId)
    {
        var raw = Storage.Get(ConfigKey(chainId));
        ExecutionEngine.Assert(raw != null, "chain not registered");
        var config = (byte[])raw!;
        return config[OffsetGatewayEnabled] != 0;
    }

    private static bool IsProductionAggregationBackend(byte aggregationBackendId)
    {
        return aggregationBackendId != 0
            && aggregationBackendId != PassThroughRoundBackend
            && aggregationBackendId != PassThroughAggregateBackend;
    }

    private static byte[][] CreateGatewayFrontier()
    {
        var frontier = new byte[MaxGatewayProofDepth + 1][];
        for (var level = 0; level < frontier.Length; level++)
            frontier[level] = new byte[0];
        return frontier;
    }

    private static void PushGatewayLeaf(byte[][] frontier, byte[] leaf, uint leafIndex)
    {
        ExecutionEngine.Assert(leaf.Length == 32, "Gateway leaf must be 32 bytes");
        var current = leaf;
        var index = leafIndex;
        var level = 0;
        while ((index & 1U) == 1U)
        {
            ExecutionEngine.Assert(level < frontier.Length, "Gateway frontier overflow");
            ExecutionEngine.Assert(frontier[level].Length == 32,
                "Gateway frontier is incomplete");
            current = HashGatewayPair(frontier[level], current);
            frontier[level] = new byte[0];
            index >>= 1;
            level++;
        }
        ExecutionEngine.Assert(level < frontier.Length, "Gateway frontier overflow");
        frontier[level] = current;
    }

    private static byte[] FinalizeGatewayFrontier(byte[][] frontier, bool duplicateOdd)
    {
        var root = new byte[0];
        var rootLevel = 0;
        for (var level = 0; level < frontier.Length; level++)
        {
            var left = frontier[level];
            if (left.Length == 0) continue;
            ExecutionEngine.Assert(left.Length == 32, "Gateway frontier is corrupt");
            if (root.Length == 0)
            {
                root = left;
                rootLevel = level;
                continue;
            }
            if (duplicateOdd)
            {
                while (rootLevel < level)
                {
                    root = HashGatewayPair(root, root);
                    rootLevel++;
                }
            }
            root = HashGatewayPair(left, root);
            rootLevel = level + 1;
        }
        ExecutionEngine.Assert(root.Length == 32, "Gateway frontier is empty");
        return root;
    }

    private static byte[] HashGatewayPair(byte[] left, byte[] right)
    {
        ExecutionEngine.Assert(left.Length == 32 && right.Length == 32,
            "Gateway node must be 32 bytes");
        var combined = new byte[64];
        for (var index = 0; index < 32; index++)
        {
            combined[index] = left[index];
            combined[32 + index] = right[index];
        }
        var first = CryptoLib.Sha256((ByteString)combined);
        return (byte[])CryptoLib.Sha256(first);
    }

    private static byte[] GatewayFinalizedRecordKey(uint chainId, ulong batchNumber) =>
        Append4And8(PrefixGatewayFinalizedRecord, chainId, batchNumber);

    private static byte[] GatewayFinalizedThroughKey(uint chainId) =>
        Append4(PrefixGatewayFinalizedThrough, chainId);

    private static byte[] GlobalRootKey(ulong batchEpoch)
    {
        var k = new byte[1 + 8];
        k[0] = PrefixGlobalRoot;
        WriteUInt64(k, 1, batchEpoch);
        return k;
    }

    private static byte[] GlobalRootProofInputKey(ulong batchEpoch)
    {
        var key = GlobalRootKey(batchEpoch);
        key[0] = PrefixGlobalRootProofInput;
        return key;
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

    /// <summary>
    /// Rebuild the V1 or V2 public-input preimage from a commitment and its non-header fields.
    /// V2 appends the queue binding derived exclusively from this contract's storage.
    /// </summary>
    private static UInt256 ComputePublicInputHash(
        byte[] commitment, byte[] l1MsgHash, byte[] ctxHash, uint forcedInclusionCount,
        bool bindForcedQueue, uint chainId)
    {
        var buf = new byte[bindForcedQueue ? 384 : 352];
        for (var i = 0; i < 252; i++) buf[i] = commitment[i];
        for (var i = 0; i < 32; i++) buf[252 + i] = l1MsgHash[i];
        for (var i = 0; i < 32; i++) buf[284 + i] = commitment[252 + i];
        for (var i = 0; i < 32; i++) buf[316 + i] = ctxHash[i];
        WriteUInt32(buf, 348, forcedInclusionCount);
        if (bindForcedQueue)
        {
            var binding = ComputeForcedQueueBinding(
                chainId, forcedInclusionCount == 0 ? 0 : GetForcedHead(chainId), forcedInclusionCount);
            var bindingBytes = (byte[])binding;
            for (var i = 0; i < 32; i++) buf[352 + i] = bindingBytes[i];
        }
        var inner = CryptoLib.Sha256((ByteString)buf);
        return (UInt256)CryptoLib.Sha256(inner);
    }

    /// <summary>
    /// Bind a batch to exactly the stored queue range it claims to consume. Empty batches do not
    /// consume a range, so their canonical preimage uses startNonce=0 and count=0.
    /// </summary>
    [Safe]
    public static UInt256 ComputeForcedQueueBinding(uint chainId, ulong startNonce, uint count)
    {
        ExecutionEngine.Assert(count <= 256, "too many forced transactions");
        ExecutionEngine.Assert(count != 0 || startNonce == 0, "empty queue binding must start at zero");
        var tail = GetForcedTail(chainId);
        ExecutionEngine.Assert(startNonce <= tail && count <= tail - startNonce,
            "forced transaction queue underflow");
        // 23B domain + chainId(4) + startNonce(8) + count(4) + count × (nonce(8) + txHash(32)).
        var buf = new byte[39 + 40 * (int)count];
        buf[0] = (byte)'n'; buf[1] = (byte)'e'; buf[2] = (byte)'o'; buf[3] = (byte)'-';
        buf[4] = (byte)'n'; buf[5] = (byte)'4'; buf[6] = (byte)'/';
        buf[7] = (byte)'f'; buf[8] = (byte)'o'; buf[9] = (byte)'r'; buf[10] = (byte)'c';
        buf[11] = (byte)'e'; buf[12] = (byte)'d'; buf[13] = (byte)'-'; buf[14] = (byte)'q';
        buf[15] = (byte)'u'; buf[16] = (byte)'e'; buf[17] = (byte)'u'; buf[18] = (byte)'e';
        buf[19] = (byte)'/'; buf[20] = (byte)'v'; buf[21] = (byte)'1'; buf[22] = 0;
        WriteUInt32(buf, 23, chainId);
        WriteUInt64(buf, 27, startNonce);
        WriteUInt32(buf, 35, count);
        var pos = 39;
        for (uint index = 0; index < count; index++)
        {
            var nonce = startNonce + index;
            var raw = Storage.Get(ForcedTxKey(chainId, nonce));
            ExecutionEngine.Assert(raw != null, "forced queue entry not found");
            var entry = (byte[])raw!;
            // The queue identity needs only nonce and txHash; do not reconstruct large bodies.
            ValidateForcedEntryHeader(entry);
            WriteUInt64(buf, pos, nonce);
            var txHash = (byte[])ReadUInt256(entry, 20);
            for (var i = 0; i < 32; i++) buf[pos + 8 + i] = txHash[i];
            pos += 40;
        }
        var inner = CryptoLib.Sha256((ByteString)buf);
        return (UInt256)CryptoLib.Sha256(inner);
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
                governance, "isChainPaused", CallFlags.All, chainId);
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

    private static UInt256 GetFinalizedL2ToL1MessageRoot(uint chainId, ulong batchNumber)
    {
        if (GetBatchStatus(chainId, batchNumber) != StatusFinalized) return UInt256.Zero;
        var raw = Storage.Get(BatchCommitmentKey(chainId, batchNumber));
        if (raw == null) return UInt256.Zero;
        var commitment = (byte[])raw;
        return (UInt256)ReadBytes(commitment, OffsetL2ToL1MessageRoot, 32);
    }

    /// <summary>Verify a canonical L2→L1 message hash against a finalized batch's message root.</summary>
    /// <remarks>See doc.md §10.2. The proof is bound to the named batch and leaf position.</remarks>
    [Safe]
    public static bool VerifyL2ToL1MessageWithProof(
        uint chainId,
        ulong batchNumber,
        UInt256 messageHash,
        byte[][] siblings,
        ulong leafIndex)
    {
        var storedRoot = GetFinalizedL2ToL1MessageRoot(chainId, batchNumber);
        if (storedRoot == UInt256.Zero) return false;
        return VerifyMerkleProof(messageHash, storedRoot, siblings, leafIndex);
    }

    private static UInt256 GetFinalizedWithdrawalRoot(uint chainId, ulong batchNumber)
    {
        if (GetBatchStatus(chainId, batchNumber) != StatusFinalized) return UInt256.Zero;
        var raw = Storage.Get(BatchCommitmentKey(chainId, batchNumber));
        if (raw == null) return UInt256.Zero;
        var c = (byte[])raw;
        return (UInt256)ReadBytes(c, OffsetWithdrawalRoot, 32);
    }

    /// <summary>
    /// Fast-path single-leaf withdrawal check. Returns true only if <paramref name="leafHash"/>
    /// equals the withdrawal root of the latest finalized batch — which is only valid when the
    /// batch contains exactly one withdrawal (the leaf is the root in a single-entry Merkle tree).
    /// For batches with multiple withdrawals, callers MUST use
    /// <see cref="VerifyWithdrawalLeafWithProof"/> which performs correct Merkle inclusion.
    /// </summary>
    /// <remarks>See doc.md §15.3. SharedBridge.FinalizeWithdrawal uses this path for
    /// single-withdrawal batches only; all other callers should use the proof variant.</remarks>
    [Safe]
    public static bool VerifyWithdrawalLeaf(uint chainId, UInt256 leafHash)
    {
        var latest = GetLatestFinalizedBatchNumber(chainId);
        return VerifyWithdrawalLeafAt(chainId, (ulong)latest, leafHash);
    }

    /// <summary>
    /// Fast-path single-leaf withdrawal check for a specific batch. Returns true only if
    /// <paramref name="leafHash"/> equals the batch's withdrawalRoot — valid only when the batch
    /// contains exactly one withdrawal (leaf equals root in a one-entry Merkle tree).
    /// For batches with multiple withdrawals, use <see cref="VerifyWithdrawalLeafWithProof"/>.
    /// </summary>
    [Safe]
    public static bool VerifyWithdrawalLeafAt(uint chainId, ulong batchNumber, UInt256 leafHash)
    {
        var root = GetFinalizedWithdrawalRoot(chainId, batchNumber);
        if (root == UInt256.Zero) return false;
        return root.Equals(leafHash);
    }

    [Safe]
    public static bool VerifyWithdrawalLeafWithProof(
        uint chainId,
        ulong batchNumber,
        UInt256 leafHash,
        byte[][] siblings,
        ulong leafIndex)
    {
        var storedRoot = GetFinalizedWithdrawalRoot(chainId, batchNumber);
        if (storedRoot == UInt256.Zero) return false;

        ExecutionEngine.Assert(siblings != null, "siblings required");
        var proofSiblings = siblings!;
        ExecutionEngine.Assert(proofSiblings.Length <= 64, "proof too deep");

        var current = (byte[])leafHash;
        var index = leafIndex;
        for (var i = 0; i < proofSiblings.Length; i++)
        {
            var sibling = proofSiblings[i];
            ExecutionEngine.Assert(sibling.Length == 32, "sibling must be 32 bytes");
            var combined = new byte[64];
            if ((index & 1UL) == 0UL)
            {
                for (var j = 0; j < 32; j++) combined[j] = current[j];
                for (var j = 0; j < 32; j++) combined[32 + j] = sibling[j];
            }
            else
            {
                for (var j = 0; j < 32; j++) combined[j] = sibling[j];
                for (var j = 0; j < 32; j++) combined[32 + j] = current[j];
            }
            var h1 = CryptoLib.Sha256((ByteString)combined);
            current = (byte[])CryptoLib.Sha256(h1);
            index = index >> 1;
        }

        // V5 position binding: after consuming one bit per sibling, no higher bits may remain
        // (rejects leafIndex relabelled by +2^depth, which walks the same fold directions).
        if (index != 0UL) return false;

        return storedRoot.Equals((UInt256)current);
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
        var res = new byte[length];
        for (var i = 0; i < length; i++) res[i] = data[offset + i];
        return res;
    }

    private static UInt256 ReadUInt256(byte[] data, int offset)
    {
        return (UInt256)ReadBytes(data, offset, 32);
    }
}
