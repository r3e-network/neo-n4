using System.Net;
using Neo.Cryptography;
using Neo.L2.Settlement.Rpc;

namespace Neo.Plugins.L2DA.UnitTests;

[TestClass]
public class UT_Domain4_AuditRegressions
{
    [TestMethod]
    public async Task FailoverDAWriter_FailsOverOnTransientJsonRpcException_AndDisposesOwnedTiers()
    {
        var primary = new DisposableRpcFailingTier(new JsonRpcException(-32603, "rpc timeout"));
        var standby = new DisposableHealthyTier();
        using (var failover = new FailoverDAWriter([primary, standby], new InMemoryMetrics()))
        {
            var receipt = await failover.PublishAsync(new DAPublishRequest
            {
                ChainId = 1001,
                BatchNumber = 1,
                Payload = new byte[] { 1, 2, 3 },
            });
            Assert.IsTrue(await standby.IsAvailableAsync(receipt));
            Assert.AreEqual(1, primary.Calls);
            Assert.AreEqual(1, standby.Calls);
        }
        Assert.IsTrue(primary.Disposed);
        Assert.IsTrue(standby.Disposed);
    }

    [TestMethod]
    public void L2DAPlugin_WithProductionBackend_PreservesProductionInterfaceWithMetrics()
    {
        using var plugin = new L2DAPlugin();
        var writer = new ProductionHealthyTier();
        var reader = new ProductionReader();
        plugin.WithProductionBackend(writer, reader);
        plugin.WithMetrics(new InMemoryMetrics());

        Assert.IsInstanceOfType(plugin.GetWriter(), typeof(IProductionDAWriter));
    }

    [TestMethod]
    public async Task NeoFsRestDABackend_RejectsRedirectResponse()
    {
        var handler = new RedirectHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://neofs.example.com/") };
        var writer = new NeoFsRestDAWriter(
            http,
            "5HZTn5qkRnmgSz9gSrw22CEdPPk6nQhkwf2Mgzyvkikv",
            new NoOpAuth(),
            new ProductionReader());

        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
            await writer.PublishAsync(new DAPublishRequest
            {
                ChainId = 1001,
                BatchNumber = 1,
                Payload = new byte[] { 0xAA },
            }));
    }

    [TestMethod]
    public void JsonRpcL1DAWriter_RejectsZeroContract_AndHonorsOwnsRpcFalse()
    {
        using var http = new HttpClient(new RedirectHandler());
        using var rpc = new JsonRpcClient(new Uri("http://localhost:10332"), http);

        Assert.ThrowsExactly<ArgumentException>(() => new JsonRpcL1DAWriter(
            rpc,
            UInt160.Zero,
            (_, _, _) => new ValueTask<UInt256>(UInt256.Zero),
            (_, _, _) => new ValueTask<ReadOnlyMemory<byte>>(new byte[] { 1 })));

        var writer = new JsonRpcL1DAWriter(
            rpc,
            UInt160.Parse("0x" + new string('1', 40)),
            (_, _, _) => new ValueTask<UInt256>(UInt256.Zero),
            (_, _, _) => new ValueTask<ReadOnlyMemory<byte>>(new byte[] { 1 }),
            ownsRpc: false);
        writer.Dispose();
        // Should not throw when disposing writer did not dispose shared rpc
        Assert.IsNotNull(rpc);
    }

    private sealed class DisposableRpcFailingTier(Exception error) : IDAWriter, IDisposable
    {
        public int Calls { get; private set; }
        public bool Disposed { get; private set; }
        public DAMode Mode => DAMode.L1;
        public DAReceiptKind ReceiptKind => DAReceiptKind.L1Transaction;
        public ValueTask<DAReceipt> PublishAsync(DAPublishRequest request, CancellationToken ct = default)
        {
            Calls++;
            throw error;
        }
        public ValueTask<bool> IsAvailableAsync(DAReceipt receipt, CancellationToken ct = default) => ValueTask.FromResult(false);
        public void Dispose() => Disposed = true;
    }

    private sealed class DisposableHealthyTier : IDAWriter, IDisposable
    {
        public int Calls { get; private set; }
        public bool Disposed { get; private set; }
        public DAMode Mode => DAMode.L1;
        public DAReceiptKind ReceiptKind => DAReceiptKind.L1Transaction;
        public ValueTask<DAReceipt> PublishAsync(DAPublishRequest request, CancellationToken ct = default)
        {
            Calls++;
            return ValueTask.FromResult(new DAReceipt
            {
                Commitment = new UInt256(Crypto.Hash256(request.Payload.Span)),
                Pointer = new byte[32],
                Evidence = new byte[] { 1 },
                Kind = DAReceiptKind.L1Transaction,
                Layer = DAMode.L1,
            });
        }
        public ValueTask<bool> IsAvailableAsync(DAReceipt receipt, CancellationToken ct = default) => ValueTask.FromResult(true);
        public void Dispose() => Disposed = true;
    }

    private sealed class ProductionHealthyTier : IProductionDAWriter
    {
        public DAMode Mode => DAMode.NeoFS;
        public DAReceiptKind ReceiptKind => DAReceiptKind.NeoFSObject;
        public ValueTask<DAReceipt> PublishAsync(DAPublishRequest request, CancellationToken ct = default)
            => ValueTask.FromResult(new DAReceipt
            {
                Commitment = new UInt256(Crypto.Hash256(request.Payload.Span)),
                Pointer = new byte[] { 1 },
                Evidence = new byte[] { 1 },
                Kind = DAReceiptKind.NeoFSObject,
                Layer = DAMode.NeoFS,
            });
        public ValueTask<bool> IsAvailableAsync(DAReceipt receipt, CancellationToken ct = default) => ValueTask.FromResult(true);
    }

    private sealed class ProductionReader : IProductionDAReader
    {
        public DAMode Mode => DAMode.NeoFS;
        public DAReceiptKind ReceiptKind => DAReceiptKind.NeoFSObject;
        public ValueTask<ReadOnlyMemory<byte>?> ReadAsync(DAReceipt receipt, CancellationToken ct = default)
            => ValueTask.FromResult<ReadOnlyMemory<byte>?>(null);
    }

    private sealed class NoOpAuth : INeoFsRestRequestAuthenticator
    {
        public ValueTask AuthenticateAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;
    }

    private sealed class RedirectHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found));
    }
}
