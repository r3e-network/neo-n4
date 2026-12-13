using RocksDbSharp;
using System.IO.Compression;
using System;
using System.Text;

namespace Neo.L2.Persistence;

/// <summary>
/// RocksDB-backed <see cref="IL2KeyValueStore"/>. Production default for durable L2-side
/// persistence (RPC stores, DA blobs, forced-inclusion queues). Survives node restarts;
/// supports multi-GB state.
/// </summary>
/// <remarks>
/// See doc.md §7.3 and §8. Dispose rejects new operations. Scans that have already
/// started retain their snapshot until exhausted or disposed. Release all enumerators
/// before reopening the same directory.
/// <para>
/// Construction opens (or creates if absent) a column-family-free RocksDB database at
/// the configured path. The library handles concurrent reads + writes; this wrapper
/// serializes conditional writes so <see cref="IL2KeyValueStore.TryPut"/>
/// <see cref="IL2KeyValueStore.CompareExchange"/>and
/// <see cref="IAtomicL2KeyValueStore.CompareExchangeBatch"/>remain atomic relative to
/// ordinary Put/Delete calls on the shared instance.
/// </para>
/// <para>
/// Tunables: the default options enable Snappy compression and create-if-missing.
/// Ordinary Put/Delete writes use RocksDB's default <c>WriteOptions</c> — WAL-backed but
/// asynchronously flushed. Conditional writes are recovery commit points and therefore use
/// <c>WriteOptions.SetSync(true)</c>, forcing the WAL to stable storage before success returns.
/// Operators can still tune compression and compaction through the alternate constructor's
/// <see cref="DbOptions"/>.
/// </para>
/// </remarks>
public sealed class RocksDbKeyValueStore : IAtomicL2KeyValueStore, IDurableL2KeyValueStore, IRevisionCheckedStore
{
    private readonly RocksDb _db;
    private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.NoRecursion);
    private readonly WriteOptions _durableWriteOptions = new WriteOptions().SetSync(true);
    // One reference belongs to the open store. Each native iterator takes one
    // while holding the read lock, then releases it after destroying the iterator.
    private int _handleReferences = 1;
    private int _disposed;
    private KeyPrefixRevisions _revisions;

    long IKeyPrefixRevisionSource.GetPrefixRevision(ReadOnlySpan<byte> prefix)
    {
        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            return _revisions.Observe(prefix);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>Path on disk where the RocksDB database lives.</summary>
    public string DataDirectory { get; }

    /// <summary>Open (or create) a RocksDB store at <paramref name="dataDirectory"/> with default options.</summary>
    public RocksDbKeyValueStore(string dataDirectory)
        : this(dataDirectory, DefaultOptions())
    {
    }

    /// <summary>Open with caller-supplied <see cref="DbOptions"/> (lets operators tune compaction, compression, etc.).</summary>
    public RocksDbKeyValueStore(string dataDirectory, DbOptions options)
        : this(dataDirectory, options, readOnly: false)
    {
    }

    /// <summary>Open an existing store for offline inspection without creating or rewriting its files.</summary>
    /// <remarks>See doc.md §8. Stop the writer first for a consistent recovery point across stores.</remarks>
    public static RocksDbKeyValueStore OpenReadOnly(string dataDirectory)
        => new(dataDirectory, CheckpointOptions(), readOnly: true);

    private RocksDbKeyValueStore(string dataDirectory, DbOptions options, bool readOnly)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentNullException.ThrowIfNull(options);
        DataDirectory = dataDirectory;
        try
        {
            _db = readOnly
                ? RocksDb.OpenReadOnly(options, dataDirectory, false)
                : RocksDb.Open(options, dataDirectory);
        }
        catch (RocksDbException ex) when (LooksLikeLockHeld(ex.Message))
        {
            // RocksDB holds a single-writer LOCK file in dataDirectory; any second
            // open returns an opaque "IO error: While lock file ..." message.
            // Translate to a clearer operator-facing error so misconfigured deployments
            // (two daemons sharing one --data-dir) are debuggable from the log line.
            throw new InvalidOperationException(
                $"RocksDB data directory '{dataDirectory}' is already in use by another " +
                "process. Stop the other instance, or point this one at a different " +
                "--data-dir / DataDirectory.", ex);
        }
    }

    private static bool LooksLikeLockHeld(string message)
        => message.Contains("lock", StringComparison.OrdinalIgnoreCase)
            && (message.Contains("LOCK", StringComparison.Ordinal)
                || message.Contains("Resource temporarily unavailable", StringComparison.Ordinal)
                || message.Contains("already held", StringComparison.OrdinalIgnoreCase));

    private static DbOptions DefaultOptions() => new DbOptions()
        .SetCreateIfMissing(true)
        .SetCompression(Compression.Snappy);

    private static DbOptions CheckpointOptions() => DefaultOptions()
        .SetCreateIfMissing(false)
        .SetParanoidChecks(true)
        .SetWalRecoveryMode(Recovery.AbsoluteConsistency);

    internal static RocksDbKeyValueStore OpenExisting(string path) => new(path, CheckpointOptions());

    // Read-only verification avoids replaying WAL records into new files or rewriting
    // the MANIFEST before the original checkpoint has been checked.
    internal static long VerifyCheckpoint(string path)
    {
        using var db = RocksDb.OpenReadOnly(CheckpointOptions(), path, false);
        Native.Instance.rocksdb_verify_checksum(db.Handle);
        return CountEntries(db);
    }

    private static long CountEntries(RocksDb db)
    {
        long count = 0;
        using var iter = db.NewIterator();
        iter.SeekToFirst();
        while (HasEntry(iter))
        {
            count++;
            iter.Next();
        }
        return count;
    }

    // RocksDB reports both normal exhaustion and read errors through Valid() == false.
    // Never treat an unreadable suffix as proof of a complete snapshot (doc.md §8).
    private static bool HasEntry(Iterator iterator)
    {
        if (iterator.Valid()) return true;
        Native.Instance.rocksdb_iter_get_error(iterator.Handle);
        return false;
    }

    /// <inheritdoc />
    public long Count
    {
        get
        {
            // RocksDB doesn't track total key count cheaply; iterate. This is documented as
            // O(N) in IL2KeyValueStore — callers should not invoke on the hot path.
            _lock.EnterReadLock();
            try
            {
                ThrowIfDisposed();
                return CountEntries(_db);
            }
            finally
            {
                _lock.ExitReadLock();
            }
        }
    }

    /// <inheritdoc />
    public void Put(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
    {
        if (key.Length == 0)
            throw new ArgumentOutOfRangeException(nameof(key), "key must be non-empty");
        ThrowIfDisposed();
        var keyArr = key.ToArray();
        var valueArr = value.ToArray();
        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            _revisions.Changed(keyArr);
            _db.Put(keyArr, valueArr);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <inheritdoc />
    public bool TryPut(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
    {
        if (key.Length == 0)
            throw new ArgumentOutOfRangeException(nameof(key), "key must be non-empty");
        ThrowIfDisposed();
        var keyArr = key.ToArray();
        var valueArr = value.ToArray();
        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            if (_db.Get(keyArr) is not null) return false;
            _revisions.Changed(keyArr);
            _db.Put(keyArr, valueArr, writeOptions: _durableWriteOptions);
            return true;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <inheritdoc />
    public bool CompareExchange(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> expectedValue,
        ReadOnlySpan<byte> newValue)
    {
        if (key.Length == 0)
            throw new ArgumentOutOfRangeException(nameof(key), "key must be non-empty");
        ThrowIfDisposed();
        var keyArr = key.ToArray();
        var newValueArr = newValue.ToArray();
        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            var current = _db.Get(keyArr);
            if (current is null || !current.AsSpan().SequenceEqual(expectedValue))
                return false;
            _revisions.Changed(keyArr);
            _db.Put(keyArr, newValueArr, writeOptions: _durableWriteOptions);
            return true;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <inheritdoc />
    public byte[]? Get(ReadOnlySpan<byte> key)
    {
        var keyArr = key.ToArray();
        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            return _db.Get(keyArr);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <inheritdoc />
    public bool Delete(ReadOnlySpan<byte> key)
    {
        ThrowIfDisposed();
        var keyArr = key.ToArray();
        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            if (_db.Get(keyArr) is null) return false;
            _revisions.Changed(keyArr);
            _db.Remove(keyArr);
            return true;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <inheritdoc />
    public bool Contains(ReadOnlySpan<byte> key)
    {
        var keyArr = key.ToArray();
        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            return _db.Get(keyArr) is not null;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <inheritdoc />
    public bool CompareExchangeBatch(
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? ExpectedValue)> conditions,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? Value)> mutations)
        => CompareExchangeCore(default, null, conditions, mutations);

    bool IRevisionCheckedStore.CompareExchangeAtRevision(
        ReadOnlySpan<byte> prefix, long revision,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? ExpectedValue)> conditions,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? Value)> mutations)
        => CompareExchangeCore(prefix, revision, conditions, mutations);

    private bool CompareExchangeCore(
        ReadOnlySpan<byte> prefix, long? revision,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? ExpectedValue)> conditions,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? Value)> mutations)
    {
        ThrowIfDisposed();
        var expected = AtomicBatchValidator.Materialize(conditions, nameof(conditions));
        var replacement = AtomicBatchValidator.Materialize(mutations, nameof(mutations));
        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            if (revision.HasValue && _revisions.Observe(prefix) != revision.Value)
                throw new InvalidOperationException("Store history changed before the conditional write");
            foreach (var condition in expected)
            {
                var current = _db.Get(condition.Key);
                if (condition.Value is null)
                {
                    if (current is not null) return false;
                }
                else if (current is null
                    || !current.AsSpan().SequenceEqual(condition.Value))
                {
                    return false;
                }
            }

            if (replacement.Count == 0) return true;
            using var batch = new WriteBatch();
            foreach (var mutation in replacement)
            {
                _revisions.Changed(mutation.Key);
                if (mutation.Value is null)
                    batch.Delete(mutation.Key);
                else
                    batch.Put(mutation.Key, mutation.Value);
            }
            _db.Write(batch, _durableWriteOptions);
            return true;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <inheritdoc />
    public void ReplaceAll(
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> entries)
    {
        ThrowIfDisposed();
        var replacement = AtomicReplacementValidator.Materialize(entries);
        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            using var batch = new WriteBatch();
            using var iterator = _db.NewIterator();
            iterator.SeekToFirst();
            while (HasEntry(iterator))
            {
                batch.Delete(iterator.Key());
                iterator.Next();
            }
            foreach (var pair in replacement)
                batch.Put(pair.Key, pair.Value);
            _revisions.Replaced();
            _db.Write(batch, _durableWriteOptions);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <inheritdoc />
    public bool CompareExchangeAll(
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> expectedEntries,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> replacementEntries)
    {
        ThrowIfDisposed();
        var expected = AtomicReplacementValidator.Materialize(expectedEntries);
        var replacement = AtomicReplacementValidator.Materialize(replacementEntries);
        return CompareExchangeSnapshot(expected, replacement, CancellationToken.None);
    }

    // Both trees must be privately owned, stable and in canonical byte order.
    // Prepare the delta without blocking readers. Even an empty delta must pass
    // the full comparison under the writer lock before reporting success.
    internal bool CompareExchangeSnapshot(
        SortedDictionary<byte[], byte[]> expected,
        SortedDictionary<byte[], byte[]> replacement,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var batch = new WriteBatch();
        using var next = replacement.GetEnumerator();
        var hasNext = next.MoveNext();
        foreach (var (key, value) in expected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            while (hasNext && next.Current.Key.AsSpan().SequenceCompareTo(key) < 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                batch.Put(next.Current.Key, next.Current.Value);
                hasNext = next.MoveNext();
            }
            if (!hasNext || !next.Current.Key.AsSpan().SequenceEqual(key))
            {
                batch.Delete(key);
                continue;
            }
            if (!next.Current.Value.AsSpan().SequenceEqual(value))
                batch.Put(key, next.Current.Value);
            hasNext = next.MoveNext();
        }
        while (hasNext)
        {
            cancellationToken.ThrowIfCancellationRequested();
            batch.Put(next.Current.Key, next.Current.Value);
            hasNext = next.MoveNext();
        }

        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            if (!CurrentSnapshotEquals(expected, cancellationToken)) return false;
            cancellationToken.ThrowIfCancellationRequested();
            if (batch.Count() != 0)
            {
                _revisions.Replaced();
                _db.Write(batch, _durableWriteOptions);
            }
            return true;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <inheritdoc />
    public IEnumerable<(byte[] Key, byte[] Value)> EnumeratePrefix(ReadOnlySpan<byte> prefix)
    {
        ThrowIfDisposed();
        var prefixArr = prefix.ToArray();
        return EnumerateInternal(prefixArr);
    }

    /// <inheritdoc />
    public IEnumerable<byte[]> EnumeratePrefixKeys(ReadOnlySpan<byte> prefix)
    {
        ThrowIfDisposed();
        return EnumerateInternal(prefix.ToArray(), keysOnly: true).Select(static pair => pair.Key);
    }

    /// <inheritdoc />
    public IEnumerable<(byte[] Key, byte[] Value)> EnumerateRange(
        ReadOnlySpan<byte> startInclusive,
        ReadOnlySpan<byte> endExclusive)
    {
        ThrowIfDisposed();
        return EnumerateRangeInternal(startInclusive.ToArray(), endExclusive.ToArray());
    }

    /// <inheritdoc />
    public IEnumerable<(byte[] Key, byte[] Value)> EnumerateReverse(ReadOnlySpan<byte> startInclusive)
    {
        ThrowIfDisposed();
        return EnumerateReverseInternal(startInclusive.ToArray());
    }

    private Iterator BeginIterator()
    {
        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            var iterator = _db.NewIterator();
            Interlocked.Increment(ref _handleReferences);
            return iterator;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    private void ReleaseHandle()
    {
        if (Interlocked.Decrement(ref _handleReferences) == 0)
            _db.Dispose();
    }

    private IEnumerable<(byte[] Key, byte[] Value)> EnumerateInternal(byte[] prefix, bool keysOnly = false)
    {
        var iter = BeginIterator();
        try
        {
            using (iter)
            {
                if (prefix.Length == 0) iter.SeekToFirst();
                else iter.Seek(prefix);
                while (HasEntry(iter))
                {
                    var key = iter.Key();
                    if (prefix.Length > 0 && !StartsWith(key, prefix)) yield break;
                    yield return (key, keysOnly ? [] : iter.Value());
                    iter.Next();
                }
            }
        }
        finally
        {
            ReleaseHandle();
        }
    }

    private IEnumerable<(byte[] Key, byte[] Value)> EnumerateRangeInternal(
        byte[] startInclusive,
        byte[] endExclusive)
    {
        var iter = BeginIterator();
        try
        {
            using (iter)
            {
                if (startInclusive.Length == 0) iter.SeekToFirst();
                else iter.Seek(startInclusive);
                while (HasEntry(iter))
                {
                    var key = iter.Key();
                    if (endExclusive.Length > 0 && key.AsSpan().SequenceCompareTo(endExclusive) >= 0)
                        yield break;
                    yield return (key, iter.Value());
                    iter.Next();
                }
            }
        }
        finally
        {
            ReleaseHandle();
        }
    }

    private IEnumerable<(byte[] Key, byte[] Value)> EnumerateReverseInternal(byte[] startInclusive)
    {
        var iter = BeginIterator();
        try
        {
            using (iter)
            {
                if (startInclusive.Length == 0) iter.SeekToLast();
                else iter.SeekForPrev(startInclusive);
                while (HasEntry(iter))
                {
                    var key = iter.Key();
                    yield return (key, iter.Value());
                    iter.Prev();
                }
            }
        }
        finally
        {
            ReleaseHandle();
        }
    }

    private static bool StartsWith(byte[] key, byte[] prefix)
    {
        if (prefix.Length == 0) return true;
        if (key.Length < prefix.Length) return false;
        for (var i = 0; i < prefix.Length; i++)
            if (key[i] != prefix[i]) return false;
        return true;
    }

    private bool CurrentSnapshotEquals(
        SortedDictionary<byte[], byte[]> expected, CancellationToken cancellationToken)
    {
        using var iterator = _db.NewIterator();
        iterator.SeekToFirst();
        foreach (var pair in expected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // The native spans are valid only at the current iterator position.
            if (!HasEntry(iterator)
                || !iterator.GetKeySpan().SequenceEqual(pair.Key)
                || !iterator.GetValueSpan().SequenceEqual(pair.Value))
                return false;
            iterator.Next();
        }
        return !HasEntry(iterator);
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(RocksDbKeyValueStore));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        // Drain operations and iterator creation. Waiting for active enumerators
        // here could deadlock if the caller owns one of them.
        _lock.EnterWriteLock();
        _lock.ExitWriteLock();
        ReleaseHandle();
        _lock.Dispose();
    }

    // Internal methods for backup operations (used by RocksDbBackupExtensions)
    internal string CreateCheckpoint(string checkpointPath)
    {
        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            using var checkpoint = _db.Checkpoint();
            // Use the same UTF-8 path marshalling as RocksDb.Open. Checkpoint.Save's
            // string overload loses non-ANSI characters on Windows.
            using var path = new RocksSafePath(checkpointPath);
            Native.Instance.rocksdb_checkpoint_create(checkpoint.Handle, path.Handle, 0);
            return checkpointPath;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    internal void CompactRange()
    {
        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            _db.CompactRange(null, null, null);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }
}

/// <summary>
/// Extension methods for RocksDB backup operations including snapshots, compaction, and consistency verification.
/// </summary>
internal static class RocksDbBackupExtensions
{
    /// <summary>
    /// Creates a RocksDB checkpoint (snapshot) at <paramref name="snapshotPath"/>.
    /// This captures a consistent point-in-time view while briefly serializing wrapper writes.
    /// </summary>
    /// <remarks>
    /// <para>RocksDB hard-links immutable table files when the filesystem supports it and
    /// copies the metadata and WAL files needed to reopen the checkpoint independently.
    /// The snapshot remains valid if the original database continues to be modified.</para>
    /// </remarks>
    /// <param name="store">The RocksDB key-value store to snapshot.</param>
    /// <param name="snapshotPath">Directory path where the checkpoint will be created.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public static async Task<string> CreateSnapshotAsync(this RocksDbKeyValueStore store, string snapshotPath)
    {
        if (store == null) throw new ArgumentNullException(nameof(store));
        if (string.IsNullOrWhiteSpace(snapshotPath)) throw new ArgumentException("Snapshot path cannot be empty", nameof(snapshotPath));

        await Task.CompletedTask; // Async wrapper for potential future streaming progress

        try
        {
            // Use internal wrapper method to access _db
            var fullSnapshotPath = Path.GetFullPath(snapshotPath);
            store.CreateCheckpoint(fullSnapshotPath);
            return fullSnapshotPath;
        }
        catch (RocksDbException ex)
        {
            throw new Exception($"Failed to create RocksDB checkpoint at '{snapshotPath}': {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Runs a consistency check on the RocksDB database using checkpoint validation.
    /// </summary>
    /// <remarks>
    /// <para>This method creates a temporary on-disk checkpoint, reopens it as a database,
    /// and scans its entries. The temporary files are removed when the check completes.</para>
    /// <para>Frequent corruption indicators include: missing SST files, corrupted manifest,
    /// or unreadable table files.</para>
    /// </remarks>
    /// <param name="store">The RocksDB key-value store to verify.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public static async Task VerifyConsistencyAsync(this RocksDbKeyValueStore store)
    {
        if (store == null) throw new ArgumentNullException(nameof(store));

        await Task.CompletedTask;

        try
        {
            using var tempDir = new InternalTempDirectory();
            store.CreateCheckpoint(tempDir.DirectoryPath);
            _ = RocksDbKeyValueStore.VerifyCheckpoint(tempDir.DirectoryPath);
        }
        catch (RocksDbException ex)
        {
            throw new Exception($"Database consistency check failed: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Compacts the entire RocksDB database range to reduce storage size and merge overlapping SST files.
    /// </summary>
    /// <remarks>
    /// <para>Compaction rewrites data files as needed, removing deleted/tombstoned entries and
    /// merging overlapping key ranges. Duration depends on database size and storage performance.</para>
    /// </remarks>
    /// <param name="store">The RocksDB key-value store to compact.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public static async Task CompactRangeAsync(this RocksDbKeyValueStore store)
    {
        if (store == null) throw new ArgumentNullException(nameof(store));

        await Task.CompletedTask;

        try
        {
            // Use internal wrapper method
            store.CompactRange();
        }
        catch (RocksDbException ex)
        {
            throw new Exception($"Database compaction failed: {ex.Message}", ex);
        }
    }
}

// Internal temp directory helper for backup operations
internal sealed class InternalTempDirectory : IDisposable
{
    private readonly string _path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetRandomFileName());

    public string DirectoryPath => _path;

    public void Dispose()
    {
        try { if (System.IO.Directory.Exists(_path)) System.IO.Directory.Delete(_path, true); }
        catch { /* Ignore cleanup failures */ }
    }
}
