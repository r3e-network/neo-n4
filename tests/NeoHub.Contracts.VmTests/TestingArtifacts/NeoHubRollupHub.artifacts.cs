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

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""NeoHub.RollupHub"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""_deploy"",""parameters"":[{""name"":""data"",""type"":""Any""},{""name"":""update"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":0,""safe"":false},{""name"":""registerChain"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""configBytes"",""type"":""ByteArray""},{""name"":""genesisStateRoot"",""type"":""Hash256""}],""returntype"":""Void"",""offset"":174,""safe"":false},{""name"":""updateChain"",""parameters"":[{""name"":""configBytes"",""type"":""ByteArray""}],""returntype"":""Void"",""offset"":1780,""safe"":false},{""name"":""updateChain"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""configBytes"",""type"":""ByteArray""}],""returntype"":""Void"",""offset"":1832,""safe"":false},{""name"":""pauseChain"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":2054,""safe"":false},{""name"":""resumeChain"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":2212,""safe"":false},{""name"":""isPermissionlessExitEnabled"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":2367,""safe"":true},{""name"":""getChainConfig"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":2401,""safe"":true},{""name"":""isActive"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":2431,""safe"":true},{""name"":""getSecurityLevel"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":2485,""safe"":true},{""name"":""getGenesisStateRoot"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":2539,""safe"":true},{""name"":""recordBatchDA"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""daCommitment"",""type"":""Hash256""},{""name"":""firstBlock"",""type"":""Integer""},{""name"":""lastBlock"",""type"":""Integer""}],""returntype"":""Void"",""offset"":2610,""safe"":false},{""name"":""getBatchDACommitment"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":3185,""safe"":true},{""name"":""isBatchDAAvailable"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":3257,""safe"":true},{""name"":""isProofTypeCompatible"",""parameters"":[{""name"":""securityLevel"",""type"":""Integer""},{""name"":""proofType"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":3277,""safe"":true},{""name"":""lockGovernance"",""parameters"":[],""returntype"":""Void"",""offset"":3943,""safe"":false},{""name"":""isGovernanceLocked"",""parameters"":[],""returntype"":""Boolean"",""offset"":342,""safe"":true},{""name"":""getCanonicalStateRoot"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":5214,""safe"":true},{""name"":""getLatestFinalizedBatchNumber"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":5319,""safe"":true},{""name"":""getBatchStatus"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":5399,""safe"":true},{""name"":""getBatchCommitment"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":5441,""safe"":true},{""name"":""getOwner"",""parameters"":[],""returntype"":""Hash160"",""offset"":243,""safe"":true},{""name"":""setOwner"",""parameters"":[{""name"":""newOwner"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":5482,""safe"":false},{""name"":""getVerifierRegistry"",""parameters"":[],""returntype"":""Hash160"",""offset"":5595,""safe"":true},{""name"":""setGovernanceController"",""parameters"":[{""name"":""controller"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":5791,""safe"":false},{""name"":""getGovernanceController"",""parameters"":[],""returntype"":""Hash160"",""offset"":4179,""safe"":true},{""name"":""enqueueForcedTransaction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""transactionBytes"",""type"":""ByteArray""},{""name"":""transactionHash"",""type"":""Hash256""}],""returntype"":""Integer"",""offset"":6635,""safe"":false},{""name"":""consume"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""},{""name"":""siblings"",""type"":""Array""},{""name"":""leafIndex"",""type"":""Integer""}],""returntype"":""Void"",""offset"":15175,""safe"":false},{""name"":""reportCensorship"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":16518,""safe"":false},{""name"":""getForcedInclusion"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":17603,""safe"":true},{""name"":""isConsumed"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":16693,""safe"":true},{""name"":""isCensorshipReported"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":17956,""safe"":true},{""name"":""getFee"",""parameters"":[],""returntype"":""Integer"",""offset"":15129,""safe"":true},{""name"":""setFee"",""parameters"":[{""name"":""fee"",""type"":""Integer""}],""returntype"":""Void"",""offset"":17976,""safe"":false},{""name"":""onNEP17Payment"",""parameters"":[{""name"":""from"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""},{""name"":""data"",""type"":""Any""}],""returntype"":""Void"",""offset"":18080,""safe"":false},{""name"":""withdrawFees"",""parameters"":[{""name"":""recipient"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":18422,""safe"":false},{""name"":""getDeadlineSeconds"",""parameters"":[],""returntype"":""Integer"",""offset"":14332,""safe"":true},{""name"":""setDeadlineSeconds"",""parameters"":[{""name"":""seconds"",""type"":""Integer""}],""returntype"":""Void"",""offset"":18678,""safe"":false},{""name"":""getNextForcedNonce"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":19083,""safe"":true},{""name"":""getPendingForcedCount"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":19093,""safe"":true},{""name"":""publishGatewayGlobalRoot"",""parameters"":[{""name"":""batchEpoch"",""type"":""Integer""},{""name"":""constituentReferences"",""type"":""ByteArray""},{""name"":""globalRoot"",""type"":""Hash256""},{""name"":""constituentCommitmentsRoot"",""type"":""Hash256""},{""name"":""constituentCount"",""type"":""Integer""},{""name"":""aggregationBackendId"",""type"":""Integer""},{""name"":""proofSystem"",""type"":""Integer""},{""name"":""verificationKeyId"",""type"":""Hash256""},{""name"":""replayDomain"",""type"":""Hash256""},{""name"":""aggregatedProof"",""type"":""ByteArray""}],""returntype"":""Boolean"",""offset"":19168,""safe"":false},{""name"":""getGatewayFinalizedThrough"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":22748,""safe"":true},{""name"":""getLatestGlobalEpoch"",""parameters"":[],""returntype"":""Integer"",""offset"":22553,""safe"":true},{""name"":""getGlobalRoot"",""parameters"":[{""name"":""batchEpoch"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":23502,""safe"":true},{""name"":""getGlobalRootProofInputHash"",""parameters"":[{""name"":""batchEpoch"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":23573,""safe"":true},{""name"":""getSharedBridge"",""parameters"":[],""returntype"":""Hash160"",""offset"":4237,""safe"":true},{""name"":""setSharedBridge"",""parameters"":[{""name"":""sharedBridge"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":23644,""safe"":false},{""name"":""buildGlobalRootProofInputHash"",""parameters"":[{""name"":""batchEpoch"",""type"":""Integer""},{""name"":""globalRoot"",""type"":""Hash256""},{""name"":""constituentCommitmentsRoot"",""type"":""Hash256""},{""name"":""constituentCount"",""type"":""Integer""},{""name"":""aggregationBackendId"",""type"":""Integer""},{""name"":""proofSystem"",""type"":""Integer""},{""name"":""verificationKeyId"",""type"":""Hash256""},{""name"":""replayDomain"",""type"":""Hash256""}],""returntype"":""Hash256"",""offset"":22200,""safe"":true},{""name"":""submitAndFinalizeBatch"",""parameters"":[{""name"":""commitmentBytes"",""type"":""ByteArray""},{""name"":""l1MessageHash"",""type"":""ByteArray""},{""name"":""blockContextHash"",""type"":""ByteArray""},{""name"":""forcedInclusionCount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":24024,""safe"":false},{""name"":""submitAndFinalizeBatchV2"",""parameters"":[{""name"":""commitmentBytes"",""type"":""ByteArray""},{""name"":""l1MessageHash"",""type"":""ByteArray""},{""name"":""blockContextHash"",""type"":""ByteArray""},{""name"":""forcedInclusionCount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":27544,""safe"":false},{""name"":""submitBatch"",""parameters"":[{""name"":""commitmentBytes"",""type"":""ByteArray""},{""name"":""l1MessageHash"",""type"":""ByteArray""},{""name"":""blockContextHash"",""type"":""ByteArray""},{""name"":""forcedInclusionCount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":27558,""safe"":false},{""name"":""submitBatchV2"",""parameters"":[{""name"":""commitmentBytes"",""type"":""ByteArray""},{""name"":""l1MessageHash"",""type"":""ByteArray""},{""name"":""blockContextHash"",""type"":""ByteArray""},{""name"":""forcedInclusionCount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":27739,""safe"":false},{""name"":""finalizeBatch"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Void"",""offset"":27750,""safe"":false},{""name"":""revertBatch"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Void"",""offset"":28063,""safe"":false},{""name"":""executeGovernanceProposal"",""parameters"":[{""name"":""action"",""type"":""ByteArray""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":29025,""safe"":false},{""name"":""computeForcedQueueBinding"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""startNonce"",""type"":""Integer""},{""name"":""count"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":26547,""safe"":true},{""name"":""buildRevertBatchAction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":32285,""safe"":true},{""name"":""buildFinalizeBatchAction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":32590,""safe"":true},{""name"":""buildRegisterChainAction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""configBytes"",""type"":""ByteArray""},{""name"":""genesisStateRoot"",""type"":""Hash256""}],""returntype"":""ByteArray"",""offset"":32905,""safe"":true},{""name"":""buildUpdateChainAction"",""parameters"":[{""name"":""configBytes"",""type"":""ByteArray""}],""returntype"":""ByteArray"",""offset"":33115,""safe"":true},{""name"":""buildSetChainActiveAction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""active"",""type"":""Boolean""}],""returntype"":""ByteArray"",""offset"":32602,""safe"":true},{""name"":""buildSetSharedBridgeAction"",""parameters"":[{""name"":""bridge"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":33220,""safe"":true},{""name"":""buildSetGovernanceControllerAction"",""parameters"":[{""name"":""controller"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":33280,""safe"":true},{""name"":""buildSetFeeAction"",""parameters"":[{""name"":""fee"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":33349,""safe"":true},{""name"":""buildSetDeadlineSecondsAction"",""parameters"":[{""name"":""seconds"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":33450,""safe"":true},{""name"":""buildWithdrawFeesAction"",""parameters"":[{""name"":""recipient"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":33471,""safe"":true},{""name"":""verifyL2ToL1MessageWithProof"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""messageHash"",""type"":""Hash256""},{""name"":""siblings"",""type"":""Array""},{""name"":""leafIndex"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":33746,""safe"":true},{""name"":""verifyWithdrawalLeaf"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""leafHash"",""type"":""Hash256""}],""returntype"":""Boolean"",""offset"":33945,""safe"":true},{""name"":""verifyWithdrawalLeafAt"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""leafHash"",""type"":""Hash256""}],""returntype"":""Boolean"",""offset"":33963,""safe"":true},{""name"":""verifyWithdrawalLeafWithProof"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""leafHash"",""type"":""Hash256""},{""name"":""siblings"",""type"":""Array""},{""name"":""leafIndex"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":34021,""safe"":true},{""name"":""verifyEmergencyWithdrawalLeafWithProof"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""leafHash"",""type"":""Hash256""},{""name"":""siblings"",""type"":""Array""},{""name"":""leafIndex"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":34085,""safe"":true},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":34149,""safe"":false}],""events"":[{""name"":""ChainRegistered"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""ByteArray""}]},{""name"":""ChainStatusChanged"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Boolean""}]},{""name"":""GenesisRootRegistered"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash256""}]},{""name"":""BatchSubmitted"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash256""}]},{""name"":""BatchFinalized"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash256""}]},{""name"":""ForcedTransactionEnqueued"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash160""},{""name"":""arg4"",""type"":""Hash256""}]},{""name"":""ForcedTxConsumed"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""}]},{""name"":""CensorshipReported"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""}]},{""name"":""ForcedTransactionsConsumed"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Integer""}]},{""name"":""GlobalRootPublished"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash256""}]},{""name"":""GlobalRootProofAccepted"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash256""},{""name"":""arg3"",""type"":""Hash256""}]},{""name"":""BatchReverted"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""}]},{""name"":""GovernanceLocked"",""parameters"":[]},{""name"":""FeesWithdrawn"",""parameters"":[{""name"":""arg1"",""type"":""Hash160""},{""name"":""arg2"",""type"":""Integer""}]},{""name"":""SharedBridgeChanged"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]},{""name"":""GovernanceControllerChanged"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]}]},""permissions"":[{""contract"":""*"",""methods"":""*""}],""trusts"":[],""extra"":{""Author"":""R3E Network"",""Description"":""Consolidated L1 Rollup Hub for Neo Elastic Network."",""Version"":""0.1.0"",""Sourcecode"":""https://github.com/r3e-network/neo-n4/tree/master/contracts/NeoHub.RollupHub"",""nef"":{""optimization"":""Basic""}}}");

    /// <summary>
    /// Optimization: "Basic"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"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////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRWlKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRWkAILUkkEDbMEBXAAN6ShAuBCIISgH/ADIGAf8AkUp4eVHQRXoYqUoQLgQiCEoB/wAyBgH/AJFKeHkRnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EV6IKlKEC4EIghKAf8AMgYB/wCRSnh5Ep5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFegAYqUoQLgQiCEoB/wAyBgH/AJFKeHkTnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVAVwADekoQLgQiCEoB/wAyBgH/AJFKeHlR0EV6GKlKEC4EIghKAf8AMgYB/wCRSnh5EZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFeiCpShAuBCIISgH/ADIGAf8AkUp4eRKeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRXoAGKlKEC4EIghKAf8AMgYB/wCRSnh5E55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFegAgqUoQLgQiCEoB/wAyBgH/AJFKeHkUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EV6ACipShAuBCIISgH/ADIGAf8AkUp4eRWeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRXoAMKlKEC4EIghKAf8AMgYB/wCRSnh5Fp5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFegA4qUoQLgQiCEoB/wAyBgH/AJFKeHkXnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVAVwIBeDRZNcbs//9waAuYJhBoStgkCUrKACAoAzoiP3g1VPL//zWn7P//cWkLmCQgDBtnZW5lc2lzIHJvb3Qgbm90IHJlZ2lzdGVyZWTgaUrYJAlKygAgKAM6IgJAVwABeAAgNY3x//9AVwEBeDQ1NV3s//9waAuXJgUQIiRoStgmBkUQIgTbIUoQBAAAAAAAAAAAAQAAAAAAAAC7JAM6IgJAVwABeAAhNUjx//9AStgmBkUQIgTbIUBXAQJ5eDQWNQzs//9waAuXJgUQIgVoEM4iAkBXAAJ5eAAiNfX1//9AzkBXAQJ5eDQXNeLr//9waAuXJgYQiCIFaNswIgJAVwACeXgAIzXK9f//QFcAATWG6///Qfgn7IwkEwwObm90IGF1dGhvcml6ZWTgNczr//+qJBYMEWdvdmVybmFuY2UgbG9ja2Vk4HhK2SgkBkUJIgbKABSzJAUJIgZ4ELOqJBIMDWludmFsaWQgb3duZXLgeAwBAdswNb3q//9AVwEADAEC2zA1R+v//3BoC5cmGgwUAAAAAAAAAAAAAAAAAAAAAAAAAAAiDmhK2CQJSsoAFCgDOiICQFcBAXg0NTUP6///cGgLlyYFECIkaErYJgZFECIE2yFKEAQAAAAAAAAAAAEAAAAAAAAAuyQDOiICQFcAAXgAQDX67///QFcBAXg0NTXK6v//cGgLlyYFECIkaErYJgZFECIE2yFKEAQAAAAAAAAAAAEAAAAAAAAAuyQDOiICQFcAAXgAQTW17///QFcAATW06v//JiE1qvn//0H4J+yMJBMMDm5vdCBhdXRob3JpemVk4CIfNSvq//9B+CfsjCQTDA5ub3QgYXV0aG9yaXplZOB4StkoJAZFCSIGygAUsyQFCSIGeBCzqiQiDB1pbnZhbGlkIGdvdmVybmFuY2UgY29udHJvbGxlcuB4DAFD2zA1bun//3gRwAwbR292ZXJuYW5jZUNvbnRyb2xsZXJDaGFuZ2VkQZUBb2FAVwIBNQH5//9waAwUAAAAAAAAAAAAAAAAAAAAAAAAAACYJj14EcAVDA1pc0NoYWluUGF1c2VkaEFifVtScWmqJB8MGmNoYWluIHBhdXNlZCBieSBnb3Zlcm5hbmNl4EBBYn1bUkBXAAJ5eABFNXPz//9AVwACeXgAQjVm8///QFcDA3l4AE01WfP//3BoyhGeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4hxEHIiPmhqzkppalHQRWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yRWpoyrUkwHpKEC4EIghKAf8AMgYB/wCRSmloylHQRWkiAkBXAAJ5eABGNbby//9AVwECGYhweEpoEFHQRXkRaDWx+f//aCICQFcAAnl4AEc1kPL//0BXAgIQcBBxI/oAAABoeHlpnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ/OGGmgSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn6hKEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkZJKEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkUpwRWlKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRWkYtSUI////aCICQFcAA3oQlyYGEIgiBnh5eowiAkBXAAIAIHl4NObbKErYJAlKygAgKAM6IgJA2yhK2CQJSsoAICgDOkBXCgN4ELckHgwZY2hhaW5JZCAwIHJlc2VydmVkIGZvciBMMeB5yhC3JBYMEXRyYW5zYWN0aW9uIGVtcHR54HnKAgCQAQC2JBEMDHR4IHRvbyBsYXJnZeB6DCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAJeqJBoMFXRyYW5zYWN0aW9uIGhhc2ggemVyb+B4Nf3u//8kEwwOY2hhaW4gaW5hY3RpdmXgeDW0/P//eXBoNToCAABxaXqXJCQMH3R4SGFzaCBkb2VzIG5vdCBtYXRjaCBlbmNvZGVkVHjgQS1RCDATznJqStkoJAZFCSIGygAUsyQFCSIGahCzqiQFCSIIakH4J+yMJD4MOXRyYW5zYWN0aW9uIHNlbmRlciBtdXN0IHNpZ24gdGhlIGZvcmNlZC1pbmNsdXNpb24gcmVxdWVzdOBBt8OIAwHoA6FKEC4EIg5KA/////8AAAAAMgwD/////wAAAACRczWeHAAAdGtsnkoQLgQiDkoD/////wAAAAAyDAP/////AAAAAJF1bWu4JCcMImZvcmNlZC1pbmNsdXNpb24gZGVhZGxpbmUgb3ZlcmZsb3fgeDWr+v//dm1oemo1eBwAAHcHbwdueDUUHgAAeDXJ+v//bhGeShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJFQNQQfAAA1FR8AAHcIbwgQtyekAAAAajXC8v//dwlvCTUM5f//C5ckKgwlZm9yY2VkIGZlZSB0cmFuc2ZlciBhbHJlYWR5IGluIGZsaWdodOBvCG8JNbAeAABqQdv+qHRvCAtUNwEAJBwMF0dBUyBmZWUgdHJhbnNmZXIgZmFpbGVk4G8JNafk//8LlyQpDCRmb3JjZWQgZmVlIGNhbGxiYWNrIGRpZCBub3QgY29tcGxldGXgempueBTADBlGb3JjZWRUcmFuc2FjdGlvbkVucXVldWVkQZUBb2FuIgJAVw4BeMoCAJABALYkJAwfY2Fub25pY2FsIHRyYW5zYWN0aW9uIHRvbyBsYXJnZeAQcHhoSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcFA19gcAABCXJCQMH3Vuc3VwcG9ydGVkIHRyYW5zYWN0aW9uIHZlcnNpb27gFGh4NfcHAABoFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnBFaHg1lwgAAHFoGJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnBFaHg1WwgAAHJoGJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnBFFGh4NUMHAABoFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnBFaRC4JAUJIgVqELgkBQkiWWkD/////////39qn0oDAAAAAAAAAIAuBCIOSgP/////////fzIyBP//////////AAAAAAAAAACRSgP/////////fzIUBAAAAAAAAAAAAQAAAAAAAACftiQdDBhpbnZhbGlkIHRyYW5zYWN0aW9uIGZlZXPgIGh4NbMIAABzawP/////AAAAAJFKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdGsAIKlKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnBFbBC3JCIMHXRyYW5zYWN0aW9uIHJlcXVpcmVzIGEgc2lnbmVy4GzEIXUQdiO4AAAAEHcHImYAFGhtbwfOeDUHCwAAqiQhDBxkdXBsaWNhdGUgdHJhbnNhY3Rpb24gc2lnbmVy4G8HSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdwdFbwdutSSYaEptblHQRWh4NVELAABKcEVuSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdkVubLUlSv///yBsn0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9oeDUgBwAASnNFawP/////AAAAAJFKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdmsAIKlKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnBFEHcHEHcII7kAAABvB2h4NZcSAAB3CW8JA/////8AAAAAkUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KdwdFbwkAIKlKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnBFbwhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ93CEVvCG61JUj///8C//8AAGh4NdoFAABKc0VrA/////8AAAAAkUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ93CGsAIKlKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnBFbwgQtyQgDBt0cmFuc2FjdGlvbiBzY3JpcHQgaXMgZW1wdHngbwhoeDUKAwAAaG8InkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcEVodwkgaHg1+gQAAEpzRWsD/////wAAAACRSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3cKawAgqUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcEVvCmyXJCcMInRyYW5zYWN0aW9uIHdpdG5lc3MgY291bnQgbWlzbWF0Y2jgEHcLI7ABAAABAARoeDVKBAAASnNFawP/////AAAAAJFKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdwxrACCpSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pwRW8MaHg1ngEAAGhvDJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnBFAQAEaHg1jwMAAEpzRWsD/////wAAAACRSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3cNawAgqUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcEVvDWh4NeMAAABobw2eSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pwRW8LSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdwtFbwtvCrUlUP7//2h4ypckHwwadHJhaWxpbmcgdHJhbnNhY3Rpb24gYnl0ZXPgeBBvCYzbKDcAAErYJAlKygAgKAM6IgJAVwACeRC4JAUJIgZ5eMq1JBoMFXRydW5jYXRlZCB0cmFuc2FjdGlvbuB4ec4iAkBXAAN6ELgkJgwhbmVnYXRpdmUgdHJhbnNhY3Rpb24gZmllbGQgbGVuZ3Ro4HkQuCQgDBtuZWdhdGl2ZSB0cmFuc2FjdGlvbiBvZmZzZXTgeXjKtiQlDCB0cmFuc2FjdGlvbiBvZmZzZXQgZXhjZWVkcyBpbnB1dOB6eMp5n0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+2JC4MKXRyYW5zYWN0aW9uIGZpZWxkIGV4Y2VlZHMgcmVtYWluaW5nIGJ5dGVz4EBXAgIYeXg1H////xBwEHEjOgEAAGh5aZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfeDWv/v//aRigSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn6hKAwAAAAAAAACALgQiDkoD/////////38yMgT//////////wAAAAAAAAAAkUoD/////////38yFAQAAAAAAAAAAAEAAAAAAAAAn5JKAwAAAAAAAACALgQiDkoD/////////38yMgT//////////wAAAAAAAAAAkUoD/////////38yFAQAAAAAAAAAAAEAAAAAAAAAn0pwRWlKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRWkYtSXI/v//aCICQFcEA3h5SpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfgVA1av3//3BocWgB/AC3J/sBAABoAf0AlyYFEiINaAH+AJcmBRQiAxhyanl4NW79//8QSnFFEHMj/gAAAGl5a55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfeDX8/P//axigSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn6hKEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkZJKEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkUpxRWtKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zRWtqtSUE////eWqeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qBRWgB/QCXJi5pAf0AuCQlDCBub24tY2Fub25pY2FsIHRyYW5zYWN0aW9uIHZhcmludOAiZ2gB/gCXJjBpAv//AAC3JCUMIG5vbi1jYW5vbmljYWwgdHJhbnNhY3Rpb24gdmFyaW504CIyaQP/////AAAAALckJQwgbm9uLWNhbm9uaWNhbCB0cmFuc2FjdGlvbiB2YXJpbnTgaXpKEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkbYkKQwkdHJhbnNhY3Rpb24gY29sbGVjdGlvbiBleGNlZWRzIGxpbWl04HkAIKhKAwAAAAAAAACALgQiDkoD/////////38yMgT//////////wAAAAAAAAAAkUoD/////////38yFAQAAAAAAAAAAAEAAAAAAAAAn2lKEC4EIg5KA/////8AAAAAMgwD/////wAAAACRkiICQFcBBBBwI6QAAAB4eWieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn854emieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn86YJgUJIkBoSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcEVoe7UlXv///wgiAkBXBAIAFHl4NQ76//95ABSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qBRXh5SpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfgVA1cfn//3BoHpEQlyQFCSITaAGAAJEQlyYFCCIHaAGAAJckJwwiaW52YWxpZCB0cmFuc2FjdGlvbiB3aXRuZXNzIHNjb3Blc+BoIJEQmCcbAQAAIHl4NXv7//9xaQP/////AAAAAJFKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcmkAIKlKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSoFFagAUoEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ95eDWi+P//eWoAFKBKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KgUVoACCREJgnxQEAACB5eDVa+v//cWkD/////wAAAACRSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JpACCpSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qBRWoAIaBKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfeXg1gff//xBzI6AAAAB5awAhoEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+eSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3g11AEAAGtKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zRWtqtSVi////eWoAIaBKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KgUVoAECREJgnJQEAACB5eDWP+P//cWkD/////wAAAACRSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JpACCpSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qBRRBzI54AAAB4eUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4FQNYD1//8RtiQgDBtpbnZhbGlkIHdpdG5lc3MgcnVsZSBhY3Rpb27gE3l4NaYAAABKgUVrSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VrarUlZP///3kiAkBXAAJ4ec4SlyYFCCIHeHnOE5ckHAwXaW52YWxpZCBzZWNwMjU2cjEgcG9pbnTgACF5eDVW6f//2yhK2CQJSsoAISgDOkHPmYcCRUBBz5mHAkDbKErYJAlKygAhKAM6QFcEA3oQtyQnDCJ3aXRuZXNzIGNvbmRpdGlvbiBuZXN0aW5nIHRvbyBkZWVw4Hh5SpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfgVA1T/T//3BoEJcmaXh5SpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfgVA1EPT//xG2JCYMIWludmFsaWQgYm9vbGVhbiB3aXRuZXNzIGNvbmRpdGlvbuB5Iz0CAABoEZcmP3oRn0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ95eDX1/v//I/sBAABoEpcmBQgiBWgTlyciAQAAIHl4Nef1//9xaQP/////AAAAAJFKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcmkAIKlKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSoFFahC3JCUMIGVtcHR5IHdpdG5lc3MgY29uZGl0aW9uIGNoaWxkcmVu4BBzInB6EZ9KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfeXg1BP7//0qBRWtKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zRWtqtSSPeSPOAAAAaAAYlyYFCCIGaAAolyY/ABR5eDWK8v//eQAUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ8if2gAGZcmBQgiBmgAKZcmRgAheXg1PvL//3l4Nfn8//95ACGeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnyIsaAAglyQjDB51bmtub3duIHdpdG5lc3MgY29uZGl0aW9uIHR5cGXgeSICQFcGA3h5SpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfgVA1bfH//3AQcWgRlyYLEUpxRSMqAwAAaAARlyclAgAAEkpxRRh5eDV28f//eRieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qBRXh5SpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfgVA12vD//3JqEJcmBQgiBWoglyYFCCIGagASlyYFCCIGagAUlyYFCCIGagAWlyYFCCIGagAYlyYFCCIGagAalyYFCCIGagAclyYFCCIGagAflyYFCCIHagH/AJckIQwcaW52YWxpZCBvcmFjbGUgcmVzcG9uc2UgY29kZeB5cwL//wAAeXg1tfL//3RsA/////8AAAAAkUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ91bAAgqUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KgUVteXg1DfD//3ltnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KgUVqEJcmBQgiNXlrEZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACflyQ3DDJub24tc3VjY2VzcyBvcmFjbGUgcmVzcG9uc2UgbXVzdCBoYXZlIGVtcHR5IHJlc3VsdOAjAQEAAGgAIJcmRxRKcUUUeXg1UO///3kUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KgUUjtgAAAGgAIZcmQgAgeXg1CO///3kAIJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSoFFIm1oACKXJkQYSnFFEXl4Nb/u//95EZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSoFFIiUJJCIMHXVua25vd24gdHJhbnNhY3Rpb24gYXR0cmlidXRl4GkQlyYFCCIHemmREJckMwwuZHVwbGljYXRlIG5vbi1yZXBlYXRhYmxlIHRyYW5zYWN0aW9uIGF0dHJpYnV0ZeB6aZJKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSoJFeQAgqEoDAAAAAAAAAIAuBCIOSgP/////////fzIyBP//////////AAAAAAAAAACRSgP/////////fzIUBAAAAAAAAAAAAQAAAAAAAACfekoQLgQiDkoD/////wAAAAAyDAP/////AAAAAJGSIgJANwAAQNsoQEEtUQgwQEG3w4gDQFcBAAwBSdswNSbJ//9waAuXJgcBIBwiHGhK2CYGRRAiBNshShADAAAAAAEAAAC7JAM6IgJAVwQEADiIcHjbMHEQciI+aWrOSmhqUdBFakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JFagAUtSTAedswchBzIm9qa85KaAAUa55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFa0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NFawAgtSSPespKEC4EIghKAf8AMgYB/wCRSmgANFHQRXrKGKlKEC4EIghKAf8AMgYB/wCRSmgANVHQRXrKIKlKEC4EIghKAf8AMgYB/wCRSmgANlHQRXrKABipShAuBCIISgH/ADIGAf8AkUpoADdR0EUUiHN7ShAuBCIISgH/ADIGAf8AkUprEFHQRXsYqUoQLgQiCEoB/wAyBgH/AJFKaxFR0EV7IKlKEC4EIghKAf8AMgYB/wCRSmsSUdBFewAYqUoQLgQiCEoB/wAyBgH/AJFKaxNR0EVoeotriyICQItAVwUDesoAPLgkBQkiCnrKAjyQAQC2JBgME2VudHJ5IHNpemUgbWlzbWF0Y2jgesoC//8AALcmCQL//wAAIgR6ynB5eDWm3f//aBB6NY7f//9QNbXM//9ocRFyI8cAAAB6ymmfSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NrAv//AAC3JgkC//8AACIDa3RqeXg1T93//2xpejUq3///UDVRzP//aWyeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pxRWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yRWl6yrUlOv///0BXAAJ5eEGb9mfOQeY/GIRAQeY/GIRAVwEADAFI2zA1Ccb//3BoC5cmBRAiDWhK2CYGRRAiBNshIgJANwEAQEHb/qh0QFcLBXgQtyQhDBxjaGFpbklkIDAgaXMgcmVzZXJ2ZWQgZm9yIEwx4Hp4NaXa//+XJCMMHmZvcmNlZCB0cmFuc2FjdGlvbiBxdWV1ZSBvcmRlcuB4NS3Z//9weRC3JAUJIgV5aJckNgwxY29uc3VtZSBtdXN0IHJlZmVyZW5jZSB0aGUgbGF0ZXN0IGZpbmFsaXplZCBiYXRjaOBoEZ5KEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkXg1TNn//zUUxf//C5ckNgwxY2Fubm90IGNvbnN1bWUgd2hpbGUgYSBuZXdlciBwZW5kaW5nIGJhdGNoIGV4aXN0c+B7C5gkFgwRc2libGluZ3MgcmVxdWlyZWTge3FpygBAtiQTDA5wcm9vZiB0b28gZGVlcOB6eDU52///NZ3E//9yaguYJBQMD2VudHJ5IG5vdCBmb3VuZOBq2zBzazXiAQAARQAUazUM3f//dHp4NbHb//91bTVjxP//C5ckFQwQYWxyZWFkeSBjb25zdW1lZOAMAQHbMG019cn//3l4NW3Y//81NcT//3ZuC5gkFAwPYmF0Y2ggbm90IGZvdW5k4Hl4NQPY//8TlyQYDBNiYXRjaCBub3QgZmluYWxpemVk4AAgAFxu2zA1d9z//9soStgkCUrKACAoAzp3B28HDCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAJeqJB4MGWJhdGNoIGhhcyBubyB0cmFuc2FjdGlvbnPgfGlvB2w13QEAACQlDCBpbnZhbGlkIGZvcmNlZC10cmFuc2FjdGlvbiBwcm9vZuB4NYzY//96EZ5KEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkVA1DP3//3l4NbbZ//93CG8INSPD//93CRB3Cm8JC5gmKW8JStgmBkUQIgTbIUoQBAAAAAAAAAAAAQAAAAAAAAC7JAM6SncKRW8KEZ5KEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkW8INZP8//96eBLADBBGb3JjZWRUeENvbnN1bWVkQZUBb2FAVwMBeMoAPLgkFAwPZW50cnkgbWFsZm9ybWVk4AA0eDVgxP//cGgQtyQFCSIJaAIAkAEAtiQaDBVlbnRyeSBsZW5ndGggbWlzbWF0Y2jgADxoSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcWkC//8AALcmCQL//wAAIgNpcnjKapckGgwVZW50cnkgbGVuZ3RoIG1pc21hdGNo4GkiAkBXBwR6C5gkFgwRc2libGluZ3MgcmVxdWlyZWTgenBoygBAtiQTDA5wcm9vZiB0b28gZGVlcOB42zBxe3IQcyOwAAAAaGvOdGzKACCXJB0MGHNpYmxpbmcgbXVzdCBiZSAzMiBieXRlc+BqEZEQlyYHaWyLIgVsaYt1bdsoNwAAdm43AADbMEpxRWoRqUoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRSnJFa0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NFa2jKtSVR////ahCYJgUJIhR5adsoStgkCUrKACAoAzqXIgJAVwMCeXg1qgAAAKokFQwQYWxyZWFkeSBjb25zdW1lZOB5eDXv1///cGg1e8D//wuXJCAMG2NlbnNvcnNoaXAgYWxyZWFkeSByZXBvcnRlZOB5eDRxcUG3w4gDAegDoUoQLgQiDkoD/////wAAAAAyDAP/////AAAAAJFyamm1JgUJIi0MAQHbMGg1z8X//3l4EsAMEkNlbnNvcnNoaXBSZXBvcnRlZEGVAW9hCCICQFcAAnl4NTfX//8167///wuYIgJAVwsCeXg1c9b//zXXv///cGgLmCQUDA9lbnRyeSBub3QgZm91bmTgaNswcWk1HP3//3JpymqXJj5qFJ9KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfaTVdwf//IwoDAABqacqfSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NrAv//AACeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnxGfSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnwL//wAASg8qC0sCAAAAgCoDOqF0acpsEZ9KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfAv//AACgSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdWptn0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ92bHl4NZnU//818L3//3cHbwcLmCQYDBNlbnRyeSBjaHVuayBtaXNzaW5n4G8H2zB3CG8Iym6XJCAMG2VudHJ5IGNodW5rIGxlbmd0aCBtaXNtYXRjaOBvCMoUuCZCbwhvCMoUn0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9QNUu///8j+AAAAGwRlyYFaSJBbBGfSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3l4NcTT//81G73//9swdwlvCW8JyhRvCMqfSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn59KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfFG8Iyp9KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfjG8Ii3cKEG8KNVW+//8iAkBXAAJ5eDQFIgJAVwoCeXg179L//zVTvP//cGgLlyYJEIgjPwEAAGjbMHFpNaP5//9yacpqlyYIaSMoAQAAaXNpynQRdSMRAQAAbXl4Nb/S//81Frz//3ZuC5gkGAwTZW50cnkgY2h1bmsgbWlzc2luZ+Bu2zB3B2psn0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ93CG8IAv//AAC3JgkC//8AACIEbwh3CW8Hym8JlyQgDBtlbnRyeSBjaHVuayBsZW5ndGggbWlzbWF0Y2jga28Hi0pzRWxvB8qeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0p0RW1KnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ91RWxqtSXx/v//ayICQFcAAnl4NW7S//81/Lr//wuYIgJAVwABNbi6//9B+CfsjCQTDA5ub3QgYXV0aG9yaXplZOA1/rr//6okFgwRZ292ZXJuYW5jZSBsb2NrZWTgeBC4JB0MGGZlZSBtdXN0IGJlIG5vbi1uZWdhdGl2ZeB4DAFI2zA1afT//0BXAwNBOVNuPAwUz3bii9AGLEpHjuNVYQETGfPPpNKXJCIMHW9ubHkgbmF0aXZlIEdBUyBmZWVzIGFjY2VwdGVk4HhK2SgkBkUJIgbKABSzJAUJIgZ4ELOqJAUJIgt4QS1RCDATzpckKQwkZmVlIHBheWVyIG11c3QgYmUgdHJhbnNhY3Rpb24gc2VuZGVy4Hg1p8f//3BoNfO5//9xaQuYJEYMQXVuc29saWNpdGVkIEdBUyB0cmFuc2ZlciByZWplY3RlZDsgdXNlIGVucXVldWVGb3JjZWRUcmFuc2FjdGlvbigp4GlK2CYGRRAiBNshcmoQtyQFCSIFeWqXJCMMHmluY29ycmVjdCBmb3JjZWQtaW5jbHVzaW9uIGZlZeBoNCBAQTlTbjxADBTPduKL0AYsSkeO41VhARMZ88+k0kBXAAF4QZv2Z85BL1jF7UBBL1jF7UBXAAI1+rj//0H4J+yMJBMMDm5vdCBhdXRob3JpemVk4DVAuf//qiQWDBFnb3Zlcm5hbmNlIGxvY2tlZOB5eDQDQFcBAnhK2SgkBkUJIgbKABSzJAUJIgZ4ELOqJBYMEWludmFsaWQgcmVjaXBpZW504HkQtyQcDBdhbW91bnQgbXVzdCBiZSBwb3NpdGl2ZeBB2/6odDcCAHBoebgkHQwYaW5zdWZmaWNpZW50IGZlZSBiYWxhbmNl4EHb/qh0eHkLVDcBACQeDBlHQVMgZmVlIHdpdGhkcmF3YWwgZmFpbGVk4Hl4EsAMDUZlZXNXaXRoZHJhd25BlQFvYUA3AgBAVwABNfq3//9B+CfsjCQTDA5ub3QgYXV0aG9yaXplZOA1QLj//6okFgwRZ292ZXJuYW5jZSBsb2NrZWTgeAA8uCQFCSIJeAKAUQEAtiQaDBVkZWFkbGluZSBvdXQgb2YgcmFuZ2XgeAwBSdswNaHx//9AVwQCeRCXJgcjGgEAAHg1n8z//3B4Nd3M//9xaHmeShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJFptiQnDCJmb3JjZWQgdHJhbnNhY3Rpb24gcXVldWUgdW5kZXJmbG934Gh5nkoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRcng1Qsz//2pQNfDw//9ocyJFa3g1U87//wwBAdswUDW1vP//a0qcShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJFzRWtqtSS6eWh4E8AMGkZvcmNlZFRyYW5zYWN0aW9uc0NvbnN1bWVkQZUBb2FAVwABeDWGy///QFcCAXg1fMv//3B4NbrL//9xaWi4JjNpaJ9KEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkSIDECICQFcYCngQtyQeDBlHYXRld2F5IGVwb2NoIG11c3QgYmUgPiAw4HkLmCQkDB9jb25zdGl0dWVudCByZWZlcmVuY2VzIHJlcXVpcmVk4HlwfBC3JAUJIgd8AQAQtiQmDCFjb25zdGl0dWVudCBjb3VudCBtdXN0IGJlIDEuLjQwOTbgaMp8SgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnxygSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn5ckKgwlY29uc3RpdHVlbnQgcmVmZXJlbmNlIGxlbmd0aCBtaXNtYXRjaOB7DCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAJeqJCYMIWNvbnN0aXR1ZW50IHJvb3QgbXVzdCBiZSBub24temVyb+B9NWMKAAAkQQw8cGFzcy10aHJvdWdoL3Jlc2VydmVkIGFnZ3JlZ2F0aW9uIGJhY2tlbmQgaXMgbm90IHB1Ymxpc2hhYmxl4H4RuCQFCSIFfhS2JB0MGHByb29mU3lzdGVtIG11c3QgYmUgMS4uNOB/Bwwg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/3p4EsAME0dsb2JhbFJvb3RQdWJsaXNoZWRBlQFvYWp7eBPADBdHbG9iYWxSb290UHJvb2ZBY2NlcHRlZEGVAW9hEHcOEHcPEHcQIwUBAABvEEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ8coEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ93EW8RaDWprv//dxJvERSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2g1A8T//3cTbxAQtyQFCSIHbxJvDpgmHW8Pbw41IAQAALcmEW8ONU8EAABvD1A1Neb//28SSncORW8TSncPRW8QSpxKEC4EIg5KA/////8AAAAAMgwD/////wAAAACRdxBFbxB8tSX8/v//bw4QtyQFCSIMbw9vDjXEAwAAtyYRbw418wMAAG8PUDXZ5f//EHcQI1wBAABvEEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ8coEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ93EW8RaDV0rf//dxJvERSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2g1zsL//3cTbxNvEjV8v///NUSr//93FG8UC5gkFwwSbWlzc2luZyBjb21taXRtZW504G8U2zB3FQAgAbwAbxU1nMP//9soStgkCUrKACAoAzp3FgAgAdwAbxU1gcP//9soStgkCUrKACAoAzp3F28XbxZvE28SFMAfDBNwdWJsaXNoTWVzc2FnZVJvb3RzaUFifVtSRW8QSpxKEC4EIg5KA/////8AAAAAMgwD/////wAAAACRdxBFbxB8tSWl/v//CCICQFcAAXgQmCQFCSIHeAH+AJgkBQkiB3gB/wCYIgJAVwQIAaoAiHBYcRByIj5pas5KaGpR0EVqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfckVqacq1JMBB2/6odNswchBzIm5qa85KaBhrnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVrSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VrABS1JJB/BwAcaDU8uf//eAA8aDWruv//eQBEaDUquf//egBkaDUhuf//ewGEAGg1mLn//3xKaAGIAFHQRX1KaAGJAFHQRX4BigBoNfu4//9o2yg3AABzazcAANsw2yhK2CQJSsoAICgDOiICQFcBARmIcBxKaBBR0EV4EWg1Qbr//2giAkBXAQF4NONwHUpoEFHQRWgiAkBXAQAMAQ7bMDUJqf//cGgLlyYFECIkaErYJgZFECIE2yFKEAQAAAAAAAAAAAEAAAAAAAAAuyQDOiICQFcCAB3EAHAQcSI9EIhKaGlR0EVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVpaMq1JMFoIgJAVwIBeDWerf//NX2o//9waAuYJBkMFGNoYWluIG5vdCByZWdpc3RlcmVk4GjbMHFpAFbOEJgiAkBXAQF4NDU1SKj//3BoC5cmBRAiJGhK2CYGRRAiBNshShAEAAAAAAAAAAABAAAAAAAAALskAzoiAkBXAAF4GjU0rf//QFcAAnl4GTUIsv//QFcDA3nKACCXJCIMHUdhdGV3YXkgbGVhZiBtdXN0IGJlIDMyIGJ5dGVz4HlwenEQcmkRkRGXJ78AAABqeMq1JB4MGUdhdGV3YXkgZnJvbnRpZXIgb3ZlcmZsb3fgeGrOygAglyQjDB5HYXRld2F5IGZyb250aWVyIGlzIGluY29tcGxldGXgaHhqzjWUAAAASnBFEIhKeGpR0EVpEalKEC4EIg5KA/////8AAAAAMgwD/////wAAAACRSnFFakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JFI0H///9qeMq1JB4MGUdhdGV3YXkgZnJvbnRpZXIgb3ZlcmZsb3fgaEp4alHQRUBXAQJ4ygAglyQFCSIHecoAIJckIgwdR2F0ZXdheSBub2RlIG11c3QgYmUgMzIgYnl0ZXPgeHmL2yg3AABwaDcAANswIgJAVwQCEIhwEHEQciMEAQAAeGrOc2vKEJcmByPCAAAAa8oAIJckIAwbR2F0ZXdheSBmcm9udGllciBpcyBjb3JydXB04GjKEJcmD2tKcEVqSnFFI4oAAAB5JkZparUmQWhoNVr///9KcEVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUUivmhrNRv///9KcEVqEZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnFFakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JFanjKtSX9/v//aMoAIJckHgwZR2F0ZXdheSBmcm9udGllciBpcyBlbXB0eeBoIgJAVwEBeDUc/P//NVOl//9waAuXJiYMIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIg5oStgkCUrKACAoAzoiAkBXAQF4Ne77//81DKX//3BoC5cmJgwgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAiDmhK2CQJSsoAICgDOiICQFcAATX3pP//JiE17bP//0H4J+yMJBMMDm5vdCBhdXRob3JpemVk4CIfNW6k//9B+CfsjCQTDA5ub3QgYXV0aG9yaXplZOB4StkoJAZFCSIGygAUsyQFCSIGeBCzqiQaDBVpbnZhbGlkIHNoYXJlZCBicmlkZ2XgeAwBC9swNbmj//94EcAME1NoYXJlZEJyaWRnZUNoYW5nZWRBlQFvYUBXBAN62yg3AABwaDcAANswcQBAiHIQcyOtAAAAaWvOSmprUdBFegHcAGueSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn85KagAga55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFa0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NFawAgtSVU////eXg1Vfv//2pQNQyp//9AVwAEexCXJEgMQ1YxIGNhbm5vdCBjb25zdW1lIGZvcmNlZCB0cmFuc2FjdGlvbnM7IHVzZSBzdWJtaXRBbmRGaW5hbGl6ZUJhdGNoVjLgCRB6eXg0A0BXBQV4C5gkBQkiCHjKAUEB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AAAAAQAAAJ9xRWkB/AC1JL8QcSJweWnOSmgB/ABpnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVpACC1JI4QcSOlAAAAeAH8AGmeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn85KaAEcAWmeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRWlKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRWkAILUlXP///xBxInB6ac5KaAE8AWmeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRWlKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRWkAILUkjnsBXAFoNUyq//98J5gAAAB9exCXJgUQIgh9NQSv//97UzWbAAAAcWnbMHIQcyJwamvOSmgBYAFrnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVrSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VrACC1JI5o2yg3AABxaTcAAErYJAlKygAgKAM6IgJAVwkDegEAAbYkIQwcdG9vIG1hbnkgZm9yY2VkIHRyYW5zYWN0aW9uc+B6EJgmBQgiBXkQlyQrDCZlbXB0eSBxdWV1ZSBiaW5kaW5nIG11c3Qgc3RhcnQgYXQgemVyb+B4NUeu//9weWi2JAUJIjN6aHmfShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJG2JCcMImZvcmNlZCB0cmFuc2FjdGlvbiBxdWV1ZSB1bmRlcmZsb3fgACcAKHpKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfoEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+eSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4hxAG5KaRBR0EUAZUppEVHQRQBvSmkSUdBFAC1KaRNR0EUAbkppFFHQRQA0SmkVUdBFAC9KaRZR0EUAZkppF1HQRQBvSmkYUdBFAHJKaRlR0EUAY0ppGlHQRQBlSmkbUdBFAGRKaRxR0EUALUppHVHQRQBxSmkeUdBFAHVKaR9R0EUAZUppIFHQRQB1SmkAEVHQRQBlSmkAElHQRQAvSmkAE1HQRQB2SmkAFFHQRQAxSmkAFVHQRRBKaQAWUdBFeAAXaTV7p///eQAbaTVpqP//egAjaTVpp///ACdyEHMjjgEAAHlrnkoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRdGx4NaGt//81BZf//3VtC5gkIQwcZm9yY2VkIHF1ZXVlIGVudHJ5IG5vdCBmb3VuZOBt2zB2bjU91P//RWxqaTXip///ABRuNV+v///bMHcHEHcII6YAAABvB28IzkppahieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn28InkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVvCEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3cIRW8IACC1JVr///9qACieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pyRWtKnEoQLgQiDkoD/////wAAAAAyDAP/////AAAAAJFzRWt6tSV0/v//adsoNwAAc2s3AABK2CQJSsoAICgDOiICQFcABAh7enl4NY7y//9AVwAEexCXJD0MOFYxIGNhbm5vdCBjb25zdW1lIGZvcmNlZCB0cmFuc2FjdGlvbnM7IHVzZSBzdWJtaXRCYXRjaFYy4AkQenl4NANAVwQFEHg1Gpf//3AUeDWmrP//cXgBPAHOcnx7amloenl4NZPz//9paDUZqf//cwwBAdswazW5mv//ACAAPHg1gq3//9soStgkCUrKACAoAzppaBPADA5CYXRjaFN1Ym1pdHRlZEGVAW9hQFcABAh7enl4NI5AVwACNYqU//9B+CfsjCQTDA5ub3QgYXV0aG9yaXplZOA10JT//6okFgwRZ292ZXJuYW5jZSBsb2NrZWTgeXg0A0BXBgJ4NdSc//8kEwwOY2hhaW4gaW5hY3RpdmXgeDWLqv//eDX9p///cHloEZ5KEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkZckHwwabXVzdCBmaW5hbGl6ZSBzZXF1ZW50aWFsbHngeXg1EKj//3FpNQGU//9yaguYJAUJIgdqEM4RlyQWDBFiYXRjaCBub3QgcGVuZGluZ+B5eDUJqP//NdGT//9zawuYJBcMEm1pc3NpbmcgY29tbWl0bWVudOBr2zB0ACAAPGw1L6z//9soStgkCUrKACAoAzp1bG15eDW68f//QFcAAjW0k///JiE1qqL//0H4J+yMJBMMDm5vdCBhdXRob3JpemVk4CIfNSuT//9B+CfsjCQTDA5ub3QgYXV0aG9yaXplZOB5eDQbeXgSwAwNQmF0Y2hSZXZlcnRlZEGVAW9hQFcFAnl4NSun//9waDUck///cWkLmCQUDA9iYXRjaCBub3QgZm91bmTgeDWbpv//cnlqlyd2AQAAaRDOE5ckGAwTYmF0Y2ggbm90IGZpbmFsaXplZOB5EZ5KEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkXg11qb//zWekv//C5ckJQwgcmV2ZXJ0IG5ld2VyIHBlbmRpbmcgYmF0Y2ggZmlyc3TgeXg1Iur//7ckJwwiYmF0Y2ggYWxyZWFkeSBwdWJsaXNoZWQgYnkgZ2F0ZXdheeB5eDV0pv//NTyS//9zawuYJBcMEm1pc3NpbmcgY29tbWl0bWVudOAAIAAca9swNZyq///bKErYJAlKygAgKAM6dAwBBNswaDWwl///eXg1KKb//zWn2P//eXg13+n//zWb2P//eXg115v//zWP2P//eXg1CgEAAHg1XKX//2xQNSyR//94NZSl//95EZ9KEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkVA1Ysv//yO8AAAAeWoRnkoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRlyZGaRDOEZckFgwRYmF0Y2ggbm90IHBlbmRpbmfgDAEE2zBoNd+W//95eDVXpf//NdbX//95eDUSm///NcrX//95eDRFIkIJJD8MOm9ubHkgdGhlIHBlbmRpbmcgb3IgbGF0ZXN0IGZpbmFsaXplZCBiYXRjaCBjYW4gYmUgcmV2ZXJ0ZWTgQFcGAnl4NUyn//9waDW7kP//cWg1a9f//2kLlyYHI+AAAABpStgmBkUQIgTbIUoQBAAAAAAAAAAAAQAAAAAAAAC7JAM6cmoQlyYHI7MAAAB4NWKl//9za2q4JCEMHGZvcmNlZCBoZWFkIHJld2luZCB1bmRlcmZsb3fga2qfShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJF0bHUiP214NV6n//81ydb//21KnEoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRdUVta7UkwHg1+qT//2xQNajJ//9AVwgCeAuYJBQMD2FjdGlvbiByZXF1aXJlZOB4cDXZj///JBoMFWdvdmVybmFuY2Ugbm90IGxvY2tlZOA1t57//3FpQfgn7IwkEwwObm90IGF1dGhvcml6ZWTgeRHAFQwXaXNBcHByb3ZlZEFuZFRpbWVsb2NrZWRpQWJ9W1JyaiQnDCJwcm9wb3NhbCBub3QgYXBwcm92ZWQgKyB0aW1lbG9ja2Vk4FloNe+b//8nJgEAAFnKFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfGJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc2jKa5ckJAwfaW52YWxpZCByZXZlcnRCYXRjaCBhY3Rpb24gc2l6ZeBoWcpQNW6Q//90aFnKFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUDXIpf//dWhtbDU4CwAAUDUvmv//eQBKNYul//811pr//3kASjV+pf//DAEB2zBQNdOT//9tbDXw+v//bWwSwAwNQmF0Y2hSZXZlcnRlZEGVAW9hI+0KAABaaDXCmv//JxABAABayhSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnxieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NoymuXJCYMIWludmFsaWQgZmluYWxpemVCYXRjaCBhY3Rpb24gc2l6ZeBoWspQNT+P//90aFrKFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUDWZpP//dWhtbDU6CwAAUDUAmf//eQBVNVyk//81p5n//3kAVTVPpP//DAEB2zBQNaSS//9tbDVm+P//I9YJAABbaDWrmf//J24BAABbyhSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnxGeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NoymuXJCcMImludmFsaWQgc2V0Q2hhaW5BY3RpdmUgYWN0aW9uIHNpemXgaFvKUDUnjv//dGhbyhSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn84QmHVobWw1MQoAAFA165f//3kASzVHo///NZKY//95AEs1OqP//wwBAdswUDWPkf//bDXxkP//NdCL//92bguYJBkMFGNoYWluIG5vdCByZWdpc3RlcmVk4G7bMHcHbSYFESIDEEpvBwBaUdBFbDW1kP//bwdQNUWR//9tbBLADBJDaGFpblN0YXR1c0NoYW5nZWRBlQFvYSNhCAAAXGg1Npj//yexAQAAXMoUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ8AW55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfACCeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NoymuXJCYMIWludmFsaWQgcmVnaXN0ZXJDaGFpbiBhY3Rpb24gc2l6ZeBoXMpQNYGM//90aFzKFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfAFtTNeai//91aFzKFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfAFueSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1A1jqL//3Zobm1sNUkJAABQNdSV//95AFY1MKH//zV7lv//eQBWNSOh//8MAQHbMFA1eI///25tbDX0if//I6kGAABdaDV+lv//Jk1oSspQXcpRS5+Mc2hrNc0JAABQNYaV//95AEw14qD//zUtlv//eQBMNdWg//8MAQHbMFA1Ko///xBrNVWL//9rUDX3j///I1UGAABeaDUqlv//JwcBAABoyl7KABSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn5ckKAwjaW52YWxpZCBzZXRTaGFyZWRCcmlkZ2UgYWN0aW9uIHNpemXgaF7KABRTNXWh///bKErYJAlKygAUKAM6c2hrNXMJAABQNcOU//95AFA1H6D//zVqlf//eQBQNRKg//8MAQHbMFA1Z47//2tK2SgkBkUJIgbKABSzJAUJIgZrELOqJBoMFWludmFsaWQgc2hhcmVkIGJyaWRnZeBrDAEL2zA134f//2sRwAwTU2hhcmVkQnJpZGdlQ2hhbmdlZEGVAW9hI0cFAABfB2g1G5X//ychAQAAaMpfB8oAFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACflyQwDCtpbnZhbGlkIHNldEdvdmVybmFuY2VDb250cm9sbGVyIGFjdGlvbiBzaXpl4GhfB8oAFFM1XKD//9soStgkCUrKABQoAzpzaGs1lggAAFA1qpP//3kAUTUGn///NVGU//95AFE1+Z7//wwBAdswUDVOjf//a0rZKCQGRQkiBsoAFLMkBQkiBmsQs6okIgwdaW52YWxpZCBnb3Zlcm5hbmNlIGNvbnRyb2xsZXLgawwBQ9swNb6G//9rEcAMG0dvdmVybmFuY2VDb250cm9sbGVyQ2hhbmdlZEGVAW9hIx4EAABfCGg18pP//ydIAQAAXwjKFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc2jKa7gkHwwaaW52YWxpZCBzZXRGZWUgYWN0aW9uIHNpemXgaF8IylA1pIj//0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ90bBC4JAUJIjZoymtsnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+XJCEMHGludmFsaWQgc2V0RmVlIGFtb3VudCBsZW5ndGjgbBCXJgUQIhJsa2g1qZ7//wwBANswi9shdWhtNS0HAABQNfyR//95AFI1WJ3//zWjkv//eQBSNUud//8MAQHbMFA1oIv//20MAUjbMDW6v///I84CAABfCWg1opL//yfYAAAAaMpfCcoUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+XJCsMJmludmFsaWQgc2V0RGVhZGxpbmVTZWNvbmRzIGFjdGlvbiBzaXpl4GhfCcpQNUqH//9zaGs13AYAAFA1RpH//3kAUzWinP//Ne2R//95AFM1lZz//wwBAdswUDXqiv//awA8uCQFCSIJawKAUQEAtiQaDBVkZWFkbGluZSBvdXQgb2YgcmFuZ2XgawwBSdswNdq+//8j7gEAAF8KaDXCkf//J8IBAABfCsoAFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc2jKa7ckJQwgaW52YWxpZCB3aXRoZHJhd0ZlZXMgYWN0aW9uIHNpemXgaF8KygAUUzXcnP//2yhK2CQJSsoAFCgDOnRoXwrKABSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1A18oX//0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ91bRC3JAUJIjZoymttnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+XJCcMImludmFsaWQgd2l0aGRyYXdGZWVzIGFtb3VudCBsZW5ndGjgbWtoNfmb//8MAQDbMIvbIXZobmw19gQAAFA1S4///3kAVDWnmv//NfKP//95AFQ1mpr//wwBAdswUDXviP//bmw1Qcr//yIhCSQeDBl1bmtub3duIGdvdmVybmFuY2UgYWN0aW9u4EBXAAJ5eFk0A0BXAwN4yhSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnxieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4hwEHEQciJveGrOSmhpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcVHQRWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yRWp4yrUkj3lpaDU/kv//aRSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pxRXppaDX6kv//aCICQFcAAnl4WjXS/v//QFcEAltwaMoUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ8RnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+IcRByEHMib2hrzkppakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JR0EVrSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VraMq1JI94amk1CZH//2oUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KckV5JgURIgMQSmlqUdBFaSICQFcBA3kLmCQFCSIHecoAW5ckGAwTaW52YWxpZCBjb25maWcgc2l6ZeB4ELckHgwZY2hhaW5JZCAwIHJlc2VydmVkIGZvciBMMeB6DCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAJeqJCIMHWdlbmVzaXMgcm9vdCBtdXN0IGJlIG5vbi16ZXJv4Hk1aYP//xB5Ne+B//94lyQcDBdjb25maWcgY2hhaW5JZCBtaXNtYXRjaOAUiHB4EGg1/o///1xoi3mLetswiyICQFcAAXgLmCQFCSIHeMoAW5ckGAwTaW52YWxpZCBjb25maWcgc2l6ZeAQeDWLgf//ELckHgwZY2hhaW5JZCAwIHJlc2VydmVkIGZvciBMMeB4NdiC//9deIsiAkDbKErYJAlKygAUKAM6QFcAAXhK2SgkBkUJIgbKABSzJAUJIgZ4ELOqJBoMFWludmFsaWQgc2hhcmVkIGJyaWRnZeBeeNswiyICQFcAAXhK2SgkBkUJIgbKABSzJAUJIgZ4ELOqJCIMHWludmFsaWQgZ292ZXJuYW5jZSBjb250cm9sbGVy4F8HeNswiyICQFcCAXgQuCQdDBhmZWUgbXVzdCBiZSBub24tbmVnYXRpdmXgeBCXJgYQiCIIeDXgi///cBSIcWkQaMpKEC4EIg5KA/////8AAAAAMgwD/////wAAAACRUzWsjv//Xwhpi2iLIgJAVwEBFIhweBBoNZWO//9fCWiLIgJAVwICeErZKCQGRQkiBsoAFLMkBQkiBngQs6okFgwRaW52YWxpZCByZWNpcGllbnTgeRC3JBwMF2Ftb3VudCBtdXN0IGJlIHBvc2l0aXZl4Hk1Q4v//3AUiHFpEGjKShAuBCIOSgP/////AAAAADIMA/////8AAAAAkVM1D47//18KeNswi2mLaIsiAkBXAgJ5eDXHkf//E5gmJgwgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAiVnl4Nd6R//81pn3//3BoC5cmJgwgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAiIGjbMHEAIAG8AGk19JX//9soStgkCUrKACAoAzoiAkBXAQV5eDV0////cGgMIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAlyYFCSINfHtoejVqu///IgJAVwICeXg1AJH//xOYJiYMIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIlZ5eDUXkf//Nd98//9waAuXJiYMIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIiBo2zBxACABnABpNS2V///bKErYJAlKygAgKAM6IgJAVwECeDUqkP//cHloeDQFIgJAVwEDeXg1Yv///3BoDCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAJcmBQkiB2h6lyICQFcBBXl4NSj///9waAwgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACXJgUJIg18e2h6NVe6//8iAkBXAQV4NRaE//+qJgUJIjJ4NW/T//8mCng1n9P//yIIeDWCj///cHkQlyYFCCIFeWi3JgUJIgt8e3p5eDSFIgJAVgsMG25lbzQtcm9sbHVwOnNldFNoYXJlZEJyaWRnZdswZgwjbmVvNC1yb2xsdXA6c2V0R292ZXJuYW5jZUNvbnRyb2xsZXLbMGcHDBJuZW80LXJvbGx1cDpzZXRGZWXbMGcIDB5uZW80LXJvbGx1cDpzZXREZWFkbGluZVNlY29uZHPbMGcJDBhuZW80LXJvbGx1cDp3aXRoZHJhd0ZlZXPbMGcKDBduZW80LXJvbGx1cDpyZXZlcnRCYXRjaNswYQwZbmVvNC1yb2xsdXA6cmVnaXN0ZXJDaGFpbtswZAwXbmVvNC1yb2xsdXA6dXBkYXRlQ2hhaW7bMGUMGm5lbzQtcm9sbHVwOnNldENoYWluQWN0aXZl2zBjDAhORU80R1dSMtswYAwZbmVvNC1yb2xsdXA6ZmluYWxpemVCYXRjaNswYkAeOugg").AsSerializable<Neo.SmartContract.NefFile>();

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
    [DisplayName("updateChain")]
    public abstract void UpdateChain(BigInteger? chainId, byte[]? configBytes);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("withdrawFees")]
    public abstract void WithdrawFees(UInt160? recipient, BigInteger? amount);

    #endregion
}
