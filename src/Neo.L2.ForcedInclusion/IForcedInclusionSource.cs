using System.Buffers.Binary;

namespace Neo.L2.ForcedInclusion;

/// <summary>
/// L2-side view of the L1 forced-inclusion queue defined in <c>NeoHub.RollupHub</c>.
/// See doc.md §15.4. Two consumers:
/// <list type="bullet">
///   <item><description><see cref="DrainForBatchAsync"/> feeds the batcher's forced-tx prepend:
///   <c>BatchSealer</c> takes a <c>forcedDrain</c> callback and prepends drained entries to the
///   start of each batch so a sequencer cannot silently exclude them. (The async source is adapted
///   to that synchronous callback by the orchestration / plugin wiring.)</description></item>
///   <item><description>A bounded <see cref="DrainAsync"/> drives <c>CensorshipDetector</c>, which
///   produces a <c>CensorshipReport</c> that an operator submits to
///   <c>RollupHub.reportCensorship</c>. Pausing requires governance or owner authorization. Slashing
///   is a separate governance action and requires finalized dBFT attribution evidence, so an
///   overdue entry cannot be used to frame an arbitrary committee member.</description></item>
/// </list>
/// </summary>
/// <remarks>See doc.md §8.3 and §15.4.</remarks>
public interface IForcedInclusionSource
{
    /// <summary>L2 chain identifier this source watches.</summary>
    uint ChainId { get; }

    /// <summary>
    /// Fetch the entries that the sequencer must include in the next batch in queue-nonce order.
    /// Deadlines signal overdue status but never reorder queue consumption. Implementations should
    /// cap the returned count to avoid unbounded batches.
    /// </summary>
    ValueTask<IReadOnlyList<ForcedInclusionEntry>> DrainAsync(int max, CancellationToken cancellationToken = default);

    /// <summary>
    /// Read the queue prefix for execution. RPC-backed sources verify the first
    /// returned nonce against the current RollupHub queue head.
    /// </summary>
    ValueTask<IReadOnlyList<ForcedInclusionEntry>> DrainForBatchAsync(
        int max, CancellationToken cancellationToken = default)
        => DrainAsync(max, cancellationToken);

    /// <summary>
    /// Confirm <paramref name="nonce"/> as consumed after L1 settlement finality and a successful
    /// permissionless <c>RollupHub.consume</c> read-back. The batcher must never call this while a
    /// batch is merely open, sealed, proved, submitted, or pending finality.
    /// </summary>
    ValueTask ConfirmConsumedAsync(ulong nonce, CancellationToken cancellationToken = default);

    /// <summary>
    /// Synchronize the local view after the settlement finalizer has confirmed every
    /// proof on L1. Retries after a partial acknowledgment must be idempotent.
    /// </summary>
    async ValueTask AcknowledgeFinalizedAsync(
        IReadOnlyList<ForcedInclusionConsumptionProof> proofs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proofs);
        foreach (var proof in proofs)
            await ConfirmConsumedAsync(proof.Nonce, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// True when any unconsumed entry has reached its deadline. This operator-status
    /// query can inspect the entire queue. CensorshipDetector checks a bounded prefix directly.
    /// Finalization safety does not come from a halt here — the batcher instead drains the queue
    /// at the start of every fresh batch and prepends the entries before any transaction,
    /// failing closed on a bad drain, so a censoring sequencer cannot skip a forced transaction
    /// (doc.md §15.4). Do not add a finalization halt keyed on this flag: it would stall healthy
    /// chains that simply have no overdue entries to report.
    /// </summary>
    ValueTask<bool> HasOverdueEntryAsync(uint nowUnixSeconds, CancellationToken cancellationToken = default);
}

/// <summary>Restore the queue identities of a branch removed by L1 governance.</summary>
/// <remarks>See doc.md §8.3 and §15.4. Recovery must be offline and idempotent.</remarks>
public interface IRevertibleForcedInclusionSource : IForcedInclusionSource
{
    /// <summary>Restore the original nonce and transaction hash before the rollback checkpoint is cleared.</summary>
    void RestoreRevertedTransactions(uint chainId, IReadOnlyList<(ulong Nonce, UInt256 TxHash)> transactions);
}

/// <summary>
/// One entry on the L1 forced-inclusion queue. Mirrors the canonical encoding in
/// <c>RollupHub.EncodeForcedEntry</c>: 20B sender + 32B txHash + 4B txLen + tx + 4B deadline.
/// </summary>
/// <remarks>See doc.md §15.4.</remarks>
public sealed record ForcedInclusionEntry
{
    /// <summary>Per-chain monotonic nonce.</summary>
    public required ulong Nonce { get; init; }

    /// <summary>L1 sender that posted the forced tx.</summary>
    public required UInt160 Sender { get; init; }

    /// <summary>Hash of the encoded transaction (matches the L2's tx hashing).</summary>
    public required UInt256 TxHash { get; init; }

    /// <summary>Canonical Neo-serialized transaction bytes the L2 must execute.</summary>
    public required ReadOnlyMemory<byte> SerializedTx { get; init; }

    /// <summary>Unix timestamp (seconds) by which the L2 must include this entry.</summary>
    public required uint DeadlineUnixSeconds { get; init; }

    // UInt160 and UInt256 support in-place deserialization. ReadOnlyMemory
    // can expose its backing array, so copy all three at ownership boundaries.
    internal ForcedInclusionEntry Snapshot() => this with
    {
        Sender = new UInt160(Sender.GetSpan()),
        TxHash = new UInt256(TxHash.GetSpan()),
        SerializedTx = SerializedTx.ToArray(),
    };

    // RollupHub.EncodeForcedEntry, read by RpcForcedInclusionSource.DecodeEntry.
    internal byte[] Encode()
    {
        var bytes = new byte[checked(60 + SerializedTx.Length)];
        Sender.GetSpan().CopyTo(bytes);
        TxHash.GetSpan().CopyTo(bytes.AsSpan(20));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(52), SerializedTx.Length);
        SerializedTx.Span.CopyTo(bytes.AsSpan(56));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(56 + SerializedTx.Length), DeadlineUnixSeconds);
        return bytes;
    }

    /// <inheritdoc />
    public bool Equals(ForcedInclusionEntry? other)
    {
        return other is not null
            && Nonce == other.Nonce
            && Sender.Equals(other.Sender)
            && TxHash.Equals(other.TxHash)
            && DeadlineUnixSeconds == other.DeadlineUnixSeconds
            && SerializedTx.Span.SequenceEqual(other.SerializedTx.Span);
    }

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Nonce);
        hash.Add(Sender);
        hash.Add(TxHash);
        hash.Add(DeadlineUnixSeconds);
        hash.AddBytes(SerializedTx.Span);
        return hash.ToHashCode();
    }
}
