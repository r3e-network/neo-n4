using Neo.L2.Batch;
using Neo.L2.Messaging;
using Neo.L2.State;

namespace Neo.L2.Executor.Effects;

// doc.md §8 and §10.2 require the same receipt and event bindings at the native
// execution boundary and when rebuilding proofs from a finalized artifact.
internal static class CanonicalBatchEffectsValidator
{
    internal static (WithdrawalTree Withdrawals, L2Outbox Outbox) Validate(
        ExecutionPayloadV1 payload, BatchExecutionResult result, ReadOnlySpan<byte> encoded)
    {
        var effects = CanonicalBatchEffectsSerializer.Decode(encoded);
        if (effects.Transactions.Count != payload.Transactions.Count)
            throw new InvalidDataException("Effects transaction count differs from the execution payload");

        var receiptHashes = new UInt256[effects.Transactions.Count];
        var transactionHashes = new UInt256[effects.Transactions.Count];
        var allEvents = new List<CanonicalExecutionEvent>();
        var gasConsumed = 0L;
        for (var index = 0; index < effects.Transactions.Count; index++)
        {
            var transaction = effects.Transactions[index];
            try
            {
                transactionHashes[index] = TransactionHasher.Hash(payload.Transactions[index]);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidDataException($"Invalid transaction at index {index}", exception);
            }
            if (!transaction.Receipt.TxHash.Equals(transactionHashes[index]))
                throw new InvalidDataException($"Receipt transaction hash mismatch at index {index}");
            receiptHashes[index] = transaction.Receipt.Hash();
            try
            {
                gasConsumed = checked(gasConsumed + transaction.Receipt.GasConsumed);
            }
            catch (OverflowException exception)
            {
                throw new InvalidDataException("Batch gas total overflows Int64", exception);
            }
            foreach (var executionEvent in transaction.Events)
                allEvents.Add(executionEvent);
        }

        if (gasConsumed != result.GasConsumed
            || !StateRootCalculator.ComputeTxRoot(transactionHashes).Equals(result.TxRoot)
            || !StateRootCalculator.ComputeReceiptRoot(receiptHashes).Equals(result.ReceiptRoot))
        {
            throw new InvalidDataException("Effects do not bind the execution transaction, receipt, or gas commitment");
        }

        var derived = CanonicalNativeEffectsAdapter.Derive(payload.ChainId, allEvents);
        var withdrawals = new WithdrawalTree(payload.ChainId);
        foreach (var withdrawal in derived.Withdrawals)
            withdrawals.Add(withdrawal);
        if (!withdrawals.Root.Equals(result.WithdrawalRoot))
            throw new InvalidDataException("Recovered withdrawal root differs from the execution result");

        var outbox = new L2Outbox(payload.ChainId);
        foreach (var message in derived.Messages)
            outbox.Add(message);
        if (!outbox.L2ToL1Root.Equals(result.L2ToL1MessageRoot)
            || !outbox.L2ToL2Root.Equals(result.L2ToL2MessageRoot))
        {
            throw new InvalidDataException("Recovered outbound message roots differ from the execution result");
        }

        return (withdrawals, outbox);
    }
}
