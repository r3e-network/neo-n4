using System.Collections.Generic;
using System.Linq;

namespace Neo.Stack.Cli.Commands;

/// <summary>
/// Single source of truth for all chain-config templates (4 base + 7 official elastic chains)
/// consumed by <c>create-chain</c>, <c>new-l2</c>, and <c>list-templates</c>.
/// Keeps per-template defaults from drifting across commands.
/// </summary>
/// <remarks>
/// Base templates: rollup, zk-rollup, validium, sidechain (general-purpose).
/// Official elastic chains: dex, gaming, defi, social, nft, payment, enterprise (specialized, Neo-official maintained).
/// Inspired by ZKsync Elastic Chain but all maintained by Neo official team.
/// </remarks>
internal static class TemplateCatalog
{
    /// <summary>Per-template defaults (doc.md §6 chain modes + §16.2 security label).</summary>
    public readonly record struct Template(
        string Name,
        string ChainMode,
        string DaMode,
        string ProofType,
        string SecurityLevel,
        string SequencerModel,
        string ExitModel,
        bool GatewayEnabled,
        bool PermissionlessExit,
        string TagLine,
        string UseCase);

    /// <summary>All known templates in display order (default first, then base templates, then official elastic chains).</summary>
    public static readonly Template[] All = new[]
    {
        // === BASE TEMPLATES (4) ===
        new Template(
            Name: "rollup",
            // The Optimistic label permits Zk. RollupHub requires a wired challenge
            // window before it can accept Optimistic commitments.
            ChainMode: "L2RollupMode", DaMode: "NeoFS", ProofType: "Zk",
            SecurityLevel: "Optimistic", SequencerModel: "DbftCommittee",
            ExitModel: "Delayed", GatewayEnabled: false, PermissionlessExit: true,
            TagLine: "General-purpose rollup with NeoFS and delayed exits.",
            UseCase: "Start here for general-purpose applications. The advertised security level is Optimistic and the configured proof type is Zk. Use zk-rollup for L1 data availability."),
        new Template(
            Name: "zk-rollup",
            // ChainRegistry asserts SecurityLevel.Validity ⇒ DAMode.L1 (doc.md §12 / §16.2).
            // Off-chain DA + ZK is the validium template, not zk-rollup.
            ChainMode: "L2RollupMode", DaMode: "L1", ProofType: "Zk",
            SecurityLevel: "Validity", SequencerModel: "DbftCommittee",
            ExitModel: "Permissionless", GatewayEnabled: true, PermissionlessExit: true,
            TagLine: "Rollup with L1 data availability and permissionless exits.",
            UseCase: "For applications that require batch data on L1. Budget for L1 publication and ZK proving. The gateway is enabled."),
        new Template(
            Name: "validium",
            ChainMode: "L2ValidiumMode", DaMode: "NeoFS", ProofType: "Zk",
            SecurityLevel: "Validium", SequencerModel: "DbftCommittee",
            ExitModel: "Delayed", GatewayEnabled: true, PermissionlessExit: false,
            TagLine: "Off-chain data availability with delayed exits.",
            UseCase: "For DEX order books and other workloads that can use NeoFS for batch data. Plan how operators and users will retrieve that data. The gateway is enabled."),
        new Template(
            Name: "sidechain",
            ChainMode: "SidechainMode", DaMode: "NeoFS", ProofType: "Multisig",
            SecurityLevel: "Sidechain", SequencerModel: "DbftCommittee",
            ExitModel: "Permissionless", GatewayEnabled: false, PermissionlessExit: true,
            TagLine: "Committee attestation with permissionless exits.",
            UseCase: "For consortium networks that rely on committee attestation. Register sequencers and set the MultisigVerifier quorum on NeoHub."),

        // === OFFICIAL ELASTIC CHAINS (7) - Neo-official maintained ===
        new Template(
            Name: "dex",
            ChainMode: "L2ValidiumMode", DaMode: "NeoFS", ProofType: "Zk",
            SecurityLevel: "Validium", SequencerModel: "DbftCommittee",
            ExitModel: "Delayed", GatewayEnabled: true, PermissionlessExit: false,
            TagLine: "Exchange applications with off-chain batch data.",
            UseCase: "Start an exchange on a validium with gateway support. Supply your own order matching and market rules."),
        new Template(
            Name: "gaming",
            ChainMode: "L2RollupMode", DaMode: "NeoFS", ProofType: "Zk",
            SecurityLevel: "Optimistic", SequencerModel: "DbftCommittee",
            ExitModel: "Delayed", GatewayEnabled: true, PermissionlessExit: true,
            TagLine: "Game assets and state updates with gateway support.",
            UseCase: "For game state updates and asset transfers. Implement game rules in your application and measure latency under the expected load."),
        new Template(
            Name: "defi",
            ChainMode: "L2RollupMode", DaMode: "L1", ProofType: "Zk",
            SecurityLevel: "Validity", SequencerModel: "DbftCommittee",
            ExitModel: "Permissionless", GatewayEnabled: true, PermissionlessExit: true,
            TagLine: "Financial applications with batch data on L1.",
            UseCase: "For lending and liquidity applications requiring L1 data availability. Implement market and transaction ordering policies separately."),
        new Template(
            Name: "social",
            ChainMode: "L2RollupMode", DaMode: "NeoFS", ProofType: "Zk",
            SecurityLevel: "Optimistic", SequencerModel: "DbftCommittee",
            ExitModel: "Delayed", GatewayEnabled: true, PermissionlessExit: true,
            TagLine: "Community applications with NeoFS batch data.",
            UseCase: "For social feeds, community voting and governance. Plan content storage separately from batch publication."),
        new Template(
            Name: "nft",
            ChainMode: "L2ValidiumMode", DaMode: "NeoFS", ProofType: "Zk",
            SecurityLevel: "Validium", SequencerModel: "DbftCommittee",
            ExitModel: "Delayed", GatewayEnabled: true, PermissionlessExit: true,
            TagLine: "Collectibles and marketplaces with delayed exits.",
            UseCase: "For collectible issuance and trading. Configure media storage and implement royalty rules in your application."),
        new Template(
            Name: "payment",
            ChainMode: "L2RollupMode", DaMode: "L1", ProofType: "Zk",
            SecurityLevel: "Validity", SequencerModel: "DbftCommittee",
            ExitModel: "Permissionless", GatewayEnabled: true, PermissionlessExit: true,
            TagLine: "Transfers with L1 batch data and permissionless exits.",
            UseCase: "For merchant payments or batch transfers. Measure end-to-end confirmation time including proving and L1 settlement."),
        new Template(
            Name: "enterprise",
            ChainMode: "SidechainMode", DaMode: "NeoFS", ProofType: "Multisig",
            SecurityLevel: "Sidechain", SequencerModel: "DbftCommittee",
            ExitModel: "OperatorAssisted", GatewayEnabled: false, PermissionlessExit: false,
            TagLine: "Consortium networks with operator-assisted exits.",
            UseCase: "For permissioned workloads using committee attestation. Configure data access, register sequencers and set the MultisigVerifier quorum."),
    };

