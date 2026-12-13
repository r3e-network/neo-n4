using Neo.L2.Persistence;
using Neo.L2.State;

namespace Neo.L2.Messaging;

/// <summary>Receives all L2→L1 message proofs of a finalized batch as one transaction.</summary>
/// <remarks>
/// See doc.md §10.2 and §14.1. The settlement host supplies the complete list in execution order.
/// Conflicts must leave the previous records unchanged. Identical retries may repair missing records.
/// </remarks>
public interface IAtomicMessageProofSink : IFinalizedMessageProofSink
{
    /// <summary>Verify and commit the complete message tree against the finalized batch root.</summary>
    ValueTask PublishMessageProofsAsync(
        uint chainId, ulong batchNumber, UInt256 messageRoot,
        IReadOnlyList<FinalizedMessageProof> proofs, CancellationToken cancellationToken = default);
}

// Both RPC and router stores verify the same leaves. Keys differ between stores.
// Only private, verified bytes enter the write set, which is discarded on any error.
internal static class FinalizedProofBatch
{
    // A caller may bind additional records (the RPC batch and reversion marker) to
    // the same transaction. Replaying a complete batch checks every record without writing.
    internal static void Commit(
        IAtomicL2KeyValueStore store, IReadOnlyList<(byte[] Key, byte[] Bytes)> proofs,
        CancellationToken cancellationToken,
        ReadOnlySpan<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? Before, ReadOnlyMemory<byte>? After)> guards = default)
    {
        var conditions = new List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?)>(guards.Length + proofs.Count);
        var mutations = new List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?)>(guards.Length + proofs.Count);
        foreach (var (key, before, after) in guards)
        {
            conditions.Add((key, before));
            if (!Nullable.Equals(before, after)) mutations.Add((key, after));
        }
        foreach (var (key, bytes) in proofs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var prior = store.Get(key);
            if (prior is null)
            {
                conditions.Add((key, null));
                mutations.Add((key, bytes));
            }
            else
            {
                if (!prior.AsSpan().SequenceEqual(bytes))
                    throw new InvalidDataException("Finalized proof conflicts with the immutable stored proof");
                conditions.Add((key, prior));
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (store.CompareExchangeBatch(conditions, mutations)) return;

        // A concurrent writer may have committed the identical result. Confirm the
        // entire postcondition together without rewriting a newer branch.
        cancellationToken.ThrowIfCancellationRequested();
        for (var i = 0; i < guards.Length; i++)
            conditions[i] = (guards[i].Key, guards[i].After);
        for (var i = 0; i < proofs.Count; i++)
            conditions[guards.Length + i] = (proofs[i].Key, proofs[i].Bytes);
        if (store.CompareExchangeBatch(conditions, [])) return;
        foreach (var (key, bytes) in proofs)
            if (store.Get(key) is { } stored && !stored.AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException("Finalized proof conflicts with the immutable stored proof");
        throw new InvalidOperationException("Finalized records changed during proof publication");
    }

    internal static void AppendMessages(
        uint chainId, ulong batchNumber, UInt256 root, IReadOnlyList<FinalizedMessageProof> messages,
        Func<UInt256, byte[]> key, List<(byte[] Key, byte[] Bytes)> writes, CancellationToken cancellationToken)
        => Append(messages, root, key, writes, cancellationToken,
            (proof, index) => VerifyMessage(chainId, batchNumber, root, proof, index));

    internal static (UInt256 Leaf, byte[] Bytes) VerifyMessage(
        uint chainId, ulong batchNumber, UInt256 root, FinalizedMessageProof proof, int index)
    {
        if (proof is null || proof.BatchNumber != batchNumber)
            throw new InvalidDataException("Message proof does not belong to the finalized batch");
        return proof.ValidateAndEncode(chainId, root, index);
    }

    internal static void AppendWithdrawals(
        uint chainId, ulong batchNumber, UInt256 root, IReadOnlyList<FinalizedWithdrawalProof> withdrawals,
        Func<UInt256, byte[]> key, List<(byte[] Key, byte[] Bytes)> writes, CancellationToken cancellationToken)
        => Append(withdrawals, root, key, writes, cancellationToken, (proof, index) =>
        {
            if (proof.BatchNumber != batchNumber)
                throw new InvalidDataException("Withdrawal proof does not belong to the finalized batch");
            return proof.ValidateAndEncode(chainId, root, index);
        });

    private static void Append<T>(
        IReadOnlyList<T> items, UInt256 root, Func<UInt256, byte[]> key,
        List<(byte[] Key, byte[] Bytes)> writes, CancellationToken cancellationToken,
        Func<T, int, (UInt256 Leaf, byte[] Bytes)> verify) where T : class
    {
        var leaves = new UInt256[items.Count];
        var seen = leaves.Length > 1 ? new HashSet<UInt256>(leaves.Length) : null;
        for (var i = 0; i < leaves.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (leaf, bytes) = verify(items[i] ?? throw new InvalidDataException("Missing finalized proof"), i);
            if (seen is not null && !seen.Add(leaf)) throw new InvalidDataException("Duplicate finalized proof leaf");
            leaves[i] = leaf;
            writes.Add((key(leaf), bytes));
        }
        // Valid individual paths do not establish that the caller supplied every leaf.
        if (!MerkleTree.ComputeRoot(leaves).Equals(root))
            throw new InvalidDataException("Finalized proof set does not reconstruct its complete batch root");
    }
}
