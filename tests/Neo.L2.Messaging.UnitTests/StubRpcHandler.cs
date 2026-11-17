using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Neo.Json;

namespace Neo.L2.Messaging.UnitTests;

/// <summary>
/// Stubbed JSON-RPC handler — same shape as ForcedInclusion/Sequencer unit tests.
/// </summary>
internal sealed class StubRpcHandler : HttpMessageHandler
{
    private const string FaultMarker = "$stubFault";

    public delegate JToken? Handler(string method, string contractHash, JArray contractParams);
    public delegate JToken? RpcHandler(string method, JArray rpcParams);

    private readonly List<Handler> _handlers = new();
    private readonly List<RpcHandler> _rpcHandlers = new();
    public readonly List<(string Method, string Hash, JArray Params)> Captured = new();
    public readonly List<(string Method, JArray Params)> RpcCaptured = new();

    public void Register(Handler handler) => _handlers.Add(handler);
    public void RegisterRpc(RpcHandler handler) => _rpcHandlers.Add(handler);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = await request.Content!.ReadAsStringAsync(ct);
        var parsed = (JObject)JToken.Parse(body)!;
        var rpcMethod = parsed["method"]!.AsString();
        var id = (long)((JNumber)parsed["id"]!).AsNumber();
        var rpcParams = (JArray)parsed["params"]!;

        if (rpcMethod != "invokefunction")
        {
            RpcCaptured.Add((rpcMethod, rpcParams));
            JToken? rawResult = null;
            foreach (var handler in _rpcHandlers)
            {
                rawResult = handler(rpcMethod, rpcParams);
                if (rawResult is not null) break;
            }
            if (rawResult is null)
                throw new InvalidOperationException($"no raw RPC stub handler matched '{rpcMethod}'");
            return Response(id, rawResult);
        }
        var contractHash = rpcParams[0]!.AsString();
        var contractMethod = rpcParams[1]!.AsString();
        var contractArgs = (JArray)rpcParams[2]!;
        Captured.Add((contractMethod, contractHash, contractArgs));

        JToken? stackTop = null;
        foreach (var h in _handlers)
        {
            stackTop = h(contractMethod, contractHash, contractArgs);
            if (stackTop is not null) break;
        }
        if (stackTop is JObject fault && fault[FaultMarker] is not null)
            return Response(id, FaultResult(fault[FaultMarker]!.AsString()));
        if (stackTop is null)
        {
            return Response(id, FaultResult(
                MissingMethod(contractMethod, contractHash, contractArgs.Count)));
        }

        return Response(id, new JObject
        {
            ["state"] = "HALT",
            ["stack"] = new JArray(stackTop),
        });
    }

    private static JObject FaultResult(string message) => new()
    {
        ["state"] = "FAULT",
        ["exception"] = message,
        ["stack"] = new JArray(),
    };

    private static HttpResponseMessage Response(long id, JToken result)
    {
        var response = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["result"] = result,
        };
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(response.ToString(), System.Text.Encoding.UTF8, "application/json"),
        };
    }

    public static JObject Fault(string message) => new() { [FaultMarker] = message };

    public static string MissingMethod(string method, string contractHash, int parameterCount)
        => $"Method \"{method}\" with {parameterCount} parameter(s) doesn't exist in the contract {contractHash}.";

    public static JObject Boolean(bool value) => new() { ["type"] = "Boolean", ["value"] = value ? "true" : "false" };
    public static JObject ByteArrayBase64(byte[] bytes) => new() { ["type"] = "ByteString", ["value"] = Convert.ToBase64String(bytes) };
}
