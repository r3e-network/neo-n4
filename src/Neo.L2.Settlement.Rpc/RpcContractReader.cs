using System;
using System.Globalization;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Neo.Extensions.VM;
using Neo.Json;
using Neo.SmartContract;
using Neo.VM;

namespace Neo.L2.Settlement.Rpc;

/// <summary>
/// Shared helpers for reading Neo N3 contract state via <c>invokefunction</c> and read-only <c>invokescript</c> calls.
/// Consolidates parameter-encoding, invoke-read, and stack-item-parsing logic that was
/// previously duplicated across <c>RpcForcedInclusionSource</c>, <c>RpcMessageRouter</c>,
/// <c>RpcSequencerCommitteeProvider</c>, and <c>RpcSettlementClient</c>.
/// </summary>
/// <remarks>See doc.md §3.2 and §14.2 for RollupHub registration reads.</remarks>
public static class RpcContractReader
{
    /// <summary>
    /// Build a Neo N3 <c>invokefunction</c> parameter array from typed arguments.
    /// </summary>
    /// <remarks>
    /// Supported types: <see cref="uint"/>, <see cref="ulong"/>, <see cref="int"/>,
    /// <see cref="string"/>, <see cref="UInt160"/>, <see cref="UInt256"/>, <see cref="byte"/>[].
    /// </remarks>
    public static JArray BuildParamsArray(object[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var arr = new JArray();
        foreach (var a in args)
        {
            if (a is null)
                throw new ArgumentException("RPC parameter cannot be null", nameof(args));
            var entry = new JObject();
            switch (a)
            {
                case uint u: entry["type"] = "Integer"; entry["value"] = u.ToString(CultureInfo.InvariantCulture); break;
                case ulong ul: entry["type"] = "Integer"; entry["value"] = ul.ToString(CultureInfo.InvariantCulture); break;
                case int i: entry["type"] = "Integer"; entry["value"] = i.ToString(CultureInfo.InvariantCulture); break;
                case string s: entry["type"] = "String"; entry["value"] = s; break;
                case UInt160 h160: entry["type"] = "Hash160"; entry["value"] = h160.ToString(); break;
                case UInt256 h256: entry["type"] = "Hash256"; entry["value"] = h256.ToString(); break;
                case byte[] b: entry["type"] = "ByteArray"; entry["value"] = Convert.ToBase64String(b); break;
                default: throw new ArgumentException($"Unsupported RPC param type {a.GetType()}");
            }
            arr.Add(entry);
        }
        return arr;
    }

    /// <summary>
    /// Call a Neo N3 contract read method via <c>invokefunction</c> and return the top
    /// stack item. Throws <see cref="RpcContractReadException"/> with the VM fault details,
    /// or <see cref="InvalidOperationException"/> for malformed responses and empty stacks.
    /// </summary>
    /// <param name="rpc">L1 JSON-RPC client.</param>
    /// <param name="contractHash">Deployed contract script hash.</param>
    /// <param name="method">Contract method name to invoke.</param>
    /// <param name="args">Typed arguments for the contract method.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The top stack item, or <see langword="null"/>.</returns>
    public static async ValueTask<JToken?> InvokeReadAsync(
        JsonRpcClient rpc,
        UInt160 contractHash,
        string method,
        object[] args,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentNullException.ThrowIfNull(contractHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentNullException.ThrowIfNull(args);
        var paramsArray = new JArray
        {
            contractHash.ToString(),
            method,
            BuildParamsArray(args),
        };
        var result = await rpc.CallAsync("invokefunction", paramsArray, ct).ConfigureAwait(false);
        if (result is not JObject obj)
            throw new InvalidOperationException($"invokefunction({method}) returned non-object");
        var state = obj["state"]?.AsString();
        if (state != "HALT")
        {
            throw new RpcContractReadException(
                contractHash,
                method,
                args.Length,
                state,
                obj["exception"]?.AsString());
        }
        if (obj["stack"] is not JArray stack || stack.Count == 0)
            throw new InvalidOperationException($"{method} returned empty stack");
        return stack[0];
    }

    /// <summary>Read the next forced nonce as a strictly typed unsigned RollupHub queue head.</summary>
    /// <remarks>See doc.md §15.4. A consumed nonce must be strictly below this value.</remarks>
    public static async ValueTask<ulong> ReadForcedHeadAsync(
        JsonRpcClient rpc, UInt160 hub, uint chainId, CancellationToken ct = default)
    {
        ChainIdValidator.ValidateL2(chainId);
        var item = await InvokeReadAsync(rpc, hub, "getNextForcedNonce", [chainId], ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return L1BlockEventScannerCore.ParseStackUInt64(item, "getNextForcedNonce");
    }

    /// <summary>
    /// Read active state, genesis root and the exact registration bytes in one VM snapshot.
    /// Unregistered chains return false, a zero root and an empty configuration.
    /// </summary>
    public static async ValueTask<(bool Active, UInt256 GenesisRoot, ReadOnlyMemory<byte> Config)>
        ReadChainRegistrationAsync(JsonRpcClient rpc, UInt160 hub, uint chainId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentNullException.ThrowIfNull(hub);
        ChainIdValidator.ValidateL2(chainId);
        using var script = new ScriptBuilder();
        // PACK pops the last result first. A single array also removes any dependence on
        // how a particular RPC implementation orders the top-level evaluation stack.
        script.EmitDynamicCall(hub, "getChainConfig", CallFlags.ReadOnly, chainId);
        script.EmitDynamicCall(hub, "getGenesisStateRoot", CallFlags.ReadOnly, chainId);
        script.EmitDynamicCall(hub, "isActive", CallFlags.ReadOnly, chainId);
        script.EmitPush(3);
        script.Emit(OpCode.PACK);
        var result = await rpc.CallAsync("invokescript",
            new JArray { Convert.ToBase64String(script.ToArray()) }, ct).ConfigureAwait(false);
        if (result is not JObject obj || obj["state"]?.AsString() != "HALT")
            throw new InvalidOperationException($"RollupHub registration read did not HALT for chain {chainId}.");
        if (obj["stack"] is not JArray { Count: 1 } stack || stack[0]?["type"]?.AsString() != "Array"
            || stack[0]?["value"] is not JArray { Count: 3 } fields
            || fields[0]?["type"]?.AsString() != "Boolean"
            || fields[1]?["type"]?.AsString() is not ("ByteString" or "Buffer")
            || fields[2]?["type"]?.AsString() is not ("ByteString" or "Buffer")
            || fields[2]?["value"] is not JString)
            throw new InvalidOperationException("Expected RollupHub [isActive, getGenesisStateRoot, getChainConfig].");
        var config = ParseByteArray(fields[2]);
        if (config.Length is not (0 or L2ChainConfigSerializer.ConfigSize))
            throw new InvalidOperationException($"RollupHub returned a {config.Length}-byte configuration.");
        return (ParseBoolean(fields[0]), ParseUInt256(fields[1]), config);
    }

    /// <summary>
    /// Parse a boolean from a Neo N3 RPC stack item. Handles <c>type="Boolean"</c>,
    /// Integer 0/1, and ByteString-encoded values.
    /// </summary>
    public static bool ParseBoolean(JToken? token)
    {
        if (token is not JObject obj) throw new InvalidOperationException("expected JObject");
        var typeStr = obj["type"]?.AsString();
        var value = obj["value"]?.AsString();
        // Neo represents booleans either as type="Boolean" with value true/false (JSON bool
        // or "true"/"false" string) or as an Integer/ByteString 0/1 — handle all shapes.
        if (typeStr == "Boolean")
        {
            if (obj["value"] is JBoolean jb)
                return jb.AsBoolean();
            if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) return false;
            throw new InvalidOperationException($"invalid Boolean stack value '{value ?? "<null>"}'");
        }
        if (typeStr == "Integer" && obj["value"] is JString or JNumber && value is "0" or "1")
            return value == "1";
        if (typeStr is "ByteString" or "Buffer" or "ByteArray" && obj["value"] is JString)
        {
            // Signed little-endian VM encodings for zero and one. A string
            // of decimal digits is not a decimal Integer in a byte stack item.
            return value switch
            {
                "" or "AA==" => false,
                "AQ==" => true,
                _ => throw new InvalidOperationException("expected a byte-encoded Boolean (0 or 1)"),
            };
        }
        throw new InvalidOperationException("expected a Boolean or a 0/1 stack item");
    }

    /// <summary>
    /// Read an existing nonempty Neo storage record returned by a SharedBridge getter.
    /// A tracked event must resolve to bytes within the storage value limit (doc.md §10.1).
    /// </summary>
    public static byte[] ParseStorageRecord(JToken? token, string method)
    {
        if (token is not JObject obj) throw new InvalidOperationException($"{method} expected a stack item");
        if (obj["type"] is not JString type || type.AsString() is not ("ByteString" or "Buffer" or "ByteArray")
            || obj["value"] is not JString value)
            throw new InvalidDataException($"{method} returned a missing or non-byte storage record");
        const int maxEncodedLength = (ushort.MaxValue + 2) / 3 * 4;
        if (value.AsString().Length > maxEncodedLength)
            throw new InvalidDataException($"{method} returned a record exceeding the Neo storage limit");
        var bytes = ParseByteArray(obj);
        if (bytes.Length is 0 or > ushort.MaxValue)
            throw new InvalidDataException($"{method} returned an invalid storage length of {bytes.Length} bytes");
        return bytes;
    }

    /// <summary>
    /// Parse a byte array from a Neo N3 RPC stack item (Base64-encoded value).
    /// Returns an empty array when the value is null or empty.
    /// </summary>
    public static byte[] ParseByteArray(JToken? token)
    {
        if (token is not JObject obj) throw new InvalidOperationException("expected JObject");
        var value = obj["value"]?.AsString();
        if (string.IsNullOrEmpty(value)) return Array.Empty<byte>();
        try { return Convert.FromBase64String(value); }
        catch (FormatException ex)
        {
            throw new InvalidOperationException("stack item ByteArray value is not valid Base64", ex);
        }
    }

    /// <summary>
    /// Parse an integer from a Neo N3 RPC stack item. Tries direct decimal parsing first
    /// (Neo's <c>Integer</c> stack-item shape), then decodes a Base64-encoded ByteString as a
    /// little-endian signed integer (Neo's ByteString integer encoding). Returns 0 for empty
    /// or null values. Throws <see cref="OverflowException"/> if the decoded value does not fit
    /// in <see cref="int"/>, rather than silently truncating to the low byte.
    /// </summary>
    public static int ParseInteger(JToken? token)
    {
        return checked((int)ParseBigInteger(token));
    }

    /// <summary>Parse an arbitrary-size Neo VM integer stack item.</summary>
    public static BigInteger ParseBigInteger(JToken? token)
    {
        if (token is not JObject obj) throw new InvalidOperationException("expected JObject");
        var value = obj["value"]?.AsString() ?? "0";
        if (BigInteger.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
            return number;
        // Neo encodes integers in ByteString form as little-endian two's complement; decode the
        // full value rather than reading only bytes[0].
        byte[] bytes;
        try { bytes = Convert.FromBase64String(value); }
        catch (FormatException ex)
        {
            throw new InvalidOperationException("stack item Integer value is neither integer nor valid Base64", ex);
        }
        return bytes.Length == 0
            ? BigInteger.Zero
            : new BigInteger(bytes, isUnsigned: false, isBigEndian: false);
    }

    /// <summary>Parse a canonical unsigned 64-bit Neo VM integer stack item.</summary>
    public static ulong ParseUInt64(JToken? token) => checked((ulong)ParseBigInteger(token));

    /// <summary>
    /// Parse a <see cref="UInt160"/> (20-byte address/hash) from a Neo N3 RPC stack item.
    /// </summary>
    public static UInt160 ParseUInt160(JToken? token)
    {
        if (token is not JObject obj) throw new InvalidOperationException("expected JObject");
        var value = obj["value"]?.AsString() ?? throw new InvalidOperationException("missing value");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(value); }
        catch (FormatException ex)
        {
            throw new InvalidOperationException("stack item UInt160 value is not valid Base64", ex);
        }
        if (bytes.Length != 20)
            throw new InvalidOperationException($"expected 20 bytes for UInt160, got {bytes.Length}");
        return new UInt160(bytes);
    }

    /// <summary>
    /// Parse a <see cref="UInt256"/> (32-byte hash) from a Neo N3 RPC stack item.
    /// </summary>
    public static UInt256 ParseUInt256(JToken? token)
    {
        if (token is not JObject obj) throw new InvalidOperationException("expected JObject for stack item");
        var value = obj["value"]?.AsString() ?? throw new InvalidOperationException("missing 'value'");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(value); }
        catch (FormatException ex)
        {
            throw new InvalidOperationException("stack item UInt256 value is not valid Base64", ex);
        }
        if (bytes.Length != 32) throw new InvalidOperationException($"expected 32 bytes, got {bytes.Length}");
        return new UInt256(bytes);
    }
}


/// <summary>
/// Describes a Neo VM failure returned by an <c>invokefunction</c> read call.
/// </summary>
/// <remarks>
/// See doc.md §10 and §14.1. Callers can distinguish the canonical missing-method
/// response used for ABI compatibility from contract execution failures that must propagate.
/// </remarks>
public sealed class RpcContractReadException : InvalidOperationException
{
    private readonly string _missingMethodMessage;

    internal RpcContractReadException(
        UInt160 contractHash,
        string method,
        int parameterCount,
        string? vmState,
        string? faultMessage)
        : base($"{method} faulted: state={vmState ?? "<null>"}, exception={faultMessage ?? "<none>"}")
    {
        ArgumentNullException.ThrowIfNull(contractHash);
        ContractMethod = method;
        VmState = vmState;
        FaultMessage = faultMessage;
        _missingMethodMessage =
            $"Method \"{method}\" with {parameterCount} parameter(s) doesn't exist in the contract {contractHash}.";
    }

    /// <summary>Contract method whose invocation failed.</summary>
    public string ContractMethod { get; }

    /// <summary>Neo VM state returned by the RPC server.</summary>
    public string? VmState { get; }

    /// <summary>Server-provided VM fault message, if present.</summary>
    public string? FaultMessage { get; }

    /// <summary>
    /// True only for Neo core's exact missing-method fault for this contract, method, and arity.
    /// </summary>
    public bool IsMissingMethod
        => string.Equals(VmState, "FAULT", StringComparison.Ordinal)
            && string.Equals(FaultMessage?.Trim(), _missingMethodMessage, StringComparison.Ordinal);
}
