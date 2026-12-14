using Neo.L2.Settlement.Rpc;
using Neo.L2.State;
using Neo.L2.Persistence;

namespace Neo.L2.Messaging.UnitTests;

[TestClass]
public sealed class UT_FinalizedMessageProofSink
{
    private const uint ChainId = 1001;

    private static FinalizedMessageProof[] ProofBatch(int count = 3)
    {
        var messages = Enumerable.Range(1, count).Select(i => CreateMessage(ChainId, (ulong)i)).ToArray();
        var tree = new MerkleTree(messages.Select(m => m.MessageHash).ToArray());
        return messages.Select((message, i) => new FinalizedMessageProof
        {
            ChainId = ChainId,
            BatchNumber = 1,
            Message = message,
            MessageRoot = tree.Root,
            Proof = MerkleProofSerializer.Encode(tree.GetProof(i)),
        }).ToArray();
    }

    private sealed class OnProofRead(ReadOnlyMemory<byte> source, Action callback) : System.Buffers.MemoryManager<byte>
    {
        private readonly byte[] _bytes = source.ToArray();
        private bool _read;
        public ReadOnlyMemory<byte> View => CreateMemory(_bytes.Length);
        public override Span<byte> GetSpan()
        {
            if (!_read)
            {
                _read = true;
                callback();
            }
            return _bytes;
        }
        public override System.Buffers.MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
    }

