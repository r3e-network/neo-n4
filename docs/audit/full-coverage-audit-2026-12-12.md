# 100% Full-Coverage Audit & Remediation Ledger (2026-12-12)

## Scope & Hard Constraints

This ledger records the 8-domain, file-by-file remediation, formal-model overhaul, and regression-test hardening across `neo4`:

1. **SP1 Pinned Crates Kept Strictly Untouched**: `bridge/neo-execution-core/`, `bridge/neo-zkvm-guest/`, `bridge/neo-zkvm-gateway-guest/`, and `external/neo-vm-rs/` were **not modified** so pinned ELF hashes and SP1 verification keys remain invariant. Ten Domain 7 findings inside those crates are logged as `[SP1-VK-V2-DEFERRED]`.
2. **Solidity Kept Read-Only**: `external/foreign-contracts/eth/src/NeoExternalBridgeRouter.sol` was **not modified** because `forge`/`solc` is unavailable in this environment; its 3 findings are logged under `[DEFERRED-NO-LOCAL-FORGE]`.
3. **Canonical Wire Formats & ABIs Preserved**: `BatchSerializer`, `MessageHasher`, `MerkleProofSerializer`, `L2ChainConfigSerializer`, and the `L2NativeContracts` ABI (`IsInboundConsumed(externalChainId, nonce)`) retain wire/ABI compatibility.

---

## Domain Coverage & Remediations Applied

| Domain | Scope | Key Fixes Implemented |
|---|---|---|
| **Domain 1** | `contracts/NeoHub.*`, `external/neo/.../L2NativeContracts.cs`, `external/foreign-contracts/{eth,sol}` | Contract storage/authorization/finality hardening across NeoHub 4 Pillars + Solana bridge router PDA CPI & bounds hardening + `NeoHub` testing artifact sync (`sol` tests pass; ETH `.sol` logged `[DEFERRED-NO-LOCAL-FORGE]`). |
| **Domain 2** | Core protocol libs (`Neo.L2`, `Neo.L2.Abstractions`, `Neo.L2.Batch`, `Neo.L2.State`, `Neo.L2.Bridge`, `Neo.L2.Messaging`, `Neo.L2.Challenge`, `Neo.L2.Censorship`, `Neo.L2.ForcedInclusion`, `Neo.L2.Sequencer`, `Neo.L2.Settlement*`) | Odd-leaf Merkle folding fix, bisection initial/final checkpoint enforcement, strict storage/merkle proof depth & canonical amount encoding guards, `(L2Asset, L2ChainId)` asset scoping, exact L1↔L2 asset mapping & zero-address guards, commitment equality checks, and regression suites. |
| **Domain 3** | Executor, Persistence, Proving, Telemetry (`Neo.L2.Executor*`, `Neo.L2.Persistence`, `Neo.L2.Proving`, `Neo.L2.Telemetry`, RiscV) | `ExecutionStateTransaction` atomic swap, `Sp1StateWitnessSource` root capture, key-length & binding bijection, optimistic key degeneracy checks, bounded `RiscVHost`, proof witness range-index hardening, and circuit breaker/metrics hardening. |
| **Domain 4** | Plugins, RPC, Gateway (`src/Neo.Plugins.L2*`) | Outbox `Poisoned` exclusion & O(1) active count, `GatewayHostComposition` & constructor resource leak fixes, `JsonRpcClient` credential/redirect/16 MiB response caps, `JsonRpcL1DAWriter` `JBoolean` fix, `InMemoryL2RpcStore` disposal & input bounds, `CanonicalSettlementPipeline` partials & finality/watermark hardening. |
| **Domain 5** | `tools/*` & `samples/*` | `CounterChainExecutor` monotonic nonce/state filtering, `Neo.Hub.Deploy` safe-int & post-deploy verification, ZIP-Slip/symlink/size-bounded backup/restore & `GenKeyCommand` atomic `0600` zeroization, `DevnetLabelOverrides` strict JSON validation, and faucet clock/cap hardening. |
| **Domain 6A** | 4 SDKs (`src/Neo.L2.Sdk`, `sdk/typescript`, `sdk/python`, `sdk/rust`) | Rejected URL credentials & empty hosts, disabled HTTP redirects across all 4 clients, bounded non-2xx error snippet reads, fail-closed JSON-RPC error/hex/u64 parsing, redacted `Debug` URL output in Rust, plus new cross-language error-path tests. |
| **Domain 6B** | `watchers/neo-bridge-watcher-{eth,sol,tron}` | `neo-bridge-watcher-sol` `ed25519-dalek` `zeroize`; `neo-bridge-watcher-eth` Base64 live submission params, pre-sign NeoVM `DynamicCall` script byte verification, `removed` reorg log guard, `N4J2` multi-chain journal + Windows `LockFileEx`, redirect disabling, URL/config hardening, and bounded health HTTP threads. |
| **Domain 7** | `bridge/sp1_{build,runtime}_support.rs`, `neo-zkvm-host`, `neo-zkvm-gateway-host` | Private target build locks (`0o700`/`0o600`, `O_NOFOLLOW`, `uid == geteuid()`), shared `SP1_MEMORY_LIMIT -> MEMORY_LIMIT -> 4 GiB` enforcement at host & gateway startup, pre-prove VK/semantic/preflight checks, 4-supplement & `verify_compressed_proof` sidecar checks, poison-pill/oversized request quarantine, `SHUTDOWN` handling, `MAX_TOTAL_CHILD_SIDECAR_BYTES` cap, `#[allow(dead_code)]` cleanup, and `private_tempdir()` test hardening. |
| **Domain 8** | `.github/workflows/*`, `scripts/ci/*`, `scripts/deploy*`, `scripts/private-network/*`, `scripts/formal/*` | Fixed CI NuGet `--format json` CVE gate, pinned Foundry/toolchain/action SHAs, split PR vs push Docker registry permissions, wired `verify_end_to_end_conservation.py` into `formal-model.yml`, hardened `deploy.sh` / `config-{testnet,mainnet}.json` / `deploy-official-elastic-chains.sh` / `test-official-elastic-chains.sh` / `Test-PrivateNetwork.ps1` / `run-local-rehearsal.ps1`, and overhauled formal verification models. |

