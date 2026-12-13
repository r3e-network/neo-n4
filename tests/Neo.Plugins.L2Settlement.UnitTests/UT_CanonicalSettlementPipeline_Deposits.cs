using System.IO;
using Neo.L2.Batch;
using Neo.L2.Executor.ProofWitness;
using Neo.L2.Messaging;
using Neo.L2.Persistence;
using Neo.Plugins.L2Rpc;

namespace Neo.Plugins.L2Settlement.UnitTests;

public sealed partial class UT_CanonicalSettlementPipeline
{
    [TestMethod]
    public async Task DurableRpc_IndexesExecutedDepositsBeforeFinalityAndRestoresOffline()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient();
        using (var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Optimistic))
        using (var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client, finalizedBatchSinks: [rpc]))
        {
            rpc.RecordDeposit(new DepositStatus(0, 7, false, null));
            await pipeline.PersistAsync(BuildBatch());
            Assert.AreEqual(new DepositStatus(0, 7, true, 1), rpc.GetL1DepositStatus(0, 7));
            Assert.AreEqual(UInt256.Zero, rpc.GetLatestStateRoot());
            Assert.AreEqual(BatchStatus.Unknown, rpc.GetBatchStatus(1));
        }

        using var rebuilt = new InMemoryL2RpcStore(ChainId, SecurityLevel.Optimistic);
        using var restarted = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client, finalizedBatchSinks: [rebuilt]);
        Assert.IsNotNull(await restarted.GetLatestDurableCheckpointAsync());
        Assert.AreEqual(new DepositStatus(0, 7, true, 1), rebuilt.GetL1DepositStatus(0, 7));
        Assert.AreEqual(0, client.SubmitCount);
    }

    [TestMethod]
    public async Task DurableRpc_RejectsDuplicateSlotsBeforeExecutionButAcceptsDifferentMessageTypes()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        var executor = new TestExecutor(SafeSemantic);
        using var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient(), finalizedBatchSinks: [rpc]);
        var original = BuildBatch();
        var deposit = original.L1Messages.Single();
        var call = BuildBatch(messageType: MessageType.Call).L1Messages.Single();
        SealedBatch WithMessages(params CrossChainMessage[] messages) => new(
            ChainId, 1, original.FirstBlock, original.LastBlock, original.PreStateRoot, original.Transactions,
            messages, original.BlockContext);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            async () => await pipeline.PersistAsync(WithMessages(deposit, deposit)));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            async () => await pipeline.PersistAsync(WithMessages(call, call)));
        Assert.AreEqual(0, executor.ApplyCount);
        Assert.IsNull(await store.GetAsync(ChainId, 1));
        Assert.AreEqual(0, rpc.DepositCount);
        await pipeline.PersistAsync(WithMessages(deposit, call));
        Assert.AreEqual(1, executor.ApplyCount);
        Assert.AreEqual(new DepositStatus(0, 7, true, 1), rpc.GetL1DepositStatus(0, 7));
    }

    [TestMethod]
    public async Task DurableRpc_ExecutionReplayIsIdempotentAndCallNoncesStayIndependent()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        using var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient(), finalizedBatchSinks: [rpc]);
        await pipeline.PersistAsync(BuildBatch(messageType: MessageType.Call));
        Assert.AreEqual(0, rpc.DepositCount);
        await pipeline.PersistAsync(BuildBatch(2, nonce: 7));
        await pipeline.PersistAsync(BuildBatch(2, nonce: 7));
        Assert.AreEqual(1, rpc.DepositCount);
        Assert.AreEqual(new DepositStatus(0, 7, true, 2), rpc.GetL1DepositStatus(0, 7));
        Assert.ThrowsExactly<InvalidOperationException>(() => rpc.RecordDeposit(new DepositStatus(0, 7, false, null)));
        var projection = (ISettlementProjection)rpc;
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            projection.RecordCommittedDeposits(ChainId, [(8, 3), (7, 3)]));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            projection.RecordCommittedDeposits(ChainId, [(8, 3), (8, 3)]));
        Assert.IsNull(rpc.GetL1DepositStatus(0, 8));
    }

    [TestMethod]
    public async Task DurableRpc_RetryRollbackAfterProofConflictPreservesFinalizedPrefix()
    {
        var folder = Directory.CreateTempSubdirectory("neo-n4-rpc-rollback-");
        var client = new RecordingSettlementClient();
        var witnessPath = Path.Combine(folder.FullName, "witness");
        var rpcPath = Path.Combine(folder.FullName, "rpc");
        try
        {
            var proofs = new List<FinalizedMessageProof>();
            using var router = new InMemoryMessageRouter();
            using (var backend = new RocksDbKeyValueStore(witnessPath))
            using (var store = new KeyValueProofWitnessStore(backend))
            using (var rpcBackend = new RocksDbKeyValueStore(rpcPath))
            using (var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, rpcBackend, ownsProofs: false))
            using (var pipeline = CreateZkPipeline(store, MessageExecutor(), new ProductionDaWriter(),
                new RecordingZkProver(SafeSemantic), client, finalizedMessageProofSinks: [rpc, router]))
            {
                for (ulong number = 1; number <= 3; number++)
                {
                    await pipeline.PersistAsync(BuildBatch(number, nonce: number));
                    await pipeline.ReconcileAsync();
                    await pipeline.ReconcileAsync();
                    var artifact = (await store.GetAsync(ChainId, number))!;
                    proofs.Add(FinalizedMessageProofGenerator.Generate(artifact).Single());
                    Assert.AreEqual(BatchStatus.Finalized, rpc.GetBatchStatus(number));
                }
                Assert.IsNotNull(await router.GetMessageProofAsync(proofs[2].Message.MessageHash));
                client.SetStatus(ChainId, 2, BatchStatus.Reverted);
                var lastHash = proofs[2].Message.MessageHash;
                Assert.ThrowsExactly<InvalidDataException>(() => rpc.RecordMessageProof(lastHash, [0xff]));
                // Simulate disk corruption below the immutable public proof APIs.
                var (key, original) = rpcBackend.EnumeratePrefix([]).Single(entry =>
                    entry.Value.AsSpan().SequenceEqual(proofs[2].Proof.Span));
                rpcBackend.Put(key, [0xff]);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await pipeline.GetLatestCheckpointAsync());
                Assert.IsNotNull(await store.GetSettlementRollbackAsync(ChainId));
                Assert.AreEqual(3, rpc.DepositCount);
                Assert.IsNotNull(rpc.GetMessageProof(proofs[1].Message.MessageHash));
                Assert.AreEqual(BatchStatus.Finalized, rpc.GetBatchStatus(2));
                rpcBackend.Put(key, original);
            }

            using (var backend = new RocksDbKeyValueStore(witnessPath))
            using (var store = new KeyValueProofWitnessStore(backend))
            using (var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity,
                new RocksDbKeyValueStore(rpcPath), ownsProofs: true))
            using (var pipeline = CreateZkPipeline(store, MessageExecutor(), new ProductionDaWriter(),
                new RecordingZkProver(SafeSemantic), client, finalizedMessageProofSinks: [rpc, router]))
            {
                Assert.IsNotNull(await pipeline.GetLatestDurableCheckpointAsync());
                Assert.IsNull(await store.GetSettlementRollbackAsync(ChainId));
                Assert.AreEqual(1UL, rpc.GetLatestBatchNumber());
                Assert.AreEqual(BatchStatus.Reverted, rpc.GetBatchStatus(2));
                Assert.AreEqual(BatchStatus.Reverted, rpc.GetBatchStatus(3));
                Assert.AreEqual(H(3), rpc.GetLatestStateRoot());
                Assert.AreEqual(1, rpc.DepositCount);
                Assert.AreEqual(new DepositStatus(0, 1, true, 1), rpc.GetL1DepositStatus(0, 1));
                Assert.IsNotNull(rpc.GetMessageProof(proofs[0].Message.MessageHash));
                Assert.IsNull(rpc.GetMessageProof(proofs[1].Message.MessageHash));
                Assert.IsNull(rpc.GetMessageProof(proofs[2].Message.MessageHash));
                Assert.IsNotNull(await router.GetMessageProofAsync(proofs[0].Message.MessageHash));
                Assert.IsNull(await router.GetMessageProofAsync(proofs[2].Message.MessageHash));
            }

            using var reopened = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity,
                new RocksDbKeyValueStore(rpcPath), ownsProofs: true);
            Assert.AreEqual(1, reopened.DepositCount);
            Assert.IsNull(reopened.GetBatch(3));
            Assert.AreEqual(BatchStatus.Finalized, reopened.GetBatchStatus(1));
            Assert.AreEqual(BatchStatus.Reverted, reopened.GetBatchStatus(2));
            Assert.AreEqual(BatchStatus.Reverted, reopened.GetBatchStatus(3));
            Assert.IsNull(reopened.GetMessageProof(proofs[2].Message.MessageHash));
        }
        finally { folder.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task DurableRpc_GovernanceRollbackClearsFinalizedBatchAndDepositsOnDisk()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var rpcBackend = new InMemoryKeyValueStore();
        var client = new RecordingSettlementClient();
        UInt256 leaf;
        var executor = new TestExecutor(SafeSemantic) { ExecutionFactory = CreateWithdrawalExecution };
        using (var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, rpcBackend))
        using (var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client, finalizedMessageProofSinks: [rpc]))
        {
            await pipeline.PersistAsync(BuildBatch());
            await pipeline.ReconcileAsync();
            await pipeline.ReconcileAsync();
            Assert.AreEqual(BatchStatus.Finalized, rpc.GetBatchStatus(1));

            var artifact = (await store.GetAsync(ChainId, 1))!;
            leaf = FinalizedMessageProofGenerator.GenerateBatchProofs(artifact).Withdrawals.Single().LeafHash;
            Assert.IsNotNull(rpc.GetWithdrawalProof(leaf));
            client.SetStatus(ChainId, 1, BatchStatus.Reverted);
            client.CanonicalStateRoot = H(1);
            Assert.IsNull(await pipeline.GetLatestCheckpointAsync());
            Assert.AreEqual(BatchStatus.Reverted, rpc.GetBatchStatus(1));
            Assert.IsNull(rpc.GetLatestBatchNumber());
            Assert.AreEqual(UInt256.Zero, rpc.GetLatestStateRoot());
            Assert.IsNull(rpc.GetL1DepositStatus(0, 7));
        }
        using var reopened = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, rpcBackend);
        Assert.IsNull(reopened.GetBatch(1));
        Assert.AreEqual(BatchStatus.Reverted, reopened.GetBatchStatus(1));
        Assert.IsNull(reopened.GetWithdrawalProof(leaf));
        Assert.AreEqual(0, reopened.DepositCount);

        using var replacement = CreateZkPipeline(store, MessageExecutor(), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client, finalizedMessageProofSinks: [reopened]);
        await replacement.PersistAsync(BuildBatch(nonce: 8));
        await replacement.ReconcileAsync();
        await replacement.ReconcileAsync();
        Assert.AreEqual(BatchStatus.Finalized, reopened.GetBatchStatus(1));
        Assert.IsNull(reopened.GetL1DepositStatus(0, 7));
        Assert.AreEqual(new DepositStatus(0, 8, true, 1), reopened.GetL1DepositStatus(0, 8));
        Assert.IsNull(reopened.GetWithdrawalProof(leaf));
    }
}
