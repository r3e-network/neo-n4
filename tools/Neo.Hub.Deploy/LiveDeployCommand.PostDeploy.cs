using System.Globalization;
using Neo.Extensions.VM;
using Neo.SmartContract;
using Neo.VM;

namespace Neo.Hub.Deploy;

public static partial class LiveDeployCommand
{
    internal static IReadOnlyList<PostDeployCall> BuildPostDeployCalls(
        IReadOnlyDictionary<string, UInt160> h,
        UInt160 gasHash,
        long forcedInclusionFee,
        UInt256 sp1ProgramVKey,
        uint l2ChainId,
        UInt256 fraudReplayDomain,
        UInt256 gatewayProgramVKey,
        UInt256 gatewayReplayDomain,
        UInt160? emergencyCouncil = null,
        uint multisigMinQuorum = 2)
    {
        ArgumentNullException.ThrowIfNull(h);
        ArgumentNullException.ThrowIfNull(sp1ProgramVKey);
        ValidateNativeGasHash(gasHash);
        if (forcedInclusionFee <= 0)
            throw new ArgumentOutOfRangeException(nameof(forcedInclusionFee), "Forced-inclusion fee must be positive.");
        if (l2ChainId == 0) throw new ArgumentOutOfRangeException(nameof(l2ChainId));
        ArgumentNullException.ThrowIfNull(fraudReplayDomain);
        if (fraudReplayDomain == UInt256.Zero)
            throw new ArgumentException("Fraud replay domain must not be zero.", nameof(fraudReplayDomain));
        if (gatewayProgramVKey == UInt256.Zero)
            throw new ArgumentException("Gateway program vkey must not be zero.", nameof(gatewayProgramVKey));
        if (gatewayReplayDomain == UInt256.Zero)
            throw new ArgumentException("Gateway replay domain must not be zero.", nameof(gatewayReplayDomain));
        if (emergencyCouncil is not null && emergencyCouncil == UInt160.Zero)
            throw new ArgumentException("Emergency council must not be zero.", nameof(emergencyCouncil));
        if (multisigMinQuorum < 2)
            throw new ArgumentOutOfRangeException(nameof(multisigMinQuorum), "Multisig quorum must be >= 2.");

        // Default lean plan only (doc.md §3.2 / Wave-2 LiveDeploy): Sp1Groth16 → ZkVerifier → MultisigVerifier →
        // GovernanceController → RollupHub → SharedBridge. Missing lean hashes fail closed.
        var rollupHub = RequireLeanHash(h, "RollupHub");
        var sharedBridge = RequireLeanHash(h, "SharedBridge");
        var governance = RequireLeanHash(h, "GovernanceController");
        var zkVerifier = RequireLeanHash(h, "ZkVerifier");
        var sp1 = RequireLeanHash(h, "Sp1Groth16Verifier");

        var calls = new List<PostDeployCall>
        {
            CheckedCall("RollupHub.SetForcedInclusionFee", rollupHub, "setFee",
                IntegerCheck("RollupHub.GetForcedInclusionFee", rollupHub, "getFee", forcedInclusionFee), forcedInclusionFee),
            CheckedCall("RollupHub.SetGovernanceController", rollupHub, "setGovernanceController",
                HashCheck("RollupHub.GetGovernanceController", rollupHub, "getGovernanceController", governance), governance),
            CheckedCall("SharedBridge.SetSettlementManager", sharedBridge, "setSettlementManager",
                HashCheck("SharedBridge.GetSettlementManager", sharedBridge, "getSettlementManager", rollupHub), rollupHub),
            CheckedCall("SharedBridge.SetEmergencyManager", sharedBridge, "setEmergencyManager",
                HashCheck("SharedBridge.GetEmergencyManager", sharedBridge, "getEmergencyManager", governance), governance),
            CheckedCall("RollupHub.SetSharedBridge", rollupHub, "setSharedBridge",
                HashCheck("RollupHub.GetSharedBridge", rollupHub, "getSharedBridge", sharedBridge), sharedBridge),
            CheckedCall("ZkVerifier.RegisterVerificationKey.Sp1", zkVerifier, "registerVerificationKey",
                BoolCheck("ZkVerifier.IsVerificationKeyRegistered.Sp1", zkVerifier, "isVerificationKeyRegistered", true, ProofSystemSp1, sp1ProgramVKey), ProofSystemSp1, sp1ProgramVKey, true),
            CheckedCall("ZkVerifier.RegisterProofVerifier.Sp1", zkVerifier, "registerProofVerifier",
                HashCheck("ZkVerifier.GetProofVerifier.Sp1", zkVerifier, "getProofVerifier", sp1, ProofSystemSp1), ProofSystemSp1, sp1, true),
            CheckedCall("ZkVerifier.DisableEnvelopeOnlyPermanently.Sp1", zkVerifier, "disableEnvelopeOnlyPermanently",
                BoolCheck("ZkVerifier.IsEnvelopeOnlyLocked.Sp1", zkVerifier, "isEnvelopeOnlyLocked", true, ProofSystemSp1), ProofSystemSp1),
            CheckedCall("ZkVerifier.LockProofSystemConfiguration.Sp1", zkVerifier, "lockProofSystemConfiguration",
                Hash256Check("ZkVerifier.GetLockedVerificationKey.Sp1", zkVerifier, "getLockedVerificationKey", sp1ProgramVKey, ProofSystemSp1), ProofSystemSp1, sp1ProgramVKey),
            CheckedCall("ZkVerifier.RegisterVerificationKey.Sp1Gateway", zkVerifier, "registerVerificationKey",
                BoolCheck("ZkVerifier.IsVerificationKeyRegistered.Sp1Gateway", zkVerifier, "isVerificationKeyRegistered", true, ProofSystemSp1, gatewayProgramVKey), ProofSystemSp1, gatewayProgramVKey, true),
            CheckedCall("ZkVerifier.LockGatewayProofSystemConfiguration.Sp1", zkVerifier, "lockGatewayProofSystemConfiguration",
                Hash256Check("ZkVerifier.GetLockedGatewayVerificationKey.Sp1", zkVerifier, "getLockedGatewayVerificationKey", gatewayProgramVKey, ProofSystemSp1), ProofSystemSp1, gatewayProgramVKey),
            CheckedCall("GovernanceController.RegisterGovernanceTarget.RollupHub", governance, "registerGovernanceTarget",
                GovernanceTargetRegisteredCheck("GovernanceController.HasGovernanceTarget.RollupHub", governance, rollupHub), rollupHub),
            CheckedCall("GovernanceController.RegisterGovernanceTarget.SharedBridge", governance, "registerGovernanceTarget",
                GovernanceTargetRegisteredCheck("GovernanceController.HasGovernanceTarget.SharedBridge", governance, sharedBridge), sharedBridge),
        };
        if (h.TryGetValue("MultisigVerifier", out var multisigVerifier) && multisigVerifier is not null)
        {
            if (multisigVerifier.Equals(UInt160.Zero))
                throw new InvalidOperationException("MultisigVerifier hash must not be zero.");
            calls.Add(CheckedCall("MultisigVerifier.SetGovernanceController", multisigVerifier, "setGovernanceController",
                HashCheck("MultisigVerifier.GetGovernanceController", multisigVerifier, "getGovernanceController", governance), governance));
            calls.Add(CheckedCall("MultisigVerifier.SetMinQuorum", multisigVerifier, "setMinQuorum",
                IntegerCheck("MultisigVerifier.GetMinQuorum", multisigVerifier, "getMinQuorum", multisigMinQuorum), multisigMinQuorum));
            calls.Add(CheckedCall("MultisigVerifier.LockGovernance", multisigVerifier, "lockGovernance",
                BoolCheck("MultisigVerifier.IsGovernanceLocked", multisigVerifier, "isGovernanceLocked", true)));
            calls.Add(CheckedCall("ZkVerifier.RegisterMultisigVerifier", zkVerifier, "registerMultisigVerifier",
                HashCheck("ZkVerifier.GetMultisigVerifier", zkVerifier, "getMultisigVerifier", multisigVerifier), multisigVerifier, true));
            calls.Add(CheckedCall("GovernanceController.RegisterGovernanceTarget.MultisigVerifier", governance, "registerGovernanceTarget",
                GovernanceTargetRegisteredCheck("GovernanceController.HasGovernanceTarget.MultisigVerifier", governance, multisigVerifier), multisigVerifier));
        }
        calls.Add(CheckedCall("ZkVerifier.LockRegistry", zkVerifier, "lockRegistry",
            BoolCheck("ZkVerifier.IsRegistryLocked", zkVerifier, "isRegistryLocked", true)));
        if (emergencyCouncil is not null)
        {
            calls.Add(CheckedCall(
                "GovernanceController.SetEmergencyCouncil",
                governance,
                "setEmergencyCouncil",
                HashCheck("GovernanceController.GetEmergencyCouncil", governance, "getEmergencyCouncil", emergencyCouncil),
                emergencyCouncil));
        }
        return calls;
    }

