using System.Net.Http;
using Neo.Json;
using Neo.L2.Batch;
using Neo.L2.Persistence;
using Neo.L2.Settlement.Rpc;

namespace Neo.L2.ForcedInclusion.UnitTests;

[TestClass]
public class UT_RpcForcedInclusionEventScanner
{
    private const uint ChainId = 4242;
    private const string Endpoint = "http://l1.example:30332";
    private static readonly UInt160 ContractHash = UInt160.Parse("0x" + new string('a', 40));
    private static readonly UInt256 Block9Hash = UInt256.Parse("0x" + new string('9', 64));
    private static readonly UInt256 Block10Hash = UInt256.Parse("0x" + new string('1', 64));
    private static readonly UInt256 TransactionHash = UInt256.Parse("0x" + new string('2', 64));

    [TestMethod]
    public async Task Scan_DiscoversFinalizedEvent_AndRestoresDurableNonce()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        RegisterChain(stub, eventChainId: ChainId, nonce: 7);

        using (var scanner = new RpcForcedInclusionEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1))
        {
            var observed = new List<ulong>();
            Assert.AreEqual(1, await scanner.ScanAsync(observed.Add));
            CollectionAssert.AreEqual(new ulong[] { 7 }, observed);
            CollectionAssert.AreEqual(new ulong[] { 7 }, scanner.LoadTrackedNonces().ToArray());
        }

        using var restarted = new RpcForcedInclusionEventScanner(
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
        using var scanner = new RpcForcedInclusionEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1);

        var observed = new List<ulong>();
        Assert.AreEqual(1, await scanner.ScanAsync(observed.Add));
        Assert.AreEqual(0, observed.Count);
        Assert.AreEqual(0, scanner.LoadTrackedNonces().Count);
    }

    [TestMethod]
    public async Task Scan_IgnoresSameNamedEventFromDifferentContract()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        RegisterChain(
            stub,
            eventChainId: ChainId,
            nonce: 9,
            eventContract: UInt160.Parse("0x" + new string('b', 40)));
        using var scanner = new RpcForcedInclusionEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1);

        var observed = new List<ulong>();
        Assert.AreEqual(1, await scanner.ScanAsync(observed.Add));
        Assert.AreEqual(0, observed.Count);
        Assert.AreEqual(0, scanner.LoadTrackedNonces().Count);
    }

    [TestMethod]
    public async Task Scan_ApplicationLogFailure_DoesNotAdvanceCursor()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        var failLog = true;
        RegisterChain(stub, eventChainId: ChainId, nonce: 7, failApplicationLog: () => failLog);
        using var scanner = new RpcForcedInclusionEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await scanner.ScanAsync(_ => { }));
        failLog = false;
        Assert.AreEqual(1, await scanner.ScanAsync(_ => { }));
        Assert.AreEqual(
            2,
            stub.RpcCaptured.Count(call => call.Method == "getblock"),
            "the failed block must be replayed because its cursor was not committed");
    }

    [TestMethod]
    public async Task Scan_ChangedCommittedHash_FailsClosed()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        var changed = false;
        RegisterChain(stub, eventChainId: ChainId, nonce: 7, changedResumeHash: () => changed);
        using var scanner = new RpcForcedInclusionEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1);

        Assert.AreEqual(1, await scanner.ScanAsync(_ => { }));
        changed = true;
        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            async () => await scanner.ScanAsync(_ => { }));
    }

    [TestMethod]
    public async Task Source_DrainDiscoversEvent_AndConsumedConfirmationForgetsIt()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        RegisterChain(stub, eventChainId: ChainId, nonce: 7);
        var transaction = RealTransaction(7);
        var entry = EncodeEntry(transaction, deadline: 100);
        var consumed = false;
        stub.Register((method, _, _) => method switch
        {
            "getForcedInclusion" => StubRpcHandler.ByteArrayBase64(entry),
            "isConsumed" => StubRpcHandler.Boolean(consumed),
            "getNextForcedNonce" => new JObject { ["type"] = "Integer", ["value"] = consumed ? "8" : "7" },
            _ => null,
        });
        var scanner = new RpcForcedInclusionEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1);
        using var source = new RpcForcedInclusionSource(
            rpc, ContractHash, ChainId, Array.Empty<ulong>(),
            cacheTtl: TimeSpan.Zero, eventScanner: scanner);

        var pending = await source.DrainAsync(10);
        Assert.AreEqual(1, pending.Count);
        Assert.AreEqual(7UL, pending[0].Nonce);
        consumed = true;
        await source.ConfirmConsumedAsync(7);

        using var restored = new RpcForcedInclusionEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1);
        Assert.AreEqual(0, restored.LoadTrackedNonces().Count);
    }

    [TestMethod]
    public async Task QueuePrefix_DisputedConsumptionRetainsRollbackIdentityAcrossRocksDbRestart()
    {
        var directory = Directory.CreateTempSubdirectory("n4-forced-dispute-");
        try
        {
            var (rpc, stub) = BuildRpc();
            using var _ = rpc;
            RegisterChain(stub, ChainId, 7);
            var original = RealTransaction(7);
            var disputed = true;
            var transaction = original;
            stub.Register((method, _, _) => method switch
            {
                "getForcedInclusion" => StubRpcHandler.ByteArrayBase64(EncodeEntry(transaction, 100)),
                "isConsumed" => StubRpcHandler.Boolean(disputed),
                "getNextForcedNonce" => new JObject { ["type"] = "Integer", ["value"] = "7" },
                _ => null,
            });
            using (var store = new RocksDbKeyValueStore(directory.FullName))
            using (var scanner = new RpcForcedInclusionEventScanner(rpc, ContractHash, ChainId, store, 10))
            using (var source = new RpcForcedInclusionSource(rpc, ContractHash, ChainId, [], eventScanner: scanner))
            {
                source.RestoreRevertedTransactions(ChainId, [(7, TransactionHasher.Hash(original))]);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => source.DrainForBatchAsync(1).AsTask());
                Assert.AreEqual(7UL, scanner.LoadTrackedNonces().Single());
            }
            using var reopened = new RocksDbKeyValueStore(directory.FullName);
            using var scanner2 = new RpcForcedInclusionEventScanner(rpc, ContractHash, ChainId, reopened, 10);
            using var recovered = new RpcForcedInclusionSource(rpc, ContractHash, ChainId, [], eventScanner: scanner2);
            disputed = false;
            transaction = RealTransaction(8);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => recovered.DrainForBatchAsync(1).AsTask());
            transaction = original;
            Assert.AreEqual(7UL, (await recovered.DrainForBatchAsync(1)).Single().Nonce);
            Assert.AreEqual(1, stub.RpcCaptured.Count(call => call.Method == "getblock"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task RestoreRevertedTransactions_RetainsIdentityAcrossRestartWithoutCursorReplay()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        RegisterChain(stub, eventChainId: ChainId, nonce: 7);
        var original = RealTransaction(7);
        var transaction = original;
        var consumed = true;
        stub.Register((method, _, _) => method switch
        {
            "getForcedInclusion" => StubRpcHandler.ByteArrayBase64(EncodeEntry(transaction, deadline: 100)),
            "isConsumed" => StubRpcHandler.Boolean(consumed),
            "getNextForcedNonce" => new JObject { ["type"] = "Integer", ["value"] = consumed ? "8" : "7" },
            _ => null,
        });

        RpcForcedInclusionSource Open() => new(rpc, ContractHash, ChainId, [],
            cacheTtl: TimeSpan.FromHours(1),
            eventScanner: new RpcForcedInclusionEventScanner(rpc, ContractHash, ChainId, store, 10));
        var expected = TransactionHasher.Hash(original);
        using (var source = Open())
        {
            Assert.AreEqual(0, (await source.DrainAsync(10)).Count);
            Assert.AreEqual(0, source.KnownNonceCount);
            var calls = stub.RpcCaptured.Count;
            consumed = false;
            source.RestoreRevertedTransactions(ChainId, [(7, expected)]);
            source.RestoreRevertedTransactions(ChainId, [(7, expected)]);
            Assert.AreEqual(calls, stub.RpcCaptured.Count);
            Assert.AreEqual(expected, (await source.DrainAsync(1)).Single().TxHash);
        }
        using (var restarted = Open())
        {
            Assert.AreEqual(1, restarted.KnownNonceCount);
            transaction = RealTransaction(8);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => restarted.DrainAsync(1).AsTask());
            transaction = original;
            Assert.AreEqual(expected, (await restarted.DrainAsync(1)).Single().TxHash);
            consumed = true;
            await restarted.ConfirmConsumedAsync(7);
        }
        using var confirmed = Open();
        Assert.AreEqual(0, confirmed.KnownNonceCount);
        Assert.AreEqual(1, stub.RpcCaptured.Count(call => call.Method == "getblock"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RestoreRevertedTransactions_IgnoresStaleConsumptionRead(bool confirmation)
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        RegisterChain(stub, eventChainId: ChainId, nonce: 7);
        var original = RealTransaction(7);
        var entry = EncodeEntry(original, deadline: 100);
        var hash = TransactionHasher.Hash(original);
        using var scanner = new RpcForcedInclusionEventScanner(rpc, ContractHash, ChainId, store, 10);
        using var source = new RpcForcedInclusionSource(rpc, ContractHash, ChainId, [7], eventScanner: scanner);
        var reads = 0;
        stub.Register((method, _, _) =>
        {
            if (method == "getForcedInclusion") return StubRpcHandler.ByteArrayBase64(entry);
            if (method != "isConsumed") return null;
            // L1 has already answered true when governance restores the nonce,
            // but the client has not applied that old response yet.
            if (Interlocked.Increment(ref reads) == 1)
            {
                source.RestoreRevertedTransactions(ChainId, [(7, hash)]);
                return StubRpcHandler.Boolean(true);
            }
            return StubRpcHandler.Boolean(false);
        });
        if (confirmation)
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => source.ConfirmConsumedAsync(7).AsTask());
        Assert.AreEqual(hash, (await source.DrainAsync(1)).Single().TxHash);
        CollectionAssert.AreEqual(new ulong[] { 7 }, scanner.LoadTrackedNonces().ToArray());
        Assert.AreEqual(2, reads);
    }

    [TestMethod]
    public async Task RestoreRevertedTransactions_LocalQueueChecksAllIdentitiesBeforeReopening()
    {
        using var store = new InMemoryKeyValueStore();
        var first = RpcForcedInclusionSource.DecodeEntry(0, EncodeEntry(RealTransaction(7), deadline: 100));
        var second = RpcForcedInclusionSource.DecodeEntry(1, EncodeEntry(RealTransaction(8), deadline: 200));
        using (var source = new InMemoryForcedInclusionSource(ChainId, store))
        {
            source.Enqueue(first);
            source.Enqueue(second);
            await source.ConfirmConsumedAsync(0);
            await source.ConfirmConsumedAsync(1);
            Assert.ThrowsExactly<ArgumentException>(() =>
                source.RestoreRevertedTransactions(ChainId + 1, [(0, first.TxHash)]));
            Assert.ThrowsExactly<InvalidDataException>(() =>
                source.RestoreRevertedTransactions(ChainId, [(0, first.TxHash), (1, first.TxHash)]));
            Assert.AreEqual(0, source.PendingCount);
        }
        using (var reopened = new InMemoryForcedInclusionSource(ChainId, store))
        {
            Assert.AreEqual(0, reopened.PendingCount);
            reopened.RestoreRevertedTransactions(ChainId, [(1, second.TxHash), (0, first.TxHash)]);
            reopened.RestoreRevertedTransactions(ChainId, [(0, first.TxHash)]);
        }
        using (var recovered = new InMemoryForcedInclusionSource(ChainId, store))
        {
            CollectionAssert.AreEqual(new[] { first, second }, (await recovered.DrainAsync(2)).ToArray());
            await recovered.ConfirmConsumedAsync(0);
        }
        using var final = new InMemoryForcedInclusionSource(ChainId, store);
        Assert.AreEqual(second, (await final.DrainAsync(2)).Single());
    }

    [TestMethod]
    public async Task AcknowledgeFinalized_InvalidatesCachedQueueAndWaitsForL1BeforeForgetting()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        RegisterChain(stub, eventChainId: ChainId, nonce: 7);
        var transaction = RealTransaction(7);
        var consumed = false;
        stub.Register((method, _, _) => method switch
        {
            "getForcedInclusion" => StubRpcHandler.ByteArrayBase64(EncodeEntry(transaction, deadline: 100)),
            "isConsumed" => StubRpcHandler.Boolean(consumed),
            "getNextForcedNonce" => new JObject { ["type"] = "Integer", ["value"] = consumed ? "8" : "7" },
            _ => null,
        });
        using var scanner = new RpcForcedInclusionEventScanner(rpc, ContractHash, ChainId, store, 10);
        using var source = new RpcForcedInclusionSource(rpc, ContractHash, ChainId, [],
            cacheTtl: TimeSpan.FromHours(1), eventScanner: scanner);
        Assert.AreEqual(7UL, (await source.DrainAsync(1)).Single().Nonce);
        consumed = true;
        var reads = stub.Captured.Count;
        await source.AcknowledgeFinalizedAsync([new ForcedInclusionConsumptionProof
        {
            Nonce = 7, TxHash = TransactionHasher.Hash(transaction), LeafIndex = 0, Siblings = [],
        }]);
        Assert.AreEqual(reads, stub.Captured.Count);
        Assert.AreEqual(1, scanner.LoadTrackedNonces().Count);
        Assert.AreEqual(0, (await source.DrainAsync(1)).Count);
        Assert.AreEqual(0, scanner.LoadTrackedNonces().Count);
    }

    [TestMethod]
    public async Task Scan_MalformedBlock_ThrowsWithoutAdvancingCursor()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        var malformed = true;
        stub.RegisterRpc((method, parameters) => method switch
        {
            "getblockcount" => new JNumber(12),
            "getblock" => malformed ? new JObject { ["index"] = 10 } : Block(),
            "getapplicationlog" => ApplicationLog(ChainId, 7, ContractHash),
            _ => null,
        });
        using var scanner = new RpcForcedInclusionEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await scanner.ScanAsync(_ => Assert.Fail("invalid block exposed an event")));
        Assert.AreEqual(0, scanner.LoadTrackedNonces().Count);
        malformed = false;
        var observed = new List<ulong>();
        Assert.AreEqual(1, await scanner.ScanAsync(observed.Add));
        CollectionAssert.AreEqual(new ulong[] { 7 }, observed);
        Assert.AreEqual(2, stub.RpcCaptured.Count(call => call.Method == "getblock"));
    }

    [TestMethod]
    public async Task Scan_ConsolidatedRollupHubEvent_DiscoversNonceZeroAndAdvancesCursor()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        stub.RegisterRpc((method, parameters) => method switch
        {
            "getblockcount" => new JNumber(12),
            "getblockhash" => new JString(Block10Hash.ToString()),
            "getblock" => Block(),
            "getapplicationlog" => ConsolidatedApplicationLog(ContractHash),
            _ => null,
        });
        using var scanner = new RpcForcedInclusionEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1);

        var observed = new List<ulong>();
        Assert.AreEqual(1, await scanner.ScanAsync(observed.Add));
        CollectionAssert.AreEqual(new ulong[] { 0 }, observed);
        CollectionAssert.AreEqual(new ulong[] { 0 }, scanner.LoadTrackedNonces().ToArray());
        Assert.AreEqual(0, await scanner.ScanAsync(_ => Assert.Fail("cursor replayed a committed event")));
    }

    [TestMethod]
    public async Task Scan_MalformedConsolidatedPayload_FailsClosedWithoutAdvancingCursor()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        var malformed = true;
        stub.RegisterRpc((method, parameters) => method switch
        {
            "getblockcount" => new JNumber(12),
            "getblock" => Block(),
            "getapplicationlog" => malformed
                ? ApplicationLog(ChainId, 0, ContractHash, "ForcedTransactionEnqueued", fieldCount: 3)
                : ConsolidatedApplicationLog(ContractHash),
            _ => null,
        });
        using var scanner = new RpcForcedInclusionEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await scanner.ScanAsync(_ => Assert.Fail("malformed event exposed a nonce")));
        Assert.AreEqual(0, scanner.LoadTrackedNonces().Count);
        malformed = false;
        var observed = new List<ulong>();
        Assert.AreEqual(1, await scanner.ScanAsync(observed.Add));
        CollectionAssert.AreEqual(new ulong[] { 0 }, observed);
        Assert.AreEqual(2, stub.RpcCaptured.Count(call => call.Method == "getblock"));
    }

    [TestMethod]
    public async Task Scan_ConsolidatedEventFromOtherContract_IsIgnored()
    {
        using var store = new InMemoryKeyValueStore();
        var (rpc, stub) = BuildRpc();
        using var _ = rpc;
        stub.RegisterRpc((method, parameters) => method switch
        {
            "getblockcount" => new JNumber(12),
            "getblock" => Block(),
            "getapplicationlog" => ConsolidatedApplicationLog(UInt160.Parse("0x" + new string('b', 40))),
            _ => null,
        });
        using var scanner = new RpcForcedInclusionEventScanner(
            rpc, ContractHash, ChainId, store, startHeight: 10, finalityDepth: 1);
        Assert.AreEqual(1, await scanner.ScanAsync(_ => Assert.Fail("foreign event exposed a nonce")));
        Assert.AreEqual(0, scanner.LoadTrackedNonces().Count);
    }

    private static JObject ConsolidatedApplicationLog(UInt160 eventContract)
    {
        return ApplicationLog(
            ChainId,
            0,
            eventContract,
            "ForcedTransactionEnqueued",
            sender: UInt160.Parse("0x" + new string('1', 40)));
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
        Func<bool>? failApplicationLog = null,
        Func<bool>? changedResumeHash = null,
        UInt160? eventContract = null)
    {
        stub.RegisterRpc((method, parameters) => method switch
        {
            "getblockcount" => new JNumber(12),
            "getblockhash" => new JString(
                changedResumeHash?.Invoke() == true
                    ? UInt256.Parse("0x" + new string('f', 64)).ToString()
                    : Block10Hash.ToString()),
            "getblock" => Block(),
            "getapplicationlog" when failApplicationLog?.Invoke() == true
                => throw new InvalidOperationException("simulated application-log outage"),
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

    private static JObject ApplicationLog(
        uint chainId,
        ulong nonce,
        UInt160 eventContract,
        string eventName = "ForcedTxEnqueued",
        int fieldCount = 4,
        UInt160? sender = null)
    {
        var fields = new JArray
        {
            Integer(chainId),
            Integer(nonce),
            new JObject
            {
                ["type"] = "ByteString",
                ["value"] = sender is null ? "" : Convert.ToBase64String(sender.GetSpan()),
            },
            new JObject
            {
                ["type"] = "ByteString",
                ["value"] = sender is null ? "" : Convert.ToBase64String(TransactionHash.GetSpan()),
            },
        };
        while (fields.Count > fieldCount) fields.RemoveAt(fields.Count - 1);
        return new JObject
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
                            ["eventname"] = eventName,
                            ["state"] = new JObject
                            {
                                ["type"] = "Array",
                                ["value"] = fields,
                            },
                        },
                    },
                },
            },
        };
    }

    private static JObject Integer<T>(T value) where T : IFormattable => new()
    {
        ["type"] = "Integer",
        ["value"] = value.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
    };

    private static byte[] EncodeEntry(byte[] transaction, uint deadline)
    {
        var sender = UInt160.Parse("0x" + new string('1', 40));
        // The queue's txHash is the canonical transaction id (TransactionHasher), matching what
        // RpcForcedInclusionSource.DecodeEntry re-derives from the drained bytes.
        var hash = TransactionHasher.Hash(transaction);
        var encoded = new byte[20 + 32 + 4 + transaction.Length + 4];
        sender.GetSpan().CopyTo(encoded.AsSpan(0, 20));
        hash.GetSpan().CopyTo(encoded.AsSpan(20, 32));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(
            encoded.AsSpan(52, 4), transaction.Length);
        transaction.CopyTo(encoded.AsSpan(56));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
            encoded.AsSpan(56 + transaction.Length, 4), deadline);
        return encoded;
    }

    private static byte[] RealTransaction(uint nonce)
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
                    Account = UInt160.Parse("0x" + new string('3', 40)),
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
}
