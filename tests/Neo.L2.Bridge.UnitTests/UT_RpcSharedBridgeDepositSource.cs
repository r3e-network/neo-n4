using System.Net.Http;
using System.Numerics;
using Neo.Json;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;

namespace Neo.L2.Bridge.UnitTests;

[TestClass]
public class UT_RpcSharedBridgeDepositSource
{
    private const uint ChainId = 1099;
    private const string Endpoint = "http://l1.example:30332";
    private static readonly UInt160 SharedBridge = UInt160.Parse("0x" + new string('a', 40));
    private static readonly UInt160 L2Bridge = UInt160.Parse("0x" + new string('b', 40));
    private static readonly UInt160 Asset = UInt160.Parse("0x" + new string('c', 40));
    private static readonly UInt160 Recipient = UInt160.Parse("0x" + new string('d', 40));
    private static readonly UInt160 Sender = UInt160.Parse("0x" + new string('e', 40));
    private static readonly UInt256 Block9Hash = UInt256.Parse("0x" + new string('9', 64));
    private static readonly UInt256 Block10Hash = UInt256.Parse("0x" + new string('1', 64));
    private static readonly UInt256 TransactionHash = UInt256.Parse("0x" + new string('2', 64));

    private static SharedBridgeDepositRecord Deposit(ulong nonce)
        => new() { Asset = Asset, Recipient = Recipient, Sender = Sender, Nonce = nonce, Amount = 1_000 };

    private static DepositProcessor CreateProcessor()
    {
        var registry = new AssetRegistry();
        registry.Register(new AssetMapping
        {
            L1Asset = Asset,
            L2Asset = Recipient,
            L2ChainId = ChainId,
            L1Decimals = 8,
            L2Decimals = 8,
            AssetType = AssetType.Gas,
            MintBurn = true,
            LockMint = true,
            Active = true,
        });
        return new DepositProcessor(ChainId, registry);
    }

    [TestMethod]
    public async Task ScanAndProcessReady_LimitsReadsWithoutTakingBatcherReservations()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var client = rpc;
        using var scanner = new RpcSharedBridgeDepositScanner(rpc, SharedBridge, ChainId, store, 10);
        for (ulong nonce = 256; nonce > 0; nonce--) scanner.TrackNonce(nonce * 2);
        var reads = new List<ulong>();
        stub.RegisterRpc((method, args) =>
        {
            if (method == "getblockcount") return new JNumber(1);
            if (method != "invokefunction") return null;
            var nonce = ulong.Parse(args![2]![1]!["value"]!.AsString());
            reads.Add(nonce);
            return InvokeGetDeposit(Deposit(nonce).Encode());
        });

        using var source = new RpcSharedBridgeDepositSource(rpc, SharedBridge, ChainId, L2Bridge, store, 10);
        var processor = CreateProcessor();
        processor.Process(Deposit(4).ToCrossChainMessage(ChainId, L2Bridge));
        var first = await processor.ScanAndProcessReadyAsync(source, 2);
        CollectionAssert.AreEqual(new ulong[] { 2, 6 }, first.Select(i => i.SourceNonce).ToArray());
        CollectionAssert.AreEqual(new ulong[] { 2, 6 }, reads.ToArray());

        scanner.TrackNonce(1);
        var next = await processor.ScanAndProcessReadyAsync(source, 2);
        CollectionAssert.AreEqual(new ulong[] { 1, 8 }, next.Select(i => i.SourceNonce).ToArray());
        CollectionAssert.AreEqual(new ulong[] { 2, 6, 1, 8 }, reads.ToArray());
        Assert.AreEqual(0, source.ReservedCount);
        Assert.AreEqual(4, source.ReadyCount);
        Assert.AreEqual(257, scanner.LoadTrackedNonces().Count);

