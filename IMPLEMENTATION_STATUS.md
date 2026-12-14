# Implementation Status

> Snapshot of what's built in `neo4` against `doc.md`. Updated alongside meaningful PRs.

## Phase maturity matrix (doc.md §18)

The columns are deliberately independent. A phase can have complete design and
working code without having a reviewed live deployment or being production-ready.

| Phase | Goal | Design / spec | Code shape | Integrated path | Cryptographically enforced | Current-revision deployment evidence | Production-ready |
| ----- | ---- | :-----------: | :--------: | :-------------: | :------------------------: | :----------------------------------: | :--------------: |
| 0 | Sidechain PoC | ✅ | ✅ | ✅ local devnet | N/A | ❌ no exact-revision public deployment | ❌ |
| 1 | NeoHub v0 + Shared Bridge | ✅ | ✅ 6 contract projects (4-pillar lean architecture: RollupHub, SharedBridge, ZkVerifier, GovernanceController + the stateless Sp1Groth16Verifier and MultisigVerifier) | ✅ planner + runtime composition | 🟡 security profile dependent | ❌ no exact-revision reviewed deployment | ❌ |
| 2 | Batch Settlement | ✅ | ✅ | ✅ local end-to-end path | 🟡 Multisig and SP1 depend on the deployed verifier configuration | ❌ no exact-revision reviewed deployment | ❌ |
| 3 | Optimistic Challenge Window | ✅ | 🟡 restricted executable v4 | 🟡 local Counter transition only | ❌ RollupHub rejects Optimistic commitments until the challenge window is wired | ❌ no exact-revision reviewed deployment | ❌ |
| 4 | NeoVM2 / RISC-V ZK Validity Proof | ✅ | ✅ PolkaVM profile + exact-semantic SP1 profile | ✅ native C#→Rust + terminal proof in local/CI gates | ✅ `Sp1StatefulNeoVmV1` native/guest parity, pinned Groth16 verifier, binding, and tamper rejection; PolkaVM validity requires a matching prover | ❌ reviewed NEF/VK deployment evidence absent | ❌ |
| 5 | Neo Gateway proof aggregation | ✅ | ✅ aggregator + durable outbox | ✅ atomic settlement publication path | 🟡 SP1 validity profile is enforced; attested/Merkle modes have different trust | ❌ executed exact-revision deployment absent | ❌ |
| 6 | Neo Stack CLI / Templates | ✅ | ✅ 15 commands | 🟡 three wallet-gated commands emit operator plans | N/A | ❌ no exact-revision operator deployment record | ❌ |

Legend: ✅ proved for the current revision · 🟡 partial or profile/configuration
dependent · ❌ missing · N/A not applicable. No phase is production-ready until
its exact reviewed revision has independent audit evidence, reproducible release
artifacts, a recorded deployment, live positive/negative smoke tests, and the
operator requirements in [`SECURITY.md`](SECURITY.md) are satisfied.

### Deployment and proof selection (§3.2, §14.2)

