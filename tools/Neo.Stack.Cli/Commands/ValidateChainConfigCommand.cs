using System;
using System.Text.Json;
using Neo.L2;

namespace Neo.Stack.Cli.Commands;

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
        if (args.Length == 0)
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
        // We validate the §16.2 + chainMode + proofType + chainId + vm fields. The
        // remaining metadata fields (template, milestonePerBlockMs, validators) are
        // operator-property — their format isn't pinned by the framework.
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            // chainId — required + must validate as a non-zero L2 chain id.
            var chainId = RequireUInt(root, "chainId");
            ChainIdValidator.ValidateL2(chainId, "chainId");

            // §16.2 enum dimensions — required + must parse to known values.
            var sec = RequireEnum<SecurityLevel>(root, "securityLevel");
            var da = RequireEnum<DAMode>(root, "daMode");
            var seq = RequireEnum<SequencerModel>(root, "sequencerModel");
            var exit = RequireEnum<ExitModel>(root, "exitModel");
            var vm = RequireString(root, "vm");
            if (!L2ExecutionVms.IsKnown(vm))
            {
                throw new ArgumentException(
                    $"'vm'='{vm}' is not a valid L2 execution VM (expected one of: {L2ExecutionVms.NeoVm2RiscV}, {L2ExecutionVms.RiscV2}, {L2ExecutionVms.LegacyNeoVm})");
            }

            // §6 ChainMode (drives consensus + settlement + DA semantics). Required
            // so an unparseable value surfaces here, not at L1-registration time.
            var chainMode = RequireEnum<ChainMode>(root, "chainMode");

            // ProofType (off-chain metadata; the verifier registry uses ProofType
            // to dispatch). Required so an unparseable value surfaces here, not
            // mid-prove.
            var proof = RequireEnum<ProofType>(root, "proofType");

            // Bool flags — required.
            var gateway = RequireBool(root, "gatewayEnabled");
            var permExit = RequireBool(root, "permissionlessExit");

            // Cross-field consistency. The proofType byte is stamped into every batch
            // commitment, and SettlementManager rejects it against the chain's registered
            // securityLevel before the verifier registry is ever consulted — so ask that rule
            // (Neo.L2.ProofRouting, mirrored from the contract and pinned to it by a VM test)
            // rather than restating it here. Mismatches stay non-fatal: an operator shipping a
            // devnet-only chain knows what they're doing and `validate` runs before registration.
            if (!ProofRouting.AcceptsProofType(sec, proof))
            {
                var accepted = string.Join(" / ", ProofRouting.AcceptedProofTypes(sec));
                Console.WriteLine($"⚠ securityLevel={sec} accepts only proofType={accepted} (SettlementManager.IsProofTypeCompatible); got {proof} — every submitBatchV2 faults before the verifier runs");
            }
            else if (!ProofRouting.HasProductionVerifierRoute(proof))
            {
                Console.WriteLine($"⚠ proofType={proof} is legal for securityLevel={sec} but has no verifier route in the shipped production bundle: Neo.Hub.Deploy registers only {string.Join(" / ", ProofRouting.ProductionVerifierRoutes)} and then locks VerifierRegistry, so submitBatchV2 faults with \"no verifier for proof type\"");
            }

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

            // SecurityLevel vs DAMode mirrors ChainRegistry.AssertSecurityConfigurationCompatible:
            // Validity requires L1 DA; Validium requires off-chain DA. Flag before register-chain
            // so the operator does not discover the abort only after a funded broadcast.
            if (sec == SecurityLevel.Validity && da != DAMode.L1)
            {
                Console.WriteLine($"⚠ securityLevel=Validity requires daMode=L1 (ChainRegistry rejects Validity with off-chain DA); got {da}");
            }
            if (sec == SecurityLevel.Validium && da == DAMode.L1)
            {
                Console.WriteLine($"⚠ securityLevel=Validium requires off-chain DA (NeoFS / External / DAC); got daMode=L1");
            }

            // ChainMode vs SecurityLevel: each chainMode has a canonical set of
            // SecurityLevels that match its consensus + DA semantics (per doc.md §6).
            //  - SidechainMode: {Sidechain, Settled} — no L1 proof verification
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
                Console.WriteLine($"⚠ chainMode=SidechainMode pairs with securityLevel ∈ {{Sidechain, Settled}} (no L1 proof verification); got {sec}");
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

            Console.WriteLine($"✅ valid: chainId={chainId} vm={vm} chainMode={chainMode} securityLevel={sec} daMode={da} " +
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
        if (!prop.TryGetUInt32(out var value))
            throw new ArgumentException($"'{field}' is not a non-negative integer");
        return value;
    }

    private static T RequireEnum<T>(JsonElement root, string field) where T : struct, Enum
    {
        if (!root.TryGetProperty(field, out var prop))
            throw new ArgumentException($"missing '{field}'");
        var name = prop.GetString();
        if (!Enum.TryParse<T>(name, ignoreCase: false, out var value) || !Enum.IsDefined(value))
        {
            var names = string.Join(", ", Enum.GetNames<T>());
            throw new ArgumentException(
                $"'{field}'='{name}' is not a valid {typeof(T).Name} (expected one of: {names})");
        }
        return value;
    }

    private static string RequireString(JsonElement root, string field)
    {
        if (!root.TryGetProperty(field, out var prop))
            throw new ArgumentException($"missing '{field}'");
        var value = prop.GetString();
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"'{field}' must be a non-empty string");
        return value;
    }

    private static bool RequireBool(JsonElement root, string field)
    {
        if (!root.TryGetProperty(field, out var prop))
            throw new ArgumentException($"missing '{field}'");
        return prop.GetBoolean();
    }
}
