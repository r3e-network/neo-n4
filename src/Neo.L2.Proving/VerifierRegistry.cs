using Neo.L2.State;

namespace Neo.L2.Proving;

/// <summary>
/// In-process dispatcher that routes a <see cref="L2BatchCommitment"/> to the right
/// <see cref="IL2ProofVerifier"/> by <see cref="ProofType"/>. Mirrors the behavior of
/// <c>NeoHub.VerifierRegistry</c> on L1.
/// </summary>
/// <remarks>
/// Used by the L2 settlement plugin to validate batches locally before submitting them, and
/// by tests that want to exercise the same dispatch logic without spinning up an L1 node.
/// </remarks>
public sealed class VerifierRegistry
{
    private readonly Lock _gate = new();
    private readonly Dictionary<ProofType, IL2ProofVerifier> _verifiers = new();
    private bool _sealed;

    /// <summary>Register a verifier. Replaces any prior registration for the same kind.</summary>
    /// <remarks>
    /// Registration is only allowed before sealing. Call <see cref="SealAfterInit"/> once
    /// all verifiers are registered to prevent runtime plugin code from swapping verifiers
    /// after the node starts processing batches.
    /// </remarks>
    public void Register(IL2ProofVerifier verifier)
    {
        ArgumentNullException.ThrowIfNull(verifier);
        lock (_gate)
        {
            if (_sealed)
                throw new InvalidOperationException("VerifierRegistry is sealed; no further registrations allowed");
            _verifiers[verifier.Kind] = verifier;
        }
    }

    /// <summary>Prevent further registrations. Call once during node initialization.</summary>
    public void SealAfterInit()
    {
        lock (_gate) { _sealed = true; }
    }

    /// <summary>True if a verifier is registered for the given kind.</summary>
    public bool IsRegistered(ProofType kind)
    {
        lock (_gate) return _verifiers.ContainsKey(kind);
    }

    /// <summary>Number of registered verifiers.</summary>
    public int Count
    {
        get { lock (_gate) return _verifiers.Count; }
    }

    /// <summary>Dispatch and verify <paramref name="commitment"/> using the registered verifier.</summary>
    public ValueTask<ProofVerificationResult> VerifyAsync(
        L2BatchCommitment commitment,
        PublicInputs publicInputs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commitment);
        ArgumentNullException.ThrowIfNull(publicInputs);

        if (commitment.ProofType == ProofType.None)
            return new ValueTask<ProofVerificationResult>(
                ProofVerificationResult.Fail("ProofType.None requires no verification but is not allowed for finalization"));

        IL2ProofVerifier verifier;
        lock (_gate)
        {
            if (!_verifiers.TryGetValue(commitment.ProofType, out verifier!))
                return new ValueTask<ProofVerificationResult>(
                    ProofVerificationResult.Fail($"no verifier registered for {commitment.ProofType}"));
        }

        if (commitment.LastBlock < commitment.FirstBlock)
        {
            return new ValueTask<ProofVerificationResult>(
                ProofVerificationResult.Fail("commitment LastBlock precedes FirstBlock"));
        }

        if (commitment.ChainId != publicInputs.ChainId
            || commitment.BatchNumber != publicInputs.BatchNumber
            || commitment.FirstBlock != publicInputs.FirstBlock
            || commitment.LastBlock != publicInputs.LastBlock
            || !commitment.PreStateRoot.Equals(publicInputs.PreStateRoot)
            || !commitment.PostStateRoot.Equals(publicInputs.PostStateRoot)
            || !commitment.TxRoot.Equals(publicInputs.TxRoot)
            || !commitment.ReceiptRoot.Equals(publicInputs.ReceiptRoot)
            || !commitment.WithdrawalRoot.Equals(publicInputs.WithdrawalRoot)
            || !commitment.L2ToL1MessageRoot.Equals(publicInputs.L2ToL1MessageRoot)
            || !commitment.L2ToL2MessageRoot.Equals(publicInputs.L2ToL2MessageRoot)
            || !commitment.DACommitment.Equals(publicInputs.DACommitment))
        {
            return new ValueTask<ProofVerificationResult>(
                ProofVerificationResult.Fail("commitment ↔ public inputs disagree on at least one field"));
        }

        // Verify the commitment's claimed PublicInputHash matches the actual hash of
        // the supplied publicInputs. The 10 field comparisons above only cover what's
        // duplicated in the commitment; they don't cover L1MessageHash and BlockContextHash
        // (which only live in publicInputs). Without this check, a malicious submission
        // could supply a publicInputs that the verifier accepts while claiming a
        // different PublicInputHash on-chain — an attacker uses the consensus-recorded
        // hash to point at a forged future replay. The audit-time
        // PublicInputHashConsistencyCheck (iter 96) catches this after-the-fact, but
        // verify-time is the right boundary.
        var expectedHash = StateRootCalculator.HashPublicInputs(publicInputs);
        if (!commitment.PublicInputHash.Equals(expectedHash))
        {
            return new ValueTask<ProofVerificationResult>(
                ProofVerificationResult.Fail("commitment.PublicInputHash != hash(publicInputs)"));
        }

        return verifier.VerifyAsync(publicInputs, commitment.Proof, cancellationToken);
    }
}
