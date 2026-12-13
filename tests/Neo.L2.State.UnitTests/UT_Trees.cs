using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Neo.IO;

namespace Neo.L2.State.UnitTests;

[TestClass]
public class UT_Trees
{
    private static WithdrawalRequest Withdrawal(ulong nonce) => new()
    {
        ChainId = 1U,
        EmittingContract = UInt160.Parse("0x" + new string('a', 40)),
        L2Sender = UInt160.Parse("0x" + new string('b', 40)),
        L1Recipient = UInt160.Parse("0x" + new string('c', 40)),
        L2Asset = UInt160.Parse("0x" + new string('d', 40)),
        L1Asset = UInt160.Parse("0x" + new string('e', 40)),
        Amount = new BigInteger(1_000_000) * (long)(nonce + 1),
        Nonce = nonce,
    };

    private static CrossChainMessage Message(uint targetChainId, ulong nonce)
    {
        var message = new CrossChainMessage
        {
            SourceChainId = 1001,
            TargetChainId = targetChainId,
            Nonce = nonce,
            Sender = UInt160.Parse("0x" + new string('e', 40)),
            Receiver = UInt160.Parse("0x" + new string('f', 40)),
            MessageType = MessageType.Call,
            Payload = new byte[] { 1, 2, 3 },
            MessageHash = UInt256.Zero,
        };
        return message with { MessageHash = MessageHasher.HashMessage(message) };
    }

    [TestMethod]
    public async Task WithdrawalTree_BatchConcurrentWritersReturnStableProofIndices()
    {
        var tree = new WithdrawalTree(1);
        var start = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var writers = Enumerable.Range(1, 64).Select(async i =>
        {
            var request = Withdrawal((ulong)i);
            await start.Task;
            var index = tree.Add(request, out var leaf);
            ClearHash(leaf);
            return (index, request);
        }).ToArray();
        start.SetResult();
        var added = await Task.WhenAll(writers);
        var root = tree.Seal();
        Assert.AreEqual(64, tree.Count);
        CollectionAssert.AreEquivalent(Enumerable.Range(0, 64).ToArray(), added.Select(a => a.index).ToArray());
        foreach (var (index, request) in added)
        {
            Assert.AreEqual(request, tree.GetWithdrawal(index));
            Assert.IsTrue(tree.GetProof(index).Verify(root));
        }
        Assert.ThrowsExactly<InvalidOperationException>(() => tree.Add(Withdrawal(65)));
    }

    [TestMethod]
    public void WithdrawalTree_BatchRejectsMixedChainsAndNonceConflictsWithoutChangingProofs()
    {
        var tree = new WithdrawalTree();
        var first = Withdrawal(0);
        Assert.ThrowsExactly<System.IO.InvalidDataException>(() => tree.Add(first with { ChainId = 0 }));
        Assert.ThrowsExactly<System.IO.InvalidDataException>(() => tree.Add(first with { ChainId = 2, Amount = 0 }));
        Assert.AreEqual(0, tree.Add(first));
        var root = tree.Root;
        var proof = tree.GetProof(0);
        Assert.ThrowsExactly<System.IO.InvalidDataException>(() => tree.Add(Withdrawal(1) with { ChainId = 2 }));
        Assert.ThrowsExactly<System.IO.InvalidDataException>(() => tree.Add(first));
        Assert.ThrowsExactly<System.IO.InvalidDataException>(() => tree.Add(first with { Amount = first.Amount + 1 }));
        Assert.AreEqual(1, tree.Count);
        Assert.AreEqual(root, tree.Root);
        Assert.IsTrue(proof.Verify(tree.Root));
        Assert.AreEqual(1, tree.Add(Withdrawal(1)));
        Assert.IsTrue(tree.GetProof(1).Verify(tree.Seal()));
    }

