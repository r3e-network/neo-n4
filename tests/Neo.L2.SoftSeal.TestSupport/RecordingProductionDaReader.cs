using Neo.Cryptography;

namespace Neo.L2.SoftSeal.TestSupport;

/// <summary>
/// Independently instantiated offline production-DA reader over recording-writer test evidence.
/// This adapter exercises the recovery interface without claiming funded public DA availability.
/// </summary>
public sealed class RecordingProductionDaReader : IProductionDAReader
{
    private readonly RecordingProductionDaWriter _source;

    public RecordingProductionDaReader(RecordingProductionDaWriter source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
    }

    public DAMode Mode => _source.Mode;

    public DAReceiptKind ReceiptKind => _source.ReceiptKind;

    public int ReadCount { get; private set; }

    public ValueTask<ReadOnlyMemory<byte>?> ReadAsync(
        DAReceipt receipt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentNullException.ThrowIfNull(receipt.Commitment);
        cancellationToken.ThrowIfCancellationRequested();
        ReadCount++;
        if (!receipt.HasRequiredMetadata(Mode, ReceiptKind)
            || !_source.TryGetPayload(receipt.Commitment, out var payload)
            || !Crypto.Hash256(payload.Span).AsSpan().SequenceEqual(receipt.Commitment.GetSpan()))
        {
            return ValueTask.FromResult<ReadOnlyMemory<byte>?>(null);
        }
        return ValueTask.FromResult<ReadOnlyMemory<byte>?>(payload);
    }
}
