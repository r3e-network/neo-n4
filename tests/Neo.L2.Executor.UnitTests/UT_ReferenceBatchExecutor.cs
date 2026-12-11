using System.Numerics;
using Neo.L2.Executor.Receipts;

namespace Neo.L2.Executor.UnitTests;

[TestClass]
public class UT_ReferenceBatchExecutor
{
    private static BatchBlockContext SampleContext() => new()
    {
        L1FinalizedHeight = 100,
        FirstBlockTimestamp = 1_700_000_000_000,
        LastBlockTimestamp = 1_700_000_005_000,
        SequencerCommitteeHash = UInt256.Parse("0x" + new string('1', 64)),
        Network = 0x4F454E,
    };

    private static IReadOnlyList<L2BatchBlock> SingleBlockTimeline(int transactionCount) => new[]
    {
        new L2BatchBlock { BlockIndex = 500, BlockTimestamp = 1_700_000_000_000, TransactionCount = transactionCount },
    };

    private sealed class StubL1MessageProcessor : IL1MessageProcessor
    {
        public List<CrossChainMessage> Applied { get; } = new();
        public ValueTask ApplyBatchAsync(
            uint chainId,
            IReadOnlyList<CrossChainMessage> messages,
            CancellationToken cancellationToken = default)
        {
            Applied.AddRange(messages);
            return ValueTask.CompletedTask;
        }
    }

    [TestMethod]
    public async Task EmptyBatch_ProducesAllZeroRootsExceptPostState()
    {
        var executor = new ReferenceBatchExecutor(
            new ReferenceTransactionExecutor(),
            new DerivedPostStateRootOracle());

        var result = await executor.ApplyBatchAsync(new BatchExecutionRequest
        {
            ChainId = 1001,
            BatchNumber = 1,
            PreStateRoot = UInt256.Zero,
            Transactions = Array.Empty<ReadOnlyMemory<byte>>(),
            L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
            BlockContext = SampleContext(),
            BlockTimeline = Array.Empty<L2BatchBlock>(),
        });

        Assert.AreEqual(UInt256.Zero, result.TxRoot);
        Assert.AreEqual(UInt256.Zero, result.ReceiptRoot);
        Assert.AreEqual(UInt256.Zero, result.WithdrawalRoot);
        Assert.AreEqual(UInt256.Zero, result.L2ToL1MessageRoot);
        Assert.AreEqual(UInt256.Zero, result.L2ToL2MessageRoot);
        Assert.AreEqual(0L, result.GasConsumed);
        // Post-state oracle hashes pre + receipt + ctx → non-zero even when receipt is zero.
        Assert.AreNotEqual(UInt256.Zero, result.PostStateRoot);
    }

    [TestMethod]
    public async Task SingleTransaction_ProducesNonZeroRoots()
    {
        var executor = new ReferenceBatchExecutor(
            new ReferenceTransactionExecutor(),
            new DerivedPostStateRootOracle());

        var result = await executor.ApplyBatchAsync(new BatchExecutionRequest
        {
            ChainId = 1001,
            BatchNumber = 1,
            PreStateRoot = UInt256.Zero,
            Transactions = new ReadOnlyMemory<byte>[] { new byte[] { 0xAA, 0xBB } },
            L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
            BlockContext = SampleContext(),
            BlockTimeline = SingleBlockTimeline(1),
        });

        Assert.AreNotEqual(UInt256.Zero, result.TxRoot);
        Assert.AreNotEqual(UInt256.Zero, result.ReceiptRoot);
    }

