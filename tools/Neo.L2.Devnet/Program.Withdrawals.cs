using System.Numerics;
using Neo.L2.Bridge;
using Neo.L2.Messaging;
using Neo.L2.State;
using Neo.Plugins.L2Rpc;

namespace Neo.L2.Devnet;

internal static partial class Program
{
    internal static WithdrawalRequest CreateWithdrawal(uint chainId, ulong number, bool legacy = false) => new()
    {
        ChainId = chainId,
        EmittingContract = legacy ? UInt160.Zero : Neo.SmartContract.Native.NativeContract.L2Bridge.Hash,
        L2Sender = Alice,
        L1Recipient = Bob,
        L2Asset = GasL2,
        L1Asset = GasL1,
        Amount = 10_000 * (BigInteger)number,
        Nonce = number,
    };

    // The demo burns once in the inbox transition. None of the built-in transactions
    // emits a withdrawal. Stop before DA publication if that execution model changes.
    internal static FinalizedWithdrawalProof SealDemoWithdrawal(
        WithdrawalProcessor bridge, ulong number, UInt256 transactionWithdrawalRoot)
    {
        if (!transactionWithdrawalRoot.Equals(UInt256.Zero))
            throw new InvalidDataException($"Unexpected transaction withdrawal in devnet batch {number}.");
        var (root, tree) = bridge.SealBatch();
        if (tree.Count != 1)
            throw new InvalidDataException($"Expected exactly one bridge withdrawal in devnet batch {number}.");
        var request = tree.GetWithdrawal(0);
        if (request != CreateWithdrawal(bridge.LocalChainId, number))
            throw new InvalidDataException($"Unexpected bridge withdrawal in devnet batch {number}.");

        var proof = new FinalizedWithdrawalProof
        {
            ChainId = bridge.LocalChainId,
            BatchNumber = number,
            Withdrawal = request,
            LeafHash = root,
            WithdrawalRoot = root,
            Proof = MerkleProofSerializer.Encode(tree.GetProof(0)),
        };
        proof.Validate(bridge.LocalChainId);
        return proof;
    }

    private static FinalizedWithdrawalProof RebuildWithdrawal(L2BatchCommitment batch)
    {
        var withdrawal = CreateWithdrawal(batch.ChainId, batch.BatchNumber);
        var leaf = MessageHasher.HashWithdrawal(withdrawal);
        if (!leaf.Equals(batch.WithdrawalRoot))
            throw new InvalidDataException($"Unexpected withdrawal root for devnet batch {batch.BatchNumber}.");
        var tree = new MerkleTree([leaf]);
        return new FinalizedWithdrawalProof
        {
            ChainId = batch.ChainId,
            BatchNumber = batch.BatchNumber,
            Withdrawal = withdrawal,
            LeafHash = leaf,
            WithdrawalRoot = batch.WithdrawalRoot,
            Proof = MerkleProofSerializer.Encode(tree.GetProof(0)),
        };
    }

    private sealed class WithdrawalHistory
    {
        private ulong _legacyCount;
        private long _published;
        private readonly List<ulong> _missing = new();

        internal void Check(InMemoryL2RpcStore rpc, L2BatchCommitment batch, BatchStatus status)
        {
            var stored = rpc.GetWithdrawalProof(batch.WithdrawalRoot);
            // Early previews used a zero emitter, including the first one-block format.
            // Only an exact historical prefix is recognized and it has no claimable proofs.
            if (_legacyCount + 1 == batch.BatchNumber && !stored.HasValue &&
                (status == BatchStatus.Finalized || IsLegacyBatch(batch)) &&
                MessageHasher.HashWithdrawal(CreateWithdrawal(batch.ChainId, batch.BatchNumber, legacy: true))
                    .Equals(batch.WithdrawalRoot))
            {
                _legacyCount++;
                return;
            }

            var proof = RebuildWithdrawal(batch);
            if (stored.HasValue)
            {
                if (status != BatchStatus.Finalized || !proof.Proof.Span.SequenceEqual(stored.Value.Span))
                    throw new InvalidDataException($"Unexpected withdrawal proof for devnet batch {batch.BatchNumber}.");
                _published++;
            }
            else if (status == BatchStatus.Finalized)
                _missing.Add(batch.BatchNumber);
        }

        internal void CheckIndex(InMemoryL2RpcStore rpc)
        {
            if (_published != rpc.CountWithdrawalProofs())
                throw new InvalidDataException("The devnet withdrawal proof index contains records outside finalized history.");
            if (_legacyCount != 0)
                Console.WriteLine($"[persist] {_legacyCount} legacy zero-emitter withdrawal(s) verified for history only");
        }

        internal void Recovered(ulong number)
        {
            if (number > _legacyCount) _missing.Add(number);
        }

        internal async Task RestoreAsync(InMemoryL2RpcStore rpc, bool verifyOnly)
        {
            if (_missing.Count == 0) return;
            if (verifyOnly)
            {
                Console.WriteLine($"[persist] {_missing.Count} missing withdrawal proof(s) will be restored on append.");
                return;
            }
            foreach (var number in _missing)
                await PublishWithdrawalAsync(rpc, RebuildWithdrawal(rpc.GetBatch(number)!));
            Console.WriteLine($"[persist] restored {_missing.Count} finalized withdrawal proof(s)");
        }
    }

    private static async Task PublishWithdrawalAsync(InMemoryL2RpcStore rpc, FinalizedWithdrawalProof proof)
    {
        if (rpc.GetBatchStatus(proof.BatchNumber) != BatchStatus.Finalized ||
            rpc.GetBatch(proof.BatchNumber)?.WithdrawalRoot != proof.WithdrawalRoot)
            throw new InvalidDataException($"Withdrawal is not bound to finalized devnet batch {proof.BatchNumber}.");
        await rpc.PublishWithdrawalProofAsync(proof);
    }
}
