using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Neo.Cryptography;
using Neo.Extensions;
using Neo.IO;
using Neo.L2.Executor.Effects;
using Neo.L2.Executor.Receipts;
using Neo.L2.Executor.State;
using Neo.L2.Persistence;
using Neo.Network.P2P.Payloads;
using Neo.Persistence;
using Neo.SmartContract;
using Neo.VM;

namespace Neo.L2.Executor;

/// <summary>
/// Legacy compatibility <see cref="ITransactionExecutor"/> that runs each transaction's
/// script through Neo's real <see cref="ApplicationEngine"/>. Neo N4 L2 production
/// execution uses NeoVM2/RISC-V; this executor is retained for N3-era NeoVM checks.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Genesis bootstrap requirement</strong>: <see cref="ApplicationEngine"/>'s
/// constructor reads <c>PolicyContract.GetExecFeeFactor</c> from the snapshot, which
/// requires the Neo native contracts to be initialized via the genesis-block
/// <c>OnPersist</c> flow. Legacy NeoVM compatibility chains do this once at
/// chain genesis (running an empty block through <c>NeoSystem</c>'s
/// <c>Blockchain.Initialize</c> path) and then persist the resulting state to the chain's
/// <see cref="IL2KeyValueStore"/>; subsequent batch executions reuse that state.
/// Operators wiring this executor MUST ensure their state store has gone through
/// genesis bootstrap before the first transaction runs.
/// </para>
/// </remarks>
/// <remarks>
/// <para>
/// The transaction bytes are deserialized as a Neo <see cref="Transaction"/>
/// (signers, witnesses, attributes, script). The script runs against an
/// <see cref="L2DataCacheAdapter"/>-wrapped snapshot of the operator-supplied
/// <see cref="IL2KeyValueStore"/>. State changes that the engine commits to its
/// data cache are flushed back to the underlying KV store on HALT; on FAULT,
/// the cache is dropped and no state changes persist (atomic-tx semantics).
/// </para>
/// <para>
/// This executor produces no withdrawals or messages on its own — those come
/// from contract notifications the operator's <see cref="INotificationCollector"/>
/// inspects. The default collector treats the receipt as effect-free (mirroring
/// <see cref="ReferenceTransactionExecutor"/>'s behavior); production deployments
/// wire a collector that decodes domain-specific events into withdrawals/messages.
/// </para>
/// </remarks>
public sealed class ApplicationEngineTransactionExecutor : ITransactionExecutor
{
    private const int MaxTrackedNonces = 100_000;
    private readonly IL2KeyValueStore _state;
    private readonly INotificationCollector _collector;
    private readonly ProtocolSettings _settings;
    private readonly long _gasLimit;
    private readonly HashSet<(UInt160 Sender, uint Nonce)> _consumedNonces = new();
    private readonly Queue<(UInt160 Sender, uint Nonce)> _nonceOrder = new();
    private readonly Lock _nonceGate = new();

    /// <inheritdoc />
    public TransactionEffectsProfile EffectsProfile => TransactionEffectsProfile.CanonicalNativeV1;

