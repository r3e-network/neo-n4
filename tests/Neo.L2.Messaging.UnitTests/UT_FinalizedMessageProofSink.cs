using Neo.L2.Settlement.Rpc;
using Neo.L2.State;

namespace Neo.L2.Messaging.UnitTests;

[TestClass]
public sealed class UT_FinalizedMessageProofSink
{
    private const uint ChainId = 1001;

    [TestMethod]
    public async Task InMemory_PublishIsIdempotentAndRejectsValidConflictingProof()
    {
        using var router = new InMemoryMessageRouter();
        var proof = CreateProof(ChainId);

        await router.PublishAsync(proof);
        await router.PublishAsync(proof);
        var stored = await router.GetMessageProofAsync(proof.Message.MessageHash);
        Assert.IsNotNull(stored);
        CollectionAssert.AreEqual(proof.Proof.ToArray(), stored.Value.ToArray());

        var conflicting = CreateProofWithSibling(proof);
        conflicting.Validate(ChainId);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            async () => await router.PublishAsync(conflicting));
        stored = await router.GetMessageProofAsync(proof.Message.MessageHash);
        Assert.IsNotNull(stored);
        CollectionAssert.AreEqual(proof.Proof.ToArray(), stored.Value.ToArray());
    }

    [TestMethod]
    public async Task Rpc_PublishBindsChainAndRejectsInvalidOrConflictingProofs()
    {
        using var rpc = new JsonRpcClient("http://l1.example:30332");
        using var router = new RpcMessageRouter(
            rpc,
            new UInt160(Enumerable.Repeat((byte)0xAA, 20).ToArray()),
            ChainId,
            []);
        var proof = CreateProof(ChainId);

        await router.PublishAsync(proof);
        await router.PublishAsync(proof);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            async () => await router.PublishAsync(CreateProof(ChainId + 1)));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            async () => await router.PublishAsync(proof with { Proof = proof.Proof.ToArray().Concat(new byte[] { 0 }).ToArray() }));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            async () => await router.PublishAsync(CreateProofWithSibling(proof)));

        var stored = await router.GetMessageProofAsync(proof.Message.MessageHash);
        Assert.IsNotNull(stored);
        CollectionAssert.AreEqual(proof.Proof.ToArray(), stored.Value.ToArray());
    }

    [TestMethod]
    public void ProofValidation_RejectsWrongLeafAndNonCanonicalBytes()
    {
        var proof = CreateProof(ChainId);
        var other = CreateMessage(ChainId, 2);
        Assert.ThrowsExactly<InvalidDataException>(
            () => (proof with { Message = other }).Validate(ChainId));
        Assert.ThrowsExactly<InvalidDataException>(
            () => (proof with { Proof = proof.Proof.ToArray()[..^1] }).Validate(ChainId));
    }

    private static FinalizedMessageProof CreateProof(uint chainId)
    {
        var message = CreateMessage(chainId, 1);
        var merkle = new MerkleProof
        {
            Leaf = message.MessageHash,
            LeafIndex = 0,
            PathBitmap = 0,
            Siblings = [],
        };
        return new FinalizedMessageProof
        {
            ChainId = chainId,
            BatchNumber = 1,
            Message = message,
            MessageRoot = message.MessageHash,
            Proof = MerkleProofSerializer.Encode(merkle),
        };
    }

    private static FinalizedMessageProof CreateProofWithSibling(FinalizedMessageProof original)
    {
        var other = CreateMessage(original.ChainId, 2);
        var tree = new MerkleTree([original.Message.MessageHash, other.MessageHash]);
        return original with
        {
            MessageRoot = tree.Root,
            Proof = MerkleProofSerializer.Encode(tree.GetProof(0)),
        };
    }

    private static CrossChainMessage CreateMessage(uint chainId, ulong nonce)
    {
        var message = new CrossChainMessage
        {
            SourceChainId = chainId,
            TargetChainId = 0,
            Nonce = nonce,
            Sender = new UInt160(Enumerable.Repeat((byte)0x11, 20).ToArray()),
            Receiver = new UInt160(Enumerable.Repeat((byte)0x22, 20).ToArray()),
            MessageType = MessageType.Call,
            Payload = new byte[] { (byte)nonce },
            MessageHash = UInt256.Zero,
        };
        return message with { MessageHash = MessageHasher.HashMessage(message) };
    }
}
