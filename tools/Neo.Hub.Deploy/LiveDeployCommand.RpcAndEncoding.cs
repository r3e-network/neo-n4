using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Neo.Cryptography;
using Neo.Cryptography.ECC;
using Neo.Extensions.IO;
using Neo.Extensions.VM;
using Neo.Json;
using Neo.L2.Settlement.Rpc;
using Neo.Network.P2P.Payloads;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.VM;
using Neo.Wallets;
using NeoECPoint = Neo.Cryptography.ECC.ECPoint;
using StjSerializer = System.Text.Json.JsonSerializer;

namespace Neo.Hub.Deploy;

public static partial class LiveDeployCommand
{
    internal static ContractParameter BuildDeployData(JArray data)
    {
        return data.Count switch
        {
            0 => new ContractParameter(ContractParameterType.Any) { Value = null },
            1 => ParameterFromToken(data[0]),
            _ => ParameterFromArray(data),
        };
    }

    private static ContractParameter ParameterFromToken(JToken? token)
    {
        if (token is null) return new ContractParameter(ContractParameterType.Any) { Value = null };
        if (token is JString str) return ParameterFromString(str.AsString());
        if (token is JNumber number)
        {
            var raw = number.AsNumber();
            if (!double.IsFinite(raw) || raw != Math.Truncate(raw) || Math.Abs(raw) > 9_007_199_254_740_991d)
                throw new ArgumentOutOfRangeException(
                    nameof(token),
                    $"deploy-data JNumber {raw} is non-integral or exceeds IEEE-754 53-bit safe integer precision; encode large integers as strings if needed");
            return new ContractParameter(ContractParameterType.Integer)
            {
                Value = new System.Numerics.BigInteger(raw),
            };
        }
        if (token is JBoolean boolean)
            return new ContractParameter(ContractParameterType.Boolean) { Value = boolean.AsBoolean() };
        if (token is JArray arr) return ParameterFromArray(arr);
        throw new ArgumentException($"unsupported deploy-data token: {token.GetType().Name}");
    }

    private static ContractParameter ParameterFromArray(JArray arr)
    {
        return new ContractParameter(ContractParameterType.Array)
        {
            Value = arr.Select(ParameterFromToken).ToList(),
        };
    }

    private static ContractParameter ParameterFromString(string value)
    {
        if (UInt160.TryParse(value, out var hash))
            return new ContractParameter(ContractParameterType.Hash160) { Value = hash };
        if (UInt256.TryParse(value, out var hash256))
            return new ContractParameter(ContractParameterType.Hash256) { Value = hash256 };
        if (LooksLikeCompressedPublicKey(value))
            return new ContractParameter(ContractParameterType.PublicKey)
            {
                Value = NeoECPoint.Parse(value, ECCurve.Secp256r1),
            };
        return new ContractParameter(ContractParameterType.String) { Value = value };
    }

    private static bool LooksLikeCompressedPublicKey(string value)
    {
        if (value.Length != 66 || value[0] != '0' || value[1] is not ('2' or '3')) return false;
        return value.All(Uri.IsHexDigit);
    }

    private static async Task<Transaction> BuildSignedTransactionAsync(
        ILiveRpcClient rpc,
        byte[] script,
        UInt160 sender,
        KeyPair key,
        uint network,
        string category,
        string name)
    {
        var invoke = await rpc.CallAsync("invokescript", Convert.ToBase64String(script), SignerJson(sender));
        var state = invoke.GetProperty("state").GetString();
        if (state != "HALT")
        {
            var exception = invoke.TryGetProperty("exception", out var ex) ? ex.GetString() : "unknown";
            throw new InvalidOperationException($"{category} {name} test invoke failed: {exception}");
        }

        var blockCount = (await rpc.CallAsync("getblockcount")).GetUInt32();
        var tx = new Transaction
        {
            Version = 0,
            Nonce = RandomNonce(),
            SystemFee = AddGasMargin(NeoGas.ParseRpcValue(invoke.GetProperty("gasconsumed").GetString()!)),
            NetworkFee = 0,
            ValidUntilBlock = blockCount + ValidUntilDelta,
            Signers =
            [
                new Signer
                {
                    Account = sender,
                    Scopes = WitnessScope.CalledByEntry,
                },
            ],
            Attributes = [],
            Script = script,
            Witnesses =
            [
                SignatureWitness(new byte[64], key),
            ],
        };

        tx.NetworkFee = await CalculateNetworkFeeAsync(rpc, tx);
        tx.Witnesses = [SignatureWitness(tx.Sign(key, network), key)];
        return tx;
    }

