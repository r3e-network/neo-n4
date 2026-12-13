using System.Buffers;
using System.Security.Cryptography;
using Neo.Extensions.Collections;
using Neo.Extensions;
using Neo.IO;
using Neo.Network.P2P.Payloads;

namespace Neo.L2.Batch;

/// <summary>
/// Canonical transaction identifier for Neo L2 batches: SHA-256 of the unsigned transaction
/// preimage — version through script, everything before the witness section. This is Neo's
/// inventory hash, not the double-SHA256 Hash256 used for batch commitments and Merkle parents.
/// </summary>
/// <remarks>
/// See doc.md §7.5 and §8. This is the value Neo N3's <c>Transaction.Hash</c> computes
/// (<c>IVerifiable.SerializeUnsigned</c>) and the value
/// <c>neo-execution-core::transaction::parse_transaction</c> derives, so batch tx roots, receipts,
/// and forced-inclusion leaves stay identical across the native executor, the SP1 guest, and L1
/// consumers. Hashing the full serialized bytes instead produces a different digest for any
/// transaction carrying signatures and silently forks those consumers apart.
/// </remarks>
public static class TransactionHasher
{
    /// <summary>Maximum serialized transaction size accepted by Neo N3 and N4.</summary>
    public const int MaxSerializedTransactionBytes = Transaction.MaxTransactionSize;

    /// <summary>
    /// Hash <paramref name="serializedTx"/> to its canonical transaction id.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The bytes are malformed, exceed the Neo transaction limit, or differ from
    /// the canonical serialization of the complete transaction.
    /// </exception>
    public static UInt256 Hash(ReadOnlyMemory<byte> serializedTx)
    {
        Span<byte> digest = stackalloc byte[UInt256.Length];
        Parse(serializedTx, digest);
        return new UInt256(digest);
    }

    /// <summary>Decode one complete canonical N4 transaction with privately owned script and witness data.</summary>
    /// <exception cref="ArgumentException">The transaction is malformed or has a non-canonical encoding.</exception>
    public static Transaction Decode(ReadOnlyMemory<byte> serializedTx)
        => Parse(serializedTx, Span<byte>.Empty);

    // A non-empty destination selects the hash-only path. Decoding for execution
    // must own any slices that the Neo reader retains beyond this call.
    private static Transaction Parse(ReadOnlyMemory<byte> serializedTx, Span<byte> digest)
    {
        if (serializedTx.IsEmpty)
            throw new ArgumentException("transaction bytes must not be empty", nameof(serializedTx));
        if (serializedTx.Length > MaxSerializedTransactionBytes)
        {
            throw new ArgumentException(
                $"transaction exceeds the {MaxSerializedTransactionBytes}-byte Neo transaction limit",
                nameof(serializedTx));
        }
        try
        {
            if (digest.IsEmpty) serializedTx = serializedTx.ToArray();
            var transaction = serializedTx.AsSerializable<Transaction>();
            if (transaction.Size != serializedTx.Length)
                throw new FormatException("trailing transaction data");

            // Neo's reader accepts non-minimal VarInts. N4 requires exact agreement
            // with the core serializer, including fields outside the unsigned id.
            var scratch = ArrayPool<byte>.Shared.Rent(serializedTx.Length);
            try
            {
                using var stream = new MemoryStream(scratch, 0, serializedTx.Length, writable: true);
                using var writer = new BinaryWriter(stream, Utility.StrictUTF8);
                ((ISerializable)transaction).Serialize(writer);
                writer.Flush();
                if (stream.Position != serializedTx.Length ||
                    !scratch.AsSpan(0, serializedTx.Length).SequenceEqual(serializedTx.Span))
                    throw new FormatException("non-canonical transaction encoding");

                if (!digest.IsEmpty)
                {
                    // Transaction.Hash hashes SerializeUnsigned once. Reuse that exact
                    // prefix of the validated encoding, excluding Neo's witness vector.
                    var unsignedLength = serializedTx.Length - transaction.Witnesses.GetVarSize();
                    SHA256.HashData(scratch.AsSpan(0, unsignedLength), digest);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(scratch, clearArray: true);
            }
            return transaction;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            throw new ArgumentException(
                "transaction bytes are not a canonical Neo transaction", ex);
        }
    }
}
