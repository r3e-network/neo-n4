using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class NeoHubMultisigVerifier(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""NeoHub.MultisigVerifier"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""_deploy"",""parameters"":[{""name"":""data"",""type"":""Any""},{""name"":""update"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":0,""safe"":false},{""name"":""getOwner"",""parameters"":[],""returntype"":""Hash160"",""offset"":135,""safe"":true},{""name"":""isGovernanceLocked"",""parameters"":[],""returntype"":""Boolean"",""offset"":234,""safe"":true},{""name"":""lockGovernance"",""parameters"":[],""returntype"":""Void"",""offset"":246,""safe"":false},{""name"":""setOwner"",""parameters"":[{""name"":""newOwner"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":495,""safe"":false},{""name"":""getGovernanceController"",""parameters"":[],""returntype"":""Hash160"",""offset"":415,""safe"":true},{""name"":""setGovernanceController"",""parameters"":[{""name"":""controller"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":641,""safe"":false},{""name"":""getMinQuorum"",""parameters"":[],""returntype"":""Integer"",""offset"":803,""safe"":true},{""name"":""setMinQuorum"",""parameters"":[{""name"":""minQuorum"",""type"":""Integer""}],""returntype"":""Void"",""offset"":865,""safe"":false},{""name"":""getChainMinQuorum"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":1026,""safe"":true},{""name"":""setChainMinQuorum"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""minQuorum"",""type"":""Integer""}],""returntype"":""Void"",""offset"":1176,""safe"":false},{""name"":""executeGovernanceProposal"",""parameters"":[{""name"":""action"",""type"":""ByteArray""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":1378,""safe"":false},{""name"":""buildSetMinQuorumAction"",""parameters"":[{""name"":""minQuorum"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":3149,""safe"":true},{""name"":""buildSetChainMinQuorumAction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""minQuorum"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":3736,""safe"":true},{""name"":""buildSetGovernanceControllerAction"",""parameters"":[{""name"":""controller"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":4074,""safe"":true},{""name"":""verifyMultisigProof"",""parameters"":[{""name"":""commitmentBytes"",""type"":""ByteArray""}],""returntype"":""Boolean"",""offset"":4387,""safe"":true},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":5854,""safe"":false}],""events"":[{""name"":""OwnerChanged"",""parameters"":[{""name"":""arg1"",""type"":""Hash160""},{""name"":""arg2"",""type"":""Hash160""}]},{""name"":""GovernanceControllerSet"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]},{""name"":""MinQuorumSet"",""parameters"":[{""name"":""obj"",""type"":""Integer""}]},{""name"":""ChainMinQuorumSet"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""}]},{""name"":""GovernanceLocked"",""parameters"":[]}]},""permissions"":[{""contract"":""*"",""methods"":""*""}],""trusts"":[],""extra"":{""Author"":""R3E Network"",""Description"":""Multisig attestation verifier for Neo Elastic Network."",""Version"":""0.1.0"",""Sourcecode"":""https://github.com/r3e-network/neo-n4/tree/master/contracts/NeoHub.MultisigVerifier"",""nef"":{""optimization"":""Basic""}}}");

    /// <summary>
    /// Optimization: "Basic"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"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IkF4aM55aM6YJgUJIj5oSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcEVoecq1JL0IIgJAVwACeHnOeHkRnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ/OGKhKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfknh5Ep5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfziCoSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn5J4eROeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn84AGKhKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfkkoQLgQiDkoD/////wAAAAAyDAP/////AAAAAJFAVwECeMp5ypckJgwhZ292ZXJuYW5jZSBhY3Rpb24gbGVuZ3RoIG1pc21hdGNo4BBwImN4aM55aM6XJCcMImdvdmVybmFuY2UgYWN0aW9uIHBheWxvYWQgbWlzbWF0Y2jgaEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3BFaHnKtSSbQFcCAVjKFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfiHAQcSI+WGnOSmhpUdBFaUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FFaVjKtSTAaFjKeFM0BmgiAkBXAAN6ShAuBCIISgH/ADIGAf8AkUp4eVHQRXoYqUoQLgQiCEoB/wAyBgH/AJFKeHkRnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EV6IKlKEC4EIghKAf8AMgYB/wCRSnh5Ep5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFegAYqUoQLgQiCEoB/wAyBgH/AJFKeHkTnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVAVwICGYhweEpoEFHQRRBxI7EAAAB5GGmgSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn6lKEC4EIghKAf8AMgYB/wCRSmgRaZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFaUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FFaRi1JVH///9oIgJAVwICWcoYnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+IcBBxIj5Zac5KaGlR0EVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVpWcq1JMBoWcp4UzW7/f//aFnKFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfeVM1gf3//2giAkDbKErYJAlKygAUKAM6QFcCA3qIcBBxIm54eWmeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn85KaGlR0EVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVperUkkWgiAkBXAwF4StkoJAZFCSIGygAUsyQFCSIGeBCzqiQiDB1pbnZhbGlkIGdvdmVybmFuY2UgY29udHJvbGxlcuBaygAUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+IcBBxIj5aac5KaGlR0EVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVpWsq1JMB42zBxEHIib2lqzkpoWspqnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfckVqABS1JI9oIgJA2zBAVxIBeAuXJgUIIgh4ygFBAbUmCAkjLQMAAHgBPAHOEZgmCAkjHgMAADVU8P//cGgMFAAAAAAAAAAAAAAAAAAAAAAAAAAAlyYICSP4AgAAAT0BeDXwAgAAcWkQtiYFCCIJaQIAABAAtyYICSPXAgAAeMoBQQFpnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+YJggJI5kCAABpAUEBeDWW/f//cmrKE7UmCAkjggIAAGoQzhGYJggJI3UCAAARajWjAwAAc2sQlyYFCCIHawEAAbcmCAkjWAIAABNrAGGgSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdGrKbJgmCAkj6QEAABB4NeH3//91bRCXJggJI9YBAABtNW7x//92bhCXJgUIIgVrbrUmCAkjvAEAAAAgARwBeDW4/P//dwdvBzVcAwAAdwgQdwkTdwprxAB3CxB3DCOHAQAAACFvCmo1kPz//3cNbwoAIZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSncKRQBAbwpqNU38//93Dm8KAECeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0p3CkVvDRDOEpgkBQkiCG8NEM4TmCYHI7QAAABvDW8Jbws1pwIAACYHI6IAAABvDdsoStgkCUrKACEoAzp3D28PbRLAFQwVaXNTZXF1ZW5jZXJSZWdpc3RlcmVkaEFifVtSdxBvEKomBCJiABdvDtsobw9vCNsoNwAAdxFvEaomBCJKbw1KbwtvCVHQRW8JSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdwlFbwluuCYFCCJDbwxKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ93DEVvDGu1JXr+//8JIgJAVwACeHnOeHkRnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ/OGKhKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfknh5Ep5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfziCoSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn5J4eROeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn84AGKhKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfkkBXAAJ4ec54eRGeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn84YqEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+SShAuBCIKSgL//wAAMggC//8AAJFAVwABW3iLQItAVwQDEHAjlwAAAHhoznFpC5cmBCJWCHIQcyJEaWvOemvOmCYICUpyRSI7a0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NFawAhtSS6aiYFCCJAaEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3BFaHm1JWv///8JIgJA2yhK2CQJSsoAISgDOkA3AABA2yhAVgQMCE40QVRUU1Qx2zBjDBpuZW80LW11bHRpc2lnOnNldE1pblF1b3J1bdswYAwfbmVvNC1tdWx0aXNpZzpzZXRDaGFpbk1pblF1b3J1bdswYQwlbmVvNC1tdWx0aXNpZzpzZXRHb3Zlcm5hbmNlQ29udHJvbGxlctswYkAFHA9o").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Events

    public delegate void delChainMinQuorumSet(BigInteger? arg1, BigInteger? arg2);

    [DisplayName("ChainMinQuorumSet")]
    public event delChainMinQuorumSet? OnChainMinQuorumSet;

    public delegate void delGovernanceControllerSet(UInt160? obj);

    [DisplayName("GovernanceControllerSet")]
    public event delGovernanceControllerSet? OnGovernanceControllerSet;

    public delegate void delGovernanceLocked();

    [DisplayName("GovernanceLocked")]
    public event delGovernanceLocked? OnGovernanceLocked;

    public delegate void delMinQuorumSet(BigInteger? obj);

    [DisplayName("MinQuorumSet")]
    public event delMinQuorumSet? OnMinQuorumSet;

    public delegate void delOwnerChanged(UInt160? arg1, UInt160? arg2);

    [DisplayName("OwnerChanged")]
    public event delOwnerChanged? OnOwnerChanged;

    #endregion

    #region Properties

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract UInt160? GovernanceController { [DisplayName("getGovernanceController")] get; [DisplayName("setGovernanceController")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract BigInteger? MinQuorum { [DisplayName("getMinQuorum")] get; [DisplayName("setMinQuorum")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract UInt160? Owner { [DisplayName("getOwner")] get; [DisplayName("setOwner")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract bool? IsGovernanceLocked { [DisplayName("isGovernanceLocked")] get; }

    #endregion

    #region Safe methods

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetChainMinQuorumAction")]
    public abstract byte[]? BuildSetChainMinQuorumAction(BigInteger? chainId, BigInteger? minQuorum);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetGovernanceControllerAction")]
    public abstract byte[]? BuildSetGovernanceControllerAction(UInt160? controller);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetMinQuorumAction")]
    public abstract byte[]? BuildSetMinQuorumAction(BigInteger? minQuorum);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getChainMinQuorum")]
    public abstract BigInteger? GetChainMinQuorum(BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("verifyMultisigProof")]
    public abstract bool? VerifyMultisigProof(byte[]? commitmentBytes);

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("executeGovernanceProposal")]
    public abstract void ExecuteGovernanceProposal(byte[]? action, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("lockGovernance")]
    public abstract void LockGovernance();

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("setChainMinQuorum")]
    public abstract void SetChainMinQuorum(BigInteger? chainId, BigInteger? minQuorum);

    #endregion
}
