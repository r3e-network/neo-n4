using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Neo.Cryptography;
using Neo.L2.Batch;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;

namespace Neo.L2.ForcedInclusion;

/// <summary>
/// Production <see cref="IForcedInclusionSource"/> backed by a real Neo L1 RPC
/// endpoint. Discovers finalized enqueue events through an optional durable scanner,
/// polls <c>NeoHub.RollupHub</c>'s <c>[Safe]</c> read methods for each requested
/// nonce, and returns unconsumed entries in queue-nonce order to the L2 batcher.
/// </summary>
/// <remarks>
/// See doc.md §8.3 and §15.4.
/// <para>
/// Production wiring supplies <see cref="RpcForcedInclusionEventScanner"/> so finalized
/// <c>ForcedTransactionEnqueued</c> notifications and their cursor survive restarts. The
/// <c>knownNonces</c> seed and <see cref="RegisterNonce"/> remain available
/// for migrations and controlled recovery.
/// </para>
/// <para>Before forgetting a tracked nonce, consumption reads verify the L1 consumed bit
/// and require the queue head to have advanced beyond that nonce.</para>
/// </remarks>
public sealed class RpcForcedInclusionSource : IRevertibleForcedInclusionSource, IDisposable
{
    private readonly JsonRpcClient _rpc;
    private readonly UInt160 _registryHash;
    private readonly TimeSpan _cacheTtl;
    private readonly bool _ownsRpc;
    private readonly RpcForcedInclusionEventScanner? _eventScanner;
    private readonly SortedDictionary<ulong, UInt256?> _knownNonces = [];
    private readonly Lock _cacheGate = new();
    private long _rollbackGeneration;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private ForcedInclusionEntry[]? _cachedDrain;
    private bool _cacheComplete;
    private long _cacheStarted;
    private long _cacheGeneration;
    // Cache arrays are replaced, never edited. Materialize only the requested
    // prefix after releasing the cache lock, and only for external readers.
    private readonly record struct QueueSnapshot(ForcedInclusionEntry[] Entries, int Count, long Generation)
    {
        internal ForcedInclusionEntry[] CopyEntries(CancellationToken cancellationToken)
        {
            if (Count == 0) return [];
            var copy = new ForcedInclusionEntry[Count];
            for (var i = 0; i < Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                copy[i] = Entries[i].Snapshot();
            }
            return copy;
        }
    }
    private int _disposedFlag;

    /// <inheritdoc />
    public uint ChainId { get; }

    /// <summary>
    /// Construct.
    /// </summary>
    /// <param name="rpc">L1 JSON-RPC client.</param>
    /// <param name="registryHash">Deployed <c>NeoHub.RollupHub</c> hash.</param>
    /// <param name="chainId">L2 chain id this source serves.</param>
    /// <param name="knownNonces">Optional migration/recovery seed; production discovery comes from <paramref name="eventScanner"/>.</param>
    /// <param name="cacheTtl">Drain-cache TTL (default 5s — short enough for live state, long enough that a batcher per-block call doesn't fan out per-known-nonce every time).</param>
    /// <param name="ownsRpc">If true, <see cref="Dispose"/> disposes the rpc client.</param>
    /// <param name="eventScanner">Optional durable finalized-event scanner; production supplies one.</param>
    public RpcForcedInclusionSource(
        JsonRpcClient rpc,
        UInt160 registryHash,
        uint chainId,
        IEnumerable<ulong> knownNonces,
        TimeSpan? cacheTtl = null,
        bool ownsRpc = false,
        RpcForcedInclusionEventScanner? eventScanner = null)
    {
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentNullException.ThrowIfNull(registryHash);
        ArgumentNullException.ThrowIfNull(knownNonces);
        if (registryHash.Equals(UInt160.Zero))
            throw new ArgumentException("registryHash must not be zero", nameof(registryHash));
        ChainIdValidator.ValidateL2(chainId);
        if (cacheTtl < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(cacheTtl), "Cache lifetime must be non-negative");
        if (eventScanner is not null && !eventScanner.Matches(registryHash, chainId))
            throw new ArgumentException("Forced-inclusion scanner chain or contract differs from the queue", nameof(eventScanner));
        _rpc = rpc;
        _registryHash = new UInt160(registryHash.GetSpan());
        ChainId = chainId;
        _cacheTtl = cacheTtl ?? TimeSpan.FromSeconds(5);
        _ownsRpc = ownsRpc;
        _eventScanner = eventScanner;
        foreach (var nonce in knownNonces) RegisterNonce(nonce);
        if (_eventScanner is not null)
        {
            foreach (var (nonce, expected) in _eventScanner.LoadTrackedEntries())
                _knownNonces[nonce] = expected;
        }
    }

