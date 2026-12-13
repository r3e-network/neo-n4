namespace Neo.L2;

/// <summary>Restores inbound messages from a verified, quarantined L2 branch.</summary>
/// <remarks>See doc.md §10.1 and §15.1. Only settlement rollback may undo confirmation.</remarks>
public interface IRevertibleL1MessageSource
{
    /// <summary>Make the exact messages available again. Replaying the same rollback must be safe.</summary>
    void RestoreRevertedMessages(uint chainId, IReadOnlyList<CrossChainMessage> messages);
}
