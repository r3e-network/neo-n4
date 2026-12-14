namespace Neo.L2.Batch.UnitTests;

[TestClass]
public class UT_BatchBuilder
{
    private static BatchBlockContext SampleContext() => new()
    {
        L1FinalizedHeight = 1234,
        FirstBlockTimestamp = 1_700_000_000_000,
        LastBlockTimestamp = 1_700_000_005_000,
        SequencerCommitteeHash = UInt256.Parse("0x" + new string('1', 64)),
        Network = 0x4F454E,
    };

    private static BatchExecutionResult SampleResult() => new()
    {
        PostStateRoot = UInt256.Parse("0x" + new string('a', 64)),
        ReceiptRoot = UInt256.Parse("0x" + new string('b', 64)),
        WithdrawalRoot = UInt256.Parse("0x" + new string('c', 64)),
        L2ToL1MessageRoot = UInt256.Parse("0x" + new string('d', 64)),
        L2ToL2MessageRoot = UInt256.Parse("0x" + new string('e', 64)),
        TxRoot = UInt256.Parse("0x" + new string('f', 64)),
        GasConsumed = 999_999,
    };

    private static UInt256 Marker() => UInt256.Parse("0x" + new string('7', 64));

    private static void ClearHash(UInt256 value)
    {
        var reader = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
        value.Deserialize(ref reader);
    }

    private static void ClearAddress(UInt160 value)
    {
        var reader = new Neo.IO.MemoryReader(new byte[UInt160.Length]);
        value.Deserialize(ref reader);
    }

    private static void Overwrite(ReadOnlyMemory<byte> bytes)
        => System.Runtime.InteropServices.MemoryMarshal.AsMemory(bytes).Span.Clear();

    private static CrossChainMessage Inbox(byte[] payload)
    {
        var message = new CrossChainMessage
        {
            SourceChainId = 0,
            TargetChainId = 1001,
            Nonce = 1,
            MessageType = MessageType.Call,
            Sender = UInt160.Parse("0x" + new string('1', 40)),
            Receiver = UInt160.Parse("0x" + new string('2', 40)),
            MessageHash = new UInt256(),
            Payload = payload,
        };
        return message with { MessageHash = Neo.L2.State.MessageHasher.HashMessage(message) };
    }

    private static BatchBuilder Staged()
    {
        var forced = SampleSignedTransaction(1);
        var inbox = Inbox([3, 4]);
        var withdrawal = new WithdrawalRequest
        {
            ChainId = 1001,
            Nonce = 1,
            L2Sender = inbox.Sender,
            EmittingContract = inbox.Sender,
            L2Asset = inbox.Sender,
            L1Recipient = inbox.Receiver,
            L1Asset = inbox.Receiver,
            Amount = 10,
        };
        return new BatchBuilder(1001, 1, 100, Marker())
            .AddForcedTransaction(1, TransactionHasher.Hash(forced), forced)
            .AddBlock(100, SampleContext().FirstBlockTimestamp)
            .AddTransaction(SampleSignedTransaction(2))
            .ConsumeL1Message(inbox)
            .AddWithdrawal(withdrawal)
            .AddL2ToL1Message(inbox with { SourceChainId = 1001, TargetChainId = 0 })
            .AddL2ToL2Message(inbox with { SourceChainId = 1001, TargetChainId = 1002 })
            .WithBlockContext(SampleContext());
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(3)]
    [DataRow(17)]
    [DataRow(256)]
    public void ForcedProofs_SameCanonicalPathsForStagedAndImportedBatches(int count)
    {
        var builder = new BatchBuilder(1001, 2, 100, Marker());
        var hashes = new List<UInt256>();
        for (var i = 0; i < count; i++)
        {
            var bytes = SampleSignedTransaction((uint)i);
            var hash = TransactionHasher.Hash(bytes);
            hashes.Add(new UInt256(hash.GetSpan()));
            builder.AddForcedTransaction(7UL + (ulong)i, hash, bytes);
            ClearHash(hash);
            Overwrite(bytes);
        }
        var tail = SampleSignedTransaction(900);
        hashes.Add(TransactionHasher.Hash(tail));
        var batch = builder.AddBlock(100, SampleContext().FirstBlockTimestamp)
            .AddTransaction(tail).WithBlockContext(SampleContext()).SealArtifact();
        var tree = new Neo.L2.State.MerkleTree(hashes);
        Assert.AreEqual(count, batch.ForcedInclusions.Count);
        for (var i = 0; i < count; i++)
        {
            var proof = batch.ForcedInclusions[i];
            Assert.AreEqual(7UL + (ulong)i, proof.Nonce);
            Assert.AreEqual((uint)i, proof.LeafIndex);
            Assert.AreEqual(hashes[i], proof.TxHash);
            CollectionAssert.AreEqual(tree.GetProof(i).Siblings.ToArray(), proof.Siblings.ToArray());
        }
        var payload = batch.ToExecutionPayload();
        Assert.AreEqual(payload, ExecutionPayloadSerializer.Decode(ExecutionPayloadSerializer.Encode(payload)));
    }

