using Neo.Extensions.VM;
using Neo.L2.Bridge;
using Neo.L2.ForcedInclusion;
using Neo.L2.Messaging;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;
using Neo.SmartContract;
using Neo.VM;

namespace Neo.Plugins.L2;

internal sealed class L2SettlementProductionComposition : IDisposable
{
    private bool _disposed;

    private L2SettlementProductionComposition(
        L2SettlementProductionConfiguration configuration,
        JsonRpcClient rpc,
        RpcTransactionSender transactionSender,
        RpcSettlementClient settlementClient,
        RpcForcedInclusionFinalizationClient forcedInclusionFinalizer,
        RpcSettlementWindowFinalizer? settlementWindowFinalizer,
        RpcForcedInclusionEventScanner forcedInclusionEventScanner,
        RpcForcedInclusionSource forcedInclusionSource,
        RpcSharedBridgeDepositSource? ownedDepositSource,
        RpcMessageRouter? ownedMessageRouter)
    {
        Configuration = configuration;
        Rpc = rpc;
        TransactionSender = transactionSender;
        SettlementClient = settlementClient;
        ForcedInclusionFinalizer = forcedInclusionFinalizer;
        SettlementWindowFinalizer = settlementWindowFinalizer;
        ForcedInclusionEventScanner = forcedInclusionEventScanner;
        ForcedInclusionSource = forcedInclusionSource;
        OwnedDepositSource = ownedDepositSource;
        OwnedMessageRouter = ownedMessageRouter;
    }

    internal L2SettlementProductionConfiguration Configuration { get; }

    internal JsonRpcClient Rpc { get; }

    internal RpcTransactionSender TransactionSender { get; }

    internal RpcSettlementClient SettlementClient { get; }

    internal RpcForcedInclusionFinalizationClient ForcedInclusionFinalizer { get; }

    /// <summary>
    /// Challenge-window finalizer constructed from production config, when
    /// OptimisticChallengeHash is configured. Null leaves window finalization out of band.
    /// </summary>
    internal RpcSettlementWindowFinalizer? SettlementWindowFinalizer { get; }

    internal RpcForcedInclusionEventScanner ForcedInclusionEventScanner { get; }

    internal RpcForcedInclusionSource ForcedInclusionSource { get; }

    /// <summary>
    /// Deposit source constructed from production config, when SharedBridge is configured
    /// and the caller did not supply an external source. Null when deposits are caller-owned
    /// or not configured.
    /// </summary>
    internal RpcSharedBridgeDepositSource? OwnedDepositSource { get; }

    /// <summary>
    /// Message router constructed from production config when L1→L2 messaging is opted in
    /// (<c>MessageRouterHash</c>, or <c>SharedBridgeHash</c> + non-zero
    /// <c>messageRouterDeploymentHeight</c>) and the caller did not supply an external router.
    /// </summary>
    internal RpcMessageRouter? OwnedMessageRouter { get; }

    internal bool IsDisposed => _disposed;

    internal static L2SettlementProductionComposition Create(
        L2SettlementSettings settings,
        INeoTransactionSigner signer,
        IL2KeyValueStore forcedInclusionEventStore,
        uint forcedInclusionDeploymentHeight,
        uint forcedInclusionFinalityDepth = 1,
        int forcedInclusionMaximumBlocksPerScan = 256,
        IEnumerable<ulong>? knownForcedInclusionNonces = null,
        HttpClient? rpcHttpClient = null,
        IL2KeyValueStore? sharedBridgeDepositEventStore = null,
        uint sharedBridgeDeploymentHeight = 0,
        uint sharedBridgeFinalityDepth = 1,
        int sharedBridgeMaximumBlocksPerScan = 256,
        bool constructDepositSource = true,
        IL2KeyValueStore? messageRouterEventStore = null,
        uint messageRouterDeploymentHeight = 0,
        uint messageRouterFinalityDepth = 1,
        int messageRouterMaximumBlocksPerScan = 256,
        IEnumerable<ulong>? knownInboundMessageNonces = null,
        IL2KeyValueStore? messageRouterFinalizedProofStore = null,
        bool constructMessageRouter = true)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(signer);
        ArgumentNullException.ThrowIfNull(forcedInclusionEventStore);
        var signerAccount = signer.Account
            ?? throw new InvalidDataException("production settlement signer returned a null account");
        if (signerAccount.Equals(UInt160.Zero))
            throw new InvalidDataException(
                "production settlement signer account must not be zero");

