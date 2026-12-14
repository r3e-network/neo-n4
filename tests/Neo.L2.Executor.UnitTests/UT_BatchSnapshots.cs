using Neo.L2.Persistence;
using System.IO;

namespace Neo.L2.Executor.UnitTests;

/// <summary>Batch inputs and commitments remain stable across extension callbacks.</summary>
/// <remarks>See <c>doc.md</c> §7.2, §7.3 and §8.1.</remarks>
[TestClass]
public class UT_BatchSnapshots
{
    private static BatchExecutionRequest Request(params ReadOnlyMemory<byte>[] transactions) => new()
    {
        ChainId = 1001,
        BatchNumber = 1,
        PreStateRoot = Hash(1),
        BlockContext = new BatchBlockContext
        {
            Network = 1001,
            L1FinalizedHeight = 55,
            FirstBlockTimestamp = 10,
            LastBlockTimestamp = 10,
            SequencerCommitteeHash = Hash(2),
        },
        BlockTimeline = transactions.Length == 0 ? [] :
            [new L2BatchBlock { BlockIndex = 3, BlockTimestamp = 10, TransactionCount = transactions.Length }],
        Transactions = transactions,
        L1MessagesConsumed = [],
    };

    private static UInt256 Hash(byte value)
    {
        var bytes = new byte[UInt256.Length];
        bytes[0] = value;
        return new UInt256(bytes);
    }

    private static void Reset(UInt256 hash)
    {
        var reader = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
        hash.Deserialize(ref reader);
    }

    [TestMethod]
    public async Task SealedInputs_RemainOwnedAcrossInboxAndExecutorCallbacks()
    {
        var batch = new Neo.L2.Batch.BatchBuilder(1001, 1, 3, Hash(1))
            .AddBlock(3, 10).AddTransaction(new byte[] { 17 })
            .ConsumeL1Message(InboxMessage()).WithBlockContext(Request().BlockContext).SealArtifact();
        var callbacks = new ReusingCallbacks();
        var executor = new ReferenceBatchExecutor(callbacks, new DerivedPostStateRootOracle(), callbacks);
        var first = await executor.ApplyBatchAsync(batch.ToExecutionRequest());
        var second = await executor.ApplyBatchAsync(batch.ToExecutionRequest());
        Assert.AreEqual(first, second);
        CollectionAssert.AreEqual(new byte[] { 17 }, batch.Transactions.Single().ToArray());
        Assert.AreEqual(InboxMessage(), batch.L1Messages.Single());
    }

    private sealed class ReusingCallbacks : ITransactionExecutor, IL1MessageProcessor
    {
        public ValueTask ApplyBatchAsync(uint chainId, IReadOnlyList<CrossChainMessage> messages,
            CancellationToken cancellationToken = default)
        {
            System.Runtime.InteropServices.MemoryMarshal.AsMemory(messages[0].Payload).Span.Clear();
            return ValueTask.CompletedTask;
        }

        public async ValueTask<TransactionExecutionResult> ExecuteAsync(ReadOnlyMemory<byte> serializedTx,
            BatchBlockContext batchContext, L2BlockContext blockContext, CancellationToken cancellationToken = default)
        {
            var result = await new ReferenceTransactionExecutor().ExecuteAsync(
                serializedTx, batchContext, blockContext, cancellationToken);
            System.Runtime.InteropServices.MemoryMarshal.AsMemory(serializedTx).Span.Clear();
            return result;
        }
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public async Task SmallBatch_UsesIndependentEmptyRootsAndValidatesChainBeforeInbox(int count)
    {
        var inbox = new PendingInbox(Task.CompletedTask);
        var executor = new ReferenceBatchExecutor(new ReferenceTransactionExecutor(), new DerivedPostStateRootOracle(), inbox);
        var request = count == 0 ? Request() : Request(new byte[] { 17 });
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => executor.ApplyBatchAsync(
            request with { ChainId = 0, L1MessagesConsumed = [InboxMessage()] }).AsTask());
        Assert.AreEqual(0, inbox.Calls);

