using Microsoft.Extensions.Configuration;
using Neo.Wallets;
using Neo.L2.TestInfra;

namespace Neo.Plugins.L2Settlement.UnitTests;

/// <summary>
/// Tests for <see cref="L2SettlementSettings.From"/>. The .From method validates
/// ProofType + ChainId at parse time so a misconfigured plugin fails at load
/// rather than later at SubmitNextAsync. Without these pins, a refactor that
/// drops a default or skips a validator surfaces only when the first batch
/// hits the broken setting.
/// </summary>
[TestClass]
public class UT_L2SettlementSettings
{
    private static IConfigurationSection BuildSection(params (string Key, string? Value)[] entries)
    {
        var dict = entries.ToDictionary(e => "Settlement:" + e.Key, e => e.Value);
        var root = new ConfigurationBuilder().AddInMemoryCollection(dict!).Build();
        return root.GetSection("Settlement");
    }

    [TestMethod]
    public void From_EmptyConfig_HasExpectedDefaults()
    {
        var s = L2SettlementSettings.From(BuildSection());
        Assert.AreEqual(0u, s.ChainId, "missing ChainId reads as 0 (no validation since unset is legal in test mode)");
        Assert.AreEqual("", s.L1RpcEndpoint, "production RPC must not have an implicit endpoint fallback");
        Assert.IsNull(s.ExpectedNetwork, "production network magic must be explicit");
        Assert.AreEqual("", s.SettlementManagerHash);
        Assert.AreEqual("", s.ForcedInclusionHash);
        Assert.AreEqual((byte)1, s.ProofType, "default ProofType is 1 = Multisig");
        Assert.IsTrue(s.Enabled, "default Enabled is true");
    }

    [TestMethod]
    public void From_ExplicitChainIdZero_RejectedByValidator()
    {
        // Distinguishes "missing ChainId" (default 0, accepted) from "explicitly set
        // to 0" (operator misconfig, rejected). The L1 sentinel rule: chainId 0 is
        // reserved for L1 routing.
        Assert.ThrowsExactly<InvalidDataException>(
            () => L2SettlementSettings.From(BuildSection(("ChainId", "0"))));
    }

    [TestMethod]
    public void From_NonZeroChainId_AcceptedAndStored()
    {
        var s = L2SettlementSettings.From(BuildSection(("ChainId", "1001")));
        Assert.AreEqual(1001u, s.ChainId);
    }

    [TestMethod]
    public void From_InvalidProofTypeByte_Rejected()
    {
        // ProofTypeExtensions.Resolve runs at parse time. Without this pin a
        // misconfigured ProofType byte would only surface later at the prover.
        Assert.ThrowsExactly<InvalidDataException>(
            () => L2SettlementSettings.From(BuildSection(("ProofType", "99"))));
    }

    [TestMethod]
    public void From_ValidProofTypeByte_StoredVerbatim()
    {
        var s = L2SettlementSettings.From(BuildSection(("ProofType", "2")));
        Assert.AreEqual((byte)2, s.ProofType, "ProofType=2 = Optimistic");
    }

    [TestMethod]
    public void From_RespectsExplicitL1RpcEndpoint()
    {
        var s = L2SettlementSettings.From(BuildSection(("L1RpcEndpoint", "http://example.invalid:9999")));
        Assert.AreEqual("http://example.invalid:9999", s.L1RpcEndpoint);
    }

    [TestMethod]
    public void From_RespectsExplicitProductionFields()
    {
        var forcedInclusionHash = "0x" + new string('2', 40);
        var s = L2SettlementSettings.From(BuildSection(
            ("ExpectedNetwork", "860833102"),
            ("ForcedInclusionHash", forcedInclusionHash)));

        Assert.AreEqual(860833102u, s.ExpectedNetwork);
        Assert.AreEqual(forcedInclusionHash, s.ForcedInclusionHash);
    }

    [TestMethod]
    [DataRow("Wif")]
    [DataRow("SignerWif")]
    [DataRow("OperatorWif")]
    [DataRow("PrivateKey")]
    public void From_PrivateSigningMaterial_RejectedWithoutEchoingSecret(string key)
    {
        const string secret = "this-value-must-never-appear-in-an-error";
        var exception = Assert.ThrowsExactly<InvalidDataException>(
            () => L2SettlementSettings.From(BuildSection((key, secret))));

        Assert.IsFalse(exception.Message.Contains(secret, StringComparison.Ordinal));
        StringAssert.Contains(exception.Message, "INeoTransactionSigner");
    }

