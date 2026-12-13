# Architecture Walkthrough

> Narrative tour through the codebase, mapping `doc.md` sections to actual files.
> If you only read one architecture doc, this is the one.

## Layered diagram

<p align="center">
  <img src="figures/architecture.svg" alt="Neo Elastic Network architecture: L1 NeoHub anchor, optional Phase 5 Neo Gateway, and N elastic L2 chains" width="900">
</p>

## Walk #1: a transaction's life on an L2 chain

<p align="center">
  <img src="figures/tx-lifecycle.svg" alt="Transaction lifecycle: nine stages from user submission, through dBFT sequencing, batch execution, sealing, proving, submission, L1 verification, finalization, and eventual withdrawal claim" width="900">
</p>

This is the hot path. The user submits a transaction; we follow it through every
component until the L1 commit lands.

### 1. User submits transaction (off-chain)

The user signs a tx and pushes it to the L2 mempool over RPC. Standard Neo flow — neo's
RpcServer plugin handles it, no neo4 code in this step.

### 2. dBFT sequencer (committee mode)

`Neo.Plugins.DBFTPlugin` selects the next block proposer through
`NativeContract.NEO.GetNextBlockValidators`. **Who is allowed to propose** is governed by
`NeoHub.SequencerRegistry` on L1: an `ISequencerCommitteeProvider` computes the intended active
set, `neo-stack` commits it through a governed L2 native transaction, and DBFT reads only the
finalized `L2SystemConfigContract` state.

### 3. Block commit hook

`Neo.Plugins.L2Batch.L2BatchPlugin` subscribes to `Neo.Ledger.Blockchain.Committed`. Each
committed block is appended to a `Neo.L2.Batch.BatchBuilder`. The plugin seals when
it reaches `MaxBlocksPerBatch`, `MaxTransactionsPerBatch` or `MaxBatchAgeMillis`.

`BatchSealer` captures each transaction before reading the next or polling L1.
If appending to an open batch fails during the threshold check or sealing, retry
the same block. Earlier blocks and L1 reservations remain in place.

Wire deposits and router calls before installing the sink. Separate calls to
`WireL1MessageInbox` retain previously bound sources. Each source's selection
is captured before polling the next one. If a new batch fails before sealing,
retry the same block. Failed releases are reported with the original error.
The drain retries outstanding cleanup before reserving new messages. This
retry state lives in memory and survives a branch switch in the same plugin.

For a pending sealed batch, use `TryRetryPendingSealedBatch()`. If persistence
threw, the plugin attempts both releases and retries the same artifact. If the
sink returned successfully, the plugin keeps the post-state root on that branch
and retries idempotent source confirmation. A branch replacement discards that
root. On restart, the plugin validates the recovered history before confirming
either source. Deposits and calls may share a nonce. Recovery still scans all
committed artifacts.

During startup, the settlement plugin passes messages from each artifact
directly to the batch plugin. It checks duplicate slots before restoring
execution state, even without a router. Built-in routers retain a nonce and
a canonical digest per recovered call. Custom routers receive independent
full snapshots. Only a complete scan can confirm messages. If event marker
cleanup fails, retry recovery from the same committed history. Earlier
deletes can persist, and repeating them on missing keys creates no RocksDB
write. The scan still takes time proportional to history, and the number of
retained call identities grows with the number of calls.

Provider callbacks may read status synchronously. A callback must return
before submitting a block, retrying a pending batch or changing the plugin's
configuration. A nested write or an async status query that would wait on the
calling operation throws `InvalidOperationException`. This check follows the
.NET execution context through async continuations. Independent callers queue
normally. Use `OnBatchSealed` to submit work after acknowledgement. Direct
`BatchSealer` callers must serialize access themselves.

Recovery requires an empty inbox history when there is no checkpoint. The
last block must fit a Neo block index. A feed starting at block zero can
produce at most `LastBlock + 1` batches. Before releasing the active batch's
reservations, rollback checks the chain, retained state root and checkpoint.

Builder collection views capture the current prefix. Read the property again
to include later appends. Reading an item returns independent bytes and Neo
hashes. `SealedBatch` uses the captured transaction order to build forced
inclusion paths once. Imported paths must match the canonical tree.

### 4. Batch executor + state evolution

`Neo.L2.Executor.ReferenceBatchExecutor.ApplyBatchAsync`:
- Validates the timeline and decodes Neo transactions before any writes.
- With a built-in Neo executor and state-backed oracle, checks the full pre-state
  root and binds the inbox and oracle to a private snapshot. Applies L1 messages
  there first. Each successful transaction commits only to this staged view.
  Later transactions can read its updates.
- Builds `CanonicalExecutionEffects` V1 once per successful transaction. Both the
  ApplicationEngine compatibility executor and the PolkaVM/RISC-V executor use this
  same object for receipt hashes and downstream notification effects.
