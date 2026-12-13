using System;
using System.Collections.Generic;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;

namespace Neo.L2.Bridge;

/// <summary>
/// Production <see cref="ISharedBridgeDepositSource"/>: durable event discovery plus
/// <c>GetDeposit</c> materialization into canonical L1→L2 deposit messages.
/// </summary>
/// <remarks>See doc.md §10.1, §11 and §15.2.</remarks>
public sealed class RpcSharedBridgeDepositSource : IIndexedDepositSource, IRevertibleL1MessageSource, IDisposable
{
    private readonly JsonRpcClient _rpc;
    private readonly UInt160 _sharedBridgeHash;
    private readonly UInt160 _l2BridgeHash;
    private readonly RpcSharedBridgeDepositScanner _scanner;
    private readonly SharedBridgeDepositQueue _queue;
    private readonly IL2KeyValueStore _store;
    private readonly bool _ownsRpc;
    private readonly bool _ownsStore;
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private bool _indexLoaded;
    private long? _indexRevision;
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
        _sharedBridgeHash = new UInt160(sharedBridgeHash.GetSpan());
        _l2BridgeHash = new UInt160(l2BridgeHash.GetSpan());
        _store = store;
        _ownsRpc = ownsRpc;
        _ownsStore = ownsStore;
        ChainId = chainId;
        _scanner = new RpcSharedBridgeDepositScanner(
            rpc,
            _sharedBridgeHash,
            chainId,
            store,
            startHeight,
            finalityDepth,
            maximumBlocksPerScan);
        _queue = new SharedBridgeDepositQueue(chainId, _l2BridgeHash, _scanner);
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
            return _queue.ReadyCount;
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
            return _queue.ReservedCount;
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
            return _queue.ConsumedCount;
        }
    }

    /// <inheritdoc />
    public async ValueTask<int> ScanAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _scanGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Explicit scans also pick up entries persisted by a separate scanner.
            var scanned = await DiscoverAsync(refreshIndex: true, cancellationToken).ConfigureAwait(false);
            await ReadMissingAsync(int.MaxValue, processor: null, cancellationToken).ConfigureAwait(false);
            return scanned;
        }
        finally
        {
            _scanGate.Release();
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<CrossChainMessage>> ScanAndDrainAsync(
        int maxMessages, CancellationToken cancellationToken = default)
        => ScanSelectionAsync(maxMessages, processor: null, cancellationToken);

    ValueTask<IReadOnlyList<CrossChainMessage>> IIndexedDepositSource.ScanAndPeekUnprocessedAsync(
        DepositProcessor processor, int maxMessages, CancellationToken cancellationToken)
        => ScanSelectionAsync(maxMessages, processor, cancellationToken);

    private async ValueTask<IReadOnlyList<CrossChainMessage>> ScanSelectionAsync(
        int maxMessages, DepositProcessor? processor, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(maxMessages);
        cancellationToken.ThrowIfCancellationRequested();
        if (maxMessages == 0) return [];
        await _scanGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await DiscoverAsync(refreshIndex: processor is not null, cancellationToken).ConfigureAwait(false);
            for (var attempt = 0; attempt < 8; attempt++)
            {
                await ReadMissingAsync(maxMessages, processor, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfDisposed();
                var ready = _queue.TryReadPrefix(maxMessages, processor);
                if (ready is not null) return ready;
            }
            throw new InvalidOperationException("Deposit queue changed repeatedly during selection");
        }
        finally
        {
            _scanGate.Release();
        }
    }

    private async ValueTask<int> DiscoverAsync(bool refreshIndex, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        // Record the revision before loading. Writes during the read invalidate it
        // on the next refresh. Backends without revisions always refresh on demand.
        var revision = _scanner.TrackedNonceRevision;
        if (!_indexLoaded || (refreshIndex && (revision is null || revision != _indexRevision)))
        {
            foreach (var nonce in _scanner.LoadTrackedNonces())
            {
                cancellationToken.ThrowIfCancellationRequested();
                _queue.Discover(nonce);
            }
            _indexRevision = revision;
            _indexLoaded = true;
        }
        return await _scanner.ScanAsync(_queue.Discover, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask ReadMissingAsync(
        int maxMessages, DepositProcessor? processor, CancellationToken cancellationToken)
    {
        foreach (var nonce in _queue.PendingReads(maxMessages, processor))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await MaterializeAsync(nonce, cancellationToken).ConfigureAwait(false);
        }
    }

    IReadOnlyList<CrossChainMessage> IIndexedDepositSource.PeekUnprocessed(DepositProcessor processor, int maxMessages)
    {
        ThrowIfDisposed();
        return _queue.Read(maxMessages, reserve: false, processor);
    }

    /// <inheritdoc />
    public IReadOnlyList<CrossChainMessage> Peek(int maxMessages)
    {
        ThrowIfDisposed();
        return _queue.Read(maxMessages, reserve: false);
    }

    /// <inheritdoc />
    public IReadOnlyList<CrossChainMessage> Drain(int maxMessages)
    {
        ThrowIfDisposed();
        return _queue.Read(maxMessages, reserve: true);
    }

    /// <inheritdoc />
    public void ConfirmConsumed(ulong nonce)
    {
        ThrowIfDisposed();
        _queue.Confirm(nonce);
    }

    /// <inheritdoc />
    public void ReleaseReservations(IEnumerable<ulong> nonces)
    {
        ThrowIfDisposed();
        _queue.Release(nonces);
    }

    void IRevertibleL1MessageSource.RestoreRevertedMessages(uint chainId, IReadOnlyList<CrossChainMessage> messages)
    {
        ThrowIfDisposed();
        _queue.Restore(chainId, messages);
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
        var raw = await RpcContractReader.InvokeReadAsync(
            _rpc,
            _sharedBridgeHash,
            "getDeposit",
            new object[] { ChainId, nonce },
            cancellationToken).ConfigureAwait(false);
        var bytes = RpcContractReader.ParseStorageRecord(raw, $"getDeposit({ChainId},{nonce})");
        var record = SharedBridgeDepositRecord.Decode(bytes);
        if (record.Nonce != nonce)
            throw new InvalidDataException(
                $"SharedBridge getDeposit({ChainId},{nonce}) returned record nonce {record.Nonce}");

        var message = record.ToCrossChainMessage(ChainId, _l2BridgeHash);
        _queue.TryEnqueue(message);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }
}
