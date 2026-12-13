using System;
using System.Numerics;
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;

namespace NeoHub.SharedBridge;

public partial class SharedBridgeContract
{
    #region Asset Escrow: Deposit & Withdrawal

    public static ulong Deposit(UInt160 asset, BigInteger amount, uint targetChainId, UInt160 l2Recipient)
    {
        ExecutionEngine.Assert(targetChainId > 0, "targetChainId 0 is reserved for L1");
        ExecutionEngine.Assert(!IsChainPaused(targetChainId), "network or chain paused");
        AssertTargetChainActive(targetChainId);
        ExecutionEngine.Assert(asset.IsValid && !asset.IsZero, "invalid asset");
        ExecutionEngine.Assert(amount > 0, "amount must be positive");
        ExecutionEngine.Assert(l2Recipient.IsValid && !l2Recipient.IsZero, "invalid recipient");

        var mappingRaw = Storage.Get(MappingKey(asset, targetChainId));
        ExecutionEngine.Assert(mappingRaw != null, "asset not mapped for target chain");
        var mapping = (byte[])mappingRaw!;
        var mappedL2Asset = ReadUInt160(mapping, 24);
        ExecutionEngine.Assert(mappedL2Asset.IsValid && !mappedL2Asset.IsZero, "asset not mapped for target chain");
        ExecutionEngine.Assert(mapping[49] == 1, "asset mapping inactive");
        AssertMintableDeposit(amount, mapping[47], mapping[48]);

        var depositor = Runtime.Transaction.Sender;
        ExecutionEngine.Assert(depositor.IsValid && !depositor.IsZero, "invalid transaction sender");
        ExecutionEngine.Assert(Runtime.CheckWitness(depositor), "transaction sender witness required");

        var nonce = NextDepositNonce(targetChainId);
        var encoded = EncodeDeposit(asset, amount, l2Recipient, depositor, nonce);
        Storage.Put(DepositKey(targetChainId, nonce), encoded);

        var pendingKey = PendingTransferKey(asset, depositor);
        ExecutionEngine.Assert(Storage.Get(pendingKey) == null, "transfer already in flight");
        Storage.Put(pendingKey, amount);
        var transferred = (bool)Contract.Call(
            asset, "transfer",
            CallFlags.All,
            depositor, Runtime.ExecutingScriptHash, amount, null!);
        ExecutionEngine.Assert(transferred, "asset transfer failed");
        ExecutionEngine.Assert(Storage.Get(pendingKey) == null, "deposit payment callback did not complete");

        CreditLockedBalance(targetChainId, asset, amount);
        OnDepositEnqueued(targetChainId, nonce, asset, l2Recipient, amount);
        return nonce;
    }

    // N4 genesis V1 applies the per-mint limit in L2 units. Check before allocating a nonce
    // or calling the token. Compare before multiplying to stay inside the NeoVM integer range.
    private static void AssertMintableDeposit(BigInteger amount, byte l1Decimals, byte l2Decimals)
    {
        var maxMint = BigInteger.One << 128;
        if (l1Decimals > l2Decimals)
        {
            var divisor = BigInteger.Pow(10, l1Decimals - l2Decimals);
            ExecutionEngine.Assert(amount % divisor == 0, "deposit cannot be represented exactly on L2");
            amount /= divisor;
        }
        else if (l2Decimals > l1Decimals)
        {
            maxMint /= BigInteger.Pow(10, l2Decimals - l1Decimals);
        }
        ExecutionEngine.Assert(amount <= maxMint, "deposit exceeds L2 mint limit");
    }

    public static void OnNEP17Payment(UInt160 from, BigInteger amount, object data)
    {
        var asset = Runtime.CallingScriptHash;
        var pendingKey = PendingTransferKey(asset, from);
        var expectedRaw = Storage.Get(pendingKey);
        ExecutionEngine.Assert(expectedRaw != null, "unsolicited transfer rejected; use deposit()");
        ExecutionEngine.Assert(amount == (BigInteger)expectedRaw!, "deposit transfer amount mismatch");
        Storage.Delete(pendingKey);
    }

    [Safe]
    public static byte[]? GetDeposit(uint chainId, ulong nonce)
    {
        var raw = Storage.Get(DepositKey(chainId, nonce));
        return raw == null ? null : (byte[])raw;
    }

