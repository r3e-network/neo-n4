# Release Notes — Neo N4 v1.1.0

**Release Date**: 2026-12-12  
**Status**: ✅ **STABLE RELEASE**

---

## Overview

`v1.1.0` completes the comprehensive multi-round security, protocol, performance, CLI/SDK UX, and documentation audit across **Neo N4 (Neo Elastic Network)**, unifying versioning (`1.1.0`) across .NET runtime libraries, plugins, CLIs, and all four language SDKs (C#, TypeScript, Python, Rust).

This release preserves full wire compatibility (`BatchSerializer`, `MessageHasher`, `MerkleProofSerializer`, `L2ChainConfigSerializer`, `NEO4*` magics), leaves pinned SP1 prover guest crates (`neo-execution-core`, `neo-zkvm-guest`, `neo-zkvm-gateway-guest`, `external/neo-vm-rs`) and anchored Solidity contracts (`external/foreign-contracts/eth/*.sol`) untouched, and synchronizes Lean 4-Pillar NeoHub documentation.

---

## Highlights

### 1. Protocol, L1 Contracts & L2 Core Hardening
- **`NeoHub.RollupHub`**: Fixed `VerifyEmergencyWithdrawalLeafWithProof` fallback to `GetLatestFinalizedBatchNumber` when `!IsGatewayEnabled(chainId)`; enforced strictly positive monotonic `batchEpoch` (`PrefixLatestGlobalEpoch = 0x0E` + `[Safe] GetLatestGlobalEpoch()`) in `PublishGatewayGlobalRoot`.
- **`NeoHub.SharedBridge`**: Added `AssertTargetChainActive(targetChainId)` validation on `Deposit` and `SendMessage`.
- **Lean NeoHub Deployment & Settlement Wiring**: Registered `MultisigVerifier` on `GovernanceController` before locking `ZkVerifier` in `Neo.Hub.Deploy`; allowed pipelined `L2BatchPlugin.DrainUnreservedForcedTransactions` while failing closed on non-head FIFO gaps; fixed `InMemoryL2RpcStore.OpenFromChainDirectory` exit-model validation for `Delayed + permissionlessExit`; defaulted `RpcSequencerCommitteeProvider` to `GovernanceController` ABI; wired RocksDB `MessageRouterFinalizedProofs` + `IFinalizedBatchSink` across production and local host compositions.
- **V1 ZK Native Parity**: Audited `CanonicalNativeExecutionAdapter` against pinned `bridge/neo-execution-core/src/native.rs:526` (`validate_bridged_token`), maintaining 1:1 ELF parity without altering guest VKeys.

### 2. Runtime, Persistence, Prover & Watcher Efficiency
- **Streaming & Diffing Persistence**: Replaced full-history buffering and recursion in `CanonicalSettlementPipeline.Rollback` with streaming enumeration and iterative refresh loops; diffed `RocksDbKeyValueStore.CompareExchangeAll` mutations and removed redundant iterator cloning.
- **Zero-Copy / Stackalloc Hot Paths**: Switched witness state capture to O(1) `CaptureCurrentRoot()`, dropped transient `WriteThrough` flags, added `ReadOnlyMemory<byte>` and stack-allocated double-SHA256 helpers across `KeyedStateMerkleTree`, `KeyedStateStore`, `MessageHasher`, `PooledBatchSerializer`, and `PersistentDAWriter`.
- **Gateway, RPC & Prover Throughput**: Upgraded `BinaryTreeAggregator._pending` to O(1) dictionary lookups, skipped redundant `GatewayOutbox.Enqueue` re-encoding, switched `InMemoryL2RpcStore` hot gates to `ReaderWriterLockSlim`, moved `JsonRpcClient` / `L1BlockEventScannerCore` to `SocketsHttpHandler` + bounded 4-way ordered `getapplicationlog` fetches, cached `CpuProver` in `neo-zkvm-host`, expanded gateway completed cache to `65536`, and cached router/topic hex + `effective_head` in `neo-bridge-watcher-eth`.

### 3. CLI, Scaffolds, L2 RPC & 4-Language SDK Parity (`1.1.0`)
- **CLI & Scaffolds**: Standardized `--flag=value` parsing, unknown-option non-zero exit codes, per-command `--help`, dynamic relative `<ProjectReference>` and 3-arg `ExecuteAsync` test templates in `neo-stack new-l2` / `scaffold-executor`, 1-based batch discovery in `neo-l2-explore audit`, chain/asset-indexed lookups in `neo-l2-faucet`, `--config`/`--data-dir` coherence in devnet, and hardened `scripts/{deploy,test}-official-elastic-chains.sh`.
- **L2 RPC & SDKs (`C#`, `TypeScript`, `Python`, `Rust`)**: Added `getlatestbatchnumber` (with `-32601` fallback in `Neo.L2.Explore`) and `proofTypeName`, implemented `getLatestBatchNumber` / `get_latest_batch_number`, `waitForBatchFinality` / `wait_for_batch_finality`, custom request headers, timeout/cancellation controls, and structural equality on `L2BatchView`.

### 4. Plugin Config Schemas, Docs & Formal Models
- Updated `config.schema.json` across `Neo.Plugins.{L2Settlement,L2DA,L2Metrics,L2Batch}` and added `UT_PluginConfigSchemaConformance` automated tests.
- Completed missing `docs/zh/specification/14-external-bridge.md`, verified zero missing links in both `docs/SUMMARY.md` and `docs/zh/SUMMARY.md`, and synchronized Lean 4-Pillar documentation and audit evidence in [`docs/audit/functional-ux-efficiency-audit-2026-12-12.md`](docs/audit/functional-ux-efficiency-audit-2026-12-12.md).
- Strengthened formal Z3 models across all 23 scripts (`scripts/formal/verify_*.py`) with bitvector keys, boundary guards, and negative controls.

---

## Verification Summary
- **.NET (`Neo.L2.sln`)**: 38 test assemblies, **3,171 passed, 0 failed, 14 skipped** (live-node/real-ZK opt-in), including 409/409 `NeoHub.Contracts.VmTests` and 4/4 `UT_PluginConfigSchemaConformance`.
- **`external/neo` (`r3e/neo-n4-core`)**: 287/287 L2 native/engine unit tests passed.
- **Rust (`neo-zkvm-host`, `neo-zkvm-gateway-host`, `neo-n4-sdk`, `neo-bridge-watcher-{eth,sol,tron}`)**: All test suites passed (`clippy --all-targets -- -D warnings` clean; 6 ignored live/real-ZK tests).
- **TypeScript (`@neo-n4/sdk`)**: 35 passed, 3 live skipped + clean `tsc` build.
- **Python (`neo-n4-sdk`) & Offline Conformance**: 23 passed, 3 live skipped; Rust 7/7 + Python 7/7 conformance vectors passed.
- **Formal Z3 (`scripts/formal/`)**: 23/23 scripts passed, 98/98 unit tests passed.
- **Live Devnet & Scaffold Smoke**: `Neo.L2.Devnet -- 3` passed audit & balance reconciliation; `neo-stack new-l2` generated project built & passed 3/3 unit tests.
