using System.Net.Http;
using Neo.Json;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;

namespace Neo.L2.Messaging.UnitTests;

[TestClass]
public class UT_RpcMessageRouterEventScanner
{
    private const uint ChainId = 4242;
    private const string Endpoint = "http://l1.example:30332";
    private static readonly UInt160 ContractHash = UInt160.Parse("0x" + new string('a', 40));
    private static readonly UInt160 Sender = UInt160.Parse("0x" + new string('3', 40));
    private static readonly UInt160 Receiver = UInt160.Parse("0x" + new string('4', 40));
    private static readonly UInt256 Block9Hash = UInt256.Parse("0x" + new string('9', 64));
    private static readonly UInt256 Block10Hash = UInt256.Parse("0x" + new string('1', 64));
    private static readonly UInt256 TransactionHash = UInt256.Parse("0x" + new string('2', 64));

    internal sealed class InterruptibleStore : IL2KeyValueStore
    {
        private readonly InMemoryKeyValueStore _data = new();
        internal Action? BeforeDelete { get; set; }
        public bool Delete(ReadOnlySpan<byte> key)
        {
            BeforeDelete?.Invoke();
            return _data.Delete(key);
        }
        public long Count => _data.Count;
        public void Put(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => _data.Put(key, value);
        public bool TryPut(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) => _data.TryPut(key, value);
        public bool CompareExchange(ReadOnlySpan<byte> key, ReadOnlySpan<byte> expectedValue, ReadOnlySpan<byte> newValue)
            => _data.CompareExchange(key, expectedValue, newValue);
        public byte[]? Get(ReadOnlySpan<byte> key) => _data.Get(key);
        public bool Contains(ReadOnlySpan<byte> key) => _data.Contains(key);
        public IEnumerable<(byte[] Key, byte[] Value)> EnumeratePrefix(ReadOnlySpan<byte> prefix)
            => _data.EnumeratePrefix(prefix);
        public IEnumerable<(byte[] Key, byte[] Value)> EnumerateRange(ReadOnlySpan<byte> startInclusive, ReadOnlySpan<byte> endExclusive)
            => _data.EnumerateRange(startInclusive, endExclusive);
        public void Dispose() => _data.Dispose();
    }

    [TestMethod]
    public void RecoveryIndex_InterruptedMarkerCleanupRetainsRouterStateUntilRetry()
    {
        using var store = new InterruptibleStore();
        var (rpc, _) = BuildRpc();
        using var client = rpc;
        var scanner = new RpcMessageRouterEventScanner(rpc, ContractHash, ChainId, store, 10);
        using var router = new RpcMessageRouter(rpc, ContractHash, ChainId, [1, 2, 3], eventScanner: scanner);
        var calls = new ulong[] { 1, 2, 3 }.Select(n => RpcMessageRouter.DecodeMessage(EncodeMessage(n))).ToArray();
        var attempts = 0;
        store.BeforeDelete = () =>
        {
            if (++attempts == 2) throw new IOException("interrupted marker delete");
        };
        Assert.ThrowsExactly<IOException>(() => router.ConfirmL1MessagesConsumed(calls));
        Assert.AreEqual(0, router.ConsumedInboundNonceCount);
        Assert.AreEqual(3, router.KnownInboundNonceCount);
        CollectionAssert.AreEqual(new ulong[] { 2, 3 }, scanner.LoadTrackedNonces().ToArray());
        store.BeforeDelete = null;
        router.ConfirmL1MessagesConsumed(calls);
        Assert.AreEqual(3, router.ConsumedInboundNonceCount);
        Assert.AreEqual(0, router.KnownInboundNonceCount);
        Assert.AreEqual(0, scanner.LoadTrackedNonces().Count);
        scanner.TrackNonce(2);
        router.ConfirmL1MessagesConsumed(calls);
        Assert.AreEqual(0, scanner.LoadTrackedNonces().Count);
    }

    [TestMethod]
    public void RecoveryIndex_MarkerCallbacksCannotAlterValidatedHashes()
    {
        using var store = new InterruptibleStore();
        var (rpc, _) = BuildRpc();
        using var client = rpc;
        var scanner = new RpcMessageRouterEventScanner(rpc, ContractHash, ChainId, store, 10);
        using var router = new RpcMessageRouter(rpc, ContractHash, ChainId, [1, 2], eventScanner: scanner);
        var calls = new[] { RpcMessageRouter.DecodeMessage(EncodeMessage(1)), RpcMessageRouter.DecodeMessage(EncodeMessage(2)) };
        store.BeforeDelete = () =>
        {
            var reader = new Neo.IO.MemoryReader(new byte[UInt256.Length]);
            calls[1].MessageHash.Deserialize(ref reader);
        };
        router.ConfirmL1MessagesConsumed(calls);
        store.BeforeDelete = null;
        router.ConfirmL1MessagesConsumed([RpcMessageRouter.DecodeMessage(EncodeMessage(2))]);
        Assert.AreEqual(2, router.ConsumedInboundNonceCount);
    }

