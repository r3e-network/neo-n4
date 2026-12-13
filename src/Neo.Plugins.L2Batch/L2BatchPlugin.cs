using System;
using System.Collections.Immutable;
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

/// <summary>Visit durable messages during the settlement checkpoint scan.</summary>
/// <remarks>See doc.md §10.1. Validation must finish before restoring execution state.</remarks>
internal interface IStreamingBatchRecovery
{
    ValueTask<SealedBatchCheckpoint?> RestoreBatcherAsync(
        uint chainId, ValidatedL1Calls.Recovery recovery, CancellationToken cancellationToken = default);
}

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
/// reserved into each batch and confirmed only after durable seal persistence
/// succeeds. Failed persistence releases reservations; startup reconciles source state from
/// committed artifacts before accepting new blocks. The actual seal logic lives on
/// <see cref="BatchSealer"/> so it can be unit-tested without a Neo node.
/// Provider callbacks may inspect status synchronously. Submit new work after
/// the active operation returns or from <see cref="OnBatchSealed"/>. Nested
/// mutations and async callbacks waiting on their own operation throw
/// <see cref="InvalidOperationException"/>.
/// </remarks>
public sealed partial class L2BatchPlugin : Plugin
{
    private readonly CallbackGate _gate = new("L2 batch processing");

    private CallbackGate.Scope EnterMutation()
    {
        if (_branchGate.InOperation)
            throw new InvalidOperationException("Cannot modify the batch plugin from a branch callback.");
        return _gate.EnterScope();
    }

    private CallbackGate.Scope ReadStatus() => _gate.EnterLock(avoidWaiting: _branchGate.InOperation);