    [TestMethod]
    [DataRow("leaf")]
    [DataRow("path")]
    [DataRow("index")]
    [DataRow("nonce")]
    public void ForcedProofs_RejectInconsistentExternalProofs(string field)
    {
        var first = SampleSignedTransaction(1);
        var second = SampleSignedTransaction(2);
        var batch = new BatchBuilder(1001, 2, 100, Marker())
            .AddForcedTransaction(3, TransactionHasher.Hash(first), first)
            .AddForcedTransaction(4, TransactionHasher.Hash(second), second)
            .AddBlock(100, SampleContext().FirstBlockTimestamp)
            .WithBlockContext(SampleContext()).SealArtifact();
        var proofs = batch.ForcedInclusions.ToArray();
        proofs[1] = field switch
        {
            "leaf" => proofs[1] with { TxHash = Marker() },
            "path" => proofs[1] with { Siblings = [Marker()] },
            "index" => proofs[1] with { LeafIndex = 0 },
            "nonce" => proofs[1] with { Nonce = 3 },
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        Assert.ThrowsExactly<ArgumentException>(() => new SealedBatch(
            1001, 2, 100, 100, Marker(), batch.Transactions, [], SampleContext(), proofs));
    }

    [TestMethod]
    [DataRow("inputs")]
    [DataRow("batch")]
    [DataRow("request")]
    public void Builder_CapturesBytesAddressesAndRootsWhenStaged(string source)
    {
        var data = new byte[] { 1, 2 };
        var payload = new byte[] { 3, 4 };
        var root = Marker();
        var context = SampleContext();
        var message = Inbox(payload);
        var builder = new BatchBuilder(1001, 1, 100, root)
            .AddBlock(100, context.FirstBlockTimestamp).AddTransaction(data)
            .ConsumeL1Message(message).WithBlockContext(context);
        switch (source)
        {
            case "inputs":
                Overwrite(data);
                ClearAddress(message.Sender);
                Overwrite(payload);
                ClearHash(root);
                ClearHash(context.SequencerCommitteeHash);
                break;
            case "batch":
                ClearHash(builder.Batch.PreStateRoot);
                Overwrite(builder.Batch.Transactions[0]);
                Overwrite(builder.Batch.L1MessagesConsumed[0].Payload);
                ClearHash(builder.Batch.BlockContext!.SequencerCommitteeHash);
                break;
            case "request":
                var request = builder.ToExecutionRequest();
                Overwrite(request.Transactions.Single());
                ClearAddress(request.L1MessagesConsumed.Single().Sender);
                ClearHash(request.PreStateRoot);
                ClearHash(request.BlockContext.SequencerCommitteeHash);
                break;
        }
        var sealedBatch = builder.SealArtifact();
        CollectionAssert.AreEqual(new byte[] { 1, 2 }, sealedBatch.Transactions[0].ToArray());
        Assert.AreEqual(Inbox([3, 4]), sealedBatch.L1Messages.Single());
        Assert.AreEqual(Marker(), sealedBatch.PreStateRoot);
        Assert.AreEqual(SampleContext(), sealedBatch.BlockContext);
    }

    [TestMethod]
    public void Builder_ExecutionRequestKeepsOriginalCountsAndTimeline()
    {
        var builder = Staged();
        var request = builder.ToExecutionRequest();
        builder.AddBlock(101, SampleContext().LastBlockTimestamp)
            .AddTransaction(SampleSignedTransaction(3)).ConsumeL1Message(Inbox([5]));
        Assert.AreEqual(2, request.Transactions.Count);
        Assert.AreEqual(2, request.Transactions.ToArray().Length);
        Assert.AreEqual(1, request.L1MessagesConsumed.Count);
        Assert.AreEqual(2, request.BlockTimeline.Single().TransactionCount);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = request.Transactions[2]);
        Assert.AreEqual(3, builder.SealArtifact().Transactions.Count);
    }

