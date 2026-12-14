using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Neo.Extensions.IO;
using Neo.L2;
using Neo.L2.Executor;
using Neo.L2.Persistence;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.VM;

namespace Neo.L2.Executor.UnitTests;

/// <summary>
/// Legacy-compatibility tests for the <see cref="ApplicationEngineTransactionExecutor"/>:
/// real NeoVM execution against a real <see cref="L2DataCacheAdapter"/>, real transaction
/// round-trip via <see cref="ISerializable"/> wire format.
/// </summary>
[TestClass]
public class UT_ApplicationEngineTransactionExecutor
{
    private static readonly ProtocolSettings DefaultSettings = ProtocolSettings.Default;

    private static readonly BatchBlockContext Ctx = new()
    {
        L1FinalizedHeight = 1,
        FirstBlockTimestamp = 1_700_000_000_000,
        LastBlockTimestamp = 1_700_000_005_000,
        SequencerCommitteeHash = UInt256.Zero,
        Network = 0x4F454E,
    };

    // Deliberately distinct from Ctx's batch-level values: pins that fail back to
    // L1FinalizedHeight / FirstBlockTimestamp would be caught by the value mismatches.
    private static readonly L2BlockContext BlockCtx = new()
    {
        BlockIndex = 777,
        BlockTimestamp = 1_700_000_001_234,
    };

