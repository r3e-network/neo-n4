using System;
using System.Numerics;
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;

namespace NeoHub.RollupHub;

public partial class RollupHubContract
{
    private const byte PrefixConsumedFinalizeBatch = 0x55;

    private static readonly byte[] ActionTagFinalizeBatch = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'r', (byte)'o', (byte)'l', (byte)'l', (byte)'u', (byte)'p', (byte)':',
        (byte)'f', (byte)'i', (byte)'n', (byte)'a', (byte)'l', (byte)'i', (byte)'z', (byte)'e',
        (byte)'B', (byte)'a', (byte)'t', (byte)'c', (byte)'h'
    };

    // =========================================================================
    // Pillar 1.4: Zero-Hop High-Performance Batch Settlement
    // =========================================================================

    public static void SubmitAndFinalizeBatch(
        byte[] commitmentBytes,
        byte[] l1MessageHash,
        byte[] blockContextHash,
        uint forcedInclusionCount)
    {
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
        ExecutionEngine.Assert(commitmentBytes != null && commitmentBytes.Length >= HeaderMinLength, "commitment header too short");
        var bytes = commitmentBytes!;
        var chainId = ReadUInt32(bytes, OffsetChainId);
        var batchNumber = ReadUInt64(bytes, OffsetBatchNumber);
        var proofType = bytes[OffsetProofType];

        // Neutralize permissionless SubmitBatch front-running DoS on verified-proof chains (ZK/Multisig):
        if ((proofType == ProofTypeZk || proofType == ProofTypeMultisig)
            && GetBatchStatus(chainId, batchNumber) == StatusPending
            && batchNumber == GetLatestFinalizedBatchNumber(chainId) + 1)
        {
            var existingRaw = Storage.Get(BatchCommitmentKey(chainId, batchNumber));
            if (existingRaw != null && BytesEqual(bytes, (byte[])existingRaw!))
            {
                ExecutionEngine.Assert(IsActive(chainId), "chain inactive");
                AssertChainNotPaused(chainId);
                FinalizeBatchInternal(
                    chainId,
                    batchNumber,
                    (UInt256)ReadBytes(bytes, OffsetPostStateRoot, 32),
                    bytes);
                return;
            }
        }

        SubmitBatchCore(
            bytes,
            l1MessageHash,
            blockContextHash,
            chainId,
            batchNumber,
            proofType,
            forcedInclusionCount,
            bindForcedQueue);
        FinalizeBatchInternal(
            chainId, batchNumber, (UInt256)ReadBytes(bytes, OffsetPostStateRoot, 32), bytes);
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
        ExecutionEngine.Assert(commitmentBytes != null && commitmentBytes.Length >= HeaderMinLength, "commitment header too short");
        var bytes = commitmentBytes!;
        var proofLen = (int)ReadUInt32(bytes, OffsetProofLen);
        ExecutionEngine.Assert(proofLen >= 0 && bytes.Length <= ushort.MaxValue && bytes.Length == OffsetProofBytes + proofLen,
            "commitment length mismatch");
        ExecutionEngine.Assert(l1MessageHash != null && l1MessageHash.Length == 32, "l1MessageHash must be 32 bytes");
        ExecutionEngine.Assert(blockContextHash != null && blockContextHash.Length == 32, "blockContextHash must be 32 bytes");
        var l1MsgHash = l1MessageHash!;
        var ctxHash = blockContextHash!;
        var firstBlock = ReadUInt64(bytes, OffsetFirstBlock);
        var lastBlock = ReadUInt64(bytes, OffsetLastBlock);
        ExecutionEngine.Assert(lastBlock >= firstBlock, "lastBlock must be >= firstBlock");

        var configRaw = Storage.Get(ConfigKey(chainId));
        var genesisRaw = Storage.Get(GenesisRootKey(chainId));
        ExecutionEngine.Assert(configRaw != null && genesisRaw != null, "chain inactive");
        var config = (byte[])configRaw!;
        ExecutionEngine.Assert(config[OffsetActive] == 1, "chain inactive");
        AssertChainNotPaused(chainId);
        ExecutionEngine.Assert(proofType != ProofTypeOptimistic,
            "optimistic batches require a wired challenge window");

        var latestFinalized = GetLatestFinalizedBatchNumber(chainId);
        ExecutionEngine.Assert(batchNumber == latestFinalized + 1, "batch out of sequence");
        var existingStatus = GetBatchStatus(chainId, batchNumber);
        ExecutionEngine.Assert(existingStatus == StatusUnknown || existingStatus == StatusReverted, "batch already submitted");

        if (latestFinalized > 0)
        {
            var prevRaw = Storage.Get(BatchCommitmentKey(chainId, latestFinalized));
            if (prevRaw != null)
            {
                var prevLastBlock = ReadUInt64((byte[])prevRaw!, OffsetLastBlock);
                ExecutionEngine.Assert(firstBlock > prevLastBlock,
                    "batch firstBlock must advance past previous lastBlock");
            }
        }

        var preStateRoot = (UInt256)ReadBytes(bytes, OffsetPreStateRoot, 32);
        var canonicalPre = GetCanonicalStateRoot(chainId);
        ExecutionEngine.Assert(preStateRoot.Equals(canonicalPre), "pre-state root mismatch");

        var securityLevel = config[OffsetSecurityLevel];
        var daMode = config[OffsetDAMode];
        AssertSecurityConfigurationCompatible(securityLevel, daMode);
        ExecutionEngine.Assert(IsProofTypeCompatible(securityLevel, proofType),
            "proof type incompatible with chain's advertised security level");

        var daCommitment = (UInt256)ReadBytes(bytes, OffsetDACommitment, 32);
        var existingDaRaw = Storage.Get(BatchDAKey(chainId, batchNumber));
        if (existingDaRaw != null)
        {
            ExecutionEngine.Assert(!daCommitment.Equals(UInt256.Zero), "DA commitment must be non-zero");
            ExecutionEngine.Assert(((UInt256)existingDaRaw).Equals(daCommitment), "DA commitment mismatch with pre-recorded batch DA");
        }
        else
        {
            RecordBatchDAInternal(chainId, batchNumber, daCommitment);
        }

        var expectedPubInputHash = ComputePublicInputHash(
            bytes, l1MsgHash, ctxHash, forcedInclusionCount, bindForcedQueue, chainId);
        var committedPubInputHash = (UInt256)ReadBytes(bytes, OffsetPublicInputHash, 32);
        ExecutionEngine.Assert(expectedPubInputHash.Equals(committedPubInputHash), "public input hash mismatch");

        var verifierReg = GetVerifierRegistry();
        ExecutionEngine.Assert(verifierReg != UInt160.Zero, "verifier registry not configured");
        var verified = (bool)Contract.Call(verifierReg, "verifyProof", CallFlags.ReadOnly, bytes);
        ExecutionEngine.Assert(verified, "proof verification failed");

        Storage.Put(BatchCommitmentKey(chainId, batchNumber), bytes);

        ConsumeForcedTransactionsInternal(chainId, forcedInclusionCount);
        if (forcedInclusionCount > 0)
            Storage.Put(BatchForcedCountKey(chainId, batchNumber), (BigInteger)forcedInclusionCount);
    }

    public static void FinalizeBatch(uint chainId, ulong batchNumber)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        FinalizeBatchCheckedInternal(chainId, batchNumber);
    }

    private static void FinalizeBatchCheckedInternal(uint chainId, ulong batchNumber)
    {
        ExecutionEngine.Assert(IsActive(chainId), "chain inactive");
        AssertChainNotPaused(chainId);
        var latestFinalized = GetLatestFinalizedBatchNumber(chainId);
        ExecutionEngine.Assert(batchNumber == latestFinalized + 1, "must finalize sequentially");

        var statusKey = BatchStatusKey(chainId, batchNumber);
        var currentStatus = Storage.Get(statusKey);
        ExecutionEngine.Assert(currentStatus != null && currentStatus[0] == StatusPending, "batch not pending");

        var rawCommitment = Storage.Get(BatchCommitmentKey(chainId, batchNumber));
        ExecutionEngine.Assert(rawCommitment != null, "missing commitment");
        var commitment = (byte[])rawCommitment!;
        var postStateRoot = (UInt256)ReadBytes(commitment, OffsetPostStateRoot, 32);

        FinalizeBatchInternal(chainId, batchNumber, postStateRoot, commitment);
    }

    private static void FinalizeBatchInternal(
        uint chainId, ulong batchNumber, UInt256 postStateRoot, byte[] commitmentBytes)
    {
        Storage.Put(BatchStatusKey(chainId, batchNumber), new byte[] { StatusFinalized });
        Storage.Put(LatestBatchKey(chainId), (BigInteger)batchNumber);
        Storage.Put(CanonicalRootKey(chainId), postStateRoot);
        RecordGatewayFinalizedBatch(chainId, batchNumber, commitmentBytes);
        OnBatchFinalized(chainId, batchNumber, postStateRoot);
    }

    public static void RevertBatch(uint chainId, ulong batchNumber)
    {
        if (IsGovernanceLocked())
            ExecutionEngine.Assert(Runtime.CheckWitness(GetGovernanceController()), "not authorized");
        else
            ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");

        RevertBatchInternal(chainId, batchNumber);
        OnBatchReverted(chainId, batchNumber);
    }

    public static void ExecuteGovernanceProposal(byte[] action, ulong proposalId)
    {
        ExecutionEngine.Assert(action != null, "action required");
        var act = action!;
        ExecutionEngine.Assert(IsGovernanceLocked(), "governance not locked");
        var gov = GetGovernanceController();
        ExecutionEngine.Assert(Runtime.CheckWitness(gov), "not authorized");

        var isApproved = (bool)Contract.Call(gov, "isApprovedAndTimelocked", CallFlags.ReadOnly, proposalId);
        ExecutionEngine.Assert(isApproved, "proposal not approved + timelocked");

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

        if (StartsWith(act, ActionTagFinalizeBatch))
        {
            var expectedSize = ActionTagFinalizeBatch.Length + 4 + 8;
            ExecutionEngine.Assert(act.Length == expectedSize, "invalid finalizeBatch action size");
            var chainId = ReadUInt32(act, ActionTagFinalizeBatch.Length);
            var batchNumber = ReadUInt64(act, ActionTagFinalizeBatch.Length + 4);
            AssertActionEquals(act, BuildFinalizeBatchAction(chainId, batchNumber));
            AssertProposalNotConsumed(GovernanceConsumedKey(PrefixConsumedFinalizeBatch, proposalId));
            Storage.Put(GovernanceConsumedKey(PrefixConsumedFinalizeBatch, proposalId), new byte[] { 1 });
            FinalizeBatchCheckedInternal(chainId, batchNumber);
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

        if (StartsWith(act, ActionTagRegisterChain))
        {
            var expectedSize = ActionTagRegisterChain.Length + 4 + ConfigSize + 32;
            ExecutionEngine.Assert(act.Length == expectedSize, "invalid registerChain action size");
            var chainId = ReadUInt32(act, ActionTagRegisterChain.Length);
            var configBytes = ReadBytes(act, ActionTagRegisterChain.Length + 4, ConfigSize);
            var genesisStateRoot = ReadUInt256(act, ActionTagRegisterChain.Length + 4 + ConfigSize);
            AssertActionEquals(act, BuildRegisterChainAction(chainId, configBytes, genesisStateRoot));
            AssertProposalNotConsumed(GovernanceConsumedKey(PrefixConsumedRegisterChain, proposalId));
            Storage.Put(GovernanceConsumedKey(PrefixConsumedRegisterChain, proposalId), new byte[] { 1 });
            RegisterChainInternal(chainId, configBytes, genesisStateRoot);
            return;
        }

        if (StartsWith(act, ActionTagUpdateChain))
        {
            var configBytes = act[ActionTagUpdateChain.Length..];
            ExecutionEngine.Assert(configBytes.Length == ConfigSize, "invalid config size");
            AssertConfigValid(configBytes);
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

        if (StartsWith(act, ActionTagSetSharedBridge))
        {
            ExecutionEngine.Assert(act.Length == ActionTagSetSharedBridge.Length + 20, "invalid setSharedBridge action size");
            var bridge = (UInt160)ReadBytes(act, ActionTagSetSharedBridge.Length, 20);
            AssertActionEquals(act, BuildSetSharedBridgeAction(bridge));
            AssertProposalNotConsumed(GovernanceConsumedKey(PrefixConsumedSetSharedBridge, proposalId));
            Storage.Put(GovernanceConsumedKey(PrefixConsumedSetSharedBridge, proposalId), new byte[] { 1 });
            ExecutionEngine.Assert(bridge.IsValid && !bridge.IsZero, "invalid shared bridge");
            Storage.Put(new byte[] { PrefixSharedBridge }, bridge);
            OnSharedBridgeChanged(bridge);
            return;
        }

        if (StartsWith(act, ActionTagSetGovernanceController))
        {
            ExecutionEngine.Assert(act.Length == ActionTagSetGovernanceController.Length + 20, "invalid setGovernanceController action size");
            var controller = (UInt160)ReadBytes(act, ActionTagSetGovernanceController.Length, 20);
            AssertActionEquals(act, BuildSetGovernanceControllerAction(controller));
            AssertProposalNotConsumed(GovernanceConsumedKey(PrefixConsumedSetGovernanceController, proposalId));
            Storage.Put(GovernanceConsumedKey(PrefixConsumedSetGovernanceController, proposalId), new byte[] { 1 });
            ExecutionEngine.Assert(controller.IsValid && !controller.IsZero, "invalid governance controller");
            Storage.Put(new byte[] { PrefixGovernanceController }, controller);
            OnGovernanceControllerChanged(controller);
            return;
        }

        if (StartsWith(act, ActionTagSetFee))
        {
            var expectedSize = ActionTagSetFee.Length + 4;
            ExecutionEngine.Assert(act.Length >= expectedSize, "invalid setFee action size");
            var amtLen = (int)ReadUInt32(act, ActionTagSetFee.Length);
            ExecutionEngine.Assert(amtLen >= 0 && act.Length == expectedSize + amtLen, "invalid setFee amount length");
            var fee = amtLen == 0 ? BigInteger.Zero : new BigInteger(ReadBytes(act, expectedSize, amtLen).Concat(new byte[] { 0 }));
            AssertActionEquals(act, BuildSetFeeAction(fee));
            AssertProposalNotConsumed(GovernanceConsumedKey(PrefixConsumedSetFee, proposalId));
            Storage.Put(GovernanceConsumedKey(PrefixConsumedSetFee, proposalId), new byte[] { 1 });
            Storage.Put(new byte[] { PrefixForcedFee }, fee);
            return;
        }

        if (StartsWith(act, ActionTagSetDeadlineSeconds))
        {
            ExecutionEngine.Assert(act.Length == ActionTagSetDeadlineSeconds.Length + 4, "invalid setDeadlineSeconds action size");
            var seconds = ReadUInt32(act, ActionTagSetDeadlineSeconds.Length);
            AssertActionEquals(act, BuildSetDeadlineSecondsAction(seconds));
            AssertProposalNotConsumed(GovernanceConsumedKey(PrefixConsumedSetDeadlineSeconds, proposalId));
            Storage.Put(GovernanceConsumedKey(PrefixConsumedSetDeadlineSeconds, proposalId), new byte[] { 1 });
            ExecutionEngine.Assert(seconds >= MinDeadlineSeconds && seconds <= MaxDeadlineSeconds, "deadline out of range");
            Storage.Put(new byte[] { PrefixForcedDeadline }, (BigInteger)seconds);
            return;
        }

        if (StartsWith(act, ActionTagWithdrawFees))
        {
            var headerSize = ActionTagWithdrawFees.Length + 20 + 4;
            ExecutionEngine.Assert(act.Length > headerSize, "invalid withdrawFees action size");
            var recipient = (UInt160)ReadBytes(act, ActionTagWithdrawFees.Length, 20);
            var amtLen = (int)ReadUInt32(act, ActionTagWithdrawFees.Length + 20);
            ExecutionEngine.Assert(amtLen > 0 && act.Length == headerSize + amtLen, "invalid withdrawFees amount length");
            var amount = new BigInteger(ReadBytes(act, headerSize, amtLen).Concat(new byte[] { 0 }));
            AssertActionEquals(act, BuildWithdrawFeesAction(recipient, amount));
            AssertProposalNotConsumed(GovernanceConsumedKey(PrefixConsumedWithdrawFees, proposalId));
            Storage.Put(GovernanceConsumedKey(PrefixConsumedWithdrawFees, proposalId), new byte[] { 1 });
            WithdrawFeesInternal(recipient, amount);
            return;
        }

        ExecutionEngine.Assert(false, "unknown governance action");
    }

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
    /// Bind a batch to exactly the stored queue range it claims to consume.
    /// </summary>
    [Safe]
    public static UInt256 ComputeForcedQueueBinding(uint chainId, ulong startNonce, uint count)
    {
        ExecutionEngine.Assert(count <= 256, "too many forced transactions");
        ExecutionEngine.Assert(count != 0 || startNonce == 0, "empty queue binding must start at zero");
        var tail = GetForcedTail(chainId);
        ExecutionEngine.Assert(startNonce <= tail && count <= tail - startNonce,
            "forced transaction queue underflow");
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
            ValidateForcedEntryHeader(entry);
            WriteUInt64(buf, pos, nonce);
            var txHash = (byte[])ReadUInt256(entry, 20);
            for (var i = 0; i < 32; i++) buf[pos + 8 + i] = txHash[i];
            pos += 40;
        }
        var inner = CryptoLib.Sha256((ByteString)buf);
        return (UInt256)CryptoLib.Sha256(inner);
    }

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

    /// <summary>Canonical action encoding for RevertBatch governance proposal.</summary>
    [Safe]
    public static byte[] BuildRevertBatchAction(uint chainId, ulong batchNumber)
        => BuildChainAndBatchAction(ActionTagRevertBatch, chainId, batchNumber);

    /// <summary>Canonical action encoding for FinalizeBatch governance proposal.</summary>
    [Safe]
    public static byte[] BuildFinalizeBatchAction(uint chainId, ulong batchNumber)
        => BuildChainAndBatchAction(ActionTagFinalizeBatch, chainId, batchNumber);

    private static byte[] BuildChainAndBatchAction(byte[] tag, uint chainId, ulong batchNumber)
    {
        var buf = new byte[tag.Length + 4 + 8];
        var pos = 0;
        for (var i = 0; i < tag.Length; i++) buf[pos++] = tag[i];
        WriteUInt32(buf, pos, chainId); pos += 4;
        WriteUInt64(buf, pos, batchNumber);
        return buf;
    }

    [Safe]
    public static byte[] BuildRegisterChainAction(uint chainId, byte[] configBytes, UInt256 genesisStateRoot)
    {
        ExecutionEngine.Assert(configBytes != null && configBytes.Length == ConfigSize, "invalid config size");
        ExecutionEngine.Assert(chainId > 0, "chainId 0 reserved for L1");
        ExecutionEngine.Assert(!genesisStateRoot.Equals(UInt256.Zero), "genesis root must be non-zero");
        AssertConfigValid(configBytes!);
        ExecutionEngine.Assert(ReadUInt32(configBytes!, 0) == chainId, "config chainId mismatch");
        var idBuf = new byte[4];
        WriteUInt32(idBuf, 0, chainId);
        return ActionTagRegisterChain.Concat(idBuf).Concat(configBytes!).Concat((byte[])genesisStateRoot);
    }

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

    [Safe]
    public static byte[] BuildSetSharedBridgeAction(UInt160 bridge)
    {
        ExecutionEngine.Assert(bridge.IsValid && !bridge.IsZero, "invalid shared bridge");
        return ActionTagSetSharedBridge.Concat((byte[])bridge);
    }

    [Safe]
    public static byte[] BuildSetGovernanceControllerAction(UInt160 controller)
    {
        ExecutionEngine.Assert(controller.IsValid && !controller.IsZero, "invalid governance controller");
        return ActionTagSetGovernanceController.Concat((byte[])controller);
    }

    [Safe]
    public static byte[] BuildSetFeeAction(BigInteger fee)
    {
        ExecutionEngine.Assert(fee >= 0, "fee must be non-negative");
        var amt = fee == 0 ? new byte[0] : ToUnsignedLittleEndian(fee);
        var lenBuf = new byte[4];
        WriteUInt32(lenBuf, 0, (uint)amt.Length);
        return ActionTagSetFee.Concat(lenBuf).Concat(amt);
    }

    [Safe]
    public static byte[] BuildSetDeadlineSecondsAction(uint seconds)
    {
        var buf = new byte[4];
        WriteUInt32(buf, 0, seconds);
        return ActionTagSetDeadlineSeconds.Concat(buf);
    }

    [Safe]
    public static byte[] BuildWithdrawFeesAction(UInt160 recipient, BigInteger amount)
    {
        ExecutionEngine.Assert(recipient.IsValid && !recipient.IsZero, "invalid recipient");
        ExecutionEngine.Assert(amount > 0, "amount must be positive");
        var amt = ToUnsignedLittleEndian(amount);
        var lenBuf = new byte[4];
        WriteUInt32(lenBuf, 0, (uint)amt.Length);
        return ActionTagWithdrawFees.Concat((byte[])recipient).Concat(lenBuf).Concat(amt);
    }
}
