using Neo.L2.State;
using Neo.L2.Telemetry;

namespace Neo.L2.Bridge;

/// <summary>
/// Records withdrawals emitted on L2 and stages them into the per-batch
/// <see cref="WithdrawalTree"/>. Per doc.md §15.3, the tree's root is what users prove against
/// to pull canonical funds back from <c>NeoHub.SharedBridge</c>.
/// </summary>
/// <remarks>See doc.md §9.2 and §15.3.</remarks>
public sealed class WithdrawalProcessor
{
    private readonly AssetRegistry _registry;
    private IL2Metrics _metrics;
    private readonly Lock _gate = new();
    private readonly NonceBitmap<UInt160> _sealed = new();
    private WithdrawalTree _tree;

    /// <summary>Identifier of the L2 chain this processor runs on.</summary>
    public uint LocalChainId { get; }

    /// <summary>Number of withdrawals staged in the current batch.</summary>
    public int StagedCount
    {
        get { lock (_gate) return _tree.Count; }
    }

    /// <summary>Construct.</summary>
    public WithdrawalProcessor(uint localChainId, AssetRegistry registry, IL2Metrics? metrics = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        LocalChainId = localChainId;
        _tree = NewBatch();
        _registry = registry;
        _metrics = metrics ?? NoOpMetrics.Instance;
    }

    // Neo can construct the plugin before the host supplies its chain configuration.
    private WithdrawalTree NewBatch() => LocalChainId == 0 ? new() : new(LocalChainId);

    /// <summary>Swap the metrics sink in-place. Preserves nonce-dedup + tree state, unlike re-constructing.</summary>
    public void WithMetrics(IL2Metrics metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        Volatile.Write(ref _metrics, metrics);
    }

    /// <summary>
    /// Validate and append a withdrawal. Returns the leaf hash that was inserted into the tree.
    /// </summary>
    public UInt256 Stage(WithdrawalRequest request)
    {
        request = WithdrawalTree.Snapshot(request);
        UInt256 leaf;
        try
        {
            if (LocalChainId == 0)
                throw new InvalidOperationException("Configure a non-zero L2 chain before staging withdrawals.");
            if (request.ChainId != LocalChainId)
                throw new ArgumentException(
                    $"Withdrawal ChainId {request.ChainId} does not match LocalChainId {LocalChainId}.",
                    nameof(request));
            if (request.EmittingContract.Equals(UInt160.Zero))
                throw new ArgumentException("Withdrawal EmittingContract must be non-zero.", nameof(request));
            if (request.L2Sender.Equals(UInt160.Zero))
                throw new ArgumentException("Withdrawal L2Sender must be non-zero.", nameof(request));
            if (request.L1Recipient.Equals(UInt160.Zero))
                throw new ArgumentException("Withdrawal L1Recipient must be non-zero.", nameof(request));
            if (!_registry.TryGetByL2(request.L2Asset, LocalChainId, out var mapping) || mapping is null)
                throw new InvalidOperationException($"Unknown L2 asset {request.L2Asset}");
            if (!mapping.Active)
                throw new InvalidOperationException($"Asset {request.L2Asset} is inactive");
            if (!request.L1Asset.Equals(mapping.L1Asset))
                throw new ArgumentException(
                    $"Withdrawal L1Asset {request.L1Asset} does not match mapping L1Asset {mapping.L1Asset}.",
                    nameof(request));
            if (request.Amount <= 0)
                throw new ArgumentException("Withdrawal amount must be positive", nameof(request));

            // Amount is already denominated in L1 units. Validate the corresponding burn
            // without replacing the canonical payout in the leaf preimage.
            _ = AssetAmount.ToL2BridgeAmount(request.Amount, mapping.L1Decimals, mapping.L2Decimals);

            lock (_gate)
            {
                if (_sealed.Contains(request.L2Sender, request.Nonce))
                    throw new InvalidOperationException(
                        $"Withdrawal nonce {request.Nonce} already used by sender {request.L2Sender} in a prior batch");
                leaf = _tree.AddSnapshotIfAbsent(request)
                    ?? throw new InvalidOperationException(
                        $"Withdrawal nonce {request.Nonce} already used by sender {request.L2Sender}");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Volatile.Read(ref _metrics).SafeIncrementCounter(MetricNames.WithdrawalsRejected);
            throw;
        }
        Volatile.Read(ref _metrics).SafeIncrementCounter(MetricNames.WithdrawalsStaged);
        return leaf;
    }

    /// <summary>
    /// Seal the current batch and return the withdrawal Merkle root + tree (so the caller can
    /// generate per-user proofs later). After sealing, a fresh tree is started.
    /// </summary>
    public (UInt256 Root, WithdrawalTree Tree) SealBatch()
    {
        WithdrawalTree batch;
        lock (_gate)
        {
            batch = _tree;
            var count = batch.Count;
            for (var i = 0; i < count; i++)
            {
                var (sender, nonce) = batch.GetReplayKey(i);
                _sealed.Add(sender, nonce);
            }
            _tree = NewBatch();
        }
        return (batch.Seal(), batch);
    }
}
