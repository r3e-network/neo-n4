namespace Neo.L2.Messaging.UnitTests;

[TestClass]
public class UT_Messaging_Metrics
{
    private static CrossChainMessage Mk(uint targetChain, ulong nonce) => MessageBuilder.Build(
        1001, targetChain, nonce,
        UInt160.Parse("0x" + new string('1', 40)), UInt160.Parse("0x" + new string('2', 40)),
        MessageType.Call, new byte[] { (byte)nonce });

    [TestMethod]
    public void Outbox_Add_IncrementsMessagesEmitted_AcrossDestinations()
    {
        var metrics = new InMemoryMetrics();
        var outbox = new L2Outbox(metrics);

        outbox.Add(Mk(0, 1));     // L2 → L1
        outbox.Add(Mk(0, 2));     // L2 → L1
        outbox.Add(Mk(1002, 3));  // L2 → L2

        Assert.AreEqual(3, metrics.GetCounter(MetricNames.MessagesEmitted));
        Assert.AreEqual(2, outbox.L2ToL1Count);
        Assert.AreEqual(1, outbox.L2ToL2Count);
    }

    [TestMethod]
    public void Outbox_DefaultsToNoOp_WhenNoMetrics()
    {
        var outbox = new L2Outbox();
        outbox.Add(Mk(0, 1));
        // no-throw
    }
}
