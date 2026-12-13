// Isolated NeoSystem hosts for SDK transport checks (doc.md §14.1).
using System.Net;
using System.Runtime.CompilerServices;
using Neo;
using Neo.Cryptography.ECC;
using Neo.Plugins;
using Neo.Plugins.RpcServer;
#if N4
using Neo.L2;
using Neo.Plugins.L2Rpc;
#endif

var port = ushort.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture);
var settings = ProtocolSettings.Default with
{
#if N4
    Network = 860833103,
    EconomicProfile = EconomicProfile.L2BridgeGas,
    L2ChainId = 1099,
    InitialGasDistribution = 0,
#else
    Network = 860833102,
#endif
    StandbyCommittee =
    [
#if N4
        ECPoint.Parse("036b17d1f2e12c4247f8bce6e563a440f277037d812deb33a0f4a13945d898c296", ECCurve.Secp256r1),
#else
        ECPoint.Parse("0278ed78c917797b637a7ed6e7a9d94e8c408444c41ee4c0a0f310a256b9271eda", ECCurve.Secp256r1),
#endif
    ],
    ValidatorsCount = 1,
    SeedList = [],
};

RuntimeHelpers.RunClassConstructor(typeof(NeoSystem).TypeHandle);
#if N4
// The runner builds each host in a fresh, private application directory.
var directory = Directory.CreateDirectory(Path.Combine(Plugin.PluginsDirectory, "RpcServer"));
File.WriteAllText(Path.Combine(directory.FullName, "RpcServer.json"), $$"""
    {
      "PluginConfiguration": {
        "Servers": [
          { "BindAddress": "127.0.0.1", "Port": {{port}}, "EnableCors": false, "SessionEnabled": false }
        ]
      }
    }
    """);
using var rpc = new RpcServerPlugin();
using var plugin = new L2RpcPlugin();
using var store = SeedStore();
using var system = new NeoSystem(settings);
system.AddService(store);
#else
using var system = new NeoSystem(settings);
using var rpc = new RpcServer(system, RpcServersSettings.Default with
{
    BindAddress = IPAddress.Loopback,
    Port = port,
    EnableCors = false,
    SessionEnabled = false,
});
rpc.StartRpcServer();
#endif

Console.WriteLine($"SDK_READY {system.GenesisBlock.Hash}");
Console.ReadLine();

#if N4
// The immutable sample data exercises the RPC codec. No transactions are broadcast.
static InMemoryL2RpcStore SeedStore()
{
    var store = new InMemoryL2RpcStore(1099, SecurityLevel.Validium)
    {
        DAMode = DAMode.NeoFS,
        GatewayEnabled = true,
        Sequencer = SequencerModel.DbftCommittee,
        Exit = ExitModel.Delayed,
    };
    static UInt256 Hash(char digit) => UInt256.Parse("0x" + new string(digit, 64));
    var batch = new L2BatchCommitment
    {
        ChainId = 1099,
        BatchNumber = 42,
        FirstBlock = 100,
        LastBlock = 109,
        PreStateRoot = Hash('3'),
        PostStateRoot = Hash('4'),
        TxRoot = Hash('5'),
        ReceiptRoot = Hash('6'),
        WithdrawalRoot = Hash('7'),
        L2ToL1MessageRoot = Hash('8'),
        L2ToL2MessageRoot = Hash('9'),
        DACommitment = Hash('a'),
        PublicInputHash = Hash('b'),
        ProofType = ProofType.Zk,
        Proof = new byte[] { 1, 2 },
    };
    store.AddBatch(batch, BatchStatus.Finalized);
    foreach (var (status, root) in new[]
    {
        (BatchStatus.Challengeable, 'e'),
        (BatchStatus.Pending, 'f'),
        (BatchStatus.Pending, '1'),
    })
    {
        batch = batch with
        {
            BatchNumber = batch.BatchNumber + 1,
            FirstBlock = batch.LastBlock + 1,
            LastBlock = batch.LastBlock + 10,
            PreStateRoot = batch.PostStateRoot,
            PostStateRoot = Hash(root),
        };
        store.AddBatch(batch, status);
    }
    ((Neo.L2.Messaging.ISettlementProjection)store).RevertBatches(1099, 45, 45, [], []);
    store.RecordWithdrawalProof(Hash('c'), [0xCA, 0xFE]);
    store.RecordMessageProof(Hash('d'), [0xBE, 0xEF]);
    store.RecordDeposit(new DepositStatus(1, 7, true, 42));
    store.RegisterAsset(UInt160.Parse("0x" + new string('f', 40)), UInt160.Parse("0x" + new string('e', 40)));
    return store;
}
#endif
