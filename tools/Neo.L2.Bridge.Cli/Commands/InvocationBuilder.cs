using System;
using System.Collections.Generic;
using System.Numerics;
using Neo;
using Neo.Extensions.VM;
using Neo.L2;
using Neo.L2.State;
using Neo.SmartContract;
using Neo.VM;

namespace Neo.L2.Bridge.Cli.Commands;

/// <summary>
/// Builds unsigned NeoVM scripts for SharedBridge. A wallet can use these bytes as
/// the transaction script. The invokescript RPC takes their Base64 representation.
/// </summary>
internal static class InvocationBuilder
{
    /// <summary>
    /// Build the canonical invocation script for <c>SharedBridge.Deposit(asset, amount, targetChainId, l2Recipient)</c>.
    /// </summary>
    public static byte[] BuildDeposit(
        UInt160 bridge,
        UInt160 asset,
        BigInteger amount,
        uint targetChainId,
        UInt160 l2Recipient)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(l2Recipient);
        if (bridge.Equals(UInt160.Zero)) throw new ArgumentException("bridge must be non-zero", nameof(bridge));
        if (asset.Equals(UInt160.Zero)) throw new ArgumentException("asset must be non-zero", nameof(asset));
        if (l2Recipient.Equals(UInt160.Zero)) throw new ArgumentException("l2Recipient must be non-zero", nameof(l2Recipient));
        if (amount <= 0) throw new ArgumentException("amount must be positive", nameof(amount));
        if (amount > AssetAmount.MaxL1Deposit)
            throw new ArgumentOutOfRangeException(nameof(amount), $"No supported asset mapping can mint a deposit above {AssetAmount.MaxL1Deposit} L1 units.");
        if (targetChainId == 0) throw new ArgumentException("targetChainId must be non-zero (0 is reserved for L1)", nameof(targetChainId));

        using var sb = new ScriptBuilder();
        sb.EmitDynamicCall(bridge, "deposit",
            CallFlags.All,
            new object[] { asset, amount, targetChainId, l2Recipient });
        return sb.ToArray();
    }

    internal static UInt256 ValidateWithdrawal(UInt160 bridge, ulong batchNumber, WithdrawalRequest request)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(request.EmittingContract);
        ArgumentNullException.ThrowIfNull(request.L2Sender);
        ArgumentNullException.ThrowIfNull(request.L2Asset);
        ArgumentNullException.ThrowIfNull(request.L1Asset);
        ArgumentNullException.ThrowIfNull(request.L1Recipient);
        if (bridge.Equals(UInt160.Zero)) throw new ArgumentException("bridge must be non-zero", nameof(bridge));
        if (request.EmittingContract.Equals(UInt160.Zero)) throw new ArgumentException("emittingContract must be non-zero", nameof(request.EmittingContract));
        if (request.L2Sender.Equals(UInt160.Zero)) throw new ArgumentException("l2Sender must be non-zero", nameof(request.L2Sender));
        if (request.L2Asset.Equals(UInt160.Zero)) throw new ArgumentException("l2Asset must be non-zero", nameof(request.L2Asset));
        if (request.L1Asset.Equals(UInt160.Zero)) throw new ArgumentException("asset must be non-zero", nameof(request.L1Asset));
        if (request.L1Recipient.Equals(UInt160.Zero)) throw new ArgumentException("recipient must be non-zero", nameof(request.L1Recipient));
        if (request.ChainId == 0) throw new ArgumentException("chainId 0 is reserved for L1", nameof(request.ChainId));
        if (batchNumber == 0) throw new ArgumentException("batchNumber must be >= 1", nameof(batchNumber));
        if (request.Amount <= 0) throw new ArgumentException("amount must be positive", nameof(request.Amount));
        if (request.Amount.GetBitLength() > 255)
            throw new ArgumentException("amount exceeds the positive NeoVM integer range", nameof(request.Amount));
        return MessageHasher.HashWithdrawal(request);
    }

    /// <summary>
    /// Build the canonical invocation script for
    /// <c>SharedBridge.FinalizeWithdrawalWithProof(chainId, batchNumber, withdrawalLeafHash, siblings, leafIndex, emittingContract, l2Sender, l2Asset, withdrawalNonce, asset, recipient, amount)</c>.
    /// </summary>
    public static byte[] BuildFinalizeWithdrawalWithProof(
        UInt160 bridge,
        uint chainId,
        ulong batchNumber,
        UInt256 withdrawalLeafHash,
        IReadOnlyList<UInt256> siblings,
        ulong leafIndex,
        UInt160 emittingContract,
        UInt160 l2Sender,
        UInt160 l2Asset,
        ulong withdrawalNonce,
        UInt160 asset,
        UInt160 recipient,
        BigInteger amount)
    {
        ArgumentNullException.ThrowIfNull(withdrawalLeafHash);
        ArgumentNullException.ThrowIfNull(siblings);
        if (leafIndex > int.MaxValue || !MerkleProof.IsValidPath((int)leafIndex, leafIndex, siblings.Count))
            throw new ArgumentException("leafIndex must fit the canonical proof depth.", nameof(leafIndex));
        var request = new WithdrawalRequest
        {
            ChainId = chainId,
            EmittingContract = emittingContract,
            L2Sender = l2Sender,
            L1Recipient = recipient,
            L2Asset = l2Asset,
            L1Asset = asset,
            Amount = amount,
            Nonce = withdrawalNonce,
        };
        var expectedLeaf = ValidateWithdrawal(bridge, batchNumber, request);
        if (!expectedLeaf.Equals(withdrawalLeafHash))
            throw new ArgumentException("withdrawal leaf hash does not match the supplied withdrawal preimage", nameof(withdrawalLeafHash));

        // The contract's `byte[][] siblings` parameter requires an array-of-byte-arrays
        // pushed via the ContractParameter wrapper (Neo's EmitPush(object) doesn't have a
        // built-in case for jagged byte[][]). Wrap each 32-byte sibling as a ByteArray
        // ContractParameter, then wrap the whole list as an Array parameter — the
        // EmitPush switch's Array case PACKs them with the right cardinality.
        var siblingParams = new List<ContractParameter>(siblings.Count);
        foreach (var s in siblings)
        {
            ArgumentNullException.ThrowIfNull(s);
            siblingParams.Add(new ContractParameter(ContractParameterType.ByteArray)
            {
                Value = s.GetSpan().ToArray(),
            });
        }
        var siblingsArrayParam = new ContractParameter(ContractParameterType.Array)
        {
            Value = siblingParams,
        };

        using var sb = new ScriptBuilder();
        sb.EmitDynamicCall(bridge, "finalizeWithdrawalWithProof",
            CallFlags.All,
            new object[]
            {
                chainId,
                batchNumber,
                withdrawalLeafHash,
                siblingsArrayParam,
                leafIndex,
                emittingContract,
                l2Sender,
                l2Asset,
                withdrawalNonce,
                asset,
                recipient,
                amount,
            });
        return sb.ToArray();
    }
}