        var result = await executor.ApplyBatchAsync(request);
        Assert.AreNotSame(UInt256.Zero, result.WithdrawalRoot);
        Assert.AreNotSame(result.WithdrawalRoot, result.L2ToL1MessageRoot);
        Assert.AreNotSame(result.L2ToL1MessageRoot, result.L2ToL2MessageRoot);
        Assert.AreNotSame(result.TxRoot, result.ReceiptRoot);
        Assert.AreEqual(UInt256.Zero, result.L2ToL2MessageRoot);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(6)]
    [DataRow(7)]
    [DataRow(8)]
    [DataRow(9)]
    [DataRow(33)]
    [DataRow(1025)]
    public async Task IncrementalCommitments_MatchFullTransactionAndReceiptTrees(int count)
    {
        var txs = new ReadOnlyMemory<byte>[count];
        var txHashes = new UInt256[count];
        var receipts = new UInt256[count];
        var random = new Random(1234);
        for (var i = 0; i < count; i++)
        {
            var tx = new byte[i % 97 + 1];
            random.NextBytes(tx);
            txs[i] = tx;
            var receipt = new Neo.L2.Executor.Receipts.Receipt
            {
                Success = true,
                GasConsumed = 0,
                StorageDeltaHash = new(),
                EventsHash = new(),
                TxHash = new UInt256(Neo.Cryptography.Crypto.Hash256(tx)),
            };
            txHashes[i] = receipt.TxHash;
            receipts[i] = new UInt256(Neo.Cryptography.Crypto.Hash256(receipt.EncodeHashData()));
        }
        var batch = new ReferenceBatchExecutor(new ReferenceTransactionExecutor(), new DerivedPostStateRootOracle());
        var result = await batch.ApplyBatchAsync(Request(txs));
        Assert.AreEqual(new Neo.L2.State.MerkleTree(txHashes).Root, result.TxRoot);
        Assert.AreEqual(new Neo.L2.State.MerkleTree(receipts).Root, result.ReceiptRoot);
    }

    private sealed class PendingInbox(Task ready) : IL1MessageProcessor
    {
        public int Calls { get; private set; }
        public ValueTask ApplyBatchAsync(uint chainId, IReadOnlyList<CrossChainMessage> messages,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return new(ready);
        }
    }

    private static CrossChainMessage InboxMessage() => new()
    {
        SourceChainId = 0,
        TargetChainId = 1001,
        Nonce = 1,
        Sender = new(),
        Receiver = new(),
        MessageType = MessageType.Deposit,
        Payload = new byte[] { 1 },
        MessageHash = new(),
    };

    [TestMethod]
    [DataRow("slice")]
    [DataRow("order")]
    [DataRow("pre-state")]
    [DataRow("committee")]
    public async Task PendingInbox_PreservesSubmittedBatch(string field)
    {
        var buffer = new byte[] { 0xff, 1, 2, 3, 0xff };
        ReadOnlyMemory<byte>[] transactions = [buffer.AsMemory(1, 2), buffer.AsMemory(3, 1)];
        var request = Request(transactions) with { L1MessagesConsumed = [InboxMessage()] };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inbox = new PendingInbox(gate.Task);
        var tx = new ReferenceTransactionExecutor();
        var oracle = new DerivedPostStateRootOracle();
        var expected = await new ReferenceBatchExecutor(tx, oracle, new PendingInbox(Task.CompletedTask))
            .ApplyBatchAsync(request);
        var pending = new ReferenceBatchExecutor(tx, oracle, inbox).ApplyBatchAsync(request);
        Assert.AreEqual(1, inbox.Calls);
        Assert.IsFalse(pending.IsCompleted);
        switch (field)
        {
            case "slice": buffer[2] = 7; break;
            case "order": Array.Reverse(transactions); break;
            case "pre-state": Reset(request.PreStateRoot); break;
            case "committee": Reset(request.BlockContext.SequencerCommitteeHash); break;
            default: Assert.Fail(); break;
        }
        gate.SetResult();
        Assert.AreEqual(expected, await pending);
    }

