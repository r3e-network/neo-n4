using System.Numerics;
using Neo.L2.Persistence;

namespace Neo.L2.Faucet.Cli.UnitTests;

[TestClass]
public class UT_Domain5_AuditRegressions
{
    private static readonly UInt160 Recipient = UInt160.Parse("0x" + new string('1', 40));
    private static readonly UInt160 AssetA = UInt160.Parse("0x" + new string('2', 40));
    private static readonly UInt160 AssetB = UInt160.Parse("0x" + new string('3', 40));
    private static readonly UInt160 Bridge = UInt160.Parse("0x" + new string('4', 40));

    [TestMethod]
    public void FaucetJournal_IsolatesByChainAndAsset()
    {
        using var store = new InMemoryKeyValueStore();
        var journal = new FaucetJournal(store);
        journal.RecordDrip(1001, AssetA, Recipient, 1_700_000_000UL, 100);
        journal.RecordDrip(1002, AssetA, Recipient, 1_700_000_000UL, 200);
        journal.RecordDrip(1001, AssetB, Recipient, 1_700_000_000UL, 300);

        Assert.AreEqual(new BigInteger(100), journal.Get(1001, AssetA, Recipient)!.TotalDripped);
        Assert.AreEqual(new BigInteger(200), journal.Get(1002, AssetA, Recipient)!.TotalDripped);
        Assert.AreEqual(new BigInteger(300), journal.Get(1001, AssetB, Recipient)!.TotalDripped);
    }

    [TestMethod]
    public void DripAndStatus_RejectOversizedCapsAndMissingJournalDir()
    {
        var tooLarge = (BigInteger.One << 128).ToString();
        Assert.AreEqual(1, DripCommand.Run([
            "--bridge", Bridge.ToString(),
            "--asset", AssetA.ToString(),
            "--recipient", Recipient.ToString(),
            "--target-chain", "1001",
            "--max-per-drip", tooLarge,
        ]));

        var missingDir = Path.Combine(Path.GetTempPath(), "neo-n4-missing-journal-" + Guid.NewGuid().ToString("N"));
        Assert.AreEqual(1, StatusCommand.Run(["--recipient", Recipient.ToString(), "--journal", missingDir]));
        Assert.IsFalse(Directory.Exists(missingDir), "status command must not create missing journal directory");
    }
}
