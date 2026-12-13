using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Neo.L2.Sdk;
using Neo.L2.State;

namespace Neo.L2.Bridge.Cli.Commands;

/// <summary>
/// <c>neo-bridge audit-withdrawal</c> — fetches a withdrawal's Merkle proof from the L2
/// RPC endpoint + sanity-checks its structure (sibling count consistent, leaf index and
/// path bitmap valid, header leaf matches <c>--leaf</c>, and optionally verifies inclusion
/// against <c>--batch &lt;N&gt;</c> <c>WithdrawalRoot</c>).
/// </summary>
internal static class AuditWithdrawalCommand
{
    public static async Task<int> RunAsync(string[] args, HttpClient? httpClient = null)
    {
        if (!Args.ValidateValueOptions(args, "--endpoint", "--chain-id", "--leaf", "--batch", "--withdrawal-root")
            || !Args.TryGetWithdrawalRoot(args, out var expectedRoot)) return 1;
        var endpoint = Args.RequireString(args, "--endpoint");
        var chainId = Args.RequireUInt(args, "--chain-id");
        var leaf = Args.RequireUInt256(args, "--leaf");
        if (endpoint is null || chainId is null || leaf is null) return 1;

        if (leaf == UInt256.Zero)
        {
            Console.Error.WriteLine("--leaf must be non-zero.");
            return 1;
        }

        ulong? batchNumber = null;
        if (Args.Get(args, "--batch") is not null)
        {
            batchNumber = Args.RequireULong(args, "--batch");
            if (batchNumber is null) return 1;
            if (batchNumber.Value == 0)
            {
                Console.Error.WriteLine("ERROR: --batch must be >= 1");
                return 1;
            }
        }

        using var client = Args.CreateClient(endpoint, chainId.Value, httpClient);
        if (client is null) return 1;
        try
        {
            var (proof, root, status) = await WithdrawalProofReader.ReadAsync(
                client, leaf, batchNumber, expectedRoot, requireFinalized: false);
            Console.WriteLine($"withdrawal proof for leaf {leaf}");
            Console.WriteLine($"  chain            = {chainId}");
            Console.WriteLine($"  proof bytes      = {MerkleProofSerializer.HeaderSize + UInt256.Length * proof.Siblings.Count}");
            Console.WriteLine($"  leaf index       = {proof.LeafIndex}");
            Console.WriteLine($"  Merkle depth     = {proof.Siblings.Count}");
            for (var i = 0; i < proof.Siblings.Count; i++)
                Console.WriteLine($"  sibling[{i}] = {proof.Siblings[i]}");
            if (batchNumber is not null)
                Console.WriteLine($"  batch {batchNumber} status reported by L2 RPC = {status}");
            Console.WriteLine(root is null
                ? "Proof structure only. Supply --batch or --withdrawal-root to verify inclusion."
                : $"Merkle inclusion verified against withdrawal root {root}.");
            if (status != BatchStatus.Finalized)
                Console.WriteLine("Finality has not been established for this withdrawal.");
            return 0;
        }
        catch (InvalidDataException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
        catch (L2RpcException ex)
        {
            Console.Error.WriteLine($"❌ L2 RPC failure ({ex.GetType().Name}): {ex.Message}");
            return 3;
        }
    }
}
