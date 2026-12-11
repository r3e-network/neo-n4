using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class NeoHubGovernanceController(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""NeoHub.GovernanceController"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""setUpgradeWindows"",""parameters"":[{""name"":""noticeSeconds"",""type"":""Integer""},{""name"":""executionWindowSeconds"",""type"":""Integer""},{""name"":""cooldownSeconds"",""type"":""Integer""}],""returntype"":""Void"",""offset"":0,""safe"":false},{""name"":""setUpgradeWindowsViaProposal"",""parameters"":[{""name"":""noticeSeconds"",""type"":""Integer""},{""name"":""executionWindowSeconds"",""type"":""Integer""},{""name"":""cooldownSeconds"",""type"":""Integer""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":370,""safe"":false},{""name"":""buildSetUpgradeWindowsAction"",""parameters"":[{""name"":""noticeSeconds"",""type"":""Integer""},{""name"":""executionWindowSeconds"",""type"":""Integer""},{""name"":""cooldownSeconds"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":1818,""safe"":true},{""name"":""getUpgradeNoticeSeconds"",""parameters"":[],""returntype"":""Integer"",""offset"":2469,""safe"":true},{""name"":""getUpgradeExecutionWindowSeconds"",""parameters"":[],""returntype"":""Integer"",""offset"":2524,""safe"":true},{""name"":""getUpgradeCooldownSeconds"",""parameters"":[],""returntype"":""Integer"",""offset"":2579,""safe"":true},{""name"":""getProposalExecutedAt"",""parameters"":[{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":2634,""safe"":true},{""name"":""getProposalStage"",""parameters"":[{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":2696,""safe"":true},{""name"":""isInExecutionWindow"",""parameters"":[{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":3191,""safe"":true},{""name"":""markProposalExecuted"",""parameters"":[{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":3205,""safe"":false},{""name"":""approveVerifier"",""parameters"":[{""name"":""verifier"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":3425,""safe"":false},{""name"":""approveVerifierViaProposal"",""parameters"":[{""name"":""verifier"",""type"":""Hash160""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":3737,""safe"":false},{""name"":""buildApproveVerifierAction"",""parameters"":[{""name"":""verifier"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":3759,""safe"":true},{""name"":""revokeVerifier"",""parameters"":[{""name"":""verifier"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":4066,""safe"":false},{""name"":""revokeVerifierViaProposal"",""parameters"":[{""name"":""verifier"",""type"":""Hash160""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":4232,""safe"":false},{""name"":""buildRevokeVerifierAction"",""parameters"":[{""name"":""verifier"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":4251,""safe"":true},{""name"":""isApprovedVerifier"",""parameters"":[{""name"":""verifier"",""type"":""Hash160""}],""returntype"":""Boolean"",""offset"":4308,""safe"":true},{""name"":""approveBridgeAdapter"",""parameters"":[{""name"":""bridge"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":4327,""safe"":false},{""name"":""approveBridgeAdapterViaProposal"",""parameters"":[{""name"":""bridge"",""type"":""Hash160""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":4622,""safe"":false},{""name"":""buildApproveBridgeAdapterAction"",""parameters"":[{""name"":""bridge"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":4644,""safe"":true},{""name"":""revokeBridgeAdapter"",""parameters"":[{""name"":""bridge"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":4699,""safe"":false},{""name"":""revokeBridgeAdapterViaProposal"",""parameters"":[{""name"":""bridge"",""type"":""Hash160""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":4850,""safe"":false},{""name"":""buildRevokeBridgeAdapterAction"",""parameters"":[{""name"":""bridge"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":4869,""safe"":true},{""name"":""isApprovedBridgeAdapter"",""parameters"":[{""name"":""bridge"",""type"":""Hash160""}],""returntype"":""Boolean"",""offset"":4924,""safe"":true},{""name"":""setImmutableFlag"",""parameters"":[{""name"":""flagId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":4943,""safe"":false},{""name"":""setImmutableFlagViaProposal"",""parameters"":[{""name"":""flagId"",""type"":""Integer""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":5069,""safe"":false},{""name"":""buildSetImmutableFlagAction"",""parameters"":[{""name"":""flagId"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":5135,""safe"":true},{""name"":""isImmutable"",""parameters"":[{""name"":""flagId"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":5272,""safe"":true},{""name"":""_deploy"",""parameters"":[{""name"":""data"",""type"":""Any""},{""name"":""update"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":5291,""safe"":false},{""name"":""getOwner"",""parameters"":[],""returntype"":""Hash160"",""offset"":69,""safe"":true},{""name"":""isGovernanceLocked"",""parameters"":[],""returntype"":""Boolean"",""offset"":174,""safe"":true},{""name"":""lockGovernance"",""parameters"":[],""returntype"":""Void"",""offset"":6395,""safe"":false},{""name"":""setOwner"",""parameters"":[{""name"":""newOwner"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":6643,""safe"":false},{""name"":""isCouncilMember"",""parameters"":[{""name"":""memberKey"",""type"":""PublicKey""}],""returntype"":""Boolean"",""offset"":6789,""safe"":true},{""name"":""getCouncilCount"",""parameters"":[],""returntype"":""Integer"",""offset"":6541,""safe"":true},{""name"":""getThreshold"",""parameters"":[],""returntype"":""Integer"",""offset"":6592,""safe"":true},{""name"":""getCouncilEpoch"",""parameters"":[],""returntype"":""Integer"",""offset"":1314,""safe"":true},{""name"":""getTimelockSeconds"",""parameters"":[],""returntype"":""Integer"",""offset"":1455,""safe"":true},{""name"":""getAdmissionMode"",""parameters"":[],""returntype"":""Integer"",""offset"":6808,""safe"":true},{""name"":""setAdmissionMode"",""parameters"":[{""name"":""mode"",""type"":""Integer""}],""returntype"":""Void"",""offset"":6838,""safe"":false},{""name"":""setAdmissionModeViaProposal"",""parameters"":[{""name"":""mode"",""type"":""Integer""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":7078,""safe"":false},{""name"":""buildSetAdmissionModeAction"",""parameters"":[{""name"":""mode"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":7277,""safe"":true},{""name"":""rotateCouncil"",""parameters"":[{""name"":""oldMembers"",""type"":""Array""},{""name"":""newMembers"",""type"":""Array""},{""name"":""newThreshold"",""type"":""Integer""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":7414,""safe"":false},{""name"":""buildRotateCouncilAction"",""parameters"":[{""name"":""newMembers"",""type"":""Array""},{""name"":""newThreshold"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":8353,""safe"":true},{""name"":""createProposal"",""parameters"":[{""name"":""signer"",""type"":""PublicKey""},{""name"":""payload"",""type"":""ByteArray""}],""returntype"":""Integer"",""offset"":9301,""safe"":false},{""name"":""approve"",""parameters"":[{""name"":""proposalId"",""type"":""Integer""},{""name"":""memberKey"",""type"":""PublicKey""}],""returntype"":""Integer"",""offset"":9615,""safe"":false},{""name"":""getProposal"",""parameters"":[{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":10164,""safe"":true},{""name"":""getProposalEpoch"",""parameters"":[{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":1241,""safe"":true},{""name"":""getApprovedAt"",""parameters"":[{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":1394,""safe"":true},{""name"":""getApprovalCount"",""parameters"":[{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":10194,""safe"":true},{""name"":""isApprovedAndTimelocked"",""parameters"":[{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":1077,""safe"":true},{""name"":""cancelProposal"",""parameters"":[{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":10247,""safe"":false},{""name"":""isVetoed"",""parameters"":[{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":1373,""safe"":true},{""name"":""matchesProposalPayload"",""parameters"":[{""name"":""proposalId"",""type"":""Integer""},{""name"":""expectedAction"",""type"":""ByteArray""}],""returntype"":""Boolean"",""offset"":1603,""safe"":true},{""name"":""setEmergencyCouncil"",""parameters"":[{""name"":""council"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":10963,""safe"":false},{""name"":""setEmergencyCouncilViaProposal"",""parameters"":[{""name"":""council"",""type"":""Hash160""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":11181,""safe"":false},{""name"":""buildSetEmergencyCouncilAction"",""parameters"":[{""name"":""council"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":11203,""safe"":true},{""name"":""getEmergencyCouncil"",""parameters"":[],""returntype"":""Hash160"",""offset"":10508,""safe"":true},{""name"":""pause"",""parameters"":[],""returntype"":""Void"",""offset"":11260,""safe"":false},{""name"":""unpause"",""parameters"":[],""returntype"":""Void"",""offset"":11305,""safe"":false},{""name"":""unpauseViaProposal"",""parameters"":[{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":11410,""safe"":false},{""name"":""buildUnpauseAction"",""parameters"":[],""returntype"":""ByteArray"",""offset"":11461,""safe"":true},{""name"":""isPaused"",""parameters"":[],""returntype"":""Boolean"",""offset"":11464,""safe"":true},{""name"":""pauseChain"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":11479,""safe"":false},{""name"":""unpauseChain"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":11623,""safe"":false},{""name"":""unpauseChainViaProposal"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":11735,""safe"":false},{""name"":""buildUnpauseChainAction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":11785,""safe"":true},{""name"":""isChainPaused"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":11928,""safe"":true},{""name"":""registerGovernanceTarget"",""parameters"":[{""name"":""target"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":11957,""safe"":false},{""name"":""registerGovernanceTargetViaProposal"",""parameters"":[{""name"":""target"",""type"":""Hash160""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":12615,""safe"":false},{""name"":""buildRegisterGovernanceTargetAction"",""parameters"":[{""name"":""target"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":12637,""safe"":true},{""name"":""unregisterGovernanceTarget"",""parameters"":[{""name"":""targetIndex"",""type"":""Integer""}],""returntype"":""Void"",""offset"":12704,""safe"":false},{""name"":""unregisterGovernanceTargetViaProposal"",""parameters"":[{""name"":""targetIndex"",""type"":""Integer""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":13045,""safe"":false},{""name"":""buildUnregisterGovernanceTargetAction"",""parameters"":[{""name"":""targetIndex"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":13067,""safe"":true},{""name"":""isGovernanceTargetEnabled"",""parameters"":[{""name"":""index"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":13210,""safe"":true},{""name"":""getGovernanceTargetCount"",""parameters"":[],""returntype"":""Integer"",""offset"":12523,""safe"":true},{""name"":""getGovernanceTarget"",""parameters"":[{""name"":""index"",""type"":""Integer""}],""returntype"":""Hash160"",""offset"":12953,""safe"":true},{""name"":""relayGovernanceAction"",""parameters"":[{""name"":""targetIndex"",""type"":""Integer""},{""name"":""action"",""type"":""ByteArray""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":13276,""safe"":false},{""name"":""registerSequencer"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""sequencerKey"",""type"":""PublicKey""},{""name"":""sequencerAddress"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":13557,""safe"":false},{""name"":""registerSequencerViaProposal"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""sequencerKey"",""type"":""PublicKey""},{""name"":""sequencerAddress"",""type"":""Hash160""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":14323,""safe"":false},{""name"":""buildRegisterSequencerAction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""sequencerKey"",""type"":""PublicKey""},{""name"":""sequencerAddress"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":14349,""safe"":true},{""name"":""unregisterSequencer"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""sequencerKey"",""type"":""PublicKey""}],""returntype"":""Void"",""offset"":15047,""safe"":false},{""name"":""unregisterSequencerViaProposal"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""sequencerKey"",""type"":""PublicKey""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":15222,""safe"":false},{""name"":""buildUnregisterSequencerAction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""sequencerKey"",""type"":""PublicKey""}],""returntype"":""ByteArray"",""offset"":15243,""safe"":true},{""name"":""isSequencerRegistered"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""sequencerKey"",""type"":""PublicKey""}],""returntype"":""Boolean"",""offset"":15716,""safe"":true},{""name"":""areSequencersRegistered"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""sequencerKeys"",""type"":""Array""}],""returntype"":""Boolean"",""offset"":15736,""safe"":true},{""name"":""getSequencerAddress"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""sequencerKey"",""type"":""PublicKey""}],""returntype"":""Hash160"",""offset"":15850,""safe"":true},{""name"":""depositBond"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""sequencer"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":15910,""safe"":false},{""name"":""onNEP17Payment"",""parameters"":[{""name"":""from"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""},{""name"":""data"",""type"":""Any""}],""returntype"":""Void"",""offset"":16710,""safe"":false},{""name"":""withdrawBond"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""sequencer"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":16962,""safe"":false},{""name"":""slashSequencer"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""sequencer"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""},{""name"":""recipient"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":17490,""safe"":false},{""name"":""slashSequencerViaProposal"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""sequencer"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""},{""name"":""recipient"",""type"":""Hash160""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":17933,""safe"":false},{""name"":""buildSlashSequencerAction"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""sequencer"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""},{""name"":""recipient"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":17961,""safe"":true},{""name"":""getSequencerBond"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""sequencer"",""type"":""Hash160""}],""returntype"":""Integer"",""offset"":19018,""safe"":true},{""name"":""hasMinBond"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""sequencer"",""type"":""Hash160""}],""returntype"":""Boolean"",""offset"":19056,""safe"":true},{""name"":""getMinBond"",""parameters"":[],""returntype"":""Integer"",""offset"":17450,""safe"":true},{""name"":""setMinBond"",""parameters"":[{""name"":""minBond"",""type"":""Integer""}],""returntype"":""Void"",""offset"":19076,""safe"":false},{""name"":""setMinBondViaProposal"",""parameters"":[{""name"":""minBond"",""type"":""Integer""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":19192,""safe"":false},{""name"":""buildSetMinBondAction"",""parameters"":[{""name"":""minBond"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":19211,""safe"":true},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":19705,""safe"":false}],""events"":[{""name"":""ProposalCreated"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""ByteArray""}]},{""name"":""ProposalApproved"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""PublicKey""}]},{""name"":""ImmutableFlagSet"",""parameters"":[{""name"":""obj"",""type"":""Integer""}]},{""name"":""UpgradeWindowsSet"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Integer""}]},{""name"":""ProposalExecuted"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""}]},{""name"":""ProposalVetoed"",""parameters"":[{""name"":""obj"",""type"":""Integer""}]},{""name"":""CouncilRotated"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Integer""},{""name"":""arg4"",""type"":""Integer""},{""name"":""arg5"",""type"":""Integer""}]},{""name"":""AdmissionModeChanged"",""parameters"":[{""name"":""obj"",""type"":""Integer""}]},{""name"":""VerifierApproved"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]},{""name"":""VerifierRevoked"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]},{""name"":""BridgeAdapterApproved"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]},{""name"":""BridgeAdapterRevoked"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]},{""name"":""OwnerChanged"",""parameters"":[{""name"":""arg1"",""type"":""Hash160""},{""name"":""arg2"",""type"":""Hash160""}]},{""name"":""EmergencyPaused"",""parameters"":[]},{""name"":""EmergencyUnpaused"",""parameters"":[]},{""name"":""ChainPaused"",""parameters"":[{""name"":""obj"",""type"":""Integer""}]},{""name"":""ChainUnpaused"",""parameters"":[{""name"":""obj"",""type"":""Integer""}]},{""name"":""EmergencyCouncilChanged"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]},{""name"":""SequencerRegistered"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""PublicKey""},{""name"":""arg3"",""type"":""Hash160""}]},{""name"":""SequencerUnregistered"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""PublicKey""}]},{""name"":""BondDeposited"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash160""},{""name"":""arg3"",""type"":""Integer""}]},{""name"":""BondSlashed"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash160""},{""name"":""arg3"",""type"":""Integer""},{""name"":""arg4"",""type"":""Hash160""}]},{""name"":""BondWithdrawn"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash160""},{""name"":""arg3"",""type"":""Integer""}]},{""name"":""GovernanceTargetRegistered"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]},{""name"":""GovernanceTargetUnregistered"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]},{""name"":""GovernanceActionRelayed"",""parameters"":[{""name"":""arg1"",""type"":""Hash160""},{""name"":""arg2"",""type"":""Integer""}]},{""name"":""GovernanceLocked"",""parameters"":[]}]},""permissions"":[{""contract"":""*"",""methods"":""*""}],""trusts"":[],""extra"":{""Author"":""R3E Network"",""Description"":""Governance controller for the Neo Elastic Network: council, timelocks, admission policy."",""Version"":""0.1.0"",""Sourcecode"":""https://github.com/r3e-network/neo-n4/tree/master/contracts/NeoHub.GovernanceController"",""nef"":{""optimization"":""Basic""}}}");

    /// <summary>
    /// Optimization: "Basic"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM05lby5Db21waWxlci5DU2hhcnAgMy45LjErODIxMTdjNDc5OWZkZTYzZThjMjMwZTllOTY5NmI2NmQ3OTQuLi4AAAP9o/pDRupTKiWPxJfdrdtkN8n9/wtnZXRDb250cmFjdAEAAQ/PduKL0AYsSkeO41VhARMZ88+k0gh0cmFuc2ZlcgQAAQ/PduKL0AYsSkeO41VhARMZ88+k0gliYWxhbmNlT2YBAAEPAAD9605XAAM0QkH4J+yMJBMMDm5vdCBhdXRob3JpemVk4DWRAAAAqiQWDBFnb3Zlcm5hbmNlIGxvY2tlZOB6eXg0fkBB+CfsjEBXAQAMAf/bMDQvcGgLlyYaDBQAAAAAAAAAAAAAAAAAAAAAAAAAACIOaErYJAlKygAUKAM6IgJAVwABeEGb9mfOQZJd6DFAQZJd6DFAQZv2Z85ADBQAAAAAAAAAAAAAAAAAAAAAAAAAAEAMAf7bMDTJC5giAkBXAAN4ELckHAwXbm90aWNlIG11c3QgYmUgcG9zaXRpdmXgeRC3JCYMIWV4ZWN1dGlvbiB3aW5kb3cgbXVzdCBiZSBwb3NpdGl2ZeB6ELckHgwZY29vbGRvd24gbXVzdCBiZSBwb3NpdGl2ZeB4DAEP2zA0MHkMARDbMDQoegwBEdswNCB6eXgTwAwRVXBncmFkZVdpbmRvd3NTZXRBlQFvYUBXAAJ5eEGb9mfOQeY/GIRAQeY/GIRAVwAEAF57enl4NZ8FAABTNAt6eXg1NP///0BXAQN5eDRvcGg15/7//wuXJB4MGXByb3Bvc2FsIGFscmVhZHkgY29uc3VtZWTgeTV6AgAAJCcMInByb3Bvc2FsIG5vdCBhcHByb3ZlZCArIHRpbWVsb2NrZWTgenk1/wMAAAwBAdswaDXOBAAAeTXeBAAAQFcBAhmIcHhKaBBR0EV5EWg0BmgiAkBXAAN6ShAuBCIISgH/ADIGAf8AkUp4eVHQRXoYqUoQLgQiCEoB/wAyBgH/AJFKeHkRnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EV6IKlKEC4EIghKAf8AMgYB/wCRSnh5Ep5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFegAYqUoQLgQiCEoB/wAyBgH/AJFKeHkTnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EV6ACCpShAuBCIISgH/ADIGAf8AkUp4eRSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRXoAKKlKEC4EIghKAf8AMgYB/wCRSnh5FZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFegAwqUoQLgQiCEoB/wAyBgH/AJFKeHkWnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EV6ADipShAuBCIISgH/ADIGAf8AkUp4eReeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRUBXAwF4NaAAAAA15AAAAJgmCAkjkQAAAHg1EAEAACYICSODAAAAeDUXAQAAcGgQlyYFCSJxNUYBAABxaQHoA6BKEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkXJBt8OIA2hqnkoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRuCICQFcBAXgAFjUh/f//NZj7//9waAuXJgUQIiRoStgmBkUQIgTbIUoQBAAAAAAAAAAAAQAAAAAAAAC7JAM6IgJAStgmBkUQIgTbIUBXAQAMARXbMDVS+///cGgLlyYFESIkaErYJgZFECIE2yFKEAQAAAAAAAAAAAEAAAAAAAAAuyQDOiICQFcAAXgAFDWd/P//NRT7//8LmCICQFcBAXgcNYn8//81APv//3BoC5cmBRAiJGhK2CYGRRAiBNshShAEAAAAAAAAAAABAAAAAAAAALskAzoiAkBXAQAMAQTbMDXF+v//cGgLlyYFECIcaErYJgZFECIE2yFKEAMAAAAAAQAAALskAzoiAkBBt8OIA0BXAAJ5eDRWJFMMTnByb3Bvc2FsIHBheWxvYWQgZG9lcyBub3QgbWF0Y2ggYWN0aW9uIGFyZ3MgKGNvdW5jaWwgdm90ZWQgb24gZGlmZmVyZW50IGJ5dGVzKeBAVwMCeDRrNTP6//9waAuXJgUJIlxo2zBxacp5ypgmBQkiThByIkFpas55as6YJgUJIj5qSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfckVqacq1JL0IIgJAVwABeBY1Sfv//yICQNswQFcAAnl4QZv2Z85B5j8YhEBB5j8YhEBXAQF4ABI1Ivv//3BoNZf5//8LlyYtaEG3w4gDUDVn+v//QbfDiAN4EsAMEFByb3Bvc2FsRXhlY3V0ZWRBlQFvYUBXAwN4ELckHAwXbm90aWNlIG11c3QgYmUgcG9zaXRpdmXgeRC3JCYMIWV4ZWN1dGlvbiB3aW5kb3cgbXVzdCBiZSBwb3NpdGl2ZeB6ELckHgwZY29vbGRvd24gbXVzdCBiZSBwb3NpdGl2ZeBYyhyeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4hwEHEQciJvWGrOSmhpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcVHQRWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yRWpYyrUkj3hpaDR4aRSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pxRXlpaDQ/aRSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pxRXppaDQGaCICQFcAA3pKEC4EIghKAf8AMgYB/wCRSnh5UdBFehipShAuBCIISgH/ADIGAf8AkUp4eRGeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRXogqUoQLgQiCEoB/wAyBgH/AJFKeHkSnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EV6ABipShAuBCIISgH/ADIGAf8AkUp4eROeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRUBXAQAMAQ/bMDXP9v//cGgLlyYJNff7//8iHGhK2CYGRRAiBNshShADAAAAAAEAAAC7JAM6IgJAVwEADAEQ2zA1mPb//3BoC5cmCTXA+///IhxoStgmBkUQIgTbIUoQAwAAAAABAAAAuyQDOiICQFcBAAwBEdswNWH2//9waAuXJgk1ifv//yIcaErYJgZFECIE2yFKEAMAAAAAAQAAALskAzoiAkBXAQF4ABI1sPf//zUn9v//cGgLlyYFECIkaErYJgZFECIE2yFKEAQAAAAAAAAAAAEAAAAAAAAAuyQDOiICQFcEAXg1Jvz//zXr9f//C5cmCBAj2wEAAHg1vPr//yYIFiPNAQAAeDUq+v//NW76//+YJggVI7kBAAB4Na/6//9waBCXJggQI6cBAABoNdD+//8B6AOgShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJGeShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJFxQbfDiANptSYIESM0AQAAeDUC////cmoQlyY6eAAYNar2//81IfX//3NrC5gmJ2tK2CYGRRAiBNshShAEAAAAAAAAAAABAAAAAAAAALskAzpKckVqELcmdWo1gv7//wHoA6BKEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkZ5KEC4EIhZKBP//////////AAAAAAAAAAAyFAT//////////wAAAAAAAAAAkXNBt8OIA2u1JgUTIgMUInVpNdj9//8B6AOgShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJGeShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJFzQbfDiANrtiYFEiIDFSICQFcAAXg1Df7//xKXIgJAVwEBNb3z//9B+CfsjCQTDA5ub3QgYXV0aG9yaXplZOA1CfT//6okFgwRZ292ZXJuYW5jZSBsb2NrZWTgeDS1JBwMF3Byb3Bvc2FsIG5vdCBleGVjdXRhYmxl4Hg1af3//xCXJB4MGXByb3Bvc2FsIGFscmVhZHkgZXhlY3V0ZWTgeAAYNff0//9waDVs8///C5ckHgwZcHJvcG9zYWwgYWxyZWFkeSBleGVjdXRlZOBoQbfDiANQNSD0//9Bt8OIA3gSwAwQUHJvcG9zYWxFeGVjdXRlZEGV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bCBlcG9jaCBleGhhdXN0ZWTgezXV5f//apckIwwecHJvcG9zYWwgY291bmNpbCBlcG9jaCBleHBpcmVk4Hs1BuX//yQnDCJwcm9wb3NhbCBub3QgYXBwcm92ZWQgKyB0aW1lbG9ja2Vk4Ht6eTVDAQAAUDWE5v//DAEB2zBoNVPn//97NWPn//8QcyJCeGvONb/4//817fD//2tKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zRWt4yrUkvBBzIkh5a841dfj//wwBAdswUDXs5v//a0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NFa3nKtSS2ahGeShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJFzDAEC2zB5ylA1EOH//3oMAQPbMDUF4f//awwBFdswNfrg//96ecpKEC4EIg5KA/////8AAAAAMgwD/////wAAAACRa2p7FcAMDkNvdW5jaWxSb3RhdGVkQZUBb2FAVwYCeMoQtyQiDB1uZXcgY291bmNpbCBtdXN0IGJlIG5vbi1lbXB0eeB4ygBAtiQlDCBuZXcgY291bmNpbCBleGNlZWRzIG1heGltdW0gc2l6ZeB5ELckHwwadGhyZXNob2xkIG11c3QgYmUgcG9zaXRpdmXgeXjKtiQnDCJ0aHJlc2hvbGQgZXhjZWVkcyBuZXcgY291bmNpbCBzaXpl4Hg1TPX//18HyhieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnxSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnxSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3jKACGgSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfiHAQcRByInBfB2rOSmhpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcVHQRWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yRWpfB8q1JI01aeL//3JqaWg1VN///2kYnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcUV5aWg1sOX//2kUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcUVoaXjKShAuBCIOSgP/////AAAAADIMA/////8AAAAAkVM1VuX//2kUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9KcUUQcyO1AAAAeGvO2zB0EHUib2xtzkpoaUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FR0EVtSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdUVtACG1JI9rSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VreMq1JUz///9oIgJAVwICeDUs9v//JBkMFG5vdCBhIGNvdW5jaWwgbWVtYmVy4HhB+CfsjCQTDA5ub3QgYXV0aG9yaXplZOB5yhC3JBsMFmVtcHR5IHByb3Bvc2FsIHBheWxvYWTgDAEI2zA1yNv//3BoC5cmBREiJGhK2CYGRRAiBNshShAEAAAAAAAAAAABAAAAAAAAALskAzpxaQT//////////wAAAAAAAAAAtSQaDBVwcm9wb3NhbCBpZCBleGhhdXN0ZWTgaRGeShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJEMAQjbMDUW3P//aTVm4f//eVA1b+H//2kAFjWl3P//NcLf//9QNfbb//95aRLADA9Qcm9wb3NhbENyZWF0ZWRBlQFvYWkiAkBB+CfsjEBXAQJ4NR/h//815Nr//wuYJBUMEHVua25vd24gcHJvcG9zYWzgeDWo3///qiQUDA9wcm9wb3NhbCB2ZXRvZWTgeDUJ3///NU3f//+XJCMMHnByb3Bvc2FsIGNvdW5jaWwgZXBvY2ggZXhwaXJlZOB5NYb0//8kGQwUbm90IGEgY291bmNpbCBtZW1iZXLgeUH4J+yMJBMMDm5vdCBhdXRob3JpemVk4Hl4NE9waDVA2v//C5ckFQwQYWxyZWFkeSBhcHByb3ZlZOAMAQHbMGg1ZOD//3l4EsAMEFByb3Bvc2FsQXBwcm92ZWRBlQFvYXg1nAAAACICQFcDAgAqiHAXSmgQUdBFeBFoNX7b//952zBxEHIibmlqzkpoGWqeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yRWoAIbUkkGgiAkBXBgF4GTXg2v//cGg1Vdn//3FpC5cmBRAiHGlK2CYGRRAiBNshShADAAAAAAEAAAC7JAM6cmoRnkoQLgQiDkoD/////wAAAAAyDAP/////AAAAAJFza2g16tn//zVJ8v//dGwQtyQFCSIFamy1JAUJIgVrbLgmIHgcNWza//91bTXh2P//C5cmDm1Bt8OIA1A1sdn//2siAkBXAQF4Nfre//81v9j//3BoC5cmBhCIIgVo2zAiAkBXAQF4GTUp2v//NaDY//9waAuXJgUQIhxoStgmBkUQIgTbIUoQAwAAAAABAAAAuyQDOiICQFcBATWEAAAAeDWi3v//NWfY//8LmCQVDBB1bmtub3duIHByb3Bvc2Fs4Hg1GOL//xCXJB4MGXByb3Bvc2FsIGFscmVhZHkgZXhlY3V0ZWTgeAAUNabZ//9waDUb2P//C5cmJQwBAdswaDVS3v//eBHADA5Qcm9wb3NhbFZldG9lZEGVAW9hQFcDADR7cGgMFAAAAAAAAAAAAAAAAAAAAAAAAAAAmCQFCSIJaEHb/qh0mCQFCSIJQTlTbjxomCQFCSIIaDcAAAuXJAUJIghoQfgn7IxxNdPX//+qJAUJIgw1X9f//0H4J+yMcmomBQgiA2kkEwwObm90IGF1dGhvcml6ZWTgQFcBAAwBMNswNWjX//9waAuXJhoMFAAAAAAAAAAAAAAAAAAAAAAAAAAAIg5oStgkCUrKABQoAzoiAkBB2/6odEBBOVNuPEA3AABAVwEEeABSlyYIenk0eCIJeng1mdj//3BoNQ7X//8LlyQeDBlwcm9wb3NhbCBhbHJlYWR5IGNvbnN1bWVk4Ho1odr//yQnDCJwcm9wb3NhbCBub3QgYXBwcm92ZWQgKyB0aW1lbG9ja2Vk4Ht6NSbc//8MAQHbMGg19dz//3o1Bd3//0BXAQIaiHAAUkpoEFHQRXhKEC4EIghKAf8AMgYB/wCRSmgRUdBFeRJoNRXY//9oIgJAVwMBeNswcGjKEbckBQkiOGhoyhGfSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn84QlyZ/aMoRn0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+IcRByIj5oas5KaWpR0EVqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfckVqacq1JMBpIgVoIgJAVwABNW/V//9B+CfsjCQTDA5ub3QgYXV0aG9yaXplZOA1u9X//6okFgwRZ292ZXJuYW5jZSBsb2NrZWTgeDQDQFcAAXhK2SgkBkUJIgbKABSzJAUJIgZ4ELOqJBQMD2ludmFsaWQgY291bmNpbOB4Qdv+qHSYJAUJIgh4NwAAC5ckLQwoZW1lcmdlbmN5IGNvdW5jaWwgbXVzdCBub3QgYmUgYSBjb250cmFjdOB4DAEw2zA1pOz//3gRwAwXRW1lcmdlbmN5Q291bmNpbENoYW5nZWRBlQFvYUBXAAIAX3l4NA9TNdXV//94NVb///9AVwABeErZKCQGRQkiBsoAFLMkBQkiBngQs6okFAwPaW52YWxpZCBjb3VuY2ls4HhfCDXx4v//IgJANZL8//8MAQHbMAwBMdswNbfa//8QwAwPRW1lcmdlbmN5UGF1c2VkQZUBb2FANRzU//9B+CfsjCQeDBlub3QgYXV0aG9yaXplZCB0byB1bnBhdXNl4DVd1P//qiQWDBFnb3Zlcm5hbmNlIGxvY2tlZOAMATHbMDUB5P//EMAMEUVtZXJnZW5jeVVucGF1c2VkQZUBb2FAVwABAFR4NC1TNfHU//8MATHbMDXO4///EMAMEUVtZXJnZW5jeVVucGF1c2VkQZUBb2FAXwlADAEx2zA1r9P//wuYIgJAVwABNbT7//94NCMMAQHbMFA12tn//3gRwAwLQ2hhaW5QYXVzZWRBlQFvYUBXAAEViEoQADLQShF4ShAuBCIISgH/ADIGAf8AkdBKEngYqUoQLgQiCEoB/wAyBgH/AJHQShN4IKlKEC4EIghKAf8AMgYB/wCR0EoUeAAYqUoQLgQiCEoB/wAyBgH/AJHQIgJAVwABNdvS//9B+CfsjCQkDB9ub3QgYXV0aG9yaXplZCB0byB1bnBhdXNlIGNoYWlu4DUW0///qiQWDBFnb3Zlcm5hbmNlIGxvY2tlZOB4NU7///81ueL//3gRwAwNQ2hhaW5VbnBhdXNlZEGVAW9hQFcAAgBVeXg0K1M1q9P//3g1HP///zWH4v//eBHADA1DaGFpblVucGF1c2VkQZUBb2FAVwIBXwrKFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfiHAQcSI/XwppzkpoaVHQRWlKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRWlfCsq1JL5oXwrKeFM1H9r//2giAkBXAAE1Lf7//yYFCCIReDVd/v//NdHR//8LmCICQFcAATWN0f//Qfgn7IwkEwwObm90IGF1dGhvcml6ZWTgNdnR//+qJBYMEWdvdmVybmFuY2UgbG9ja2Vk4Hg0A0BXAwF4StkoJAZFCSIGygAUsyQFCSIGeBCzqiQeDBlpbnZhbGlkIGdvdmVybmFuY2UgdGFyZ2V04Hg1BwEAADVJ0f//cGgLmCZdaErYJgZFECIE2yFKEAMAAAAAAQAAALskAzpxaTVoAQAAcmo1G9H//wuYJixqNQjh//94EcAMGkdvdmVybmFuY2VUYXJnZXRSZWdpc3RlcmVkQZUBb2EjoAAAADVSAQAAcWkBAAG1JCoMJWdvdmVybmFuY2UgdGFyZ2V0IHJlZ2lzdHJ5IGZ1bGwgKDI1NingaTVPAQAAeNswUDXq1v//eDRXaVA1etH//2kRnkoQLgQiDkoD/////wAAAAAyDAP/////AAAAAJEMAVDbMDVR0f//eBHADBpHb3Zlcm5hbmNlVGFyZ2V0UmVnaXN0ZXJlZEGVAW9hQFcDAQAViHAAU0poEFHQRXjbMHEQciJuaWrOSmgRap5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JFagAUtSSQaCICQFcBARKIcABiSmgQUdBFeEoQLgQiCEoB/wAyBgH/AJFKaBFR0EVoIgJAVwEADAFQ2zA1ic///3BoC5cmBRAiHGhK2CYGRRAiBNshShADAAAAAAEAAAC7JAM6IgJAVwEBEohwAFFKaBBR0EV4ShAuBCIISgH/ADIGAf8AkUpoEVHQRWgiAkBXAAIAYHl4NA9TNTvQ//94NZ79//9AVwABeErZKCQGRQkiBsoAFLMkBQkiBngQs6okHgwZaW52YWxpZCBnb3Zlcm5hbmNlIHRhcmdldOB4Xws1Td3//yICQFcAATWizv//Qfgn7IwkEwwObm90IGF1dGhvcml6ZWTgNe7O//+qJBYMEWdvdmVybmFuY2UgbG9ja2Vk4Hg0A0BXAgF4NQf///+1JCkMJGdvdmVybmFuY2UgdGFyZ2V0IGluZGV4IG91dCBvZiByYW5nZeB4NYUAAABwaErZKCQGRQkiBsoAFLMkBQkiBmgQs6okJQwgZ292ZXJuYW5jZSB0YXJnZXQgbm90IHJlZ2lzdGVyZWTgeDVr/v//cWk1Hs7//wuXJjMMAQHbMGk1VdT//2gRwAwcR292ZXJuYW5jZVRhcmdldFVucmVnaXN0ZXJlZEGVAW9hQFcBAXg1Tv7//7gmGgwUAAAAAAAAAAAAAAAAAAAAAAAAAAAiOXg1YP7//zW5zf//cGgLlyYaDBQAAAAAAAAAAAAAAAAAAAAAAAAAACIOaErYJAlKygAUKAM6IgJAVwACAGF5eDQPUzWNzv//eDXb/v//QFcCAV8MyhSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4hwEHEiP18Mac5KaGlR0EVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVpXwzKtSS+aF8MynhTNR3V//9oIgJAVwEBeDVN/f//uCYFCSI0eDXv/v//cGhK2SgkBkUJIgbKABSzqiYFCCIFaBCzJgUJIhF4NfX8//81qsz//wuXIgJAVwIDeQuYJBQMD2FjdGlvbiByZXF1aXJlZOB5cHg18vz//7UkKQwkZ292ZXJuYW5jZSB0YXJnZXQgaW5kZXggb3V0IG9mIHJhbmdl4Hg1cP7//3FpStkoJAZFCSIGygAUsyQFCSIGaRCzqiQlDCBnb3Zlcm5hbmNlIHRhcmdldCBub3QgcmVnaXN0ZXJlZOB4NVb8//81C8z//wuXJCMMHmdvdmVybmFuY2UgdGFyZ2V0IHVucmVnaXN0ZXJlZOBoengAUjW29P//emgSwB8MGWV4ZWN1dGVHb3Zlcm5hbmNlUHJvcG9zYWxpQWJ9W1JFemkSwAwXR292ZXJuYW5jZUFjdGlvblJlbGF5ZWRBlQFvYUBBYn1bUkBXAAM1Tcv//0H4J+yMJBMMDm5vdCBhdXRob3JpemVk4DWZy///qiQWDBFnb3Zlcm5hbmNlIGxvY2tlZOB6eXg0A0BXAwN4ELckIQwcY2hhaW5JZCAwIGlzIHJlc2VydmVkIGZvciBMMeB6StkoJAZFCSIGygAUsyQFCSIGehCzqiQeDBlpbnZhbGlkIHNlcXVlbmNlciBhZGRyZXNz4Hl4NGNwaDXjyv//cWkLmCYnaUrYJAlKygAUKAM6cmp6l6omEg9qeDVoAQAAEXp4NWABAAAiChF6eDVWAQAAemg1V+L//3p5eBPADBNTZXF1ZW5jZXJSZWdpc3RlcmVkQZUBb2FAVwMCedswcGjKACGXJDUMMHNlcXVlbmNlciBrZXkgbXVzdCBiZSAzMy1ieXRlIGNvbXByZXNzZWQgRUNQb2ludOAAJohxAEBKaRBR0EV4ShAuBCIISgH/ADIGAf8AkUppEVHQRXgYqUoQLgQiCEoB/wAyBgH/AJFKaRJR0EV4IKlKEC4EIghKAf8AMgYB/wCRSmkTUdBFeAAYqUoQLgQiCEoB/wAyBgH/AJFKaRRR0EUQciJuaGrOSmkVap5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JFagAhtSSQaSICQFcEA3l4NDdwaDVRyf//cWkLlyYFECINaUrYJgZFECIE2yFyanqec2sQtiYKaDUk2f//IglraDUEyv//QFcDAgAZiHAARUpoEFHQRXgRaDU+0f//edswcRByIm5pas5KaBVqnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfckVqABS1JJBoIgJAVwAEAFd7enl4NBFTNY3J//96eXg1MP3//0BXBQN52zBwaMoAIZckNQwwc2VxdWVuY2VyIGtleSBtdXN0IGJlIDMzLWJ5dGUgY29tcHJlc3NlZCBFQ1BvaW504HpK2SgkBkUJIgbKABSzJAUJIgZ6ELOqJB4MGWludmFsaWQgc2VxdWVuY2VyIGFkZHJlc3PgXw3KFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfACGeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnwAUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+IcRByEHMicF8Na85KaWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yUdBFa0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NFa18NyrUkjXhqaTUWz///ahSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pyRRBzIm9oa85KaWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yUdBFa0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NFawAhtSSPetswcxB0Im9rbM5KaWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yUdBFbEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3RFbAAUtSSPaSICQFcAAjV7xf//Qfgn7IwkEwwObm90IGF1dGhvcml6ZWTgNcfF//+qJBYMEWdvdmVybmFuY2UgbG9ja2Vk4Hl4NANAVwMCeXg16/r//3BoNWjF//9xaQuYJB0MGHNlcXVlbmNlciBub3QgcmVnaXN0ZXJlZOBpStgkCUrKABQoAzpyaDUr1f//D2p4NdL7//95eBLADBVTZXF1ZW5jZXJVbnJlZ2lzdGVyZWRBlQFvYUBXAAMAWHp5eDQNUzULxv//eXg0gEBXBAJ52zBwaMoAIZckNQwwc2VxdWVuY2VyIGtleSBtdXN0IGJlIDMzLWJ5dGUgY29tcHJlc3NlZCBFQ1BvaW504F8OyhSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnwAhnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+IcRByEHMicF8Oa85KaWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yUdBFa0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NFa18OyrUkjXhqaTX+y///ahSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pyRRBzIm9oa85KaWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yUdBFa0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NFawAhtSSPaSICQFcAAnl4NY/4//81DsP//wuYIgJAVwECeBCXJgUIIgV5C5cmBQgiBnnKEJcmBQkiVxBwIkp5aM54NVz4//8128L//wuXJgUJIj5oSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcEVoecq1JLQIIgJAVwECeXg1Cfj//zWIwv//cGgLlyYaDBQAAAAAAAAAAAAAAAAAAAAAAAAAACIOaErYJAlKygAUKAM6IgJAVwQDeBC3JCEMHGNoYWluSWQgMCBpcyByZXNlcnZlZCBmb3IgTDHgeUrZKCQGRQkiBsoAFLMkBQkiBnkQs6okFgwRaW52YWxpZCBzZXF1ZW5jZXLgehC3JBwMF2Ftb3VudCBtdXN0IGJlIHBvc2l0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GWNvbnRyYWN0IGxhY2tzIEdBUyBlc2Nyb3fganqfdGwQlyYKaDWxyv//IglsaDWRu///Qdv+qHR7egtUNwEAJBgME0dBUyB0cmFuc2ZlciBmYWlsZWTge3p5eBTADAtCb25kU2xhc2hlZEGVAW9hQFcABQBWfHt6eXg0ElM1crv//3t6eXg1e/7//0BXBgR4ELckIQwcY2hhaW5JZCAwIGlzIHJlc2VydmVkIGZvciBMMeB5StkoJAZFCSIGygAUsyQFCSIGeRCzqiQWDBFpbnZhbGlkIHNlcXVlbmNlcuB7StkoJAZFCSIGygAUsyQFCSIGexCzqiQWDBFpbnZhbGlkIHJlY2lwaWVudOB6ELckHAwXYW1vdW50IG11c3QgYmUgcG9zaXRpdmXgejVA4///cF8PyhSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAnwAUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ8AFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfaMqeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4hxEHIQcyJwXw9rzkppakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JR0EVrSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VrXw/KtSSNeGppNWjA//9qFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnJFedswcxB0Im9rbM5KaWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yUdBFbEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3RFbAAUtSSPe9swdBB1Im9sbc5KaWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yUdBFbUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3VFbQAUtSSPaWpoykoQLgQiDkoD/////wAAAAAyDAP/////AAAAAJFTNRi///9qFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnJFEHUib2htzkppakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JR0EVtSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfdUVtaMq1JI9pIgJAVwECeXg1B/b//zUotv//cGgLlyYFECINaErYJgZFECIE2yEiAkBXAgJ5eDTVcDWy+f//cWhpuCICQFcAATW+tf//Qfgn7IwkEwwObm90IGF1dGhvcml6ZWTgNQq2//+qJBYMEWdvdmVybmFuY2UgbG9ja2Vk4Hg0A0BXAAF4ELgkIgwdbWluIGJvbmQgbXVzdCBiZSBub24tbmVnYXRpdmXgeAwBQ9swNWq2//9AVwACAF15eDQMUzWKtv//eDS8QFcEAXgQuCQiDB1taW4gYm9uZCBtdXN0IGJlIG5vbi1uZWdhdGl2ZeB4EJcmBhCIIgh4Nc3e//9wXxDKFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfaMqeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4hxEHIQcyJwXxBrzkppakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JR0EVrSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VrXxDKtSSNaWpoykoQLgQiDkoD/////wAAAAAyDAP/////AAAAAJFTNWm8//9qFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfSnJFEHMib2hrzkppakqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3JR0EVrSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc0VraMq1JI9pIgJAVhEMGW5lbzQtZ292OnNldEltbXV0YWJsZUZsYWfbMGUMGG5lbzQtZ292OmFwcHJvdmVWZXJpZmllctswYQwXbmVvNC1nb3Y6cmV2b2tlVmVyaWZpZXLbMGIMFm5lbzQtZ292OmFwcHJvdmVCcmlkZ2XbMGMMFW5lbzQtZ292OnJldm9rZUJyaWRnZdswZAwabmVvNC1nb3Y6c2V0VXBncmFkZVdpbmRvd3PbMGAMGW5lbzQtZ292OnNldEFkbWlzc2lvbk1vZGXbMGYMGW5lbzQtZ292OnJvdGF0ZUNvdW5jaWw6djHbMGcHDBBuZW80LWdvdjp1bnBhdXNl2zBnCQwVbmVvNC1nb3Y6dW5wYXVzZUNoYWlu2zBnCgwXbmVvNC1nb3Y6c2xhc2hTZXF1ZW5jZXLbMGcPDBpuZW80LWdvdjpyZWdpc3RlclNlcXVlbmNlctswZw0MHG5lbzQtZ292OnVucmVnaXN0ZXJTZXF1ZW5jZXLbMGcODBNuZW80LWdvdjpzZXRNaW5Cb25k2zBnEAwcbmVvNC1nb3Y6c2V0RW1lcmdlbmN5Q291bmNpbNswZwgMF25lbzQtZ292OnJlZ2lzdGVyVGFyZ2V02zBnCwwZbmVvNC1nb3Y6dW5yZWdpc3RlclRhcmdldNswZwxAcTc9JQ==").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Events

    public delegate void delAdmissionModeChanged(BigInteger? obj);

    [DisplayName("AdmissionModeChanged")]
    public event delAdmissionModeChanged? OnAdmissionModeChanged;

    public delegate void delBondDeposited(BigInteger? arg1, UInt160? arg2, BigInteger? arg3);

    [DisplayName("BondDeposited")]
    public event delBondDeposited? OnBondDeposited;

    public delegate void delBondSlashed(BigInteger? arg1, UInt160? arg2, BigInteger? arg3, UInt160? arg4);

    [DisplayName("BondSlashed")]
    public event delBondSlashed? OnBondSlashed;

    public delegate void delBondWithdrawn(BigInteger? arg1, UInt160? arg2, BigInteger? arg3);

    [DisplayName("BondWithdrawn")]
    public event delBondWithdrawn? OnBondWithdrawn;

    public delegate void delBridgeAdapterApproved(UInt160? obj);

    [DisplayName("BridgeAdapterApproved")]
    public event delBridgeAdapterApproved? OnBridgeAdapterApproved;

    public delegate void delBridgeAdapterRevoked(UInt160? obj);

    [DisplayName("BridgeAdapterRevoked")]
    public event delBridgeAdapterRevoked? OnBridgeAdapterRevoked;

    public delegate void delChainPaused(BigInteger? obj);

    [DisplayName("ChainPaused")]
    public event delChainPaused? OnChainPaused;

    public delegate void delChainUnpaused(BigInteger? obj);

    [DisplayName("ChainUnpaused")]
    public event delChainUnpaused? OnChainUnpaused;

    public delegate void delCouncilRotated(BigInteger? arg1, BigInteger? arg2, BigInteger? arg3, BigInteger? arg4, BigInteger? arg5);

    [DisplayName("CouncilRotated")]
    public event delCouncilRotated? OnCouncilRotated;

    public delegate void delEmergencyCouncilChanged(UInt160? obj);

    [DisplayName("EmergencyCouncilChanged")]
    public event delEmergencyCouncilChanged? OnEmergencyCouncilChanged;

    public delegate void delEmergencyPaused();

    [DisplayName("EmergencyPaused")]
    public event delEmergencyPaused? OnEmergencyPaused;

    public delegate void delEmergencyUnpaused();

    [DisplayName("EmergencyUnpaused")]
    public event delEmergencyUnpaused? OnEmergencyUnpaused;

    public delegate void delGovernanceActionRelayed(UInt160? arg1, BigInteger? arg2);

    [DisplayName("GovernanceActionRelayed")]
    public event delGovernanceActionRelayed? OnGovernanceActionRelayed;

    public delegate void delGovernanceLocked();

    [DisplayName("GovernanceLocked")]
    public event delGovernanceLocked? OnGovernanceLocked;

    public delegate void delGovernanceTargetRegistered(UInt160? obj);

    [DisplayName("GovernanceTargetRegistered")]
    public event delGovernanceTargetRegistered? OnGovernanceTargetRegistered;

    public delegate void delGovernanceTargetUnregistered(UInt160? obj);

    [DisplayName("GovernanceTargetUnregistered")]
    public event delGovernanceTargetUnregistered? OnGovernanceTargetUnregistered;

    public delegate void delImmutableFlagSet(BigInteger? obj);

    [DisplayName("ImmutableFlagSet")]
    public event delImmutableFlagSet? OnImmutableFlagSet;

    public delegate void delOwnerChanged(UInt160? arg1, UInt160? arg2);

    [DisplayName("OwnerChanged")]
    public event delOwnerChanged? OnOwnerChanged;

    public delegate void delProposalApproved(BigInteger? arg1, ECPoint? arg2);

    [DisplayName("ProposalApproved")]
    public event delProposalApproved? OnProposalApproved;

    public delegate void delProposalCreated(BigInteger? arg1, byte[]? arg2);

    [DisplayName("ProposalCreated")]
    public event delProposalCreated? OnProposalCreated;

    public delegate void delProposalExecuted(BigInteger? arg1, BigInteger? arg2);

    [DisplayName("ProposalExecuted")]
    public event delProposalExecuted? OnProposalExecuted;

    public delegate void delProposalVetoed(BigInteger? obj);

    [DisplayName("ProposalVetoed")]
    public event delProposalVetoed? OnProposalVetoed;

    public delegate void delSequencerRegistered(BigInteger? arg1, ECPoint? arg2, UInt160? arg3);

    [DisplayName("SequencerRegistered")]
    public event delSequencerRegistered? OnSequencerRegistered;

    public delegate void delSequencerUnregistered(BigInteger? arg1, ECPoint? arg2);

    [DisplayName("SequencerUnregistered")]
    public event delSequencerUnregistered? OnSequencerUnregistered;

    public delegate void delUpgradeWindowsSet(BigInteger? arg1, BigInteger? arg2, BigInteger? arg3);

    [DisplayName("UpgradeWindowsSet")]
    public event delUpgradeWindowsSet? OnUpgradeWindowsSet;

    public delegate void delVerifierApproved(UInt160? obj);

    [DisplayName("VerifierApproved")]
    public event delVerifierApproved? OnVerifierApproved;

    public delegate void delVerifierRevoked(UInt160? obj);

    [DisplayName("VerifierRevoked")]
    public event delVerifierRevoked? OnVerifierRevoked;

    #endregion

    #region Properties

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract byte[]? BuildUnpauseAction { [DisplayName("buildUnpauseAction")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract BigInteger? AdmissionMode { [DisplayName("getAdmissionMode")] get; [DisplayName("setAdmissionMode")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract BigInteger? CouncilCount { [DisplayName("getCouncilCount")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract BigInteger? CouncilEpoch { [DisplayName("getCouncilEpoch")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract UInt160? EmergencyCouncil { [DisplayName("getEmergencyCouncil")] get; [DisplayName("setEmergencyCouncil")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract BigInteger? GovernanceTargetCount { [DisplayName("getGovernanceTargetCount")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract BigInteger? MinBond { [DisplayName("getMinBond")] get; [DisplayName("setMinBond")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract UInt160? Owner { [DisplayName("getOwner")] get; [DisplayName("setOwner")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract BigInteger? Threshold { [DisplayName("getThreshold")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract BigInteger? TimelockSeconds { [DisplayName("getTimelockSeconds")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract BigInteger? UpgradeCooldownSeconds { [DisplayName("getUpgradeCooldownSeconds")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract BigInteger? UpgradeExecutionWindowSeconds { [DisplayName("getUpgradeExecutionWindowSeconds")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract BigInteger? UpgradeNoticeSeconds { [DisplayName("getUpgradeNoticeSeconds")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract bool? IsGovernanceLocked { [DisplayName("isGovernanceLocked")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract bool? IsPaused { [DisplayName("isPaused")] get; }

    #endregion

    #region Safe methods

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("areSequencersRegistered")]
    public abstract bool? AreSequencersRegistered(BigInteger? chainId, IList<object>? sequencerKeys);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildApproveBridgeAdapterAction")]
    public abstract byte[]? BuildApproveBridgeAdapterAction(UInt160? bridge);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildApproveVerifierAction")]
    public abstract byte[]? BuildApproveVerifierAction(UInt160? verifier);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildRegisterGovernanceTargetAction")]
    public abstract byte[]? BuildRegisterGovernanceTargetAction(UInt160? target);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildRegisterSequencerAction")]
    public abstract byte[]? BuildRegisterSequencerAction(BigInteger? chainId, ECPoint? sequencerKey, UInt160? sequencerAddress);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildRevokeBridgeAdapterAction")]
    public abstract byte[]? BuildRevokeBridgeAdapterAction(UInt160? bridge);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildRevokeVerifierAction")]
    public abstract byte[]? BuildRevokeVerifierAction(UInt160? verifier);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildRotateCouncilAction")]
    public abstract byte[]? BuildRotateCouncilAction(IList<object>? newMembers, BigInteger? newThreshold);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetAdmissionModeAction")]
    public abstract byte[]? BuildSetAdmissionModeAction(BigInteger? mode);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetEmergencyCouncilAction")]
    public abstract byte[]? BuildSetEmergencyCouncilAction(UInt160? council);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetImmutableFlagAction")]
    public abstract byte[]? BuildSetImmutableFlagAction(BigInteger? flagId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetMinBondAction")]
    public abstract byte[]? BuildSetMinBondAction(BigInteger? minBond);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetUpgradeWindowsAction")]
    public abstract byte[]? BuildSetUpgradeWindowsAction(BigInteger? noticeSeconds, BigInteger? executionWindowSeconds, BigInteger? cooldownSeconds);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSlashSequencerAction")]
    public abstract byte[]? BuildSlashSequencerAction(BigInteger? chainId, UInt160? sequencer, BigInteger? amount, UInt160? recipient);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildUnpauseChainAction")]
    public abstract byte[]? BuildUnpauseChainAction(BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildUnregisterGovernanceTargetAction")]
    public abstract byte[]? BuildUnregisterGovernanceTargetAction(BigInteger? targetIndex);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildUnregisterSequencerAction")]
    public abstract byte[]? BuildUnregisterSequencerAction(BigInteger? chainId, ECPoint? sequencerKey);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getApprovalCount")]
    public abstract BigInteger? GetApprovalCount(BigInteger? proposalId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getApprovedAt")]
    public abstract BigInteger? GetApprovedAt(BigInteger? proposalId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getGovernanceTarget")]
    public abstract UInt160? GetGovernanceTarget(BigInteger? index);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getProposal")]
    public abstract byte[]? GetProposal(BigInteger? proposalId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getProposalEpoch")]
    public abstract BigInteger? GetProposalEpoch(BigInteger? proposalId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getProposalExecutedAt")]
    public abstract BigInteger? GetProposalExecutedAt(BigInteger? proposalId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getProposalStage")]
    public abstract BigInteger? GetProposalStage(BigInteger? proposalId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getSequencerAddress")]
    public abstract UInt160? GetSequencerAddress(BigInteger? chainId, ECPoint? sequencerKey);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getSequencerBond")]
    public abstract BigInteger? GetSequencerBond(BigInteger? chainId, UInt160? sequencer);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("hasMinBond")]
    public abstract bool? HasMinBond(BigInteger? chainId, UInt160? sequencer);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isApprovedAndTimelocked")]
    public abstract bool? IsApprovedAndTimelocked(BigInteger? proposalId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isApprovedBridgeAdapter")]
    public abstract bool? IsApprovedBridgeAdapter(UInt160? bridge);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isApprovedVerifier")]
    public abstract bool? IsApprovedVerifier(UInt160? verifier);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isChainPaused")]
    public abstract bool? IsChainPaused(BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isCouncilMember")]
    public abstract bool? IsCouncilMember(ECPoint? memberKey);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isGovernanceTargetEnabled")]
    public abstract bool? IsGovernanceTargetEnabled(BigInteger? index);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isImmutable")]
    public abstract bool? IsImmutable(BigInteger? flagId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isInExecutionWindow")]
    public abstract bool? IsInExecutionWindow(BigInteger? proposalId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isSequencerRegistered")]
    public abstract bool? IsSequencerRegistered(BigInteger? chainId, ECPoint? sequencerKey);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isVetoed")]
    public abstract bool? IsVetoed(BigInteger? proposalId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("matchesProposalPayload")]
    public abstract bool? MatchesProposalPayload(BigInteger? proposalId, byte[]? expectedAction);

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("approve")]
    public abstract BigInteger? Approve(BigInteger? proposalId, ECPoint? memberKey);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("approveBridgeAdapter")]
    public abstract void ApproveBridgeAdapter(UInt160? bridge);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("approveBridgeAdapterViaProposal")]
    public abstract void ApproveBridgeAdapterViaProposal(UInt160? bridge, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("approveVerifier")]
    public abstract void ApproveVerifier(UInt160? verifier);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("approveVerifierViaProposal")]
    public abstract void ApproveVerifierViaProposal(UInt160? verifier, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("cancelProposal")]
    public abstract void CancelProposal(BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("createProposal")]
    public abstract BigInteger? CreateProposal(ECPoint? signer, byte[]? payload);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("depositBond")]
    public abstract void DepositBond(BigInteger? chainId, UInt160? sequencer, BigInteger? amount);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("lockGovernance")]
    public abstract void LockGovernance();

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("markProposalExecuted")]
    public abstract void MarkProposalExecuted(BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("onNEP17Payment")]
    public abstract void OnNEP17Payment(UInt160? from, BigInteger? amount, object? data = null);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("pause")]
    public abstract void Pause();

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("pauseChain")]
    public abstract void PauseChain(BigInteger? chainId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("registerGovernanceTarget")]
    public abstract void RegisterGovernanceTarget(UInt160? target);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("registerGovernanceTargetViaProposal")]
    public abstract void RegisterGovernanceTargetViaProposal(UInt160? target, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("registerSequencer")]
    public abstract void RegisterSequencer(BigInteger? chainId, ECPoint? sequencerKey, UInt160? sequencerAddress);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("registerSequencerViaProposal")]
    public abstract void RegisterSequencerViaProposal(BigInteger? chainId, ECPoint? sequencerKey, UInt160? sequencerAddress, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("relayGovernanceAction")]
    public abstract void RelayGovernanceAction(BigInteger? targetIndex, byte[]? action, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("revokeBridgeAdapter")]
    public abstract void RevokeBridgeAdapter(UInt160? bridge);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("revokeBridgeAdapterViaProposal")]
    public abstract void RevokeBridgeAdapterViaProposal(UInt160? bridge, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("revokeVerifier")]
    public abstract void RevokeVerifier(UInt160? verifier);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("revokeVerifierViaProposal")]
    public abstract void RevokeVerifierViaProposal(UInt160? verifier, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("rotateCouncil")]
    public abstract void RotateCouncil(IList<object>? oldMembers, IList<object>? newMembers, BigInteger? newThreshold, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("setAdmissionModeViaProposal")]
    public abstract void SetAdmissionModeViaProposal(BigInteger? mode, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("setEmergencyCouncilViaProposal")]
    public abstract void SetEmergencyCouncilViaProposal(UInt160? council, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("setImmutableFlag")]
    public abstract void SetImmutableFlag(BigInteger? flagId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("setImmutableFlagViaProposal")]
    public abstract void SetImmutableFlagViaProposal(BigInteger? flagId, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("setMinBondViaProposal")]
    public abstract void SetMinBondViaProposal(BigInteger? minBond, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("setUpgradeWindows")]
    public abstract void SetUpgradeWindows(BigInteger? noticeSeconds, BigInteger? executionWindowSeconds, BigInteger? cooldownSeconds);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("setUpgradeWindowsViaProposal")]
    public abstract void SetUpgradeWindowsViaProposal(BigInteger? noticeSeconds, BigInteger? executionWindowSeconds, BigInteger? cooldownSeconds, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("slashSequencer")]
    public abstract void SlashSequencer(BigInteger? chainId, UInt160? sequencer, BigInteger? amount, UInt160? recipient);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("slashSequencerViaProposal")]
    public abstract void SlashSequencerViaProposal(BigInteger? chainId, UInt160? sequencer, BigInteger? amount, UInt160? recipient, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("unpause")]
    public abstract void Unpause();

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("unpauseChain")]
    public abstract void UnpauseChain(BigInteger? chainId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("unpauseChainViaProposal")]
    public abstract void UnpauseChainViaProposal(BigInteger? chainId, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("unpauseViaProposal")]
    public abstract void UnpauseViaProposal(BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("unregisterGovernanceTarget")]
    public abstract void UnregisterGovernanceTarget(BigInteger? targetIndex);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("unregisterGovernanceTargetViaProposal")]
    public abstract void UnregisterGovernanceTargetViaProposal(BigInteger? targetIndex, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("unregisterSequencer")]
    public abstract void UnregisterSequencer(BigInteger? chainId, ECPoint? sequencerKey);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("unregisterSequencerViaProposal")]
    public abstract void UnregisterSequencerViaProposal(BigInteger? chainId, ECPoint? sequencerKey, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("withdrawBond")]
    public abstract bool? WithdrawBond(BigInteger? chainId, UInt160? sequencer, BigInteger? amount);

    #endregion
}
