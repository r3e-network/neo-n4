using Neo.Cryptography;
using Neo.Cryptography.ECC;
using Neo.L2.Batch;
using Neo.SmartContract;

namespace Neo.L2.Proving.Optimistic;

/// <summary>
/// Stage 1 verifier — checks that the optimistic proof payload is well-formed and signed by
/// the registered sequencer key. It does NOT enforce the challenge window itself; that is the
/// job of <c>NeoHub.SettlementManager</c>, which keeps the batch in
/// <see cref="BatchStatus.Challengeable"/> until the window expires.
/// </summary>
/// <remarks>
/// See doc.md §7.5 (Stage 1) and §15.4 (forced inclusion).
/// </remarks>
public sealed class OptimisticVerifier : IL2ProofVerifier
{
    private readonly ECPoint _sequencerKey;

    /// <inheritdoc />
    public ProofType Kind => ProofType.Optimistic;

    /// <summary>Construct with the registered sequencer key.</summary>
    public OptimisticVerifier(ECPoint sequencerKey)
    {
        ArgumentNullException.ThrowIfNull(sequencerKey);
        if (sequencerKey.IsInfinity)
            throw new ArgumentException("sequencer key must not be infinity", nameof(sequencerKey));
        _sequencerKey = sequencerKey;
    }

    /// <inheritdoc />
    public ValueTask<ProofVerificationResult> VerifyAsync(
        PublicInputs publicInputs,
        ReadOnlyMemory<byte> proof,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(publicInputs);

        OptimisticProofPayload payload;
        try
        {
            payload = OptimisticProofPayload.Decode(proof.Span);
        }
        catch (Exception ex)
        {
            return new ValueTask<ProofVerificationResult>(ProofVerificationResult.Fail($"decode: {ex.Message}"));
        }

        if (payload.BondContract.Equals(UInt160.Zero))
            return new ValueTask<ProofVerificationResult>(
                ProofVerificationResult.Fail("bond contract is zero"));
        if (payload.BondTxHash.Equals(UInt256.Zero))
            return new ValueTask<ProofVerificationResult>(
                ProofVerificationResult.Fail("bond tx hash is zero"));
        if (payload.SequencerSignature.Length != 64)
            return new ValueTask<ProofVerificationResult>(
                ProofVerificationResult.Fail($"sequencer signature length {payload.SequencerSignature.Length} != 64"));
        if (payload.Sequencer.Equals(UInt160.Zero))
            return new ValueTask<ProofVerificationResult>(
                ProofVerificationResult.Fail("sequencer account is zero"));

        var expectedSequencer = Contract.CreateSignatureRedeemScript(_sequencerKey).ToScriptHash();
        if (!payload.Sequencer.Equals(expectedSequencer))
            return new ValueTask<ProofVerificationResult>(
                ProofVerificationResult.Fail("sequencer account does not match registered sequencer key"));

        var signingPayload = OptimisticProofPayload.ComputeSigningPayload(
            publicInputs,
            payload.BondContract,
            payload.BondTxHash,
            payload.SubmittedAt,
            payload.Sequencer);
        if (!Crypto.VerifySignature(signingPayload, payload.SequencerSignature.Span, _sequencerKey))
            return new ValueTask<ProofVerificationResult>(
                ProofVerificationResult.Fail("sequencer signature verification failed"));

        return new ValueTask<ProofVerificationResult>(ProofVerificationResult.Ok);
    }
}