    [TestMethod]
    public void Scanner_ContractRemainsBoundToOriginalCursorIdentity()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, _) = BuildRpc();
        using var client = rpc;
        var contract = new UInt160(ContractHash.GetSpan());
        using var scanner = new L1BlockEventScannerCore(rpc, contract, store, [1], 0, 0, 1, "calls");
        var reader = new Neo.IO.MemoryReader(new byte[UInt160.Length * 2]);
        contract.Deserialize(ref reader);
        Assert.AreEqual(ContractHash, scanner.ContractHash);
        scanner.ContractHash.Deserialize(ref reader);
        Assert.AreEqual(ContractHash, scanner.ContractHash);
    }

    [TestMethod]
    public async Task Scan_DiscoversFinalizedEvent_AndRestoresDurableNonce()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        RegisterChain(stub, eventChainId: ChainId, nonce: 7);

        using (var scanner = new RpcMessageRouterEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1))
        {
            var observed = new List<ulong>();
            Assert.AreEqual(1, await scanner.ScanAsync(observed.Add));
            CollectionAssert.AreEqual(new ulong[] { 7 }, observed);
            CollectionAssert.AreEqual(new ulong[] { 7 }, scanner.LoadTrackedNonces().ToArray());
        }

        using var restarted = new RpcMessageRouterEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1);
        CollectionAssert.AreEqual(new ulong[] { 7 }, restarted.LoadTrackedNonces().ToArray());
        Assert.AreEqual(0, await restarted.ScanAsync(_ => Assert.Fail("cursor replayed a committed event")));
        Assert.IsTrue(stub.RpcCaptured.Any(call => call.Method == "getblockhash"));
    }

    [TestMethod]
    public async Task Scan_IgnoresDifferentChain()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        RegisterChain(stub, eventChainId: ChainId + 1, nonce: 9);
        using var scanner = new RpcMessageRouterEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1);

        var observed = new List<ulong>();
        Assert.AreEqual(1, await scanner.ScanAsync(observed.Add));
        Assert.AreEqual(0, observed.Count);
        Assert.AreEqual(0, scanner.LoadTrackedNonces().Count);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Router_RejectsScannerForAnotherChainOrBridgeBeforeSeeding(bool otherChain)
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, _) = BuildRpc();
        using var client = rpc;
        using var scanner = new RpcMessageRouterEventScanner(rpc, ContractHash, ChainId, store, 10);
        Assert.ThrowsExactly<ArgumentException>(() => new RpcMessageRouter(
            rpc, otherChain ? ContractHash : Receiver, otherChain ? ChainId + 1 : ChainId,
            [7], eventScanner: scanner));
        Assert.AreEqual(0, scanner.LoadTrackedNonces().Count);
    }

    [TestMethod]
    public async Task Router_LateDiscoveryOfConfirmedCallDoesNotLeaveADurableNonce()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var client = rpc;
        RegisterChain(stub, ChainId, 7);
        var scanner = new RpcMessageRouterEventScanner(rpc, ContractHash, ChainId, store, 10);
        using (var router = new RpcMessageRouter(rpc, ContractHash, ChainId, [], eventScanner: scanner))
        {
            router.ConfirmL1MessagesConsumed([RpcMessageRouter.DecodeMessage(EncodeMessage(7))]);
            Assert.AreEqual(0, (await router.DequeueL1MessagesAsync(ChainId, 1)).Count);
            Assert.AreEqual(0, scanner.LoadTrackedNonces().Count);
            Assert.AreEqual(0, stub.Captured.Count);
        }

        var reopened = new RpcMessageRouterEventScanner(rpc, ContractHash, ChainId, store, 10);
        using var restarted = new RpcMessageRouter(rpc, ContractHash, ChainId, [], eventScanner: reopened);
        Assert.AreEqual(0, restarted.KnownInboundNonceCount);
        Assert.AreEqual(0, (await restarted.DequeueL1MessagesAsync(ChainId, 1)).Count);
    }

    [TestMethod]
    public async Task Router_DequeueDiscoversEventViaScanner()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        const ulong nonce = 7;
        RegisterChain(stub, eventChainId: ChainId, nonce: nonce);
        var encoded = EncodeMessage(nonce);
        stub.Register((method, _, _) => method switch
        {
            "getL1ToL2" or "getL1ToL2Message" => StubRpcHandler.ByteArrayBase64(encoded),
            "isConsumed" => StubRpcHandler.Boolean(false),
            _ => null,
        });

        var scanner = new RpcMessageRouterEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1);
        using var router = new RpcMessageRouter(
            rpc, ContractHash, ChainId, Array.Empty<ulong>(),
            cacheTtl: TimeSpan.Zero, eventScanner: scanner);

        var inbound = await router.DequeueL1MessagesAsync(ChainId, maxMessages: 10);
        Assert.AreEqual(1, inbound.Count);
        Assert.AreEqual(nonce, inbound[0].Nonce);
        Assert.AreEqual(MessageType.Call, inbound[0].MessageType);
        Assert.AreNotEqual(UInt256.Zero, inbound[0].MessageHash);
    }

    [TestMethod]
    public async Task Rollback_ReindexesCallAfterConfirmationAndDoesNotRescanEarlierBlocks()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        RegisterChain(stub, eventChainId: ChainId, nonce: 7);
        var encoded = EncodeMessage(7);
        stub.Register((method, _, _) => method switch
        {
            "getL1ToL2" or "getL1ToL2Message" => StubRpcHandler.ByteArrayBase64(encoded),
            "isConsumed" => StubRpcHandler.Boolean(false),
            _ => null,
        });
        var scanner = new RpcMessageRouterEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1);
        CrossChainMessage call;
        using (var router = new RpcMessageRouter(rpc, ContractHash, ChainId, [], eventScanner: scanner))
        {
            call = (await router.DequeueL1MessagesAsync(ChainId, 1)).Single();
            router.ConfirmL1MessagesConsumed([call]);
            Assert.AreEqual(0, scanner.LoadTrackedNonces().Count);
            var recovery = (IRevertibleL1MessageSource)router;
            var conflict = MessageBuilder.Build(0, ChainId, 7, Sender, Receiver, MessageType.Call, new byte[] { 0xff });
            Assert.ThrowsExactly<InvalidDataException>(() => recovery.RestoreRevertedMessages(ChainId, [conflict]));
            Assert.AreEqual(0, scanner.LoadTrackedNonces().Count);
            recovery.RestoreRevertedMessages(ChainId, [call]);
            recovery.RestoreRevertedMessages(ChainId, [call]);
            Assert.AreEqual(7UL, scanner.LoadTrackedNonces().Single());
        }
        var reopened = new RpcMessageRouterEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1);
        using var restarted = new RpcMessageRouter(rpc, ContractHash, ChainId, [], eventScanner: reopened);
        Assert.AreEqual(0, await reopened.ScanAsync(_ => Assert.Fail("Scanner replayed an older block")));
        Assert.AreEqual(call, (await restarted.DequeueL1MessagesAsync(ChainId, 1)).Single());
        restarted.ConfirmL1MessagesConsumed([call]);
        Assert.AreEqual(0, reopened.LoadTrackedNonces().Count);
    }

    private static (JsonRpcClient Rpc, StubRpcHandler Stub) BuildRpc()
    {
        var stub = new StubRpcHandler();
        var http = new HttpClient(stub);
        return (new JsonRpcClient(new Uri(Endpoint), http), stub);
    }

    private static void RegisterChain(
        StubRpcHandler stub,
        uint eventChainId,
        ulong nonce,
        UInt160? eventContract = null)
    {
        stub.RegisterRpc((method, parameters) => method switch
        {
            "getblockcount" => new JNumber(12),
            "getblockhash" => new JString(Block10Hash.ToString()),
            "getblock" => Block(),
            "getapplicationlog" => ApplicationLog(
                eventChainId, nonce, eventContract ?? ContractHash),
            _ => null,
        });
    }

    private static JObject Block() => new()
    {
        ["index"] = 10,
        ["hash"] = Block10Hash.ToString(),
        ["previousblockhash"] = Block9Hash.ToString(),
        ["tx"] = new JArray
        {
            new JObject { ["hash"] = TransactionHash.ToString() },
        },
    };

    private static JObject ApplicationLog(uint chainId, ulong nonce, UInt160 eventContract) => new()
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
                        ["contract"] = eventContract.ToString(),
                        ["eventname"] = "L1ToL2Enqueued",
                        ["state"] = new JObject
                        {
                            ["type"] = "Array",
                            ["value"] = new JArray
                            {
                                Integer(chainId),
                                Integer(nonce),
                                ByteString(Sender),
                                ByteString(Receiver),
                            },
                        },
                    },
                },
            },
        },
    };

    private static JObject Integer<T>(T value) where T : IFormattable => new()
    {
        ["type"] = "Integer",
        ["value"] = value.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
    };

    private static JObject ByteString(UInt160 hash) => new()
    {
        ["type"] = "ByteString",
        ["value"] = Convert.ToBase64String(hash.GetSpan().ToArray()),
    };

    private static byte[] EncodeMessage(ulong nonce)
    {
        var payload = new byte[] { 0xAB, 0xCD };
        var encoded = new byte[4 + 4 + 8 + 20 + 20 + 1 + 4 + payload.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(encoded.AsSpan(0, 4), 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(encoded.AsSpan(4, 4), ChainId);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(encoded.AsSpan(8, 8), nonce);
        Sender.GetSpan().CopyTo(encoded.AsSpan(16, 20));
        Receiver.GetSpan().CopyTo(encoded.AsSpan(36, 20));
        encoded[56] = (byte)MessageType.Call;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(encoded.AsSpan(57, 4), payload.Length);
        payload.CopyTo(encoded.AsSpan(61));
        return encoded;
    }
}
