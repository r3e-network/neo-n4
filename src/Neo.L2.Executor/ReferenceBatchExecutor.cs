using Neo.L2.Batch;
using Neo.Network.P2P.Payloads;
using Neo.L2.Messaging;
using Neo.L2.Persistence;
using Neo.L2.State;

namespace Neo.L2.Executor;

/// <summary>
/// Reference batch executor: applies L1 messages, then transactions, then computes the four
/// per-batch Merkle roots plus the post-state root resolved via the injected
/// <see cref="IPostStateRootOracle"/>. Implements the execution-order and root-computation
/// portions of the proving spec (<see cref="IL2BatchExecutor"/>).
/// </summary>
/// <remarks>
/// See <c>doc.md</c> §7.3, §8.1 and the executor specification.
/// <para>
/// The built-in NeoVM and RISC-V executors validate the requested pre-state
/// root and stage a full batch against one private snapshot when used with
/// a state-backed oracle. The oracle and any active inbox processor must
/// support <see cref="IBatchStateBinding{T}"/> for the same atomic store.
/// Custom transaction executors own their state and rollback protocol. The
/// synthetic <see cref="DerivedPostStateRootOracle"/> cannot verify pre-state.
/// </para>
/// <para>
/// The behavior of <see cref="BatchExecutionResult.PostStateRoot"/> is determined entirely by
/// the injected oracle:
/// <list type="bullet">
///   <item><description><see cref="State.KeyedStateRootOracle"/> — production in-process
///     Neo-classic Merkle over the live <see cref="State.KeyedStateStore"/>. Used by the
///     devnet, the Phase 0–2 integration tests, and the custom-executor end-to-end test.</description></item>
///   <item><description><c>Neo.L2.Executor.MerkleStatePostStateRootOracle</c> — production
///     state-root oracle over an <see cref="IL2KeyValueStore"/>, used by
///     <c>UT_E2E_RealVM_FullStack</c> and the production batch flow.</description></item>
///   <item><description><see cref="DerivedPostStateRootOracle"/> — test fixture below
///     (deterministic XOR of pre-state ⊕ receipt-root ⊕ block-context-hash). For tests
///     that exercise the executor's plumbing without standing up a state store. NOT for
///     production use; the production oracles above are the canonical implementations.</description></item>
/// </list>
/// </para>
/// </remarks>
public sealed class ReferenceBatchExecutor : IL2BatchExecutor
{
    private readonly ITransactionExecutor _txExecutor;
    private readonly TransactionEffectsProfile _effectsProfile;
    private readonly IL1MessageProcessor? _l1Processor;
    private readonly IPostStateRootOracle _postStateRootOracle;

    /// <summary>Construct with required components.</summary>
    public ReferenceBatchExecutor(
        ITransactionExecutor txExecutor,
        IPostStateRootOracle postStateRootOracle,
        IL1MessageProcessor? l1Processor = null)
    {
        ArgumentNullException.ThrowIfNull(txExecutor);
        ArgumentNullException.ThrowIfNull(postStateRootOracle);
        _txExecutor = txExecutor;
        _effectsProfile = txExecutor.EffectsProfile;
        if (_effectsProfile is not TransactionEffectsProfile.ExecutorDeclared
            and not TransactionEffectsProfile.CanonicalNativeV1)
            throw new ArgumentOutOfRangeException(
                nameof(txExecutor),
                _effectsProfile,
                "ITransactionExecutor returned an unsupported effects profile");
        _postStateRootOracle = postStateRootOracle;
        _l1Processor = l1Processor;
    }

    /// <inheritdoc />
    public async ValueTask<BatchExecutionResult> ApplyBatchAsync(
        BatchExecutionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request.Transactions);
        ArgumentNullException.ThrowIfNull(request.L1MessagesConsumed);
        ArgumentNullException.ThrowIfNull(request.PreStateRoot);
        ArgumentNullException.ThrowIfNull(request.BlockContext);

        // Reject malformed requests before the inbox processor can modify state.
        var preStateRoot = new UInt256(request.PreStateRoot.GetSpan());
        var context = request.BlockContext.Snapshot();
        ChainIdValidator.ValidateL2(request.ChainId);
        ArgumentNullException.ThrowIfNull(request.BlockTimeline);
        var timeline = request.BlockTimeline.ToArray();
        var transactionCount = request.Transactions.Count;
        BlockTimelineValidator.Validate(timeline, transactionCount, blockContext: context);

