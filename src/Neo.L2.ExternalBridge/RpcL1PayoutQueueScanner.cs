using System.Text;
using Neo.Json;
using Neo.L2.Bridge.External;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;

namespace Neo.L2.ExternalBridge;

/// <summary>Durable finalized-block scanner for one immutable L1 payout adapter.</summary>
/// <remarks>
/// See <c>doc.md</c> §11.3 and §17. An instruction is validated and inserted into the durable
/// outbox before the block cursor advances. A crash can replay a finalized block but cannot skip
/// an instruction. The exact adapter contract hash authenticates the notification source.
/// </remarks>
public sealed class RpcL1PayoutQueueScanner : IDisposable
{
    private const string EventName = "PayoutEnqueued";
    private static readonly byte[] CursorNamespace =
        Encoding.ASCII.GetBytes("neo4:l2-payout-relay:scan:v1:");

    private readonly UInt160 _adapter;
    private readonly uint _neoChainId;
    private readonly PersistentL2PayoutOutbox _outbox;
    private readonly L1BlockEventScannerCore _core;

    /// <summary>Construct a finalized scanner over the same durable store as the outbox.</summary>
    public RpcL1PayoutQueueScanner(
        JsonRpcClient rpc,
        UInt160 adapter,
        uint neoChainId,
        IL2KeyValueStore store,
        PersistentL2PayoutOutbox outbox,
        uint startHeight,
        uint finalityDepth = 1,
        int maximumBlocksPerScan = 256)
    {
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentNullException.ThrowIfNull(adapter);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(outbox);
        if (adapter == UInt160.Zero)
            throw new ArgumentException("Adapter hash must not be zero.", nameof(adapter));
        if (neoChainId == 0) throw new ArgumentOutOfRangeException(nameof(neoChainId));

        _adapter = adapter;
        _neoChainId = neoChainId;
        _outbox = outbox;
        var cursorKey = L1BlockEventScannerCore.BuildBaseKey(CursorNamespace, adapter, neoChainId);
        _core = new L1BlockEventScannerCore(
            rpc,
            adapter,
            store,
            cursorKey,
            startHeight,
            finalityDepth,
            maximumBlocksPerScan,
            "Payout scan",
            ownsStore: false);
    }

    /// <summary>Scan finalized L1 blocks and durably enqueue every exact adapter event.</summary>
    public ValueTask<int> ScanAsync(CancellationToken cancellationToken = default)
        => _core.ScanAsync(
            static eventName => string.Equals(eventName, EventName, StringComparison.Ordinal),
            (transactionHash, _, values, _) =>
            {
                var instruction = ParseInstruction(values, transactionHash);
                _outbox.Enqueue(instruction);
                return ValueTask.CompletedTask;
            },
            cancellationToken);

    /// <inheritdoc />
    public void Dispose() => _core.Dispose();

    private L2PayoutInstruction ParseInstruction(JArray values, UInt256 transactionHash)
    {
        if (values.Count != 12)
        {
            throw new InvalidDataException(
                $"{EventName} in {transactionHash} has a non-canonical state payload");
        }

        var sequence = L1BlockEventScannerCore.ParseStackUInt64(values[0], "PayoutEnqueued.sequence");
        var messageHash = L1BlockEventScannerCore.ParseStackUInt256(values[1], "PayoutEnqueued.messageHash");
        var externalChainId = L1BlockEventScannerCore.ParseStackUInt32(values[2], "PayoutEnqueued.externalChainId");
        var neoChainId = L1BlockEventScannerCore.ParseStackUInt32(values[3], "PayoutEnqueued.neoChainId");
        var nonce = L1BlockEventScannerCore.ParseStackUInt64(values[4], "PayoutEnqueued.nonce");
        var foreignAssetBytes = L1BlockEventScannerCore.ParseStackBytes(values[5], "PayoutEnqueued.foreignAsset");
        ExternalAssetId foreignAsset;
        try
        {
            foreignAsset = new ExternalAssetId(foreignAssetBytes);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(
                "PayoutEnqueued.foreignAsset is not a canonical foreign asset identifier", exception);
        }
        var neoAsset = L1BlockEventScannerCore.ParseStackUInt160(values[6], "PayoutEnqueued.neoAsset");
        var recipient = L1BlockEventScannerCore.ParseStackUInt160(values[7], "PayoutEnqueued.recipient");
        var amount = L1BlockEventScannerCore.ParseStackInteger(values[8], "PayoutEnqueued.amount");
        var deadline = L1BlockEventScannerCore.ParseStackUInt64(values[9], "PayoutEnqueued.deadline");
        var sourceTransaction = L1BlockEventScannerCore.ParseStackUInt256(values[10], "PayoutEnqueued.sourceTransaction");
        var messageBytes = L1BlockEventScannerCore.ParseStackBytes(values[11], "PayoutEnqueued.messageBytes");
        var instruction = L2PayoutInstruction.Decode(
            sequence, _adapter, neoAsset, messageHash, messageBytes, _neoChainId);

        if (instruction.Message.ExternalChainId != externalChainId
            || instruction.Message.NeoChainId != neoChainId
            || instruction.Message.Nonce != nonce
            || instruction.ForeignAsset != foreignAsset
            || instruction.Message.Recipient != recipient
            || instruction.Amount != amount
            || instruction.Message.DeadlineUnixSeconds != deadline
            || instruction.Message.SourceTxRef != sourceTransaction)
        {
            throw new InvalidDataException(
                $"{EventName} in {transactionHash} fields do not match canonical message bytes");
        }
        return instruction;
    }
}
