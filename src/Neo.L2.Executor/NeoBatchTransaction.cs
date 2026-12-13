using Neo.L2.Executor.State;
using Neo.L2.Persistence;

namespace Neo.L2.Executor;

/// <summary>Bind a stateful component to the private state of a managed Neo batch.</summary>
/// <remarks>
/// See <c>doc.md</c> §7.3 and §8.1. Reject a source other than the component's
/// configured store. Read and write only the staged store until the batch ends.
/// Bound root oracles must derive the root from that store alone, both before
/// execution (zero receipt root) and after it. Neither store transfers ownership.
/// </remarks>
public interface IBatchStateBinding<out T>
{
    /// <summary>Create a batch-local view using <paramref name="staged"/>.</summary>
    T BindToBatch(IL2KeyValueStore source, IL2KeyValueStore staged);
}

/// <summary>
/// Isolate inbox writes, transaction effects and nonce reservations until the entire
/// managed batch is valid. The SP1 artifact-first handoff is independent of this path.
/// </summary>
/// <remarks>See <c>doc.md</c> §7.3, §8.1 and §8.5.</remarks>
internal sealed class NeoBatchTransaction : IDisposable
{
    private readonly List<TransactionNonceWindow.Reservation> _reservations = [];
    private readonly Func<bool> _tryCommit;
    private bool _committed;

    private NeoBatchTransaction(IL2KeyValueStore state, Func<bool> tryCommit,
        IPostStateRootOracle oracle, IL1MessageProcessor? inbox)
    {
        State = state;
        _tryCommit = tryCommit;
        Oracle = oracle;
        Inbox = inbox;
    }

    public IL2KeyValueStore State { get; }
    public IPostStateRootOracle Oracle { get; }
    public IL1MessageProcessor? Inbox { get; }

    public static async ValueTask<NeoBatchTransaction> BeginAsync(
        IL2KeyValueStore source, IPostStateRootOracle oracle, IL1MessageProcessor? inbox,
        UInt256 preStateRoot, BatchBlockContext context, CancellationToken cancellationToken)
    {
        var (state, tryCommit) = Stage(source, oracle, cancellationToken);
        try
        {
            var boundOracle = oracle;
            if (oracle is not DerivedPostStateRootOracle)
            {
                boundOracle = Bind(oracle, source, state);
                var pre = await boundOracle.ResolveAsync(
                    new UInt256(preStateRoot.GetSpan()), new UInt256(), context.Snapshot(), cancellationToken)
                    .ConfigureAwait(false);
                if (!preStateRoot.Equals(pre))
                    throw new InvalidDataException("Batch pre-state root differs from the current execution state");
            }
            var boundInbox = inbox is null ? null : Bind(inbox, source, state);
            return new NeoBatchTransaction(state, tryCommit, boundOracle, boundInbox);
        }
        catch
        {
            state.Dispose();
            throw;
        }
    }

    private static (IL2KeyValueStore State, Func<bool> TryCommit) Stage(
        IL2KeyValueStore source, IPostStateRootOracle oracle, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (oracle is DerivedPostStateRootOracle)
        {
            // The synthetic test oracle has no state root to verify.
            var overlay = new ExecutionStateTransaction(source);
            return (overlay, () => { overlay.Commit(); return true; });
        }

        if (source is InMemoryKeyValueStore memory) return memory.Fork();
        if (source is RocksDbKeyValueStore rocks) return InMemoryKeyValueStore.ForkFrom(rocks, cancellationToken);
        if (source is not IAtomicL2KeyValueStore atomic)
            throw new InvalidOperationException("Managed Neo batch execution requires an atomic state store");

        var before = Snapshot(source, cancellationToken);
        var staged = new InMemoryKeyValueStore();
        staged.ReplaceAll(before);
        bool TryCommit()
        {
            var after = Snapshot(staged, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return atomic.CompareExchangeAll(before, after);
        }
        return (staged, TryCommit);
    }

    private static T Bind<T>(T component, IL2KeyValueStore source, IL2KeyValueStore staged) where T : class
        => (component as IBatchStateBinding<T>)?.BindToBatch(source, staged)
            ?? throw new InvalidOperationException(
                $"{component.GetType().Name} must implement IBatchStateBinding<{typeof(T).Name}> for managed Neo batches");

    private static (ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)[] Snapshot(
        IL2KeyValueStore state, CancellationToken cancellationToken)
        => state.EnumeratePrefix([]).Select(pair =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ((ReadOnlyMemory<byte>)pair.Key, (ReadOnlyMemory<byte>)pair.Value);
        }).ToArray();

    public void Hold(TransactionNonceWindow.Reservation reservation) => _reservations.Add(reservation);

    public void Freeze()
    {
        if (State is InMemoryKeyValueStore staged) staged.Freeze();
    }

    public void Commit(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Check the entire snapshot, including keys only read by the VM and
        // previously absent keys. A conflict must invalidate every receipt.
        if (!_tryCommit())
            throw new InvalidOperationException("execution state changed concurrently during batch commit");
        _committed = true;
    }

    public void Dispose()
    {
        foreach (var reservation in _reservations)
            reservation.Finish(_committed);
        _reservations.Clear();
        State.Dispose();
    }
}
