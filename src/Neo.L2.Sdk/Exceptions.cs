using System;

namespace Neo.L2.Sdk;

/// <summary>Base type for every <see cref="L2RpcClient"/> failure mode.</summary>
public abstract class L2RpcException : Exception
{
    /// <summary>The RPC method name the failure happened on (e.g. <c>getl2batch</c>).</summary>
    public string Method { get; }

    /// <summary>Construct.</summary>
    protected L2RpcException(string method, string message) : base($"{method}: {message}")
    {
        Method = method;
    }
}

/// <summary>HTTP-layer failure (timeout, connection refused, non-2xx).</summary>
public sealed class L2RpcTransportException : L2RpcException
{
    /// <summary>Construct.</summary>
    public L2RpcTransportException(string method, string message) : base(method, message) { }
}

/// <summary>JSON-RPC envelope or parse failure (bad shape, mismatched id).</summary>
public sealed class L2RpcProtocolException : L2RpcException
{
    /// <summary>Construct.</summary>
    public L2RpcProtocolException(string method, string message) : base(method, message) { }
}

/// <summary>Server-side error returned in the JSON-RPC <c>error</c> field.</summary>
public sealed class L2RpcServerException : L2RpcException
{
    /// <summary>JSON-RPC 2.0 error code.</summary>
    public int Code { get; }

    /// <summary>Optional JSON-RPC 2.0 error data payload serialized as text.</summary>
    public string? ErrorData { get; }

    /// <summary>Construct.</summary>
    public L2RpcServerException(string method, int code, string message, string? errorData = null)
        : base(method, errorData is null ? $"server error {code}: {message}" : $"server error {code}: {message} - {errorData}")
    {
        Code = code;
        ErrorData = errorData;
    }
}

/// <summary>
/// A chainId that does not match the one the client was constructed with. The server
/// returned it, or a batch passed to a commitment method carries it. Surfaces a config
/// error (wrong endpoint, wrong chainId, mixed-chain batches) rather than letting the
/// caller silently consume cross-chain data.
/// </summary>
public sealed class L2RpcMismatchedChainIdException : L2RpcException
{
    /// <summary>The chainId the client was constructed with.</summary>
    public uint Expected { get; }

    /// <summary>The chainId that did not match.</summary>
    public uint Got { get; }

    /// <summary>
    /// Construct. <paramref name="subject"/> names a caller-supplied value such as a batch;
    /// when omitted, the server returned the chainId.
    /// </summary>
    public L2RpcMismatchedChainIdException(string method, uint expected, uint got, string? subject = null)
        : base(method, subject is null
            ? $"server returned chainId {got}, expected {expected}"
            : $"{subject} has chainId {got}, expected {expected}")
    {
        Expected = expected;
        Got = got;
    }
}
