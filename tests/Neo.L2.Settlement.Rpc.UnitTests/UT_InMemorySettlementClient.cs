using Neo.L2.Batch;

namespace Neo.L2.Settlement.Rpc.UnitTests;

/// <summary>
/// Tests for <see cref="InMemorySettlementClient"/> — the in-process
/// <see cref="ISettlementClient"/> implementation used by tests + devnet runners.
/// Pins the lifecycle-state machine, idempotency rules, and monotonic canonical-
/// state-root behavior.
/// </summary>
[TestClass]
public class UT_InMemorySettlementClient
{
    private static L2BatchCommitment Mk(uint chainId, ulong batchNumber, byte postRootSeed = 0x01) => new()
    {
        ChainId = chainId,
        BatchNumber = batchNumber,
        FirstBlock = batchNumber * 10,
        LastBlock = batchNumber * 10 + 9,
        PreStateRoot = UInt256.Zero,
        PostStateRoot = MakeUInt256(postRootSeed),
        TxRoot = UInt256.Zero,
        ReceiptRoot = UInt256.Zero,
        WithdrawalRoot = UInt256.Zero,
        L2ToL1MessageRoot = UInt256.Zero,
        L2ToL2MessageRoot = UInt256.Zero,
        DACommitment = UInt256.Zero,
        PublicInputHash = UInt256.Zero,
        ProofType = ProofType.None,
        Proof = ReadOnlyMemory<byte>.Empty,
    };

    private static UInt256 MakeUInt256(byte seed)
    {
        var bytes = new byte[32];
        bytes[0] = seed;
        return new UInt256(bytes);
    }

