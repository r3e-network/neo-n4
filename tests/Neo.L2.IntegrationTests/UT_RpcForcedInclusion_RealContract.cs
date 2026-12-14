using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Neo;
using Neo.L2.Batch;
using Neo.L2.State;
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
    public async Task RollupHubRegistration_RealVm_ReturnsCanonicalConfigAndGenesisInOneSnapshot()
    {
        using var host = new RpcTestHost();
        var setup = await host.StartAndSetupAsync(RealTransaction().Bytes);
        using var rpc = new JsonRpcClient(host.Endpoint, httpClient: null);
        var registration = await RpcContractReader.ReadChainRegistrationAsync(rpc, setup.ContractHash, 1001);
        Assert.IsTrue(registration.Active);
        Assert.AreEqual(new UInt256(Enumerable.Repeat((byte)0x10, 32).ToArray()), registration.GenesisRoot);
        var config = L2ChainConfigSerializer.Decode(registration.Config.Span);
        Assert.AreEqual(1001u, config.ChainId);
        Assert.AreEqual(SecurityLevel.Validity, config.SecurityLevel);
        Assert.AreEqual(DAMode.L1, config.DAMode);
        Assert.IsTrue(config.Active);
        Assert.IsTrue(config.GatewayEnabled);
        Assert.IsTrue(config.PermissionlessExit);
        var missing = await RpcContractReader.ReadChainRegistrationAsync(rpc, setup.ContractHash, 1002);
        Assert.IsFalse(missing.Active);
        Assert.AreEqual(UInt256.Zero, missing.GenesisRoot);
        Assert.IsTrue(missing.Config.IsEmpty);
    }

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

    [TestMethod]
    [DataRow(2, 0)]
    [DataRow(2, 1)]
    [DataRow(2, 2)]
    [DataRow(ForcedQueueBinding.MaxEntriesPerBatch, ForcedQueueBinding.MaxEntriesPerBatch)]
    public async Task RollupHubConsumption_RealVm_ConfirmsOnlyOutstandingPrefix(int count, int alreadyConsumed)
    {
        var transactions = Enumerable.Range(0, count).Select(i => RealTransaction((uint)i + 7)).ToArray();
        using var host = new RpcTestHost();
        var setup = await host.StartAndSetupAsync(transactions[0].Bytes);
        using var rpc = new JsonRpcClient(host.Endpoint, httpClient: null);
        using var http = new HttpClient { BaseAddress = host.Endpoint };
        var tree = new MerkleTree(transactions.Select(tx => tx.Hash).ToArray());
        var proofs = Enumerable.Range(0, count).Select(i =>
        {
            var proof = tree.GetProof(i);
            return new ForcedInclusionConsumptionProof
            {
                Nonce = (ulong)i,
                LeafIndex = (uint)i,
                TxHash = proof.Leaf,
                Siblings = proof.Siblings,
            };
        }).ToArray();
        var commitment = await SubmitFixtureAsync(http, tree.Root, transactions.Skip(1).Select(tx => tx.Bytes).ToArray(),
            proofs[..alreadyConsumed], 0x11);

        using var queue = new RpcForcedInclusionSource(rpc, setup.ContractHash, 1001, proofs.Select(p => p.Nonce));
        var remaining = await queue.DrainForBatchAsync(count);
        Assert.AreEqual(count - alreadyConsumed, remaining.Count);
        if (remaining.Count > 0) Assert.AreEqual((ulong)alreadyConsumed, remaining[0].Nonce);

        var sent = 0;
        var client = new RpcForcedInclusionFinalizationClient(rpc, setup.ContractHash, setup.ContractHash,
            async (script, token) =>
            {
                sent++;
                using var response = await http.PostAsync("execute",
                    new StringContent(Convert.ToBase64String(script.Span)), token);
                Assert.IsTrue(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));
                return new RpcTransactionReceipt(Hash(0xf1), "HALT", null, 1, 1);
            });
        await client.ConsumeAndConfirmAsync(BatchSerializer.Decode(commitment), proofs);
        await client.ConsumeAndConfirmAsync(1001, 1, proofs);
        Assert.AreEqual(count - alreadyConsumed, sent);
        Assert.AreEqual((ulong)count, await RpcContractReader.ReadForcedHeadAsync(rpc, setup.ContractHash, 1001));
        await queue.AcknowledgeFinalizedAsync(proofs);
        Assert.IsEmpty(await queue.DrainAsync(count));
        Assert.AreEqual(0, queue.KnownNonceCount);
    }

    [TestMethod]
    public async Task SettlementSnapshot_ConcurrentHostsKeepIndependentState()
    {
        var transaction = RealTransaction();
        using var first = new RpcTestHost();
        using var second = new RpcTestHost();
        var setup = await Task.WhenAll(first.StartAndSetupAsync(transaction.Bytes), second.StartAndSetupAsync(transaction.Bytes));
        Assert.AreNotEqual(first.Endpoint, second.Endpoint);
        using var http = new HttpClient { BaseAddress = first.Endpoint };
        await SubmitFixtureAsync(http, transaction.Hash, [], [], 0x11);
        using var rpc = new JsonRpcClient(second.Endpoint, httpClient: null);
        using var client = new RpcSettlementClient(rpc, setup[1].ContractHash,
            (_, _, _, _, _, _, _) => throw new AssertFailedException(), ownsRpc: false);
        Assert.AreEqual(new SettlementBatchSnapshot(BatchStatus.Unknown, null),
            await client.GetBatchSnapshotAsync(1001, 1));
    }

    [TestMethod]
    public async Task SettlementSnapshot_RealVm_FollowsReversionAndReplacementAtSameHeight()
    {
        var transaction = RealTransaction();
        using var host = new RpcTestHost();
        var setup = await host.StartAndSetupAsync(transaction.Bytes);
        using var rpc = new JsonRpcClient(host.Endpoint, httpClient: null);
        using var http = new HttpClient { BaseAddress = host.Endpoint };
        using var client = new RpcSettlementClient(rpc, setup.ContractHash,
            (_, _, _, _, _, _, _) => throw new AssertFailedException(), ownsRpc: false);

        Assert.AreEqual(new SettlementBatchSnapshot(BatchStatus.Unknown, null),
            await client.GetBatchSnapshotAsync(1001, 1));
        var first = await SubmitFixtureAsync(http, transaction.Hash, [], [], 0x11);
        var confirmed = await client.GetBatchSnapshotAsync(1001, 1);
        Assert.AreEqual(BatchStatus.Finalized, confirmed.Status);
        Assert.AreEqual(BatchSerializer.Decode(first), confirmed.Commitment);

        using var revert = await http.PostAsync("revert", null);
        Assert.IsTrue(revert.IsSuccessStatusCode, await revert.Content.ReadAsStringAsync());
        Assert.AreEqual(new SettlementBatchSnapshot(BatchStatus.Reverted, null),
            await client.GetBatchSnapshotAsync(1001, 1));
        var next = await SubmitFixtureAsync(http, transaction.Hash, [], [], 0x12);
        var replacement = await client.GetBatchSnapshotAsync(1001, 1);
        Assert.AreEqual(BatchStatus.Finalized, replacement.Status);
        Assert.AreEqual(BatchSerializer.Decode(next), replacement.Commitment);
        Assert.AreEqual(confirmed.Commitment!.TxRoot, replacement.Commitment!.TxRoot);
        Assert.AreNotEqual(confirmed.Commitment.PostStateRoot, replacement.Commitment.PostStateRoot);
    }

    [TestMethod]
    [DataRow(ProofType.Zk, "pending", BatchStatus.Finalized)]
    [DataRow(ProofType.Multisig, "pending", BatchStatus.Finalized)]
    [DataRow(ProofType.Zk, "changedProof", BatchStatus.Pending)]
    [DataRow(ProofType.Zk, "reverted", BatchStatus.Reverted)]
    [DataRow(ProofType.Zk, "finalized", BatchStatus.Finalized)]
    public async Task PendingFinality_RealVm_RequiresTheExactPendingSlot(
        ProofType type, string scenario, BatchStatus expected)
    {
        var tx = RealTransaction();
        using var host = new RpcTestHost();
        var setup = await host.StartAndSetupAsync(tx.Bytes,
            type == ProofType.Multisig ? SecurityLevel.Settled : SecurityLevel.Validity);
        using var rpc = new JsonRpcClient(host.Endpoint, httpClient: null);
        using var http = new HttpClient { BaseAddress = host.Endpoint };
        using var client = new RpcSettlementClient(rpc, setup.ContractHash,
            (_, _, _, _, _, _, _) => throw new AssertFailedException(), ownsRpc: false);

        var bytes = await SubmitFixtureAsync(http, tx.Hash, [], [], 0x11, pending: true, type);
        var stored = BatchSerializer.Decode(bytes);
        Assert.AreEqual(new SettlementBatchSnapshot(BatchStatus.Pending, stored),
            await client.GetBatchSnapshotAsync(1001, 1));
        var inputs = PublicInputs.FromCommitment(stored, UInt256.Zero, UInt256.Zero, 0,
            ForcedQueueBinding.Compute(1001, 0, []));
        var finalizer = new RpcPendingBatchFinalizer(setup.ContractHash, async (script, token) =>
        {
            if (scenario == "reverted")
            {
                using var revert = await http.PostAsync("revert", null, token);
                Assert.IsTrue(revert.IsSuccessStatusCode, await revert.Content.ReadAsStringAsync(token));
            }
            if (scenario == "finalized")
                await SubmitFixtureAsync(http, tx.Hash, [], [], 0x11);
            using var response = await http.PostAsync("execute",
                new StringContent(Convert.ToBase64String(script.Span)), token);
            Assert.AreEqual(scenario == "pending", response.IsSuccessStatusCode,
                await response.Content.ReadAsStringAsync(token));
            return new RpcTransactionReceipt(Hash(0xf1), response.IsSuccessStatusCode ? "HALT" : "FAULT", null, 1, 1);
        });
        if (scenario == "pending")
            await finalizer.FinalizePendingBatchAsync(stored, inputs);
        else
        {
            var attempt = scenario == "changedProof" ? stored with { Proof = new byte[] { 0x99 } } : stored;
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                await finalizer.FinalizePendingBatchAsync(attempt, inputs));
        }
        var view = await client.GetBatchSnapshotAsync(1001, 1);
        Assert.AreEqual(expected, view.Status);
        Assert.AreEqual(expected == BatchStatus.Reverted ? null : stored, view.Commitment);
    }

    private static UInt256 Hash(byte value) => new(Enumerable.Repeat(value, 32).ToArray());

    private static async Task<byte[]> SubmitFixtureAsync(HttpClient http, UInt256 txRoot, byte[][] transactions,
        ForcedInclusionConsumptionProof[] proofs, byte postState, bool pending = false, ProofType type = ProofType.Zk)
    {
        var batch = new L2BatchCommitment
        {
            ChainId = 1001,
            BatchNumber = 1,
            FirstBlock = 1,
            LastBlock = 1,
            PreStateRoot = Hash(0x10),
            PostStateRoot = Hash(postState),
            TxRoot = txRoot,
            ReceiptRoot = Hash(0xbb),
            WithdrawalRoot = Hash(0xcc),
            L2ToL1MessageRoot = Hash(0xdd),
            L2ToL2MessageRoot = Hash(0xee),
            DACommitment = Hash(0xda),
            PublicInputHash = UInt256.Zero,
            ProofType = type,
            Proof = new byte[] { 1, 2, 3 },
        };
        var binding = ForcedQueueBinding.FromProofs(1001, proofs);
        var inputs = PublicInputs.FromCommitment(batch, UInt256.Zero, UInt256.Zero, (uint)proofs.Length, binding);
        var commitment = BatchSerializer.Encode(batch with { PublicInputHash = StateRootCalculator.HashPublicInputs(inputs) });
        using var finalize = await http.PostAsync(pending ? "pending" : "finalize", new StringContent(JsonSerializer.Serialize(
            new { transactions, commitment, count = proofs.Length }), Encoding.UTF8, "application/json"));
        Assert.IsTrue(finalize.IsSuccessStatusCode, await finalize.Content.ReadAsStringAsync());
        return commitment;
    }

    private static (byte[] Bytes, UInt256 Hash) RealTransaction(uint nonce = 7)
    {
        var transaction = new Transaction
        {
            Nonce = nonce,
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
        private Uri? _endpoint;
        internal Uri Endpoint => _endpoint ?? throw new InvalidOperationException("RPC host is not ready");

        internal RpcTestHost()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "RpcTestHost.path");
            var assembly = File.Exists(path)
                ? File.ReadAllText(path).Trim()
                : Path.Combine(AppContext.BaseDirectory, "NeoHub.Contracts.RpcTestHost.dll");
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
        }

        internal async Task<SetupResult> StartAndSetupAsync(
            byte[] transaction, SecurityLevel securityLevel = SecurityLevel.Validity)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            if (!_process.Start()) throw new InvalidOperationException("failed to start RollupHub RPC test host");
            var errors = _process.StandardError.ReadToEndAsync();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try
            {
                while (await _process.StandardOutput.ReadLineAsync(deadline.Token) is { } line)
                {
                    if (!line.StartsWith("READY ", StringComparison.Ordinal)) continue;
                    _endpoint = new Uri(line[6..]);
                    break;
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                throw new TimeoutException("RPC host did not publish a bound endpoint within 20 seconds");
            }
            if (_endpoint is null)
                throw new InvalidOperationException($"RPC host exited before startup: {await errors}");
            _ = _process.StandardOutput.ReadToEndAsync();

            using var response = await http.PostAsync(new Uri(Endpoint, "setup"), new StringContent(
                JsonSerializer.Serialize(new { transaction = Convert.ToBase64String(transaction), securityLevel }),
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
    }
}
