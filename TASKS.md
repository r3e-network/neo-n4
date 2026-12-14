# Neo N4 — Task Split

Open work between **Neo core forks** (`r3e-network/neo`, L1 branch `r3e/neo-n3-core`, L2 branch `r3e/neo-n4-core`) and **this Elastic Network repo** (`neo4`). Counts verified against the tracked revisions on 2026-07-14.

---

## Neo Core — `r3e-network/neo`

Items that require unavoidable Neo core changes. Implement them in the
correct branch of `r3e-network/neo`: `r3e/neo-n3-core` only for Neo N3 L1 node
behavior that cannot be a deployed contract or plugin, and `r3e/neo-n4-core`
for Neo 4 L2 core/native-contract behavior. Update the
`external/neo` submodule pointer in this repo only after L2-core integration
tests pass.

### Critical — required for any L2 to function

- [ ] §6 `ChainMode` enum + activation hooks (`L1Mode` / `SidechainMode` / `L2RollupMode` / `L2ValidiumMode`)
- [ ] §13.2 GAS supply gating — only bridge-attested mint/burn when `ChainMode != L1Mode`
- [ ] §13.2 NEO governance restriction — disable vote / registerCandidate when `ChainMode != L1Mode`
- [ ] §13.2 Policy contract L2-mode hooks — `feeFactor` / `storagePrice` readable; mutation restricted

### High — required for production deployment

- [x] ~~§14.1 `RpcServer` plugin source availability~~ — the tracked core contains the
  official `RpcServerPlugin.RegisterMethods` source, and `Neo.Plugins.L2Rpc` registers all
  10 methods through it; real Kestrel HTTP tests cover the adapter.
- [ ] `OnPersist` / `PostPersist` ChainMode awareness — make genesis bootstrap a first-class L2-mode API
- [ ] §13.2 Optional Oracle gating — let an L2 skip the Oracle native contract

### Medium — full Elastic Network

- [x] ~~dBFT consensus selector hook~~ — the tracked core's native governance selector reads
  the finalized validator set from `L2SystemConfigContract`; `neo-stack` synchronizes an
  operator-selected `ISequencerCommitteeProvider` result through a governed native transaction.
- [ ] `ApplicationEngine` restricted-state mode — for v4 fraud verifier's on-L1 re-execution
- [ ] NeoVM2 / RISC-V execution mode opt-in (`ChainMode.L2RiscV`)

**Subtotal: 10 (2 closed, 8 remain)**

---

## This repo — `neo4`

Items inside the Elastic Network consolidation. Owned here, not blocked on upstream.

### Substantive findings

- [x] ~~**State-tree Merkle convention unification**~~ — `KeyedStateMerkleTree.ComputeRoot` / `Prove` / `Verify` now delegate to `MerkleTree` (Neo classic). New regression test `UT_KeyedStateMerkleTree_NeoClassicParity` pins agreement with the on-chain `SettlementManager.VerifyStateLeafWithProof` convention across 10 cardinalities incl. odd cases. CHANGELOG entry + `docs/spec-gap-plan.md` §state-tree-convention added.

### Minor reviewer-nits

- [x] ~~**CEI ordering in `OptimisticChallenge.Challenge`**~~ — `Storage.Put(AcceptedFraudKey...)` moved before the external slash calls.
- [x] ~~**`MessageRouter.PrefixGlobalRoot = 0x05`**~~ — fully wired as `PublishGlobalRoot` / `GetGlobalRoot` with settlement-manager-witness gate, publish-once-per-epoch replay protection, non-zero-root enforcement, and `OnGlobalRootPublished` event. ZKsync `MessageRoot.sol` equivalent.
- [x] ~~**RocksDB doc/code drift**~~ — XML remarks now accurately describe default async-WAL behavior + operator override path.

### Spec-gap items