    /// <summary>
    /// Construct.
    /// </summary>
    /// <param name="state">L2 state KV store the engine reads/writes.</param>
    /// <param name="settings">
    /// Neo <see cref="ProtocolSettings"/> (network magic, native-contract
    /// addresses). Required — no fallback to avoid misconfigured deployments
    /// silently using the wrong network magic.
    /// </param>
    /// <param name="collector">
    /// Optional legacy projection for callers that consume
    /// <see cref="TransactionExecutionResult.Withdrawals"/> and
    /// <see cref="TransactionExecutionResult.Messages"/> directly. Batch commitments never
    /// trust this projection; they derive outbox records from canonical notifications.
    /// </param>
    /// <param name="gasLimit">
    /// Per-transaction gas budget in datoshi (Neo's smallest GAS unit).
    /// Default = <see cref="ApplicationEngine.TestModeGas"/>.
    /// </param>
    public ApplicationEngineTransactionExecutor(
        IL2KeyValueStore state,
        ProtocolSettings settings,
        INotificationCollector? collector = null,
        long gasLimit = ApplicationEngine.TestModeGas)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(settings);
        if (gasLimit <= 0)
            throw new ArgumentException("gasLimit must be positive", nameof(gasLimit));
        _state = state;
        _settings = settings;
        _collector = collector ?? NoEffectsCollector.Instance;
        _gasLimit = gasLimit;
    }

    /// <inheritdoc />
    public async ValueTask<TransactionExecutionResult> ExecuteAsync(
        ReadOnlyMemory<byte> serializedTx,
        BatchBlockContext batchContext,
        L2BlockContext blockContext,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(batchContext);
        ArgumentNullException.ThrowIfNull(blockContext);

        // Pre-hash the bytes — the receipt's TxHash field needs to match what the
        // batch sealer expects regardless of whether deserialization succeeds.
        var rawTxHash = new UInt256(Crypto.Hash256(serializedTx.Span));

        Transaction tx;
        try
        {
            tx = serializedTx.ToArray().AsSerializable<Transaction>();
        }
        catch (Exception ex)
        {
            // Malformed transaction — return a Failed receipt without running anything.
            // Same semantics as Neo's mempool reject.
            return Failed(rawTxHash, $"deserialize failed: {ex.Message}");
        }

        // Neo rejects a transaction once the executing height exceeds ValidUntilBlock. The L2
        // block this transaction belongs to is known exactly here, so the check is per-block;
        // the guest enforces the same obligation batch-wide against last_block.
        if (tx.ValidUntilBlock < blockContext.BlockIndex)
        {
            return Failed(tx.Hash,
                $"transaction expired: ValidUntilBlock={tx.ValidUntilBlock} < block {blockContext.BlockIndex}");
        }

        // Object-lifetime duplicate-nonce defense: (sender, nonce) pairs already seen by THIS
        // executor instance are rejected. It is neither batch-scoped nor durable — a host that
        // builds an executor per batch loses cross-batch detection, and a process-lifetime
        // executor retains one entry per distinct pair. The durable replay authorities are the
        // native contracts' state-backed per-(sourceChain, nonce) keys for inbox messages and
        // the committed transaction hashes recorded in the durable batch artifacts.
        var nonceKey = (tx.Sender, tx.Nonce);
        lock (_nonceGate)
        {
            if (!_consumedNonces.Add(nonceKey))
            {
                return Failed(tx.Hash, $"duplicate nonce: sender={tx.Sender}, nonce={tx.Nonce}");
            }
            _nonceOrder.Enqueue(nonceKey);
            while (_nonceOrder.Count > MaxTrackedNonces)
                _consumedNonces.Remove(_nonceOrder.Dequeue());
        }

        // Both ApplicationEngine and RISC-V stage mutations in the same read-through
        // transaction overlay. This keeps receipt effects and committed bytes sourced
        // from one immutable transition set.
        using var stateTransaction = new ExecutionStateTransaction(_state);
        var cache = new L2DataCacheAdapter(stateTransaction);
        var persistingBlock = BuildPersistingBlock(blockContext);

        ApplicationEngine engine;
        try
        {
            engine = ApplicationEngine.Run(
                tx.Script,
                cache,
                container: tx,
                persistingBlock: persistingBlock,
                settings: _settings,
                gas: _gasLimit);
        }
        catch (OperationCanceledException)
        {
            ReleaseNonceReservation(nonceKey);
            throw;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            ReleaseNonceReservation(nonceKey);
            throw;
        }
        catch (Exception ex)
        {
            // Engine construction itself can throw on a malformed script; treat as FAULT.
            return Failed(tx.Hash, $"engine setup failed: {ex.Message}");
        }

        using (engine)
        {
            if (engine.State != VMState.HALT)
            {
                return Failed(tx.Hash, engine.FaultException?.Message ?? "VM fault", engine.FeeConsumed);
            }

            try
            {
                // DataCache.Commit only stages into stateTransaction. Nothing reaches the
                // backing store until effects hashing and downstream collection succeed.
                cache.Commit();
                var effects = CanonicalExecutionEffects.Create(
                    stateTransaction.GetChanges(),
                    engine.Notifications.ToArray());
                var (withdrawals, messages) = await _collector
                    .CollectAsync(tx, effects.Notifications)
                    .ConfigureAwait(false);
                stateTransaction.Commit();

                return new TransactionExecutionResult
                {
                    Receipt = new Receipt
                    {
                        TxHash = tx.Hash,
                        Success = true,
                        GasConsumed = engine.FeeConsumed,
                        StorageDeltaHash = effects.StorageHash,
                        EventsHash = effects.EventsHash,
                    },
                    TxHash = tx.Hash,
                    Withdrawals = withdrawals,
                    Messages = messages,
                    Effects = effects,
                };
            }
            catch (OperationCanceledException)
            {
                stateTransaction.Rollback();
                ReleaseNonceReservation(nonceKey);
                throw;
            }
            catch (Exception ex)
            {
                stateTransaction.Rollback();
                return Failed(tx.Hash, $"effect commit failed: {ex.Message}", engine.FeeConsumed);
            }
        }
    }

    private void ReleaseNonceReservation((UInt160 Sender, uint Nonce) nonceKey)
    {
        lock (_nonceGate)
        {
            _consumedNonces.Remove(nonceKey);
        }
    }

    private static TransactionExecutionResult Failed(UInt256 hash, string reason, long gasConsumed = 0)
    {
        return new TransactionExecutionResult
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
            Withdrawals = Array.Empty<WithdrawalRequest>(),
            Messages = Array.Empty<CrossChainMessage>(),
            Effects = CanonicalExecutionEffects.Empty,
            FailureReason = reason,
        };
    }

    private static Block BuildPersistingBlock(L2BlockContext blockContext)
    {
        // ApplicationEngine needs a "persisting block" for execution context
        // (Runtime.Time, Runtime.Block.Index, etc.). We synthesize one from the L2 block this
        // transaction belongs to — the L2 block height + timestamp drive contract behavior,
        // never the batch context's L1 finalized height. Witness / merkle-root fields are zero
        // since this is an L2-internal block; an attacker can't fake them past the engine
        // because consensus-driven block validation isn't part of the script execution path.
        return new Block
        {
            Header = new Header
            {
                Index = checked((uint)blockContext.BlockIndex),
                Timestamp = blockContext.BlockTimestamp,
                MerkleRoot = UInt256.Zero,
                PrevHash = UInt256.Zero,
                NextConsensus = UInt160.Zero,
                Nonce = 0,
                Witness = new Witness
                {
                    InvocationScript = ReadOnlyMemory<byte>.Empty,
                    VerificationScript = ReadOnlyMemory<byte>.Empty,
                },
            },
            Transactions = Array.Empty<Transaction>(),
        };
    }
}

