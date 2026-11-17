using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.Cryptography.ECC;
using Neo.Extensions.IO;
using Neo.Extensions.VM;
using Neo.Json;
using Neo.L2.Messaging;
using Neo.L2.Settlement.Rpc;
using Neo.Persistence;
using Neo.Plugins;
using Neo.Plugins.RpcServer;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using Neo.SmartContract.Native;
using Neo.SmartContract.Testing;
using Neo.VM;

namespace Neo.L2.IntegrationTests;

/// <summary>
/// Executes <see cref="RpcMessageRouter"/> through the official Kestrel-backed Neo RPC server,
/// real NeoVM execution, and committed in-memory chain state. No HTTP response stubs are used.
/// </summary>
/// <remarks>
/// See doc.md §10 and §14.1. The lean path runs the pinned production SharedBridge NEF.
/// Legacy and fault contracts are minimal NeoVM fixtures with real ABIs; their state is seeded
/// directly because these read-only tests do not exercise wallet signing or consensus.
/// </remarks>
[TestClass]
[DoNotParallelize]
public sealed class UT_RpcMessageRouter_RealNode
{
    private const uint ChainId = 4242;
    private const ulong Nonce = 1;
    private const int SharedBridgeContractId = 100;
    private const int LegacyContractId = 101;
    private const int ConsumedLegacyContractId = 102;
    private const int FaultingLeanContractId = 103;
    private const int FaultingLegacyContractId = 104;
    private const int FaultingConsumedContractId = 105;

    private static readonly UInt160 MessageSender = UInt160.Parse("0x" + new string('1', 40));
    private static readonly UInt160 MessageReceiver = UInt160.Parse("0x" + new string('2', 40));
    private static readonly byte[] MessagePayload = new byte[] { 0xCA, 0xFE };
    private static readonly CrossChainMessage CanonicalRecord = MessageBuilder.Build(
        0, ChainId, Nonce, MessageSender, MessageReceiver, MessageType.Call, MessagePayload);
    private static readonly byte[] CanonicalMessage =
        Neo.L2.State.MessageHasher.EncodeMessage(CanonicalRecord);
    private static NeoSystem? _system;
    private static RpcServer? _server;
    private static Uri _endpoint = null!;
    private static UInt160 _sharedBridgeHash = null!;
    private static UInt160 _legacyHash = null!;
    private static UInt160 _consumedLegacyHash = null!;
    private static UInt160 _faultingLeanHash = null!;
    private static UInt160 _faultingLegacyHash = null!;
    private static UInt160 _faultingConsumedHash = null!;

    [ClassInitialize]
    public static void Initialize(TestContext _)
    {
        RuntimeHelpers.RunClassConstructor(typeof(NeoSystem).TypeHandle);
        DisposeAndClearAutoLoadedPlugins();
        try
        {
            _system = new NeoSystem(CreateProtocolSettings());
            _sharedBridgeHash = InstallContract(
                _system,
                SharedBridgeContractId,
                NeoHubSharedBridge.Nef,
                NeoHubSharedBridge.Manifest);
            EnqueueSharedBridgeMessage(_system);

            _legacyHash = InstallProbe(
                _system,
                LegacyContractId,
                "Neo.L2.Tests.LegacyRouter",
                ReturnMessage("getL1ToL2"),
                ReturnBoolean("isConsumed", value: false));
            _consumedLegacyHash = InstallProbe(
                _system,
                ConsumedLegacyContractId,
                "Neo.L2.Tests.ConsumedLegacyRouter",
                ReturnMessage("getL1ToL2"),
                ReturnBoolean("isConsumed", value: true));
            _faultingLeanHash = InstallProbe(
                _system,
                FaultingLeanContractId,
                "Neo.L2.Tests.FaultingLeanRouter",
                Fault("getL1ToL2Message"),
                ReturnMessage("getL1ToL2"),
                ReturnBoolean("isConsumed", value: false));
            _faultingLegacyHash = InstallProbe(
                _system,
                FaultingLegacyContractId,
                "Neo.L2.Tests.FaultingLegacyRouter",
                Fault("getL1ToL2"),
                ReturnBoolean("isConsumed", value: false));
            _faultingConsumedHash = InstallProbe(
                _system,
                FaultingConsumedContractId,
                "Neo.L2.Tests.FaultingConsumedRouter",
                ReturnMessage("getL1ToL2"),
                Fault("isConsumed"));

            var port = ReserveLoopbackPort();
            _endpoint = new Uri($"http://127.0.0.1:{port}/");
            _server = new RpcServer(_system, RpcServersSettings.Default with
            {
                BindAddress = IPAddress.Loopback,
                Port = checked((ushort)port),
                EnableCors = false,
                SessionEnabled = false,
            });
            _server.StartRpcServer();
        }
        catch
        {
            Cleanup();
            throw;
        }
    }

    [ClassCleanup]
    public static void Cleanup()
    {
        try
        {
            _server?.Dispose();
        }
        finally
        {
            _server = null;
            try
            {
                _system?.Dispose();
            }
            finally
            {
                _system = null;
                DisposeAndClearAutoLoadedPlugins();
            }
        }
    }

