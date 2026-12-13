using System;
using System.Net.Http;
using System.Threading.Tasks;
using Neo.L2.Sdk;

namespace Neo.L2.Explore.Commands;

/// <summary>
/// <c>neo-l2-explore tail [N]</c> — walks the last <c>N</c> batches (default 5)
/// in descending order, printing a one-line summary per batch.
/// </summary>
/// <remarks>
/// Reads the highest sealed batch number, falling back to binary probing for legacy nodes.
/// A missing batch zero is valid on one-based chains.
/// </remarks>
internal static class TailCommand
{
    public static async Task<int> RunAsync(string[] args, Func<string, uint, HttpClient?, L2RpcClient> clientFactory)
    {
        var parsed = CommonArgs.Parse(args);
        if (parsed is null) return 1;
        var (endpoint, chainId) = parsed.Value;

        var requestedResult = CommonArgs.ParsePositionalUlongResult(args, "tail count");
        if (requestedResult.Kind == PositionalUlongKind.Invalid) return 1;
        var requested = requestedResult.Kind == PositionalUlongKind.Present ? requestedResult.Value : 5UL;
        if (requested == 0)
        {
            Console.Error.WriteLine("❌ tail count must be at least 1");
            return 1;
        }

        using var client = clientFactory(endpoint, chainId, null);

        var head = await TailCommand_DiscoverHead.DiscoverAsync(client);
        if (head is null)
        {
            Console.Error.WriteLine("❌ no sealed batches found on this chain");
            return 2;
        }

        Console.WriteLine($"chain {chainId} @ {CommonArgs.RedactEndpoint(endpoint)} — last {requested} batches");
        ulong remaining = requested;
        ulong cursor = head.Value;
        while (remaining > 0)
        {
            var batch = await client.GetBatchAsync(cursor);
            if (batch is null)
            {
                if (cursor == 0 && head.Value > 0) break;
                Console.Error.WriteLine($"❌ gap detected: batch {cursor} missing within tail range");
                return 4;
            }
            Console.WriteLine($"  #{batch.BatchNumber,-6} blocks={batch.FirstBlock}..{batch.LastBlock,-6}  postStateRoot={batch.PostStateRoot}");
            if (cursor == 0) break;
            cursor--;
            remaining--;
        }
        return 0;
    }
}
