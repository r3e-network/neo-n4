using System;
using System.Collections.Generic;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;

namespace Neo.L2.Bridge;

/// <summary>
/// Production <see cref="ISharedBridgeDepositSource"/>: durable event discovery plus
/// <c>GetDeposit</c> materialization into canonical L1→L2 deposit messages.
/// </summary>
public sealed class RpcSharedBridgeDepositSource : ISharedBridgeDepositSource, IDisposable
{
    private const int MaxConsumedCache = 100_000;
    private readonly JsonRpcClient _rpc;
    private readonly UInt160 _sharedBridgeHash;
    private readonly UInt160 _l2BridgeHash;
    private readonly RpcSharedBridgeDepositScanner _scanner;
    private readonly SortedDictionary<ulong, CrossChainMessage> _ready = new();
    private readonly Dictionary<ulong, CrossChainMessage> _reserved = new();
    private readonly HashSet<ulong> _consumed = new();
    private readonly Queue<ulong> _consumedOrder = new();
    private readonly Lock _gate = new();
    private readonly IL2KeyValueStore _store;
    private readonly bool _ownsRpc;
    private readonly bool _ownsStore;
    private int _disposed;

    /// <summary>Construct a deposit source for one L2 chain.</summary>
    public RpcSharedBridgeDepositSource(
        JsonRpcClient rpc,
        UInt160 sharedBridgeHash,
        uint chainId,
        UInt160 l2BridgeHash,
        IL2KeyValueStore store,
        uint startHeight,
        uint finalityDepth = 1,
        int maximumBlocksPerScan = 256,
        bool ownsRpc = false,
        bool ownsStore = false)
    {
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentNullException.ThrowIfNull(sharedBridgeHash);
        ArgumentNullException.ThrowIfNull(l2BridgeHash);
        ArgumentNullException.ThrowIfNull(store);
        if (sharedBridgeHash.Equals(UInt160.Zero))
            throw new ArgumentException("SharedBridge hash must be non-zero", nameof(sharedBridgeHash));
        if (l2BridgeHash.Equals(UInt160.Zero))
            throw new ArgumentException("L2 bridge hash must be non-zero", nameof(l2BridgeHash));
        if (chainId == 0)
            throw new ArgumentOutOfRangeException(nameof(chainId), "chain id must be non-zero");

        _rpc = rpc;
        _sharedBridgeHash = sharedBridgeHash;
        _l2BridgeHash = l2BridgeHash;
        _store = store;
        _ownsRpc = ownsRpc;
        _ownsStore = ownsStore;
        ChainId = chainId;
        _scanner = new RpcSharedBridgeDepositScanner(
            rpc,
            sharedBridgeHash,
            chainId,
            store,
            startHeight,
            finalityDepth,
            maximumBlocksPerScan);
    }

    /// <summary>
    /// Open a production deposit source whose durable event store lives under
    /// <see cref="NeoHubDeployReport.RelativeSharedBridgeDepositEventStoreDir"/> in a chain
    /// working directory. The source owns that RocksDB store.
    /// </summary>
    /// <remarks>
    /// Host composition for batcher / bridge plugins outside full
    /// <c>L2SettlementPlugin.WireProduction</c>. Prefer
    /// <c>L2SettlementPlugin.CreateDepositSourceFromChainDirectory</c> when settlement
    /// plugin config already has RPC endpoint, SharedBridge hash, and deploy height.
    /// Caller still owns <paramref name="rpc"/> unless <paramref name="ownsRpc"/> is true.
    /// </remarks>
    public static RpcSharedBridgeDepositSource OpenFromChainDirectory(
        string chainDirectory,
        JsonRpcClient rpc,
        UInt160 sharedBridgeHash,
        uint chainId,
        UInt160 l2BridgeHash,
        uint startHeight,
        uint finalityDepth = 1,
        int maximumBlocksPerScan = 256,
        bool ownsRpc = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chainDirectory);
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentNullException.ThrowIfNull(sharedBridgeHash);
        ArgumentNullException.ThrowIfNull(l2BridgeHash);
        if (startHeight == 0)
            throw new ArgumentOutOfRangeException(
                nameof(startHeight), "SharedBridge deployment height must be non-zero");

        var root = System.IO.Path.GetFullPath(chainDirectory);
        if (!System.IO.Directory.Exists(root))
            throw new System.IO.DirectoryNotFoundException(
                $"Chain directory not found: {root}. Run neo-stack init-l2 first.");

