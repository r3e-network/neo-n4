using Neo.L2.Batch;
using Neo.L2.Executor.ProofWitness;
using Neo.L2.ForcedInclusion;
using Neo.L2.Messaging;
using Neo.L2.Persistence;
using Neo.L2.Sequencer;
using Neo.L2.Settlement.Rpc;
using Neo.Network.P2P.Payloads;
using Neo.Wallets;
using System.Net;
using System.Text;
using Neo.L2.TestInfra;

namespace Neo.Plugins.L2Settlement.UnitTests;

[TestClass]
public class UT_L2SettlementProductionWiring
{
    private const uint ChainId = 1001;

    [TestMethod]
    public void WireProduction_ConstructsCanonicalRpcStackAndForcedPair()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettings());
        var signer = new TrackingSigner(Account(0x33));
        using var http = CanonicalRootHttpClient();

        var forcedSource = settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            signer,
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            knownForcedInclusionNonces: new ulong[] { 3, 7 },
            rpcHttpClient: http);

        var composition = settlement.ProductionComposition;
        Assert.IsNotNull(composition);
        Assert.AreSame(forcedSource, composition.ForcedInclusionSource);
        Assert.IsInstanceOfType<RpcTransactionSender>(composition.TransactionSender);
        Assert.IsInstanceOfType<RpcSettlementClient>(composition.SettlementClient);
        Assert.IsInstanceOfType<RpcPendingBatchFinalizer>(
            ((ISettlementClient)composition.SettlementClient).PendingBatchFinalizer);
        Assert.IsInstanceOfType<RpcForcedInclusionFinalizationClient>(
            composition.ForcedInclusionFinalizer);
        Assert.IsInstanceOfType<RpcForcedInclusionEventScanner>(
            composition.ForcedInclusionEventScanner);
        Assert.AreEqual(new Uri("http://127.0.0.1:10332/"), composition.Rpc.Endpoint);
        Assert.AreEqual(ChainId, composition.Configuration.ChainId);
        Assert.AreEqual(860833102u, composition.Configuration.ExpectedNetwork);
        Assert.AreEqual(ChainId, forcedSource.ChainId);
    }

    [TestMethod]
    public void WireProduction_RejectsVolatileWitnessStore()
    {
        using var witnessBackend = new InMemoryKeyValueStore();
        using var forcedEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(witnessBackend);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettings());

        Assert.ThrowsExactly<InvalidOperationException>(() => settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x34)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123));
    }

    [TestMethod]
    public void WireProduction_RejectsVolatileForcedInclusionEventStore()
    {
        using var witnessBackend = new TemporaryRocksDb();
        using var forcedEvents = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(witnessBackend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettings());

        Assert.ThrowsExactly<InvalidOperationException>(() => settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x35)),
            forcedEvents,
            forcedInclusionDeploymentHeight: 123));
    }

    [TestMethod]
    public async Task Dispose_ProductionStackDisposesOwnedRpcButNotCallerSigner()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        var settlement = new L2SettlementPlugin(ProductionSettings());
        var signer = new TrackingSigner(Account(0x44));
        using var http = CanonicalRootHttpClient();
        settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            signer,
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            rpcHttpClient: http);
        var composition = settlement.ProductionComposition;
        Assert.IsNotNull(composition);

        settlement.Dispose();
        settlement.Dispose();

        Assert.IsTrue(composition.IsDisposed);
        Assert.IsFalse(signer.IsDisposed, "signer custody remains caller-owned");
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () =>
            await composition.SettlementClient.GetBatchStatusAsync(ChainId, 1));
    }

    [TestMethod]
    public void WireProduction_RejectsNullOrZeroAccountSigner()
    {
        var settings = ProductionSettings();
        using var forcedEvents = new InMemoryKeyValueStore();
        Assert.ThrowsExactly<ArgumentNullException>(() =>
            L2SettlementProductionComposition.Create(
                settings, null!, forcedEvents, 123));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            L2SettlementProductionComposition.Create(
                settings, new TrackingSigner(UInt160.Zero), forcedEvents, 123));
    }

    [TestMethod]
    public void Dispose_DiWireLeavesCallerOwnedClientAndSourceAlive()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var batch = new L2BatchPlugin();
        var settlement = new L2SettlementPlugin(new L2SettlementSettings
        {
            ChainId = ChainId,
            ProofType = (byte)ProofType.Multisig,
            Enabled = false,
        });
        var client = new TrackingSettlementClient();
        var source = new TrackingForcedInclusionSource();

        settlement.Wire(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            client,
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new NoOpForcedInclusionFinalizer(),
            source);

        settlement.Dispose();

        Assert.IsFalse(client.IsDisposed, "DI settlement client remains caller-owned");
        Assert.IsFalse(source.IsDisposed, "DI forced source remains caller-owned");
        client.Dispose();
        source.Dispose();
    }

    [TestMethod]
    public void Wire_ForcedSourceWithoutFinalizer_FailsClosed()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(new L2SettlementSettings
        {
            ChainId = ChainId,
            ProofType = (byte)ProofType.Multisig,
            Enabled = false,
        });
        using var source = new TrackingForcedInclusionSource();

        Assert.ThrowsExactly<InvalidOperationException>(() => settlement.Wire(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            new TrackingSettlementClient(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            forcedInclusionSource: source));
    }

    [TestMethod]
    public void Wire_AttachesSharedBridgeDepositInboxToBatchPlugin()
    {
        // Production composition must surface deposit inbox on the batcher, not only
        // forced-inclusion. Callers own the deposit source; settlement does not dispose it.
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(new L2SettlementSettings
        {
            ChainId = ChainId,
            ProofType = (byte)ProofType.Multisig,
            Enabled = false,
        });
        var deposits = new InMemorySharedBridgeDepositSource(
            ChainId, UInt160.Parse("0x" + new string('e', 40)));
        var committee = Root(0xCC);

        settlement.Wire(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            new TrackingSettlementClient(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            depositSource: deposits,
            l1FinalizedHeight: static () => 99,
            sequencerCommitteeHash: () => committee);

        Assert.AreSame(deposits, batch.DepositSource);
    }

    [TestMethod]
    public void Wire_DepositInboxWithoutBlockContextProviders_FailsClosed()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(new L2SettlementSettings
        {
            ChainId = ChainId,
            ProofType = (byte)ProofType.Multisig,
            Enabled = false,
        });
        var deposits = new InMemorySharedBridgeDepositSource(
            ChainId, UInt160.Parse("0x" + new string('e', 40)));

        Assert.ThrowsExactly<InvalidOperationException>(() => settlement.Wire(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            new TrackingSettlementClient(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            depositSource: deposits));
    }

    [TestMethod]
    public void Wire_DepositChainMismatch_FailsClosed()
    {
        using var backend = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(new L2SettlementSettings
        {
            ChainId = ChainId,
            ProofType = (byte)ProofType.Multisig,
            Enabled = false,
        });
        var deposits = new InMemorySharedBridgeDepositSource(
            2002, UInt160.Parse("0x" + new string('e', 40)));

        Assert.ThrowsExactly<InvalidOperationException>(() => settlement.Wire(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            new TrackingSettlementClient(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            depositSource: deposits,
            l1FinalizedHeight: static () => 1,
            sequencerCommitteeHash: static () => Root(0x1)));
    }

    [TestMethod]
    public void WireProduction_ConstructsOwnedDepositSourceWhenSharedBridgeConfigured()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var depositEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettingsWithSharedBridge());
        var signer = new TrackingSigner(Account(0x55));
        using var http = CanonicalRootHttpClient();

        settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            signer,
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            rpcHttpClient: http,
            l1FinalizedHeight: static () => 10,
            sequencerCommitteeHash: static () => Root(0xCC),
            sharedBridgeDepositEventStore: depositEvents.Store,
            sharedBridgeDeploymentHeight: 50);

        var composition = settlement.ProductionComposition;
        Assert.IsNotNull(composition);
        Assert.IsNotNull(composition.OwnedDepositSource);
        Assert.IsNull(composition.OwnedMessageRouter, "deposits-only SharedBridge must not force L1→L2 router");
        Assert.AreSame(composition.OwnedDepositSource, batch.DepositSource);
        Assert.AreEqual(ChainId, composition.OwnedDepositSource!.ChainId);
    }

    [TestMethod]
    public void WireProduction_SharedBridgeWithoutDepositStore_FailsClosed()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettingsWithSharedBridge());

        Assert.ThrowsExactly<InvalidOperationException>(() => settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x56)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            l1FinalizedHeight: static () => 10,
            sequencerCommitteeHash: static () => Root(0xCC)));
    }

    [TestMethod]
    public void WireProduction_SharedBridgeVolatileDepositStore_FailsClosed()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var depositEvents = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettingsWithSharedBridge());

        Assert.ThrowsExactly<InvalidOperationException>(() => settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x57)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            l1FinalizedHeight: static () => 10,
            sequencerCommitteeHash: static () => Root(0xCC),
            sharedBridgeDepositEventStore: depositEvents,
            sharedBridgeDeploymentHeight: 50));
    }

    [TestMethod]
    public void WireProduction_SharedBridgeZeroDeploymentHeight_FailsClosed()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var depositEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettingsWithSharedBridge());

        Assert.ThrowsExactly<InvalidOperationException>(() => settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x58)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            l1FinalizedHeight: static () => 10,
            sequencerCommitteeHash: static () => Root(0xCC),
            sharedBridgeDepositEventStore: depositEvents.Store,
            sharedBridgeDeploymentHeight: 0));
    }

    [TestMethod]
    public void WireProduction_SharedBridgeWithoutCommitteeHash_FailsClosed()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var depositEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettingsWithSharedBridge());
        using var http = CanonicalRootHttpClient();

        // L1 finalized height is defaulted from production RPC + L1FinalityDepth;
        // committee hash still requires operator-supplied keys.
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x59)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            rpcHttpClient: http,
            sharedBridgeDepositEventStore: depositEvents.Store,
            sharedBridgeDeploymentHeight: 50));
        StringAssert.Contains(error.Message, "sequencerCommitteeHash");
    }

    [TestMethod]
    public void WireProduction_DefaultsL1FinalizedHeightWhenInboxWired()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var depositEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettingsWithSharedBridge());
        using var http = CanonicalRootHttpClient();

        // Omit l1FinalizedHeight — production RPC + L1FinalityDepth should supply it.
        settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x59)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            rpcHttpClient: http,
            sharedBridgeDepositEventStore: depositEvents.Store,
            sharedBridgeDeploymentHeight: 50,
            sequencerCommitteeHash: static () => Root(0xCC));

        Assert.IsNotNull(settlement.ProductionComposition?.OwnedDepositSource);
        Assert.IsNotNull(batch.DepositSource);
    }

    [TestMethod]
    public void WireProduction_ExplicitDepositSource_SkipsOwnedConstruction()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettingsWithSharedBridge());
        using var http = CanonicalRootHttpClient();
        var explicitDeposits = new InMemorySharedBridgeDepositSource(
            ChainId, UInt160.Parse("0x" + new string('e', 40)));

        settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x5A)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            rpcHttpClient: http,
            depositSource: explicitDeposits,
            l1FinalizedHeight: static () => 10,
            sequencerCommitteeHash: static () => Root(0xCC));

        var composition = settlement.ProductionComposition;
        Assert.IsNotNull(composition);
        Assert.IsNull(composition.OwnedDepositSource, "caller-owned source skips auto-construction");
        Assert.AreSame(explicitDeposits, batch.DepositSource);
    }

    [TestMethod]
    public void Dispose_ProductionStackDisposesOwnedDepositSource()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var depositEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        var settlement = new L2SettlementPlugin(ProductionSettingsWithSharedBridge());
        using var http = CanonicalRootHttpClient();

        settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x5B)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            rpcHttpClient: http,
            l1FinalizedHeight: static () => 10,
            sequencerCommitteeHash: static () => Root(0xCC),
            sharedBridgeDepositEventStore: depositEvents.Store,
            sharedBridgeDeploymentHeight: 50);

        var owned = settlement.ProductionComposition!.OwnedDepositSource;
        Assert.IsNotNull(owned);

        settlement.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() => owned!.Peek(1));
    }

    private static L2SettlementSettings ProductionSettings() => new()
    {
        ChainId = ChainId,
        L1RpcEndpoint = "http://127.0.0.1:10332",
        ExpectedNetwork = 860833102,
        SettlementManagerHash = "0x" + new string('1', 40),
        ForcedInclusionHash = "0x" + new string('2', 40),
        ProofType = (byte)ProofType.Multisig,
        Enabled = false,
    };

    private static L2SettlementSettings ProductionSettingsWithSharedBridge() => new()
    {
        ChainId = ChainId,
        L1RpcEndpoint = "http://127.0.0.1:10332",
        ExpectedNetwork = 860833102,
        SettlementManagerHash = "0x" + new string('1', 40),
        ForcedInclusionHash = "0x" + new string('2', 40),
        SharedBridgeHash = "0x" + new string('3', 40),
        // L2BridgeHash empty → NativeContract.L2Bridge.Hash
        ProofType = (byte)ProofType.Multisig,
        Enabled = false,
    };

    private static L2SettlementSettings ProductionSettingsWithMessageRouter() => new()
    {
        ChainId = ChainId,
        L1RpcEndpoint = "http://127.0.0.1:10332",
        ExpectedNetwork = 860833102,
        SettlementManagerHash = "0x" + new string('1', 40),
        ForcedInclusionHash = "0x" + new string('2', 40),
        MessageRouterHash = "0x" + new string('4', 40),
        ProofType = (byte)ProofType.Multisig,
        Enabled = false,
    };

    [TestMethod]
    public void WireProduction_UsesSettingsDeploymentHeightsWhenArgsOmitted()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var depositEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(new L2SettlementSettings
        {
            ChainId = ChainId,
            L1RpcEndpoint = "http://127.0.0.1:10332",
            ExpectedNetwork = 860833102,
            SettlementManagerHash = "0x" + new string('1', 40),
            ForcedInclusionHash = "0x" + new string('2', 40),
            SharedBridgeHash = "0x" + new string('3', 40),
            ForcedInclusionDeploymentHeight = 17729309,
            SharedBridgeDeploymentHeight = 17729307,
            ProofType = (byte)ProofType.Multisig,
            Enabled = false,
        });
        using var http = CanonicalRootHttpClient();

        // No explicit height args — plugin config must supply them.
        var forcedSource = settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x33)),
            forcedEvents.Store,
            sharedBridgeDepositEventStore: depositEvents.Store,
            l1FinalizedHeight: () => 200u,
            sequencerCommitteeHash: () => Root(0x22),
            rpcHttpClient: http);

        Assert.IsNotNull(forcedSource);
        Assert.IsNotNull(settlement.ProductionComposition?.OwnedDepositSource);
    }

    [TestMethod]
    public void WireProduction_MissingForcedInclusionHeight_FailsClosed()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettings());

        var error = Assert.ThrowsExactly<InvalidOperationException>(() => settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x33)),
            forcedEvents.Store));
        StringAssert.Contains(error.Message, "ForcedInclusionDeploymentHeight");
    }

    [TestMethod]
    public void WireProduction_ExplicitHeightOverridesSettings()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(new L2SettlementSettings
        {
            ChainId = ChainId,
            L1RpcEndpoint = "http://127.0.0.1:10332",
            ExpectedNetwork = 860833102,
            SettlementManagerHash = "0x" + new string('1', 40),
            ForcedInclusionHash = "0x" + new string('2', 40),
            ForcedInclusionDeploymentHeight = 1,
            ProofType = (byte)ProofType.Multisig,
            Enabled = false,
        });
        using var http = CanonicalRootHttpClient();

        // Explicit arg wins over settings height=1; success is enough (override path).
        var forcedSource = settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x33)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 999,
            rpcHttpClient: http);

        Assert.IsNotNull(forcedSource);
        Assert.IsNotNull(settlement.ProductionComposition);
    }

    [TestMethod]
    public void WireProduction_FromSettlementStoreLayout_WiresOwnedDepositAndRouter()
    {
        var chainDir = Path.Combine(Path.GetTempPath(), "neo-n4-wp-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(chainDir);
        try
        {
            using var layout = L2SettlementStoreLayout.Open(chainDir);
            using var batch = new L2BatchPlugin();
            using var settlement = new L2SettlementPlugin(new L2SettlementSettings
            {
                ChainId = ChainId,
                L1RpcEndpoint = "http://127.0.0.1:10332",
                ExpectedNetwork = 860833102,
                SettlementManagerHash = "0x" + new string('1', 40),
                ForcedInclusionHash = "0x" + new string('2', 40),
                SharedBridgeHash = "0x" + new string('3', 40),
                MessageRouterHash = "0x" + new string('4', 40),
                ForcedInclusionDeploymentHeight = 17729309,
                SharedBridgeDeploymentHeight = 17729307,
                MessageRouterDeploymentHeight = 17729303,
                ProofType = (byte)ProofType.Multisig,
                Enabled = false,
            });
            using var http = CanonicalRootHttpClient();

            var forcedSource = settlement.WireProduction(
                batch,
                new TestExecutor(),
                new TestDaWriter(),
                layout.ProofWitness,
                new TestProver(),
                ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
                new TrackingSigner(Account(0x33)),
                layout.ForcedInclusionEvents,
                sharedBridgeDepositEventStore: layout.SharedBridgeDeposits,
                messageRouterEventStore: layout.MessageRouterEvents,
                l1FinalizedHeight: () => 200u,
                sequencerCommitteeHash: () => Root(0x22),
                rpcHttpClient: http);

            Assert.IsNotNull(forcedSource);
            Assert.IsNotNull(settlement.ProductionComposition?.OwnedDepositSource);
            Assert.IsNotNull(settlement.ProductionComposition?.OwnedMessageRouter);
            settlement.Dispose();
        }
        finally
        {
            if (Directory.Exists(chainDir))
                Directory.Delete(chainDir, recursive: true);
        }
    }

    [TestMethod]
    public void WireProduction_FromChainDirectoryAndStoreLayout_UsesLiveDeployReport()
    {
        // Host composition path: materialize report → FromChainDirectory + StoreLayout → WireProduction.
        var reportPath = RepoRoot.LiveTestnetEvidence;
        if (!File.Exists(reportPath))
            Assert.Inconclusive($"repo evidence file not found at {reportPath}");

        var chainDir = Path.Combine(Path.GetTempPath(), "neo-n4-wp-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(chainDir);
        try
        {
            // Genesis committee keys in chain.config enable static committee-hash wiring.
            var validatorA = new KeyPair(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray()).PublicKey;
            var validatorB = new KeyPair(Enumerable.Range(2, 32).Select(i => (byte)i).ToArray()).PublicKey;
            var hexA = Convert.ToHexString(validatorA.EncodePoint(true)).ToLowerInvariant();
            var hexB = Convert.ToHexString(validatorB.EncodePoint(true)).ToLowerInvariant();
            File.WriteAllText(Path.Combine(chainDir, "chain.config.json"), $$"""
                {
                  "chainId": 20260716,
                  "proofType": "Zk",
                  "securityLevel": "Validity",
                  "daMode": "L1",
                  "validators": [ "{{hexA}}", "{{hexB}}" ]
                }
                """);
            NeoHubDeployReport.Load(reportPath).WriteOperatorArtifacts(chainDir);

            var loaded = L2SettlementSettings.FromChainDirectory(chainDir);
            Assert.AreEqual((byte)ProofType.Zk, loaded.ProofType);
            Assert.AreEqual(17729309u, loaded.ForcedInclusionDeploymentHeight);
            Assert.AreEqual(17729307u, loaded.SharedBridgeDeploymentHeight);
            Assert.AreEqual(17729303u, loaded.MessageRouterDeploymentHeight);
            _ = loaded.ValidateProduction();

            var committeeHash = SequencerCommitteeConfig.CreateStaticHashProviderFromChainDirectory(chainDir);
            Assert.AreEqual(
                SequencerCommitteeHasher.Compute([validatorA, validatorB]),
                committeeHash());

            // Wire with Multisig profile for composition-only coverage (full ZK uses
            // Sp1SettlementExecutionStack + production DA; ProofType must match profile).
            var wireSettings = new L2SettlementSettings
            {
                ChainId = loaded.ChainId,
                L1RpcEndpoint = loaded.L1RpcEndpoint,
                ExpectedNetwork = loaded.ExpectedNetwork,
                SettlementManagerHash = loaded.SettlementManagerHash,
                ForcedInclusionHash = loaded.ForcedInclusionHash,
                SharedBridgeHash = loaded.SharedBridgeHash,
                MessageRouterHash = loaded.MessageRouterHash,
                ForcedInclusionDeploymentHeight = loaded.ForcedInclusionDeploymentHeight,
                SharedBridgeDeploymentHeight = loaded.SharedBridgeDeploymentHeight,
                MessageRouterDeploymentHeight = loaded.MessageRouterDeploymentHeight,
                L1FinalityDepth = loaded.L1FinalityDepth,
                ProofType = (byte)ProofType.Multisig,
                Enabled = false,
            };

            using var layout = L2SettlementStoreLayout.Open(chainDir);
            using var batch = new L2BatchPlugin();
            using var settlement = new L2SettlementPlugin(wireSettings);
            using var http = CanonicalRootHttpClient();

            var forcedSource = settlement.WireProduction(
                batch,
                new TestExecutor(),
                new TestDaWriter(),
                layout.ProofWitness,
                new TestProver(),
                ProofWitnessPipelineProfile.Legacy(wireSettings.ChainId, ProofType.Multisig, Root(0x11)),
                new TrackingSigner(Account(0x33)),
                layout.ForcedInclusionEvents,
                sharedBridgeDepositEventStore: layout.SharedBridgeDeposits,
                messageRouterEventStore: layout.MessageRouterEvents,
                sequencerCommitteeHash: committeeHash,
                rpcHttpClient: http);

            Assert.IsNotNull(forcedSource);
            Assert.IsNotNull(settlement.ProductionComposition?.OwnedDepositSource);
            Assert.IsNotNull(settlement.ProductionComposition?.OwnedMessageRouter);
            Assert.AreEqual(loaded.ChainId, forcedSource.ChainId);
            settlement.Dispose();
        }
        finally
        {
            if (Directory.Exists(chainDir))
                Directory.Delete(chainDir, recursive: true);
        }
    }

    [TestMethod]
    public void WireProductionFromLayout_BindsStoresCommitteeAndLegacyProfile()
    {
        var reportPath = RepoRoot.LiveTestnetEvidence;
        if (!File.Exists(reportPath))
            Assert.Inconclusive($"repo evidence file not found at {reportPath}");

        var chainDir = Path.Combine(Path.GetTempPath(), "neo-n4-wp-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(chainDir);
        try
        {
            var validatorA = new KeyPair(Enumerable.Range(3, 32).Select(i => (byte)i).ToArray()).PublicKey;
            var validatorB = new KeyPair(Enumerable.Range(4, 32).Select(i => (byte)i).ToArray()).PublicKey;
            var hexA = Convert.ToHexString(validatorA.EncodePoint(true)).ToLowerInvariant();
            var hexB = Convert.ToHexString(validatorB.EncodePoint(true)).ToLowerInvariant();
            File.WriteAllText(Path.Combine(chainDir, "chain.config.json"), $$"""
                {
                  "chainId": 20260716,
                  "proofType": "Multisig",
                  "securityLevel": "TrainingWheels",
                  "daMode": "Local",
                  "validators": [ "{{hexA}}", "{{hexB}}" ]
                }
                """);
            NeoHubDeployReport.Load(reportPath).WriteOperatorArtifacts(chainDir);

            // Multisig host: rewrite ProofType after deploy-report materialization (report pins Zk).
            var loaded = L2SettlementSettings.FromChainDirectory(chainDir);
            var multisigSettings = new L2SettlementSettings
            {
                ChainId = loaded.ChainId,
                L1RpcEndpoint = loaded.L1RpcEndpoint,
                ExpectedNetwork = loaded.ExpectedNetwork,
                SettlementManagerHash = loaded.SettlementManagerHash,
                ForcedInclusionHash = loaded.ForcedInclusionHash,
                SharedBridgeHash = loaded.SharedBridgeHash,
                MessageRouterHash = loaded.MessageRouterHash,
                ForcedInclusionDeploymentHeight = loaded.ForcedInclusionDeploymentHeight,
                SharedBridgeDeploymentHeight = loaded.SharedBridgeDeploymentHeight,
                MessageRouterDeploymentHeight = loaded.MessageRouterDeploymentHeight,
                L1FinalityDepth = loaded.L1FinalityDepth,
                ProofType = (byte)ProofType.Multisig,
                Enabled = false,
            };
            var settlementConfigDir = Path.Combine(chainDir, "Plugins", "Neo.Plugins.L2Settlement");
            Directory.CreateDirectory(settlementConfigDir);
            File.WriteAllText(Path.Combine(settlementConfigDir, "config.json"), $$"""
                {
                  "PluginConfiguration": {
                    "ChainId": {{multisigSettings.ChainId}},
                    "L1RpcEndpoint": "{{multisigSettings.L1RpcEndpoint}}",
                    "ExpectedNetwork": {{multisigSettings.ExpectedNetwork}},
                    "SettlementManagerHash": "{{multisigSettings.SettlementManagerHash}}",
                    "ForcedInclusionHash": "{{multisigSettings.ForcedInclusionHash}}",
                    "SharedBridgeHash": "{{multisigSettings.SharedBridgeHash}}",
                    "MessageRouterHash": "{{multisigSettings.MessageRouterHash}}",
                    "ForcedInclusionDeploymentHeight": {{multisigSettings.ForcedInclusionDeploymentHeight}},
                    "SharedBridgeDeploymentHeight": {{multisigSettings.SharedBridgeDeploymentHeight}},
                    "MessageRouterDeploymentHeight": {{multisigSettings.MessageRouterDeploymentHeight}},
                    "L1FinalityDepth": {{multisigSettings.L1FinalityDepth}},
                    "ProofType": {{multisigSettings.ProofType}},
                    "Enabled": false
                  }
                }
                """);
            // Must match CanonicalRootHttpClient's mocked L1 getCanonicalStateRoot (Root(0x11)).
            var genesis = Root(0x11);
            File.WriteAllText(Path.Combine(chainDir, "genesis-manifest.json"), $$"""
                { "chainId": {{multisigSettings.ChainId}}, "initialStateRoot": "{{genesis}}" }
                """);

            using var layout = L2SettlementStoreLayout.Open(chainDir);
            using var batch = new L2BatchPlugin();
            using var settlement = new L2SettlementPlugin(multisigSettings);
            using var http = CanonicalRootHttpClient();

            var forcedSource = settlement.WireProductionFromLayout(
                chainDir,
                layout,
                batch,
                new TestExecutor(),
                new TestDaWriter(),
                new TestProver(),
                new TrackingSigner(Account(0x44)),
                rpcHttpClient: http);

            Assert.IsNotNull(forcedSource);
            Assert.AreEqual(multisigSettings.ChainId, forcedSource.ChainId);
            Assert.IsNotNull(settlement.ProductionComposition?.OwnedDepositSource);
            Assert.IsNotNull(settlement.ProductionComposition?.OwnedMessageRouter);
            settlement.Dispose();
        }
        finally
        {
            if (Directory.Exists(chainDir))
                Directory.Delete(chainDir, recursive: true);
        }
    }

    [TestMethod]
    public void WireProductionFromLayout_MismatchedLayoutDirectory_FailsClosed()
    {
        var a = Path.Combine(Path.GetTempPath(), "neo-n4-layout-a-" + Guid.NewGuid().ToString("N"));
        var b = Path.Combine(Path.GetTempPath(), "neo-n4-layout-b-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(a);
        Directory.CreateDirectory(b);
        try
        {
            NeoHubDeployReport.EnsureSettlementStoreDirectories(a);
            NeoHubDeployReport.EnsureSettlementStoreDirectories(b);
            using var layout = L2SettlementStoreLayout.Open(a);
            using var batch = new L2BatchPlugin();
            using var settlement = new L2SettlementPlugin(ProductionSettings());
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                settlement.WireProductionFromLayout(
                    b,
                    layout,
                    batch,
                    new TestExecutor(),
                    new TestDaWriter(),
                    new TestProver(),
                    new TrackingSigner(Account(0x55))));
        }
        finally
        {
            if (Directory.Exists(a)) Directory.Delete(a, recursive: true);
            if (Directory.Exists(b)) Directory.Delete(b, recursive: true);
        }
    }

    [TestMethod]
    public void WireProduction_ConstructsOwnedMessageRouterWhenConfigured()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var routerEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettingsWithMessageRouter());
        using var http = CanonicalRootHttpClient();

        settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x5C)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            rpcHttpClient: http,
            l1FinalizedHeight: static () => 10,
            sequencerCommitteeHash: static () => Root(0xCC),
            messageRouterEventStore: routerEvents.Store,
            messageRouterDeploymentHeight: 40);

        var composition = settlement.ProductionComposition;
        Assert.IsNotNull(composition);
        Assert.IsNotNull(composition.OwnedMessageRouter);
    }

    [TestMethod]
    public void WireProduction_SharedBridgeMessagingOptIn_ConstructsOwnedMessageRouter()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var depositEvents = new TemporaryRocksDb();
        using var routerEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        // Lean: SharedBridgeHash only; MessageRouterDeploymentHeight opts into L1→L2 scan.
        using var settlement = new L2SettlementPlugin(ProductionSettingsWithSharedBridge());
        using var http = CanonicalRootHttpClient();

        settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x5C)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            rpcHttpClient: http,
            l1FinalizedHeight: static () => 10,
            sequencerCommitteeHash: static () => Root(0xCC),
            sharedBridgeDepositEventStore: depositEvents.Store,
            sharedBridgeDeploymentHeight: 50,
            messageRouterEventStore: routerEvents.Store,
            messageRouterDeploymentHeight: 50);

        var composition = settlement.ProductionComposition;
        Assert.IsNotNull(composition);
        Assert.IsNotNull(composition.OwnedDepositSource);
        Assert.IsNotNull(composition.OwnedMessageRouter);
        Assert.AreSame(composition.OwnedMessageRouter, batch.MessageRouter);
    }

    [TestMethod]
    public void WireProduction_MessageRouterWithoutEventStore_FailsClosed()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettingsWithMessageRouter());

        Assert.ThrowsExactly<InvalidOperationException>(() => settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x5D)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            l1FinalizedHeight: static () => 10,
            sequencerCommitteeHash: static () => Root(0xCC)));
    }

    [TestMethod]
    public void WireProduction_ExplicitMessageRouter_SkipsOwnedConstruction()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettingsWithMessageRouter());
        using var http = CanonicalRootHttpClient();
        using var explicitRouter = new InMemoryMessageRouter();

        settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x5E)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            rpcHttpClient: http,
            messageRouter: explicitRouter,
            l1FinalizedHeight: static () => 10,
            sequencerCommitteeHash: static () => Root(0xCC));

        var composition = settlement.ProductionComposition;
        Assert.IsNotNull(composition);
        Assert.IsNull(composition.OwnedMessageRouter);
        Assert.AreSame(explicitRouter, batch.MessageRouter);
    }

    [TestMethod]
    public void WireProduction_MessageRouterZeroDeploymentHeight_FailsClosed()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var routerEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettingsWithMessageRouter());

        Assert.ThrowsExactly<InvalidOperationException>(() => settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x5F)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            l1FinalizedHeight: static () => 10,
            sequencerCommitteeHash: static () => Root(0xCC),
            messageRouterEventStore: routerEvents.Store,
            messageRouterDeploymentHeight: 0));
    }

    [TestMethod]
    public void WireProduction_MessageRouterVolatileEventStore_FailsClosed()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var routerEvents = new InMemoryKeyValueStore();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettingsWithMessageRouter());

        Assert.ThrowsExactly<InvalidOperationException>(() => settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x60)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            l1FinalizedHeight: static () => 10,
            sequencerCommitteeHash: static () => Root(0xCC),
            messageRouterEventStore: routerEvents,
            messageRouterDeploymentHeight: 40));
    }

    [TestMethod]
    public async Task Dispose_ProductionStackDisposesOwnedMessageRouter()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var routerEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        var settlement = new L2SettlementPlugin(ProductionSettingsWithMessageRouter());
        using var http = CanonicalRootHttpClient();

        settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x61)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            rpcHttpClient: http,
            l1FinalizedHeight: static () => 10,
            sequencerCommitteeHash: static () => Root(0xCC),
            messageRouterEventStore: routerEvents.Store,
            messageRouterDeploymentHeight: 40);

        var owned = settlement.ProductionComposition!.OwnedMessageRouter;
        Assert.IsNotNull(owned);
        Assert.AreSame(owned, batch.MessageRouter);

        settlement.Dispose();

        // Disposed router must fail closed on the next operator-facing call.
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () =>
            await owned!.DequeueL1MessagesAsync(ChainId, 1));
    }

    [TestMethod]
    public void WireProduction_OwnedMessageRouter_SurfacesOnBatchPlugin()
    {
        using var backend = new TemporaryRocksDb();
        using var forcedEvents = new TemporaryRocksDb();
        using var routerEvents = new TemporaryRocksDb();
        using var store = new KeyValueProofWitnessStore(backend.Store);
        using var batch = new L2BatchPlugin();
        using var settlement = new L2SettlementPlugin(ProductionSettingsWithMessageRouter());
        using var http = CanonicalRootHttpClient();

        settlement.WireProduction(
            batch,
            new TestExecutor(),
            new TestDaWriter(),
            store,
            new TestProver(),
            ProofWitnessPipelineProfile.Legacy(ChainId, ProofType.Multisig, Root(0x11)),
            new TrackingSigner(Account(0x62)),
            forcedEvents.Store,
            forcedInclusionDeploymentHeight: 123,
            rpcHttpClient: http,
            l1FinalizedHeight: static () => 10,
            sequencerCommitteeHash: static () => Root(0xCC),
            messageRouterEventStore: routerEvents.Store,
            messageRouterDeploymentHeight: 40);

        Assert.IsNotNull(batch.MessageRouter);
        Assert.AreSame(
            settlement.ProductionComposition!.OwnedMessageRouter,
            batch.MessageRouter);
    }

    private static UInt160 Account(byte value)
    {
        var bytes = new byte[UInt160.Length];
        bytes[0] = value;
        return new UInt160(bytes);
    }

    private static UInt256 Root(byte value)
    {
        var bytes = new byte[UInt256.Length];
        bytes[0] = value;
        return new UInt256(bytes);
    }

    private sealed class TemporaryRocksDb : IDisposable
    {
        private readonly string _directory = Path.Combine(
            Path.GetTempPath(), "neo-n4-settlement-wiring-" + Guid.NewGuid().ToString("N"));

        public TemporaryRocksDb()
        {
            Store = new RocksDbKeyValueStore(_directory);
        }

        public RocksDbKeyValueStore Store { get; }

        public void Dispose()
        {
            Store.Dispose();
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
    }

    private sealed class TestExecutor : IProofWitnessBatchExecutor
    {
        public ValueTask<BatchExecutionResult> ApplyBatchAsync(
            BatchExecutionRequest request,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public ValueTask<ProofWitnessExecutionResult> ApplyBatchWithWitnessAsync(
            SealedBatch batch,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class TestDaWriter : IDAWriter
    {
        public DAMode Mode => DAMode.External;
        public DAReceiptKind ReceiptKind => DAReceiptKind.ExternalPublication;

        public ValueTask<DAReceipt> PublishAsync(
            DAPublishRequest request,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public ValueTask<bool> IsAvailableAsync(
            DAReceipt receipt,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class TestProver : IL2Prover
    {
        public ProofType Kind => ProofType.Multisig;

        public ValueTask<ProofResult> ProveAsync(
            ProofRequest request,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class TrackingSigner(UInt160 account)
        : INeoTransactionSigner, IDisposable
    {
        public UInt160 Account { get; } = account;
        public WitnessScope Scope => WitnessScope.CalledByEntry;
        public bool IsDisposed { get; private set; }

        public Witness CreatePlaceholderWitness() => new()
        {
            InvocationScript = new byte[] { 0x01 },
            VerificationScript = new byte[] { 0x01 },
        };

        public ValueTask<Witness> SignAsync(
            Transaction transaction,
            uint network,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public void Dispose() => IsDisposed = true;
    }

    private sealed class TrackingSettlementClient : ISettlementClient, IDisposable
    {
        public bool IsDisposed { get; private set; }

        public ValueTask<UInt256> SubmitBatchAsync(
            L2BatchCommitment commitment,
            PublicInputs publicInputs,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public ValueTask<UInt256> GetCanonicalStateRootAsync(
            uint chainId,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(Root(0x11));

        public ValueTask<BatchStatus> GetBatchStatusAsync(
            uint chainId,
            ulong batchNumber,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public void Dispose() => IsDisposed = true;
    }

    private static HttpClient CanonicalRootHttpClient()
        => new(new CanonicalRootHandler(Root(0x11)));

    private sealed class CanonicalRootHandler(UInt256 root) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rootBase64 = Convert.ToBase64String(root.GetSpan());
            var body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{" +
                "\"state\":\"HALT\",\"stack\":[{" +
                $"\"type\":\"ByteString\",\"value\":\"{rootBase64}\"" +
                "}]}}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class TrackingForcedInclusionSource
        : IForcedInclusionSource, IDisposable
    {
        public uint ChainId => UT_L2SettlementProductionWiring.ChainId;
        public bool IsDisposed { get; private set; }

        public ValueTask<IReadOnlyList<ForcedInclusionEntry>> DrainAsync(
            int max,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult<IReadOnlyList<ForcedInclusionEntry>>(
                Array.Empty<ForcedInclusionEntry>());

        public ValueTask ConfirmConsumedAsync(
            ulong nonce,
            CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;

        public ValueTask<bool> HasOverdueEntryAsync(
            uint nowUnixSeconds,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(false);

        public void Dispose() => IsDisposed = true;
    }

    private sealed class NoOpForcedInclusionFinalizer
        : IForcedInclusionFinalizationClient
    {
        public ValueTask ConsumeAndConfirmAsync(
            uint chainId,
            ulong batchNumber,
            IReadOnlyList<ForcedInclusionConsumptionProof> proofs,
            CancellationToken cancellationToken = default)
            => ValueTask.CompletedTask;
    }
}
