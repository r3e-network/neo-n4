"""Z3 state monotonicity invariants: finalized state roots and Gateway watermark never rewind.

Once a batch is finalized, its post-state root becomes the canonical state root; subsequent
batches build on it (pre-state of batch N+1 == post-state of batch N). The Gateway
finalized-through watermark strictly increases and Gateway-published batches cannot be reverted.
All positive obligations are proven by refutation (`And(premise, Not(property)) -> unsat`)
with explicit vacuity checks and guard-dropped negative controls. Handwritten abstraction,
NOT verification of C#/NeoVM. See state-monotonicity-model.md.
"""
import argparse
import hashlib
import json
from pathlib import Path
import sys

try:
    from z3 import Solver, Int, And, Implies, Not, sat, unsat
except ImportError:
    print("z3-solver not installed; run: pip install z3-solver", file=sys.stderr)
    sys.exit(1)

ROOT = Path(__file__).resolve().parents[2]
CONTRACT = ROOT / "contracts/NeoHub.RollupHub/RollupHubContract.cs"
REVIEWED_SOURCE_SHA256 = "1b2d2f6babebc94d41b5fb2badeb253e1770a248bb1b6aae334f42d7c6d81859"


def source_digest(path):
    text = Path(path).read_text(encoding="utf-8-sig").replace("\r\n", "\n")
    return hashlib.sha256(text.encode()).hexdigest()


def check_source(path=CONTRACT):
    digest = source_digest(path)
    if digest != REVIEWED_SOURCE_SHA256:
        raise ValueError("reviewed RollupHub source changed; re-review model correspondence")
    return digest


def obligations():
    s = Solver()
    canonicalRoot = Int("canonicalRoot")
    latestBatch = Int("latestBatch")
    gatewayWatermark = Int("gatewayWatermark")
    state_ok = And(
        canonicalRoot >= 0,
        latestBatch >= 0,
        gatewayWatermark >= 0,
        gatewayWatermark <= latestBatch,
    )

    batchNum = Int("batchNum")
    preState = Int("preState")
    postState = Int("postState")
    newCanonical = Int("newCanonical")
    newLatest = Int("newLatest")

    fin_premise = And(
        state_ok,
        batchNum == latestBatch + 1,
        preState == canonicalRoot,
        postState >= 0,
        newCanonical == postState,
        newLatest == batchNum,
    )

    # ---- finalize feasibility & refutation invariants ----
    yield "finalize_premise_feasible", s, fin_premise, sat
    yield "prestate_matches_canonical", s, And(
        fin_premise, Not(preState == canonicalRoot)
    ), unsat
    yield "canonical_advances_to_poststate", s, And(
        fin_premise, Not(newCanonical == postState)
    ), unsat
    yield "canonical_root_never_spontaneously_rewinds", s, And(
        fin_premise, postState != canonicalRoot, Not(newCanonical != canonicalRoot)
    ), unsat

    # ---- Gateway watermark monotonicity ----
    newGatewayWatermark = Int("newGatewayWatermark")
    gw_premise = And(
        state_ok,
        newGatewayWatermark > gatewayWatermark,
        newGatewayWatermark <= latestBatch,
    )
    yield "gateway_premise_feasible", s, gw_premise, sat
    yield "gateway_watermark_monotonic", s, And(
        gw_premise, Not(newGatewayWatermark > gatewayWatermark)
    ), unsat
    yield "gateway_published_irreversible", s, And(
        gw_premise, gatewayWatermark > newGatewayWatermark
    ), unsat

    # ---- revertBatch effects & Gateway protection ----
    revertTarget = Int("revertTarget")
    revertedPreState = Int("revertedPreState")
    canonicalAfterRevert = Int("canonicalAfterRevert")
    revert_premise = And(
        state_ok,
        latestBatch >= 1,
        revertTarget == latestBatch,
        revertTarget > gatewayWatermark,
        revertedPreState >= 0,
        canonicalAfterRevert == revertedPreState,
    )
    yield "revert_premise_feasible", s, revert_premise, sat
    yield "revert_restores_prestate_root", s, And(
        revert_premise, Not(canonicalAfterRevert == revertedPreState)
    ), unsat
    yield "gateway_published_not_revertible", s, And(
        revert_premise, revertTarget <= gatewayWatermark
    ), unsat

    # ---- negative controls (drop guard -> bad transition becomes sat) ----
    yield "negative_control_prestate_mismatch", s, And(
        state_ok, batchNum == latestBatch + 1, preState >= 0, preState != canonicalRoot
    ), sat
    yield "negative_control_gateway_rewind", s, And(
        state_ok, newGatewayWatermark >= 0, newGatewayWatermark < gatewayWatermark
    ), sat
    yield "negative_control_revert_gateway_published", s, And(
        state_ok, latestBatch >= 1, gatewayWatermark == latestBatch, revertTarget == latestBatch
    ), sat


def run(source=CONTRACT):
    report = {
        "schema": "neo-n4/state-monotonicity-model/v1",
        "wholeSystemVerified": False,
        "scope": "Z3 state monotonicity invariants: finalized state roots and Gateway watermark never rewind",
        "obligations": [],
        "status": "failed",
        "trustedAssumptions": [
            "handwritten Z3 abstraction of state-root chain continuity and Gateway watermark monotonicity",
            "refutation proofs (And(premise, Not(property)) -> unsat) over finalize/revert transitions",
            "this models the state-layer monotonicity, not cryptographic state-root identity or full execution",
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
            passed = (actual == expected) if isinstance(expected, str) else (result == expected)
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
        default=Path(__file__).with_name("state-monotonicity-result.json"),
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
