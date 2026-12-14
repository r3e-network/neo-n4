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

### `[SOL-OUTBOUND-ASSET-ID]` (Domain 1 — Solana External Bridge Router)

**Resolved 2026-12-14.** The Solana router was not covered by the earlier Domain 1 pass
(that pass was scoped to the Solidity router). Auditing it surfaced one reachable defect.

**`S-1` (`lock_sol_and_send`) — fixed.** The outbound `LockedEvent` emitted
`asset: Pubkey::default()` — 32 zero bytes — while the program's own inbound leg
requires the same asset to be `NATIVE_ASSET_SENTINEL` (`[0xee; 20]`). A zero
`foreignAsset` is not a valid asset identifier anywhere in the stack: the Rust watcher
rejects it fail-closed in `encode_asset_transfer_payload`
(`BuildError::InvalidForeignAsset`) and the C# `ExternalAssetId` constructor throws on an
all-zero value. So every outbound lock produced an event that **no watcher could convert
into a canonical message**, and — because this program has no refund / cancel / timeout
instruction (its only six instructions are `initialize`, `transfer_ownership`,
`accept_ownership`, `set_committee`, `lock_sol_and_send`, `finalize_withdrawal`) — the
lamports would sit in the vault permanently.

Reproduced before fixing: three tests in
`programs/neo-external-bridge-router/src/lib.rs` failed against the pre-fix value
(`outbound_native_asset_is_not_the_zero_identifier`,
`outbound_native_asset_matches_the_inbound_sentinel`,
`outbound_native_asset_bytes_are_pinned`). Now emits `native_asset_pubkey()`, which
projects the sentinel into the 32-byte pubkey space using the same v0 convention the
inbound recipient path already enforces — canonical bytes in `[..20]`, zero padding in
`[20..]`. Suite went 27 → **31 passing, 0 failing**; `cargo clippy --all-targets` clean.

**Mirror trap noted.** `watchers/neo-bridge-watcher-sol/tests/parity.rs` builds its
`LockedEvent` by hand with `asset: [0xee; 20]` — the value the program *should* emit, not
the one it did. The parity suite therefore stayed green across the defect, because it
never exercised real program output. This is the same shape as the cross-language mirror
trap the encoding-vector work was built to defeat; the new tests live in the program crate
so they pin the emitted value itself rather than a hand-written stand-in.

**Verified unaffected.** `cargo test -p neo-bridge-watcher-sol` (6 + 3) and
`cargo test -p neo-bridge-watcher-eth` (95 + 8) both pass. The Solana watcher has no
on-chain event source yet (the `program_subscribe` path is deferred per
`external/foreign-contracts/sol/README.md`), so the change is wire-compatible by
construction.

### `[SOL-V0-RECIPIENT-RANGE]` (Domain 1 — Solana External Bridge Router)

**Open, documented design constraint — deliberately not changed.** `finalize_withdrawal`
requires the recipient account's pubkey to carry the canonical 20 bytes in `[..20]` with
`[20..]` all zero (`RecipientNotSolanaCanonical`). A randomly generated ed25519 keypair
satisfies that with probability 2⁻⁹⁶ (≈1.3e-29; ~2.5e12 years of grinding at 1e9
keygen/s), so in practice **no ordinary Solana wallet can receive a withdrawal under v0**.

