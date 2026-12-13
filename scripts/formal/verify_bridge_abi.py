"""Spec-correspondence model: doc.md §10/§11 bridge method surface vs the deployed manifests.

doc.md §10/§11 declares one logical bridge method list; the implementation splits it across
the L1-side SharedBridge contract and the L2-side native bridge (external/neo
L2NativeContracts.cs). This model parses the deployed SharedBridge manifest from
TestingArtifacts, anchors the L2-side methods by source anchor, and pins the full
correspondence table — including the documented renames (isMessageConsumed →
isL2ToL1MessageConsumed), the merge (routeMessage + enqueueL1ToL2Message → sendMessage), and
the documented superset (finalizeWithdrawal's 4 doc params expanded to 9..12 with the V5
leaf-hash binding). A handwritten abstraction, NOT verification of C#/NeoVM.
See bridge-abi-model.md.
"""
import argparse
import json
from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parents[2]
SHARED_BRIDGE_ARTIFACTS = ROOT / "tests/NeoHub.Contracts.VmTests/TestingArtifacts/NeoHubSharedBridge.artifacts.cs"
SPEC = ROOT / "doc.md"
L2_BRIDGE = ROOT / "external/neo/src/Neo/SmartContract/Native/L2NativeContracts.cs"

# doc.md §10/§11 method -> (implemented location, SharedBridge name, SharedBridge arity).
# Native method signatures are anchored separately in L2BridgeContract.
BRIDGE_SURFACE = {
    "registerMapping": ("both", "registerMapping", 1),
    "getL2Asset": ("both", "getL2Asset", 2),
    "getL1Asset": ("both", "getL1Asset", 2),
    "deposit": ("shared-bridge", "deposit", 4),
    "finalizeWithdrawal": ("shared-bridge", "finalizeWithdrawal", 9),  # documented superset; At/WithProof/Emergency variants 10/12/12
    "publishMessageRoots": ("shared-bridge", "publishMessageRoots", 4),
    "sendMessage": ("shared-bridge", "sendMessage", 3),  # merged: routeMessage + enqueueL1ToL2Message
    "isL2ToL1MessageConsumed": ("shared-bridge", "isL2ToL1MessageConsumed", 1),  # renamed: isMessageConsumed
}
# Parameter order, result type and read-only flag used by registration and readback.
ASSET_KEY = ("Hash160", "Integer")
MAPPING_ABI = {
    "registerMapping": (("ByteArray",), "Void", False),
    "buildRegisterMappingAction": (("ByteArray",), "ByteArray", True),
    "setActive": ((*ASSET_KEY, "Boolean"), "Void", False),
    "buildSetMappingActiveAction": ((*ASSET_KEY, "Boolean"), "ByteArray", True),
    "getMapping": (ASSET_KEY, "ByteArray", True),
    "getL1Asset": (ASSET_KEY, "Hash160", True),
    "getL2Asset": (ASSET_KEY, "Hash160", True),
    "getL1Decimals": (ASSET_KEY, "Integer", True),
    "getL2Decimals": (ASSET_KEY, "Integer", True),
    "isActive": (ASSET_KEY, "Boolean", True),
}

# The exact documented renames/merges, pinned so the drift history is not lost.
RENAME_MERGE_TABLE = {
    "isMessageConsumed": "isL2ToL1MessageConsumed",
    "routeMessage + enqueueL1ToL2Message": "sendMessage",
}


def manifest_from_artifacts(path=SHARED_BRIDGE_ARTIFACTS):
    text = Path(path).read_text(encoding="utf-8-sig")
    match = re.search(r'ContractManifest\.Parse\(@"(.*?)"\);', text, re.S)
    if match is None:
        raise ValueError("SharedBridge manifest not found in TestingArtifacts")
    return json.loads(match.group(1).replace('""', '"'))


def l2_bridge_anchors_present(path=L2_BRIDGE):
    text = Path(path).read_text(encoding="utf-8-sig")
    bridge = re.search(r"^public sealed class L2BridgeContract : L2NativeContract\s*\{(.*?)^\}",
                       text, re.MULTILINE | re.DOTALL)
    if bridge is None:
        return False
    signatures = {
        "private void RegisterMapping(ApplicationEngine engine, UInt160 l1Asset, UInt160 l2Asset, "
        "byte l1Decimals, byte l2Decimals)": "States",
        "public UInt160 GetL1Asset(IReadOnlyStore snapshot, UInt160 l2Asset)": "ReadStates",
        "public UInt160 GetL2Asset(IReadOnlyStore snapshot, UInt160 l1Asset)": "ReadStates",
        "public byte GetL1Decimals(IReadOnlyStore snapshot, UInt160 l1Asset)": "ReadStates",
        "public byte GetL2Decimals(IReadOnlyStore snapshot, UInt160 l1Asset)": "ReadStates",
    }
    for signature, flag in signatures.items():
        pattern = (r"^\s*\[ContractMethod\([^\]]*RequiredCallFlags\s*=\s*CallFlags\." + flag
                   + r"\s*\)\]\s*" + re.escape(signature))
        if not re.search(pattern, bridge[1], re.MULTILINE):
            return False
    return True


