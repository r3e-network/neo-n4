namespace Neo.Plugins.L2Batch.UnitTests;

/// <summary>
/// Tests for <see cref="BatchSealer"/> — the pure batch-accumulation state machine that
/// lives behind <see cref="L2BatchPlugin"/>. Drives all three seal triggers (block-count,
/// tx-count, age) and verifies the metric contract.
/// </summary>
[TestClass]
public class UT_BatchSealer
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Callback_CannotAdvanceSealerDuringEnumeration(bool restore)
    {
        var sealer = new BatchSealer(ForcedSettings(1), new InMemoryMetrics(), () => 0);
        Exception? nested = null;
        IEnumerable<byte[]> ReadTransactions()
        {
            try
            {
                if (restore) sealer.RestoreCheckpoint(new SealedBatchCheckpoint(10, 10, new UInt256()));
                else sealer.OnBlockCommit(1, 10, 1, NoTxs());
            }
            catch (Exception ex) { nested = ex; }
            yield return [7];
        }
        var batch = sealer.OnBlockCommit(1, 10, 1, ReadTransactions());
        Assert.IsInstanceOfType<InvalidOperationException>(nested);
        Assert.IsNotNull(batch);
        Assert.AreEqual(1UL, batch.BatchNumber);
        Assert.AreEqual(1, batch.Transactions.Count);
        sealer.AcknowledgeExecution(1, new UInt256());
        Assert.AreEqual(2UL, sealer.NextExpectedBlock);
    }

    [TestMethod]
    public void CheckpointGuard_ZeroIsNotAnIdempotentAcknowledgement()
    {
        var sealer = new BatchSealer(ForcedSettings(1), new InMemoryMetrics(), () => 0);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => sealer.AcknowledgeExecution(0, new UInt256()));
        var batch = sealer.OnBlockCommit(0, 10, 1, NoTxs());
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => sealer.AcknowledgeExecution(0, new UInt256()));
        Assert.AreSame(batch, sealer.PendingBatch);
        sealer.AcknowledgeExecution(1, new UInt256());
        sealer.AcknowledgeExecution(1, new UInt256());
        Assert.AreEqual(2UL, sealer.NextBatchNumber);
    }

    [TestMethod]
    public void CheckpointGuard_PreservesZeroBasedAndMaximumBlockCheckpoints()
    {
        var first = new BatchSealer(ForcedSettings(1), new InMemoryMetrics(), () => 0);
        first.RestoreCheckpoint(new SealedBatchCheckpoint(1, 0, new UInt256()));
        Assert.AreEqual(1UL, first.NextExpectedBlock);
        var last = new BatchSealer(ForcedSettings(1), new InMemoryMetrics(), () => 0);
        last.RestoreCheckpoint(new SealedBatchCheckpoint(1UL + uint.MaxValue, uint.MaxValue, new UInt256()));
        Assert.AreEqual(1UL + uint.MaxValue, last.NextExpectedBlock);
    }

    private static CrossChainMessage Reserved(ulong nonce) => new()
    {
        SourceChainId = 0,
        TargetChainId = 1001,
        Nonce = nonce,
        MessageType = MessageType.Call,
        Sender = new(),
        Receiver = new(),
        MessageHash = new(),
        Payload = new byte[] { 7 },
    };

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FreshBatch_InvalidDrainReleasesEntireSelection(bool oversized)
    {
        CrossChainMessage[] items = oversized
            ? Enumerable.Range(1, BatchSealer.MaxL1MessagesPerBatch + 1).Select(i => Reserved((ulong)i)).ToArray()
            : [Reserved(1), null!, Reserved(3)];
        var released = new List<ulong>();
        var sealer = new BatchSealer(ForcedSettings(1), new InMemoryMetrics(), () => 0,
            l1MessageDrain: _ => items,
            onFreshBatchRollback: selected => released.AddRange(selected.Select(m => m.Nonce)));
        Assert.ThrowsExactly<InvalidOperationException>(() => sealer.OnBlockCommit(1, 10, 1, NoTxs()));
        CollectionAssert.AreEqual(items.Where(m => m is not null).Select(m => m.Nonce).ToArray(), released);
        Assert.IsFalse(sealer.HasOpenBatch);
        Assert.IsNull(sealer.PendingBatch);
    }

    [TestMethod]
    public void FreshBatch_FailedRollbackBlocksFurtherDrainsUntilReleased()
    {
        var polls = 0;
        var releases = new List<byte>();
        var fail = true;
        var sealer = new BatchSealer(ForcedSettings(1), new InMemoryMetrics(), () => 0,
            l1MessageDrain: _ => { polls++; return [Reserved(1)]; },
            l1FinalizedHeight: () => fail ? throw new InvalidOperationException("height") : 10u,
            onFreshBatchRollback: selected =>
            {
                releases.Add(selected[0].Payload.Span[0]);
                System.Runtime.InteropServices.MemoryMarshal.AsMemory(selected[0].Payload).Span.Clear();
                if (fail) throw new System.IO.IOException("release");
            });
        var error = Assert.ThrowsExactly<AggregateException>(() => sealer.OnBlockCommit(1, 10, 1, NoTxs()));
        CollectionAssert.AreEqual(new[] { "height", "release" }, error.InnerExceptions.Select(e => e.Message).ToArray());
        Assert.ThrowsExactly<AggregateException>(() => sealer.OnBlockCommit(1, 10, 1, NoTxs()));
        Assert.AreEqual(1, polls);
        fail = false;
        var retry = sealer.OnBlockCommit(1, 10, 1, NoTxs());
        Assert.IsNotNull(retry);
        Assert.AreEqual(2, polls);
        CollectionAssert.AreEqual(new byte[] { 7, 7, 7 }, releases);
    }

    [TestMethod]
    [DataRow("clock")]
    [DataRow("height")]
    [DataRow("committee")]
    public void OpenBatch_InterruptedAppendCanRetryWithoutRedraining(string stage)
    {
        bool interrupt = false;
        int drains = 0;
        var sealer = new BatchSealer(ForcedSettings(stage == "clock" ? 3 : 2), new InMemoryMetrics(),
            nowUtcMillis: () => interrupt && stage == "clock" ? throw new InvalidOperationException("clock") : 1,
            l1MessageDrain: _ => { drains++; return []; },
            l1FinalizedHeight: () => interrupt && stage == "height" ? throw new InvalidOperationException("height") : 99u,
            sequencerCommitteeHash: () => interrupt && stage == "committee"
                ? throw new InvalidOperationException("committee") : UInt256.Zero);

        Assert.IsNull(sealer.OnBlockCommit(8, 80, 11, [new byte[] { 8 }]));
        interrupt = true;
        var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
            sealer.OnBlockCommit(9, 90, 11, [new byte[] { 0xff }]));
        Assert.AreEqual(stage, error.Message);
        Assert.IsTrue(sealer.HasOpenBatch);
        Assert.IsNull(sealer.PendingBatch);
        Assert.AreEqual(9UL, sealer.NextExpectedBlock);
        Assert.AreEqual(1, sealer.InProgressTxCount);
        interrupt = false;
        var batch = sealer.OnBlockCommit(9, 90, 11, [new byte[] { 9 }]);
        if (stage == "clock") batch = sealer.OnBlockCommit(10, 100, 11, NoTxs());
        Assert.IsNotNull(batch);
        Assert.AreEqual(1, drains);
        Assert.AreEqual(2, batch.Transactions.Count);
        Assert.AreEqual(99u, batch.BlockContext.L1FinalizedHeight);
        CollectionAssert.AreEqual(new byte[] { 8 }, batch.Transactions[0].ToArray());
        CollectionAssert.AreEqual(new byte[] { 9 }, batch.Transactions[1].ToArray());
        sealer.AcknowledgeExecution(1, new UInt256());
        Assert.AreEqual(batch.LastBlock + 1, sealer.NextExpectedBlock);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BlockInput_CapturesEachTransactionBeforeNextReadOrDrain(bool reused)
    {
        var buffer = new byte[] { 1 };
        IEnumerable<byte[]> Transactions()
        {
            yield return buffer;
            buffer[0] = 2;
            yield return buffer;
        }
        var sealer = new BatchSealer(ForcedSettings(1), new InMemoryMetrics(), () => 1,
            l1MessageDrain: _ => { if (!reused) buffer[0] = 9; return []; });
        var batch = sealer.OnBlockCommit(1, 100, 11, reused ? Transactions() : [buffer]);
        Assert.IsNotNull(batch);
        CollectionAssert.AreEqual(new byte[] { 1 }, batch.Transactions[0].ToArray());
        if (reused) CollectionAssert.AreEqual(new byte[] { 2 }, batch.Transactions[1].ToArray());
    }

    [TestMethod]
    [DataRow(0UL)]
    [DataRow(ulong.MaxValue)]
    public void Checkpoint_InvalidAttemptDoesNotConsumeRestore(ulong number)
    {
        var sealer = new BatchSealer(ForcedSettings(1), new InMemoryMetrics(), () => 1);
        Assert.ThrowsExactly<ArgumentException>(() =>
            sealer.RestoreCheckpoint(new SealedBatchCheckpoint(number, 10, new UInt256())));
        Assert.IsNull(sealer.NextExpectedBlock);
        sealer.RestoreCheckpoint(new SealedBatchCheckpoint(2, 10, new UInt256()));
        Assert.AreEqual(11UL, sealer.NextExpectedBlock);
        Assert.AreEqual(3UL, sealer.NextBatchNumber);
    }

    [TestMethod]
    public void Sealer_AccumulatesBlocks_UntilBlockCountTrigger()
    {
        var settings = new L2BatchSettings
        {
            ChainId = 1001,
            MaxBlocksPerBatch = 3,
            MaxTransactionsPerBatch = 100_000,
            MaxBatchAgeMillis = int.MaxValue,
            Enabled = true,
        };
        var metrics = new InMemoryMetrics();
        long now = 0;
        var sealer = new BatchSealer(settings, metrics, () => now);

        Assert.IsNull(sealer.OnBlockCommit(10, 1000, 11, NoTxs()), "1st block: no seal");
        Assert.IsNull(sealer.OnBlockCommit(11, 1100, 11, NoTxs()), "2nd block: no seal");
        var sealed_ = sealer.OnBlockCommit(12, 1200, 11, NoTxs());
        Assert.IsNotNull(sealed_, "3rd block hits MaxBlocksPerBatch — seals");
        Assert.AreEqual(1u, sealed_!.BatchNumber);
        Assert.AreEqual(10u, (uint)sealed_.FirstBlock);
        Assert.AreEqual(12u, (uint)sealed_.LastBlock);
        Assert.AreEqual(1L, metrics.GetCounter(MetricNames.BatchesSealed));
        Assert.AreEqual(1, metrics.GetHistogram(MetricNames.BatchSealLatencyMs).Count);
    }

    [TestMethod]
    public void Sealer_SealsOnTxCountTrigger()
    {
        var settings = new L2BatchSettings
        {
            ChainId = 1001,
            MaxBlocksPerBatch = 1_000,
            MaxTransactionsPerBatch = 5,
            MaxBatchAgeMillis = int.MaxValue,
            Enabled = true,
        };
        var metrics = new InMemoryMetrics();
        var sealer = new BatchSealer(settings, metrics, () => 0L);

        Assert.IsNull(sealer.OnBlockCommit(1, 1000, 11, MakeTxs(3)));
        var sealed_ = sealer.OnBlockCommit(2, 1100, 11, MakeTxs(3));
        Assert.IsNotNull(sealed_, "6 txs > MaxTransactionsPerBatch=5 — seals");
        Assert.AreEqual(6, (int)metrics.GetGauge(MetricNames.BatchTxCount));
    }

    [TestMethod]
    public void Sealer_SealsOnAgeTrigger()
    {
        var settings = new L2BatchSettings
        {
            ChainId = 1001,
            MaxBlocksPerBatch = 1_000,
            MaxTransactionsPerBatch = 100_000,
            MaxBatchAgeMillis = 5_000,
            Enabled = true,
        };
        var metrics = new InMemoryMetrics();
        long now = 0;
        var sealer = new BatchSealer(settings, metrics, () => now);

        Assert.IsNull(sealer.OnBlockCommit(1, 1000, 11, NoTxs()), "no seal at t=0");
        now = 4_999;
        Assert.IsNull(sealer.OnBlockCommit(2, 2000, 11, NoTxs()), "still under age threshold");
        now = 5_001;
        var sealed_ = sealer.OnBlockCommit(3, 3000, 11, NoTxs());
        Assert.IsNotNull(sealed_, "now >= MaxBatchAgeMillis — seals");
    }

    [TestMethod]
    public void Sealer_OpenBatchAge_ReportsPastMaxAgeWithoutSealingUntilNextBlock()
    {
        var settings = new L2BatchSettings
        {
            ChainId = 1001,
            MaxBlocksPerBatch = 1_000,
            MaxTransactionsPerBatch = 100_000,
            MaxBatchAgeMillis = 5_000,
            Enabled = true,
        };
        long now = 1_000;
        var sealer = new BatchSealer(settings, new InMemoryMetrics(), () => now);

        Assert.IsNull(sealer.OpenBatchAgeMillis);
        Assert.IsFalse(sealer.IsOpenBatchPastMaxAge);

        Assert.IsNull(sealer.OnBlockCommit(1, 1000, 11, NoTxs()));
        Assert.IsTrue(sealer.HasOpenBatch);
        Assert.AreEqual(0L, sealer.OpenBatchAgeMillis);
        Assert.IsFalse(sealer.IsOpenBatchPastMaxAge);

        now = 1_000 + 4_999;
        Assert.AreEqual(4_999L, sealer.OpenBatchAgeMillis);
        Assert.IsFalse(sealer.IsOpenBatchPastMaxAge, "strict: age < MaxBatchAgeMillis");

        now = 1_000 + 5_000;
        Assert.AreEqual(5_000L, sealer.OpenBatchAgeMillis);
        Assert.IsTrue(sealer.IsOpenBatchPastMaxAge, "age == MaxBatchAgeMillis is overdue");
        Assert.IsTrue(sealer.HasOpenBatch, "diagnostic only — no seal until next OnBlockCommit");
        Assert.IsNull(sealer.PendingBatch);
    }

    [TestMethod]
    public void Sealer_BatchNumberMonotonic_AcrossSeals()
    {
        var settings = new L2BatchSettings
        {
            ChainId = 1001,
            MaxBlocksPerBatch = 1,
            MaxTransactionsPerBatch = 100,
            MaxBatchAgeMillis = int.MaxValue,
            Enabled = true,
        };
        var sealer = new BatchSealer(settings, new InMemoryMetrics(), () => 0L);

        var b1 = sealer.OnBlockCommit(10, 1000, 11, NoTxs())!;
        sealer.AcknowledgeExecution(b1.BatchNumber, UInt256.Zero);
        var b2 = sealer.OnBlockCommit(11, 2000, 11, NoTxs())!;
        sealer.AcknowledgeExecution(b2.BatchNumber, UInt256.Zero);
        var b3 = sealer.OnBlockCommit(12, 3000, 11, NoTxs())!;

        Assert.AreEqual(1u, b1.BatchNumber);
        Assert.AreEqual(2u, b2.BatchNumber);
        Assert.AreEqual(3u, b3.BatchNumber);
        Assert.AreEqual(10u, (uint)b1.FirstBlock);
        Assert.AreEqual(11u, (uint)b2.FirstBlock);
        Assert.AreEqual(12u, (uint)b3.FirstBlock);
    }

    [TestMethod]
    public void Sealer_StartsFreshBatchAfterSeal()
    {
        var settings = new L2BatchSettings
        {
            ChainId = 1001,
            MaxBlocksPerBatch = 1,
            MaxTransactionsPerBatch = 100,
            MaxBatchAgeMillis = int.MaxValue,
            Enabled = true,
        };
        var sealer = new BatchSealer(settings, new InMemoryMetrics(), () => 0L);

        Assert.IsFalse(sealer.HasOpenBatch);
        sealer.OnBlockCommit(1, 1000, 11, NoTxs()); // seals immediately (MaxBlocksPerBatch=1)
        Assert.IsFalse(sealer.HasOpenBatch, "sealed builder is no longer open");
        Assert.IsNotNull(sealer.PendingBatch, "sealed batch remains pending until ack");
        Assert.AreEqual(0, sealer.InProgressTxCount);
    }

    [TestMethod]
    public void Sealer_NoOpMetricsByDefault_DoesNotThrow()
    {
        var settings = new L2BatchSettings
        {
            ChainId = 1001,
            MaxBlocksPerBatch = 1,
            MaxTransactionsPerBatch = 100,
            MaxBatchAgeMillis = int.MaxValue,
            Enabled = true,
        };
        var sealer = new BatchSealer(settings, NoOpMetrics.Instance, () => 0L);
        var sealed_ = sealer.OnBlockCommit(1, 1000, 11, NoTxs());
        Assert.IsNotNull(sealed_);
    }

    [TestMethod]
    public void Sealer_TxCountGauge_TracksMostRecentSeal()
    {
        var settings = new L2BatchSettings
        {
            ChainId = 1001,
            MaxBlocksPerBatch = 1,
            MaxTransactionsPerBatch = 100,
            MaxBatchAgeMillis = int.MaxValue,
            Enabled = true,
        };
        var metrics = new InMemoryMetrics();
        var sealer = new BatchSealer(settings, metrics, () => 0L);

        var first = sealer.OnBlockCommit(1, 1000, 11, MakeTxs(2))!;
        Assert.AreEqual(2, (int)metrics.GetGauge(MetricNames.BatchTxCount));
        sealer.AcknowledgeExecution(first.BatchNumber, UInt256.Zero);
        sealer.OnBlockCommit(2, 2000, 11, MakeTxs(7));
        Assert.AreEqual(7, (int)metrics.GetGauge(MetricNames.BatchTxCount), "gauge replaces, not accumulates");
        Assert.AreEqual(2L, metrics.GetCounter(MetricNames.BatchesSealed), "counter increments");
    }

    [TestMethod]
    public void Sealer_WithMetrics_PreservesBatchNumberingAndBuilderState()
    {
        // Regression: previously L2BatchPlugin.WithMetrics nulled _sealer, dropping
        // _nextBatchNumber, _lastPostStateRoot, and any in-progress builder. Replaying
        // batch 1 after the rewire would collide with whatever was already submitted.
        // Now WithMetrics swaps the sink in-place on the existing sealer.
        var settings = new L2BatchSettings
        {
            ChainId = 1001,
            MaxBlocksPerBatch = 1,
            MaxTransactionsPerBatch = 100,
            MaxBatchAgeMillis = int.MaxValue,
            Enabled = true,
        };
        var initial = new InMemoryMetrics();
        var sealer = new BatchSealer(settings, initial, () => 0L);

        var b1 = sealer.OnBlockCommit(10, 1000, 11, NoTxs())!;
        Assert.AreEqual(1u, b1.BatchNumber);

        // Mid-flight rewire to a new sink.
        var second = new InMemoryMetrics();
        sealer.WithMetrics(second);
        sealer.AcknowledgeExecution(b1.BatchNumber, UInt256.Zero);

        // Batch numbering must continue from 2, not reset to 1.
        var b2 = sealer.OnBlockCommit(11, 2000, 11, NoTxs())!;
        Assert.AreEqual(2u, b2.BatchNumber, "batch numbering survives the rewire");
        Assert.AreEqual(1, second.GetCounter(MetricNames.BatchesSealed), "post-rewire seal hits new sink");
        Assert.AreEqual(1, initial.GetCounter(MetricNames.BatchesSealed), "pre-rewire seal stayed on old sink");
    }

    [TestMethod]
    public void Sealer_PendingBatchRejectsLaterBlockUntilAcknowledged()
    {
        var sealer = new BatchSealer(
            ForcedSettings(maxBlocks: 1), new InMemoryMetrics(), () => 0L);
        var first = sealer.OnBlockCommit(10, 1000, 11, NoTxs())!;

        var exception = Assert.ThrowsExactly<InvalidOperationException>(
            () => sealer.OnBlockCommit(11, 2000, 11, NoTxs()));
        StringAssert.Contains(exception.Message, "must be durably acknowledged");
        Assert.AreSame(first, sealer.PendingBatch);

        var postStateRoot = new UInt256(
            Enumerable.Repeat((byte)0x61, UInt256.Length).ToArray());
        sealer.AcknowledgeExecution(first.BatchNumber, postStateRoot);
        var second = sealer.OnBlockCommit(11, 2000, 11, NoTxs())!;
        Assert.AreEqual(2UL, second.BatchNumber);
        Assert.AreEqual(postStateRoot, second.PreStateRoot);
    }

    [TestMethod]
    public void RestoreCheckpoint_ContinuesBatchBlockAndStateRoot()
    {
        var postStateRoot = new UInt256(
            Enumerable.Repeat((byte)0x62, UInt256.Length).ToArray());
        var sealer = new BatchSealer(
            ForcedSettings(maxBlocks: 1), new InMemoryMetrics(), () => 0L);
        sealer.RestoreCheckpoint(new SealedBatchCheckpoint(7, 40, postStateRoot));

        var duplicate = Assert.ThrowsExactly<InvalidOperationException>(
            () => sealer.OnBlockCommit(40, 1000, 11, NoTxs()));
        StringAssert.Contains(duplicate.Message, "duplicate or out-of-order");
        var gap = Assert.ThrowsExactly<InvalidOperationException>(
            () => sealer.OnBlockCommit(42, 1000, 11, NoTxs()));
        StringAssert.Contains(gap.Message, "gap");

        var next = sealer.OnBlockCommit(41, 1000, 11, NoTxs())!;
        Assert.AreEqual(8UL, next.BatchNumber);
        Assert.AreEqual(41UL, next.FirstBlock);
        Assert.AreEqual(postStateRoot, next.PreStateRoot);
    }

    [TestMethod]
    public void OnBlockCommit_OpenBatchRejectsDuplicateAndGap()
    {
        var sealer = new BatchSealer(
            ForcedSettings(maxBlocks: 3), new InMemoryMetrics(), () => 0L);
        Assert.IsNull(sealer.OnBlockCommit(10, 1000, 11, NoTxs()));

        Assert.ThrowsExactly<InvalidOperationException>(
            () => sealer.OnBlockCommit(10, 1100, 11, NoTxs()));
        Assert.ThrowsExactly<InvalidOperationException>(
            () => sealer.OnBlockCommit(12, 1200, 11, NoTxs()));
        Assert.IsNull(sealer.OnBlockCommit(11, 1100, 11, NoTxs()));
    }

    [TestMethod]
    public void Settings_ValidatePositive_RejectsZero()
    {
        // Regression: previously MaxBlocksPerBatch: 0 (or any other Max*: 0) made
        // BatchSealer.ShouldSeal return true on every block — every block became its own
        // batch, producing degenerate per-block batches that each carry full settlement /
        // proving overhead. The misconfig surfaces as a runaway L1 submission rate hours
        // later instead of at plugin load.
        var ex = Assert.ThrowsExactly<System.IO.InvalidDataException>(() =>
            L2BatchSettings.ValidatePositive(0, "MaxBlocksPerBatch"));
        StringAssert.Contains(ex.Message, "MaxBlocksPerBatch");
    }

    [TestMethod]
    public void Settings_ValidatePositive_RejectsNegative()
    {
        var ex = Assert.ThrowsExactly<System.IO.InvalidDataException>(() =>
            L2BatchSettings.ValidatePositive(-5, "MaxTransactionsPerBatch"));
        StringAssert.Contains(ex.Message, "MaxTransactionsPerBatch");
        StringAssert.Contains(ex.Message, "-5");
    }

    [TestMethod]
    public void Settings_ValidatePositive_AcceptsOne()
    {
        // Boundary partner: 1 is the smallest valid threshold. A user explicitly opting
        // into per-block batches must be allowed (seal-every-block is degenerate but
        // not incoherent — useful for tests, devnet diagnostics).
        Assert.AreEqual(1, L2BatchSettings.ValidatePositive(1, "MaxBlocksPerBatch"));
        Assert.AreEqual(50, L2BatchSettings.ValidatePositive(50, "MaxBlocksPerBatch"));
    }

    [TestMethod]
    public void Constructor_ValidatesSettingsPositivity()
    {
        // Regression for iter 191: previously the BatchSealer ctor accepted
        // L2BatchSettings constructed via init-setters that bypassed
        // L2BatchSettings.From's validation — e.g. `new L2BatchSettings {
        // MaxBlocksPerBatch = 0 }`. With Max*=0, ShouldSeal returns true on every block,
        // producing degenerate per-block batches and a runaway L1 submission rate.
        // Now caught at the ctor.
        Assert.ThrowsExactly<System.IO.InvalidDataException>(() =>
            new BatchSealer(new L2BatchSettings { MaxBlocksPerBatch = 0 }, new InMemoryMetrics()));
        Assert.ThrowsExactly<System.IO.InvalidDataException>(() =>
            new BatchSealer(new L2BatchSettings { MaxTransactionsPerBatch = -1 }, new InMemoryMetrics()));
        Assert.ThrowsExactly<System.IO.InvalidDataException>(() =>
            new BatchSealer(new L2BatchSettings { MaxBatchAgeMillis = 0 }, new InMemoryMetrics()));

        // Default settings (50/5000/30000) must still work.
        new BatchSealer(new L2BatchSettings(), new InMemoryMetrics());
    }

    [TestMethod]
    public void Constructor_RejectsNullSettings()
        => Assert.ThrowsExactly<ArgumentNullException>(
            () => new BatchSealer(null!, new InMemoryMetrics()));

    [TestMethod]
    public void Constructor_RejectsNullMetrics()
        => Assert.ThrowsExactly<ArgumentNullException>(
            () => new BatchSealer(new L2BatchSettings(), null!));

    [TestMethod]
    public void WithMetrics_RejectsNullMetrics()
    {
        // Pin BatchSealer.cs:34. Symmetric to other plugin WithMetrics pins.
        var sealer = new BatchSealer(new L2BatchSettings(), new InMemoryMetrics());
        Assert.ThrowsExactly<ArgumentNullException>(() => sealer.WithMetrics(null!));
    }

    [TestMethod]
    public void OnBlockCommit_RejectsNullRawTransactions()
    {
        // Pin BatchSealer.cs:74. Companion to RejectsNullTransactionInList — the per-entry
        // guard catches null entries within a non-null IEnumerable; this guard catches a
        // null IEnumerable itself.
        var sealer = new BatchSealer(new L2BatchSettings(), new InMemoryMetrics());
        Assert.ThrowsExactly<ArgumentNullException>(
            () => sealer.OnBlockCommit(1, 1000, 11, null!));
    }

    [TestMethod]
    public void OnBlockCommit_RejectsNullTransactionInList()
    {
        // Regression for iter 181: previously the implicit byte[] → ReadOnlyMemory<byte>
        // conversion silently turned null into Empty, so a null tx in the list would be
        // folded into the batch's tx tree as an empty leaf — a deterministic-replay
        // nightmare since the commitment would not match what re-execution produces.
        // Now caught at the foreach with the bad index named.
        var sealer = new BatchSealer(new L2BatchSettings(), new InMemoryMetrics());
        var bad = new byte[]?[] { new byte[] { 0x01 }, null, new byte[] { 0x02 } };
        var ex = Assert.ThrowsExactly<ArgumentException>(
            () => sealer.OnBlockCommit(1, 1000, 11, bad!));
        StringAssert.Contains(ex.Message, "[1]");
    }

    // ---- Forced-inclusion drain (censorship resistance) ----

    private static L2BatchSettings ForcedSettings(int maxBlocks = 5) => new()
    {
        ChainId = 1001,
        MaxBlocksPerBatch = maxBlocks,
        MaxTransactionsPerBatch = 100_000,
        MaxBatchAgeMillis = int.MaxValue,
        Enabled = true,
    };

    private static (ulong, UInt256, ReadOnlyMemory<byte>) Forced(
        ulong nonce,
        byte[] transaction) => (
            nonce,
            TransactionHasher.Hash(transaction),
            transaction);

    private static byte[] RealTransaction(uint nonce)
    {
        // BatchBuilder validates forced-inclusion hashes with TransactionHasher (the canonical
        // unsigned-preimage id), so a forced entry must carry a parseable transaction.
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
            Attributes = Array.Empty<Neo.Network.P2P.Payloads.TransactionAttribute>(),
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

    private static (ulong, UInt256, ReadOnlyMemory<byte>)[] TwoForced()
    {
        return
        [
            Forced(1UL, RealTransaction(1)),
            Forced(2UL, RealTransaction(2)),
        ];
    }

    [TestMethod]
    public void ForcedInclusion_PrependsAtBatchStart_WithoutConsuming_DrainsOncePerBatch()
    {
        var drainCalls = 0;
        var sealer = new BatchSealer(ForcedSettings(maxBlocks: 5), new InMemoryMetrics(), () => 0L,
            forcedDrain: _ => { drainCalls++; return TwoForced(); });

        // First block of a fresh batch: 2 forced txs prepended + 1 block tx = 3.
        Assert.IsNull(sealer.OnBlockCommit(1, 1000, 11, MakeTxs(1)));
        Assert.AreEqual(3, sealer.InProgressTxCount, "2 forced + 1 block tx");
        Assert.AreEqual(1, drainCalls);

        // Second block of the SAME batch: forced source not re-polled; only the block tx is added.
        Assert.IsNull(sealer.OnBlockCommit(2, 1100, 11, MakeTxs(1)));
        Assert.AreEqual(4, sealer.InProgressTxCount, "only the new block tx is added");
        Assert.AreEqual(1, drainCalls, "forced source polled once per batch, at batch start");
    }

    [TestMethod]
    public void ForcedInclusion_ForcedTxsComeFirst_InSealedPayload()
    {
        // Seal on the first block and assert the immutable payload order directly. Every
        // transaction (forced and ordinary) must be parseable: the consumption tree is built
        // over canonical ids, which requires re-parsing the whole sealed list.
        var f1 = RealTransaction(1);
        var f2 = RealTransaction(2);
        var b1 = RealTransaction(3); // the block's ordinary transaction
        var sealer = new BatchSealer(ForcedSettings(maxBlocks: 1), new InMemoryMetrics(), () => 0L,
            forcedDrain: _ => new[] { Forced(1UL, f1), Forced(2UL, f2) });

        var sealed_ = sealer.OnBlockCommit(1, 1000, 11, new[] { b1 });
        Assert.IsNotNull(sealed_);
        Assert.AreEqual(3, sealed_!.Transactions.Count);
        CollectionAssert.AreEqual(f1, sealed_.Transactions[0].ToArray());
        CollectionAssert.AreEqual(f2, sealed_.Transactions[1].ToArray());
        CollectionAssert.AreEqual(b1, sealed_.Transactions[2].ToArray());
        Assert.AreEqual(2, sealed_.ForcedInclusions.Count);
        Assert.AreEqual(1UL, sealed_.ForcedInclusions[0].Nonce);
        Assert.AreEqual(0U, sealed_.ForcedInclusions[0].LeafIndex);
        Assert.AreEqual(2UL, sealed_.ForcedInclusions[1].Nonce);
        Assert.AreEqual(1U, sealed_.ForcedInclusions[1].LeafIndex);
        var txRoot = Neo.L2.State.StateRootCalculator.ComputeTxRoot(
            sealed_.Transactions
                .Select(TransactionHasher.Hash)
                .ToArray());
        foreach (var proof in sealed_.ForcedInclusions)
        {
            Assert.IsTrue(new Neo.L2.State.MerkleProof
            {
                Leaf = proof.TxHash,
                LeafIndex = checked((int)proof.LeafIndex),
                Siblings = proof.Siblings,
                PathBitmap = proof.LeafIndex,
            }.Verify(txRoot));
        }
    }

    [TestMethod]
    public void ForcedInclusion_NoSource_BehaviorUnchanged()
    {
        var sealer = new BatchSealer(ForcedSettings(maxBlocks: 1), new InMemoryMetrics(), () => 0L);
        var b1 = new byte[] { 0x00, 0xCA, 0xFE };
        var sealed_ = sealer.OnBlockCommit(1, 1000, 11, MakeTxs(1));
        Assert.IsNotNull(sealed_);
        Assert.AreEqual(1, sealed_!.Transactions.Count);
        CollectionAssert.AreEqual(b1, sealed_.Transactions[0].ToArray());
    }

    [TestMethod]
    public void ForcedInclusion_EmptyForcedTx_Rejected()
    {
        var sealer = new BatchSealer(ForcedSettings(maxBlocks: 5), new InMemoryMetrics(), () => 0L,
            forcedDrain: _ => new[]
            {
                (1UL, UInt256.Zero, ReadOnlyMemory<byte>.Empty),
            });
        Assert.ThrowsExactly<InvalidOperationException>(() => sealer.OnBlockCommit(1, 1000, 11, NoTxs()));
    }

    [TestMethod]
    public void ForcedInclusion_NullDrain_Rejected()
    {
        // A wired forced-inclusion adapter that returns null must fail closed; treating
        // null as "no forced txs" would silently drop anti-censorship inclusion.
        var sealer = new BatchSealer(
            ForcedSettings(maxBlocks: 1),
            new InMemoryMetrics(),
            () => 0L,
            forcedDrain: _ => null!);
        var ex = Assert.ThrowsExactly<InvalidOperationException>(
            () => sealer.OnBlockCommit(1, 1000, 11, NoTxs()));
        StringAssert.Contains(ex.Message, "forced-inclusion drain returned null");
    }

    [TestMethod]
    public void ForcedInclusion_RejectsSourceTxHashMismatch()
    {
        var sealer = new BatchSealer(
            ForcedSettings(maxBlocks: 1),
            new InMemoryMetrics(),
            () => 0L,
            forcedDrain: _ => new[]
            {
                (1UL, UInt256.Zero, (ReadOnlyMemory<byte>)RealTransaction(1)),
            });
        Assert.ThrowsExactly<InvalidOperationException>(
            () => sealer.OnBlockCommit(1, 1000, 11, NoTxs()));
    }

    [TestMethod]
    public void Sealer_UsesRealL1MessagesAndFullBlockContext()
    {
        var messageWithoutHash = new CrossChainMessage
        {
            SourceChainId = 0,
            TargetChainId = 1001,
            Nonce = 9,
            Sender = new UInt160(new byte[UInt160.Length]),
            Receiver = new UInt160(Enumerable.Repeat((byte)1, UInt160.Length).ToArray()),
            MessageType = MessageType.Deposit,
            Payload = new byte[] { 0x44 },
            MessageHash = UInt256.Zero,
        };
        var message = messageWithoutHash with
        {
            MessageHash = Neo.L2.State.MessageHasher.HashMessage(messageWithoutHash),
        };
        var committee = new UInt256(Enumerable.Repeat((byte)0x55, UInt256.Length).ToArray());
        var sealer = new BatchSealer(
            ForcedSettings(maxBlocks: 2),
            new InMemoryMetrics(),
            () => 0L,
            l1MessageDrain: _ => new[] { message },
            l1FinalizedHeight: () => 777,
            sequencerCommitteeHash: () => committee);

        Assert.IsNull(sealer.OnBlockCommit(10, 1000, 11, NoTxs()));
        var sealedBatch = sealer.OnBlockCommit(11, 2000, 11, NoTxs());

        Assert.IsNotNull(sealedBatch);
        Assert.AreEqual(message, sealedBatch.L1Messages.Single());
        Assert.AreEqual(777u, sealedBatch.BlockContext.L1FinalizedHeight);
        Assert.AreEqual(1000UL, sealedBatch.BlockContext.FirstBlockTimestamp);
        Assert.AreEqual(2000UL, sealedBatch.BlockContext.LastBlockTimestamp);
        Assert.AreEqual(committee, sealedBatch.BlockContext.SequencerCommitteeHash);
        Assert.AreEqual(11u, sealedBatch.BlockContext.Network);
    }

    [TestMethod]
    public void AcknowledgeExecution_AdvancesNextBatchPreStateRoot()
    {
        var sealer = new BatchSealer(
            ForcedSettings(maxBlocks: 1), new InMemoryMetrics(), () => 0L);
        var first = sealer.OnBlockCommit(1, 1000, 11, NoTxs())!;
        var postStateRoot = new UInt256(
            Enumerable.Repeat((byte)0x66, UInt256.Length).ToArray());
        sealer.AcknowledgeExecution(first.BatchNumber, postStateRoot);

        var second = sealer.OnBlockCommit(2, 2000, 11, NoTxs())!;
        Assert.AreEqual(postStateRoot, second.PreStateRoot);
        sealer.AcknowledgeExecution(first.BatchNumber, postStateRoot);
        Assert.ThrowsExactly<InvalidOperationException>(
            () => sealer.AcknowledgeExecution(3, postStateRoot));
    }

    [TestMethod]
    public void OnBlockCommit_FreshBatchFailure_KeepsSealerCleanAndRollsBackL1Messages()
    {
        var unsignedMsg = new CrossChainMessage
        {
            SourceChainId = 0,
            TargetChainId = 1001,
            Nonce = 5,
            Sender = UInt160.Zero,
            Receiver = UInt160.Zero,
            MessageType = MessageType.Deposit,
            Payload = new byte[] { 0x42 },
            MessageHash = UInt256.Zero,
        };
        var l1Msg = unsignedMsg with
        {
            MessageHash = Neo.L2.State.MessageHasher.HashMessage(unsignedMsg),
        };
        var failForced = true;
        var drained = new List<CrossChainMessage> { l1Msg };
        var rolledBack = new List<CrossChainMessage>();
        var sealer = new BatchSealer(
            ForcedSettings(maxBlocks: 1),
            new InMemoryMetrics(),
            () => 0L,
            forcedDrain: _ =>
            {
                if (failForced) throw new InvalidOperationException("forced source unavailable");
                return Array.Empty<(ulong, UInt256, ReadOnlyMemory<byte>)>();
            },
            l1MessageDrain: _ =>
            {
                var take = drained.ToArray();
                drained.Clear();
                return take;
            },
            onFreshBatchRollback: items =>
            {
                rolledBack.AddRange(items);
                drained.AddRange(items);
            });

        Assert.ThrowsExactly<InvalidOperationException>(
            () => sealer.OnBlockCommit(1, 1000, 11, NoTxs()));
        Assert.IsFalse(sealer.HasOpenBatch, "failed fresh batch must not leave _builder open");
        Assert.IsNull(sealer.PendingBatch);
        Assert.AreEqual(1, rolledBack.Count);
        Assert.AreEqual(l1Msg.Nonce, rolledBack[0].Nonce);

        failForced = false;
        var recovered = sealer.OnBlockCommit(1, 1000, 11, NoTxs());
        Assert.IsNotNull(recovered);
        Assert.AreEqual(1, recovered.L1Messages.Count);
        Assert.AreEqual(l1Msg.Nonce, recovered.L1Messages[0].Nonce);
    }

    private static IEnumerable<byte[]> NoTxs() => Array.Empty<byte[]>();

    private static IEnumerable<byte[]> MakeTxs(int n)
    {
        for (var i = 0; i < n; i++)
            yield return new byte[] { (byte)i, 0xCA, 0xFE };
    }
}
