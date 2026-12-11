# Deep Audit, Optimization & Iteration Report (2026-12-11)

This report summarizes the repository-wide security, protocol, architecture, reliability, SDK parity, watcher, and CI hardening pass across **Neo N4 (`neo4`)**.

## Hard Pin-Safety Constraint

Per the SP1 guest & VK pin contract (`bridge/neo-zkvm-guest/vk_manifest.rs`, `bridge/neo-zkvm-gateway-guest/vk_manifest.rs`), the following pin-coupled crates were kept **strictly untouched**:

- `bridge/neo-execution-core/`
- `bridge/neo-zkvm-guest/`
- `bridge/neo-zkvm-gateway-guest/`
- `external/neo-vm-rs/`

The coordinated refresh procedure for future updates inside those crates is specified in [`sp1-vk-v2-upgrade-spec-2026-12-11.md`](./sp1-vk-v2-upgrade-spec-2026-12-11.md).

---

## 1. L1 NeoHub Smart Contracts & Attestation Parity

- **`contracts/NeoHub.GovernanceController`**: Tightened `Update` authorization and governance state-machine invariants across council proposals and timelocks; split into modular partials and regenerated compiled artifacts.
- **`contracts/NeoHub.RollupHub`**: Hardened settlement continuity, forced-inclusion fee handling, and immutable state/bridge bindings.
- **`contracts/NeoHub.SharedBridge`**: Reinforced asset conservation, canonical message validation, and finality/escrow checks.
- **`contracts/NeoHub.ZkVerifier` & `contracts/NeoHub.Sp1Groth16Verifier`**: Strengthened verification-key registration, lock state enforcement, and non-zero verifier/domain bindings.
- **`contracts/NeoHub.MultisigVerifier` + `src/Neo.L2.Proving/Attestation/{AttestationProver,AttestationVerifier}.cs`**: Aligned attestation signing domain binding between off-chain C# prover/verifier and on-chain NeoVM contract verification; regenerated all 6 `TestingArtifacts` bundles with pinned `nccs` and refreshed `scripts/formal/` source anchors.

---

## 2. Off-Chain C# Runtime, Persistence, Settlement, Gateway & CLI

- **Batcher & L1 Inbox Atomicity**:
  - `src/Neo.L2.Messaging/L1MessageDrain.cs`, `src/Neo.Plugins.L2Batch/{BatchSealer,L2BatchPlugin}.cs`: Atomic candidate batch construction with reverse-order L1 drain rollback, `System.Threading.Lock _gate`, and out-of-lock `OnBatchSealed` dispatch.
- **Persistence & Indexed Range Queries**:
  - `src/Neo.L2.Abstractions/IL2KeyValueStore.cs`, `src/Neo.L2.Executor/State/{InMemoryKeyValueStore,ExecutionStateTransaction}.cs`, `src/Neo.L2.Persistence/RocksDbKeyValueStore.cs`: Added `EnumerateRange(startInclusive, endExclusive)`.
  - `src/Neo.L2.Persistence/KeyValueProofWitnessStore.cs`: Added big-endian `"PWI2"` ordered index with lazy `"PWIM"` backfill alongside canonical `"PWIT"`, eliminating O(N) full-store prefix scans for `EnumerateCommittedAsync`, `EnumerateCommittedFromAsync`, and `BeginRollbackAsync`.
  - `src/Neo.L2.Batch/StateWitnessV1.cs`: Capped `MaxKeyBytes = 1_024` and enforced 1:1 bijection between `0xFF || ContractBindingKeySuffix` state entries and `Contracts`.
