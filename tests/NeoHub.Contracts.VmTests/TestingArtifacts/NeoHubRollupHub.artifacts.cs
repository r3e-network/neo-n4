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

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""NeoHub.RollupHub"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""_deploy"",""parameters"":[{""name"":""data"",""type"":""Any""},{""name"":""update"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":0,""safe"":false},{""name"":""registerChain"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""configBytes"",""type"":""ByteArray""},{""name"":""genesisStateRoot"",""type"":""Hash256""}],""returntype"":""Void"",""offset"":174,""safe"":false},{""name"":""updateChain"",""parameters"":[{""name"":""configBytes"",""type"":""ByteArray""}],""returntype"":""Void"",""offset"":1275,""safe"":false},{""name"":""pauseChain"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":1432,""safe"":false},{""name"":""resumeChain"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":1562,""safe"":false},{""name"":""getChainConfig"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":1689,""safe"":true},{""name"":""isActive"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":1719,""safe"":true},{""name"":""getSecurityLevel"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":1773,""safe"":true},{""name"":""getGenesisStateRoot"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":1827,""safe"":true},{""name"":""recordBatchDA"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""daCommitment"",""type"":""Hash256""},{""name"":""firstBlock"",""type"":""Integer""},{""name"":""lastBlock"",""type"":""Integer""}],""returntype"":""Void"",""offset"":1898,""safe"":false},{""name"":""getBatchDACommitment"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":2399,""safe"":true},{""name"":""isBatchDAAvailable"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":2471,""safe"":true},{""name"":""enqueueForcedTransaction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""transactionBytes"",""type"":""ByteArray""},{""name"":""transactionHash"",""type"":""Hash256""}],""returntype"":""Integer"",""offset"":2491,""safe"":false},{""name"":""consume"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""},{""name"":""siblings"",""type"":""Array""},{""name"":""leafIndex"",""type"":""Integer""}],""returntype"":""Void"",""offset"":11890,""safe"":false},{""name"":""reportCensorship"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":13313,""safe"":false},{""name"":""getForcedInclusion"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":13718,""safe"":true},{""name"":""isConsumed"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":13685,""safe"":true},{""name"":""isCensorshipReported"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":13749,""safe"":true},{""name"":""getFee"",""parameters"":[],""returntype"":""Integer"",""offset"":11844,""safe"":true},{""name"":""setFee"",""parameters"":[{""name"":""fee"",""type"":""Integer""}],""returntype"":""Void"",""offset"":13766,""safe"":false},{""name"":""getDeadlineSeconds"",""parameters"":[],""returntype"":""Integer"",""offset"":10443,""safe"":true},{""name"":""setDeadlineSeconds"",""parameters"":[{""name"":""seconds"",""type"":""Integer""}],""returntype"":""Void"",""offset"":13842,""safe"":false},{""name"":""getNextForcedNonce"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":14219,""safe"":true},{""name"":""getPendingForcedCount"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":14229,""safe"":true},{""name"":""submitAndFinalizeBatch"",""parameters"":[{""name"":""commitmentBytes"",""type"":""ByteArray""},{""name"":""l1MessageHash"",""type"":""ByteArray""},{""name"":""blockContextHash"",""type"":""ByteArray""},{""name"":""forcedInclusionCount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":14304,""safe"":false},{""name"":""submitAndFinalizeBatchV2"",""parameters"":[{""name"":""commitmentBytes"",""type"":""ByteArray""},{""name"":""l1MessageHash"",""type"":""ByteArray""},{""name"":""blockContextHash"",""type"":""ByteArray""},{""name"":""forcedInclusionCount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":19038,""safe"":false},{""name"":""submitBatch"",""parameters"":[{""name"":""commitmentBytes"",""type"":""ByteArray""},{""name"":""l1MessageHash"",""type"":""ByteArray""},{""name"":""blockContextHash"",""type"":""ByteArray""},{""name"":""forcedInclusionCount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":19052,""safe"":false},{""name"":""submitBatchV2"",""parameters"":[{""name"":""commitmentBytes"",""type"":""ByteArray""},{""name"":""l1MessageHash"",""type"":""ByteArray""},{""name"":""blockContextHash"",""type"":""ByteArray""},{""name"":""forcedInclusionCount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":19233,""safe"":false},{""name"":""isProofTypeCompatible"",""parameters"":[{""name"":""securityLevel"",""type"":""Integer""},{""name"":""proofType"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":15909,""safe"":true},{""name"":""finalizeBatch"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Void"",""offset"":19244,""safe"":false},{""name"":""revertBatch"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Void"",""offset"":19518,""safe"":false},{""name"":""revertBatchViaProposal"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":20581,""safe"":false},{""name"":""executeGovernanceProposal"",""parameters"":[{""name"":""action"",""type"":""ByteArray""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":21124,""safe"":false},{""name"":""updateChainViaProposal"",""parameters"":[{""name"":""configBytes"",""type"":""ByteArray""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":23098,""safe"":false},{""name"":""setChainActiveViaProposal"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""active"",""type"":""Boolean""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":23438,""safe"":false},{""name"":""buildRevertBatchAction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":20826,""safe"":true},{""name"":""buildUpdateChainAction"",""parameters"":[{""name"":""configBytes"",""type"":""ByteArray""}],""returntype"":""ByteArray"",""offset"":22796,""safe"":true},{""name"":""buildSetChainActiveAction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""active"",""type"":""Boolean""}],""returntype"":""ByteArray"",""offset"":22493,""safe"":true},{""name"":""lockGovernance"",""parameters"":[],""returntype"":""Void"",""offset"":23755,""safe"":false},{""name"":""isGovernanceLocked"",""parameters"":[],""returntype"":""Boolean"",""offset"":19614,""safe"":true},{""name"":""publishGatewayGlobalRoot"",""parameters"":[{""name"":""batchEpoch"",""type"":""Integer""},{""name"":""constituentReferences"",""type"":""ByteArray""},{""name"":""globalRoot"",""type"":""Hash256""},{""name"":""constituentCommitmentsRoot"",""type"":""Hash256""},{""name"":""constituentCount"",""type"":""Integer""},{""name"":""aggregationBackendId"",""type"":""Integer""},{""name"":""proofSystem"",""type"":""Integer""},{""name"":""verificationKeyId"",""type"":""Hash256""},{""name"":""replayDomain"",""type"":""Hash256""},{""name"":""aggregatedProof"",""type"":""ByteArray""}],""returntype"":""Boolean"",""offset"":24049,""safe"":false},{""name"":""getGatewayFinalizedThrough"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":20241,""safe"":true},{""name"":""getGlobalRoot"",""parameters"":[{""name"":""batchEpoch"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":27942,""safe"":true},{""name"":""getGlobalRootProofInputHash"",""parameters"":[{""name"":""batchEpoch"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":28010,""safe"":true},{""name"":""getSharedBridge"",""parameters"":[],""returntype"":""Hash160"",""offset"":23991,""safe"":true},{""name"":""setSharedBridge"",""parameters"":[{""name"":""sharedBridge"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":28078,""safe"":false},{""name"":""buildGlobalRootProofInputHash"",""parameters"":[{""name"":""batchEpoch"",""type"":""Integer""},{""name"":""globalRoot"",""type"":""Hash256""},{""name"":""constituentCommitmentsRoot"",""type"":""Hash256""},{""name"":""constituentCount"",""type"":""Integer""},{""name"":""aggregationBackendId"",""type"":""Integer""},{""name"":""proofSystem"",""type"":""Integer""},{""name"":""verificationKeyId"",""type"":""Hash256""},{""name"":""replayDomain"",""type"":""Hash256""}],""returntype"":""Hash256"",""offset"":27475,""safe"":true},{""name"":""getCanonicalStateRoot"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":15557,""safe"":true},{""name"":""getLatestFinalizedBatchNumber"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":15488,""safe"":true},{""name"":""getBatchStatus"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":12698,""safe"":true},{""name"":""getBatchCommitment"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":28209,""safe"":true},{""name"":""getOwner"",""parameters"":[],""returntype"":""Hash160"",""offset"":631,""safe"":true},{""name"":""setOwner"",""parameters"":[{""name"":""newOwner"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":28240,""safe"":false},{""name"":""getVerifierRegistry"",""parameters"":[],""returntype"":""Hash160"",""offset"":18631,""safe"":true},{""name"":""computeForcedQueueBinding"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""startNonce"",""type"":""Integer""},{""name"":""count"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":16924,""safe"":true},{""name"":""setGovernanceController"",""parameters"":[{""name"":""controller"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":28353,""safe"":false},{""name"":""getGovernanceController"",""parameters"":[],""returntype"":""Hash160"",""offset"":3233,""safe"":true},{""name"":""verifyWithdrawalLeaf"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""leafHash"",""type"":""Hash256""}],""returntype"":""Boolean"",""offset"":28627,""safe"":true},{""name"":""verifyWithdrawalLeafAt"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""leafHash"",""type"":""Hash256""}],""returntype"":""Boolean"",""offset"":28645,""safe"":true},{""name"":""verifyWithdrawalLeafWithProof"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""leafHash"",""type"":""Hash256""},{""name"":""siblings"",""type"":""Array""},{""name"":""leafIndex"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":28703,""safe"":true},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":29392,""safe"":false}],""events"":[{""name"":""ChainRegistered"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""ByteArray""}]},{""name"":""ChainStatusChanged"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Boolean""}]},{""name"":""GenesisRootRegistered"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash256""}]},{""name"":""BatchSubmitted"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash256""}]},{""name"":""BatchFinalized"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash256""}]},{""name"":""ForcedTransactionEnqueued"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash160""},{""name"":""arg4"",""type"":""Hash256""}]},{""name"":""ForcedTxConsumed"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""}]},{""name"":""CensorshipReported"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""}]},{""name"":""ForcedTransactionsConsumed"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Integer""}]},{""name"":""GlobalRootPublished"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash256""}]},{""name"":""GlobalRootProofAccepted"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash256""},{""name"":""arg3"",""type"":""Hash256""}]},{""name"":""BatchReverted"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""}]},{""name"":""GovernanceLocked"",""parameters"":[]}]},""permissions"":[{""contract"":""*"",""methods"":""*""}],""trusts"":[],""extra"":{""Author"":""R3E Network"",""Description"":""Consolidated L1 Rollup Hub for Neo Elastic Network."",""Version"":""0.1.0"",""Sourcecode"":""https://github.com/r3e-network/neo-n4/tree/master/contracts/NeoHub.RollupHub"",""nef"":{""optimization"":""Basic""}}}");

    /// <summary>
    /// Optimization: "Basic"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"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IgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcEVoeDXmCAAAcWgYnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcEVoeDWqCAAAcmgYnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcEUUaHg1kgcAAGgUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcEVpELgkBQkiBWoQuCQFCSJZaQP/////////f2qfSgMAAAAAAAAAgC4EIg5KA/////////9/MjIE//////////8AAAAAAAAAAJFKA/////////9/MhQEAAAAAAAAAAABAAAAAAAAAJ+2JB0MGGludmFsaWQgdHJhbnNhY3Rpb24gZmVlc+AgaHg1AgkAAHNrA/////8AAAAAkUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ90awAgqUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcEVsELckIgwddHJhbnNhY3Rpb24gcmVxdWlyZXMgYSBzaWduZXLgbMQhdRB2I7gAAAAQdwciZgAUaG1vB854NVYLAACqJCEMHGR1cGxpY2F0ZSB0cmFuc2FjdGlvbiBzaWduZXLgbwdKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ93B0VvB261JJhoSm1uUdBFaHg1oAsAAEpwRW5KnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ92RW5stSVK////IGyfSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2h4NW8HAABKc0VrA/////8AAAAAkUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ92awAgqUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcEUQdwcQdwgjuQAAAG8HaHg1YhMAAHcJbwkD/////wAAAACRSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0p3B0VvCQAgqUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcEVvCEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3cIRW8IbrUlSP///wL//wAAaHg1KQYAAEpzRWsD/////wAAAACRSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3cIawAgqUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcEVvCBC3JCAMG3RyYW5zYWN0aW9uIHNjcmlwdCBpcyBlbXB0eeBvCGh4NVkDAABobwieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pwRWh3CSBoeDVJBQAASnNFawP/////AAAAAJFKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdwprACCpSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pwRW8KbJckJwwidHJhbnNhY3Rpb24gd2l0bmVzcyBjb3VudCBtaXNtYXRjaOAQdwsjsAEAAAEABGh4NZkEAABKc0VrA/////8AAAAAkUoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ93DGsAIKlKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnBFbwxoeDXtAQAAaG8MnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcEUBAARoeDXeAwAASnNFawP/////AAAAAJFKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdw1rACCpSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pwRW8NaHg1MgEAAGhvDZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnBFbwtKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ93C0VvC28KtSVQ/v//aHjKlyQfDBp0cmFpbGluZyB0cmFuc2FjdGlvbiBieXRlc+BvCYh3CxB3DCJDeG8MzkpvC28MUdBFbwxKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ93DEVvDG8JtSS6bwvbKDcAAErYJAlKygAgKAM6IgJAVwACeRC4JAUJIgZ5eMq1JBoMFXRydW5jYXRlZCB0cmFuc2FjdGlvbuB4ec4iAkBXAAN6ELgkJgwhbmVnYXRpdmUgdHJhbnNhY3Rpb24gZmllbGQgbGVuZ3Ro4HkQuCQgDBtuZWdhdGl2ZSB0cmFuc2FjdGlvbiBvZmZzZXTgeXjKtiQlDCB0cmFuc2FjdGlvbiBvZmZzZXQgZXhjZWVkcyBpbnB1dOB6eMp5n0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+2JC4MKXRyYW5zYWN0aW9uIGZpZWxkIGV4Y2VlZHMgcmVtYWluaW5nIGJ5dGVz4EBXAgIYeXg1H////xBwEHEjOgEAAGh5aZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfeDWv/v//aRigSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn6hKAwAAAAAAAACALgQiDkoD/////////38yMgT//////////wAAAAAAAAAAkUoD/////////38yFAQAAAAAAAAAAAEAAAAAAAAAn5JKAwAAAAAAAACALgQiDkoD/////////38yMgT//////////wAAAAAAAAAAkUoD/////////38yFAQAAAAAAAAAAAEAAAAAAAAAn0pwRWlKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRWkYtSXI/v//aCICQFcEA3h5SpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfgVA1av3//3BocWgB/AC3J/sBAABoAf0AlyYFEiINaAH+AJcmBRQiAxhyanl4NW79//8QSnFFEHMj/gAAAGl5a55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfeDX8/P//axigSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn6hKEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkZJKEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkUpxRWtKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zRWtqtSUE////eWqeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qBRWgB/QCXJi5pAf0AuCQlDCBub24tY2Fub25pY2FsIHRyYW5zYWN0aW9uIHZhcmludOAiZ2gB/gCXJjBpAv//AAC3JCUMIG5vbi1jYW5vbmljYWwgdHJhbnNhY3Rpb24gdmFyaW504CIyaQP/////AAAAALckJQwgbm9uLWNhbm9uaWNhbCB0cmFuc2FjdGlvbiB2YXJpbnTgaXpKEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkbYkKQwkdHJhbnNhY3Rpb24gY29sbGVjdGlvbiBleGNlZWRzIGxpbWl04HkAIKhKAwAAAAAAAACALgQiDkoD/////////38yMgT//////////wAAAAAAAAAAkUoD/////////38yFAQAAAAAAAAAAAEAAAAAAAAAn2lKEC4EIg5KA/////8AAAAAMgwD/////wAAAACRkiICQFcBBBBwI6QAAAB4eWieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn854emieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn86YJgUJIkBoSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcEVoe7UlXv///wgiAkBXBAIAFHl4NQ76//95ABSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qBRXh5SpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfgVA1cfn//3BoHpEQlyQFCSITaAGAAJEQlyYFCCIHaAGAAJckJwwiaW52YWxpZCB0cmFuc2FjdGlvbiB3aXRuZXNzIHNjb3Blc+BoIJEQmCcbAQAAIHl4NXv7//9xaQP/////AAAAAJFKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcmkAIKlKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSoFFagAUoEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ95eDWi+P//eWoAFKBKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KgUVoACCREJgnxQEAACB5eDVa+v//cWkD/////wAAAACRSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JpACCpSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qBRWoAIaBKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfeXg1gff//xBzI6AAAAB5awAhoEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+eSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3g11AEAAGtKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zRWtqtSVi////eWoAIaBKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KgUVoAECREJgnJQEAACB5eDWP+P//cWkD/////wAAAACRSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JpACCpSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qBRRBzI54AAAB4eUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4FQNYD1//8RtiQgDBtpbnZhbGlkIHdpdG5lc3MgcnVsZSBhY3Rpb27gE3l4NSIBAABKgUVrSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VrarUlZP///3kiAkBXAAJ4ec4SlyYFCCIHeHnOE5ckHAwXaW52YWxpZCBzZWNwMjU2cjEgcG9pbnTgACF5eDQq2yhK2CQJSsoAISgDOkHPmYcCRUBBz5mHAkDbKErYJAlKygAhKAM6QFcCA3qIcBBxIm54eWmeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn85KaGlR0EVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVperUkkWgiAkBXBAN6ELckJwwid2l0bmVzcyBjb25kaXRpb24gbmVzdGluZyB0b28gZGVlcOB4eUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4FQNdPz//9waBCXJml4eUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4FQNZTz//8RtiQmDCFpbnZhbGlkIGJvb2xlYW4gd2l0bmVzcyBjb25kaXRpb27geSM9AgAAaBGXJj96EZ9KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfeXg19f7//yP7AQAAaBKXJgUIIgVoE5cnIgEAACB5eDVr9f//cWkD/////wAAAACRSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JpACCpSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qBRWoQtyQlDCBlbXB0eSB3aXRuZXNzIGNvbmRpdGlvbiBjaGlsZHJlbuAQcyJwehGfSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3l4NQT+//9KgUVrSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VrarUkj3kjzgAAAGgAGJcmBQgiBmgAKJcmPwAUeXg1DvL//3kAFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfIn9oABmXJgUIIgZoACmXJkYAIXl4NcLx//95eDV9/P//eQAhnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ8iLGgAIJckIwwedW5rbm93biB3aXRuZXNzIGNvbmRpdGlvbiB0eXBl4HkiAkBXBgN4eUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4FQNfHw//9wEHFoEZcmCxFKcUUjKgMAAGgAEZcnJQIAABJKcUUYeXg1+vD//3kYnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KgUV4eUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4FQNV7w//9yahCXJgUIIgVqIJcmBQgiBmoAEpcmBQgiBmoAFJcmBQgiBmoAFpcmBQgiBmoAGJcmBQgiBmoAGpcmBQgiBmoAHJcmBQgiBmoAH5cmBQgiB2oB/wCXJCEMHGludmFsaWQgb3JhY2xlIHJlc3BvbnNlIGNvZGXgeXMC//8AAHl4NTny//90bAP/////AAAAAJFKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdWwAIKlKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSoFFbXl4NZHv//95bZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSoFFahCXJgUIIjV5axGeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn5ckNwwybm9uLXN1Y2Nlc3Mgb3JhY2xlIHJlc3BvbnNlIG11c3QgaGF2ZSBlbXB0eSByZXN1bHTgIwEBAABoACCXJkcUSnFFFHl4NdTu//95FJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSoFFI7YAAABoACGXJkIAIHl4NYzu//95ACCeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qBRSJtaAAilyZEGEpxRRF5eDVD7v//eRGeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qBRSIlCSQiDB11bmtub3duIHRyYW5zYWN0aW9uIGF0dHJpYnV0ZeBpEJcmBQgiB3ppkRCXJDMMLmR1cGxpY2F0ZSBub24tcmVwZWF0YWJsZSB0cmFuc2FjdGlvbiBhdHRyaWJ1dGXgemmSSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0qCRXkAIKhKAwAAAAAAAACALgQiDkoD/////////38yMgT//////////wAAAAAAAAAAkUoD/////////38yFAQAAAAAAAAAAAEAAAAAAAAAn3pKEC4EIg5KA/////8AAAAAMgwD/////wAAAACRkiICQDcAAEDbKEBBLVEIMEBBt8OIA0BXAQAMAUnbMDXb2f//cGgLlyYHASAcIhxoStgmBkUQIgTbIUoQAwAAAAABAAAAuyQDOiICQErYJgZFECIE2yFAVwEBeDQ1NZ3Z//9waAuXJgUQIiRoStgmBkUQIgTbIUoQBAAAAAAAAAAAAQAAAAAAAAC7JAM6IgJAVwABeABBNQvb//9AVwACeXgAQjXF3v//QFcGBAA4esqeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnxSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3BoiHEQcnjbMHMQdCJua2zOSmlqbJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFbEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3RFbAAUtSSQagAUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KckV52zB0EHUibmxtzkppam2eSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRW1KnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ91RW0AILUkkGoAIJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnJFespKEC4EIghKAf8AMgYB/wCRSmlqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfclHQRXrKGKlKEC4EIghKAf8AMgYB/wCRSmlqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfclHQRXrKIKlKEC4EIghKAf8AMgYB/wCRSmlqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfclHQRXrKABipShAuBCIISgH/ADIGAf8AkUppakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JR0EUQdSJuem3OSmlqbZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFbUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3VFbXrKtSSQanrKnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KckV7ShAuBCIISgH/ADIGAf8AkUppakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JR0EV7GKlKEC4EIghKAf8AMgYB/wCRSmlqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfclHQRXsgqUoQLgQiCEoB/wAyBgH/AJFKaWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yUdBFewAYqUoQLgQiCEoB/wAyBgH/AJFKaWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yUdBFaSICQNswQNswQFcAAnl4QZv2Z85B5j8YhEBB5j8YhEBXAQAMAUjbMDVi1P//cGgLlyYFECINaErYJgZFECIE2yEiAkA3AQBAQdv+qHRAVwoFeBC3JCEMHGNoYWluSWQgMCBpcyByZXNlcnZlZCBmb3IgTDHgeng1dgIAAJckIwweZm9yY2VkIHRyYW5zYWN0aW9uIHF1ZXVlIG9yZGVy4HsLmCQWDBFzaWJsaW5ncyByZXF1aXJlZOB7cGjKAEC2JBMMDnByb29mIHRvbyBkZWVw4Hp4NVf6//81sNP//3FpC5gkFAwPZW50cnkgbm90IGZvdW5k4GnbMHJqygA8uCQUDA9lbnRyeSBtYWxmb3JtZWTgABRqNRsCAABzeng1PQIAAHRsNWTT//8LlyQVDBBhbHJlYWR5IGNvbnN1bWVk4AwBAdswbDV51f//eXg1GgIAADU20///dW0LmCQUDA9iYXRjaCBub3QgZm91bmTgeXg1AwIAABOXJBgME2JhdGNoIG5vdCBmaW5hbGl6ZWTgACAAXG3bMDUb8f//2yhK2CQJSsoAICgDOnZuDCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAJeqJB4MGWJhdGNoIGhhcyBubyB0cmFuc2FjdGlvbnPgfGhuazWtAQAAJCUMIGludmFsaWQgZm9yY2VkLXRyYW5zYWN0aW9uIHByb29m4Hg1CAEAAHoRnkoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRUDW3/f//eXg1dgMAAHcHbwc1J9L//3cIEHcJbwgLmCYpbwhK2CYGRRAiBNshShAEAAAAAAAAAAABAAAAAAAAALskAzpKdwlFbwkRnkoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRbwc1Pv3//3p4EsAMEEZvcmNlZFR4Q29uc3VtZWRBlQFvYUBXAQF4NDU1l9H//3BoC5cmBRAiJGhK2CYGRRAiBNshShAEAAAAAAAAAAABAAAAAAAAALskAzoiAkBXAAF4AEA1BdP//0BXAAIAIHl4NXvv///bKErYJAlKygAgKAM6IgJA2yhK2CQJSsoAICgDOkBXAAJ5eABGNZXW//9AVwACeXgAIzWI1v//QFcBAnl4NBY1DdH//3BoC5cmBRAiBWgQziICQFcAAnl4ACI1YNb//0DOQFcGBHjbMHB7cRByIwECAAB6as5za8oAIJckHQwYc2libGluZyBtdXN0IGJlIDMyIGJ5dGVz4ABAiHRpEZEQlyfHAAAAEHUiPmhtzkpsbVHQRW1KnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ91RW0AILUkwBB1Im9rbc5KbAAgbZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFbUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3VFbQAgtSSPI8IAAAAQdSI+a23OSmxtUdBFbUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3VFbQAgtSTAEHUib2htzkpsACBtnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVtSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdUVtACC1JI9s2yg3AAB1bTcAANswSnBFaRGpSnFFakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JFanrKtSUA/v//aRCYJgUJIhR5aNsoStgkCUrKACAoAzqXIgJAVwACeXgARTUh1P//QFcHAnl4NW8BAACqJBUMEGFscmVhZHkgY29uc3VtZWTgeXg1ZgEAAHBoNYTO//8LlyQgDBtjZW5zb3JzaGlwIGFscmVhZHkgcmVwb3J0ZWTgeXg1/fT//zVWzv//cWkLmCQUDA9lbnRyeSBub3QgZm91bmTgadswcmrKADy4JBQMD2VudHJ5IG1hbGZvcm1lZOBqasoUn0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9QNRTO//9zQbfDiAMB6AOhShAuBCIOSgP/////AAAAADIMA/////8AAAAAkXRsa7UmBQkifAwBAdswaDXlz///eXgSwAwSQ2Vuc29yc2hpcFJlcG9ydGVkQZUBb2E1f9f//3VtStkoJAZFCSIGygAUsyQFCSIGbRCzqiYyNTbN//9B+CfsjCYFCCIIbUH4J+yMdm4mGXgRwB8MCnBhdXNlQ2hhaW5tQWJ9W1JFCCICQFcAAnl4NQb8//81L83//wuYIgJAVwACeXgARzWM0v//QFcBAnl4NbXz//81Ds3//3BoC5cmBhCIIgVo2zAiAkBXAAJ5eDTPNfLM//8LmCICQFcAATWuzP//Qfgn7IwkEwwObm90IGF1dGhvcml6ZWTgeBC4JB0MGGZlZSBtdXN0IGJlIG5vbi1uZWdhdGl2ZeB4DAFI2zA1Ivj//0BXAAE1Ysz//0H4J+yMJBMMDm5vdCBhdXRob3JpemVk4HgAPLgkBQkiCXgCgFEBALYkGgwVZGVhZGxpbmUgb3V0IG9mIHJhbmdl4HgMAUnbMDXM9///QFcEAnkQlyYHIxoBAAB4NZv6//9weDWO8v//cWh5nkoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRabYkJwwiZm9yY2VkIHRyYW5zYWN0aW9uIHF1ZXVlIHVuZGVyZmxvd+BoeZ5KEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkXJ4NT76//9qUDUb9///aHMiRWt4NWL6//8MAQHbMFA1vM3//2tKnEoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRc0VrarUkunloeBPADBpGb3JjZWRUcmFuc2FjdGlvbnNDb25zdW1lZEGVAW9hQFcAAXg1gvn//0BXAgF4NXj5//9weDVr8f//cWlouCYzaWifShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJEiAxAiAkBXAAR7EJckSAxDVjEgY2Fubm90IGNvbnN1bWUgZm9yY2VkIHRyYW5zYWN0aW9uczsgdXNlIHN1Ym1pdEFuZEZpbmFsaXplQmF0Y2hWMuAJEHp5eDQDQFcCBRB4NZ/K//9wFHg0NHF8e3gBPAHOaWh6eXg1MgEAAGhpACAAPHg1euj//9soStgkCUrKACAoAzpTNZAQAABAVwICEHAQcSP6AAAAaHh5aZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfzhhpoEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+oShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJGSShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJFKcEVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVpGLUlCP///2giAkBXDQh4ygFBAbgkIAwbY29tbWl0bWVudCBoZWFkZXIgdG9vIHNob3J04HkLmCQFCSIHecoAIJckIwwebDFNZXNzYWdlSGFzaCBtdXN0IGJlIDMyIGJ5dGVz4HoLmCQFCSIHesoAIJckJgwhYmxvY2tDb250ZXh0SGFzaCBtdXN0IGJlIDMyIGJ5dGVz4HlwenF7NaLM//8kEwwOY2hhaW4gaW5hY3RpdmXgezUX0v//fRKYJDgMM29wdGltaXN0aWMgYmF0Y2hlcyByZXF1aXJlIGEgd2lyZWQgY2hhbGxlbmdlIHdpbmRvd+B7NRECAAByfGoRnkoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRlyQaDBViYXRjaCBvdXQgb2Ygc2VxdWVuY2XgACAAHHg1E+b//9soStgkCUrKACAoAzpzezXsAQAAdGtslyQcDBdwcmUtc3RhdGUgcm9vdCBtaXNtYXRjaOB7NU7J//81qsf//9swdW0AVM52bQBVzncHbwduNRQCAAB9bjUEAwAAJEMMPnByb29mIHR5cGUgaW5jb21wYXRpYmxlIHdpdGggY2hhaW4ncyBhZHZlcnRpc2VkIHNlY3VyaXR5IGxldmVs4AAgAfwAeDVp5f//2yhK2CQJSsoAICgDOncIbwh8ezUJzP//e38HfmloeDXfAgAAdwkAIAEcAXg1OOX//9soStgkCUrKACAoAzp3Cm8JbwqXJB8MGnB1YmxpYyBpbnB1dCBoYXNoIG1pc21hdGNo4DXvDAAAdwtvCwwUAAAAAAAAAAAAAAAAAAAAAAAAAACYJCUMIHZlcmlmaWVyIHJlZ2lzdHJ5IG5vdCBjb25maWd1cmVk4HgRwB8MC3ZlcmlmeVByb29mbwtBYn1bUncMbwwkHgwZcHJvb2YgdmVyaWZpY2F0aW9uIGZhaWxlZOB8ezU09f//eFA1hcj//357NQH6//9+ELcmEHx7NYH3//9+UDW08f//QFcBAXg0NTUoxv//cGgLlyYFECIkaErYJgZFECIE2yFKEAQAAAAAAAAAAAEAAAAAAAAAuyQDOiICQFcAAXgAITWWx///QFcCAXg0WTXjxf//cGgLmCYQaErYJAlKygAgKAM6Ij94NfTH//81xMX//3FpC5gkIAwbZ2VuZXNpcyByb290IG5vdCByZWdpc3RlcmVk4GlK2CQJSsoAICgDOiICQFcAAXgAIDUtx///QFcAAngUtiRQDEtzZWN1cml0eUxldmVsIG11c3QgYmUgMC4uNCAoU2lkZWNoYWluL1NldHRsZWQvT3B0aW1pc3RpYy9WYWxpZGl0eS9WYWxpZGl1bSngeRO2JDAMK2RhTW9kZSBtdXN0IGJlIDAuLjMgKEwxL05lb0ZTL0V4dGVybmFsL0RBQyngeBOXJjB5EJckKwwmVmFsaWRpdHkgc2VjdXJpdHkgbGV2ZWwgcmVxdWlyZXMgTDEgREHgeBSXJjd5EJgkMgwtVmFsaWRpdW0gc2VjdXJpdHkgbGV2ZWwgcmVxdWlyZXMgb2ZmLWNoYWluIERB4EBXAAJ4EJcmBQgiBXgRlyYXeRGXJgUIIgV5EpcmBQgiBXkTlyIpeBKXJg95EpcmBQgiBXkTlyIXeBOXJgUIIgV4FJcmB3kTlyIFCSICQFcEBnwmBwGAASIFAWABiHAQcSI+eGnOSmhpUdBFaUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FFaQH8ALUkvxBxInB5ac5KaAH8AGmeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRWlKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRWkAILUkjhBxI6UAAAB4AfwAaZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfzkpoARwBaZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFaUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FFaQAgtSVc////EHEicHppzkpoATwBaZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFaUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FFaQAgtSSOewFcAWg1twAAAHwnmAAAAH17EJcmBRAiCH01jvD//3tTNZIBAABxadswchBzInBqa85KaAFgAWueSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRWtKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zRWsAILUkjmjbKDcAAHFpNwAAStgkCUrKACAoAzoiAkBXAAN6ShAuBCIISgH/ADIGAf8AkUp4eVHQRXoYqUoQLgQiCEoB/wAyBgH/AJFKeHkRnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EV6IKlKEC4EIghKAf8AMgYB/wCRSnh5Ep5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFegAYqUoQLgQiCEoB/wAyBgH/AJFKeHkTnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVAVwoDegEAAbYkIQwcdG9vIG1hbnkgZm9yY2VkIHRyYW5zYWN0aW9uc+B6EJgmBQgiBXkQlyQrDCZlbXB0eSBxdWV1ZSBiaW5kaW5nIG11c3Qgc3RhcnQgYXQgemVyb+B4NY/m//9weWi2JAUJIjN6aHmfShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJG2JCcMImZvcmNlZCB0cmFuc2FjdGlvbiBxdWV1ZSB1bmRlcmZsb3fgACcAKHpKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfoEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+eSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4hxAG5KaRBR0EUAZUppEVHQRQBvSmkSUdBFAC1KaRNR0EUAbkppFFHQRQA0SmkVUdBFAC9KaRZR0EUAZkppF1HQRQBvSmkYUdBFAHJKaRlR0EUAY0ppGlHQRQBlSmkbUdBFAGRKaRxR0EUALUppHVHQRQBxSmkeUdBFAHVKaR9R0EUAZUppIFHQRQB1SmkAEVHQRQBlSmkAElHQRQAvSmkAE1HQRQB2SmkAFFHQRQAxSmkAFVHQRRBKaQAWUdBFeAAXaTXv/P//eQAbaTVpAgAAegAjaTXd/P//ACdyEHMjNQIAAHlrnkoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRdGx4Ncfk//81IL7//3VtC5gkIQwcZm9yY2VkIHF1ZXVlIGVudHJ5IG5vdCBmb3VuZOBt2zB2bsoAPLgkFAwPZW50cnkgbWFsZm9ybWVk4AA0bjUCvv//dwdvBwIAkAEAtiQFCSJmbsoAPG8HSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACflyQaDBVlbnRyeSBsZW5ndGggbWlzbWF0Y2jgbGppNTsBAAAAFG414ev//9swdwgQdwkjpgAAAG8IbwnOSmlqGJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfbwmeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRW8JSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdwlFbwkAILUlWv///2oAKJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnJFa0qcShAuBCIOSgP/////AAAAADIMA/////8AAAAAkXNFa3q1Jc39//9p2yg3AABzazcAAErYJAlKygAgKAM6IgJAVwADekoQLgQiCEoB/wAyBgH/AJFKeHlR0EV6GKlKEC4EIghKAf8AMgYB/wCRSnh5EZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFeiCpShAuBCIISgH/ADIGAf8AkUp4eRKeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRXoAGKlKEC4EIghKAf8AMgYB/wCRSnh5E55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFegAgqUoQLgQiCEoB/wAyBgH/AJFKeHkUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EV6ACipShAuBCIISgH/ADIGAf8AkUp4eRWeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRXoAMKlKEC4EIghKAf8AMgYB/wCRSnh5Fp5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFegA4qUoQLgQiCEoB/wAyBgH/AJFKeHkXnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVAVwEADAEC2zA137n//3BoC5cmGgwUAAAAAAAAAAAAAAAAAAAAAAAAAAAiDmhK2CQJSsoAFCgDOiICQFcBA3l4Na/o//8MAQPbMFA11Lv//3g1ovP//3lQNRDl//94Nf7z//96UDVnt///eXg1W+j//zV3uf//cGgLmCQXDBJtaXNzaW5nIGNvbW1pdG1lbnTgaNsweXg0HXp5eBPADA5CYXRjaEZpbmFsaXplZEGVAW9hQFcEA3rbKDcAAHBoNwAA2zBxAECIchBzI60AAABpa85KamtR0EV6AdwAa55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfzkpqACBrnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVrSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VrACC1JVT///95eDQKalA1mbr//0BXAAJ5eBk1xL3//0BXAAQIe3p5eDXQ7f//QFcABHsQlyQ9DDhWMSBjYW5ub3QgY29uc3VtZSBmb3JjZWQgdHJhbnNhY3Rpb25zOyB1c2Ugc3VibWl0QmF0Y2hWMuAJEHp5eDQDQFcEBRB4NR64//9wFHg1s+3//3F4ATwBznJ8e2ppaHp5eDWs7v//aWg11ub//3MMAQHbMGs1+rn//wAgADx4NePV///bKErYJAlKygAgKAM6aWgTwAwOQmF0Y2hTdWJtaXR0ZWRBlQFvYUBXAAQIe3p5eDSOQFcFAjVIt///Qfgn7IwkEwwObm90IGF1dGhvcml6ZWTgeDVqu///JBMMDmNoYWluIGluYWN0aXZl4Hg138D//3g1FPH//3B5aBGeShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJGXJB8MGm11c3QgZmluYWxpemUgc2VxdWVudGlhbGx54Hl4NfHl//9xaTXjtv//cmoLmCQFCSIHahDOEZckFgwRYmF0Y2ggbm90IHBlbmRpbmfgeXg1l+X//zWztv//c2sLmCQXDBJtaXNzaW5nIGNvbW1pdG1lbnTgACAAPGvbMDW21P//2yhK2CQJSsoAICgDOnRseXg1yfz//0BXAAI0XSYhNVzA//9B+CfsjCQTDA5ub3QgYXV0aG9yaXplZOAiHzUTtv//Qfgn7IwkEwwObm90IGF1dGhvcml6ZWTgeXg0Knl4EsAMDUJhdGNoUmV2ZXJ0ZWRBlQFvYUAMAUTbMDULtv//C5giAkBXBQJ5eDUD5f//cGg19bX//3FpC5gkFAwPYmF0Y2ggbm90IGZvdW5k4Hg1qe///3J5apcndgEAAGkQzhOXJBgME2JhdGNoIG5vdCBmaW5hbGl6ZWTgeRGeShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJF4NVvk//81d7X//wuXJCUMIHJldmVydCBuZXdlciBwZW5kaW5nIGJhdGNoIGZpcnN04Hl4NawBAAC3JCcMImJhdGNoIGFscmVhZHkgcHVibGlzaGVkIGJ5IGdhdGV3YXngeXg1+eP//zUVtf//c2sLmCQXDBJtaXNzaW5nIGNvbW1pdG1lbnTgACAAHGvbMDUY0///2yhK2CQJSsoAICgDOnQMAQTbMGg1DLf//3l4Na3j//81cAEAAHl4NWb8//81ZAEAAHl4NRq6//81WAEAAHl4NWYBAAB4NRjv//9sUDWBsv//eDWi7v//eRGfShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJFQNeLf//8jvwAAAHlqEZ5KEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkZcmSWkQzhGXJBYMEWJhdGNoIG5vdCBwZW5kaW5n4AwBBNswaDU7tv//eXg13OL//zWfAAAAeXg1Vbn//zWTAAAAeXg1oQAAACJCCSQ/DDpvbmx5IHRoZSBwZW5kaW5nIG9yIGxhdGVzdCBmaW5hbGl6ZWQgYmF0Y2ggY2FuIGJlIHJldmVydGVk4EBXAQF4NDU1l7P//3BoC5cmBRAiJGhK2CYGRRAiBNshShAEAAAAAAAAAAABAAAAAAAAALskAzoiAkBXAAF4GjUGtf//QFcAAXhBm/ZnzkEvWMXtQEEvWMXtQFcGAnl4NYXk//9waDU4s///cWg02GkLlyYHI+AAAABpStgmBkUQIgTbIUoQBAAAAAAAAAAAAQAAAAAAAAC7JAM6cmoQlyYHI7MAAAB4NVrh//9za2q4JCEMHGZvcmNlZCBoZWFkIHJld2luZCB1bmRlcmZsb3fga2qfShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJF0bHUiP214NWnh//81Of///21KnEoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRdUVta7UkwHg18uD//2xQNc/d//9AVwQDNTb8//8kGgwVZ292ZXJuYW5jZSBub3QgbG9ja2Vk4DUavP//cGhB+CfsjCQTDA5ub3QgYXV0aG9yaXplZOB6EcAVDBdpc0FwcHJvdmVkQW5kVGltZWxvY2tlZGhBYn1bUnFpJCcMInByb3Bvc2FsIG5vdCBhcHByb3ZlZCArIHRpbWVsb2NrZWTgeXg0ZnJqehLAFQwWbWF0Y2hlc1Byb3Bvc2FsUGF5bG9hZGhBYn1bUnNrJB4MGXByb3Bvc2FsIHBheWxvYWQgbWlzbWF0Y2jgeXg1cfv//3l4EsAMDUJhdGNoUmV2ZXJ0ZWRBlQFvYUBXBAJYcGjKFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfGJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfiHEQchBzIm9oa85KaWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yUdBFa0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NFa2jKtSSPeGppNebu//9qFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnJFeWppNS30//9pIgJAVwgCeAuYJBQMD2FjdGlvbiByZXF1aXJlZOB4cDX++f//JBoMFWdvdmVybmFuY2Ugbm90IGxvY2tlZOA14rn//3FpQfgn7IwkEwwObm90IGF1dGhvcml6ZWTgeRHAFQwXaXNBcHByb3ZlZEFuZFRpbWVsb2NrZWRpQWJ9W1JyaiQnDCJwcm9wb3NhbCBub3QgYXBwcm92ZWQgKyB0aW1lbG9ja2Vk4FhoNXoDAAAnJgEAAFjKFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfGJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc2jKa5ckJAwfaW52YWxpZCByZXZlcnRCYXRjaCBhY3Rpb24gc2l6ZeBoWMpQNRWv//90aFjKFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUDV45P//dWhtbDVS/f//UDXyAgAAeQBKNa4DAAA1fwMAAHkASjWhAwAADAEB2zBQNbew//9tbDV4+P//bWwSwAwNQmF0Y2hSZXZlcnRlZEGVAW9hI1MCAABZaDVNAgAAJ24BAABZyhSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnxGeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NoymuXJCcMImludmFsaWQgc2V0Q2hhaW5BY3RpdmUgYWN0aW9uIHNpemXgaFnKUDXlrf//dGhZyhSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn84QmHVobWw1qAIAAFA1xQEAAHkASzWBAgAANVICAAB5AEs1dAIAAAwBAdswUDWKr///bDXsrv//NUit//92bguYJBkMFGNoYWluIG5vdCByZWdpc3RlcmVk4G7bMHcHbSYFESIDEEpvBwBaUdBFbDWwrv//bwdQNUCv//9tbBLADBJDaGFpblN0YXR1c0NoYW5nZWRBlQFvYSPeAAAAWmg12AAAACezAAAAaErKUFrKUUufjHNrygBblyQYDBNpbnZhbGlkIGNvbmZpZyBzaXpl4GhrNQoDAABQNfgAAAB5AEw1tAEAADWFAQAAeQBMNacBAAAMAQHbMFA1va7//xBrNaus//90bDUXrv//NXOs//91bQuYJBkMFGNoYWluIG5vdCByZWdpc3RlcmVk4Gw1763//2tQNYCu//9rbBLADA9DaGFpblJlZ2lzdGVyZWRBlQFvYSIhCSQeDBl1bmtub3duIGdvdmVybmFuY2UgYWN0aW9u4EBXAQJ4ynnKtSYFCSJOEHAiQXhoznlozpgmBQkiPmhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9wRWh5yrUkvQgiAkBXAQJ4ynnKlyQmDCFnb3Zlcm5hbmNlIGFjdGlvbiBsZW5ndGggbWlzbWF0Y2jgEHAiY3hoznlozpckJwwiZ292ZXJuYW5jZSBhY3Rpb24gcGF5bG9hZCBtaXNtYXRjaOBoSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcEVoecq1JJtAVwABeDUQq///C5ckHgwZcHJvcG9zYWwgYWxyZWFkeSBjb25zdW1lZOBAVwECGYhweEpoEFHQRXkRaDXU7v//aCICQFcEAllwaMoUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ8RnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+IcRByEHMib2hrzkppakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JR0EVrSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VraMq1JI94amk1Y+j//2oUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KckV5JgURIgMQSmlqUdBFaSICQFcEAVpwaMp4yp5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfiHEQchBzIm9oa85KaWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yUdBFa0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NFa2jKtSSPEHMib3hrzkppakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JR0EVrSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VreMq1JI9pIgJAVwYCNWHy//8kGgwVZ292ZXJuYW5jZSBub3QgbG9ja2Vk4DVFsv//cGhB+CfsjCQTDA5ub3QgYXV0aG9yaXplZOB5EcAVDBdpc0FwcHJvdmVkQW5kVGltZWxvY2tlZGhBYn1bUnFpJCcMInByb3Bvc2FsIG5vdCBhcHByb3ZlZCArIHRpbWVsb2NrZWTgeDVE/v//cmp5EsAVDBZtYXRjaGVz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SpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfckUjQf///2p4yrUkHgwZR2F0ZXdheSBmcm9udGllciBvdmVyZmxvd+BoSnhqUdBFQFcCAnjKACCXJAUJIgd5ygAglyQiDB1HYXRld2F5IG5vZGUgbXVzdCBiZSAzMiBieXRlc+AAQIhwEHEieHhpzkpoaVHQRXlpzkpoACBpnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVpACC1JIZo2yg3AABxaTcAANswIgJAVwQCEIhwEHEQciMEAQAAeGrOc2vKEJcmByPCAAAAa8oAIJckIAwbR2F0ZXdheSBmcm9udGllciBpcyBjb3JydXB04GjKEJcmD2tKcEVqSnFFI4oAAAB5JkZparUmQWhoNdj+//9KcEVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUUivmhrNZn+//9KcEVqEZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnFFakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JFanjKtSX9/v//aMoAIJckHgwZR2F0ZXdheSBmcm9udGllciBpcyBlbXB0eeBoIgJAVwQIAaoAiHBbcRByIj5pas5KaGpR0EVqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfckVqacq1JMBB2/6odNswchBzIm5qa85KaBhrnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVrSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VrABS1JJB/BwAcaDRXeAA8aDV82v//eQBEaDRIegBkaDRCewGEAGg149T//3xKaAGIAFHQRX1KaAGJAFHQRX4BigBoNB9o2yg3AABzazcAANsw2yhK2CQJSsoAICgDOiICQFcCA3rbMHAQcSJuaGnOSnh5aZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFaUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FFaQAgtSSQQFcBARmIcBxKaBBR0EV4EWg1ndn//2giAkBXAQF4NONwHUpoEFHQRWgiAkBXAQF4NNE1gpX//3BoC5cmJgwgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAiDmhK2CQJSsoAICgDOiICQFcBAXg0pjU+lf//cGgLlyYmDCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACIOaErYJAlKygAgKAM6IgJAVwABNe3e//8mITXpnv//Qfgn7IwkEwwObm90IGF1dGhvcml6ZWTgIh81oJT//0H4J+yMJBMMDm5vdCBhdXRob3JpemVk4HhK2SgkBkUJIgbKABSzJAUJIgZ4ELOqJBoMFWludmFsaWQgc2hhcmVkIGJyaWRnZeB4DAEL2zA1Z5L//0BXAQJ5eDVXw///NXOU//9waAuXJgYQiCIFaNswIgJAVwABNSSU//9B+CfsjCQTDA5ub3QgYXV0aG9yaXplZOA1Lt7//6okFgwRZ292ZXJuYW5jZSBsb2NrZWTgeErZKCQGRQkiBsoAFLMkBQkiBngQs6okEgwNaW52YWxpZCBvd25lcuB4DAEB2zA115H//0BXAAE12t3//yYhNdad//9B+CfsjCQTDA5ub3QgYXV0aG9yaXplZOAiHzWNk///Qfgn7IwkEwwObm90IGF1dGhvcml6ZWTgeErZKCQGRQkiBsoAFLMkBQkiBngQs6okIgwdaW52YWxpZCBnb3Zlcm5hbmNlIGNvbnRyb2xsZXLgeAwBQ9swNUyR//9AVwICeXg1ScL//xOYJiYMIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIlZ5eDUNwv//NSmT//9waAuXJiYMIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIiBo2zBxACABnABpNRqx///bKErYJAlKygAgKAM6IgJAVwECeDWpzP//cHloeDQFIgJAVwEDeXg1Yv///3BoDCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAJcmBQkiB2h6lyICQFcIBXl4NSj///9waAwgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACXJggJI34CAAB7C5gkFgwRc2libGluZ3MgcmVxdWlyZWTge3FpygBAtiQTDA5wcm9vZiB0b28gZGVlcOB62zByfHMQdCMbAgAAaWzOdW3KACCXJB0MGHNpYmxpbmcgbXVzdCBiZSAzMiBieXRlc+AAQIh2axGREJcn0wAAABB3ByJCam8HzkpubwdR0EVvB0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3cHRW8HACC1JLsQdwcic21vB85KbgAgbweeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRW8HSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdwdFbwcAILUkiiPOAAAAEHcHIkJtbwfOSm5vB1HQRW8HSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdwdFbwcAILUkuxB3ByJzam8HzkpuACBvB55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFbwdKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ93B0VvBwAgtSSKbtsoNwAAdwdvBzcAANswSnJFaxGpSnNFbEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3RFbGnKtSXm/f//axCYJgUJIhRoatsoStgkCUrKACAoAzqXIgJAVgQMF25lbzQtcm9sbHVwOnJldmVydEJhdGNo2zBgDBduZW80LXJvbGx1cDp1cGRhdGVDaGFpbtswYgwabmVvNC1yb2xsdXA6c2V0Q2hhaW5BY3RpdmXbMGEMCE5FTzRHV1Iy2zBjQNz4qXw=").AsSerializable<Neo.SmartContract.NefFile>();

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

    public delegate void delGovernanceLocked();

    [DisplayName("GovernanceLocked")]
    public event delGovernanceLocked? OnGovernanceLocked;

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
    [DisplayName("buildGlobalRootProofInputHash")]
    public abstract UInt256? BuildGlobalRootProofInputHash(BigInteger? batchEpoch, UInt256? globalRoot, UInt256? constituentCommitmentsRoot, BigInteger? constituentCount, BigInteger? aggregationBackendId, BigInteger? proofSystem, UInt256? verificationKeyId, UInt256? replayDomain);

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
    [DisplayName("buildUpdateChainAction")]
    public abstract byte[]? BuildUpdateChainAction(byte[]? configBytes);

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
    [DisplayName("isProofTypeCompatible")]
    public abstract bool? IsProofTypeCompatible(BigInteger? securityLevel, BigInteger? proofType);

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
    [DisplayName("revertBatchViaProposal")]
    public abstract void RevertBatchViaProposal(BigInteger? chainId, BigInteger? batchNumber, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("setChainActiveViaProposal")]
    public abstract void SetChainActiveViaProposal(BigInteger? chainId, bool? active, BigInteger? proposalId);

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
    [DisplayName("updateChainViaProposal")]
    public abstract void UpdateChainViaProposal(byte[]? configBytes, BigInteger? proposalId);

    #endregion
}