- Folds transaction and receipt hashes into two incremental Merkle roots.
  Withdrawal and outbound message trees are created on first use. Absent
  effects have separate zero roots.
- Freezes the staged view before resolving `postStateRoot` via `IPostStateRootOracle`.
  The managed batch publishes only if the complete pre-state still matches.
  A conflict discards the staged state and releases nonce reservations. Custom
  executors own their state and commit boundaries.

The proving boundary is documented in [`src/Neo.L2.Executor/SPEC.md`](../src/Neo.L2.Executor/SPEC.md).
Anything outside that contract (P2P, RPC, mempool, plugins, logging, wallet, on-disk DB)
is NOT proven.

### 5. From a sealed batch to a durable witness

`L2BatchPlugin` hands a `SealedBatch` to `L2SettlementPlugin.PersistAsync`.
`CanonicalSettlementPipeline` checks the predecessor and genesis anchor, executes the batch,
publishes the canonical payload to DA, validates the receipt, then commits and reads back the
immutable witness. The SP1 state handoff uses the verified witness. The caller receives the
post-state root only after that handoff succeeds.

Before execution, the pipeline encodes the payload and checks each L1
message against the committed prefix for this chain. A nonce used by a
deposit can also identify a call. Reusing the same type and nonce in a new
batch fails even if the payload differs. An exact retry of the original
batch can finish an interrupted state commit. Independent DA recovery
checks the same slots after reading the payload and before executing it.

For forced transactions, the index keeps the last committed queue nonce.
Each new nonempty range must start above it. Batches without forced entries
leave that value unchanged. `ForcedQueueBinding` checks continuity within
each batch. L1 verifies the exact head and transaction hashes under §15.4.
After rollback the index uses only the retained prefix, so a replacement
batch can include the reverted entries.

Startup builds an in-memory index during the existing history scan. The
built-in memory and RocksDB stores compare the history revision under
the same writer lock as the artifact and ordering index writes. After
successful readback the pipeline extends its index. A rollback or external
write invalidates the cached revision. Retry against the surviving prefix
if the history changes during publication. DA may already have received
a payload at that point. Stores without revision tracking require a fresh
scan on each submission and must serialize external writers themselves.

Checkpoint recovery reads the tip, deposits and inbound messages from
one traversal. It checks for pending rollbacks at the end of the scan and
checks the history revision again after reading the L1 root online. If the
revision changed, it discards the scan, including any calls awaiting
confirmation. Eight unstable scans end the request. A pending rollback
blocks publication even if the store cannot report a revision.
When L1 has reverted a batch, memory and RocksDB check the scanned
revision under the writer lock before archiving the reverted suffix.
A writer that appends a new batch invalidates the old rollback request.

After a crash, a pending rollback requires a full check of the retained
history and its archived successors from the same genesis root. This also
applies when no batcher or RPC store is wired. A missing witness, duplicate
message, invalid forced range or incompatible batch source stops recovery
before state restoration. After each rollback callback the pipeline checks
that the marker and revision still match. Memory and RocksDB use the
common `PW` prefix for this check and the final atomic removal of the marker
and descendant list. Other writes under that prefix can require a retry.

Once state repair starts, a detected change stops recovery. Retry the
request after the writer has finished. Previously completed callbacks
can run again and must be idempotent. A store without revision tracking
requires external writer coordination throughout recovery. The RPC
deposit index can skip replay only at the same verified revision.

### 6. Proof profiles

The configured `IL2Prover` consumes the committed witness. The result manifest binds the
proof bytes to the artifact hash, public inputs, proof system and verification key.

- **Stage 0 (multisig)** uses validator signatures over the canonical public inputs.
- **Stage 1 (optimistic)** is available for local experiments. The compatibility table in
  `doc.md` §3.2 permits optimistic proofs for some security levels, but this revision of
  `RollupHub.SubmitBatchCore` explicitly rejects them because the challenge window is unwired.
  Compatibility alone does not establish deployability. See the [implementation review](audit/architecture-iteration-2026-09-07-wave2.md).
- **Stage 2 (ZK):** `Sp1SettlementExecutionStack` binds one exact
  `Sp1StatefulNeoVmV1` semantic from execution through proof. The sequencer invokes the
  SHA-256-pinned host-native `neo-zkvm-executor`, validates canonical `NEO4EXR1`, and
  commits the complete post-state atomically after durable witness verification. `bridge/neo-zkvm-host` then runs
  `prove-batch daemon --watch <queue-dir>` and re-executes the same
  `neo-execution-core` + vendored `neo-vm-rs` runtime inside the SP1 RISC-V guest.
  `external/neo-riscv-vm` and `Neo.L2.Executor.RiscV` remain the distinct PolkaVM
  execution profile (selected by `--executor riscv`, labelled `vm: "neovm2-riscv"`, not by a
  `ChainMode` value); they are not silently treated as the same SP1
  semantic. A chain must use a matching proof profile before claiming validity for that
  path. `MockRiscVProver` remains in-process testing only.

