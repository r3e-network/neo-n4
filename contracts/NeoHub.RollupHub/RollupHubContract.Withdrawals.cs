using System;
using System.Numerics;
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;

namespace NeoHub.RollupHub;

public partial class RollupHubContract
{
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
            var combined = (index & 1UL) == 0UL
                ? Helper.Concat(current, sibling)
                : Helper.Concat(sibling, current);
            var h1 = CryptoLib.Sha256((ByteString)combined);
            current = (byte[])CryptoLib.Sha256(h1);
            index >>= 1;
        }
        if (index != 0UL) return false;
        return root.Equals((UInt256)current);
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

    [Safe]
    public static bool VerifyWithdrawalLeaf(uint chainId, UInt256 leafHash)
    {
        var latest = GetLatestFinalizedBatchNumber(chainId);
        return VerifyWithdrawalLeafAt(chainId, (ulong)latest, leafHash);
    }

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
        return VerifyMerkleProof(leafHash, storedRoot, siblings, leafIndex);
    }

    /// <summary>
    /// Atomic emergency-exit verification: checks permissionless-exit flag, finality bound
    /// (Gateway watermark when Gateway-enabled, otherwise L1 finalized batch height),
    /// and Merkle inclusion against the finalized batch's withdrawal root in one call.
    /// </summary>
    [Safe]
    public static bool VerifyEmergencyWithdrawalLeafWithProof(
        uint chainId,
        ulong batchNumber,
        UInt256 leafHash,
        byte[][] siblings,
        ulong leafIndex)
    {
        if (!IsPermissionlessExitEnabled(chainId)) return false;
        var finalizedBound = IsGatewayEnabled(chainId)
            ? GetGatewayFinalizedThrough(chainId)
            : GetLatestFinalizedBatchNumber(chainId);
        if (batchNumber == 0 || batchNumber > finalizedBound) return false;
        return VerifyWithdrawalLeafWithProof(chainId, batchNumber, leafHash, siblings, leafIndex);
    }
}
