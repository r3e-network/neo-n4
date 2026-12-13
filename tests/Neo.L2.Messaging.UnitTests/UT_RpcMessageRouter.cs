using System;
using System.Buffers.Binary;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Neo;
using Neo.L2;
using Neo.L2.Messaging;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;

namespace Neo.L2.Messaging.UnitTests;

[TestClass]
public class UT_RpcMessageRouter
{
    private const uint TestChainId = 4242;
    private static readonly UInt160 RouterHash = UInt160.Parse("0x" + new string('a', 40));
    private const string Endpoint = "http://l1.example:30332";

    private static byte[] EncodeMessage(uint sourceChainId, uint targetChainId, ulong nonce,
        UInt160 sender, UInt160 receiver, byte messageType, byte[] payload)
    {
        var message = MessageBuilder.Build(
            sourceChainId, targetChainId, nonce, sender, receiver, (MessageType)messageType, payload);
        return Neo.L2.State.MessageHasher.EncodeMessage(message);
    }

    private static (RpcMessageRouter router, StubRpcHandler stub, JsonRpcClient rpc) Build(params ulong[] genesisNonces)
    {
        var stub = new StubRpcHandler();
        var http = new HttpClient(stub);
        var rpc = new JsonRpcClient(new Uri(Endpoint), http);
        var router = new RpcMessageRouter(
            rpc, RouterHash, TestChainId, genesisNonces,
            cacheTtl: TimeSpan.Zero);
        return (router, stub, rpc);
    }

    private static byte[] EncodeCall(ulong nonce, int payloadSize = 1)
        => EncodeMessage(0, TestChainId, nonce, RouterHash, RouterHash, (byte)MessageType.Call, new byte[payloadSize]);

    private static void EraseHash(UInt256 value)
    {
        var reader = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
        value.Deserialize(ref reader);
    }

    [TestMethod]
    public async Task DequeueL1Messages_ReservationSurvivesReturnedPayloadMutation()
    {
        var (router, stub, rpc) = Build(1);
        using var client = rpc;
        using var owner = router;
        stub.Register((_, _, _) => StubRpcHandler.ByteArrayBase64(EncodeCall(1)));
        var selected = (await router.DequeueL1MessagesAsync(TestChainId, 1)).Single();
        System.Runtime.InteropServices.MemoryMarshal.AsMemory(selected.Payload).Span[0] = 42;
        router.ReleaseL1MessageReservations([RpcMessageRouter.DecodeMessage(EncodeCall(1))]);
        Assert.AreEqual(0, router.ReservedInboundNonceCount);
        Assert.AreEqual(1, router.KnownInboundNonceCount);
    }

    [TestMethod]
    public void ConfirmL1Messages_RepeatedConfirmationUsesIndependentHash()
    {
        var (router, _, rpc) = Build(1);
        using var client = rpc;
        using var owner = router;
        var first = RpcMessageRouter.DecodeMessage(EncodeCall(1));
        router.ConfirmL1MessagesConsumed([first]);
        EraseHash(first.MessageHash);
        router.ConfirmL1MessagesConsumed([RpcMessageRouter.DecodeMessage(EncodeCall(1))]);
        Assert.AreEqual(0, router.KnownInboundNonceCount);
    }

    [TestMethod]
    public async Task DequeueL1Messages_OnlyReadsRequestedUnreservedPrefix()
    {
        var (router, stub, rpc) = Build(Enumerable.Range(1, 256).Reverse().Select(i => (ulong)i).ToArray());
        using var client = rpc;
        using var owner = router;
        stub.Register((_, _, args) => StubRpcHandler.ByteArrayBase64(
            EncodeCall(ulong.Parse(args[1]!["value"]!.AsString()))));

        var first = await router.DequeueL1MessagesAsync(TestChainId, 3);
        CollectionAssert.AreEqual(new ulong[] { 1, 2, 3 }, first.Select(m => m.Nonce).ToArray());
        Assert.AreEqual(3, stub.Captured.Count);
        var second = await router.DequeueL1MessagesAsync(TestChainId, 1);
        Assert.AreEqual(4UL, second.Single().Nonce);
        Assert.AreEqual(4, stub.Captured.Count);
        router.ConfirmL1MessagesConsumed(second);
        router.ReleaseL1MessageReservations(first);
        Assert.AreEqual(255, router.KnownInboundNonceCount);
        Assert.AreEqual(1UL, (await router.DequeueL1MessagesAsync(TestChainId, 1)).Single().Nonce);
        Assert.AreEqual(5, stub.Captured.Count);
    }

