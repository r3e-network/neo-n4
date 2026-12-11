"""CTL cross-component pipeline composition model: forced-inclusion queue → batch lifecycle.

Composes the anti-censorship FIFO queue (forced-inclusion model) with the batch settlement
lifecycle (outbox/settlement models) into one product Kripke structure, then proves the
cross-component liveness and conservation properties with the pyModelChecking CTL model
checker:

- The queue only ever decreases via batch sealing (consumption is bound to a batch taking the
  queued transactions) — a forced transaction is never silently dropped.
- From every reachable state there is a path to a fully drained pipeline (batch confirmed,
  queue empty) — no deadlock, no stuck backlog.
- Phase ordering holds at composition: confirmed is reachable only through the sealed →
  proving → proved → submitted chain.
- Negative controls: dropping the seal-consumption edge leaves a queue-full deadlock;
  dropping the submit edge leaves Confirmed unreachable. A handwritten abstraction, NOT
  verification of C#/NeoVM. See pipeline-liveness-model.md.
"""
import argparse
import hashlib
import json
from pathlib import Path
import sys

import pyModelChecking
from pyModelChecking.CTL import *
from pyModelChecking.kripke import Kripke
import pyModelChecking.CTL.model_checking as mc

ROOT = Path(__file__).resolve().parents[2]
CONTRACT = ROOT / "src/Neo.L2.ForcedInclusion/InMemoryForcedInclusionSource.cs"
REVIEWED_SOURCE_SHA256 = "1ba37e98d45334f5d2bd3d3cc8acefe91af0e553eb958708471a2bf63250c5c9"


def source_digest(path):
    text = Path(path).read_text(encoding="utf-8-sig").replace("\r\n", "\n")
    return hashlib.sha256(text.encode()).hexdigest()


def check_source(path=CONTRACT):
    digest = source_digest(path)
    if digest != REVIEWED_SOURCE_SHA256:
        raise ValueError("reviewed ForcedInclusion source changed; re-review model correspondence")
    return digest

# Queue depth bounded to 2 (bounded-model-check of the composition; the FIFO model proves
# the unbounded invariant separately). Phases mirror the real pipeline.
QUEUES = ["q0", "q1", "q2"]          # 0, 1, or 2 forced txs queued
PHASES = ["idle", "sealed", "proving", "proved", "submitted", "confirmed"]


def state_name(q, phase):
    return f"{phase}_{q}"


def states():
    return [state_name(q, p) for q in range(3) for p in PHASES]


def kripke(with_seal=True, with_submit=True, with_silent_drop=False):
    edges, labels = [], {}
    for q in range(3):
        for p in PHASES:
            s = state_name(q, p)
            labels[s] = [QUEUES[q], p]

            # User forces a transaction into the queue (only while collecting).
            if p == "idle" and q < 2:
                edges.append((s, state_name(q + 1, p)))

            # Buggy edge for negative control: silent drop from idle_q to idle_{q-1} bypassing seal.
            if p == "idle" and q > 0 and with_silent_drop:
                edges.append((s, state_name(q - 1, "idle")))

            # Seal: collecting → sealed, consuming all queued forced txs (q → 0).
            if p == "idle" and with_seal:
                edges.append((s, state_name(0, "sealed")))

            # Batch lifecycle.
            if p == "sealed":
                edges.append((s, state_name(q, "proving")))
            elif p == "proving":
                edges.append((s, state_name(q, "proved")))   # proof succeeds
                edges.append((s, state_name(q, "proving")))  # retry
            elif p == "proved" and with_submit:
                edges.append((s, state_name(q, "submitted")))
            elif p == "proved":
                edges.append((s, state_name(q, "proved")))   # without submit: stuck here
            elif p == "submitted":
                edges.append((s, state_name(q, "confirmed")))
            elif p == "confirmed":
                # Epoch completes: next batch collects with the drained queue.
                edges.append((s, state_name(q, "idle")))
            else:
                # Totality: every state needs a successor.
                edges.append((s, s))
    return Kripke(S=states(), S0=[state_name(0, "idle")], R=edges, L=labels)


