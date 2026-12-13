using Neo.L2.Batch;
using Neo.L2.State;
using Neo.Json;

namespace Neo.L2.Settlement.Rpc;

/// <summary>
/// <see cref="ISettlementClient"/> implementation that calls NeoHub RollupHub on L1 over JSON-RPC.
/// </summary>
/// <remarks>
/// Read-only methods (<see cref="GetCanonicalStateRootAsync"/>, <see cref="GetBatchStatusAsync"/>)
/// use <c>invokefunction</c>. <see cref="GetBatchSnapshotAsync"/> reads status and commitment
/// in one <c>invokescript</c>. Submit methods require building + signing
/// a Neo transaction and sending via <c>sendrawtransaction</c>; this class accepts a delegate so
/// production code can plug in its own signer / wallet.
/// See doc.md §3.2 (RollupHub / former SettlementManager) and §15.1.
/// </remarks>
public sealed class RpcSettlementClient
    : ISettlementClient, ISettlementBatchSnapshotClient, ISettlementTransactionStatusClient, IDisposable
{
    /// <summary>Delegate for signing+sending a RollupHub settlement transaction.</summary>
    /// <remarks>
    /// <paramref name="method"/> is <c>submitBatchV2</c> or <c>submitAndFinalizeBatchV2</c>.
    /// The contract binds <c>publicInputHash</c> from the commitment plus
    /// <paramref name="l1MessageHash"/>, <paramref name="blockContextHash"/>, and
    /// <paramref name="forcedInclusionCount"/>.
    /// </remarks>
    public delegate ValueTask<UInt256> SignAndSendAsync(
        UInt160 rollupHubHash,
        string method,
        byte[] commitmentBytes,
        byte[] l1MessageHash,
        byte[] blockContextHash,
        uint forcedInclusionCount,
        CancellationToken cancellationToken);

    private readonly JsonRpcClient _rpc;
    private readonly UInt160 _rollupHubHash;
    private readonly SignAndSendAsync _signAndSend;
    private readonly bool _ownsRpc;
    private int _disposed;

    /// <inheritdoc />
    public ISettlementPendingBatchFinalizer? PendingBatchFinalizer { get; init; }

    /// <summary>Construct.</summary>
    public RpcSettlementClient(
        JsonRpcClient rpc,
        UInt160 rollupHubHash,
        SignAndSendAsync signAndSend,
        bool ownsRpc = true)
    {
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentNullException.ThrowIfNull(rollupHubHash);
        ArgumentNullException.ThrowIfNull(signAndSend);
        _rpc = rpc;
        _rollupHubHash = new UInt160(rollupHubHash.GetSpan());
        _signAndSend = signAndSend;
        _ownsRpc = ownsRpc;
    }

    /// <inheritdoc />
    public ValueTask<UInt256> SubmitBatchAsync(
        L2BatchCommitment commitment,
        PublicInputs publicInputs,
        CancellationToken cancellationToken = default)
        => SubmitAsync("submitBatchV2", commitment, publicInputs, cancellationToken);

    /// <inheritdoc />
    public ValueTask<UInt256> SubmitAndFinalizeBatchAsync(
        L2BatchCommitment commitment,
        PublicInputs publicInputs,
        CancellationToken cancellationToken = default)
        => SubmitAsync("submitAndFinalizeBatchV2", commitment, publicInputs, cancellationToken);

    /// <summary>
    /// A local reason RollupHub will reject this V2 submission, or null if it can
    /// proceed to simulation. Does not verify the proof or inspect live chain state.
    /// </summary>
    public static string? GetSubmissionError(L2BatchCommitment commitment)
    {
        ArgumentNullException.ThrowIfNull(commitment);
        if (ProofRouting.GetProductionVerifierError(commitment.ProofType) is { } reason)
            return reason;
        if (commitment.ChainId == ChainIdValidator.L1ChainId)
            return "chainId=0 is reserved for Neo L1.";
        if (commitment.BatchNumber == 0)
            return "RollupHub batch numbers start at 1.";
        if (commitment.LastBlock < commitment.FirstBlock)
            return "lastBlock must be at least firstBlock.";
        if (commitment.Proof.IsEmpty)
            return "The commitment has an empty proof.";
        // RollupHub.SubmitBatchCore limits the entire commitment, independently
        // of the larger proof payload allowed by the canonical wire format.
        if (commitment.Proof.Length > ushort.MaxValue - BatchSerializer.CommitmentFixedSize)
            return $"The encoded commitment exceeds the RollupHub limit of {ushort.MaxValue} bytes.";
        return null;
    }

    internal static byte[] EncodeSubmission(L2BatchCommitment commitment, PublicInputs publicInputs)
    {
        if (GetSubmissionError(commitment) is { } error)
            throw new ArgumentException(error, nameof(commitment));
        if (StateRootCalculator.GetPublicInputError(commitment, publicInputs) is { } inputError)
            throw new ArgumentException(inputError, nameof(publicInputs));
        return BatchSerializer.Encode(commitment);
    }

    private async ValueTask<UInt256> SubmitAsync(
        string method,
        L2BatchCommitment commitment,
        PublicInputs publicInputs,
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(commitment);
        ArgumentNullException.ThrowIfNull(publicInputs);
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        EnsureNonZeroRollupHub();
        cancellationToken.ThrowIfCancellationRequested();
        var bytes = EncodeSubmission(commitment, publicInputs);
        var l1MessageHash = publicInputs.L1MessageHash.GetSpan().ToArray();
        var blockContextHash = publicInputs.BlockContextHash.GetSpan().ToArray();
        var txHash = await _signAndSend(
                new UInt160(_rollupHubHash.GetSpan()),
                method,
                bytes,
                l1MessageHash,
                blockContextHash,
                publicInputs.ForcedInclusionCount,
                cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "RpcSettlementClient.SignAndSendAsync delegate returned null tx hash");
        return new UInt256(txHash.GetSpan());
    }

    /// <inheritdoc />
    public async ValueTask<UInt256> GetCanonicalStateRootAsync(uint chainId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        EnsureNonZeroRollupHub();
        var result = await RpcContractReader.InvokeReadAsync(_rpc, _rollupHubHash, "getCanonicalStateRoot", new object[] { chainId }, cancellationToken).ConfigureAwait(false);
        return L1BlockEventScannerCore.ParseStackUInt256(result, "getCanonicalStateRoot");
    }

    /// <inheritdoc />
    public async ValueTask<BatchStatus> GetBatchStatusAsync(uint chainId, ulong batchNumber, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        EnsureNonZeroRollupHub();
        var result = await RpcContractReader.InvokeReadAsync(_rpc, _rollupHubHash, "getBatchStatus", new object[] { chainId, batchNumber }, cancellationToken).ConfigureAwait(false);
        return RollupHubBatchReader.ParseStatus(result);
    }

    /// <inheritdoc />
    public async ValueTask<SettlementBatchSnapshot> GetBatchSnapshotAsync(
        uint chainId, ulong batchNumber, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        EnsureNonZeroRollupHub();
        ChainIdValidator.ValidateL2(chainId);
        ArgumentOutOfRangeException.ThrowIfZero(batchNumber);
        var snapshot = await RollupHubBatchReader.ReadAsync(
            _rpc, _rollupHubHash, chainId, batchNumber, null, cancellationToken).ConfigureAwait(false);
        return snapshot.Batch;
    }

    /// <inheritdoc />
    public async ValueTask<L2BatchCommitment> GetBatchCommitmentAsync(
        uint chainId,
        ulong batchNumber,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        EnsureNonZeroRollupHub();
        var result = await RpcContractReader.InvokeReadAsync(
            _rpc,
            _rollupHubHash,
            "getBatchCommitment",
            [chainId, batchNumber],
            cancellationToken).ConfigureAwait(false);
        return RollupHubBatchReader.ParseCommitment(result, chainId, batchNumber);
    }

    /// <inheritdoc />
    public async ValueTask<SettlementTransactionStatus> GetTransactionStatusAsync(
        UInt256 transactionHash,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(transactionHash);
        transactionHash = new UInt256(transactionHash.GetSpan());
        try
        {
            var result = await _rpc.CallAsync(
                "getrawtransaction",
                new JArray { transactionHash.ToString(), true },
                cancellationToken).ConfigureAwait(false);
            if (result is not JObject transaction)
                throw new InvalidOperationException(
                    "getrawtransaction returned a non-object verbose result");
            if (transaction.ContainsProperty("hash") && (transaction["hash"] is not JString id ||
                !UInt256.TryParse(id.AsString(), out var actual) || actual != transactionHash))
                throw new InvalidOperationException($"getrawtransaction returned a different hash for {transactionHash}");
            if (transaction["blockhash"] is null)
                return SettlementTransactionStatus.Pending;
            if (transaction["blockhash"] is not JString blockHash ||
                !UInt256.TryParse(blockHash.AsString(), out var block) || block == UInt256.Zero)
                throw new InvalidOperationException("getrawtransaction returned an invalid blockhash");

            try
            {
                var appLog = await _rpc.CallAsync(
                    "getapplicationlog",
                    new JArray { transactionHash.ToString() },
                    cancellationToken).ConfigureAwait(false);
                var execution = RpcTransactionSender.ParseApplicationLog(appLog, transactionHash);
                if (execution.VmState == "FAULT") return SettlementTransactionStatus.Reverted;
            }
            catch (JsonRpcException exception) when (exception.Code == -32601)
            {
                // ApplicationLogs plugin not enabled; mined blockhash confirms inclusion.
            }
            catch (JsonRpcException exception) when (IsUnknownTransaction(exception))
            {
                // Transaction already has a mined blockhash, so ApplicationLogs is lagging behind
                // block indexing; report Pending rather than falsely claiming Unknown.
                return SettlementTransactionStatus.Pending;
            }

            return SettlementTransactionStatus.Confirmed;
        }
        catch (JsonRpcException exception) when (IsUnknownTransaction(exception))
        {
            return SettlementTransactionStatus.Unknown;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_ownsRpc) _rpc.Dispose();
    }

    private static bool IsUnknownTransaction(JsonRpcException exception)
        => exception.Code is -100 or -105
            || exception.Message.Contains(
                "Unknown transaction", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("not found", StringComparison.OrdinalIgnoreCase);

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private void EnsureNonZeroRollupHub()
    {
        if (_rollupHubHash.Equals(UInt160.Zero))
            throw new InvalidOperationException("RollupHub contract hash must not be zero");
    }
}
