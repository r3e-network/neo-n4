using System.Globalization;
using System.Net;
using System.Text;
using Neo.Cryptography.ECC;
using Neo.Extensions.VM;
using Neo.Json;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.Wallets;
using NeoECPoint = Neo.Cryptography.ECC.ECPoint;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Neo.Hub.Deploy.UnitTests")]

namespace Neo.Hub.Deploy;

/// <summary>
/// Live Neo N3 testnet deployment runner for the canonical NeoHub bundle.
/// </summary>
public static partial class LiveDeployCommand
{
    private const string DefaultRpc = "https://testnet1.neo.coz.io:443";
    private const string DefaultWifEnv = "NEO_N4_TESTNET_WIF";
    private const string DefaultGasHash = "0xd2a4cff31913016155e38e474a2c06d08be276cf";
    private const long DefaultForcedInclusionFee = 100_000L; // 0.001 GAS.
    private const byte ProofSystemSp1 = 1;

    // Mirrors Neo.Plugins.L2Gateway.Sp1GatewayProofProver.RecursiveAggregationBackendId. This tool
    // does not reference the gateway plugin, so the literal is paired the same way ProofSystemSp1 is.
    private const byte GatewayRecursiveAggregationBackend = 0xC2;
    private const uint ValidUntilDelta = 100;

    internal static UInt160 NativeGasHash { get; } = UInt160.Parse(DefaultGasHash);

    /// <summary>Run the live deployment command.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        RejectUnsupportedForcedInclusionFeeRecipient(args);
        if (!ArgUtil.ValidateOptions(args,
            ["--rpc", "--plan", "--wif-env", "--output", "--max-steps", "--sp1-program-vkey",
             "--l2-chain-id", "--fraud-replay-domain", "--gateway-program-vkey", "--gateway-replay-domain",
             "--expected-network", "--forced-inclusion-fee", "--governance-council", "--governance-threshold",
             "--emergency-council", "--l2-payout-relay-account", "--gas-hash"],
            "--dry-run", "--no-skip-existing", "--no-postdeploy", "--no-smoke")) return 1;

        var rpcEndpoint = ParseAndValidateRpcEndpoint(ArgUtil.Get(args, "--rpc", DefaultRpc));
        var rpcUrl = rpcEndpoint.AbsoluteUri;
        var reportedRpc = RedactRpcEndpoint(rpcEndpoint);
        var planPath = ArgUtil.Get(args, "--plan", "");
        var wifEnv = ArgUtil.Get(args, "--wif-env", DefaultWifEnv);
        var output = ArgUtil.Get(args, "--output", DefaultReportPath());
        if (!ArgUtil.HasDistinctOutput(planPath, output)) return 1;
        var dryRun = ArgUtil.HasFlag(args, "--dry-run");
        var skipExisting = !ArgUtil.HasFlag(args, "--no-skip-existing");
        var runPostDeploy = !ArgUtil.HasFlag(args, "--no-postdeploy");
        var runSmoke = !ArgUtil.HasFlag(args, "--no-smoke");
        var maxSteps = ParseOptionalInt(ArgUtil.Get(args, "--max-steps", ""));
        var sp1ProgramVKey = ParseSp1ProgramVKey(ArgUtil.Get(args, "--sp1-program-vkey", ""));
        var l2ChainId = ParseRequiredL2ChainId(ArgUtil.Get(args, "--l2-chain-id", ""));
        var fraudReplayDomain = ParseRequiredFraudReplayDomain(
            ArgUtil.Get(args, "--fraud-replay-domain", ""));
        var gatewayProgramVKey = ParseGatewayProgramVKey(
            ArgUtil.Get(args, "--gateway-program-vkey", ""));
        var gatewayReplayDomain = ParseRequiredGatewayReplayDomain(
            ArgUtil.Get(args, "--gateway-replay-domain", ""));
        var expectedNetwork = ParseRequiredNetwork(ArgUtil.Get(args, "--expected-network", ""));
        var forcedInclusionFee = ParsePositiveForcedInclusionFee(
            ArgUtil.Get(args, "--forced-inclusion-fee", DefaultForcedInclusionFee.ToString(CultureInfo.InvariantCulture)));
        var governanceCouncil = ParseGovernanceCouncil(
            ArgUtil.Get(args, "--governance-council", ""));
        var governanceThreshold = ParseGovernanceThreshold(
            ArgUtil.Get(args, "--governance-threshold", ""), governanceCouncil.Count);