    [TestMethod]
    public void ValidateProduction_ValidSettings_ReturnsCanonicalValues()
    {
        var settings = ValidProductionSettings();

        var validated = settings.ValidateProduction();

        Assert.AreEqual(1001u, validated.ChainId);
        Assert.AreEqual(new Uri("https://l1.example.invalid:10331/rpc"), validated.RpcEndpoint);
        Assert.AreEqual(860833102u, validated.ExpectedNetwork);
        Assert.AreEqual(UInt160.Parse(settings.SettlementManagerHash), validated.SettlementManagerHash);
        Assert.AreEqual(UInt160.Parse(settings.ForcedInclusionHash), validated.ForcedInclusionHash);
    }

    [TestMethod]
    public void ValidateProduction_MissingChainId_Rejected()
    {
        var settings = ValidProductionSettings(chainId: 0);
        Assert.ThrowsExactly<InvalidDataException>(() => settings.ValidateProduction());
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("localhost:10332")]
    [DataRow("file:///tmp/neo-rpc")]
    public void ValidateProduction_MissingOrInvalidEndpoint_Rejected(string endpoint)
    {
        var settings = ValidProductionSettings(endpoint: endpoint);
        Assert.ThrowsExactly<InvalidDataException>(() => settings.ValidateProduction());
    }

    [TestMethod]
    public void ValidateProduction_MissingExpectedNetwork_Rejected()
    {
        var settings = ValidProductionSettings(expectedNetwork: null);
        Assert.ThrowsExactly<InvalidDataException>(() => settings.ValidateProduction());
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("not-a-hash")]
    [DataRow("0x0000000000000000000000000000000000000000")]
    public void ValidateProduction_MissingInvalidOrZeroSettlementHash_Rejected(string hash)
    {
        var settings = ValidProductionSettings(settlementManagerHash: hash);
        Assert.ThrowsExactly<InvalidDataException>(() => settings.ValidateProduction());
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("not-a-hash")]
    [DataRow("0x0000000000000000000000000000000000000000")]
    public void ValidateProduction_MissingInvalidOrZeroForcedInclusionHash_Rejected(string hash)
    {
        var settings = ValidProductionSettings(forcedInclusionHash: hash);
        Assert.ThrowsExactly<InvalidDataException>(() => settings.ValidateProduction());
    }

    [TestMethod]
    public void ValidateProduction_ContractHashesMustBeDistinct()
    {
        var hash = "0x" + new string('1', 40);
        var settings = ValidProductionSettings(
            settlementManagerHash: hash,
            sharedBridgeHash: hash);

        Assert.ThrowsExactly<InvalidDataException>(() => settings.ValidateProduction());
    }

    [TestMethod]
    public void ValidateProduction_RollupHub_AllowsSameSettlementAndForcedInclusionHash()
    {
        var hubHash = "0x" + new string('1', 40);
        var bridgeHash = "0x" + new string('2', 40);
        var settings = ValidProductionSettings(
            settlementManagerHash: hubHash,
            forcedInclusionHash: hubHash,
            sharedBridgeHash: bridgeHash,
            messageRouterHash: bridgeHash);

        var config = settings.ValidateProduction();
        Assert.AreEqual(UInt160.Parse(hubHash), config.SettlementManagerHash);
        Assert.AreEqual(UInt160.Parse(hubHash), config.ForcedInclusionHash);
        Assert.AreEqual(UInt160.Parse(bridgeHash), config.SharedBridgeHash);
        Assert.AreEqual(UInt160.Parse(bridgeHash), config.MessageRouterHash);
    }

    [TestMethod]
    public void From_RespectsExplicitEnabledFlag()
    {
        var s = L2SettlementSettings.From(BuildSection(("Enabled", "false")));
        Assert.IsFalse(s.Enabled);
    }

