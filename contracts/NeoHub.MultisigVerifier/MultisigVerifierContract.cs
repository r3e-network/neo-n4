using System;
using System.ComponentModel;
using System.Numerics;
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;

namespace NeoHub.MultisigVerifier;

/// <summary>
/// Stage 0 multisig attestation verifier for Neo Elastic Network.
/// Validates committee signatures against registered sequencer keys from GovernanceController.
/// </summary>
/// <remarks>
/// See doc.md §7.5 (Stage 0 Attestation proof). This verifier is called by ZkVerifier
/// for ProofType.Multisig commitments. It decodes the multisig proof payload, verifies
/// each signature against the canonical public-input hash, and checks that signers are
/// registered sequencers with sufficient quorum.
///
/// Proof payload format (little-endian):
/// [1B version=1] [2B signerCount] (per signer: [33B compressed-secp256r1-pubkey] [64B sig])
/// </remarks>
[DisplayName("NeoHub.MultisigVerifier")]
[ContractAuthor("R3E Network", "dev@r3e.network")]
[ContractDescription("Multisig attestation verifier for Neo Elastic Network.")]
[ContractVersion("0.1.0")]
[ContractSourceCode("https://github.com/r3e-network/neo-n4/tree/master/contracts/NeoHub.MultisigVerifier")]
[ContractPermission(Permission.Any, Method.Any)]
public class MultisigVerifierContract : SmartContract
{
    private const byte KeyOwner = 0xFF;
    private const byte KeyGovernanceController = 0x01;
    private const byte KeyMinQuorum = 0x02;
    private const byte PrefixChainMinQuorum = 0x03; // 0x03 + chainId(4B) -> uint minQuorum
    private const byte KeyGovernanceLocked = 0x04;
    private const byte PrefixConsumedSetMinQuorum = 0x10;
    private const byte PrefixConsumedSetChainMinQuorum = 0x11;
    private const byte PrefixConsumedSetGovernanceController = 0x12;

    private const int PublicInputHashOffset = 284;
    private const int ProofTypeOffset = 316;
    private const int ProofLenOffset = 317;
    private const int ProofBytesOffset = 321;

    private const byte ProofTypeMultisig = 1;
    private const byte MultisigPayloadVersion = 1;
    private const int MultisigPayloadSignerCountOffset = 1;
    private const int MultisigPayloadSignaturesOffset = 3;
    private const int MultisigPublicKeySize = 33;
    private const int MultisigSignatureSize = 64;
    private const int MaxMultisigSigners = 256;

    private static readonly byte[] AttestationDomain = new byte[]
    {
        (byte)'N', (byte)'4', (byte)'A', (byte)'T', (byte)'T', (byte)'S', (byte)'T', (byte)'1'
    };

