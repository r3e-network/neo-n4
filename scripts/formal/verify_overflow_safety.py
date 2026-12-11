"""Z3 arithmetic overflow safety: batch/block numbers, nonces, and storage keys are bounded.

RollupHub uses ulong (uint64) for batch numbers, block numbers, and forced-inclusion nonces.
This model checks via refutation (`And(premise, Not(property)) -> unsat`) + vacuity checks that:
- batch/block/nonce increments within safe bounds never overflow uint64,
- real `Concat(prefix(8), chainId(32), id(64))` storage keys match RollupHubContract's layout
  and never collide across different prefixes, chainIds, batchNumbers, or nonces.
A handwritten abstraction, NOT verification of C#/NeoVM. See overflow-safety-model.md.
"""
import argparse
import hashlib
import json
from pathlib import Path
import sys

try:
    from z3 import Solver, BitVec, BitVecVal, Concat, ULT, UGT, And, Not, sat, unsat
except ImportError:
    print("z3-solver not installed; run: pip install z3-solver", file=sys.stderr)
    sys.exit(1)

ROOT = Path(__file__).resolve().parents[2]
CONTRACT = ROOT / "contracts/NeoHub.RollupHub/RollupHubContract.cs"
REVIEWED_SOURCE_SHA256 = "1b2d2f6babebc94d41b5fb2badeb253e1770a248bb1b6aae334f42d7c6d81859"

PREFIX_BATCH_STATUS = 0x22
PREFIX_BATCH_COMMITMENT = 0x23
PREFIX_FORCED_TX = 0x42


def source_digest(path):
    text = Path(path).read_text(encoding="utf-8-sig").replace("\r\n", "\n")
    return hashlib.sha256(text.encode()).hexdigest()


def check_source(path=CONTRACT):
    digest = source_digest(path)
    if digest != REVIEWED_SOURCE_SHA256:
        raise ValueError("reviewed RollupHub source changed; re-review model correspondence")
    return digest


def make_storage_key(prefix_bv, chain_id_bv, item_id_bv):
    return Concat(prefix_bv, chain_id_bv, item_id_bv)


def obligations():
    s = Solver()
    batchNum = BitVec("batchNum", 64)
    blockNum = BitVec("blockNum", 64)
    nonce = BitVec("nonce", 64)
    MAX_SAFE = 2**63 - 1

    inc_premise = And(
        UGT(batchNum, 0), ULT(batchNum, MAX_SAFE),
        UGT(blockNum, 0), ULT(blockNum, MAX_SAFE),
        UGT(nonce, 0), ULT(nonce, MAX_SAFE),
    )

    # ---- increment safety (refutation + feasibility) ----
    yield "increment_premise_feasible", s, inc_premise, sat
    yield "batch_increment_safe", s, And(
        inc_premise, Not(UGT(batchNum + 1, batchNum))
    ), unsat
    yield "block_increment_safe", s, And(
        inc_premise, Not(UGT(blockNum + 1, blockNum))
    ), unsat
    yield "nonce_increment_safe", s, And(
        inc_premise, Not(UGT(nonce + 1, nonce))
    ), unsat

    # ---- storage key Concat injectivity (refutation + feasibility) ----
    p1 = BitVec("p1", 8)
    p2 = BitVec("p2", 8)
    chainId1 = BitVec("chainId1", 32)
    chainId2 = BitVec("chainId2", 32)
    batch1 = BitVec("batch1", 64)
    batch2 = BitVec("batch2", 64)
    nonce1 = BitVec("nonce1", 64)
    nonce2 = BitVec("nonce2", 64)

    k_commit_1 = make_storage_key(BitVecVal(PREFIX_BATCH_COMMITMENT, 8), chainId1, batch1)
    k_commit_2 = make_storage_key(BitVecVal(PREFIX_BATCH_COMMITMENT, 8), chainId2, batch2)
    k_forced_1 = make_storage_key(BitVecVal(PREFIX_FORCED_TX, 8), chainId1, nonce1)
    k_forced_2 = make_storage_key(BitVecVal(PREFIX_FORCED_TX, 8), chainId2, nonce2)
    k_any_1 = make_storage_key(p1, chainId1, batch1)
    k_any_2 = make_storage_key(p2, chainId2, batch2)

    yield "key_premise_feasible", s, And(
        chainId1 != chainId2, batch1 != batch2, nonce1 != nonce2
    ), sat
    yield "batch_key_chainid_collision_free", s, And(
        chainId1 != chainId2, k_commit_1 == k_commit_2
    ), unsat
    yield "batch_key_batch_collision_free", s, And(
        chainId1 == chainId2, batch1 != batch2, k_commit_1 == k_commit_2
    ), unsat
    yield "forced_key_nonce_collision_free", s, And(
        chainId1 == chainId2, nonce1 != nonce2, k_forced_1 == k_forced_2
    ), unsat
    yield "prefix_domain_separation", s, And(
        p1 != p2, k_any_1 == k_any_2
    ), unsat

    # ---- negative controls (drop guard -> overflow / collision becomes sat) ----
    MAX_U64 = 2**64 - 1
    yield "negative_control_overflow_at_boundary", s, And(
        batchNum == MAX_U64, Not(UGT(batchNum + 1, batchNum))
    ), sat
    yield "negative_control_unprefixed_keys_collide", s, And(
        p1 == BitVecVal(PREFIX_BATCH_COMMITMENT, 8),
        p2 == BitVecVal(PREFIX_FORCED_TX, 8),
        p1 != p2,
        Concat(chainId1, batch1) == Concat(chainId2, nonce2),
    ), sat


def run(source=CONTRACT):
    report = {
        "schema": "neo-n4/overflow-safety-model/v1",
        "wholeSystemVerified": False,
        "scope": "Z3 arithmetic overflow safety: batch/block/nonce increments and Concat key non-collision",
        "obligations": [],
        "status": "failed",
        "trustedAssumptions": [
            "handwritten Z3 abstraction of ulong (uint64) arithmetic and Concat(prefix, chainId, id) key encoding",
            "refutation proofs over 64-bit bitvectors; practical batch/block/nonce sequences stay far below 2^63",
            "this models the overflow-safety slice, not full execution semantics or cryptographic identity",
        ],
        "source": str(source),
    }
    try:
        report["sourceSha256"] = check_source(source)
        for name, solver, formula, expected in obligations():
            solver.push()
            solver.add(formula)
            result = solver.check()
            actual = str(result)
            passed = actual == str(expected)
            solver.pop()
            report["obligations"].append(
                {
                    "name": name,
                    "expected": str(expected),
                    "actual": actual,
                    "passed": passed,
                }
            )
        if report["obligations"] and all(o["passed"] for o in report["obligations"]):
            report["status"] = "passed"
    except Exception as error:
        report["error"] = f"{type(error).__name__}: {error}"
    report["exitCode"] = 0 if report["status"] == "passed" else 1
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--output",
        type=Path,
        default=Path(__file__).with_name("overflow-safety-result.json"),
    )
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
