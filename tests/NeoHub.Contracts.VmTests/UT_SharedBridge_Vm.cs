using System.Buffers.Binary;
using System.ComponentModel;
using System.Numerics;
using System.Security.Cryptography;
using Moq;
using Neo;
using Neo.L2.TestInfra;
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.Exceptions;

namespace NeoHub.Contracts.VmTests;

/// <summary>Minimal NEP-17 surface so the bridge's asset transfers can be mocked.</summary>
public abstract class MockNep17(SmartContractInitialize initialize) : SmartContract(initialize)
{
    [DisplayName("transfer")]
    public abstract bool? Transfer(UInt160? from, UInt160? to, BigInteger? amount, object? data);
}

/// <summary>Generic L1 receiver used to observe the real cross-contract callback.</summary>
public abstract class MockL1MessageReceiver(SmartContractInitialize initialize) : SmartContract(initialize)
{
    [DisplayName("onCrossChainMessage")]
    public abstract void OnCrossChainMessage(
        BigInteger? sourceChainId, BigInteger? nonce, UInt160? sender, BigInteger? messageType, byte[]? payload);
}

/// <summary>
/// VM-level tests for NeoHub.SharedBridge — the canonical asset escrow. The bridge is deployed
/// against a <em>real</em> RollupHub (only the verifier stub and NEP-17 asset are mocked), so the
/// withdrawal path executes the deployed Merkle fold on hand-rolled real proofs. Local
/// <c>RegisterMapping</c> replaces the removed TokenRegistry external hop. These tests pin two
/// guarantees: the C1 per-chain escrow accounting — a chain's withdrawals can never exceed its own
/// deposits — and the V5 position binding: a valid proof presented at a relabelled leaf index must
/// not pay out.
/// </summary>
[TestClass]
public class UT_SharedBridge_Vm
{
    private static readonly UInt160 AssetHash = UInt160.Parse("0x" + new string('a', 40));
    private static readonly UInt160 L2Asset = UInt160.Parse("0x" + new string('b', 40));
    private static readonly UInt160 VerifierHash = UInt160.Parse("0x" + new string('5', 40));
    private static readonly UInt160 ReceiverHash = UInt160.Parse("0x" + new string('6', 40));
    private static readonly UInt160 MessageSender = UInt160.Parse("0x" + new string('7', 40));
    private const uint ChainA = 1001;
    private const uint ChainB = 2002;

    // Commitment header offsets — the same layout UT_CanonicalEncodingParity_Vm pins against the
    // golden vectors; rebuilt here so these tests can settle their own per-chain batches.
    private const int OffChainId = 0, OffBatch = 4, OffFirstBlock = 12, OffLastBlock = 20;
    private const int OffPreState = 28, OffPostState = 60, OffTxRoot = 92, OffReceiptRoot = 124;
    private const int OffWithdrawal = 156, OffL2ToL1 = 188, OffL2ToL2 = 220, OffDaCommitment = 252;
    private const int OffPublicInputHash = 284, OffProofType = 316;
    private const int CommitmentSize = 321;

    private static byte[] Hash256(byte[] x) => SHA256.HashData(SHA256.HashData(x));

