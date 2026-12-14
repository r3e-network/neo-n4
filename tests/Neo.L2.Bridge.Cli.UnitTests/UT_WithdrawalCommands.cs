using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Numerics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Neo.Json;
using Neo.L2.State;
using Neo.Plugins.L2Rpc;

namespace Neo.L2.Bridge.Cli.UnitTests;

[TestClass]
[DoNotParallelize]
public class UT_WithdrawalCommands
{
    private const uint Chain = 1099;
    private const ulong Batch = 9_007_199_254_740_993;
    private const string Endpoint = "http://node.example:30332";
    private static UInt160 Address(char c) => UInt160.Parse("0x" + new string(c, 40));
    private static readonly UInt160 Bridge = Address('a');
    private static readonly WithdrawalRequest Request = new()
    {
        ChainId = Chain,
        EmittingContract = Address('b'),
        L2Sender = Address('c'),
        L2Asset = Address('d'),
        L1Asset = Address('e'),
        L1Recipient = Address('f'),
        Amount = 50000000,
        Nonce = 42,
    };
    private static readonly UInt256 Leaf = MessageHasher.HashWithdrawal(Request);
    private static readonly MerkleTree Tree = new([UInt256.Zero, Leaf, UInt256.Parse("0x" + new string('1', 64))]);
    private static readonly string[] Withdraw =
    [
        "--bridge", Bridge.ToString(), "--chain-id", Chain.ToString(), "--batch", Batch.ToString(),
        "--emitting-contract", Request.EmittingContract.ToString(), "--l2-sender", Request.L2Sender.ToString(),
        "--l2-asset", Request.L2Asset.ToString(), "--withdrawal-nonce", Request.Nonce.ToString(),
        "--asset", Request.L1Asset.ToString(), "--recipient", Request.L1Recipient.ToString(),
        "--amount", Request.Amount.ToString(), "--proof-endpoint", Endpoint,
    ];
    private static readonly string[] Audit = ["--chain-id", Chain.ToString(), "--endpoint", Endpoint, "--leaf", Leaf.ToString()];
    private static readonly string[] Query = ["--chain-id", Chain.ToString(), "--endpoint", Endpoint, "--source-chain", "0", "--nonce", "1"];

    private sealed class Node : HttpMessageHandler
    {
        private readonly InMemoryL2RpcStore _store = new(Chain, SecurityLevel.Optimistic);
        private readonly L2RpcMethods _methods;
        public readonly List<string> Calls = new();
        public byte[]? Simulated { get; private set; }
        public Action<string, JObject>? ChangeResponse { get; init; }

        public Node(BatchStatus status = BatchStatus.Finalized, UInt256? root = null,
            bool missingBatch = false, bool missingProof = false, byte[]? proof = null)
        {
            _methods = new L2RpcMethods(_store);
            if (!missingBatch)
                _store.AddBatch(new L2BatchCommitment
                {
                    ChainId = Chain,
                    BatchNumber = Batch,
                    FirstBlock = 1,
                    LastBlock = 2,
                    PreStateRoot = UInt256.Zero,
                    PostStateRoot = Leaf,
                    TxRoot = UInt256.Zero,
                    ReceiptRoot = UInt256.Zero,
                    WithdrawalRoot = root ?? Tree.Root,
                    L2ToL1MessageRoot = UInt256.Zero,
                    L2ToL2MessageRoot = UInt256.Zero,
                    DACommitment = UInt256.Zero,
                    PublicInputHash = UInt256.Zero,
                    ProofType = ProofType.Multisig,
                    Proof = new byte[] { 1 },
                }, status);
            if (!missingProof)
                _store.RecordWithdrawalProof(Leaf, proof ?? MerkleProofSerializer.Encode(Tree.GetProof(1)));
            _store.RecordDeposit(new DepositStatus(0, 1, true, Batch));
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = (JObject)JToken.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            var method = body["method"]!.AsString();
            Calls.Add(method);
            var parameters = (JArray)body["params"]!;
            var result = method switch
            {
                "getversion" => new JObject { ["protocol"] = new JObject { ["network"] = 12345 } },
                "invokescript" => Simulate(parameters),
                "getl2batchstatus" => _methods.GetL2BatchStatus(parameters),
                "getl2batch" => _methods.GetL2Batch(parameters),
                "getl2withdrawalproof" => _methods.GetL2WithdrawalProof(parameters),
                "getsecuritylevel" => _methods.GetSecurityLevel(parameters),
                "getl1depositstatus" => _methods.GetL1DepositStatus(parameters),
                _ => throw new InvalidOperationException(method),
            };
            if (result is JObject obj) ChangeResponse?.Invoke(method, obj);
            var reply = new JObject { ["jsonrpc"] = "2.0", ["id"] = body["id"], ["result"] = result };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(reply.ToString(), Encoding.UTF8, "application/json"),
            };
        }