    private L2BatchSettings _settings = new();
    private IL2Metrics _metrics = NoOpMetrics.Instance;
    private volatile BatchSealer? _sealer;
    private ISealedBatchSink? _sink;
    private Func<int, IReadOnlyList<CrossChainMessage>>? _l1MessageDrain;
    private Func<uint>? _l1FinalizedHeight;
    private Func<UInt256>? _sequencerCommitteeHash;
    private IForcedInclusionSource? _forcedInclusionSource;
    private ISharedBridgeDepositSource? _depositSource;
    private IMessageRouter? _messageRouter;
    // Fresh reservations belong to the sources across branch replacements.
    // All access is serialized by the block ingestion gate.
    private readonly L1ReservationRollback _freshRollback = new();
    private uint? _inboxChainId;
    private bool _customDrain;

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
        using (EnterMutation())
        {
            _metrics = metrics;
            _sealer?.WithMetrics(metrics);
        }
    }

    /// <summary>
    /// Install a custom L1 drain and block-context providers before calling
    /// <see cref="WithSealedBatchSink"/>. This replaces the automatic drain.
    /// </summary>
    public void WithSealingInputs(
        Func<int, IReadOnlyList<CrossChainMessage>> l1MessageDrain,
        Func<uint> l1FinalizedHeight,
        Func<UInt256> sequencerCommitteeHash)
    {
        ArgumentNullException.ThrowIfNull(l1MessageDrain);
        ArgumentNullException.ThrowIfNull(l1FinalizedHeight);
        ArgumentNullException.ThrowIfNull(sequencerCommitteeHash);
        using (EnterMutation())
        {
            WithSealingInputsLocked(l1MessageDrain, l1FinalizedHeight, sequencerCommitteeHash);
            _customDrain = true;
        }
    }

    // Context providers are also valid on chains without a bridge or message router.
    // Preserve an independently configured message drain.
    internal void WithBlockContext(Func<uint>? l1FinalizedHeight, Func<UInt256>? sequencerCommitteeHash)
    {
        using (EnterMutation())
        {
            if (_sealer is not null)
                throw new InvalidOperationException("block context must be wired before the first block");
            _l1FinalizedHeight = l1FinalizedHeight ?? _l1FinalizedHeight;
            _sequencerCommitteeHash = sequencerCommitteeHash ?? _sequencerCommitteeHash;
        }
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
    /// Bind the SharedBridge deposit source before installing the sink. The automatic
    /// drain retains a previously bound router. If <see cref="WithSealingInputs"/> supplied
    /// a custom drain, that drain remains responsible for reserving deposits.
    /// </summary>
    public void WithDepositSource(ISharedBridgeDepositSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        using (EnterMutation())
            BindInboxLocked(source.ChainId, source, null, keepCustomDrain: _customDrain);
    }

    private void BindInboxLocked(
        uint chainId, ISharedBridgeDepositSource? deposits, IMessageRouter? router, bool keepCustomDrain)
    {
        ChainIdValidator.ValidateL2(chainId);
        if (_sealer is not null)
            throw new InvalidOperationException("L1 inbox must be wired before the first block");
        if (_settings.ChainId != 0 && _settings.ChainId != chainId)
            throw new InvalidOperationException("L1 inbox chain differs from batch settings");
        if (_inboxChainId is uint configured && configured != chainId)
            throw new InvalidOperationException("L1 inbox chain differs from the previously wired chain");
        if (deposits is not null && _depositSource is not null && !ReferenceEquals(_depositSource, deposits))
            throw new InvalidOperationException("a SharedBridge deposit source is already wired");
        if (router is not null && _messageRouter is not null && !ReferenceEquals(_messageRouter, router))
            throw new InvalidOperationException("a MessageRouter is already wired");

        if (router is IValidatedCallRouter { BoundChainId: uint bound } && bound != chainId)
            throw new ArgumentException($"MessageRouter chain {bound} differs from {chainId}", nameof(router));

        // Build the full composition before changing any live binding.
        deposits ??= _depositSource;
        router ??= _messageRouter;
        var drain = keepCustomDrain ? _l1MessageDrain : L1MessageDrain.ForInbox(chainId, deposits, router);
        _depositSource = deposits;
        _messageRouter = router;
        _inboxChainId = chainId;
        _l1MessageDrain = drain;
        _customDrain = keepCustomDrain;
    }

    /// <summary>
    /// Compose the production L1 inbox: SharedBridge deposits and/or MessageRouter traffic,
    /// plus block-context providers. Deposit drains call <c>ScanAndDrainAsync</c>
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
        using (EnterMutation())
        {
            BindInboxLocked(chainId, deposits, messageRouter, keepCustomDrain: false);
            _l1FinalizedHeight = l1FinalizedHeight;
            _sequencerCommitteeHash = sequencerCommitteeHash;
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
    public bool HasSealedBatchSink { get { using (ReadStatus()) return _sink is not null; } }

    /// <summary>
    /// Next L2 block index required for a continuous hand-off after
    /// <see cref="WithSealedBatchSink"/>, or null when the sealer is not yet restored.
    /// </summary>
    public ulong? NextExpectedBlock { get { using (ReadStatus()) return _sealer?.NextExpectedBlock; } }

    /// <summary>
    /// True when a sealed batch is awaiting durable persistence / acknowledgement
    /// (<see cref="BatchSealer.PendingBatch"/>).
    /// </summary>
    public bool HasPendingSealedBatch { get { using (ReadStatus()) return _sealer?.PendingBatch is not null; } }

    /// <summary>
    /// Sealed batch awaiting persistence or source confirmation, or null when none is pending.
    /// </summary>
    public SealedBatch? PendingSealedBatch { get { using (ReadStatus()) return _sealer?.PendingBatch; } }

    /// <summary>
    /// Pending sealed batch number, or null when none is pending.
    /// </summary>
    public ulong? PendingSealedBatchNumber { get { using (ReadStatus()) return _sealer?.PendingBatch?.BatchNumber; } }

    /// <summary>
    /// Last L2 block of the pending sealed batch, or null when none is pending.
    /// </summary>
    public ulong? PendingSealedBatchLastBlock { get { using (ReadStatus()) return _sealer?.PendingBatch?.LastBlock; } }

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
    public bool HasOpenBatch { get { using (ReadStatus()) return _sealer?.HasOpenBatch ?? false; } }

    /// <summary>
    /// Wall-clock age of the open batch in milliseconds, or null when none is open
    /// (<see cref="BatchSealer.OpenBatchAgeMillis"/>).
    /// </summary>
    public long? OpenBatchAgeMillis { get { using (ReadStatus()) return _sealer?.OpenBatchAgeMillis; } }

    /// <summary>
    /// True when the open batch is at or past <see cref="MaxBatchAgeMillis"/>
    /// (<see cref="BatchSealer.IsOpenBatchPastMaxAge"/>).
    /// </summary>
    public bool IsOpenBatchPastMaxAge { get { using (ReadStatus()) return _sealer?.IsOpenBatchPastMaxAge ?? false; } }

    /// <summary>
    /// Transaction count in the open batch, or 0 when none is open
    /// (<see cref="BatchSealer.InProgressTxCount"/>).
    /// </summary>
    public int InProgressTxCount { get { using (ReadStatus()) return _sealer?.InProgressTxCount ?? 0; } }

    /// <summary>
    /// First L2 block in the open batch, or null when none is open
    /// (<see cref="BatchSealer.OpenBatchFirstBlock"/>).
    /// </summary>
    public ulong? OpenBatchFirstBlock { get { using (ReadStatus()) return _sealer?.OpenBatchFirstBlock; } }

    /// <summary>
    /// Last L2 block in the open batch, or null when none is open
    /// (<see cref="BatchSealer.OpenBatchLastBlock"/>).
    /// </summary>
    public ulong? OpenBatchLastBlock { get { using (ReadStatus()) return _sealer?.OpenBatchLastBlock; } }

    /// <summary>
    /// Block count in the open batch
    /// (<see cref="BatchSealer.OpenBatchBlockCount"/>).
    /// </summary>
    public int OpenBatchBlockCount { get { using (ReadStatus()) return _sealer?.OpenBatchBlockCount ?? 0; } }

    /// <summary>
    /// L1 messages consumed into the open batch
    /// (<see cref="BatchSealer.OpenBatchL1MessageCount"/>).
    /// </summary>
    public int OpenBatchL1MessageCount { get { using (ReadStatus()) return _sealer?.OpenBatchL1MessageCount ?? 0; } }

    /// <summary>
    /// L2→L1 messages staged in the open batch
    /// (<see cref="BatchSealer.OpenBatchL2ToL1MessageCount"/>).
    /// </summary>
    public int OpenBatchL2ToL1MessageCount { get { using (ReadStatus()) return _sealer?.OpenBatchL2ToL1MessageCount ?? 0; } }

    /// <summary>
    /// L2→L2 messages staged in the open batch
    /// (<see cref="BatchSealer.OpenBatchL2ToL2MessageCount"/>).
    /// </summary>
    public int OpenBatchL2ToL2MessageCount { get { using (ReadStatus()) return _sealer?.OpenBatchL2ToL2MessageCount ?? 0; } }

    /// <summary>
    /// Forced-inclusion entries staged in the open batch
    /// (<see cref="BatchSealer.OpenBatchForcedInclusionCount"/>).
    /// </summary>
    public int OpenBatchForcedInclusionCount { get { using (ReadStatus()) return _sealer?.OpenBatchForcedInclusionCount ?? 0; } }

    /// <summary>
    /// Withdrawals staged in the open batch
    /// (<see cref="BatchSealer.OpenBatchWithdrawalCount"/>).
    /// </summary>
    public int OpenBatchWithdrawalCount { get { using (ReadStatus()) return _sealer?.OpenBatchWithdrawalCount ?? 0; } }

    /// <summary>
    /// Last batch number that completed durable persist + acknowledgement
    /// (<see cref="BatchSealer.LastAcknowledgedBatchNumber"/>).
    /// </summary>
    public ulong LastAcknowledgedBatchNumber { get { using (ReadStatus()) return _sealer?.LastAcknowledgedBatchNumber ?? 0UL; } }

    /// <summary>
    /// Last L2 block covered by the last acknowledged batch
    /// (<see cref="BatchSealer.LastAcknowledgedBlock"/>).
    /// </summary>
    public ulong LastAcknowledgedBlock { get { using (ReadStatus()) return _sealer?.LastAcknowledgedBlock ?? 0UL; } }

    /// <summary>
    /// Batch number that will be assigned to the next sealed batch
    /// (<see cref="BatchSealer.NextBatchNumber"/>).
    /// </summary>
    public ulong NextBatchNumber { get { using (ReadStatus()) return _sealer?.NextBatchNumber ?? 1UL; } }

    /// <summary>
    /// Wire the L1 forced-inclusion read source. The durable settlement sink remains the
    /// reservation source of truth; this method never calls
    /// <see cref="IForcedInclusionSource.ConfirmConsumedAsync"/>.
    /// </summary>
    public void WithForcedInclusionSource(IForcedInclusionSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        using (EnterMutation())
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
        using (EnterMutation())
        {
            if ((_inboxChainId is uint inboxChain && inboxChain != chainId)
                || (_sealer is not null && _sealer.ChainId != chainId))
                throw new InvalidOperationException("sealed-batch sink chain differs from the configured batch chain");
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
            var recovery = new ValidatedL1Calls.Recovery(chainId, _depositSource, _messageRouter);
            SealedBatchCheckpoint? checkpoint;
            if (sink is IStreamingBatchRecovery streaming)
            {
                checkpoint = streaming.RestoreBatcherAsync(chainId, recovery)
                    .AsTask().GetAwaiter().GetResult();
            }
            else
            {
                var includeMessages = _depositSource is not null || _messageRouter is not null;
                var restored = sink.RestoreBatcherAsync(chainId, includeMessages).AsTask().GetAwaiter().GetResult();
                checkpoint = restored.Checkpoint;
                if (includeMessages) recovery.CaptureList(restored.Messages);
            }
            if (checkpoint is null && recovery.HasMessages)
                throw new InvalidDataException("durable inbox recovery requires an empty history when no checkpoint exists");
            var initialStateRoot = checkpoint is null
                ? sink.GetInitialStateRootAsync().AsTask().GetAwaiter().GetResult()
                : checkpoint.PostStateRoot;
            ArgumentNullException.ThrowIfNull(initialStateRoot);
            var sealer = CreateSealer(chainId, initialStateRoot);
            sealer.RestoreCheckpoint(checkpoint);
            using (_branchGate.EnterScope())
            {
                recovery.Confirm();
                _sink = sink;
                _sealer = sealer;
            }
        }
    }

    /// <summary>Remove a previously wired sink during orderly plugin shutdown.</summary>
    public void RemoveSealedBatchSink(ISealedBatchSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        using (EnterMutation())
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
        catch (RevertedBatchException)
        {
            // The next commit replays from the surviving prefix using the local ledger.
            return;
        }
        catch (Exception ex)
        {
            _metrics.SafeIncrementCounter(MetricNames.BatchOnBlockCommittedError);
            Logs.RuntimeLogger.Error(ex, "L2Batch OnBlockCommitted handler failed");
            try
            {
                if (TryRetryPendingSealedBatch()) return;
            }
            catch (RevertedBatchException)
            {
                return;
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
            using (EnterMutation())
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
            using (EnterMutation())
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

        SealedBatch? artifact;
        using (_branchGate.EnterLock())
        {
            EnsureCurrentSealer(sealer);
            _building = sealer;
        }
        try
        {
            artifact = sealer.OnBlockCommit(blockIndex, blockTimestamp, network, rawTransactions);
        }
        finally
        {
            using (EnterBranchWithSources())
            {
                _building = null;
                if (!ReferenceEquals(sealer, _sealer) && sealer.UnacknowledgedMessages is { Count: > 0 } messages)
                {
                    _freshRollback.Track(messages, ReleaseAllL1Reservations);
                    _freshRollback.Release();
                }
            }
        }
        EnsureCurrentSealer(sealer);
        if (artifact is not null)
        {
            PersistAndAcknowledgeLocked(sealer, sink, artifact);
            sealedBatches.Add(artifact);
        }
    }

    /// <summary>
    /// Resume a pending batch without feeding a new block. Once the sink returns a
    /// post-state root, subsequent attempts on this branch resume source confirmation.
    /// </summary>
    /// <returns>
    /// <c>true</c> when a pending batch was present and the persist/ack path ran;
    /// <c>false</c> when no pending sealed batch exists (or the sealer/sink is unwired).
    /// </returns>
    /// <remarks>
    /// See doc.md §7.2 and §10.1. Propagates sink and confirmation failures for retry.
    /// </remarks>
    public bool TryRetryPendingSealedBatch()
    {
        SealedBatch? pending;
        IL2Metrics metricsSnapshot;
        using (EnterMutation())
        {
            if (!_settings.Enabled) return false;
            var sealer = _sealer;
            if (sealer is null || _sink is null) return false;
            pending = sealer.PendingBatch;
            if (pending is null) return false;
            metricsSnapshot = _metrics;
            PersistAndAcknowledgeLocked(sealer, _sink, pending);
        }

        DispatchSealed(this, OnBatchSealed, pending, metricsSnapshot);
        return true;
    }

    private void PersistAndAcknowledgeLocked(
        BatchSealer sealer,
        ISealedBatchSink sink,
        SealedBatch batch)
    {
        using (_branchGate.EnterLock())
        {
            EnsureCurrentSealer(sealer);
            _handoff = (sealer, batch);
        }
        try
        {
            var postStateRoot = sealer.PersistedPostStateRoot;
            if (postStateRoot is null)
            {
                try
                {
                    // Reconciliation may replace the sealer during persistence.
                    // Do not hold the branch lock while waiting for the sink.
                    var persisted = sink.PersistAsync(batch).AsTask().GetAwaiter().GetResult();
                    ArgumentNullException.ThrowIfNull(persisted);
                    postStateRoot = new UInt256(persisted.GetSpan());
                }
                catch (Exception error)
                {
                    using (_branchGate.EnterScope())
                    {
                        EnsureCurrentSealer(sealer);
                        ReleaseAllL1Reservations(batch.L1Messages, error);
                    }
                    throw;
                }
            }

            using (EnterBranchWithSources())
            {
                EnsureCurrentSealer(sealer);
                sealer.PersistedPostStateRoot = postStateRoot;
                ConfirmL1Messages(batch.L1Messages);
                EnsureCurrentSealer(sealer);
                sealer.AcknowledgeExecution(batch.BatchNumber, postStateRoot);
            }
        }
        finally
        {
            using (_branchGate.EnterLock()) _handoff = null;
        }
    }

    // The hot path needs a flow token only when it can call out to an inbox.
    private CallbackGate.Scope EnterBranchWithSources()
        => _depositSource is null && _messageRouter is null
            ? _branchGate.EnterLock()
            : _branchGate.EnterScope();

    private void ConfirmL1Messages(IReadOnlyList<CrossChainMessage> messages)
    {
        if (_depositSource is null && _messageRouter is null) return;
        var deposits = new List<ulong>();
        var calls = new List<CrossChainMessage>();
        foreach (var message in messages)
        {
            if (_depositSource is not null && IsDeposit(message)) deposits.Add(message.Nonce);
            if (_messageRouter is not null && IsRouterCall(message)) calls.Add(message);
        }

        foreach (var nonce in deposits) _depositSource!.ConfirmConsumed(nonce);
        if (calls.Count != 0) _messageRouter!.ConfirmL1MessagesConsumed(calls);
    }

    private void ReleaseAllL1Reservations(IReadOnlyList<CrossChainMessage> messages)
        => ReleaseAllL1Reservations(messages, null);

    private void ReleaseAllL1Reservations(IReadOnlyList<CrossChainMessage> messages, Exception? original)
    {
        if (_depositSource is null && _messageRouter is null) return;
        List<Exception>? failures = null;
        try
        {
            if (_depositSource is not null)
            {
                var nonces = messages.Where(IsDeposit).Select(static m => m.Nonce).ToArray();
                if (nonces.Length != 0) _depositSource.ReleaseReservations(nonces);
            }
        }
        catch (Exception error) { (failures ??= []).Add(error); }
        try
        {
            if (_messageRouter is not null)
            {
                var calls = messages.Where(IsRouterCall).ToArray();
                if (calls.Length != 0) _messageRouter.ReleaseL1MessageReservations(calls);
            }
        }
        catch (Exception error) { (failures ??= []).Add(error); }
        if (failures is null) return;
        if (original is not null) failures.Insert(0, original);
        throw new AggregateException("Could not release all L1 message reservations", failures);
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
                : maximum => DrainUnreservedForcedTransactions(chainId, maximum),
            l1MessageDrain: _l1MessageDrain,
            l1FinalizedHeight: _l1FinalizedHeight,
            sequencerCommitteeHash: _sequencerCommitteeHash,
            initialStateRoot: initialStateRoot,
            onFreshBatchRollback: ReleaseAllL1Reservations)
        {
            FreshRollback = _freshRollback,
        };
    }

    private IReadOnlyList<(ulong Nonce, UInt256 TxHash, ReadOnlyMemory<byte> SerializedTx)>
        DrainUnreservedForcedTransactions(uint chainId, int maximum)
    {
        var source = _forcedInclusionSource
            ?? throw new InvalidOperationException(
                "forced-inclusion source is not wired");
        var sink = _sink
            ?? throw new InvalidOperationException(
                "forced inclusion requires a durable sealed-batch sink");
        if (source.ChainId != chainId)
            throw new InvalidOperationException("forced-inclusion source chain differs from the batch chain");
        var entries = source.DrainForBatchAsync(maximum)
            .AsTask().GetAwaiter().GetResult()
            ?? throw new InvalidOperationException(
                "forced-inclusion source returned null");
        var count = entries.Count;
        if ((uint)count > (uint)maximum)
            throw new InvalidOperationException($"forced-inclusion source returned {count} entries, maximum is {maximum}");
        // Built-in queues hand off detached snapshots. Capture third-party buffers
        // before advancing their enumerator or calling into the witness store.
        var detached = source is InMemoryForcedInclusionSource or RpcForcedInclusionSource;
        if (detached && count == 0) return [];
        var captured = new (ulong Nonce, UInt256 TxHash, ReadOnlyMemory<byte> SerializedTx)[count];
        var i = 0;
        foreach (var entry in entries)
        {
            if (i >= count)
                throw new InvalidOperationException("forced-inclusion source exceeded its reported count");
            if (entry?.TxHash is null || entry.SerializedTx.Length is 0 or > TransactionHasher.MaxSerializedTransactionBytes)
                throw new InvalidOperationException("forced-inclusion source returned an invalid transaction");
            if (i != 0 && (captured[i - 1].Nonce == ulong.MaxValue || entry.Nonce != captured[i - 1].Nonce + 1))
                throw new InvalidOperationException($"forced-inclusion queue is not contiguous at nonce {entry.Nonce}");
            captured[i++] = (entry.Nonce,
                detached ? entry.TxHash : new UInt256(entry.TxHash.GetSpan()),
                detached ? entry.SerializedTx : entry.SerializedTx.ToArray());
        }
        if (i != count)
            throw new InvalidOperationException("forced-inclusion source returned fewer entries than reported");
        // Looking up reservations can require replaying every durable witness.
        // An empty queue needs no reservation checks.
        if (count == 0) return [];
        var tracked = sink.GetTrackedForcedInclusionNoncesAsync(chainId)
            .AsTask().GetAwaiter().GetResult();
        // A reservation beyond the requested page still blocks an unreserved
        // head. The built-in witness store returns a numerically sorted snapshot.
        var head = captured[0].Nonce;
        ulong? later = null;
        if (tracked is ImmutableSortedSet<ulong> ordered && ordered.KeyComparer == Comparer<ulong>.Default)
        {
            if (ordered.Contains(head)) return [];
            if (ordered.Count != 0 && ordered.Max > head) later = ordered.Max;
        }
        else
        {
            foreach (var nonce in tracked)
            {
                if (nonce == head) return [];
                if (nonce > head && (later is null || nonce < later)) later = nonce;
            }
        }
        if (later is not null)
            throw new InvalidOperationException(
                $"forced-inclusion nonce {later} is tracked out of FIFO order after unreserved head {head}; "
                + "aborting batch construction");
        return captured;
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
