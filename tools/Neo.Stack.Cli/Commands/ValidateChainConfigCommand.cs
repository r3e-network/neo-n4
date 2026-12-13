using System;
using System.Text.Json;
using Neo.L2;

namespace Neo.Stack.Cli.Commands;

internal static class ChainConfigPreflight
{
    public static bool TryResolveDa(DAMode? configured, string requested, out DAMode mode)
    {
        mode = configured ?? DAMode.NeoFS;
        if (requested.Length == 0) return true;
        if (!L2ChainConfigJsonReader.TryParseLabel<DAMode>(requested, out mode, ignoreCase: true) || !mode.IsPublic())
        {
            Console.Error.WriteLine($"Unknown --da '{requested}'. Choose L1, NeoFS, External or DAC.");
            return false;
        }
        if (configured is null || mode == configured) return true;
        Console.Error.WriteLine($"--da {mode} conflicts with the configured daMode {configured}. " +
            "Omit --da to use the configured mode.");
        return false;
    }

    public static bool Matches(string path, uint chainId) => TryRead(path, chainId, out _, out _);

    internal readonly record struct LaunchFields(DAMode? Da, ProofType? Proof, SecurityLevel? Security);

    // Registration carries a security label. The proof type is chosen off chain,
    // so keep label compatibility separate from the default hub's capabilities.
    public static bool ReportProofRoute(ProofType proof, SecurityLevel? security)
    {
        if (security is { } level && !ProofRouting.AcceptsProofType(level, proof))
        {
            var accepted = string.Join(" / ", ProofRouting.AcceptedProofTypes(level));
            Console.WriteLine($"\u26a0 securityLevel={level} accepts only proofType={accepted} " +
                $"(RollupHub.IsProofTypeCompatible). Got {proof}. Use proofType=Zk for settlement.");
            return false;
        }
        if (ProofRouting.GetProductionVerifierError(proof) is { } reason)
        {
            Console.WriteLine($"\u26a0 {reason} Use proofType=Zk for settlement.");
            return false;
        }

        Console.WriteLine("Default NeoHub verifier: " + (proof == ProofType.Multisig
            ? "MultisigVerifier. Check registered sequencers and committee quorum on the target hub."
            : "Sp1Groth16Verifier. Check the program verification key on the target hub."));
        return true;
    }

    // Minimal operator plans may omit these fields. Check supplied values before
    // initializing directories or emitting deployment artifacts.
    public static LaunchFields ReadLaunchFields(JsonElement root, uint chainId)
    {
        L2ChainConfigJsonReader.RequireChainId(root, chainId);
        if (root.TryGetProperty("milestonePerBlockMs", out var interval) &&
            (interval.ValueKind != JsonValueKind.Number || !interval.TryGetUInt32(out var ms) || ms == 0))
            throw new ArgumentException("'milestonePerBlockMs' must be a positive uint32.");

        if (root.TryGetProperty("validators", out var validators) &&
            (validators.ValueKind != JsonValueKind.Array || validators.EnumerateArray().Any(
                key => key.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(key.GetString()))))
            throw new ArgumentException("'validators' must be an array of non-empty public key strings.");

        SecurityLevel? security = root.TryGetProperty("securityLevel", out _)
            ? L2ChainConfigJsonReader.ParseEnum<SecurityLevel>(root, "securityLevel") : null;
        ProofType? proof = root.TryGetProperty("proofType", out _)
            ? L2ChainConfigJsonReader.ParseEnum<ProofType>(root, "proofType") : null;
        if (root.TryGetProperty("gatewayEnabled", out var gateway) &&
            gateway.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ArgumentException("'gatewayEnabled' must be a JSON boolean.");

        if (!root.TryGetProperty("daMode", out _)) return new(null, proof, security);
        var mode = L2ChainConfigJsonReader.ParseEnum<DAMode>(root, "daMode");
        if (!mode.IsPublic())
            throw new ArgumentException($"'daMode'='{mode}' is local-only. Choose L1, NeoFS, External or DAC.");
        if (security is { } level) mode.RequireRegistrableFor(level);
        return new(mode, proof, security);
    }

    public static bool TryRead(string path, uint chainId, out LaunchFields fields, out string json)
    {
        fields = default;
        json = "";
        try
        {
            json = File.ReadAllText(path);
            using var config = JsonDocument.Parse(json, L2ChainConfigJsonReader.DocumentOptions);
            fields = ReadLaunchFields(config.RootElement, chainId);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Invalid {path}: {ex.Message}");
            return false;
        }
    }
}

/// <summary>
/// <c>validate &lt;path&gt;</c> — sanity-check a <c>chain.config.json</c> before running
/// the devnet, register-chain, or shipping a sample. Each enum byte is parsed (catches
/// typos in <c>securityLevel</c>, <c>daMode</c>, <c>sequencerModel</c>, <c>exitModel</c>);
/// each bool field is parsed; each numeric field is type-checked.
/// </summary>
/// <remarks>
/// <para>
/// Exits 0 with a "✅ valid" line when the config parses cleanly, 2 when it doesn't —
/// the message names the field that failed, mirroring <see cref="L2ChainConfigJsonReader"/>'s
/// error contract so the same operator-friendly diagnostics show up wherever a config
/// gets read.
/// </para>
/// <para>
/// Doesn't require the four operator-supplied L1 contract hashes (those come from
/// the deploy bundle later) — this subcommand validates only the JSON-encoded
/// dimensions a template / sample author controls.
/// </para>
/// </remarks>
internal static class ValidateChainConfigCommand
{
    public static int Run(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("Usage: neo-stack validate <path-to-chain.config.json>");
            return 1;
        }
        var path = args[0];
        if (!System.IO.File.Exists(path))
        {
            Console.Error.WriteLine($"file not found: {path}");
            return 2;
        }