    [TestMethod]
    public async Task RouterBatch_NonAtomicStoreRejectsMultipleBeforeWritingButSupportsSingleton()
    {
        using var backend = new UT_RpcMessageRouterEventScanner.InterruptibleStore();
        using var router = new InMemoryMessageRouter(null, null, backend);
        var many = ProofBatch();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await router.PublishMessageProofsAsync(ChainId, 1, many[0].MessageRoot, many));
        Assert.AreEqual(0L, backend.Count);
        var single = CreateProof(ChainId);
        await router.PublishMessageProofsAsync(ChainId, 1, single.MessageRoot, [single]);
        await router.PublishMessageProofsAsync(ChainId, 1, single.MessageRoot, [single]);
        Assert.AreEqual(1L, backend.Count);
        CollectionAssert.AreEqual(single.Proof.ToArray(), backend.Get(single.Message.MessageHash.GetSpan()));
    }

    [TestMethod]
    public async Task RouterBatch_SingletonRejectsPartialTreeWrongHeightAndLateCancellation()
    {
        using var router = new InMemoryMessageRouter();
        var partial = ProofBatch()[0];
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await router.PublishMessageProofsAsync(ChainId, 1, partial.MessageRoot, [partial]));
        var single = CreateProof(ChainId);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await router.PublishMessageProofsAsync(ChainId, 2, single.MessageRoot, [single]));
        using var cancelled = new CancellationTokenSource();
        using var interrupt = new OnProofRead(single.Proof, cancelled.Cancel);
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () =>
            await router.PublishMessageProofsAsync(ChainId, 1, single.MessageRoot,
                [single with { Proof = interrupt.View }], cancelled.Token));
        Assert.IsNull(await router.GetMessageProofAsync(single.Message.MessageHash));
    }

    [TestMethod]
    [DataRow("chain")]
    [DataRow("zero-height")]
    [DataRow("wrong-height")]
    [DataRow("root")]
    [DataRow("missing")]
    [DataRow("order")]
    [DataRow("last")]
    [DataRow("duplicate")]
    [DataRow("empty")]
    public async Task RouterBatch_InvalidSetLeavesNoProof(string fault)
    {
        using var backend = new InMemoryKeyValueStore();
        using var router = new InMemoryMessageRouter(null, null, backend);
        var proofs = ProofBatch();
        var root = proofs[0].MessageRoot;
        var chain = ChainId;
        var number = 1UL;
        switch (fault)
        {
            case "chain": chain++; break;
            case "zero-height": number = 0; break;
            case "wrong-height": proofs[^1] = proofs[^1] with { BatchNumber = 2 }; break;
            case "root": root = UInt256.Zero; break;
            case "missing": proofs = proofs[..^1]; break;
            case "order": (proofs[1], proofs[2]) = (proofs[2], proofs[1]); break;
            case "last": proofs[^1] = proofs[^1] with { Proof = new byte[7] }; break;
            case "duplicate":
                var tree = new MerkleTree([proofs[0].Message.MessageHash, proofs[0].Message.MessageHash]);
                root = tree.Root;
                proofs = Enumerable.Range(0, 2).Select(i => proofs[0] with
                {
                    MessageRoot = root,
                    Proof = MerkleProofSerializer.Encode(tree.GetProof(i)),
                }).ToArray();
                break;
            case "empty": proofs = []; break;
        }
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await router.PublishMessageProofsAsync(chain, number, root, proofs));
        Assert.AreEqual(0L, backend.Count);
    }

    [TestMethod]
    public async Task RouterBatch_CancelledDuringValidationDoesNotWrite()
    {
        using var backend = new InMemoryKeyValueStore();
        using var router = new InMemoryMessageRouter(null, null, backend);
        using var cancelled = new CancellationTokenSource();
        var proofs = ProofBatch();
        using var cancel = new OnProofRead(proofs[^1].Proof, cancelled.Cancel);
        proofs[^1] = proofs[^1] with { Proof = cancel.View };
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () =>
            await router.PublishMessageProofsAsync(ChainId, 1, proofs[0].MessageRoot, proofs, cancelled.Token));
        Assert.AreEqual(0L, backend.Count);
    }

    [TestMethod]
    public async Task RouterBatch_EmptyAndSingleRespectConfiguredChainAndExistingImports()
    {
        using var backend = new InMemoryKeyValueStore();
        using var rpc = new JsonRpcClient("http://l1.example:30332");
        using var router = new RpcMessageRouter(rpc, new UInt160(Enumerable.Repeat((byte)0xAA, 20).ToArray()),
            ChainId, [], backend, ownsFinalized: false);
        var proof = CreateProof(ChainId);
        await router.PublishMessageProofsAsync(ChainId, 1, UInt256.Zero, []);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await router.PublishMessageProofsAsync(ChainId + 1, 1, UInt256.Zero, []));
        var other = CreateProof(ChainId + 1);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await router.PublishMessageProofsAsync(ChainId + 1, 1, other.MessageRoot, [other]));
        Assert.AreEqual(0L, backend.Count);
        await router.PublishMessageProofsAsync(ChainId, 1, proof.MessageRoot, [proof]);
        await router.PublishAsync(proof);
        router.RecordFinalizedProof(proof.Message.MessageHash, proof.Proof);
        var batch = ProofBatch();
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await router.PublishMessageProofsAsync(ChainId, 1, batch[0].MessageRoot, batch));
        Assert.AreEqual(1L, backend.Count);
        CollectionAssert.AreEqual(proof.Proof.ToArray(), backend.Get(proof.Message.MessageHash.GetSpan()));
    }

    [TestMethod]
    public async Task RouterBatch_RocksDbRetryRepairsLegacySubsetAndRollbackSurvivesRestart()
    {
        var directory = Directory.CreateTempSubdirectory("neo-router-batch-");
        var proofs = ProofBatch(7);
        var root = proofs[0].MessageRoot;
        try
        {
            using (var db = new RocksDbKeyValueStore(directory.FullName))
            using (var local = new InMemoryMessageRouter(null, null, db))
            {
                await local.PublishAsync(proofs[2]);
                await local.PublishMessageProofsAsync(ChainId, 1, root, proofs);
                await local.PublishMessageProofsAsync(ChainId, 1, root, proofs);
                Assert.AreEqual((long)proofs.Length, db.Count);
            }
            using (var db = new RocksDbKeyValueStore(directory.FullName))
            using (var rpc = new JsonRpcClient("http://l1.example:30332"))
            using (var remote = new RpcMessageRouter(rpc, new UInt160(Enumerable.Repeat((byte)0xAA, 20).ToArray()),
                ChainId, [], db, ownsFinalized: false))
            {
                foreach (var proof in proofs)
                {
                    var stored = await remote.GetMessageProofAsync(proof.Message.MessageHash);
                    Assert.IsNotNull(stored);
                    CollectionAssert.AreEqual(proof.Proof.ToArray(), stored.Value.ToArray());
                }
                ((IRevertibleMessageProofSink)remote).RevertMessageProofs(ChainId, proofs);
            }
            using var check = RocksDbKeyValueStore.OpenReadOnly(directory.FullName);
            Assert.AreEqual(0L, check.Count);
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task RouterBatch_ConcurrentConflictingTreesCommitOnlyOneCompleteSet()
    {
        using var backend = new InMemoryKeyValueStore();
        using var a = new InMemoryMessageRouter(null, null, backend);
        using var b = new InMemoryMessageRouter(null, null, backend);
        var shortTree = ProofBatch(3);
        var longTree = ProofBatch(5);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = Enumerable.Range(0, 32).Select(async i =>
        {
            var router = i % 2 == 0 ? a : b;
            var proofs = i % 4 < 2 ? shortTree : longTree;
            await start.Task;
            try
            {
                await router.PublishMessageProofsAsync(ChainId, 1, proofs[0].MessageRoot, proofs);
                return true;
            }
            catch (InvalidDataException) { return false; }
        }).ToArray();
        start.SetResult();
        var results = await Task.WhenAll(requests);
        var selected = results[0] ? shortTree : longTree;
        Assert.AreEqual((long)selected.Length, backend.Count);
        for (int i = 0; i < results.Length; i++)
            Assert.AreEqual(i % 4 < 2 ? results[0] : !results[0], results[i]);
        foreach (var proof in selected)
            CollectionAssert.AreEqual(proof.Proof.ToArray(), backend.Get(proof.Message.MessageHash.GetSpan()));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void RouterBatch_RollbackDetectsConcurrentRepairOfAbsentKey(bool remote, bool hadOtherProof)
    {
        using var backend = new InMemoryKeyValueStore();
        using var rpc = new JsonRpcClient("http://l1.example:30332");
        using var local = new InMemoryMessageRouter(null, null, backend);
        using var network = new RpcMessageRouter(rpc, new UInt160(Enumerable.Repeat((byte)0xAA, 20).ToArray()),
            ChainId, [], backend, ownsFinalized: false);
        IRevertibleMessageProofSink sink = remote ? network : local;
        var proofs = ProofBatch(2);
        var first = proofs[0].Message.MessageHash;
        var second = proofs[1].Message.MessageHash;
        if (hadOtherProof) backend.Put(second.GetSpan(), proofs[1].Proof.Span);
        using var repair = new OnProofRead(proofs[1].Proof, () => backend.Put(first.GetSpan(), proofs[0].Proof.Span));
        Assert.ThrowsExactly<InvalidOperationException>(() => sink.RevertMessageProofs(ChainId,
            [proofs[0], proofs[1] with { Proof = repair.View }]));
        Assert.IsNotNull(backend.Get(first.GetSpan()));
        Assert.AreEqual(hadOtherProof, backend.Get(second.GetSpan()) is not null);
        sink.RevertMessageProofs(ChainId, proofs);
        sink.RevertMessageProofs(ChainId, proofs);
        Assert.IsNull(backend.Get(first.GetSpan()));
        Assert.IsNull(backend.Get(second.GetSpan()));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ProofWrites_RawRouterImportsCannotReplacePublishedProofs(bool remote)
    {
        using var rpc = new JsonRpcClient("http://l1.example:30332");
        using var local = new InMemoryMessageRouter();
        using var network = new RpcMessageRouter(rpc, new UInt160(Enumerable.Repeat((byte)0xAA, 20).ToArray()), ChainId, []);
        IFinalizedMessageProofSink sink = remote ? network : local;
        IMessageRouter reader = remote ? network : local;
        Action<UInt256, ReadOnlyMemory<byte>> record = remote ? network.RecordFinalizedProof : local.RecordFinalized;
        var proof = CreateProof(ChainId);
        var hash = proof.Message.MessageHash;
        await sink.PublishAsync(proof);
        record(hash, proof.Proof);
        Assert.ThrowsExactly<InvalidDataException>(() => record(hash, CreateProofWithSibling(proof).Proof));
        var stored = await reader.GetMessageProofAsync(hash);
        Assert.IsNotNull(stored);
        CollectionAssert.AreEqual(proof.Proof.ToArray(), stored.Value.ToArray());
    }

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
    public async Task Rpc_RetractsOnlyMatchingProofsAndAcceptsReplay()
    {
        using var rpc = new JsonRpcClient("http://l1.example:30332");
        using var router = new RpcMessageRouter(
            rpc, new UInt160(Enumerable.Repeat((byte)0xAA, 20).ToArray()), ChainId, []);
        var proof = CreateProof(ChainId);
        await router.PublishAsync(proof);
        var sink = (IRevertibleMessageProofSink)router;
        Assert.ThrowsExactly<InvalidDataException>(() => sink.RevertMessageProofs(ChainId + 1, [proof]));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            sink.RevertMessageProofs(ChainId, [CreateProofWithSibling(proof)]));
        Assert.IsNotNull(await router.GetMessageProofAsync(proof.Message.MessageHash));
        sink.RevertMessageProofs(ChainId, [proof]);
        sink.RevertMessageProofs(ChainId, [proof]);
        Assert.IsNull(await router.GetMessageProofAsync(proof.Message.MessageHash));
        await router.PublishAsync(CreateProofWithSibling(proof));
        Assert.IsNotNull(await router.GetMessageProofAsync(proof.Message.MessageHash));
    }

    [TestMethod]
    [DataRow("sender")]
    [DataRow("receiver")]
    [DataRow("nonce")]
    public async Task Publish_RejectsInvalidIdentityEvenWithMatchingRoot(string field)
    {
        var valid = CreateProof(ChainId);
        var message = field switch
        {
            "sender" => valid.Message with { Sender = UInt160.Zero },
            "receiver" => valid.Message with { Receiver = UInt160.Zero },
            _ => valid.Message with { Nonce = 0 },
        };
        message = message with { MessageHash = MessageHasher.HashMessage(message) };
        var tree = new MerkleTree([message.MessageHash]);
        var invalid = valid with
        {
            Message = message,
            MessageRoot = tree.Root,
            Proof = MerkleProofSerializer.Encode(tree.GetProof(0)),
        };
        using var router = new InMemoryMessageRouter();
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => router.PublishAsync(invalid).AsTask());
        Assert.IsNull(await router.GetMessageProofAsync(message.MessageHash));
        await router.PublishAsync(valid);
        Assert.IsNotNull(await router.GetMessageProofAsync(valid.Message.MessageHash));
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
