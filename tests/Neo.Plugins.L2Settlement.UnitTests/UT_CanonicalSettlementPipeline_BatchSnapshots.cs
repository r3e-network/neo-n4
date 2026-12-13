using System.IO;
using System.Threading;
using Neo.L2.Persistence;
using Neo.L2.SoftSeal.TestSupport;

namespace Neo.Plugins.L2Settlement.UnitTests;

public sealed partial class UT_CanonicalSettlementPipeline
{
    private sealed class SnapshotClient : ISettlementClient, ISettlementBatchSnapshotClient
    {
        public RecordingSettlementClient Inner { get; init; } = new();
        public ISettlementPendingBatchFinalizer? PendingBatchFinalizer { get; set; }
        public int Reads { get; private set; }
        public Func<SettlementBatchSnapshot, SettlementBatchSnapshot>? Rewrite { get; set; }

        public ValueTask<UInt256> SubmitBatchAsync(L2BatchCommitment commitment, PublicInputs inputs,
            CancellationToken cancellationToken = default)
            => Inner.SubmitBatchAsync(commitment, inputs, cancellationToken);

        public ValueTask<UInt256> GetCanonicalStateRootAsync(uint chainId, CancellationToken cancellationToken = default)
            => Inner.GetCanonicalStateRootAsync(chainId, cancellationToken);

        public ValueTask<BatchStatus> GetBatchStatusAsync(uint chainId, ulong batchNumber,
            CancellationToken cancellationToken = default) => throw new AssertFailedException("separate status read");

        public ValueTask<L2BatchCommitment> GetBatchCommitmentAsync(uint chainId, ulong batchNumber,
            CancellationToken cancellationToken = default) => throw new AssertFailedException("separate commitment read");

        public async ValueTask<SettlementBatchSnapshot> GetBatchSnapshotAsync(uint chainId, ulong batchNumber,
            CancellationToken cancellationToken = default)
        {
            Reads++;
            var status = await Inner.GetBatchStatusAsync(chainId, batchNumber, cancellationToken);
            var commitment = status is BatchStatus.Unknown or BatchStatus.Reverted ? null
                : await Inner.GetBatchCommitmentAsync(chainId, batchNumber, cancellationToken);
            var snapshot = new SettlementBatchSnapshot(status, commitment);
            return Rewrite is null ? snapshot : Rewrite(snapshot);
        }
    }