    [TestMethod]
    [DataRow("root")]
    [DataRow("context")]
    [DataRow("forced")]
    [DataRow("sibling")]
    [DataRow("transaction")]
    [DataRow("message")]
    [DataRow("request")]
    [DataRow("payload")]
    public void SealedBatch_PublicReadsCannotRewriteCanonicalPayload(string source)
    {
        var batch = Staged().SealArtifact();
        var expected = ExecutionPayloadSerializer.Encode(batch.ToExecutionPayload());
        switch (source)
        {
            case "root": ClearHash(batch.PreStateRoot); break;
            case "context": ClearHash(batch.BlockContext.SequencerCommitteeHash); break;
            case "forced": ClearHash(batch.ForcedInclusions.Single().TxHash); break;
            case "sibling": ClearHash(batch.ForcedInclusions[0].Siblings.Single()); break;
            case "transaction": Overwrite(batch.Transactions.First()); break;
            case "message": ClearAddress(batch.L1Messages[0].Receiver); break;
            case "request":
                var request = batch.ToExecutionRequest();
                ClearHash(request.PreStateRoot);
                Overwrite(request.L1MessagesConsumed[0].Payload);
                Overwrite(request.Transactions[0]);
                break;
            case "payload":
                var payload = batch.ToExecutionPayload();
                ClearHash(payload.BlockContext.SequencerCommitteeHash);
                ClearHash(payload.ForcedInclusions[0].TxHash);
                Overwrite(payload.Transactions[1]);
                break;
        }
        CollectionAssert.AreEqual(expected, ExecutionPayloadSerializer.Encode(batch.ToExecutionPayload()));
        Assert.AreEqual(Staged().ToExecutionRequest(), batch.ToExecutionRequest());
    }

    [TestMethod]
    public void SealedBatch_ProtectsDeclaredEffects()
    {
        var batch = Staged().SealArtifact();
        ClearAddress(batch.Withdrawals![0].L1Recipient);
        Overwrite(batch.L2ToL1Messages!.Single().Payload);
        ClearHash(batch.L2ToL2Messages![0].MessageHash);
        var expected = Staged().SealArtifact();
        Assert.AreEqual(expected.Withdrawals!.Single(), batch.Withdrawals.Single());
        Assert.AreEqual(expected.L2ToL1Messages!.Single(), batch.L2ToL1Messages!.Single());
        Assert.AreEqual(expected.L2ToL2Messages!.Single(), batch.L2ToL2Messages.Single());
    }

    [TestMethod]
    public void SealArtifact_TimelineFailureAllowsCorrectionAndRetry()
    {
        var builder = Staged().WithBlockContext(SampleContext() with
        {
            FirstBlockTimestamp = SampleContext().FirstBlockTimestamp + 1,
        });
        Assert.ThrowsExactly<InvalidOperationException>(() => builder.SealArtifact());
        Assert.IsFalse(builder.Batch.IsSealed);
        var batch = builder.WithBlockContext(SampleContext()).SealArtifact();
        Assert.AreEqual(SampleContext(), batch.BlockContext);
        Assert.ThrowsExactly<InvalidOperationException>(() => builder.WithBlockContext(SampleContext()));
    }

    [TestMethod]
    public void Commitment_RejectsMissingRootBeforeSealing()
    {
        var builder = Staged();
        var result = SampleResult() with { ReceiptRoot = null! };
        Assert.ThrowsExactly<ArgumentNullException>(() =>
            builder.Seal(result, Marker(), Marker(), ProofType.Multisig, new byte[] { 1 }));
        Assert.IsFalse(builder.Batch.IsSealed);
        Assert.AreEqual(SampleResult().ReceiptRoot,
            builder.Seal(SampleResult(), Marker(), Marker(), ProofType.Multisig, new byte[] { 1 }).ReceiptRoot);
    }

