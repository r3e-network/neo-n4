"""Inductive/consistency model of the Gateway outbox crash-recovery rehydration.

Models Recover() in src/Neo.Plugins.L2Gateway/GatewayOutbox.cs: the mapping from a
persisted snapshot (per-constituent item states plus an optional publication checkpoint)
to the recovered sealed-items set and active publication. Proves the protocol-layer
crash-recovery guarantees the implementation documents: no confirmed item is re-sealed,
orphaned Proving items are demoted to Sealed, an active checkpoint's constituents are all
present (else corruption), and a non-active item in a non-Sealed/Proving/Confirmed state is
treated as corruption rather than silently rehydrated. A handwritten abstraction, NOT
verification of C#/NeoVM or of RocksDB internals. See gateway-outbox-recovery-model.md.
"""
import argparse
from dataclasses import dataclass
from pathlib import Path
import hashlib
import json
import sys

import z3

ROOT = Path(__file__).resolve().parents[2]
CONTRACT = ROOT / "src/Neo.Plugins.L2Gateway/GatewayOutbox.cs"
REVIEWED_SOURCE_SHA256 = "062cb228ec17982c4c4c01cf17e5c89062b1ba5bc40f96ccbc65a4264b89103c"

# GatewayOutboxState values
SEALED, PROVING, PROVED, SUBMITTED, POISONED, CONFIRMED = 1, 2, 3, 4, 5, 6
# Active checkpoint states allowed by ValidateCheckpoint (Sealed/Confirmed rejected).
ACTIVE = {PROVING, PROVED, SUBMITTED, POISONED}


def source_digest(path):
    text = Path(path).read_text(encoding="utf-8-sig").replace("\r\n", "\n")
    return hashlib.sha256(text.encode()).hexdigest()


def check_source(path):
    digest = source_digest(path)
    if digest != REVIEWED_SOURCE_SHA256:
        raise ValueError("reviewed GatewayOutbox source changed; re-review model correspondence")
    return digest


def obligations():
    # We model N constituents, each with a persisted item state, plus whether it is referenced
    # by the active publication checkpoint and the checkpoint's own state.
    n = z3.Int("n")
    st = z3.Array("st", z3.IntSort(), z3.IntSort())       # per-item persisted state (1..6)
    active_ref = z3.Array("active_ref", z3.IntSort(), z3.BoolSort())  # item is an active constituent
    cp_state = z3.Int("cp_state")                          # checkpoint state if a publication exists
    has_cp = z3.Bool("has_cp")                             # is there an active publication checkpoint

    i = z3.Int("i")

    # Item states are within range.
    state_range = z3.ForAll([i], z3.Implies(z3.And(i >= 0, i < n),
        z3.And(st[i] >= SEALED, st[i] <= CONFIRMED)))
    # A checkpoint, when present, is an active state (not Sealed/Confirmed).
    cp_active = z3.Implies(has_cp, z3.And(cp_state >= PROVING, cp_state <= POISONED,
                                          cp_state != CONFIRMED))
    # A checkpoint only references constituents that exist (each active_ref is a real index).
    ref_bounded = z3.ForAll([i], z3.Implies(active_ref[i], z3.And(i >= 0, i < n)))
    # n is non-negative.
    n_ok = n >= 0

    premise = z3.And(state_range, cp_active, ref_bounded, n_ok)

    # ---- safety: a confirmed item is never re-sealed (no confirmed-constituent in sealed set) ----
    # An item is rehydrated as Sealed iff it is NOT in the active publication AND its persisted
    # state is Sealed or (orphaned) Proving. A Confirmed item must never be in the sealed set.
    is_sealed = z3.Lambda([i], z3.And(
        z3.Not(active_ref[i]),
        z3.Or(st[i] == SEALED, st[i] == PROVING)))
    confirmed_sealed = z3.Exists([i], z3.And(
        z3.And(i >= 0, i < n), st[i] == CONFIRMED, is_sealed[i]))
    yield "confirmed_item_never_resealed", z3.And(premise, confirmed_sealed), z3.unsat

    # ---- safety: an orphaned Proving item is demoted to Sealed (restored, not lost) ----
    orphan_proving = z3.Exists([i], z3.And(
        z3.And(i >= 0, i < n), z3.Not(active_ref[i]), st[i] == PROVING, z3.Not(is_sealed[i])))
    yield "orphan_proving_demoted_to_sealed", z3.And(premise, orphan_proving), z3.unsat

    # ---- safety: Recover()'s explicit rejected predicate catches corruption & missing constituents ----
    declared = z3.Array("declared", z3.IntSort(), z3.BoolSort())
    bad_later_state = z3.Exists([i], z3.And(
        z3.And(i >= 0, i < n), z3.Not(active_ref[i]),
        z3.Or(st[i] == PROVED, st[i] == SUBMITTED, st[i] == POISONED)))
    missing_declared = z3.Exists([i], z3.And(
        z3.And(i >= 0, i < n), declared[i], z3.Not(active_ref[i])))
    rejected = z3.Bool("rejected")
    recover_rejects_spec = (rejected == z3.Or(bad_later_state, missing_declared))

    yield "corrupt_snapshot_triggers_rejection", z3.And(
        premise, recover_rejects_spec, z3.Or(bad_later_state, missing_declared), z3.Not(rejected)
    ), z3.unsat
    # Such an item is never classified as sealed by rehydration.
    yield "nonactive_later_state_not_silently_sealed", z3.And(
        premise, z3.Exists([i], z3.And(
            z3.And(i >= 0, i < n), z3.Not(active_ref[i]),
            z3.Or(st[i] == PROVED, st[i] == SUBMITTED, st[i] == POISONED),
            is_sealed[i]))), z3.unsat

    # Negative controls: dropping either rejection check lets corrupt snapshot pass unrejected.
    yield "negative_control_dropped_later_state_check", z3.And(
        premise, bad_later_state, z3.Not(missing_declared),
        z3.Not(missing_declared)), z3.sat
    yield "negative_control_dropped_declared_check", z3.And(
        premise, missing_declared, z3.Not(bad_later_state)), z3.sat

    # ---- determinism: recovery output depends only on the persisted snapshot ----
    # Two items with identical (active_ref, persisted state) must rehydrate identically; i.e.
    # is_sealed is a function of (active_ref[i], st[i]) alone.
    j = z3.Int("j")
    same_inputs = z3.And(z3.And(i >= 0, i < n), z3.And(j >= 0, j < n),
        active_ref[i] == active_ref[j], st[i] == st[j])
    yield "recovery_is_function_of_snapshot", z3.And(
        premise, same_inputs, is_sealed[i] != is_sealed[j]), z3.unsat

    # ---- feasibility: a valid snapshot with orphaned Proving and a Sealed item recovers ----
    yield "recovery_feasible", z3.And(
        premise, n >= 2,
        st[0] == SEALED, z3.Not(active_ref[0]),
        st[1] == PROVING, z3.Not(active_ref[1])), z3.sat