- **Gateway, Settlement Pipeline & Scanners**:
  - `src/Neo.Plugins.L2Gateway/L2GatewayPlugin.cs`: Bound `ConfigureGlobalRootPublicationFromChainDirectory` to `endpoints.RollupHub` instead of `MessageRouter`.
  - `src/Neo.Plugins.L2Gateway/GatewayOutbox.cs`: Maintained O(1) cached `_activeItemCount` across enqueue/recovery/publication/confirmation/status transitions and refreshed `scripts/formal/verify_outbox{,_crashatomic,_recovery}.py` anchors.
  - `src/Neo.Plugins.L2Rpc/InMemoryL2RpcStore.cs` & `src/Neo.L2.Abstractions/IFinalizedBatchSink.cs`: Added durable persistence for batches, statuses, deposits, and asset mappings with startup rehydration, plus `IFinalizedBatchSink` finalization notification.
  - `src/Neo.Plugins.L2Settlement/CanonicalSettlementPipeline*.cs`: Refactored into 4 partial files (`CanonicalSettlementPipeline.cs`, `.Reconciliation.cs`, `.Rollback.cs`, `.Validation.cs`), introduced output-aware `CanAdvanceReconciledWatermark` (allowing message-free batches to advance without registered message sinks while retaining replay guarantees for message-bearing batches), and moved rollback/pending/recovery scans to `EnumerateCommittedFromAsync`.
  - `src/Neo.L2.Settlement.Rpc/L1BlockEventScannerCore.cs`: Extracted shared checkpointed L1 block scanning/chunking logic across all 4 scanners (`RpcForcedInclusionEventScanner`, `RpcSharedBridgeDepositScanner`, `RpcMessageRouterEventScanner`, `RpcL1PayoutQueueScanner`).
- **Telemetry, Execution & Deployment CLI**:
  - `CircuitBreaker`, `RpcSettlementClient`, `MetricsHttpServer`, `FailoverDAWriter`, `Sp1StateWitnessSource`, `Sp1StatefulBatchExecutor`, `RiscVHost`: Added `CancelProbe()`, `getapplicationlog` VM verification on settled txs, `GET`/`HEAD` & span header scanning, `CaptureRootAndEntries`, resource disposal, and hardened limits.
  - `src/Neo.L2.Abstractions/Models/NeoHubDeployReport.cs`: Added `ResolveHeight` fallback to `"RollupHub"` / `"SharedBridge"`.
  - `tools/Neo.Hub.Deploy/{LiveDeployCommand*.cs,VerifyCommand.cs}`: Split `LiveDeployCommand` into partials (`.PostDeploy.cs`, `.RpcAndEncoding.cs`), added Gateway VK registration & `lockGatewayProofSystemConfiguration`, `GovernanceController.RegisterGovernanceTarget` (`RollupHub`, `SharedBridge`) & `SetEmergencyCouncil` wiring, safe-integer deploy validation, and `--live` + `--report` verification checks.

---

## 3. Multi-Language SDK Parity & L2 RPC Security Profile

- **Server (`src/Neo.Plugins.L2Rpc/{IL2RpcStore,InMemoryL2RpcStore,L2RpcMethods}.cs`)**: Added `ExecutionProfile` (loaded from `chain.config.json` `"vm"`), emitted as `"executionProfile"` on `getsecuritylabel` when configured.
- **C#, TypeScript, Rust & Python SDKs (`src/Neo.L2.Sdk`, `sdk/{typescript,rust,python}`)**:
  - Unified enum parity across all 4 SDKs (`DAMode.Local = 255`, `SequencerModel.Decentralized = 2`), exposed `executionProfile`, hardened `GetDepositStatusAsync` / `get_state_root_at` nullable handling, added serialized request-ID generation (`itertools.count` + lock in Python), closed HTTP error responses cleanly, and enforced 16 MiB bounded response limits across HTTP clients.

---

## 4. External Bridge Watchers (`watchers/neo-bridge-watcher-{eth,sol,tron}`)

