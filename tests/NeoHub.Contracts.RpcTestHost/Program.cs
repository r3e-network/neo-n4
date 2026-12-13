using System.Buffers.Binary;
using System.Net;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using Neo;
using Neo.Extensions;
using Neo.Json;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Testing;

// This process intentionally uses the N3 testing package only. The parent integration
// process uses the N4 core fork; no Neo assembly is shared between the two processes.
var engine = new TestEngine(true) { Fee = 100_000_000_000L };
var sender = engine.Sender;
var verifier = UInt160.Parse("0x" + new string('5', 40));
engine.FromHash<TestVerifier>(verifier, mock =>
    mock.Setup(v => v.VerifyProof(It.IsAny<byte[]>())).Returns(true), checkExistence: false);
using var hub = engine.Deploy<NeoHubRollupHub>(
    NeoHubRollupHub.Nef, NeoHubRollupHub.Manifest,
    new object[] { sender, verifier });

var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
await using var app = builder.Build();
// Execute one request at a time against the fixture's stateful TestEngine.
using var gate = new SemaphoreSlim(1);
app.Run(async context =>
{
    await gate.WaitAsync(context.RequestAborted);
    try
    {
        using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        if (context.Request.Method == "POST" && context.Request.Path == "/setup")
        {
            using var setup = JsonDocument.Parse(body);
            var request = setup.RootElement;
            var transaction = Convert.FromBase64String(request.GetProperty("transaction").GetString()!);
            var config = new byte[91];
            BinaryPrimitives.WriteUInt32LittleEndian(config, 1001);
            for (var index = 4; index < 84; index++) config[index] = 1;
            config[84] = request.GetProperty("securityLevel").GetByte();
            config[86] = 1;
            config[87] = 1;
            config[88] = 1;
            config[90] = 1;
            hub.RegisterChain(1001, config, new UInt256(Enumerable.Repeat((byte)0x10, 32).ToArray()));
            var parsed = transaction.AsSerializable<Transaction>();
            var forcedNonce = hub.EnqueueForcedTransaction(1001, transaction, parsed.Hash);
            await WriteJson(context.Response, new
            {
                hash = hub.Hash.ToString(),
                nonce = forcedNonce!.Value.ToString(),
                entryLength = hub.GetForcedInclusion(1001, 0)!.Length,
                sender = sender.ToString(),
                txHash = parsed.Hash.ToString(),
            });
            return;
        }
        if (context.Request.Method == "POST" && (context.Request.Path == "/finalize" || context.Request.Path == "/pending"))
        {
            using var document = JsonDocument.Parse(body);
            var request = document.RootElement;
            foreach (var extra in request.GetProperty("transactions").EnumerateArray())
            {
                var bytes = extra.GetBytesFromBase64();
                hub.EnqueueForcedTransaction(1001, bytes, bytes.AsSerializable<Transaction>().Hash);
            }
            var commitment = request.GetProperty("commitment").GetBytesFromBase64();
            var count = request.GetProperty("count").GetInt32();
            if (context.Request.Path == "/pending")
                hub.SubmitBatchV2(commitment, new byte[32], new byte[32], count);
            else
                hub.SubmitAndFinalizeBatchV2(commitment, new byte[32], new byte[32], count);
            await WriteText(context.Response, "ok");
            return;
        }
        if (context.Request.Method == "POST" && context.Request.Path == "/revert")
        {
            hub.RevertBatch(1001, 1);
            await WriteText(context.Response, "ok");
            return;
        }
        if (context.Request.Method == "POST" && context.Request.Path == "/execute")
        {
            engine.Execute(Convert.FromBase64String(body));
            await WriteText(context.Response, "ok");
            return;
        }
        var envelope = (JObject)JToken.Parse(body)!;
        if (envelope["method"]!.AsString() == "invokescript")
        {
            var read = Convert.FromBase64String(envelope["params"]![0]!.AsString());
            var snapshot = engine.Execute(read);
            var response = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = envelope["id"],
                ["result"] = new JObject { ["state"] = "HALT", ["stack"] = new JArray { snapshot.ToJson() } },
            };
            await WriteText(context.Response, response.ToString(), "application/json");
            return;
        }
        if (envelope["method"]!.AsString() != "invokefunction") throw new InvalidOperationException("expected invokescript or invokefunction");
        var parameters = (JArray)envelope["params"]!;
        if (parameters[0]!.AsString() != hub.Hash.ToString()) throw new InvalidOperationException("wrong contract hash");
        var method = parameters[1]!.AsString();
        var arguments = (JArray)parameters[2]!;
        var chainId = uint.Parse(arguments[0]!["value"]!.AsString());
        if (method is not ("getNextForcedNonce" or "getForcedInclusion" or "isConsumed"))
            throw new InvalidOperationException($"unexpected read: {method}");
        using var script = new Neo.VM.ScriptBuilder();
        if (method != "getNextForcedNonce")
            script.EmitPush(new BigInteger(ulong.Parse(arguments[1]!["value"]!.AsString())));
        script.EmitPush(new BigInteger(chainId));
        script.EmitPush(method == "getNextForcedNonce" ? 1 : 2);
        script.Emit(Neo.VM.OpCode.PACK);
        script.EmitPush(engine.CallFlags);
        script.EmitPush(method);
        script.EmitPush(hub.Hash);
        script.EmitSysCall(Neo.SmartContract.ApplicationEngine.System_Contract_Call);
        var item = engine.Execute(script.ToArray());
        var payload = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = envelope["id"],
            ["result"] = new JObject { ["state"] = "HALT", ["stack"] = new JArray { item.ToJson() } },
        };
        await WriteText(context.Response, payload.ToString(), "application/json");
    }
    catch (Exception exception)
    {
        context.Response.StatusCode = 400;
        await WriteText(context.Response, exception.ToString());
    }
    finally
    {
        gate.Release();
    }
});
await app.StartAsync();
Console.WriteLine($"READY {app.Urls.Single()}");
await app.WaitForShutdownAsync();

static Task WriteText(HttpResponse response, string text, string contentType = "text/plain")
{
    response.ContentType = contentType;
    return response.WriteAsync(text);
}

static Task WriteJson(HttpResponse response, object value)
{
    return WriteText(response, JsonSerializer.Serialize(value), "application/json");
}

/// <summary>Accept the fixture proof so tests can isolate RollupHub state transitions.</summary>
/// <remarks>See doc.md §8.3 and §15.4.</remarks>
public abstract class TestVerifier(SmartContractInitialize initialize) : SmartContract(initialize)
{
    [System.ComponentModel.DisplayName("verifyProof")]
    public abstract bool VerifyProof(byte[]? commitmentBytes);
}