    [TestMethod]
    public async Task DequeueL1Messages_FaultBeyondQuotaOnlyAffectsItsOwnTurn()
    {
        var (router, stub, rpc) = Build(2, 1);
        using var client = rpc;
        using var owner = router;
        stub.Register((_, _, args) => args[1]!["value"]!.AsString() == "2"
            ? StubRpcHandler.Fault("second call unavailable")
            : StubRpcHandler.ByteArrayBase64(EncodeCall(1)));
        var first = await router.DequeueL1MessagesAsync(TestChainId, 1);
        Assert.AreEqual(1UL, first.Single().Nonce);
        router.ConfirmL1MessagesConsumed(first);
        await Assert.ThrowsExactlyAsync<RpcContractReadException>(
            () => router.DequeueL1MessagesAsync(TestChainId, 1).AsTask());
        Assert.AreEqual(0, router.ReservedInboundNonceCount);
        Assert.AreEqual(1, router.KnownInboundNonceCount);
    }

    [TestMethod]
    public async Task DequeueL1Messages_RechecksLowerNonceDiscoveredDuringRead()
    {
        var (router, stub, rpc) = Build(9);
        using var client = rpc;
        using var owner = router;
        stub.Register((_, _, args) =>
        {
            var nonce = ulong.Parse(args[1]!["value"]!.AsString());
            if (nonce == 9) router.RegisterInboundNonce(2);
            return StubRpcHandler.ByteArrayBase64(EncodeCall(nonce));
        });
        var first = await router.DequeueL1MessagesAsync(TestChainId, 1);
        Assert.AreEqual(2UL, first.Single().Nonce);
        Assert.AreEqual(9UL, (await router.DequeueL1MessagesAsync(TestChainId, 1)).Single().Nonce);
    }