    [TestMethod]
    public void Commitment_CopiesProofAndAllRootInputs()
    {
        var result = SampleResult();
        var da = Marker();
        var inputs = Marker();
        var proof = new byte[] { 7, 8 };
        var commitment = Staged().Seal(result, da, inputs, ProofType.Multisig, proof);
        var expected = BatchSerializer.Encode(commitment);
        ClearHash(da);
        ClearHash(inputs);
        foreach (var hash in new[] { result.PostStateRoot, result.ReceiptRoot, result.WithdrawalRoot,
            result.TxRoot, result.L2ToL1MessageRoot, result.L2ToL2MessageRoot }) ClearHash(hash);
        Overwrite(proof);
        CollectionAssert.AreEqual(expected, BatchSerializer.Encode(commitment));
    }

    [TestMethod]
    public void Builder_AccumulatesBlocksTransactionsAndMessages()
    {
        var b = new BatchBuilder(1001, 7, 100, UInt256.Zero);
        b.AddBlock(101, 1_700_000_000_101).AddBlock(102, 1_700_000_000_102).AddBlock(103, 1_700_000_000_103);
        b.AddTransaction(new byte[] { 0x01, 0x02 });
        b.AddTransaction(new byte[] { 0x03 });

        Assert.AreEqual(100UL, b.Batch.FirstBlock);
        Assert.AreEqual(103UL, b.Batch.LastBlock);
        Assert.AreEqual(2, b.Batch.TransactionCount);
        Assert.AreEqual(1001U, b.Batch.ChainId);
    }

    [TestMethod]
    public void Builder_ExposesEveryAccumulatedProtocolEffect()
    {
        var message = new CrossChainMessage
        {
            SourceChainId = 1001,
            TargetChainId = 1,
            Nonce = 7,
            Sender = new UInt160(Enumerable.Repeat((byte)0x11, UInt160.Length).ToArray()),
            Receiver = new UInt160(Enumerable.Repeat((byte)0x22, UInt160.Length).ToArray()),
            MessageType = MessageType.Call,
            Payload = new byte[] { 0x33 },
            MessageHash = UInt256.Zero,
        };
        message = message with { MessageHash = Neo.L2.State.MessageHasher.HashMessage(message) };
        var withdrawal = new WithdrawalRequest
        {
            EmittingContract = message.Sender,
            L2Sender = message.Sender,
            L1Recipient = message.Receiver,
            L2Asset = new UInt160(Enumerable.Repeat((byte)0x44, UInt160.Length).ToArray()),
            L1Asset = new UInt160(Enumerable.Repeat((byte)0x55, UInt160.Length).ToArray()),
            Amount = 5,
            Nonce = 8,
            ChainId = 1001,
        };
        var preStateRoot = UInt256.Parse("0x" + new string('9', 64));
        var context = SampleContext();
        var builder = new BatchBuilder(1001, 7, 100, preStateRoot)
            .AddBlock(100, 1_700_000_000_100)
            .AddBlock(101, 1_700_000_000_101)
            .AddTransaction(new byte[] { 0xaa })
            .ConsumeL1Message(message)
            .AddWithdrawal(withdrawal)
            .AddL2ToL1Message(message)
            .AddL2ToL2Message(message)
            .WithBlockContext(context);

        Assert.AreEqual(7UL, builder.Batch.BatchNumber);
        Assert.AreEqual(preStateRoot, builder.Batch.PreStateRoot);
        Assert.AreEqual(context, builder.Batch.BlockContext);
        CollectionAssert.AreEqual(new byte[] { 0xaa }, builder.Batch.Transactions.Single().ToArray());
        Assert.AreEqual(message, builder.Batch.L1MessagesConsumed.Single());
        Assert.AreEqual(withdrawal, builder.Batch.Withdrawals.Single());
        Assert.AreEqual(message, builder.Batch.L2ToL1Messages.Single());
        Assert.AreEqual(message, builder.Batch.L2ToL2Messages.Single());
    }

