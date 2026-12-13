using System;
using System.ComponentModel;
using System.Numerics;
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;

namespace NeoHub.SharedBridge;

/// <summary>
/// Canonical asset escrow shared across all Neo Elastic Network L2 chains. Locks platform assets
/// (GAS / NEO / USDT / USDC / BTC) and NEP-17 tokens on deposit, releases against finalized
/// <c>withdrawalRoot</c> proofs. Also hosts native asset mapping (former TokenRegistry) and
/// cross-chain messaging (former MessageRouter) in a unified Pillar 2 contract. See doc.md §11.
/// </summary>
[DisplayName("NeoHub.SharedBridge")]
[ContractAuthor("R3E Network", "dev@r3e.network")]
[ContractDescription("Canonical asset escrow + L1↔L2 transfer + message router for Neo Elastic Network.")]
[ContractVersion("0.3.0")]
[ContractSourceCode("https://github.com/r3e-network/neo-n4/tree/master/contracts/NeoHub.SharedBridge")]
[ContractPermission(Permission.Any, Method.Any)]
public partial class SharedBridgeContract : SmartContract
{
    private const byte PrefixDepositNonce = 0x01;       // 0x01 + chainId(4B) → next nonce (8B)
    private const byte PrefixDeposit = 0x02;            // 0x02 + chainId(4B) + nonce(8B) → encoded deposit msg
    private const byte PrefixWithdrawalConsumed = 0x03; // 0x03 + chainId(4B) + leafHash(32B) → 1
    private const byte PrefixPendingTransfer = 0x04;    // 0x04 + asset(20B) + from(20B) → 1
    private const byte PrefixLockedBalance = 0x05;      // 0x05 + chainId(4B) + asset(20B) → per-chain escrowed amount (BigInteger)
    private const byte KeyLockedBalanceMigrationSealed = 0x06; // 1 once the migration backfill is sealed

    // Native asset mapping prefixes (former TokenRegistry)
    private const byte PrefixMapping = 0x10;            // 0x10 + l1Asset(20B) + l2ChainId(4B) → encoded mapping (50B)
    private const byte PrefixReverseMapping = 0x11;     // 0x11 + l2Asset(20B) + l2ChainId(4B) → l1Asset(20B)

    // Native cross-chain messaging prefixes (former MessageRouter)
    private const byte PrefixL1ToL2Nonce = 0x20;         // 0x20 + targetChainId(4B) → next nonce (8B)
    private const byte PrefixL1ToL2Msg = 0x21;           // 0x21 + targetChainId(4B) + nonce(8B) → encoded msg
    private const byte PrefixL2ToL1Root = 0x22;          // 0x22 + chainId(4B) + batchNum(8B) → root
    private const byte PrefixL2ToL2Root = 0x23;          // 0x23 + chainId(4B) + batchNum(8B) → root
    private const byte PrefixConsumedMsg = 0x24;         // 0x24 + msgHash(32B) → 1

    private const byte PrefixEmergencyManager = 0xFC;
    private const byte PrefixSettlementManager = 0xFD;
    private const byte PrefixTokenRegistry = 0xFE;
    private const byte KeyGovernanceLocked = 0xFB;

    // Governance-relay replay protection: one execution per (action type, proposalId).
    private const byte PrefixConsumedSetSettlementManager = 0xF1; // 0xF1 + proposalId(8B) -> 1
    private const byte PrefixConsumedRegisterMapping = 0xF2;      // 0xF2 + proposalId(8B) -> 1
    private const byte PrefixConsumedSetMappingActive = 0xF3;     // 0xF3 + proposalId(8B) -> 1
    private const byte PrefixConsumedSetEmergencyManager = 0xF4;  // 0xF4 + proposalId(8B) -> 1
    private const byte PrefixConsumedSetGovernanceController = 0xF5; // 0xF5 + proposalId(8B) -> 1
    private const byte KeyOwner = 0xFF;

