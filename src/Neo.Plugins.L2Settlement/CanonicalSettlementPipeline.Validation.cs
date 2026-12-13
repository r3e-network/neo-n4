using Neo.L2;
using Neo.L2.Batch;
using Neo.L2.Executor.ProofWitness;
using Neo.L2.Messaging;
using Neo.L2.Persistence;
using Neo.L2.Proving.RiscVZk;
using Neo.L2.State;
using Neo.L2.Telemetry;

namespace Neo.Plugins.L2;

public sealed partial class CanonicalSettlementPipeline
{
    private static L2BatchCommitment BuildCommitment(
        ProofWitnessArtifactV1 artifact, ReadOnlyMemory<byte> proof)
        => new()
        {
            ChainId = artifact.ChainId,
            BatchNumber = artifact.BatchNumber,
            FirstBlock = artifact.FirstBlock,
            LastBlock = artifact.LastBlock,
            PreStateRoot = artifact.ExecutionPayload.PreStateRoot,
            PostStateRoot = artifact.ExecutionResult.PostStateRoot,
            TxRoot = artifact.ExecutionResult.TxRoot,
            ReceiptRoot = artifact.ExecutionResult.ReceiptRoot,
            WithdrawalRoot = artifact.ExecutionResult.WithdrawalRoot,
            L2ToL1MessageRoot = artifact.ExecutionResult.L2ToL1MessageRoot,
            L2ToL2MessageRoot = artifact.ExecutionResult.L2ToL2MessageRoot,
            DACommitment = artifact.DAReceipt.Commitment,
            PublicInputHash = StateRootCalculator.HashPublicInputs(artifact.PublicInputs),
            ProofType = artifact.ProofType,
            Proof = proof,
        };

