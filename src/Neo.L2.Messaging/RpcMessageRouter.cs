using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;
using Neo.L2.State;

namespace Neo.L2.Messaging;

/// <summary>
/// Production <see cref="IMessageRouter"/> backed by the SharedBridge L1 RPC ABI, durable
/// finalized-event discovery, local inbound reservations, and a pluggable finalized-proof store.
/// </summary>
/// <remarks>
/// See doc.md §10.1 and §15.1.
/// <para>
/// <strong>Inbound (L1→L2)</strong>: <see cref="DequeueL1MessagesAsync"/> scans finalized
/// <c>L1ToL2Enqueued</c> events, reads <c>getL1ToL2Message</c>, validates the canonical message,
/// and reserves it for one sealed batch. The batcher must call
/// <see cref="ConfirmL1MessagesConsumed"/> after durable persistence or
/// <see cref="ReleaseL1MessageReservations"/> after failure.
/// </para>
/// <para>
/// <strong>Outbound (L2-internal)</strong>: <see cref="EnqueueOutboundAsync"/> stages outbound
/// messages in a local <see cref="L2Outbox"/> consumed by the batcher.
/// </para>
/// <para>
/// <strong>Proofs</strong>: <see cref="GetMessageProofAsync"/> reads finalized inclusion proofs
/// from a caller-supplied <see cref="IL2KeyValueStore"/>.
/// </para>
/// </remarks>
public sealed class RpcMessageRouter : IMessageRouter, IValidatedCallRouter, IRevertibleL1MessageSource, IRevertibleMessageProofSink, IAtomicMessageProofSink, IDisposable
{
    private readonly JsonRpcClient _rpc;
    private readonly UInt160 _routerHash;
    private readonly uint _chainId;
    private readonly TimeSpan _cacheTtl;
    private readonly bool _ownsRpc;
    private readonly bool _ownsFinalized;
    private readonly RpcMessageRouterEventScanner? _eventScanner;
    private readonly L2Outbox _outbox;
    private readonly IL2KeyValueStore _finalized;
    private const int MaxConcurrentReads = 8;
    private readonly SortedSet<ulong> _readyInbound = new();
    private readonly Dictionary<ulong, CrossChainMessage> _reservedInbound = new();
    private readonly Dictionary<ulong, UInt256> _consumedInbound = new();
    private readonly Lock _reservationGate = new();
    private readonly SemaphoreSlim _dequeueGate = new(1, 1);
    private readonly Lock _proofGate = new();
    private readonly List<CrossChainMessage> _cachedInbound = new();
    private long _cacheStarted;
    private long _inboundRevision;
    private volatile bool _disposed;

    /// <summary>Construct a SharedBridge message router.</summary>
    /// <param name="rpc">L1 JSON-RPC client.</param>
    /// <param name="routerHash">Deployed <c>NeoHub.SharedBridge</c> hash.</param>
    /// <param name="chainId">L2 chain id this router serves.</param>
    /// <param name="knownInboundNonces">Explicit recovery seed; normal discovery uses <paramref name="eventScanner"/>.</param>
    /// <param name="finalized">Finalized-proof store; null selects an in-memory store for devnet/tests.</param>
    /// <param name="ownsFinalized">If true, dispose <paramref name="finalized"/> with this router.</param>
    /// <param name="cacheTtl">TTL for validated reads retained during partial retries (default 5s).</param>
    /// <param name="ownsRpc">If true, dispose <paramref name="rpc"/> with this router.</param>
    /// <param name="eventScanner">Durable finalized-event scanner; production supplies one.</param>
    public RpcMessageRouter(
        JsonRpcClient rpc,
        UInt160 routerHash,
        uint chainId,
        IEnumerable<ulong> knownInboundNonces,
        IL2KeyValueStore? finalized = null,
        bool ownsFinalized = true,
        TimeSpan? cacheTtl = null,
        bool ownsRpc = false,
        RpcMessageRouterEventScanner? eventScanner = null)
    {
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentNullException.ThrowIfNull(routerHash);
        ArgumentNullException.ThrowIfNull(knownInboundNonces);
        if (routerHash.Equals(UInt160.Zero))
            throw new ArgumentException("SharedBridge hash must not be zero", nameof(routerHash));
        ChainIdValidator.ValidateL2(chainId);
        if (eventScanner is not null && !eventScanner.Matches(routerHash, chainId))
            throw new ArgumentException("event scanner must match the router chain and SharedBridge", nameof(eventScanner));
        _rpc = rpc;
        _routerHash = new UInt160(routerHash.GetSpan());
        _chainId = chainId;
        _outbox = new L2Outbox(chainId);
        _cacheTtl = cacheTtl ?? TimeSpan.FromSeconds(5);
        _ownsRpc = ownsRpc;
        _eventScanner = eventScanner;
        if (finalized is null)
        {
            _finalized = new InMemoryKeyValueStore();
            _ownsFinalized = true;
        }
        else
        {
            _finalized = finalized;
            _ownsFinalized = ownsFinalized;
        }
        foreach (var nonce in knownInboundNonces)
            RegisterInboundNonce(nonce);
        if (_eventScanner is not null)
        {
            foreach (var nonce in _eventScanner.LoadTrackedNonces())
                RegisterDiscoveredNonce(nonce);
        }
    }