    [TestMethod]
    public void From_ParsesDeploymentHeights()
    {
        var s = L2SettlementSettings.From(BuildSection(
            ("ForcedInclusionDeploymentHeight", "17729309"),
            ("SharedBridgeDeploymentHeight", "17729307"),
            ("MessageRouterDeploymentHeight", "17729303")));
        Assert.AreEqual(17729309u, s.ForcedInclusionDeploymentHeight);
        Assert.AreEqual(17729307u, s.SharedBridgeDeploymentHeight);
        Assert.AreEqual(17729303u, s.MessageRouterDeploymentHeight);
    }

    [TestMethod]
    public void From_DeploymentHeightsDefaultToZero()
    {
        var s = L2SettlementSettings.From(BuildSection());
        Assert.AreEqual(0u, s.ForcedInclusionDeploymentHeight);
        Assert.AreEqual(0u, s.SharedBridgeDeploymentHeight);
        Assert.AreEqual(0u, s.MessageRouterDeploymentHeight);
        Assert.AreEqual(1u, s.L1FinalityDepth);
    }

    [TestMethod]
    public void From_ParsesL1FinalityDepth()
    {
        var s = L2SettlementSettings.From(BuildSection(("L1FinalityDepth", "3")));
        Assert.AreEqual(3u, s.L1FinalityDepth);
    }