    private static async Task<long> CalculateNetworkFeeAsync(ILiveRpcClient rpc, Transaction tx)
    {
        var result = await rpc.CallAsync("calculatenetworkfee", Convert.ToBase64String(tx.ToArray()));
        var fee = NeoGas.ParseRpcValue(result.GetProperty("networkfee").GetString()!);
        return AddGasMargin(fee);
    }

    private static async Task SendTransactionAsync(ILiveRpcClient rpc, Transaction tx)
    {
        var result = await rpc.CallAsync("sendrawtransaction", Convert.ToBase64String(tx.ToArray()));
        if (result.ValueKind == JsonValueKind.False)
            throw new InvalidOperationException($"sendrawtransaction returned false for {tx.Hash}");
    }

    internal static async Task<JsonElement?> TryGetContractStateAsync(ILiveRpcClient rpc, UInt160 hash)
    {
        try
        {
            return await rpc.CallAsync("getcontractstate", hash.ToString());
        }
        catch (LiveRpcException ex) when (
            ex.Message.Contains("Unknown contract", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase)
            || ex.Code == -100)
        {
            return null;
        }
    }

    internal static void ValidateRemoteContractState(
        string name,
        UInt160 expectedHash,
        byte[] expectedNefBytes,
        string expectedManifestJson,
        JsonElement remoteState)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(expectedHash);
        ArgumentNullException.ThrowIfNull(expectedNefBytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedManifestJson);

        var remoteHash = UInt160.Parse(remoteState.GetProperty("hash").GetString()
            ?? throw new InvalidOperationException($"{name}: remote contract hash is missing"));
        if (remoteHash != expectedHash)
            throw new InvalidOperationException($"{name}: expected hash {expectedHash}, got {remoteHash}");

        var updateCounter = remoteState.GetProperty("updatecounter").GetInt32();
        if (updateCounter != 0)
            throw new InvalidOperationException(
                $"{name}: refusing updated contract state (updatecounter={updateCounter}); deploy a newly audited immutable artifact");

        var expectedNef = NefFile.Parse(expectedNefBytes).ToJson().ToString();
        AssertEquivalentJson(name, "NEF", expectedNef, remoteState.GetProperty("nef").GetRawText());