    private static PublicInputs SamplePublicInputs() => new()
    {
        ChainId = 1001,
        ForcedQueueBinding = ForcedQueueBinding.Compute(1001, 0, []),
        BatchNumber = 1,
        FirstBlock = 10,
        LastBlock = 12,
        PreStateRoot = UInt256.Zero,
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

    [TestMethod]
    [DataRow("input")]
    [DataRow("commitment")]
    [DataRow("canonical")]
    [DataRow("transaction")]
    [DataRow("restored")]
    public async Task SettlementRead_MemoryOwnsCommitmentAndIndexValues(string target)
    {
        var client = new InMemorySettlementClient();
        var batch = Mk(1001, 1) with { PreStateRoot = MakeUInt256(41), PostStateRoot = MakeUInt256(42) };
        var expected = BatchSerializer.Decode(BatchSerializer.Encode(batch));
        var id = await client.SubmitAndFinalizeBatchAsync(batch, SamplePublicInputs());
        var originalId = new UInt256(id.GetSpan());
        var commitment = await client.GetBatchCommitmentAsync(1001, 1);
        var root = await client.GetCanonicalStateRootAsync(1001);
        var selected = target switch
        {
            "input" => batch.PostStateRoot,
            "commitment" => commitment.PostStateRoot,
            "canonical" => root,
            "transaction" => id,
            _ => commitment.PreStateRoot,
        };
        var reader = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
        selected.Deserialize(ref reader);
        if (target == "restored")
        {
            client.AdvanceStatus(1001, 1, BatchStatus.Reverted);
            Assert.AreEqual(expected.PreStateRoot, await client.GetCanonicalStateRootAsync(1001));
            return;
        }
        Assert.AreEqual(expected.PostStateRoot, await client.GetCanonicalStateRootAsync(1001));
        Assert.AreEqual(expected, await client.GetBatchCommitmentAsync(1001, 1));
        Assert.AreEqual(SettlementTransactionStatus.Confirmed, await client.GetTransactionStatusAsync(originalId));
        Assert.AreEqual(originalId, await client.SubmitAndFinalizeBatchAsync(expected, SamplePublicInputs()));
    }

    [TestMethod]
    public async Task SubmitAndFinalize_ConcurrentRetriesReturnOneStableTransaction()
    {
        var client = new InMemorySettlementClient();
        var commitment = Mk(1001, 1);
        var inputs = SamplePublicInputs();
        var attempts = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(async () =>
            await client.SubmitAndFinalizeBatchAsync(commitment, inputs))));
        Assert.AreEqual(1, attempts.Distinct().Count());
        Assert.AreEqual(1, client.BatchCount);
        Assert.AreEqual(BatchStatus.Finalized, await client.GetBatchStatusAsync(1001, 1));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await client.SubmitAndFinalizeBatchAsync(Mk(1001, 1, 2), inputs));
    }

    [TestMethod]
    public async Task Submit_ReusesRevertedHeightWithNewDeadlineAndTransaction()
    {
        long now = 100;
        var client = new InMemorySettlementClient(() => now) { ChallengeWindowSeconds = 10 };
        var original = Mk(1001, 1);
        var tx = await client.SubmitBatchAsync(original, SamplePublicInputs());
        client.AdvanceStatus(1001, 1, BatchStatus.Reverted);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await client.GetBatchCommitmentAsync(1001, 1));
        now += 20;
        var replacement = await client.SubmitBatchAsync(original, SamplePublicInputs());
        Assert.AreNotEqual(tx, replacement);
        Assert.AreEqual(replacement, await client.SubmitBatchAsync(original, SamplePublicInputs()));
        Assert.AreEqual(SettlementTransactionStatus.Reverted, await client.GetTransactionStatusAsync(tx));
        Assert.AreEqual(SettlementTransactionStatus.Confirmed, await client.GetTransactionStatusAsync(replacement));
        client.AdvanceStatus(1001, 1, BatchStatus.Challengeable);
        Assert.IsFalse(await client.IsWindowExpiredAsync(1001, 1));
        now += 11;
        Assert.IsTrue(await client.IsWindowExpiredAsync(1001, 1));
        client.AdvanceStatus(1001, 1, BatchStatus.Reverted);
        await client.SubmitAndFinalizeBatchAsync(Mk(1001, 1, 2), SamplePublicInputs());
        Assert.AreEqual(MakeUInt256(2), await client.GetCanonicalStateRootAsync(1001));
        Assert.AreEqual(1, client.BatchCount);
    }

    [TestMethod]
    public async Task AdvanceStatus_OnlyRevertsFinalizedTipAfterPendingSuccessorIsRemoved()
    {
        var client = new InMemorySettlementClient();
        var first = Mk(1001, 1);
        await client.SubmitAndFinalizeBatchAsync(first, SamplePublicInputs());
        var second = Mk(1001, 2, 2) with { PreStateRoot = first.PostStateRoot };
        var secondTx = await client.SubmitAndFinalizeBatchAsync(second, SamplePublicInputs());
        await client.SubmitBatchAsync(Mk(1001, 3, 3), SamplePublicInputs());
        Assert.ThrowsExactly<InvalidOperationException>(() => client.AdvanceStatus(1001, 1, BatchStatus.Reverted));
        Assert.ThrowsExactly<InvalidOperationException>(() => client.AdvanceStatus(1001, 2, BatchStatus.Reverted));
        client.AdvanceStatus(1001, 3, BatchStatus.Reverted);
        client.AdvanceStatus(1001, 2, BatchStatus.Reverted);
        Assert.AreEqual(SettlementTransactionStatus.Confirmed, await client.GetTransactionStatusAsync(secondTx));
        Assert.AreEqual(first.PostStateRoot, await client.GetCanonicalStateRootAsync(1001));
        await client.SubmitAndFinalizeBatchAsync(second with { PostStateRoot = MakeUInt256(4) }, SamplePublicInputs());
        Assert.AreEqual(MakeUInt256(4), await client.GetCanonicalStateRootAsync(1001));
        client.AdvanceStatus(1001, 2, BatchStatus.Reverted);
        client.AdvanceStatus(1001, 1, BatchStatus.Reverted);
        Assert.AreEqual(first.PreStateRoot, await client.GetCanonicalStateRootAsync(1001));
    }

    [TestMethod]
    public async Task Window_DeadlineDoesNotWrapAtUInt32Boundary()
    {
        long now = uint.MaxValue - 1;
        var client = new InMemorySettlementClient(() => now) { ChallengeWindowSeconds = 10 };
        await client.SubmitBatchAsync(Mk(1001, 1), SamplePublicInputs());
        client.AdvanceStatus(1001, 1, BatchStatus.Challengeable);
        now += 10;
        Assert.IsFalse(await client.IsWindowExpiredAsync(1001, 1));
        now++;
        Assert.IsTrue(await client.IsWindowExpiredAsync(1001, 1));
    }

    [TestMethod]
    public async Task Submit_SnapshotsProofBytesBeforeRecordingTheCommitment()
    {
        var client = new InMemorySettlementClient();
        byte[] bytes = [1, 2, 3];
        var commitment = Mk(1001, 1) with { Proof = bytes, ProofType = ProofType.Zk };
        var hash = await client.SubmitBatchAsync(commitment, SamplePublicInputs());
        bytes[0] = 5;
        var stored = await client.GetBatchCommitmentAsync(1001, 1);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, stored.Proof.ToArray());
        Assert.AreEqual(hash, await client.SubmitBatchAsync(stored, SamplePublicInputs()));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await client.SubmitBatchAsync(commitment, SamplePublicInputs()));
    }

    [TestMethod]
    public async Task Window_DeadlineOverflowLeavesNoPartialSubmission()
    {
        var client = new InMemorySettlementClient(() => long.MaxValue);
        await Assert.ThrowsExactlyAsync<OverflowException>(async () =>
            await client.SubmitBatchAsync(Mk(1001, 1), SamplePublicInputs()));
        Assert.AreEqual(0, client.BatchCount);
        Assert.AreEqual(BatchStatus.Unknown, await client.GetBatchStatusAsync(1001, 1));
    }

    [TestMethod]
    public async Task Submit_RecordsBatchAsPending()
    {
        var client = new InMemorySettlementClient();
        var tx = await client.SubmitBatchAsync(Mk(1001, 1), SamplePublicInputs());
        Assert.AreNotEqual(UInt256.Zero, tx);
        Assert.AreEqual(BatchStatus.Pending, await client.GetBatchStatusAsync(1001, 1));
        Assert.AreEqual(1, client.BatchCount);
    }

    [TestMethod]
    public async Task Submit_TxHashIsDeterministic()
    {
        // Same commitment → same tx hash. Pinned because tests rely on this for
        // round-trip checks; if the hash were random a test couldn't predict it.
        var client = new InMemorySettlementClient();
        var c = Mk(1001, 1);
        var tx1 = await client.SubmitBatchAsync(c, SamplePublicInputs());
        var tx2 = await client.SubmitBatchAsync(c, SamplePublicInputs());
        Assert.AreEqual(tx1, tx2, "idempotent re-submission must return the same tx hash");
        Assert.AreEqual(1, client.BatchCount, "idempotent re-submission must not double-count");
    }

    [TestMethod]
    public async Task TransactionStatus_TracksConfirmedAndRevertedLifecycle()
    {
        var client = new InMemorySettlementClient();
        var transactionHash = await client.SubmitBatchAsync(Mk(1001, 1), SamplePublicInputs());
        Assert.AreEqual(
            SettlementTransactionStatus.Confirmed,
            await client.GetTransactionStatusAsync(transactionHash));

        client.AdvanceStatus(1001, 1, BatchStatus.Reverted);
        Assert.AreEqual(
            SettlementTransactionStatus.Reverted,
            await client.GetTransactionStatusAsync(transactionHash));
        Assert.AreEqual(
            SettlementTransactionStatus.Unknown,
            await client.GetTransactionStatusAsync(MakeUInt256(0xee)));
    }

    [TestMethod]
    public async Task Submit_RejectsBatchNumberReuseWithDifferentCommitment()
    {
        var client = new InMemorySettlementClient();
        await client.SubmitBatchAsync(Mk(1001, 1, postRootSeed: 0x01), SamplePublicInputs());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await client.SubmitBatchAsync(Mk(1001, 1, postRootSeed: 0x02), SamplePublicInputs()));
    }

    [TestMethod]
    public async Task GetBatchStatus_UnknownReturnsUnknown()
    {
        var client = new InMemorySettlementClient();
        Assert.AreEqual(BatchStatus.Unknown, await client.GetBatchStatusAsync(1001, 99));
    }

    [TestMethod]
    public async Task GetCanonicalStateRoot_DefaultsToZero()
    {
        var client = new InMemorySettlementClient();
        Assert.AreEqual(UInt256.Zero, await client.GetCanonicalStateRootAsync(1001));
    }

    [TestMethod]
    public async Task AdvanceStatus_PendingToChallengeable()
    {
        var client = new InMemorySettlementClient();
        await client.SubmitBatchAsync(Mk(1001, 1), SamplePublicInputs());
        client.AdvanceStatus(1001, 1, BatchStatus.Challengeable);
        Assert.AreEqual(BatchStatus.Challengeable, await client.GetBatchStatusAsync(1001, 1));
    }

    [TestMethod]
    public async Task AdvanceStatus_PendingToFinalized_BumpsCanonicalRoot()
    {
        var client = new InMemorySettlementClient();
        await client.SubmitBatchAsync(Mk(1001, 1, postRootSeed: 0x05), SamplePublicInputs());
        client.AdvanceStatus(1001, 1, BatchStatus.Finalized);
        Assert.AreEqual(MakeUInt256(0x05), await client.GetCanonicalStateRootAsync(1001));
    }

    [TestMethod]
    public async Task AdvanceStatus_ChallengeableToFinalized()
    {
        var client = new InMemorySettlementClient();
        await client.SubmitBatchAsync(Mk(1001, 1, postRootSeed: 0x07), SamplePublicInputs());
        client.AdvanceStatus(1001, 1, BatchStatus.Challengeable);
        client.AdvanceStatus(1001, 1, BatchStatus.Finalized);
        Assert.AreEqual(BatchStatus.Finalized, await client.GetBatchStatusAsync(1001, 1));
        Assert.AreEqual(MakeUInt256(0x07), await client.GetCanonicalStateRootAsync(1001));
    }

    [TestMethod]
    public async Task AdvanceStatus_PendingToReverted()
    {
        var client = new InMemorySettlementClient();
        await client.SubmitBatchAsync(Mk(1001, 1), SamplePublicInputs());
        client.AdvanceStatus(1001, 1, BatchStatus.Reverted);
        Assert.AreEqual(BatchStatus.Reverted, await client.GetBatchStatusAsync(1001, 1));
        // Reverted does NOT update canonical root.
        Assert.AreEqual(UInt256.Zero, await client.GetCanonicalStateRootAsync(1001));
    }

    [TestMethod]
    public async Task AdvanceStatus_ChallengeableToReverted()
    {
        var client = new InMemorySettlementClient();
        await client.SubmitBatchAsync(Mk(1001, 1), SamplePublicInputs());
        client.AdvanceStatus(1001, 1, BatchStatus.Challengeable);
        client.AdvanceStatus(1001, 1, BatchStatus.Reverted);
        Assert.AreEqual(BatchStatus.Reverted, await client.GetBatchStatusAsync(1001, 1));
    }

    [TestMethod]
    public async Task AdvanceStatus_RejectsFinalizedToPending()
    {
        // Pin the lifecycle invariant: once finalized, can't go back.
        var client = new InMemorySettlementClient();
        await client.SubmitBatchAsync(Mk(1001, 1), SamplePublicInputs());
        client.AdvanceStatus(1001, 1, BatchStatus.Finalized);
        Assert.ThrowsExactly<InvalidOperationException>(
            () => client.AdvanceStatus(1001, 1, BatchStatus.Pending));
    }

    [TestMethod]
    public async Task AdvanceStatus_RejectsRevertedToFinalized()
    {
        var client = new InMemorySettlementClient();
        await client.SubmitBatchAsync(Mk(1001, 1), SamplePublicInputs());
        client.AdvanceStatus(1001, 1, BatchStatus.Reverted);
        Assert.ThrowsExactly<InvalidOperationException>(
            () => client.AdvanceStatus(1001, 1, BatchStatus.Finalized));
    }

    [TestMethod]
    public void AdvanceStatus_RejectsUnknownBatch()
    {
        var client = new InMemorySettlementClient();
        Assert.ThrowsExactly<InvalidOperationException>(
            () => client.AdvanceStatus(1001, 99, BatchStatus.Finalized));
    }

    [TestMethod]
    public async Task AdvanceStatus_OutOfOrderFinalize_DoesNotRegressCanonicalRoot()
    {
        // Pin iter-203 monotonicity rule. Finalizing batch 5 then finalizing batch 3
        // must NOT revert the canonical root to batch 3's value.
        var client = new InMemorySettlementClient();
        await client.SubmitBatchAsync(Mk(1001, 3, postRootSeed: 0x03), SamplePublicInputs());
        await client.SubmitBatchAsync(Mk(1001, 5, postRootSeed: 0x05), SamplePublicInputs());

        client.AdvanceStatus(1001, 5, BatchStatus.Finalized);
        Assert.AreEqual(MakeUInt256(0x05), await client.GetCanonicalStateRootAsync(1001));

        client.AdvanceStatus(1001, 3, BatchStatus.Finalized);
        Assert.AreEqual(MakeUInt256(0x05), await client.GetCanonicalStateRootAsync(1001),
            "out-of-order Finalize must not regress the canonical state root to a lower batch");
    }

    [TestMethod]
    public async Task SubmitBatchAsync_RejectsNullCommitment()
    {
        var client = new InMemorySettlementClient();
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(
            async () => await client.SubmitBatchAsync(null!, SamplePublicInputs()));
    }

    [TestMethod]
    public async Task SubmitBatchAsync_RejectsNullPublicInputs()
    {
        var client = new InMemorySettlementClient();
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(
            async () => await client.SubmitBatchAsync(Mk(1001, 1), null!));
    }

    [TestMethod]
    public async Task PerChainState_Independent()
    {
        // Submitting on chain 1001 must not affect chain 2002.
        var client = new InMemorySettlementClient();
        await client.SubmitBatchAsync(Mk(1001, 1, postRootSeed: 0x11), SamplePublicInputs());
        client.AdvanceStatus(1001, 1, BatchStatus.Finalized);

        Assert.AreEqual(MakeUInt256(0x11), await client.GetCanonicalStateRootAsync(1001));
        Assert.AreEqual(UInt256.Zero, await client.GetCanonicalStateRootAsync(2002),
            "other chains must not pick up state from chain 1001");
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(60)]
    [DataRow(61)]
    public async Task PendingFinality_ExpiryCannotPromotePendingWithoutAWindow(int elapsed)
    {
        long now = 1_700_000_000;
        var client = new InMemorySettlementClient(() => now) { ChallengeWindowSeconds = 60 };
        await client.SubmitBatchAsync(Mk(1001, 1), SamplePublicInputs());
        now += elapsed;
        Assert.IsFalse(await client.IsWindowExpiredAsync(1001, 1));
        await client.FinalizeIfPastWindowAsync(1001, 1);
        Assert.AreEqual(BatchStatus.Pending, await client.GetBatchStatusAsync(1001, 1));
        Assert.AreEqual(UInt256.Zero, await client.GetCanonicalStateRootAsync(1001));
    }

    [TestMethod]
    public async Task PendingFinality_AtomicSubmissionCannotSkipAnOpenWindow()
    {
        var client = new InMemorySettlementClient();
        var commitment = Mk(1001, 1);
        await client.SubmitBatchAsync(commitment, SamplePublicInputs());
        client.AdvanceStatus(1001, 1, BatchStatus.Challengeable);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await client.SubmitAndFinalizeBatchAsync(commitment, SamplePublicInputs()));
        Assert.AreEqual(BatchStatus.Challengeable, await client.GetBatchStatusAsync(1001, 1));
    }

    [TestMethod]
    [DataRow(BatchStatus.Unknown)]
    [DataRow(BatchStatus.Pending)]
    [DataRow(BatchStatus.Challengeable)]
    [DataRow(BatchStatus.Finalized)]
    [DataRow(BatchStatus.Reverted)]
    public async Task PendingFinality_MemoryRefusesChangedSlot(BatchStatus status)
    {
        var client = new InMemorySettlementClient();
        var batch = Mk(1001, 1) with { ProofType = ProofType.Zk, Proof = new byte[] { 0xAB } };
        var inputs = PublicInputs.FromCommitment(batch, UInt256.Zero, UInt256.Zero, 0,
            ForcedQueueBinding.Compute(1001, 0, []));
        batch = batch with { PublicInputHash = Neo.L2.State.StateRootCalculator.HashPublicInputs(inputs) };
        if (status != BatchStatus.Unknown)
        {
            await client.SubmitBatchAsync(batch, inputs);
            if (status != BatchStatus.Pending)
                client.AdvanceStatus(1001, 1, status);
        }
        var before = await client.GetBatchSnapshotAsync(1001, 1);
        var request = status == BatchStatus.Pending ? batch with { Proof = new byte[] { 0xCD } } : batch;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await client.FinalizePendingBatchAsync(request, inputs));
        Assert.AreEqual(before, await client.GetBatchSnapshotAsync(1001, 1));
        Assert.AreEqual(status == BatchStatus.Unknown ? 0 : 1, client.BatchCount);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PendingFinality_OptimisticNeverUsesAtomicFinalization(bool submitted)
    {
        var client = new InMemorySettlementClient();
        var commitment = Mk(1001, 1) with { ProofType = ProofType.Optimistic };
        if (submitted) await client.SubmitBatchAsync(commitment, SamplePublicInputs());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            await client.SubmitAndFinalizeBatchAsync(commitment, SamplePublicInputs()));
        Assert.AreEqual(submitted ? BatchStatus.Pending : BatchStatus.Unknown, await client.GetBatchStatusAsync(1001, 1));
    }

    [TestMethod]
    public async Task Window_NotExpiredWhileOpen()
    {
        long now = 1_700_000_000;
        var client = new InMemorySettlementClient(() => now) { ChallengeWindowSeconds = 3600 };
        await client.SubmitBatchAsync(Mk(1001, 1), SamplePublicInputs());
        client.AdvanceStatus(1001, 1, BatchStatus.Challengeable);

        Assert.IsFalse(await client.IsWindowExpiredAsync(1001, 1));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await client.FinalizeIfPastWindowAsync(1001, 1));
        Assert.AreEqual(BatchStatus.Challengeable, await client.GetBatchStatusAsync(1001, 1));
    }

    [TestMethod]
    public async Task Window_FinalizesAfterDeadline()
    {
        long now = 1_700_000_000;
        var client = new InMemorySettlementClient(() => now) { ChallengeWindowSeconds = 60 };
        await client.SubmitBatchAsync(Mk(1001, 1, postRootSeed: 0x09), SamplePublicInputs());
        client.AdvanceStatus(1001, 1, BatchStatus.Challengeable);

        now += 61;
        Assert.IsTrue(await client.IsWindowExpiredAsync(1001, 1));
        await client.FinalizeIfPastWindowAsync(1001, 1);
        Assert.AreEqual(BatchStatus.Finalized, await client.GetBatchStatusAsync(1001, 1));
        Assert.AreEqual(MakeUInt256(0x09), await client.GetCanonicalStateRootAsync(1001));
        Assert.IsFalse(await client.IsWindowExpiredAsync(1001, 1),
            "finalization consumes the window");
    }

    [TestMethod]
    public async Task Window_FinalizeIsIdempotentAfterFinalized()
    {
        long now = 1_700_000_000;
        var client = new InMemorySettlementClient(() => now) { ChallengeWindowSeconds = 60 };
        await client.SubmitBatchAsync(Mk(1001, 1), SamplePublicInputs());
        client.AdvanceStatus(1001, 1, BatchStatus.Challengeable);
        now += 61;
        await client.FinalizeIfPastWindowAsync(1001, 1);

        await client.FinalizeIfPastWindowAsync(1001, 1);
        Assert.AreEqual(BatchStatus.Finalized, await client.GetBatchStatusAsync(1001, 1));
    }

    [TestMethod]
    public async Task Window_ConsumedByRevertAndFinalizeIsNoOp()
    {
        long now = 1_700_000_000;
        var client = new InMemorySettlementClient(() => now);
        await client.SubmitBatchAsync(Mk(1001, 1), SamplePublicInputs());
        client.AdvanceStatus(1001, 1, BatchStatus.Challengeable);
        client.AdvanceStatus(1001, 1, BatchStatus.Reverted);
        now += 10_000;

        Assert.IsFalse(await client.IsWindowExpiredAsync(1001, 1),
            "an accepted challenge deletes the window on-chain too");
        await client.FinalizeIfPastWindowAsync(1001, 1);
        Assert.AreEqual(BatchStatus.Reverted, await client.GetBatchStatusAsync(1001, 1),
            "the driver must not resurrect a fraud-reverted batch");
    }

    [TestMethod]
    public async Task Window_UnknownBatchNotExpired()
    {
        var client = new InMemorySettlementClient(() => 1_700_000_000);
        Assert.IsFalse(await client.IsWindowExpiredAsync(1001, 99));
        await client.FinalizeIfPastWindowAsync(1001, 99);
    }

    [TestMethod]
    public async Task Window_DeadlineAnchorsToSubmissionNotPromotion()
    {
        // SettlementManager.SubmitBatch opens the window inside the submission tx, so a
        // late in-memory Pending → Challengeable promotion must not extend the deadline.
        long now = 1_700_000_000;
        var client = new InMemorySettlementClient(() => now) { ChallengeWindowSeconds = 100 };
        await client.SubmitBatchAsync(Mk(1001, 1), SamplePublicInputs());
        now += 500;
        client.AdvanceStatus(1001, 1, BatchStatus.Challengeable);

        Assert.IsTrue(await client.IsWindowExpiredAsync(1001, 1));
    }

    [TestMethod]
    public async Task SubmitAndFinalizeBatchAsync_SetsFinalizedAndUpdatesCanonicalRoot()
    {
        var client = new InMemorySettlementClient();
        var commitment = Mk(1001, 1);
        var txHash = await client.SubmitAndFinalizeBatchAsync(commitment, SamplePublicInputs());

        Assert.AreNotEqual(UInt256.Zero, txHash);
        Assert.AreEqual(BatchStatus.Finalized, await client.GetBatchStatusAsync(1001, 1));
        Assert.AreEqual(commitment.PostStateRoot, await client.GetCanonicalStateRootAsync(1001));
    }
}