The default six-contract plan registers Multisig and SP1. The offline checklist
covers the same 19 calls as the live deployment before its optional emergency
council step. The live CLI requires that council. Check sequencer membership and
quorum or the selected SP1 key on the target deployment.
An Optimistic security label permits Zk proofs. Optimistic proofs remain local.
The CLI and RPC client reject unsupported, empty or oversized commitments before
signing. The RPC client, verifier registry and audit check share a V2 input check.
The CLI accepts the canonical 384-byte file via `--public-inputs`. With individual
hash flags, a non-empty forced queue needs L1 simulation to establish its binding.
[Launch guidance](docs/launching-an-l2.md#choosing-a-proof-for-the-deployed-hub)
describes the distinction between compatibility and deployed routes.

## Production-readiness audit

The phase matrix above measures **architectural coverage** — does the
component exist with the right shape? It does NOT measure whether each
component is mainnet-ready. Below is an honest readiness audit.

### Production-shaped and locally verified

These components have production-shaped implementations and focused local coverage.
This label is not a mainnet-readiness claim; live deployment evidence, external audits,
and every open release gate still apply:

- **Neo.Stack.Cli (§14.2)** preserves edited configs and uses the configured DA mode.
  The launcher checks chain identity through genesis, registration and the
  `CanonicalSettlementPipeline` and `Sp1SettlementExecutionStack` manifest readers.
  [Recovery instructions](docs/launching-an-l2.md#reusing-a-chain-directory-and-checking-genesis)
  cover forced checkpoints and legacy manifests. [Deployment imports](docs/launching-an-l2.md#importing-a-deployment-report)
  preserve operator edits, stage missing files, and limit simulated deployments
  to registration previews. Publication is atomic per file. Local scaffold tests and
  registration previews do not establish L1 deployment or SP1 proof evidence.

- **RocksDB recovery (§8, §14.2)** checks native iterator errors before accepting
  a complete snapshot or applying a full-state replacement. [Single-store backups](docs/persistence.md#backup-and-restore-operations)
  support exact database paths, read-only checksum verification and ZIP SHA-256
  digests. Coordinating all stores and proof artifacts remains an operator task.

- **All 6 NeoHub L1 contract projects** type-check via
  `Neo.SmartContract.Framework`; CI compiles each with `nccs` and verifies
  the `.nef` + `.manifest.json` artifacts. See [`docs/audit/deep-audit-optimization-2026-12-11.md`](docs/audit/deep-audit-optimization-2026-12-11.md)
  for the latest 2026-12-11 deep audit and hardening pass (L1 contracts, off-chain runtime/persistence, Rust host daemons, and CLI/secret hygiene). The 6-contract production bundle
  implements the 4-Pillar Lean Architecture (`NeoHub.RollupHub`, `NeoHub.SharedBridge`, `NeoHub.ZkVerifier`, `NeoHub.GovernanceController`)
  plus the dedicated `NeoHub.Sp1Groth16Verifier` and `NeoHub.MultisigVerifier`.
  NeoHub is intentionally shipped as deployed contracts plus plugin/service integration, not as L1 Neo core native
  contracts. The lean architecture roadmap ([`docs/audit/neohub-lean-consolidation.md`](docs/audit/neohub-lean-consolidation.md))
  consolidates micro-contracts into 4 pillars (RollupHub, SharedBridge, ZkVerifier, GovernanceController),
  while SettlementManager supports atomic `SubmitAndFinalizeBatch` to eliminate 2-step transaction overhead
  for ZK validity rollups. Production deployment requires explicit M-of-N GovernanceController admission and
  irreversibly locks SettlementManager against hot-owner dependency rewiring or direct rollback;
  exceptional finalized-head rollback is proposal-bound, threshold-approved, timelocked, and
  one-time. **All 10 N4 L2 system contracts**
  are Neo core native contracts in `external/neo/src/Neo/SmartContract/Native/L2NativeContracts.cs`
  and are verified by `external/neo/tests/Neo.UnitTests/SmartContract/Native/UT_L2NativeContracts.cs`.
- **Off-chain canonical encoders**, byte-layout-pinned + tested:
  `BatchSerializer`, `MessageHasher`, `MerkleProofSerializer`,
  `L2ChainConfigSerializer`, `DepositPayload`, `MultisigProofPayload`,
  `RiscVProofPayload`, `OptimisticProofPayload`, `FraudProofPayload`.
- **Persistence layer** — `IL2KeyValueStore` with `InMemoryKeyValueStore`
  (tests) + `RocksDbKeyValueStore` (production); per-component reopen tests
  pin the durability story across 7 components. `IAtomicL2KeyValueStore.CompareExchangeBatch`
  guards bounded artifact/recovery mutations, while `CompareExchangeAll` compares the complete
  witnessed pre-state and commits the complete SP1 post-state through one lock-protected in-memory
  swap or one durable RocksDB `WriteBatch`; concurrent writers cannot overwrite a winning transition
  and invalid replacement input cannot partially mutate state.
- **SP1 stateful execution handoff** — `Sp1SettlementExecutionStack` binds one persisted
  genesis root, complete `NEO4STW1` source, SHA-256-pinned native
  `neo-zkvm-executor`, atomic state store, durable prover queue, program VK, and ZK
  pipeline profile. Chain registration atomically stores the same non-zero root as an immutable
  L1 trust anchor; batch 1 submission/finalization and every off-chain restart cross-check it
  before side effects. The C# executor and SP1 guest call the same Rust execution core;
  cross-language tests exercise both successful RET and mixed RET/ABORT batches on bootstrapped
  Neo genesis state. Each invocation verifies an isolated copy of the binary. Execution and
  finalized proof generation share full receipt, gas, withdrawal and message root validation.
  Settlement atomically persists and
  byte-verifies the immutable proof artifact before replaying that exact transition into the
  atomic state store; idempotent retry and startup recovery close the artifact/state crash window.
  DA retries also repair missing proof manifests, preserve submitted transaction IDs and
  replay finalized output supply before proof acknowledgement. Local batch startup finishes
  an interrupted rollback before accepting the durable checkpoint, without L1 queries.
  The content-addressed SP1 queue uses owner-only `0700` directories, `0600` artifacts, 16-GiB /
  64-task hard limits, and a durable settlement acknowledgement. The Rust daemon prunes request,
  proof, VK, public values, result, and archive bytes only after `SettlementFinalized`; TTL deletion
  is forbidden. Transaction authorization in the proving core verifies Neo N3 standard
  CheckSig/CheckMultisig witnesses over `SHA256(network ‖ inventory_hash(unsigned))` where
  `inventory_hash` is single SHA-256 (Neo `Transaction.Hash`); see
  [`docs/audit/architecture-iteration-2026-09-07.md`](docs/audit/architecture-iteration-2026-09-07.md).
  The current B-1 repair refreshes all derived pins for the 384-byte V2 public-input domain:
  batch ELF SHA-256 `786c5c54f4cdc4973ffe758c396c172fd1e83164869b5fc38746b0414539875e`
  with VK `008e89f1d4ee95f6d7b7a5b35fbc872e31a96a43d6cfa6b53e0ed1da868329a8`, and Gateway ELF
  SHA-256 `eccc1234940b9460cce07d81e8a0f14667ce589570c5c78852118ecc97ff1e90` with VK
  `00e675b187495f38275f21c6849569f568e94acce8485a5d3083d275ed6dee20`. The 321-byte commitment
  header and `publicInputHash` offset 284 are unchanged. V2 appends `forcedQueueBinding` at offset 352;
  historical 352-byte V1 rejects non-zero forced consumption. The four-argument V2 RPC methods are
  `submitBatchV2` and `submitAndFinalizeBatchV2`; RollupHub independently recomputes the binding from
  verified queue-head storage entries rather than trusting prover-supplied queue identities. The verifier
  NEF, canonical witnesses, and positive Groth16 vector were regenerated from the same source. These
  content pins and local host/NeoVM/proving verification are not reviewed deployment evidence.
- **Stage 0 multisig prover** — real Secp256r1 signature aggregation
  (`AttestationProver`, `AttestationVerifier`).
- **Optimistic challenge bisection game** — real log-N narrowing algorithm.
- **Bridge accounting and delivery** — `AssetRegistry`, `DepositProcessor`,
  `WithdrawalProcessor` with replay protection + nonce dedup, plus per-batch
  withdrawal verification on L1 (`SettlementManager.VerifyWithdrawalLeafWithProof`).
  SharedBridge validates the 50-byte §11.2 mapping for direct and governed
  registration. The serializer and registry share asset precision checks.
  Deposits must convert exactly to 1 through 2^128 L2 units before escrow.
  `neo-bridge deposit --mapping` previews that conversion offline. Withdrawal
  staging validates the equivalent burn while preserving the L1 payout in the leaf.
  `neo-bridge withdraw` requires a finalized L2 RPC batch and validates the
  full Merkle path against its withdrawal root. Operators can pin an independent
  root and simulate the exact unsigned call on an expected L1 network.
  `audit-withdrawal` distinguishes proof structure, inclusion and finality.
  The local cache supports one-sided replacements but rejects a replacement
  that would merge two different mappings on the same chain.
  `SharedBridge.FinalizeL2ToL1Message` strictly decodes canonical Call messages, proves the complete
  message hash at its leaf position against the named finalized RollupHub commitment, writes the
  replay guard before receiver delivery, and relies on NeoVM atomic rollback on callback fault.
  `PublishMessageRoots` caches are not an authorization source. After L1 finality, the settlement host
  strictly decodes the immutable artifact's complete `NEO4EFX1` effects, rebinds all execution/message
  commitments, and supplies canonical message Merkle proofs idempotently to the MessageRouter and durable
  RPC store. Failed supply, restart, checkpoint refresh, and DA recovery replay the same artifact before
  prover acknowledgement; this is local proof supply, not signed/funded destination delivery. Production L1 deposit discovery is
  `RpcSharedBridgeDepositSource`: durable `DepositEnqueued` scanning, `GetDeposit` materialization
  into the canonical `CrossChainMessage` + `DepositPayload`, and batcher drain via `Peek` /
  `ConfirmConsumed` (SharedBridge does not enqueue MessageRouter). Generic L2→L1 callback delivery
  has local real-VM coverage; signed, funded target-network acceptance remains open.
- **Forced queue recovery (§8.3, §15.4)** — the batcher restores the forced
  nonces and transaction hashes of a quarantined branch. RPC tracking resumes
  at the existing L1 cursor. Conflicts with the retained prefix or a missing
  recovery source keep the rollback checkpoint open.
- **Finality monitoring** — the enabled settlement plugin checks the last
  reconciled L1 status and commitment before advancing and after 15 idle
  seconds. The built-in atomic witness stores persist the full L1 commitment
  hash with finality, before publication. Recovery checks it alongside any RPC
  digest, even after a failed publication. The watermark write checks the
  canonical history revision. A revert removes the affected digests after
  validating the retained prefix and canonical root. Archived
  identities distinguish a vacated height from a reverted replacement.
- **Batch recovery after governance rollback** — the wired batcher releases
  unfinished reservations and restarts from the retained block and state root.
  Built-in deposit and call sources restore the reverted messages and their
  durable scanner entries. The host checks the retained prefix for conflicting
  consumption before requeueing. See [settlement recovery](docs/persistence.md#7-proof-witness-and-settlement-recovery-neol2persistencekeyvalueproofwitnessstore).
- **RPC settlement recovery** — after durable execution, settlement indexes each
  L1 deposit nonce with its batch number. Offline checkpoint recovery reconstructs
  the index independently of L1 finality. Governance rollback keeps its checkpoint
  until execution state and the affected RPC records have both been restored.
  The ZK host publishes finalized RPC batches with both complete proof sets
  in one conditional write. RPC preserves the original L1 proof independently
  of the local proof manifest. Publication and rollback isolate receivers'
  mutable inputs. Rollback checks for concurrent proof repair and
  branch changes before deleting proofs. Both built-in routers commit an
  ordered message proof set in a separate transaction and check absent keys
  on rollback. Third-party per-message sinks remain supported.
  Removed published heights report `Reverted` across restarts until the
  replacement batch and marker removal commit together.
  See [RPC store recovery](docs/persistence.md#4-rpc-store-proofs-neopluginsl2rpcinmemoryl2rpcstore).
- **Forced-inclusion spam control** — consolidated `RollupHub` charges `setFee` / `getFee`
  in native GAS only; the fee remains in RollupHub and there is no configurable token or recipient.
  Contract default 0 is development-only: production deployment requires a positive fee, sets it,
  and reads it back. `OnNEP17Payment` accepts only exact native-GAS payment by the transaction sender.
  CEI ordering plus atomic fault rollback prevents nonce reuse and partial state. Entries preserve
  their canonical RPC encoding while continuation values respect Neo core's 65535-byte storage bound.
- **Audit pipeline** — 6 invariant checks (continuity / proof-validity /
  public-input hash / no-zero-proof / DA availability / batch range).
- **CLI tooling** — `neo-stack` plan-printers + `validate` subcommand;
  `neo-hub-deploy` declarative L1 deploy planner (now scaffolds the
  external-bridge stack alongside NeoHub: 6 steps + explicit verifier,
  payout-route, liquidity, governance-lock, and DA post-deploy wiring
  hints); `neo-external-bridge` operator CLI for bridge committee
  setup + dual-side deploy planning.
- **Cross-foreign-chain bridge (Phase B + C — doc.md §11.3)** —
  pluggable M-of-N committee verifier (`NeoHub.MpcCommitteeVerifier`
  with secp256k1 + ed25519 dispatch, replay-protected per nonce; now
  also stores per-signer bond-holder member binding via
  `RegisterCommitteeWithMembers`) + `NeoHub.ExternalBridgeRegistry`
  for verifier dispatch + `NeoHub.ExternalBridgeEscrow` (locks
  NEP-17 outbound + verifies inbound via registry + atomically releases
  funded NEP-17 for the explicit L1 domain or invokes a mandatory
  version/update-counter-pinned payout-v1 adapter for an L2 destination;
  immutable/reverse-unique asset mapping, replay protection,
  and irreversible proposal-only production governance) +
  `NeoHub.ExternalBridgeBond` (committee bonding mirroring
  `SequencerBond`) + `NeoHub.MpcCommitteeFraudVerifier` (Phase C —
  proves equivocation cryptographically + slashes the full bond +
  pays the reporter; replay-protected per `(chainId, signerIdx)`) +
  `L2NativeExternalBridgeContract` (Neo core native L2-side burn/mint counterpart).
  Eth-side `NeoExternalBridgeRouter.sol` (Solidity 0.8.24,
  **60 Foundry tests** = 37 single-chain coverage + 6 audit-regression
  (fee-on-transfer custody, non-standard ERC-20 returns, contract-wallet
  ETH receive) + 10 outbound-deadline guard + 7 multi-chain
  pinning per-instance state isolation across 17 canonical mainnet
  slots) ships in `external/foreign-contracts/eth/`. The same Solidity
  bytecode deploys unchanged on **any EVM chain** — constructor
  parameterizes `externalChainId`, `EthRpcEventSource` polls
  `eth_getLogs` against any EVM RPC endpoint, and the secp256k1
  `Signer` is reusable. Canonical 16-slot family banks in
  `watchers/neo-bridge-watcher-eth/src/chains.rs` cover Ethereum,
  Tron, BSC, Polygon, Arbitrum, Optimism, Base, Avalanche, Linea,
  zkSync Era, Scroll, Mantle, Fantom/Sonic, Celo; adding a new EVM
  chain takes 5 steps and writes zero new code (operator runbook in
  `docs/external-bridge-evm-chains.md`). Off-chain signing core
  lives in `watchers/neo-bridge-watcher-eth/` (Rust crate,
  byte-for-byte parity tests against the C# encoder, end-to-end
  orchestration with mockable trait abstractions). 7 real-secp256k1 tests in
  `UT_MpcFraudProof_RealCrypto.cs` pin the equivocation proof shape
  end-to-end (happy path + identical-messages reject + different-nonces
  reject + wrong-pubkey reject + chainId-mismatch reject + nonce-zero
  edge + committee-blob layout invariant).

### Optimistic-challenge fraud-proof game — restricted v4 shipped

`GovernanceFraudVerifier` v1/v2 and `RestrictedExecutionFraudVerifier` v3 validate
structural evidence only. They are audit/advisory artifacts: `OptimisticChallenge`
rejects them before verifier dispatch, including when the owner/governance signs.
Legacy global permissionless registration is disabled.

The versioned v4 path is permissionless only for an exact chain-scoped profile.
It reads the canonical 321-byte `Challengeable` optimistic header from
`SettlementManager`, binds chain/batch/pre/post/tx roots, replay domain,
executor semantic id, canonical degenerate `[0,1]` transcript, transaction index,
claim id, and complete witness. It verifies the canonical single-leaf tx proof,
reconstructs the old and committed-new leaves against the committed pre/post
roots, executes one existing-key Counter Increment transition from the old
pre-state path, returns false for a correct committed transition, and returns
true only for an actually incorrect committed root.
`OptimisticChallenge` consumes successful v4 claim ids and writes CEI guards
before atomic revert/slash calls.

This is trustless only inside the declared restricted semantic profile; it is
not a general NeoVM claim:

| Item | What's still missing | Where |
|------|---------------------|-------|
| General NeoVM / multi-transaction fraud proofs | The current batch header has no committed transaction count or intermediate execution-trace root, so v4 deliberately accepts only `txIndex=0`, `txCount=1`, interval `[0,1]`, and semantic id `Hash256("neo4-executor:counter-increment-existing-key:v1")`. Arbitrary NeoVM opcodes, other custom executors, key insertion/deletion, and multi-tx bisection fail closed. A general protocol needs committed tx-count/trace anchors plus complete single-step NeoVM semantics. | Restricted v4 ✅; general NeoVM ❌ |
| Default deployment automation | The 6-step production planner deploys the consolidated NeoHub portfolio (`Sp1Groth16Verifier`, `ZkVerifier`, `MultisigVerifier`, `GovernanceController`, `RollupHub`, `SharedBridge`) in dependency order, requires explicit non-zero relay/domain inputs, and smoke-checks verifier configuration plus profile state. Legacy empty verifier deployments are not registered and remain fail closed. | ✅ Production planner + legacy fail-closed compatibility |

### Reference / scaffolding — operator must replace

These are the deliberate "framework provides seam, operator brings impl"
boundaries. They're functional for the in-process devnet and tests, but
production would inject a real implementation through the documented
interface:

| Reference / scaffolding default | Production needs | Plug-in point |
|---------------------------------|------------------|---------------|
| `ReferenceTransactionExecutor` (devnet/tests) | `RiscVTransactionExecutor` ships in `src/Neo.L2.Executor.RiscV/` and is the canonical Neo N4 L2 executor (`--executor riscv`, also accepted as `--executor neovm2-riscv`). `ApplicationEngineTransactionExecutor` remains available only for legacy NeoVM compatibility checks (`--executor neovm`) and N3-era state-continuity tests. | `ITransactionExecutor` |
| `ReferenceBatchExecutor` + `DerivedPostStateRootOracle` (XOR placeholder) | `MerkleStatePostStateRootOracle` computes a root or one key’s inclusion path from an ordered snapshot. The SP1 execution profile checks the same root convention against native output and atomic state transitions. The oracle alone does not establish transaction or proof validity. | `IL2BatchExecutor` / `IPostStateRootOracle` |
| `MockRiscVProver` / `MockRiscVVerifier` (in-process testing) | Real ZK prover lives out-of-process: `prove-batch daemon` (Rust, `bridge/neo-zkvm-host/`). The .NET `L2ProverPlugin` keeps the in-process Zk path mock-only by design — see `docs/launching-an-l2.md` § "Prover deployment" | `IL2Prover` / `IL2ProofVerifier` |
| `PassThroughRoundProver` is a deterministic reference combiner; `MultisigRoundProver`, `MerklePathRoundProver`, and the dedicated `neo-zkvm-gateway-{guest,host}` SP1 terminal path ship | Operators may still add Halo2/Risc0 alternatives; the bundled SP1 path requires canonical compressed batch sidecars and proving hardware | `IRoundProver` + Gateway file queue |
| `InMemorySequencerCommitteeProvider` (devnet/tests) | `RpcSequencerCommitteeProvider` ships in `src/Neo.L2.Sequencer/` — production L1-RPC poller with configurable cache TTL, parallel status fanout across known keys, operator-supplied known-keys bootstrap (genesis + RegisterKnownKey hook for event-driven additions). `IsRegisteredAsync` always hits L1 (source of truth) | `ISequencerCommitteeProvider` |
| `InMemoryForcedInclusionSource` (devnet/tests) | `RpcForcedInclusionSource` + `RpcForcedInclusionEventScanner` ship in `src/Neo.L2.ForcedInclusion/`. Production wiring scans finalized L1 blocks, accepts strictly decoded contract-bound legacy `ForcedTxEnqueued` or consolidated `ForcedTransactionEnqueued` logs, durably persists each nonce before advancing a hash-verified restart cursor, then issues bounded parallel `getForcedInclusion` + `isConsumed` reads (exact missing-method fallback to `getEntry`) and returns nonce order. All consumption paths check the RollupHub head before deleting scanner records. Nonce zero, canonical full-entry decoding, finalized-history mismatch, and malformed logs are covered; manual `RegisterNonce` is recovery-only. **V2 batch proofs now bind every consumed nonce/txHash to the real L1 queue head through the independently recomputed `forcedQueueBinding`; formal candidate CI and deployment evidence remain open.** | `IForcedInclusionSource` |
| In-process deposit injection (devnet) | `RpcSharedBridgeDepositSource` + scanner + `InMemorySharedBridgeDepositSource`. Full lifecycle: **Scan at seal** (`L1MessageDrain.FromDeposits`) → **Drain (reserve)** → durable batch seal → **ConfirmConsumed** (or **ReleaseReservations** on persist failure). `L2BatchPlugin.WireL1MessageInbox` is the production composition root for deposits ± MessageRouter; `L2SettlementPlugin.Wire` / `WireProduction` attach the same inbox before the sealed-batch sink (and may own the RPC deposit source when `SharedBridgeHash` is set). Unit evidence covers scan-at-seal, seal-confirm, persist-fail release/retry, and settlement wiring fail-closed. | `ISharedBridgeDepositSource` |
| `InMemoryMessageRouter` (devnet/tests) | `RpcMessageRouter` + `RpcMessageRouterEventScanner` ship in `src/Neo.L2.Messaging/`. Production discovers finalized SharedBridge `L1ToL2Enqueued` events through a durable cursor and reads only canonical `getL1ToL2Message`; missing methods, VM faults and malformed responses fail closed without another ABI fallback. Source/target/type/nonce and canonical hash are bound before reservation. Both router calls and SharedBridge deposits follow reserve → durable persist → confirm/release, with committed-artifact reconciliation before new blocks after restart. Recovery currently scans all durable artifacts (linear startup cost; no large-scale performance claim). Local outbox for outbound; pluggable finalized-proof store for `GetMessageProofAsync`. `WireProduction` owns the stack when `MessageRouterHash` is set, or when `SharedBridgeHash` is set with non-zero `MessageRouterDeploymentHeight`, and installs it on `L2BatchPlugin` via `WireL1MessageInbox` (exposed as `batchPlugin.MessageRouter`). The real SharedBridge RPC test executes production `sendMessage` and separately verifies canonical-only/fault fail-closed behavior; it remains an in-memory chain without wallet signing, dBFT or funded deployment. Generic L2→L1 calls now have a finalized-commitment proof path and local real-VM receiver delivery through `SharedBridge.FinalizeL2ToL1Message`; independent DA artifact recovery is wired separately in the settlement host. Neither capability is a signed, funded live-network acceptance result. | `IMessageRouter` |
| `InMemorySettlementClient` | `L2SettlementPlugin.WireProduction` constructs the real `RpcSettlementClient` + network-pinned `RpcTransactionSender` + durable forced-inclusion event scanner/source/finalizer; for ZK/Multisig the pipeline calls `SubmitAndFinalizeBatchAsync` and the production submitter emits the four-argument `submitAndFinalizeBatchV2` against `RollupHub` (`submitBatchV2` for the two-step path). The current public-input hash uses the **384-byte V2** domain (352-byte historical prefix ‖ `forcedQueueBinding` 32 bytes); V1 non-zero forced consumption fails closed. `RpcSettlementClient` also reads and strictly decodes `getBatchCommitment`; recovery/reconciliation compares the canonical L1 commitment before advancing local lifecycle state. Operator supplies the reviewed `INeoTransactionSigner` and opens RocksDB at the recommended `data/settlement/*` paths (heights default from plugin config when set by `--from-deploy-report`) | `ISettlementClient` / `ISettlementBatchCommitmentClient` / `INeoTransactionSigner` |
| `InMemoryDAWriter`, `NeoFsLikeDAWriter` (dev/sim only) | Production: `NeoFsRestDAWriter` + `NeoFsRestDAReader` via `WithProductionBackend`, or a reviewed NeoFS SDK adapter with independent retrieval. `ZkLocalHostComposition.Open` requires an independently supplied production reader with the writer's exact mode/receipt profile and exposes `RecoverFromDaAsync`; LocalDA remains excluded. The pipeline validates canonical payload/receipt/continuity/L1 commitments, persists immutable artifacts before atomic state repair, and never overwrites a conflicting local artifact. This is single-batch recovery, not funded live-DA disaster-recovery evidence. | `IProductionDAWriter` / `IProductionDAReader` |
| `JsonRpcL1DAWriter` (signer = delegate), `CommitteeAttestedDAWriter` (committee = delegate) | Signed L1 transactions / real DAC committee credentials supplied through DI | `IDAWriter` |

### Operator execution boundaries

Transaction-producing commands support an explicit signed path, and process commands
supervise the real operator binaries:

- `neo-stack register-chain`, `deploy-bridge-adapter`, and `submit-batch` retain a
  deterministic plan mode; `--broadcast` selects a local WIF or fail-closed
  external signer command, preflights, signs, broadcasts and confirms.
  Explicit `register-chain --dry-run` leaves live report files uninstalled.
  Inconsistent network and contract options stop registration before import.
  RollupHub and the 91-byte codec enforce the same security/DA combinations
  and model ranges. The two-argument `updateChain` checks the embedded ID.
  The single-argument form remains available. One read-only script verifies status, genesis and
  every configuration byte in one post-confirmation VM snapshot.
  Bridge mapping validates platform IDs and decimals offline. Both sides preflight
  before signing and sign before submission. L1 mapping readback gates L2 submission.
  L2 checks both asset lookups and decimals. Each transaction settles independently.
- `neo-stack start-sequencer` and `start-batcher` launch a reviewed Neo.CLI deployment
  through `ProcessStartInfo.ArgumentList`, propagate its exit code, and terminate the child
  gracefully on SIGINT/SIGTERM before a bounded kill fallback.
- `neo-stack start-prover` launches the real `prove-batch daemon` with durable inbox/archive
  directories and the same supervision guarantees.
- `start-sequencer --sync-committee` submits the canonical native
  `setSequencerValidators` governance transaction before launch; `--sync-only` performs only
  the confirmed rotation.

The [wallet guide](docs/wallet-integration.md) covers unsigned bridge
scripts and the [external signer protocol](docs/operator-signer-command-protocol.md).
External adapters keep provider keys outside the CLI. The local WIF path
loads devnet private keys.

### Out of repo by design

- A Neo.CLI/DBFTPlugin binary distribution is operator-supplied. The repo does not claim a
  non-existent `r3e-network/neo-node` release; `neo-stack` validates the supplied deployment
  and the r3e Neo core's native selector makes the unmodified DBFTPlugin consume the on-chain
  L2 validator set.
- **[Web Explorer](sdk/web-explorer/README.md)** ships as one static HTML file
  with the TypeScript SDK. It queries batches and deposits, verifies withdrawal
  inclusion, audits adjacent state roots and prepares deposit and faucet
  commands. The page never signs or broadcasts. Faucet reminders are local.
  CI checks the embedded module against the SDK and explorer sources.
- **Typed SDKs**: source implementations are present in four languages — `src/Neo.L2.Sdk/` (.NET),
  `sdk/typescript/` (TS), `sdk/rust/` (Rust), and `sdk/python/` (Python).
  All consume one canonical conformance vector set, expose the same wire shape
  and 4-class error taxonomy, and have opt-in live N3/N4 node tests.
  All four check structured batch fields against the canonical commitment.
  Exact commitment queries and waits bind status to that batch, including its proof.
  The explorer uses the same checks for batch and withdrawal results.
  All four support the latest-batch extension, finality polling with a deadline,
  and custom HTTP headers. Each SDK derives absent batch status names and
  rejects conflicting names or unknown codes. See the [SDK guide](sdk/README.md) for transport limits.
- **Faucet CLI**: `tools/Neo.L2.Faucet.Cli/` (`neo-l2-faucet`) — production
  drip with rate limiting + RocksDB-persisted journal.

### Bottom line

The framework is **architecturally complete + sufficient for a devnet** with
real cryptographic primitives, real persistence, real test coverage. It is
**not** a turnkey mainnet deployment — operators targeting production must
(a) replace the reference / in-memory scaffolding through the documented
plug-in seams, (b) deploy `RollupHub` with a positive native-GAS fee through
`neo-hub-deploy`, which sets and verifies `setFee` / `getFee`, and validate funded
enqueue cost and outer-transaction limits on the target network to enable spam control,
(c) use the `*WithProof` variants of `SettlementManager.VerifyWithdrawalLeaf*`
and `EmergencyManager.EscapeHatchExit` (the no-proof variants are
intentional single-leaf fast paths, only valid when the relevant tree has
exactly one entry), and (d) supply audited Neo.CLI/DBFTPlugin and HSM/KMS operator
deployments for the documented process/signing seams.

## Completed work — by code

### Off-chain libraries (`src/Neo.L2.*`)

| Project                   | Role                                                              |
| ------------------------- | ----------------------------------------------------------------- |
| `Neo.L2.Abstractions`     | 7 interfaces + 14 model records (doc.md §19)                      |
| `Neo.L2.Batch`            | `L2Batch` and `BatchBuilder` capture inputs on append, `SealedBatch` isolates readers and builds canonical forced paths once, deterministic `BatchSerializer`        |
| `Neo.L2.State`            | `MerkleTree` (Neo `Hash256` with odd-node duplication), `KeyedStateMerkleTree` (one-pass roots and single-key paths for strictly ordered snapshots), **`MerkleProofSerializer`** (canonical 48 + 32×N byte wire format consumed by L1 SharedBridge), `MessageHasher`, `WithdrawalTree`, `MessageTree`, `StateRootCalculator` |
| `Neo.L2.Bridge`           | `AssetRegistry`, `DepositPayload`, `SharedBridgeDepositRecord`, `DepositProcessor`, `WithdrawalProcessor`, production `RpcSharedBridgeDepositScanner` + `RpcSharedBridgeDepositSource` (DepositEnqueued → GetDeposit → canonical L1→L2 message). Processors emit `l2.bridge.deposits/deposits_rejected/withdrawals/withdrawals_rejected` |
| `Neo.L2.Messaging`        | `IAtomicMessageProofSink`, `IAtomicFinalizedOutputSink`, `MessageBuilder`, `L1MessageInbox`, `L1MessageDrain` with per-source snapshots and retryable releases, `ValidatedL1Calls` for digest-based inbox recovery, `L2Outbox` (emits `l2.messaging.emitted`), `InMemoryMessageRouter` / `RpcMessageRouter`, canonical external-message encoder/decoder, and `FinalizedMessageProof` + `IFinalizedMessageProofSink` for strict, idempotent finalized L2→L1 proof supply |
| `Neo.L2.ExternalBridge`   | Finalized L1 payout-queue scanner + RocksDB durable outbox + prepared-transaction recovery + authenticated L2 native credit and L1 acknowledgement clients. State advances `enqueued -> credit-prepared -> credited -> ack-prepared -> acknowledged`; exact message bytes/hash and L2 transaction receipt are replay-checked across restart. |
| `Neo.L2.Proving`          | Stage 0 multisig (`AttestationProver`/`Verifier`), Stage 1 optimistic (`OptimisticProver`/`Verifier` + bond payload), Stage 2 mock RISC-V (in-process testing seam); `VerifierRegistry`. Real Stage-2 ZK proving lives in `bridge/neo-zkvm-host/` (Rust) — a separate process operators run as the `prove-batch daemon`. |
| `Neo.L2.Executor`         | `SPEC.md` + fixed 105-byte `Receipt`, pluggable `ITransactionExecutor` / `IPostStateRootOracle` / `IL1MessageProcessor`, `ReferenceBatchExecutor` (input snapshots, complete Neo decode before inbox processing, callback identity and FAULT checks, incremental transaction and receipt roots), `NeoBatchTransaction` (full pre-root validation, private inbox and transaction state, freeze before post-root, complete-state compare-and-swap via `IBatchStateBinding<T>` adapters), per-instance `TransactionNonceWindow` with batch-scoped reservations, **`ExecutionStateTransaction` (ordered snapshot merge, per-key commit conditions including net no-ops) + canonical execution effects V1 + `KeyedStateStore` + `KeyedStateRootOracle`**, plus complete `NEO4STW1` capture and SHA-256-pinned `Sp1StatefulBatchExecutor` with validated `NEO4EXR1`; its committed-artifact state sink replays and atomically commits the exact post-state only after durable artifact publication. `CanonicalBatchEffectsSerializer` strictly recovers `NEO4EFX1`, and `FinalizedMessageProofGenerator` derives commitment-bound canonical L2→L1 message proofs |
| `Neo.L2.ForcedInclusion`  | `IForcedInclusionSource` returns detached queue entries. The RPC source checks consumption against the RollupHub head, validates contiguous batch prefixes and keeps incomplete discovery reads out of the cache. The local queue supports durable recovery and consumption with RocksDB and emits `l2.forced_inclusion.observed` on enqueue. |
| `Neo.L2.Sequencer`        | `ISequencerCommitteeProvider` + in-memory/RPC backends, optional RocksDB durability, and `SequencerCommitteeTransactionBuilder` for canonical native validator rotations. The r3e Neo core's stock `Governance.GetNextBlockValidators` reads the configured `L2SystemConfigContract` set, so an unmodified DBFTPlugin follows consensus state. |
| `Neo.L2.Censorship`       | `CensorshipDetector` — turns overdue forced-tx entries into `CensorshipReport[]` (emits `l2.censorship.reports` per detection batch) |
| `Neo.L2.Challenge`        | `FraudProofPayload` v1/v2/v3 governance evidence + `RestrictedFraudProofV4` canonical codec/reference verifier + `ChallengeOrchestrator` (`InspectAsync` replay detection, `InspectWithBisectionAsync` log-N narrowing) + `BisectionGame`; v4 is SettlementManager/root/replay/semantic/claim/witness-bound and deliberately single-tx Counter-only |
| `Neo.L2.Settlement.Rpc`   | JSON-RPC client + confirmed `RpcTransactionSender` + `RpcSettlementClient` using one read-only VM snapshot for each batch's status and commitment. `RpcForcedInclusionFinalizationClient` also checks the head and consumption flags in that snapshot. `RpcPendingBatchFinalizer` checks pending status in the transaction and reuses the recorded ZK or multisig commitment. Split contracts require a head getter and provide separate reads. |
| `Neo.L2.Audit`            | End-to-end chain auditor: `ContinuityCheck` + `ProofValidityCheck` + `NoZeroProofCheck` + `PublicInputHashConsistencyCheck` + `DAAvailabilityCheck` + **`BatchRangeCheck`** + `ChainAuditor` (auto-emits `l2.audit.runs` + `l2.audit.failures`) |
| `Neo.L2.Telemetry`        | `IL2Metrics` (counter/histogram/gauge) + `NoOpMetrics` + `InMemoryMetrics` + `MetricsSnapshot` + `PrometheusExporter` + `MetricsRequestHandler` (`/metrics` + **`/healthz` + `/readyz`**) + `MetricsHttpServer` (TcpListener-based, no third-party deps) + canonical `MetricNames` + `MetricCatalog` (operator-facing HELP descriptions) |
| `Neo.L2.Persistence`      | **`IL2KeyValueStore` abstraction + atomic-complete-state `IAtomicL2KeyValueStore` + `InMemoryKeyValueStore` + `RocksDbKeyValueStore` (RocksDB 11.8.1.4423, Snappy compression by default).** Wired into `KeyedStateStore`, `InMemoryL2RpcStore`, `InMemoryMessageRouter`, `InMemoryForcedInclusionSource`, `InMemorySequencerCommitteeProvider`, `PersistentDAWriter`, and SP1 post-state commit so production data survives restart. Managed RocksDB batches merge privately owned snapshots in byte order and validate the entire live state under the writer lock before one synchronous delta write. Per-component reopen and replacement tests pin durability and no-partial-write behavior. |
| `Neo.L2.Executor.RiscV`   | **Phase 4 stateful RISC-V execution engine.** Binds `libneo_riscv_host`'s `neo_riscv_execute_script_with_host` callback ABI with rooted delegates, `GCHandle` transaction context, explicit native/callback buffer ownership, recursive stack marshalling, Neo runtime/storage/iterator callbacks, real native + host fee accounting, and HALT-only state/effect commit. Unknown and not-yet-safe consensus syscalls fail closed. Native lib operator-deployed via `LD_LIBRARY_PATH` or alongside the C# binaries. |

### Native FFI bridge (`bridge/`) + watchers (`watchers/`)

| Crate                       | Role                                             |
| --------------------------- | ------------------------------------------------ |
| `neo-zkvm-guest`            | One Rust crate with two binaries over the same execution core: the SP1 RISC-V guest verifies `NEO4PWIT` and commits its public-input hash; host-native `neo-zkvm-executor` consumes `NEO4EXEC` + complete `NEO4STW1` and emits content-addressed `NEO4EXR1` for the C# sequencer execution boundary. N4 genesis V1 supports the bounded native/syscall profile and immutable deployed-contract descriptor set; unsupported semantics fail closed. |
| `neo-zkvm-host`             | Rust binary (sp1-sdk 6.2.1): `prove-batch daemon --watch <dir> --gateway-sidecars <dir>` emits terminal batch proofs and tuple-bound compressed child sidecars. Its private, bounded queue prunes content-addressed artifacts only after a hash-bound settlement acknowledgement. Build scripts validate SHA-256/VK from one Docker ELF snapshot, then embed an isolated read-only Cargo `OUT_DIR` copy. Also exposes `execute()` / `prove()` / `prove_compressed()` / `verify()`. |
| `neo-zkvm-gateway-host`     | Rust binary (sp1-sdk 6.2.1): `prove-gateway daemon --queue <dir> --child-proofs <dir>` verifies canonical child sidecars and emits the terminal 356-byte recursive Gateway Groth16 proof. |
| `neo-bridge-watcher-eth`    | Rust crate: messaging + signing core for the **entire EVM family** ↔ Neo external bridge. Same daemon binary serves Ethereum, Tron, BSC, Polygon, Arbitrum, Optimism, Base, Avalanche, Linea, zkSync, Scroll, Mantle, Fantom, Celo — chain-id is a config field, not a code dimension. Canonical `ExternalCrossChainMessage` encoder (byte-for-byte parity with C# `Neo.L2.Messaging.ExternalMessageHasher`) + `NeoProofBytes` / `EthProofBytes` encoders (same signatures, two wire formats) + curve-agnostic `Signer` trait + `WatcherCore<S, ES, NS, J>` orchestration that pins the safety invariant *cursor MUST NOT advance on submit failure*. Default and `live-rpc` suites are discovered from `src/live/` and `tests/` rather than documented as a brittle static split. The daemon source includes graceful SIGTERM/SIGINT shutdown, `flock(LOCK_EX | LOCK_NB)`-based concurrent-instance detection, per-chain `min_confirmations`, and `/healthz`, `/info`, and `/metrics` endpoints. Reference k8s + systemd manifests live in `watchers/neo-bridge-watcher-eth/deploy/`; independent audit and current-revision live deployment evidence remain operator gates. |
| `neo-bridge-watcher-tron`   | Rust crate: thin re-export of `neo-bridge-watcher-eth` with Tron-specific chain-id constants (`TRON_MAINNET_CHAIN_ID = 0xE000_0010` + Nile/Shasta testnets). Tron uses the same secp256k1+SHA256 + Keccak256 address derivation as Ethereum, so no separate messaging or signing core is needed — confirmation that the Phase-B abstractions were chain-agnostic at the right level. Source tests pin chain-id namespacing + cross-chain hash distinctness. |
| `neo-bridge-watcher-sol`    | Rust crate: `Ed25519FileSigner` implementing `Signer` with `curve_tag = 2` (vs Eth/Tron's 1) — validates the curve-agnostic refactor. Solana chain-ids (`0xE000_0020..2F`). On-chain dispatch flows to `CryptoLib.VerifyWithEd25519` per the registered curveTag. Per `doc.md` §11.3.4, Solana stays MPC-committee-only (Tower BFT light client is too expensive on-chain); the committee model handles Solana via the same trait surface. Source tests include real `ed25519-dalek` sign+verify and trait-object polymorphism coverage. |

#### Foreign-side router artifacts (`external/foreign-contracts/`)

| Path                        | Role                                             |
| --------------------------- | ------------------------------------------------ |
| `eth/`                      | `NeoExternalBridgeRouter.sol` (solc 0.8.24, via_ir + optimizer). Locks ETH/ERC-20 bound for Neo, finalizes Neo → Eth withdrawals via committee-attested `ecrecover` proofs. **44 Foundry tests** with real `vm.sign` round-trips: 37 single-chain (constructor + committee + custody + withdrawal + access/payload/signature/reentrancy guards) + 7 multi-chain (17 canonical mainnet slots construct, out-of-namespace ids reject, per-router state isolation across nonces / committees / chain-id stamping, BSC router rejects Polygon-claiming messages). Deploys unchanged on Ethereum, BSC, Polygon, Arbitrum, Optimism, Base, Avalanche, Linea, zkSync Era, Scroll, Mantle, Fantom, Celo, Tron via `forge create` with the right `externalChainId` constructor arg. |
| `tron/`                     | README pointing at `eth/` since TVM is EVM-flavored — same Solidity, different `externalChainId` constructor arg (`0xE000_0010` mainnet / `0xE000_0011` Nile / `0xE000_0012` Shasta). Documents tronbox / tronweb deployment, Tron-specific energy/bandwidth budgeting, and TVM opcode caveats. The full slot allocation table for *every* supported EVM chain lives in `watchers/neo-bridge-watcher-eth/src/chains.rs` — Tron is one of 14 chain families. |
| `sol/`                      | Anchor program implementing the same semantics on Solana: PDA-based state (`BridgeState` + `Vault` + per-`(chainId, nonce)` `ConsumedNonce` for replay protection), ed25519 verification via Solana's sigverify precompile (the canonical Wormhole/Neon pattern — saves ~30k CU/sig vs in-program ed25519), four instructions (`initialize` / `set_committee` / `lock_sol_and_send` / `finalize_withdrawal`). Source-only in this iteration; operators run `anchor build` + `anchor test` against `solana-test-validator`. v0 is SOL-only (SPL deferred), `MSG_TYPE_CALL` reverts, recipient zero-pads upper 12 bytes. Reviewed-needed flag in the README before mainnet. |

### neo-node plugins (`src/Neo.Plugins.L2*`)

| Plugin                       | Role                                                  |
| ---------------------------- | ----------------------------------------------------- |
| `Neo.Plugins.L2Batch`        | Hooks `Blockchain.Committed`; `BatchSealer` preserves earlier blocks and inbox reservations on interrupted appends. The plugin prevents callback reentry, validates rollback targets before releasing reservations, retries confirmation after successful persistence on the same branch, checks recovered inbox history before confirmation and emits `l2.batch.sealed/seal_latency_ms/tx_count` via `WithMetrics()` |
| `Neo.Plugins.L2Settlement`   | Durable execution/DA/witness/proving/settlement coordinator. Indexes L1 nonces by type and tracks the last forced queue nonce during startup. Validates retained and archived history before resuming rollback. Checkpoint recovery discards unstable history scans before state repair and refreshes RPC deposits by revision. New batches and DA recovery check it before execution. Built-in stores compare the canonical revision inside the atomic commit. `Sp1SettlementExecutionStack.Create` binds the real stateful executor, atomic state, native binary SHA-256, file-queue prover, VK, and exact ZK profile; the pipeline rejects missing predecessors, block gaps, and state-root gaps before execution or DA, then durably commits and byte-verifies each immutable proof artifact before invoking its idempotent state sink. Retry/startup replay repairs an interrupted artifact/state handoff. `RecoverFromDaAsync` reconstructs one canonical batch through an independent production reader, verifies an existing L1 commitment, preserves conflicting local artifacts, and repairs state only after immutable commit. Reconciliation, checkpoint repair and DA recovery validate status and commitment together per batch. Legacy clients recheck status after the commitment read, leaving same-status replacements undetectable between calls. `WireProduction` validates explicit endpoint/network/non-zero NeoHub hashes, requires durable witness and forced-event stores, and owns the real RPC sender/client plus paired forced-inclusion source/finalizer; `Wire` preserves caller-owned test/custom DI. Strict contiguous settlement uses durable bounded retries, explicit poison status, and exact-artifact operator reset without bypassing later batches. **Emits `l2.settlement.{submitted,submit_failures,submit_latency_ms,pending,retries,poisoned}` + `l2.proving.generated/latency_ms` via `WithMetrics()`** |
| `Neo.Plugins.L2Bridge`       | Hosts `AssetRegistry` + `DepositProcessor` + `WithdrawalProcessor`; emits `l2.bridge.{deposits,withdrawals,*_rejected}` via `WithMetrics()`. Generic L2→L1 receiver delivery is implemented by the L1 SharedBridge/RollupHub finalized-proof path rather than this L2 plugin. |
| `Neo.Plugins.L2DA`           | Picks DA writer by `DAMode` config — `InMemoryDAWriter` (External default), **`NeoFsLikeDAWriter`** (dev semantic simulator only), production NeoFS via **`NeoFsRestDAWriter` + `NeoFsRestDAReader`** through `WithProductionBackend`, `CommitteeAttestedDAWriter` (DAC mode, operator-injected), `PersistentDAWriter` over RocksDB when `DataDirectory` is set, L1 mode requires operator-supplied L1-RPC writer (`JsonRpcL1DAWriter`); production profile rejects local/simulated fallbacks; `WithMetrics()` wraps the chosen writer in `MetricsEmittingDAWriter` (mode-tagged `l2.da.published/publish_latency_ms/publish_failures`, plus **`l2.da.is_available_checks/is_available_results`** on `IsAvailableAsync`); **`FailoverDAWriter`** provides caller-injected same-mode/same-receipt-kind endpoint fallback on IO failures only; cancellation and invalid receipts fail closed with no cross-mode downgrade. Independent production readers are consumed by the settlement recovery path; live funded retrieval remains an acceptance gate. |
| `Neo.Plugins.L2Prover`       | Hosts `IL2Prover` for the configured `ProofType`      |
| `Neo.Plugins.L2Rpc`          | 10 canonical RPC handlers (doc.md §14.1) plus the `getlatestbatchnumber` extension for the full u64 range + official network-scoped `RpcServerPlugin.RegisterMethods` integration + `IL2RpcStore` (`InMemoryL2RpcStore` with optional `IL2KeyValueStore` for withdrawal/message proofs); atomic ZK batch and inclusion proof publication, same-snapshot status and optional commitment hash, strict argument counts, exact decimal-string u64 wire shape, chain/request binding, and per-method `l2.rpc.calls/latency_ms/failures` tagged by `method` |
| `Neo.Plugins.L2Gateway`      | `BinaryTreeAggregator` with pluggable `IRoundProver` (default `PassThroughRoundProver`); `PassThroughAggregator` for flat aggregation; emits `l2.gateway.aggregations/batches_aggregated/aggregation_rounds/aggregation_latency_ms`; **`RetryingGatewayProofProver`** provides the proving retry seam — `TimeoutException` → idempotent resubmit with exponential backoff, fail-closed (`InvalidDataException`/`ArgumentException`) errors never retried |
| `Neo.Plugins.L2Metrics`      | **Composition root**: hosts the shared `IL2Metrics` sink + `MetricsHttpServer`; other plugins call `metricsPlugin.Metrics` and pass to their `WithMetrics()` setters; configurable bind address + port + readiness predicate |

### Smart contracts - 6 NeoHub projects + 10 Neo core native L2 contracts

**NeoHub L1 suite (4 core Pillar projects + 2 dedicated verifiers / 6 production):**
- **`NeoHub.RollupHub`** (Pillar 1): Unified chain registry, batch settlement, DA verification, and position-bound Merkle inclusion for withdrawals and generic L2→L1 messages against named finalized commitments.
- **`NeoHub.SharedBridge`** (Pillar 2): Canonical asset escrow, token registry, and cross-chain message router, including strict canonical L2→L1 finalization with finalized-proof verification, replay protection, and atomic receiver callbacks.
- **`NeoHub.ZkVerifier`** (Pillar 3): Unified ZK validity router and SP1 Groth16/BN254 pairing verifier.
- **`NeoHub.GovernanceController`** (Pillar 4): Council multisig, timelock, emergency pause, and sequencer bond staking/slashing.
- **`NeoHub.Sp1Groth16Verifier`**: Dedicated immutable SP1 Groth16/BN254 proof verifier.
- **`NeoHub.MultisigVerifier`**: Committee-attested (multisig) proof verifier registered for `ProofType.Multisig`.


**L2 native (10):**
`L2BridgeContract` · `L2MessageContract` · `L2BatchInfoContract` · `L2FeeContract` · `L2PaymasterContract` · `L2SystemConfigContract` · **`L2NativeExternalBridgeContract`** (relay-witness-gated external payout endpoint; recomputes the canonical message hash, validates every field and local asset mapping, persists message/L2-transaction receipt before one-time mint, and rejects replay) · **`BridgedNep17Contract`** (canonical mint/burn NEP-17 representation for bridged L1 assets) · **`L2AccountAbstraction`** (validator/paymaster/nonce entry point) · **`L2InteropVerifier`** (L2-side global message-root mirror and inclusion verifier)

### Design-only and remaining gaps

These documents capture validated designs without adding speculative configuration or implementation:

| Document | Scope | Status |
| --- | --- | --- |
| [`docs/l2-fee-pricing-design.md`](docs/l2-fee-pricing-design.md) | Committee-governed L2 fee pricing surface (`BaseFee` + optional L1 DA data-cost pass-through), complementing the existing `L2FeeContract` distribution and `L2PaymasterContract` | **Design only**; requires fee-policy/spec review before implementation |
| [`docs/l2-auto-recovery-design.md`](docs/l2-auto-recovery-design.md) | Detection→action orchestration over existing health/metrics signals and the implemented DA/prover recovery seams | **Design only**; requires policy/config spec before implementation |

Remaining work is not an exhaustive two-item checklist. The 2026-11-16 forced-inclusion repairs align the RollupHub RPC reader/event/finalizer with the consolidated ABI, accept nonce zero, recompute Neo's single-SHA256 unsigned transaction identifier, validate complete transaction structure and P-256 group points, and make manual consumption queue-head-only and revertible. The 2026-11-17 **384-byte V2 public-input domain** appends `forcedQueueBinding` at offset 352, preserving the 321-byte commitment header and `publicInputHash` offset 284. The Rust prover now binds every consumed nonce and transaction hash to the contiguous L1 queue head, and RollupHub independently recomputes that binding from verified storage entries; historical 352-byte V1 rejects non-zero forced consumption rather than being silently redefined. This closes the identified queue-identity substitution code/protocol gap in the locally verified workspace. Exact-candidate CI, deployment evidence, and independent audit remain release acceptance gates. `ReportCensorship` intentionally separates permissionless evidence recording from owner/governance-authorized pause; doc.md §15.4 now records that anti-DoS decision. On 2026-11-17 SharedBridge `sendMessage` was corrected to store the complete canonical 61-byte-header message rather than raw payloads, with a 65474-byte payload bound before nonce allocation; `RpcMessageRouter` shares `MessageHasher.DecodeMessage` and binds source, target and nonce to the queue key. Existing raw-payload encodings remain rejected; because the system is not yet deployed, there is no legacy queue migration or alternate inbound ABI fallback. Router dequeue now reserves instead of irreversibly consuming; both router calls and deposits confirm only after durable batch persistence and release on pre-persist failure. Startup reconciles both source families from contiguous committed canonical artifacts before accepting blocks. This closes locally tested crash-induced loss/replay windows; startup currently scans all durable artifacts and has no large-scale performance validation. On 2026-11-18 generic L2→L1 finalization added strict canonical decoding, named-finalized-batch proof verification, and replay-protected receiver callbacks; root publication alone still does not establish delivery, and funded signed live acceptance remains open. Independent DA reader/profile binding and single-batch canonical artifact/state recovery are now wired into the production ZK host, with L1 commitment checks before lifecycle advancement. The DA failover and prover retry decorators remain caller-injected building blocks, not a deployed recovery system; complete historical recovery, funded independent retrieval, and live recovery drills remain acceptance gates.

### Tools (`tools/`)

| Tool                  | Role                                                  |
| --------------------- | ----------------------------------------------------- |
| `Neo.External.Bridge.Cli` | `neo-external-bridge` CLI: operator key-gen + dual-side committee setup + ordered deploy plan for the cross-foreign-chain bridge. `genkey` (real secp256k1 keypair → pub33 + ethAddr20 for the same identity; private key written to a file, 0600 on POSIX); `committee-blob` (validates each pubkey is a real secp256k1 point, rejects duplicates / oversize, emits Neo blob + matching Eth address list); `deploy-bundle` (cross-checks committee size + threshold, prints the ordered 4-step Neo+Eth wire-up checklist). Same plan-printer pattern as `neo-bridge` / `neo-l2-faucet` — no live RPC, no built-in signer. |
| `Neo.Stack.Cli`       | `neo-stack` CLI includes `bootstrap-genesis`, `rocksdb-backup` and `rocksdb-restore`. Signed transaction commands provide plan and confirmed `--broadcast` modes. `start-sequencer` / `start-batcher` supervise operator-supplied Neo.CLI deployments without a shell, validate protocol/validator/plugin consistency, propagate exit codes, and handle SIGINT/SIGTERM; `start-prover` supervises the real SP1 daemon. `init-l2` prepares isolated sequencer, batcher, and prover state directories and can install a reviewed Neo.CLI config without overwriting it. `bootstrap-genesis` materializes durable SP1 genesis roots; `register-chain --from-deploy-report` + `--genesis-manifest` closes the local L1 registration encoding path. |
| `Neo.L2.Devnet`       | `neo-l2-devnet <N> [--metrics-port <P>] [--data-dir <path>] [--config <path>] [--executor <kind>]` — runs N batches end-to-end with real `KeyedStateStore` continuity + sequencer committee + DA publish per batch + post-run `ChainAuditor` pass; with `--metrics-port` stands up a live HTTP server + self-scrapes `/metrics`, `/healthz`, `/readyz`; with `--data-dir` wires `RocksDbKeyValueStore` instances under that path so committee + state + RPC proofs + DA payloads survive restart. A zero count requires `--data-dir` and opens it read-only. Verification and restart check execution roots, proofs, DA payloads, deposits, continuity and current state. Finalized demo withdrawals have RPC inclusion proofs. Verified writable restarts restore missing proofs for eligible batches. Persistent runs bind the executor and effective labels in `rpc-proofs` and check native state for NeoVM. Positive counts recover pending writes and append single-block batches with the actual L1 inbox; with `--config <path>` reads §16.2 dimensions (security/da/sequencer/exit/gateway) from a `chain.config.json`; with `--executor counter` wires `Sample.CounterChainExecutor` end-to-end (state mutation via `KeyedStateStoreAdapter`, receipts and a cross-chain message from CounterTxBuilder transactions, plus a staged bridge withdrawal) so an operator can preview a real custom executor through the same pipeline. |
| `Neo.Hub.Deploy`      | `neo-hub-deploy` — declarative L1 deploy planner: scaffold / plan / verify |

### Tests

**The solution currently contains 39 test-class projects: 38 executable test assemblies plus
the SoftSeal support project. The integration suite builds one additional out-of-process RPC host,
so `tests/**/*.csproj` contains 40 projects. Cross-language gates cover the shared four-language SDK
conformance suite, Rust core/watchers/zkVM, Node, Solidity, Solana, vendored VM workspaces, and SP1
release proofs. The final 2026-11-17 B-2 acceptance/recovery and CI-resource-boundary local full-solution
run discovered 3,015 tests across the 38 executable assemblies: 3,011 passed, 0 failed, and 4 were
explicitly skipped — one opt-in native executor and three exact live-SDK deployment tests. This run
did not supply the native executor path; B-1's separately supplied native execution results remain
distinct historical evidence. Focused suites passed 74 Messaging, 106 Bridge, and 108 deployment/
documentation tests. The [B-2 live-acceptance checklist](docs/audit/b2-live-acceptance-2026-11-17.md)
defines an isolated, manually approved, resource-bounded procedure; it is not completed live evidence.
Real SP1/Gateway proofs no longer have a recurring schedule and require release-owner-approved manual
dispatch; ordinary PR/master runs retain the fast encoding gate and require those proof lanes to be
skipped.**

The table reflects the 2026-12-13 [isolated N3/N4 run](docs/sdk-conformance.md#isolated-n3-and-n4-nodes)
with `--solution`, the native executor and RISC-V host enabled. The 38 assemblies
reported **4,471 tests, 4,471 passed, 0 failed, 0 skipped**. The four .NET SDK
live tests (N3 node, N4 node, typed queries, commitment finality) used loopback
NeoSystem processes with seeded N4 RPC data. Release validation
still requires operator endpoints and a deployment fixture. The local log
`artifacts/goal-sdk-commitment-http/final-r2.log` includes a separate SDK matrix before
the solution run. Counts below exclude that preliminary run.
Refresh these counts when the suite changes.

Phase-C
real-crypto fraud-proof tests pin the
equivocation slash path's bytes-on-the-wire contract end-to-end with
real secp256k1 signatures.

| Project                              | Discovered tests | Coverage                           |
| ------------------------------------ | ----- | ------------------------------------------- |
| `Neo.L2.Abstractions.UnitTests`      | 143   | enum discriminants (ChainMode / SecurityLevel / DAMode / ProofType / MessageType / BatchStatus / AssetType / **SequencerModel / ExitModel** — closing doc.md §16.2 spec coverage), models, interface shape, **`ProofTypeExtensions.Resolve` boundary tests, `ChainIdValidator.ValidateL2` (zero-rejection / non-zero-acceptance / setting-name), record byte-content equality (DAPublishRequest / DAReceipt / ProofRequest / ProofResult / BatchExecutionRequest — overrides per AGENTS.md convention, including list-of-bytes element-wise comparison), `L2ChainConfigSerializer` 91-byte wire-format pin (layout + roundtrip + enum-extreme / wrong-length / out-of-range-byte / null rejection + chainId LE parity with the on-chain `ChainRegistry` parser), `L2ChainConfigJsonReader` (full population from create-chain JSON + 4 UInt160 hashes, named-error-message paths for unknown enum / missing field / malformed UInt160 / null inputs, validium-template shape pin, roundtrip through serializer)** |
| `Neo.L2.Batch.UnitTests`             | 185    | staged and sealed ownership, forced path parity, retry after seal failure, builder lifecycle, serializer round-trip, **proof-length bounds, unknown-ProofType rejection, all-valid-ProofType round-trip, trailing-byte rejection, and bounded forced-transaction execution payload validation** |
| `Neo.L2.State.UnitTests`             | 186   | Withdrawal source and nonce isolation, concurrent proof indices, amount allocation bounds, unique canonical message leaves, message and Merkle snapshot isolation, 1 MiB codec boundary, ordered roots, proof byte parity, odd-edge checks, allocation limits, hashers, **canonical proof wire format (round-trip, layout, truncation, oversized depth, 7-leaf all-positions), `MessageHasher.HashMessage` + `HashWithdrawal` canonical-buffer layout pinned, HashMessage field-order sensitivity, HashWithdrawal at-max 64-byte amount accepted, on-chain Merkle verifier parity (4-leaf / 5-leaf odd-card / 7-leaf all-positions / tampered-sibling rejection / state-tree pin), `KeyedStateMerkleTree.ComputeRoot` ↔ `MerkleTree.ComputeRoot(HashEntry leaves)` cross-pin across 10 cardinalities incl. odd cases + `HashLeaf` ↔ `KeyedStateStore.HashEntry` byte-identity (NeoClassicParity suite), **wire-format fuzz suite** (`UT_WireFormat_Fuzz`, 19 ZKsync-style tests): random byte sequences through `MerkleProofSerializer.Decode` + `DepositPayload.Decode` (must reject with typed exception, never crash); differential round-trip across fuzzed tree shapes (1..16 leaves) + fuzzed (l1Asset, l2Recipient, amount) tuples; suffix-truncation rejection** |
| `Neo.L2.Messaging.UnitTests`         | 156    | atomic router proof batches and rollback, immutable router proof imports, atomic outbound staging, concurrent root snapshots, proof identity, inbox and scanner snapshot isolation, canonical message input snapshots and size limits, bounded inbound RPC concurrency, strict storage responses, partial retry and cancellation, inbox deterministic selection across sources, bounded small-drain allocations, replay protection, **reserve/confirm/release, idempotent confirmation and consumed-nonce registration rejection**, outbox split, **L2Outbox metric emission across destinations, persistence reopen pins, MessageBuilder rejects self-routed messages (incl. zero-to-zero), shared canonical decoding with unknown-type and raw-payload rejection, canonical-only RPC failure with no legacy fallback, and source/target/type/nonce queue-key binding** |
| `Neo.L2.ExternalBridge.UnitTests`    | 17    | exact canonical payout field preservation, duplicate/conflicting mapped-asset queue identity, prepared-transaction retry reload, and bounded poison transition |
| `Neo.L2.Bridge.UnitTests`            | 153    | concurrent withdrawal staging and sealing, bounded deposit selection, concurrent prefix changes, ordered queue model, mapping and deposit queue snapshot isolation, canonical deposit validation, all-or-nothing instruction preparation, sealed withdrawal snapshots, deposit quota and restart, replay after hash eviction, withdrawal staging, **metric emission on all paths, retryability after transient validation failure, registry orphan cleanup, `DepositPayload` byte-layout pinned at documented offsets, at-max 64-byte amount boundary, **property-based invariant suite** (`UT_BridgeInvariants_PropertyBased`, 17 ZKsync-style tests): seeded random walks (200 ops × 4-8 seeds) asserting AssetRegistry bidirectional consistency, WithdrawalProcessor nonce-uniqueness across SealBatch promotion, DepositProcessor accepted-sum ↔ DepositsProcessed counter equality** |
| `Neo.L2.Proving.UnitTests`           | 95    | Stage 0/1/2 prove+verify, registry dispatch, **`OptimisticProver` prove→`OptimisticVerifier` round-trip + zero-bond/wrong-kind fail-closed**, optimistic sequencer account/signature binding, proof-payload boundary tests, AttestationVerifier dedup-before-verify, MultisigProofPayload byte-layout pins, ProofSystem discriminants |
| `Neo.L2.Executor.UnitTests`          | 219   | callback and nonce isolation, incremental root parity, declared withdrawal payouts and cross-transaction replay, source-bound executor-declared outbox effects, independent finalized proof roots, inbox rollback, pinned message bytes, binding checks, empty/single/many, ordering, determinism, read-only RocksDB root and proof parity, conditional write conflicts, overlay snapshot parity and compensation, canonical output binding, **KeyedStateStore + oracle, persistence reopen pins, transaction-overlay rollback/conflict checks, canonical effects V1 ordering/full-field/event-state pins, 105-byte receipt encoding, complete SP1 witness/output binding, durable-artifact restart recovery, post-state idempotency, and an injected cross-instance complete-state CAS race** |
| `Neo.L2.ForcedInclusion.UnitTests`   | 101    | bounded prefix reads, live head checks, rollback recovery, delayed consumption responses, nonce ordering, replay, overdue detection, encoded transaction hash validation, L1-confirmed consumption, **persistence reopen pins, and pre-allocation forced-transaction length rejection** |
| `Neo.L2.Sequencer.UnitTests`         | 49    | register/exit/finalize lifecycle, **metric emission for all three lifecycle ops + committee-size gauge, `SetMaxCommitteeSize` shrink-below-count rejection, persistence reopen pins (incl. exit-window survives restart), and canonical native committee transaction construction with order-independence / duplicate / count / infinity rejection** |
| `Neo.L2.Censorship.UnitTests`        | 22    | bounded overdue detection, explicit finalized-evidence attribution, fail-closed unknown identity, **metric emission per detection batch** |
| `Neo.L2.Challenge.UnitTests`         | 124   | fraud-proof payload, orchestrator, BisectionGame, **`InspectWithBisectionAsync` (no-fraud agreement, log-N narrowing, arg validation, empty/mismatched/single-element checkpoint shape rejection, **v2 witness auto-emission** + bounded fallback to v1 when disputed tx is oversized / index out of range)**, metric emission, **`GovernanceFraudVerifier` parity coverage (real-discrepancy → accept; same-root → reject NoDiscrepancy; bad-length → reject BadLength; bad-version → reject BadVersion; decision-tree order pins; layout-offsets parity vs FraudProofPayload encoder; DisputedTxIndex doesn't change structural verdict; v2 round-trip incl. truncated/oversized witness rejection; v2 acceptance through verifier; v2 OversizedWitness path), **v3 wire-format round-trip + caps + auto version dispatch (v1/v2/v3 IsX flags; storage-proof per-proof + per-payload caps; truncated key/value/sibling rejection; zero-proof v3 rejected — use v2 instead)**, **`V3StorageProofVerifier` (off-chain reference: NotV3 / NoDiscrepancy returns; happy-path 2-leaf-tree Verified; PreStateRootMismatch + ReplayedPostStateRootMismatch rejected; encode→decode round-trip preserves verifiability; `HashEntry` layout pinned in lockstep with `KeyedStateStore.HashEntry`)**, **`RestrictedExecutionFraudVerifier` parity (15 tests: happy-path 2-leaf-tree → ReasonAccepted; v1/v2 payloads → BadVersion; truncated below v2 header / past num-proofs prefix → BadLength; oversized witness → OversizedWitness; same-root → NoDiscrepancy short-circuits before per-proof verify; zero-proof / >MaxStorageProofsPerPayload → ProofCountInvalid; pre-derived root mismatch → PreStateRootMismatch; post-derived root mismatch → ReplayedPostStateRootMismatch; decision-tree order pins; layout-offset pins for PreStateRoot@1 + ReplayedPostStateRoot@65; encode→decode→encode survives on-chain accept)** **Restricted v4 adds canonical round-trip, correct/no-fraud vs incorrect/fraud execution, committed pre/post witness binding, committed-root substitution, chain/batch/tx/bisection/replay/semantic/claim/witness/path tamper, unsupported opcode/multi-tx, and legacy/trailing-byte fail-closed coverage.** |
| `Neo.L2.Audit.UnitTests`             | 62    | continuity + proof-validity + `NoZeroProofCheck` + DA/range checks; public-input hashes require a real payload resolver and reject zero-fill fallback or tampered L1/block-context inputs |
| `Neo.Plugins.L2Rpc.UnitTests`        | 152    | atomic output replay and rollback races, typed withdrawal identity checks, immutable proof imports, verified proof snapshots and rollback, concurrent writers, all 10 RPC methods plus the state-root overload through a real `NeoSystem` + official Kestrel `RpcServerPlugin`, exact JSON-RPC id/version echo, decimal-string u64s, bridged/proof chain binding, fail-closed unwired/disposed lifecycle, foreign-chain rejection, **per-method metric emission (calls/latency/failures), too-few-params clear-error, oversized-chainId rejection, monotonic `_latestStateRoot` on out-of-order Finalize, persistence reopen pins, `getsecuritylabel` defaults + override propagation pins, IL2RpcStore default-interface defaults (External / false / DbftCommittee / Permissionless) + e2e through getsecuritylabel for third-party minimal-impl stores** |
| `Neo.Plugins.L2DA.UnitTests`         | 129   | InMemory + NeoFsLike DA writers + **MetricsEmittingDAWriter (success / throw / accumulate / passthrough), `ResolveDAMode` accepts 0..3 / rejects unknown, all DAWriter null-arg paths, `L2DAPlugin` default-writer / `WithWriter` injection / Name+Description non-empty / `WithMetrics` propagates to active writer (mid-flight sink swap), `CommitteeAttestedDAWriter` round-trip + tampered-sig + null-arg + buggy-callback contracts, `BuildDefaultWriter` (External/NeoFS/L1/DAC × dataDir-set/null/empty/whitespace boundary), `PersistentDAWriter` (RocksDB-backed: round-trip + configured-mode-flow + cross-instance reopen pin + unknown-commitment / null-store / null-request / null-receipt / null-commitment guards + defensive-copy + dispose-owning-vs-borrowed semantics + default-mode = External), `JsonRpcL1DAWriter` (mode=L1, ctor null-guards / empty-rpc-method, PublishAsync delegates with contract+request, Commitment=Hash256(payload) cross-tier convention, pointer=32B tx hash, null-tx-hash defense, IsAvailableAsync zero-commitment short-circuit / HALT-true / HALT-false / FAULT-state-false, dispose semantics)** |
| `Neo.Plugins.L2Gateway.UnitTests`    | 122   | flat + binary-tree aggregator, edge cases, durable Merkle/Multisig/SP1 factories, ConfigureGlobalRootPublicationFromChainDirectory, Sp1GatewayProofProver.OpenFromChainDirectory, **metric emission with rounds=log2(N) + per-batch accumulation, `PassThroughRoundProver` round-prover-level pinning (BackendId=0xFE constant, right-null odd-leaf rule, Hash256 message-root composition, [4B leftLen][bytes][4B rightLen][bytes] proof byte layout, both-empty-proof envelope, asymmetry, null-left rejection)** |
| `Neo.Plugins.L2Metrics.UnitTests`    | 32    | composition root: bound port, idempotent Start, real HTTP scrape, readiness predicate gating, default settings, **`ResolveBindAddress` boundary tests, concurrent-Start race-safety, `ValidatePort` boundary tests, plugin Name + Description non-empty** |
| `Neo.Plugins.L2Batch.UnitTests`      | 150    | interrupted append and checkpoint retry, reused block buffers, sorted and custom reservation lookups, cross-page FIFO checks, empty forced queue skips witness scans, `BatchSealer` immutable execution payload, real L1/block context, pending/persist/ack hand-off, sink retry, durable checkpoint restore, crash continuity, **router-call persist-failure release/retry and restart source reconciliation from durable batches**, duplicate/gap fail-closed behavior, immutable sink/input wiring, chain-domain validation, metrics re-wiring, forced nonce filtering without early consumption, null-source-result rejection, triggers and plugin lifecycle |
| `Neo.Plugins.L2Bridge.UnitTests`     | 17    | `L2BridgePlugin` initial binding, reload state, source conflicts, asset registration, default behavior, **WithMetrics propagates to existing Deposit + Withdrawal processors (symmetric pins — without both, a refactor that drops one of the `?.WithMetrics()` calls would silently lose half the `l2.bridge.*` metric stream)** |
| `Neo.Plugins.L2Prover.UnitTests`     | 21    | `L2ProverPlugin` lifecycle, ProofType resolution, **CreateFromChainDirectory / MultisigWired / ZkWired / OptimisticWired**, Wire dispatch Multisig/Zk/Optimistic/None |
| `Neo.Plugins.L2Settlement.UnitTests` | 370    | host deposit selection retry, single-pass offline inbox restore, revision-aware checkpoint probes, restart recovery of missing tail indexes, forced queue acknowledgment, restart and rollback, canonical artifact bytes reach prover, ZK fail-closed policy, DA/result/public-input cross-checks, pre-execution predecessor/block/state continuity rejection, strict contiguous durable reconciliation, bounded retry/poison/restart/operator recovery, no-loss and no-bypass checks, validated continuous checkpoint recovery, process-crash recovery across proof/broadcast/observation/finality/consume windows, transaction-aware duplicate suppression, restored success/failure/concurrency/throwing-metrics coverage, explicit legacy control, and production durable-store/configuration/constructor/forced-pair/ownership/disposal coverage |
| `Neo.L2.Settlement.Rpc.UnitTests`    | 245   | JSON-RPC envelope, stack parsing, signer, batch lifecycle, duplicate-broadcast confirmation recovery, transaction-status reconciliation, and finalized-root-bound forced-inclusion consumption with idempotent L1 read-back |
| `Neo.L2.Telemetry.UnitTests`         | 124   | counter/histogram/gauge accumulation, tag canonicalization, Prometheus exporter (counter/gauge/summary, labels, name sanitization, frozen-snapshot), request handler routing, TCP server round-trip + multi-request, catalog completeness vs MetricNames + Prometheus integration, **`/healthz` + `/readyz` (with predicate)** |
| `Neo.L2.Persistence.UnitTests`       | 149    | **`InMemoryKeyValueStore` + `RocksDbKeyValueStore` parity, staged store isolation and freeze, competing snapshots, active scans during disposal, read-only checks, plus atomic artifact/proof-manifest persistence, content-hash binding, incremental reservations, key-only scans, cancellable range queries, ordered index repair after migration, rollback and database replacement, single-read archival, durable retry/poison/reset checkpoints, versioned submission state and replacement CAS, forced nonce tracking/finalization, reopen durability** |
| `Neo.L2.Executor.RiscV.UnitTests`    | 52    | callback identity and retry, atomic batch interruption, real native retry and root parity, RocksDB reopen, provisional nonce conflicts, stateful ABI constants/ownership/fee boundaries; storage read-through Put/Delete/Find and rollback; ordered full-state notifications; transaction/block context and `CheckWitness`; unsupported-syscall/OOG/collector fail-closed paths; ApplicationEngine receipt parity; real native PolkaVM RET, storage callback, and unsupported-syscall tests |
| `Neo.Hub.Deploy.UnitTests`           | 122   | specification signatures checked against the contract manifests, topology/cycle/plan validation; full 6-step production scaffold covering the consolidated NeoHub portfolio; exact SP1 bootstrap-and-lock order; immutable remote NEF/manifest matching; explicit L2, relay, and v4 replay domains; advisory v1/v2/v3 exclusion, malformed optimistic-plan rejection, and atomic exact executable-v4 registration; resumable completion checks and production smoke postconditions; signer/RPC/report failure paths; native-GAS production fee configuration/readback and critical English/Chinese documentation anchor parity. |
| `Neo.L2.IntegrationTests`            | 78    | **Canonical SharedBridge `sendMessage` through real Kestrel/NeoVM plus missing-method and VM-fault no-fallback probes; canonical-only cross-poller composition** + Phase 0 MVP + Phase 1 cross-component + Phase 2 full-stack + Phase 3 optimistic-challenge + all-phases stitch + e2e telemetry pipeline + **L2MetricsPlugin composition root (every instrumented component → one sink → HTTP scrape) + e2e RocksDB persistence (KeyedStateStore + InMemoryL2RpcStore + InMemorySequencerCommitteeProvider all rehydrate from one shared data dir on reopen) + e2e audit pipeline (all 6 checks pass on healthy chain + DA-dropped scenario specifically catches via `DAAvailabilityCheck` + broken-batch-range failure-detection metric counts) + **e2e custom-executor full-stack (Sample.CounterChainExecutor + KeyedStateStoreAdapter + ReferenceBatchExecutor + KeyedStateRootOracle + AttestationProver/Verifier all wire cleanly: 3-batch run with mixed Increment/Withdraw/Message txs → all 4 batch roots non-zero, state-root advances per batch + uniqueness pin across 4 distinct roots, multisig verifier accepts custom-executor commitments, BatchSerializer encode/decode round-trip is identity, final state has 6 expected counter entries; failed-tx batch → effects don't pollute withdrawal/message roots, gas accounting still correct, state from successful txs intact)** **Restricted-v4 integration pins `BatchSerializer → canonical payload → executable verifier` for both honest and fraudulent committed transitions.** |
| `Neo.Stack.Cli.UnitTests`            | 384   | Full command surface plus real operator-process launch plans, Neo.CLI/prover bundle validation, child exit-code propagation, shell-metacharacter isolation, SIGTERM and transaction-confirmation cancellation, forwarded-argument boundary parsing, separate batcher data, immutable genesis-root registration, genesis/rotated committee verification, committee sync dry-run, NEP-6 password/decryption/derived-public-key validation with malformed, mismatched, or unsupported wallet rejection, wallet/DBFT auto-start, storage, network, config, external signer-command request binding, explicit WIF exclusion, empty/mismatched fee-witness rejection, and the complete quick path |
| `Neo.External.Bridge.Cli.UnitTests`  | 18    | external-bridge key generation, committee-blob validation, duplicate and malformed key rejection, deploy-bundle topology, and safe private-key file handling |
| `Neo.L2.Bridge.Cli.UnitTests`        | 74    | canonical scripts, RPC chain checks, batch finality, Merkle inclusion, L1 simulation and malformed inputs |
| `Neo.L2.Devnet.UnitTests`            | 101    | execution root replay, finalized withdrawal proof publication and recovery, legacy history, pending restart, argument parsing, executor selection, metrics and DA previews |
| `Neo.L2.Explore.UnitTests`           | 22    | batch, audit, tail, and security-label command rendering against deterministic stubbed RPC responses |
| `Neo.L2.Faucet.Cli.UnitTests`        | 19    | faucet policy limits, replay/idempotency journal behavior, and durable reopen semantics |
| `Neo.L2.Gateway.Rpc.UnitTests`       | 36    | proof-bound and direct global-root publication, chain-directory publisher open, CreateSignAndSend, RPC validation, finality binding, and failure propagation |
| `Neo.L2.Sdk.UnitTests`               | 55    | offline four-language fixture conformance including the twelve exact-commitment finality scenarios, .NET RPC happy/error/server-contract paths, plus four live tests (N3 node, N4 node, typed queries, commitment finality) gated on an N3/N4 fixture |
| `NeoHub.Contracts.VmTests`           | 449   | the complete NeoHub VM contract suite, public deadline reporting without pause, canonical wire formats, authorization/replay/domain invariants, immutable owner/public chain-registration genesis roots and batch-1 trust-anchor binding, native-GAS forced inclusion, executable restricted-v4 fraud proofs, bridge escrow/payout, SharedBridge canonical L1→L2 message storage and 65474-byte payload/nonce-rollback bounds, governance, and generated-artifact parity |
| `NeoHub.Sp1Groth16Verifier.UnitTests` | 12   | positive SP1 Groth16 vector, malformed/tampered proof and public-input rejection, and fresh verifier/contract artifact equivalence |
| `Sample.CounterChainExecutor.UnitTests` | 26 | **operator-facing reference for "how to plug in custom chain logic"**: 3-opcode custom executor (IncrementCounter / EmitWithdrawal / EmitMessage) demonstrates the `ITransactionExecutor` seam. Per-sender-counter happy-path + accumulation + ulong wraparound semantics; per-sender state isolation; truncated-tx → Failed-receipt path (not crash); withdrawal happy-path produces valid `WithdrawalRequest` with deterministic txHash-derived nonce; zero-amount withdrawal rejected; message happy-path produces routable `CrossChainMessage` via canonical `MessageBuilder.Build`; self-routed (source==target) rejected; oversized message body builder-rejected at MaxMessageBytes cap; unknown-opcode + empty-tx → Failed; SPEC.md determinism pin (two fresh executors + identical inputs → identical receipts + state); mixed-opcode batch smoke test; **executor ctor null-state / null-emittingContract guards; ExecuteAsync null-batchContext guard; cooperative-cancellation pin (cancelled token → OperationCanceledException, not a wasted receipt); `KeyedStateStoreAdapter` round-trip Put/Get + missing-key returns false + adapter writes flow through to `KeyedStateStore.ComputeRoot` parity vs direct writes; adapter ctor null-store + Put null-key/null-value + TryGet null-key all reject with ArgumentNullException at the call boundary so a misconfigured DI wiring fails at composition, not later with an unattributed NRE** |

## Local RISC-V / neo-zkvm verification

Latest local re-verify (2026-11-17, pre-commit workspace on the `318b2931` lineage): the [2026-07-22 RISC-V baseline](./docs/audit/riscv-zkvm-local-verify-2026-07-22.json) remains historical; current results are recorded in [release-readiness gaps](./docs/audit/release-readiness-gaps-2026-11-16.md) and the `b1ForcedQueueClosure20261117` object in [release-readiness evidence](./docs/audit/release-readiness-evidence-2026-11-16.json). Repeat native checks with `scripts/ci/verify_riscv_zkvm_local.sh` on Linux/macOS or `scripts/ci/verify_riscv_zkvm_local.ps1` on Windows PowerShell; the Windows entry automates native builds, DLL placement, and test-environment setup, then restores the caller's environment. **Locally verified:** `Neo.L2.Executor.RiscV.UnitTests` **34/34**, including all ten RealNative tests; SP1 terminal real-CPU proof and tamper rejection **2/2**; recursive Gateway Groth16 proof and host verification **1/1**. The V2 ELF/VK pins and committed Groth16 vector were rebuilt and verified. **Still open:** exact-candidate CI workspace release, terminal, Gateway and RISC-V freshness lanes; a matching PolkaVM validity prover; and reviewed NEF/VK deployment evidence. Local WSL2 results do not replace those gates.

## Public testnet evidence (NeoHub L1)

| Field | Value |
|-------|-------|
| Status | **Current for NeoHub L1 + registerChain + TokenRegistry + ForcedInclusion + fixed SharedBridge Deposit** (2026-07-22 session21) |
| Network | Neo N3 testnet magic `894710606` |
| RPC | `https://n3seed1.ngd.network:20332` |
| Signer | `NLtL2v28d7TyMEaXcPqtekunkFRksJ7wxu` |
| L2 domain id | `20260716` (`isActive=true`, Validity + L1 DA, Zk) |
| Contracts | 24 original bundle re-verified (24/24 reuse + smoke 2026-07-22 session21); SharedBridge **fixed** redeployed as new hash |
| registerChain | tx `0xb3d02a5f…9f26` HALT; genesis root `0x59be9f14…5130` |
| TokenRegistry | GAS+NEO mappings for chain `20260716` live (`0xc1f44721…e06a`, `0xb51c8e4f…7daa`) |
| ForcedInclusion | nonce 1 enqueued (`0x73924dce…f412`, HALT); needs `WitnessScope.Global` for fee transfer |
| SharedBridge deposit | **live fixed**: bridge `0xf64548c2…1bae`; Deposit nonces 1–22 HALT with `WitnessScope.Global` (… session18 n19 `0x54f21a9f…b614`, session19 n20 `0xa8503477…8532`). Session19 reverify 24/24 reuse + 29 postdeploy + 42 smoke (2026-07-20). Session20 n21 `0x56e06c9d…291e`. Session20 reverify 24/24 reuse + 29 postdeploy + 42 smoke (2026-07-21). Session21 n22 `0x2f4a8ab2…498a`. Session21 reverify 24/24 reuse + 29 postdeploy + 42 smoke (2026-07-22). Legacy `0xf2f5114b…b241` still broken. Chain `20260716` config still points at legacy until governance retarget (**funded/governance gate**). |
| Local Multisig DA | **code-complete**: `PersistentDAWriter.OpenLocalFromChainDirectory` → `data/settlement/da` |
| Host WireProduction | **code-complete** (architecture). Shared operator surface: **`LocalHostCompositionBase`** + thin **`MultisigLocalHostComposition` / `OptimisticLocalHostComposition` / `ZkLocalHostComposition`** (mode-only `Open` + DA/Stack). WireProduction stack: batch/settlement/bridge/prover/metrics + `WireProductionFromLayout` + RPC store (`InMemoryL2RpcStore` / `data/rpc/proofs`) + metrics-wrapped DA (`MetricsEmittingDAWriter` / `MetricsEmittingProductionDAWriter`) + L1 inbox / deposit / MessageRouter / FI / settlement client surfaces. Ops diagnostics: offline passport, pipeline/healthprobe/operatorstatus JSON + metrics HTTP `/readyz` `/healthprobe` `/operatorstatus`, recovery (`RecoverPoisonedBatchAsync`), open-batch / checkpoint / deposit / outbox counters. Soft multi-batch offline path (Multisig/Optimistic local DA): **`SoftSealMultiCycle`** + shared **`SoftPassThroughExecutor`** (`FromHost` / `FromMultisig` / `FromOptimistic`, n=2..`TargetCycle`) — no N-way clones. Gateway: **`GatewayHostComposition.OpenMerkle` / `OpenMultisig` / `OpenSp1`** + durable outbox + publication health; OpenMerkle/OpenMultisig/OpenSp1 metrics HTTP `/readyz`/`/healthprobe` + stop code-complete; LocalHost Multisig/Opt/Zk Open metrics HTTP + StopMetricsHttp code-complete; offline `ScanAndProcessReadyDepositsAsync` / `ScanSharedBridgeDepositsAsync` empty-path code-complete; Multisig soft `EnqueueAsync` + Optimistic soft `PersistAsync` settlement backfill without batcher tip advance code-complete; offline `GetLatestCheckpointAsync` mock-L1 fail-closed vs durable checkpoint code-complete; soft Enqueue/Persist backfill pins batcher/checkpoint **misaligned** pipeline + LocalHost health rollup + healthprobe + durable operatorstatus/healthprobe/prometheus writers while unhealthy code-complete (pre-backfill aligned pin); E2E Multisig soft EnqueueAsync + Optimistic soft PersistAsync backfill+misalignment ops code-complete via shared SoftOfflineSettlementBackfill (unit Multisig Enqueue + Optimistic Persist thin Open shells; no mode clones); offline batcher restore uses ISealedBatchSink.GetLatestDurableCheckpointAsync in WithSealedBatchSink — Multisig/Optimistic SoftOffline reopen re-aligns batcher tip from durable checkpoint code-complete (L1 settle un-poison remains funded); Multisig/Opt/Zk CaptureMetricsSnapshot code-complete; Multisig/Opt/Zk Open ReadyzOk idle Reconcile/SubmitNext settle helpers code-complete; Multisig/Opt/Zk `SnapshotBridgeAssets` after RegisterBridgeAsset code-complete. Gateway OpenMultisig wrong-backend fail-closed code-complete. LocalHost mode Open fail-closed complete for Multisig↔Optimistic↔Zk cross-reject. Integration: `UT_E2E_HostComposition_FromDeployReport` (factory inventory + Multisig/Opt/Zk + Gateway). Unit: Multisig/Optimistic Open metrics HTTP (`StartMetricsHttp` deferred + Open-time `/readyz`/`/healthprobe`) + mode fail-closed; Zk soft offline `RecordingProductionDaWriter` publish/availability (SoftSeal multi-cycle still Multisig/Opt local-DA only). Zk offline production-DA publish/availability is **code-complete** via host-supplied `IProductionDAWriter` (shared test marker `RecordingProductionDaWriter`; SoftSeal multi-cycle remains Multisig/Opt local-DA only). Unit: Multisig/Optimistic/Zk Open metrics HTTP (`StartMetricsHttp` deferred + Open-time `/readyz`/`/healthprobe`) + mode fail-closed (Multisig/Optimistic/Zk cross-reject). **Funded / operator gates (not local-closed):** L1 settle after recover (clears settlement poison/retry; batcher tip re-align on reopen is local-complete), PublishAggregate, real production DA credentials (NeoFS/L1), Zk SoftSeal multi-cycle / prove-batch / reviewed executor binary + VK, Neo.CLI full node stack, governance retarget of chain `20260716` SharedBridge hash. |
| Evidence | [`docs/audit/testnet-deployment-20260716-live.json`](./docs/audit/testnet-deployment-20260716-live.json), [`docs/audit/testnet-deployment-20260717-reverify.json`](./docs/audit/testnet-deployment-20260717-reverify.json), [`docs/audit/testnet-deployment-20260717-full-reverify.json`](./docs/audit/testnet-deployment-20260717-full-reverify.json), [`docs/audit/testnet-deployment-20260717-sharedbridge-fix.json`](./docs/audit/testnet-deployment-20260717-sharedbridge-fix.json), [`docs/audit/testnet-deployment-20260717-session-reverify.json`](./docs/audit/testnet-deployment-20260717-session-reverify.json), [`docs/audit/testnet-deployment-20260717-session3-reverify.json`](./docs/audit/testnet-deployment-20260717-session3-reverify.json), [`docs/audit/testnet-deployment-20260717-session4-reverify.json`](./docs/audit/testnet-deployment-20260717-session4-reverify.json), [`docs/audit/testnet-deployment-20260717-session5-reverify.json`](./docs/audit/testnet-deployment-20260717-session5-reverify.json), [`docs/audit/testnet-deployment-20260718-session6-reverify.json`](./docs/audit/testnet-deployment-20260718-session6-reverify.json), [`docs/audit/testnet-deployment-20260718-session7-reverify.json`](./docs/audit/testnet-deployment-20260718-session7-reverify.json), [`docs/audit/testnet-evidence-status-2026-07-17.json`](./docs/audit/testnet-evidence-status-2026-07-17.json), [`docs/audit/testnet-evidence-status-2026-07-17-session.json`](./docs/audit/testnet-evidence-status-2026-07-17-session.json), [`docs/audit/testnet-evidence-status-2026-07-17-session2.json`](./docs/audit/testnet-evidence-status-2026-07-17-session2.json), [`docs/audit/testnet-evidence-status-2026-07-17-session3.json`](./docs/audit/testnet-evidence-status-2026-07-17-session3.json), [`docs/audit/testnet-evidence-status-2026-07-17-session4.json`](./docs/audit/testnet-evidence-status-2026-07-17-session4.json), [`docs/audit/testnet-evidence-status-2026-07-17-session5.json`](./docs/audit/testnet-evidence-status-2026-07-17-session5.json), [`docs/audit/testnet-evidence-status-2026-07-18-session6.json`](./docs/audit/testnet-evidence-status-2026-07-18-session6.json), [`docs/audit/testnet-evidence-status-2026-07-18-session7.json`](./docs/audit/testnet-evidence-status-2026-07-18-session7.json) , [`docs/audit/testnet-deployment-20260718-session8-reverify.json`](./docs/audit/testnet-deployment-20260718-session8-reverify.json), [`docs/audit/testnet-evidence-status-2026-07-18-session8.json`](./docs/audit/testnet-evidence-status-2026-07-18-session8.json), [`docs/audit/testnet-deployment-20260718-session9-reverify.json`](./docs/audit/testnet-deployment-20260718-session9-reverify.json), [`docs/audit/testnet-evidence-status-2026-07-18-session9.json`](./docs/audit/testnet-evidence-status-2026-07-18-session9.json), [`docs/audit/testnet-deployment-20260718-session10-reverify.json`](./docs/audit/testnet-deployment-20260718-session10-reverify.json), [`docs/audit/testnet-evidence-status-2026-07-18-session10.json`](./docs/audit/testnet-evidence-status-2026-07-18-session10.json), [`docs/audit/testnet-deployment-20260718-session11-reverify.json`](./docs/audit/testnet-deployment-20260718-session11-reverify.json), [`docs/audit/testnet-evidence-status-2026-07-18-session11.json`](./docs/audit/testnet-evidence-status-2026-07-18-session11.json), [`docs/audit/testnet-deployment-20260719-session12-reverify.json`](./docs/audit/testnet-deployment-20260719-session12-reverify.json), [`docs/audit/testnet-evidence-status-2026-07-19-session12.json`](./docs/audit/testnet-evidence-status-2026-07-19-session12.json), [`docs/audit/testnet-deployment-20260719-session13-reverify.json`](./docs/audit/testnet-deployment-20260719-session13-reverify.json), [`docs/audit/testnet-evidence-status-2026-07-19-session13.json`](./docs/audit/testnet-evidence-status-2026-07-19-session13.json), [`docs/audit/testnet-deployment-20260719-session14-reverify.json`](./docs/audit/testnet-deployment-20260719-session14-reverify.json), [`docs/audit/testnet-evidence-status-2026-07-19-session14.json`](./docs/audit/testnet-evidence-status-2026-07-19-session14.json), [`docs/audit/testnet-deployment-20260719-session15-reverify.json`](./docs/audit/testnet-deployment-20260719-session15-reverify.json), [`docs/audit/testnet-evidence-status-2026-07-19-session15.json`](./docs/audit/testnet-evidence-status-2026-07-19-session15.json), [`docs/audit/testnet-deployment-20260720-session16-reverify.json`](./docs/audit/testnet-deployment-20260720-session16-reverify.json), [`docs/audit/testnet-evidence-status-2026-07-20-session16.json`](./docs/audit/testnet-evidence-status-2026-07-20-session16.json), [`docs/audit/testnet-deployment-20260720-session17-reverify.json`](./docs/audit/testnet-deployment-20260720-session17-reverify.json), [`docs/audit/testnet-evidence-status-2026-07-20-session17.json`](./docs/audit/testnet-evidence-status-2026-07-20-session17.json), [`docs/audit/testnet-deployment-20260720-session18-reverify.json`](./docs/audit/testnet-deployment-20260720-session18-reverify.json), [`docs/audit/testnet-evidence-status-2026-07-20-session18.json`](./docs/audit/testnet-evidence-status-2026-07-20-session18.json), [`docs/audit/testnet-deployment-20260720-session19-reverify.json`](./docs/audit/testnet-deployment-20260720-session19-reverify.json), [`docs/audit/testnet-evidence-status-2026-07-20-session19.json`](./docs/audit/testnet-evidence-status-2026-07-20-session19.json), [`docs/audit/testnet-deployment-20260721-session20-reverify.json`](./docs/audit/testnet-deployment-20260721-session20-reverify.json), [`docs/audit/testnet-evidence-status-2026-07-21-session20.json`](./docs/audit/testnet-evidence-status-2026-07-21-session20.json), [`docs/audit/testnet-deployment-20260722-session21-reverify.json`](./docs/audit/testnet-deployment-20260722-session21-reverify.json), [`docs/audit/testnet-evidence-status-2026-07-22-session21.json`](./docs/audit/testnet-evidence-status-2026-07-22-session21.json) |

Key hashes: ChainRegistry `0x65201c54…2d23`, SettlementManager `0x11448868…bb51`, SharedBridge **fixed** `0xf64548c2…1bae` (legacy `0xf2f5114b…b241`), MessageRouter `0x3caf3c6e…fe90`, ForcedInclusion `0x962829ae…55a9`, TokenRegistry `0x96ae4655…505b`, Sp1Groth16Verifier `0x1004bb51…0c4d`. Scanner deploy heights (legacy bundle): ForcedInclusion `17729309`, SharedBridge `17729307`, MessageRouter `17729303`.

Still **not** closed (funded / operator binary gates): full L2 node process stack against a reviewed
Neo.CLI binary, 4-SDK live fixture, production DA credentials, real SP1 proof vectors, governance
retarget of chain `20260716` bridge hash to the fixed SharedBridge (or new chain registration).

**Code-complete operator path** (local layout + L1 registration encoding/broadcast/verify):

```bash
neo-stack create-chain --chain-id 20260716 --output ./my-l2 --template zk-rollup
neo-stack init-l2 --chain-id 20260716 --output ./my-l2 \
  --from-deploy-report docs/audit/testnet-deployment-20260716-live.json
# settlement config: ProofType=Zk, *DeploymentHeight from evidence blockIndex,
# data/settlement/* durable store dirs + l1.wireproduction-notes.json
neo-stack bootstrap-genesis --chain-id 20260716 --output ./my-l2
neo-stack register-chain --chain-id 20260716 --output ./my-l2 \
  --from-deploy-report docs/audit/testnet-deployment-20260716-live.json
# genesis-manifest auto-detected; --broadcast signs+confirms then isActive/genesis verify
```

## Production integrations still operator-supplied

These are explicit deployment seams rather than missing protocol algorithms:

- **Settlement and operator signer custody** — `L2SettlementPlugin.WireProduction` closes the
  production RPC composition root around `RpcTransactionSender`, `RpcSettlementClient`,
  forced-inclusion finalization, optionally an owned `RpcSharedBridgeDepositSource` when
  `SharedBridgeHash` is configured, and optionally an owned `RpcMessageRouter` +
  `RpcMessageRouterEventScanner` when `MessageRouterHash` is set or when lean SharedBridge
  messaging is opted in via non-zero `MessageRouterDeploymentHeight`.
  Hosts construct plugins via `L2SettlementPlugin.CreateFromChainDirectory(chainDir)`,
  `L2BatchPlugin.CreateFromChainDirectory(chainDir)`,
  `L2BridgePlugin.CreateFromChainDirectory(chainDir)`; L1 inbox via
  `L2SettlementPlugin.WireL1InboxFromChainDirectory(chainDir, batch)` or
  `L1InboxFromChainDirectory.Open(chainDir).WireBatch(batch)` (shared RPC for deposit +
  ForcedInclusion + MessageRouter; per-type `Create*FromChainDirectory` still available),
  `L2ProverPlugin.CreateFromChainDirectory(chainDir)` then `Wire(...)`,
  `L2MetricsPlugin.CreateFromChainDirectory(chainDir)`, for Multisig/Optimistic local DA
  `L2DAPlugin.CreateLocalFromChainDirectory(chainDir)` (public DAMode uses
  `WithProductionBackend`), L2 RPC
  `InMemoryL2RpcStore.OpenFromChainDirectory(chainDir)` then `NeoSystem.AddService(store)`
  (durable proofs under `data/rpc/proofs`), and Gateway
  `L2GatewayPlugin.CreateMerkleDurableFromChainDirectory` /
  `CreateMultisigDurableFromChainDirectory` / `CreateSp1DurableFromChainDirectory` (or generic
  `CreateDurableFromChainDirectory`) for settings → aggregator → durable outbox under
  `data/gateway/outbox`, then `Sp1GatewayProofProver.OpenFromChainDirectory(chainDir, vk)`
  (queue `prover/gateway-inbox`) + `ProofBoundRpcGlobalRootPublisher.OpenFromChainDirectory`
  + `ConfigureGlobalRootPublicationFromChainDirectory` (MessageRouter via
  `L1DeployedEndpoints.FromChainDirectory`) or explicit `ConfigureGlobalRootPublication`
  (gateway host daemon + funded L1 remain operator-supplied; settings-only
  `CreateFromChainDirectory` when the host will call `UseAggregator` /
  `AttachOutboxFromChainDirectory` separately). Multisig one-shot host:
  `MultisigLocalHostComposition.Open(chainDir, executor, signers, signer)` (local DA +
  Multisig prover + WireProductionFromLayout + `InMemoryL2RpcStore`). Optimistic one-shot host:
  `OptimisticLocalHostComposition.Open(chainDir, executor, sequencerKey, bondContract,
  bondTxHash, signer)` (+ RPC store). Zk one-shot host:
  `ZkLocalHostComposition.Open(chainDir, executorPath, executorSha256, vk, productionDaWriter,
  signer)` after bootstrap-genesis (+ RPC store; funded executor binary + VK +
  IProductionDAWriter + prove-batch). Gateway one-shot: `GatewayHostComposition.OpenMerkle` /
  `OpenSp1`. Multisig batch provers alone:
  `L2ProverPlugin.CreateMultisigWiredFromChainDirectory(chainDir, signers)`. Optimistic:
  `CreateOptimisticWiredFromChainDirectory(chainDir, sequencerKey, bondContract, bondTxHash)`.
  Zk batch provers: `CreateZkWiredFromChainDirectory(chainDir, vk)` /
  `Sp1BatchProofProver.OpenFromChainDirectory(chainDir, vk)` (queue `prover/inbox`).
  Deploy-report materialization writes settlement + batch + bridge + prover + metrics + DA +
  gateway plugin configs (ProofType/DAMode/gatewayEnabled from chain.config).
  Genesis root via `L2GenesisManifest.ReadInitialStateRootFromChainDirectory`; Multisig/Optimistic
  profile via `ProofWitnessPipelineProfile.LegacyFromChainDirectory`; Zk via
  `state = Sp1SettlementExecutionStack.OpenStateFromChainDirectory(chainDir)` then
  `CreateFromChainDirectory(chainDir, state, executorPath, executorSha256, verificationKeyId)`
  (binds genesis + `prover/inbox` + executor scratch; reviewed binary pin remains
  operator-supplied). Local signer via
  `LocalKeyTransactionSigner.FromEnvironmentVariable` / `FromWif` or
  `FromEnvironmentVariableWithGlobalScope` for nested NEP-17 (production uses HSM/KMS).
  `L2SettlementStoreLayout.Open(chainDir)` opens the canonical durable RocksDB stores under
  `data/settlement/*`; Multisig hosts may call
  `WireProductionFromLayout(chainDir, layout, batch, executor, da, prover, signer)` to bind
  stores, static committee hash, and the legacy profile (pass Sp1 stack Profile for Zk;
  `prover` from `L2ProverPlugin.Prover` after Wire or direct Attestation/Optimistic/Sp1 instance).
  Deploy heights and `L1FinalityDepth` come from plugin config (materialized by
  `--from-deploy-report` when evidence has `blockIndex`) with optional per-scanner
  WireProduction overrides.
  L1 inbox: `WireProduction` defaults `l1FinalizedHeight` from the production RPC +
  `L1FinalityDepth` when omitted; `sequencerCommitteeHash` is required via
  `SequencerCommitteeConfig.CreateStaticHashProviderFromChainDirectory` (when
  `chain.config.json` `validators` is non-empty) or
  `SequencerCommitteeHasher.CreateSyncProvider` over `RpcSequencerCommitteeProvider`
  (registry hash in `l1.deployed.json` / wireproduction notes). Local/dev hosts can also
  bootstrap `InMemorySequencerCommitteeProvider` via
  `CreateInMemoryProviderFromChainDirectory`. Seal-time deposit `ScanAsync` via
  `L1MessageDrain.FromDeposits`.
  `neo-stack --signer-command` provides a provider-neutral, deadline-bounded executable
  boundary with pinned account/script, canonical sign data, and fee-witness-shape validation.
  Operators still select and own the reviewed wallet, HSM, or KMS adapter; no private key is
  stored in plugin configuration.
- **Real NeoFS client** — `NeoFsLikeDAWriter` remains a development semantic simulator and
  cannot satisfy a production NeoFS profile. Production injects `NeoFsRestDAWriter` +
  `NeoFsRestDAReader` through `L2DAPlugin.WithProductionBackend` (or an equivalent
  reviewed SDK adapter) with real REST credentials, container/object locators, and
  independent retrieval validation. Provider-specific remote rehearsal evidence is still
  operator-supplied.
- **L1 and DAC credentials** — `JsonRpcL1DAWriter` and
  `CommitteeAttestedDAWriter` implement the protocols, while transaction keys and
  committee signer callbacks remain deployment secrets supplied through DI.
- **Recursive-ZK Gateway operations** — the SP1 6.2.1 guest/daemon and strict queue protocol
  ship in-repo. Ordinary PR/`master` CI runs the fast compatibility aggregate
  (`SP1 compatibility and manual release proof gate`) and requires the expensive real-proof
  matrix to stay **skipped**. Release owners manually dispatch the three
  `sp1-release-gates` lanes (workspace release, terminal batch proof, recursive Gateway
  proof); the aggregate gate then requires every lane to succeed without mock/dummy
  fallback. Operators still supply canonical compressed batch-proof sidecars, proving
  hardware, and retain exact-build deployment/audit evidence; `test-only-vk` builds cannot
  prove.
- **Neo.CLI/DBFTPlugin release bundle** — consensus selection is wired in the r3e Neo core,
  but this repository does not publish Neo.CLI or DBFTPlugin binaries. Operators must provide
  a reviewed deployment built against the pinned r3e core; `neo-stack` fails closed if its
  required assembly/config layout or protocol validator configuration is inconsistent.

## How to run

```bash
# Type-check + run all unit + integration tests
dotnet test Neo.L2.sln /p:NuGetAudit=false

# Build smart contracts (type-check only without nccs)
dotnet build contracts/NeoHub.ChainRegistry /p:NuGetAudit=false /p:DisableNccs=true

# Run the in-process devnet demo with real state-root continuity
dotnet run --project tools/Neo.L2.Devnet -- 5

# Same demo plus live HTTP /metrics scrape on port 9090
dotnet run --project tools/Neo.L2.Devnet -- 5 --metrics-port 9090

# Persist devnet state to disk via RocksDB (state survives restart)
dotnet run --project tools/Neo.L2.Devnet -- 5 --data-dir /tmp/neo-l2-devnet

# Generate a NeoHub deploy bundle
dotnet run --project tools/Neo.Hub.Deploy -- scaffold --output deploy-plan.json
dotnet run --project tools/Neo.Hub.Deploy -- plan --plan deploy-plan.json --output bundle.json

# Build the SP1 prover (real Stage-2 ZK validity prover daemon)
CPATH=~/.local/include cargo build --release -p neo-zkvm-host

# Run the prover daemon (consumes *.batch.bin from --watch dir,
# emits matching *.proof.bin + *.proof.vk)
target/release/prove-batch daemon \
    --watch /var/lib/neo-l2/batches \
    --archive /var/lib/neo-l2/proven \
    --poll-secs 5

# Use the launcher CLI
dotnet run --project tools/Neo.Stack.Cli -- help
```
