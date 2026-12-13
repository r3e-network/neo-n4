using Neo.Extensions.VM;
using Neo.SmartContract;
using Neo.VM;

namespace Neo.L2.Settlement.Rpc;

/// <summary>Complete an already verified pending RollupHub batch with its exact stored proof.</summary>
/// <remarks>See doc.md §3.2, §7.4 and §15.1. Check the status in the transaction itself so
/// a concurrent reversion cannot turn finalization into a new submission.</remarks>
public sealed class RpcPendingBatchFinalizer : ISettlementPendingBatchFinalizer
{
    /// <summary>Send the script and wait for a confirmed execution receipt.</summary>
    public delegate ValueTask<RpcTransactionReceipt> SendInvocationAsync(
        ReadOnlyMemory<byte> script, CancellationToken cancellationToken);

    private readonly UInt160 _hub;
    private readonly SendInvocationAsync _send;

    /// <summary>Use the same signer and network as the settlement submitter.</summary>
    public RpcPendingBatchFinalizer(RpcTransactionSender sender, UInt160 rollupHubHash)
        : this(rollupHubHash, (sender ?? throw new ArgumentNullException(nameof(sender))).SendInvocationAsync)
    {
    }

    /// <summary>Use an operator-supplied confirmed transaction sender.</summary>
    public RpcPendingBatchFinalizer(UInt160 rollupHubHash, SendInvocationAsync send)
    {
        ArgumentNullException.ThrowIfNull(rollupHubHash);
        ArgumentNullException.ThrowIfNull(send);
        if (rollupHubHash == UInt160.Zero)
            throw new ArgumentException("RollupHub hash must not be zero", nameof(rollupHubHash));
        _hub = new UInt160(rollupHubHash.GetSpan());
        _send = send;
    }

    /// <inheritdoc />
    public async ValueTask FinalizePendingBatchAsync(
        L2BatchCommitment recorded, PublicInputs publicInputs, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bytes = RpcSettlementClient.EncodeSubmission(recorded, publicInputs);
        using var script = new ScriptBuilder();
        script.EmitDynamicCall(_hub, "getBatchStatus", CallFlags.ReadOnly, recorded.ChainId, recorded.BatchNumber);
        script.EmitPush((int)BatchStatus.Pending);
        script.Emit(OpCode.NUMEQUAL);
        script.Emit(OpCode.ASSERT);
        // RollupHub accepts a pending slot only when every commitment byte matches.
        script.EmitDynamicCall(_hub, "submitAndFinalizeBatchV2", CallFlags.All, bytes,
            publicInputs.L1MessageHash.GetSpan().ToArray(), publicInputs.BlockContextHash.GetSpan().ToArray(),
            publicInputs.ForcedInclusionCount);
        var receipt = await _send(script.ToArray(), cancellationToken).ConfigureAwait(false);
        if (receipt?.TransactionHash is null || receipt.TransactionHash == UInt256.Zero || receipt.VmState != "HALT")
            throw new InvalidOperationException(
                $"No confirmed HALT receipt for pending batch {recorded.ChainId}/{recorded.BatchNumber}");
    }
}