    /// <summary>
    /// Mirror SharedBridge.ComputeWithdrawalLeafHash:
    /// chainId(4 LE) ‖ emittingContract ‖ l2Sender ‖ l2Asset ‖ nonce(8 LE) ‖ l1Asset ‖ l1Recipient ‖
    /// amountLen(4 LE) ‖ amount(minimal unsigned LE), then double-SHA256.
    /// </summary>
    private static byte[] LeafBytes(uint chainId, UInt160 emitting, UInt160 l2Sender, UInt160 recipient,
        UInt160 l2Asset, BigInteger amount, ulong nonce)
    {
        var amt = amount.ToByteArray(isUnsigned: true, isBigEndian: false);
        var buf = new byte[4 + 20 + 20 + 20 + 8 + 20 + 20 + 4 + amt.Length];
        var pos = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(pos, 4), chainId); pos += 4;
        emitting.GetSpan().CopyTo(buf.AsSpan(pos, 20)); pos += 20;
        l2Sender.GetSpan().CopyTo(buf.AsSpan(pos, 20)); pos += 20;
        l2Asset.GetSpan().CopyTo(buf.AsSpan(pos, 20)); pos += 20;
        BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(pos, 8), nonce); pos += 8;
        AssetHash.GetSpan().CopyTo(buf.AsSpan(pos, 20)); pos += 20;
        recipient.GetSpan().CopyTo(buf.AsSpan(pos, 20)); pos += 20;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(pos, 4), (uint)amt.Length); pos += 4;
        amt.CopyTo(buf.AsSpan(pos, amt.Length)); pos += amt.Length;
        Assert.AreEqual(buf.Length, pos);
        return Hash256(buf);
    }

    /// <summary>
    /// 50-byte asset mapping: l1Asset ‖ chainId ‖ l2Asset ‖ assetType ‖ mintBurn ‖ lockMint ‖
    /// l1Decimals ‖ l2Decimals ‖ active.
    /// </summary>
    private static byte[] BuildMapping(UInt160 l1Asset, uint chainId, UInt160 l2Asset)
    {
        var m = new byte[50];
        l1Asset.GetSpan().CopyTo(m.AsSpan(0, 20));
        BinaryPrimitives.WriteUInt32LittleEndian(m.AsSpan(20, 4), chainId);
        l2Asset.GetSpan().CopyTo(m.AsSpan(24, 20));
        m[44] = 2; // NEP-17
        m[45] = 0;
        m[46] = 0;
        m[47] = 8;
        m[48] = 8;
        m[49] = 1; // active
        return m;
    }

    private sealed record BridgeStack(
        TestEngine Engine,
        NeoHubSharedBridge Bridge,
        NeoHubRollupHub Hub,
        MockL1MessageReceiver Receiver);

    /// <summary>
    /// Real RollupHub + real SharedBridge in one engine; only the verifier stub, NEP-17 asset,
    /// and generic message receiver are mocks. SettlementManager storage is bound to RollupHub.
    /// </summary>
    private static void SetupMockNep17(
        TestEngine engine,
        UInt160 assetHash,
        Func<NeoHubSharedBridge> getBridge,
        bool invokeCallback = true,
        Action? onTransfer = null)
    {
        engine.FromHash<MockNep17>(assetHash, m =>
            m.Setup(c => c.Transfer(It.IsAny<UInt160?>(), It.IsAny<UInt160?>(), It.IsAny<BigInteger?>(), It.IsAny<object?>()))
                .Returns((UInt160? from, UInt160? to, BigInteger? amount, object? _) =>
                {
                    onTransfer?.Invoke();
                    var boundBridge = getBridge();
                    if (to == boundBridge.Hash && invokeCallback)
                    {
                        var previousCallingScriptHash = engine.OnGetCallingScriptHash;
                        engine.OnGetCallingScriptHash = (executing, calling) =>
                            executing == boundBridge.Hash
                                ? assetHash
                                : previousCallingScriptHash?.Invoke(executing, calling) ?? calling;
                        try
                        {
                            boundBridge.OnNEP17Payment(from, amount ?? BigInteger.Zero, null);
                        }
                        finally
                        {
                            engine.OnGetCallingScriptHash = previousCallingScriptHash;
                        }
                    }
                    return true;
                }),
            checkExistence: false);
    }

    private static BridgeStack Deploy(bool receiverFaults = false)
    {
        var engine = new TestEngine(true);
        engine.Fee = 100_000_000_000L;
        var owner = engine.Sender;

        engine.FromHash<StubVerifier>(VerifierHash, mock =>
            mock.Setup(v => v.VerifyProof(It.IsAny<byte[]>())).Returns(true),
            checkExistence: false);
        var hub = engine.Deploy<NeoHubRollupHub>(NeoHubRollupHub.Nef, NeoHubRollupHub.Manifest,
            new object[] { owner, VerifierHash });

        NeoHubSharedBridge? bridge = null;
        SetupMockNep17(engine, AssetHash, () => bridge!);
        var receiver = engine.FromHash<MockL1MessageReceiver>(ReceiverHash, mock =>
        {
            var callback = mock.Setup(r => r.OnCrossChainMessage(
                It.IsAny<BigInteger?>(), It.IsAny<BigInteger?>(), It.IsAny<UInt160?>(),
                It.IsAny<BigInteger?>(), It.IsAny<byte[]?>()));
            if (receiverFaults) callback.Throws(new InvalidOperationException("receiver rejected"));
        }, checkExistence: false);

        bridge = engine.Deploy<NeoHubSharedBridge>(
            NeoHubSharedBridge.Nef, NeoHubSharedBridge.Manifest,
            new object[] { owner, hub.Hash });
        Assert.AreEqual(hub.Hash, bridge.SettlementManager);

        hub.RegisterChain(ChainA, ConfigForChain(ChainA), new UInt256(CanonicalEncodingVectors.Fill(0x10)));
        hub.RegisterChain(ChainB, ConfigForChain(ChainB), new UInt256(CanonicalEncodingVectors.Fill(0x10)));

        // Local mapping replaces TokenRegistry; register both chains used by these tests.
        bridge.RegisterMapping(BuildMapping(AssetHash, ChainA, L2Asset));
        bridge.RegisterMapping(BuildMapping(AssetHash, ChainB, L2Asset));

        return new BridgeStack(engine, bridge, hub, receiver);
    }

    private static byte[] ConfigForChain(uint chainId)
    {
        var config = CanonicalEncodingVectors.ChainConfig();
        BinaryPrimitives.WriteUInt32LittleEndian(config.AsSpan(0, 4), chainId);
        return config;
    }

    /// <summary>
    /// Build the 321-byte commitment header for batch 1 of <paramref name="chainId"/> whose
    /// withdrawalRoot is <paramref name="withdrawalRoot"/>, recomputing publicInputHash over the
    /// 352-byte preimage exactly as <c>ComputePublicInputHash</c> reads it: header bytes 0..27, the
    /// seven roots the header carries, then the two SubmitBatch arguments and the header's
    /// daCommitment, then forcedInclusionCount (u32 LE, 0 for this fixture).
    /// </summary>
    private static byte[] BuildCommitmentHeader(
        uint chainId, byte[] withdrawalRoot, byte[]? l2ToL1Root = null)
    {
        var c = new byte[CommitmentSize];
        BinaryPrimitives.WriteUInt32LittleEndian(c.AsSpan(OffChainId, 4), chainId);
        BinaryPrimitives.WriteUInt64LittleEndian(c.AsSpan(OffBatch, 8), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(c.AsSpan(OffFirstBlock, 8), 2);
        BinaryPrimitives.WriteUInt64LittleEndian(c.AsSpan(OffLastBlock, 8), 3);
        CanonicalEncodingVectors.Fill(0x10).CopyTo(c.AsSpan(OffPreState, 32));
        CanonicalEncodingVectors.Fill(0xA1).CopyTo(c.AsSpan(OffPostState, 32));
        CanonicalEncodingVectors.Fill(0x03).CopyTo(c.AsSpan(OffTxRoot, 32));
        CanonicalEncodingVectors.Fill(0x04).CopyTo(c.AsSpan(OffReceiptRoot, 32));
        withdrawalRoot.CopyTo(c.AsSpan(OffWithdrawal, 32));
        (l2ToL1Root ?? CanonicalEncodingVectors.Fill(0x06)).CopyTo(c.AsSpan(OffL2ToL1, 32));
        CanonicalEncodingVectors.Fill(0x07).CopyTo(c.AsSpan(OffL2ToL2, 32));
        CanonicalEncodingVectors.Fill(0x09).CopyTo(c.AsSpan(OffDaCommitment, 32));

        var p = new byte[352];
        c.AsSpan(0, 28).CopyTo(p);
        var pos = 28;
        int[] rootOffsets = [OffPreState, OffPostState, OffTxRoot, OffReceiptRoot, OffWithdrawal, OffL2ToL1, OffL2ToL2];
        foreach (var off in rootOffsets)
        {
            c.AsSpan(off, 32).CopyTo(p.AsSpan(pos, 32));
            pos += 32;
        }
        CanonicalEncodingVectors.Fill(0xB1).CopyTo(p.AsSpan(pos, 32)); pos += 32; // l1MessageHash
        c.AsSpan(OffDaCommitment, 32).CopyTo(p.AsSpan(pos, 32)); pos += 32;
        CanonicalEncodingVectors.Fill(0xC2).CopyTo(p.AsSpan(pos, 32)); pos += 32; // blockContextHash
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(pos, 4), 0); pos += 4; // forcedInclusionCount
        Assert.AreEqual(352, pos, "public-inputs builder wrote the wrong number of bytes");
        Hash256(p).CopyTo(c.AsSpan(OffPublicInputHash, 32));

        c[OffProofType] = CanonicalEncodingVectors.ProofType;
        BinaryPrimitives.WriteUInt32LittleEndian(c.AsSpan(OffProofType + 1, 4), 0); // proof length = 0
        return c;
    }

    private static byte[][] SortLeaves(byte[][] leaves)
    {
        var sorted = (byte[][])leaves.Clone();
        Array.Sort(sorted, static (a, b) =>
        {
            for (var i = 0; i < 32; i++)
                if (a[i] != b[i]) return a[i].CompareTo(b[i]);
            return 0;
        });
        return sorted;
    }

    /// <summary>
    /// Merkle root over the 32-byte leaf hashes, <c>Hash256(left ‖ right)</c> with the trailing odd
    /// leaf paired with itself at every level — the convention the on-chain fold encodes.
    /// </summary>
    private static byte[] TreeRoot(byte[][] leaves)
    {
        var level = new List<byte[]>(SortLeaves(leaves));
        while (level.Count > 1)
        {
            if (level.Count % 2 == 1) level.Add(level[^1]);
            var next = new List<byte[]>();
            for (var i = 0; i < level.Count; i += 2)
                next.Add(Hash256(level[i].Concat(level[i + 1]).ToArray()));
            level = next;
        }
        return level[0];
    }

    /// <summary>Sibling hashes for <paramref name="leafIndex"/>, leaf level first, mirroring the
    /// on-chain fold's index-bit left/right convention.</summary>
    private static List<object> ProofSiblings(byte[][] leaves, int leafIndex)
    {
        var level = new List<byte[]>(SortLeaves(leaves));
        var idx = leafIndex;
        var siblings = new List<object>();
        while (level.Count > 1)
        {
            if (level.Count % 2 == 1) level.Add(level[^1]);
            siblings.Add(level[idx ^ 1]);
            var next = new List<byte[]>();
            for (var i = 0; i < level.Count; i += 2)
                next.Add(Hash256(level[i].Concat(level[i + 1]).ToArray()));
            level = next;
            idx >>= 1;
        }
        return siblings;
    }

    private static int IndexOf(byte[][] sorted, byte[] leaf)
    {
        for (var i = 0; i < sorted.Length; i++)
            if (sorted[i].AsSpan().SequenceEqual(leaf)) return i;
        throw new InvalidOperationException("leaf not found in sorted order");
    }

    /// <summary>Register <paramref name="chainId"/>, settle batch 1 carrying the tree of
    /// <paramref name="leaves"/> as its withdrawalRoot, and finalize it.</summary>
    private static void SettleWithdrawalBatch(BridgeStack stack, uint chainId, byte[][] leaves)
    {
        if (!stack.Hub.IsActive(chainId)!.Value)
            stack.Hub.RegisterChain(chainId, ConfigForChain(chainId), new UInt256(CanonicalEncodingVectors.Fill(0x10)));
        stack.Hub.SubmitBatch(
            BuildCommitmentHeader(chainId, TreeRoot(leaves)),
            CanonicalEncodingVectors.Fill(0xB1),
            CanonicalEncodingVectors.Fill(0xC2),
            0u);
        stack.Hub.FinalizeBatch(chainId, 1);
    }

    private static byte[] MessageBytes(
        uint sourceChainId,
        uint targetChainId,
        ulong nonce,
        UInt160 receiver,
        byte[] payload,
        byte messageType = 2)
    {
        var encoded = new byte[61 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(encoded.AsSpan(0, 4), sourceChainId);
        BinaryPrimitives.WriteUInt32LittleEndian(encoded.AsSpan(4, 4), targetChainId);
        BinaryPrimitives.WriteUInt64LittleEndian(encoded.AsSpan(8, 8), nonce);
        MessageSender.GetSpan().CopyTo(encoded.AsSpan(16, 20));
        receiver.GetSpan().CopyTo(encoded.AsSpan(36, 20));
        encoded[56] = messageType;
        BinaryPrimitives.WriteUInt32LittleEndian(encoded.AsSpan(57, 4), (uint)payload.Length);
        payload.CopyTo(encoded.AsSpan(61));
        return encoded;
    }

    private static byte[][] SettleMessageBatch(
        BridgeStack stack, uint chainId, byte[][] messages, bool finalize = true)
    {
        var leaves = messages.Select(Hash256).ToArray();
        if (!stack.Hub.IsActive(chainId)!.Value)
            stack.Hub.RegisterChain(chainId, ConfigForChain(chainId), new UInt256(CanonicalEncodingVectors.Fill(0x10)));
        stack.Hub.SubmitBatch(
            BuildCommitmentHeader(
                chainId, CanonicalEncodingVectors.Fill(0x05), TreeRoot(leaves)),
            CanonicalEncodingVectors.Fill(0xB1),
            CanonicalEncodingVectors.Fill(0xC2),
            0u);
        if (finalize) stack.Hub.FinalizeBatch(chainId, 1);
        return leaves;
    }

    [TestMethod]
    public void FinalizeL2ToL1Message_MultiLeafProof_CallsReceiverAndPreventsReplay()
    {
        var stack = Deploy();
        var payload = new byte[] { 0xCA, 0xFE, 0x42 };
        var messages = new[]
        {
            MessageBytes(ChainA, 0, 40, ReceiverHash, [0xA0]),
            MessageBytes(ChainA, 0, 41, ReceiverHash, payload),
            MessageBytes(ChainA, 0, 42, ReceiverHash, [0xA2]),
        };
        var leaves = SettleMessageBatch(stack, ChainA, messages);
        var messageHash = Hash256(messages[1]);
        var index = IndexOf(SortLeaves(leaves), messageHash);

        BigInteger? consumedChain = null;
        UInt256? consumedHash = null;
        stack.Bridge.OnL2ToL1Consumed += (chain, hash) =>
        {
            consumedChain = chain;
            consumedHash = hash;
        };
        // A conflicting cache entry must have no influence on authorization.
        stack.Bridge.PublishMessageRoots(
            ChainA, 1, new UInt256(CanonicalEncodingVectors.Fill(0xEE)), UInt256.Zero);

        Assert.IsTrue(stack.Hub.VerifyL2ToL1MessageWithProof(
            ChainA, 1, new UInt256(messageHash), ProofSiblings(leaves, index), index));
        stack.Bridge.FinalizeL2ToL1Message(
            ChainA, 1, messages[1], ProofSiblings(leaves, index), index);

        Assert.IsTrue(stack.Bridge.IsL2ToL1MessageConsumed(new UInt256(messageHash)));
        Assert.AreEqual((BigInteger)ChainA, consumedChain);
        Assert.AreEqual(new UInt256(messageHash), consumedHash);
        Mock.Get(stack.Receiver).Verify(r => r.OnCrossChainMessage(
            (BigInteger)ChainA,
            (BigInteger)41,
            MessageSender,
            (BigInteger)2,
            It.Is<byte[]?>(actual => actual != null && actual.SequenceEqual(payload))), Times.Once);

        Assert.ThrowsExactly<TestException>(() => stack.Bridge.FinalizeL2ToL1Message(
            ChainA, 1, messages[1], ProofSiblings(leaves, index), index));
        Mock.Get(stack.Receiver).Verify(r => r.OnCrossChainMessage(
            It.IsAny<BigInteger?>(), It.IsAny<BigInteger?>(), It.IsAny<UInt160?>(),
            It.IsAny<BigInteger?>(), It.IsAny<byte[]?>()), Times.Once);
    }

    [TestMethod]
    public void FinalizeL2ToL1Message_SingleLeafEmptyProof_Succeeds()
    {
        var stack = Deploy();
        var message = MessageBytes(ChainA, 0, 7, ReceiverHash, [0x01, 0x02]);
        var leaves = SettleMessageBatch(stack, ChainA, [message]);
        Assert.AreEqual(0, ProofSiblings(leaves, 0).Count);

        stack.Bridge.FinalizeL2ToL1Message(ChainA, 1, message, new List<object>(), 0);
        Assert.IsTrue(stack.Bridge.IsL2ToL1MessageConsumed(new UInt256(Hash256(message))));
        Mock.Get(stack.Receiver).Verify(r => r.OnCrossChainMessage(
            (BigInteger)ChainA, (BigInteger)7, MessageSender, (BigInteger)2,
            It.Is<byte[]?>(payload => payload != null && payload.SequenceEqual(new byte[] { 0x01, 0x02 }))),
            Times.Once);
    }

    [TestMethod]
    public void FinalizeL2ToL1Message_InvalidProofOrUnfinalizedBatch_FailsWithoutCallback()
    {
        var stack = Deploy();
        var messages = new[]
        {
            MessageBytes(ChainA, 0, 1, ReceiverHash, [0x11]),
            MessageBytes(ChainA, 0, 2, ReceiverHash, [0x22]),
        };
        var leaves = SettleMessageBatch(stack, ChainA, messages);
        var hash = Hash256(messages[0]);
        var index = IndexOf(SortLeaves(leaves), hash);
        var wrongProof = ProofSiblings(leaves, index);
        wrongProof[0] = CanonicalEncodingVectors.Fill(0xEE);

        Assert.ThrowsExactly<TestException>(() => stack.Bridge.FinalizeL2ToL1Message(
            ChainA, 1, messages[0], wrongProof, index));
        Assert.ThrowsExactly<TestException>(() => stack.Bridge.FinalizeL2ToL1Message(
            ChainA, 1, messages[0], ProofSiblings(leaves, index), (ulong)index + 2));
        Assert.IsFalse(stack.Bridge.IsL2ToL1MessageConsumed(new UInt256(hash)));
        Mock.Get(stack.Receiver).Verify(r => r.OnCrossChainMessage(
            It.IsAny<BigInteger?>(), It.IsAny<BigInteger?>(), It.IsAny<UInt160?>(),
            It.IsAny<BigInteger?>(), It.IsAny<byte[]?>()), Times.Never);

        var pending = Deploy();
        var pendingMessage = MessageBytes(ChainA, 0, 3, ReceiverHash, [0x33]);
        var pendingLeaves = SettleMessageBatch(pending, ChainA, [pendingMessage], finalize: false);
        // Publishing a root without finalizing its RollupHub commitment must not authorize a call.
        pending.Bridge.PublishMessageRoots(
            ChainA, 1, new UInt256(TreeRoot(pendingLeaves)), UInt256.Zero);
        Assert.ThrowsExactly<TestException>(() => pending.Bridge.FinalizeL2ToL1Message(
            ChainA, 1, pendingMessage, new List<object>(), 0));
        Assert.IsFalse(pending.Bridge.IsL2ToL1MessageConsumed(new UInt256(Hash256(pendingMessage))));
        Mock.Get(pending.Receiver).Verify(r => r.OnCrossChainMessage(
            It.IsAny<BigInteger?>(), It.IsAny<BigInteger?>(), It.IsAny<UInt160?>(),
            It.IsAny<BigInteger?>(), It.IsAny<byte[]?>()), Times.Never);
    }

    [TestMethod]
    public void FinalizeL2ToL1Message_RejectsChainConfusionAndNonCallTypes()
    {
        var stack = Deploy();
        var message = MessageBytes(ChainA, 0, 9, ReceiverHash, [0x44]);
        SettleMessageBatch(stack, ChainA, [message]);
        var wrongTarget = MessageBytes(ChainA, ChainA, 9, ReceiverHash, [0x44]);
        var withdrawal = MessageBytes(ChainA, 0, 9, ReceiverHash, [0x44], messageType: 1);
        var unknownType = MessageBytes(ChainA, 0, 9, ReceiverHash, [0x44], messageType: 0xFF);

        Assert.ThrowsExactly<TestException>(() => stack.Bridge.FinalizeL2ToL1Message(
            ChainB, 1, message, new List<object>(), 0));
        Assert.ThrowsExactly<TestException>(() => stack.Bridge.FinalizeL2ToL1Message(
            ChainA, 1, wrongTarget, new List<object>(), 0));
        Assert.ThrowsExactly<TestException>(() => stack.Bridge.FinalizeL2ToL1Message(
            ChainA, 1, withdrawal, new List<object>(), 0));
        Assert.ThrowsExactly<TestException>(() => stack.Bridge.FinalizeL2ToL1Message(
            ChainA, 1, unknownType, new List<object>(), 0));
        Assert.IsFalse(stack.Bridge.IsL2ToL1MessageConsumed(new UInt256(Hash256(message))));
        Mock.Get(stack.Receiver).Verify(r => r.OnCrossChainMessage(
            It.IsAny<BigInteger?>(), It.IsAny<BigInteger?>(), It.IsAny<UInt160?>(),
            It.IsAny<BigInteger?>(), It.IsAny<byte[]?>()), Times.Never);
    }

    [TestMethod]
    public void FinalizeL2ToL1Message_RejectsMalformedLengthsAndTrailingBytes()
    {
        var stack = Deploy();
        var message = MessageBytes(ChainA, 0, 11, ReceiverHash, [0x51, 0x52]);
        SettleMessageBatch(stack, ChainA, [message]);
        var trailing = message.Concat(new byte[] { 0x00 }).ToArray();
        var wrongLength = (byte[])message.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(wrongLength.AsSpan(57, 4), 3);
        var negativeLength = (byte[])message.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(negativeLength.AsSpan(57, 4), uint.MaxValue);

        foreach (var malformed in new[] { message[..60], trailing, wrongLength, negativeLength })
        {
            Assert.ThrowsExactly<TestException>(() => stack.Bridge.FinalizeL2ToL1Message(
                ChainA, 1, malformed, new List<object>(), 0));
        }
        var hash = new UInt256(Hash256(message));
        Assert.IsFalse(stack.Bridge.IsL2ToL1MessageConsumed(hash));
        stack.Bridge.FinalizeL2ToL1Message(ChainA, 1, message, new List<object>(), 0);
        Assert.IsTrue(stack.Bridge.IsL2ToL1MessageConsumed(hash));
    }

    [TestMethod]
    public void FinalizeL2ToL1Message_ReceiverFault_RollsBackConsumedFlag()
    {
        var stack = Deploy(receiverFaults: true);
        var message = MessageBytes(ChainA, 0, 12, ReceiverHash, [0x61]);
        SettleMessageBatch(stack, ChainA, [message]);
        var hash = new UInt256(Hash256(message));

        Assert.ThrowsExactly<TestException>(() => stack.Bridge.FinalizeL2ToL1Message(
            ChainA, 1, message, new List<object>(), 0));
        Assert.IsFalse(stack.Bridge.IsL2ToL1MessageConsumed(hash),
            "a receiver fault must atomically roll back replay protection");
    }

    [TestMethod]
    public void DeployedBridge_ReproducesTheThirdImplementationLeafVector()
    {
        // THE cross-side anchor for the withdrawal leaf.
        //
        // Four implementations encode this leaf and, before this test, none of them had ever
        // been compared across the boundary:
        //   1. NeoHub.SharedBridge.ComputeWithdrawalLeafHash  (on-chain — exercised here)
        //   2. Neo.L2.State.MessageHasher.EncodeWithdrawal    (off-chain .NET)
        //   3. neo_execution_core::withdrawal_leaf_preimage   (Rust)
        //   4. LeafBytes() below                              (hand-rolled)
        //
        // The 2026-10-21 audit found the leaf had ALREADY forked once (off-chain 98B Layout A
        // vs on-chain 118B Layout C) and it survived for months because every implementation
        // was validated only against itself. The vector comes from a third implementation in
        // a language none of the four use, so agreeing with it is real evidence.
        //
        // The call MUST go through FinalizeWithdrawalWithProof: `VerifyWithdrawalLeafWithProof`
        // only folds the Merkle path over a caller-supplied leaf HASH and never recomputes the
        // leaf, so it cannot detect a layout fork. `ValidateWithdrawalLeafBinding` is what
        // recomputes the hash from the withdrawal fields and compares.
        var stack = Deploy();
        var sb = stack.Bridge;

        var chainId = CanonicalEncodingVectors.WithdrawalChainId;
        stack.Hub.RegisterChain(chainId, ConfigForChain(chainId), new UInt256(CanonicalEncodingVectors.Fill(0x10)));
        var emitting = new UInt160(Repeat(CanonicalEncodingVectors.FillWithdrawalEmitting, 20));
        var l2Sender = new UInt160(Repeat(CanonicalEncodingVectors.FillWithdrawalL2Sender, 20));
        var l2Asset = new UInt160(Repeat(CanonicalEncodingVectors.FillWithdrawalL2Asset, 20));
        var l1Asset = new UInt160(Repeat(CanonicalEncodingVectors.FillWithdrawalL1Asset, 20));
        var l1Recipient = new UInt160(Repeat(CanonicalEncodingVectors.FillWithdrawalL1Recipient, 20));
        var amount = new BigInteger(CanonicalEncodingVectors.WithdrawalAmount);
        var nonce = CanonicalEncodingVectors.WithdrawalNonce;

        var expectedLeafHash = new UInt256(CanonicalEncodingVectors.WithdrawalLeafHash());

        // The vector's L1 asset is a different hash from the shared AssetHash fixture, so it
        // needs its own NEP-17 mock or the payout's `transfer` call cannot resolve.
        SetupMockNep17(stack.Engine, l1Asset, () => sb);

        // The payout path asserts the (l1Asset, chainId) ↔ l2Asset mapping, so register the
        // pair the vector encodes before touching escrow.
        sb.RegisterMapping(BuildMapping(l1Asset, chainId, l2Asset));

        // Fund the escrow in the vector's L1 asset, then settle a single-leaf batch so the
        // vector's leaf is the whole tree and the proof is empty.
        sb.Deposit(l1Asset, amount, chainId, l1Recipient);
        SettleWithdrawalBatch(stack, chainId, [expectedLeafHash.GetSpan().ToArray()]);

        // If ComputeWithdrawalLeafHash drops/reorders/resizes any field (l1Asset, the nonce
        // width, the amount length prefix), the recomputed leaf differs and this faults.
        sb.FinalizeWithdrawalWithProof(
            chainId, 1, expectedLeafHash, new List<object>(), 0,
            emitting, l2Sender, l2Asset, nonce, l1Asset, l1Recipient, amount);

        Assert.AreEqual(
            (BigInteger)0,
            sb.GetLockedBalance(chainId, l1Asset),
            "the payout must debit exactly the escrow the vector's amount deposited");
    }

    private static byte[] Repeat(byte value, int count)
    {
        var bytes = new byte[count];
        Array.Fill(bytes, value);
        return bytes;
    }

    [TestMethod]
    public void Deposit_CreditsPerChainEscrowLedger()
    {
        var stack = Deploy();
        var sb = stack.Bridge;
        var recipient = UInt160.Parse("0x" + new string('c', 40));

        Assert.AreEqual((BigInteger)0, sb.GetLockedBalance(ChainA, AssetHash));
        sb.Deposit(AssetHash, 1000, ChainA, recipient);
        Assert.AreEqual((BigInteger)1000, sb.GetLockedBalance(ChainA, AssetHash), "deposit must credit chain A's escrow");
        sb.Deposit(AssetHash, 500, ChainA, recipient);
        Assert.AreEqual((BigInteger)1500, sb.GetLockedBalance(ChainA, AssetHash), "second deposit accumulates");
        // Chain B got nothing.
        Assert.AreEqual((BigInteger)0, sb.GetLockedBalance(ChainB, AssetHash));
    }

    [TestMethod]
    public void Withdrawal_CannotDrainAnotherChainsEscrow_C1Isolation()
    {
        var stack = Deploy();
        var sb = stack.Bridge;
        var emitting = UInt160.Parse("0x" + new string('d', 40));
        var l2Sender = UInt160.Parse("0x" + new string('e', 40));
        var recipient = UInt160.Parse("0x" + new string('c', 40));

        // Fund ONLY chain A.
        sb.Deposit(AssetHash, 1000, ChainA, recipient);

        // Chain A settles batch 1 whose withdrawal tree is exactly the 600 withdrawal. Single-leaf
        // tree: the leaf is itself the root and the empty sibling list is the whole proof.
        var leafABytes = LeafBytes(ChainA, emitting, l2Sender, recipient, L2Asset, 600, nonce: 1);
        var leafA = new UInt256(leafABytes);
        SettleWithdrawalBatch(stack, ChainA, [leafABytes]);
        Assert.IsTrue(stack.Hub.VerifyWithdrawalLeafWithProof(ChainA, 1, leafA, new List<object>(), 0)!,
            "control: leaf A must verify against its own settled batch");

        // A legitimate withdrawal from chain A succeeds and debits A's escrow.
        sb.FinalizeWithdrawalWithProof(ChainA, 1, leafA, new List<object>(), 0,
            emitting, l2Sender, L2Asset, 1, AssetHash, recipient, 600);
        Assert.AreEqual((BigInteger)400, sb.GetLockedBalance(ChainA, AssetHash), "withdrawal debits chain A's escrow");

        // Chain B settles its own batch containing the 500 withdrawal but deposited nothing — the
        // committed tree is operator-chosen data, not a statement about L1 escrow.
        var leafBBytes = LeafBytes(ChainB, emitting, l2Sender, recipient, L2Asset, 500, nonce: 1);
        var leafB = new UInt256(leafBBytes);
        SettleWithdrawalBatch(stack, ChainB, [leafBBytes]);
        Assert.IsTrue(stack.Hub.VerifyWithdrawalLeafWithProof(ChainB, 1, leafB, new List<object>(), 0)!,
            "leaf B's proof verifies — the failure below is the escrow cap, not the proof");

        // A withdrawal for chain B (which has zero escrow) MUST fail at the per-chain cap — it cannot
        // draw from chain A's deposits. This is the core C1 isolation guarantee.
        Assert.ThrowsExactly<TestException>(() =>
            sb.FinalizeWithdrawalWithProof(ChainB, 1, leafB, new List<object>(), 0,
                emitting, l2Sender, L2Asset, 1, AssetHash, recipient, 500),
            "chain B has no escrow — must not be able to drain chain A's funds");
        // Chain A's balance is untouched by the failed cross-chain attempt.
        Assert.AreEqual((BigInteger)400, sb.GetLockedBalance(ChainA, AssetHash));
    }

    [TestMethod]
    public void Withdrawal_ExceedingChainsOwnEscrow_Fails()
    {
        var stack = Deploy();
        var sb = stack.Bridge;
        var emitting = UInt160.Parse("0x" + new string('d', 40));
        var l2Sender = UInt160.Parse("0x" + new string('e', 40));
        var recipient = UInt160.Parse("0x" + new string('c', 40));

        sb.Deposit(AssetHash, 100, ChainA, recipient);
        var leafBytes = LeafBytes(ChainA, emitting, l2Sender, recipient, L2Asset, 101, nonce: 1);
        var leaf = new UInt256(leafBytes);
        SettleWithdrawalBatch(stack, ChainA, [leafBytes]);
        Assert.IsTrue(stack.Hub.VerifyWithdrawalLeafWithProof(ChainA, 1, leaf, new List<object>(), 0)!,
            "the proof verifies — the failure below is the escrow cap, not the proof");

        Assert.ThrowsExactly<TestException>(() =>
            sb.FinalizeWithdrawalWithProof(ChainA, 1, leaf, new List<object>(), 0,
                emitting, l2Sender, L2Asset, 1, AssetHash, recipient, 101),
            "withdrawing more than the chain's own escrow must fail");
    }

    [TestMethod]
    public void Withdrawal_RelabelledLeafIndex_Fails()
    {
        var stack = Deploy();
        var sb = stack.Bridge;
        var emitting = UInt160.Parse("0x" + new string('d', 40));
        var l2Sender = UInt160.Parse("0x" + new string('e', 40));
        var recipient = UInt160.Parse("0x" + new string('c', 40));

        sb.Deposit(AssetHash, 1000, ChainA, recipient);

        // Two-withdrawal tree (depth 1): 600 at nonce 1, 200 at nonce 2.
        var leaf600 = LeafBytes(ChainA, emitting, l2Sender, recipient, L2Asset, 600, nonce: 1);
        var leaf200 = LeafBytes(ChainA, emitting, l2Sender, recipient, L2Asset, 200, nonce: 2);
        var leaves = new[] { leaf600, leaf200 };
        SettleWithdrawalBatch(stack, ChainA, leaves);
        var sorted = SortLeaves(leaves);
        for (var i = 0; i < sorted.Length; i++)
        {
            Assert.IsTrue(stack.Hub.VerifyWithdrawalLeafWithProof(
                    ChainA, 1, new UInt256(sorted[i]), ProofSiblings(leaves, i), (ulong)i)!,
                $"leaf {i} must verify at its true position");
        }

        var idx600 = IndexOf(sorted, leaf600);
        sb.FinalizeWithdrawalWithProof(ChainA, 1, new UInt256(leaf600),
            ProofSiblings(leaves, idx600), (ulong)idx600,
            emitting, l2Sender, L2Asset, 1, AssetHash, recipient, 600);
        Assert.AreEqual((BigInteger)400, sb.GetLockedBalance(ChainA, AssetHash), "withdrawal debits chain A's escrow");

        // V5 position binding: the depth-1 proof for leaf 200 still folds to the batch's withdrawal
        // root when the index is relabelled to idx200 + 2 — the fold consumes only the low bit — but
        // that index resolves to no leaf of the committed tree. The verifier must reject it; before
        // the terminator this call paid out.
        var idx200 = IndexOf(sorted, leaf200);
        Assert.ThrowsExactly<TestException>(() =>
            sb.FinalizeWithdrawalWithProof(ChainA, 1, new UInt256(leaf200),
                ProofSiblings(leaves, idx200), (ulong)idx200 + 2,
                emitting, l2Sender, L2Asset, 2, AssetHash, recipient, 200),
            "a proof relabelled past the tree's depth must not pay out");

        // The relabelled attempt must not have consumed leaf 200 or touched the escrow; the same
        // proof at its true position still pays out.
        Assert.AreEqual((BigInteger)400, sb.GetLockedBalance(ChainA, AssetHash));
        sb.FinalizeWithdrawalWithProof(ChainA, 1, new UInt256(leaf200),
            ProofSiblings(leaves, idx200), (ulong)idx200,
            emitting, l2Sender, L2Asset, 2, AssetHash, recipient, 200);
        Assert.AreEqual((BigInteger)200, sb.GetLockedBalance(ChainA, AssetHash), "legitimate withdrawal still pays");
    }

    [TestMethod]
    public void SendMessage_StoresCanonicalMessageHashPreimage()
    {
        var stack = Deploy();
        var target = UInt160.Parse("0x" + new string('2', 40));
        var payload = new byte[] { 0xCA, 0xFE };

        var nonce = stack.Bridge.SendMessage(ChainA, target, payload);
        var encoded = stack.Bridge.GetL1ToL2Message(ChainA, nonce)!;
        var expected = new byte[61 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(0, 4), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(4, 4), ChainA);
        BinaryPrimitives.WriteUInt64LittleEndian(expected.AsSpan(8, 8), 1);
        stack.Engine.Sender.GetSpan().CopyTo(expected.AsSpan(16, 20));
        target.GetSpan().CopyTo(expected.AsSpan(36, 20));
        expected[56] = 2; // Neo.L2.MessageType.Call
        BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(57, 4), payload.Length);
        payload.CopyTo(expected.AsSpan(61));

        Assert.AreEqual((BigInteger)1, nonce);
        Assert.AreEqual((BigInteger)1, stack.Bridge.GetL1ToL2Nonce(ChainA));
        CollectionAssert.AreEqual(expected, encoded,
            "storage must be the exact preimage consumed by Neo.L2.State.MessageHasher");
    }

    [TestMethod]
    public void SendMessage_EnforcesStorageBoundWithoutConsumingNonce()
    {
        var stack = Deploy();
        var target = UInt160.Parse("0x" + new string('2', 40));
        var maximumPayload = new byte[65_535 - 61];
        Array.Fill(maximumPayload, (byte)0xA5);

        var nonce = stack.Bridge.SendMessage(ChainA, target, maximumPayload);
        var encoded = stack.Bridge.GetL1ToL2Message(ChainA, nonce)!;
        Assert.AreEqual(65_535, encoded.Length);
        Assert.AreEqual(65_535 - 61,
            BinaryPrimitives.ReadInt32LittleEndian(encoded.AsSpan(57, 4)));
        CollectionAssert.AreEqual(maximumPayload, encoded.AsSpan(61).ToArray());

        var exception = Assert.ThrowsExactly<TestException>(() =>
            stack.Bridge.SendMessage(ChainA, target, new byte[65_535 - 60]));
        StringAssert.Contains(exception.Message, "message payload exceeds 65474 bytes");
        Assert.AreEqual((BigInteger)1, stack.Bridge.GetL1ToL2Nonce(ChainA),
            "a rejected message must not advance the queue nonce");
    }

    [TestMethod]
    [DataRow(8, 6)]
    [DataRow(18, 0)]
    [DataRow(8, 8)]
    [DataRow(0, 8)]
    [DataRow(0, 18)]
    public void Deposit_RejectsUnmintableAmountBeforeTransferAndAcceptsExactLimit(int from, int to)
    {
        var stack = Deploy();
        var bridge = stack.Bridge;
        var asset = UInt160.Parse("0x" + new string('c', 40));
        var token = UInt160.Parse("0x" + new string('d', 40));
        var transfers = 0;
        SetupMockNep17(stack.Engine, asset, () => bridge, onTransfer: () => transfers++);
        var mapping = BuildMapping(asset, ChainA, token);
        mapping[47] = (byte)from;
        mapping[48] = (byte)to;
        bridge.RegisterMapping(mapping);

        var factor = BigInteger.Pow(10, Math.Abs(to - from));
        var maxMint = BigInteger.One << 128;
        var largest = from > to ? maxMint * factor : maxMint / factor;
        var step = from > to ? factor : BigInteger.One;
        if (from > to)
        {
            Assert.ThrowsExactly<TestException>(() => bridge.Deposit(asset, factor + 1, ChainA, ReceiverHash));
            Assert.ThrowsExactly<TestException>(() => bridge.Deposit(asset, factor - 1, ChainA, ReceiverHash));
        }
        Assert.ThrowsExactly<TestException>(() => bridge.Deposit(asset, largest + step, ChainA, ReceiverHash));
        Assert.AreEqual(0, transfers);
        Assert.AreEqual(BigInteger.Zero, bridge.GetDepositNonce(ChainA));
        Assert.IsNull(bridge.GetDeposit(ChainA, 1));
        Assert.AreEqual(BigInteger.Zero, bridge.GetLockedBalance(ChainA, asset));

        Assert.AreEqual(BigInteger.One, bridge.Deposit(asset, largest, ChainA, ReceiverHash));
        Assert.AreEqual(1, transfers);
        Assert.AreEqual(largest, bridge.GetLockedBalance(ChainA, asset));
        var record = bridge.GetDeposit(ChainA, 1)!;
        CollectionAssert.AreEqual(largest.ToByteArray(isUnsigned: true), record[72..]);
        Assert.AreEqual((BigInteger)2, bridge.Deposit(asset, step, ChainA, ReceiverHash));
        Assert.AreEqual(largest + step, bridge.GetLockedBalance(ChainA, asset));
    }

    [TestMethod]
    [DataRow(0, 8, 8)]
    [DataRow(1, 0, 8)]
    [DataRow(2, 0, 18)]
    [DataRow(3, 18, 0)]
    [DataRow(4, 1, 12)]
    [DataRow(5, 6, 6)]
    [DataRow(6, 6, 6)]
    [DataRow(7, 8, 8)]
    public void RegisterMapping_RoundTripsCanonicalTypes(int type, int l1Decimals, int l2Decimals)
    {
        var bridge = Deploy().Bridge;
        const uint chain = uint.MaxValue;
        var bytes = BuildMapping(AssetHash, chain, L2Asset);
        bytes[44] = (byte)type;
        bytes[45] = bytes[46] = 1;
        bytes[47] = (byte)l1Decimals;
        bytes[48] = (byte)l2Decimals;
        bytes[49] = 0;
        var action = bridge.BuildRegisterMappingAction(bytes)!;
        CollectionAssert.AreEqual("neo4-bridge:registerMapping"u8.ToArray().Concat(bytes).ToArray(), action);
        bridge.RegisterMapping(bytes);
        CollectionAssert.AreEqual(bytes, bridge.GetMapping(AssetHash, chain));
        Assert.AreEqual(AssetHash, bridge.GetL1Asset(L2Asset, chain));
        Assert.IsFalse(bridge.IsActive(AssetHash, chain));
    }

    [TestMethod]
    [DataRow(8, 8, 8, 45, 0)]
    [DataRow(255, 8, 8, 45, 0)]
    [DataRow(2, 8, 8, 45, 2)]
    [DataRow(2, 8, 8, 46, 255)]
    [DataRow(2, 8, 8, 49, 2)]
    [DataRow(2, 19, 8, 45, 0)]
    [DataRow(2, 8, 255, 45, 0)]
    [DataRow(0, 7, 8, 45, 0)]
    [DataRow(1, 0, 7, 45, 0)]
    [DataRow(5, 7, 6, 45, 0)]
    [DataRow(5, 6, 7, 45, 0)]
    [DataRow(6, 8, 6, 45, 0)]
    [DataRow(6, 6, 8, 45, 0)]
    [DataRow(7, 6, 8, 45, 0)]
    [DataRow(7, 8, 6, 45, 0)]
    public void RegisterMapping_RejectsMalformedFieldsBeforeStorageOrProposal(
        int type, int l1Decimals, int l2Decimals, int offset, int value)
    {
        var bridge = Deploy().Bridge;
        const uint chain = 123456;
        var bytes = BuildMapping(AssetHash, chain, L2Asset);
        bytes[44] = (byte)type;
        bytes[47] = (byte)l1Decimals;
        bytes[48] = (byte)l2Decimals;
        bytes[offset] = (byte)value;
        Assert.ThrowsExactly<TestException>(() => bridge.RegisterMapping(bytes));
        Assert.ThrowsExactly<TestException>(() => bridge.BuildRegisterMappingAction(bytes));
        Assert.IsNull(bridge.GetMapping(AssetHash, chain));
        Assert.AreEqual(UInt160.Zero, bridge.GetL1Asset(L2Asset, chain));
    }

    [TestMethod]
    public void RegisterMapping_InvalidFlagRefreshPreservesStoredBytes()
    {
        var bridge = Deploy().Bridge;
        var original = BuildMapping(AssetHash, ChainA, L2Asset);
        var invalid = (byte[])original.Clone();
        invalid[46] = 2;
        Assert.ThrowsExactly<TestException>(() => bridge.RegisterMapping(invalid));
        CollectionAssert.AreEqual(original, bridge.GetMapping(AssetHash, ChainA));
        Assert.AreEqual(AssetHash, bridge.GetL1Asset(L2Asset, ChainA));
        Assert.ThrowsExactly<TestException>(() => bridge.BuildRegisterMappingAction(original[..^1]));
        Assert.ThrowsExactly<TestException>(() => bridge.BuildRegisterMappingAction([.. original, 0]));
    }

    [TestMethod]
    public void PerChainPause_AndEmergencyExitGate_AndMappingImmutability_H3_C4_M4()
    {
        var stack = Deploy();
        var gcCouncil = new[]
        {
            Neo.Cryptography.ECC.ECPoint.Parse("03b209fd4f53a7170ea4444e0cb0a6bb6a53c2bd016926989cf85f9b0fba17a70c",
                Neo.Cryptography.ECC.ECCurve.Secp256r1)
        };
        var gc = stack.Engine.Deploy<NeoHubGovernanceController>(
            NeoHubGovernanceController.Nef, NeoHubGovernanceController.Manifest,
            new object[] { stack.Engine.Sender, gcCouncil, (BigInteger)1, (BigInteger)100 });
        stack.Bridge.EmergencyManager = gc.Hash;

        // M4: reverse lookup and immutable l2Asset enforcement.
        Assert.AreEqual(AssetHash, stack.Bridge.GetL1Asset(L2Asset, ChainA));
        var otherL2 = UInt160.Parse("0x" + new string('9', 40));
        Assert.ThrowsExactly<TestException>(() =>
            stack.Bridge.RegisterMapping(BuildMapping(AssetHash, ChainA, otherL2)));

        var recipient = UInt160.Parse("0x" + new string('c', 40));
        stack.Bridge.Deposit(AssetHash, 500, ChainA, recipient);
        var emitting = UInt160.Parse("0x" + new string('d', 40));
        var l2Sender = UInt160.Parse("0x" + new string('e', 40));
        var leafBytes = LeafBytes(ChainA, emitting, l2Sender, recipient, L2Asset, 200, nonce: 1);
        var leaf = new UInt256(leafBytes);
        SettleWithdrawalBatch(stack, ChainA, [leafBytes]);

        // H3: pausing ChainA blocks deposit and withdrawal for ChainA, while ChainB continues.
        gc.PauseChain(ChainA);
        Assert.ThrowsExactly<TestException>(() => stack.Bridge.Deposit(AssetHash, 100, ChainA, recipient));
        Assert.ThrowsExactly<TestException>(() => stack.Bridge.FinalizeWithdrawalWithProof(
            ChainA, 1, leaf, new List<object>(), 0, emitting, l2Sender, L2Asset, 1, AssetHash, recipient, 200));
        stack.Bridge.Deposit(AssetHash, 100, ChainB, recipient);
        gc.UnpauseChain(ChainA);

        // C4: global pause blocks EmergencyFinalizeWithdrawalWithProof for un-gatewayed batch 1.
        gc.Pause();
        Assert.ThrowsExactly<TestException>(() => stack.Bridge.EmergencyFinalizeWithdrawalWithProof(
            ChainA, 1, leaf, new List<object>(), 0, emitting, l2Sender, L2Asset, 1, AssetHash, recipient, 200));

        // M2: non-standard NEP-17 token that skips OnNEP17Payment callback must revert Deposit.
        var badAsset = UInt160.Parse("0x" + new string('c', 40));
        SetupMockNep17(stack.Engine, badAsset, () => stack.Bridge, invokeCallback: false);
        stack.Bridge.RegisterMapping(BuildMapping(badAsset, ChainA, UInt160.Parse("0x" + new string('d', 40))));
        Assert.ThrowsExactly<TestException>(() => stack.Bridge.Deposit(badAsset, 100, ChainA, recipient));

        // M3: single-chain pause passes IsChainPaused check in EmergencyFinalizeWithdrawalWithProof and reaches settlement verification.
        gc.Unpause();
        gc.PauseChain(ChainA);
        Assert.ThrowsExactly<TestException>(() => stack.Bridge.FinalizeWithdrawalWithProof(
            ChainA, 1, leaf, new List<object>(), 0, emitting, l2Sender, L2Asset, 1, AssetHash, recipient, 200));
        var ex = Assert.ThrowsExactly<TestException>(() => stack.Bridge.EmergencyFinalizeWithdrawalWithProof(
            ChainA, 1, leaf, new List<object>(), 0, emitting, l2Sender, L2Asset, 1, AssetHash, recipient, 200));
        StringAssert.Contains(ex.Message, "emergency withdrawal verification failed");
    }

    [TestMethod]
    public void Deposit_And_SendMessage_RejectInactiveOrUnregisteredTargetChain()
    {
        var stack = Deploy();
        var recipient = UInt160.Parse("0x" + new string('c', 40));
        var target = UInt160.Parse("0x" + new string('2', 40));

        const uint unregisteredChain = 9999;
        stack.Bridge.RegisterMapping(BuildMapping(AssetHash, unregisteredChain, L2Asset));
        var exDep = Assert.ThrowsExactly<TestException>(() =>
            stack.Bridge.Deposit(AssetHash, 100, unregisteredChain, recipient));
        StringAssert.Contains(exDep.Message, "target chain inactive or not registered");

        var exMsg = Assert.ThrowsExactly<TestException>(() =>
            stack.Bridge.SendMessage(unregisteredChain, target, [0x01]));
        StringAssert.Contains(exMsg.Message, "target chain inactive or not registered");

        stack.Hub.PauseChain(ChainA);
        Assert.ThrowsExactly<TestException>(() =>
            stack.Bridge.Deposit(AssetHash, 100, ChainA, recipient));
        Assert.ThrowsExactly<TestException>(() =>
            stack.Bridge.SendMessage(ChainA, target, [0x01]));
    }
}