---

## Formal Verification Overhaul (`scripts/formal/`)

- **Converted to Refutation Proofs (`C-2`, `H-2`)**: `verify_batch_arithmetic.py`, `verify_overflow_safety.py`, `verify_state_monotonicity.py`, and `verify_end_to_end_conservation.py` now prove positive obligations via `And(premise, Not(property)) -> unsat` alongside explicit `premise -> sat` vacuity checks, add `Concat(prefix, chainId, id)` bitvector key non-collision proofs, include explicit `withdraw <= locked_balance` guards, replace tautological `z3.BoolVal(False)` negative controls with real guard-dropped violating witnesses, and enforce source SHA-256 checks.
- **Model Gap Remediations (`M-5`)**:
  - `verify_governance.py`: Modeled `approved_at` recorded once on first threshold reach, immutable across subsequent approvals, with `now >= approved_at + timelock`.
  - `verify_outbox.py`: Restricted `prove()` to `SEALED | PROVING` and proved `CONFIRMED` irreversibility across all transitions (`prove`, `submit`, `record_failure`, `recover`).
  - `verify_outbox_recovery.py`: Explicitly modeled `Recover()`'s `rejected` predicate and added guard-dropped negative controls.
  - `verify_pipeline_liveness.py`: Strengthened queue-drain CTL formula to `AG(Imply(Or(Q1, Q2), Not(EU(Not(SEAL), And(Q0, Not(SEAL))))))`, added an `idle_1 -> idle_0` silent-drop negative control, and bound the model to `InMemoryForcedInclusionSource.cs` SHA-256 checking.
- **Source Digest Re-review**: Refreshed `REVIEWED_SOURCE_SHA256` across all drifted anchors (`verify_{bisection,bridge,config_spec,da_failover,end_to_end_conservation,governance,l2_bridge,outbox,outbox_crashatomic,outbox_recovery,pipeline_liveness,preimage,registration,settlement}.py`) and regenerated all `*-result.json` reports.

---

## Deferred Items

### `[SP1-VK-V2-DEFERRED]` (Domain 7 — Pinned Crates)

