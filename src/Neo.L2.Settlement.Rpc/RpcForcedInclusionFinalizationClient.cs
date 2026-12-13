using Neo.L2.State;
using Neo.Extensions.VM;
using Neo.L2.Batch;
using Neo.SmartContract;
using Neo.VM;

namespace Neo.L2.Settlement.Rpc;

/// <summary>
/// Completes permissionless forced-inclusion consumption after a batch becomes final on L1.
/// </summary>
/// <remarks>
/// See doc.md §8.3 and §15.4. On RollupHub, one read-only VM invocation checks
/// the finalized commitment, queue head and all consumption flags. Split contracts
/// use individual reads. Verify all proofs before submitting any missing consumption.
/// </remarks>
public sealed class RpcForcedInclusionFinalizationClient
    : IForcedInclusionFinalizationClient
{
    /// <summary>Transaction-submission seam used by wallet, HSM, and test integrations.</summary>
    public delegate ValueTask<RpcTransactionReceipt> SendInvocationAsync(
        ReadOnlyMemory<byte> script,
        CancellationToken cancellationToken);

    private readonly JsonRpcClient _rpc;
    private readonly UInt160 _settlementManagerHash;
    private readonly UInt160 _forcedInclusionHash;
    private readonly SendInvocationAsync _sendInvocation;

    /// <summary>Constructs a client backed by the canonical signed transaction sender.</summary>
    public RpcForcedInclusionFinalizationClient(
        JsonRpcClient rpc,
        RpcTransactionSender transactionSender,
        UInt160 settlementManagerHash,
        UInt160 forcedInclusionHash)
        : this(
            rpc,
            settlementManagerHash,
            forcedInclusionHash,
            transactionSender is null
                ? throw new ArgumentNullException(nameof(transactionSender))
                : new SendInvocationAsync(transactionSender.SendInvocationAsync))
    {
    }

    /// <summary>Constructs a client with an operator-supplied transaction submission boundary.</summary>
    public RpcForcedInclusionFinalizationClient(
        JsonRpcClient rpc,
        UInt160 settlementManagerHash,
        UInt160 forcedInclusionHash,
        SendInvocationAsync sendInvocation)
    {
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentNullException.ThrowIfNull(settlementManagerHash);
        ArgumentNullException.ThrowIfNull(forcedInclusionHash);
        ArgumentNullException.ThrowIfNull(sendInvocation);
        if (settlementManagerHash.Equals(UInt160.Zero))
            throw new ArgumentException("SettlementManager hash must not be zero.", nameof(settlementManagerHash));
        if (forcedInclusionHash.Equals(UInt160.Zero))
            throw new ArgumentException("ForcedInclusion hash must not be zero.", nameof(forcedInclusionHash));

        _rpc = rpc;
        _settlementManagerHash = new UInt160(settlementManagerHash.GetSpan());
        _forcedInclusionHash = new UInt160(forcedInclusionHash.GetSpan());
        _sendInvocation = sendInvocation;
    }

    /// <inheritdoc />
    public ValueTask ConsumeAndConfirmAsync(
        uint chainId,
        ulong batchNumber,
        IReadOnlyList<ForcedInclusionConsumptionProof> proofs,
        CancellationToken cancellationToken = default)
        => ConsumeAsync(chainId, batchNumber, null, proofs, cancellationToken);

    /// <inheritdoc />
    public ValueTask ConsumeAndConfirmAsync(
        L2BatchCommitment expected,
        IReadOnlyList<ForcedInclusionConsumptionProof> proofs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var identity = BatchSerializer.Decode(BatchSerializer.Encode(expected with { Proof = default }));
        return ConsumeAsync(identity.ChainId, identity.BatchNumber, identity, proofs, cancellationToken);
    }

    private async ValueTask ConsumeAsync(
        uint chainId,
        ulong batchNumber,
        L2BatchCommitment? expected,
        IReadOnlyList<ForcedInclusionConsumptionProof> proofs,
        CancellationToken cancellationToken)
    {
        if (chainId == 0)
            throw new ArgumentOutOfRangeException(nameof(chainId), "chainId 0 is reserved for L1.");
        if (batchNumber == 0)
            throw new ArgumentOutOfRangeException(nameof(batchNumber), "Batch number must be positive.");
        ArgumentNullException.ThrowIfNull(proofs);

        cancellationToken.ThrowIfCancellationRequested();
        var captured = CaptureProofs(proofs);
        if (captured.Length == 0) return;

        // The production RollupHub exposes both contracts at one address.
        // Check finality, the transaction root and all consumption bits together.
        var consolidated = _settlementManagerHash.Equals(_forcedInclusionHash);
        var snapshot = consolidated
            ? await ReadSnapshotAsync(chainId, batchNumber, captured, cancellationToken).ConfigureAwait(false)
            : await ReadSplitContractsAsync(chainId, batchNumber, cancellationToken).ConfigureAwait(false);
        if (expected is not null && (snapshot.Identity is null
                ? expected.TxRoot != snapshot.Root
                : expected != snapshot.Identity))
            throw new InvalidDataException($"Finalized batch {chainId}/{batchNumber} differs from the recovered artifact");
        if (snapshot.Root.Equals(UInt256.Zero))
            throw new InvalidOperationException(
                $"batch {chainId}/{batchNumber} is not finalized or has an empty transaction root");

        foreach (var proof in captured)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = new MerkleProof
            {
                Leaf = proof.TxHash,
                LeafIndex = (int)proof.LeafIndex,
                PathBitmap = proof.LeafIndex,
                Siblings = proof.Siblings,
            };
            if (!path.Verify(snapshot.Root))
                throw new InvalidOperationException(
                    $"forced-inclusion proof for nonce {proof.Nonce} does not match finalized transaction root {snapshot.Root}");
        }

        var last = captured[^1].Nonce;
        if (consolidated && snapshot.Head > last) return;

        foreach (var proof in captured)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (consolidated && proof.Nonce < snapshot.Head) continue;
            // The initial snapshot already checked the first outstanding nonce.
            // A concurrent writer can also advance the head between submissions.
            if (!consolidated || proof.Nonce != snapshot.Head)
            {
                if (await IsConsumedAsync(chainId, proof.Nonce, cancellationToken).ConfigureAwait(false))
                    continue;
                var head = await RpcContractReader.ReadForcedHeadAsync(
                    _rpc, _forcedInclusionHash, chainId, cancellationToken).ConfigureAwait(false);
                if (head > proof.Nonce && await IsConsumedAsync(
                        chainId, proof.Nonce, cancellationToken).ConfigureAwait(false))
                    continue;
                RequireHead(proof.Nonce, head);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var script = BuildConsumeScript(chainId, batchNumber, proof);
            try
            {
                var receipt = await _sendInvocation(script, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("transaction sender returned a null receipt");
                if (!string.Equals(receipt.VmState, "HALT", StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        $"forced-inclusion consumption transaction {receipt.TransactionHash} " +
                        $"completed with VM state {receipt.VmState}");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                if (await IsConsumedAsync(chainId, proof.Nonce, cancellationToken).ConfigureAwait(false))
                    continue;
                throw;
            }

            if (!await IsConsumedAsync(chainId, proof.Nonce, cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException(
                    $"forced-inclusion nonce {proof.Nonce} was not consumed after confirmed transaction");
        }

        ulong confirmedHead;
        if (consolidated)
        {
            var confirmed = await ReadSnapshotAsync(chainId, batchNumber, captured, cancellationToken).ConfigureAwait(false);
            if (confirmed.Identity != snapshot.Identity)
                throw new InvalidDataException($"Finalized batch changed during consumption of {chainId}/{batchNumber}");
            confirmedHead = confirmed.Head;
        }
        else
        {
            confirmedHead = await RpcContractReader.ReadForcedHeadAsync(
                _rpc, _forcedInclusionHash, chainId, cancellationToken).ConfigureAwait(false);
        }
        if (confirmedHead <= last)
            throw new InvalidDataException($"Forced-inclusion queue head {confirmedHead} has not passed nonce {last}");
    }

    private static void RequireHead(ulong nonce, ulong head)
    {
        if (head != nonce)
            throw new InvalidDataException($"Cannot consume forced-inclusion nonce {nonce} at queue head {head}");
    }

    private readonly record struct ConsumptionSnapshot(UInt256 Root, ulong Head, L2BatchCommitment? Identity);

    private async ValueTask<ConsumptionSnapshot> ReadSnapshotAsync(
        uint chainId, ulong batchNumber, ForcedInclusionConsumptionProof[] proofs, CancellationToken cancellationToken)
    {
        var (batch, head) = await RollupHubBatchReader.ReadAsync(
            _rpc, _settlementManagerHash, chainId, batchNumber, proofs, cancellationToken).ConfigureAwait(false);
        if (head < proofs[0].Nonce) RequireHead(proofs[0].Nonce, head);
        var identity = batch.Commitment! with { Proof = default };
        return new(identity.TxRoot, head, identity);
    }

    private async ValueTask<ConsumptionSnapshot> ReadSplitContractsAsync(
        uint chainId,
        ulong batchNumber,
        CancellationToken cancellationToken)
    {
        try
        {
            var legacyResult = await RpcContractReader.InvokeReadAsync(
                _rpc,
                _settlementManagerHash,
                "getFinalizedTxRoot",
                [chainId, batchNumber],
                cancellationToken).ConfigureAwait(false);
            return new(L1BlockEventScannerCore.ParseStackUInt256(legacyResult, "getFinalizedTxRoot"), 0, null);
        }
        catch (RpcContractReadException exception) when (exception.IsMissingMethod)
        {
            // Consolidated RollupHub exposes the finalized status and canonical commitment
            // instead of a second hand-decoded root accessor. Decode with the authoritative
            // serializer and bind the returned commitment to this exact chain and batch.
            var statusResult = await RpcContractReader.InvokeReadAsync(
                _rpc, _settlementManagerHash, "getBatchStatus", [chainId, batchNumber], cancellationToken)
                .ConfigureAwait(false);
            if (RollupHubBatchReader.ParseStatus(statusResult) != BatchStatus.Finalized)
                throw new InvalidOperationException($"batch {chainId}/{batchNumber} is not finalized");
            var commitmentResult = await RpcContractReader.InvokeReadAsync(
                _rpc, _settlementManagerHash, "getBatchCommitment", [chainId, batchNumber], cancellationToken)
                .ConfigureAwait(false);
            var identity = RollupHubBatchReader.ParseCommitment(commitmentResult, chainId, batchNumber) with { Proof = default };
            return new(identity.TxRoot, 0, identity);
        }
    }

    private async ValueTask<bool> IsConsumedAsync(
        uint chainId,
        ulong nonce,
        CancellationToken cancellationToken)
    {
        var result = await RpcContractReader.InvokeReadAsync(
            _rpc,
            _forcedInclusionHash,
            "isConsumed",
            [chainId, nonce],
            cancellationToken).ConfigureAwait(false);
        return RpcContractReader.ParseBoolean(result);
    }

    private byte[] BuildConsumeScript(
        uint chainId,
        ulong batchNumber,
        ForcedInclusionConsumptionProof proof)
    {
        var siblingParameters = new List<ContractParameter>(proof.Siblings.Count);
        foreach (var sibling in proof.Siblings)
        {
            siblingParameters.Add(new ContractParameter(ContractParameterType.ByteArray)
            {
                Value = sibling.GetSpan().ToArray(),
            });
        }

        var siblings = new ContractParameter(ContractParameterType.Array)
        {
            Value = siblingParameters,
        };
        using var scriptBuilder = new ScriptBuilder();
        scriptBuilder.EmitDynamicCall(
            _forcedInclusionHash,
            "consume",
            CallFlags.All,
            chainId,
            batchNumber,
            proof.Nonce,
            siblings,
            (ulong)proof.LeafIndex);
        return scriptBuilder.ToArray();
    }

    private static ForcedInclusionConsumptionProof[] CaptureProofs(IReadOnlyList<ForcedInclusionConsumptionProof> proofs)
    {
        var count = proofs.Count;
        if ((uint)count > ForcedQueueBinding.MaxEntriesPerBatch)
            throw new ArgumentException("Forced-inclusion proof count exceeds the batch limit", nameof(proofs));
        var captured = new ForcedInclusionConsumptionProof[count];
        var index = 0;
        foreach (var proof in proofs)
        {
            if (index == count || proof is null || proof.TxHash is null || proof.Siblings is null)
                throw new ArgumentException($"Invalid forced-inclusion proof at index {index}", nameof(proofs));
            if (index != 0 && (captured[index - 1].Nonce == ulong.MaxValue ||
                proof.Nonce != captured[index - 1].Nonce + 1))
                throw new ArgumentException($"Non-contiguous forced nonce at index {index}", nameof(proofs));
            var depth = proof.Siblings.Count;
            if (proof.LeafIndex != (uint)index || !MerkleProof.IsValidPath(index, proof.LeafIndex, depth)
                || (index != 0 && depth != captured[0].Siblings.Count))
                throw new ArgumentException($"Non-canonical forced-inclusion path at index {index}", nameof(proofs));

            var hash = new UInt256(proof.TxHash.GetSpan());
            if (hash.Equals(UInt256.Zero))
                throw new ArgumentException($"proofs[{index}].TxHash must not be zero", nameof(proofs));
            var siblings = new UInt256[depth];
            var position = 0;
            foreach (var sibling in proof.Siblings)
            {
                if (position == depth || sibling is null)
                    throw new ArgumentException($"Invalid sibling in proof {index}", nameof(proofs));
                siblings[position++] = new UInt256(sibling.GetSpan());
            }
            if (position != depth)
                throw new ArgumentException($"Missing sibling in proof {index}", nameof(proofs));
            captured[index++] = proof with { TxHash = hash, Siblings = siblings };
        }
        if (index != count)
            throw new ArgumentException("Forced-inclusion proof count changed during capture", nameof(proofs));
        return captured;
    }
}
