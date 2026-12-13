using Neo.L2;

namespace Neo.Plugins.L2Rpc;

/// <summary>
/// Backing store the L2 RPC handlers consult. Production deploys wire this to the running
/// node's batch ledger, settlement client, and L1 cache; tests use an in-memory implementation.
/// </summary>
public interface IL2RpcStore
{
    /// <summary>The chain id this node serves.</summary>
    uint ChainId { get; }

    /// <summary>The chain's published security level (matches ChainRegistry's).</summary>
    SecurityLevel SecurityLevel { get; }

    /// <summary>The chain's published DA mode (doc.md §16.2 dimension 2).</summary>
    /// <remarks>Default <c>NeoFS</c> reflects N4's canonical DA policy; production
    /// stores may override for explicit non-NeoFS deployments.</remarks>
    DAMode DAMode => DAMode.NeoFS;

    /// <summary>True if the chain participates in Neo Gateway proof aggregation
    /// (doc.md §4 + §16.2).</summary>
    bool GatewayEnabled => false;

    /// <summary>The chain's sequencer model (doc.md §16.2 dimension 4). Default
    /// <see cref="SequencerModel.DbftCommittee"/> matches Neo's native dBFT.</summary>
    SequencerModel Sequencer => SequencerModel.DbftCommittee;

    /// <summary>The chain's exit model (doc.md §16.2 dimension 5). Default
    /// <see cref="ExitModel.Permissionless"/> matches <c>EmergencyManager.EscapeHatchExit*</c>.</summary>
    ExitModel Exit => ExitModel.Permissionless;

    /// <summary>Optional execution VM/profile label (e.g. <c>neovm2-riscv</c> or <c>sp1-stateful-neovm-v1</c>).</summary>
    string? ExecutionProfile => null;

    /// <summary>Look up a sealed batch commitment by its number.</summary>
    L2BatchCommitment? GetBatch(ulong batchNumber);

    /// <summary>Return the highest sealed batch number known to this node, or <c>null</c> when empty.</summary>
    ulong? GetLatestBatchNumber() => null;

    /// <summary>Look up the lifecycle status of a batch.</summary>
    BatchStatus GetBatchStatus(ulong batchNumber);

    /// <summary>Read status and Hash256 of the exact encoded commitment in one snapshot.</summary>
    /// <remarks>See doc.md §14.1. Unknown and reverted heights have no hash.
    /// Stores that cannot guarantee a consistent pair must reject this query.</remarks>
    (BatchStatus Status, UInt256? CommitmentHash) GetBatchStatusWithCommitmentHash(ulong batchNumber)
        => throw new NotSupportedException("This RPC store cannot read status and commitment hash atomically.");

    /// <summary>The latest finalized state root for the chain.</summary>
    UInt256 GetLatestStateRoot();

    /// <summary>Per-batch state root (pre or post). Returns <see cref="UInt256.Zero"/> if not known.</summary>
    UInt256 GetStateRootAtBatch(ulong batchNumber);

    /// <summary>
    /// Try to look up the per-batch state root.
    /// </summary>
    /// <remarks>
    /// Distinguishes "this batch does not exist" from "this batch exists and its state root
    /// is the zero hash". The zero root is a legal value (a genesis batch), so a caller that
    /// only sees <see cref="UInt256.Zero"/> cannot tell the two apart — and a zero root
    /// returned for an unknown batch would silently satisfy an inclusion check.
    ///
    /// The default implementation derives the answer from
    /// <see cref="GetStateRootAtBatch"/>, which cannot distinguish the two cases; stores
    /// that can should override it.
    /// </remarks>
    bool TryGetStateRootAtBatch(ulong batchNumber, out UInt256 stateRoot)
    {
        stateRoot = GetStateRootAtBatch(batchNumber);
        return true;
    }

    /// <summary>Inclusion-proof bytes for a withdrawal leaf. <c>null</c> if not yet finalized.</summary>
    ReadOnlyMemory<byte>? GetWithdrawalProof(UInt256 withdrawalLeafHash);

    /// <summary>Inclusion-proof bytes for a cross-chain message hash. <c>null</c> if not yet finalized.</summary>
    ReadOnlyMemory<byte>? GetMessageProof(UInt256 messageHash);

    /// <summary>L1 deposit lookup by (sourceChain, nonce). Returns null if not seen.</summary>
    DepositStatus? GetL1DepositStatus(uint sourceChainId, ulong nonce);

    /// <summary>Resolve canonical L1 asset for a known L2 asset hash.</summary>
    UInt160? GetCanonicalAsset(UInt160 l2Asset);

    /// <summary>Resolve L2 asset hash for a known L1 asset.</summary>
    UInt160? GetBridgedAsset(UInt160 l1Asset);
}

/// <summary>Per-deposit lifecycle state.</summary>
public readonly record struct DepositStatus(uint SourceChainId, ulong Nonce, bool ConsumedOnL2, ulong? IncludedInBatch);
