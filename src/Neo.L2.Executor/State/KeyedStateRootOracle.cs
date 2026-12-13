using Neo.L2.Persistence;

namespace Neo.L2.Executor.State;

/// <summary>
/// Real <see cref="IPostStateRootOracle"/> backed by a <see cref="KeyedStateStore"/>. After the
/// batch executor has applied all transactions (which mutate the store), this oracle simply
/// returns <see cref="KeyedStateStore.ComputeRoot()"/> as the post-state root.
/// </summary>
/// <remarks>
/// See <c>doc.md</c> §7.3 and §8. The general-purpose store supports entries larger
/// than the state witness limits. Use <see cref="MerkleStatePostStateRootOracle"/>
/// for a bounded state tree with key inclusion proofs.
/// <para>
/// The transaction executor is responsible for keeping the store consistent — typically by
/// passing the store into <see cref="ITransactionExecutor"/> implementations.
/// </para>
/// </remarks>
public sealed class KeyedStateRootOracle : IPostStateRootOracle, IBatchStateBinding<IPostStateRootOracle>
{
    private readonly KeyedStateStore _store;

    /// <summary>Construct against the store the executor mutates.</summary>
    public KeyedStateRootOracle(KeyedStateStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <summary>The store this oracle reads its root from.</summary>
    public KeyedStateStore Store => _store;

    IPostStateRootOracle IBatchStateBinding<IPostStateRootOracle>.BindToBatch(
        IL2KeyValueStore source, IL2KeyValueStore staged)
    {
        if (!_store.UsesStore(source))
            throw new InvalidOperationException("KeyedStateRootOracle must use the transaction executor's state store");
        return new KeyedStateRootOracle(new KeyedStateStore(staged));
    }

    /// <inheritdoc />
    public ValueTask<UInt256> ResolveAsync(
        UInt256 preStateRoot,
        UInt256 receiptRoot,
        BatchBlockContext blockContext,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask<UInt256>(_store.ComputeRoot(cancellationToken));
    }
}
