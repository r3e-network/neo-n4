using System.IO;
using System.Threading;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;
using Neo.L2.SoftSeal.TestSupport;

namespace Neo.Plugins.L2Settlement.UnitTests;

public sealed partial class UT_CanonicalSettlementPipeline
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PendingFinality_DrainsVerifiedBatchUsingTheStoredProof(bool restart)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new InMemorySettlementClient();
        var prover = new RecordingZkProver(SafeSemantic);
        var writer = new ProductionDaWriter();
        var executor = new TestExecutor(SafeSemantic);
        using (var original = CreateZkPipeline(store, executor, writer, prover, new RecordingSettlementClient()))
            await original.PersistAsync(BuildBatch());
        var artifact = (await store.GetAsync(ChainId, 1))!;
        var recorded = BuildCommitment(artifact, artifact.ExecutionResult.PostStateRoot) with
        {
            Proof = new byte[] { 0xAD, 0xE1 },
        };
        var tx = await client.SubmitBatchAsync(recorded, artifact.PublicInputs);
        if (restart)
        {
            await store.PutProofAsync(BuildManifest(artifact));
            await store.MarkSubmissionObservedAsync(artifact.ContentHash);
        }
        using var pipeline = CreateZkPipeline(store, executor, writer, prover, client);
        await pipeline.ReconcileAsync();
        await pipeline.ReconcileAsync();
        Assert.AreEqual(BatchStatus.Finalized, await client.GetBatchStatusAsync(ChainId, 1));
        Assert.AreEqual(recorded, await client.GetBatchCommitmentAsync(ChainId, 1));
        Assert.AreEqual(tx, await client.SubmitBatchAsync(recorded, artifact.PublicInputs));
        Assert.IsTrue((await store.GetProofAsync(artifact.ContentHash))!.SettlementFinalized);
        Assert.AreEqual(1UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        Assert.AreEqual(restart ? 0 : 1, prover.ProveCount);
    }

    [TestMethod]
    public async Task PendingFinality_BoundsAttemptsAndResumesAtTheSameArtifact()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new SnapshotClient();
        var prover = new RecordingZkProver(SafeSemantic);
        var fail = true;
        var finalizer = new PendingFinalizer((_, _) =>
        {
            if (fail) throw new IOException("could not confirm");
            client.Inner.SetStatus(ChainId, 1, BatchStatus.Finalized);
        });
        client.PendingBatchFinalizer = finalizer;
        using var pipeline = new CanonicalSettlementPipeline(
            new TestExecutor(SafeSemantic), new ProductionDaWriter(), store, prover, client, ZkProfile());
        await pipeline.PersistAsync(BuildBatch(1));
        await pipeline.PersistAsync(BuildBatch(2));
        var first = (await store.GetAsync(ChainId, 1))!;
        var second = (await store.GetAsync(ChainId, 2))!;
        client.Inner.SetStatus(ChainId, 1, BatchStatus.Pending);
        client.Inner.SetCommitment(BuildCommitment(first, first.ExecutionResult.PostStateRoot));
        for (var n = 0; n < 3; n++)
            await Assert.ThrowsExactlyAsync<IOException>(async () => await pipeline.ReconcileAsync());
        await Assert.ThrowsExactlyAsync<SettlementPoisonedException>(async () => await pipeline.ReconcileAsync());
        Assert.AreEqual(3, finalizer.Calls);
        Assert.AreEqual(0, client.Inner.SubmitCount);
        Assert.IsNull(await store.GetProofAsync(second.ContentHash));
        Assert.IsTrue((await store.GetProofAsync(first.ContentHash))!.SettlementObserved);
        Assert.AreEqual(0UL, await store.GetFullyReconciledWatermarkAsync(ChainId));

        fail = false;
        await pipeline.RecoverPoisonedBatchAsync(1, first.ContentHash);
        await pipeline.ReconcileAsync();
        await pipeline.ReconcileAsync();
        Assert.AreEqual(4, finalizer.Calls);
        Assert.AreEqual(2UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        Assert.AreEqual(2, prover.ProveCount);
        CollectionAssert.AreEqual(new ulong[] { 2 }, client.Inner.SubmittedBatchNumbers);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task PendingFinality_RevertedDuringSendRollsBackWithoutResubmitting(bool failed)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new SnapshotClient();
        var executor = new TestExecutor(SafeSemantic);
        var finalizer = new PendingFinalizer((_, _) =>
        {
            client.Inner.SetStatus(ChainId, 1, BatchStatus.Reverted);
            if (failed) throw new IOException("pending status changed");
        });
        client.PendingBatchFinalizer = finalizer;
        using var pipeline = new CanonicalSettlementPipeline(
            executor, new ProductionDaWriter(), store, new RecordingZkProver(SafeSemantic), client, ZkProfile());
        await pipeline.PersistAsync(BuildBatch());
        var first = (await store.GetAsync(ChainId, 1))!;
        client.Inner.SetStatus(ChainId, 1, BatchStatus.Pending);
        client.Inner.SetCommitment(BuildCommitment(first, first.ExecutionResult.PostStateRoot));
        await pipeline.ReconcileAsync();
        Assert.AreEqual(1, finalizer.Calls);
        Assert.AreEqual(0, client.Inner.SubmitCount);
        Assert.IsNull(await store.GetAsync(ChainId, 1));
        Assert.AreEqual(1, executor.RollbackCount);
        Assert.AreEqual(0UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
    }

    private sealed class PendingFinalizer(Action<L2BatchCommitment, PublicInputs> send)
        : ISettlementPendingBatchFinalizer
    {
        public int Calls { get; private set; }

        public ValueTask FinalizePendingBatchAsync(L2BatchCommitment recorded, PublicInputs inputs,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            send(recorded, inputs);
            return ValueTask.CompletedTask;
        }
    }

    [TestMethod]
    [DataRow("confirmed")]
    [DataRow("concurrent")]
    [DataRow("failed")]
    [DataRow("cancelled")]
    [DataRow("unconfirmed")]
    [DataRow("unknown")]
    [DataRow("mismatchBefore")]
    [DataRow("mismatchAfter")]
    [DataRow("concurrentMismatch")]
    [DataRow("proofAfter")]
    [DataRow("concurrentProof")]
    [DataRow("mutatedProof")]
    public async Task PendingFinality_RechecksIdentityAndStatusBeforeAdvancing(string scenario)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new SnapshotClient();
        var prover = new RecordingZkProver(SafeSemantic);
        var pending = new PendingFinalizer((commitment, inputs) =>
        {
            Assert.AreEqual(ChainId, commitment.ChainId);
            Assert.AreEqual(1UL, commitment.BatchNumber);
            Assert.AreEqual(commitment.PublicInputHash, Neo.L2.State.StateRootCalculator.HashPublicInputs(inputs));
            CollectionAssert.AreEqual(new byte[] { 0xAB }, commitment.Proof.ToArray());
            if (scenario == "failed") throw new IOException("sender failed");
            if (scenario == "cancelled") throw new OperationCanceledException();
            if (scenario == "unconfirmed") return;
            client.Inner.SetStatus(ChainId, 1, scenario == "unknown" ? BatchStatus.Unknown : BatchStatus.Finalized);
            if (scenario is "mismatchAfter" or "concurrentMismatch")
                client.Inner.SetCommitment(commitment with { TxRoot = H(0xD3) });
            if (scenario == "mutatedProof")
            {
                System.Runtime.InteropServices.MemoryMarshal.AsMemory(commitment.Proof).Span.Clear();
                client.Inner.SetCommitment(commitment);
            }
            if (scenario is "proofAfter" or "concurrentProof")
                client.Inner.SetCommitment(commitment with { Proof = new byte[] { 0xAC } });
            if (scenario is "concurrent" or "concurrentMismatch" or "concurrentProof")
                throw new IOException("another process finalized");
        });
        client.PendingBatchFinalizer = pending;
        using var pipeline = new CanonicalSettlementPipeline(
            new TestExecutor(SafeSemantic), new ProductionDaWriter(), store, prover, client, ZkProfile());
        await pipeline.PersistAsync(BuildBatch());
        var artifact = (await store.GetAsync(ChainId, 1))!;
        var recorded = BuildCommitment(artifact, artifact.ExecutionResult.PostStateRoot) with
        {
            Proof = new byte[] { 0xAB },
        };
        client.Inner.SetStatus(ChainId, 1, BatchStatus.Pending);
        client.Inner.SetCommitment(scenario == "mismatchBefore" ? recorded with { TxRoot = H(0xD3) } : recorded);
        var success = scenario is "confirmed" or "concurrent";
        if (success)
        {
            await pipeline.ReconcileAsync();
            await pipeline.ReconcileAsync();
        }
        else if (scenario == "failed")
            await Assert.ThrowsExactlyAsync<IOException>(async () => await pipeline.ReconcileAsync());
        else if (scenario == "cancelled")
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await pipeline.ReconcileAsync());
        else
            await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await pipeline.ReconcileAsync());

        Assert.AreEqual(scenario == "mismatchBefore" ? 0 : 1, pending.Calls);
        Assert.AreEqual(scenario == "cancelled" || scenario == "mismatchBefore" ? 1 : success ? 3 : 2, client.Reads);
        Assert.AreEqual(0, client.Inner.SubmitCount);
        var manifest = (await store.GetProofAsync(artifact.ContentHash))!;
        Assert.AreEqual(scenario != "mismatchBefore", manifest.SettlementObserved);
        Assert.AreEqual(success, manifest.SettlementFinalized);
        Assert.AreEqual(success ? 1UL : 0UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        Assert.AreEqual(success ? 1 : 0, prover.AcknowledgementCount);
    }

    [TestMethod]
    [DataRow(BatchStatus.Pending, true)]
    [DataRow(BatchStatus.Challengeable, false)]
    public async Task PendingFinality_MultisigPreservesSubmissionAndSkipsChallengeWindows(
        BatchStatus status, bool finalized)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient { AutoFinalizeOnSubmit = false };
        var pending = new PendingFinalizer((commitment, _) =>
        {
            Assert.AreEqual(client.LastCommitment, commitment);
            client.SetStatus(ChainId, 1, BatchStatus.Finalized);
        });
        client.PendingBatchFinalizer = pending;
        using var pipeline = new CanonicalSettlementPipeline(
            new TestExecutor(ExecutionSemanticIds.ReferenceNoOpV1, authenticated: false),
            new ProductionDaWriter(), store, new LegacyProver(), client,
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, H(1)));
        await pipeline.PersistAsync(BuildBatch());
        await pipeline.ReconcileAsync();
        var hash = (await store.GetAsync(ChainId, 1))!.ContentHash;
        var original = (await store.GetProofAsync(hash))!.L1TransactionHash;
        Assert.IsNotNull(original);
        client.SetStatus(ChainId, 1, status);
        await pipeline.ReconcileAsync();
        await pipeline.ReconcileAsync();
        Assert.AreEqual(finalized ? 1 : 0, pending.Calls);
        Assert.AreEqual(1, client.SubmitCount);
        var manifest = (await store.GetProofAsync(hash))!;
        Assert.AreEqual(original, manifest.L1TransactionHash);
        Assert.AreEqual(finalized, manifest.SettlementFinalized);
    }
}
