using Neo.L2.Messaging;
using Neo.L2.Persistence;
using Neo.L2.State;

namespace Neo.Plugins.L2Rpc.UnitTests;

[TestClass]
public sealed class UT_FinalizedMessageProofStore
{
    private const uint ChainId = 1001;

    private static L2BatchCommitment SourceBatch(FinalizedMessageProof message, FinalizedWithdrawalProof payout) =>
        UT_L2RpcMethods.SampleBatch(1) with
        {
            L2ToL1MessageRoot = message.MessageRoot,
            WithdrawalRoot = payout.WithdrawalRoot,
        };

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AtomicOutputs_StaleRollbackCannotDeleteNewBranchProofs(bool hadMarker)
    {
        using var backing = new InMemoryKeyValueStore();
        using var current = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, backing);
        var message = CreateProof();
        var payout = CreateWithdrawalProof();
        var batch = SourceBatch(message, payout);
        if (hadMarker)
        {
            current.AddBatch(batch, BatchStatus.Pending);
            ((ISettlementProjection)current).RevertBatches(ChainId, 1, 1, [], []);
        }
        using var stale = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, backing);
        await current.PublishFinalizedOutputsAsync(batch, [message], [payout]);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            ((ISettlementProjection)stale).RevertBatches(ChainId, 1, 1, [message], [payout]));
        using var reopened = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, backing);
        Assert.AreEqual(batch, reopened.GetBatch(1));
        Assert.IsNotNull(reopened.GetMessageProof(message.Message.MessageHash));
        Assert.IsNotNull(reopened.GetWithdrawalProof(payout.LeafHash));
    }

    [TestMethod]
    public void AtomicOutputs_ConcurrentRepairOfMissingProofStopsRollbackUntilRetry()
    {
        using var backing = new InMemoryKeyValueStore();
        using var store = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, backing);
        var message = CreateProof();
        var payout = CreateWithdrawalProof();
        var batch = SourceBatch(message, payout);
        store.AddBatch(batch, BatchStatus.Finalized);
        using var other = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, backing);
        // Rollback reads the message key first. A second writer repairs it while
        // the withdrawal proof is being validated, before the conditional commit.
        using var buffer = new ChangingBuffer(payout.Proof.ToArray(),
            () => other.RecordMessageProof(message.Message.MessageHash, message.Proof.ToArray()));
        var projection = (ISettlementProjection)store;
        Assert.ThrowsExactly<InvalidOperationException>(() => projection.RevertBatches(ChainId, 1, 1,
            [message], [payout with { Proof = buffer.View }]));
        Assert.IsNotNull(store.GetMessageProof(message.Message.MessageHash));
        Assert.AreEqual(batch, store.GetBatch(1));
        projection.RevertBatches(ChainId, 1, 1, [message], [payout]);
        Assert.IsNull(store.GetMessageProof(message.Message.MessageHash));
        Assert.AreEqual(BatchStatus.Reverted, store.GetBatchStatus(1));
    }

    [TestMethod]
    [DataRow("missing-message")]
    [DataRow("missing-withdrawal")]
    [DataRow("wrong-message-height")]
    [DataRow("wrong-withdrawal-height")]
    [DataRow("wrong-message-root")]
    [DataRow("wrong-withdrawal-root")]
    [DataRow("partial-tree")]
    [DataRow("wrong-index")]
    [DataRow("duplicate")]
    [DataRow("corrupt-last")]
    public async Task AtomicOutputs_RequireCompleteOrderedProofsBeforeMutation(string scenario)
    {
        using var store = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        var message = CreateProof();
        var payout = CreateWithdrawalProof();
        var batch = SourceBatch(message, payout);
        FinalizedMessageProof[] messages = [message];
        FinalizedWithdrawalProof[] withdrawals = [payout];
        switch (scenario)
        {
            case "missing-message": messages = []; break;
            case "missing-withdrawal": withdrawals = []; break;
            case "wrong-message-height": messages = [message with { BatchNumber = 2 }]; break;
            case "wrong-withdrawal-height": withdrawals = [payout with { BatchNumber = 2 }]; break;
            case "wrong-message-root": batch = batch with { L2ToL1MessageRoot = UInt256.Zero }; break;
            case "wrong-withdrawal-root": batch = batch with { WithdrawalRoot = UInt256.Zero }; break;
            case "partial-tree":
                messages = [CreateConflictingProof(message)];
                batch = batch with { L2ToL1MessageRoot = messages[0].MessageRoot };
                break;
            case "wrong-index":
            case "duplicate":
                var tree = new MerkleTree([message.Message.MessageHash, message.Message.MessageHash]);
                batch = batch with { L2ToL1MessageRoot = tree.Root };
                var left = message with { MessageRoot = tree.Root, Proof = MerkleProofSerializer.Encode(tree.GetProof(0)) };
                var right = left with { Proof = MerkleProofSerializer.Encode(tree.GetProof(1)) };
                messages = scenario == "duplicate" ? [left, right] : [right, left];
                break;
            case "corrupt-last": withdrawals = [payout with { Proof = new byte[1] }]; break;
        }
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await store.PublishFinalizedOutputsAsync(batch, messages, withdrawals));
        Assert.IsNull(store.GetLatestBatchNumber());
        Assert.IsNull(store.GetMessageProof(message.Message.MessageHash));
        Assert.IsNull(store.GetWithdrawalProof(payout.LeafHash));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AtomicOutputs_FinalProofConflictPreservesPreviousBranch(bool reverted)
    {
        using var backing = new InMemoryKeyValueStore();
        using var store = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, backing);
        var message = CreateProof();
        var payout = CreateWithdrawalProof();
        var batch = SourceBatch(message, payout);
        store.AddBatch(batch, BatchStatus.Pending);
        if (reverted) ((ISettlementProjection)store).RevertBatches(ChainId, 1, 1, [], []);
        store.RecordWithdrawalProof(payout.LeafHash, [0xFF]);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await store.PublishFinalizedOutputsAsync(batch, [message], [payout]));
        using var reopened = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, backing);
        foreach (var reader in new[] { store, reopened })
        {
            Assert.AreEqual(reverted ? BatchStatus.Reverted : BatchStatus.Pending, reader.GetBatchStatus(1));
            Assert.AreEqual(UInt256.Zero, reader.GetLatestStateRoot());
            Assert.IsNull(reader.GetMessageProof(message.Message.MessageHash));
            CollectionAssert.AreEqual(new byte[] { 0xFF }, reader.GetWithdrawalProof(payout.LeafHash)!.Value.ToArray());
        }
    }

    [TestMethod]
    public async Task AtomicOutputs_RocksDbRetryRollbackAndReplacementSurviveRestarts()
    {
        var folder = Directory.CreateTempSubdirectory("neo-rpc-outputs-");
        var message = CreateProof();
        var payout = CreateWithdrawalProof();
        var batch = SourceBatch(message, payout);
        var second = CreateMessage(2);
        var tree = new MerkleTree([message.Message.MessageHash, second.MessageHash]);
        var left = message with { MessageRoot = tree.Root, Proof = MerkleProofSerializer.Encode(tree.GetProof(0)) };
        var right = left with { Message = second, Proof = MerkleProofSerializer.Encode(tree.GetProof(1)) };
        var replacement = batch with { L2ToL1MessageRoot = tree.Root };
        InMemoryL2RpcStore Open() => new(ChainId, SecurityLevel.Validity,
            new RocksDbKeyValueStore(folder.FullName), ownsProofs: true);
        try
        {
            using (var store = Open())
            {
                store.AddBatch(batch, BatchStatus.Pending);
                await store.PublishFinalizedOutputsAsync(batch, [message], [payout]);
                await store.PublishFinalizedOutputsAsync(batch, [message], [payout]);
            }
            using (var store = Open())
            {
                Assert.AreEqual(batch, store.GetBatch(1));
                Assert.AreEqual(BatchStatus.Finalized, store.GetBatchStatus(1));
                Assert.IsNotNull(store.GetMessageProof(message.Message.MessageHash));
                Assert.IsNotNull(store.GetWithdrawalProof(payout.LeafHash));
                ((ISettlementProjection)store).RevertBatches(ChainId, 1, 1, [message], [payout]);
            }
            using (var store = Open())
            {
                Assert.AreEqual(BatchStatus.Reverted, store.GetBatchStatus(1));
                Assert.IsNull(store.GetMessageProof(message.Message.MessageHash));
                Assert.IsNull(store.GetWithdrawalProof(payout.LeafHash));
                await store.PublishFinalizedOutputsAsync(replacement, [left, right], [payout]);
            }
            using var reopened = Open();
            Assert.AreEqual(replacement, reopened.GetBatch(1));
            Assert.AreEqual(BatchStatus.Finalized, reopened.GetBatchStatus(1));
            await reopened.PublishAsync(left);
            await reopened.PublishWithdrawalProofAsync(payout);
            foreach (var proof in new[] { left, right })
                CollectionAssert.AreEqual(proof.Proof.ToArray(), reopened.GetMessageProof(proof.Message.MessageHash)!.Value.ToArray());
            CollectionAssert.AreEqual(payout.Proof.ToArray(), reopened.GetWithdrawalProof(payout.LeafHash)!.Value.ToArray());
        }
        finally { folder.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task AtomicOutputs_ConcurrentIdenticalPublicationSucceedsAndRevertedReplayFails()
    {
        using var backing = new InMemoryKeyValueStore();
        using var first = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, backing);
        using var second = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, backing);
        var message = CreateProof();
        var payout = CreateWithdrawalProof();
        var batch = SourceBatch(message, payout);
        Task Publish(InMemoryL2RpcStore store) => store.PublishFinalizedOutputsAsync(batch, [message], [payout]).AsTask();
        await Task.WhenAll(Task.Run(() => Publish(first)), Task.Run(() => Publish(second)));
        Assert.AreEqual(batch, first.GetBatch(1));
        Assert.AreEqual(batch, second.GetBatch(1));
        ((ISettlementProjection)first).RevertBatches(ChainId, 1, 1, [message], [payout]);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Publish(second));
        Assert.IsNull(first.GetMessageProof(message.Message.MessageHash));
        Assert.IsNull(first.GetWithdrawalProof(payout.LeafHash));
    }

    [TestMethod]
    [DataRow(false, "pending")]
    [DataRow(true, "pending")]
    [DataRow(false, "reverted")]
    [DataRow(true, "reverted")]
    [DataRow(false, "wrong-root")]
    [DataRow(true, "wrong-root")]
    [DataRow(false, "stale")]
    [DataRow(true, "stale")]
    public async Task AtomicOutputs_DirectProofCannotReviveInvalidBranch(bool withdrawal, string scenario)
    {
        using var backing = new InMemoryKeyValueStore();
        using var store = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, backing);
        var message = CreateProof();
        var payout = CreateWithdrawalProof();
        var batch = SourceBatch(message, payout);
        store.AddBatch(scenario == "wrong-root" ? UT_L2RpcMethods.SampleBatch(1) : batch,
            scenario == "pending" ? BatchStatus.Pending : BatchStatus.Finalized);
        using var other = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, backing);
        if (scenario is "reverted" or "stale")
            ((ISettlementProjection)(scenario == "stale" ? other : store)).RevertBatches(ChainId, 1, 1, [], []);
        Task Publish() => withdrawal ? store.PublishWithdrawalProofAsync(payout).AsTask() : store.PublishAsync(message).AsTask();
        if (scenario == "stale") await Assert.ThrowsExactlyAsync<InvalidOperationException>(Publish);
        else await Assert.ThrowsExactlyAsync<InvalidDataException>(Publish);
        using var reopened = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, backing);
        Assert.IsNull(reopened.GetWithdrawalProof(payout.LeafHash));
        Assert.IsNull(reopened.GetMessageProof(message.Message.MessageHash));
    }

    [TestMethod]
    [DataRow("emitter")]
    [DataRow("sender")]
    [DataRow("recipient")]
    [DataRow("asset-l1")]
    [DataRow("asset-l2")]
    [DataRow("amount")]
    public async Task WithdrawalValidation_RejectsInvalidPayoutEvenWithMatchingProof(string field)
    {
        var valid = CreateWithdrawalProof();
        var request = valid.Withdrawal;
        var invalid = field switch
        {
            "emitter" => request with { EmittingContract = UInt160.Zero },
            "sender" => request with { L2Sender = UInt160.Zero },
            "recipient" => request with { L1Recipient = UInt160.Zero },
            "asset-l1" => request with { L1Asset = UInt160.Zero },
            "asset-l2" => request with { L2Asset = UInt160.Zero },
            _ => request with { Amount = 0 },
        };
        var leaf = MessageHasher.HashWithdrawal(invalid);
        var tree = new MerkleTree([leaf]);
        var proof = valid with
        {
            Withdrawal = invalid,
            LeafHash = leaf,
            WithdrawalRoot = tree.Root,
            Proof = MerkleProofSerializer.Encode(tree.GetProof(0)),
        };
        using var store = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => store.PublishWithdrawalProofAsync(proof).AsTask());
        Assert.IsNull(store.GetWithdrawalProof(leaf));
        await store.PublishWithdrawalProofAsync(valid);
        Assert.IsNotNull(store.GetWithdrawalProof(valid.LeafHash));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ProofWrites_RawRpcImportsCannotReplacePublishedProofs(bool withdrawal)
    {
        using var store = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        var message = CreateProof();
        var payout = CreateWithdrawalProof();
        var hash = withdrawal ? payout.LeafHash : message.Message.MessageHash;
        var bytes = (withdrawal ? payout.Proof : message.Proof).ToArray();
        if (withdrawal) await store.PublishWithdrawalProofAsync(payout);
        else await store.PublishAsync(message);
        Action<UInt256, byte[]> record = withdrawal ? store.RecordWithdrawalProof : store.RecordMessageProof;
        record(hash, bytes);
        Assert.ThrowsExactly<InvalidDataException>(() => record(hash, [0xff]));
        var stored = withdrawal ? store.GetWithdrawalProof(hash) : store.GetMessageProof(hash);
        Assert.IsNotNull(stored);
        CollectionAssert.AreEqual(bytes, stored.Value.ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ProofBuffer_PersistsExactlyTheBytesVerified(bool withdrawal)
    {
        using var store = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        var message = CreateProof();
        var payout = CreateWithdrawalProof();
        var original = withdrawal ? payout.Proof : message.Proof;
        using var buffer = new ChangingBuffer(original.ToArray());
        if (withdrawal) await store.PublishWithdrawalProofAsync(payout with { Proof = buffer.View });
        else await store.PublishAsync(message with { Proof = buffer.View });
        var stored = withdrawal ? store.GetWithdrawalProof(payout.LeafHash) : store.GetMessageProof(message.Message.MessageHash);
        Assert.IsNotNull(stored);
        CollectionAssert.AreEqual(original.ToArray(), stored.Value.ToArray());
    }

    [TestMethod]
    public async Task ProofWrites_ConcurrentStoresKeepExactlyOneValidProof()
    {
        using var backend = new InMemoryKeyValueStore();
        using var first = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, backend);
        using var second = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, backend);
        var proof = CreateProof();
        var alternative = CreateConflictingProof(proof);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writers = Enumerable.Range(0, 32).Select(async i =>
        {
            var store = (i & 1) == 0 ? first : second;
            var input = (i & 2) == 0 ? proof : alternative;
            await start.Task;
            try
            {
                if ((i & 4) == 0) await store.PublishAsync(input);
                else store.RecordMessageProof(input.Message.MessageHash, input.Proof.ToArray());
                return true;
            }
            catch (InvalidDataException) { return false; }
        }).ToArray();
        start.SetResult();
        var accepted = await Task.WhenAll(writers);
        var stored = first.GetMessageProof(proof.Message.MessageHash);
        Assert.IsNotNull(stored);
        Assert.AreEqual(16, accepted.Count(success => success));
        for (var i = 0; i < accepted.Length; i++)
        {
            var input = (i & 2) == 0 ? proof : alternative;
            Assert.AreEqual(stored.Value.Span.SequenceEqual(input.Proof.Span), accepted[i]);
        }
    }

    [TestMethod]
    public async Task ProofBuffer_RollbackComparesVerifiedMessageAndWithdrawalBytes()
    {
        using var store = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        var message = CreateProof();
        var payout = CreateWithdrawalProof();
        await store.PublishAsync(message);
        await store.PublishWithdrawalProofAsync(payout);
        using var messageBytes = new ChangingBuffer(message.Proof.ToArray());
        using var withdrawalBytes = new ChangingBuffer(payout.Proof.ToArray());
        ((ISettlementProjection)store).RevertBatches(ChainId, 1, 1,
            [message with { Proof = messageBytes.View }], [payout with { Proof = withdrawalBytes.View }]);
        Assert.IsNull(store.GetMessageProof(message.Message.MessageHash));
        Assert.IsNull(store.GetWithdrawalProof(payout.LeafHash));
        await store.PublishAsync(CreateConflictingProof(message));
        await store.PublishWithdrawalProofAsync(payout);
    }

    private sealed class ChangingBuffer(byte[] bytes, Action? onFirstRead = null) : System.Buffers.MemoryManager<byte>
    {
        private int _reads;
        public ReadOnlyMemory<byte> View => CreateMemory(bytes.Length);
        public override Span<byte> GetSpan()
        {
            if (++_reads == 1) onFirstRead?.Invoke();
            return _reads <= 2 ? bytes : new byte[bytes.Length];
        }
        public override System.Buffers.MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
    }

    private static FinalizedWithdrawalProof CreateWithdrawalProof()
    {
        var address = CreateMessage(1).Sender;
        var request = new WithdrawalRequest
        {
            ChainId = ChainId,
            Nonce = 1,
            Amount = 1,
            L1Recipient = address,
            L2Sender = address,
            L1Asset = address,
            L2Asset = address,
            EmittingContract = address,
        };
        var leaf = MessageHasher.HashWithdrawal(request);
        var tree = new MerkleTree([leaf]);
        return new FinalizedWithdrawalProof
        {
            ChainId = ChainId,
            BatchNumber = 1,
            Withdrawal = request,
            LeafHash = leaf,
            WithdrawalRoot = tree.Root,
            Proof = MerkleProofSerializer.Encode(tree.GetProof(0)),
        };
    }

    [TestMethod]
    public async Task RocksDb_PublishIsIdempotentSurvivesReopenAndRejectsConflict()
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "neo-l2-finalized-message-" + Guid.NewGuid().ToString("N"));
        var proof = CreateProof();
        var conflicting = CreateConflictingProof(proof);
        try
        {
            using (var rocks = new RocksDbKeyValueStore(directory))
            using (var store = new InMemoryL2RpcStore(
                ChainId, SecurityLevel.Validity, rocks, ownsProofs: true))
            {
                await store.PublishAsync(proof);
                await store.PublishAsync(proof);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(
                    async () => await store.PublishAsync(conflicting));
                await Assert.ThrowsExactlyAsync<InvalidDataException>(
                    async () => await store.PublishAsync(proof with { ChainId = ChainId + 1 }));
            }

            using (var rocks = new RocksDbKeyValueStore(directory))
            using (var store = new InMemoryL2RpcStore(
                ChainId, SecurityLevel.Validity, rocks, ownsProofs: true))
            {
                store.RecordMessageProof(proof.Message.MessageHash, proof.Proof.ToArray());
                Assert.ThrowsExactly<InvalidDataException>(() =>
                    store.RecordMessageProof(proof.Message.MessageHash, conflicting.Proof.ToArray()));
                var stored = store.GetMessageProof(proof.Message.MessageHash);
                Assert.IsNotNull(stored);
                CollectionAssert.AreEqual(proof.Proof.ToArray(), stored.Value.ToArray());
                await store.PublishAsync(proof);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(
                    async () => await store.PublishAsync(conflicting));
                stored = store.GetMessageProof(proof.Message.MessageHash);
                Assert.IsNotNull(stored);
                CollectionAssert.AreEqual(proof.Proof.ToArray(), stored.Value.ToArray());
            }
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                try { Directory.Delete(directory, recursive: true); } catch { }
            }
        }
    }

    private static FinalizedMessageProof CreateProof()
    {
        var message = CreateMessage(1);
        return new FinalizedMessageProof
        {
            ChainId = ChainId,
            BatchNumber = 1,
            Message = message,
            MessageRoot = message.MessageHash,
            Proof = MerkleProofSerializer.Encode(new MerkleProof
            {
                Leaf = message.MessageHash,
                LeafIndex = 0,
                PathBitmap = 0,
                Siblings = [],
            }),
        };
    }

    private static FinalizedMessageProof CreateConflictingProof(FinalizedMessageProof original)
    {
        var tree = new MerkleTree([original.Message.MessageHash, CreateMessage(2).MessageHash]);
        var conflicting = original with
        {
            MessageRoot = tree.Root,
            Proof = MerkleProofSerializer.Encode(tree.GetProof(0)),
        };
        conflicting.Validate(ChainId);
        return conflicting;
    }

    private static CrossChainMessage CreateMessage(ulong nonce)
    {
        var message = new CrossChainMessage
        {
            SourceChainId = ChainId,
            TargetChainId = 0,
            Nonce = nonce,
            Sender = new UInt160(Enumerable.Repeat((byte)0x11, 20).ToArray()),
            Receiver = new UInt160(Enumerable.Repeat((byte)0x22, 20).ToArray()),
            MessageType = MessageType.Call,
            Payload = new byte[] { (byte)nonce },
            MessageHash = UInt256.Zero,
        };
        return message with { MessageHash = MessageHasher.HashMessage(message) };
    }
}