    /// <summary>
    /// Open a production forced-inclusion source whose durable event store lives under
    /// <see cref="NeoHubDeployReport.RelativeForcedInclusionEventStoreDir"/> in a chain
    /// working directory. Owns the RocksDB store (via the event scanner) and optionally the RPC client.
    /// </summary>
    public static RpcForcedInclusionSource OpenFromChainDirectory(
        string chainDirectory,
        JsonRpcClient rpc,
        UInt160 forcedInclusionHash,
        uint chainId,
        uint startHeight,
        uint finalityDepth = 1,
        int maximumBlocksPerScan = 256,
        bool ownsRpc = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chainDirectory);
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentNullException.ThrowIfNull(forcedInclusionHash);
        if (startHeight == 0)
            throw new ArgumentOutOfRangeException(
                nameof(startHeight), "ForcedInclusion deployment height must be non-zero");

        var root = System.IO.Path.GetFullPath(chainDirectory);
        if (!System.IO.Directory.Exists(root))
            throw new System.IO.DirectoryNotFoundException(
                $"Chain directory not found: {root}. Run neo-stack init-l2 first.");

        NeoHubDeployReport.EnsureSettlementStoreDirectories(root);
        var absolute = System.IO.Path.Combine(
            root, NeoHubDeployReport.RelativeForcedInclusionEventStoreDir);
        System.IO.Directory.CreateDirectory(absolute);
        var store = new RocksDbKeyValueStore(absolute);
        RpcForcedInclusionEventScanner? scanner = null;
        try
        {
            scanner = new RpcForcedInclusionEventScanner(
                rpc,
                forcedInclusionHash,
                chainId,
                store,
                startHeight,
                finalityDepth,
                maximumBlocksPerScan,
                ownsStore: true);
            return new RpcForcedInclusionSource(
                rpc,
                forcedInclusionHash,
                chainId,
                Array.Empty<ulong>(),
                ownsRpc: ownsRpc,
                eventScanner: scanner);
        }
        catch
        {
            scanner?.Dispose();
            store.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Count of forced-inclusion nonces known to this source (scanner + operator seed).
    /// Offline ops surface without an L1 drain; durable settlement tracking remains separate.
    /// </summary>
    public int KnownNonceCount
    {
        get
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposedFlag) != 0, this);
            lock (_cacheGate) return _knownNonces.Count;
        }
    }

    /// <summary>
    /// Add a newly-discovered forced-tx nonce. Operators wire this to an L1
    /// <c>ForcedTransactionEnqueued</c> event subscription so the next
    /// <see cref="DrainAsync"/> picks it up.
    /// </summary>
    public bool RegisterNonce(ulong nonce)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposedFlag) != 0, this);
        lock (_cacheGate)
        {
            _eventScanner?.TrackNonce(nonce);
            return RegisterDiscoveredNonce(nonce);
        }
    }

    /// <inheritdoc />
    public void RestoreRevertedTransactions(uint chainId, IReadOnlyList<(ulong Nonce, UInt256 TxHash)> transactions)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposedFlag) != 0, this);
        ArgumentNullException.ThrowIfNull(transactions);
        if (chainId != ChainId) throw new ArgumentException("Forced-inclusion chain mismatch", nameof(chainId));
        var captured = ForcedQueueChanges.Capture(transactions, static item => item);
        if (captured.Count == 0) return;
        lock (_cacheGate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposedFlag) != 0, this);
            foreach (var (nonce, hash) in captured)
            {
                if (_knownNonces.TryGetValue(nonce, out var existing) && existing is not null && existing != hash)
                    throw new InvalidDataException($"Conflicting forced-inclusion identity for nonce {nonce}");
            }
            _eventScanner?.RestoreNonces(captured);
            _rollbackGeneration++;
            InvalidateCache();
            foreach (var (nonce, hash) in captured) _knownNonces[nonce] = hash;
        }
    }

    /// <summary>Force a fresh L1 fanout on the next <see cref="DrainAsync"/>.</summary>
    public void InvalidateCache()
    {
        lock (_cacheGate)
        {
            _cacheGeneration++;
            _cachedDrain = null;
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ForcedInclusionEntry>> DrainAsync(int max, CancellationToken cancellationToken = default)
        => (await DrainSnapshotAsync(max, cancellationToken).ConfigureAwait(false)).CopyEntries(cancellationToken);

    private enum ReadPurpose { Discovery, Batch, Overdue }
    private readonly record struct PrefixRead(
        QueueSnapshot Snapshot, List<ulong>? Consumed, bool Complete, ulong? Missing = null);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ForcedInclusionEntry>> DrainForBatchAsync(
        int max, CancellationToken cancellationToken = default)
        => (await DrainSnapshotAsync(max, cancellationToken, ReadPurpose.Batch).ConfigureAwait(false))
            .CopyEntries(cancellationToken);

    private async ValueTask<QueueSnapshot> DrainSnapshotAsync(
        int max, CancellationToken cancellationToken, ReadPurpose purpose = ReadPurpose.Discovery)
    {
        var forBatch = purpose == ReadPurpose.Batch;
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposedFlag) != 0, this);
        if (max < 0) throw new ArgumentOutOfRangeException(nameof(max), "max must be non-negative");
        cancellationToken.ThrowIfCancellationRequested();
        if (max == 0) return new([], 0, 0);

        if (_eventScanner is not null)
            await _eventScanner.ScanAsync(
                    nonce => RegisterDiscoveredNonce(nonce), cancellationToken)
                .ConfigureAwait(false);

        if (!forBatch)
        {
            lock (_cacheGate)
                if (TryReadCache(max, out var cached)) return cached;
        }

        await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var retriedAdvance = false;
            for (var attempt = 0; attempt < 8; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var candidate = await ReadCandidateAsync(max, cancellationToken).ConfigureAwait(false);
                if (candidate is not { } read) continue;
                var snapshot = read.Snapshot;
                if (read.Missing is ulong missing)
                {
                    lock (_cacheGate)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposedFlag) != 0, this);
                        if (snapshot.Generation != _cacheGeneration) continue;
                        InvalidateCache();
                        // Sparse migration seeds may point to absent entries.
                        // Never let their partial result satisfy a later batch or
                        // status query, or commit consumption from a disputed page.
                        if (purpose == ReadPurpose.Discovery && read.Consumed is { Count: 0 }) return snapshot;
                        throw new InvalidDataException($"Tracked forced-inclusion nonce {missing} is missing from L1");
                    }
                }
                // A fresh read may report every registered nonce consumed. Check
                // that the head actually passed them before dropping any record.
                ulong? head = null;
                if ((forBatch && snapshot.Count != 0) || read.Consumed is { Count: > 0 })
                    head = await RpcContractReader.ReadForcedHeadAsync(
                        _rpc, _registryHash, ChainId, cancellationToken).ConfigureAwait(false);

                lock (_cacheGate)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposedFlag) != 0, this);
                    if (snapshot.Generation != _cacheGeneration) continue;
                    if (head is ulong current && !ValidatePrefix(read, current, forBatch, retriedAdvance))
                    {
                        retriedAdvance = true;
                        continue;
                    }
                    if (read.Consumed is null) return snapshot;
                    return PublishPrefix(read, read.Consumed);
                }
            }
            throw new InvalidOperationException("Forced-inclusion queue changed repeatedly during read");
        }
        finally
        {
            try { _refreshGate.Release(); }
            catch (ObjectDisposedException) { }
        }
    }

    private async ValueTask<PrefixRead?> ReadCandidateAsync(int max, CancellationToken cancellationToken)
    {
        long generation;
        int remaining;
        IEnumerator<ulong> cursor;
        lock (_cacheGate)
        {
            if (TryReadCache(max, out var cached)) return new PrefixRead(cached, null, false);
            remaining = _knownNonces.Count;
            generation = _cacheGeneration;
            if (remaining == 0) return new PrefixRead(new([], 0, generation), null, true);
            cursor = _knownNonces.Keys.GetEnumerator();
        }
        using (cursor)
            return await ReadPrefixAsync(cursor, remaining, max, generation, cancellationToken).ConfigureAwait(false);
    }

    // Called under _cacheGate. Retry a stale prefix once when another batch
    // finalizes within its TTL. A gap or inconsistent consumption fails closed.
    private bool ValidatePrefix(PrefixRead read, ulong head, bool forBatch, bool retriedAdvance)
    {
        var snapshot = read.Snapshot;
        if (read.Consumed is { Count: > 0 } consumed && consumed[^1] >= head)
        {
            InvalidateCache();
            throw new InvalidDataException(
                $"Forced-inclusion nonce {consumed[^1]} is marked consumed at or beyond L1 head {head}");
        }
        if (snapshot.Count == 0) return true;
        var first = snapshot.Entries[0].Nonce;
        // Discovery can start after the head when the operator supplied a sparse
        // seed. A pending entry below the head contradicts the consumption read.
        if (!forBatch && first >= head) return true;
        if (first != head)
        {
            InvalidateCache();
            if (first < head && !retriedAdvance) return false;
            throw new InvalidDataException(
                $"Forced-inclusion queue for chain {ChainId} starts at {first}, but L1 expects {head}");
        }
        for (var i = 1; i < snapshot.Count; i++)
        {
            var previous = snapshot.Entries[i - 1].Nonce;
            if (previous != ulong.MaxValue && snapshot.Entries[i].Nonce == previous + 1) continue;
            InvalidateCache();
            throw new InvalidDataException($"Forced-inclusion queue for chain {ChainId} has a gap after {previous}");
        }
        return true;
    }

    private QueueSnapshot PublishPrefix(PrefixRead read, List<ulong> consumed)
    {
        if (consumed.Count != 0)
        {
            InvalidateCache();
            _eventScanner?.ForgetNonces(consumed, _knownNonces);
            foreach (var nonce in consumed) _knownNonces.Remove(nonce);
        }
        _cachedDrain = read.Snapshot.Entries;
        _cacheComplete = read.Complete;
        _cacheStarted = Stopwatch.GetTimestamp();
        return read.Snapshot with { Generation = _cacheGeneration };
    }

    private bool TryReadCache(int maximum, out QueueSnapshot snapshot)
    {
        if (_cachedDrain is not null && (_cacheComplete || _cachedDrain.Length >= maximum)
            && Stopwatch.GetElapsedTime(_cacheStarted) < _cacheTtl)
        {
            snapshot = new(_cachedDrain, Math.Min(maximum, _cachedDrain.Length), _cacheGeneration);
            return true;
        }
        snapshot = default;
        return false;
    }

    // Every mutation of the nonce map outside this refresh invalidates the
    // generation under _cacheGate. Only advance the ordered cursor while holding
    // that lock. No lock is held across an RPC request.
    private async ValueTask<PrefixRead?> ReadPrefixAsync(
        IEnumerator<ulong> cursor, int remaining, int maximum, long generation, CancellationToken cancellationToken)
    {
        var pending = new List<ForcedInclusionEntry>();
        var consumed = new List<ulong>();
        ulong? missing = null;
        var options = new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken };
        while (remaining > 0 && pending.Count < maximum)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var size = Math.Min(Math.Min(remaining, maximum - pending.Count), ForcedQueueBinding.MaxEntriesPerBatch);
            var page = new ulong[size];
            lock (_cacheGate)
            {
                if (generation != _cacheGeneration) return null;
                for (var i = 0; i < size; i++)
                {
                    if (!cursor.MoveNext()) throw new InvalidOperationException("Forced queue changed during a drain");
                    page[i] = cursor.Current;
                }
            }
            remaining -= size;
            var results = new (bool Consumed, ForcedInclusionEntry? Entry)[size];
            await Parallel.ForEachAsync(Enumerable.Range(0, size), options, async (index, token) =>
            {
                results[index] = await FetchEntryAsync(page[index], token).ConfigureAwait(false);
            }).ConfigureAwait(false);

            lock (_cacheGate)
            {
                if (generation != _cacheGeneration) return null;
                for (var i = 0; i < size; i++)
                {
                    var nonce = page[i];
                    var result = results[i];
                    if (result.Consumed)
                    {
                        consumed.Add(nonce);
                        continue;
                    }
                    var expected = _knownNonces[nonce];
                    if (expected is not null && expected != result.Entry?.TxHash)
                        throw new InvalidDataException($"Recovered forced transaction missing or changed at nonce {nonce}");
                    if (result.Entry is not null) pending.Add(result.Entry);
                    else missing ??= nonce;
                }
            }
        }

        return new PrefixRead(new(pending.ToArray(), pending.Count, generation), consumed, remaining == 0, missing);
    }

    /// <inheritdoc />
    public ValueTask AcknowledgeFinalizedAsync(
        IReadOnlyList<ForcedInclusionConsumptionProof> proofs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proofs);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposedFlag) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        // The finalizer has already performed the read-back. A new drain must
        // observe L1 again before dropping records from the durable scanner.
        InvalidateCache();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public async ValueTask ConfirmConsumedAsync(
        ulong nonce,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposedFlag) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        long generation;
        lock (_cacheGate) generation = _rollbackGeneration;
        var consumed = await RpcContractReader.InvokeReadAsync(
            _rpc,
            _registryHash,
            "isConsumed",
            new object[] { ChainId, nonce },
            cancellationToken).ConfigureAwait(false);
        if (!RpcContractReader.ParseBoolean(consumed))
            throw new InvalidOperationException(
                $"forced-inclusion nonce {nonce} is not confirmed consumed on L1");
        lock (_cacheGate) CheckConfirmation(generation, cancellationToken);
        var head = await RpcContractReader.ReadForcedHeadAsync(
            _rpc, _registryHash, ChainId, cancellationToken).ConfigureAwait(false);
        lock (_cacheGate)
        {
            CheckConfirmation(generation, cancellationToken);
            if (nonce >= head)
                throw new InvalidDataException(
                    $"Forced-inclusion nonce {nonce} is marked consumed at or beyond L1 head {head}");
            _eventScanner?.ForgetNonces([nonce], _knownNonces);
            _knownNonces.Remove(nonce);
            InvalidateCache();
        }
    }

    private void CheckConfirmation(long generation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposedFlag) != 0, this);
        if (generation != _rollbackGeneration)
            throw new InvalidOperationException("Settlement rolled back during forced-inclusion confirmation");
    }

    /// <inheritdoc />
    public async ValueTask<bool> HasOverdueEntryAsync(uint nowUnixSeconds, CancellationToken cancellationToken = default)
    {
        var pending = await DrainSnapshotAsync(int.MaxValue, cancellationToken, ReadPurpose.Overdue).ConfigureAwait(false);
        // Overdue iff nowUnixSeconds >= DeadlineUnixSeconds (i.e. deadline <= now), matching
        // InMemoryForcedInclusionSource.HasOverdueEntryAsync, CensorshipDetector's continue-only-
        // when-now-<-deadline loop, and the on-chain ReportCensorship boundary. Using strict <
        // here would let the RPC path skip the detect pass at the exact deadline second that the
        // in-memory and on-chain paths already act on.
        return HasOverdueEntry(pending.Entries, nowUnixSeconds);
    }

    private static bool HasOverdueEntry(ForcedInclusionEntry[] entries, uint nowUnixSeconds)
    {
        foreach (var entry in entries)
            if (entry.DeadlineUnixSeconds <= nowUnixSeconds) return true;
        return false;
    }

    /// <summary>
    /// Soft overdue check against the last successful drain cache only — no L1 scan or RPC.
    /// A negative result covers only the cached prefix and can also mean the cache is empty
    /// or expired. For offline LocalHost operator status,
    /// use <see cref="HasOverdueEntryAsync"/> when a live L1 poll is intended.
    /// </summary>
    public bool HasOverdueCachedEntry(uint nowUnixSeconds)
    {
        lock (_cacheGate)
        {
            if (_cachedDrain is null)
                return false;
            // Zero TTL means Drain always re-fetches, but keep the last snapshot for soft
            // status until InvalidateCache. Positive TTL respects the drain cache window.
            if (_cacheTtl > TimeSpan.Zero && Stopwatch.GetElapsedTime(_cacheStarted) >= _cacheTtl)
                return false;
            return HasOverdueEntry(_cachedDrain, nowUnixSeconds);
        }
    }

    private async Task<(bool Consumed, ForcedInclusionEntry? Entry)> FetchEntryAsync(ulong nonce, CancellationToken ct)
    {
        var consumedTask = RpcContractReader.InvokeReadAsync(
            _rpc, _registryHash, "isConsumed", new object[] { ChainId, nonce }, ct).AsTask();
        Neo.Json.JToken? entryResult;
        try
        {
            entryResult = await RpcContractReader.InvokeReadAsync(
                _rpc, _registryHash, "getForcedInclusion", new object[] { ChainId, nonce }, ct)
                .ConfigureAwait(false);
        }
        catch (RpcContractReadException exception) when (exception.IsMissingMethod)
        {
            // Compatibility is limited to the exact legacy missing-method fault. Any contract
            // execution failure must remain fatal rather than being hidden by a second ABI read.
            await consumedTask.ConfigureAwait(false);
            entryResult = await RpcContractReader.InvokeReadAsync(
                _rpc, _registryHash, "getEntry", new object[] { ChainId, nonce }, ct)
                .ConfigureAwait(false);
        }
        catch
        {
            _ = consumedTask.ContinueWith(
                static t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
        await consumedTask.ConfigureAwait(false);

        if (RpcContractReader.ParseBoolean(consumedTask.Result)) return (true, null);
        var entryBytes = RpcContractReader.ParseByteArray(entryResult);
        return (false, entryBytes.Length == 0 ? null : DecodeEntry(nonce, entryBytes));
    }

    /// <summary>
    /// Decode the canonical contract encoding (matches <c>RollupHub.EncodeForcedEntry</c>):
    /// <c>[20B sender][32B txHash][4B txLen LE][txBytes][4B deadline LE]</c>.
    /// </summary>
    public static ForcedInclusionEntry DecodeEntry(ulong nonce, ReadOnlySpan<byte> bytes)
    {
        const int FixedHeader = 20 + 32 + 4;
        const int FixedTrailer = 4;
        if (bytes.Length < FixedHeader + FixedTrailer)
            throw new InvalidDataException($"forced-tx entry too short ({bytes.Length} < {FixedHeader + FixedTrailer})");
        var sender = new UInt160(bytes.Slice(0, 20));
        var txHash = new UInt256(bytes.Slice(20, 32));
        var txLen = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(52, 4));
        if (txLen <= 0)
            throw new InvalidDataException($"forced-tx entry txLen {txLen} must be positive");
        if (txLen > TransactionHasher.MaxSerializedTransactionBytes)
        {
            throw new InvalidDataException(
                $"forced-tx entry txLen {txLen} exceeds the {TransactionHasher.MaxSerializedTransactionBytes}-byte Neo transaction limit");
        }
        if (bytes.Length != FixedHeader + txLen + FixedTrailer)
            throw new InvalidDataException(
                $"forced-tx entry size {bytes.Length} != expected {FixedHeader + txLen + FixedTrailer} for txLen={txLen}");
        var tx = bytes.Slice(56, txLen).ToArray();
        // The queue's txHash is the canonical transaction id (TransactionHasher): the same value
        // BatchBuilder re-derives when the drained entry enters a batch and the SP1 guest folds
        // into the commitment txRoot.
        UInt256 encodedTxHash;
        try
        {
            encodedTxHash = TransactionHasher.Hash(tx);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException(
                $"forced-tx entry nonce {nonce} contains invalid serialized transaction bytes: {ex.Message}", ex);
        }
        if (!encodedTxHash.Equals(txHash))
            throw new InvalidDataException(
                $"forced-tx entry nonce {nonce} txHash does not match the canonical transaction id of encodedTx");
        var deadline = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(56 + txLen, 4));
        return new ForcedInclusionEntry
        {
            Nonce = nonce,
            Sender = sender,
            TxHash = txHash,
            SerializedTx = tx,
            DeadlineUnixSeconds = deadline,
        };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposedFlag, 1) != 0) return;
        _eventScanner?.Dispose();
        _refreshGate.Dispose();
        if (_ownsRpc) _rpc.Dispose();
    }

    private bool RegisterDiscoveredNonce(ulong nonce)
    {
        lock (_cacheGate)
        {
            if (!_knownNonces.TryAdd(nonce, null)) return false;
            InvalidateCache();
            return true;
        }
    }
}
