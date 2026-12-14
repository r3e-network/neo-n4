using System.Linq;
using Neo.L2.Batch;
using Neo.L2.Executor.ProofWitness;
using Neo.L2.Persistence;
using Neo.L2.SoftSeal.TestSupport;
using Neo.L2.State;
using Neo.Plugins.L2Rpc;

namespace Neo.Plugins.L2Settlement.UnitTests;

public sealed partial class UT_CanonicalSettlementPipeline
{
    [TestMethod]
    public async Task RecoverFromDa_UnknownBatch_ReplaysCommitsAndReconciles()
    {
        using var sourceBackend = new InMemoryKeyValueStore();
        using var sourceStore = new KeyValueProofWitnessStore(sourceBackend);
        var writer = new RecordingProductionDaWriter();
        using (var source = CreateZkPipeline(
            sourceStore,
            new TestExecutor(SafeSemantic),
            writer,
            new RecordingZkProver(SafeSemantic),
            new RecordingSettlementClient()))
        {
            await source.PersistAsync(BuildBatch());
        }
        var original = (await sourceStore.GetAsync(ChainId, 1))!;

        using var recoveredBackend = new InMemoryKeyValueStore();
        using var recoveredStore = new KeyValueProofWitnessStore(recoveredBackend);
        var executor = new TestExecutor(SafeSemantic);
        var client = new RecordingSettlementClient();
        var reader = new RecordingProductionDaReader(writer);
        using var rpc = new InMemoryL2RpcStore(ChainId, SecurityLevel.Validity);
        using var recovered = CreateZkPipeline(
            recoveredStore,
            executor,
            writer,
            new RecordingZkProver(SafeSemantic),
            client, finalizedBatchSinks: [rpc]);

        Assert.AreEqual(original.ExecutionResult.PostStateRoot,
            await recovered.RecoverFromDaAsync(original.DAReceipt, reader));
        Assert.AreEqual(new DepositStatus(0, 7, true, 1), rpc.GetL1DepositStatus(0, 7));
        Assert.AreEqual(BatchStatus.Unknown, rpc.GetBatchStatus(1));
        var artifact = (await recoveredStore.GetAsync(ChainId, 1))!;
        CollectionAssert.AreEqual(
            ProofWitnessArtifactSerializer.Encode(original),
            ProofWitnessArtifactSerializer.Encode(artifact));
        Assert.AreEqual(1, executor.ApplyCount);
        Assert.IsNull(await recoveredStore.GetProofAsync(artifact.ContentHash));

        Assert.AreEqual(artifact.ExecutionResult.PostStateRoot,
            await recovered.RecoverFromDaAsync(original.DAReceipt, reader));
        Assert.AreEqual(1, executor.ApplyCount, "idempotent recovery must reuse the immutable artifact");
        Assert.AreEqual(2, reader.ReadCount);

        await recovered.ReconcileAsync();
        await recovered.ReconcileAsync();
        Assert.AreEqual(1, client.SubmitCount);
        Assert.IsNotNull(client.LastCommitment);
        Assert.AreEqual(artifact.DAReceipt.Commitment, client.LastCommitment.DACommitment);
        Assert.AreEqual(artifact.ExecutionResult.PostStateRoot, client.LastCommitment.PostStateRoot);
        var manifest = (await recoveredStore.GetProofAsync(artifact.ContentHash))!;
        Assert.IsTrue(manifest.SettlementFinalized);
        Assert.AreEqual(BatchStatus.Finalized, rpc.GetBatchStatus(1));
        Assert.AreEqual(1, rpc.DepositCount);
    }

