using Neo.L2.Batch;
using Neo.L2.Executor.Effects;
using Neo.L2.Executor.ProofWitness;
using Neo.L2.Executor.Receipts;
using Neo.L2.Messaging;
using Neo.L2.Persistence;
using Neo.L2.SoftSeal.TestSupport;
using Neo.L2.State;
using Neo.Plugins.L2Rpc;
using Neo.SmartContract.Native;
using Neo.VM.Types;
using Array = Neo.VM.Types.Array;

namespace Neo.Plugins.L2Settlement.UnitTests;

public sealed partial class UT_CanonicalSettlementPipeline
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RouterBatch_LastConflictLeavesNoEarlierProofAndRetryRestoresAll(bool remote)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var database = new InMemoryKeyValueStore();
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        using var reader = new Neo.L2.Settlement.Rpc.JsonRpcClient("http://l1.example:30332");
        using var local = new InMemoryMessageRouter(null, null, database);
        using var network = new RpcMessageRouter(reader, new UInt160(Enumerable.Repeat((byte)0x55, 20).ToArray()),
            ChainId, [], database, ownsFinalized: false);
        IFinalizedMessageProofSink router = remote ? network : local;
        var executor = new TestExecutor(SafeSemantic) { ExecutionFactory = batch => CreateMessageExecution(batch, 2) };
        var client = new RecordingSettlementClient { AutoFinalizeOnSubmit = false };
        var prover = new RecordingZkProver(SafeSemantic);
        using var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(), prover, client,
            finalizedMessageProofSinks: [router, rpc]);
        await pipeline.PersistAsync(BuildBatch());
        await pipeline.ReconcileAsync();
        var artifact = await store.GetAsync(ChainId, 1);
        Assert.IsNotNull(artifact);
        var proofs = FinalizedMessageProofGenerator.Generate(artifact);
        Assert.HasCount(2, proofs);
        var first = proofs[0].Message.MessageHash;
        var last = proofs[1].Message.MessageHash;
        Assert.IsNull(await local.GetMessageProofAsync(first));
        database.Put(last.GetSpan(), [0xFF]);
        client.SetStatus(ChainId, 1, BatchStatus.Finalized);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await pipeline.ReconcileAsync());
        Assert.AreEqual(0, prover.AcknowledgementCount);
        Assert.IsNull(rpc.GetBatch(1));
        Assert.IsNull(database.Get(first.GetSpan()), "Earlier router proof leaked despite failure of the last proof");
        CollectionAssert.AreEqual(new byte[] { 0xFF }, database.Get(last.GetSpan()));
        database.Delete(last.GetSpan());
        await pipeline.ReconcileAsync();
        Assert.AreEqual(1, prover.AcknowledgementCount);
        Assert.AreEqual(BatchStatus.Finalized, rpc.GetBatchStatus(1));
        foreach (var proof in proofs)
        {
            var hash = proof.Message.MessageHash;
            CollectionAssert.AreEqual(proof.Proof.ToArray(), database.Get(hash.GetSpan()));
            CollectionAssert.AreEqual(proof.Proof.ToArray(), rpc.GetMessageProof(hash)!.Value.ToArray());
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task AtomicOutputs_ConflictingBatchLeavesNoProofAndRetryRepairsBoth(bool withdrawal, bool stale)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var rpcBackend = new InMemoryKeyValueStore();
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, rpcBackend);
        var client = new RecordingSettlementClient { AutoFinalizeOnSubmit = false };
        var prover = new RecordingZkProver(SafeSemantic);
        var executor = withdrawal ? new TestExecutor(SafeSemantic) { ExecutionFactory = CreateWithdrawalExecution }
            : MessageExecutor();
        using var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(), prover, client,
            finalizedMessageProofSinks: [rpc]);
        await pipeline.PersistAsync(BuildBatch());
        await pipeline.ReconcileAsync();
        var original = await client.GetBatchCommitmentAsync(ChainId, 1);
        var artifact = await store.GetAsync(ChainId, 1);
        Assert.IsNotNull(artifact);
        var outputs = FinalizedMessageProofGenerator.GenerateBatchProofs(artifact);
        ReadOnlyMemory<byte>? ReadProof(InMemoryL2RpcStore source) => withdrawal
            ? source.GetWithdrawalProof(outputs.Withdrawals.Single().LeafHash)
            : source.GetMessageProof(outputs.Messages.Single().Message.MessageHash);
        using var other = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, rpcBackend);
        var writer = stale ? other : rpc;
        var conflict = original with { Proof = new byte[] { 0x42, 0xAA } };
        writer.AddBatch(conflict, BatchStatus.Finalized);
        client.SetStatus(ChainId, 1, BatchStatus.Finalized);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await pipeline.ReconcileAsync());
        Assert.AreEqual(0, prover.AcknowledgementCount);
        Assert.IsFalse((await store.GetProofAsync(artifact.ContentHash))!.SettlementFinalized,
            "A known or stale RPC conflict must stop reconciliation before marking finality");
        using (var reopened = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, rpcBackend))
        {
            Assert.AreEqual(conflict, reopened.GetBatch(1));
            Assert.IsNull(ReadProof(reopened), "RPC exposed a proof even though its batch was rejected");
        }
        ((ISettlementProjection)writer).RevertBatches(ChainId, 1, 1, [], []);
        using var recovered = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, rpcBackend);
        using var retry = CreateZkPipeline(store, executor, new ProductionDaWriter(), prover, client,
            finalizedMessageProofSinks: [recovered]);
        await retry.ReconcileAsync();
        Assert.AreEqual(original, recovered.GetBatch(1));
        Assert.IsNotNull(ReadProof(recovered));
        Assert.AreEqual(1, prover.AcknowledgementCount);
    }

    [TestMethod]
    public async Task FinalizedMessageProofs_PublishAfterFinalityAndRetryBeforeAcknowledgement()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var prover = new RecordingZkProver(SafeSemantic);
        var client = new RecordingSettlementClient { AutoFinalizeOnSubmit = false };
        var sink = new RecordingFinalizedMessageProofSink();
        using var pipeline = CreateZkPipeline(
            store,
            MessageExecutor(),
            new ProductionDaWriter(),
            prover,
            client,
            finalizedMessageProofSinks: [sink]);

        await pipeline.PersistAsync(BuildBatch());
        await pipeline.ReconcileAsync();
        Assert.AreEqual(0, sink.AttemptCount, "Pending settlement must not supply proofs");

        client.SetStatus(ChainId, 1, BatchStatus.Finalized);
        sink.FailNext = true;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await pipeline.ReconcileAsync());
        Assert.AreEqual(1, sink.AttemptCount);
        Assert.AreEqual(0, sink.Proofs.Count);
        Assert.AreEqual(0, prover.AcknowledgementCount,
            "proof retention must not be acknowledged before local proof supply succeeds");

        await pipeline.ReconcileAsync();
        Assert.AreEqual(2, sink.AttemptCount);
        var proof = System.Linq.Enumerable.Single(sink.Proofs);
        proof.Validate(ChainId);
        Assert.AreEqual(1UL, proof.Message.Nonce);
        Assert.AreEqual(1, prover.AcknowledgementCount);
    }

    [TestMethod]
    public async Task FinalizedMessageProofs_RestartAndCheckpointRefreshReplayDurableArtifact()
    {
        using var backend = new InMemoryKeyValueStore();
        var writer = new ProductionDaWriter();
        var client = new RecordingSettlementClient();
        using (var store = new KeyValueProofWitnessStore(backend))
        using (var pipeline = CreateZkPipeline(
            store,
            MessageExecutor(),
            writer,
            new RecordingZkProver(SafeSemantic),
            client))
        {
            await pipeline.PersistAsync(BuildBatch());
            await pipeline.ReconcileAsync();
            await pipeline.ReconcileAsync();
        }

        var restartSink = new RecordingFinalizedMessageProofSink();
        using (var restartedStore = new KeyValueProofWitnessStore(backend))
        using (var restarted = CreateZkPipeline(
            restartedStore,
            MessageExecutor(),
            writer,
            new RecordingZkProver(SafeSemantic),
            client,
            finalizedMessageProofSinks: [restartSink]))
        {
            await restarted.ReconcileAsync();
            System.Linq.Enumerable.Single(restartSink.Proofs);
        }

        var checkpointSink = new RecordingFinalizedMessageProofSink();
        using var checkpointStore = new KeyValueProofWitnessStore(backend);
        using var checkpointPipeline = CreateZkPipeline(
            checkpointStore,
            MessageExecutor(),
            writer,
            new RecordingZkProver(SafeSemantic),
            client,
            finalizedMessageProofSinks: [checkpointSink]);
        var checkpoint = await checkpointPipeline.GetLatestCheckpointAsync();
        Assert.IsNotNull(checkpoint);
        var refreshed = System.Linq.Enumerable.Single(checkpointSink.Proofs);
        refreshed.Validate(ChainId);
        Assert.AreEqual(
            restartSink.Proofs[0].Message.MessageHash,
            refreshed.Message.MessageHash);
    }

    [TestMethod]
    public async Task FinalizedMessageProofs_DaRecoveryPublishesNewAndExistingArtifacts()
    {
        using var sourceBackend = new InMemoryKeyValueStore();
        using var sourceStore = new KeyValueProofWitnessStore(sourceBackend);
        var writer = new RecordingProductionDaWriter();
        var sourceClient = new RecordingSettlementClient();
        using (var source = CreateZkPipeline(
            sourceStore,
            MessageExecutor(),
            writer,
            new RecordingZkProver(SafeSemantic),
            sourceClient))
        {
            await source.PersistAsync(BuildBatch());
            await source.ReconcileAsync();
        }
        var original = (await sourceStore.GetAsync(ChainId, 1))!;
        Assert.IsNotNull(sourceClient.LastCommitment);

        using var recoveredBackend = new InMemoryKeyValueStore();
        using var recoveredStore = new KeyValueProofWitnessStore(recoveredBackend);
        var client = new RecordingSettlementClient
        {
            CanonicalStateRoot = original.ExecutionResult.PostStateRoot,
        };
        client.SetStatus(ChainId, 1, BatchStatus.Finalized);
        client.SetCommitment(sourceClient.LastCommitment);
        var sink = new RecordingFinalizedMessageProofSink();
        var executor = MessageExecutor();
        using var recovered = CreateZkPipeline(
            recoveredStore,
            executor,
            writer,
            new RecordingZkProver(SafeSemantic),
            client,
            finalizedMessageProofSinks: [sink]);
        var reader = new RecordingProductionDaReader(writer);

        await recovered.RecoverFromDaAsync(original.DAReceipt, reader);
        System.Linq.Enumerable.Single(sink.Proofs);
        await recovered.RecoverFromDaAsync(original.DAReceipt, reader);
        Assert.AreEqual(2, sink.Proofs.Count);
        Assert.AreEqual(1, executor.ApplyCount,
            "existing DA recovery must reuse the immutable artifact while retrying proof supply");
        Assert.AreEqual(sink.Proofs[0], sink.Proofs[1]);
    }

    private static TestExecutor MessageExecutor() => new(SafeSemantic)
    {
        ExecutionFactory = CreateMessageExecution,
    };

    private static ProofWitnessExecutionResult CreateMessageExecution(SealedBatch batch)
        => CreateMessageExecution(batch, 1);

    private static ProofWitnessExecutionResult CreateMessageExecution(SealedBatch batch, int count)
    {
        var events = Enumerable.Range(0, count).Select(i => new CanonicalExecutionEvent
        {
            ScriptHash = NativeContract.L2Message.Hash,
            EventName = "MessageEmitted",
            State = CanonicalStackStateSerializer.Serialize(new Array(null,
            [
                new Integer(batch.ChainId),
                new Integer(0),
                new Integer(batch.BatchNumber + (ulong)i),
                new ByteString(Enumerable.Repeat((byte)0x44, 20).ToArray()),
                new ByteString(Enumerable.Repeat((byte)0x55, 20).ToArray()),
                new Integer((byte)MessageType.Call),
                new ByteString(new byte[] { 0x42 }),
            ])),
        }).ToArray();
        var transaction = new CanonicalTransactionEffects
        {
            Receipt = new Receipt
            {
                TxHash = TransactionHasher.Hash(batch.Transactions[0]),
                Success = true,
                GasConsumed = 17,
                StorageDeltaHash = CanonicalEffectsHasher.HashStorage([]),
                EventsHash = CanonicalEffectsHasher.HashEvents(events),
            },
            StorageChanges = [],
            Events = events,
        };
        var effects = new CanonicalBatchEffects { Transactions = [transaction] };
        var derived = Neo.L2.Executor.CanonicalNativeEffectsAdapter.Derive(batch.ChainId, transaction.Events);
        var outbox = new L2Outbox();
        foreach (var message in derived.Messages) outbox.Add(message);
        return new ProofWitnessExecutionResult
        {
            ExecutionResult = new BatchExecutionResult
            {
                PostStateRoot = H(3),
                TxRoot = StateRootCalculator.ComputeTxRoot(
                    [TransactionHasher.Hash(batch.Transactions[0])]),
                ReceiptRoot = StateRootCalculator.ComputeReceiptRoot([transaction.Receipt.Hash()]),
                WithdrawalRoot = UInt256.Zero,
                L2ToL1MessageRoot = outbox.L2ToL1Root,
                L2ToL2MessageRoot = outbox.L2ToL2Root,
                GasConsumed = transaction.Receipt.GasConsumed,
            },
            ExecutionSemanticId = SafeSemantic,
            WitnessAuthenticated = true,
            StateWitness = "NEO4STW1"u8.ToArray(),
            Effects = CanonicalBatchEffectsSerializer.Encode(effects),
        };
    }

    private sealed class RecordingFinalizedMessageProofSink : IFinalizedMessageProofSink
    {
        public bool FailNext { get; set; }
        public int AttemptCount { get; private set; }
        public List<FinalizedMessageProof> Proofs { get; } = [];

        public ValueTask PublishAsync(
            FinalizedMessageProof proof,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AttemptCount++;
            proof.Validate(ChainId);
            if (FailNext)
            {
                FailNext = false;
                throw new InvalidOperationException("simulated local message-proof supply failure");
            }
            Proofs.Add(proof);
            return ValueTask.CompletedTask;
        }
    }

    [TestMethod]
    public async Task Watermark_AdvancesWithoutMessageSinks_AndNotifiesFinalizedBatchSink()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient();
        var batchSink = new RecordingFinalizedBatchSink();
        using var pipeline = CreateZkPipeline(
            store,
            new TestExecutor(SafeSemantic),
            new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic),
            client,
            finalizedBatchSinks: [batchSink]);

        await pipeline.PersistAsync(BuildBatch());
        await pipeline.ReconcileAsync();
        await pipeline.ReconcileAsync();

        Assert.AreEqual(1UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        var committed = System.Linq.Enumerable.Single(batchSink.Commitments);
        Assert.AreEqual(1UL, committed.BatchNumber);
        Assert.AreEqual(ChainId, committed.ChainId);
    }

    private sealed class RecordingFinalizedBatchSink : IFinalizedBatchSink
    {
        public List<L2BatchCommitment> Commitments { get; } = [];

        public ValueTask PublishFinalizedBatchAsync(
            L2BatchCommitment commitment,
            CancellationToken cancellationToken = default)
        {
            Commitments.Add(commitment);
            return ValueTask.CompletedTask;
        }
    }
}