    [TestMethod]
    public async Task L1Messages_AppliedInOrder()
    {
        var processor = new StubL1MessageProcessor();
        var executor = new ReferenceBatchExecutor(
            new ReferenceTransactionExecutor(),
            new DerivedPostStateRootOracle(),
            processor);

        var msgs = new[]
        {
            new CrossChainMessage { SourceChainId = 0, TargetChainId = 1001, Nonce = 1, Sender = UInt160.Zero, Receiver = UInt160.Zero, MessageType = MessageType.Deposit, Payload = ReadOnlyMemory<byte>.Empty, MessageHash = UInt256.Parse("0x" + new string('1', 64)) },
            new CrossChainMessage { SourceChainId = 0, TargetChainId = 1001, Nonce = 2, Sender = UInt160.Zero, Receiver = UInt160.Zero, MessageType = MessageType.Deposit, Payload = ReadOnlyMemory<byte>.Empty, MessageHash = UInt256.Parse("0x" + new string('2', 64)) },
        };

        await executor.ApplyBatchAsync(new BatchExecutionRequest
        {
            ChainId = 1001,
            BatchNumber = 1,
            PreStateRoot = UInt256.Zero,
            Transactions = Array.Empty<ReadOnlyMemory<byte>>(),
            L1MessagesConsumed = msgs,
            BlockContext = SampleContext(),
            BlockTimeline = Array.Empty<L2BatchBlock>(),
        });

        Assert.AreEqual(2, processor.Applied.Count);
        Assert.AreEqual(1UL, processor.Applied[0].Nonce);
        Assert.AreEqual(2UL, processor.Applied[1].Nonce);
    }

    [TestMethod]
    public async Task TransactionEffects_PopulateBatchTrees()
    {
        // Construct a transaction whose hash we can predict, then attach effects to it.
        var txBytes = new ReadOnlyMemory<byte>(new byte[] { 0x10, 0x20, 0x30 });
        var txHash = new UInt256(Cryptography.Crypto.Hash256(txBytes.Span));

        var effects = UT_CanonicalNativeExecutionAdapter.OutboundEffects();

        var executor = new ReferenceBatchExecutor(
            new CanonicalEffectsExecutor(txHash, effects),
            new DerivedPostStateRootOracle());

        var result = await executor.ApplyBatchAsync(new BatchExecutionRequest
        {
            ChainId = 1099,
            BatchNumber = 1,
            PreStateRoot = UInt256.Zero,
            Transactions = new[] { txBytes },
            L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
            BlockContext = SampleContext(),
            BlockTimeline = SingleBlockTimeline(1),
        });

        Assert.AreNotEqual(UInt256.Zero, result.WithdrawalRoot);
        Assert.AreNotEqual(UInt256.Zero, result.L2ToL1MessageRoot);
        Assert.AreNotEqual(UInt256.Zero, result.L2ToL2MessageRoot);
    }

    private sealed class CanonicalEffectsExecutor(
        UInt256 txHash,
        Executor.Effects.CanonicalExecutionEffects effects) : ITransactionExecutor
    {
        public TransactionEffectsProfile EffectsProfile => TransactionEffectsProfile.CanonicalNativeV1;

        public ValueTask<TransactionExecutionResult> ExecuteAsync(
            ReadOnlyMemory<byte> serializedTx,
            BatchBlockContext batchContext,
            L2BlockContext blockContext,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new TransactionExecutionResult
            {
                TxHash = txHash,
                Receipt = new Receipt
                {
                    TxHash = txHash,
                    Success = true,
                    GasConsumed = 1,
                    StorageDeltaHash = effects.StorageHash,
                    EventsHash = effects.EventsHash,
                },
                Withdrawals = [],
                Messages = [],
                Effects = effects,
            });
    }

    [TestMethod]
    public async Task CanonicalNativeEffects_RejectReceiptMismatch()
    {
        var transactionHash = new UInt256(Cryptography.Crypto.Hash256(new byte[] { 0x44 }));
        var effects = UT_CanonicalNativeExecutionAdapter.OutboundEffects();
        var executor = new ReferenceBatchExecutor(
            new MismatchedCanonicalEffectsExecutor(transactionHash, effects, UInt256.Zero),
            new DerivedPostStateRootOracle());

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await executor.ApplyBatchAsync(new BatchExecutionRequest
            {
                ChainId = 1099,
                BatchNumber = 1,
                PreStateRoot = UInt256.Zero,
                Transactions = new ReadOnlyMemory<byte>[] { new byte[] { 0x44 } },
                L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
                BlockContext = SampleContext(),
                BlockTimeline = SingleBlockTimeline(1),
            }));

