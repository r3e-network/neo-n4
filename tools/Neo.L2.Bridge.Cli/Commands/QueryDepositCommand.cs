using System;
using System.Net.Http;
using System.Threading.Tasks;
using Neo.L2.Sdk;

namespace Neo.L2.Bridge.Cli.Commands;

/// <summary>
/// <c>neo-bridge query-deposit</c> — looks up an L1 deposit's consumption status on the
/// L2 via <see cref="L2RpcClient.GetDepositStatusAsync(uint, ulong, System.Threading.CancellationToken)"/>.
/// </summary>
internal static class QueryDepositCommand
{
    public static async Task<int> RunAsync(string[] args, HttpClient? httpClient = null)
    {
        if (!Args.ValidateValueOptions(args, "--endpoint", "--chain-id", "--source-chain", "--nonce")) return 1;
        var endpoint = Args.RequireString(args, "--endpoint");
        var chainId = Args.RequireUInt(args, "--chain-id");
        var sourceChain = Args.RequireUInt(args, "--source-chain");
        var nonce = Args.RequireULong(args, "--nonce");
        if (endpoint is null || chainId is null || sourceChain is null || nonce is null) return 1;

        try
        {
            using var client = Args.CreateClient(endpoint, chainId.Value, httpClient);
            if (client is null) return 1;
            // getl1depositstatus identifies the source and nonce but carries no destination ID.
            await client.GetSecurityLevelAsync();
            var status = await client.GetDepositStatusAsync(sourceChain.Value, nonce.Value);
            if (status is null)
            {
                Console.WriteLine($"deposit (sourceChain={sourceChain}, nonce={nonce}) not tracked by L2 chain {chainId}");
                return 2;
            }
            Console.WriteLine($"deposit (sourceChain={status.SourceChainId}, nonce={status.Nonce}, targetChain={chainId})");
            Console.WriteLine($"  consumedOnL2    = {status.ConsumedOnL2}");
            Console.WriteLine($"  includedInBatch = {status.IncludedInBatch?.ToString() ?? "(pending)"}");
            return 0;
        }
        catch (L2RpcException ex)
        {
            Console.Error.WriteLine($"❌ L2 RPC failure ({ex.GetType().Name}): {ex.Message}");
            return 3;
        }
    }
}
