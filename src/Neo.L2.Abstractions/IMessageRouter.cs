namespace Neo.L2;

/// <summary>
/// L2-side cross-chain message router. Reads inbound messages from the L1 inbox queue and
/// publishes outbound messages destined for L1 or other L2s.
/// </summary>
/// <remarks>
/// See doc.md §10 (Neo Connect) and §15 (key flows). The L1 contract counterpart is
/// <c>NeoHub.SharedBridge</c>. Inbound dequeue is a reservation, not final consumption:
/// the batcher must confirm only after durable persistence or release after failure.
/// </remarks>
public interface IMessageRouter
{
    /// <summary>
    /// Reserve up to <paramref name="maxMessages"/> L1 → L2 inbox messages for the next batch.
    /// Reserved messages must not be returned again until they are released.
    /// </summary>
    /// <param name="chainId">L2 chain identifier of the calling node.</param>
    /// <param name="maxMessages">Upper bound on messages to fetch in this call.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<IReadOnlyList<CrossChainMessage>> DequeueL1MessagesAsync(
        uint chainId,
        int maxMessages,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Permanently consume exact reserved messages after their sealed batch is durable.
    /// Also used at startup to reconcile reservations from durable batch artifacts.
    /// </summary>
    void ConfirmL1MessagesConsumed(IReadOnlyList<CrossChainMessage> messages);

    /// <summary>Return exact reserved messages to the ready set after a failed seal.</summary>
    void ReleaseL1MessageReservations(IReadOnlyList<CrossChainMessage> messages);

    /// <summary>
    /// Persist outbound messages emitted during the current batch. The router computes
    /// <see cref="L2BatchCommitment.L2ToL1MessageRoot"/> and
    /// <see cref="L2BatchCommitment.L2ToL2MessageRoot"/> from the staged set when sealing.
    /// </summary>
    ValueTask EnqueueOutboundAsync(
        IReadOnlyList<CrossChainMessage> messages,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Produce a Merkle inclusion proof for <paramref name="messageHash"/> against a previously
    /// finalized batch root.
    /// </summary>
    /// <returns>The proof bytes, or <c>null</c> if the message is not yet in a finalized batch.</returns>
    ValueTask<ReadOnlyMemory<byte>?> GetMessageProofAsync(
        UInt256 messageHash,
        CancellationToken cancellationToken = default);
}