    private static UInt160 RequireLeanHash(IReadOnlyDictionary<string, UInt160> hashes, string name)
    {
        if (!hashes.TryGetValue(name, out var hash) || hash is null || hash.Equals(UInt160.Zero))
        {
            throw new InvalidOperationException(
                $"lean LiveDeploy requires non-zero hash for '{name}' (Sp1Groth16Verifier, ZkVerifier, GovernanceController, RollupHub, SharedBridge)");
        }
        return hash;
    }

    internal static void ValidateNativeGasHash(UInt160 gasHash)
    {
        ArgumentNullException.ThrowIfNull(gasHash);
        if (!gasHash.Equals(NativeGasHash))
            throw new ArgumentException(
                "Forced-inclusion spam control requires the Neo native GAS contract.",
                nameof(gasHash));
    }

    private static PostDeployCall CheckedCall(
        string name,
        UInt160 contract,
        string method,
        SmokeCheck completionCheck,
        params object[] args)
    {
        using var sb = new ScriptBuilder();
        sb.EmitDynamicCall(contract, method, args);
        return new PostDeployCall(name, contract, sb.ToArray(), completionCheck);
    }

    internal static async Task<bool> IsPostDeployActionCompleteAsync(
        SmokeCheck completionCheck,
        ILiveRpcClient rpc)
    {
        try
        {
            await completionCheck.RunAsync(rpc);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    internal static IReadOnlyList<SmokeCheck> BuildSmokeChecks(
        IReadOnlyDictionary<string, UInt160> h,
        UInt160 owner,
        UInt160 gasHash,
        long forcedInclusionFee,
        UInt256 sp1ProgramVKey,
        uint l2ChainId,
        UInt256 fraudReplayDomain,
        UInt256 gatewayProgramVKey,
        UInt256 gatewayReplayDomain,
        uint governanceCouncilCount,
        uint governanceThreshold,
        UInt160? emergencyCouncil = null,
        uint multisigMinQuorum = 2)
    {
        ArgumentNullException.ThrowIfNull(h);
        ArgumentNullException.ThrowIfNull(sp1ProgramVKey);
        ArgumentNullException.ThrowIfNull(fraudReplayDomain);
        ValidateNativeGasHash(gasHash);
        if (forcedInclusionFee <= 0)
            throw new ArgumentOutOfRangeException(nameof(forcedInclusionFee), "Forced-inclusion fee must be positive.");
        if (l2ChainId == 0) throw new ArgumentOutOfRangeException(nameof(l2ChainId));
        if (fraudReplayDomain == UInt256.Zero)
            throw new ArgumentException("Fraud replay domain must not be zero.", nameof(fraudReplayDomain));
        if (gatewayProgramVKey == UInt256.Zero)
            throw new ArgumentException("Gateway program vkey must not be zero.", nameof(gatewayProgramVKey));
        if (gatewayReplayDomain == UInt256.Zero)
            throw new ArgumentException("Gateway replay domain must not be zero.", nameof(gatewayReplayDomain));
        if (governanceCouncilCount < 2 || governanceCouncilCount > 64)
            throw new ArgumentOutOfRangeException(nameof(governanceCouncilCount));
        if (governanceThreshold < 2 || governanceThreshold > governanceCouncilCount)
            throw new ArgumentOutOfRangeException(nameof(governanceThreshold));
        if (emergencyCouncil is not null && emergencyCouncil == UInt160.Zero)
            throw new ArgumentException("Emergency council must not be zero.", nameof(emergencyCouncil));

        var rollupHub = RequireLeanHash(h, "RollupHub");
        var sharedBridge = RequireLeanHash(h, "SharedBridge");
        var governance = RequireLeanHash(h, "GovernanceController");
        var zkVerifier = RequireLeanHash(h, "ZkVerifier");
        var sp1 = RequireLeanHash(h, "Sp1Groth16Verifier");

        var checks = new List<SmokeCheck>
        {
            HashCheck("RollupHub.GetOwner", rollupHub, "getOwner", owner),
            IntegerCheck("RollupHub.GetForcedInclusionFee", rollupHub, "getFee", forcedInclusionFee),
            IntegerCheck("GovernanceController.GetCouncilCount", governance, "getCouncilCount", governanceCouncilCount),
            IntegerCheck("GovernanceController.GetThreshold", governance, "getThreshold", governanceThreshold),
            HashCheck("RollupHub.GetGovernanceController", rollupHub, "getGovernanceController", governance),
            HashCheck("RollupHub.GetSharedBridge", rollupHub, "getSharedBridge", sharedBridge),
            HashCheck("SharedBridge.GetSettlementManager", sharedBridge, "getSettlementManager", rollupHub),
            HashCheck("SharedBridge.GetEmergencyManager", sharedBridge, "getEmergencyManager", governance),
            GovernanceTargetRegisteredCheck("GovernanceController.HasGovernanceTarget.RollupHub", governance, rollupHub),
            GovernanceTargetRegisteredCheck("GovernanceController.HasGovernanceTarget.SharedBridge", governance, sharedBridge),
            BoolCheck("ZkVerifier.IsVerificationKeyRegistered.Sp1", zkVerifier, "isVerificationKeyRegistered", true, ProofSystemSp1, sp1ProgramVKey),
            HashCheck("ZkVerifier.GetProofVerifier.Sp1", zkVerifier, "getProofVerifier", sp1, ProofSystemSp1),
            BoolCheck("ZkVerifier.IsEnvelopeOnlyLocked.Sp1", zkVerifier, "isEnvelopeOnlyLocked", true, ProofSystemSp1),
            BoolCheck("ZkVerifier.IsEnvelopeOnlyAllowed.Sp1", zkVerifier, "isEnvelopeOnlyAllowed", false, ProofSystemSp1),
            BoolCheck("ZkVerifier.IsProofSystemConfigurationLocked.Sp1", zkVerifier, "isProofSystemConfigurationLocked", true, ProofSystemSp1),
            Hash256Check("ZkVerifier.GetLockedVerificationKey.Sp1", zkVerifier, "getLockedVerificationKey", sp1ProgramVKey, ProofSystemSp1),
            BoolCheck("ZkVerifier.IsVerificationKeyRegistered.Sp1Gateway", zkVerifier, "isVerificationKeyRegistered", true, ProofSystemSp1, gatewayProgramVKey),
            BoolCheck("ZkVerifier.IsGatewayProofSystemConfigurationLocked.Sp1", zkVerifier, "isGatewayProofSystemConfigurationLocked", true, ProofSystemSp1),
            Hash256Check("ZkVerifier.GetLockedGatewayVerificationKey.Sp1", zkVerifier, "getLockedGatewayVerificationKey", gatewayProgramVKey, ProofSystemSp1),
            BoolCheck("ZkVerifier.IsRegistryLocked", zkVerifier, "isRegistryLocked", true),
        };
        if (h.TryGetValue("MultisigVerifier", out var multisigVerifier) && multisigVerifier is not null && !multisigVerifier.Equals(UInt160.Zero))
        {
            checks.Add(HashCheck("MultisigVerifier.GetGovernanceController", multisigVerifier, "getGovernanceController", governance));
            checks.Add(IntegerCheck("MultisigVerifier.GetMinQuorum", multisigVerifier, "getMinQuorum", multisigMinQuorum));
            checks.Add(BoolCheck("MultisigVerifier.IsGovernanceLocked", multisigVerifier, "isGovernanceLocked", true));
            checks.Add(HashCheck("ZkVerifier.GetMultisigVerifier", zkVerifier, "getMultisigVerifier", multisigVerifier));
        }
        if (emergencyCouncil is not null)
            checks.Add(HashCheck("GovernanceController.GetEmergencyCouncil", governance, "getEmergencyCouncil", emergencyCouncil));
        return checks;
    }

    private static SmokeCheck GovernanceTargetRegisteredCheck(string name, UInt160 governance, UInt160 target)
    {
        return new SmokeCheck(name, governance, async rpc =>
        {
            var countResult = await InvokeReadAsync(rpc, governance, "getGovernanceTargetCount", []);
            var rawCount = StackValue(countResult);
            if (!long.TryParse(rawCount, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count < 0)
                throw new InvalidOperationException($"{name}: expected integer target count, got '{rawCount}'");
            for (var index = 0L; index < count; index++)
            {
                var targetResult = await InvokeReadAsync(rpc, governance, "getGovernanceTarget", [index]);
                if (string.Equals(StackValue(targetResult), target.ToString(), StringComparison.OrdinalIgnoreCase))
                    return;
            }
            throw new InvalidOperationException($"{name}: target {target} is not registered on {governance}");
        });
    }

    private static SmokeCheck HashCheck(string name, UInt160 contract, string method, UInt160 expected, params object[] args)
    {
        return new SmokeCheck(name, contract, async rpc =>
        {
            var result = await InvokeReadAsync(rpc, contract, method, args);
            var actual = StackValue(result);
            if (!string.Equals(actual, expected.ToString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{name}: expected {expected}, got {actual}");
        });
    }

    private static SmokeCheck Hash256Check(string name, UInt160 contract, string method, UInt256 expected, params object[] args)
    {
        return new SmokeCheck(name, contract, async rpc =>
        {
            var result = await InvokeReadAsync(rpc, contract, method, args);
            var actual = StackValue(result);
            var expectedRaw = Convert.ToHexString(expected.GetSpan()).ToLowerInvariant();
            if (!string.Equals(actual, expectedRaw, StringComparison.Ordinal))
                throw new InvalidOperationException($"{name}: expected raw 0x{expectedRaw}, got {actual}");
        });
    }

    private static SmokeCheck BoolCheck(string name, UInt160 contract, string method, bool expected, params object[] args)
    {
        return new SmokeCheck(name, contract, async rpc =>
        {
            var result = await InvokeReadAsync(rpc, contract, method, args);
            var raw = StackValue(result);
            if (!bool.TryParse(raw, out var actual))
                throw new InvalidOperationException($"{name}: expected boolean, got '{raw}'");
            if (actual != expected) throw new InvalidOperationException($"{name}: expected {expected}, got {actual}");
        });
    }

    private static SmokeCheck IntegerCheck(string name, UInt160 contract, string method, long expected, params object[] args)
    {
        return new SmokeCheck(name, contract, async rpc =>
        {
            var result = await InvokeReadAsync(rpc, contract, method, args);
            var raw = StackValue(result);
            if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var actual))
                throw new InvalidOperationException($"{name}: expected integer, got '{raw}'");
            if (actual != expected) throw new InvalidOperationException($"{name}: expected {expected}, got {actual}");
        });
    }
}