def obligations(manifest):
    methods = {}
    for method in manifest["abi"]["methods"]:
        key = (method["name"], len(method["parameters"]))
        methods.setdefault(key, []).append(method)

    def resolve(name, arity):
        matches = methods.get((name, arity), [])
        return matches[0] if len(matches) == 1 else None

    for doc_name, (_, impl_name, arity) in BRIDGE_SURFACE.items():
        yield f"bridge_method_implemented_{doc_name}", resolve(impl_name, arity) is not None, True

    for name, (types, result, safe) in MAPPING_ABI.items():
        method = resolve(name, len(types))
        matches = (method is not None
                   and tuple(p.get("type") for p in method["parameters"]) == types
                   and method.get("returntype") == result and method.get("safe") is safe)
        yield f"mapping_abi_{name}", matches, True

    # The L2-side methods are anchored in the L2 native bridge source.
    yield "l2_native_bridge_anchors_present", l2_bridge_anchors_present(), True

    # The renames/merges are pinned: the implemented name exists and the doc-era name does not
    # (so a future re-introduction of the stale name is caught as drift).
    names = {name for name, _ in methods}
    yield "renamed_message_consumed_pinned", (
        "isL2ToL1MessageConsumed" in names and "isMessageConsumed" not in names), True
    yield "merged_send_message_pinned", (
        "sendMessage" in names and "routeMessage" not in names
        and "enqueueL1ToL2Message" not in names), True

    for variant, arity in (("finalizeWithdrawal", 9), ("finalizeWithdrawalAt", 10),
                           ("finalizeWithdrawalWithProof", 12), ("emergencyFinalizeWithdrawalWithProof", 12)):
        yield f"finalize_variant_present_{variant}", resolve(variant, arity) is not None, True

    # Deposit arity: 4 (asset, amount, targetChainId, l2Recipient) — count matches doc; the
    # parameter ORDER differs (doc put targetChainId first) and is recorded in doc.md §10.
    yield "deposit_arity_matches_doc", resolve("deposit", 4) is not None, True


def solve(name, fact, expected):
    return {"name": name, "expected": expected, "actual": fact, "passed": fact == expected}


def run(artifacts=SHARED_BRIDGE_ARTIFACTS, spec=SPEC):
    report = {"schema": "neo-n4/bridge-abi-model/v1", "wholeSystemVerified": False,
              "scope": "spec-to-implementation correspondence of doc.md §10/§11 bridge method surface",
              "obligations": [], "status": "failed",
              "trustedAssumptions": [
                  "handwritten correspondence: doc.md §10/§11 method list vs deployed manifests + L2 source anchors",
                  "the doc surface spans two contracts: L1 SharedBridge and the L2 native bridge",
                  "finalizeWithdrawal's doc arity (4) was deliberately superseded (9..12) by the V5 leaf-hash binding",
                  "deposit parameter ORDER differs from doc (asset-first vs targetChainId-first); arity matches",
                  "routeMessage and enqueueL1ToL2Message were merged into sendMessage",
                  "isMessageConsumed was renamed isL2ToL1MessageConsumed",
                  "cryptographic identity of checkpoints/leaf hashes is a separate trust"],
              "source": str(artifacts), "spec": str(spec),
              "scriptSha256": None}
    try:
        import hashlib
        report["scriptSha256"] = hashlib.sha256(
            Path(__file__).read_text(encoding="utf-8-sig").replace("\r\n", "\n").encode()).hexdigest()
        report["specSha256"] = hashlib.sha256(
            Path(spec).read_text(encoding="utf-8-sig").replace("\r\n", "\n").encode()).hexdigest()
        manifest = manifest_from_artifacts(artifacts)
        report["obligations"] = [solve(*o) for o in obligations(manifest)]
        if report["obligations"] and all(o["passed"] for o in report["obligations"]):
            report["status"] = "passed"
    except Exception as error:
        report["error"] = f"{type(error).__name__}: {error}"
    report["exitCode"] = 0 if report["status"] == "passed" else 1
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=Path(__file__).with_name("bridge-abi-result.json"))
    args = parser.parse_args()
    report = run()
    args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    for o in report["obligations"]:
        print(f"{o['name']}: actual={o['actual']} expected={o['expected']} passed={o['passed']}")
    print(f"status={report['status']}; exit={report['exitCode']}; report={args.output}")
    if "error" in report:
        print(report["error"])
    return report["exitCode"]


if __name__ == "__main__":
    sys.exit(main())