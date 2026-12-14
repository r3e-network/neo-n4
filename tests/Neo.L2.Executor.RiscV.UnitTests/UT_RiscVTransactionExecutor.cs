using Neo.Extensions.IO;
using Neo.L2.Persistence;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Iterators;
using Neo.SmartContract.Native;
using Neo.VM;
using Neo.VM.Types;
using Array = Neo.VM.Types.Array;

namespace Neo.L2.Executor.RiscV.UnitTests;

/// <summary>Atomicity, overlay, runtime-context, and effect tests for stateful RISC-V execution.</summary>
[TestClass]
public class UT_RiscVTransactionExecutor
{
    [TestMethod]
    public void Constructor_RejectsNonPositiveGasLimit()
    {
        using var store = RiscVTestData.CreateStore();

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new RiscVTransactionExecutor(
                store,
                RiscVTestData.Settings,
                gasLimit: 0));
    }

    [TestMethod]
    public async Task ResolvedContractScriptMismatch_FailsBeforeRunner()
    {
        var runnerCalled = false;
        using var store = RiscVTestData.CreateStore();
        var contract = RiscVTestData.BuildContract([(byte)OpCode.RET]);
        var executor = new RiscVTransactionExecutor(
            store,
            RiscVTestData.Settings,
            contractResolver: (_, _) => contract,
            runner: (_, context) =>
            {
                runnerCalled = true;
                return RiscVTestData.Halt(context);
            });

        var result = await executor.ExecuteAsync(
            RiscVTestData.BuildTransaction([(byte)OpCode.PUSH1, (byte)OpCode.RET]),
            RiscVTestData.Context, RiscVTestData.BlockContext);

        Assert.IsFalse(runnerCalled);
        Assert.IsFalse(result.Receipt.Success);
        StringAssert.Contains(result.FailureReason, "host context setup failed");
    }

    [TestMethod]
    public async Task NativeLoaderFailure_PropagatesInsteadOfReturningReceipt()
    {
        using var store = RiscVTestData.CreateStore();
        var executor = Executor(
            store,
            (_, _) => throw new DllNotFoundException("missing native library"));

        await Assert.ThrowsExactlyAsync<DllNotFoundException>(
            async () => await executor.ExecuteAsync(
                RiscVTestData.BuildTransaction([(byte)OpCode.RET]),
                RiscVTestData.Context, RiscVTestData.BlockContext));
    }

    [TestMethod]
    public async Task Halt_UsesNativeFeeAndReturnsCanonicalEmptyEffects()
    {
        using var store = RiscVTestData.CreateStore();
        var executor = Executor(store, (_, context) => RiscVTestData.Halt(context, 12_345));

        var result = await executor.ExecuteAsync(
            RiscVTestData.BuildTransaction([(byte)OpCode.RET]),
            RiscVTestData.Context, RiscVTestData.BlockContext);

        Assert.AreEqual(TransactionEffectsProfile.CanonicalNativeV1, executor.EffectsProfile);
        Assert.IsTrue(result.Receipt.Success, result.FailureReason);
        Assert.AreEqual(2, result.Receipt.GasConsumed);
        Assert.AreEqual(UInt256.Zero, result.Receipt.StorageDeltaHash);
        Assert.AreEqual(UInt256.Zero, result.Receipt.EventsHash);
        RiscVTestData.AssertReceiptEffectsAreSameSource(result);
    }

    [TestMethod]
    public async Task Halt_CommitsReadThroughPutDeleteAndBeforeImages()
    {
        var script = new byte[] { (byte)OpCode.RET };
        var contract = RiscVTestData.BuildContract(script);
        var existingKey = new byte[] { 0x20 };
        var deletedKey = new byte[] { 0x30 };
        var newKey = new byte[] { 0x10 };
        using var store = RiscVTestData.CreateStore();
        PutContractValue(store, contract.Id, existingKey, [0x01]);
        PutContractValue(store, contract.Id, deletedKey, [0x03]);
        var executor = Executor(
            store,
            (_, context) =>
            {
                var storageContext = GetStorageContext(context);
                var before = context.InvokeSyscall(
                    ApplicationEngine.System_Storage_Get,
                    [new ByteString(existingKey), storageContext]);
                CollectionAssert.AreEqual(new byte[] { 0x01 }, before[^1].GetSpan().ToArray());

                context.InvokeSyscall(
                    ApplicationEngine.System_Storage_Put,
                    [new ByteString(new byte[] { 0x02 }), new ByteString(existingKey), storageContext]);
                context.InvokeSyscall(
                    ApplicationEngine.System_Storage_Put,
                    [new ByteString(new byte[] { 0x04 }), new ByteString(newKey), storageContext]);
                context.InvokeSyscall(
                    ApplicationEngine.System_Storage_Delete,
                    [new ByteString(deletedKey), storageContext]);
                return RiscVTestData.Halt(context);
            },
            contract);

        var result = await executor.ExecuteAsync(
            RiscVTestData.BuildTransaction(script),
            RiscVTestData.Context, RiscVTestData.BlockContext);

        Assert.IsTrue(result.Receipt.Success, result.FailureReason);
        CollectionAssert.AreEqual(new byte[] { 0x02 }, GetContractValue(store, contract.Id, existingKey));
        CollectionAssert.AreEqual(new byte[] { 0x04 }, GetContractValue(store, contract.Id, newKey));
        Assert.IsNull(GetContractValue(store, contract.Id, deletedKey));
        Assert.AreEqual(3, result.Effects.StorageChanges.Count);
        CollectionAssert.AreEqual(newKey, result.Effects.StorageChanges[0].Key.Span[sizeof(int)..].ToArray());
        CollectionAssert.AreEqual(new byte[] { 0x01 }, result.Effects.StorageChanges[1].OldValue!.Value.ToArray());
        CollectionAssert.AreEqual(new byte[] { 0x02 }, result.Effects.StorageChanges[1].NewValue!.Value.ToArray());
        Assert.AreEqual(Neo.L2.Executor.Effects.CanonicalStorageOperation.Delete, result.Effects.StorageChanges[2].Operation);
        Assert.AreNotEqual(UInt256.Zero, result.Receipt.StorageDeltaHash);
        RiscVTestData.AssertReceiptEffectsAreSameSource(result);
    }

    [TestMethod]
    public async Task Fault_RollsBackStorageAndNotifications()
    {
        var script = new byte[] { (byte)OpCode.RET };
        var contract = ContractWithChangedEvent(script);
        var key = new byte[] { 0x01 };
        using var store = RiscVTestData.CreateStore();
        var executor = Executor(
            store,
            (_, context) =>
            {
                var storageContext = GetStorageContext(context);
                context.InvokeSyscall(
                    ApplicationEngine.System_Storage_Put,
                    [new ByteString(new byte[] { 0x99 }), new ByteString(key), storageContext]);
                EmitChanged(context, 7, [0xA0]);
                return RiscVTestData.Fault(context);
            },
            contract);

        var result = await executor.ExecuteAsync(
            RiscVTestData.BuildTransaction(script),
            RiscVTestData.Context, RiscVTestData.BlockContext);

        Assert.IsFalse(result.Receipt.Success);
        Assert.IsNull(GetContractValue(store, contract.Id, key));
        Assert.AreEqual(UInt256.Zero, result.Receipt.StorageDeltaHash);
        Assert.AreEqual(UInt256.Zero, result.Receipt.EventsHash);
        Assert.AreSame(Neo.L2.Executor.Effects.CanonicalExecutionEffects.Empty, result.Effects);
    }

    [TestMethod]
    public async Task UnsupportedConsensusSyscall_FaultsAndRollsBack()
    {
        var script = new byte[] { (byte)OpCode.RET };
        var contract = RiscVTestData.BuildContract(script);
        var key = new byte[] { 0x01 };
        using var store = RiscVTestData.CreateStore();
        var executor = Executor(
            store,
            (_, context) =>
            {
                var storageContext = GetStorageContext(context);
                context.InvokeSyscall(
                    ApplicationEngine.System_Storage_Put,
                    [new ByteString(new byte[] { 0x05 }), new ByteString(key), storageContext]);
                context.InvokeSyscall(
                    ApplicationEngine.System_Contract_Call,
                    System.Array.Empty<StackItem>());
                return RiscVTestData.Halt(context);
            },
            contract);

        var result = await executor.ExecuteAsync(
            RiscVTestData.BuildTransaction(script),
            RiscVTestData.Context, RiscVTestData.BlockContext);

        Assert.IsFalse(result.Receipt.Success);
        Assert.IsNull(GetContractValue(store, contract.Id, key));
        Assert.AreEqual(UInt256.Zero, result.Receipt.StorageDeltaHash);
    }

    [TestMethod]
    public async Task CallbackOutOfGas_RollsBackWithoutDummySuccess()
    {
        var script = new byte[] { (byte)OpCode.RET };
        var contract = RiscVTestData.BuildContract(script);
        var key = new byte[] { 0x01 };
        using var store = RiscVTestData.CreateStore();
        var executor = new RiscVTransactionExecutor(
            store,
            RiscVTestData.Settings,
            gasLimit: 100,
            contractResolver: (_, _) => contract,
            runner: (_, context) =>
            {
                var storageContext = GetStorageContext(context);
                context.InvokeSyscall(
                    ApplicationEngine.System_Storage_Put,
                    [new ByteString(new byte[] { 0x07 }), new ByteString(key), storageContext]);
                return RiscVTestData.Halt(context);
            });

        var result = await executor.ExecuteAsync(
            RiscVTestData.BuildTransaction(script),
            RiscVTestData.Context, RiscVTestData.BlockContext);

        Assert.IsFalse(result.Receipt.Success);
        Assert.IsNull(GetContractValue(store, contract.Id, key));
        Assert.IsTrue(result.Receipt.GasConsumed > 0);
    }

    [TestMethod]
    public async Task Find_MergesOverlayAndReturnsLexicographicOrder()
    {
        var script = new byte[] { (byte)OpCode.RET };
        var contract = RiscVTestData.BuildContract(script);
        using var store = RiscVTestData.CreateStore();
        PutContractValue(store, contract.Id, [0xAA, 0x02], [0x22]);
        PutContractValue(store, contract.Id, [0xAA, 0x03], [0x33]);
        var observedKeys = new List<byte[]>();
        var executor = Executor(
            store,
            (_, context) =>
            {
                var storageContext = GetStorageContext(context);
                context.InvokeSyscall(
                    ApplicationEngine.System_Storage_Put,
                    [new ByteString(new byte[] { 0x11 }), new ByteString(new byte[] { 0xAA, 0x01 }), storageContext]);
                context.InvokeSyscall(
                    ApplicationEngine.System_Storage_Delete,
                    [new ByteString(new byte[] { 0xAA, 0x02 }), storageContext]);
                var find = context.InvokeSyscall(
                    ApplicationEngine.System_Storage_Find,
                    [new Integer((byte)FindOptions.None), new ByteString(new byte[] { 0xAA }), storageContext]);
                var iterator = find[^1];
                while (context.InvokeSyscall(ApplicationEngine.System_Iterator_Next, [iterator])[^1].GetBoolean())
                {
                    var value = context.InvokeSyscall(ApplicationEngine.System_Iterator_Value, [iterator])[^1];
                    observedKeys.Add(((Array)value)[0].GetSpan().ToArray());
                }
                return RiscVTestData.Halt(context);
            },
            contract);

        var result = await executor.ExecuteAsync(
            RiscVTestData.BuildTransaction(script),
            RiscVTestData.Context, RiscVTestData.BlockContext);

        Assert.IsTrue(result.Receipt.Success, result.FailureReason);
        Assert.AreEqual(2, observedKeys.Count);
        CollectionAssert.AreEqual(new byte[] { 0xAA, 0x01 }, observedKeys[0]);
        CollectionAssert.AreEqual(new byte[] { 0xAA, 0x03 }, observedKeys[1]);
    }

    [TestMethod]
    public async Task Notify_BindsOrderedFullCanonicalStackState()
    {
        var first = await ExecuteNotificationAsync(7, [0xA0], nonce: 1);
        var second = await ExecuteNotificationAsync(8, [0xA0], nonce: 2);
        var third = await ExecuteNotificationAsync(7, [0xA1], nonce: 3);

        Assert.IsTrue(first.Receipt.Success);
        Assert.AreNotEqual(UInt256.Zero, first.Receipt.EventsHash);
        Assert.AreNotEqual(first.Receipt.EventsHash, second.Receipt.EventsHash);
        Assert.AreNotEqual(first.Receipt.EventsHash, third.Receipt.EventsHash);
        Assert.AreEqual(1, first.Effects.Events.Count);
        Assert.AreEqual("Changed", first.Effects.Events[0].EventName);
        RiscVTestData.AssertReceiptEffectsAreSameSource(first);
    }

    [TestMethod]
    public async Task RuntimeContextAndCheckWitness_MatchTransactionAndFirstBlock()
    {
        var signer = UInt160.Parse("0x2222222222222222222222222222222222222222");
        using var store = RiscVTestData.CreateStore();
        var executor = Executor(
            store,
            (_, context) =>
            {
                var time = context.InvokeSyscall(
                    ApplicationEngine.System_Runtime_GetTime,
                    System.Array.Empty<StackItem>())[^1].GetInteger();
                var network = context.InvokeSyscall(
                    ApplicationEngine.System_Runtime_GetNetwork,
                    System.Array.Empty<StackItem>())[^1].GetInteger();
                var container = context.InvokeSyscall(
                    ApplicationEngine.System_Runtime_GetScriptContainer,
                    System.Array.Empty<StackItem>())[^1];
                var signers = context.InvokeSyscall(
                    ApplicationEngine.System_Runtime_CurrentSigners,
                    System.Array.Empty<StackItem>())[^1];
                var witnessed = context.InvokeSyscall(
                    ApplicationEngine.System_Runtime_CheckWitness,
                    [new ByteString(signer.GetSpan().ToArray())])[^1].GetBoolean();

                Assert.AreEqual((System.Numerics.BigInteger)RiscVTestData.BlockContext.BlockTimestamp, time);
                Assert.AreEqual((System.Numerics.BigInteger)RiscVTestData.Context.Network, network);
                Assert.IsInstanceOfType<Array>(container);
                Assert.AreEqual(1, ((Array)signers).Count);
                Assert.IsTrue(witnessed);
                return RiscVTestData.Halt(context);
            });

        var result = await executor.ExecuteAsync(
            RiscVTestData.BuildTransaction([(byte)OpCode.RET], signer: signer),
            RiscVTestData.Context, RiscVTestData.BlockContext);

        Assert.IsTrue(result.Receipt.Success);
    }

    [TestMethod]
    public async Task PersistingBlock_MapsPerBlockContextIndexAndTimestamp()
    {
        // The synthetic persisted block header must carry the executing L2 block's index and
        // timestamp (the per-block header seam), never the batch context's L1 finalized height
        // or frozen first-block timestamp — RiscVTestData.BlockContext is deliberately distinct
        // from both so a regression to the batch-level values flips these assertions.
        ulong? observedIndex = null;
        ulong? observedTimestamp = null;
        using var store = RiscVTestData.CreateStore();
        var executor = Executor(
            store,
            (_, context) =>
            {
                observedIndex = context.PersistingBlock.Index;
                observedTimestamp = context.PersistingBlock.Timestamp;
                return RiscVTestData.Halt(context);
            });

        var result = await executor.ExecuteAsync(
            RiscVTestData.BuildTransaction([(byte)OpCode.RET]),
            RiscVTestData.Context, RiscVTestData.BlockContext);

        Assert.IsTrue(result.Receipt.Success);
        Assert.IsNotNull(observedIndex, "the runner never observed the persisted block");
        Assert.IsNotNull(observedTimestamp, "the runner never observed the persisted block");
        Assert.AreEqual(RiscVTestData.BlockContext.BlockIndex, observedIndex!.Value);
        Assert.AreEqual(RiscVTestData.BlockContext.BlockTimestamp, observedTimestamp!.Value);
    }

    [TestMethod]
    public async Task RuntimeBurnGas_ChargesDescriptorAndAmountExactlyOnce()
    {
        const long amount = 123;
        using var store = RiscVTestData.CreateStore();
        var feeFactor = NativeContract.Policy.GetExecFeeFactor(new L2DataCacheAdapter(store));
        var expected = checked(ApplicationEngine.System_Runtime_BurnGas.FixedPrice * feeFactor + amount);
        var executor = Executor(
            store,
            (_, context) =>
            {
                var stack = context.InvokeSyscall(
                    ApplicationEngine.System_Runtime_BurnGas,
                    [new Integer(amount)]);

                Assert.AreEqual(0, stack.Count);
                Assert.AreEqual(expected, context.HostFeeConsumed);
                return RiscVTestData.Halt(context, nativeFeePico: 0);
            });

        var result = await executor.ExecuteAsync(
            RiscVTestData.BuildTransaction([(byte)OpCode.RET]),
            RiscVTestData.Context, RiscVTestData.BlockContext);

        Assert.IsTrue(result.Receipt.Success, result.FailureReason);
        Assert.AreEqual(expected, result.Receipt.GasConsumed);
    }

    [TestMethod]
    public async Task Cancellation_ReportedAsRunnerFaultDoesNotConsumeNonce()
    {
        using var store = RiscVTestData.CreateStore();
        using var cancellation = new CancellationTokenSource();
        var tx = RiscVTestData.BuildTransaction([(byte)OpCode.RET]);
        var executor = Executor(store, (_, context) =>
        {
            cancellation.Cancel();
            return RiscVTestData.Fault(context);
        });

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            executor.ExecuteAsync(tx, RiscVTestData.Context, RiscVTestData.BlockContext, cancellation.Token).AsTask());
        var retry = await executor.ExecuteAsync(tx, RiscVTestData.Context, RiscVTestData.BlockContext);
        Assert.IsFalse(retry.Receipt.Success);
        Assert.AreEqual("fault", retry.FailureReason);
        var duplicate = await executor.ExecuteAsync(tx, RiscVTestData.Context, RiscVTestData.BlockContext);
        StringAssert.StartsWith(duplicate.FailureReason, "duplicate sender nonce");
    }

    [TestMethod]
    public async Task BatchDecode_RejectsTrailingBytesBeforeRunningAnyTransaction()
    {
        using var store = RiscVTestData.CreateStore();
        int runs = 0;
        var executor = Executor(store, (_, context) =>
        {
            runs++;
            return RiscVTestData.Halt(context);
        });
        var batch = new ReferenceBatchExecutor(executor, new DerivedPostStateRootOracle());
        var tx = RiscVTestData.BuildTransaction([(byte)OpCode.RET]);
        byte[] trailing = [.. RiscVTestData.BuildTransaction([(byte)OpCode.RET], nonce: 2), 0];
        var request = new BatchExecutionRequest
        {
            ChainId = 1001,
            BatchNumber = 1,
            PreStateRoot = UInt256.Zero,
            Transactions = [tx, trailing],
            L1MessagesConsumed = [],
            BlockContext = RiscVTestData.Context,
            BlockTimeline = [new L2BatchBlock
            {
                BlockIndex = 777, BlockTimestamp = RiscVTestData.BlockContext.BlockTimestamp, TransactionCount = 2,
            }],
        };

        var error = await Assert.ThrowsExactlyAsync<System.IO.InvalidDataException>(
            () => batch.ApplyBatchAsync(request).AsTask());
        StringAssert.Contains(error.Message, "Transactions[1]");
        Assert.AreEqual(0, runs);
        var diagnostic = await executor.ExecuteAsync(trailing, RiscVTestData.Context, RiscVTestData.BlockContext);
        Assert.IsFalse(diagnostic.Receipt.Success);
        Assert.AreEqual(0, runs);
    }

    [TestMethod]
    [DataRow("resolver")]
    [DataRow("halt")]
    [DataRow("fault")]
    public async Task CallbackIdentity_RejectsChangedSignerBeforeCommitAndAllowsRetry(string stage)
    {
        using var store = RiscVTestData.CreateStore();
        var script = new byte[] { (byte)OpCode.RET };
        var contract = RiscVTestData.BuildContract(script);
        var tx = RiscVTestData.BuildTransaction(script);
        var key = new byte[] { 0x39 };
        var calls = 0;
        var change = true;
        var executor = new RiscVTransactionExecutor(store, RiscVTestData.Settings,
            contractResolver: (transaction, _) =>
            {
                if (change && stage == "resolver") ChangeSigner(transaction);
                return contract;
            },
            runner: (_, context) =>
            {
                calls++;
                var storage = GetStorageContext(context);
                context.InvokeSyscall(ApplicationEngine.System_Storage_Put,
                    [new ByteString(new byte[] { 9 }), new ByteString(key), storage]);
                if (change && stage != "resolver") ChangeSigner(context.Transaction);
                return change && stage == "fault" ? RiscVTestData.Fault(context) : RiscVTestData.Halt(context);
            });

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            executor.ExecuteAsync(tx, RiscVTestData.Context, RiscVTestData.BlockContext).AsTask());
        StringAssert.Contains(error.Message, "inconsistent transaction hash");
        Assert.AreEqual(stage == "resolver" ? 0 : 1, calls);
        Assert.IsNull(GetContractValue(store, contract.Id, key));
        change = false;
        var retry = await executor.ExecuteAsync(tx, RiscVTestData.Context, RiscVTestData.BlockContext);
        Assert.IsTrue(retry.Receipt.Success, retry.FailureReason);
        CollectionAssert.AreEqual(new byte[] { 9 }, GetContractValue(store, contract.Id, key));

        static void ChangeSigner(Neo.Network.P2P.Payloads.Transaction transaction)
        {
            // Replacing an element inside Signers does not invalidate the cached ID.
            _ = transaction.Hash;
            transaction.Signers[0].Account = UInt160.Parse("0x" + new string('1', 40));
        }
    }

    private static BatchExecutionRequest NativeBatch(UInt256 preStateRoot, byte[] script, int count)
        => new()
        {
            ChainId = 1001,
            BatchNumber = 1,
            PreStateRoot = preStateRoot,
            Transactions = Enumerable.Range(1, count).Select(index =>
                (ReadOnlyMemory<byte>)RiscVTestData.BuildTransaction(script, (uint)index)).ToArray(),
            L1MessagesConsumed = [],
            BlockContext = RiscVTestData.Context,
            BlockTimeline = [new L2BatchBlock
            {
                BlockIndex = 777, BlockTimestamp = RiscVTestData.BlockContext.BlockTimestamp, TransactionCount = count,
            }],
        };

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BatchAtomicity_LateHostFailureRollsBackWritesAndNoncesThenRetryCommits(bool rocks)
    {
        var path = Directory.CreateTempSubdirectory("neo-batch-").FullName;
        try
        {
            using IL2KeyValueStore store = rocks ? new RocksDbKeyValueStore(path) : new InMemoryKeyValueStore();
            NeoVMGenesisBootstrap.Run(store, RiscVTestData.Settings);
            var script = new byte[] { (byte)OpCode.RET };
            var contract = RiscVTestData.BuildContract(script);
            var key = new byte[] { 0x19 };
            var oracle = new MerkleStatePostStateRootOracle(store);
            var pre = await oracle.ResolveAsync(UInt256.Zero, UInt256.Zero, RiscVTestData.Context);
            var request = NativeBatch(pre, script, 3);
            bool abort = true;
            var calls = new List<uint>();
            var visible = new List<byte>();
            var exposed = false;
            var executor = new RiscVTransactionExecutor(store, RiscVTestData.Settings,
                contractResolver: (_, _) => contract,
                runner: (_, context) =>
                {
                    var nonce = context.Transaction.Nonce;
                    calls.Add(nonce);
                    exposed |= GetContractValue(store, contract.Id, key) is not null;
                    var storage = GetStorageContext(context);
                    if (nonce > 1)
                    {
                        var read = context.InvokeSyscall(ApplicationEngine.System_Storage_Get, [new ByteString(key), storage]);
                        visible.Add(read[^1].GetSpan()[0]);
                    }
                    if (abort && nonce == 3) throw new DllNotFoundException("host interrupted");
                    context.InvokeSyscall(ApplicationEngine.System_Storage_Put,
                        [new ByteString(new byte[] { (byte)nonce }), new ByteString(key), storage]);
                    return nonce == 2 ? RiscVTestData.Fault(context) : RiscVTestData.Halt(context);
                });
            var batch = new ReferenceBatchExecutor(executor, oracle);
            await Assert.ThrowsExactlyAsync<DllNotFoundException>(() => batch.ApplyBatchAsync(request).AsTask());
            Assert.IsNull(GetContractValue(store, contract.Id, key));
            Assert.AreEqual(pre, await oracle.ResolveAsync(UInt256.Zero, UInt256.Zero, RiscVTestData.Context));

            abort = false;
            var result = await batch.ApplyBatchAsync(request);
            CollectionAssert.AreEqual(new uint[] { 1, 2, 3, 1, 2, 3 }, calls);
            CollectionAssert.AreEqual(new byte[] { 1, 1, 1, 1 }, visible);
            Assert.IsFalse(exposed);
            CollectionAssert.AreEqual(new byte[] { 3 }, GetContractValue(store, contract.Id, key));
            Assert.AreNotEqual(pre, result.PostStateRoot);
            Assert.AreEqual(result.PostStateRoot, await oracle.ResolveAsync(pre, result.ReceiptRoot, request.BlockContext));
            foreach (var tx in request.Transactions)
            {
                var repeated = await executor.ExecuteAsync(tx, request.BlockContext, RiscVTestData.BlockContext);
                StringAssert.StartsWith(repeated.FailureReason, "duplicate sender nonce");
            }
        }
        finally { Directory.Delete(path, recursive: true); }
    }

    [TestMethod]
    public async Task BatchAtomicity_RejectsUnrelatedConcurrentWriteAndAllowsCleanRetry()
    {
        using var store = RiscVTestData.CreateStore();
        var script = new byte[] { (byte)OpCode.RET };
        var contract = RiscVTestData.BuildContract(script);
        var key = new byte[] { 0x27 };
        var unrelated = new byte[] { 0xff, 0x61 };
        var collector = new PausedCollector();
        using var state = new Neo.L2.Executor.State.KeyedStateStore(store);
        var request = NativeBatch(state.ComputeRoot(), script, 1);
        var executor = new RiscVTransactionExecutor(store, RiscVTestData.Settings,
            collector: collector, contractResolver: (_, _) => contract,
            runner: (_, context) =>
            {
                context.InvokeSyscall(ApplicationEngine.System_Storage_Put,
                    [new ByteString(new byte[] { 0x37 }), new ByteString(key), GetStorageContext(context)]);
                return RiscVTestData.Halt(context);
            });
        var batch = new ReferenceBatchExecutor(executor, new Neo.L2.Executor.State.KeyedStateRootOracle(state));
        var pending = batch.ApplyBatchAsync(request).AsTask();
        Assert.IsTrue(collector.Entered);
        store.Put(unrelated, [0x10]);
        collector.Resume();
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => pending);
        StringAssert.Contains(error.Message, "changed concurrently");
        CollectionAssert.AreEqual(new byte[] { 0x10 }, store.Get(unrelated));
        Assert.IsNull(GetContractValue(store, contract.Id, key));

        var retry = await batch.ApplyBatchAsync(request with { PreStateRoot = state.ComputeRoot() });
        Assert.AreEqual(state.ComputeRoot(), retry.PostStateRoot);
        CollectionAssert.AreEqual(new byte[] { 0x37 }, GetContractValue(store, contract.Id, key));
    }

    [TestMethod]
    public async Task BatchAtomicity_ProvisionalNonceCannotProduceAReceiptInAnotherBatch()
    {
        using var store = RiscVTestData.CreateStore();
        using var cancellation = new CancellationTokenSource();
        var collector = new PausedCollector();
        var executor = new RiscVTransactionExecutor(store, RiscVTestData.Settings,
            collector: collector, runner: (_, context) => RiscVTestData.Halt(context));
        var oracle = new MerkleStatePostStateRootOracle(store);
        var pre = await oracle.ResolveAsync(UInt256.Zero, UInt256.Zero, RiscVTestData.Context);
        var batch = new ReferenceBatchExecutor(executor, oracle);
        var request = NativeBatch(pre, [(byte)OpCode.RET], 1);
        var pending = batch.ApplyBatchAsync(request, cancellation.Token).AsTask();
        Assert.IsTrue(collector.Entered);
        try
        {
            var conflict = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => batch.ApplyBatchAsync(request).AsTask());
            StringAssert.Contains(conflict.Message, "in-flight");
        }
        finally
        {
            cancellation.Cancel();
            collector.Resume();
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => pending);
        }

        var retry = await batch.ApplyBatchAsync(request);
        Assert.IsGreaterThan(0L, retry.GasConsumed);
    }

    [TestMethod]
    public async Task BatchAtomicity_DuplicateNonceInsideOneBatchRemainsAReceipt()
    {
        using var store = RiscVTestData.CreateStore();
        var oracle = new MerkleStatePostStateRootOracle(store);
        var pre = await oracle.ResolveAsync(UInt256.Zero, UInt256.Zero, RiscVTestData.Context);
        int runs = 0;
        var executor = Executor(store, (_, context) =>
        {
            runs++;
            return RiscVTestData.Halt(context);
        });
        var batch = new ReferenceBatchExecutor(executor, oracle);
        var request = NativeBatch(pre, [(byte)OpCode.RET], 2);
        var tx = request.Transactions[0];
        var result = await batch.ApplyBatchAsync(request with { Transactions = [tx, tx] });
        Assert.AreEqual(1, runs);
        Assert.AreEqual(pre, result.PostStateRoot);
        Assert.AreNotEqual(UInt256.Zero, result.ReceiptRoot);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BatchAtomicity_PostRootFailureRollsBackAndRetrySurvivesRocksDbReopen(bool lateWrite)
    {
        var path = Directory.CreateTempSubdirectory("neo-batch-root-").FullName;
        try
        {
            var script = new byte[] { (byte)OpCode.RET };
            var contract = RiscVTestData.BuildContract(script);
            var key = new byte[] { 0x5a };
            var lateKey = new byte[] { 0x64 };
            UInt256 committedRoot;
            using (var store = new RocksDbKeyValueStore(path))
            {
                NeoVMGenesisBootstrap.Run(store, RiscVTestData.Settings);
                var oracle = new MerkleStatePostStateRootOracle(store);
                var pre = await oracle.ResolveAsync(UInt256.Zero, UInt256.Zero, RiscVTestData.Context);
                var request = NativeBatch(pre, script, 1);
                var executor = new RiscVTransactionExecutor(store, RiscVTestData.Settings,
                    contractResolver: (_, _) => contract,
                    runner: (_, context) =>
                    {
                        context.InvokeSyscall(ApplicationEngine.System_Storage_Put,
                            [new ByteString(new byte[] { 0x92 }), new ByteString(key), GetStorageContext(context)]);
                        return RiscVTestData.Halt(context);
                    });
                var failing = new ReferenceBatchExecutor(executor, new PostRootProbe(store, lateWrite, lateKey));
                var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => failing.ApplyBatchAsync(request).AsTask());
                StringAssert.Contains(error.Message, lateWrite ? "frozen" : "post-root probe");
                Assert.AreEqual(pre, await oracle.ResolveAsync(pre, UInt256.Zero, request.BlockContext));
                Assert.IsNull(GetContractValue(store, contract.Id, key));
                Assert.IsFalse(store.Contains(lateKey));

                var retry = new ReferenceBatchExecutor(executor, oracle);
                var result = await retry.ApplyBatchAsync(request);
                committedRoot = result.PostStateRoot;
                Assert.AreNotEqual(pre, committedRoot);
            }
            using var reopened = RocksDbKeyValueStore.OpenReadOnly(path);
            CollectionAssert.AreEqual(new byte[] { 0x92 }, GetContractValue(reopened, contract.Id, key));
            Assert.IsFalse(reopened.Contains(lateKey));
            var reopenedRoot = await new MerkleStatePostStateRootOracle(reopened)
                .ResolveAsync(UInt256.Zero, UInt256.Zero, RiscVTestData.Context);
            Assert.AreEqual(committedRoot, reopenedRoot);
        }
        finally { Directory.Delete(path, recursive: true); }
    }

    private sealed class PostRootProbe(IL2KeyValueStore state, bool lateWrite, byte[] key)
        : IPostStateRootOracle, IBatchStateBinding<IPostStateRootOracle>
    {
        public IPostStateRootOracle BindToBatch(IL2KeyValueStore source, IL2KeyValueStore staged)
        {
            Assert.AreSame(state, source);
            Assert.AreNotSame(source, staged);
            return new PostRootProbe(staged, lateWrite, key);
        }

        public async ValueTask<UInt256> ResolveAsync(UInt256 preStateRoot, UInt256 receiptRoot,
            BatchBlockContext blockContext, CancellationToken cancellationToken = default)
        {
            var root = await new MerkleStatePostStateRootOracle(state)
                .ResolveAsync(preStateRoot, receiptRoot, blockContext, cancellationToken);
            if (receiptRoot == UInt256.Zero) return root;
            if (!lateWrite) throw new InvalidOperationException("post-root probe");
            state.Put(key, [1]);
            return root;
        }
    }

    [TestMethod]
    public async Task BatchAtomicity_RejectsAnOracleForAnotherStoreEvenWithTheSameRoot()
    {
        using var store = RiscVTestData.CreateStore();
        using var other = RiscVTestData.CreateStore();
        var executor = Executor(store, (_, context) => RiscVTestData.Halt(context));
        var oracle = new MerkleStatePostStateRootOracle(other);
        var pre = await oracle.ResolveAsync(UInt256.Zero, UInt256.Zero, RiscVTestData.Context);
        var batch = new ReferenceBatchExecutor(executor, oracle);
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            batch.ApplyBatchAsync(NativeBatch(pre, [(byte)OpCode.RET], 1)).AsTask());
        StringAssert.Contains(error.Message, "state store");
    }

    [TestMethod]
    public async Task BatchAtomicity_RejectsWrongRootBeforeStartingExecution()
    {
        using var store = RiscVTestData.CreateStore();
        int runs = 0;
        var executor = Executor(store, (_, context) =>
        {
            runs++;
            return RiscVTestData.Halt(context);
        });
        var batch = new ReferenceBatchExecutor(executor, new MerkleStatePostStateRootOracle(store));
        var request = NativeBatch(UInt256.Zero, [(byte)OpCode.RET], 1);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => batch.ApplyBatchAsync(request).AsTask());
        Assert.AreEqual(0, runs);
    }

    [TestMethod]
    public async Task CommitConflict_AbortsBatchBeforeNextTransactionAndAllowsRetry()
    {
        using var store = RiscVTestData.CreateStore();
        var script = new byte[] { (byte)OpCode.RET };
        var tx = RiscVTestData.BuildTransaction(script);
        var contract = RiscVTestData.BuildContract(script);
        var collector = new PausedCollector();
        var key = new byte[] { 0x02 };
        int runs = 0;
        var executor = new RiscVTransactionExecutor(store, RiscVTestData.Settings,
            collector: collector,
            contractResolver: (_, _) => contract,
            runner: (_, context) =>
            {
                runs++;
                context.InvokeSyscall(ApplicationEngine.System_Storage_Put,
                    [new ByteString(new byte[] { 0x44 }), new ByteString(key), GetStorageContext(context)]);
                return RiscVTestData.Halt(context);
            });
        var batch = new ReferenceBatchExecutor(executor, new DerivedPostStateRootOracle());
        var request = new BatchExecutionRequest
        {
            ChainId = 1001,
            BatchNumber = 1,
            PreStateRoot = UInt256.Zero,
            Transactions = [tx, RiscVTestData.BuildTransaction(script, nonce: 2)],
            L1MessagesConsumed = [],
            BlockContext = RiscVTestData.Context,
            BlockTimeline = [new L2BatchBlock
            {
                BlockIndex = 777, BlockTimestamp = RiscVTestData.BlockContext.BlockTimestamp, TransactionCount = 2,
            }],
        };

        var pending = batch.ApplyBatchAsync(request).AsTask();
        Assert.IsTrue(collector.Entered);
        PutContractValue(store, contract.Id, key, [0x66]);
        collector.Resume();
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => pending);
        StringAssert.Contains(error.Message, "changed concurrently");
        Assert.AreEqual(1, runs);
        CollectionAssert.AreEqual(new byte[] { 0x66 }, GetContractValue(store, contract.Id, key));
        var retry = await executor.ExecuteAsync(tx, RiscVTestData.Context, RiscVTestData.BlockContext);
        Assert.IsTrue(retry.Receipt.Success, retry.FailureReason);
        CollectionAssert.AreEqual(new byte[] { 0x44 }, GetContractValue(store, contract.Id, key));
    }

    [TestMethod]
    public async Task Cancellation_WhileCollectingRollsBackStorageAndReleasesOnlyTheCancelledAttempt()
    {
        using var store = RiscVTestData.CreateStore();
        using var cancellation = new CancellationTokenSource();
        var script = new byte[] { (byte)OpCode.RET };
        var tx = RiscVTestData.BuildTransaction(script);
        var contract = RiscVTestData.BuildContract(script);
        var collector = new PausedCollector();
        var key = new byte[] { 0x01 };
        var executor = new RiscVTransactionExecutor(store, RiscVTestData.Settings,
            collector: collector,
            contractResolver: (_, _) => contract,
            runner: (_, context) =>
            {
                context.InvokeSyscall(ApplicationEngine.System_Storage_Put,
                    [new ByteString(new byte[] { 0x44 }), new ByteString(key), GetStorageContext(context)]);
                return RiscVTestData.Halt(context);
            });

        var pending = executor.ExecuteAsync(tx, RiscVTestData.Context, RiscVTestData.BlockContext, cancellation.Token).AsTask();
        Assert.IsTrue(collector.Entered);
        Assert.IsFalse(pending.IsCompleted);
        var duplicate = await executor.ExecuteAsync(tx, RiscVTestData.Context, RiscVTestData.BlockContext);
        StringAssert.StartsWith(duplicate.FailureReason, "duplicate sender nonce");
        cancellation.Cancel();
        collector.Resume();
        var error = await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => pending);
        Assert.AreEqual(cancellation.Token, error.CancellationToken);
        Assert.IsNull(GetContractValue(store, contract.Id, key));

        var retry = await executor.ExecuteAsync(tx, RiscVTestData.Context, RiscVTestData.BlockContext);
        Assert.IsTrue(retry.Receipt.Success, retry.FailureReason);
        CollectionAssert.AreEqual(new byte[] { 0x44 }, GetContractValue(store, contract.Id, key));
        var repeated = await executor.ExecuteAsync(tx, RiscVTestData.Context, RiscVTestData.BlockContext);
        StringAssert.StartsWith(repeated.FailureReason, "duplicate sender nonce");
    }

    private sealed class PausedCollector : INotificationCollector
    {
        private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Entered { get; private set; }
        public void Resume() => _resume.TrySetResult();

        public async Task<(IReadOnlyList<WithdrawalRequest>, IReadOnlyList<CrossChainMessage>)> CollectAsync(
            Transaction tx, IReadOnlyList<NotifyEventArgs> notifications)
        {
            Entered = true;
            await _resume.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return ([], []);
        }
    }

    [TestMethod]
    public async Task CollectorFailure_RollsBackStagedStorageAndEffects()
    {
        var script = new byte[] { (byte)OpCode.RET };
        var contract = RiscVTestData.BuildContract(script);
        var key = new byte[] { 0x01 };
        using var store = RiscVTestData.CreateStore();
        var executor = new RiscVTransactionExecutor(
            store,
            RiscVTestData.Settings,
            collector: new ThrowingCollector(),
            contractResolver: (_, _) => contract,
            runner: (_, context) =>
            {
                var storageContext = GetStorageContext(context);
                context.InvokeSyscall(
                    ApplicationEngine.System_Storage_Put,
                    [new ByteString(new byte[] { 0x44 }), new ByteString(key), storageContext]);
                return RiscVTestData.Halt(context);
            });

        var result = await executor.ExecuteAsync(
            RiscVTestData.BuildTransaction(script),
            RiscVTestData.Context, RiscVTestData.BlockContext);

        Assert.IsFalse(result.Receipt.Success);
        Assert.IsNull(GetContractValue(store, contract.Id, key));
        Assert.AreSame(Neo.L2.Executor.Effects.CanonicalExecutionEffects.Empty, result.Effects);
    }

    [TestMethod]
    public async Task MalformedTransaction_FailsBeforeRunner()
    {
        var called = false;
        using var store = RiscVTestData.CreateStore();
        var executor = Executor(
            store,
            (_, context) =>
            {
                called = true;
                return RiscVTestData.Halt(context);
            });

        var result = await executor.ExecuteAsync(new byte[] { 0xFF, 0xFE }, RiscVTestData.Context, RiscVTestData.BlockContext);

        Assert.IsFalse(called);
        Assert.IsFalse(result.Receipt.Success);
    }

    [TestMethod]
    public async Task DuplicateNonceGate_IsScopedToTheExecutorObject()
    {
        // The gate is an object-lifetime defense, not a batch- or state-scoped one: the same
        // executor rejects a repeated (sender, nonce) pair even across what would be separate
        // batches. Pin this so the scope cannot silently drift in either direction.
        using var store = RiscVTestData.CreateStore();
        var executor = Executor(store, (_, context) => RiscVTestData.Halt(context));
        var tx = RiscVTestData.BuildTransaction([(byte)OpCode.RET]);

        var first = await executor.ExecuteAsync(tx, RiscVTestData.Context, RiscVTestData.BlockContext);
        Assert.IsTrue(first.Receipt.Success, first.FailureReason);

        var second = await executor.ExecuteAsync(tx, RiscVTestData.Context, RiscVTestData.BlockContext);
        Assert.IsFalse(second.Receipt.Success);
        StringAssert.StartsWith(second.FailureReason, "duplicate sender nonce");
    }

    [TestMethod]
    public async Task DuplicateNonceGate_IsNotSharedAcrossExecutors()
    {
        // A freshly constructed executor starts with an empty gate even against the same
        // state — a host that builds an executor per batch loses cross-batch duplicate
        // detection silently. Pin the boundary as it IS, so any change to that scope is a
        // deliberate decision.
        using var store = RiscVTestData.CreateStore();
        var tx = RiscVTestData.BuildTransaction([(byte)OpCode.RET]);

        var e1 = Executor(store, (_, context) => RiscVTestData.Halt(context));
        var e2 = Executor(store, (_, context) => RiscVTestData.Halt(context));

        var r1 = await e1.ExecuteAsync(tx, RiscVTestData.Context, RiscVTestData.BlockContext);
        var r2 = await e2.ExecuteAsync(tx, RiscVTestData.Context, RiscVTestData.BlockContext);

        Assert.IsTrue(r1.Receipt.Success, r1.FailureReason);
        Assert.IsTrue(r2.Receipt.Success, r2.FailureReason);
    }

    [TestMethod]
    public async Task LocalStoragePut_RequiresNeoVmTopOfStackKeyAndCachesStorageContextHandles()
    {
        var script = new byte[] { (byte)OpCode.RET };
        var contract = RiscVTestData.BuildContract(script);
        using var store = RiscVTestData.CreateStore();
        var executor = Executor(
            store,
            (_, context) =>
            {
                var ctx1 = GetStorageContext(context);
                var ctx2 = GetStorageContext(context);
                // Reusing cached StorageContext produces identical interop handles across calls.
                Assert.AreSame(ctx1.GetInterface<object>(), ctx2.GetInterface<object>());

                var key = new byte[] { 0xAB, 0x01 };
                var value = new byte[] { 0xCD, 0x02 };
                // NeoVM stack order for PutLocal(key, value): value below (stack[^2]), key on top (stack[^1]).
                context.InvokeSyscall(
                    ApplicationEngine.System_Storage_Local_Put,
                    [new ByteString(value), new ByteString(key)]);
                var loaded = context.InvokeSyscall(
                    ApplicationEngine.System_Storage_Local_Get,
                    [new ByteString(key)]);
                CollectionAssert.AreEqual(value, loaded[^1].GetSpan().ToArray());
                return RiscVTestData.Halt(context);
            },
            contract);

        var result = await executor.ExecuteAsync(
            RiscVTestData.BuildTransaction(script),
            RiscVTestData.Context, RiscVTestData.BlockContext);
        Assert.IsTrue(result.Receipt.Success, result.FailureReason);
        CollectionAssert.AreEqual(new byte[] { 0xCD, 0x02 }, GetContractValue(store, contract.Id, [0xAB, 0x01]));
    }

    private static RiscVTransactionExecutor Executor(
        IL2KeyValueStore store,
        RiscVTransactionExecutor.ProgramRunner runner,
        ContractState? contract = null)
        => new(
            store,
            RiscVTestData.Settings,
            contractResolver: contract is null ? null : (_, _) => contract,
            runner: runner);

    private static StackItem GetStorageContext(RiscVHostExecutionContext context)
        => context.InvokeSyscall(
            ApplicationEngine.System_Storage_GetContext,
            System.Array.Empty<StackItem>())[^1];

    private static ContractState ContractWithChangedEvent(byte[] script)
        => RiscVTestData.BuildContract(
            script,
            new ContractEventDescriptor
            {
                Name = "Changed",
                Parameters =
                [
                    new ContractParameterDefinition { Name = "value", Type = ContractParameterType.Integer },
                    new ContractParameterDefinition { Name = "payload", Type = ContractParameterType.ByteArray },
                ],
            });

    private static void EmitChanged(RiscVHostExecutionContext context, int value, byte[] payload)
    {
        context.InvokeSyscall(
            ApplicationEngine.System_Runtime_Notify,
            [
                new Array(null, [new Integer(value), new ByteString(payload)]),
                new ByteString("Changed"u8.ToArray()),
            ]);
    }

    private static async Task<TransactionExecutionResult> ExecuteNotificationAsync(
        int value,
        byte[] payload,
        uint nonce)
    {
        var script = new byte[] { (byte)OpCode.RET };
        var contract = ContractWithChangedEvent(script);
        using var store = RiscVTestData.CreateStore();
        var executor = Executor(
            store,
            (_, context) =>
            {
                EmitChanged(context, value, payload);
                return RiscVTestData.Halt(context);
            },
            contract);
        return await executor.ExecuteAsync(
            RiscVTestData.BuildTransaction(script, nonce),
            RiscVTestData.Context, RiscVTestData.BlockContext);
    }

    private static void PutContractValue(
        IL2KeyValueStore store,
        int contractId,
        byte[] key,
        byte[] value)
        => store.Put(new StorageKey { Id = contractId, Key = key }.ToArray(), value);

    private static byte[]? GetContractValue(
        IL2KeyValueStore store,
        int contractId,
        byte[] key)
        => store.Get(new StorageKey { Id = contractId, Key = key }.ToArray());

    private sealed class ThrowingCollector : INotificationCollector
    {
        public Task<(IReadOnlyList<WithdrawalRequest> withdrawals, IReadOnlyList<CrossChainMessage> messages)>
            CollectAsync(Transaction tx, IReadOnlyList<NotifyEventArgs> notifications)
            => throw new InvalidOperationException("collector failed");
    }
}
