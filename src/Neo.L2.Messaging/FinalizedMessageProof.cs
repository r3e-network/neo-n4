using Neo.L2.State;

namespace Neo.L2.Messaging;

/// <summary>One canonical L2→L1 message and its finalized-batch inclusion proof.</summary>
/// <remarks>See <c>doc.md</c> §10.2. This is local proof supply, not destination-chain delivery.</remarks>
public sealed record FinalizedMessageProof
{
    /// <summary>Source L2 chain identifier.</summary>
    public required uint ChainId { get; init; }

    /// <summary>Finalized batch containing the message.</summary>
    public required ulong BatchNumber { get; init; }

    /// <summary>Complete canonical outbound message.</summary>
    public required CrossChainMessage Message { get; init; }

    /// <summary>Finalized batch L2→L1 message root.</summary>
    public required UInt256 MessageRoot { get; init; }

    /// <summary>Canonical <see cref="MerkleProofSerializer"/> bytes.</summary>
    public required ReadOnlyMemory<byte> Proof { get; init; }

    /// <summary>Validate chain routing, message identity, canonical proof bytes, and root binding.</summary>
    public void Validate(uint? expectedChainId = null) => ValidateAndEncode(expectedChainId);

    /// <summary>Return the verified leaf and canonical proof bytes, independent of caller-owned buffers.</summary>
    public (UInt256 Leaf, byte[] Bytes) ValidateAndEncode(uint? expectedChainId = null)
        => ValidateAndEncode(expectedChainId, MessageRoot, null);

    /// <summary>Bind the proof to a supplied batch root and optionally its position in execution order.</summary>
    public (UInt256 Leaf, byte[] Bytes) ValidateAndEncode(uint? expectedChainId, UInt256 expectedRoot, int? expectedIndex)
    {
        if (ChainId == 0 || BatchNumber == 0)
            throw new InvalidDataException("Finalized message proof chain and batch must be non-zero");
        if (expectedChainId.HasValue && ChainId != expectedChainId.Value)
            throw new InvalidDataException("Finalized message proof belongs to a different chain");
        ArgumentNullException.ThrowIfNull(Message);
        ArgumentNullException.ThrowIfNull(MessageRoot);
        ArgumentNullException.ThrowIfNull(expectedRoot);
        if (!expectedRoot.Equals(MessageRoot))
            throw new InvalidDataException("Finalized message proof root differs from the expected batch root");
        ArgumentNullException.ThrowIfNull(Message.MessageHash);
        if (Message.SourceChainId != ChainId || Message.TargetChainId != L2Outbox.L1ChainId)
            throw new InvalidDataException("Finalized message proof has invalid L2→L1 routing");
        L2Outbox.ValidateOutbound(Message);
        var leaf = MessageHasher.HashMessage(Message);
        if (!leaf.Equals(Message.MessageHash))
            throw new InvalidDataException("Finalized message proof message hash mismatch");

        return FinalizedProofValidation.Verify(Proof.Span, leaf, expectedRoot, "message", expectedIndex);
    }

    internal FinalizedMessageProof Snapshot() => this with
    {
        Message = Message.Snapshot(),
        MessageRoot = new UInt256(MessageRoot.GetSpan()),
        Proof = Proof.ToArray(),
    };

    /// <inheritdoc />
    public bool Equals(FinalizedMessageProof? other) => other is not null
        && ChainId == other.ChainId
        && BatchNumber == other.BatchNumber
        && Message.Equals(other.Message)
        && MessageRoot.Equals(other.MessageRoot)
        && Proof.Span.SequenceEqual(other.Proof.Span);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ChainId);
        hash.Add(BatchNumber);
        hash.Add(Message);
        hash.Add(MessageRoot);
        hash.AddBytes(Proof.Span);
        return hash.ToHashCode();
    }
}

internal static class FinalizedProofValidation
{
    internal static (UInt256 Leaf, byte[] Bytes) Verify(
        ReadOnlySpan<byte> bytes, UInt256 leaf, UInt256 root, string kind, int? expectedIndex)
    {
        MerkleProof proof;
        try
        {
            proof = MerkleProofSerializer.Decode(bytes);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException($"Finalized {kind} proof is not canonical", exception);
        }

        if (expectedIndex.HasValue && expectedIndex.Value != proof.LeafIndex)
            throw new InvalidDataException($"Finalized {kind} proof is out of order");

        // Persist the encoding of the decoded proof that verified, without rereading caller memory.
        var canonical = MerkleProofSerializer.Encode(proof);
        if (!proof.Leaf.Equals(leaf) || !canonical.AsSpan().SequenceEqual(bytes) || !proof.Verify(root))
            throw new InvalidDataException($"Finalized {kind} proof does not verify against its {kind} root");
        return (leaf, canonical);
    }
}

