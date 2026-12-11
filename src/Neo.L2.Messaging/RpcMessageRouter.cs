using System;
using System.Collections.Concurrent;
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
public sealed class RpcMessageRouter : IMessageRouter, IFinalizedMessageProofSink, IDisposable
{
    private readonly JsonRpcClient _rpc;
    private readonly UInt160 _routerHash;
    private readonly uint _chainId;
    private readonly TimeSpan _cacheTtl;
    private readonly bool _ownsRpc;
    private readonly bool _ownsFinalized;
    private readonly RpcMessageRouterEventScanner? _eventScanner;
    private readonly L2Outbox _outbox = new();
    private readonly IL2KeyValueStore _finalized;
    private readonly ConcurrentDictionary<ulong, byte> _knownNonces = new();
    private readonly ConcurrentDictionary<ulong, CrossChainMessage> _reservedInbound = new();
    private readonly ConcurrentDictionary<ulong, UInt256> _consumedInbound = new();
    private readonly Lock _reservationGate = new();
    private readonly Lock _cacheGate = new();
    private readonly Lock _proofGate = new();
    private List<CrossChainMessage>? _cachedInbound;
    private DateTime _cacheUntilUtc = DateTime.MinValue;
    private bool _disposed;

    /// <summary>Construct a SharedBridge message router.</summary>
    /// <param name="rpc">L1 JSON-RPC client.</param>
    /// <param name="routerHash">Deployed <c>NeoHub.SharedBridge</c> hash.</param>
    /// <param name="chainId">L2 chain id this router serves.</param>
    /// <param name="knownInboundNonces">Explicit recovery seed; normal discovery uses <paramref name="eventScanner"/>.</param>
    /// <param name="finalized">Finalized-proof store; null selects an in-memory store for devnet/tests.</param>
    /// <param name="ownsFinalized">If true, dispose <paramref name="finalized"/> with this router.</param>
    /// <param name="cacheTtl">Inbound-cache TTL (default 5s).</param>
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
        _rpc = rpc;
        _routerHash = routerHash;
        _chainId = chainId;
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
        RpcMessageRouterEventScanner? scanner = null;
        IL2KeyValueStore? finalized = null;
        var ownsFinalized = false;
        try
        {
            var eventStore = new RocksDbKeyValueStore(eventPath);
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
            scanner?.Dispose();
            throw;
        }
    }

    /// <summary>Count of discovered inbound nonces that are not confirmed consumed.</summary>
    public int KnownInboundNonceCount
    {
        get
        {
            ThrowIfDisposed();
            return _knownNonces.Count;
        }
    }

    /// <summary>Count of inbound messages reserved for an unfinished batch.</summary>
    public int ReservedInboundNonceCount
    {
        get
        {
            ThrowIfDisposed();
            return _reservedInbound.Count;
        }
    }

    /// <summary>Count of inbound messages confirmed from durable batches in this process.</summary>
    public int ConsumedInboundNonceCount
    {
        get
        {
            ThrowIfDisposed();
            return _consumedInbound.Count;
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
        lock (_cacheGate)
        {
            _cachedInbound = null;
            _cacheUntilUtc = DateTime.MinValue;
        }
    }

    /// <inheritdoc />
    public ValueTask PublishAsync(
        FinalizedMessageProof proof,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(proof);
        proof.Validate(_chainId);
        lock (_proofGate)
        {
            var key = proof.Message.MessageHash.GetSpan();
            var existing = _finalized.Get(key);
            if (existing is null)
            {
                _finalized.Put(key, proof.Proof.Span);
            }
            else if (!existing.AsSpan().SequenceEqual(proof.Proof.Span))
            {
                throw new InvalidDataException(
                    "Finalized message proof conflicts with the immutable stored proof");
            }
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>Record a finalized message proof for later RPC retrieval.</summary>
    public void RecordFinalizedProof(UInt256 messageHash, ReadOnlyMemory<byte> proofBytes)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(messageHash);
        lock (_proofGate)
        {
            _finalized.Put(messageHash.GetSpan(), proofBytes.ToArray());
        }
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

        if (_eventScanner is not null)
        {
            await _eventScanner.ScanAsync(
                    nonce => { RegisterDiscoveredNonce(nonce); },
                    cancellationToken)
                .ConfigureAwait(false);
        }

        List<CrossChainMessage>? cached;
        lock (_cacheGate)
        {
            cached = _cachedInbound is not null && DateTime.UtcNow < _cacheUntilUtc
                ? new List<CrossChainMessage>(_cachedInbound)
                : null;
        }
        if (cached is null)
        {
            cached = await FetchInboundAsync(cancellationToken).ConfigureAwait(false);
            lock (_cacheGate)
            {
                _cachedInbound = cached;
                _cacheUntilUtc = DateTime.UtcNow + _cacheTtl;
            }
        }

        lock (_reservationGate)
        {
            var dequeued = new List<CrossChainMessage>(Math.Min(maxMessages, cached.Count));
            foreach (var message in cached.OrderBy(message => message.Nonce))
            {
                if (_consumedInbound.ContainsKey(message.Nonce)
                    || _reservedInbound.ContainsKey(message.Nonce))
                    continue;
                if (!_reservedInbound.TryAdd(message.Nonce, message))
                    throw new InvalidOperationException($"L1→L2 nonce {message.Nonce} changed during reservation");
                dequeued.Add(message);
                if (dequeued.Count == maxMessages) break;
            }
            return dequeued;
        }
    }

    /// <inheritdoc />
    public void ConfirmL1MessagesConsumed(IReadOnlyList<CrossChainMessage> messages)
    {
        ThrowIfDisposed();
        var snapshot = ValidateMessageIdentities(messages);
        lock (_reservationGate)
        {
            foreach (var message in snapshot)
            {
                if (_consumedInbound.TryGetValue(message.Nonce, out var consumedHash)
                    && !consumedHash.Equals(message.MessageHash))
                    throw new InvalidDataException($"L1→L2 nonce {message.Nonce} conflicts with its consumed hash");
                if (_reservedInbound.TryGetValue(message.Nonce, out var reserved)
                    && !reserved.Equals(message))
                    throw new InvalidDataException($"L1→L2 nonce {message.Nonce} differs from its reservation");
            }
            foreach (var message in snapshot)
            {
                _consumedInbound[message.Nonce] = message.MessageHash;
                _reservedInbound.TryRemove(message.Nonce, out _);
                _knownNonces.TryRemove(message.Nonce, out _);
            }
        }
        foreach (var message in snapshot)
            _eventScanner?.ForgetNonce(message.Nonce);
        InvalidateInboundCache();
    }

    /// <inheritdoc />
    public void ReleaseL1MessageReservations(IReadOnlyList<CrossChainMessage> messages)
    {
        ThrowIfDisposed();
        var snapshot = ValidateMessageIdentities(messages);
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
                if (!reserved.Equals(message))
                    throw new InvalidDataException($"L1→L2 nonce {message.Nonce} differs from its reservation");
                toRelease.Add(message.Nonce);
            }

            foreach (var nonce in toRelease)
            {
                if (!_reservedInbound.TryRemove(nonce, out _))
                    throw new InvalidOperationException($"L1→L2 nonce {nonce} disappeared during release");
                _knownNonces.TryAdd(nonce, 1);
            }
        }
        InvalidateInboundCache();
    }

    /// <inheritdoc />
    public ValueTask EnqueueOutboundAsync(IReadOnlyList<CrossChainMessage> messages, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(messages);
        foreach (var message in messages) _outbox.Add(message);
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
            return RegisterDiscoveredNonceLocked(nonce);
        }
    }

    private bool RegisterDiscoveredNonceLocked(ulong nonce)
    {
        if (_consumedInbound.ContainsKey(nonce)) return false;
        var added = _knownNonces.TryAdd(nonce, 1);
        if (added) InvalidateInboundCache();
        return added;
    }

    private async Task<List<CrossChainMessage>> FetchInboundAsync(CancellationToken cancellationToken)
    {
        var snapshot = _knownNonces.Keys
            .Where(nonce => !_consumedInbound.ContainsKey(nonce) && !_reservedInbound.ContainsKey(nonce))
            .ToArray();
        var fetchTasks = snapshot.Select(nonce => FetchOneAsync(nonce, cancellationToken)).ToArray();
        var results = await Task.WhenAll(fetchTasks).ConfigureAwait(false);
        return results.Where(result => result is not null).Cast<CrossChainMessage>().ToList();
    }

    private async Task<CrossChainMessage?> FetchOneAsync(ulong nonce, CancellationToken cancellationToken)
    {
        var raw = await RpcContractReader.InvokeReadAsync(
            _rpc, _routerHash, "getL1ToL2Message", new object[] { _chainId, nonce }, cancellationToken)
            .ConfigureAwait(false);
        var bytes = RpcContractReader.ParseByteArray(raw);
        if (bytes.Length == 0) return null;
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

    private CrossChainMessage[] ValidateMessageIdentities(IReadOnlyList<CrossChainMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var snapshot = messages.ToArray();
        var unique = new HashSet<ulong>();
        foreach (var message in snapshot)
        {
            ArgumentNullException.ThrowIfNull(message);
            if (message.SourceChainId != 0 || message.TargetChainId != _chainId
                || message.MessageType != MessageType.Call)
                throw new ArgumentException("message is not a SharedBridge L1→L2 call for this chain", nameof(messages));
            if (message.MessageHash is null || !MessageHasher.HashMessage(message).Equals(message.MessageHash))
                throw new InvalidDataException($"L1→L2 nonce {message.Nonce} has a non-canonical message hash");
            if (!unique.Add(message.Nonce))
                throw new ArgumentException($"duplicate L1→L2 nonce {message.Nonce}", nameof(messages));
        }
        return snapshot;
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