        // Capture the complete transaction order before any stateful callback.
        // The canonical decoder already owns the script and witness buffers.
        var neo = _txExecutor as INeoTransactionExecutor;
        var decoded = neo is null ? null : new Transaction[transactionCount];
        var custom = neo is null ? new ReadOnlyMemory<byte>[transactionCount] : null;
        var captured = request.Transactions as BatchItems<ReadOnlyMemory<byte>>;
        for (var index = 0; index < transactionCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Both paths below take ownership of the bytes they keep. Read a
            // batch-owned item directly to avoid an intermediate public copy.
            var bytes = captured?.ReadOwned(index) ?? request.Transactions[index];
            if (decoded is null)
            {
                custom![index] = bytes.ToArray();
                continue;
            }
            try
            {
                decoded[index] = TransactionHasher.Decode(bytes);
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException($"Transactions[{index}] is not a canonical Neo transaction", ex);
            }
        }

        // Bindings and root computations can yield. Hold the submitted message
        // order and payload bytes independently of the caller across those awaits.
        var messages = request.L1MessagesConsumed.ToArray();
        if (messages.Length != 0 && _l1Processor is null)
            throw new InvalidOperationException(
                "A canonical IL1MessageProcessor is required for a non-empty L1 inbox");
        for (var index = 0; index < messages.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var message = messages[index] ?? throw new ArgumentException(
                $"L1MessagesConsumed[{index}] is null", nameof(request));
            if (request.L1MessagesConsumed is not BatchItems<CrossChainMessage>)
                messages[index] = message.Snapshot();
        }

        var inbox = messages.Length == 0 ? null : _l1Processor;
        using var batch = neo is null ? null : await NeoBatchTransaction.BeginAsync(
            neo.State, _postStateRootOracle, inbox, preStateRoot, context,
            cancellationToken).ConfigureAwait(false);

        // 1. Apply L1 messages first (per SPEC.md "Execution order" #1).
        var processor = batch is null ? inbox : batch.Inbox;
        if (processor is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await processor.ApplyBatchAsync(request.ChainId, messages, cancellationToken).ConfigureAwait(false);
        }

        // 2. Apply transactions in order, collecting receipts + side effects.
        var receipts = new MerkleTree.StreamingRoot(transactionCount);
        var transactions = new MerkleTree.StreamingRoot(transactionCount);
        var effects = new BatchEffects(request.ChainId);
        long totalGas = 0;

        // The cursor skips zero-transaction blocks. Each transaction must run
        // under the header of its own L2 block.
        var timelineCursor = -1;
        var remainingInBlock = 0;
        L2BlockContext? currentBlock = null;
        AdvanceBlockCursor();

        for (var index = 0; index < transactionCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var transaction = decoded?[index];
            // Callbacks can retain the decoded transaction and reuse mutable Neo
            // hashes. Compare with an independent ID and retain only owned leaves.
            var expectedHash = transaction is null ? null : new UInt256(transaction.Hash.GetSpan());
            var txContext = context.Snapshot();
            var execution = transaction is null
                ? _txExecutor.ExecuteAsync(custom![index], txContext, currentBlock!, cancellationToken)
                : neo!.ExecuteDecodedAsync(transaction, expectedHash!, txContext, currentBlock!, batch, cancellationToken);
            var result = await execution.ConfigureAwait(false)
                ?? throw new InvalidOperationException("ITransactionExecutor.ExecuteAsync returned null");
            ArgumentNullException.ThrowIfNull(result.Receipt);
            ArgumentNullException.ThrowIfNull(result.TxHash);
            if (!result.TxHash.Equals(result.Receipt.TxHash)
                || (expectedHash is not null && !expectedHash.Equals(result.TxHash)))
                throw new InvalidOperationException($"Transactions[{index}] returned an inconsistent transaction hash");
            if (result.Receipt.GasConsumed < 0)
                throw new InvalidDataException("Receipt gas consumed cannot be negative");
            AppendCommitments(transactions, receipts, result);
            try
            {
                totalGas = checked(totalGas + result.Receipt.GasConsumed);
            }
            catch (OverflowException exception)
            {
                throw new InvalidDataException("Batch gas total overflows Int64", exception);
            }

            // Advance the per-block cursor unconditionally — a failed transaction still executed
            // under its block's header, and the effect paths below `continue` past this point.
            remainingInBlock--;
            if (remainingInBlock == 0) AdvanceBlockCursor();

            if (_effectsProfile == TransactionEffectsProfile.CanonicalNativeV1)
                ValidateCanonicalNativeEffects(result);

            // Per L2 semantics, a failed transaction reverts all its state changes —
            // including emitted withdrawals and L2-side cross-chain messages. The
            // ITransactionExecutor contract should already filter these on the executor
            // side, but enforce it at the batch level too as defense in depth: a buggy
            // executor that leaks effects from a failed tx would silently produce a
            // withdrawal-tree / outbox commitment that doesn't match the (correct)
            // ReceiptRoot, surfacing only at L1 settlement when the inclusion proof
            // for the leaked withdrawal is checked against the user's actual state.
            if (!result.Receipt.Success) continue;

            if (_effectsProfile == TransactionEffectsProfile.CanonicalNativeV1)
            {
                var canonical = CanonicalNativeEffectsAdapter.Derive(request.ChainId, result.Effects);
                foreach (var withdrawal in canonical.Withdrawals)
                    effects.AddWithdrawal(withdrawal);
                foreach (var message in canonical.Messages)
                    effects.AddNativeMessage(message);
                continue;
            }

            effects.AddDeclared(result);
        }