    [TestMethod]
    public async Task RecoverFromDa_FinalizedBatch_MatchesL1WithoutGenesisRootRegressionCheck()
    {
        using var sourceBackend = new InMemoryKeyValueStore();
        using var sourceStore = new KeyValueProofWitnessStore(sourceBackend);
        var writer = new RecordingProductionDaWriter();
        var sourceClient = new RecordingSettlementClient();
        using (var source = CreateZkPipeline(
            sourceStore,
            new TestExecutor(SafeSemantic),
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
        using var recovered = CreateZkPipeline(
            recoveredStore,
            new TestExecutor(SafeSemantic),
            writer,
            new RecordingZkProver(SafeSemantic),
            client);

        Assert.AreEqual(original.ExecutionResult.PostStateRoot,
            await recovered.RecoverFromDaAsync(
                original.DAReceipt, new RecordingProductionDaReader(writer)));
        var artifact = await recoveredStore.GetAsync(ChainId, 1);
        Assert.IsNotNull(artifact);
        Assert.AreEqual(original.ContentHash, artifact.ContentHash);

        var manifest = await recoveredStore.GetProofAsync(artifact.ContentHash);
        Assert.IsNotNull(manifest);
        Assert.IsTrue(manifest.SettlementFinalized);
        Assert.IsTrue(manifest.SettlementObserved);
    }

    private static async Task<(ProofWitnessArtifactV1 Artifact, RecordingProductionDaWriter Writer,
        RecordingSettlementClient Client)> CreateRecoverySourceAsync(BatchStatus status)
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var writer = new RecordingProductionDaWriter();
        using var source = CreateZkPipeline(store, new TestExecutor(SafeSemantic), writer,
            new RecordingZkProver(SafeSemantic), new RecordingSettlementClient());
        await source.PersistAsync(BuildBatch());
        var artifact = (await store.GetAsync(ChainId, 1))!;
        var client = new RecordingSettlementClient();
        if (status == BatchStatus.Finalized)
            client.CanonicalStateRoot = artifact.ExecutionResult.PostStateRoot;
        client.SetStatus(ChainId, 1, status);
        client.SetCommitment(BuildCommitment(artifact, artifact.ExecutionResult.PostStateRoot));
        return (artifact, writer, client);
    }

    [TestMethod]
    public async Task RecoverFromDa_RocksDbRestartAfterArtifactCommitRepairsManifestBeforePublishing()
    {
        var (artifact, writer, client) = await CreateRecoverySourceAsync(BatchStatus.Finalized);
        var reader = new RecordingProductionDaReader(writer);
        var prover = new RecordingZkProver(SafeSemantic) { FailAllProofs = true };
        var sink = new RecordingFinalizedBatchSink();
        var directory = Directory.CreateTempSubdirectory("neo-da-resume-");
        try
        {
            using (var database = new RocksDbKeyValueStore(directory.FullName))
            using (var firstStore = new KeyValueProofWitnessStore(database))
            {
                var first = new DurabilityCheckingExecutor(firstStore) { FailNextStateCommit = true };
                using var pipeline = CreateZkPipeline(firstStore, first, writer, prover, client,
                    finalizedBatchSinks: [sink]);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                    await pipeline.RecoverFromDaAsync(artifact.DAReceipt, reader));
                Assert.AreEqual(artifact.ContentHash, first.LastDurableContentHash);
                Assert.IsNull(await firstStore.GetProofAsync(artifact.ContentHash));
                Assert.IsEmpty(sink.Commitments);
                Assert.AreEqual(0, prover.AcknowledgementCount);
            }

            using var reopened = new RocksDbKeyValueStore(directory.FullName);
            using var store = new KeyValueProofWitnessStore(reopened);
            var executor = new DurabilityCheckingExecutor(store);
            using var recovered = CreateZkPipeline(store, executor, writer, prover, client,
                finalizedBatchSinks: [sink]);
            var root = await recovered.RecoverFromDaAsync(artifact.DAReceipt, reader);
            Assert.AreEqual(artifact.ExecutionResult.PostStateRoot, root);
            Assert.AreEqual(0, executor.ApplyCount);
            Assert.AreEqual(artifact.ContentHash, executor.LastCommittedContentHash);
            var manifest = await store.GetProofAsync(artifact.ContentHash);
            Assert.IsNotNull(manifest);
            Assert.IsTrue(manifest.SettlementFinalized);
            Assert.IsTrue(manifest.SettlementObserved);
            Assert.AreEqual(BuildCommitment(artifact, root), sink.Commitments.Single());
            Assert.AreEqual(0, prover.ProveCount);
            Assert.AreEqual(artifact.ContentHash, prover.LastAcknowledgedArtifact);
            Assert.AreEqual(0, client.SubmitCount);
            Assert.AreEqual(root, (await recovered.GetLatestCheckpointAsync())!.PostStateRoot);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [TestMethod]
    [DataRow(BatchStatus.Pending)]
    [DataRow(BatchStatus.Challengeable)]
    public async Task RecoverFromDa_PreparedProofAdvancesThroughObservationAndFinality(BatchStatus status)
    {
        var (artifact, writer, client) = await CreateRecoverySourceAsync(status);
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await store.CommitAsync(artifact);
        var prepared = BuildManifest(artifact) with
        {
            SubmissionState = ProofSubmissionState.Submitted,
            L1TransactionHash = H(0x71),
        };
        await store.PutProofAsync(prepared);
        var reader = new RecordingProductionDaReader(writer);
        var prover = new RecordingZkProver(SafeSemantic);
        var sink = new RecordingFinalizedBatchSink();
        using var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic), writer, prover,
            client, finalizedBatchSinks: [sink]);

        await pipeline.RecoverFromDaAsync(artifact.DAReceipt, reader);
        var observed = (await store.GetProofAsync(artifact.ContentHash))!;
        Assert.IsTrue(observed.SettlementObserved);
        Assert.IsFalse(observed.SettlementFinalized);
        Assert.IsEmpty(sink.Commitments);
        Assert.AreEqual(0, prover.AcknowledgementCount);

        client.SetStatus(ChainId, 1, BatchStatus.Finalized);
        await pipeline.RecoverFromDaAsync(artifact.DAReceipt, reader);
        var finalized = (await store.GetProofAsync(artifact.ContentHash))!;
        Assert.IsTrue(finalized.SettlementFinalized);
        Assert.AreEqual(prepared.L1TransactionHash, finalized.L1TransactionHash);
        CollectionAssert.AreEqual(prepared.Proof.ToArray(), finalized.Proof.ToArray());
        Assert.AreEqual(1, sink.Commitments.Count);
        Assert.AreEqual(1, prover.AcknowledgementCount);
        Assert.AreEqual(0, prover.ProveCount);
        Assert.AreEqual(0, client.SubmitCount);
    }