        var configuration = settings.ValidateProduction();
        JsonRpcClient? rpc = null;
        RpcSettlementClient? settlementClient = null;
        RpcForcedInclusionEventScanner? forcedInclusionEventScanner = null;
        RpcForcedInclusionSource? forcedInclusionSource = null;
        RpcSharedBridgeDepositSource? ownedDepositSource = null;
        RpcMessageRouter? ownedMessageRouter = null;
        try
        {
            rpc = new JsonRpcClient(configuration.RpcEndpoint, rpcHttpClient);
            var transactionSender = new RpcTransactionSender(
                rpc,
                signer,
                new RpcTransactionSenderOptions
                {
                    ExpectedNetwork = configuration.ExpectedNetwork,
                });
            settlementClient = new RpcSettlementClient(
                rpc,
                configuration.SettlementManagerHash,
                CreateSettlementSubmitter(
                    transactionSender, configuration.SettlementManagerHash))
            {
                PendingBatchFinalizer = new RpcPendingBatchFinalizer(
                    transactionSender, configuration.SettlementManagerHash),
            };
            var forcedInclusionFinalizer = new RpcForcedInclusionFinalizationClient(
                rpc,
                transactionSender,
                configuration.SettlementManagerHash,
                configuration.ForcedInclusionHash);
            var settlementWindowFinalizer = configuration.OptimisticChallengeHash is null
                ? null
                : new RpcSettlementWindowFinalizer(
                    rpc,
                    transactionSender,
                    configuration.OptimisticChallengeHash);
            forcedInclusionEventScanner = new RpcForcedInclusionEventScanner(
                rpc,
                configuration.ForcedInclusionHash,
                configuration.ChainId,
                forcedInclusionEventStore,
                forcedInclusionDeploymentHeight,
                forcedInclusionFinalityDepth,
                forcedInclusionMaximumBlocksPerScan);
            forcedInclusionSource = new RpcForcedInclusionSource(
                rpc,
                configuration.ForcedInclusionHash,
                configuration.ChainId,
                knownForcedInclusionNonces ?? Array.Empty<ulong>(),
                ownsRpc: false,
                eventScanner: forcedInclusionEventScanner);

            if (constructDepositSource
                && configuration.SharedBridgeHash is not null
                && configuration.L2BridgeHash is not null)
            {
                if (sharedBridgeDepositEventStore is null)
                    throw new InvalidOperationException(
                        "SharedBridgeHash is configured; production deposit wiring requires a durable sharedBridgeDepositEventStore");
                if (sharedBridgeDepositEventStore is not IDurableL2KeyValueStore)
                    throw new InvalidOperationException(
                        "production deposit wiring requires a durable SharedBridge deposit event store");
                if (sharedBridgeDeploymentHeight == 0)
                    throw new InvalidOperationException(
                        "SharedBridgeHash is configured; sharedBridgeDeploymentHeight must be the non-zero deploy block");

                ownedDepositSource = new RpcSharedBridgeDepositSource(
                    rpc,
                    configuration.SharedBridgeHash,
                    configuration.ChainId,
                    configuration.L2BridgeHash,
                    sharedBridgeDepositEventStore,
                    sharedBridgeDeploymentHeight,
                    sharedBridgeFinalityDepth,
                    sharedBridgeMaximumBlocksPerScan,
                    ownsRpc: false,
                    ownsStore: false);
            }

            if (constructMessageRouter)
            {
                // Messaging opt-in: explicit MessageRouterHash, or SharedBridgeHash when a
                // non-zero messageRouterDeploymentHeight was supplied (lean SharedBridge).
                var messagingHash = configuration.MessageRouterHash
                    ?? (messageRouterDeploymentHeight > 0 ? configuration.SharedBridgeHash : null);
                if (messagingHash is not null)
                {
                    if (messageRouterEventStore is null)
                        throw new InvalidOperationException(
                            "L1→L2 messaging is configured; production wiring requires a durable messageRouterEventStore");
                    if (messageRouterEventStore is not IDurableL2KeyValueStore)
                        throw new InvalidOperationException(
                            "production message-router wiring requires a durable L1→L2 event store");
                    if (messageRouterDeploymentHeight == 0)
                        throw new InvalidOperationException(
                            "L1→L2 messaging is configured; messageRouterDeploymentHeight must be the non-zero deploy block");
                    if (messageRouterFinalizedProofStore is not null
                        && messageRouterFinalizedProofStore is not IDurableL2KeyValueStore)
                        throw new InvalidOperationException(
                            "production message-router finalized proof store must be durable when supplied");

                    var eventScanner = new RpcMessageRouterEventScanner(
                        rpc,
                        messagingHash,
                        configuration.ChainId,
                        messageRouterEventStore,
                        messageRouterDeploymentHeight,
                        messageRouterFinalityDepth,
                        messageRouterMaximumBlocksPerScan);
                    ownedMessageRouter = new RpcMessageRouter(
                        rpc,
                        messagingHash,
                        configuration.ChainId,
                        knownInboundMessageNonces ?? Array.Empty<ulong>(),
                        finalized: messageRouterFinalizedProofStore,
                        ownsFinalized: false,
                        ownsRpc: false,
                        eventScanner: eventScanner);
                }
            }

            return new L2SettlementProductionComposition(
                configuration,
                rpc,
                transactionSender,
                settlementClient,
                forcedInclusionFinalizer,
                settlementWindowFinalizer,
                forcedInclusionEventScanner,
                forcedInclusionSource,
                ownedDepositSource,
                ownedMessageRouter);
        }
        catch
        {
            ownedMessageRouter?.Dispose();
            ownedDepositSource?.Dispose();
            if (forcedInclusionSource is not null)
                forcedInclusionSource.Dispose();
            else
                forcedInclusionEventScanner?.Dispose();
            if (settlementClient is not null)
                settlementClient.Dispose();
            else
                rpc?.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        OwnedMessageRouter?.Dispose();
        OwnedDepositSource?.Dispose();
        ForcedInclusionSource.Dispose();
        SettlementClient.Dispose();
    }