    private const byte AssetTypeGas = 0;
    private const byte AssetTypeNeo = 1;
    private const byte AssetTypePlatformUsdt = 5;
    private const byte AssetTypePlatformUsdc = 6;
    private const byte AssetTypePlatformBtc = 7;
    private const int MessageHeaderSize = 61;
    private const int MaxL1ToL2MessagePayloadSize = ushort.MaxValue - MessageHeaderSize;
    private const int MaxL2ToL1MessagePayloadSize = 1024 * 1024;
    private const byte MessageTypeCall = 2;
    public const int MappingSize = 20 + 4 + 20 + 6; // 50 bytes

    #region Events

    [DisplayName("DepositEnqueued")]
    public static event Action<uint, ulong, UInt160, UInt160, BigInteger> OnDepositEnqueued = default!;

    [DisplayName("WithdrawalFinalized")]
    public static event Action<uint, UInt160, UInt160, BigInteger> OnWithdrawalFinalized = default!;

    [DisplayName("MappingRegistered")]
    public static event Action<UInt160, uint, UInt160> OnMappingRegistered = default!;

    [DisplayName("MappingActiveChanged")]
    public static event Action<UInt160, uint, bool> OnMappingActiveChanged = default!;

    [DisplayName("L1ToL2Enqueued")]
    public static event Action<uint, ulong, UInt160, UInt160> OnL1ToL2Enqueued = default!;

    [DisplayName("L2ToL1Consumed")]
    public static event Action<uint, UInt256> OnL2ToL1Consumed = default!;

    [DisplayName("MessageRootsPublished")]
    public static event Action<uint, ulong, UInt256, UInt256> OnMessageRootsPublished = default!;

    [DisplayName("OwnerChanged")]
    public static event Action<UInt160, UInt160> OnOwnerChanged = default!;

    [DisplayName("EmergencyManagerChanged")]
    public static event Action<UInt160> OnEmergencyManagerChanged = default!;

    [DisplayName("LockedBalanceMigrated")]
    public static event Action<uint, UInt160, BigInteger> OnLockedBalanceMigrated = default!;

    [DisplayName("LockedBalanceMigrationSealed")]
    public static event Action OnLockedBalanceMigrationSealed = default!;

    [DisplayName("GovernanceLocked")]
    public static event Action<UInt160> OnGovernanceLocked = default!;

    [DisplayName("SettlementManagerChanged")]
    public static event Action<UInt160> OnSettlementManagerChanged = default!;

    #endregion

    public static void _deploy(object data, bool update)
    {
        if (update) return;
        var arr = (object[])data;
        var owner = (UInt160)arr[0];
        ExecutionEngine.Assert(owner.IsValid && !owner.IsZero, "invalid owner");
        Storage.Put(new byte[] { KeyOwner }, owner);
        if (arr.Length > 1)
        {
            var sm = (UInt160)arr[1];
            Storage.Put(new byte[] { PrefixSettlementManager }, sm);
        }
        if (arr.Length > 2)
        {
            var tr = (UInt160)arr[2];
            Storage.Put(new byte[] { PrefixTokenRegistry }, tr);
        }
        Storage.Put(new byte[] { KeyLockedBalanceMigrationSealed }, new byte[] { 1 });
    }

    #region Internal Helpers

    private static void ValidateWithdrawalArgs(uint chainId, UInt160 asset, UInt160 recipient, BigInteger amount)
    {
        ExecutionEngine.Assert(chainId > 0, "chainId 0 is reserved for L1");
        ExecutionEngine.Assert(asset.IsValid && !asset.IsZero, "invalid asset");
        ExecutionEngine.Assert(recipient.IsValid && !recipient.IsZero, "invalid recipient");
        ExecutionEngine.Assert(amount > 0, "amount must be positive");
    }

