using System.Buffers.Binary;
using System.Numerics;
using Neo.Cryptography;

namespace Neo.L2.State;

/// <summary>
/// Canonical leaf hashing for cross-chain messages and withdrawal records. The output is
/// what gets inserted into <see cref="MessageTree"/> / <see cref="WithdrawalTree"/>, and what
/// NeoHub verifies inclusion proofs against.
/// </summary>
/// <remarks>
/// All multi-byte integers are little-endian. Variable-length payloads are length-prefixed
/// (32-bit LE). The final hash is <c>Hash256</c> (double-SHA256) for consistency with Neo's
/// existing Merkle / TX hashing conventions.
/// </remarks>
public static class MessageHasher
{
    /// <summary>Maximum length of the canonical unsigned withdrawal amount.</summary>
    public const int MaxWithdrawalAmountBytes = 64;

    /// <summary>Maximum payload accepted by the canonical message codec.</summary>
    public const int MaxMessagePayloadBytes = 1024 * 1024;

    /// <summary>Compute the leaf hash for a <see cref="CrossChainMessage"/>.</summary>
    public static UInt256 HashMessage(CrossChainMessage message)
    {
        ValidateMessage(message);
        var size = checked(4 + 4 + 8 + 20 + 20 + 1 + 4 + message.Payload.Length);
        byte[]? rented = size > 512 ? System.Buffers.ArrayPool<byte>.Shared.Rent(size) : null;
        try
        {
            Span<byte> span = rented is null ? stackalloc byte[size] : rented.AsSpan(0, size);
            WriteMessage(message, span);
            return Hash256Span(span);
        }
        finally
        {
            if (rented is not null)
                System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>Encode the canonical message-hash preimage.</summary>
    public static byte[] EncodeMessage(CrossChainMessage message)
    {
        ValidateMessage(message);
        var size = checked(4 + 4 + 8 + 20 + 20 + 1 + 4 + message.Payload.Length);
        var buffer = new byte[size];
        WriteMessage(message, buffer);
        return buffer;
    }

    internal static void ValidateMessage(CrossChainMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(message.Sender);
        ArgumentNullException.ThrowIfNull(message.Receiver);
        if (!Enum.IsDefined(message.MessageType))
            throw new ArgumentException($"Unsupported message type: {message.MessageType}", nameof(message));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(message.Payload.Length, MaxMessagePayloadBytes);
    }

    private static void WriteMessage(CrossChainMessage message, Span<byte> span)
    {
        var pos = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(pos, 4), message.SourceChainId); pos += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(pos, 4), message.TargetChainId); pos += 4;
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(pos, 8), message.Nonce); pos += 8;
        message.Sender.GetSpan().CopyTo(span.Slice(pos, 20)); pos += 20;
        message.Receiver.GetSpan().CopyTo(span.Slice(pos, 20)); pos += 20;
        span[pos++] = (byte)message.MessageType;
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(pos, 4), message.Payload.Length); pos += 4;
        message.Payload.Span.CopyTo(span.Slice(pos));
        pos += message.Payload.Length;

        if (pos != span.Length) throw new InvalidOperationException("HashMessage internal length mismatch");
    }

    private static UInt256 Hash256Span(ReadOnlySpan<byte> input)
    {
        Span<byte> first = stackalloc byte[32];
        Span<byte> second = stackalloc byte[32];
        System.Security.Cryptography.SHA256.HashData(input, first);
        System.Security.Cryptography.SHA256.HashData(first, second);
        return new UInt256(second);
    }

    /// <summary>Decode a canonical message preimage and recompute its message hash.</summary>
    public static CrossChainMessage DecodeMessage(ReadOnlySpan<byte> bytes)
    {
        const int fixedSize = 4 + 4 + 8 + 20 + 20 + 1 + 4;
        if (bytes.Length < fixedSize)
            throw new InvalidDataException("message buffer is truncated");
        var position = 0;
        var sourceChainId = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(position, 4)); position += 4;
        var targetChainId = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(position, 4)); position += 4;
        var nonce = BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(position, 8)); position += 8;
        var sender = new UInt160(bytes.Slice(position, 20)); position += 20;
        var receiver = new UInt160(bytes.Slice(position, 20)); position += 20;
        var messageTypeByte = bytes[position++];
        if (!Enum.IsDefined((MessageType)messageTypeByte))
            throw new InvalidDataException($"unknown message type {messageTypeByte}");
        var payloadLength = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(position, 4)); position += 4;
        if (payloadLength < 0
            || payloadLength > MaxMessagePayloadBytes
            || position + payloadLength != bytes.Length)
            throw new InvalidDataException($"invalid message payload length {payloadLength}");
        var message = new CrossChainMessage
        {
            SourceChainId = sourceChainId,
            TargetChainId = targetChainId,
            Nonce = nonce,
            Sender = sender,
            Receiver = receiver,
            MessageType = (MessageType)messageTypeByte,
            Payload = bytes.Slice(position, payloadLength).ToArray(),
            MessageHash = UInt256.Zero,
        };
        return message with { MessageHash = HashMessage(message) };
    }

    /// <summary>Compute the leaf hash for a <see cref="WithdrawalRequest"/>.</summary>
    /// <remarks>
    /// Wire format MUST match <c>NeoHub.SharedBridge.ComputeWithdrawalLeafHash</c>:
    /// <c>4B chainId LE | 20B emittingContract | 20B l2Sender | 20B l2Asset |
    /// 8B withdrawalNonce LE | 20B l1Asset | 20B l1Recipient | 4B amountLen LE |
    /// N amountBytes LE</c>, then Hash256 (double-SHA256). The chainId domain-separator is
    /// load-bearing against cross-L2 inclusion-proof replay — see
    /// <see cref="WithdrawalRequest.ChainId"/>.
    ///
    /// The chain-side layout is authoritative: it is the layout the L1 contract recomputes
    /// when it validates an inclusion proof, so any divergence makes every L2→L1 withdrawal
    /// fail on-chain. The <c>l1Asset</c> field is part of that layout and binds the leaf to
    /// the L1 payout asset, preventing one inclusion proof from being replayed against a
    /// different L1 asset.
    /// </remarks>
    public static UInt256 HashWithdrawal(WithdrawalRequest withdrawal)
    {
        var amountLength = WithdrawalAmountLength(withdrawal);
        var size = WithdrawalHeaderSize + amountLength;
        Span<byte> span = stackalloc byte[size];
        WriteWithdrawal(withdrawal, amountLength, span);
        return Hash256Span(span);
    }

    /// <summary>Encode the canonical withdrawal-hash preimage.</summary>
    public static byte[] EncodeWithdrawal(WithdrawalRequest withdrawal)
    {
        var amountLength = WithdrawalAmountLength(withdrawal);
        var size = WithdrawalHeaderSize + amountLength;
        var buffer = new byte[size];
        WriteWithdrawal(withdrawal, amountLength, buffer);
        return buffer;
    }

    private const int WithdrawalHeaderSize = 4 + 20 + 20 + 20 + 8 + 20 + 20 + 4;

    private static int WithdrawalAmountLength(WithdrawalRequest withdrawal)
    {
        ArgumentNullException.ThrowIfNull(withdrawal);
        ArgumentNullException.ThrowIfNull(withdrawal.EmittingContract);
        ArgumentNullException.ThrowIfNull(withdrawal.L2Sender);
        ArgumentNullException.ThrowIfNull(withdrawal.L1Recipient);
        ArgumentNullException.ThrowIfNull(withdrawal.L2Asset);
        ArgumentNullException.ThrowIfNull(withdrawal.L1Asset);
        var length = withdrawal.Amount.GetByteCount(isUnsigned: true);
        if (length > MaxWithdrawalAmountBytes)
            throw new ArgumentException($"Withdrawal amount exceeds {MaxWithdrawalAmountBytes} bytes", nameof(withdrawal));
        return length;
    }

    private static void WriteWithdrawal(WithdrawalRequest withdrawal, int amountLength, Span<byte> span)
    {
        var pos = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(pos, 4), withdrawal.ChainId); pos += 4;
        withdrawal.EmittingContract.GetSpan().CopyTo(span.Slice(pos, 20)); pos += 20;
        withdrawal.L2Sender.GetSpan().CopyTo(span.Slice(pos, 20)); pos += 20;
        withdrawal.L2Asset.GetSpan().CopyTo(span.Slice(pos, 20)); pos += 20;
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(pos, 8), withdrawal.Nonce); pos += 8;
        withdrawal.L1Asset.GetSpan().CopyTo(span.Slice(pos, 20)); pos += 20;
        withdrawal.L1Recipient.GetSpan().CopyTo(span.Slice(pos, 20)); pos += 20;
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(pos, 4), amountLength); pos += 4;
        if (!withdrawal.Amount.TryWriteBytes(span[pos..], out var written, isUnsigned: true, isBigEndian: false)
            || written != amountLength || pos + written != span.Length)
            throw new InvalidOperationException("HashWithdrawal internal length mismatch");
    }

    /// <summary>Decode a canonical withdrawal-hash preimage.</summary>
    public static WithdrawalRequest DecodeWithdrawal(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < WithdrawalHeaderSize)
            throw new InvalidDataException("withdrawal buffer is truncated");
        var position = 0;
        var chainId = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(position, 4)); position += 4;
        var emittingContract = new UInt160(bytes.Slice(position, 20)); position += 20;
        var l2Sender = new UInt160(bytes.Slice(position, 20)); position += 20;
        var l2Asset = new UInt160(bytes.Slice(position, 20)); position += 20;
        var nonce = BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(position, 8)); position += 8;
        var l1Asset = new UInt160(bytes.Slice(position, 20)); position += 20;
        var l1Recipient = new UInt160(bytes.Slice(position, 20)); position += 20;
        var amountLength = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(position, 4)); position += 4;
        if (amountLength <= 0 || amountLength > MaxWithdrawalAmountBytes || position + amountLength != bytes.Length)
            throw new InvalidDataException($"invalid withdrawal amount length {amountLength}");
        if (amountLength > 1 && bytes[position + amountLength - 1] == 0)
            throw new InvalidDataException("non-canonical withdrawal amount encoding has trailing zero bytes");
        var amount = new BigInteger(
            bytes.Slice(position, amountLength), isUnsigned: true, isBigEndian: false);
        position += amountLength;
        return new WithdrawalRequest
        {
            ChainId = chainId,
            EmittingContract = emittingContract,
            L2Sender = l2Sender,
            L1Recipient = l1Recipient,
            L2Asset = l2Asset,
            L1Asset = l1Asset,
            Amount = amount,
            Nonce = nonce,
        };
    }
}
