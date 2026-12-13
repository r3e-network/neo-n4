using Neo.Cryptography.ECC;
using Neo.Extensions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;

#pragma warning disable CS0067

namespace Neo.SmartContract.Testing;

public abstract class NeoHubSharedBridge(Neo.SmartContract.Testing.SmartContractInitialize initialize) : Neo.SmartContract.Testing.SmartContract(initialize), IContractInfo
{
    #region Compiled data

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""NeoHub.SharedBridge"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""_deploy"",""parameters"":[{""name"":""data"",""type"":""Any""},{""name"":""update"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":0,""safe"":false},{""name"":""deposit"",""parameters"":[{""name"":""asset"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""},{""name"":""targetChainId"",""type"":""Integer""},{""name"":""l2Recipient"",""type"":""Hash160""}],""returntype"":""Integer"",""offset"":6430,""safe"":false},{""name"":""onNEP17Payment"",""parameters"":[{""name"":""from"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""},{""name"":""data"",""type"":""Any""}],""returntype"":""Void"",""offset"":7727,""safe"":false},{""name"":""getDeposit"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":7884,""safe"":true},{""name"":""finalizeWithdrawal"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""withdrawalLeafHash"",""type"":""Hash256""},{""name"":""emittingContract"",""type"":""Hash160""},{""name"":""l2Sender"",""type"":""Hash160""},{""name"":""l2Asset"",""type"":""Hash160""},{""name"":""withdrawalNonce"",""type"":""Integer""},{""name"":""asset"",""type"":""Hash160""},{""name"":""recipient"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":7914,""safe"":false},{""name"":""finalizeWithdrawalAt"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""withdrawalLeafHash"",""type"":""Hash256""},{""name"":""emittingContract"",""type"":""Hash160""},{""name"":""l2Sender"",""type"":""Hash160""},{""name"":""l2Asset"",""type"":""Hash160""},{""name"":""withdrawalNonce"",""type"":""Integer""},{""name"":""asset"",""type"":""Hash160""},{""name"":""recipient"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":8371,""safe"":false},{""name"":""finalizeWithdrawalWithProof"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""withdrawalLeafHash"",""type"":""Hash256""},{""name"":""siblings"",""type"":""Array""},{""name"":""leafIndex"",""type"":""Integer""},{""name"":""emittingContract"",""type"":""Hash160""},{""name"":""l2Sender"",""type"":""Hash160""},{""name"":""l2Asset"",""type"":""Hash160""},{""name"":""withdrawalNonce"",""type"":""Integer""},{""name"":""asset"",""type"":""Hash160""},{""name"":""recipient"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":8593,""safe"":false},{""name"":""emergencyFinalizeWithdrawalWithProof"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""withdrawalLeafHash"",""type"":""Hash256""},{""name"":""siblings"",""type"":""Array""},{""name"":""leafIndex"",""type"":""Integer""},{""name"":""emittingContract"",""type"":""Hash160""},{""name"":""l2Sender"",""type"":""Hash160""},{""name"":""l2Asset"",""type"":""Hash160""},{""name"":""withdrawalNonce"",""type"":""Integer""},{""name"":""asset"",""type"":""Hash160""},{""name"":""recipient"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":8839,""safe"":false},{""name"":""getLockedBalance"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""asset"",""type"":""Hash160""}],""returntype"":""Integer"",""offset"":9107,""safe"":true},{""name"":""migrateLockedBalance"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""asset"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":9145,""safe"":false},{""name"":""sealLockedBalanceMigration"",""parameters"":[],""returntype"":""Void"",""offset"":9477,""safe"":false},{""name"":""isLockedBalanceMigrationSealed"",""parameters"":[],""returntype"":""Boolean"",""offset"":9445,""safe"":true},{""name"":""sendMessage"",""parameters"":[{""name"":""targetChainId"",""type"":""Integer""},{""name"":""targetContract"",""type"":""Hash160""},{""name"":""messagePayload"",""type"":""ByteArray""}],""returntype"":""Integer"",""offset"":9603,""safe"":false},{""name"":""getL1ToL2Nonce"",""parameters"":[{""name"":""targetChainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":9972,""safe"":true},{""name"":""getL1ToL2Message"",""parameters"":[{""name"":""targetChainId"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":10032,""safe"":true},{""name"":""finalizeL2ToL1Message"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""encodedMessage"",""type"":""ByteArray""},{""name"":""siblings"",""type"":""Array""},{""name"":""leafIndex"",""type"":""Integer""}],""returntype"":""Void"",""offset"":10062,""safe"":false},{""name"":""publishMessageRoots"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""l2ToL1Root"",""type"":""Hash256""},{""name"":""l2ToL2Root"",""type"":""Hash256""}],""returntype"":""Void"",""offset"":10968,""safe"":false},{""name"":""getL2ToL1MessageRoot"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":11173,""safe"":true},{""name"":""getL2ToL2MessageRoot"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":11280,""safe"":true},{""name"":""isL2ToL1MessageConsumed"",""parameters"":[{""name"":""messageHash"",""type"":""Hash256""}],""returntype"":""Boolean"",""offset"":11352,""safe"":true},{""name"":""getOwner"",""parameters"":[],""returntype"":""Hash160"",""offset"":9387,""safe"":true},{""name"":""setOwner"",""parameters"":[{""name"":""newOwner"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":11371,""safe"":false},{""name"":""isGovernanceLocked"",""parameters"":[],""returntype"":""Boolean"",""offset"":11514,""safe"":true},{""name"":""lockGovernance"",""parameters"":[{""name"":""governanceController"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":11546,""safe"":false},{""name"":""getSettlementManager"",""parameters"":[],""returntype"":""Hash160"",""offset"":7377,""safe"":true},{""name"":""executeGovernanceProposal"",""parameters"":[{""name"":""action"",""type"":""ByteArray""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":11825,""safe"":false},{""name"":""buildSetSettlementManagerAction"",""parameters"":[{""name"":""manager"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":13540,""safe"":true},{""name"":""buildSetEmergencyManagerAction"",""parameters"":[{""name"":""manager"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":13796,""safe"":true},{""name"":""buildRegisterMappingAction"",""parameters"":[{""name"":""mappingBytes"",""type"":""ByteArray""}],""returntype"":""ByteArray"",""offset"":13985,""safe"":true},{""name"":""buildSetMappingActiveAction"",""parameters"":[{""name"":""l1Asset"",""type"":""Hash160""},{""name"":""chainId"",""type"":""Integer""},{""name"":""active"",""type"":""Boolean""}],""returntype"":""ByteArray"",""offset"":14994,""safe"":true},{""name"":""buildSetGovernanceControllerAction"",""parameters"":[{""name"":""controller"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":15506,""safe"":true},{""name"":""setSettlementManager"",""parameters"":[{""name"":""settlementManager"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":15752,""safe"":false},{""name"":""getTokenRegistry"",""parameters"":[],""returntype"":""Hash160"",""offset"":15884,""safe"":true},{""name"":""setTokenRegistry"",""parameters"":[{""name"":""tokenRegistry"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":15965,""safe"":false},{""name"":""getEmergencyManager"",""parameters"":[],""returntype"":""Hash160"",""offset"":7217,""safe"":true},{""name"":""setEmergencyManager"",""parameters"":[{""name"":""emergencyManager"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":16009,""safe"":false},{""name"":""registerMapping"",""parameters"":[{""name"":""mappingBytes"",""type"":""ByteArray""}],""returntype"":""Void"",""offset"":16146,""safe"":false},{""name"":""setActive"",""parameters"":[{""name"":""l1Asset"",""type"":""Hash160""},{""name"":""chainId"",""type"":""Integer""},{""name"":""active"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":16191,""safe"":false},{""name"":""getMapping"",""parameters"":[{""name"":""l1Asset"",""type"":""Hash160""},{""name"":""chainId"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":16232,""safe"":true},{""name"":""getL2Asset"",""parameters"":[{""name"":""l1Asset"",""type"":""Hash160""},{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Hash160"",""offset"":596,""safe"":true},{""name"":""isActive"",""parameters"":[{""name"":""l1Asset"",""type"":""Hash160""},{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":16262,""safe"":true},{""name"":""getL1Decimals"",""parameters"":[{""name"":""l1Asset"",""type"":""Hash160""},{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":16297,""safe"":true},{""name"":""getL1Asset"",""parameters"":[{""name"":""l2Asset"",""type"":""Hash160""},{""name"":""sourceChainId"",""type"":""Integer""}],""returntype"":""Hash160"",""offset"":16330,""safe"":true},{""name"":""getDepositNonce"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":16390,""safe"":true},{""name"":""isWithdrawalConsumed"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""leafHash"",""type"":""Hash256""}],""returntype"":""Boolean"",""offset"":16450,""safe"":true},{""name"":""getL2Decimals"",""parameters"":[{""name"":""l1Asset"",""type"":""Hash160""},{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":16470,""safe"":true},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":16503,""safe"":false}],""events"":[{""name"":""DepositEnqueued"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash160""},{""name"":""arg4"",""type"":""Hash160""},{""name"":""arg5"",""type"":""Integer""}]},{""name"":""WithdrawalFinalized"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash160""},{""name"":""arg3"",""type"":""Hash160""},{""name"":""arg4"",""type"":""Integer""}]},{""name"":""MappingRegistered"",""parameters"":[{""name"":""arg1"",""type"":""Hash160""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash160""}]},{""name"":""MappingActiveChanged"",""parameters"":[{""name"":""arg1"",""type"":""Hash160""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Boolean""}]},{""name"":""L1ToL2Enqueued"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash160""},{""name"":""arg4"",""type"":""Hash160""}]},{""name"":""L2ToL1Consumed"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash256""}]},{""name"":""MessageRootsPublished"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash256""},{""name"":""arg4"",""type"":""Hash256""}]},{""name"":""OwnerChanged"",""parameters"":[{""name"":""arg1"",""type"":""Hash160""},{""name"":""arg2"",""type"":""Hash160""}]},{""name"":""EmergencyManagerChanged"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]},{""name"":""LockedBalanceMigrated"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash160""},{""name"":""arg3"",""type"":""Integer""}]},{""name"":""LockedBalanceMigrationSealed"",""parameters"":[]},{""name"":""GovernanceLocked"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]},{""name"":""SettlementManagerChanged"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]}]},""permissions"":[{""contract"":""*"",""methods"":""*""}],""trusts"":[],""extra"":{""Author"":""R3E Network"",""Description"":""Canonical asset escrow \u002B L1\u2194L2 transfer \u002B message router for Neo Elastic Network."",""Version"":""0.3.0"",""Sourcecode"":""https://github.com/r3e-network/neo-n4/tree/master/contracts/NeoHub.SharedBridge"",""nef"":{""optimization"":""Basic""}}}");

    /// <summary>
    /// Optimization: "Basic"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM05lby5Db21waWxlci5DU2hhcnAgMy45LjErODIxMTdjNDc5OWZkZTYzZThjMjMwZTllOTY5NmI2NmQ3OTQuLi4AAAEb9XWrEYlohBNhCjWhKIbN4LZscgZzaGEyNTYBAAEPAAD9LEFXAwJ5JgQiaXhwaBDOcWlK2SgkBkUJIgbKABSzJAUJIgZpELOqJBIMDWludmFsaWQgb3duZXLgaQwB/9swNERoyhG3Jg5oEc5yagwB/dswNDJoyhK3Jg5oEs5yagwB/tswNCAMAQHbMAwBBtswNDBAStkoJAZFCSIGygAUs0AQs0BXAAJ5eEGb9mfOQeY/GIRAQeY/GIRAQZv2Z85AVwACeXhBm/ZnzkHmPxiEQEHmPxiEQFcABHgQtyQhDBxjaGFpbklkIDAgaXMgcmVzZXJ2ZWQgZm9yIEwx4HlK2SgkBkUJIgbKABSzJAUJIgZ5ELOqJBIMDWludmFsaWQgYXNzZXTgekrZKCQGRQkiBsoAFLMkBQkiBnoQs6okFgwRaW52YWxpZCByZWNpcGllbnTgexC3JBwMF2Ftb3VudCBtdXN0IGJlIHBvc2l0aXZl4EBXAgl6StkoJAZFCSIGygAUsyQFCSIGehCzqiQeDBlpbnZhbGlkIGVtaXR0aW5nIGNvbnRyYWN04HtK2SgkBkUJIgbKABSzJAUJIgZ7ELOqJBUMEGludmFsaWQgbDJTZW5kZXLgfErZKCQGRQkiBsoAFLMkBQkiBnwQs6okFAwPaW52YWxpZCBsMkFzc2V04Hh+NHNwaHyXJC0MKGwyQXNzZXQgbWlzbWF0Y2ggd2l0aCByZWdpc3RlcmVkIG1hcHBpbmfgfwh/B359fHt6eDU0AgAAcWl5lyQsDCdsZWFmIGhhc2ggbWlzbWF0Y2ggd2l0aCBzdXBwbGllZCBmaWVsZHPgQFcBAnl4NEQ0LXBoC5gmDgAYaNswNTQBAAAiGgwUAAAAAAAAAAAAAAAAAAAAAAAAAAAiAkBXAAF4QZv2Z85Bkl3oMUBBkl3oMUBXAQIAGYhwIEpoEFHQRXgRaDRteUoQLgQiCEoB/wAyBgH/AJFKaAAVUdBFeRipShAuBCIISgH/ADIGAf8AkUpoABZR0EV5IKlKEC4EIghKAf8AMgYB/wCRSmgAF1HQRXkAGKlKEC4EIghKAf8AMgYB/wCRSmgAGFHQRWgiAkBXAgN62zBwEHEibmhpzkp4eWmeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRWlKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRWkAFLUkkEDbMEBXAgIAFIhwEHEibnh5aZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfzkpoaVHQRWlKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRWkAFLUkkGjbKErYJAlKygAUKAM6IgJA2yhK2CQJSsoAFCgDOkDbMEAMFAAAAAAAAAAAAAAAAAAAAAAAAAAAQFcHCH8HNU8FAABwAHRoyp5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcWmIchBzeEoQLgQiCEoB/wAyBgH/AJFKamtKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zUdBFeBipShAuBCIISgH/ADIGAf8AkUpqa0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NR0EV4IKlKEC4EIghKAf8AMgYB/wCRSmprSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc1HQRXgAGKlKEC4EIghKAf8AMgYB/wCRSmprSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc1HQRQAUa0pgannbMDWpBAAAABRYSmBqetswNZsEAAAAFFhKYGp72zA1jQQAAHxKEC4EIghKAf8AMgYB/wCRSmpYSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfYFHQRXwYqUoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFfCCpShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EV8ABipShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EV8ACCpShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EV8ACipShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EV8ADCpShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EV8ADipShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EUAFFhKYGp92zA1LAIAAAAUWEpgan7bMDUeAgAAaMp0bEoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFbBipShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EVsIKlKEC4EIghKAf8AMgYB/wCRSmpYSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfYFHQRWwAGKlKEC4EIghKAf8AMgYB/wCRSmpYSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfYFHQRWxYSmBqaDXpAAAAatsoNwAAdW03AAB2bkrYJAlKygAgKAM6IgJAVwMBeNswcGjKEbckBQkiOGhoyhGfSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn84QlyZ/aMoRn0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+IcRByIj5oas5KaWpR0EVqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfckVqacq1JMBpIgVoIgJAVwEEEHAibnhozkp5WGieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRWhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9wRWh7tSSRWHueSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pgRUA3AABA2yhAVwMBeDRrcGg1Xff//3FpC5cmBREiUmlK2CYGRRAiBNshShAEAAAAAAAAAAABAAAAAAAAALskAzoRnkoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRcmpoNHxqIgJAVwABeBE0A0BXAAIViEoQeNBKEXlKEC4EIghKAf8AMgYB/wCR0EoSeRipShAuBCIISgH/ADIGAf8AkdBKE3kgqUoQLgQiCEoB/wAyBgH/AJHQShR5ABipShAuBCIISgH/ADIGAf8AkdAiAkBK2CYGRRAiBNshQFcAAnl4QZv2Z85B5j8YhEBB5j8YhEBXAwF4NGtwaDVi9v//cWkLlyYFESJSaUrYJgZFECIE2yFKEAQAAAAAAAAAAAEAAAAAAAAAuyQDOhGeShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJFyamg0gWoiAkBXAAF4ACA1B////0BXAAJ5eAAhNANAVwIDHYhweEpoEFHQRXlKEC4EIghKAf8AMgYB/wCRSmgRUdBFeRipShAuBCIISgH/ADIGAf8AkUpoElHQRXkgqUoQLgQiCEoB/wAyBgH/AJFKaBNR0EV5ABipShAuBCIISgH/ADIGAf8AkUpoFFHQRRBxI7UAAAB6GGmgSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn6kB/wCRShAuBCIISgH/ADIGAf8AkUpoFWmeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRWlKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRWkYtSVN////aCICQFcAAnl4ACI1xv7//0BXAAJ5eAAjNbn+//9AVwABeNswACQ0A0BXAgIRecqeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4hweEpoEFHQRRBxIm55ac5KaBFpnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVpecq1JJBoIgJA2zBAVwECABmIcAARSmgQUdBFeBFoNVP0//95ABVoNAZoIgJAVwADekoQLgQiCEoB/wAyBgH/AJFKeHlR0EV6GKlKEC4EIghKAf8AMgYB/wCRSnh5EZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFeiCpShAuBCIISgH/ADIGAf8AkUp4eRKeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRXoAGKlKEC4EIghKAf8AMgYB/wCRSnh5E55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFQFcAAnl4EjXP/P//QFcDAgAliHATSmgQUdBFeEoQLgQiCEoB/wAyBgH/AJFKaBFR0EV4GKlKEC4EIghKAf8AMgYB/wCRSmgSUdBFeCCpShAuBCIISgH/ADIGAf8AkUpoE1HQRXgAGKlKEC4EIghKAf8AMgYB/wCRSmgUUdBFedswcRByIm5pas5KaBVqnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfckVqACC1JJBoIgJAVwECACmIcBRKaBBR0EV4EWg1QfL//3kAFWg1OPL//2giAkBXAQIAGYhwFUpoEFHQRXhKEC4EIghKAf8AMgYB/wCRSmgRUdBFeBipShAuBCIISgH/ADIGAf8AkUpoElHQRXggqUoQLgQiCEoB/wAyBgH/AJFKaBNR0EV4ABipShAuBCIISgH/ADIGAf8AkUpoFFHQRXkVaDW78f//aCICQFcCBQA9fMqeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4hwEBBoNTP9//94FGg1K/3//3sYaDRVeiBoNWLx//95ACRoNVnx//8SSmgAOFHQRWgAOXzKShAuBCIOSgP/////AAAAADIMA/////8AAAAAkVM15vz//wA9cXzKaUpgaHw1b/j//2giAkBXAQMQcCOxAAAAehhooEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+pShAuBCIISgH/ADIGAf8AkUp4eWieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRWhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9wRWgYtSVR////QFcFBXk12vb//3AASGjKnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xaYhyEHMAFGtKYGp42zA1W/f//wAUWEpganrbMDVN9///ABRYSmBqe9swNT/3//98ShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EV8GKlKEC4EIghKAf8AMgYB/wCRSmpYSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfYFHQRXwgqUoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFfAAYqUoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFfAAgqUoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFfAAoqUoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFfAAwqUoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFfAA4qUoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFaMp0bEoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFbBipShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EVsIKlKEC4EIghKAf8AMgYB/wCRSmpYSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfYFHQRWwAGKlKEC4EIghKAf8AMgYB/wCRSmpYSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfYFHQRWxYSmBqaDW38///aiICQFcAAnh5znh5EZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfzhioSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn5J4eRKeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn84gqEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+SeHkTnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ/OABioSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn5JKEC4EIg5KA/////8AAAAAMgwD/////wAAAACRQFcCAhBwEHEj+gAAAGh4eWmeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn84YaaBKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfqEoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRkkoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRSnBFaUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FFaRi1JQj///9oIgJAVwgEehC3JCcMInRhcmdldENoYWluSWQgMCBpcyByZXNlcnZlZCBmb3IgTDHgejWmAgAAqiQcDBduZXR3b3JrIG9yIGNoYWluIHBhdXNlZOB6NQIDAAB4StkoJAZFCSIGygAUsyQFCSIGeBCzqiQSDA1pbnZhbGlkIGFzc2V04HkQtyQcDBdhbW91bnQgbXVzdCBiZSBwb3NpdGl2ZeB7StkoJAZFCSIGygAUsyQFCSIGexCzqiQWDBFpbnZhbGlkIHJlY2lwaWVudOB6eDWy6P//NZjo//9waAuYJCYMIWFzc2V0IG5vdCBtYXBwZWQgZm9yIHRhcmdldCBjaGFpbuBo2zBxABhpNXbp//9yakrZKCQGRQkiBsoAFLMkBQkiBmoQs6okJgwhYXNzZXQgbm90IG1hcHBlZCBmb3IgdGFyZ2V0IGNoYWlu4GkAMc4RlyQbDBZhc3NldCBtYXBwaW5nIGluYWN0aXZl4GkAMM5pAC/OeTV4AgAAQS1RCDATznNrStkoJAZFCSIGygAUsyQFCSIGaxCzqiQfDBppbnZhbGlkIHRyYW5zYWN0aW9uIHNlbmRlcuBrQfgn7IwkKAwjdHJhbnNhY3Rpb24gc2VuZGVyIHdpdG5lc3MgcmVxdWlyZWTgejUe8P//dGxre3l4Nbj3//91bHo1tvT//21QNX7l//9reDWj9f//dm41W+f//wuXJB8MGnRyYW5zZmVyIGFscmVhZHkgaW4gZmxpZ2h04HluNbPw//8LeUHb/qh0axTAHwwIdHJhbnNmZXJ4QWJ9W1J3B28HJBoMFWFzc2V0IHRyYW5zZmVyIGZhaWxlZOBuNfTm//8LlyQuDClkZXBvc2l0IHBheW1lbnQgY2FsbGJhY2sgZGlkIG5vdCBjb21wbGV0ZeB5eHo1MwIAAHl7eGx6FcAMD0RlcG9zaXRFbnF1ZXVlZEGVAW9hbCICQFcBATQ8cGgMFAAAAAAAAAAAAAAAAAAAAAAAAAAAlyYFCSIdeBHAFQwNaXNDaGFpblBhdXNlZGhBYn1bUiICQFcBAAwB/NswNU/m//9waAuXJhoMFAAAAAAAAAAAAAAAAAAAAAAAAAAAIg5oStgkCUrKABQoAzoiAkBBYn1bUkBXAQE0XXBoStkoJAZFCSIGygAUsyQFCSIGaBCzqiZCeBHAFQwIaXNBY3RpdmVoQWJ9W1IkLAwndGFyZ2V0IGNoYWluIGluYWN0aXZlIG9yIG5vdCByZWdpc3RlcmVk4EBXAQAMAf3bMDWv5f//cGgLlyYaDBQAAAAAAAAAAAAAAAAAAAAAAAAAACIOaErYJAlKygAUKAM6IgJAVwIDEQGAAKhweXq3JnMaeXqfSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn6NxeGmiEJckMAwrZGVwb3NpdCBjYW5ub3QgYmUgcmVwcmVzZW50ZWQgZXhhY3RseSBvbiBMMuB4aaFKgEUiP3p5tyY6aBp6eZ9KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfo6FKcEV4aLYkIgwdZGVwb3NpdCBleGNlZWRzIEwyIG1pbnQgbGltaXTgQEEtUQgwQEH4J+yMQEHb/qh0QFcDA3l4Nejy//9waDV95P//cWkLlyYFECINaUrYJgZFECIE2yFyanqeaDXf7f//QFcDA0E5U248cHhoNY/y//9xaTVH5P//cmoLmCQxDCx1bnNvbGljaXRlZCB0cmFuc2ZlciByZWplY3RlZDsgdXNlIGRlcG9zaXQoKeB5akrYJgZFECIE2yGXJCUMIGRlcG9zaXQgdHJhbnNmZXIgYW1vdW50IG1pc21hdGNo4Gk0CUBBOVNuPEBXAAF4QZv2Z85BL1jF7UBBL1jF7UBXAQJ5eDX98P//NbLj//9waAuXJgULIgVo2zAiAkBXAwl/CH8Hfng1wOH//3g1+fz//6okHAwXbmV0d29yayBvciBjaGFpbiBwYXVzZWTgfwh/B359fHt6eXg1KuL//3l4Na3w//9waDVU4///C5ckIAwbd2l0aGRyYXdhbCBhbHJlYWR5IGNvbnN1bWVk4DV2/f//cXl4EsAVDBR2ZXJpZnlXaXRoZHJhd2FsTGVhZmlBYn1bUnJqJCsMJndpdGhkcmF3YWwgbGVhZiBub3QgaW4gZmluYWxpemVkIGJhdGNo4H8Ifwd+eGg0A0BXAQV8enk0YwwBAdsweDXW4P//C3x7Qdv+qHQUwB8MCHRyYW5zZmVyekFifVtScGgkGAwTYXNzZXQgcGF5b3V0IGZhaWxlZOB8e3p5FMAME1dpdGhkcmF3YWxGaW5hbGl6ZWRBlQFvYUBXAwN5eDXF8P//cGg1WuL//3FpC5gkMwwubm8gbG9ja2VkIGJhbGFuY2UgcmVjb3JkZWQgZm9yIGNoYWluIGFuZCBhc3NldOBpStgmBkUQIgTbIXJqergkMAwrd2l0aGRyYXdhbCBleGNlZWRzIGNoYWluJ3MgZXNjcm93ZWQgYmFsYW5jZeBqep9oNVvr//9AVwMKfwl/CH8HeDX23///eDUv+///qiQcDBduZXR3b3JrIG9yIGNoYWluIHBhdXNlZOB/CX8Ifwd+fXx7eng1X+D//3p4NeLu//9waDWJ4f//C5ckIAwbd2l0aGRyYXdhbCBhbHJlYWR5IGNvbnN1bWVk4DWr+///cXp5eBPAFQwWdmVyaWZ5V2l0aGRyYXdhbExlYWZBdGlBYn1bUnJqJDEMLHdpdGhkcmF3YWwgbGVhZiBub3QgaW4gbmFtZWQgZmluYWxpemVkIGJhdGNo4H8Jfwh/B3hoNS7+//9AVwMMfwt/Cn8JeDUY3///eDVR+v//qiQcDBduZXR3b3JrIG9yIGNoYWluIHBhdXNlZOB/C38Kfwl/CH8Hfn16eDV/3///eng1Au7//3BoNang//8LlyQgDBt3aXRoZHJhd2FsIGFscmVhZHkgY29uc3VtZWTgNcv6//9xfHt6eXgVwBUMHXZlcmlmeVdpdGhkcmF3YWxMZWFmV2l0aFByb29maUFifVtScmokPgw5d2l0aGRyYXdhbCBsZWFmIG5vdCBpbiBiYXRjaCdzIE1lcmtsZSByb290IChwcm9vZiBmYWlsZWQp4H8Lfwp/CXhoNTj9//9AVwMMeDVn+f//JDsMNm5ldHdvcmsgb3IgY2hhaW4gbXVzdCBiZSBwYXVzZWQgZm9yIGVtZXJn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").AsSerializable<Neo.SmartContract.NefFile>();

    #endregion

    #region Events

    public delegate void delDepositEnqueued(BigInteger? arg1, BigInteger? arg2, UInt160? arg3, UInt160? arg4, BigInteger? arg5);

    [DisplayName("DepositEnqueued")]
    public event delDepositEnqueued? OnDepositEnqueued;

    public delegate void delEmergencyManagerChanged(UInt160? obj);

    [DisplayName("EmergencyManagerChanged")]
    public event delEmergencyManagerChanged? OnEmergencyManagerChanged;

    public delegate void delGovernanceLocked(UInt160? obj);

    [DisplayName("GovernanceLocked")]
    public event delGovernanceLocked? OnGovernanceLocked;

    public delegate void delL1ToL2Enqueued(BigInteger? arg1, BigInteger? arg2, UInt160? arg3, UInt160? arg4);

    [DisplayName("L1ToL2Enqueued")]
    public event delL1ToL2Enqueued? OnL1ToL2Enqueued;

    public delegate void delL2ToL1Consumed(BigInteger? arg1, UInt256? arg2);

    [DisplayName("L2ToL1Consumed")]
    public event delL2ToL1Consumed? OnL2ToL1Consumed;

    public delegate void delLockedBalanceMigrated(BigInteger? arg1, UInt160? arg2, BigInteger? arg3);

    [DisplayName("LockedBalanceMigrated")]
    public event delLockedBalanceMigrated? OnLockedBalanceMigrated;

    public delegate void delLockedBalanceMigrationSealed();

    [DisplayName("LockedBalanceMigrationSealed")]
    public event delLockedBalanceMigrationSealed? OnLockedBalanceMigrationSealed;

    public delegate void delMappingActiveChanged(UInt160? arg1, BigInteger? arg2, bool? arg3);

    [DisplayName("MappingActiveChanged")]
    public event delMappingActiveChanged? OnMappingActiveChanged;

    public delegate void delMappingRegistered(UInt160? arg1, BigInteger? arg2, UInt160? arg3);

    [DisplayName("MappingRegistered")]
    public event delMappingRegistered? OnMappingRegistered;

    public delegate void delMessageRootsPublished(BigInteger? arg1, BigInteger? arg2, UInt256? arg3, UInt256? arg4);

    [DisplayName("MessageRootsPublished")]
    public event delMessageRootsPublished? OnMessageRootsPublished;

    public delegate void delOwnerChanged(UInt160? arg1, UInt160? arg2);

    [DisplayName("OwnerChanged")]
    public event delOwnerChanged? OnOwnerChanged;

    public delegate void delSettlementManagerChanged(UInt160? obj);

    [DisplayName("SettlementManagerChanged")]
    public event delSettlementManagerChanged? OnSettlementManagerChanged;

    public delegate void delWithdrawalFinalized(BigInteger? arg1, UInt160? arg2, UInt160? arg3, BigInteger? arg4);

    [DisplayName("WithdrawalFinalized")]
    public event delWithdrawalFinalized? OnWithdrawalFinalized;

    #endregion

    #region Properties

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract UInt160? EmergencyManager { [DisplayName("getEmergencyManager")] get; [DisplayName("setEmergencyManager")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract UInt160? Owner { [DisplayName("getOwner")] get; [DisplayName("setOwner")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract UInt160? SettlementManager { [DisplayName("getSettlementManager")] get; [DisplayName("setSettlementManager")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract UInt160? TokenRegistry { [DisplayName("getTokenRegistry")] get; [DisplayName("setTokenRegistry")] set; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract bool? IsGovernanceLocked { [DisplayName("isGovernanceLocked")] get; }

    /// <summary>
    /// Safe property
    /// </summary>
    public abstract bool? IsLockedBalanceMigrationSealed { [DisplayName("isLockedBalanceMigrationSealed")] get; }

    #endregion

    #region Safe methods

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildRegisterMappingAction")]
    public abstract byte[]? BuildRegisterMappingAction(byte[]? mappingBytes);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetEmergencyManagerAction")]
    public abstract byte[]? BuildSetEmergencyManagerAction(UInt160? manager);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetGovernanceControllerAction")]
    public abstract byte[]? BuildSetGovernanceControllerAction(UInt160? controller);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetMappingActiveAction")]
    public abstract byte[]? BuildSetMappingActiveAction(UInt160? l1Asset, BigInteger? chainId, bool? active);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("buildSetSettlementManagerAction")]
    public abstract byte[]? BuildSetSettlementManagerAction(UInt160? manager);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getDeposit")]
    public abstract byte[]? GetDeposit(BigInteger? chainId, BigInteger? nonce);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getDepositNonce")]
    public abstract BigInteger? GetDepositNonce(BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getL1Asset")]
    public abstract UInt160? GetL1Asset(UInt160? l2Asset, BigInteger? sourceChainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getL1Decimals")]
    public abstract BigInteger? GetL1Decimals(UInt160? l1Asset, BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getL1ToL2Message")]
    public abstract byte[]? GetL1ToL2Message(BigInteger? targetChainId, BigInteger? nonce);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getL1ToL2Nonce")]
    public abstract BigInteger? GetL1ToL2Nonce(BigInteger? targetChainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getL2Asset")]
    public abstract UInt160? GetL2Asset(UInt160? l1Asset, BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getL2Decimals")]
    public abstract BigInteger? GetL2Decimals(UInt160? l1Asset, BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getL2ToL1MessageRoot")]
    public abstract UInt256? GetL2ToL1MessageRoot(BigInteger? chainId, BigInteger? batchNumber);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getL2ToL2MessageRoot")]
    public abstract UInt256? GetL2ToL2MessageRoot(BigInteger? chainId, BigInteger? batchNumber);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getLockedBalance")]
    public abstract BigInteger? GetLockedBalance(BigInteger? chainId, UInt160? asset);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("getMapping")]
    public abstract byte[]? GetMapping(UInt160? l1Asset, BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isActive")]
    public abstract bool? IsActive(UInt160? l1Asset, BigInteger? chainId);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isL2ToL1MessageConsumed")]
    public abstract bool? IsL2ToL1MessageConsumed(UInt256? messageHash);

    /// <summary>
    /// Safe method
    /// </summary>
    [DisplayName("isWithdrawalConsumed")]
    public abstract bool? IsWithdrawalConsumed(BigInteger? chainId, UInt256? leafHash);

    #endregion

    #region Unsafe methods

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("deposit")]
    public abstract BigInteger? Deposit(UInt160? asset, BigInteger? amount, BigInteger? targetChainId, UInt160? l2Recipient);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("emergencyFinalizeWithdrawalWithProof")]
    public abstract void EmergencyFinalizeWithdrawalWithProof(BigInteger? chainId, BigInteger? batchNumber, UInt256? withdrawalLeafHash, IList<object>? siblings, BigInteger? leafIndex, UInt160? emittingContract, UInt160? l2Sender, UInt160? l2Asset, BigInteger? withdrawalNonce, UInt160? asset, UInt160? recipient, BigInteger? amount);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("executeGovernanceProposal")]
    public abstract void ExecuteGovernanceProposal(byte[]? action, BigInteger? proposalId);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("finalizeL2ToL1Message")]
    public abstract void FinalizeL2ToL1Message(BigInteger? chainId, BigInteger? batchNumber, byte[]? encodedMessage, IList<object>? siblings, BigInteger? leafIndex);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("finalizeWithdrawal")]
    public abstract void FinalizeWithdrawal(BigInteger? chainId, UInt256? withdrawalLeafHash, UInt160? emittingContract, UInt160? l2Sender, UInt160? l2Asset, BigInteger? withdrawalNonce, UInt160? asset, UInt160? recipient, BigInteger? amount);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("finalizeWithdrawalAt")]
    public abstract void FinalizeWithdrawalAt(BigInteger? chainId, BigInteger? batchNumber, UInt256? withdrawalLeafHash, UInt160? emittingContract, UInt160? l2Sender, UInt160? l2Asset, BigInteger? withdrawalNonce, UInt160? asset, UInt160? recipient, BigInteger? amount);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("finalizeWithdrawalWithProof")]
    public abstract void FinalizeWithdrawalWithProof(BigInteger? chainId, BigInteger? batchNumber, UInt256? withdrawalLeafHash, IList<object>? siblings, BigInteger? leafIndex, UInt160? emittingContract, UInt160? l2Sender, UInt160? l2Asset, BigInteger? withdrawalNonce, UInt160? asset, UInt160? recipient, BigInteger? amount);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("lockGovernance")]
    public abstract void LockGovernance(UInt160? governanceController);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("migrateLockedBalance")]
    public abstract void MigrateLockedBalance(BigInteger? chainId, UInt160? asset, BigInteger? amount);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("onNEP17Payment")]
    public abstract void OnNEP17Payment(UInt160? from, BigInteger? amount, object? data = null);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("publishMessageRoots")]
    public abstract void PublishMessageRoots(BigInteger? chainId, BigInteger? batchNumber, UInt256? l2ToL1Root, UInt256? l2ToL2Root);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("registerMapping")]
    public abstract void RegisterMapping(byte[]? mappingBytes);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("sealLockedBalanceMigration")]
    public abstract void SealLockedBalanceMigration();

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("sendMessage")]
    public abstract BigInteger? SendMessage(BigInteger? targetChainId, UInt160? targetContract, byte[]? messagePayload);

    /// <summary>
    /// Unsafe method
    /// </summary>
    [DisplayName("setActive")]
    public abstract void SetActive(UInt160? l1Asset, BigInteger? chainId, bool? active);

    #endregion
}