    [TestMethod]
    public void WithdrawalTree_BatchRejectsInvalidAmountWithoutReservingNonce()
    {
        var tree = new WithdrawalTree();
        var request = Withdrawal(5);
        Assert.ThrowsExactly<System.IO.InvalidDataException>(() =>
            tree.Add(request with { Amount = BigInteger.One << 512 }));
        var max = request with { Amount = (BigInteger.One << 512) - 1 };
        Assert.AreEqual(0, tree.Add(max, out var leaf));
        Assert.AreEqual(MessageHasher.HashWithdrawal(max), leaf);
        Assert.AreEqual(leaf, tree.Seal());
    }

    [TestMethod]
    public void MessageTree_RejectsStaleHashesAndDuplicatesWithoutMovingTheIndex()
    {
        var tree = new MessageTree();
        var first = Message(0, 1);
        tree.Add(first);
        Assert.ThrowsExactly<System.IO.InvalidDataException>(() => tree.Add(first with { Nonce = 2 }));
        Assert.ThrowsExactly<System.IO.InvalidDataException>(() => tree.Add(first));
        Assert.AreEqual(1, tree.Count);
        Assert.AreEqual(first.MessageHash, tree.Root);
        Assert.IsTrue(tree.TryGetIndex(first.MessageHash, out var index));
        Assert.AreEqual(0, index);
        Assert.IsTrue(tree.GetProof(0).Verify(first.MessageHash));
    }

    [TestMethod]
    public void WithdrawalTree_CountsAndHasRoot()
    {
        var tree = new WithdrawalTree();
        for (ulong i = 0; i < 5; i++) tree.Add(Withdrawal(i));
        Assert.AreEqual(5, tree.Count);
        Assert.AreNotEqual(UInt256.Zero, tree.Root);
    }

    [TestMethod]
    public void WithdrawalTree_ProofVerifies()
    {
        var tree = new WithdrawalTree();
        for (ulong i = 0; i < 7; i++) tree.Add(Withdrawal(i));
        for (var i = 0; i < tree.Count; i++)
        {
            var proof = tree.GetProof(i);
            Assert.IsTrue(MerkleTree.Verify(proof, tree.Root), $"index {i} proof failed");
        }
    }

    private static void ClearHash(UInt256 hash)
    {
        var reader = new MemoryReader(new byte[UInt256.Length]);
        hash.Deserialize(ref reader);
    }

    private static void ChangeMessage(CrossChainMessage message)
    {
        var sender = new MemoryReader(new byte[UInt160.Length]);
        message.Sender.Deserialize(ref sender);
        var receiver = new MemoryReader(new byte[UInt160.Length]);
        message.Receiver.Deserialize(ref receiver);
        MemoryMarshal.AsMemory(message.Payload).Span.Clear();
        ClearHash(message.MessageHash);
    }

    [TestMethod]
    public void MessageTree_AddSnapshotsPayloadAddressesAndIndexKey()
    {
        var tree = new MessageTree();
        var message = Message(0, 1);
        var expected = Message(0, 1);
        tree.Add(message);
        ChangeMessage(message);

        Assert.AreEqual(expected, tree.GetMessage(0));
        Assert.IsTrue(tree.TryGetIndex(expected.MessageHash, out var index));
        Assert.AreEqual(0, index);
        Assert.AreEqual(expected.MessageHash, tree.Root);
    }

    [TestMethod]
    public void MessageTree_EditingPublishedMessageCannotChangeNextProof()
    {
        var tree = new MessageTree();
        var expected = Message(2002, 1);
        tree.Add(Message(2002, 1));
        var proof = tree.GetProof(0);
        ChangeMessage(tree.GetMessage(0));
        Assert.AreEqual(expected, tree.GetMessage(0));
        Assert.AreEqual(expected.MessageHash, proof.Leaf);
        Assert.IsTrue(tree.GetProof(0).Verify(expected.MessageHash));
    }