        ValidateProductionSafetyOptions(dryRun, runPostDeploy, runSmoke, maxSteps);

        var wif = Environment.GetEnvironmentVariable(wifEnv);
        if (string.IsNullOrWhiteSpace(wif))
        {
            Console.Error.WriteLine($"{wifEnv} is required; pass --wif-env <name> to use another environment variable.");
            return 1;
        }

        using var rpc = new LiveRpcClient(rpcUrl);
        var version = await rpc.CallAsync("getversion");
        var protocol = version.GetProperty("protocol");
        var network = protocol.GetProperty("network").GetUInt32();
        var addressVersion = protocol.GetProperty("addressversion").GetByte();
        if (network != expectedNetwork)
            throw new InvalidOperationException(
                $"RPC network mismatch: expected {expectedNetwork}, endpoint reports {network}");

        var key = ImportWif(wif);
        var sender = Contract.CreateSignatureRedeemScript(key.PublicKey).ToScriptHash();
        var emergencyCouncil = ParseRequiredAccount(
            ArgUtil.Get(args, "--emergency-council", ""), addressVersion, "--emergency-council");
        var l2PayoutRelayAccount = ParseRequiredAccount(
            ArgUtil.Get(args, "--l2-payout-relay-account", sender.ToString()),
            addressVersion,
            "--l2-payout-relay-account");
        var ownerAddress = sender.ToAddress(addressVersion);
        var gasHash = UInt160.Parse(ArgUtil.Get(args, "--gas-hash", DefaultGasHash));
        ValidateNativeGasHash(gasHash);
        var baseDirectory = string.IsNullOrWhiteSpace(planPath)
            ? Directory.GetCurrentDirectory()
            : Path.GetDirectoryName(Path.GetFullPath(planPath)) ?? Directory.GetCurrentDirectory();
        var plan = LoadPlan(planPath);
        plan = SubstituteOperatorPlaceholders(
            plan, sender, gasHash, governanceCouncil, governanceThreshold, emergencyCouncil, l2ChainId,
            fraudReplayDomain, l2PayoutRelayAccount);

        var predicted = PredictContractHashes(plan, sender, baseDirectory);
        var bundle = DeployPlanner.Plan(plan, name => predicted[name]);
        var records = new List<Dictionary<string, object?>>();
        WriteReport(output, reportedRpc, network, ownerAddress, sender, sp1ProgramVKey,
            l2ChainId, fraudReplayDomain, gatewayProgramVKey, gatewayReplayDomain, governanceCouncil.Count, governanceThreshold,
            dryRun, records);

        Console.WriteLine("NeoHub live deployment");
        Console.WriteLine($"  rpc: {reportedRpc}");
        Console.WriteLine($"  network: {network}");
        Console.WriteLine($"  signer: {ownerAddress} ({sender})");
        Console.WriteLine($"  external bridge L2 domain: {l2ChainId}");
        Console.WriteLine($"  external bridge payout relay: {l2PayoutRelayAccount}");
        Console.WriteLine($"  restricted-fraud replay domain: {fraudReplayDomain}");
        Console.WriteLine($"  gateway global-root vkey (raw): 0x{Convert.ToHexString(gatewayProgramVKey.GetSpan()).ToLowerInvariant()}");
        Console.WriteLine($"  gateway global-root replay domain: {gatewayReplayDomain}");
        Console.WriteLine($"  gateway aggregation backend: 0x{GatewayRecursiveAggregationBackend:x2}");
        Console.WriteLine($"  forced inclusion fee: {forcedInclusionFee} datoshi (collected by RollupHub)");
        Console.WriteLine($"  governance council: {governanceThreshold}-of-{governanceCouncil.Count}");
        Console.WriteLine($"  dryRun: {dryRun}");
        Console.WriteLine($"  steps: {bundle.Invocations.Count}");
        Console.WriteLine($"  SP1 program vkey (raw): 0x{Convert.ToHexString(sp1ProgramVKey.GetSpan()).ToLowerInvariant()}");
        Console.WriteLine();

