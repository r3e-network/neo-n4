using Neo;
using Neo.L2;
using Neo.L2.Batch;

namespace Neo.L2.Sdk;

/// <summary>
/// Typed view of the <c>getl2batch</c> response — every field is decoded; the
/// <see cref="EncodedWireFormat"/> field is the canonical bytes emitted by
/// <see cref="BatchSerializer"/>, kept for re-publish flows where bit-for-bit
/// fidelity matters.
/// </summary>
public sealed record L2BatchView(
    uint ChainId,
    ulong BatchNumber,
    ulong FirstBlock,
    ulong LastBlock,
    UInt256 PreStateRoot,
    UInt256 PostStateRoot,
    UInt256 TxRoot,
    UInt256 ReceiptRoot,
    UInt256 WithdrawalRoot,
    UInt256 L2ToL1MessageRoot,
    UInt256 L2ToL2MessageRoot,
    UInt256 DACommitment,
    UInt256 PublicInputHash,
    ProofType ProofType,
    byte[] Proof,
    byte[] EncodedWireFormat)
{
    public bool Equals(L2BatchView? other)
    {
        if (other is null)
            return false;
        if (ReferenceEquals(this, other))
            return true;
        return ChainId == other.ChainId
            && BatchNumber == other.BatchNumber
            && FirstBlock == other.FirstBlock
            && LastBlock == other.LastBlock
            && PreStateRoot.Equals(other.PreStateRoot)
            && PostStateRoot.Equals(other.PostStateRoot)
            && TxRoot.Equals(other.TxRoot)
            && ReceiptRoot.Equals(other.ReceiptRoot)
            && WithdrawalRoot.Equals(other.WithdrawalRoot)
            && L2ToL1MessageRoot.Equals(other.L2ToL1MessageRoot)
            && L2ToL2MessageRoot.Equals(other.L2ToL2MessageRoot)
            && DACommitment.Equals(other.DACommitment)
            && PublicInputHash.Equals(other.PublicInputHash)
            && ProofType == other.ProofType
            && Proof.AsSpan().SequenceEqual(other.Proof)
            && EncodedWireFormat.AsSpan().SequenceEqual(other.EncodedWireFormat);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ChainId);
        hash.Add(BatchNumber);
        hash.Add(FirstBlock);
        hash.Add(LastBlock);
        hash.Add(PreStateRoot);
        hash.Add(PostStateRoot);
        hash.Add(TxRoot);
        hash.Add(ReceiptRoot);
        hash.Add(WithdrawalRoot);
        hash.Add(L2ToL1MessageRoot);
        hash.Add(L2ToL2MessageRoot);
        hash.Add(DACommitment);
        hash.Add(PublicInputHash);
        hash.Add(ProofType);
        hash.AddBytes(Proof);
        hash.AddBytes(EncodedWireFormat);
        return hash.ToHashCode();
    }
}

/// <summary>Typed view of the <c>getl2batchstatus</c> response.</summary>
public sealed record BatchStatusResponse(
    uint ChainId,
    ulong BatchNumber,
    BatchStatus Status,
    string StatusName);

/// <summary>Typed view of the <c>getl1depositstatus</c> response.</summary>
public sealed record DepositStatusResponse(
    uint SourceChainId,
    ulong Nonce,
    bool ConsumedOnL2,
    ulong? IncludedInBatch);

/// <summary>Typed view of the <c>getsecuritylevel</c> response.</summary>
public sealed record SecurityLevelResponse(
    uint ChainId,
    SecurityLevel Level);

/// <summary>
/// Typed view of the <c>getsecuritylabel</c> response — full doc.md §16.2 label.
/// </summary>
public sealed record SecurityLabelResponse(
    uint ChainId,
    SecurityLevel SecurityLevel,
    DAMode DAMode,
    bool GatewayEnabled,
    SequencerModel Sequencer,
    ExitModel Exit,
    string? ExecutionProfile = null);