    [TestMethod]
    [DataRow(BatchStatus.Unknown, false)]
    [DataRow(BatchStatus.Pending, true)]
    [DataRow(BatchStatus.Challengeable, true)]
    public async Task RecoverFromDa_L1RegressionStopsBeforeStateReplay(BatchStatus status, bool finalized)
    {
        var (artifact, writer, client) = await CreateRecoverySourceAsync(status);
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        await store.CommitAsync(artifact);
        var manifest = BuildManifest(artifact) with
        {
            SubmissionState = ProofSubmissionState.SettlementObserved,
            SettlementFinalized = finalized,
        };
        await store.PutProofAsync(manifest);
        var executor = new DurabilityCheckingExecutor(store);
        var prover = new RecordingZkProver(SafeSemantic);
        using var pipeline = CreateZkPipeline(store, executor, writer, prover, client);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await pipeline.RecoverFromDaAsync(artifact.DAReceipt, new RecordingProductionDaReader(writer)));
        Assert.AreEqual(0, executor.StateCommitCount);
        Assert.AreEqual(0, prover.AcknowledgementCount);
        Assert.AreEqual(manifest, await store.GetProofAsync(artifact.ContentHash));
    }

    [TestMethod]
    public async Task RecoverFromDa_MissingRecordedProofRetriesProverWithoutReexecuting()
    {
        var (artifact, writer, client) = await CreateRecoverySourceAsync(BatchStatus.Finalized);
        client.SetCommitment(BuildCommitment(artifact, artifact.ExecutionResult.PostStateRoot) with
        {
            Proof = ReadOnlyMemory<byte>.Empty,
        });
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var executor = new TestExecutor(SafeSemantic);
        var reader = new RecordingProductionDaReader(writer);
        var prover = new RecordingZkProver(SafeSemantic) { FailNextProof = true };
        var sink = new RecordingFinalizedBatchSink();
        using var pipeline = CreateZkPipeline(store, executor, writer, prover, client, finalizedBatchSinks: [sink]);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await pipeline.RecoverFromDaAsync(artifact.DAReceipt, reader));
        Assert.IsNull(await store.GetProofAsync(artifact.ContentHash));
        Assert.AreEqual(0, prover.AcknowledgementCount);
        Assert.IsEmpty(sink.Commitments);

        await pipeline.RecoverFromDaAsync(artifact.DAReceipt, reader);
        Assert.AreEqual(2, prover.ProveCount);
        Assert.AreEqual(1, executor.ApplyCount);
        Assert.AreEqual(0, client.SubmitCount);
        Assert.AreEqual(1, prover.AcknowledgementCount);
        var manifest = (await store.GetProofAsync(artifact.ContentHash))!;
        Assert.IsTrue(manifest.SettlementFinalized);
        Assert.IsFalse(manifest.Proof.IsEmpty, "DA recovery must regenerate the missing local proof");
        var recorded = await client.GetBatchCommitmentAsync(ChainId, 1);
        Assert.IsTrue(recorded.Proof.IsEmpty);
        Assert.AreEqual(recorded, sink.Commitments.Single(), "Regeneration must preserve the exact published L1 identity");
    }

    [TestMethod]
    public async Task RecoverFromDa_FailedOutputSupplyRetriesBeforeAcknowledgingProof()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var writer = new RecordingProductionDaWriter();
        var executor = MessageExecutor();
        var prover = new RecordingZkProver(SafeSemantic);
        var client = new RecordingSettlementClient();
        var sink = new RecordingFinalizedMessageProofSink { FailNext = true };
        using var pipeline = CreateZkPipeline(store, executor, writer, prover, client,
            finalizedMessageProofSinks: [sink]);
        await pipeline.PersistAsync(BuildBatch());
        var artifact = (await store.GetAsync(ChainId, 1))!;
        var reader = new RecordingProductionDaReader(writer);
        client.SetCommitment(BuildCommitment(artifact, artifact.ExecutionResult.PostStateRoot));
        client.SetStatus(ChainId, 1, BatchStatus.Finalized);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await pipeline.RecoverFromDaAsync(artifact.DAReceipt, reader));
        Assert.IsTrue((await store.GetProofAsync(artifact.ContentHash))!.SettlementFinalized);
        Assert.AreEqual(0, prover.AcknowledgementCount);

        await pipeline.RecoverFromDaAsync(artifact.DAReceipt, reader);
        Assert.AreEqual(2, sink.AttemptCount);
        Assert.AreEqual(1, sink.Proofs.Count);
        Assert.AreEqual(artifact.ContentHash, prover.LastAcknowledgedArtifact);
        Assert.AreEqual(1, executor.ApplyCount);
        Assert.AreEqual(0, prover.ProveCount);
        Assert.AreEqual(0, client.SubmitCount);
    }

    [TestMethod]
    public async Task RecoverFromDa_UnpersistedFinalityCannotPublishOrAcknowledge()
    {
        var (artifact, writer, client) = await CreateRecoverySourceAsync(BatchStatus.Finalized);
        using var backend = new InMemoryKeyValueStore();
        using var inner = new KeyValueProofWitnessStore(backend);
        using var store = new InstrumentedWitnessStore(inner) { DropFinalizedMark = true };
        await store.CommitAsync(artifact);
        await store.PutProofAsync(BuildManifest(artifact));
        var sink = new RecordingFinalizedBatchSink();
        var prover = new RecordingZkProver(SafeSemantic);
        using var pipeline = CreateZkPipeline(store, new TestExecutor(SafeSemantic), writer, prover, client,
            finalizedBatchSinks: [sink]);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await pipeline.RecoverFromDaAsync(artifact.DAReceipt, new RecordingProductionDaReader(writer)));
        Assert.IsEmpty(sink.Commitments);
        Assert.AreEqual(0, prover.AcknowledgementCount);
        Assert.IsFalse((await store.GetProofAsync(artifact.ContentHash))!.SettlementFinalized);
    }

    [TestMethod]
    public async Task RecoverFromDa_ObservedBatch_RequiresCommitmentReaderAndRejectsConflict()
    {
        using var sourceBackend = new InMemoryKeyValueStore();
        using var sourceStore = new KeyValueProofWitnessStore(sourceBackend);
        var writer = new RecordingProductionDaWriter();
        using (var source = CreateZkPipeline(
            sourceStore,
            new TestExecutor(SafeSemantic),
            writer,
            new RecordingZkProver(SafeSemantic),
            new RecordingSettlementClient()))
        {
            await source.PersistAsync(BuildBatch());
        }
        var original = (await sourceStore.GetAsync(ChainId, 1))!;
        var reader = new RecordingProductionDaReader(writer);

        using var statusBackend = new InMemoryKeyValueStore();
        using var statusStore = new KeyValueProofWitnessStore(statusBackend);
        var statusExecutor = new TestExecutor(SafeSemantic);
        using var statusOnly = CreateZkPipeline(
            statusStore,
            statusExecutor,
            writer,
            new RecordingZkProver(SafeSemantic),
            new StatusOnlySettlementClient(BatchStatus.Finalized));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await statusOnly.RecoverFromDaAsync(original.DAReceipt, reader));
        Assert.AreEqual(0, statusExecutor.ApplyCount);
        Assert.IsNull(await statusStore.GetAsync(ChainId, 1));

        using var conflictBackend = new InMemoryKeyValueStore();
        using var conflictStore = new KeyValueProofWitnessStore(conflictBackend);
        var conflictExecutor = new TestExecutor(SafeSemantic);
        var conflictClient = new RecordingSettlementClient
        {
            CanonicalStateRoot = original.ExecutionResult.PostStateRoot,
        };
        conflictClient.SetStatus(ChainId, 1, BatchStatus.Finalized);
        conflictClient.SetCommitment(BuildCommitment(original, H(0xEE)));
        using var conflict = CreateZkPipeline(
            conflictStore,
            conflictExecutor,
            writer,
            new RecordingZkProver(SafeSemantic),
            conflictClient);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await conflict.RecoverFromDaAsync(original.DAReceipt, reader));
        Assert.AreEqual(1, conflictExecutor.ApplyCount);
        Assert.IsNull(await conflictStore.GetAsync(ChainId, 1),
            "an L1 commitment conflict must be rejected before immutable commit");
    }

    [TestMethod]
    public async Task RecoverFromDa_ExistingArtifactConflict_DoesNotOverwrite()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var writer = new RecordingProductionDaWriter();
        var reader = new RecordingProductionDaReader(writer);
        using var pipeline = CreateZkPipeline(
            store,
            new TestExecutor(SafeSemantic),
            writer,
            new RecordingZkProver(SafeSemantic),
            new RecordingSettlementClient());
        await pipeline.PersistAsync(BuildBatch());
        var original = (await store.GetAsync(ChainId, 1))!;
        var originalBytes = ProofWitnessArtifactSerializer.Encode(original);
        var conflictingPayload = original.ExecutionPayload with
        {
            FirstBlock = original.FirstBlock + 1,
            LastBlock = original.LastBlock + 1,
        };
        var conflictingReceipt = await writer.PublishAsync(new DAPublishRequest
        {
            ChainId = ChainId,
            BatchNumber = 1,
            Payload = ExecutionPayloadSerializer.Encode(conflictingPayload),
        });

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await pipeline.RecoverFromDaAsync(conflictingReceipt, reader));
        var persisted = (await store.GetAsync(ChainId, 1))!;
        Assert.AreEqual(original.ContentHash, persisted.ContentHash);
        CollectionAssert.AreEqual(originalBytes, ProofWitnessArtifactSerializer.Encode(persisted));
    }

    [TestMethod]
    public async Task RecoverFromDa_RejectsWrongChainMetadataAndNonCanonicalBytesBeforeExecution()
    {
        using var sourceBackend = new InMemoryKeyValueStore();
        using var sourceStore = new KeyValueProofWitnessStore(sourceBackend);
        var writer = new RecordingProductionDaWriter();
        using (var source = CreateZkPipeline(
            sourceStore,
            new TestExecutor(SafeSemantic),
            writer,
            new RecordingZkProver(SafeSemantic),
            new RecordingSettlementClient()))
        {
            await source.PersistAsync(BuildBatch());
        }
        var original = (await sourceStore.GetAsync(ChainId, 1))!;

        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var executor = new TestExecutor(SafeSemantic);
        using var pipeline = CreateZkPipeline(
            store,
            executor,
            writer,
            new RecordingZkProver(SafeSemantic),
            new RecordingSettlementClient());

        var wrongChainPayload = original.ExecutionPayload with
        {
            ChainId = ChainId + 1,
            L1Messages = Array.Empty<CrossChainMessage>(),
        };
        var wrongChainReceipt = await writer.PublishAsync(new DAPublishRequest
        {
            ChainId = ChainId + 1,
            BatchNumber = 1,
            Payload = ExecutionPayloadSerializer.Encode(wrongChainPayload),
        });
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await pipeline.RecoverFromDaAsync(
                wrongChainReceipt, new RecordingProductionDaReader(writer)));

        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await pipeline.RecoverFromDaAsync(
                original.DAReceipt with { Kind = DAReceiptKind.ExternalPublication },
                new RecordingProductionDaReader(writer)));

        var malformed = ExecutionPayloadSerializer.Encode(original.ExecutionPayload)
            .Concat(new byte[] { 0x00 }).ToArray();
        var malformedReceipt = ReceiptFor(malformed);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await pipeline.RecoverFromDaAsync(
                malformedReceipt, new StaticProductionDaReader(malformed)));
        var truncated = new byte[] { 0x01 };
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await pipeline.RecoverFromDaAsync(
                ReceiptFor(truncated), new StaticProductionDaReader(truncated)));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await pipeline.RecoverFromDaAsync(
                original.DAReceipt, new StaticProductionDaReader(null)));
        Assert.AreEqual(0, executor.ApplyCount);
        Assert.IsNull(await store.GetAsync(ChainId, 1));
    }

    [TestMethod]
    public async Task RecoverFromDa_BatchZero_IsRejectedBeforeExecutionOrCommit()
    {
        var payload = BuildBatch().ToExecutionPayload() with { BatchNumber = 0 };
        var encoded = ExecutionPayloadSerializer.Encode(payload);
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var executor = new TestExecutor(SafeSemantic);
        using var pipeline = CreateZkPipeline(
            store,
            executor,
            new RecordingProductionDaWriter(),
            new RecordingZkProver(SafeSemantic),
            new RecordingSettlementClient());

        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await pipeline.RecoverFromDaAsync(
                ReceiptFor(encoded), new StaticProductionDaReader(encoded)));
        Assert.AreEqual(0, executor.ApplyCount);
        Assert.IsNull(await store.GetAsync(ChainId, 0));
    }

    [TestMethod]
    public async Task Reconcile_ExternallyFinalizedRecoveredBatch_RejectsDifferentCommitment()
    {
        using var sourceBackend = new InMemoryKeyValueStore();
        using var sourceStore = new KeyValueProofWitnessStore(sourceBackend);
        var writer = new RecordingProductionDaWriter();
        using (var source = CreateZkPipeline(
            sourceStore,
            new TestExecutor(SafeSemantic),
            writer,
            new RecordingZkProver(SafeSemantic),
            new RecordingSettlementClient()))
        {
            await source.PersistAsync(BuildBatch());
        }
        var original = (await sourceStore.GetAsync(ChainId, 1))!;

        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        var client = new RecordingSettlementClient
        {
            CanonicalStateRoot = original.ExecutionResult.PostStateRoot,
        };
        using var pipeline = CreateZkPipeline(
            store,
            new TestExecutor(SafeSemantic),
            writer,
            new RecordingZkProver(SafeSemantic),
            client);
        await pipeline.RecoverFromDaAsync(
            original.DAReceipt, new RecordingProductionDaReader(writer));
        await pipeline.ReconcileAsync();
        var recovered = (await store.GetAsync(ChainId, 1))!;
        var submitted = client.LastCommitment!;
        client.SetStatus(ChainId, 1, BatchStatus.Finalized);
        client.SetCommitment(submitted with { PostStateRoot = H(0xEF) });

        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await pipeline.ReconcileAsync());
        var manifest = (await store.GetProofAsync(recovered.ContentHash))!;
        Assert.IsFalse(manifest.SettlementFinalized);
    }

    private static L2BatchCommitment BuildCommitment(
        ProofWitnessArtifactV1 artifact,
        UInt256 postStateRoot) => new()
        {
            ChainId = artifact.ChainId,
            BatchNumber = artifact.BatchNumber,
            FirstBlock = artifact.FirstBlock,
            LastBlock = artifact.LastBlock,
            PreStateRoot = artifact.ExecutionPayload.PreStateRoot,
            PostStateRoot = postStateRoot,
            TxRoot = artifact.ExecutionResult.TxRoot,
            ReceiptRoot = artifact.ExecutionResult.ReceiptRoot,
            WithdrawalRoot = artifact.ExecutionResult.WithdrawalRoot,
            L2ToL1MessageRoot = artifact.ExecutionResult.L2ToL1MessageRoot,
            L2ToL2MessageRoot = artifact.ExecutionResult.L2ToL2MessageRoot,
            DACommitment = artifact.DAReceipt.Commitment,
            PublicInputHash = StateRootCalculator.HashPublicInputs(artifact.PublicInputs),
            ProofType = artifact.ProofType,
            Proof = new byte[] { 0x91, 0x92, 0x93 },
        };

    private static DAReceipt ReceiptFor(byte[] payload) => new()
    {
        Commitment = ExecutionPayloadSerializer.ComputeCommitment(payload),
        Pointer = new byte[] { 0x70 },
        Evidence = new byte[] { 0x65 },
        Kind = DAReceiptKind.L1Transaction,
        Layer = DAMode.L1,
    };

    private sealed class StaticProductionDaReader(ReadOnlyMemory<byte>? payload)
        : IProductionDAReader
    {
        public DAMode Mode => DAMode.L1;
        public DAReceiptKind ReceiptKind => DAReceiptKind.L1Transaction;

        public ValueTask<ReadOnlyMemory<byte>?> ReadAsync(
            DAReceipt receipt,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(payload);
    }

    private sealed class StatusOnlySettlementClient(BatchStatus status) : ISettlementClient
    {
        public ValueTask<UInt256> SubmitBatchAsync(
            L2BatchCommitment commitment,
            PublicInputs publicInputs,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public ValueTask<UInt256> GetCanonicalStateRootAsync(
            uint chainId,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(H(3));

        public ValueTask<BatchStatus> GetBatchStatusAsync(
            uint chainId,
            ulong batchNumber,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(status);
    }
}
