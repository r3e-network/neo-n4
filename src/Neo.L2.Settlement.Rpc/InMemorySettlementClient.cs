using Neo.Cryptography;
using Neo.L2.Batch;

namespace Neo.L2.Settlement.Rpc;

/// <summary>
/// In-process settlement client for tests and devnets. A single lock protects
/// batch transitions, transaction history and each chain's finalized head.
/// </summary>
/// <remarks>
/// See doc.md §3.2, §7.5 and §15.1. Production nodes use <see cref="RpcSettlementClient"/>.
/// Repeating an active commitment returns its original transaction hash. After
/// reversion, the same height accepts another submission with a fresh window.
/// This model does not simulate governance authorization or gateway publication.
/// </remarks>
public sealed class InMemorySettlementClient
    : ISettlementClient, ISettlementBatchSnapshotClient, ISettlementTransactionStatusClient,
      ISettlementWindowFinalizer, ISettlementPendingBatchFinalizer
{
    /// <summary>Matches <c>OptimisticChallengeContract.DefaultWindowSeconds</c>.</summary>
    public const uint DefaultChallengeWindowSeconds = 3600;

    private readonly Lock _gate = new();
    private readonly Dictionary<(uint ChainId, ulong BatchNumber), Entry> _batches = [];
    private readonly Dictionary<uint, (ulong Number, UInt256 Root)> _heads = [];
    private readonly Dictionary<UInt256, SettlementTransactionStatus> _transactions = [];
    private readonly Func<long> _unixSecondsClock;

    private sealed record Entry(
        byte[] Encoded, UInt256 Digest, UInt256 TxHash, BatchStatus Status, long Deadline);

    /// <summary>Number of distinct batch heights tracked across all chains, including reverted slots.</summary>
    public int BatchCount { get { lock (_gate) return _batches.Count; } }

    /// <summary>Challenge-window length in seconds for new submissions.</summary>
    public uint ChallengeWindowSeconds { get; set; } = DefaultChallengeWindowSeconds;

    /// <summary>Construct with the system UTC clock, or an injected one for deterministic tests.</summary>
    public InMemorySettlementClient(Func<long>? unixSecondsClock = null)
    {
        _unixSecondsClock = unixSecondsClock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    /// <inheritdoc />
    public ValueTask<UInt256> SubmitBatchAsync(
        L2BatchCommitment commitment,
        PublicInputs publicInputs,
        CancellationToken cancellationToken = default)
        => SubmitAsync(commitment, publicInputs, false, cancellationToken);

    /// <inheritdoc />
    public ValueTask<UInt256> SubmitAndFinalizeBatchAsync(
        L2BatchCommitment commitment,
        PublicInputs publicInputs,
        CancellationToken cancellationToken = default)
        => SubmitAsync(commitment, publicInputs, true, cancellationToken);

    private ValueTask<UInt256> SubmitAsync(
        L2BatchCommitment commitment, PublicInputs publicInputs, bool finalize, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(commitment);
        ArgumentNullException.ThrowIfNull(publicInputs);
        ChainIdValidator.ValidateL2(commitment.ChainId);
        ArgumentOutOfRangeException.ThrowIfZero(commitment.BatchNumber);
        if (finalize && commitment.ProofType == ProofType.Optimistic)
            throw new InvalidOperationException("Optimistic batches require challenge-window finalization");

        var encoded = BatchSerializer.Encode(commitment);
        var digest = new UInt256(Crypto.Hash256(encoded));
        var key = (commitment.ChainId, commitment.BatchNumber);
        lock (_gate)
        {
            if (_batches.TryGetValue(key, out var entry) && entry.Status != BatchStatus.Reverted)
            {
                if (finalize && entry.Status == BatchStatus.Challengeable)
                    throw new InvalidOperationException("An open challenge window requires window finalization");
                if (entry.Digest != digest)
                    throw new InvalidOperationException(
                        $"batch ({key.ChainId}, {key.BatchNumber}) already submitted with a different commitment");
            }
            else
            {
                // Keep the original deterministic id for the first submission. Include
                // the previous id on re-entry so even identical retries after rollback
                // have a separate transaction history.
                var txHash = entry is null ? digest
                    : new UInt256(Crypto.Hash256([.. entry.TxHash.GetSpan(), .. digest.GetSpan()]));
                var deadline = finalize ? 0 : checked(_unixSecondsClock() + ChallengeWindowSeconds);
                entry = new Entry(encoded, digest, txHash, BatchStatus.Pending, deadline);
                _batches[key] = entry;
                _transactions[txHash] = SettlementTransactionStatus.Confirmed;
            }
            if (finalize && entry.Status != BatchStatus.Finalized)
                Transition(key, entry, BatchStatus.Finalized);
            return ValueTask.FromResult(new UInt256(entry.TxHash.GetSpan()));
        }
    }

    /// <inheritdoc />
    public ValueTask<UInt256> GetCanonicalStateRootAsync(uint chainId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            return ValueTask.FromResult(_heads.TryGetValue(chainId, out var head)
                ? new UInt256(head.Root.GetSpan()) : new UInt256());
    }

    /// <inheritdoc />
    public ValueTask<BatchStatus> GetBatchStatusAsync(
        uint chainId, ulong batchNumber, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            return ValueTask.FromResult(_batches.TryGetValue((chainId, batchNumber), out var entry)
                ? entry.Status : BatchStatus.Unknown);
    }

    /// <inheritdoc />
    public ValueTask<SettlementBatchSnapshot> GetBatchSnapshotAsync(
        uint chainId, ulong batchNumber, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ChainIdValidator.ValidateL2(chainId);
        ArgumentOutOfRangeException.ThrowIfZero(batchNumber);
        Entry? entry;
        lock (_gate)
            _batches.TryGetValue((chainId, batchNumber), out entry);
        // Transitions replace the entry. Its private canonical bytes stay immutable
        // while we materialize a detached commitment outside the lock.
        return ValueTask.FromResult(new SettlementBatchSnapshot(
            entry?.Status ?? BatchStatus.Unknown,
            entry is null || entry.Status == BatchStatus.Reverted ? null : BatchSerializer.Decode(entry.Encoded)));
    }

    /// <inheritdoc />
    public async ValueTask<L2BatchCommitment> GetBatchCommitmentAsync(
        uint chainId, ulong batchNumber, CancellationToken cancellationToken = default)
    {
        var snapshot = await GetBatchSnapshotAsync(chainId, batchNumber, cancellationToken).ConfigureAwait(false);
        return snapshot.Commitment
            ?? throw new InvalidDataException($"batch {chainId}/{batchNumber} has no recorded commitment");
    }

    /// <inheritdoc />
    public ValueTask<SettlementTransactionStatus> GetTransactionStatusAsync(
        UInt256 transactionHash, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(transactionHash);
        lock (_gate)
            return ValueTask.FromResult(_transactions.GetValueOrDefault(transactionHash, SettlementTransactionStatus.Unknown));
    }

    /// <summary>
    /// Simulate challenge, finalization or reversal. Revert the latest finalized
    /// batch only after its pending successor has been removed.
    /// </summary>
    public void AdvanceStatus(uint chainId, ulong batchNumber, BatchStatus next)
    {
        lock (_gate)
        {
            var key = (chainId, batchNumber);
            if (!_batches.TryGetValue(key, out var entry))
                throw new InvalidOperationException(
                    $"batch ({chainId}, {batchNumber}) is not recorded — call SubmitBatchAsync first");
            Transition(key, entry, next);
        }
    }

    private void Transition((uint ChainId, ulong BatchNumber) key, Entry entry, BatchStatus next)
    {
        var (chainId, number) = key;
        if (entry.Status == BatchStatus.Finalized && next == BatchStatus.Reverted)
        {
            if (!_heads.TryGetValue(chainId, out var tip) || tip.Number != number || number == 0)
                throw new InvalidOperationException("only the latest finalized batch can be reverted");
            if (number != ulong.MaxValue && _batches.TryGetValue((chainId, number + 1), out var successor)
                && successor.Status != BatchStatus.Reverted)
                throw new InvalidOperationException("revert newer pending batch first");
            _heads[chainId] = (number - 1, BatchSerializer.Decode(entry.Encoded).PreStateRoot);
        }
        else if (!IsValidTransition(entry.Status, next))
            throw new InvalidOperationException(
                $"illegal transition {entry.Status} → {next} for batch ({chainId}, {number})");

        _batches[key] = entry with { Status = next };
        // A later governance decision removes the finalized batch, but the
        // original submission transaction still succeeded on L1.
        if (next == BatchStatus.Reverted && entry.Status != BatchStatus.Finalized)
            _transactions[entry.TxHash] = SettlementTransactionStatus.Reverted;
        if (next == BatchStatus.Finalized && (!_heads.TryGetValue(chainId, out var head) || number > head.Number))
            _heads[chainId] = (number, BatchSerializer.Decode(entry.Encoded).PostStateRoot);
    }

    /// <inheritdoc />
    public ValueTask FinalizePendingBatchAsync(
        L2BatchCommitment recorded, PublicInputs publicInputs, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var encoded = RpcSettlementClient.EncodeSubmission(recorded, publicInputs);
        var key = (recorded.ChainId, recorded.BatchNumber);
        lock (_gate)
        {
            if (!_batches.TryGetValue(key, out var entry) || entry.Status != BatchStatus.Pending ||
                !entry.Encoded.AsSpan().SequenceEqual(encoded))
                throw new InvalidOperationException($"Pending batch {key.ChainId}/{key.BatchNumber} changed");
            Transition(key, entry, BatchStatus.Finalized);
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<bool> IsWindowExpiredAsync(
        uint chainId, ulong batchNumber, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
            return ValueTask.FromResult(_batches.TryGetValue((chainId, batchNumber), out var entry)
                && entry.Status == BatchStatus.Challengeable && _unixSecondsClock() > entry.Deadline);
    }

    /// <inheritdoc />
    public ValueTask FinalizeIfPastWindowAsync(
        uint chainId, ulong batchNumber, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var key = (chainId, batchNumber);
            if (!_batches.TryGetValue(key, out var entry) || entry.Status != BatchStatus.Challengeable)
                return ValueTask.CompletedTask;
            if (_unixSecondsClock() <= entry.Deadline)
                throw new InvalidOperationException($"challenge window still open for batch ({chainId}, {batchNumber})");
            Transition(key, entry, BatchStatus.Finalized);
            return ValueTask.CompletedTask;
        }
    }

    private static bool IsValidTransition(BatchStatus from, BatchStatus to) => (from, to) switch
    {
        (BatchStatus.Pending, BatchStatus.Challengeable) => true,
        (BatchStatus.Pending, BatchStatus.Finalized) => true,
        (BatchStatus.Pending, BatchStatus.Reverted) => true,
        (BatchStatus.Challengeable, BatchStatus.Finalized) => true,
        (BatchStatus.Challengeable, BatchStatus.Reverted) => true,
        _ => false,
    };
}
