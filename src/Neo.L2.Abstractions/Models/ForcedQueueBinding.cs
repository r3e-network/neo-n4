using System.Buffers.Binary;
using Neo.Cryptography;

namespace Neo.L2;

/// <summary>
/// Canonical binding between a batch and the exact forced-transaction queue range it consumes.
/// </summary>
/// <remarks>
/// See doc.md §8.3 and §15.4. Empty batches do not consume a queue range, so their canonical
/// starting nonce is zero. A non-empty range must be contiguous; RollupHub independently rebuilds
/// this digest from its current head and stored transaction identifiers.
/// </remarks>
public static class ForcedQueueBinding
{
    private static readonly byte[] Domain = "neo-n4/forced-queue/v1\0"u8.ToArray();

    /// <summary>Maximum forced-inclusion range carried by one batch.</summary>
    public const int MaxEntriesPerBatch = 256;

    /// <summary>Compute the binding for the proofs carried by an execution payload.</summary>
    public static UInt256 FromProofs(
        uint chainId,
        IReadOnlyList<ForcedInclusionConsumptionProof> proofs)
    {
        ArgumentNullException.ThrowIfNull(proofs);
        var startNonce = proofs.Count == 0 ? 0UL : proofs[0]?.Nonce
            ?? throw new ArgumentException("Forced-inclusion proof is null", nameof(proofs));
        var entries = new (ulong Nonce, UInt256 TxHash)[proofs.Count];
        for (var index = 0; index < proofs.Count; index++)
        {
            var proof = proofs[index]
                ?? throw new ArgumentException($"Forced-inclusion proof {index} is null", nameof(proofs));
            ArgumentNullException.ThrowIfNull(proof.TxHash);
            entries[index] = (proof.Nonce, proof.TxHash);
        }
        return Compute(chainId, startNonce, entries);
    }

    /// <summary>Compute the binding for an exact contiguous queue range.</summary>
    public static UInt256 Compute(
        uint chainId,
        ulong startNonce,
        IReadOnlyList<(ulong Nonce, UInt256 TxHash)> entries)
        => new(Crypto.Hash256(Encode(chainId, startNonce, entries)));

    /// <summary>Encode the domain-separated queue-range preimage.</summary>
    public static byte[] Encode(
        uint chainId,
        ulong startNonce,
        IReadOnlyList<(ulong Nonce, UInt256 TxHash)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count > MaxEntriesPerBatch)
            throw new ArgumentException("Forced queue entry count exceeds the batch limit", nameof(entries));
        if ((uint)entries.Count != entries.Count)
            throw new ArgumentException("Forced queue entry count exceeds uint32", nameof(entries));
        if (entries.Count == 0 && startNonce != 0)
            throw new ArgumentException("Empty forced queue ranges must start at zero", nameof(startNonce));
        if (entries.Count > 0 && startNonce > ulong.MaxValue - (ulong)(entries.Count - 1))
            throw new ArgumentException("Forced queue nonce range overflows uint64", nameof(startNonce));

        var size = checked(Domain.Length + 4 + 8 + 4 + entries.Count * 40);
        var bytes = new byte[size];
        var position = 0;
        Domain.CopyTo(bytes, position);
        position += Domain.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(position, 4), chainId);
        position += 4;
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(position, 8), startNonce);
        position += 8;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(position, 4), (uint)entries.Count);
        position += 4;
        for (var index = 0; index < entries.Count; index++)
        {
            var (nonce, txHash) = entries[index];
            ArgumentNullException.ThrowIfNull(txHash);
            if (nonce != startNonce + (ulong)index)
                throw new ArgumentException(
                    $"Forced queue nonce {nonce} at index {index} is not contiguous from {startNonce}",
                    nameof(entries));
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(position, 8), nonce);
            position += 8;
            txHash.GetSpan().CopyTo(bytes.AsSpan(position, 32));
            position += 32;
        }
        return bytes;
    }
}
