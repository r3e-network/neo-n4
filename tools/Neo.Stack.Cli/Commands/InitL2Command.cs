using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Neo.L2;

namespace Neo.Stack.Cli.Commands;

internal static class InitL2Command
{
    public static int Run(string[] args)
    {
        if (!ArgUtil.ValidateOptions(args, ["--chain-id", "--da", "--output", "--path", "--from-deploy-report", "--node-config", "--batcher-node-config"]))
            return 1;
        var rawChainId = ArgUtil.Get(args, "--chain-id", "1001");
        if (!uint.TryParse(rawChainId, out var parsedChainId))
        {
            Console.Error.WriteLine($"--chain-id must be a non-negative integer, got '{rawChainId}'");
            return 1;
        }
        // Match create-chain's iter-123 fix: reject the L1-reserved 0 here too so the
        // operator sees the misconfig at init time, not when the L2 first tries to
        // route a cross-chain message.
        var chainId = Neo.L2.ChainIdValidator.ValidateL2(parsedChainId, "--chain-id");
        // Accept either --path or --output; create-chain uses --output, so a script
        // that strings the subcommands together can reuse one flag.
        var outputFlag = ArgUtil.Get(args, "--output", "");
        var path = outputFlag.Length > 0
            ? outputFlag
            : ArgUtil.Get(args, "--path", $"./chain-{chainId}");

        if (!Directory.Exists(path))
        {
            Console.Error.WriteLine($"Chain dir not found: {path}");
            Console.Error.WriteLine("Run `neo-stack create-chain --chain-id <id>` first.");
            return 1;
        }
        // Defense-in-depth: chain.config.json is the authoritative input for every
        // downstream step (register-chain, start-*, devnet preview). If it's missing,
        // the operator forgot create-chain (or pointed --output at an unrelated dir).
        // Surface that here with a clear remediation rather than silently creating
        // the working subdirs against a chain that hasn't been configured.
        var configPath = Path.Combine(path, "chain.config.json");
        if (!File.Exists(configPath))
        {
            Console.Error.WriteLine($"Missing chain.config.json: {configPath}");
            Console.Error.WriteLine("Run `neo-stack create-chain --chain-id <id>` first.");
            return 2;
        }

        if (!ChainConfigPreflight.TryRead(configPath, chainId, out var fields, out var chainConfigJson)) return 2;
        if (!ChainConfigPreflight.TryResolveDa(fields.Da, ArgUtil.Get(args, "--da", ""), out var da))
            return 1;

        if (fields.Proof is { } proof)
            ChainConfigPreflight.ReportProofRoute(proof, fields.Security);

        var nodeConfigDestination = Path.Combine(path, "node", "config.json");
        if (!TryLoadReviewedConfig(
                args,
                "--node-config",
                nodeConfigDestination,
                out var nodeConfigBytes,
                out var nodeConfigError))
        {
            Console.Error.WriteLine(nodeConfigError);
            return 3;
        }
        var batcherConfigDestination = Path.Combine(path, "batcher-node", "config.json");
        if (!TryLoadReviewedConfig(
                args,
                "--batcher-node-config",
                batcherConfigDestination,
                out var batcherConfigBytes,
                out var batcherConfigError))
        {
            Console.Error.WriteLine(batcherConfigError);
            return 3;
        }

        string[] directories =
        [
            "data", "batcher-data", "logs", "Plugins", "node", Path.Combine("node", "Plugins"),
            "batcher-node", Path.Combine("batcher-node", "Plugins"), "prover",
            Path.Combine("prover", "inbox"), Path.Combine("prover", "archive"),
        ];
        foreach (var relative in directories)
        {
            var directory = Path.Combine(path, relative);
            if (!File.Exists(directory)) continue;
            Console.Error.WriteLine($"Expected a chain directory but found a file at '{directory}'.");
            return 3;
        }

        // Check the report before creating directories or copying reviewed node settings.
        var deployReportPath = ArgUtil.Get(args, "--from-deploy-report", "");
        IReadOnlyList<string>? deployArtifacts = null;
        if (deployReportPath.Length > 0)
        {
            try
            {
                var report = NeoHubDeployReport.Load(deployReportPath);
                if (report.L2ChainId != chainId)
                {
                    Console.Error.WriteLine($"--chain-id {chainId} differs from deploy report l2ChainId {report.L2ChainId}");
                    return 4;
                }
                deployArtifacts = report.WriteOperatorArtifacts(
                    path, chainConfigJson, initializeNodePlugins: true, fallbackDaMode: da);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"failed to import --from-deploy-report: {ex.Message}");
                return 4;
            }
        }

