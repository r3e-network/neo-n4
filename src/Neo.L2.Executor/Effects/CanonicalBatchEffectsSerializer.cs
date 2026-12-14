using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Neo.Extensions;
using Neo.L2.Batch;
using Neo.L2.Executor.Receipts;

namespace Neo.L2.Executor.Effects;

/// <summary>Receipt-bound effects for one executed transaction.</summary>
/// <remarks>See <c>doc.md</c> §7.2 and §8.1.</remarks>
public sealed record CanonicalTransactionEffects
{
    /// <summary>Canonical 105-byte receipt model.</summary>
    public required Receipt Receipt { get; init; }

    /// <summary>Storage transitions in strict lexicographic key order.</summary>
    public required IReadOnlyList<CanonicalStorageChange> StorageChanges { get; init; }

    /// <summary>Notifications in execution order.</summary>
    public required IReadOnlyList<CanonicalExecutionEvent> Events { get; init; }
}

/// <summary>Complete canonical <c>NEO4EFX1</c> batch effects.</summary>
/// <remarks>See <c>doc.md</c> §7.2, §7.3, and §8.1.</remarks>
public sealed record CanonicalBatchEffects
{
    /// <summary>Transaction effects in canonical execution order.</summary>
    public required IReadOnlyList<CanonicalTransactionEffects> Transactions { get; init; }
}