    private static void ValidateWithdrawalLeafBinding(
        uint chainId,
        UInt256 leafHash,
        UInt160 emittingContract,
        UInt160 l2Sender,
        UInt160 l2Asset,
        ulong withdrawalNonce,
        UInt160 asset,
        UInt160 recipient,
        BigInteger amount)
    {
        ExecutionEngine.Assert(emittingContract.IsValid && !emittingContract.IsZero, "invalid emitting contract");
        ExecutionEngine.Assert(l2Sender.IsValid && !l2Sender.IsZero, "invalid l2Sender");
        ExecutionEngine.Assert(l2Asset.IsValid && !l2Asset.IsZero, "invalid l2Asset");

        var mappedL2Asset = GetL2Asset(asset, chainId);
        ExecutionEngine.Assert(mappedL2Asset.Equals(l2Asset), "l2Asset mismatch with registered mapping");

        var recomputed = ComputeWithdrawalLeafHash(
            chainId, emittingContract, l2Sender, l2Asset, withdrawalNonce, asset, recipient, amount);
        ExecutionEngine.Assert(recomputed.Equals(leafHash), "leaf hash mismatch with supplied fields");
    }

    private static UInt256 ComputeWithdrawalLeafHash(
        uint chainId,
        UInt160 emittingContract,
        UInt160 l2Sender,
        UInt160 l2Asset,
        ulong withdrawalNonce,
        UInt160 l1Asset,
        UInt160 l1Recipient,
        BigInteger amount)
    {
        var amountBytes = ToUnsignedLittleEndian(amount);
        var totalLen = 4 + 20 + 20 + 20 + 8 + 20 + 20 + 4 + amountBytes.Length;
        var buf = new byte[totalLen];
        var pos = 0;

        buf[pos++] = (byte)chainId;
        buf[pos++] = (byte)(chainId >> 8);
        buf[pos++] = (byte)(chainId >> 16);
        buf[pos++] = (byte)(chainId >> 24);

        CopyBytes((byte[])emittingContract, buf, ref pos, 20);
        CopyBytes((byte[])l2Sender, buf, ref pos, 20);
        CopyBytes((byte[])l2Asset, buf, ref pos, 20);

        buf[pos++] = (byte)withdrawalNonce;
        buf[pos++] = (byte)(withdrawalNonce >> 8);
        buf[pos++] = (byte)(withdrawalNonce >> 16);
        buf[pos++] = (byte)(withdrawalNonce >> 24);
        buf[pos++] = (byte)(withdrawalNonce >> 32);
        buf[pos++] = (byte)(withdrawalNonce >> 40);
        buf[pos++] = (byte)(withdrawalNonce >> 48);
        buf[pos++] = (byte)(withdrawalNonce >> 56);

        CopyBytes((byte[])l1Asset, buf, ref pos, 20);
        CopyBytes((byte[])l1Recipient, buf, ref pos, 20);

        var len = amountBytes.Length;
        buf[pos++] = (byte)len;
        buf[pos++] = (byte)(len >> 8);
        buf[pos++] = (byte)(len >> 16);
        buf[pos++] = (byte)(len >> 24);
        CopyBytes(amountBytes, buf, ref pos, len);

        var h1 = CryptoLib.Sha256((ByteString)buf);
        var h2 = CryptoLib.Sha256(h1);
        return (UInt256)h2;
    }

    private static void CopyBytes(byte[] src, byte[] dest, ref int pos, int length)
    {
        for (var i = 0; i < length; i++) dest[pos + i] = src[i];
        pos += length;
    }

    private static byte[] ToUnsignedLittleEndian(BigInteger value)
    {
        var signed = value.ToByteArray();
        if (signed.Length > 1 && signed[signed.Length - 1] == 0)
        {
            var trimmed = new byte[signed.Length - 1];
            for (var i = 0; i < trimmed.Length; i++) trimmed[i] = signed[i];
            return trimmed;
        }
        return signed;
    }