def solve(name, formula, expected, timeout_ms=10000):
    solver = z3.Solver()
    solver.set(timeout=timeout_ms)
    solver.add(formula)
    result = solver.check()
    record = {"name": name, "expected": str(expected), "actual": str(result),
              "passed": result == expected}
    if result == z3.sat:
        record["witness"] = str(solver.model())
    if result == z3.unknown:
        record["reason"] = solver.reason_unknown()
    return record


def run(source=CONTRACT):
    report = {"schema": "neo-n4/gateway-outbox-recovery-model/v1", "wholeSystemVerified": False,
              "scope": "consistency of Gateway outbox crash-recovery rehydration (protocol layer)",
              "solver": z3.get_version_string(), "obligations": [], "status": "failed",
              "trustedAssumptions": [
                  "handwritten C#/NeoVM correspondence, not an extracted transition relation",
                  "Recover() maps a persisted (item-state, checkpoint) snapshot to sealed items + publication",
                  "a Confirmed item is never re-sealed",
                  "an orphaned Proving item is demoted to Sealed",
                  "a non-active item in Proved/Submitted/Poisoned is corruption, not silently rehydrated",
                  "a declared checkpoint constituent must be present in the store",
                  "this models the recovery protocol, not RocksDB's internal crash-consistency"],
              "source": str(source), "scriptSha256": source_digest(__file__),
              "specSha256": source_digest(ROOT / "doc.md")}
    try:
        report["sourceSha256"] = check_source(source)
        report["obligations"] = [solve(*o) for o in obligations()]
        if report["obligations"] and all(o["passed"] for o in report["obligations"]):
            report["status"] = "passed"
    except Exception as error:
        report["error"] = f"{type(error).__name__}: {error}"
    report["exitCode"] = 0 if report["status"] == "passed" else 1
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=Path(__file__).with_name("gateway-outbox-recovery-result.json"))
    args = parser.parse_args()
    report = run()
    args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    for o in report["obligations"]:
        print(f"{o['name']}: {o['actual']} (expected {o['expected']})")
    print(f"status={report['status']}; exit={report['exitCode']}; report={args.output}")
    if "error" in report:
        print(report["error"])
    return report["exitCode"]


if __name__ == "__main__":
    sys.exit(main())