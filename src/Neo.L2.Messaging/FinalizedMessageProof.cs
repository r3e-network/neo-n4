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
    public void Validate(uint? expectedChainId = null)
    {
        if (ChainId == 0 || BatchNumber == 0)
            throw new InvalidDataException("Finalized message proof chain and batch must be non-zero");
        if (expectedChainId.HasValue && ChainId != expectedChainId.Value)
            throw new InvalidDataException("Finalized message proof belongs to a different chain");
        ArgumentNullException.ThrowIfNull(Message);
        ArgumentNullException.ThrowIfNull(MessageRoot);
        ArgumentNullException.ThrowIfNull(Message.MessageHash);
        if (Message.SourceChainId != ChainId || Message.TargetChainId != L2Outbox.L1ChainId)
            throw new InvalidDataException("Finalized message proof has invalid L2→L1 routing");
        if (!MessageHasher.HashMessage(Message).Equals(Message.MessageHash))
            throw new InvalidDataException("Finalized message proof message hash mismatch");

        MerkleProof proof;
        try
        {
            proof = MerkleProofSerializer.Decode(Proof.Span);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException("Finalized message proof is not canonical", exception);
        }
        if (!proof.Leaf.Equals(Message.MessageHash)
            || !MerkleProofSerializer.Encode(proof).AsSpan().SequenceEqual(Proof.Span)
            || !proof.Verify(MessageRoot))
        {
            throw new InvalidDataException("Finalized message proof does not verify against its message root");
        }
    }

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
    public void Validate(uint? expectedChainId = null)
    {
        if (ChainId == 0 || BatchNumber == 0)
            throw new InvalidDataException("Finalized withdrawal proof chain and batch must be non-zero");
        if (expectedChainId.HasValue && ChainId != expectedChainId.Value)
            throw new InvalidDataException("Finalized withdrawal proof belongs to a different chain");
        ArgumentNullException.ThrowIfNull(Withdrawal);
        ArgumentNullException.ThrowIfNull(LeafHash);
        ArgumentNullException.ThrowIfNull(WithdrawalRoot);
        if (Withdrawal.ChainId != ChainId)
            throw new InvalidDataException("Finalized withdrawal proof chain id does not match withdrawal record");
        if (!MessageHasher.HashWithdrawal(Withdrawal).Equals(LeafHash))
            throw new InvalidDataException("Finalized withdrawal proof leaf hash mismatch");

        MerkleProof proof;
        try
        {
            proof = MerkleProofSerializer.Decode(Proof.Span);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException("Finalized withdrawal proof is not canonical", exception);
        }
        if (!proof.Leaf.Equals(LeafHash)
            || !MerkleProofSerializer.Encode(proof).AsSpan().SequenceEqual(Proof.Span)
            || !proof.Verify(WithdrawalRoot))
        {
            throw new InvalidDataException("Finalized withdrawal proof does not verify against its withdrawal root");
        }
    }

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