- [ ] **§8-witness-canonical** (deferred) — re-evaluate `WitnessRecord` layout once a real ZK prover beyond SP1 targets it
- [ ] **§v4-fraud-verifier** (deferred) — restricted-state on-L1 re-execution; blocked on upstream `ApplicationEngine` restricted-snapshot mode (see Cross-repo below)
- [ ] **Eth router governance controls** (deferred, design decision) — `NeoExternalBridgeRouter.sol` has no pause and no timelock on `setCommittee`. The 2026-12-14 audit round fixed the `H-3` / `M-7` defects that were blocking on toolchain availability; this remainder is a governance-model choice (who can pause, how long the rotation delay is, whether it is operator- or council-driven), so it needs an owner decision rather than a patch. Tracked in [`docs/audit/full-coverage-audit-2026-12-12.md`](./docs/audit/full-coverage-audit-2026-12-12.md).
- [ ] **Solana v0 recipient range** (deferred, protocol design decision) — `finalize_withdrawal` requires the recipient pubkey to hold the canonical 20 bytes in `[..20]` with `[20..]` zero. A random ed25519 keypair matches with probability 2⁻⁹⁶, so no ordinary Solana wallet can receive a withdrawal under v0. Already documented as a v0 limitation in `external/foreign-contracts/sol/README.md`; widening it changes the 20-byte-per-address canonical wire format shared by the C# encoder, the Solidity router and the Rust watcher, so it belongs with the v1 full-32-byte recipient extension. The `S-1` outbound asset-id defect found in the same round is fixed. Tracked in [`docs/audit/full-coverage-audit-2026-12-12.md`](./docs/audit/full-coverage-audit-2026-12-12.md).
- [ ] **Solana watcher on-chain event source** — `watchers/neo-bridge-watcher-sol` has no `program_subscribe` event source yet (deferred per its README), so `parity.rs` builds `LockedEvent` by hand. That hand-built fixture is why the `S-1` zero-asset defect stayed invisible: it used the value the program *should* emit, never real program output. When the event source lands, add a test that decodes an actual emitted event rather than a hand-written stand-in.
- [ ] **Watcher permanent-rejection policy** (design decision) — `WatcherCore::tick` clears `in_flight` only for `ChainIdMismatch` and `Build`, which are deterministic-and-local. A `SubmitterError::VerifierRejected` is deterministic but *remote*, so the daemon retries it forever and head-of-line blocks every later event on the chain. Two vectors reach it even after the `E-1` contract fix: a deadline that was valid at lock time but expires before relay, and a wrong `neoChainId` (the router cannot validate it, and `neo_chain_id` is not a daemon config field so the watcher cannot either). Reachability was demonstrated with a temporary test — a queued second event stayed unsubmitted and the cursor stayed 0 across six ticks. The fix is a policy choice: dropping the event strands the deposit (the router has no recovery path), while retrying forever blocks the chain. Candidates: bounded retry budget then quarantine, a deadline-aware pre-check in the watcher, or a per-event terminal state an operator can inspect and replay. Tracked in [`docs/audit/full-coverage-audit-2026-12-12.md`](./docs/audit/full-coverage-audit-2026-12-12.md).

### Documentation

- [x] ~~State-tree convention note~~ — added as `docs/spec-gap-plan.md §state-tree-convention` (now superseded by the code unification; entry kept as the historical record)
- [x] ~~`ExternalBridgeStubVerifier` deployment-refusal note~~ — added to `docs/external-bridge-roadmap.md` Phase A
- [x] ~~V4 fraud verifier roadmap sketch~~ — added to `docs/spec-gap-plan.md` §v4-fraud-verifier

### Production-readiness examples (operator seams; framework already supplies the interface)

- [ ] `NeoFsClientDAWriter` example wired against actual NeoFS gRPC SDK
- [ ] `JsonRpcL1DAWriter` worked example against a real Neo N3 node
- [ ] `RpcSettlementClient.SignAndSendAsync` worked example with KMS / HSM
- [x] ~~dBFT plugin wiring example using `SequencerRegistry` as the validator-set source~~ —
  `docs/launching-an-l2.md` documents the provider → governed native transaction → finalized
  `L2SystemConfigContract` → unmodified DBFTPlugin path, and `neo-stack start-sequencer
  --sync-only --broadcast` implements it.

### Future features

- [ ] `SP1CompressRoundProver` once SP1 toolchain integration matures (`IRoundProver` seam is ready)
- [ ] L1 restricted-state re-executor (blocked on the core `ApplicationEngine` item)

### ZKsync Elastic Chain parity (from `docs/zksync-comparison.md`)

Gaps surfaced by the side-by-side ZKsync v29 comparison. See `docs/zksync-comparison.md`
for full mapping + rationale. Each item names a concrete neo4 location.

