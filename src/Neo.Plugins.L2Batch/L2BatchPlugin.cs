using System;
using System.Linq;
using System.Threading;
using Neo.Extensions;
using Neo.Extensions.IO;
using Neo.L2;
using Neo.L2.Batch;
using Neo.L2.Bridge;
using Neo.L2.ForcedInclusion;
using Neo.L2.Messaging;
using Neo.L2.Telemetry;
using Neo.Ledger;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Native;

namespace Neo.Plugins.L2;

/// <summary>
/// Listens to the local Neo 4 chain's <c>Blockchain.Committed</c> event and accumulates work
/// into an in-progress <c>L2Batch</c>. When the configured size, count, or age
/// thresholds trip, the plugin seals the exact execution inputs into a <see cref="SealedBatch"/>,
/// publishes it via <see cref="OnBatchSealed"/>, and starts a fresh batch.
/// </summary>
/// <remarks>
/// See doc.md §7.2 (Batcher) and §15.1 / §15.2 (transaction + deposit flow). This plugin owns
/// the batcher's lifecycle but does NOT submit batches to NeoHub — that is
/// <c>L2SettlementPlugin</c>'s job. SharedBridge deposits and canonical router calls are
/// reserved into each batch and permanently confirmed only after durable seal persistence
/// succeeds. Failed persistence releases reservations; startup reconciles source state from
/// committed artifacts before accepting new blocks. The actual seal logic lives on
/// <see cref="BatchSealer"/> so it can be unit-tested without a Neo node.
/// </remarks>
public sealed class L2BatchPlugin : Plugin
{
    private readonly Lock _gate = new();
    private L2BatchSettings _settings = new();
    private IL2Metrics _metrics = NoOpMetrics.Instance;
    private BatchSealer? _sealer;
    private ISealedBatchSink? _sink;
    private Func<int, IReadOnlyList<CrossChainMessage>>? _l1MessageDrain;
    private Func<uint>? _l1FinalizedHeight;
    private Func<UInt256>? _sequencerCommitteeHash;
    private IForcedInclusionSource? _forcedInclusionSource;
    private ISharedBridgeDepositSource? _depositSource;
    private IMessageRouter? _messageRouter;

    /// <summary>Emitted after a sealed batch has been durably accepted by the configured sink.</summary>
    public event EventHandler<SealedBatch>? OnBatchSealed;

    /// <summary>
    /// Wire a metrics sink. The plugin's <see cref="BatchSealer"/> emits
    /// <c>l2.batch.sealed</c>, <c>l2.batch.seal_latency_ms</c>, and <c>l2.batch.tx_count</c>
    /// against this sink. Defaults to <see cref="NoOpMetrics"/>.
    /// Swaps the sink in-place on the existing sealer so batch-numbering / state-root /
    /// in-progress-builder state survives a re-wire.
    /// </summary>
    public void WithMetrics(IL2Metrics metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        using (_gate.EnterScope())
        {
            _metrics = metrics;
            _sealer?.WithMetrics(metrics);
        }
    }

    /// <summary>
    /// Wire real L1 inbox and block-context sources. Must be called before the first block is
    /// observed so an in-progress batch cannot mix input providers.
    /// </summary>
    public void WithSealingInputs(
        Func<int, IReadOnlyList<CrossChainMessage>> l1MessageDrain,
        Func<uint> l1FinalizedHeight,
        Func<UInt256> sequencerCommitteeHash)
    {
        ArgumentNullException.ThrowIfNull(l1MessageDrain);
        ArgumentNullException.ThrowIfNull(l1FinalizedHeight);
        ArgumentNullException.ThrowIfNull(sequencerCommitteeHash);
        using (_gate.EnterScope())
            WithSealingInputsLocked(l1MessageDrain, l1FinalizedHeight, sequencerCommitteeHash);
    }

    private void WithSealingInputsLocked(
        Func<int, IReadOnlyList<CrossChainMessage>> l1MessageDrain,
        Func<uint> l1FinalizedHeight,
        Func<UInt256> sequencerCommitteeHash)
    {
        if (_sealer is not null)
            throw new InvalidOperationException(
                "sealing inputs must be wired before the first block");
        _l1MessageDrain = l1MessageDrain;
        _l1FinalizedHeight = l1FinalizedHeight;
        _sequencerCommitteeHash = sequencerCommitteeHash;
    }

    /// <summary>
    /// Wire the SharedBridge deposit source. When sealing inputs have not yet been set, a
    /// deposit-only drain is installed automatically (Scan then Drain at seal time). Prefer
    /// <see cref="WireL1MessageInbox"/> when MessageRouter traffic is also present.
    /// </summary>
    public void WithDepositSource(ISharedBridgeDepositSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        using (_gate.EnterScope())
            WithDepositSourceLocked(source);
    }