    private static ulong NextDepositNonce(uint chainId)
    {
        var key = DepositNonceKey(chainId);
        var raw = Storage.Get(key);
        var next = raw == null ? 1 : (ulong)(BigInteger)raw + 1;
        Storage.Put(key, (BigInteger)next);
        return next;
    }

    private static ulong NextL1ToL2Nonce(uint chainId)
    {
        var key = L1ToL2NonceKey(chainId);
        var raw = Storage.Get(key);
        var next = raw == null ? 1 : (ulong)(BigInteger)raw + 1;
        Storage.Put(key, (BigInteger)next);
        return next;
    }

    private static byte[] DepositNonceKey(uint chainId) => Append4(PrefixDepositNonce, chainId);
    private static byte[] L1ToL2NonceKey(uint chainId) => Append4(PrefixL1ToL2Nonce, chainId);
    private static byte[] L1ToL2MsgKey(uint chainId, ulong nonce) => Append4And8(PrefixL1ToL2Msg, chainId, nonce);
    private static byte[] L2ToL1RootKey(uint chainId, ulong batchNum) => Append4And8(PrefixL2ToL1Root, chainId, batchNum);
    private static byte[] L2ToL2RootKey(uint chainId, ulong batchNum) => Append4And8(PrefixL2ToL2Root, chainId, batchNum);
    private static byte[] ConsumedMsgKey(UInt256 hash) => AppendBytes(PrefixConsumedMsg, (byte[])hash);

    private static byte[] MappingKey(UInt160 l1Asset, uint chainId)
    {
        var key = new byte[1 + 20 + 4];
        key[0] = PrefixMapping;
        WriteUInt160(key, 1, l1Asset);
        key[21] = (byte)chainId;
        key[22] = (byte)(chainId >> 8);
        key[23] = (byte)(chainId >> 16);
        key[24] = (byte)(chainId >> 24);
        return key;
    }

    private static byte[] ReverseMappingKey(UInt160 l2Asset, uint chainId)
    {
        var key = new byte[1 + 20 + 4];
        key[0] = PrefixReverseMapping;
        WriteUInt160(key, 1, l2Asset);
        WriteUInt32(key, 21, chainId);
        return key;
    }

    private static byte[] DepositKey(uint chainId, ulong nonce) => Append4And8(PrefixDeposit, chainId, nonce);

    private static byte[] WithdrawalKey(uint chainId, UInt256 leafHash)
    {
        var key = new byte[5 + 32];
        key[0] = PrefixWithdrawalConsumed;
        key[1] = (byte)chainId;
        key[2] = (byte)(chainId >> 8);
        key[3] = (byte)(chainId >> 16);
        key[4] = (byte)(chainId >> 24);
        var hashBytes = (byte[])leafHash;
        for (var i = 0; i < 32; i++) key[5 + i] = hashBytes[i];
        return key;
    }

    private static byte[] PendingTransferKey(UInt160 asset, UInt160 from)
    {
        var key = new byte[1 + 20 + 20];
        key[0] = PrefixPendingTransfer;
        WriteUInt160(key, 1, asset);
        WriteUInt160(key, 21, from);
        return key;
    }

    private static byte[] LockedBalanceKey(uint chainId, UInt160 asset)
    {
        var key = new byte[1 + 4 + 20];
        key[0] = PrefixLockedBalance;
        key[1] = (byte)chainId;
        key[2] = (byte)(chainId >> 8);
        key[3] = (byte)(chainId >> 16);
        key[4] = (byte)(chainId >> 24);
        WriteUInt160(key, 5, asset);
        return key;
    }

    private static byte[] EncodeL1ToL2Message(
        uint targetChainId, UInt160 targetContract, UInt160 sender, ulong nonce, byte[] payload)
    {
        // Neo.L2.State.MessageHasher.EncodeMessage (doc.md §10): source L1 = 0,
        // target chain, nonce, sender, receiver, Call = 2, payload length, payload.
        var buffer = new byte[MessageHeaderSize + payload.Length];
        WriteUInt32(buffer, 0, 0);
        WriteUInt32(buffer, 4, targetChainId);
        WriteUInt64(buffer, 8, nonce);
        WriteUInt160(buffer, 16, sender);
        WriteUInt160(buffer, 36, targetContract);
        buffer[56] = 2;
        WriteUInt32(buffer, 57, (uint)payload.Length);
        var position = MessageHeaderSize;
        CopyBytes(payload, buffer, ref position, payload.Length);
        return buffer;
    }