    private static byte[] BuildTx(byte[] script)
    {
        // Construct a minimal Neo transaction: 1 signer, no attributes, empty witness.
        // ApplicationEngine doesn't witness-verify when called directly via Run(); the
        // signer is exposed to the script via Runtime.CallingScriptHash / Runtime.Sender.
        // ValidUntilBlock must cover BlockCtx.BlockIndex (777): the executor rejects
        // transactions that are expired at their executing height.
        var tx = new Transaction
        {
            Version = 0,
            Nonce = 1,
            SystemFee = 0,
            NetworkFee = 0,
            ValidUntilBlock = 1000,
            Script = script,
            Signers = new[] { new Signer { Account = UInt160.Zero, Scopes = WitnessScope.None } },
            Attributes = Array.Empty<TransactionAttribute>(),
            Witnesses = new[] { new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = ReadOnlyMemory<byte>.Empty } },
        };
        return tx.ToArray();
    }

    [TestMethod]
    public async Task BatchIdentity_RejectsCollectorChangingHashAndReleasesNonce()
    {
        using var store = new InMemoryKeyValueStore();
        var settings = NeoVMGenesisBootstrap.DefaultBootstrapSettings;
        NeoVMGenesisBootstrap.Run(store, settings);
        var executor = new ApplicationEngineTransactionExecutor(store, settings, new ChangeHashOnce());
        var oracle = new MerkleStatePostStateRootOracle(store);
        var batch = new ReferenceBatchExecutor(executor, oracle);
        var tx = BuildTx([(byte)OpCode.RET]);
        var root = await oracle.ResolveAsync(UInt256.Zero, UInt256.Zero, Ctx);
        var request = new BatchExecutionRequest
        {
            ChainId = 1001,
            BatchNumber = 1,
            PreStateRoot = root,
            BlockContext = Ctx,
            Transactions = [tx],
            L1MessagesConsumed = [],
            BlockTimeline = [new L2BatchBlock
            {
                BlockIndex = BlockCtx.BlockIndex, BlockTimestamp = BlockCtx.BlockTimestamp, TransactionCount = 1,
            }],
        };
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => batch.ApplyBatchAsync(request).AsTask());
        StringAssert.Contains(error.Message, "inconsistent transaction hash");
        Assert.AreEqual(root, await oracle.ResolveAsync(UInt256.Zero, UInt256.Zero, Ctx));
        var retry = await executor.ExecuteAsync(tx, Ctx, BlockCtx);
        Assert.IsTrue(retry.Receipt.Success, retry.FailureReason);
        Assert.AreEqual(Neo.L2.Batch.TransactionHasher.Hash(tx), retry.TxHash);
    }

    [TestMethod]
    public async Task CallbackIdentity_StandaloneCollectorCannotOverwriteHashOrConsumeNonce()
    {
        using var store = new InMemoryKeyValueStore();
        var settings = NeoVMGenesisBootstrap.DefaultBootstrapSettings;
        NeoVMGenesisBootstrap.Run(store, settings);
        var executor = new ApplicationEngineTransactionExecutor(store, settings, new ChangeHashOnce());
        var tx = BuildTx([(byte)OpCode.RET]);
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => executor.ExecuteAsync(tx, Ctx, BlockCtx).AsTask());
        StringAssert.Contains(error.Message, "inconsistent transaction hash");
        var retry = await executor.ExecuteAsync(tx, Ctx, BlockCtx);
        Assert.IsTrue(retry.Receipt.Success, retry.FailureReason);
        Assert.AreEqual(Neo.L2.Batch.TransactionHasher.Hash(tx), retry.TxHash);
    }

    private sealed class ChangeHashOnce : INotificationCollector
    {
        private bool _changed;

        public Task<(IReadOnlyList<WithdrawalRequest>, IReadOnlyList<CrossChainMessage>)> CollectAsync(
            Transaction tx, IReadOnlyList<NotifyEventArgs> notifications)
        {
            if (!_changed)
            {
                _changed = true;
                var reader = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
                tx.Hash.Deserialize(ref reader);
            }
            return NoEffectsCollector.Instance.CollectAsync(tx, notifications);
        }
    }

    [TestMethod]
    public async Task RawScriptExecution_RequiresGenesisBootstrap()
    {
        // Documents the genesis-bootstrap requirement: ApplicationEngine.Run against
        // a fresh, un-bootstrapped DataCache FAULTs because PolicyContract reads from
        // native-contract state that hasn't been initialized. Legacy NeoVM compatibility
        // runs the genesis OnPersist flow once at chain genesis to seed this state.
        // This test pins that invariant — if a future Neo VM change makes it work
        // against an empty cache, this assertion fails and the operator-facing
        // bootstrap docs need updating.
        await Task.Yield();
        var script = new byte[] { (byte)OpCode.PUSH1 };
        using var store = new InMemoryKeyValueStore();
        var cache = new L2DataCacheAdapter(store);

        // Without genesis bootstrap, ApplicationEngine.Run throws during ctor when
        // PolicyContract.GetExecFeeFactor reads missing native state.
        Assert.ThrowsExactly<KeyNotFoundException>(
            () => ApplicationEngine.Run(script, cache));
    }

    [TestMethod]
    public async Task UninitializedSnapshot_FailsCleanly_ReceiptStatusFalse()
    {
        // Without genesis bootstrap, the executor catches the engine-setup throw
        // and returns a Failed receipt rather than crashing. Pin this so an operator
        // who forgot to bootstrap sees a deterministic Failed transaction on the
        // first execution rather than an unhandled exception.
        var script = new byte[] { (byte)OpCode.PUSH1 };
        var serialized = BuildTx(script);

        using var store = new InMemoryKeyValueStore();
        var executor = new ApplicationEngineTransactionExecutor(store, DefaultSettings);
        var result = await executor.ExecuteAsync(serialized, Ctx, BlockCtx);

        Assert.IsFalse(result.Receipt.Success);
        Assert.AreEqual(UInt256.Zero, result.Receipt.StorageDeltaHash);
        Assert.AreEqual(UInt256.Zero, result.Receipt.EventsHash);
        Assert.AreEqual(0, result.Withdrawals.Count);
    }

    [TestMethod]
    public async Task MalformedTransactionBytes_FailsCleanly_WithRawHashAsTxHash()
    {
        // Bytes that don't deserialize as a Transaction. Receipt must be Failed,
        // Standalone diagnostics identify invalid bytes by their raw Hash256.
        // Batch execution rejects these inputs before producing a receipt.
        var malformed = new byte[] { 0xFF, 0xFE, 0xFD };

        using var store = new InMemoryKeyValueStore();
        var executor = new ApplicationEngineTransactionExecutor(store, DefaultSettings);

        var result = await executor.ExecuteAsync(malformed, Ctx, BlockCtx);
        Assert.IsFalse(result.Receipt.Success);
        Assert.AreEqual(new UInt256(Cryptography.Crypto.Hash256(malformed)), result.TxHash);
    }

    [TestMethod]
    public async Task BatchDecode_RejectsMalformedSuffixBeforeApplyingInboxOrReservingFirstNonce()
    {
        using var store = new InMemoryKeyValueStore();
        var settings = NeoVMGenesisBootstrap.DefaultBootstrapSettings;
        NeoVMGenesisBootstrap.Run(store, settings);
        var executor = new ApplicationEngineTransactionExecutor(store, settings);
        var inbox = new CountingInbox();
        var batch = new ReferenceBatchExecutor(executor, new DerivedPostStateRootOracle(), inbox);
        var tx = BuildTx([(byte)OpCode.RET]);
        var request = new BatchExecutionRequest
        {
            ChainId = 1001,
            BatchNumber = 1,
            PreStateRoot = UInt256.Zero,
            BlockContext = Ctx,
            Transactions = [tx, new byte[] { 0xff }],
            BlockTimeline = [new L2BatchBlock
            {
                BlockIndex = BlockCtx.BlockIndex, BlockTimestamp = BlockCtx.BlockTimestamp, TransactionCount = 2,
            }],
            L1MessagesConsumed = [new CrossChainMessage
            {
                SourceChainId = 0, TargetChainId = 1001, Nonce = 1,
                Sender = UInt160.Zero, Receiver = UInt160.Zero, MessageType = MessageType.Deposit,
                Payload = ReadOnlyMemory<byte>.Empty, MessageHash = UInt256.Zero,
            }],
        };

        var error = await Assert.ThrowsExactlyAsync<System.IO.InvalidDataException>(
            () => batch.ApplyBatchAsync(request).AsTask());
        StringAssert.Contains(error.Message, "Transactions[1]");
        Assert.AreEqual(0, inbox.Applied);
        var retry = await executor.ExecuteAsync(tx, Ctx, BlockCtx);
        Assert.IsTrue(retry.Receipt.Success, retry.FailureReason);
    }

    private sealed class CountingInbox : IL1MessageProcessor
    {
        public int Applied { get; private set; }
        public ValueTask ApplyBatchAsync(uint chainId, IReadOnlyList<CrossChainMessage> messages,
            CancellationToken cancellationToken = default)
        {
            Applied += messages.Count;
            return ValueTask.CompletedTask;
        }
    }

    [TestMethod]
    public async Task ExpiredTransaction_FailsWithoutExecuting()
    {
        // Neo expires a transaction once the executing height exceeds ValidUntilBlock.
        // ValidUntilBlock 776 < BlockCtx.BlockIndex 777: the executor must return a Failed
        // receipt without running anything, mirroring the guest's batch-wide check.
        var tx = new Transaction
        {
            Version = 0,
            Nonce = 1,
            SystemFee = 0,
            NetworkFee = 0,
            ValidUntilBlock = 776,
            Script = new byte[] { (byte)OpCode.PUSH1 },
            Signers = new[] { new Signer { Account = UInt160.Zero, Scopes = WitnessScope.None } },
            Attributes = Array.Empty<TransactionAttribute>(),
            Witnesses = new[] { new Witness { InvocationScript = ReadOnlyMemory<byte>.Empty, VerificationScript = ReadOnlyMemory<byte>.Empty } },
        };
        var serialized = Neo.Extensions.IO.ISerializableExtensions.ToArray(tx);

        using var store = new InMemoryKeyValueStore();
        var executor = new ApplicationEngineTransactionExecutor(store, DefaultSettings);

        var result = await executor.ExecuteAsync(serialized, Ctx, BlockCtx);
        Assert.IsFalse(result.Receipt.Success);
        StringAssert.Contains(result.FailureReason, "transaction expired");
        Assert.AreEqual(tx.Hash, result.TxHash);
    }

    [TestMethod]
    public async Task Cancellation_DuringCollectionAllowsRetryButConsumesSuccessfulNonce()
    {
        using var store = new InMemoryKeyValueStore();
        using var cancellation = new CancellationTokenSource();
        var settings = NeoVMGenesisBootstrap.DefaultBootstrapSettings;
        NeoVMGenesisBootstrap.Run(store, settings);
        var executor = new ApplicationEngineTransactionExecutor(store, settings, new CancellingCollector(cancellation));
        var serialized = BuildTx([(byte)OpCode.RET]);

        var error = await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => executor.ExecuteAsync(serialized, Ctx, BlockCtx, cancellation.Token).AsTask());
        Assert.AreEqual(cancellation.Token, error.CancellationToken);
        var retry = await executor.ExecuteAsync(serialized, Ctx, BlockCtx);
        Assert.IsTrue(retry.Receipt.Success, retry.FailureReason);
        var duplicate = await executor.ExecuteAsync(serialized, Ctx, BlockCtx);
        StringAssert.StartsWith(duplicate.FailureReason, "duplicate nonce");
    }

    private sealed class CancellingCollector(CancellationTokenSource cancellation) : INotificationCollector
    {
        public Task<(IReadOnlyList<WithdrawalRequest>, IReadOnlyList<CrossChainMessage>)> CollectAsync(
            Transaction tx, IReadOnlyList<NotifyEventArgs> notifications)
        {
            cancellation.Cancel();
            return NoEffectsCollector.Instance.CollectAsync(tx, notifications);
        }
    }

    [TestMethod]
    public async Task BootstrappedHalt_UsesCanonicalEffectsAsReceiptSource()
    {
        var serialized = BuildTx(new byte[] { (byte)OpCode.RET });
        using var store = new InMemoryKeyValueStore();
        var settings = NeoVMGenesisBootstrap.DefaultBootstrapSettings;
        NeoVMGenesisBootstrap.Run(store, settings);
        var executor = new ApplicationEngineTransactionExecutor(store, settings);

        var result = await executor.ExecuteAsync(serialized, Ctx, BlockCtx);

        Assert.AreEqual(TransactionEffectsProfile.CanonicalNativeV1, executor.EffectsProfile);
        Assert.IsTrue(result.Receipt.Success, result.FailureReason);
        Assert.AreEqual(result.Effects.StorageHash, result.Receipt.StorageDeltaHash);
        Assert.AreEqual(result.Effects.EventsHash, result.Receipt.EventsHash);
        Assert.AreEqual(105, result.Receipt.EncodeHashData().Length);
    }

    [TestMethod]
    public async Task NullState_RejectedAtConstruction()
    {
        await Task.Yield();
        Assert.ThrowsExactly<ArgumentNullException>(
            () => new ApplicationEngineTransactionExecutor(null!, DefaultSettings));
    }

    [TestMethod]
    public async Task GasLimitNonPositive_RejectedAtConstruction()
    {
        await Task.Yield();
        using var store = new InMemoryKeyValueStore();
        Assert.ThrowsExactly<ArgumentException>(
            () => new ApplicationEngineTransactionExecutor(store, DefaultSettings, gasLimit: 0));
        Assert.ThrowsExactly<ArgumentException>(
            () => new ApplicationEngineTransactionExecutor(store, DefaultSettings, gasLimit: -100));
    }

    [TestMethod]
    public async Task BootstrappedGetTime_ExposesExecutingBlockTimestamp()
    {
        // Runtime.Time must surface the executing L2 block's timestamp (the per-block header
        // seam, doc.md §7.2), not the batch context's frozen FirstBlockTimestamp. BlockCtx is
        // deliberately distinct from Ctx so a regression to the batch-level value FAULTs here.
        var script = new ScriptBuilder()
            .EmitSysCall(ApplicationEngine.System_Runtime_GetTime)
            .EmitPush(new System.Numerics.BigInteger(BlockCtx.BlockTimestamp))
            .Emit(OpCode.NUMEQUAL)
            .Emit(OpCode.ASSERT)
            .ToArray();
        var serialized = BuildTx(script);

        using var store = new InMemoryKeyValueStore();
        var settings = NeoVMGenesisBootstrap.DefaultBootstrapSettings;
        NeoVMGenesisBootstrap.Run(store, settings);
        var executor = new ApplicationEngineTransactionExecutor(store, settings);

        var result = await executor.ExecuteAsync(serialized, Ctx, BlockCtx);

        Assert.IsTrue(result.Receipt.Success, result.FailureReason);
    }

    [TestMethod]
    public async Task BootstrappedGetTime_NoLongerSurfacesBatchContextTimestamp()
    {
        // Complement to the positive pin: the batch context's frozen FirstBlockTimestamp must
        // NOT be observable through Runtime.Time. The script asserts equality against it and
        // must FAULT.
        var script = new ScriptBuilder()
            .EmitSysCall(ApplicationEngine.System_Runtime_GetTime)
            .EmitPush(new System.Numerics.BigInteger(Ctx.FirstBlockTimestamp))
            .Emit(OpCode.NUMEQUAL)
            .Emit(OpCode.ASSERT)
            .ToArray();
        var serialized = BuildTx(script);

        using var store = new InMemoryKeyValueStore();
        var settings = NeoVMGenesisBootstrap.DefaultBootstrapSettings;
        NeoVMGenesisBootstrap.Run(store, settings);
        var executor = new ApplicationEngineTransactionExecutor(store, settings);

        var result = await executor.ExecuteAsync(serialized, Ctx, BlockCtx);

        Assert.IsFalse(result.Receipt.Success, "Runtime.Time must not surface the batch context's frozen timestamp");
    }

    [TestMethod]
    public async Task IndependentRuns_FailureMode_AreDeterministic()
    {
        // Two independent executors against fresh (un-bootstrapped) stores produce
        // byte-identical Failed receipts for the same serialized tx. Pin determinism
        // even on the failure path so the proving contract holds regardless of
        // success/failure.
        var script = new byte[] { (byte)OpCode.PUSH1, (byte)OpCode.PUSH3, (byte)OpCode.MUL };
        var serialized = BuildTx(script);

        using var s1 = new InMemoryKeyValueStore();
        using var s2 = new InMemoryKeyValueStore();
        var e1 = new ApplicationEngineTransactionExecutor(s1, DefaultSettings);
        var e2 = new ApplicationEngineTransactionExecutor(s2, DefaultSettings);

        var r1 = await e1.ExecuteAsync(serialized, Ctx, BlockCtx);
        var r2 = await e2.ExecuteAsync(serialized, Ctx, BlockCtx);

        Assert.AreEqual(r1.Receipt.TxHash, r2.Receipt.TxHash);
        Assert.AreEqual(r1.Receipt.Success, r2.Receipt.Success);
        Assert.AreEqual(r1.Receipt.GasConsumed, r2.Receipt.GasConsumed);
        Assert.AreEqual(r1.Receipt.StorageDeltaHash, r2.Receipt.StorageDeltaHash);
        Assert.AreEqual(r1.Receipt.EventsHash, r2.Receipt.EventsHash);
    }

    [TestMethod]
    public async Task DuplicateNonceGate_IsScopedToTheExecutorObject()
    {
        // The gate is an object-lifetime defense, not a batch- or state-scoped one: the same
        // executor rejects a repeated (sender, nonce) pair even across what would be separate
        // batches, and a failed execution still consumes the pair. Pin this so the scope
        // cannot silently drift in either direction.
        var script = new byte[] { (byte)OpCode.PUSH1 };
        var serialized = BuildTx(script);

        using var store = new InMemoryKeyValueStore();
        var executor = new ApplicationEngineTransactionExecutor(store, DefaultSettings);

        var first = await executor.ExecuteAsync(serialized, Ctx, BlockCtx);
        StringAssert.StartsWith(first.FailureReason, "engine setup failed");

        var second = await executor.ExecuteAsync(serialized, Ctx, BlockCtx);
        StringAssert.StartsWith(second.FailureReason, "duplicate nonce");
    }

    [TestMethod]
    public async Task DuplicateNonceGate_IsNotSharedAcrossExecutors()
    {
        // A freshly constructed executor starts with an empty gate: the same serialized tx
        // that failed for e1 runs the gate again for e2. This is the mirror risk the audit
        // flagged — a host that builds an executor per batch loses cross-batch duplicate
        // detection silently. Pin the boundary as it IS, so any change to that scope is a
        // deliberate decision.
        var script = new byte[] { (byte)OpCode.PUSH1 };
        var serialized = BuildTx(script);

        using var s1 = new InMemoryKeyValueStore();
        using var s2 = new InMemoryKeyValueStore();
        var e1 = new ApplicationEngineTransactionExecutor(s1, DefaultSettings);
        var e2 = new ApplicationEngineTransactionExecutor(s2, DefaultSettings);

        var r1 = await e1.ExecuteAsync(serialized, Ctx, BlockCtx);
        var r2 = await e2.ExecuteAsync(serialized, Ctx, BlockCtx);

        StringAssert.StartsWith(r1.FailureReason, "engine setup failed");
        StringAssert.StartsWith(r2.FailureReason, "engine setup failed");
    }
}