- [x] ~~On-chain global message root~~ — `MessageRouter.PublishGlobalRoot` (ZKsync `MessageRoot.sol` equivalent)
- [x] ~~Permanent restriction mechanism~~ — `GovernanceController.SetImmutableFlag` (ZKsync `PermanentRestriction` equivalent)
- [x] ~~`NeoHub.DAValidator`~~ — L1 DAC attestation validator implemented and wired into `SettlementManager` through `SetDARegistry` / `SetDAValidator`; `SubmitBatch` records DA tuples and `FinalizeBatch` enforces validation.
- [x] ~~`L2Native.BridgedNep17Contract`~~ — canonical bridge-controlled NEP-17 mint/burn template implemented for L1-asset mappings.
- [x] ~~`L2Native.L2AccountAbstraction`~~ — programmable AA entry point implemented with validator binding, nonce checks, magic-value `validateTransaction`, paymaster charge, and `executeTx`.
- [x] ~~Staged-upgrade timer in `GovernanceController`~~ — notice / execution / cool-down windows implemented with `GetProposalStage`, `IsInExecutionWindow`, and `MarkProposalExecuted`.
- [x] ~~Per-chain `IL1TxFilter` extension point~~ — `MessageRouter.SetL1TxFilter` and `NeoHub.L1TxFilter` implemented for sender/receiver/message-type pre-enqueue filtering.
- [x] ~~L2-side message verification helper~~ — `L2Native.L2InteropVerifier` implemented with mirrored global roots, L1 finalized-height check, Merkle proof verification, and local replay protection.
- [ ] Additional sample dApps — `Sample.Erc20PaymasterClient`, `Sample.MultisigAccount`, `Sample.GatedMint`, `Sample.CrossChainSwap`
- [ ] Go SDK — generate from the shared conformance surface; Python joins the other three typed SDK source implementations under the shared conformance gate

**Subtotal: 24 (16 closed, 8 remain — 3 operator examples + 2 future features + 1 spec-gap-deferred + 2 ecosystem items)**

---

## Cross-repo coordination

Items that need work in both repos and PR coordination across them.

- [ ] **L2 mode bootstrap handoff** — deprecate `NeoVMGenesisBootstrap` in this repo when core ships `ChainMode.L2RollupMode` initialization
- [x] ~~**RpcServer source migration**~~ — `L2RpcPlugin` now registers its official adapter
  directly through the tracked core's `RpcServerPlugin.RegisterMethods` API.
- [ ] **NeoVM2 / RISC-V mode** — migrate `Neo.L2.Executor.RiscV` from P/Invoke binding to first-class core integration once core ships `ChainMode.L2RiscV`

**Subtotal: 3 (1 closed, 2 remain)**

---

## Total: 37 actionable tasks (19 closed)

| Bucket | Total | Closed | Remaining |
|--------|------:|-------:|----------:|
| Neo N4 Core | 10 | 2 | 8 |
| This repo | 24 | 16 | 8 |
| Cross-repo | 3 | 1 | 2 |
| **Total** | **37** | **19** | **18** |

The ZKsync Elastic Chain comparison (`docs/zksync-comparison.md`) originally
added 8 in-repo parity tasks. The high-value contract gaps are now closed:
global message root, immutable flags, DA validator, canonical bridged token,
AA, staged governance, L1 transaction filter, and L2 interop verifier.

The 18 remaining items are split between 3 production-readiness examples
(operator-supplied seams the framework already exposes), 2 future features
(toolchain-blocked), 1 deferred spec-gap, 2 ecosystem items (samples + Go SDK),
8 upstream core items, and 2 cross-repo coordination items.

---

## Ownership rule

Anything touching **NeoVM execution semantics, native contracts, dBFT consensus, or `RpcServer` plugin internals** belongs in **core**. Everything else — L1 contract suite (NeoHub), off-chain libraries, watchers, plugins, tools, SDKs, docs — belongs in this repo.

---

## Validation snapshot

This backlog is not release evidence. Exact test counts and results belong to the
CI run for the reviewed commit, not to a timeless task list. The current source
inventory is 39 .NET test projects, 6 NeoHub contract projects (all production, 4-pillar lean architecture post-consolidation plus the dedicated Sp1Groth16Verifier and MultisigVerifier), 10 L2 native contracts, and 44 Foundry tests. Consult
[`IMPLEMENTATION_STATUS.md`](IMPLEMENTATION_STATUS.md) for maturity boundaries and
[`SECURITY.md`](SECURITY.md) for the release/deployment gates; no exact-revision
public deployment or production release is claimed here.