    private void WithDepositSourceLocked(ISharedBridgeDepositSource source)
    {
        if (_sealer is not null)
            throw new InvalidOperationException(
                "deposit source must be wired before the first block");
        if (_settings.ChainId != 0 && source.ChainId != _settings.ChainId)
            throw new InvalidOperationException(
                "deposit source chain differs from batch settings");
        if (_depositSource is not null && !ReferenceEquals(_depositSource, source))
            throw new InvalidOperationException("a SharedBridge deposit source is already wired");
        _depositSource = source;
        if (_l1MessageDrain is null
            && _l1FinalizedHeight is not null
            && _sequencerCommitteeHash is not null)
        {
            _l1MessageDrain = L1MessageDrain.FromDeposits(source);
        }
    }

    /// <summary>
    /// Compose the production L1 inbox: SharedBridge deposits and/or MessageRouter traffic,
    /// plus block-context providers. Deposit drains call <c>ScanAsync</c> then <c>Drain</c>
    /// so finalized L1 deposits are discovered at seal time. Both source families confirm
    /// only after durable seal persistence (see <see cref="PersistAndAcknowledgeLocked"/>).
    /// </summary>
    public void WireL1MessageInbox(
        uint chainId,
        Func<uint> l1FinalizedHeight,
        Func<UInt256> sequencerCommitteeHash,
        ISharedBridgeDepositSource? deposits = null,
        IMessageRouter? messageRouter = null)
    {
        ChainIdValidator.ValidateL2(chainId);
        ArgumentNullException.ThrowIfNull(l1FinalizedHeight);
        ArgumentNullException.ThrowIfNull(sequencerCommitteeHash);
        if (deposits is null && messageRouter is null)
            throw new ArgumentException(
                "at least one of deposits or messageRouter is required",
                nameof(deposits));
        if (deposits is not null && deposits.ChainId != chainId)
            throw new ArgumentException(
                $"deposit source chain {deposits.ChainId} differs from {chainId}",
                nameof(deposits));
        using (_gate.EnterScope())
        {
            if (_settings.ChainId != 0 && _settings.ChainId != chainId)
                throw new InvalidOperationException(
                    "L1 inbox chain differs from batch settings");

            var sources = new List<(Func<int, IReadOnlyList<CrossChainMessage>> Drain, Action<IReadOnlyList<CrossChainMessage>>? Rollback)>();
            if (deposits is not null)
            {
                WithDepositSourceLocked(deposits);
                sources.Add((
                    L1MessageDrain.FromDeposits(deposits),
                    messages => deposits.ReleaseReservations(messages.Where(IsDeposit).Select(m => m.Nonce))));
            }
            if (messageRouter is not null)
            {
                if (_messageRouter is not null && !ReferenceEquals(_messageRouter, messageRouter))
                    throw new InvalidOperationException("a MessageRouter is already wired");
                _messageRouter = messageRouter;
                sources.Add((
                    L1MessageDrain.FromRouter(messageRouter, chainId),
                    messages => messageRouter.ReleaseL1MessageReservations(messages.Where(IsRouterCall).ToArray())));
            }

            WithSealingInputsLocked(
                L1MessageDrain.CombineWithRollback(sources.ToArray()),
                l1FinalizedHeight,
                sequencerCommitteeHash);
        }
    }

    /// <summary>
    /// Configured L2 chain id from batch plugin settings (0 when unset / test mode).
    /// Distinct from runtime host <c>ChainId</c> when operators misconfigure plugins.
    /// </summary>
    public uint ConfiguredChainId => _settings.ChainId;

    /// <summary>Currently wired SharedBridge deposit source, if any.</summary>
    public ISharedBridgeDepositSource? DepositSource => _depositSource;

    /// <summary>
    /// Currently wired MessageRouter, if any. Production hosts use this to record finalized
    /// message proofs (<c>RecordFinalizedProof</c> / <c>RecordFinalized</c>) after settlement.
    /// </summary>
    public IMessageRouter? MessageRouter => _messageRouter;

    /// <summary>
    /// Currently wired forced-inclusion read source, if any (set by
    /// <see cref="WithForcedInclusionSource"/> / production WireProduction inbox wiring).
    /// </summary>
    public IForcedInclusionSource? ForcedInclusionSource => _forcedInclusionSource;

    /// <summary>True when a SharedBridge deposit source is wired on the batcher.</summary>
    public bool HasDepositSource => _depositSource is not null;

    /// <summary>True when a MessageRouter is wired on the batcher.</summary>
    public bool HasMessageRouter => _messageRouter is not null;

    /// <summary>True when a forced-inclusion source is wired on the batcher.</summary>
    public bool HasForcedInclusionSource => _forcedInclusionSource is not null;

    /// <summary>
    /// Max forced-inclusion entries per sealed batch
    /// (<see cref="BatchSealer.MaxForcedTransactionsPerBatch"/>).
    /// </summary>
    public int MaxForcedTransactionsPerBatch => BatchSealer.MaxForcedTransactionsPerBatch;