        var batch = await source.ScanAndDrainAsync(5);
        CollectionAssert.AreEqual(new ulong[] { 1, 2, 4, 6, 8 }, batch.Select(m => m.Nonce).ToArray());
        CollectionAssert.AreEqual(new ulong[] { 2, 6, 1, 8, 4 }, reads.ToArray());
        Assert.AreEqual(5, source.ReservedCount);
        source.ReleaseReservations(batch.Select(m => m.Nonce));
        Assert.AreEqual(10UL, (await processor.ScanAndProcessReadyAsync(source, 1)).Single().SourceNonce);
    }

    [TestMethod]
    public async Task ScanAndProcessReady_FaultOnlyBlocksItsOwnSelectionAndRetryReusesRecords()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var client = rpc;
        using var scanner = new RpcSharedBridgeDepositScanner(rpc, SharedBridge, ChainId, store, 10);
        for (ulong nonce = 1; nonce <= 4; nonce++) scanner.TrackNonce(nonce);
        var reads = new List<ulong>();
        var repaired = false;
        stub.RegisterRpc((method, args) =>
        {
            if (method == "getblockcount") return new JNumber(1);
            if (method != "invokefunction") return null;
            var nonce = ulong.Parse(args![2]![1]!["value"]!.AsString());
            reads.Add(nonce);
            var response = InvokeGetDeposit(Deposit(nonce).Encode());
            if (!repaired && nonce == 3) response["stack"]![0]!["type"] = "Integer";
            return response;
        });
        using var source = new RpcSharedBridgeDepositSource(rpc, SharedBridge, ChainId, L2Bridge, store, 10);
        var processor = CreateProcessor();
        Assert.AreEqual(1UL, (await processor.ScanAndProcessReadyAsync(source, 1)).Single().SourceNonce);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => processor.ScanAndProcessReadyAsync(source, 2).AsTask());
        Assert.AreEqual(1, processor.ConsumedCount);
        Assert.AreEqual(2, source.ReadyCount);
        Assert.AreEqual(0, source.ReservedCount);
        repaired = true;
        var retried = await processor.ScanAndProcessReadyAsync(source, 2);
        CollectionAssert.AreEqual(new ulong[] { 2, 3 }, retried.Select(i => i.SourceNonce).ToArray());
        CollectionAssert.AreEqual(new ulong[] { 1, 2, 3, 3 }, reads.ToArray());
        await source.ScanAsync();
        Assert.AreEqual(4, source.ReadyCount);
    }

    [TestMethod]
    public async Task ScanAndProcessReady_ZeroAndCancellationLeaveSourceUntouched()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var client = rpc;
        var calls = 0;
        stub.RegisterRpc((_, _) => { calls++; return new JNumber(1); });
        using var source = new RpcSharedBridgeDepositSource(rpc, SharedBridge, ChainId, L2Bridge, store, 10);
        var processor = CreateProcessor();
        Assert.AreEqual(0, (await processor.ScanAndProcessReadyAsync(source, 0)).Count);
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(
            () => processor.ScanAndProcessReadyAsync(source, -1).AsTask());
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => processor.ScanAndProcessReadyAsync(source, 1, new System.Threading.CancellationToken(true)).AsTask());
        Assert.AreEqual(0, calls);
    }

    [TestMethod]
    public async Task ScanAndDrain_ConcurrentConfirmationCannotSkipAnUnreadLowerNonce()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var client = rpc;
        using var scanner = new RpcSharedBridgeDepositScanner(rpc, SharedBridge, ChainId, store, 10);
        for (ulong nonce = 1; nonce <= 4; nonce++) scanner.TrackNonce(nonce);
        using var source = new RpcSharedBridgeDepositSource(rpc, SharedBridge, ChainId, L2Bridge, store, 10);
        var reads = new List<ulong>();
        stub.RegisterRpc((method, args) =>
        {
            if (method == "getblockcount") return new JNumber(1);
            if (method != "invokefunction") return null;
            var nonce = ulong.Parse(args![2]![1]!["value"]!.AsString());
            reads.Add(nonce);
            if (nonce == 1) source.ConfirmConsumed(1);
            return InvokeGetDeposit(Deposit(nonce).Encode());
        });
        ((IRevertibleL1MessageSource)source).RestoreRevertedMessages(ChainId,
            [Deposit(4).ToCrossChainMessage(ChainId, L2Bridge)]);
        var batch = await source.ScanAndDrainAsync(2);
        CollectionAssert.AreEqual(new ulong[] { 2, 3 }, batch.Select(m => m.Nonce).ToArray());
        CollectionAssert.AreEqual(new ulong[] { 1, 2, 3 }, reads.ToArray());
        Assert.AreEqual(4UL, source.Peek(1).Single().Nonce);
        Assert.AreEqual(2, source.ReservedCount);
    }

    [TestMethod]
    public async Task ScanAndProcessReady_ClaimDuringReadRefillsMissingSlot()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var client = rpc;
        using var scanner = new RpcSharedBridgeDepositScanner(rpc, SharedBridge, ChainId, store, 10);
        for (ulong nonce = 1; nonce <= 4; nonce++) scanner.TrackNonce(nonce);
        using var source = new RpcSharedBridgeDepositSource(rpc, SharedBridge, ChainId, L2Bridge, store, 10);
        var processor = CreateProcessor();
        var reads = new List<ulong>();
        stub.RegisterRpc((method, args) =>
        {
            if (method == "getblockcount") return new JNumber(1);
            if (method != "invokefunction") return null;
            var nonce = ulong.Parse(args![2]![1]!["value"]!.AsString());
            reads.Add(nonce);
            if (nonce == 1) processor.Process(Deposit(1).ToCrossChainMessage(ChainId, L2Bridge));
            return InvokeGetDeposit(Deposit(nonce).Encode());
        });
        var issued = await processor.ScanAndProcessReadyAsync(source, 2);
        CollectionAssert.AreEqual(new ulong[] { 2, 3 }, issued.Select(i => i.SourceNonce).ToArray());
        CollectionAssert.AreEqual(new ulong[] { 1, 2, 3 }, reads.ToArray());
        Assert.AreEqual(3, processor.ConsumedCount);
        Assert.AreEqual(0, source.ReservedCount);
        Assert.AreEqual(1UL, source.Drain(1).Single().Nonce);
    }

    [TestMethod]
    public async Task ScanAndDrain_UnstablePrefixExhaustsRetriesWithoutReservation()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var client = rpc;
        using var scanner = new RpcSharedBridgeDepositScanner(rpc, SharedBridge, ChainId, store, 10);
        for (ulong nonce = 1; nonce <= 12; nonce++) scanner.TrackNonce(nonce);
        using var source = new RpcSharedBridgeDepositSource(rpc, SharedBridge, ChainId, L2Bridge, store, 10);
        var reads = 0;
        stub.RegisterRpc((method, args) =>
        {
            if (method == "getblockcount") return new JNumber(1);
            if (method != "invokefunction") return null;
            var nonce = ulong.Parse(args![2]![1]!["value"]!.AsString());
            reads++;
            if (nonce <= 8) source.ConfirmConsumed(nonce);
            return InvokeGetDeposit(Deposit(nonce).Encode());
        });
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => source.ScanAndDrainAsync(1).AsTask());
        Assert.AreEqual(8, reads);
        Assert.AreEqual(0, source.ReservedCount);
        Assert.AreEqual(9UL, (await source.ScanAndDrainAsync(1)).Single().Nonce);
    }

    [TestMethod]
    public async Task ScanAndProcessReady_CancellationDuringReadLeavesSelectionRetryable()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var client = rpc;
        using var scanner = new RpcSharedBridgeDepositScanner(rpc, SharedBridge, ChainId, store, 10);
        scanner.TrackNonce(1);
        scanner.TrackNonce(2);
        using var source = new RpcSharedBridgeDepositSource(rpc, SharedBridge, ChainId, L2Bridge, store, 10);
        using var cancel = new System.Threading.CancellationTokenSource();
        var processor = CreateProcessor();
        stub.RegisterRpc((method, args) =>
        {
            if (method == "getblockcount") return new JNumber(1);
            if (method != "invokefunction") return null;
            var nonce = ulong.Parse(args![2]![1]!["value"]!.AsString());
            if (nonce == 2) cancel.Cancel();
            return InvokeGetDeposit(Deposit(nonce).Encode());
        });
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => processor.ScanAndProcessReadyAsync(source, 2, cancel.Token).AsTask());
        Assert.AreEqual(0, processor.ConsumedCount);
        Assert.AreEqual(0, source.ReservedCount);
        Assert.AreEqual(2, (await processor.ScanAndProcessReadyAsync(source, 2)).Count);
    }

    [TestMethod]
    public async Task ScanAndDrain_RespectsQuotaAcrossRetriesReservationsAndRestart()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var client = rpc;
        using var scanner = new RpcSharedBridgeDepositScanner(rpc, SharedBridge, ChainId, store, 10);
        for (ulong nonce = 256; nonce > 0; nonce--) scanner.TrackNonce(nonce);
        var reads = new List<ulong>();
        stub.RegisterRpc((method, args) =>
        {
            if (method == "getblockcount") return new JNumber(1);
            if (method != "invokefunction") return null;
            var nonce = ulong.Parse(args![2]![1]!["value"]!.AsString());
            reads.Add(nonce);
            return InvokeGetDeposit(Deposit(nonce).Encode());
        });
        using (var owner = new RpcSharedBridgeDepositSource(rpc, SharedBridge, ChainId, L2Bridge, store, 10))
        {
            ISharedBridgeDepositSource source = owner;
            Assert.AreEqual(0, (await source.ScanAndDrainAsync(0)).Count);
            Assert.AreEqual(0, reads.Count);
            var first = await source.ScanAndDrainAsync(3);
            CollectionAssert.AreEqual(new ulong[] { 1, 2, 3 }, reads.ToArray());
            Assert.AreEqual(3, first.Count);
            source.ReleaseReservations([2]);
            var next = await source.ScanAndDrainAsync(2);
            CollectionAssert.AreEqual(new ulong[] { 2, 4 }, next.Select(m => m.Nonce).ToArray());
            CollectionAssert.AreEqual(new ulong[] { 1, 2, 3, 4 }, reads.ToArray());
            source.ConfirmConsumed(1);
            source.ConfirmConsumed(3);
        }
        using var reopened = new RpcSharedBridgeDepositSource(rpc, SharedBridge, ChainId, L2Bridge, store, 10);
        var restarted = (ISharedBridgeDepositSource)reopened;
        var restored = await restarted.ScanAndDrainAsync(2);
        CollectionAssert.AreEqual(new ulong[] { 2, 4 }, restored.Select(m => m.Nonce).ToArray());
        Assert.AreEqual(6, reads.Count);
        Assert.AreEqual(254, scanner.LoadTrackedNonces().Count);
        Assert.AreEqual(0, await restarted.ScanAsync());
        Assert.AreEqual(252, reopened.ReadyCount);
        Assert.AreEqual(2, reopened.ReservedCount);
    }

    [TestMethod]
    public async Task Scan_RefreshesExternalDiscoveriesWithoutRestoringReservedDeposits()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var client = rpc;
        using var scanner = new RpcSharedBridgeDepositScanner(rpc, SharedBridge, ChainId, store, 10);
        stub.RegisterRpc((method, args) => method switch
        {
            "getblockcount" => new JNumber(1),
            "invokefunction" => InvokeGetDeposit(Deposit(ulong.Parse(args![2]![1]!["value"]!.AsString())).Encode()),
            _ => null,
        });
        using var source = new RpcSharedBridgeDepositSource(rpc, SharedBridge, ChainId, L2Bridge, store, 10);
        scanner.TrackNonce(7);
        Assert.AreEqual(7UL, (await source.ScanAndDrainAsync(1)).Single().Nonce);
        scanner.TrackNonce(3);
        await source.ScanAsync();
        Assert.AreEqual(3UL, source.Peek(10).Single().Nonce);
        Assert.AreEqual(1, source.ReservedCount);
        source.ReleaseReservations([7]);
        CollectionAssert.AreEqual(new ulong[] { 3, 7 }, source.Drain(10).Select(m => m.Nonce).ToArray());
    }

    [TestMethod]
    public async Task ScanAndDrain_FailureRetainsValidatedPrefixWithoutReservations()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var client = rpc;
        using var scanner = new RpcSharedBridgeDepositScanner(rpc, SharedBridge, ChainId, store, 10);
        scanner.TrackNonce(1);
        scanner.TrackNonce(2);
        var reads = new List<ulong>();
        var repaired = false;
        stub.RegisterRpc((method, args) =>
        {
            if (method == "getblockcount") return new JNumber(1);
            if (method != "invokefunction") return null;
            var nonce = ulong.Parse(args![2]![1]!["value"]!.AsString());
            reads.Add(nonce);
            var response = InvokeGetDeposit(Deposit(nonce).Encode());
            if (!repaired && nonce == 2) response["stack"]![0]!["type"] = "Integer";
            return response;
        });
        using var owner = new RpcSharedBridgeDepositSource(rpc, SharedBridge, ChainId, L2Bridge, store, 10);
        ISharedBridgeDepositSource source = owner;
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => source.ScanAndDrainAsync(2).AsTask());
        Assert.AreEqual(0, owner.ReservedCount);
        Assert.AreEqual(1, owner.ReadyCount);
        repaired = true;
        Assert.AreEqual(2, (await source.ScanAndDrainAsync(2)).Count);
        CollectionAssert.AreEqual(new ulong[] { 1, 2, 2 }, reads.ToArray());
    }

    [TestMethod]
    public async Task Scan_ConfirmedNonceRemainsRetiredBeyondHashCacheUntilRollback()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var client = rpc;
        RegisterDeposit(stub, ChainId, Deposit(1));
        using var source = new RpcSharedBridgeDepositSource(rpc, SharedBridge, ChainId, L2Bridge, store, 10);
        for (ulong nonce = 1; nonce <= 100_001; nonce++) source.ConfirmConsumed(nonce);

        Assert.AreEqual(1, await source.ScanAsync());
        Assert.AreEqual(0, source.ReadyCount);
        Assert.AreEqual(100_000, source.SoftConsumedCount);
        using var scanner = new RpcSharedBridgeDepositScanner(rpc, SharedBridge, ChainId, store, 10);
        Assert.AreEqual(0, scanner.LoadTrackedNonces().Count);

        var reverted = Deposit(1).ToCrossChainMessage(ChainId, L2Bridge);
        ((IRevertibleL1MessageSource)source).RestoreRevertedMessages(ChainId, [reverted]);
        Assert.AreEqual(reverted, source.Drain(1).Single());
        source.ConfirmConsumed(1);
        Assert.AreEqual(0, scanner.LoadTrackedNonces().Count);
    }

    [TestMethod]
    public void OpenFromChainDirectory_CreatesDurableStoreUnderLayout()
    {
        var dir = Path.Combine(Path.GetTempPath(), "neo-n4-deposit-open-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var (rpc, _) = BuildRpc();
            using var source = RpcSharedBridgeDepositSource.OpenFromChainDirectory(
                dir,
                rpc,
                SharedBridge,
                ChainId,
                L2Bridge,
                startHeight: 10,
                ownsRpc: true);
            Assert.AreEqual(ChainId, source.ChainId);
            Assert.IsTrue(Directory.Exists(Path.Combine(
                dir, NeoHubDeployReport.RelativeSharedBridgeDepositEventStoreDir)));
            Assert.AreEqual(0, source.Peek(10).Count);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void OpenFromChainDirectory_ZeroStartHeight_FailsClosed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "neo-n4-deposit-zero-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var (rpc, _) = BuildRpc();
            using var _ = rpc;
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
                RpcSharedBridgeDepositSource.OpenFromChainDirectory(
                    dir, rpc, SharedBridge, ChainId, L2Bridge, startHeight: 0));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public async Task Scan_MaterializesDepositMessage_AndConfirmForgetsNonce()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        var record = new SharedBridgeDepositRecord
        {
            Asset = Asset,
            Recipient = Recipient,
            Sender = Sender,
            Nonce = 7,
            Amount = 1_000,
        };
        RegisterDeposit(stub, eventChainId: ChainId, record);

        using var source = new RpcSharedBridgeDepositSource(
            rpc,
            SharedBridge,
            ChainId,
            L2Bridge,
            store,
            startHeight: 10,
            finalityDepth: 1);

        Assert.AreEqual(1, await source.ScanAsync());
        Assert.AreEqual(1, source.Peek(10).Count);
        Assert.AreEqual(1, source.ReadyCount);
        Assert.AreEqual(0, source.ReservedCount);
        var messages = source.Drain(10);
        Assert.AreEqual(1, messages.Count);
        Assert.AreEqual(7UL, messages[0].Nonce);
        Assert.AreEqual(MessageType.Deposit, messages[0].MessageType);
        Assert.AreEqual(L2Bridge, messages[0].Receiver);
        Assert.AreEqual(Sender, messages[0].Sender);
        CollectionAssert.AreEqual(record.ToDepositPayload().Encode(), messages[0].Payload.ToArray());
        Assert.AreEqual(0, source.Peek(10).Count, "drain must reserve");
        Assert.AreEqual(0, source.ReadyCount);
        Assert.AreEqual(1, source.ReservedCount);
        Assert.AreEqual(0, source.Drain(10).Count, "must not re-drain reserved");

        source.ConfirmConsumed(7);
        Assert.AreEqual(0, source.Peek(10).Count);
        Assert.AreEqual(0, source.ReservedCount);
        Assert.AreEqual(1, source.SoftConsumedCount);

        using var restarted = new RpcSharedBridgeDepositScanner(
            rpc, SharedBridge, ChainId, store, startHeight: 10, finalityDepth: 1);
        Assert.AreEqual(0, restarted.LoadTrackedNonces().Count);
    }

    [TestMethod]
    public async Task Scan_IgnoresOtherChainDeposits()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        var record = new SharedBridgeDepositRecord
        {
            Asset = Asset,
            Recipient = Recipient,
            Sender = Sender,
            Nonce = 3,
            Amount = 10,
        };
        RegisterDeposit(stub, eventChainId: ChainId + 1, record);

        using var source = new RpcSharedBridgeDepositSource(
            rpc, SharedBridge, ChainId, L2Bridge, store, startHeight: 10, finalityDepth: 1);

        Assert.AreEqual(1, await source.ScanAsync());
        Assert.AreEqual(0, source.Peek(10).Count);

        using var scanner = new RpcSharedBridgeDepositScanner(
            rpc, SharedBridge, ChainId, store, startHeight: 10, finalityDepth: 1);
        Assert.AreEqual(0, scanner.LoadTrackedNonces().Count);
    }

    [TestMethod]
    public async Task Scan_DrainedButUnconfirmedDeposit_RematerializesAfterRestart()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        var record = new SharedBridgeDepositRecord
        {
            Asset = Asset,
            Recipient = Recipient,
            Sender = Sender,
            Nonce = 7,
            Amount = 1_000,
        };
        RegisterDeposit(stub, eventChainId: ChainId, record);
        CrossChainMessage reserved;
        using (var source = new RpcSharedBridgeDepositSource(
            rpc, SharedBridge, ChainId, L2Bridge, store, startHeight: 10, finalityDepth: 1))
        {
            Assert.AreEqual(1, await source.ScanAsync());
            reserved = source.Drain(1).Single();
            Assert.AreEqual(1, source.ReservedCount);
        }

        using var restarted = new RpcSharedBridgeDepositSource(
            rpc, SharedBridge, ChainId, L2Bridge, store, startHeight: 10, finalityDepth: 1);
        Assert.AreEqual(0, await restarted.ScanAsync(), "the finalized cursor must not replay the block");
        var recovered = restarted.Drain(1).Single();

        Assert.AreEqual(reserved, recovered);
        using var scanner = new RpcSharedBridgeDepositScanner(
            rpc, SharedBridge, ChainId, store, startHeight: 10, finalityDepth: 1);
        CollectionAssert.AreEqual(new ulong[] { 7 }, scanner.LoadTrackedNonces().ToArray());
    }

    [TestMethod]
    public async Task Rollback_RestoresConfirmedDepositBeyondScannerCursorAndSurvivesRestart()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        var record = new SharedBridgeDepositRecord
        {
            Asset = Asset,
            Recipient = Recipient,
            Sender = Sender,
            Nonce = 7,
            Amount = 1_000,
        };
        RegisterDeposit(stub, ChainId, record);
        CrossChainMessage message;
        using (var source = new RpcSharedBridgeDepositSource(
            rpc, SharedBridge, ChainId, L2Bridge, store, startHeight: 10))
        {
            Assert.AreEqual(1, await source.ScanAsync());
            message = source.Drain(1).Single();
            source.ConfirmConsumed(7);
            var recovery = (IRevertibleL1MessageSource)source;
            Assert.ThrowsExactly<InvalidDataException>(() =>
                recovery.RestoreRevertedMessages(ChainId, [message with { MessageHash = UInt256.Zero }]));
            Assert.AreEqual(1, source.SoftConsumedCount);
            recovery.RestoreRevertedMessages(ChainId, [message]);
            recovery.RestoreRevertedMessages(ChainId, [message]);
            Assert.AreEqual(0, source.SoftConsumedCount);
            Assert.AreEqual(message, source.Peek(2).Single());
        }
        using var restarted = new RpcSharedBridgeDepositSource(
            rpc, SharedBridge, ChainId, L2Bridge, store, startHeight: 10);
        Assert.AreEqual(0, await restarted.ScanAsync());
        Assert.AreEqual(message, restarted.Drain(1).Single());
        restarted.ConfirmConsumed(7);
        Assert.AreEqual(0, await restarted.ScanAsync());
        Assert.AreEqual(0, restarted.ReadyCount);
    }

    private static (JsonRpcClient Rpc, StubRpcHandler Stub) BuildRpc()
    {
        var stub = new StubRpcHandler();
        var http = new HttpClient(stub);
        return (new JsonRpcClient(new Uri(Endpoint), http), stub);
    }

    private static void RegisterDeposit(
        StubRpcHandler stub,
        uint eventChainId,
        SharedBridgeDepositRecord record)
    {
        var depositBytes = record.Encode();
        stub.RegisterRpc((method, parameters) => method switch
        {
            "getblockcount" => new JNumber(12),
            "getblockhash" => new JString(Block10Hash.ToString()),
            "getblock" => new JObject
            {
                ["index"] = 10,
                ["hash"] = Block10Hash.ToString(),
                ["previousblockhash"] = Block9Hash.ToString(),
                ["tx"] = new JArray { new JObject { ["hash"] = TransactionHash.ToString() } },
            },
            "getapplicationlog" => ApplicationLog(eventChainId, record.Nonce),
            "invokefunction" => InvokeGetDeposit(depositBytes),
            _ => null,
        });
    }

    private static JObject ApplicationLog(uint chainId, ulong nonce) => new()
    {
        ["executions"] = new JArray
        {
            new JObject
            {
                ["vmstate"] = "HALT",
                ["notifications"] = new JArray
                {
                    new JObject
                    {
                        ["contract"] = SharedBridge.ToString(),
                        ["eventname"] = "DepositEnqueued",
                        ["state"] = new JObject
                        {
                            ["type"] = "Array",
                            ["value"] = new JArray
                            {
                                Integer(chainId),
                                Integer(nonce),
                                new JObject
                                {
                                    ["type"] = "ByteString",
                                    ["value"] = Convert.ToBase64String(Sender.GetSpan().ToArray()),
                                },
                                new JObject
                                {
                                    ["type"] = "ByteString",
                                    ["value"] = Convert.ToBase64String(Recipient.GetSpan().ToArray()),
                                },
                                Integer(1_000),
                            },
                        },
                    },
                },
            },
        },
    };

    private static JObject InvokeGetDeposit(byte[] depositBytes) => new()
    {
        ["state"] = "HALT",
        ["stack"] = new JArray
        {
            new JObject
            {
                ["type"] = "ByteArray",
                ["value"] = Convert.ToBase64String(depositBytes),
            },
        },
    };

    private static JObject Integer<T>(T value) where T : IFormattable => new()
    {
        ["type"] = "Integer",
        ["value"] = value.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>Minimal HTTP stub matching ForcedInclusion/Messaging unit tests.</summary>
    private sealed class StubRpcHandler : HttpMessageHandler
    {
        private readonly List<(string Method, Func<string, JArray?, JToken?> Handler)> _handlers = new();

        public void RegisterRpc(Func<string, JArray?, JToken?> handler)
            => _handlers.Add(("*", handler));

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var envelope = (JObject)JToken.Parse(body)!;
            var method = envelope["method"]!.AsString();
            var parameters = envelope["params"] as JArray;
            JToken? result = null;
            foreach (var (_, handler) in _handlers)
            {
                result = handler(method, parameters);
                if (result is not null) break;
            }
            if (result is null)
                throw new InvalidOperationException($"unhandled RPC method {method}");

            var response = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = envelope["id"],
                ["result"] = result,
            };
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(response.ToString()),
            };
        }
    }
}