/// <summary>
/// Plug-in point for translating engine notifications into the L2's
/// <see cref="WithdrawalRequest"/> + <see cref="CrossChainMessage"/> sets.
/// This is a legacy convenience projection only. <see cref="ReferenceBatchExecutor"/> ignores
/// these returned records and derives committed outbox roots from canonical native notifications.
/// </summary>
public interface INotificationCollector
{
    /// <summary>
    /// Inspect <paramref name="notifications"/> and return any withdrawals +
    /// messages the L2 batch should record for this transaction.
    /// </summary>
    Task<(IReadOnlyList<WithdrawalRequest> withdrawals, IReadOnlyList<CrossChainMessage> messages)>
        CollectAsync(Transaction tx, IReadOnlyList<NotifyEventArgs> notifications);
}

/// <summary>Default <see cref="INotificationCollector"/> that produces no effects.</summary>
public sealed class NoEffectsCollector : INotificationCollector
{
    /// <summary>Singleton.</summary>
    public static NoEffectsCollector Instance { get; } = new();

    /// <inheritdoc />
    public Task<(IReadOnlyList<WithdrawalRequest> withdrawals, IReadOnlyList<CrossChainMessage> messages)>
        CollectAsync(Transaction tx, IReadOnlyList<NotifyEventArgs> notifications)
    {
        return Task.FromResult<(IReadOnlyList<WithdrawalRequest>, IReadOnlyList<CrossChainMessage>)>(
            (Array.Empty<WithdrawalRequest>(), Array.Empty<CrossChainMessage>()));
    }
}
