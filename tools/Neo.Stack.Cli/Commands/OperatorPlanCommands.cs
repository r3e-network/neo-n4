using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Neo.Extensions.VM;
using Neo.L2;
using Neo.L2.Batch;
using Neo.L2.Settlement.Rpc;
using Neo.L2.State;
using Neo.SmartContract;
using Neo.VM;

namespace Neo.Stack.Cli.Commands;

/// <summary>
/// neo-stack operator subcommands. Each validates inputs and prints a deterministic
/// dry-run plan; transaction-producing commands also support explicit signed broadcast
/// through the shared wallet/KMS boundary. Per IMPLEMENTATION_STATUS Phase 6,
/// all 12 neo-stack subcommands are functional. This file hosts register-chain,
/// submit-batch, and start-{sequencer,batcher,prover};
/// create-chain, init-l2, validate, scaffold-executor, new-l2, and list-templates
/// have their own files.
/// </summary>
internal static class RegisterChainCommand
{
    public static Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default,
        HttpClient? httpClient = null, IExternalSignerCommandRunner? runner = null)
    {
        if (!ArgUtil.ValidateOptions(args,
            [
                "--l1", "--chain-id", "--output", "--path", "--genesis-manifest", "--genesis-state-root",
                "--from-deploy-report", "--operator", "--verifier", "--bridge", "--message", "--rollup-hub",
                "--chain-registry", .. OperatorTransactionBroadcaster.ValueOptions()
            ], "--broadcast", "--dry-run", "--allow-insecure-http"))
            return Task.FromResult(1);
        var dryRun = ArgUtil.HasFlag(args, "--dry-run");
        var broadcast = ArgUtil.HasFlag(args, "--broadcast");
        if (ArgUtil.HasOption(args, "--rollup-hub") && ArgUtil.HasOption(args, "--chain-registry"))
        {
            Console.Error.WriteLine("Specify only one of --rollup-hub and its alias --chain-registry.");
            return Task.FromResult(1);
        }
        if (dryRun && broadcast)
        {
            Console.Error.WriteLine("--dry-run cannot be combined with --broadcast.");
            return Task.FromResult(1);
        }
        if (cancellationToken.IsCancellationRequested) return Task.FromResult(130);

        var l1 = ArgUtil.Get(args, "--l1", "");
        var rawChainId = ArgUtil.Get(args, "--chain-id", "1001");
        if (!uint.TryParse(rawChainId, out var parsedChainId))
        {
            Console.Error.WriteLine($"--chain-id must be a non-negative integer, got '{rawChainId}'");
            return Task.FromResult(1);
        }
        var chainId = Neo.L2.ChainIdValidator.ValidateL2(parsedChainId, "--chain-id");
        // Accept both --output (matches the Quick-path walkthrough in
        // launching-an-l2.md + create-chain primary flag) and --path (kept for
        // backwards compat). --output takes precedence when both supplied, mirroring
        // InitL2Command + StartCommandPreflight. Without this, the documented
        // 5-command path `neo-stack register-chain --chain-id N --output ./my-l2`
        // silently fell back to ./chain-N and either ran with the wrong dir or
        // exited with "Missing config".
        var outputFlag = ArgUtil.Get(args, "--output", "");
        var chainDir = outputFlag.Length > 0
            ? outputFlag
            : ArgUtil.Get(args, "--path", $"./chain-{chainId}");

        var configPath = System.IO.Path.Combine(chainDir, "chain.config.json");
        if (!System.IO.File.Exists(configPath))
        {
            Console.Error.WriteLine($"Missing config: {configPath}");
            Console.Error.WriteLine("Run `neo-stack create-chain --chain-id <id>` first.");
            return Task.FromResult(2);
        }

        // Read + display the config so the operator knows exactly what would land on L1.
        string configJson;
        try
        {
            configJson = System.IO.File.ReadAllText(configPath);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"failed to read {configPath}: {ex.Message}");
            return Task.FromResult(3);
        }

        try
        {
            using var config = System.Text.Json.JsonDocument.Parse(configJson, L2ChainConfigJsonReader.DocumentOptions);
            var fields = ChainConfigPreflight.ReadLaunchFields(config.RootElement, chainId);
            if (fields.Proof is { } proof)
                ChainConfigPreflight.ReportProofRoute(proof, fields.Security);
        }
        catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine($"Invalid {configPath}: {ex.Message}");
            return Task.FromResult(4);
        }

        // Check the trust anchor before installing any deployment-report artifacts.
        UInt256? genesisStateRoot = null;
        var manifest = ArgUtil.Get(args, "--genesis-manifest", "");
        var defaultManifest = Path.Combine(chainDir, BootstrapGenesisCommand.ManifestFileName);
        if (manifest.Length == 0 && File.Exists(defaultManifest)) manifest = defaultManifest;
        if (manifest.Length > 0)
        {
            try
            {
                genesisStateRoot = L2GenesisManifest.ReadInitialStateRoot(manifest, chainId);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                Console.Error.WriteLine($"Failed to read --genesis-manifest '{manifest}': {ex.Message}");
                return Task.FromResult(4);
            }
        }
        var explicitValue = ArgUtil.Get(args, "--genesis-state-root", "");
        if (explicitValue.Length > 0)
        {
            if (!UInt256.TryParse(explicitValue, out var explicitRoot) || explicitRoot is null || explicitRoot.Equals(UInt256.Zero))
            {
                Console.Error.WriteLine("--genesis-state-root must be a valid non-zero UInt256");
                return Task.FromResult(4);
            }
            if (genesisStateRoot is not null && !genesisStateRoot.Equals(explicitRoot))
            {
                Console.Error.WriteLine("--genesis-state-root differs from --genesis-manifest initialStateRoot");
                return Task.FromResult(4);
            }
            genesisStateRoot = explicitRoot;
        }

        var deployReportPath = ArgUtil.Get(args, "--from-deploy-report", "");
        NeoHubDeployReport? deployReport = null;
        if (deployReportPath.Length > 0)
        {
            try
            {
                deployReport = NeoHubDeployReport.Load(deployReportPath);
                if (deployReport.IsDryRun && broadcast)
                {
                    Console.Error.WriteLine("A dry-run deployment report cannot be used with --broadcast.");
                    return Task.FromResult(4);
                }
                if (deployReport.L2ChainId != chainId)
                {
                    Console.Error.WriteLine(
                        $"--chain-id {chainId} differs from deploy report l2ChainId {deployReport.L2ChainId}");
                    return Task.FromResult(4);
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"failed to load --from-deploy-report: {ex.Message}");
                return Task.FromResult(4);
            }
        }

        var target = ArgUtil.Get(args, "--rollup-hub",
            ArgUtil.Get(args, "--chain-registry", deployReport?.ChainRegistry.ToString() ?? ""));
        var chainRegistry = UInt160.Zero;
        if (target.Length > 0 && (!UInt160.TryParse(target, out chainRegistry) || chainRegistry == UInt160.Zero))
        {
            Console.Error.WriteLine("--rollup-hub (or --chain-registry) must be a non-zero UInt160.");
            return Task.FromResult(5);
        }
        var endpointRc = OperatorTransactionBroadcaster.ReadEndpoint(args, "", false, out _, out var network);
        if (endpointRc != 0) return Task.FromResult(endpointRc);
        if (deployReport is not null)
        {
            if (ArgUtil.HasOption(args, "--expected-network") && network != deployReport.Network)
            {
                Console.Error.WriteLine($"--expected-network differs from deployment network {deployReport.Network}.");
                return Task.FromResult(4);
            }
            if (chainRegistry != deployReport.ChainRegistry)
            {
                Console.Error.WriteLine($"Registration target differs from deployment registry {deployReport.ChainRegistry}.");
                return Task.FromResult(4);
            }
            if (broadcast)
            {
                if (!ArgUtil.HasOption(args, "--rpc")) args = AppendFlag(args, "--rpc", deployReport.Rpc);
                if (!ArgUtil.HasOption(args, "--expected-network"))
                    args = AppendFlag(args, "--expected-network", deployReport.Network.ToString(System.Globalization.CultureInfo.InvariantCulture));
                endpointRc = OperatorTransactionBroadcaster.ReadEndpoint(args, "", true, out _, out _);
                if (endpointRc != 0) return Task.FromResult(endpointRc);
            }
        }

        if (!OperatorTransactionSignerFactory.ValidatePreview(args, "", out var signerError))
        {
            Console.Error.WriteLine(signerError);
            return Task.FromResult(12);
        }
        Console.WriteLine($"Registration plan for chain {chainId}:");
        if (l1.Length > 0) Console.WriteLine($"  L1 label        : {l1}");
        if (deployReport is not null || ArgUtil.HasOption(args, "--expected-network"))
            Console.WriteLine($"  L1 network magic: {deployReport?.Network ?? network}");
        Console.WriteLine("  Target contract : NeoHub.RollupHub (ChainRegistry)");
        Console.WriteLine("  Method          : registerChain");
        Console.WriteLine($"  Config source   : {configPath}");
        Console.WriteLine();

        var operatorHash = ArgUtil.Get(args, "--operator", deployReport?.GovernanceController.ToString() ?? "");
        var verifierHash = ArgUtil.Get(args, "--verifier", deployReport?.VerifierRegistry.ToString() ?? "");
        var bridgeHash = ArgUtil.Get(args, "--bridge", deployReport?.SharedBridge.ToString() ?? "");
        var messageHash = ArgUtil.Get(args, "--message", deployReport?.MessageRouter.ToString() ?? "");

        if (operatorHash.Length > 0 && verifierHash.Length > 0
            && bridgeHash.Length > 0 && messageHash.Length > 0)
        {
            try
            {
                if (genesisStateRoot is null)
                {
                    Console.Error.WriteLine(
                        "--genesis-state-root <non-zero UInt256> or --genesis-manifest <path> is required "
                        + "with the four L1 contract hashes");
                    return Task.FromResult(4);
                }
                var config = L2ChainConfigJsonReader.FromJson(chainId, configJson,
                    operatorHash, verifierHash, bridgeHash, messageHash);
                if (deployReport is not null && (config.BridgeAdapter != deployReport.SharedBridge
                    || config.MessageAdapter != deployReport.MessageRouter || config.Verifier != deployReport.VerifierRegistry))
                {
                    Console.Error.WriteLine("Bridge, message and verifier hashes must match --from-deploy-report. "
                        + "To use independent settings, supply all four hashes without a report.");
                    return Task.FromResult(4);
                }
                var bytes = L2ChainConfigSerializer.Encode(config);
                if (chainRegistry != UInt160.Zero) Console.WriteLine($"  Registration target: {chainRegistry}");
                if (deployReport is { IsDryRun: true })
                {
                    Console.WriteLine("  Simulation only. No deployment settings installed. Do not submit these hashes.");
                }
                else if (dryRun)
                {
                    Console.WriteLine("  Offline preview. No deployment settings installed.");
                }
                else if (deployReport is not null)
                {
                    var written = deployReport.WriteOperatorArtifacts(chainDir, configJson, initializeNodePlugins: false);
                    Console.WriteLine($"  Deploy report   : {deployReportPath}");
                    Console.WriteLine($"  Report registry : {deployReport.ChainRegistry}");
                    foreach (var artifact in written.Distinct(StringComparer.Ordinal))
                        Console.WriteLine($"  Verified        : {Path.Combine(chainDir, artifact)}");
                    Console.WriteLine();
                }
                Console.WriteLine($"  Operator        : {operatorHash}");
                Console.WriteLine($"  Verifier        : {verifierHash}");
                Console.WriteLine($"  Bridge          : {bridgeHash}");
                Console.WriteLine($"  Message         : {messageHash}");
                Console.WriteLine(
                    $"  Args            : (chainId={chainId}, configBytes=<{bytes.Length} bytes>, genesisStateRoot={genesisStateRoot})");
                Console.WriteLine();
                Console.WriteLine($"  configBytes (hex, copy-pasteable):");
                Console.WriteLine($"  0x{Convert.ToHexString(bytes).ToLowerInvariant()}");
                if (deployReport is { IsDryRun: true }) return Task.FromResult(0);
                if (broadcast)
                {
                    if (chainRegistry == UInt160.Zero)
                    {
                        Console.Error.WriteLine("--rollup-hub (or --chain-registry) is required with --broadcast "
                            + "unless --from-deploy-report supplies the registry.");
                        return Task.FromResult(5);
                    }
                    using var scriptBuilder = new ScriptBuilder();
                    scriptBuilder.EmitDynamicCall(
                        chainRegistry,
                        "registerChain",
                        chainId,
                        bytes,
                        genesisStateRoot);
                    var plan = new OperatorTransactionBroadcaster.Invocation(
                        "", scriptBuilder.ToArray(), $"RollupHub registration for chain {chainId}",
                        (rpc, ct) => VerifyRegistrationAsync(rpc, chainRegistry, chainId, genesisStateRoot, bytes, ct),
                        ReadbackErrorCode: 17);
                    return OperatorTransactionBroadcaster.BroadcastAllAsync(args, [plan], httpClient, cancellationToken, runner);
                }
                Console.WriteLine();
                Console.WriteLine("Next steps:");
                Console.WriteLine(dryRun
                    ? "  1. Replace --dry-run with --broadcast after reviewing the plan."
                    : "  1. Add --broadcast after reviewing the plan.");
                Console.WriteLine(deployReport is null
                    ? "     Supply --rpc <url>, --expected-network <magic> and --rollup-hub <hash>."
                    : "     RPC, network magic and registry default to the deployment report.");
                Console.WriteLine("  2. Sign with NEO_N4_OPERATOR_WIF or --signer-command (docs/operator-signer-command-protocol.md).");
                Console.WriteLine("     The CLI verifies active status, genesis root and the complete registered configuration after confirmation.");
                return Task.FromResult(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"failed to prepare registration: {ex.Message}");
                return Task.FromResult(4);
            }
        }

        if (broadcast || operatorHash.Length > 0 || verifierHash.Length > 0 || bridgeHash.Length > 0 || messageHash.Length > 0)
        {
            Console.Error.WriteLine("Registration requires all four contract hashes " +
                "(--operator, --verifier, --bridge, --message) or a complete --from-deploy-report.");
            return Task.FromResult(4);
        }

        var rootText = genesisStateRoot?.ToString() ?? "<required>";
        Console.WriteLine($"  Args            : (chainId={chainId}, configBytes=<encoded>, genesisStateRoot={rootText})");
        Console.WriteLine($"  Config size     : {configJson.Length} characters of JSON");
        Console.WriteLine();
        Console.WriteLine($"--- chain config preview ---");
        Console.WriteLine(configJson.Length > 600 ? configJson[..600] + "…" : configJson);
        Console.WriteLine($"--- end ---");
        Console.WriteLine();
        Console.WriteLine($"Next steps for production registration:");
        Console.WriteLine($"  1. Run `neo-hub-deploy deploy-testnet` (or scaffold+plan+wallet) for L1 NeoHub.");
        var location = $"--chain-id {chainId} --output {ArgUtil.QuotePath(chainDir)}";
        if (genesisStateRoot is null)
            Console.WriteLine($"     Create the genesis manifest with neo-stack bootstrap-genesis {location}");
        var anchor = manifest.Length == 0 && genesisStateRoot is not null
            ? $"--genesis-state-root {genesisStateRoot}"
            : $"--genesis-manifest {ArgUtil.QuotePath(manifest.Length > 0 ? manifest : defaultManifest)}";
        Console.WriteLine("  2. Supply your deployment report to generate the canonical 91-byte configBytes hex.");
        Console.WriteLine($"     neo-stack register-chain {location} {anchor} --from-deploy-report deploy-report.json");
        Console.WriteLine("     Alternatively, replace --from-deploy-report with --operator, --verifier, --bridge and --message.");
        Console.WriteLine($"  3. Sign + submit registerChain({chainId}, <configBytes>, {genesisStateRoot?.ToString() ?? "<genesisStateRoot>"}) via --broadcast or wallet.");
        Console.WriteLine($"  4. Check RollupHub isActive, getGenesisStateRoot and getChainConfig for chain {chainId}.");
        Console.WriteLine();
        Console.WriteLine($"(Wallet integration is operator-specific — wire your signer via Neo.L2.Settlement.Rpc.RpcSettlementClient.)");
        return Task.FromResult(0);
    }

    private static string[] AppendFlag(string[] args, string flag, string value)
    {
        var next = new string[args.Length + 2];
        args.CopyTo(next, 0);
        next[^2] = flag;
        next[^1] = value;
        return next;
    }

    private static async ValueTask VerifyRegistrationAsync(JsonRpcClient rpc, UInt160 hub, uint chainId,
        UInt256 expectedGenesisRoot, byte[] expectedConfig, CancellationToken cancellationToken)
    {
        var observed = await RpcContractReader.ReadChainRegistrationAsync(rpc, hub, chainId, cancellationToken)
            .ConfigureAwait(false);
        if (!observed.Active)
            throw new OperatorTransactionBroadcaster.VerificationException(15, $"RollupHub.isActive({chainId}) is false.");
        if (observed.GenesisRoot != expectedGenesisRoot)
            throw new OperatorTransactionBroadcaster.VerificationException(16,
                $"getGenesisStateRoot({chainId})={observed.GenesisRoot} differs from submitted genesis {expectedGenesisRoot}.");
        if (!observed.Config.Span.SequenceEqual(expectedConfig))
            throw new OperatorTransactionBroadcaster.VerificationException(18,
                $"RollupHub.getChainConfig({chainId}) differs from the submitted {expectedConfig.Length}-byte configuration. "
                + "Check for a subsequent registration or governance update.");

        Console.WriteLine($"  RollupHub       : {hub}");
        Console.WriteLine($"  Genesis root    : {observed.GenesisRoot}");
        Console.WriteLine($"  Chain state     : active, {expectedConfig.Length} configuration bytes matched");
    }
}

