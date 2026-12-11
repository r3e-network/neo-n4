using System;
using System.Numerics;
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;

namespace NeoHub.RollupHub;

public partial class RollupHubContract
{
    // =========================================================================
    // Pillar 1.5: Neo Gateway global-root publish (doc.md §4)
    // =========================================================================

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
        ExecutionEngine.Assert(batchEpoch > 0, "Gateway epoch must be > 0");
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
        var latestEpoch = GetLatestGlobalEpoch();
        ExecutionEngine.Assert(latestEpoch == 0 || batchEpoch == latestEpoch + 1,
            "Gateway epoch must advance sequentially");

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
            if (index == 0 || chainId != previousChainId)
            {
                ExecutionEngine.Assert(index == 0 || chainId > previousChainId,
                    "Gateway constituent references must be strictly ordered");
                ExecutionEngine.Assert(IsActive(chainId), "Gateway constituent chain inactive");
                AssertChainNotPaused(chainId);
                ExecutionEngine.Assert(IsGatewayEnabled(chainId), "Gateway disabled for constituent chain");
                var watermark = GetGatewayFinalizedThrough(chainId);
                ExecutionEngine.Assert(batchNumber == watermark + 1,
                    "Gateway constituent batch must advance contiguously from watermark");
            }
            else
            {
                ExecutionEngine.Assert(batchNumber == previousBatchNumber + 1,
                    "Gateway constituent batches for a chain must be contiguous");
            }
            previousChainId = chainId;
            previousBatchNumber = batchNumber;

            ExecutionEngine.Assert(GetBatchStatus(chainId, batchNumber) == StatusFinalized,
                "Gateway constituent is not finalized");

            var recordRaw = Storage.Get(GatewayFinalizedRecordKey(chainId, batchNumber));
            ExecutionEngine.Assert(recordRaw != null, "Gateway finalized record missing");
            var record = (byte[])recordRaw!;
            ExecutionEngine.Assert(record.Length == 64, "Gateway finalized record corrupt");
            PushGatewayLeaf(commitmentFrontier, record.Range(0, 32), index);
            PushGatewayLeaf(messageFrontier, record.Range(32, 32), index);
        }

        var rebuiltCommitmentRoot = FinalizeGatewayFrontier(commitmentFrontier, duplicateOdd: true);
        var rebuiltGlobalRoot = FinalizeGatewayFrontier(messageFrontier, duplicateOdd: false);
        ExecutionEngine.Assert(constituentCommitmentsRoot.Equals((UInt256)rebuiltCommitmentRoot),
            "Gateway constituent commitment root mismatch");
        ExecutionEngine.Assert(globalRoot.Equals((UInt256)rebuiltGlobalRoot),
            "Gateway global message root mismatch");

        var verifierReg = GetVerifierRegistry();
        ExecutionEngine.Assert(verifierReg.IsValid && !verifierReg.IsZero,
            "verifier registry not configured");
        var verified = (bool)Contract.Call(
            verifierReg,
            "verifyZkProof",
            CallFlags.ReadOnly,
            (BigInteger)proofSystem,
            (byte[])verificationKeyId,
            (byte[])proofInputHash,
            aggregatedProof);
        ExecutionEngine.Assert(verified, "gateway aggregate proof rejected");

        Storage.Put(rootKey, (byte[])globalRoot);
        Storage.Put(GlobalRootProofInputKey(batchEpoch), (byte[])proofInputHash);
        Storage.Put(new byte[] { PrefixLatestGlobalEpoch }, (BigInteger)batchEpoch);
        OnGlobalRootPublished(batchEpoch, globalRoot);
        OnGlobalRootProofAccepted(batchEpoch, constituentCommitmentsRoot, proofInputHash);

        uint lastWatermarkChainId = 0;
        ulong lastWatermarkBatch = 0;
        for (uint index = 0; index < constituentCount; index++)
        {
            var offset = (int)index * 12;
            var chainId = ReadUInt32(references, offset);
            var batchNumber = ReadUInt64(references, offset + 4);
            if (index > 0 && chainId != lastWatermarkChainId)
            {
                if (lastWatermarkBatch > GetGatewayFinalizedThrough(lastWatermarkChainId))
                    Storage.Put(GatewayFinalizedThroughKey(lastWatermarkChainId), (BigInteger)lastWatermarkBatch);
            }
            lastWatermarkChainId = chainId;
            lastWatermarkBatch = batchNumber;
        }
        if (lastWatermarkChainId > 0 && lastWatermarkBatch > GetGatewayFinalizedThrough(lastWatermarkChainId))
            Storage.Put(GatewayFinalizedThroughKey(lastWatermarkChainId), (BigInteger)lastWatermarkBatch);

        for (uint index = 0; index < constituentCount; index++)
        {
            var offset = (int)index * 12;
            var chainId = ReadUInt32(references, offset);
            var batchNumber = ReadUInt64(references, offset + 4);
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

    [Safe]
    public static ulong GetGatewayFinalizedThrough(uint chainId)
    {
        var raw = Storage.Get(GatewayFinalizedThroughKey(chainId));
        return raw == null ? 0UL : (ulong)(BigInteger)raw;
    }

    [Safe]
    public static ulong GetLatestGlobalEpoch()
    {
        var raw = Storage.Get(new byte[] { PrefixLatestGlobalEpoch });
        return raw == null ? 0UL : (ulong)(BigInteger)raw;
    }

    [Safe]
    public static UInt256 GetGlobalRoot(ulong batchEpoch)
    {
        var raw = Storage.Get(GlobalRootKey(batchEpoch));
        return raw == null ? UInt256.Zero : (UInt256)raw;
    }

    [Safe]
    public static UInt256 GetGlobalRootProofInputHash(ulong batchEpoch)
    {
        var raw = Storage.Get(GlobalRootProofInputKey(batchEpoch));
        return raw == null ? UInt256.Zero : (UInt256)raw;
    }

    [Safe]
    public static UInt160 GetSharedBridge()
    {
        var raw = Storage.Get(new byte[] { PrefixSharedBridge });
        return raw == null ? UInt160.Zero : (UInt160)raw;
    }

    public static void SetSharedBridge(UInt160 sharedBridge)
    {
        if (IsGovernanceLocked())
            ExecutionEngine.Assert(Runtime.CheckWitness(GetGovernanceController()), "not authorized");
        else
            ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(sharedBridge.IsValid && !sharedBridge.IsZero, "invalid shared bridge");
        Storage.Put(new byte[] { PrefixSharedBridge }, sharedBridge);
        OnSharedBridgeChanged(sharedBridge);
    }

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
        var first = CryptoLib.Sha256((ByteString)Helper.Concat(left, right));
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
}
