using System.Collections.Frozen;

namespace Neo.L2;

/// <summary>
/// The single off-chain statement of which <see cref="ProofType"/> commitments a chain may submit for
/// a given <see cref="SecurityLevel"/>, and which verifier routes the default deployment configures.
/// </summary>
/// <remarks>
/// See doc.md §3.2 (NeoHub) and §16.2 (Security Labels). <see cref="AcceptsProofType"/> mirrors
/// <c>NeoHub.RollupHub.IsProofTypeCompatible</c>; the VM test
/// <c>UT_SettlementManager_ProofRouting.ProofRoutingTable_MatchesTheOnChainAuthority</c> enumerates every
/// (SecurityLevel, ProofType) pair through both sides so they cannot drift apart again. Before this type
/// existed three copies disagreed: the contract accepted <c>Optimistic ⇒ Zk</c> while the settlement
/// plugin heuristic and <c>neo-stack validate</c> accepted <c>Optimistic ⇒ Multisig</c> and rejected Zk.
/// </remarks>
public static class ProofRouting
{
    /// <summary>
    /// Routes configured by the default Neo.Hub.Deploy plan (doc.md §3.2).
    /// A specific hub still needs registered sequencers and quorum for Multisig
    /// or the matching SP1 verification key for Zk. RollupHub rejects Optimistic
    /// commitments until its challenge window is wired.
    /// </summary>
    public static IReadOnlySet<ProofType> ProductionVerifierRoutes { get; } =
        new[] { ProofType.Multisig, ProofType.Zk }.ToFrozenSet();

    /// <summary>
    /// The proof types whose commitments a chain advertising <paramref name="securityLevel"/> may
    /// submit under the label rule. Deployment support is a separate check.
    /// <see cref="AcceptsProofType"/> reads this same table. A higher label is a
    /// stronger promise, so a chain may over-deliver (an <c>Optimistic</c> chain submitting <c>Zk</c> is
    /// legal) but never under-deliver. <c>None</c> appears nowhere: it cannot be registered as a verifier
    /// route and no proof artifact can be built for it.
    /// </summary>
    public static ProofType[] AcceptedProofTypes(SecurityLevel securityLevel) => AcceptedTypes(securityLevel).ToArray();

    private static ReadOnlySpan<ProofType> AcceptedTypes(SecurityLevel securityLevel) => securityLevel switch
    {
        SecurityLevel.Sidechain or SecurityLevel.Settled =>
            [ProofType.Multisig, ProofType.Optimistic, ProofType.Zk],
        SecurityLevel.Optimistic => [ProofType.Optimistic, ProofType.Zk],
        SecurityLevel.Validity or SecurityLevel.Validium => [ProofType.Zk],
        _ => [],
    };

    /// <summary>Mirror of <c>RollupHub.IsProofTypeCompatible</c> for <paramref name="securityLevel"/>.</summary>
    public static bool AcceptsProofType(SecurityLevel securityLevel, ProofType proofType) =>
        AcceptedTypes(securityLevel).Contains(proofType);

    /// <summary>Explain a missing default route, or return null when the route is configured.</summary>
    public static string? GetProductionVerifierError(ProofType proofType)
    {
        if (HasProductionVerifierRoute(proofType)) return null;
        return proofType == ProofType.Optimistic
            ? "RollupHub rejects proofType=Optimistic because its challenge window is not wired."
            : $"The default NeoHub deployment has no verifier for proofType={proofType}.";
    }

    /// <summary>True when a hub deployed by the shipped bundle has a route for <paramref name="proofType"/>.</summary>
    public static bool HasProductionVerifierRoute(ProofType proofType) =>
        ProductionVerifierRoutes.Contains(proofType);
}