        NeoHubDeployReport.EnsureSettlementStoreDirectories(root);
        var absolute = System.IO.Path.Combine(
            root, NeoHubDeployReport.RelativeSharedBridgeDepositEventStoreDir);
        System.IO.Directory.CreateDirectory(absolute);
        var store = new RocksDbKeyValueStore(absolute);
        try
        {
            return new RpcSharedBridgeDepositSource(
                rpc,
                sharedBridgeHash,
                chainId,
                l2BridgeHash,
                store,
                startHeight,
                finalityDepth,
                maximumBlocksPerScan,
                ownsRpc,
                ownsStore: true);
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public uint ChainId { get; }

    /// <summary>
    /// Soft ready-queue depth (materialized, not yet reserved/drained). Offline ops surface
    /// without a capped peek; L1 scan remains a funded gate.
    /// </summary>
    public int ReadyCount
    {
        get
        {
            ThrowIfDisposed();
            lock (_gate) return _ready.Count;
        }
    }

    /// <summary>
    /// Soft reserved-queue depth (drained for seal, not yet confirmed). Offline batcher
    /// hand-off health without Neo.CLI.
    /// </summary>
    public int ReservedCount
    {
        get
        {
            ThrowIfDisposed();
            lock (_gate) return _reserved.Count;
        }
    }

    /// <summary>
    /// Soft consumed-nonce cache size on this source (not the bridge DepositProcessor cache).
    /// </summary>
    public int SoftConsumedCount
    {
        get
        {
            ThrowIfDisposed();
            lock (_gate) return _consumed.Count;
        }
    }

    /// <inheritdoc />
    public async ValueTask<int> ScanAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var discovered = new List<ulong>();
        var scanned = await _scanner.ScanAsync(discovered.Add, cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            foreach (var nonce in _scanner.LoadTrackedNonces())
            {
                if (!_ready.ContainsKey(nonce)
                    && !_reserved.ContainsKey(nonce)
                    && !_consumed.Contains(nonce))
                    discovered.Add(nonce);
            }
        }

        foreach (var nonce in discovered.Distinct().OrderBy(n => n))
            await MaterializeAsync(nonce, cancellationToken).ConfigureAwait(false);
        return scanned;
    }

    /// <inheritdoc />
    public IReadOnlyList<CrossChainMessage> Peek(int maxMessages)
    {
        ThrowIfDisposed();
        if (maxMessages < 0)
            throw new ArgumentOutOfRangeException(nameof(maxMessages));
        if (maxMessages == 0)
            return Array.Empty<CrossChainMessage>();

        lock (_gate)
        {
            if (_ready.Count == 0) return Array.Empty<CrossChainMessage>();
            var count = Math.Min(maxMessages, _ready.Count);
            var result = new CrossChainMessage[count];
            var i = 0;
            foreach (var pair in _ready)
            {
                if (i == count) break;
                result[i++] = pair.Value;
            }
            return result;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<CrossChainMessage> Drain(int maxMessages)
    {
        ThrowIfDisposed();
        if (maxMessages < 0)
            throw new ArgumentOutOfRangeException(nameof(maxMessages));
        if (maxMessages == 0)
            return Array.Empty<CrossChainMessage>();

        lock (_gate)
        {
            if (_ready.Count == 0) return Array.Empty<CrossChainMessage>();
            var count = Math.Min(maxMessages, _ready.Count);
            var result = new CrossChainMessage[count];
            var nonces = new ulong[count];
            var i = 0;
            foreach (var pair in _ready)
            {
                if (i == count) break;
                nonces[i] = pair.Key;
                result[i] = pair.Value;
                i++;
            }
            for (var j = 0; j < count; j++)
            {
                var nonce = nonces[j];
                _ready.Remove(nonce);
                _reserved[nonce] = result[j];
            }
            return result;
        }
    }

    /// <inheritdoc />
    public void ConfirmConsumed(ulong nonce)
    {
        ThrowIfDisposed();
        _scanner.ForgetNonce(nonce);
        lock (_gate)
        {
            _ready.Remove(nonce);
            _reserved.Remove(nonce);
            if (_consumed.Add(nonce))
            {
                _consumedOrder.Enqueue(nonce);
                while (_consumed.Count > MaxConsumedCache && _consumedOrder.TryDequeue(out var evicted))
                    _consumed.Remove(evicted);
            }
        }
    }

    /// <inheritdoc />
    public void ReleaseReservations(IEnumerable<ulong> nonces)
    {
        ArgumentNullException.ThrowIfNull(nonces);
        ThrowIfDisposed();
        lock (_gate)
        {
            foreach (var nonce in nonces)
            {
                if (_consumed.Contains(nonce))
                    continue;
                if (_reserved.Remove(nonce, out var message))
                    _ready[nonce] = message;
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _scanner.Dispose();
        if (_ownsRpc) _rpc.Dispose();
        if (_ownsStore) _store.Dispose();
    }

    private async ValueTask MaterializeAsync(ulong nonce, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_consumed.Contains(nonce)
                || _ready.ContainsKey(nonce)
                || _reserved.ContainsKey(nonce))
                return;
        }

        var raw = await RpcContractReader.InvokeReadAsync(
            _rpc,
            _sharedBridgeHash,
            "getDeposit",
            new object[] { ChainId, nonce },
            cancellationToken).ConfigureAwait(false);
        var bytes = RpcContractReader.ParseByteArray(raw);
        if (bytes.Length == 0)
            throw new InvalidDataException(
                $"SharedBridge getDeposit({ChainId},{nonce}) returned empty bytes after DepositEnqueued");

        var record = SharedBridgeDepositRecord.Decode(bytes);
        if (record.Nonce != nonce)
            throw new InvalidDataException(
                $"SharedBridge getDeposit({ChainId},{nonce}) returned record nonce {record.Nonce}");

        var message = record.ToCrossChainMessage(ChainId, _l2BridgeHash);
        lock (_gate)
        {
            if (_consumed.Contains(nonce) || _reserved.ContainsKey(nonce))
                return;
            _ready[nonce] = message;
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }
}