    /// <summary>
    /// Open a production router whose durable event store lives under
    /// <see cref="NeoHubDeployReport.RelativeMessageRouterEventStoreDir"/>. Optionally open a
    /// durable finalized-proof store under <see cref="NeoHubDeployReport.RelativeMessageRouterProofStoreDir"/>.
    /// </summary>
    public static RpcMessageRouter OpenFromChainDirectory(
        string chainDirectory,
        JsonRpcClient rpc,
        UInt160 messageRouterHash,
        uint chainId,
        uint startHeight,
        uint finalityDepth = 1,
        int maximumBlocksPerScan = 256,
        bool openFinalizedProofStore = true,
        bool ownsRpc = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chainDirectory);
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentNullException.ThrowIfNull(messageRouterHash);
        if (startHeight == 0)
            throw new ArgumentOutOfRangeException(
                nameof(startHeight), "SharedBridge deployment height must be non-zero");

        var root = System.IO.Path.GetFullPath(chainDirectory);
        if (!System.IO.Directory.Exists(root))
            throw new System.IO.DirectoryNotFoundException(
                $"Chain directory not found: {root}. Run neo-stack init-l2 first.");

        NeoHubDeployReport.EnsureSettlementStoreDirectories(root);
        var eventPath = System.IO.Path.Combine(
            root, NeoHubDeployReport.RelativeMessageRouterEventStoreDir);
        System.IO.Directory.CreateDirectory(eventPath);
        RocksDbKeyValueStore? eventStore = null;
        RpcMessageRouterEventScanner? scanner = null;
        IL2KeyValueStore? finalized = null;
        var ownsFinalized = false;
        try
        {
            eventStore = new RocksDbKeyValueStore(eventPath);
            scanner = new RpcMessageRouterEventScanner(
                rpc,
                messageRouterHash,
                chainId,
                eventStore,
                startHeight,
                finalityDepth,
                maximumBlocksPerScan,
                ownsStore: true);

            if (openFinalizedProofStore)
            {
                var proofPath = System.IO.Path.Combine(
                    root, NeoHubDeployReport.RelativeMessageRouterProofStoreDir);
                System.IO.Directory.CreateDirectory(proofPath);
                finalized = new RocksDbKeyValueStore(proofPath);
                ownsFinalized = true;
            }

            return new RpcMessageRouter(
                rpc,
                messageRouterHash,
                chainId,
                Array.Empty<ulong>(),
                finalized: finalized,
                ownsFinalized: ownsFinalized,
                ownsRpc: ownsRpc,
                eventScanner: scanner);
        }
        catch
        {
            finalized?.Dispose();
            if (scanner is null) eventStore?.Dispose();
            else scanner.Dispose();
            throw;
        }
    }

    /// <summary>Count of discovered inbound nonces that are not confirmed consumed.</summary>
    public int KnownInboundNonceCount
    {
        get
        {
            ThrowIfDisposed();
            lock (_reservationGate) return _readyInbound.Count + _reservedInbound.Count;
        }
    }

    /// <summary>Count of inbound messages reserved for an unfinished batch.</summary>
    public int ReservedInboundNonceCount
    {
        get
        {
            ThrowIfDisposed();
            lock (_reservationGate) return _reservedInbound.Count;
        }
    }

    /// <summary>Count of inbound messages confirmed from durable batches in this process.</summary>
    public int ConsumedInboundNonceCount
    {
        get
        {
            ThrowIfDisposed();
            lock (_reservationGate) return _consumedInbound.Count;
        }
    }

    /// <summary>Explicitly register a recovery nonce; normal discovery uses the durable scanner.</summary>
    public bool RegisterInboundNonce(ulong nonce)
    {
        ThrowIfDisposed();
        lock (_reservationGate)
        {
            if (_consumedInbound.ContainsKey(nonce)) return false;
            _eventScanner?.TrackNonce(nonce);
            return RegisterDiscoveredNonceLocked(nonce);
        }
    }

    /// <summary>Force a fresh L1 read on the next <see cref="DequeueL1MessagesAsync"/>.</summary>
    public void InvalidateInboundCache()
    {
        ThrowIfDisposed();
        lock (_reservationGate) InvalidateInboundCacheLocked();
    }

    private void InvalidateInboundCacheLocked()
    {
        _cachedInbound.Clear();
        _inboundRevision++;
    }

    /// <inheritdoc />
    public ValueTask PublishMessageProofsAsync(
        uint chainId, ulong batchNumber, UInt256 messageRoot,
        IReadOnlyList<FinalizedMessageProof> proofs, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (chainId != _chainId) throw new InvalidDataException("Finalized messages belong to another chain");
        FinalizedMessageProofStore.PublishBatch(_finalized, _proofGate, chainId, batchNumber, messageRoot, proofs, cancellationToken);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask PublishAsync(
        FinalizedMessageProof proof,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(proof);
        var (leaf, bytes) = proof.ValidateAndEncode(_chainId);
        lock (_proofGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FinalizedMessageProofStore.Publish(_finalized, leaf, bytes);
        }
        return ValueTask.CompletedTask;
    }

    void IRevertibleMessageProofSink.RevertMessageProofs(uint chainId, IReadOnlyList<FinalizedMessageProof> proofs)
    {
        ThrowIfDisposed();
        if (chainId != _chainId) throw new InvalidDataException("Rollback belongs to another chain");
        lock (_proofGate) FinalizedMessageProofStore.Revert(_finalized, chainId, proofs);
    }

    /// <summary>Import trusted proof bytes. Identical retries succeed and conflicting replacements fail.</summary>
    /// <remarks>Use <see cref="PublishAsync"/> for full message and inclusion validation.</remarks>
    public void RecordFinalizedProof(UInt256 messageHash, ReadOnlyMemory<byte> proofBytes)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(messageHash);
        var bytes = proofBytes.Span;
        lock (_proofGate) FinalizedMessageProofStore.Publish(_finalized, messageHash, bytes);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<CrossChainMessage>> DequeueL1MessagesAsync(
        uint chainId, int maxMessages, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (chainId != _chainId)
            throw new ArgumentException($"chainId {chainId} differs from local {_chainId}", nameof(chainId));
        if (maxMessages < 0) throw new ArgumentOutOfRangeException(nameof(maxMessages));
        cancellationToken.ThrowIfCancellationRequested();
        if (maxMessages == 0) return Array.Empty<CrossChainMessage>();

        await _dequeueGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (_eventScanner is not null)
                await _eventScanner.ScanAsync(nonce => RegisterDiscoveredNonce(nonce), cancellationToken)
                    .ConfigureAwait(false);
            return await ReserveInboundAsync(maxMessages, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _dequeueGate.Release();
        }
    }

    // Keep RPC work outside the reservation lock. The async gate bounds total reads
    // across callers, while confirmations and rollbacks can still change the prefix.
    private async ValueTask<IReadOnlyList<CrossChainMessage>> ReserveInboundAsync(
        int maxMessages, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ulong[] nonces;
            long revision;
            int offset;
            lock (_reservationGate)
            {
                ThrowIfDisposed();
                if (_readyInbound.Count == 0) return [];
                nonces = _readyInbound.Take(maxMessages).ToArray();
                revision = _inboundRevision;
                if (_cachedInbound.Count != 0 && Stopwatch.GetElapsedTime(_cacheStarted) >= _cacheTtl)
                    _cachedInbound.Clear();
                offset = Math.Min(_cachedInbound.Count, nonces.Length);
            }

            // Retain only fully verified windows for a retry. No reservation is
            // published until every selected call has passed validation.
            while (offset < nonces.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var length = Math.Min(MaxConcurrentReads, nonces.Length - offset);
                var reads = new Task<CrossChainMessage>[length];
                for (var i = 0; i < length; i++)
                    reads[i] = FetchOneAsync(nonces[offset + i], cancellationToken);
                var window = await Task.WhenAll(reads).ConfigureAwait(false);
                lock (_reservationGate)
                {
                    if (revision != _inboundRevision) break;
                    if (_cachedInbound.Count == 0) _cacheStarted = Stopwatch.GetTimestamp();
                    _cachedInbound.AddRange(window);
                    offset += length;
                }
            }

            lock (_reservationGate)
            {
                ThrowIfDisposed();
                cancellationToken.ThrowIfCancellationRequested();
                if (revision != _inboundRevision) continue;
                var result = _cachedInbound.GetRange(0, nonces.Length);
                foreach (var message in result)
                {
                    _readyInbound.Remove(message.Nonce);
                    _reservedInbound.Add(message.Nonce, message.Snapshot());
                }
                _cachedInbound.Clear();
                return result;
            }
        }
        throw new InvalidOperationException("L1 inbox changed repeatedly while reserving calls");
    }

    /// <inheritdoc />
    public void ConfirmL1MessagesConsumed(IReadOnlyList<CrossChainMessage> messages)
    {
        ThrowIfDisposed();
        ConfirmValidatedCalls(ValidatedL1Calls.Validate(_chainId, messages));
    }

    uint? IValidatedCallRouter.BoundChainId => _chainId;

    void IValidatedCallRouter.ConfirmValidatedCalls(ValidatedL1Calls calls) => ConfirmValidatedCalls(calls);

    private void ConfirmValidatedCalls(ValidatedL1Calls calls)
    {
        ThrowIfDisposed();
        if (calls.ChainId != _chainId)
            throw new InvalidDataException("Recovered calls belong to another chain");
        var snapshot = calls.Items;
        if (snapshot.IsEmpty) return;
        lock (_reservationGate)
        {
            var additions = 0;
            foreach (var (nonce, hash) in snapshot)
            {
                if (_consumedInbound.TryGetValue(nonce, out var consumedHash))
                {
                    if (!consumedHash.Equals(hash))
                        throw new InvalidDataException($"L1→L2 nonce {nonce} conflicts with its consumed hash");
                    continue;
                }
                // Reservations are private snapshots of canonically decoded RPC responses.
                if (_reservedInbound.TryGetValue(nonce, out var reserved) && !reserved.MessageHash.Equals(hash))
                    throw new InvalidDataException($"L1→L2 nonce {nonce} differs from its reservation");
                additions++;
            }
            _consumedInbound.EnsureCapacity(checked(_consumedInbound.Count + additions));
            if (_eventScanner is not null)
                foreach (var (nonce, _) in snapshot) _eventScanner.ForgetNonce(nonce);
            if (additions == 0) return;
            InvalidateInboundCacheLocked();
            foreach (var (nonce, hash) in snapshot)
            {
                _consumedInbound.TryAdd(nonce, hash);
                _reservedInbound.Remove(nonce);
                _readyInbound.Remove(nonce);
            }
        }
    }

    void IRevertibleL1MessageSource.RestoreRevertedMessages(uint chainId, IReadOnlyList<CrossChainMessage> messages)
    {
        ThrowIfDisposed();
        if (chainId != _chainId) throw new InvalidDataException("Message rollback belongs to another chain");
        var snapshot = ValidatedL1Calls.Validate(_chainId, messages).Items;
        lock (_reservationGate)
        {
            foreach (var message in snapshot)
            {
                if ((_consumedInbound.TryGetValue(message.Nonce, out var hash) && !hash.Equals(message.MessageHash))
                    || (_reservedInbound.TryGetValue(message.Nonce, out var reserved) && !reserved.MessageHash.Equals(message.MessageHash)))
                    throw new InvalidDataException($"Reverted call {message.Nonce} conflicts with the router");
            }
            foreach (var message in snapshot) _eventScanner?.TrackNonce(message.Nonce);
            if (snapshot.Length != 0) InvalidateInboundCacheLocked();
            foreach (var message in snapshot)
            {
                _consumedInbound.Remove(message.Nonce);
                _reservedInbound.Remove(message.Nonce);
                _readyInbound.Add(message.Nonce);
            }
        }
    }

    /// <inheritdoc />
    public void ReleaseL1MessageReservations(IReadOnlyList<CrossChainMessage> messages)
    {
        ThrowIfDisposed();
        var snapshot = ValidatedL1Calls.Validate(_chainId, messages).Items;
        lock (_reservationGate)
        {
            var toRelease = new List<ulong>();
            foreach (var message in snapshot)
            {
                if (_consumedInbound.TryGetValue(message.Nonce, out var consumedHash))
                {
                    if (!consumedHash.Equals(message.MessageHash))
                        throw new InvalidDataException($"L1→L2 nonce {message.Nonce} conflicts with its consumed hash");
                    continue;
                }
                if (!_reservedInbound.TryGetValue(message.Nonce, out var reserved)) continue;
                if (!reserved.MessageHash.Equals(message.MessageHash))
                    throw new InvalidDataException($"L1→L2 nonce {message.Nonce} differs from its reservation");
                toRelease.Add(message.Nonce);
            }

            if (toRelease.Count != 0) InvalidateInboundCacheLocked();
            foreach (var nonce in toRelease)
            {
                if (!_reservedInbound.Remove(nonce))
                    throw new InvalidOperationException($"L1→L2 nonce {nonce} disappeared during release");
                _readyInbound.Add(nonce);
            }
        }
    }

    /// <inheritdoc />
    public ValueTask EnqueueOutboundAsync(IReadOnlyList<CrossChainMessage> messages, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        _outbox.AddRange(messages, cancellationToken);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<ReadOnlyMemory<byte>?> GetMessageProofAsync(UInt256 messageHash, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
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

    /// <summary>The L2-internal outbox; the batcher consumes its contents when sealing.</summary>
    public L2Outbox Outbox
    {
        get
        {
            ThrowIfDisposed();
            return _outbox;
        }
    }

    private bool RegisterDiscoveredNonce(ulong nonce)
    {
        lock (_reservationGate)
        {
            // The scanner persisted the event before this callback. A restored
            // cursor may rediscover a call already confirmed from durable batches.
            if (_consumedInbound.ContainsKey(nonce))
            {
                _eventScanner?.ForgetNonce(nonce);
                return false;
            }
            return RegisterDiscoveredNonceLocked(nonce);
        }
    }

    private bool RegisterDiscoveredNonceLocked(ulong nonce)
    {
        if (_reservedInbound.ContainsKey(nonce) || !_readyInbound.Add(nonce)) return false;
        InvalidateInboundCacheLocked();
        return true;
    }

    private async Task<CrossChainMessage> FetchOneAsync(ulong nonce, CancellationToken cancellationToken)
    {
        var raw = await RpcContractReader.InvokeReadAsync(
            _rpc, _routerHash, "getL1ToL2Message", new object[] { _chainId, nonce }, cancellationToken)
            .ConfigureAwait(false);
        var bytes = RpcContractReader.ParseStorageRecord(raw, $"getL1ToL2Message({_chainId},{nonce})");
        var message = DecodeMessage(bytes);
        if (message.SourceChainId != 0)
            throw new InvalidDataException($"L1→L2 message {nonce} has source chain {message.SourceChainId}");
        if (message.TargetChainId != _chainId)
            throw new InvalidDataException(
                $"L1→L2 message {nonce} targets chain {message.TargetChainId}, expected {_chainId}");
        if (message.MessageType != MessageType.Call)
            throw new InvalidDataException(
                $"L1→L2 message {nonce} has type {message.MessageType}, expected {MessageType.Call}");
        if (message.Nonce != nonce)
            throw new InvalidDataException($"L1→L2 queue nonce {nonce} returned message nonce {message.Nonce}");
        return message;
    }

    /// <summary>Decode through the canonical encoder/decoder used for message hashing.</summary>
    public static CrossChainMessage DecodeMessage(ReadOnlySpan<byte> bytes)
        => MessageHasher.DecodeMessage(bytes);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _eventScanner?.Dispose();
        if (_ownsRpc) _rpc.Dispose();
        if (_ownsFinalized) _finalized.Dispose();
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