Ten items (`#1, #2, #6, #7, #15, #16, #17, #18, #23, #24`) inside `bridge/neo-execution-core/`, `bridge/neo-zkvm-guest/`, `bridge/neo-zkvm-gateway-guest/`, and `external/neo-vm-rs/` remain untouched and are documented with full refresh instructions in [`sp1-vk-v2-upgrade-spec-2026-12-11.md`](./sp1-vk-v2-upgrade-spec-2026-12-11.md#domain-7-pin-coupled-backlog-sp1-vk-v2-deferred-2026-12-12).

### `[DEFERRED-NO-LOCAL-FORGE]` (Domain 1 — Solidity External Bridge Router)

**Resolved 2026-12-14.** `forge` 1.7.1 / `solc` 0.8.24 are now available locally, so all
three items were reproduced, fixed and regression-pinned. Each fix was preceded by a
failing test that demonstrated reachability — see
`external/foreign-contracts/eth/test/NeoExternalBridgeRouterAuditFindings.t.sol`
(6 tests). Suite went 44 → **50 passing, 0 failing**.

1. **`H-3` (`lockERC20AndSend`) — fixed.** Two distinct defects, both reachable:
   - *Fee-on-transfer insolvency.* `lockedBalances[asset]` credited the **requested**
     `amount` with no balance-delta check. A 1%-fee token delivering 990 for a
     requested 1000 produced `lockedBalances = 1000` against `custody = 990`, so a
     later withdrawal was paid out of another depositor's funds and the last
     withdrawer could not be paid. Reproduced: `test_LockERC20_FeeOnTransfer_CreditsActualCustody`
     failed with `1000 != 990`; the two-depositor variant showed `claimed 2000 > custody 1980`.
     Now credits and emits the **measured** delta (`balanceOf` after − before), with a
     `received > 0` guard.
   - *Non-standard ERC-20 return.* Raw `IERC20.transferFrom` / `transfer` ABI-decode a
     strict `bool`. USDT and its clones return **nothing**, so the largest stablecoin on
     Ethereum reverted in **both** directions — it could not be bridged at all.
     Reproduced: `test_LockERC20_NoReturnToken_IsBridgeable` and
     `test_FinalizeWithdrawal_NoReturnToken_Releases` both reverted. Now routed through
     `_safeTransfer` / `_safeTransferFrom`, which accept an empty return or an encoded
     `true`, and still fail closed on a returned `false`, a revert, or a code-less target.
2. **`M-7` (`finalizeWithdrawal`) — fixed.** The hard-coded `gas: 30_000` stipend made
   contract wallets (Gnosis Safe, Argent, Safe4337) **permanently** unpayable: their
   `receive()` needs more than 30k, so `sent` was false, the whole call reverted,
   `consumedInbound` stayed false, and — because this router has no recovery path for a
   locked balance — the funds were stuck forever. Reproduced:
   `test_FinalizeWithdrawal_ContractWallet_ReceivesETH` failed with `ETH transfer failed`.
   Now forwards all remaining gas (EIP-150 retains 1/64 for the caller). The original
   anti-griefing rationale did not justify locking principal: a griefed relayer loses
   gas, not funds, and `nonReentrant` already blocks the re-entrancy the stipend was also
   defending against. The EOA path is pinned by `test_FinalizeWithdrawal_EOA_StillReceivesETH`.
3. **`L-4` — partially addressed, remainder still open.** The non-standard ERC-20 return
   handling is now implemented (see `H-3` above). **Pause / timelocked committee-rotation
   governance controls remain absent** and are still deferred: they are a governance
   design change, not a defect fix, and belong with the operator/deployment model.

**Regression found and fixed during the fix itself.** Switching to a low-level `.call`
initially swallowed the callee's revert data, turning the router's own `nonReentrant`
rejection (`"reentrant"`) into a generic `"ERC-20 transfer failed"` — the guard still
held, but operators could no longer distinguish a hostile token from a plain transfer
failure. `_bubbleRevert` now re-raises the token's original revert data and falls back to
the router's message only for a bare revert. Verified by trace:
`test_FinalizeWithdrawal_RejectsReentry` passes with `reentrant` intact.

**Wire compatibility.** The `Locked` event ABI is unchanged (`uint256 amount`); only the
value's meaning changed to actual custody. For any standard ERC-20 `received == amount`,
so behaviour is byte-identical. The Eth watcher decodes `amount` from the event by ABI
and is unaffected — `cargo test -p neo-bridge-watcher-eth` passes. The Solana router only
bridges native SOL (SPL tokens go through the PDA CPI hardened in Domain 1), so it has no
fee-on-transfer exposure.