        // 3. Compute the four batch-level roots.
        var txRoot = transactions.Finish();
        var receiptRoot = receipts.Finish();

        // 4. Bind the root and the final atomic publication to exactly the same state.
        batch?.Freeze();
        var postStateRoot = await (batch?.Oracle ?? _postStateRootOracle)
            .ResolveAsync(preStateRoot, new UInt256(receiptRoot.GetSpan()), context, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("IPostStateRootOracle returned a null post-state root");

        var batchResult = new BatchExecutionResult
        {
            PostStateRoot = new UInt256(postStateRoot.GetSpan()),
            ReceiptRoot = receiptRoot,
            WithdrawalRoot = effects.WithdrawalRoot,
            L2ToL1MessageRoot = effects.L2ToL1Root,
            L2ToL2MessageRoot = effects.L2ToL2Root,
            TxRoot = txRoot,
            GasConsumed = totalGas,
        };
        batch?.Commit(cancellationToken);
        return batchResult;

        // Position the cursor on the next block that hosts transactions. With the timeline
        // validated (counts sum to the transaction count, all counts non-negative), any
        // remaining transaction finds a non-exhausted entry with a positive count.
        void AdvanceBlockCursor()
        {
            while (timelineCursor + 1 < timeline.Length)
            {
                timelineCursor++;
                var next = timeline[timelineCursor];
                if (next.TransactionCount == 0) continue;
                currentBlock = new L2BlockContext
                {
                    BlockIndex = next.BlockIndex,
                    BlockTimestamp = next.BlockTimestamp,
                };
                remainingInBlock = next.TransactionCount;
                return;
            }
            currentBlock = null;
        }
    }

    private static void AppendCommitments(
        MerkleTree.StreamingRoot transactions, MerkleTree.StreamingRoot receipts, TransactionExecutionResult result)
    {
        Span<byte> hash = stackalloc byte[UInt256.Length];
        result.Receipt.WriteHash(hash);
        receipts.Append(hash);
        transactions.Append(result.TxHash.GetSpan());
    }

    private static void ValidateCanonicalNativeEffects(TransactionExecutionResult result)
    {
        if (result.Effects is null)
            throw new InvalidOperationException(
                $"ITransactionExecutor returned null canonical effects for tx {result.TxHash}");
        if (result.Effects.StorageChanges is null || result.Effects.Events is null)
            throw new InvalidOperationException(
                $"ITransactionExecutor returned incomplete canonical effects for tx {result.TxHash}");

        if (!result.Receipt.Success &&
            (result.Effects.StorageChanges.Count != 0 || result.Effects.Events.Count != 0))
            throw new InvalidOperationException($"FAULT transaction {result.TxHash} returned canonical effects");

        var storageHash = Effects.CanonicalEffectsHasher.HashStorage(result.Effects.StorageChanges);
        var eventsHash = Effects.CanonicalEffectsHasher.HashEvents(result.Effects.Events);
        if (!Equals(result.Effects.StorageHash, storageHash)
            || !Equals(result.Effects.EventsHash, eventsHash)
            || !Equals(result.Receipt.StorageDeltaHash, result.Effects.StorageHash)
            || !Equals(result.Receipt.EventsHash, result.Effects.EventsHash))
            throw new InvalidOperationException(
                $"ITransactionExecutor canonical effects do not match receipt {result.TxHash}");
    }

    // Most batches carry neither payouts nor messages. Keep their empty roots
    // independent without allocating trees, locks or nonce sets for those batches.
    private struct BatchEffects(uint chainId)
    {
        private WithdrawalTree? _withdrawals;
        private L2Outbox? _outbox;
        private HashSet<(UInt160 Sender, ulong Nonce)>? _nativeNonces;
        private L2Outbox Outbox => _outbox ??= new L2Outbox(chainId);

        public readonly UInt256 WithdrawalRoot => _withdrawals?.Root ?? new UInt256();
        public readonly UInt256 L2ToL1Root => _outbox?.L2ToL1Root ?? new UInt256();
        public readonly UInt256 L2ToL2Root => _outbox?.L2ToL2Root ?? new UInt256();