This is already documented as a v0 limitation in
`external/foreign-contracts/sol/README.md` ("Operators bridging to a Solana account whose
pubkey doesn't fit this 20-byte prefix must use the full-32-byte recipient extension
landing in v1"), and the code comment at `lib.rs:237` says the same. It is a **protocol
design decision**, not a defect: the canonical wire format reserves 20 bytes per address,
and widening it changes the wire format that the C# encoder, the Solidity router and the
Rust watcher all share. Left unchanged pending an owner decision on the v1 recipient
extension.

The security rationale for the check is sound and was kept: without it, an attacker
controlling transaction submission could bind any of ~2⁹⁶ "near-collision" 32-byte
pubkeys to the same 20-byte attested recipient and receive funds intended for someone
else.

### `[ETH-OUTBOUND-DEADLINE]` (Domain 1 — Solidity External Bridge Router)

**Partially resolved 2026-12-14.** Comparing the three outbound legs side by side surfaced
an asymmetry: the Eth router was the only one that accepted an already-expired `deadline`.

| Implementation | Outbound guard | Inbound guard |
|---|---|---|
| Solana `lock_sol_and_send` | `require!(deadline > now, PastDeadline)` | `require!(now <= deadline)` |
| Neo `Send` | `deadlineUnixSeconds <= nowSec` throws | `nowSec > deadline` throws |
| Eth `lock{ETH,ERC20}AndSend` | **none** | `require(block.timestamp <= deadline)` |

**`E-1` (expired deadline accepted at lock time) — fixed.** The router validated
`asset` / `amount` / `neoRecipient` / `payload` / `received` and then echoed `deadline`
straight into the `Locked` event without checking it. The watcher forwards that value
verbatim (`deadline_unix_seconds: event.deadline`), and Neo's `ApplyPayout` rejects an
expired one with `"payout past deadline"`. That FAULT does not match any of the watcher's
four already-consumed patterns, so it becomes `SubmitterError::VerifierRejected`; the
daemon then backs off and retries **forever** with `in_flight` retained. Since
`finalizeWithdrawal` is the only way out and the contract documents "There is no recovery
path for stuck locks", the deposit never moves. One wei plus gas was enough to wedge a
chain's entire queue.

Reproduced before fixing: five tests in the new
`test/NeoExternalBridgeRouterDeadline.t.sol` failed against the pre-fix router
(`next call did not revert as expected`). The guard is
`require(deadline == 0 || deadline > block.timestamp, "deadline already expired")` on both
lock functions — strictly `deadline > now`, matching both siblings; `deadline == 0` keeps
meaning "no deadline", which is what every pre-existing test passes. The suite went 50 →
**60 passing, 0 failing**; `forge fmt --check` clean. The emitted `Locked` event is
byte-unchanged — the guard validates, it does not rewrite the wire value (pinned by
`test_LockETH_EmitsFutureDeadlineVerbatim`).

**`E-2` (watcher has no permanent-rejection classification) — open, needs an owner
decision.** The contract guard only closes the "expired at lock time" path. Two residual
vectors reach the same wedge through a valid-at-lock event:

1. **Deadline expires before relay.** A lock with `deadline = now + 60s` passes the guard;
   if the watcher is delayed past it, Neo rejects and the queue wedges identically.
2. **Wrong `neoChainId`.** The router cannot validate it (it has no view of Neo's chain
   registry) and neither can the watcher — `neo_chain_id` is not a daemon config field,
   so `process_event` checks only `external_chain_id` and the journal dedup. Neo rejects
   with `"payout targets another Neo L2 chain"`, which is again `VerifierRejected`.

Reachability was **demonstrated, not inferred**: a temporary test drove a
`VerifierRejected` through `WatcherCore::tick` with a second event queued behind it and
asserted that after six ticks the second event was still unsubmitted and the cursor still
0. Both assertions held. The test was then removed and `core.rs` restored byte-for-byte
(`git diff HEAD -- watchers/` empty; watcher suites 95 + 8 + 10 still pass).

Left open because the fix is a policy choice, not a patch: `tick` currently clears
`in_flight` only for `ChainIdMismatch` and `Build`, which are deterministic-and-local. A
`VerifierRejected` is deterministic but **remote**, and the right response is not obvious
— dropping the event strands the deposit, while retrying forever blocks every later event
on the chain. Options include a bounded retry budget followed by quarantine, a
deadline-aware pre-check in the watcher, or a per-event terminal state the operator can
inspect and replay. Tracked in `TASKS.md`.

### `[ETH-EVENTSOURCE-WEDGE]` (Domain 6B — Eth watcher event source)

**`W-1` (one reorg-removed log permanently wedges the event source) — fixed 2026-12-15.**
This sits **upstream** of `E-2` and blocks a strictly larger surface: it stops the event
source itself, so nothing on the chain is relayed — not even events already fetched into
the same chunk.

`EthRpcEventSource::next_event` decoded the whole chunk with
`logs.iter().map(decode_locked_event).collect::<Result<Vec<_>, _>>()?`, and
`fetch_locked_logs` ran `validate_log_envelope` over every log with `?`. A single
undecodable log therefore failed the **entire chunk** *before*
`self.next_block_to_poll = to + 1` ran. The cursor never advanced, the daemon's
`CoreError::EventSource` branch backed off and re-polled the identical window forever,
and there is no operator escape hatch: the journal cursor only moves on a successful
submit.

Reachability is not speculative. An `eth_getLogs` response marks logs dropped by a chain
reorganization with `removed: true`, and `decode_locked_event` rejects those on its first
guard (`"log marked as removed by chain reorg"`). A reorg inside a polled window is
ordinary chain behaviour, and `min_confirmations` only narrows the window — it does not
eliminate reorgs. So one reorged log stalled every later deposit on that chain.

Reproduced before fixing: `live_skips_reorg_removed_logs_and_still_advances_cursor` failed
against the pre-fix source with
`Err(Rpc("log marked as removed by chain reorg"))`. The fix drops `removed` logs in
`fetch_locked_logs`, **before** envelope validation — a log the chain already dropped is
not a deposit, so there is nothing to relay, nothing to validate, and nothing to retry;
only its wedge potential remained. Each skip is logged via `tracing::warn!` with block and
tx hash so operators can see reorgs in the daemon log. Watcher suites went 95 → **96**
(lib), 114 total with parity + preflight, 0 failing; `cargo clippy --all-targets` clean.

`decode_locked_event`'s own `removed` guard was deliberately **kept**: it is the pure
function's standalone contract, pinned directly by
`decode_locked_event_rejects_removed_reorg_log_and_overlapping_offset`. The production
path now filters upstream, so the guard is defence-in-depth rather than dead code.

**Deliberately NOT changed — non-minimal / malformed logs still fail the chunk.** Those
indicate a faulty or hostile RPC endpoint, where silently skipping could drop a real
deposit. Retrying is the conservative choice; the residual wedge surface is a tracked
policy decision in the same family as `E-2`, not an oversight.

### `[ETH-ROUTER-GUARD-ASYMMETRY]` (Domain 1 — assessed, no change)

Three guards exist on the Solana router and on Neo's inbound `ValidateCanonicalPayout`
but not on the Eth router's `finalizeWithdrawal`:

| Guard | Solana | Neo inbound | Eth `finalizeWithdrawal` |
|---|---|---|---|
| `amount > 0` | `require!(amount_u64 > 0, ZeroAmount)` | `amountLength is 0` throws | **none** |
| amount minimally encoded | — | `amountBytes[^1] == 0` throws | **none** |
| non-zero recipient | `require!(recipient_b20 != [0u8; 20], ZeroRecipient)` | `RequireNonZero` | **none** |

**Assessed as defence-in-depth, not a reachable defect — left unchanged.** The whole
`messageBytes` blob is quorum-signed (`_verifyQuorum(sha256(messageBytes), proofBytes)`),
so an external attacker cannot forge a zero-amount or zero-recipient message; and Neo's
outbound `Send` already enforces `RequirePositive(amount)` and `RequireNonZero(recipient)`
before the message is ever signed. The honest path cannot produce these values.

The asymmetry is also **not** safe to close unilaterally here: the router has no recovery
path for a locked balance (the `M-7` comment in `finalizeWithdrawal` states this
explicitly). Adding a `require` that rejects a message the committee did sign would leave
`consumedInbound` false and strand the funds permanently — a strictly worse outcome than
the gap it closes. Closing it properly is a contract-version decision, not a patch.

### `[ETH-WATCHER-PROOF-ERROR]` (Domain 6B — assessed, no change)

`WatcherCore::tick` clears `in_flight` only for `ChainIdMismatch` and `Build`. Candidate
finding: `CoreError::Proof(_)` should join them.

**Rejected after reading the error sources.** `NeoProofBytes::encode` fails only on
`TooManySigners` (impossible — `process_event` always passes exactly one signature) and
`BadPubkeyLength`, which compares `signer.public_key_bytes()` against
`curve.pubkey_len()` where `curve` is derived from `signer.curve_tag()`. Both come from
**local signer configuration**, independent of the event. A `Proof` error therefore repeats
for every event in the queue: clearing `in_flight` would not unblock anything, it would
only advance to the next event and discard it the same way, while turning a loud
config-error retry into a silent per-event drop. Current behaviour (retain + retry, logged
by the daemon's `Err(other)` branch) is correct.