        var deployed = 0;
        foreach (var invocation in bundle.Invocations)
        {
            if (maxSteps is not null && deployed >= maxSteps.Value) break;
            deployed++;

            var hash = predicted[invocation.Name];
            var nefPath = ResolvePath(baseDirectory, invocation.NefPath);
            var manifestPath = ResolvePath(baseDirectory, invocation.ManifestPath);
            var nefBytes = await File.ReadAllBytesAsync(nefPath);
            var manifestBytes = await File.ReadAllBytesAsync(manifestPath);
            var manifestJson = Encoding.UTF8.GetString(manifestBytes);
            var existingState = await TryGetContractStateAsync(rpc, hash);

            if (skipExisting && existingState is not null)
            {
                ValidateRemoteContractState(invocation.Name, hash, nefBytes, manifestJson, existingState.Value);
                Console.WriteLine($"[{deployed}/{bundle.Invocations.Count}] reuse {invocation.Name} {hash}");
                records.Add(Record("deploy", invocation.Name, "reused", hash, txHash: null, null, null, null, blockIndex: null));
                WriteReport(output, reportedRpc, network, ownerAddress, sender, sp1ProgramVKey,
                    l2ChainId, fraudReplayDomain, gatewayProgramVKey, gatewayReplayDomain, governanceCouncil.Count, governanceThreshold,
                    dryRun, records);
                continue;
            }

            var deployData = BuildDeployData(invocation.ResolvedDeployData);
            using var sb = new ScriptBuilder();
            sb.EmitDynamicCall(NativeContract.ContractManagement.Hash, "deploy", nefBytes, manifestBytes, deployData);
            var script = sb.ToArray();

            var tx = await BuildSignedTransactionAsync(rpc, script, sender, key, network, "deploy", invocation.Name);
            var txHash = tx.Hash.ToString();
            Console.WriteLine($"[{deployed}/{bundle.Invocations.Count}] deploy {invocation.Name} {hash}");
            Console.WriteLine($"  tx: {txHash}");

            uint? blockIndex = null;
            if (!dryRun)
            {
                await SendTransactionAsync(rpc, tx);
                var execution = await WaitForApplicationLogAsync(rpc, tx.Hash);
                if (execution.VmState != "HALT")
                    throw new InvalidOperationException($"{invocation.Name} deploy failed: {execution.Exception}");
                var deployedState = await TryGetContractStateAsync(rpc, hash);
                if (deployedState is null)
                    throw new InvalidOperationException($"{invocation.Name} tx halted but contract state not found at {hash}");
                ValidateRemoteContractState(invocation.Name, hash, nefBytes, manifestJson, deployedState.Value);
                blockIndex = await TryResolveTransactionBlockIndexAsync(rpc, tx.Hash);
                if (blockIndex is not null)
                    Console.WriteLine($"  blockIndex: {blockIndex}");
            }

            records.Add(Record("deploy", invocation.Name, dryRun ? "dry-run" : "deployed", hash, txHash, tx.SystemFee, tx.NetworkFee, "HALT", blockIndex));
            WriteReport(output, reportedRpc, network, ownerAddress, sender, sp1ProgramVKey,
                l2ChainId, fraudReplayDomain, gatewayProgramVKey, gatewayReplayDomain, governanceCouncil.Count, governanceThreshold,
                dryRun, records);
        }

