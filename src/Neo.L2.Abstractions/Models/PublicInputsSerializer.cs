using System.Buffers.Binary;

namespace Neo.L2;

/// <summary>Shared canonical public-input encoder for C# production and verification paths.</summary>
/// <remarks>
/// See doc.md §8.3. V1 is a 352-byte historical format without queue identity. V2 appends the
/// 32-byte forced-queue binding and is the only format emitted by <see cref="Encode"/>.
/// <c>Neo.L2.Batch.BatchSerializer</c> remains the public compatibility facade.
/// </remarks>
public static class PublicInputsSerializer
{
    /// <summary>Historical public-input size without a queue binding.</summary>
    public const int LegacySize = 4 + 8 + 8 + 8 + 10 * 32 + 4;

    /// <summary>Current public-input size including the forced-queue binding.</summary>
    public const int Size = LegacySize + 32;

    /// <summary>Encode the current 384-byte V2 public-input domain.</summary>
    public static byte[] Encode(PublicInputs inputs)
    {
        var bytes = new byte[Size];
        WriteTo(inputs, bytes);
        return bytes;
    }

    /// <summary>Write exactly one V2 preimage to a caller-owned buffer.</summary>
    public static int WriteTo(PublicInputs inputs, Span<byte> destination)
    {
        Validate(inputs);
        if (inputs.ForcedQueueBinding is null)
            throw new ArgumentException(
                "V2 public inputs require an explicit forced-queue binding", nameof(inputs));
        if (destination.Length < Size)
            throw new ArgumentException($"V2 public inputs require {Size} bytes.", nameof(destination));
        WritePrefix(inputs, destination);
        inputs.ForcedQueueBinding.GetSpan().CopyTo(destination.Slice(LegacySize, 32));
        return Size;
    }

    /// <summary>
    /// Encode the historical V1 domain for legacy vectors and zero-consumption settlement only.
    /// </summary>
    public static byte[] EncodeV1(PublicInputs inputs)
    {
        Validate(inputs);
        if (inputs.ForcedQueueBinding is not null)
            throw new ArgumentException(
                "V1 public inputs cannot carry a forced-queue binding", nameof(inputs));
        var bytes = new byte[LegacySize];
        WritePrefix(inputs, bytes);
        return bytes;
    }

    private static void WritePrefix(PublicInputs inputs, Span<byte> span)
    {
        var position = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(position, 4), inputs.ChainId);
        position += 4;
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(position, 8), inputs.BatchNumber);
        position += 8;
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(position, 8), inputs.FirstBlock);
        position += 8;
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(position, 8), inputs.LastBlock);
        position += 8;
        WriteRoot(span, ref position, inputs.PreStateRoot);
        WriteRoot(span, ref position, inputs.PostStateRoot);
        WriteRoot(span, ref position, inputs.TxRoot);
        WriteRoot(span, ref position, inputs.ReceiptRoot);
        WriteRoot(span, ref position, inputs.WithdrawalRoot);
        WriteRoot(span, ref position, inputs.L2ToL1MessageRoot);
        WriteRoot(span, ref position, inputs.L2ToL2MessageRoot);
        WriteRoot(span, ref position, inputs.L1MessageHash);
        WriteRoot(span, ref position, inputs.DACommitment);
        WriteRoot(span, ref position, inputs.BlockContextHash);
        BinaryPrimitives.WriteUInt32LittleEndian(
            span.Slice(position, 4), inputs.ForcedInclusionCount);
    }

    private static void Validate(PublicInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.LastBlock < inputs.FirstBlock)
            throw new ArgumentException("LastBlock must be at least FirstBlock.", nameof(inputs));
        ArgumentNullException.ThrowIfNull(inputs.PreStateRoot);
        ArgumentNullException.ThrowIfNull(inputs.PostStateRoot);
        ArgumentNullException.ThrowIfNull(inputs.TxRoot);
        ArgumentNullException.ThrowIfNull(inputs.ReceiptRoot);
        ArgumentNullException.ThrowIfNull(inputs.WithdrawalRoot);
        ArgumentNullException.ThrowIfNull(inputs.L2ToL1MessageRoot);
        ArgumentNullException.ThrowIfNull(inputs.L2ToL2MessageRoot);
        ArgumentNullException.ThrowIfNull(inputs.L1MessageHash);
        ArgumentNullException.ThrowIfNull(inputs.DACommitment);
        ArgumentNullException.ThrowIfNull(inputs.BlockContextHash);
    }

    private static void WriteRoot(Span<byte> buffer, ref int position, UInt256 root)
    {
        root.GetSpan().CopyTo(buffer.Slice(position, 32));
        position += 32;
    }
}
