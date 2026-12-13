using System.Runtime.InteropServices;
using Neo.L2.Batch;
using Neo.L2.Executor.ProofWitness;
using Neo.L2.Messaging;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;
using Neo.L2.SoftSeal.TestSupport;
using Neo.Plugins.L2Rpc;

namespace Neo.Plugins.L2Settlement.UnitTests;

public sealed partial class UT_CanonicalSettlementPipeline
{
    private sealed class ModifyingProjection : ISettlementProjection, IAtomicFinalizedOutputSink
    {
        public void RecordCommittedDeposits(uint chainId, IReadOnlyList<(ulong Nonce, ulong BatchNumber)> deposits)
        {
            if (deposits is IList<(ulong, ulong)> { IsReadOnly: false } list) list.Clear();
        }

        public void RevertBatches(uint chainId, ulong first, ulong last, IReadOnlyList<FinalizedMessageProof> messages,
            IReadOnlyList<FinalizedWithdrawalProof> withdrawals)
        {
            foreach (var item in messages) Modify(item);
            foreach (var item in withdrawals) Modify(item);
        }

        public ValueTask PublishFinalizedOutputsAsync(L2BatchCommitment commitment,
            IReadOnlyList<FinalizedMessageProof> messages, IReadOnlyList<FinalizedWithdrawalProof> withdrawals,
            CancellationToken cancellationToken = default)
        {
            foreach (var item in messages) Modify(item);
            foreach (var item in withdrawals) Modify(item);
            return ValueTask.CompletedTask;
        }

        public ValueTask PublishAsync(FinalizedMessageProof proof, CancellationToken cancellationToken = default) =>
            throw new AssertFailedException("Expected a combined callback");
        public ValueTask PublishWithdrawalProofAsync(FinalizedWithdrawalProof proof, CancellationToken cancellationToken = default) =>
            throw new AssertFailedException("Expected a combined callback");
        public ValueTask PublishFinalizedBatchAsync(L2BatchCommitment commitment, CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;
    }

    private sealed class ModifyingProofSink : IFinalizedMessageProofSink, IFinalizedWithdrawalProofSink
    {
        public ValueTask PublishAsync(FinalizedMessageProof proof, CancellationToken cancellationToken = default)
        {
            Modify(proof);
            return ValueTask.CompletedTask;
        }

        public ValueTask PublishWithdrawalProofAsync(FinalizedWithdrawalProof proof, CancellationToken cancellationToken = default)
        {
            Modify(proof);
            return ValueTask.CompletedTask;
        }
    }

    private static void Modify(FinalizedMessageProof proof)
    {
        var reader = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
        proof.MessageRoot.Deserialize(ref reader);
        MemoryMarshal.AsMemory(proof.Message.Payload).Span.Clear();
        MemoryMarshal.AsMemory(proof.Proof).Span.Clear();
    }

    private static void Modify(FinalizedWithdrawalProof proof)
    {
        var reader = new Neo.IO.MemoryReader(new byte[UInt160.Length]);
        proof.Withdrawal.L1Recipient.Deserialize(ref reader);
        MemoryMarshal.AsMemory(proof.Proof).Span.Clear();
    }

