# Persistence

Neo Elastic Network L2 components persist their durability-critical state through
the `Neo.L2.Persistence` abstraction. **Production deployments use RocksDB**;
the in-memory backing is for tests and devnets only.

## Why this matters

L2 state isn't all the same kind. Some of it can be re-derived from L1 on startup
(asset registries, batch metadata) — losing it is a slow restart, not a bug. But
some state, if lost, breaks security or correctness invariants:

| State                                  | What breaks if lost                                                  |
| -------------------------------------- | -------------------------------------------------------------------- |
| Finalized message-inclusion proofs     | RPC clients can't query proofs after node bounce; bridge stalls.     |
| Withdrawal-inclusion proofs            | Users can't claim finalized withdrawals on L1.                       |
| Forced-inclusion consumed-nonce set    | L2 may re-execute or refuse a forced tx — breaks at-most-once.       |
| Deterministic state-store contents     | Post-state root after restart != pre-state root; commitments diverge.|
| DA blob bytes (when L2 owns them)      | Verifiers can't reconstruct what was claimed.                        |
| Sequencer committee + exit windows     | Mid-exit deadlines lost; bad-actor sequencer re-admitted or stuck.   |

Every store backed by RocksDB is one less source of restart-induced incidents.

## The abstraction

`IL2KeyValueStore` (in `Neo.L2.Persistence`) is the minimal byte-keyed,
byte-valued store interface every persistable component delegates to:

```csharp
public interface IL2KeyValueStore : IDisposable
{
    void Put(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value);
    bool TryPut(ReadOnlySpan<byte> key, ReadOnlySpan<byte> value);
    bool CompareExchange(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> expectedValue,
        ReadOnlySpan<byte> newValue);
    byte[]? Get(ReadOnlySpan<byte> key);
    bool Delete(ReadOnlySpan<byte> key);
    bool Contains(ReadOnlySpan<byte> key);
    IEnumerable<(byte[] Key, byte[] Value)> EnumeratePrefix(ReadOnlySpan<byte> prefix);
    long Count { get; }
}

public interface IAtomicL2KeyValueStore : IL2KeyValueStore
{
    bool CompareExchangeBatch(
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? ExpectedValue)> conditions,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte>? Value)> mutations);
    void ReplaceAll(
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> entries);
    bool CompareExchangeAll(
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> expectedEntries,
        IEnumerable<(ReadOnlyMemory<byte> Key, ReadOnlyMemory<byte> Value)> replacementEntries);
}
```

Two implementations ship in the box:

| Class                       | Use for           | Backing                     | Survives restart |
| --------------------------- | ----------------- | --------------------------- | ---------------- |
| `InMemoryKeyValueStore`     | Tests, devnets    | `SortedDictionary<byte[], byte[]>` | No        |
| `RocksDbKeyValueStore`      | Production        | RocksDB 11.8.1.4423 (Snappy compression) | Yes       |

Restart durability is an explicit capability, not a class-name convention:
`RocksDbKeyValueStore` implements `IDurableL2KeyValueStore`, while the in-memory backend does
not. `KeyValueProofWitnessStore.IsDurable` forwards this capability. Production settlement
wiring rejects a volatile proof-witness store or forced-inclusion event store before constructing
any RPC/process-owned resources; tests and custom devnets continue to use the generic `Wire` path.

Both built-in backends implement `IAtomicL2KeyValueStore`. `CompareExchangeBatch`
first verifies that every condition is absent or byte-equal as requested, then applies
all puts and deletes as one linearizable commit. RocksDB uses one synchronous WAL-backed
`WriteBatch`, so a reported success is the durable recovery boundary rather than an
in-memory observation.

A shared `KeyValueStoreContractTests` suite runs against both backends — same
behavior either way; future LevelDB / SQLite / cloud backends bolt on by adding
a TestClass with a `Create()` factory.

## Per-component wiring

Seven components currently delegate their durability-critical state to
`IL2KeyValueStore`. Each has a default ctor that uses an in-memory backing
(suitable for tests) and an alternate ctor that takes a caller-supplied store:

### 1. DA writer (`Neo.Plugins.L2DA.PersistentDAWriter`)

```csharp
using var rocks = new RocksDbKeyValueStore("/var/lib/neo-l2/da");
plugin.WithWriter(new PersistentDAWriter(rocks, DAMode.NeoFS, ownsStore: true));
```

Or, simpler — set `DataDirectory` in the plugin's config section and the
`L2DAPlugin` opens a RocksDB at that path automatically:

```json
{
  "PluginConfiguration": {
    "DAMode": 1,
    "DataDirectory": "/var/lib/neo-l2/da"
  }
}
```

### 2. State oracle (`Neo.L2.Executor.State.KeyedStateStore`)

