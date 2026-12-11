using System;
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
    public static async Task<int> RunAsync(string[] args)
    {
        var endpoint = Args.RequireString(args, "--endpoint");
        var chainId = Args.RequireUInt(args, "--chain-id");
        var leaf = Args.RequireUInt256(args, "--leaf");
        if (endpoint is null || chainId is null || leaf is null) return 1;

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

        try
        {
            using var client = new L2RpcClient(endpoint, chainId.Value);
            var bytes = await client.GetWithdrawalProofAsync(leaf);
            if (bytes is null)
            {
                Console.Error.WriteLine($"❌ leaf {leaf} not found on chain {chainId}");
                Console.Error.WriteLine($"   (proof not yet generated, or the L2 endpoint doesn't track proofs for this leaf)");
                return 2;
            }
            DecodedMerkleProof decoded;
            try
            {
                decoded = MerkleProofDecoder.DecodeWithHeader(bytes);
            }
            catch (InvalidDataException ex)
            {
                Console.Error.WriteLine($"❌ malformed proof: {ex.Message}");
                return 2;
            }
            if (!decoded.Leaf.Equals(leaf))
            {
                Console.Error.WriteLine($"❌ proof header leaf {decoded.Leaf} does not match requested leaf {leaf}");
                return 2;
            }

            if (batchNumber is not null)
            {
                var batchView = await client.GetBatchAsync(batchNumber.Value);
                if (batchView is null)
                {
                    Console.Error.WriteLine($"❌ batch {batchNumber.Value} not found on chain {chainId}");
                    return 2;
                }
                var merkleProof = new MerkleProof
                {
                    Leaf = decoded.Leaf,
                    LeafIndex = decoded.LeafIndex,
                    PathBitmap = decoded.PathBitmap,
                    Siblings = decoded.Siblings,
                };
                if (!MerkleTree.Verify(merkleProof, batchView.WithdrawalRoot))
                {
                    Console.Error.WriteLine(
                        $"❌ Merkle inclusion verification failed against batch {batchNumber.Value} withdrawalRoot {batchView.WithdrawalRoot}");
                    return 2;
                }
            }

            Console.WriteLine($"withdrawal proof for leaf {leaf}");
            Console.WriteLine($"  proof bytes      = {bytes.Length}");
            Console.WriteLine($"  leaf index       = {decoded.LeafIndex}");
            Console.WriteLine($"  Merkle depth     = {decoded.Siblings.Count}");
            for (var i = 0; i < decoded.Siblings.Count; i++)
                Console.WriteLine($"  sibling[{i}] = {decoded.Siblings[i]}");
            Console.WriteLine();
            Console.WriteLine(batchNumber is not null
                ? $"✅ proof verified against batch {batchNumber.Value} withdrawalRoot; submit via `neo-bridge withdraw` for L1 settlement"
                : $"✅ proof header & structure valid; supply --batch <N> to verify inclusion against withdrawalRoot");
            return 0;
        }
        catch (L2RpcException ex)
        {
            Console.Error.WriteLine($"❌ L2 RPC failure ({ex.GetType().Name}): {ex.Message}");
            return 3;
        }
    }
}
