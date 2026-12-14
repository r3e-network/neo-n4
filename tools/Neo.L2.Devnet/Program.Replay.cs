using Neo.L2.Batch;
using Neo.L2.Executor;
using Neo.L2.Executor.Effects;
using Neo.L2.Executor.Receipts;
using Neo.L2.Executor.State;
using Sample.CounterChainExecutor;

namespace Neo.L2.Devnet;

internal static partial class Program
{
    private static BatchExecutionRequest CreateDemoRequest(
        uint chainId, ulong number, ulong block, UInt256 previous, BatchBlockContext context,
        ReadOnlyMemory<byte>[] transactions, IReadOnlyList<CrossChainMessage> inbox) => new()
        {
            ChainId = chainId,
            BatchNumber = number,
            PreStateRoot = previous,
            Transactions = transactions,
            L1MessagesConsumed = inbox,
            BlockContext = context,
            BlockTimeline =
        [
            new L2BatchBlock
            {
                BlockIndex = block,
                BlockTimestamp = context.FirstBlockTimestamp,
                TransactionCount = transactions.Length,
            },
        ],
        };

    // Reconstruct the sample workload in a private store, independent of the saved
    // commitments. The only native-mode transaction is an effect-free RET.
    private static async Task CheckDemoExecutionAsync(
        KeyedStateStore replay, string mode, L2BatchCommitment batch,
        BatchBlockContext context, ReadOnlyMemory<byte>[] transactions)
    {
        var number = batch.BatchNumber;
        ApplyMint(replay, GasL2, Alice, CreateDeposit(number).Amount);
        ApplyBurn(replay, GasL2, Alice, CreateWithdrawal(batch.ChainId, number).Amount);

        void Check(string field, UInt256 expected, UInt256 actual)
        {
            if (!expected.Equals(actual))
                throw new InvalidDataException($"Unexpected {field} for devnet batch {number}.");
        }

        if (mode is "riscv" or "neovm")
        {
            // Checking history must not require a VM host or write to its database.
            var hash = TransactionHasher.Hash(transactions.Single());
            Check("transaction root", hash, batch.TxRoot);
            Check("L2 to L1 message root", UInt256.Zero, batch.L2ToL1MessageRoot);
            Check("L2 to L2 message root", UInt256.Zero, batch.L2ToL2MessageRoot);
            Check("post-state root", replay.ComputeRoot(), batch.PostStateRoot);
            var receipt = new Receipt
            {
                TxHash = hash,
                GasConsumed = 0,
                Success = true,
                StorageDeltaHash = CanonicalExecutionEffects.Empty.StorageHash,
                EventsHash = CanonicalExecutionEffects.Empty.EventsHash,
            };
            Check("receipt root", receipt.Hash(), batch.ReceiptRoot);
            return;
        }

        ITransactionExecutor inner = mode == "counter"
            ? new CounterChainExecutor(batch.ChainId, new KeyedStateStoreAdapter(replay), GasL2)
            : new ReferenceTransactionExecutor();
        var executor = new ReferenceBatchExecutor(new DemoTransactionExecutor(inner), new KeyedStateRootOracle(replay));
        var result = await executor.ApplyBatchAsync(CreateDemoRequest(
            batch.ChainId, number, batch.FirstBlock, batch.PreStateRoot, context, transactions, []));
        Check("transaction root", result.TxRoot, batch.TxRoot);
        Check("receipt root", result.ReceiptRoot, batch.ReceiptRoot);
        Check("transaction withdrawal root", UInt256.Zero, result.WithdrawalRoot);
        Check("L2 to L1 message root", result.L2ToL1MessageRoot, batch.L2ToL1MessageRoot);
        Check("L2 to L2 message root", result.L2ToL2MessageRoot, batch.L2ToL2MessageRoot);
        Check("post-state root", result.PostStateRoot, batch.PostStateRoot);
    }
}