        string json;
        try
        {
            json = System.IO.File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"failed to read {path}: {ex.Message}");
            return 2;
        }

        // The chain.config.json shape is:
        //   { chainId, template, vm, chainMode, daMode, proofType, securityLevel,
        //     sequencerModel, exitModel, gatewayEnabled, permissionlessExit,
        //     milestonePerBlockMs, validators }
        // Node-specific validator keys and committee membership are checked
        // against the reviewed node configuration during launch.
        try
        {
            using var doc = JsonDocument.Parse(json, L2ChainConfigJsonReader.DocumentOptions);
            var root = doc.RootElement;

            // chainId — required + must validate as a non-zero L2 chain id.
            var chainId = RequireUInt(root, "chainId");
            ChainIdValidator.ValidateL2(chainId, "chainId");

            // §16.2 enum dimensions — required + must parse to known values.
            var fields = ChainConfigPreflight.ReadLaunchFields(root, chainId);
            var sec = fields.Security ?? throw new ArgumentException("missing 'securityLevel'");
            var da = fields.Da ?? throw new ArgumentException("missing 'daMode'");
            var seq = L2ChainConfigJsonReader.ParseEnum<SequencerModel>(root, "sequencerModel");
            var exit = L2ChainConfigJsonReader.ParseEnum<ExitModel>(root, "exitModel");
            var vm = RequireString(root, "vm");
            if (!L2ExecutionVms.IsKnown(vm))
            {
                throw new ArgumentException(
                    $"'vm'='{vm}' is not a valid L2 execution VM (expected one of: {L2ExecutionVms.NeoVm2RiscV}, {L2ExecutionVms.RiscV2}, {L2ExecutionVms.LegacyNeoVm})");
            }

            // §6 ChainMode (drives consensus + settlement + DA semantics). Required
            // so an unparseable value surfaces here, not at L1-registration time.
            var chainMode = L2ChainConfigJsonReader.ParseEnum<ChainMode>(root, "chainMode");

            var proof = fields.Proof ?? throw new ArgumentException("missing 'proofType'");

            // Bool flags — required.
            var gateway = RequireBool(root, "gatewayEnabled");
            var permExit = RequireBool(root, "permissionlessExit");

            var supported = ChainConfigPreflight.ReportProofRoute(proof, sec);

            // chainMode=L1Mode is reserved for the actual Neo L1 (per ChainMode's
            // doc: "Plain Neo L1"). A *chain.config.json* describes an L2 chain;
            // claiming L1Mode is internally contradictory — the L2 won't behave
            // like L1 just because it says so. Pin the warning so an operator who
            // copy-pasted a wrong config sees it before deploy.
            if (chainMode == ChainMode.L1Mode)
            {
                Console.WriteLine($"⚠ chainMode=L1Mode is reserved for the actual Neo L1; an L2 chain config should use L2RollupMode / L2ValidiumMode / SidechainMode");
            }

            if (L2ExecutionVms.IsLegacy(vm))
            {
                Console.WriteLine($"⚠ vm=neovm is legacy compatibility; Neo N4 L2 production configs should use {L2ExecutionVms.NeoVm2RiscV}");
            }

            // ChainMode vs DAMode: L2ValidiumMode means "transaction data lives
            // off L1" by definition (per doc.md §6 + §12). DAMode=L1 contradicts
            // that. This is a spec-level contradiction worth surfacing — operator
            // probably meant to choose either L2RollupMode or change daMode to the
            // canonical NeoFS tier.
            if (chainMode == ChainMode.L2ValidiumMode && da == DAMode.L1)
            {
                Console.WriteLine($"⚠ chainMode=L2ValidiumMode contradicts daMode=L1; validium chains by definition have off-chain DA (NeoFS / External / DAC), and NeoFS is the recommended N4 DA tier");
            }

            // ChainMode vs SecurityLevel: each chainMode has a canonical set of
            // SecurityLevels that match its consensus + DA semantics (per doc.md §6).
            //  - SidechainMode: {Sidechain, Settled} — committee attestation or stronger
            //  - L2RollupMode:  {Optimistic, Validity} — L1 proof/challenge + NeoHub-registered DA
            //  - L2ValidiumMode:{Validium} — L1 ZK proof + off-chain DA
            // Any deviation is internally contradictory: e.g. a SidechainMode chain
            // claiming SecurityLevel=Validity promises ZK verification on L1 it never
            // delivers, and an L2RollupMode chain claiming SecurityLevel=Validium
            // contradicts the rollup property of on-chain DA. (L1Mode is already
            // flagged above as not appearing in an L2 config at all.)
            if (chainMode == ChainMode.SidechainMode &&
                sec != SecurityLevel.Sidechain && sec != SecurityLevel.Settled)
            {
                Console.WriteLine($"⚠ chainMode=SidechainMode pairs with securityLevel ∈ {{Sidechain, Settled}} (committee attestation or stronger); got {sec}");
            }
            else if (chainMode == ChainMode.L2RollupMode &&
                sec != SecurityLevel.Optimistic && sec != SecurityLevel.Validity)
            {
                Console.WriteLine($"⚠ chainMode=L2RollupMode pairs with securityLevel ∈ {{Optimistic, Validity}} (L1 proof/challenge + NeoHub-registered DA); got {sec}");
            }
            else if (chainMode == ChainMode.L2ValidiumMode &&
                sec != SecurityLevel.Validium)
            {
                Console.WriteLine($"⚠ chainMode=L2ValidiumMode pairs with securityLevel=Validium (L1 ZK proof + off-chain DA); got {sec}");
            }

            // ExitModel vs permissionlessExit, both directions (audit §6): per the
            // ExitModel doc, OperatorAssisted means "user exit requires the operator
            // to co-sign or pre-stage exit batches" — the opposite of permissionless —
            // while Permissionless claims the strongest exit guarantee with no operator
            // cooperation at all. Either pairing with the wrong bool is internally
            // contradictory; pin both so an operator can't ship a config that promises
            // an exit posture its own config field denies.
            if (exit == ExitModel.OperatorAssisted && permExit)
            {
                Console.WriteLine($"⚠ exitModel=OperatorAssisted contradicts permissionlessExit=true; OperatorAssisted means user exit requires operator co-sign — flip permissionlessExit to false or change exitModel");
            }
            if (exit == ExitModel.Permissionless && !permExit)
            {
                Console.WriteLine($"⚠ exitModel=Permissionless contradicts permissionlessExit=false; Permissionless claims the strongest exit guarantee (no operator cooperation) while the config field says an operator must co-sign — flip permissionlessExit to true or change exitModel");
            }

            var summary = supported ? "\u2705 valid" : "Config parsed (settlement unavailable)";
            Console.WriteLine($"{summary}: chainId={chainId} vm={vm} chainMode={chainMode} securityLevel={sec} daMode={da} " +
                $"sequencer={seq} exit={exit} proofType={proof} gateway={gateway} permExit={permExit}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"❌ {ex.Message}");
            return 2;
        }
    }

    private static uint RequireUInt(JsonElement root, string field)
    {
        if (!root.TryGetProperty(field, out var prop))
            throw new ArgumentException($"missing '{field}'");
        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetUInt32(out var value))
            throw new ArgumentException($"'{field}' is not a non-negative integer");
        return value;
    }

    private static string RequireString(JsonElement root, string field)
    {
        if (!root.TryGetProperty(field, out var prop))
            throw new ArgumentException($"missing '{field}'");
        var value = prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"'{field}' must be a non-empty string");
        return value;
    }

    private static bool RequireBool(JsonElement root, string field)
    {
        if (!root.TryGetProperty(field, out var prop))
            throw new ArgumentException($"missing '{field}'");
        if (prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ArgumentException($"'{field}' must be a JSON boolean");
        return prop.GetBoolean();
    }
}
