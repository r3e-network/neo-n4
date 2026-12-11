using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Neo;
using Neo.L2.ForcedInclusion;
using Neo.L2.Settlement.Rpc;
using Neo.Network.P2P.Payloads;

namespace Neo.L2.IntegrationTests;

/// <summary>Runs the real RollupHub N3 NEF in an isolated NeoVM host, then reads nonce
/// zero through the production N4 JSON-RPC client and forced-inclusion source.</summary>
/// <remarks>See doc.md §3.2 and §15.4. The two processes must not share Neo assemblies:
/// L1 contracts use Neo 3.10.1 while the L2 libraries target the N4 core fork.</remarks>
[TestClass]
[DoNotParallelize]
public sealed class UT_RpcForcedInclusion_RealContract
{
    [TestMethod]
    public async Task RollupHubNonceZero_RealVm_JsonRpc_DrainsCanonicalEntry()
    {
        var transaction = RealTransaction();
        using var host = new RpcTestHost();
        var setup = await host.StartAndSetupAsync(transaction.Bytes);
        Assert.AreEqual(60 + transaction.Bytes.Length, setup.EntryLength);
        using var rpc = new JsonRpcClient(host.Endpoint, httpClient: null);
        using var source = new RpcForcedInclusionSource(
            rpc, setup.ContractHash, 1001, new[] { 0UL }, cacheTtl: TimeSpan.Zero);

        var drained = await source.DrainAsync(10);
        Assert.AreEqual(1, drained.Count);
        Assert.AreEqual(0UL, drained[0].Nonce);
        Assert.AreEqual(setup.Sender, drained[0].Sender);
        Assert.AreEqual(transaction.Hash, drained[0].TxHash);
        CollectionAssert.AreEqual(transaction.Bytes, drained[0].SerializedTx.ToArray());

        var confirmation = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => source.ConfirmConsumedAsync(0).AsTask());
        StringAssert.Contains(confirmation.Message, "not confirmed consumed");
        Assert.AreEqual(1, (await source.DrainAsync(10)).Count);
    }

    private static (byte[] Bytes, UInt256 Hash) RealTransaction()
    {
        var transaction = new Transaction
        {
            Nonce = 7,
            SystemFee = 1_000_000,
            NetworkFee = 1_000_000,
            ValidUntilBlock = 1_000,
            Signers = [new Signer { Account = UInt160.Parse("0x" + new string('1', 40)), Scopes = WitnessScope.CalledByEntry }],
            Attributes = Array.Empty<TransactionAttribute>(),
            Script = new byte[] { 1 },
            Witnesses = [new Witness { InvocationScript = Array.Empty<byte>(), VerificationScript = Array.Empty<byte>() }],
        };
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            ((Neo.IO.ISerializable)transaction).Serialize(writer);
        return (stream.ToArray(), transaction.Hash);
    }

    private sealed record SetupResult(UInt160 ContractHash, UInt160 Sender, int EntryLength);

    private sealed class RpcTestHost : IDisposable
    {
        private readonly Process _process;
        internal Uri Endpoint { get; }

        internal RpcTestHost()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            Endpoint = new Uri($"http://127.0.0.1:{port}/");
#if DEBUG
            const string configuration = "Debug";
#else
            const string configuration = "Release";
#endif
            var assembly = ResolveRpcTestHostAssembly(configuration);
            if (!File.Exists(assembly)) throw new FileNotFoundException("RollupHub RPC test host is not built", assembly);
            var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
            _process = new Process
            {
                StartInfo = new ProcessStartInfo(dotnet)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                },
            };
            _process.StartInfo.ArgumentList.Add(assembly);
            _process.StartInfo.ArgumentList.Add(port.ToString());
        }

        internal async Task<SetupResult> StartAndSetupAsync(byte[] transaction)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            if (!_process.Start()) throw new InvalidOperationException("failed to start RollupHub RPC test host");
            var output = new StringBuilder();
            _process.OutputDataReceived += (_, eventArgs) => { if (eventArgs.Data is not null) output.AppendLine(eventArgs.Data); };
            _process.ErrorDataReceived += (_, eventArgs) => { if (eventArgs.Data is not null) output.AppendLine(eventArgs.Data); };
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (true)
            {
                if (_process.HasExited)
                    throw new InvalidOperationException($"RPC host exited {_process.ExitCode}: {output}");
                try
                {
                    using var health = await http.GetAsync(new Uri(Endpoint, "health"));
                    if (health.IsSuccessStatusCode) break;
                }
                catch (HttpRequestException) when (DateTime.UtcNow < deadline) { }
                if (DateTime.UtcNow >= deadline)
                    throw new TimeoutException($"RPC host did not become ready: {output}");
                await Task.Delay(50);
            }

            using var response = await http.PostAsync(new Uri(Endpoint, "setup"), new StringContent(
                JsonSerializer.Serialize(new { transaction = Convert.ToBase64String(transaction) }),
                Encoding.UTF8, "application/json"));
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"RollupHub deployment/setup failed: {body}");
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            Assert.AreEqual("0", root.GetProperty("nonce").GetString());
            return new SetupResult(
                UInt160.Parse(root.GetProperty("hash").GetString()!),
                UInt160.Parse(root.GetProperty("sender").GetString()!),
                root.GetProperty("entryLength").GetInt32());
        }

        public void Dispose()
        {
            try
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
                _process.WaitForExit(5000);
            }
            finally
            {
                _process.Dispose();
            }
        }

        private static string ResolveRpcTestHostAssembly(string configuration)
        {
            var localCopy = Path.Combine(AppContext.BaseDirectory, "NeoHub.Contracts.RpcTestHost.dll");
            if (File.Exists(localCopy)) return localCopy;

            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                var hostDir = Path.Combine(dir.FullName, "NeoHub.Contracts.RpcTestHost", "bin", configuration, "net10.0");
                if (Directory.Exists(hostDir))
                {
                    var rid = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;
                    var ridCandidate = Path.Combine(hostDir, rid, "NeoHub.Contracts.RpcTestHost.dll");
                    if (File.Exists(ridCandidate)) return ridCandidate;
                    foreach (var fallbackRid in new[] { "win-x64", "linux-x64", "osx-arm64", "osx-x64" })
                    {
                        var candidate = Path.Combine(hostDir, fallbackRid, "NeoHub.Contracts.RpcTestHost.dll");
                        if (File.Exists(candidate)) return candidate;
                    }
                    var plainCandidate = Path.Combine(hostDir, "NeoHub.Contracts.RpcTestHost.dll");
                    if (File.Exists(plainCandidate)) return plainCandidate;
                }
                dir = dir.Parent;
            }
            return Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..", "..",
                "NeoHub.Contracts.RpcTestHost", "bin", configuration, "net10.0",
                "NeoHub.Contracts.RpcTestHost.dll"));
        }
    }
}