    [TestMethod]
    public void FromPluginConfigFile_LoadsDeployReportShape()
    {
        var dir = Path.Combine(Path.GetTempPath(), "neo-n4-settlement-cfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "config.json");
            File.WriteAllText(path, """
                {
                  "PluginConfiguration": {
                    "ChainId": 20260716,
                    "L1RpcEndpoint": "https://n3seed1.ngd.network:20332/",
                    "ExpectedNetwork": 894710606,
                    "SettlementManagerHash": "0x11448868f1c14422506b9c2360051df34bcbbb51",
                    "ForcedInclusionHash": "0x962829ae28e7f89e5de4b4672b167c8ae2ba55a9",
                    "SharedBridgeHash": "0xf2f5114b83dd6fed4ddcac0ff9966fd22a77b241",
                    "MessageRouterHash": "0x3caf3c6e160b5aec2e07672dc37662b5998afe90",
                    "ProofType": 3,
                    "L1FinalityDepth": 1,
                    "ForcedInclusionDeploymentHeight": 17729309,
                    "SharedBridgeDeploymentHeight": 17729307,
                    "MessageRouterDeploymentHeight": 17729303,
                    "Enabled": true
                  }
                }
                """);

            var s = L2SettlementSettings.FromPluginConfigFile(path);
            Assert.AreEqual(20260716u, s.ChainId);
            Assert.AreEqual(894710606u, s.ExpectedNetwork);
            Assert.AreEqual((byte)ProofType.Zk, s.ProofType);
            Assert.AreEqual(17729309u, s.ForcedInclusionDeploymentHeight);
            Assert.AreEqual(17729307u, s.SharedBridgeDeploymentHeight);
            Assert.AreEqual(17729303u, s.MessageRouterDeploymentHeight);
            Assert.AreEqual(1u, s.L1FinalityDepth);
            var production = s.ValidateProduction();
            Assert.AreEqual(20260716u, production.ChainId);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void FromChainDirectory_PrefersTopLevelPluginConfig()
    {
        var dir = Path.Combine(Path.GetTempPath(), "neo-n4-settlement-chain-" + Guid.NewGuid().ToString("N"));
        var pluginDir = Path.Combine(dir, "Plugins", "Neo.Plugins.L2Settlement");
        Directory.CreateDirectory(pluginDir);
        try
        {
            File.WriteAllText(Path.Combine(pluginDir, "config.json"), """
                {
                  "PluginConfiguration": {
                    "ChainId": 1001,
                    "L1RpcEndpoint": "http://127.0.0.1:10332",
                    "ExpectedNetwork": 860833102,
                    "SettlementManagerHash": "0x1111111111111111111111111111111111111111",
                    "ForcedInclusionHash": "0x2222222222222222222222222222222222222222",
                    "ProofType": 1
                  }
                }
                """);

            var s = L2SettlementSettings.FromChainDirectory(dir);
            Assert.AreEqual(1001u, s.ChainId);
            Assert.AreEqual("http://127.0.0.1:10332", s.L1RpcEndpoint);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void FromPluginConfigFile_MissingFile_FailsClosed()
    {
        Assert.ThrowsExactly<FileNotFoundException>(
            () => L2SettlementSettings.FromPluginConfigFile(
                Path.Combine(Path.GetTempPath(), "missing-settlement-config-" + Guid.NewGuid().ToString("N") + ".json")));
    }

    [TestMethod]
    public void FromPluginConfigFile_RejectsPrivateKeyFields()
    {
        var dir = Path.Combine(Path.GetTempPath(), "neo-n4-settlement-wif-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "config.json");
            File.WriteAllText(path, """
                {
                  "PluginConfiguration": {
                    "ChainId": 1001,
                    "Wif": "Kxshouldnotbehere"
                  }
                }
                """);
            Assert.ThrowsExactly<InvalidDataException>(() => L2SettlementSettings.FromPluginConfigFile(path));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void FromChainDirectory_LiveDeployReport_RoundTripsHeightsAndProofType()
    {
        var reportPath = RepoRoot.LiveTestnetEvidence;
        if (!File.Exists(reportPath))
            Assert.Inconclusive($"repo evidence file not found at {reportPath}");

        var dir = Path.Combine(Path.GetTempPath(), "neo-n4-settlement-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "chain.config.json"), """
                {
                  "chainId": 20260716,
                  "proofType": "Zk",
                  "securityLevel": "Validity",
                  "daMode": "L1"
                }
                """);
            var report = NeoHubDeployReport.Load(reportPath);
            report.WriteOperatorArtifacts(dir);

            var s = L2SettlementSettings.FromChainDirectory(dir);
            Assert.AreEqual(20260716u, s.ChainId);
            Assert.AreEqual((byte)ProofType.Zk, s.ProofType);
            Assert.AreEqual(17729309u, s.ForcedInclusionDeploymentHeight);
            Assert.AreEqual(17729307u, s.SharedBridgeDeploymentHeight);
            Assert.AreEqual(17729303u, s.MessageRouterDeploymentHeight);
            Assert.AreEqual(1u, s.L1FinalityDepth);
            Assert.IsFalse(string.IsNullOrWhiteSpace(s.SharedBridgeHash));
            Assert.IsFalse(string.IsNullOrWhiteSpace(s.MessageRouterHash));
            _ = s.ValidateProduction();

            using var plugin = L2SettlementPlugin.CreateFromChainDirectory(dir);
            Assert.AreEqual(s.ChainId, plugin.Settings.ChainId);
            Assert.AreEqual(s.ProofType, plugin.Settings.ProofType);
            Assert.AreEqual(s.ForcedInclusionDeploymentHeight, plugin.Settings.ForcedInclusionDeploymentHeight);
            Assert.AreEqual(s.SettlementManagerHash, plugin.Settings.SettlementManagerHash);

            // Host L1-inbox composition: deposit / forced-inclusion / message-router.
            using var depositSource = L2SettlementPlugin.CreateDepositSourceFromChainDirectory(dir);
            Assert.AreEqual(s.ChainId, depositSource.ChainId);
            Assert.IsTrue(Directory.Exists(Path.Combine(
                dir, NeoHubDeployReport.RelativeSharedBridgeDepositEventStoreDir)));

            using var forcedSource = L2SettlementPlugin.CreateForcedInclusionSourceFromChainDirectory(dir);
            Assert.AreEqual(s.ChainId, forcedSource.ChainId);
            Assert.IsTrue(Directory.Exists(Path.Combine(
                dir, NeoHubDeployReport.RelativeForcedInclusionEventStoreDir)));

            using var messageRouter = L2SettlementPlugin.CreateMessageRouterFromChainDirectory(dir);
            Assert.IsTrue(Directory.Exists(Path.Combine(
                dir, NeoHubDeployReport.RelativeMessageRouterEventStoreDir)));
            Assert.IsTrue(Directory.Exists(Path.Combine(
                dir, NeoHubDeployReport.RelativeMessageRouterProofStoreDir)));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void L1InboxFromChainDirectory_OpenAndWireBatch_FromLiveDeployReport()
    {
        var reportPath = RepoRoot.LiveTestnetEvidence;
        if (!File.Exists(reportPath))
            Assert.Inconclusive($"repo evidence file not found at {reportPath}");

        var dir = Path.Combine(Path.GetTempPath(), "neo-n4-l1-inbox-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var validatorA = new KeyPair(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray()).PublicKey;
            var validatorB = new KeyPair(Enumerable.Range(2, 32).Select(i => (byte)i).ToArray()).PublicKey;
            var hexA = Convert.ToHexString(validatorA.EncodePoint(true)).ToLowerInvariant();
            var hexB = Convert.ToHexString(validatorB.EncodePoint(true)).ToLowerInvariant();
            File.WriteAllText(Path.Combine(dir, "chain.config.json"), $$"""
                {
                  "chainId": 20260716,
                  "proofType": "Zk",
                  "securityLevel": "Validity",
                  "daMode": "L1",
                  "validators": [ "{{hexA}}", "{{hexB}}" ]
                }
                """);
            NeoHubDeployReport.Load(reportPath).WriteOperatorArtifacts(dir);

            using (var inbox = L1InboxFromChainDirectory.Open(dir))
            {
                Assert.AreEqual(20260716u, inbox.ChainId);
                Assert.IsNotNull(inbox.ForcedInclusion);
                Assert.IsNotNull(inbox.Deposits);
                Assert.IsNotNull(inbox.MessageRouter);
                Assert.AreNotEqual(UInt256.Zero, inbox.SequencerCommitteeHash());

                using var batch = L2BatchPlugin.CreateFromChainDirectory(dir);
                inbox.WireBatch(batch);
                Assert.IsNotNull(batch.DepositSource);
                Assert.IsNotNull(batch.MessageRouter);
                Assert.AreSame(inbox.Deposits, batch.DepositSource);
                Assert.AreSame(inbox.MessageRouter, batch.MessageRouter);
            }

            // Second open after dispose: WireL1InboxFromChainDirectory convenience path.
            using var batch2 = L2BatchPlugin.CreateFromChainDirectory(dir);
            using var wired = L2SettlementPlugin.WireL1InboxFromChainDirectory(dir, batch2);
            Assert.IsNotNull(batch2.DepositSource);
            Assert.IsNotNull(batch2.MessageRouter);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void CreateDepositSourceFromChainDirectory_MissingSharedBridge_FailsClosed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "neo-n4-deposit-no-sb-" + Guid.NewGuid().ToString("N"));
        var configDir = Path.Combine(dir, "Plugins", "Neo.Plugins.L2Settlement");
        Directory.CreateDirectory(configDir);
        try
        {
            File.WriteAllText(Path.Combine(configDir, "config.json"), """
                {
                  "PluginConfiguration": {
                    "ChainId": 20260716,
                    "L1RpcEndpoint": "https://n3seed1.ngd.network:20332/",
                    "ExpectedNetwork": 894710606,
                    "SettlementManagerHash": "0x11448868f1c14422506b9c2360051df34bcbbb51",
                    "ForcedInclusionHash": "0x962829ae28e7f89e5de4b4672b167c8ae2ba55a9",
                    "SharedBridgeHash": "",
                    "ProofType": 1,
                    "L1FinalityDepth": 1,
                    "Enabled": true
                  }
                }
                """);
            Assert.ThrowsExactly<InvalidOperationException>(
                () => L2SettlementPlugin.CreateDepositSourceFromChainDirectory(dir));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void CreateFromChainDirectory_MissingConfig_FailsClosed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "neo-n4-settlement-empty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.ThrowsExactly<FileNotFoundException>(
                () => L2SettlementPlugin.CreateFromChainDirectory(dir));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    private static L2SettlementSettings ValidProductionSettings(
        uint chainId = 1001,
        string endpoint = "https://l1.example.invalid:10331/rpc",
        uint? expectedNetwork = 860833102,
        string? settlementManagerHash = null,
        string? forcedInclusionHash = null,
        string? sharedBridgeHash = null,
        string? messageRouterHash = null,
        string? rollupHubHash = null)
        => new()
        {
            ChainId = chainId,
            L1RpcEndpoint = endpoint,
            ExpectedNetwork = expectedNetwork,
            RollupHubHash = rollupHubHash ?? "",
            SettlementManagerHash = settlementManagerHash ?? "0x" + new string('1', 40),
            ForcedInclusionHash = forcedInclusionHash ?? "0x" + new string('2', 40),
            SharedBridgeHash = sharedBridgeHash ?? "",
            MessageRouterHash = messageRouterHash ?? "",
            ProofType = (byte)ProofType.Multisig,
        };
}
