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

        if (StateRootCalculator.GetPublicInputError(commitment, publicInputs) is { } error)
            return new ValueTask<ProofVerificationResult>(ProofVerificationResult.Fail(error));

        return verifier.VerifyAsync(publicInputs, commitment.Proof, cancellationToken);
    }
}
