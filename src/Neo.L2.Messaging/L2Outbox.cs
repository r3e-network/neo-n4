using Neo.L2.State;
using Neo.L2.Telemetry;

namespace Neo.L2.Messaging;

/// <summary>Counts and Merkle roots from one consistent read of both outbound trees.</summary>
/// <remarks>See doc.md §10.2 and §10.3.</remarks>
public sealed record L2OutboxSnapshot(int L2ToL1Count, int L2ToL2Count, UInt256 L2ToL1Root, UInt256 L2ToL2Root);

/// <summary>Per-batch outbox with separate commitments for L1 and peer L2 destinations.</summary>
/// <remarks>
/// See doc.md §10.2, §10.3 and §17. Each source L2 tracks nonces by sender and destination.
/// Native execution also enforces its own sender-wide nonce rule. Writers publish an entire
/// selection under the same lock used by proof readers and <see cref="GetSnapshot"/>.
/// </remarks>
public sealed class L2Outbox
{
    /// <summary>Special value that names Neo L1 in <see cref="CrossChainMessage.TargetChainId"/>.</summary>
    public const uint L1ChainId = ChainIdValidator.L1ChainId;

    private readonly Lock _gate = new();
    private readonly MessageTree _l2ToL1;
    private readonly MessageTree _l2ToL2;
    private readonly HashSet<Slot> _slots = new();
    private readonly IL2Metrics _metrics;
    private uint? _sourceChainId;

    private readonly record struct Slot(UInt160 Sender, uint Target, ulong Nonce)
    {
        internal Slot(CrossChainMessage message) : this(message.Sender, message.TargetChainId, message.Nonce) { }
    }

    /// <summary>Bind to the source of the first successful insertion.</summary>
    public L2Outbox(IL2Metrics? metrics = null)
    {
        _metrics = metrics ?? NoOpMetrics.Instance;
        _l2ToL1 = new MessageTree(_gate);
        _l2ToL2 = new MessageTree(_gate);
    }

    /// <summary>Restrict this outbox to a configured source L2.</summary>
    public L2Outbox(uint sourceChainId, IL2Metrics? metrics = null) : this(metrics)
    {
        _sourceChainId = ChainIdValidator.ValidateL2(sourceChainId, nameof(sourceChainId));
    }

    /// <summary>Number of L2 → L1 messages staged.</summary>
    public int L2ToL1Count => _l2ToL1.Count;

    /// <summary>Number of L2 → L2 messages staged.</summary>
    public int L2ToL2Count => _l2ToL2.Count;

    /// <summary>Return both destination counts and roots at one point in time.</summary>
    public L2OutboxSnapshot GetSnapshot()
    {
        lock (_gate) return new(L2ToL1Count, L2ToL2Count, L2ToL1Root, L2ToL2Root);
    }

    /// <summary>Add a message and return its index within its destination tree.</summary>
    public int Add(CrossChainMessage message)
    {
        var snapshot = Prepare(message);
        int index;
        lock (_gate)
        {
            CheckAvailable(snapshot);
            index = Append(snapshot);
        }
        _metrics.SafeIncrementCounter(MetricNames.MessagesEmitted);
        return index;
    }

    /// <summary>
    /// Validate and stage all messages in input order. A rejected or cancelled selection
    /// leaves the previously published roots, positions and counters unchanged.
    /// </summary>
    public void AddRange(IReadOnlyList<CrossChainMessage> messages, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(messages);
        var count = messages.Count;
        if (count == 0) return;
        var selected = new List<CrossChainMessage>(Math.Min(count, 256));
        var slots = new HashSet<Slot>();
        var hashes = new HashSet<UInt256>();
        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = Prepare(messages[i]);
            if (i != 0 && snapshot.SourceChainId != selected[0].SourceChainId)
                throw new InvalidDataException("Outbound messages must originate on one L2.");
            if (!slots.Add(new Slot(snapshot)) || !hashes.Add(snapshot.MessageHash))
                throw Duplicate(snapshot);
            selected.Add(snapshot);
        }

        lock (_gate)
        {
            foreach (var message in selected) CheckAvailable(message);
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var message in selected) Append(message);
        }
        _metrics.SafeIncrementCounter(MetricNames.MessagesEmitted, count);
    }

    private static CrossChainMessage Prepare(CrossChainMessage message)
    {
        var snapshot = MessageTree.Prepare(message);
        ValidateOutbound(snapshot);
        return snapshot;
    }

    internal static void ValidateOutbound(CrossChainMessage message)
    {
        ArgumentNullException.ThrowIfNull(message.Sender);
        ArgumentNullException.ThrowIfNull(message.Receiver);
        if (message.SourceChainId == L1ChainId || message.SourceChainId == message.TargetChainId)
            throw new InvalidDataException($"Invalid outbound route {message.SourceChainId} to {message.TargetChainId}.");
        if (message.Nonce == 0 || message.Sender.Equals(UInt160.Zero) || message.Receiver.Equals(UInt160.Zero))
            throw new InvalidDataException("Outbound messages require a positive nonce and non-zero sender and receiver.");
    }

    private static InvalidDataException Duplicate(CrossChainMessage message) =>
        new($"Duplicate outbound message for sender {message.Sender}, target {message.TargetChainId}, nonce {message.Nonce}.");

    private MessageTree Destination(CrossChainMessage message) =>
        message.TargetChainId == L1ChainId ? _l2ToL1 : _l2ToL2;

    private void CheckAvailable(CrossChainMessage message)
    {
        if (_sourceChainId is uint source && message.SourceChainId != source)
            throw new InvalidDataException($"Outbound message originates on chain {message.SourceChainId}, expected {source}.");
        if (_slots.Contains(new Slot(message)) || Destination(message).TryGetIndex(message.MessageHash, out _))
            throw Duplicate(message);
    }

    private int Append(CrossChainMessage message)
    {
        _sourceChainId ??= message.SourceChainId;
        _slots.Add(new Slot(message));
        return Destination(message).AppendPrepared(message);
    }

    /// <summary>Merkle root of L2 → L1 messages.</summary>
    public UInt256 L2ToL1Root => _l2ToL1.Root;

    /// <summary>Merkle root of L2 → L2 messages.</summary>
    public UInt256 L2ToL2Root => _l2ToL2.Root;

    /// <summary>Read-only proof view of L2 → L1 messages.</summary>
    public MessageTree L2ToL1Tree => _l2ToL1;

    /// <summary>Read-only proof view of L2 → L2 messages.</summary>
    public MessageTree L2ToL2Tree => _l2ToL2;
}
