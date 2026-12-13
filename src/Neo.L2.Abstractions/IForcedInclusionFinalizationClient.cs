namespace Neo.L2;

/// <summary>
/// L1 write/read-back boundary that completes forced-inclusion consumption after settlement
/// finality.
/// </summary>
/// <remarks>
/// See doc.md §8.3 and §15.4. Verify the finalized transaction root, submit outstanding
/// <c>consume</c> calls with the persisted inclusion proofs and confirm consumption on L1.
/// </remarks>
public interface IForcedInclusionFinalizationClient
{
    /// <summary>
    /// Submit and confirm consumption of all forced-inclusion nonces committed by a finalized
    /// batch. Partial prior success must be safe to retry.
    /// </summary>
    ValueTask ConsumeAndConfirmAsync(
        uint chainId,
        ulong batchNumber,
        IReadOnlyList<ForcedInclusionConsumptionProof> proofs,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reconcile against the batch identity recovered from the durable witness. RollupHub
    /// clients compare the commitment fields, excluding the proof bytes. Adapters that
    /// only expose the finalized transaction root retain the chain and batch overload.
    /// </summary>
    ValueTask ConsumeAndConfirmAsync(
        L2BatchCommitment expected,
        IReadOnlyList<ForcedInclusionConsumptionProof> proofs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        return ConsumeAndConfirmAsync(expected.ChainId, expected.BatchNumber, proofs, cancellationToken);
    }
}

/// <summary>Canonical proof material for permissionless forced-inclusion consumption.</summary>
/// <remarks>See doc.md §15.4.</remarks>
public sealed record ForcedInclusionConsumptionProof
{
    /// <summary>Per-chain forced-inclusion nonce.</summary>
    public required ulong Nonce { get; init; }

    /// <summary>Zero-based transaction leaf index in the finalized batch transaction root.</summary>
    public required uint LeafIndex { get; init; }

    /// <summary>Canonical Neo transaction identifier of the forced transaction.</summary>
    public required UInt256 TxHash { get; init; }

    /// <summary>Merkle siblings from leaf to root.</summary>
    public required IReadOnlyList<UInt256> Siblings { get; init; }

    /// <inheritdoc />
    public bool Equals(ForcedInclusionConsumptionProof? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return Nonce == other.Nonce
            && LeafIndex == other.LeafIndex
            && TxHash.Equals(other.TxHash)
            && Siblings.SequenceEqual(other.Siblings);
    }

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Nonce);
        hash.Add(LeafIndex);
        hash.Add(TxHash);
        foreach (var sibling in Siblings) hash.Add(sibling);
        return hash.ToHashCode();
    }
}