    [TestMethod]
    public async Task LeanSharedBridge_RealHttp_ReadsCanonicalMessage()
    {
        var messages = await ReadMessagesAsync(_sharedBridgeHash);

        Assert.AreEqual(1, messages.Count);
        Assert.AreEqual(Nonce, messages[0].Nonce);
        Assert.AreEqual(ChainId, messages[0].TargetChainId);
        Assert.AreEqual(MessageSender, messages[0].Sender);
        Assert.AreEqual(MessageReceiver, messages[0].Receiver);
        Assert.AreEqual(MessageType.Call, messages[0].MessageType);
        CollectionAssert.AreEqual(MessagePayload, messages[0].Payload.ToArray());
        CollectionAssert.AreEqual(CanonicalMessage,
            Neo.L2.State.MessageHasher.EncodeMessage(messages[0]));
        Assert.AreEqual(CanonicalRecord.MessageHash, messages[0].MessageHash);
    }

    [TestMethod]
    public async Task LegacyAbi_RealMissingMethodFault_FallsBackAndReadsMessage()
    {
        using var rpc = CreateRpcClient();
        var missing = await Assert.ThrowsExactlyAsync<RpcContractReadException>(async () =>
        {
            _ = await RpcContractReader.InvokeReadAsync(
                rpc,
                _legacyHash,
                "getL1ToL2Message",
                new object[] { ChainId, Nonce },
                CancellationToken.None);
        });
        Assert.IsTrue(missing.IsMissingMethod);
        Assert.AreEqual(
            $"Method \"getL1ToL2Message\" with 2 parameter(s) doesn't exist in the contract {_legacyHash}.",
            missing.FaultMessage);

        using var router = CreateRouter(rpc, _legacyHash);
        var messages = await router.DequeueL1MessagesAsync(ChainId, maxMessages: 10);
        Assert.AreEqual(1, messages.Count);
        Assert.AreEqual(Nonce, messages[0].Nonce);
        CollectionAssert.AreEqual(new byte[] { 0xCA, 0xFE }, messages[0].Payload.ToArray());
    }

    [TestMethod]
    public async Task LegacyAbi_RealConsumedTrue_DropsMessage()
    {
        var messages = await ReadMessagesAsync(_consumedLegacyHash);

        Assert.AreEqual(0, messages.Count);
    }

    [TestMethod]
    public async Task LeanAbi_RealVmFault_DoesNotFallBack()
    {
        await AssertVmFaultAsync(_faultingLeanHash, "getL1ToL2Message");
    }

    [TestMethod]
    public async Task LegacyAbi_RealVmFault_DoesNotBecomeMissingMessage()
    {
        await AssertVmFaultAsync(_faultingLegacyHash, "getL1ToL2");
    }

    [TestMethod]
    public async Task LegacyAbi_RealConsumedStatusFault_FailsClosed()
    {
        await AssertVmFaultAsync(_faultingConsumedHash, "isConsumed");
    }

    private static async Task<IReadOnlyList<CrossChainMessage>> ReadMessagesAsync(UInt160 contractHash)
    {
        using var rpc = CreateRpcClient();
        using var router = CreateRouter(rpc, contractHash);
        return await router.DequeueL1MessagesAsync(ChainId, maxMessages: 10);
    }

    private static async Task AssertVmFaultAsync(UInt160 contractHash, string expectedMethod)
    {
        using var rpc = CreateRpcClient();
        using var router = CreateRouter(rpc, contractHash);
        var exception = await Assert.ThrowsExactlyAsync<RpcContractReadException>(
            () => router.DequeueL1MessagesAsync(ChainId, maxMessages: 10).AsTask());

        Assert.AreEqual(expectedMethod, exception.ContractMethod);
        Assert.AreEqual("FAULT", exception.VmState);
        Assert.IsFalse(exception.IsMissingMethod);
        StringAssert.Contains(exception.FaultMessage ?? string.Empty, "ABORT");
    }

    private static JsonRpcClient CreateRpcClient() => new(_endpoint, httpClient: null);

    private static RpcMessageRouter CreateRouter(JsonRpcClient rpc, UInt160 contractHash) => new(
        rpc,
        contractHash,
        ChainId,
        new[] { Nonce },
        cacheTtl: TimeSpan.Zero);

