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
/// See doc.md §10 and §14.1. The production path runs the pinned SharedBridge NEF and executes
/// its real <c>sendMessage</c>. Minimal NeoVM probes verify that missing or faulting canonical
/// methods fail closed even when a non-canonical fallback method could return valid bytes.
/// </remarks>
[TestClass]
[DoNotParallelize]
public sealed class UT_RpcMessageRouter_RealNode
{
    private const uint ChainId = 4242;
    private const ulong Nonce = 1;
    private const int SharedBridgeContractId = 100;
    private const int NonCanonicalContractId = 101;
    private const int FaultingCanonicalContractId = 103;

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
    private static UInt160 _nonCanonicalHash = null!;
    private static UInt160 _faultingCanonicalHash = null!;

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

            _nonCanonicalHash = InstallProbe(
                _system,
                NonCanonicalContractId,
                "Neo.L2.Tests.NonCanonicalRouter",
                ReturnMessage("getL1ToL2"));
            _faultingCanonicalHash = InstallProbe(
                _system,
                FaultingCanonicalContractId,
                "Neo.L2.Tests.FaultingCanonicalRouter",
                Fault("getL1ToL2Message"),
                ReturnMessage("getL1ToL2"));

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
    public async Task SharedBridge_RealHttp_ReadsCanonicalMessage()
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
    public async Task NonCanonicalAbi_RealMissingMethod_FailsClosedWithoutFallback()
    {
        using var rpc = CreateRpcClient();
        using var router = CreateRouter(rpc, _nonCanonicalHash);
        var exception = await Assert.ThrowsExactlyAsync<RpcContractReadException>(
            () => router.DequeueL1MessagesAsync(ChainId, maxMessages: 10).AsTask());

        Assert.IsTrue(exception.IsMissingMethod);
        Assert.AreEqual("getL1ToL2Message", exception.ContractMethod);
    }

    [TestMethod]
    public async Task CanonicalAbi_RealVmFault_DoesNotFallBack()
    {
        await AssertVmFaultAsync(_faultingCanonicalHash, "getL1ToL2Message");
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

    private static ProbeMethod Fault(string name) => new(
        name,
        "ByteArray",
        new[]
        {
            new ProbeParameter("targetChainId", "Integer"),
            new ProbeParameter("nonce", "Integer"),
        },
        script => script.Emit(OpCode.ABORT));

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
