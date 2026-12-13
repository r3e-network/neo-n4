using Neo.Cryptography;
using Neo.L2.Batch;
using Neo.L2.Persistence;
using Neo.Network.P2P.Payloads;
using Neo.L2.Executor.Receipts;
using Neo.L2.Executor.Effects;

namespace Neo.L2.Executor;

/// <summary>
/// Selects how batch-level withdrawal and message commitments are derived from one
/// <see cref="TransactionExecutionResult"/>.
/// </summary>
/// <remarks>See <c>doc.md</c> §7.2, §7.3, §8.1, and §15.3.</remarks>
public enum TransactionEffectsProfile
{
    /// <summary>
    /// Use the executor-declared <see cref="TransactionExecutionResult.Withdrawals"/> and
    /// <see cref="TransactionExecutionResult.Messages"/>. This profile is reserved for
    /// custom chains whose verifier implements the same declared-effects semantics.
    /// </summary>
    ExecutorDeclared = 0,

    /// <summary>
    /// Validate canonical receipt effects and derive system withdrawals and messages only
    /// from the pinned N4 native notification ABI.
    /// </summary>
    CanonicalNativeV1 = 1,
}

/// <summary>
/// Pluggable per-transaction executor. The reference implementation
/// (<see cref="ReferenceTransactionExecutor"/>) is a no-op stand-in that simply records the
/// transaction hash and produces a synthetic empty receipt. Production Neo N4 L2 deployments
/// wire this to the NeoVM2/RISC-V executor; legacy NeoVM compatibility can still use
/// <c>Neo.SmartContract.ApplicationEngine</c>.
/// </summary>
/// <remarks>
/// The split lives here so the batch-level Merkle / sealing logic can be exhaustively tested
/// without depending on a running Neo node. See SPEC.md for the determinism contract that any
/// implementation must satisfy.
/// </remarks>
public interface ITransactionExecutor
{
    /// <summary>
    /// Gets the effects profile enforced by <see cref="ReferenceBatchExecutor"/>.
    /// Custom executors default to executor-declared effects; production Neo N4 native
    /// executors must explicitly select <see cref="TransactionEffectsProfile.CanonicalNativeV1"/>.
    /// </summary>
    TransactionEffectsProfile EffectsProfile => TransactionEffectsProfile.ExecutorDeclared;

    /// <summary>
    /// Execute a single transaction against the current state, return its receipt.
    /// Implementations MUST be deterministic per the SPEC.md contract and MUST surface the
    /// executing L2 block's <paramref name="blockContext"/> index and timestamp through the
    /// engine's persisted block header (<c>Runtime.Block.Index</c> / <c>Runtime.Time</c>) —
    /// never the batch context's L1 finalized height or frozen first-block timestamp.
    /// </summary>
    /// <param name="serializedTx">Canonical Neo-serialized transaction bytes.</param>
    /// <param name="batchContext">Batch-level context (L1 finalized height, network…).</param>
    /// <param name="blockContext">The L2 block this transaction belongs to (doc.md §7.2).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<TransactionExecutionResult> ExecuteAsync(
        ReadOnlyMemory<byte> serializedTx,
        BatchBlockContext batchContext,
        L2BlockContext blockContext,
        CancellationToken cancellationToken = default);
}

/// <summary>Built-in Neo executors can run transactions decoded before any batch writes.</summary>
/// <remarks>See <c>doc.md</c> §7.2, §8.1 and §8.5.</remarks>
internal interface INeoTransactionExecutor : ITransactionExecutor
{
    IL2KeyValueStore State { get; }

    ValueTask<TransactionExecutionResult> ExecuteDecodedAsync(
        Transaction transaction, UInt256 expectedHash, BatchBlockContext batchContext, L2BlockContext blockContext,
        NeoBatchTransaction? batch, CancellationToken cancellationToken);

    // The Neo ID is cached. Writing through a nested signer or script buffer
    // can leave that cache unchanged, so reserialize after external callbacks.
    static void ValidateIdentity(Transaction transaction, UInt256 expectedHash, bool rehash)
    {
        if (!expectedHash.Equals(transaction.Hash)
            || (rehash && !expectedHash.Equals(Neo.Network.P2P.Helper.CalculateHash(transaction))))
            throw new InvalidOperationException("Execution adapter returned an inconsistent transaction hash");
    }

    static async ValueTask<TransactionExecutionResult> ExecuteSingleAsync(
        INeoTransactionExecutor executor, ReadOnlyMemory<byte> serializedTx,
        BatchBlockContext batchContext, L2BlockContext blockContext, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(batchContext);
        ArgumentNullException.ThrowIfNull(blockContext);

        Transaction transaction;
        try
        {
            transaction = TransactionHasher.Decode(serializedTx);
        }
        catch (ArgumentException ex)
        {
            // Standalone diagnostic calls retain their raw-byte failure receipt.
            // Batch execution rejects undecodable input before reaching this path.
            return TransactionExecutionResult.Failed(
                new UInt256(Crypto.Hash256(serializedTx.Span)), $"deserialize failed: {ex.Message}");
        }

        var expectedHash = new UInt256(transaction.Hash.GetSpan());
        return await executor.ExecuteDecodedAsync(
                transaction, expectedHash, batchContext.Snapshot(), blockContext, null, cancellationToken)
            .ConfigureAwait(false);
    }
}

/// <summary>
/// Output of a single transaction. Both successful and failed transactions return one of
/// these; failures get <see cref="Receipt.Success"/>=false and bubble back to the batch root.
/// </summary>
public sealed record TransactionExecutionResult
{
    internal static TransactionExecutionResult Failed(UInt256 hash, string reason, long gasConsumed = 0)
        => new()
        {
            Receipt = new Receipt
            {
                TxHash = hash,
                Success = false,
                GasConsumed = gasConsumed,
                StorageDeltaHash = UInt256.Zero,
                EventsHash = UInt256.Zero,
            },
            TxHash = hash,
            Withdrawals = [],
            Messages = [],
            FailureReason = reason,
        };

    /// <summary>The receipt produced.</summary>
    public required Receipt Receipt { get; init; }

    /// <summary>The canonical transaction hash (matches Neo's <c>Transaction.Hash</c>).</summary>
    public required UInt256 TxHash { get; init; }

    /// <summary>Withdrawals emitted during this transaction (added to the batch withdrawal tree).</summary>
    public required IReadOnlyList<WithdrawalRequest> Withdrawals { get; init; }

    /// <summary>L2 → L1 / L2 messages emitted during this transaction.</summary>
    public required IReadOnlyList<CrossChainMessage> Messages { get; init; }

    /// <summary>
    /// Canonical committed storage and event effects from the same source used to build
    /// <see cref="Receipt.StorageDeltaHash"/> and <see cref="Receipt.EventsHash"/>.
    /// Failed transactions always expose <see cref="CanonicalExecutionEffects.Empty"/>.
    /// </summary>
    /// <remarks>See <c>doc.md</c> §7.2, §7.3, and §8.1.</remarks>
    public CanonicalExecutionEffects Effects { get; init; } = CanonicalExecutionEffects.Empty;

    /// <summary>Deterministic diagnostic for a failed execution; <c>null</c> on success.</summary>
    /// <remarks>See <c>doc.md</c> §8.1 error handling.</remarks>
    public string? FailureReason { get; init; }
}
