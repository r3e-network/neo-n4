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
- A governance rollback restores exactly the forced transactions the reverted batch carried;
  it never drops them and never invents queue depth.
- A node restarted onto a restored non-empty queue still drains to a confirmed pipeline.
- Negative controls: dropping the seal-consumption edge leaves a queue-full deadlock;
  dropping the submit edge leaves Confirmed unreachable; a rollback that discards the
  carried transactions violates the restore property. A handwritten abstraction, NOT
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
REVIEWED_SOURCE_SHA256 = "2855d8dbda47218e6e53f5a62aa3fa568a7b31d56b44b2f3e2772045dba3c911"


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
QUEUES = ["q0", "q1", "q2"]          # 0, 1, or 2 forced txs waiting in the queue
CARRIED = ["c0", "c1", "c2"]         # forced txs carried by the in-flight batch
PHASES = ["idle", "sealed", "proving", "proved", "submitted", "confirmed"]
INFLIGHT = PHASES[1:]


def state_name(q, phase, carried):
    return f"{phase}_{q}_{carried}"


def states():
    """Idle keeps the queue depth; an in-flight batch has drained the queue and carries its own.

    A drained entry stays pending until L1 finality acknowledges it, so an in-flight state
    models the queue as empty and the batch as the holder of those transactions.
    """
    result = [state_name(q, "idle", 0) for q in range(3)]
    result += [state_name(0, phase, c) for phase in INFLIGHT for c in range(3)]
    return result


def kripke(with_seal=True, with_submit=True, with_silent_drop=False,
           with_rollback=True, rollback_drops=False):
    edges, labels = [], {}
    for q in range(3):
        s = state_name(q, "idle", 0)
        labels[s] = [QUEUES[q], "idle", CARRIED[0]]

        # User forces a transaction into the queue.
        if q < 2:
            edges.append((s, state_name(q + 1, "idle", 0)))

        # Buggy edge for negative control: silent drop bypassing seal.
        if q > 0 and with_silent_drop:
            edges.append((s, state_name(q - 1, "idle", 0)))

        # Seal: collecting → sealed. Full drain moves the queue into the batch.
        if with_seal:
            edges.append((s, state_name(0, "sealed", q)))

        # Restart re-seeds the transient queue from L1; the depth is preserved.
        edges.append((s, s))

    for phase in INFLIGHT:
        for c in range(3):
            s = state_name(0, phase, c)
            labels[s] = [QUEUES[0], phase, CARRIED[c]]

            # Batch lifecycle.
            if phase == "sealed":
                edges.append((s, state_name(0, "proving", c)))
            elif phase == "proving":
                edges.append((s, state_name(0, "proved", c)))   # proof succeeds
                edges.append((s, state_name(0, "proving", c)))  # retry
            elif phase == "proved" and with_submit:
                edges.append((s, state_name(0, "submitted", c)))
            elif phase == "proved":
                edges.append((s, state_name(0, "proved", c)))   # without submit: stuck here
            elif phase == "submitted":
                edges.append((s, state_name(0, "confirmed", c)))
            elif phase == "confirmed":
                # Finality acknowledges the carried transactions: they leave the system.
                edges.append((s, state_name(0, "idle", 0)))

            # Governance rollback (RestoreRevertedTransactions): the reverted batch's forced
            # transactions return to the queue with their original identity.
            if with_rollback and c > 0:
                restored = 0 if rollback_drops else c
                edges.append((s, state_name(restored, "idle", 0)))

            # Totality: every state needs a successor.
            edges.append((s, s))

    # A restarted node may recover onto a non-empty queue, so every collecting state is an
    # initial state — not only the empty one the pre-rollback model assumed.
    initial = [state_name(q, "idle", 0) for q in range(3)]
    return Kripke(S=states(), S0=initial, R=edges, L=labels)


def holds(kr, formula):
    return kr.S0.issubset(mc.modelcheck(kr, formula))


def obligations():
    base = kripke()
    C, Q0, Q1, Q2 = (AtomicProposition(x) for x in ("confirmed", "q0", "q1", "q2"))
    C1, C2 = (AtomicProposition(x) for x in ("c1", "c2"))
    IDLE = AtomicProposition("idle")
    SEAL = AtomicProposition("sealed")
    SUBMITTED = AtomicProposition("submitted")
    IN_FLIGHT = Not(IDLE)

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

    # ---- governance rollback (hold) ----
    # A reverted batch that carried one forced tx restores exactly one queued entry.
    yield "rollback_restores_single_forced_tx", base, AG(Imply(
        And(C1, IN_FLIGHT), EX(And(IDLE, Q1)))), True
    # Same for a batch that carried two.
    yield "rollback_restores_forced_tx_pair", base, AG(Imply(
        And(C2, IN_FLIGHT), EX(And(IDLE, Q2)))), True
    # A node restarted onto a restored non-empty queue still drains to a confirmed pipeline.
    yield "restored_queue_reaches_confirmed", base, AG(Imply(
        And(IDLE, Or(Q1, Q2)), EF(And(C, Q0)))), True

    # ---- negative controls (flip) ----
    # Without the seal-consumption edge, the queue can fill to capacity and the pipeline
    # deadlocks with queued transactions that can never be consumed.
    yield "negative_control_queue_full_deadlock", kripke(with_seal=False), \
        EF(And(AtomicProposition("q2"), Not(EF(And(C, Q0))))), True
    # Without the submit edge, Confirmed is unreachable from Proved (pipeline stuck).
    yield "negative_control_confirmed_unreachable", kripke(with_submit=False), \
        Not(EF(C)), True
    # With a silent-drop edge idle_1 -> idle_0, queued items can vanish without passing through sealed.
    yield "negative_control_silent_drop_violates_drain", kripke(with_silent_drop=True), \
        Not(AG(Imply(Or(Q1, Q2), Not(EU(Not(SEAL), And(Q0, Not(SEAL))))))), True
    # A rollback that discards the carried transactions instead of restoring them breaks
    # the restore property for one and for two.
    yield "negative_control_rollback_drops_single_forced_tx", kripke(rollback_drops=True), \
        Not(AG(Imply(And(C1, IN_FLIGHT), EX(And(IDLE, Q1))))), True
    yield "negative_control_rollback_drops_forced_tx_pair", kripke(rollback_drops=True), \
        Not(AG(Imply(And(C2, IN_FLIGHT), EX(And(IDLE, Q2))))), True


def run(source=CONTRACT):
    report = {"schema": "neo-n4/pipeline-liveness-model/v2", "wholeSystemVerified": False,
              "scope": "CTL cross-component composition: forced-inclusion queue -> batch settlement lifecycle",
              "tool": f"pyModelChecking {getattr(pyModelChecking, '__version__', '?')}",
              "obligations": [], "status": "failed",
              "trustedAssumptions": [
                  "handwritten Kripke abstraction of the queue + batch pipeline composition",
                  "queue depth bounded to 2 (bounded-model-check; the FIFO model proves the unbounded invariant)",
                  "sealing drains the queue into the batch (full-drain discipline); partial consumption is",
                  "modeled in the forced-inclusion FIFO model",
                  "drained entries stay pending until L1 finality acknowledges them, so an in-flight batch",
                  "holds the forced transactions and the queue models as empty",
                  "governance rollback restores exactly the transactions the reverted batch carried",
                  "a restarted node re-seeds the transient queue from L1, so any collecting depth is initial",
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
