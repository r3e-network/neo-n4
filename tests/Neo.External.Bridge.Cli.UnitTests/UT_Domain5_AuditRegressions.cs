using Neo.External.Bridge.Cli.Commands;

namespace Neo.External.Bridge.Cli.UnitTests;

[TestClass]
public class UT_Domain5_AuditRegressions
{
    private static readonly string ValidPub = "02" + new string('1', 64);
    private static readonly string ValidAddr = "0x" + new string('1', 40);

    [TestMethod]
    public void DeployBundle_RejectsZeroHashesAndZeroEthRouterAndInvalidHexWhitespace()
    {
        var zero = UInt160.Zero.ToString();
        var nonZero = "0x" + new string('2', 40);

        Assert.AreEqual(1, DeployBundleCommand.Run([
            "--external-chain-id", "0xE0000001",
            "--verifier", zero, "--registry", nonZero, "--escrow", nonZero,
            "--eth-router", ValidAddr, "--threshold", "1",
            "--committee-blob", ValidPub, "--eth-addresses", ValidAddr,
        ]));

        Assert.AreEqual(1, DeployBundleCommand.Run([
            "--external-chain-id", "0xE0000001",
            "--verifier", nonZero, "--registry", nonZero, "--escrow", nonZero,
            "--eth-router", "0x" + new string('0', 40), "--threshold", "1",
            "--committee-blob", ValidPub, "--eth-addresses", ValidAddr,
        ]));

        // Leading whitespace inside hex byte must be rejected
        Assert.AreEqual(1, DeployBundleCommand.Run([
            "--external-chain-id", "0xE0000001",
            "--verifier", nonZero, "--registry", nonZero, "--escrow", nonZero,
            "--eth-router", "0x 2" + new string('1', 38), "--threshold", "1",
            "--committee-blob", ValidPub, "--eth-addresses", ValidAddr,
        ]));
    }
}
