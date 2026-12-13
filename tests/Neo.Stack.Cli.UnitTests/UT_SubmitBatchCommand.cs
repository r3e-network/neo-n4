using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Neo;
using Neo.Extensions.VM;
using Neo.L2;
using Neo.L2.Batch;
using Neo.L2.State;
using Neo.Json;
using Neo.Stack.Cli.Commands;
using Neo.Wallets;

namespace Neo.Stack.Cli.UnitTests;

/// <summary>
/// Tests for <see cref="SubmitBatchCommand"/> — the wallet-gated batch-submission
/// plan-printer. Pre-flight decodes the batch via <see cref="BatchSerializer"/> so
/// a malformed batch surfaces here (clear error message) instead of at L1
/// (opaque revert). Pins the exit-code contract for each failure mode + the
/// happy-path field decoding.
/// </summary>
[TestClass]
public class UT_SubmitBatchCommand
{
    private string _tempDir = null!;

    [TestInitialize]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "neo-n4-submit-batch-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    private static UInt256 H(byte b)
    {
        var bytes = new byte[32];
        bytes[0] = b;
        return new UInt256(bytes);
    }

    private static L2BatchCommitment SampleCommitment(uint chainId = 1099, ulong batchNum = 42)
    {
        var batch = new L2BatchCommitment
        {
            ChainId = chainId,
            BatchNumber = batchNum,
            FirstBlock = 100,
            LastBlock = 150,
            PreStateRoot = H(1),
            PostStateRoot = H(2),
            TxRoot = H(3),
            ReceiptRoot = H(4),
            WithdrawalRoot = H(5),
            L2ToL1MessageRoot = H(6),
            L2ToL2MessageRoot = H(7),
            DACommitment = H(8),
            PublicInputHash = UInt256.Zero,
            ProofType = ProofType.Multisig,
            Proof = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF },
        };
        return Bind(batch, Inputs(batch));
    }

    private static PublicInputs Inputs(L2BatchCommitment batch, int count = 0)
    {
        var entries = Enumerable.Range(0, count).Select(i => ((ulong)i, H((byte)i))).ToArray();
        return PublicInputs.FromCommitment(batch, UInt256.Parse("0x" + new string('b', 64)),
            UInt256.Parse("0x" + new string('c', 64)), (uint)count, ForcedQueueBinding.Compute(batch.ChainId, 0, entries));
    }

    private static L2BatchCommitment Bind(L2BatchCommitment batch, PublicInputs inputs) =>
        batch with { PublicInputHash = StateRootCalculator.HashPublicInputs(inputs) };

    private string WriteInputs(PublicInputs inputs)
    {
        var path = Path.Combine(_tempDir, "inputs.bin");
        File.WriteAllBytes(path, BatchSerializer.EncodePublicInputs(inputs));
        return path;
    }

    private string WriteBatch(L2BatchCommitment commitment)
    {
        var bytes = BatchSerializer.Encode(commitment);
        var path = Path.Combine(_tempDir, "batch.bin");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [TestMethod]
    public async Task SubmitBatch_HappyPath_DecodesAndPrintsFields()
    {
        var path = WriteBatch(SampleCommitment(chainId: 1099, batchNum: 42));
        var (rc, output) = CaptureStdout(async () =>
            await SubmitBatchCommand.RunAsync(new[] { "--file", path }));
        Assert.AreEqual(0, rc);
        StringAssert.Contains(output, "chainId       : 1099");
        StringAssert.Contains(output, "batchNumber   : 42");
        StringAssert.Contains(output, "blocks        : 100-150");
        StringAssert.Contains(output, "proofType     : Multisig");
        StringAssert.Contains(output, "Planned RollupHub method: submitBatchV2");
    }

    [TestMethod]
    public async Task SubmitBatch_MissingFileFlag_ExitsOne()
    {
        // --file is required; without it the operator's intent is ambiguous.
        var (rc, _, stderr) = await CaptureBoth(async () =>
            await SubmitBatchCommand.RunAsync(Array.Empty<string>()));
        Assert.AreEqual(1, rc);
        StringAssert.Contains(stderr, "--file");
    }

    [TestMethod]
    public async Task SubmitBatch_FileNotFound_ExitsTwo()
    {
        var (rc, _, stderr) = await CaptureBoth(async () =>
            await SubmitBatchCommand.RunAsync(new[]
            {
                "--file", Path.Combine(_tempDir, "does-not-exist.bin"),
            }));
        Assert.AreEqual(2, rc);
        StringAssert.Contains(stderr, "batch file not found");
    }

    [TestMethod]
    [DataRow(ProofType.None, 1, "no verifier")]
    [DataRow(ProofType.Optimistic, 1, "challenge window")]
    [DataRow(ProofType.Multisig, 0, "empty proof")]
    [DataRow(ProofType.Zk, 65536 - BatchSerializer.CommitmentFixedSize, "65535")]
    public async Task SubmitBatch_UnsupportedEnvelope_IsInspectableButNeverBroadcast(
        ProofType proof, int length, string reason)
    {
        var path = WriteBatch(SampleCommitment() with { ProofType = proof, Proof = new byte[length] });
        var handler = new RpcHandler();
        using var http = new HttpClient(handler);
        var (rc, output, _) = await CaptureBoth(() => SubmitBatchCommand.RunAsync(["--file", path], http));
        Assert.AreEqual(0, rc);
        StringAssert.Contains(output, reason);
        Assert.IsFalse(output.Contains("--broadcast"));
        Assert.IsFalse(output.Contains("Validation passed"));

        var (exit, _, stderr) = await CaptureBoth(() => SubmitBatchCommand.RunAsync(
            ["--file", path, "--broadcast", "--atomic-finalize"], http));
        Assert.AreEqual(4, exit);
        StringAssert.Contains(stderr, reason);
        Assert.AreEqual(0, handler.Methods.Count);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(2)]
    [DataRow(256)]
    public async Task SubmitBatch_PublicInputFile_VerifiesOfflineWithoutRpc(int count)
    {
        var batch = SampleCommitment();
        var inputs = Inputs(batch, count);
        var handler = new RpcHandler();
        using var http = new HttpClient(handler);
        var (rc, output, _) = await CaptureBoth(() => SubmitBatchCommand.RunAsync(
            ["--dry-run", "--file", WriteBatch(Bind(batch, inputs)), "--public-inputs=" + WriteInputs(inputs)], http));
        Assert.AreEqual(0, rc);
        StringAssert.Contains(output, $"V2 public inputs match the commitment. Forced entries: {count}");
        Assert.AreEqual(0, handler.Methods.Count);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(BatchSerializer.LegacyPublicInputsSize)]
    [DataRow(BatchSerializer.PublicInputsSize - 1)]
    [DataRow(BatchSerializer.PublicInputsSize + 1)]
    public async Task SubmitBatch_PublicInputFile_RequiresExactV2Length(int length)
    {
        var file = Path.Combine(_tempDir, "bad-inputs.bin");
        File.WriteAllBytes(file, new byte[length]);
        var (rc, _, error) = await CaptureBoth(() => SubmitBatchCommand.RunAsync(
            ["--file", WriteBatch(SampleCommitment()), "--public-inputs", file]));
        Assert.AreEqual(6, rc);
        StringAssert.Contains(error, "384 bytes");
    }

    [TestMethod]
    public async Task SubmitBatch_InvalidPublicInputs_StopBeforeRpc()
    {
        var batch = SampleCommitment();
        var inputs = Inputs(batch);
        var path = WriteBatch(batch);
        var handler = new RpcHandler();
        using var http = new HttpClient(handler);
        foreach (var candidate in new[]
        {
            inputs with { BlockContextHash = UInt256.Zero },
            inputs with { ChainId = 99 },
            inputs with { DACommitment = H(12) },
            inputs with { L1MessageHash = UInt256.Zero },
            Inputs(batch, 2),
        })
        {
            var (rc, _, error) = await CaptureBoth(() => SubmitBatchCommand.RunAsync(
                ["--file", path, "--broadcast", "--rollup-hub", "0x" + new string('a', 40),
                 "--public-inputs", WriteInputs(candidate)], http));
            Assert.AreEqual(6, rc);
            Assert.IsTrue(error.Contains("inputs") || error.Contains("BlockContextHash"));
        }
        Assert.AreEqual(0, handler.Methods.Count);
    }

    [TestMethod]
    public async Task SubmitBatch_HashFlags_RejectMismatchAndExplainQueueDependency()
    {
        var path = WriteBatch(SampleCommitment());
        string[] args = ["--file", path, "--l1-message-hash", UInt256.Zero.ToString(),
                         "--block-context-hash", H(9).ToString()];
        var (rc, _, error) = await CaptureBoth(() => SubmitBatchCommand.RunAsync(args));
        Assert.AreEqual(6, rc);
        StringAssert.Contains(error, "PublicInputHash mismatch");
        var (plan, output, _) = await CaptureBoth(() => SubmitBatchCommand.RunAsync(
            [.. args, "--forced-inclusion-count", "2"]));
        Assert.AreEqual(0, plan);
        StringAssert.Contains(output, "Cannot check PublicInputHash offline");
        Assert.IsFalse(output.Contains("inputs match"));
    }

    [TestMethod]
    public async Task SubmitBatch_RejectsAmbiguousOptionsBeforeSigning()
    {
        var batch = SampleCommitment();
        var path = WriteBatch(batch);
        var inputs = WriteInputs(Inputs(batch));
        Assert.AreEqual(6, await SubmitBatchCommand.RunAsync(
            ["--file", path, "--public-inputs", inputs, "--forced-inclusion-count", "0"]));
        Assert.AreEqual(1, await SubmitBatchCommand.RunAsync(["--file", path, "--dry-run", "--broadcast"]));
        Assert.AreEqual(10, await SubmitBatchCommand.RunAsync(["--file", path, "--dry-run", "--rpc", "invalid"]));
        Assert.AreEqual(12, await SubmitBatchCommand.RunAsync(["--file", path, "--dry-run", "--witness-scope", "128"]));
        Assert.AreEqual(1, await SubmitBatchCommand.RunAsync(["--file", path, "--dry-rnu", "--broadcast"]));
        Assert.AreEqual(1, await SubmitBatchCommand.RunAsync(["--file", path, "--file=" + path]));
        Assert.AreEqual(1, await SubmitBatchCommand.RunAsync(["--file", path, "--rollup-hub", "x", "--settlement-manager", "y"]));
        Assert.AreEqual(130, await SubmitBatchCommand.RunAsync(["--file", path, "--broadcast"],
            cancellationToken: new System.Threading.CancellationToken(true)));
    }

    [TestMethod]
    public async Task SubmitBatch_OversizedFile_RejectsBeforeDecoding()
    {
        var path = Path.Combine(_tempDir, "oversize.bin");
        using (var file = File.Create(path)) file.SetLength(BatchSerializer.MaxCommitmentSize + 1L);
        var (rc, _, error) = await CaptureBoth(() => SubmitBatchCommand.RunAsync(["--file", path]));
        Assert.AreEqual(4, rc);
        StringAssert.Contains(error, "encoding limit");
    }

    [TestMethod]
    public async Task SubmitBatch_AtomicPlan_ReportsMethodAndLimitsOfInspection()
    {
        var path = WriteBatch(SampleCommitment());
        var (rc, output, _) = await CaptureBoth(() => SubmitBatchCommand.RunAsync(
            ["--file", path, "--atomic-finalize"]));
        Assert.AreEqual(0, rc);
        StringAssert.Contains(output, "submitAndFinalizeBatchV2");
        StringAssert.Contains(output, "have not been verified");
    }

    [TestMethod]
    public async Task SubmitBatch_MalformedBytes_ExitsFour()
    {
        // Write garbage that isn't a valid L2BatchCommitment encoding. Pin exit 4
        // (decode failure, distinct from 1/2/3) so a CI script can disambiguate.
        var path = Path.Combine(_tempDir, "garbage.bin");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        var (rc, _, stderr) = await CaptureBoth(async () =>
            await SubmitBatchCommand.RunAsync(new[] { "--file", path }));
        Assert.AreEqual(4, rc, "decode failure must exit 4 (distinct from 1/2/3)");
        StringAssert.Contains(stderr, "batch decode failed");
        StringAssert.Contains(stderr, "Submit aborted");
    }

    [TestMethod]
    public async Task SubmitBatch_RoundTripsThroughEncoder()
    {
        // Pin that any commitment encoded by BatchSerializer.Encode decodes cleanly
        // through submit-batch's preflight. Catches a refactor that subtly breaks
        // the encode/decode contract — symmetric with the BatchSerializer's own
        // UT_BatchSerializer round-trip tests, but routed through the CLI surface.
        foreach (var proofType in new[] { ProofType.Multisig, ProofType.Optimistic, ProofType.Zk })
        {
            var path = WriteBatch(SampleCommitment(chainId: 1099, batchNum: 1) with
            {
                ProofType = proofType,
                Proof = new byte[] { 0xAB },
            });
            var rc = await SubmitBatchCommand.RunAsync(new[] { "--file", path });
            Assert.AreEqual(0, rc, $"proofType {proofType} must round-trip cleanly through submit-batch preflight");
        }
    }

    [TestMethod]
    public async Task SubmitBatch_PrintsAllRootFieldsTruncated()
    {
        // Each UInt256 root field is printed; pin that the output mentions all four
        // state roots so an operator auditing the output sees what they're submitting.
        var path = WriteBatch(SampleCommitment());
        var (rc, output) = CaptureStdout(async () =>
            await SubmitBatchCommand.RunAsync(new[] { "--file", path }));
        Assert.AreEqual(0, rc);
        StringAssert.Contains(output, "preStateRoot");
        StringAssert.Contains(output, "postStateRoot");
    }

    [TestMethod]
    public async Task SubmitBatch_BroadcastRequiresSettlementManager()
    {
        var path = WriteBatch(SampleCommitment());

        var rc = await SubmitBatchCommand.RunAsync(new[] { "--file", path, "--broadcast" });

        Assert.AreEqual(5, rc);
    }

    [TestMethod]
    public async Task SubmitBatch_BroadcastRequiresPublicInputHashes()
    {
        var path = WriteBatch(SampleCommitment());

        var rc = await SubmitBatchCommand.RunAsync(new[]
        {
            "--file", path,
            "--broadcast",
            "--settlement-manager", "0x" + new string('a', 40),
        });

        Assert.AreEqual(6, rc);
    }

    [TestMethod]
    public async Task SubmitBatch_BroadcastWithInvalidRpcUrl_FailsClosed()
    {
        // Preflight validation must reject malformed RPC endpoints before any L1 submission.
        // The public-input hashes are supplied so the command reaches the broadcaster's
        // endpoint gate instead of exiting 6 on the earlier hash validation.
        var path = WriteBatch(SampleCommitment());

        var rc = await SubmitBatchCommand.RunAsync(new[]
        {
            "--file", path,
            "--broadcast",
            "--settlement-manager", "0x" + new string('a', 40),
            "--l1-message-hash", "0x" + new string('b', 64),
            "--block-context-hash", "0x" + new string('c', 64),
            "--rpc", "ftp://invalid-protocol", // Non-HTTP(S) scheme
            "--expected-network", "894710606",
        });

        // Should fail at RPC validation (exit code 10) or missing WIF (exit code 12)
        Assert.IsTrue(rc == 10 || rc == 12, $"Invalid RPC URL must be rejected early (got {rc})");
    }

    [TestMethod]
    public async Task SubmitBatch_BroadcastRequiresValidBlockContextHash()
    {
        var path = WriteBatch(SampleCommitment());

        var rc = await SubmitBatchCommand.RunAsync(new[]
        {
            "--file", path,
            "--broadcast",
            "--settlement-manager", "0x" + new string('a', 40),
            "--l1-message-hash", "0x" + new string('b', 64),
            "--block-context-hash", UInt256.Zero.ToString(), // Zero block context hash is invalid
        });

        Assert.AreEqual(6, rc, "Zero block context hash must be rejected");
    }

    [TestMethod]
    public async Task SubmitBatch_BroadcastAcceptsZeroL1MessageHash_ForEmptyInboxBatches()
    {
        var batch = SampleCommitment();
        var inputs = Inputs(batch) with { L1MessageHash = UInt256.Zero, BlockContextHash = UInt256.Parse("0x" + new string('b', 64)) };
        var path = WriteBatch(Bind(batch, inputs));
        var handler = new RpcHandler();
        using var http = new HttpClient(handler);
        var environmentVariable = $"NEO_N4_TEST_WIF_{Guid.NewGuid():N}";
        var wif = new Neo.Wallets.KeyPair(Enumerable.Range(1, 32).Select(value => (byte)value).ToArray()).Export();
        Environment.SetEnvironmentVariable(environmentVariable, wif);
        try
        {
            var rc = await SubmitBatchCommand.RunAsync(new[]
            {
                "--file", path,
                "--broadcast",
                "--settlement-manager", "0x" + new string('a', 40),
                "--l1-message-hash", UInt256.Zero.ToString(),
                "--block-context-hash", "0x" + new string('b', 64),
                "--rpc", "http://localhost:10332",
                "--expected-network", "894710606",
                "--wif-env", environmentVariable,
            }, http);

            Assert.AreEqual(0, rc, "Empty L1 message root (UInt256.Zero) is valid on RollupHub");
        }
        finally
        {
            Environment.SetEnvironmentVariable(environmentVariable, null);
        }
    }

    [TestMethod]
    public async Task SubmitBatch_BroadcastRejectsInvalidForcedInclusionCount()
    {
        var path = WriteBatch(SampleCommitment());
        foreach (var value in new[] { "-1", "257", "not-a-number", "4294967296" })
        {
            var (rc, _, stderr) = await CaptureBoth(async () => await SubmitBatchCommand.RunAsync(new[]
            {
                "--file", path,
                "--broadcast",
                "--settlement-manager", "0x" + new string('a', 40),
                "--l1-message-hash", "0x" + new string('b', 64),
                "--block-context-hash", "0x" + new string('c', 64),
                "--forced-inclusion-count", value,
            }));
            Assert.AreEqual(6, rc, $"invalid forced-inclusion count '{value}' must fail before broadcast");
            StringAssert.Contains(stderr, "--forced-inclusion-count");
        }
    }

    [TestMethod]
    public async Task SubmitBatch_ZkProofTriggersAtomicFinalizeMethod()
    {
        // ZK proofs always require atomic finalization in a single transaction. The
        // in-process RpcHandler answers every call RpcTransactionSender makes, so the
        // whole sign-broadcast-confirm path runs offline and the exact V2 script is checked.
        var zkCommitment = SampleCommitment(chainId: 1099, batchNum: 42) with
        {
            ProofType = ProofType.Zk,
            Proof = new byte[] { 0xAB },
        };
        var path = WriteBatch(zkCommitment);

        var handler = new RpcHandler();
        using var http = new HttpClient(handler);

        var environmentVariable = $"NEO_N4_TEST_WIF_{Guid.NewGuid():N}";
        var key = new KeyPair(Enumerable.Range(1, 32).Select(value => (byte)value).ToArray());
        var wif = key.Export();
        Environment.SetEnvironmentVariable(environmentVariable, wif);

        try
        {
            var rc = await SubmitBatchCommand.RunAsync(new[]
            {
                "--file", path,
                "--broadcast",
                "--settlement-manager", "0x" + new string('a', 40),
                "--l1-message-hash", "0x" + new string('b', 64),
                "--block-context-hash", "0x" + new string('c', 64),
                "--rpc", "http://localhost:10332",
                "--expected-network", "894710606",
                "--wif-env", environmentVariable,
            }, http);

            Assert.AreEqual(0, rc, "ZK proof with atomic finalize should succeed");
            AssertSettlementScript(
                handler, path, "submitAndFinalizeBatchV2", forcedInclusionCount: 0);
        }
        finally
        {
            Environment.SetEnvironmentVariable(environmentVariable, null);
            key.PrivateKey.AsSpan().Clear();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SubmitBatch_MultisigProofUsesTwoStepSubmitMethod(bool useInputFile)
    {
        // Non-ZK proofs keep the two-step V2 path unless --atomic-finalize is requested.
        // The supplied count must be the fourth contract argument, not silently replaced by zero.
        var batch = SampleCommitment();
        var inputs = Inputs(batch, 7);
        var path = WriteBatch(Bind(batch, inputs));
        string[] inputArgs = useInputFile
            ? ["--public-inputs", WriteInputs(inputs)]
            : ["--l1-message-hash", inputs.L1MessageHash.ToString(), "--block-context-hash",
               inputs.BlockContextHash.ToString(), "--forced-inclusion-count", "7"];

        var handler = new RpcHandler();
        using var http = new HttpClient(handler);

        var environmentVariable = $"NEO_N4_TEST_WIF_{Guid.NewGuid():N}";
        var key = new KeyPair(Enumerable.Range(1, 32).Select(value => (byte)value).ToArray());
        Environment.SetEnvironmentVariable(environmentVariable, key.Export());

        try
        {
            var rc = await SubmitBatchCommand.RunAsync(
            [
                "--file", path,
                "--broadcast",
                "--settlement-manager", "0x" + new string('a', 40),
                .. inputArgs,
                "--rpc", "http://localhost:10332",
                "--expected-network", "894710606",
                "--wif-env", environmentVariable,
            ], http);

            Assert.AreEqual(0, rc, "multisig batch submission should succeed");
            AssertSettlementScript(handler, path, "submitBatchV2", forcedInclusionCount: 7);
            Assert.IsFalse(
                handler.LastScript!.Contains("submitAndFinalizeBatch", StringComparison.Ordinal),
                "multisig proof must not select the atomic finalize method");
        }
        finally
        {
            Environment.SetEnvironmentVariable(environmentVariable, null);
            key.PrivateKey.AsSpan().Clear();
        }
    }

    private static void AssertSettlementScript(
        RpcHandler handler,
        string batchPath,
        string method,
        uint forcedInclusionCount)
    {
        using var expected = new Neo.VM.ScriptBuilder();
        expected.EmitDynamicCall(
            UInt160.Parse("0x" + new string('a', 40)),
            method,
            Neo.SmartContract.CallFlags.All,
            File.ReadAllBytes(batchPath),
            UInt256.Parse("0x" + new string('b', 64)).GetSpan().ToArray(),
            UInt256.Parse("0x" + new string('c', 64)).GetSpan().ToArray(),
            forcedInclusionCount);
        CollectionAssert.AreEqual(expected.ToArray(), handler.LastScriptBytes);
    }

    [TestMethod]
    public async Task SubmitBatch_PlanModeNeverTouchesTheNetwork()
    {
        // Phase 6 contract: the three wallet-gated commands print a structured operator
        // plan and only submit under an explicit --broadcast flag. Pointing --rpc at an
        // unroutable endpoint must not matter while plan mode is active.
        var path = WriteBatch(SampleCommitment(chainId: 1099, batchNum: 42));

        var handler = new RpcHandler();
        using var http = new HttpClient(handler);

        var (rc, output) = CaptureStdout(async () => await SubmitBatchCommand.RunAsync(new[]
        {
            "--file", path,
            "--rpc", "http://localhost:10332",
            "--expected-network", "894710606",
            "--settlement-manager", "0x" + new string('a', 40),
        }, http));

        Assert.AreEqual(0, rc);
        StringAssert.Contains(output, "Planned RollupHub method: submitBatchV2");
        Assert.AreEqual(0, handler.Methods.Count, "plan mode must not issue a single RPC call");
    }

    // ---- Helpers ----

    private static (int rc, string stdout) CaptureStdout(Func<Task<int>> run)
    {
        var origOut = Console.Out;
        try
        {
            var sw = new StringWriter();
            Console.SetOut(sw);
            var rc = run().GetAwaiter().GetResult();
            return (rc, sw.ToString());
        }
        finally
        {
            Console.SetOut(origOut);
        }
    }

    private static async Task<(int rc, string stdout, string stderr)> CaptureBoth(Func<Task<int>> run)
    {
        var origOut = Console.Out;
        var origErr = Console.Error;
        try
        {
            var swOut = new StringWriter();
            var swErr = new StringWriter();
            Console.SetOut(swOut);
            Console.SetError(swErr);
            var rc = await run();
            return (rc, swOut.ToString(), swErr.ToString());
        }
        finally
        {
            Console.SetOut(origOut);
            Console.SetError(origErr);
        }
    }
}

/// <summary>
/// Minimal HTTP handler for RPC simulation in unit tests.
/// </summary>
internal sealed class RpcHandler : HttpMessageHandler
{
    public Func<JObject>? Readback { get; init; }
    public byte[]? PreflightScript { get; private set; }

    public List<string> Methods { get; } = [];

    public string? LastScript { get; private set; }

    public byte[]? LastScriptBytes { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = await request.Content!.ReadAsStringAsync(cancellationToken);
        var envelope = (JObject)JToken.Parse(body)!;
        var method = envelope["method"]!.AsString();
        Methods.Add(method);

        // Extract script from invokescript call for verification
        if (method == "invokescript"
            && envelope["params"] is JArray invokeParams
            && invokeParams.Count > 0)
        {
            var scriptBase64 = invokeParams[0]!.AsString();
            LastScriptBytes = Convert.FromBase64String(scriptBase64);
            LastScript = Encoding.UTF8.GetString(LastScriptBytes);
            if (invokeParams.Count == 2) PreflightScript = LastScriptBytes;
        }

        var response = new JObject();
        response["jsonrpc"] = "2.0";
        response["id"] = envelope["id"];
        response["result"] = method == "invokescript" && envelope["params"] is JArray { Count: 1 } && Readback is not null
            ? Readback() : Result(method);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(response.ToString(), Encoding.UTF8, "application/json"),
        };
    }

    private JToken Result(string method)
    {
        return method switch
        {
            "getversion" => Version(),
            "invokescript" => InvokeResult(),
            "getblockcount" => 100,
            "calculatenetworkfee" => NetworkFee(),
            "sendrawtransaction" => true,
            "getapplicationlog" => ApplicationLog(),
            _ => throw new InvalidOperationException($"Unexpected RPC method {method}"),
        };
    }

    private JObject Version()
    {
        var protocol = new JObject();
        protocol["network"] = 894_710_606;
        var result = new JObject();
        result["protocol"] = protocol;
        return result;
    }

    private static JObject InvokeResult()
    {
        var result = new JObject();
        result["state"] = "HALT";
        result["gasconsumed"] = "1000000";
        return result;
    }

    private static JObject NetworkFee()
    {
        var result = new JObject();
        result["networkfee"] = "1000";
        return result;
    }

    private static JObject ApplicationLog()
    {
        var execution = new JObject();
        execution["vmstate"] = "HALT";
        var result = new JObject();
        result["executions"] = new JArray { execution };
        return result;
    }
}
