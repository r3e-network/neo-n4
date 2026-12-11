# SP1 VK v2 Refresh & Upgrade Specification (2026-12-11)

## Purpose

Defines the controlled ceremony and verification sequence for the next scheduled **SP1 verification-key (VK) refresh** covering pin-coupled crates (`bridge/neo-execution-core`, `bridge/neo-zkvm-guest`, `bridge/neo-zkvm-gateway-guest`, and `external/neo-vm-rs`) and downstream L1/L2 verifiers.

None of the pin-coupled crates above are modified by the 2026-12-11 audit pass; current production pinning (`SP1_VERSION = "6.2.1"` in [`bridge/neo-zkvm-guest/vk_manifest.rs`](../../bridge/neo-zkvm-guest/vk_manifest.rs)) remains untouched and verified.

---

## Scope of Deferred Pin-Coupled Changes

The following items must be bundled into a single coordinated ELF + VK refresh window:

1. **`neo-execution-core` & `external/neo-vm-rs` protocol updates**
   - Any deterministic state-transition, gas-schedule, or receipt/effect wire changes inside `bridge/neo-execution-core` or `external/neo-vm-rs`.
2. **Rust guest & dependency tree unification**
   - Guest ELF rebuilds are sensitive to shared dependency versions across the workspace (`crypto-bigint`, `p256`, `hybrid-array`, proc-macro patches). Re-align dev/runtime crypto dependencies together during the refresh window while keeping production proof reproducibility intact.
3. **Host ELF/VK manifest updates**
   - Batch guest pins: `PINNED_BATCH_VK_BYTES32`, `PINNED_BATCH_ELF_SHA256` in `bridge/neo-zkvm-guest/vk_manifest.rs`.
   - Gateway recursive guest pins: `PINNED_GATEWAY_VK_BYTES32`, `PINNED_GATEWAY_ELF_SHA256` in `bridge/neo-zkvm-gateway-guest/vk_manifest.rs` (note: `neo-zkvm-gateway-guest` embeds `PINNED_BATCH_VK_BYTES32` via `batch_vk_manifest.rs`, so Gateway pins must be regenerated after batch pins).

---

## Coordinated Refresh Procedure

1. **Pre-build invariant check**
   - Run `python3 scripts/ci/verify_cross_language_encoding.py` and `cargo test --locked -p neo-execution-core` to confirm V2 public-input preimage parity (`384`-byte layout) before rebuilding guests.
2. **Reproducible ELF build (batch then gateway)**
   - Build batch guest ELF deterministically using Docker + `--locked`:
     ```bash
     cd bridge/neo-zkvm-guest
     cargo prove build --docker --locked
     ```
   - Update `PINNED_BATCH_VK_BYTES32` and `PINNED_BATCH_ELF_SHA256` in `bridge/neo-zkvm-guest/vk_manifest.rs`.
   - Rebuild Gateway recursive guest ELF (which compiles against updated `batch_vk_manifest.rs`):
     ```bash
     cd ../neo-zkvm-gateway-guest
     cargo prove build --docker --locked
     ```
   - Update `PINNED_GATEWAY_VK_BYTES32` and `PINNED_GATEWAY_ELF_SHA256` in `bridge/neo-zkvm-gateway-guest/vk_manifest.rs`.
3. **On-chain L1 NeoHub verifier transition (`NeoHub.ZkVerifier` & `NeoHub.Sp1Groth16Verifier`)**
   - If deployed `NeoHub.ZkVerifier` proof-system configuration is unlocked / governed via `NeoHub.GovernanceController`: queue & execute timelocked VK update (`UpdateSp1BatchVerificationKey` / Gateway VK update) before switching provers.
   - If existing `NeoHub.ZkVerifier` is already permanently locked (`IsProofSystemLocked` / `IsGatewayProofSystemLocked`): deploy the upgraded `NeoHub` pillar / verifier target via `Neo.Hub.Deploy` (`tools/Neo.Hub.Deploy`), register Governance targets and lock batch + gateway VK configuration before accepting new batches, and drain/finalize in-flight batches on the legacy deployment first.
4. **Release gate verification**
   - Trigger `.github/workflows/build.yml` manual `workflow_dispatch` (`sp1-release-gates`) to exercise all three release lanes:
     - `workspace-release`
     - `host-real-proof` (`prove_and_verify_real_zk_proof`, `verify_rejects_mismatched_public_input_hash`)
     - `gateway-recursive-proof` (`proves_and_host_verifies_real_recursive_gateway_groth16`)

---

## Domain 7 Pin-Coupled Backlog (`[SP1-VK-V2-DEFERRED]`, 2026-12-12)

The 2026-12-12 full-coverage audit identified 10 code/protocol hardening candidates inside pin-coupled crates (`bridge/neo-execution-core/`, `bridge/neo-zkvm-guest/`, `bridge/neo-zkvm-gateway-guest/`, and `external/neo-vm-rs/`). Because modifying any source file inside these crates invalidates `PINNED_BATCH_ELF_SHA256` / `PINNED_BATCH_VK_BYTES32` / `PINNED_GATEWAY_ELF_SHA256` / `PINNED_GATEWAY_VK_BYTES32`, all 10 items (tracking IDs `#1, #2, #6, #7, #15, #16, #17, #18, #23, #24` from the Domain 7 audit) are formally deferred to the coordinated SP1 VK v2 upgrade ceremony:

1. **Tracking IDs `#1`, `#2`, `#6`, `#7` (`bridge/neo-zkvm-guest/`, `bridge/neo-execution-core/`, `external/neo-vm-rs/`)**: Guest/core execution hardening, witness parsing & script bounds in `witness.rs`, deterministic gas/VM syscall accounting in `neo-zkvm-guest/src/runtime.rs` + `external/neo-vm-rs`, and stricter canonical decoding checks in `bridge/neo-execution-core/src/wire/`.
2. **Tracking IDs `#15`, `#16`, `#17`, `#18` (`bridge/neo-zkvm-gateway-guest/`, `bridge/neo-execution-core/`)**: Recursive gateway guest (`bridge/neo-zkvm-gateway-guest/src/{lib,main}.rs`) and batch/hashing (`batch.rs`, `hashing.rs`, `wire/payload.rs`) validation tightening that alters guest binaries or committed circuit logic.
3. **Tracking IDs `#23`, `#24` (`bridge/neo-execution-core/`, `bridge/neo-zkvm-guest/`, `bridge/neo-zkvm-gateway-guest/`)**: Guest dependency-lock/manifest hygiene and minor structural cleanup inside the pinned RISC-V/no_std crates.

### Inclusion Gate for VK v2 Ceremony
- Apply `#1, #2, #6, #7, #15, #16, #17, #18, #23, #24` together on the VK v2 release branch.
- Rebuild both ELFs via deterministic `cargo prove build --docker --locked` (batch first, then gateway against updated `batch_vk_manifest.rs`), update all four VK/ELF hash constants, re-run host/gateway tests + SP1 release gates, and execute timelocked `GovernanceController` -> `NeoHub.ZkVerifier` VK migration.
   - Verify `dotnet test Neo.L2.sln /p:NuGetAudit=false` and `python -m unittest discover -s scripts/formal -p "test_*.py"`.
