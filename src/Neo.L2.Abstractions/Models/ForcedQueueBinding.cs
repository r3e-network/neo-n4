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
        var count = proofs.Count;
        if ((uint)count > MaxEntriesPerBatch)
            throw new ArgumentException("Forced queue entry count exceeds the batch limit", nameof(proofs));
        if (count == 0) return Compute(chainId, 0, []);
        var startNonce = proofs[0]?.Nonce
            ?? throw new ArgumentException("Forced-inclusion proof is null", nameof(proofs));
        var entries = new (ulong Nonce, UInt256 TxHash)[count];
        for (var index = 0; index < count; index++)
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
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count != 0)
            return new UInt256(Crypto.Hash256(Encode(chainId, startNonce, entries)));
        if (startNonce != 0)
            throw new ArgumentException("Empty forced queue ranges must start at zero", nameof(startNonce));
        Span<byte> header = stackalloc byte[Domain.Length + 16];
        WriteHeader(header, chainId, 0, 0);
        return new UInt256(Crypto.Hash256(header));
    }

    /// <summary>Encode the domain-separated queue-range preimage.</summary>
    public static byte[] Encode(
        uint chainId,
        ulong startNonce,
        IReadOnlyList<(ulong Nonce, UInt256 TxHash)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var count = entries.Count;
        if ((uint)count > MaxEntriesPerBatch)
            throw new ArgumentException("Forced queue entry count exceeds the batch limit", nameof(entries));
        if (count == 0 && startNonce != 0)
            throw new ArgumentException("Empty forced queue ranges must start at zero", nameof(startNonce));
        if (count > 0 && startNonce > ulong.MaxValue - (ulong)(count - 1))
            throw new ArgumentException("Forced queue nonce range overflows uint64", nameof(startNonce));

        var bytes = new byte[Domain.Length + 16 + count * 40];
        var position = WriteHeader(bytes, chainId, startNonce, (uint)count);
        for (var index = 0; index < count; index++)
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

    private static int WriteHeader(Span<byte> buffer, uint chainId, ulong startNonce, uint count)
    {
        Domain.CopyTo(buffer);
        var fields = buffer[Domain.Length..];
        BinaryPrimitives.WriteUInt32LittleEndian(fields, chainId);
        BinaryPrimitives.WriteUInt64LittleEndian(fields[4..], startNonce);
        BinaryPrimitives.WriteUInt32LittleEndian(fields[12..], count);
        return Domain.Length + 16;
    }
}
