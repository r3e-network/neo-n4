namespace Neo.L2;

/// <summary>Receives finalized L2 batch commitments from settlement reconciliation.</summary>
/// <remarks>See doc.md §14.1 and §15.1.</remarks>
public interface IFinalizedBatchSink
{
    /// <summary>Record a batch commitment whose settlement was finalized on L1.</summary>
    ValueTask PublishFinalizedBatchAsync(
        L2BatchCommitment commitment,
        CancellationToken cancellationToken = default);
}