    [TestMethod]
    public void MerkleTree_InputAndReturnedRootAreIndependent()
    {
        var hash = Message(0, 3).MessageHash;
        var tree = new MerkleTree([hash]);
        var root = MerkleTree.ComputeRoot([hash]);
        ClearHash(hash);
        Assert.AreEqual(Message(0, 3).MessageHash, root);
        Assert.AreEqual(root, tree.Root);
        ClearHash(tree.Root);
        Assert.IsTrue(tree.GetProof(0).Verify(root));
        Assert.AreEqual(root, tree.Root);
    }

    [TestMethod]
    public void MerkleTree_OddLeafAndUpperSiblingsSurviveProofMutation()
    {
        var tree = new MerkleTree([Message(0, 1).MessageHash, Message(0, 2).MessageHash, Message(0, 3).MessageHash]);
        var before = MerkleProofSerializer.Encode(tree.GetProof(2));
        var published = tree.GetProof(2);
        ClearHash(published.Leaf);
        foreach (var hash in published.Siblings) ClearHash(hash);

        CollectionAssert.AreEqual(before, MerkleProofSerializer.Encode(tree.GetProof(2)));
        for (var i = 0; i < tree.LeafCount; i++)
            Assert.IsTrue(tree.GetProof(i).Verify(tree.Root));
    }

    [TestMethod]
    public void MerkleTree_EmptyRootNeverExposesSharedZero()
    {
        Assert.AreNotSame(UInt256.Zero, new MerkleTree([]).Root);
        Assert.AreNotSame(UInt256.Zero, MerkleTree.ComputeRoot([]));
        Assert.AreNotSame(UInt256.Zero, new MessageTree().Root);
    }