    private static UInt160 InstallProbe(
        NeoSystem system,
        int contractId,
        string name,
        params ProbeMethod[] methods)
    {
        using var script = new ScriptBuilder();
        var abiMethods = new JArray();
        foreach (var method in methods)
        {
            var offset = script.Length;
            // Dynamic calls leave arguments on the evaluation stack. A compiled contract's
            // prologue consumes them; these minimal fixtures do so explicitly before returning.
            for (var index = 0; index < method.Parameters.Length; index++)
                script.Emit(OpCode.DROP);
            method.WriteBody(script);
            script.Emit(OpCode.RET);

            var parameters = new JArray();
            foreach (var parameter in method.Parameters)
            {
                parameters.Add(new JObject
                {
                    ["name"] = parameter.Name,
                    ["type"] = parameter.Type,
                });
            }
            abiMethods.Add(new JObject
            {
                ["name"] = method.Name,
                ["parameters"] = parameters,
                ["returntype"] = method.ReturnType,
                ["offset"] = offset,
                ["safe"] = true,
            });
        }

        var manifestJson = new JObject
        {
            ["name"] = name,
            ["groups"] = new JArray(),
            ["features"] = new JObject(),
            ["supportedstandards"] = new JArray(),
            ["abi"] = new JObject
            {
                ["methods"] = abiMethods,
                ["events"] = new JArray(),
            },
            ["permissions"] = new JArray
            {
                new JObject { ["contract"] = "*", ["methods"] = "*" },
            },
            ["trusts"] = new JArray(),
            ["extra"] = JToken.Null,
        };
        var manifest = ContractManifest.Parse(manifestJson.ToString());
        var nef = new NefFile
        {
            Compiler = "neo-n4-rpc-conformance",
            Source = string.Empty,
            Tokens = Array.Empty<MethodToken>(),
            Script = script.ToArray(),
        };
        nef.CheckSum = NefFile.ComputeChecksum(nef);
        Neo.SmartContract.Helper.Check(new Script(nef.Script, true), manifest.Abi);
        return InstallContract(system, contractId, nef, manifest);
    }

    private static UInt160 InstallContract(
        NeoSystem system,
        int contractId,
        NefFile nef,
        ContractManifest manifest)
    {
        var hash = Neo.SmartContract.Helper.GetContractHash(UInt160.Zero, nef.CheckSum, manifest.Name);
        var state = new ContractState
        {
            Id = contractId,
            UpdateCounter = 0,
            Hash = hash,
            Nef = nef,
            Manifest = manifest,
        };
        using var snapshot = system.GetSnapshotCache();
        snapshot.Add(
            new KeyBuilder(NativeContract.ContractManagement.Id, 8).Add(hash),
            new StorageItem(state));
        snapshot.Add(
            new KeyBuilder(NativeContract.ContractManagement.Id, 12).Add(contractId),
            new StorageItem(hash.ToArray()));
        snapshot.Commit();
        return hash;
    }

    private static void EnqueueSharedBridgeMessage(NeoSystem system)
    {
        using var script = new ScriptBuilder();
        script.EmitDynamicCall(_sharedBridgeHash, "sendMessage", ChainId, MessageReceiver, MessagePayload);
        var transaction = new Neo.Network.P2P.Payloads.Transaction
        {
            Version = 0,
            Nonce = 1,
            SystemFee = 0,
            NetworkFee = 0,
            ValidUntilBlock = 1,
            Signers =
            [
                new Neo.Network.P2P.Payloads.Signer
                {
                    Account = MessageSender,
                    Scopes = Neo.Network.P2P.Payloads.WitnessScope.Global,
                },
            ],
            Attributes = [],
            Script = script.ToArray(),
            Witnesses = [],
        };

        using var snapshot = system.GetSnapshotCache();
        using var engine = ApplicationEngine.Run(
            transaction.Script, snapshot, transaction, settings: system.Settings);
        Assert.AreEqual(VMState.HALT, engine.State, engine.FaultException?.ToString());
        snapshot.Commit();
    }

    private static ProbeMethod ReturnMessage(string name) => new(
        name,
        "ByteArray",
        new[]
        {
            new ProbeParameter("targetChainId", "Integer"),
            new ProbeParameter("nonce", "Integer"),
        },
        script => script.EmitPush(CanonicalMessage));

    private static ProbeMethod ReturnBoolean(string name, bool value) => new(
        name,
        "Boolean",
        new[] { new ProbeParameter("messageHash", "Hash256") },
        script => script.EmitPush(value));

    private static ProbeMethod Fault(string name)
    {
        var parameters = name == "isConsumed"
            ? new[] { new ProbeParameter("messageHash", "Hash256") }
            : new[]
            {
                new ProbeParameter("targetChainId", "Integer"),
                new ProbeParameter("nonce", "Integer"),
            };
        return new ProbeMethod(name, "ByteArray", parameters, script => script.Emit(OpCode.ABORT));
    }

    private static ProtocolSettings CreateProtocolSettings() => ProtocolSettings.Default with
    {
        Network = 0x4E34_5254,
        StandbyCommittee = new[]
        {
            ECPoint.Parse(
                "0278ed78c917797b637a7ed6e7a9d94e8c408444c41ee4c0a0f310a256b9271eda",
                ECCurve.Secp256r1),
        },
        ValidatorsCount = 1,
        SeedList = Array.Empty<string>(),
    };

    private static int ReserveLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static void DisposeAndClearAutoLoadedPlugins()
    {
        foreach (var plugin in Plugin.Plugins.ToArray())
        {
            try { plugin.Dispose(); }
            catch { }
        }
        Plugin.Plugins.Clear();
    }

    private sealed record ProbeParameter(string Name, string Type);

    private sealed record ProbeMethod(
        string Name,
        string ReturnType,
        ProbeParameter[] Parameters,
        Action<ScriptBuilder> WriteBody);
}
