using Neo.L2.Persistence;

namespace Neo.Plugins.L2Rpc.UnitTests;

[TestClass]
public class UT_Domain4_AuditRegressions
{
    private static L2BatchCommitment MakeBatch(ulong batchNumber, UInt256 postStateRoot) => new()
    {
        ChainId = 1001,
        BatchNumber = batchNumber,
        FirstBlock = batchNumber,
        LastBlock = batchNumber,
        PreStateRoot = UInt256.Zero,
        PostStateRoot = postStateRoot,
        TxRoot = UInt256.Zero,
        ReceiptRoot = UInt256.Zero,
        WithdrawalRoot = UInt256.Zero,
        L2ToL1MessageRoot = UInt256.Zero,
        L2ToL2MessageRoot = UInt256.Zero,
        DACommitment = UInt256.Zero,
        PublicInputHash = UInt256.Zero,
        ProofType = ProofType.Multisig,
        Proof = new byte[] { 0x01 },
    };

    [TestMethod]
    public void InMemoryL2RpcStore_AddBatch_RejectsModifyingOrDowngradingFinalizedBatch()
    {
        using var kv = new InMemoryKeyValueStore();
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Optimistic, kv, ownsProofs: false);
        var b1 = MakeBatch(1, UInt256.Parse("0x" + new string('1', 64)));
        store.AddBatch(b1, BatchStatus.Finalized);

        // Idempotent finalized re-add succeeds
        store.AddBatch(b1, BatchStatus.Finalized);

        // Downgrading status fails
        Assert.ThrowsExactly<InvalidOperationException>(() => store.AddBatch(b1, BatchStatus.Pending));

        // Conflicting commitment fails even with Finalized
        var conflicting = MakeBatch(1, UInt256.Parse("0x" + new string('2', 64)));
        Assert.ThrowsExactly<InvalidOperationException>(() => store.AddBatch(conflicting, BatchStatus.Finalized));
    }
}