    /// <summary>
    /// Max L1 inbox messages consumed per sealed batch
    /// (<see cref="BatchSealer.MaxL1MessagesPerBatch"/>).
    /// </summary>
    public int MaxL1MessagesPerBatch => BatchSealer.MaxL1MessagesPerBatch;

    /// <summary>
    /// True after <see cref="WithSealedBatchSink"/> has installed the durable settlement sink
    /// (e.g. via <c>L2SettlementPlugin.WireProduction</c>).
    /// </summary>
    public bool HasSealedBatchSink { get { using (_gate.EnterScope()) return _sink is not null; } }

    /// <summary>
    /// Next L2 block index required for a continuous hand-off after
    /// <see cref="WithSealedBatchSink"/>, or null when the sealer is not yet restored.
    /// </summary>
    public ulong? NextExpectedBlock { get { using (_gate.EnterScope()) return _sealer?.NextExpectedBlock; } }

    /// <summary>
    /// True when a sealed batch is awaiting durable persistence / acknowledgement
    /// (<see cref="BatchSealer.PendingBatch"/>).
    /// </summary>
    public bool HasPendingSealedBatch { get { using (_gate.EnterScope()) return _sealer?.PendingBatch is not null; } }

    /// <summary>
    /// Sealed batch awaiting durable persistence, or null when none is pending.
    /// </summary>
    public SealedBatch? PendingSealedBatch { get { using (_gate.EnterScope()) return _sealer?.PendingBatch; } }

    /// <summary>
    /// Pending sealed batch number, or null when none is pending.
    /// </summary>
    public ulong? PendingSealedBatchNumber { get { using (_gate.EnterScope()) return _sealer?.PendingBatch?.BatchNumber; } }

    /// <summary>
    /// Last L2 block of the pending sealed batch, or null when none is pending.
    /// </summary>
    public ulong? PendingSealedBatchLastBlock { get { using (_gate.EnterScope()) return _sealer?.PendingBatch?.LastBlock; } }

    /// <summary>
    /// Whether the batch plugin is enabled in settings (disabled plugins no-op block hand-off).
    /// </summary>
    public bool IsEnabled => _settings.Enabled;

    /// <summary>
    /// Configured max L2 blocks per sealed batch
    /// (<see cref="L2BatchSettings.MaxBlocksPerBatch"/>).
    /// </summary>
    public int MaxBlocksPerBatch => _settings.MaxBlocksPerBatch;

    /// <summary>
    /// Configured max transactions per sealed batch
    /// (<see cref="L2BatchSettings.MaxTransactionsPerBatch"/>).
    /// </summary>
    public int MaxTransactionsPerBatch => _settings.MaxTransactionsPerBatch;

    /// <summary>
    /// Configured max open-batch age in milliseconds
    /// (<see cref="L2BatchSettings.MaxBatchAgeMillis"/>).
    /// </summary>
    public int MaxBatchAgeMillis => _settings.MaxBatchAgeMillis;

    /// <summary>
    /// True when a batch is currently being accumulated
    /// (<see cref="BatchSealer.HasOpenBatch"/>).
    /// </summary>
    public bool HasOpenBatch { get { using (_gate.EnterScope()) return _sealer?.HasOpenBatch ?? false; } }

    /// <summary>
    /// Wall-clock age of the open batch in milliseconds, or null when none is open
    /// (<see cref="BatchSealer.OpenBatchAgeMillis"/>).
    /// </summary>
    public long? OpenBatchAgeMillis { get { using (_gate.EnterScope()) return _sealer?.OpenBatchAgeMillis; } }

    /// <summary>
    /// True when the open batch is at or past <see cref="MaxBatchAgeMillis"/>
    /// (<see cref="BatchSealer.IsOpenBatchPastMaxAge"/>).
    /// </summary>
    public bool IsOpenBatchPastMaxAge { get { using (_gate.EnterScope()) return _sealer?.IsOpenBatchPastMaxAge ?? false; } }

    /// <summary>
    /// Transaction count in the open batch, or 0 when none is open
    /// (<see cref="BatchSealer.InProgressTxCount"/>).
    /// </summary>
    public int InProgressTxCount { get { using (_gate.EnterScope()) return _sealer?.InProgressTxCount ?? 0; } }

    /// <summary>
    /// First L2 block in the open batch, or null when none is open
    /// (<see cref="BatchSealer.OpenBatchFirstBlock"/>).
    /// </summary>
    public ulong? OpenBatchFirstBlock { get { using (_gate.EnterScope()) return _sealer?.OpenBatchFirstBlock; } }

    /// <summary>
    /// Last L2 block in the open batch, or null when none is open
    /// (<see cref="BatchSealer.OpenBatchLastBlock"/>).
    /// </summary>
    public ulong? OpenBatchLastBlock { get { using (_gate.EnterScope()) return _sealer?.OpenBatchLastBlock; } }

