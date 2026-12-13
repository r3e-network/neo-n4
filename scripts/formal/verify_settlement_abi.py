"""Spec-correspondence model: doc.md §3.2 settlement method surface vs the deployed manifest.

Proves that every settlement method doc.md §3.2 declares is implemented on the deployed
RollupHub contract, by parsing the contract manifest embedded in the regenerated
TestingArtifacts (the same NEF/manifest the VmTests execute against). The original submit
methods remain zero-consumption V1 compatibility entry points; the V2 methods bind the exact
forced-queue range in the 384-byte public-inputs domain. A handwritten abstraction, NOT
verification of C#/NeoVM. See settlement-abi-model.md.
"""
import argparse
import base64
import hashlib
import json
from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parents[2]
ARTIFACTS = ROOT / "tests/NeoHub.Contracts.VmTests/TestingArtifacts/NeoHubRollupHub.artifacts.cs"
SPEC = ROOT / "doc.md"

# doc.md §3.2 settlement surface: method -> declared parameter count.
DOC_SETTLEMENT_SURFACE = {
    "submitBatch": 4,               # legacy V1: non-zero forcedInclusionCount is rejected
    "submitAndFinalizeBatch": 4,    # legacy V1: non-zero forcedInclusionCount is rejected
    "submitBatchV2": 4,             # queue identity is recomputed from contract storage
    "submitAndFinalizeBatchV2": 4,  # queue identity is recomputed from contract storage
    "finalizeBatch": 2,             # (chainId, batchNumber)
    "revertBatch": 2,               # (chainId, batchNumber)
    "publishGatewayGlobalRoot": None,  # long tail; existence-checked
    "setGovernanceController": 1,   # (governanceController)
    "lockGovernance": 0,            # ()
    "isGovernanceLocked": 0,        # (), [Safe]
    "getCanonicalStateRoot": 1,     # (chainId)
    "isProofTypeCompatible": 2,     # (securityLevel, proofType), [Safe]
}


def manifest_from_artifacts(path=ARTIFACTS):
    return parse_manifest(Path(path).read_text(encoding="utf-8-sig"))


def parse_manifest(text):
    match = re.search(r'ContractManifest\.Parse\(@"(.*?)"\);', text, re.S)
    if match is None:
        raise ValueError("contract manifest not found in TestingArtifacts")
    # The generator escapes quotes by doubling them.
    return json.loads(match.group(1).replace('""', '"'))


def obligations(manifest):
    methods = {}
    for method in manifest["abi"]["methods"]:
        arity = len(method.get("parameters", []))
        overloads = methods.setdefault(method["name"], {})
        if arity in overloads:
            raise ValueError(f"duplicate ABI entry: {method['name']}/{arity}")
        overloads[arity] = method

    # Every doc-declared settlement method must exist on the deployed contract with the
    # doc-declared parameter count. V2 seals the queue identity recomputed from L1 storage.
    for name, declared in DOC_SETTLEMENT_SURFACE.items():
        if name not in methods:
            yield f"doc_method_implemented_{name}", False, True
        elif declared is None:
            yield f"doc_method_implemented_{name}", True, True
        else:
            yield f"doc_method_implemented_{name}", declared in methods[name], True

    # The revert/lock authorization invariants the lock implementation depends on.
    yield "revert_batch_takes_chain_and_batch", 2 in methods.get("revertBatch", {}), True
    yield "lock_governance_is_parameterless", 0 in methods.get("lockGovernance", {}), True
    yield "governance_lock_is_queryable", "isGovernanceLocked" in methods, True

    # Match the parameter types in order, including both supported updateChain arities.
    def matches(name, parameters, result="Void"):
        method = methods.get(name, {}).get(len(parameters), {})
        return (tuple(p["type"] for p in method.get("parameters", [])) == parameters
                and method.get("returntype") == result and method.get("safe") is (result != "Void"))

    writes = {
        "registerChain": ("Integer", "ByteArray", "Hash256"),
        "updateChain": ("Integer", "ByteArray"),
        "pauseChain": ("Integer",),
        "resumeChain": ("Integer",),
    }
    for name, parameters in writes.items():
        yield f"registry_surface_present_{name}", matches(name, parameters), True
    yield "registry_legacy_updateChain", matches("updateChain", ("ByteArray",)), True
    reads = {"isActive": "Boolean", "getChainConfig": "ByteArray", "getGenesisStateRoot": "Hash256"}
    for name, result in reads.items():
        yield f"registry_safe_read_{name}", matches(name, ("Integer",), result), True


def solve(name, fact, expected):
    record = {"name": name, "expected": expected, "actual": fact, "passed": fact == expected}
    return record


def run(artifacts=ARTIFACTS, spec=SPEC):
    report = {"schema": "neo-n4/settlement-abi-model/v1", "wholeSystemVerified": False,
              "scope": "spec-to-implementation correspondence of doc.md §3.2 settlement method surface",
              "obligations": [], "status": "failed",
              "trustedAssumptions": [
                  "handwritten correspondence: doc.md §3.2 method list vs the generated contract manifest",
                  "the manifest is the same NEF/manifest the VmTests execute against (TestingArtifacts)",
                  "V1 submit methods are legacy zero-consumption entry points",
                  "V2 submit methods seal forcedInclusionCount and storage-derived forcedQueueBinding",
                  "the V2 public-inputs domain is 384 bytes; the historical V1 domain is 352 bytes",
                  "publishGatewayGlobalRoot's long tail is existence-checked, not arity-checked",
                  "post-lock authorization relies on Runtime.CheckWitness of the GovernanceController",
                  "contract; relay-proposal execution semantics live in GovernanceController"],
              "source": str(artifacts), "spec": str(spec),
              "scriptSha256": None}
    try:
        text = Path(artifacts).read_text(encoding="utf-8-sig")
        manifest = parse_manifest(text)
        match = re.search(r'Nef => Convert\.FromBase64String\(@"([^"]+)"\)', text)
        if match is None:
            raise ValueError("RollupHub NEF not found in typed fixture")
        nef = base64.b64decode(match[1], validate=True)
        if nef != Path(artifacts).with_name("NeoHub.RollupHub.nef").read_bytes():
            raise ValueError("RollupHub standalone NEF differs from the typed fixture")
        report["nefSha256"] = hashlib.sha256(nef).hexdigest()
        report["sourceSha256"] = hashlib.sha256(text.encode()).hexdigest()
        report["scriptSha256"] = hashlib.sha256(Path(__file__).read_text(encoding="utf-8-sig").encode()).hexdigest()
        report["specSha256"] = hashlib.sha256(Path(spec).read_text(encoding="utf-8-sig").encode()).hexdigest()
        report["obligations"] = [solve(*o) for o in obligations(manifest)]
        if report["obligations"] and all(o["passed"] for o in report["obligations"]):
            report["status"] = "passed"
    except Exception as error:
        report["error"] = f"{type(error).__name__}: {error}"
    report["exitCode"] = 0 if report["status"] == "passed" else 1
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=Path(__file__).with_name("settlement-abi-result.json"))
    args = parser.parse_args()
    report = run()
    args.output.write_bytes((json.dumps(report, indent=2) + "\n").encode("utf-8"))
    for o in report["obligations"]:
        print(f"{o['name']}: actual={o['actual']} expected={o['expected']} passed={o['passed']}")
    print(f"status={report['status']}; exit={report['exitCode']}; report={args.output}")
    if "error" in report:
        print(report["error"])
    return report["exitCode"]


if __name__ == "__main__":
    sys.exit(main())