/// <summary>Idempotent destination for finalized canonical L2→L1 message proofs.</summary>
/// <remarks>See <c>doc.md</c> §10.2 and §14.1.</remarks>
public interface IFinalizedMessageProofSink
{
    /// <summary>Publish identical bytes idempotently and reject any conflicting replacement.</summary>
    ValueTask PublishAsync(
        FinalizedMessageProof proof,
        CancellationToken cancellationToken = default);
}

/// <summary>One canonical withdrawal request and its finalized-batch inclusion proof.</summary>
/// <remarks>See <c>doc.md</c> §11 and §14.1. This is local proof supply, not L1 execution.</remarks>
public sealed record FinalizedWithdrawalProof
{
    /// <summary>Source L2 chain identifier.</summary>
    public required uint ChainId { get; init; }

    /// <summary>Finalized batch containing the withdrawal.</summary>
    public required ulong BatchNumber { get; init; }

    /// <summary>Complete canonical withdrawal request.</summary>
    public required WithdrawalRequest Withdrawal { get; init; }

    /// <summary>Canonical leaf hash <see cref="MessageHasher.HashWithdrawal"/>.</summary>
    public required UInt256 LeafHash { get; init; }

    /// <summary>Finalized batch withdrawal tree root.</summary>
    public required UInt256 WithdrawalRoot { get; init; }

    /// <summary>Canonical <see cref="MerkleProofSerializer"/> bytes.</summary>
    public required ReadOnlyMemory<byte> Proof { get; init; }

    /// <summary>Validate chain identity, withdrawal leaf hash, canonical proof bytes, and root binding.</summary>
    public void Validate(uint? expectedChainId = null) => ValidateAndEncode(expectedChainId);

    /// <summary>Return the verified leaf and canonical proof bytes, independent of caller-owned buffers.</summary>
    public (UInt256 Leaf, byte[] Bytes) ValidateAndEncode(uint? expectedChainId = null)
        => ValidateAndEncode(expectedChainId, WithdrawalRoot, null);

    /// <summary>Bind the proof to a supplied batch root and optionally its position in execution order.</summary>
    public (UInt256 Leaf, byte[] Bytes) ValidateAndEncode(uint? expectedChainId, UInt256 expectedRoot, int? expectedIndex)
    {
        if (ChainId == 0 || BatchNumber == 0)
            throw new InvalidDataException("Finalized withdrawal proof chain and batch must be non-zero");
        if (expectedChainId.HasValue && ChainId != expectedChainId.Value)
            throw new InvalidDataException("Finalized withdrawal proof belongs to a different chain");
        ArgumentNullException.ThrowIfNull(Withdrawal);
        ArgumentNullException.ThrowIfNull(LeafHash);
        ArgumentNullException.ThrowIfNull(WithdrawalRoot);
        ArgumentNullException.ThrowIfNull(expectedRoot);
        if (!expectedRoot.Equals(WithdrawalRoot))
            throw new InvalidDataException("Finalized withdrawal proof root differs from the expected batch root");
        var snapshot = WithdrawalTree.Snapshot(Withdrawal);
        WithdrawalTree.ValidatePayout(snapshot, ChainId);
        var leaf = MessageHasher.HashWithdrawal(snapshot);
        if (!leaf.Equals(LeafHash))
            throw new InvalidDataException("Finalized withdrawal proof leaf hash mismatch");

        return FinalizedProofValidation.Verify(Proof.Span, leaf, expectedRoot, "withdrawal", expectedIndex);
    }

    internal FinalizedWithdrawalProof Snapshot() => this with
    {
        Withdrawal = WithdrawalTree.Snapshot(Withdrawal),
        LeafHash = new UInt256(LeafHash.GetSpan()),
        WithdrawalRoot = new UInt256(WithdrawalRoot.GetSpan()),
        Proof = Proof.ToArray(),
    };

    /// <inheritdoc />
    public bool Equals(FinalizedWithdrawalProof? other) => other is not null
        && ChainId == other.ChainId
        && BatchNumber == other.BatchNumber
        && Withdrawal.Equals(other.Withdrawal)
        && LeafHash.Equals(other.LeafHash)
        && WithdrawalRoot.Equals(other.WithdrawalRoot)
        && Proof.Span.SequenceEqual(other.Proof.Span);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ChainId);
        hash.Add(BatchNumber);
        hash.Add(Withdrawal);
        hash.Add(LeafHash);
        hash.Add(WithdrawalRoot);
        hash.AddBytes(Proof.Span);
        return hash.ToHashCode();
    }
}

/// <summary>Idempotent destination for finalized canonical L2→L1 withdrawal inclusion proofs.</summary>
/// <remarks>See <c>doc.md</c> §11 and §14.1.</remarks>
public interface IFinalizedWithdrawalProofSink
{
    /// <summary>Publish identical bytes idempotently and reject any conflicting replacement.</summary>
    ValueTask PublishWithdrawalProofAsync(
        FinalizedWithdrawalProof proof,
        CancellationToken cancellationToken = default);
}