    [TestMethod]
    [DataRow("empty")]
    [DataRow("oversized")]
    [DataRow("integer")]
    [DataRow("missing")]
    public async Task DequeueL1Messages_RejectsInvalidStorageWithoutPartialReservations(string invalid)
    {
        var (router, stub, rpc) = Build(1, 2);
        using var client = rpc;
        using var owner = router;
        var repaired = false;
        stub.Register((_, _, args) =>
        {
            var nonce = ulong.Parse(args[1]!["value"]!.AsString());
            if (nonce == 1 || repaired) return StubRpcHandler.ByteArrayBase64(EncodeCall(nonce, 65_474));
            return invalid switch
            {
                "empty" => StubRpcHandler.ByteArrayBase64([]),
                "oversized" => StubRpcHandler.ByteArrayBase64(EncodeCall(nonce, 65_475)),
                "integer" => new Neo.Json.JObject { ["type"] = "Integer", ["value"] = Convert.ToBase64String(EncodeCall(nonce)) },
                _ => new Neo.Json.JObject { ["type"] = "Any" },
            };
        });

        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => router.DequeueL1MessagesAsync(TestChainId, 2).AsTask());
        Assert.AreEqual(0, router.ReservedInboundNonceCount);
        Assert.AreEqual(2, router.KnownInboundNonceCount);
        repaired = true;
        var messages = await router.DequeueL1MessagesAsync(TestChainId, 2);
        Assert.AreEqual(2, messages.Count);
        Assert.AreEqual(65_474, messages[1].Payload.Length);
    }

    [TestMethod]
    public async Task DequeueL1Messages_ConcurrentReadersShareTheRequestLimitAndReserveDisjointPrefixes()
    {
        var stub = new StubRpcHandler();
        stub.Register((_, _, args) => StubRpcHandler.ByteArrayBase64(EncodeCall(
            ulong.Parse(args[1]!["value"]!.AsString()))));
        var blocker = new BlockingReads(stub);
        using var http = new HttpClient(blocker);
        using var rpc = new JsonRpcClient(new Uri(Endpoint), http);
        using var router = new RpcMessageRouter(rpc, RouterHash, TestChainId,
            Enumerable.Range(1, 32).Select(i => (ulong)i));
        var first = router.DequeueL1MessagesAsync(TestChainId, 17).AsTask();
        var second = router.DequeueL1MessagesAsync(TestChainId, 15).AsTask();
        var outstanding = blocker.Started;
        blocker.Release.TrySetResult();
        await Task.WhenAll(first, second);
        Assert.IsTrue(outstanding is > 0 and <= 8, $"Observed {outstanding} concurrent requests");
        Assert.AreEqual(32, blocker.Started);
        CollectionAssert.AreEqual(Enumerable.Range(1, 32).Select(i => (ulong)i).ToArray(),
            (await first).Concat(await second).Select(m => m.Nonce).ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DequeueL1Messages_PartialRetryReusesOnlyValidWindows(bool invalidate)
    {
        var stub = new StubRpcHandler();
        using var http = new HttpClient(stub);
        using var rpc = new JsonRpcClient(new Uri(Endpoint), http);
        using var router = new RpcMessageRouter(rpc, RouterHash, TestChainId,
            Enumerable.Range(1, 9).Select(i => (ulong)i), cacheTtl: TimeSpan.FromMinutes(1));
        var fail = true;
        stub.Register((_, _, args) =>
        {
            var nonce = ulong.Parse(args[1]!["value"]!.AsString());
            return fail && nonce == 9
                ? StubRpcHandler.Fault("retry")
                : StubRpcHandler.ByteArrayBase64(EncodeCall(nonce));
        });

        await Assert.ThrowsExactlyAsync<RpcContractReadException>(
            () => router.DequeueL1MessagesAsync(TestChainId, 9).AsTask());
        Assert.AreEqual(0, router.ReservedInboundNonceCount);
        Assert.AreEqual(9, stub.Captured.Count);
        if (invalidate) router.InvalidateInboundCache();
        fail = false;
        var result = await router.DequeueL1MessagesAsync(TestChainId, 9);
        Assert.AreEqual(invalidate ? 18 : 10, stub.Captured.Count);
        CollectionAssert.AreEqual(Enumerable.Range(1, 9).Select(i => (ulong)i).ToArray(),
            result.Select(m => m.Nonce).ToArray());
    }

    [TestMethod]
    public async Task DequeueL1Messages_CancellationReleasesReaderAndDoesNotReservePartialResults()
    {
        var stub = new StubRpcHandler();
        stub.Register((_, _, args) => StubRpcHandler.ByteArrayBase64(EncodeCall(
            ulong.Parse(args[1]!["value"]!.AsString()))));
        var blocker = new BlockingReads(stub);
        using var http = new HttpClient(blocker);
        using var rpc = new JsonRpcClient(new Uri(Endpoint), http);
        using var router = new RpcMessageRouter(rpc, RouterHash, TestChainId, [1, 2]);
        using var cancellation = new CancellationTokenSource();
        var pending = router.DequeueL1MessagesAsync(TestChainId, 2, cancellation.Token).AsTask();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        Assert.AreEqual(0, router.ReservedInboundNonceCount);
        Assert.AreEqual(2, router.KnownInboundNonceCount);
        blocker.Release.TrySetResult();
        Assert.AreEqual(2, (await router.DequeueL1MessagesAsync(TestChainId, 2)).Count);
    }

    private sealed class BlockingReads(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private readonly Lock _stubGate = new();
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Started;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Started);
            await Release.Task.WaitAsync(token);
            Task<HttpResponseMessage> result;
            lock (_stubGate) result = base.SendAsync(request, token);
            return await result;
        }
    }

    [TestMethod]
    public async Task DequeueL1Messages_RoundTripsTwoNonces_OrderedByNonce()
    {
        var sender = UInt160.Parse("0x" + new string('1', 40));
        var receiver = UInt160.Parse("0x" + new string('2', 40));
        var (router, stub, rpc) = Build(genesisNonces: new ulong[] { 1, 2 });
        using var _ = rpc;
        Assert.AreEqual(2, router.KnownInboundNonceCount);

        stub.Register((m, h, p) =>
        {
            if (m == "isConsumed") return StubRpcHandler.Boolean(false);
            if (m == "getL1ToL2" || m == "getL1ToL2Message")
            {
                var nonce = ulong.Parse(p[1]!["value"]!.AsString());
                var encoded = EncodeMessage(0, TestChainId, nonce, sender, receiver,
                    (byte)MessageType.Call, new byte[] { (byte)nonce });
                return StubRpcHandler.ByteArrayBase64(encoded);
            }
            return null;
        });

        var dequeued = await router.DequeueL1MessagesAsync(TestChainId, maxMessages: 10);
        Assert.AreEqual(2, dequeued.Count);
        Assert.AreEqual(1UL, dequeued[0].Nonce);
        Assert.AreEqual(2UL, dequeued[1].Nonce);
        Assert.AreEqual(0u, dequeued[0].SourceChainId);
        Assert.AreEqual(TestChainId, dequeued[0].TargetChainId);
        Assert.IsTrue(router.RegisterInboundNonce(9));
        Assert.AreEqual(3, router.KnownInboundNonceCount);
    }

    [TestMethod]
    public async Task DequeueL1Messages_ReturnsAscendingNonce_GivenOutOfOrderInput()
    {
        // Discovery order must not determine the message sequence in a batch.
        var sender = UInt160.Parse("0x" + new string('1', 40));
        var receiver = UInt160.Parse("0x" + new string('2', 40));
        var (router, stub, rpc) = Build(genesisNonces: new ulong[] { 5, 3, 8, 1, 7 });
        using var _ = rpc;

        stub.Register((m, h, p) =>
        {
            if (m == "isConsumed") return StubRpcHandler.Boolean(false);
            if (m == "getL1ToL2" || m == "getL1ToL2Message")
            {
                var nonce = ulong.Parse(p[1]!["value"]!.AsString());
                return StubRpcHandler.ByteArrayBase64(EncodeMessage(
                    0, TestChainId, nonce, sender, receiver,
                    (byte)MessageType.Call, new byte[] { (byte)nonce }));
            }
            return null;
        });

        var dequeued = await router.DequeueL1MessagesAsync(TestChainId, maxMessages: 10);
        Assert.AreEqual(5, dequeued.Count, "all 5 nonces should come through (none are L1-consumed)");
        CollectionAssert.AreEqual(
            new ulong[] { 1, 3, 5, 7, 8 },
            dequeued.Select(m => m.Nonce).ToArray(),
            "DequeueL1MessagesAsync must return nonces in strict ascending order");
    }

    [TestMethod]
    public async Task DequeueL1Messages_SharedBridge_DoesNotQueryLegacyConsumed()
    {
        var sender = UInt160.Parse("0x" + new string('1', 40));
        var receiver = UInt160.Parse("0x" + new string('2', 40));
        var (router, stub, rpc) = Build(genesisNonces: new ulong[] { 7 });
        using var _ = rpc;

        stub.Register((m, h, p) =>
        {
            // SharedBridge has no L1→L2 isConsumed; even if a stub answers true, lean ABI wins.
            if (m == "isConsumed") return StubRpcHandler.Boolean(true);
            if (m == "getL1ToL2Message")
                return StubRpcHandler.ByteArrayBase64(EncodeMessage(0, TestChainId, 7, sender, receiver,
                    (byte)MessageType.Call, new byte[] { 0xAB }));
            return null;
        });

        var dequeued = await router.DequeueL1MessagesAsync(TestChainId, maxMessages: 10);
        Assert.AreEqual(1, dequeued.Count);
        Assert.AreEqual(7ul, dequeued[0].Nonce);
    }

    [TestMethod]
    public async Task DequeueL1Messages_ReservationIsHonoredAcrossCalls()
    {
        var sender = UInt160.Parse("0x" + new string('1', 40));
        var receiver = UInt160.Parse("0x" + new string('2', 40));
        var (router, stub, rpc) = Build(genesisNonces: new ulong[] { 1, 2, 3 });
        using var _ = rpc;
        stub.Register((m, h, p) =>
        {
            if (m == "getL1ToL2Message")
            {
                var nonce = ulong.Parse(p[1]!["value"]!.AsString());
                return StubRpcHandler.ByteArrayBase64(EncodeMessage(0, TestChainId, nonce, sender, receiver,
                    (byte)MessageType.Call, new byte[] { (byte)nonce }));
            }
            return null;
        });

        var first = await router.DequeueL1MessagesAsync(TestChainId, maxMessages: 10);
        Assert.AreEqual(3, first.Count);
        Assert.AreEqual(3, router.ReservedInboundNonceCount);
        Assert.AreEqual(0, router.ConsumedInboundNonceCount);
        var second = await router.DequeueL1MessagesAsync(TestChainId, maxMessages: 10);
        Assert.AreEqual(0, second.Count, "reserved nonces must not be offered twice");
    }

    [TestMethod]
    public async Task DequeueL1Messages_ReservedBeforeCrash_RemainsTrackedAfterRestart()
    {
        var sender = UInt160.Parse("0x" + new string('1', 40));
        var receiver = UInt160.Parse("0x" + new string('2', 40));
        var (_, stub, rpc) = Build();
        using var _ = rpc;
        stub.Register((m, h, p) => m == "getL1ToL2Message"
            ? StubRpcHandler.ByteArrayBase64(EncodeMessage(
                0, TestChainId, 7, sender, receiver, (byte)MessageType.Call, new byte[] { 0xAB }))
            : null);
        stub.RegisterRpc((method, _) => method == "getblockcount" ? new Neo.Json.JNumber(1) : null);
        using var store = new InMemoryKeyValueStore();
        using (var scanner = new RpcMessageRouterEventScanner(
            rpc, RouterHash, TestChainId, store, startHeight: 10))
        {
            // The scanner commits this nonce before advancing its finalized-block cursor.
            scanner.TrackNonce(7);
            using var first = new RpcMessageRouter(
                rpc, RouterHash, TestChainId, Array.Empty<ulong>(),
                cacheTtl: TimeSpan.Zero, eventScanner: scanner);
            var reserved = await first.DequeueL1MessagesAsync(TestChainId, 1);
            Assert.AreEqual(1, first.ReservedInboundNonceCount);
            Assert.AreEqual(0, first.ConsumedInboundNonceCount);
            Assert.AreEqual(7UL, reserved.Single().Nonce);
        }

        using var restartedScanner = new RpcMessageRouterEventScanner(
            rpc, RouterHash, TestChainId, store, startHeight: 10);
        using var restarted = new RpcMessageRouter(
            rpc, RouterHash, TestChainId, Array.Empty<ulong>(),
            cacheTtl: TimeSpan.Zero, eventScanner: restartedScanner);
        Assert.AreEqual(1, restarted.KnownInboundNonceCount);
        Assert.AreEqual(0, restarted.ReservedInboundNonceCount);

        var recovered = await restarted.DequeueL1MessagesAsync(TestChainId, 1);
        Assert.AreEqual(7UL, recovered.Single().Nonce);
        CollectionAssert.AreEqual(new byte[] { 0xAB }, recovered[0].Payload.ToArray());
        Assert.AreEqual(0, restarted.ConsumedInboundNonceCount);
    }

    [TestMethod]
    public async Task DequeueL1Messages_ReleaseThenConfirm_ReoffersThenRetiresExactMessage()
    {
        var sender = UInt160.Parse("0x" + new string('1', 40));
        var receiver = UInt160.Parse("0x" + new string('2', 40));
        var (router, stub, rpc) = Build(genesisNonces: new ulong[] { 7 });
        using var _ = rpc;
        stub.Register((m, h, p) => m == "getL1ToL2Message"
            ? StubRpcHandler.ByteArrayBase64(EncodeMessage(0, TestChainId, 7, sender, receiver,
                (byte)MessageType.Call, new byte[] { 0xAB }))
            : null);

        var reserved = await router.DequeueL1MessagesAsync(TestChainId, maxMessages: 10);
        Assert.AreEqual(1, router.ReservedInboundNonceCount);
        router.ReleaseL1MessageReservations(reserved);
        Assert.AreEqual(0, router.ReservedInboundNonceCount);

        var retried = await router.DequeueL1MessagesAsync(TestChainId, maxMessages: 10);
        Assert.AreEqual(1, retried.Count);
        Assert.AreEqual(reserved[0].MessageHash, retried[0].MessageHash);
        router.ConfirmL1MessagesConsumed(retried);
        router.ConfirmL1MessagesConsumed(retried);
        Assert.AreEqual(0, router.ReservedInboundNonceCount);
        Assert.AreEqual(1, router.ConsumedInboundNonceCount);
        Assert.AreEqual(0, router.KnownInboundNonceCount);
        Assert.AreEqual(0, (await router.DequeueL1MessagesAsync(TestChainId, 10)).Count);
        Assert.IsFalse(router.RegisterInboundNonce(7), "a confirmed nonce cannot be reintroduced manually");
    }

    [TestMethod]
    public async Task DequeueL1Messages_CanonicalContractFault_DoesNotFallBack()
    {
        var sender = UInt160.Parse("0x" + new string('1', 40));
        var receiver = UInt160.Parse("0x" + new string('2', 40));
        var (router, stub, rpc) = Build(genesisNonces: new ulong[] { 7 });
        using var _ = rpc;
        stub.Register((m, h, p) =>
        {
            if (m == "getL1ToL2Message") return StubRpcHandler.Fault("canonical storage unavailable");
            if (m == "getL1ToL2")
                return StubRpcHandler.ByteArrayBase64(EncodeMessage(0, TestChainId, 7, sender, receiver,
                    (byte)MessageType.Call, new byte[] { 0x01 }));
            return null;
        });

        var ex = await Assert.ThrowsExactlyAsync<RpcContractReadException>(
            () => router.DequeueL1MessagesAsync(TestChainId, maxMessages: 10).AsTask());

        Assert.AreEqual("canonical storage unavailable", ex.FaultMessage);
        Assert.IsFalse(ex.IsMissingMethod);
        Assert.IsFalse(stub.Captured.Any(call => call.Method == "getL1ToL2"));
    }

    [TestMethod]
    public async Task DequeueL1Messages_MissingCanonicalMethod_FailsClosedWithoutFallback()
    {
        var sender = UInt160.Parse("0x" + new string('1', 40));
        var receiver = UInt160.Parse("0x" + new string('2', 40));
        var (router, stub, rpc) = Build(genesisNonces: new ulong[] { 7 });
        using var _ = rpc;
        stub.Register((m, h, p) => m == "getL1ToL2"
            ? StubRpcHandler.ByteArrayBase64(EncodeMessage(0, TestChainId, 7, sender, receiver,
                (byte)MessageType.Call, new byte[] { 0x01 }))
            : null);

        var ex = await Assert.ThrowsExactlyAsync<RpcContractReadException>(
            () => router.DequeueL1MessagesAsync(TestChainId, maxMessages: 10).AsTask());

        Assert.IsTrue(ex.IsMissingMethod);
        Assert.AreEqual("getL1ToL2Message", ex.ContractMethod);
        Assert.IsFalse(stub.Captured.Any(call => call.Method == "getL1ToL2"));
    }

    [TestMethod]
    public async Task DequeueL1Messages_MalformedLeanResponse_DoesNotFallBackToLegacy()
    {
        var sender = UInt160.Parse("0x" + new string('1', 40));
        var receiver = UInt160.Parse("0x" + new string('2', 40));
        var (router, stub, rpc) = Build(genesisNonces: new ulong[] { 7 });
        using var _ = rpc;
        stub.Register((m, h, p) =>
        {
            if (m == "getL1ToL2Message") return new Neo.Json.JString("not-a-stack-item");
            if (m == "getL1ToL2")
                return StubRpcHandler.ByteArrayBase64(EncodeMessage(0, TestChainId, 7, sender, receiver,
                    (byte)MessageType.Call, new byte[] { 0x01 }));
            if (m == "isConsumed") return StubRpcHandler.Boolean(false);
            return null;
        });

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => router.DequeueL1MessagesAsync(TestChainId, maxMessages: 10).AsTask());

        Assert.IsFalse(stub.Captured.Any(call => call.Method == "getL1ToL2"));
    }

    [TestMethod]
    public async Task DequeueL1Messages_RejectsMismatchedChainId()
    {
        var (router, _, rpc) = Build();
        using var _ = rpc;
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => router.DequeueL1MessagesAsync(chainId: 9999, maxMessages: 1).AsTask());
    }

    [TestMethod]
    public async Task RegisterInboundNonce_AddsToFutureDequeue()
    {
        var sender = UInt160.Parse("0x" + new string('1', 40));
        var receiver = UInt160.Parse("0x" + new string('2', 40));
        var stub = new StubRpcHandler();
        var http = new HttpClient(stub);
        var rpc = new JsonRpcClient(new Uri(Endpoint), http);
        var router = new RpcMessageRouter(
            rpc, RouterHash, TestChainId, new ulong[] { 1 },
            cacheTtl: TimeSpan.FromMinutes(10));
        using var _ = rpc;

        stub.Register((m, h, p) =>
        {
            if (m == "isConsumed") return StubRpcHandler.Boolean(false);
            if (m == "getL1ToL2" || m == "getL1ToL2Message")
            {
                var nonce = ulong.Parse(p[1]!["value"]!.AsString());
                return StubRpcHandler.ByteArrayBase64(EncodeMessage(0, TestChainId, nonce, sender, receiver,
                    (byte)MessageType.Call, new byte[] { (byte)nonce }));
            }
            return null;
        });

        var first = await router.DequeueL1MessagesAsync(TestChainId, maxMessages: 10);
        Assert.AreEqual(1, first.Count);

        Assert.IsTrue(router.RegisterInboundNonce(2));
        Assert.IsFalse(router.RegisterInboundNonce(2));

        var second = await router.DequeueL1MessagesAsync(TestChainId, maxMessages: 10);
        Assert.AreEqual(1, second.Count, "newly-registered nonce 2 should be returned");
        Assert.AreEqual(2UL, second[0].Nonce);
    }

    [TestMethod]
    public async Task EnqueueOutbound_WrongSourceDoesNotStageEitherDestination()
    {
        var (router, _, rpc) = Build();
        using var client = rpc;
        using var owner = router;
        var valid = MessageBuilder.Build(TestChainId, 0, 1, RouterHash, RouterHash, MessageType.Call, new byte[] { 7 });
        var foreign = MessageBuilder.Build(777, 888, 2, RouterHash, RouterHash, MessageType.Call, new byte[] { 8 });
        await Assert.ThrowsExactlyAsync<System.IO.InvalidDataException>(() =>
            router.EnqueueOutboundAsync([valid, foreign]).AsTask());
        Assert.AreEqual(0, router.Outbox.L2ToL1Count + router.Outbox.L2ToL2Count);
        Assert.ThrowsExactly<System.IO.InvalidDataException>(() => router.Outbox.Add(foreign));
        await router.EnqueueOutboundAsync([valid]);
        Assert.AreEqual(valid.MessageHash, router.Outbox.L2ToL1Root);
        Assert.IsNull(await router.GetMessageProofAsync(valid.MessageHash));
    }

    [TestMethod]
    public async Task EnqueueOutbound_OnlyChainZeroRoutesToL1()
    {
        var (router, _, rpc) = Build();
        using var client = rpc;
        using var owner = router;
        var peer = MessageBuilder.Build(TestChainId, 1, 5, RouterHash, RouterHash, MessageType.Event, new byte[] { 0xCA });
        var l1 = MessageBuilder.Build(TestChainId, 0, 6, RouterHash, RouterHash, MessageType.Call, new byte[] { 0xCB });
        await router.EnqueueOutboundAsync([peer]);
        Assert.AreEqual(UInt256.Zero, router.Outbox.L2ToL1Root);
        Assert.AreEqual(peer.MessageHash, router.Outbox.L2ToL2Root);
        await router.EnqueueOutboundAsync([l1]);
        Assert.AreEqual(1, router.Outbox.L2ToL1Count);
        Assert.AreEqual(1, router.Outbox.L2ToL2Count);
        Assert.AreEqual(l1.MessageHash, router.Outbox.L2ToL1Root);
        Assert.AreEqual(peer.MessageHash, router.Outbox.L2ToL2Root);
    }

    [TestMethod]
    public async Task GetMessageProof_ReturnsRecordedBytes()
    {
        var (router, _, rpc) = Build();
        using var _ = rpc;
        var hash = UInt256.Parse("0x" + new string('e', 64));
        var proof = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF };
        router.RecordFinalizedProof(hash, proof);
        var got = await router.GetMessageProofAsync(hash);
        Assert.IsNotNull(got);
        CollectionAssert.AreEqual(proof, got!.Value.ToArray());
    }

    [TestMethod]
    public async Task GetMessageProof_ReturnsNullForUnknownHash()
    {
        var (router, _, rpc) = Build();
        using var _ = rpc;
        var got = await router.GetMessageProofAsync(UInt256.Parse("0x" + new string('f', 64)));
        Assert.IsNull(got);
    }

    [TestMethod]
    public void DecodeMessage_RejectsTruncated()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => RpcMessageRouter.DecodeMessage(new byte[40]));
    }

    [TestMethod]
    public void DecodeMessage_RejectsPayloadLenSizeMismatch()
    {
        var sender = UInt160.Parse("0x" + new string('1', 40));
        var receiver = UInt160.Parse("0x" + new string('2', 40));
        var bytes = EncodeMessage(0, 1, 1, sender, receiver, 0, new byte[] { 0xAA });
        // Tamper payloadLen to claim 99 bytes when only 1 follows.
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(57, 4), 99);
        Assert.ThrowsExactly<InvalidDataException>(() => RpcMessageRouter.DecodeMessage(bytes));
    }

    [TestMethod]
    public void DecodeMessage_RoundTripsCanonicalEncoding_AndRecomputesHash()
    {
        var sender = UInt160.Parse("0x" + new string('1', 40));
        var receiver = UInt160.Parse("0x" + new string('2', 40));
        var bytes = EncodeMessage(7, 99, 42, sender, receiver, (byte)MessageType.Deposit, new byte[] { 0xCA, 0xFE });

        var decoded = RpcMessageRouter.DecodeMessage(bytes);

        Assert.AreEqual(7u, decoded.SourceChainId);
        Assert.AreEqual(99u, decoded.TargetChainId);
        Assert.AreEqual(42UL, decoded.Nonce);
        Assert.AreEqual(sender, decoded.Sender);
        Assert.AreEqual(receiver, decoded.Receiver);
        Assert.AreEqual(MessageType.Deposit, decoded.MessageType);
        CollectionAssert.AreEqual(new byte[] { 0xCA, 0xFE }, decoded.Payload.ToArray());
        // MessageHash must be the recomputed canonical hash, not zero.
        Assert.AreNotEqual(UInt256.Zero, decoded.MessageHash);
    }

    [TestMethod]
    public void DecodeMessage_RejectsUnknownMessageType()
    {
        var sender = UInt160.Parse("0x" + new string('1', 40));
        var receiver = UInt160.Parse("0x" + new string('2', 40));
        var bytes = EncodeMessage(0, 1, 1, sender, receiver, (byte)MessageType.Call, new byte[] { 0xAA });
        bytes[56] = 0xFF;

        Assert.ThrowsExactly<InvalidDataException>(() => RpcMessageRouter.DecodeMessage(bytes));
    }

    [TestMethod]
    public async Task DequeueL1Messages_RejectsLegacyRawSharedBridgePayload()
    {
        var (router, stub, rpc) = Build(genesisNonces: new ulong[] { 7 });
        using var _ = rpc;
        stub.Register((m, h, p) => m == "getL1ToL2Message"
            ? StubRpcHandler.ByteArrayBase64(new byte[] { 0xCA, 0xFE })
            : null);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => router.DequeueL1MessagesAsync(TestChainId, maxMessages: 10).AsTask());
        Assert.IsFalse(stub.Captured.Any(call => call.Method == "getL1ToL2"));
    }

    [TestMethod]
    [DataRow(1U, TestChainId, 7UL)]
    [DataRow(0U, TestChainId + 1, 7UL)]
    [DataRow(0U, TestChainId, 8UL)]
    public async Task DequeueL1Messages_RejectsQueueIdentityMismatch(
        uint sourceChainId, uint targetChainId, ulong encodedNonce)
    {
        var sender = UInt160.Parse("0x" + new string('1', 40));
        var receiver = UInt160.Parse("0x" + new string('2', 40));
        var (router, stub, rpc) = Build(genesisNonces: new ulong[] { 7 });
        using var _ = rpc;
        stub.Register((m, h, p) => m == "getL1ToL2Message"
            ? StubRpcHandler.ByteArrayBase64(EncodeMessage(
                sourceChainId, targetChainId, encodedNonce, sender, receiver,
                (byte)MessageType.Call, new byte[] { 0xAA }))
            : null);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => router.DequeueL1MessagesAsync(TestChainId, maxMessages: 10).AsTask());
    }

    [TestMethod]
    public void OpenFromChainDirectory_CreatesEventAndProofStores()
    {
        var dir = Path.Combine(Path.GetTempPath(), "neo-n4-router-open-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var stub = new StubRpcHandler();
            var http = new HttpClient(stub);
            var rpc = new JsonRpcClient(new Uri(Endpoint), http);
            using var router = RpcMessageRouter.OpenFromChainDirectory(
                dir, rpc, RouterHash, TestChainId, startHeight: 10, ownsRpc: true);
            Assert.IsTrue(Directory.Exists(Path.Combine(
                dir, NeoHubDeployReport.RelativeMessageRouterEventStoreDir)));
            Assert.IsTrue(Directory.Exists(Path.Combine(
                dir, NeoHubDeployReport.RelativeMessageRouterProofStoreDir)));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void OpenFromChainDirectory_InvalidScanLimitDoesNotLockEventStore()
    {
        var dir = Directory.CreateTempSubdirectory("neo-router-retry-");
        try
        {
            using var http = new HttpClient(new StubRpcHandler());
            using var rpc = new JsonRpcClient(new Uri(Endpoint), http);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RpcMessageRouter.OpenFromChainDirectory(
                dir.FullName, rpc, RouterHash, TestChainId, startHeight: 10, maximumBlocksPerScan: 0));
            using var router = RpcMessageRouter.OpenFromChainDirectory(
                dir.FullName, rpc, RouterHash, TestChainId, startHeight: 10);
            Assert.AreEqual(0, router.KnownInboundNonceCount);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void OpenFromChainDirectory_ZeroStartHeight_FailsClosed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "neo-n4-router-zero-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var stub = new StubRpcHandler();
            using var http = new HttpClient(stub);
            using var rpc = new JsonRpcClient(new Uri(Endpoint), http);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
                RpcMessageRouter.OpenFromChainDirectory(
                    dir, rpc, RouterHash, TestChainId, startHeight: 0));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }
}
