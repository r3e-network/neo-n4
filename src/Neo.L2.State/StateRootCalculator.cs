using System.Buffers.Binary;
using Neo.Cryptography;

namespace Neo.L2.State;

/// <summary>
/// Helpers that combine the three batch-level Merkle roots and the L1 inbox messages
/// into the deterministic public-input hash that NeoHub verifies.
/// </summary>
/// <remarks>
/// See doc.md §7.3 (StateRootGenerator) and §8.3 (Public Inputs).
/// <para>
/// This module does NOT compute the state-storage root itself — that comes from the
/// MPTTrie inside the L2's persistence layer. It only ties together the L2-batch-level
/// derivations the L1 verifier needs to see.
/// </para>
/// </remarks>
public static class StateRootCalculator
{
    /// <summary>
    /// Compute the canonical hash of the L1 messages consumed by a batch. The order is the
    /// order in which the batch executor consumed them.
    /// </summary>
    public static UInt256 HashL1Messages(IReadOnlyList<CrossChainMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count == 0) return UInt256.Zero;

        var leaves = new UInt256[messages.Count];
        for (var i = 0; i < messages.Count; i++)
            leaves[i] = MessageHasher.HashMessage(messages[i]);
        return MerkleTree.ComputeRoot(leaves);
    }

    /// <summary>
    /// Compute the canonical Merkle root of the txs in this batch. <paramref name="txHashes"/>
    /// is expected to already be the per-tx Hash256 (matches Neo's <c>Transaction.Hash</c>).
    /// </summary>
    public static UInt256 ComputeTxRoot(IReadOnlyList<UInt256> txHashes) =>
        MerkleTree.ComputeRoot(txHashes);

    /// <summary>
    /// Compute the canonical Merkle root of receipts.
    /// </summary>
    public static UInt256 ComputeReceiptRoot(IReadOnlyList<UInt256> receiptHashes) =>
        MerkleTree.ComputeRoot(receiptHashes);

    /// <summary>
    /// Hash the deterministic block context (matches <c>blockContextHash</c> in public inputs).
    /// </summary>
    public static UInt256 HashBlockContext(BatchBlockContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // Defense-in-depth: SequencerCommitteeHash is a UInt256 (reference type) — null
        // would crash inside GetSpan() with no link back to the caller. Match the
        // iter-154/155 hashing-primitive null-guard pattern.
        ArgumentNullException.ThrowIfNull(context.SequencerCommitteeHash);
        Span<byte> buffer = stackalloc byte[4 + 8 + 8 + 32 + 4];
        var pos = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.Slice(pos, 4), context.L1FinalizedHeight); pos += 4;
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.Slice(pos, 8), context.FirstBlockTimestamp); pos += 8;
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.Slice(pos, 8), context.LastBlockTimestamp); pos += 8;
        context.SequencerCommitteeHash.GetSpan().CopyTo(buffer.Slice(pos, 32)); pos += 32;
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.Slice(pos, 4), context.Network); pos += 4;

        return new UInt256(Crypto.Hash256(buffer));
    }

    /// <summary>
    /// Encode the canonical 384-byte V2 public-input preimage.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the byte string the SP1 guest signs and the on-chain commitment carries.
    /// It is exposed separately from <see cref="HashPublicInputs"/> so that a cross-language
    /// parity test can compare the BYTES — not just the hash. Comparing only the hash
    /// still leaves a class of divergence invisible: a layout change that alters the
    /// preimage but happens to keep the same digest is astronomically unlikely, but a
    /// test that recomputes the preimage from a second implementation is exactly the
    /// "mirror as oracle" pattern the 2026-10-21 audit flagged.
    /// </para>
    /// <para>
    /// Layout (384 bytes, little-endian):
    /// <c>chainId(4) ‖ batchNumber(8) ‖ firstBlock(8) ‖ lastBlock(8)
    /// ‖ 10×32 roots ‖ forcedInclusionCount(4) ‖ forcedQueueBinding(32)</c>
    /// </para>
    /// </remarks>
    public static byte[] EncodePublicInputs(PublicInputs inputs) =>
        PublicInputsSerializer.Encode(inputs);

    /// <summary>Hash of the canonical 384-byte V2 public-input preimage.</summary>
    public static UInt256 HashPublicInputs(PublicInputs inputs)
    {
        Span<byte> encoded = stackalloc byte[PublicInputsSerializer.Size];
        PublicInputsSerializer.WriteTo(inputs, encoded);
        return new UInt256(Crypto.Hash256(encoded));
    }

    /// <summary>
    /// Check that the supplied V2 inputs describe this commitment. RollupHub
    /// independently checks non-empty ranges against the live queue (doc.md §8.3).
    /// </summary>
    public static string? GetPublicInputError(L2BatchCommitment commitment, PublicInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(commitment);
        ArgumentNullException.ThrowIfNull(inputs);
        if (commitment.LastBlock < commitment.FirstBlock)
            return "commitment LastBlock precedes FirstBlock";
        if (FirstMismatchedField(commitment, inputs) is { } field)
            return $"Commitment and public inputs disagree on {field}.";
        if (inputs.L1MessageHash is null || inputs.BlockContextHash is null)
            return "L1MessageHash and BlockContextHash are required.";
        if (inputs.ForcedQueueBinding is null)
            return "V2 public inputs require a ForcedQueueBinding.";
        if (inputs.ForcedInclusionCount > ForcedQueueBinding.MaxEntriesPerBatch)
            return $"ForcedInclusionCount exceeds {ForcedQueueBinding.MaxEntriesPerBatch}.";

        var empty = ForcedQueueBinding.Compute(inputs.ChainId, 0, []);
        if (inputs.ForcedQueueBinding.Equals(empty) != (inputs.ForcedInclusionCount == 0))
            return $"ForcedQueueBinding is inconsistent with ForcedInclusionCount={inputs.ForcedInclusionCount}.";

        var expected = HashPublicInputs(inputs);
        return expected.Equals(commitment.PublicInputHash)
            ? null
            : $"PublicInputHash mismatch. Stored {commitment.PublicInputHash}, computed {expected}.";
    }

    private static string? FirstMismatchedField(L2BatchCommitment c, PublicInputs p)
    {
        if (c.ChainId != p.ChainId) return nameof(p.ChainId);
        if (c.BatchNumber != p.BatchNumber) return nameof(p.BatchNumber);
        if (c.FirstBlock != p.FirstBlock) return nameof(p.FirstBlock);
        if (c.LastBlock != p.LastBlock) return nameof(p.LastBlock);
        if (c.PreStateRoot is null || !c.PreStateRoot.Equals(p.PreStateRoot)) return nameof(p.PreStateRoot);
        if (c.PostStateRoot is null || !c.PostStateRoot.Equals(p.PostStateRoot)) return nameof(p.PostStateRoot);
        if (c.TxRoot is null || !c.TxRoot.Equals(p.TxRoot)) return nameof(p.TxRoot);
        if (c.ReceiptRoot is null || !c.ReceiptRoot.Equals(p.ReceiptRoot)) return nameof(p.ReceiptRoot);
        if (c.WithdrawalRoot is null || !c.WithdrawalRoot.Equals(p.WithdrawalRoot)) return nameof(p.WithdrawalRoot);
        if (c.L2ToL1MessageRoot is null || !c.L2ToL1MessageRoot.Equals(p.L2ToL1MessageRoot)) return nameof(p.L2ToL1MessageRoot);
        if (c.L2ToL2MessageRoot is null || !c.L2ToL2MessageRoot.Equals(p.L2ToL2MessageRoot)) return nameof(p.L2ToL2MessageRoot);
        if (c.DACommitment is null || !c.DACommitment.Equals(p.DACommitment)) return nameof(p.DACommitment);
        return null;
    }

    private static void WriteRoot(Span<byte> buffer, ref int pos, UInt256 root)
    {
        root.GetSpan().CopyTo(buffer.Slice(pos, 32));
        pos += 32;
    }
}