        try
        {
            foreach (var relative in directories)
                Directory.CreateDirectory(Path.Combine(path, relative));
            if (deployArtifacts is null) NeoHubDeployReport.EnsureSettlementStoreDirectories(path);
            if (nodeConfigBytes is not null) InstallConfig(nodeConfigDestination, nodeConfigBytes);
            if (batcherConfigBytes is not null) InstallConfig(batcherConfigDestination, batcherConfigBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Failed to prepare Neo.CLI layout: {ex.Message}");
            return 3;
        }

        Console.WriteLine($"Initialized L2 node at {path}");
        Console.WriteLine($"  data       = {path}/data");
        Console.WriteLine($"  batcher    = {path}/batcher-data");
        Console.WriteLine($"  logs       = {path}/logs");
        Console.WriteLine($"  plugins    = {path}/Plugins");
        Console.WriteLine($"  node root  = {path}/node");
        Console.WriteLine($"  prover     = {path}/prover");
        Console.WriteLine($"  da mode    = {da}");
        if (deployArtifacts is not null)
        {
            Console.WriteLine($"  L1 deploy  = {deployReportPath}");
            foreach (var artifact in deployArtifacts.Distinct(StringComparer.Ordinal))
                Console.WriteLine($"  verified   = {Path.Combine(path, artifact)}");
        }
        // Operator host composition roots (no Neo.CLI required for local Multisig/Optimistic/Zk).
        Console.WriteLine("  host open  = MultisigLocalHostComposition.Open / ZkLocalHostComposition.Open / OptimisticLocalHostComposition.Open (local experiments only)");
        Console.WriteLine("  host ready = LocalHost.IsOperatorReady / GetOperatorStatusAsync (see wireproduction notes)");
        Console.WriteLine("  host batch = LocalHost.BatcherConfiguredChainId / SettlementConfiguredChainId / NextExpectedBlock / NextBatchNumber");
        Console.WriteLine("               PendingSealedBatchNumber / MaxBlocksPerBatch / SettlementConfiguredProofType");
        Console.WriteLine("               RpcChainId / IsChainIdConfigConsistent / IsProofTypeConfigConsistent");
        Console.WriteLine("               RpcDaMode / IsDaModeConfigConsistent");
        Console.WriteLine("               IsNeoHubHashWiringComplete / IsBatcherInboxWiringComplete");
        Console.WriteLine("               IsSecurityLevelProofTypeConsistent / IsSecurityLevelDaModeConsistent");
        Console.WriteLine("               HasExpectedNetwork / HasScannerDeployHeights / IsOfflinePassportComplete");
        Console.WriteLine("               OfflinePassportFailures / BuildOfflinePassportFailures (empty when complete)");
        Console.WriteLine("               MaxForcedTransactionsPerBatch / MaxL1MessagesPerBatch / OpenBatchForcedInclusionCount");
        Console.WriteLine("               OpenBatchL2ToL2MessageCount / OpenBatchWithdrawalCount / HasBatchDepositSource");
        Console.WriteLine("               HasBatchMessageRouter / HasBatchForcedInclusionSource / HasBatchProver");
        Console.WriteLine("  host rpc   = LocalHost.AddRpcBatch / RecordRpcDeposit / RegisterRpcAsset / MessageOutbox");
        Console.WriteLine("  host msg   = LocalHost.MessageOutboxL2ToL1Root / KnownInboundNonceCount / RegisterInboundMessageNonce");
        Console.WriteLine("  host da/fi = LocalHost.PublishDaAsync / SupportsLocalDaReader / RegisterForcedInclusionNonce / KnownForcedInclusionNonceCount");
        Console.WriteLine("  host gw    = GatewayHost.IsEnabled / MaxAutomaticRetries / IsPublicationConfigured");
        Console.WriteLine("               ProofSystem / AggregationBackendId / ExpectedNetwork / HasL1RpcEndpoint");
        Console.WriteLine("               IsPublicationProfileReady / HasExpectedNetwork / IsOfflinePassportComplete");
        Console.WriteLine("               OfflinePassportFailures / BuildOfflinePassportFailures (empty when complete)");
        Console.WriteLine("               IsOutboxIdle / IsOutboxRuntimeIdle / IsOutboxPoisoned / IsPublicationHealthy");
        Console.WriteLine("               PublicationHealthFailures / BuildPublicationHealthFailures (empty when publication healthy)");
        Console.WriteLine("               IsGatewayHostHealthy / GatewayHostHealthFailures (publication + metrics HTTP when plugin enabled)");
        Console.WriteLine("               HasMetricsPlugin / IsMetricsHttpHealthy / MetricsHttpHealthFailures / StartMetricsHttp / StopMetricsHttp");
        Console.WriteLine("               ReplayDomain / VerificationKeyId / SettlementManagerHash / MessageRouterHash");
        Console.WriteLine("  host ops   = LocalHost.ExportPrometheusMetrics / IsMetricsEnabled / MetricsConfiguredPort / MetricsMaxConcurrentConnections / RegisterBridgeAsset");
        Console.WriteLine("               IsMetricsWiringComplete / HasMetricsReadinessCheck / HasMetricsHealthProbe / HasMetricsOperatorStatus / StartMetricsHttp / StopMetricsHttp");
        Console.WriteLine("  host pipe  = LocalHost.IsDepositPipelineWiringComplete / IsMessagePipelineWiringComplete");
        Console.WriteLine("               IsForcedInclusionPipelineWiringComplete / IsSettlementClientWiringComplete");
        Console.WriteLine("               IsPipelineEnabled / IsSettlementPoisoned / IsSettlementRetrying / IsSettlementIdle / IsSettlementRuntimeIdle / IsPipelineHealthy");
        Console.WriteLine("               PipelineHealthFailures (empty when healthy; pending seal / overdue FI / retry/poison/idle)");
        Console.WriteLine("               HasOverdueForcedInclusion / HasOverdueForcedInclusionCached (soft; live poll is HasOverdueForcedInclusionAsync)");
        Console.WriteLine("               IsMetricsHttpHealthy / MetricsHttpHealthFailures (N/A empty when metrics disabled)");
        Console.WriteLine("               IsLocalHostHealthy / LocalHostHealthFailures / IsLocalHostHealthyAsync (pipeline + metrics HTTP)");
        Console.WriteLine("               IsPipelineHealthyAsync / GetPipelineHealthFailuresAsync (pipeline only; no metrics HTTP)");
        Console.WriteLine("               IsSettlementRuntimeIdleAsync / IsSettlementPoisonedAsync / IsSettlementRetryingAsync (settlement light probes)");
        Console.WriteLine("               IsBatcherCheckpointAlignedAsync (batcher last-ack vs durable checkpoint)");
        Console.WriteLine("               IsBatcherCheckpointAligned (batcher last-ack vs durable settlement checkpoint)");
        Console.WriteLine("               OpenBatchAgeMillis / IsOpenBatchPastMaxAge (seal-by-age overdue when true)");
        Console.WriteLine("               StartMetricsHttp /readyz defaults to IsOfflinePassportComplete; /healthprobe → FormatHealthProbeJson; /operatorstatus → FormatOperatorStatusJsonAsync");
        Console.WriteLine("               GatewayHost StartMetricsHttp (Open* metricsPlugin:) wires /readyz + /healthprobe + /operatorstatus (FormatOperatorStatusJson)");
        Console.WriteLine("  host bridge= LocalHost.ProcessDeposit / ProcessReadyDeposits / ScanAndProcessReadyDepositsAsync");
        Console.WriteLine("               ConsumedDepositCount / DepositSourceReadyCount / DepositSourceReservedCount / DepositSourceSoftConsumedCount");
        Console.WriteLine("               IsSettlementEnabled / L1FinalityDepth / HasL1RpcEndpoint / ExpectedNetwork");
        Console.WriteLine("               HasSettlementManagerHash / HasForcedInclusionHash / HasSharedBridgeHash / HasMessageRouterHash");
        Console.WriteLine("               HasL2BridgeHash / HasMessageOutbox");
        Console.WriteLine("               ForcedInclusionDeploymentHeight / SharedBridgeDeploymentHeight");
        Console.WriteLine("               StageWithdrawal / ProveAsync / HasOverdueForcedInclusionAsync / L1InboxPendingCount");
        Console.WriteLine("               HasForcedInclusionFinalizer / HasSettlementClient / HasTransactionSender");
        Console.WriteLine("  host settle= LocalHost.GetLatestDurableCheckpointAsync / GetInitialStateRootAsync / LatestCheckpointBatchNumber / InitialStateRoot");
        Console.WriteLine("  host status= LocalHost.FormatOperatorStatusJsonAsync / WriteOperatorStatusAsync(path) / GET /operatorstatus");
        Console.WriteLine("               (SettlementRetryCount / SettlementConfirmationLagBatches top-level probe parity + Recovery)");
        Console.WriteLine("               LocalHost.GetHealthProbeAsync / FormatHealthProbeJson / WriteHealthProbeAsync / GET /healthprobe");
        Console.WriteLine("               GatewayHost.FormatOperatorStatusJson / WriteOperatorStatusAsync (incl. MetricsConfiguredPort/BindAddress/MaxConcurrentConnections);");
        Console.WriteLine("               GatewayHost.GetHealthProbe / FormatHealthProbeJson / WriteHealthProbeAsync (same metrics soft config + chainDirectory)");
        Console.WriteLine("  host prom  = LocalHost/GatewayHost WritePrometheusMetricsAsync; GatewayHost.IsPublicationConfigured");
        Console.WriteLine("               (see l1.wireproduction-notes.json when --from-deploy-report was used)");
        return 0;
    }