    [TestMethod]
    public async Task InvalidCommittee_StopsBeforeInbox()
    {
        var inbox = new PendingInbox(Task.CompletedTask);
        var executor = new ReferenceBatchExecutor(new ReferenceTransactionExecutor(), new DerivedPostStateRootOracle(), inbox);
        var request = Request();
        request = request with
        {
            BlockContext = request.BlockContext with { SequencerCommitteeHash = null! },
            L1MessagesConsumed = [InboxMessage()],
        };
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => executor.ApplyBatchAsync(request).AsTask());
        Assert.AreEqual(0, inbox.Calls);
    }

    private sealed class ReusingExecutor(bool overwriteContext) : ITransactionExecutor
    {
        private readonly ReferenceTransactionExecutor _inner = new();
        private UInt256? _previous;

        public async ValueTask<TransactionExecutionResult> ExecuteAsync(ReadOnlyMemory<byte> serializedTx,
            BatchBlockContext batchContext, L2BlockContext blockContext, CancellationToken cancellationToken = default)
        {
            Assert.AreEqual(Hash(2), batchContext.SequencerCommitteeHash);
            if (overwriteContext) Reset(batchContext.SequencerCommitteeHash);
            else if (_previous is not null) Reset(_previous);
            var result = await _inner.ExecuteAsync(serializedTx, batchContext, blockContext, cancellationToken);
            _previous = result.TxHash;
            return result;
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LaterTransaction_CannotChangeEarlierHashOrBatchContext(bool overwriteContext)
    {
        var request = Request(new byte[] { 1 }, new byte[] { 2 }, new byte[] { 3 });
        var oracle = new DerivedPostStateRootOracle();
        var expected = await new ReferenceBatchExecutor(new ReferenceTransactionExecutor(), oracle).ApplyBatchAsync(request);
        var actual = await new ReferenceBatchExecutor(new ReusingExecutor(overwriteContext), oracle).ApplyBatchAsync(request);
        Assert.AreEqual(Hash(2), request.BlockContext.SequencerCommitteeHash);
        Assert.AreEqual(expected, actual);
    }

    private sealed class ReusingOracle : IPostStateRootOracle, IBatchStateBinding<IPostStateRootOracle>
    {
        public UInt256 Result { get; } = Hash(3);
        public IPostStateRootOracle BindToBatch(IL2KeyValueStore source, IL2KeyValueStore staged) => this;

        public ValueTask<UInt256> ResolveAsync(UInt256 preStateRoot, UInt256 receiptRoot, BatchBlockContext blockContext,
            CancellationToken cancellationToken = default)
        {
            Reset(preStateRoot);
            Reset(blockContext.SequencerCommitteeHash);
            if (receiptRoot.Equals(UInt256.Zero)) return new(new UInt256());
            Reset(receiptRoot);
            return new(Result);
        }
    }

    [TestMethod]
    public async Task StateOracle_CannotChangeReceiptOrReturnedRoot()
    {
        var request = Request(new byte[] { 1 });
        var tx = new ReferenceTransactionExecutor();
        var expected = await new ReferenceBatchExecutor(tx, new DerivedPostStateRootOracle()).ApplyBatchAsync(request);
        var oracle = new ReusingOracle();
        var actual = await new ReferenceBatchExecutor(tx, oracle).ApplyBatchAsync(request);
        Reset(oracle.Result);
        Assert.AreEqual(expected.ReceiptRoot, actual.ReceiptRoot);
        Assert.AreEqual(Hash(3), actual.PostStateRoot);
        Assert.AreEqual(Hash(1), request.PreStateRoot);
        Assert.AreEqual(Hash(2), request.BlockContext.SequencerCommitteeHash);
    }

    [TestMethod]
    public async Task ManagedPreflight_ValidatesOriginalRootEvenIfOracleReusesArguments()
    {
        using var state = new InMemoryKeyValueStore();
        var tx = new ApplicationEngineTransactionExecutor(state, ProtocolSettings.Default);
        var batch = new ReferenceBatchExecutor(tx, new ReusingOracle());
        var request = Request();
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => batch.ApplyBatchAsync(request).AsTask());
        Assert.AreEqual(Hash(1), request.PreStateRoot);
        Assert.AreEqual(Hash(2), request.BlockContext.SequencerCommitteeHash);
    }
}
