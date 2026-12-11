namespace Neo.L2.Devnet.UnitTests;

[TestClass]
public class UT_Domain5_AuditRegressions
{
    [TestMethod]
    public void DevnetLabelOverrides_BadFieldTypeDoesNotDiscardValidFields()
    {
        var path = Path.Combine(Path.GetTempPath(), $"neo-n4-devnet-dom5-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                {
                  "securityLevel": "Validity",
                  "daMode": 123,
                  "sequencerModel": null,
                  "proofType": "Zk"
                }
                """);
            var overrides = DevnetLabelOverrides.ReadFromConfig(path);
            Assert.AreEqual(SecurityLevel.Validity, overrides.SecurityLevel);
            Assert.AreEqual(ProofType.Zk, overrides.ProofKind);
            Assert.AreEqual(DAMode.NeoFS, overrides.DAMode);
            Assert.AreEqual(SequencerModel.DbftCommittee, overrides.Sequencer);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