The prover output goes into `L2BatchCommitment.Proof` with the matching `ProofType`.

### 7. Submission to L1

`CanonicalSettlementBroadcast.cs` selects atomic submission and finalization for ZK and
multisig. `RpcSettlementClient` calls the configured signing delegate for
`RollupHub.submitAndFinalizeBatchV2` or the separate submission path `submitBatchV2`.
Both take the canonical commitment bytes, L1 message hash, block context hash and forced
inclusion count. `BatchSerializer.Encode` writes a 321-byte fixed portion including the
proof length, followed by the proof bytes.

Background reconciliation remembers the highest requested batch when wakeups overlap.
If another durable batch is waiting, it probes a fresh submission once. Only a verified
finalized predecessor permits the next submission. An unresolved head stops the scan.
Operators can call `ReconcileAsync` to check again after L1 advances.

### 8. L1 verification and finalization

`RollupHub` checks registration, activation, pause state, batch order, block continuity,
pre-state root, proof compatibility, DA commitment and public input hash. It calls
`verifyProof` on the configured verifier. Atomic finalization records the new canonical
state root and finalized batch number. The separate submission path can leave a batch
pending. A transaction hash alone does not establish finality.

If RollupHub already holds a verified ZK or multisig batch in `Pending`,
`WireProduction` uses `RpcPendingBatchFinalizer` during reconciliation. It
checks the local artifact against the recorded commitment, then sends the
stored proof even when the local prover produced different bytes. The
transaction checks pending status before calling `submitAndFinalizeBatchV2`.
RollupHub requires the entire stored commitment to match byte for byte.
Reconciliation reads a fresh snapshot before advancing, including when
another finalizer acts first.

After `LockGovernance`, owner authorization alone cannot revert batches. Governance
actions use the configured controller and `ExecuteGovernanceProposal` checks the approved
action and proposal ID. Rollback cannot cross the published Gateway watermark.

### 9. Withdrawal claim

Each batch has a single source L2. Before inserting a leaf, `WithdrawalTree`
checks the source, the emitting contract, both accounts, both assets and a
positive L1 payout of at most 64 unsigned bytes. The same checks apply to
typed finalized withdrawal proofs. A sender can use each nonce once per batch,
even when the amount or recipient changes. Different senders can share the
same nonce. Sealing freezes the tree and its proof indices.

When Neo loads `L2BridgePlugin` before the chain settings are available,
the placeholder processors cannot process deposits or stage withdrawals.
The first configured L2 replaces both processors. Reloading the same chain
preserves their state. An explicit chain 0, a different L2 or a conflicting
deposit source is rejected.

`WithdrawalProcessor` also checks the registered asset pair and remembers
sealed sender/nonce pairs for the lifetime of the processor. Custom executors
remain responsible for authorizing the withdrawal, burning the mapped L2
balance and persisting replay protection across batches and restarts.

`SharedBridge` recomputes the withdrawal leaf and checks the asset mapping. For a batch
containing multiple leaves, use `FinalizeWithdrawalWithProof`. The bridge calls
`RollupHub.VerifyWithdrawalLeafWithProof` with the batch number, leaf hash, siblings and
leaf index. The direct leaf checks require the leaf hash to equal the finalized root.

## Walk #2: anti-censorship via forced inclusion

<p align="center">
  <img src="figures/forced-inclusion.svg" alt="Users enqueue on L1. Anyone can report a missed deadline. Pausing and slashing require separate authorization." width="900">
</p>

`doc.md` §15.4 + §17 spell out the censorship-resistance design. Here's how it works:

### 1. User posts forced tx on L1

<p align="center">
  <img src="figures/architecture/forced-inclusion-step1.svg" alt="RollupHub records the forced transaction for inclusion by the batcher in queue order." width="900">
</p>

Production spam control accepts only the canonical Neo N3 native GAS contract. The contract writes
the nonce and entry before transfer so a callback cannot reuse the nonce; a failed transfer faults
and atomically rolls both writes back. The witnessed `Runtime.Transaction.Sender` is both the
committed submitter and GAS payer; the entry invocation script hash is never mistaken for an EOA.

### 2. The batcher reads the queue