/// <summary>Strict C# codec for the Rust-produced canonical <c>NEO4EFX1</c> V1 wire format.</summary>
/// <remarks>
/// See <c>doc.md</c> §8.1. Every integer and length is little-endian. Decoding rejects unknown
/// stack types, non-canonical integers, invalid UTF-8, invalid storage transitions, trailing bytes,
/// and receipts that do not bind their decoded storage and event effects.
/// </remarks>
public static class CanonicalBatchEffectsSerializer
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Maximum complete effects payload (64 MiB).</summary>
    public const int MaxEncodedBytes = 64 * 1024 * 1024;

    /// <summary>Maximum transactions in one batch effects payload.</summary>
    public const int MaxTransactions = 65_536;

    /// <summary>Maximum storage deltas per transaction.</summary>
    public const int MaxStorageChangesPerTransaction = 65_536;

    /// <summary>Maximum notifications per transaction.</summary>
    public const int MaxEventsPerTransaction = 512;

    /// <summary>Maximum complete storage key size.</summary>
    public const int MaxStorageKeyBytes = 4096;

    /// <summary>Maximum storage value size.</summary>
    public const int MaxStorageValueBytes = 1024 * 1024;

    /// <summary>Maximum canonical event-state size.</summary>
    public const int MaxEventStateBytes = 1024;

    /// <summary>Decode and authenticate all receipt-to-effects bindings.</summary>
    public static CanonicalBatchEffects Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty || bytes.Length > MaxEncodedBytes)
            throw new InvalidDataException($"Batch effects size must be in [1, {MaxEncodedBytes}]");
        var reader = new EffectsReader(bytes);
        reader.RequireMagic("NEO4EFX1"u8, "batch effects");
        if (reader.ReadUInt16("effects version") != 1
            || reader.ReadUInt16("effects flags") != 0)
        {
            throw new InvalidDataException("Unsupported batch effects version or flags");
        }

        var transactionCount = reader.ReadCount(MaxTransactions, "effect transactions");
        if (transactionCount == 0)
            throw new InvalidDataException("Batch effects must contain at least one transaction");
        var transactions = new CanonicalTransactionEffects[transactionCount];
        for (var transactionIndex = 0; transactionIndex < transactionCount; transactionIndex++)
        {
            var receipt = new Receipt
            {
                TxHash = reader.ReadUInt256("receipt transaction hash"),
                Success = reader.ReadByte("receipt success") switch
                {
                    0 => false,
                    1 => true,
                    _ => throw new InvalidDataException("Invalid receipt success byte"),
                },
                GasConsumed = reader.ReadInt64("receipt gas"),
                StorageDeltaHash = reader.ReadUInt256("receipt storage hash"),
                EventsHash = reader.ReadUInt256("receipt events hash"),
            };
            if (receipt.GasConsumed < 0)
                throw new InvalidDataException("Receipt gas must be non-negative");

            var storageCount = reader.ReadCount(
                MaxStorageChangesPerTransaction, "storage deltas");
            var storage = new CanonicalStorageChange[storageCount];
            for (var storageIndex = 0; storageIndex < storageCount; storageIndex++)
            {
                var key = reader.ReadLengthPrefixedBytes(MaxStorageKeyBytes, "storage delta key");
                var operation = reader.ReadByte("storage operation") switch
                {
                    1 => CanonicalStorageOperation.Add,
                    2 => CanonicalStorageOperation.Update,
                    3 => CanonicalStorageOperation.Delete,
                    _ => throw new InvalidDataException("Unknown storage operation"),
                };
                var oldValue = reader.ReadOptionalBytes(MaxStorageValueBytes, "old value");
                var newValue = reader.ReadOptionalBytes(MaxStorageValueBytes, "new value");
                storage[storageIndex] = new CanonicalStorageChange
                {
                    Key = key,
                    Operation = operation,
                    OldValue = oldValue,
                    NewValue = newValue,
                };
            }

            var eventCount = reader.ReadCount(MaxEventsPerTransaction, "execution events");
            var events = new CanonicalExecutionEvent[eventCount];
            for (var eventIndex = 0; eventIndex < eventCount; eventIndex++)
            {
                var scriptHash = reader.ReadUInt160("event script hash");
                var nameBytes = reader.ReadLengthPrefixedBytes(32, "event name");
                string name;
                try
                {
                    name = StrictUtf8.GetString(nameBytes);
                }
                catch (DecoderFallbackException exception)
                {
                    throw new InvalidDataException("Event name is not valid UTF-8", exception);
                }
                if (name.Length == 0)
                    throw new InvalidDataException("Event name must not be empty");
                var state = reader.ReadLengthPrefixedBytes(MaxEventStateBytes, "canonical event state");
                ValidateStackState(state);
                events[eventIndex] = new CanonicalExecutionEvent
                {
                    ScriptHash = scriptHash,
                    EventName = name,
                    State = state,
                };
            }

            foreach (var change in storage)
            {
                var validTransition = change.Operation switch
                {
                    CanonicalStorageOperation.Add => !change.OldValue.HasValue && change.NewValue.HasValue,
                    CanonicalStorageOperation.Update => change.OldValue.HasValue && change.NewValue.HasValue,
                    CanonicalStorageOperation.Delete => change.OldValue.HasValue && !change.NewValue.HasValue,
                    _ => false,
                };
                if (!validTransition)
                {
                    throw new InvalidDataException(
                        $"Invalid storage transition op={(byte)change.Operation} " +
                        $"old={change.OldValue.HasValue}/{change.OldValue?.Length} " +
                        $"new={change.NewValue.HasValue}/{change.NewValue?.Length}");
                }
            }
            if (!receipt.Success && (storage.Length != 0 || events.Length != 0))
                throw new InvalidDataException("FAULT transaction must not carry storage or event effects");
            UInt256 storageHash;
            UInt256 eventsHash;
            try
            {
                storageHash = CanonicalEffectsHasher.HashStorage(storage);
                eventsHash = CanonicalEffectsHasher.HashEvents(events);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidDataException("Transaction effects are not canonical", exception);
            }
            if (!receipt.StorageDeltaHash.Equals(storageHash) || !receipt.EventsHash.Equals(eventsHash))
                throw new InvalidDataException("Receipt does not bind its decoded storage and event effects");
            transactions[transactionIndex] = new CanonicalTransactionEffects
            {
                Receipt = receipt,
                StorageChanges = storage,
                Events = events,
            };
        }
        reader.EnsureEnd("batch effects");
        return new CanonicalBatchEffects { Transactions = transactions };
    }

    /// <summary>Encode a model and round-trip it through the strict decoder before returning.</summary>
    public static byte[] Encode(CanonicalBatchEffects effects)
    {
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(effects.Transactions);
        if (effects.Transactions.Count is < 1 or > MaxTransactions)
            throw new ArgumentException("Invalid batch effects transaction count", nameof(effects));

        var writer = new ArrayBufferWriter<byte>();
        WriteBytes(writer, "NEO4EFX1"u8);
        WriteUInt16(writer, 1);
        WriteUInt16(writer, 0);
        WriteUInt32(writer, checked((uint)effects.Transactions.Count));
        foreach (var transaction in effects.Transactions)
        {
            ArgumentNullException.ThrowIfNull(transaction);
            ArgumentNullException.ThrowIfNull(transaction.Receipt);
            ArgumentNullException.ThrowIfNull(transaction.StorageChanges);
            ArgumentNullException.ThrowIfNull(transaction.Events);
            WriteBytes(writer, transaction.Receipt.EncodeHashData());
            WriteUInt32(writer, checked((uint)transaction.StorageChanges.Count));
            foreach (var change in transaction.StorageChanges)
            {
                ArgumentNullException.ThrowIfNull(change);
                WriteLengthPrefixedBytes(writer, change.Key.Span);
                WriteByte(writer, (byte)change.Operation);
                WriteOptionalBytes(writer, change.OldValue);
                WriteOptionalBytes(writer, change.NewValue);
            }
            WriteUInt32(writer, checked((uint)transaction.Events.Count));
            foreach (var executionEvent in transaction.Events)
            {
                ArgumentNullException.ThrowIfNull(executionEvent);
                ArgumentNullException.ThrowIfNull(executionEvent.ScriptHash);
                ArgumentNullException.ThrowIfNull(executionEvent.EventName);
                WriteBytes(writer, executionEvent.ScriptHash.GetSpan());
                WriteLengthPrefixedBytes(writer, StrictUtf8.GetBytes(executionEvent.EventName));
                WriteLengthPrefixedBytes(writer, executionEvent.State.Span);
            }
        }
        if (writer.WrittenCount > MaxEncodedBytes)
            throw new ArgumentException("Batch effects exceed the canonical size limit", nameof(effects));
        var encoded = writer.WrittenSpan.ToArray();
        _ = Decode(encoded);
        return encoded;
    }

    private static void ValidateStackState(ReadOnlySpan<byte> bytes)
    {
        var reader = new EffectsReader(bytes);
        reader.RequireMagic("NEO4STK1"u8, "canonical stack state");
        if (reader.ReadUInt16("stack version") != 1
            || reader.ReadUInt16("stack flags") != 0)
        {
            throw new InvalidDataException("Unsupported canonical stack version or flags");
        }
        var nodes = 0;
        ReadStackValue(ref reader, 0, ref nodes);
        reader.EnsureEnd("canonical stack state");
    }

    private static void ReadStackValue(ref EffectsReader reader, int depth, ref int nodes)
    {
        if (depth > 16 || ++nodes > 512)
            throw new InvalidDataException("Canonical stack depth or node count exceeds its limit");
        switch (reader.ReadByte("canonical stack type"))
        {
            case 0x00:
                return;
            case 0x20:
                if (reader.ReadByte("canonical stack boolean") > 1)
                    throw new InvalidDataException("Invalid canonical stack boolean");
                return;
            case 0x21:
                {
                    var integer = reader.ReadLengthPrefixedBytes(32, "canonical stack integer");
                    var value = new BigInteger(integer, isUnsigned: false, isBigEndian: false);
                    if (!value.ToByteArrayStandard().AsSpan().SequenceEqual(integer))
                        throw new InvalidDataException("Non-canonical stack integer");
                    return;
                }
            case 0x28:
                _ = reader.ReadLengthPrefixedBytes(1024, "canonical byte string");
                return;
            case 0x30:
                _ = reader.ReadLengthPrefixedBytes(1024, "canonical buffer");
                return;
            case 0x40:
            case 0x41:
                {
                    var count = reader.ReadCount(512, "canonical stack sequence");
                    for (var index = 0; index < count; index++)
                        ReadStackValue(ref reader, depth + 1, ref nodes);
                    return;
                }
            case 0x48:
                {
                    var count = reader.ReadCount(512, "canonical stack map");
                    HashSet<string>? seenKeys = count > 1 ? new HashSet<string>(count, StringComparer.Ordinal) : null;
                    for (var index = 0; index < count; index++)
                    {
                        var keyStart = reader.Offset;
                        var keyTag = reader.PeekByte("canonical stack map key type");
                        if (keyTag is not (0x20 or 0x21 or 0x28))
                            throw new InvalidDataException(
                                $"Canonical stack map key must be primitive, got 0x{keyTag:X2}");
                        ReadStackValue(ref reader, depth + 1, ref nodes);
                        if (seenKeys is not null
                            && !seenKeys.Add(Convert.ToHexString(reader.Slice(keyStart, reader.Offset - keyStart))))
                            throw new InvalidDataException("Duplicate key in canonical stack map");
                        ReadStackValue(ref reader, depth + 1, ref nodes);
                    }
                    return;
                }
            default:
                throw new InvalidDataException("Unknown canonical stack type");
        }
    }

    private static void WriteOptionalBytes(
        IBufferWriter<byte> writer,
        ReadOnlyMemory<byte>? value)
    {
        WriteByte(writer, value.HasValue ? (byte)1 : (byte)0);
        if (value.HasValue) WriteLengthPrefixedBytes(writer, value.Value.Span);
    }

    private static void WriteLengthPrefixedBytes(IBufferWriter<byte> writer, ReadOnlySpan<byte> value)
    {
        WriteUInt32(writer, checked((uint)value.Length));
        WriteBytes(writer, value);
    }

    private static void WriteByte(IBufferWriter<byte> writer, byte value)
    {
        writer.GetSpan(1)[0] = value;
        writer.Advance(1);
    }

    private static void WriteUInt16(IBufferWriter<byte> writer, ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(writer.GetSpan(sizeof(ushort)), value);
        writer.Advance(sizeof(ushort));
    }

    private static void WriteUInt32(IBufferWriter<byte> writer, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(writer.GetSpan(sizeof(uint)), value);
        writer.Advance(sizeof(uint));
    }

    private static void WriteBytes(IBufferWriter<byte> writer, ReadOnlySpan<byte> value)
    {
        value.CopyTo(writer.GetSpan(value.Length));
        writer.Advance(value.Length);
    }

    private ref struct EffectsReader
    {
        private readonly ReadOnlySpan<byte> _bytes;
        private int _offset;

        public EffectsReader(ReadOnlySpan<byte> bytes)
        {
            _bytes = bytes;
            _offset = 0;
        }

        public int Offset => _offset;

        public byte PeekByte(string field)
        {
            if (_offset >= _bytes.Length)
                throw new InvalidDataException($"Truncated {field}");
            return _bytes[_offset];
        }

        public ReadOnlySpan<byte> Slice(int start, int length) => _bytes.Slice(start, length);

        public byte ReadByte(string field) => ReadBytes(1, field)[0];

        public ushort ReadUInt16(string field)
            => BinaryPrimitives.ReadUInt16LittleEndian(ReadBytes(sizeof(ushort), field));

        public uint ReadUInt32(string field)
            => BinaryPrimitives.ReadUInt32LittleEndian(ReadBytes(sizeof(uint), field));

        public long ReadInt64(string field)
            => BinaryPrimitives.ReadInt64LittleEndian(ReadBytes(sizeof(long), field));

        public UInt160 ReadUInt160(string field) => new(ReadBytes(UInt160.Length, field));

        public UInt256 ReadUInt256(string field) => new(ReadBytes(UInt256.Length, field));

        public int ReadCount(int maximum, string field)
        {
            var count = ReadUInt32(field);
            if (count > maximum)
                throw new InvalidDataException($"{field} count {count} exceeds {maximum}");
            return (int)count;
        }

        public byte[] ReadLengthPrefixedBytes(int maximum, string field)
        {
            var length = ReadUInt32($"{field} length");
            if (length > maximum)
                throw new InvalidDataException($"{field} length {length} exceeds {maximum}");
            return ReadBytes((int)length, field).ToArray();
        }

        public ReadOnlyMemory<byte>? ReadOptionalBytes(int maximum, string field)
        {
            var present = ReadByte($"{field} presence");
            if (present == 0) return null;
            if (present == 1)
                return new ReadOnlyMemory<byte>(ReadLengthPrefixedBytes(maximum, field));
            throw new InvalidDataException($"Invalid {field} presence byte");
        }

        public ReadOnlySpan<byte> ReadBytes(int length, string field)
        {
            if (length < 0 || _offset > _bytes.Length - length)
                throw new InvalidDataException($"Truncated {field}");
            var value = _bytes.Slice(_offset, length);
            _offset += length;
            return value;
        }

        public void RequireMagic(ReadOnlySpan<byte> expected, string field)
        {
            if (!ReadBytes(expected.Length, field).SequenceEqual(expected))
                throw new InvalidDataException($"Invalid {field} magic");
        }

        public void EnsureEnd(string field)
        {
            if (_offset != _bytes.Length)
                throw new InvalidDataException($"{field} contains trailing bytes");
        }
    }
}
