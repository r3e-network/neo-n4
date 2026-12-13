using Neo.Extensions.VM;
using Neo.Json;
using Neo.L2.Batch;
using Neo.SmartContract;
using Neo.VM;

namespace Neo.L2.Settlement.Rpc;

/// <summary>Read a RollupHub batch and optional forced queue data from the same VM state.</summary>
/// <remarks>See doc.md §3.2, §7.4 and §15.4.</remarks>
internal static class RollupHubBatchReader
{
    internal static async ValueTask<(SettlementBatchSnapshot Batch, ulong Head)> ReadAsync(
        JsonRpcClient rpc, UInt160 hub, uint chainId, ulong batchNumber,
        ForcedInclusionConsumptionProof[]? proofs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var script = new ScriptBuilder();
        // PACK pops the last result first. Always return one array so the RPC
        // server's ordering of top-level evaluation stack items is irrelevant.
        var size = 2;
        if (proofs is not null)
        {
            for (var i = proofs.Length - 1; i >= 0; i--)
                script.EmitDynamicCall(hub, "isConsumed", CallFlags.ReadOnly, chainId, proofs[i].Nonce);
            script.EmitDynamicCall(hub, "getNextForcedNonce", CallFlags.ReadOnly, chainId);
            size += 1 + proofs.Length;
        }
        script.EmitDynamicCall(hub, "getBatchCommitment", CallFlags.ReadOnly, chainId, batchNumber);
        script.EmitDynamicCall(hub, "getBatchStatus", CallFlags.ReadOnly, chainId, batchNumber);
        script.EmitPush(size);
        script.Emit(OpCode.PACK);
        var result = await rpc.CallAsync("invokescript",
            new JArray { Convert.ToBase64String(script.ToArray()) }, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is not JObject response || response["state"]?.AsString() != "HALT")
            throw new InvalidOperationException($"RollupHub read did not HALT for batch {chainId}/{batchNumber}");
        if (response["stack"] is not JArray { Count: 1 } stack || stack[0] is not JObject packed ||
            packed["type"]?.AsString() != "Array" || packed["value"] is not JArray fields || fields.Count != size)
            throw new InvalidDataException($"Expected one RollupHub array with {size} fields for batch {chainId}/{batchNumber}");

        var status = ParseStatus(fields[0]);
        if (proofs is not null && status != BatchStatus.Finalized)
            throw new InvalidOperationException($"batch {chainId}/{batchNumber} is not finalized");
        if (status is BatchStatus.Unknown or BatchStatus.Reverted)
        {
            if (fields[1] is not JObject item || item["type"]?.AsString() is not ("ByteString" or "Buffer") ||
                item["value"] is not JString value || value.AsString().Length != 0)
                throw new InvalidDataException($"Expected an empty commitment for {status} batch {chainId}/{batchNumber}");
            return (new(status, null), 0);
        }

        var snapshot = new SettlementBatchSnapshot(status, ParseCommitment(fields[1], chainId, batchNumber));
        if (proofs is null) return (snapshot, 0);
        var head = L1BlockEventScannerCore.ParseStackUInt64(fields[2], "getNextForcedNonce");
        for (var i = 0; i < proofs.Length; i++)
        {
            var nonce = proofs[i].Nonce;
            if (RpcContractReader.ParseBoolean(fields[i + 3]) != (nonce < head))
                throw new InvalidDataException($"Consumption flag for nonce {nonce} disagrees with queue head {head}");
        }
        return (snapshot, head);
    }

    internal static BatchStatus ParseStatus(JToken? result)
    {
        var value = L1BlockEventScannerCore.ParseStackUInt32(result, "getBatchStatus");
        if (value > (uint)BatchStatus.Reverted)
            throw new InvalidDataException($"Unexpected RollupHub batch status {value}");
        return (BatchStatus)value;
    }

    internal static L2BatchCommitment ParseCommitment(JToken? result, uint chainId, ulong batchNumber)
    {
        var bytes = RpcContractReader.ParseStorageRecord(result, $"getBatchCommitment({chainId}/{batchNumber})");
        if (bytes.Length < BatchSerializer.CommitmentFixedSize)
            throw new InvalidDataException($"Truncated commitment for batch {chainId}/{batchNumber}");
        var commitment = BatchSerializer.Decode(bytes);
        if (commitment.ChainId != chainId || commitment.BatchNumber != batchNumber)
            throw new InvalidDataException(
                $"L1 commitment identity {commitment.ChainId}/{commitment.BatchNumber} does not match requested batch {chainId}/{batchNumber}");
        return commitment;
    }
}
