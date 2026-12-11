using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class NeoHubSp1Groth16Verifier(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""NeoHub.Sp1Groth16Verifier"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""_deploy"",""parameters"":[{""name"":""data"",""type"":""Any""},{""name"":""update"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":0,""safe"":false},{""name"":""getVerifierSelector"",""parameters"":[],""returntype"":""ByteArray"",""offset"":687,""safe"":true},{""name"":""getRecursionVkRoot"",""parameters"":[],""returntype"":""ByteArray"",""offset"":699,""safe"":true},{""name"":""verifyZkProof"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""},{""name"":""verificationKeyId"",""type"":""ByteArray""},{""name"":""publicInputHash"",""type"":""ByteArray""},{""name"":""proofBytes"",""type"":""ByteArray""}],""returntype"":""Boolean"",""offset"":702,""safe"":true},{""name"":""verifyGatewayZkProof"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""},{""name"":""verificationKeyId"",""type"":""ByteArray""},{""name"":""publicInputHash"",""type"":""ByteArray""},{""name"":""proofBytes"",""type"":""ByteArray""}],""returntype"":""Boolean"",""offset"":2476,""safe"":true},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":2497,""safe"":false}],""events"":[]},""permissions"":[{""contract"":""0x726cb6e0cd8628a1350a611384688911ab75f51b"",""methods"":[""bn254Add"",""bn254Deserialize"",""bn254Equal"",""bn254Mul"",""bn254Pairing"",""bn254Serialize"",""sha256""]}],""trusts"":[],""extra"":{""Author"":""R3E Network"",""Description"":""SP1 6.2.1 SDK v6.1-compatible Groth16/BN254 verifier for Neo N4 batch proofs."",""Version"":""0.1.0"",""Sourcecode"":""https://github.com/r3e-network/neo-n4/tree/master/contracts/NeoHub.Sp1Groth16Verifier"",""nef"":{""optimization"":""Basic""}}}");

    /// <summary>
    /// Optimization: "Basic"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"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").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Properties

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract byte[]? RecursionVkRoot { [DisplayName("getRecursionVkRoot")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract byte[]? VerifierSelector { [DisplayName("getVerifierSelector")] get; }

    #endregion

    #region Safe methods

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("verifyGatewayZkProof")]
    public abstract bool? VerifyGatewayZkProof(BigInteger? proofSystem, byte[]? verificationKeyId, byte[]? publicInputHash, byte[]? proofBytes);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("verifyZkProof")]
    public abstract bool? VerifyZkProof(BigInteger? proofSystem, byte[]? verificationKeyId, byte[]? publicInputHash, byte[]? proofBytes);

    #endregion

    #region Unsafe methods

    #endregion
}
