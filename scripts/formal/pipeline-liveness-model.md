# Cross-component pipeline liveness model — 2026-09-18 (v2: 2026-12-14)

CTL temporal-logic composition model of the sequencer batch pipeline: the anti-censorship
forced-inclusion FIFO queue **composed with** the batch settlement lifecycle, checked with
the pyModelChecking model checker over a product Kripke structure. This extends the
single-component outbox liveness model to the **cross-component composition** slice.

## Composition

States are `(queueDepth ∈ {0,1,2}, phase ∈ {idle, sealed, proving, proved, submitted,
confirmed}, carried ∈ {0,1,2})` — 18 states. A collecting state holds the queue depth and
carries nothing; an in-flight state has drained the queue into the batch and records how
many forced transactions that batch carries. Transitions: users enqueue forced txs while
collecting; sealing a batch drains the entire queue into it (full-drain discipline); the
batch then proves (with retry self-loop), is submitted, confirmed, and the epoch completes
back to collecting. Finality acknowledges the carried transactions, which leave the system.
The Kripke structure is total (every state has a successor).

## Established cross-component properties

- **Pipeline fully drainable**: `AG EF(confirmed ∧ queue-empty)` — from every reachable state
  there is a path to a fully drained pipeline (batch confirmed, queue empty).
- **Queue drains via batch**: `AG(queue-nonempty → ¬E[¬sealed U (queue-empty ∧ ¬sealed)])` —
  queued forced transactions are consumed only by a batch taking them; they are never
  silently dropped.
- **No deadlock trap**: `AG EF(sealed ∨ confirmed)`.
- `AG(idle → EF(sealed))` and `AG(submitted → EF(confirmed))` — every phase advances.
- **Rollback restores exactly what the batch carried** (v2): `AG(carried=1 ∧ in-flight →
  EX(idle ∧ queue=1))` and the same for two — a governance rollback never drops a forced
  transaction, and the self-test `test_rollback_cannot_invent_queue_depth` pins that it
  never queues more than the reverted batch carried.
- **A restarted node still drains** (v2): `AG(idle ∧ queue-nonempty → EF(confirmed ∧
  queue-empty))`.

Five negative controls flip: without the seal-consumption edge, a queue-full deadlock
(queued transactions that can never be consumed) is reachable; without the submit edge,
Confirmed is unreachable from the whole pipeline; a silent-drop edge lets queued items
vanish without passing through sealed; and a rollback that discards the carried
transactions breaks both restore obligations.

`verify_pipeline_liveness.py` has 13 obligations (8 cross-component liveness/rollback,
5 negative controls), all pass. `pipeline-liveness-result.json` records tool, scope and
trusted assumptions. Six self-tests verify all obligations, the load-bearing behavior of the
restore property, the restore upper bound, the initial-state set, source drift and tool
importability.

## v2 change: rollback and restart recovery (2026-12-14)

`REVIEWED_SOURCE_SHA256` moved from `1ba37e98…` to `2855d8db…` together with a model
extension, **not** a digest-only refresh. `InMemoryForcedInclusionSource` became an
`IRevertibleForcedInclusionSource`: it archives every enqueued entry under `FIQA`, restores
reverted entries from `FIRQ` records in the constructor, and re-opens them through
`RestoreRevertedTransactions`. The v1 Kripke structure could not express any of that:

- it had no rollback edge, so a reverted batch's forced transactions were unobservable;
- it modelled sealing as queue consumption, whereas the implementation drains **without**
  removing — entries stay pending until `MarkConsumed` runs at L1 finality, so an in-flight
  batch is the holder of those transactions and the queue is empty;
- it fixed the initial state to the empty queue, whereas a node restarted onto restored
  `FIRQ` entries starts non-empty.

What was re-proved: all five v1 obligations still hold over the extended structure, and the
three new obligations above were added. The restore obligations were checked to be
load-bearing rather than vacuous — `holds` flips to `False` when the rollback edge is removed
or when it restores zero, and every one of the 18 states is reachable.

One honest caveat: making every collecting depth an initial state does **not** change any
proof result here, because all 18 states are already reachable from the empty queue. It
states the restart assumption explicitly rather than widening coverage.

## Honest scope

This covers the **two-component sequencer pipeline composition** (queue × batch lifecycle).
It does not model full multi-component network composition (Gateway federation, multi-chain
routing), network-time liveness, SP1 proof liveness, or Byzantine-fault scenarios. The queue
is bounded to depth 2 (bounded-model-check; the unbounded FIFO invariant is proved separately
in forced-inclusion-model.md); sealing drains all queued txs (full-drain discipline; the
FIFO model covers partial consumption). Retry failures are folded into a proving self-loop.
Rollback is modelled as a single atomic restore of the carried transactions; the
`ForcedQueueChanges` atomicity and the `FIRQ`/`FIQA` record encoding are covered by unit
tests, not by this model.

## Reproduce

```sh
.venv-formal/bin/python -m unittest discover -s scripts/formal -p 'test_*.py' -v
.venv-formal/bin/python scripts/formal/verify_pipeline_liveness.py
```

On Windows use `.venv-formal/Scripts/python`. Requires `pyModelChecking==1.3.4`.