    /// <summary>
    /// Block count in the open batch
    /// (<see cref="BatchSealer.OpenBatchBlockCount"/>).
    /// </summary>
    public int OpenBatchBlockCount { get { using (_gate.EnterScope()) return _sealer?.OpenBatchBlockCount ?? 0; } }

    /// <summary>
    /// L1 messages consumed into the open batch
    /// (<see cref="BatchSealer.OpenBatchL1MessageCount"/>).
    /// </summary>
    public int OpenBatchL1MessageCount { get { using (_gate.EnterScope()) return _sealer?.OpenBatchL1MessageCount ?? 0; } }

    /// <summary>
    /// L2→L1 messages staged in the open batch
    /// (<see cref="BatchSealer.OpenBatchL2ToL1MessageCount"/>).
    /// </summary>
    public int OpenBatchL2ToL1MessageCount { get { using (_gate.EnterScope()) return _sealer?.OpenBatchL2ToL1MessageCount ?? 0; } }

    /// <summary>
    /// L2→L2 messages staged in the open batch
    /// (<see cref="BatchSealer.OpenBatchL2ToL2MessageCount"/>).
    /// </summary>
    public int OpenBatchL2ToL2MessageCount { get { using (_gate.EnterScope()) return _sealer?.OpenBatchL2ToL2MessageCount ?? 0; } }

    /// <summary>
    /// Forced-inclusion entries staged in the open batch
    /// (<see cref="BatchSealer.OpenBatchForcedInclusionCount"/>).
    /// </summary>
    public int OpenBatchForcedInclusionCount { get { using (_gate.EnterScope()) return _sealer?.OpenBatchForcedInclusionCount ?? 0; } }

    /// <summary>
    /// Withdrawals staged in the open batch
    /// (<see cref="BatchSealer.OpenBatchWithdrawalCount"/>).
    /// </summary>
    public int OpenBatchWithdrawalCount { get { using (_gate.EnterScope()) return _sealer?.OpenBatchWithdrawalCount ?? 0; } }

    /// <summary>
    /// Last batch number that completed durable persist + acknowledgement
    /// (<see cref="BatchSealer.LastAcknowledgedBatchNumber"/>).
    /// </summary>
    public ulong LastAcknowledgedBatchNumber { get { using (_gate.EnterScope()) return _sealer?.LastAcknowledgedBatchNumber ?? 0UL; } }

    /// <summary>
    /// Last L2 block covered by the last acknowledged batch
    /// (<see cref="BatchSealer.LastAcknowledgedBlock"/>).
    /// </summary>
    public ulong LastAcknowledgedBlock { get { using (_gate.EnterScope()) return _sealer?.LastAcknowledgedBlock ?? 0UL; } }

    /// <summary>
    /// Batch number that will be assigned to the next sealed batch
    /// (<see cref="BatchSealer.NextBatchNumber"/>).
    /// </summary>
    public ulong NextBatchNumber { get { using (_gate.EnterScope()) return _sealer?.NextBatchNumber ?? 1UL; } }

    /// <summary>
    /// Wire the L1 forced-inclusion read source. The durable settlement sink remains the
    /// reservation source of truth; this method never calls
    /// <see cref="IForcedInclusionSource.ConfirmConsumedAsync"/>.
    /// </summary>
    public void WithForcedInclusionSource(IForcedInclusionSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        using (_gate.EnterScope())
        {
            if (_sealer is not null)
                throw new InvalidOperationException(
                    "forced-inclusion source must be wired before the first block");
            if (_settings.ChainId != 0 && source.ChainId != _settings.ChainId)
                throw new InvalidOperationException(
                    "forced-inclusion source chain differs from batch settings");
            _forcedInclusionSource = source;
        }
    }

