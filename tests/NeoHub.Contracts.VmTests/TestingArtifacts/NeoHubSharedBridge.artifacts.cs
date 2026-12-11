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

    public static Neo.SmartContract.Manifest.ContractManifest Manifest => Neo.SmartContract.Manifest.ContractManifest.Parse(@"{""name"":""NeoHub.SharedBridge"",""groups"":[],""features"":{},""supportedstandards"":[],""abi"":{""methods"":[{""name"":""_deploy"",""parameters"":[{""name"":""data"",""type"":""Any""},{""name"":""update"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":0,""safe"":false},{""name"":""deposit"",""parameters"":[{""name"":""asset"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""},{""name"":""targetChainId"",""type"":""Integer""},{""name"":""l2Recipient"",""type"":""Hash160""}],""returntype"":""Integer"",""offset"":6430,""safe"":false},{""name"":""onNEP17Payment"",""parameters"":[{""name"":""from"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""},{""name"":""data"",""type"":""Any""}],""returntype"":""Void"",""offset"":7487,""safe"":false},{""name"":""getDeposit"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":7644,""safe"":true},{""name"":""finalizeWithdrawal"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""withdrawalLeafHash"",""type"":""Hash256""},{""name"":""emittingContract"",""type"":""Hash160""},{""name"":""l2Sender"",""type"":""Hash160""},{""name"":""l2Asset"",""type"":""Hash160""},{""name"":""withdrawalNonce"",""type"":""Integer""},{""name"":""asset"",""type"":""Hash160""},{""name"":""recipient"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":7674,""safe"":false},{""name"":""finalizeWithdrawalAt"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""withdrawalLeafHash"",""type"":""Hash256""},{""name"":""emittingContract"",""type"":""Hash160""},{""name"":""l2Sender"",""type"":""Hash160""},{""name"":""l2Asset"",""type"":""Hash160""},{""name"":""withdrawalNonce"",""type"":""Integer""},{""name"":""asset"",""type"":""Hash160""},{""name"":""recipient"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":8131,""safe"":false},{""name"":""finalizeWithdrawalWithProof"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""withdrawalLeafHash"",""type"":""Hash256""},{""name"":""siblings"",""type"":""Array""},{""name"":""leafIndex"",""type"":""Integer""},{""name"":""emittingContract"",""type"":""Hash160""},{""name"":""l2Sender"",""type"":""Hash160""},{""name"":""l2Asset"",""type"":""Hash160""},{""name"":""withdrawalNonce"",""type"":""Integer""},{""name"":""asset"",""type"":""Hash160""},{""name"":""recipient"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":8353,""safe"":false},{""name"":""emergencyFinalizeWithdrawalWithProof"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""withdrawalLeafHash"",""type"":""Hash256""},{""name"":""siblings"",""type"":""Array""},{""name"":""leafIndex"",""type"":""Integer""},{""name"":""emittingContract"",""type"":""Hash160""},{""name"":""l2Sender"",""type"":""Hash160""},{""name"":""l2Asset"",""type"":""Hash160""},{""name"":""withdrawalNonce"",""type"":""Integer""},{""name"":""asset"",""type"":""Hash160""},{""name"":""recipient"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":8599,""safe"":false},{""name"":""getLockedBalance"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""asset"",""type"":""Hash160""}],""returntype"":""Integer"",""offset"":8867,""safe"":true},{""name"":""migrateLockedBalance"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""asset"",""type"":""Hash160""},{""name"":""amount"",""type"":""Integer""}],""returntype"":""Void"",""offset"":8905,""safe"":false},{""name"":""sealLockedBalanceMigration"",""parameters"":[],""returntype"":""Void"",""offset"":9237,""safe"":false},{""name"":""isLockedBalanceMigrationSealed"",""parameters"":[],""returntype"":""Boolean"",""offset"":9205,""safe"":true},{""name"":""sendMessage"",""parameters"":[{""name"":""targetChainId"",""type"":""Integer""},{""name"":""targetContract"",""type"":""Hash160""},{""name"":""messagePayload"",""type"":""ByteArray""}],""returntype"":""Integer"",""offset"":9363,""safe"":false},{""name"":""getL1ToL2Nonce"",""parameters"":[{""name"":""targetChainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":9732,""safe"":true},{""name"":""getL1ToL2Message"",""parameters"":[{""name"":""targetChainId"",""type"":""Integer""},{""name"":""nonce"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":9792,""safe"":true},{""name"":""finalizeL2ToL1Message"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""encodedMessage"",""type"":""ByteArray""},{""name"":""siblings"",""type"":""Array""},{""name"":""leafIndex"",""type"":""Integer""}],""returntype"":""Void"",""offset"":9822,""safe"":false},{""name"":""publishMessageRoots"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""},{""name"":""l2ToL1Root"",""type"":""Hash256""},{""name"":""l2ToL2Root"",""type"":""Hash256""}],""returntype"":""Void"",""offset"":10728,""safe"":false},{""name"":""getL2ToL1MessageRoot"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":10933,""safe"":true},{""name"":""getL2ToL2MessageRoot"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""batchNumber"",""type"":""Integer""}],""returntype"":""Hash256"",""offset"":11040,""safe"":true},{""name"":""isL2ToL1MessageConsumed"",""parameters"":[{""name"":""messageHash"",""type"":""Hash256""}],""returntype"":""Boolean"",""offset"":11112,""safe"":true},{""name"":""getOwner"",""parameters"":[],""returntype"":""Hash160"",""offset"":9147,""safe"":true},{""name"":""setOwner"",""parameters"":[{""name"":""newOwner"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":11131,""safe"":false},{""name"":""isGovernanceLocked"",""parameters"":[],""returntype"":""Boolean"",""offset"":11274,""safe"":true},{""name"":""lockGovernance"",""parameters"":[{""name"":""governanceController"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":11306,""safe"":false},{""name"":""getSettlementManager"",""parameters"":[],""returntype"":""Hash160"",""offset"":7363,""safe"":true},{""name"":""executeGovernanceProposal"",""parameters"":[{""name"":""action"",""type"":""ByteArray""},{""name"":""proposalId"",""type"":""Integer""}],""returntype"":""Void"",""offset"":11585,""safe"":false},{""name"":""buildSetSettlementManagerAction"",""parameters"":[{""name"":""manager"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":13331,""safe"":true},{""name"":""buildSetEmergencyManagerAction"",""parameters"":[{""name"":""manager"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":13587,""safe"":true},{""name"":""buildRegisterMappingAction"",""parameters"":[{""name"":""mappingBytes"",""type"":""ByteArray""}],""returntype"":""ByteArray"",""offset"":13776,""safe"":true},{""name"":""buildSetMappingActiveAction"",""parameters"":[{""name"":""l1Asset"",""type"":""Hash160""},{""name"":""chainId"",""type"":""Integer""},{""name"":""active"",""type"":""Boolean""}],""returntype"":""ByteArray"",""offset"":14857,""safe"":true},{""name"":""buildSetGovernanceControllerAction"",""parameters"":[{""name"":""controller"",""type"":""Hash160""}],""returntype"":""ByteArray"",""offset"":15369,""safe"":true},{""name"":""setSettlementManager"",""parameters"":[{""name"":""settlementManager"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":15615,""safe"":false},{""name"":""getTokenRegistry"",""parameters"":[],""returntype"":""Hash160"",""offset"":15747,""safe"":true},{""name"":""setTokenRegistry"",""parameters"":[{""name"":""tokenRegistry"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":15828,""safe"":false},{""name"":""getEmergencyManager"",""parameters"":[],""returntype"":""Hash160"",""offset"":7203,""safe"":true},{""name"":""setEmergencyManager"",""parameters"":[{""name"":""emergencyManager"",""type"":""Hash160""}],""returntype"":""Void"",""offset"":15872,""safe"":false},{""name"":""registerMapping"",""parameters"":[{""name"":""mappingBytes"",""type"":""ByteArray""}],""returntype"":""Void"",""offset"":16009,""safe"":false},{""name"":""setActive"",""parameters"":[{""name"":""l1Asset"",""type"":""Hash160""},{""name"":""chainId"",""type"":""Integer""},{""name"":""active"",""type"":""Boolean""}],""returntype"":""Void"",""offset"":16048,""safe"":false},{""name"":""getMapping"",""parameters"":[{""name"":""l1Asset"",""type"":""Hash160""},{""name"":""chainId"",""type"":""Integer""}],""returntype"":""ByteArray"",""offset"":16089,""safe"":true},{""name"":""getL2Asset"",""parameters"":[{""name"":""l1Asset"",""type"":""Hash160""},{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Hash160"",""offset"":596,""safe"":true},{""name"":""isActive"",""parameters"":[{""name"":""l1Asset"",""type"":""Hash160""},{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Boolean"",""offset"":16119,""safe"":true},{""name"":""getL1Decimals"",""parameters"":[{""name"":""l1Asset"",""type"":""Hash160""},{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":16154,""safe"":true},{""name"":""getL1Asset"",""parameters"":[{""name"":""l2Asset"",""type"":""Hash160""},{""name"":""sourceChainId"",""type"":""Integer""}],""returntype"":""Hash160"",""offset"":16187,""safe"":true},{""name"":""getDepositNonce"",""parameters"":[{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":16247,""safe"":true},{""name"":""isWithdrawalConsumed"",""parameters"":[{""name"":""chainId"",""type"":""Integer""},{""name"":""leafHash"",""type"":""Hash256""}],""returntype"":""Boolean"",""offset"":16307,""safe"":true},{""name"":""getL2Decimals"",""parameters"":[{""name"":""l1Asset"",""type"":""Hash160""},{""name"":""chainId"",""type"":""Integer""}],""returntype"":""Integer"",""offset"":16327,""safe"":true},{""name"":""_initialize"",""parameters"":[],""returntype"":""Void"",""offset"":16360,""safe"":false}],""events"":[{""name"":""DepositEnqueued"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash160""},{""name"":""arg4"",""type"":""Hash160""},{""name"":""arg5"",""type"":""Integer""}]},{""name"":""WithdrawalFinalized"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash160""},{""name"":""arg3"",""type"":""Hash160""},{""name"":""arg4"",""type"":""Integer""}]},{""name"":""MappingRegistered"",""parameters"":[{""name"":""arg1"",""type"":""Hash160""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash160""}]},{""name"":""MappingActiveChanged"",""parameters"":[{""name"":""arg1"",""type"":""Hash160""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Boolean""}]},{""name"":""L1ToL2Enqueued"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash160""},{""name"":""arg4"",""type"":""Hash160""}]},{""name"":""L2ToL1Consumed"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash256""}]},{""name"":""MessageRootsPublished"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Integer""},{""name"":""arg3"",""type"":""Hash256""},{""name"":""arg4"",""type"":""Hash256""}]},{""name"":""OwnerChanged"",""parameters"":[{""name"":""arg1"",""type"":""Hash160""},{""name"":""arg2"",""type"":""Hash160""}]},{""name"":""EmergencyManagerChanged"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]},{""name"":""LockedBalanceMigrated"",""parameters"":[{""name"":""arg1"",""type"":""Integer""},{""name"":""arg2"",""type"":""Hash160""},{""name"":""arg3"",""type"":""Integer""}]},{""name"":""LockedBalanceMigrationSealed"",""parameters"":[]},{""name"":""GovernanceLocked"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]},{""name"":""SettlementManagerChanged"",""parameters"":[{""name"":""obj"",""type"":""Hash160""}]}]},""permissions"":[{""contract"":""*"",""methods"":""*""}],""trusts"":[],""extra"":{""Author"":""R3E Network"",""Description"":""Canonical asset escrow \u002B L1\u2194L2 transfer \u002B message router for Neo Elastic Network."",""Version"":""0.3.0"",""Sourcecode"":""https://github.com/r3e-network/neo-n4/tree/master/contracts/NeoHub.SharedBridge"",""nef"":{""optimization"":""Basic""}}}");

    /// <summary>
    /// Optimization: "Basic"
    /// </summary>
    public static Neo.SmartContract.NefFile Nef => Convert.FromBase64String(@"TkVGM05lby5Db21waWxlci5DU2hhcnAgMy45LjErODIxMTdjNDc5OWZkZTYzZThjMjMwZTllOTY5NmI2NmQ3OTQuLi4AAAEb9XWrEYlohBNhCjWhKIbN4LZscgZzaGEyNTYBAAEPAAD9nUBXAwJ5JgQiaXhwaBDOcWlK2SgkBkUJIgbKABSzJAUJIgZpELOqJBIMDWludmFsaWQgb3duZXLgaQwB/9swNERoyhG3Jg5oEc5yagwB/dswNDJoyhK3Jg5oEs5yagwB/tswNCAMAQHbMAwBBtswNDBAStkoJAZFCSIGygAUs0AQs0BXAAJ5eEGb9mfOQeY/GIRAQeY/GIRAQZv2Z85AVwACeXhBm/ZnzkHmPxiEQEHmPxiEQFcABHgQtyQhDBxjaGFpbklkIDAgaXMgcmVzZXJ2ZWQgZm9yIEwx4HlK2SgkBkUJIgbKABSzJAUJIgZ5ELOqJBIMDWludmFsaWQgYXNzZXTgekrZKCQGRQkiBsoAFLMkBQkiBnoQs6okFgwRaW52YWxpZCByZWNpcGllbnTgexC3JBwMF2Ftb3VudCBtdXN0IGJlIHBvc2l0aXZl4EBXAgl6StkoJAZFCSIGygAUsyQFCSIGehCzqiQeDBlpbnZhbGlkIGVtaXR0aW5nIGNvbnRyYWN04HtK2SgkBkUJIgbKABSzJAUJIgZ7ELOqJBUMEGludmFsaWQgbDJTZW5kZXLgfErZKCQGRQkiBsoAFLMkBQkiBnwQs6okFAwPaW52YWxpZCBsMkFzc2V04Hh+NHNwaHyXJC0MKGwyQXNzZXQgbWlzbWF0Y2ggd2l0aCByZWdpc3RlcmVkIG1hcHBpbmfgfwh/B359fHt6eDU0AgAAcWl5lyQsDCdsZWFmIGhhc2ggbWlzbWF0Y2ggd2l0aCBzdXBwbGllZCBmaWVsZHPgQFcBAnl4NEQ0LXBoC5gmDgAYaNswNTQBAAAiGgwUAAAAAAAAAAAAAAAAAAAAAAAAAAAiAkBXAAF4QZv2Z85Bkl3oMUBBkl3oMUBXAQIAGYhwIEpoEFHQRXgRaDRteUoQLgQiCEoB/wAyBgH/AJFKaAAVUdBFeRipShAuBCIISgH/ADIGAf8AkUpoABZR0EV5IKlKEC4EIghKAf8AMgYB/wCRSmgAF1HQRXkAGKlKEC4EIghKAf8AMgYB/wCRSmgAGFHQRWgiAkBXAgN62zBwEHEibmhpzkp4eWmeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRWlKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRWkAFLUkkEDbMEBXAgIAFIhwEHEibnh5aZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfzkpoaVHQRWlKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRWkAFLUkkGjbKErYJAlKygAUKAM6IgJA2yhK2CQJSsoAFCgDOkDbMEAMFAAAAAAAAAAAAAAAAAAAAAAAAAAAQFcHCH8HNU8FAABwAHRoyp5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcWmIchBzeEoQLgQiCEoB/wAyBgH/AJFKamtKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9zUdBFeBipShAuBCIISgH/ADIGAf8AkUpqa0qcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3NR0EV4IKlKEC4EIghKAf8AMgYB/wCRSmprSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc1HQRXgAGKlKEC4EIghKAf8AMgYB/wCRSmprSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfc1HQRQAUa0pgannbMDWpBAAAABRYSmBqetswNZsEAAAAFFhKYGp72zA1jQQAAHxKEC4EIghKAf8AMgYB/wCRSmpYSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfYFHQRXwYqUoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFfCCpShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EV8ABipShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EV8ACCpShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EV8ACipShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EV8ADCpShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EV8ADipShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EUAFFhKYGp92zA1LAIAAAAUWEpgan7bMDUeAgAAaMp0bEoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFbBipShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EVsIKlKEC4EIghKAf8AMgYB/wCRSmpYSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfYFHQRWwAGKlKEC4EIghKAf8AMgYB/wCRSmpYSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfYFHQRWxYSmBqaDXpAAAAatsoNwAAdW03AAB2bkrYJAlKygAgKAM6IgJAVwMBeNswcGjKEbckBQkiOGhoyhGfSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn84QlyZ/aMoRn0oCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+IcRByIj5oas5KaWpR0EVqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfckVqacq1JMBpIgVoIgJAVwEEEHAibnhozkp5WGieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRWhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9wRWh7tSSRWHueSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn0pgRUA3AABA2yhAVwMBeDRrcGg1Xff//3FpC5cmBREiUmlK2CYGRRAiBNshShAEAAAAAAAAAAABAAAAAAAAALskAzoRnkoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRcmpoNHxqIgJAVwABeBE0A0BXAAIViEoQeNBKEXlKEC4EIghKAf8AMgYB/wCR0EoSeRipShAuBCIISgH/ADIGAf8AkdBKE3kgqUoQLgQiCEoB/wAyBgH/AJHQShR5ABipShAuBCIISgH/ADIGAf8AkdAiAkBK2CYGRRAiBNshQFcAAnl4QZv2Z85B5j8YhEBB5j8YhEBXAwF4NGtwaDVi9v//cWkLlyYFESJSaUrYJgZFECIE2yFKEAQAAAAAAAAAAAEAAAAAAAAAuyQDOhGeShAuBCIWSgT//////////wAAAAAAAAAAMhQE//////////8AAAAAAAAAAJFyamg0gWoiAkBXAAF4ACA1B////0BXAAJ5eAAhNANAVwIDHYhweEpoEFHQRXlKEC4EIghKAf8AMgYB/wCRSmgRUdBFeRipShAuBCIISgH/ADIGAf8AkUpoElHQRXkgqUoQLgQiCEoB/wAyBgH/AJFKaBNR0EV5ABipShAuBCIISgH/ADIGAf8AkUpoFFHQRRBxI7UAAAB6GGmgSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn6kB/wCRShAuBCIISgH/ADIGAf8AkUpoFWmeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRWlKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xRWkYtSVN////aCICQFcAAnl4ACI1xv7//0BXAAJ5eAAjNbn+//9AVwABeNswACQ0A0BXAgIRecqeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4hweEpoEFHQRRBxIm55ac5KaBFpnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcUVpecq1JJBoIgJA2zBAVwECABmIcAARSmgQUdBFeBFoNVP0//95ABVoNAZoIgJAVwADekoQLgQiCEoB/wAyBgH/AJFKeHlR0EV6GKlKEC4EIghKAf8AMgYB/wCRSnh5EZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFeiCpShAuBCIISgH/ADIGAf8AkUp4eRKeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRXoAGKlKEC4EIghKAf8AMgYB/wCRSnh5E55KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfUdBFQFcAAnl4EjXP/P//QFcDAgAliHATSmgQUdBFeEoQLgQiCEoB/wAyBgH/AJFKaBFR0EV4GKlKEC4EIghKAf8AMgYB/wCRSmgSUdBFeCCpShAuBCIISgH/ADIGAf8AkUpoE1HQRXgAGKlKEC4EIghKAf8AMgYB/wCRSmgUUdBFedswcRByIm5pas5KaBVqnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9R0EVqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfckVqACC1JJBoIgJAVwECACmIcBRKaBBR0EV4EWg1QfL//3kAFWg1OPL//2giAkBXAQIAGYhwFUpoEFHQRXhKEC4EIghKAf8AMgYB/wCRSmgRUdBFeBipShAuBCIISgH/ADIGAf8AkUpoElHQRXggqUoQLgQiCEoB/wAyBgH/AJFKaBNR0EV4ABipShAuBCIISgH/ADIGAf8AkUpoFFHQRXkVaDW78f//aCICQFcCBQA9fMqeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4hwEBBoNTP9//94FGg1K/3//3sYaDRVeiBoNWLx//95ACRoNVnx//8SSmgAOFHQRWgAOXzKShAuBCIOSgP/////AAAAADIMA/////8AAAAAkVM15vz//wA9cXzKaUpgaHw1b/j//2giAkBXAQMQcCOxAAAAehhooEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+pShAuBCIISgH/ADIGAf8AkUp4eWieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn1HQRWhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9wRWgYtSVR////QFcFBXk12vb//3AASGjKnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9xaYhyEHMAFGtKYGp42zA1W/f//wAUWEpganrbMDVN9///ABRYSmBqe9swNT/3//98ShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EV8GKlKEC4EIghKAf8AMgYB/wCRSmpYSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfYFHQRXwgqUoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFfAAYqUoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFfAAgqUoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFfAAoqUoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFfAAwqUoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFfAA4qUoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFaMp0bEoQLgQiCEoB/wAyBgH/AJFKalhKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9gUdBFbBipShAuBCIISgH/ADIGAf8AkUpqWEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn2BR0EVsIKlKEC4EIghKAf8AMgYB/wCRSmpYSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfYFHQRWwAGKlKEC4EIghKAf8AMgYB/wCRSmpYSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfYFHQRWxYSmBqaDW38///aiICQFcAAnh5znh5EZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfzhioSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn5J4eRKeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn84gqEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+SeHkTnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ/OABioSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn5JKEC4EIg5KA/////8AAAAAMgwD/////wAAAACRQFcCAhBwEHEj+gAAAGh4eWmeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn84YaaBKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfqEoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRkkoQLgQiFkoE//////////8AAAAAAAAAADIUBP//////////AAAAAAAAAACRSnBFaUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FFaRi1JQj///9oIgJAVwgEehC3JCcMInRhcmdldENoYWluSWQgMCBpcyByZXNlcnZlZCBmb3IgTDHgejWYAgAAqiQcDBduZXR3b3JrIG9yIGNoYWluIHBhdXNlZOB6NfQCAAB4StkoJAZFCSIGygAUsyQFCSIGeBCzqiQSDA1pbnZhbGlkIGFzc2V04HkQtyQcDBdhbW91bnQgbXVzdCBiZSBwb3NpdGl2ZeB7StkoJAZFCSIGygAUsyQFCSIGexCzqiQWDBFpbnZhbGlkIHJlY2lwaWVudOB6eDWy6P//NZjo//9waAuYJCYMIWFzc2V0IG5vdCBtYXBwZWQgZm9yIHRhcmdldCBjaGFpbuBo2zBxABhpNXbp//9yakrZKCQGRQkiBsoAFLMkBQkiBmoQs6okJgwhYXNzZXQgbm90IG1hcHBlZCBmb3IgdGFyZ2V0IGNoYWlu4GkAMc4RlyQbDBZhc3NldCBtYXBwaW5nIGluYWN0aXZl4EEtUQgwE85za0rZKCQGRQkiBsoAFLMkBQkiBmsQs6okHwwaaW52YWxpZCB0cmFuc2FjdGlvbiBzZW5kZXLga0H4J+yMJCgMI3RyYW5zYWN0aW9uIHNlbmRlciB3aXRuZXNzIHJlcXVpcmVk4Ho1LPD//3Rsa3t5eDXG9///dWx6NcT0//9tUDWM5f//a3g1sfX//3ZuNWnn//8LlyQfDBp0cmFuc2ZlciBhbHJlYWR5IGluIGZsaWdodOB5bjXB8P//C3lB2/6odGsUwB8MCHRyYW5zZmVyeEFifVtSdwdvByQaDBVhc3NldCB0cmFuc2ZlciBmYWlsZWTgbjUC5///C5ckLgwpZGVwb3NpdCBwYXltZW50IGNhbGxiYWNrIGRpZCBub3QgY29tcGxldGXgeXh6NVEBAAB5e3hsehXADA9EZXBvc2l0RW5xdWV1ZWRBlQFvYWwiAkBXAQE0PHBoDBQAAAAAAAAAAAAAAAAAAAAAAAAAAJcmBQkiHXgRwBUMDWlzQ2hhaW5QYXVzZWRoQWJ9W1IiAkBXAQAMAfzbMDVd5v//cGgLlyYaDBQAAAAAAAAAAAAAAAAAAAAAAAAAACIOaErYJAlKygAUKAM6IgJAQWJ9W1JAVwEBNF1waErZKCQGRQkiBsoAFLMkBQkiBmgQs6omQngRwBUMCGlzQWN0aXZlaEFifVtSJCwMJ3RhcmdldCBjaGFpbiBpbmFjdGl2ZSBvciBub3QgcmVnaXN0ZXJlZOBAVwEADAH92zA1veX//3BoC5cmGgwUAAAAAAAAAAAAAAAAAAAAAAAAAAAiDmhK2CQJSsoAFCgDOiICQEEtUQgwQEH4J+yMQEHb/qh0QFcDA3l4Ndjz//9waDVt5f//cWkLlyYFECINaUrYJgZFECIE2yFyanqeaDXP7v//QFcDA0E5U248cHhoNX/z//9xaTU35f//cmoLmCQxDCx1bnNvbGljaXRlZCB0cmFuc2ZlciByZWplY3RlZDsgdXNlIGRlcG9zaXQoKeB5akrYJgZFECIE2yGXJCUMIGRlcG9zaXQgdHJhbnNmZXIgYW1vdW50IG1pc21hdGNo4Gk0CUBBOVNuPEBXAAF4QZv2Z85BL1jF7UBBL1jF7UBXAQJ5eDXt8f//NaLk//9waAuXJgULIgVo2zAiAkBXAwl/CH8Hfng1sOL//3g12/3//6okHAwXbmV0d29yayBvciBjaGFpbiBwYXVzZWTgfwh/B359fHt6eXg1GuP//3l4NZ3x//9waDVE5P//C5ckIAwbd2l0aGRyYXdhbCBhbHJlYWR5IGNvbnN1bWVk4DVY/v//cXl4EsAVDBR2ZXJpZnlXaXRoZHJhd2FsTGVhZmlBYn1bUnJqJCsMJndpdGhkcmF3YWwgbGVhZiBub3QgaW4gZmluYWxpemVkIGJhdGNo4H8Ifwd+eGg0A0BXAQV8enk0YwwBAdsweDXG4f//C3x7Qdv+qHQUwB8MCHRyYW5zZmVyekFifVtScGgkGAwTYXNzZXQgcGF5b3V0IGZhaWxlZOB8e3p5FMAME1dpdGhkcmF3YWxGaW5hbGl6ZWRBlQFvYUBXAwN5eDW18f//cGg1SuP//3FpC5gkMwwubm8gbG9ja2VkIGJhbGFuY2UgcmVjb3JkZWQgZm9yIGNoYWluIGFuZCBhc3NldOBpStgmBkUQIgTbIXJqergkMAwrd2l0aGRyYXdhbCBleGNlZWRzIGNoYWluJ3MgZXNjcm93ZWQgYmFsYW5jZeBqep9oNUvs//9AVwMKfwl/CH8HeDXm4P//eDUR/P//qiQcDBduZXR3b3JrIG9yIGNoYWluIHBhdXNlZOB/CX8Ifwd+fXx7eng1T+H//3p4NdLv//9waDV54v//C5ckIAwbd2l0aGRyYXdhbCBhbHJlYWR5IGNvbnN1bWVk4DWN/P//cXp5eBPAFQwWdmVyaWZ5V2l0aGRyYXdhbExlYWZBdGlBYn1bUnJqJDEMLHdpdGhkcmF3YWwgbGVhZiBub3QgaW4gbmFtZWQgZmluYWxpemVkIGJhdGNo4H8Jfwh/B3hoNS7+//9AVwMMfwt/Cn8JeDUI4P//eDUz+///qiQcDBduZXR3b3JrIG9yIGNoYWluIHBhdXNlZOB/C38Kfwl/CH8Hfn16eDVv4P//eng18u7//3BoNZnh//8LlyQgDBt3aXRoZHJhd2FsIGFscmVhZHkgY29uc3VtZWTgNa37//9xfHt6eXgVwBUMHXZlcmlmeVdpdGhkcmF3YWxMZWFmV2l0aFByb29maUFifVtScmokPgw5d2l0aGRyYXdhbCBsZWFmIG5vdCBpbiBiYXRjaCdzIE1lcmtsZSByb290IChwcm9vZiBmYWlsZWQp4H8Lfwp/CXhoNTj9//9AVwMMeDVJ+v//JDsMNm5ldHdvcmsgb3IgY2hhaW4gbXVzdCBiZSBwYXVzZWQgZm9yIGVtZXJnZW5jeSBmaW5hbGl6ZeB/C38Kfwl4NdHe//9/C38Kfwl/CH8Hfn16eDVb3///eng13u3//3BoNYXg//8LlyQgDBt3aXRoZHJhd2FsIGFscmVhZHkgY29uc3VtZWTgNZn6//9xfHt6eXgVwBUMJnZlcmlmeUVtZXJnZW5jeVdpdGhkcmF3YWxMZWFmV2l0aFByb29maUFifVtScmokLQwoZW1lcmdlbmN5IHdpdGhkcmF3YWwgdmVyaWZpY2F0aW9uIGZhaWxlZOB/C38Kfwl4aDUs/P//QFcBAnl4NUTu//8129///3BoC5cmBRAiDWhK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AACRSgL///9/MgwDAAAAAAEAAACfEZ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACflyQpDCRpbnZhbGlkIHNldE1hcHBpbmdBY3RpdmUgYWN0aW9uIHNpemXgaFzKUDVc0v//c2hcygAUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9QNUbl//90aFzKABieSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn84QmHVobWxrNUwIAABQNbYBAAB5AfMANS4DAAA1/wIAAHkB8wA1IAMAAAwBAdswUDW4zv//bWxrNbcJAAAjLAEAAF1oNSYBAAAnAQEAAGjKXcoAFJ5KAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACflyQwDCtpbnZhbGlkIHNldEdvdmVybmFuY2VDb250cm9sbGVyIGFjdGlvbiBzaXpl4GhdylA1L9H//3NrStkoJAZFCSIGygAUsyQFCSIGaxCzqiQiDB1pbnZhbGlkIGdvdmVybmFuY2UgY29udHJvbGxlcuBoazVbCQAAUDXFAAAAeQH1ADU9AgAANQ4CAAB5AfUANS8CAAAMAQHbMFA1x83//2sMAf/bMDWgzf//a2kSwAwMT3duZXJDaGFuZ2VkQZUBb2EiIQkkHgwZdW5rbm93biBnb3Zlcm5hbmNlIGFjdGlvbuBAVwECeMp5yrUmBQkiThBwIkF4aM55aM6YJgUJIj5oSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcEVoecq1JL0IIgJAVwECeMp5ypckJgwhZ292ZXJuYW5jZSBhY3Rpb24gbGVuZ3RoIG1pc21hdGNo4BBwImN4aM55aM6XJCcMImdvdmVybmFuY2UgYWN0aW9uIHBheWxvYWQgbWlzbWF0Y2jgaEqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3BFaHnKtSSbQFcDAVnKABSeSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn4hwEHEQciJvWWrOSmhpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcVHQRWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yRWpZyrUkj3hpaDVUzv//aCICQFcAAXg1tM3//wuXJB4MGXByb3Bvc2FsIGFscmVhZHkgY29uc3VtZWTgQFcBAhmIcHhKaBBR0EV5EWg1/9z//2giAkBXAwFaygAUnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+IcBBxEHIib1pqzkpoaUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FR0EVqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfckVqWsq1JI94aWg1VM3//2giAkBXAwF4C5gkGwwWbWFwcGluZyBieXRlcyByZXF1aXJlZOBbynjKnkoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ+IcBBxEHIib1tqzkpoaUqcSgIAAACALgQiCkoC////fzIeA/////8AAAAAkUoC////fzIMAwAAAAABAAAAn3FR0EVqSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfckVqW8q1JI8QciJveGrOSmhpSpxKAgAAAIAuBCIKSgL///9/Mh4D/////wAAAACRSgL///9/MgwDAAAAAAEAAACfcVHQRWpKnEoCAAAAgC4EIgpKAv///38yHgP/////AAAAAJFKAv///38yDAMAAAAAAQAAAJ9yRWp4yrUkj2giAkBXCwF4ygAylyQaDBVtYXBwaW5nIHNpemUgbWlzbWF0Y2jgEHg1Xsz//3AAFHg1et///3EAGHg1TMz//3J4ACzOc3gAL850eAAwznVoStkoJAZFCSIGygAUsyQFCSIGaBCzqiQVDBBpbnZhbGlkIEwxIGFzc2V04GpK2SgkBkUJIgbKABSzJAUJIgZqELOqJBUMEGludmFsaWQgTDIgYXNzZXTgaRC3JCEMHGNoYWluSWQgMCBpcyByZXNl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").AsSerializable<Neo.SmartContract.NefFile>();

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
