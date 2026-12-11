using Neo.L2.Batch;
using Neo.L2.Executor.Effects;
using Neo.L2.Executor.ProofWitness;
using Neo.L2.Executor.Receipts;
using Neo.L2.Messaging;
using Neo.L2.Persistence;
using Neo.L2.Proving;
using Neo.L2.Proving.RiscVZk;
using Neo.L2.SoftSeal.TestSupport;
using Neo.L2.State;
using Neo.SmartContract.Native;
using Neo.VM.Types;
using Array = Neo.VM.Types.Array;

namespace Neo.Plugins.L2Settlement.UnitTests;

public sealed partial class UT_CanonicalSettlementPipeline
{
    [TestMethod]
    public async Task GetLatestDurableCheckpointAsync_DoesNotBlockWhileReconcileHoldsGate()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var prover = new GateBlockingProver(SafeSemantic, VerificationKeyId);
        var client = new RecordingSettlementClient();
        using var pipeline = CreateZkPipeline(
            store,
            new TestExecutor(SafeSemantic),
            new ProductionDaWriter(),
            prover,
            client);

        await pipeline.PersistAsync(BuildBatch(1, 10, H(1)));
        var reconcileTask = pipeline.ReconcileAsync();
        await prover.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var probeTask = pipeline.GetLatestDurableCheckpointAsync().AsTask();
        var completed = await Task.WhenAny(probeTask, Task.Delay(TimeSpan.FromSeconds(2)));
        Assert.AreSame(probeTask, completed, "health/checkpoint probe must not block on _reconcileGate");
        var checkpoint = await probeTask;
        Assert.IsNotNull(checkpoint);
        Assert.AreEqual(1UL, checkpoint.BatchNumber);