    private static RpcSettlementClient.SignAndSendAsync CreateSettlementSubmitter(
        RpcTransactionSender transactionSender,
        UInt160 expectedRollupHubHash)
        => async (
            rollupHubHash,
            method,
            commitmentBytes,
            l1MessageHash,
            blockContextHash,
            forcedInclusionCount,
            cancellationToken) =>
        {
            if (!rollupHubHash.Equals(expectedRollupHubHash))
                throw new InvalidOperationException(
                    "settlement submission target differs from the configured RollupHub");
            ArgumentException.ThrowIfNullOrWhiteSpace(method);
            if (method is not ("submitBatchV2" or "submitAndFinalizeBatchV2"))
                throw new InvalidOperationException(
                    $"unsupported RollupHub settlement method '{method}'");
            ArgumentNullException.ThrowIfNull(commitmentBytes);
            ArgumentNullException.ThrowIfNull(l1MessageHash);
            ArgumentNullException.ThrowIfNull(blockContextHash);
            if (commitmentBytes.Length == 0)
                throw new InvalidDataException("settlement commitment bytes must not be empty");
            if (l1MessageHash.Length != UInt256.Length)
                throw new InvalidDataException("l1MessageHash must be 32 bytes");
            if (blockContextHash.Length != UInt256.Length)
                throw new InvalidDataException("blockContextHash must be 32 bytes");

            using var scriptBuilder = new ScriptBuilder();
            scriptBuilder.EmitDynamicCall(
                rollupHubHash,
                method,
                CallFlags.All,
                commitmentBytes,
                l1MessageHash,
                blockContextHash,
                forcedInclusionCount);
            var receipt = await transactionSender.SendInvocationAsync(
                scriptBuilder.ToArray(), cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException(
                    "transaction sender returned a null settlement receipt");
            if (!string.Equals(receipt.VmState, "HALT", StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"settlement transaction completed with VM state {receipt.VmState}");
            if (receipt.TransactionHash is null
                || receipt.TransactionHash.Equals(UInt256.Zero))
                throw new InvalidOperationException(
                    "settlement transaction returned a zero transaction hash");
            return receipt.TransactionHash;
        };
}
