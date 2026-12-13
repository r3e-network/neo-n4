using System.Buffers.Binary;
using Neo.L2.State;

namespace Neo.L2.Executor.Receipts;

/// <summary>
/// Per-transaction execution receipt. Goes into <see cref="BatchExecutionResult.ReceiptRoot"/>.
/// </summary>
/// <remarks>
/// A failed transaction produces a receipt with <see cref="Success"/>=false; failures still
/// participate in the receipt root (matches Neo L1 semantics) so the prover can reproduce them.
/// </remarks>
public sealed record Receipt
{
    /// <summary>Hash of the transaction this receipt is for.</summary>
    public required UInt256 TxHash { get; init; }

    /// <summary>True if execution halted normally (VMState.HALT in Neo terms).</summary>
    public required bool Success { get; init; }

    /// <summary>Total gas consumed by the transaction.</summary>
    public required long GasConsumed { get; init; }

    /// <summary>Hash committing to the executed contract's storage delta.</summary>
    public required UInt256 StorageDeltaHash { get; init; }

    /// <summary>Hash committing to all events emitted by the transaction.</summary>
    public required UInt256 EventsHash { get; init; }

    /// <summary>Canonical receipt hash buffer size: TxHash(32) + State(1) + Gas(8) + StorageDeltaHash(32) + EventsHash(32).</summary>
    public const int ReceiptHashSize = 105;

    /// <summary>Compute the canonical leaf hash for this receipt.</summary>
    public UInt256 Hash()
    {
        Span<byte> hash = stackalloc byte[UInt256.Length];
        WriteHash(hash);
        return new UInt256(hash);
    }

    internal void WriteHash(Span<byte> hash)
    {
        Span<byte> data = stackalloc byte[ReceiptHashSize];
        WriteHashData(data);
        MerkleTree.Hash256(data, hash);
    }

    /// <summary>
    /// Encode the fixed 105-byte receipt leaf preimage shared by all transaction executors.
    /// </summary>
    /// <remarks>See <c>doc.md</c> §7.2 and §8.1.</remarks>
    public byte[] EncodeHashData()
    {
        var buffer = new byte[ReceiptHashSize];
        WriteHashData(buffer);
        return buffer;
    }

    private void WriteHashData(Span<byte> buffer)
    {
        ArgumentNullException.ThrowIfNull(TxHash);
        ArgumentNullException.ThrowIfNull(StorageDeltaHash);
        ArgumentNullException.ThrowIfNull(EventsHash);
        var pos = 0;
        TxHash.GetSpan().CopyTo(buffer[pos..]); pos += UInt256.Length;
        buffer[pos++] = (byte)(Success ? 1 : 0);
        BinaryPrimitives.WriteInt64LittleEndian(buffer[pos..], GasConsumed); pos += sizeof(long);
        StorageDeltaHash.GetSpan().CopyTo(buffer[pos..]); pos += UInt256.Length;
        EventsHash.GetSpan().CopyTo(buffer[pos..]);
    }
}
