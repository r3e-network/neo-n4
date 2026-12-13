using Neo.Json;
using Neo.Plugins.RpcServer;

namespace Neo.Plugins.L2Rpc;

/// <summary>
/// Official <see cref="RpcServer"/> adapter for the L2 RPC surface.
/// </summary>
/// <remarks>
/// See doc.md §14.1. This type only maps stable JSON-RPC names to
/// <see cref="L2RpcMethods"/>; all validation and response construction stays in the
/// existing handler implementation.
/// </remarks>
internal sealed class L2RpcServerAdapter : IDisposable
{
    private readonly L2RpcMethods _methods;
    private int _disposed;

    internal L2RpcServerAdapter(L2RpcMethods methods)
    {
        ArgumentNullException.ThrowIfNull(methods);
        _methods = methods;
    }

    [RpcMethod(Name = "getl2batch")]
    public Task<JToken> GetL2Batch(JArray parameters) =>
        Invoke(parameters, static (methods, args) => methods.GetL2Batch(args));

    [RpcMethod(Name = "getl2batchstatus")]
    public Task<JToken> GetL2BatchStatus(JArray parameters) =>
        Invoke(parameters, static (methods, args) => methods.GetL2BatchStatus(args));

    [RpcMethod(Name = "getlatestbatchnumber")]
    public Task<JToken> GetLatestBatchNumber(JArray parameters) =>
        Invoke(parameters, static (methods, args) => methods.GetLatestBatchNumber(args));

    [RpcMethod(Name = "getl2stateroot")]
    public Task<JToken> GetL2StateRoot(JArray parameters) =>
        Invoke(parameters, static (methods, args) => methods.GetL2StateRoot(args));

    [RpcMethod(Name = "getl2withdrawalproof")]
    public Task<JToken> GetL2WithdrawalProof(JArray parameters) =>
        Invoke(parameters, static (methods, args) => methods.GetL2WithdrawalProof(args));

    [RpcMethod(Name = "getl2messageproof")]
    public Task<JToken> GetL2MessageProof(JArray parameters) =>
        Invoke(parameters, static (methods, args) => methods.GetL2MessageProof(args));

    [RpcMethod(Name = "getl1depositstatus")]
    public Task<JToken> GetL1DepositStatus(JArray parameters) =>
        Invoke(parameters, static (methods, args) => methods.GetL1DepositStatus(args));

    [RpcMethod(Name = "getcanonicalasset")]
    public Task<JToken> GetCanonicalAsset(JArray parameters) =>
        Invoke(parameters, static (methods, args) => methods.GetCanonicalAsset(args));

    [RpcMethod(Name = "getbridgedasset")]
    public Task<JToken> GetBridgedAsset(JArray parameters) =>
        Invoke(parameters, static (methods, args) => methods.GetBridgedAsset(args));

    [RpcMethod(Name = "getsecuritylevel")]
    public Task<JToken> GetSecurityLevel(JArray parameters) =>
        Invoke(parameters, static (methods, args) => methods.GetSecurityLevel(args));

    [RpcMethod(Name = "getsecuritylabel")]
    public Task<JToken> GetSecurityLabel(JArray parameters) =>
        Invoke(parameters, static (methods, args) => methods.GetSecurityLabel(args));

    public void Dispose() => Interlocked.Exchange(ref _disposed, 1);

    private Task<JToken> Invoke(JArray parameters, Func<L2RpcMethods, JArray, JToken?> invoke)
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(L2RpcPlugin),
                "L2 RPC registration is no longer active because the owning plugin was disposed");
        try
        {
            return Task.FromResult(invoke(_methods, parameters) ?? JToken.Null!);
        }
        catch (ArgumentException error)
        {
            // RpcServer invokes handlers via DynamicInvoke. A synchronous throw would be
            // wrapped in TargetInvocationException and returned as a CLR HRESULT. Awaiting
            // the faulted task lets RpcServer map the original exception to InvalidParams.
            return Task.FromException<JToken>(error);
        }
    }
}