    private static readonly byte[] ActionTagSetMinQuorum = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'m', (byte)'u', (byte)'l', (byte)'t', (byte)'i', (byte)'s', (byte)'i', (byte)'g', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'M', (byte)'i', (byte)'n', (byte)'Q', (byte)'u', (byte)'o', (byte)'r', (byte)'u', (byte)'m'
    };

    private static readonly byte[] ActionTagSetChainMinQuorum = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'m', (byte)'u', (byte)'l', (byte)'t', (byte)'i', (byte)'s', (byte)'i', (byte)'g', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'C', (byte)'h', (byte)'a', (byte)'i', (byte)'n', (byte)'M', (byte)'i', (byte)'n', (byte)'Q', (byte)'u', (byte)'o', (byte)'r', (byte)'u', (byte)'m'
    };

    private static readonly byte[] ActionTagSetGovernanceController = new byte[]
    {
        (byte)'n', (byte)'e', (byte)'o', (byte)'4', (byte)'-',
        (byte)'m', (byte)'u', (byte)'l', (byte)'t', (byte)'i', (byte)'s', (byte)'i', (byte)'g', (byte)':',
        (byte)'s', (byte)'e', (byte)'t', (byte)'G', (byte)'o', (byte)'v', (byte)'e', (byte)'r', (byte)'n', (byte)'a', (byte)'n', (byte)'c', (byte)'e',
        (byte)'C', (byte)'o', (byte)'n', (byte)'t', (byte)'r', (byte)'o', (byte)'l', (byte)'l', (byte)'e', (byte)'r'
    };

    public const int DefaultMinQuorum = 1;  // Minimum signatures required

    [DisplayName("OwnerChanged")]
    public static event Action<UInt160, UInt160> OnOwnerChanged = default!;

    [DisplayName("GovernanceControllerSet")]
    public static event Action<UInt160> OnGovernanceControllerSet = default!;

    [DisplayName("MinQuorumSet")]
    public static event Action<uint> OnMinQuorumSet = default!;

    [DisplayName("ChainMinQuorumSet")]
    public static event Action<uint, uint> OnChainMinQuorumSet = default!;

    [DisplayName("GovernanceLocked")]
    public static event Action OnGovernanceLocked = default!;

    public static void _deploy(object data, bool update)
    {
        if (update) return;
        var owner = (UInt160)data;
        ExecutionEngine.Assert(owner.IsValid && !owner.IsZero, "invalid owner");
        Storage.Put(new byte[] { KeyOwner }, owner);
        Storage.Put(new byte[] { KeyMinQuorum }, (BigInteger)DefaultMinQuorum);
    }

    [Safe]
    public static UInt160 GetOwner()
    {
        var raw = Storage.Get(new byte[] { KeyOwner });
        return raw == null ? UInt160.Zero : (UInt160)raw;
    }

    [Safe]
    public static bool IsGovernanceLocked()
    {
        return Storage.Get(new byte[] { KeyGovernanceLocked }) != null;
    }

    public static void LockGovernance()
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance already locked");
        ExecutionEngine.Assert(GetGovernanceController() != UInt160.Zero, "governance controller not configured");
        Storage.Put(new byte[] { KeyGovernanceLocked }, new byte[] { 1 });
        OnGovernanceLocked();
    }

    public static void SetOwner(UInt160 newOwner)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        ExecutionEngine.Assert(newOwner.IsValid && !newOwner.IsZero, "invalid new owner");
        var oldOwner = GetOwner();
        Storage.Put(new byte[] { KeyOwner }, newOwner);
        OnOwnerChanged(oldOwner, newOwner);
    }

    [Safe]
    public static UInt160 GetGovernanceController()
    {
        var raw = Storage.Get(new byte[] { KeyGovernanceController });
        return raw == null ? UInt160.Zero : (UInt160)raw;
    }

    public static void SetGovernanceController(UInt160 controller)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        ExecutionEngine.Assert(controller.IsValid && !controller.IsZero, "invalid governance controller");
        Storage.Put(new byte[] { KeyGovernanceController }, controller);
        OnGovernanceControllerSet(controller);
    }

    [Safe]
    public static uint GetMinQuorum()
    {
        var raw = Storage.Get(new byte[] { KeyMinQuorum });
        return raw == null ? DefaultMinQuorum : (uint)(BigInteger)raw;
    }

    public static void SetMinQuorum(uint minQuorum)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        ExecutionEngine.Assert(minQuorum > 0, "quorum must be positive");
        ExecutionEngine.Assert(minQuorum <= MaxMultisigSigners, "quorum exceeds max signers");
        Storage.Put(new byte[] { KeyMinQuorum }, (BigInteger)minQuorum);
        OnMinQuorumSet(minQuorum);
    }

    [Safe]
    public static uint GetChainMinQuorum(uint chainId)
    {
        var raw = Storage.Get(ChainMinQuorumKey(chainId));
        return raw == null ? GetMinQuorum() : (uint)(BigInteger)raw;
    }

    public static void SetChainMinQuorum(uint chainId, uint minQuorum)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsGovernanceLocked(), "governance locked");
        ExecutionEngine.Assert(chainId > 0, "chainId 0 reserved for L1");
        ExecutionEngine.Assert(minQuorum > 0, "quorum must be positive");
        ExecutionEngine.Assert(minQuorum <= MaxMultisigSigners, "quorum exceeds max signers");
        Storage.Put(ChainMinQuorumKey(chainId), (BigInteger)minQuorum);
        OnChainMinQuorumSet(chainId, minQuorum);
    }

    public static void ExecuteGovernanceProposal(byte[] action, ulong proposalId)
    {
        ExecutionEngine.Assert(action != null, "action required");
        var act = action!;
        ExecutionEngine.Assert(IsGovernanceLocked(), "governance not locked");
        var gov = GetGovernanceController();
        ExecutionEngine.Assert(gov.IsValid && !gov.IsZero, "governance controller not configured");
        ExecutionEngine.Assert(Runtime.CheckWitness(gov), "not authorized");

        var isApproved = (bool)Contract.Call(gov, "isApprovedAndTimelocked", CallFlags.ReadOnly, proposalId);
        ExecutionEngine.Assert(isApproved, "proposal not approved + timelocked");

        if (StartsWith(act, ActionTagSetMinQuorum))
        {
            ExecutionEngine.Assert(act.Length == ActionTagSetMinQuorum.Length + 4, "invalid setMinQuorum action size");
            var minQuorum = ReadUInt32(act, ActionTagSetMinQuorum.Length);
            ExecutionEngine.Assert(minQuorum > 0 && minQuorum <= MaxMultisigSigners, "invalid quorum");
            AssertActionEquals(act, BuildSetMinQuorumAction(minQuorum));
            var consumedKey = GovernanceConsumedKey(PrefixConsumedSetMinQuorum, proposalId);
            ExecutionEngine.Assert(Storage.Get(consumedKey) == null, "proposal already consumed");
            Storage.Put(consumedKey, new byte[] { 1 });
            Storage.Put(new byte[] { KeyMinQuorum }, (BigInteger)minQuorum);
            OnMinQuorumSet(minQuorum);
            return;
        }

        if (StartsWith(act, ActionTagSetChainMinQuorum))
        {
            ExecutionEngine.Assert(act.Length == ActionTagSetChainMinQuorum.Length + 8, "invalid setChainMinQuorum action size");
            var chainId = ReadUInt32(act, ActionTagSetChainMinQuorum.Length);
            var minQuorum = ReadUInt32(act, ActionTagSetChainMinQuorum.Length + 4);
            ExecutionEngine.Assert(chainId > 0, "chainId 0 reserved for L1");
            ExecutionEngine.Assert(minQuorum > 0 && minQuorum <= MaxMultisigSigners, "invalid quorum");
            AssertActionEquals(act, BuildSetChainMinQuorumAction(chainId, minQuorum));
            var consumedKey = GovernanceConsumedKey(PrefixConsumedSetChainMinQuorum, proposalId);
            ExecutionEngine.Assert(Storage.Get(consumedKey) == null, "proposal already consumed");
            Storage.Put(consumedKey, new byte[] { 1 });
            Storage.Put(ChainMinQuorumKey(chainId), (BigInteger)minQuorum);
            OnChainMinQuorumSet(chainId, minQuorum);
            return;
        }

        if (StartsWith(act, ActionTagSetGovernanceController))
        {
            ExecutionEngine.Assert(act.Length == ActionTagSetGovernanceController.Length + 20, "invalid setGovernanceController action size");
            var controller = (UInt160)ReadBytes(act, ActionTagSetGovernanceController.Length, 20);
            ExecutionEngine.Assert(controller.IsValid && !controller.IsZero, "invalid governance controller");
            AssertActionEquals(act, BuildSetGovernanceControllerAction(controller));
            var consumedKey = GovernanceConsumedKey(PrefixConsumedSetGovernanceController, proposalId);
            ExecutionEngine.Assert(Storage.Get(consumedKey) == null, "proposal already consumed");
            Storage.Put(consumedKey, new byte[] { 1 });
            Storage.Put(new byte[] { KeyGovernanceController }, controller);
            OnGovernanceControllerSet(controller);
            return;
        }

        ExecutionEngine.Assert(false, "unknown governance action");
    }

    [Safe]
    public static byte[] BuildSetMinQuorumAction(uint minQuorum)
    {
        var buf = new byte[ActionTagSetMinQuorum.Length + 4];
        for (var i = 0; i < ActionTagSetMinQuorum.Length; i++) buf[i] = ActionTagSetMinQuorum[i];
        WriteUInt32(buf, ActionTagSetMinQuorum.Length, minQuorum);
        return buf;
    }

    [Safe]
    public static byte[] BuildSetChainMinQuorumAction(uint chainId, uint minQuorum)
    {
        var buf = new byte[ActionTagSetChainMinQuorum.Length + 8];
        for (var i = 0; i < ActionTagSetChainMinQuorum.Length; i++) buf[i] = ActionTagSetChainMinQuorum[i];
        WriteUInt32(buf, ActionTagSetChainMinQuorum.Length, chainId);
        WriteUInt32(buf, ActionTagSetChainMinQuorum.Length + 4, minQuorum);
        return buf;
    }

    [Safe]
    public static byte[] BuildSetGovernanceControllerAction(UInt160 controller)
    {
        ExecutionEngine.Assert(controller.IsValid && !controller.IsZero, "invalid governance controller");
        var buf = new byte[ActionTagSetGovernanceController.Length + 20];
        for (var i = 0; i < ActionTagSetGovernanceController.Length; i++) buf[i] = ActionTagSetGovernanceController[i];
        var b = (byte[])controller;
        for (var i = 0; i < 20; i++) buf[ActionTagSetGovernanceController.Length + i] = b[i];
        return buf;
    }

    /// <summary>
    /// Verify a multisig attestation proof for a batch commitment.
    /// </summary>
    /// <remarks>
    /// Called by ZkVerifier for ProofType.Multisig commitments. Extracts the proof payload,
    /// decodes signatures, verifies each signature against the public input hash using
    /// CryptoLib.VerifyWithECDsa, and checks that signers are registered sequencers
    /// via GovernanceController.IsSequencerRegistered. Returns true only if the number of
    /// valid signatures meets the minimum quorum.
    ///
    /// Quorum counts DISTINCT registered signers. Repeating the same (public key, signature)
    /// pair does not add a vote, so one committee member can never satisfy an M-of-N quorum
    /// on its own.
    /// </remarks>
    [Safe]
    public static bool VerifyMultisigProof(byte[] commitmentBytes)
    {
        if (commitmentBytes == null || commitmentBytes.Length < ProofBytesOffset) return false;
        if (commitmentBytes[ProofTypeOffset] != ProofTypeMultisig) return false;

        var governance = GetGovernanceController();
        if (governance == UInt160.Zero) return false;

        var proofLen = ReadInt32(commitmentBytes, ProofLenOffset);
        if (proofLen <= 0 || proofLen > 1024 * 1024) return false;
        if (commitmentBytes.Length != ProofBytesOffset + proofLen) return false;

        var payload = ReadBytes(commitmentBytes, ProofBytesOffset, proofLen);
        if (payload.Length < MultisigPayloadSignaturesOffset) return false;
        if (payload[0] != MultisigPayloadVersion) return false;

        var signerCount = ReadUInt16(payload, MultisigPayloadSignerCountOffset);
        if (signerCount == 0 || signerCount > MaxMultisigSigners) return false;

        var expectedSize = MultisigPayloadSignaturesOffset + signerCount * (MultisigPublicKeySize + MultisigSignatureSize);
        if (payload.Length != expectedSize) return false;

        var chainId = ReadUInt32(commitmentBytes, 0);
        if (chainId == 0) return false;
        var minQuorum = GetChainMinQuorum(chainId);
        if (minQuorum == 0 || signerCount < minQuorum) return false;

        var publicInputHash = ReadBytes(commitmentBytes, PublicInputHashOffset, 32);
        var signedMessage = BuildAttestationMessage(publicInputHash);

        var validSignatures = 0;
        var pos = MultisigPayloadSignaturesOffset;
        var seenSigners = new byte[signerCount][];

        for (var i = 0; i < signerCount; i++)
        {
            var pubKeyBytes = ReadBytes(payload, pos, MultisigPublicKeySize);
            pos += MultisigPublicKeySize;
            var signature = ReadBytes(payload, pos, MultisigSignatureSize);
            pos += MultisigSignatureSize;

            if (pubKeyBytes[0] != 0x02 && pubKeyBytes[0] != 0x03) continue;
            if (ContainsSigner(seenSigners, validSignatures, pubKeyBytes)) continue;

            var pubKey = (ECPoint)pubKeyBytes;
            var isRegistered = (bool)Contract.Call(
                governance, "isSequencerRegistered",
                CallFlags.ReadOnly,
                chainId, pubKey);
            if (!isRegistered) continue;

            var isValid = CryptoLib.VerifyWithECDsa(
                (ByteString)signedMessage,
                pubKey,
                (ByteString)signature,
                NamedCurveHash.secp256r1SHA256);

            if (!isValid) continue;

            seenSigners[validSignatures] = pubKeyBytes;
            validSignatures++;
            if (validSignatures >= minQuorum) return true;
        }

        return false;
    }

    private static byte[] BuildAttestationMessage(byte[] publicInputHash)
        => Helper.Concat(AttestationDomain, publicInputHash);

    private static byte[] ChainMinQuorumKey(uint chainId) => new byte[]
    {
        PrefixChainMinQuorum,
        (byte)chainId,
        (byte)(chainId >> 8),
        (byte)(chainId >> 16),
        (byte)(chainId >> 24),
    };

    /// <summary>
    /// True when <paramref name="candidate"/> matches one of the first
    /// <paramref name="count"/> entries of <paramref name="signers"/>.
    /// </summary>
    private static bool ContainsSigner(byte[][] signers, int count, byte[] candidate)
    {
        for (var i = 0; i < count; i++)
        {
            var existing = signers[i];
            if (existing == null) continue;
            var same = true;
            for (var j = 0; j < MultisigPublicKeySize; j++)
            {
                if (existing[j] != candidate[j]) { same = false; break; }
            }
            if (same) return true;
        }
        return false;
    }

    private static int ReadInt32(byte[] data, int offset) =>
        data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24);

    private static ushort ReadUInt16(byte[] data, int offset) =>
        (ushort)(data[offset] | (data[offset + 1] << 8));

    private static uint ReadUInt32(byte[] data, int offset) =>
        (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));

    private static byte[] GovernanceConsumedKey(byte prefix, ulong proposalId)
    {
        var k = new byte[9];
        k[0] = prefix;
        for (var i = 0; i < 8; i++) k[1 + i] = (byte)(proposalId >> (8 * i));
        return k;
    }

    private static bool StartsWith(byte[] value, byte[] prefix)
    {
        if (value.Length < prefix.Length) return false;
        for (var i = 0; i < prefix.Length; i++)
            if (value[i] != prefix[i]) return false;
        return true;
    }

    private static void AssertActionEquals(byte[] action, byte[] expected)
    {
        ExecutionEngine.Assert(action.Length == expected.Length, "governance action length mismatch");
        for (var i = 0; i < expected.Length; i++)
            ExecutionEngine.Assert(action[i] == expected[i], "governance action payload mismatch");
    }

    private static void WriteUInt32(byte[] target, int offset, uint value)
    {
        target[offset] = (byte)value;
        target[offset + 1] = (byte)(value >> 8);
        target[offset + 2] = (byte)(value >> 16);
        target[offset + 3] = (byte)(value >> 24);
    }

    private static byte[] ReadBytes(byte[] data, int offset, int length)
    {
        var res = new byte[length];
        for (var i = 0; i < length; i++) res[i] = data[offset + i];
        return res;
    }
}
