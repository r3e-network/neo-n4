using System.Buffers.Binary;
using System.Net;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Neo;
using Neo.Extensions;
using Neo.Json;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract.Testing;

// This process intentionally uses the N3 testing package only. The parent integration
// process uses the N4 core fork; no Neo assembly is shared between the two processes.
var port = int.Parse(args.Single());
using var listener = new HttpListener();
listener.Prefixes.Add($"http://127.0.0.1:{port}/");
listener.Start();
var engine = new TestEngine(true) { Fee = 100_000_000_000L };
var sender = engine.Sender;
using var hub = engine.Deploy<NeoHubRollupHub>(
    NeoHubRollupHub.Nef, NeoHubRollupHub.Manifest,
    new object[] { sender, UInt160.Parse("0x" + new string('5', 40)) });

while (listener.IsListening)
{
    var context = await listener.GetContextAsync();
    try
    {
        var body = await new StreamReader(context.Request.InputStream, Encoding.UTF8).ReadToEndAsync();
        if (context.Request.HttpMethod == "GET" && context.Request.Url!.AbsolutePath == "/health")
        {
            await WriteText(context.Response, "ok");
            continue;
        }
        if (context.Request.HttpMethod == "POST" && context.Request.Url!.AbsolutePath == "/setup")
        {
            var request = JsonDocument.Parse(body).RootElement;
            var transaction = Convert.FromBase64String(request.GetProperty("transaction").GetString()!);
            var config = new byte[91];
            BinaryPrimitives.WriteUInt32LittleEndian(config, 1001);
            for (var index = 4; index < 84; index++) config[index] = 1;
            config[84] = 3;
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
            continue;
        }
        var envelope = (JObject)JToken.Parse(body)!;
        if (envelope["method"]!.AsString() != "invokefunction") throw new InvalidOperationException("only invokefunction is supported");
        var parameters = (JArray)envelope["params"]!;
        if (parameters[0]!.AsString() != hub.Hash.ToString()) throw new InvalidOperationException("wrong contract hash");
        var method = parameters[1]!.AsString();
        var arguments = (JArray)parameters[2]!;
        var chainId = uint.Parse(arguments[0]!["value"]!.AsString());
        var nonce = ulong.Parse(arguments[1]!["value"]!.AsString());
        using var script = new Neo.VM.ScriptBuilder();
        script.EmitPush(new BigInteger(nonce));
        script.EmitPush(new BigInteger(chainId));
        script.EmitPush(2);
        script.Emit(Neo.VM.OpCode.PACK);
        script.EmitPush(engine.CallFlags);
        script.EmitPush(method);
        script.EmitPush(hub.Hash);
        script.EmitSysCall(Neo.SmartContract.ApplicationEngine.System_Contract_Call);
        var item = engine.Execute(script.ToArray());
        JObject stackItem = method switch
        {
            "getForcedInclusion" => new()
            {
                ["type"] = "ByteString",
                ["value"] = Convert.ToBase64String(item.GetSpan().ToArray()),
            },
            "isConsumed" => new() { ["type"] = "Boolean", ["value"] = item.GetBoolean() },
            _ => throw new InvalidOperationException($"unexpected read: {method}"),
        };
        await WriteJson(context.Response, new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = (long)((JNumber)envelope["id"]!).AsNumber(),
            ["result"] = new Dictionary<string, object>
            {
                ["state"] = "HALT",
                ["stack"] = new object[] { new Dictionary<string, object?>
                {
                    ["type"] = stackItem["type"]!.AsString(),
                    ["value"] = stackItem["type"]!.AsString() == "Boolean"
                        ? item.GetBoolean() : Convert.ToBase64String(item.GetSpan().ToArray()),
                } },
            },
        });
    }
    catch (Exception exception)
    {
        context.Response.StatusCode = 400;
        await WriteText(context.Response, exception.ToString());
    }
}

static async Task WriteText(HttpListenerResponse response, string text, string contentType = "text/plain")
{
    var bytes = Encoding.UTF8.GetBytes(text);
    response.ContentType = contentType;
    response.ContentLength64 = bytes.Length;
    await response.OutputStream.WriteAsync(bytes);
    response.Close();
}

static Task WriteJson(HttpListenerResponse response, object value)
{
    return WriteText(response, JsonSerializer.Serialize(value), "application/json");
}