        prover.Release.TrySetResult();
        await reconcileTask;
    }

    [TestMethod]
    public async Task CanAdvanceReconciledWatermark_RefusesToAdvancePastWithdrawalsWhenOnlyMessageSinkWired()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient();
        var msgOnlySink = new MessageOnlySink();
        var withdrawalExecutor = new TestExecutor(SafeSemantic)
        {
            ExecutionFactory = CreateWithdrawalExecution,
        };
        using var pipeline = CreateZkPipeline(
            store,
            withdrawalExecutor,
            new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic),
            client,
            finalizedMessageProofSinks: [msgOnlySink]);

        await pipeline.PersistAsync(BuildBatch(1, 10, H(1)));
        await pipeline.ReconcileAsync();

        var watermark = await store.GetFullyReconciledWatermarkAsync(ChainId);
        Assert.AreEqual(0UL, watermark,
            "watermark must not advance past withdrawals without an IFinalizedWithdrawalProofSink");
    }

    [TestMethod]
    public async Task PublishFinalizedOutputs_PreservesProofAndWindowFinalizerPropagatesReverted()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var prover = new RecordingZkProver(SafeSemantic);
        var client = new RecordingSettlementClient { AutoFinalizeOnSubmit = false };
        var batchSink = new RegressionFinalizedBatchSink();
        var revertOnFinalize = new RecordingWindowFinalizer
        {
            WindowExpired = true,
            FinalizeEffect = () => client.SetStatus(ChainId, 1, BatchStatus.Reverted),
        };

        using var revertedPipeline = new CanonicalSettlementPipeline(
            new TestExecutor(SafeSemantic),
            new ProductionDaWriter(),
            store,
            prover,
            client,
            ZkProfile(),
            settlementWindowFinalizer: revertOnFinalize,
            finalizedBatchSinks: [batchSink]);

        await revertedPipeline.PersistAsync(BuildBatch(1, 10, H(1)));
        await revertedPipeline.ReconcileAsync(); // Submit -> Pending
        client.SetStatus(ChainId, 1, BatchStatus.Challengeable);
        await revertedPipeline.ReconcileAsync(); // Window expires -> Reverted -> rolled back immediately

        Assert.IsNull(await store.GetAsync(ChainId, 1),
            "reverted challengeable batch must be rolled back immediately in the same reconcile cycle");

        using var backend2 = new InMemoryKeyValueStore();
        using var store2 = new KeyValueProofWitnessStore(backend2);
        var client2 = new RecordingSettlementClient { AutoFinalizeOnSubmit = true };
        var batchSink2 = new RegressionFinalizedBatchSink();
        using var finPipeline = CreateZkPipeline(
            store2,
            new TestExecutor(SafeSemantic),
            new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic),
            client2,
            finalizedBatchSinks: [batchSink2]);

        await finPipeline.PersistAsync(BuildBatch(1, 10, H(1)));
        await finPipeline.ReconcileAsync();
        await finPipeline.ReconcileAsync();
        Assert.AreEqual(1, batchSink2.Batches.Count);
        Assert.IsTrue(batchSink2.Batches[0].Proof.Length > 0,
            "finalized batch sink must receive persisted manifest.Proof rather than empty bytes");
    }

    [TestMethod]
    public void L2SettlementPlugin_Wire_RejectsMessageProofSinkForNonZkProfile()
    {
        using var plugin = new L2SettlementPlugin();
        using var batchPlugin = new L2BatchPlugin();
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var nonZkProfile = ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, H(1));
        Assert.ThrowsExactly<ArgumentException>(() => plugin.Wire(
            batchPlugin,
            new TestExecutor(SafeSemantic),
            new RecordingDaWriter(),
            store,
            new RecordingNonZkProver(ProofType.Multisig),
            new RecordingSettlementClient(),
            nonZkProfile,
            finalizedMessageProofSink: new MessageOnlySink()));
    }

    private sealed class GateBlockingProver(UInt256 semantic, UInt256 vkId) : IZkExecutionProver
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ProofType Kind => ProofType.Zk;
        public UInt256 ExecutionSemanticId => semantic;
        public WitnessProofSystem WitnessProofSystem => WitnessProofSystem.Sp1;
        public UInt256 VerificationKeyId => vkId;
        public bool ProducesCryptographicProof => true;
        public async ValueTask<ProofResult> ProveAsync(ProofRequest request, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return new ProofResult
            {
                Kind = ProofType.Zk,
                Proof = new byte[] { 0x91, 0x92, 0x93 },
                PublicInputHash = StateRootCalculator.HashPublicInputs(request.PublicInputs),
            };
        }
    }

    private sealed class MessageOnlySink : IFinalizedMessageProofSink
    {
        public ValueTask PublishAsync(FinalizedMessageProof proof, CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;
    }

    private sealed class RegressionFinalizedBatchSink : IFinalizedBatchSink
    {
        public List<L2BatchCommitment> Batches { get; } = [];
        public ValueTask PublishFinalizedBatchAsync(L2BatchCommitment commitment, CancellationToken cancellationToken = default)
        {
            Batches.Add(commitment);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingNonZkProver(ProofType kind) : IL2Prover
    {
        public ProofType Kind => kind;
        public async ValueTask<ProofResult> ProveAsync(ProofRequest request, CancellationToken cancellationToken = default)
            => await Task.FromResult(new ProofResult
            {
                Kind = kind,
                Proof = new byte[] { 1 },
                PublicInputHash = StateRootCalculator.HashPublicInputs(request.PublicInputs),
            });
    }

    private sealed class RecordingDaWriter : IDAWriter
    {
        public DAMode Mode => DAMode.Local;
        public DAReceiptKind ReceiptKind => DAReceiptKind.LocalPersistence;
        public ValueTask<DAReceipt> PublishAsync(DAPublishRequest request, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new DAReceipt
            {
                Commitment = new UInt256(Neo.Cryptography.Crypto.Hash256(request.Payload.Span)),
                Pointer = new byte[] { 1 },
                Evidence = new byte[] { 1 },
                Kind = DAReceiptKind.LocalPersistence,
                Layer = DAMode.Local,
            });
        public ValueTask<bool> IsAvailableAsync(DAReceipt receipt, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(true);
    }

    private static ProofWitnessExecutionResult CreateWithdrawalExecution(SealedBatch batch)
    {
        var sender = UInt160.Parse("0x" + new string('1', 40));
        var recipient = UInt160.Parse("0x" + new string('2', 40));
        var asset = UInt160.Parse("0x" + new string('3', 40));
        var l1Asset = UInt160.Parse("0x" + new string('4', 40));
        var executionEvent = new CanonicalExecutionEvent
        {
            ScriptHash = NativeContract.L2Bridge.Hash,
            EventName = "WithdrawalEmitted",
            State = CanonicalStackStateSerializer.Serialize(new Array(null,
            [
                new ByteString(sender.GetSpan().ToArray()),
                new ByteString(recipient.GetSpan().ToArray()),
                new ByteString(asset.GetSpan().ToArray()),
                new ByteString(l1Asset.GetSpan().ToArray()),
                new Integer(100),
                new Integer(1),
            ])),
        };
        var transaction = new CanonicalTransactionEffects
        {
            Receipt = new Receipt
            {
                TxHash = TransactionHasher.Hash(batch.Transactions[0]),
                Success = true,
                GasConsumed = 17,
                StorageDeltaHash = CanonicalEffectsHasher.HashStorage([]),
                EventsHash = CanonicalEffectsHasher.HashEvents([executionEvent]),
            },
            StorageChanges = [],
            Events = [executionEvent],
        };
        var effects = new CanonicalBatchEffects { Transactions = [transaction] };
        var derived = Neo.L2.Executor.CanonicalNativeEffectsAdapter.Derive(batch.ChainId, transaction.Events);
        var wTree = new WithdrawalTree();
        foreach (var w in derived.Withdrawals) wTree.Add(w);
        return new ProofWitnessExecutionResult
        {
            ExecutionResult = new BatchExecutionResult
            {
                PostStateRoot = H(3),
                TxRoot = StateRootCalculator.ComputeTxRoot([TransactionHasher.Hash(batch.Transactions[0])]),
                ReceiptRoot = StateRootCalculator.ComputeReceiptRoot([transaction.Receipt.Hash()]),
                WithdrawalRoot = wTree.Root,
                L2ToL1MessageRoot = UInt256.Zero,
                L2ToL2MessageRoot = UInt256.Zero,
                GasConsumed = transaction.Receipt.GasConsumed,
            },
            ExecutionSemanticId = SafeSemantic,
            WitnessAuthenticated = true,
            StateWitness = "NEO4STW1"u8.ToArray(),
            Effects = CanonicalBatchEffectsSerializer.Encode(effects),
        };
    }
}