    public static void FinalizeWithdrawal(
        uint chainId,
        UInt256 withdrawalLeafHash,
        UInt160 emittingContract,
        UInt160 l2Sender,
        UInt160 l2Asset,
        ulong withdrawalNonce,
        UInt160 asset,
        UInt160 recipient,
        BigInteger amount)
    {
        ValidateWithdrawalArgs(chainId, asset, recipient, amount);
        ExecutionEngine.Assert(!IsChainPaused(chainId), "network or chain paused");
        ValidateWithdrawalLeafBinding(
            chainId, withdrawalLeafHash, emittingContract, l2Sender,
            l2Asset, withdrawalNonce, asset, recipient, amount);
        var consumedKey = WithdrawalKey(chainId, withdrawalLeafHash);
        ExecutionEngine.Assert(Storage.Get(consumedKey) == null, "withdrawal already consumed");

        var sm = GetSettlementManager();
        var verified = (bool)Contract.Call(
            sm, "verifyWithdrawalLeaf",
            CallFlags.ReadOnly,
            chainId, withdrawalLeafHash);
        ExecutionEngine.Assert(verified, "withdrawal leaf not in finalized batch");

        ConsumeAndPayout(consumedKey, chainId, asset, recipient, amount);
    }

    public static void FinalizeWithdrawalAt(
        uint chainId,
        ulong batchNumber,
        UInt256 withdrawalLeafHash,
        UInt160 emittingContract,
        UInt160 l2Sender,
        UInt160 l2Asset,
        ulong withdrawalNonce,
        UInt160 asset,
        UInt160 recipient,
        BigInteger amount)
    {
        ValidateWithdrawalArgs(chainId, asset, recipient, amount);
        ExecutionEngine.Assert(!IsChainPaused(chainId), "network or chain paused");
        ValidateWithdrawalLeafBinding(
            chainId, withdrawalLeafHash, emittingContract, l2Sender,
            l2Asset, withdrawalNonce, asset, recipient, amount);
        var consumedKey = WithdrawalKey(chainId, withdrawalLeafHash);
        ExecutionEngine.Assert(Storage.Get(consumedKey) == null, "withdrawal already consumed");

        var sm = GetSettlementManager();
        var verified = (bool)Contract.Call(
            sm, "verifyWithdrawalLeafAt",
            CallFlags.ReadOnly,
            chainId, batchNumber, withdrawalLeafHash);
        ExecutionEngine.Assert(verified, "withdrawal leaf not in named finalized batch");

        ConsumeAndPayout(consumedKey, chainId, asset, recipient, amount);
    }

    public static void FinalizeWithdrawalWithProof(
        uint chainId,
        ulong batchNumber,
        UInt256 withdrawalLeafHash,
        byte[][] siblings,
        ulong leafIndex,
        UInt160 emittingContract,
        UInt160 l2Sender,
        UInt160 l2Asset,
        ulong withdrawalNonce,
        UInt160 asset,
        UInt160 recipient,
        BigInteger amount)
    {
        ValidateWithdrawalArgs(chainId, asset, recipient, amount);
        ExecutionEngine.Assert(!IsChainPaused(chainId), "network or chain paused");
        ValidateWithdrawalLeafBinding(
            chainId, withdrawalLeafHash, emittingContract, l2Sender,
            l2Asset, withdrawalNonce, asset, recipient, amount);
        var consumedKey = WithdrawalKey(chainId, withdrawalLeafHash);
        ExecutionEngine.Assert(Storage.Get(consumedKey) == null, "withdrawal already consumed");

        var sm = GetSettlementManager();
        var verified = (bool)Contract.Call(
            sm, "verifyWithdrawalLeafWithProof",
            CallFlags.ReadOnly,
            chainId, batchNumber, withdrawalLeafHash, siblings, leafIndex);
        ExecutionEngine.Assert(verified, "withdrawal leaf not in batch's Merkle root (proof failed)");

        ConsumeAndPayout(consumedKey, chainId, asset, recipient, amount);
    }

    public static void EmergencyFinalizeWithdrawalWithProof(
        uint chainId,
        ulong batchNumber,
        UInt256 withdrawalLeafHash,
        byte[][] siblings,
        ulong leafIndex,
        UInt160 emittingContract,
        UInt160 l2Sender,
        UInt160 l2Asset,
        ulong withdrawalNonce,
        UInt160 asset,
        UInt160 recipient,
        BigInteger amount)
    {
        ExecutionEngine.Assert(IsChainPaused(chainId), "network or chain must be paused for emergency finalize");
        ValidateWithdrawalArgs(chainId, asset, recipient, amount);
        ValidateWithdrawalLeafBinding(
            chainId, withdrawalLeafHash, emittingContract, l2Sender,
            l2Asset, withdrawalNonce, asset, recipient, amount);
        var consumedKey = WithdrawalKey(chainId, withdrawalLeafHash);
        ExecutionEngine.Assert(Storage.Get(consumedKey) == null, "withdrawal already consumed");

        var sm = GetSettlementManager();
        var verified = (bool)Contract.Call(
            sm, "verifyEmergencyWithdrawalLeafWithProof",
            CallFlags.ReadOnly,
            chainId, batchNumber, withdrawalLeafHash, siblings, leafIndex);
        ExecutionEngine.Assert(verified, "emergency withdrawal verification failed");

        ConsumeAndPayout(consumedKey, chainId, asset, recipient, amount);
    }

