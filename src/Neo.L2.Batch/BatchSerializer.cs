using System.Buffers.Binary;

namespace Neo.L2.Batch;

/// <summary>
/// Canonical, deterministic encoding for <see cref="L2BatchCommitment"/> and <see cref="PublicInputs"/>.
/// </summary>
/// <remarks>
/// All multi-byte integers are little-endian (matches Neo on-chain conventions). UInt160 / UInt256
/// are encoded as their 20- / 32-byte payloads. Proof bytes are length-prefixed (32-bit LE length).
/// <para>
/// The two layouts bind different boundaries, and only one of them is an L1 ABI. The commitment
/// header is the byte format <c>RollupHub.submitBatch</c> parses, so any change to it is a
/// breaking on-chain change. The 384-byte V2 public-inputs form is <em>never</em> transmitted to L1 —
/// the contract sees only its 32-byte digest, at commitment offset 284 — but it is still the exact
/// preimage the committee/sequencer signature is taken over
/// (<c>src/Neo.L2.Proving/Attestation/AttestationProver.cs:36-40</c>,
/// <c>src/Neo.L2.Proving/Optimistic/OptimisticProver.cs:81-83</c>), the digest recorded in every
/// durable witness artifact (<c>src/Neo.L2.Persistence/ProofWitnessStore.cs:1090-1091</c>), the
/// equality check that gates execution
/// (<c>src/Neo.L2.Executor/Witness/Sp1StatefulBatchExecutor.cs:271-272</c>), and the buffer the Rust
/// side rebuilds byte-for-byte (<c>bridge/neo-execution-core/src/hashing.rs</c>) <em>and</em> the
/// contract rebuilds from the header plus its three extra arguments — since the digest binds
/// <c>firstBlock</c>/<c>lastBlock</c>, a change to it is a breaking on-chain change too.
/// </para>
/// <para>
/// <b>L2BatchCommitment layout (321 + proofLen bytes):</b>
/// <code>
/// offset  size       field
/// 0       4          chainId (uint32)
/// 4       8          batchNumber (uint64)
/// 12      8          firstBlock (uint64)
/// 20      8          lastBlock (uint64)
/// 28      32         preStateRoot
/// 60      32         postStateRoot
/// 92      32         txRoot
/// 124     32         receiptRoot
/// 156     32         withdrawalRoot
/// 188     32         l2ToL1MessageRoot
/// 220     32         l2ToL2MessageRoot
/// 252     32         daCommitment
/// 284     32         publicInputHash
/// 316     1          proofType (byte)
/// 317     4          proofLen (int32)
/// 321     proofLen   proof bytes
/// </code>
/// </para>
/// <para>
/// <b>PublicInputs V2 layout (384 bytes, fixed):</b> V1 retains the historical 352-byte prefix;
/// V2 appends the exact forced-queue binding. L1 rejects non-empty forced counts through V1.
/// <code>
/// offset  size  field
/// 0       4     chainId (uint32)
/// 4       8     batchNumber (uint64)
/// 12      8     firstBlock (uint64)
/// 20      8     lastBlock (uint64)
/// 28      32    preStateRoot
/// 60      32    postStateRoot
/// 92      32    txRoot
/// 124     32    receiptRoot
/// 156     32    withdrawalRoot
/// 188     32    l2ToL1MessageRoot
/// 220     32    l2ToL2MessageRoot
/// 252     32    l1MessageHash
/// 284     32    daCommitment
/// 316     32    blockContextHash
/// 348     4     forcedInclusionCount (uint32)
/// 352     32    forcedQueueBinding
/// </code>
/// </para>
/// </remarks>
public static class BatchSerializer
{
    private const int ProofMaxBytes = 1 * 1024 * 1024; // 1 MiB cap matches NeoHub's defensive limit.

    /// <summary>Fixed-size portion of an <see cref="L2BatchCommitment"/> encoding.
    /// Includes the 4-byte proof length prefix (the proof bytes themselves are varbytes).
    /// Total = 4 + 8 + 8 + 8 + 9×32 + 1 + 4 = 321 bytes.</summary>
    public const int CommitmentFixedSize =
        4 +              // ChainId
        8 + 8 + 8 +      // BatchNumber, FirstBlock, LastBlock
        9 * 32 +         // 9× UInt256 roots/hashes
        1 +              // ProofType
        4;               // proof length prefix