        if (!dryRun && runPostDeploy)
        {
            foreach (var action in BuildPostDeployCalls(
                predicted,
                gasHash,
                forcedInclusionFee,
                sp1ProgramVKey,
                l2ChainId,
                fraudReplayDomain,
                gatewayProgramVKey,
                gatewayReplayDomain,
                emergencyCouncil))
            {
                if (action.CompletionCheck is not null &&
                    await IsPostDeployActionCompleteAsync(action.CompletionCheck, rpc))
                {
                    Console.WriteLine($"postdeploy {action.Name}: already satisfied");
                    records.Add(Record("postdeploy", action.Name, "reused", action.Contract,
                        txHash: null, null, null, "HALT", blockIndex: null));
                    WriteReport(output, reportedRpc, network, ownerAddress, sender, sp1ProgramVKey,
                        l2ChainId, fraudReplayDomain, gatewayProgramVKey, gatewayReplayDomain, governanceCouncil.Count, governanceThreshold,
                        dryRun, records);
                    continue;
                }

                var tx = await BuildSignedTransactionAsync(rpc, action.Script, sender, key, network, "postdeploy", action.Name);
                Console.WriteLine($"postdeploy {action.Name}");
                Console.WriteLine($"  tx: {tx.Hash}");
                await SendTransactionAsync(rpc, tx);
                var execution = await WaitForApplicationLogAsync(rpc, tx.Hash);
                if (execution.VmState != "HALT")
                    throw new InvalidOperationException($"{action.Name} failed: {execution.Exception}");
                var postBlockIndex = await TryResolveTransactionBlockIndexAsync(rpc, tx.Hash);
                records.Add(Record("postdeploy", action.Name, "executed", action.Contract, tx.Hash.ToString(), tx.SystemFee, tx.NetworkFee, execution.VmState, postBlockIndex));
                WriteReport(output, reportedRpc, network, ownerAddress, sender, sp1ProgramVKey,
                    l2ChainId, fraudReplayDomain, gatewayProgramVKey, gatewayReplayDomain, governanceCouncil.Count, governanceThreshold,
                    dryRun, records);
            }
        }

