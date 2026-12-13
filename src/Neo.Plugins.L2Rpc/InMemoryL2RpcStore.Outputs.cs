using Neo.L2;
using Neo.L2.Batch;
using Neo.L2.Messaging;
using Neo.L2.Persistence;

namespace Neo.Plugins.L2Rpc;

public sealed partial class InMemoryL2RpcStore
{
    /// <inheritdoc />
    public ValueTask PublishFinalizedOutputsAsync(
        L2BatchCommitment commitment,
        IReadOnlyList<FinalizedMessageProof> messages,
        IReadOnlyList<FinalizedWithdrawalProof> withdrawals,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(commitment);
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(withdrawals);
        if (commitment.ChainId != ChainId || commitment.BatchNumber == 0)
            throw new InvalidDataException("Invalid finalized RPC batch identity");

        // Validate against exactly what will be persisted. No caller-owned proof or root
        // is read again once the transaction starts.
        var encoded = EncodeBatchRecord(commitment, BatchStatus.Finalized);
        var batch = BatchSerializer.DecodeView(encoded.AsMemory(1));
        var proofs = new List<(byte[] Key, byte[] Bytes)>(checked(messages.Count + withdrawals.Count));
        FinalizedProofBatch.AppendMessages(ChainId, batch.BatchNumber, batch.L2ToL1MessageRoot, messages,
            static leaf => BuildKey(MessageProofPrefix, leaf), proofs, cancellationToken);
        FinalizedProofBatch.AppendWithdrawals(ChainId, batch.BatchNumber, batch.WithdrawalRoot, withdrawals,
            static leaf => BuildKey(WithdrawalProofPrefix, leaf), proofs, cancellationToken);

        _latestGate.EnterWriteLock();
        try
        {
            _batches.TryGetValue(batch.BatchNumber, out var existing);
            if (existing?.Status == BatchStatus.Finalized && !existing.Record.AsSpan().SequenceEqual(encoded))
                throw new InvalidOperationException($"Finalized batch {batch.BatchNumber} is immutable");
            _reverted.TryGetValue(batch.BatchNumber, out var marker);
            var publish = existing?.Status != BatchStatus.Finalized;
            CommitProofs(batch.BatchNumber, existing, marker, publish ? encoded : null, proofs, cancellationToken);
            if (publish)
            {
                _reverted.Remove(batch.BatchNumber);
                IndexBatch(batch, BatchStatus.Finalized, encoded);
            }
        }
        finally { _latestGate.ExitWriteLock(); }
        return ValueTask.CompletedTask;
    }

    private void StoreVerifiedProof(byte prefix, ulong number, UInt256 root, UInt256 leaf, byte[] bytes,
        CancellationToken cancellationToken)
    {
        _latestGate.EnterReadLock();
        try
        {
            _batches.TryGetValue(number, out var entry);
            if (_reverted.ContainsKey(number) || (entry is not null &&
                (entry.Status != BatchStatus.Finalized ||
                 !root.Equals(prefix == WithdrawalProofPrefix ? entry.Batch.WithdrawalRoot : entry.Batch.L2ToL1MessageRoot))))
                throw new InvalidDataException($"Proof does not match a finalized RPC batch at height {number}");

            // A standalone proof sink may have no batch index. Once either batch key is
            // present, only an atomic backend can guard the branch during a repair.
            if (_proofs is not IAtomicL2KeyValueStore && entry is null)
            {
                StoreProof(prefix, leaf, bytes, cancellationToken);
                return;
            }
            CommitProofs(number, entry, null, null, [(BuildKey(prefix, leaf), bytes)], cancellationToken);
        }
        finally { _latestGate.ExitReadLock(); }
    }

    // Caller holds the batch gate. Use the same lock order as rollback.
    private void CommitProofs(ulong number, BatchEntry? existing, byte[]? marker, byte[]? publication,
        List<(byte[] Key, byte[] Bytes)> proofs, CancellationToken cancellationToken)
    {
        if (_proofs is not IAtomicL2KeyValueStore atomic)
            throw new InvalidOperationException("Finalized output publication requires an atomic RPC store");
        ReadOnlyMemory<byte>? before = existing is null ? (ReadOnlyMemory<byte>?)null : existing.Record;
        ReadOnlyMemory<byte>? after = publication is null ? before : publication;
        ReadOnlyMemory<byte>? removed = marker is null ? (ReadOnlyMemory<byte>?)null : marker;
        _proofGate.EnterWriteLock();
        try
        {
            FinalizedProofBatch.Commit(atomic, proofs, cancellationToken,
            [
                (BuildBatchKey(number), before, after),
                (BuildBatchKey(number, RevertedBatchPrefix), removed, null),
            ]);
        }
        finally { _proofGate.ExitWriteLock(); }
    }
}