        var expectedManifest = ContractManifest.Parse(expectedManifestJson).ToJson().ToString();
        AssertEquivalentJson(name, "manifest", expectedManifest, remoteState.GetProperty("manifest").GetRawText());
    }

    private static void AssertEquivalentJson(string name, string artifact, string expected, string actual)
    {
        var expectedNode = JsonNode.Parse(expected)
            ?? throw new InvalidOperationException($"{name}: expected {artifact} JSON is empty");
        var actualNode = JsonNode.Parse(actual)
            ?? throw new InvalidOperationException($"{name}: remote {artifact} JSON is empty");
        if (!JsonNode.DeepEquals(expectedNode, actualNode))
            throw new InvalidOperationException(
                $"{name}: remote {artifact} differs from the locally audited deployment artifact");
    }

    private static async Task<ExecutionResult> WaitForApplicationLogAsync(ILiveRpcClient rpc, UInt256 txHash)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromMinutes(3);
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                var log = await rpc.CallAsync("getapplicationlog", txHash.ToString());
                var execution = log.GetProperty("executions")[0];
                var vmState = execution.GetProperty("vmstate").GetString() ?? "";
                var exception = execution.TryGetProperty("exception", out var ex) ? ex.GetString() : null;
                return new ExecutionResult(vmState, exception);
            }
            catch (LiveRpcException ex) when (
                ex.Message.Contains("Unknown", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase)
                || ex.Code == -100
                || ex.Code == -105)
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
            }
        }
        throw new TimeoutException($"timed out waiting for application log for {txHash}");
    }

    private static async Task<JsonElement> InvokeReadAsync(ILiveRpcClient rpc, UInt160 contract, string method, object[] args)
    {
        using var sb = new ScriptBuilder();
        sb.EmitDynamicCall(contract, method, CallFlags.ReadOnly, args);
        var result = await rpc.CallAsync("invokescript", Convert.ToBase64String(sb.ToArray()));
        if (result.GetProperty("state").GetString() != "HALT")
        {
            var exception = result.TryGetProperty("exception", out var ex) ? ex.GetString() : "unknown";
            throw new InvalidOperationException($"{method} read failed: {exception}");
        }
        return result;
    }

    private static string StackValue(JsonElement invokeResult)
    {
        var item = invokeResult.GetProperty("stack")[0];
        var type = item.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
        if (item.TryGetProperty("value", out var v))
        {
            if (type == "ByteString" && v.ValueKind == JsonValueKind.String)
            {
                var bytes = Convert.FromBase64String(v.GetString() ?? "");
                if (bytes.Length == UInt160.Length) return new UInt160(bytes).ToString();
                return Convert.ToHexString(bytes).ToLowerInvariant();
            }
            if (type == "Boolean" && v.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return v.GetBoolean().ToString(CultureInfo.InvariantCulture);
            if (v.ValueKind == JsonValueKind.String) return v.GetString() ?? "";
            return v.GetRawText().Trim('"');
        }
        return item.GetRawText();
    }

    private static object[] SignerJson(UInt160 sender)
    {
        return
        [
            new Dictionary<string, object?>
            {
                ["account"] = sender.ToString(),
                ["scopes"] = "CalledByEntry",
            },
        ];
    }

    private static Witness SignatureWitness(byte[] signature, KeyPair key)
    {
        using var sb = new ScriptBuilder();
        sb.EmitPush(signature);
        return new Witness
        {
            InvocationScript = sb.ToArray(),
            VerificationScript = Contract.CreateSignatureRedeemScript(key.PublicKey),
        };
    }

    private static KeyPair ImportWif(string wif)
    {
        var payload = wif.Base58CheckDecode();
        try
        {
            if (payload.Length != 34 || payload[0] != 0x80 || payload[33] != 0x01)
                throw new FormatException("WIF payload is not a compressed Neo private key.");
            return new KeyPair(payload[1..33]);
        }
        finally
        {
            Array.Clear(payload);
        }
    }

    private static long AddGasMargin(long value)
    {
        return checked(value + Math.Max(value / 5, 100_000L));
    }

    private static uint RandomNonce()
    {
        Span<byte> bytes = stackalloc byte[4];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        return BitConverter.ToUInt32(bytes);
    }

    private static string ResolvePath(string baseDirectory, string path)
    {
        return Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(baseDirectory, path));
    }

    private static int? ParseOptionalInt(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parsed = int.Parse(value, CultureInfo.InvariantCulture);
        if (parsed <= 0) throw new ArgumentOutOfRangeException(nameof(value), "--max-steps must be positive");
        return parsed;
    }

    private static string DefaultReportPath()
    {
        return Path.Combine("docs", "audit", $"testnet-deployment-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.json");
    }

    private static Dictionary<string, object?> Record(
        string category,
        string name,
        string status,
        UInt160 contractHash,
        string? txHash,
        long? systemFee,
        long? networkFee,
        string? vmState,
        uint? blockIndex = null)
    {
        var record = new Dictionary<string, object?>
        {
            ["category"] = category,
            ["name"] = name,
            ["status"] = status,
            ["contractHash"] = contractHash.ToString(),
            ["txHash"] = txHash,
            ["systemFeeDatoshi"] = systemFee,
            ["networkFeeDatoshi"] = networkFee,
            ["vmState"] = vmState,
            ["utc"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
        };
        if (blockIndex is not null)
            record["blockIndex"] = blockIndex.Value;
        return record;
    }

    /// <summary>
    /// Resolve the confirmed block index for a transaction via
    /// <c>getrawtransaction</c> → <c>blockhash</c> → <c>getblock</c> → <c>index</c>.
    /// Returns null when the node has not yet indexed the block metadata.
    /// </summary>
    private static async Task<uint?> TryResolveTransactionBlockIndexAsync(ILiveRpcClient rpc, UInt256 txHash)
    {
        try
        {
            var raw = await rpc.CallAsync("getrawtransaction", txHash.ToString(), true);
            if (!raw.TryGetProperty("blockhash", out var blockHashEl)
                || blockHashEl.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(blockHashEl.GetString()))
                return null;
            var blockHash = blockHashEl.GetString()!;
            // Prefer verbose getblock so we receive a JSON object with index.
            var block = await rpc.CallAsync("getblock", blockHash, 1);
            if (block.ValueKind == JsonValueKind.Object
                && block.TryGetProperty("index", out var indexEl)
                && indexEl.TryGetUInt32(out var index))
                return index;
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void WriteReport(
        string output,
        string rpcUrl,
        uint network,
        string ownerAddress,
        UInt160 ownerScriptHash,
        UInt256 sp1ProgramVKey,
        uint l2ChainId,
        UInt256 fraudReplayDomain,
        UInt256 gatewayProgramVKey,
        UInt256 gatewayReplayDomain,
        int governanceCouncilCount,
        uint governanceThreshold,
        bool dryRun,
        IReadOnlyList<Dictionary<string, object?>> records)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(output));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var report = new Dictionary<string, object?>
        {
            ["rpc"] = rpcUrl,
            ["network"] = network,
            ["ownerAddress"] = ownerAddress,
            ["ownerScriptHash"] = ownerScriptHash.ToString(),
            ["sp1ProgramVKeyRaw"] = $"0x{Convert.ToHexString(sp1ProgramVKey.GetSpan()).ToLowerInvariant()}",
            ["l2ChainId"] = l2ChainId,
            ["fraudReplayDomain"] = fraudReplayDomain.ToString(),
            ["gatewayProgramVKeyRaw"] = $"0x{Convert.ToHexString(gatewayProgramVKey.GetSpan()).ToLowerInvariant()}",
            ["gatewayReplayDomain"] = gatewayReplayDomain.ToString(),
            ["gatewayAggregationBackend"] = (int)GatewayRecursiveAggregationBackend,
            ["governanceCouncilCount"] = governanceCouncilCount,
            ["governanceThreshold"] = governanceThreshold,
            ["dryRun"] = dryRun,
            ["records"] = records,
        };
        var json = StjSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        var temporary = $"{output}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, json);
            File.Move(temporary, output, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private sealed record ExecutionResult(string VmState, string? Exception);

    internal sealed record PostDeployCall(
        string Name,
        UInt160 Contract,
        byte[] Script,
        SmokeCheck? CompletionCheck);

    internal sealed record SmokeCheck(string Name, UInt160 Contract, Func<ILiveRpcClient, Task> RunAsync);

    internal interface ILiveRpcClient
    {
        Task<JsonElement> CallAsync(string method, params object?[] parameters);
    }

    internal sealed class LiveRpcClient : ILiveRpcClient, IDisposable
    {
        private readonly HttpClient _http;
        private readonly string _endpoint;
        private long _nextId;

        public LiveRpcClient(string endpoint)
        {
            _endpoint = endpoint;
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        }

        public async Task<JsonElement> CallAsync(string method, params object?[] parameters)
        {
            var id = Interlocked.Increment(ref _nextId);
            var envelope = StjSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                method,
                @params = parameters,
                id,
            });
            using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
            {
                Content = new StringContent(envelope, Encoding.UTF8, new MediaTypeHeaderValue("application/json")),
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await _http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
                throw new LiveRpcException(-32603, $"HTTP {(int)response.StatusCode}: {body}");

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                var code = error.TryGetProperty("code", out var codeElement) && codeElement.TryGetInt32(out var c)
                    ? c
                    : -32603;
                var message = error.TryGetProperty("message", out var messageElement)
                    ? messageElement.GetString() ?? error.GetRawText()
                    : error.GetRawText();
                throw new LiveRpcException(code, message);
            }
            return root.GetProperty("result").Clone();
        }

        public void Dispose()
        {
            _http.Dispose();
        }
    }

    internal sealed class LiveRpcException : Exception
    {
        public int Code { get; }

        public LiveRpcException(int code, string message) : base($"jsonrpc {code}: {message}")
        {
            Code = code;
        }
    }
}