        public void AddWithdrawal(WithdrawalRequest withdrawal)
            => (_withdrawals ??= new WithdrawalTree(chainId)).Add(withdrawal);

        public void AddNativeMessage(CrossChainMessage message)
        {
            _nativeNonces ??= [];
            if (!_nativeNonces.Add((message.Sender, message.Nonce)))
                throw new InvalidDataException(
                    $"Duplicate outbound message nonce {message.Nonce} for sender {message.Sender} in batch");
            Outbox.Add(message);
        }

        public void AddDeclared(TransactionExecutionResult result)
        {
            var withdrawals = result.Withdrawals
                ?? throw new InvalidOperationException(
                    $"ITransactionExecutor returned null result.Withdrawals for tx {result.TxHash}");
            var messages = result.Messages
                ?? throw new InvalidOperationException(
                    $"ITransactionExecutor returned null result.Messages for tx {result.TxHash}");

            for (var index = 0; index < withdrawals.Count; index++)
            {
                var withdrawal = withdrawals[index]
                    ?? throw new InvalidOperationException(
                        $"ITransactionExecutor returned null result.Withdrawals[{index}] for tx {result.TxHash}");
                AddWithdrawal(withdrawal);
            }
            for (var index = 0; index < messages.Count; index++)
            {
                var message = messages[index]
                    ?? throw new InvalidOperationException(
                        $"ITransactionExecutor returned null result.Messages[{index}] for tx {result.TxHash}");
                Outbox.Add(message);
            }
        }
    }
}

/// <summary>
/// Pluggable interface for resolving the post-batch state root. Production implementations
/// (<see cref="State.KeyedStateRootOracle"/> in-process, <c>MerkleStatePostStateRootOracle</c>
/// over an <see cref="IL2KeyValueStore"/>) walk the actual state tree after
/// all batch writes have been applied. <see cref="DerivedPostStateRootOracle"/> below is a
/// test-only XOR fixture.
/// </summary>
public interface IPostStateRootOracle
{
    /// <summary>Compute the post-state root after applying the batch.</summary>
    ValueTask<UInt256> ResolveAsync(
        UInt256 preStateRoot,
        UInt256 receiptRoot,
        BatchBlockContext blockContext,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Test fixture: derives postStateRoot deterministically from
/// <c>preStateRoot ⊕ receiptRoot ⊕ blockContextHash</c>. Useful for
/// <see cref="ReferenceBatchExecutor"/> plumbing tests that don't need to stand up a real
/// <see cref="State.KeyedStateStore"/> / <see cref="IL2KeyValueStore"/>.
/// Production deployments inject <see cref="State.KeyedStateRootOracle"/> (in-process) or
/// <c>MerkleStatePostStateRootOracle</c> (state-store-backed) — both produce real Merkle
/// commitments over the live state and match the on-chain
/// <c>SettlementManager.VerifyStateLeafWithProof</c> reconstructor byte-for-byte.
/// </summary>
public sealed class DerivedPostStateRootOracle : IPostStateRootOracle
{
    /// <inheritdoc />
    public ValueTask<UInt256> ResolveAsync(
        UInt256 preStateRoot,
        UInt256 receiptRoot,
        BatchBlockContext blockContext,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Defense-in-depth: UInt256 is a reference type; null would NRE inside GetSpan()
        // with no link to the caller. Same iter-156 hashing-primitive pattern applied to
        // StateRootCalculator. (HashBlockContext also null-guards blockContext, but
        // blockContext == null surfaces as a clearer message here.)
        ArgumentNullException.ThrowIfNull(preStateRoot);
        ArgumentNullException.ThrowIfNull(receiptRoot);
        ArgumentNullException.ThrowIfNull(blockContext);
        var ctxHash = StateRootCalculator.HashBlockContext(blockContext);
        Span<byte> buf = stackalloc byte[32];
        var pre = preStateRoot.GetSpan();
        var rec = receiptRoot.GetSpan();
        var ctx = ctxHash.GetSpan();
        for (var i = 0; i < 32; i++)
            buf[i] = (byte)(pre[i] ^ rec[i] ^ ctx[i]);
        return new ValueTask<UInt256>(new UInt256(buf));
    }
}

/// <summary>
/// Pluggable interface for applying inbound L1 messages on the L2 side. Production wires this
/// to <c>L2MessageContract</c> + <c>L2BridgeContract</c>; test projects provide a no-op
/// fake when the L1-side mechanics aren't under test.
/// </summary>
public interface IL1MessageProcessor
{
    /// <summary>Atomically apply the ordered L1 → L2 inbox for one batch.</summary>
    ValueTask ApplyBatchAsync(
        uint chainId,
        IReadOnlyList<CrossChainMessage> messages,
        CancellationToken cancellationToken = default);
}