        StringAssert.Contains(exception.Message, "canonical effects do not match receipt");
    }

    private sealed class MismatchedCanonicalEffectsExecutor(
        UInt256 txHash,
        Executor.Effects.CanonicalExecutionEffects effects,
        UInt256 receiptEventsHash) : ITransactionExecutor
    {
        public TransactionEffectsProfile EffectsProfile => TransactionEffectsProfile.CanonicalNativeV1;

        public ValueTask<TransactionExecutionResult> ExecuteAsync(
            ReadOnlyMemory<byte> serializedTx,
            BatchBlockContext batchContext,
            L2BlockContext blockContext,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new TransactionExecutionResult
            {
                TxHash = txHash,
                Receipt = new Receipt
                {
                    TxHash = txHash,
                    Success = true,
                    GasConsumed = 1,
                    StorageDeltaHash = effects.StorageHash,
                    EventsHash = receiptEventsHash,
                },
                Withdrawals = [],
                Messages = [],
                Effects = effects,
            });
    }

    [TestMethod]
    public async Task Determinism_SameInputsProduceSameOutputs()
    {
        var executor = new ReferenceBatchExecutor(
            new ReferenceTransactionExecutor(),
            new DerivedPostStateRootOracle());

        BatchExecutionRequest Build() => new()
        {
            ChainId = 1001,
            BatchNumber = 5,
            PreStateRoot = UInt256.Parse("0x" + new string('a', 64)),
            Transactions = new ReadOnlyMemory<byte>[] { new byte[] { 1, 2 }, new byte[] { 3 } },
            L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
            BlockContext = SampleContext(),
            BlockTimeline = SingleBlockTimeline(2),
        };

        var r1 = await executor.ApplyBatchAsync(Build());
        var r2 = await executor.ApplyBatchAsync(Build());

        Assert.AreEqual(r1.TxRoot, r2.TxRoot);
        Assert.AreEqual(r1.ReceiptRoot, r2.ReceiptRoot);
        Assert.AreEqual(r1.PostStateRoot, r2.PostStateRoot);
    }

    [TestMethod]
    public async Task FailedTransaction_EffectsAreSuppressed()
    {
        // Regression: previously a failed transaction's emitted withdrawals + L2→* messages
        // were still added to the batch trees. Per L2 semantics, a failed tx reverts all
        // its state changes — including emitted effects. A buggy executor that leaks effects
        // from a failed tx would silently produce a withdrawal-tree commitment that doesn't
        // match the (correct) ReceiptRoot, surfacing only at L1 settlement when the
        // inclusion proof for the leaked withdrawal is checked against the user's actual
        // state (which never debited the funds).
        var receiptTx = new UInt256(Neo.Cryptography.Crypto.Hash256(new byte[] { 0x00 }));
        var withdrawal = new WithdrawalRequest
        {
            ChainId = 1U,
            EmittingContract = UInt160.Zero,
            L2Sender = UInt160.Parse("0x" + new string('a', 40)),
            L1Recipient = UInt160.Parse("0x" + new string('b', 40)),
            L2Asset = UInt160.Parse("0x" + new string('c', 40)),
            L1Asset = UInt160.Parse("0x" + new string('e', 40)),
            Amount = new BigInteger(1000),
            Nonce = 1,
        };

        var executor = new ReferenceBatchExecutor(
            new FailingExecutor(receiptTx, new[] { withdrawal }, Array.Empty<CrossChainMessage>()),
            new DerivedPostStateRootOracle());

        var result = await executor.ApplyBatchAsync(new BatchExecutionRequest
        {
            ChainId = 1001,
            BatchNumber = 1,
            PreStateRoot = UInt256.Zero,
            Transactions = new ReadOnlyMemory<byte>[] { new byte[] { 0x00 } },
            L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
            BlockContext = SampleContext(),
            BlockTimeline = SingleBlockTimeline(1),
        });

        Assert.AreEqual(UInt256.Zero, result.WithdrawalRoot, "failed tx must not leak withdrawals");
    }

    [TestMethod]
    public async Task ApplyBatch_NegativeOrOverflowingGas_FailsClosed()
    {
        var negativeExecutor = new StaticGasExecutor(-5);
        var batchExecutor = new ReferenceBatchExecutor(negativeExecutor, new DerivedPostStateRootOracle());
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await batchExecutor.ApplyBatchAsync(new BatchExecutionRequest
            {
                ChainId = 1001,
                BatchNumber = 1,
                PreStateRoot = UInt256.Zero,
                Transactions = new ReadOnlyMemory<byte>[] { new byte[] { 0x01 } },
                L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
                BlockContext = SampleContext(),
                BlockTimeline = SingleBlockTimeline(1),
            }));

        var overflowExecutor = new StaticGasExecutor(long.MaxValue - 1);
        var overflowBatchExecutor = new ReferenceBatchExecutor(overflowExecutor, new DerivedPostStateRootOracle());
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await overflowBatchExecutor.ApplyBatchAsync(new BatchExecutionRequest
            {
                ChainId = 1001,
                BatchNumber = 1,
                PreStateRoot = UInt256.Zero,
                Transactions = new ReadOnlyMemory<byte>[] { new byte[] { 0x01 }, new byte[] { 0x02 } },
                L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
                BlockContext = SampleContext(),
                BlockTimeline = SingleBlockTimeline(2),
            }));
    }

    private sealed class StaticGasExecutor(long gas) : ITransactionExecutor
    {
        public TransactionEffectsProfile EffectsProfile => TransactionEffectsProfile.ExecutorDeclared;
        public ValueTask<TransactionExecutionResult> ExecuteAsync(
            ReadOnlyMemory<byte> serializedTx,
            BatchBlockContext batchContext,
            L2BlockContext blockContext,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new TransactionExecutionResult
            {
                TxHash = new UInt256(Neo.Cryptography.Crypto.Hash256(serializedTx.Span)),
                Receipt = new Receipt
                {
                    TxHash = new UInt256(Neo.Cryptography.Crypto.Hash256(serializedTx.Span)),
                    Success = true,
                    GasConsumed = gas,
                    StorageDeltaHash = UInt256.Zero,
                    EventsHash = UInt256.Zero,
                },
                Withdrawals = [],
                Messages = [],
            });
    }

    private sealed class FailingExecutor : ITransactionExecutor
    {
        private readonly UInt256 _txHash;
        private readonly IReadOnlyList<WithdrawalRequest> _withdrawals;
        private readonly IReadOnlyList<CrossChainMessage> _messages;
        public FailingExecutor(UInt256 txHash, IReadOnlyList<WithdrawalRequest> w, IReadOnlyList<CrossChainMessage> m)
        { _txHash = txHash; _withdrawals = w; _messages = m; }

        public ValueTask<TransactionExecutionResult> ExecuteAsync(
            ReadOnlyMemory<byte> serializedTx, BatchBlockContext batchContext, L2BlockContext blockContext, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new TransactionExecutionResult
            {
                TxHash = _txHash,
                Receipt = new Receipt
                {
                    TxHash = _txHash,
                    Success = false,  // ← failed
                    GasConsumed = 100,
                    StorageDeltaHash = UInt256.Zero,
                    EventsHash = UInt256.Zero,
                },
                // Buggy executor leaks effects from a failed tx.
                Withdrawals = _withdrawals,
                Messages = _messages,
            });
    }

    [TestMethod]
    public async Task ApplyBatchAsync_BuggyTxExecutorReturnsNull_SurfacesContractViolation()
    {
        // Regression for iter 173: a buggy ITransactionExecutor that returns null would
        // propagate as a confusing NRE deep in the for loop. Now surfaced as
        // InvalidOperationException naming the contract method.
        var executor = new ReferenceBatchExecutor(
            new NullReturningTxExecutor(),
            new DerivedPostStateRootOracle());
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await executor.ApplyBatchAsync(new BatchExecutionRequest
            {
                ChainId = 1001,
                BatchNumber = 1,
                PreStateRoot = UInt256.Zero,
                Transactions = new ReadOnlyMemory<byte>[] { new byte[] { 0x01 } },
                L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
                BlockContext = SampleContext(),
                BlockTimeline = SingleBlockTimeline(1),
            }));
        StringAssert.Contains(ex.Message, "ExecuteAsync");
    }

    [TestMethod]
    public async Task ApplyBatchAsync_BuggyTxExecutorReturnsNullReceipt_SurfacesContractViolation()
    {
        // Pin ReferenceBatchExecutor.cs:71. iter-173's existing test covers the whole
        // TransactionExecutionResult being null; this test covers a non-null result
        // with a null Receipt sub-field — same callee-contract pattern, distinct path.
        var executor = new ReferenceBatchExecutor(
            new NullReceiptExecutor(),
            new DerivedPostStateRootOracle());
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(async () =>
            await executor.ApplyBatchAsync(new BatchExecutionRequest
            {
                ChainId = 1001,
                BatchNumber = 1,
                PreStateRoot = UInt256.Zero,
                Transactions = new ReadOnlyMemory<byte>[] { new byte[] { 0x01 } },
                L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
                BlockContext = SampleContext(),
                BlockTimeline = SingleBlockTimeline(1),
            }));
    }

    [TestMethod]
    public async Task ApplyBatchAsync_BuggyTxExecutorReturnsNullTxHash_SurfacesContractViolation()
    {
        // Pin ReferenceBatchExecutor.cs:72.
        var executor = new ReferenceBatchExecutor(
            new NullTxHashExecutor(),
            new DerivedPostStateRootOracle());
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(async () =>
            await executor.ApplyBatchAsync(new BatchExecutionRequest
            {
                ChainId = 1001,
                BatchNumber = 1,
                PreStateRoot = UInt256.Zero,
                Transactions = new ReadOnlyMemory<byte>[] { new byte[] { 0x01 } },
                L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
                BlockContext = SampleContext(),
                BlockTimeline = SingleBlockTimeline(1),
            }));
    }

    private sealed class NullReceiptExecutor : ITransactionExecutor
    {
        public ValueTask<TransactionExecutionResult> ExecuteAsync(
            ReadOnlyMemory<byte> serializedTx, BatchBlockContext batchContext, L2BlockContext blockContext, CancellationToken cancellationToken = default)
            => new ValueTask<TransactionExecutionResult>(new TransactionExecutionResult
            {
                TxHash = UInt256.Zero,
                Receipt = null!,
                Withdrawals = Array.Empty<WithdrawalRequest>(),
                Messages = Array.Empty<CrossChainMessage>(),
            });
    }

    private sealed class NullTxHashExecutor : ITransactionExecutor
    {
        public ValueTask<TransactionExecutionResult> ExecuteAsync(
            ReadOnlyMemory<byte> serializedTx, BatchBlockContext batchContext, L2BlockContext blockContext, CancellationToken cancellationToken = default)
            => new ValueTask<TransactionExecutionResult>(new TransactionExecutionResult
            {
                TxHash = null!,
                Receipt = new Neo.L2.Executor.Receipts.Receipt
                {
                    TxHash = UInt256.Zero,
                    Success = true,
                    GasConsumed = 1,
                    StorageDeltaHash = UInt256.Zero,
                    EventsHash = UInt256.Zero,
                },
                Withdrawals = Array.Empty<WithdrawalRequest>(),
                Messages = Array.Empty<CrossChainMessage>(),
            });
    }

    private sealed class NullReturningTxExecutor : ITransactionExecutor
    {
        public ValueTask<TransactionExecutionResult> ExecuteAsync(
            ReadOnlyMemory<byte> serializedTx, BatchBlockContext batchContext, L2BlockContext blockContext, CancellationToken cancellationToken = default)
            => new ValueTask<TransactionExecutionResult>((TransactionExecutionResult)null!);
    }

    [TestMethod]
    public void Constructor_RejectsNullTxExecutor()
    {
        // Pin ReferenceBatchExecutor.cs:30. Without it the first ExecuteAsync NREs with
        // no link to the bad ctor arg.
        var oracle = new DerivedPostStateRootOracle();
        Assert.ThrowsExactly<ArgumentNullException>(
            () => new ReferenceBatchExecutor(null!, oracle));
    }

    [TestMethod]
    public void Constructor_RejectsNullPostStateRootOracle()
    {
        // Pin ReferenceBatchExecutor.cs:31.
        Assert.ThrowsExactly<ArgumentNullException>(
            () => new ReferenceBatchExecutor(new ReferenceTransactionExecutor(), null!));
    }

    [TestMethod]
    public async Task ApplyBatchAsync_RejectsNullRequest()
    {
        // Pin ReferenceBatchExecutor.cs:42.
        var executor = new ReferenceBatchExecutor(new ReferenceTransactionExecutor(), new DerivedPostStateRootOracle());
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(
            async () => await executor.ApplyBatchAsync(null!));
    }

    [TestMethod]
    public async Task DerivedPostStateRootOracle_RejectsNullPreStateRoot()
    {
        // Regression for iter 169: previously a null UInt256 input would NRE deep inside
        // GetSpan() with no link to the bad caller. Same iter-156 hashing-primitive
        // null-guard pattern, applied at the oracle's API boundary.
        var oracle = new DerivedPostStateRootOracle();
        var ctx = SampleContext();
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(
            async () => await oracle.ResolveAsync(null!, UInt256.Zero, ctx));
    }

    [TestMethod]
    public async Task DerivedPostStateRootOracle_RejectsNullReceiptRoot()
    {
        var oracle = new DerivedPostStateRootOracle();
        var ctx = SampleContext();
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(
            async () => await oracle.ResolveAsync(UInt256.Zero, null!, ctx));
    }

    [TestMethod]
    public async Task DerivedPostStateRootOracle_RejectsNullBlockContext()
    {
        var oracle = new DerivedPostStateRootOracle();
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(
            async () => await oracle.ResolveAsync(UInt256.Zero, UInt256.Zero, null!));
    }

    [TestMethod]
    public async Task ApplyBatchAsync_RejectsNullL1MessageEntry()
    {
        // Regression for iter 193: a null entry in L1MessagesConsumed would propagate
        // to _l1Processor.ApplyAsync with no clear "[index] is null" diagnostic. Now
        // surfaces at the source with the bad index.
        var executor = new ReferenceBatchExecutor(
            new ReferenceTransactionExecutor(),
            new DerivedPostStateRootOracle(),
            new NoopL1Processor());
        var ex = await Assert.ThrowsExactlyAsync<ArgumentException>(async () =>
            await executor.ApplyBatchAsync(new BatchExecutionRequest
            {
                ChainId = 1001,
                BatchNumber = 1,
                PreStateRoot = UInt256.Zero,
                Transactions = Array.Empty<ReadOnlyMemory<byte>>(),
                L1MessagesConsumed = new CrossChainMessage?[] { null }!,
                BlockContext = SampleContext(),
                BlockTimeline = Array.Empty<L2BatchBlock>(),
            }));
        StringAssert.Contains(ex.Message, "[0]");
    }

    private sealed class NoopL1Processor : IL1MessageProcessor
    {
        public ValueTask ApplyBatchAsync(
            uint chainId,
            IReadOnlyList<CrossChainMessage> messages,
            CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;
    }

    [TestMethod]
    public void Receipt_HashStableAcrossInstances()
    {
        Receipt Mk() => new()
        {
            TxHash = UInt256.Parse("0x" + new string('1', 64)),
            Success = true,
            GasConsumed = 1000,
            StorageDeltaHash = UInt256.Parse("0x" + new string('2', 64)),
            EventsHash = UInt256.Parse("0x" + new string('3', 64)),
        };
        Assert.AreEqual(Mk().Hash(), Mk().Hash());
    }

    [TestMethod]
    public void Receipt_Hash_RejectsNullTxHash()
    {
        // Pin Receipt.cs:36. Same iter-154+ hashing-primitive defense pattern. Without
        // the guard Hash() NREs inside TxHash.GetSpan().
        var bad = new Receipt
        {
            TxHash = null!,
            Success = true,
            GasConsumed = 1,
            StorageDeltaHash = UInt256.Zero,
            EventsHash = UInt256.Zero,
        };
        Assert.ThrowsExactly<ArgumentNullException>(() => bad.Hash());
    }

    [TestMethod]
    public void Receipt_Hash_RejectsNullStorageDeltaHash()
    {
        var bad = new Receipt
        {
            TxHash = UInt256.Zero,
            Success = true,
            GasConsumed = 1,
            StorageDeltaHash = null!,
            EventsHash = UInt256.Zero,
        };
        Assert.ThrowsExactly<ArgumentNullException>(() => bad.Hash());
    }

    [TestMethod]
    public void Receipt_Hash_RejectsNullEventsHash()
    {
        var bad = new Receipt
        {
            TxHash = UInt256.Zero,
            Success = true,
            GasConsumed = 1,
            StorageDeltaHash = UInt256.Zero,
            EventsHash = null!,
        };
        Assert.ThrowsExactly<ArgumentNullException>(() => bad.Hash());
    }

    private sealed class BlockContextCapturingExecutor : ITransactionExecutor
    {
        private readonly ReferenceTransactionExecutor _inner = new();

        public List<L2BlockContext> Observed { get; } = new();

        public ValueTask<TransactionExecutionResult> ExecuteAsync(
            ReadOnlyMemory<byte> serializedTx, BatchBlockContext batchContext, L2BlockContext blockContext, CancellationToken cancellationToken = default)
        {
            Observed.Add(blockContext);
            return _inner.ExecuteAsync(serializedTx, batchContext, blockContext, cancellationToken);
        }
    }

    [TestMethod]
    public async Task BlockTimeline_ExecutesEachTransactionUnderItsOwnBlock()
    {
        var capturing = new BlockContextCapturingExecutor();
        var executor = new ReferenceBatchExecutor(capturing, new DerivedPostStateRootOracle());

        await executor.ApplyBatchAsync(new BatchExecutionRequest
        {
            ChainId = 1001,
            BatchNumber = 1,
            PreStateRoot = UInt256.Zero,
            Transactions = new ReadOnlyMemory<byte>[] { new byte[] { 1 }, new byte[] { 2 }, new byte[] { 3 } },
            L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
            BlockContext = SampleContext(),
            BlockTimeline = new[]
            {
                new L2BatchBlock { BlockIndex = 500, BlockTimestamp = 1_700_000_000_000, TransactionCount = 2 },
                new L2BatchBlock { BlockIndex = 501, BlockTimestamp = 1_700_000_001_000, TransactionCount = 1 },
            },
        });

        Assert.AreEqual(3, capturing.Observed.Count);
        Assert.AreEqual(500UL, capturing.Observed[0].BlockIndex);
        Assert.AreEqual(1_700_000_000_000UL, capturing.Observed[0].BlockTimestamp);
        Assert.AreEqual(500UL, capturing.Observed[1].BlockIndex);
        Assert.AreEqual(1_700_000_000_000UL, capturing.Observed[1].BlockTimestamp);
        Assert.AreEqual(501UL, capturing.Observed[2].BlockIndex);
        Assert.AreEqual(1_700_000_001_000UL, capturing.Observed[2].BlockTimestamp);
    }

    [TestMethod]
    public async Task BlockTimeline_EmptyBlocksHostNoExecution()
    {
        // A zero-transaction block hosts no execution, so no transaction may inherit its
        // header: the cursor must skip straight to the next block carrying transactions.
        var capturing = new BlockContextCapturingExecutor();
        var executor = new ReferenceBatchExecutor(capturing, new DerivedPostStateRootOracle());

        await executor.ApplyBatchAsync(new BatchExecutionRequest
        {
            ChainId = 1001,
            BatchNumber = 1,
            PreStateRoot = UInt256.Zero,
            Transactions = new ReadOnlyMemory<byte>[] { new byte[] { 1 }, new byte[] { 2 } },
            L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
            BlockContext = SampleContext(),
            BlockTimeline = new[]
            {
                new L2BatchBlock { BlockIndex = 500, BlockTimestamp = 1_700_000_000_000, TransactionCount = 1 },
                new L2BatchBlock { BlockIndex = 501, BlockTimestamp = 1_700_000_001_000, TransactionCount = 0 },
                new L2BatchBlock { BlockIndex = 502, BlockTimestamp = 1_700_000_002_000, TransactionCount = 1 },
            },
        });

        CollectionAssert.AreEqual(
            new[] { 500UL, 502UL },
            capturing.Observed.Select(c => c.BlockIndex).ToArray());
    }

    [TestMethod]
    public async Task BlockTimeline_CountMismatch_FailsClosed()
    {
        var executor = new ReferenceBatchExecutor(new ReferenceTransactionExecutor(), new DerivedPostStateRootOracle());
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await executor.ApplyBatchAsync(new BatchExecutionRequest
            {
                ChainId = 1001,
                BatchNumber = 1,
                PreStateRoot = UInt256.Zero,
                Transactions = new ReadOnlyMemory<byte>[] { new byte[] { 1 }, new byte[] { 2 } },
                L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
                BlockContext = SampleContext(),
                BlockTimeline = new[]
                {
                    new L2BatchBlock { BlockIndex = 500, BlockTimestamp = 1_700_000_000_000, TransactionCount = 1 },
                },
            }));
        StringAssert.Contains(ex.Message, "but the batch carries 2");
    }

    [TestMethod]
    public async Task BlockTimeline_NonMonotonicTimestamps_FailsClosed()
    {
        var executor = new ReferenceBatchExecutor(new ReferenceTransactionExecutor(), new DerivedPostStateRootOracle());
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await executor.ApplyBatchAsync(new BatchExecutionRequest
            {
                ChainId = 1001,
                BatchNumber = 1,
                PreStateRoot = UInt256.Zero,
                Transactions = new ReadOnlyMemory<byte>[] { new byte[] { 1 }, new byte[] { 2 } },
                L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
                BlockContext = SampleContext(),
                BlockTimeline = new[]
                {
                    new L2BatchBlock { BlockIndex = 500, BlockTimestamp = 1_700_000_002_000, TransactionCount = 1 },
                    new L2BatchBlock { BlockIndex = 501, BlockTimestamp = 1_700_000_001_000, TransactionCount = 1 },
                },
            }));
        StringAssert.Contains(ex.Message, "precedes the previous block's");
    }

    [TestMethod]
    public async Task BlockTimeline_TimestampOutsideBlockContext_FailsClosed()
    {
        var executor = new ReferenceBatchExecutor(new ReferenceTransactionExecutor(), new DerivedPostStateRootOracle());
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await executor.ApplyBatchAsync(new BatchExecutionRequest
            {
                ChainId = 1001,
                BatchNumber = 1,
                PreStateRoot = UInt256.Zero,
                Transactions = new ReadOnlyMemory<byte>[] { new byte[] { 1 } },
                L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
                BlockContext = SampleContext(),
                BlockTimeline = new[]
                {
                    new L2BatchBlock { BlockIndex = 500, BlockTimestamp = 1_700_000_006_000, TransactionCount = 1 },
                },
            }));
        StringAssert.Contains(ex.Message, "outside the block context range");
    }

    [TestMethod]
    public async Task BlockTimeline_NonContiguousIndexes_FailsClosed()
    {
        var executor = new ReferenceBatchExecutor(new ReferenceTransactionExecutor(), new DerivedPostStateRootOracle());
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await executor.ApplyBatchAsync(new BatchExecutionRequest
            {
                ChainId = 1001,
                BatchNumber = 1,
                PreStateRoot = UInt256.Zero,
                Transactions = new ReadOnlyMemory<byte>[] { new byte[] { 1 }, new byte[] { 2 } },
                L1MessagesConsumed = Array.Empty<CrossChainMessage>(),
                BlockContext = SampleContext(),
                BlockTimeline = new[]
                {
                    new L2BatchBlock { BlockIndex = 500, BlockTimestamp = 1_700_000_000_000, TransactionCount = 1 },
                    new L2BatchBlock { BlockIndex = 502, BlockTimestamp = 1_700_000_001_000, TransactionCount = 1 },
                },
            }));
        StringAssert.Contains(ex.Message, "is not contiguous after");
    }
}