```csharp
using var rocks = new RocksDbKeyValueStore("/var/lib/neo-l2/state");
var store = new KeyedStateStore(rocks);
var oracle = new KeyedStateRootOracle(store);
```

The two backends produce the same `ComputeRoot()` for the same entries.
`KeyedStateStore` streams ordered snapshots from both built-in backends and sorts
custom backend data privately. It accepts historical entries above the witness
size limits. `MerkleStatePostStateRootOracle` and the SP1 state witness path
enforce those limits and compute the root in one ordered pass. Keys must increase in unsigned byte order.
Duplicate or descending keys stop the scan. Call `KeyedStateMerkleTree.ComputeRoot`
for unordered input. It sorts a private copy as needed.

The ordered path keeps one pending hash per tree level and the previous key.
A single-key proof also retains the sibling hashes on its path. This describes
the tree computation only. A store can still allocate a snapshot or copy entries.
The leaf encoding, odd-node duplication and serialized proof format are unchanged.

Managed Neo batches with a state-backed root oracle need one atomic store shared
by the executor, inbox and oracle. Plan for a complete pre-state snapshot and
an in-memory working copy during execution. Both built-in backends use separate
indexes sharing unchanged key and value buffers. The staged view is frozen before
the final root is computed. RocksDB prepares the ordered differences before taking
the writer lock. It checks the entire original snapshot under that lock, even for
an empty delta, and applies any changes in one synchronous write batch.
See the [executor specification](../src/Neo.L2.Executor/SPEC.md#stateful-risc-v-host-boundary)
for adapter requirements and the limits of external side effects.

The managed transaction overlay merges pending writes with the ordered store scan.
Prefix, range and reverse queries return snapshots that callers may modify without
changing the store or the pending writes. Range starts are inclusive and ends are
exclusive. A reverse scan includes its start key and excludes longer keys that
merely share that prefix. An empty bound means the corresponding end is open.

On commit, every staged key must still match its original bytes or absence, even
when its final value is unchanged. See the [executor specification](../src/Neo.L2.Executor/SPEC.md#stateful-risc-v-host-boundary)
for conflict handling and the limits of non-atomic backends.

### 3. Message router finalized proofs (`Neo.L2.Messaging.InMemoryMessageRouter`)

```csharp
using var rocks = new RocksDbKeyValueStore("/var/lib/neo-l2/messages");
var router = new InMemoryMessageRouter(
    inbox: null, outbox: null,
    finalized: rocks, ownsFinalized: true);
```

Inbox + outbox stay transient — they're re-drained from L1 on startup. Only
the finalized-proof map needs durability.

Both built-in routers implement `IAtomicMessageProofSink`. The ZK settlement
host supplies the complete L2→L1 message list after finalization. The router
checks the chain, height, leaf positions and complete root. It commits the
verified bytes in one transaction under the existing message hash keys.
Replaying an artifact can fill gaps left by older per-message writes.
A conflicting proof aborts the entire batch. Recheck the stored proof and
its source artifact before retrying.

Use an `IAtomicL2KeyValueStore` for multiple proofs and rollback. A singleton
uses one conditional insert. During rollback, the transaction also checks
keys observed as absent. If another writer repairs one, retry rollback
against the current store. The router and RPC database commit independently.
Third-party sinks implementing only `IFinalizedMessageProofSink` still receive
individual proofs.

### 4. RPC store proofs (`Neo.Plugins.L2Rpc.InMemoryL2RpcStore`)

```csharp
using var rocks = new RocksDbKeyValueStore("/var/lib/neo-l2/rpc-proofs");
var store = new InMemoryL2RpcStore(
    chainId: 1001,
    level: SecurityLevel.Optimistic,
    proofs: rocks,
    ownsProofs: true);
```

Withdrawal + message proofs, batch records, deposit records, and asset mappings
share a single RocksDB (1-byte key prefixes disambiguate) and are automatically
rehydrated on restart via `RehydrateFromProofStore()`, keeping all indexed RPC
state durable alongside L1 sources.

When the ZK host registers this store for proof supply, the settlement
pipeline calls `IAtomicFinalizedOutputSink.PublishFinalizedOutputsAsync`.
The store verifies the height, ordered leaves and both complete roots
before writing the finalized batch, L2→L1 proofs and withdrawal proofs
in one conditional transaction. The same transaction removes a previous
reversion marker. A conflict leaves all four sets of keys untouched.
Replay the durable artifact to restore missing proofs. Even an identical
retry checks the persisted batch and marker before returning success.

The RPC commitment preserves the exact proof recorded on L1. A local prover
can produce different bytes for the same execution. Keep its original manifest
for retries and audit. If DA recovery sees a zero-length proof and has no
local manifest, it regenerates a local proof. The published commitment keeps
the zero-length field to preserve its hash.

The pipeline checks the complete L1 commitment at the last reconciled height.
On restart it checks the witness digest and any published RPC digest. If a
legacy database has neither, the first L1 finalization that matches the
execution fields establishes the baseline. The local proof alone cannot
establish which bytes were previously accepted on L1.

If an older index contains a different proof, settlement stops on the conflict.
Compare `getl2batchstatus(chainId, height, true)` with Hash256 of the full
canonical L1 commitment, including its proof. Check for governance rollback
before rebuilding. Back up the shared database, restore the index from a
verified checkpoint in a separate store and verify deposits, asset mappings
and both proof sets before switching over. Never overwrite a finalized record
in place or discard unrelated keys in the shared database.

Use an `IAtomicL2KeyValueStore` for this path. Both built-in backends qualify.
Single-proof repair checks the indexed batch's finalized status and root.
Standalone proof stores without a batch record or marker can still accept
verified proofs. The raw `RecordMessageProof` and `RecordWithdrawalProof`
methods are reserved for trusted imports and carry no height information.

This transaction covers the RPC database only. The message router has its
own store. Settlement acknowledges the artifact after all sinks succeed.
A batch-only sink continues to receive just the finalized commitment.

The settlement host records `getl1depositstatus(0, nonce)` after the witness
and execution state are durable. A consumed deposit identifies its L2 batch.
Check `getl2batchstatus` separately for L1 finality. A Call with the same nonce
does not change the deposit. On offline startup the host validates the full
local chain and restores execution state before rebuilding missing entries.

Governance rollback keeps the original checkpoint (`PWRB`) and the ordered
content hashes of any descendants (`PWRD`) together until recovery completes.
The host verifies the archived branch and removes its batch records, deposit
inclusions and matching message and withdrawal proofs in one RPC transaction.
The message router retracts its own copies before the checkpoint is cleared.
For each published batch it removes, the RPC store atomically records
`Reverted` under prefix `0x06` and the same big-endian height key suffix as
the batch index. The value contains the four-byte little-endian chain ID and
Hash256 of the removed batch record, including its status. This lets the
writer check which revision it is replacing. The original batch format
under `0x03` is unchanged. Publishing a replacement clears the marker in
the same transaction. Use an atomic backend for rollback and replacement.
Avoid mixing older writers that ignore these markers with a new store.
An active record and marker at the same height stop startup.

The store does not infer reversion for unpublished heights or for records
already removed by older software. Those heights return `Unknown`.
Unrelated pending deposits and asset mappings are preserved. If proof bytes disagree, recovery stops
with the checkpoint intact. Restore the matching proof from the authenticated
artifact and retry startup. Older checkpoints without a descendant list can
recover from the quarantine archive when each height has a unique candidate.

### 5. Forced-inclusion consumed-nonce set (`Neo.L2.ForcedInclusion.InMemoryForcedInclusionSource`)

```csharp
using var rocks = new RocksDbKeyValueStore("/var/lib/neo-l2/forced-inclusion");
var src = new InMemoryForcedInclusionSource(
    chainId: 1001,
    consumed: rocks,
    ownsConsumed: true);
```

With a persistent store, the local queue recovers consumed markers and entries
restored by rollback. Reseed ordinary pending entries after a restart.
Production uses `RpcForcedInclusionEventScanner` to record each finalized L1
enqueue nonce before advancing the block cursor. `RpcForcedInclusionSource`
checks the scanner's chain and RollupHub contract before registering seeds,
then rebuilds its index from the store. A failed block replays on the next scan.

A bounded drain reads nonces in pages of up to 256 until it finds the
requested number of pending transactions or reaches the end. Confirmed
consumptions can require additional pages. A failed page leaves earlier
consumption observations uncommitted. A partial cache can answer smaller
requests, while a larger request triggers a fresh read. A negative
`HasOverdueCachedEntry` only describes the cached prefix when available.
The legacy `getEntry` fallback only reads entries. Before deleting a tracked
nonce, the RPC source requires both `isConsumed` and a `getNextForcedNonce`
result strictly greater than that nonce. Discovery, overdue checks and explicit
confirmations follow this rule even when every tracked entry appears consumed.
A drain checks the head once per attempt across all pages. An empty index
needs no head lookup.

Batch reads also check nonempty cached prefixes against the current head.
Pending entries must start at the head and be contiguous. If the head has
advanced, the source refreshes once. A missing tracked entry stops batching
and full overdue checks. Ordinary discovery can return available entries for
sparse migration seeds when no consumption was observed. That incomplete
response never populates the cache. If a read sees both a missing unconsumed
entry and a consumed nonce, it fails and preserves all records for retry.

Built-in sources return independent copies of transaction bytes, hashes and
senders. The batcher captures custom source results before querying reservations.
If a source changes the number of entries while enumerating, retry the block
after correcting the source.

Once the L1 finalizer confirms consumption, settlement calls
`AcknowledgeFinalizedAsync` before marking the proof manifest complete.
The local queue checks the archived transaction and updates its consumed
marker. The RPC queue invalidates its snapshot and verifies consumption
on the next read before removing a tracked nonce. A custom source must
tolerate repeated acknowledgments if the manifest write is interrupted.

When governance reverts a batch, RollupHub restores the forced queue head.
The batcher checks that the reverted nonces are unique and absent from the
retained branch. A wired source must implement `IRevertibleForcedInclusionSource`
to restore these transactions before the rollback checkpoint can be cleared.

The RPC scanner stores the original transaction hash alongside each restored
nonce, without rewinding its L1 cursor. The next drain reads the actual entry
from L1. A missing or different unconsumed transaction stops batching. Reads
started before rollback cannot remove a restored nonce. Recovery itself works
offline, including after an interruption.

Built-in memory and RocksDB stores apply each restore or acknowledgment as
one batch. The scanner compares tracked records against their expected bytes
before deleting them, so a stale ordinary marker cannot erase a restored hash.
If a comparison fails, reload the scanner from the current store before retrying.
Use an exclusive writer for custom stores without `IAtomicL2KeyValueStore`.
They write in recovery order and can require replay after an interrupted write.

The local source archives the original queue entry under `FIQA` and records
restored entries under `FIRQ`. Use a dedicated store per chain and retain
the archive alongside the existing consumed markers. An older marker alone
cannot recover a transaction's original sender or deadline. If the archive
is missing, recovery stops until the original queue data is available.

### 6. Sequencer committee membership (`Neo.L2.Sequencer.InMemorySequencerCommitteeProvider`)

```csharp
using var rocks = new RocksDbKeyValueStore("/var/lib/neo-l2/sequencer");
using var p = new InMemorySequencerCommitteeProvider(
    chainId: 1001,
    store: rocks,
    ownsStore: true);
```

In-memory dictionary stays as the hot path; all writes (Register / BeginExit /
Finalize) shadow-write to the KV store. On construction, members are hydrated
from the store back into the dict so a restart picks up where the previous
process left off — including mid-exit windows. Without persistence, a node
bounce mid-exit could lose the `ExitsAtUnixSeconds` deadline and either
re-admit a sequencer that was supposed to be in cooldown or refuse to finalize
an exit whose window already passed.

### 7. Proof witness and settlement recovery (`Neo.L2.Persistence.KeyValueProofWitnessStore`)

```csharp
using var rocks = new RocksDbKeyValueStore("/var/lib/neo-l2/proof-witness");
using var witnesses = new KeyValueProofWitnessStore(rocks, ownsStore: true);
```

The proof-witness store keeps immutable artifacts, proof manifests, retry state
and rollback checkpoints. The store archives the reverted tail and its proof
bytes before state recovery. An interrupted rollback resumes from the same
checkpoint. Completing recovery removes the pending marker and descendant
list. The archived witnesses remain available.

Before execution state changes, the pipeline verifies the retained prefix and
the archived suffix as one continuous chain. It checks the genesis anchor,
batch and block numbers, execution profile, state roots, message slots and
forced queue ordering. Missing descendants or inconsistent roots leave
the checkpoint pending. A wired batcher also checks that it can restore
the affected sources before the executor runs.

Memory and RocksDB repair the ordered index before sampling the rollback
revision. They check that revision under the same write lock that clears
`PWRB` and `PWRD`. Writes under the shared `PW` prefix can invalidate a
recovery attempt. Let the writer finish, then retry with the same store.
If a callback already ran, retry must be idempotent. See the
[incident procedure](INCIDENT_RESPONSE.md) for persistent failures.

The built-in atomic witness stores write `PWFC | artifactContentHash` with
the finality update to `PWRF` before publishing outputs. The 32-byte value
is Hash256 of the complete canonical L1 commitment. Keep these keys together
when backing up or restoring a node. Existing manifest and watermark encodings
are unchanged. The first verified reconciliation can backfill an older finalized
manifest. Legacy adapters that only implement lifecycle updates must rely on
an independent RPC digest to detect proof changes across restarts.

Quarantine removes the active digest for each reverted artifact in the same
transaction as its manifest. A replacement can then use the same execution
artifact with a different proof. In-memory and RocksDB stores check the
canonical history revision during publication and again inside the write
that advances `PWWK`. If another writer changes the history, reconcile the
new branch before acknowledging more outputs. A receiver that already ran
must tolerate replay.

The ordered batch index (`PWI2`) points to the canonical witness (`PWIT`).
During a retry or legacy migration, the atomic store adds a missing index
entry only if the witness still matches the original read. If rollback has
removed the witness, migration skips it and a stale commit fails. Quarantine
uses the same bytes to compute the checkpoint, verify the write conditions
and archive each witness.

On the first ordered read after opening a store, the reader compares the
canonical batch keys with the ordered index, even if the migration marker
(`PWIM`) is present. The built-in backends scan witness keys without copying
their values. For each missing index entry the reader decodes the witness,
checks the chain and batch number, then inserts the entry only if the
canonical bytes still match. This check also precedes tail quarantine.
Appends through the same store keep the verified index current. A competing
write, rollback or full restore requires a new check.

An index entry without a witness, a nonempty index value or a malformed
migration marker stops recovery. Preserve the database and compare it with
a verified checkpoint before restoring it. A new submission cannot fill in
a missing witness behind an existing index entry. Cancelling a history read
stops the range scan, and a later read can resume any unfinished repairs.

The first forced reservation query reads the ordered canonical history. The
built-in memory and RocksDB stores retain an immutable, sorted set of nonces
for the last chain queried. This includes finalized entries so a delayed L1
response cannot put them back in a batch. Each successful append extends the
set. Updating a proof manifest alone leaves it intact.

The store tracks changes to the witness and ordered index keys in memory.
A rollback, a competing writer or a complete restore invalidates the snapshot.
The next query checks the database's migration marker and rebuilds the set.
If the history changes during a scan, the reader retries up to eight attempts
and then fails without publishing partial results. A cancelled migration can
resume from its completed entries. An invalid marker requires inspection of
the witness database. Custom backends without revision tracking read the
history on every request. No extra database keys or wire fields are required.

The host can prepare mint instructions before sealing. `ProcessReadyDeposits`
peeks past deposits it has already processed and leaves reservations to the
batcher. Every selected deposit must come from L1 (chain 0), target this L2,
carry a positive nonce and match its canonical hash. If validation or amount
conversion fails, correct the record or mapping and retry the entire selection.
`DepositProcessor.ConsumedCount` counts distinct instructions issued by this
instance. It cannot confirm that a mint was executed.

For repeated small requests, the built-in sources seek past the prefix already
handled by the same processor. Late arrivals, released reservations and
restored deposits can move the starting point back to a lower nonce. A
different processor checks its own history. Custom sources that implement
only `ISharedBridgeDepositSource` still use progressively larger peeks.

`ScanAndProcessReadyDepositsAsync` discovers finalized events and fetches
only missing records for the requested number of new instructions on a
stable RPC queue. A previously issued instruction can still require a
`getDeposit` read when the batcher includes it. Call
`ScanSharedBridgeDepositsAsync` to warm all unreserved records. Both host
scans pick up nonces added by another scanner. A matching prefix revision
lets the built-in stores reuse the loaded index. Other stores reload it.

Before reserving a batch the RPC source checks the entire selected prefix
under the queue lock. If a concurrent confirmation exposes an unread lower
nonce, it fetches that record and checks again. After eight unsuccessful
attempts the request fails without taking any new reservations. Retry when
the queue settles.

The local processors keep one bitmap word for each group of 64 nonces used
per deposit source or withdrawal sender. Sparse nonces and additional senders
increase memory use. These marks disappear when the processor is recreated.
The native bridge enforces durable deposit consumption. Asset lookups and
sealed withdrawal records, roots and proofs return independent snapshots.

At seal time the deposit source and message router scan finalized events
before reserving the lowest available nonces in their respective queues.
The scanner records every matching nonce before advancing its cursor.
A reservation quota limits contract **record reads** on a stable queue.
It does not limit block discovery or the number of nonces persisted.

- `ScanAndDrainAsync` loads the deposit index on first use and fetches only
  missing records for the requested prefix. An explicit deposit `ScanAsync`
  refreshes the durable index and warms the entire unreserved queue.
- `RpcMessageRouter` permits eight concurrent `getL1ToL2Message` reads per
  router. It waits for the selected calls to validate before reserving any
  of them. Changes during a read invalidate the selection and may require
  another attempt. After a partial failure, a retry can reuse completed
  groups of reads until the cache expires or the selection changes.
- Missing, malformed or oversized records stop the affected request. Check
  the chain, SharedBridge address and nonce in the RPC error. Retry after
  the node can serve the record. A fault outside the selected prefix does
  not block the current batch.

Inbox calls and deposits returned by a peek or reservation are independent
snapshots. Keep the original message for confirmation or release. Reusing a
payload buffer cannot change the queue's copy, a restored entry or a confirmed
hash. The event scanner also retains the contract address used to derive its
cursor key. A different bridge deployment needs its own scanner.

The last 100,000 confirmed RPC deposit nonces retain a cache entry with
the message hash when available. Older nonces remain marked in an in-memory
bitmap. A stale cursor cannot reintroduce them after hash eviction. A
rollback clears only the corresponding bits and restores durable tracking.
The bitmap grows with the range of consumed nonces. Restart reconstructs
it from committed artifacts. `SoftConsumedCount` reports the recent cache
size only.

During offline startup the settlement plugin reads the batcher checkpoint
and any requested L1 inbox history in one traversal. It checks batch numbers,
block ranges and state roots from genesis. When restoring the inbox it also
rejects duplicate message slots before committing execution state or marking
messages consumed. A deposit and a call may share a nonce. Completing an
interrupted rollback can require a separate check of the retained branch.
Startup cost still grows with the amount of history.

Local operator and health queries take the pending count from the recovery
status they display. Checkpoint probes do not commit execution state or
complete a pending rollback. They report the checkpoint as unavailable
during rollback. The built-in stores can reuse a fully checked tip while
the witness and index revision stays unchanged. A changed revision requires
another traversal. A store without revision tracking always reads history.
Explicit offline recovery via `GetLatestDurableCheckpointAsync` still checks
the chain and restores execution state when it acquires the reconciliation
gate. If reconciliation is busy, the method uses the probe path.

The enabled plugin starts reconciliation after local recovery and wakes up on
new batches. When idle, it schedules one check 15 seconds after the previous
run ends. For a fully reconciled chain, the plugin checks only the last
reconciled height. The built-in RPC client uses one read-only `invokescript`
call for its status and commitment. A malformed response stops the check
without falling back to separate calls. Custom clients with only
`GetBatchCommitmentAsync` must support a status read before and after the
commitment lookup. A change between those reads stops the attempt. This
fallback cannot detect a replacement with the same status between reads.
A status regression or commitment mismatch stops submission. If L1 reports `Reverted`, the plugin verifies the retained prefix
and canonical root before quarantining the branch. A root mismatch leaves
the local branch in place for the next check.

A pending transaction with no recorded L1 batch remains under observation.
When the contract itself reports a matching `Pending` ZK or multisig batch,
production reconciliation can spend a separate L1 transaction fee to finish
that batch. The transaction asserts pending status and supplies the exact
stored commitment. The original submission hash and proof manifest remain
intact. The plugin checks a fresh snapshot for matching finality or rollback.
Unresolved failures count toward the existing retry limit and block later
batches. A custom client without `ISettlementPendingBatchFinalizer`
continues polling. Checkpoint reads and DA recovery do not send this transaction.

RollupHub can still report `Reverted` while a replacement awaits acceptance.
The store links each quarantined height (`PWQH`) to its archived artifact
(`PWQA`). On first use it can rebuild a missing link from a matching legacy
archive. Settlement checks the replacement's starting root before broadcast
and waits for a pending transaction without resubmitting. A later reversion
of an observed or confirmed replacement triggers recovery again. Distinct
submission manifests for identical artifact bytes remain in `PWQP`.

When a wired settlement plugin completes a rollback, it checks the retained
prefix for any message also present on the reverted branch. A conflicting
slot stops recovery. Deposits and calls have independent nonce spaces.
The built-in sources implement `IRevertibleL1MessageSource`. Each RPC scanner
records the affected nonces again without rewinding the L1 block cursor.
A custom source with affected messages must support this operation. If it
cannot restore them, the rollback checkpoint remains pending for retry.

The batcher releases reservations from an unfinished batch and restores its
batch number, expected block and pre-state root from the surviving prefix.
If the branch changes during a block feed, `ProcessCommittedBlock` can throw
`RevertedBatchException`. Hosts should replay the ledger starting at
`NextExpectedBlock` on the exception. The Neo commit handler catches this
condition and reads missing blocks on the next commit. Recovery checks the
retained history and can take longer on chains with many batches.

| Operation | Recovery behavior |
| --- | --- |
| `RestoreBatcherAsync` at batch startup | Complete a pending local rollback, verify the contiguous artifact chain, repair the last state handoff and recover consumed L1 messages without contacting L1. |
| `GetLatestDurableCheckpointAsync` | Explicit local recovery uses the same checks while holding the reconciliation gate. Concurrent status probes during reconciliation use a cached or read-only checkpoint. |
| `GetLatestCheckpointAsync` | Check each recorded L1 commitment and its proof manifest, the finalized prefix and the canonical root before advancing lifecycle markers or publishing outputs. A missing manifest for a batch known to L1 stops startup. |
| `RecoverFromDaAsync` | Supply the same authenticated receipt after an interruption. A matching artifact can be reused to repair state and a missing manifest. The pipeline preserves existing proofs and submitted transaction IDs. A conflicting receipt, commitment or regressed L1 status stops recovery. |

For a batch absent from L1, recovery leaves proof generation and submission to
reconciliation. Pending and challengeable batches may be marked observed. Finalized
outputs and proof retention acknowledgements require a durable finalized manifest.
If output delivery fails, retry the same batch. The local sinks accept identical
proofs, and proof acknowledgement follows successful delivery.

## Operator config recipe

A production L2 node typically carves out a single base directory and gives
each store its own subdirectory:

```
/var/lib/neo-l2/
├── da/                  # PersistentDAWriter
├── state/               # KeyedStateStore
├── messages/            # InMemoryMessageRouter (finalized proofs)
├── rpc-proofs/          # InMemoryL2RpcStore (withdrawal + message)
├── forced-inclusion/    # InMemoryForcedInclusionSource (consumed)
├── sequencer/           # InMemorySequencerCommitteeProvider (membership + exit windows)
└── proof-witness/       # KeyValueProofWitnessStore (artifact, proof, finality + rollback)
```

Each RocksDB instance is independent — they're not column families of one
database. That's intentional: one corrupt database doesn't take down the
others, and operators can back up + restore them individually.

## Devnet runner

Use `--data-dir` to persist the in-process devnet across runs. Start in a fresh
directory and stop the writer before verification, backup or restore. The databases
are independent and must represent the same point in time.

```bash
# First run — writes to RocksDB
dotnet run --project tools/Neo.L2.Devnet -- 5 --data-dir /tmp/devnet1

# Check all saved batches and the current state in read-only mode
dotnet run --project tools/Neo.L2.Devnet -- 0 --data-dir /tmp/devnet1
# [persist] verified batch 5, last block 5, root ...

# Append batches 6 and 7
dotnet run --project tools/Neo.L2.Devnet -- 2 --data-dir /tmp/devnet1
#   alice balance:    27720000 (expected 27720000)
```

A zero count requires `--data-dir`. It opens all stores read-only and uses the saved
executor. Both verification and restart check every batch in order, including the
proof, block range, state root continuity, exact local DA payload and deposit index.
The runner replays the Reference and Counter workloads in an isolated in-memory
store. For NeoVM and RISC-V it checks the exact single `RET` transaction,
its zero-gas receipt, empty effects and bridge balance transition without
launching the VM. Each batch must match the transaction, receipt, withdrawal,
outbound message and post-state roots. It also checks the saved head against
the current state and Alice's balance. Verification work grows linearly with
the number of batches.

Each demo batch burns GAS once during inbox processing. If a transaction
also declares a withdrawal, sealing stops before DA publication. After local
finalization, the runner stores the bridge inclusion proof and checks the
latest one through `getl2withdrawalproof`. Supply the chain ID and the full
leaf hash printed by the runner. These local proofs do not initiate L1 payouts.

A read-only check reports missing withdrawal proofs. A positive run restores
them only after validating the history and the current state. Unexpected,
conflicting or premature proofs stop recovery. Older zero-emitter withdrawals
are accepted only as an exact prefix of the demo history. They cannot be
published as claimable proofs.

The runner stores the executor, chain ID, proof route and effective security labels
in `rpc-proofs/`. Use the same settings on restart. You can move or reformat the
config file. To change executors or labels, use a new directory. Without
`--data-dir`, a positive count runs in memory.

For older directories without this record, supply the original config and executor.
The runner checks the saved transactions and proofs before recording the effective
settings on a positive run. Verification alone leaves the directory unchanged.
Earlier batches cannot establish labels that were never recorded. The NeoVM and
RISC-V demos use identical RET transactions. Restore `neovm-state/` for NeoVM,
or explicitly select `--executor riscv` for a legacy RISC-V directory.

Back up and restore `state/`, `rpc-proofs/`, `sequencer/` and `da/` together.
Include `neovm-state/` for `--executor neovm`. The built-in RET transaction leaves
native storage unchanged, so the runner compares it with the complete bootstrap
state. Persistent runs use `DAMode.Local` for storage. The RPC security label
describes the configured DA mode.

A pending head makes verification exit with an error. A positive count resumes the run.

- Before state commit, the runner retries the pending batch and compares it with
  the saved commitment. This retry counts toward the requested number.
- After state commit, the runner completes the deposit index and finalizes the batch
  before appending the requested number. It credits the deposit only once.
- Missing stores, inconsistent roots or mismatched DA content stop the run.
  Restore a consistent backup or start a separate run in a fresh directory.

## Operator checklist

- [ ] Every L2 component that needs durability uses the `(IL2KeyValueStore)` ctor
      overload. The bare default ctor is for tests only — do not ship it.
- [ ] The directory passed to `RocksDbKeyValueStore` is on durable storage
      (not `tmpfs` or an ephemeral container volume).
- [ ] Backups capture all seven subdirectories above. A point-in-time backup of
      one without the others can leave the L2 in an inconsistent state on
      restore (e.g., consumed nonces but no corresponding finalized proofs).
- [ ] The process running the L2 node has write access to each directory.
- [ ] Dispose enumerators and stores on shutdown. Once a RocksDB iterator has
      started, it can finish its snapshot even if another thread closes the store.
      New operations fail immediately. The last active iterator releases the
      native handle, so finish or dispose all scans before reopening the directory.

## Adding a new persistence backend

To add (e.g.) LevelDB or a cloud KV like DynamoDB:

1. Implement `IL2KeyValueStore`.
2. Add a TestClass to `tests/Neo.L2.Persistence.UnitTests/UT_KeyValueStore.cs`
   that inherits from `KeyValueStoreContractTests` and supplies a `Create()`
   factory pointing at your backend. The shared contract tests run as-is.
3. Wire it into the relevant plugin's `WithWriter` / ctor injection point.

No changes needed to the consumers — the abstraction makes them agnostic.

## Backup and restore operations

**Stop all processes that use the database before backup or restore.** Keep them
stopped through verification. The CLI does not coordinate node processes. A
checkpoint covers one RocksDB store. For a consistent chain backup, quiesce all
writers, record the finalized batch and state root, and back up every required
store, the genesis manifest, reviewed configuration and associated proof artifacts.

### Choosing the database

Use `--database-dir` for an exact path. Common paths relative to the chain directory
include `data/state`, `data/settlement/proof-witness` and `data/settlement/da`.
Confirm the actual host layout before selecting a path. For a database named
`rocksdb`, the original parent-directory flags are also supported.

| Command | Exact path | Equivalent parent option |
| --- | --- | --- |
| `rocksdb-backup` | `--database-dir /srv/node/rocksdb` | `--node-data-dir /srv/node` |
| `rocksdb-restore` | `--database-dir /srv/node/rocksdb` | `--target-dir /srv/node` |

Use one form per command. Store the archives outside the source and destination
databases. Select a separate backup directory for each store.

### Creating backups

```bash
neo-stack rocksdb-backup \
  --database-dir /var/lib/neo-l2/data/state \
  --backup-dir /mnt/backups/state \
  --retention-days 30
```

The command opens an existing RocksDB database with `CURRENT` and `MANIFEST-*`.
It creates a native checkpoint, reopens it read-only, verifies table checksums
and scans the entries. Native iterator errors abort the operation. Immutable
tables can use hard links where the filesystem permits.

The CLI publishes a uniquely named ZIP, a companion `<archive>.zip.sha256`
containing its 64 hexadecimal SHA-256 digits, and a latest `manifest.json`.
Save the printed digest independently with the backup record. Each file is
published by rename. If updating the latest manifest fails, check the reported
archive and digest paths before retrying. `--retention-days` records a policy
value only. Verify replacement backups before removing older archives and their
digest files under your retention policy.

### Restoring from backup

Start with a separate recovery directory. Substitute the actual archive path and
the trusted digest recorded at backup time.

```bash
neo-stack rocksdb-restore \
  --snapshot-file "$STATE_ARCHIVE" \
  --expected-sha256 "$STATE_SHA256" \
  --database-dir /srv/recovered/data/state
```

1. The CLI checks the adjacent `.sha256` file when present and any explicit
   `--expected-sha256`. Both must agree with the ZIP. A legacy ZIP without
   either digest is accepted with a notice. A checksum stored alongside the
   ZIP can detect accidental changes but cannot establish its origin.
2. Extraction is staged on the destination volume. Exactly one checkpoint must
   appear at the ZIP root or under `rocksdb/`. The limits are 100,000 entries
   and 64 GiB of uncompressed data. The read-only integrity check runs before
   installation and again at the installed path.
3. When replacing an existing store, the CLI moves it to
   `<database-dir>.pre-restore-backup-<timestamp>-<id>` and retains it on success.
   An installation or verification failure triggers rollback. If interrupted
   between renames, inspect the destination and the printed backup path before
   restarting. Never remove a lock file to bypass an in-use error.
4. Verify the chain identity, state root and corresponding batch across all
   restored stores before resuming writes. To roll back manually, stop the node,
   move the replacement aside, and move the retained directory back to its
   original path. Pass only ZIP files to `--snapshot-file`.

### Performance characteristics

Checkpoint creation can reuse immutable files. WAL copying, checksum checks,
full scans, compression and extraction require I/O. Reserve space for both the
staged database and the retained original. Test restores on the actual storage
hardware before setting a recovery time objective.

### See also

- [docs/architecture-trust-boundaries.md](architecture-trust-boundaries.md) — Failure modes.
- [doc.md §14.2](../doc.md#l2-node-internal-surface-area) — L2 RPC interface design.
- `tools/Neo.Stack.Cli/Commands/RocksdbBackupCommand.cs` — Backup implementation.

## See also

- `src/Neo.L2.Persistence/IL2KeyValueStore.cs` — the interface, with full XML docs.
- `src/Neo.L2.Persistence/RocksDbKeyValueStore.cs` — the production backend.
- `tests/Neo.L2.Persistence.UnitTests/UT_KeyValueStore.cs` — contract tests.
