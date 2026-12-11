using Neo.L2;
using Neo.L2.Explore.Commands;

namespace Neo.L2.Explore.UnitTests;

[TestClass]
public class UT_Domain5_AuditRegressions
{
    [TestMethod]
    public async Task AuditAndTail_RejectInvalidPositionalArg_AndAuditRejectsZeroPairs()
    {
        var stub = new StubBackedClient(1099);
        stub.Store.AddBatch(BatchFactory.Continuous(1099, 0, null), BatchStatus.Finalized);

        Assert.AreEqual(1, await AuditCommand.RunAsync(
            ["abc", "--endpoint", "http://127.0.0.1:10332", "--chain-id", "1099"], stub.Factory));
        Assert.AreEqual(1, await TailCommand.RunAsync(
            ["abc", "--endpoint", "http://127.0.0.1:10332", "--chain-id", "1099"], stub.Factory));

        // Only 1 batch (batch #0) -> checkedPairs == 0 -> must fail (exit 2), not silently pass
        Assert.AreEqual(2, await AuditCommand.RunAsync(
            ["--endpoint", "http://127.0.0.1:10332", "--chain-id", "1099"], stub.Factory));
    }

    [TestMethod]
    public void RedactEndpoint_StripsCredentialsAndQueryApiKeys()
    {
        var redacted = CommonArgs.RedactEndpoint("https://user:secret@rpc.example.com:8443/v2/api-key?key=secret#frag");
        Assert.AreEqual("https://rpc.example.com:8443/", redacted);
    }

    [TestMethod]
    public async Task Main_CatchesNonRpcExceptionAndReturnsNonZero()
    {
        var rc = await Neo.L2.Explore.Program.Main(["label", "--endpoint", "not-a-valid-uri", "--chain-id", "1099"]);
        Assert.AreEqual(1, rc);
    }
}