    /// <summary>
    /// Wire the single durable execution/DA/witness sink. A production batch is not acknowledged
    /// until this sink returns a validated post-state root.
    /// </summary>
    public void WithSealedBatchSink(ISealedBatchSink sink, uint chainId)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ChainIdValidator.ValidateL2(chainId);
        using (_gate.EnterScope())
        {
            if (_sink is not null && !ReferenceEquals(_sink, sink))
                throw new InvalidOperationException("a sealed-batch sink is already wired");
            if (_sink is not null) return;
            if (_sealer is not null)
                throw new InvalidOperationException(
                    "sealed-batch sink must be wired before the first block");
            if (_settings.ChainId != 0 && _settings.ChainId != chainId)
                throw new InvalidOperationException(
                    "sealed-batch sink chain differs from batch settings");
            if (_forcedInclusionSource is not null
                && _forcedInclusionSource.ChainId != chainId)
                throw new InvalidOperationException(
                    "forced-inclusion source chain differs from sealed-batch sink");

            // Offline-safe restore: durable local artifacts only. Do not call
            // GetLatestCheckpointAsync here — production settlement refreshes L1 lifecycle
            // (funded RPC) and would fail closed offline after soft settlement backfill.
            var checkpoint = sink.GetLatestDurableCheckpointAsync()
                .AsTask().GetAwaiter().GetResult();
            var initialStateRoot = checkpoint is null
                ? sink.GetInitialStateRootAsync().AsTask().GetAwaiter().GetResult()
                : checkpoint.PostStateRoot;
            ArgumentNullException.ThrowIfNull(initialStateRoot);
            var sealer = CreateSealer(chainId, initialStateRoot);
            sealer.RestoreCheckpoint(checkpoint);
            RestoreDurableL1Messages(sink, chainId);
            _sink = sink;
            _sealer = sealer;
        }
    }

    /// <summary>Remove a previously wired sink during orderly plugin shutdown.</summary>
    public void RemoveSealedBatchSink(ISealedBatchSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        using (_gate.EnterScope())
        {
            if (ReferenceEquals(_sink, sink)) _sink = null;
        }
    }

    /// <inheritdoc />
    public override string Name => "L2BatchPlugin";

    /// <inheritdoc />
    public override string Description =>
        "Seals immutable L2 execution batches for the Neo Elastic Network.";

    /// <summary>
    /// The core's default policy for a commit-handler exception is StopNode, which turns a
    /// transient sink/executor fault inside this plugin into a chain-wide outage. This plugin
    /// stops itself instead: the core marks it stopped, the chain keeps importing blocks, and
    /// the pending sealed batch survives for operator retry.
    /// </summary>
    protected override UnhandledExceptionPolicy ExceptionPolicy => UnhandledExceptionPolicy.StopPlugin;

    /// <summary>Plugin failure policy applied by the core dispatch (diagnostics / tests).</summary>
    internal UnhandledExceptionPolicy CommittedExceptionPolicy => ExceptionPolicy;

    /// <summary>Construct and register the block-commit handler.</summary>
    public L2BatchPlugin()
    {
        Blockchain.Committed += OnBlockCommitted;
    }

    internal L2BatchPlugin(L2BatchSettings settings) : this()
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    /// <summary>
    /// Host composition factory: preload batch thresholds and chain id from a chain
    /// working directory (<c>init-l2</c> / <c>--from-deploy-report</c>) without the Neo
    /// plugin config loader.
    /// </summary>
    /// <remarks>
    /// Prefer this over the parameterless constructor when wiring settlement
    /// <c>WireProductionFromLayout</c> outside Neo.CLI so seal-time chain-id checks
    /// match the settlement plugin.
    /// </remarks>
    public static L2BatchPlugin CreateFromChainDirectory(string chainDirectory)
        => new(L2BatchSettings.FromChainDirectory(chainDirectory));

    /// <summary>Loaded batch settings (host composition / tests).</summary>
    internal L2BatchSettings Settings => _settings;

    /// <inheritdoc />
    /// <remarks>
    /// neo-project/neo master sealed the public <c>Dispose()</c> and routes cleanup through
    /// the standard <c>Dispose(bool disposing)</c> hook. Override that instead so the
    /// Blockchain.Committed handler is unsubscribed deterministically.
    /// </remarks>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Blockchain.Committed -= OnBlockCommitted;
        }
        base.Dispose(disposing);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Settings are read once here; batch-threshold changes require a node restart. The core's
    /// config watcher never re-invokes <c>Configure</c> — on a config-file change it logs
    /// "please restart node" — and the live <c>_sealer</c> keeps the settings it was built
    /// with, since recreating it would discard batch-numbering state and the in-progress
    /// builder.
    /// </remarks>
    protected override void Configure()
    {
        _settings = L2BatchSettings.From(GetConfiguration());
    }

    /// <summary>Block-commit hook — entry point for batch accumulation.</summary>
    private void OnBlockCommitted(NeoSystem system, Block block)
    {
        if (block is null) return;
        ProcessCommittedEvent(() => RecoverAndProcessCommittedBlocks(system, block));
    }

    /// <summary>
    /// Run one block-commit's work under the plugin's failure policy: count the failure, retry
    /// the pending sealed batch once through the durable persist/ack path, and rethrow to the
    /// core dispatch only when the retry cannot recover — at which point
    /// <see cref="ExceptionPolicy"/> stops this plugin instead of the node.
    /// </summary>
    /// <remarks>
    /// Internal so unit tests can drive the commit-failure path without spinning up a
    /// NeoSystem; the production caller is the private <c>Blockchain.Committed</c> handler.
    /// A successful retry skips this block's own processing: the next commit's recovery loop
    /// re-reads it from the local ledger. See doc.md §7.2.
    /// </remarks>
    internal void ProcessCommittedEvent(Action commitWork)
    {
        ArgumentNullException.ThrowIfNull(commitWork);
        try
        {
            if (!_settings.Enabled) return;
            commitWork();
        }
        catch (Exception ex)
        {
            _metrics.SafeIncrementCounter(MetricNames.BatchOnBlockCommittedError);
            Logs.RuntimeLogger.Error(ex, "L2Batch OnBlockCommitted handler failed");
            try
            {
                if (TryRetryPendingSealedBatch()) return;
            }
            catch (Exception retryEx)
            {
                Logs.RuntimeLogger.Error(
                    retryEx, "L2Batch pending-batch retry after commit failure also failed");
            }
            throw;
        }
    }

    private void RecoverAndProcessCommittedBlocks(NeoSystem system, Block currentBlock)
    {
        var sealedBatches = new List<SealedBatch>();
        IL2Metrics? metricsSnapshot = null;
        try
        {
            using (_gate.EnterScope())
            {
                if (!_settings.Enabled) return;
                var sink = _sink
                    ?? throw new InvalidOperationException(
                        "committed blocks require a durable sealed-batch sink");
                var sealer = _sealer
                    ?? throw new InvalidOperationException(
                        "sealed-batch checkpoint was not restored before block recovery");
                var expected = sealer.NextExpectedBlock
                    ?? throw new InvalidOperationException(
                        "sealed-batch recovery has no expected block checkpoint");
                if (expected > uint.MaxValue)
                    throw new InvalidOperationException(
                        $"durable block checkpoint {expected} exceeds the supported L2 block index");

                metricsSnapshot = _metrics;
                for (var index = expected; index < currentBlock.Index; index++)
                {
                    var recovered = NativeContract.Ledger.GetBlock(
                        system.StoreView, checked((uint)index))
                        ?? throw new InvalidOperationException(
                            $"committed L2 block {index} is missing from the local ledger; recovery cannot skip it");
                    ProcessCommittedBlockLocked(
                        sealer,
                        sink,
                        recovered.Index,
                        recovered.Timestamp,
                        system.Settings.Network,
                        recovered.Transactions.Select(transaction => transaction.ToArray()),
                        sealedBatches);
                }

                ProcessCommittedBlockLocked(
                    sealer,
                    sink,
                    currentBlock.Index,
                    currentBlock.Timestamp,
                    system.Settings.Network,
                    currentBlock.Transactions.Select(transaction => transaction.ToArray()),
                    sealedBatches);
            }
        }
        finally
        {
            if (metricsSnapshot is not null && sealedBatches.Count > 0)
            {
                foreach (var batch in sealedBatches)
                    DispatchSealed(this, OnBatchSealed, batch, metricsSnapshot);
            }
        }
    }

    /// <summary>
    /// Process one committed L2 block through the durable pending/persist/ack hand-off
    /// without Neo.CLI <c>Blockchain.Committed</c> (host/offline composition).
    /// </summary>
    /// <remarks>
    /// See doc.md §7.2. A pending sealed batch is retried and acknowledged before this
    /// method accepts a later block. Requires <see cref="WithSealedBatchSink"/>.
    /// </remarks>
    public void ProcessCommittedBlock(
        uint blockIndex,
        ulong blockTimestamp,
        uint network,
        IEnumerable<byte[]> rawTransactions)
    {
        ArgumentNullException.ThrowIfNull(rawTransactions);
        var sealedBatches = new List<SealedBatch>(2);
        IL2Metrics? metricsSnapshot = null;
        try
        {
            using (_gate.EnterScope())
            {
                if (!_settings.Enabled) return;
                var sink = _sink
                    ?? throw new InvalidOperationException(
                        "committed blocks require a durable sealed-batch sink");
                var sealer = _sealer
                    ?? throw new InvalidOperationException(
                        "sealed-batch checkpoint was not restored before block processing");
                metricsSnapshot = _metrics;
                ProcessCommittedBlockLocked(
                    sealer,
                    sink,
                    blockIndex,
                    blockTimestamp,
                    network,
                    rawTransactions,
                    sealedBatches);
            }
        }
        finally
        {
            if (metricsSnapshot is not null && sealedBatches.Count > 0)
            {
                foreach (var batch in sealedBatches)
                    DispatchSealed(this, OnBatchSealed, batch, metricsSnapshot);
            }
        }
    }

    private void ProcessCommittedBlockLocked(
        BatchSealer sealer,
        ISealedBatchSink sink,
        uint blockIndex,
        ulong blockTimestamp,
        uint network,
        IEnumerable<byte[]> rawTransactions,
        List<SealedBatch> sealedBatches)
    {
        var pending = sealer.PendingBatch;
        if (pending is not null)
        {
            PersistAndAcknowledgeLocked(sealer, sink, pending);
            sealedBatches.Add(pending);
            if (blockIndex == pending.LastBlock) return;
            if (blockIndex < pending.LastBlock)
                throw new InvalidOperationException(
                    $"duplicate or out-of-order L2 block {blockIndex}; pending batch ended at {pending.LastBlock}");
        }

        var artifact = sealer.OnBlockCommit(
            blockIndex, blockTimestamp, network, rawTransactions);
        if (artifact is not null)
        {
            PersistAndAcknowledgeLocked(sealer, sink, artifact);
            sealedBatches.Add(artifact);
        }
    }

    /// <summary>
    /// Retry durable persistence of a pending sealed batch without feeding a new L2 block
    /// (operator recovery after a transient sink/executor failure).
    /// </summary>
    /// <returns>
    /// <c>true</c> when a pending batch was present and the persist/ack path ran;
    /// <c>false</c> when no pending sealed batch exists (or the sealer/sink is unwired).
    /// </returns>
    /// <remarks>
    /// See doc.md §7.2. Propagates sink/executor failures so the operator can retry.
    /// </remarks>
    public bool TryRetryPendingSealedBatch()
    {
        SealedBatch? pending;
        IL2Metrics metricsSnapshot;
        using (_gate.EnterScope())
        {
            if (!_settings.Enabled) return false;
            if (_sealer is null || _sink is null) return false;
            pending = _sealer.PendingBatch;
            if (pending is null) return false;
            metricsSnapshot = _metrics;
            PersistAndAcknowledgeLocked(_sealer, _sink, pending);
        }

        DispatchSealed(this, OnBatchSealed, pending, metricsSnapshot);
        return true;
    }

    private void PersistAndAcknowledgeLocked(
        BatchSealer sealer,
        ISealedBatchSink sink,
        SealedBatch batch)
    {
        var persistReturned = false;
        try
        {
            var postStateRoot = sink.PersistAsync(batch)
                .AsTask().GetAwaiter().GetResult();
            ArgumentNullException.ThrowIfNull(postStateRoot);
            persistReturned = true;

            // Once PersistAsync returns, the batch is durable. Confirm both source families before
            // clearing the sealer's pending batch so a source-side failure remains retryable.
            ConfirmSharedBridgeDeposits(batch.L1Messages);
            ConfirmMessageRouterMessages(batch.L1Messages);
            sealer.AcknowledgeExecution(batch.BatchNumber, postStateRoot);
        }
        catch
        {
            // Before a successful PersistAsync return, release both reservation families. If the
            // sink actually committed before throwing, its idempotent retry or startup recovery
            // reconciles the same canonical batch before any later batch can be sealed.
            if (!persistReturned)
            {
                ReleaseSharedBridgeDepositReservations(batch.L1Messages);
                ReleaseMessageRouterReservations(batch.L1Messages);
            }
            throw;
        }
    }

    private void RestoreDurableL1Messages(ISealedBatchSink sink, uint chainId)
    {
        if (_depositSource is null && _messageRouter is null) return;
        var durable = sink.GetDurableL1MessagesAsync(chainId)
            .AsTask().GetAwaiter().GetResult();
        ArgumentNullException.ThrowIfNull(durable);
        var seenSlots = new HashSet<(uint SourceChainId, ulong Nonce, MessageType Type)>();
        foreach (var message in durable)
        {
            ArgumentNullException.ThrowIfNull(message);
            if (message.SourceChainId != 0 || message.TargetChainId != chainId)
                throw new InvalidDataException("durable L1 message has an invalid source or target chain");
            if (message.MessageHash is null
                || !Neo.L2.State.MessageHasher.HashMessage(message).Equals(message.MessageHash))
                throw new InvalidDataException("durable L1 message has a non-canonical message hash");
            if (!seenSlots.Add((message.SourceChainId, message.Nonce, message.MessageType)))
                throw new InvalidDataException(
                    $"durable L1 message slot ({message.SourceChainId},{message.Nonce},{message.MessageType}) is duplicated");
        }
        ConfirmSharedBridgeDeposits(durable);
        ConfirmMessageRouterMessages(durable);
    }

    private void ConfirmSharedBridgeDeposits(IReadOnlyList<CrossChainMessage> messages)
    {
        if (_depositSource is null) return;
        foreach (var message in messages)
        {
            if (IsDeposit(message))
                _depositSource.ConfirmConsumed(message.Nonce);
        }
    }

    private void ReleaseSharedBridgeDepositReservations(IReadOnlyList<CrossChainMessage> messages)
    {
        if (_depositSource is null) return;
        var nonces = messages.Where(IsDeposit).Select(message => message.Nonce);
        _depositSource.ReleaseReservations(nonces);
    }

    private void ConfirmMessageRouterMessages(IReadOnlyList<CrossChainMessage> messages)
    {
        if (_messageRouter is null) return;
        _messageRouter.ConfirmL1MessagesConsumed(messages.Where(IsRouterCall).ToArray());
    }

    private void ReleaseMessageRouterReservations(IReadOnlyList<CrossChainMessage> messages)
    {
        if (_messageRouter is null) return;
        _messageRouter.ReleaseL1MessageReservations(messages.Where(IsRouterCall).ToArray());
    }

    private void ReleaseAllL1Reservations(IReadOnlyList<CrossChainMessage> messages)
    {
        ReleaseSharedBridgeDepositReservations(messages);
        ReleaseMessageRouterReservations(messages);
    }

    private static bool IsDeposit(CrossChainMessage message)
        => message.SourceChainId == 0 && message.MessageType == MessageType.Deposit;

    private static bool IsRouterCall(CrossChainMessage message)
        => message.SourceChainId == 0 && message.MessageType == MessageType.Call;

    private BatchSealer CreateSealer(uint chainId, UInt256 initialStateRoot)
    {
        var settings = _settings.ChainId == chainId
            ? _settings
            : new L2BatchSettings
            {
                ChainId = chainId,
                MaxBlocksPerBatch = _settings.MaxBlocksPerBatch,
                MaxTransactionsPerBatch = _settings.MaxTransactionsPerBatch,
                MaxBatchAgeMillis = _settings.MaxBatchAgeMillis,
                Enabled = _settings.Enabled,
            };
        return new BatchSealer(
            settings,
            _metrics,
            forcedDrain: _forcedInclusionSource is null
                ? null
                : DrainUnreservedForcedTransactions,
            l1MessageDrain: _l1MessageDrain,
            l1FinalizedHeight: _l1FinalizedHeight,
            sequencerCommitteeHash: _sequencerCommitteeHash,
            initialStateRoot: initialStateRoot,
            onFreshBatchRollback: ReleaseAllL1Reservations);
    }

    private IReadOnlyList<(ulong Nonce, UInt256 TxHash, ReadOnlyMemory<byte> SerializedTx)>
        DrainUnreservedForcedTransactions(int maximum)
    {
        var source = _forcedInclusionSource
            ?? throw new InvalidOperationException(
                "forced-inclusion source is not wired");
        var sink = _sink
            ?? throw new InvalidOperationException(
                "forced inclusion requires a durable sealed-batch sink");
        var tracked = sink.GetTrackedForcedInclusionNoncesAsync(source.ChainId)
            .AsTask().GetAwaiter().GetResult();
        var trackedSet = tracked.ToHashSet();
        var entries = source.DrainAsync(int.MaxValue)
            .AsTask().GetAwaiter().GetResult()
            ?? throw new InvalidOperationException(
                "forced-inclusion source returned null");
        if (entries.Count == 0)
            return [];
        foreach (var entry in entries)
        {
            if (entry is null)
                throw new InvalidOperationException("forced-inclusion source returned a null entry");
        }
        // If the head forced transaction is already in a durable unfinalized batch,
        // wait without draining later forced txs so normal L2 batching can pipeline safely
        // and forced nonces stay strictly FIFO.
        if (trackedSet.Contains(entries[0].Nonce))
            return [];
        var nonHeadTracked = entries.Skip(1).FirstOrDefault(entry => trackedSet.Contains(entry.Nonce));
        if (nonHeadTracked is not null)
            throw new InvalidOperationException(
                $"forced-inclusion nonce {nonHeadTracked.Nonce} is tracked out of FIFO order after unreserved head {entries[0].Nonce}; "
                + "aborting batch construction");
        return entries
            .Take(maximum)
            .Select(entry => (entry.Nonce, entry.TxHash, entry.SerializedTx))
            .ToArray();
    }

    /// <summary>
    /// Dispatch a sealed-batch event to every subscriber, isolating each subscriber's failure
    /// so one buggy listener can't surface its exception to Neo's Blockchain.Committed and
    /// destabilize block import. Failures bump <see cref="MetricNames.BatchSealedSubscriberFailures"/>.
    /// </summary>
    /// <remarks>
    /// Internal so unit tests can drive it without spinning up a NeoSystem; the real
    /// production caller is the private OnBlockCommitted handler above.
    /// </remarks>
    internal static void DispatchSealed(
        object sender,
        EventHandler<SealedBatch>? handler,
        SealedBatch artifact,
        IL2Metrics metrics)
    {
        var subscribers = handler?.GetInvocationList();
        if (subscribers is null) return;
        foreach (var sub in subscribers)
        {
            // Subscriber isolation: a subscriber failure must not surface as a
            // caller-visible error, which would leave the caller out of sync
            // with the sealed batch. Catch all non-fatal exceptions.
            // Fatal exceptions (OOM, SO) terminate the process and can't be caught.
            try { ((EventHandler<SealedBatch>)sub).Invoke(sender, artifact); }
            catch (Exception) { metrics.SafeIncrementCounter(MetricNames.BatchSealedSubscriberFailures); }
        }
    }
}