internal static class SubmitBatchCommand
{
    /// <summary>
    /// Runs submit-batch. <paramref name="httpClient"/> is forwarded to the shared
    /// broadcaster so tests can drive the whole sign-broadcast-confirm path against an
    /// in-process <see cref="HttpMessageHandler"/>; the CLI passes none and the
    /// broadcaster allocates its own client.
    /// </summary>
    public static async Task<int> RunAsync(string[] args, HttpClient? httpClient = null,
        CancellationToken cancellationToken = default)
    {
        if (!ArgUtil.ValidateOptions(args,
            ["--file", "--public-inputs", "--l1-message-hash", "--block-context-hash", "--forced-inclusion-count",
             "--rollup-hub", "--settlement-manager", .. OperatorTransactionBroadcaster.ValueOptions()],
            "--dry-run", "--broadcast", "--atomic-finalize", "--allow-insecure-http"))
            return 1;
        var broadcast = ArgUtil.HasFlag(args, "--broadcast");
        if (broadcast && ArgUtil.HasFlag(args, "--dry-run"))
        {
            Console.Error.WriteLine("--dry-run cannot be combined with --broadcast.");
            return 1;
        }
        if (ArgUtil.HasOption(args, "--rollup-hub") && ArgUtil.HasOption(args, "--settlement-manager"))
        {
            Console.Error.WriteLine("Specify only one of --rollup-hub and its alias --settlement-manager.");
            return 1;
        }
        if (cancellationToken.IsCancellationRequested) return 130;
        if (!broadcast)
        {
            var rc = OperatorTransactionBroadcaster.ReadEndpoint(args, "", false, out _, out _);
            if (rc != 0) return rc;
            if (!OperatorTransactionSignerFactory.ValidatePreview(args, "", out var error))
            {
                Console.Error.WriteLine(error);
                return 12;
            }
        }
        var batchFile = ArgUtil.Get(args, "--file", "");
        if (string.IsNullOrEmpty(batchFile))
        {
            Console.Error.WriteLine("--file <path> is required");
            return 1;
        }
        if (!System.IO.File.Exists(batchFile))
        {
            Console.Error.WriteLine($"batch file not found: {batchFile}");
            return 2;
        }

        // Read + decode the batch via BatchSerializer. Pre-flight validation surfaces a
        // bad encoding here (clear error message) instead of at L1 (opaque revert).
        byte[] bytes;
        try
        {
            using var stream = File.OpenRead(batchFile);
            var length = stream.Length;
            if (length > BatchSerializer.MaxCommitmentSize)
            {
                Console.Error.WriteLine($"batch decode failed: {length} bytes exceeds the encoding limit of {BatchSerializer.MaxCommitmentSize} bytes.");
                return 4;
            }
            bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1)
                throw new IOException("Batch file changed while being read.");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"failed to read {batchFile}: {ex.Message}");
            return 3;
        }

        Neo.L2.L2BatchCommitment commitment;
        try
        {
            commitment = BatchSerializer.Decode(bytes);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"batch decode failed: {ex.Message}");
            Console.Error.WriteLine("Submit aborted — fix the encoding before re-running.");
            return 4;
        }

        Console.WriteLine($"Decoded batch from {batchFile} ({bytes.Length} bytes):");
        Console.WriteLine($"  chainId       : {commitment.ChainId}");
        Console.WriteLine($"  batchNumber   : {commitment.BatchNumber}");
        Console.WriteLine($"  blocks        : {commitment.FirstBlock}-{commitment.LastBlock}");
        Console.WriteLine($"  preStateRoot  : {commitment.PreStateRoot}");
        Console.WriteLine($"  postStateRoot : {commitment.PostStateRoot}");
        Console.WriteLine($"  proofType     : {commitment.ProofType} ({commitment.Proof.Length} bytes)");
        Console.WriteLine($"  publicInputHash: {commitment.PublicInputHash}");
        if (RpcSettlementClient.GetSubmissionError(commitment) is { } reason)
        {
            if (!broadcast)
            {
                Console.WriteLine($"\u26a0 Inspection only. {reason}");
                return 0;
            }
            Console.Error.WriteLine($"Submit aborted. {reason}");
            return 4;
        }

        var atomicFinalize = ArgUtil.HasFlag(args, "--atomic-finalize")
            || commitment.ProofType == ProofType.Zk;
        var method = atomicFinalize ? "submitAndFinalizeBatchV2" : "submitBatchV2";
        var target = ArgUtil.FirstNonEmpty(ArgUtil.Get(args, "--rollup-hub", ""),
            ArgUtil.Get(args, "--settlement-manager", ""));
        var settlementManager = UInt160.Zero;
        if ((broadcast || target.Length > 0) &&
            (!UInt160.TryParse(target, out settlementManager) || settlementManager == UInt160.Zero))
        {
            Console.Error.WriteLine("--rollup-hub (or --settlement-manager) must be a non-zero UInt160 for broadcast.");
            return 5;
        }

        if (!TryResolveInputs(args, commitment, broadcast,
                out var l1MessageHash, out var blockContextHash, out var forcedInclusionCount))
            return 6;

        if (broadcast)
        {
            using var scriptBuilder = new ScriptBuilder();
            scriptBuilder.EmitDynamicCall(
                settlementManager,
                method,
                CallFlags.All,
                bytes,
                l1MessageHash.GetSpan().ToArray(),
                blockContextHash.GetSpan().ToArray(),
                forcedInclusionCount);

            var broadcastRc = await OperatorTransactionBroadcaster.BroadcastAsync(
                args,
                scriptBuilder.ToArray(),
                $"batch {commitment.ChainId}/{commitment.BatchNumber} submission ({method})",
                httpClient, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (broadcastRc != 0)
            {
                Console.Error.WriteLine($"Batch submission failed with exit code {broadcastRc}");
                return broadcastRc;
            }

            // Emit structured confirmation
            Console.WriteLine();
            Console.WriteLine($"✓ Batch {commitment.BatchNumber} submitted to L1 RollupHub:");
            Console.WriteLine($"  Method           : {method}");
            Console.WriteLine($"  Chain ID         : {commitment.ChainId}");
            Console.WriteLine($"  Block range      : {commitment.FirstBlock}-{commitment.LastBlock}");
            Console.WriteLine($"  Pre-state root   : {commitment.PreStateRoot}");
            Console.WriteLine($"  Post-state root  : {commitment.PostStateRoot}");
            Console.WriteLine($"  Proof type       : {commitment.ProofType}");
            Console.WriteLine($"  Atomic finalize  : {(atomicFinalize ? "true" : "false")}");
            return 0;
        }
        Console.WriteLine();
        Console.WriteLine($"Planned RollupHub method: {method}. Proof and live chain state have not been verified.");
        if (!atomicFinalize)
            Console.WriteLine("This submits a pending batch. Use --atomic-finalize to submit and finalize together.");
        Console.WriteLine("To submit, provide --broadcast, RPC, network, contract, public inputs and a signer.");
        return 0;
    }

    private static bool TryResolveInputs(string[] args, L2BatchCommitment commitment, bool broadcast,
        out UInt256 l1MessageHash, out UInt256 blockContextHash, out uint forcedCount)
    {
        l1MessageHash = blockContextHash = UInt256.Zero;
        forcedCount = 0;
        var path = ArgUtil.Get(args, "--public-inputs", "");
        var hasFields = ArgUtil.HasOption(args, "--l1-message-hash") ||
            ArgUtil.HasOption(args, "--block-context-hash") || ArgUtil.HasOption(args, "--forced-inclusion-count");
        PublicInputs inputs;
        if (path.Length != 0)
        {
            if (hasFields)
            {
                Console.Error.WriteLine("--public-inputs supplies both hashes and the count. Omit --l1-message-hash, --block-context-hash and --forced-inclusion-count.");
                return false;
            }
            try
            {
                using var file = File.OpenRead(path);
                Span<byte> data = stackalloc byte[BatchSerializer.PublicInputsSize];
                if (file.Length != data.Length)
                    throw new InvalidDataException($"Expected {data.Length} bytes for V2, got {file.Length}.");
                file.ReadExactly(data);
                if (file.ReadByte() != -1)
                    throw new IOException("Public inputs changed while being read.");
                inputs = BatchSerializer.DecodePublicInputs(data);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Invalid --public-inputs '{path}'. {ex.Message}");
                return false;
            }
            if (inputs.BlockContextHash == UInt256.Zero)
            {
                Console.Error.WriteLine("--public-inputs requires a non-zero BlockContextHash.");
                return false;
            }
            l1MessageHash = inputs.L1MessageHash;
            blockContextHash = inputs.BlockContextHash;
            forcedCount = inputs.ForcedInclusionCount;
        }
        else
        {
            if (!broadcast && !hasFields)
            {
                Console.WriteLine("No public inputs supplied. Add --public-inputs <V2 file> to check the commitment offline.");
                return true;
            }
            if (!TryParseHash256(args, "--l1-message-hash", out l1MessageHash, allowZero: true)
                || !TryParseHash256(args, "--block-context-hash", out blockContextHash))
                return false;
            if (!uint.TryParse(ArgUtil.Get(args, "--forced-inclusion-count", "0"),
                    System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out forcedCount)
                || forcedCount > ForcedQueueBinding.MaxEntriesPerBatch)
            {
                Console.Error.WriteLine($"--forced-inclusion-count must be an integer in [0, {ForcedQueueBinding.MaxEntriesPerBatch}]");
                return false;
            }

            // A non-empty binding depends on the L1 queue entries, never on count alone.
            if (forcedCount > 0)
            {
                Console.WriteLine($"Forced entries: {forcedCount}. Cannot check PublicInputHash offline without --public-inputs. " +
                    "Broadcast requires RollupHub simulation before signing.");
                return true;
            }
            inputs = PublicInputs.FromCommitment(commitment, l1MessageHash, blockContextHash, 0,
                ForcedQueueBinding.Compute(commitment.ChainId, 0, []));
        }

        if (StateRootCalculator.GetPublicInputError(commitment, inputs) is { } reason)
        {
            Console.Error.WriteLine($"Invalid public inputs. {reason}");
            return false;
        }
        Console.WriteLine($"V2 public inputs match the commitment. Forced entries: {forcedCount}.");
        return true;
    }

    private static bool TryParseHash256(string[] args, string option, out UInt256 hash, bool allowZero = false)
    {
        var value = ArgUtil.Get(args, option, "");
        if (UInt256.TryParse(value, out var parsed)
            && parsed is not null
            && (allowZero || parsed != UInt256.Zero))
        {
            hash = parsed;
            return true;
        }
        Console.Error.WriteLine(allowZero
            ? $"{option} <UInt256> is required when supplying hashes. Alternatively use --public-inputs <V2 file>."
            : $"{option} <non-zero UInt256> is required when supplying hashes. Alternatively use --public-inputs <V2 file>.");
        hash = UInt256.Zero;
        return false;
    }
}
