namespace Neo.Plugins.L2Metrics.UnitTests;

[TestClass]
public class UT_Domain4_AuditRegressions
{
    [TestMethod]
    public void WithCallbacks_ThrowWhenServerIsRunning_AndAllowedAfterStop()
    {
        using var plugin = new L2MetricsPlugin();
        plugin.Start(portOverride: 0);

        Assert.ThrowsExactly<InvalidOperationException>(() => plugin.WithReadinessCheck(() => true));
        Assert.ThrowsExactly<InvalidOperationException>(() => plugin.WithHealthProbe(() => "{}"));
        Assert.ThrowsExactly<InvalidOperationException>(() => plugin.WithOperatorStatus(() => "{}"));

        plugin.Stop();
        plugin.WithReadinessCheck(() => true);
        plugin.WithHealthProbe(() => "{}");
        plugin.WithOperatorStatus(() => "{}");
        Assert.IsTrue(plugin.HasReadinessCheck);
        Assert.IsTrue(plugin.HasHealthProbe);
        Assert.IsTrue(plugin.HasOperatorStatus);
    }
}