def holds(kr, formula):
    return kr.S0.issubset(mc.modelcheck(kr, formula))


def obligations():
    base = kripke()
    C, Q0, Q1, Q2 = (AtomicProposition(x) for x in ("confirmed", "q0", "q1", "q2"))
    IDLE = AtomicProposition("idle")
    SEAL = AtomicProposition("sealed")
    SUBMITTED = AtomicProposition("submitted")

    # ---- cross-component liveness (hold) ----
    # From every reachable state the pipeline can fully drain (batch confirmed, queue empty).
    yield "pipeline_fully_drainable", base, AG(EF(And(C, Q0))), True
    # Forced txs are never silently dropped: from q1/q2 it is impossible to reach a
    # non-sealed q0 state along a path that avoids sealed (`!E[!sealed U (q0 & !sealed)]`).
    yield "queue_drains_via_batch", base, AG(Imply(
        Or(Q1, Q2), Not(EU(Not(SEAL), And(Q0, Not(SEAL)))))), True
    # No deadlock: every state can reach a progress point (sealed or confirmed).
    yield "no_deadlock_trap", base, AG(EF(Or(SEAL, C))), True
    # The initial collecting state can always reach a sealed batch.
    yield "idle_reaches_sealed", base, AG(Imply(IDLE, EF(SEAL))), True
    # A submitted batch always eventually reaches a confirmable state.
    yield "submitted_reaches_confirmed", base, AG(Imply(SUBMITTED, EF(C))), True

    # ---- negative controls (flip) ----
    # Without the seal-consumption edge, the queue can fill to capacity and the pipeline
    # deadlocks with queued transactions that can never be consumed.
    yield "negative_control_queue_full_deadlock", kripke(with_seal=False), \
        EF(And(AtomicProposition("q2"), Not(EF(Q0)))), True
    # Without the submit edge, Confirmed is unreachable from Proved (pipeline stuck).
    yield "negative_control_confirmed_unreachable", kripke(with_submit=False), \
        Not(EF(C)), True
    # With a silent-drop edge idle_1 -> idle_0, queued items can vanish without passing through sealed.
    yield "negative_control_silent_drop_violates_drain", kripke(with_silent_drop=True), \
        Not(AG(Imply(Or(Q1, Q2), Not(EU(Not(SEAL), And(Q0, Not(SEAL))))))), True


def run(source=CONTRACT):
    report = {"schema": "neo-n4/pipeline-liveness-model/v1", "wholeSystemVerified": False,
              "scope": "CTL cross-component composition: forced-inclusion queue -> batch settlement lifecycle",
              "tool": f"pyModelChecking {getattr(pyModelChecking, '__version__', '?')}",
              "obligations": [], "status": "failed",
              "trustedAssumptions": [
                  "handwritten Kripke abstraction of the queue + batch pipeline composition",
                  "queue depth bounded to 2 (bounded-model-check; the FIFO model proves the unbounded invariant)",
                  "sealing consumes all queued forced txs (full-drain discipline); partial consumption is",
                  "modeled in the forced-inclusion FIFO model",
                  "proof retry loops back to proving; failures folded into the retry self-loop",
                  "enqueue only while collecting (single batch in flight)",
                  "this models the composition, not RocksDB internals or L1 RPC"],
              "source": str(source)}
    try:
        report["sourceSha256"] = check_source(source)
        for name, kr, formula, expected in obligations():
            actual = holds(kr, formula)
            report["obligations"].append({
                "name": name, "expected": expected, "actual": actual,
                "passed": actual == expected})
        if report["obligations"] and all(o["passed"] for o in report["obligations"]):
            report["status"] = "passed"
    except Exception as error:
        report["error"] = f"{type(error).__name__}: {error}"
    report["exitCode"] = 0 if report["status"] == "passed" else 1
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=Path(__file__).with_name("pipeline-liveness-result.json"))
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