        if (!dryRun && runSmoke)
        {
            foreach (var smoke in BuildSmokeChecks(
                predicted,
                sender,
                gasHash,
                forcedInclusionFee,
                sp1ProgramVKey,
                l2ChainId,
                fraudReplayDomain,
                gatewayProgramVKey,
                gatewayReplayDomain,
                (uint)governanceCouncil.Count,
                governanceThreshold,
                emergencyCouncil))
            {
                await smoke.RunAsync(rpc);
                Console.WriteLine($"smoke {smoke.Name}: ok");
                records.Add(Record("smoke", smoke.Name, "ok", smoke.Contract, txHash: null, null, null, "HALT", blockIndex: null));
                WriteReport(output, reportedRpc, network, ownerAddress, sender, sp1ProgramVKey,
                    l2ChainId, fraudReplayDomain, gatewayProgramVKey, gatewayReplayDomain, governanceCouncil.Count, governanceThreshold,
                    dryRun, records);
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Deployment evidence written to {output}");
        Console.WriteLine("Skipped operator-specific actions: external committee registration and per-chain L1TxFilter wiring.");
        return 0;
    }

    internal static UInt256 ParseSp1ProgramVKey(string value) =>
        ParseProgramVKey(value, "--sp1-program-vkey");

    internal static UInt256 ParseGatewayProgramVKey(string value) =>
        ParseProgramVKey(value, "--gateway-program-vkey");

    internal static UInt256 ParseProgramVKey(string value, string switchName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException(
                $"{switchName} is required and must be an exact 32-byte prover .proof.vk file or 64 hexadecimal raw bytes.",
                nameof(value));

        byte[] raw;
        if (File.Exists(value))
        {
            raw = File.ReadAllBytes(value);
        }
        else
        {
            var hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
            if (hex.Length != UInt256.Length * 2 || !hex.All(Uri.IsHexDigit))
                throw new FormatException(
                    $"{switchName} must be an existing 32-byte prover .proof.vk file or exactly 64 hexadecimal raw bytes (optional 0x prefix).");
            raw = Convert.FromHexString(hex);
        }

        if (raw.Length != UInt256.Length)
            throw new FormatException(
                $"{switchName} must contain exactly {UInt256.Length} raw bytes; got {raw.Length}.");
        if (raw.All(static item => item == 0))
            throw new FormatException($"{switchName} must not be the all-zero verification key.");
        if (raw[0] != 0)
            throw new FormatException(
                $"{switchName} must be the canonical SP1 bytes32_raw() encoding with a zero leading byte.");

        // SP1 bytes32_raw() is already the canonical big-endian 32-byte digest.
        // UInt256 is used only as the Neo ABI's fixed-width byte container here;
        // constructing it from the raw span preserves the wire bytes. UInt256.Parse
        // would reverse display-order hexadecimal and bind a different program key.
        return new UInt256(raw);
    }

    internal static uint ParseRequiredL2ChainId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException(
                "--l2-chain-id is required and must identify the non-zero Neo L2 domain bound to ExternalBridgeEscrow.",
                nameof(value));
        if (!uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var chainId) || chainId == 0)
            throw new FormatException("--l2-chain-id must be an unsigned 32-bit integer greater than zero.");
        return chainId;
    }

    internal static UInt256 ParseRequiredFraudReplayDomain(string value) =>
        ParseRequiredReplayDomain(value, "--fraud-replay-domain");

    internal static UInt256 ParseRequiredGatewayReplayDomain(string value) =>
        ParseRequiredReplayDomain(value, "--gateway-replay-domain");

    internal static UInt256 ParseRequiredReplayDomain(string value, string switchName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException(
                $"{switchName} is required and must be exactly 32 non-zero raw bytes encoded as 64 hexadecimal characters.",
                nameof(value));
        var hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
        if (hex.Length != UInt256.Length * 2 || !hex.All(Uri.IsHexDigit))
            throw new FormatException(
                $"{switchName} must be exactly 64 hexadecimal characters (optional 0x prefix).");
        var raw = Convert.FromHexString(hex);
        if (raw.All(static item => item == 0))
            throw new FormatException($"{switchName} must not be zero.");
        return new UInt256(raw);
    }

    internal static long ParsePositiveForcedInclusionFee(string value)
    {
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var fee) || fee <= 0)
            throw new FormatException(
                "--forced-inclusion-fee must be a positive integer in smallest GAS units.");
        return fee;
    }

    internal static void RejectUnsupportedForcedInclusionFeeRecipient(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        const string option = "--forced-inclusion-fee-recipient";
        if (!args.Any(arg => arg.Equals(option, StringComparison.Ordinal)
                || arg.StartsWith(option + "=", StringComparison.Ordinal))) return;
        throw new InvalidOperationException(
            "--forced-inclusion-fee-recipient is unsupported: native GAS fees are collected by RollupHub itself, not a configurable recipient.");
    }

    internal static IReadOnlyList<NeoECPoint> ParseGovernanceCouncil(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException(
                "--governance-council is required and must contain at least two comma-separated compressed secp256r1 public keys.",
                nameof(value));
        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
            throw new FormatException("--governance-council must not contain leading or trailing whitespace.");

        var encodedMembers = value.Split(',', StringSplitOptions.None);
        if (encodedMembers.Length < 2 || encodedMembers.Length > 64)
            throw new FormatException("--governance-council must contain 2..64 members.");

        var members = new List<NeoECPoint>(encodedMembers.Length);
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var encodedMember in encodedMembers)
        {
            if (encodedMember.Length != 66
                || (encodedMember[0] != '0' || (encodedMember[1] != '2' && encodedMember[1] != '3')))
            {
                throw new FormatException(
                    "--governance-council members must be canonical 33-byte compressed secp256r1 public keys.");
            }

            NeoECPoint member;
            try
            {
                member = NeoECPoint.Parse(encodedMember, ECCurve.Secp256r1);
            }
            catch (FormatException ex)
            {
                throw new FormatException(
                    "--governance-council contains an invalid secp256r1 public key.", ex);
            }

            if (!unique.Add(member.ToString()))
                throw new FormatException("--governance-council must not contain duplicate members.");
            members.Add(member);
        }

        return members;
    }

    internal static uint ParseGovernanceThreshold(string value, int councilCount)
    {
        if (!uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var threshold))
            throw new FormatException("--governance-threshold must be an unsigned integer.");
        if (councilCount is < 2 or > 64)
            throw new ArgumentOutOfRangeException(nameof(councilCount));
        if (threshold < 2 || threshold > councilCount)
            throw new FormatException(
                "--governance-threshold must be at least 2 and no greater than the governance council size.");
        return threshold;
    }

    internal static uint ParseRequiredNetwork(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException(
                "--expected-network is required and must equal the target RPC network magic.",
                nameof(value));
        if (!uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var network))
            throw new FormatException("--expected-network must be an unsigned 32-bit integer.");
        return network;
    }

    internal static Uri ParseAndValidateRpcEndpoint(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var endpoint))
            throw new FormatException("--rpc must be an absolute HTTP(S) endpoint.");
        if (endpoint.Scheme == Uri.UriSchemeHttps) return endpoint;
        var loopback = endpoint.Scheme == Uri.UriSchemeHttp
            && (string.Equals(endpoint.Host, "localhost", StringComparison.OrdinalIgnoreCase)
                || (IPAddress.TryParse(endpoint.Host, out var address) && IPAddress.IsLoopback(address)));
        if (!loopback)
            throw new InvalidOperationException(
                "--rpc must use HTTPS; plaintext HTTP is allowed only for a loopback node.");
        return endpoint;
    }

    internal static string RedactRpcEndpoint(Uri endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var authority = endpoint.IsDefaultPort
            ? endpoint.Host
            : $"{endpoint.Host}:{endpoint.Port}";
        return $"{endpoint.Scheme}://{authority}/";
    }

    internal static UInt160 ParseRequiredAccount(string value, byte addressVersion, string optionName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"{optionName} is required.", nameof(value));
        UInt160 account;
        if (!UInt160.TryParse(value, out account!))
        {
            try
            {
                account = value.ToScriptHash(addressVersion);
            }
            catch (FormatException ex)
            {
                throw new FormatException(
                    $"{optionName} must be a valid UInt160 or Neo address for address version {addressVersion}.",
                    ex);
            }
        }
        if (account == UInt160.Zero)
            throw new FormatException($"{optionName} must not be the zero account.");
        return account;
    }

    internal static void ValidateProductionSafetyOptions(
        bool dryRun,
        bool runPostDeploy,
        bool runSmoke,
        int? maxSteps = null)
    {
        if (!dryRun && !runPostDeploy)
            throw new InvalidOperationException(
                "--no-postdeploy is only allowed with --dry-run; a live deployment must bind and lock the SP1 verifier.");
        if (!dryRun && !runSmoke)
            throw new InvalidOperationException(
                "--no-smoke is only allowed with --dry-run; a live deployment must verify every SP1 binding postcondition.");
        if (!dryRun && maxSteps is not null)
            throw new InvalidOperationException(
                "--max-steps is only allowed with --dry-run; a live deployment must execute the complete deployment plan.");
    }

    private static DeployPlan LoadPlan(string planPath)
    {
        if (string.IsNullOrWhiteSpace(planPath)) return ScaffoldPlan.Default();
        if (!File.Exists(planPath)) throw new FileNotFoundException("plan file not found", planPath);
        return DeployPlan.FromJson(File.ReadAllText(planPath));
    }

    internal static DeployPlan SubstituteOperatorPlaceholders(
        DeployPlan plan,
        UInt160 owner,
        UInt160 gasHash,
        IReadOnlyList<NeoECPoint> governanceCouncil,
        uint governanceThreshold,
        UInt160 emergencyCouncil,
        uint l2ChainId,
        UInt256 fraudReplayDomain,
        UInt160 l2PayoutRelayAccount)
    {
        ScaffoldPlan.RequireExecutableOptimisticFraudProfile(plan);
        if (l2ChainId == 0) throw new ArgumentOutOfRangeException(nameof(l2ChainId));
        ArgumentNullException.ThrowIfNull(governanceCouncil);
        if (governanceCouncil.Count is < 2 or > 64)
            throw new ArgumentOutOfRangeException(nameof(governanceCouncil));
        if (governanceThreshold < 2 || governanceThreshold > governanceCouncil.Count)
            throw new ArgumentOutOfRangeException(nameof(governanceThreshold));
        if (governanceCouncil.Select(member => member.ToString())
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() != governanceCouncil.Count)
        {
            throw new ArgumentException("Governance council members must be distinct.",
                nameof(governanceCouncil));
        }
        ArgumentNullException.ThrowIfNull(fraudReplayDomain);
        if (fraudReplayDomain == UInt256.Zero)
            throw new ArgumentException("Fraud replay domain must not be zero.", nameof(fraudReplayDomain));
        ArgumentNullException.ThrowIfNull(l2PayoutRelayAccount);
        if (l2PayoutRelayAccount == UInt160.Zero)
            throw new ArgumentException("L2 payout relay account must not be zero.",
                nameof(l2PayoutRelayAccount));
        return new DeployPlan
        {
            Version = plan.Version,
            Network = plan.Network,
            Steps = plan.Steps.Select(s => s with
            {
                DeployData = (JArray)SubstituteToken(
                    s.DeployData, owner, gasHash, governanceCouncil, governanceThreshold,
                    emergencyCouncil, l2ChainId,
                    fraudReplayDomain, l2PayoutRelayAccount)!,
            }).ToArray(),
        };
    }

    private static JToken? SubstituteToken(
        JToken? token,
        UInt160 owner,
        UInt160 gasHash,
        IReadOnlyList<NeoECPoint> governanceCouncil,
        uint governanceThreshold,
        UInt160 emergencyCouncil,
        uint l2ChainId,
        UInt256 fraudReplayDomain,
        UInt160 l2PayoutRelayAccount)
    {
        if (token is null) return null;
        if (token is JString str)
        {
            return str.AsString() switch
            {
                "OWNER_REPLACE_ME" => new JString(owner.ToString()),
                "BOND_ASSET_REPLACE_ME" => new JString(gasHash.ToString()),
                "GOVERNANCE_THRESHOLD_REPLACE_ME" => new JNumber(governanceThreshold),
                "EMERGENCY_COUNCIL_REPLACE_ME" => new JString(emergencyCouncil.ToString()),
                "L2_CHAIN_ID_REPLACE_ME" => new JNumber(l2ChainId),
                "FRAUD_REPLAY_DOMAIN_REPLACE_ME" => new JString(fraudReplayDomain.ToString()),
                "L2_PAYOUT_RELAY_ACCOUNT_REPLACE_ME" => new JString(l2PayoutRelayAccount.ToString()),
                _ => new JString(str.AsString()),
            };
        }
        if (token is JArray arr)
        {
            if (arr.Count == 1
                && arr[0] is JString memberPlaceholder
                && memberPlaceholder.AsString() == "GOVERNANCE_COUNCIL_REPLACE_ME")
            {
                var council = new JArray();
                foreach (var member in governanceCouncil)
                    council.Add(new JString(member.ToString()));
                return council;
            }

            var copy = new JArray();
            foreach (var child in arr)
                copy.Add(SubstituteToken(child, owner, gasHash, governanceCouncil,
                    governanceThreshold, emergencyCouncil, l2ChainId, fraudReplayDomain,
                    l2PayoutRelayAccount));
            return copy;
        }
        if (token is JObject obj)
        {
            var copy = new JObject();
            foreach (var (k, v) in obj.Properties)
                copy[k] = SubstituteToken(v, owner, gasHash, governanceCouncil,
                    governanceThreshold, emergencyCouncil, l2ChainId, fraudReplayDomain,
                    l2PayoutRelayAccount);
            return copy;
        }
        return token;
    }

    private static IReadOnlyDictionary<string, UInt160> PredictContractHashes(DeployPlan plan, UInt160 sender, string baseDirectory)
    {
        var hashes = new Dictionary<string, UInt160>(StringComparer.Ordinal);
        foreach (var step in plan.Steps)
        {
            var nefPath = ResolvePath(baseDirectory, step.NefPath);
            var manifestPath = ResolvePath(baseDirectory, step.ManifestPath);
            var nef = Neo.SmartContract.NefFile.Parse(File.ReadAllBytes(nefPath));
            var manifest = Neo.SmartContract.Manifest.ContractManifest.Parse(File.ReadAllText(manifestPath));
            hashes[step.Name] = Neo.SmartContract.Helper.GetContractHash(sender, nef.CheckSum, manifest.Name);
        }
        return hashes;
    }
}
