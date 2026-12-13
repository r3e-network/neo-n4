using System.Globalization;
using Neo.L2.Settlement.Rpc;
using Neo.Network.P2P.Payloads;

namespace Neo.Stack.Cli.Commands;

/// <summary>Shared signed-transaction execution path for neo-stack operator commands.</summary>
internal static class OperatorTransactionBroadcaster
{
    internal sealed class VerificationException(int exitCode, string message) : InvalidOperationException(message)
    {
        internal int ExitCode { get; } = exitCode;
    }

    internal sealed record Invocation(string Prefix, byte[] Script, string Operation,
        Func<JsonRpcClient, CancellationToken, ValueTask>? Verify = null, string? Recovery = null, int ReadbackErrorCode = 14);

    private sealed class Session(Invocation invocation, JsonRpcClient rpc, INeoTransactionSigner signer, uint network)
        : IDisposable
    {
        public Invocation Plan { get; } = invocation;
        public JsonRpcClient Rpc { get; } = rpc;
        public RpcTransactionSender Sender { get; } =
            new(rpc, signer, new RpcTransactionSenderOptions { ExpectedNetwork = network });
        public RpcTransactionSender.PreparedInvocation Prepared { get; set; } = null!;
        public Transaction Signed { get; set; } = null!;

        public void Dispose()
        {
            Rpc.Dispose();
            (signer as IDisposable)?.Dispose();
        }
    }

    internal static IEnumerable<string> ValueOptions(string prefix = "")
    {
        string[] names = ["rpc", "expected-network", "wif-env", "witness-scope", "signer-command", "signer-account",
            "signer-verification-script", "signer-placeholder-invocation-script", "signer-timeout-seconds"];
        return names.Select(name => Option(prefix, name));
    }

    internal static int ReadEndpoint(string[] args, string prefix, bool required, out Uri? endpoint, out uint network)
    {
        endpoint = null;
        network = 0;
        var rpcOption = Option(prefix, "rpc");
        var networkOption = Option(prefix, "expected-network");
        var allowHttp = Option(prefix, "allow-insecure-http");
        if (required || ArgUtil.HasOption(args, rpcOption))
        {
            if (!Uri.TryCreate(ArgUtil.Get(args, rpcOption, ""), UriKind.Absolute, out endpoint)
                || endpoint.Scheme is not ("http" or "https") || endpoint.UserInfo.Length != 0)
            {
                Console.Error.WriteLine($"{rpcOption} must be an absolute HTTP(S) Neo JSON-RPC endpoint without embedded credentials");
                return 10;
            }
            if (!IsAllowedRpcEndpoint(endpoint, ArgUtil.HasFlag(args, allowHttp)))
            {
                Console.Error.WriteLine($"{rpcOption} uses plaintext HTTP to '{endpoint.Host}'. Use https:// or pass {allowHttp} for dev/test");
                return 10;
            }
        }
        if ((required || ArgUtil.HasOption(args, networkOption))
            && !uint.TryParse(ArgUtil.Get(args, networkOption, ""), NumberStyles.None, CultureInfo.InvariantCulture, out network))
        {
            Console.Error.WriteLine($"{networkOption} <uint> is required for broadcast safety");
            return 11;
        }
        return 0;
    }

    public static Task<int> BroadcastAsync(
        string[] args,
        byte[] script,
        string operation,
        HttpClient? httpClient = null,
        string optionPrefix = "",
        CancellationToken cancellationToken = default,
        IExternalSignerCommandRunner? externalSignerCommandRunner = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(script);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        return BroadcastAllAsync(args, [new(optionPrefix, script, operation)], httpClient,
            cancellationToken, externalSignerCommandRunner);
    }

    internal static async Task<int> BroadcastAllAsync(string[] args, IReadOnlyList<Invocation> plans,
        HttpClient? httpClient, CancellationToken cancellationToken, IExternalSignerCommandRunner? runner = null)
    {
        var sessions = new List<Session>(plans.Count);
        var operation = "Operator transaction";
        var stage = "setup";
        var completed = 0;
        Transaction? pending = null;
        try
        {
            foreach (var plan in plans)
            {
                operation = plan.Operation;
                cancellationToken.ThrowIfCancellationRequested();
                var rc = ReadEndpoint(args, plan.Prefix, true, out var endpoint, out var network);
                if (rc != 0) return rc;
                if (!OperatorTransactionSignerFactory.TryCreate(args, plan.Prefix, runner, out var signer, out var error))
                {
                    Console.Error.WriteLine(error);
                    return 12;
                }
                sessions.Add(new Session(plan, new JsonRpcClient(endpoint!, httpClient), signer, network));
            }

            // Complete each stage on every selected chain before advancing to the next.
            stage = "preflight";
            foreach (var session in sessions)
            {
                operation = session.Plan.Operation;
                session.Prepared = await session.Sender.PrepareInvocationAsync(session.Plan.Script, cancellationToken)
                    .ConfigureAwait(false);
            }
            stage = "signing";
            foreach (var session in sessions)
            {
                operation = session.Plan.Operation;
                session.Signed = await session.Prepared.SignAsync(cancellationToken).ConfigureAwait(false);
            }
            foreach (var session in sessions)
            {
                operation = session.Plan.Operation;
                stage = "broadcast or confirmation";
                pending = session.Signed;
                var receipt = await session.Sender.BroadcastAndWaitAsync(pending, cancellationToken).ConfigureAwait(false);
                Console.WriteLine();
                Console.WriteLine($"{operation} confirmed:");
                Console.WriteLine($"  transactionHash : {receipt.TransactionHash}");
                Console.WriteLine($"  vmState         : {receipt.VmState}");
                Console.WriteLine($"  systemFee       : {receipt.SystemFee} datoshi");
                Console.WriteLine($"  networkFee      : {receipt.NetworkFee} datoshi");
                if (session.Plan.Verify is { } verify)
                {
                    stage = "readback";
                    await verify(session.Rpc, cancellationToken).ConfigureAwait(false);
                    Console.WriteLine($"{operation} verified.");
                }
                completed++;
                pending = null;
            }
            return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Console.Error.WriteLine($"{operation} cancelled during {stage}.");
            return 130;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"{operation} failed during {stage}: {exception.Message}");
            if (stage != "readback") return 13;
            return exception is VerificationException mismatch ? mismatch.ExitCode : plans[completed].ReadbackErrorCode;
        }
        finally
        {
            if (pending is not null)
            {
                Console.Error.WriteLine($"Check transaction {pending.Hash} and on-chain state before retrying.");
                if (plans[completed].Recovery is { } recovery) Console.Error.WriteLine(recovery);
            }
            foreach (var session in sessions) session.Dispose();
        }
    }

    internal static bool IsAllowedRpcEndpoint(Uri endpoint, bool allowInsecureHttp)
        => endpoint.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || (endpoint.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && (endpoint.IsLoopback || allowInsecureHttp));

    private static string Option(string prefix, string name)
    {
        return string.IsNullOrEmpty(prefix) ? $"--{name}" : $"--{prefix}-{name}";
    }
}
