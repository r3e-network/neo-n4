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
