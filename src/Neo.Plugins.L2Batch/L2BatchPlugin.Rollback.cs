using Neo.L2;
using Neo.L2.Batch;
using Neo.L2.ForcedInclusion;
using Neo.L2.Messaging;

namespace Neo.Plugins.L2;

/// <summary>The block feed was superseded by a settlement rollback.</summary>
/// <remarks>See doc.md §7.2 and §10.1. Hosts can replay the local ledger from <see cref="NextExpectedBlock"/>.</remarks>
public sealed class RevertedBatchException(ulong nextExpectedBlock)
    : InvalidOperationException($"Settlement reverted this batch. Replay from L2 block {nextExpectedBlock}.")
{
    /// <summary>First L2 block after the retained canonical prefix.</summary>
    public ulong NextExpectedBlock { get; } = nextExpectedBlock;
}

public sealed partial class L2BatchPlugin
{
    // Block ingestion owns _gate even while waiting for persistence. Reconciliation
    // must only take _branchGate, including when recovery runs during initial wiring.
    private readonly CallbackGate _branchGate = new("batch branch reconciliation");
    private BatchSealer? _building;
    private (BatchSealer Sealer, SealedBatch Batch)? _handoff;

    private void EnsureCurrentSealer(BatchSealer sealer)
    {
        var current = _sealer;
        if (!ReferenceEquals(sealer, current))
            throw new RevertedBatchException(current?.NextExpectedBlock ?? 1);
    }

    internal void ValidateHandoff(SealedBatch batch)
    {
        using (_branchGate.EnterLock())
        {
            if (_handoff is { } handoff && ReferenceEquals(handoff.Batch, batch))
                EnsureCurrentSealer(handoff.Sealer);
        }
    }

    internal void ValidateRollback(
        uint chainId, UInt256 targetRoot, SealedBatchCheckpoint? retained,
        IReadOnlyList<CrossChainMessage> reverted, IReadOnlyList<(ulong Nonce, UInt256 TxHash)> forced)
    {
        using (_branchGate.EnterScope())
        {
            if (retained is not null) BatchSealer.ValidateCheckpoint(retained);
            ValidateRollbackInputs(chainId, targetRoot, retained, reverted, forced);
        }
    }

    private void ValidateRollbackInputs(
        uint chainId, UInt256 targetRoot, SealedBatchCheckpoint? retained,
        IReadOnlyList<CrossChainMessage> reverted, IReadOnlyList<(ulong Nonce, UInt256 TxHash)> forced)
    {
        ChainIdValidator.ValidateL2(chainId);
        ArgumentNullException.ThrowIfNull(targetRoot);
        var previous = _sealer;
        if ((previous is not null && previous.ChainId != chainId)
            || (_settings.ChainId != 0 && _settings.ChainId != chainId)
            || (_inboxChainId is uint inbox && inbox != chainId)
            || (_forcedInclusionSource is not null && _forcedInclusionSource.ChainId != chainId))
            throw new InvalidDataException("rollback chain differs from the configured batch chain");
        if (retained is not null && !targetRoot.Equals(retained.PostStateRoot))
            throw new InvalidDataException("rollback target differs from the retained post-state root");
        if (_depositSource is not null and not IRevertibleL1MessageSource && reverted.Any(IsDeposit))
            throw new InvalidOperationException("The wired deposit source cannot restore reverted deposits");
        if (_messageRouter is not null and not IRevertibleL1MessageSource && reverted.Any(IsRouterCall))
            throw new InvalidOperationException("The wired router cannot restore reverted calls");
        if (forced.Count != 0 && _forcedInclusionSource is not IRevertibleForcedInclusionSource)
            throw new InvalidOperationException("Restoring reverted forced transactions requires a revertible forced-inclusion source");
    }

    internal void RestoreAfterRollback(
        uint chainId, UInt256 targetRoot, SealedBatchCheckpoint? retained,
        IReadOnlyList<CrossChainMessage> reverted, IReadOnlyList<(ulong Nonce, UInt256 TxHash)> forced)
    {
        using (_branchGate.EnterScope())
        {
            ValidateRollbackInputs(chainId, targetRoot, retained, reverted, forced);
            var previous = _sealer;

            // Validate the complete replacement before changing any reservation.
            var replacement = CreateSealer(chainId, targetRoot);
            replacement.RestoreCheckpoint(retained);
            var deposits = reverted.Where(IsDeposit).ToArray();
            var calls = reverted.Where(IsRouterCall).ToArray();
            if (forced.Count != 0)
                ((IRevertibleForcedInclusionSource)_forcedInclusionSource!).RestoreRevertedTransactions(chainId, forced);

            // An active block feed owns the builder until its callbacks finish. It
            // releases its reservations before the next feed can enter _gate.
            if (previous is not null && !ReferenceEquals(previous, _building))
                ReleaseAllL1Reservations(previous.UnacknowledgedMessages);
            if (deposits.Length != 0 && _depositSource is IRevertibleL1MessageSource source)
                source.RestoreRevertedMessages(chainId, deposits);
            if (calls.Length != 0 && _messageRouter is IRevertibleL1MessageSource router)
                router.RestoreRevertedMessages(chainId, calls);

            // During startup WithSealedBatchSink installs the recovered checkpoint itself.
            if (previous is not null) _sealer = replacement;
        }
    }
}