    [Safe]
    public static BigInteger GetLockedBalance(uint chainId, UInt160 asset)
    {
        var raw = Storage.Get(LockedBalanceKey(chainId, asset));
        return raw == null ? 0 : (BigInteger)raw;
    }

    public static void MigrateLockedBalance(uint chainId, UInt160 asset, BigInteger amount)
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsLockedBalanceMigrationSealed(), "locked-balance migration sealed");
        ExecutionEngine.Assert(chainId > 0, "chainId 0 is reserved for L1");
        ExecutionEngine.Assert(asset.IsValid && !asset.IsZero, "invalid asset");
        ExecutionEngine.Assert(amount >= 0, "migration amount cannot be negative");

        Storage.Put(LockedBalanceKey(chainId, asset), amount);
        OnLockedBalanceMigrated(chainId, asset, amount);
    }

    public static void SealLockedBalanceMigration()
    {
        ExecutionEngine.Assert(Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(!IsLockedBalanceMigrationSealed(), "locked-balance migration already sealed");
        Storage.Put(new byte[] { KeyLockedBalanceMigrationSealed }, new byte[] { 1 });
        OnLockedBalanceMigrationSealed();
    }

    [Safe]
    public static bool IsLockedBalanceMigrationSealed()
    {
        var raw = Storage.Get(new byte[] { KeyLockedBalanceMigrationSealed });
        return raw != null && ((byte[])raw)[0] == 1;
    }

    #endregion

    #region Cross-Chain Messaging (former MessageRouter)

    public static ulong SendMessage(uint targetChainId, UInt160 targetContract, byte[] messagePayload)
    {
        ExecutionEngine.Assert(targetChainId > 0, "targetChainId 0 is reserved for L1");
        ExecutionEngine.Assert(!IsChainPaused(targetChainId), "network or chain paused");
        AssertTargetChainActive(targetChainId);
        ExecutionEngine.Assert(targetContract.IsValid && !targetContract.IsZero, "invalid target contract");
        ExecutionEngine.Assert(messagePayload is not null, "message payload required");
        var msgPayload = messagePayload!;
        ExecutionEngine.Assert(msgPayload.Length <= MaxL1ToL2MessagePayloadSize,
            "message payload exceeds 65474 bytes");

        var sender = Runtime.Transaction.Sender;
        ExecutionEngine.Assert(sender.IsValid && !sender.IsZero, "invalid sender");
        ExecutionEngine.Assert(Runtime.CheckWitness(sender), "sender witness required");

        var nonce = NextL1ToL2Nonce(targetChainId);
        var key = L1ToL2MsgKey(targetChainId, nonce);
        Storage.Put(key, EncodeL1ToL2Message(targetChainId, targetContract, sender, nonce, msgPayload));
        OnL1ToL2Enqueued(targetChainId, nonce, sender, targetContract);
        return nonce;
    }

    [Safe]
    public static ulong GetL1ToL2Nonce(uint targetChainId)
    {
        var raw = Storage.Get(L1ToL2NonceKey(targetChainId));
        return raw == null ? 0 : (ulong)(BigInteger)raw;
    }

    [Safe]
    public static byte[]? GetL1ToL2Message(uint targetChainId, ulong nonce)
    {
        var raw = Storage.Get(L1ToL2MsgKey(targetChainId, nonce));
        return raw == null ? null : (byte[])raw;
    }

    /// <summary>
    /// Finalize one canonical generic L2→L1 call against RollupHub's finalized commitment.
    /// </summary>
    public static void FinalizeL2ToL1Message(
        uint chainId,
        ulong batchNumber,
        byte[] encodedMessage,
        byte[][] siblings,
        ulong leafIndex)
    {
        ExecutionEngine.Assert(chainId > 0, "chainId 0 is reserved for L1");
        ExecutionEngine.Assert(!IsChainPaused(chainId), "network or chain paused");
        ExecutionEngine.Assert(encodedMessage != null, "encoded message required");
        var message = encodedMessage!;
        ExecutionEngine.Assert(message.Length >= MessageHeaderSize, "message buffer is truncated");

        var sourceChainId = ReadUInt32(message, 0);
        var targetChainId = ReadUInt32(message, 4);
        var nonce = ReadUInt64(message, 8);
        var sender = ReadUInt160(message, 16);
        var receiver = ReadUInt160(message, 36);
        var messageType = message[56];
        var payloadLength = ReadUInt32(message, 57);
        ExecutionEngine.Assert(sourceChainId == chainId, "message source chain mismatch");
        ExecutionEngine.Assert(targetChainId == 0, "message target must be L1");
        ExecutionEngine.Assert(sender.IsValid && !sender.IsZero, "invalid message sender");
        ExecutionEngine.Assert(messageType == MessageTypeCall, "message type must be Call");
        ExecutionEngine.Assert(receiver.IsValid && !receiver.IsZero, "invalid message receiver");
        ExecutionEngine.Assert(payloadLength <= MaxL2ToL1MessagePayloadSize,
            "message payload exceeds canonical limit");
        ExecutionEngine.Assert(payloadLength == (uint)(message.Length - MessageHeaderSize),
            "message payload length mismatch");
        var payload = message[MessageHeaderSize..];

        var firstHash = CryptoLib.Sha256((ByteString)message);
        var messageHash = (UInt256)CryptoLib.Sha256(firstHash);
        var consumedKey = ConsumedMsgKey(messageHash);
        ExecutionEngine.Assert(Storage.Get(consumedKey) == null, "message already consumed");

        var settlementManager = GetSettlementManager();
        ExecutionEngine.Assert(settlementManager.IsValid && !settlementManager.IsZero,
            "settlement manager not configured");
        var verified = (bool)Contract.Call(
            settlementManager,
            "verifyL2ToL1MessageWithProof",
            CallFlags.ReadOnly,
            chainId, batchNumber, messageHash, siblings, leafIndex);
        ExecutionEngine.Assert(verified, "message not in finalized batch's Merkle root");

        Storage.Put(consumedKey, new byte[] { 1 });
        Contract.Call(
            receiver,
            "onCrossChainMessage",
            CallFlags.All,
            sourceChainId, nonce, sender, messageType, payload);
        OnL2ToL1Consumed(chainId, messageHash);
    }

    private static void ConsumeAndPayout(
        byte[] consumedKey,
        uint chainId,
        UInt160 asset,
        UInt160 recipient,
        BigInteger amount)
    {
        DebitLockedBalance(chainId, asset, amount);
        Storage.Put(consumedKey, new byte[] { 1 });

        var transferred = (bool)Contract.Call(
            asset, "transfer",
            CallFlags.All,
            Runtime.ExecutingScriptHash, recipient, amount, null!);
        ExecutionEngine.Assert(transferred, "asset payout failed");
        OnWithdrawalFinalized(chainId, asset, recipient, amount);
    }

    private static void CreditLockedBalance(uint chainId, UInt160 asset, BigInteger amount)
    {
        var key = LockedBalanceKey(chainId, asset);
        var current = Storage.Get(key);
        var currentBal = current == null ? 0 : (BigInteger)current;
        Storage.Put(key, currentBal + amount);
    }

    private static void DebitLockedBalance(uint chainId, UInt160 asset, BigInteger amount)
    {
        var key = LockedBalanceKey(chainId, asset);
        var current = Storage.Get(key);
        ExecutionEngine.Assert(current != null, "no locked balance recorded for chain and asset");
        var currentBal = (BigInteger)current!;
        ExecutionEngine.Assert(currentBal >= amount, "withdrawal exceeds chain's escrowed balance");
        Storage.Put(key, currentBal - amount);
    }

    public static void PublishMessageRoots(uint chainId, ulong batchNumber, UInt256 l2ToL1Root, UInt256 l2ToL2Root)
    {
        ExecutionEngine.Assert(chainId > 0 && batchNumber > 0, "invalid chain or batch");
        var sm = GetSettlementManager();
        ExecutionEngine.Assert(Runtime.CallingScriptHash == sm || Runtime.CheckWitness(GetOwner()), "not authorized");
        ExecutionEngine.Assert(Storage.Get(L2ToL1RootKey(chainId, batchNumber)) == null, "message roots already published");
        Storage.Put(L2ToL1RootKey(chainId, batchNumber), (byte[])l2ToL1Root);
        Storage.Put(L2ToL2RootKey(chainId, batchNumber), (byte[])l2ToL2Root);
        OnMessageRootsPublished(chainId, batchNumber, l2ToL1Root, l2ToL2Root);
    }

    [Safe]
    public static UInt256 GetL2ToL1MessageRoot(uint chainId, ulong batchNumber)
    {
        var raw = Storage.Get(L2ToL1RootKey(chainId, batchNumber));
        return raw == null ? UInt256.Zero : (UInt256)raw;
    }

    [Safe]
    public static UInt256 GetL2ToL2MessageRoot(uint chainId, ulong batchNumber)
    {
        var raw = Storage.Get(L2ToL2RootKey(chainId, batchNumber));
        return raw == null ? UInt256.Zero : (UInt256)raw;
    }

    [Safe]
    public static bool IsL2ToL1MessageConsumed(UInt256 messageHash)
    {
        return Storage.Get(ConsumedMsgKey(messageHash)) != null;
    }

    #endregion
}
