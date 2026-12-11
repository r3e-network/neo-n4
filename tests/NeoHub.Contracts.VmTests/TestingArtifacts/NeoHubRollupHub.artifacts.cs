using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class NeoHubRollupHub(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""NeoHub.RollupHub"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""_deploy"",""parameters"":[{""name"":""data"",""type"":""Any""},{""name"":""update"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":0,""safe"":false},{""name"":""registerChain"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""configBytes"",""type"":""ByteArray""},{""name"":""genesisStateRoot"",""type"":""Hash256""}],""returntype"":""Void"",""offset"":174,""safe"":false},{""name"":""updateChain"",""parameters"":[{""name"":""configBytes"",""type"":""ByteArray""}],""returntype"":""Void"",""offset"":1706,""safe"":false},{""name"":""pauseChain"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":1899,""safe"":false},{""name"":""resumeChain"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":2057,""safe"":false},{""name"":""isPermissionlessExitEnabled"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":2212,""safe"":true},{""name"":""getChainConfig"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":2246,""safe"":true},{""name"":""isActive"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":2276,""safe"":true},{""name"":""getSecurityLevel"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":2330,""safe"":true},{""name"":""getGenesisStateRoot"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":2384,""safe"":true},{""name"":""recordBatchDA"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""daCommitment"",""type"":""Hash256""},{""name"":""firstBlock"",""type"":""Integer""},{""name"":""lastBlock"",""type"":""Integer""}],""returntype"":""Void"",""offset"":2455,""safe"":false},{""name"":""getBatchDACommitment"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":3030,""safe"":true},{""name"":""isBatchDAAvailable"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":3102,""safe"":true},{""name"":""isProofTypeCompatible"",""parameters"":[{""name"":""securityLevel"",""type"":""Integer""},{""name"":""proofType"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":3122,""safe"":true},{""name"":""lockGovernance"",""parameters"":[],""returntype"":""Void"",""offset"":3788,""safe"":false},{""name"":""isGovernanceLocked"",""parameters"":[],""returntype"":""Boolean"",""offset"":342,""safe"":true},{""name"":""getCanonicalStateRoot"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":5059,""safe"":true},{""name"":""getLatestFinalizedBatchNumber"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":5164,""safe"":true},{""name"":""getBatchStatus"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":5244,""safe"":true},{""name"":""getBatchCommitment"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":5286,""safe"":true},{""name"":""getOwner"",""parameters"":[],""returntype"":""Hash160"",""offset"":243,""safe"":true},{""name"":""setOwner"",""parameters"":[{""name"":""newOwner"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":5327,""safe"":false},{""name"":""getVerifierRegistry"",""parameters"":[],""returntype"":""Hash160"",""offset"":5440,""safe"":true},{""name"":""setGovernanceController"",""parameters"":[{""name"":""controller"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":5636,""safe"":false},{""name"":""getGovernanceController"",""parameters"":[],""returntype"":""Hash160"",""offset"":4024,""safe"":true},{""name"":""enqueueForcedTransaction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""transactionBytes"",""type"":""ByteArray""},{""name"":""transactionHash"",""type"":""Hash256""}],""returntype"":""Integer"",""offset"":6480,""safe"":false},{""name"":""consume"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""},{""name"":""siblings"",""type"":""Array""},{""name"":""leafIndex"",""type"":""Integer""}],""returntype"":""Void"",""offset"":15020,""safe"":false},{""name"":""reportCensorship"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":16363,""safe"":false},{""name"":""getForcedInclusion"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":17448,""safe"":true},{""name"":""isConsumed"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":16538,""safe"":true},{""name"":""isCensorshipReported"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":17801,""safe"":true},{""name"":""getFee"",""parameters"":[],""returntype"":""Integer"",""offset"":14974,""safe"":true},{""name"":""setFee"",""parameters"":[{""name"":""fee"",""type"":""Integer""}],""returntype"":""Void"",""offset"":17821,""safe"":false},{""name"":""onNEP17Payment"",""parameters"":[{""name"":""from"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""},{""name"":""data"",""type"":""Any""}],""returntype"":""Void"",""offset"":17925,""safe"":false},{""name"":""withdrawFees"",""parameters"":[{""name"":""recipient"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":18267,""safe"":false},{""name"":""getDeadlineSeconds"",""parameters"":[],""returntype"":""Integer"",""offset"":14177,""safe"":true},{""name"":""setDeadlineSeconds"",""parameters"":[{""name"":""seconds"",""type"":""Integer""}],""returntype"":""Void"",""offset"":18523,""safe"":false},{""name"":""getNextForcedNonce"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":18928,""safe"":true},{""name"":""getPendingForcedCount"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":18938,""safe"":true},{""name"":""publishGatewayGlobalRoot"",""parameters"":[{""name"":""batchEpoch"",""type"":""Integer""},{""name"":""constituentReferences"",""type"":""ByteArray""},{""name"":""globalRoot"",""type"":""Hash256""},{""name"":""constituentCommitmentsRoot"",""type"":""Hash256""},{""name"":""constituentCount"",""type"":""Integer""},{""name"":""aggregationBackendId"",""type"":""Integer""},{""name"":""proofSystem"",""type"":""Integer""},{""name"":""verificationKeyId"",""type"":""Hash256""},{""name"":""replayDomain"",""type"":""Hash256""},{""name"":""aggregatedProof"",""type"":""ByteArray""}],""returntype"":""Boolean"",""offset"":19013,""safe"":false},{""name"":""getGatewayFinalizedThrough"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":22593,""safe"":true},{""name"":""getLatestGlobalEpoch"",""parameters"":[],""returntype"":""Integer"",""offset"":22398,""safe"":true},{""name"":""getGlobalRoot"",""parameters"":[{""name"":""batchEpoch"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":23347,""safe"":true},{""name"":""getGlobalRootProofInputHash"",""parameters"":[{""name"":""batchEpoch"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":23418,""safe"":true},{""name"":""getSharedBridge"",""parameters"":[],""returntype"":""Hash160"",""offset"":4082,""safe"":true},{""name"":""setSharedBridge"",""parameters"":[{""name"":""sharedBridge"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":23489,""safe"":false},{""name"":""buildGlobalRootProofInputHash"",""parameters"":[{""name"":""batchEpoch"",""type"":""Integer""},{""name"":""globalRoot"",""type"":""Hash256""},{""name"":""constituentCommitmentsRoot"",""type"":""Hash256""},{""name"":""constituentCount"",""type"":""Integer""},{""name"":""aggregationBackendId"",""type"":""Integer""},{""name"":""proofSystem"",""type"":""Integer""},{""name"":""verificationKeyId"",""type"":""Hash256""},{""name"":""replayDomain"",""type"":""Hash256""}],""returntype"":""Hash256"",""offset"":22045,""safe"":true},{""name"":""submitAndFinalizeBatch"",""parameters"":[{""name"":""commitmentBytes"",""type"":""ByteArray""},{""name"":""l1MessageHash"",""type"":""ByteArray""},{""name"":""blockContextHash"",""type"":""ByteArray""},{""name"":""forcedInclusionCount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":23869,""safe"":false},{""name"":""submitAndFinalizeBatchV2"",""parameters"":[{""name"":""commitmentBytes"",""type"":""ByteArray""},{""name"":""l1MessageHash"",""type"":""ByteArray""},{""name"":""blockContextHash"",""type"":""ByteArray""},{""name"":""forcedInclusionCount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":27389,""safe"":false},{""name"":""submitBatch"",""parameters"":[{""name"":""commitmentBytes"",""type"":""ByteArray""},{""name"":""l1MessageHash"",""type"":""ByteArray""},{""name"":""blockContextHash"",""type"":""ByteArray""},{""name"":""forcedInclusionCount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":27403,""safe"":false},{""name"":""submitBatchV2"",""parameters"":[{""name"":""commitmentBytes"",""type"":""ByteArray""},{""name"":""l1MessageHash"",""type"":""ByteArray""},{""name"":""blockContextHash"",""type"":""ByteArray""},{""name"":""forcedInclusionCount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":27584,""safe"":false},{""name"":""finalizeBatch"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Void"",""offset"":27595,""safe"":false},{""name"":""revertBatch"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Void"",""offset"":27908,""safe"":false},{""name"":""executeGovernanceProposal"",""parameters"":[{""name"":""action"",""type"":""ByteArray""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":28870,""safe"":false},{""name"":""computeForcedQueueBinding"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""startNonce"",""type"":""Integer""},{""name"":""count"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":26392,""safe"":true},{""name"":""buildRevertBatchAction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":32241,""safe"":true},{""name"":""buildFinalizeBatchAction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":32546,""safe"":true},{""name"":""buildRegisterChainAction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""configBytes"",""type"":""ByteArray""},{""name"":""genesisStateRoot"",""type"":""Hash256""}],""returntype"":""ByteArray"",""offset"":32861,""safe"":true},{""name"":""buildUpdateChainAction"",""parameters"":[{""name"":""configBytes"",""type"":""ByteArray""}],""returntype"":""ByteArray"",""offset"":33071,""safe"":true},{""name"":""buildSetChainActiveAction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""active"",""type"":""Boolean""}],""returntype"":""ByteArray"",""offset"":32558,""safe"":true},{""name"":""buildSetSharedBridgeAction"",""parameters"":[{""name"":""bridge"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":33387,""safe"":true},{""name"":""buildSetGovernanceControllerAction"",""parameters"":[{""name"":""controller"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":33447,""safe"":true},{""name"":""buildSetFeeAction"",""parameters"":[{""name"":""fee"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":33516,""safe"":true},{""name"":""buildSetDeadlineSecondsAction"",""parameters"":[{""name"":""seconds"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":33617,""safe"":true},{""name"":""buildWithdrawFeesAction"",""parameters"":[{""name"":""recipient"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":33638,""safe"":true},{""name"":""verifyL2ToL1MessageWithProof"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""messageHash"",""type"":""Hash256""},{""name"":""siblings"",""type"":""Array""},{""name"":""leafIndex"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":33913,""safe"":true},{""name"":""verifyWithdrawalLeaf"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""leafHash"",""type"":""Hash256""}],""returntype"":""Boolean"",""offset"":34112,""safe"":true},{""name"":""verifyWithdrawalLeafAt"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""leafHash"",""type"":""Hash256""}],""returntype"":""Boolean"",""offset"":34130,""safe"":true},{""name"":""verifyWithdrawalLeafWithProof"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""leafHash"",""type"":""Hash256""},{""name"":""siblings"",""type"":""Array""},{""name"":""leafIndex"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":34188,""safe"":true},{""name"":""verifyEmergencyWithdrawalLeafWithProof"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""leafHash"",""type"":""Hash256""},{""name"":""siblings"",""type"":""Array""},{""name"":""leafIndex"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":34252,""safe"":true},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":34316,""safe"":false}],""events"":[{""name"":""ChainRegistered"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""ByteArray""}]},{""name"":""ChainStatusChanged"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Boolean""}]},{""name"":""GenesisRootRegistered"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash256""}]},{""name"":""BatchSubmitted"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash256""}]},{""name"":""BatchFinalized"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash256""}]},{""name"":""ForcedTransactionEnqueued"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash160""},{""name"":""arg4"",""type"":""Hash256""}]},{""name"":""ForcedTxConsumed"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""}]},{""name"":""CensorshipReported"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""}]},{""name"":""ForcedTransactionsConsumed"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Integer""}]},{""name"":""GlobalRootPublished"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash256""}]},{""name"":""GlobalRootProofAccepted"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash256""},{""name"":""arg3"",""type"":""Hash256""}]},{""name"":""BatchReverted"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""}]},{""name"":""GovernanceLocked"",""parameters"":[]},{""name"":""FeesWithdrawn"",""parameters"":[{""name"":""arg1"",""type"":""Hash160""},{""name"":""arg2"",""type"":""Integer""}]},{""name"":""SharedBridgeChanged"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]},{""name"":""GovernanceControllerChanged"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]}]},""permissions"":[{""contract"":""*"",""methods"":""*""}],""trusts"":[],""extra"":{""Author"":""R3E Network"",""Description"":""Consolidated L1 Rollup Hub for Neo Elastic Network."",""Version"":""0.1.0"",""Sourcecode"":""https://github.com/r3e-network/neo-n4/tree/master/contracts/NeoHub.RollupHub"",""nef"":{""optimization"":""Basic""}}}");

    /// <summary>
    /// Optimization: "Basic"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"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BCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFeiCpShAuBCIISgH/ADIGAf8AkUp4eRKeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRXoAGKlKEC4EIghKAf8AMgYB/wCRSnh5E55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFQFcAA3pKEC4EIghKAf8AMgYB/wCRSnh5UdBFehipShAuBCIISgH/ADIGAf8AkUp4eRGeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRXogqUoQLgQiCEoB/wAyBgH/AJFKeHkSnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EV6ABipShAuBCIISgH/ADIGAf8AkUp4eROeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRXoAIKlKEC4EIghKAf8AMgYB/wCRSnh5FJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFegAoqUoQLgQiCEoB/wAyBgH/AJFKeHkVnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EV6ADCpShAuBCIISgH/ADIGAf8AkUp4eRaeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRXoAOKlKEC4EIghKAf8AMgYB/wCRSnh5F55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFQFcCAXg0WTVh7f//cGgLmCYQaErYJAlKygAgKAM6Ij94NaXy//81Qu3//3FpC5gkIAwbZ2VuZXNpcyByb290IG5vdCByZWdpc3RlcmVk4GlK2CQJSsoAICgDOiICQFcAAXgAIDXe8f//QFcBAXg0NTX47P//cGgLlyYFECIkaErYJgZFECIE2yFKEAQAAAAAAAAAAAEAAAAAAAAAuyQDOiICQFcAAXgAITWZ8f//QErYJgZFECIE2yFAVwECeXg0FjWn7P//cGgLlyYFECIFaBDOIgJAVwACeXgAIjX19f//QM5AVwECeXg0FzV97P//cGgLlyYGEIgiBWjbMCICQFcAAnl4ACM1yvX//0BXAAE1Iez//0H4J+yMJBMMDm5vdCBhdXRob3JpemVk4DVn7P//qiQWDBFnb3Zlcm5hbmNlIGxvY2tlZOB4StkoJAZFCSIGygAUsyQFCSIGeBCzqiQSDA1pbnZhbGlkIG93bmVy4HgMAQHbMDVY6///QFcBAAwBAtswNeLr//9waAuXJhoMFAAAAAAAAAAAAAAAAAAAAAAAAAAAIg5oStgkCUrKABQoAzoiAkBXAQF4NDU1quv//3BoC5cmBRAiJGhK2CYGRRAiBNshShAEAAAAAAAAAAABAAAAAAAAALskAzoiAkBXAAF4AEA1S/D//0BXAQF4NDU1Zev//3BoC5cmBRAiJGhK2CYGRRAiBNshShAEAAAAAAAAAAABAAAAAAAAALskAzoiAkBXAAF4AEE1BvD//0BXAAE1T+v//yYhNar5//9B+CfsjCQTDA5ub3QgYXV0aG9yaXplZOAiHzXG6v//Qfgn7IwkEwwObm90IGF1dGhvcml6ZWTgeErZKCQGRQkiBsoAFLMkBQkiBngQs6okIgwdaW52YWxpZCBnb3Zlcm5hbmNlIGNvbnRyb2xsZXLgeAwBQ9swNQnq//94EcAMG0dvdmVybmFuY2VDb250cm9sbGVyQ2hhbmdlZEGVAW9hQFcCATUB+f//cGgMFAAAAAAAAAAAAAAAAAAAAAAAAAAAmCY9eBHAFQwNaXNDaGFpblBhdXNlZGhBYn1bUnFpqiQfDBpjaGFpbiBwYXVzZWQgYnkgZ292ZXJuYW5jZeBAQWJ9W1JAVwACeXgARTVz8///QFcAAnl4AEI1ZvP//0BXAwN5eABNNVnz//9waMoRnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+IcRByIj5oas5KaWpR0EVqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfckVqaMq1JMB6ShAuBCIISgH/ADIGAf8AkUppaMpR0EVpIgJAVwACeXgARjW28v//QFcBAhmIcHhKaBBR0EV5EWg1sfn//2giAkBXAAJ5eABHNZDy//9AVwICEHAQcSP6AAAAaHh5aZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfzhhpoEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+oShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJGSShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJFKcEVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVpGLUlCP///2giAkBXAAN6EJcmBhCIIgZ4eXqMIgJAVwACACB5eDTm2yhK2CQJSsoAICgDOiICQNsoStgkCUrKACAoAzpAVwoDeBC3JB4MGWNoYWluSWQgMCByZXNlcnZlZCBmb3IgTDHgecoQtyQWDBF0cmFuc2FjdGlvbiBlbXB0eeB5ygIAkAEAtiQRDAx0eCB0b28gbGFyZ2XgegwgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACXqiQaDBV0cmFuc2FjdGlvbiBoYXNoIHplcm/geDX97v//JBMMDmNoYWluIGluYWN0aXZl4Hg1tPz//3lwaDU6AgAAcWl6lyQkDB90eEhhc2ggZG9lcyBub3QgbWF0Y2ggZW5jb2RlZFR44EEtUQgwE85yakrZKCQGRQkiBsoAFLMkBQkiBmoQs6okBQkiCGpB+CfsjCQ+DDl0cmFuc2FjdGlvbiBzZW5kZXIgbXVzdCBzaWduIHRoZSBmb3JjZWQtaW5jbHVzaW9uIHJlcXVlc3TgQbfDiAMB6AOhShAuBCIOSgP/////AAAAADIMA/////8AAAAAkXM1nhwAAHRrbJ5KEC4EIg5KA/////8AAAAAMgwD/////wAAAACRdW1ruCQnDCJmb3JjZWQtaW5jbHVzaW9uIGRlYWRsaW5lIG92ZXJmbG934Hg1q/r//3ZtaHpqNXgcAAB3B28Hbng1FB4AAHg1yfr//24RnkoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRUDUEHwAANRUfAAB3CG8IELcnpAAAAGo1wvL//3cJbwk1p+X//wuXJCoMJWZvcmNlZCBmZWUgdHJhbnNmZXIgYWxyZWFkeSBpbiBmbGlnaHTgbwhvCTWwHgAAakHb/qh0bwgLVDcBACQcDBdHQVMgZmVlIHRyYW5zZmVyIGZhaWxlZOBvCTVC5f//C5ckKQwkZm9yY2VkIGZlZSBjYWxsYmFjayBkaWQgbm90IGNvbXBsZXRl4HpqbngUwAwZRm9yY2VkVHJhbnNhY3Rpb25FbnF1ZXVlZEGVAW9hbiICQFcOAXjKAgCQAQC2JCQMH2Nhbm9uaWNhbCB0cmFuc2FjdGlvbiB0b28gbGFyZ2XgEHB4aEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3BQNfYHAAAQlyQkDB91bnN1cHBvcnRlZCB0cmFuc2FjdGlvbiB2ZXJzaW9u4BRoeDX3BwAAaBSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pwRWh4NZcIAABxaBieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pwRWh4NVsIAAByaBieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pwRRRoeDVDBwAAaBSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pwRWkQuCQFCSIFahC4JAUJIllpA/////////9/ap9KAwAAAAAAAACALgQiDkoD/////////38yMgT//////////wAAAAAAAAAAkUoD/////////38yFAQAAAAAAAAAAAEAAAAAAAAAn7YkHQwYaW52YWxpZCB0cmFuc2FjdGlvbiBmZWVz4CBoeDWzCAAAc2sD/////wAAAACRSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3RrACCpSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pwRWwQtyQiDB10cmFuc2FjdGlvbiByZXF1aXJlcyBhIHNpZ25lcuBsxCF1EHYjuAAAABB3ByJmABRobW8Hzng1BwsAAKokIQwcZHVwbGljYXRlIHRyYW5zYWN0aW9uIHNpZ25lcuBvB0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3cHRW8HbrUkmGhKbW5R0EVoeDVRCwAASnBFbkqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3ZFbmy1JUr///8gbJ9KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfaHg1IAcAAEpzRWsD/////wAAAACRSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3ZrACCpSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pwRRB3BxB3CCO5AAAAbwdoeDWXEgAAdwlvCQP/////AAAAAJFKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSncHRW8JACCpSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pwRW8ISpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdwhFbwhutSVI////Av//AABoeDXaBQAASnNFawP/////AAAAAJFKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdwhrACCpSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pwRW8IELckIAwbdHJhbnNhY3Rpb24gc2NyaXB0IGlzIGVtcHR54G8IaHg1CgMAAGhvCJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnBFaHcJIGh4NfoEAABKc0VrA/////8AAAAAkUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ93CmsAIKlKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnBFbwpslyQnDCJ0cmFuc2FjdGlvbiB3aXRuZXNzIGNvdW50IG1pc21hdGNo4BB3CyOwAQAAAQAEaHg1SgQAAEpzRWsD/////wAAAACRSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3cMawAgqUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcEVvDGh4NZ4BAABobwyeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pwRQEABGh4NY8DAABKc0VrA/////8AAAAAkUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ93DWsAIKlKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnBFbw1oeDXjAAAAaG8NnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcEVvC0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3cLRW8Lbwq1JVD+//9oeMqXJB8MGnRyYWlsaW5nIHRyYW5zYWN0aW9uIGJ5dGVz4HgQbwmM2yg3AABK2CQJSsoAICgDOiICQFcAAnkQuCQFCSIGeXjKtSQaDBV0cnVuY2F0ZWQgdHJhbnNhY3Rpb27geHnOIgJAVwADehC4JCYMIW5lZ2F0aXZlIHRyYW5zYWN0aW9uIGZpZWxkIGxlbmd0aOB5ELgkIAwbbmVnYXRpdmUgdHJhbnNhY3Rpb24gb2Zmc2V04Hl4yrYkJQwgdHJhbnNhY3Rpb24gb2Zmc2V0IGV4Y2VlZHMgaW5wdXTgenjKeZ9KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACftiQuDCl0cmFuc2FjdGlvbiBmaWVsZCBleGNlZWRzIHJlbWFpbmluZyBieXRlc+BAVwICGHl4NR////8QcBBxIzoBAABoeWmeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3g1r/7//2kYoEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+oSgMAAAAAAAAAgC4EIg5KA/////////9/MjIE//////////8AAAAAAAAAAJFKA/////////9/MhQEAAAAAAAAAAABAAAAAAAAAJ+SSgMAAAAAAAAAgC4EIg5KA/////////9/MjIE//////////8AAAAAAAAAAJFKA/////////9/MhQEAAAAAAAAAAABAAAAAAAAAJ9KcEVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVpGLUlyP7//2giAkBXBAN4eUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4FQNWr9//9waHFoAfwAtyf7AQAAaAH9AJcmBRIiDWgB/gCXJgUUIgMYcmp5eDVu/f//EEpxRRBzI/4AAABpeWueSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3g1/Pz//2sYoEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+oShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJGSShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJFKcUVrSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VrarUlBP///3lqnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KgUVoAf0AlyYuaQH9ALgkJQwgbm9uLWNhbm9uaWNhbCB0cmFuc2FjdGlvbiB2YXJpbnTgImdoAf4AlyYwaQL//wAAtyQlDCBub24tY2Fub25pY2FsIHRyYW5zYWN0aW9uIHZhcmludOAiMmkD/////wAAAAC3JCUMIG5vbi1jYW5vbmljYWwgdHJhbnNhY3Rpb24gdmFyaW504Gl6ShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJG2JCkMJHRyYW5zYWN0aW9uIGNvbGxlY3Rpb24gZXhjZWVkcyBsaW1pdOB5ACCoSgMAAAAAAAAAgC4EIg5KA/////////9/MjIE//////////8AAAAAAAAAAJFKA/////////9/MhQEAAAAAAAAAAABAAAAAAAAAJ9pShAuBCIOSgP/////AAAAADIMA/////8AAAAAkZIiAkBXAQQQcCOkAAAAeHlonkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ/OeHponkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ/OmCYFCSJAaEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3BFaHu1JV7///8IIgJAVwQCABR5eDUO+v//eQAUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KgUV4eUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4FQNXH5//9waB6REJckBQkiE2gBgACREJcmBQgiB2gBgACXJCcMImludmFsaWQgdHJhbnNhY3Rpb24gd2l0bmVzcyBzY29wZXPgaCCREJgnGwEAACB5eDV7+///cWkD/////wAAAACRSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JpACCpSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qBRWoAFKBKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfeXg1ovj//3lqABSgSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSoFFaAAgkRCYJ8UBAAAgeXg1Wvr//3FpA/////8AAAAAkUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yaQAgqUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KgUVqACGgSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3l4NYH3//8QcyOgAAAAeWsAIaBKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ94NdQBAABrSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VrarUlYv///3lqACGgSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSoFFaABAkRCYJyUBAAAgeXg1j/j//3FpA/////8AAAAAkUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yaQAgqUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KgUUQcyOeAAAAeHlKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+BUDWA9f//EbYkIAwbaW52YWxpZCB3aXRuZXNzIHJ1bGUgYWN0aW9u4BN5eDWmAAAASoFFa0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NFa2q1JWT///95IgJAVwACeHnOEpcmBQgiB3h5zhOXJBwMF2ludmFsaWQgc2VjcDI1NnIxIHBvaW504AAheXg1Vun//9soStgkCUrKACEoAzpBz5mHAkVAQc+ZhwJA2yhK2CQJSsoAISgDOkBXBAN6ELckJwwid2l0bmVzcyBjb25kaXRpb24gbmVzdGluZyB0b28gZGVlcOB4eUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4FQNU/0//9waBCXJml4eUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4FQNRD0//8RtiQmDCFpbnZhbGlkIGJvb2xlYW4gd2l0bmVzcyBjb25kaXRpb27geSM9AgAAaBGXJj96EZ9KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfeXg19f7//yP7AQAAaBKXJgUIIgVoE5cnIgEAACB5eDXn9f//cWkD/////wAAAACRSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JpACCpSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qBRWoQtyQlDCBlbXB0eSB3aXRuZXNzIGNvbmRpdGlvbiBjaGlsZHJlbuAQcyJwehGfSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3l4NQT+//9KgUVrSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VrarUkj3kjzgAAAGgAGJcmBQgiBmgAKJcmPwAUeXg1ivL//3kAFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfIn9oABmXJgUIIgZoACmXJkYAIXl4NT7y//95eDX5/P//eQAhnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ8iLGgAIJckIwwedW5rbm93biB3aXRuZXNzIGNvbmRpdGlvbiB0eXBl4HkiAkBXBgN4eUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4FQNW3x//9wEHFoEZcmCxFKcUUjKgMAAGgAEZcnJQIAABJKcUUYeXg1dvH//3kYnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KgUV4eUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4FQNdrw//9yahCXJgUIIgVqIJcmBQgiBmoAEpcmBQgiBmoAFJcmBQgiBmoAFpcmBQgiBmoAGJcmBQgiBmoAGpcmBQgiBmoAHJcmBQgiBmoAH5cmBQgiB2oB/wCXJCEMHGludmFsaWQgb3JhY2xlIHJlc3BvbnNlIGNvZGXgeXMC//8AAHl4NbXy//90bAP/////AAAAAJFKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdWwAIKlKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSoFFbXl4NQ3w//95bZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSoFFahCXJgUIIjV5axGeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn5ckNwwybm9uLXN1Y2Nlc3Mgb3JhY2xlIHJlc3BvbnNlIG11c3QgaGF2ZSBlbXB0eSByZXN1bHTgIwEBAABoACCXJkcUSnFFFHl4NVDv//95FJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSoFFI7YAAABoACGXJkIAIHl4NQjv//95ACCeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qBRSJtaAAilyZEGEpxRRF5eDW/7v//eRGeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qBRSIlCSQiDB11bmtub3duIHRyYW5zYWN0aW9uIGF0dHJpYnV0ZeBpEJcmBQgiB3ppkRCXJDMMLmR1cGxpY2F0ZSBub24tcmVwZWF0YWJsZSB0cmFuc2FjdGlvbiBhdHRyaWJ1dGXgemmSSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qCRXkAIKhKAwAAAAAAAACALgQiDkoD/////////38yMgT//////////wAAAAAAAAAAkUoD/////////38yFAQAAAAAAAAAAAEAAAAAAAAAn3pKEC4EIg5KA/////8AAAAAMgwD/////wAAAACRkiICQDcAAEDbKEBBLVEIMEBBt8OIA0BXAQAMAUnbMDXByf//cGgLlyYHASAcIhxoStgmBkUQIgTbIUoQAwAAAAABAAAAuyQDOiICQFcEBAA4iHB42zBxEHIiPmlqzkpoalHQRWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yRWoAFLUkwHnbMHIQcyJvamvOSmgAFGueSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRWtKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zRWsAILUkj3rKShAuBCIISgH/ADIGAf8AkUpoADRR0EV6yhipShAuBCIISgH/ADIGAf8AkUpoADVR0EV6yiCpShAuBCIISgH/ADIGAf8AkUpoADZR0EV6ygAYqUoQLgQiCEoB/wAyBgH/AJFKaAA3UdBFFIhze0oQLgQiCEoB/wAyBgH/AJFKaxBR0EV7GKlKEC4EIghKAf8AMgYB/wCRSmsRUdBFeyCpShAuBCIISgH/ADIGAf8AkUprElHQRXsAGKlKEC4EIghKAf8AMgYB/wCRSmsTUdBFaHqLa4siAkCLQFcFA3rKADy4JAUJIgp6ygI8kAEAtiQYDBNlbnRyeSBzaXplIG1pc21hdGNo4HrKAv//AAC3JgkC//8AACIEespweXg1pt3//2gQejWO3///UDUGzf//aHERciPHAAAAesppn0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zawL//wAAtyYJAv//AAAiA2t0anl4NU/d//9saXo1Kt///1A1osz//2lsnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcUVqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfckVpesq1JTr///9AVwACeXhBm/ZnzkHmPxiEQEHmPxiEQFcBAAwBSNswNaTG//9waAuXJgUQIg1oStgmBkUQIgTbISICQDcBAEBB2/6odEBXCwV4ELckIQwcY2hhaW5JZCAwIGlzIHJlc2VydmVkIGZvciBMMeB6eDWl2v//lyQjDB5mb3JjZWQgdHJhbnNhY3Rpb24gcXVldWUgb3JkZXLgeDUt2f//cHkQtyQFCSIFeWiXJDYMMWNvbnN1bWUgbXVzdCByZWZlcmVuY2UgdGhlIGxhdGVzdCBmaW5hbGl6ZWQgYmF0Y2jgaBGeShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJF4NUzZ//81r8X//wuXJDYMMWNhbm5vdCBjb25zdW1lIHdoaWxlIGEgbmV3ZXIgcGVuZGluZyBiYXRjaCBleGlzdHPgewuYJBYMEXNpYmxpbmdzIHJlcXVpcmVk4HtxacoAQLYkEwwOcHJvb2YgdG9vIGRlZXDgeng1Odv//zU4xf//cmoLmCQUDA9lbnRyeSBub3QgZm91bmTgatswc2s14gEAAEUAFGs1DN3//3R6eDWx2///dW01/sT//wuXJBUMEGFscmVhZHkgY29uc3VtZWTgDAEB2zBtNUbK//95eDVt2P//NdDE//92bguYJBQMD2JhdGNoIG5vdCBmb3VuZOB5eDUD2P//E5ckGAwTYmF0Y2ggbm90IGZpbmFsaXplZOAAIABcbtswNXfc///bKErYJAlKygAgKAM6dwdvBwwgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACXqiQeDBliYXRjaCBoYXMgbm8gdHJhbnNhY3Rpb25z4HxpbwdsNd0BAAAkJQwgaW52YWxpZCBmb3JjZWQtdHJhbnNhY3Rpb24gcHJvb2bgeDWM2P//ehGeShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJFQNQz9//95eDW22f//dwhvCDW+w///dwkQdwpvCQuYJilvCUrYJgZFECIE2yFKEAQAAAAAAAAAAAEAAAAAAAAAuyQDOkp3CkVvChGeShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJFvCDWT/P//engSwAwQRm9yY2VkVHhDb25zdW1lZEGVAW9hQFcDAXjKADy4JBQMD2VudHJ5IG1hbGZvcm1lZOAANHg1+8T//3BoELckBQkiCWgCAJABALYkGgwVZW50cnkgbGVuZ3RoIG1pc21hdGNo4AA8aEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+eSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FpAv//AAC3JgkC//8AACIDaXJ4ymqXJBoMFWVudHJ5IGxlbmd0aCBtaXNtYXRjaOBpIgJAVwcEeguYJBYMEXNpYmxpbmdzIHJlcXVpcmVk4HpwaMoAQLYkEwwOcHJvb2YgdG9vIGRlZXDgeNswcXtyEHMjsAAAAGhrznRsygAglyQdDBhzaWJsaW5nIG11c3QgYmUgMzIgYnl0ZXPgahGREJcmB2lsiyIFbGmLdW3bKDcAAHZuNwAA2zBKcUVqEalKEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkUpyRWtKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zRWtoyrUlUf///2oQmCYFCSIUeWnbKErYJAlKygAgKAM6lyICQFcDAnl4NaoAAACqJBUMEGFscmVhZHkgY29uc3VtZWTgeXg179f//3BoNRbB//8LlyQgDBtjZW5zb3JzaGlwIGFscmVhZHkgcmVwb3J0ZWTgeXg0cXFBt8OIAwHoA6FKEC4EIg5KA/////8AAAAAMgwD/////wAAAACRcmpptSYFCSItDAEB2zBoNSDG//95eBLADBJDZW5zb3JzaGlwUmVwb3J0ZWRBlQFvYQgiAkBXAAJ5eDU31///NYbA//8LmCICQFcLAnl4NXPW//81csD//3BoC5gkFAwPZW50cnkgbm90IGZvdW5k4GjbMHFpNRz9//9yacpqlyY+ahSfSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2k1+MH//yMKAwAAamnKn0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zawL//wAAnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ8Rn0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ8C//8AAEoPKgtLAgAAAIAqAzqhdGnKbBGfSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnwL//wAAoEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+eSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3VqbZ9KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdmx5eDWZ1P//NYu+//93B28HC5gkGAwTZW50cnkgY2h1bmsgbWlzc2luZ+BvB9swdwhvCMpulyQgDBtlbnRyeSBjaHVuayBsZW5ndGggbWlzbWF0Y2jgbwjKFLgmQm8IbwjKFJ9KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUDXmv///I/gAAABsEZcmBWkiQWwRn0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ95eDXE0///Nba9///bMHcJbwlvCcoUbwjKn0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+fSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnxRvCMqfSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4xvCIt3ChBvCjXwvv//IgJAVwACeXg0BSICQFcKAnl4Ne/S//817rz//3BoC5cmCRCIIz8BAABo2zBxaTWj+f//cmnKapcmCGkjKAEAAGlzacp0EXUjEQEAAG15eDW/0v//NbG8//92bguYJBgME2VudHJ5IGNodW5rIG1pc3NpbmfgbtswdwdqbJ9KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdwhvCAL//wAAtyYJAv//AAAiBG8IdwlvB8pvCZckIAwbZW50cnkgY2h1bmsgbGVuZ3RoIG1pc21hdGNo4GtvB4tKc0VsbwfKnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KdEVtSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdUVsarUl8f7//2siAkBXAAJ5eDVu0v//NZe7//8LmCICQFcAATVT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AACRSgL///9/MgwDAAAAAAEAAACfdxFvEWg1RK///3cSbxEUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9oNQPE//93E28QELckBQkiB28Sbw6YJh1vD28ONSAEAAC3JhFvDjVPBAAAbw9QNTXm//9vEkp3DkVvE0p3D0VvEEqcShAuBCIOSgP/////AAAAADIMA/////8AAAAAkXcQRW8QfLUl/P7//28OELckBQkiDG8Pbw41xAMAALcmEW8ONfMDAABvD1A12eX//xB3ECNcAQAAbxBKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfHKBKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdxFvEWg1D67//3cSbxEUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9oNc7C//93E28TbxI1fL///zXfq///dxRvFAuYJBcMEm1pc3NpbmcgY29tbWl0bWVudOBvFNswdxUAIAG8AG8VNZzD///bKErYJAlKygAgKAM6dxYAIAHcAG8VNYHD///bKErYJAlKygAgKAM6dxdvF28WbxNvEhTAHwwTcHVibGlzaE1lc3NhZ2VSb290c2lBYn1bUkVvEEqcShAuBCIOSgP/////AAAAADIMA/////8AAAAAkXcQRW8QfLUlpf7//wgiAkBXAAF4EJgkBQkiB3gB/gCYJAUJIgd4Af8AmCICQFcECAGqAIhwWHEQciI+aWrOSmhqUdBFakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JFamnKtSTAQdv+qHTbMHIQcyJuamvOSmgYa55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFa0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NFawAUtSSQfwcAHGg1PLn//3gAPGg1q7r//3kARGg1Krn//3oAZGg1Ibn//3sBhABoNZi5//98SmgBiABR0EV9SmgBiQBR0EV+AYoAaDX7uP//aNsoNwAAc2s3AADbMNsoStgkCUrKACAoAzoiAkBXAQEZiHAcSmgQUdBFeBFoNUG6//9oIgJAVwEBeDTjcB1KaBBR0EVoIgJAVwEADAEO2zA1pKn//3BoC5cmBRAiJGhK2CYGRRAiBNshShAEAAAAAAAAAAABAAAAAAAAALskAzoiAkBXAgAdxABwEHEiPRCISmhpUdBFaUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FFaWjKtSTBaCICQFcCAXg1763//zUYqf//cGgLmCQZDBRjaGFpbiBub3QgcmVnaXN0ZXJlZOBo2zBxaQBWzhCYIgJAVwEBeDQ1NeOo//9waAuXJgUQIiRoStgmBkUQIgTbIUoQBAAAAAAAAAAAAQAAAAAAAAC7JAM6IgJAVwABeBo1ha3//0BXAAJ5eBk1CLL//0BXAwN5ygAglyQiDB1HYXRld2F5IGxlYWYgbXVzdCBiZSAzMiBieXRlc+B5cHpxEHJpEZERlye/AAAAanjKtSQeDBlHYXRld2F5IGZyb250aWVyIG92ZXJmbG934HhqzsoAIJckIwweR2F0ZXdheSBmcm9udGllciBpcyBpbmNvbXBsZXRl4Gh4as41lAAAAEpwRRCISnhqUdBFaRGpShAuBCIOSgP/////AAAAADIMA/////8AAAAAkUpxRWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yRSNB////anjKtSQeDBlHYXRld2F5IGZyb250aWVyIG92ZXJmbG934GhKeGpR0EVAVwECeMoAIJckBQkiB3nKACCXJCIMHUdhdGV3YXkgbm9kZSBtdXN0IGJlIDMyIGJ5dGVz4Hh5i9soNwAAcGg3AADbMCICQFcEAhCIcBBxEHIjBAEAAHhqznNryhCXJgcjwgAAAGvKACCXJCAMG0dhdGV3YXkgZnJvbnRpZXIgaXMgY29ycnVwdOBoyhCXJg9rSnBFakpxRSOKAAAAeSZGaWq1JkFoaDVa////SnBFaUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FFIr5oazUb////SnBFahGeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pxRWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yRWp4yrUl/f7//2jKACCXJB4MGUdhdGV3YXkgZnJvbnRpZXIgaXMgZW1wdHngaCICQFcBAXg1HPz//zXupf//cGgLlyYmDCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACIOaErYJAlKygAgKAM6IgJAVwEBeDXu+///Nael//9waAuXJiYMIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIg5oStgkCUrKACAoAzoiAkBXAAE1kqX//yYhNe2z//9B+CfsjCQTDA5ub3QgYXV0aG9yaXplZOAiHzUJpf//Qfgn7IwkEwwObm90IGF1dGhvcml6ZWTgeErZKCQGRQkiBsoAFLMkBQkiBngQs6okGgwVaW52YWxpZCBzaGFyZWQgYnJpZGdl4HgMAQvbMDVUpP//eBHADBNTaGFyZWRCcmlkZ2VDaGFuZ2VkQZUBb2FAVwQDetsoNwAAcGg3AADbMHEAQIhyEHMjrQAAAGlrzkpqa1HQRXoB3ABrnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ/OSmoAIGueSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRWtKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zRWsAILUlVP///3l4NVX7//9qUDVdqf//QFcABHsQlyRIDENWMSBjYW5ub3QgY29uc3VtZSBmb3JjZWQgdHJhbnNhY3Rpb25zOyB1c2Ugc3VibWl0QW5kRmluYWxpemVCYXRjaFYy4AkQenl4NANAVwUFeAuYJAUJIgh4ygFBAbgkIAwbY29tbWl0bWVudCBoZWFkZXIgdG9vIHNob3J04HhwEGg1SKX//3EUaDU5uv//cmgBPAHOc2sTlyYFCCIFaxGXJAUJIgtqaTWOtv//EZckBQkiOGppNTC2//8RnkoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRlyZgamk1jrb//zXxov//dGwLmCQFCSILbNswaDWOrv//JkBpNZGq//8kEwwOY2hhaW4gaW5hY3RpdmXgaTVIuP//aWoAIAA8aDWeuv//2yhK2CQJSsoAICgDOmhUNCwiKXx7a2ppenloNHJpagAgADxoNXW6///bKErYJAlKygAgKAM6aFQ0A0BXAAR5eDXatf//DAED2zBQNcyn//94NZe1//95UDWT2///eDVFtf//elA1sKH//3t5eDV3/f//enl4E8AMDkJhdGNoRmluYWxpemVkQZUBb2FAVxUIeAuYJAUJIgh4ygFBAbgkIAwbY29tbWl0bWVudCBoZWFkZXIgdG9vIHNob3J04HhwAT0BaDXPo///SgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FpELgkBQkiCmjKAv//AAC2JAUJIjhoygFBAWmeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn5ckHwwaY29tbWl0bWVudCBsZW5ndGggbWlzbWF0Y2jgeQuYJAUJIgd5ygAglyQjDB5sMU1lc3NhZ2VIYXNoIG11c3QgYmUgMzIgYnl0ZXPgeguYJAUJIgd6ygAglyQmDCFibG9ja0NvbnRleHRIYXNoIG11c3QgYmUgMzIgYnl0ZXPgeXJ6cxxoNcG3//90ABRoNbi3//91bWy4JCQMH2xhc3RCbG9jayBtdXN0IGJlID49IGZpcnN0QmxvY2vgezV9pf//Naag//92ezX9pf//NZqg//93B24LmCQFCSIGbwcLmCQTDA5jaGFpbiBpbmFjdGl2ZeBu2zB3CG8IAFrOEZckEwwOY2hhaW4gaW5hY3RpdmXgezXetf//fRKYJDgMM29wdGltaXN0aWMgYmF0Y2hlcyByZXF1aXJlIGEgd2lyZWQgY2hhbGxlbmdlIHdpbmRvd+B7NRWz//93CXxvCRGeShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJGXJBoMFWJhdGNoIG91dCBvZiBzZXF1ZW5jZeB8ezUQs///dwpvChCXJgUIIgZvChSXJBwMF2JhdGNoIGFscmVhZHkgc3VibWl0dGVk4G8JELcmYm8JezUds///NYCf//93C28LC5gmTQAUbwvbMDVMtv//dwxsbwy3JDoMNWJhdGNoIGZpcnN0QmxvY2sgbXVzdCBhZHZhbmNlIHBhc3QgcHJldmlvdXMgbGFzdEJsb2Nr4AAgABxoNQ+3///bKErYJAlKygAgKAM6dwt7Naex//93DG8LbwyXJBwMF3ByZS1zdGF0ZSByb290IG1pc21hdGNo4G8IAFTOdw1vCABVzncObw5vDTWvov//fW8NNdSp//8kQww+cHJvb2YgdHlwZSBpbmNvbXBhdGlibGUgd2l0aCBjaGFpbidzIGFkdmVydGlzZWQgc2VjdXJpdHkgbGV2ZWzgACAB/ABoNWq2///bKErYJAlKygAgKAM6dw98ezXHp///NWOe//93EG8QC5gnlgAAAG8PDCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAJeqJCMMHkRBIGNvbW1pdG1lbnQgbXVzdCBiZSBub24temVyb+BvEErYJAlKygAgKAM6bw+XJDYMMURBIGNvbW1pdG1lbnQgbWlzbWF0Y2ggd2l0aCBwcmUtcmVjb3JkZWQgYmF0Y2ggREHgIgtvD3x7NZum//97fwd+a2poNe0AAAB3EQAgARwBaDWRtf//2yhK2CQJSsoAICgDOncSbxFvEpckHwwacHVibGljIGlucHV0IGhhc2ggbWlzbWF0Y2jgNYOx//93E28TDBQAAAAAAAAAAAAAAAAAAAAAAAAAAJgkJQwgdmVyaWZpZXIgcmVnaXN0cnkgbm90IGNvbmZpZ3VyZWTgaBHAFQwLdmVyaWZ5UHJvb2ZvE0FifVtSdxRvFCQeDBlwcm9vZiB2ZXJpZmljYXRpb24gZmFpbGVk4Hx7NYSw//9oUDVPov//fns1geT//34QtyYQfHs1wbL//35QNQnW//9AVwQGfCYHAYABIgUBYAGIcBBxIj54ac5KaGlR0EVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVpAfwAtSS/EHEicHlpzkpoAfwAaZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFaUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FFaQAgtSSOEHEjpQAAAHgB/ABpnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ/OSmgBHAFpnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVpACC1JVz///8QcSJwemnOSmgBPAFpnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVpACC1JI57AVwBaDVMqv//fCeYAAAAfXsQlyYFECIIfTUEr///e1M1mwAAAHFp2zByEHMicGprzkpoAWABa55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFa0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NFawAgtSSOaNsoNwAAcWk3AABK2CQJSsoAICgDOiICQFcJA3oBAAG2JCEMHHRvbyBtYW55IGZvcmNlZCB0cmFuc2FjdGlvbnPgehCYJgUIIgV5EJckKwwmZW1wdHkgcXVldWUgYmluZGluZyBtdXN0IHN0YXJ0IGF0IHplcm/geDVHrv//cHlotiQFCSIzemh5n0oQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRtiQnDCJmb3JjZWQgdHJhbnNhY3Rpb24gcXVldWUgdW5kZXJmbG934AAnACh6SgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn6BKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+IcQBuSmkQUdBFAGVKaRFR0EUAb0ppElHQRQAtSmkTUdBFAG5KaRRR0EUANEppFVHQRQAvSmkWUdBFAGZKaRdR0EUAb0ppGFHQRQBySmkZUdBFAGNKaRpR0EUAZUppG1HQRQBkSmkcUdBFAC1KaR1R0EUAcUppHlHQRQB1SmkfUdBFAGVKaSBR0EUAdUppABFR0EUAZUppABJR0EUAL0ppABNR0EUAdkppABRR0EUAMUppABVR0EUQSmkAFlHQRXgAF2k1e6f//3kAG2k1aaj//3oAI2k1aaf//wAnchBzI44BAAB5a55KEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkXRseDWhrf//NaCX//91bQuYJCEMHGZvcmNlZCBxdWV1ZSBlbnRyeSBub3QgZm91bmTgbdswdm41PdT//0Vsamk14qf//wAUbjVfr///2zB3BxB3CCOmAAAAbwdvCM5KaWoYnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9vCJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFbwhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ93CEVvCAAgtSVa////agAonkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KckVrSpxKEC4EIg5KA/////8AAAAAMgwD/////wAAAACRc0VrerUldP7//2nbKDcAAHNrNwAAStgkCUrKACAoAzoiAkBXAAQIe3p5eDWO8v//QFcABHsQlyQ9DDhWMSBjYW5ub3QgY29uc3VtZSBmb3JjZWQgdHJhbnNhY3Rpb25zOyB1c2Ugc3VibWl0QmF0Y2hWMuAJEHp5eDQDQFcEBRB4NbWX//9wFHg1pqz//3F4ATwBznJ8e2ppaHp5eDWT8///aWg1Gan//3MMAQHbMGs1Cpv//wAgADx4NYKt///bKErYJAlKygAgKAM6aWgTwAwOQmF0Y2hTdWJtaXR0ZWRBlQFvYUBXAAQIe3p5eDSOQFcAAjUllf//Qfgn7IwkEwwObm90IGF1dGhvcml6ZWTgNWuV//+qJBYMEWdvdmVybmFuY2UgbG9ja2Vk4Hl4NANAVwYCeDXUnP//JBMMDmNoYWluIGluYWN0aXZl4Hg1i6r//3g1/af//3B5aBGeShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJGXJB8MGm11c3QgZmluYWxpemUgc2VxdWVudGlhbGx54Hl4NRCo//9xaTWclP//cmoLmCQFCSIHahDOEZckFgwRYmF0Y2ggbm90IHBlbmRpbmfgeXg1Caj//zVslP//c2sLmCQXDBJtaXNzaW5nIGNvbW1pdG1lbnTga9swdAAgADxsNS+s///bKErYJAlKygAgKAM6dWxteXg1uvH//0BXAAI1T5T//yYhNaqi//9B+CfsjCQTDA5ub3QgYXV0aG9yaXplZOAiHzXGk///Qfgn7IwkEwwObm90IGF1dGhvcml6ZWTgeXg0G3l4EsAMDUJhdGNoUmV2ZXJ0ZWRBlQFvYUBXBQJ5eDUrp///cGg1t5P//3FpC5gkFAwPYmF0Y2ggbm90IGZvdW5k4Hg1m6b//3J5apcndgEAAGkQzhOXJBgME2JhdGNoIG5vdCBmaW5hbGl6ZWTgeRGeShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJF4Ndam//81OZP//wuXJCUMIHJldmVydCBuZXdlciBwZW5kaW5nIGJhdGNoIGZpcnN04Hl4NSLq//+3JCcMImJhdGNoIGFscmVhZHkgcHVibGlzaGVkIGJ5IGdhdGV3YXngeXg1dKb//zXXkv//c2sLmCQXDBJtaXNzaW5nIGNvbW1pdG1lbnTgACAAHGvbMDWcqv//2yhK2CQJSsoAICgDOnQMAQTbMGg1AZj//3l4NSim//81p9j//3l4Nd/p//81m9j//3l4Ndeb//81j9j//3l4NQoBAAB4NVyl//9sUDXHkf//eDWUpf//eRGfShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJFQNWLL//8jvAAAAHlqEZ5KEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkZcmRmkQzhGXJBYMEWJhdGNoIG5vdCBwZW5kaW5n4AwBBNswaDUwl///eXg1V6X//zXW1///eXg1Epv//zXK1///eXg0RSJCCSQ/DDpvbmx5IHRoZSBwZW5kaW5nIG9yIGxhdGVzdCBmaW5hbGl6ZWQgYmF0Y2ggY2FuIGJlIHJldmVydGVk4EBXBgJ5eDVMp///cGg1VpH//3FoNWvX//9pC5cmByPgAAAAaUrYJgZFECIE2yFKEAQAAAAAAAAAAAEAAAAAAAAAuyQDOnJqEJcmByOzAAAAeDVipf//c2tquCQhDBxmb3JjZWQgaGVhZCByZXdpbmQgdW5kZXJmbG934Gtqn0oQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRdGx1Ij9teDVep///NcnW//9tSpxKEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkXVFbWu1JMB4Nfqk//9sUDWoyf//QFcIAngLmCQUDA9hY3Rpb24gcmVxdWlyZWTgeHA1dJD//yQaDBVnb3Zlcm5hbmNlIG5vdCBsb2NrZWTgNbee//9xaUH4J+yMJBMMDm5vdCBhdXRob3JpemVk4HkRwBUMF2lzQXBwcm92ZWRBbmRUaW1lbG9ja2VkaUFifVtScmokJwwicHJvcG9zYWwgbm90IGFwcHJvdmVkICsgdGltZWxvY2tlZOBZaDXvm///JyYBAABZyhSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnxieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NoymuXJCQMH2ludmFsaWQgcmV2ZXJ0QmF0Y2ggYWN0aW9uIHNpemXgaFnKUDUJkf//dGhZyhSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1A1yKX//3VobWw1pwsAAFA1L5r//3kASjWLpf//Ndaa//95AEo1fqX//wwBAdswUDUklP//bWw18Pr//21sEsAMDUJhdGNoUmV2ZXJ0ZWRBlQFvYSNcCwAAWmg1wpr//ycQAQAAWsoUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ8YnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zaMprlyQmDCFpbnZhbGlkIGZpbmFsaXplQmF0Y2ggYWN0aW9uIHNpemXgaFrKUDXaj///dGhayhSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1A1maT//3VobWw1qQsAAFA1AJn//3kAVTVcpP//NaeZ//95AFU1T6T//wwBAdswUDX1kv//bWw1Zvj//yNFCgAAW2g1q5n//yduAQAAW8oUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ8RnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zaMprlyQnDCJpbnZhbGlkIHNldENoYWluQWN0aXZlIGFjdGlvbiBzaXpl4GhbylA1wo7//3RoW8oUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ/OEJh1aG1sNaAKAABQNeuX//95AEs1R6P//zWSmP//eQBLNTqj//8MAQHbMFA14JH//2w1QpH//zVrjP//dm4LmCQZDBRjaGFpbiBub3QgcmVnaXN0ZXJlZOBu2zB3B20mBREiAxBKbwcAWlHQRWw1BpH//28HUDWWkf//bWwSwAwSQ2hhaW5TdGF0dXNDaGFuZ2VkQZUBb2Ej0AgAAFxoNTaY//8nsQEAAFzKFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfAFueSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnwAgnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zaMprlyQmDCFpbnZhbGlkIHJlZ2lzdGVyQ2hhaW4gYWN0aW9uIHNpemXgaFzKUDUcjf//dGhcyhSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnwBbUzXmov//dWhcyhSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnwBbnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9QNY6i//92aG5tbDW4CQAAUDXUlf//eQBWNTCh//81e5b//3kAVjUjof//DAEB2zBQNcmP//9ubWw1j4r//yMYBwAAXWg1fpb//ye8AAAAaErKUF3KUUufjHNrygBblyQYDBNpbnZhbGlkIGNvbmZpZyBzaXpl4Gs1cY3//2hrNRYKAABQNWCV//95AEw1vKD//zUHlv//eQBMNa+g//8MAQHbMFA1VY///xBrNcqL//90bDWvjv//NdiJ//91bQuYJBkMFGNoYWluIG5vdCByZWdpc3RlcmVk4Gw1h47//2tQNRiP//9rbBLADA9DaGFpblJlZ2lzdGVyZWRBlQFvYSNVBgAAXmg1u5X//ycHAQAAaMpeygAUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+XJCgMI2ludmFsaWQgc2V0U2hhcmVkQnJpZGdlIGFjdGlvbiBzaXpl4GheygAUUzUGof//2yhK2CQJSsoAFCgDOnNoazVGCgAAUDVUlP//eQBQNbCf//81+5T//3kAUDWjn///DAEB2zBQNUmO//9rStkoJAZFCSIGygAUsyQFCSIGaxCzqiQaDBVpbnZhbGlkIHNoYXJlZCBicmlkZ2XgawwBC9swNQuI//9rEcAME1NoYXJlZEJyaWRnZUNoYW5nZWRBlQFvYSNHBQAAXwdoNayU//8nIQEAAGjKXwfKABSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn5ckMAwraW52YWxpZCBzZXRHb3Zlcm5hbmNlQ29udHJvbGxlciBhY3Rpb24gc2l6ZeBoXwfKABRTNe2f///bKErYJAlKygAUKAM6c2hrNWkJAABQNTuT//95AFE1l57//zXik///eQBRNYqe//8MAQHbMFA1MI3//2tK2SgkBkUJIgbKABSzJAUJIgZrELOqJCIMHWludmFsaWQgZ292ZXJuYW5jZSBjb250cm9sbGVy4GsMAUPbMDXqhv//axHADBtHb3Zlcm5hbmNlQ29udHJvbGxlckNoYW5nZWRBlQFvYSMeBAAAXwhoNYOT//8nSAEAAF8IyhSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3Noymu4JB8MGmludmFsaWQgc2V0RmVlIGFjdGlvbiBzaXpl4GhfCMpQNdCI//9KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdGwQuCQFCSI2aMprbJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACflyQhDBxpbnZhbGlkIHNldEZlZSBhbW91bnQgbGVuZ3Ro4GwQlyYFECISbGtoNTqe//8MAQDbMIvbIXVobTUACAAAUDWNkf//eQBSNemc//81NJL//3kAUjXcnP//DAEB2zBQNYKL//9tDAFI2zA1S7///yPOAgAAXwloNTOS//8n2AAAAGjKXwnKFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACflyQrDCZpbnZhbGlkIHNldERlYWRsaW5lU2Vjb25kcyBhY3Rpb24gc2l6ZeBoXwnKUDV2h///c2hrNa8HAABQNdeQ//95AFM1M5z//zV+kf//eQBTNSac//8MAQHbMFA1zIr//2sAPLgkBQkiCWsCgFEBALYkGgwVZGVhZGxpbmUgb3V0IG9mIHJhbmdl4GsMAUnbMDVrvv//I+4BAABfCmg1U5H//yfCAQAAXwrKABSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnxSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3Noymu3JCUMIGludmFsaWQgd2l0aGRyYXdGZWVzIGFjdGlvbiBzaXpl4GhfCsoAFFM1bZz//9soStgkCUrKABQoAzp0aF8KygAUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9QNR6G//9KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdW0QtyQFCSI2aMprbZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACflyQnDCJpbnZhbGlkIHdpdGhkcmF3RmVlcyBhbW91bnQgbGVuZ3Ro4G1raDWKm///DAEA2zCL2yF2aG5sNckFAABQNdyO//95AFQ1OJr//zWDj///eQBUNSua//8MAQHbMFA10Yj//25sNdLJ//8iIQkkHgwZdW5rbm93biBnb3Zlcm5hbmNlIGFjdGlvbuBAVwACeXhZNANAVwMDeMoUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ8YnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+IcBBxEHIib3hqzkpoaUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FR0EVqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfckVqeMq1JI95aWg10JH//2kUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcUV6aWg1i5L//2giAkBXAAJ5eFo10v7//0BXBAJbcGjKFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfEZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfiHEQchBzIm9oa85KaWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yUdBFa0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NFa2jKtSSPeGppNZqQ//9qFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnJFeSYFESIDEEppalHQRWkiAkBXAQN5C5gkBQkiB3nKAFuXJBgME2ludmFsaWQgY29uZmlnIHNpemXgeBC3JB4MGWNoYWluSWQgMCByZXNlcnZlZCBmb3IgTDHgegwgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACXqiQiDB1nZW5lc2lzIHJvb3QgbXVzdCBiZSBub24temVyb+B5NZWD//8QeTUbgv//eJckHAwXY29uZmlnIGNoYWluSWQgbWlzbWF0Y2jgFIhweBBoNY+P//9caIt5i3rbMIsiAkBXBAFdcGjKeMqeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4hxEHIQcyJvaGvOSmlqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfclHQRWtKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zRWtoyrUkjxBzIm94a85KaWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yUdBFa0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NFa3jKtSSPaSICQNsoStgkCUrKABQoAzpAVwABeErZKCQGRQkiBsoAFLMkBQkiBngQs6okGgwVaW52YWxpZCBzaGFyZWQgYnJpZGdl4F542zCLIgJAVwABeErZKCQGRQkiBsoAFLMkBQkiBngQs6okIgwdaW52YWxpZCBnb3Zlcm5hbmNlIGNvbnRyb2xsZXLgXwd42zCLIgJAVwIBeBC4JB0MGGZlZSBtdXN0IGJlIG5vbi1uZWdhdGl2ZeB4EJcmBhCIIgh4NZ6K//9wFIhxaRBoykoQLgQiDkoD/////wAAAAAyDAP/////AAAAAJFTNWqN//9fCGmLaIsiAkBXAQEUiHB4EGg1U43//18JaIsiAkBXAgJ4StkoJAZFCSIGygAUsyQFCSIGeBCzqiQWDBFpbnZhbGlkIHJlY2lwaWVudOB5ELckHAwXYW1vdW50IG11c3QgYmUgcG9zaXRpdmXgeTUBiv//cBSIcWkQaMpKEC4EIg5KA/////8AAAAAMgwD/////wAAAACRUzXNjP//Xwp42zCLaYtoiyICQFcCAnl4NYWQ//8TmCYmDCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACJWeXg1nJD//zX/fP//cGgLlyYmDCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACIgaNswcQAgAbwAaTWylP//2yhK2CQJSsoAICgDOiICQFcBBXl4NXT///9waAwgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACXJgUJIg18e2h6NSi6//8iAkBXAgJ5eDW+j///E5gmJgwgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAiVnl4NdWP//81OHz//3BoC5cmJgwgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAiIGjbMHEAIAGcAGk165P//9soStgkCUrKACAoAzoiAkBXAQJ4NeiO//9weWh4NAUiAkBXAQN5eDVi////cGgMIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAlyYFCSIHaHqXIgJAVwEFeXg1KP///3BoDCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAJcmBQkiDXx7aHo1Fbn//yICQFcBBXg11IL//6omBQkiMng1LdL//yYKeDVd0v//Igh4NUCO//9weRCXJgUIIgV5aLcmBQkiC3x7enl4NIUiAkBWCwwbbmVvNC1yb2xsdXA6c2V0U2hhcmVkQnJpZGdl2zBmDCNuZW80LXJvbGx1cDpzZXRHb3Zlcm5hbmNlQ29udHJvbGxlctswZwcMEm5lbzQtcm9sbHVwOnNldEZlZdswZwgMHm5lbzQtcm9sbHVwOnNldERlYWRsaW5lU2Vjb25kc9swZwkMGG5lbzQtcm9sbHVwOndpdGhkcmF3RmVlc9swZwoMF25lbzQtcm9sbHVwOnJldmVydEJhdGNo2zBhDBluZW80LXJvbGx1cDpyZWdpc3RlckNoYWlu2zBkDBduZW80LXJvbGx1cDp1cGRhdGVDaGFpbtswZQwabmVvNC1yb2xsdXA6c2V0Q2hhaW5BY3RpdmXbMGMMCE5FTzRHV1Iy2zBgDBluZW80LXJvbGx1cDpmaW5hbGl6ZUJhdGNo2zBiQJSGgpY=").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Events

    public delegate void delBatchFinalized(BigInteger? arg1, BigInteger? arg2, UInt256? arg3);

    [DisplayName("BatchFinalized")]
    public event delBatchFinalized? OnBatchFinalized;

    public delegate void delBatchReverted(BigInteger? arg1, BigInteger? arg2);

    [DisplayName("BatchReverted")]
    public event delBatchReverted? OnBatchReverted;

    public delegate void delBatchSubmitted(BigInteger? arg1, BigInteger? arg2, UInt256? arg3);

    [DisplayName("BatchSubmitted")]
    public event delBatchSubmitted? OnBatchSubmitted;

    public delegate void delCensorshipReported(BigInteger? arg1, BigInteger? arg2);

    [DisplayName("CensorshipReported")]
    public event delCensorshipReported? OnCensorshipReported;

    public delegate void delChainRegistered(BigInteger? arg1, byte[]? arg2);

    [DisplayName("ChainRegistered")]
    public event delChainRegistered? OnChainRegistered;

    public delegate void delChainStatusChanged(BigInteger? arg1, bool? arg2);

    [DisplayName("ChainStatusChanged")]
    public event delChainStatusChanged? OnChainStatusChanged;

    public delegate void delFeesWithdrawn(UInt160? arg1, BigInteger? arg2);

    [DisplayName("FeesWithdrawn")]
    public event delFeesWithdrawn? OnFeesWithdrawn;

    public delegate void delForcedTransactionEnqueued(BigInteger? arg1, BigInteger? arg2, UInt160? arg3, UInt256? arg4);

    [DisplayName("ForcedTransactionEnqueued")]
    public event delForcedTransactionEnqueued? OnForcedTransactionEnqueued;

    public delegate void delForcedTransactionsConsumed(BigInteger? arg1, BigInteger? arg2, BigInteger? arg3);

    [DisplayName("ForcedTransactionsConsumed")]
    public event delForcedTransactionsConsumed? OnForcedTransactionsConsumed;

    public delegate void delForcedTxConsumed(BigInteger? arg1, BigInteger? arg2);

    [DisplayName("ForcedTxConsumed")]
    public event delForcedTxConsumed? OnForcedTxConsumed;

    public delegate void delGenesisRootRegistered(BigInteger? arg1, UInt256? arg2);

    [DisplayName("GenesisRootRegistered")]
    public event delGenesisRootRegistered? OnGenesisRootRegistered;

    public delegate void delGlobalRootProofAccepted(BigInteger? arg1, UInt256? arg2, UInt256? arg3);

    [DisplayName("GlobalRootProofAccepted")]
    public event delGlobalRootProofAccepted? OnGlobalRootProofAccepted;

    public delegate void delGlobalRootPublished(BigInteger? arg1, UInt256? arg2);

    [DisplayName("GlobalRootPublished")]
    public event delGlobalRootPublished? OnGlobalRootPublished;

    public delegate void delGovernanceControllerChanged(UInt160? obj);

    [DisplayName("GovernanceControllerChanged")]
    public event delGovernanceControllerChanged? OnGovernanceControllerChanged;

    public delegate void delGovernanceLocked();

    [DisplayName("GovernanceLocked")]
    public event delGovernanceLocked? OnGovernanceLocked;

    public delegate void delSharedBridgeChanged(UInt160? obj);

    [DisplayName("SharedBridgeChanged")]
    public event delSharedBridgeChanged? OnSharedBridgeChanged;

    #endregion

    #region Properties

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract BigInteger? DeadlineSeconds { [DisplayName("getDeadlineSeconds")] get; [DisplayName("setDeadlineSeconds")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract BigInteger? Fee { [DisplayName("getFee")] get; [DisplayName("setFee")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract UInt160? GovernanceController { [DisplayName("getGovernanceController")] get; [DisplayName("setGovernanceController")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract BigInteger? LatestGlobalEpoch { [DisplayName("getLatestGlobalEpoch")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract UInt160? Owner { [DisplayName("getOwner")] get; [DisplayName("setOwner")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract UInt160? SharedBridge { [DisplayName("getSharedBridge")] get; [DisplayName("setSharedBridge")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract UInt160? VerifierRegistry { [DisplayName("getVerifierRegistry")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract bool? IsGovernanceLocked { [DisplayName("isGovernanceLocked")] get; }

    #endregion

    #region Safe methods

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildFinalizeBatchAction")]
    public abstract byte[]? BuildFinalizeBatchAction(BigInteger? chainId, BigInteger? batchNumber);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildGlobalRootProofInputHash")]
    public abstract UInt256? BuildGlobalRootProofInputHash(BigInteger? batchEpoch, UInt256? globalRoot, UInt256? constituentCommitmentsRoot, BigInteger? constituentCount, BigInteger? aggregationBackendId, BigInteger? proofSystem, UInt256? verificationKeyId, UInt256? replayDomain);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildRegisterChainAction")]
    public abstract byte[]? BuildRegisterChainAction(BigInteger? chainId, byte[]? configBytes, UInt256? genesisStateRoot);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildRevertBatchAction")]
    public abstract byte[]? BuildRevertBatchAction(BigInteger? chainId, BigInteger? batchNumber);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetChainActiveAction")]
    public abstract byte[]? BuildSetChainActiveAction(BigInteger? chainId, bool? active);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetDeadlineSecondsAction")]
    public abstract byte[]? BuildSetDeadlineSecondsAction(BigInteger? seconds);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetFeeAction")]
    public abstract byte[]? BuildSetFeeAction(BigInteger? fee);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetGovernanceControllerAction")]
    public abstract byte[]? BuildSetGovernanceControllerAction(UInt160? controller);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetSharedBridgeAction")]
    public abstract byte[]? BuildSetSharedBridgeAction(UInt160? bridge);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildUpdateChainAction")]
    public abstract byte[]? BuildUpdateChainAction(byte[]? configBytes);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildWithdrawFeesAction")]
    public abstract byte[]? BuildWithdrawFeesAction(UInt160? recipient, BigInteger? amount);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("computeForcedQueueBinding")]
    public abstract UInt256? ComputeForcedQueueBinding(BigInteger? chainId, BigInteger? startNonce, BigInteger? count);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getBatchCommitment")]
    public abstract byte[]? GetBatchCommitment(BigInteger? chainId, BigInteger? batchNumber);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getBatchDACommitment")]
    public abstract UInt256? GetBatchDACommitment(BigInteger? chainId, BigInteger? batchNumber);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getBatchStatus")]
    public abstract BigInteger? GetBatchStatus(BigInteger? chainId, BigInteger? batchNumber);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getCanonicalStateRoot")]
    public abstract UInt256? GetCanonicalStateRoot(BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getChainConfig")]
    public abstract byte[]? GetChainConfig(BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getForcedInclusion")]
    public abstract byte[]? GetForcedInclusion(BigInteger? chainId, BigInteger? nonce);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getGatewayFinalizedThrough")]
    public abstract BigInteger? GetGatewayFinalizedThrough(BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getGenesisStateRoot")]
    public abstract UInt256? GetGenesisStateRoot(BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getGlobalRoot")]
    public abstract UInt256? GetGlobalRoot(BigInteger? batchEpoch);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getGlobalRootProofInputHash")]
    public abstract UInt256? GetGlobalRootProofInputHash(BigInteger? batchEpoch);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getLatestFinalizedBatchNumber")]
    public abstract BigInteger? GetLatestFinalizedBatchNumber(BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getNextForcedNonce")]
    public abstract BigInteger? GetNextForcedNonce(BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getPendingForcedCount")]
    public abstract BigInteger? GetPendingForcedCount(BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getSecurityLevel")]
    public abstract BigInteger? GetSecurityLevel(BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isActive")]
    public abstract bool? IsActive(BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isBatchDAAvailable")]
    public abstract bool? IsBatchDAAvailable(BigInteger? chainId, BigInteger? batchNumber);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isCensorshipReported")]
    public abstract bool? IsCensorshipReported(BigInteger? chainId, BigInteger? nonce);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isConsumed")]
    public abstract bool? IsConsumed(BigInteger? chainId, BigInteger? nonce);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isPermissionlessExitEnabled")]
    public abstract bool? IsPermissionlessExitEnabled(BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isProofTypeCompatible")]
    public abstract bool? IsProofTypeCompatible(BigInteger? securityLevel, BigInteger? proofType);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("verifyEmergencyWithdrawalLeafWithProof")]
    public abstract bool? VerifyEmergencyWithdrawalLeafWithProof(BigInteger? chainId, BigInteger? batchNumber, UInt256? leafHash, IList<object>? siblings, BigInteger? leafIndex);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("verifyL2ToL1MessageWithProof")]
    public abstract bool? VerifyL2ToL1MessageWithProof(BigInteger? chainId, BigInteger? batchNumber, UInt256? messageHash, IList<object>? siblings, BigInteger? leafIndex);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("verifyWithdrawalLeaf")]
    public abstract bool? VerifyWithdrawalLeaf(BigInteger? chainId, UInt256? leafHash);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("verifyWithdrawalLeafAt")]
    public abstract bool? VerifyWithdrawalLeafAt(BigInteger? chainId, BigInteger? batchNumber, UInt256? leafHash);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("verifyWithdrawalLeafWithProof")]
    public abstract bool? VerifyWithdrawalLeafWithProof(BigInteger? chainId, BigInteger? batchNumber, UInt256? leafHash, IList<object>? siblings, BigInteger? leafIndex);

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("consume")]
    public abstract void Consume(BigInteger? chainId, BigInteger? batchNumber, BigInteger? nonce, IList<object>? siblings, BigInteger? leafIndex);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("enqueueForcedTransaction")]
    public abstract BigInteger? EnqueueForcedTransaction(BigInteger? chainId, byte[]? transactionBytes, UInt256? transactionHash);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("executeGovernanceProposal")]
    public abstract void ExecuteGovernanceProposal(byte[]? action, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("finalizeBatch")]
    public abstract void FinalizeBatch(BigInteger? chainId, BigInteger? batchNumber);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("lockGovernance")]
    public abstract void LockGovernance();

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("onNEP17Payment")]
    public abstract void OnNEP17Payment(UInt160? from, BigInteger? amount, object? data = null);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("pauseChain")]
    public abstract void PauseChain(BigInteger? chainId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("publishGatewayGlobalRoot")]
    public abstract bool? PublishGatewayGlobalRoot(BigInteger? batchEpoch, byte[]? constituentReferences, UInt256? globalRoot, UInt256? constituentCommitmentsRoot, BigInteger? constituentCount, BigInteger? aggregationBackendId, BigInteger? proofSystem, UInt256? verificationKeyId, UInt256? replayDomain, byte[]? aggregatedProof);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("recordBatchDA")]
    public abstract void RecordBatchDA(BigInteger? chainId, BigInteger? batchNumber, UInt256? daCommitment, BigInteger? firstBlock, BigInteger? lastBlock);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("registerChain")]
    public abstract void RegisterChain(BigInteger? chainId, byte[]? configBytes, UInt256? genesisStateRoot);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("reportCensorship")]
    public abstract bool? ReportCensorship(BigInteger? chainId, BigInteger? nonce);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("resumeChain")]
    public abstract void ResumeChain(BigInteger? chainId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("revertBatch")]
    public abstract void RevertBatch(BigInteger? chainId, BigInteger? batchNumber);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("submitAndFinalizeBatch")]
    public abstract void SubmitAndFinalizeBatch(byte[]? commitmentBytes, byte[]? l1MessageHash, byte[]? blockContextHash, BigInteger? forcedInclusionCount);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("submitAndFinalizeBatchV2")]
    public abstract void SubmitAndFinalizeBatchV2(byte[]? commitmentBytes, byte[]? l1MessageHash, byte[]? blockContextHash, BigInteger? forcedInclusionCount);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("submitBatch")]
    public abstract void SubmitBatch(byte[]? commitmentBytes, byte[]? l1MessageHash, byte[]? blockContextHash, BigInteger? forcedInclusionCount);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("submitBatchV2")]
    public abstract void SubmitBatchV2(byte[]? commitmentBytes, byte[]? l1MessageHash, byte[]? blockContextHash, BigInteger? forcedInclusionCount);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("updateChain")]
    public abstract void UpdateChain(byte[]? configBytes);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("withdrawFees")]
    public abstract void WithdrawFees(UInt160? recipient, BigInteger? amount);

    #endregion
}