    [TestMethod]
    public void MessageEncoding_AcceptsDecoderLimitAndRejectsExtraByte()
    {
        var bytes = new byte[MessageHasher.MaxMessagePayloadBytes + 1];
        bytes[^2] = 42;
        var message = Message(0, 1) with { Payload = bytes.AsMemory(0, bytes.Length - 1) };
        message = message with { MessageHash = MessageHasher.HashMessage(message) };
        Assert.AreEqual(message, MessageHasher.DecodeMessage(MessageHasher.EncodeMessage(message)));

        var oversized = message with { Payload = bytes };
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => MessageHasher.EncodeMessage(oversized));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => MessageHasher.HashMessage(oversized));
        var tree = new MessageTree();
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => tree.Add(oversized));
        Assert.AreEqual(0, tree.Count);
    }

    [TestMethod]
    public void MessageEncoding_RejectsUnknownDiscriminatorBeforeHashing()
    {
        var invalid = Message(0, 1) with { MessageType = (MessageType)byte.MaxValue };
        Assert.ThrowsExactly<ArgumentException>(() => MessageHasher.EncodeMessage(invalid));
        Assert.ThrowsExactly<ArgumentException>(() => MessageHasher.HashMessage(invalid));
        var tree = new MessageTree();
        Assert.ThrowsExactly<ArgumentException>(() => tree.Add(invalid));
        Assert.AreEqual(0, tree.Count);
    }

    [TestMethod]
    public void MessageTree_LookupAndProof()
    {
        var tree = new MessageTree();
        var m1 = Message(0, 1);
        var m2 = Message(2002, 2);
        tree.Add(m1);
        tree.Add(m2);
        Assert.IsTrue(tree.TryGetIndex(m2.MessageHash, out var idx));
        Assert.AreEqual(1, idx);
        var proof = tree.GetProof(idx);
        Assert.IsTrue(MerkleTree.Verify(proof, tree.Root));
    }

    [TestMethod]
    public void StateRootCalculator_HashL1Messages_DeterministicOrder()
    {
        var msgs = new[] { Message(1001, 1), Message(1001, 2), Message(1001, 3) };
        var a = StateRootCalculator.HashL1Messages(msgs);
        var b = StateRootCalculator.HashL1Messages(msgs);
        Assert.AreEqual(a, b);

        var reordered = new[] { msgs[2], msgs[1], msgs[0] };
        var c = StateRootCalculator.HashL1Messages(reordered);
        Assert.AreNotEqual(a, c);
    }

    [TestMethod]
    public void StateRootCalculator_PublicInputHash_StableAcrossCalls()
    {
        var inputs = new PublicInputs
        {
            ChainId = 1001,
            ForcedQueueBinding = ForcedQueueBinding.Compute(1001, 0, []),
            BatchNumber = 7,
            FirstBlock = 10,
            LastBlock = 12,
            PreStateRoot = UInt256.Parse("0x" + new string('1', 64)),
            PostStateRoot = UInt256.Parse("0x" + new string('2', 64)),
            TxRoot = UInt256.Parse("0x" + new string('3', 64)),
            ReceiptRoot = UInt256.Parse("0x" + new string('4', 64)),
            WithdrawalRoot = UInt256.Parse("0x" + new string('5', 64)),
            L2ToL1MessageRoot = UInt256.Parse("0x" + new string('6', 64)),
            L2ToL2MessageRoot = UInt256.Parse("0x" + new string('7', 64)),
            L1MessageHash = UInt256.Parse("0x" + new string('8', 64)),
            DACommitment = UInt256.Parse("0x" + new string('9', 64)),
            BlockContextHash = UInt256.Parse("0x" + new string('a', 64)),
        };
        var a = StateRootCalculator.HashPublicInputs(inputs);
        var b = StateRootCalculator.HashPublicInputs(inputs);
        Assert.AreEqual(a, b);
        Assert.AreNotEqual(UInt256.Zero, a);
    }

    [TestMethod]
    public void MessageTree_Add_RejectsNullMessage()
    {
        // Pin MessageTree.cs:25. Companion to RejectsNullMessageHash (per-member, iter 185).
        var tree = new MessageTree();
        Assert.ThrowsExactly<ArgumentNullException>(() => tree.Add(null!));
    }

    [TestMethod]
    public void WithdrawalTree_Add_RejectsNullWithdrawal()
    {
        // Pin WithdrawalTree.cs:23. Without it Add would NRE in MessageHasher.
        var tree = new WithdrawalTree();
        Assert.ThrowsExactly<ArgumentNullException>(() => tree.Add(null!));
    }

    [TestMethod]
    public void MessageTree_Add_RejectsNullMessageHash()
    {
        // Regression for iter 185: MessageHash is UInt256 (reference type) and `required`
        // doesn't prevent null. Without this guard, _byHash[null] threw with a generic
        // "key" message, and _leaves picked up a null entry that the iter-179
        // MerkleTree.ComputeRoot guard would catch — but only later. Surface at the
        // source.
        var tree = new MessageTree();
        var bad = new CrossChainMessage
        {
            SourceChainId = 1,
            TargetChainId = 2,
            Nonce = 1,
            Sender = UInt160.Zero,
            Receiver = UInt160.Zero,
            MessageType = MessageType.Call,
            Payload = ReadOnlyMemory<byte>.Empty,
            MessageHash = null!,
        };
        Assert.ThrowsExactly<ArgumentNullException>(() => tree.Add(bad));
    }

    [TestMethod]
    public void MessageTree_GetMessage_RejectsOutOfRangeIndex()
    {
        // Regression for iter 194: List<T>'s indexer threw a generic
        // "Index was out of range" message; now we surface the actual range.
        var tree = new MessageTree();
        tree.Add(Message(2002, 1));
        var ex = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => tree.GetMessage(-1));
        StringAssert.Contains(ex.Message, "[0, 1)");
        var ex2 = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => tree.GetMessage(5));
        StringAssert.Contains(ex2.Message, "[0, 1)");
    }

    [TestMethod]
    public void WithdrawalTree_GetWithdrawal_RejectsOutOfRangeIndex()
    {
        var tree = new WithdrawalTree();
        tree.Add(Withdrawal(0));
        tree.Add(Withdrawal(1));
        var ex = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => tree.GetWithdrawal(-1));
        StringAssert.Contains(ex.Message, "[0, 2)");
        var ex2 = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => tree.GetWithdrawal(2));
        StringAssert.Contains(ex2.Message, "[0, 2)");
    }

    [TestMethod]
    public void MessageTree_TryGetIndex_RejectsNullHash()
    {
        var tree = new MessageTree();
        Assert.ThrowsExactly<ArgumentNullException>(() => tree.TryGetIndex(null!, out _));
    }

    [TestMethod]
    public void StateRootCalculator_HashL1Messages_EmptyListReturnsZero()
    {
        // Pin StateRootCalculator.cs:27. Empty list short-circuits to UInt256.Zero
        // without calling MerkleTree.ComputeRoot. Without this test a refactor that
        // dropped the early return would silently change the empty-batch hash from
        // Zero to ComputeRoot(empty array) — same value today but not pinned.
        Assert.AreEqual(UInt256.Zero, StateRootCalculator.HashL1Messages(Array.Empty<CrossChainMessage>()));
    }

    [TestMethod]
    public void StateRootCalculator_HashL1Messages_RejectsNullMessages()
    {
        // Pin StateRootCalculator.cs:26. Without it the foreach loop NREs.
        Assert.ThrowsExactly<ArgumentNullException>(
            () => StateRootCalculator.HashL1Messages(null!));
    }

    [TestMethod]
    public void StateRootCalculator_HashBlockContext_RejectsNullSequencerCommitteeHash()
    {
        // Pin StateRootCalculator.cs:57. UInt256 reference-typed; null would NRE on
        // GetSpan() inside the buffer-write loop.
        var bad = new BatchBlockContext
        {
            L1FinalizedHeight = 1,
            FirstBlockTimestamp = 1,
            LastBlockTimestamp = 2,
            SequencerCommitteeHash = null!,
            Network = 0,
        };
        Assert.ThrowsExactly<ArgumentNullException>(
            () => StateRootCalculator.HashBlockContext(bad));
    }

    [TestMethod]
    public void StateRootCalculator_HashPublicInputs_RejectsNullInputs()
        => Assert.ThrowsExactly<ArgumentNullException>(
            () => StateRootCalculator.HashPublicInputs(null!));

    [TestMethod]
    public void StateRootCalculator_HashBlockContext_RejectsNullContext()
    {
        // Pin StateRootCalculator.cs:53. BatchBlockContext is reference-typed (record class
        // — yes, even records). Without the guard, the next member access NREs.
        Assert.ThrowsExactly<ArgumentNullException>(
            () => StateRootCalculator.HashBlockContext(null!));
    }

    [TestMethod]
    public void StateRootCalculator_HashPublicInputs_RejectsNullMember()
    {
        // Pin one of the 10 per-field null-guards at StateRootCalculator.cs:77-86.
        // Pattern is uniform — same defense-in-depth used in BatchSerializer.Encode (iter
        // 219). PreStateRoot is the representative.
        var bad = new PublicInputs
        {
            ChainId = 1001,
            ForcedQueueBinding = ForcedQueueBinding.Compute(1001, 0, []),
            BatchNumber = 1,
            FirstBlock = 10,
            LastBlock = 12,
            PreStateRoot = null!,
            PostStateRoot = UInt256.Zero,
            TxRoot = UInt256.Zero,
            ReceiptRoot = UInt256.Zero,
            WithdrawalRoot = UInt256.Zero,
            L2ToL1MessageRoot = UInt256.Zero,
            L2ToL2MessageRoot = UInt256.Zero,
            L1MessageHash = UInt256.Zero,
            DACommitment = UInt256.Zero,
            BlockContextHash = UInt256.Zero,
        };
        Assert.ThrowsExactly<ArgumentNullException>(
            () => StateRootCalculator.HashPublicInputs(bad));
    }
}