    [TestMethod]
    [DataRow(false, true)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(true, false)]
    public async Task OutputIdentity_WatermarkRejectsOnlyProofChangeBeforeNextSubmission(bool restart, bool index)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var database = new InMemoryKeyValueStore();
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, database);
        var writer = new ProductionDaWriter();
        var client = new RecordingSettlementClient();
        var executor = new TestExecutor(SafeSemantic);
        using var pipeline = CreateZkPipeline(store, executor, writer, new RecordingZkProver(SafeSemantic),
            client, finalizedBatchSinks: index ? [rpc] : []);
        await pipeline.PersistAsync(BuildBatch());
        await pipeline.ReconcileAsync();
        var recorded = client.LastCommitment! with { Proof = new byte[] { 0x33, 0x77 } };
        client.SetCommitment(recorded);
        await pipeline.ReconcileAsync();
        Assert.AreEqual(1UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        await pipeline.PersistAsync(BuildBatch(2, nonce: 8));

        using var reopened = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, database);
        using var restored = new KeyValueProofWitnessStore(backend);
        using var next = restart
            ? CreateZkPipeline(restored, executor, writer, new RecordingZkProver(SafeSemantic),
                client, finalizedBatchSinks: index ? [reopened] : [])
            : null;
        var active = next ?? pipeline;
        client.SetCommitment(recorded with { Proof = new byte[] { 0x33, 0x78 } });
        if (restart && index)
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await active.GetLatestCheckpointAsync());
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => active.ReconcileAsync());
        }
        else
        {
            await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await active.GetLatestCheckpointAsync());
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => active.ReconcileAsync());
        }
        Assert.AreEqual(1, client.SubmitCount);
        Assert.AreEqual(1UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        if (index) Assert.AreEqual(recorded, reopened.GetBatch(1));

        client.SetCommitment(recorded);
        await active.ReconcileAsync();
        Assert.AreEqual(2, client.SubmitCount);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task OutputIdentity_ProofSinksReceiveIndependentSnapshots(bool withdrawal, bool grouped)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        var client = new RecordingSettlementClient();
        var executor = withdrawal ? new TestExecutor(SafeSemantic) { ExecutionFactory = CreateWithdrawalExecution }
            : MessageExecutor();
        IFinalizedMessageProofSink first = grouped ? new ModifyingProjection() : new ModifyingProofSink();
        using var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client, finalizedMessageProofSinks: [first, rpc]);
        await pipeline.PersistAsync(BuildBatch());
        await pipeline.ReconcileAsync();
        await pipeline.ReconcileAsync();
        var artifact = (await store.GetAsync(ChainId, 1))!;
        var proofs = FinalizedMessageProofGenerator.GenerateBatchProofs(artifact);
        if (withdrawal)
        {
            var proof = proofs.Withdrawals.Single();
            CollectionAssert.AreEqual(proof.Proof.ToArray(), rpc.GetWithdrawalProof(proof.LeafHash)!.Value.ToArray());
        }
        else
        {
            var proof = proofs.Messages.Single();
            CollectionAssert.AreEqual(proof.Proof.ToArray(), rpc.GetMessageProof(proof.Message.MessageHash)!.Value.ToArray());
        }
        Assert.AreEqual(1UL, rpc.GetL1DepositStatus(0, 7)?.IncludedInBatch);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OutputIdentity_DepositSnapshotsSurviveProjectionClearingInputs(bool checkpoint)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        var client = new RecordingSettlementClient();
        using (var source = CreateZkPipeline(store, MessageExecutor(), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client,
            finalizedBatchSinks: checkpoint ? [] : [new ModifyingProjection(), rpc]))
            await source.PersistAsync(BuildBatch());
        if (checkpoint)
        {
            using var restored = CreateZkPipeline(store, MessageExecutor(), new ProductionDaWriter(),
                new RecordingZkProver(SafeSemantic), client, finalizedBatchSinks: [new ModifyingProjection(), rpc]);
            await restored.GetLatestCheckpointAsync();
        }
        Assert.AreEqual(1UL, rpc.GetL1DepositStatus(0, 7)?.IncludedInBatch);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OutputIdentity_RollbackProofsCannotBeChangedByEarlierProjection(bool withdrawal)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        using var router = new InMemoryMessageRouter();
        var client = new RecordingSettlementClient();
        var executor = withdrawal ? new TestExecutor(SafeSemantic) { ExecutionFactory = CreateWithdrawalExecution }
            : MessageExecutor();
        using var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client, finalizedMessageProofSinks: [router, rpc],
            finalizedBatchSinks: [new ModifyingProjection()]);
        await pipeline.PersistAsync(BuildBatch());
        await pipeline.ReconcileAsync();
        await pipeline.ReconcileAsync();
        var proofs = FinalizedMessageProofGenerator.GenerateBatchProofs((await store.GetAsync(ChainId, 1))!);
        client.SetStatus(ChainId, 1, BatchStatus.Reverted);
        client.CanonicalStateRoot = H(1);
        Assert.IsNull(await pipeline.GetLatestCheckpointAsync());
        Assert.AreEqual(BatchStatus.Reverted, rpc.GetBatchStatus(1));
        if (withdrawal) Assert.IsNull(rpc.GetWithdrawalProof(proofs.Withdrawals.Single().LeafHash));
        else
        {
            var hash = proofs.Messages.Single().Message.MessageHash;
            Assert.IsNull(rpc.GetMessageProof(hash));
            Assert.IsNull(await router.GetMessageProofAsync(hash));
        }
    }

    [TestMethod]
    [DataRow("reconcile")]
    [DataRow("checkpoint")]
    [DataRow("da")]
    [DataRow("retry")]
    [DataRow("pending")]
    public async Task OutputIdentity_UsesProofFromFinalizedL1SnapshotWithoutReplacingManifest(string path)
    {
        var writer = new RecordingProductionDaWriter();
        var client = new RecordingSettlementClient();
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using (var original = CreateZkPipeline(store, MessageExecutor(), writer,
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient()))
            await original.PersistAsync(BuildBatch());
        var artifact = (await store.GetAsync(ChainId, 1))!;
        client.SetStatus(ChainId, 1, BatchStatus.Finalized);
        client.CanonicalStateRoot = artifact.ExecutionResult.PostStateRoot;
        var manifest = BuildManifest(artifact) with
        {
            SubmissionState = ProofSubmissionState.Submitted,
            L1TransactionHash = H(0x71),
        };
        await store.PutProofAsync(manifest);
        if (path == "retry") await store.MarkSettlementFinalizedAsync(artifact.ContentHash);
        var recorded = BuildCommitment(artifact, artifact.ExecutionResult.PostStateRoot) with
        {
            Proof = new byte[] { 0xAD, 0xE1 },
        };
        client.SetCommitment(recorded);
        if (path == "pending")
        {
            client.SetStatus(ChainId, 1, BatchStatus.Pending);
            client.PendingBatchFinalizer = new PendingFinalizer((commitment, _) =>
            {
                Assert.AreEqual(recorded, commitment);
                client.SetStatus(ChainId, 1, BatchStatus.Finalized);
            });
        }
        using var database = new InMemoryKeyValueStore();
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, database);
        var batchOnly = new RecordingFinalizedBatchSink();
        var prover = new RecordingZkProver(SafeSemantic);
        using var pipeline = CreateZkPipeline(store, MessageExecutor(), writer, prover, client,
            finalizedMessageProofSinks: [rpc], finalizedBatchSinks: [batchOnly]);
        if (path == "da") await pipeline.RecoverFromDaAsync(artifact.DAReceipt, new RecordingProductionDaReader(writer));
        else if (path == "checkpoint") await pipeline.GetLatestCheckpointAsync();
        else await pipeline.ReconcileAsync();

        using var reopened = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity, database);
        var published = reopened.GetBatch(1);
        Assert.IsNotNull(published);
        CollectionAssert.AreEqual(recorded.Proof.ToArray(), published.Proof.ToArray(), "RPC must preserve L1 proof bytes");
        Assert.AreEqual(recorded, published);
        Assert.AreEqual(recorded, batchOnly.Commitments.Single());
        var digest = new UInt256(Neo.Cryptography.Crypto.Hash256(BatchSerializer.Encode(recorded)));
        Assert.AreEqual(digest, reopened.GetBatchStatusWithCommitmentHash(1).CommitmentHash);
        var saved = (await store.GetProofAsync(artifact.ContentHash))!;
        Assert.IsTrue(saved.SettlementFinalized);
        Assert.AreEqual(manifest.L1TransactionHash, saved.L1TransactionHash);
        CollectionAssert.AreEqual(manifest.Proof.ToArray(), saved.Proof.ToArray());
        Assert.AreEqual(0, prover.ProveCount);
        Assert.AreEqual(0, client.SubmitCount);

        client.SetCommitment(recorded with { Proof = new byte[] { 0xAD, 0xE2 } });
        if (path == "da")
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                await pipeline.RecoverFromDaAsync(artifact.DAReceipt, new RecordingProductionDaReader(writer)));
        else if (path == "checkpoint")
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await pipeline.GetLatestCheckpointAsync());
        else
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.ReconcileAsync());
        Assert.AreEqual(recorded, batchOnly.Commitments.Single());
        Assert.AreEqual(recorded, rpc.GetBatch(1));
    }

    [TestMethod]
    [DataRow("checkpoint")]
    [DataRow("da")]
    [DataRow("reconcile")]
    public async Task OutputIdentity_FailedPublicationBindsProofBeforeRetryWithoutRpc(string path)
    {
        using var backend = new InMemoryKeyValueStore();
        var client = new RecordingSettlementClient();
        var writer = new RecordingProductionDaWriter();
        var prover = new RecordingZkProver(SafeSemantic);
        var sink = new RecordingFinalizedMessageProofSink { FailNext = true };
        ProofWitnessArtifactV1 artifact;
        L2BatchCommitment recorded;
        async Task Observe(CanonicalSettlementPipeline pipeline, ProofWitnessArtifactV1 batch)
        {
            if (path == "checkpoint") await pipeline.GetLatestCheckpointAsync();
            else if (path == "da")
                await pipeline.RecoverFromDaAsync(batch.DAReceipt, new RecordingProductionDaReader(writer));
            else await pipeline.ReconcileAsync();
        }

        using (var store = new KeyValueProofWitnessStore(backend))
        using (var source = CreateZkPipeline(store, MessageExecutor(), writer, prover, client,
            finalizedMessageProofSinks: [sink]))
        {
            await source.PersistAsync(BuildBatch());
            artifact = (await store.GetAsync(ChainId, 1))!;
            if (path != "da") await store.PutProofAsync(BuildManifest(artifact));
            recorded = BuildCommitment(artifact, artifact.ExecutionResult.PostStateRoot) with
            {
                Proof = new byte[] { 0xAE, 0xB3 },
            };
            client.CanonicalStateRoot = artifact.ExecutionResult.PostStateRoot;
            client.SetCommitment(recorded);
            client.SetStatus(ChainId, 1, BatchStatus.Finalized);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Observe(source, artifact));
            Assert.AreEqual(0UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
            Assert.IsTrue((await store.GetProofAsync(artifact.ContentHash))!.SettlementFinalized);
        }

        using var restored = new KeyValueProofWitnessStore(backend);
        Assert.AreEqual(BatchSerializer.ComputeCommitmentHash(recorded),
            await restored.GetFinalizedCommitmentHashAsync(artifact.ContentHash));
        using var next = CreateZkPipeline(restored, MessageExecutor(), writer, prover, client,
            finalizedMessageProofSinks: [sink]);
        client.SetCommitment(recorded with { Proof = new byte[] { 0xAE, 0xB4 } });
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Observe(next, artifact));
        Assert.AreEqual(1, sink.AttemptCount);
        Assert.AreEqual(0, prover.AcknowledgementCount);
        client.SetCommitment(recorded);
        await Observe(next, artifact);
        Assert.AreEqual(2, sink.AttemptCount);
        Assert.AreEqual(1, sink.Proofs.Count);
        Assert.AreEqual(0, client.SubmitCount);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OutputIdentity_RocksDbRestartChecksWatermarkWithoutRpc(bool legacy)
    {
        var folder = Directory.CreateTempSubdirectory("n4-finalized-witness-");
        try
        {
            var client = new RecordingSettlementClient();
            var writer = new ProductionDaWriter();
            CanonicalSettlementPipeline Open(KeyValueProofWitnessStore store) =>
                CreateZkPipeline(store, new TestExecutor(SafeSemantic), writer, new RecordingZkProver(SafeSemantic), client);
            UInt256 id;
            L2BatchCommitment accepted;
            using (var db = new RocksDbKeyValueStore(folder.FullName))
            using (var store = new KeyValueProofWitnessStore(db))
            using (var pipeline = Open(store))
            {
                await pipeline.PersistAsync(BuildBatch());
                await pipeline.ReconcileAsync();
                accepted = client.LastCommitment! with { Proof = new byte[] { 0xE3 } };
                client.SetCommitment(accepted);
                await pipeline.ReconcileAsync();
                id = (await store.GetAsync(ChainId, 1))!.ContentHash;
                Assert.AreEqual(1UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
                if (legacy) Assert.IsTrue(db.Delete(db.EnumeratePrefix("PWFC"u8).Single().Key));
            }
            var hash = BatchSerializer.ComputeCommitmentHash(accepted);
            if (legacy)
            {
                using var db = new RocksDbKeyValueStore(folder.FullName);
                using var store = new KeyValueProofWitnessStore(db);
                using var pipeline = Open(store);
                Assert.IsNull(await store.GetFinalizedCommitmentHashAsync(id));
                await pipeline.ReconcileAsync();
                Assert.AreEqual(hash, await store.GetFinalizedCommitmentHashAsync(id));
            }
            using (var db = new RocksDbKeyValueStore(folder.FullName))
            using (var store = new KeyValueProofWitnessStore(db))
            using (var pipeline = Open(store))
            {
                client.SetCommitment(accepted with { Proof = new byte[] { 0xE4 } });
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.ReconcileAsync());
                Assert.AreEqual(hash, await store.GetFinalizedCommitmentHashAsync(id));
                Assert.AreEqual(1UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
                client.SetCommitment(accepted);
                await pipeline.ReconcileAsync();
                Assert.AreEqual(1, client.SubmitCount);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    private sealed class CallbackBatchSink(Func<ValueTask> callback) : IFinalizedBatchSink
    {
        public ValueTask PublishFinalizedBatchAsync(L2BatchCommitment commitment,
            CancellationToken cancellationToken = default) => callback();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OutputIdentity_RollbackDuringPublicationCannotAdvanceReplacement(bool refinalized)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var other = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient();
        var prover = new RecordingZkProver(SafeSemantic);
        var replacement = false;
        var sink = new CallbackBatchSink(async () =>
        {
            if (replacement) return;
            var first = (await other.GetAsync(ChainId, 1))!;
            var rollback = await other.QuarantineRevertedTailAsync(ChainId, 1, first.ContentHash);
            await other.CompleteSettlementRollbackAsync(rollback);
            await other.CommitAsync(first);
            await other.PutProofAsync(BuildManifest(first));
            var next = client.LastCommitment! with { Proof = new byte[] { 0x98, 0x23 } };
            client.SetCommitment(next);
            if (refinalized)
                await other.MarkSettlementFinalizedWithCommitmentAsync(first.ContentHash,
                    BatchSerializer.ComputeCommitmentHash(next));
            replacement = true;
        });
        using var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            prover, client, finalizedBatchSinks: [sink]);
        await pipeline.PersistAsync(BuildBatch());
        await pipeline.ReconcileAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => pipeline.ReconcileAsync());
        Assert.IsTrue(replacement);
        Assert.AreEqual(0UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        Assert.AreEqual(0, prover.AcknowledgementCount);
        var artifact = (await store.GetAsync(ChainId, 1))!;
        Assert.IsNull(await store.GetSettlementRecoveryAsync(artifact.ContentHash));
        await pipeline.ReconcileAsync();
        Assert.AreEqual(1UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        Assert.AreEqual(1, prover.AcknowledgementCount);
        Assert.AreEqual(1, client.SubmitCount);
    }

    private sealed class ModifyingBatchSink : IFinalizedBatchSink
    {
        public ValueTask PublishFinalizedBatchAsync(L2BatchCommitment commitment, CancellationToken cancellationToken = default)
        {
            var reader = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
            commitment.PostStateRoot.Deserialize(ref reader);
            MemoryMarshal.AsMemory(commitment.Proof).Span.Clear();
            return ValueTask.CompletedTask;
        }
    }

    [TestMethod]
    public async Task OutputIdentity_BatchSinkCannotChangeAnotherSinkOrReconciliationIdentity()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient();
        var recorder = new RecordingFinalizedBatchSink();
        using var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client, finalizedBatchSinks: [new ModifyingBatchSink(), recorder]);
        await pipeline.PersistAsync(BuildBatch());
        await pipeline.ReconcileAsync();
        await pipeline.ReconcileAsync();
        var expected = await client.GetBatchCommitmentAsync(ChainId, 1);
        Assert.AreEqual(expected, recorder.Commitments.Single());
        await pipeline.ReconcileAsync();
        Assert.AreEqual(1UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
    }
}
