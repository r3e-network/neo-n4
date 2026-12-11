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
    // Pillar 1.3: Anti-Censorship / Forced Inclusion (Internal Native Access)
    // =========================================================================

    /// <summary>
    /// Enqueue a forced transaction with full anti-censorship guarantees (doc.md §15.4).
    /// Stores transaction bytes, submitter, deadline, and collects GAS fee.
    /// </summary>
    public static ulong EnqueueForcedTransaction(uint chainId, byte[] transactionBytes, UInt256 transactionHash)
    {
        ExecutionEngine.Assert(chainId > 0, "chainId 0 reserved for L1");
        ExecutionEngine.Assert(transactionBytes.Length > 0, "transaction empty");
        ExecutionEngine.Assert(transactionBytes.Length <= MaxEncodedTxBytes, "tx too large");
        ExecutionEngine.Assert(!transactionHash.Equals(UInt256.Zero), "transaction hash zero");
        ExecutionEngine.Assert(IsActive(chainId), "chain inactive");
        AssertChainNotPaused(chainId);

        var txBytes = transactionBytes!;
        var computedHash = HashTransaction(txBytes);
        ExecutionEngine.Assert(computedHash.Equals(transactionHash), "txHash does not match encodedTx");

        var submitter = Runtime.Transaction.Sender;
        ExecutionEngine.Assert(submitter.IsValid && !submitter.IsZero && Runtime.CheckWitness(submitter),
            "transaction sender must sign the forced-inclusion request");
        var nowSec = (uint)(Runtime.Time / 1000u);
        var deadline = GetDeadlineSeconds();
        var deadlineUnixSec = nowSec + deadline;
        ExecutionEngine.Assert(deadlineUnixSec >= nowSec, "forced-inclusion deadline overflow");

        var tail = GetForcedTail(chainId);
        var payload = EncodeForcedEntry(submitter, transactionHash, txBytes, deadlineUnixSec);
        StoreForcedEntry(chainId, tail, payload);
        Storage.Put(ForcedTailKey(chainId), (BigInteger)(tail + 1));

        var fee = GetFee();
        if (fee > 0)
        {
            var pendingKey = PendingForcedFeeKey(submitter);
            ExecutionEngine.Assert(Storage.Get(pendingKey) == null, "forced fee transfer already in flight");
            Storage.Put(pendingKey, fee);
            ExecutionEngine.Assert((bool)GAS.Transfer(submitter, Runtime.ExecutingScriptHash, fee, null),
                "GAS fee transfer failed");
            ExecutionEngine.Assert(Storage.Get(pendingKey) == null, "forced fee callback did not complete");
        }

        OnForcedTransactionEnqueued(chainId, tail, submitter, transactionHash);
        return tail;
    }

    /// <summary>
    /// Mark the current forced-queue head as consumed after Merkle proof verification.
    /// </summary>
    public static void Consume(
        uint chainId,
        ulong batchNumber,
        ulong nonce,
        byte[][] siblings,
        ulong leafIndex)
    {
        ExecutionEngine.Assert(chainId > 0, "chainId 0 is reserved for L1");
        ExecutionEngine.Assert(nonce == GetForcedHead(chainId), "forced transaction queue order");
        var latestFinalized = GetLatestFinalizedBatchNumber(chainId);
        ExecutionEngine.Assert(batchNumber > 0 && batchNumber == latestFinalized,
            "consume must reference the latest finalized batch");
        ExecutionEngine.Assert(Storage.Get(BatchCommitmentKey(chainId, latestFinalized + 1)) == null,
            "cannot consume while a newer pending batch exists");
        ExecutionEngine.Assert(siblings != null, "siblings required");
        var proofSiblings = siblings!;
        ExecutionEngine.Assert(proofSiblings.Length <= MaxTransactionProofDepth, "proof too deep");

        var entry = Storage.Get(ForcedTxKey(chainId, nonce));
        ExecutionEngine.Assert(entry != null, "entry not found");
        var encodedEntry = (byte[])entry!;
        ValidateForcedEntryHeader(encodedEntry);
        var txHash = ReadUInt256(encodedEntry, 20);

        var key = ForcedConsumedKey(chainId, nonce);
        ExecutionEngine.Assert(Storage.Get(key) == null, "already consumed");
        Storage.Put(key, new byte[] { 1 });

        var commitment = Storage.Get(BatchCommitmentKey(chainId, batchNumber));
        ExecutionEngine.Assert(commitment != null, "batch not found");
        ExecutionEngine.Assert(GetBatchStatus(chainId, batchNumber) == StatusFinalized, "batch not finalized");
        var txRoot = (UInt256)ReadBytes((byte[])commitment!, OffsetTxRoot, 32);
        ExecutionEngine.Assert(!txRoot.Equals(UInt256.Zero), "batch has no transactions");
        ExecutionEngine.Assert(VerifyMerkleProof(txHash, txRoot, proofSiblings, leafIndex),
            "invalid forced-transaction proof");

        Storage.Put(ForcedHeadKey(chainId), (BigInteger)(nonce + 1));
        var countKey = BatchForcedCountKey(chainId, batchNumber);
        var rawCount = Storage.Get(countKey);
        ulong consumed = 0;
        if (rawCount != null) consumed = (ulong)(BigInteger)rawCount;
        Storage.Put(countKey, (BigInteger)(consumed + 1));
        OnForcedTxConsumed(chainId, nonce);
    }

    /// <summary>
    /// Report censorship when a forced transaction deadline has passed without inclusion.
    /// </summary>
    public static bool ReportCensorship(uint chainId, ulong nonce)
    {
        ExecutionEngine.Assert(!IsConsumed(chainId, nonce), "already consumed");
        var reportedKey = ForcedReportedKey(chainId, nonce);
        ExecutionEngine.Assert(Storage.Get(reportedKey) == null, "censorship already reported");
        var deadline = ReadForcedDeadline(chainId, nonce);
        var nowSec = (uint)(Runtime.Time / 1000u);
        if (nowSec < deadline) return false;

        Storage.Put(reportedKey, new byte[] { 1 });
        OnCensorshipReported(chainId, nonce);
        return true;
    }

    [Safe]
    public static byte[] GetForcedInclusion(uint chainId, ulong nonce)
    {
        return ReadForcedEntry(chainId, nonce);
    }

    [Safe]
    public static bool IsConsumed(uint chainId, ulong nonce)
    {
        return Storage.Get(ForcedConsumedKey(chainId, nonce)) != null;
    }

    [Safe]
    public static bool IsCensorshipReported(uint chainId, ulong nonce)
    {
        return Storage.Get(ForcedReportedKey(chainId, nonce)) != null;
    }

    [Safe]
    public static BigInteger GetFee()
    {
        var raw = Storage.Get(new byte[] { PrefixForcedFee });
        return raw == null ? 0 : (BigInteger)raw;
    }

    public static void SetFee(BigInteger fee)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        ExecutionEngine.Assert(fee >= 0, "fee must be non-negative");
        Storage.Put(new byte[] { PrefixForcedFee }, fee);
    }

    public static void OnNEP17Payment(UInt160 from, BigInteger amount, object? data)
    {
        ExecutionEngine.Assert(Runtime.CallingScriptHash == GAS.Hash, "only native GAS fees accepted");
        ExecutionEngine.Assert(from.IsValid && !from.IsZero && from == Runtime.Transaction.Sender,
            "fee payer must be transaction sender");
        var pendingKey = PendingForcedFeeKey(from);
        var expectedRaw = Storage.Get(pendingKey);
        ExecutionEngine.Assert(expectedRaw != null, "unsolicited GAS transfer rejected; use enqueueForcedTransaction()");
        var expectedFee = (BigInteger)expectedRaw!;
        ExecutionEngine.Assert(expectedFee > 0 && amount == expectedFee, "incorrect forced-inclusion fee");
        Storage.Delete(pendingKey);
    }

    public static void WithdrawFees(UInt160 recipient, BigInteger amount)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        WithdrawFeesInternal(recipient, amount);
    }

    private static void WithdrawFeesInternal(UInt160 recipient, BigInteger amount)
    {
        ExecutionEngine.Assert(recipient.IsValid && !recipient.IsZero, "invalid recipient");
        ExecutionEngine.Assert(amount > 0, "amount must be positive");
        var balance = GAS.BalanceOf(Runtime.ExecutingScriptHash);
        ExecutionEngine.Assert(balance >= amount, "insufficient fee balance");
        ExecutionEngine.Assert(GAS.Transfer(Runtime.ExecutingScriptHash, recipient, amount, null),
            "GAS fee withdrawal failed");
        OnFeesWithdrawn(recipient, amount);
    }

    [Safe]
    public static uint GetDeadlineSeconds()
    {
        var raw = Storage.Get(new byte[] { PrefixForcedDeadline });
        return raw == null ? DefaultDeadlineSeconds : (uint)(BigInteger)raw;
    }

    public static void SetDeadlineSeconds(uint seconds)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        ExecutionEngine.Assert(seconds >= MinDeadlineSeconds && seconds <= MaxDeadlineSeconds,
            "deadline out of range");
        Storage.Put(new byte[] { PrefixForcedDeadline }, (BigInteger)seconds);
    }

    private static byte[] EncodeForcedEntry(UInt160 sender, UInt256 txHash, byte[] tx, uint deadlineUnixSec)
    {
        var header = new byte[56];
        var s = (byte[])sender;
        for (var i = 0; i < 20; i++) header[i] = s[i];
        var h = (byte[])txHash;
        for (var i = 0; i < 32; i++) header[20 + i] = h[i];
        header[52] = (byte)tx.Length;
        header[53] = (byte)(tx.Length >> 8);
        header[54] = (byte)(tx.Length >> 16);
        header[55] = (byte)(tx.Length >> 24);
        var tail = new byte[4];
        tail[0] = (byte)deadlineUnixSec;
        tail[1] = (byte)(deadlineUnixSec >> 8);
        tail[2] = (byte)(deadlineUnixSec >> 16);
        tail[3] = (byte)(deadlineUnixSec >> 24);
        return header.Concat(tx).Concat(tail);
    }

    private static void StoreForcedEntry(uint chainId, ulong nonce, byte[] entry)
    {
        ExecutionEngine.Assert(entry.Length >= 60 && entry.Length <= 60 + MaxEncodedTxBytes,
            "entry size mismatch");
        var firstLength = entry.Length > MaxForcedEntryChunkBytes
            ? MaxForcedEntryChunkBytes
            : entry.Length;
        Storage.Put(ForcedTxKey(chainId, nonce), ReadBytes(entry, 0, firstLength));
        var offset = firstLength;
        for (var chunkIndex = 1; offset < entry.Length; chunkIndex++)
        {
            var remaining = entry.Length - offset;
            var length = remaining > MaxForcedEntryChunkBytes ? MaxForcedEntryChunkBytes : remaining;
            Storage.Put(ForcedTxChunkKey(chainId, nonce, chunkIndex), ReadBytes(entry, offset, length));
            offset += length;
        }
    }

    private static int ValidateForcedEntryHeader(byte[] entry)
    {
        ExecutionEngine.Assert(entry.Length >= 60, "entry malformed");
        var txLength = ReadUInt32(entry, 52);
        ExecutionEngine.Assert(txLength > 0 && txLength <= MaxEncodedTxBytes, "entry length mismatch");
        var fullLength = 60 + (int)txLength;
        var rootLength = fullLength > MaxForcedEntryChunkBytes ? MaxForcedEntryChunkBytes : fullLength;
        ExecutionEngine.Assert(entry.Length == rootLength, "entry length mismatch");
        return fullLength;
    }

    private static byte[] ReadForcedEntry(uint chainId, ulong nonce)
    {
        var raw = Storage.Get(ForcedTxKey(chainId, nonce));
        if (raw == null) return new byte[0];
        var first = (byte[])raw;
        var fullLength = ValidateForcedEntryHeader(first);
        if (first.Length == fullLength) return first;

        var entry = first;
        var offset = first.Length;
        for (var chunkIndex = 1; offset < fullLength; chunkIndex++)
        {
            var rawChunk = Storage.Get(ForcedTxChunkKey(chainId, nonce, chunkIndex));
            ExecutionEngine.Assert(rawChunk != null, "entry chunk missing");
            var chunk = (byte[])rawChunk!;
            var remaining = fullLength - offset;
            var expectedLength = remaining > MaxForcedEntryChunkBytes ? MaxForcedEntryChunkBytes : remaining;
            ExecutionEngine.Assert(chunk.Length == expectedLength, "entry chunk length mismatch");
            entry = entry.Concat(chunk);
            offset += chunk.Length;
        }
        return entry;
    }

    private static uint ReadForcedDeadline(uint chainId, ulong nonce)
    {
        var raw = Storage.Get(ForcedTxKey(chainId, nonce));
        ExecutionEngine.Assert(raw != null, "entry not found");
        var first = (byte[])raw!;
        var fullLength = ValidateForcedEntryHeader(first);
        if (first.Length == fullLength)
            return ReadUInt32(first, fullLength - 4);

        var remaining = fullLength - first.Length;
        var lastChunkIndex = (remaining + MaxForcedEntryChunkBytes - 1) / MaxForcedEntryChunkBytes;
        var priorOffset = first.Length + (lastChunkIndex - 1) * MaxForcedEntryChunkBytes;
        var expectedLastLen = fullLength - priorOffset;
        var rawLast = Storage.Get(ForcedTxChunkKey(chainId, nonce, lastChunkIndex));
        ExecutionEngine.Assert(rawLast != null, "entry chunk missing");
        var lastChunk = (byte[])rawLast!;
        ExecutionEngine.Assert(lastChunk.Length == expectedLastLen, "entry chunk length mismatch");
        if (lastChunk.Length >= 4)
            return ReadUInt32(lastChunk, lastChunk.Length - 4);

        var prevChunk = lastChunkIndex == 1
            ? first
            : (byte[])Storage.Get(ForcedTxChunkKey(chainId, nonce, lastChunkIndex - 1))!;
        var tail = prevChunk.Range(prevChunk.Length - (4 - lastChunk.Length), 4 - lastChunk.Length).Concat(lastChunk);
        return ReadUInt32(tail, 0);
    }

    private static UInt256 HashTransaction(byte[] tx)
    {
        ExecutionEngine.Assert(tx.Length <= 102400, "canonical transaction too large");
        var offset = 0;
        ExecutionEngine.Assert(ReadTransactionByte(tx, offset++) == 0, "unsupported transaction version");
        EnsureTransactionBytes(tx, offset, 4);
        offset += 4;
        var systemFee = ReadTransactionInt64(tx, offset);
        offset += 8;
        var networkFee = ReadTransactionInt64(tx, offset);
        offset += 8;
        EnsureTransactionBytes(tx, offset, 4);
        offset += 4;
        ExecutionEngine.Assert(systemFee >= 0 && networkFee >= 0 && systemFee <= long.MaxValue - networkFee,
            "invalid transaction fees");

        var packedCount = ReadTransactionCount(tx, offset, 16);
        var signerCount = (int)(packedCount & uint.MaxValue);
        offset = (int)(packedCount >> 32);
        ExecutionEngine.Assert(signerCount > 0, "transaction requires a signer");
        var signerOffsets = new int[signerCount];
        for (var index = 0; index < signerCount; index++)
        {
            for (var previous = 0; previous < index; previous++)
                ExecutionEngine.Assert(!TransactionFieldsEqual(tx, signerOffsets[previous], offset, 20),
                    "duplicate transaction signer");
            signerOffsets[index] = offset;
            offset = SkipTransactionSigner(tx, offset);
        }

        packedCount = ReadTransactionCount(tx, offset, 16 - signerCount);
        var attributeCount = (int)(packedCount & uint.MaxValue);
        offset = (int)(packedCount >> 32);
        var uniqueAttributes = 0;
        for (var index = 0; index < attributeCount; index++)
        {
            var packedAttribute = SkipTransactionAttribute(tx, offset, uniqueAttributes);
            uniqueAttributes = (int)(packedAttribute & uint.MaxValue);
            offset = (int)(packedAttribute >> 32);
        }

        packedCount = ReadTransactionCount(tx, offset, 65535);
        var scriptLength = (int)(packedCount & uint.MaxValue);
        offset = (int)(packedCount >> 32);
        ExecutionEngine.Assert(scriptLength > 0, "transaction script is empty");
        EnsureTransactionBytes(tx, offset, scriptLength);
        offset += scriptLength;
        var unsignedEnd = offset;

        packedCount = ReadTransactionCount(tx, offset, 16);
        var witnessCount = (int)(packedCount & uint.MaxValue);
        offset = (int)(packedCount >> 32);
        ExecutionEngine.Assert(witnessCount == signerCount, "transaction witness count mismatch");
        for (var index = 0; index < witnessCount; index++)
        {
            packedCount = ReadTransactionCount(tx, offset, 1024);
            var invocationLength = (int)(packedCount & uint.MaxValue);
            offset = (int)(packedCount >> 32);
            EnsureTransactionBytes(tx, offset, invocationLength);
            offset += invocationLength;
            packedCount = ReadTransactionCount(tx, offset, 1024);
            var verificationLength = (int)(packedCount & uint.MaxValue);
            offset = (int)(packedCount >> 32);
            EnsureTransactionBytes(tx, offset, verificationLength);
            offset += verificationLength;
        }
        ExecutionEngine.Assert(offset == tx.Length, "trailing transaction bytes");

        return (UInt256)CryptoLib.Sha256((ByteString)tx.Range(0, unsignedEnd));
    }

    private static bool TransactionFieldsEqual(byte[] tx, int leftOffset, int rightOffset, int length)
    {
        for (var index = 0; index < length; index++)
        {
            if (tx[leftOffset + index] != tx[rightOffset + index]) return false;
        }
        return true;
    }

    private static int SkipTransactionSigner(byte[] tx, int offset)
    {
        EnsureTransactionBytes(tx, offset, 20);
        offset += 20;
        var scopes = ReadTransactionByte(tx, offset++);
        ExecutionEngine.Assert((scopes & 0x0E) == 0 && ((scopes & 0x80) == 0 || scopes == 0x80),
            "invalid transaction witness scopes");
        if ((scopes & 0x10) != 0)
        {
            var packedCount = ReadTransactionCount(tx, offset, 16);
            var count = (int)(packedCount & uint.MaxValue);
            offset = (int)(packedCount >> 32);
            EnsureTransactionBytes(tx, offset, count * 20);
            offset += count * 20;
        }
        if ((scopes & 0x20) != 0)
        {
            var packedCount = ReadTransactionCount(tx, offset, 16);
            var count = (int)(packedCount & uint.MaxValue);
            offset = (int)(packedCount >> 32);
            EnsureTransactionBytes(tx, offset, count * 33);
            for (var index = 0; index < count; index++)
                ValidateTransactionPoint(tx, offset + index * 33);
            offset += count * 33;
        }
        if ((scopes & 0x40) != 0)
        {
            var packedCount = ReadTransactionCount(tx, offset, 16);
            var ruleCount = (int)(packedCount & uint.MaxValue);
            offset = (int)(packedCount >> 32);
            for (var index = 0; index < ruleCount; index++)
            {
                ExecutionEngine.Assert(ReadTransactionByte(tx, offset++) <= 1,
                    "invalid witness rule action");
                offset = SkipTransactionCondition(tx, offset, 3);
            }
        }
        return offset;
    }

    private static int SkipTransactionCondition(byte[] tx, int offset, int remainingDepth)
    {
        ExecutionEngine.Assert(remainingDepth > 0, "witness condition nesting too deep");
        var type = ReadTransactionByte(tx, offset++);
        if (type == 0x00)
        {
            ExecutionEngine.Assert(ReadTransactionByte(tx, offset++) <= 1,
                "invalid boolean witness condition");
            return offset;
        }
        if (type == 0x01)
            return SkipTransactionCondition(tx, offset, remainingDepth - 1);
        if (type == 0x02 || type == 0x03)
        {
            var packedCount = ReadTransactionCount(tx, offset, 16);
            var count = (int)(packedCount & uint.MaxValue);
            offset = (int)(packedCount >> 32);
            ExecutionEngine.Assert(count > 0, "empty witness condition children");
            for (var index = 0; index < count; index++)
                offset = SkipTransactionCondition(tx, offset, remainingDepth - 1);
            return offset;
        }
        if (type == 0x18 || type == 0x28)
        {
            EnsureTransactionBytes(tx, offset, 20);
            return offset + 20;
        }
        if (type == 0x19 || type == 0x29)
        {
            EnsureTransactionBytes(tx, offset, 33);
            ValidateTransactionPoint(tx, offset);
            return offset + 33;
        }
        ExecutionEngine.Assert(type == 0x20, "unknown witness condition type");
        return offset;
    }

    private static void ValidateTransactionPoint(byte[] tx, int offset)
    {
        ExecutionEngine.Assert(tx[offset] == 0x02 || tx[offset] == 0x03, "invalid secp256r1 point");
        Contract.CreateStandardAccount((ECPoint)ReadBytes(tx, offset, 33));
    }

    private static long SkipTransactionAttribute(byte[] tx, int offset, int uniqueAttributes)
    {
        var type = ReadTransactionByte(tx, offset++);
        var uniqueBit = 0;
        if (type == 0x01) uniqueBit = 1;
        else if (type == 0x11)
        {
            uniqueBit = 2;
            EnsureTransactionBytes(tx, offset, 8);
            offset += 8;
            var responseCode = ReadTransactionByte(tx, offset++);
            ExecutionEngine.Assert(
                responseCode == 0x00 || responseCode == 0x10 || responseCode == 0x12
                || responseCode == 0x14 || responseCode == 0x16 || responseCode == 0x18
                || responseCode == 0x1A || responseCode == 0x1C || responseCode == 0x1F
                || responseCode == 0xFF,
                "invalid oracle response code");
            var resultStart = offset;
            var packedCount = ReadTransactionCount(tx, offset, 65535);
            var resultLength = (int)(packedCount & uint.MaxValue);
            offset = (int)(packedCount >> 32);
            EnsureTransactionBytes(tx, offset, resultLength);
            offset += resultLength;
            ExecutionEngine.Assert(responseCode == 0 || offset == resultStart + 1,
                "non-success oracle response must have empty result");
        }
        else if (type == 0x20)
        {
            uniqueBit = 4;
            EnsureTransactionBytes(tx, offset, 4);
            offset += 4;
        }
        else if (type == 0x21)
        {
            EnsureTransactionBytes(tx, offset, 32);
            offset += 32;
        }
        else if (type == 0x22)
        {
            uniqueBit = 8;
            EnsureTransactionBytes(tx, offset, 1);
            offset += 1;
        }
        else ExecutionEngine.Assert(false, "unknown transaction attribute");
        ExecutionEngine.Assert(uniqueBit == 0 || (uniqueAttributes & uniqueBit) == 0,
            "duplicate non-repeatable transaction attribute");
        uniqueAttributes |= uniqueBit;
        return ((long)offset << 32) | (uint)uniqueAttributes;
    }

    private static long ReadTransactionCount(byte[] tx, int offset, int maximum)
    {
        var marker = ReadTransactionByte(tx, offset++);
        ulong value = marker;
        if (marker > 0xFC)
        {
            var byteCount = marker == 0xFD ? 2 : marker == 0xFE ? 4 : 8;
            EnsureTransactionBytes(tx, offset, byteCount);
            value = 0;
            for (var index = 0; index < byteCount; index++)
                value |= (ulong)ReadTransactionByte(tx, offset + index) << (index * 8);
            offset += byteCount;
            if (marker == 0xFD) ExecutionEngine.Assert(value >= 0xFD, "non-canonical transaction varint");
            else if (marker == 0xFE) ExecutionEngine.Assert(value > 65535, "non-canonical transaction varint");
            else ExecutionEngine.Assert(value > uint.MaxValue, "non-canonical transaction varint");
        }
        ExecutionEngine.Assert(value <= (ulong)maximum, "transaction collection exceeds limit");
        return ((long)offset << 32) | (uint)value;
    }

    private static long ReadTransactionInt64(byte[] tx, int offset)
    {
        EnsureTransactionBytes(tx, offset, 8);
        long value = 0;
        for (var index = 0; index < 8; index++)
            value |= (long)ReadTransactionByte(tx, offset + index) << (index * 8);
        return value;
    }

    private static byte ReadTransactionByte(byte[] tx, int offset)
    {
        ExecutionEngine.Assert(offset >= 0 && offset < tx.Length, "truncated transaction");
        return tx[offset];
    }

    private static void EnsureTransactionBytes(byte[] tx, int offset, int count)
    {
        ExecutionEngine.Assert(count >= 0, "negative transaction field length");
        ExecutionEngine.Assert(offset >= 0, "negative transaction offset");
        ExecutionEngine.Assert(offset <= tx.Length, "transaction offset exceeds input");
        ExecutionEngine.Assert(count <= tx.Length - offset, "transaction field exceeds remaining bytes");
    }

    private static void ConsumeForcedTransactionsInternal(uint chainId, uint count)
    {
        if (count == 0) return;
        var head = GetForcedHead(chainId);
        var tail = GetForcedTail(chainId);
        ExecutionEngine.Assert(head + count <= tail, "forced transaction queue underflow");
        var newHead = head + count;
        Storage.Put(ForcedHeadKey(chainId), (BigInteger)newHead);
        for (var nonce = head; nonce < newHead; nonce++)
        {
            Storage.Put(ForcedConsumedKey(chainId, nonce), new byte[] { 1 });
        }
        OnForcedTransactionsConsumed(chainId, head, count);
    }

    [Safe]
    public static ulong GetNextForcedNonce(uint chainId) => GetForcedHead(chainId);

    [Safe]
    public static ulong GetPendingForcedCount(uint chainId)
    {
        var head = GetForcedHead(chainId);
        var tail = GetForcedTail(chainId);
        return tail >= head ? tail - head : 0;
    }
}