    [TestMethod]
    [DataRow(BatchStatus.Finalized)]
    [DataRow(BatchStatus.Pending)]
    [DataRow(BatchStatus.Challengeable)]
    public async Task BatchSnapshot_DaRecoveryUsesTheRecordedCommitment(BatchStatus status)
    {
        var (artifact, writer, recorded) = await CreateRecoverySourceAsync(status);
        var client = new SnapshotClient { Inner = recorded };
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var executor = new TestExecutor(SafeSemantic);
        using var pipeline = CreateZkPipeline(store, executor, writer, new RecordingZkProver(SafeSemantic), client);
        var reader = new RecordingProductionDaReader(writer);
        client.Rewrite = view => view with { Commitment = null };
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await pipeline.RecoverFromDaAsync(artifact.DAReceipt, reader));
        Assert.IsNull(await store.GetAsync(ChainId, 1));
        Assert.AreEqual(0, executor.ApplyCount);
        client.Rewrite = null;
        var root = await pipeline.RecoverFromDaAsync(artifact.DAReceipt, reader);
        Assert.AreEqual(artifact.ExecutionResult.PostStateRoot, root);
        Assert.AreEqual(2, client.Reads);
        var manifest = await store.GetProofAsync(artifact.ContentHash);
        Assert.IsNotNull(manifest);
        Assert.IsTrue(manifest.SettlementObserved);
        Assert.AreEqual(status == BatchStatus.Finalized, manifest.SettlementFinalized);
        Assert.AreEqual(0, recorded.SubmitCount);
    }

    [TestMethod]
    public async Task BatchSnapshot_ReversionRestoresLastRetainedHeight()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new SnapshotClient();
        var executor = new TestExecutor(SafeSemantic);
        using var pipeline = CreateZkPipeline(store, executor, new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client);
        for (ulong n = 1; n <= 2; n++)
        {
            await pipeline.PersistAsync(BuildBatch(n, nonce: n));
            await pipeline.ReconcileAsync();
            await pipeline.ReconcileAsync();
        }
        client.Inner.SetStatus(ChainId, 2, BatchStatus.Reverted);
        client.Inner.CanonicalStateRoot = (await store.GetAsync(ChainId, 1))!.ExecutionResult.PostStateRoot;
        await pipeline.ReconcileAsync();
        Assert.IsNull(await store.GetAsync(ChainId, 2));
        Assert.AreEqual(1UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        Assert.AreEqual(1, executor.RollbackCount);
    }

    [TestMethod]
    public async Task BatchSnapshot_UsesOneReadForObservationAndIdleRefresh()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new SnapshotClient();
        using var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client);
        var batch = BuildBatch();
        await pipeline.PersistAsync(batch);
        await pipeline.ReconcileAsync();
        await pipeline.ReconcileAsync();
        Assert.AreEqual(2, client.Reads);
        Assert.AreEqual(1UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        await pipeline.ReconcileAsync();
        Assert.AreEqual(3, client.Reads);
        await pipeline.PersistAsync(batch);
        await pipeline.GetLatestCheckpointAsync();
        Assert.AreEqual(5, client.Reads);
        Assert.AreEqual(1, client.Inner.SubmitCount);
    }

    [TestMethod]
    [DataRow("unknown")]
    [DataRow("reverted")]
    [DataRow("missing")]
    [DataRow("chain")]
    [DataRow("height")]
    [DataRow("state")]
    [DataRow("status")]
    [DataRow("null")]
    public async Task BatchSnapshot_InvalidViewCannotAdvanceWatermark(string change)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new SnapshotClient();
        using var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client);
        await pipeline.PersistAsync(BuildBatch());
        await pipeline.ReconcileAsync();
        client.Rewrite = snapshot => change switch
        {
            "unknown" => snapshot with { Status = BatchStatus.Unknown },
            "reverted" => snapshot with { Status = BatchStatus.Reverted },
            "missing" => snapshot with { Commitment = null },
            "chain" => snapshot with { Commitment = snapshot.Commitment! with { ChainId = 17 } },
            "height" => snapshot with { Commitment = snapshot.Commitment! with { BatchNumber = 2 } },
            "state" => snapshot with { Commitment = snapshot.Commitment! with { PostStateRoot = H(0xCE) } },
            "status" => snapshot with { Status = (BatchStatus)128 },
            _ => null!,
        };
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.ReconcileAsync());
        Assert.AreEqual(0UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        var artifact = await store.GetAsync(ChainId, 1);
        Assert.IsFalse((await store.GetProofAsync(artifact!.ContentHash))!.SettlementFinalized);
        client.Rewrite = null;
        await pipeline.ReconcileAsync();
        Assert.AreEqual(1UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        Assert.AreEqual(1, client.Inner.SubmitCount);
    }

    [TestMethod]
    [DataRow(BatchStatus.Unknown)]
    [DataRow(BatchStatus.Pending)]
    [DataRow(BatchStatus.Reverted)]
    public async Task BatchSnapshot_SplitReadCannotMarkChangedHeightFinal(BatchStatus next)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient();
        using var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic), new ProductionDaWriter(),
            new RecordingZkProver(SafeSemantic), client);
        await pipeline.PersistAsync(BuildBatch());
        await pipeline.ReconcileAsync();
        client.AfterCommitmentRead = () => client.SetStatus(ChainId, 1, next);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => pipeline.ReconcileAsync());
        Assert.AreEqual(0UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        var artifact = await store.GetAsync(ChainId, 1);
        Assert.IsFalse((await store.GetProofAsync(artifact!.ContentHash))!.SettlementFinalized);
        client.AfterCommitmentRead = null;
        client.SetStatus(ChainId, 1, BatchStatus.Finalized);
        await pipeline.ReconcileAsync();
        Assert.AreEqual(1UL, await store.GetFullyReconciledWatermarkAsync(ChainId));
        Assert.AreEqual(1, client.SubmitCount);
    }
}
