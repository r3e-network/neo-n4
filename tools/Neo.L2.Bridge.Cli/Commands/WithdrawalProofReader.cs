using System.IO;
using System.Threading.Tasks;
using Neo.L2.Sdk;
using Neo.L2.State;

namespace Neo.L2.Bridge.Cli.Commands;

/// <summary>Check the §14.1 RPC evidence used by both withdrawal commands (doc.md §15.3).</summary>
internal static class WithdrawalProofReader
{
    public static async Task<(MerkleProof Proof, UInt256? Root, BatchStatus? Status)> ReadAsync(
        L2RpcClient client, UInt256 leaf, ulong? batch, UInt256? expectedRoot, bool requireFinalized)
    {
        if (requireFinalized && batch is null)
            throw new ArgumentException("A finalized batch number is required.", nameof(batch));

        BatchStatus? status = null;
        var root = expectedRoot;
        if (batch is { } number)
        {
            status = (await client.GetBatchStatusAsync(number)).Status;
            if (requireFinalized && status != BatchStatus.Finalized)
                throw new InvalidDataException($"Batch {number} is {status}. A finalized batch is required for withdrawal.");

            var commitment = await client.GetBatchAsync(number)
                ?? throw new InvalidDataException($"Batch {number} not found on chain {client.ChainId}.");
            root = commitment.WithdrawalRoot;
            if (root == UInt256.Zero)
                throw new InvalidDataException($"Batch {number} has no withdrawal root.");
            if (expectedRoot is not null && expectedRoot != root)
                throw new InvalidDataException($"Batch {number} withdrawal root {root} does not match --withdrawal-root.");
        }
        else
        {
            // The proof response is a bare byte string with no chain ID.
            await client.GetSecurityLevelAsync();
        }

        var bytes = await client.GetWithdrawalProofAsync(leaf)
            ?? throw new InvalidDataException($"No proof for withdrawal {leaf} on chain {client.ChainId}.");
        var proof = MerkleProofDecoder.DecodeWithHeader(bytes);
        if (proof.Leaf != leaf)
            throw new InvalidDataException($"Proof leaf {proof.Leaf} does not match requested withdrawal {leaf}.");
        if (root is not null && !proof.Verify(root))
            throw new InvalidDataException($"Withdrawal proof does not match the withdrawal root {root}.");
        return (proof, root, status);
    }
}