- **`FileJournal` (`src/live/file_journal.rs`)**: Truncates partial trailing `<12B` crash records on `open`, performs `write_all` + `sync_all` before updating in-memory `submitted`, and syncs the parent directory after cursor rename / log creation.
- **`WatcherCore` (`src/core.rs`)**: Retains `in_flight: Option<LockedEvent>` across `tick()` failures so transient submission errors never drop queued events from multi-event RPC pages.
- **`HealthState` / `HealthServer` (`src/live/health{,/health_server}.rs`)**: Enforces UTF-8 character-boundary error truncation, 5s TCP read/write timeouts, empty-read guards, and query-string stripping on HTTP paths.
- **RPC Clients & Config (`json_rpc_types.rs`, `eth_rpc.rs`, `eth_rpc_event_source.rs`, `neo_rpc_submitter.rs`, `config.rs`, `neo-bridge-watcher-eth.rs`)**: Added bounded 16 MiB JSON-RPC response reading with HTTP status validation, strict ABI zero-padding and overflow checks, and `Config::validate()` for RPC URL schemes and polling bounds.
- **Solana Signer & Kubernetes Manifest (`neo-bridge-watcher-sol/src/lib.rs`, `deploy/k8s.yaml`)**: Zeroized temporary `[u8; 32]` key material on the stack and hardened pod/container `securityContext` (`runAsNonRoot`, `readOnlyRootFilesystem`, `allowPrivilegeEscalation: false`, `capabilities.drop: ["ALL"]`, `RuntimeDefault` seccomp).

---

## 5. CI Workflows & Operational Scripts

- **`.github/workflows/{integration-tests,formal-model}.yml`**: Fixed missing `--results-directory` / `--logger` paths for TRX artifact upload and integration test counting; upgraded `upload-artifact` to `v7`.
- **`scripts/ci/{tests/test_ci_gates.py,run_sdk_conformance.py}`**: Aligned `test_ci_gates.py` with the manual `workflow_dispatch` contract of `sp1-release-gates` in `.github/workflows/build.yml`; resolved `vitest.cmd` on Windows in `run_sdk_conformance.py`.
- **`scripts/{deploy-official-elastic-chains,test-official-elastic-chains}.sh`**: Enabled `set -euo pipefail`, added `jq`/`dotnet` guards, replaced zero-unsafe `((x++))` increments with arithmetic expansion, replaced PCRE `grep -oP` with `jq`, and fixed quoting.

---

## Verification Scope

All first-party test suites, formal verification models, cross-language encoding/conformance suites, TypeScript/Python/Rust SDK tests, and bridge watcher unit/integration/clippy checks were executed cleanly after completion of the codebase changes, alongside `git status` confirmation that all SP1 pin-coupled files remained untouched.

---

## Round 2 Deep Audit, Hardening & Refactoring Pass

A subsequent Round 2 security and soundness pass hardened protocol state transitions, cross-chain accounting, RPC transports, operator CLIs, and the Solana bridge router while preserving canonical wire compatibility and leaving all SP1 pinned crates untouched:

### 1. Protocol, State, Challenge & Bridge Soundness
- **`Neo.L2.Challenge` & `Neo.L2.State`**: Fixed `RestrictedFraudProofV4.ComputeExpectedPostRoot` trailing odd-leaf duplication using lockstep `FoldPreAndExpectedPost`; enforced initial/final checkpoint continuity bounds in `ChallengeOrchestrator.InspectWithBisectionAsync`; added zero-remaining-index and cap checks in `V3StorageProofVerifier` and `FraudProofPayload`/`StorageProof`; guarded negative leaf indices in `MerkleTree.Verify`; rejected duplicate keys and non-canonical depths in `KeyedStateMerkleTree`; pre-validated `WithdrawalTree` hashes before mutating state.
- **`Neo.L2.Bridge` & `Neo.L2.ExternalBridge`**: Scoped `AssetRegistry` L2 lookup keys by `(L2Asset, L2ChainId)` and rejected zero-address/chain registrations; hardened `WithdrawalProcessor.Stage` and `DepositProcessor.Process` (`L1Recipient != 0`, `L2Recipient != 0`, positive scaled amounts, exact `mapping.L1Asset` equality) with volatile metrics access and `SortedDictionary` ordered deposit queues + bounded consumed caches; excluded `Poisoned` payouts from `PersistentL2PayoutOutbox.LoadPending()`, added UTF-8 boundary error truncation and recovery (`ResetExpiredPrepared`, `Unpoison`), and fixed disposal/cleanup races in `L2PayoutRelay` / `L2PayoutRelayRuntime`.
- **`Neo.L2.Sequencer`, `Neo.L2.ForcedInclusion` & `Neo.L2.Audit`**: Added atomic disposal, cache invalidation of `maxSize`, status range validation, and persist-before-memory guarantees in sequencer and forced-inclusion providers; verified field-level commitment equality against resolved `PublicInputs` in `PublicInputHashConsistencyCheck`.

