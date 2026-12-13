using Neo.L2;
using Neo.L2.Messaging;
using Neo.L2.Persistence;

namespace Neo.Plugins.L2Rpc;

public sealed partial class InMemoryL2RpcStore
{
    private static void ValidateDepositTransition(DepositStatus current, DepositStatus next)
    {
        if ((current.ConsumedOnL2 && !next.ConsumedOnL2)
            || (current.IncludedInBatch.HasValue && current.IncludedInBatch != next.IncludedInBatch))
            throw new InvalidOperationException($"Cannot regress or reassign deposit {current.Nonce} without rollback");
    }

    UInt256? ISettlementProjection.GetFinalizedCommitmentHash(ulong batchNumber)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Another store can share this database. Catch stale projections before
        // lifecycle writes or callbacks. Publication still checks atomically.
        _latestGate.EnterReadLock();
        try
        {
            _batches.TryGetValue(batchNumber, out var entry);
            var stored = _proofs.Get(BuildBatchKey(batchNumber));
            if (entry is null ? stored is not null : !entry.Record.AsSpan().SequenceEqual(stored))
                throw new InvalidOperationException($"RPC batch {ChainId}/{batchNumber} changed in persistent storage");
            return entry?.Status == BatchStatus.Finalized ? entry.CopyDigest() : null;
        }
        finally { _latestGate.ExitReadLock(); }
    }

    void ISettlementProjection.RecordCommittedDeposits(
        uint chainId, IReadOnlyList<(ulong Nonce, ulong BatchNumber)> deposits)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (chainId != ChainId) throw new InvalidDataException("Committed deposits belong to another chain");
        ArgumentNullException.ThrowIfNull(deposits);
        lock (_depositGate)
        {
            var seen = new HashSet<ulong>();
            var updates = new List<DepositStatus>();
            var conditions = new List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?)>();
            var mutations = new List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?)>();
            foreach (var (nonce, batchNumber) in deposits)
            {
                if (batchNumber == 0 || !seen.Add(nonce))
                    throw new InvalidDataException($"Invalid or duplicate committed deposit {nonce}");
                var next = new DepositStatus(0, nonce, true, batchNumber);
                var found = _deposits.TryGetValue((0, nonce), out var current);
                if (found && current == next) continue;
                if (found) ValidateDepositTransition(current, next);
                var key = BuildDepositKey(0, nonce);
                conditions.Add((key, found ? EncodeDepositRecord(current) : (ReadOnlyMemory<byte>?)null));
                mutations.Add((key, EncodeDepositRecord(next)));
                updates.Add(next);
            }
            ApplyProjectionChanges(conditions, mutations);
            foreach (var update in updates) _deposits[(0, update.Nonce)] = update;
        }
    }

    void ISettlementProjection.RevertBatches(
        uint chainId, ulong firstBatchNumber, ulong lastBatchNumber,
        IReadOnlyList<FinalizedMessageProof> messages, IReadOnlyList<FinalizedWithdrawalProof> withdrawals)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (chainId != ChainId || firstBatchNumber == 0 || lastBatchNumber < firstBatchNumber)
            throw new InvalidDataException("Invalid settlement rollback range");
        _latestGate.EnterWriteLock();
        try
        {
            _proofGate.EnterWriteLock();
            try
            {
                lock (_depositGate)
                    RemoveRevertedRecords(firstBatchNumber, lastBatchNumber, messages, withdrawals);
            }
            finally { _proofGate.ExitWriteLock(); }
        }
        finally { _latestGate.ExitWriteLock(); }
    }

    private void RemoveRevertedRecords(
        ulong first, ulong last, IReadOnlyList<FinalizedMessageProof> messages,
        IReadOnlyList<FinalizedWithdrawalProof> withdrawals)
    {
        bool Reverted(ulong number) => number >= first && number <= last;

        var conditions = new List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?)>();
        var mutations = new List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?)>();
        void Delete(byte[] key, ReadOnlyMemory<byte> value)
        {
            conditions.Add((key, value));
            mutations.Add((key, null));
        }
        // A stale projection may have proof bytes or deposits but no cached batch.
        // Bind their deletion to the observed absence of a replacement as well.
        var unindexed = new HashSet<ulong>();
        void GuardAbsentBatch(ulong number)
        {
            if (_batches.ContainsKey(number) || !unindexed.Add(number)) return;
            conditions.Add((BuildBatchKey(number), null));
            conditions.Add((BuildBatchKey(number, RevertedBatchPrefix),
                _reverted.TryGetValue(number, out var marker) ? marker : (ReadOnlyMemory<byte>?)null));
        }
        void DeleteProof(byte[] key, ulong batchNumber, ReadOnlyMemory<byte> proof)
        {
            if (!Reverted(batchNumber)) throw new InvalidDataException("Proof is outside rollback range");
            GuardAbsentBatch(batchNumber);
            var stored = _proofs.Get(key);
            if (stored is null)
            {
                // A concurrent repair must not survive removal of the batch.
                conditions.Add((key, null));
                return;
            }
            if (!stored.AsSpan().SequenceEqual(proof.Span))
                throw new InvalidDataException("Stored proof conflicts with the quarantined artifact");
            Delete(key, stored);
        }

        foreach (var proof in messages)
        {
            var (leaf, bytes) = proof.ValidateAndEncode(ChainId);
            DeleteProof(BuildKey(MessageProofPrefix, leaf), proof.BatchNumber, bytes);
        }
        foreach (var proof in withdrawals)
        {
            var (leaf, bytes) = proof.ValidateAndEncode(ChainId);
            DeleteProof(BuildKey(WithdrawalProofPrefix, leaf), proof.BatchNumber, bytes);
        }
        var batches = new List<(ulong Number, byte[]? Marker)>();
        var deposits = new List<(uint, ulong)>();
        foreach (var (number, entry) in _batches)
        {
            if (!Reverted(number)) continue;
            Delete(BuildBatchKey(number), entry.Record);
            byte[]? marker = null;
            if (entry.Status != BatchStatus.Unknown)
            {
                marker = CreateReversionMarker(entry.Record);
                var markerKey = BuildBatchKey(number, RevertedBatchPrefix);
                conditions.Add((markerKey, null));
                mutations.Add((markerKey, marker));
            }
            batches.Add((number, marker));
        }
        foreach (var (key, status) in _deposits)
        {
            if (status.IncludedInBatch is not ulong number || !Reverted(number)) continue;
            GuardAbsentBatch(number);
            Delete(BuildDepositKey(status.SourceChainId, status.Nonce), EncodeDepositRecord(status));
            deposits.Add(key);
        }
        ApplyProjectionChanges(conditions, mutations);
        foreach (var key in deposits) _deposits.Remove(key);
        if (batches.Count == 0) return;
        foreach (var (number, marker) in batches)
        {
            _batches.Remove(number);
            if (marker is not null) _reverted[number] = marker;
        }
        RebuildLatest();
    }

    private void ApplyProjectionChanges(
        List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?)> conditions,
        List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?)> mutations)
    {
        if (mutations.Count == 0 && conditions.Count == 0) return;
        if (_proofs is not IAtomicL2KeyValueStore atomic)
            throw new InvalidOperationException("Settlement projection requires an atomic RPC store");
        if (!atomic.CompareExchangeBatch(conditions, mutations))
            throw new InvalidOperationException("RPC records changed during settlement projection");
    }
}
