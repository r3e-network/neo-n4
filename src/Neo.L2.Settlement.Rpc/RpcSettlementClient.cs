using Neo.L2.Batch;
using Neo.Json;

namespace Neo.L2.Settlement.Rpc;

/// <summary>
/// <see cref="ISettlementClient"/> implementation that calls NeoHub RollupHub on L1 over JSON-RPC.
/// </summary>
/// <remarks>
/// Read-only methods (<see cref="GetCanonicalStateRootAsync"/>, <see cref="GetBatchStatusAsync"/>)
/// are wired via Neo's standard <c>invokefunction</c> RPC. Submit methods require building + signing
/// a Neo transaction and sending via <c>sendrawtransaction</c>; this class accepts a delegate so
/// production code can plug in its own signer / wallet.
/// See doc.md §3.2 (RollupHub / former SettlementManager) and §15.1.
/// </remarks>
public sealed class RpcSettlementClient
    : ISettlementClient, ISettlementBatchCommitmentClient, ISettlementTransactionStatusClient, IDisposable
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
        _rollupHubHash = rollupHubHash;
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
        var bytes = BatchSerializer.Encode(commitment);
        var l1MessageHash = publicInputs.L1MessageHash.GetSpan().ToArray();
        var blockContextHash = publicInputs.BlockContextHash.GetSpan().ToArray();
        var txHash = await _signAndSend(
                _rollupHubHash,
                method,
                bytes,
                l1MessageHash,
                blockContextHash,
                publicInputs.ForcedInclusionCount,
                cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "RpcSettlementClient.SignAndSendAsync delegate returned null tx hash");
        return txHash;
    }

    /// <inheritdoc />
    public async ValueTask<UInt256> GetCanonicalStateRootAsync(uint chainId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        EnsureNonZeroRollupHub();
        var result = await RpcContractReader.InvokeReadAsync(_rpc, _rollupHubHash, "getCanonicalStateRoot", new object[] { chainId }, cancellationToken).ConfigureAwait(false);
        return RpcContractReader.ParseUInt256(result);
    }

    /// <inheritdoc />
    public async ValueTask<BatchStatus> GetBatchStatusAsync(uint chainId, ulong batchNumber, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        EnsureNonZeroRollupHub();
        var result = await RpcContractReader.InvokeReadAsync(_rpc, _rollupHubHash, "getBatchStatus", new object[] { chainId, batchNumber }, cancellationToken).ConfigureAwait(false);
        var byteValue = RpcContractReader.ParseInteger(result);
        if (byteValue < 0 || byteValue > 4)
            throw new InvalidOperationException($"unexpected status byte {byteValue}");
        return (BatchStatus)byteValue;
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
        var bytes = RpcContractReader.ParseByteArray(result);
        if (bytes.Length == 0)
            throw new InvalidDataException($"batch {chainId}/{batchNumber} has no L1 commitment");
        var commitment = BatchSerializer.Decode(bytes);
        if (commitment.ChainId != chainId || commitment.BatchNumber != batchNumber)
        {
            throw new InvalidDataException(
                $"L1 commitment identity {commitment.ChainId}/{commitment.BatchNumber} does not match " +
                $"requested batch {chainId}/{batchNumber}");
        }
        return commitment;
    }

    /// <inheritdoc />
    public async ValueTask<SettlementTransactionStatus> GetTransactionStatusAsync(
        UInt256 transactionHash,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(transactionHash);
        try
        {
            var result = await _rpc.CallAsync(
                "getrawtransaction",
                new JArray { transactionHash.ToString(), true },
                cancellationToken).ConfigureAwait(false);
            if (result is not JObject transaction)
                throw new InvalidOperationException(
                    "getrawtransaction returned a non-object verbose result");
            if (transaction["blockhash"] is not JString blockHash
                || string.IsNullOrWhiteSpace(blockHash.AsString()))
            {
                return SettlementTransactionStatus.Pending;
            }

            try
            {
                var appLog = await _rpc.CallAsync(
                    "getapplicationlog",
                    new JArray { transactionHash.ToString() },
                    cancellationToken).ConfigureAwait(false);
                if (appLog is JObject logObject && logObject["executions"] is JArray executions)
                {
                    foreach (var entry in executions)
                    {
                        if (entry is JObject execution && execution["vmstate"] is JString vmState)
                        {
                            var state = vmState.AsString();
                            if (!string.IsNullOrWhiteSpace(state)
                                && !string.Equals(state, "HALT", StringComparison.OrdinalIgnoreCase))
                            {
                                return SettlementTransactionStatus.Reverted;
                            }
                        }
                    }
                }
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