    private static void InstallConfig(string destination, byte[] bytes)
    {
        var temp = destination + $".tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, destination, overwrite: false);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static bool TryLoadReviewedConfig(
        string[] args,
        string option,
        string destinationPath,
        out byte[]? configBytes,
        out string error)
    {
        configBytes = null;
        error = "";
        var configuredSource = ArgUtil.Get(args, option, "");
        if (configuredSource.Length == 0) return true;

        try
        {
            var sourcePath = Path.GetFullPath(configuredSource);
            if (!File.Exists(sourcePath))
            {
                error = $"Neo.CLI config not found: {sourcePath}";
                return false;
            }
            configBytes = File.ReadAllBytes(sourcePath);
            // Windows editors may include a UTF-8 BOM. Skip it only for parsing and
            // preserve the reviewed bytes when comparing and copying the file.
            var json = configBytes.AsMemory();
            if (json.Span.StartsWith(System.Text.Encoding.UTF8.Preamble))
                json = json[System.Text.Encoding.UTF8.Preamble.Length..];
            using var document = JsonDocument.Parse(json, L2ChainConfigJsonReader.DocumentOptions);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException("Expected a JSON object at the root.");
            if (Directory.Exists(destinationPath))
            {
                error = $"Expected a Neo.CLI configuration file, found directory: {destinationPath}";
                return false;
            }
            if (File.Exists(destinationPath))
            {
                if (!File.ReadAllBytes(destinationPath).AsSpan().SequenceEqual(configBytes))
                {
                    error = $"Refusing to overwrite existing Neo.CLI config: {destinationPath}";
                    return false;
                }
                configBytes = null;
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error = $"Invalid Neo.CLI config for {option}: {exception.Message}";
            return false;
        }
        return true;
    }
}