    /// <summary>Maximum encoded size accepted by Decode, including the proof.</summary>
    public const int MaxCommitmentSize = CommitmentFixedSize + ProofMaxBytes;

    /// <summary>Historical 352-byte public-input domain without queue identity.</summary>
    public const int LegacyPublicInputsSize = PublicInputsSerializer.LegacySize;

    /// <summary>Current 384-byte V2 public-input domain including queue identity.</summary>
    public const int PublicInputsSize = PublicInputsSerializer.Size;

    /// <summary>
    /// Validate a commitment before encoding it.
    /// </summary>
    /// <remarks>
    /// Shared by every encoder that produces the canonical commitment bytes. The pooled
    /// encoder (<c>PooledBatchSerializer</c>) used to re-implement the layout with NO
    /// validation at all — no null guards, no 1 MiB proof cap, no proof-type range check —
    /// so two encoders of the same logical object had different validation strength. This
    /// method is the single source of truth; <see cref="Encode"/> and the pooled encoder
    /// both call it.
    /// </remarks>
    public static void Validate(L2BatchCommitment commitment)
    {
        ArgumentNullException.ThrowIfNull(commitment);
        // Defense-in-depth: all 9 root fields are UInt256 (reference type) — null in
        // any one would crash inside WriteUInt256's GetSpan(). Same iter-154/155/156
        // hashing-primitive null-guard pattern.
        ArgumentNullException.ThrowIfNull(commitment.PreStateRoot);
        ArgumentNullException.ThrowIfNull(commitment.PostStateRoot);
        ArgumentNullException.ThrowIfNull(commitment.TxRoot);
        ArgumentNullException.ThrowIfNull(commitment.ReceiptRoot);
        ArgumentNullException.ThrowIfNull(commitment.WithdrawalRoot);
        ArgumentNullException.ThrowIfNull(commitment.L2ToL1MessageRoot);
        ArgumentNullException.ThrowIfNull(commitment.L2ToL2MessageRoot);
        ArgumentNullException.ThrowIfNull(commitment.DACommitment);
        ArgumentNullException.ThrowIfNull(commitment.PublicInputHash);
        if (commitment.LastBlock < commitment.FirstBlock)
            throw new ArgumentException("LastBlock must be at least FirstBlock.", nameof(commitment));
        if (commitment.Proof.Length > ProofMaxBytes)
            throw new ArgumentException($"Proof bytes exceed maximum {ProofMaxBytes}", nameof(commitment));
        // Encode/Decode symmetry: Decode rejects ProofType bytes > Zk (iter 103). Refuse
        // to Encode bytes the round-trip would later fail on. Same iter-159 pattern as
        // OptimisticProofPayload / RiscVProofPayload size-cap symmetry.
        if (commitment.ProofType > ProofType.Zk)
            throw new ArgumentException(
                $"ProofType {(byte)commitment.ProofType} not in defined range [0..{(byte)ProofType.Zk}]",
                nameof(commitment));
    }

