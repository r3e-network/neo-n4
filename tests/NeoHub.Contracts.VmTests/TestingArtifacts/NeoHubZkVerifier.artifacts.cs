using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class NeoHubZkVerifier(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""NeoHub.ZkVerifier"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""_deploy"",""parameters"":[{""name"":""data"",""type"":""Any""},{""name"":""update"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":0,""safe"":false},{""name"":""getOwner"",""parameters"":[],""returntype"":""Hash160"",""offset"":105,""safe"":true},{""name"":""setOwner"",""parameters"":[{""name"":""newOwner"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":204,""safe"":false},{""name"":""isRegistryLocked"",""parameters"":[],""returntype"":""Boolean"",""offset"":348,""safe"":true},{""name"":""lockRegistry"",""parameters"":[],""returntype"":""Void"",""offset"":363,""safe"":false},{""name"":""registerVerificationKey"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""},{""name"":""verificationKeyId"",""type"":""Hash256""},{""name"":""allowed"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":493,""safe"":false},{""name"":""isVerificationKeyRegistered"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""},{""name"":""verificationKeyId"",""type"":""Hash256""}],""returntype"":""Boolean"",""offset"":1293,""safe"":true},{""name"":""registerProofVerifier"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""},{""name"":""verifier"",""type"":""Hash160""},{""name"":""allowed"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":1313,""safe"":false},{""name"":""getProofVerifier"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""}],""returntype"":""Hash160"",""offset"":1604,""safe"":true},{""name"":""registerMultisigVerifier"",""parameters"":[{""name"":""verifier"",""type"":""Hash160""},{""name"":""allowed"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":1660,""safe"":false},{""name"":""getMultisigVerifier"",""parameters"":[],""returntype"":""Hash160"",""offset"":1833,""safe"":true},{""name"":""setEnvelopeOnlyAllowed"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""},{""name"":""allowed"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":1891,""safe"":false},{""name"":""isEnvelopeOnlyAllowed"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":2196,""safe"":true},{""name"":""disableEnvelopeOnlyPermanently"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""}],""returntype"":""Void"",""offset"":2243,""safe"":false},{""name"":""isEnvelopeOnlyLocked"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":2135,""safe"":true},{""name"":""lockProofSystemConfiguration"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""},{""name"":""verificationKeyId"",""type"":""Hash256""}],""returntype"":""Void"",""offset"":2435,""safe"":false},{""name"":""isProofSystemConfigurationLocked"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":891,""safe"":true},{""name"":""getLockedVerificationKey"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":951,""safe"":true},{""name"":""lockGatewayProofSystemConfiguration"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""},{""name"":""gatewayVerificationKeyId"",""type"":""Hash256""}],""returntype"":""Void"",""offset"":2798,""safe"":false},{""name"":""isGatewayProofSystemConfigurationLocked"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":921,""safe"":true},{""name"":""getLockedGatewayVerificationKey"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":1054,""safe"":true},{""name"":""verifyProof"",""parameters"":[{""name"":""commitmentBytes"",""type"":""ByteArray""}],""returntype"":""Boolean"",""offset"":3221,""safe"":true},{""name"":""verifyZkProof"",""parameters"":[{""name"":""proofSystem"",""type"":""Integer""},{""name"":""verificationKeyId"",""type"":""ByteArray""},{""name"":""publicInputHash"",""type"":""ByteArray""},{""name"":""proofBytes"",""type"":""ByteArray""}],""returntype"":""Boolean"",""offset"":4317,""safe"":true}],""events"":[{""name"":""VerificationKeyRegistered"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash256""},{""name"":""arg3"",""type"":""Boolean""}]},{""name"":""ProofVerifierRegistered"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash160""},{""name"":""arg3"",""type"":""Boolean""}]},{""name"":""MultisigVerifierRegistered"",""parameters"":[{""name"":""arg1"",""type"":""Hash160""},{""name"":""arg2"",""type"":""Boolean""}]},{""name"":""EnvelopeOnlyModeSet"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Boolean""}]},{""name"":""EnvelopeOnlyPermanentlyDisabled"",""parameters"":[{""name"":""obj"",""type"":""Integer""}]},{""name"":""ProofSystemConfigurationLocked"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash256""},{""name"":""arg3"",""type"":""Hash160""}]},{""name"":""GatewayConfigurationLocked"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash256""},{""name"":""arg3"",""type"":""Hash160""}]},{""name"":""RegistryLocked"",""parameters"":[]},{""name"":""OwnerChanged"",""parameters"":[{""name"":""arg1"",""type"":""Hash160""},{""name"":""arg2"",""type"":""Hash160""}]}]},""permissions"":[{""contract"":""*"",""methods"":""*""}],""trusts"":[],""extra"":{""Author"":""R3E Network"",""Description"":""Unified ZK validity verifier router for Neo Elastic Network."",""Version"":""0.2.0"",""Sourcecode"":""https://github.com/r3e-network/neo-n4/tree/master/contracts/NeoHub.ZkVerifier"",""nef"":{""optimization"":""Basic""}}}");

    /// <summary>
    /// Optimization: "Basic"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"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bhC1JgUIIjdqygAmbp5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfmCYFCSJubgAmajVGAgAAdwcAIAEcAXg1OQIAAHcIazV1+v//JgUIIktrNRr4//93CW8JStkoJAZFCSIGygAUsyQFCSIHbwkQs6omJW8Hbwhs2zBrFMAVDA12ZXJpZnlaa1Byb29mbwlBYn1bUiIFCSICQFcCAQE9AXg1nAAAAHBoELYmBQgiCWgCAAAQALcmCAkjgwAAAHjKAUEBaJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfmCYFCSJFNVf4//9xaUrZKCQGRQkiBsoAFLMkBQkiBmkQs6omI3gRwBUME3ZlcmlmeU11bHRpc2lnUHJvb2ZpQWJ9W1IiBQkiAkBXAAJ4ec54eRGeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn84YqEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+SeHkSnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ/OIKhKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfknh5E55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfzgAYqEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+SQEFifVtSQFcCA3qIcBBxIm54eWmeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn85KaGlR0EVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVperUkkWgiAkDbKErYJAlKygAgKAM6QFcDBHgQlyYFCCIFeBS3JggJIwcBAAB5C5cmBQgiB3nKACCYJggJI/IAAAB6C5cmBQgiB3rKACCYJggJI90AAAB7C5cmBQgiBnvKEJcmCAkjyQAAAHg1EvX//3BoStkoJAZFCSIGygAUs6omBQgiBWgQsyYICSOjAAAAeDVR8v//NUPv//9xaQuYJjd5EGnbMDWJAAAAqiYFCSJ/e3p5eBTAFQwUdmVyaWZ5R2F0ZXdheVprUHJvb2ZoQWJ9W1IiWng17fH//zX97v//cmoLmCYReRBq2zA0Q6omBQkiPCIcedsoStgkCUrKACAoAzp4NUHz//+qJgUJIiB7enl4FMAVDA12ZXJpZnlaa1Byb29maEFifVtSIgJAVwEDeAuXJgUIIgV6C5cmCAkjwwAAAHkQtSYFCCI3eXrKnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ94yrcmBQkifhBwInF4eWieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn856aM6YJgUJIj5oSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcEVoesq1JI0IIgJAe+EROA==").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Events

    public delegate void delEnvelopeOnlyModeSet(BigInteger? arg1, bool? arg2);

    [DisplayName("EnvelopeOnlyModeSet")]
    public event delEnvelopeOnlyModeSet? OnEnvelopeOnlyModeSet;

    public delegate void delEnvelopeOnlyPermanentlyDisabled(BigInteger? obj);

    [DisplayName("EnvelopeOnlyPermanentlyDisabled")]
    public event delEnvelopeOnlyPermanentlyDisabled? OnEnvelopeOnlyPermanentlyDisabled;

    public delegate void delGatewayConfigurationLocked(BigInteger? arg1, UInt256? arg2, UInt160? arg3);

    [DisplayName("GatewayConfigurationLocked")]
    public event delGatewayConfigurationLocked? OnGatewayConfigurationLocked;

    public delegate void delMultisigVerifierRegistered(UInt160? arg1, bool? arg2);

    [DisplayName("MultisigVerifierRegistered")]
    public event delMultisigVerifierRegistered? OnMultisigVerifierRegistered;

    public delegate void delOwnerChanged(UInt160? arg1, UInt160? arg2);

    [DisplayName("OwnerChanged")]
    public event delOwnerChanged? OnOwnerChanged;

    public delegate void delProofSystemConfigurationLocked(BigInteger? arg1, UInt256? arg2, UInt160? arg3);

    [DisplayName("ProofSystemConfigurationLocked")]
    public event delProofSystemConfigurationLocked? OnProofSystemConfigurationLocked;

    public delegate void delProofVerifierRegistered(BigInteger? arg1, UInt160? arg2, bool? arg3);

    [DisplayName("ProofVerifierRegistered")]
    public event delProofVerifierRegistered? OnProofVerifierRegistered;

    public delegate void delRegistryLocked();

    [DisplayName("RegistryLocked")]
    public event delRegistryLocked? OnRegistryLocked;

    public delegate void delVerificationKeyRegistered(BigInteger? arg1, UInt256? arg2, bool? arg3);

    [DisplayName("VerificationKeyRegistered")]
    public event delVerificationKeyRegistered? OnVerificationKeyRegistered;

    #endregion

    #region Properties

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract UInt160? MultisigVerifier { [DisplayName("getMultisigVerifier")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract UInt160? Owner { [DisplayName("getOwner")] get; [DisplayName("setOwner")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract bool? IsRegistryLocked { [DisplayName("isRegistryLocked")] get; }

    #endregion

    #region Safe methods

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getLockedGatewayVerificationKey")]
    public abstract UInt256? GetLockedGatewayVerificationKey(BigInteger? proofSystem);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getLockedVerificationKey")]
    public abstract UInt256? GetLockedVerificationKey(BigInteger? proofSystem);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getProofVerifier")]
    public abstract UInt160? GetProofVerifier(BigInteger? proofSystem);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isEnvelopeOnlyAllowed")]
    public abstract bool? IsEnvelopeOnlyAllowed(BigInteger? proofSystem);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isEnvelopeOnlyLocked")]
    public abstract bool? IsEnvelopeOnlyLocked(BigInteger? proofSystem);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isGatewayProofSystemConfigurationLocked")]
    public abstract bool? IsGatewayProofSystemConfigurationLocked(BigInteger? proofSystem);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isProofSystemConfigurationLocked")]
    public abstract bool? IsProofSystemConfigurationLocked(BigInteger? proofSystem);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isVerificationKeyRegistered")]
    public abstract bool? IsVerificationKeyRegistered(BigInteger? proofSystem, UInt256? verificationKeyId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("verifyProof")]
    public abstract bool? VerifyProof(byte[]? commitmentBytes);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("verifyZkProof")]
    public abstract bool? VerifyZkProof(BigInteger? proofSystem, byte[]? verificationKeyId, byte[]? publicInputHash, byte[]? proofBytes);

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("disableEnvelopeOnlyPermanently")]
    public abstract void DisableEnvelopeOnlyPermanently(BigInteger? proofSystem);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("lockGatewayProofSystemConfiguration")]
    public abstract void LockGatewayProofSystemConfiguration(BigInteger? proofSystem, UInt256? gatewayVerificationKeyId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("lockProofSystemConfiguration")]
    public abstract void LockProofSystemConfiguration(BigInteger? proofSystem, UInt256? verificationKeyId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("lockRegistry")]
    public abstract void LockRegistry();

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("registerMultisigVerifier")]
    public abstract void RegisterMultisigVerifier(UInt160? verifier, bool? allowed);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("registerProofVerifier")]
    public abstract void RegisterProofVerifier(BigInteger? proofSystem, UInt160? verifier, bool? allowed);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("registerVerificationKey")]
    public abstract void RegisterVerificationKey(BigInteger? proofSystem, UInt256? verificationKeyId, bool? allowed);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("setEnvelopeOnlyAllowed")]
    public abstract void SetEnvelopeOnlyAllowed(BigInteger? proofSystem, bool? allowed);

    #endregion
}
