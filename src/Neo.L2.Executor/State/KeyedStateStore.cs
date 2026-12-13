using Neo.L2.Persistence;
using Neo.L2.State;

namespace Neo.L2.Executor.State;

/// <summary>
/// Sorted-key state store with a deterministic Merkle root computed over
/// <c>Hash256(keyLen || key || valueLen || value)</c> leaves in lexicographic key order.
/// Backed by an <see cref="IL2KeyValueStore"/> — production wires
/// <see cref="RocksDbKeyValueStore"/> for state that survives node restarts; tests +
/// devnets use the default <see cref="InMemoryKeyValueStore"/>.
/// </summary>
/// <remarks>
/// See doc.md §7.3 and §8. The store accepts arbitrary non-empty keys. The bounded
/// state witness profile imposes additional size limits on keys and values.
/// </remarks>
public sealed class KeyedStateStore : IDisposable
{
    private readonly IL2KeyValueStore _backing;
    private readonly bool _ownsBacking;
    private int _disposed;

    /// <summary>Construct with a default in-memory backing.</summary>
    public KeyedStateStore() : this(new InMemoryKeyValueStore(), ownsBacking: true) { }

    /// <summary>
    /// Construct against a caller-supplied <see cref="IL2KeyValueStore"/> — production
    /// wires <see cref="RocksDbKeyValueStore"/> here for state that survives node restarts.
    /// </summary>
    public KeyedStateStore(IL2KeyValueStore backing, bool ownsBacking = false)
    {
        ArgumentNullException.ThrowIfNull(backing);
        _backing = backing;
        _ownsBacking = ownsBacking;
    }

    internal bool UsesStore(IL2KeyValueStore source)
    {
        ThrowIfDisposed();
        return ReferenceEquals(_backing, source);
    }

    /// <summary>Number of stored entries.</summary>
    public int Count
    {
        get
        {
            ThrowIfDisposed();
            return checked((int)_backing.Count);
        }
    }

    /// <summary>Insert or replace a value.</summary>
    public void Put(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfZero(key.Length);
        _backing.Put(key, value);
    }

    /// <summary>Delete a key. Returns <c>true</c> if it existed.</summary>
    public bool Delete(ReadOnlySpan<byte> key)
    {
        ThrowIfDisposed();
        return _backing.Delete(key);
    }

    /// <summary>
    /// Read a value, or an empty span if the key is missing.
    /// </summary>
    /// <remarks>
    /// An empty span is returned both for an absent key and for a key stored with an
    /// empty value, so this method alone cannot distinguish the two. Empty-value keys
    /// are real, distinct leaves that participate in the Merkle root (see
    /// <see cref="HashEntry"/> with <c>valueLen == 0</c>), so the distinction is
    /// semantically meaningful — callers that need it must use <see cref="Contains"/>.
    /// </remarks>
    public ReadOnlyMemory<byte> Get(ReadOnlySpan<byte> key)
    {
        ThrowIfDisposed();
        return _backing.Get(key) ?? Array.Empty<byte>();
    }

    /// <summary>True if a key is present.</summary>
    public bool Contains(ReadOnlySpan<byte> key)
    {
        ThrowIfDisposed();
        return _backing.Contains(key);
    }

    /// <summary>
    /// Compute the deterministic Merkle root of the current store contents.
    /// Returns <see cref="UInt256.Zero"/> when the store is empty.
    /// </summary>
    public UInt256 ComputeRoot() => ComputeRoot(CancellationToken.None);

    internal UInt256 ComputeRoot(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        if (_backing is InMemoryKeyValueStore memory)
            return memory.ComputeStoreRoot(cancellationToken);

        var rows = _backing.EnumeratePrefix([]);
        // Built-in stores guarantee byte order. Preserve support for unordered,
        // single-pass custom backends without sorting a caller-owned array in place.
        if (_backing is not RocksDbKeyValueStore)
            rows = rows.Select(pair =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return pair;
            }).OrderBy(static pair => pair.Key, LexicographicByteArrayComparer.Instance);

        return KeyedStateMerkleTree.ComputeSortedStoreRoot(
            rows.Select(static pair => ((ReadOnlyMemory<byte>)pair.Key, (ReadOnlyMemory<byte>)pair.Value)),
            cancellationToken);
    }

    /// <summary>Canonical leaf hash for a (key, value) pair.</summary>
    public static UInt256 HashEntry(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
        => KeyedStateMerkleTree.HashStoreEntry(key, value);

    /// <summary>Iterate the store in sorted-key order (test/debug helper).</summary>
    /// <remarks>
    /// Defensive copy: every yielded byte[] is a fresh clone produced by the backing
    /// <see cref="IL2KeyValueStore"/>. Caller mutations cannot reach the underlying store.
    /// Same iter-176 pattern as before, now enforced uniformly across InMemory + RocksDB
    /// backends.
    /// </remarks>
    public IEnumerable<(byte[] Key, byte[] Value)> EnumerateSorted()
    {
        ThrowIfDisposed();
        return _backing.EnumeratePrefix(ReadOnlySpan<byte>.Empty);
    }

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_ownsBacking) _backing.Dispose();
    }
}
