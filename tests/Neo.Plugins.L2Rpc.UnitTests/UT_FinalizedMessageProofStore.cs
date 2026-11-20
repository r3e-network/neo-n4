using Neo.L2.Messaging;
using Neo.L2.Persistence;
using Neo.L2.State;

namespace Neo.Plugins.L2Rpc.UnitTests;

[TestClass]
public sealed class UT_FinalizedMessageProofStore
{
    private const uint ChainId = 1001;

    [TestMethod]
    public async Task RocksDb_PublishIsIdempotentSurvivesReopenAndRejectsConflict()
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "neo-l2-finalized-message-" + Guid.NewGuid().ToString("N"));
        var proof = CreateProof();
        var conflicting = CreateConflictingProof(proof);
        try
        {
            using (var rocks = new RocksDbKeyValueStore(directory))
            using (var store = new InMemoryL2RpcStore(
                ChainId, SecurityLevel.Validity, rocks, ownsProofs: true))
            {
                await store.PublishAsync(proof);
                await store.PublishAsync(proof);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(
                    async () => await store.PublishAsync(conflicting));
                await Assert.ThrowsExactlyAsync<InvalidDataException>(
                    async () => await store.PublishAsync(proof with { ChainId = ChainId + 1 }));
            }

            using (var rocks = new RocksDbKeyValueStore(directory))
            using (var store = new InMemoryL2RpcStore(
                ChainId, SecurityLevel.Validity, rocks, ownsProofs: true))
            {
                var stored = store.GetMessageProof(proof.Message.MessageHash);
                Assert.IsNotNull(stored);
                CollectionAssert.AreEqual(proof.Proof.ToArray(), stored.Value.ToArray());
                await store.PublishAsync(proof);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(
                    async () => await store.PublishAsync(conflicting));
                stored = store.GetMessageProof(proof.Message.MessageHash);
                Assert.IsNotNull(stored);
                CollectionAssert.AreEqual(proof.Proof.ToArray(), stored.Value.ToArray());
            }
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                try { Directory.Delete(directory, recursive: true); } catch { }
            }
        }
    }

    private static FinalizedMessageProof CreateProof()
    {
        var message = CreateMessage(1);
        return new FinalizedMessageProof
        {
            ChainId = ChainId,
            BatchNumber = 1,
            Message = message,
            MessageRoot = message.MessageHash,
            Proof = MerkleProofSerializer.Encode(new MerkleProof
            {
                Leaf = message.MessageHash,
                LeafIndex = 0,
                PathBitmap = 0,
                Siblings = [],
            }),
        };
    }

    private static FinalizedMessageProof CreateConflictingProof(FinalizedMessageProof original)
    {
        var tree = new MerkleTree([original.Message.MessageHash, CreateMessage(2).MessageHash]);
        var conflicting = original with
        {
            MessageRoot = tree.Root,
            Proof = MerkleProofSerializer.Encode(tree.GetProof(0)),
        };
        conflicting.Validate(ChainId);
        return conflicting;
    }

    private static CrossChainMessage CreateMessage(ulong nonce)
    {
        var message = new CrossChainMessage
        {
            SourceChainId = ChainId,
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