        private JObject Simulate(JArray parameters)
        {
            Assert.AreEqual(1, parameters.Count);
            Simulated = Convert.FromBase64String(parameters[0]!.AsString());
            return new JObject { ["script"] = parameters[0], ["state"] = "HALT", ["exception"] = null };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _store.Dispose();
            base.Dispose(disposing);
        }
    }

    private static async Task<string> Run(Node node, string command, string[] args, int expected)
    {
        var stdout = Console.Out;
        var stderr = Console.Error;
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var http = new HttpClient(node, disposeHandler: false);
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            var exit = command switch
            {
                "withdraw" => await WithdrawCommand.RunAsync(args, http),
                "audit" => await AuditWithdrawalCommand.RunAsync(args, http),
                "query" => await QueryDepositCommand.RunAsync(args, http),
                _ => throw new InvalidOperationException(command),
            };
            Assert.AreEqual(expected, exit, error.ToString() + output);
            if (expected != 0)
            {
                Assert.AreEqual(string.Empty, output.ToString());
                Assert.IsFalse(string.IsNullOrWhiteSpace(error.ToString()));
            }
            return output.ToString() + error;
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }

    [TestMethod]
    [DataRow("deposit", "--mapping", "--proof-endpoint")]
    [DataRow("withdraw", "--l1-expected-network", "--mapping")]
    [DataRow("query-deposit", "--source-chain", "--batch")]
    [DataRow("audit-withdrawal", "--withdrawal-root", "--proof-endpoint")]
    public async Task CommandHelp_ListsOnlyRelevantOptions(string command, string expected, string unexpected)
    {
        var stdout = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            Assert.AreEqual(0, await Program.Main([command, "--help"]));
            var text = output.ToString();
            StringAssert.Contains(text, expected);
            Assert.IsFalse(text.Contains(unexpected, StringComparison.Ordinal));
            output.GetStringBuilder().Clear();
            Assert.AreEqual(0, await Program.Main(["help", command]));
            Assert.AreEqual(text, output.ToString());
        }
        finally
        {
            Console.SetOut(stdout);
        }
    }

    [TestMethod]
    public async Task Withdraw_VerifiesSingleLeafBatchWithoutSiblings()
    {
        var proof = new MerkleTree([Leaf]).GetProof(0);
        using var node = new Node(root: Leaf, proof: MerkleProofSerializer.Encode(proof));
        var result = await Run(node, "withdraw", [.. Withdraw, "--leaf-index=0"], 0);
        StringAssert.Contains(result, "Merkle depth = 0");
        await Run(node, "withdraw", [.. Withdraw, "--leaf-index=1"], 2);
    }

    [TestMethod]
    public async Task Withdraw_VerifiesFinalizedBatchAndDerivesIndexWithoutChangingScript()
    {
        using var node = new Node();
        var result = await Run(node, "withdraw", Withdraw, 0);
        CollectionAssert.AreEqual(new[] { "getl2batchstatus", "getl2batch", "getl2withdrawalproof" }, node.Calls);
        var expected = InvocationBuilder.BuildFinalizeWithdrawalWithProof(Bridge, Chain, Batch, Leaf,
            Tree.GetProof(1).Siblings, 1, Request.EmittingContract, Request.L2Sender, Request.L2Asset, Request.Nonce,
            Request.L1Asset, Request.L1Recipient, Request.Amount);
        StringAssert.EndsWith(result, Environment.NewLine + Convert.ToHexStringLower(expected) + Environment.NewLine);
        StringAssert.Contains(result, Tree.Root.ToString());
        var pinned = await Run(node, "withdraw", [.. Withdraw, "--leaf", Leaf.ToString(), "--leaf-index=1",
            "--withdrawal-root", Tree.Root.ToString()], 0);
        StringAssert.EndsWith(pinned, Environment.NewLine + Convert.ToHexStringLower(expected) + Environment.NewLine);
        StringAssert.Contains(pinned, "matches --withdrawal-root");
    }

    [TestMethod]
    [DataRow(BatchStatus.Unknown)]
    [DataRow(BatchStatus.Pending)]
    [DataRow(BatchStatus.Challengeable)]
    [DataRow(BatchStatus.Reverted)]
    public async Task Withdraw_RequiresFinalizedStatusBeforeFetchingProof(BatchStatus status)
    {
        using var node = new Node(status);
        StringAssert.Contains(await Run(node, "withdraw", Withdraw, 2), status.ToString());
        CollectionAssert.AreEqual(new[] { "getl2batchstatus" }, node.Calls);
    }

    [TestMethod]
    public async Task Withdraw_RejectsMissingBatchOrProofAndZeroOrMismatchedRoot()
    {
        using var missing = new Node(missingBatch: true, proof: [0]);
        await Run(missing, "withdraw", Withdraw, 2);
        using var empty = new Node(root: UInt256.Zero);
        await Run(empty, "withdraw", Withdraw, 2);
        using var wrong = new Node(root: Leaf);
        await Run(wrong, "withdraw", Withdraw, 2);
        using var noProof = new Node(missingProof: true);
        await Run(noProof, "withdraw", Withdraw, 2);
        using var correct = new Node();
        await Run(correct, "withdraw", [.. Withdraw, "--withdrawal-root", Leaf.ToString()], 2);
        Assert.AreEqual(2, correct.Calls.Count);
        await Run(correct, "withdraw", [.. Withdraw, "--leaf-index", "0"], 2);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(36)]
    [DataRow(44)]
    [DataRow(48)]
    public async Task WithdrawalCommands_RejectChangedProofBytes(int offset)
    {
        var proof = MerkleProofSerializer.Encode(Tree.GetProof(1));
        proof[offset] ^= 1;
        using var node = new Node(proof: proof);
        await Run(node, "withdraw", Withdraw, 2);
        await Run(node, "audit", [.. Audit, "--batch", Batch.ToString()], 2);
    }

    [TestMethod]
    [DataRow("getl2batchstatus", "chainId")]
    [DataRow("getl2batchstatus", "batchNumber")]
    [DataRow("getl2batchstatus", "statusName")]
    [DataRow("getl2batch", "chainId")]
    [DataRow("getl2batch", "batchNumber")]
    [DataRow("getl2batch", "encoded")]
    public async Task Withdraw_RejectsInconsistentRpcEnvelope(string method, string field)
    {
        using var node = new Node
        {
            ChangeResponse = (m, obj) =>
            {
                if (m != method) return;
                if (field == "chainId") obj[field] = Chain + 1;
                else if (field == "statusName") obj[field] = nameof(BatchStatus.Pending);
                else obj[field] = field == "encoded" ? "0x01" : "9";
            },
        };
        await Run(node, "withdraw", Withdraw, 3);
    }

    [TestMethod]
    public async Task Audit_SeparatesStructureInclusionAndFinality()
    {
        using var node = new Node(BatchStatus.Challengeable);
        StringAssert.Contains(await Run(node, "audit", Audit, 0), "structure only");
        StringAssert.Contains(await Run(node, "audit", [.. Audit, "--withdrawal-root", Tree.Root.ToString()], 0), "inclusion verified");
        await Run(node, "audit", [.. Audit, "--withdrawal-root", Leaf.ToString()], 2);
        var pending = await Run(node, "audit", [.. Audit, "--batch", Batch.ToString()], 0);
        StringAssert.Contains(pending, "Challengeable");
        StringAssert.Contains(pending, "Finality has not been established");
        Assert.IsFalse(pending.Contains("submit", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task UnscopedRpcResults_RequireMatchingDestinationChain()
    {
        using var wrong = new Node { ChangeResponse = (_, obj) => obj["chainId"] = Chain + 1 };
        await Run(wrong, "query", Query, 3);
        await Run(wrong, "audit", Audit, 3);
        CollectionAssert.AreEqual(new[] { "getsecuritylevel", "getsecuritylevel" }, wrong.Calls);
        using var node = new Node();
        StringAssert.Contains(await Run(node, "query", Query, 0), $"targetChain={Chain}");
        CollectionAssert.AreEqual(new[] { "getsecuritylevel", "getl1depositstatus" }, node.Calls);
    }

    private static readonly string[] SimulateOptions = ["--l1-rpc", "http://l1.example:10332", "--l1-expected-network", "12345"];

    [TestMethod]
    public async Task Withdraw_SimulatesThePrintedScriptWithoutSendingATransaction()
    {
        using var node = new Node();
        var result = await Run(node, "withdraw", [.. Withdraw, .. SimulateOptions], 0);
        CollectionAssert.AreEqual(new[] { "getl2batchstatus", "getl2batch", "getl2withdrawalproof", "getversion", "invokescript" }, node.Calls);
        Assert.IsNotNull(node.Simulated);
        StringAssert.Contains(result, Convert.ToHexStringLower(node.Simulated));
        StringAssert.Contains(result, "network 12345");
    }

    [TestMethod]
    [DataRow("network")]
    [DataRow("fault")]
    [DataRow("echo")]
    [DataRow("exception")]
    public async Task Withdraw_FailedSimulationNeverPrintsScript(string failure)
    {
        using var node = new Node
        {
            ChangeResponse = (method, obj) =>
            {
                if (method == "getversion" && failure == "network")
                    ((JObject)obj["protocol"]!)["network"] = 98765;
                if (method != "invokescript") return;
                if (failure == "fault") obj["state"] = "FAULT";
                if (failure == "echo") obj["script"] = "QA==";
                if (failure is "fault" or "exception") obj["exception"] = "withdrawal already consumed";
            },
        };
        var message = await Run(node, "withdraw", [.. Withdraw, .. SimulateOptions], 3);
        StringAssert.Contains(message, "L1 simulation failed");
        if (failure == "network") Assert.IsNull(node.Simulated);
        if (failure == "fault") StringAssert.Contains(message, "withdrawal already consumed");
    }

    [TestMethod]
    public async Task InvalidOptionsAndPreimages_FailBeforeRpc()
    {
        using var node = new Node();
        foreach (var (name, value) in new[]
        {
            ("--batch", "0"), ("--chain-id", "0"), ("--l2-sender", UInt160.Zero.ToString()),
            ("--amount", "0"), ("--amount", (BigInteger.One << 255).ToString()),
            ("--recipient", UInt160.Zero.ToString()), ("--proof-endpoint", "file:///local"),
        })
        {
            var args = (string[])Withdraw.Clone();
            args[Array.IndexOf(args, name) + 1] = value;
            await Run(node, "withdraw", args, 1);
        }
        await Run(node, "withdraw", [.. Withdraw, "--l1-rpc", Endpoint], 1);
        await Run(node, "withdraw", [.. Withdraw, "--l1-expected-network", "12345"], 1);
        await Run(node, "withdraw", [.. Withdraw, "--amount=1"], 1);
        await Run(node, "withdraw", [.. Withdraw, "--leaf", UInt256.Zero.ToString()], 1);
        await Run(node, "withdraw", [.. Withdraw, "--leaf-index=2147483648"], 1);
        await Run(node, "audit", [.. Audit, "--batch"], 1);
        await Run(node, "audit", [.. Audit, "--withdrawal-root", UInt256.Zero.ToString()], 1);
        await Run(node, "query", [.. Query, "--nonc", "0"], 1);
        Assert.AreEqual(0, node.Calls.Count);
    }
}