    private static byte[] EncodeDeposit(UInt160 asset, BigInteger amount, UInt160 recipient, UInt160 sender, ulong nonce)
    {
        var amountBytes = ToUnsignedLittleEndian(amount);
        var totalLen = 20 + 20 + 20 + 8 + 4 + amountBytes.Length;
        var buf = new byte[totalLen];
        var pos = 0;

        CopyBytes((byte[])asset, buf, ref pos, 20);
        CopyBytes((byte[])recipient, buf, ref pos, 20);
        CopyBytes((byte[])sender, buf, ref pos, 20);

        buf[pos++] = (byte)nonce;
        buf[pos++] = (byte)(nonce >> 8);
        buf[pos++] = (byte)(nonce >> 16);
        buf[pos++] = (byte)(nonce >> 24);
        buf[pos++] = (byte)(nonce >> 32);
        buf[pos++] = (byte)(nonce >> 40);
        buf[pos++] = (byte)(nonce >> 48);
        buf[pos++] = (byte)(nonce >> 56);

        var len = amountBytes.Length;
        buf[pos++] = (byte)len;
        buf[pos++] = (byte)(len >> 8);
        buf[pos++] = (byte)(len >> 16);
        buf[pos++] = (byte)(len >> 24);
        CopyBytes(amountBytes, buf, ref pos, len);

        return buf;
    }

    private static byte[] Append4(byte pfx, uint id)
    {
        return new byte[] { pfx, (byte)id, (byte)(id >> 8), (byte)(id >> 16), (byte)(id >> 24) };
    }

    private static byte[] Append4And8(byte pfx, uint id, ulong num)
    {
        var res = new byte[13];
        res[0] = pfx;
        res[1] = (byte)id;
        res[2] = (byte)(id >> 8);
        res[3] = (byte)(id >> 16);
        res[4] = (byte)(id >> 24);
        for (var i = 0; i < 8; i++)
            res[5 + i] = (byte)((num >> (8 * i)) & 0xFF);
        return res;
    }

    private static byte[] AppendBytes(byte pfx, byte[] payload)
    {
        var res = new byte[1 + payload.Length];
        res[0] = pfx;
        for (var i = 0; i < payload.Length; i++) res[1 + i] = payload[i];
        return res;
    }

    private static void WriteUInt160(byte[] dest, int offset, UInt160 val)
    {
        var b = (byte[])val;
        for (var i = 0; i < 20; i++) dest[offset + i] = b[i];
    }

    private static void WriteUInt32(byte[] dest, int offset, uint val)
    {
        dest[offset] = (byte)val;
        dest[offset + 1] = (byte)(val >> 8);
        dest[offset + 2] = (byte)(val >> 16);
        dest[offset + 3] = (byte)(val >> 24);
    }

    private static void WriteUInt64(byte[] dest, int offset, ulong val)
    {
        for (var i = 0; i < 8; i++) dest[offset + i] = (byte)(val >> (8 * i));
    }

    private static UInt160 ReadUInt160(byte[] data, int offset)
    {
        var b = new byte[20];
        for (var i = 0; i < 20; i++) b[i] = data[offset + i];
        return (UInt160)b;
    }

    private static uint ReadUInt32(byte[] data, int offset) =>
        (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));

    private static ulong ReadUInt64(byte[] data, int offset)
    {
        ulong value = 0;
        for (var i = 0; i < 8; i++) value |= (ulong)data[offset + i] << (8 * i);
        return value;
    }

    #endregion
}