### 2. RPC, Proving, DA, Executor & Gateway Hardening
- **`Neo.L2.Settlement.Rpc`**: Rejected URI `UserInfo` credentials, disabled HTTP auto-redirects, bounded JSON-RPC HTTP response bodies to 16 MiB (`ResponseHeadersRead`), strictly validated finite integer JSON-RPC `id` fields, normalized `RpcContractReader` stack-item errors, and hardened scanner disposal and non-zero `RollupHub` checks.
- **`Neo.L2.Executor`, `Neo.Plugins.L2DA`, `Neo.L2.Proving`, `Neo.Plugins.L2Rpc` & `Neo.L2.Gateway.Rpc`**: Made `ExecutionStateTransaction.Commit` use `IAtomicL2KeyValueStore.CompareExchangeBatch` atomically, added `Sp1StateWitnessSource.CaptureCurrentRoot()` fast-path and `Sp1StatefulBatchExecutor` disposal checks, replaced brittle string `"true"` checks in `JsonRpcL1DAWriter.IsAvailableAsync` with `RpcContractReader.ParseBoolean`, rejected `ECPoint.IsInfinity` and malformed private keys in proving types, added hex parsing normalization and atomic disposal in `L2RpcMethods`/`InMemoryL2RpcStore`, and closed constructor failure leaks in `ProofBoundRpcGlobalRootPublisher` and `GatewayHostComposition`.

### 3. Operator CLIs (`tools/`)
- **`Neo.Stack.Cli`**: Implemented ZIP-Slip, POSIX symlink, entry-count, and uncompressed-size-bounded extraction (`ExtractArchiveSafely`) in `RocksdbRestoreCommand`; moved backup staging inside `backupDir` with `0700` permissions and atomic `manifest.json` writes in `RocksdbBackupCommand`; bounded external signer stdout/stderr to 64 KiB and hardened process termination.
- **`Neo.L2.Faucet.Cli`, `Neo.L2.Bridge.Cli`, `Neo.External.Bridge.Cli`, `Neo.L2.Explore` & `Neo.L2.Devnet`**: Blocked clock-regression cooldown underflow and first-drip lifetime-cap bypasses, added safe integer parsing in faucet CLI, bounded `MerkleProofDecoder` `leafIndex`/`siblingCount`, atomically created `0600` private key files with `CryptographicOperations.ZeroMemory` in `GenKeyCommand`, replaced linear chain-head walking with binary search in `TailCommand_DiscoverHead`, and enforced `Enum.IsDefined` in `DevnetLabelOverrides`.

### 4. Solana External Bridge Router & Deferred Solidity Findings
- **`external/foreign-contracts/sol/programs/neo-external-bridge-router/src/lib.rs`**: Validated `NATIVE_ASSET_SENTINEL` (`[0xee; 20]`), enforced `MAX_PAYLOAD_LEN` (`4096`), guarded timestamps and zero pubkeys/recipients, populated `ConsumedNonce.created_at_slot`, replaced variable-width integer parsing with overflow-safe `parse_amount_u64_le`, transferred SOL via SystemProgram CPI signed by the `vault` PDA while preserving rent-exemption, and tightened ed25519 sigverify header/offset checks (`cargo +nightly-2026-08-28 test --locked`: 26 passed, 0 failed).
- **Deferred (Foundry unavailable locally — no `forge`/`solc` installed)**: `external/foreign-contracts/eth/src/NeoExternalBridgeRouter.sol` was not modified in this pass; the following findings are queued for Foundry verification once `forge`/`solc` are provisioned:
  - `[C-3]` Explicit two-step governance/committee delay or timelock protection for emergency router committee rotation.
  - `[H-7]` Strict native-asset sentinel vs ERC-20 `asset` parameter invariants and bounded external-call gas/return checks during withdrawal finalization.
  - `[M-13]` Canonical deadline timestamp monotonicity and event/error normalization in `NeoExternalBridgeRouter.sol`.
