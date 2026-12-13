using Neo.L2.Persistence;
using Neo.L2.State;

namespace Neo.L2.Messaging;

/// <summary>
/// <see cref="IMessageRouter"/> with an in-memory inbox/outbox and a pluggable
/// <see cref="IL2KeyValueStore"/> for the finalized-proof map. Production wires
/// <see cref="RocksDbKeyValueStore"/> so finalized message proofs survive node
/// restarts and remain queryable via <see cref="GetMessageProofAsync"/>.
/// </summary>
/// <remarks>
/// Inbox + outbox are transient — on restart they're re-drained from L1. The
/// finalized-proof map is durability-critical: once a batch's messages finalize, RPC
/// callers can query their inclusion proofs until governance reverts the source batch.
/// </remarks>
public sealed class InMemoryMessageRouter : IMessageRouter, IValidatedCallRouter, IRevertibleL1MessageSource, IRevertibleMessageProofSink, IAtomicMessageProofSink, IDisposable
{
    private readonly L1MessageInbox _inbox;
    private readonly L2Outbox _outbox;
    private readonly IL2KeyValueStore _finalized;
    private readonly bool _ownsFinalized;
    private readonly Lock _proofGate = new();
    private bool _disposed;

    /// <summary>The L1 inbox feeding inbound messages.</summary>
    public L1MessageInbox Inbox => _inbox;

    /// <summary>The current-batch outbox.</summary>
    public L2Outbox Outbox => _outbox;

    /// <summary>Construct with optional pre-configured inbox/outbox. Finalized proofs
    /// default to an in-memory KV backing — production passes a RocksDB backing via the
    /// alternate ctor.</summary>
    public InMemoryMessageRouter(L1MessageInbox? inbox = null, L2Outbox? outbox = null)
        : this(inbox, outbox, new InMemoryKeyValueStore(), ownsFinalized: true) { }

    /// <summary>
    /// Construct with a caller-supplied <see cref="IL2KeyValueStore"/> for the
    /// finalized-proof map. Production wires <see cref="RocksDbKeyValueStore"/> here so
    /// finalized message proofs survive node restarts.
    /// </summary>
    public InMemoryMessageRouter(
        L1MessageInbox? inbox,
        L2Outbox? outbox,
        IL2KeyValueStore finalized,
        bool ownsFinalized = false)
    {
        ArgumentNullException.ThrowIfNull(finalized);
        _inbox = inbox ?? new L1MessageInbox();
        _outbox = outbox ?? new L2Outbox();
        _finalized = finalized;
        _ownsFinalized = ownsFinalized;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<CrossChainMessage>> DequeueL1MessagesAsync(
        uint chainId, int maxMessages, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask<IReadOnlyList<CrossChainMessage>>(_inbox.Dequeue(maxMessages));
    }

    /// <inheritdoc />
    public void ConfirmL1MessagesConsumed(IReadOnlyList<CrossChainMessage> messages)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _inbox.ConfirmConsumed(messages);
    }

    void IValidatedCallRouter.ConfirmValidatedCalls(ValidatedL1Calls calls)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _inbox.ConfirmValidatedCalls(calls);
    }

    void IRevertibleL1MessageSource.RestoreRevertedMessages(uint chainId, IReadOnlyList<CrossChainMessage> messages)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _inbox.RestoreRevertedCalls(chainId, messages);
    }

    /// <inheritdoc />
    public void ReleaseL1MessageReservations(IReadOnlyList<CrossChainMessage> messages)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _inbox.ReleaseReservations(messages);
    }

    /// <inheritdoc />
    public ValueTask EnqueueOutboundAsync(IReadOnlyList<CrossChainMessage> messages, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _outbox.AddRange(messages, cancellationToken);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<ReadOnlyMemory<byte>?> GetMessageProofAsync(UInt256 messageHash, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        // Null UInt256 would NRE inside the underlying store's lookup; surface
        // it at the API boundary like the iter-148/149 sweep.
        ArgumentNullException.ThrowIfNull(messageHash);
        byte[]? bytes;
        lock (_proofGate)
        {
            bytes = _finalized.Get(messageHash.GetSpan());
        }
        if (bytes is null)
            return new ValueTask<ReadOnlyMemory<byte>?>((ReadOnlyMemory<byte>?)null);
        return new ValueTask<ReadOnlyMemory<byte>?>(new ReadOnlyMemory<byte>(bytes));
    }

    /// <inheritdoc />
    public ValueTask PublishMessageProofsAsync(
        uint chainId, ulong batchNumber, UInt256 messageRoot,
        IReadOnlyList<FinalizedMessageProof> proofs, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        FinalizedMessageProofStore.PublishBatch(_finalized, _proofGate, chainId, batchNumber, messageRoot, proofs, cancellationToken);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask PublishAsync(
        FinalizedMessageProof proof,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(proof);
        var (leaf, bytes) = proof.ValidateAndEncode();
        lock (_proofGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FinalizedMessageProofStore.Publish(_finalized, leaf, bytes);
        }
        return ValueTask.CompletedTask;
    }

    void IRevertibleMessageProofSink.RevertMessageProofs(uint chainId, IReadOnlyList<FinalizedMessageProof> proofs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_proofGate) FinalizedMessageProofStore.Revert(_finalized, chainId, proofs);
    }

    /// <summary>Import trusted proof bytes. Identical retries succeed and conflicting replacements fail.</summary>
    /// <remarks>Use <see cref="PublishAsync"/> for full message and inclusion validation.</remarks>
    public void RecordFinalized(UInt256 messageHash, ReadOnlyMemory<byte> proofBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(messageHash);
        var bytes = proofBytes.Span;
        lock (_proofGate) FinalizedMessageProofStore.Publish(_finalized, messageHash, bytes);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsFinalized) _finalized.Dispose();
    }
}