RollupHub assigns a nonce and a deadline, then emits `ForcedTransactionEnqueued`.
The L2 batcher calls `IForcedInclusionSource.DrainForBatchAsync` for up to 256
pending entries in nonce order. For a nonempty prefix the RPC source checks
`RollupHub.getNextForcedNonce(chainId)` even on a cache hit. If L1 advanced,
the source refreshes once. A missing earlier nonce, a persistent mismatch or a
gap in the returned sequence stops batch construction. Operators should check
the configured RollupHub address and the scanner's deployment height and cursor.

If a durable batch already reserves the head, ordinary batches may proceed
while later forced transactions wait. A reservation beyond an unreserved
head blocks batching even if that reservation lies outside the requested
prefix. An empty queue skips the witness history lookup.
For a nonempty queue the built-in witness store searches an immutable set
of [reserved nonces](persistence.md) and updates it when a new batch commits.

Sealing reserves the entry. The RPC source removes it only after L1 confirms
consumption. If governance reverts a batch, the batcher restores the affected
nonces and transaction hashes before clearing its [recovery checkpoint](persistence.md#5-forced-inclusion-consumed-nonce-set-neol2forcedinclusioninmemoryforcedinclusionsource).

The settlement pipeline passes the commitment reconstructed from the witness to
`RpcForcedInclusionFinalizationClient`. With a shared RollupHub address, one
read-only `invokescript` returns batch status, commitment, head and one
`isConsumed` flag per nonce. The client checks the commitment fields except
proof bytes, verifies every Merkle path and requires the flags to agree with
the head. An already consumed batch needs no write. If submissions were
necessary, a second snapshot must confirm the same batch and full consumption
before the local queue and manifest can be acknowledged.

Split deployments use individual reads and require `getNextForcedNonce`.
A legacy settlement manager exposing only `getFinalizedTxRoot` can bind the
transaction root but cannot attest to the other commitment fields in that read.

### 3. Recording a missed deadline

Each `CensorshipDetector` pass requests the first 1,000 pending entries once.
Use `HasOverdueEntryAsync` for an explicit check of the entire known queue.

Anyone can call RollupHub's `reportCensorship(chainId, nonce)` for an unconsumed
entry. Before the deadline the method returns false. At or after the deadline,
the first successful call records the event. A duplicate report faults.
The entry remains pending and the chain stays active. The call takes no
sequencer address. Local `CensorshipReport` attribution is advisory.

### 4. Reviewing the incident

An authorized operator can request a separate emergency pause through
`GovernanceController.pauseChain(chainId)`. Governance must independently
review finalized dBFT evidence before attributing responsibility. Committee
membership alone does not identify the proposer. After governance lock,
a bond penalty requires `GovernanceController.slashSequencerViaProposal`.

## Walk #3: multi-L2 proof aggregation (Phase 5)

<p align="center">
  <img src="figures/proof-aggregation.svg" alt="Multi-L2 proof aggregation: eight L2 batches reduced through three rounds of pairwise IRoundProver.Combine into a single AggregatedCommitment that NeoHub.SettlementManager verifies in one call" width="900">
</p>

`Neo.Plugins.L2Gateway.BinaryTreeAggregator` does log(N)-round pairwise reduction —
each round invokes the swappable `IRoundProver.Combine` on adjacent siblings.

`IRoundProver.Combine` is the swappable hot path:

- `PassThroughRoundProver`: reference Hash256 + length-prefixed proof concat
  (minimal cost; valid production choice for chains that don't need recursive ZK).
- `MultisigRoundProver`: Secp256r1 threshold-attested rounds (production, ships
  in `src/Neo.Plugins.L2Gateway/MultisigRoundProver.cs`).
- `MerklePathRoundProver`: per-constituent inclusion proofs against the aggregate
  root (production, ships in the same folder).
- `Sp1RecursiveRoundProver` fixes backend `0xC2`; the terminal recursive proof is bundled in
  `bridge/neo-zkvm-gateway-guest` and `bridge/neo-zkvm-gateway-host`. The guest verifies only
  compile-time-batch-VK SP1 compressed children whose public values are exactly
  `0x00 || batch.PublicInputHash`, then commits `0x00 || Hash256(binding170)`. Halo2/Risc0
  alternatives may still use the seam, but they are not the bundled production path.

The `AggregatedCommitment` carries:
- All constituent `L2BatchCommitment`s.
- A `GlobalMessageRoot` over the L2→L2 message roots (used for L2-to-L2 inclusion proofs).
- The aggregated proof bytes.
- The `BackendId` so on-L1 verification can route correctly.

Publication is intentionally not a direct Router write. The RPC publisher queries
`MessageRouter` only for idempotent reconciliation, then submits the aggregate plus a packed,
strictly ordered list of 12-byte `(chainId:uint32 LE,batchNumber:uint64 LE)` references to
`SettlementManager.PublishGatewayGlobalRoot`. SettlementManager requires every referenced batch
to remain finalized and Gateway-enabled, rebuilds the exact commitment and message roots from
its finalized records, and advances per-chain non-revertible watermarks before making the
same-transaction call to `MessageRouter.PublishGlobalRoot`. A Router fault rolls the watermarks
back; a successful publication prevents later batch reversion below the published watermark.

## Walk #4: telemetry — emit, snapshot, scrape

<p align="center">
  <img src="figures/telemetry-pipeline.svg" alt="Telemetry pipeline: plugins emit to IL2Metrics, snapshotted into a point-in-time copy, exported by PrometheusExporter, served by MetricsRequestHandler over MetricsHttpServer, scraped by Prometheus" width="900">
</p>

Cross-cutting observability layer. Every plugin that does meaningful work emits to a
shared `IL2Metrics` sink; one HTTP endpoint serves the result.

The composition root is `Neo.Plugins.L2Metrics.L2MetricsPlugin`. Operators construct it
first, then wire each L2 plugin's `WithMetrics()` setter to `metricsPlugin.Metrics`. After
that, every counter / histogram / gauge is reachable via a single Prometheus scrape:

- `l2.batch.sealed/seal_latency_ms/tx_count` (`L2BatchPlugin` → `BatchSealer`)
- `l2.settlement.submitted/submit_latency_ms/submit_failures` + `l2.proving.generated/latency_ms` (`L2SettlementPlugin`)
- `l2.da.published/publish_latency_ms/publish_failures` (`MetricsEmittingDAWriter`, mode-tagged)
- `l2.bridge.deposits/withdrawals` + rejected variants (`Deposit/WithdrawalProcessor`)
- `l2.rpc.calls/latency_ms/failures` (`L2RpcMethods`, method-tagged)
- `l2.gateway.aggregations/aggregation_rounds/aggregation_latency_ms/batches_aggregated` (`BinaryTreeAggregator`)
- `l2.sequencer.{registered,exits_started,exits_finalized,committee_size}` (`InMemorySequencerCommitteeProvider`)
- `l2.forced_inclusion.observed`, `l2.censorship.reports`, `l2.challenge.{fraud_proofs,bisection_rounds}`
- `l2.audit.runs/failures` (`ChainAuditor`, intrinsic)
- `l2.messaging.emitted` (`L2Outbox`)

`MetricCatalog` holds an operator-facing description for each, which `PrometheusExporter`
embeds as `# HELP` lines so the exposition is self-documenting. A reflection-based
completeness test (`UT_MetricCatalog`) fails the build if a new `MetricNames` constant is
added without a catalog entry. A composition-root integration test
(`UT_E2E_L2MetricsPlugin_CompositionRoot`) drives every component above through one sink
and asserts each metric family appears in a real HTTP scrape.

For the full catalog and wiring example, see [`docs/telemetry.md`](./telemetry.md).

## Walk #5: durable state — IL2KeyValueStore + RocksDB by default

The Neo Elastic Network's "L2 component holds an in-memory dict" pattern is fine for
tests + devnets but unacceptable in production: a sequencer mid-exit losing its
ExitsAtUnixSeconds deadline on restart could re-admit a sequencer that should be in
cooldown, or fail to finalize an exit that already passed its window. Same
correctness risk for finalized message proofs, withdrawal proofs, consumed forced-
inclusion nonces, and DA payloads.

Solution: an explicit `IL2KeyValueStore` abstraction (`src/Neo.L2.Persistence/`) with two
implementations:

- `InMemoryKeyValueStore` — a `SortedDictionary<byte[], byte[]>` with
  `LexicographicByteArrayComparer.Instance`. Devnet / test default.
- `RocksDbKeyValueStore` — backed by the `RocksDB` NuGet package (v11.8.1.4423,
  namespace `RocksDbSharp`) with snappy compression. Production default.

`IDurableL2KeyValueStore` is the explicit restart-durability capability implemented by
RocksDB. `KeyValueProofWitnessStore.IsDurable` propagates that capability, and the production
settlement composition rejects witness or forced-inclusion event stores that do not declare it.
The generic `Wire` path intentionally remains available for in-memory tests and custom devnets.

Six L2 components take an `IL2KeyValueStore` ctor argument with a backwards-compatible
default ctor that wires `InMemoryKeyValueStore`:

| Component | What persists |
| --- | --- |
| `KeyedStateStore` | (asset, holder) → balance entries |
| `InMemoryL2RpcStore` | withdrawal + message proofs (other in-mem dicts rebuildable from L1) |
| `InMemoryMessageRouter` | finalized message proofs |
| `InMemoryForcedInclusionSource` | consumed nonces, queue archive and restored entries |
| `InMemorySequencerCommitteeProvider` | committee membership + exit windows (write-through dict) |
| `PersistentDAWriter` | content-addressed batch payloads |

Devnet's `--data-dir <path>` flag wires four of these (state, RPC proofs, sequencer,
DA) under one root automatically — operators can see the persistence story end-to-end
in two commands:

```bash
dotnet run --project tools/Neo.L2.Devnet -- 5 --data-dir /tmp/devnet1
dotnet run --project tools/Neo.L2.Devnet -- 0 --data-dir /tmp/devnet1
# The second command opens the stores read-only and checks the persisted batch history.
```

Tests pin both per-component reopen behavior and the combined-story integration test
(`UT_E2E_Persistence_FullStack`) so a refactor that accidentally collapses two stores
onto one directory or omits a component breaks the suite, not devnet-on-restart. See
[`docs/persistence.md`](./persistence.md) for the operator wiring recipes + per-component
"what breaks if X is lost" table.

## Walk #6: independent DA artifact recovery

The production ZK host takes a separate `IProductionDAReader` in
`ZkLocalHostComposition.Open`; it rejects a reader that is the writer itself or has a different
mode/receipt profile. `RecoverFromDaAsync` passes the operator-supplied receipt and that bound reader
to `CanonicalSettlementPipeline`, rather than exposing the development LocalDA read surface.

Recovery strictly validates receipt metadata, content commitment, canonical `ExecutionPayloadV1`
round-trip encoding, chain identity and predecessor continuity before committing anything. It replays
the configured executor, atomically persists and byte-verifies the complete immutable proof artifact,
then calls `EnsureExecutionStateCommittedAsync` to repair the artifact/state handoff. Existing
artifacts are compared, never overwritten. Recovery, reconciliation and checkpointing use
`ISettlementBatchSnapshotClient.GetBatchSnapshotAsync` when available. The RPC client reads
status and commitment together in one read-only RollupHub invocation per batch. Unknown
and reverted heights must have an empty commitment. For a present batch the pipeline
checks the chain, height and every commitment field except proof bytes, including the proof
type, before advancing local lifecycle markers. Unknown recovered batches become ordinary
reconciliation candidates. This is a single-batch artifact/state recovery primitive, not a funded-DA or complete
historical disaster-recovery claim.

A DA retry can find an artifact without a proof manifest after an interrupted state
commit. It checks the recorded L1 commitment again before replaying state. For an
observed batch it keeps any existing bound proof, otherwise it uses the recorded
proof or invokes the prover if L1 omitted proof bytes. The pipeline reads back the
manifest before supplying finalized outputs. If supply fails, retry with the same
receipt. The retry uses the stored artifact and never submits another L1 transaction.

## Walk #7: generic L2→L1 message finalization

The host now closes the local proof-supply side as well as the on-chain verification side. Once L1
reports a batch Finalized, `CanonicalSettlementPipeline` decodes the immutable artifact's complete
`NEO4EFX1` effects through `CanonicalBatchEffectsSerializer`, rebinds transaction/receipt/gas,
withdrawal and both outbound-message commitments, and uses `FinalizedMessageProofGenerator` to recover
message leaves and canonical Merkle proofs. `IFinalizedMessageProofSink` supplies them idempotently to
the MessageRouter and the durable RPC proof store; identical bytes are safe to retry and a conflicting
proof cannot overwrite the stored value. Publication precedes prover-artifact acknowledgement and is
replayed by ordinary reconciliation, restart, checkpoint lifecycle refresh, and new/existing-artifact
DA recovery. Pending batches supply nothing. This is local relayer material only—not signing, funding,
or destination-chain delivery—and it changes no DA, public-input, proof, guest, ELF, or VK format.

For typed message and withdrawal proofs, publication and rollback use the
leaf and encoded bytes returned by `ValidateAndEncode`. They never reread
the caller's proof buffer after verification. The raw `RecordFinalized`,
`RecordFinalizedProof`, `RecordMessageProof` and `RecordWithdrawalProof`
methods accept trusted imports only. They lack the source record and root
needed for inclusion checks. Within each store and proof kind, identical
imports are safe to retry. Conflicting bytes raise `InvalidDataException`.
A matching governance rollback removes the old proof before a replacement
can be published.

The local message codec accepts defined message types and at most 1 MiB of
payload when hashing, encoding or decoding. `MessageBuilder` copies both
addresses and the payload before hashing. Message trees retain their own
snapshots, and each proof receives its own hashes. Editing a returned proof
cannot change the batch artifact or another proof for that batch.

Both routers stage a selection locally through `L2Outbox.AddRange`. Chain 0
selects the L1 tree. Other destinations, including chain 1, select the peer
L2 tree. The configured source L2 or the first successful write fixes the
source for that outbox. Messages must cross chains, have nonzero addresses
and nonce, and match their canonical hash. Reusing a hash or a sender,
destination and nonce combination in the same outbox rejects the selection.
Native execution also checks nonces across destinations for each sender.

Validation failure or cancellation observed before commit leaves both trees
and the emitted count unchanged. Use `GetSnapshot()` for counts and roots
from the same instant. The two tree properties support lookups and proofs
only. Staging does not finalize a batch or deliver a message. A committed
event can have a proof even though the L1 receiver entry point accepts only calls.

`SharedBridge.FinalizeL2ToL1Message(chainId, batchNumber, encodedMessage, siblings, leafIndex)` parses
the same 61-byte-header canonical message produced by `MessageHasher`, requires a non-zero matching
source L2, target zero and `MessageType.Call`, and exactly binds the declared payload length. It hashes
the complete message with Hash256 and asks
`RollupHub.VerifyL2ToL1MessageWithProof` to verify that leaf position against the **named finalized
batch's** `L2ToL1MessageRoot` (commitment offset 188). The separately published root cache is not an
authorization source; proof depth is at most 64 and unused high leaf-index bits must be zero.

After proof verification, SharedBridge writes the message-hash replay guard before calling the
receiver's `onCrossChainMessage(sourceChainId, nonce, messageType, payload)` and emits
`L2ToL1Consumed`. NeoVM transaction atomicity rolls back the guard and receiver effects if the
callback faults. Local VM tests cover multi-leaf and empty proofs, wrong proofs/positions, unfinalized
batches, cache-only authorization, chain/type confusion, malformed encodings, replay and rollback;
they do not replace signed target-network acceptance.

## Walk #8: invariant audit — `ChainAuditor` + 6 checks

Settlement gives canonical batches; proofs cryptographically bind state transitions; DA
keeps payloads recoverable. But none of those individually answer the operator's
day-2 question: *"is the chain still well-formed?"* That's where `Neo.L2.Audit.ChainAuditor`
fits — it composes a sequence of `IAuditCheck` invariants and runs them over a batch
sequence on a periodic ops-side schedule. Failures bump `l2.audit.failures` for
dashboards; the report names every failed finding by check + batch.

Built-in checks (devnet wires all six):

| Check | What it catches |
| --- | --- |
| `ContinuityCheck` | inter-batch state-root continuity + monotonic batch numbers + non-overlapping block ranges |
| `NoZeroProofCheck` | "soft-sealed but never proved" batches — `ProofType.None` or empty proof bytes |
| `ProofValidityCheck` | the cryptographic verifier rejects the proof against its public inputs |
| `PublicInputHashConsistencyCheck` | the stored `PublicInputHash` doesn't match what the commitment fields would hash to (tampered submission) |
| `BatchRangeCheck` | intra-batch invariants: `firstBlock <= lastBlock`, `batchNumber >= 1` |
| `DAAvailabilityCheck` | the DA layer dropped the payload that the proof commitment binds to |

Each check returns one summary `AuditFinding` on success, one finding per failure
otherwise; the auditor catches buggy custom checks (`Exception` thrown from `RunAsync`)
and converts them to a failure finding so one bad check doesn't abort the whole pass.
Mixed-chainId batch lists are rejected with `ArgumentException` upstream of the
per-check pipeline.

The integration test `UT_E2E_AuditPipeline` exercises three scenarios end-to-end on
a real attestation-signed chain: healthy (all 6 pass + metric counts), `BatchRange`
violation (caught with right detail + counter increments), and DA-dropped (caught
specifically by `DAAvailabilityCheck` against a writer that never saw the payload).

## Where each `doc.md` section lives in code

- **§3.2 NeoHub (Pillar 1: RollupHub)** — Consolidated L2 admission registry, batch settlement (with atomic single-step `submitAndFinalizeBatch`), DA tracking, forced inclusion, and Merkle withdrawal proof verification. `contracts/NeoHub.RollupHub/` + `Neo.L2.Settlement.Rpc`.
- **§3.2 NeoHub (Pillar 2: SharedBridge)** — Consolidated platform asset vault and cross-chain message router. `contracts/NeoHub.SharedBridge/` + `Neo.L2.Bridge.*` + `Neo.L2.Messaging.*`.
- **§3.2 NeoHub (Pillar 3: ZkVerifier)** — Consolidated ZK validity verifier, proof routing, verification key registry, and SP1 6.2.x BN254 Groth16 cryptographic pairing verification. `contracts/NeoHub.ZkVerifier/` + `Neo.L2.Proving.RiscVZk`.
- **§3.2 NeoHub (Pillar 4: GovernanceController)** — Consolidated council governance, timelock delays, 2-tier emergency controls (`pauseChain`/`freezeAll`), and sequencer committee staking/slashing. `contracts/NeoHub.GovernanceController/` + `Neo.L2.Sequencer`.
- **§4 Neo Gateway** — Proof aggregation. `Neo.Plugins.L2Gateway` plus `bridge/neo-zkvm-gateway-{guest,host}` for the SP1 recursive terminal proof.
- **§5 L2 chain internals** — per-L2 plugin layout. `Neo.Plugins.L2Batch / L2Settlement / L2Bridge / L2DA / L2Prover / L2Rpc`.
- **§7.1 Sequencer / dBFT** — Committee selection. `contracts/NeoHub.SequencerRegistry/` + `Neo.L2.Sequencer`.
- **§7.2 Batcher** — Block ↦ batch. `Neo.L2.Batch.BatchBuilder` + `Neo.Plugins.L2Batch.L2BatchPlugin`.
- **§7.3 StateRootGenerator** — Per-batch roots. `Neo.L2.State.*` + `Neo.L2.Executor.State.KeyedStateStore`; production SP1 capture/atomic transition is `Sp1StateWitnessSource`.
- **§7.4 DAWriter** — DA layer abstraction plus independent canonical artifact recovery. `Neo.L2.Abstractions.IProductionDAReader`, `Neo.Plugins.L2DA.*`, `CanonicalSettlementPipeline.RecoverFromDaAsync`, and `ZkLocalHostComposition`.
- **§7.5 ProverAdapter** — 3-stage proving. `Neo.L2.Proving.Attestation / Optimistic / RiscVZk`, `Sp1SettlementExecutionStack`, host-native `neo-zkvm-executor`, and `bridge/neo-zkvm-host/` (out-of-process Stage-2).
- **§8 Proof system** — Proving spec and immutable artifact/state recovery. `src/Neo.L2.Executor/SPEC.md` + `CanonicalSettlementPipeline` + `RpcSettlementClient.GetBatchCommitmentAsync`.
- **§9 Token / GAS model** — Bridged asset accounting. `Neo.L2.Bridge.AssetRegistry` + Neo Core native `L2BridgeContract`.
- **§10 Neo Connect** — Cross-chain messaging, including finalized L2→L1 inclusion verification. `Neo.L2.Messaging.*`, Neo Core native `L2MessageContract`, `RollupHub.VerifyL2ToL1MessageWithProof`, and `SharedBridge.FinalizeL2ToL1Message`.
- **§11 Bridge** — SharedBridge design and replay-protected L1 receiver delivery. `contracts/NeoHub.SharedBridge/` + `Neo.L2.Bridge.*`.
- **§12 Data Availability** — DA tiers and fail-closed production retrieval. `Neo.L2.DAMode`, `Neo.Plugins.L2DA.*`, and the independent-reader settlement recovery path.
- **§13 L2 native contracts** — On-L2 system contracts. `external/neo/src/Neo/SmartContract/Native/L2NativeContracts.cs` (10 native contracts).
- **§14.1 L2 RPC** — RPC method surface. `Neo.Plugins.L2Rpc.L2RpcMethods` (10 methods incl. `getsecuritylabel`).
- **§14.2 neo-stack CLI** — Launch framework. `tools/Neo.Stack.Cli/`.
- **§15.1 Tx flow** — Hot path. This doc, Walk #1.
- **§15.2 Deposit** — L1→L2. `Neo.L2.Bridge.DepositProcessor` + Neo Core native `L2BridgeContract.ApplyDeposit`.
- **§15.3 Withdrawal** — L2→L1. `Neo.L2.Bridge.WithdrawalProcessor` + `NeoHub.SharedBridge.FinalizeWithdrawal`.
- **§15.4 Forced inclusion** — Anti-censorship. `contracts/NeoHub.RollupHub/RollupHubContract.ForcedInclusion.cs` + `Neo.L2.ForcedInclusion` + `Neo.L2.Censorship`.
- **§15.5 Emergency exit** — Escape hatch. `contracts/NeoHub.EmergencyManager/`.
- **§16 Governance** — 3-layer governance. `contracts/NeoHub.GovernanceController/` (Council, timelock, admission policy).
- **§17 Threat model** — Mitigations. Distributed across the codebase; bond + slashing live in `SequencerBond`.
- **§18 Phased rollout** — Phase 0–6 plan. `IMPLEMENTATION_STATUS.md` (per-phase status matrix).
- **§19 Module layout** — Recommended structure. This repo's `src/`, `contracts/`, `tools/` layout.
- **§20 MVP** — Phase-0 success criteria. `tests/Neo.L2.IntegrationTests/UT_Mvp_Phase0_Sidechain`.
- **§22 Design tradeoffs** — Choices made. This doc + `ARCHITECTURE.md`.
- **Cross-cutting** — Telemetry / observability. `Neo.L2.Telemetry` + `Neo.Plugins.L2Metrics`; operator catalog in [`docs/telemetry.md`](./telemetry.md).
