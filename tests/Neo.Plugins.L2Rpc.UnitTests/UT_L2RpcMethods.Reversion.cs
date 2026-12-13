using Neo.L2.Messaging;
using Neo.L2.Persistence;

namespace Neo.Plugins.L2Rpc.UnitTests;

public partial class UT_L2RpcMethods
{
    private static void RevertRange(InMemoryL2RpcStore store, ulong first, ulong last) =>
        ((ISettlementProjection)store).RevertBatches(1001, first, last, [], []);

    [TestMethod]
    public void RpcReversion_RocksDbReplacementRemovesMarkerOnlyAfterCommit()
    {
        var folder = Directory.CreateTempSubdirectory("neo-rpc-reversion-");
        var old = SampleBatch(ulong.MaxValue);
        var next = old with { TxRoot = new UInt256(), Proof = new byte[] { 9, 8, 7 } };
        try
        {
            using (var rocks = new RocksDbKeyValueStore(folder.FullName))
            using (var store = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, rocks, ownsProofs: false))
            {
                store.AddBatch(old, BatchStatus.Finalized);
                RevertRange(store, ulong.MaxValue, ulong.MaxValue);
                Assert.IsEmpty(rocks.EnumeratePrefixKeys([0x03]));
                Assert.AreEqual(1, rocks.EnumeratePrefixKeys([0x06]).Count());
            }
            using (var rocks = new RocksDbKeyValueStore(folder.FullName))
            using (var store = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, rocks, ownsProofs: false))
            {
                Assert.AreEqual(BatchStatus.Reverted, store.GetBatchStatus(ulong.MaxValue));
                Assert.IsNull(store.GetLatestBatchNumber());
                Assert.IsNull(store.GetBatch(ulong.MaxValue));
                store.AddBatch(next, BatchStatus.Finalized);
                Assert.IsEmpty(rocks.EnumeratePrefixKeys([0x06]));
            }
            using var persisted = RocksDbKeyValueStore.OpenReadOnly(folder.FullName);
            using var reopened = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, persisted, ownsProofs: false);
            Assert.AreEqual(BatchStatus.Finalized, reopened.GetBatchStatus(ulong.MaxValue));
            Assert.AreEqual(next, reopened.GetBatch(ulong.MaxValue));
            Assert.AreEqual(ulong.MaxValue, reopened.GetLatestBatchNumber());
        }
        finally { folder.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow(BatchStatus.Finalized)]
    [DataRow(BatchStatus.Pending)]
    [DataRow(BatchStatus.Challengeable)]
    public void RpcReversion_RemovesContentsButKeepsObservedStatusAcrossReopen(BatchStatus status)
    {
        using var backing = new InMemoryKeyValueStore();
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, backing);
        var first = SampleBatch(1);
        var last = SampleBatch(3) with { PostStateRoot = new UInt256() };
        store.AddBatch(first, BatchStatus.Finalized);
        store.AddBatch(last, status);
        RevertRange(store, 2, 3);
        RevertRange(store, 2, 3);
        using var reopened = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, backing);
        foreach (var current in new[] { store, reopened })
        {
            Assert.AreEqual(BatchStatus.Reverted, current.GetBatchStatus(3));
            Assert.AreEqual(BatchStatus.Unknown, current.GetBatchStatus(2));
            Assert.AreEqual(1UL, current.GetLatestBatchNumber());
            Assert.AreEqual(first.PostStateRoot, current.GetLatestStateRoot());
            Assert.IsNull(current.GetBatch(3));
            Assert.IsFalse(current.TryGetStateRootAtBatch(3, out _));
            current.Finalize(3);
            Assert.AreEqual(BatchStatus.Reverted, current.GetBatchStatus(3));
        }
        Assert.AreEqual(1, backing.EnumeratePrefixKeys([0x03]).Count());
        var replacement = SampleBatch(3) with { TxRoot = new UInt256() };
        reopened.AddBatch(replacement, BatchStatus.Pending);
        reopened.Finalize(3);
        using var restored = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, backing);
        Assert.AreEqual(BatchStatus.Finalized, restored.GetBatchStatus(3));
        Assert.AreEqual(replacement, restored.GetBatch(3));
        Assert.AreEqual(3UL, restored.GetLatestBatchNumber());
        Assert.AreEqual(replacement.PostStateRoot, restored.GetLatestStateRoot());
    }

    [TestMethod]
    public void RpcReversion_StaleWritersCannotRemoveAReversionOrAReplacement()
    {
        using var backing = new InMemoryKeyValueStore();
        using var writer = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, backing);
        using var empty = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, backing);
        var batch = SampleBatch(1);
        writer.AddBatch(batch, BatchStatus.Finalized);
        RevertRange(writer, 1, 1);
        Assert.ThrowsExactly<InvalidOperationException>(() => empty.AddBatch(batch, BatchStatus.Finalized));
        using var stale = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, backing);
        var replacement = batch with { TxRoot = new UInt256() };
        writer.AddBatch(replacement, BatchStatus.Finalized);
        Assert.ThrowsExactly<InvalidOperationException>(() => stale.AddBatch(batch, BatchStatus.Pending));
        RevertRange(writer, 1, 1);
        Assert.ThrowsExactly<InvalidOperationException>(() => stale.AddBatch(batch, BatchStatus.Pending));
        using var restored = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, backing);
        Assert.AreEqual(BatchStatus.Reverted, restored.GetBatchStatus(1));
        restored.AddBatch(batch, BatchStatus.Finalized);
        Assert.AreEqual(batch, restored.GetBatch(1));
    }

    [TestMethod]
    [DataRow("length")]
    [DataRow("key")]
    [DataRow("chain")]
    [DataRow("overlap")]
    public void RpcReversion_InvalidMarkerStopsRecovery(string mode)
    {
        using var backing = new InMemoryKeyValueStore();
        using var writer = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, backing);
        writer.AddBatch(SampleBatch(1), BatchStatus.Finalized);
        var record = backing.EnumeratePrefix([0x03]).Single();
        RevertRange(writer, 1, 1);
        var marker = backing.EnumeratePrefix([0x06]).Single();
        if (mode == "length") backing.Put(marker.Key, marker.Value[..^1]);
        if (mode == "key") backing.Put(marker.Key[..^1], marker.Value);
        if (mode == "overlap") backing.Put(record.Key, record.Value);
        Assert.ThrowsExactly<InvalidDataException>(() =>
            new InMemoryL2RpcStore(mode == "chain" ? 2002u : 1001u, SecurityLevel.Settled, backing));
    }

    [TestMethod]
    [DataRow(BatchStatus.Unknown)]
    [DataRow(BatchStatus.Reverted)]
    public void RpcReversion_InactiveStatusCannotBeFinalizedByHeight(BatchStatus inactive)
    {
        using var backing = new InMemoryKeyValueStore();
        using var store = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, backing);
        store.AddBatch(SampleBatch(1), BatchStatus.Finalized);
        store.AddBatch(SampleBatch(2), BatchStatus.Pending);
        store.AddBatch(SampleBatch(2), inactive);
        using var reopened = new InMemoryL2RpcStore(1001, SecurityLevel.Settled, backing);
        foreach (var current in new[] { store, reopened })
        {
            current.Finalize(2);
            Assert.AreEqual(inactive, current.GetBatchStatus(2));
            Assert.AreEqual(1UL, current.GetLatestBatchNumber());
            Assert.IsNull(current.GetBatch(2));
            Assert.IsFalse(current.TryGetStateRootAtBatch(2, out _));
        }
    }
}
