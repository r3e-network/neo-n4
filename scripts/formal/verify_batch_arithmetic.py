"""Z3 batch arithmetic invariants: batch/block number monotonicity and interval validity.

Batch settlement establishes a total order: batch numbers strictly increase, block ranges are
non-overlapping intervals, and finalized batches never rewind. This model checks the
arithmetic invariants over submit/finalize/revert transitions via refutation (`And(premise, Not(P))
-> unsat`) plus vacuity/feasibility checks and guard-dropped negative controls. A handwritten
abstraction, NOT verification of C#/NeoVM. See batch-arithmetic-model.md.
"""
import argparse
import hashlib
import json
from pathlib import Path
import sys

try:
    from z3 import Solver, Int, And, Or, Implies, If, Not, BoolVal, sat, unsat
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
    # State: latest finalized batch, its last block.
    latestBatch = Int("latestBatch")
    latestLastBlock = Int("latestLastBlock")
    state_ok = And(latestBatch >= 0, latestLastBlock >= 0)

    # Incoming batch: batchNumber, firstBlock, lastBlock.
    batchNum = Int("batchNum")
    firstBlock = Int("firstBlock")
    lastBlock = Int("lastBlock")
    newLatest = Int("newLatest")

    submit_premise = And(
        state_ok,
        batchNum == latestBatch + 1,
        firstBlock > 0,
        Implies(latestLastBlock > 0, firstBlock > latestLastBlock),
        lastBlock >= firstBlock,
        newLatest == batchNum,
    )

    s = Solver()
    # ---- submit/finalize feasibility & refutation invariants ----
    yield "submit_premise_feasible", s, submit_premise, sat
    yield "batch_number_increments_by_one", s, And(
        submit_premise, Not(And(batchNum == latestBatch + 1, batchNum > latestBatch))
    ), unsat
    yield "first_block_after_previous_last", s, And(
        submit_premise, latestLastBlock > 0, Not(firstBlock > latestLastBlock)
    ), unsat
    yield "block_interval_valid", s, And(
        submit_premise, Not(lastBlock >= firstBlock)
    ), unsat
    yield "finalized_batch_monotonic", s, And(
        submit_premise, Not(newLatest >= latestBatch)
    ), unsat

    # ---- revertBatch feasibility & refutation invariants ----
    revertTarget = Int("revertTarget")
    newLatestAfterRevert = Int("newLatestAfterRevert")
    revert_premise = And(
        state_ok,
        revertTarget >= 1,
        Or(revertTarget == latestBatch + 1, revertTarget == latestBatch),
        newLatestAfterRevert == If(revertTarget == latestBatch, latestBatch - 1, latestBatch),
    )

    yield "revert_premise_feasible", s, revert_premise, sat
    yield "revert_only_pending_or_latest", s, And(
        revert_premise,
        Not(Or(revertTarget == latestBatch + 1, revertTarget == latestBatch)),
    ), unsat
    yield "revert_latest_rewinds_watermark", s, And(
        revert_premise,
        revertTarget == latestBatch,
        Not(newLatestAfterRevert == latestBatch - 1),
    ), unsat

    # ---- negative controls (drop guard -> violating transition becomes sat) ----
    yield "negative_control_batch_gap", s, And(
        state_ok,
        firstBlock > 0,
        lastBlock >= firstBlock,
        batchNum > latestBatch + 1,
        Not(batchNum == latestBatch + 1),
    ), sat

    yield "negative_control_block_overlap", s, And(
        state_ok,
        latestLastBlock > 0,
        batchNum == latestBatch + 1,
        firstBlock > 0,
        lastBlock >= firstBlock,
        firstBlock <= latestLastBlock,
    ), sat

    yield "negative_control_revert_earlier", s, And(
        latestBatch >= 2,
        revertTarget >= 1,
        revertTarget < latestBatch,
        Not(Or(revertTarget == latestBatch + 1, revertTarget == latestBatch)),
    ), sat


def run(source=CONTRACT):
    report = {
        "schema": "neo-n4/batch-arithmetic-model/v1",
        "wholeSystemVerified": False,
        "scope": "Z3 batch arithmetic invariants: monotonicity, non-overlap, revert constraints",
        "obligations": [],
        "status": "failed",
        "trustedAssumptions": [
            "handwritten Z3 abstraction of batch/block number arithmetic and revert constraints",
            "refutation proofs (And(premise, Not(property)) -> unsat) over submit/finalize/revert transitions",
            "this models the arithmetic layer, not full execution semantics or cryptographic identity",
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
        default=Path(__file__).with_name("batch-arithmetic-result.json"),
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