    /// <summary>Compute Hash256 of the complete canonical commitment, including its proof bytes.</summary>
    public static UInt256 ComputeCommitmentHash(L2BatchCommitment commitment)
    {
        Validate(commitment);
        var length = checked(CommitmentFixedSize + commitment.Proof.Length);
        byte[]? rented = null;
        Span<byte> buffer = length <= 1024 ? stackalloc byte[length]
            : (rented = System.Buffers.ArrayPool<byte>.Shared.Rent(length)).AsSpan(0, length);
        try
        {
            WriteValidated(commitment, buffer);
            return new UInt256(Neo.Cryptography.Crypto.Hash256(buffer));
        }
        finally
        {
            if (rented is not null) System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>Encode <paramref name="commitment"/> to its canonical byte form.</summary>
    public static byte[] Encode(L2BatchCommitment commitment)
    {
        Validate(commitment);
        var buffer = new byte[checked(CommitmentFixedSize + commitment.Proof.Length)];
        WriteValidated(commitment, buffer);
        return buffer;
    }

    /// <summary>
    /// Write the canonical commitment into caller-owned storage and return the number
    /// of bytes written. Invalid inputs and short destinations leave the buffer untouched.
    /// </summary>
    public static int WriteTo(L2BatchCommitment commitment, Span<byte> destination)
    {
        Validate(commitment);
        int length = checked(CommitmentFixedSize + commitment.Proof.Length);
        if (destination.Length < length)
            throw new ArgumentException($"Commitment requires {length} bytes", nameof(destination));
        WriteValidated(commitment, destination[..length]);
        return length;
    }

    private static void WriteValidated(L2BatchCommitment commitment, Span<byte> span)
    {
        var pos = 0;

        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(pos, 4), commitment.ChainId); pos += 4;
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(pos, 8), commitment.BatchNumber); pos += 8;
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(pos, 8), commitment.FirstBlock); pos += 8;
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(pos, 8), commitment.LastBlock); pos += 8;

        WriteUInt256(span, ref pos, commitment.PreStateRoot);
        WriteUInt256(span, ref pos, commitment.PostStateRoot);
        WriteUInt256(span, ref pos, commitment.TxRoot);
        WriteUInt256(span, ref pos, commitment.ReceiptRoot);
        WriteUInt256(span, ref pos, commitment.WithdrawalRoot);
        WriteUInt256(span, ref pos, commitment.L2ToL1MessageRoot);
        WriteUInt256(span, ref pos, commitment.L2ToL2MessageRoot);
        WriteUInt256(span, ref pos, commitment.DACommitment);
        WriteUInt256(span, ref pos, commitment.PublicInputHash);

        span[pos++] = (byte)commitment.ProofType;
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(pos, 4), commitment.Proof.Length); pos += 4;

        commitment.Proof.Span.CopyTo(span.Slice(pos));
        pos += commitment.Proof.Length;

        if (pos != span.Length)
            throw new InvalidOperationException($"BatchSerializer internal length mismatch: pos={pos}, buf={span.Length}");
    }

    /// <summary>Decode a canonical byte form back to <see cref="L2BatchCommitment"/>.</summary>
    public static L2BatchCommitment Decode(ReadOnlySpan<byte> data)
        => DecodeCore(data, default);

    // Only for privately owned immutable records. The proof borrows its backing bytes.
    internal static L2BatchCommitment DecodeView(ReadOnlyMemory<byte> data)
        => DecodeCore(data.Span, data);

    private static L2BatchCommitment DecodeCore(ReadOnlySpan<byte> data, ReadOnlyMemory<byte> owner)
    {
        if (data.Length < CommitmentFixedSize)
            throw new ArgumentException($"Buffer too small: {data.Length} < {CommitmentFixedSize}", nameof(data));

        var pos = 0;
        var chainId = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4)); pos += 4;
        var batchNumber = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(pos, 8)); pos += 8;
        var firstBlock = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(pos, 8)); pos += 8;
        var lastBlock = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(pos, 8)); pos += 8;

        if (lastBlock < firstBlock)
            throw new InvalidDataException($"lastBlock ({lastBlock}) < firstBlock ({firstBlock}) in decoded commitment");

        var preStateRoot = ReadUInt256(data, ref pos);
        var postStateRoot = ReadUInt256(data, ref pos);
        var txRoot = ReadUInt256(data, ref pos);
        var receiptRoot = ReadUInt256(data, ref pos);
        var withdrawalRoot = ReadUInt256(data, ref pos);
        var l2ToL1MessageRoot = ReadUInt256(data, ref pos);
        var l2ToL2MessageRoot = ReadUInt256(data, ref pos);
        var daCommitment = ReadUInt256(data, ref pos);
        var publicInputHash = ReadUInt256(data, ref pos);

        // Validate ProofType byte is within the defined enum range. An untrusted decoder
        // input (corrupted L1 calldata, replayed older batch from a different version)
        // could carry an unknown discriminant — without this check it would propagate as
        // an undefined ProofType, and downstream `==` comparisons would silently treat it
        // as "not the expected one" rather than rejecting the batch outright.
        var proofTypeByte = data[pos++];
        if (proofTypeByte > (byte)ProofType.Zk)
            throw new InvalidDataException($"Unknown ProofType byte {proofTypeByte} (max {(byte)ProofType.Zk})");
        var proofType = (ProofType)proofTypeByte;

        var proofLen = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(pos, 4)); pos += 4;

        if (proofLen < 0 || proofLen > ProofMaxBytes)
            throw new InvalidDataException($"Invalid proof length {proofLen}");
        // Strict length match: trailing bytes after the proof would be silently ignored,
        // creating a malleability surface where the same logical commitment yields
        // different on-chain hashes if the L1 contract hashes the full calldata while
        // the L2 decoder strips trailing bytes. Same defensive pattern as
        // OptimisticProofPayload.Decode and DepositPayload.Decode.
        if (pos + proofLen != data.Length)
            throw new InvalidDataException(
                $"Buffer length mismatch: expected {pos + proofLen}, have {data.Length}");

        ReadOnlyMemory<byte> proof = owner.IsEmpty
            ? data.Slice(pos, proofLen).ToArray()
            : owner.Slice(pos, proofLen);

        return new L2BatchCommitment
        {
            ChainId = chainId,
            BatchNumber = batchNumber,
            FirstBlock = firstBlock,
            LastBlock = lastBlock,
            PreStateRoot = preStateRoot,
            PostStateRoot = postStateRoot,
            TxRoot = txRoot,
            ReceiptRoot = receiptRoot,
            WithdrawalRoot = withdrawalRoot,
            L2ToL1MessageRoot = l2ToL1MessageRoot,
            L2ToL2MessageRoot = l2ToL2MessageRoot,
            DACommitment = daCommitment,
            PublicInputHash = publicInputHash,
            ProofType = proofType,
            Proof = proof,
        };
    }

    /// <summary>Encode the current 384-byte V2 public-input domain.</summary>
    public static byte[] EncodePublicInputs(PublicInputs inputs) =>
        PublicInputsSerializer.Encode(inputs);

    /// <summary>Encode the historical 352-byte V1 domain explicitly.</summary>
    public static byte[] EncodePublicInputsV1(PublicInputs inputs) =>
        PublicInputsSerializer.EncodeV1(inputs);

    /// <summary>Decode a canonical <see cref="PublicInputs"/> byte form.</summary>
    public static PublicInputs DecodePublicInputs(ReadOnlySpan<byte> data)
    {
        if (data.Length is not (LegacyPublicInputsSize or PublicInputsSize))
            throw new ArgumentException(
                $"Buffer size {data.Length} is neither V1 {LegacyPublicInputsSize} nor V2 {PublicInputsSize}",
                nameof(data));

        var pos = 0;
        var chainId = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4)); pos += 4;
        var batchNumber = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(pos, 8)); pos += 8;
        var firstBlock = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(pos, 8)); pos += 8;
        var lastBlock = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(pos, 8)); pos += 8;
        if (lastBlock < firstBlock)
            throw new InvalidDataException($"lastBlock ({lastBlock}) < firstBlock ({firstBlock}) in decoded public inputs");

        var preStateRoot = ReadUInt256(data, ref pos);
        var postStateRoot = ReadUInt256(data, ref pos);
        var txRoot = ReadUInt256(data, ref pos);
        var receiptRoot = ReadUInt256(data, ref pos);
        var withdrawalRoot = ReadUInt256(data, ref pos);
        var l2ToL1MessageRoot = ReadUInt256(data, ref pos);
        var l2ToL2MessageRoot = ReadUInt256(data, ref pos);
        var l1MessageHash = ReadUInt256(data, ref pos);
        var daCommitment = ReadUInt256(data, ref pos);
        var blockContextHash = ReadUInt256(data, ref pos);
        var forcedInclusionCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4)); pos += 4;
        var forcedQueueBinding = data.Length == PublicInputsSize
            ? ReadUInt256(data, ref pos)
            : null;
        if (pos != data.Length)
            throw new InvalidDataException("Public-input buffer has trailing bytes");

        return new PublicInputs
        {
            ChainId = chainId,
            BatchNumber = batchNumber,
            FirstBlock = firstBlock,
            LastBlock = lastBlock,
            PreStateRoot = preStateRoot,
            PostStateRoot = postStateRoot,
            TxRoot = txRoot,
            ReceiptRoot = receiptRoot,
            WithdrawalRoot = withdrawalRoot,
            L2ToL1MessageRoot = l2ToL1MessageRoot,
            L2ToL2MessageRoot = l2ToL2MessageRoot,
            L1MessageHash = l1MessageHash,
            DACommitment = daCommitment,
            BlockContextHash = blockContextHash,
            ForcedInclusionCount = forcedInclusionCount,
            ForcedQueueBinding = forcedQueueBinding,
        };
    }

    private static void WriteUInt256(Span<byte> span, ref int pos, UInt256 value)
    {
        value.GetSpan().CopyTo(span.Slice(pos, 32));
        pos += 32;
    }

    private static UInt256 ReadUInt256(ReadOnlySpan<byte> span, ref int pos)
    {
        var slice = span.Slice(pos, 32);
        pos += 32;
        return new UInt256(slice);
    }
}