    [TestMethod]
    public void Builder_RejectsOutOfOrderBlocks()
    {
        var b = new BatchBuilder(1001, 1, 100, UInt256.Zero);
        b.AddBlock(101, 1_700_000_000_101);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => b.AddBlock(99, 1_700_000_000_099));
    }

    [TestMethod]
    public void Builder_RequiresBlockContextBeforeExecutionRequest()
    {
        var b = new BatchBuilder(1001, 1, 100, UInt256.Zero);
        Assert.ThrowsExactly<InvalidOperationException>(() => b.ToExecutionRequest());
    }

    [TestMethod]
    public void Builder_ProducesExecutionRequestThenCommitment()
    {
        var b = new BatchBuilder(1001, 1, 100, UInt256.Zero);
        b.AddBlock(100, 1_700_000_000_100).AddBlock(101, 1_700_000_000_101);
        b.AddTransaction(new byte[] { 0xAA });
        b.WithBlockContext(SampleContext());

        var req = b.ToExecutionRequest();
        Assert.AreEqual(1001U, req.ChainId);
        Assert.AreEqual(1UL, req.BatchNumber);
        Assert.AreEqual(1, req.Transactions.Count);

        var commitment = b.Seal(SampleResult(), UInt256.Zero, UInt256.Zero, ProofType.Multisig, new byte[] { 0x77 });

        Assert.AreEqual(1001U, commitment.ChainId);
        Assert.AreEqual(101UL, commitment.LastBlock);
        Assert.AreEqual(ProofType.Multisig, commitment.ProofType);
        Assert.IsTrue(b.Batch.IsSealed);
    }

    [TestMethod]
    public void SealArtifact_DeepCopiesTransactionsMessagesAndContext()
    {
        var transaction = new byte[] { 0xaa, 0xbb };
        var messagePayload = new byte[] { 0x11, 0x22 };
        var messageWithoutHash = new CrossChainMessage
        {
            SourceChainId = 0,
            TargetChainId = 1001,
            Nonce = 7,
            Sender = new UInt160(new byte[UInt160.Length]),
            Receiver = new UInt160(Enumerable.Repeat((byte)1, UInt160.Length).ToArray()),
            MessageType = MessageType.Deposit,
            Payload = messagePayload,
            MessageHash = UInt256.Zero,
        };
        var message = messageWithoutHash with
        {
            MessageHash = Neo.L2.State.MessageHasher.HashMessage(messageWithoutHash),
        };
        var builder = new BatchBuilder(1001, 1, 100, UInt256.Zero)
            .AddBlock(100, 1_700_000_000_100)
            .AddTransaction(transaction)
            .ConsumeL1Message(message)
            .WithBlockContext(SampleContext());

        var sealedBatch = builder.SealArtifact();
        transaction[0] = 0xff;
        messagePayload[0] = 0xff;

        CollectionAssert.AreEqual(
            new byte[] { 0xaa, 0xbb }, sealedBatch.Transactions[0].ToArray());
        CollectionAssert.AreEqual(
            new byte[] { 0x11, 0x22 }, sealedBatch.L1Messages[0].Payload.ToArray());
        Assert.AreEqual(SampleContext(), sealedBatch.BlockContext);
        Assert.ThrowsExactly<InvalidOperationException>(
            () => builder.AddTransaction(new byte[] { 0x01 }));
    }

    [TestMethod]
    public void Builder_RejectsAddAfterSeal()
    {
        var b = new BatchBuilder(1001, 1, 100, UInt256.Zero);
        b.WithBlockContext(SampleContext());
        b.Seal(SampleResult(), UInt256.Zero, UInt256.Zero, ProofType.None, ReadOnlyMemory<byte>.Empty);
        Assert.ThrowsExactly<InvalidOperationException>(() => b.AddBlock(200, 1_700_000_000_200));
    }

    [TestMethod]
    public void AddForcedTransaction_AcceptsCanonicalTransactionId()
    {
        var serializedTx = SampleSignedTransaction(7);
        var builder = new BatchBuilder(1001, 1, 100, UInt256.Zero)
            .AddForcedTransaction(1, TransactionHasher.Hash(serializedTx), serializedTx)
            .AddBlock(100, 1_700_000_000_100)
            .WithBlockContext(SampleContext());

        Assert.AreEqual(1, builder.ForcedInclusionCount);
        var sealedBatch = builder.SealArtifact();
        Assert.AreEqual(TransactionHasher.Hash(serializedTx), sealedBatch.ForcedInclusions[0].TxHash);
    }

    [TestMethod]
    public void AddForcedTransaction_RejectsFullSerializedBytesHash()
    {
        // A witness-carrying transaction's canonical id differs from Hash256 over the full
        // serialized bytes; the L1 forced-inclusion queue and the SP1 guest both speak the
        // canonical id, so only it validates.
        var serializedTx = SampleSignedTransaction(7);
        var fullBytesHash = Neo.Cryptography.Crypto.Hash256(serializedTx.Span);
        var builder = new BatchBuilder(1001, 1, 100, UInt256.Zero);

        Assert.ThrowsExactly<InvalidOperationException>(
            () => builder.AddForcedTransaction(1, new UInt256(fullBytesHash), serializedTx));
    }

    private static ReadOnlyMemory<byte> SampleSignedTransaction(uint nonce)
    {
        var transaction = new Neo.Network.P2P.Payloads.Transaction
        {
            Nonce = nonce,
            SystemFee = 1_000_000,
            NetworkFee = 1_000_000,
            ValidUntilBlock = 1_000,
            Signers =
            [
                new Neo.Network.P2P.Payloads.Signer
                {
                    Account = UInt160.Parse("0x" + new string('a', 40)),
                    Scopes = Neo.Network.P2P.Payloads.WitnessScope.CalledByEntry,
                },
            ],
            Attributes = [],
            Script = new byte[] { 0x01 },
            Witnesses =
            [
                new Neo.Network.P2P.Payloads.Witness
                {
                    InvocationScript = Array.Empty<byte>(),
                    VerificationScript = Array.Empty<byte>(),
                },
            ],
        };
        return Neo.Extensions.IO.ISerializableExtensions.ToArray(transaction);
    }

    [TestMethod]
    public void ToCommitment_RejectsNullExecutionResult()
    {
        // Regression for iter 166: previously a null executionResult would NRE on
        // the first property access (executionResult.PostStateRoot) — confusing for the
        // operator and only surfaced AFTER _batch.Seal() had committed. The early null
        // guard surfaces the bad input before sealing so a re-attempt can succeed.
        var b = new BatchBuilder(1001, 1, 100, UInt256.Zero);
        b.WithBlockContext(SampleContext());
        Assert.ThrowsExactly<ArgumentNullException>(
            () => b.Seal(null!, UInt256.Zero, UInt256.Zero, ProofType.None, ReadOnlyMemory<byte>.Empty));
        // Batch must NOT be sealed after the failed call — confirms the guard fires
        // BEFORE _batch.Seal().
        Assert.IsFalse(b.Batch.IsSealed, "guard must fire before Seal so a retry can succeed");
    }

    [TestMethod]
    public void ToCommitment_RejectsNullDaCommitment()
    {
        var b = new BatchBuilder(1001, 1, 100, UInt256.Zero);
        b.WithBlockContext(SampleContext());
        Assert.ThrowsExactly<ArgumentNullException>(
            () => b.Seal(SampleResult(), null!, UInt256.Zero, ProofType.None, ReadOnlyMemory<byte>.Empty));
        Assert.IsFalse(b.Batch.IsSealed);
    }

    [TestMethod]
    public void ToCommitment_RejectsNullPublicInputHash()
    {
        var b = new BatchBuilder(1001, 1, 100, UInt256.Zero);
        b.WithBlockContext(SampleContext());
        Assert.ThrowsExactly<ArgumentNullException>(
            () => b.Seal(SampleResult(), UInt256.Zero, null!, ProofType.None, ReadOnlyMemory<byte>.Empty));
        Assert.IsFalse(b.Batch.IsSealed);
    }

    [TestMethod]
    public void Constructor_RejectsNullPreStateRoot()
    {
        // Pin L2Batch.cs:59. UInt256 is reference-typed; `required` only forces "must be
        // set," not "non-null." A null preStateRoot would surface only at Seal time when
        // EncodePublicInputs runs its own ThrowIfNull, attributing the failure to the
        // sealer rather than the constructor. Catch at the source.
        Assert.ThrowsExactly<ArgumentNullException>(
            () => new BatchBuilder(1001, 1, 100, null!));
    }

    [TestMethod]
    public void ConsumeL1Message_RejectsNull()
    {
        var b = new BatchBuilder(1001, 1, 100, UInt256.Zero);
        Assert.ThrowsExactly<ArgumentNullException>(() => b.ConsumeL1Message(null!));
    }

    [TestMethod]
    public void AddWithdrawal_RejectsNull()
    {
        var b = new BatchBuilder(1001, 1, 100, UInt256.Zero);
        Assert.ThrowsExactly<ArgumentNullException>(() => b.AddWithdrawal(null!));
    }

    [TestMethod]
    public void AddL2ToL1Message_RejectsNull()
    {
        var b = new BatchBuilder(1001, 1, 100, UInt256.Zero);
        Assert.ThrowsExactly<ArgumentNullException>(() => b.AddL2ToL1Message(null!));
    }

    [TestMethod]
    public void AddL2ToL2Message_RejectsNull()
    {
        var b = new BatchBuilder(1001, 1, 100, UInt256.Zero);
        Assert.ThrowsExactly<ArgumentNullException>(() => b.AddL2ToL2Message(null!));
    }

    [TestMethod]
    public void BlockTimeline_AttributesTransactionsToTheirBlocks()
    {
        // The batcher marks a block before feeding it its transactions (BatchSealer.OnBlockCommit
        // order), so transactions appended after AddBlock(n) and before AddBlock(n+1) belong to n.
        var b = new BatchBuilder(1001, 1, 100, UInt256.Zero);
        b.AddBlock(100, 1_700_000_000_100);
        b.AddTransaction(new byte[] { 0x01 });
        b.AddTransaction(new byte[] { 0x02 });
        b.AddBlock(101, 1_700_000_000_101);
        b.AddTransaction(new byte[] { 0x03 });

        var timeline = b.Batch.BlockTimeline;

        Assert.AreEqual(2, timeline.Count);
        Assert.AreEqual(100UL, timeline[0].BlockIndex);
        Assert.AreEqual(1_700_000_000_100UL, timeline[0].BlockTimestamp);
        Assert.AreEqual(2, timeline[0].TransactionCount);
        Assert.AreEqual(101UL, timeline[1].BlockIndex);
        Assert.AreEqual(1_700_000_000_101UL, timeline[1].BlockTimestamp);
        Assert.AreEqual(1, timeline[1].TransactionCount);
    }

    [TestMethod]
    public void BlockTimeline_FoldsPreBlockTransactionsIntoFirstBlockEntry()
    {
        // Forced-inclusion entries are appended before any AddBlock call; they belong to the
        // first block of the batch (the batcher drains them before marking that block), so the
        // timeline must attribute them there rather than dropping or mis-attributing them.
        var b = new BatchBuilder(1001, 1, 100, UInt256.Zero);
        b.AddTransaction(new byte[] { 0xAA });
        b.AddTransaction(new byte[] { 0xBB });
        b.AddBlock(100, 1_700_000_000_100);
        b.AddTransaction(new byte[] { 0xCC });

        var timeline = b.Batch.BlockTimeline;

        Assert.AreEqual(1, timeline.Count);
        Assert.AreEqual(100UL, timeline[0].BlockIndex);
        Assert.AreEqual(1_700_000_000_100UL, timeline[0].BlockTimestamp);
        Assert.AreEqual(3, timeline[0].TransactionCount);
    }

    [TestMethod]
    public void AddBlock_RejectsTimestampRegression()
    {
        var b = new BatchBuilder(1001, 1, 100, UInt256.Zero);
        b.AddBlock(100, 1_700_000_000_200);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => b.AddBlock(101, 1_700_000_000_100));
    }

    [TestMethod]
    public void SealedBatch_ToExecutionRequest_RequiresTimelineWhenTransactionsExist()
    {
        // Fail-closed: a sealed batch carrying transactions but no per-block attribution has
        // no honest execution header, so ToExecutionRequest must refuse it instead of falling
        // back to batch-level header values.
        var context = SampleContext();
        Assert.ThrowsExactly<InvalidOperationException>(() => new SealedBatch(
            1001, 1, 100, 100, UInt256.Zero,
            new ReadOnlyMemory<byte>[] { new byte[] { 0xAA } },
            Array.Empty<CrossChainMessage>(),
            context,
            blockTimeline: null).ToExecutionRequest());

        var timed = new SealedBatch(
            1001, 1, 100, 100, UInt256.Zero,
            new ReadOnlyMemory<byte>[] { new byte[] { 0xAA } },
            Array.Empty<CrossChainMessage>(),
            context,
            blockTimeline: new[]
            {
                new L2BatchBlock
                {
                    BlockIndex = 100,
                    BlockTimestamp = 1_700_000_000_100,
                    TransactionCount = 1,
                },
            });
        Assert.AreEqual(1, timed.ToExecutionRequest().BlockTimeline!.Count);
    }

    [TestMethod]
    public void SealArtifact_CarriesStagedMessageSide()
    {
        // The sealed batch is the batcher's hand-off artifact: a receiver must be able to
        // reconstruct what the withdrawal and message roots commit to, so everything staged
        // through AddWithdrawal / AddL2ToL1Message / AddL2ToL2Message has to survive sealing.
        var message = new CrossChainMessage
        {
            SourceChainId = 1001,
            TargetChainId = 1,
            Nonce = 7,
            Sender = new UInt160(Enumerable.Repeat((byte)0x11, UInt160.Length).ToArray()),
            Receiver = new UInt160(Enumerable.Repeat((byte)0x22, UInt160.Length).ToArray()),
            MessageType = MessageType.Call,
            Payload = new byte[] { 0x33 },
            MessageHash = UInt256.Zero,
        };
        message = message with { MessageHash = Neo.L2.State.MessageHasher.HashMessage(message) };
        var withdrawal = new WithdrawalRequest
        {
            EmittingContract = message.Sender,
            L2Sender = message.Sender,
            L1Recipient = message.Receiver,
            L2Asset = new UInt160(Enumerable.Repeat((byte)0x44, UInt160.Length).ToArray()),
            L1Asset = new UInt160(Enumerable.Repeat((byte)0x55, UInt160.Length).ToArray()),
            Amount = 5,
            Nonce = 8,
            ChainId = 1001,
        };
        var builder = new BatchBuilder(1001, 1, 100, UInt256.Zero)
            .AddBlock(100, 1_700_000_000_100)
            .AddTransaction(new byte[] { 0xaa })
            .AddWithdrawal(withdrawal)
            .AddL2ToL1Message(message)
            .AddL2ToL2Message(message)
            .WithBlockContext(SampleContext());

        var sealedBatch = builder.SealArtifact();

        Assert.AreEqual(1, sealedBatch.Withdrawals!.Count);
        Assert.AreEqual(withdrawal, sealedBatch.Withdrawals[0]);
        Assert.AreEqual(message, sealedBatch.L2ToL1Messages!.Single());
        Assert.AreEqual(message, sealedBatch.L2ToL2Messages!.Single());
    }

    [TestMethod]
    public void SealArtifact_MessageSideIsDeepCopied()
    {
        var payload = new byte[] { 0x11, 0x22 };
        var messageWithoutHash = new CrossChainMessage
        {
            SourceChainId = 1001,
            TargetChainId = 1,
            Nonce = 7,
            Sender = new UInt160(new byte[UInt160.Length]),
            Receiver = new UInt160(Enumerable.Repeat((byte)1, UInt160.Length).ToArray()),
            MessageType = MessageType.Call,
            Payload = payload,
            MessageHash = UInt256.Zero,
        };
        var message = messageWithoutHash with
        {
            MessageHash = Neo.L2.State.MessageHasher.HashMessage(messageWithoutHash),
        };
        var builder = new BatchBuilder(1001, 1, 100, UInt256.Zero)
            .AddBlock(100, 1_700_000_000_100)
            .AddL2ToL1Message(message)
            .WithBlockContext(SampleContext());

        var sealedBatch = builder.SealArtifact();
        payload[0] = 0xff;

        CollectionAssert.AreEqual(
            new byte[] { 0x11, 0x22 }, sealedBatch.L2ToL1Messages![0].Payload.ToArray());
    }

    [TestMethod]
    public void SealedBatch_MessageSideDefaultsToAbsent()
    {
        // Payload-decoded instances cannot re-derive the message side, so the constructor
        // leaves it null rather than inventing empty lists — the same convention as the
        // block timeline.
        var sealedBatch = new SealedBatch(
            1001, 1, 100, 100, UInt256.Zero,
            Array.Empty<ReadOnlyMemory<byte>>(),
            Array.Empty<CrossChainMessage>(),
            SampleContext());

        Assert.IsNull(sealedBatch.Withdrawals);
        Assert.IsNull(sealedBatch.L2ToL1Messages);
        Assert.IsNull(sealedBatch.L2ToL2Messages);
    }

    [TestMethod]
    public void Batch_AddBlock_RejectsDuplicateLastBlockOnceNonEmpty()
    {
        var builder = new BatchBuilder(1001, 1, 100, UInt256.Zero);
        builder.AddBlock(100, 1_000);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => builder.AddBlock(100, 1_001));
    }
}
