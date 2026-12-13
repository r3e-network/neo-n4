using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Neo.L2.Persistence;
using Neo.L2.State;

namespace Neo.L2.Executor;

/// <summary>
/// Production <see cref="IPostStateRootOracle"/>: computes the post-batch state
/// root as the canonical <see cref="KeyedStateMerkleTree"/> over every key-value
/// pair in the L2's <see cref="IL2KeyValueStore"/> at batch-end time. The tree
/// composition uses Neo classic Hash256 with odd-node duplication.
/// For tests that don't need a state store, see <see cref="DerivedPostStateRootOracle"/>.
/// </summary>
/// <remarks>
/// See doc.md §7.3 and §8. Consume a single ordered store snapshot per root, retaining
/// only the previous key and one pending hash per level. The work is linear in the
/// number of entries and their encoded size. <see cref="Prove"/> builds a single
/// inclusion path using the same byte ordering and odd-node duplication.
/// </remarks>
public sealed class MerkleStatePostStateRootOracle : IPostStateRootOracle, IBatchStateBinding<IPostStateRootOracle>
{
    private readonly IL2KeyValueStore _state;

    /// <summary>Construct against the L2's KV state store.</summary>
    public MerkleStatePostStateRootOracle(IL2KeyValueStore state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _state = state;
    }

    IPostStateRootOracle IBatchStateBinding<IPostStateRootOracle>.BindToBatch(
        IL2KeyValueStore source, IL2KeyValueStore staged)
    {
        if (!ReferenceEquals(_state, source))
            throw new InvalidOperationException("MerkleStatePostStateRootOracle must use the transaction executor's state store");
        return new MerkleStatePostStateRootOracle(staged);
    }

    /// <inheritdoc />
    public ValueTask<UInt256> ResolveAsync(
        UInt256 preStateRoot,
        UInt256 receiptRoot,
        BatchBlockContext blockContext,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // preStateRoot, receiptRoot, blockContext are passed through but the
        // production oracle ignores them — the post-state root is a function
        // of the live KV state only. (The other inputs go into the public-input
        // bundle separately.) A drift here would silently disconnect the receipt
        // commitment from the state commitment, masking a real bug.
        var root = _state is InMemoryKeyValueStore memory
            ? memory.ComputeMerkleRoot(cancellationToken)
            : KeyedStateMerkleTree.ComputeSortedRoot(Entries(), cancellationToken);
        return new ValueTask<UInt256>(root);
    }

    /// <summary>
    /// Build a Merkle inclusion proof for a specific key in the current state.
    /// Returns <see langword="null"/> if the key isn't present.
    /// </summary>
    public IReadOnlyList<UInt256>? Prove(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!_state.Contains(key)) return null;
        return _state is InMemoryKeyValueStore memory
            ? memory.ProveByKey(key)
            : KeyedStateMerkleTree.ProveSortedByKey(Entries(), key);
    }

    private IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> Entries()
        => _state.EnumeratePrefix(ReadOnlySpan<byte>.Empty)
            .Select(static pair => ((ReadOnlyMemory<byte>)pair.Key, (ReadOnlyMemory<byte>)pair.Value));

    /// <summary>Total leaves in the current state Merkle tree.</summary>
    public int LeafCount => checked((int)_state.Count);
}