    private async ValueTask PublishFinalizedOutputsAsync(
        ProofWitnessArtifactV1 artifact,
        ProofResultManifest manifest,
        ReadOnlyMemory<byte> recordedProof,
        CancellationToken cancellationToken)
    {
        ValidateManifest(artifact, manifest);
        if (!manifest.SettlementFinalized)
            throw new InvalidDataException("finalized outputs require a durable finalized proof manifest");
        PublishCommittedDeposits(artifact);
        var proofs = _finalizedMessageProofSinks.Count == 0 ? null
            : FinalizedMessageProofGenerator.GenerateBatchProofs(artifact);
        if (proofs is not null)
        {
            var shared = _finalizedMessageProofSinks.Count > 1;
            foreach (var sink in _finalizedMessageProofSinks)
            {
                if (sink is IAtomicFinalizedOutputSink || proofs.Messages.Count == 0) continue;
                if (sink is IAtomicMessageProofSink router)
                {
                    await router.PublishMessageProofsAsync(artifact.ChainId, artifact.BatchNumber,
                        new UInt256(artifact.ExecutionResult.L2ToL1MessageRoot.GetSpan()),
                        shared ? CopyMessages(proofs.Messages) : proofs.Messages, cancellationToken)
                        .ConfigureAwait(false);
                    continue;
                }
                foreach (var proof in proofs.Messages)
                    await sink.PublishAsync(shared ? proof.Snapshot() : proof, cancellationToken).ConfigureAwait(false);
            }
            foreach (var proof in proofs.Withdrawals)
            {
                foreach (var sink in _finalizedMessageProofSinks)
                {
                    if (sink is IFinalizedWithdrawalProofSink withdrawalSink and not IAtomicFinalizedOutputSink)
                        await withdrawalSink.PublishWithdrawalProofAsync(
                            shared ? proof.Snapshot() : proof, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        if (_finalizedBatchSinks.Count == 0) return;
        // The manifest describes local proving. Only the L1 snapshot establishes
        // which proof was actually included in the finalized commitment.
        var commitment = BuildCommitment(artifact, recordedProof);
        for (var i = 0; i < _finalizedBatchSinks.Count; i++)
        {
            var sink = _finalizedBatchSinks[i];
            if (proofs is not null && sink is IAtomicFinalizedOutputSink atomic
                && _finalizedMessageProofSinks.Contains(atomic, ReferenceEqualityComparer.Instance))
            {
                // The generated proofs are already independent of the durable artifact.
                // Transfer them directly only when no later callback can observe changes.
                var last = i == _finalizedBatchSinks.Count - 1;
                await atomic.PublishFinalizedOutputsAsync(commitment.Snapshot(),
                    last ? proofs.Messages : CopyMessages(proofs.Messages),
                    last ? proofs.Withdrawals : CopyWithdrawals(proofs.Withdrawals),
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await sink.PublishFinalizedBatchAsync(commitment.Snapshot(), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static FinalizedMessageProof[] CopyMessages(IReadOnlyList<FinalizedMessageProof> messages)
        => messages.Count == 0 ? [] : messages.Select(static p => p.Snapshot()).ToArray();

    private static FinalizedWithdrawalProof[] CopyWithdrawals(IReadOnlyList<FinalizedWithdrawalProof> withdrawals)
        => withdrawals.Count == 0 ? [] : withdrawals.Select(static p => p.Snapshot()).ToArray();

    private ValueTask AcknowledgeProofArtifactsAsync(
        ProofWitnessArtifactV1 artifact,
        CancellationToken cancellationToken)
        => _prover is IProofArtifactRetention retention
            ? retention.AcknowledgeSettlementAsync(
                artifact.ContentHash, cancellationToken)
            : ValueTask.CompletedTask;

    private async ValueTask<ProofResultManifest> ProveCommittedArtifactAsync(
        ProofWitnessArtifactV1 artifact,
        CancellationToken cancellationToken)
    {
        var artifactBytes = ProofWitnessArtifactSerializer.Encode(artifact);
        if (artifactBytes.Length == 0)
            throw new InvalidOperationException("committed artifact bytes are empty");
        var persisted = await _store.GetAsync(
            artifact.ChainId, artifact.BatchNumber, cancellationToken).ConfigureAwait(false);
        if (persisted is null || !persisted.ContentHash.Equals(artifact.ContentHash))
            throw new InvalidOperationException(
                "artifact must be committed before proof generation");

        var proveStarted = System.Diagnostics.Stopwatch.StartNew();
        var proof = await _prover.ProveAsync(new ProofRequest
        {
            PublicInputs = artifact.PublicInputs,
            Witness = artifactBytes,
            Kind = artifact.ProofType,
        }, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("IL2Prover.ProveAsync returned null");
        proveStarted.Stop();
        ArgumentNullException.ThrowIfNull(proof.PublicInputHash);
        if (proof.Kind != artifact.ProofType)
            throw new InvalidOperationException(
                $"prover returned {proof.Kind}, expected {artifact.ProofType}");
        var publicInputHash = StateRootCalculator.HashPublicInputs(artifact.PublicInputs);
        if (!proof.PublicInputHash.Equals(publicInputHash))
            throw new InvalidOperationException(
                "prover returned a different public-input hash");
        if (proof.Proof.IsEmpty)
            throw new InvalidOperationException("prover returned empty proof bytes");

        var manifest = new ProofResultManifest
        {
            ProofType = artifact.ProofType,
            ChainId = artifact.ChainId,
            BatchNumber = artifact.BatchNumber,
            ArtifactContentHash = artifact.ContentHash,
            PublicInputHash = publicInputHash,
            VerificationKeyId = artifact.VerificationKeyId,
            ProofSystem = artifact.ProofSystem,
            ExecutionSemanticId = artifact.ExecutionSemanticId,
            Proof = proof.Proof.ToArray(),
            PublicValues = ReadOnlyMemory<byte>.Empty,
            SubmissionState = ProofSubmissionState.ProofReady,
            SettlementFinalized = false,
            ForcedInclusionFinalized = false,
        };
        await _store.PutProofAsync(manifest, cancellationToken).ConfigureAwait(false);
        var persistedManifest = await _store.GetProofAsync(
            artifact.ContentHash, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "proof witness store did not return the committed proof manifest");
        ValidateManifest(artifact, persistedManifest);
        _metrics.SafeIncrementCounter(
            MetricNames.ProofsGenerated, 1, ("kind", proof.Kind.ToString()));
        _metrics.SafeRecordHistogram(
            MetricNames.ProveLatencyMs,
            proveStarted.Elapsed.TotalMilliseconds,
            ("kind", proof.Kind.ToString()));
        return persistedManifest;
    }

    private async ValueTask<ProofResultManifest> ReadManifestAsync(
        UInt256 artifactContentHash,
        CancellationToken cancellationToken)
        => await _store.GetProofAsync(artifactContentHash, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "proof manifest disappeared during settlement reconciliation");

    private void ValidateExecution(
        SealedBatch batch,
        ProofWitnessExecutionResult execution)
    {
        ArgumentNullException.ThrowIfNull(execution.ExecutionResult);
        ArgumentNullException.ThrowIfNull(execution.ExecutionSemanticId);
        ValidateCanonicalOutputs(execution.StateWitness, execution.Effects);
        ValidateExecutionResult(execution.ExecutionResult);
        if (_profile.ProofType == ProofType.Zk)
            ValidateZkExecution(
                execution.ExecutionSemanticId,
                execution.WitnessAuthenticated,
                execution.StateWitness);
    }

    private async ValueTask ValidateDaReceiptAsync(
        DAReceipt receipt,
        UInt256 expectedCommitment,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(receipt.Commitment);
        if (!receipt.HasRequiredMetadata(_daWriter.Mode, _daWriter.ReceiptKind))
            throw new InvalidDataException(
                "DA receipt layer, kind, locator, or evidence is invalid");
        if (!receipt.Commitment.Equals(expectedCommitment))
            throw new InvalidDataException(
                "DA receipt commitment does not bind the encoded execution payload");
        if (!await _daWriter.IsAvailableAsync(receipt, cancellationToken).ConfigureAwait(false))
            throw new InvalidDataException(
                "DA writer could not independently confirm published payload availability");
    }

    private byte[] ValidateCommittedArtifact(ProofWitnessArtifactV1 artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        if (artifact.ChainId != _profile.ChainId
            || artifact.ProofType != _profile.ProofType
            || artifact.ProofSystem != _profile.ProofSystem
            || !artifact.VerificationKeyId.Equals(_profile.VerificationKeyId))
            throw new InvalidDataException(
                "artifact profile differs from the configured pipeline profile");
        if (artifact.DAReceipt.Layer != _daWriter.Mode
            || artifact.DAReceipt.Kind != _daWriter.ReceiptKind)
            throw new InvalidDataException(
                "artifact DA receipt differs from the configured writer profile");
        ValidateBlockContext(artifact.ExecutionPayload.BlockContext);
        var encoded = ProofWitnessArtifactSerializer.Encode(artifact);
        _ = new SealedBatch(
            artifact.ChainId,
            artifact.BatchNumber,
            artifact.FirstBlock,
            artifact.LastBlock,
            artifact.ExecutionPayload.PreStateRoot,
            artifact.ExecutionPayload.Transactions,
            artifact.ExecutionPayload.L1Messages,
            artifact.ExecutionPayload.BlockContext,
            artifact.ExecutionPayload.ForcedInclusions);
        ValidateCanonicalOutputs(artifact.StateWitness, artifact.Effects);
        ValidateExecutionResult(artifact.ExecutionResult);
        if (_profile.ProofType == ProofType.Zk)
            ValidateZkExecution(
                artifact.ExecutionSemanticId,
                artifact.ExecutionWitnessAuthenticated,
                artifact.StateWitness);
        return encoded;
    }

    private void ValidateProverProfile()
    {
        if (_profile.ProofType != ProofType.Zk)
        {
            if (_prover is IZkExecutionProver)
                throw new ArgumentException(
                    "legacy profile cannot be wired to a ZK prover", nameof(_prover));
            return;
        }

        if (_prover is not IZkExecutionProver zkProver)
            throw new ArgumentException(
                "ZK profile requires IZkExecutionProver metadata", nameof(_prover));
        ArgumentNullException.ThrowIfNull(zkProver.ExecutionSemanticId);
        ArgumentNullException.ThrowIfNull(zkProver.VerificationKeyId);
        if (!zkProver.ProducesCryptographicProof)
            throw new ArgumentException(
                "ZK profile rejects mock/non-cryptographic provers", nameof(_prover));
        if (zkProver.WitnessProofSystem != _profile.ProofSystem
            || !zkProver.VerificationKeyId.Equals(_profile.VerificationKeyId))
            throw new ArgumentException(
                "ZK prover proof-system or verification-key metadata differs from the profile",
                nameof(_prover));
    }

    private void ValidateZkExecution(
        UInt256 executionSemanticId,
        bool authenticated,
        ReadOnlyMemory<byte> stateWitness)
    {
        if (_prover is not IZkExecutionProver zkProver)
            throw new InvalidOperationException("ZK prover metadata is unavailable");
        if (!executionSemanticId.Equals(zkProver.ExecutionSemanticId))
            throw new InvalidDataException(
                "executor and prover execution semantic identifiers differ");
        if (IsUnsafeZkSemantic(executionSemanticId))
            throw new InvalidDataException(
                "ZK profile rejects unspecified, mock, preview, and legacy execution semantics");
        if (!authenticated || stateWitness.IsEmpty)
            throw new InvalidDataException(
                "ZK profile requires a non-empty authenticated execution witness");
    }

    private static void ValidateCanonicalOutputs(
        ReadOnlyMemory<byte> stateWitness,
        ReadOnlyMemory<byte> effects)
    {
        if (stateWitness.Length > ProofWitnessArtifactSerializer.MaxStateWitnessBytes)
            throw new InvalidDataException("state witness exceeds the canonical artifact limit");
        if (effects.IsEmpty)
            throw new InvalidDataException("canonical execution effects are empty");
        if (effects.Length > ProofWitnessArtifactSerializer.MaxEffectsBytes)
            throw new InvalidDataException("execution effects exceed the canonical artifact limit");
    }

    private static void ValidateExecutionResult(BatchExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result.PostStateRoot);
        ArgumentNullException.ThrowIfNull(result.ReceiptRoot);
        ArgumentNullException.ThrowIfNull(result.WithdrawalRoot);
        ArgumentNullException.ThrowIfNull(result.L2ToL1MessageRoot);
        ArgumentNullException.ThrowIfNull(result.L2ToL2MessageRoot);
        ArgumentNullException.ThrowIfNull(result.TxRoot);
        if (result.GasConsumed < 0)
            throw new InvalidDataException("execution result gas cannot be negative");
    }

    private static bool IsUnsafeZkSemantic(UInt256 semanticId)
        => semanticId.Equals(ExecutionSemanticIds.UnspecifiedV1)
            || semanticId.Equals(ExecutionSemanticIds.ReferenceNoOpV1)
            || semanticId.Equals(ExecutionSemanticIds.NeoN3ApplicationEngineV1)
            || semanticId.Equals(ExecutionSemanticIds.NeoVm2PolkaVmStatelessPreviewV1)
            || semanticId.Equals(ExecutionSemanticIds.Sp1LegacyNeoN3GuestV1);

    private void ValidateBlockContext(BatchBlockContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(context.SequencerCommitteeHash);
        if (context.LastBlockTimestamp < context.FirstBlockTimestamp)
            throw new InvalidDataException(
                "block context last timestamp precedes first timestamp");
        if (_profile.RequireCanonicalBlockContext
            && (context.L1FinalizedHeight == 0
                || context.FirstBlockTimestamp == 0
                || context.LastBlockTimestamp == 0
                || context.Network == 0
                || context.SequencerCommitteeHash.Equals(UInt256.Zero)))
            throw new InvalidDataException(
                "ZK profile requires real non-zero block-context fields");
    }

    private static PublicInputs BuildPublicInputs(
        SealedBatch batch,
        BatchExecutionResult executionResult,
        UInt256 daCommitment) => new()
        {
            ChainId = batch.ChainId,
            BatchNumber = batch.BatchNumber,
            FirstBlock = batch.FirstBlock,
            LastBlock = batch.LastBlock,
            PreStateRoot = batch.PreStateRoot,
            PostStateRoot = executionResult.PostStateRoot,
            TxRoot = executionResult.TxRoot,
            ReceiptRoot = executionResult.ReceiptRoot,
            WithdrawalRoot = executionResult.WithdrawalRoot,
            L2ToL1MessageRoot = executionResult.L2ToL1MessageRoot,
            L2ToL2MessageRoot = executionResult.L2ToL2MessageRoot,
            L1MessageHash = StateRootCalculator.HashL1Messages(batch.L1Messages),
            DACommitment = daCommitment,
            BlockContextHash = StateRootCalculator.HashBlockContext(batch.BlockContext),
            ForcedInclusionCount = checked((uint)batch.ForcedInclusions.Count),
            ForcedQueueBinding = ForcedQueueBinding.FromProofs(batch.ChainId, batch.ForcedInclusions),
        };

    private static void ValidateManifest(
        ProofWitnessArtifactV1 artifact,
        ProofResultManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.ChainId != artifact.ChainId
            || manifest.BatchNumber != artifact.BatchNumber
            || manifest.ProofType != artifact.ProofType
            || manifest.ProofSystem != artifact.ProofSystem
            || !manifest.ArtifactContentHash.Equals(artifact.ContentHash)
            || !manifest.VerificationKeyId.Equals(artifact.VerificationKeyId)
            || !manifest.ExecutionSemanticId.Equals(artifact.ExecutionSemanticId)
            || !manifest.PublicInputHash.Equals(
                StateRootCalculator.HashPublicInputs(artifact.PublicInputs))
            || !Enum.IsDefined(manifest.SubmissionState)
            || (manifest.SubmissionState == ProofSubmissionState.ProofReady
                && manifest.L1TransactionHash is not null)
            || (manifest.SubmissionState == ProofSubmissionState.Submitted
                && manifest.L1TransactionHash is null)
            || (manifest.SettlementFinalized && !manifest.SettlementObserved)
            || (manifest.ForcedInclusionFinalized
                && (artifact.ExecutionPayload.ForcedInclusions.Count == 0
                    || !manifest.SettlementFinalized))
            || manifest.Proof.IsEmpty)
            throw new InvalidDataException(
                "proof manifest is not bound to the committed artifact");
    }
}