    /// <summary>Resolve a template by name (case-sensitive). Falls back to <c>"rollup"</c> on unknown name.</summary>
    public static Template Resolve(string name) =>
        All.FirstOrDefault(t => t.Name == name, defaultValue: All[0]);

    /// <summary>Returns true if <paramref name="name"/> matches a known template.</summary>
    public static bool IsKnown(string name) => All.Any(t => t.Name == name);

    /// <summary>Comma-separated list of valid template names — used in error messages.</summary>
    public static string ValidNames => string.Join(", ", All.Select(t => t.Name));

    /// <summary>Project the (exitModel, permissionlessExit) pair into the operator-facing
    /// exit-policy line, naming the challenge window whenever one applies.</summary>
    /// <remarks>
    /// doc.md §16.2: <c>ExitModel.Delayed</c> means user exit is permissionless but subject
    /// to a fixed challenge window — the window is the substance of the mode, so a line that
    /// prints only "permissionless" under-communicates it (audit §6, permissionlessExit item).
    /// create-chain and list-templates share this projection so the two cannot drift.
    /// </remarks>
    public static string DescribeExitPolicy(string exitModel, bool permissionlessExit) =>
        exitModel switch
        {
            "Permissionless" when permissionlessExit => "permissionless (no challenge window)",
            "Permissionless" => "operator-gated — contradicts exitModel=Permissionless (validate warns)",
            "Delayed" when permissionlessExit => "permissionless initiation; exits finalize only after the Delayed challenge window",
            "Delayed" => "operator-gated; exits finalize only after the Delayed challenge window",
            _ when permissionlessExit => "requires operator co-sign (exitModel=OperatorAssisted) — contradicts permissionlessExit=true (validate warns)",
            _ => "operator-gated (requires operator co-sign)",
        };
}
