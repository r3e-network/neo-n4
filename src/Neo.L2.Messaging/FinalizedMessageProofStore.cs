using Neo.L2.Persistence;

namespace Neo.L2.Messaging;

/// <summary>Retracts finalized message proofs when L1 governance reverts their source batches.</summary>
/// <remarks>See doc.md §10.2 and §15.1.</remarks>
public interface IRevertibleMessageProofSink : IFinalizedMessageProofSink
{
    /// <summary>Remove the exact proofs regenerated from quarantined artifacts, ignoring absent records.</summary>
    void RevertMessageProofs(uint chainId, IReadOnlyList<FinalizedMessageProof> proofs);
}

internal static class FinalizedMessageProofStore
{
    internal static void Publish(IL2KeyValueStore store, UInt256 leaf, ReadOnlySpan<byte> proof)
    {
        var key = leaf.GetSpan();
        if (!store.TryPut(key, proof)
            && (store.Get(key) is not { } existing || !proof.SequenceEqual(existing)))
            throw new InvalidDataException("Finalized message proof conflicts with the immutable stored proof");
    }

    internal static void PublishBatch(
        IL2KeyValueStore store, Lock gate, uint chainId, ulong number, UInt256 root,
        IReadOnlyList<FinalizedMessageProof> proofs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(proofs);
        if (chainId == 0 || number == 0)
            throw new InvalidDataException("Invalid finalized message batch identity");
        var expected = new UInt256(root.GetSpan());
        var count = proofs.Count;
        if (count == 0)
        {
            if (!expected.Equals(UInt256.Zero)) throw new InvalidDataException("Missing finalized message proofs");
            return;
        }
        if (count == 1)
        {
            // A single leaf is its own root. A valid path from a larger tree is insufficient.
            var (leaf, bytes) = FinalizedProofBatch.VerifyMessage(chainId, number, expected, proofs[0], 0);
            if (!expected.Equals(leaf)) throw new InvalidDataException("Incomplete finalized message proof set");
            lock (gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Publish(store, leaf, bytes);
            }
            return;
        }
        var writes = new List<(byte[] Key, byte[] Bytes)>(count);
        FinalizedProofBatch.AppendMessages(chainId, number, expected, proofs,
            static leaf => leaf.GetSpan().ToArray(), writes, cancellationToken);
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (store is not IAtomicL2KeyValueStore atomic)
                throw new InvalidOperationException("Publishing multiple router proofs requires an atomic store");
            FinalizedProofBatch.Commit(atomic, writes, cancellationToken);
        }
    }

    internal static void Revert(IL2KeyValueStore store, uint chainId, IReadOnlyList<FinalizedMessageProof> proofs)
    {
        ArgumentNullException.ThrowIfNull(proofs);
        var conditions = new List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?)>();
        var deletions = new List<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>?)>();
        foreach (var proof in proofs)
        {
            var (leaf, bytes) = proof.ValidateAndEncode(chainId);
            var key = leaf.GetSpan().ToArray();
            var stored = store.Get(key);
            if (stored is null)
            {
                // Include the absence in the transaction so a concurrent repair cannot
                // survive a rollback that has already inspected this key.
                conditions.Add((key, null));
                continue;
            }
            if (!bytes.AsSpan().SequenceEqual(stored))
                throw new InvalidDataException("Router proof conflicts with the quarantined artifact");
            conditions.Add((key, stored));
            deletions.Add((key, null));
        }
        if (conditions.Count == 0) return;
        if (store is not IAtomicL2KeyValueStore atomic || !atomic.CompareExchangeBatch(conditions, deletions))
            throw new InvalidOperationException("Could not atomically retract the finalized message proofs");
    }
}
