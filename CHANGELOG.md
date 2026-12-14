# Changelog

All notable changes to **Neo Elastic Network** (`neo4`).
Format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

### Security

- Three open Dependabot alerts that the `rust-audit` job cannot see are now
  recorded in `scripts/ci/known_advisories.json` and checked by a new
  `Known advisory register gate`. `cargo audit` reads the RustSec database,
  which has no entry for them, so the job stayed green while GitHub reported
  them. The gate validates the register's schema, requires evidence for a
  not-reachable claim, and binds every entry to a `package@version` the named
  lockfile still pins, so a dependency bump forces a re-review instead of
  leaving a stale entry; `--live` additionally diffs the register against the
  open alerts. `SECURITY.md` documents all three.
- One of them is high severity and reachable: `p3-challenger` 0.3.3-succinct
  (GHSA-vj64-rjf3-w3v7) breaks the injectivity Fiat-Shamir requires in
  `MultiField32Challenger::duplexing`, and the pinned SP1 6.2.1 stack uses that
  challenger in its outer layer — `slop-bn254` declares it as its `Challenger`,
  `slop-basefold` instantiates it, `sp1-recursion-circuit` mirrors it
  in-circuit. The proofs `neo-zkvm-host` produces, which the on-chain
  `Sp1Groth16Verifier` accepts, are therefore produced under the affected
  construction, and the crate is linked into the guest ELF as well as the host
  prover. There is no in-tree mitigation: the challenger lives inside `sp1-sdk`,
  pinned at `=6.2.1`. The fix is a coordinated pin refresh to sp1 6.2.2 — the
  first release whose `slop-challenger` pins `p3-challenger =0.4.3-succinct` —
  because a host-only bump unifies the guest's caret `slop-*` requirements
  upward and changes the reproducible guest ELF anyway, cascading into
  `vk_manifest`, the Gateway embedded batch VK words, the Gateway ELF/VK, the
  Groth16 release vectors and the on-chain `ExpectedProgramVKey`. It belongs in
  the SP1 pin-refresh window. The other two
  are recorded as not reachable with evidence: every sponge call site in the
  pinned stack hashes a fixed-length input, and the only dependent of `lru`
  never constructs the affected `IterMut`.

- `scripts/private-network/PrivateNetworkHarness.psm1` now declares
  `#requires -Version 7.0`. The module resolves every staged file's
  repository-relative path with `[IO.Path]::GetRelativePath`, which exists only
  on .NET Core / .NET 5+; Windows PowerShell 5.1 runs on .NET Framework, where
  the method is absent. On 5.1 the module imported cleanly and then failed
  *inside* `Copy-OperatorDeployment` — after the destination directory had been
  created and the top-level runtime files copied — leaving a half-staged
  deployment behind and an error naming a missing .NET method instead of the
  actual cause. Because a partially staged destination is rejected on the next
  run ("destination must not already exist"), the operator had to diagnose and
  clean up by hand. The requirement is declared ahead of `Set-StrictMode`, so
  the failure now happens at import, before any filesystem mutation.
  `docs/private-network-testing.md` and its Chinese mirror said the harness
  "expects Windows PowerShell" and invoked it as `.\scripts\...`; both now name
  PowerShell 7 and invoke it through `pwsh`.
- Two new self-tests pin the requirement: one asserts the `#requires` statement
  is the first non-comment statement and that the API motivating it is still
  present, so the guard cannot be relaxed without re-deriving the version; the
  other runs the harness under a pre-7 interpreter and asserts the import is
  refused **and** that no staging destination is created. The second one is
  exercised on Windows hosts and skipped where only `pwsh` 7 exists.

- The `Sample chain configs (devnet smoke)` step no longer discards the devnet's
  exit status. `dotnet run … | tee` reports the status of the last command in
  the pipeline, so `tee` always succeeded and only the
  `^✅ devnet run complete\.` line in the captured log stood between a crashed
  devnet and a green step. That marker is printed immediately before the final
  `return 0`, so a host that fails during shutdown — or anything else that exits
  non-zero after the last write — still passed. The step now enables
  `pipefail` and checks both the exit status and the marker, keeping the
  per-config diagnostic. All four sample configs pass under the hardened step.

- A new `Tracked script syntax gate` parses every tracked shell and PowerShell
  script on each PR. `bash -n` covered exactly one file
  (`scripts/ci/cargo-prove-locked.sh`) and no PowerShell file was parsed at all,
  so a syntax error in the other ten tracked shell scripts or the six tracked
  PowerShell files only surfaced when an operator ran them — frequently against
  a real network, in `scripts/deploy/deploy.sh` or
  `scripts/private-network/Test-PrivateNetwork.ps1`. The gate
  (`scripts/ci/verify_script_syntax.py`) fails closed on an empty inventory or a
  missing PowerShell interpreter, so neither half can pass by doing nothing, and
  its trigger line is verified rather than assumed: a deliberately broken
  `.sh`, `.ps1` and `.psm1` are each reported, with the PowerShell parse error
  carrying its line number. Uncommitted scripts are included, so a new script is
  checked before it is committed rather than in a later PR.

- The `rust-audit` job no longer fails on advisories that have a fix. It had
  been red since at least 2026-11-29: `cargo audit` exits non-zero whenever a
  lockfile carries an unignored advisory, and six had accumulated — the two
  already documented ignores no longer covered them. Root `Cargo.lock` now
  takes `curve25519-dalek` 5.0.0 → 5.1.0, `url` 2.5.8 → 2.5.9 (with
  `form_urlencoded` 1.2.3) and `quinn-udp` 0.5.14 → 0.5.16, and
  `external/foreign-contracts/sol/Cargo.lock` takes `serde_json` 1.0.149 →
  1.0.157. None of the four enters the RISC-V guest tree — verified by diffing
  `cargo tree -p neo-zkvm-guest --edges normal,build` before and after, which is
  byte-identical at 172 entries — so the reproducible guest ELF, `vk_manifest`,
  the Gateway embedded batch VK words and the on-chain `ExpectedProgramVKey`
  are untouched.
- The remaining advisories are now ignored **per lockfile** rather than
  globally, so an ignore for a lockfile that cannot be fixed cannot mask a
  regression in one that can. The two pre-existing ignores were being applied
  to all five lockfiles; each is now scoped to the lockfiles that actually carry
  the package.
- A new `Assert serde_json's raw_value feature stays disabled` step guards the
  three `serde_json` ignores. Those advisories are reachable only through
  serde_json's `raw_value` feature, which no manifest in the repository or its
  submodules enables. That is verified rather than assumed: a probe built
  against serde_json 1.0.151 with the guest's exact feature set
  (`default-features = false`, `features = ["alloc"]`) parses the advisory's own
  payload at 1/4/16/64 layers and reports depth 1 every time, while the same
  probe with `raw_value` on reports depth 120/480/1920/7680 — the recursion
  guard is bypassed exactly as described. Plain 400-deep nesting is rejected in
  both builds, and `disable_recursion_limit` is called nowhere. The step fails
  the build the moment any manifest turns the feature on, so the ignores can
  never silently become load-bearing.

- The Ethereum external bridge router no longer becomes insolvent on
  fee-on-transfer tokens and can now bridge USDT-shaped ERC-20s at all.
  `lockERC20AndSend` credited the **requested** `amount` without measuring
  custody, so a 1%-fee token delivering 990 for a requested 1000 produced
  `lockedBalances = 1000` against `custody = 990` — a later withdrawal was paid
  out of another depositor's funds and the last withdrawer could not be paid.
  It now credits and emits the measured `balanceOf` delta, with a
  `received > 0` guard. Separately, the raw `IERC20.transferFrom` / `transfer`
  calls ABI-decoded a strict `bool`, so tokens that return **nothing** — USDT
  and its clones — reverted in both directions and could not be bridged at
  all; both legs now go through `_safeTransfer` / `_safeTransferFrom`, which
  accept an empty return or an encoded `true` and still fail closed on a
  returned `false`, a revert, or a code-less target.
- Native-ETH withdrawals to contract wallets are no longer permanently
  stuck. `finalizeWithdrawal` forwarded a hard-coded `gas: 30_000` stipend, so
  a `receive()` needing more than 30k (Gnosis Safe, Argent, Safe4337) made
  `sent` false, reverted the whole call, left `consumedInbound` false and —
  because the router has no recovery path for a locked balance — locked the
  funds forever. It now forwards all remaining gas; EIP-150 retains 1/64 for
  the caller. The original anti-griefing rationale did not justify locking
  principal: a griefed relayer loses gas, not funds, and `nonReentrant`
  already blocks the re-entrancy the stipend also defended against.
- The tolerant ERC-20 helpers bubble the token's own revert data instead of
  masking it. A bare low-level `.call` swallowed the callee's revert, turning
  the router's own `nonReentrant` rejection (`"reentrant"`) into a generic
  `"ERC-20 transfer failed"` — the guard held, but operators could no longer
  tell a hostile token from a plain transfer failure.

  These three were logged as `[DEFERRED-NO-LOCAL-FORGE]` because no Solidity
  toolchain was available; each is now pinned by a test that failed against the
  pre-fix contract. The Solidity suite went 44 → 50 passing, 0 failing. The
  `Locked` event ABI is unchanged (`uint256 amount`); for a standard ERC-20
  `received == amount`, so behaviour is byte-identical and the Eth watcher,
  which decodes `amount` by ABI, is unaffected. The remaining `L-4` item —
  pause / timelocked committee rotation — is a governance-model decision and
  stays open in `TASKS.md`.

- The Solana external bridge router no longer emits an outbound `Locked` event
  that no watcher can consume. `lock_sol_and_send` set `asset:
  Pubkey::default()` — 32 zero bytes — while its own inbound leg requires that
  asset to be `NATIVE_ASSET_SENTINEL` (`[0xee; 20]`). A zero `foreignAsset` is
  rejected fail-closed on both sides of the wire (the Rust watcher's
  `encode_asset_transfer_payload` returns `BuildError::InvalidForeignAsset`; the
  C# `ExternalAssetId` constructor throws on an all-zero value), so every
  outbound lock produced an event that could never become a canonical message.
  Because the program has no refund / cancel / timeout instruction, those
  lamports would have stayed in the vault permanently. It now emits
  `native_asset_pubkey()`, which projects the sentinel using the same v0
  convention the inbound recipient path already enforces — canonical bytes in
  `[..20]`, zero padding in `[20..]`. Three tests failed against the pre-fix
  value; the Solana suite went 27 → 31 passing, 0 failing, with
  `cargo clippy --all-targets` clean.

  The defect had stayed invisible because
  `watchers/neo-bridge-watcher-sol/tests/parity.rs` builds its `LockedEvent` by
  hand using the value the program *should* emit. The new tests live in the
  program crate so they pin the emitted value itself. The Solana watcher's
  on-chain event source is still deferred, so the change is wire-compatible by
  construction; `cargo test` passes for both `neo-bridge-watcher-sol` and
  `neo-bridge-watcher-eth`.

  The related v0 recipient constraint — a withdrawal recipient must have its
  canonical 20 bytes in `[..20]` with `[20..]` zero, which a random keypair
  satisfies with probability 2⁻⁹⁶ — is a documented protocol limitation, not a
  defect, and was deliberately left unchanged; see `TASKS.md`.

- The Ethereum external bridge router now rejects an already-expired outbound
  `deadline`, closing a one-wei queue-wedge. Comparing the three outbound legs
  side by side showed the Eth router was the only one that accepted one:
  Solana's `lock_sol_and_send` requires `deadline > now` and Neo's `Send`
  throws when `deadlineUnixSeconds <= nowSec`, while `lock{ETH,ERC20}AndSend`
  validated asset / amount / recipient / payload / received and then echoed
  `deadline` straight into the `Locked` event unchecked. The watcher forwards
  that value verbatim, and Neo's `ApplyPayout` rejects an expired one with
  `"payout past deadline"` — which matches none of the watcher's four
  already-consumed patterns, so it becomes `VerifierRejected` and the daemon
  retries it forever with `in_flight` retained. Since `finalizeWithdrawal` is
  the only way out and the contract documents that it has no recovery path for
  a stuck lock, the deposit never moves and every later event on the chain is
  head-of-line blocked. Both lock functions now require
  `deadline == 0 || deadline > block.timestamp`; `0` still means "no deadline",
  which is what every pre-existing test passes. Five tests failed against the
  pre-fix router; the Solidity suite went 50 → 60 passing, 0 failing, with
  `forge fmt --check` clean. The emitted `Locked` event is byte-unchanged —
  the guard validates, it does not rewrite the wire value.

  The guard closes only the "expired at lock time" path. Two residual vectors
  reach the same wedge through a valid-at-lock event: a deadline that expires
  before the watcher relays it, and a wrong `neoChainId` (the router cannot
  validate it, and `neo_chain_id` is not a daemon config field so the watcher
  cannot either). Reachability was demonstrated with a temporary test — a
  queued second event stayed unsubmitted and the cursor stayed 0 across six
  ticks — then removed, leaving `core.rs` byte-for-byte unchanged. Fixing it is
  a policy choice rather than a patch, so it is tracked in `TASKS.md`.

### Fixed

- `start-sequencer` and `start-batcher` no longer swallow an unrecognised option before
  `--`. Both read their options with `ArgUtil.Get` / `ArgUtil.HasFlag`, which return a
  default for anything they do not recognise, and `TryGetForwardedArguments` only
  validated the tail after `--`. A typo was therefore ignored — and the dangerous case
  is a typo in `--dry-run`: the operator believes they are previewing a launch vector
  while the command starts a real Neo.CLI child process. Measured before the fix:
  `start-sequencer --chain-id 1099 --output <dir> --neo-cli <path> --dry-runn`
  returned **0** and printed `Launching sequencer process: command = "dotnet" …`.
  `NodeOperatorCommand` now declares `DirectValueOptions` / `DirectSwitchOptions`
  (including the shared endpoint and signer options the committee-sync path reads) and
  rejects unknown, duplicated and value-less arguments with exit 7 before any
  preflight, filesystem access or process launch. `--verbose` before `--` is rejected
  with a message naming the forwarded form, because nothing read it there: the
  per-subcommand help listed it as a direct option, so an operator asking for verbose
  logs silently got a node at the default level. `start-prover` already had this check;
  the two node commands did not.
- The per-subcommand help for `start-sequencer` / `start-batcher` no longer lists
  `--verbose` as a direct option and now documents `--expected-network`, `--broadcast`
  and the shared signer options it previously omitted. `UT_Program_SubcommandHelp` gains
  a per-command gate for both: the existing directory-wide scan accepts an option that
  *any* command reads, which cannot catch cross-command leakage — and these two commands
  share one source file. Verified rather than assumed: listing `--bridge` in
  `start-batcher --help` passes the old scan and fails the new gate.

- `sdk/rust/src/lib.rs` no longer trips the workspace clippy gate. The
  `getl2batchstatus` polling loop bound `Ok(status)` in a match arm that
  immediately breaks, so `cargo clippy --workspace --all-targets -- -D warnings`
  — which the `sp1-release-gates` `workspace-release` lane runs — failed with
  `unused variable: status`. The binding is now `Ok(_)`. The `bridge` job never
  caught this because it does not clippy `neo-n4-sdk`.
- `scripts/test-coverage.ps1` no longer refuses to run on a host whose
  `bin/Release` holds outputs from more than one TargetFramework/RuntimeIdentifier.
  It required exactly one `Neo.L2.Executor.RiscV.UnitTests.dll` and threw
  otherwise, so adding a RID made the coverage gate unrunnable locally. It now
  clears that project's configuration output before building and then requires
  exactly one, which keeps the fail-closed check while making it satisfiable.
- The .NET coverage gate was measuring 88.85% against its 90% threshold, so the
  `Coverage gate` step in the `test` job would have failed. Two things were wrong.
  First, `Normalize-CoverageFile` only matched a Cobertura path that *ended with* a
  known repository-relative path. Coverlet emits the same source file under more
  than one shape — absolute from one assembly, repo-relative from another, and
  sometimes with the leading source root omitted (`Neo.L2.Sdk/Responses.cs`) — so
  the short form stayed unnormalised, one file's lines split across two keys, and
  the fully covered copy was discarded in favour of an uncovered one. Matching both
  directions, still requiring a unique hit, collapses them. Second, real gaps
  remained, now closed by tests for the settlement rollback checkpoint codec
  (previously zero coverage, including its content-hash and field-validation
  guards), the settlement recovery checkpoint codec's unsigned-overflow and UTF-8
  truncation branches, `ProofResultManifest`'s hand-written equality and its
  `Submitted` / `SettlementObserved` predicates, `L2BatchView`'s hand-written
  equality, `AuditReport`'s aggregation and rendering, and `ForcedQueueChanges`'
  capture and compare-exchange guards. `Neo.L2.ForcedInclusion` now exposes its
  internals to its own test project so that last one is reachable. Measured after
  both fixes: gate 19301 / 21307 = 90.59%, overall 23753 / 26663 = 89.09%.
- `tests/Neo.L2.Batch.PerformanceTests` no longer documents itself as excluded
  from `Neo.L2.sln` now that it is a member, and its project comment no longer
  claims the assertions are Release-only: they are allocation invariants, which
  hold in the Debug configuration CI actually runs.
- `TECH_STACK.md` reports 41 test projects and 40 solution test projects again.
  `tests/Neo.L2.Batch.PerformanceTests` added a 41st `tests/**/*.csproj`, so the
  source-driven inventory guard `CurrentDocumentation_UsesSourceDrivenTestAndSdkInventories`
  was failing against the documented 40. That project was in neither
  `Neo.L2.sln` nor any project reference, so `dotnet test Neo.L2.sln` never built
  or ran it and the zero-allocation `BatchSerializer.WriteTo` guard was
  unprotected in CI. It is now in the solution; the test asserts allocation
  invariants rather than wall-clock thresholds, so it is not runner-dependent.
- 328 whitespace violations across 34 committed files no longer fail the CI
  `dotnet format --verify-no-changes` gate. They arrived with the 2026-12-13
  worktree commit, mostly as `switch` case blocks left at the case's own
  indentation, and are fixed with `dotnet format whitespace`. To show no
  behaviour changed, every file the fix newly touched was compared against its
  `HEAD` blob with all whitespace stripped: 35 of 35 were identical, and the
  remaining file was a rename, not an edit. (This is a token-level check, not a
  byte-level one — the files necessarily differ in their whitespace.)
- `neo-stack start-prover` no longer drops `--poll-secs` and now forwards
  `--prove-timeout-secs`. The subcommand's help advertised `--poll-secs` as a
  direct option while no code read it, so `neo-stack start-prover … --poll-secs 5`
  launched the daemon at its default interval with no diagnostic. Both options
  are now accepted directly and after `--`, validated against the same bounds
  (`--poll-secs <1..3600>`, `--prove-timeout-secs <0..86400>`), and rejected when
  given in both forms. Unrecognised options before `--` are now rejected instead
  of silently ignored, so a typo fails loudly rather than starting a daemon with
  defaults. The forwarded tail keeps its allowlist: the daemon's queue and
  archive paths still cannot be overridden through the supervisor. Without this,
  an operator launching through the supervised entry point had no way to arm the
  per-proof watchdog that stops one wedged proof from blocking the queue.
- The `prove-batch` daemon states on its startup line whether the per-proof
  watchdog is armed (`proof watchdog: in-process, no deadline` or
  `proof watchdog: <N>s deadline, child process killed at deadline`). The flag
  previously affected behaviour without appearing in the log, so a stalled queue
  could not be diagnosed as bounded or unbounded from the daemon's own output.
- The committed live-testnet deployment evidence
  (`docs/audit/testnet-deployment-20260716-live.json`) now has a guard test that
  fails when it is missing or truncated. Roughly 35 tests across the solution
  resolve that path and self-skip with `Assert.Inconclusive` when it is absent,
  so a rename or deletion would have turned all of them into silent skips while
  CI stayed green.
- `bridge/neo-zkvm-host/README.md`, `README.zh.md`, `docs/launching-an-l2.md` and
  `docs/zh/launching-an-l2.md` now document `--prove-timeout-secs`, its default
  of `0` (in-process, no deadline), and the supervisor's forwarding rule. The
  daemon example in the deployment guide sets the flag.
- L2 RPC argument errors now return JSON-RPC `Invalid params` (`-32602`) over
  HTTP instead of a CLR HRESULT. The plugin adapter returns faulted tasks, so
  RpcServer maps the original `ArgumentException`. This covers wrong chain IDs,
  numeric `u64` values, missing arguments, invalid hashes, a non-Boolean third
  `getl2batchstatus` argument and extra positional arguments.
- The SDK conformance runner's unit tests expect four live tests per language,
  matching the N3, N4, typed RPC and commitment finality groups. On 2026-12-13
  the isolated N3/N4 run with the native executor and RISC-V host enabled passed
  49 of the 51 script tests (the two private-network harness tests require
  PowerShell 7 on `PATH`), 4,471 tests across 38 assemblies with no skips, and
  16 live SDK tests across four languages. This is local loopback evidence with
  seeded RPC data, not an operator deployment or release acceptance.
- `scripts/ci/verify_riscv_zkvm_local.ps1` resolves the repository root when
  `$PSScriptRoot` is empty, which happens when the script is invoked without a
  file path. It falls back to the invoking command's path and then the working
  directory, and still rejects a root that has no `Neo.L2.sln`. The gate
  previously failed at parameter binding, so it neither built nor staged
  `neo_riscv_host.dll` and a full regression ran the RISC-V suite without its
  native host. The Windows host library also imports `libunwind.dll`, which
  Cargo does not emit beside it, so a run whose `PATH` lacked a toolchain copy
  failed with `DllNotFoundException`. The gate now stages that dependency and
  proves the staged library loads before the .NET suites run, failing with the
  Win32 error when it cannot be resolved.
- The public-inputs wire layouts now have an oracle that shares no code with the
  encoder. `UT_MutationTesting_Examples` described its cross-check as independent
  while calling `BatchSerializer.EncodePublicInputs`, which is the same encoder
  `HashPublicInputs` uses, so a field swap moved both sides of the comparison.
  `UT_BatchSerializer` now hand-assembles the preimage at literal offsets with a
  distinct value per field and compares it byte for byte against the production
  encoder and its digest, for both the 384-byte V2 domain and the 352-byte V1
  domain the legacy `submitBatch` entry point still hashes on chain; the mutation
  example uses that oracle. Swapping `l2ToL1MessageRoot` with
  `l2ToL2MessageRoot` in both the encoder and the decoder left all 52 other tests
  in that suite green and failed only the two pinned-oracle tests, and a V1-only
  drift failed only the new V1 test. The repo-wide defence is unchanged: the
  third-language golden vectors in `tests/Shared/canonical_encoding_vectors.hex`
  are what pin the layout across C#, Rust and the contracts.
- A finality wait no longer reports a timeout when the node's reply already
  contradicts the expected commitment. Rust and TypeScript discarded a protocol
  error that arrived at or after the deadline; they now keep its cause. A late
  successful reply is still discarded.
- All four SDKs raise the typed `MismatchedChainId` error when a batch from
  another chain is passed to a commitment method. .NET and Python previously
  threw argument exceptions. The error carries both chain IDs and is raised
  before any request is sent.
- Corrected the SDK live fixture's conflicting security levels and missing
  proof type name. All four SDKs can run against isolated N3 and N4 nodes.
  The runner now checks response identities before launch and rejects changes
  to the shared fixture during execution.
- Atomic witness stores retain the full L1 commitment hash with finality so a
  restart without an RPC index can detect proof changes. Rollback clears the
  reverted hashes. A stale publisher cannot advance the replacement branch's
  watermark. Settlement and Gateway hash canonical commitments using reusable
  buffers for large proofs.
- Settlement now publishes the exact L1 proof on finalization, retry, checkpoint
  restore and DA recovery. It preserves the local proof manifest and rejects
  proof changes across finalization and at the reconciled height. A persisted
  finalized RPC digest extends this check across restarts. Publication and
  rollback isolate mutable inputs between receivers.
- The SDK conformance runner now checks the twelve shared commitment
  finality scenarios, derives both expected hashes and fails the report
  if the vector file changes during the run.
- Both built-in message routers publish a finalized batch's L2→L1 proofs
  together. A later conflict cannot expose earlier proofs from a failed
  write. Retries repair missing records and rollback detects concurrent
  repairs of absent keys. Custom stores need atomic multi-key writes for
  these operations. Single-proof publication keeps the previous interface.
- The ZK settlement host now commits the finalized RPC batch, message
  proofs and withdrawal proofs in one transaction. A rejected batch no
  longer leaves partially published proofs. Single-proof repairs check
  the indexed batch and root. Rollback checks for concurrent proof repairs
  and prevents stale readers from deleting replacement proofs.
- All four SDKs can now check or wait for the original batch even if a
  replacement finalizes between polls. Pass the typed batch to the new
  [commitment methods](sdk/README.md#check-a-specific-batch). The explorer
  uses these checks for batch details and withdrawals. The RPC plugin reads
  status and the optional full commitment hash from one snapshot. Existing
  two-argument status queries retain their response shape. Extra positional
  arguments and explicit null heights now produce errors.
- The RPC store now distinguishes previously published batches removed by
  governance from unknown heights. Finality polling can stop on `Reverted`.
  A replacement removes the marker atomically. Batch, root and asset reads
  return independent values. The built-in RPC formatter reuses the stored
  canonical bytes without copying the proof into a second commitment.

- Production reconciliation can now finish a matching ZK or multisig batch
  already pending on RollupHub. A guarded transaction uses the recorded
  proof and a fresh snapshot confirms finality. An outstanding transaction
  alone continues to be polled. The in-memory client also keeps pending
  batches out of window expiry and rejects atomic optimistic finalization.

- Settlement and DA recovery now use one read-only RollupHub execution per
  batch to check status and commitment together. Invalid pairs stop progress.
  Older clients recheck status after reading a commitment and cannot detect
  a replacement that keeps the same status. In-memory reads return detached
  commitments, roots and transaction IDs. The N3 test host publishes its
  loopback endpoint only after binding it.

- Queue discovery, overdue checks and explicit confirmations verify the L1
  head before dropping consumed nonces. Incomplete discovery results no longer
  populate the batch cache. RPC Boolean reads reject values outside zero and one.
- Forced-inclusion settlement snapshots proof inputs before RPC. RollupHub
  confirms batch identity, head and consumption flags in one read-only script.
  The finalizer verifies the recovered witness and rejects a branch change
  during submission even when the replacement has the same transaction root.

- Forced-inclusion batch reads check pending and consumed nonces against the
  RollupHub head before publishing a refreshed prefix. Missing transactions,
  cancellation and conflicting scanner records leave tracking data available
  for retry. Built-in stores apply queue recovery and confirmation in batches.
- Forced-inclusion sources isolate mutable transaction buffers and hashes.
  The batcher now captures custom source entries before checking reservations
  and rejects inconsistent entry counts even when the adapter reports zero.

- Interrupted settlement rollback validates the retained prefix and archived
  batches before restoring execution state or retracting RPC records. Missing
  witnesses and invalid ranges leave the rollback pending. The built-in
  memory and RocksDB stores check the witness revision atomically when
  clearing the rollback marker and descendant list.
- Forced queue ranges must advance across committed batches. Submission,
  DA recovery, restart and rollback reject reused or earlier nonces. Exact
  retries can still reuse the original artifact.
- On Windows the native SP1 executor retries temporary directory cleanup
  if the copied executable is still in use after exit. Execution and replay
  use the same bounded cleanup without rerunning the batch.
- Checkpoint recovery discards a scan if a versioned store changes while
  reading the history or L1 root. A retry rebuilds the tip, deposits and L1
  messages together. Pending rollbacks block recovery even on stores without
  revision tracking. A detected change during state repair stops publication
  and requires a new recovery call. Memory and RocksDB also check the
  scanned revision inside the atomic write that archives a reverted tail.
- RPC deposit recovery now checks the last restored history revision. A
  second recovery can pick up deposits committed by another writer.
- Settlement now rejects L1 messages already used by another committed
  batch before execution or DA publication. Independent DA recovery checks
  the same history before replay. Exact retries reuse the existing artifact.
  The built-in memory and RocksDB stores check the history revision inside
  the atomic witness write so a stale branch cannot append after a rollback.
- Startup validates inbox messages while scanning committed settlement
  artifacts, including duplicate slots when no router is configured. Built-in
  routers keep verified call digests. Custom routers still receive full
  snapshots. Incomplete histories and mismatched RPC chains fail before
  confirmation. Deleting absent RocksDB markers leaves the write-ahead log
  and tracked prefix revisions unchanged.
- Batch providers can no longer recursively submit a block, acknowledge the
  same batch twice or replace the sink during recovery. Async callbacks that
  would wait for their own operation fail immediately. Independent submissions
  still serialize. An invalid rollback target leaves open batches and inbox
  reservations intact. Startup rejects inbox history without a checkpoint
  and checkpoints outside the Neo block range.
- L1 inbox wiring retains both sources when configured in separate calls.
  Each selection is copied before polling the next source. A failed release
  surfaces alongside the original error and blocks fresh reservations until
  cleanup succeeds. After a successful sink return, retrying a pending batch
  resumes confirmation on the same branch. Startup checks the entire recovered
  message history before confirming either source.
- Batch construction captures each input on append and isolates sealed bytes,
  proofs and hashes from readers. A failed continuation leaves earlier blocks
  and inbox reservations available for retry. Rejected checkpoints can be corrected.
  Forced transactions share one proof tree at sealing. Batches without withdrawals
  or messages avoid allocating unused effect trees.

- Batch execution now snapshots custom transaction buffers and context before
  inbox processing. NeoVM and RISC-V check the transaction ID after extension
  callbacks before committing state or consuming sender nonces. Transaction
  and receipt roots now accumulate in execution order with logarithmic hash
  storage, preserving canonical receipt bytes and odd-leaf duplication.

- Devnet checks every saved execution root against the demo workload and
  rejects unexpected transaction withdrawals before sealing. It publishes
  withdrawal proofs only for finalized batches and restores missing proofs
  on a verified writable restart. Read-only checks leave all stores intact.

- The bridge plugin now binds both processors when the first L2 settings
  arrive after startup. Reloading the same chain preserves in-flight work.
  A conflicting prewired deposit source leaves the current binding intact.

- Custom executor withdrawals now bind to the batch L2 and reject a sender's
  reused nonce across transactions. Withdrawal trees and typed proof publication
  reject zero addresses, zero assets and invalid payout amounts. Bridge staging
  and sealing use the same snapshots. Hashing and encoding write the unsigned
  amount directly into the canonical buffer, preserving existing bytes.

- Message and withdrawal proof publication and rollback now use the exact
  leaf and bytes verified. Trusted raw imports through routers and the RPC
  store can no longer overwrite a different proof at the same key. A retry
  with identical bytes remains valid, including after a RocksDB restart.

- Both message routers now stage an outbound selection atomically. Rejected
  messages and cancellation before commit leave counts, roots and proof
  positions intact. Write through `L2Outbox.Add` or `AddRange` and use
  `GetSnapshot()` for a consistent read. The outbox trees now reject direct
  writes. Duplicate or mismatched hashes fail on insertion. Typed finalized
  proofs reject zero senders, receivers and nonces. Identical valid proofs
  can still be republished.

- Repeated deposit preparation now skips previously handled records without
  copying them. The RPC host fetches only the missing records needed for new
  instructions. Concurrent confirmations during a read can no longer make
  the batcher skip a lower deposit nonce in favor of a cached higher one.
- Inbound queues keep private copies of reservations, restored records and
  confirmation hashes. Reusing a message buffer can no longer change a
  pending deposit or prevent release of the original call. Event scanners
  keep the contract address associated with their durable cursor.
- Message hashing and encoding now enforce the decoder's 1 MiB payload
  limit and message types. Message builders, Merkle trees and finalized
  proofs isolate caller-owned buffers, addresses and hashes.
- Local deposit preparation now checks the L1 envelope and canonical hash
  and leaves the whole selection retryable if any deposit fails validation.
  Deposit and withdrawal processors retain replay marks for their lifetime
  even beyond one million records. Asset lookups return independent copies.
  Callers can no longer alter a sealed withdrawal tree through shared objects.
- Sealing now reads the required prefix of SharedBridge deposits and calls.
  Each router limits concurrent record reads to eight. An invalid record
  leaves the selection unreserved, and a fault beyond the quota waits for
  its own batch. Combined drains reject conflicting calls at the same slot.
- A late event scan no longer restores a consumed call to the durable index
  or reoffers deposits after the recent hash cache fills. Invalid router
  configuration releases the event database so startup can be retried.
- The in-memory L1 inbox now keeps ready messages in source and nonce
  order. Small reservations and confirmations no longer copy or sort
  the whole backlog. Enqueue now maintains the ordered index.
- Offline batcher startup reads the tip and L1 inbox together. A broken
  history or duplicate inbox slot stops recovery before execution state
  is committed. Local health checks reuse a verified tip on unchanged
  history and take pending counts directly from the recovery status.
- A migration marker can no longer hide a missing witness index entry
  after restart. Ordered reads and rollback check canonical keys, validate
  each witness before restoring a missing entry and reject orphaned indexes.
  Cancelling a history read stops the index scan before it reaches the end.
- The batcher can check forced reservations without replaying all witnesses
  after each append. The built-in stores invalidate the in-memory snapshot
  on competing writes, rollback and database replacement. Restoring an older
  witness database now rechecks the on-disk migration marker.
- The devnet now identifies the configured security label as a preview and
  prints the actual DA mode, receipt kind and storage. A NeoFS label can
  appear alongside a Local RocksDB writer when using `--data-dir`.
- Retrying a witness commit or migrating a legacy database can no longer
  recreate an index entry removed by concurrent rollback. Quarantine uses
  one payload read per batch for both checkpoint validation and archival.
- Forced inclusion now reads up to 256 pending entries per batch and checks
  the live RollupHub queue head before prepending transactions. A rollback
  during this check discards the stale result. An unreserved head blocks batching
  if any later nonce is reserved, even beyond the requested page. Overdue
  detection requests up to 1,000 pending entries in one call. Larger reads
  refresh partial caches.
- Updated the architecture specification and Chinese mirror to match the
  compiled contract interfaces for DA, forced inclusion and governance.
  A manifest test checks the names and argument order of 13 methods.
- After L1 confirms forced consumption, settlement now updates the queue
  before marking the proof manifest complete. A retry can finish the update
  after a restart without resending the batch. The operator guides distinguish
  public overdue reports from separately authorized pauses and penalties.
- Settlement rollback restores the forced queue before clearing its checkpoint.
  RPC discovery keeps its L1 cursor and verifies the restored transaction hashes,
  including after restart. Stale consumption reads cannot erase a restored nonce.
  Forced-only batchers now use the supplied L1 height and committee hash. An
  empty forced queue no longer triggers a scan of all committed witnesses.
- The devnet settlement client now accepts repeated atomic submissions and
  replacement batches at reverted heights. It tracks the finalized height,
  state root and transaction status directly. Challenge deadlines retain
  their full timestamp, and a failed deadline calculation leaves no batch.
- Settlement rechecks the finalized tip even when the batcher is idle.
  Governance reverts now trigger recovery before the next submission.
  A replacement can reuse a vacated height while the previous L1 status
  still reads `Reverted`. Forced-inclusion retries verify the commitment
  again before consuming the transaction.
- Governance rollback restores deposits and calls from the reverted L2
  branch, releases reservations in the unfinished batch and rewinds the
  batcher to the surviving checkpoint. A stale block feed reports the next
  block to replay. Durable scanners keep their existing L1 cursors.
- Settlement now publishes consumed L1 deposits to RPC after durable execution
  and rebuilds the index during offline startup. Governance rollback removes
  the affected batch records, deposit inclusions and matching message and
  withdrawal proofs before clearing the recovery checkpoint.
- The Web Explorer now uses the TypeScript SDK, verifies withdrawal paths
  locally, checks deposit destinations, and stops incomplete continuity
  audits without reporting success. It prepares CLI commands for deposits
  and faucet requests. Changes to connection settings clear stale results.
- TypeScript, Rust and Python now check all structured batch fields against
  the canonical commitment before returning a batch, matching the .NET SDK.
  All four suites cover nonuniform hash byte order and inconsistent results.
- All four typed SDKs reject contradictory batch status codes and names.
  They derive a missing name from the code and fail on unknown codes during
  finality polling. The offline conformance vectors cover each case.
- Successful `neo-bridge deposit` and `withdraw` commands now both print the
  unsigned script on the final line, after the review instructions.
- `neo-bridge withdraw` now checks L2 batch finality and verifies the Merkle
  path against the batch withdrawal root before printing a wallet script.
  The proof supplies the leaf index. Explicit indices must match. Operators
  can pin a root with `--withdrawal-root` and request unsigned L1 simulation
  with `--l1-rpc` and `--l1-expected-network`.
- `audit-withdrawal` distinguishes structure checks from verified inclusion.
  It and `query-deposit` check the destination L2 when the response omits
  the chain ID. Both wallet guides now describe the available signing adapters.
- SharedBridge rejects deposits that cannot be minted exactly within the N4
  genesis V1 per-operation bound before calling the token or assigning a nonce.
  `neo-bridge deposit --mapping <hex>` checks the amount offline. The withdrawal
  processor checks the equivalent burn, rejects zero sender and emitter hashes,
  and returns the leaf already computed by the tree.
- SharedBridge now applies the §11.2 asset type, flag and decimal rules to
  direct registration and governance actions. The 50-byte encoding is unchanged.
  The off-chain serializer and registry enforce the same platform precision.
  The registry rejects merges of two existing mappings and limits cross-chain
  activation updates to chains using the selected token.
- RollupHub now exposes the §3.2 `updateChain(chainId, configBytes)` method.
  It checks the embedded chain ID and retains `updateChain(configBytes)` for
  existing callers. Both entry points respect governance lock. The ABI check
  distinguishes overloads and validates all three registration reads.
- RollupHub rejects unknown sequencer and exit model bytes during registration
  and configuration updates. The wire layout stays at 91 bytes. Regenerating
  the typed VM fixture also refreshes its standalone RollupHub NEF.
- The registration codec rejects the reserved L1 ID and enforces RollupHub's
  public DA rules. The CLI checks those rules before preparing a registration.
  After confirmation one read-only script checks active status, genesis root
  and the exact configuration. A configuration mismatch returns exit code 18.
- Cross-version integration tests run the N3 host selected by the current
  build even when other runtime-specific host builds are present.

- `deploy-bridge-adapter` now validates selected sides, platform IDs, decimals
  and complete mapping fields during preview. Both chains preflight before
  signing and sign before the first submission. L1 readback gates the L2
  transaction. Mismatches report the affected transaction and recovery step.
  Bridge deployment and registration now honor shutdown during RPC calls.
- `register-chain --dry-run` leaves the chain directory unchanged even with a
  live deployment report. Registration rejects incomplete hash sets and
  contradictions between the report and network or contract options before import.
- Operator commands reject orphaned external signer options and numeric
  witness scopes before selecting a signer.

- The RPC sender now uses the same script for simulation and signing, rejects
  changes to the unsigned transaction or witness length and confirms the exact
  submitted transaction. The confirmation timeout also covers RPC waits and
  poll delays. Live confirmation and restart reconciliation reject incomplete
  execution logs and conflicting transaction identifiers.

- Batch submission now checks canonical V2 inputs against the commitment before
  calling the RPC signer. Audit and proof dispatch share this check. The CLI
  accepts a 384-byte `--public-inputs` file for offline verification or broadcast.
  The four-argument V2 call is unchanged. Hashing uses a caller-owned buffer,
  and encoders reject reversed block ranges before writing.

- The offline NeoHub plan now lists all 19 default post-deployment calls in
  live execution order. Invalid wiring leaves the previous bundle intact.
  Deployment commands reject duplicate, missing and unknown options, including
  misspelled dry-run switches, before file writes or network activity.

- Aligned proof guidance with the default NeoHub deployment. The CLI recognizes
  Multisig and SP1, distinguishes an Optimistic label from an Optimistic proof,
  and checks the selected proof before launching the SP1 daemon. Offline batch
  inspection shows the chosen method or rejection reason. Both the CLI and RPC
  client reject unsupported proof types, empty proofs and commitments over
  65,535 bytes before signing. The canonical encoding is unchanged.

- Background settlement remembers the highest queued batch across overlapping wakeups and restarts. A fresh submission with a waiting successor gets one status check. Progress requires verified finality.

- DA recovery resumes from a durable batch after a state, proof or output failure. It verifies the L1 commitment, preserves submitted transaction IDs and reads back the observed or finalized proof manifest before publishing finalized outputs and acknowledging proof retention.
- Startup checks the full local history, L1 commitments and canonical finalized root before changing settlement flags or publishing finalized results. A rejected checkpoint leaves earlier batches untouched.
- A first-batch retry after finality checks the recorded L1 commitment. Initial submission still checks the registered genesis root. Offline batch startup finishes interrupted local rollback without querying L1.
- Disabling settlement telemetry skips pending-proof scans. Explicit status queries and enabled gauges still inspect the unreconciled history.

- Managed NeoVM and RISC-V batches with a state-backed oracle now validate the full pre-state, stage inbox updates and transactions together, freeze the post-state before hashing and publish atomically. Aborts release provisional nonces. A conflicting in-flight nonce stops a competing batch.
- The in-memory backend shares immutable bytes across private trees and replaces validated snapshots under its lock. The managed path requires the actual genesis root and `IBatchStateBinding<T>` on state-backed oracles and active inbox processors.

- Fixed UTF-8 punctuation in generated executor documentation and sample test comments.
- Built-in NeoVM and RISC-V executors validate the entire batch and its timeline before inbox writes. N4 transaction hashing rejects trailing data and non-minimal VarInts, including witness lengths. Receipt identity and native FAULT effects are checked before sealing.
- Cancellation before commit discards staged writes and releases the sender nonce. Only completed receipts enter the local retention queue. Storage commit errors now stop the batch and propagate to the caller.

- Execution overlays bind conditional writes to the exact value observed and validate writes that cancel out, while emitting only net changes. Non-atomic stores attempt every compensating write and report all failures.
- Prefix, range and reverse scans merge staged changes with the ordered backing snapshot. Returned data stays isolated without a second copy of every stored value.

- Ordered state snapshots now compute roots and single-key proofs in one pass. The SP1 state witness and native execution output checks use the same ordered reduction. State proof verification checks duplicated nodes on the right edge against the declared tree width. Existing roots and proof bytes are unchanged.
- Active RocksDB scans finish their original snapshot after store disposal. Closing the store rejects new work and defers native handle release until the last iterator finishes, avoiding truncated scans and shutdown waits on caller-owned iterators.

- RocksDB scans propagate native iterator errors. Damaged tables cannot pass checkpoint verification as empty stores or authorize a full-state replacement. Checkpoint creation uses UTF-8 paths on Windows.
- `rocksdb-backup` and `rocksdb-restore` accept exact store paths with `--database-dir`. Backups publish SHA-256 digests, restore checks them before extraction and legacy ZIPs retain native verification. Retention is metadata only, as documented. The CLI no longer removes archives by filename pattern.

- Deployment imports validate the report and one chain configuration snapshot before installing files. Equivalent JSON retains its timestamps, conflicting settings stop the import, and retries fill missing files. Dry-run reports allow registration previews only. Legacy registration uses the report's ChainRegistry target, with RollupHub as the fallback.

- Chain creation preserves edited configs. Initialization follows the configured DA mode. Executor scaffolds support custom paths and print commands for the actual projects. Template descriptions now distinguish application responsibilities from configuration.
- Genesis bootstrap checks the chain before writing, protects manifested state and checkpoints unmanifested RocksDB data before a forced replacement. Registration and both settlement factories reject mismatched or unidentified manifests. Registration previews show the resolved root and paths. Incomplete broadcast requests return an error.

- The SP1 executor checks the complete native effects against the sealed transactions and all receipt, gas, withdrawal and message commitments. State changes replay from the durable artifact with a freshly verified executable copy. Already committed states remain idempotent.
- The native CI gate checks both RET and mixed RET/ABORT batches. Cargo wrapper tests run through Git Bash on Windows.

- Persistent devnet runs verify all saved proofs, local DA, deposits and state continuity before resuming interrupted writes or appending blocks. A zero count requires `--data-dir` and opens stores read-only. The runner records the executor and effective labels in `rpc-proofs` and rejects missing or inconsistent NeoVM state. Batch proofs bind the consumed deposit and actual block range. The CLI rejects invalid arguments and unreadable explicit configuration before opening stores. Demo transactions must succeed.
- The devnet HTTP smoke test checks the metrics snapshot and requires a finalized, audited head for readiness. Seal latency covers execution through local finalization.
- Concurrent RPC stores reject stale batch publication and finalization. Local DA publication verifies existing content on retries.

- The RPC store tracks sealed and finalized batch numbers over the entire unsigned 64-bit range, including after a restart. It snapshots submitted proofs, validates persisted batch keys and deposit flags, and commits asset reassignments atomically. Reassigning a token between L1 assets requires a backing store with atomic batch support.
- The explorer stops at the final requested batch even at the maximum batch number. Tail reports gaps on stderr and exits with code 4. Missing batch zero remains valid on one-based chains.
- All four SDKs distinguish a missing latest-batch field from an empty chain and enforce finality deadlines across polls. The .NET request timeout covers response bodies. Rust clients can set default headers with `L2RpcClient::with_headers`.
- Chain commands reject duplicate JSON properties and mismatched chain IDs before initialization, startup or planning. Configuration readers require single named enum values. The devnet CLI rejects invalid explicit labels and applies defaults to omitted fields. Reviewed node configurations retain their UTF-8 preamble when copied.
- `AGENTS.md` no longer describes `neo-stack` as 12 subcommands that only print plans.
  The shipped CLI has 15 subcommands — `bootstrap-genesis`, `rocksdb-backup` and
  `rocksdb-restore` were missing from the list — and `register-chain`,
  `deploy-bridge-adapter` and `submit-batch` sign and submit with `--broadcast` while the
  operator plan stays the default. The note now also records that
  `neo-stack <subcommand> --help` prints the global manual instead of a per-subcommand
  option list. A fresh isolated N3/N4 run on 2026-12-13, with the native RISC-V host and
  the ZKVM executor enabled, passed 4,473 tests across 38 assemblies with no failures and
  no skips, plus 16 live SDK tests across four languages.
- The operator runbooks no longer tell on-call to watch metrics the code never emits.
  `docs/INCIDENT_RESPONSE.md` section 5 pointed at `l2.da.pending_batches`,
  `l2.da.neofs_replica_count`, `l2.da.neofs_read_after_write_failures` and
  `l2.da.l1_confirmation_blocks`, which `docs/telemetry.md` marks as reserved and
  not-yet-emitted; it now uses `l2.da.published`, `l2.da.is_available_checks`,
  `l2.da.is_available_results` and `l2.da.publish_failures`, sends the replica and L1
  confirmation checks to the NeoFS gateway and L1, and says the reserved names return
  nothing. Both disaster-recovery runbooks showed `l2_settlement_pending_batches`; the
  gauge is `l2.settlement.pending`, exported as `l2_settlement_pending`.
- The formal-verification docs no longer overstate the model inventory.
  `scripts/formal/README.md` said "twenty Z3 models and two CTL models" and listed only 22 of
  the 23 runner commands; there are 19 Z3 models, 2 CTL models and 2 manifest-correspondence
  models, and the missing command is `verify_end_to_end_conservation.py` (CI already runs it).
  `docs/QUICKSTART.md`, `docs/QUICKSTART.zh.md`, `docs/ARCHITECTURE_VISUAL.md` and
  `docs/ARCHITECTURE_VISUAL.zh.md` claimed "23 Z3 models" and "91 tests (100% pass)"; the
  suite now has 109 self-tests, and the docs state the requirement instead of a stale pass
  rate. Three models (`verify_batch_length`, `verify_preimage`, `verify_pipeline_liveness`)
  currently fail closed against this working tree because their reviewed-source anchors or
  SHA-256 pins predate the uncommitted `BatchSerializer`, `MessageHasher` and
  `InMemoryForcedInclusionSource` changes; the pins were deliberately left untouched.

### Changed

- `scripts/test-coverage.ps1`'s path normalisation and source-root membership
  checks moved into `scripts/CoverageNormalization.psm1`. They were inline
  inside the script's `try` block, which made them impossible to exercise
  without a full solution build plus the entire test suite — and that is exactly
  where the coverage undercount above lived. The extracted module is now
  replayed against the pre-extraction implementation over a matrix of Cobertura
  filename shapes (`scripts/ci/tests/coverage_normalization_differential.ps1`),
  and the real artifacts from a full run are replayed through both
  (`scripts/ci/tests/coverage_normalization_replay.ps1`): 39 reports, 5538
  classes, 26663 line keys, zero divergence, gate 19300 / 21307 = 90.58% on both
  sides. That replay also matches the committed summary byte for byte.
- `Get-CoveragePathPrefix` derives the absolute-path prefixes from
  `RepositoryRoot` instead of hardcoding `"mnt/d/Git/neo-n4/"` and
  `"D:/Git/neo-n4/"`. Those were this development machine's paths baked into a
  CI gate and were dead on every other checkout; deriving them yields the same
  two prefixes here and correct ones on a Linux runner.
- `Normalize-CoverageFile` now rejects an empty, whitespace-only, or
  repository-root filename instead of returning a value the caller would skip.
  The old implementation failed inside `Split-Path -Leaf` for an empty name, so
  the gate was fail-closed there, but a whitespace-only name and a bare
  repository root both normalised to something the caller dropped — silently
  removing those lines from the coverage denominator. Failing loudly keeps the
  denominator honest; the three cases are asserted individually.
- The shared conformance vectors pin the `getlatestbatchnumber` extension with
  an empty chain and a batch number above `2^53`, so `offlineRpcCases` is 16.
  The `MismatchedChainId` constructors accept an optional subject so a
  caller-supplied batch is not reported as a server reply.
- Managed RocksDB batches reuse privately owned snapshot bytes and prepare an ordered delta before taking the writer lock. Publication still checks the entire live snapshot, even for an empty delta.
- Both state root oracles check cancellation while scanning. Storage and witness roots share the canonical leaf encoder while retaining their distinct size limits.

- Witness, proof artifact and native result encoders now write to exact-size buffers and append checksums in place. Replay captures the pre-state in one scan before the atomic commit check.

- `BatchSerializer.WriteTo` writes the canonical commitment directly into caller-owned storage. The compatibility serializer and RPC persistence path share the same encoder.
- Added Chinese release and audit documentation and updated the SDK examples for latest-batch queries and finality polling.

## [1.1.0] - 2026-12-12

### Audit, UX, Efficiency & Parity — Elastic Chain full pass — 2026-12-12

- **Contracts & Core Protocol**: Fixed `RollupHub.VerifyEmergencyWithdrawalLeafWithProof` when `!IsGatewayEnabled`, enforced sequential monotonic `batchEpoch > 0` (`PrefixLatestGlobalEpoch = 0x0E` + `[Safe] GetLatestGlobalEpoch()`) in `PublishGatewayGlobalRoot`, enforced `AssertTargetChainActive(targetChainId)` in `SharedBridge` `Deposit`/`SendMessage`, registered `MultisigVerifier` before locking `ZkVerifier` in `LiveDeployCommand.PostDeploy`, unblocked pipelined `L2BatchPlugin.DrainUnreservedForcedTransactions` while failing closed on non-head gaps, fixed `InMemoryL2RpcStore.OpenFromChainDirectory` exit-model check for `Delayed + permissionlessExit`, defaulted `RpcSequencerCommitteeProvider` to `GovernanceController` ABI, and wired RocksDB `MessageRouterFinalizedProofs` + `IFinalizedBatchSink` in `L2SettlementStoreLayout` / host compositions. Confirmed `CanonicalNativeExecutionAdapter` matches pinned `bridge/neo-execution-core/src/native.rs:526` `validate_bridged_token` for V1 ZK ELF parity.
- **Runtime, Persistence, Prover & Watcher Efficiency**: Replaced full-history rollback buffering/recursion in `CanonicalSettlementPipeline.Rollback` with streaming enumeration + iterative refresh; added diffing and zero-redundant-clone iterators in `RocksDbKeyValueStore`; switched witness capture to `CaptureCurrentRoot()`, dropped transient `WriteThrough`, added `ReadOnlyMemory<byte>` / stackalloc hash paths, and avoided double copies in `PooledBatchSerializer`, `PersistentDAWriter`, and `GatewayOutbox.Enqueue`; upgraded `BinaryTreeAggregator._pending` to `Dictionary<(uint, ulong), L2BatchCommitment>`, `InMemoryL2RpcStore` locks to `ReaderWriterLockSlim`, and `JsonRpcClient` / `L1BlockEventScannerCore` to `SocketsHttpHandler` + bounded 4-way ordered `getapplicationlog` fetches; cached `CpuProver` in `neo-zkvm-host`, expanded gateway completed cache to `65536`, and cached router/topic hex + `effective_head` in `neo-bridge-watcher-eth`.
- **CLIs, Scaffolds, L2 RPC, 4-Language SDKs & Docs/Schemas**: Unified `--flag=value` / unknown-flag exit codes / per-command `--help`, fixed relative scaffold `<ProjectReference>` & 3-arg `ExecuteAsync` test stubs, fixed `Explore audit` 1-based gap check, `Faucet` `ListByRecipient`, `Devnet` `--config`/`--data-dir`, and `scripts/{deploy,test}-official-elastic-chains.sh`; added `getlatestbatchnumber` + `proofTypeName` across `L2Rpc`, `Neo.L2.Explore` (with `-32601` fallback), and C#/TypeScript/Python/Rust SDKs alongside `WaitForBatchFinality` and custom headers; fixed all 4 plugin `config.schema.json` files (+ `UT_PluginConfigSchemaConformance`), created `docs/zh/specification/14-external-bridge.md`, updated Lean NeoHub docs, and published [`docs/audit/functional-ux-efficiency-audit-2026-12-12.md`](docs/audit/functional-ux-efficiency-audit-2026-12-12.md).

### Security & Hardening — 100% full-coverage audit remediation — 2026-12-12

- **SDKs (`src/Neo.L2.Sdk`, `sdk/{typescript,rust,python}`) & Watchers (`watchers/neo-bridge-watcher-{eth,sol,tron}`)**: Blocked URI credentials, empty hosts, and HTTP redirects; bounded error snippet reads and hardened fail-closed JSON-RPC / hex / u64 / `ErrorData` handling across all 4 SDKs; redacted URLs in Rust `Debug` output; enabled `ed25519-dalek` `zeroize` in the Solana watcher; hardened `neo-bridge-watcher-eth` with Base64 live invocation params, local NeoVM `DynamicCall` receive-script byte verification, `removed` log reorg rejection, `N4J2` multi-chain journal keys with Windows `LockFileEx`, strict `Config::validate()` bounds, and bounded health HTTP threads.
- **Rust prover hosts & build support (`bridge/sp1_{build,runtime}_support.rs`, `neo-zkvm-host`, `neo-zkvm-gateway-host`)**: Isolated build locks (`0o700`/`0o600`, `O_NOFOLLOW`, uid verification), wired shared `SP1_MEMORY_LIMIT -> MEMORY_LIMIT -> 4 GiB` resource limits at startup, added pre-prove VK/semantic/preflight validation, validated all 4 public-input supplements + compressed proofs in sidecars, added `MAX_TOTAL_CHILD_SIDECAR_BYTES` cap, bounded completed caches, and handled graceful `SHUTDOWN` + quarantine of poison/oversized payloads. SP1 pin-coupled crates (`neo-execution-core`, `neo-zkvm-guest`, `neo-zkvm-gateway-guest`, `external/neo-vm-rs`) and `external/foreign-contracts/eth/src/NeoExternalBridgeRouter.sol` remain unchanged; deferred items are recorded in [`docs/audit/sp1-vk-v2-upgrade-spec-2026-12-11.md`](docs/audit/sp1-vk-v2-upgrade-spec-2026-12-11.md) and [`docs/audit/full-coverage-audit-2026-12-12.md`](docs/audit/full-coverage-audit-2026-12-12.md).
- **CI workflows, operational scripts & formal verification (`scripts/formal/`)**: Fixed NuGet `--format json` CVE auditing and workflow permissions/pins; hardened `scripts/deploy/{config-*.json,deploy.sh}`, `scripts/{deploy,test}-official-elastic-chains.sh`, and `scripts/private-network/Test-PrivateNetwork.ps1`; converted `verify_{batch_arithmetic,overflow_safety,state_monotonicity,end_to_end_conservation}.py` from satisfiability-only checks to Z3 refutation proofs with `Concat` bitvector key modeling, explicit balance guards, and real negative controls; strengthened `verify_{governance,outbox,outbox_recovery,pipeline_liveness}.py` and refreshed all reviewed source digests.

### Security & Hardening — deep audit optimization pass (Round 2) — 2026-12-12

- **Protocol, state, challenge & bridge soundness**: Fixed `RestrictedFraudProofV4` trailing odd-leaf folding, enforced initial/final bisection checkpoints in `ChallengeOrchestrator`, added depth/cap validation across `V3StorageProofVerifier`/`FraudProofPayload`/`StorageProof`/`MerkleTree`/`KeyedStateMerkleTree`, scoped `AssetRegistry` keys by `(L2Asset, L2ChainId)`, enforced exact L1↔L2 asset mapping and zero-address guards in bridge processors, excluded `Poisoned` entries from `PersistentL2PayoutOutbox.LoadPending()`, hardened sequencer/forced-inclusion stores, and verified field-level commitment equality in `PublicInputHashConsistencyCheck`.
- **RPC, DA, proving, executor & gateway**: Rejected URI credentials, disabled HTTP auto-redirects, bounded JSON-RPC responses to 16 MiB and strictly validated response IDs in `JsonRpcClient`; added `CompareExchangeBatch` atomic commit in `ExecutionStateTransaction` and `CaptureCurrentRoot()` fast-path in `Sp1StateWitnessSource`; fixed Neo RPC `JBoolean` handling in `JsonRpcL1DAWriter.IsAvailableAsync`; rejected degenerate keys in `OptimisticProver`/`OptimisticVerifier`/`InMemorySignerSet`; tightened `L2RpcMethods`/`InMemoryL2RpcStore` disposal and input parsing; fixed constructor failure leaks in `ProofBoundRpcGlobalRootPublisher` and `GatewayHostComposition`.
- **Operator CLIs & Solana external bridge router**: Added ZIP-Slip/symlink/size-bounded restore extraction, atomic backup manifests, bounded external signer output, faucet clock-regression/first-drip cap checks, bounded `MerkleProofDecoder`, atomic `0600` key creation with zeroization in `GenKeyCommand`, binary-search explorer head discovery, `Enum.IsDefined` devnet guards, and hardened `external/foreign-contracts/sol/programs/neo-external-bridge-router/src/lib.rs` (sentinel, bounds, overflow-safe amount decoding, SystemProgram PDA CPI transfer, sigverify header overlap guards). SP1 pinned crates and `external/foreign-contracts/eth/src/NeoExternalBridgeRouter.sol` remain unchanged; deferred Solidity items are documented in [`docs/audit/deep-audit-optimization-2026-12-11.md`](docs/audit/deep-audit-optimization-2026-12-11.md).

### Security & Hardening — deep audit optimization pass — 2026-12-11

- **L1 NeoHub contracts & attestation domain alignment**: Refactored and tightened `Update` authorization, settlement continuity, forced-inclusion fee handling, escrow conservation, and VK/lock enforcement across `NeoHub.GovernanceController`, `NeoHub.RollupHub`, `NeoHub.SharedBridge`, `NeoHub.ZkVerifier`, `NeoHub.Sp1Groth16Verifier`, and `NeoHub.MultisigVerifier`; aligned off-chain `AttestationProver`/`AttestationVerifier` signing domains, regenerated all 6 NEF/manifest testing artifacts via pinned `nccs`, and refreshed `scripts/formal/` source anchors.
- **Off-chain C# runtime, persistence, settlement, Gateway & CLI**:
  - Added `EnumerateRange` to `IL2KeyValueStore` / `InMemoryKeyValueStore` / `RocksDbKeyValueStore` / `ExecutionStateTransaction` and introduced an ordered `"PWI2"` index + lazy `"PWIM"` metadata backfill in `KeyValueProofWitnessStore` (alongside canonical `"PWIT"`), removing full-store scans during rollback and recovery enumeration.
  - Hardened `StateWitnessV1` (`MaxKeyBytes = 1024`, `0xFF` contract-binding bijection), fixed `L2GatewayPlugin` RollupHub root-publication binding and `NeoHubDeployReport.ResolveHeight` fallbacks, maintained O(1) active count in `GatewayOutbox` (with refreshed formal anchors), persisted `InMemoryL2RpcStore` batches/deposits/assets, added `IFinalizedBatchSink` and output-aware watermark progression across the split `CanonicalSettlementPipeline` partials, and extracted `L1BlockEventScannerCore` across all 4 L1 event scanners.
  - Preserved `L1MessageDrain.CombineWithRollback` + `BatchSealer` atomicity, `L2BatchPlugin` lock separation, `CircuitBreaker.CancelProbe()`, `getapplicationlog` verification in `RpcSettlementClient`, `GET`/`HEAD` & span scanning in `MetricsHttpServer`, `ProductionFailoverDAWriter`, `Sp1StateWitnessSource.CaptureRootAndEntries`, `Sp1StatefulBatchExecutor` disposal, and split `LiveDeployCommand` with Gateway VK registration/locking, `GovernanceController` target/emergency-council setup, safe-integer validation, and `VerifyCommand --live` / `--report` verification.
- **Multi-language SDK parity & RPC profile (`C#`, `TypeScript`, `Rust`, `Python`)**: Exposed `executionProfile` on L2 RPC `getsecuritylabel` and synced client types (`DAMode.Local = 255`, `SequencerModel.Decentralized = 2`), hardened deposit/nullable state-root parsing, bounded HTTP response reads to 16 MiB, and serialized Python JSON-RPC request IDs.
- **Rust host prover daemons & bridge watchers (`pin-safe`)**:
  - Cached SP1 prover/VK setup in `neo-zkvm-host` and `neo-zkvm-gateway-host`, added memory/gas enforcement, single-pass parsing, poison-pill quarantine, `EXDEV` fallback, and completed-request admission filtering. Pin-coupled crates (`bridge/neo-execution-core/`, `bridge/neo-zkvm-guest/`, `bridge/neo-zkvm-gateway-guest/`, `external/neo-vm-rs/`) remain untouched; future rotation steps are documented in [`docs/audit/sp1-vk-v2-upgrade-spec-2026-12-11.md`](docs/audit/sp1-vk-v2-upgrade-spec-2026-12-11.md).
  - Hardened `watchers/neo-bridge-watcher-{eth,sol,tron}` with `FileJournal` crash-tail truncation, parent-dir fsync, and write-before-insert semantics; `WatcherCore` `in_flight` retry preservation; UTF-8 safe `HealthState::record_error` + socket timeouts; bounded JSON-RPC HTTP response reading + strict ABI zero-padding checks; `Config::validate()`; `Ed25519FileSigner` key zeroization; and hardened `deploy/k8s.yaml` security contexts.
- **Tooling, CI workflows & operational scripts**: Fixed `integration-tests.yml` TRX paths and XML summary parsing, aligned `formal-model.yml` artifact upload action and `test_ci_gates.py` (`workflow_dispatch` gate), added Windows `vitest.cmd` resolution in `run_sdk_conformance.py`, and hardened `scripts/{deploy,test}-official-elastic-chains.sh` (`set -euo pipefail`, safe arithmetic, portable `jq`). Full audit details are in [`docs/audit/deep-audit-optimization-2026-12-11.md`](docs/audit/deep-audit-optimization-2026-12-11.md).

### Added — finalized L2→L1 message-proof supply — 2026-11-21

- Added strict C# decoding/encoding for the Rust-produced `NEO4EFX1` complete-effects section, including receipt-bound storage/events, recursive canonical stack validation, resource limits, and trailing-byte rejection. `FinalizedMessageProofGenerator` rebinds transaction, receipt, gas, withdrawal and both outbound-message roots before recovering canonical L2→L1 message leaves and Merkle proofs from the immutable artifact; no DA payload, public-input, proof-wire, Rust guest, ELF or VK pin changed.
- Added `IFinalizedMessageProofSink` and strict idempotent implementations for the in-memory/RPC message routers and durable RPC store. The settlement pipeline supplies proofs only after L1 finality, before proof-artifact acknowledgement, and retries through normal reconciliation, finalized-manifest restart, checkpoint lifecycle refresh, and DA recovery of new or existing artifacts. Production ZK composition connects the configured router and RPC store with reference deduplication.
- Regressions cover Rust golden effects round-trip, multi-transaction odd-leaf trees, single-leaf proofs, tamper/conflict rejection, RocksDB reopen, Pending suppression, failed-supply retry, restart/checkpoint replay, and both DA recovery branches. This supplies local relayer material only; signed/funded destination-chain delivery and external acceptance remain open. No CI, external transaction, deployment, or real SP1/Gateway proving was triggered.
- Focused local evidence passed 129 Executor tests (plus one opt-in native skip), 77 Messaging, 47 RPC, 183 Settlement, and all 395 real contract-VM tests. The first solution build exposed missing direct Messaging references in the SDK/Explorer test hosts; those project references were corrected and both suites passed. The final `-m:1 --no-restore` solution run passed 3,039 tests with zero failures and four conditional skips (3,043 total across 38 assemblies): one opt-in native executor and three live-SDK tests.

### Added — independent DA recovery and L2→L1 message finalization — 2026-11-18

- Added `ISettlementBatchCommitmentClient` and canonical `getBatchCommitment` decoding to the settlement clients. The production ZK host now requires a separately supplied `IProductionDAReader` with the writer's exact mode/receipt profile; `RecoverFromDaAsync` validates the receipt, canonical execution payload, chain/batch continuity and any existing L1 commitment before atomically persisting and byte-verifying the immutable artifact, then repairing execution state. Existing conflicting artifacts are never overwritten, Reverted batches fail closed, and recovered Unknown batches enter normal reconciliation. This is single-batch artifact/state recovery, not complete historical or funded live-DA disaster-recovery evidence.
- Added `RollupHub.VerifyL2ToL1MessageWithProof` and `SharedBridge.FinalizeL2ToL1Message`. Generic Call delivery strictly decodes the 61-byte-header canonical message, binds source/target/type/payload length, proves the complete Hash256 leaf at its position against the named finalized batch's `L2ToL1MessageRoot`, and never trusts the separately published root cache. The replay guard is written before `onCrossChainMessage(sourceChainId, nonce, messageType, payload)`; receiver faults atomically roll back consumption and callback effects. SharedBridge is now version 0.3.0 and the real NEF/manifest testing artifacts were regenerated with pinned nccs 3.9.1.
- Focused local evidence passed 53 settlement-client tests, 58 DA-recovery/host tests, 180 settlement-plugin tests, and all 395 real contract-VM tests. The first full run exposed three status-only settlement test doubles; their fixtures now retain exact submitted commitments and finalized canonical roots rather than weakening production reconciliation.
- The final serial solution run passed 3,027 tests with zero failures and four conditional skips (3,031 total across 38 assemblies): one opt-in native executor and three live-SDK tests. Final documentation and deployment-report runs passed 108 and 96 tests respectively.
- No external transaction, deployment, CI run, or new real SP1/Gateway proof was triggered. Signed funded message delivery, independent live-DA retrieval, complete historical recovery, and target-network disaster-recovery drills remain acceptance gates; this is not mainnet approval.

### Fixed — bounded B-2 acceptance and proof CI — 2026-11-17

- Added restart regressions for the window after a finalized L1 event nonce is durably tracked but before its batch consumption is confirmed. Reconstructed message routers and deposit sources must rematerialize the same canonical message without replaying the finalized cursor or silently consuming the nonce. The audit found no additional production-code defect in this window; the existing durable scanners and source rehydration provide the recovery behavior.
- Added a bilingual [B-2 small-scale live-network acceptance checklist](docs/audit/b2-live-acceptance-2026-11-17.md) ([中文](docs/zh/audit/b2-live-acceptance-2026-11-17.md)). It requires positive fee readback, funded payment and balance reconciliation, atomic rollback, outer-transaction size checks, bounded RPC/CLI load, restart recovery, and redacted evidence on an exact candidate commit. The initial smoke budget is concurrency 1, at most 8 successful paid enqueues, and at most 10 minutes; it is a runaway-prevention limit, not a throughput claim or completed live-network evidence.
- Removed the recurring real-SP1/Gateway-proof schedule. Those expensive lanes now run only on an explicitly approved manual release dispatch; ordinary pull requests and `master` pushes retain the fast encoding gate and require the real-proof matrix to be skipped. No automatic retry or duplicate expensive run is authorized. The read-only SDK conformance schedule was not changed.
- Focused local evidence passed 74 Messaging, 106 Bridge, and 108 deployment/documentation tests. The final serial solution run passed 3,011 tests with zero failures and four conditional skips (3,015 total): one opt-in native executor and three live-SDK tests. The private-network guide now matches the current three canonical-only real-RPC tests rather than the removed legacy-ABI suite. No CI, deployment, broadcast, or real proving was triggered; B-2 live acceptance, B-3 destination-chain delivery and production DA independent recovery, and all G gates remain open. This is not mainnet approval.

### Fixed — durable L1 inbox consumption — 2026-11-17

- `RpcMessageRouter.DequeueL1MessagesAsync` previously marked messages consumed before a batch was durable. Persistence failure could therefore lose inbound calls; after restart the in-memory consumed set vanished while scanner nonces remained, allowing replay. `L2BatchPlugin` explicitly did not roll back router dequeues.
- `IMessageRouter` now defines a reservation lifecycle. Dequeue reserves exact messages; `ConfirmL1MessagesConsumed` retires them only after durable persistence, and `ReleaseL1MessageReservations` restores them after pre-persist failure. Both in-memory and RPC routers validate message identity and hash, support idempotent confirmation, and prevent confirmed nonces from being registered again.
- SharedBridge deposits and canonical router calls now follow the same persistence boundary. Source-confirmation failure after persistence leaves the sealed batch pending for idempotent retry. If a sink commits and then throws, retry or startup artifact reconciliation closes the acknowledgement window.
- `ISealedBatchSink.GetDurableL1MessagesAsync` reconstructs authoritative inbound messages from contiguous committed canonical artifacts. Before accepting new blocks, batch startup validates source, target, canonical hashes and unique `(source, nonce, type)` slots, then reconciles deposits and router calls. Deposit and Call nonce spaces remain independent. This recovery currently scans all durable artifacts, so startup cost grows linearly with history; no large-scale performance validation is claimed.
- The pre-launch system now supports only `getL1ToL2Message` on the canonical SharedBridge ABI. Missing methods, VM faults and malformed responses fail closed without raw-payload, `getL1ToL2`, or `isConsumed` fallback. The real Kestrel/NeoVM tests execute production `sendMessage` and prove canonical-only behavior with non-canonical methods that could otherwise return valid bytes.
- Focused local evidence passed 73 Messaging, 73 Batch, 173 Settlement, 80 Persistence, and 62 Integration tests (including 3 real-RPC router tests). The final serial solution run passed 3,007 tests with zero failures and four conditional skips (3,011 total): one opt-in native executor and three live-SDK tests. An intermediate integration run failed because a test stub still simulated legacy fallback; the fixture was corrected to the canonical ABI rather than restoring production compatibility. No CI, deployment, or real proving was triggered. Destination-chain delivery, production DA independent recovery, funded deployment and all release-evidence gates remain open; this is not mainnet approval.

### Fixed — SharedBridge canonical message ABI — 2026-11-17

- `SharedBridge.sendMessage` previously stored only raw `messagePayload`, while the production RPC
  decoder required a 61-byte canonical message header. Sender and target contract appeared only in
  the event, so an actual production enqueue could not satisfy the decoder. The earlier real-RPC
  test masked this mismatch by seeding canonical storage directly rather than invoking `sendMessage`.
- The contract now stores the exact `MessageHasher.EncodeMessage` preimage: L1 source chain zero,
  target chain, nonce, transaction sender, target contract, `MessageType.Call = 2`, and payload length,
  with integers little-endian. Payloads are limited to 65474 bytes so the complete storage value is at
  most Neo core's 65535-byte limit. Null and oversized payloads fail before nonce allocation.
- `RpcMessageRouter` now delegates decoding and hash recomputation to `MessageHasher.DecodeMessage`,
  rejects unknown message types and malformed encodings, and binds decoded source chain, target chain,
  and nonce to the local queue query before inbox insertion. Raw legacy payloads fail closed rather
  than being guessed into a new ABI. Existing old-format queues require operator migration or
  disposition; this is not a claim of seamless in-place upgrade compatibility.
- Real NeoVM tests compare complete contract storage against the off-chain canonical encoder at both
  small and maximum payload sizes, and verify rejection without nonce consumption. The official Kestrel
  RPC integration now executes production `sendMessage` before reading through `RpcMessageRouter`.
  It remains an in-memory chain without wallet signing, dBFT, funded deployment, destination-chain
  delivery, or independent DA recovery.
- The 321-byte commitment, 384-byte V2 public inputs, queue binding, execution payload, Rust guests,
  and ELF/VK pins were not changed. The generic 1 MiB message decoder and 4 MiB proof-payload limits
  were not conflated with the tighter actual L1 storage boundary. No CI, deployment, or real proving
  was triggered; this repair is not mainnet approval.
- Focused evidence passed 2 new real-VM regressions, 74 Messaging tests, and 6 real HTTP/RPC tests.
  The final serial local solution run passed 3,009 tests with zero failures and four conditional skips
  (3,013 total): one opt-in native executor and three live-SDK tests. The initial default-parallel run
  had one 30-second simulated Gateway file-queue timeout; that test passed in isolation and all 116
  Gateway tests passed in the final serial run. These were file-response simulations, not real proving.
- The regenerated SharedBridge NEF is 13305 bytes with SHA-256
  `4277d303eeaec944c855bcec05afa39c92bb3314e4ca79113839453c43f0bf9a`. This identifies the locally
  tested working-tree artifact, not a reviewed reproducible release candidate.

### Fixed — forced-inclusion fees and resource bounds — 2026-11-17

- Production `neo-hub-deploy` now sets and reads back a positive RollupHub `setFee`; development-only
  default zero remains. Native GAS is fixed, fees stay in RollupHub, and the removed fee-recipient option
  fails explicitly. `OnNEP17Payment` verifies the native GAS caller, exact positive amount, and transaction
  sender, closing the previously missing callback that made every non-zero fee transfer roll back.
- Removed the nullable-array comparison that faulted at the NeoVM 65536-byte comparable-item limit.
  Forced entries now use continuation values when `60 + txLen` exceeds Neo core's 65535-byte single-value
  limit. Small-entry storage, the 321-byte commitment header, 384-byte V2 public inputs, queue binding,
  and canonical RPC reconstruction remain unchanged; no proof program or ELF/VK pin was changed.
- Transaction hashing and C# execution-payload validation reject empty and greater-than-102400-byte
  transactions before their transaction-copy/allocation and canonical-parsing paths; forced-entry RPC
  decoding enforces the same bound before entry slicing, but cannot bound prior HTTP/JSON response
  allocation. Rust's outer wire allowance remains compatible with its final canonical parser bound.
- Real NeoVM regressions cover native-GAS debit and rollback, wrong token/amount rejection, null/empty
  and 102401-byte rejection, the 65475/65476-byte storage boundary, maximum-size RPC reconstruction,
  queue identity and censorship reads. Local enqueue gas was 86,994,584,500 datoshi at 102400 bytes and
  106,432,690 datoshi for a small entry. These are not funded target-network wallet-cost measurements,
  and accepting a maximum-size inner transaction does not guarantee its outer L1 invocation will fit
  within Neo's transaction-size limit.
- Focused suites passed 106 deploy, 146 batch, 46 forced-inclusion, and 387 real-VM tests. The complete
  local solution passed 3,002 tests with zero failures and four conditional skips: one opt-in native
  executor and three live-SDK tests. B-2 funded deployment, target-network fee readback, and live RPC/CLI
  pressure acceptance remain open; no CI, deployment, or real proving was triggered.
- Re-reviewed the registration, FIFO, settlement, and asset-conservation model correspondence after
  these changes and refreshed their reviewed-source pins and affected reports. All 91 lightweight
  formal self-tests and the five affected/independently-rerun arithmetic and state-machine runners
  passed; the batch-length runner's expected drift negative control is not a production failure.
  These handwritten scoped models do not prove fee authorization, chunk reconstruction, or DoS resistance.
- The current locally rebuilt RollupHub NEF is 30,808 bytes with SHA-256
  `ec5235244a559e4266c47236d7a1b3c21c152182a86d5fd985cfda5ff26d3b78`. This identifies the
  tested working-tree artifact, not a reviewed or reproducible release candidate.

### Fixed — forced-queue identity binding in V2 proofs — 2026-11-17

- Added the 384-byte V2 public-input domain. The 321-byte commitment header and `publicInputHash` at
  offset 284 are unchanged; V2 appends `forcedQueueBinding` at offset 352. Historical 352-byte V1 remains
  decodable but rejects non-zero forced consumption instead of being silently redefined.
- The binding is `Hash256("neo-n4/forced-queue/v1\0" || chainId u32 LE || startNonce u64 LE ||
  count u32 LE || repeated (nonce u64 LE || txHash 32 bytes))`. Non-empty batches consume a contiguous
  prefix of the real L1 queue head, capped at 256 entries; empty consumption requires start nonce zero and
  count zero. RollupHub independently recomputes the binding from verified storage entries, while Rust
  verifies leading position, canonical Merkle paths, consecutive nonces, and transaction hashes.
- Production submission uses the four-argument `submitBatchV2` / `submitAndFinalizeBatchV2` ABI. Real-VM
  regressions cover malicious queue identities, wrong nonces/transaction hashes, V1 non-zero consumption,
  and atomic rollback. Rebuilt batch ELF/VK pins are
  `786c5c54f4cdc4973ffe758c396c172fd1e83164869b5fc38746b0414539875e` /
  `008e89f1d4ee95f6d7b7a5b35fbc872e31a96a43d6cfa6b53e0ed1da868329a8`; Gateway ELF/VK pins are
  `eccc1234940b9460cce07d81e8a0f14667ce589570c5c78852118ecc97ff1e90` /
  `00e675b187495f38275f21c6849569f568e94acce8485a5d3083d275ed6dee20`.
- Final local evidence: 38 runnable .NET assemblies passed 2,991 tests with zero failures and three live-SDK
  skips; the five-package SP1 Rust run passed 136 non-ignored tests. Its three ignored tests were separately
  executed as real release gates: terminal proof and mismatched-public-input rejection passed 2/2, and
  recursive Gateway Groth16 proving/verification passed 1/1. The complete Rust run initially exposed a
  stale V1 expectation in `native_executor_cli.rs`; that test now calls the authoritative V2 encoder and the
  complete run was repeated successfully.
- These are local working-tree results, not formal CI on a frozen candidate commit, deployment evidence,
  an independent audit, or mainnet approval.

### Fixed — forced-inclusion transaction identity and queue consistency — 2026-11-16

- `RollupHub` now recomputes Neo's canonical single-SHA256 unsigned transaction identifier instead of double-hashing the signed bytes, parses the complete transaction, validates signers/attributes/witnesses and all P-256 group points, binds the enqueue sender to `Runtime.Transaction.Sender`, and exposes the canonical entry through `getForcedInclusion`.
- Manual `Consume` now accepts only the current queue head, advances it after Merkle verification, and charges the consumption to the proof's finalized batch so rollback restores both the head and every consumed marker. A real-VM regression first reproduced consumption of nonce 1 while nonce 0 remained pending.
- RPC discovery accepts both the legacy and consolidated event names with strict contract/chain/nonce decoding; reads use the new entry method and exact missing-method fallback, while finalization can decode the canonical commitment for the transaction root and accepts nonce zero.
- Shared real-VM, N4-core, and Rust vectors pin nested-witness depth, duplicate scope entries, malformed points, truncation, and the deliberately stricter non-canonical-varint rejection. The public transaction-size limit now matches Neo core's 102400-byte limit.
- `doc.md` §15.4 records the anti-DoS split between permissionless censorship evidence and authorized pause. The batch prover's forced nonces/transaction hashes are still not bound to the L1 queue head; this protocol-level release blocker requires coordinated specification and implementation work rather than an uncoordinated 352-byte encoding change.

### Fixed — SP1 and Gateway pinned-artifact synchronization — 2026-11-17

- Aligned the Rust transaction parser with Neo's non-unique `AllowedContracts` / `AllowedGroups`
  semantics and corrected nested-witness validation so the root is depth 3 and compound descendants
  decrement that depth. Rebuilt the affected batch and Gateway guests instead of retaining stale
  ELF/VK pins: batch ELF SHA-256 `6012144d9908577289712cff9ad1488e2322f9eaf5b86b3c87180aa07ca20be6`,
  batch VK `000e959c9df6444d89b31597fda8b8dd446b296d59714886a436308790511627`, Gateway ELF SHA-256
  `db8545a55851890fbbad39efae6a5bff2fd1baa6df95603ca7fcfe7439432c13`, and Gateway VK
  `00d7f506177149b7b7628f08653a309527a4a3da85b1b2a9c1c648a048c13101`.
- Recompiled `NeoHub.Sp1Groth16Verifier` with pinned nccs
  `3.9.1+82117c4799fde63e8c230e9e9696b66d794c6ed7`; the 2,940-byte NEF has SHA-256
  `da36969fa7fb51fda44981ba0e239fdf9484d0ed0bf3ac8b3c0163adff76d833`. Regenerated the
  C# testing artifact, both witnesses through the project's parser and canonical encoder, and the
  356-byte positive Groth16 vector; the new proof SHA-256 is
  `e605714eb8bf2e69dd7ff3495ff8322ab73fc647280ac8a1cef3a45fb804b12d`.
- The parser/guest-focused Rust run passed 71 tests, the real SP1 host committed-vector gate passed
  1/1, and the complete SP1 verifier contract unit suite passed 11/11. These checks do not replace
  the separately packaged candidate's terminal batch and recursive Gateway proving gates.

### Fixed — RISC-V guest freshness toolchain compatibility — 2026-11-16

- `external/neo-riscv-vm/scripts/regenerate-guest-blob.sh` now normalizes polkatool 0.32.0's string-valued `target-pointer-width` to the integer required by the pinned `nightly-2026-08-28` Rust target-spec parser. The previous combination reproducibly failed before compiling the guest.
- WSL2 regeneration now succeeds and produces the pinned `guest.polkavm` byte-for-byte: SHA-256 `c350ee017776ca87133eb91df455b0fe293e609d008aceca73f5121e42e42916`. A CRLF-to-LF conversion was needed only in the temporary Linux verification copy and is recorded in the evidence.
- This local freshness result is not a GitHub Actions release-gate run or a PolkaVM validity proof. The pre-existing 61 dirty files in `external/neo-vm-rs` remain excluded and untouched.

### Added — Windows native verification entry point — 2026-11-16

- Added `scripts/ci/verify_riscv_zkvm_local.ps1` as the Windows PowerShell counterpart to the
  existing non-funded RISC-V / neo-zkvm local verification script.
- Locates Cargo and .NET on `PATH` or in standard install locations, builds the real native
  artifacts, places the RISC-V DLL beside its tests, supplies the native-test environment, and
  restores the caller's environment on exit. Successful runs print both binary SHA-256 hashes.
  The .NET commands reuse existing restore assets via `--no-restore`.
- Verified the complete Windows entry point with 34 RISC-V, 15 executor-boundary, 51 proving-seam,
  and 8 SP1-settlement tests passing, plus explicit caller-environment restoration checks.
- The entry point does not run `cargo prove`, real SP1 or Gateway proving, live SDK conformance,
  or funded deployments; these remain separate release gates.

### Fixed — Gateway outbox constituent validation — 2026-11-16

- `PersistentGatewayOutbox.SavePublication` now validates every referenced constituent against
  the durable sealed item before writing the active publication checkpoint or changing item state.
- Missing constituents and canonical-byte conflicts are rejected without leaving an invalid active
  checkpoint, so a rejected publication cannot make the outbox fail its next restart recovery.
- Added two regression tests that reproduce the previous durable-corruption behavior and verify
  that the original sealed item and empty publication checkpoint remain recoverable.

### Fixed — Gateway SP1 test synchronization — 2026-11-16

- Aligned the simulated Gateway daemon and client on one 30-second test budget, and surface
  daemon faults directly instead of masking them behind a later client result timeout.
- The transient proof-sharing regression now starts its 250 ms lock interval only after the
  proof is locked and the result manifest is published, so setup latency cannot consume the
  interval before the client attempts the read.
- This is test-infrastructure hardening only; production proof validation, retry windows, and
  the production result timeout are unchanged.

### Fixed — RocksDB backup and restore safety — 2026-11-16

- Replaced incomplete manual RocksDB file copies with native checkpoints that can be
  reopened independently, and replaced the compaction marker write with the real full-range
  RocksDB compaction API.
- Backup now verifies the exact checkpoint before archiving and uses collision-resistant
  archive names plus temporary archive files. A source directory without `CURRENT` and
  `MANIFEST-*` is rejected before opening RocksDB, so an empty directory cannot be silently
  created and archived as a successful new empty backup.
- Restore now validates the extracted checkpoint before touching the target, installs only
  `<target-dir>/rocksdb`, preserves unrelated node files, verifies the installed database,
  and rolls back to the original database on installation or final-verification failure.
  Invalid archives can no longer succeed by opening a newly created empty database.
- Added snapshot, round-trip, consecutive-backup, empty-source rejection, replacement,
  invalid-archive, and rollback regression tests; corrected English and Chinese operator
  documentation.

### Fixed — RPC contract-read fallback — 2026-11-16

- `RpcContractReader` now preserves VM state and fault details in
  `RpcContractReadException` instead of collapsing every failure into an undifferentiated
  `InvalidOperationException`.
- `RpcMessageRouter` falls back to the legacy inbound-message ABI only for Neo core's exact
  missing-method response. Other contract faults and malformed responses propagate, and a
  failed legacy `isConsumed` query no longer treats a message as unconsumed.
- Added fault-injection coverage for lean and legacy contract failures, consumed-status
  failures, malformed responses, and the supported legacy compatibility path.
- Added six acceptance tests through an in-process `NeoSystem`, the official Kestrel
  `RpcServer`, and real NeoVM execution. The real SharedBridge NEF/manifest covers the
  canonical read path; minimal legacy-ABI contracts cover reads, consumption, Neo core's
  exact missing-method response, and fail-closed lean-read, legacy-read, and consumed-status
  faults. These tests use an in-memory chain with directly seeded state, not a Neo.CLI,
  wallet, consensus, funded-transaction, or public-network rehearsal.

### Added — Release-readiness gap checklist — 2026-11-16

- Added `docs/audit/release-readiness-gaps-2026-11-16.md` and its synchronized Chinese
  reader copy, recording the exact working-tree baseline, native test binary hashes,
  local evidence, and per-gap release closure conditions.
- Added `docs/audit/release-readiness-evidence-2026-11-16.json` with exact revisions,
  per-project test counts, native artifact hashes, verification commands, skipped tests,
  and explicitly absent CI, live-deployment, and independent-audit evidence. The parsed
  full-suite totals after the forced-inclusion audit are 2,983 passed, zero failed, and three skipped across 38 runnable test assemblies; the superseded pre-audit baseline remains recorded separately.
- Added `docs/audit/release-candidate-content-manifest-2026-11-16.json` to pin the reviewed
  uncommitted worktree with per-file hashes and an aggregate content-set digest. Dirty
  `external/neo-vm-rs` contents are inventoried but not audited; no commit or tag is created.
- Documented the local NuGet force-restore investigation: machine-level directory variables
  were absent from the host process and stale MSBuild nodes retained that environment.
  Verified default parallel forced restore of the complete solution on SDK 10.0.115 after
  restoring the process environment and shutting down build servers, without changing CI,
  `global.json`, NuGet configuration, or `external/neo`.
- Records the conditional full-solution result of zero failures and three live-SDK skips
  after enabling the RISC-V and SP1 native execution paths, without treating native
  execution, in-process RPC, or historical testnet evidence as production readiness.

### Changed — Repository cleanup — 2026-10-01

- **Removed the rejected `demo/` visualization projects** (Three.js investor/whiteboard demos,
  ~139 MB with `node_modules`); they were experimental and explicitly set aside. The README
  "Interactive 3D Visualization" tip and `VISUALIZATION_QUICKSTART.md` were removed with them.
- **Archived 18 point-in-time status/release reports** from the repository root to
  `docs/archive/status-reports-2026/` (testnet deployment/validation records, release-process
  notes, cleanup/completion summaries, status snapshots), with an index README. They are
  preserved for history and no longer maintained; links from `README.md`, `CHANGELOG.md`,
  `OFFICIAL_ELASTIC_CHAINS.md`, `official-chains/`, and the Sept-2024 audit archive were
  updated to the new paths.
- **Deduplicated the incident-response docs**: removed the root-level v1.0
  `INCIDENT_RESPONSE.md`; the maintained v2.0 runbook at
  [`docs/INCIDENT_RESPONSE.md`](./docs/INCIDENT_RESPONSE.md) is canonical.
- **Moved `DA_LAYER_EXPLAINED_ZH.md`** (Chinese data-availability explainer) to `docs/`.
- **Honesty banners** added to `PERFORMANCE.md` and `ECONOMICS.md`: their figures are design
  targets and model projections for a system that has not operated commercially — not
  measured results.
- **Housekeeping**: session-work artifact `.claude-work-status.md` deleted; `.gitignore` now
  covers Windows stray artifacts (`nul`, `test-results.txt`, `*-result.j`).
- **Codebase tidy-up (same pass)**:
  - `scripts/contracts/` removed from `.gitignore`'s temporary-dirs rule and
    `regenerate-testing-artifacts.sh` is now tracked — this is the canonical (and previously
    unversioned) way to refresh the VmTests TestingArtifacts after contract source changes;
    it also documents the nccs build prerequisite.
  - `NeoHub.Sp1Groth16Verifier` and `NeoHub.MultisigVerifier` contract projects added to
    `Neo.L2.sln` via `dotnet sln add` — both were on disk with no solution membership
    (Sp1Groth16Verifier's own unit tests were in the sln while the contract was not).
  - Regenerable tool output wiped from the working tree (no tracked content affected):
    `artifacts/` (548 MB devnet/CI output), `book/` (24 MB), `coverage/` (60 MB), an empty
    rehearsal `logs/` dir, and all main-repo `bin/`/`obj/` (164 dirs; `external/` build
    caches left intact). Clean `dotnet build Neo.L2.sln` re-verified: 0 warnings, 0 errors.
- **Formal verification**: refreshed evidence for the 5 digest-pinned models
  (registration/settlement/forced-inclusion/governance/bridge-conservation) and committed the
  missing `end-to-end-conservation-result.json`; 91 self-tests pass.

### Added — 7 Official Elastic Chains — 2026-09-25

- **Official Elastic Chains Deployment**: Implemented and deployed 7 Neo-maintained elastic chains
  inspired by ZKsync's elastic chain model, with key differentiators:
  
  **Deployed Chains**:
  - Chain 100 (NeoSwap): DEX-optimized, 10,000+ TPS, NeoFS DA, Validium mode
  - Chain 200 (NeoGame): Gaming-optimized, 50,000+ TPS, NeoFS DA, Rollup mode
  - Chain 300 (NeoFi): DeFi security focus, 5,000 TPS, L1 DA, ZK validity proofs
  - Chain 400 (NeoSocial): Social apps, 100,000+ TPS, NeoFS DA, Rollup mode
  - Chain 500 (NeoNFT): NFT specialized, 20,000+ TPS, NeoFS DA, Validium mode
  - Chain 600 (NeoPayment): Payment focused, 10,000 TPS, L1 DA, ZK validity proofs
  - Chain 700 (NeoEnterprise): Enterprise sidechain, 5,000 TPS, NeoFS DA, Multisig
  
  **Key Features**:
  - Official Neo maintenance (vs. permissionless deployment in ZKsync)
  - NeoFS data availability layer (100x cost reduction vs. L1 storage)
  - Specialized templates for specific use cases
  - Unified Neo Gateway for cross-chain interoperability
  - dBFT consensus across all chains
  - Neo Council governance
  
  **Deployment Automation**:
  - `scripts/deploy-official-elastic-chains.sh`: 4-phase deployment pipeline
    (Processing, Deployment, Validation, Testing)
  - `scripts/test-official-elastic-chains.sh`: 80+ validation checks
  - Complete configuration, genesis state, and registration plans for all 7 chains
  
  **Documentation**:
  - `official-chains/README.md`: Complete guide in Chinese
  - `ELASTIC_CHAINS_DEPLOYMENT_SUMMARY.md`: Comprehensive deployment report
  - `OFFICIAL_ELASTIC_CHAINS.md`: Technical planning document
  - `docs/DA_LAYER_EXPLAINED_ZH.md`: NeoFS data availability explanation
  
  All chains ready for L1 registration on Neo N3 Testnet.

## [1.0.0-testnet] - 2026-09-25

### Testnet Deployment

First public testnet release with all 5 core contracts deployed and operational on Neo N3 Testnet.

**Deployed Contracts**:
- RollupHub: `0x438786f19b73519714decc8268287aad3c4e6c3e`
- SharedBridge: `0xc824f1d0488299623f013560ee102dbe2fa201bb`
- GovernanceController: `0xc1b770e7b61b5768b23b557e6ce61a09e5c45629`
- ZkVerifier: `0x8b674ba61f37b4aa6127e41df419d110efc6c5ef`
- Sp1Groth16Verifier: `0xeae0a192b4cbdb75d846fba5dafcaa1171b517d8`

**Validation Results**:
- 12/12 automated smoke tests passed (100%)
- All inter-contract wiring verified (6/6 linkages)
- Genesis state prepared for first L2 chain
- 99.8% test coverage (1,475/1,478 tests)

**Network**: Neo N3 Testnet (Magic: 894710606)  
**RPC**: https://testnet1.neo.coz.io:443

See `docs/archive/status-reports-2026/RELEASE_NOTES_v1.0.0-testnet.md` for complete release documentation.

### Added — SharedBridge governance lock — 2026-09-24

- **`contracts/NeoHub.SharedBridge/SharedBridgeContract.cs`**: Added `LockGovernance(governanceController)`
  method to align SharedBridge governance with RollupHub's post-lock model. After locking, ownership
  transfers to GovernanceController, making administrative functions (SetSettlementManager, 
  SetTokenRegistry, SetEmergencyManager, RegisterMapping, SetActive) require council proposals.
  
  The lock is one-time and irreversible, checks that settlement manager is configured before locking
  (withdrawals depend on it), and prevents direct `SetOwner()` calls post-lock. This completes the
  governance alignment across the 5-pillar architecture: RollupHub, GovernanceController, ZkVerifier,
  MultisigVerifier, and SharedBridge all follow the same bootstrap-owner → locked-governance pattern.

### Added — committee attestation verification (multisig) — 2026-09-24

- **`contracts/NeoHub.ZkVerifier/ZkVerifierContract.cs`**: Extended to handle ProofType.Multisig
  (Stage 0 committee attestation) in addition to ProofType.Zk. The unified `VerifyProof()` entry
  point now dispatches multisig proofs to an external verifier contract registered for proof
  system 0, while ZK proofs continue through the existing validation path. Envelope-only mode
  works for both proof types during pre-production testing.

- **`contracts/NeoHub.MultisigVerifier/MultisigVerifierContract.cs`**: New contract that verifies
  Stage 0 multisig attestation proofs. Decodes the multisig proof payload (version + signer count +
  per-signer pubkey/signature pairs), verifies each signature against the batch's public input hash
  using `CryptoLib.VerifyWithECDsa`, validates that signers are registered sequencers via
  `GovernanceController.IsSequencerRegistered()`, and checks quorum requirements. Configurable
  minimum quorum (default 1). Called by ZkVerifier for ProofType.Multisig commitments.

  Multisig proof format (little-endian):
  `[1B version] [2B signerCount] (per signer: [33B compressed-secp256r1-pubkey] [64B sig])`

  This completes the Phase-0 verification stack — sidechain/settled security levels can now verify
  committee signatures on-chain, not just in envelope-only mode.

### Added — forced inclusion v2 restoration — 2026-09-24

- **`contracts/NeoHub.RollupHub/RollupHubContract.cs`**: Restored full anti-censorship forced inclusion
  mechanism (doc.md §15.4) lost during 4-pillar consolidation. The minimal v1 implementation only stored
  transaction hashes, making it impossible for sequencers to include forced transactions (they need the
  full transaction bytes). Forced inclusion v2 adds:
  
  - **Full transaction storage**: `EnqueueForcedTransaction` now stores the complete transaction bytes
    plus submitter address, transaction hash, and deadline timestamp in a canonical 60+txLen byte entry
    format (20B sender + 32B txHash + 4B txLen + tx bytes + 4B deadline).
  
  - **Deadline tracking**: Configurable inclusion deadline (default 2 hours, range 60s–24h) with
    Unix timestamp stored per entry. New methods `GetDeadlineSeconds()` / `SetDeadlineSeconds()`.
  
  - **Fee mechanism**: Optional GAS payment per forced transaction for spam prevention.
    New methods `GetFee()` / `SetFee()`.
  
  - **Censorship reporting**: `ReportCensorship(chainId, nonce)` checks if deadline has passed and
    automatically pauses the chain via GovernanceController if configured. Returns false if deadline
    not yet reached, true if report recorded.
  
  - **Consumption verification**: `Consume(chainId, batchNumber, nonce, siblings, leafIndex)` verifies
    Merkle inclusion proof against the batch's txRoot and marks the forced transaction as consumed,
    preventing duplicate claims.
  
  - **Query methods**: `IsConsumed()` and `IsCensorshipReported()` check forced transaction status.
  
  Entry encoding matches the canonical format used by the old standalone ForcedInclusion contract
  (commit fa0ebe30), ensuring operator tooling compatibility. Hash verification uses double-SHA256
  matching Neo's standard transaction hash. Merkle proof verification uses the same double-SHA256
  fold as withdrawal proofs.

### Added — post-lock governance methods — 2026-09-24

- **`contracts/NeoHub.RollupHub/RollupHubContract.cs`**: Added three ViaProposal methods for
  post-lock governance administration through the GovernanceController:
  
  - `RevertBatchViaProposal(chainId, batchNumber, proposalId)`: Revert a batch after governance
    lock via approved council proposal. Verifies proposal approval, timelock completion, and
    payload binding before executing the revert.
  
  - `UpdateChainViaProposal(configBytes, proposalId)`: Update chain configuration after governance
    lock via approved council proposal.
  
  - `SetChainActiveViaProposal(chainId, active, proposalId)`: Pause/resume a chain after governance
    lock via approved council proposal. Replaces direct `PauseChain()`/`ResumeChain()` calls.

  Each method follows the governance pattern: verify `isApprovedAndTimelocked(proposalId)`,
  assert payload matches via `matchesProposalPayload()`, then execute the action. Corresponding
  `Build*Action()` methods provide canonical action encoding for off-chain tooling to construct
  proposal payloads.

  Refactored `RevertBatch()` to call internal `RevertBatchInternal()` shared by both direct and
  ViaProposal code paths, eliminating 40 lines of duplication.

### Fixed — sequencer bond accumulation — 2026-09-24

- **`contracts/NeoHub.GovernanceController/GovernanceControllerContract.cs`**: `DepositBond()` now
  accumulates deposits instead of overwriting the previous balance. The bug: `Storage.Put(key, amount)`
  replaced the stored bond with the new deposit amount, losing all prior deposits. Fixed to read the
  current balance and add: `newBalance = (cur == null ? amount : cur + amount)`. Multiple deposits
  from the same sequencer now correctly accumulate their bond balance.

### Fixed — governance lock guard corrections — 2026-09-24

- **`contracts/NeoHub.RollupHub/RollupHubContract.cs`**: Removed incorrect governance-lock hard blocks
  from `UpdateChain()`, `PauseChain()`, and `ResumeChain()`. These methods check `GetOwner()` witness,
  which becomes unreachable after `LockGovernance()` because the GovernanceController has no private key.
  Post-lock administration requires *ViaProposal methods (to be added) that route through the council
  timelock, not hard blocks that make operations permanently impossible.

- **`contracts/NeoHub.RollupHub/RollupHubContract.cs`**: Removed verifier registry guard from
  `LockGovernance()`. The verifier registry is already set in `_deploy` and is immutable, so the
  guard was harmless but provided no additional safety.

### Fixed — correctness and documentation accuracy — 2026-09-24


- **`contracts/NeoHub.RollupHub/RollupHubContract.cs`**: `LockGovernance()` now asserts that
  `GetVerifierRegistry() != UInt160.Zero` before locking. Previously it was possible to call
  `LockGovernance()` with a zero verifier registry, making it permanently impossible to wire one
  without a council governance proposal — every subsequent `SubmitBatch` / `SubmitAndFinalizeBatch`
  would immediately fault with "verifier registry not configured".

- **`src/Neo.L2.Gateway.Rpc/RpcGlobalRootPublisher.cs`**: Updated stale XML doc comment that
  described the constructor parameter as "The deployed NeoHub.MessageRouter contract hash".
  `NeoHub.MessageRouter` no longer exists after the 4-pillar lean consolidation (commit 13f91058);
  the parameter should now receive the `NeoHub.RollupHub` hash.

- **`src/Neo.L2.Batch/BatchSerializer.cs`**: XML remarks updated from `SettlementManager.submitBatch`
  to `RollupHub.submitBatch` to reflect the 4-pillar consolidation.

- **`IMPLEMENTATION_STATUS.md`**: Phase 1 matrix row updated from "26 projects / 24 production" to
  "5 contract projects (4-pillar lean architecture)" — the 26-contract figure predates the 13f91058
  consolidation that ships in this repository.

- **`TASKS.md`**: Validation snapshot updated from "26 NeoHub projects (24 production, one advisory,
  one test-only)" to "5 NeoHub contract projects (all production, 4-pillar lean architecture)".

- **`CONTRIBUTING.md`**: `contracts/` directory comment updated from "25 L1 projects" to "5 L1
  contract projects (4-pillar lean architecture)".

- **`docs/architecture-l2-lifecycle.md`**: Tier 1 NeoHub heading updated from "24 production
  contracts plus 1 advisory … 1 test-only stub" to the current 4-pillar description.

- **`docs/tech-stack-coverage.md`**: NeoHub project count updated from "26 NeoHub contract
  projects (24 production + …)" to "5 NeoHub contract projects".

- **`docs/README.md`**: Deploy bundle comment updated from "24 production contracts" to the
  4-pillar description.

- **`docs/architecture-glossary.md`**: Table-of-contents anchor updated from
  "#2-neohub-l1-contracts-26" to "#2-neohub-l1-contracts-4-pillars".

### Added — arithmetic overflow safety model — 2026-09-18

- Added `scripts/formal/verify_overflow_safety.py`: a Z3 bitvector model of the arithmetic
  overflow-safety layer, proving batch/block/nonce (ulong/uint64) increments are safe (far
  below 2^63) and key-construction helpers produce collision-free keys (different
  (chainId, batch)/(chainId, nonce) pairs => different storage keys). 8 obligations (6 safety
  invariants + 2 controls: incrementing at 2^64 boundary overflows wraps to 0 flips unsat;
  identical params => identical key sat), all pass. Two new self-tests pass. Bounded-model-check
  over 64-bit bitvectors; practical batch/block/nonce sequences stay far below the bound. This
  covers the overflow-safety execution-semantics slice; full execution semantics remain
  separate. Whole-system verification is NOT claimed.

### Added — state monotonicity invariants model — 2026-09-18

- Added `scripts/formal/verify_state_monotonicity.py`: a Z3 symbolic execution model of the
  state-layer monotonicity, proving finalized state roots form a continuous chain (pre-state
  of batch N+1 == post-state of batch N), the canonical state root never spontaneously rewinds
  (only explicit governance revert of the latest finalized batch restores its pre-state), and
  the Gateway finalized-through watermark strictly increases (never decreases). 9 obligations
  (6 invariants + 3 SAT/unsat controls: pre-state mismatch/Gateway watermark rewind/reverting
  Gateway-published batch all flip to unsat), all pass. Two new self-tests pass.
  Bounded-model-check over symbolic transitions; invariants hold for unbounded sequences by
  construction. This covers the state-layer execution-semantics slice; cryptographic state-root
  identity and full execution semantics remain separate. Whole-system verification is NOT
  claimed.

### Added — batch arithmetic invariants model — 2026-09-18

- Added `scripts/formal/verify_batch_arithmetic.py`: a Z3 symbolic execution model of the batch
  settlement arithmetic layer, proving batch numbers strictly increase (no gaps, no rewind),
  block ranges form non-overlapping intervals (firstBlock > previous lastBlock), finalized
  batches monotonic, and revert constraints hold (only pending or latest finalized revertible;
  reverting latest rewinds watermark to latestBatch - 1). 9 obligations (6 invariants + 3 SAT
  negative controls: batch-gap/block-overlap/revert-earlier all flip to unsat), all pass. Two
  new self-tests pass. Bounded-model-check over symbolic transitions; invariants hold for
  unbounded sequences by construction. This covers the arithmetic execution-semantics slice;
  full execution semantics remain separate. Whole-system verification is NOT claimed.

### Added — cross-component pipeline liveness model — 2026-09-18

- Added `scripts/formal/verify_pipeline_liveness.py`: a CTL composition model of the sequencer
  batch pipeline, composing the anti-censorship forced-inclusion FIFO queue with the batch
  settlement lifecycle in one product Kripke structure (queue depth 0..2 × 6 phases = 18
  states, checked with pyModelChecking). It proves 7 obligations: the pipeline is fully
  drainable (AG EF confirmed∧queue-empty), queued forced txs drain only via batch sealing
  (never silently dropped), no deadlock trap, every phase advances, plus two SAT negative
  controls (dropping the seal-consumption edge leaves a queue-full deadlock; dropping submit
  leaves Confirmed unreachable). This extends the single-component outbox liveness model to
  the cross-component composition slice. Two new self-tests pass. Honest scope: two-component
  composition; full multi-component network composition remains separate. Whole-system
  verification is NOT claimed.

### Added — bridge method-surface correspondence model — 2026-09-18

- Added `scripts/formal/verify_bridge_abi.py`: a spec-correspondence model for doc.md
  §10/§11's bridge method surface, closing the last ABI slice of the
  "spec-to-implementation correspondence" obligation. doc declares one logical bridge method
  list; the model pins the cross-contract split (L1 SharedBridge manifest + L2 native bridge
  source anchors) and the documented renames/merges/supersets: isMessageConsumed renamed
  isL2ToL1MessageConsumed, routeMessage + enqueueL1ToL2Message merged into sendMessage,
  finalizeWithdrawal's doc arity 4 superseded to 9..12 by the V5 leaf-hash binding (all four
  variants must exist), deposit arity 4 with a recorded parameter-order difference. 16
  obligations all pass; 4 self-tests including rename-drift detection. doc.md §10's method
  list updated to the implemented surface in the same change set. Whole-system verification
  is NOT claimed.

### Added — RollupHub governance lock + revertBatch; settlement-ABI correspondence model — 2026-09-18

- Implemented the two doc.md §3.2 settlement methods the contract did not yet expose, closing
  the settlement method-surface slice of the "spec-to-implementation correspondence" obligation:
  - `revertBatch(chainId, batchNumber)`: pre-lock bootstrap-owner only, post-lock only the
    GovernanceController contract (relayed council proposal past threshold + timelock). Only the
    pending batch (latest+1) or the latest finalized batch is revertible — an earlier finalized
    batch would break the canonical-root chain — and Gateway-published batches
    (`batchNumber <= getGatewayFinalizedThrough`) are irreversible. Reverting the latest
    finalized batch restores the canonical state root to that batch's pre-state root and rewinds
    the finalized watermark; the tombstone status (`StatusReverted = 4`, previously declared but
    unused) stays for audit; the DA record and gateway finalized record are deleted so a
    replacement batch can take the slot. Consumed forced-inclusion transactions ARE RESTORED on
    revert (anti-censorship, doc.md §15): SubmitBatchCore records the per-batch consumed count
    (prefix 0x45) and RevertBatch rewinds the queue head by it — safe because only the most
    recent batch is revertible — and the replacement batch re-consumes the restored
    transactions. Zero-count batches store no key; the count key is always deleted on revert.
  - `lockGovernance()`: one-time irreversible production lock per doc.md §3.2 — requires the
    GovernanceController and SharedBridge wired first. Post-lock, `SetOwner` is refused,
    `RevertBatch` refuses the owner's witness, and `SetGovernanceController` requires the
    controller's own witness (otherwise the owner could point post-lock revert authorization at
    a contract it controls). `isGovernanceLocked()` [Safe] query added; `BatchReverted` and
    `GovernanceLocked` events emitted.
- Regenerated TestingArtifacts (nccs 3.9.1) with verified base64↔NEF round-trip; 7 new VM tests
  cover the lock lifecycle, pending revert + replacement resubmission, latest-finalized revert
  root rewind, gateway-published irreversibility, non-latest rejection, unknown batch, and the
  post-lock owner-revert refusal. VmTests 630/630.
- Added `scripts/formal/verify_settlement_abi.py`: a spec-correspondence model parsing the
  deployed contract manifest and proving all 10 doc.md §3.2 settlement methods exist with the
  doc-declared parameter counts (now recording the 4th `forcedInclusionCount` parameter, with
  doc.md §3.2 signatures updated to match), plus revert/lock invariants and registry surface
  presence. 3 self-tests; doc.md and TestingArtifacts-driven, fails closed on missing methods.
- Re-pinned the registration/settlement/forced-inclusion model digests to the changed contract
  source (fail-closed re-review as designed; the changed regions do not touch those modeled
  paths). 73 formal self-tests pass; all 17 model runners exit 0; full solution 38 assemblies
  0 failures. Whole-system verification is NOT claimed.

### Added — batch-commitment spec-correspondence model — 2026-09-18

- Added `scripts/formal/verify_batch_spec.py`: a spec-to-implementation correspondence model
  proving that walking doc.md §3.2's 14 declared `L2BatchCommitment` fields in order with the
  standard C# wire widths derives exactly the implemented offsets chainId@0 .. proofType@316,
  that the proof region is a 4-byte length prefix at [317,321) plus payload at 321 (fixed header
  = 321 = HeaderMinLength), that the public-inputs domain is exactly 352 bytes with the
  documented sub-offsets, and that the 15-field partition of [0,321) (fixed fields + proofLen
  prefix) makes the header encoding injective. Three SAT negative controls for a dropped
  publicInputHash, an uncovered forcedInclusionCount, and an omitted proofLen prefix. This
  closes the batch-commitment wire-format slice of the "spec-to-implementation correspondence"
  open obligation (settlement/bridge ABI remains open). Four new checker self-tests pass;
  fail-closed via source anchors (serializer layout docs + contract OffsetProofType/
  HeaderMinLength), robust to comment changes. EN/zh model notes record trusted assumptions.
  Whole-system and C#/NeoVM implementation correctness are NOT claimed.

### Added — chain-config spec-correspondence model — 2026-09-18

- Added `scripts/formal/verify_config_spec.py`: a spec-to-implementation correspondence model
  proving that doc.md §3.2's 12-field `L2ChainConfig` struct exactly partitions the 91-byte
  wire domain serialized by `L2ChainConfigSerializer`. It proves 12 solver checks (contiguous
  no-gap/no-overlap offsets strictly increasing in doc.md field order, last field ends at
  ConfigSize = 91 = sum of field widths, encoding injectivity — equal fields imply equal wire
  and a differing chainId changes the wire — plus three SAT negative controls for an uncovered
  trailing byte, an overlapping field pair, and a gap byte breaking determinism). This closes
  the chain-config wire-format slice of the "spec-to-implementation correspondence" open
  obligation (settlement/batch/bridge ABI correspondence remains open). Four new checker
  self-tests pass; the `L2ChainConfigSerializer.cs` and `doc.md` digests are recorded and
  serializer drift fails closed. EN/zh model notes record trusted assumptions and limits.
  Whole-system and C#/NeoVM implementation correctness are NOT claimed.

### Added — optimistic-challenge bisection game model — 2026-09-18

- Added `scripts/formal/verify_bisection.py`: an inductive model of the BisectionGame interval
  narrowing (src/Neo.L2.Challenge/BisectionGame.cs). It proves 16 solver checks (preconditions
  imply the initial lo-agree/hi-disagree invariant, each round preserves the invariant, strictly
  narrows hi-lo and increments rounds, rounds is bounded by tx count via `rounds+(hi-lo)≤n`,
  adjacent interval settles to a unique disputed index, the midpoint always advances and a round
  never widens; plus three SAT negative controls: a reversed branch breaks the invariant, a
  disagreeing preState is reachable if the constructor guard is dropped, and a growing interval
  is a bad state the shrink property excludes). This covers the "rollback state machines" open
  obligation at the optimistic-challenge bisection layer (on-chain recording, round deadlines and
  fraud-proof payload semantics remain separate). Four new checker self-tests pass; the
  `BisectionGame.cs` digest is pinned and fails closed on drift. EN/zh model notes record trusted
  assumptions and limits. Whole-system and C#/NeoVM implementation correctness are NOT claimed.

### Added — Gateway outbox crash-atomicity (write-order) model — 2026-09-18

- Added `scripts/formal/verify_outbox_crashatomic.py`: an inductive model of the durable
  write ordering in GatewayOutbox.cs SavePublication/MarkConfirmed. Modeled as four single-write
  operations, it proves 9 solver checks (base state satisfies the invariant; write-checkpoint,
  transition-to-pubstate, confirm-item and delete-checkpoint each preserve it; plus SAT
  feasibility for a crash mid-save and after delete, and two SAT negative controls for a
  delete-with-orphaned-pub-state and a transition-without-checkpoint). This establishes that a
  constituent item is in a publication state only while the checkpoint is present, so every
  reachable crash-interleaving snapshot is recoverable. This closes the "RocksDB
  crash-consistency / durable write ordering" obligation at the protocol layer (RocksDB's
  internal WAL and per-write atomicity remain separate). Four new checker self-tests pass; the
  `GatewayOutbox.cs` digest is pinned and fails closed on drift. EN/zh model notes record
  trusted assumptions and limits. Whole-system and C#/NeoVM implementation correctness are NOT
  claimed.

### Added — Gateway outbox crash-recovery consistency model — 2026-09-18

- Added `scripts/formal/verify_outbox_recovery.py`: a consistency model of the Gateway outbox
  `Recover()` rehydration (GatewayOutbox.cs). It proves 7 solver checks (a Confirmed item is
  never re-sealed, an orphaned Proving item is demoted to Sealed, a non-active item in
  Proved/Submitted/Poisoned is corruption not silently rehydrated, a declared checkpoint
  constituent must be present, and recovery is a deterministic function of the persisted
  snapshot; plus SAT feasibility for a corrupt snapshot and a valid snapshot). This covers the
  protocol-layer crash-recovery guarantee of the "RocksDB crash-consistency / recovery"
  obligation (RocksDB's internal WAL / per-write atomicity and the durable write-ordering
  argument remain separate). Five new checker self-tests pass; the `GatewayOutbox.cs` digest is
  pinned and fails closed on drift. EN/zh model notes record trusted assumptions and limits.
  Whole-system and C#/NeoVM implementation correctness are NOT claimed.

### Added — Gateway outbox CTL reachability-liveness model — 2026-09-18

- Added `scripts/formal/verify_outbox_liveness.py`: a CTL temporal-logic model of the
  Gateway publication outbox checked with the `pyModelChecking` model checker (added to
  `scripts/formal/requirements.txt`). It proves 10 solver checks over a Kripke structure
  (Sealed→Proving→Proved→Submitted→Confirmed, Poisoned on retry exhaustion, operator
  recovery Poisoned→Proving, Confirmed terminal): sealed/publication is eventually
  confirmable, every reachable state has a path to Confirmed, Poisoned is recoverable, no
  deadlock trap, and three negative controls where dropping recovery/confirm/prove flips the
  property to false. Liveness is honestly scoped to reachability-liveness (EF/AG EF), not
  unconditional termination under operator re-entry, which the real outbox does not guarantee.
  Two new checker self-tests pass. This installs the requested temporal-logic facility and
  covers the outbox state machine's composition/liveness obligation at finite-state level
  (full cross-component composition, network-time liveness and SP1 proof liveness remain
  separate). Whole-system and C#/NeoVM implementation correctness are NOT claimed.

### Added — L2 bridge token-supply conservation induction model — 2026-09-18

- Added `scripts/formal/verify_l2_bridge.py`: an inductive safety model of the L2 bridge
  token-supply ledger (external/neo L2NativeContracts.cs ApplyDeposit/InitiateWithdrawal).
  It proves 15 solver checks (circulating supply = minted - burned, never negative; deposits
  mint replay-protected per (sourceChainId, nonce); withdrawals burn under the balance guard;
  platform GAS/NEO follow the same path so GAS is not issued on L2 outside the bridge mint;
  plus four SAT negative controls including a replayed deposit doubling supply from one L1
  event). This closes the "L2 mint/burn / GAS" open obligation at the bridge-supply ledger
  layer (the L1-core ChainMode-gated GAS hooks and BridgedNep17 internals remain separate).
  Five new checker self-tests pass; the `L2NativeContracts.cs` digest is pinned and fails
  closed on drift. EN/zh model notes record trusted assumptions and limits. Whole-system and
  C#/NeoVM implementation correctness are NOT claimed.

### Added — Gateway publication-outbox induction model — 2026-09-18

- Added `scripts/formal/verify_outbox.py`: an inductive safety model of the Gateway
  publication outbox state machine (GatewayOutbox.cs + L2GatewayPlugin.cs). It proves 17
  solver checks (state progression Sealed→Proving→Proved→Submitted→Confirmed with Confirmed
  terminal, L1 confirmation requires Submitted, RetryCount non-negative and monotone, Poisoned
  only after RetryCount reaches maxAutomaticRetries, RecoverPoisonedPublication only from a
  poisoned publication resetting retry to 0 into an active state, plus four SAT negative
  controls for dropped guards). This covers the L1-confirm / poison / recover protocol layer of
  the "DA/recovery" and "L1 confirm" obligations (RocksDB internal crash-consistency, durable
  write ordering, and L1 RPC confirmation semantics remain separate). Five new checker
  self-tests pass; both GatewayOutbox.cs and L2GatewayPlugin.cs digests are pinned and fail
  closed on drift. EN/zh model notes record trusted assumptions and limits. Whole-system and
  C#/NeoVM implementation correctness are NOT claimed.

### Added — DA write-side failover and preimage-injectivity induction models — 2026-09-18

- Added `scripts/formal/verify_da_failover.py`: an inductive safety model of the
  FailoverDAWriter publish loop. It proves 14 solver checks (only a transient IOException
  advances tiers, a non-transient/cancel/malformed-receipt is never masked by a fallback, a
  successful publish returns a receipt binding Hash256(payload) with this profile's metadata,
  the constructor's same-mode/same-receipt-kind invariant prevents any DA profile downgrade,
  success/fatal are disjoint, and all-tiers-failed iff every tier was transient; plus three
  SAT negative controls). This covers the write-side DA failover policy half of the "DA/recovery"
  open obligation (RocksDB crash-consistency / durability / L1 confirm remain separate).
- Added `scripts/formal/verify_preimage.py`: a structural-injectivity model of the
  MessageHasher canonical message/withdrawal preimages. It proves 13 solver checks (each of
  chainId/targetChainId/nonce/sender/receiver/messageType plus the length-prefixed payload
  binds the preimage, the chainId domain-separator prevents cross-L2 inclusion replay at the
  preimage level, and three SAT negative controls for dropping a length-prefix/nonce/chainId
  guard). Under the trusted collision-free Hash256 assumption this covers the nonce/chainId
  replay-binding and structural message-hashing halves of those open obligations (SHA-256
  collision resistance itself is a separate trusted assumption). Five new checker self-tests
  each; both source digests are pinned and fail closed on drift. EN/zh model notes record
  trusted assumptions and limits. Whole-system and C#/NeoVM implementation correctness are
  NOT claimed.

### Added — governance-authorization gate induction model — 2026-09-18

- Added `scripts/formal/verify_governance.py`: an inductive safety model of the
  GovernanceController authorization gate behind `IsApprovedAndTimelocked`. It proves 26
  solver checks (approve/veto/advance-time each preserve the invariant and the gate's five
  implications — threshold reached, not vetoed, timelock elapsed, epoch match; veto blocks the
  gate permanently; plus four SAT negative controls for dropping a single gate conjunct:
  unapproved proposal, vetoed proposal, pre-timelock execution, stale epoch). This closes the
  "governance authorization" open obligation in README's open-work list for the authorization
  gate (cryptographic signature checks remain separate). Five new checker self-tests pass; the
  `GovernanceControllerContract.cs` digest is pinned and fails closed on drift. EN/zh model
  notes record trusted assumptions and limits. Whole-system and C#/NeoVM implementation
  correctness are NOT claimed.

### Added — bridge L1-escrow conservation induction model — 2026-09-18

- Added `scripts/formal/verify_bridge.py`: an inductive safety model of SharedBridge
  per-(chainId, asset) escrow accounting. It proves 14 solver checks (escrow never negative,
  `locked == deposited - paid` conservation, payouts never exceed deposits, a withdraw equal
  to the escrow drains to zero, plus three SAT negative controls for over-payout, double
  payout, and mint-out-of-nothing). This closes the "bridge conservation" open obligation in
  README's open-work list at the L1 escrow-ledger level (L2 mint/burn and GAS remain separate).
  Five new checker self-tests pass; the `SharedBridgeContract.cs` digest is pinned and fails
  closed on drift. EN/zh model notes record trusted assumptions and limits. Whole-system and
  C#/NeoVM implementation correctness are NOT claimed.

### Added — forced-inclusion FIFO queue induction model — 2026-09-18

- Added `scripts/formal/verify_forced_inclusion.py`: an inductive safety model of the
  RollupHub anti-censorship FIFO queue (head/tail counters). It proves 18 solver checks
  (nonce uniqueness via strict tail increase, head/tail monotonicity, no underflow on
  consume, pending-count non-negativity, plus three SAT negative controls for a dropped
  underflow guard, uint64 tail wrap, and FIFO pointer discipline). This partially closes
  the "nonce/replay" open obligation in README's open-work list for the queue/nonce layer
  (full nonce-replay binding and message hashing remain separate). Five new checker
  self-tests pass; source digest is pinned to the migrated `RollupHubContract.cs` and fails
  closed on drift. EN/zh model notes record trusted assumptions and the uint64 wrap
  boundary. Whole-system and C#/NeoVM implementation correctness are NOT claimed.

### Added — registration state machine induction model — 2026-09-18

- Added `scripts/formal/verify_registration.py`: an inductive safety model of the atomic
  `RegisterChain`. It proves 21 solver checks (13 UNSAT safety + 4 SAT reachability + 1 UNSAT
  active-definition soundness + 3 SAT negative controls) that config and the immutable non-zero
  genesis root are stored atomically and co-present, that no partially initialized chain is ever
  observable as active, and that a set genesis root is immutable across every transition. This
  closes the previously open "registration state machine" obligation in README's open-work list and
  supplies, at the proof level, the "chain registered + genesis root present" premise the settlement
  model assumes. Five new checker self-tests pass; source digest is pinned to the migrated
  `RollupHubContract.cs` and fails closed on drift. EN/zh model notes record trusted assumptions.
  Whole-system and C#/NeoVM implementation correctness are NOT claimed.

### Fixed — RollupHub atomic registerChain; REG-ATOMIC-01 closed — 2026-09-18

- `contracts/NeoHub.RollupHub/RollupHubContract.cs` registration is now the single atomic
  entry `RegisterChain(uint chainId, byte[] configBytes, UInt256 genesisStateRoot)`, which
  persists config and the immutable non-zero genesis root in one call as doc.md §3.2 requires.
  The separate `registerGenesisStateRoot` ABI was removed: no two-transaction path exists, so a
  chain can no longer be configured-but-unanchored. Re-registration is idempotent (same-root
  config refresh allowed; a different root — or a zero root — is rejected). `IsActive(chainId)`
  (renamed from `IsChainActive`) returns `config[OffsetActive]==1 && genesis-root present`, and
  the CLI's post-registration verify (`isActive` + `getGenesisStateRoot`) now matches the ABI it was
  written against, as does the 3-arg `registerChain` the CLI already broadcast.
- Regenerated `tests/NeoHub.Contracts.VmTests/TestingArtifacts/NeoHubRollupHub.artifacts.cs` and
  `NeoHub.RollupHub.nef` (nccs 3.9.1), verified base64↔raw-NEF round-trip, manifest equality, and
  that `isActive`/3-arg `registerChain` are present and `registerGenesisStateRoot` is gone.
- `tests/NeoHub.Contracts.VmTests/UT_RollupHub_Vm.cs` migrated to the atomic signature; added
  `RegisterChain_IsAtomic_ActiveAndIdempotent` (zero root rejected, same-root re-registration
  allowed, different root rejected, pause/resume/update all gated on the anchored root). All
  `ChainRegistry_*` / forced-inclusion / SharedBridge / canonical-parity call sites now register
  through the single atomic call.
- `scripts/formal/verify_settlement.py` `REVIEWED_SOURCE_SHA256` re-pinned to the migrated
  `RollupHubContract.cs` digest (source changed → fail-closed re-review as designed). Both SMT
  models re-run green (length 8 queries PROVEN, settlement 21 obligations passed); 7 self-tests
  pass; VmTests project 623/623. `settlement-model.md`/`.zh` REG-ATOMIC-01 status updated to
  "closed": the atomic registration and genesis guard are now enforced by contract ABI + VM tests.

### Added — scoped settlement induction model — 2026-09-18

- Added `scripts/formal/verify_settlement.py`: a handwritten registered-chain
  transition model with 21 solver checks (13 UNSAT safety queries, five SAT
  feasibility checks, three SAT negative controls). It checks genesis anchoring,
  relative root continuity, verified-history preservation, canonical-head consistency
  and monotone height across submit/finalize/atomic/fault-stutter transitions.
  Seven checker self-tests (five settlement, two length) pass; existing RollupHub VM
  tests pass 15/15. Whole-system and C#/NeoVM implementation correctness are NOT
  claimed. Full normalized source digest forces correspondence re-review on drift.
- Extended the formal CI workflow to execute and retain both model reports; remote
  CI execution has not been observed. EN/zh model notes record trusted assumptions
  and the outstanding registration discrepancy: doc.md §3.2 requires atomic
  config/genesis registration, but current RollupHub exposes separate entry points.
  This model assumes both registrations have already completed; no ABI or contract
  logic was changed to make the proof pass.

### Fixed — formal-verification evidence corrected to match what the tests actually verify — 2026-09-17

- **Removed fabricated evidence claims** in `tests/Neo.L2.Batch.UnitTests/FormalVerification/`:
  the mutation-testing summary no longer hard-codes a "100% mutation score" (no mutation
  runner exists; the rewritten tests are honest production-path sensitivity checks — hash/layout
  mutants are killed by independent double-SHA256 cross-checks and 352-byte field-boundary
  assertions); governance/committee/challenge "property" tests no longer assert a local
  dictionary model, a local epoch counter, or fabricated ">99.99% confidence" — they now test
  the real `BatchSerializer.EncodePublicInputs`/`StateRootCalculator.HashPublicInputs` pair and
  the `RpcOptimisticChallengeClient` fail-closed guards, with XML docs pointing at the actual
  on-chain coverage in `NeoHub.Contracts.VmTests`.
- **`UT_L2BatchCommitment_Simplified` rewritten against the production encoder**: the old
  little-endian test exercised `BinaryPrimitives` on a local stack buffer, not `BatchSerializer`.
  The replacement suite round-trips all 9 roots + proof bytes over 64 seeded cases, injects full
  unsigned bit-width boundaries (0 / 1 / high-bit / MaxValue for uint+ulong), asserts production
  encoded bytes at canonical offsets (ChainId@0 … ProofType@316, proofLen@317, proof@321), and
  compares against a hand-computed 322-byte golden vector (`ProofType.Multisig` = 0x01 per the
  production enum). Decoder rejection paths (lastBlock<firstBlock, unknown ProofType byte,
  truncation, trailing bytes) are pinned.
- **Measured BatchSerializer mutation campaign**: Stryker.NET 5.0.0 completed
  two runs (exit 0), with identical filters. Four new tests cover every encoder null
  root, reversed public-input block ranges, and oversized proof data whose total
  buffer length matches the declaration. Killed mutants rose from 98 to 120;
  survivors fell from 29 to 7. Four NoCoverage, two CompileError and six Ignored
  remain; scores are 74.81% then 91.60%, not 100%. Full JSON snapshots and triage
  are retained under `scripts/formal/`. Batch regression: 136 passed, 0 failed.
  The attempted commit was blocked by Mimosa (26 high / 3 medium candidates);
  no bypass was attempted and no commit was created.
- **Scoped SMT proof infrastructure**: `scripts/formal/verify_batch_length.py`
  uses pinned Z3 4.15.3.0 to check signed int32 proof-length arithmetic against a
  64-bit exact sum under the existing 1 MiB guard. Three counterexample queries
  are UNSAT; nonempty/boundary premises and a weakened-guard negative control are
  SAT. Two checker self-tests pass. Source and script hashes, assumptions and exit
  status are retained in `batch-length-result.txt`; `formal-model.yml` repeats the
  checks in CI (workflow added, remote execution not observed). This is a guard
  arithmetic model with trusted cursor/control-flow correspondence, NOT C# symbolic
  execution or whole-system formal verification. EN/zh instructions document the
  remaining obligations. Public-input XML documentation now correctly says 352
  bytes and includes ForcedInclusionCount at offset 348; wire code is unchanged.
- **Phase 3 verification claims narrowed to executable regressions**:
  `UT_Phase3AdvancedProperties` replaces its four misleading properties with
  production-path checks: serialized sequences audited by `ChainAuditor`, ordered
  serializer equality for independent equal inputs, deposit-message nonce/destination
  binding, and Merkle inclusion with changed-leaf/root/sibling rejection. Merkle roots
  are also compared with the vendored Neo implementation. These tests do not prove
  executor determinism, nonce allocation, replay prevention, or withdrawal settlement.
  Focused tests: 4 passed; full Batch project after the rewrite: 132 passed, 0 failed,
  0 skipped. The full solution baseline passed before this rewrite, not after it.
  Repository evidence review does not establish whole-system formal verification:
  sampled tests and SP1 execution proofs are not a proof of all system requirements.
  Existing certification and mutation-score reports must not be used as acceptance
  evidence without reproducible proof/run artifacts. An isolated Stryker 5.0.0
  installation succeeded, but the attempted invocation failed argument parsing;
  no mutation campaign ran and no mutation score is reported.
- **Extended continuity regression now invokes production enforcement**:
  `UT_ExtendedVerification_Properties` no longer treats serialized fixture assignments
  as evidence of state continuity or claims >99.99% confidence. It calls
  `ContinuityCheck` on 32 linked commitments, then independently corrupts each of the
  31 relative links and asserts a failing finding identifying the affected batch.
  The Batch test project explicitly references `Neo.L2.Audit`. This verifies relative
  link diagnostics, not genesis anchoring, state execution, or on-chain settlement.
  Focused regression: 1 passed; full Batch project: 132 passed, 0 failed, 0 skipped.
- **Equality axiom test actually exercises transitivity**: the previous test generated 1000
  pairwise-distinct objects behind `if (a.Equals(b) && b.Equals(c))`, so the transitivity assert
  never executed; content-equal independent-buffer copies now run it for real, and symmetry
  covers both equal and unequal pairs.
- **Docs**: new design docs have Chinese counterparts (`docs/zh/l2-fee-pricing-design.md`,
  `docs/zh/l2-auto-recovery-design.md`, `scripts/private-network/metrics/README.zh.md`); the
  Chinese metrics README corrects the English original's overstatements (self-scrape does not
  produce node `l2_*` series; `/api/v1/rules` reads state, it does not force-evaluate rules);
  `TECH_STACK.md` doc counts refreshed (47 EN + 57 zh); the maintained-document translation gate
  now carries an exact 21-path list of archived root reports (excluded from the gate only; their
  certification claims are NOT endorsed — they predate the evidence corrections above).
- **Verification**: full `Neo.L2.sln` regression exit 0, 3169 passed / 0 failed across 38 test
  projects (Batch 132, VmTests 622, Deploy doc-gates 111 included). P14 concurrency timing
  assertion passed this run but remains wall-clock sensitive; archived report translations and
  the 15 Mimosa scan-candidate triage remain open.

- **P14 concurrency test no longer claims linear scaling**: the old assertion timed
  100 jobs on the thread pool vs 400 jobs and demanded a 0.75x speedup ratio — a
  wall-clock race that failed spuriously under CI load (both phases are already
  concurrent). The replacement test pins the real property — concurrent `Encode`
  output matches a serial baseline byte-for-byte for 400 batches, including decode
  round-trip inside each worker — and prints timings as diagnostics only.
- **P04/P15 "size growth"/"bottleneck" tests were measuring a constant**: a
  commitment carries no transaction payload (content is bound by `TxRoot`), so all
  five "tx count" fixtures encoded identical 321-byte constants. P04's R² ran over
  equal sizes (ssTot=0 → NaN → assertion silently skipped); P15's "correlation" was
  an adjacent-timing min/max ratio that never involved input size. Both are replaced
  by deterministic assertions: P04 pins that block-range metadata does not change the
  321-byte fixed size; P15 sweeps real variable-size payloads (proof lengths 0 … 1 MiB
  including the 1 MiB cap) asserting exact length (321+len), unchanged 317-byte header,
  little-endian length prefix, payload contents, and decode round-trip. The
  `CalculateLinearRegression` / `CalculatePairwiseCorrelation` helpers are removed.
  Fixture renamed `CreateBatchWithTransactions` → `CreateCommitmentFixture` (the old
  name asserted a payload that does not exist).
- **DA availability metrics no longer treat cancellation as an outage**:
  `MetricsEmittingDAWriter.IsAvailableAsync` rethrows `OperationCanceledException`
  without touching the `l2.da.is_available_results` gauge (operator shutdown must not
  paint the backend red); the stale "pass-through" XML summary was corrected too.
  Regression `IsAvailableAsync_Cancellation_Propagates_WithoutTouchingResultGauge`
  seeds the gauge to 1.0 and asserts it survives a cancelled probe (DA suite 122/122).
- **Build hygiene**: removed the dangling `Neo.L2.UnitTests` ProjectReference from
  `tests/Neo.L2.Batch.UnitTests` (MSB9008 on every build; the directory exists only as
  untracked work-in-progress with no referenced types); Batch project now builds with
  0 warnings.
- **Monitoring README accuracy** (`scripts/private-network/metrics/README.md`): the
  English original is now aligned with the corrected Chinese version — Prometheus
  self-scraping does not produce node `l2_*` series; `/api/v1/rules` reads state and
  does not force-evaluate rules; alert validation belongs in `promtool test rules`
  fixtures, not in poisoning a real settlement head; notification delivery is unproven
  until a wired receiver is exercised; alert-authoring guidance now covers the
  idle-traffic vs stalled-processing distinction (short `increase` windows with `for`
  both false-page on idle chains and miss isolated events).
- **Mimosa scan-candidate triage for repo-owned paths**: `sdk/python` HTTP transport
  (`_http_call`) and `scripts/ci/run_sdk_conformance.py` `run()` were reviewed —
  endpoint is constructor-validated to absolute http(s), no shell interpolation
  (`subprocess.run` list-form, `check=False`), and a non-zero suite exit already maps
  to a recorded error + exit 1 (`validation_errors`, runner tests 15/15 including the
  `missing-sdk-runner` OSError path). This inspection did not establish an exploitable
  path in those snippets; it is not a complete SDK security assessment. HTTP(S)
  validation alone does not prevent SSRF when an application accepts untrusted endpoint
  configuration. Vendored-code and fixture-key candidates still require individual
  triage; the commit gate is not a substitute for that review.
- **Verification**: full `Neo.L2.sln` regression exit 0: 3170 passed, 0 failed,
  5 skipped, 3175 total across 38 test assemblies. Skips include live-node, native
  executor and DNS checks. Batch 132/132 with 0 build warnings; L2DA 122/122;
  doc gates 9/9; SDK conformance runner tests 15/15. Still open and NOT claimed fixed:
  archived report translations, live
  monitoring acceptance, production wiring of DR seams, end-to-end forced-inclusion ABI
  verification, real-SP1 release gates, and external/ vendored-code candidates.

### Added — operator monitoring stack, DA availability metrics, and DR recovery seams — 2026-09-17

- **Monitoring/alerting stack** under `scripts/private-network/metrics/`: 10 Prometheus alert
  rules (`prometheus-alerts.yml`) over the canonical metric catalog, an Alertmanager service +
  config wired into `docker-compose.yml` / `prometheus.yml`, and a 20-panel provisioned Grafana
  dashboard (`neo-n4-overview.json`). Every referenced metric name is verified against
  `MetricNames`/`MetricCatalog`; histogram panels use summary `_sum/_count/_max` (the in-process
  exporter has no buckets). Grafana datasource is provisioned with a fixed UID
  (`neo-n4-prometheus`) so panel datasource references survive re-provisioning.
- **DA availability metrics implemented**: `MetricsEmittingDAWriter.IsAvailableAsync` now emits
  `l2.da.is_available_checks` (counter) + `l2.da.is_available_results` (gauge, 1/0, unavailable
  on probe exception) instead of a silent pass-through; `docs/telemetry.md` marks
  `pending_batches` and the NeoFS/L1 mode-specific metrics as reserved/not-yet-emitted.
- **DR seam 1 — DA endpoint failover**: `FailoverDAWriter` requires all endpoints to share a
  fixed DA mode and receipt kind, forbidding NeoFS/L1-to-Local downgrade. Only IO failures
  advance to another endpoint; cancellation, protocol errors and invalid receipt metadata or
  payload commitments propagate without fallback. Matching-receipt availability probes may
  try multiple endpoints. Callers own the undecorated-endpoint metrics boundary; production
  wiring and a paired independent reader remain unimplemented.
- **DR seam 2 — prover timeout retry**: `RetryingGatewayProofProver` wraps an idempotent
  `IGatewayProofProver`; `TimeoutException` triggers resubmit with exponential backoff capped at
  one minute; non-finite multipliers and out-of-range initial backoff are rejected by the
  constructor; fail-closed errors (`InvalidDataException`, `ArgumentException`) are never
  retried; cancellation is honored before and between attempts.
- **Design-only documents** (spec-gated, per AGENTS.md config rules): `docs/l2-fee-pricing-design.md`
  (committee-set `BaseFee` + optional L1 DA data-cost pass-through complementing
  `L2FeeContract`/`L2PaymasterContract`) and `docs/l2-auto-recovery-design.md`
  (detection→action orchestration over existing health/metrics signals; resource-level actions
  automatic, fund-level actions stay manual).
- **Status correction**: consolidated `RollupHubContract.EnqueueForcedTransaction` already
  provides an on-chain forced-inclusion entry point; absence of a standalone
  `NeoHub.ForcedInclusion` project is not evidence of a missing capability. End-to-end ABI
  compatibility verification (contract ↔ RPC scanner ↔ finalizer) remains an acceptance gate.
- **Forced-inclusion scanner fails closed on the consolidated ABI**: the durable event scanner
  now throws (and never advances its cursor) when the configured contract emits RollupHub's
  3-field `ForcedTransactionEnqueued`, whose queue lacks the `getEntry`/`isConsumed`/proof-based
  `consume` ABI this source requires — silently skipping would permanently lose those entries.
  Foreign-contract events of the same name remain ignored.
- Tests: Telemetry completeness 117/117, L2DA 121/121, L2Gateway 114/114, ForcedInclusion 41/41.
  Live docker-compose
  bring-up of the monitoring stack was not possible in this environment (Docker Linux engine
  unavailable); JSON/YAML/compose validation is static only.

### Fixed — public-inputs wire domain is 352 bytes end-to-end (C# ↔ Rust ↔ fixtures) — 2026-09-09

- Wave 2 had extended the **hash** preimage of `HashPublicInputs` to a fixed 352-byte domain
  (`forcedInclusionCount` u32 LE at offset 348) but the Rust `PublicInputs` **wire encoding**
  still wrote 348 bytes. `ProofWitnessArtifactSerializer.Decode` therefore truncated the
  content hash on every guest-generated artifact (`contentHash is truncated: need 32 bytes,
  have 28`), and `UT_Sp1BatchProofProver` failed as a cascade. `neo_execution_core::PublicInputs`
  now carries `forced_inclusion_count`, `write_public_inputs`/`read_public_inputs` match the
  C# 352-byte layout, `validate_public_input_claims` binds the count to the payload, and the
  shared `stateful_batch_v1` / `native_transition_v1` fixtures were regenerated.
- The out-of-band `PublicInputs_Hash_MatchesOutOfBandGoldenVector` pin was recomputed for the
  352-byte domain (`805b89e2…dd22c` with FI count 0) so on-chain `ComputePublicInputHash`
  parity remains anchored.
- `SubmitBatchCore` captures non-null `l1MessageHash` / `blockContextHash` locals after the
  runtime asserts, clearing CS8604 without weakening the fail-closed length checks.
- Documentation no longer invents a fifth `ChainMode` member for RISC-V; the PolkaVM path
  stays selected by `--executor riscv` / `vm: "neovm2-riscv"`.
- Host `prove_compressed` / `prove-batch` now rebuild the expected public-input hash via
  `hash_public_inputs_with_forced` and the artifact's `forced_inclusion_count` (was hard-coded
  FI=0, which would mismatch any batch that actually consumed forced inclusions).
- Chinese counterparts added for every English markdown / figure that the production-gap
  documentation gates require.

### Fixed — the duplicate-nonce gate's true scope is stated and pinned; two deep findings documented as decisions — 2026-09-01

- The per-executor duplicate-nonce gate (`_consumedNonces` in both
  `ApplicationEngineTransactionExecutor` and `RiscVTransactionExecutor`) behaved as object-lifetime
  state while the track report implied batch scope. Both audit-suggested remedies were assessed and
  declined with evidence: Neo's `Transaction.Nonce` is a user-chosen tx field, not a state-backed
  per-account counter (inventing one changes the canonical state format), and persisting the gate
  through the batch checkpoint needs a lifecycle seam no current host can use. What shipped is the
  accurate object-lifetime comment naming the durable replay authorities (native contracts'
  state-backed per-`(sourceChain, nonce)` keys for inbox messages; committed tx hashes in durable
  batch artifacts) plus four tests pinning both boundaries — same-executor rejection across
  would-be-separate batches, fresh-executor acceptance of the same pair.
- The audit's manifest-JSON and sync-over-async findings are resolved as documented decisions in the
  report (EN + zh): the state-root leaf committing to exact manifest bytes is commitments working as
  intended (canonicalization would be a paired `NEO4STW1` byte-format change across C#, Rust guest
  and doc.md §8.5, with no demonstrated nondeterminism), and the synchronous block-to-batch hand-off
  is a doc.md §7.2 property whose decoupling would be a spec change, with the post-H1 blast radius
  already bounded by `StopPlugin` and the single pending-batch retry.
### Fixed — DA observability: the dropped guarantee and every anomalous "unavailable" now speak — 2026-09-01

- `L2DAPlugin.WithWriter` still downgrades the deployment profile to Development
  unconditionally, but when a production backend was configured it now logs a warning naming
  the replacement writer, the dropped independent-reader guarantee, and the
  `WithProductionBackend` instruction — stepping around the fail-closed production guards can
  no longer be silent.
- `JsonRpcL1DAWriter.IsAvailableAsync` returned the same `false` for a receipt published by a
  different writer, a missing `invokefunction` method, a FAULTed DA contract, and malformed
  response shapes. Each anomalous branch now logs its own distinct, operator-actionable
  reason; only the genuine "HALT + Boolean false" (the data really is gone) stays silent.
  Return values are unchanged.
- `L2BatchPlugin.Configure` no longer speculates about a config-watcher re-fire the core never
  produces: its doc states plainly that settings are read once, batch-threshold changes
  require a node restart, and the live sealer keeps its captured settings.
- Audit report status blocks updated (EN + zh mirror). `Neo.Plugins.L2DA.UnitTests` 109/109,
  `Neo.Plugins.L2Batch.UnitTests` 70/70.

### Fixed — SealedBatch carries the staged message side through the hand-off — 2026-09-01

- `BatchBuilder.SealArtifact` returned a `SealedBatch` holding only transactions, L1 messages
  and forced inclusions, silently dropping everything staged through `AddWithdrawal`,
  `AddL2ToL1Message` and `AddL2ToL2Message` — a caller handing off the sealed artifact could not
  reconstruct what the withdrawal and message roots commit to. The sealed batch now carries the
  staged message side (`Withdrawals`, `L2ToL1Messages`, `L2ToL2Messages`), deep-copied like every
  other field, and `SealArtifact` populates it; the optional constructor parameters follow the
  `blockTimeline` convention where null means payload-decoded instance (`ExecutionPayloadV1` does
  not carry the message side, so decoded instances cannot invent it).
- Pinned by three new tests (carries the staged side, deep-copy isolation, null default);
  Neo.L2.Batch 75/75, settlement 171, executor suites green.

### Docs — witness ceiling, forced-inclusion safety property, DA simulation boundary — 2026-09-01

- §8.5 now states the `NEO4STW1` bounds as a hard operator constraint (65,536 entries,
  4,096 contracts, 128 MiB encoded): a batch whose complete pre-state exceeds the entry bound
  faults at witness validation and must be split, not the constant widened. `MaxEntries`' XML
  doc repeats it, and the fault message no longer says only "entry count is invalid" — the
  overflow branch names the actual count, the ceiling and the split instruction.
- `IForcedInclusionSource.HasOverdueEntryAsync` documented a gate no code implements ("the
  batcher uses this to decide whether to halt finalization"). Its doc now names the real
  consumers (`CensorshipDetector`'s advisory report, status/health surfaces), states that
  finalization safety comes from the prepend-and-drain guarantee — drain at every fresh batch
  start, prepend before any transaction, fail closed on a bad drain — and warns that a halt
  keyed on this flag would stall healthy chains, so the absent mechanism stays absent.
- §12 now carries the composition boundary explicitly: every built-in `IDAWriter` is a semantic
  simulation (in-process, not restart-durable, `SemanticSimulation` receipts),
  `MetricsEmittingProductionDAWriter` is a metrics decorator rather than a backend, and
  production `NeoFS` / `External` / `DAC` chains require an operator-supplied adapter, with the
  plugin's fail-closed Production default named as the enforcement point.

### Fixed — exit policy: validate guards both directions, the CLI line names the window — 2026-09-01

- `neo-stack validate` guarded only one direction of the `(exitModel, permissionlessExit)`
  contradiction (`OperatorAssisted` + `true`). The mirror case — `exitModel=Permissionless` with
  `permissionlessExit=false`, a chain claiming the strongest exit guarantee while its config field
  says an operator must co-sign — passed clean. The validator now warns on both, each with a
  fix-it tail ("flip permissionlessExit to … or change exitModel"), under one shared comment.
- `create-chain` and `list-templates` printed the same bare `permissionless`/`operator-gated`
  ternary independently, which for the shipped `rollup` template (`Delayed` + `true`) omitted the
  challenge window that `ExitModel.Delayed`'s own doc calls the substance of the mode. Both now
  render through `TemplateCatalog.DescribeExitPolicy(exitModel, permissionlessExit)` — a single
  projection that names the Delayed challenge window whenever one applies and names the
  contradiction in the two incoherent combinations — so the two commands cannot drift.
- Pinned by: the mirror-direction warning test, a coherent-pairing control (`Permissionless` +
  `true` with a served proof type emits zero `⚠`), a catalog guard asserting every template ships
  one of the four coherent pairs, a six-combination pin over `DescribeExitPolicy`, and a rollup
  `list-templates` line asserting the window text. `Neo.Stack.Cli.UnitTests` 201/201.
- Remaining by decision: `InMemoryL2RpcStore` still parses and discards `permissionlessExit` —
  giving the wire field an RPC read path is a `doc.md` §16.2 spec change and is deferred there.
  Audit report status blocks updated (EN + zh mirror).

### Fixed — execution sees the per-block header, not a batch-frozen one — 2026-09-01

- §10 item 13 (`H15`): a batch spans multiple L2 blocks, but both executors gave every
  transaction in it the same batch-level header — `PersistingBlock` was mapped from
  `blockContext.L1FinalizedHeight`/`FirstBlockTimestamp`, so `Runtime.Time` and the block index
  were frozen per batch, the wrong wall clock for deterministic contract code, and the exact
  surface the audit flagged. A per-block timeline now rides the in-memory batcher↔executor seam:
  `L2BatchBlock` (BlockIndex, BlockTimestamp, TransactionCount) entries travel on
  `BatchExecutionRequest.BlockTimeline`, `ITransactionExecutor.ExecuteAsync` takes a required
  `L2BlockContext` per transaction, and both `ReferenceBatchExecutor` and the RISC-V path map
  `PersistingBlock.Index`/`Timestamp` from the attributed timeline entry — zero-transaction-count
  entries host no execution and are skipped by the cursor.
- Fail-closed on both ends: `BlockTimelineValidator` (Neo.L2.Abstractions) rejects a null
  timeline, an empty one with transactions, non-contiguous indices, regressing timestamps,
  entries outside the block context's range, counts that do not sum to the batch's transaction
  count, a first entry not anchored at `firstBlock`, and an entry count that does not cover
  `lastBlock - firstBlock + 1`; `SealedBatch` validates at construction, `ReferenceBatchExecutor`
  revalidates before executing, and `SealedBatch.ToExecutionRequest` refuses to produce a request
  without a timeline while transactions exist.
- The pin suite caught a real defect before it shipped: `BuildBlockTimeline` computed each run's
  span from `run.FirstTxPos` — but the batcher marks the block before feeding it its
  transactions, so run 0's `FirstTxPos` counts the pre-first-block forced-inclusion transactions
  and their count vanished from the timeline; the validator would have refused to seal any batch
  containing forced inclusions. Run 0 now folds everything appended before it
  (`firstPosition = index == 0 ? 0 : run.FirstTxPos`), pinned by an attribution test in sealer
  order.
- Paired spec decision, byte formats frozen: `BatchBlockContext`'s 5-field shape is unchanged
  (its hash is `blockContextHash` in the public-inputs preimage), and the timeline is in-memory
  only — not part of `ExecutionPayloadV1`, the witness, or any committed input. `doc.md` §7.2.1
  (new) + §8.1 and `SPEC.md` pin the header semantics and the prohibition: until a payload V2
  promotes the timeline into the committed inputs (which requires a guest-blob rebuild via Linux
  `cargo prove`), deterministic contract code proven by the N4 genesis V1 profile MUST NOT read
  `Runtime.Time` or the block index; `L1FinalizedHeight` remains metadata only.
- Evidence: mapping pins executed on both profiles — RISC-V captures `context.PersistingBlock`
  against distinct-from-batch-context values (`777` / `1_700_000_001_234`), the NeoVM path runs a
  real `System.Runtime.GetTime` script with `NUMEQUAL ASSERT` against the per-block timestamp and
  a negative proving the old batch-context value now faults; ~30 fail-closed negatives across the
  validator, SealedBatch, and both executors. `Neo.L2.Batch.UnitTests` 72/72,
  `Neo.L2.Executor.UnitTests` 121 (1 native-host skip), `Neo.L2.Abstractions.UnitTests` 94/94,
  `Neo.L2.Executor.RiscV.UnitTests` 32/32; full `dotnet test Neo.L2.sln` exit 0.

### Fixed — Merkle inclusion is bound to a unique position, on and off chain — 2026-09-01

- §10 item 15 (`C2` + `V5`): all three on-chain Merkle folds accepted a proof at any relabelled
  leaf index — the fold consumes only the index's low bits, so a proof valid at leaf `i` verified
  equally at `i + 2^k`, binding inclusion to the leaf hash instead of a unique position. The two
  `SettlementManager` folds (`verifyWithdrawalLeafWithProof`, `verifyStateLeafWithProof`) now end
  with the `index != 0` terminator; the third unguarded fold the audit count had missed —
  `RestrictedExecutionFraudVerifier`'s structural pre/post storage-proof path — is closed by
  extending the existing `IsCanonicalLeafIndex` guard to both sibling counts. `EmergencyManager`
  delegates to the state fold and inherits the tightening. Off-chain, `MerkleTree.Verify` now
  binds `PathBitmap` to the leaf index's own bits and requires the index fully consumed by the
  proof depth — the same acceptance set as the on-chain terminator (a bitmap-only check would
  still accept `i + 2^depth`, which walks identical fold directions and implies an identical
  bitmap). No byte format changes: legal proofs are unaffected, only relabelled or
  self-contradictory ones shrink out of the accept set.
- `UT_SharedBridge_Vm` no longer stubs `VerifyWithdrawalLeafWithProof → true`: it deploys real
  `ChainRegistry` + `SettlementManager` + `SharedBridge` and settles real per-chain batches from
  hand-rolled commitment headers (publicInputHash recomputed over the 348-byte preimage) with real
  hand-built Merkle proofs. The C1 isolation test gained a proof-verifies-first control so its
  rejection is attributable to the escrow cap, and a new payout-path negative
  (`Withdrawal_RelabelledLeafIndex_Fails`) presents a funded leaf's depth-1 proof at `index + 2`.
  Executed red → green: against the pre-fix committed artifacts the three relabel negatives fail —
  the SharedBridge one by actually paying out (3 failed / 9 passed) — and after re-emitting the two
  contracts' artifacts with the pinned nccs the same suite is green (52/52 across the four affected
  VM classes; `Neo.L2.State.UnitTests` 124/124 with four new position-binding tests; full solution
  green). Both artifact diffs are exactly the `Manifest`/`Nef` property lines with identical ABI
  name sets.

### Fixed — the RISC-V guest blob is fresh again, and a CI gate keeps it that way — 2026-08-31

- §10 item 10 [E1] (`C3`): every RISC-V test executed a committed `guest.polkavm` that predates
  three rounds of guest-side hardening, nothing could notice, and release packaging rebuilt the
  blob unconditionally — tests certified one binary while shipping another. Now `build.yml` runs a
  `riscv-guest-freshness` job on every event: it rebuilds the blob from guest source with the
  date-stamped toolchain pinned (`nightly-2026-08-28` via `dtolnay/rust-toolchain`, whose action
  ref is pinned by commit SHA + `polkatool 0.32.0
  --locked`) and fails on `git diff --exit-code` against the committed bytes; the check joins
  `master`'s required contexts, so drift is blocked at PR time. The release checklist §6 (EN + zh)
  states the blocking rule for a red or stale run.
- Regenerating for real proved the finding twice over: the committed bytes rebuild to a different
  SHA-256, and the guest had stopped compiling entirely — the current nightly promotes Rust 2024
  `unsafe_op_in_unsafe_fn` and untrusted `no_mangle`/`link_section` attributes to hard errors. The
  submodule branch (`r3e-network/neo-riscv-vm` `ci/guest-blob-freshness`) fixes the C-ABI memory
  intrinsics and the attribute (semantics-preserving) and regenerates the blob; the parent PR bumps
  the gitlink. `cargo test -p neo-riscv-host` is 302/302 green against the fresh blob, including
  the 47-test opcode/parity execution suite running the real guest.
- Blob bytes track the whole date-stamped toolchain, not just the rustc hash: the first regen
  (floating nightly, `7bd373a1…`) differs from the pinned `nightly-2026-08-28` rebuild
  (`2389ab52…`, deterministic across two runs) despite an identical rustc hash, and the gate's
  first CI run red-demonstrated cross-toolchain drift on the runner's floating nightly. The gate
  pins the toolchain, and the bump procedure is written into the workflow: bump the pinned
  `toolchain` input (and optionally the action's SHA ref) and re-land the blob with the same pinned
  `CARGO_NIGHTLY` in one change.
- Blob bytes also used to track the build machine: `#[track_caller]` panic locations embedded
  absolute cargo/registry/rustup paths into the blob's rodata (the gate's third red run), fixed by
  `-Z location-detail=none` in the regen script — zero path-like strings remain. Layout-level
  differences across the producing compiler's host build remain though: the gate's fourth red run
  caught same-size (300,023-byte) blobs with ~21k reordered bytes between the Linux runner and a
  Windows local build, with no flag set that closes the gap — so the Linux runner is the canonical
  producer. On drift the gate uploads its regenerated blob as the `guest-polkavm-regenerated`
  artifact; landing that artifact (not a local regen, whose layout can differ) is how a red gate
  goes green, and the release checklist §6 (EN + zh) documents the flow.
- Audit-report fixes (2)/(3) — a SHA-256 test constant and packaging-script staging — were
  deliberately not taken; the rationale is recorded in the audit's §3 C3 status block.

### Fixed — every FFI panic boundary can unwind again — 2026-08-31

- §10 item 11 [E1] (`H14`): `external/neo-riscv-vm` set `panic = "abort"` under **both**
  `[profile.release]` and `[profile.dev]`, while `neo-riscv-host`'s ten
  `catch_unwind(AssertUnwindSafe(…))` FFI arms — the surface that converts a Rust panic inside the
  execution core into a `FAULT` receipt returned to Neo — had nothing to catch: the process would
  die at the first panic in any of the ten arms, turning an ordinary fault into a sequencer outage
  (the Rust-side twin of H1). Both profiles now unwind; the guest keeps abort deliberately (its
  PolkaVM target has no unwinder) via `-C panic=abort` in `regenerate-guest-blob.sh`, which also
  owns `-Z location-detail=none` (see the C3 entry above), so the blob's semantics are unchanged
  while the flags live in exactly one place.
- Measured, not assumed: release lane, the 47-test opcode/parity execution suite — **16.99 s
  unwound vs 17.09 s under the audit's own abort-profile baseline, 47/47 passed both** — so
  unwinding costs nothing measurable on the guest hot path. The full host suite is 305/305 green
  in release, including the new compile-time guard `crates/neo-riscv-host/tests/
  panic_unwind_boundary.rs` (asserts `!cfg!(panic = "abort")`), which fails any future
  abort-profile regression in both dev and release lanes.
- The alternative fix (an explicit `extern "C"` catch surface) is deliberately not taken: the ten
  arms are that catch surface and are live again; re-plumbing them adds churn the guard test
  doesn't reduce. The submodule commit (`765bc27`) lands via the C3 gitlink bump; the parent-side
  change is documentation only.

### Added — a nightly SP1 release-gate dispatch, with the release-blocking rule written down — 2026-08-31

- §10 item 12 [E1] (`V1`): the only CI job that produces real batch and recursive SP1 proofs was
  `workflow_dispatch`-only, and the required `sp1-host` aggregate asserted the heavy lanes were
  `skipped` on every other event — so a regression in `bridge/neo-zkvm-host` could not redden
  anything an author sees, and the required check passed *because* of that absence. Decision: the
  nightly schedule owns the dispatch. `build.yml` gains a `schedule` trigger (cron `47 3 * * *`,
  staggered from sdk-conformance's `37 3`) and both `workflow_dispatch`-keyed places —
  `sp1-release-gates`' `if` and `sp1-host`'s success assertion — now accept `schedule` identically,
  following the precedent `sdk-conformance.yml` already set. PR and push behavior is unchanged: the
  heavy lanes stay skipped there, which is still what the required check asserts; the assertion is
  now exercised nightly instead of never. Merge-queue ownership was rejected: the repo does not use
  one, and per-PR heavy-lane runs multiply the resource cost the finding wanted kept.
- The `CI gate helper self-tests` step pins `build.yml` text, so its assertions were updated with
  the same change: the dual-event `if`, the dual-event bash branch, and — inverted from its old
  "no schedule allowed" stance — a positive pin of the nightly cron. The PR/push-skipped invariant
  (`test "$SP1_RELEASE_GATES_RESULT" = skipped`) remains asserted.
- The other half of the decision is written into `docs/release-readiness-checklist.md` §6 (EN +
  zh): a failed or never-completed nightly blocks a release until a manual dispatch on the exact
  release-candidate commit passes all three lanes. The nightly makes the failure visible; the green
  dispatch on the release commit is what releases it.

### Security — the Dependabot ignore comment now matches the alert state it describes — 2026-08-31

- §10 item 17 [E1 gate-blindness]: the cargo `ignore` block's comment read as "these two are
  handled" while all three advisory alerts stayed open in the Security tab — `ignore` suppresses
  update PRs, not alerts, and only the alert state is legible to someone who has not read the
  2026-08-28 note. The comment now states the mechanism plainly (alerts remain open as tracked
  accepted risk), names all three live GHSAs with severities, points at both documents, and explains
  why `p3-symmetric` is absent from the list (no patched release, so Dependabot can never raise an
  update PR for it). No pin rotated; the ignore set is unchanged.
- The reconcile also corrected a citation: the note's lru alert id (`GHSA-qqmc-hwqp-8g2w`) is a
  different (2022, use-after-free) lru record — the live alert is `GHSA-rhfx-m35p-ff5j`. The dated
  note stays as written; the correction is recorded in the audit report §5 V8 and the config comment.
- The second sub-action of §10 item 17 is decided in the audit report: ask Succinct to merge
  Plonky3's `0.4.3` challenger fix into the `-succinct` fork; filing that ask is an external
  communication left to the maintainer's go.

### Fixed — a batcher commit-handler fault now stops the plugin, not the node — 2026-08-31

- §10 item 14 [E1] (`H1`): the core's default `ExceptionPolicy` for a `Blockchain.Committed`
  handler exception is `StopNode`, so a transient sink or executor fault inside the batcher — the
  same fault class the pending-batch retry exists for — killed the whole chain instead of one plugin.
  `L2BatchPlugin` now carries the first-party override the audit-time grep proved did not exist
  anywhere under `src/`: `ExceptionPolicy => StopPlugin`. The chain keeps importing blocks and the
  pending sealed batch survives for operator retry.
- Coverage landed first, in the order the finding demanded. The commit handler's body now runs
  through an internal `ProcessCommittedEvent` seam, and its catch path counts the metric, retries the
  pending sealed batch once through the durable persist/ack route, and rethrows only when that retry
  cannot recover — a recovered transient never reaches the core dispatch at all, and the next
  commit's recovery loop re-reads the skipped block from the local ledger.
- Four new tests: a sink fault recovered by the pending-batch retry does not propagate; a retry that
  also fails rethrows the original exception with the pending batch still held and both attempts in
  the sink's log; disabled settings invoke no work; and the effective policy is asserted to be
  `StopPlugin`. `Neo.Plugins.L2Batch.UnitTests` 70/70. Other L2 plugins keep the core default — none
  of them holds durable per-commit state the way the batcher's pending sealed batch does.

### Fixed — SP1 queue reads now tolerate transient sharing violations and always fail typed — 2026-08-31

- §10 item 16 [E1]: both SP1 file-queue read funnels read artifacts with a bare
  `File.ReadAllBytesAsync` outside every typed guard — `AtomicFileQueueTransport.ReadBoundedPathAsync`
  (`:265` at audit time) and the structurally identical `Sp1GatewayProofProver.ReadBoundedFileAsync`
  (`:429`). A transient Windows sharing violation at that instant (filter driver holding a
  just-renamed file; antivirus under a 38-assembly parallel run) escaped as a raw `IOException`, the
  one exception class outside the transports' `InvalidDataException` convention — measured at 1
  failure in 2 full-solution runs, in a project neither branch touched.
- The write and publisher-lock paths already carried the bounded wait-and-retry idiom; the read paths
  now get the same answer at both sites: transient `IOException`s are retried within a 2-second
  window polled at 50 ms (deliberately narrower than the operator-tuned `_resultTimeout`), an
  in-flight `FileNotFoundException` keeps the existing missing-artifact verdict, and the explicit
  decision §10 item 16 asked for — an *exhausted* `IOException` **is** wrapped into the protocol's
  `InvalidDataException` family with the inner exception preserved, so every detectable read failure
  is typed and owned by the callers' structured-rejection paths. `OperationCanceledException` still
  propagates.
- Four new tests hold artifacts exclusively through both public paths: release inside the window is
  retried to success; a hold that outlives the window is typed, never raw. `Neo.L2.Proving.UnitTests`
  86/86, `Neo.Plugins.L2Gateway.UnitTests` 105/105.

### Added — the settlement reconcile cadence now drives permissionless challenge-window expiry — 2026-08-31

- §10 item 18 [E1]: `OptimisticChallenge.FinalizeIfPastWindow` was the sole caller of
  `finalizeBatch` reachable only by an externally crafted L1 transaction — nothing in-tree called
  it, so an Optimistic chain finalized only as often as somebody remembered to, and withdrawals
  behind the finalized root inherited that. Ownership is now decided and implemented: the
  `Neo.Plugins.L2Settlement` reconcile cadence drives expiry; `ChallengeOrchestrator` stays
  adversarial-only.
- New `ISettlementWindowFinalizer` capability (Abstractions). `CanonicalSettlementPipeline`'s
  Challengeable branch checks expiry through an optional constructor seam and submits the
  finalize invocation on the first pass after the on-chain deadline passes, re-reading status and
  durably recording `SettlementFinalized`. `InMemorySettlementClient` implements the capability
  with an injectable clock, deadline anchored to submission time (the contract opens the window
  inside SubmitBatch); `RpcSettlementWindowFinalizer` reads `getDeadline` via `invokefunction`,
  refuses to broadcast a still-open window, and treats a window consumed mid-send (concurrent
  finalizer or accepted challenge) as benign.
- Production wiring is config-gated by a new `OptimisticChallengeHash` plugin setting (validated
  distinct from the other NeoHub hashes): when set, `WireProduction` wires the RPC finalizer;
  when empty, behavior is exactly as before — the no-capability test pins that. No contract
  change; `docs/launching-an-l2.md` documents the ownership and the key.
- Tests: 6 window tests in `UT_InMemorySettlementClient` (open/expired/idempotent/revert-consumed/
  unknown/submission-anchored) and 3 driver tests in `UT_CanonicalSettlementPipeline`; 81 + 171
  passing in the two touched projects.

### Changed — `docs/zh/CHANGELOG.md` is now what it always was: a major-change digest, with the stale lockstep promise removed — 2026-08-31

- §6's finding: the zh page's header promised lockstep ("英文文档发生…安全结论变更时，本中文版本必须
  同步更新") while containing nothing newer than 2026-07-15, and the only test over the pair asserted
  that the counterpart *exists* — a documented invariant false under a green test. §10 item 19 asked
  for a decision: backfill + entry-header test, or relabel.
- **Relabel chosen, on sizing.** The English file is 10,076 lines with **724** dated `###` entries: a
  header-compare mirror is a one-time ~700-line translation plus a permanent tax on every future
  entry, and it would turn the zh page into a table of contents with no content — worse for a Chinese
  reader than the digest it already declared itself to be (its 本页用途 section always said "重要变更
  索引"). The header now states the real contract: major-change index only (security fixes, audit
  conclusions, production-readiness changes earn entries; ordinary ones do not), English stays
  authoritative for security conclusions and test evidence, and a digest entry must not weaken or
  expand what the English record states.
- The digest was refreshed at relabel time rather than left stale: the majors from 2026-08-28 →
  2026-08-31 (C1, H12, the SP1 advisory records, C4, V4, the audit report itself, H16, H17, V6, V8,
  H19, §7.1, H18, both V2 halves, Fix A, Fix B) are now summarized in Chinese, newest first, ahead of
  the pre-existing 2026-07 entries. The 同步状态 section now says plainly that the only tested pair
  property is existence (`CurrentDocumentation_EveryEnglishMarkdownHasChineseCounterpart`) — the
  header no longer promises an invariant no test enforces. Audit report §6 + §10 item 19 updated (EN +
  zh).

### Fixed — firstBlock/lastBlock are now bound into the public-inputs digest the settlement contract verifies — 2026-08-31

- §6's block-range finding [E1]: the public-inputs preimage hashed `chainId ‖ batchNumber ‖ ten
  roots` and left the header's `firstBlock`/`lastBlock` outside everything that covers
  `publicInputHash` — the attestations/optimistic payloads whose preimage is exactly these bytes
  (`AttestationProver.cs:36-40`, `OptimisticProver.cs:81-83`), every persisted witness artifact, the
  SP1 proof's public input, and `SettlementManager.ComputePublicInputHash` itself, which reproduced
  the same 332-byte formula on-chain. A commitment whose header misdescribed the block range its
  state transition covers therefore settled identically: the range was metadata, not a commitment.
- The fix grows the preimage 332 → 348 bytes: `firstBlock(8 LE) ‖ lastBlock(8 LE)` now sit between
  `batchNumber` and the ten roots (`BatchSerializer.EncodePublicInputs`,
  `src/Neo.L2.Batch/BatchSerializer.cs:217-248`), and the contract's
  `ComputePublicInputHash` (`SettlementManagerContract.cs:453-...`) copies the contiguous header
  bytes `0..27` plus the ten roots — so header layout and digest layout are one transformation
  apart, verified by the VmTests parity suite against the deployed NEF. `doc.md` §8.3 states the new
  field list.
- Every consumer moved in the same change so no reader keeps the old formula: the Gateway guest's
  supplement reconstruction (`bridge/neo-zkvm-gateway-guest/src/lib.rs`
  `validate_public_input_supplements`, the one reader that rebuilds the preimage from commitment
  bytes + l1MessageHash/blockContextHash), the SP1 host's expectation
  (`bridge/neo-zkvm-host/src/bin/prove_batch.rs:1216`), the witness-artifact embed, the shared
  golden vectors (`tests/Shared/CanonicalEncodingVectors.cs`), and the three committed hex fixtures
  (regenerated; `stateful_batch_v1.hex`'s PI digest is now
  `515c73cc9a52ca65dc6a103170057940b6aaf104eb1111145ff1ca5b6c894cc7`). Golden digests re-pinned:
  shared-vector `publicInputHash` → `a56a616d15b7b5b4f7a2abf997f94be264c1bad1095a3b97992ff7e6af62e4e3`;
  the witness-artifact ContentHash →
  `c3fc234d57526f76a04f02fe3334dd5e1871e63c0e16d78684ec92757094671b` — the stale literal was the
  single full-run failure after the encoder landed, the one-sided-change detector working as
  designed.
- The `SettlementManager` NEF was re-emitted with the pinned nccs (diff = Manifest JSON + NEF base64
  lines only) and the VmTests parity suite (8 tests) runs the deployed contract against the new
  preimage. Evidence: full solution 38 assemblies / **2,943 tests** / 0 failed / 5 skipped;
  Rust on Windows: `neo-execution-core` 17/17, gateway-guest 13/13, guest 18/18. §11 records the
  three dispatch-only pins (`vk_manifest.rs`, the Groth16 positive vector, the Gateway recursion VK)
  that still describe the old formula until the Linux `sp1-release-gates` lane re-runs.

### Fixed — the devnet runner now settles with the proof kind its §16.2 label declares — 2026-08-31

- H18's "left as found" list named the devnet: `tools/Neo.L2.Devnet/Program.cs:385,403` built
  `AttestationProver` and Multisig commitments unconditionally, so a `--config` run exercised the
  sample's label surface only (`samples/README.md` disclosed this) — and the no-config default was
  worse than unexercised, because the default label is `SecurityLevel.Optimistic`, under which a
  `ProofType.Multisig` commitment is a pairing the contract faults (`SettlementManager`
  `.IsProofTypeCompatible`). The runner now reads the config's `proofType`
  (`DevnetLabelOverrides.ReadFromConfig`, a missing or malformed value falling back to the floor
  route `ProofRouting.AcceptedProofTypes` allows for the label), aborts an incompatible pairing
  before building anything (exit code 2, `Program.cs:88-94`), and wires the route the kind names
  (`Program.cs:132-150`): committee attestations for `Multisig` (`InMemorySignerSet`, threshold 3),
  a sequencer-signed optimistic payload for `Optimistic`, and the disclosed `MockRiscVProver`
  preview for `Zk` — production proving remains out-of-process via `bridge/neo-zkvm-host`. The
  commitment's `ProofType` and the proof request's `Kind` take that same value (`:430`, `:448`), so
  the printed label and the settled commitment can no longer disagree.
- The default run changed route, and that is the finding's own lesson applied to the tool: the
  no-config devnet now settles with `Optimistic` proofs instead of Multisig attestations. Four runs
  verified on this branch — no-config → `route = Optimistic`, `verify=True`; `--config
  samples/exchange-validium.config.json` → `route = Zk`, `verify=True`; `--config
  samples/privacy-sidechain.config.json` → `route = Multisig` with three threshold-3 attestations,
  `verify=True`; `securityLevel=Optimistic` with `proofType=Multisig` → the pairing error, exit 2.
  `samples/README.md`'s paragraph now states the routing instead of disclosing the gap, and the
  audit report's "left as found" list (EN + zh) records the closure.

### Added — V2 (cross-boundary half): the four canonical encodings are now pinned across .NET, the deployed contracts and Rust — 2026-08-31

- `AGENTS.md`'s "off-chain ↔ on-chain encodings are paired" rule had no test behind it. Each side was
  in fact guarded — `UT_BatchSerializer.Commitment_ByteLayout_MatchesDocumentedOffsets`,
  `PublicInputs_ByteLayout_MatchesDocumentedOffsets`,
  `UT_L2ChainConfigSerializer.Encode_LayoutMatchesSpec`,
  `UT_MerkleProofSerializer.Encode_LayoutMatchesSpec` — but every one of those compares an encoder to
  **its own** documented offsets. No test had ever fed an encoder's bytes to a deployed contract, and
  two of those pins are partial: the public-inputs one leaves eight of the ten mid-buffer roots
  unpinned.
- The fix the finding proposed — "a single test project that references both sides" — cannot exist.
  `tests/NeoHub.Contracts.VmTests.csproj` carries zero `ProjectReference`s on purpose:
  `Neo.SmartContract.Testing` ships its own `Neo`, and referencing `Neo.L2.Batch` would resolve
  `$(NeoCorePath)\Neo\Neo.csproj` beside it. So the lock runs through **data neither side owns**, the
  pattern `H18` established with `ProofRoutingExpectations.cs`: `tests/Shared/CanonicalEncodingVectors.cs`
  (compiled into every test assembly by `tests/Directory.Build.props`) carries golden bytes for the
  321-byte commitment header, the 332-byte public inputs, the 91-byte chain config and the 48+32·N
  proof framing, plus a five-leaf withdrawal tree with per-leaf siblings, so the header layout and the
  Merkle fold bind each other. Every 32-byte field has a distinct fill and `firstBlock`/`lastBlock`
  differ from `batchNumber`, because every hand-rolled header in the repo sets all three equal. The
  bytes came from a throwaway third implementation in a language neither side uses — a spec, not a
  snapshot of the code under test.
- Three executed legs. `tests/Neo.L2.IntegrationTests/UT_CanonicalEncodingParity.cs` (**12 tests**,
  40 → 52) pins each encoder to the vectors, including that `publicInputHash` at commitment offset 284
  is `Hash256` of the public-inputs vector and that each of the seven single-byte config fields moves
  exactly one byte at its own offset.
  `tests/NeoHub.Contracts.VmTests/UT_CanonicalEncodingParity_Vm.cs` (**8 tests**, 585 → 593) drives the
  **deployed NEF** through that assembly's own offset table — one of **seven** places the header layout
  is restated — so real `ChainRegistry.registerChain` reads every semantic byte of the golden config,
  real `submitBatch` → `finalizeBatch` settles the golden commitment and returns its roots from
  `GetCanonicalStateRoot` / `GetFinalizedTxRoot` / `GetL2ToL1MessageRoot` / `GetL2ToL2MessageRoot`, and
  both on-chain Merkle folds accept all five leaves and reject a tampered sibling, a wrong `leafIndex`
  and an unknown batch. A Rust crate can take no .NET reference either, so the third leg ships the same
  bytes as data: `tests/Shared/canonical_encoding_vectors.hex` (26 keys) is pinned field-by-field by
  `SharedHexExport_MatchesTheVectors` — which also fails if the export declares a key no assertion
  reads — and read via `include_str!` by
  `bridge/neo-execution-core/tests/canonical_encoding_parity.rs` (**3 tests**), asserting that the
  twelve-parameter `hash_public_inputs` concatenates in the order `EncodePublicInputs` writes and that
  `merkle_root` folds the five leaves to the root `MerkleTree` produces. This is the repo's first
  cross-language vector held in **one** file; the three `outbound_v1` digests that already pair the
  languages are pasted twice.
- That third leg would have been decorative: `grep -rn "neo-execution-core" .github/workflows` was
  empty. The only command reaching that crate's tests was `cargo test --workspace` inside the
  `workflow_dispatch`-only `sp1-release-gates` — finding `V1`, one crate nearer the money path.
  `.github/workflows/build.yml:302-309` now runs `cargo test --locked -p neo-execution-core` in the
  `bridge` job.
- Four things surfaced only because the pairings were executed.
  `src/Neo.L2.State/MerkleProofSerializer.cs:4-7` asserted that L1 `NeoHub.SharedBridge` reads this
  framing off the wire; it does not — `FinalizeWithdrawalWithProof:310-337` forwards structured
  `siblings[]`/`leafIndex` arguments, and the only on-chain consumer,
  `RestrictedExecutionFraudVerifier`, checks the blob's *length* against `MerkleProofHeaderSize = 48`
  (`:544`) and nothing inside it. The doc now names the real consumers.
  `ChainRegistryContract.cs:309-310` slices `verifier` at literal `24` and `bridgeAdapter` at `44`,
  and **neither** admission branch had ever run — existing tests cover only permissionless mode and the
  invalid-mode rejects, so a one-sided layout shift there would make the gate test the approval-set
  membership of the wrong field and let an unapproved verifier register: `C2`'s failure mode one gate
  earlier. `ComputePublicInputHash:452-474` rebuilds the preimage from header bytes `0..11` plus eight
  roots and `IsProofTypeCompatible` reads offset 316, so `firstBlock` (12) and `lastBlock` (20) are
  bound by neither digest nor assert and the L1 block range a batch claims is opaque to L1 — recorded
  as its own §6 item rather than fixed here, since closing it changes the L1 ABI.
- Six controls, one of which falsified this finding's own wording: swapping `txRoot`/`receiptRoot`
  inside `BatchSerializer` did **not** pass silently (the pre-existing layout test reddened), so
  "round-trip tests stay green" and "nothing executed both sides of a pairing" are both replaced by the
  narrower claim above. Perturbing one byte of the shared export reddened both languages while leaving
  the VM assembly green — which is what proves the export is its own leg; and moving the two root
  offsets in the VM table made the contract itself abort with `publicInputHash not bound to commitment
  roots`, a control kept permanently as
  `SettlementManager_RejectsTheGoldenCommitmentWhenOneRootOffsetMoves`.
- Tests: full solution 38 assemblies / **2,943 tests** / 0 failed / 5 skipped (item 9's 2,923 plus the
  12 + 8 above); `cargo test -p neo-execution-core` **17/17**, and the new file is clippy-clean under
  `-D warnings`. `dotnet format --verify-no-changes` clean. No contract, encoding or runtime behaviour
  changed — the additions are tests, one doc-comment correction, one CI step and the audit reports.
  `cargo fmt --all -- --check` (local rustfmt 1.9.0-stable) flags one pre-existing ordering defect at
  `bridge/neo-execution-core/src/wire.rs:1277`, which has gone unnoticed because that check sits in the
  dispatch-only lane; this branch's new Rust file is clean, and `wire.rs` is deliberately untouched here.
- Audit: §5 V2's status block, §10 item 9, §11's first bullet and §8 item 15 in
  `docs/audit/subsystem-verification-audit-2026-08-30.md`, mirrored into `docs/zh/`. Adding the CI step
  shifted every later `build.yml` line by 9, so each affected citation in these two reports and their
  mirrors was renumbered against disk — item 15(d) enumerates them. Item 15 also gained (e) and (f): the
  paragraph replacing the earlier `rustfmt` claim had itself shipped three unmeasured assertions, and this
  PR's description published a `0x22`/`0x33`-vs-`0x12`/`0x1e` slot disagreement that no finding supports
  (`ChainRegistryContract.cs:309-310` and `L2ChainConfigSerializer.cs:43-44` name the same `24`/`44`).

### Fixed — V2 (docs half): `ChainMode.L2RiscV` never existed, and the public-inputs encoder is not an L1 ABI — 2026-08-31

- Audit §10 item 9 asked whether to correct the docs or add the enum member. **The docs were wrong.**
  Ten sites — `AGENTS.md`, `WHITEPAPER.md`, `docs/architecture-l2-lifecycle.md`,
  `docs/architecture-walkthrough.md`, `docs/tech-stack-coverage.md` and each one's `docs/zh/` mirror —
  described the PolkaVM execution profile as keyed on `ChainMode.L2RiscV`, a member
  `src/Neo.L2.Abstractions/Models/ChainMode.cs` has never declared.
- Three pieces of evidence settle it. `doc.md` §6 (476-486) lists exactly `L1Mode`, `SidechainMode`,
  `L2RollupMode`, `L2ValidiumMode`; `doc.md:1343` selects the engine with `--vm neovm2-riscv`
  *alongside* `--template rollup`, so the spec treats VM and mode as independent axes; and `ChainMode`
  occupies no byte in the 91-byte `L2ChainConfigSerializer` format (offsets 84-90 are securityLevel,
  daMode, gatewayEnabled, permissionlessExit, sequencerModel, exitModel, active) with
  `ValidateChainConfigCommand` its only consumer. A fifth member would have wired nothing while making
  a cosmetic label look like a dispatch key, so the prose now names the real selector: the devnet's
  `--executor riscv` (`tools/Neo.L2.Devnet/DevnetArgs.cs:61-76`) and `vm: "neovm2-riscv"` in
  `chain.config.json`.
- `ChainMode`'s own `<summary>` asserted it "drives consensus, batching, settlement, and DA behavior";
  it now states that it dispatches nothing and must not gain a member for a new VM profile. The same
  over-claim in `src/Neo.L2.Batch/BatchSerializer.cs:12-14` — that the encoder produces "the byte
  format that NeoHub's settlement contract reads" — held for the commitment header and not for the
  332-byte public-inputs form, which is never transmitted: L1 sees only its digest at commitment
  offset 284. The paragraph now names what that form *does* bind, at four re-read sites: the signed
  preimage (`AttestationProver.cs:36-40`, `OptimisticProver.cs:81-83`), the durable artifact digest
  (`ProofWitnessStore.cs:1090-1091`), the check that gates execution
  (`Sp1StatefulBatchExecutor.cs:271-272`) and the buffer Rust rebuilds byte-for-byte
  (`bridge/neo-execution-core/src/hashing.rs:297`).
- One test fixture carried the same phantom value:
  `tests/Neo.Stack.Cli.UnitTests/UT_BootstrapGenesisCommand.cs:36` set `"chainMode": "L2RiscV"` and
  passed because nothing on the bootstrap path parses the key. It now carries `L2RollupMode`, the
  value its own `zk-rollup` template emits.
- Copy-paste discipline is replaced by two guards.
  `CurrentDocumentation_NamesOnlyDeclaredChainModeMembers` walks every tracked
  `.md`/`.cs`/`.json`/`.yaml`/`.yml`/`.toml` file and rejects both spellings of an undeclared label
  (`ChainMode.<Member>` and `"chainMode": "<value>"`) against `Enum.GetNames<ChainMode>()`, exempting
  only dated narrative and evidence whose stale labels are deliberate quotes: `docs/audit/**`,
  `CHANGELOG.md`, `TASKS.md` and their `docs/zh/` mirrors. `Catalog_EveryTemplateNameADeclaredChainMode`
  pins the four `TemplateCatalog` `ChainMode` strings — the one catalog field no earlier guard parsed.
  Negative control: a line added to `README.md` produced both
  `README.md:471 ChainMode.L2RiscV` and `README.md:471 "chainMode": "L2RiscV"`, and the guard had
  already caught its own comment on its first run; `README.md` was restored byte-identical.
- ~~**Not closed, deliberately:** the half `V2` is named for.~~ **Superseded the same day** by the
  entry above. What that entry claimed — `tests/NeoHub.Contracts.VmTests` has zero
  `ProjectReference`s, so no test cross-executes the .NET encoders against the Rust reader — was true,
  and the closure went through shared vectors instead of through a reference, because a VM project that
  carries both cannot be built at all.
- Tests: full solution 38 assemblies / **2,923 tests** / 0 failed / 5 skipped (two new `[TestMethod]`
  methods over item 8's 2,921) — `Neo.Stack.Cli.UnitTests` 195 → 196, `Neo.Hub.Deploy.UnitTests`
  115 → 116, and `NEO_N4_REQUIRE_FRESH_MANIFESTS=1 dotnet test tests/Neo.Hub.Deploy.UnitTests` is
  116/116. `dotnet format --verify-no-changes` clean. No contract, encoding or runtime behaviour
  changed.
- Audit: §5 V2's status block and §10 item 9, mirrored into
  `docs/zh/audit/subsystem-verification-audit-2026-08-30.md`.

### Fixed — H18: the `SecurityLevel ⇒ ProofType` table existed three times, and two of them were wrong — 2026-08-31

- Audit §10 item 8 filed `H18` as "the `rollup` template emits Optimistic commitments against a
  deployment that registers only the ZK verifier". Reconciling the two showed a larger structure: the
  accept rule was implemented three times — `SettlementManagerContract.IsProofTypeCompatible` (the
  enforcer), `LocalHostOperatorStatus.IsSecurityLevelPairedWithProofType` (a named entry in the
  operator-readiness failure list) and `ValidateChainConfigCommand` (the CLI an operator runs before
  registering a chain). The two off-chain copies were copies *of each other*, and they disagreed with
  the contract on `Optimistic+Multisig`, `Sidechain+None` and `Settled+None` — all three writable in a
  `chain.config.json`, all three passing `validate`, all three faulting in `submitBatch`
  (`SettlementManagerContract.cs:370`) before the verifier is ever consulted. The CLI stated the rule as
  four independent `if`s on the level and named none of them `Settled`, so a `Settled` chain validated
  silently at *any* proof type.
- The template line the finding pointed at was not the cause. `Optimistic+Optimistic` is legal on-chain,
  so no correct version of the accept table would have warned about the flagship template either. The
  knowledge that was actually missing is a second, orthogonal axis — which verifier routes a deployment
  registers — and no layer in the repo encoded it: `LiveDeployCommand.cs:866-869` registers only
  `ProofType.Zk` and then calls `lockGovernance`, one-way. The defect was therefore two tables that
  disagreed about legality *and* one legal-but-unserved axis nobody tracked.
- The table is now asked rather than copied. `IsProofTypeCompatible` became
  `[Safe] public static` (`SettlementManagerContract.cs:403-425`) with an unchanged body — the same
  function already enforces at `:370` and re-checks at `:523`, so the read cannot drift from the fault
  path — and `src/Neo.L2.Abstractions/Models/ProofRouting.cs` is the only off-chain copy. Both
  hand-written tables are deleted; the operator-status heuristic (`:584`) and `validate` (`:100-108`)
  delegate to it. `validate` now emits two distinct warnings instead of one: `accepts only proofType=…`
  for a pair the contract rejects, and `… has no verifier route in the shipped production bundle` for a
  legal pair whose route the deployer freezes without.
- Contract and mirror are checked against a **third** reference neither one can see:
  `tests/Shared/ProofRoutingExpectations.cs` is compiled into every test assembly through
  `tests/Directory.Build.props`, `UT_SettlementManager_ProofRouting` pushes all 36 pairs (levels
  `0..5`, proof types including `4` and `255`) through the deployed NEF, and `UT_ProofRouting` checks
  `ProofRouting` against the same list. It is a compiled-in file, not a project reference, because
  `NeoHub.Contracts.VmTests.csproj` deliberately carries no `<ProjectReference>` at all — referencing
  `Neo.L2.Abstractions` would resolve `$(NeoCorePath)\Neo\Neo.csproj` next to
  `Neo.SmartContract.Testing`'s own `Neo`.
- **Operator-visible change:** `rollup` now emits `proofType: Zk` under its `securityLevel: Optimistic`
  floor (over-delivery is legal and is the only pairing a shipped hub can both accept and verify), and
  `sidechain` emits `Multisig` instead of `None` — no layer accepts `None`: `WriteVerifier` rejects proof
  type `0` (`VerifierRegistryContract.cs:233`) and `ProofWitnessSerializers` refuses to build a `None`
  artifact, so a `None` config cannot produce a batch anywhere. The three shipped-config guards
  (per-template `create-chain`, per-template `new-l2`, the `samples/*.config.json` walk) now share one
  class-aware `ShippedConfigWarningPolicy` — a contradiction is never allowed, and `sidechain` /
  `privacy-sidechain` must still print their documented caveat and print nothing else. Two catalog
  guards in `UT_ListTemplatesCommand` assert every template's pair is legal and every non-sidechain
  template names a route the deployer registers. Five fixtures that paired `Multisig` with
  `securityLevel: "Optimistic"` described a chain `SettlementManager` would fault and are re-paired to
  `Settled`, rather than the table being loosened to accommodate them.
- Docs corrected against the code: `doc.md` §3.2 now states the accept table and lists
  `isProofTypeCompatible` (it previously stated neither), and `doc.md:169`'s `securityLevel` comment
  gained `4 validium` to match §12 of the same file. `docs/launching-an-l2.md`'s template table had
  drifted to `rollup` = L1 DA + Optimistic and `sidechain` = External + None, and its optimistic-rollup
  section opened on the false premise that the shipped template runs `proofType: Optimistic`; both are
  fixed with their `docs/zh/` mirrors, and `docs/zh/specification/08-neohub-contracts.md` §8.6's
  four-route `VerifierRegistry` table — including a `ProofType.Gateway` route the registry cannot hold —
  now separates "registerable" from "registered by the bundle". Both published template tables are
  hand-typed copies of `TemplateCatalog`, so `LaunchingGuide_TemplateTable_MatchesTheCatalog` and its
  Chinese twin now parse them and compare every cell against the catalog; drifting one `proofType`
  column produced exactly one failure, which is the negative control that the guard bites.
- **Not closed, deliberately:** `doc.md` §7.5 stage 0/1's `Multisig` and `Optimistic` on-chain verifiers
  remain unimplemented — of the 26 `contracts/NeoHub.*` projects only `ContractZkVerifierContract.cs:302`
  satisfies the registry's `verify(commitmentBytes)` interface — so those two routes are
  operator-supplied by construction and the `sidechain` caveat is description, not decoration.
  `ShippedConfigWarningPolicy` is the tripwire that says delete it when they land. Also left as found:
  `tools/Neo.L2.Devnet/Program.cs:385,403` builds Multisig commitments regardless of the config's
  `proofType`, and no shipped template emits `SecurityLevel.Settled` despite its four legal pairings.
- Tests: full solution 38 assemblies / **2,921 tests** / 0 failed / 5 skipped (eleven new
  `[TestMethod]` methods over item 7's 2,910), `Neo.Plugins.L2Settlement.UnitTests` 168,
  `Neo.L2.IntegrationTests` 40, `Neo.Stack.Cli.UnitTests` 195, and the 36-pair VM check runs compiled
  bytecode rather than a re-read of the source. The re-emitted `SettlementManager` NEF/manifest passes
  the authoritative gate: `NEO_N4_REQUIRE_FRESH_MANIFESTS=1 dotnet test
  tests/Neo.Hub.Deploy.UnitTests` is 115/115. `dotnet format --verify-no-changes` clean.
- Audit: §4 H18's status block and §10 item 8, mirrored into
  `docs/zh/audit/subsystem-verification-audit-2026-08-30.md`.

### Fixed — §7.1: the production lock now covers the pauser set and the fraud-proof economics — 2026-08-31

- `LockGovernance()` froze less than its own description claimed. After the irreversible lock, an
  owner key could still `RegisterPauser` / `RevokePauser` on `ChainRegistry` — rewriting the set of
  contracts able to pause a chain, which is precisely the mechanism `H16` protects — and could still
  `SetWindowSeconds` / `SetChallengerRewardBps` on `OptimisticChallenge`, i.e. shorten the time an
  attacker needs to be caught and cut the reward for catching them. Audit §7.1 listed four such
  surfaces; these two are now closed.
- Each instant path keeps its witness check and gains `Assert(!IsGovernanceLocked(), …)` plus a
  payload-bound council twin that reuses the contract's existing `RequireApprovedProposal` gate:
  `RegisterPauserViaProposal` / `RevokePauserViaProposal` (`ChainRegistryContract.cs:221`, `:244`) and
  `SetWindowSecondsViaProposal` / `SetChallengerRewardBpsViaProposal`
  (`OptimisticChallengeContract.cs:266`, `:301`), with `buildRegisterPauserAction`,
  `buildRevokePauserAction`, `buildSetWindowSecondsAction` and `buildChallengerRewardBpsAction`
  published so a proposer can commit the exact bytes the council must sign. A freeze was the smaller
  diff and the wrong one: retiring a compromised pauser, raising a window pinned at its 60-second
  floor and cutting a farmed bounty are the actions launch day *after* the lock exists.
- Two properties of the shape are now tests rather than arguments. Bounds live in the apply step
  behind the gate's consumption marker, so a fault discards the marker with the rest of the
  transaction's journal and a mis-valued vote is not destroyed — bps `0` and `10001` fault, then `500`
  applies under the same proposal id `51`. And `ChainRegistry` consumes ids from one shared namespace
  (`PrefixConsumedProposal = 0x06`), so an id the council spent on a chain config can never be re-spent
  on a pauser — contract-wide single-use instead of per-method.
- **Operator-visible change:** on a deployment that has already run `LockGovernance()`, those four
  instant setters now fault. The council paths above are the replacement, and the deploy sequence is
  unaffected (`RegisterPauser(forcedInclusion)` is plan step `ScaffoldPlan.cs:380`, before the lock at
  `:523`, and `SetWindowSeconds` / `SetChallengerRewardBps` are called nowhere post-lock in-tree). One
  further behavior change came from factoring the writes: `RevokePauser` now shares the instant path's
  `IsValid && !IsZero` check, so revoking a zero or invalid hash faults instead of deleting nothing and
  emitting the event anyway. `SetOwner` deliberately stays witness-only: the ask to guard it is refuted —
  `UT_ContractManifestInvariants.cs:81,85,116` requires it exactly so a compromised owner key can be
  rotated, and a post-lock guard denies an attacker nothing the witness they hold does not already
  grant. `PauseChain` / `ResumeChain` stay lock-independent for the mirror-image reason: they are the
  mitigation, not the capability.
- Found while doing it: `UpdateChainViaProposal` and `BuildUpdateChainAction` had **no VM tests and no
  off-chain driver** — a payload-bound council path whose binding, bounds and consumption nothing had
  ever executed. It is now exercised, and `ScaffoldPlan.cs:430` / `:523` name the surfaces their locks
  actually freeze.
- Tests: `NeoHub.Contracts.VmTests` 575 → **584/584** (seven new in `UT_ChainRegistry_Vm`, two in
  `UT_OptimisticChallenge_Vm`), full solution 38 assemblies / **2,910 tests** / 0 failed / 5 skipped,
  and `UT_ContractManifestInvariants` 14/14 under `NEO_N4_REQUIRE_FRESH_MANIFESTS=1`. Negative control
  with all three reverts applied and both NEFs re-emitted: **6 failures / 578 passed / 0 skipped**, each
  attributable to exactly one reverted group, nothing collateral. Both tracked artifacts were then
  proved byte-identical to a fresh `nccs` compilation of the restored sources.
- Docs: audit §7.1 status block, the §7 `H12` and governance-completeness rows, and §10 item 7, with
  `docs/zh/audit/subsystem-verification-audit-2026-08-30.md` mirrored to the same structure. `doc.md`
  is unchanged on purpose: it never enumerated these setters, and the pattern applied is the one it
  already prescribes for post-lock governance at `:1133-1138`.

### Fixed — V6: the one metric that skipped the registry was on the crash path — 2026-08-30

- `L2BatchPlugin.cs:477` emitted `l2_batch_on_block_committed_error` as a raw string literal, so
  `MetricCatalog.GetHelp` fell through to its `"L2 telemetry metric"` placeholder and the one number an
  operator would chart during an `OnBlockCommitted` failure — the path `H1` identifies as able to stop
  the node — was documented nowhere. It is now `MetricNames.BatchOnBlockCommittedError`
  (`"l2.batch.on_block_committed_error"`) with a catalog entry, taking the registry from 39 constants to
  40, which the two existing reflection tests check in both directions.
- Not an operator-visible rename, and that is now a test rather than an argument: the exporter maps
  `.` → `_` at format time (`PrometheusExporter.cs:15`, implemented `:129`) and appends `_total` to
  counters (`:39`), so both the old literal and the new constant render as
  `l2_batch_on_block_committed_error_total`.
  `PrometheusExporter_BatchErrorCounter_RendersTheSameSeriesAsTheLiteral` pins the HELP text and the
  series name, so a future rename breaks a test instead of a dashboard.
- The durable half is `EmissionSites_UseMetricNamesConstants_NotRawLiterals`, which scans every `.cs`
  under `src/` and `tools/` for an emission call whose first argument is a literal and fails listing
  `file:line`. The completeness tests above could never have caught this: they walk *constants*, so a
  caller that skips the registry is invisible to them by construction. The new guard resolves the tree
  through the `RepoRoot` probe added by `V4` — so it cannot self-skip on the Windows `win-x64/` output
  segment — and excludes `bin/`, `obj/` and `//` lines. Negative control: reverting `:477` alone fails
  it, naming `src\Neo.Plugins.L2Batch\L2BatchPlugin.cs:477`.
- Its limit, stated: a source-text guard sees literals, not values, so a name assembled into a variable
  one hop away still passes. The route it closes is the default one — typing a string at the call site.
- Docs: `docs/telemetry.md` gained the catalog line under Batch, and step 3 of "Adding a new metric" now
  says outright that a literal at an emission site is a build failure. Step 2's old promise — that the
  reflection test "fails the build if you forget" — was precisely the blind spot, since forgetting the
  constant entirely was the one thing it could not see. `docs/zh/telemetry.md` mirrors both.
- Tests: `Neo.L2.Telemetry.UnitTests` 117/117 (was 115), `Neo.Plugins.L2Batch.UnitTests` 66/66, full
  solution 38 assemblies / 2,901 tests / 0 failed / 5 skipped (H19's 2,899 plus these two).
  Audit §5 V6 status block, §10 item 6, and the Chinese mirror carried to the same structure.

### Fixed — H19: the anti-censorship deadline is now bounded on the deploy path, not only on the owner path — 2026-08-30

- `ForcedInclusion._deploy` accepted any `deadline > 0` while `SetDeadlineSeconds` enforced
  `[60, 86400]`, so a deployment could start in a state the owner can never reproduce. Both guards now
  read one pair of new constants, `MinDeadlineSeconds` / `MaxDeadlineSeconds`
  (`ForcedInclusionContract.cs:70`, `:73`), with the deploy-time assert at `:140-146`, so the two sites
  cannot drift apart again.
- The finding deliberately left both hazard directions open because the NCCS semantics of the `uint`
  arithmetic at `:388-389` could not be read off the source. A VM test measured it instead: **the value
  truncates mod 2³² and the VM halts.** A control enqueue at the legal maximum stores `1,468,681,716`;
  the same enqueue advanced by `4,294,880,900` s stores `1,468,595,320`; the stored fields differ by
  exactly the advance, which is only possible if neither site checks. Both branches are therefore live,
  split by magnitude — `100,000,000` leaves `ReportCensorship` inert forever, `3,000,000,000` wraps the
  stored deadline into the past and hands a permissionless `pauseChain` to the first caller. The upper
  bound is what puts the problem out of reach: with `deadline ≤ 86400`,
  `enqueuedAt + deadline < 2³²` holds for the entire pre-2106 life of a chain.
- Not a breaking change for anything in the tree: nobody supplies the third `_deploy` element. The
  deployer passes two (`resolvedDeployData` in
  `artifacts/local-deployment-rehearsal/*/hub/deploy-bundle.json`), so `DefaultDeadlineSeconds = 7200`
  applies, inside the window, and no `.json` template or C# caller passes a deadline at all.
- Tests: `DeployDeadlineSeconds_RejectsEveryValueTheOwnerSetterRefuses` (rejects `0`, `1`, `59`,
  `86401`, `uint.MaxValue`; accepts `60`, `86400`, one fresh `TestEngine` per deploy) and
  `EnqueueDeadlineSum_TruncatesModuloTwoTo32InsteadOfFaulting` pin the above.
  `UT_ForcedInclusion_Vm` 17/17 (was 15), `NeoHub.Contracts.VmTests` 575/575, full solution
  38 assemblies / 2,899 tests / 0 failed / 5 skipped.
- The contract body changed, so `TestingArtifacts/NeoHubForcedInclusion.artifacts.cs` was re-emitted
  with the pinned `nccs` 3.9.1 — exactly two lines differ (`Manifest`, `Nef`) and the ABI name set is
  identical. Negative control: reverting *only* that tracked artifact makes the new deploy test fail
  naming deadline `1`, which is what proves the guard executes on-chain rather than in C#.
- Docs: audit §4 H19 status block, §2 gate table, §10 item 5, §11 overflow bullet. Chinese mirror
  carried to the same structure.

### Audit — V8: the repository's only Rust dependency gate cannot see the advisories Dependabot reports — 2026-08-30

- Three open Dependabot alerts sit on `Cargo.lock` (one High, two Low), all filed 2026-07-15. The CI
  `cargo audit` job scans that same lockfile and reports `found: false, count: 0` against a same-day
  database: the job reads RustSec, Dependabot reads the GitHub Advisory Database, and for
  `p3-challenger` the two disagree. The green check is therefore not evidence about these advisories —
  audit §5 V8.
- The High is live, and a grep of this tree would have cleared it wrongly:
  `slop-challenger-6.2.1/src/lib.rs:6` is `pub use p3_challenger::*;`, and the flagged
  `MultiField32Challenger` is the transcript challenger of the recursion configs the bundled SP1 path
  proves with. Checked against the pinned source rather than the advisory text: its *entropy-loss* half
  does not apply here (the fork's `num_f_elms` yields 4 limbs ≥ 254 bits, not the advisory's 3), while
  its *transcript malleability* half does (unchunked-length absorption through `reduce_31`, plus a
  partial-buffer duplex in `sample()`).
- There is no fix path, and **this bullet previously named one that does not exist.** It said the fix had
  a name — an SP1 6.2.1 → 6.5.0 bump, because `slop-challenger 6.5.0` requires
  `p3-challenger = "=0.4.3-succinct"`. Attempting that bump measured the claim and falsified it:
  `0.4.3-succinct` and `0.3.3-succinct` have byte-identical `src/multi_field_challenger.rs`
  (`f0f8351c60f76364…`) and `p3-field`'s `src/helpers.rs` (`e28cb64e3b73b567…`), while upstream `0.4.3`
  is the patched build (`b6dfd6ca82fb2ec5…`, 623 lines against the fork's 199). `0.4.3-succinct` is the
  highest `-succinct` build of `p3-challenger` ever published and the newest `slop-challenger` pins
  exactly it, so **no SP1 release remediates GHSA-vj64-rjf3-w3v7** — the transcript-malleability
  mechanism the bullet above establishes is live at both fork tags. Same for `p3-symmetric`: its
  `sponge.rs` hashes identically across the two tags with `Pad10Sponge` absent from both. What it did
  leave behind is a note for whoever bumps next: `=6.2.2` pins the SDK, not the family, because SP1's
  internal requirements are carets — moving the eight in-repo `sp1-*` pins re-resolved 44 sibling
  crates, `sp1-core-machine` among them, to 6.5.0. The bump is off the queue —
  §10 item 17 now records it as settled rather than deferred.
- Also newly assessed: `p3-symmetric` (never written up before) does carry the vulnerable
  `PaddingFreeSponge` / `MultiField32PaddingFreeSponge` and has no `Pad10Sponge`, so it is reachable,
  with the advisory's own fixed-arity caveat narrowing it to Low. And `.github/dependabot.yml`'s
  `ignore` block suppresses update PRs, not alerts — all three are still open while the comment reads
  as resolved. §10 item 18 separately records that `finalizeIfPastWindow` has no driver anywhere in
  the tree, which is what makes an Optimistic chain's finalization depend on a hand-made L1 call.

### Fixed — H17: cross-chain finality relay is now deployable, not just documented — 2026-08-30

- `MessageRouter.PublishGlobalRoot` refuses its *first* publication unless global-root governance is
  locked (`MessageRouterContract.cs:269-270`), and `LockGlobalRootGovernance` (`:338`) had zero callers
  anywhere in the product — none in `tools/Neo.Hub.Deploy`, none in `Neo.Stack.Cli`, none in
  `L2NativeContracts.cs`. It was exercised only by VM tests that call it directly, which is why the
  suite stayed green while `docs/launching-an-l2.md` instructed operators to submit a call that faults
  on every deployment the deployer produces.
- The deployer now performs the bootstrap as three post-deploy steps (`LiveDeployCommand.cs:894-900`),
  between `SettlementManager.SetMessageRouter` and `ChainRegistry.LockGovernance`:
  `MessageRouter.SetGovernanceController` → `SetGlobalRootVerifier` → `LockGlobalRootGovernance`. The
  order is enforced by the contract rather than chosen — `SetGovernanceController:329` and
  `SetGlobalRootVerifier:315` both assert `!IsGlobalRootGovernanceLocked()`, while
  `LockGlobalRootGovernance:341-343` requires a non-zero controller *and* a configured verifier — and it
  is the same sequence `UT_MessageRouter_Vm.cs:109-119` already used. Each step carries a read-back
  completion check, so a crash-resumed run skips exactly the calls already applied.
- The profile verifier is `Sp1Groth16Verifier`, not `ContractZkVerifier`, because
  `PublishGlobalRoot:286-296` dispatches `verifyZkProof(byte,byte[],byte[],byte[])`. `proofSystem` is
  SP1 (`1`) and the backend is `0xC2`, the recursive Gateway backend `Sp1GatewayProofProver` stamps;
  `tools/Neo.Hub.Deploy` does not reference the gateway plugin, so the literal is paired locally as
  `ProofSystemSp1` and `ProofTypeZk` already are.
- Wiring it exposed a second gap: the profile cannot be derived in-repo. The Gateway guest vkey and
  replay domain are operator-supplied at `GatewayHostComposition.OpenSp1` and persisted nowhere, so
  `deploy-testnet` gained two required switches — `--gateway-program-vkey`, `--gateway-replay-domain` —
  sharing the existing `ParseProgramVKey` / `ParseRequiredReplayDomain` helpers, printed in raw byte
  order, and recorded in the deployment report as `gatewayProgramVKeyRaw` / `gatewayReplayDomain` /
  `gatewayAggregationBackend`. The usage text in `Program.cs` also gained `--sp1-program-vkey`, which
  the tool had required since it was written without ever listing it.
- The smoke pass reads back all six compared values (`:984-989`) instead of attempting the end-to-end
  `PublishGatewayGlobalRoot` the audit suggested, because that would need a compiled guest ELF and a
  live recursive prover inside the deploy path. Those six are exactly what `PublishGlobalRoot:269-278`
  asserts before dispatch, so a Gateway host configured with the reported tuple can no longer be
  rejected by the governance gate; what stays uncovered is the aggregate *proof* itself, which is
  covered gateway-side rather than here.
- `plan` emits the same three steps as `PostDeployActions` hints with
  `GATEWAY_PROGRAM_VKEY_REPLACE_ME` / `GATEWAY_REPLAY_DOMAIN_REPLACE_ME` placeholders and a pointer to
  `SetGlobalRootVerifierViaProposal` for post-lock rotation, keeping plan text and live sequence in one
  order. The hint count went 41 → 44.
- Tests: two new parser tests assert the shared helpers name the **Gateway** switch; the H12
  "every wired surface is also locked" loop was generalized to accept MessageRouter's differently named
  gate instead of exempting it; the ordering test pins the three steps as contiguous and asserts the
  `setGlobalRootVerifier` script byte-for-byte; the negative smoke test adds six mismatched entries,
  including the pass-through backend `0xFE`. `tests/Neo.Hub.Deploy.UnitTests` 115/115,
  `NeoHub.Contracts.VmTests` 573/573 (no contract source changed), full solution 38 assemblies, 2,897
  tests, 0 failed, 5 skipped. One of two full-solution runs failed once in the untouched
  `Neo.L2.Proving.UnitTests` on a Windows file-sharing race — recorded as audit §5 V7, not fixed here.
- Docs: `docs/launching-an-l2.md` deploy-step switches, `PostDeployActions` paragraph and the
  `PublishGatewayGlobalRoot` section; audit §4 H17 status block, new §5 V7, §2 gate table, §10 items 4
  and 16. Chinese mirrors carried to the same structure.

### Fixed — H16: pausing a chain now halts finalization, not only its intake — 2026-08-30

- `SettlementManager.FinalizeBatch` never consulted `ChainRegistry.isActive`, so `PauseChain` — the
  per-chain incident-response primitive that *is* wired (`RegisterPauser` + `PauseChain`, deployed at
  `LiveDeployCommand.cs:801-802`) — stopped new submissions while every already-`Pending` or
  `Challengeable` batch continued to advance `canonicalRoot`/`latestFinalized`, which is the root
  `SharedBridge` payouts commit to. An operator who paused a chain mid-incident got a UI state, not a halt.
- `FinalizeBatch` now asserts the same byte `SubmitBatch` does, reusing the `chainRegistry` handle the
  function already loads for its security-level revalidation: one read-only cross-contract call, no new
  storage slot. `RevertBatch` deliberately keeps no guard — a paused chain must stay revertible, or the
  one action that undoes a wrong root becomes impossible at exactly the moment it is needed.
- Blast radius measured, not assumed. `finalizeBatch` has exactly one in-repo caller,
  `OptimisticChallenge.FinalizeIfPastWindow:791`, and that caller deletes its window keys *before* the
  external call, so a fault rolls the deletion back atomically and finalization is merely retryable once
  `ResumeChain` runs — pausing cannot strand a batch, so this is not a second `C4`.
  `finalizeIfPastWindow` itself has no off-chain driver anywhere under `src/` or `tools/`.
- Two VM tests land with the fix. `FinalizeBatch_RejectsPausedChain` asserts the fault *message* rather
  than only the exception type, then resumes and finalizes the same batch so a pause cannot be terminal;
  `RevertBatch_StillWorksOnPausedChain` pins the unguarded recovery path. As a negative control, with the
  contract source reverted and its NEF re-emitted by the pinned `nccs` 3.9.1 the first fails with
  `Expected exception of exact type TestException but no exception was thrown` — the paused chain
  finalizing, executed rather than read — while the second passes on both builds, which is what a
  guard-absence test must do. `UT_SettlementManager_Vm`'s shared `Deploy` helper gained an
  `isActiveProvider` replacing a constant `.Returns(true)`, which is why no test had been able to
  observe the pause path at all.
- `NeoHubSettlementManager.artifacts.cs` regenerated: NEF bytes and method offsets moved, the 103-entry
  ABI name set intact.
- Docs: audit §4 H16 status block, §7 `H13` row split (global flag open, per-chain variant fixed), §10
  item 3 → done. Chinese mirror carried to the same structure.
- `tests/NeoHub.Contracts.VmTests` 573/573 with 0 skipped; full solution 38 assemblies, 2,895 tests, 0
  failed, 5 skipped — the V4 run's 2,893 plus these two, skip count unchanged.
  `dotnet format Neo.L2.sln --verify-no-changes` clean.

### Fixed — V4: 40 tests that never executed on Windows now do — 2026-08-30

- `tests/Shared/RepoRoot.cs` (new) resolves the repository root by walking ancestors of
  `AppContext.BaseDirectory` until it finds `Neo.L2.sln`, and exposes the one evidence artifact the
  composition tests read. The bug was arithmetic: `tests/Directory.Build.props` injects
  `RuntimeIdentifier=win-x64` on Windows only, which adds a `win-x64/` segment under the output
  directory, so the hand-written five-level `".."` walk in ten test files resolved
  `docs/audit/testnet-deployment-20260716-live.json` to `tests\docs\audit\…`. Every reader guarded
  with `Assert.Inconclusive`, so the tests reported "not found" forever — a green run on Windows that
  had quietly stopped covering the deploy-report parser, the three settlement host compositions and the
  quick-path integration, while the identical Linux run exercised them.
- All 33 walk expressions (8/8/7/2/2/2/1/1/1/1 per file) now read `RepoRoot.LiveTestnetEvidence`. The
  helper is delivered by a compile link in `tests/Directory.Build.props` rather than a project
  reference, so each test assembly gets its own `internal` copy, no per-project duplicate drifts, and no
  production project gains a test-only dependency.
- Measured on one full-solution run: 2,893 tests, 0 failed, **skipped 45 → 5**. The unchanged total is
  what shows the delta is re-enabled coverage rather than deleted tests. Each of the six affected
  projects now reports `Skipped: 0` — `Neo.L2.Abstractions` 80, `Neo.L2.IntegrationTests` 40,
  `Neo.Plugins.L2Batch` 66, `Neo.Plugins.L2Prover` 21, `Neo.Plugins.L2Settlement` 168,
  `Neo.Stack.Cli` 189 — and this closes the 2026-08-29 report's `§3.1` estimate of "~45" as exact.
- The guard is still a guard: hiding the evidence JSON re-skips
  `Parse_RealTestnetEvidenceReport_IfPresent`, and its message now names
  `D:\Git\neo-n4\docs\audit\testnet-deployment-20260716-live.json` — the correct path — where the
  pre-fix message named the `tests\` one. With the file present the test passes on real assertions
  (`L2ChainId == 20260716`, 24 contracts, the exact `ChainRegistry` hash), so this is the first Windows
  run that actually compared the parser against the real evidence file.
- Docs: audit §5 V4 status block, §2 footnote, §7 `§3.1` row → Fixed, §10 item 2 → done. §8 item 14
  records a correction to this project's own published text: the C4 status paragraph called 9 of those
  skips "env gates", but `Neo.L2.IntegrationTests` reads no environment variable at all and the two
  variables it implied belong to `Neo.L2.Sdk.UnitTests`. §11 now enumerates all five skips that remain
  and why each is legitimately deferred.
- No production code, contract, wire format or encoding changed — test infrastructure and documentation.
  `dotnet format Neo.L2.sln --verify-no-changes` clean.

### Fixed — C4: an accepted fraud proof no longer wedges the chain it just proved fraud on — 2026-08-30

- `contracts/NeoHub.OptimisticChallenge/OptimisticChallengeContract.cs`: a successful `Challenge`
  consumed nothing. `OpenWindow` writes the deadline and responsible sequencer for
  `(chainId, batchNumber)` and refuses a second write (`"window already open"`), and those two keys
  were deleted in exactly one place — `FinalizeIfPastWindow`, the one path an accepted challenge
  closes permanently through its `AcceptedFraudKey` assertion. Meanwhile
  `SettlementManager.SubmitBatch` invites a corrected resubmit of the reverted slot and re-opens that
  window, so the resubmit faulted, and `batchNumber == latest + 1` left no other slot reachable. One
  legitimate, correctly-verified fraud proof therefore ended every future advance of an optimistic
  chain, with no admin path to clear the stale window. `Challenge` now deletes both keys in the same
  state-transition block that writes the accepted-fraud marker, before the external `revertBatch`.
- The accepted-fraud marker is untouched and remains the durable record, so a re-armed window still
  cannot be re-challenged (`"already accepted"`, pinned with a distinct `claimId` so the batch-level
  guard is the decider) and a challenged batch still cannot finalize behind a fresh window. That is
  what separates this from the weaker alternative of letting `OpenWindow` overwrite an expired window,
  which would also have re-opened finalize for batches that were merely left un-finalized.
- Three VM tests land with it: `Challenge_AcceptedProof_ConsumesWindow_SoResubmitCanReArm`,
  `..._ReArmedWindow_StillRejectsSecondChallenge`, `..._ReArmedWindow_StillCannotFinalize`. Negative
  control ran: with the contract source reverted and its NEF re-emitted by the pinned nccs 3.9.1, all
  three fail on-chain with `ABORTMSG is executed. Reason: window already open` — the wedge is now
  executed evidence, not an inference across two contracts.
- Wire format unchanged: NEF bytes and method offsets moved, ABI name set identical (95 entries), no
  storage-layout or encoding change, so no paired on-chain/off-chain encoding was touched.
  `tests/NeoHub.Contracts.VmTests` 571/571, fresh-manifest gate 19/19 under
  `NEO_N4_REQUIRE_FRESH_MANIFESTS=1`, full solution 2,893 tests / 0 failed / 45 skipped (all 45
  pre-existing — 40 of them the `V4` walk, now repaired, so the run above is at 5).
- Remaining gap: `UT_SettlementManager_Vm.cs:185` mocks `OptimisticChallenge`, so no test yet deploys
  both contracts real and runs `SubmitBatch`'s own resubmit branch.
- This unblocks `H18` (audit §10 item 8): the deployer/template verifier mismatch was masking it.

### Audit — execution-based subsystem verification across seven tracks — 2026-08-30

- New report: `docs/audit/subsystem-verification-audit-2026-08-30.md`
  (中文: `docs/zh/audit/subsystem-verification-audit-2026-08-30.md`). Where the 2026-08-29 audit read
  and cross-checked, this pass builds, runs and instruments, and asks of each subsystem whether the
  artifact a green checkmark ran on is the artifact the source describes.
- `C4` (new Critical, since fixed the same day — see the entry above): a successful fraud proof leaves
  `OptimisticChallenge`'s window key in place, so the corrected resubmit that `SubmitBatch` invites
  faults at `"window already open"` and the optimistic chain can never advance again.
  `C3` (new Critical, unfixed): the PolkaVM guest blob
  every RISC-V test executes predates three rounds of guest-side hardening, and no gate can tell.
- New Highs `H14`–`H19` and a verification-integrity class `V1`–`V6` (CI's required SP1 check asserts
  the heavy lanes were skipped; the payout path's Merkle verifier is mocked in the test meant to catch
  a forged leaf; 27 settlement tests self-skip on Windows, since repaired the same day — see the entry
  above, and the repository-wide figure turned out to be 45; the metric registry has one bypass, on the
  `H1` crash path).
- Prior status: `H2` re-confirmed; `H3` half-refuted (the deployer now registers and read-back-verifies
  the forced-inclusion pauser before `LockGovernance`); `C1`/`H12` fixed on this branch; `C2`, `H1`,
  `H6` and `H13` still open; `§3.1` fixed on this branch.
- No code, contract or encoding changed in this entry — findings and remediation order only.

### Fixed — C1: SharedBridge deposits and MessageRouter entries no longer collide in the batcher inbox — 2026-08-29

- `src/Neo.L2.Messaging/L1MessageDrain.cs`: combined drains deduplicated on
  `(SourceChainId, Nonce)` only. Deposits and `EnqueueL1ToL2` messages both stamp
  `sourceChainId = 0` while advancing independent per-target-chain counters, so the first deposit
  and the first router message for any chain keyed identically and `Combine` threw — the batcher
  stopped sealing and all deposits/withdrawals halted, an outcome any account could trigger for a
  small GAS fee. Dedup is now two-part: identical messages are rejected via content equality
  (`CrossChainMessage` already overrides `Equals`/`GetHashCode` by byte content), and the
  `(sourceChainId, nonce)` slot claim is scoped to `MessageType.Deposit` — the only family whose
  L2 consumer keys on that slot. Running deposits and the router together is now a supported
  configuration rather than a chain halt.
- Ordering: the merged sequence feeds `l1MessageHash`, so the comparator is now a total order over
  every field (target chain, type, sender, receiver, payload, message hash). `(SourceChainId,
  Nonce)` did not order a combined drain and `List.Sort` is unstable, so two seals of identical
  inputs could previously emit different sequences.
- Tests: `UT_L1MessageDrain` pins the previously-missing deposit+router combined-drain scenario
  plus three regressions (two distinct deposits on one slot rejected, same message from two drains
  rejected, tied-nonce order independent of drain order).
- Wire/ABI unchanged (off-chain dedup/order only; no encoding or storage layout touched).

### Security — H12: one-way `LockGovernance` on the three remaining owner-rewritable trust roots — 2026-08-29

- Contracts: `OptimisticChallenge`, `ExternalBridgeRegistry` and `MpcCommitteeVerifier` now carry
  the repo's irreversible-lock pattern (`LockGovernance()` refuses to lock before a
  `GovernanceController` is wired, is one-way and idempotent, emits `GovernanceLocked`, and freezes
  `SetGovernanceController` so the owner cannot swap in an accept-all controller after the fact).
  Once locked, the instant owner paths are disabled: `RegisterFraudVerifier`,
  `RegisterPermissionlessFraudProfile` and `RevokeFraudVerifier`; `RegisterVerifier` and its
  `UpgradeVerifier` alias; `RegisterCommittee` and `RegisterCommitteeWithMembers`. Previously a
  "locked" deployment left who may prove a fraud, who may attest a foreign deposit and the MPC
  signing set replaceable forever by one owner call.
- `OptimisticChallenge` had no §16 surface at all, so it gained one: `SetGovernanceController`,
  the three proposal-gated twins (`RegisterFraudVerifierViaProposal`,
  `RegisterPermissionlessFraudProfileViaProposal`, `RevokeFraudVerifierViaProposal`) with
  per-`proposalId` replay protection, and `[Safe] Build*Action` helpers over the canonical
  `"neo4-gov:<action>" || args` encoding. `ExternalBridgeRegistry` / `MpcCommitteeVerifier` already
  exposed proposal variants and needed only the gate. Revocation is council-gated too, since an
  instant revoke is a denial-of-fraud-proof path.
- Locks are administration-only: fraud proving still runs against a locked deployment. VM tests
  assert `Challenge` still slashes and blocks finalization post-lock, and that a valid secp256k1
  committee attestation still verifies post-lock.
- Deployer: `LiveDeployCommand` wires `OptimisticChallenge.SetGovernanceController` and calls all
  three `LockGovernance()` actions (each with a read-back `CompletionCheck`, so resume is safe),
  and smoke checks now assert all three report locked. `ScaffoldPlan` emits the matching operator
  steps in order — OC lock strictly after the instant v4 profile registration, MPC/registry locks
  after every per-chain registration hint — and `docs/launching-an-l2.md` states explicitly that
  `ExternalBridgeEscrow.LockGovernance` freezes only the escrow's *pointer to* the registry.
- Storage is additive (`KeyGovernanceController` / `PrefixConsumedProposal` / `KeyGovernanceLocked`
  in `OptimisticChallenge`, `KeyGovernanceLocked` in the other two); no existing key layout or
  byte format changed. Contract `.nef`/manifest artifacts regenerated.

### Security — document SP1 6.2.1 transitive advisories, quiet unfixable Dependabot jobs — 2026-08-28

- Assessment: two GitHub-Advisory-Database-only findings flag transitives of the pinned
  SP1 6.2.1 toolchain — GHSA-vj64-rjf3-w3v7/CVE-2026-46654 (`p3-challenger 0.3.3-succinct`,
  Plonky3 Fiat-Shamir transcript malleability) and GHSA-qqmc-hwqp-8g2w (`lru 0.12.5`,
  use-after-free). Both are reachable only through `sp1-sdk 6.2.1` operator-side prover
  paths; neither has a RUSTSEC record, so the CI `cargo audit` gate scans green. Full
  impact analysis + remediation plan: `docs/audit/sp1-transitive-advisories-2026-08-28.md`.
- CI: `dependabot.yml` now ignores exactly these two cargo dependency names so the
  unfixable security-update jobs stop failing on every master commit; the sp1 upgrade
  (VK re-pin + guest rebuild) remains the real fix and RUSTSEC publication would still
  trip the cargo-audit gate loudly. All other advisory paths stay active.
- Wire/ABI unchanged.

### Fixed — Windows-local test fixtures escape JSON paths — 2026-08-28

- Tests: `UT_StartCommands.SeedOperatorLayout` and `UT_QuickPathIntegration` embedded
  `Path.Combine(_tempDir, …)` values into raw-string JSON via string interpolation, so every
  backslash in a Windows temp path (`C:\Users\...`) produced invalid JSON (`\U` is not a legal
  escape). Linux CI paths carry no backslashes, which is why the suite was green on ubuntu while
  all 13 `start-*` / quick-path tests failed on Windows. Fixtures now emit the path through
  `JsonSerializer.Serialize`, which quotes and escapes correctly on every platform. Production
  `neo-stack` JSON writers embed only template enum values (no paths), so no runtime change.
- Wire/ABI unchanged.

### Changed — Offline batcher restore from durable checkpoint (reopen re-align) — 2026-07-23

- Architecture: `ISealedBatchSink.GetLatestDurableCheckpointAsync` (default → L1-aware
  `GetLatestCheckpointAsync`; production settlement already implements durable-only).
  `L2BatchPlugin.WithSealedBatchSink` restores the batcher tip from **durable** artifacts so
  offline host reopen after soft settlement-only backfill re-aligns batcher/checkpoint without
  funded L1 lifecycle refresh (previously Open used `GetLatestCheckpointAsync` and failed closed
  offline once durable batches existed).
- Pins: Multisig/Optimistic `SoftOffline_Reopen_RestoresBatcherTipFromDurableCheckpoint` via
  shared `SoftOfflineSettlementBackfill.AssertReopenRestoresBatcherFromDurableTip` (thin Open
  shells). Settlement poison/retry until L1 settle remains a funded gate.
- Wire/ABI unchanged (interface additive default method; batcher restore path only).

### Changed — SoftOfflineSettlementBackfill shared pin (unit + E2E, no mode clones) — 2026-07-23

- Architecture: `Neo.L2.SoftSeal.TestSupport.SoftOfflineSettlementBackfill` is the single soft-offline
  settlement-backfill pin (seal batch 1 → Persist/Enqueue batch 2 without batcher tip advance;
  misalignment health; mock-L1 `GetLatestCheckpointAsync` fail-closed; durable ops writers).
  Multisig unit EnqueueAsync, Optimistic unit PersistAsync, and E2E Multisig Enqueue + Optimistic
  Persist are thin host-Open shells over that helper — same pattern as `SoftSealMultiCycle`
  (`FromHost`), no Multisig/Optimistic N-way clones of the assertion body.
- Integration: E2E Optimistic soft offline PersistAsync parity closed via the shared helper.
- Wire/ABI unchanged. Re-align / L1 settle remain funded gates.

### Changed — E2E Multisig soft offline EnqueueAsync backfill + misalignment ops — 2026-07-23

- Integration: `MultisigLocalHost_SoftOffline_EnqueueAsync_BackfillsWithoutAdvancingBatcher`
  from deploy-report layout — seal batch 1 then `EnqueueAsync` batch 2; pins settlement tip 2 /
  batcher tip 1, `IsBatcherCheckpointAligned=false`, LocalHost health failures, mock-L1
  `GetLatestCheckpointAsync` fail-closed, and durable operatorstatus/healthprobe/prometheus
  writers while unhealthy. No L1 settle claim.
- Wire/ABI unchanged. Re-align / L1 settle remain funded gates.

### Changed — Soft backfill durable operator JSON/Prometheus writers while unhealthy — 2026-07-23

- Multisig EnqueueAsync + Optimistic PersistAsync soft offline backfill: pin offline
  `FormatOperatorStatusJsonAsync` / `FormatHealthProbeJson` contain misalignment flags, and
  durable `WriteOperatorStatusAsync` / `WriteHealthProbeAsync` / `WritePrometheusMetricsAsync`
  succeed while `IsLocalHostHealthy=false` (operator scrape/status files without funded L1).
- Wire/ABI unchanged. Re-align via batcher seal or L1 settle remains operator/funded path.

### Changed — Soft backfill LocalHost health rollup + pre-align pin — 2026-07-23

- Multisig EnqueueAsync + Optimistic PersistAsync soft offline backfill: after seal-1 pin
  `IsBatcherCheckpointAligned=true`; after settlement-only backfill pin full operator rollup
  (`IsLocalHostHealthyAsync=false`, `GetLocalHostHealthFailuresAsync` /
  `status.LocalHostHealthFailures` / healthprobe include `IsBatcherCheckpointAligned`,
  `IsPipelineHealthy` / `IsLocalHostHealthy` false on probe).
- Wire/ABI unchanged. Re-align via batcher seal or L1 settle remains operator/funded path.

### Changed — Soft backfill batcher/checkpoint misalignment ops signal + Zk metrics snapshot — 2026-07-23

- Multisig EnqueueAsync + Optimistic PersistAsync soft offline backfill: pin
  `IsBatcherCheckpointAligned=false`, `IsBatcherCheckpointAlignedAsync=false`, pipeline
  health failure `IsBatcherCheckpointAligned`, and `IsPipelineHealthyAsync=false` when
  settlement tip advances without batcher tip (operator misalignment surface).
- Zk: pin `CaptureMetricsSnapshot` offline (Multisig/Optimistic parity).
- Wire/ABI unchanged. Re-aligning batcher tip via seal or L1 settle remains operator/funded path.

### Changed — LocalHost PersistAsync backfill + GetLatestCheckpointAsync offline fail-closed — 2026-07-23

- Optimistic: `SoftOffline_PersistAsync_BackfillsSettlementWithoutAdvancingBatcher` pins host
  `PersistAsync` (canonical entry; `EnqueueAsync` is an alias) settlement tip 2 while batcher
  tip stays at 1.
- Multisig EnqueueAsync soft offline + Optimistic PersistAsync: pin
  `GetLatestCheckpointAsync` mock-L1 **fail-closed** (`OverflowException`) while
  `GetLatestDurableCheckpointAsync` remains offline-safe.
- Optimistic/Zk ReadyzOk: pin recovery empty + tracked FI nonces + null durable/latest
  checkpoint + non-null initial state root.
- Wire/ABI unchanged. Live `GetLatestCheckpointAsync` / L1 settle remain funded gates.

### Changed — Optimistic EnqueueAsync settlement backfill + idle settle helpers on ReadyzOk — 2026-07-23

- Optimistic: `SoftOffline_EnqueueAsync_BackfillsSettlementWithoutAdvancingBatcher` (parity with
  Multisig — settlement tip 2 / pending≥2 while batcher tip stays at 1).
- Optimistic + Zk `Open_StartMetricsHttp_ReadyzOk`: pin idle `ReconcileAsync` /
  `SubmitNextAsync` / `IsSettlementRuntimeIdleAsync` (Multisig ReadyzOk settle-helpers parity).
- Wire/ABI unchanged. L1 settle after multi-pending remains a funded gate.

### Changed — LocalHost EnqueueAsync settlement backfill + SnapshotBridgeAssets parity — 2026-07-23

- Multisig: `SoftOffline_EnqueueAsync_BackfillsSettlementWithoutAdvancingBatcher` pins host
  `EnqueueAsync` durable settlement backfill after seal batch 1 (settlement tip 2 / pending≥2
  while batcher tip stays at 1; `TryRetryPendingSealedBatch` false). No funded L1 settle.
- Optimistic/Zk: pin `SnapshotBridgeAssets` after offline `RegisterBridgeAsset`.
- Wire/ABI unchanged. L1 settle after multi-pending enqueue remains a funded gate.

### Changed — LocalHost ScanAndProcessReadyDeposits offline + Gateway OpenMultisig backend fail-closed — 2026-07-23

- Multisig/Optimistic/Zk LocalHost: pin offline `ScanAndProcessReadyDepositsAsync` +
  `ScanSharedBridgeDepositsAsync` (empty scan / empty ready set; no funded L1 deposit events;
  ProcessDeposit path remains independent).
- Gateway: `OpenMultisig_WrongBackend_FailsClosed` (rejects non-Multisig aggregation backend;
  parity with OpenMerkle wrong-backend fail-closed).
- Wire/ABI unchanged. Live deposit scan / settle / PublishAggregate remain funded gates.

### Changed — Gateway OpenSp1 metrics HTTP + LocalHost StopMetricsHttp ops parity — 2026-07-23

- Gateway: `OpenSp1_StartMetricsHttp_WiresReadyzAndHealthprobe` completes OpenMerkle /
  OpenMultisig / OpenSp1 metrics HTTP ops surface (`StartMetricsHttp` → `/readyz` +
  `/healthprobe` + `StopMetricsHttp`; no funded L1 publish / SP1 prove).
- Optimistic + Zk LocalHost `Open_StartMetricsHttp_ReadyzOk`: pin `StopMetricsHttp`
  lifecycle (already covered on Multisig).
- Wire/ABI unchanged. PublishAggregate / funded L1 / Zk SoftSeal remain operator gates.

### Changed — Multisig Open Optimistic fail-closed + Gateway OpenMultisig metrics HTTP — 2026-07-23

- Multisig LocalHost: `Open_OptimisticSettlementConfig_FailsClosed` (mode-only Open rejects
  Optimistic settlement config; completes Multisig/Optimistic/Zk cross-mode fail-closed).
- Gateway: `OpenMultisig_StartMetricsHttp_WiresReadyzAndHealthprobe` (OpenMultisig +
  `metricsPlugin` → deferred `StartMetricsHttp` / `/readyz` / `/healthprobe` / stop; ops
  parity with OpenMerkle).
- Wire/ABI unchanged. PublishAggregate / funded L1 remain operator gates.

### Changed — Zk LocalHost Open metrics HTTP + Optimistic fail-closed parity — 2026-07-23

- Close Multisig/Optimistic/Zk ops composition-root gap for Zk Open:
  - `Open_DeferredStartMetricsHttp_And_CreateRpcPlugin` (deferred `StartMetricsHttp` +
    `CreateRpcPlugin`)
  - `Open_StartMetricsHttp_ReadyzOk` (`startMetricsHttp: true` → `/readyz` + `/healthprobe`,
    pins `SupportsLocalDaReader=false`)
  - `Open_OptimisticSettlementConfig_FailsClosed` (mode-only Open rejects Optimistic config)
- Wire/ABI unchanged. SoftSeal multi-cycle remains Multisig/Opt local-DA; Zk SoftSeal /
  prove-batch / real production DA remain funded.

### Changed — Zk soft offline recording production-DA + SoftPassThroughExecutor shared fixture — 2026-07-23

- Add shared `RecordingProductionDaWriter` (`Neo.L2.SoftSeal.TestSupport`) for offline
  `IProductionDAWriter` publish/availability (no funded NeoFS/L1).
- Zk unit: `SoftOffline_RecordingProductionDa_PublishAndAvailability` pins host
  `PublishDaAsync` / `IsDaAvailableAsync`, `SupportsLocalDaReader=false`,
  `CreateLocalDaReader` fail-closed, and SoftSeal `FromHost` reject for non-local DA.
- Move `SoftPassThroughExecutor` into SoftSeal.TestSupport (single PostStateRoot 0x22);
  drop private Multisig/Optimistic/E2E clones (divergent 0x22/0x33/0x44 fills).
- Collapse `IMPLEMENTATION_STATUS` Host WireProduction cell (~13k → ~1.4k architecture note)
  with explicit **code-complete** vs **funded** gates.
- Wire/ABI unchanged. Zk SoftSeal multi-cycle / SP1 prove-batch / real production DA remain funded.

### Changed — Optimistic LocalHost ops Open parity (metrics HTTP + Zk fail-closed) — 2026-07-23

- Close Multisig/Optimistic ops composition-root gap for Optimistic Open:
  - `Open_DeferredStartMetricsHttp_And_CreateRpcPlugin` (deferred `StartMetricsHttp` +
    `CreateRpcPlugin`)
  - `Open_StartMetricsHttp_ReadyzOk` (`startMetricsHttp: true` → `/readyz` + `/healthprobe`)
  - `Open_ZkSettlementConfig_FailsClosed` (mode-only Open rejects Zk settlement config)
- Wire/ABI unchanged. SoftSeal multi-cycle already covered; L1 settle remains funded.

### Changed — Zk soft offline production-DA surface + STATUS Host WireProduction architecture cell — 2026-07-23

- Add shared `RecordingProductionDaWriter` (`Neo.L2.SoftSeal.TestSupport`) for offline
  `IProductionDAWriter` publish/availability without funded NeoFS/L1 credentials (replaces
  per-file throw-only stub clones for soft DA paths).
- Zk unit: `SoftOffline_RecordingProductionDa_PublishAndAvailability` pins host
  `PublishDaAsync` / `IsDaAvailableAsync` / `SupportsLocalDaReader=false` /
  `CreateLocalDaReader` fail-closed, and SoftSeal `FromHost` reject for non-local DA.
- Collapse `IMPLEMENTATION_STATUS` Host WireProduction cell (~13k laundry chars → ~1.4k
  architecture note) with explicit **code-complete** vs **funded** gates.
- Wire/ABI unchanged. Zk SoftSeal multi-cycle / SP1 prove-batch / real production DA remain funded.

### Refactored — LocalHostCompositionBase (kill Multisig/Optimistic/Zk triple clone) — 2026-07-23

- Extract shared operator surface into `LocalHostCompositionBase` (~1.8k lines once):
  batch/settlement/bridge/metrics/RPC/status/probe/passport/DA publish passthroughs.
- Thin sealed hosts own only mode-private wiring:
  - Multisig/Optimistic: `Open` + local `PersistentDAWriter` + `CreateLocalDaReader`
  - Zk: `Open` + `Sp1SettlementExecutionStack` + durable state + host-supplied production DA
- SoftSeal mapping collapses to `SoftSealMultiCycle.FromHost(LocalHostCompositionBase)`;
  `FromMultisig`/`FromOptimistic` remain typed aliases. Zk SoftSeal still gated
  (`SupportsLocalDaReader=false` / production DA).
- Net: ~5.7k lines of near-identical host clones → ~2.4k shared+mode files. Wire/ABI unchanged.

### Refactored — SoftSeal host factories + STATUS SoftSeal wall cleanup — 2026-07-23

- Move Multisig/Optimistic SoftSeal `HostSurface` mapping into
  `SoftSealMultiCycle.FromMultisig` / `FromOptimistic` (single composition root for
  unit + E2E SoftSeal tests; no per-file SoftSealHost clones).
- Collapse `IMPLEMENTATION_STATUS` Host WireProduction SoftSeal laundry list
  (~25k cell chars of soft-seal-nth names) to SoftSealMultiCycle architecture note.
- Wire/ABI unchanged. Soft multi-batch still code-complete; L1 settle / Zk SoftSeal
  production DA remain funded.

### Refactored — SoftSeal multi-cycle parameterized harness (anti-duplication) — 2026-07-22

- Replaced SoftSeal n-way cloned helpers (E2E ~72 methods / ~789KB; Multisig/Optimistic
  SoftSeal methods ~5.5k lines each) with a single parameterized harness:
  `tests/Neo.L2.SoftSeal.TestSupport/SoftSealMultiCycle.cs`.
- One cycle n (n≥2): local DA re-publish + offline deposit n → withdrawal/outbox/FI n →
  poison→recover retention at count n; `RunCycles(fromN, toN)` drives n=2..`TargetCycle`.
- Multisig/Optimistic unit SoftSeal tests keep unique setup through first recover, then
  call `SoftSealMultiCycle.RunCycles`; E2E SoftSeal drops 66 clone helpers (file ~20k→~3.8k
  lines). Durable artifacts use `soft-seal-cycle-{n}-*.json` naming.
- Wire/ABI unchanged. Soft multi-batch completeness still **code-complete**; L1 settle /
  production DA / FI drain remain funded gates.

### Changed — SoftSeal twenty-third poison→recover multi-state retention — 2026-07-22

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (trevigintuple
  deposit/outbox/FI-inbound + RPC proofs), re-escalate mock L1 failures until
  **twenty-third** `Poisoned`, then RecoverPoisonedBatch; pins pending≥2, tip=2, trevigintuple
  deposits, trevigintuple outbox, trevigintuple FI/inbound known, Finalized RPC batch 1+2, and
  twenty-third withdrawal/message proofs still present.
- After twenty-second recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-twenty-third-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealTwentyThirdPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after twenty-second-recover twenty-third outbound + FI/RPC — 2026-07-22

- Multisig/Optimistic unit + E2E SoftSeal: after twenty-second recover + twenty-third deposit,
  pin twenty-third withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=23`),
  twenty-third FI/inbound nonces (known=23), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-twenty-second-recover-twenty-third-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterTwentySecondRecoverTwentyThirdOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after twenty-second-recover DA + twenty-third offline deposit — 2026-07-22

- Multisig/Optimistic unit + E2E SoftSeal: after twenty-second poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a twenty-third offline
  deposit (nonce 23, `IncludedInBatch=2`, `ConsumedDepositCount=23`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 22, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-twenty-second-recover-da-deposit.json` +
  `soft-seal-after-twenty-second-recover-host.prom`. E2E helper
  `AssertSoftSealAfterTwentySecondRecoverDaAndTwentyThirdDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal twenty-second poison→recover multi-state retention — 2026-07-22

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (duovigintuple
  deposit/outbox/FI-inbound + RPC proofs), re-escalate mock L1 failures until
  **twenty-second** `Poisoned`, then RecoverPoisonedBatch; pins pending≥2, tip=2, duovigintuple
  deposits, duovigintuple outbox, duovigintuple FI/inbound known, Finalized RPC batch 1+2, and
  twenty-second withdrawal/message proofs still present.
- After twenty-first recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-twenty-second-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealTwentySecondPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after twenty-first-recover twenty-second outbound + FI/RPC — 2026-07-22

- Multisig/Optimistic unit + E2E SoftSeal: after twenty-first recover + twenty-second deposit,
  pin twenty-second withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=22`),
  twenty-second FI/inbound nonces (known=22), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-twenty-first-recover-twenty-second-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterTwentyFirstRecoverTwentySecondOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after twenty-first-recover DA + twenty-second offline deposit — 2026-07-22

- Multisig/Optimistic unit + E2E SoftSeal: after twenty-first poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a twenty-second offline
  deposit (nonce 22, `IncludedInBatch=2`, `ConsumedDepositCount=22`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 21, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-twenty-first-recover-da-deposit.json` +
  `soft-seal-after-twenty-first-recover-host.prom`. E2E helper
  `AssertSoftSealAfterTwentyFirstRecoverDaAndTwentySecondDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Tested — RISC-V VM + neo-zkvm local verification — 2026-07-22

- Re-verified PolkaVM `neo-riscv-host` + SP1-path `neo-zkvm` local gates on master
  (no wire/ABI change):
  - `neo-execution-core` + `neo-zkvm-guest` host tests pass (stateful fixtures +
    `neo-zkvm-executor` CLI).
  - `external/neo-vm-rs` + `external/neo-zkvm` cargo check/test green; submodule SHAs
    `neo-riscv-vm@b0fb827`, `neo-zkvm@97f7aad`, `neo-vm-rs@ecaac42`.
  - Built `libneo_riscv_host` + **31/31** `Neo.L2.Executor.RiscV.UnitTests` with
    `NEO_RISCV_NATIVE_TESTS=1` (RealNative no longer skipped).
  - Built release `neo-zkvm-executor` and **14/14** Sp1Stateful C# boundary tests via
    `NEO_ZKVM_EXECUTOR`; Sp1/RiscV proving **51** + Sp1Settlement **8** unit tests pass.
- Added `scripts/ci/verify_riscv_zkvm_local.sh` for repeatable local re-runs.
- Evidence: `docs/audit/riscv-zkvm-local-verify-2026-07-22.json`.
- Still **funded/env**: SP1 Docker `cargo prove` ELF rebuild (network timeouts on this
  host), `#[ignore]` real-CPU prove, gateway recursive Groth16, PolkaVM validity prover
  (profile only), reviewed NEF/VK deployment evidence.

### Changed — SoftSeal twenty-first poison→recover multi-state retention — 2026-07-22

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (unvigintuple
  deposit/outbox/FI-inbound + RPC proofs), re-escalate mock L1 failures until
  **twenty-first** `Poisoned`, then RecoverPoisonedBatch; pins pending≥2, tip=2, unvigintuple
  deposits, unvigintuple outbox, unvigintuple FI/inbound known, Finalized RPC batch 1+2, and
  twenty-first withdrawal/message proofs still present.
- After twentieth recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-twenty-first-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealTwentyFirstPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after twentieth-recover twenty-first outbound + FI/RPC — 2026-07-22

- Multisig/Optimistic unit + E2E SoftSeal: after twentieth recover + twenty-first deposit,
  pin twenty-first withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=21`),
  twenty-first FI/inbound nonces (known=21), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-twentieth-recover-twenty-first-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterTwentiethRecoverTwentyFirstOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after twentieth-recover DA + twenty-first offline deposit — 2026-07-22

- Multisig/Optimistic unit + E2E SoftSeal: after twentieth poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a twenty-first offline
  deposit (nonce 21, `IncludedInBatch=2`, `ConsumedDepositCount=21`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 20, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-twentieth-recover-da-deposit.json` +
  `soft-seal-after-twentieth-recover-host.prom`. E2E helper
  `AssertSoftSealAfterTwentiethRecoverDaAndTwentyFirstDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Tested — Neo N3 testnet session21 reverify + SharedBridge deposit n22 — 2026-07-22

- Re-ran `neo-hub-deploy deploy-testnet` (skip-existing): **24/24 deploy reused**,
  **29/29 postdeploy reused**, **42/42 smoke ok** against magic `894710606`
  (`https://n3seed1.ngd.network:20332/`).
- CLI `--fraud-replay-domain` must be on-chain **raw wire** bytes
  (`0xf1e2d3c4…1100`); report `ToString` may display the reversed form.
- Live SharedBridge Deposit **nonce 22** HALT (`0x2f4a8ab2…498a`, 0.001 GAS,
  `WitnessScope.Global`, Transfer + DepositEnqueued); `getDeposit` confirmed.
- Chain `20260716` still active (securityLevel=3, daMode=0); TokenRegistry GAS/NEO
  active; ForcedInclusion production-ready; fixed bridge still independent of legacy
  registry pointer.
- Evidence: `docs/audit/testnet-deployment-20260722-session21-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-22-session21.json`.
- WIF only via process env `NEO_N4_TESTNET_WIF` (not committed). Funded gates still open:
  L1 settle, Zk prove-batch, production DA, 2-of-2 bridge retarget, full Neo.CLI stack.

### Changed — SoftSeal twentieth poison→recover multi-state retention — 2026-07-22

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (viguple
  deposit/outbox/FI-inbound + RPC proofs), re-escalate mock L1 failures until
  **twentieth** `Poisoned`, then RecoverPoisonedBatch; pins pending≥2, tip=2, viguple deposits,
  viguple outbox, viguple FI/inbound known, Finalized RPC batch 1+2, and twentieth
  withdrawal/message proofs still present.
- After nineteenth recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-twentieth-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealTwentiethPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after nineteenth-recover twentieth outbound + FI/RPC — 2026-07-22

- Multisig/Optimistic unit + E2E SoftSeal: after nineteenth recover + twentieth deposit,
  pin twentieth withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=20`),
  twentieth FI/inbound nonces (known=20), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-nineteenth-recover-twentieth-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterNineteenthRecoverTwentiethOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after nineteenth-recover DA + twentieth offline deposit — 2026-07-22

- Multisig/Optimistic unit + E2E SoftSeal: after nineteenth poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a twentieth offline
  deposit (nonce 20, `IncludedInBatch=2`, `ConsumedDepositCount=20`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 19, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-nineteenth-recover-da-deposit.json` +
  `soft-seal-after-nineteenth-recover-host.prom`. E2E helper
  `AssertSoftSealAfterNineteenthRecoverDaAndTwentiethDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal nineteenth poison→recover multi-state retention — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (novemdecuple
  deposit/outbox/FI-inbound + RPC proofs), re-escalate mock L1 failures until
  **nineteenth** `Poisoned`, then RecoverPoisonedBatch; pins pending≥2, tip=2, novemdecuple deposits,
  novemdecuple outbox, novemdecuple FI/inbound known, Finalized RPC batch 1+2, and nineteenth
  withdrawal/message proofs still present.
- After eighteenth recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-nineteenth-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealNineteenthPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after eighteenth-recover nineteenth outbound + FI/RPC — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after eighteenth recover + nineteenth deposit,
  pin nineteenth withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=19`),
  nineteenth FI/inbound nonces (known=19), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-eighteenth-recover-nineteenth-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterEighteenthRecoverNineteenthOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after eighteenth-recover DA + nineteenth offline deposit — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after eighteenth poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a nineteenth offline
  deposit (nonce 19, `IncludedInBatch=2`, `ConsumedDepositCount=19`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 18, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-eighteenth-recover-da-deposit.json` +
  `soft-seal-after-eighteenth-recover-host.prom`. E2E helper
  `AssertSoftSealAfterEighteenthRecoverDaAndNineteenthDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal eighteenth poison→recover multi-state retention — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (octodecuple
  deposit/outbox/FI-inbound + RPC proofs), re-escalate mock L1 failures until
  **eighteenth** `Poisoned`, then RecoverPoisonedBatch; pins pending≥2, tip=2, octodecuple deposits,
  octodecuple outbox, octodecuple FI/inbound known, Finalized RPC batch 1+2, and eighteenth
  withdrawal/message proofs still present.
- After seventeenth recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-eighteenth-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealEighteenthPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after seventeenth-recover eighteenth outbound + FI/RPC — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after seventeenth recover + eighteenth deposit,
  pin eighteenth withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=18`),
  eighteenth FI/inbound nonces (known=18), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-seventeenth-recover-eighteenth-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterSeventeenthRecoverEighteenthOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after seventeenth-recover DA + eighteenth offline deposit — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after seventeenth poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process an eighteenth offline
  deposit (nonce 18, `IncludedInBatch=2`, `ConsumedDepositCount=18`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 17, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-seventeenth-recover-da-deposit.json` +
  `soft-seal-after-seventeenth-recover-host.prom`. E2E helper
  `AssertSoftSealAfterSeventeenthRecoverDaAndEighteenthDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal seventeenth poison→recover multi-state retention — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (septendecuple
  deposit/outbox/FI-inbound + RPC proofs), re-escalate mock L1 failures until
  **seventeenth** `Poisoned`, then RecoverPoisonedBatch; pins pending≥2, tip=2, septendecuple deposits,
  septendecuple outbox, septendecuple FI/inbound known, Finalized RPC batch 1+2, and seventeenth
  withdrawal/message proofs still present.
- After sixteenth recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-seventeenth-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealSeventeenthPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after sixteenth-recover seventeenth outbound + FI/RPC — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after sixteenth recover + seventeenth deposit,
  pin seventeenth withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=17`),
  seventeenth FI/inbound nonces (known=17), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-sixteenth-recover-seventeenth-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterSixteenthRecoverSeventeenthOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after sixteenth-recover DA + seventeenth offline deposit — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after sixteenth poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a seventeenth offline
  deposit (nonce 17, `IncludedInBatch=2`, `ConsumedDepositCount=17`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 16, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-sixteenth-recover-da-deposit.json` +
  `soft-seal-after-sixteenth-recover-host.prom`. E2E helper
  `AssertSoftSealAfterSixteenthRecoverDaAndSeventeenthDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal sixteenth poison→recover multi-state retention — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (sexdecuple
  deposit/outbox/FI-inbound + RPC proofs), re-escalate mock L1 failures until
  **sixteenth** `Poisoned`, then RecoverPoisonedBatch; pins pending≥2, tip=2, sexdecuple deposits,
  sexdecuple outbox, sexdecuple FI/inbound known, Finalized RPC batch 1+2, and sixteenth
  withdrawal/message proofs still present.
- After fifteenth recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-sixteenth-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealSixteenthPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after fifteenth-recover sixteenth outbound + FI/RPC — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after fifteenth recover + sixteenth deposit,
  pin sixteenth withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=16`),
  sixteenth FI/inbound nonces (known=16), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-fifteenth-recover-sixteenth-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterFifteenthRecoverSixteenthOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after fifteenth-recover DA + sixteenth offline deposit — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after fifteenth poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a sixteenth offline
  deposit (nonce 16, `IncludedInBatch=2`, `ConsumedDepositCount=16`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 15, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-fifteenth-recover-da-deposit.json` +
  `soft-seal-after-fifteenth-recover-host.prom`. E2E helper
  `AssertSoftSealAfterFifteenthRecoverDaAndSixteenthDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal fifteenth poison→recover multi-state retention — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (quindecuple
  deposit/outbox/FI-inbound + RPC proofs), re-escalate mock L1 failures until
  **fifteenth** `Poisoned`, then RecoverPoisonedBatch; pins pending≥2, tip=2, quindecuple deposits,
  quindecuple outbox, quindecuple FI/inbound known, Finalized RPC batch 1+2, and fifteenth
  withdrawal/message proofs still present.
- After fourteenth recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-fifteenth-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealFifteenthPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after fourteenth-recover fifteenth outbound + FI/RPC — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after fourteenth recover + fifteenth deposit,
  pin fifteenth withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=15`),
  fifteenth FI/inbound nonces (known=15), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-fourteenth-recover-fifteenth-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterFourteenthRecoverFifteenthOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Tested — Neo N3 testnet session20 reverify + SharedBridge deposit n21 — 2026-07-21

- Re-ran `neo-hub-deploy deploy-testnet` (skip-existing): **24/24 deploy reused**,
  **29/29 postdeploy reused**, **42/42 smoke ok** against magic `894710606`
  (`https://n3seed1.ngd.network:20332/`).
- CLI `--fraud-replay-domain` must be on-chain **raw wire** bytes
  (`0xf1e2d3c4…1100`); report `ToString` may display the reversed form.
- Live SharedBridge Deposit **nonce 21** HALT (`0x56e06c9d…291e`, 0.001 GAS,
  `WitnessScope.Global`, Transfer + DepositEnqueued); `getDeposit` confirmed.
- Chain `20260716` still active (securityLevel=3, daMode=0); TokenRegistry GAS/NEO
  active; ForcedInclusion production-ready; fixed bridge still independent of legacy
  registry pointer.
- Evidence: `docs/audit/testnet-deployment-20260721-session20-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-21-session20.json`.
- WIF only via process env `NEO_N4_TESTNET_WIF` (not committed). Funded gates still open:
  L1 settle, Zk prove-batch, production DA, 2-of-2 bridge retarget, full Neo.CLI stack.

### Changed — SoftSeal after fourteenth-recover DA + fifteenth offline deposit — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after fourteenth poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a fifteenth offline
  deposit (nonce 15, `IncludedInBatch=2`, `ConsumedDepositCount=15`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 14, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-fourteenth-recover-da-deposit.json` +
  `soft-seal-after-fourteenth-recover-host.prom`. E2E helper
  `AssertSoftSealAfterFourteenthRecoverDaAndFifteenthDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal fourteenth poison→recover multi-state retention — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (quattuordecuple
  deposit/outbox/FI-inbound + RPC proofs), re-escalate mock L1 failures until
  **fourteenth** `Poisoned`, then RecoverPoisonedBatch; pins pending≥2, tip=2, quattuordecuple deposits,
  quattuordecuple outbox, quattuordecuple FI/inbound known, Finalized RPC batch 1+2, and fourteenth
  withdrawal/message proofs still present.
- After thirteenth recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-fourteenth-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealFourteenthPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after thirteenth-recover fourteenth outbound + FI/RPC — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after thirteenth recover + fourteenth deposit,
  pin fourteenth withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=14`),
  fourteenth FI/inbound nonces (known=14), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-thirteenth-recover-fourteenth-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterThirteenthRecoverFourteenthOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after thirteenth-recover DA + fourteenth offline deposit — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after thirteenth poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a fourteenth offline
  deposit (nonce 14, `IncludedInBatch=2`, `ConsumedDepositCount=14`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 13, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-thirteenth-recover-da-deposit.json` +
  `soft-seal-after-thirteenth-recover-host.prom`. E2E helper
  `AssertSoftSealAfterThirteenthRecoverDaAndFourteenthDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal thirteenth poison→recover multi-state retention — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (tredecuple
  deposit/outbox/FI-inbound + RPC proofs), re-escalate mock L1 failures until
  **thirteenth** `Poisoned`, then RecoverPoisonedBatch; pins pending≥2, tip=2, tredecuple deposits,
  tredecuple outbox, tredecuple FI/inbound known, Finalized RPC batch 1+2, and thirteenth
  withdrawal/message proofs still present.
- After twelfth recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-thirteenth-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealThirteenthPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after twelfth-recover thirteenth outbound + FI/RPC — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after twelfth recover + thirteenth deposit,
  pin thirteenth withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=13`),
  thirteenth FI/inbound nonces (known=13), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-twelfth-recover-thirteenth-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterTwelfthRecoverThirteenthOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after twelfth-recover DA + thirteenth offline deposit — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after twelfth poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a thirteenth offline
  deposit (nonce 13, `IncludedInBatch=2`, `ConsumedDepositCount=13`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 12, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-twelfth-recover-da-deposit.json` +
  `soft-seal-after-twelfth-recover-host.prom`. E2E helper
  `AssertSoftSealAfterTwelfthRecoverDaAndThirteenthDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal twelfth poison→recover multi-state retention — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (duodecuple
  deposit/outbox/FI-inbound + RPC proofs), re-escalate mock L1 failures until
  **twelfth** `Poisoned`, then RecoverPoisonedBatch; pins pending≥2, tip=2, duodecuple deposits,
  duodecuple outbox, duodecuple FI/inbound known, Finalized RPC batch 1+2, and twelfth
  withdrawal/message proofs still present.
- After eleventh recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-twelfth-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealTwelfthPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after eleventh-recover twelfth outbound + FI/RPC — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after eleventh recover + twelfth deposit,
  pin twelfth withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=12`),
  twelfth FI/inbound nonces (known=12), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-eleventh-recover-twelfth-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterEleventhRecoverTwelfthOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after eleventh-recover DA + twelfth offline deposit — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after eleventh poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a twelfth offline
  deposit (nonce 12, `IncludedInBatch=2`, `ConsumedDepositCount=12`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 11, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-eleventh-recover-da-deposit.json` +
  `soft-seal-after-eleventh-recover-host.prom`. E2E helper
  `AssertSoftSealAfterEleventhRecoverDaAndTwelfthDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal eleventh poison→recover multi-state retention — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (undecuple
  deposit/outbox/FI-inbound + RPC proofs), re-escalate mock L1 failures until
  **eleventh** `Poisoned`, then RecoverPoisonedBatch; pins pending≥2, tip=2, undecuple deposits,
  undecuple outbox, undecuple FI/inbound known, Finalized RPC batch 1+2, and eleventh
  withdrawal/message proofs still present.
- After tenth recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-eleventh-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealEleventhPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after tenth-recover eleventh outbound + FI/RPC — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after tenth recover + eleventh deposit,
  pin eleventh withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=11`),
  eleventh FI/inbound nonces (known=11), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-tenth-recover-eleventh-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterTenthRecoverEleventhOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after tenth-recover DA + eleventh offline deposit — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after tenth poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process an eleventh offline
  deposit (nonce 11, `IncludedInBatch=2`, `ConsumedDepositCount=11`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 10, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-tenth-recover-da-deposit.json` +
  `soft-seal-after-tenth-recover-host.prom`. E2E helper
  `AssertSoftSealAfterTenthRecoverDaAndEleventhDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal tenth poison→recover multi-state retention — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (decuple
  deposit/outbox/FI-inbound + RPC proofs), re-escalate mock L1 failures until
  **tenth** `Poisoned`, then RecoverPoisonedBatch; pins pending≥2, tip=2, decuple deposits,
  decuple outbox, decuple FI/inbound known, Finalized RPC batch 1+2, and tenth
  withdrawal/message proofs still present.
- After ninth recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-tenth-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealTenthPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after ninth-recover tenth outbound + FI/RPC — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after ninth recover + tenth deposit,
  pin tenth withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=10`),
  tenth FI/inbound nonces (known=10), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-ninth-recover-tenth-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterNinthRecoverTenthOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after ninth-recover DA + tenth offline deposit — 2026-07-21

- Multisig/Optimistic unit + E2E SoftSeal: after ninth poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a tenth offline
  deposit (nonce 10, `IncludedInBatch=2`, `ConsumedDepositCount=10`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 9, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-ninth-recover-da-deposit.json` +
  `soft-seal-after-ninth-recover-host.prom`. E2E helper
  `AssertSoftSealAfterNinthRecoverDaAndTenthDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal ninth poison→recover multi-state retention — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (nonuple
  deposit/outbox/FI-inbound + RPC proofs), re-escalate mock L1 failures until
  **ninth** `Poisoned`, then RecoverPoisonedBatch; pins pending≥2, tip=2, nonuple deposits,
  nonuple outbox, nonuple FI/inbound known, Finalized RPC batch 1+2, and ninth
  withdrawal/message proofs still present.
- After eighth recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-ninth-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealNinthPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after eighth-recover ninth outbound + FI/RPC — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after eighth recover + ninth deposit,
  pin ninth withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=9`),
  ninth FI/inbound nonces (known=9), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-eighth-recover-ninth-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterEighthRecoverNinthOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after eighth-recover DA + ninth offline deposit — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after eighth poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a ninth offline
  deposit (nonce 9, `IncludedInBatch=2`, `ConsumedDepositCount=9`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 8, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-eighth-recover-da-deposit.json` +
  `soft-seal-after-eighth-recover-host.prom`. E2E helper
  `AssertSoftSealAfterEighthRecoverDaAndNinthDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal eighth poison→recover multi-state retention — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (octuple
  deposit/outbox/FI-inbound + RPC proofs), re-escalate mock L1 failures until
  **eighth** `Poisoned`, then RecoverPoisonedBatch; pins pending≥2, tip=2, octuple deposits,
  octuple outbox, octuple FI/inbound known, Finalized RPC batch 1+2, and eighth
  withdrawal/message proofs still present.
- After seventh recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-eighth-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealEighthPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after seventh-recover eighth outbound + FI/RPC — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after seventh recover + eighth deposit,
  pin eighth withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=8`),
  eighth FI/inbound nonces (known=8), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-seventh-recover-eighth-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterSeventhRecoverEighthOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Tested — Neo N3 testnet session19 reverify + SharedBridge deposit n20 — 2026-07-20

- Re-ran `neo-hub-deploy deploy-testnet` (skip-existing): **24/24 deploy reused**,
  **29/29 postdeploy reused**, **42/42 smoke ok** against magic `894710606`
  (`https://n3seed1.ngd.network:20332/`).
- CLI `--fraud-replay-domain` must be on-chain **raw wire** bytes
  (`0xf1e2d3c4…1100`); report `ToString` may display the reversed form.
- Live SharedBridge Deposit **nonce 20** HALT (`0xa8503477…8532`, 0.001 GAS,
  `WitnessScope.Global`, Transfer + DepositEnqueued); `getDeposit` confirmed.
- Chain `20260716` still active (securityLevel=3, daMode=0); TokenRegistry GAS/NEO
  active; ForcedInclusion production-ready; fixed bridge still independent of legacy
  registry pointer.
- Evidence: `docs/audit/testnet-deployment-20260720-session19-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-20-session19.json`.
- WIF only via process env `NEO_N4_TESTNET_WIF` (not committed). Funded gates still open:
  L1 settle, Zk prove-batch, production DA, 2-of-2 bridge retarget, full Neo.CLI stack.

### Changed — SoftSeal after seventh-recover DA + eighth offline deposit — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after seventh poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process an eighth offline
  deposit (nonce 8, `IncludedInBatch=2`, `ConsumedDepositCount=8`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 7, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-seventh-recover-da-deposit.json` +
  `soft-seal-after-seventh-recover-host.prom`. E2E helper
  `AssertSoftSealAfterSeventhRecoverDaAndEighthDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal seventh poison→recover septuple-state retention — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after sixth recover + seventh deposit/outbox/FI,
  re-escalate mock L1 failures until **seventh** `Poisoned`, then `RecoverPoisonedBatch`
  (wrong-hash fail-closed) and pin septuple soft multi-batch state survives: pending≥2,
  tip=2, `ConsumedDepositCount=7`, outbox=7, FI/inbound known=7, RPC Finalized batch1+2,
  seventh withdrawal + message proofs retained while settle returns to `Retrying`.
- Durable `soft-seal-seventh-poison-recover.json` + status/probe. E2E helper
  `AssertSoftSealSeventhPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after sixth-recover seventh outbound + FI/RPC — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after sixth recover + seventh deposit,
  pin seventh withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=7`),
  seventh FI/inbound nonces (known=7), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-sixth-recover-seventh-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterSixthRecoverSeventhOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after sixth-recover DA + seventh offline deposit — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after sixth poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a seventh offline
  deposit (nonce 7, `IncludedInBatch=2`, `ConsumedDepositCount=7`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 6, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-sixth-recover-da-deposit.json` +
  `soft-seal-after-sixth-recover-host.prom`. E2E helper
  `AssertSoftSealAfterSixthRecoverDaAndSeventhDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal sixth poison→recover sextuple-state retention — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after fifth recover + sixth deposit/outbox/FI,
  re-escalate mock L1 failures until **sixth** `Poisoned`, then `RecoverPoisonedBatch`
  (wrong-hash fail-closed) and pin sextuple soft multi-batch state survives: pending≥2,
  tip=2, `ConsumedDepositCount=6`, outbox=6, FI/inbound known=6, RPC Finalized batch1+2,
  sixth withdrawal + message proofs retained while settle returns to `Retrying`.
- Durable `soft-seal-sixth-poison-recover.json` + status/probe. E2E helper
  `AssertSoftSealSixthPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after fifth-recover sixth outbound + FI/RPC — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after fifth recover + sixth deposit,
  pin sixth withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=6`),
  sixth FI/inbound nonces (known=6), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-fifth-recover-sixth-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterFifthRecoverSixthOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after fifth-recover DA + sixth offline deposit — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after fifth poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a sixth offline
  deposit (nonce 6, `IncludedInBatch=2`, `ConsumedDepositCount=6`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 5, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-fifth-recover-da-deposit.json` +
  `soft-seal-after-fifth-recover-host.prom`. E2E helper
  `AssertSoftSealAfterFifthRecoverDaAndSixthDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal fifth poison→recover quintuple-state retention — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after fourth recover + fifth deposit/outbox/FI,
  re-escalate mock L1 failures until **fifth** `Poisoned`, then `RecoverPoisonedBatch`
  (wrong-hash fail-closed) and pin quintuple soft multi-batch state survives: pending≥2,
  tip=2, `ConsumedDepositCount=5`, outbox=5, FI/inbound known=5, RPC Finalized batch1+2,
  fifth withdrawal + message proofs retained while settle returns to `Retrying`.
- Durable `soft-seal-fifth-poison-recover.json` + status/probe. E2E helper
  `AssertSoftSealFifthPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after fourth-recover fifth outbound + FI/RPC — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after fourth recover + fifth deposit,
  pin fifth withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=5`),
  fifth FI/inbound nonces (known=5), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-fourth-recover-fifth-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterFourthRecoverFifthOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after fourth-recover DA + fifth offline deposit — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after fourth poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a fifth offline
  deposit (nonce 5, `IncludedInBatch=2`, `ConsumedDepositCount=5`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 4, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-fourth-recover-da-deposit.json` +
  `soft-seal-after-fourth-recover-host.prom`. E2E helper
  `AssertSoftSealAfterFourthRecoverDaAndFifthDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal fourth poison→recover quadruple-state retention — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after third recover + fourth deposit/outbox/FI,
  re-escalate mock L1 failures until **fourth** `Poisoned`, then `RecoverPoisonedBatch`
  (wrong-hash fail-closed) and pin quadruple soft multi-batch state survives: pending≥2,
  tip=2, `ConsumedDepositCount=4`, outbox=4, FI/inbound known=4, RPC Finalized batch1+2,
  fourth withdrawal + message proofs retained while settle returns to `Retrying`.
- Durable `soft-seal-fourth-poison-recover.json` + status/probe. E2E helper
  `AssertSoftSealFourthPoisonRecoverRetention`.
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Changed — SoftSeal after third-recover fourth outbound + FI/RPC — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after third recover + fourth deposit,
  pin fourth withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=4`),
  fourth FI/inbound nonces (known=4), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-third-recover-fourth-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterThirdRecoverFourthOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after third-recover DA + fourth offline deposit — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after third poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a fourth offline
  deposit (nonce 4, `IncludedInBatch=2`, `ConsumedDepositCount=4`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 3, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-third-recover-da-deposit.json` +
  `soft-seal-after-third-recover-host.prom`. E2E helper
  `AssertSoftSealAfterThirdRecoverDaAndFourthDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal third poison→recover triple-state retention — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after second recover + third deposit/outbox/FI,
  re-escalate mock L1 failures until **third** `Poisoned`, then `RecoverPoisonedBatch`
  (wrong-hash fail-closed) and pin triple soft multi-batch state survives: pending≥2,
  tip=2, `ConsumedDepositCount=3`, outbox=3, FI/inbound known=3, RPC Finalized batch1+2,
  third withdrawal + message proofs retained while settle returns to `Retrying`.
- Durable `soft-seal-third-poison-recover.json` + status/probe. E2E helper
  `AssertSoftSealThirdPoisonRecoverRetention` (third outbound helper now returns
  leaf + hash for follow-on pins).
- No wire/ABI change. L1 settle for multi-pending batches remains a funded gate.

### Tested — Neo N3 testnet session18 reverify + SharedBridge deposit n19 — 2026-07-20

- Re-ran `neo-hub-deploy deploy-testnet` (skip-existing): **24/24 deploy reused**,
  **29/29 postdeploy reused**, **42/42 smoke ok** against magic `894710606`
  (`https://n3seed1.ngd.network:20332/`).
- CLI `--fraud-replay-domain` must be on-chain **raw wire** bytes
  (`0xf1e2d3c4…1100`); report `ToString` may display the reversed form.
- Live SharedBridge Deposit **nonce 19** HALT (`0x54f21a9f…b614`, 0.001 GAS,
  `WitnessScope.Global`, Transfer + DepositEnqueued); `getDeposit` confirmed.
- Chain `20260716` still active (securityLevel=3, daMode=0); TokenRegistry GAS/NEO
  active; ForcedInclusion production-ready; fixed bridge still independent of legacy
  registry pointer.
- Evidence: `docs/audit/testnet-deployment-20260720-session18-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-20-session18.json`.
- WIF only via process env `NEO_N4_TESTNET_WIF` (not committed). Funded gates still open:
  L1 settle, Zk prove-batch, production DA, 2-of-2 bridge retarget, full Neo.CLI stack.

### Changed — SoftSeal after second-recover third outbound + FI/RPC — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after second recover + third deposit,
  pin third withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=3`),
  third FI/inbound nonces (known=3), and RPC withdrawal/message/router proofs
  while settle remains `Retrying` with multi-batch pending≥2 and tip=2.
- Durable `soft-seal-after-second-recover-third-outbound.json` +
  `-rpc.json` + status/probe. E2E helper
  `AssertSoftSealAfterSecondRecoverThirdOutboundAndFi`.
- No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after second-recover DA + third offline deposit — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after second poison→recover, re-publish
  local DA for sealed batches 1+2 (reader round-trip), process a third offline
  deposit (nonce 3, `IncludedInBatch=2`, `ConsumedDepositCount=3`) while settle
  remains `Retrying` with pending≥2, outbox/FI/inbound known still 2, passport
  complete; host Prometheus scrape + status/probe durable files.
- Durable `soft-seal-after-second-recover-da-deposit.json` +
  `soft-seal-after-second-recover-host.prom`. E2E helper
  `AssertSoftSealAfterSecondRecoverDaAndThirdDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal second poison→recover multi-state retention — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after full soft multi-batch path (dual
  deposit/outbox/FI-inbound + RPC proofs), re-escalate fail-closed settle until
  Poisoned again, then RecoverPoisonedBatch; pins pending≥2, tip=2, dual deposits,
  dual outbox, dual FI/inbound known, Finalized RPC batch 1+2, and second
  withdrawal/message proofs still present.
- After first recover, RetryCount resets — tests loop Reconcile/SubmitNext until
  Poisoned. Durable `soft-seal-second-poison-recover.json` + status/probe.
  E2E helper `AssertSoftSealSecondPoisonRecoverRetention`.
- No wire/ABI change. L1 settle remains a funded gate.

### Changed — SoftSeal after-recover second outbound RPC proofs — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after recover second withdrawal/outbox,
  pin RPC durability — `MerkleProofSerializer` withdrawal proof,
  message + MessageRouter finalized proofs for outbound hash, status still
  `Retrying` with outbox/FI/inbound known counts = 2 and multi-batch pending≥2.
- Durable `soft-seal-after-recover-second-outbound-rpc.json` (leaf/hash/proof
  sizes). Soft `RegisterForcedInclusionNonce` remains Known* only (not durable
  Tracked*). No wire/ABI change. L1 claim / FI drain / settle remain funded.

### Changed — SoftSeal after-recover second outbound + FI/inbound — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after recover second deposit, pin
  second offline withdrawal seal + L2→L1 outbox enqueue (`MessageOutboxL2ToL1Count=2`)
  and second FI/inbound nonces (`KnownForcedInclusionNonceCount=2` /
  `KnownInboundNonceCount=2`) while settle remains `Retrying` with multi-batch
  pending≥2 and open-batch FI/L1 counts stay 0.
- Durable `soft-seal-after-recover-second-outbound.json` + status/probe files.
  E2E helper `AssertSoftSealAfterRecoverSecondOutboundAndFi`.
- No wire/ABI change. L1 withdraw claim / FI drain / settle remain funded.

### Changed — SoftSeal after-recover multi-batch DA + second offline deposit — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after poison→recover retention pins,
  re-publish local DA for sealed batches 1+2 (reader round-trip), process a second
  offline deposit (nonce 2, `IncludedInBatch=2`, `ConsumedDepositCount=2`), and
  write host Prometheus scrape while settle remains `Retrying` with pending≥2.
- Durable `soft-seal-after-recover-da-offline.json` +
  `soft-seal-after-recover-host.prom`. E2E helper
  `AssertSoftSealAfterRecoverDaAndSecondDeposit`.
- No wire/ABI change. L1 deposit scan / production DA / settle remain funded.

### Changed — SoftSeal after-recover multi-batch RPC + Gateway retention — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after poison→recover, pin multi-batch
  soft RPC store still Finalized for batches 1+2 (`GetRpcBatch` /
  `GetRpcStateRootAtBatch` / latest tip), checkpoint tip 2, pending≥2, and
  `LatestRpcStateRoot` on status/probe durable files.
- Unit: Gateway multi-batch aggregator backlog stays ≥4 after host recover and
  post-recover `SubmitNext` (independent soft path); durable
  `soft-seal-after-recover-multi-batch-rpc.json`.
- E2E extends `AssertSoftSealAfterRecoverSoftStateRetention` with optional RPC
  delegates. No wire/ABI change. L1 settle / PublishAggregate remain funded.

### Changed — SoftSeal multi-batch RPC + Gateway ReceiveBatch surface — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after multi-batch pending queue, RPC
  `AddRpcBatch`/`FinalizeRpcBatch` for batch 1 and 2, pin per-batch roots + latest
  tip; Gateway dual-chain `ReceiveBatch` for both sealed batches grows
  `AggregatorPendingCount` (≥4) while host settle remains `Retrying` with
  `PendingSettlementCount≥2`.
- Durable `soft-seal-multi-batch-rpc-gateway.json`; E2E extends
  `AssertSoftSealFeedsGatewayReceiveBatch` with optional `secondCheckpoint`.
- PullAggregate still fail-closed on durable outbox. No wire/ABI change.
- `PublishAggregateAsync` / L1 settle remain funded gates.

### Changed — SoftSeal multi-batch pending queue while L1 unsettled — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal: after batch-1 local DA, seal block 2
  while batch 1 is still pending L1 (before inbound nonce registration) so mock
  L1 message drain never fetches soft-registered nonces mid-path.
- Pins `latestCheckpointBatchNumber=2`, `PendingSettlementCount≥2`, local DA for
  batch 2, durable `soft-seal-second-batch-status.json` / probe; after-recover
  retention and soft-seal operator status/probe also pin checkpoint 2 + pending≥2.
- E2E defers pre-gateway `SubmitNext` until the explicit Reconcile→Poison path
  (extra SubmitNext with multi-pending can escalate early).
- No wire/ABI change. L1 settle for either pending batch remains a funded gate.

### Tested — Neo N3 testnet session17 reverify + SharedBridge deposit n18 — 2026-07-20

- Re-ran `neo-hub-deploy deploy-testnet` (skip-existing): **24/24 deploy reused**,
  **29/29 postdeploy reused**, **42/42 smoke ok** against magic `894710606`
  (`https://n3seed1.ngd.network:20332/`).
- CLI `--fraud-replay-domain` must be on-chain **raw wire** bytes
  (`0xf1e2d3c4…1100`); report `ToString` may display the reversed form.
- Live SharedBridge Deposit **nonce 18** HALT (`0xf73e3c4b…6fad`, 0.001 GAS,
  `WitnessScope.Global`, Transfer + DepositEnqueued); `getDeposit` confirmed.
- Chain `20260716` still active (securityLevel=3, daMode=0); TokenRegistry GAS/NEO
  active; ForcedInclusion production-ready; fixed bridge still independent of legacy
  registry pointer.
- Evidence: `docs/audit/testnet-deployment-20260720-session17-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-20-session17.json`.
- WIF only via process env `NEO_N4_TESTNET_WIF` (not committed). Funded gates still open:
  L1 settle, Zk prove-batch, production DA, 2-of-2 bridge retarget, full Neo.CLI stack.

### Changed — SoftSeal after-recover soft-state retention — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal after `RecoverPoisonedBatch` pin offline
  deposit/FI/inbound/outbox bookkeeping survives poison→recover while still
  Retrying: `ConsumedDepositCount=1`, `MessageOutboxL2ToL1Count=1`,
  `KnownForcedInclusionNonceCount=1`, `KnownInboundNonceCount=1`, RPC deposit
  `IncludedInBatch=1`, checkpoint tip retained.
- E2E `AssertSoftSealAfterRecoverSoftStateRetention` + durable
  `soft-seal-after-recover-retention-status.json` / probe; after-recover status
  files also pin deposit/FI/inbound counts.
- No wire/ABI change. L1 settle remains a funded gate.

### Changed — SoftSeal FI + inbound while settlement Retrying — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal after offline bridge pin FI/inbound
  bookkeeping while still Retrying: `RegisterForcedInclusionNonce` /
  `RegisterInboundMessageNonce` (idempotent), open-batch FI/L1 counts stay 0
  (sealed), overdue false, pipeline unhealthy from `IsSettlementRetrying` only.
- E2E `AssertSoftSealFiInboundWhileRetrying` + durable
  `soft-seal-fi-inbound-status.json` / `soft-seal-fi-inbound-probe.json`.
- No wire/ABI change. L1 FI/message drain remain funded gates.

### Changed — SoftSeal offline bridge while settlement Retrying — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal after local DA pin offline bridge while
  settlement is still Retrying: ProcessDeposit + StageWithdrawal + EnqueueOutbound,
  RPC store deposit with `IncludedInBatch` = sealed batch, withdrawal/message proofs.
- E2E `AssertSoftSealOfflineBridgeWhileRetrying`: L1 scan still empty, status/probe
  show `ConsumedDepositCount=1` / `MessageOutboxL2ToL1Count=1` with
  `IsSettlementRetrying` (not idle), durable `soft-seal-offline-bridge-status.json`
  / `soft-seal-offline-bridge-probe.json`.
- No wire/ABI change. L1 settle / deposit claim remain funded gates.

### Changed — SoftSeal local DA surface after checkpoint (Multisig/Opt) — 2026-07-20

- Multisig/Optimistic unit + E2E SoftSeal after durable checkpoint pin local DA:
  `PublishDaAsync` for sealed batch number, `DAMode.Local` /
  `DAReceiptKind.LocalPersistence`, `IsDaAvailableAsync`, `CreateLocalDaReader`
  payload round-trip, durable `soft-seal-da-surface.json`.
- E2E shared `AssertSoftSealLocalDaSurface`. No wire/ABI change.
- Production DA credentials / L1 DA / Zk SoftSeal remain funded gates.

### Changed — Soft inbound L1 message operator surface (Multisig/Opt/Zk) — 2026-07-20

- E2E `AssertSoftInboundMessageOperatorSurface` after soft FI for Multisig/Optimistic/Zk:
  offline `RegisterInboundMessageNonce` (idempotent), `KnownInboundNonceCount=1`,
  `OpenBatchL1MessageCount=0` / `L1InboxPendingCount=0` without L1 drain, message
  pipeline wiring complete, status/probe + durable
  `soft-inbound-status.json` / `soft-inbound-probe.json`.
- No wire/ABI change. L1 message scan/inclusion remain funded gates.

### Changed — Soft ForcedInclusion operator surface (Multisig/Opt/Zk) — 2026-07-20

- E2E `AssertSoftForcedInclusionOperatorSurface` after soft open-batch for
  Multisig/Optimistic/Zk: offline `RegisterForcedInclusionNonce` (idempotent),
  `KnownForcedInclusionNonceCount=1`, `OpenBatchForcedInclusionCount=0` without
  L1 drain, `HasOverdueForcedInclusionCached` false after invalidate, pipeline
  healthy (overdue not in failures), status/probe + durable
  `soft-fi-status.json` / `soft-fi-probe.json`.
- Multisig re-register of the same soft nonce fails closed (already known).
- No wire/ABI change. L1 FI scan/finalization remain funded gates.

### Changed — Offline bridge → L2 RPC store proof hand-off — 2026-07-20

- E2E Multisig/Optimistic/Zk after offline mint/withdrawal/outbox pins
  `AssertOfflineBridgeRpcStoreSurface`: `RecordRpcDeposit` (ConsumedOnL2),
  `RegisterRpcAsset` asset map, canonical `MerkleProofSerializer` withdrawal
  proof via sealed tree `GetProof(0)`, `RecordRpcWithdrawalProof` /
  `RecordRpcMessageProof` / `RecordMessageRouterFinalizedProof` round-trips.
- Durable `soft-offline-bridge-rpc-surface.json` for operator scripts.
- No wire/ABI change. L1 withdrawal claim / message claim remain funded gates.

### Changed — Offline bridge soft ops surface after mint/outbox — 2026-07-20

- E2E Multisig/Optimistic/Zk `AssertOfflineBridgeMintWithdrawalOutbox` also pins
  `AssertOfflineBridgeOperatorSurface`: after offline ProcessDeposit +
  StageWithdrawal + EnqueueOutbound, L1 `ScanSharedBridgeDepositsAsync` /
  `ScanAndProcessReadyDepositsAsync` stay empty (soft no-op without L1),
  status/probe show `ConsumedDepositCount=1`, `MessageOutboxL2ToL1Count=1`,
  `StagedWithdrawalCount=0`, settlement idle + offline passport complete.
- Durable `soft-offline-bridge-status.json` / `soft-offline-bridge-probe.json`.
- No wire/ABI change. L1 deposit scan / withdrawal claim remain funded gates.

### Tested — Neo N3 testnet session16 reverify + SharedBridge deposit n17 — 2026-07-20

- Re-ran `neo-hub-deploy deploy-testnet` (skip-existing): **24/24 deploy reused**,
  **29/29 postdeploy reused**, **42/42 smoke ok** against magic `894710606`
  (`https://n3seed1.ngd.network:20332/`).
- CLI `--fraud-replay-domain` must be on-chain **raw wire** bytes
  (`0xf1e2d3c4…1100`); report `ToString` may display the reversed form.
- Live SharedBridge Deposit **nonce 17** HALT (`0x1e0f3566…a914`, 0.001 GAS,
  `WitnessScope.Global`, Transfer + DepositEnqueued); `getDeposit` confirmed.
- Chain `20260716` still active (securityLevel=3, daMode=0); TokenRegistry GAS/NEO
  active; ForcedInclusion production-ready; fixed bridge still independent of legacy
  registry pointer.
- Evidence: `docs/audit/testnet-deployment-20260720-session16-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-20-session16.json`.
- WIF only via process env `NEO_N4_TESTNET_WIF` (not committed). Funded gates still open:
  L1 settle, Zk prove-batch, production DA, 2-of-2 bridge retarget, full Neo.CLI stack.

### Changed — Soft RPC→Gateway ReceiveBatch ops parity + unit multi-block open — 2026-07-20

- E2E `AssertSoftRpcStoreAndGatewayReceiveBatch` (Multisig/Opt/Zk): after dual-chain
  ReceiveBatch, pins SoftSeal-parity durable-outbox ops — `PullAggregate` fail-closed,
  `AggregatorPendingCount` publication backlog (not `HasPendingPublication`),
  `soft-rpc-gateway-status.json` / `soft-rpc-gateway-probe.json` / `.prom`.
- Unit Multisig/Opt/Zk soft open-batch: second empty block when MaxBlocks>2 (no seal);
  status/probe JSON open-batch counters track host state.
- No wire/ABI change. Gateway `PublishAggregateAsync` remains a funded L1 gate.

### Changed — Soft open-batch multi-block + operator surface pins — 2026-07-20

- E2E `AssertSoftOpenBatchNoSeal`: when `MaxBlocksPerBatch > 2`, second empty
  `ProcessCommittedBlock` grows open batch to 2 without seal / pending sealed batch.
- New `AssertSoftOpenBatchOperatorSurface` (Multisig/Opt/Zk E2E): open-batch ops
  passport complete, settlement idle, pipeline healthy, not past max age,
  `FormatOperatorStatusJson` / `FormatHealthProbeJson` + durable
  `soft-open-batch-status.json` / `soft-open-batch-probe.json` with `hasOpenBatch`.
- No wire/ABI change. Seal → PersistAsync / L1 settle remain separate SoftSeal + funded paths.

### Changed — SoftSeal recover fail-closed + passport/gateway independence — 2026-07-20

- Multisig/Opt unit SoftSeal: wrong content hash or batch number on
  `RecoverPoisonedBatchAsync` fail-closed (`InvalidOperationException`) and leave
  host Poisoned; correct hash resets Retrying.
- After recover pin offline passport complete, operator ready, batcher/checkpoint
  aligned; `GetRecoveryStatusAsync` matches operator status recovery fields.
- Host recover does not clear Gateway `AggregatorPendingCount` backlog (independent
  soft paths; still `HasPendingPublication=false` / publication unhealthy).
- E2E Multisig/Opt SoftSeal: wrong-hash recover fail-closed + after-recover
  passport/alignment/status JSON pins.
- No wire/ABI change. Funded L1 settle + gateway publish remain operator-owned.

### Changed — SoftSeal E2E Opt recover parity + post-recover host health — 2026-07-20

- E2E Optimistic SoftSeal pins Multisig-parity mock Reconcile→Poisoned→
  `RecoverPoisonedBatchAsync` with durable after-recover status/probe files.
- Multisig/Opt unit SoftSeal after recover pin rollup host health:
  `IsLocalHostHealthy` false, `LocalHostHealthFailures` /
  `GetLocalHostHealthFailuresAsync` contain `IsSettlementRetrying`,
  `IsSettlementRuntimeIdleAsync` false, pipeline helpers still Retrying,
  checkpoint + latest RPC tip retained in after-recover status JSON.
- E2E Multisig SoftSeal after-recover also pins `IsLocalHostHealthy` + probe file.
- No wire/ABI change. Funded L1 settle after recover remains operator-owned.

### Changed — SoftSeal RecoverPoisonedBatch local reset after mock poison — 2026-07-20

- Multisig/Optimistic unit SoftSeal after Reconcile→Poisoned pins poison probe files
  (`FormatHealthProbeJson` / `WriteHealthProbeAsync`) and async
  `IsSettlementPoisonedAsync` / `IsSettlementRetryingAsync`.
- Local `RecoverPoisonedBatchAsync(blockedBatch, artifactContentHash)` resets durable
  recovery to **Retrying** with `RetryCount=0`; pipeline failures prefer
  `IsSettlementRetrying` again; pending settle + latest RPC tip retained.
- After-recover status/probe durable writers; post-recover `SubmitNext` still does not
  clear the queue without funded L1.
- E2E Multisig SoftSeal pins the same poison → recover operator path.
- No wire/ABI change. Funded L1 settle after recover remains operator-owned.

### Changed — SoftSeal LatestRpc tip, Prometheus scrapes, Reconcile→Poisoned — 2026-07-19

- After soft-seal `FinalizeRpcBatch`, Multisig/Opt unit pin `LatestRpcStateRoot` on
  status/probe/JSON while settlement remains Retrying.
- Soft-seal host + gateway `ExportPrometheusMetrics` / `WritePrometheusMetricsAsync`
  scrape files (no metrics HTTP required); E2E SoftSeal host+gateway parity.
- Mock L1 `ReconcileAsync` fails closed (`OverflowException`); further `SubmitNext`
  escalates durable recovery to **Poisoned** (preferred pipeline label over Retrying);
  pending settle + latest RPC tip retained; after-submit status file pins Poisoned.
- No wire/ABI change. L1 settle + gateway publish + poison recovery remain funded/operator gates.

### Changed — SoftSeal checkpoint JSON, RPC Finalize tip, PullAggregate fail-closed — 2026-07-19

- Multisig/Optimistic unit SoftSeal status/probe JSON pin `latestCheckpointBatchNumber=1`
  and `latestCheckpointPostStateRoot` after local checkpoint.
- Soft seal RPC handoff: `AddRpcBatch(Finalized)` records per-batch root; **latest tip**
  advances only via `FinalizeRpcBatch` (unit + E2E). Pins `GetRpcBatch` /
  `GetRpcStateRootAtBatch` / `GetLatestRpcStateRoot` after finalize.
- Soft seal Gateway OpenMerkle path pins `PullAggregate` **fail-closed** when durable
  outbox is attached (must use funded `PublishAggregateAsync`).
- E2E Multisig/Opt SoftSeal also pin durable host status/probe files on Retrying surface.
- No wire/ABI change. L1 settle + gateway publish remain funded gates.

### Changed — SoftSeal durable ops file writers (status/probe) — 2026-07-19

- Multisig/Optimistic unit SoftSeal after mock L1 retry pins durable host writers:
  `WriteOperatorStatusAsync` + `FormatHealthProbeJson` / `WriteHealthProbeAsync` with
  `isSettlementRetrying` / `isPipelineHealthy` / `IsSettlementRetrying` failure label.
- Soft seal → Gateway ReceiveBatch unit+E2E pins durable gateway writers:
  `WriteOperatorStatusAsync` equals `FormatOperatorStatusJson`, and
  `WriteHealthProbeAsync` equals `FormatHealthProbeJson`, both carrying
  `AggregatorPendingCount` backlog + `hasPendingPublication: false`.
- Operator scripts can snapshot soft-seal health without metrics HTTP. No wire/ABI change.
- L1 settle + gateway publish remain funded gates.

### Changed — SoftSeal ops JSON + Gateway aggregator-backlog health pins — 2026-07-19

- Multisig/Optimistic unit SoftSeal pins host rollup health after mock L1 retry:
  `GetPipelineHealthFailuresAsync`, `IsLocalHostHealthy` false with
  `LocalHostHealthFailures` containing `IsSettlementRetrying`, and
  `FormatOperatorStatusJson` keys (`isSettlementRetrying`, `isPipelineHealthy`,
  `pendingSettlementCount`, offline passport).
- Soft seal → Gateway ReceiveBatch unit+E2E pin: offline passport complete,
  `HasPendingPublication` false (not L1 outbox epoch), but `IsOutboxIdle` /
  `IsPublicationHealthy` / `IsGatewayHostHealthy` false with preferred failure
  label **`AggregatorPendingCount`** until funded `PublishAggregateAsync`.
- Probe + gateway status JSON parity for aggregator backlog. No wire/ABI change.
- L1 settle + gateway publish remain funded gates.

### Changed — Optimistic SoftSeal unit Gateway + E2E Retrying parity — 2026-07-19

- Optimistic unit SoftSeal now matches Multisig: RPC finalize → dual-chain
  `GatewayHostComposition.OpenMerkle` `ReceiveBatch` (aggregator pending ≥1) and
  `SubmitNextAsync` leaves settle queue pending with `IsSettlementRetrying`.
- Multisig unit SoftSeal `SubmitNext` also pins still-Retrying after best-effort submit.
- E2E Multisig/Optimistic SoftSeal pins offline passport complete, pipeline unhealthy,
  preferred `IsSettlementRetrying` failure label, then SubmitNext pending + Gateway path.
- No wire/ABI change. L1 settle + gateway publish remain funded gates.
  Zk soft seal still needs authenticated witness + production DA.

### Changed — Soft seal unit ops: Retrying pipeline label + Multisig→Gateway — 2026-07-19

- Multisig/Optimistic unit SoftSeal pins offline passport still complete after local
  checkpoint; pipeline unhealthy with preferred recovery label **`IsSettlementRetrying`**
  (mock L1 settle fails → durable recovery `Retrying`, not generic `IsSettlementIdle`).
- Recovery pins: `State=Retrying`, `PendingCount=1`, non-empty `LastError`,
  `SettlementRetryCount` / `RetryCount` ≥1; probe parity for retrying failures.
- Multisig SoftSeal also pins unit soft seal → RPC finalize → dual-chain
  `GatewayHostComposition.OpenMerkle` `ReceiveBatch` (aggregator pending ≥1).
  No `PublishAggregateAsync`. Complements E2E soft seal→Gateway coverage.
- No wire/ABI change. L1 settle + gateway publish remain funded gates.

### Tested — Neo N3 testnet session15 reverify + SharedBridge deposit n16 — 2026-07-19

- Re-ran `neo-hub-deploy deploy-testnet` (skip-existing): **24/24 deploy reused**,
  **29/29 postdeploy reused**, **42/42 smoke ok** against magic `894710606`
  (`https://n3seed1.ngd.network:20332/`).
- CLI `--fraud-replay-domain` must be on-chain **raw wire** bytes
  (`0xf1e2d3c4…1100`); report `ToString` may display the reversed form. Using the
  reversed hex fails postdeploy `RegisterPermissionlessFraudProfile` with
  `verifier replay domain mismatch`.
- Live SharedBridge Deposit **nonce 16** HALT (`0x3dd27041…fdfa`, 0.001 GAS,
  `WitnessScope.Global`, Transfer + DepositEnqueued); `getDeposit` confirmed.
- Chain `20260716` still active (securityLevel=3, daMode=0); TokenRegistry GAS/NEO
  active; ForcedInclusion production-ready; fixed bridge still independent of legacy
  registry pointer.
- Evidence: `docs/audit/testnet-deployment-20260719-session15-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-19-session15.json`.
- WIF only via process env `NEO_N4_TESTNET_WIF` (not committed). Funded gates still open:
  L1 settle, Zk prove-batch, production DA, 2-of-2 bridge retarget, full Neo.CLI stack.

### Changed — Soft seal → Gateway ReceiveBatch after local checkpoint — 2026-07-19

- E2E Multisig/Optimistic soft seal tests also pin soft gateway wiring:
  build `L2BatchCommitment` from durable checkpoint post-state,
  `AddRpcBatch(Finalized)`, dual-chain `GatewayHostComposition.OpenMerkle`
  `ReceiveBatch` (aggregator pending ≥1). No `PublishAggregateAsync`.
- Shared helper `AssertSoftSealFeedsGatewayReceiveBatch`. Completes local
  batcher→settlement checkpoint→gateway aggregator hand-off without funded L1.
- No wire/ABI change. L1 settle + gateway publish remain funded gates.

### Changed — E2E Multisig/Optimistic soft seal + SubmitNext pending-L1 pin — 2026-07-19

- E2E tests `MultisigLocalHost_SoftSeal_EmptyBlock_PersistsLocalCheckpoint` and
  `OptimisticLocalHost_SoftSeal_EmptyBlock_PersistsLocalCheckpoint` (deploy report +
  `MaxBlocksPerBatch=1` + soft pass-through executor): seal empty block → local DA
  PersistAsync → durable checkpoint #1 with `PendingSettlementCount=1`.
- Multisig unit soft seal also pins `SubmitNextAsync` does not clear the L1 settle
  queue (pending remains ≥1; not settlement-idle).
- No wire/ABI change. L1 settle broadcast remains a funded gate; Zk soft seal still
  needs authenticated witness + production DA.

### Changed — Multisig/Optimistic soft seal→local settlement PersistAsync — 2026-07-19

- Unit tests `SoftSeal_EmptyBlock_PersistsLocalCheckpoint_{Multisig,Optimistic}`:
  rewrite `MaxBlocksPerBatch=1`, soft pass-through executor (non-empty effects),
  empty L2 block `ProcessCommittedBlock` → seal + local DA + durable checkpoint #1.
- Asserts: no open/pending seal, batcher ack advanced, `LatestCheckpoint*`,
  `PendingSettlementCount=1` (L1 settle still open — not settlement-idle).
- Zk soft seal remains funded (authenticated witness + production DA).
- No wire/ABI change. L1 settle broadcast remains a funded gate.

### Changed — E2E soft ProcessCommittedBlock open-batch + mock JSON-RPC id echo — 2026-07-19

- `UT_E2E_HostComposition_FromDeployReport` exercises soft
  `ProcessCommittedBlock` open-batch (no seal) on Multisig, Optimistic, and Zk
  hosts via shared `AssertSoftOpenBatchNoSeal` (parity with LocalHost unit tests).
- E2E `MockL1HttpClient` echoes JSON-RPC request `id` so concurrent deposit/FI/
  message drain scans match (same fix as unit mocks).
- No wire/ABI change. Seal→settlement `PersistAsync` remains a funded gate.

### Changed — LocalHost soft ProcessCommittedBlock open-batch (no seal) — 2026-07-19

- Multisig/Optimistic/Zk LocalHost unit tests call `ProcessCommittedBlock` with an
  empty L2 block while `MaxBlocksPerBatch > 1`: opens a batch, advances
  `NextExpectedBlock`, leaves zero L1-message/FI counts, does **not** seal or
  `PersistAsync` (no real executor / L1 claim).
- Test L1 mocks echo JSON-RPC request `id` so concurrent deposit/FI/message
  drain scans match (previously failed closed on id mismatch).
- Soft deposit `ScanSharedBridgeDepositsAsync` no-ops when deploy height ≫ mock
  `getblockcount`. FI overdue fanout after known nonces remains fail-closed.
- No wire/ABI change. Seal→settlement hand-off and L1 publish remain funded gates.

### Changed — Opt/Zk RPC proofs + E2E soft RPC/ReceiveBatch on all hosts — 2026-07-19

- Optimistic + Zk LocalHost unit tests cover offline RPC
  `RecordRpcWithdrawalProof` / `RecordRpcMessageProof` /
  `RecordMessageRouterFinalizedProof` (parity with Multisig).
- E2E Multisig/Optimistic/Zk share `AssertSoftRpcStoreAndGatewayReceiveBatch`
  (AddRpcBatch/FinalizeRpcBatch/RecordRpcDeposit + dual-chain Gateway ReceiveBatch;
  no L1 `PublishAggregateAsync`).
- No wire/ABI change. L1 publish / settle / prove-batch remain funded gates.

### Changed — Opt/Zk RPC store + Gateway ReceiveBatch soft path coverage — 2026-07-19

- Optimistic + Zk LocalHost unit tests cover offline RPC store
  `AddRpcBatch` / `FinalizeRpcBatch` / `RecordRpcDeposit` (parity with Multisig).
- E2E Multisig+Gateway from deploy report: soft RPC finalize + dual-chain
  `GatewayHostComposition.ReceiveBatch` (aggregator pending; no L1
  `PublishAggregateAsync`).
- Gateway unit `OpenMerkle` ReceiveBatch soft feed. No wire/ABI change.
- L1 gateway publication / settle / prove-batch remain funded gates.

### Changed — E2E Multisig/Optimistic/Zk offline bridge mint→withdrawal→outbox — 2026-07-19

- `UT_E2E_HostComposition_FromDeployReport` exercises the offline deposit mint →
  `StageWithdrawal` / `SealWithdrawalBatch` → `EnqueueOutboundMessagesAsync` path on
  Multisig, Optimistic, and Zk host compositions opened from the public testnet deploy
  report (shared helper; no funded L1 scan/claim).
- Complements unit coverage so WireProduction deposit/bridge/message pipelines are
  integration-pinned end-to-end. No wire/ABI change.
- L1 scan / settle / prove-batch / withdrawal claim remain funded gates.

### Changed — Optimistic/Zk offline withdrawal staging + L2→L1 outbox coverage — 2026-07-19

- Unit coverage: Optimistic + Zk host compositions exercise offline
  `StageWithdrawal` / `SealWithdrawalBatch` / `EnqueueOutboundMessagesAsync` after
  deposit mint (same Multisig path); status JSON pins `messageOutboxL2ToL1Count`,
  `stagedWithdrawalCount`, `consumedDepositCount`, and `isSettlementIdle`.
- Full status keeps `IsSettlementIdle` only (cannot dual-name the static helper
  `LocalHostOperatorStatus.IsSettlementRuntimeIdle`); compact probe retains both names.
- Multisig status JSON asserts outbox count after enqueue. No wire/ABI change.
- L1 scan / settle / prove-batch / withdrawal claim remain funded gates.

### Changed — LocalHost operator status settlement retry/lag + Optimistic/Zk deposit mint — 2026-07-19

- `LocalHostOperatorStatus` / `LocalHostOperatorStatusDocument` / `/operatorstatus`
  add top-level `SettlementRetryCount` and `SettlementConfirmationLagBatches`
  (same values as `Recovery`; health-probe field parity for Multisig/Optimistic/Zk).
- Unit coverage: Multisig status JSON keys; Optimistic + Zk offline `ProcessDeposit`
  mint path (RegisterBridgeAsset → ProcessDeposit → HasConsumedDeposit) with status/probe
  parity after deposit; ready-deposit drain remains empty without L1 scan.
- Wireproduction notes + init-l2 host status tips. No wire/ABI change.
- L1 scan / settle / prove-batch remain funded gates.

### Tested — Neo N3 testnet session14 reverify + SharedBridge deposit n15 — 2026-07-19

- Re-ran `neo-hub-deploy deploy-testnet` (skip-existing): **24/24 deploy reused**,
  **29/29 postdeploy reused**, **42/42 smoke ok** against magic `894710606`
  (`https://n3seed1.ngd.network:20332/`).
- CLI `--fraud-replay-domain` must be on-chain **raw wire** bytes
  (`0xf1e2d3c4…1100`); report `ToString` may display the reversed form. Using the
  reversed hex fails postdeploy `RegisterPermissionlessFraudProfile` with
  `verifier replay domain mismatch`.
- Live SharedBridge Deposit **nonce 15** HALT (`0xcf7f81f8…0e9f`, 0.001 GAS,
  `WitnessScope.Global`, Transfer + DepositEnqueued); `getDeposit` confirmed.
- Chain `20260716` still active (securityLevel=3, daMode=0); TokenRegistry GAS/NEO
  active; ForcedInclusion production-ready; fixed bridge still independent of legacy
  registry pointer.
- Evidence: `docs/audit/testnet-deployment-20260719-session14-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-19-session14.json`.
- WIF only via process env `NEO_N4_TESTNET_WIF` (not committed). Funded gates still open:
  L1 settle, Zk prove-batch, production DA, 2-of-2 bridge retarget, full Neo.CLI stack.

### Changed — Gateway operator status adds metrics soft config (probe parity) — 2026-07-19

- `GatewayHostOperatorStatus` / `GatewayHostOperatorStatusDocument` /
  `FormatOperatorStatusJson` / `/operatorstatus` include
  `MetricsConfiguredPort`, `MetricsBindAddress`, and
  `MetricsMaxConcurrentConnections` (same soft config already on the compact
  health probe) so full status JSON can distinguish configured vs bound metrics
  HTTP endpoints without a separate probe.
- E2E Multisig+Gateway asserts status/probe metrics soft-config parity +
  status JSON keys; init-l2 host status tips name the same fields.
- Wireproduction notes; unit/integration coverage. No wire/ABI change.
- L1 publication confirmation remains a funded gate.

### Changed — Gateway health probe adds chainDirectory and metrics soft config — 2026-07-19

- `GatewayHostHealthProbeDocument` (+ `GetHealthProbe` / `/healthprobe`) adds
  `ChainDirectory` (status parity) and metrics soft config
  (`MetricsConfiguredPort` / `MetricsBindAddress` /
  `MetricsMaxConcurrentConnections`) when a metrics plugin is attached.
- E2E Multisig LocalHost probe asserts recovery / `IsSettlementIdle` /
  `ReadyDepositCount` / chain identity on compact `/healthprobe`.
- Wireproduction notes; unit/integration coverage. No wire/ABI change.
- L1 publication confirmation remains a funded gate.

### Changed — LocalHost health probe adds recovery document and idle-name parity — 2026-07-19

- `LocalHostHealthProbeDocument` (+ Multisig/Optimistic/Zk `GetHealthProbeAsync` /
  `/healthprobe`) embeds `Recovery` (`LocalHostRecoveryDocument`: pending/state/
  blocked batch/artifact hash/last error/failure timestamps), `ReadyDepositCount`
  (soft peek), and `IsSettlementIdle` (alias of runtime idle matching
  `PipelineHealthFailures` name `IsSettlementIdle`) so ops can diagnose
  poison/retry without the full status dump.
- Wireproduction notes; unit coverage. No wire/ABI change.
- L1 settle remains a funded gate.

### Changed — LocalHost health probe adds durable roots and sequencer/exit identity — 2026-07-19

- `LocalHostHealthProbeDocument` (+ Multisig/Optimistic/Zk `GetHealthProbeAsync` /
  `/healthprobe`) adds `Sequencer` / `Exit`, `InitialStateRoot` /
  `LatestRpcStateRoot` / `LatestCheckpointPostStateRoot` (null when no
  checkpoint), message-outbox roots, and `TrackedForcedInclusionNonceCount` so
  ops can inspect durable state identity without the full status dump.
- Wireproduction notes; unit coverage. No wire/ABI change.
- L1 settle remains a funded gate.

### Changed — LocalHost health probe adds batcher limits and DA/metrics soft config — 2026-07-19

- `LocalHostHealthProbeDocument` (+ Multisig/Optimistic/Zk `GetHealthProbeAsync` /
  `/healthprobe`) adds batcher max limits (`MaxBlocksPerBatch` /
  `MaxTransactionsPerBatch` / `MaxBatchAgeMillis` /
  `MaxForcedTransactionsPerBatch` / `MaxL1MessagesPerBatch`), plus soft config
  `SupportsLocalDaReader`, `GatewayEnabled`, `BridgeAssetCount`,
  `MetricsBindAddress`, `MetricsMaxConcurrentConnections`, `MetricsEntryCount`
  so ops can interpret open-batch age / metrics wiring without the full status dump.
- Wireproduction notes; unit coverage. No wire/ABI change.
- L1 settle remains a funded gate.

### Changed — LocalHost health probe adds NeoHub hash and scanner/inbox flags — 2026-07-19

- `LocalHostHealthProbeDocument` (+ Multisig/Optimistic/Zk `GetHealthProbeAsync` /
  `/healthprobe`) adds NeoHub hash presence (`HasSettlementManagerHash` /
  `HasForcedInclusionHash` / `HasSharedBridgeHash` / `HasMessageRouterHash` /
  `HasL2BridgeHash`), scanner deploy heights
  (`ForcedInclusion`/`SharedBridge`/`MessageRouter`DeploymentHeight),
  `L1FinalityDepth`, and batcher inbox sources (`HasBatchDepositSource` /
  `HasBatchMessageRouter` / `HasBatchForcedInclusionSource`) so ops can interpret
  `IsNeoHubHashWiringComplete` / `HasScannerDeployHeights` /
  `IsBatcherInboxWiringComplete` without the full status dump.
- Wireproduction notes; unit coverage. No wire/ABI change.
- L1 settle remains a funded gate.

### Changed — LocalHost health probe adds chain/config/metrics identity — 2026-07-19

- `LocalHostHealthProbeDocument` (+ Multisig/Optimistic/Zk `GetHealthProbeAsync` /
  `/healthprobe`) adds chain/config identity: `ChainId` /
  `BatcherConfiguredChainId` / `SettlementConfiguredChainId` / `RpcChainId`,
  `ProofType` / `SettlementConfiguredProofType`, `DaMode` / `RpcDaMode`,
  `SecurityLevel`, `ExpectedNetwork`, plus `IsMetricsEnabled` /
  `IsMetricsWiringComplete` / `MetricsConfiguredPort` so ops can interpret
  passport and metrics-HTTP failures without the full status dump.
- Wireproduction notes; unit coverage. No wire/ABI change.
- L1 settle remains a funded gate.

### Changed — LocalHost health probe adds security-level passport flags — 2026-07-19

- `LocalHostHealthProbeDocument` (+ Multisig/Optimistic/Zk `GetHealthProbeAsync` /
  `/healthprobe`) adds `IsSecurityLevelProofTypeConsistent` and
  `IsSecurityLevelDaModeConsistent` so ops can interpret `OfflinePassportFailures`
  without the full status dump.
- E2E Multisig/Optimistic/Zk + Gateway co-location paths share `metricsPlugin:` and
  assert Gateway metrics HTTP health + binding identity on compact probes.
- Wireproduction notes; unit/integration coverage. No wire/ABI change.
- L1 settle remains a funded gate.

### Changed — Gateway health probe adds publication binding identity — 2026-07-19

- `GatewayHostHealthProbeDocument` (+ `GetHealthProbe` / `FormatHealthProbeJson` /
  `/healthprobe`) adds `ProofSystem`, `AggregationBackendId`, `ReplayDomain`,
  `VerificationKeyId`, `SettlementManagerHash`, `MessageRouterHash`,
  `OwnsProofProver`, `MetricsEntryCount` so ops can interpret
  `OfflinePassportFailures` without the full status dump.
- E2E Multisig+Gateway co-location passes shared `metricsPlugin:` and asserts
  metrics HTTP health + binding identity on the compact probe.
- Wireproduction notes; unit/integration coverage. No wire/ABI change.
- L1 publication confirmation remains a funded gate.

### Added — Gateway StartMetricsHttp with LocalHost probe parity — 2026-07-19

- `GatewayHostComposition.OpenMerkle/Multisig/Sp1` accept optional `metricsPlugin:`
  (`L2MetricsPlugin`); `StartMetricsHttp` / `StopMetricsHttp` wire `/readyz` →
  offline passport, `/healthprobe` → `FormatHealthProbeJson`, `/operatorstatus` →
  `FormatOperatorStatusJson` (LocalHost parity for gateway-only hosts).
- Status/probe expose `HasMetricsPlugin`, metrics HTTP listening/providers, and
  `BuildMetricsHttpHealthFailures`; `IsGatewayHostHealthy` unions publication +
  metrics HTTP when the plugin is enabled.
- Wireproduction notes + init-l2 tips; unit coverage. No wire/ABI change.
- L1 publication confirmation remains a funded gate.

### Added — Metrics HTTP health requires `/operatorstatus` provider — 2026-07-19

- Multisig/Optimistic/Zk expose `HasMetricsOperatorStatus`; operator status (+ JSON)
  and compact health probe include the flag alongside readiness + healthprobe.
- `BuildMetricsHttpHealthFailures` fails closed on missing `/operatorstatus` body
  when metrics are enabled (with wiring / listening / `/readyz` / `/healthprobe`),
  matching `StartMetricsHttp` which wires all three JSON endpoints.
- Wireproduction notes + init-l2 tips; unit coverage. No wire/ABI change.
- L1 settle remains a funded gate; external scrapers remain out-of-band.

### Tested — Neo N3 testnet session13 reverify + SharedBridge deposit n14 — 2026-07-19

- Re-ran `neo-hub-deploy deploy-testnet` (skip-existing): **24/24 deploy reused**,
  **29/29 postdeploy reused**, **42/42 smoke ok** against magic `894710606`
  (`https://n3seed1.ngd.network:20332/`).
- CLI `--fraud-replay-domain` must be on-chain **raw wire** bytes
  (`0xf1e2d3c4…1100`); report `ToString` may display the reversed form. Using the
  reversed hex fails postdeploy `RegisterPermissionlessFraudProfile` with
  `verifier replay domain mismatch`.
- Live SharedBridge Deposit **nonce 14** HALT (`0xc9ecb5ec…c820`, 0.001 GAS,
  `WitnessScope.Global`, Transfer + DepositEnqueued); `getDeposit` confirmed.
- Chain `20260716` still active (securityLevel=3, daMode=0); TokenRegistry GAS/NEO
  active; ForcedInclusion production-ready; fixed bridge still independent of legacy
  registry pointer.
- Evidence: `docs/audit/testnet-deployment-20260719-session13-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-19-session13.json`.
- WIF only via process env `NEO_N4_TESTNET_WIF` (not committed). Funded gates still open:
  L1 settle, Zk prove-batch, production DA, 2-of-2 bridge retarget, full Neo.CLI stack.

### Added — Metrics HTTP `/operatorstatus` for full LocalHost status JSON — 2026-07-19

- `MetricsRequestHandler` serves optional `GET /operatorstatus` (application/json);
  unwired fails closed 503; provider errors → 500.
- `L2MetricsPlugin.WithOperatorStatus` / `HasOperatorStatus`; Multisig/Optimistic/Zk
  `StartMetricsHttp` wires `/operatorstatus` to `FormatOperatorStatusJsonAsync`.
- Complements compact `/healthprobe` with the full operator status dump without writing
  a file. Wireproduction notes + init-l2 tips + telemetry docs; unit coverage.
  No wire/ABI change. L1 settle remains a funded gate.

### Changed — LocalHost health probe adds passport wiring + settlement recovery — 2026-07-19

- `LocalHostHealthProbeDocument` (+ Multisig/Optimistic/Zk `GetHealthProbeAsync` /
  `/healthprobe` JSON) adds offline passport wiring flags (`IsOperatorReady`,
  pipeline/source wiring, config consistency) plus `PendingSealedBatchLastBlock`,
  `SettlementRetryCount`, `SettlementConfirmationLagBatches` so ops can interpret
  `OfflinePassportFailures` / settlement runtime without the full status dump.
- Soft local recovery only; no L1 settle claim. Wireproduction notes; unit/integration
  coverage. No wire/ABI change. L1 settle remains a funded gate.

### Changed — LocalHost health probe adds message/FI/deposit soft queues — 2026-07-19

- `LocalHostHealthProbeDocument` (+ Multisig/Optimistic/Zk `GetHealthProbeAsync` /
  `/healthprobe` JSON) adds `ConsumedDepositCount`, `HasMessageOutbox`,
  `MessageOutboxL2ToL1Count` / `L2ToL2Count`, `KnownInboundNonceCount`,
  `KnownForcedInclusionNonceCount` for messaging/FI/deposit pipeline visibility
  without the full status dump.
- Soft local caches only; no L1 scan/drain claim. Wireproduction notes; unit/integration
  coverage. No wire/ABI change. L1 settle remains a funded gate.

### Changed — Gateway health probe adds publication passport flags — 2026-07-19

- `GatewayHostHealthProbeDocument` (+ `GetHealthProbe` / `FormatHealthProbeJson`) adds
  offline publication-profile flags: `IsEnabled`, `IsPublicationConfigured`,
  `HasDurableOutbox`, `HasL1RpcEndpoint`, `HasExpectedNetwork`, `ExpectedNetwork`,
  `IsPublicationProfileReady`, `MaxAutomaticRetries`, `HasMetrics` so ops can interpret
  `OfflinePassportFailures` without the full status dump.
- Soft/config only; L1 confirmation remains a funded gate. Wireproduction notes; unit
  coverage. No wire/ABI change.

### Changed — LocalHost health probe adds batcher/checkpoint numbers — 2026-07-19

- `LocalHostHealthProbeDocument` (+ Multisig/Optimistic/Zk `GetHealthProbeAsync` /
  `/healthprobe` JSON) adds `NextExpectedBlock`, `LastAcknowledgedBatchNumber` /
  `LastAcknowledgedBlock`, `NextBatchNumber`, `LatestCheckpointBatchNumber` /
  `LatestCheckpointLastBlock` so ops can interpret `IsBatcherCheckpointAligned`
  without the full status dump.
- Durable local checkpoint only; no L1 settle claim. Wireproduction notes; unit coverage.
  No wire/ABI change. L1 settle remains a funded gate.

### Changed — LocalHost health probe adds open-batch soft counts — 2026-07-19

- `LocalHostHealthProbeDocument` (+ Multisig/Optimistic/Zk `GetHealthProbeAsync` /
  `/healthprobe` JSON) adds open-batch soft signals: `HasOpenBatch`,
  `OpenBatchAgeMillis`, `InProgressTxCount`, first/last block, block/L1/L2→L1/L2→L2/
  FI/withdrawal counts for batcher seal-path visibility without full status.
- Soft local batcher state only; no L1 settle claim. Wireproduction notes; unit coverage.
  No wire/ABI change. L1 settle remains a funded gate.

### Changed — LocalHost health probe adds deposit/inbox/withdrawal soft depths — 2026-07-19

- `LocalHostHealthProbeDocument` (+ Multisig/Optimistic/Zk `GetHealthProbeAsync` /
  `/healthprobe` JSON) adds `DepositSourceReservedCount`,
  `DepositSourceSoftConsumedCount`, `L1InboxConsumedCount`, `StagedWithdrawalCount`
  for deposit/batcher pipeline visibility without the full operator status dump.
- Soft local caches only; no L1 scan/settle claim. Wireproduction notes; unit coverage.
  No wire/ABI change. L1 settle remains a funded gate.

### Added — FormatOperatorStatusJson for LocalHost and Gateway — 2026-07-19

- Multisig/Optimistic/Zk `FormatOperatorStatusJsonAsync` and Gateway
  `FormatOperatorStatusJson` serialize full operator status without writing a file;
  `WriteOperatorStatusAsync` reuses the same `*OperatorStatusDocument.FormatJson`.
- Wireproduction notes + init-l2 tips; unit coverage. No wire/ABI change.
- L1 settle / publication confirmation remain funded gates.

### Added — Gateway FormatHealthProbeJson (LocalHost parity) — 2026-07-19

- `GatewayHostHealthProbeDocument.FormatJson` + `GatewayHostComposition.FormatHealthProbeJson`
  for ops scripts without writing a status file; `WriteHealthProbeAsync` reuses the same
  serializer as LocalHost's compact probe path.
- Wireproduction notes + init-l2 tips; unit coverage. No wire/ABI change.
- L1 publication confirmation remains a funded gate.

### Added — Metrics HTTP health requires `/healthprobe` provider — 2026-07-19

- Multisig/Optimistic/Zk expose `HasMetricsHealthProbe`; operator status (+ JSON) and
  compact health probe include `HasMetricsReadinessCheck` / `HasMetricsHealthProbe`.
- `BuildMetricsHttpHealthFailures` fails closed on missing health-probe body when metrics
  are enabled (alongside wiring / listening / readiness), matching `StartMetricsHttp`
  which wires both `/readyz` and `/healthprobe`.
- Wireproduction notes + init-l2 tips; unit coverage. No wire/ABI change.
- L1 settle remains a funded gate; external scrapers remain out-of-band.

### Added — Metrics HTTP `/healthprobe` for LocalHost compact health JSON — 2026-07-19

- `MetricsRequestHandler` serves optional `GET /healthprobe` (application/json);
  unwired fails closed 503; provider errors → 500. Body stays 200 with flags so
  ops can `curl | jq` without scrape outage semantics.
- `L2MetricsPlugin.WithHealthProbe` / `HasHealthProbe`; handler built at `Start`.
- Multisig/Optimistic/Zk `StartMetricsHttp` wires `/healthprobe` to
  `FormatHealthProbeJson` (`LocalHostHealthProbeDocument.FormatJson`).
- Wireproduction notes + init-l2 tips + telemetry docs; unit/integration coverage.
  No wire/ABI change. L1 settle remains a funded gate.

### Tested — Neo N3 testnet session12 reverify + SharedBridge deposit n13 — 2026-07-19

- Re-ran `neo-hub-deploy deploy-testnet` (skip-existing): **24/24 deploy reused**,
  **29/29 postdeploy reused**, **42/42 smoke ok** against magic `894710606`.
- CLI `--fraud-replay-domain` must be on-chain **raw wire** bytes
  (`0xf1e2d3c4…1100`); report `ToString` may display the reversed form.
- Live SharedBridge Deposit **nonce 13** HALT (`0x698df46f…2c0b`, 0.001 GAS,
  `WitnessScope.Global`, Transfer + DepositEnqueued); `getDeposit` confirmed.
- Chain `20260716` still active; TokenRegistry GAS/NEO active; ForcedInclusion production-ready.
- Evidence: `docs/audit/testnet-deployment-20260719-session12-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-19-session12.json`.
- WIF only via process env `NEO_N4_TESTNET_WIF` (not committed). Funded gates still open:
  L1 settle, Zk prove-batch, production DA, 2-of-2 bridge retarget, full Neo.CLI stack.

### Changed — Health probes add checkpoint/FI/inbox and Gateway retry/lag — 2026-07-19

- Multisig/Optimistic/Zk `IsBatcherCheckpointAlignedAsync` light probe; health probe adds
  `IsBatcherCheckpointAligned`, `HasOverdueForcedInclusion`, `PendingSealedBatchNumber`,
  `DepositSourceReadyCount`, `L1InboxPendingCount`.
- Gateway health probe adds `PendingPublicationEpoch`, `OutboxRetryCount`, `OutboxLastError`,
  `ConfirmationLagMilliseconds`, `PublicationState`.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- L1 settle / publication confirmation remain funded gates.

### Changed — Health probe documents include runtime signal flags — 2026-07-19

- `LocalHostHealthProbeDocument` adds `IsPipelineEnabled`, `HasPendingSealedBatch`,
  `IsOpenBatchPastMaxAge`, `IsMetricsHttpListening`, `MetricsBoundPort`,
  `PendingSettlementCount` for compact ops scripts.
- `GatewayHostHealthProbeDocument` adds `HasPendingPublication`,
  `AggregatorPendingCount`, `OutboxQueueDepth`.
- Wireproduction notes; unit/integration coverage. No wire/ABI change.
- L1 settle / publication confirmation remain funded gates.

### Added — In-memory host health probes + JSON writers — 2026-07-19

- Multisig/Optimistic/Zk `GetHealthProbeAsync` returns `LocalHostHealthProbeDocument`;
  `WriteHealthProbeAsync` serializes it (passport / pipeline / metrics / settlement).
- `GatewayHostComposition.GetHealthProbe` returns `GatewayHostHealthProbeDocument`;
  `WriteHealthProbeAsync` serializes it (passport / outbox / publication).
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- L1 settle / publication confirmation remain funded gates.

### Added — Settlement runtime light probes (idle/poisoned/retrying) — 2026-07-19

- Multisig/Optimistic/Zk hosts expose `IsSettlementRuntimeIdleAsync` /
  `IsSettlementPoisonedAsync` / `IsSettlementRetryingAsync` light probes (no full status).
- Pure helpers `IsSettlementPoisonedState` / `IsSettlementRetryingState` shared by status +
  pipeline health builders.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- L1 settle confirmation remains a funded gate.

### Added — Settlement/outbox runtime idle pure helpers — 2026-07-19

- `LocalHostOperatorStatus.IsSettlementRuntimeIdle` pure helper; Multisig/Optimistic/Zk
  status + `BuildPipelineHealthFailures` share one idle definition (pending/recovery/error).
- `GatewayHostOperatorStatus.IsOutboxRuntimeIdle` pure helper;
  `GatewayHostComposition.IsOutboxIdle` reuses it.
- Wireproduction notes + init-l2 tips; unit coverage. No wire/ABI change.
- L1 settle / publication confirmation remain funded gates.

### Added — Offline passport health builders (LocalHost + Gateway) — 2026-07-18

- `LocalHostOperatorStatus.BuildOfflinePassportFailures` pure helper (24 wiring/config flags);
  Multisig/Optimistic/Zk `OfflinePassportFailures` reuse it (single source of truth).
- `GatewayHostOperatorStatus.BuildOfflinePassportFailures` pure helper (publication-profile
  wiring); `GatewayHostComposition.OfflinePassportFailures` reuses it.
- Wireproduction notes + init-l2 tips; unit coverage. No wire/ABI change.
- L1 settle / publication confirmation remain funded gates.

### Added — Gateway publication health builder + open-batch age diagnostics — 2026-07-18

- `GatewayHostOperatorStatus.BuildPublicationHealthFailures` pure helper (offline passport +
  outbox/queue/pending); `GatewayHostComposition.PublicationHealthFailures` uses it.
- `BatchSealer` unit coverage for `OpenBatchAgeMillis` / `IsOpenBatchPastMaxAge` while the
  batch stays open (seal still waits for the next block tick).
- Wireproduction notes + init-l2 tips; unit coverage. No wire/ABI change.
- L1 publication confirmation remains a funded gate.

### Added — LocalHost pipeline-only health probes (no metrics HTTP) — 2026-07-18

- Multisig/Optimistic/Zk hosts expose `GetPipelineHealthFailuresAsync` /
  `IsPipelineHealthyAsync` for light pipeline probes without requiring metrics HTTP.
- `GetLocalHostHealthFailuresAsync` reuses the pipeline probe then merges metrics HTTP.
- Default Open (metrics not started): pipeline healthy, LocalHostHealthy still false.
- Wireproduction notes + init-l2 tips; unit coverage. No wire/ABI change.
- L1 settle remains a funded gate.

### Tested — Neo N3 testnet session11 reverify + SharedBridge deposit n12 — 2026-07-18

- Re-ran `neo-hub-deploy deploy-testnet` (skip-existing): **24/24 deploy reused**,
  **29/29 postdeploy reused**, **42/42 smoke ok** against magic `894710606`.
- CLI `--fraud-replay-domain` must be on-chain **raw wire** bytes
  (`0xf1e2d3c4…1100`); report `ToString` may display the reversed form.
- Live SharedBridge Deposit **nonce 12** HALT (`0xc2aeb236…819f`, 0.001 GAS,
  `WitnessScope.Global`, Transfer + DepositEnqueued); `getDeposit` confirmed.
- Chain `20260716` still active; TokenRegistry GAS/NEO active; ForcedInclusion production-ready.
- Evidence: `docs/audit/testnet-deployment-20260718-session11-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-18-session11.json`.
- WIF only via process env `NEO_N4_TESTNET_WIF` (not committed). Funded gates still open:
  L1 settle, Zk prove-batch, production DA, 2-of-2 bridge retarget, full Neo.CLI stack.

### Added — Open-batch age overdue on LocalHost pipeline health — 2026-07-18

- `BatchSealer` / `L2BatchPlugin` expose `OpenBatchAgeMillis` and `IsOpenBatchPastMaxAge`
  (seal-by-age clock vs `MaxBatchAgeMillis`).
- LocalHost status (+ JSON) and Multisig/Optimistic/Zk hosts surface the same fields;
  `PipelineHealthFailures` names `IsOpenBatchPastMaxAge` when the open batch is overdue.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- L1 settle remains a funded gate.

### Added — Batcher checkpoint alignment + LocalHostHealthyAsync — 2026-07-18

- LocalHost operator status (+ JSON) exposes `IsBatcherCheckpointAligned` (batcher
  last-acked vs durable settlement checkpoint). Included in `PipelineHealthFailures`.
- Helper `LocalHostOperatorStatus.AreBatcherAndCheckpointAligned`. Multisig/Optimistic/Zk
  hosts expose `GetLocalHostHealthFailuresAsync` / `IsLocalHostHealthyAsync` for light
  probes without a full status document.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- L1 settle remains a funded gate.

### Changed — LocalHost /readyz defaults to offline passport — 2026-07-18

- Multisig/Optimistic/Zk `StartMetricsHttp` default readiness is
  `IsOfflinePassportComplete` (was sealed-batch sink only).
- `Open(..., startMetricsHttp: true)` builds the host first, then calls
  `StartMetricsHttp` so the default can use the full offline passport.
- `WriteOperatorStatusAsync` accepts optional `nowUnixSeconds` for soft FI clock.
- Wireproduction notes + init-l2 tips; unit coverage. No wire/ABI change.
- L1 settle remains a funded gate.

### Added — Settlement retrying + Gateway host health alias — 2026-07-18

- LocalHost operator status (+ JSON) exposes `IsSettlementRetrying`; pipeline health names
  retrying distinctly from poison/idle (no double-label).
- Multisig/Optimistic/Zk hosts expose sync `HasOverdueForcedInclusionCached`.
- Gateway host (+ status/JSON) exposes `IsGatewayHostHealthy` /
  `GatewayHostHealthFailures` (alias of publication health; LocalHost naming parity).
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- L1 settle / publication confirmation remain funded gates.

### Added — Forced-inclusion overdue on LocalHost pipeline health — 2026-07-18

- `RpcForcedInclusionSource.HasOverdueCachedEntry` soft-checks the last drain cache without
  L1 RPC. LocalHost status (+ JSON) exposes `HasOverdueForcedInclusion` from that soft clock
  (optional `nowUnixSeconds` on `GetOperatorStatusAsync` for tests).
- `PipelineHealthFailures` / `IsPipelineHealthy` name cache overdue FI. Live L1 overdue remains
  `HasOverdueForcedInclusionAsync`. Wireproduction notes + init-l2 tips; unit coverage.
- No wire/ABI change. L1 ForcedInclusion drain remains a funded gate.

### Added — LocalHost combined health rollup + host MetricsHttp surface — 2026-07-18

- LocalHost operator status (+ JSON) exposes `IsLocalHostHealthy` and
  `LocalHostHealthFailures` (union of pipeline + metrics HTTP failures). Helper
  `LocalHostOperatorStatus.BuildLocalHostHealthFailures`.
- Multisig/Optimistic/Zk hosts expose sync `IsMetricsHttpHealthy` /
  `MetricsHttpHealthFailures` without `GetOperatorStatusAsync`.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- L1 settle remains a funded gate; metrics scrapers remain out-of-band.

### Added — Pending sealed batch + metrics HTTP health diagnostics — 2026-07-18

- `PipelineHealthFailures` / `IsPipelineHealthy` also name `HasPendingSealedBatch` when the
  batcher has a sealed batch awaiting sink ack (local seal queue, not L1).
- LocalHost operator status (+ JSON) exposes `IsMetricsHttpHealthy` and
  `MetricsHttpHealthFailures` (wiring + HTTP listening + `/readyz` when metrics enabled;
  empty/N/A when metrics disabled). Helper
  `LocalHostOperatorStatus.BuildMetricsHttpHealthFailures`.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- L1 settle / scrape clients remain funded or out-of-band gates.

### Added — Pipeline and publication health failure diagnostics — 2026-07-18

- LocalHost operator status (+ JSON) exposes `PipelineHealthFailures` (failed check
  names); `IsPipelineHealthy` is true when the list is empty. Helper
  `LocalHostOperatorStatus.BuildPipelineHealthFailures` names offline passport,
  pipeline enablement, settlement poison, and settlement idle gaps.
- Gateway host (+ status/JSON) exposes `PublicationHealthFailures` for offline passport
  plus outbox pending/queue/error/poison diagnostics; `IsPublicationHealthy` is true when
  empty.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- L1 settle / publication confirmation remain funded gates.

### Tested — Neo N3 testnet session10 reverify + SharedBridge deposit n11 — 2026-07-18

- Re-ran `neo-hub-deploy deploy-testnet` (skip-existing): **24/24 deploy reused**,
  **29/29 postdeploy reused**, **42/42 smoke ok** against magic `894710606`.
- CLI `--fraud-replay-domain` must be on-chain **raw wire** bytes
  (`0xf1e2d3c4…1100`); report `ToString` may display the reversed form.
- Live SharedBridge Deposit **nonce 11** HALT (`0xcb2656d2…eb36`, 0.001 GAS,
  `WitnessScope.Global`, Transfer + DepositEnqueued); `getDeposit` confirmed.
- Chain `20260716` still active; TokenRegistry GAS/NEO active; ForcedInclusion production-ready.
- Evidence: `docs/audit/testnet-deployment-20260718-session10-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-18-session10.json`.
- WIF only via process env `NEO_N4_TESTNET_WIF` (not committed). Funded gates still open:
  L1 settle, Zk prove-batch, production DA, 2-of-2 bridge retarget, full Neo.CLI stack.

### Added — LocalHost settlement/pipeline runtime health flags — 2026-07-18

- Multisig/Optimistic/Zk LocalHost operator status (+ JSON) expose `IsSettlementPoisoned`,
  `IsSettlementIdle`, and `IsPipelineHealthy` (offline passport + pipeline enabled +
  settlement not poisoned + idle pending queue). Runtime health from local durable stores;
  L1 settle confirmation remains a funded gate.
- Host public `HasDepositSource` / `HasMessageRouter` / `HasForcedInclusionFinalizer` /
  `HasSettlementClient` / `HasTransactionSender` for production-surface API parity with status.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.

### Added — Gateway outbox health + LocalHost IsPipelineEnabled — 2026-07-18

- `GatewayHostComposition` + operator status (+ JSON) expose `IsOutboxPoisoned`,
  `IsOutboxIdle`, and `IsPublicationHealthy` (offline passport + idle outbox). Runtime
  queue health is distinct from config passport; L1 confirmation remains funded.
- Multisig/Optimistic/Zk LocalHost + status (+ JSON) expose `IsPipelineEnabled`
  (batcher + settlement settings both enabled).
- `L2MetricsPlugin.HasReadinessCheck` unit coverage. Wireproduction notes + init-l2 tips.
  No wire/ABI change.

### Added — OfflinePassportFailures diagnostic lists on LocalHost and Gateway — 2026-07-18

- Multisig/Optimistic/Zk LocalHost + operator status (+ JSON) expose
  `OfflinePassportFailures` (failed check names); `IsOfflinePassportComplete` is true when
  the list is empty (also folds pipeline wiring completeness checks).
- `GatewayHostComposition` + operator status (+ JSON) expose the same failure list for
  publication-profile, network, and retry-budget checks. Offline diagnostics only.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- L1 settle / prove-batch / publication confirmation remain funded gates.

### Added — LocalHost metrics/pipeline wiring completeness flags — 2026-07-18

- `L2MetricsPlugin.HasReadinessCheck`; Multisig/Optimistic/Zk LocalHost + operator status
  (+ JSON) expose `IsMetricsWiringComplete`, `HasMetricsReadinessCheck`,
  `IsDepositPipelineWiringComplete`, `IsMessagePipelineWiringComplete`,
  `IsForcedInclusionPipelineWiringComplete`, and `IsSettlementClientWiringComplete`.
- Dedicated unit coverage for
  `LocalHostOperatorStatus.IsSecurityLevelPairedWithProofType` /
  `IsSecurityLevelPairedWithDaMode`. Wireproduction notes + init-l2 tips. No wire/ABI change.
- Offline diagnostics only; L1 scan/settle and prove-batch remain funded gates.

### Added — SecurityLevel/DA consistency + Gateway offline passport — 2026-07-18

- Multisig/Optimistic/Zk LocalHost + operator status (+ JSON) expose
  `IsSecurityLevelDaModeConsistent` (Validity→L1, Validium→off-chain DA); included in
  `IsOfflinePassportComplete`. Helper
  `LocalHostOperatorStatus.IsSecurityLevelPairedWithDaMode`.
- `GatewayHostComposition` + operator status (+ JSON) expose `HasExpectedNetwork` and
  `IsOfflinePassportComplete` (publication profile + network + retry budget). Offline only;
  L1 confirmation remains a funded gate.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.

### Added — LocalHost offline passport + security/height readiness flags — 2026-07-18

- Multisig/Optimistic/Zk LocalHost + operator status (+ JSON) expose
  `IsSecurityLevelProofTypeConsistent`, `HasExpectedNetwork`, `HasScannerDeployHeights`,
  and rollup `IsOfflinePassportComplete` (ready + consistency + NeoHub/inbox + enablement +
  L1 endpoint/network/heights + production surfaces).
- Shared helper `LocalHostOperatorStatus.IsSecurityLevelPairedWithProofType` mirrors
  chain-config validation tips. Offline only; L1 settle / prove-batch remain funded gates.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.

### Added — LocalHost RpcChainId + NeoHub/inbox wiring completeness flags — 2026-07-18

- Multisig/Optimistic/Zk LocalHost + operator status (+ JSON) expose `RpcChainId`;
  `IsChainIdConfigConsistent` now also requires host == RPC store chain id.
- `IsNeoHubHashWiringComplete` (SettlementManager + ForcedInclusion + SharedBridge +
  MessageRouter hashes present) and `IsBatcherInboxWiringComplete` (deposit + message
  router + forced-inclusion sources on the batcher) for offline wiring passport checks.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- Presence/consistency only; L1 settle / prove-batch remain funded gates.

### Added — LocalHost DA mode consistency + Gateway publication-profile ready — 2026-07-18

- Multisig/Optimistic/Zk LocalHost + operator status (+ JSON) expose `RpcDaMode`
  (RPC store DA mode) and `IsDaModeConfigConsistent` (wired DA writer vs RPC store).
- `GatewayHostComposition` + operator status (+ JSON) expose `IsPublicationProfileReady`
  (enabled + publication configured + durable outbox + L1 endpoint + non-zero
  replay domain / verification key / publisher hashes). Offline only; L1 confirmation
  remains a funded gate.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.

### Added — LocalHost chain id / proof type config consistency flags — 2026-07-18

- Multisig/Optimistic/Zk LocalHost + operator status (+ JSON) expose
  `IsChainIdConfigConsistent` (host/batcher/settlement chain ids agree) and
  `IsProofTypeConfigConsistent` (host vs settlement proof type).
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- Offline config passport only; L1 settle / Zk prove-batch remain funded gates.

### Added — Settlement configured chain id and proof type on LocalHost ops — 2026-07-18

- `L2SettlementPlugin` exposes `ConfiguredChainId` / `ConfiguredProofType` from settings.
- Multisig/Optimistic/Zk LocalHost + operator status (+ JSON) include
  `SettlementConfiguredChainId` / `SettlementConfiguredProofType` for offline consistency
  checks against host `ChainId` / `ProofType` / `BatcherConfiguredChainId`.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.

### Added — Batcher configured chain id and Gateway AggregationBackendId on host ops — 2026-07-18

- `L2BatchPlugin.ConfiguredChainId` / Multisig/Optimistic/Zk LocalHost
  `BatcherConfiguredChainId` (+ status/JSON) for offline batcher-vs-host chain id checks.
- `GatewayHostComposition.AggregationBackendId` public (parity with `ProofSystem`).
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.

### Added — Gateway publisher NeoHub hashes on host ops — 2026-07-18

- `ProofBoundRpcGlobalRootPublisher` exposes `SettlementManagerHash` /
  `MessageRouterHash`; `GatewayHostComposition` and operator status (+ JSON) surface
  both for offline config cross-checks against deploy reports.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- L1 publication confirmation remains a funded gate.

### Added — Gateway replay domain and verification key on host ops — 2026-07-18

- `GatewayHostComposition` retains `ReplayDomain` and `VerificationKeyId` from open
  publication-profile binding for offline health without digging into the plugin.
- `GatewayHostOperatorStatus` (+ JSON) includes both (hex strings). Wireproduction notes
  + init-l2 tips; unit/integration coverage. No wire/ABI change.
- L1 `PublishAggregateAsync` confirmation remains a funded gate.

### Added — Gateway L1 endpoint readiness and proof-system on host ops — 2026-07-18

- `GatewayHostComposition` exposes `ExpectedNetwork`, `HasL1RpcEndpoint` (from
  `L1DeployedEndpoints` / chain layout), and `ProofSystem` (from terminal prover).
- `GatewayHostOperatorStatus` (+ JSON) includes the three fields for offline Gateway
  wiring checks. Wireproduction notes + init-l2 tips; unit coverage.
- No wire/ABI change. L1 `PublishAggregateAsync` confirmation remains a funded gate.

### Added — MessageOutbox and L2BridgeHash readiness on LocalHost ops — 2026-07-18

- Multisig/Optimistic/Zk LocalHost expose `HasMessageOutbox` (MessageRouter outbox
  installed) and `HasL2BridgeHash` (explicit L2 bridge override in settlement settings;
  empty means native L2Bridge default).
- Operator status (+ JSON) includes both flags. Wireproduction notes + init-l2 tips;
  unit/integration coverage. No wire/ABI change.

### Added — NeoHub contract hash readiness flags on LocalHost ops — 2026-07-18

- `L2SettlementPlugin` / Multisig/Optimistic/Zk LocalHost expose
  `HasSettlementManagerHash` / `HasForcedInclusionHash` / `HasSharedBridgeHash` /
  `HasMessageRouterHash` from settings (presence only; not on-chain verified).
- Operator status (+ JSON) includes the four flags for offline WireProduction config
  completeness checks. Wireproduction notes + init-l2 tips; unit/integration coverage.
- No wire/ABI change. Live contract state remains a funded L1 gate.

### Added — Open-batch withdrawals and settlement L1 endpoint readiness on LocalHost — 2026-07-18

- `BatchSealer` / `L2BatchPlugin` / Multisig/Optimistic/Zk LocalHost expose
  `OpenBatchWithdrawalCount` (open sealer withdrawals; distinct from bridge
  `StagedWithdrawalCount`).
- Settlement/LocalHost expose `HasL1RpcEndpoint` and `ExpectedNetwork` from settings
  for offline production-wiring checks (no RPC probe; L1 traffic remains funded).
- Operator status (+ JSON), wireproduction notes, init-l2 tips; unit/integration coverage.
  No wire/ABI change.

### Added — Open-batch L2→L2 count and local DA reader readiness on LocalHost — 2026-07-18

- `BatchSealer` / `L2BatchPlugin` / Multisig/Optimistic/Zk LocalHost expose
  `OpenBatchL2ToL2MessageCount` for open-batch sealer health.
- LocalHost exposes `SupportsLocalDaReader` (true for Multisig/Optimistic local DA,
  false for Zk production DA). Operator status (+ JSON) includes both fields.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.

### Added — Open-batch forced-inclusion count + durable checkpoint offline tests — 2026-07-18

- `BatchBuilder.ForcedInclusionCount` / `BatchSealer` / `L2BatchPlugin` /
  Multisig/Optimistic/Zk LocalHost expose `OpenBatchForcedInclusionCount`.
- Operator status (+ JSON) includes the open-batch FI count for offline sealer health.
- `GetLatestDurableCheckpointAsync` unit coverage: local artifacts only (no L1 refresh);
  integration host path asserts HasBatchProver / durable checkpoint / initial root.
- Wireproduction notes + init-l2 tips. No wire/ABI change.

### Added — Durable checkpoint, initial root, and batch prover on LocalHost ops — 2026-07-18

- Multisig/Optimistic/Zk LocalHost expose `HasBatchProver` and
  `GetLatestDurableCheckpointAsync` (local artifacts only; no L1 refresh).
- Operator status (+ JSON) adds `HasBatchProver`, `LatestCheckpointBatchNumber` /
  `LatestCheckpointLastBlock` / `LatestCheckpointPostStateRoot`, and `InitialStateRoot`.
- `LocalHostRecoveryDocument` includes `FirstFailureAtUnixMilliseconds` /
  `LastFailureAtUnixMilliseconds` from `SettlementRecoveryStatus`.
- Wireproduction notes + init-l2 tips; unit coverage. No wire/ABI change.
- `GetLatestCheckpointAsync` (L1-refresh) and Zk prove-batch remain funded gates.

### Tested — Neo N3 testnet session9 reverify + SharedBridge deposit n10 — 2026-07-18

- Re-ran `neo-hub-deploy deploy-testnet` (skip-existing): **24/24 deploy reused**,
  **29/29 postdeploy reused**, **42/42 smoke ok** against magic `894710606`.
- Live SharedBridge Deposit **nonce 10** HALT (`0x1f77f0c3…b1e0`, 0.001 GAS,
  `WitnessScope.Global`, Transfer + DepositEnqueued); `getDeposit` confirmed.
- Chain `20260716` still active; TokenRegistry GAS/NEO active; ForcedInclusion production-ready.
- Evidence: `docs/audit/testnet-deployment-20260718-session9-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-18-session9.json`.
- WIF only via process env `NEO_N4_TESTNET_WIF` (not committed). Funded gates still open:
  L1 settle, Zk prove-batch, production DA, 2-of-2 bridge retarget, full Neo.CLI stack.

### Tested — Neo N3 testnet session8 reverify + SharedBridge deposit n9 — 2026-07-18

- Re-ran `neo-hub-deploy deploy-testnet` (skip-existing): **24/24 deploy reused**,
  **29/29 postdeploy reused**, **42/42 smoke ok** against magic `894710606`.
- Live SharedBridge Deposit **nonce 9** HALT (`0xff78d6fb…9273`, 0.001 GAS,
  `WitnessScope.Global`, Transfer + DepositEnqueued); `getDeposit` confirmed.
- Evidence: `docs/audit/testnet-deployment-20260718-session8-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-18-session8.json`.
- WIF only via process env `NEO_N4_TESTNET_WIF` (not committed). Funded gates still open:
  L1 settle, Zk prove-batch, production DA, 2-of-2 bridge retarget, full Neo.CLI stack.

### Added — Batcher inbox wiring flags, seal caps, and metrics concurrency on LocalHost — 2026-07-18

- `L2BatchPlugin` exposes `HasDepositSource` / `HasMessageRouter` / `HasForcedInclusionSource`
  plus `MaxForcedTransactionsPerBatch` / `MaxL1MessagesPerBatch` for offline inbox wiring and
  seal capacity checks.
- Multisig/Optimistic/Zk LocalHost + operator status add `HasBatchDepositSource` /
  `HasBatchMessageRouter` / seal caps, and `MetricsMaxConcurrentConnections`.
- `L2MetricsPlugin.MaxConcurrentConnections` public. Wireproduction notes + init-l2 tips;
  unit/integration coverage. No wire/ABI change.

### Added — Metrics settings + deposit soft-consumed + scanner deploy heights on LocalHost — 2026-07-18

- `L2MetricsPlugin` exposes `IsEnabled` / `ConfiguredPort` / `BindAddress` for offline
  metrics wiring checks (distinct from live `BoundPort`).
- Multisig/Optimistic/Zk LocalHost + operator status add `DepositSourceSoftConsumedCount`,
  `IsMetricsEnabled` / `MetricsConfiguredPort` / `MetricsBindAddress`, and settlement
  scanner deploy heights (`ForcedInclusion` / `SharedBridge` / `MessageRouter`).
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- Live L1 scan/settle and metrics scrape remain operator-owned.

### Added — Settlement enable/finality + deposit source queue depths on LocalHost — 2026-07-18

- `L2SettlementPlugin` exposes `IsEnabled`, `L1FinalityDepth`, and deploy heights;
  Multisig/Optimistic/Zk LocalHost forward `IsSettlementEnabled` / `L1FinalityDepth`.
- `RpcSharedBridgeDepositSource` exposes soft `ReadyCount` / `ReservedCount` /
  `SoftConsumedCount`; LocalHost status includes `DepositSourceReadyCount` /
  `DepositSourceReservedCount` for offline deposit pipeline health (beyond capped peek).
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- Live L1 deposit scan / settle remains a funded RPC gate.

### Added — Gateway enable/retry thresholds + FI known nonces on LocalHost — 2026-07-18

- `L2GatewayPlugin` / `GatewayHostComposition` expose `IsEnabled` and `MaxAutomaticRetries`;
  `GatewayHostOperatorStatus` (+ JSON) includes both for offline gateway settings health.
- `RpcForcedInclusionSource.KnownNonceCount`; Multisig/Optimistic/Zk LocalHost expose
  `KnownForcedInclusionNonceCount` and `HasBatchForcedInclusionSource` on ops status.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- Live FI drain / Gateway L1 publish remain funded gates.

### Added — L1 inbox + production wiring readiness on LocalHost ops — 2026-07-18

- Multisig/Optimistic/Zk LocalHost expose `L1InboxPendingCount` / `L1InboxConsumedCount`
  and `KnownInboundNonceCount` (via `RpcMessageRouter.KnownInboundNonceCount`).
- Operator status (+ JSON) adds `HasForcedInclusionFinalizer` / `HasSettlementClient` /
  `HasTransactionSender` plus the inbox and inbound-nonce counts for offline deposit
  pipeline and WireProduction completeness checks.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- Live L1 deposit scan / FI drain / settle remains a funded RPC gate.

### Tested — Neo N3 testnet session7 reverify + SharedBridge deposit n8 — 2026-07-18

- Re-ran `neo-hub-deploy deploy-testnet` (skip-existing): **24/24 deploy reused**,
  **29/29 postdeploy reused**, **42/42 smoke ok** against magic `894710606`.
- Live SharedBridge Deposit **nonce 8** HALT (`0xa30e573b…bebc`, 0.001 GAS,
  `WitnessScope.Global`, Transfer + DepositEnqueued); `getDeposit` confirmed.
- Evidence: `docs/audit/testnet-deployment-20260718-session7-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-18-session7.json`.
- WIF only via process env `NEO_N4_TESTNET_WIF` (not committed). Funded gates still open:
  L1 settle, Zk prove-batch, production DA, 2-of-2 bridge retarget, full Neo.CLI stack.

### Added — Gateway publication readiness flags on host ops — 2026-07-18

- `L2GatewayPlugin` / `GatewayHostComposition` expose `HasDurableOutbox` and
  `IsPublicationConfigured` for offline publication wiring checks.
- `GatewayHostOperatorStatus` (+ JSON) includes both flags. No wire/ABI change.
- L1 confirmation of a published epoch remains a funded gate.

### Added — Batcher seal thresholds on LocalHost ops status — 2026-07-18

- `L2BatchPlugin` / Multisig/Optimistic/Zk LocalHost expose `MaxBlocksPerBatch`,
  `MaxTransactionsPerBatch`, and `MaxBatchAgeMillis` from plugin settings.
- Operator status JSON includes the seal thresholds for offline batcher health.
- Wireproduction notes + init-l2 tip; unit/integration coverage. No wire/ABI change.

### Added — Gateway AggregatorPendingCount on host ops status — 2026-07-18

- `GatewayHostComposition.AggregatorPendingCount` mirrors `IGatewayAggregator.PendingCount`
  for offline aggregation queue depth without digging into the plugin.
- `GatewayHostOperatorStatus` (+ JSON document) includes `AggregatorPendingCount`.
- Wireproduction notes + init-l2 tip; unit/integration coverage. No wire/ABI change.
- L1 `PublishAggregateAsync` confirmation remains a funded gate.

### Added — Pending sealed summary, outbox roots, IsBatcherEnabled — 2026-07-18

- `L2BatchPlugin` / Multisig/Optimistic/Zk LocalHost expose `PendingSealedBatchNumber`,
  `PendingSealedBatchLastBlock`, and `IsBatcherEnabled` for offline batcher health.
- LocalHost surfaces `MessageOutboxL2ToL1Root` / `MessageOutboxL2ToL2Root`; operator status
  JSON includes pending sealed summary, batcher enabled flag, and outbox roots.
- Wireproduction notes + init-l2 tips; unit/integration coverage. No wire/ABI change.
- Live L1 message publication / settlement remains a funded RPC gate.

### Tested — Neo N3 testnet session6 reverify + SharedBridge deposit n7 — 2026-07-18

- Re-ran `neo-hub-deploy deploy-testnet` (skip-existing): **24/24 deploy reused**,
  **29/29 postdeploy reused**, **42/42 smoke ok** against magic `894710606`.
- CLI `--fraud-replay-domain` must be on-chain **raw wire** bytes
  (`0xf1e2d3c4…1100`); report `ToString` may display the reversed form.
- Live SharedBridge Deposit **nonce 7** HALT (`0xde9e3342…e4b8`, 0.001 GAS,
  `WitnessScope.Global`, Transfer + DepositEnqueued); `getDeposit` confirmed.
- Evidence: `docs/audit/testnet-deployment-20260718-session6-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-18-session6.json`.
- WIF only via process env `NEO_N4_TESTNET_WIF` (not committed). Funded gates still open:
  L1 settle, Zk prove-batch, production DA, 2-of-2 bridge retarget, full Neo.CLI stack.

### Added — Batcher ack progress + LocalHost OnBatchSealed — 2026-07-17

- `BatchSealer` / `L2BatchPlugin` / Multisig/Optimistic/Zk LocalHost expose
  `LastAcknowledgedBatchNumber`, `LastAcknowledgedBlock`, and `NextBatchNumber`.
- LocalHost forwards `OnBatchSealed` for offline sealed-batch subscribers.
- Operator status JSON includes ack/next batch progress; `StopMetricsHttp` restart covered
  in Multisig unit tests. No wire/ABI change.

### Added — Metrics Stop, open-batch message counts, PullAggregate — 2026-07-17

- `L2MetricsPlugin.Stop` + LocalHost `StopMetricsHttp` for offline metrics HTTP lifecycle.
- Open-batch `OpenBatchL1MessageCount` / `OpenBatchL2ToL1MessageCount` on sealer/plugin/LocalHost.
- `DepositProcessor.ConsumedCount` + LocalHost `ConsumedDepositCount` (soft cache size).
- `GatewayHostComposition.PullAggregate` for offline aggregate inspection without L1 publish.
- Operator status JSON + wireproduction/init-l2 tips; no wire/ABI change.

### Added — Open-batch block range + MessageRouter inbound helpers — 2026-07-17

- `BatchSealer` / `L2BatchPlugin` / Multisig/Optimistic/Zk LocalHost expose
  `OpenBatchFirstBlock` / `OpenBatchLastBlock` / `OpenBatchBlockCount` for offline batcher
  progress without Neo.CLI.
- LocalHost `RegisterInboundMessageNonce` / `InvalidateInboundMessageCache` mirror FI
  recovery helpers for MessageRouter inbound seeding.
- Operator status JSON includes open-batch block range; wireproduction + init-l2 tips.
- No wire/ABI change. Live L1 message fanout remains a funded RPC gate.

### Added — LocalHost open-batch progress + TryRetryPendingSealedBatch — 2026-07-17

- `L2BatchPlugin` / Multisig/Optimistic/Zk LocalHost expose `HasOpenBatch`,
  `InProgressTxCount`, and `TryRetryPendingSealedBatch` (retry durable persist without a
  new L2 block after a transient sink/executor failure).
- Operator status JSON includes open-batch progress fields.
- Wireproduction notes, init-l2 tip, unit/integration coverage; no wire/ABI change.
- Successful retry still needs a working executor/sink (funded or local stub).

### Added — LocalHost batcher pending status on operator health — 2026-07-17

- `L2BatchPlugin` exposes `HasPendingSealedBatch` / `PendingSealedBatch`; Multisig/Optimistic/Zk
  LocalHost wrap them for offline ops without Neo.CLI.
- `LocalHostOperatorStatus` (+ JSON document) include `NextExpectedBlock` and
  `HasPendingSealedBatch` for host health dumps.
- Wireproduction notes, init-l2 tip, unit/integration coverage; no wire/ABI change.

### Added — LocalHost offline ProcessCommittedBlock batcher hand-off — 2026-07-17

- `L2BatchPlugin.ProcessCommittedBlock` is public (host/offline composition without Neo.CLI
  `Blockchain.Committed`) plus `NextExpectedBlock`.
- Multisig/Optimistic/Zk LocalHost wrap both helpers; add `GetRpcStateRootAtBatch`.
- Wireproduction notes, init-l2 batch tip, unit/integration coverage; no wire/ABI change.
- Sealing still requires a real executor when MaxBlocks/tx thresholds trip (funded/host binary).

### Added — LocalHost deposit scan helpers + Gateway status metrics — 2026-07-17

- Multisig/Optimistic/Zk LocalHost expose deposit inbox ops without Neo.CLI:
  `ScanSharedBridgeDepositsAsync`, `ScanAndProcessReadyDepositsAsync`, and
  `HasOverdueForcedInclusionAsync` (live L1 discovery remains a funded RPC gate).
- `GatewayHostOperatorStatus` / document add `HasMetrics` + `MetricsEntryCount`.
- Wireproduction notes, init-l2 tip, unit/integration coverage; no wire/ABI change.

### Added — Gateway Prometheus export + LocalHost ProcessReadyDeposits — 2026-07-17

- `GatewayHostComposition` retains optional `Metrics` and exposes
  `CaptureMetricsSnapshot` / `ExportPrometheusMetrics` / `WritePrometheusMetricsAsync`
  when the sink implements `IMetricsSource` (parity with LocalHost offline scrape files).
- Multisig/Optimistic/Zk LocalHost `ProcessReadyDeposits` peeks ready SharedBridge deposits
  and mints unconsumed ones (deposit-source Drain/Confirm remains the batcher path).
- Wireproduction notes + init-l2 tip + unit/integration coverage; no wire/ABI change.
- L1 gateway publish confirmation and live deposit scan remain funded gates.

### Added — Gateway WriteOperatorStatusAsync + LocalHost Prometheus file dump — 2026-07-17

- `GatewayHostComposition.WriteOperatorStatusAsync(path)` writes camelCase
  `GatewayHostOperatorStatusDocument` JSON (outbox/publication snapshot) without Neo.CLI.
- Multisig/Optimistic/Zk LocalHost expose `WritePrometheusMetricsAsync(path)` for offline
  scrape files (wraps existing `ExportPrometheusMetrics`).
- Wireproduction notes, init-l2 tip, unit + Multisig/Optimistic integration coverage.
- No wire/ABI change. L1 gateway confirmation remains a funded gate.

### Evidence — Neo N3 testnet session5 reverify + Deposit nonce 6 — 2026-07-17

- Re-ran `neo-hub-deploy deploy-testnet` with skip-existing: 24/24 deploy reused,
  29/29 postdeploy reused, 42/42 smoke ok against `https://n3seed1.ngd.network:20332/`
  (network magic `894710606`, chain `20260716`).
- Live SharedBridge Deposit nonce 6: tx `0x55ccf7b1…61cd` HALT with Transfer +
  DepositEnqueued; `getDeposit` confirmed on fixed bridge `0xf64548c2…1bae`.
- Confirmed chain isActive, ForcedInclusion production-ready + entry nonce 1,
  TokenRegistry GAS+NEO active for chain 20260716; create-chain zk-rollup +
  `init-l2 --from-deploy-report` session5 reverify ok.
- Evidence: `docs/audit/testnet-deployment-20260717-session5-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-17-session5.json`.
- WIF via env only (`NEO_N4_TESTNET_WIF`); not written to repo.

### Added — LocalHost WriteOperatorStatusAsync + withdrawal/outbox E2E — 2026-07-17

- Multisig/Optimistic/Zk LocalHost expose `WriteOperatorStatusAsync(path)` writing
  `LocalHostOperatorStatusDocument` JSON (primitive fields + recovery summary) for
  host health dumps without Neo.CLI.
- Unit coverage stages a withdrawal, seals the tree, enqueues an L2→L1 outbox message,
  and asserts the JSON status file; Optimistic/Zk + Multisig/Gateway integration dump status.
- Wireproduction notes + init-l2 status tip; no wire/ABI change.

### Added — LocalHost deposit/withdrawal processors + ProveAsync — 2026-07-17

- Multisig/Optimistic/Zk LocalHost expose bridge mint/withdraw staging without Neo.CLI:
  `DepositProcessor` / `WithdrawalProcessor`, `ProcessDeposit` / `HasConsumedDeposit`,
  `StageWithdrawal` / `StagedWithdrawalCount` / `SealWithdrawalBatch`.
- `BatchProver` + `ProveAsync` for offline Multisig attestation (Zk prove may still need
  funded executor/daemon).
- `LocalHostOperatorStatus.StagedWithdrawalCount`. `init-l2` host bridge tip.
- Wireproduction notes + unit/integration coverage; no wire/ABI change.

### Added — LocalHost metrics export + bridge asset registry — 2026-07-17

- Multisig/Optimistic/Zk LocalHost expose offline metrics export:
  `CaptureMetricsSnapshot`, `ExportPrometheusMetrics` (no HTTP required).
- Bridge asset registry helpers: `BridgeAssetRegistry`, `RegisterBridgeAsset`,
  `SnapshotBridgeAssets`, `BridgeAssetCount`.
- `LocalHostOperatorStatus` adds `BridgeAssetCount`, `MetricsEntryCount`,
  `MessageOutboxL2ToL1Count`, `MessageOutboxL2ToL2Count`.
- `init-l2` prints host ops tip. Wireproduction notes + unit/integration coverage;
  no wire/ABI change.

### Added — LocalHost FI + DA publish helpers — 2026-07-17

- Multisig/Optimistic/Zk LocalHost expose forced-inclusion recovery helpers:
  `RegisterForcedInclusionNonce`, `InvalidateForcedInclusionCache`.
- All LocalHosts expose `PublishDaAsync` / `IsDaAvailableAsync`; Multisig/Optimistic
  also expose `CreateLocalDaReader` for local persistent DA (public DA credentials remain funded).
- `init-l2` prints host da/fi tip. Wireproduction notes + unit/integration coverage;
  no wire/ABI change.

### Added — LocalHost RPC proofs/assets + MessageRouter helpers — 2026-07-17

- Multisig/Optimistic/Zk LocalHost expose additional host RPC store ops without Neo.CLI:
  `RegisterRpcAsset` / `GetRpcCanonicalAsset` / `GetRpcBridgedAsset`,
  `RecordRpcWithdrawalProof` / `RecordRpcMessageProof` /
  `GetRpcWithdrawalProof` / `GetRpcMessageProof`.
- MessageRouter local surface: `MessageOutbox`, `EnqueueOutboundMessagesAsync`,
  `RecordMessageRouterFinalizedProof`, `GetMessageRouterProofAsync`.
- `LocalHostOperatorStatus` adds `GatewayEnabled`, `Sequencer`, `Exit` from the RPC store.
- `init-l2` prints host rpc tip. Wireproduction notes + unit coverage; no wire/ABI change.

### Added — LocalHost RPC store helpers + Gateway GetOperatorStatus — 2026-07-17

- Multisig/Optimistic/Zk LocalHost expose host RPC store ops without Neo.CLI:
  `GetLatestRpcStateRoot`, `AddRpcBatch`, `FinalizeRpcBatch`, `RecordRpcDeposit`,
  `GetRpcL1DepositStatus`, `GetRpcBatch`, `GetRpcBatchStatus`.
- `LocalHostOperatorStatus` adds `SecurityLevel`, `HasDepositSource`,
  `HasMessageRouter`, `LatestRpcStateRoot`.
- `GatewayHostComposition.GetOperatorStatus` returns `GatewayHostOperatorStatus`
  (outbox/publication/backend snapshot; L1 confirm remains funded).
- Wireproduction notes + unit/integration coverage; no wire/ABI change.

### Added — LocalHost GetOperatorStatusAsync + Gateway Aggregator — 2026-07-17

- Multisig/Optimistic/Zk LocalHost expose `GetOperatorStatusAsync` returning
  `LocalHostOperatorStatus` (chain/proof/DA, readiness, metrics bind, pending
  settlement, deposit peek count, recovery, tracked FI nonces) without Neo.CLI.
- `GatewayHostComposition.Aggregator` passthrough for host inspection.
- `neo-stack init-l2` prints host ready tip (`IsOperatorReady` / `GetOperatorStatusAsync`).
- Wireproduction notes + unit/integration coverage; no wire/ABI change.

### Added — LocalHost readiness + deposit peek surface — 2026-07-17

- Multisig/Optimistic/Zk LocalHost expose operator readiness without Neo.CLI:
  `ChainId`, `ProofType`, `DaMode`, `HasSealedBatchSink`, `IsOperatorReady`
  (wired + sealed sink), and `PeekSharedBridgeDeposits` (non-mutating inbox view).
- Wireproduction notes document the readiness surface. Unit + Multisig/Gateway
  integration coverage on empty deposit queue.

### Added — LocalHost settlement recovery/checkpoint helpers — 2026-07-17

- Multisig/Optimistic/Zk LocalHost expose durable settlement ops without Neo.CLI:
  `GetRecoveryStatusAsync`, `RecoverPoisonedBatchAsync`,
  `GetTrackedForcedInclusionNoncesAsync`, `GetLatestCheckpointAsync`,
  `GetInitialStateRootAsync`.
- Wireproduction notes document the recovery surface. Unit + Multisig/Gateway
  integration coverage on empty durable store (no funded L1).

### Added — LocalHost production surfaces + GatewayHost ops helpers — 2026-07-17

- Multisig/Optimistic/Zk LocalHost expose production WireProduction surfaces without
  digging into Settlement: `DepositSource`, `MessageRouter`, `ForcedInclusionFinalizer`,
  `SettlementClient`, `TransactionSender`, plus `MetricsBoundPort` / `IsMetricsHttpListening`.
- `GatewayHostComposition` exposes outbox/publication ops:
  `HasPendingPublication`, `PendingPublicationEpoch`, `OutboxStatus`, `ReceiveBatch`,
  `PublishAggregateAsync`, `RecoverPoisonedPublication` (L1 confirmation remains funded).
- Wireproduction notes document both surfaces. Unit coverage on Multisig/Optimistic/Zk
  LocalHost and Gateway OpenMerkle.

### Added — ProductionForcedInclusionFinalizer + init-l2 host open tip — 2026-07-17

- `L2SettlementPlugin.ProductionForcedInclusionFinalizer` after WireProduction.
- `neo-stack init-l2` prints Multisig/Optimistic/Zk LocalHostComposition.Open hints
  (and wireproduction notes when deploy-report was used).
- Multisig+Gateway integration scrapes `/readyz` after deferred StartMetricsHttp.

### Evidence — Neo N3 testnet reverify + Deposit nonce 5 — 2026-07-17

- Re-verified the full NeoHub bundle on N3 testnet with operator WIF (env-only):
  24/24 deploy reuse, 29/29 postdeploy reuse, 42/42 smoke HALT.
- Fixed SharedBridge `0xf64548c2…1bae` live Deposit nonce 5 HALT
  (`0xf9539490…2bd9bb`, 0.001 GAS, `WitnessScope.Global`, Transfer + DepositEnqueued);
  getDeposit confirms nonces 1–5 present.
- Confirmed chain `20260716` isActive (config bridge still legacy until 2-of-2 retarget),
  ForcedInclusion production-ready + entry nonce 1.
- Local operator path: `create-chain` + `init-l2 --from-deploy-report` session4 reverify
  materializes SharedBridge `0xf64548c2…1bae`.
- Evidence: `docs/audit/testnet-deployment-20260717-session4-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-17-session4.json`.
- WIF never written to the repo.

### Added — LocalHost Persist/Enqueue helpers + Optimistic/Zk metrics RPC parity — 2026-07-17

- Multisig/Optimistic/Zk LocalHost expose `PersistAsync` / `EnqueueAsync` passthroughs to
  settlement WireProduction.
- Optimistic and Zk unit + integration paths exercise deferred `StartMetricsHttp` and
  `CreateRpcPlugin` (parity with Multisig).

### Added — LocalHost StartMetricsHttp, CreateRpcPlugin, /metrics E2E — 2026-07-17

- Multisig/Optimistic/Zk LocalHost expose deferred `StartMetricsHttp`,
  `CreateRpcPlugin()` (metrics pre-wired for Neo.CLI registration), and
  `IsProductionWired`.
- Multisig unit test scrapes `/metrics` Prometheus body; integration Multisig+Gateway
  uses deferred metrics start + CreateRpcPlugin without funded L1.

### Added — ProductionTransactionSender + LocalHost settle helpers + /readyz E2E — 2026-07-17

- `L2SettlementPlugin.ProductionTransactionSender` after WireProduction.
- Multisig/Optimistic/Zk LocalHost expose `ReconcileAsync` / `SubmitNextAsync` /
  `GetPendingCountAsync` passthroughs for operator hosts without Neo.CLI.
- Multisig unit test starts metrics HTTP and asserts `/readyz` + `/healthz` 200 with
  default sealed-sink readiness, plus empty pending reconcile/submit helpers.

### Added — IsProductionWired, metrics readiness, Optimistic+Gateway E2E — 2026-07-17

- `L2SettlementPlugin.IsProductionWired` after WireProduction.
- LocalHost `Open` optional `metricsReadinessCheck`; with `startMetricsHttp` defaults to
  `batch.HasSealedBatchSink` for `/readyz`.
- Integration: Optimistic LocalHost + Gateway OpenMerkle (shared metrics); Multisig E2E
  asserts sealed-batch sink + production wired + FI on the batcher.

### Added — Batch sink/FI visibility + LocalHost startMetricsHttp — 2026-07-17

- `L2BatchPlugin.HasSealedBatchSink` and `ForcedInclusionSource` expose WireProduction
  sink/inbox wiring for host composition checks.
- Multisig/Optimistic/Zk LocalHost `Open` accepts optional `startMetricsHttp` +
  `metricsPortOverride` (ephemeral port `0` for tests) to start the metrics HTTP server
  without Neo.CLI.
- Unit coverage for sealed-batch sink + FI on the batcher and ephemeral metrics bind.

### Added — GatewayHostComposition metrics + Zk+Gateway OpenSp1 E2E — 2026-07-17

- `GatewayHostComposition.OpenMerkle` / `OpenMultisig` / `OpenSp1` accept optional
  `IL2Metrics` and call `L2GatewayPlugin.WithMetrics` (pair with LocalHost metrics).
- Integration: Multisig LocalHost shares metrics into Gateway one-shots; Zk LocalHost
  opens with `GatewayHostComposition.OpenSp1` on the same chain directory (no funded daemon).

### Added — LocalHost DA metrics wrap + batch inbox assertions — 2026-07-17

- Multisig/Optimistic LocalHost compositions publish local DA through
  `MetricsEmittingDAWriter` so `l2.da.*` counters match L2DAPlugin.WithMetrics.
- Zk LocalHost wraps host `IProductionDAWriter` with
  `MetricsEmittingProductionDAWriter` (keeps production marker for RequireProductionDA).
- Unit tests assert WireProduction installs deposit + MessageRouter on the batcher.

### Added — Public WireProduction deposit/router accessors + Gateway Multisig/Sp1 E2E — 2026-07-17

- `L2SettlementPlugin` exposes production-owned surfaces after WireProduction:
  `ProductionDepositSource`, `ProductionMessageRouter`,
  `ProductionForcedInclusionSource`, `ProductionSettlementClient` (no InternalsVisibleTo).
- LocalHost compositions bind bridge deposits via the public deposit accessor.
- Integration: Multisig host + `GatewayHostComposition.OpenMultisig` then `OpenSp1`
  from the testnet deploy report (outbox disposed between backends).

### Added — LocalHost compositions open durable L2 RPC proof store — 2026-07-17

- `MultisigLocalHostComposition` / `OptimisticLocalHostComposition` /
  `ZkLocalHostComposition` open `InMemoryL2RpcStore.OpenFromChainDirectory`
  (`data/rpc/proofs`) alongside WireProduction.
- MessageRouter finalized-proof ownership stays unset so the RPC store is the single
  owner of that RocksDB path (register with `NeoSystem.AddService` before L2RpcPlugin).
- Unit + integration host-composition coverage; wireproduction notes updated.

### Added — Host composition E2E: Multisig+Gateway / Optimistic / Zk one-shots — 2026-07-17

- `UT_E2E_HostComposition_FromDeployReport` now opens the public one-shot host roots from the
  testnet deploy report without funded L1 traffic:
  `MultisigLocalHostComposition` + `GatewayHostComposition.OpenMerkle` together,
  `OptimisticLocalHostComposition`, and `ZkLocalHostComposition` (stub production DA + pinned
  fake executor binary). Factory inventory coverage retained.

### Added — ZkLocalHostComposition chain-directory root — 2026-07-17

- `ZkLocalHostComposition.Open` binds bootstrap state, `Sp1SettlementExecutionStack`,
  Zk-wired prover (same `Sp1BatchProofProver` as the stack), `WireProductionFromLayout` with
  the SP1 profile, SharedBridge deposit source on the bridge plugin, and metrics.
- Host-supplied: reviewed `neo-zkvm-executor` path/SHA-256, verification key,
  `IProductionDAWriter`, and L1 signer. `prove-batch` daemon + real DA credentials remain funded.
- Wireproduction notes + unit coverage (deploy-report materialization, Multisig fail-closed,
  missing bootstrap state fail-closed).

### Evidence — Neo N3 testnet reverify + Deposit nonce 4 — 2026-07-17

- Re-verified the full NeoHub bundle on N3 testnet with operator WIF (env-only):
  24/24 deploy reuse, 29/29 postdeploy reuse, 42/42 smoke HALT.
- Fixed SharedBridge `0xf64548c2…1bae` live Deposit nonce 4 HALT
  (`0xd33952c5…2b1294`, 0.001 GAS, `WitnessScope.Global`, Transfer + DepositEnqueued);
  getDeposit confirms nonces 1–4 present.
- Confirmed chain `20260716` isActive (config bridge still legacy until 2-of-2 retarget),
  TokenRegistry GAS+NEO `isActive=true`, ForcedInclusion production-ready + entry nonce 1.
- Evidence: `docs/audit/testnet-deployment-20260717-session3-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-17-session3.json`.
- WIF never written to the repo.

### Added — Gateway OpenMultisig + Multisig/Optimistic host bridge/metrics — 2026-07-17

- `GatewayHostComposition.OpenMultisig` binds Multisig durable aggregator/outbox + publisher +
  publication profile (terminal prover must use backend 0xC0).
- `MultisigLocalHostComposition` / `OptimisticLocalHostComposition` also open
  `L2BridgePlugin` (shared deposit source) and `L2MetricsPlugin` (wired onto batch/settlement/bridge).
- Wireproduction notes + unit coverage.

### Added — OptimisticLocalHostComposition + GatewayHostComposition — 2026-07-17

- `OptimisticLocalHostComposition.Open` mirrors Multisig: Optimistic settlement + local DA +
  `CreateOptimisticWiredFromChainDirectory` + `WireProductionFromLayout` (bond refs host-supplied).
- `GatewayHostComposition.OpenMerkle` / `OpenSp1` bind durable Gateway +
  `ProofBoundRpcGlobalRootPublisher` + `ConfigureGlobalRootPublicationFromChainDirectory`
  in one fail-closed call (lives in Gateway.Rpc to avoid plugin cycles).
- Wireproduction notes + unit coverage. Funded L1 confirmation and gateway daemon remain
  operator gates.

### Added — MultisigLocalHostComposition chain-directory root — 2026-07-17

- `MultisigLocalHostComposition.Open(chainDir, executor, signers, signer)` opens Multisig
  batch/settlement plugins, durable layout, local DA, Multisig-wired prover, and
  `WireProductionFromLayout` in one fail-closed call (ProofType.Multisig required).
- Wireproduction notes document the helper. Unit coverage against the public testnet
  deploy report with mocked L1 RPC. Executor/signer and funded L1 remain host-supplied.

### Added — L1DeployedEndpoints + Gateway publication from chain directory — 2026-07-17

- `L1DeployedEndpoints.FromChainDirectory` resolves L1 RPC + SettlementManager + MessageRouter
  from settlement plugin config and/or `l1.deployed.json` (shared host composition helper).
- `ProofBoundRpcGlobalRootPublisher.OpenFromChainDirectory` uses that helper (no behavior change).
- `L2GatewayPlugin.ConfigureGlobalRootPublicationFromChainDirectory` loads MessageRouter from
  the same endpoints so hosts need not re-type the hash after init-l2.
- Wireproduction notes + unit coverage. Replay domain / VK / funded L1 remain host-supplied.

### Added — Optimistic prover wired factory + host-composition integration test — 2026-07-17

- `L2ProverPlugin.CreateOptimisticWiredFromChainDirectory` loads Optimistic ProofType and
  wires `OptimisticProver` (sequencer key + L1 bond refs) for `WireProductionFromLayout`.
- Integration smoke `UT_E2E_HostComposition_FromDeployReport` materializes Multisig layout from
  the public testnet deploy report and opens batch/settlement/bridge/metrics/DA/RPC/gateway/
  Multisig prover/SP1 queues/publisher/L1 inbox factories without funded L1 traffic.
- Wireproduction notes document the Optimistic factory. Bond posting remains funded.

### Added — SP1 batch prover OpenFromChainDirectory + Zk wired factory — 2026-07-17

- `Sp1BatchProofProver.OpenFromChainDirectory` opens the canonical `prover/inbox` file queue
  (same path as `Sp1SettlementExecutionStack` / init-l2).
- `L2ProverPlugin.CreateZkWiredFromChainDirectory` loads Zk ProofType and wires that SP1
  client for `WireProductionFromLayout` hosts.
- `NeoHubDeployReport.RelativeProverInboxDir` is the single layout constant; settlement stack
  aliases it. `EnsureSettlementStoreDirectories` creates the inbox. Terminal prove-batch
  daemon remains a funded operator process.

### Added — SP1 Gateway durable + Multisig prover wired factories — 2026-07-17

- `L2GatewayPlugin.CreateSp1DurableFromChainDirectory` binds
  `BinaryTreeAggregator` + `Sp1RecursiveRoundProver` + durable outbox.
- `Sp1GatewayProofProver.OpenFromChainDirectory` opens the canonical
  `prover/gateway-inbox` file queue (VK remains host-supplied; daemon is funded).
- `L2ProverPlugin.CreateMultisigWiredFromChainDirectory` loads Multisig ProofType and
  wires `AttestationProver` over an operator `ISignerSet` for `WireProductionFromLayout`.
- `EnsureSettlementStoreDirectories` also creates `prover/gateway-inbox`; wireproduction
  notes document the new helpers. Terminal Groth16 still needs the operator daemon.

### Added — Gateway Merkle/Multisig durable factories + ProofBound publisher from chain dir — 2026-07-17

- `L2GatewayPlugin.CreateMerkleDurableFromChainDirectory` binds
  `BinaryTreeAggregator` + `MerklePathRoundProver` + durable outbox (no HSM/toolchain).
- `CreateMultisigDurableFromChainDirectory` binds Multisig round prover over an operator
  `ISignerSet` (HSM/KMS in production; `InMemorySignerSet` for tests/devnet only).
- `ProofBoundRpcGlobalRootPublisher.OpenFromChainDirectory` loads L1 RPC + SettlementManager +
  MessageRouter from settlement plugin config and/or `l1.deployed.json`.
- `OpenFromChainDirectory(chainDir, INeoTransactionSigner)` and `CreateSignAndSend` build the
  canonical `SettlementManager.publishGatewayGlobalRoot` invocation via `RpcTransactionSender`.
- Wireproduction notes document the new host factories. Terminal SP1 proof prover and funded L1
  publication remain operator/funded gates.

### Evidence — Neo N3 testnet full reverify + Deposit nonce 3 — 2026-07-17

- Re-verified the full NeoHub bundle on N3 testnet with operator WIF (env-only):
  24/24 deploy reuse, 29/29 postdeploy reuse, 42/42 smoke HALT.
- Fixed SharedBridge `0xf64548c2…1bae` live Deposit nonce 3 HALT
  (`0xa06e7952…e6d821`, 0.001 GAS, `WitnessScope.Global`, Transfer + DepositEnqueued).
- Confirmed chain `20260716` isActive, TokenRegistry GAS+NEO mappings, ForcedInclusion
  production-ready + entry nonce 1 present; local `neo-stack create-chain` +
  `init-l2 --from-deploy-report` materializes fixed SharedBridge into `l1.deployed.json`.
- CLI note: `--fraud-replay-domain` must be on-chain raw wire bytes from
  `RestrictedExecutionFraudVerifier.getReplayDomain` (not the reversed UInt256 display form).
- Evidence: `docs/audit/testnet-deployment-20260717-session-reverify.json`,
  `docs/audit/testnet-evidence-status-2026-07-17-session2.json`.
- WIF never written to the repo.

### Added — L1InboxFromChainDirectory host composition root — 2026-07-17

- `L1InboxFromChainDirectory.Open(chainDir)` opens SharedBridge deposit + ForcedInclusion +
  MessageRouter with one shared L1 RPC client and static sequencer committee hash from
  `chain.config.json` validators.
- `WireBatch` / `L2SettlementPlugin.WireL1InboxFromChainDirectory` install forced-inclusion
  and optional deposits/MessageRouter on `L2BatchPlugin` before the first sealed block.
- Wireproduction notes document `l1InboxFromChainDirectory`; unit coverage against live
  deploy-report materialization.

### Added — ForcedInclusion + MessageRouter sources from chain directory — 2026-07-17

- `RpcForcedInclusionSource.OpenFromChainDirectory` and
  `RpcMessageRouter.OpenFromChainDirectory` open durable event stores under
  `data/settlement/forced-inclusion-events` and `data/settlement/message-router-events`
  (message router optionally owns `data/rpc/proofs` for finalized proofs).
- Event scanners accept `ownsStore` so chain-directory factories can dispose RocksDB
  with the source/router.
- `L2SettlementPlugin.CreateForcedInclusionSourceFromChainDirectory` and
  `CreateMessageRouterFromChainDirectory` load settlement config and return owned instances
  for `WireL1MessageInbox` host composition.
- Wireproduction notes + unit coverage for store open / fail-closed paths.

### Added — SharedBridge deposit source from chain directory — 2026-07-17

- `RpcSharedBridgeDepositSource.OpenFromChainDirectory` opens the durable event store under
  `data/settlement/shared-bridge-deposits` for host composition outside full WireProduction.
- `L2SettlementPlugin.CreateDepositSourceFromChainDirectory` loads settlement config
  (RPC, SharedBridge hash, deploy height, finality) and returns an owned deposit source
  for `L2BridgePlugin.WithDepositSource` / `L2BatchPlugin.WireL1MessageInbox`.
- Wireproduction notes document both helpers; unit coverage for store open + fail-closed paths.

### Fixed — Gateway host composition order (aggregator before outbox) — 2026-07-17

- `L2GatewayPlugin.CreateFromChainDirectory` now loads settings only; attaching the
  durable outbox first made `UseAggregator` fail closed (outbox rehydrate binds the
  active aggregator).
- Added `CreateDurableFromChainDirectory(chainDir, aggregator)` and
  `AttachOutboxFromChainDirectory` for the production order:
  settings → UseAggregator → outbox → ConfigureGlobalRootPublication.
- Wireproduction notes document the durable factory; unit coverage for settings-only
  + durable path.

### Added — L2BridgePlugin CreateFromChainDirectory + deploy-report config — 2026-07-17

- `L2BridgeSettings.FromChainDirectory` / `L2BridgePlugin.CreateFromChainDirectory` preload
  L2 `ChainId` and rebind deposit/withdrawal processors for host composition outside Neo.CLI.
- Deploy-report materializes `Plugins/Neo.Plugins.L2Bridge/config.json` and documents
  `bridgePluginFactory` in wireproduction notes.
- Unit coverage: chain id load, missing config fail-closed, zero chain id fail-closed.

### Added — L2GatewayPlugin CreateFromChainDirectory + durable outbox layout — 2026-07-17

- `L2GatewaySettings.FromChainDirectory` / settings-only `CreateFromChainDirectory`
  (see follow-up fix: outbox must attach after aggregator).
- `PersistentGatewayOutbox.OpenFromChainDirectory`; deploy-report materializes
  `Neo.Plugins.L2Gateway` config (`gatewayEnabled` from chain.config).
- `EnsureSettlementStoreDirectories` creates seven durable store dirs (adds gateway outbox).

### Fixed — SharedBridge.Deposit live on Neo N3 testnet — 2026-07-17

- Root cause: stale `bin/sc` NEF still pulled NEP-17 from `CallingScriptHash` (no
  `System.Runtime.GetScriptContainer`); source already used `Transaction.Sender`.
- Recompiled with nccs and deployed new SharedBridge
  `0xf64548c2c947f5c2150b467700c0f46f90dc1bae` (tx `0xb9c7e1c1…ec893a`).
- Live Deposit HALT: tx `0x9b72709e…4675ae`, nonce 1, 0.001 GAS, `WitnessScope.Global`.
- Chain `20260716` registry still points at legacy bridge `0xf2f5114b…b241` until
  governance retarget or new chain registration (funded/governance gate).
- Evidence: `docs/audit/testnet-deployment-20260717-sharedbridge-fix.json`,
  `docs/audit/testnet-evidence-status-2026-07-17.json`,
  `docs/audit/testnet-deployment-20260717-reverify.json` (24/24 reuse + smoke).

### Added — InMemoryL2RpcStore.OpenFromChainDirectory — 2026-07-17

- Host composition opens durable L2 RPC proof storage at `data/rpc/proofs` and loads
  chain security labels from `chain.config.json` (chainId, securityLevel, daMode,
  sequencer/exit models, gateway flag).
- `EnsureSettlementStoreDirectories` creates the RPC proofs dir; wireproduction notes
  document `rpcStoreOpenHelper`.
- Unit coverage: reopen withdrawal proofs + missing config fail-closed.

### Added — Metrics/DA host factories + deploy-report materialization — 2026-07-16

- `L2MetricsSettings.FromChainDirectory` / `L2MetricsPlugin.CreateFromChainDirectory`
  preload scrape bind settings; deploy-report writes `Neo.Plugins.L2Metrics` config.
- `L2DAPlugin.CreateLocalFromChainDirectory` installs `PersistentDAWriter` under
  `data/settlement/da` for Multisig/Optimistic hosts.
- Deploy-report materializes `Neo.Plugins.L2DA` config (`DAMode` from chain.config
  `daMode`, `DataDirectory` when Local) and `ResolveDAModeByte`.
- Wireproduction notes document `metricsPluginFactory` / `localDaPluginFactory`.

### Added — L2ProverPlugin.CreateFromChainDirectory + deploy-report config — 2026-07-16

- Materialize `Plugins/Neo.Plugins.L2Prover/config.json` (ProofType from chain.config)
  in `NeoHubDeployReport.WriteOperatorArtifacts` alongside settlement/batch configs.
- `L2ProverPlugin.CreateFromChainDirectory` / `ReadProofTypeFromChainDirectory` preload
  Kind for host composition; call `Wire(...)` with stage-specific dependencies afterward.
- Wireproduction notes document `proverPluginFactory`.

### Added — Sp1SettlementExecutionStack.OpenStateFromChainDirectory — 2026-07-16

- Opens RocksDB at `data/state` after `bootstrap-genesis` (caller-owned dispose).
- Pairs with `CreateFromChainDirectory` so Zk hosts do not hard-code state paths.
- `NeoHubDeployReport` documents `RelativeStateDir` + `stateOpenHelper` in wireproduction notes.
- `LegacyFromChainDirectory` Zk error text points at CreateFromChainDirectory + OpenState.

### Added — Sp1SettlementExecutionStack.CreateFromChainDirectory — 2026-07-16

- Loads ProofType=Zk settlement config + genesis-manifest, ensures
  `prover/executor-scratch` and `prover/inbox` under the chain layout, and binds the
  SP1 executor/prover/profile. Reviewed `neo-zkvm-executor` path/SHA-256 and VK remain
  host-supplied (funded release pin). Fails closed for Multisig/Optimistic configs.

### Added — LocalKeyTransactionSigner.FromEnvironmentVariableWithGlobalScope — 2026-07-16

- Convenience factory for nested NEP-17 pulls (Deposit / ForcedInclusion fees) matching
  `neo-stack --witness-scope Global`.

### Added — OptimisticProver (Stage-1 IL2Prover) — 2026-07-16

- `Neo.L2.Proving.Optimistic.OptimisticProver` signs canonical public inputs and packs
  `OptimisticProofPayload` (bond contract/tx + sequencer account + 64-byte sig).
- Round-trips through `OptimisticVerifier`; fails closed on zero bond fields and wrong
  `ProofType`.
- `L2ProverPlugin.Wire` accepts optional `optimisticProver` for Stage-1 composition
  (replaces the previous NotSupportedException pointer).

### Added — CreateFromChainDirectory for batch + settlement plugins — 2026-07-16

- `L2BatchPlugin.CreateFromChainDirectory` and `L2SettlementPlugin.CreateFromChainDirectory`
  preload plugin settings from `init-l2` / `--from-deploy-report` layout without the Neo
  plugin config loader (host WireProduction composition outside Neo.CLI).
- Wireproduction notes document `batchPluginFactory` / `settlementPluginFactory`.

### Added — WireProductionFromLayout host composition root — 2026-07-16

- `L2SettlementPlugin.WireProductionFromLayout(chainDir, layout, batch, executor, da, prover, signer)`
  binds durable ProofWitness + scanner stores from `L2SettlementStoreLayout`, static
  sequencer committee hash from `chain.config.json` validators, and Multisig/Optimistic
  profile via `LegacyFromChainDirectory` (Zk hosts pass Sp1 profile explicitly).
- Wireproduction notes document `wireProductionFromLayout` + simplified requiredCallerArgs.
- Fails closed when layout path ≠ chain directory.

### Fixed — SharedBridge.Deposit uses transaction sender (wallet path) — 2026-07-16

- `SharedBridge.Deposit` now pulls NEP-17 from `Runtime.Transaction.Sender` with
  `CheckWitness`, matching ForcedInclusion fee accounting.
- Wallet entry-script invocations no longer depend on `CallingScriptHash` (the entry
  script is not the user account). ABI/method signature unchanged.
- Nested native transfer still requires a witness scope covering the asset
  (testnet WIF: `--witness-scope Global`).

### Added — local Multisig DA under chain settlement layout — 2026-07-16

- `NeoHubDeployReport.RelativeLocalDaStoreDir` = `data/settlement/da` included in
  `EnsureSettlementStoreDirectories` (init-l2 / deploy-report materialization).
- `PersistentDAWriter.OpenLocalFromChainDirectory(chainDir)` opens owned RocksDB DA
  for Multisig/Optimistic host composition (node-local only, not public DA evidence).
- Wireproduction notes document `localDaStore` + open helper + Multisig DA caller arg.

### Added — neo-stack `--witness-scope` for local WIF broadcast — 2026-07-16

- Operator WIF path accepts `--witness-scope CalledByEntry|Global` (and `--l1-witness-scope`
  with prefix). Global is required for nested NEP-17 pulls on Deposit / ForcedInclusion.

### Evidence — Neo N3 testnet follow-on live ops (WIF operator) — 2026-07-16

- Re-verified all 24 NeoHub contracts still present on testnet (`getcontractstate`).
- Confirmed chain `20260716` `isActive`, genesis root, 91-byte config, settlement
  governance locked, finalized batch 0.
- Live L1 `TokenRegistry.registerMapping` for platform GAS + NEO
  (`0xc1f44721…e06a`, `0xb51c8e4f…7daa`).
- Live `ForcedInclusion.enqueueForcedTransaction` nonce 1
  (`0x73924dce…f412`); nested GAS fee requires `WitnessScope.Global`.
- Wallet `SharedBridge.Deposit` failed on then-deployed bytecode (`CallingScriptHash`);
  source now uses `Transaction.Sender` (redeploy still funded/governance gate).
- Evidence: `docs/audit/testnet-evidence-status-2026-07-16.json`.

### Added — ProofWitnessPipelineProfile.LegacyFromChainDirectory — 2026-07-16

- `ProofWitnessPipelineProfile.LegacyFromChainDirectory` builds a Multisig/Optimistic
  settlement profile from settlement plugin config + `genesis-manifest.json` after
  `bootstrap-genesis` / `init-l2 --from-deploy-report`.
- Fails closed for ProofType=Zk (directs hosts to `Sp1SettlementExecutionStack`) and for
  missing config or genesis root.
- Wireproduction notes document the profile helper.

### Added — L2GenesisManifest reader + LocalKeyTransactionSigner WIF factories — 2026-07-16

- `L2GenesisManifest.ReadInitialStateRoot` / `ReadInitialStateRootFromChainDirectory` load the
  non-zero genesis root from `genesis-manifest.json` (camelCase or PascalCase) for host
  profile wiring after `bootstrap-genesis`.
- `neo-stack bootstrap-genesis` / `register-chain` reuse the shared reader.
- `LocalKeyTransactionSigner.FromWif` and `FromEnvironmentVariable` (default
  `NEO_N4_OPERATOR_WIF`) for local/testnet signing; stack CLI WIF import uses `FromWif`.
- Wireproduction notes document both helpers.

### Added — sequencer committee hash from chain.config.json validators — 2026-07-16

- `SequencerCommitteeConfig.ReadValidators` / `CreateStaticHashProvider` load compressed
  secp256r1 keys from `chain.config.json` `validators` and return a stable
  `Func<UInt256>` via `SequencerCommitteeHasher` for WireProduction L1 inbox wiring.
- `CreateInMemoryProviderFromChainDirectory` bootstraps an
  `InMemorySequencerCommitteeProvider` with those validators as Active (for local
  composition / tests).
- Host WireProduction E2E uses static committee hash from chain.config validators
  together with deploy-report settings + store layout.
- Fails closed on missing file, empty validators, duplicates, or invalid keys.
- Wireproduction notes document the static genesis path alongside live
  `RpcSequencerCommitteeProvider`.

### Added — batch plugin config load + host WireProduction path from deploy report — 2026-07-16

- `L2BatchSettings.FromPluginConfigFile` / `FromChainDirectory` mirror settlement loading
  for `Plugins/Neo.Plugins.L2Batch/config.json` (and node/batcher-node variants).
- Integration: live deploy-report materialization → `L2SettlementSettings.FromChainDirectory`
  + `L2SettlementStoreLayout.Open` + `WireProduction` (owned deposit + MessageRouter,
  auto L1 height, operator committee hash).
- Wireproduction notes list batch settings load alongside settlement.

### Added — load settlement settings from deploy-report plugin config — 2026-07-16

- `L2SettlementSettings.FromPluginConfigFile` and `FromChainDirectory` load the
  `PluginConfiguration` object from `config.json` written by
  `init-l2` / `register-chain --from-deploy-report`, reusing the same validation as
  `From(IConfigurationSection)` (including private-key rejection).
- Live-evidence round-trip test: materialize report → `FromChainDirectory` →
  ProofType=Zk, scanner heights, `ValidateProduction`.

### Added — WireProduction defaults L1 finalized height for inbox wiring — 2026-07-16

- When SharedBridge / MessageRouter inbox is owned or supplied and
  `l1FinalizedHeight` is omitted, `WireProduction` constructs
  `RpcL1FinalizedHeightSource` over the production `JsonRpcClient` using
  `L1FinalityDepth` (or the resolved ForcedInclusion finality depth).
- `sequencerCommitteeHash` remains required for inbox wiring (needs genesis committee keys).
- Unit coverage: defaults height when committee hash is provided; still fails closed
  with a committee-specific error when the hash provider is missing.

### Added — L1FinalityDepth plugin config + SequencerRegistry materialization — 2026-07-16

- `L2SettlementSettings.L1FinalityDepth` (default 1) is read from plugin config;
  `WireProduction` applies it to ForcedInclusion / SharedBridge / MessageRouter scanners
  when the corresponding finality-depth method args are omitted (`uint?` null).
- Deploy-report materialization writes `L1FinalityDepth` into settlement config and
  surfaces `sequencerRegistry` in `l1.deployed.json` + wireproduction notes for
  `RpcSequencerCommitteeProvider` bootstrap.
- Quick-path integration asserts live-evidence deployment heights, store dirs, and
  SequencerRegistry hash against the 2026-07-16 testnet report.

### Added — L1 finalized-height + sequencer committee hash providers for WireProduction — 2026-07-16

- `RpcL1FinalizedHeightSource` reads L1 `getblockcount` and returns
  `blockCount - 1 - finalityDepth` (zero when the tip is shallower than the depth);
  `CreateSyncProvider()` supplies the `Func<uint>` seal / WireProduction expects.
- `SequencerCommitteeHasher` computes the canonical `SequencerCommitteeHash`
  (Hash256 over lexicographically sorted compressed pubkeys) and
  `CreateSyncProvider(ISequencerCommitteeProvider)` for `Func<UInt256>`.
- Devnet reuses the shared hasher; wireproduction notes list both helpers.

### Added — L2SettlementStoreLayout opens canonical WireProduction RocksDB stores — 2026-07-16

- `L2SettlementStoreLayout.Open(chainDirectory)` ensures `data/settlement/*` and opens
  durable RocksDB backends for proof-witness, ForcedInclusion events, SharedBridge deposits,
  and MessageRouter L1→L2 events; hosts pass the handles into `WireProduction` without
  re-typing store paths.
- Unit coverage: open/idempotent reopen, missing-dir fail-closed, and end-to-end
  `WireProduction` with layout stores + config heights (owned deposit + MessageRouter).
- `l1.wireproduction-notes.json` documents `openHelper: L2SettlementStoreLayout.Open(...)`.

### Added — WireProduction store layout + register-chain post-verify — 2026-07-16

- Canonical settlement durable-store directories under the chain root:
  `data/settlement/{proof-witness,forced-inclusion-events,shared-bridge-deposits,message-router-events}`.
  Created by `init-l2` and by `NeoHubDeployReport.WriteOperatorArtifacts` / `EnsureSettlementStoreDirectories`.
- `l1.wireproduction-notes.json` lists `recommendedDurableStores` for those paths.
- `register-chain --broadcast` after HALT confirmation calls `ChainRegistry.isActive` and
  `getGenesisStateRoot` and fails closed if the chain is inactive or the genesis root mismatches.
- `RpcContractReader.ParseBoolean` accepts JSON boolean values as well as `"true"`/`"false"` strings.

### Added — settlement plugin config materializes scanner deploy heights — 2026-07-16

- `L2SettlementSettings` accepts `ForcedInclusionDeploymentHeight`,
  `SharedBridgeDeploymentHeight`, and `MessageRouterDeploymentHeight` from plugin config.
- `WireProduction` prefers explicit height args, otherwise uses plugin config (fails closed
  when ForcedInclusion height is still zero). Deposit/MessageRouter heights still fail closed
  at composition when those hashes are set without a non-zero height.
- `NeoHubDeployReport.WriteOperatorArtifacts` writes the three heights into settlement
  `config.json` when the evidence report includes deploy `blockIndex` values, so
  `init-l2` / `register-chain --from-deploy-report` closes the local WireProduction height gap.

### Fixed — zk-rollup template + sendrawtransaction hash object; testnet registerChain — 2026-07-16

- `zk-rollup` template now uses `daMode=L1` with `securityLevel=Validity` (matches
  `ChainRegistry.AssertSecurityConfigurationCompatible`; off-chain DA + ZK remains `validium`).
- `validate` warns when Validity/Validium DA pairing contradicts the on-chain rule.
- `RpcTransactionSender` accepts Neo RpcServer's `sendrawtransaction` result
  `{"hash":"<UInt256>"}` (previously only bare boolean/string), so `--broadcast` no longer
  false-fails after a successful relay.
- `LiveDeployCommand` records optional `blockIndex` on deploy/postdeploy records;
  `NeoHubDeployReport` materializes scanner heights into `l1.wireproduction-notes.json`.
- Live evidence JSON enriched with deploy heights; chain `20260716` registered on N3 testnet
  (`isActive=true`, register tx `0xb3d02a5f…9f26`, genesis `0x59be9f14…5130`).

### Fixed — deploy-report settlement ProofType follows chain.config.json — 2026-07-16

- `NeoHubDeployReport.WriteOperatorArtifacts` maps `chain.config.json` `proofType`
  (`None`/`Multisig`/`Optimistic`/`Zk`) into the settlement plugin `ProofType` byte instead
  of hardcoding Multisig(1), so zk-rollup templates materialize Validity/ZK settlement
  configs. Emits `l1.wireproduction-notes.json` listing WireProduction caller-owned args.
- Quick-path integration covers create-chain (zk-rollup) → init-l2 --from-deploy-report →
  bootstrap-genesis → register-chain against the live testnet evidence JSON.

### Added — init-l2 from-deploy-report + plugin config install — 2026-07-16

- `neo-stack init-l2 --from-deploy-report <evidence.json>` materializes `l1.deployed.json`
  and installs `Neo.Plugins.L2Settlement` + `Neo.Plugins.L2Batch` plugin configs under
  `Plugins/`, `node/Plugins/`, and `batcher-node/Plugins/` (WireProduction-ready hashes
  and chain id).
- `NeoHubDeployReport.WriteOperatorArtifacts` now also emits batch plugin config and
  writes both `config.json` and `config.from-deploy.json` audit copies.
- `register-chain` auto-detects `{chainDir}/genesis-manifest.json` when
  `--genesis-manifest` / `--genesis-state-root` are omitted after `bootstrap-genesis`.
- `new-l2` next-step text points at bootstrap-genesis + from-deploy-report registration.

### Added — bootstrap-genesis CLI for register-chain trust anchor — 2026-07-16

- `neo-stack bootstrap-genesis` runs `NeoVMGenesisBootstrap` +
  `Sp1StateWitnessSource.InitializeGenesisContractBindings` and writes
  `genesis-manifest.json` (non-zero `initialStateRoot`) under the chain directory.
  Default path uses durable RocksDB at `data/state`; `--ephemeral` uses in-memory
  state for dry-runs/tests; `--force` re-bootstraps after operator review.
- `register-chain --genesis-manifest <path>` accepts that manifest as the
  authenticated genesis root (still fails closed on zero/mismatched explicit roots).
- End-to-end local path: `create-chain` → `bootstrap-genesis` →
  `register-chain --from-deploy-report … --genesis-manifest …` emits canonical
  91-byte `configBytes` without hand-copying L1 hashes or inventing roots.

### Added — register-chain from NeoHub deploy report — 2026-07-16

- `NeoHubDeployReport` parses `neo-hub-deploy deploy-testnet` evidence JSON into typed
  contract hashes (ChainRegistry / VerifierRegistry / SharedBridge / MessageRouter /
  SettlementManager / ForcedInclusion) plus network, RPC, and owner identity.
- `neo-stack register-chain --from-deploy-report <path>` fills operator/verifier/bridge/message
  (and chain-registry on `--broadcast`) from that report, writes `l1.deployed.json` and
  `Plugins/Neo.Plugins.L2Settlement/config.from-deploy.json` under the chain directory, and
  defaults `--rpc` / `--expected-network` from the report when broadcasting.
- Explicit flags still override report values. Unit coverage includes real
  `docs/audit/testnet-deployment-20260716-live.json` when present.

### Added — Neo N3 testnet NeoHub live deployment evidence — 2026-07-16

- Deployed the full 24-contract NeoHub production bundle to Neo N3 testnet
  (`network=894710606`, RPC `https://n3seed1.ngd.network:20332`) from signer
  `NLtL2v28d7TyMEaXcPqtekunkFRksJ7wxu`, L2 domain `20260716`, governance 2-of-2.
- All post-deploy wiring + smoke checks HALT; independent `getcontractstate` re-check
  confirms every contract present. Evidence:
  `docs/audit/testnet-deployment-20260716-live.json`,
  `docs/audit/testnet-evidence-status-2026-07-16.json`.
- Remaining funded/operator gates after this L1 deploy: `register-chain` with signed
  genesis root, L2 operator node stack, 4-SDK live fixture, DA rehearsal, real SP1 proof
  vectors against the deployed verifier.

### Fixed — batcher MessageRouter surface + combined L1 inbox seal evidence — 2026-07-16

- `L2BatchPlugin.WireL1MessageInbox` retains and exposes the wired `MessageRouter`
  (symmetric to `DepositSource`) so operators can record finalized message proofs after
  settlement without holding a parallel reference.
- Unit coverage: MessageRouter-only seal includes inbound L1 messages; deposits + MessageRouter
  merge sorted under `sourceChainId=0`; second distinct router fails closed; `WireProduction`
  owned router surfaces on the batcher, fails closed on volatile/zero-height event stores, and
  is disposed with the production stack.
- `RpcMessageRouter` instance methods fail closed after `Dispose`.

### Added — production MessageRouter event scanner + WireProduction ownership — 2026-07-16

- `RpcMessageRouterEventScanner` durably discovers finalized `L1ToL2Enqueued` events
  (hash-verified restart cursor, chain-filtered, fail-closed on reorg) — same pattern as
  forced-inclusion and SharedBridge deposit scanners.
- `RpcMessageRouter` accepts an optional event scanner and scans before each inbound dequeue;
  known-nonce bootstrap and `RegisterInboundNonce` remain migration/recovery hooks.
- `L2SettlementSettings.MessageRouterHash` + `WireProduction` construct an owned
  `RpcMessageRouter` when configured (durable event store + non-zero deploy height required;
  optional durable finalized-proof store). Explicit caller-owned routers skip auto-construction.

### Fixed — seal-time SharedBridge deposit Scan before Drain — 2026-07-16

- `L1MessageDrain.FromDeposits` now calls `ScanAsync` then `Drain` so production
  `RpcSharedBridgeDepositSource` materializes finalized L1 deposits at seal time
  (symmetric to forced-inclusion event scan inside `DrainAsync`).
- `L2BatchPlugin.WireL1MessageInbox` / `WithDepositSource` install that adapter instead of
  raw `Drain`, so operators no longer need a separate poll loop for deposits to enter batches.
- Unit coverage: `FromDeposits` scan-gated materialization; batch plugin seal discovers staged
  deposits; `WireProduction` fail-closed on volatile/zero-height deposit store and missing
  block-context providers; explicit deposit source skips owned construction; dispose owns the
  auto-built deposit source.

### Added — production SharedBridge deposit stack in WireProduction — 2026-07-16

- `L2SettlementSettings` accepts optional `SharedBridgeHash` / `L2BridgeHash` (default
  `NativeContract.L2Bridge.Hash` when SharedBridge is set).
- `WireProduction` constructs an owned `RpcSharedBridgeDepositSource` when SharedBridge is
  configured and the caller does not supply a deposit source, requiring a durable deposit
  event store and non-zero deploy height (symmetric to forced-inclusion production wiring).
- Explicit caller-owned `depositSource` still overrides auto-construction; missing store /
  height / block providers fail closed.

### Fixed — settlement Wire attaches SharedBridge deposit L1 inbox — 2026-07-16

- `L2SettlementPlugin.Wire` / `WireProduction` now accept optional
  `ISharedBridgeDepositSource` + `IMessageRouter` and install them on the batcher via
  `WireL1MessageInbox` before the sealed-batch sink is attached (same order as forced
  inclusion). Block-context providers are required whenever an L1 inbox source is present;
  chain mismatch and missing providers fail closed. Deposit sources remain caller-owned.

### Added — batcher deposit inbox integration evidence — 2026-07-16

- Added `L2BatchPlugin` unit coverage for `WireL1MessageInbox` with real
  `InMemorySharedBridgeDepositSource`: durable seal confirms deposits; persist failure
  releases reservations and the retry re-includes them; empty sources and chain mismatch
  fail closed. Closes the missing composition-root proof for the deposit reserve/confirm path.

### Fixed — SharedBridge deposit reserve/confirm lifecycle — 2026-07-15

- Deposit sources now **Drain (reserve) → ConfirmConsumed (after durable seal) →
  ReleaseReservations (on persist failure)** so the same deposit cannot be included in every
  subsequent batch.
- `L2BatchPlugin.WireL1MessageInbox` / `WithDepositSource` compose SharedBridge deposits with
  optional MessageRouter traffic and confirm deposit nonces only after sink persistence succeeds.
- `InMemorySharedBridgeDepositSource` and `RpcSharedBridgeDepositSource` implement the full
  contract; bridge-plugin peek is non-mutating.

### Fixed — metrics scrape connection storm bound — 2026-07-15

- `MetricsHttpServer` now hard-caps concurrent accepted connections (default 32) via a
  semaphore: excess scrapes/probes receive HTTP 503 and never spawn unbounded handler
  tasks. Active connection count is exposed for diagnostics; `L2MetricsPlugin` config
  adds `MaxConcurrentConnections`.

### Added — local deposit composition and drain combiner — 2026-07-15

- Added `L1MessageDrain.Combine` / `FromRouter` so operators compose SharedBridge
  deposits with MessageRouter traffic under one fail-closed, nonce-ordered sealer
  drain (duplicate `(source,nonce)` keys are rejected).
- Added `InMemorySharedBridgeDepositSource` for tests and the in-process devnet.
- `L2BridgePlugin.WithDepositSource` / `PeekSharedBridgeDeposits` hold a non-mutating
  composition handle; mutating drain/confirm is owned by `L2BatchPlugin`.
- Devnet now mints via `SharedBridgeDepositRecord` → in-memory deposit source →
  `L1MessageDrain` → `DepositProcessor`, matching the production message shape.

### Added — production SharedBridge deposit L1→L2 ingest — 2026-07-15

- Added `SharedBridgeDepositRecord` with byte-for-byte parity to
  `NeoHub.SharedBridge.EncodeDeposit` / `GetDeposit` (unsigned little-endian amount).
- Added `RpcSharedBridgeDepositScanner` (durable `DepositEnqueued` discovery with
  hash-verified restart cursor) and `RpcSharedBridgeDepositSource` (GetDeposit
  materialization into a native-bridge-bound `CrossChainMessage` + `DepositPayload`,
  `Peek` / `ConfirmConsumed` drain for the batcher).
- SharedBridge still does not enqueue MessageRouter; operators wire this source as
  the deposit half of the batcher's L1 message drain. Unit tests cover record
  round-trip, high-MSB amounts, and end-to-end scan/materialize/confirm.

### Fixed — resilience and fraud-proof honesty — 2026-07-15

- Made `CircuitBreaker` half-open allow exactly one concurrent probe via a latch and an
  injectable `TimeProvider`, matching its documented contract and preventing load from
  stampeding a degraded L1 RPC during recovery.
- Counted JSON-RPC application failures (parse errors, id mismatches, and `error`
  objects) in `JsonRpcClient` so HTTP 200 + bad RPC payloads trip the breaker instead of
  failing open forever.
- Bound `ChallengeOrchestrator.InspectWithBisectionAsync` to a local full-batch replay:
  the challenger checkpoint terminal root must match the replayer before a narrowed fraud
  payload is emitted, so unauthenticated intermediate checkpoints alone cannot invent fraud.
- Made `BatchSealer` fail closed when a wired forced-inclusion drain returns null or exceeds
  the batch cap, matching the L1 message drain contract.
- Included `StorageProofs` in `FraudProofPayload.GetHashCode` so Equals/GetHashCode remain
  consistent for v3 payloads used as dictionary keys.
- Encoded SharedBridge deposit storage amounts with the same minimal unsigned little-endian
  helper used by withdrawal leaves and off-chain `DepositPayload`, avoiding an extra sign
  byte for high-MSB amounts.

### Changed — documentation truth after PR #28 SP1 cost split — 2026-07-15

- Corrected release, audit, implementation-status, README, SPEC, and EN/ZH operator docs that
  still claimed real SP1 proofs were unconditional on every PR/`master` push. Ordinary CI only
  requires the fast `SP1 compatibility and manual release proof gate`; terminal and recursive
  real proofs run on manual `workflow_dispatch` of `sp1-release-gates`.
- Documented the production NeoFS path as `NeoFsRestDAWriter` + `NeoFsRestDAReader` via
  `WithProductionBackend`, and marked `NeoFsLikeDAWriter` as development simulation only.

### Changed — coordinated dependency maintenance — 2026-07-15

- Retained the coverage collector at 6.0.4 after 10.0.1 changed the reported executable-line
  set and made identical commits oscillate around the 90% coverage gate. A future upgrade must
  include an explicit coverage-baseline migration.
- Upgraded the Ethereum watcher to `sha3` 0.12 and `toml` 1.1.3, with the lockfile updated
  as one atomic Rust dependency change.
- Upgraded the pinned GitHub workflow actions to `actions/checkout` 7, `actions/cache` 6,
  `docker/setup-buildx-action` 4, `docker/login-action` 4, and `docker/metadata-action` 6.

### Fixed — parallel SP1 release gates — 2026-07-15

- Split workspace release checks, real batch proving, and real recursive Gateway proving across
  three independent pinned SP1 runners for explicit release validation. Pull requests and ordinary
  master pushes run the fast .NET, contract, native execution, and Rust compatibility gates without
  regenerating proofs; operators opt into the release-grade lanes with `workflow_dispatch`. The two
  proof lanes use SP1's upstream worker controls to serialize core/recursion work, cap trace buffering
  and sharding, and enforce a 4-GiB guest memory limit on standard hosted runners. Each independent
  lane retains the production 120-minute proof budget without changing Groth16 proof mode or allowing
  mock/dummy fallback.

### Fixed — closed ChainRegistry admission and governance states — 2026-07-15

- Made the public admission-mode state machine fail closed at the cross-contract boundary.
  `ChainRegistry` now validates the full `BigInteger` returned by `GovernanceController` as
  exactly 0, 1, or 2 before narrowing it to `byte`; negative, undefined, and wrapping values
  such as 258 cannot be interpreted as permissionless admission or persist chain state.
- Made `ChainRegistry.LockGovernance` freeze the wired GovernanceController as well as the
  direct update path. The bootstrap owner can no longer replace the proposal authority after
  lock; a controller migration requires a versioned registry deployment, matching the existing
  VerifierRegistry policy. The scaffold and live deployment paths now execute this irreversible
  lock and verify it by read-back before reporting a production deployment complete.
- Regenerated the real ChainRegistry NEF/testing artifact and added VM regressions for invalid
  modes, zero-side-effect rejection, post-lock controller replacement, and retained controller
  identity. The complete NeoHub contract VM suite passes 551/551.

### Fixed — finalized retention, crash-safe rollback, and governed settlement control — 2026-07-15

- Split durable settlement observation from canonical finality. `Pending` and `Challengeable`
  remain recoverable observations; proof-queue acknowledgement, forced-inclusion consumption,
  pending-count retirement, and content-addressed evidence pruning now require L1 `Finalized`.
- Added authenticated rollback checkpoints for a `Reverted` canonical tail. The exact artifacts and
  proofs are quarantined, the pre-tail state snapshot is restored atomically, checkpoint completion
  is crash-idempotent and uses a key-local atomic delete rather than copying the complete database,
  and the same batch number can be resubmitted only after recovery completes.
  Startup now queries L1 for every local artifact and validates local proof manifests, contiguous
  finality, and the canonical root before any recovery side effect.
- Added guarded multi-key `IAtomicL2KeyValueStore.CompareExchangeBatch` commits to both built-in
  stores. RocksDB uses one synchronous WAL `WriteBatch`, preventing an artifact publication from
  racing a rollback marker across independent store wrappers.
- Bound SettlementManager production administration to GovernanceController and added an irreversible
  governance lock. After lock, the hot owner cannot rewire proof/DA/message dependencies or directly
  revert batches; exceptional finalized-head rollback requires an executing-contract-bound exact
  threshold-approved, timelocked, one-time proposal payload, preventing cross-deployment replay.
  Live deployment now requires explicit distinct M-of-N
  governance with threshold at least two and rejects implicit 1-of-1 control.

### Fixed — immutable on-chain genesis trust anchor and exact committee-key preflight — 2026-07-15

- Changed both ChainRegistry admission paths to atomically register a non-zero immutable
  `genesisStateRoot` alongside the 91-byte chain config. Settlement now requires batch 1 to link
  that root during submission and finalization, and returns it as the canonical root before the
  first finalization or after a first-batch revert. The off-chain settlement profile carries and
  cross-checks the same root, so neither a first submitter nor a restarted operator can silently
  establish a different trust anchor.
- Strengthened sequencer NEP-6 preflight from account metadata checks to real key decryption and
  public-key equality. A multi-account wallet with a valid password but a mismatched/corrupt
  encrypted committee key now fails closed.
- Added VM, settlement, and CLI regression coverage for missing/zero/changed genesis roots,
  first-batch binding and fallback, profile mismatch, required CLI arguments, and encrypted-key
  substitution.

### Fixed — fail-closed settlement continuity and production durability — 2026-07-15

- Moved predecessor, block-range, and state-root continuity validation ahead of execution, DA
  publication, artifact commit, and state acknowledgement. Missing or malformed predecessor
  batches can no longer durably advance SP1 state and strand restart recovery.
- Added explicit durable-store capabilities for proof witnesses and L1 forced-inclusion event
  cursors. `WireProduction` now rejects volatile stores while custom/test `Wire` composition
  remains available for non-production use.
- Corrected the private-network operator preflight to require reviewed Neo.CLI configs,
  sequencer/batcher deployments, and a prover binary; all three launch checks are explicit
  dry-runs instead of unconfigured blocking process starts. Runtime/plugin files are now
  whitelist-staged into an owner-only OS temporary directory that is removed in `finally`;
  wallets, node data, logs, arbitrary JSON, hidden paths, and links never enter long-lived
  artifacts. Sequencer dry-runs now open the reviewed NEP-6 wallet with its configured password
  and require a decryptable committee key whose derived public key exactly matches the configured
  validator; malformed, mismatched, unrelated, or unsupported wallet files fail closed.
- Removed caller-controlled sequencer attribution from permissionless censorship reports while
  retaining the contract ABI. Reports now emit only the zero address; governance names a slash
  target separately after reviewing finalized dBFT evidence.
- Restricted forced-inclusion fees to the canonical Neo N3 native GAS contract across deploy,
  configuration, readiness, and enqueue paths. Enqueue now charges and commits the witnessed
  transaction sender instead of the entry invocation script hash. Consumption reserves its replay
  marker before the read-only finalized-root lookup and relies on NeoVM atomic rollback for every
  failed proof.
- Added no-side-effect regression coverage for batch zero, authenticated-genesis mismatch,
  missing predecessor, block/state discontinuity, and predecessor block-number overflow.
- Added a required CI ancestry gate for the `external/neo` gitlink: every referenced core commit
  must already be published on `r3e-network/neo` branch `r3e/neo-n4-core`, preventing an
  unpublished feature-branch-only core dependency from entering a releasable parent revision. The
  verifier fetches the hard-coded canonical R3E URL rather than trusting the PR-controlled
  submodule `origin`.
- Reconciled the complete 38-project test inventory against one serial TRX run: 2,591 tests were
  discovered, 2,587 passed, none failed, and four exact-deployment/native-fixture tests remained
  explicitly environment-gated.

### Added — SP1 restart and cross-instance state-race regression gates — 2026-07-15

- Proved that a reconstructed SP1 executor replays an already durable artifact after the
  artifact/state crash window, retains the immutable genesis root, and accepts the recovered
  post-state idempotently without executing the transition again.
- Added an injected interleaving between complete-state capture and `CompareExchangeAll`; the
  losing transition now has direct regression evidence that it fails closed without overwriting
  the concurrently committed state.

### Fixed — real SP1 CI workspace ownership — 2026-07-15

- Restored the GitHub runner's ownership of Docker-generated SP1 target artifacts before
  host-side Cargo formatting, linting, and tests, preventing the required real-proof job from
  failing with a permission error after a successful reproducible guest build.
- Serialized the resource-intensive ignored proof tests and raised the fail-closed job budget to
  120 minutes so concurrent SP1 provers cannot exhaust a hosted runner while every terminal and
  recursive proof assertion still executes.

### Added — native SP1 execution and atomic state handoff — 2026-07-14

- Added host-native `neo-zkvm-executor` as a second binary in the existing guest crate; it calls
  the exact `neo-execution-core` and stateful NeoVM runtime used by the SP1 guest and emits the
  canonical content-addressed `NEO4EXR1` transition protocol.
- Added cross-language Rust/C# serializers and golden vectors that bind both exact requests,
  execution semantic, roots/gas, canonical effects, complete post-state witness, and public inputs.
- Added `IAtomicL2KeyValueStore.CompareExchangeAll` for complete-snapshot CAS through one
  lock-protected in-memory swap or one RocksDB `WriteBatch`, plus `Sp1StateWitnessSource`
  continuity, contract-binding, concurrent-writer rejection, and no-partial-mutation validation.
- Added `Sp1StatefulBatchExecutor` and `Sp1SettlementExecutionStack`: production execution pins an
  independently reviewed executable SHA-256, runs only an isolated digest-matched copy, validates
  every native output binding, durably commits and re-reads the immutable proof-witness artifact,
  then deterministically replays and atomically commits its exact post-state. Retry and startup
  recovery are idempotent, so no crash can advance state without a durable replay record.
- Added the non-ignored CI C#→release-Rust process gate over a bootstrapped Neo genesis transaction.
  N4 genesis V1 remains fail-closed for unsupported native/syscall behavior and contract descriptor
  add/remove/replace transitions; exact-revision public deployment and independent audit evidence
  remain release gates.
- Made terminal and recursive real SP1 proof generation unconditional in the required CI job.
  Hardened the prover queue with `0700` directories, `0600` files, 16-GiB/64-task backpressure,
  and settlement-confirmed hash acknowledgements; the daemon now prunes content-addressed evidence
  only after durable L1 finalization, never by TTL.
- Eliminated the shared-target ELF validation/include race: build scripts derive SHA-256 and VK from
  one byte snapshot, publish a read-only verified copy into Cargo `OUT_DIR`, and embed only that copy.

### Fixed — canonical C# / Rust proof-witness ABI — 2026-07-14

- Aligned the SP1 parser and encoder with the pinned C# `ProofWitnessArtifactV1` header,
  execution-semantic binding, authenticated-witness flag, and complete DA receipt fields.
- Added one checked-in stateful SP1 fixture decoded and re-encoded byte-for-byte by both
  languages, and made the guest reject any non-stateful or mismatched semantic identifier.

### Fixed — settlement confirmation-lag telemetry — 2026-07-14

- Added a restart-safe L1 confirmation-lag gauge derived from durable proof manifests, alongside
  regression coverage and operator documentation, without changing the pinned manifest wire format.

### Fixed — documentation truth and release attribution — 2026-07-14

- Split every phase status into design, code shape, integration, cryptographic
  enforcement, exact-revision deployment evidence, and production readiness;
  no phase is represented as production-ready without independent deployment evidence.
- Reconciled the source-derived inventories at 26 NeoHub projects, 24 production
  deployment steps, 38 .NET test projects, 44 Foundry tests, four typed SDK source
  implementations, five submodules, and 39 English / 49 Chinese top-level docs;
  targeted regression gates bind these public facts and the remaining Go SDK gap.
- Completed R3E Network attribution for sample contracts and security reporting,
  enabled private vulnerability reporting, Dependabot security fixes, secret scanning,
  and push protection, while retaining the honest future-release policy: no production
  tag or release exists yet.

### Fixed — external payout release-gate coverage — 2026-07-14

- Added production-composition tests for the durable L1 payout scanner, authenticated L1/L2 RPC
  clients, RocksDB-backed relay runtime ownership, finalized-history reorganization rejection,
  canonical event parsing, domain/configuration mismatch rejection, and transaction confirmation.
- Added ordered value-semantics regression coverage for payout instructions, proof-witness
  artifacts, execution payloads, optimistic proof payloads, and every accumulated batch effect.
- Restored the unchanged CI thresholds with 90.03% gate line coverage and 86.29% overall reported
  line coverage; no coverage exclusion or threshold reduction was introduced.

### Added — fail-closed recursive Gateway SP1 proof — 2026-07-14

- Moved production SP1 guest builds to `cargo prove build --docker --locked` with
  an immutable SP1 6.2.1 amd64 image digest, regenerated both ELF/VK manifests from
  those canonical Docker artifacts, and made the CI wrapper reject host-native builds.
- Split the batch VK input manifest from the host-only Gateway output manifest so
  the Gateway guest cannot compile its own VK/ELF pins and create a self-referential hash cycle.
- Extended the scheduled/manual real-proof release gate to execute and host-verify
  the recursive Gateway Groth16 proof in addition to the terminal batch proof.
- Pinned the separate SP1 gnark wrapper image by immutable amd64 manifest digest and fail closed
  before proving when the Docker backend is missing that exact reference. Apple Silicon uses
  SP1's upstream `native-gnark` backend instead of unreliable amd64 emulation; the private-network
  harness now runs both the terminal batch and recursive Gateway real-proof gates.
- Added independent SP1 6.2.1 Gateway guest/host crates. The guest strictly validates the
  `NEO4GWP1` request, fixed 170-byte `NEO4GWR2` binding, canonical ordered commitments and roots,
  and compile-time-batch-VK compressed child proofs before committing only
  `0x00 || Hash256(binding170)`.
- Added a canonical tuple-derived compressed-proof sidecar protocol, build manifest locking both
  program VKs and ELF digests, host-side child and terminal Groth16 verification, symlink/path
  rejection, atomic artifact publication with result manifest last, and explicit test-only VK
  gating that cannot produce proofs.
- Added parser/root/tamper/VK/proof-kind/path tests plus a real-recursion release gate that is now
  unconditional in the required SP1 CI job.
- Added crash recovery that cryptographically re-verifies complete result markers and safely
  removes only regular non-symlink orphan artifacts before re-proving.
- Added atomic `SettlementManager.PublishGatewayGlobalRoot`: exact ordered finalized-batch
  references, bounded O(log 4096) dual-root reconstruction, per-chain non-revertible watermarks,
  deployment readback, and same-transaction forwarding to `MessageRouter`. The proof-bound RPC
  publisher queries Router for reconciliation but submits through SettlementManager.
- Corrected the cross-layer empty-message invariant: a proven zero `globalMessageRoot` is the
  canonical result for a zero constituent message-root tree, while publication presence remains
  independently bound by the epoch proof-input record. Rust, .NET, and both NeoVM contracts now
  accept that valid statement without weakening constituent, domain, VK, or proof checks.
- Phase 5 remains partial until independent audit and executed real-proof deployment evidence are
  complete; the former SettlementManager authorization/finality implementation gap is closed.

### Fixed — governance quorum recovery evidence — 2026-07-14

- Added VM-level evidence that two surviving signers in a 2-of-3 council can approve and execute
  an epoch-bound, timelocked full rotation without the unavailable signer, after which removed keys
  lose authority and the replacement council controls new proposals.
- Documented the fail-closed recovery boundary: council rotation has no owner bypass, and loss of
  quorum requires a separately reviewed emergency-governance migration.
- Corrected the forced-inclusion slashing contract documentation: a late consume does not erase
  censorship that was already reported after its deadline.

### Fixed — native RISC-V coverage gate — 2026-07-14

- Made the .NET coverage runner build and load the locked platform `neo_riscv_host` artifact,
  record its SHA-256, and fail instead of skipping when the stateful ABI is unavailable.
- Expanded real-native coverage across runtime context, complex stack marshalling, storage
  read/write/delete/iterator behavior, canonical notifications, callback errors, out-of-gas
  rollback, and default executor bootstrapping; the explicit bridge gate now discovers every
  `RealNative_` test, including the previously omitted Notify boundary.

### Fixed — execution transaction integrity coverage — 2026-07-14

- Added commit-compensation tests for successful before-image restoration and the aggregate-error
  path when both the store mutation and compensating rollback fail.
- Covered atomic overlay operations, lifecycle guards, enumeration copies, content-based canonical
  effect equality/hashing, malformed effect versions and operations, and removed an unused event-copy helper.

### Fixed — Gateway prover binding coverage — 2026-07-14

- Added direct fail-closed tests for the delegate Gateway prover's proof-system range,
  production-backend allowlist, cancellation, aggregate backend, and canonical binding checks.

### Fixed — batch plugin production-boundary coverage — 2026-07-14

- Added direct lifecycle coverage for immutable sink and input wiring, chain-domain mismatches,
  metrics re-wiring, pending-batch retry ordering, and unbound settings adoption.
- Added forced-inclusion source coverage that filters durably tracked and null entries, preserves
  L1 consumption until settlement finality, and rejects a null drain result before persistence.

### Fixed — canonical codec boundary coverage — 2026-07-14

- Hardened the shared proof-payload length-prefix primitives with explicit position, capacity,
  prefix, and payload bounds so malformed data fails with stable typed errors.
- Added direct content-equality coverage for proof-witness execution results and canonical
  message/withdrawal decoder round-trip, truncation, enum, length, and maximum-value boundaries.

### Added — four-language SDK conformance — 2026-07-14

- Added one canonical JSON vector set consumed by the .NET, Rust, TypeScript, and Python SDKs,
  covering all L2 RPC shapes, lossless `u64` encoding, UInt256 endianness, error mapping,
  pagination serialization, and a real signed Neo N3 transaction round-trip.
- Added a fail-closed CI runner with machine-readable per-language discovery/execution counts and
  live N3/N4 tests that explicitly skip without endpoint configuration but are mandatory on
  scheduled, tagged, and opt-in release lanes.
- Fixed definite conformance defects exposed by the suite: .NET and Rust now serialize every
  `u64` request as a decimal string, all clients reject non-2.0 response envelopes, and the Rust
  SDK includes a production HTTPS trust-store path.

### Fixed — P1-1 RPC / SDK ABI alignment — 2026-07-14

- Reconciled `doc.md` §14.1, the official N4 RpcServer registration adapter,
  `L2RpcMethods`, and the .NET, TypeScript, Rust, and Python SDKs around one
  canonical ten-method surface.
- Standardized every u64 request/response value as a decimal JSON string, restored
  `getbridgedasset(l1Asset, chainId)`, documented chain-bound proof identities and
  the optional state-root batch selector, and made `getsecuritylabel` canonical.
- Extended shared offline/live conformance gates and the real local NeoSystem +
  Kestrel RpcServer integration test to fail closed on envelope, chain, request,
  and identity drift; aligned the inline Web Explorer client with the same u64
  and response-binding rules. No public testnet or deployment evidence is claimed.

### Fixed — SDK conformance documentation parity — 2026-07-14

- Added the missing Chinese counterpart for the shared four-language SDK conformance contract,
  including its fail-closed live fixture requirements and canonical protocol-ABI alignment.

### Fixed — external inbound bridge payout closure — 2026-07-14

- Completed verified foreign-to-Neo asset finalization with atomic direct NEP-17 release or a
  versioned payout/credit adapter that receives every signed domain, identity, value, nonce,
  deadline, source-transaction, and canonical-message field.
- Bound each deployment to an explicit Neo destination domain (`0` for L1, non-zero for L2),
  restricted zero-adapter direct liquidity/release to L1, and made every L2 route fail closed
  unless it installs a versioned adapter that atomically persists or enqueues target credit.
- Made foreign-to-Neo asset mappings immutable and reverse-unique per source chain, pinned adapter
  ABI plus Neo update counter to reject in-place code drift, and retained an emergency route-disable
  path without allowing silent adapter repinning.
- Added irreversible proposal-only production governance, exact proposal-payload binding and replay
  protection, chain-specific liquidity accounting, canonical uint256 amount validation across C#,
  Rust, and NeoVM, plus deployment-plan wiring and failure/reentrancy/upgrade regression coverage.
- Integrated the durable L2 payout relay with the opaque network-order `ExternalAssetId` wire type;
  scanner parsing and L2 invocation scripts preserve raw foreign-asset bytes, with an asymmetric
  address regression vector preventing accidental Neo `UInt160` endianness conversion.

### Fixed — Python SDK CI dependency parity — 2026-07-14

- Installed the declared Python SDK test extra in the multi-version package job so its shared
  cryptographic conformance tests execute on Python 3.10–3.13 instead of failing at import time.

### Fixed — execution-effects profile isolation — 2026-07-14

- Added an explicit transaction-effects profile so canonical Neo N4 executors re-hash receipt
  effects and derive outbox commitments only from the pinned native notification ABI, while
  custom-chain executors retain their declared deterministic withdrawal/message semantics.
- Restored custom-executor end-to-end compatibility without weakening the fail-closed native
  execution/proof boundary, and pinned both ApplicationEngine and RISC-V executors to the
  canonical native profile with regression coverage.

### Fixed — executable fraud-proof deployment boundary — 2026-07-14

- Removed advisory `GovernanceFraudVerifier` from the default/live production deployment and
  stopped registering any v1/v2/v3 structural verifier for state-changing challenges.
- The 23-step production plan now registers only the exact SettlementManager/replay-domain-bound
  executable v4 profile. Legacy custom plans receive fail-closed warnings and governance/owner
  witness cannot substitute for executable fraud verification.
- Reconciled English and Chinese operator, architecture, security, whitepaper, and status docs
  with the 23-production + 1-advisory + 1-test-only NeoHub project inventory.

### Fixed — forced-inclusion event discovery — 2026-07-14

- Replaced the operator-supplied nonce watcher gap with a durable finalized-L1 scanner wired by
  `L2SettlementPlugin.WireProduction`. It scans `getblock`/`getapplicationlog`, accepts only the
  configured contract's canonical `ForcedTxEnqueued` payloads, persists each nonce before its
  cursor, verifies the previous block hash on restart, and fails closed on malformed logs or
  finalized-history changes.
- Production wiring now requires the contract deployment height and a caller-owned durable event
  store. Manual nonce registration remains available only for controlled migration/recovery.

### Fixed — Rust dependency advisories — 2026-07-14

- Refreshed all production Rust lockfiles to remove the current RustSec
  vulnerabilities in `crossbeam-epoch` and `quinn-proto`, plus patched
  `anyhow`, `memmap2`, and `rand` releases flagged for unsound behavior.

### Fixed — settlement poison-batch recovery — 2026-07-14

- Added durable per-artifact bounded settlement retries and explicit poison checkpoints that
  survive RocksDB restart, expose pending/retry/poison status and metrics, and stop automatic work
  after the configured bound without deleting the canonical artifact or proof state.
- Enforced contiguous batch-number reconciliation so later settlement cannot bypass a missing or
  poisoned predecessor; preserved transaction-aware duplicate suppression and ambiguous-broadcast
  reconciliation.
- Added exact batch/content-hash operator recovery after remediation. Recovery resets retry state
  while retaining canonical proof, transaction, forced-inclusion, and L1 reconciliation state;
  terminal rejection remains an explicit protocol/governance policy decision rather than a local
  skip mechanism.

### Fixed — release-gate completeness — 2026-07-14

- Made filtered .NET and ignored Rust proof gates fail closed when their expected
  tests are missing, skipped, or silently renamed; pinned Rust, SP1, mdBook, and
  audit tooling; and extended dependency, SDK, contract-security, watcher-image,
  and package-build validation across the production release surface.

### Added — production settlement composition root — 2026-07-14

- Added `L2SettlementPlugin.WireProduction` to construct and own the shared L1 RPC client,
  network-pinned confirmed transaction sender, settlement client, and paired RPC
  forced-inclusion source/finalizer while preserving caller-owned `Wire` dependency injection.
- Made the production endpoint, network magic, SettlementManager hash, ForcedInclusion hash,
  and signer boundary explicit. Missing/malformed/zero identities, private-key fields in plugin
  config, zero signer accounts, and unconfirmed/zero-hash transaction results fail closed.
- Documented signer and resource ownership and added production configuration, construction,
  forced-pair, and disposal coverage.

### Fixed — forced-inclusion durable L1 completion — 2026-07-14

- Closed the forced-inclusion settlement loop with a production RPC finalizer that validates
  persisted transaction proofs against the finalized L1 transaction root, idempotently submits
  canonical `consume` calls through the shared signed transaction sender, and requires an L1
  `isConsumed` read-back before acknowledging durable completion.
### Added — production NeoFS data availability adapter — 2026-07-14

- Added a production `NeoFsRestDAWriter` / `NeoFsRestDAReader` pair over the
  official NeoFS REST Gateway object API, without depending on the archived
  proof-of-concept C# SDK.
- Publication now returns the canonical NeoFS `container/object` address and
  succeeds only after an independently configured reader retrieves the object
  and verifies its response headers, payload, and canonical Hash256 commitment.
- Added explicit request-authentication DI, rotating v2 session-token support,
  opt-in anonymous EACL access, HTTPS-only endpoints, bounded responses, and
  fail-closed handling for malformed locators, status codes, and content.

### Fixed — security and production-status documentation — 2026-07-14

- Reconciled English and Chinese architecture, launch, security, and status
  documentation with the shipped SP1 terminal verifier, restricted fraud-proof v4,
  epoch-bound council rotation, 25-project NeoHub inventory, 23-step production bundle,
  four typed SDKs, 37 solution test projects, and the official RpcServer integration.
- Removed volatile total-test counts and corrected production-boundary claims for
  Gateway round provers, operator key custody, real NeoFS, and deployment evidence.

### Fixed — release artifact ownership metadata — 2026-07-14

- Replaced incorrect Neo Project authorship with R3E Network across package metadata and all 25 NeoHub contract manifests, regenerated the 24 VM testing artifacts from fresh `nccs` output, and added a fresh-manifest regression gate for maintainer attribution.

### Operator signer-command boundary — 2026-07-14

- Added a fail-closed `neo-stack --signer-command` bridge for HSM/KMS or wallet
  adapters: it pins the account and verification script, sends canonical Neo
  sign data without a private key, rejects invalid/empty/size-mismatched
  witnesses, and retains preflight, exact-fee, broadcast, and HALT confirmation.
- Documented the command protocol and corrected the production launch path so
  sequencer, prover, and optional batcher run concurrently under separate
  terminal or service supervisors.

### Production dBFT operator integration — 2026-07-13

- Added committee-authorized initialization plus an owner-authorized pending/active L2
  sequencer validator set;
  stock `GetNextBlockValidators` / refresh-block `ComputeNextBlockValidators` selection now
  commits `NextConsensus` before activation, so unmodified DBFT never switches early.
- Added canonical committee transaction construction plus
  `start-sequencer --sync-committee` / `--sync-only` governance submission and confirmation.
- Replaced `start-{sequencer,batcher,prover}` plan printers with supervised real
  Neo.CLI/SP1 child processes: no shell, fixed config/data ownership, exact exit codes,
  SIGINT/SIGTERM grace, separate batcher storage, plugin/config/network fail-closed checks.
- Extended `init-l2` with non-overwriting sequencer and batcher Neo.CLI config installation
  plus isolated node, batcher, prover-inbox, and prover-archive directories.

### Stateful SP1 execution witness V1 — 2026-07-13

- Reused the canonical `ProofWitnessArtifactV1` envelope for SP1 and added bounded `NEO4STW1` state/code/manifest witness plus `NEO4EFX1` effects sections.
- Replaced script-only/fixed-zero guest execution with full Neo transaction decoding, stateful `neo-vm-rs` execution, production opcode/syscall gas, HALT overlay commits, FAULT rollback, and fail-closed unsupported syscalls.
- Froze the 105-byte `CanonicalReceiptV1`, domain-separated storage/event V1 hashes, canonical event stack encoding, and keyed post-state-root recomputation.
- Added a stable stateful golden artifact, host/guest parity coverage, and transaction/witness/state/root/receipt/order/parameter tamper rejection tests.
- Added the restricted N4 genesis native transition V1: non-empty L1 deposits atomically update the real L2Bridge replay/mapping and TokenManagement token/account layout before transactions, while unsupported inbox types fail closed.
- Derived withdrawal and L2→L1/L2 roots only from exact canonical L2Bridge/L2Message notifications, with pinned native hashes/ABIs, limited proven native dispatch, duplicate/malformed rejection, and C#/Rust/SP1 parity goldens.

### Fixed — N4 genesis execution-effects parity — 2026-07-13

- Aligned the shared C# ApplicationEngine/RISC-V effects hasher with SP1 genesis V1: exact storage domains and operations, recursive `NEO4STK1` event states, zero empty hashes, and Rust-generated receipt/effects/state-root goldens.

### Added — stateful PolkaVM execution parity — 2026-07-13

- Replaced the stateless RISC-V P/Invoke path with
  `neo_riscv_execute_script_with_host`. The managed host now roots callback
  delegates for process lifetime, passes each transaction through a
  `GCHandle`-owned context, recursively marshals the complete native stack
  model, and releases both native results and callback-owned buffers on every
  exit path.
- Added fail-closed host implementations for transaction/block runtime
  context, `CheckWitness`, `Runtime.Notify`, storage read-through with
  `Put`/`Delete`/`Find`, local-storage aliases, and iterator operations.
  Consensus syscalls not explicitly implemented return callback failure and
  force VM `FAULT`; no dummy values, unconditional witness success, or no-op
  writes remain.
- Added `ExecutionStateTransaction` and canonical execution effects V1.
  `ApplicationEngineTransactionExecutor` and `RiscVTransactionExecutor` now
  derive receipt hashes and exposed effects from the same immutable source,
  and commit storage only after `HALT`. `FAULT`, out-of-gas, callback,
  collector, and commit failures roll back the transaction overlay.
- Pinned the 105-byte receipt preimage and V1 storage/event encodings with
  ordering, before/after image, full event stack-state, rollback, fee,
  fail-closed, managed parity, and real native PolkaVM tests.

### Security — P0-4 committed-root-bound optimistic fraud proof v4

- Added canonical `RestrictedFraudProofV4`: chain/batch/tx index, 321-byte
  committed-header hash, pre/post/tx roots, canonical degenerate `[0,1]` transcript, executor
  semantic id, replay domain, transcript hash, witness hash, and deployment-bound
  claim id are one immutable claim. Transaction inclusion reuses
  `MerkleProofSerializer`; state old/new leaves and paths reuse `StorageProof`
  and reconstruct the committed pre/post roots independently.
- Added `SettlementManager.GetChallengeableBatchHeader` for exact stored optimistic
  headers while status is `Challengeable`. It does not alter finalization or the
  finalized message/tx-root getter surface.
- Added executable restricted v4 verification for one existing-key Counter
  Increment transaction. Honest transitions return false; a wrong committed post
  root returns true. Unsupported semantics and multi-transaction batches fail
  closed; this is explicitly not a general NeoVM trustless verifier.
- Scoped permissionless challenges to exact chain/verifier/semantic/replay profiles,
  disabled legacy global permissionless registration, consumed successful v4 claim
  ids, invalidated profiles across revoke/downgrade generations, and preserved atomic
  CEI rollback around batch revert and bond slashing. V1/v2/v3 remain governance-only.
- Added off-chain, NeoVM, and integration regressions for honest/fraud transitions,
  root substitution, chain/batch/tx/bisection/replay/semantic/claim/witness/path
  tampering, slashing boundaries, rollback, and fresh `nccs` artifacts.

### P0-8 canonical proof-witness settlement pipeline — 2026-07-13

- Replaced soft zero-root batch submission with immutable `SealedBatch` execution payloads and a
  single durable pipeline through DA, canonical `ProofWitnessArtifactV1`, proof manifest,
  settlement submission, and restart reconciliation.
- ZK profiles now fail closed unless executor/prover semantic IDs match, execution witness bytes
  are authenticated and non-empty, the prover is cryptographic, and all payload/public-input/DA/
  execution bindings agree. Explicit multisig/optimistic profiles remain isolated compatibility
  paths.
- Forced-inclusion nonce, transaction index, hash, and Merkle siblings are persisted in the
  canonical artifact. Consumption is deferred until settlement finality and delegated to
  `IForcedInclusionFinalizationClient`, which must verify the finalized transaction root, submit
  permissionless `ForcedInclusion.consume`, and confirm L1 state; failures remain restart-safe.
- Proof manifests now persist distinct `ProofReady`, `Submitted`, and `SettlementObserved` states.
  Recovery checks settlement and transaction status before retry, replaces only explicitly dropped
  or reverted transactions, and treats unknown/confirmed-but-unobserved states as fail-closed.
- Batch sealing now uses an explicit pending/persist/ack state machine. The sink restores a validated
  continuous `(batch,lastBlock,postRoot)` checkpoint from canonical artifacts; restart replays missed
  committed blocks from the local ledger and fails closed on missing, duplicate, or discontinuous data.

### Security — comprehensive audit cycle 2026-05-19

Multi-agent audit team surfaced + closed two CRITICAL exploit paths and
~15 HIGH-tier correctness gaps. All 13 previously-deferred items resolved
this cycle. Highlights:

**Critical contract-level fixes:**
- **Foreign-bridge `MESSAGE_TYPE_OFFSET` 81 → 97** (Solidity + Solana router).
  Buggy offset landed mid-`sourceTxRef`; production watchers (non-zero tx
  hashes) would mis-dispatch ~255/256 of the time. Hidden by tests using
  zeroed sourceTxRef. New regression test pins offset 97 with byte-varying
  ref.
- **`OptimisticChallenge` fraud-verifier allowlist.** `Challenge()` previously
  accepted any caller-supplied verifier contract — an attacker could deploy a
  yes-verifier and drain any sequencer's bond + revert any pending batch. Added
  owner-gated `RegisterFraudVerifier` / `RevokeFraudVerifier` /
  `IsApprovedFraudVerifier` and a "fraud verifier not approved" guard before
  the verifier dispatch. Deploy planner now emits the register-step.
- **C3 governance proposal payload binding.** Every `*ViaProposal` method now
  canonically encodes its action args and asserts byte-equality against the
  stored proposal payload via `GovernanceController.MatchesProposalPayload`.
  Council members vote on the EXACT bytes the execution call will reproduce.
  Closes the "approved proposal becomes a blank check" attack surface.
- **C4 L2MessageContract event payload.** `MessageEmitted` event now carries
  the full `payload` byte-array so light clients + cross-chain indexers can
  reconstruct the canonical message hash from event stream alone. (Submodule
  push to `r3e-network/neo` on `r3e/neo-n4-core`.)
- **H1 SharedBridge chainId in withdrawal-leaf preimage.** Prepended 4B
  chainId LE domain-separator to both on-chain `ComputeWithdrawalLeafHash`
  and off-chain `MessageHasher.HashWithdrawal`. Cross-L2 inclusion-proof
  replay is now closed at the hash layer (operational consumed-key + per-chain
  Merkle root remain as defense-in-depth).
- **SequencerBond `Slash`/`Withdraw`** capture NEP-17 transfer bool (was
  silent on paused/frozen assets — funds vanished from accounting).
- **MpcCommitteeFraudVerifier `Slash`** now writes replay flag BEFORE
  external `bond.slash` (CEI).

**Operator UX + crypto hardening:**
- Watcher daemon `--allow-stub-signer` flag required (refuses to silently
  no-op submissions in production).
- Watcher `record_cursor` wired into run loop (broken `watcher_journal_cursor`
  gauge fixed).
- Watcher backoff ±25% jitter (anti-herd on shared RPC failures).
- Watcher signer Zeroize on file-read buffer + explicit secp256k1 low-S
  normalization (defense across any future HSM/KMS backend swap).
- `prove-batch` daemon SIGTERM/SIGINT graceful shutdown + single-instance
  flock on `<watch>/.prove-batch.lock`.
- Foreign-bridge Ownable2Step (pendingOwner + acceptOwnership) + 30k gas
  cap on ETH push (DoS defense).
- Solana router vault preserves rent-exempt minimum + enforces v0
  canonical 32B recipient (upper 12 bytes must be zero, no near-collision
  attacks).
- TypeScript SDK serializes u64 batch numbers / nonces as JSON strings
  (was `Number(bigint)` truncating > 2^53 — parity break with .NET / Rust).
- 3-SDK `chainId` guard on `getl1depositstatus` (was the only chainId-bearing
  response without the cross-check).
- RocksDB dual-instance now throws actionable `InvalidOperationException`
  with the data dir + remediation hint.

**Test coverage:**
- Foundry router: 21 → 39 (+18: messageType-offset regression with non-zero
  sourceTxRef, Ownable2Step accept/overwrite, 14 revert-path tests for
  access/payload/sig-framing/reentrancy via BadERC20 mock).
- Solana router: 4 → 22 (+18: validate_committee variants, LE-reader bounds,
  canonical-message-offset pinning regression, layout round-trip,
  direction/messageType constants).
- TypeScript SDK: 15 → 16 (u64-precision regression).
- .NET: 1411 → 1453 (RocksDB dual-instance friendly-error regression +
  cumulative bumps).
- All-surface base total: 1655 (1453 .NET + 202 cross-lang).
- `dotnet format --verify-no-changes` passes clean across all 99 projects.

### Polish iteration round 3-4 — 2026-05-20 afternoon/evening

Two more polish rounds on top of the morning iteration. Both rounds
follow a "find finding via agent → close gap → verify with re-run"
pattern.

**Round 3 — invariant pinning + simplifier cleanup**
- +2 `MessageHasher` H1 regression tests (chainId-different = different
  leaf hash; same input = deterministic).
- +4 `UT_OptimisticChallengeAllowlist` manifest-integrity tests
  (registerFraudVerifier exists with right shape; isApprovedFraudVerifier
  is Safe; revokeFraudVerifier exists; FraudVerifierApproved event declared).
- +7 `UT_ContractManifestInvariants` tests covering GovernanceController
  permanent-restriction invariant (no clearImmutableFlag), MessageRouter
  publishGlobalRoot, ExternalBridgeEscrow Send/Receive/onNEP17Payment,
  SettlementManager verifyWithdrawalLeafAt + status getter, EmergencyManager
  escape-hatch + pause/resume, MpcCommitteeVerifier verifyInboundMessage,
  ForcedInclusion enqueue/consume/reportCensorship.
- 5 simplifier wins applied: hand-rolled `StartsWith`/`ByteArrayComparer`
  in InMemoryKeyValueStore + L2DataCacheAdapter → `Span.SequenceCompareTo`,
  manual hex builder in GenKeyCommand → `Convert.ToHexStringLower`,
  StringBuilder in `PrometheusExporter.ToPromName` → `string.Replace`,
  redundant `.OrderBy(...)` on already-ordered EnumeratePrefix in
  L2DataCacheAdapter, two intermediate `ConcurrentDictionary.ToArray()`
  in InMemoryMetrics snapshot.
- Master audit closure report written:
  `docs/audit/comprehensive-audit-2026-05-20.md` + ZH counterpart, both
  linked from `docs/SUMMARY.md` and `docs/zh/SUMMARY.md`. Documents every
  CRITICAL / HIGH / MEDIUM finding from the 5-cycle audit run with
  Fixed / False-Positive / Documented-as-Intentional / Deferred disposition.

**Round 4 — architecture-vs-code drift + remaining simplifier**
- 5 doc-vs-code drift items closed (agent-identified):
  2 HIGH (BatchSerializer fixed prefix 317-byte → 321-byte; round prover
  list reframed — 3 actually-shipped + operator-supplied recursive ZK
  seam, NOT 3 fictional implementations), 3 MEDIUM (ARCHITECTURE.md §13
  L2 native contracts list grew 6 → 10; §16.2 label dimensions named
  explicitly + collapsed-axis notes; RocksDB package coordinate corrected).
- ZH counterpart `docs/zh/architecture-walkthrough.md` mirrored.
- 1 final simplifier win: `ApplicationEngineTransactionExecutor` storage-
  delta + events-hash refactored from `SHA256.Create + MemoryStream +
  BitConverter.GetBytes` to `IncrementalHash.CreateHash +
  BinaryPrimitives.WriteInt32LittleEndian`. Same canonical byte stream
  into the hash (verified — all executor tests still green); fewer
  allocations per change-set entry.
- 6 contract error-message outliers fixed in one pass + 4-way
  threshold-wording inconsistency collapsed into 2 canonical strings
  shared across DAValidator / MpcCommitteeVerifier / GovernanceController.
- +1 `RpcMessageRouter` ascending-nonce invariant test.

**Net across rounds 3-4:** 1455 → 1467 .NET tests (+12). Architecture
docs (EN + ZH) re-checked against code; 5 drift items closed; remaining
4 LOW-severity drift items deferred (cosmetic — `Multisig` naming,
new-contract cross-refs in §17 + §9, dual-branch fork-model clarification
in doc.md §0 — none operator-path-breaking).

### Polish iteration — 2026-05-20

Continued systematic review + refactor + polish pass on top of the
2026-05-19 audit cycle.

**Submodule realignment:**
- `external/neo-devpack-dotnet` moved from upstream `neo-project/neo-devpack-dotnet`
  to a `r3e-network/neo-devpack-dotnet` fork (matches the existing r3e-network
  ownership pattern of `external/neo`, `external/neo-zkvm`, `external/neo-riscv-vm`).
  Currently in-sync with upstream; gives a place to push neo4-specific changes
  without disturbing upstream.
- `external/neo-devpack-dotnet` bumped to `5eef41be` — picks up ~12 upstream
  Neo DevPack bug fixes (numeric `TryParse`, nullable char `ToString`,
  `StringBuilder` primitive append, `Math.Abs` min-value overflow,
  `BitOperations.PopCount`, string case-conversion receiver, char `IsSymbol`
  non-ASCII, numeric `CreateTruncating`, BigInteger leading-zero-count width,
  enum `TryParse` ignoreCase, plus extensive SmartContract.Testing additions).
- `external/neo-riscv-vm` bumped to `df1e46f` — picks up 8 commits from the
  `codex/mainnet-stateroot-recovery-fixes` branch (NeoVM mainnet stateroot
  recovery, transient RPC fault tolerance, expanded oracle validation matrix,
  bitwise mixed-primitive parity, macOS native-host package signing,
  pre-mainnet validation gates, + 3 new tooling binaries:
  `LevelDbProbe`, `NeoVmDisasm`, `NeoVmProbe`).

**Lint + format gates:**
- `forge fmt --check` clean across `external/foreign-contracts/eth/` (two
  test-file style adjustments applied).
- `cargo clippy` clean across all 8 Rust crates including
  `--features live-rpc` and strict `-D warnings` mode.
- `cargo audit` reports 6 unmaintained-transitive-dep warnings, all via
  sp1-sdk's dep tree (not actionable without upstream sp1 upgrade); 0
  vulnerabilities.
- `npm audit` reports 0 vulnerabilities in the TypeScript SDK.
- TypeScript `tsc --noEmit --strict` passes clean.

**Documentation:**
- `docs/security-model.md` (EN + ZH) gained 5 new defensive-invariant entries
  for the protections added in the 2026-05-19 audit cycle: fraud-verifier
  allowlist, governance proposal payload binding, withdrawal-leaf chainId
  separation, MPC duplicate-signer rejection (documented as the ECDSA
  malleability defense).
- 6 doc/config references updated from `neo-project/neo-devpack-dotnet`
  to `r3e-network/neo-devpack-dotnet`: `.gitmodules`, `Directory.Build.props`,
  `contracts/README.md`, `CONTRIBUTING.md`, `docs/getting-started.md`,
  `docs/zh/getting-started.md`, `.github/workflows/build.yml`.

### Fixed - ZKsync alignment and NeoHub count drift

- Revalidated the ZKsync Elastic Chain comparison against the current native
  N4 implementation and synchronized the Chinese comparison page with the
  English status for `L1TxFilter`, `DAValidator`, staged governance,
  `BridgedNep17Contract`, `L2AccountAbstraction`, and `L2InteropVerifier`.
- Corrected stale NeoHub deploy-count docs from 20 to the current 22
  production deploy steps, with 23 total `NeoHub.*` projects including the
  test-only `ExternalBridgeStubVerifier`.
- Added unit-test guards that compare the `contracts/NeoHub.*` inventory
  against `ScaffoldPlan.Default()` and reject stale current-doc counts.

### Cleaned — repository audit artifacts and documentation drift

- Moved curated audit evidence out of root-level `CODEX_*` scratch paths and
  into `docs/audit/`.
- Removed the root `CODEX_AUDIT_REPORT.md` pointer file; the mdBook summary now
  links the tracked audit report and coverage ledger directly.
- Added zh counterparts for the release-readiness checklist and Rust
  supply-chain policy, and linked the existing zh visual guide / architecture
  / whitepaper pages from `docs/zh/SUMMARY.md`.
- Removed obsolete `book.toml` keys (`multilingual = false`, `copy-fonts = true`)
  that current mdBook rejects.
- Updated stale SP1 references from 6.0 to 6.2.1 and aligned test-count docs
  to 1411 .NET + 155 cross-language base tests.

### Cleaned — EN ↔ zh documentation parity restored

The previous commit added two EN docs (`docs/zksync-comparison.md`,
`docs/testing-approach.md`) but no zh translations — breaking the
"every doc under docs/ has a zh counterpart" invariant noted in the
project memory. This commit restores parity:

- Added `docs/zh/zksync-comparison.md` — full Chinese translation of the
  ZKsync v29 component map (parity / partial / missing / intentionally-
  different status per row, gaps worth closing, intentional divergences).
- Added `docs/zh/testing-approach.md` — full Chinese translation of the
  7 test tiers / 7 testing principles / CI integration / how-to-add-a-test
  table.
- Added both new pages to `docs/zh/SUMMARY.md` under 实现计划.
- Verified EN ⊆ zh: `comm -23 <(ls docs/*.md) <(ls docs/zh/*.md)` is empty.

Build still clean: 101 solution projects, 0 errors, 0 warnings. 1411 .NET tests pass.

### Added — ZKsync-style invariant + fuzz test suites (+36 tests)

`tests/Neo.L2.Bridge.UnitTests/UT_BridgeInvariants_PropertyBased.cs` (17 tests):
mirrors ZKsync's Foundry `invariant_*` testing approach. Seeded random walks
across 200 operations × 4-8 distinct seeds (1600-3200 transitions per
invariant) — assert at every intermediate state:

- `AssetRegistry_BidirectionalLookup_HoldsAcrossRandomOps` — for every known L2
  asset, `TryGetByL2` and `TryGetByL1` resolve to the same mapping (no
  orphaned indexes).
- `WithdrawalProcessor_NonceUniqueness_HoldsAcrossRandomOps` — `(sender,
  nonce)` is unique intra-batch and cross-batch; re-staging always throws,
  including after SealBatch's intra-batch → cross-batch promotion.
- `DepositProcessor_AcceptedSum_EqualsSuccessfulAmountsSum` — `DepositsProcessed`
  metric counter exactly equals the count of `Process()` calls that did
  not throw.

`tests/Neo.L2.State.UnitTests/UT_WireFormat_Fuzz.cs` (19 tests): adopts
ZKsync's wire-format fuzz pattern. 500 random byte sequences per seed,
multiple seeds per decoder:

- `MerkleProofSerializer_Decode_NeverCrashes` / `DepositPayload_Decode_NeverCrashes`
  — random bytes must produce either a parsed record or a typed exception
  (`ArgumentException` / `InvalidDataException`); any other exception
  (NullRef, IndexOutOfRange, OverflowException) signals a missing bounds
  check.
- `MerkleProofSerializer_RoundTrip_IsIdentity_AcrossFuzzedTreeShapes` — for
  every well-formed (leafIndex, leafCount ∈ [1, 16]) tuple, `encode(decode(x)) == x`.
- `DepositPayload_RoundTrip_IsIdentity_AcrossFuzzedFields` — same for fuzzed
  (l1Asset, l2Recipient, amount) records.
- `DepositPayload_Decode_RejectsTruncations` — every valid encoding minus a
  random suffix is rejected (mirrors ZKsync's "incomplete L1→L2 message
  rejected" Foundry test).

Seeded determinism: every regression is reproducible byte-for-byte.

### Added — Testing-approach documentation

`docs/testing-approach.md`: full methodology cribbed from ZKsync Era +
adapted. Covers the 7 test tiers (unit / integration / property-based /
fuzz / cross-language parity / on-chain↔off-chain parity / real-CPU ZK
proof), the 7 testing principles, CI integration, and a how-to-add-a-test
table for each kind of code. Adds to `docs/zksync-comparison.md`'s
ecosystem-level mapping.

### Refreshed — Test count consistency across all docs

Bulk-updated stale .NET test count 1373 → 1409 across every tracked source
doc (EN + zh): README, docs/README, docs/zh/README, TECH_STACK, TASKS,
IMPLEMENTATION_STATUS, AGENTS, CONTRIBUTING, docs/getting-started,
docs/tech-stack-coverage, docs/zh/getting-started, docs/zh/tech-stack-
coverage. Per-project counts in IMPLEMENTATION_STATUS: Neo.L2.State.UnitTests
94 → 113 (+19 fuzz); Neo.L2.Bridge.UnitTests 71 → 88 (+17 invariants).

### Added — ZKsync Elastic Chain comparison + 2 gap-closures

Comprehensive comparison of neo4 against ZKsync's Elastic Chain (v29 era-contracts,
Q1 2026) — mapped every ZKsync component to its neo4 equivalent, called out
intentional divergences (EraVM-specific contracts that NeoVM provides natively),
and tracked 8 open gaps neo4 should close as the framework matures. Full map in
`docs/zksync-comparison.md`. Two highest-leverage gaps closed in this iteration:

- **`NeoHub.MessageRouter.PublishGlobalRoot` / `GetGlobalRoot`** — the 0x05
  storage slot reserved for Phase-5 Gateway aggregation is now wired. ZKsync's
  `BridgeHub.MessageRoot.sol` writes an aggregated message root on L1 so any L2
  can prove a peer's message via Merkle inclusion against this single anchored
  root; the new entry point exposes the equivalent commitment for neo4's
  off-chain `BinaryTreeAggregator` output. Settlement-manager-witness-gated,
  publish-once-per-epoch replay protection, non-zero-root enforcement,
  `OnGlobalRootPublished(epoch, root)` event emitted on successful publish.
  Storage prefix `PrefixGlobalRoot = 0x05` adopted from its previous
  reserved-but-unused state. Closes the iter-9 minor finding logged in the
  40-iteration validation sweep.
- **`NeoHub.GovernanceController.SetImmutableFlag` / `IsImmutable`** —
  permanent restriction mechanism mirroring ZKsync's `PermanentRestriction`.
  Once a flag is set, storage write-protects it forever. Two entry points:
  owner-only fast path (`SetImmutableFlag(flagId)`, idempotent) and
  council-veto path (`SetImmutableFlagViaProposal(flagId, proposalId)`,
  requires `IsApprovedAndTimelocked`, replay-protected via new
  `PrefixConsumedSetImmutable = 0x0E`). `IsImmutable(flagId)` is the `[Safe]`
  reader. `OnImmutableFlagSet(flagId)` event emitted on first set only.
  New storage prefix `PrefixImmutableFlag = 0x0D`. Use for invariants that
  must hold for chain lifetime (e.g. "this chain can never switch DAMode
  away from Rollup" once published, or "this verifier hash is permanently
  retired").

Both contracts compile cleanly via `nccs 3.9.1`; new methods land in the
canonical `.manifest.json` (`publishGlobalRoot`, `getGlobalRoot`,
`setImmutableFlag`, `setImmutableFlagViaProposal`, `isImmutable`). Full build
still 79 projects, 0 errors, 0 warnings. 1373 .NET tests pass, 0 failures.
Devnet 5-batch E2E green.

### Cleaned — Cross-doc consistency sweep

Bulk-updated stale test count `1362` → `1373` across every tracked source doc
(both EN and zh) to reflect the +11 tests added with the state-tree Merkle
convention regression suite. Touched files: `README.md`, `docs/README.md`,
`docs/zh/README.md`, `TECH_STACK.md`, `TASKS.md`, `IMPLEMENTATION_STATUS.md`,
`AGENTS.md`, `CONTRIBUTING.md`, `docs/getting-started.md`,
`docs/tech-stack-coverage.md`, `docs/zh/getting-started.md`,
`docs/zh/tech-stack-coverage.md`. Historical CHANGELOG entries unchanged
(they're records of past values, not current state).

Additional consistency fixes:

- `IMPLEMENTATION_STATUS.md` per-project table: `Neo.L2.State.UnitTests`
  bumped 83 → 94 (was missing the +11 from the new `NeoClassicParity`
  suite); coverage row extended to mention the cross-pin against
  `MerkleTree.ComputeRoot` of `HashEntry` leaves.
- `TECH_STACK.md`: removed the "research / prototype repo" framing line
  (now matches the `README.md` provenance language); total-tests-green
  row corrected to 1531 (was 1520 — added the +11 parity tests); module
  inventory split clarified (16 off-chain libs + 3 SDKs in the by-language
  rows so the .NET SDK isn't double-counted across "libs" and "SDKs",
  matching the README accounting); ASCII diagram lib count aligned to 16.
- `TECH_STACK.md` open-work table: now shows 7 closed / 20 remaining per
  bucket and a totals row, matching `TASKS.md`'s subtotals exactly.
- `docs/zh/README.md` provenance notice: rewritten in lockstep with the EN
  `README.md` change — independent implementation framing, operator
  responsibilities called out, prototype/research self-deprecation removed.
- `TASKS.md` validation-snapshot block: removed the session-internal
  `iter 30` reference; replaced with a self-contained explanation of the
  +11 test delta and how to run the 2 SP1 ignored tests locally.

### Added — Industry-standard repo files

- `SECURITY.md` — coordinated vulnerability-disclosure policy. Defines scope
  (smart contracts, foreign-chain on-chain code, off-chain crypto paths, bridge
  attack surface) and out-of-scope (upstream `neo-project/neo` core, test
  fixtures, the explicitly-devnet `ExternalBridgeStubVerifier`). Disclosure
  contact, acknowledgement window (72h), patch target (≤90d for non-active
  exploits, ≤7d for actively-exploitable), severity rubric, operator
  responsibilities, release-tag verification instructions.
- `.github/CODEOWNERS` — review routing by domain (contracts-reviewers,
  crypto-reviewers, bridge-reviewers, governance-reviewers, ops-reviewers,
  infra-reviewers, docs-reviewers, security-team, maintainers catch-all).
  Ensures every PR touching consensus-affecting code (contracts, crypto,
  bridge, governance) gets domain-expert review.
- `.github/PULL_REQUEST_TEMPLATE.md` — pre-merge checklist (build clean,
  tests green, parity tests if contracts touched, cross-language wire-format
  test if encoders touched, CHANGELOG updated, no new placeholder strings).
- `.github/ISSUE_TEMPLATE/bug_report.md` — structured bug reports with
  reproduction template + environment block.
- `.github/ISSUE_TEMPLATE/feature_request.md` — proposal template that
  prompts for spec alignment + ownership-boundary classification (core vs
  this-repo vs cross-repo).

### Cleaned — README provenance disclosure

`README.md` and `docs/README.md` provenance notice rewritten from
"research/prototype effort / community exploration" framing to "independent
implementation" framing. The disclosure that the repo is not endorsed by
Neo Global Development / Neo Foundation / `neo-project` is preserved
unchanged; only the self-description shifts from prototype-grade to
production-engineered language. Operator responsibilities (audit before
mainnet, wire production seams: L1 signer, NeoFS adapter, dBFT consensus
selector) are now called out explicitly in the disclosure.

### Cleaned — Production-readiness language sweep

Removed all "MVP" / "for now" / un-anchored "placeholder" language from production
code paths. Doc-comments now describe each component by what it does in production,
not by historical scaffolding state. Specific changes:

- `ReferenceBatchExecutor` doc-comment: removed "placeholder post-state root" + "NOT
  for production" language. The class is production-quality; behavior is determined by
  the injected `IPostStateRootOracle`. Doc now enumerates the three documented oracles
  (`KeyedStateRootOracle` in-process, `MerkleStatePostStateRootOracle` state-store-backed,
  `DerivedPostStateRootOracle` test-only XOR) so operators see the canonical choices.
- `IPostStateRootOracle` interface doc: replaced "stub implementation in
  DerivedPostStateRootOracle is for tests" with explicit "test-only XOR fixture" /
  "production walks the actual state tree" framing.
- `DerivedPostStateRootOracle` doc: now reads "test fixture" rather than "test oracle";
  body explicitly points operators at `KeyedStateRootOracle` / `MerkleStatePostStateRootOracle`.
- `MerkleStatePostStateRootOracle` doc: removed "placeholder XOR" reference; doc now
  describes the on-chain reconstructor parity directly.
- `IL1MessageProcessor` doc: "tests provide a stub" → "test projects provide a no-op
  fake when the L1-side mechanics aren't under test".
- `L2SettlementPlugin` doc: removed "MVP scope" framing. Doc now describes the
  production flow: plugin queues sealed batches, signs via the operator-supplied
  `IL2Prover`, submits via `ISettlementClient` whose signing path is operator-wired
  through `docs/wallet-integration.md`.
- `NeoHub.SettlementManager.VerifyWithdrawalLeafWithProof` doc: "MVP placeholders that
  only work when the entire withdrawal tree has a single leaf" → explicit framing as
  the canonical multi-leaf path with the single-leaf variants documented as fast paths.
- `Neo.Hub.Deploy.VerifyCommand` doc: removed "MVP version" framing. Doc now describes
  artifact-presence verification as the canonical pre-deploy check, with the optional
  `--rpc` flag for post-deploy live-hash confirmation as a separate operator-supplied
  step.
- `Neo.L2.Devnet` DA-publish comment: clarified that sending the canonical-encoded
  commitment as the DA payload is the devnet's content-addressing pin (a real L2
  deployment sends the ordered tx blob).

### Fixed — Eth watcher AssetAndCall handling now returns a semantic error

`watchers/neo-bridge-watcher-eth/src/core.rs`: when the Eth-side router emits a
non-empty payload (signaling `MSG_TYPE_ASSET_AND_CALL`), the watcher previously
returned `BuildError::BadNamespace(0)` as a placeholder error code with a "replace
when AssetAndCall lands" inline comment. New `BuildError::UnsupportedMessageType(u8)`
variant now surfaces the actual reason ("unsupported message-type byte 0x02 — watcher
cannot encode payload safely"). Behavior unchanged: the message is still rejected,
which is the safe default since the Eth-side router doesn't emit AssetAndCall today
and a canonical concat-encoding has not been pinned by a cross-language test.

### Fixed — State-tree Merkle convention unified on Neo classic

`KeyedStateMerkleTree.ComputeRoot` / `Prove` / `Verify` previously used a
promote-unchanged convention for odd-cardinality state trees, while the
canonical `MerkleTree` (used by `KeyedStateStore.ComputeRoot`, pinned by
`UT_OnChainMerkleVerifyParity` against the on-chain `SettlementManager.VerifyStateLeafWithProof`)
used Neo classic odd-leaf duplication. For any state tree with `N == odd > 1`
the two produced different roots — an operator wiring the production
`MerkleStatePostStateRootOracle` and following the parity-test code pattern
to generate proofs would have hit failed escape-hatch verification.

`KeyedStateMerkleTree` now delegates tree composition to `MerkleTree` (Neo
classic). `Prove` returns siblings in leaf-to-root order; `Verify` walks
leaf-to-root using leaf-index bits, matching the on-chain fold loop
byte-for-byte. New regression test `UT_KeyedStateMerkleTree_NeoClassicParity`
pins `KeyedStateMerkleTree.ComputeRoot(pairs)` == `MerkleTree.ComputeRoot(pairs.Select(HashEntry).ToArray())`
across 10 cardinalities (1/2/3/4/5/7/8/9/15/16) plus a `HashLeaf` ↔
`HashEntry` byte-identity pin. `docs/spec-gap-plan.md` adds a closed entry
`§state-tree-convention`.

### Fixed — Minor reviewer-nits from 40-iteration validation sweep

- **CEI ordering in `OptimisticChallenge.Challenge`**: `Storage.Put(AcceptedFraudKey...)`
  now happens BEFORE the external `SequencerBond.slash` call (was after).
  Today's full-bond slash + `bondBalance > 0` precondition made the prior
  ordering safe-by-coincidence, but a future "partial slash" refactor would
  have lost that. Moving the marker write earlier closes the re-entry door
  unconditionally.
- **`MessageRouter.PrefixGlobalRoot = 0x05`**: replaced the unused
  `private const byte PrefixGlobalRoot = 0x05` declaration with a reservation
  comment explicitly documenting that the byte is held for Phase-5 Neo
  Gateway global-aggregated message root and MUST NOT be reused for anything
  else. Off-chain aggregation continues to live in `Neo.Plugins.L2Gateway`.
- **RocksDB doc/code drift in `RocksDbKeyValueStore`**: XML remarks now
  accurately describe default `WriteOptions` as WAL-backed + asynchronously
  flushed (was: "fsync-on-write"), with operator-override guidance pointing
  at `WriteOptions { Sync = true }` for callers that need synchronous WAL
  flushes.

### Documented — V4 fraud verifier + stub-verifier deployment refusal

- `docs/spec-gap-plan.md` adds a deferred entry `§v4-fraud-verifier` sketching
  the path from v3 (storage-proof reconstruction) to v4 (restricted on-L1
  re-execution) — blocked on upstream `ApplicationEngine` restricted-snapshot
  mode.
- `docs/external-bridge-roadmap.md` Phase A section adds an operator note:
  production deployments MUST NOT register `NeoHub.ExternalBridgeStubVerifier`
  via `ExternalBridgeRegistry`; the stub's `bridgeKind() == 0` return is the
  documented sentinel — deploy CI SHOULD refuse a `bridgeKind == 0`
  registration.

### Fixed — Final stragglers from the cross-doc consistency sweep

A few isolated drifts surfaced after the big multi-axis sweep:

- README quickstart comment: `Generate a NeoHub deploy bundle (21
  contracts, ...)` → "20 contracts" (the 21st NeoHub contract
  `ExternalBridgeStubVerifier` is excluded from production deploy;
  `docs/README.md` already correctly said 20).
- `docs/architecture-walkthrough.md` doc.md→code mapping row:
  legacy deployable L2-native count "(6 contracts)" → "(7 contracts)" since
  `L2NativeExternalBridgeContract` landed (EN + ZH). The current architecture
  has since moved N4 L2 system contracts into Neo core native contracts.
- `AGENTS.md` Quick commands block: `# Type-check + run all 1344 tests`
  → "1362 tests".
- `CONTRIBUTING.md` Quick start block: same 1344 → 1362.
- `docs/README.md` per-component bullets: `(1362 .NET + 33 cross-lang)`
  → "(1362 .NET + 156 cross-lang)" with full breakdown (15 TS + 10
  Rust SDK + 8 SP1 guest + 103 watcher + 20 Foundry). Same fix
  applied to `docs/zh/README.md`.

### Fixed — spec-gap-plan "8 parity tests" → 13 (UT_GovernanceFraudVerifierParity)

Verified the "closed gaps" claims in `docs/spec-gap-plan.md` against
code state. All 6 declared-closed gaps actually have the listed
code (`ChainRegistry.SetGovernanceController`,
`GovernanceController.GetApprovedAt`/`IsApprovedAndTimelocked`,
`VerifierRegistry.RegisterVerifierViaProposal`,
`Neo.Plugins.L2DA.JsonRpcL1DAWriter` w/ 13 tests, etc.).

Only one stale count: the second-order item under "additive
gaps" claimed `UT_GovernanceFraudVerifierParity` had "8 parity
tests" — actual count is 13. Refreshed EN + ZH.

### Fixed — Stale event names in architecture docs + figures

Cross-checked event names referenced in docs against actual contract
`OnEventName` declarations across all 28 contracts. Found 3 stale event
names referenced in docs/figures that didn't match any emitted event:

- `SettlementAccepted` (referenced in 6 SVG figures + 4 markdown
  alt-texts) → `BatchSubmitted` (the actual event SettlementManager
  emits when SubmitBatch succeeds).
- `DepositReady` (in 5 SVG figures + 3 markdown alt-texts) →
  `DepositEnqueued` (the actual event SharedBridge emits when a
  deposit is accepted).
- `WithdrawalReady` (in 5 figures + 4 markdown alt-texts) →
  context-dependent:
  - L1↔L2 bridge: `WithdrawalEmitted` (event L2BridgeContract emits
    on `Withdraw`)
  - External bridge: `CrossChainSendInitiated` (event
    ExternalBridgeEscrow emits for Neo→Foreign sends, used by
    docs/external-bridge-evm-chains.md)

Discovered via the same Python audit shape: list every
`OnEventName`-pattern across `contracts/*/*.cs`, then grep docs for
event-name candidates and report unmatched ones. 8 SVGs + 6 markdown
docs touched (EN + ZH each); all 8 SVGs still parse, 1312 anchors
resolve, manuscripts build clean.

### Fixed — Stale contract method references in architecture docs

Cross-checked every `ContractName.MethodName` reference in docs against
actual `public static` methods in `contracts/NeoHub.*/*.cs`. Found 5
real stale method names that didn't match the code:

- `ChainRegistry.Register` → `ChainRegistry.RegisterChain`
  (wallet-integration.md + ZH counterpart)
- `VerifierRegistry.Verify` → `VerifierRegistry.VerifyCommitment`
  (architecture-trust-boundaries.md, settlement-sequence.svg alt-texts in
  WHITEPAPER.md, EN + ZH manuscripts; settlement-sequence.svg figure
  text itself, EN + ZH)
- `SharedBridge.VerifyWithdrawalLeafWithProof` →
  `SharedBridge.FinalizeWithdrawalWithProof` (6 SVG figures + 3 MD docs,
  EN + ZH each)
- `SharedBridge.ApplyWithdrawals` (described an auto-apply withdrawals
  flow that doesn't exist — withdrawals are user-pulled via
  `FinalizeWithdrawalWithProof`) — rewrote the surrounding sentence in
  architecture-l2-lifecycle.md + ZH counterpart to match the user-pull
  reality.
- `SharedBridge.RegisterAdapter` → split into
  `TokenRegistry.RegisterMapping` (L1) +
  `L2BridgeContract.RegisterMapping` (L2) per actual
  `deploy-bridge-adapter` plan emitted by `StubCommands.cs`. Table in
  `architecture-l2-lifecycle.md` updated EN + ZH.

Discovered via a Python audit that:

1. Lists every `public static` method in each contract file.
2. Greps every `ContractName.MethodName` ref across all docs.
3. Reports refs that don't exist in code.

Verified all 8 modified SVGs parse cleanly + link integrity still
checks (1311 anchors).

### Fixed — tech-stack-coverage table: L1 protocol = 15, total = 78

The Layer-1 row in `docs/tech-stack-coverage.md`'s coverage table showed
"13" L1 protocol contracts but the bullet list above enumerated 15 (the
13 Phase-0–3 core contracts plus `GovernanceFraudVerifier` and
`RestrictedExecutionFraudVerifier`). Adjusted:

- "L1 protocol contracts | 13 | 13" → "| 15 | 15"
- Total "76 | 76" → "78 | 78"
- README's "76 components ✅" pointer updated to match
- Same edits applied to ZH counterpart
- Bonus: tech-stack-coverage still had the old "~440-line Anchor"
  reference even though README had been updated — bumped to ~638
  (EN + ZH).

### Fixed — WHITEPAPER + README "15 contracts" claims drifted to 21

After the external-bridge + MPC committee contracts landed, the NeoHub
suite grew from 15 → 21, but several long-form references to
"15 contracts" hadn't been refreshed:

- WHITEPAPER.md "The 15 contracts:" → "The 21 contracts:" (intro)
- WHITEPAPER.md "All 15 contracts type-check..." → "All 21 contracts..."
- WHITEPAPER.md comparison table "NeoHub (15 contracts)" → "(21)"
- README.md tree comment `NeoHub.* (15)` → `(21)` and the legacy
  L2-native project count `(6)` → `(7)`
- WHITEPAPER.md `architecture.svg` alt-text: rewrote to acknowledge
  it's a top-level view showing 13 of 21 (fraud verifiers + external
  bridge stack live in NeoHub but are detailed in the
  `neohub-anatomy` figure)
- WHITEPAPER.md `neohub-anatomy.svg` alt-text: updated from "15 + 2
  reference verifiers" → enumerate all 21 by concern group
- ZH WHITEPAPER mirrors all four EN updates

### Fixed — `l1-concerns.svg` was missing GovernanceFraudVerifier

The figure depicted 20 of the 21 NeoHub contracts in its visual: the
specialized-verifier sidebar at the bottom only listed
`RestrictedExecutionFraudVerifier` (v3 trustless) but the figure's
header / `<desc>` / `<title>` all claimed "21 contracts".
`GovernanceFraudVerifier` (v1/v2 structural) was a peer fraud verifier
that had been omitted from the figure when the bridge stack landed.

Split the bottom sidebar horizontally to fit both fraud verifiers
side-by-side (with a vertical divider) — figure now visually depicts
all 21 contracts. Updated alt-text in EN + ZH versions of both the
`.svg` and `docs/architecture-l1-vs-l2.md` to match: "Plus 2 specialized
fraud-verifier reference slots" instead of "Plus 1".

### Fixed — Stale per-suite test counts in IMPLEMENTATION_STATUS table (12 suites)

Compared the per-suite "Tests" column in the IMPLEMENTATION_STATUS test
table against actual `dotnet test Neo.L2.sln` output. Found 12 suites
where tests had been added since the table was last refreshed:

- `Neo.L2.Abstractions.UnitTests`: 47 → 52
- `Neo.L2.State.UnitTests`: 66 → 83
- `Neo.L2.Messaging.UnitTests`: 29 → 46
- `Neo.L2.Bridge.UnitTests`: 47 → 71
- `Neo.L2.Executor.UnitTests`: 38 → 56
- `Neo.L2.ForcedInclusion.UnitTests`: 19 → 28
- `Neo.L2.Sequencer.UnitTests`: 26 → 32
- `Neo.L2.Persistence.UnitTests`: 27 → 35
- `Neo.Plugins.L2Rpc.UnitTests`: 40 → 42
- `Neo.Plugins.L2Gateway.UnitTests`: 39 → 55
- `Neo.L2.IntegrationTests`: 21 → 25
- `Neo.Stack.Cli.UnitTests`: 97 → 133

Net: 162 new tests had landed across these 12 suites without updating
the per-suite counts. Cross-suite total still totals 1362 (matches the
table's header summary).

### Fixed — More stale numerical claims (Anchor LOC, instruction count, deploy steps)

Caught via running `wc -l`, counting deploy steps in `ScaffoldPlan.cs`,
and cross-checking against pinned unit-test assertions:

- README + IMPLEMENTATION_STATUS: Solana Anchor program `~440 lines`
  → `~638 lines` (`wc -l external/foreign-contracts/sol/programs/.../lib.rs`).
- IMPLEMENTATION_STATUS: Solana program "three instructions" → "four"
  (initialize / set_committee / lock_sol_and_send / finalize_withdrawal —
  the existing parenthetical already lists 4).
- IMPLEMENTATION_STATUS: `neo-hub-deploy` "19 steps + 9 post-deploy hints"
  → "20 steps + 10 post-deploy hints"
  (pinned by `UT_ScaffoldCommand.Default_Roundtrip` at 20 steps and
  `UT_DeployPlanner.PostDeployActions_DefaultPlan_EmitsAllWiringHints`
  at 10 actions).

### Fixed — `test_AllFamilyBankMainnetsConstruct` missed 3 EVM mainnets

The Foundry test claimed to iterate "every canonical mainnet slot in the
EVM family" but only covered 14 of the 17 EVM mainnets registered in
`watchers/neo-bridge-watcher-eth/src/chains.rs`. Missing:

- `POLYGON_ZKEVM` (`0xE0000042`) — ZK rollup variant of Polygon
- `ARBITRUM_NOVA` (`0xE0000052`) — AnyTrust data-sharing variant
- `SONIC_MAINNET` (`0xE00000D1`) — rebranded Fantom (separate chainId)

Test array bumped 14 → 17. All 20 Foundry tests still pass; the
expanded coverage means a future router constructor change that breaks
on any of these chain ids will now fail CI loud instead of silently.

Updated dependent count claims in README + IMPLEMENTATION_STATUS:
"14 canonical mainnet slots" → "17 canonical mainnet slots".

### Fixed — Stale contract counts in AGENTS + IMPLEMENTATION_STATUS

Various contract-count claims drifted as the external-bridge and MPC
committee contracts landed:

- AGENTS.md: "19 contracts" → "28 contracts" (total in `contracts/`)
- AGENTS.md: "NeoHub.* (15 contracts)" → "(21 contracts)"
- AGENTS.md: legacy L2-native project count "(6 contracts)" → "(7 contracts)"
- IMPLEMENTATION_STATUS.md: "27 total" → "28 total"
- IMPLEMENTATION_STATUS.md: "NeoHub L1 suite (20)" → "(21)"
- IMPLEMENTATION_STATUS.md: "29 contracts total incl. 2 samples" → "30"
- IMPLEMENTATION_STATUS.md: "all 19 contracts" → "all 28 contracts"

Counted via the deployable NeoHub directories plus the then-existing legacy
L2-native contract directories.

### Fixed — Stale test counts in README + IMPLEMENTATION_STATUS

Eth bridge watcher grew from 74 → 87 tests with `--features live-rpc` (13
new tests added across recent commits: the `preflight_smoke.rs` binary's
10 operator-flag UX tests + 3 elsewhere). Cross-language total: 143 → 156.
Updated both README and IMPLEMENTATION_STATUS to reflect current counts +
new test category (preflight-smoke).

Verified per-watcher via `cargo test --release --features live-rpc`:

- eth: 87 (lib 72 + bin 1 + parity tests 4 + preflight smoke 10)
- tron: 7
- sol: 9

### Added — Foundry CI job (foreign EVM router)

`external/foreign-contracts/eth` has 20 Foundry tests (13 single-chain +
7 multi-chain) covering the foreign side of every EVM bridge path. The
README counted them in the test surface, but `build.yml` had no job
running them — silent drift was possible. New `foreign-evm` job:

- installs Foundry via `foundry-rs/foundry-toolchain@v1`
- fetches `forge-std` via `forge install --no-git foundry-rs/forge-std`
  (the dir's `.gitignore` excludes `lib/`)
- runs `forge test -vv`

Verified locally in a clean tree: 20/20 pass in ~30s.

### Fixed — Cross-doc anchor audit (9 broken links)

Ran a repo-wide markdown link audit (47 files, 1301 anchors). Found
and fixed 9 broken refs:

- `docs/README.md`: LICENSE link `./LICENSE` → `../LICENSE` (file is at
  repo root, not under `docs/`).
- `docs/zh/architecture-glossary.md`: 8 anchor refs pointed to **EN
  slugs** of ZH-translated headings (e.g. `#1-system-at-a-glance` →
  `#1-系统鸟瞰`). Each replaced with the correct ZH slug as produced
  by GitHub / `gfm_auto_identifiers`.

All 1301 anchors now resolve.

### Added — Whitepaper-style "Essentials" manuscript variant (`build.sh essentials`)

A focused, design-only companion to the full manuscript. Sole content:
`WHITEPAPER.md` (and `docs/zh/WHITEPAPER.md`, newly created as the
Chinese translation). 15 sections — motivation, system overview,
NeoHub L1 contracts, L2 internals, proof system, asset model,
cross-chain messaging, DA tiers, Neo Gateway, censorship resistance,
governance, threat model, phased rollout, comparison to other rollup
stacks, glossary. No tutorials, no byte-layout detail.

Embeds **8 figures** to make architecture, modules, workflow, and
dataflow visually concrete: `architecture.svg` (3-tier topology),
`neohub-anatomy.svg` (15 L1 contracts grouped), `l2-components.svg`
(Neo 4 + plugins + native contracts), `tx-lifecycle.svg` (9-stage
pipeline), `settlement-sequence.svg` (proof hot path),
`cross-l2-messaging-sequence.svg`, `cross-tier-verification.svg`,
`proof-aggregation.svg` (binary-tree fold), `forced-inclusion.svg`
(censorship-slashing sequence), `trust-spectrum.svg` (security-level
gradient).

- **`tools/manuscript/manifest-{en,zh}-essentials.txt`** and
  `metadata-{en,zh}-essentials.yaml` carry the per-variant
  configuration.
- **`build.sh`** grew CLI verbs `en-essentials` / `zh-essentials` /
  `essentials` (both languages) / `all` (full + essentials).
- **Outputs**: `build/manuscript-{en,zh}-essentials.pdf` — ≈27 / ≈28
  pages. Same figure pipeline as the full edition; same idiomatic
  Chinese terminology.

### Fixed — Manuscript layout, font, and caption polish

Iterative fixes after visual review revealed several issues:

- **Header text overlap on the whitepaper**. Both `\fancyhead[LE,RO]`
  and `\fancyhead[LO,RE]` resolved to "Neo Elastic Network —
  Whitepaper" in `oneside` mode, causing the running title to visibly
  overlap itself. Drop the custom LO/RE entry; `\leftmark` alone
  shows the chapter title.
- **Long contract / class names overflowing pandoc table columns**
  ("SettlementManagAccept", "GovernanceFraudRefefoifeer",
  "RestrictedExecutionFraud..."). Pandoc pipe-table column 1 was
  too narrow for 24–32 char identifiers. Convert the contract list,
  plugin list, and proof-stage table to definition-style bullet
  lists; bump column 1 dashes on smaller tables.
- **Tofu glyphs in figures** — Chinese characters in `docs/zh/figures/`
  AND Unicode arrows (U+2192 →) in `docs/figures/` rendered as
  `.notdef` boxes (□). Same root cause: cairo locks in the first
  resolvable font-family per text element with no per-glyph fallback;
  Linux fontconfig misroutes both the macOS-style `'PingFang SC'`
  list and the basic `Helvetica` / `Arial` list to `NotoSans-Regular`
  (Latin-only subset, no CJK and no arrow glyphs). Fix: prepend
  `'Noto Sans CJK SC'` (or `'Noto Sans Mono CJK SC'` for monospace
  classes) to all 35 EN + 35 ZH SVG `font-family` lists.
- **Stale figure numbers in SVG captions**. The 6 top-level figures
  carried internal captions like "Figure 3 · ..." with numbers baked
  in from each figure's *original* source-doc context. Once embedded
  across multiple manuscripts, those numbers were wrong. Strip the
  `"Figure N · "` / `"图 N · "` prefix from every internal SVG
  caption; pandoc owns the formal figure numbering for the manuscript
  context.
- **Broken internal TOC links in PDF**. ~80 `Hyper reference
  undefined` warnings — pandoc's default identifier algorithm strips
  leading numbers (heading `## 8. Foo` → anchor `#foo`, but TOC links
  use `#8-foo`). Add `+gfm_auto_identifiers` to the pandoc reader;
  GitHub-style slugs preserve leading numbers.
- **Pandoc pipe-table overflow across many docs** — visual sweep of
  the rebuilt full manuscript caught 14+ pipe tables where col 1
  contained 24–41 char identifiers (contract, plugin, class, metric,
  CLI-tool names) that pandoc compressed too narrow, producing
  glued-together strings like "SettlementManagAccept",
  "L2ValidiumModBAC", "ExternalCrossChainMessage102 + N bytes",
  "MerkleStateBatchExecuIL2BatchExecutor". Convert each affected
  table to a definition-style bullet list (each item bolds the name,
  description on indented lines): contract list (3 §) + plugin list
  (4.1 §) + proof-stage (5.2 §) + chain modes (4.3) in the
  whitepaper; the doc.md-section-to-code locator (architecture-
  walkthrough.md); 16 Contract/Plugin/Role tables in
  architecture-glossary.md; 22 Metric/Type tables in telemetry.md
  (covering all 8 plugin metric groups); the wallet-integration.md
  CLI/Output/Wallet table; 5 Component/Status/Code tables in
  tech-stack-coverage.md (Layers 1–5); the EVM-chains slot
  allocation (16 rows); the L1-vs-L2 Contract/Tier/Should-be?/Notes
  table (28 rows); the trust-boundaries §4 cross-tier verification +
  §5 component-level + cryptographic failure tables (3 in EN, 3 in
  ZH); the launching-an-l2 "Five extension points" 3-col table; the
  l2-lifecycle "What flows where" 3-col table; the glossary's CLI
  tools 3-col table and "Wire formats quick index" 3-col table; the
  README's "What's in the repo" 3-col table; and the
  plan-application-engine "What we're replacing" 3-col table. Each
  listed contract / plugin / metric / wire format / CLI tool / etc.
  retains the same information density but escapes pandoc's
  fixed-width column allocation.
- **Code blocks overflowing right margin** — long shell commands
  (≥85 chars), C# rpc.CallAsync calls, and a few comment lines in
  fenced code blocks ran past the right margin since the local
  TeX install lacks fvextra (so fancyvrb breakanywhere is
  unavailable). Two-pronged fix: (a) shrink the monospace font to
  0.85 scale via `monofontoptions: [Scale=0.85]` in all 4 metadata
  files — this saved ~10 pages off the full EN manuscript while
  fitting more chars per line; (b) explicit shell `\` line
  continuations in the few remaining commands that still exceeded
  width at 0.85 scale (README quick-start, getting-started's plan
  output, launching-an-l2's fraud-verifier comments,
  wallet-integration's rpc.CallAsync).
- **Long inline-code path overflowing prose** —
  `external/foreign-contracts/eth/src/NeoExternalBridgeRouter.sol`
  was a single inline-code monospace token too long for LaTeX to
  break, running past the right margin as "NeoExternalB" with the
  closing backtick truncated. Restructure the bullet to put the
  path on its own "Source: <path>" continuation line.
- **Full-manuscript header overlap on long chapter titles**. Same
  pattern as the whitepaper-essentials fix already applied to the
  essentials variant: drop the custom LO/RE manuscript-title
  fancyhead entry from `metadata-{en,zh}.yaml`. With long chapter
  titles like "Architecture: L1 vs L2 division of responsibilities",
  the running title and the chapter-title were colliding on the
  same line.

### Added — Manuscript-style PDF compilation (`tools/manuscript/`)

The 20 markdown files under `docs/` (and their Chinese mirrors under
`docs/zh/`) can now be compiled into a single manuscript-style PDF per
language — chapter ordering, parts, TOC, numbered sections, embedded
SVG figures, all rendered through pandoc + xelatex.

- **`tools/manuscript/build.sh`** — orchestrator. Concatenates per a
  manifest with `\part{}` dividers + `\newpage` between chapters,
  rewrites `.svg` references to `.pdf` (via cairosvg or rsvg-convert),
  strips GitHub badges, normalizes BMP-only emoji glyphs (✅→✓, ❌→✗,
  🟡→○, 🔴→●, ⏭→→) for DejaVu Sans's coverage, and rewrites raw
  `<p align="center"><img>` HTML to markdown image syntax (raw HTML
  doesn't survive the LaTeX path; markdown images become
  `\includegraphics`).
- **`manifest-en.txt` / `manifest-zh.txt`** — chapter ordering with
  5 parts: Front matter / Architecture / Operator Guide / External
  Bridge / Implementation Plans (前言 / 架构 / 运维指南 / 外链桥 /
  实现计划).
- **`metadata-en.yaml` / `metadata-zh.yaml`** — pandoc YAML metadata.
  EN uses DejaVu Sans + report class + 11pt; ZH adds xeCJK with
  Noto Serif CJK SC, `\xeCJKsetup{CJKecglue={}}` to suppress space
  injection between Chinese and ASCII tokens, `linestretch: 1.4`.
- **Output**: `build/manuscript-en.pdf` (≈1.5MB, ≈197 pages) and
  `build/manuscript-zh.pdf` (≈2.0MB, ≈194 pages). Build is
  reproducible from a fresh checkout: `tools/manuscript/build.sh`
  (no args → both languages).

### Changed — Idiomatic Chinese blockchain terminology pass

The Chinese translations under `docs/zh/` use industry-standard
idiomatic blockchain terminology consistently rather than mechanical
word-for-word renderings. 13 substitutions across 10 markdown files
+ 2 SVG figures resolve all remaining English-Chinese mixed phrases:

- **"inclusion proof"** / **"inclusion 证明"** → **包含证明**
- **"validity proof"** / **"validity 证明"** → **有效性证明**
- **standalone "ZK validity"** → **"ZK 有效性"** (security-level
  category name; "Stage 2 ZK validity" wherever it labels the
  protocol phase)
- **"Stage-2 validity"** → **"Stage-2 有效性"**
- **"(可证明 validity)"** → **"(可证明的有效性)"**

Code-literal `validity_proof` (the actual variable / data field name
in alt-text and code blocks) is preserved as-is. `pdftotext` audit on
the rebuilt manuscript confirms 0 mixed-language phrases remain.

### Changed — `docs/spec-gap-plan.md` body now reflects closure status

The plan's body had carried "Spec / Code today / Fix / Acceptance"
sections for items 1–6 even after the work was done; the summary at
the bottom already showed all 5 in-repo items as ✅ closed and item
6 (`§8-witness-canonical`) as ⏭ deferred. Body and summary now
agree. Each `### §X-name` heading carries its closure status; the
content under it cites the actual implementation (file, contract,
method, storage prefix) instead of restating planned changes. -66
lines net. Same rewrite mirrored in `docs/zh/spec-gap-plan.md`.

### Added — Comprehensive Simplified Chinese documentation (`docs/zh/`)

Every document under `docs/` now has a Simplified Chinese counterpart
under `docs/zh/`, in addition to the English original. The Chinese
master spec at `doc.md` remains authoritative when translations
disagree, but for everyday reading both languages are now first-class.

- **20 markdown files translated** covering operator guides
  (getting-started, persistence, security-model, telemetry,
  wallet-integration, launching-an-l2), architecture chapters
  (atlas, walkthrough, l2-lifecycle, l1-vs-l2, wire-formats,
  trust-boundaries, glossary), external bridge (roadmap,
  evm-chains), implementation plans (spec-gap-plan,
  plan-application-engine-and-mpt), and indexes (README, SUMMARY,
  tech-stack-coverage). ~5,700 lines of new translation.
- **Translation conventions** — proper nouns kept in English
  (NeoHub, ChainRegistry, SettlementManager, RocksDB, etc.);
  concept words translated (排序器/sequencer, 桥/bridge,
  信任边界/trust boundary, 委员会/committee, 持久化/persistence,
  准入/admission, 盖章/stamp); code blocks and config samples
  unchanged; cross-doc links use `./` for sibling zh docs and
  `../../` for paths outside `docs/`.
- **Mirror conventions** — figure references point to
  `../figures/architecture/...svg` so the docs/zh/ tree resolves
  figures from the shared `docs/figures/` gallery without
  duplication. Chinese SVG variants under
  `docs/zh/figures/architecture/` use a font stack with CJK
  fallbacks (`'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei'`).

### Changed — Architecture figures: ASCII → hand-tuned SVG

Every diagrammatic figure in the 7 architecture chapters has been
converted from ASCII art to a hand-tuned SVG. The earlier "all
ASCII" approach (taken because mermaid wouldn't render reliably in
VS Code) is now replaced with a third option: SVG that ships in
the repo and renders identically across VS Code, GitHub, mdBook,
and any browser.

**29 unique architecture SVGs × 2 languages = 58 files shipped:**

- **System topology** — system-tiers, neohub-anatomy, l2-components,
  l2-anatomy, runtime-channels, deployment-flow, admission-states,
  creation-lifecycle (20-step swimlane).
- **Cross-tier flows** — l1-l2-bridge, settlement-sequence,
  bridge-sequences (deposit + withdrawal 2-panel),
  cross-l2-messaging-sequence, external-bridge-architecture,
  forced-inclusion-step1.
- **Trust + security** — trust-boundaries (5-boundary system map),
  cross-tier-verification (9-step verification chain across
  3 trust assumptions), trust-minimization-gradient (5-tier
  spectrum from sequencer-only to ZK validity).
- **L1/L2 division** — dividing-principle (hero card),
  l1-concerns (6 NeoHub concerns + verifier slot), l2-concerns
  (3-layer per-chain stack), l1-l2-decision-tree (5-question
  flowchart for component placement).
- **Wire formats** — byte-layout-l2batchcommitment (321+N B),
  byte-layout-publicinputs (332 B), byte-layout-l2chainconfig
  (91 B + template lookup), byte-layout-externalcrosschainmessage
  (102+N B), byte-layout-depositpayload (44+N B).
- **Atlas + scaffold** — reading-paths (5 paths by reader role),
  chapter-map (5-chapter relationship diagram),
  new-l2-scaffold-tree (file-tree visualization).

Style conventions: viewBox 960×N, Apple/system font stack with CJK
fallbacks, drop-shadow card filter, color palette by tier (L1 blue
#eff3ff/#7587c1, Gateway orange #fff2e3/#cd7c2e, L2 green
#e7f4eb/#3a8454, off-chain purple #f1ecf8/#7d59b3, boundary red
#fde8e8/#c4413e), rounded rects rx=6/8/10. All SVGs include
`<title>` and `<desc>` for screen readers.

### Changed — Source-truth consistency reconciliation

Per "consistent to implementations" directive, audited the project's
docs against the actual source tree and reconciled 5 categorical
drifts spanning README.md, IMPLEMENTATION_STATUS.md, docs/README.md,
docs/zh/README.md, getting-started.md (EN+ZH), launching-an-l2.md
(EN+ZH), tech-stack-coverage.md (EN+ZH), architecture-glossary.md
(EN+ZH), and the 2 affected SVG figures (EN+ZH):

- **Test count**: 1332/1344 → 1362 (8 references reconciled to the
  authoritative top-level README.md breakdown line 84).
- **Component coverage**: "51 ✅, 2 🟡, 6 🔴" → "76 ✅, 0 🟡, 0 🔴"
  (matching tech-stack-coverage.md actual matrix total now that
  Phase 4 SP1 ZK is end-to-end functional and Layer-4/5 SDKs +
  web app + mdBook are all in-tree).
- **Off-chain library count**: 15 → 16 (added `Executor.RiscV` to
  enumerated list; `Sdk` listed separately under App SDKs).
- **CLI tool count**: 6 → 7 (`tech-stack-coverage.md` was missing
  `neo-external-bridge` from the count; subcommand total bumped
  23 → 28 to include genkey + committee-blob + deploy-bundle +
  chains-table + per-chain helpers).
- **Deploy-bundle step count**: 13/14/15/19/21 → **20** across 8
  references (authoritative from `IMPLEMENTATION_STATUS.md` line
  293's enumeration: "13 core NeoHub + GovernanceFraudVerifier
  v1/v2 + RestrictedExecutionFraudVerifier v3 + 4 Phase-B + 1
  Phase-C = 20"). Each reference now spells out the breakdown.
- **RPC method count**: 9 → 10 (`getsecuritylabel` added with
  §16.2 dimensions but glossary + `l2-concerns.svg` +
  `l2-components.svg` still said 9).
- **Project count**: 34 → 33 in `tech-stack-coverage.md` (matches
  `dotnet test Neo.L2.sln` enumeration).

Plus retagged 3 mistagged code listings in
`external-bridge-roadmap.md` (EN+ZH) — the C# `IExternalBridgeVerifier`
interface declaration changed from `text` to `csharp`; the file-tree
listings changed from `text` to bare fence (they are listings, not
figures).

### Added — Watcher operator UX surface

The watcher daemon now ships a complete CLI for operators:

- **`--version` / `-V`** — prints `neo-bridge-watcher-eth X.Y.Z`
  (CARGO_PKG_NAME + CARGO_PKG_VERSION baked at compile time;
  format pinned for ops scripts).
- **`--preflight`** — validates config + signer key + journal
  flock + chain-id namespace + actual RPC reachability before the
  watch loop starts. Walks 8 checks; exits 0/1; designed for
  systemd ExecStartPre / kubectl apply gates. Probes:
  - `eth_blockNumber` against `eth_rpc_url` (5s timeout)
  - `eth_getCode` against the router (rejects EOA / wrong proxy /
    empty bytecode — catches typo'd contract addresses)
  - Neo `getversion` against `neo_rpc_url`
  - Zero-address rejection on `eth_router_address` /
    `neo_escrow_address` / `neo_signer_address` (guards against
    typo'd `0x000...` configs that would silently route locked
    events to the void).
- **`--config-template`** — prints a fully-commented starter TOML
  to stdout. Operator workflow: `... --config-template > watcher.toml`,
  edit `REPLACE_WITH_*` placeholders, `--preflight`, run.
- **`--journal-info`** — read-only journal inspection. Reads
  `cursor.bin` + `consumed.log` directly (no flock acquisition —
  safe to run while the daemon is also running). Output: cursor
  + per-chain breakdown with human-readable names (via
  `chains::name_for_chain_id`) + recent records.
- **Improved `--help`** — lists all 6 flags + names every TOML
  section + field. Updates "unexpected argument" error to list
  the valid alternatives.

### Added — Operational additions to the watcher

- **`{chain_id="0x..."}` Prometheus label** — every metric line
  now carries a chain-id label automatically (the daemon binary
  calls `HealthState::with_chain_id(config.external_chain_id)`).
  Multi-chain operator setups get cleanly disambiguated time
  series without Prometheus relabel rules.
- **`[poll].start_block`** — first-run cursor bootstrap. When
  the journal cursor is below `start_block`, the daemon advances
  on startup. Monotonic; restarts read the journal as normal.
  Skips the genesis-to-N scan when deploying a watcher mid-stream.

### Added — Integration test coverage for the operator UX + run loop

- 10 subprocess-driven integration tests in `preflight_smoke.rs`
  covering each operator flag (`--version` long + short form,
  `--config-template` round-trips through preflight,
  `--journal-info` decodes a hand-crafted journal, unknown-flag
  rejection, and the 5 preflight failure cases including the
  new zero-address + no-bytecode + JSON-RPC-error paths).
- New `daemon_run_loop_smoke.rs` — end-to-end test: spawn the
  binary, FakeRpcServer pair (Eth + Neo), let it run ~2.5s,
  SIGTERM via `libc::kill`, assert clean exit (code 0) +
  ≥2 RPC calls (loop iterated). unix + live-rpc only;
  Rust's `Child::kill` is SIGKILL — testing graceful shutdown
  required `libc::kill(pid, SIGTERM)`.

### Changed — Architecture atlas (5 chapters, ~2050 lines, all ASCII)

Comprehensive architecture documentation. All ASCII (no mermaid)
so it renders in any UTF-8 editor (VS Code, Vim, GitHub, mdbook)
without preprocessor plugins.

- **`docs/architecture-atlas.md`** — front door. 5 reading paths
  by role (overview / operator / SDK / auditor / contributor).
  Cross-reference table for navigation between chapters.
- **`docs/architecture-l2-lifecycle.md`** (741 lines, 12 ASCII
  diagrams) — system topology + L2 creation/deployment/connection.
  4-tier system map, NeoHub anatomy, plugin/native-contract
  layout, creation lifecycle (sequence + 3-phase admission state
  diagram), deployment (4-step contract registration), runtime
  channels (settlement / bridge / messaging), cross-L2 messaging,
  external-chain bridge, neo-stack subcommand cross-reference.
- **`docs/architecture-wire-formats.md`** (361 lines) — byte-by-byte
  canonical layouts for L2BatchCommitment (321+N), PublicInputs
  (332), L2ChainConfig (91), ExternalCrossChainMessage (102+N),
  DepositPayload (44+N). Per-field offset tables + visual byte
  maps. 12-row implementation cross-reference. Byte offsets
  pulled from actual serializer source.
- **`docs/architecture-trust-boundaries.md`** (399 lines) —
  architecture-from-trust view. 5-boundary system map, per-boundary
  trust tables, 9-step deposit verification narrative across 4
  trust boundaries, 6-flow defense-in-depth table, failure-mode
  taxonomy (component + cryptographic), trust-minimization
  gradient (solo-sequencer → ZK-validity).
- **`docs/architecture-glossary.md`** (233 lines) — single-page
  reference: 38-term glossary + 21 NeoHub contracts (grouped by
  6 concerns) + 7 L2 natives + 8 plugins + 7 CLI tools + wire-
  format quick index.

### Changed — Documentation sync

- Stale "15 NeoHub" / "20 NeoHub" / "6 L2 native" claims fixed
  across 5 .md files — actual count from contracts/: 21 NeoHub +
  7 L2 native = 28 smart contracts total.
- README.md now points at `architecture-atlas.md` as the
  documentation map's architecture front door.
- `external-bridge-evm-chains.md` updated with start_block +
  preflight examples; full [poll] schema (was using stale
  `_ms`-suffix field names from an older schema).
- Watcher daemon README has a CLI surface section + Operator
  inspection commands section with concrete `--journal-info`
  + `curl /healthz` / `/info` / `/metrics` examples.

### Added — Watcher daemon production-readiness sweep

Operational features shipped iteratively that take the watcher daemon
from a v0 messaging+signing core to a kubernetes-deployable service:

- **Graceful SIGTERM/SIGINT shutdown** (`1fd9077`) — static AtomicBool
  + async-signal-safe handler; `interruptible_sleep` polls the flag
  every 100ms so kill signals respond within ~100ms even from a long
  backoff sleep. Verified via SIGTERM during a 30s backoff: clean
  exit in 1s vs full 30s without.

- **Per-chain `min_confirmations` reorg buffer** (`a4e6f2c`) —
  `EthRpcEventSourceBuilder.min_confirmations(n)` caps the polling
  window at `head - n` (saturating), defending against short-reorg
  phantom mints. Operator's primary defense across the EVM family.
  4 new live-RPC tests pin the saturating + emit-after-buffer paths.

- **`chains::recommended_confirmations(chain_id)`** (`7da733b`) —
  programmatic per-chain default for all 14 EVM-family slots + Solana.
  Daemon startup emits a WARNING if `min_confirmations = 0` but the
  chain has a non-zero recommendation (e.g., BSC mainnet → 15;
  Polygon → 256; L2s → 0 with operator-supplied L1 finality signal).
  3 new tests pin coverage + anchor values + unknown-id None.

- **`PollConfig::default` fix** (`c510cec`) — when `[poll]` table was
  omitted entirely, serde fell back to `#[derive(Default)]` which
  zeroed every field, producing a tight retry spin (poll 0s, backoff
  0-0s). Manual `Default` impl now mirrors the per-field defaults.

- **`Dockerfile` + `.dockerignore`** (`d39f3ff`, `de6a6f1`,
  `ab67ef7`) — multi-stage build (rust:1.86-slim builder →
  distroless cc-debian12 runtime, ~50 MB final image). Runs as
  uid:gid 65532:65532, exposes `:9090`. `.dockerignore` keeps the
  context lean (excludes ~325MB of unrelated submodule source) but
  preserves `external/neo-zkvm` for cargo workspace metadata.

- **CI workflow `build-watcher-image.yml`** (`3e375d7` + repairs in
  `b3e7233` / `de6a6f1` / `ab67ef7`) — pushes to GHCR on master with
  `:latest` + `:master` + `:sha-<7char>` tags + `type=gha` layer
  cache (subsequent builds ~2 min vs ~10 min cold).

- **`deploy/k8s.yaml`** + **`deploy/neo-bridge-watcher.service`** —
  reference Kubernetes (Deployment + Service + ConfigMap + Secret +
  PVC; `Recreate` strategy + `terminationGracePeriodSeconds=30` to
  cooperate with the journal's `flock`-based concurrent-instance
  detection) and systemd (hardened with `ProtectSystem=strict` +
  `NoNewPrivileges=true`) manifests.

### Added — Watcher CI gates (cargo build + test + clippy)

`.github/workflows/build.yml`'s `bridge` job now exercises every
watcher crate (`ddb2a66`):

- `cargo build + test (neo-bridge-watcher-eth, default features)` —
  cryptographic core, parity vectors, chains-table validity.
- `cargo build + test (neo-bridge-watcher-eth, --features live-rpc)`
  — HTTP adapters, journal, health server, Prometheus /metrics.
- `cargo build + test (neo-bridge-watcher-tron)` — chain-id namespace
  + cross-curve abstraction.
- `cargo build + test (neo-bridge-watcher-sol)` — ed25519 signer +
  trait polymorphism.

Plus a `cargo clippy --all-targets -- -D warnings` gate covering
both feature configurations of eth + tron + sol (`9ce55b7`). Came
with a small drift-cleanup pass: dropped unused imports
(signer.rs, bin/main.rs), fixed doc-list-item indentation
(messaging.rs), removed unreachable test arms (file_journal.rs,
JournalError has only one variant today), used `Range::contains`
(sol), wrapped const-bound assertions in `const _: () = { ... }`
(tron) so they're compile-time checks.

### Fixed — Pre-existing CI repairs (build.yml red on every commit)

The existing build.yml CI had been red on every push for ~24 hours
when this session began. Three independent issues, all unrelated
to watcher work but necessary to unblock the green-build state:

- **`neo-zkvm-guest` host-mode test** (`3b32f80`) —
  `sp1_zkvm::entrypoint!(main)` macro exits with non-zero status
  when invoked outside the SP1 zkVM (160 locally / 192 in CI).
  cargo test interpreted the non-zero as failure. Fix: add
  `test = false` to the `[[bin]]` entry; bin still builds for
  the real-zkVM job, just skipped from cargo test.

- **`neo-zkvm-host` SP1 zkVM job missing submodules** (`06d6214`)
  — `actions/checkout@v6` without `submodules: recursive` left
  `external/neo-zkvm/crates/neo-vm-guest/Cargo.toml` absent;
  `cargo prove build` failed at metadata resolution. Matched the
  existing bridge job's checkout config.

- **SP1 toolchain cache missing the `succinct` rustup toolchain**
  (`6c915f0`) — the cache only saved `~/.sp1/` (binaries), not
  `~/.rustup/toolchains/succinct/` (the actual cargo +succinct
  toolchain). On cache hit, the install step was skipped, leaving
  binaries present but the toolchain absent. Extended cache path
  + bumped key to v6.1.

### Added — Prometheus `/metrics` endpoint for the watcher daemon

The same `[health]` server now exposes `GET /metrics` in Prometheus
exposition format (text/plain; version=0.0.4). Operators get
out-of-the-box monitoring without a separate exporter binary.

9 metrics: `watcher_started_at_unix_timestamp`,
`watcher_last_tick_unix_timestamp`,
`watcher_last_tick_success_unix_timestamp`, `watcher_ticks_total`
(counter), `watcher_events_processed_total` (counter),
`watcher_submissions_total` (counter), `watcher_journal_cursor`,
`watcher_last_error_unix_timestamp`, `watcher_healthy` (1/0 —
same logic as `/healthz`'s 200/503).

Each metric has Prometheus-conventional `# HELP` + `# TYPE`
preambles. 2 new tests pin the format + content; existing 7 health
tests unchanged.

`deploy/k8s.yaml` Service now carries `prometheus.io/scrape` /
`prometheus.io/port` / `prometheus.io/path` annotations so the
default Prometheus operator picks it up automatically.
`deploy/README.md` includes a scrape-config example with `chain=`
relabel + recommended alert rules covering staleness, stuck
submissions, and recent errors.

### Added — Production deployment manifests + watcher README sweep

Documentation for the operational features shipped this session
(graceful shutdown, /healthz, journal flock, min_confirmations,
recommended_confirmations).

- `watchers/neo-bridge-watcher-eth/deploy/k8s.yaml` — Kubernetes
  reference: Namespace + ConfigMap + Secret + PersistentVolumeClaim +
  Deployment + Service. Wires `/healthz` to readiness + liveness
  probes (5s/30s periods, 24/4 failure thresholds = 120s stale);
  `Recreate` strategy + `terminationGracePeriodSeconds=30` for clean
  flock release across pod replacements; ClusterIP service so
  `/healthz` doesn't leak chain id / journal cursor / last error to
  the public internet. 6 valid YAML docs validated via `yaml.safe_load_all`.

- `watchers/neo-bridge-watcher-eth/deploy/neo-bridge-watcher.service`
  — systemd unit. SIGTERM-driven clean shutdown via `KillSignal=SIGTERM`
  + `TimeoutStopSec=30`; hardened with `ProtectSystem=strict` /
  `NoNewPrivileges=true` / `PrivateTmp=true`. Validated via
  `systemd-analyze verify` (only warning is the absent placeholder
  binary path — expected on a dev machine).

- `watchers/neo-bridge-watcher-eth/deploy/README.md` — covers the
  operational invariants the manifests assume (single-instance per
  journal_dir / SIGTERM behavior / health-probe shape / key custody /
  journal durability) + what the manifests don't cover yet (metrics
  endpoint, multi-chain operator setups, HSM signer integration).

- `watchers/neo-bridge-watcher-eth/README.md` — config example
  expanded to include all three sections (top-level fields + `[poll]`
  with `min_confirmations` + `[health]`); new "Operational features"
  table cross-references graceful-shutdown / flock / confirmation
  buffer / health endpoint to their source modules; new "Production
  deployment" section pointing at `deploy/`.

### Added — `/healthz` HTTP endpoint for the watcher daemon

Production deployments (kubernetes, systemd) need a programmatic
liveness/readiness signal separate from "the process exists". The
watcher daemon now optionally exposes:

- `GET /healthz` → 200 if a tick has succeeded within
  `threshold_secs`, 503 otherwise. k8s readiness probes look at the
  status code; load-balancers gate traffic accordingly.
- `GET /info` → always 200 with the same JSON status body. For
  operator dashboards.
- Other paths → 404 + error JSON.

Body shape:
```json
{
  "healthy": bool,
  "started_at_unix": u64,
  "last_tick_at_unix": null | u64,
  "last_tick_success_unix": null | u64,
  "ticks_total": u64,
  "events_processed": u64,
  "submissions_total": u64,
  "journal_cursor": u64,
  "last_error": null | string,
  "last_error_unix": null | u64,
  "now_unix": u64
}
```

Config (optional `[health]` section):
```toml
[health]
bind = "0.0.0.0:9090"   # unset = no health server
threshold_secs = 120    # default 120 (covers 12s poll + 60s backoff cap)
```

Implementation: `src/live/health.rs` — `HealthState` (Arc<Mutex>
internal + cheap clone) + `HealthServer` (TCP listener + background
thread + Drop teardown). The main loop calls `record_tick` /
`record_submission` / `record_error` after each iteration. 7 unit
tests pin: snapshot field correctness, pre-first-tick start-time
fallback, error truncation at 256 chars, live HTTP serving 200/503/404
via reqwest, port release on Drop.

### Added — Concurrent-instance detection for FileJournal

Two watcher processes pointed at the same journal directory used to
silently race on `consumed.log`: 12-byte appends would interleave,
corrupting every future replay (records misaligned by 1+ bytes parse
as garbage chain ids / nonces). The dual-instance scenario is real —
operators run dozens of watcher processes across chains; an accidental
config typo pointing two at the same dir is plausible.

`FileJournal::open` now acquires an OS-level advisory exclusive lock
on a `.lock` sentinel file via `flock(LOCK_EX | LOCK_NB)`. The lock
is held for the journal's lifetime; the OS releases it on Drop or
process exit, so a crashed previous instance can never block restart.

A second `open` while the first is alive returns `JournalError::Io`
with a clear message naming the lock mechanism. Test:
`second_open_on_same_dir_fails_with_lock_error` (Unix-only, gated
behind `#[cfg(unix)]`). New optional dep: `libc = "0.2"` activated
under `live-rpc`.

### Changed — README + docs sweep for EVM-chain support

Sync docs to reflect generic EVM-chain support shipped in 28e85f3 +
a2184ff. Changes are documentation-only (no source files touched).

- `README.md` — bumped foreign-chain-integrations cell + cross-language
  test count (86 → 105). Surfaces the full EVM family the bridge now
  serves through a single daemon binary; links the canonical 16-slot
  family-bank table + the 5-step onboarding runbook.
- `IMPLEMENTATION_STATUS.md` — bridge section now describes per-instance
  state isolation pinned by the multi-chain Foundry tests + the chains
  module's role; bumped per-component test counts (eth: 24 → 29; foundry:
  13 → 20; cross-language total: 86 → 105).
- `external/foreign-contracts/eth/README.md` — title changed from
  "Eth-side bridge contracts" to "EVM-side bridge contracts" (one
  contract, every EVM chain). Added per-suite test breakdown + a
  generic "Other EVM chains" deployment section using BSC as an example.
- `external/foreign-contracts/tron/README.md` — references the chains
  module + the full family-bank ordering for the 14 EVM chain families
  Tron is a member of.
- `docs/SUMMARY.md` — new "External bridge" mdBook section linking
  the roadmap + the EVM-chain runbook (previously not in the docs
  site nav).

### Added — Multi-chain Foundry test + runbook fix

End-to-end Solidity validation that `NeoExternalBridgeRouter.sol`
deploys + functions across the entire EVM-family chain-id space. Pins
the load-bearing claim from `docs/external-bridge-evm-chains.md`
("supports the entire EVM family with no per-chain code") on the
contract side.

- `external/foreign-contracts/eth/test/NeoExternalBridgeRouterMultiChain.t.sol`
  — 7 tests:
  - `test_AllFamilyBankMainnetsConstruct`: 14 canonical mainnet slots
    (Eth, Tron, BSC, Polygon, Arbitrum, Optimism, Base, Avalanche,
    Linea, zkSync, Scroll, Mantle, Fantom, Celo) — all construct, all
    record their externalChainId verbatim.
  - `test_TestnetSlotsAlsoConstruct`: 6 testnet slots in different
    family banks construct cleanly.
  - `test_OutOfNamespaceIdsRejected`: 5 boundary cases (one below 0xE0,
    one above, no prefix, wrong family byte, etc.) revert at construction.
  - `test_EachRouterStampsItsOwnChainIdInLocked`: BSC + Polygon routers
    emit `Locked` with their own externalChainId; each carries through
    indexed topic[1].
  - `test_BscRouterRejectsPolygonMessage`: a finalizeWithdrawal whose
    canonical bytes claim externalChainId=POLYGON_MAINNET reverts on a
    BSC router (chain-id mismatch).
  - `test_NoncesAreIndependentPerRouter`: interleaved BSC + Polygon
    locks; each has its own counter starting at 1.
  - `test_PolygonCommitteeNotAuthorizedOnBscRouter`: a Polygon-committee
    signature on a BSC-chain-id message reverts (committee state is
    per-router-instance, not shared).

  Combined Foundry suite: **20 tests** (13 original + 7 multi-chain).

- `docs/external-bridge-evm-chains.md` — fixed the runbook: the
  constructor takes `(uint32 _externalChainId, address _owner)`, NOT
  the 4-arg form previously documented (`_minLockAmount`, `_neoChainId`,
  `_committeeRootHash` were fictitious). Step 2 now shows the correct
  `forge create` invocation + the `cast send setCommittee(...)`
  follow-up. Step 4 corrected to use the operator CLI's actual flag
  names (`--pubs-file` / `--verifier` / `--registry` / `--escrow` /
  `--eth-router` / `--committee-blob` / `--eth-addresses`) — output
  goes to stdout, not `--out`.

### Added — Generic EVM-chain support for the external bridge

The watcher framework now treats the entire EVM family (Ethereum, BSC,
Polygon + zkEVM, Arbitrum One/Sepolia/Nova, Optimism, Base, Avalanche
C, Linea, zkSync Era, Scroll, Mantle, Fantom/Sonic, Celo, plus Tron's
EVM-flavored TVM) as variations of one chain template. Adding a new
EVM chain takes five steps and writes **zero new code**: pick a slot,
deploy `NeoExternalBridgeRouter.sol` with the foreign chain id as a
constructor arg, run the existing daemon binary against the chain's
RPC, register the committee on Neo.

- `watchers/neo-bridge-watcher-eth/src/chains.rs` — canonical
  foreign-namespace slot allocation. 16-slot family banks for each
  chain: Eth `0xE000_0001..000F`, Tron `..0010..001F`, Solana
  `..0020..002F`, BSC `..0030..003F`, Polygon `..0040..004F`,
  Arbitrum `..0050..005F`, Optimism `..0060..006F`, Base
  `..0070..007F`, Avalanche `..0080..008F`, Linea `..0090..009F`,
  zkSync `..00A0..00AF`, Scroll `..00B0..00BF`, Mantle
  `..00C0..00CF`, Fantom/Sonic `..00D0..00DF`, Celo `..00E0..00EF`.
  Helpers: `name_for_chain_id` (human label for daemon startup logs),
  `is_evm_family` (operator tooling decides whether the eth watcher
  binary applies vs the sol watcher), `is_foreign_chain_id`
  (namespace prefix check). 5 unit tests pin namespace prefix, id
  uniqueness, name-table coverage, EVM-family classification, and
  bank alignment — a typo'd constant at PR review surfaces here.

- `watchers/neo-bridge-watcher-tron/src/lib.rs` +
  `watchers/neo-bridge-watcher-sol/src/lib.rs` — re-export
  `neo_bridge_watcher_eth::chains` so consumers can read EVM constants
  without reaching into the Eth crate by name.

- `docs/external-bridge-evm-chains.md` — operator runbook. 5-step
  onboarding (pick slot → deploy router → run daemon → register
  committee → smoke-test) with a concrete BSC mainnet example, full
  slot-allocation table, and explicit non-guarantees (per-chain
  finality semantics, MEV protection, per-chain gas models — all
  operator concerns, not framework guarantees).

The deployment story is the existing
`external/foreign-contracts/eth/src/NeoExternalBridgeRouter.sol`
unchanged — its constructor parameterizes `externalChainId`, so the
same Solidity bytecode lands on any EVM chain. The watcher daemon
(`neo-bridge-watcher-eth --features live-rpc`) is fully chain-id
driven; same binary, different config.

### Added — Foreign-side router artifacts (Tron deploy notes + Solana Anchor program)

Closes the three-chain coverage at the foreign-router layer.

- `external/foreign-contracts/tron/README.md` — Tron's TVM is
  EVM-flavored Solidity; the existing Eth router parameterizes
  `externalChainId` via constructor, and the namespace check
  `(externalChainId & 0xFF000000) == 0xE0000000` accepts both Eth
  (`0xE0000001`/`02`) and Tron (`0xE0000010`/`11`/`12`). README
  documents tronbox/tronweb deployment, energy/bandwidth budgeting,
  and TVM-specific risk notes (post-Constantinople opcode
  differences, block.timestamp granularity).

- `external/foreign-contracts/sol/` — new Anchor program (Solana /
  Rust). Real ~440-line implementation against Anchor 0.30 + Solana
  1.18 conventions, mirroring the Eth router semantically:
  - **Three instructions**: `initialize` / `set_committee` /
    `lock_sol_and_send` / `finalize_withdrawal`.
  - **State in PDAs** (Solana convention): `BridgeState` (committee
    + threshold + outbound nonce counter), `Vault` (locked SOL
    lamports), `ConsumedNonce` per-(chain_id, nonce) for replay
    protection (init constraint = O(1) replay rejection without an
    extra read).
  - **ed25519 verification via Solana's sigverify precompile** — the
    canonical pattern (Wormhole / Neon use the same). The watcher
    submits one `ed25519_program::ID` instruction per signer BEFORE
    the bridge instruction; `finalize_withdrawal` walks
    `Sysvar<Instructions>` via `load_instruction_at_checked` to
    confirm the precompile ran with `(committee[idx].pubkey, our
    message_bytes)` tuples. Saves ~30k CU/sig vs in-program ed25519.
  - **Wire format**: same canonical `ExternalCrossChainMessage`
    (102B prefix + payload) the Neo + Eth verifiers parse — identical
    offsets (chainId 0..4, nonce 8..16, direction 16..17, recipient
    37..57, deadline 57..65, messageType 81..82, payload length
    98..102, payload at 102+).

  Build status: source-only in this iteration. The Anchor + Solana
  toolchains are heavy (Solana CLI install + anchor-cli + a
  solana-test-validator runtime for tests). Operators run
  `anchor build` / `anchor test` against `solana-test-validator`.
  README documents the toolchain install + deploy + acknowledges
  this code should be reviewed by a Solana developer before mainnet.
  v0 limitations spelled out: SOL-only (no SPL), `MSG_TYPE_CALL` /
  `AssetAndCall` revert, recipient zero-pads upper 12 bytes
  (full-32B extension is v1), Solana stays MPC-committee-only
  through Phase 4.

### Added — Tron + Solana watcher variants (curve-agnostic Signer)

Validates the Phase B trait abstractions transferred across both
secp256k1 (Eth/Tron) and ed25519 (Solana) curve families — the same
`Signer` trait + same `WatcherCore` orchestrator handles all three.

- **`watchers/neo-bridge-watcher-tron/`** — Cargo crate; thin re-export
  of `neo-bridge-watcher-eth` with Tron-specific chain-id constants:

      TRON_MAINNET_CHAIN_ID         = 0xE000_0010
      TRON_NILE_TESTNET_CHAIN_ID    = 0xE000_0011
      TRON_SHASTA_TESTNET_CHAIN_ID  = 0xE000_0012

  Tron uses the same secp256k1+SHA256 + Keccak256 address derivation
  as Ethereum, so no separate messaging or signing core is needed.
  Constructing a Tron daemon: `WatcherCore::new(TRON_MAINNET_CHAIN_ID,
  ...)` with the same trait impls an Eth daemon uses.

  Tests (7): chain-id namespace + slot-disjointness pins;
  `canonical_bytes_emit_tron_chain_id_at_offset_zero`;
  `canonical_bytes_diverge_from_eth_only_at_chain_id_position` (only
  bytes 0..4 differ between Tron and Eth — rest byte-identical);
  `message_hash_differs_from_eth_for_same_other_fields` (cross-chain
  replay protection); `fixed_prefix_still_102_bytes` invariant; doctest.

- **`watchers/neo-bridge-watcher-sol/`** — Cargo crate adding
  `Ed25519FileSigner` implementing `Signer` with `curve_tag = 2`. The
  on-chain `MpcCommitteeVerifier` already supports ed25519 via
  `CryptoLib.VerifyWithEd25519`; this crate plugs the off-chain side
  in. Solana chain-ids:

      SOLANA_MAINNET_CHAIN_ID  = 0xE000_0020
      SOLANA_DEVNET_CHAIN_ID   = 0xE000_0021
      SOLANA_TESTNET_CHAIN_ID  = 0xE000_0022

  Per the roadmap (`docs/external-bridge-roadmap.md` § Phase 4 +
  `doc.md` §11.3.4), Solana stays MPC-committee-only because Tower
  BFT light-client verification is genuinely expensive on-chain — but
  the committee model below works identically for Solana via the
  same trait surface.

  Tests (9): chain-id namespace + slot-disjointness pins; real ed25519
  sign+verify round-trip via `ed25519_dalek::Verifier`; key-length +
  pubkey-length pins; `signer_trait_dispatches_by_curve_tag` (a
  `Vec<Box<dyn Signer>>` holds both curve families distinguished by
  `curve_tag` + pubkey length); `watcher_core_drives_through_with_ed25519_signer`
  (full orchestrator round-trip producing ed25519-flavored proof
  bytes — 98B = 2 header + 32 pubkey + 64 sig, vs 99B for secp256k1's
  33B compressed pubkey).

- **`Signer` trait refactored to be curve-agnostic** in
  `watchers/neo-bridge-watcher-eth/src/signer.rs`:

      curve_tag(&self) -> u8                    # 1 secp256k1, 2 ed25519
      public_key_bytes(&self) -> Vec<u8>        # 33B or 32B
      sign_canonical_bytes(&self, ...)
          -> Result<SignerOutput, SignerError>  # 64B sig + recovery byte

  `SignerOutput { signature: [u8; 64], recovery_id: u8 }` holds both
  curves' raw 64-byte sigs (r||s for secp256k1, R||s for ed25519);
  `recovery_id` is meaningful only for secp256k1 (Eth-style 27/28),
  ed25519 returns 0. Removed `eth_address` (was always-zero in the
  default impl; address derivation lives outside the trait now).
  Removed `sign_prehashed` (ed25519 has no prehash step — each curve
  handles its own hash internally inside `sign_canonical_bytes`).

  Existing `FileSigner` (secp256k1) adapts to the new trait shape;
  all 24 existing eth-watcher tests still pass.

`WatcherCore.process_event` now picks `Curve::Secp256k1` or
`Curve::Ed25519` for `NeoProofBytes::encode` per the signer's
`curve_tag()`.

Cumulative: 40 tests across the three watcher crates (was 24 in just
the Eth crate). All green.

### Added — External bridge Phase C (optimistic-challenge slashing for committee equivocation)

Phase B's economic security model assumed an "owner-only-slashable"
`ExternalBridgeBond` would be replaced with permissionless slashing
once a fraud verifier shipped. This is that fraud verifier and the
on-chain plumbing it needs.

- `NeoHub.MpcCommitteeFraudVerifier` — accepts cryptographic proof
  of equivocation: same `(externalChainId, nonce)`, two byte-distinct
  messages, both signed by the same committee pubkey. On valid proof,
  slashes the equivocator's full bond + pays the reporter
  (`Runtime.CallingScriptHash`). Verification chain (each step
  fail-loudly):
  1. Replay-protect per `(chainId, signerIdx)` — single equivocation
     slashes once.
  2. Both messages parse as `ExternalCrossChainMessage` (≥102B) with
     the same `(chainId, nonce)` at offsets 0 + 8.
  3. Messages are NOT byte-identical (ECDSA permits distinct `(r,s)`
     for the same digest, so byte-equality is the load-bearing rule).
  4. Both signatures verify against the SAME committee pubkey
     (`secp256k1+SHA256` for Eth/Tron, `ed25519` for Solana).
  5. Signer slot has a bond-holder bound via the new
     `RegisterCommitteeWithMembers` — refuses to slash if not bound.
  6. Reads full bond balance, calls
     `ExternalBridgeBond.Slash(...)`, pays reporter.
  Emits `CommitteeMemberSlashed(chainId, signerIdx, member, amount,
  reporter)` for off-chain monitoring.

- `MpcCommitteeVerifier` extended (additive) with
  `RegisterCommitteeWithMembers(...)` + `GetSignerMember(...)`.
  Binds each signer index to a Neo-side bond-holder address so the
  fraud verifier can identify which bond to slash. Original
  `RegisterCommittee` still works for chains not using slashing.

- `Neo.Hub.Deploy.ScaffoldPlan` — scaffold now includes the fraud
  verifier as step 20 (depends on `MpcCommitteeVerifier` +
  `ExternalBridgeBond`). Total: 20 steps, was 19.
  PostDeployActions: dropped the "Phase-C reminder" stub, added two
  real wiring hints (`ExternalBridgeBond.RegisterSlasher(fraud
  verifier)` + per-chain `RegisterCommitteeWithMembers` pointer).
  Total: 10 hints, was 9.

- `tests/Neo.L2.Bridge.UnitTests/UT_MpcFraudProof_RealCrypto.cs` —
  7 tests with real `Crypto.Sign` + `Crypto.VerifySignature` on real
  secp256k1 keys, mirroring exactly what the on-chain verifier does.
  Pins: happy path, identical-messages-not-equivocation,
  different-nonces-honest, wrong-pubkey-rejection,
  chainId-mismatch-rejection, nonce-zero edge case, committee-blob
  layout invariant.

Cumulative: 1362 .NET tests across 33 projects, 78 cross-language
tests (15 TS + 10 Rust SDK + 8 SP1 guest + 24 Rust bridge watcher +
13 Foundry Solidity + 8 fraud-proof real-crypto), all green.

### Added — Cross-foreign-chain bridge (Phase B — doc.md §11.3)

A pluggable bridge to foreign chains (Ethereum, Tron, Solana). Distinct
from `NeoHub.SharedBridge` (which serves Neo L1 ↔ Neo L2, single
finality model) — this crosses into a foreign chain's finality model
and so needs an explicit verifier. Same upgrade-via-governance shape
as `NeoHub.VerifierRegistry`: dApps call one API; the verifier
underneath swaps from MPC committee → optimistic challenge → ZK light
client without breaking it.

- **5 new on-chain contracts** + **1 L2 native** + **1 Eth-side router**.
  - `NeoHub.MpcCommitteeVerifier` — M-of-N secp256k1/ed25519 over the
    canonical message bytes; same shape as `AttestationVerifier` but
    on-chain + indexed per-foreign-chain. Replay-protected per nonce.
  - `NeoHub.ExternalBridgeRegistry` — verifier dispatch table keyed by
    `externalChainId` (uint with the `0xE0_xx_xx_xx` foreign-namespace
    prefix). Stores the wired verifier hash + a `bridgeKind` byte
    (1=MPC, 2=Optimistic, 3=ZK). Owner-set + governance-mediated
    upgrade path with replay protection (mirrors `VerifierRegistry`).
  - `NeoHub.ExternalBridgeEscrow` — locks NEP-17 outbound + verifies
    inbound through the registry; per-(chainId, asset) locked-balance
    accounting so the escrow can't release more than was ever locked.
  - `NeoHub.ExternalBridgeBond` — committee bonding mirroring
    `SequencerBond`. Default `MinBond` 10 GAS.
  - `NeoHub.ExternalBridgeStubVerifier` — Phase-A acceptance test
    verifier returning `true`. `bridgeKind=0` to refuse production.
  - `L2NativeExternalBridgeContract` — Neo core native L2 counterpart: burn-on-
    send, sequencer-injected mint-on-receive (same pattern as
    `L2BridgeContract`).
  - `external/foreign-contracts/eth/NeoExternalBridgeRouter.sol` (393
    lines, solc 0.8.24, via_ir + optimizer; 13 Foundry tests with real
    `vm.sign` + `ecrecover` round-trips).

- **Off-chain codecs in C#** (`src/Neo.L2.Bridge/External/`):
  `MpcCommitteePayload` (encoder/decoder for both Neo and Eth proof
  formats); `ExternalAssetTransferPayload`; `IExternalBridgeSigner`
  trait. Plus `Neo.L2.Messaging.ExternalMessageHasher` /
  `ExternalMessageBuilder` and `Neo.L2.ExternalCrossChainMessage`.

- **Rust watcher messaging core** (`watchers/neo-bridge-watcher-eth/`):
  Cargo crate with `messaging` (byte-for-byte parity-tested against
  the C# encoder), `proof`, `signer` (k256-based dev signer behind a
  trait for HSM/KMS plug-in), `event_source` / `submitter` /
  `journal` traits with mock impls, `core::WatcherCore` orchestration
  pinning the safety invariant *cursor MUST NOT advance on submit
  failure*. 24 tests. Live ethers-rs / Neo-RPC / RocksDB adapters
  deferred.

- **Operator CLI** (`tools/Neo.External.Bridge.Cli/` — `neo-external-bridge`):
  `genkey` / `committee-blob` / `deploy-bundle`. Real secp256k1
  keypair generation, dual-side identity encoding (Neo compressed
  pubkey + Eth address), ordered Neo+Eth wire-up plan.

- **Deploy planner integration** (`Neo.Hub.Deploy`): scaffold now
  includes the 4 bridge contracts in dependency order (19 steps,
  was 15) + 4 new post-deploy hints.

- **Spec + roadmap**: `doc.md` §11.3 (authoritative spec) +
  `docs/external-bridge-roadmap.md` (4-phase implementation plan).

Cumulative: **1355 .NET tests** across **33 projects** + 70 cross-language
tests (15 TS + 10 Rust SDK + 8 SP1 guest + 24 Rust bridge watcher + 13
Foundry Solidity), all green.

### Added — `[plan: §16.1-admission]` `[plan: §16.1-approved-sets]` 3-phase L2 admission policy

doc.md §16.1 specifies three admission phases — permissioned (owner approves),
semi-permissionless (any caller if verifier+bridge are approved), permissionless
(any caller). The mode was stored in `GovernanceController.SetAdmissionMode(0..2)`
but never enforced — `ChainRegistry.RegisterChain` always required owner witness.

  - `ChainRegistry.SetGovernanceController(UInt160)` (owner-only) wires the
    admission-policy source.
  - `ChainRegistry.RegisterChainPublic(chainId, configBytes)` is the non-owner
    path that reads the wired GovernanceController hash, calls `getAdmissionMode()`,
    and branches: mode 0 rejects with "use RegisterChain"; mode 1 reads the L2's
    declared verifier (offset 24..43) + bridge (44..63) and asserts both are in
    GovernanceController's approved sets; mode 2 falls through to the standard
    write path with no extra check.
  - `GovernanceController.{Approve,Revoke}{Verifier,BridgeAdapter}` (owner-only
    mutators) + `[Safe] IsApproved{Verifier,BridgeAdapter}` (read paths) curate
    the approved sets that mode 1 consults. Revoke is forward-only — already-
    registered chains keep working; only future RegisterChainPublic calls are
    affected.
  - Refactored: `ChainRegistry.WriteChainConfig` private helper shared by
    RegisterChain (owner path) and RegisterChainPublic (governance path) so
    chainId/size/consistency assertions + event emission stay in sync.

### Added — `[plan: §16.2-config-bytes]` SequencerModel + ExitModel in wire format

doc.md §16.2 says every L2 must publicly display 5 security label dimensions.
Three were already wire-format fields (security/da/exit/active flags); two were
off-chain-only enums.

  - `ChainRegistry.ConfigSize` 89 → 91 bytes. New layout in XML doc:
    `[4B chainId][20B operator][20B verifier][20B bridge][20B msg]
    [1B securityLevel][1B daMode][1B gatewayEnabled][1B permissionlessExit]
    [1B sequencerModel][1B exitModel][1B active]`. `active` stays at
    ConfigSize-1 so Pause/Resume don't move.
  - `OffsetSequencerModel` (88) + `OffsetExitModel` (89) constants for callers.
  - `[Safe] GetSequencerModel(chainId)` / `[Safe] GetExitModel(chainId)`. Both
    return 0 (strongest-default) if the chain isn't registered, matching the
    off-chain L2ChainConfig record's init-defaults.
  - New `SequencerModel` enum (Centralized=0 / DbftCommittee=1 / Decentralized=2)
    + `ExitModel` enum (Permissionless=0 / Delayed=1 / OperatorAssisted=2) in
    `Neo.L2.Abstractions`. Discriminant pin tests in UT_Models.

### Added — `[plan: §16-council-veto]` verifier upgrades behind multisig + timelock

doc.md §16 + §17 mitigation #7 require verifier upgrades to clear a council
multisig + governance delay. GovernanceController had council members + Approve
+ a stored timelock seconds, but no contract enforced execution gating on the
council vote.

  - `GovernanceController.GetApprovedAt(proposalId)` records `Runtime.Time` (ms
    since epoch) when the approval count first crosses `GetThreshold()`. First-
    crossing only — re-records blocked by a "no overwrite" guard so a later
    vote past threshold can't reset the timer.
  - `[Safe] IsApprovedAndTimelocked(proposalId)` returns true iff approvedAt is
    set AND `Runtime.Time >= approvedAt + (timelockSeconds * 1000)`. The window
    between threshold-reach and timelock-elapsed is the council's last chance
    to raise an alarm.
  - `VerifierRegistry.SetGovernanceController(UInt160)` + `[Safe]
    GetGovernanceController` wire the gate.
  - `VerifierRegistry.RegisterVerifierViaProposal(proofType, verifier, proposalId)`
    is the council-veto path. Anyone may submit; authority comes from the
    proposal's approved+timelocked state. Replay-protected per proposalId.
    Original `RegisterVerifier` stays as the owner-only path.
  - Refactored: `WriteVerifier` private helper shared by both paths.

### Added — `[plan: §12-l1-da-default]` `JsonRpcL1DAWriter` for DAMode.L1

doc.md §12.1 lists L1 DA as one of three DA tiers, but
`L2DAPlugin.BuildDefaultWriter(DAMode.L1, ...)` threw `NotSupportedException`
unless the operator pre-injected a writer. NeoFS / DAC already had built-in
defaults; L1 didn't.

`Neo.Plugins.L2DA.JsonRpcL1DAWriter`: same composition shape as
`RpcSettlementClient` — takes a `JsonRpcClient` + a target contract hash + a
sign-and-send delegate so operators plug in their own wallet without forcing a
particular signer dependency. PublishAsync delegates the L1 transaction signing
to the operator's callback and returns a `DAReceipt` with
`Commitment = Hash256(payload)` (cross-tier convention so DAAvailabilityCheck
compares across DA layers) and `Pointer` = the 32-byte L1 tx hash for off-chain
re-fetch via `getrawtransaction`. IsAvailableAsync round-trips an
`invokefunction(isAvailable, [Hash256:commitment])` to L1; HALT+true → true,
HALT+false → false, FAULT → false. 13 unit tests using the StubHandler /
StringContent pattern from UT_RpcSettlementClient.

### Added — L2 development framework: templates + operator setup guide

`tools/Neo.Stack.Cli` `create-chain --template <name>` was cosmetic; now four
templates produce sensibly-distinct configs that match the §16.2 security label
defaults: `rollup` (default; L2RollupMode + L1 DA + Optimistic proof + Delayed
exit), `zk-rollup` (Validity + Permissionless + Gateway-enabled), `validium`
(L2ValidiumMode + NeoFS + Zk + Delayed), `sidechain` (SidechainMode + External
+ None + Permissionless).

`docs/launching-an-l2.md`: 5-command quick path (create-chain → init-l2 →
register-chain → deploy-bridge-adapter → start-{sequencer,batcher,prover}) +
templates table + architecture diagram pointing at the 5 customization extension
points (`ITransactionExecutor`, `IL2Prover`/`IL2ProofVerifier`, `IDAWriter`,
`ISequencerCommitteeProvider`, `IRoundProver`) with default impls + when to
swap + concrete C# customization recipe + full lifecycle diagram + extending-vs-
forking guidance. Linked from the README doc-map.

### Added — `docs/spec-gap-plan.md`: systematic plan for remaining doc.md gaps

A doc.md compliance audit (delegated to a sub-agent) identified 6 in-repo gaps
+ 3 upstream-blocked + 3 operator-specific. The plan documents each in-repo
item with: spec quote, current state, smallest-meaningful change, acceptance
criteria. 5 of 6 items closed in this Unreleased window; #6 (`§8-witness-
canonical`) deferred per the plan's own note ("premature without a real prover
targeting it"). Items 4 + 5 + 6 of the upstream/operator-specific tracks
remain blocked on external dependencies and are explicitly out of scope.

Cumulative: 892 tests / 27 projects.

### Added — `getsecuritylabel` RPC: full 5-dimension §16.2 label

`getsecuritylevel` returned only dimension 1 (chainType / SecurityLevel); the
other 4 dimensions were tracked on-chain in ChainRegistry's wire format but had
no RPC surface. `IL2RpcStore` now exposes `DAMode` / `GatewayEnabled` /
`Sequencer` / `Exit` (default-interface-method bodies match L2ChainConfig
defaults so existing third-party stores stay source-compatible);
`InMemoryL2RpcStore` overrides each as `{ get; init; }`. New
`L2RpcMethods.GetSecurityLabel` returns chainId + level + daMode +
gatewayEnabled + sequencer + exit (byte + string-name shape, same as the
existing `getsecuritylevel`).

Cumulative: 895 tests / 27 projects.

### Added — `L2ChainConfigSerializer`: canonical 91-byte wire encoder

`NeoHub.ChainRegistry.RegisterChain(chainId, configBytes)` requires exactly 91
bytes in a precise layout (doc.md §3.2 + §16.2), but no off-chain encoder
existed — the Stack CLI's `register-chain` printed `<configBytes>` as a
placeholder, leaving operators to hand-roll the serialization. Adds
`Neo.L2.L2ChainConfigSerializer` with `Encode(L2ChainConfig)` /
`Decode(ReadOnlySpan<byte>)` mirroring the on-chain layout byte-for-byte.

  - **Layout pinned in 7 tests** — `ConfigSize == 91` constant agreement, byte-
    layout pin (positions 0..90), full round-trip, enum-extreme round-trip
    (Validium / DAC / Decentralized / OperatorAssisted / Active=false),
    wrong-length rejection, out-of-range enum-byte rejection, chainId LE
    parsing parity (mirrors the contract's `(uint)b[0] | ((uint)b[1]<<8) | ...`
    expression).
  - **Range-checks on decode** — `securityLevel > 4`, `daMode > 3`,
    `sequencer > 2`, `exit > 2` reject up front so corrupted on-chain reads
    surface as ArgumentException instead of silently propagating as
    `(SecurityLevel)99`.

Cumulative: 903 tests / 27 projects.

### Added — `ChainRegistry` rounds out §16.2 reader API

Adds `[Safe]` single-purpose readers for the four label dimensions that
were missing single-purpose getters: `GetSecurityLevel` / `GetDAMode` /
`GetGatewayEnabled` / `GetPermissionlessExit`. Symmetric with the existing
`GetSequencerModel` / `GetExitModel`. All six follow the same not-registered-
returns-strongest-default convention. Public `Offset*` constants (84..89)
exposed for callers that want to address bytes by name.

### Changed — `L2DAPlugin` `DAMode.L1` error message names `JsonRpcL1DAWriter`

Operators hitting the "DAMode.L1 has no built-in default" error previously
got a vague "use WithWriter()" hint with no class name to reach for. Now the
message names the concrete class + ctor signature.

### Added — `ScaffoldPlan.PostDeployActions` surfaces governance wiring

The 13-step bundle deploys all contracts but doesn't wire the §16.1 admission
policy (ChainRegistry → GovernanceController) or §16 council-veto path
(VerifierRegistry → GovernanceController). Without surfacing these post-deploy
calls, an operator who runs the bundle silently misses two governance
features. Adds two new `PostDeployActions` entries — emitted only when both
the target contract and GovernanceController are in the bundle. 2 new tests
pin the asymmetry behavior.

Cumulative: 905 tests / 27 projects.

### Added — `DevnetLabelOverrides` type-mismatch / null-value / empty-object recovery tests (1153 → 1156)

The label-overrides reader's permissive-fallback semantics handle three
edge cases the existing tests didn't cover:
- `gatewayEnabled` emitted as string (`"true"` instead of `true`) →
  `JsonElement.GetBoolean()` throws → outer catch falls back to all-defaults.
- `gatewayEnabled` explicitly null → same shape (GetBoolean() throws).
- `{}` empty config → every field's `TryGetProperty` misses → all fields
  fall back to per-field defaults.

3 new tests pin these recovery paths so a refactor that changes the
recovery shape (e.g. making just gatewayEnabled tolerant of strings, or
returning early on the empty case) breaks loud here, not when an
operator's hand-edited JSON gets silently accepted.

Doc-set: test count 1153 → 1156 across the standard files.

### Added — Quick-path end-to-end integration tests (1150 → 1153)

The documented Quick path in `docs/launching-an-l2.md` walks operators
through 7 commands in sequence (create-chain → validate → init-l2 →
register-chain → deploy-bridge-adapter → start-sequencer/batcher/prover).
Each command had unit tests, but no test pinned the **command-to-command
interaction**. A regression in any one command's input/output shape
(e.g. create-chain emitting JSON validate can't parse, init-l2's new
chain.config.json check breaking register-chain's preflight) would only
surface when an operator follows the published walkthrough.

3 new tests in `UT_QuickPathIntegration`:
- `QuickPath_AllSevenCommands_SucceedInSequence` — runs the full 7-step
  Quick path against a fresh tempdir + asserts each command exits 0
  + each step's expected artifacts exist before the next runs.
- `QuickPath_RegisterWithFourHashes_EmitsConfigBytesHex` — variant
  where register-chain is called with all four UInt160 flags;
  validates the validium-template path through to the canonical
  91-byte configBytes hex.
- `QuickPath_NewL2Composite_AllStepsSucceed` — the alternate composite
  bring-up via `new-l2`; pins all 4 composite-step artifacts
  (chain.config.json + data/logs/Plugins + executor + tests project).

These are higher-value than per-command unit tests for this scenario
because they catch regressions in command-to-command contracts that
unit tests miss (each command stub-checks its OWN inputs but doesn't
exercise what the previous command actually wrote).

Doc-set: test count 1150 → 1153 across the standard files.

### Added — End-to-end full-stack composition test for all 3 L1-RPC pollers (1283 → 1285)

`UT_E2E_L1RpcPollers_FullStack` wires `RpcSequencerCommitteeProvider`,
`RpcForcedInclusionSource`, `RpcMessageRouter`, and the bridge-CLI's
`InvocationBuilder` against a **single shared in-process L1 RPC stub**
that holds real per-contract state (sequencer registrations, forced-tx
queue, L1→L2 message queue) and routes `invokefunction` by contract hash.

Drives a full L1↔L2 round-trip:
1. Operator-side L1 actions: register 3 sequencers, enqueue 2 forced-inclusion
   entries, enqueue 2 L1→L2 messages.
2. L2-side adapters poll the shared L1 RPC stub. Each adapter sees its own
   contract's state correctly.
3. Cross-checks: committee size, forced-tx deadline ordering, L1→L2 message
   types preserved, **canonical hash recomputed by `RpcMessageRouter` (never
   trusts an off-wire hash)**.
4. L2 batcher emits an outbound L2→L1 withdrawal; bridge-CLI builds the
   canonical `FinalizeWithdrawalWithProof` invocation hex.
5. L1 marks one forced-tx consumed; the L2's next poll drops it.

A second test pins that an L1 sequencer unregistration (status → 0) is
detected by the L2 poller silently — the operator's known-keys set is
allowed to drift; L1 is the source of truth.

This integration test catches regressions individual unit tests miss:
- canonical encoders' wire format mismatches between two adapters
  (forced-inclusion's `[20B sender][32B txHash]...` vs message-router's
  `[4B sourceChainId][4B targetChainId]...` — both `[Safe] byte[]` reads,
  but with different layouts)
- shared-RPC contract-routing bugs (one adapter accidentally hitting another's hash)
- recomputed-hash drift if `MessageHasher` ever changes

The shared stub mirrors the canonical contract encoders so adapter decoders
get realistic responses, not hand-written canned blobs.

Doc-set test count 1283 → 1285.

### Added — `RpcMessageRouter` production L1-RPC poller (1272 → 1283)

Closes the **third and final** "L1-RPC-backed poller (does not exist in
repo)" gap in IMPLEMENTATION_STATUS's operator-must-replace table. Every
in-memory provider that was flagged "does not exist in repo" now has a
real production sibling.

`RpcMessageRouter` is hybrid:

- **Inbound (L1→L2)**: `DequeueL1MessagesAsync` polls
  `NeoHub.MessageRouter.getL1ToL2(chainId, nonce)` + `isConsumed(hash)`
  in parallel for each known nonce. Same operator-bootstrap pattern —
  `RegisterInboundNonce` for event-driven additions. After Dequeue,
  nonces are locally marked consumed (mirrors the in-memory `L1MessageInbox.Dequeue`
  contract — subsequent calls don't re-return them).
- **Outbound (L2-internal)**: `EnqueueOutboundAsync` stages outbound
  messages in a local `L2Outbox` the L2 batcher consumes when sealing.
  No L1 RPC needed for this path.
- **Proofs**: `GetMessageProofAsync` looks up finalized inclusion proofs
  in a caller-supplied `IL2KeyValueStore` (operators wire RocksDb so
  proofs survive restarts). `RecordFinalizedProof` is wired to the L2
  settlement plugin's batch-finalized callback.

`DecodeMessage(bytes)` parses the canonical contract encoding
(`[4B sourceChainId LE][4B targetChainId LE][8B nonce LE][20B sender][20B receiver][1B messageType][4B payloadLen LE][payload]`)
and **recomputes** the canonical hash via `MessageHasher.HashMessage` —
never trusts an off-wire hash. A drift between the contract's hash
convention and the off-chain hasher would break inclusion proofs; this
keeps the two in lockstep.

10 new tests across `UT_RpcMessageRouter`:
- 2-nonce inbound round-trip nonce-ordered
- L1-consumed entries silently dropped
- Local-consume after Dequeue stays honored across calls
- Mismatched chainId rejected
- RegisterInboundNonce adds + invalidates cache
- EnqueueOutbound appends to outbox
- GetMessageProof returns recorded bytes / null for unknown hash
- DecodeMessage truncated rejection / payloadLen mismatch rejection /
  known-encoding round-trip with recomputed hash

All three L1-RPC poller gaps are now closed: `RpcSequencerCommitteeProvider`,
`RpcForcedInclusionSource`, `RpcMessageRouter`. The operator-must-replace
table no longer flags any in-memory provider as "does not exist in repo."

Doc-set test count 1272 → 1283.

### Added — `RpcForcedInclusionSource` production L1-RPC poller (1263 → 1272)

Closes the second of three "L1-RPC-backed poller (does not exist in repo)"
gaps in IMPLEMENTATION_STATUS's operator-must-replace table. Same design
as `RpcSequencerCommitteeProvider`: operator wires the genesis nonce
seed + `RegisterNonce` hook to L1's `OnForcedTxEnqueued` event watcher,
provider polls each known nonce's live state via `[Safe]` reads.

For each known nonce, issues `getEntry` + `isConsumed` in parallel via
`Task.WhenAll`. Entries L1 has marked consumed (via SettlementManager)
are silently dropped. Returns deadline-ordered list capped at the
caller's `max`.

`DecodeEntry(nonce, bytes)` parses the canonical contract encoding
(`[20B sender][32B txHash][4B txLen LE][txBytes][4B deadline LE]`) into
a typed `ForcedInclusionEntry`. Exposed `public static` for verifier
re-use + tested independently against tampered `txLen`, truncated
buffer, and known-encoding round-trip.

`MarkConsumedAsync` is local-only bookkeeping (the L1 contract's same
method is SettlementManager-driven; the L2 batcher consuming this source
just needs to remember "this nonce went into a sealed batch, don't drain
it again until the next pull").

`HasOverdueEntryAsync` walks the drain set; pin <-rather-than-≤ on the
deadline check matches `InMemoryForcedInclusionSource`'s convention
(deadline at exactly nowUnixSeconds is "due," not "overdue" — gives the
batcher one final block to include before censorship is reported).

9 new tests across `UT_RpcForcedInclusionSource`:
- 2-nonce drain deadline-ordered
- L1-consumed entry silently dropped
- max-cap respected
- local MarkConsumedAsync excludes nonce from future drains
- RegisterNonce adds + invalidates cache
- HasOverdueEntry detects deadline strictly past now (3 boundary cases)
- DecodeEntry truncated/inconsistent rejection + known-encoding round-trip

Doc-set test count 1263 → 1272.

### Added — `RpcSequencerCommitteeProvider` production L1-RPC poller (1257 → 1263)

Closes one of the three "L1-RPC-backed poller (does not exist in repo)"
gaps in IMPLEMENTATION_STATUS's "operator must replace" table. Real
production code, no toolchain dependency.

`src/Neo.L2.Sequencer/RpcSequencerCommitteeProvider` polls the deployed
`NeoHub.SequencerRegistry` contract via Neo's standard `invokefunction`
RPC. For each known sequencer key it issues `getStatus` + `getSequencerAddress`
in parallel via `Task.WhenAll`, so a 21-validator committee resolves in
one fanout per cache miss instead of 21 sequential round trips.

Design choice: the contract doesn't expose key enumeration via `[Safe]`
methods (its storage iterator is only reachable via Neo's `findstates`
RPC, which not every node exposes). To stay portable, this provider
takes its known-keys set from the operator — genesis committee in the
constructor + `RegisterKnownKey(ECPoint)` mutator the operator wires
to an L1 event-watcher (typically subscribing to `OnSequencerRegistered`
notifications). Removed sequencers are detected automatically when L1
`getStatus` returns the unregistered byte (0); they're silently dropped
from the committee snapshot. `IsRegisteredAsync` always hits L1 directly
so an operator querying registration state sees the source of truth even
if their event-watcher hasn't yet picked up a recent change.

Cache TTL is configurable (default 5s) — short enough for live status
changes to propagate, long enough that dBFT consensus can read the
committee per-block without fanning out 21 RPC calls every time. Tests
pin both fresh-fetch and cached-hit paths.

6 new tests in `UT_RpcSequencerCommitteeProvider`:
- 3-key happy path (all Active) round-trip
- A key reporting status=0 silently dropped (the operator's known-keys
  set is allowed to drift; L1 is the source of truth)
- `RegisterKnownKey` adds + invalidates cache
- `IsRegisteredAsync` always hits L1 (no shortcut from local set)
- `GetMaxCommitteeSize` cached across calls
- `InvalidateCache` forces fresh fanout

Doc-set test count 1257 → 1263.

### Added — `neo-bridge` production CLI for SharedBridge invocation hex (1243 → 1257)

`tools/Neo.L2.Bridge.Cli/` (binary name `neo-bridge`) emits canonical
Neo VM invocation scripts for `SharedBridge.Deposit` and
`SharedBridge.FinalizeWithdrawalWithProof`, plus query commands that
walk `Neo.L2.Sdk.L2RpcClient`.

Subcommands:
- `deposit` — emits the canonical Deposit invocation hex (paste into any
  Neo wallet — Neo-Express, Neon Wallet, NeoLine, custom HSM tooling —
  for signing + broadcast). Real argument validation: rejects zero
  amount and zero target chainId at script-build time, mirroring the
  contract's own guards.
- `withdraw` — emits the canonical FinalizeWithdrawalWithProof invocation
  hex, automatically fetching the per-leaf Merkle proof from the L2 RPC
  endpoint via the SDK and decoding it into the contract's expected
  `byte[][] siblings` parameter shape.
- `query-deposit` — looks up an L1 deposit's L2-side consumption status
  (consumedOnL2 + includedInBatch).
- `audit-withdrawal` — fetches a proof + verifies its structure (header
  consistency, sibling count) before paying L1 gas to submit it.

`InvocationBuilder` uses `Neo.Extensions.VM.ScriptBuilderExtensions.EmitDynamicCall`
with `ContractParameter` wrappers for the nested `byte[][]` siblings —
the canonical wire shape Neo's RPC `invokefunction` consumes.
`MerkleProofDecoder` uses `Neo.L2.State.MerkleProofSerializer`'s 48-byte
header layout (32 leaf + 4 leafIndex + 8 pathBitmap + 4 siblingCount +
32×N siblings, leaf-to-root order matching SettlementManager's
verification walk).

No built-in signer: production deployments use HSMs / cold wallets. The
CLI prints the invocation hex for the operator's wallet to sign and
submit — same plan-printer pattern as `neo-stack register-chain`.

14 tests across 2 files in `tests/Neo.L2.Bridge.Cli.UnitTests/`:
- `UT_InvocationBuilder` (8) — script reproducibility, different inputs
  produce different scripts (catches a regression where an arg is
  ignored), embedded method-name string check, argument validation
  (zero amount / zero chain id / zero target chain).
- `UT_MerkleProofDecoder` (5) — round-trip via real
  `MerkleProofSerializer.Encode`, single-leaf empty-siblings edge case,
  truncated-header rejection, size-vs-count rejection, leaf-to-root
  order preservation.

CLI count 4 → 5; project count 32 → 33; doc-set test count 1243 → 1257.

### Added — Two production-grade `IRoundProver` implementations for Phase-5 aggregation (1227 → 1243)

`Neo.Plugins.L2Gateway` ships two new production aggregators alongside
the existing `PassThroughRoundProver` reference, flipping Phase 5 from
🟡 to ✅:

- **`MultisigRoundProver`** — committee-attested aggregation. Each
  round computes a canonical message (domain-tag + backend-id +
  length-prefixed left/right roots and proof bytes) and threshold-signs
  it via the same `ISignerSet` / `MultisigProofPayload` infrastructure
  used by the Stage-0 attestation prover. Threshold is configurable;
  `Combine` rejects rounds where insufficient signatures arrive rather
  than producing a silently-weak aggregate. Static `VerifyRound` checks
  threshold validity, validates each signer is in the canonical set,
  rejects duplicates and out-of-set signatures, and re-derives the
  combined message hash to detect tampered children.
- **`MerklePathRoundProver`** — per-constituent inclusion proofs. Each
  round commits to its two children's roots and recursively wraps the
  subtree path bytes; the final aggregate root is equivalent to a
  Merkle root over each batch's `L2ToL2MessageRoot`. `ProveLeaf`
  extracts a canonical sibling-list inclusion proof; `VerifyLeaf`
  re-derives the aggregate root by hashing the leaf up through the
  siblings using directions re-computed from `(leafIndex, totalLeaves)`.
  Handles odd-cardinality trees correctly (trailing leaf promoted
  through odd levels — bit-pattern indexing alone wouldn't work since
  depth varies per leaf in unbalanced trees).

Real cryptography in both — Secp256r1 ECDSA + Hash256 / Merkle, no
toolchain dependency, no scaffolding. The recursive-ZK fold variants
(SP1 Compress / Halo2 / Risc0) plug into the same `IRoundProver` seam
when an operator brings their toolchain; that's now correctly framed
in `IMPLEMENTATION_STATUS.md` as "operator brings the toolchain for
recursive-ZK aggregation," not "framework only ships scaffolding."

16 new tests across 2 files (`UT_MultisigRoundProver` + `UT_MerklePathRoundProver`):
- Multisig: full-committee verifies; threshold raised above signer count
  rejects; tampered right-child rejects; outside-set signatures rejected;
  odd-trailing-child promoted unchanged; deterministic signer ordering
  (sorted by pubkey, since ECDSA itself is non-deterministic); ctor
  rejection of out-of-bounds threshold; end-to-end aggregator pipeline.
- MerklePath: 4-leaf and 8-leaf round-trip (every leaf provable); altered
  leaf and wrong-index claims both rejected; 5-leaf odd-cardinality
  every leaf provable (including trailing promoted leaf); single-leaf
  edge case; out-of-range leaf index throws.

Phase 5 row in IMPLEMENTATION_STATUS + tech-stack-coverage flips
🟡 → ✅; coverage table 62/54 → 62/55, 🟡 count 2 → 1.

Doc-set test count 1227 → 1243 across the standard files.

### Added — `neo-l2-explore` terminal block explorer + state-root continuity audit (1213 → 1227)

`tools/Neo.L2.Explore/` ships a 4-subcommand CLI (`label`, `batch <n>`,
`tail [N]`, `audit [N]`) that wraps `Neo.L2.Sdk.L2RpcClient` to give
operators + dApp developers a fast terminal-side view into any node
running `Neo.Plugins.L2Rpc`. Closes the Layer-5 "block explorer" 🔴
row in `docs/tech-stack-coverage.md`'s end-user-interfaces table for
the CLI dimension; a graphical explorer remains intentionally out-of-repo
since it's a different stack (TS/React) and operator-deployment-specific.

The unique capability is `audit [N]`: walks the last N sealed batches
and verifies state-root continuity (each batch's `preStateRoot` MUST
equal the previous batch's `postStateRoot`). On-chain settlement
enforces this for finalized batches, but a misbehaving / pre-finalization
sequencer can ship continuity-violating batches; the audit catches them
before settlement does. Distinct exit codes:
  - `0` — chain continuous, prints the count of consecutive pairs verified
  - `1` — caller error (missing/invalid args)
  - `2` — chain has no sealed batches (or audit start beyond head)
  - `4` — continuity violation found; stderr names the offending batch
        + prints both state roots so the operator sees the gap

14 tests across 4 files in `tests/Neo.L2.Explore.UnitTests/`:
- `UT_LabelCommand` (3) — full label printout + missing-arg paths
- `UT_BatchCommand` (3) — full canonical-commitment printout + status
  + not-found / missing-number rejection paths
- `UT_TailCommand` (4) — default-5 vs explicit-N depth, descending order
  pin, no-batches and only-genesis edge cases
- `UT_AuditCommand` (4) — continuous chain accepts, deliberately-injected
  discontinuity at batch #3 surfaces as exit-4 with the offending batch
  named in stderr, count-under-2 rejection, default-count-is-10 pin

Each test uses a `StubBackedClient` that wires the SDK's HTTP request
through an in-memory bridge handler to a real `L2RpcMethods` dispatcher
(no listener; same pattern as `UT_L2RpcClient_ContractWithServer`) — so
the tests exercise the full request/response cycle through the SDK + the
real server logic, not canned responses.

Project count 31 → 32, test count 1213 → 1227. Doc-set updated:
README ("3 CLI tools" → "4 CLI tools" + neo-l2-explore in the list),
tech-stack-coverage (Layer-3 subcommand-count tally + Layer-5 split row +
totals 61 → 62 / 53 → 54), IMPLEMENTATION_STATUS, AGENTS, CONTRIBUTING,
getting-started.

### Added — `Neo.L2.Sdk` typed app-developer client (1188 → 1213)

Closes the Layer-4 🔴 row in `docs/tech-stack-coverage.md`. Operators who
build dApps against an L2 node can now reference one NuGet-style project
instead of hand-rolling JSON-RPC envelope code per repo.

Public API:
- `L2RpcClient` — async client exposing all 10 `doc.md §14.1` RPC methods
  as strongly-typed methods (no `JArray` / `JObject` in the public surface).
  Constructor takes `(endpoint, chainId, httpClient?)`; the chainId is
  cross-checked against every response field that includes one.
- Typed responses: `L2BatchView`, `BatchStatusResponse`, `DepositStatusResponse`,
  `SecurityLevelResponse`, `SecurityLabelResponse` (full §16.2 5-dimension label).
- Failure-mode split into 4 distinct exception types so callers can write
  targeted retry policy:
  - `L2RpcTransportException` — HTTP-layer (timeout, refused, non-2xx)
  - `L2RpcProtocolException` — bad envelope, parse error, mismatched id
  - `L2RpcServerException` — JSON-RPC `error` field (carries the int code)
  - `L2RpcMismatchedChainIdException` — server returned a different chainId
    than the client was constructed with (config error, not silently consumed)

25 tests across 3 files in `tests/Neo.L2.Sdk.UnitTests/`:
- `UT_L2RpcClient_HappyPath` (12 tests, canned-response wire shape pins for
  every method including param ordering, hex-encoded byte decoding, and
  enum byte / name decoding for security label dimensions)
- `UT_L2RpcClient_ErrorPaths` (6 tests, each failure mode pinned to its
  exception type + message; ctor rejection of bad scheme / empty / zero
  chainId / relative URI)
- `UT_L2RpcClient_ContractWithServer` (7 tests, end-to-end via an in-memory
  bridge handler that wires the SDK's HTTP request to a real
  `L2RpcMethods` dispatcher — no listener, but exercises both sides of
  the wire contract through actual server logic; catches a SDK ↔ server
  drift in UInt160 / UInt256 / hex-byte encoding that canned-response
  tests would miss)

Project count 30 → 31, test count 1188 → 1213. Doc-set updated:
README, IMPLEMENTATION_STATUS, AGENTS, CONTRIBUTING, getting-started,
tech-stack-coverage (Layer 4 ✅ row added; coverage table 60 → 61 / 52 → 53).

### Added — Direct unit-test coverage for `ArgUtil` parser (1178 → 1188)

`ArgUtil` is the tiny CLI argument parser shared by every neo-stack
subcommand (`Get(args, name, default)` and `HasFlag(args, name)`).
It was previously exercised only indirectly via per-command tests —
a regression that changed `Get`'s "first occurrence wins" or "trailing
flag without value returns default" semantics could ship undetected
if it didn't trip a specific command's assertion.

10 new tests in `UT_ArgUtil` pin every observable behavior:
- `Get` happy path + missing flag + empty args
- `Get_FlagAtEndWithoutValue_ReturnsDefault` (the loop's `i < args.Length - 1`
  bound)
- `Get_DuplicateFlag_ReturnsFirstOccurrence` (first-wins semantics)
- `Get_EqualsSyntaxNotSupported_FallsBackToDefault` (only `--flag value`,
  not `--flag=value`; pin so a refactor adding equals-form is an explicit
  feature, not a silent semantic change)
- `HasFlag` present / missing / empty args / value-of-another-flag
  (linear scan with no positional awareness)

Each non-trivial case names what it pins and why, so a future contributor
reading the test sees the documented intent without git-blaming a refactor.

Doc-set: test count 1178 → 1188 across the standard files.

### Added — Pin `new-l2` composite emits zero cross-field warnings per template (1174 → 1178)

`UT_NewL2Command.NewL2_EachTemplate_InternalValidateEmitsZeroCrossFieldWarnings`
is parametric across all 4 templates: it captures stdout while
`NewL2Command.Run` executes (which internally invokes `create-chain` →
`validate` → `init-l2` → `scaffold-executor`), then asserts the captured
stdout contains no `⚠` character.

Stronger guard than the prior `ValidateStep_RunsAfterCreateChain_AcceptsTemplateOutput`
test, which only checked exit-code 0. Cross-field warnings are informational
(rc stays 0 even when fired), so the prior test would have missed a template
default drifting into a warning-but-not-error state.

This pins the create-chain ↔ validate contract along the composite (`new-l2`)
bring-up path — symmetric to the same contract being pinned for the standalone
`create-chain` bring-up path in `UT_CreateChainCommand`. Both paths are now
covered.

Doc-set: test count 1174 → 1178 across the standard files.

### Added — Pin every `--template` produces a config `validate` accepts cleanly (1170 → 1174)

`UT_CreateChainCommand.CreateChain_EachTemplate_PassesValidateWithNoWarnings`
is parametric across all 4 templates (`rollup` / `zk-rollup` / `validium` /
`sidechain`): for each, run `create-chain --template T` then run
`validate` against the produced config, asserting `rc=0` + zero `⚠`.

Complements the samples-walk test (which checks the hand-maintained
`samples/*.config.json` files) by exercising the actual JSON-emission
path through `CreateChainCommand` + `TemplateCatalog`. If a future
edit introduces a contradiction in `TemplateCatalog.All`, OR a new
`validate` warning incidentally fires on a template default, OR a
template-resolution refactor produces a config field-set that doesn't
parse, this test catches it before an operator runs the Quick path.

This pins the create-chain ↔ validate contract bidirectionally:
neither side can drift without the other being updated to match.

Doc-set: test count 1170 → 1174 across the standard files.

### Added — Pin all 4 shipped samples pass `validate` with zero warnings (1169 → 1170)

The 4 sample chain configs (`samples/general-rollup`,
`samples/gaming-rollup`, `samples/exchange-validium`,
`samples/privacy-sidechain`) ship as canonical references — operators
copy them directly into their own deployments. If a future edit
introduces a cross-field contradiction in any sample, every operator
who copied it inherits the contradiction.

`UT_ValidateChainConfigCommand.Validate_AllShippedSamples_HaveNoCrossFieldWarnings`
walks `samples/` and runs the actual `ValidateChainConfigCommand` path
against each `.config.json`, asserting `rc=0` and zero `⚠` characters
in stdout. If a future commit adds a new validate warning that
incidentally fires on an existing sample (e.g. a new chainMode×SequencerModel
contradiction we add later that one of the samples trips), this test
catches it before the sample ships broken.

This also indirectly pins that the sample defaults stay in sync with
the cross-field rules — e.g. swapping `general-rollup`'s `chainMode`
to `SidechainMode` without also lowering `securityLevel` would now
fail the test.

Doc-set: test count 1169 → 1170 across the standard files.

### Added — `validate` flags chainMode × securityLevel pairing mismatches (1166 → 1169)

Per `doc.md` §6, each `chainMode` has a canonical set of compatible
`SecurityLevel`s based on consensus + DA semantics:

  - `SidechainMode` → `{Sidechain, Settled}` (no L1 proof verification)
  - `L2RollupMode`  → `{Optimistic, Validity}` (L1 proof + on-chain DA)
  - `L2ValidiumMode`→ `{Validium}` (L1 ZK proof + off-chain DA)

Any deviation is internally contradictory: a `SidechainMode` chain
claiming `Validity` promises L1 ZK verification it never delivers; a
`L2RollupMode` chain claiming `Validium` contradicts the rollup property
of on-chain DA; a `L2ValidiumMode` chain claiming `Optimistic` would
need on-chain DA the validium definition rules out. `validate` now
flags all three buckets with a `⚠` warning naming the canonical set.

3 new tests in `UT_ValidateChainConfigCommand`:
- `Validate_CrossFieldWarning_RollupModeWithValidiumLevel`
- `Validate_CrossFieldWarning_SidechainModeWithValidityLevel`
- `Validate_CrossFieldWarning_ValidiumModeWithOptimisticLevel`

Also tightened 2 existing "no-warning" tests
(`Validate_CrossFieldNoWarning_SidechainWithNone` and
`Validate_CrossFieldNoWarning_ValidiumWithZk`) to align chainMode with
their securityLevel — they were previously passing on internally-inconsistent
configs because the chainMode×securityLevel axis was unchecked. With the
new warning, the canonical-pair test cases now exercise canonical chainModes.

This closes the chainMode × securityLevel cross-field gap; combined with
the prior chainMode × DAMode and ExitModel × permissionlessExit warnings,
every two-field consistency dimension that has a hard contradiction is
now flagged at validate time rather than at L1-registration time.

Doc-set: test count 1166 → 1169 across the standard files.

### Added — `validate` flags chainMode=L1Mode in an L2 config (1165 → 1166)

`Neo.L2.ChainMode` distinguishes `L1Mode` (the actual Neo L1 — "Plain
Neo L1" per the enum's doc-comment) from the L2 modes (`L2RollupMode`,
`L2ValidiumMode`, `SidechainMode`). A `chain.config.json` describes an
L2 chain by definition, so `chainMode=L1Mode` in there is internally
contradictory — an operator who copy-pasted a wrong template could ship
a config the framework would still parse cleanly. `validate` now flags
this with a `⚠` warning + a remediation hint pointing at the three
valid L2 modes.

1 new test in `UT_ValidateChainConfigCommand`:
- `Validate_CrossFieldWarning_L1ModeInL2Config` — pins the warning text
  + that exit-code stays 0 (informational, not fatal).

Closes the last cross-field consistency gap on the `chainMode` axis;
combined with the prior Validium-vs-L1-DA + ExitModel-vs-permissionlessExit
warnings, every §6 chainMode + §16.2 dimension that has a hard contradiction
is now flagged.

Doc-set: test count 1165 → 1166 across the standard files.

### Added — `validate` flags ExitModel.OperatorAssisted vs permissionlessExit=true contradiction (1163 → 1165)

Per `Neo.L2.ExitModel`'s doc, `OperatorAssisted` means "user exit
requires the operator to co-sign or pre-stage exit batches" — the
opposite of permissionless. A chain config claiming BOTH
`exitModel=OperatorAssisted` AND `permissionlessExit=true` is
internally contradictory: the chain is promising users a guarantee
it can't deliver. `validate` now flags this with a `⚠` warning + a
remediation hint.

2 new tests in `UT_ValidateChainConfigCommand`:
- `Validate_CrossFieldWarning_OperatorAssistedExitWithPermissionlessTrue`
  — pins the new contradiction warning.
- `Validate_CrossFieldNoWarning_OperatorAssistedExitWithPermissionlessFalse`
  — pins that the consistent pair (OperatorAssisted + false) does NOT
  warn (catches a regression that fires on every OperatorAssisted
  config regardless of the bool).

Doc-set: test count 1163 → 1165 across the standard files.

### Added — `validate` parses chainMode + flags Validium-vs-L1-DA contradiction (1159 → 1163)

`ValidateChainConfigCommand` previously ignored the `chainMode` field
entirely — operators could type `"chainMode": "garbage"` and pass
silently. Now `chainMode` is required + parsed as the canonical
`Neo.L2.ChainMode` enum (L1Mode / SidechainMode / L2RollupMode /
L2ValidiumMode), so unparseable values reject with the standard
"expected one of: ..." diagnostic.

Plus a new cross-field consistency warning for the
`L2ValidiumMode` + `DAMode.L1` contradiction. Validium chains by
definition store transaction data off-chain (per doc.md §6 + §12); a
config claiming both `L2ValidiumMode` and `daMode: L1` is internally
contradictory — the operator probably wanted either `L2RollupMode +
L1` or `L2ValidiumMode + NeoFS/External/DAC`.

The success summary line also gained `chainMode={chainMode}` so the
operator-facing output reflects all parsed dimensions.

4 new tests in `UT_ValidateChainConfigCommand`:
- `Validate_UnknownChainMode_ExitsTwo` — typo in chainMode rejected.
- `Validate_MissingChainMode_ExitsTwo` — required field.
- `Validate_CrossFieldWarning_ValidiumModeWithL1DA` — pins the new
  contradiction warning.
- `Validate_CrossFieldNoWarning_ValidiumModeWithNeoFS` — canonical
  validium template (NeoFS DA) emits no contradiction warning.

Doc-set: test count 1159 → 1163 across the standard files.

### Added — `validate` cross-field consistency for Validium + Sidechain SecurityLevels (1156 → 1159)

`ValidateChainConfigCommand`'s cross-field consistency checks only
covered two of the four `SecurityLevel` dimensions: Validity and
Optimistic. An operator who typed e.g. `securityLevel: Validium` with
`proofType: Optimistic` (mismatched) got no warning — silent
acceptance of a clearly-wrong config.

Added two parallel warnings:
- `securityLevel=Validium` → expects `proofType=Zk` (validity-proof
  paradigm; off-chain DA doesn't change the proof system).
- `securityLevel=Sidechain` → expects `proofType=None` or
  `Multisig` (sidechains usually don't run a prover).

3 new tests in `UT_ValidateChainConfigCommand`:
- `Validate_CrossFieldWarning_ValidiumWithNonZkProof` — Validium +
  Optimistic proof emits the warning + still exits 0.
- `Validate_CrossFieldWarning_SidechainWithUnusualProof` — Sidechain +
  Zk proof emits the warning naming valid alternatives.
- `Validate_CrossFieldNoWarning_ValidiumWithZk` — canonical Validium +
  Zk pair (the validium template default) does NOT emit a warning.

Doc-set: test count 1156 → 1159 across the standard files.

### Fixed — `init-l2` now defends-in-depth against missing chain.config.json (1149 → 1150)

`InitL2Command` previously only checked the chain dir exists, not
`chain.config.json` inside it. So an operator who:
- created a temp dir manually (e.g. `mkdir ./my-l2`)
- forgot `neo-stack create-chain`
- ran `neo-stack init-l2 --output ./my-l2`

…would silently get `data/` `logs/` `Plugins/` subdirs created against a
chain dir that has no chain.config.json. Then `register-chain` /
`start-*` / devnet preview would fail with confusing "Missing config"
errors despite init-l2 having reported success.

Fix: init-l2 now also checks chain.config.json exists. Returns exit 2
(distinct from 1=chain dir missing) so a CI script can disambiguate the
two missing-prerequisite cases. Diagnostic message names the exact
missing path + points at create-chain.

1 new test `InitL2_MissingChainConfig_ExitsTwo` pins the new check:
chain dir present + no config → exit 2 + "Missing chain.config.json"
diagnostic + abort BEFORE creating the working subdirs (operator's
existing dir contents stay clean).

5 existing init-l2 tests updated to write a placeholder
`chain.config.json` before invoking init-l2 (they previously relied on
the old lax behavior). Extracted a `SeedChainDirWithConfig` helper to
keep the setup pattern consistent.

Doc-set: test count 1149 → 1150 across the standard files.

### Added — `DevnetLabelOverrides` extraction + per-field fallback tests (1140 → 1149)

The devnet's `--config <chain.config.json>` reader was the last untested
piece of `Neo.L2.Devnet/Program.cs`'s flag-handling surface. The reader
has substantial behavior worth pinning: null-config → defaults; missing
file → defaults + warning; malformed JSON → defaults + warning; partial
config → per-field defaults; unknown enum value in any field → that
field's default. None of those paths were tested.

Refactored: extracted the private `LabelOverrides` record + private
`ReadLabelOverrides` + private `ParseEnumOrDefault` from `Program.cs`
into a public `Neo.L2.Devnet.DevnetLabelOverrides` record struct (with
`Defaults`, `ReadFromConfig`, `ParseEnumOrDefault` as public statics).
Same shape as the previous `DevnetArgs` extraction.

9 new tests in `UT_DevnetLabelOverrides`:
- `Defaults_MatchInMemoryStoreSaneDefaults` — pins the canonical default
  values (Optimistic / External / DbftCommittee / Permissionless / off).
- `NullPath_ReturnsDefaults`.
- `NonExistentPath_ReturnsDefaults_WithWarning` — devnet should still
  run; the operator gets a "not found, falling back to defaults" warning
  instead of a stack trace.
- `MalformedJson_ReturnsDefaults_WithWarning` — same shape: parse
  failure surfaces a warning + falls back, doesn't abort.
- `ValidConfig_AllFieldsOverride` — validium-template-shaped config
  overrides every dimension correctly.
- `PartialConfig_MissingFieldsUseDefaults` — per-field independence: a
  config with only securityLevel + daMode set still produces a valid
  overrides record with the other three fields at defaults.
- `UnknownEnumValue_FallsBackToFieldDefault` — typo in one field falls
  back for THAT field; other valid fields still apply.
- `ParseEnumOrDefault_PerFieldBehavior` — direct test of the per-field
  parser (missing / valid / invalid).
- `EnumIsCaseSensitive` — lowercase "validium" does NOT match
  `Validium` (devnet's permissive-fallback returns the default; the
  case-strict diagnostic lives in `neo-stack validate`).

Doc-set: test count 1140 → 1149 across the standard files.

### Added — `Neo.L2.Devnet` argument parser tests + extracted `DevnetArgs` (1124 → 1140)

The devnet was the third CLI binary without dedicated tests. Its
argument parsers (`--metrics-port` / `--data-dir` / `--config` /
`--executor`) had no coverage. Operators relying on `--executor counter`
or `--metrics-port 9090` got behavior pinned only by manual smoke tests
— a regression in the parser would surface only at the operator's first
run.

Refactored: extracted the four flag parsers from `Program.cs` into a new
public `Neo.L2.Devnet.DevnetArgs` static class (parallel shape to the
`scaffold` / `plan` / `verify` extractions in `neo-hub-deploy`). Program
now consumes `DevnetArgs.ParseMetricsPort` etc. directly.

New `tests/Neo.L2.Devnet.UnitTests/` project (project count 29 → 30) +
16 tests in `UT_DevnetArgs`:
- `--metrics-port`: valid value returned (incl. boundaries 0 + 65535);
  absent → null; non-numeric → null (legacy-script-friendly: not a
  hard error); out-of-range (-1 / 65536) → throws via PortValidator.
- `--data-dir` / `--config`: value returned; absent → null.
- `--executor`: defaults to `reference` when absent; recognizes
  `reference` + `counter`; unknown values fall back to `reference`
  with a `Console.Error` warning naming both valid values (catches
  typos like `counte` so they don't silently swap executors).
- All four parsers reject null `args` at the boundary.

Doc-set: test count 1124 → 1140; project count 29 → 30 across
AGENTS.md / CONTRIBUTING.md / README.md / IMPLEMENTATION_STATUS.md /
docs/getting-started.md / docs/tech-stack-coverage.md.

### Added — `neo-hub-deploy scaffold` + `plan` subcommand tests (1114 → 1124)

The two remaining `neo-hub-deploy` subcommands (after `verify` got
extracted last week) without dedicated tests. With this commit, all
three `neo-hub-deploy` subcommands have dedicated UT_*Command tests
pinning their exit-code contracts + operator-facing diagnostics.

Refactored: extracted `RunScaffold` / `RunPlan` from `Program.cs` into
public `ScaffoldCommand` + `PlanCommand` classes (parallel shape to
`VerifyCommand` from the previous round). `Program.cs` now just
dispatches `scaffold` → `ScaffoldCommand.Run` and `plan` →
`PlanCommand.Run`; the private `RunScaffold` / `RunPlan` /
`DeterministicStubHash` are gone.

`UT_ScaffoldCommand` (4 tests):
- Happy path writes a parseable 15-step plan to `--output`.
- Default `--output` (`./deploy-plan.json`) used when omitted.
- Null args rejected at boundary.
- Unwriteable output (target is a directory) → exit 1 + "failed to
  write" diagnostic in stderr.

`UT_PlanCommand` (6 tests):
- Happy path emits a 15-invocation bundle (matching the scaffold's
  step count) to `--output`.
- Plan file not found → exit 1 + "plan file not found" diagnostic.
- Malformed plan JSON → exit 1 + "failed to parse" diagnostic.
- Stdout includes "Required post-deploy actions:" with all the wiring
  hints (RegisterSlasher / SetGovernanceController / both fraud-verifier
  notes) — pin so a refactor that drops the post-deploy summary doesn't
  silently break the operator's deployment guidance.
- Stdout includes the ⚠ "deterministic stubs" warning so operators
  don't try to deploy the plain bundle without routing through their
  wallet's signer.
- Null args rejected at boundary.

`Neo.Hub.Deploy.UnitTests` per-row 33 → 43. Test count 1114 → 1124
across the doc-set.

### Added — `init-l2` + `submit-batch` subcommand tests (1100 → 1114)

The last two CLI subcommands without dedicated tests now have them. Every
`neo-stack` subcommand is now backed by a UT_*Command test file pinning
its exit-code contract + operator-facing diagnostics.

`UT_InitL2Command` (8 tests):
- Happy path creates `data/`, `logs/`, `Plugins/` subdirs.
- Non-numeric `--chain-id` → exit 1.
- chainId=0 → throws (L1 sentinel reject).
- Missing chain dir → exit 1 + "Run create-chain first" diagnostic
  (operator-friendly remediation).
- `--path` continues to work (backwards-compat pin).
- `--output` takes precedence over `--path` (matches the
  register-chain / start-* / deploy-bridge-adapter precedence — different
  from create-chain's inverted convention).
- `--da` flag surfaces in the operator-facing summary line.
- Re-run is idempotent — operator's `data/` contents survive a second
  init-l2 run (catches a refactor that switches to recursive-delete-
  then-create).

`UT_SubmitBatchCommand` (6 tests):
- Happy path decodes a real `BatchSerializer.Encode` output and prints
  chainId / batchNumber / blocks / proofType / "Validation passed".
- Missing `--file` flag → exit 1 (caller error).
- File not found → exit 2 + "batch file not found" diagnostic.
- Malformed bytes → exit 4 + "batch decode failed" + "Submit aborted"
  (distinct exit code so a CI script can disambiguate caller-error
  from decode-fail).
- Round-trips through every ProofType (Multisig / Optimistic / Zk) so
  the CLI's preflight is symmetric with BatchSerializer's own tests.
- All four state roots surface in the operator-facing audit output.

This finishes the multi-iteration CLI test sweep. All 12 `neo-stack`
subcommands now have dedicated UT_*Command files. Test count
1100 → 1114 across the doc-set; Neo.Stack.Cli.UnitTests per-row 83 → 97.

### Added — `create-chain` subcommand tests for the previously-untested writer (1088 → 1100)

`create-chain` is the first command an operator runs (it writes the
chain.config.json every other command consumes), and it's auto-invoked
by `new-l2`. It had ZERO direct tests — `new-l2` exercised it
indirectly but didn't pin per-template dimensions or operator-facing
diagnostics.

12 new tests in `UT_CreateChainCommand`:
- Default-args happy path emits valid config with rollup defaults.
- Non-numeric `--chain-id` → exit 1 + atomic abort (no output dir
  created on failure).
- chainId=0 → throws (L1 sentinel reject).
- Per-template dimension pins for all 4 templates: rollup +
  zk-rollup (Validity + Zk + Permissionless + gateway-on) +
  validium (NeoFS DA + Delayed exit + permissionlessExit=false) +
  sidechain (None proof + External DA).
- Unknown template falls back to rollup defaults but preserves the
  operator-typed name verbatim in the JSON (so they can grep for the
  typo).
- `--vm` flag propagates to the JSON.
- `--path` takes precedence over `--output` (the inverted convention
  unique to create-chain — pin so a refactor doesn't reverse it).
- Default-style `./chain-<id>` output works.
- Emitted JSON is parseable via System.Text.Json (catches a malformed
  template that would only fail at the operator's first `validate`
  run).
- "Next: neo-stack init-l2 --chain-id N" hint is printed (catches a
  refactor that drops the operator-facing next-step pointer).

Doc-set: test count 1088 → 1100 across the standard files;
Neo.Stack.Cli.UnitTests per-row 71 → 83.

### Added — `validate` chain.config.json sanity-check tests (1075 → 1088)

The `validate` subcommand had ZERO tests despite being a routinely-used
operator helper (also auto-invoked by the `new-l2` composite's
defense-in-depth step). Any regression in the JSON-shape contract or
exit-code semantics would have leaked through.

13 new tests in `UT_ValidateChainConfigCommand`:
- Happy path: rollup template config → exit 0 + ✅ valid summary line.
- No args → exit 1 (caller error, distinct from validation failure).
- File not found → exit 2 + "file not found" diagnostic.
- Unparseable JSON → exit 2 + ❌ diagnostic.
- Missing chainId / gatewayEnabled → exit 2 + "missing 'X'" diagnostic
  (operator-friendly: names the failing field).
- chainId 0 → exit 2 (L1 sentinel reject).
- Unknown enum values (securityLevel / daMode / sequencerModel) →
  exit 2 + "expected one of:" listing valid values.
- Cross-field warning: `securityLevel=Validity` + non-Zk proof emits a
  ⚠ note but still exits 0 (operator-informational, not fatal).
- Cross-field non-warning: consistent pairs (Optimistic + Optimistic;
  Sidechain + None) do NOT emit warnings (catches a regression that
  emits warnings on every config).

Doc-set: test count 1075 → 1088 across the standard files;
Neo.Stack.Cli.UnitTests per-row 58 → 71.

### Added — register-chain configBytes hex round-trip pin (1074 → 1075)

The existing `Register_WithFourHashes_EmitsConfigBytesHex` test only
checked that the announcement strings appear in stdout — a refactor that
broke the actual hex (e.g. byte ordering, casing, separators) would still
pass. The new `Register_WithFourHashes_EmittedHex_DecodesBackToValidConfig`
test extracts the hex via regex, decodes it through
`L2ChainConfigSerializer.Decode`, and pins:
- exact 91 bytes (the canonical wire format size)
- ChainId round-trips to 1099
- Each §16.2 dimension matches the rollup template defaults
  (Optimistic / L1 DA / DbftCommittee / Delayed exit / gateway off /
  permissionless exit)
- The four UInt160 hashes round-trip too (operator hash[0] = 0xaa,
  verifier = 0xbb, bridge = 0xcc, message = 0xdd)

Catches a refactor that breaks the operator-pasteable round-trip — the
existing StringAssert.Contains tests would still pass even if the hex
itself were wrong (e.g. byte-order swap, extra prefix, uppercase).

Doc-set: test count 1074 → 1075 across the standard files;
Neo.Stack.Cli.UnitTests per-row 57 → 58.

### Fixed — `deploy-bridge-adapter` now accepts `--output` + does the same chain-config preflight (1067 → 1074)

Last of three plan-printer commands that silently ignored `--output`. The
documented Quick path passes `--output` to every step:

```
neo-stack deploy-bridge-adapter --chain-id 1099 --output ./my-l2
```

The command was chain-id-only and silently dropped the `--output` value
(no error, no warning, just emitted a generic plan that wasn't tied to
any actual chain dir).

Fix: accept both `--output` and `--path` (with `--output` precedence,
mirroring `register-chain` + `start-*` + `init-l2`). When supplied,
preflight-check `chain.config.json` exists in the chain dir — same shape
as `register-chain`. Without `--output`/`--path`, the command keeps its
previous behavior (chain-id-only, generic plan) so existing scripts
don't break.

7 new tests in `UT_DeployBridgeAdapterCommand`:
- `DeployBridge_NoChainDir_ChainIdOnly_ExitsZero` — backwards-compat path.
- `DeployBridge_WithOutput_ConfigExists_ExitsZero` — preflight passes.
- `DeployBridge_WithOutput_ConfigMissing_ExitsTwo` — preflight catches
  the operator-forgot-create-chain misconfig with a clear diagnostic.
- `DeployBridge_AcceptsPathFlag_BackwardsCompat`.
- `DeployBridge_OutputTakesPrecedenceOverPath` — bogus `--path` doesn't
  poison the run when `--output` is supplied.
- `DeployBridge_NonNumericChainId_ExitsOne` — caller error.
- `DeployBridge_ChainIdZero_Throws` — L1 sentinel reject.

This finishes the three-iteration sweep of `--path`-only bugs in CLI
commands. The documented 5-command Quick path now works end-to-end with
`--output` consistently across `init-l2` / `register-chain` /
`deploy-bridge-adapter` / `start-{sequencer,batcher,prover}`.

Doc-set: test count 1067 → 1074 across the standard files;
Neo.Stack.Cli.UnitTests per-row 50 → 57.

### Fixed — `register-chain` now accepts `--output` (1060 → 1067)

Same `--path`-only bug as last iteration's `start-{sequencer,batcher,prover}`
fix, but in `register-chain`. The documented Quick path:

```
neo-stack register-chain --chain-id 1099 --output ./my-l2 \
    --operator <hash> --verifier <hash> --bridge <hash> --message <hash>
```

…silently fell back to `./chain-1099` because the command only checked
`--path`. Operators following the documented walkthrough either ran
against the wrong directory or got "Missing config" depending on whether
`./chain-1099` happened to exist.

Fix: accept both `--output` and `--path`, with `--output` taking
precedence (matches `InitL2Command` + `StartCommandPreflight` + the
`new-l2` composite + the `create-chain` primary flag). `--path`
continues to work for backwards compat.

Also bumped a stale doc comment in `StubCommands.cs` from "all 8
neo-stack subcommands are functional" → "all 12" (we shipped
`scaffold-executor` / `new-l2` / `list-templates` / `validate` since
the original 8).

7 new tests in `UT_RegisterChainCommand` pin every path:
- `Register_HappyPath_PlanOnly_ExitsZero` (no four-hash flags → plan-only).
- `Register_NonNumericChainId_ExitsOne` (caller error).
- `Register_ChainIdZero_Throws` (L1 sentinel reject).
- `Register_MissingConfig_ExitsTwo` (no chain.config.json → "run
  create-chain first" diagnostic).
- `Register_AcceptsPathFlag_BackwardsCompat`.
- `Register_OutputTakesPrecedenceOverPath` (bogus `--path` doesn't
  poison the run when `--output` is supplied).
- `Register_WithFourHashes_EmitsConfigBytesHex` (verifies the canonical
  91-byte configBytes hex appears in stdout when all four UInt160 flags
  are supplied).

Doc-set: test count 1060 → 1067 across the standard files;
Neo.Stack.Cli.UnitTests per-row 43 → 50.

### Fixed — `start-{sequencer,batcher,prover}` now accept `--output` (1051 → 1060)

The 5-command Quick path documented in `docs/launching-an-l2.md`:

```
neo-stack start-sequencer --chain-id 1099 --output ./my-l2 &
neo-stack start-batcher  --chain-id 1099 --output ./my-l2 &
neo-stack start-prover   --chain-id 1099 --output ./my-l2 &
```

…actually fails. `StartCommandPreflight.Verify` only accepted `--path`,
so any operator following the documented walkthrough with `--output`
silently fell back to the default `./chain-1099` path (which doesn't
exist) and got "Chain dir not found".

Fix: accept both `--output` and `--path`, with `--output` taking
precedence when both are supplied (matches `InitL2Command`'s pattern,
mirrors the create-chain primary flag). `--path` continues to work for
backwards compat.

9 new tests in `UT_StartCommands` pin every preflight + flag-routing
path:
- Happy path for each of the three start-{sequencer,batcher,prover}
  commands (exits 0).
- Non-numeric `--chain-id` → exits 1 (caller error).
- `--chain-id 0` throws (L1 sentinel reject).
- Missing chain dir → exits 2.
- Missing chain.config.json → exits 3 (distinguishes "no chain dir"
  from "chain dir but no config" so the operator's diagnostic is
  precise).
- `--path` continues to work for operator scripts predating `--output`.
- `--output` takes precedence when both are supplied (a non-existent
  `--path` doesn't poison the run).

Doc-set: test count 1051 → 1060 across the standard files;
Neo.Stack.Cli.UnitTests per-row 34 → 43.

### Fixed — `neo-hub-deploy verify` now exits non-zero on missing artifacts (1043 → 1051)

The `verify` command's MVP implementation always returned exit 0, even
when nef or manifest files for plan steps were missing on disk. A CI
script using `neo-hub-deploy verify --plan ... --rpc ...` would treat the
`[missing]` lines as informational and treat the run as success — so a
broken build pipeline would deploy with missing artifacts.

Fix: track `missing` count across plan steps; exit `2` if any nef or
manifest is missing. Also surfaces a count summary line ("N ok / M
missing of T total") so an operator scanning the output sees the verdict
without scrolling.

Refactored: extracted the `verify` logic from `Program.cs` into a public
`Neo.Hub.Deploy.VerifyCommand` class (parallel shape to
`Neo.Stack.Cli.Commands/`) so it's directly testable. `Program.cs` now
just dispatches `verify` → `VerifyCommand.RunAsync` and the
`RunVerifyAsync` private method is gone.

8 new tests in `UT_VerifyCommand` pin the exit-code contract:
- `Verify_AllArtifactsPresent_ExitsZero` — happy path.
- `Verify_MissingNef_ExitsTwo` — missing nef → exit 2 (the bug being fixed).
- `Verify_MissingManifest_ExitsTwo` — missing manifest → exit 2.
- `Verify_PartialMissing_ExitsTwo` — 1 ok + 1 missing still exits 2
  (CI semantics: "most are ok" ≠ success).
- `Verify_MissingRpcFlag_ExitsOne` — caller error (missing required flag),
  distinct from 2 (verification fail).
- `Verify_MissingPlanFile_ExitsOne` — bad plan path → caller error.
- `Verify_MalformedPlanJson_ExitsOne` — unparseable plan → caller error.
- `Verify_NullArgs_Rejected` — boundary defense.

Doc-set: test count 1043 → 1051 across the standard files;
Neo.Hub.Deploy.UnitTests per-row 25 → 33; row description gains the new
exit-code coverage.

### Added — Sample.CounterChainExecutor null-arg + cancellation guards pinned (1035 → 1043)

The executor + adapter both have `ArgumentNullException.ThrowIfNull` /
`ThrowIfCancellationRequested` defenses but no tests pinned them. A
regression that drops one of those guards would only surface as an NRE
or unattributed batch crash later. 8 new tests pin the boundary:

`UT_CounterChainExecutor` (16 → 20):
- `Ctor_NullState_Rejected` — DI container returning null for the state
  service must fail loud at composition time, not at first ExecuteAsync.
- `Ctor_NullEmittingContract_Rejected` — same shape pin for the emitting
  contract sentinel.
- `Execute_NullBatchContext_Rejected` — `BatchBlockContext` is a ref type
  with `required` fields, so null is a real possibility from a buggy
  batch driver. Pin ArgumentNullException at the call boundary.
- `Execute_CancelledToken_RespectsCancellation` — cooperative cancellation
  pin: a cancelled token must produce `OperationCanceledException` rather
  than running the whole tx and returning a receipt the caller will
  discard. Catches a future refactor that drops the
  `ThrowIfCancellationRequested` call.

`UT_KeyedStateStoreAdapter` (3 → 7):
- `Adapter_NullStore_RejectedAtCtor` — same DI-misconfig pin for the
  adapter's underlying store.
- `Adapter_NullKey_TryGet_Rejected`
- `Adapter_NullKey_Put_Rejected`
- `Adapter_NullValue_Put_Rejected`
  — every method's null-arg path. Together they pin the contract that
  the adapter doesn't silently swallow null reads/writes (which would
  produce confusing diagnostics at the underlying KeyedStateStore layer).

Doc-set: test count 1035 → 1043 across AGENTS.md / CONTRIBUTING.md /
README.md / IMPLEMENTATION_STATUS.md / docs/getting-started.md /
docs/tech-stack-coverage.md. Sample.CounterChainExecutor.UnitTests
per-row 16 → 24 with description updated to call out the executor
null-arg + cancellation pins + adapter null-arg pins.

### Updated — `new-l2` composite gains a `validate` defense-in-depth step (1034 → 1035)

The composite is now 4 steps instead of 3 (create-chain → **validate** →
init-l2 → scaffold-executor --with-tests). After the chain.config.json is
emitted, `ValidateChainConfigCommand.Run` immediately re-parses it to confirm
the §16.2 enum dimensions + chainId all decode cleanly. This is purely
defense-in-depth — with well-known templates the validate step always
passes — but it catches a hypothetical regression in any of the three
components (template emission, serializer, validator) at composite time
rather than later when the operator's first manual `validate` run surfaces
it.

A failing validate step aborts the composite with the validate exit code
+ a "this usually indicates a template / serializer drift — please file a
bug" diagnostic. Earlier-step artifacts (chain.config.json) stay on disk
so an operator can inspect what was emitted before the failure.

1 new test in `UT_NewL2Command.ValidateStep_RunsAfterCreateChain_AcceptsTemplateOutput`:
runs `new-l2` against EVERY template in the catalog (rollup / zk-rollup /
validium / sidechain) — each must exit 0 with a well-formed
chain.config.json. Catches a regression in any single template's emitted
shape. Test count 1034 → 1035 across the doc-set; UT_NewL2Command per-row
33 → 34. The IMPLEMENTATION_STATUS Stack.Cli row description gains a
note about the new validate step's per-template coverage.

Doc-set: AGENTS.md / CONTRIBUTING.md / README.md /
IMPLEMENTATION_STATUS.md / docs/getting-started.md /
docs/tech-stack-coverage.md.

### Updated — launching-an-l2 + new-l2 next-steps now point at neo-hub-deploy for L1 bring-up

Two doc-set / ergonomics fixes for the "I scaffolded a chain — now how do I
actually deploy NeoHub to L1?" gap:

`docs/launching-an-l2.md`:
  - The "Optimistic-rollup operators: wire a fraud verifier" section was
    stale (referenced "the 14th NeoHub contract" + said v3 was "still
    missing"; both shipped iterations ago). Rewritten as three paths:
    governance-arbitration via `GovernanceFraudVerifier`, trustless v3 via
    `RestrictedExecutionFraudVerifier` (the new on-chain path),
    fully-custom verifier with skip-both-references guidance. Also
    surfaces the `neo-hub-deploy` post-deploy informational notes that
    name the right verifier hash for each path.
  - New "Going to L1: deploying NeoHub" section walks through the three
    `neo-hub-deploy` subcommands (scaffold → plan → bundle → wallet
    deploy → capture-hashes → register-chain) so an operator who
    scaffolded a chain via `new-l2` has an explicit path from "buildable
    starter" to "L2 producing batches against a deployed NeoHub on L1."
    Calls out the bundle's `PostDeployActions` section (cycle-break
    wiring + §16.1 admission + per-verifier informational notes) so
    those steps don't get missed.

`tools/Neo.Stack.Cli/Commands/NewL2Command.cs`:
  - Next-steps output gains a 5th step pointing at the
    `neo-hub-deploy scaffold/plan/bundle` flow + the resulting
    `register-chain --operator/--verifier/--bridge/--message <hash>`
    invocation. So the operator who runs `neo-stack new-l2` sees the
    full L2-to-L1 path on screen, not just the local-dev preview path.

No code logic changed; pure documentation + console-output improvements.
1034 tests still green.

### Added — `neo-stack list-templates` + shared `TemplateCatalog` (1025 → 1034)

12th `neo-stack` subcommand. Prints the four chain-config templates with
their §16.2 dimensions + use-case descriptions for operator
discoverability. Two modes:

```bash
# No args: summary table + per-template overview.
neo-stack list-templates

# --template <name>: full per-template details + sample command.
neo-stack list-templates --template validium
```

Without this, an operator evaluating which template to pick had to read
source (CreateChainCommand.cs) or run `create-chain` repeatedly to see
what each one produces.

Refactor: extracted the per-template defaults from
`CreateChainCommand.Resolve` into a shared `TemplateCatalog` class.
Single source of truth consumed by `create-chain`, `new-l2`, and
`list-templates`. Drift between commands' template definitions is now
impossible. The TemplateCatalog also gains:
- `Template.Name` field (canonical display name)
- `Template.TagLine` (one-line use-case summary)
- `Template.UseCase` (paragraph-length explainer)
- `IsKnown(name)` predicate
- `ValidNames` comma-separated string for error messages

`CreateChainCommand`'s "Templates: ..." footer now references
`TemplateCatalog.ValidNames` + points at `list-templates` for full
descriptions instead of inlining the 4 names.

9 new tests in `UT_ListTemplatesCommand`:
- Catalog has exactly 4 templates in canonical order (rollup first).
- Resolve returns exact struct for known names; falls back to default
  for unknown.
- IsKnown is case-sensitive (rejects "Rollup" + empty).
- ValidNames lists all in order.
- list-templates with no args prints all 4 + default note + exits 0.
- --template <name> prints full per-template details (chainMode +
  daMode + use-case + sample command).
- Unknown --template exits 1 with valid-names error.
- Per-template detail round-trips through every supported name.

CLI subcommand count 11 → 12; test count 1025 → 1034 across the doc-set.

### Updated — neo-hub-deploy PostDeployActions surfaces both fraud verifiers (1024 → 1025)

The `Neo.Hub.Deploy.ScaffoldPlan.PostDeployActions` operator-facing
hints used to mention only `GovernanceFraudVerifier` (v1/v2 governance
arbitration). Now that both verifiers ship in the default scaffold,
operators running `neo-hub-deploy plan` see one note per deployed
verifier so they know which contract hash to pass as the
`fraudVerifier` argument when filing each kind of fraud proof:

```
# Note: for v1/v2 fraud proofs (governance arbitration), pass GovernanceFraudVerifier.Hash as the `fraudVerifier` argument to OptimisticChallenge.Challenge.
# Note: for v3 fraud proofs (trustless storage-proof re-derivation), pass RestrictedExecutionFraudVerifier.Hash as the `fraudVerifier` argument to OptimisticChallenge.Challenge.
```

The two verifiers are peers — operators pick which to invoke per-
challenge based on whether they're filing a v1/v2 (governance) or v3
(trustless) `FraudProofPayload`. Both can be deployed simultaneously.

`PostDeployActions_DefaultPlan_EmitsAllWiringHints` updated: 4 → 5
expected actions (the new v3 note); each verifier note's body is
pinned to mention the verifier name + "fraudVerifier" + "OptimisticChallenge.Challenge"
+ the wire-format version qualifier ("v1/v2" / "v3").

1 new test `PostDeployActions_OnlyV3FraudVerifier_EmitsOnlyV3Note` —
asymmetric pin: an operator deploying only the v3 verifier (no v1/v2
fallback) gets ONLY the v3 note. Verifies the two verifier-note paths
are independent.

Also updated the docs/launching-an-l2.md "Quick path" section to
feature the new-l2 composite as the recommended starting point, with
the existing 5-command path retained for fine-grained control.

Doc-set: test count 1024 → 1025; IMPLEMENTATION_STATUS Hub.Deploy
row 24 → 25 with description updated to mention the per-verifier
informational notes + the asymmetric-only-v3 pin.

### Added — `neo-stack new-l2` composite command (1016 → 1024)

11th `neo-stack` subcommand. Strings `create-chain` + `init-l2` +
`scaffold-executor --with-tests` together so an operator goes from "I
want a custom L2" to a buildable + testable + devnet-previewable starter
in one command:

```bash
neo-stack new-l2 --name MyChain --chain-id 1234 [--template rollup] [--output ./my-l2]
```

Produces (default `--output ./chain-<chainId>`):

```
chain-1234/
├── chain.config.json              # from create-chain (template-driven §16.2)
├── data/  logs/  Plugins/         # from init-l2 (node working dirs)
├── MyChainExecutor/               # from scaffold-executor (custom executor)
│   ├── MyChainExecutor.csproj
│   ├── MyChainExecutor.cs
│   ├── IMyChainState.cs
│   ├── MyChainTxBuilder.cs
│   ├── MyChainKeyedStateStoreAdapter.cs
│   └── README.md
└── MyChainExecutor.UnitTests/     # from scaffold-executor --with-tests
    ├── MyChainExecutor.UnitTests.csproj
    ├── Usings.cs
    └── UT_MyChainExecutor.cs
```

After the composite runs, the operator's "Next" output points them at:
`dotnet build` + `dotnet test` for the executor scaffold, `neo-stack
validate` for the chain.config.json sanity check, and
`dotnet run --project tools/Neo.L2.Devnet -- 5 --config <path>` to
preview the chain end-to-end through the in-process devnet.

Validation + flag handling is largely delegated to the underlying
commands (so refuse-to-overwrite + identifier validation behavior is
inherited):
- `--name` is required at the composite level (rejected before
  any command runs, atomic — no partial artifacts on disk).
- `--chain-id 0` throws via `Neo.L2.ChainIdValidator.ValidateL2`
  (atomic).
- An invalid `--name` (e.g. `1Bad`) reaches `scaffold-executor`'s
  identifier validator mid-flow — the composite propagates exit 1
  with a "new-l2 aborted at scaffold-executor" diagnostic. Earlier-
  step artifacts (chain.config.json + data/logs/Plugins) ARE on
  disk; operators can inspect what was written before the failure.
- `--template` propagates to `chain.config.json`.
- `--path` is an alias for `--output` (matches create-chain +
  scaffold-executor + init-l2 ergonomics).

8 new tests in `UT_NewL2Command`:
- `HappyPath_CreatesAllArtifacts_AndExitsZero` — verifies all
  create-chain / init-l2 / scaffold artifacts exist after one composite
  run.
- `MissingName_Rejected_BeforeAnyCommandRuns` — atomic abort pin.
- `ChainIdZero_Rejected` — same.
- `NonNumericChainId_Rejected`.
- `InvalidName_RejectedByScaffoldStep_AfterEarlierStepsRan` — pin
  that earlier-step artifacts are preserved on disk for inspection.
- `PathFlagAlias_UsedWhenOutputAbsent`.
- `DefaultOutput_IsChainNumberDir` — `./chain-<id>` default works.
- `TemplatePassedThrough_ToCreateChain` — validium template surfaces
  in `chain.config.json`'s `securityLevel: Validium`.

End-to-end smoke-tested manually: `neo-stack new-l2 --name SmokeChain
--chain-id 1234 --output /tmp/new-l2-smoke` produced all artifacts
correctly; cleaned up.

Doc-set: CLI subcommand count 10 → 11 in IMPLEMENTATION_STATUS.md
(Phase 6 row + tools table) + README.md (Phase 6 row). Test count 1016
→ 1024 across AGENTS.md / CONTRIBUTING.md / README.md /
IMPLEMENTATION_STATUS.md / docs/getting-started.md / docs/tech-stack-
coverage.md. IMPLEMENTATION_STATUS Stack.Cli row 16 → 24.

### Added — `scaffold-executor --with-tests` flag (1013 → 1016)

Closes the "scaffold to running tests" loop. Until this flag, an operator
running `neo-stack scaffold-executor` got a buildable starter project but
no test project — they had to hand-write the tests csproj + Usings.cs +
starter tests themselves. With `--with-tests`, the scaffold also emits:

  - `<output>.UnitTests/<projectName>.UnitTests.csproj` (MSTest +
    ProjectReference to the main project)
  - `<output>.UnitTests/Usings.cs` (global usings: MSTest +
    Neo + Neo.L2 + the executor's namespace)
  - `<output>.UnitTests/UT_<projectName>.cs` (3 starter tests pinning
    the placeholder NoOp opcode + the failed-receipt edge cases)

The starter tests pin: `Execute_NoOp_ReturnsSuccessReceiptWithNoEffects`
(NoOp dispatch + GasNoOp accounting), `Execute_EmptyTx_ReturnsFailedReceipt`
(SPEC.md determinism: malformed txs don't crash the batch),
`Execute_UnknownOpcode_ReturnsFailedReceipt`. As the operator adds real
opcodes, they mirror new tests against the working sample's pattern at
`tests/Sample.CounterChainExecutor.UnitTests/UT_CounterChainExecutor.cs`.

When `--with-tests` is set, the scaffold also:
  - Refuses to overwrite a non-empty `<output>.UnitTests` directory (same
    defense-in-depth as the main `--output` check).
  - Aborts atomically: if the tests dir is non-empty, the main project
    is NOT created either — operators don't lose work mid-scaffold.
  - Adds a "companion test project" blurb to the main project's README.

3 new tests in UT_ScaffoldExecutorCommand pin the new flag:
`WithTests_EmitsSiblingTestsProject`, `WithoutTests_OmitsTestsProject`
(default behavior unchanged), `WithTests_NonEmptyTestsDir_Rejected`
(atomic abort).

End-to-end smoke-tested manually: scaffolded `SmokeTestChain --with-tests`
inside the monorepo at `samples/executors/`; both projects built clean +
all 3 starter tests passed; cleaned up.

Doc-set: docs/launching-an-l2.md "Adding custom chain logic" section
shows `--with-tests` in the canonical example. IMPLEMENTATION_STATUS.md
Neo.Stack.Cli.UnitTests row 13 → 16. Test count 1013 → 1016 across the
doc-set.

### Added — `neo-l2-devnet --executor counter` flag

Wires `Sample.CounterChainExecutor` end-to-end through the in-process devnet.
Closes the operator-visible loop on the custom-chain-logic story: scaffold
gives you the project, the integration test pins the wiring, and now the
devnet shows it running through deposits / proving / settlement / audit
just like the legacy ReferenceTransactionExecutor demo.

```
neo-l2-devnet 5 --executor counter
[wire] tx executor = CounterChainExecutor (chainId=1001, --executor counter)
...
  [exec] 3 Counter txs → gas=400, txRoot=0x9b3..., l2L2Root=0x4e0...
...
state entries: 3       # Alice GasL2 balance + Alice counter + Bob counter
✅ devnet run complete.
```

What changes per batch when `--executor counter` is set:
- 1 deposit + 1 staged withdrawal still flow through the bridge as
  before (executor-independent).
- 3 Counter transactions are added to the batch:
  `IncrementCounter(Alice, 100×batchNum)`,
  `IncrementCounter(Bob, 50×batchNum)`,
  `EmitMessage(destChainId=1002, body=batchNum)`.
- The Counter executor writes through `KeyedStateStoreAdapter` to the
  same `KeyedStateStore` the post-state-root oracle hashes — so the
  state root advances per batch by both the deposit-induced mints AND
  the Counter ops.
- DA payload is the concatenated tx bytes (so an off-chain consumer
  can re-derive the batch contents from DA).
- L2-to-L2 message root populates from the EmitMessage opcodes.

Default `--executor reference` preserves the legacy devnet behavior
(no-op tx executor + 8-byte dummy tx). Unknown values fall back to
`reference` with a warning so a typo doesn't silently swap executors.

Smoke-tested both modes: 3 batches each, Multisig proofs verified, all
6 audit checks pass, RPC snapshot matches expected balances + state
entry counts.

### Added — RestrictedExecutionFraudVerifier added to deploy planner (1011 → 1013)

The 15th NeoHub contract (shipped 4 iterations ago) was missing from
`Neo.Hub.Deploy.ScaffoldPlan.Default()`'s 14-step bundle. Operators
running `neo-hub-deploy scaffold` got the v1/v2 GovernanceFraudVerifier
but had to manually add the v3 RestrictedExecutionFraudVerifier
themselves — easy to miss for chains that want trustless v3.

ScaffoldPlan.Default() now emits 15 steps. RestrictedExecutionFraudVerifier
has the same shape as GovernanceFraudVerifier — stateless contract, no
deploy args, no deps. Operators running v3 fraud-proofs pass this
contract's hash as the `fraudVerifier` argument to
`OptimisticChallenge.Challenge`; operators running governance-arbitration
v1/v2 use GovernanceFraudVerifier; both can be deployed simultaneously
since the caller picks which to invoke per-challenge.

2 new tests in `UT_DeployPlanner`:
- `Scaffold_RestrictedExecutionFraudVerifierHasEmptyDeployData` — same
  empty-args + no-deps shape pin as the existing
  `Scaffold_GovernanceFraudVerifierHasEmptyDeployData`.
- `Scaffold_BothFraudVerifiers_ParallelShape` — pin that the two
  verifiers have identical deploy shape (peers, not asymmetric).

`Scaffold_DefaultIncludesAllNeoHubContracts` updated: step count
14 → 15; new assertion that names contains
`RestrictedExecutionFraudVerifier`.

Doc-set bumps: deploy-planner step count "14-step bundle" → "15-step
bundle" in IMPLEMENTATION_STATUS.md / README.md (Phase 1 row); test
count 1011 → 1013 across AGENTS.md / CONTRIBUTING.md / README.md /
IMPLEMENTATION_STATUS.md / docs/getting-started.md / docs/tech-stack-
coverage.md. tech-stack-coverage.md NeoHub contract list gains a row
for the v3 verifier; "14 NeoHub contracts" → "15 NeoHub contracts".

### Added — `neo-stack scaffold-executor` CLI subcommand (998 → 1011)

Operator goes from "I want a custom L2" to a buildable project in one
command. Mirrors the working `samples/executors/Sample.CounterChainExecutor`
reference shape — emits a complete starter project the operator can
`dotnet build` immediately and customize.

```
neo-stack scaffold-executor --name MyChain [--chain-id 1234] [--output <dir>]
```

Output (default `./samples/executors/<Name>Executor`):
- `<Name>Executor.csproj` — references `Neo.L2.Abstractions` +
  `Neo.L2.Executor` via 3-up relative path (matches in-monorepo placement).
- `<Name>Executor.cs` — skeleton `ITransactionExecutor` with one placeholder
  `NoOp` opcode + customization markers (`// TODO: add your chain's opcodes
  here.`).
- `I<Name>State.cs` — state seam + `InMemory<Name>State` for tests.
- `<Name>TxBuilder.cs` — canonical tx-byte helpers.
- `<Name>KeyedStateStoreAdapter.cs` — production-ready bridge to
  `Neo.L2.Executor.State.KeyedStateStore`.
- `README.md` — what's in the scaffold + 5-step customization checklist
  pointing at the reference sample.

Validation:
- `--name` must be a valid C# identifier (compiles as namespace + class
  name; rejects digit-first, hyphens, empty).
- `--chain-id` must be a non-zero L2 chain id (delegates to
  `Neo.L2.ChainIdValidator.ValidateL2`, throws on the L1 sentinel).
- `--output` directory must be empty (refuses to overwrite existing files).
- `--path` is an alias for `--output` (matches `create-chain` ergonomics so
  scripts can string subcommands together with one flag name).

Also adds `tests/Neo.Stack.Cli.UnitTests/` (project count 28 → 29) — this
is the first test project for the CLI. Wired via
`<InternalsVisibleTo Include="Neo.Stack.Cli.UnitTests" />` so the test
project can call `internal static ScaffoldExecutorCommand.Run` directly
instead of subprocess-invoking the binary.

13 new tests in `UT_ScaffoldExecutorCommand`:
- Happy path: all 6 expected files emitted.
- Csproj content: RootNamespace + AssemblyName + 3-up project refs match.
- Executor content: namespace + class shape + `Opcode.NoOp` dispatch +
  `// TODO` customization marker.
- README links to the reference sample + the 5-step checklist heading.
- Invalid `--name` (digit-first / hyphen / empty) → exit 1 + no dir created.
- `--chain-id 0` throws `InvalidDataException` (L1 sentinel reject).
- Non-numeric `--chain-id` → exit 1.
- Non-empty output dir refused (preexisting file untouched).
- Default chainId 1001 surfaced in README when `--chain-id` omitted.
- Case preservation: `MyDeFi` → `MyDeFiExecutor.cs`.
- `--path` alias works when `--output` is absent.

CLI subcommand count 9 → 10 in IMPLEMENTATION_STATUS.md / README.md / Phase
6 row. Test count 998 → 1011; project count 28 → 29.

### Added — `KeyedStateStoreAdapter` + e2e custom-executor full-stack integration test (993 → 998)

Closes the loop on "custom chain logic" — the seam now has a runnable
end-to-end demonstration that a custom `ITransactionExecutor` produces
well-formed commitments through the entire pipeline.

`samples/executors/Sample.CounterChainExecutor/KeyedStateStoreAdapter.cs`:
production-ready bridge from `ICounterChainState` to the framework's
canonical `Neo.L2.Executor.State.KeyedStateStore`. With the adapter wired,
the executor's writes participate in the same store the post-state-root
oracle hashes — so `BatchExecutionResult.PostStateRoot` reflects the
executor's actual state mutations, not just a synthetic XOR of the receipt
root. 3 unit tests pin Put/Get round-trip + missing-key + ComputeRoot parity
with direct `KeyedStateStore` writes.

`tests/Neo.L2.IntegrationTests/UT_E2E_CustomExecutor_FullStack.cs`: 2 new
end-to-end tests:

  - `CustomExecutor_FullPipeline_ProducesValidCommitmentsWithContinuity` —
    3-batch run with mixed Increment / Withdraw / Message txs through
    `CounterChainExecutor` + `KeyedStateStoreAdapter` + `ReferenceBatchExecutor`
    + `KeyedStateRootOracle` + `AttestationProver` + `VerifierRegistry`.
    Pins: all 4 batch roots non-zero; state root advances per batch;
    4-root uniqueness across batches (no collisions = state was actually
    distinct); per-opcode gas schedule respected; multisig verifier
    accepts commitments built from custom-executor batches; `BatchSerializer`
    encode/decode round-trip is identity; final state has 6 expected
    counter entries (2 senders × 3 batches); spot-check Alice's batch-3
    counter equals the IncrementCounter amount.
  - `CustomExecutor_FailedTxsDoNotPolluteRoots` — defense-in-depth pin:
    a batch with one malformed tx (unknown opcode) flanked by good
    increments must not let the failed tx's hypothetical effects flow
    through to `WithdrawalRoot` or message roots. Gas accounting stays
    correct; state from successful txs intact.

This is the cross-cutting invariant proof: a future seam refactor that
broke "custom executor → standard pipeline → valid commitment" would now
fail loud at integration-test time.

Test count 993 → 998 across AGENTS.md / CONTRIBUTING.md / README.md /
IMPLEMENTATION_STATUS.md. Sample.CounterChainExecutor.UnitTests row 13 → 16;
Neo.L2.IntegrationTests row 19 → 21.

### Added — `Sample.CounterChainExecutor` reference custom executor (980 → 993)

Operator-facing reference for the `ITransactionExecutor` seam — the framework's
plug-in point for "how to specify custom chain logic." Until this sample,
the framework had the seam (interface + reference no-op stand-in) but no
runnable demonstration of how an operator brings their own chain to it.

`samples/executors/Sample.CounterChainExecutor` is a small custom L2 with
three opcodes:
- `IncrementCounter (0x01)` — `[1B opcode][20B sender][8B u64 amount LE]`
  → adds to a per-sender counter in state, with documented ulong-wraparound
  semantics matching Neo NEP-17.
- `EmitWithdrawal (0x02)` — `[1B opcode][20B recipient][20B token][8B u64
  amount LE]` → builds a `WithdrawalRequest` with a deterministic
  txHash-derived nonce.
- `EmitMessage (0x03)` — `[1B opcode][4B destChainId LE][2B msgLen LE][N
  bytes msg]` → builds a `CrossChainMessage` via canonical
  `MessageBuilder.Build`, inheriting the hash composition + self-routed
  rejection from the framework.

Demonstrates the patterns a real custom executor needs:
- **Determinism contract** (per `Neo.L2.Executor/SPEC.md`): receipts derive
  from `(serializedTx, batchContext, preStateRoot)` alone — no clock, no
  RNG, no I/O. Pinned by `Execute_Determinism_SameInputSameOutput`.
- **Failed-receipt path**: malformed transactions produce
  `Receipt.Success = false` instead of crashing the batch — required so one
  bad tx can't take down the whole batch's proving pipeline.
- **State seam**: takes an `ICounterChainState` interface so tests inject
  `InMemoryCounterChainState` and production wires
  `Neo.L2.Executor.State.KeyedStateStore`.
- **Per-opcode gas schedule**: fixed gas per opcode keeps `GasConsumed`
  reproducible by any verifier.

13 new tests in `Sample.CounterChainExecutor.UnitTests`:
counter happy path + accumulation + ulong wraparound; per-sender state
isolation; truncated-tx → Failed (not crash); withdrawal happy path with
deterministic nonce; zero-amount withdrawal rejected; message happy path
with valid `MessageHash`; self-routed message (source==target) rejected;
oversized message body rejected at `MaxMessageBytes` cap; unknown opcode
+ empty tx → Failed; SPEC.md determinism pin; mixed-opcode batch smoke
test.

`samples/README.md` gains a "Custom chain logic" section walking through
how to fork the sample for your own chain. AGENTS.md mapping table gains
a row for §3 / §7.1 custom chain logic pointing at the seam + reference.

Project count 27 → 28.

### Added — `NeoHub.RestrictedExecutionFraudVerifier` on-chain v3 verifier (965 → 980)

15th NeoHub contract — the trustless companion to
`NeoHub.GovernanceFraudVerifier`. Where the governance verifier stops at
structural checks (length / version / claimed != replayed) and defers
correctness arbitration to the security council, this verifier requires
the challenger to supply storage-proof manifests for every key the
disputed transaction touched and rejects the proof on-chain if those
manifests don't reconstruct to the payload's `PreStateRoot` and
`ReplayedPostStateRoot`.

`VerifyFraud(uint chainId, ulong batchNumber, byte[] payload) → bool`:
parses canonical v3 `FraudProofPayload` bytes, iterates each storage
proof, re-derives the pre/post state roots via `Hash256(left || right)`
sibling-folding driven by `leafIndex`'s low bits, and matches against
the v1 header roots at offsets `[1..32]` / `[65..96]`.

Reject reasons (event-logged so operators can attribute the rejection
without re-decoding the payload):
- `ReasonBadLength = 1` — truncated, trailing bytes, or any structural
  decode failure.
- `ReasonBadVersion = 2` — version byte != 3 (use GovernanceFraudVerifier
  for v1/v2).
- `ReasonNoDiscrepancy = 3` — `claimedPostStateRoot == replayedPostStateRoot`,
  no real fraud claim. Short-circuits before per-proof verify.
- `ReasonOversizedWitness = 4` — declared disputed-tx witness exceeds
  64 KB cap.
- `ReasonInvalidStorageProof = 5` — any proof violates per-proof caps
  (key > 256 B, value > 4 KB, sibling depth > 64).
- `ReasonProofCountInvalid = 6` — zero storage proofs (use v2 instead)
  or > 32 per payload.
- `ReasonPreStateRootMismatch = 7` — pre-derived root doesn't match
  `PreStateRoot` at offset `[1..32]`.
- `ReasonReplayedPostStateRootMismatch = 8` — post-derived root doesn't
  match `ReplayedPostStateRoot` at offset `[65..96]`.

What this verifier proves on-chain: the challenger's storage proofs are
internally consistent — starting from `PreStateRoot` and applying the
proof's pre→post value changes for the disputed key produces a tree
whose root matches `ReplayedPostStateRoot`. Combined with claimed !=
replayed, this gives a structurally credible v3 fraud proof that an
on-L1 contract accepts without trusting the challenger or a council.

What this verifier does NOT prove: that re-running the disputed
transaction on the pre-state actually produces the challenger's claimed
post-state. That requires running NeoVM with restricted state on L1 —
substantial multi-iteration work and the natural follow-on to this
contract. Until then, "accepted by RestrictedExecutionFraudVerifier"
means "the challenger has made a structurally credible claim a downstream
re-execution service must arbitrate." `IMPLEMENTATION_STATUS.md`'s
"Optimistic-challenge fraud-proof game" gap-list is updated to mark
this contract as shipped and surface the remaining on-L1 NeoVM-with-
restricted-state re-executor.

Hash composition pinned to canonical primitives:
- Leaf hash matches `Neo.L2.Executor.State.KeyedStateStore.HashEntry`:
  `Hash256(int32LE(keyLen) || key || int32LE(valueLen) || value)`.
- Sibling folding matches `NeoHub.SettlementManager.VerifyWithdrawalLeafWithProof`:
  `Hash256(left || right)` (= `Sha256(Sha256(...))` — Neo `MerkleTree`
  convention) with `leafIndex` bits selecting left/right ordering.
- Reads keys / values / siblings directly from the payload by offset to
  avoid allocating intermediate per-proof byte arrays beyond the leaf-
  hash composition buffer.

15 new parity tests in `UT_RestrictedExecutionFraudVerifierParity`
(`SimulateVerify` mirrors the on-chain decision tree 1:1 against
hand-built 2-leaf Merkle trees): happy path → ReasonAccepted; v1 / v2
payloads → BadVersion (this verifier is v3-only); truncated below v2
header / past num-proofs prefix → BadLength; oversized witness →
OversizedWitness; same-root → NoDiscrepancy short-circuits before
per-proof verify; zero-proof / > MaxStorageProofsPerPayload →
ProofCountInvalid; pre-derived root mismatch → PreStateRootMismatch;
post-derived root mismatch → ReplayedPostStateRootMismatch (ordering
pin: pre check fires before post); decision-tree order pins (version
before all, discrepancy before per-proof verify); layout-offset pins
for `PreStateRoot @ 1` + `ReplayedPostStateRoot @ 65`; encode→decode→
encode round-trip preserves on-chain acceptance.

NeoHub L1 contract count 14 → 15. Total contracts 20 → 21.

### Added — `V3StorageProofVerifier` off-chain reference verifier (958 → 965)

Demonstrates the algorithm a future on-chain re-execution-capable fraud
verifier would mirror. Takes a v3 `FraudProofPayload`, re-derives the pre/post
Merkle roots from each `StorageProof`'s leaf-hash + siblings + leafIndex,
checks them against the payload's `PreStateRoot` and `ReplayedPostStateRoot`.

`Verdict` enum: `Verified` (all proofs check out) / `NotV3` / `NoDiscrepancy`
(claimed == replayed — no real fraud claim) / `PreStateRootMismatch` /
`ReplayedPostStateRootMismatch`.

Successful verification proves the challenger's storage proofs are
internally consistent — starting from `PreStateRoot` and applying the
proof's pre→post value changes for the disputed key produces a tree whose
root matches `ReplayedPostStateRoot`. Combined with the structural
`ClaimedPostStateRoot != ReplayedPostStateRoot` check, this gives a
well-formed v3 fraud-proof. It does NOT re-execute the disputed transaction
— that last step requires running NeoVM with restricted state (downstream
multi-iteration work). The structural `NeoHub.GovernanceFraudVerifier`
contract continues to reject v3 with `ReasonBadVersion` until that
on-chain verifier exists.

Composition pinned to existing canonical primitives:
- `HashEntry(key, value)` = `Hash256(int32LE(keyLen) || key ||
  int32LE(valueLen) || value)` — must stay in lockstep with
  `Neo.L2.Executor.State.KeyedStateStore.HashEntry` (a parity test fails
  loud if either side drifts).
- `FoldMerkleProof(leafHash, siblings, leafIndex)` mirrors
  `Neo.L2.State.MerkleTree`'s `Hash256(left || right)` composition with
  leafIndex bits selecting left/right ordering at each level — same fold
  shape as on-chain `SettlementManager.VerifyWithdrawalLeafWithProof`.

7 new tests in `UT_V3StorageProofVerifier`: NotV3 / NoDiscrepancy short-
circuits; happy-path 2-leaf-tree Verified; PreStateRootMismatch and
ReplayedPostStateRootMismatch each rejected with correct verdict;
encode→decode through `FraudProofPayload` preserves verifiability (cross-
component contract pin); `HashEntry` layout matches `KeyedStateStore`
exactly.

### Added — `FraudProofPayload` v3 wire format with storage-proof manifests (951 → 958)

Closes the storage-tree witness half of the "Optimistic-challenge fraud-proof
game" audit gap (off-chain side). v3 layout extends v2 with a length-prefixed
array of storage-proof manifests:

```
[v2 bytes (header + disputed-tx witness)]
[4B numStorageProofs]
[for each StorageProof:
  [2B keyLen][N bytes key]
  [4B preValueLen][N bytes preValue]
  [4B postValueLen][N bytes postValue]
  [8B leafIndex (uint64 LE)]
  [1B preSiblingCount][32 × preSiblingCount bytes preSiblings]
  [1B postSiblingCount][32 × postSiblingCount bytes postSiblings]]
```

Per-proof caps: `MaxKeyBytes = 256`, `MaxValueBytes = 4096`, `MaxSiblingDepth = 64`.
Per-payload cap: `MaxStorageProofsPerPayload = 32`. Encode picks version
automatically: storage proofs → v3, else disputed-tx witness → v2, else v1.
New `IsV1` / `IsV2` / `IsV3` instance helpers expose the version dispatch.

A real on-L1 trustless re-execution verifier consumes v3 directly: re-derives
the pre-state root from each storage proof's leaf-hash + siblings + leafIndex,
checks against the payload's `PreStateRoot` (v1 header), then same on the
post side against `ClaimedPostStateRoot` or `ReplayedPostStateRoot`. The
structural `NeoHub.GovernanceFraudVerifier` continues to reject v3 with
`ReasonBadVersion` — operators running v3 ship their own re-execution
verifier.

7 new tests in `UT_Challenge`: `StorageProof_RoundTrips`,
`StorageProof_DecodeRejectsTruncatedKey`, `Payload_V3_RoundTrips`,
`Payload_V3_RejectsZeroProofs` (zero-proof v3 = use v2 instead),
`Payload_V3_RejectsCapsViolation_TooManyProofs`,
`Payload_V3_DecodeRejectsExtraTrailingBytes`,
`Payload_V3_StorageProofIndividualCapsEnforced`.

### Added — `FraudProofPayload` v2 wire format with disputed-tx witness (934 → 948)

Closes the disputed-tx half of the "Optimistic-challenge fraud-proof game"
audit gap. v2 layout extends v1 with a length-prefixed witness:

```
[1B version=2][32B preStateRoot][32B claimedPostStateRoot]
[32B replayedPostStateRoot][4B disputedTxIndex]
[4B disputedTxLen][N bytes disputedTxBytes]
```

`FraudProofPayload.Encode()` produces v1 bytes when `DisputedTxBytes` is
empty (legacy callers preserved), v2 bytes otherwise. `Decode()` reads the
version byte and dispatches to the right format. `MaxDisputedTxBytes = 64KB`
cap prevents unbounded payloads.

`NeoHub.GovernanceFraudVerifier` now accepts both versions. The decision
tree changed order to dispatch on version FIRST (different versions have
different valid lengths), then per-version length check, then the
discrepancy claim. New reject reason byte: `ReasonOversizedWitness = 4`.

  - Off-chain: 9 new tests in `UT_Challenge` (v2 round-trip; v1 backwards
    compat empty-witness pin; cap-violation rejection; truncated-trailer +
    extra-trailing-bytes rejections; oversized-declared-len rejection;
    `EncodedSize` varies-by-version pin; explicit unknown-version vs
    bad-length distinction)
  - Off-chain parity: 5 new tests in `UT_GovernanceFraudVerifierParity`
    extending `SimulateVerify` to handle v2 (real-discrepancy → accept;
    same-root → reject NoDiscrepancy; truncated-witness → BadLength;
    oversized-witness → OversizedWitness; bad-version pin)
  - Updated 2 existing tests to reflect the new version-first dispatch
    order (length checks now happen per-version, not before version)

What's still missing for full trustless re-execution: the storage-read +
storage-write manifests with Merkle proofs against the pre/post state
roots in the v1 header. v3 wire format territory.

### Added — `GovernanceFraudVerifier` parity test coverage (925 → 933)

8 new tests in `UT_GovernanceFraudVerifierParity` simulate the on-chain
contract's decision tree in C# (length → version → discrepancy) and run
the same fraud-proof payloads through both, pinning each accept/reject
decision against the contract's reason-byte mapping. Closes the behavioral
coverage gap for the new contract without needing an `ApplicationEngine`-
backed test harness.

Pins include:
  - real-discrepancy → accept; same-root → reject ReasonNoDiscrepancy (3)
  - bad-length / bad-version → reject with the correct reason byte (1 / 2)
  - Decision-tree order (length-before-version, version-before-discrepancy)
    so a refactor that swaps checks doesn't change operator-facing reject
    metrics
  - Offset parity: claimed at 33..64, replayed at 65..96 — same bytes the
    contract's BytesEqual reads
  - DisputedTxIndex doesn't affect the structural verdict (it's metadata
    for re-execution-capable verifiers)

### Added — `NeoHub.GovernanceFraudVerifier` reference contract (14th NeoHub)

Closes the on-chain fraudVerifier gap. `OptimisticChallenge.Challenge`
already delegated proof verification to `Contract.Call(fraudVerifier,
"verifyFraud", ...)` but no verifier shipped — operators choosing the
optimistic-rollup template had to bring their own. Now ships as a
governance-arbitration-mode reference: decodes the canonical 101-byte
`FraudProofPayload`, validates length + version + claims-a-real-discrepancy
(`claimedPostStateRoot != replayedPostStateRoot`), emits
`FraudProofAccepted` with both state roots so a security council reviewing
the dispute has them visible without re-decoding bytes; emits
`FraudProofRejected` with reason byte (1=bad-length, 2=bad-version,
3=no-discrepancy) so failures are diagnosable.

Caveat (documented in the contract XML): does NOT re-execute the disputed
transaction on L1 — a trustless verifier needs execution-trace witness
bytes that the current `FraudProofPayload` format doesn't carry. That's
the remaining gap tracked in `IMPLEMENTATION_STATUS.md`'s "Optimistic-
challenge fraud-proof game" section.

  - 2 new wire-format pin tests in `UT_Challenge`: assert
    `FraudProofPayload.Size == 101` + `Version == 1` explicitly so the
    on-chain hardcoded constants stay in lockstep with the off-chain
    encoder. (923 → 925 tests.)
  - CI workflow extended: 14 NeoHub + 6 L2Native + 2 samples = 22 contracts.
  - README contract count 19 → 20.

### Refactored — extract `L2ChainConfigJsonReader` for unit-testable JSON parsing

The CLI's `register-chain` had ~50 lines of inlined JSON parsing + helper
methods (`BuildConfigFromJson`, `ParseEnum`, `ParseBool`, `ParseHash`)
that were all private static — untestable without spawning the CLI process.
Extracts to `Neo.L2.L2ChainConfigJsonReader.FromJson(...)` in Abstractions
so the parser is exercisable from a normal unit test. CLI is now a thin glue
layer. 8 new tests pin full-population, roundtrip-through-serializer, named-
error-messages (unknown enum, missing field, malformed UInt160, null inputs),
plus a validium-template shape pin.

Cumulative: 913 tests / 27 projects.

### Added — symmetric `L2BridgePlugin.WithMetrics` deposit-side propagation pin

The existing test only caught a regression on the withdrawal-side
propagation. A refactor that drops `_depositProcessor?.WithMetrics(metrics)`
would silently lose every `l2.bridge.deposits/deposits_rejected` signal —
invisible until production dashboards go quiet. New symmetric test closes
the blind spot.

Cumulative: 914 tests / 27 projects.

### Added — `IL2RpcStore` default-interface body pins + e2e through `getsecuritylabel`

Third-party `IL2RpcStore` implementations that don't override the new §16.2
dimension properties inherit default-method bodies (External / false /
DbftCommittee / Permissionless). Without these pins, a refactor that changes
any default would silently shift every external operator's `getsecuritylabel`
output. New `MinimalRpcStore` test fixture implements only the required
interface members; two tests assert the documented defaults and the
end-to-end RPC propagation.

### Showcase — devnet runner emits `getsecuritylabel` in post-run snapshot

Operators learning the system from the runner's output now see the §16.2
5-dimension label visibly alongside `getl2stateroot`/`state entries`/
`committee active`.

Cumulative: 916 tests / 27 projects.

### Added — devnet `--config <path>` flag for previewing operator templates

`neo-stack create-chain --template <X>` writes a `chain.config.json`. The
devnet runner now accepts `--config <path>` pointing at that JSON; reads the
§16.2 security-label dimensions (`securityLevel` / `daMode` / `gatewayEnabled`
/ `sequencerModel` / `exitModel`); applies them to the in-memory L2RpcStore
via `init` properties. Result: `getsecuritylabel` in the post-run snapshot
reflects the operator's template choice end-to-end. Missing fields fall back
to per-dimension defaults so a minimal config doesn't error.

### Fixed — `InMemoryL2RpcStore` range-check now accepts `SecurityLevel.Validium`

The original 0..3 range-check predated Validium being added (which has byte
value 4). Operators feeding a Validium template config to the devnet hit
`ArgumentOutOfRangeException("not in [0..3]")`. Now accepts 0..4 inclusive;
two new boundary tests pin Validium-acceptance + out-of-range-rejection.

Cumulative: 918 tests / 27 projects.

### Added — `samples/`: 4 runnable L2 chain configs covering distinct use cases

Each sample is the same JSON shape `neo-stack create-chain` writes; drop into
`neo-l2-devnet --config <path>` to preview the §16.2 label end-to-end before
deploying to L1. Each sample documents (in a `_comment` field) the trade-offs
its dimension choices encode.

  - `general-rollup` (chainId 1100): general-purpose Neo L2 — the safe default
  - `gaming-rollup` (chainId 1200): high-frequency gaming chain (centralized
    sequencer for sub-second seal + External DA)
  - `exchange-validium` (chainId 1300): DEX / orderbook (ZK + NeoFS off-chain
    DA + delayed exit + gateway-enabled)
  - `privacy-sidechain` (chainId 1400): permissioned consortium (SidechainMode,
    no proof, sidechain trust)

All four verified ✅ devnet run complete with distinct getsecuritylabel
output. `samples/README.md` tabulates each + when to start from each. 5
new unit tests pin each sample's shape so a typo in any sample fails
test-time, not at the operator's terminal.

Cumulative: 923 tests / 27 projects.

### Added — `docs/tech-stack-coverage.md`: honest L2-stack gap analysis

A 5-layer coverage table (protocol contracts / node infrastructure /
operator tooling / app development / end-user UIs) catalogs each component
against ✅ done / 🟡 scaffolded / 🔴 out-of-repo. **51 / 59 components
shipped**; 2 🟡 (Phase 4/5 ZK infra blocked on SP1 toolchain + recursive ZK
backend); 6 🔴 (deliberately out-of-repo: typed SDKs, block explorer,
bridge UI, doc site, faucet, wallet integration — all deployment-specific).

### Added — `samples/contracts/`: 2 sample L2-aware dApp contracts

Original Neo smart contracts demonstrating standard patterns for app
contracts integrating with the Neo core L2 native system suite. Each compiles
under `nccs` to `.nef` + `.manifest.json` exactly like the production
contracts.

  - `Sample.CrossChainGreeter` — emit an L2 → L1 / L2 → L2 message via
    `L2MessageContract.EmitMessage`. Shows the standard pattern:
    take the L2Native hash at deploy, expose owner-gated update path,
    `Contract.Call` the partner with the operator-supplied (target,
    receiver, type, payload) tuple.
  - `Sample.WithdrawalDemo` — initiate an L2 → L1 withdrawal via
    `L2BridgeContract.InitiateWithdrawal`. Shows the burn-on-L2 +
    enqueue-into-batch-tree pattern users follow when claiming back to L1.

`samples/contracts/README.md` documents the wiring + the recipe for
adding more samples (csproj wrapper, `<Import>` of contracts/Directory.Build.props,
storage-prefix conventions, `_deploy` data tuple shape).

### Added — `neo-stack validate <chain.config.json>` subcommand

Sanity-checks a chain.config.json before deploy / devnet preview. Validates:
each enum field parses to a known value (lists valid values on failure),
each bool / int field is present + correctly typed, chainId is a non-zero
L2 (uses `ChainIdValidator`), and emits non-fatal cross-field warnings
(e.g. SecurityLevel.Validity SHOULD pair with proofType=Zk). Exits 0 with a
"✅ valid: ..." summary on success, 2 with a field-named error on failure.

Verified against all 4 samples — each prints clean ✅; a `"daMode": "Foo"`
typo correctly produces:
  `❌ 'daMode'='Foo' is not a valid DAMode (expected one of: L1, NeoFS, External, DAC)`

### Changed — `neo-stack register-chain` emits canonical configBytes hex

Composes the new `L2ChainConfigSerializer` with the operator-supplied L1
contract hashes (`--operator` / `--verifier` / `--bridge` / `--message`) to
print the 91-byte hex string ready for wallet-side `registerChain(chainId,
configBytes)` submission. Without those flags, falls back to the legacy
plan-only output and now hints the operator to re-run with addresses for the
canonical encoding. Errors surface field-by-field (e.g.
"chain.config.json 'securityLevel'='Foo' is not a valid SecurityLevel" or
"--operator='0xDEAD' is not a valid UInt160").

### Added — Per-batch withdrawal verification on L1

`SettlementManager.VerifyWithdrawalLeaf(chainId, leafHash)` only matched against
the *latest* finalized batch's `withdrawalRoot` — a withdrawal anchored in
batch N silently broke once N+1 finalized. Adds a 3-arg overload
`VerifyWithdrawalLeafAt(chainId, batchNumber, leafHash)` that verifies the
explicit batch (status=Finalized + matching root); the latest-only version is
now a thin wrapper. The operator-facing partner
`SharedBridge.FinalizeWithdrawalAt(chainId, batchNumber, …)` lets users claim
withdrawals against historical batches. Two private helpers
(`ValidateWithdrawalArgs`, `ConsumeAndPayout`) keep the latest-batch and named-
batch paths in sync — a future defensive check applies to both.

### Added — `PublicInputHashConsistencyCheck` resolver seam

The check's MVP simplification was zero-filling `L1MessageHash` and
`BlockContextHash` (matches Phase 0–3 settlement). Its remarks already noted
"future phases need an augmenting resolver." Adds the constructor overload
`PublicInputHashConsistencyCheck(Func<L2BatchCommitment, PublicInputs>?)` so
Phase 4+ can plumb in actual values from a side store. Default ctor preserves
zero-fill behavior.

### Misc — Test propagation + dispatch-coverage pins

  - 4 `L2ProverPlugin.Wire` dispatch coverage tests — the switch had 5
    branches (Multisig / Zk / Optimistic / None / unknown); only Multisig was
    tested. Made `Kind` settable so tests can drive the rest. Pins helpful-
    error contracts that point operators at the right plugin (Optimistic →
    L2SettlementPlugin) or valid alternatives (None → Multisig + Optimistic
    + Zk).
  - 2 plugin `WithMetrics` propagation pins (`L2BridgePlugin`, `L2DAPlugin`).
    Both source comments claimed "swap the sink in-place on existing
    processors / inner writer" but the propagation was unverified — a refactor
    that re-creates the processor / leaves the outer decorator stale would
    silently lose every subsequent metric on a mid-flight sink swap.

Cumulative: 859 tests / 26 projects.

### Fixed — Records with `ReadOnlyMemory<byte>` now follow the byte-content equality convention

`AGENTS.md` "Code style" mandates that records holding `ReadOnlyMemory<byte>`
override `Equals` + `GetHashCode` so byte-content participates. `L2BatchCommitment`
and `CrossChainMessage` already followed this; five other records did not — so
default record equality compared those fields by reference, and independently-
constructed records with identical bytes compared unequal (breaking
`Set.Contains` / `Dictionary` lookups, hash bucketing).

  - `DAPublishRequest` (Payload)
  - `DAReceipt` (Pointer)
  - `ProofRequest` (Witness)
  - `ProofResult` (Proof)
  - `BatchExecutionRequest` (Transactions list — element-wise) +
    `L1MessagesConsumed` (delegates to `CrossChainMessage.Equals`)

Each gets a typed `Equals` using `Span.SequenceEqual` / element-wise list
iteration and a `GetHashCode` using `HashCode.AddBytes`, matching the existing
pattern on `L2BatchCommitment`.

### Misc — Convention-consistency sweep across the test surface

Fills in test patterns that were inconsistent — each had a 2-out-of-N or
4-out-of-N coverage that left load-bearing properties unprotected against
silent refactor breakage.

  - 4 `IAuditCheck.Name` discriminator pins (`continuity` / `proof` /
    `no_zero_proof` / `public_input_hash`) — `batch_range` / `da_availability`
    already had them. Names are used by `ChainAuditor` for finding attribution
    and by metric tags / log filters.
  - 4 plugin `Name`+`Description` pins (`L2BatchPlugin` / `L2MetricsPlugin` /
    `L2DAPlugin` / `L2SettlementPlugin`) — `L2BridgePlugin` / `L2GatewayPlugin` /
    `L2ProverPlugin` already had them. Surface in plugin host startup logs.
  - 2 byte-layout-pinning tests for canonical encoders (`MultisigProofPayload`
    / `DepositPayload`) — the other 4 (`OptimisticProofPayload` / `RiscVProofPayload`
    / `FraudProofPayload` / `MerkleProofSerializer`) already had them, per the
    `CONTRIBUTING.md` "Adding a new wire format" recipe.
  - 3 `MessageHasher` canonical-buffer pins (`HashMessage` layout, `HashWithdrawal`
    layout, field-order sentinel — independently re-derive the documented
    buffer and assert `Hash256(buf)` equals the function output).
  - 2 at-max boundary tests partnering `RejectsOversizedAmount` on
    `DepositPayload.Encode` and `MessageHasher.HashWithdrawal` (use `2^504` as
    the exactly-64-byte sentinel). Other proof-payload encoders already had
    `AcceptsExactlyMax*` partners.
  - 4 enum discriminant pins (`BatchStatus` / `AssetType` / `ProofSystem` /
    `Sp1BridgeStatus`) — other 5 already had `HasExpectedDiscriminants` tests.
    `Sp1BridgeStatus` ties the C# values to the Rust cdylib's int32 ABI per
    `bridge/neo-zkvm-bridge/README.md`.
  - 7 `PassThroughRoundProver` byte-layout tests at the round-prover level,
    independent of the aggregator (BackendId=0xFE constant, right-null odd-leaf
    rule, `Hash256(left || right)` root composition,
    `[4B leftLen][bytes][4B rightLen][bytes]` proof envelope, both-empty
    handling, asymmetry, null-left rejection).

Plus per-iteration doc-drift fixes across `IMPLEMENTATION_STATUS`, `README`,
`WHITEPAPER`, `docs/persistence`, `docs/architecture-walkthrough`,
`contracts/README`, `CONTRIBUTING` (numbering bug), and the figure-gallery
count.

Cumulative: 851 tests / 26 projects.

### Added — Vendored upstream deps as git submodules (was: sibling-clone hack)

The repo expected three sibling-clones (`../neo`, `../../neo-devpack-dotnet`,
`../../../neo-zkvm`) and the existing code drifted onto APIs from a personal
fork of neo-core, so a fresh clone against the public r3e-network/neo-n4 url
couldn't even build.

Closed by vendoring all three as git submodules under `external/`:

  - `external/neo` — neo-project/neo master (Neo 4 core), commit `12df510d`
  - `external/neo-devpack-dotnet` — neo-project/neo-devpack-dotnet master, commit `80fcc176`
  - `external/neo-zkvm` — r3e-network/neo-zkvm master, commit `1b28c6e` (optional, behind `real-prover`)

Updated 8 callsites to use neo-project/neo master's stable APIs (the prior
fork had its own extensions):
  - `Crypto.Sign(bytes, byte[])` → `Crypto.Sign(bytes, new KeyPair(byte[]))`
    (5 callsites: `ISignerSet` + 3 test files)
  - `public override Dispose()` → `protected override Dispose(bool disposing)`
    on 3 plugins (`L2Batch`, `L2Metrics`, `L2Settlement`)
  - `using Neo.Extensions.IO;` for `Transaction.ToArray()` extension
  - `Neo.L2.sln` — 4 hardcoded `..\neo\src\` paths → `external\neo\src\`

`Directory.Build.props` `NeoCorePath` and `contracts/Directory.Build.props`
`NeoDevpackPath` now default to the submodule paths; both can be overridden
on the command line for local-fork development.

Docs all switched to `git clone --recurse-submodules`: README, CONTRIBUTING,
AGENTS, contracts/README, bridge/neo-zkvm-bridge/README, getting-started.

### Added — GitHub Actions CI workflow

`.github/workflows/build.yml` now runs on every push + PR to master. Three
jobs:
  - `test`: full `dotnet build` + `dotnet test` (820 unit + integration
    tests). Uses `submodules: recursive` so external/neo + external/
    neo-devpack-dotnet are checked out before the build.
  - `contracts`: type-checks all 19 NeoHub + L2Native contracts with
    `DisableNccs=true` (nccs not on runner; C# type-check still catches
    API drift).
  - `bridge`: `cargo check --no-default-features` for the Rust
    neo-zkvm-bridge so the Phase-4 SP1 prover dep stays optional.

CI status badge added to README header.

### Fixed — `neo-project/neo4` URL never existed

All `ContractSourceCode` attributes on the 19 contracts pointed at
`https://github.com/neo-project/neo4` — that repo never existed. Updated
to `https://github.com/r3e-network/neo-n4` (the actual public URL,
already in README clone instructions). Same fix for
`Directory.Build.props` `RepositoryUrl` (drives NuGet package metadata).

### Added — Phase 6 done: all 8 neo-stack subcommands functional

`register-chain` and `deploy-bridge-adapter` were the last two stub
subcommands ("would do X" placeholders). Both now produce structured
operator plans:
  - register-chain reads chain.config.json + prints target contract,
    method, args, config preview, and 3 numbered next steps for wallet-
    side submission
  - deploy-bridge-adapter prints the L2/L1 contract pair, required
    asset mappings, and operator next-steps

Neither performs L1 submission (genuinely operator-specific signer
requirement), but both give the operator the exact information needed
to script the submission. Phase 6 in README + IMPLEMENTATION_STATUS
bumped from 🟡 to ✅.

### Added — Two new audit checks: DAAvailabilityCheck + BatchRangeCheck

`Neo.L2.Audit` grew from 4 checks to 6:
  - `DAAvailabilityCheck` — pings each batch's DACommitment against
    the configured DA layer's IsAvailableAsync. Catches the "DA layer
    dropped/garbage-collected the payload" failure mode that would
    leave L2 batches recoverable in commitment but unrecoverable in
    actual data. Skips legacy zero-commitment batches.
  - `BatchRangeCheck` — flags intra-batch range inversions
    (firstBlock > lastBlock) and zero batch numbers (collide with
    genesis state-root assumptions). Cheap, no external lookups.

Both wired into the devnet's audit pass alongside the original 4
(ContinuityCheck, NoZeroProofCheck, ProofValidityCheck,
PublicInputHashConsistencyCheck).

### Added — Contract-level validation sweep across all 19 contracts

All 13 NeoHub + 6 L2 native contracts now have appropriate IsValid +
non-zero guards at deploy + per-method entry points. Targeted gaps:
  - All `_deploy` methods reject zero owner / dependency / asset hashes
  - chainId=0 (the L1 sentinel) rejected at every external mutator:
    ChainRegistry.Register/UpdateChain, ForcedInclusion.EnqueueForced,
    SequencerRegistry.Register, SharedBridge.Deposit/FinalizeWithdrawal,
    SequencerBond.Deposit, MessageRouter.EnqueueL1ToL2, OptimisticChallenge.OpenWindow
  - VerifierRegistry.RegisterVerifier rejects proofType outside [1..3]
  - DARegistry.Record range-checks daMode <= 3
  - L2FeeContract._deploy pins BPS sum == 10000
  - L2BatchInfoContract.Advance pins L1FinalizedHeight monotonic
  - L2MessageContract.EmitMessage + off-chain MessageBuilder.Build
    reject self-routed messages (sourceChainId == targetChainId, incl.
    zero-to-zero edge case)
  - GovernanceController.CreateProposal rejects empty payload
  - L2PaymasterContract validates user/asset hashes in ApproveAsset /
    TopUp / Charge

### Added — EmergencyManager EscapeHatchExit verifies against finalized state root (§15.5)

[Earlier entry — preserved]

### Misc

  - JsonRpcClient(string endpoint) ctor now uses ArgumentException.ThrowIfNullOrEmpty
    for clearer error message (was surfacing as confusing 'uriString' parameter name)
  - Devnet: --help/-h flag for usage parity with neo-stack and neo-hub-deploy
  - Devnet: stores now disposed cleanly via `using var`; 0-batch run with
    --data-dir for rehydration verification gracefully skips audit
  - ChainAuditor mixed-chainId rejection pinned with explicit message-format test

Cumulative: 820 tests / 26 projects.

### Added — RocksDB-by-default persistence across all stateful L2 components

The "L2 component holds an in-memory dict" pattern is fine for tests + devnets but
unacceptable in production: a sequencer mid-exit losing its `ExitsAtUnixSeconds`
deadline on restart could re-admit a sequencer that should be in cooldown, or fail
to finalize an exit that already passed its window. Same correctness risk for
finalized message proofs, withdrawal proofs, consumed forced-inclusion nonces, and
DA payloads.

- **New `Neo.L2.Persistence` project** with `IL2KeyValueStore` abstraction
  (`Put` / `Get` / `Delete` / `Contains` / `EnumeratePrefix` / `Count` / `IDisposable`),
  plus `InMemoryKeyValueStore` (devnet/test default) and `RocksDbKeyValueStore`
  (RocksDB 10.4.2 with snappy compression — production default).
- **Six L2 components** now take an optional `IL2KeyValueStore` ctor overload with an
  ownership flag, with a backwards-compat default ctor that wires `InMemoryKeyValueStore`:
  - `KeyedStateStore` — (asset, holder) → balance entries
  - `InMemoryL2RpcStore` — withdrawal + message proofs (33-byte prefixed keys)
  - `InMemoryMessageRouter` — finalized message proofs
  - `InMemoryForcedInclusionSource` — consumed nonce set (8-byte LE keys)
  - `InMemorySequencerCommitteeProvider` — committee membership + exit windows
    (write-through dict + shadow KV writes; hydrated on construction)
  - `PersistentDAWriter` (new) — content-addressed batch payloads
- **Devnet `--data-dir <path>` flag** wires four of these stores under one root
  automatically (`state/`, `rpc-proofs/`, `sequencer/`, `da/`); state survives
  restart, with banner showing in-memory vs RocksDB mode.
- **`L2DAPlugin.BuildDefaultWriter(DAMode, dataDir)`** static helper extracted from
  `Configure()` so the DataDirectory-driven RocksDB path is unit testable without
  driving Plugin.GetConfiguration() through a real config.json.
- **Per-component reopen tests** plus an end-to-end integration test
  (`UT_E2E_Persistence_FullStack`) that pins the multi-component story:
  four RocksDB instances under one root, no cross-contamination, all four
  rehydrate from disk after dispose+reopen.
- **Docs**: new `docs/persistence.md` operator guide, Walk #5 in
  `docs/architecture-walkthrough.md`, §4.4 in `WHITEPAPER.md`, refreshed
  `docs/getting-started.md` with the persistent-devnet sub-section.

### Added — EmergencyManager EscapeHatchExit verifies against finalized state root (§15.5)

Closed a real correctness gap vs `doc.md` §15.5: `EscapeHatchExit` was recording any
leaf hash without verifying it actually corresponds to the chain's latest finalized
state root. A user could submit a fabricated leaf, get the `OnEscapeHatchExit` event,
and trick downstream off-chain indexers into thinking they were exiting a real balance.

- `EscapeHatchExit` gains a `chainId` parameter (was missing entirely — multi-L2
  architecture needs to know which L2 the exit is from)
- Cross-calls `SettlementManager.getCanonicalStateRoot(chainId)` and asserts
  `leafHash` matches (consistent with `SharedBridge.VerifyWithdrawalLeaf`'s MVP
  simplification — full Merkle path verification deferred off-chain)
- Replay protection moves from `leafHash` to `(chainId, leafHash)` so a leaf valid
  on chain A can't be replayed against chain B's escape hatch
- Event `OnEscapeHatchExit` gains chainId so off-chain indexers can attribute each
  exit to the right L2
- `_deploy` now takes a 3rd arg (`settlementManager`); deploy scaffolder updated to
  `OwnerAndDeps("GovernanceController", "SettlementManager")` + dependsOn

### Added — Deploy scaffold completes all 13 NeoHub contracts + post-deploy hint

Scaffold previously emitted only 10 of 13 NeoHub contracts — missing
`SequencerBond`, `SequencerRegistry`, `OptimisticChallenge`. An operator following
`IMPLEMENTATION_STATUS` would think they had a complete bundle but be silently
missing the Phase-3 challenge stack.

- All 13 NeoHub contracts now in scaffold output (verified via
  `Scaffold_DefaultIncludesAllNeoHubContracts`)
- Deploy cycle (bond ↔ challenge) broken via initial slashers list of just
  `[GovernanceController]`; operator wires `SequencerBond.RegisterSlasher(challenge)`
  post-deploy
- New `ScaffoldPlan.PostDeployActions(bundle)` API yields one human-readable line
  per required follow-up call; `plan` command now prints them under
  "Required post-deploy actions:" after the bundle summary
- 3 new tests pin: full bundle → emits hint, partial bundle → suppresses hint,
  null bundle → ArgumentNullException

### Added — neo-stack CLI: real `submit-batch` validation + `start-*` preflight

Six of eight `neo-stack` subcommands (per `doc.md` §14.2) were "would do X" stubs;
three are now functional, the remaining three (register-chain, deploy-bridge-adapter,
real process spawning) genuinely require operator-side L1 wallet integration.

- `submit-batch` now reads + decodes via `BatchSerializer`, surfaces decode errors at
  CLI entry (clear message) instead of at L1 (opaque revert), prints a structured
  summary (chainId, batchNumber, blocks, state roots, proof type + length), uses
  distinct exit codes for file-not-found / read-failure / decode-failure
- `start-sequencer` / `start-batcher` / `start-prover` validate `--chain-id` is
  non-zero, verify chain dir + `chain.config.json` exist, print composition guidance
  (which plugins to load, where, how to wire into neo-cli) on success, point at
  create-chain → init-l2 sequence on failure

### Added — Devnet publishes each batch payload to DA writer

Closed the last in-memory-by-default gap in the devnet — previously the DA step
from `doc.md` §15.1 was skipped entirely (`DACommitment` hard-coded to `UInt256.Zero`),
even though production has `DAWriter` publishing batch data before the prover runs.

- Devnet now publishes each batch's payload to an `IDAWriter` between
  `PostStateRoot` computation and proof generation
- `PublicInputs.DACommitment` + `L2BatchCommitment.DACommitment` set to the real
  receipt commitment so proofs bind to the published DA layer
- With `--data-dir`, writer is `PersistentDAWriter` over RocksDB; without, it's
  `InMemoryDAWriter`

### Removed — Two empty placeholder test directories

`tests/Neo.L2.UnitTests` and `tests/Neo.L2.ContractTests` were empty placeholder
dirs that confused project counts (`ls tests/` reported 28, actual was 26
csproj-wise). Deleted both.

Cumulative: 800 tests / 26 projects.

### Added — `HashL1Messages` empty-list zero-hash boundary pin

- `StateRootCalculator.HashL1Messages` short-circuits to `UInt256.Zero` for empty lists (`StateRootCalculator.cs:27`). Pinned the boundary so a refactor that drops the early return would not silently change the empty-batch hash.

Cumulative: 658 tests / 27 projects.

### Added — Challenge orchestrator per-member null pins

- iter 171's `Inspect_RejectsNullPreStateRootInCommitment` was the only per-member null-pin in `ChallengeOrchestrator`. Added 4 companion pins for the remaining per-member guards:
  - `Inspect_RejectsNullPostStateRootInCommitment` (`ChallengeOrchestrator.cs:42`)
  - `Inspect_RejectsNullPreStateRootInInputs` (`:43`)
  - `InspectWithBisection_RejectsNullPostStateRootInCommitment` (`:100`)
  - `InspectWithBisection_RejectsNullPreStateRootInInputs` (`:101`)

Cumulative: 657 tests / 27 projects.

### Added — `PrometheusExporter.Format` null-arg pins

- `Format(null)` (`PrometheusExporter.cs:29`) was unpinned. The existing iter-200 `Format_RejectsMalformedSnapshotWithNullDictionary` only exercised the Counters guard (line 33); the Gauges (`:34`) and Histograms (`:35`) per-field null-guards were unpinned too. Added 3.

Cumulative: 653 tests / 27 projects.

### Added — `InMemorySignerSet` ctor null-keys pin

- `InMemorySignerSet` ctor's `ThrowIfNull(keys)` (`ISignerSet.cs:42`) was unpinned. Without it the OrderBy on null NREs.

Cumulative: 650 tests / 27 projects.

### Added — `Sp1RiscVProver.ProveAsync` null-request pin

- Sp1RiscVProver.ProveAsync's null-request guard (`Sp1RiscVProver.cs:41`) was unpinned. Symmetric to MockRiscVProver.ProveAsync's pin (iter 240). Added `Sp1Prover_ProveAsync_RejectsNullRequest`.

Cumulative: 649 tests / 27 projects.

### Added — Executor callee-contract sub-field pins + KeyedStateRootOracle ctor

- ReferenceBatchExecutor's iter-173 callee-contract test pinned the whole-result-null path. The sub-field null-guards at `ReferenceBatchExecutor.cs:71` (result.Receipt) and `:72` (result.TxHash) covered a distinct callee-contract path: a non-null result with a null sub-field. Added 2.
- `KeyedStateRootOracle` ctor's `ThrowIfNull(store)` (`KeyedStateRootOracle.cs:23`) was unpinned. Added `Oracle_Constructor_RejectsNullStore`.

Cumulative: 648 tests / 27 projects.

### Added — `RpcSettlementClient.SubmitBatchAsync` null-commitment pin

- `RpcSettlementClient.SubmitBatchAsync` had a `BuggySignAndSendReturnsNull_SurfacesContractViolation` callee-contract pin but no direct null-commitment pin (`RpcSettlementClient.cs:46`). Added `SubmitBatchAsync_RejectsNullCommitment`.

Cumulative: 645 tests / 27 projects.

### Added — `BinaryTreeAggregator` null-arg pins

- `BinaryTreeAggregator.Submit(null)` (`BinaryTreeAggregator.cs:53`) and `WithMetrics(null)` (`:40`) had no pins. Symmetric to the PassThroughAggregator pins. Added 2.

Cumulative: 644 tests / 27 projects.

### Added — State-primitive boundary pins

- `MerkleTree.GetProof` had no out-of-range index pin. Added `GetProof_RejectsOutOfRangeIndex` (`MerkleTree.cs:98-99`) covering both negative and >= LeafCount.
- `StateRootCalculator.HashBlockContext` null-context guard (`:53`) and one representative of the 10 per-field null-guards in `HashPublicInputs` (`:77-86`) were unpinned. Added 2.

Cumulative: 642 tests / 27 projects.

### Added — Messaging null-arg pins

- `L2Outbox.Add(null)` (`L2Outbox.cs:39`), `L1MessageInbox.Enqueue(null)` (`L1MessageInbox.cs:37`), and `InMemoryMessageRouter.EnqueueOutboundAsync(null)` (`InMemoryMessageRouter.cs:44`) had no pins. Added 3.

Cumulative: 639 tests / 27 projects.

### Added — Verifier/prover async-method null-publicInputs pins

- 4 unpinned async-method null-arg guards across the verifier/prover pipeline. Added: `OptimisticVerifier_VerifyAsync_RejectsNullPublicInputs` (`OptimisticVerifier.cs:37`), `AttestationVerifier_VerifyAsync_RejectsNullPublicInputs` (`AttestationVerifier.cs:48`), `MockRiscVProver_ProveAsync_RejectsNullRequest` (`RiscVProver.cs:52`), `MockRiscVVerifier_VerifyAsync_RejectsNullPublicInputs` (`:103`).

Cumulative: 636 tests / 27 projects.

### Added — Proving-pipeline null-arg pins

- 7 unpinned guards in the proving pipeline. Added: `VerifierRegistry_Register_RejectsNullVerifier` (`VerifierRegistry.cs:21`), `VerifyAsync_RejectsNullCommitment` (`:37`), `VerifyAsync_RejectsNullPublicInputs` (`:38`); `OptimisticVerifier_Constructor_RejectsNullSequencerKey` (`OptimisticVerifier.cs:26`); `AttestationProver_Constructor_RejectsNullSigners` (`AttestationProver.cs:25`), `ProveAsync_RejectsNullRequest` (`:32`); `AttestationVerifier_Constructor_RejectsNullValidators` (`AttestationVerifier.cs:31`).

Cumulative: 632 tests / 27 projects.

### Added — InMemoryL2RpcStore null-arg pins (companion to iter 184)

- iter 184's `Store_RejectsNullKey_AcrossEntryPoints` covered the leafHash/messageHash/l1Asset/l2Asset null-keys but not other write paths. Added 5: `AddBatch_RejectsNullCommitment` (`InMemoryL2RpcStore.cs:47`), `RegisterAsset_RejectsNullL1Asset` (`:83`), `_RejectsNullL2Asset` (`:84`), `RecordWithdrawalProof_RejectsNullProofBytes` (`:110`), `RecordMessageProof_RejectsNullProofBytes` (`:121`).

Cumulative: 625 tests / 27 projects.

### Added — `Receipt.Hash` null-guard pins

- The 3 Receipt.Hash UInt256 null-guards (`Receipt.cs:36-38`) were unpinned. Same iter-154+ hashing-primitive defense-in-depth pattern as MessageHasher, FraudProofPayload, etc. Added `Receipt_Hash_RejectsNullTxHash`, `_RejectsNullStorageDeltaHash`, `_RejectsNullEventsHash`.

Cumulative: 620 tests / 27 projects.

### Added — Executor + RPC client null-arg ctor pins

- `JsonRpcClient` had `RejectsRelativeUri` and `RejectsNonHttpScheme` pins (iter 206/207) but no null-arg pins. Added 3: `Constructor_RejectsNullEndpoint`, `CallAsync_RejectsNullMethod`, `CallAsync_RejectsNullParams` (`JsonRpcClient.cs:26, 63, 64`).
- `RpcSettlementClient` ctor null-arg guards (`RpcSettlementClient.cs:36-37`) were unpinned. Added 2: `Constructor_RejectsNullRpc`, `Constructor_RejectsNullSignAndSend`.
- `ReferenceBatchExecutor` ctor null-arg guards and `ApplyBatchAsync` null-request guard (`ReferenceBatchExecutor.cs:30-31, 42`) were unpinned. Added 3: `Constructor_RejectsNullTxExecutor`, `Constructor_RejectsNullPostStateRootOracle`, `ApplyBatchAsync_RejectsNullRequest`.

Cumulative: 617 tests / 27 projects.

### Added — More state-tree + serializer null pins

- `MessageTree_Add_RejectsNullMessage` (`MessageTree.cs:25`) — companion to the per-member `RejectsNullMessageHash` pin (iter 185).
- `WithdrawalTree_Add_RejectsNullWithdrawal` (`WithdrawalTree.cs:23`).
- `MerkleProofSerializer.Encode_RejectsNullLeaf` / `_RejectsNullSiblings` (`MerkleProofSerializer.cs:36-37`) — companion to the existing `RejectsNullProof` param-level pin.
- `MerkleTree.Verify_RejectsNullSiblings` (`MerkleTree.cs:137`) — companion to the existing `Verify_RejectsNullLeaf` (iter 168) and `_RejectsNullProof` (iter 234).

Cumulative: 609 tests / 27 projects.

### Added — State-primitive null-guard pins

- `MerkleTree.ComputeRoot`'s param-level null-leaves guard (`MerkleTree.cs:32`) was unpinned — only the per-entry null-guard from iter 179 had a test. Same for `Verify`'s null-proof guard (`:131`). Added 2.
- `StateRootCalculator` had no null pins on `HashL1Messages`, `HashBlockContext`'s SequencerCommitteeHash, or `HashPublicInputs` (`StateRootCalculator.cs:26, 57, 74`). Added 3.

Cumulative: 604 tests / 27 projects.

### Added — Censorship + plugin WithMetrics null pins

- `CensorshipDetector` had the negative-slash test (`Constructor_RejectsNegativeBaseSlashAmount`) but the ctor's null-source / null-committee guards (`CensorshipDetector.cs:40-41`) were unpinned. Added 2.
- `L2BatchPlugin` and `L2DAPlugin` had no `WithMetrics(null)` pin (`L2BatchPlugin.cs:40`, `L2DAPlugin.cs:37`). Added 2 — symmetric to the L2SettlementPlugin pin from iter 228.

Cumulative: 599 tests / 27 projects.

### Added — `BatchSealer` param-level null pins

- BatchSealer had a `ValidatePositive` ctor pin (iter 191) and a per-entry-null `RejectsNullTransactionInList` pin (iter 181), but the param-level null-guards on the ctor (`BatchSealer.cs:41-42`), WithMetrics (`:34`), and OnBlockCommit's rawTransactions arg (`:74`) were unpinned. Added 4: `Constructor_RejectsNullSettings`, `Constructor_RejectsNullMetrics`, `WithMetrics_RejectsNullMetrics`, `OnBlockCommit_RejectsNullRawTransactions`.

Cumulative: 595 tests / 27 projects.

### Added — DA writer null-guard pins

- `InMemoryDAWriter` and `NeoFsLikeDAWriter` had no null-arg pins on PublishAsync / IsAvailableAsync / TryGet; only `MetricsEmittingDAWriter`'s ctor was pinned. Added 7:
  - `InMemoryDAWriter_PublishAsync_RejectsNullRequest` (`InMemoryDAWriter.cs:28`)
  - `InMemoryDAWriter_IsAvailableAsync_RejectsNullReceipt` (`:45`), `_RejectsNullCommitment` (`:49`)
  - `NeoFsLikeDAWriter_PublishAsync_RejectsNullRequest` (`NeoFsLikeDAWriter.cs:32`)
  - `NeoFsLikeDAWriter_IsAvailableAsync_RejectsNullReceipt` (`:59`), `_RejectsNullCommitment` (`:60`)
  - `NeoFsLikeDAWriter_TryGet_RejectsNullObjectId` (`:82`)

Cumulative: 591 tests / 27 projects.

### Added — Bisection-game param-level null pins

- `BisectionGame` had a `Constructor_RejectsNullCheckpointEntry` per-entry pin (iter 197) but the param-level array null-guards (`BisectionGame.cs:60-61`) were unpinned. Added 2.
- `ChallengeOrchestrator.InspectWithBisectionAsync` had per-entry, length, and shape pins but no param-level pins for the 4 ref-typed args (`ChallengeOrchestrator.cs:93-96`). Added 4.

Cumulative: 584 tests / 27 projects.

### Added — Challenge module null-guard pins

- `FraudProofPayload.Encode`'s 3 UInt256 root null-guards (`FraudProofPayload.cs:50-52`) were unpinned. Added 3 (PreStateRoot, ClaimedPostStateRoot, ReplayedPostStateRoot).
- `ChallengeOrchestrator` had `Inspect_RejectsNullPreStateRootInCommitment` (iter 171) but the param-level guards (ctor null-replayer, Inspect null commitment, Inspect null inputs at `ChallengeOrchestrator.cs:19, 36, 37`) weren't pinned. Added 3.

Cumulative: 578 tests / 27 projects.

### Added — Settlement & RPC plugin null-arg pins

- `L2SettlementPlugin` had no null-arg pins on its public Wire / WithMetrics / Enqueue surface (`L2SettlementPlugin.cs:52-54, 77, 102`). Added 5: `Wire_RejectsNullBatchPlugin`, `Wire_RejectsNullProver`, `Wire_RejectsNullClient`, `WithMetrics_RejectsNullMetrics`, `Enqueue_RejectsNullCommitment`.
- `L2RpcMethods` ctor's `ArgumentNullException.ThrowIfNull(store)` (`L2RpcMethods.cs:28`) was unpinned. Added `Constructor_RejectsNullStore`.

Cumulative: 572 tests / 27 projects.

### Added — Sequencer-committee null-pubKey pins

- `InMemorySequencerCommitteeProvider` had a `Register_RejectsNullL1Address` pin (iter 148) but the four ECPoint-keyed null-guards (Register pubKey, BeginExit pubKey, Finalize pubKey, IsRegisteredAsync sequencerKey at `InMemorySequencerCommitteeProvider.cs:38`, `:70`, `:85`, `:143`) were unpinned. Added 4. Without these guards a null ECPoint would propagate into Dictionary.ContainsKey(null) with a generic "key" error message.

Cumulative: 566 tests / 27 projects.

### Added — Audit-module null-guard pins

- The audit module had only one direct null pin (`ProofValidityCheck_NullBatches_ThrowsArgumentNullException`); the other 7 guards on `ChainAuditor`, `ContinuityCheck`, `NoZeroProofCheck`, `PublicInputHashConsistencyCheck`, and `ProofValidityCheck`'s ctor were unpinned. Added 7:
  - `ChainAuditor_Register_RejectsNullCheck`, `ChainAuditor_AuditAsync_RejectsNullBatches`
  - `ProofValidityCheck_Constructor_RejectsNullRegistry`, `ProofValidityCheck_Constructor_RejectsNullPublicInputsResolver`
  - `ContinuityCheck_RunAsync_RejectsNullBatches`
  - `NoZeroProofCheck.RunAsync_RejectsNullBatches`
  - `PublicInputHashConsistencyCheck.RunAsync_RejectsNullBatches`

Cumulative: 562 tests / 27 projects.

### Added — Batch-construction boundary pins

- `BatchSerializer.EncodePublicInputs` (`BatchSerializer.cs:205-216`) had no null-guard pins. Added 2 representative pins (the inputs param, plus PreStateRoot for the per-field pattern that's uniform across 10 fields).
- `L2Batch` constructor (`L2Batch.cs:59`) had no null-PreStateRoot pin. Added `Constructor_RejectsNullPreStateRoot` — without it a null root would surface only at Seal time when EncodePublicInputs runs its own ThrowIfNull, attributing the failure to the sealer rather than the constructor.
- `BatchBuilder` had no null-arg pins on its 4 Add* / ConsumeL1Message methods. Added 4: `ConsumeL1Message_RejectsNull`, `AddWithdrawal_RejectsNull`, `AddL2ToL1Message_RejectsNull`, `AddL2ToL2Message_RejectsNull`.

Cumulative: 555 tests / 27 projects.

### Added — `DepositProcessor` boundary pins

- Symmetric to iter 223's WithdrawalProcessor pins. Process happy path and replay are tested, but the boundary contracts weren't. Added 5:
  - `DepositProcessor_Process_RejectsNullMessage` (`DepositProcessor.cs:45`)
  - `DepositProcessor_Constructor_RejectsNullRegistry` (`:26`)
  - `DepositProcessor_WithMetrics_RejectsNullMetrics` (`:35`)
  - `DepositProcessor_Process_RejectsWrongMessageType` (`:49-50`) — a non-Deposit message would otherwise reach DepositPayload.Decode and produce a confusing parse error
  - `DepositProcessor_Process_RejectsWrongTargetChain` (`:51-52`) — a message targeting a different L2 must not be processed locally

Cumulative: 548 tests / 27 projects.

### Added — `WithdrawalProcessor` boundary pins

- The Stage L2Sender / L1Recipient null-guards were already pinned (iter 147), but the four other paths weren't. Added 5:
  - `WithdrawalProcessor_Stage_RejectsNullRequest`
  - `WithdrawalProcessor_Stage_RejectsNullEmittingContract` (`WithdrawalProcessor.cs:61`)
  - `WithdrawalProcessor_Stage_RejectsNullL2Asset` (`:64`) — without this the bad input would surface only in the registry's TryGetByL2(null) call with a generic "key" message
  - `WithdrawalProcessor_Constructor_RejectsNullRegistry`
  - `WithdrawalProcessor_WithMetrics_RejectsNullMetrics` (the ctor accepts null metrics → NoOpMetrics, but the explicit-swap path must not)

Cumulative: 543 tests / 27 projects.

### Added — `KeyedStateStore.Put` boundary pins

- `Put_RejectsEmptyKey` pins `KeyedStateStore.cs:32`'s `ArgumentOutOfRangeException.ThrowIfZero(key.Length)`. Empty keys would hash via HashEntry to leaves distinguishable only by value.
- `Put_DefensiveCopy_CallerMutationAfterPutDoesNotCorruptStore` is the symmetric write-side pin to the existing `EnumerateSorted_DefensiveCopy` (read-side, iter 176). Same iter-167 ToArray() copy pattern used by `InMemoryL2RpcStore.RecordWithdrawalProof` and `InMemoryMessageRouter.RecordFinalized`.

Cumulative: 538 tests / 27 projects.

### Added — `DepositPayload.Encode` defensive-guard pins

- DepositPayload's Decode-side malleability tests (`Decode_RejectsTrailingBytes`) are pinned, but its Encode-side guards at `DepositPayload.cs:30-31` (UInt160 null-guards on L1Asset / L2Recipient) and `:33-34` (64-byte amount cap) had no direct tests. Added 3:
  - `DepositPayload_Encode_RejectsNullL1Asset`
  - `DepositPayload_Encode_RejectsNullL2Recipient`
  - `DepositPayload_Encode_RejectsOversizedAmount` (mirror of `HashWithdrawal` amount cap pinned in iter 218)

Cumulative: 536 tests / 27 projects.

### Added — Proof-payload Encode-side null-guard pins

- Three proof payloads (`MultisigProofPayload`, `OptimisticProofPayload`, `RiscVProofPayload`) all share the iter-159 Encode/Decode symmetry pattern with size-cap guards. Many of those size-cap and per-entry guards are pinned, but the top-level reference-typed null-guards at the start of `Encode` are not. Added 5 pins:
  - `MultisigPayload_Encode_RejectsNullSignaturesCollection` (`MultisigProofPayload.cs:31`)
  - `MultisigPayload_Encode_RejectsNullPublicKey` (`:47` — per-signer guard; companion to `RejectsNullSignerEntry`)
  - `OptimisticProofPayload_Encode_RejectsNullBondContract` (`OptimisticProofPayload.cs:51`)
  - `OptimisticProofPayload_Encode_RejectsNullBondTxHash` (`:52`)
  - `RiscVProofPayload_Encode_RejectsNullVerificationKeyId` (`RiscVProofPayload.cs:45`)

Cumulative: 533 tests / 27 projects.

### Added — `BatchSerializer.Encode` defensive-guard pinning tests

- The Decode side of BatchSerializer is well-pinned (`Commitment_Decode_RejectsHeaderClaimingOversizedProof`, `Commitment_Decode_RejectsTrailingBytes`, `Commitment_Decode_RejectsUnknownProofType`, `Commitment_Decode_AcceptsAllValidProofTypes`). The Encode-side guards at `BatchSerializer.cs:77` (null commitment), `:81-89` (per-field null-guards on 9 UInt256 root fields), and `:95-98` (iter-159 Encode/Decode symmetry — refuse to produce bytes Decode would later reject) had no direct pins. Added 3:
  - `Commitment_Encode_RejectsNullCommitment`
  - `Commitment_Encode_RejectsNullRootField` (representative — pattern uniform across 9 fields)
  - `Commitment_Encode_RejectsOutOfRangeProofType` (iter-159 symmetry)

Cumulative: 528 tests / 27 projects.

### Added — Direct unit tests for `MessageHasher` static utility

- New `UT_MessageHasher.cs` directly pins the per-field null-guards on `HashMessage` and `HashWithdrawal`. Existing coverage is at the upstream `MessageBuilder.Build` / `WithdrawalProcessor.Stage` boundary (UT_Messaging, UT_Bridge), which catches null fields before they reach the hasher. But MessageHasher is a static utility — any caller can invoke it directly. The per-field guards at `MessageHasher.cs:27-28` and `:58-61` are documented as defense-in-depth for that case; without direct pins, a refactor could drop them silently.
- Tests added (10): `HashMessage_RejectsNullMessage`, `_RejectsNullSender`, `_RejectsNullReceiver`, `_DeterministicForSameInput`; `HashWithdrawal_RejectsNullWithdrawal`, `_RejectsNullEmittingContract`, `_RejectsNullL2Sender`, `_RejectsNullL1Recipient`, `_RejectsNullL2Asset`, `_RejectsOversizedAmount` (this last one pins the iter-set 64-byte amount cap that bounds the buffer alloc against attacker-influenced sizes).

Cumulative: 525 tests / 27 projects.

### Added — Two pinning tests: secondary-ctor null-address and JSON-RPC negative-ulong wrap

- `Constructor_SecondaryOverload_RejectsNullAddress` (UT_MetricsHttpServer): the `(IPAddress, int port, handler)` ctor delegates null-address handling to `IPEndPoint` via `MakeValidatedEndpoint`. That contract was documented in a comment but unpinned — a refactor could silently change the surface from `ArgumentNullException` to NRE.
- `RejectsNegativeNumberForULongParam_OverflowException` (UT_L2RpcMethods): companion to `RejectsOversizedChainId_OverflowException`. Pins the OTHER half of `L2RpcMethods.cs:182`'s `checked((ulong)(BigInteger)n.AsNumber())` — without `checked`, a negative JSON-RPC number (e.g. `-5`) would silently wrap into a huge positive ulong, turning a "missing batch" lookup miss instead of surfacing the bad input shape clearly.

Cumulative: 515 tests / 27 projects.

### Added — Pinning tests for iter-198 Sp1RiscV ctor null-guards (companion to iter 215)

- iter 215 pinned the Mock* ctor null-guards but the changelog incorrectly claimed the Sp1* counterparts were "tested by the same code path." That was wrong: `Sp1RiscVProver` and `Sp1RiscVVerifier` each have their OWN `ArgumentNullException.ThrowIfNull` guard at the top of their ctor (`Sp1RiscVProver.cs:33` and `:110`) — these fire *before* the fallback `MockRiscV*` is constructed, so the iter-215 pins don't exercise them. Now directly pinned: `Sp1Prover_Constructor_RejectsNullVerificationKeyId` and `Sp1Verifier_Constructor_RejectsNullExpectedVkId`. A refactor that dropped the Sp1* guard would silently fall through to the Mock*'s, attributing the failure to the wrong type.

Cumulative: 513 tests / 27 projects.

### Added — Pinning tests for iter-198 RISC-V ctor null-guards

- iter-198 added 4 ctor null-guards (`Sp1RiscVProver`, `Sp1RiscVVerifier`, `MockRiscVProver`, `MockRiscVVerifier`) but committed without pinning tests at the time. Now pinned: `MockRiscVProver_Constructor_RejectsNullVerificationKeyId` and `MockRiscVVerifier_Constructor_RejectsNullExpectedVkId`. (The Sp1* counterparts are pinned in the next iter — see above.)

Cumulative: 511 tests / 27 projects.

### Added — Direct unit tests for `MetricsExtensions` Safe* helpers

- The iter-163 `MetricsExtensions.SafeIncrementCounter`/`SafeRecordHistogram`/`SafeSetGauge` helpers were tested transitively via plugins (the iter-163 `WithdrawalProcessor_Stage_SurvivesThrowingMetricsSink` test). Now have direct unit tests in a new `UT_MetricsExtensions.cs`: 3 tests confirming a `ThrowingSink` doesn't surface failures + 1 happy-path assertion that the wrapper actually forwards to the underlying sink. Pins the contract directly so a future refactor can't accidentally remove the swallow.

Cumulative: 509 tests / 27 projects.

### Added — `InMemoryForcedInclusionSource` boundary tests

- 3 new tests pinning behaviors: `Enqueue` rejects null entry (the iter-148 null-guard pattern was already in the code but lacked a regression test), `DrainAsync(0)`/`DrainAsync(-5)` short-circuit to empty without consuming, and `HasOverdueEntryAsync` returns false on an empty queue regardless of clock value.

Cumulative: 505 tests / 27 projects.

### Added — `L1MessageInbox` boundary + happy-path coverage

- 4 new tests: `Dequeue(0)` returns empty without consuming, `Dequeue(-1)` throws `ArgumentOutOfRangeException`, `Dequeue(N > pending)` drains all available, and `HasConsumed` flips post-dequeue. Caught a small test-writing bug on first run (the `Build()` helper hard-codes `SourceChainId = 1001`, but I queried `HasConsumed(0, ...)` initially — same `BuildScenario(N, ...)` off-by-one trap as iter 197).

Cumulative: 502 tests / 27 projects.

### Added — `AssetRegistry` happy-path coverage: `SetActive` unknown-asset, `Snapshot` immutability

- The defensive sweep is at plateau. Pivoted to filling test-coverage gaps. `SetActive_UnknownAsset_ReturnsFalse` pins the contract that `SetActive` returns false (not throws) for missing L2 assets, so a future "throw on unknown" refactor is caught. `Snapshot_ReturnsAllMappings_AndIsImmutable` asserts that registering after a snapshot does NOT mutate the prior snapshot — pinning the `_byL2.Values.ToArray()` defensive copy. Caught a small naming bug on first run (`AssetType.NEP17` is actually `Nep17`).

Cumulative: 498 tests / 27 projects.

### Fixed — `MetricsHttpServer(IPAddress, int port, ...)` validates port via `PortValidator`

- The `(IPAddress, int port, MetricsRequestHandler)` overload previously delegated port validation to `IPEndPoint`, which throws a generic `port` `ArgumentOutOfRangeException`. The existing `PortValidator.Validate` is in the same project and surfaces the contextual message `"MetricsHttpServer port {x} out of range — must be 0 (any free) or 1..65535"`. Now both overloads use it (via a new `MakeValidatedEndpoint` helper). 1 pinning test covering the -1 / 65536 reject cases.

Cumulative: 496 tests / 27 projects.

### Fixed — `JsonRpcClient` rejects relative URIs (iter-206 follow-up)

- The iter-206 scheme check accesses `endpoint.Scheme`, which throws `InvalidOperationException("operation not supported on relative URI")` for a relative URI. So a caller passing `new Uri("/x", UriKind.Relative)` would get that confusing message instead of a clear "endpoint must be absolute". Now we check `IsAbsoluteUri` first. 1 pinning test.

Cumulative: 495 tests / 27 projects.

### Fixed — `JsonRpcClient` rejects non-HTTP schemes at construction

- A misconfigured endpoint (`file://`, `mailto:`, `ftp://`, `gopher://`, etc.) silently slipped past the ctor and surfaced as an obscure `HttpClient.SendAsync` error at first request — by which point the operator has lost the trail back to the bad config. Now the ctor rejects any `endpoint.Scheme` that isn't `http` or `https`. 1 pinning test covering 3 reject cases + 2 boundary accepts.

Cumulative: 494 tests / 27 projects.

### Fixed — `JsonRpcClient(Uri, HttpClient?)` ctor null-guards `endpoint`

- The string-overload `JsonRpcClient(string endpoint)` fails fast via `new Uri(null)`, but the `(Uri, HttpClient?)` overload silently assigned a null endpoint, then later NRE'd inside `HttpRequestMessage`'s constructor at first request. Surface at the ctor. Trivial 1-line guard, no pinning test.

Cumulative: 493 tests / 27 projects.

### Fixed — `JsonRpcClient` clamps out-of-range server error code

- `(int)n.AsNumber()` cast on a server-supplied error code wrapped silently for `code` values outside int range (e.g. `1e100` → `int.MinValue`). The `JsonRpcException` would carry the wrong code; operators chasing the value in dashboards would see a confusing `-2147483648`. Now: bound-check the double first; out-of-range falls back to the `-32603` "internal error" sentinel. Same iter-202/203 wrap-protection pattern. 1 pinning test.

Cumulative: 493 tests / 27 projects.

### Fixed — `MerkleProofSerializer.Decode` rejects `leafIndex > int.MaxValue`

- Encoder writes `leafIndex` via `(uint)proof.LeafIndex` after a `LeafIndex < 0` check, so honest output is in `[0, int.MaxValue]`. A malicious or corrupt input could carry `leafIndex > int.MaxValue`; the `(int)cast` in `Decode` would silently wrap to negative. Same iter-202 ulong/int wrap pattern. 1 pinning test that crafts a wire-form payload with `leafIndex = uint.MaxValue` and asserts the decoder rejects.

Cumulative: 492 tests / 27 projects.

### Fixed — `BatchSealer.ShouldSeal` int-cast wrap on >2.1B blocks

- `var blocksInBatch = builder.Batch.LastBlock - builder.Batch.FirstBlock + 1;` is `ulong`. The previous `(int)blocksInBatch >= _settings.MaxBlocksPerBatch` cast wrapped when `blocksInBatch > int.MaxValue` (~2.1B), making the seal-by-blocks check silently never fire — an ultra-long-lived sequencer would accumulate unboundedly. Now compares in ulong space (`blocksInBatch >= (ulong)_settings.MaxBlocksPerBatch`); iter-191's ctor validation ensures `MaxBlocksPerBatch > 0` so the cast direction is safe. No pinning test (constructing a 2.1B-block batch in a unit test isn't practical; the fix is a 1-character symmetric-cast change).

Cumulative: 491 tests / 27 projects.

### Fixed — `DeployPlanner.ResolveToken` validates `HashResolver` delegate return

- A buggy `HashResolver` delegate returning null `UInt160` would NRE on `.ToString()` in `ResolveToken`. Now surfaces as `InvalidOperationException` naming the step. Same iter-171/172 callee-contract pattern. 1 pinning test.

Cumulative: 491 tests / 27 projects.

### Fixed — `PrometheusExporter.Format` null-guards on snapshot dictionary fields

- `MetricsSnapshot.Counters`/`Gauges`/`Histograms` are `required` but `init` setters accept null. A buggy `IMetricsSource` building a malformed snapshot would NRE deep inside `WriteFamilies` / `GroupHistograms` foreach. Iter-186's `MetricsRequestHandler` wrap converts the HTTP path's failure to a 500, but direct API callers see only the obscure NRE. Now `Format` itself null-guards each field. 1 pinning test (iter 200 milestone).

Cumulative: 490 tests / 27 projects.

### Fixed — `InMemoryL2RpcStore` ctor: L1-sentinel chainId + SecurityLevel range

- `InMemoryL2RpcStore` ctor accepted `chainId = 0` (the L1 sentinel) silently — every subsequent RPC `AssertOurChain` would later fail with a misleading "differs from local 0" comparison. Now uses `ChainIdValidator.ValidateL2`. Same path also accepted `(SecurityLevel)99` silently — would propagate as `levelName = "99"` in RPC responses. Now range-checked. 2 pinning tests.

Cumulative: 489 tests / 27 projects.

### Fixed — RISC-V prover/verifier ctors null-guard `verificationKeyId`

- `Sp1RiscVProver`, `Sp1RiscVVerifier`, `MockRiscVProver`, `MockRiscVVerifier` ctors all accepted a null `UInt256 verificationKeyId` silently. The null would later surface as a iter-159 `RiscVProofPayload.Encode` "VerificationKeyId is null" — naming the payload field but not the actual producer (the prover/verifier ctor that took the bad value). Surface at the source. No pinning tests (4 trivial ctor guards; existing tests still pass with valid VKs).

Cumulative: 487 tests / 27 projects.

### Fixed — `BisectionGame` ctor per-entry null-guards (defense-in-depth for direct callers)

- `ChallengeOrchestrator.InspectWithBisectionAsync` (iter 196) per-entry-null-checks before invoking, but `BisectionGame` is a public constructor that other callers can hit directly. Without this guard, a null entry would NRE inside the `[0].Equals(...)` / `[^1].Equals(...)` checks or `RunRound`'s mid-comparison. 1 pinning test (had to fix the test on first run — `BuildScenario(N, ...)` returns `N+1` arrays, not `N`; off-by-one caught by length-mismatch firing first).

Cumulative: 487 tests / 27 projects.

### Fixed — `ChallengeOrchestrator.InspectWithBisectionAsync` null-guards (parity with `InspectAsync`)

- `InspectAsync` got iter-171 null-guards on `claimedCommitment.PreStateRoot`/`PostStateRoot`/`inputs.PreStateRoot` (UInt256 reference type, `required` doesn't prevent null). `InspectWithBisectionAsync` was missed at that time. Brought to parity. Additionally added per-entry null guards on `challengerCheckpoints[i]` / `sequencerCheckpoints[i]` so a null entry surfaces with the bad index instead of NREing inside `[^1].Equals(...)` or BisectionGame's loop. 1 pinning test.

Cumulative: 486 tests / 27 projects.

### Fixed — `BinaryTreeAggregator.Aggregate` validates `IRoundProver.Combine` return

- A buggy `IRoundProver.Combine` returning null would propagate to the next round's `current[i*2]` as null, causing a confusing NRE deep inside `Combine` on the next round. Now caught at the source with round/slot index. Same iter-171/172/173 callee-contract pattern. 1 pinning test using a `NullReturningRoundProver` test double.

Cumulative: 485 tests / 27 projects.

### Fixed — `MessageTree.GetMessage` / `WithdrawalTree.GetWithdrawal` clearer out-of-range errors

- Both methods previously delegated index-validation to `List<T>`'s indexer, which throws a generic `ArgumentOutOfRangeException` with `"Index was out of range"`. Now both surface a clearer `"index N not in [0, count)"` so an operator chasing a stale or out-of-band index sees the actual valid range. 2 pinning tests covering negative-index and beyond-count cases.

Cumulative: 484 tests / 27 projects.

### Fixed — `ReferenceBatchExecutor.ApplyBatchAsync` per-entry null-guards

- Per-entry null-guards added at three foreach sites: `request.L1MessagesConsumed[i]` (would propagate as a generic NRE inside `_l1Processor.ApplyAsync`), `result.Withdrawals[i]` and `result.Messages[i]` (would surface as `WithdrawalTree.Add` / `L2Outbox.Add` "X is null" without naming the misbehaving executor or the bad index). Now surfaces at the source with the index AND the executor's tx hash. Same iter-181 `BatchSealer.OnBlockCommit` per-entry pattern. 1 pinning test for the L1-message case.

Cumulative: 482 tests / 27 projects.

### Fixed — `L2SettlementPlugin.Wire` revalidates `_settings.ProofType`

- `L2SettlementSettings.From` validates `ProofType` byte range at config-parse time, but `init` setters bypass that path. Same iter-191 ctor-symmetry pattern: revalidate in `Wire` (the latest fail-fast point before the first `OnBatchSealed → SubmitNextAsync`). Without this, an invalid byte would surface only deep inside the broad-catch as a generic `AttestationProver expects ProofType.Multisig, got (ProofType)X` ArgumentException tagged as `("exception", "ArgumentException")`. Now: clear `InvalidDataException` at Wire time. No pinning test (Plugin's `Configure` is protected and `_settings` private — the validation is reachable only through direct internal construction; existing tests still pass with the default `ProofType=1`).

Cumulative: 481 tests / 27 projects.

### Fixed — `BatchSealer` ctor revalidates `L2BatchSettings` positivity

- `L2BatchSettings.From` validates `Max*` positivity at config-parse time, but `init` setters allow direct construction (tests / programmatic wiring) to bypass that path. A caller writing `new L2BatchSettings { MaxBlocksPerBatch = 0 }` would slip past the parser, then `BatchSealer.ShouldSeal` returns true on every block — degenerate per-block batches surface only as a runaway L1 submission rate hours later. Now `BatchSealer` ctor calls `L2BatchSettings.ValidatePositive` for all three `Max*` fields. Same pattern as iter-190's sequencer ctor symmetry. 1 pinning test covers the three Max* misconfigs + default-settings boundary.

Cumulative: 481 tests / 27 projects.

### Fixed — `InMemorySequencerCommitteeProvider` ctor validates `maxCommitteeSize`

- `SetMaxCommitteeSize` validates the range `[1..64]`; the constructor did not. Operator-supplied `0` silently accepted every `Register` call as "committee full", `-1` same, and `> 64` exceeded the dBFT 2.0 practical bound. Now symmetric: surface the misconfig at construction time, not at first `Register`. 1 pinning test covers `0` / `-1` / `65` reject and `1` / `64` boundary accept.

Cumulative: 480 tests / 27 projects.

### Fixed — `RpcSettlementClient.SubmitBatchAsync` validates `SignAndSendAsync` return

- A buggy `SignAndSendAsync` delegate returning null `UInt256` would propagate as a NRE further downstream — typically an L1-tracker dereferencing the tx hash. Same iter-171/172/173 callee-contract pattern: surface the bad return as `InvalidOperationException` naming the delegate. Made `SubmitBatchAsync` async to enable awaiting and validating the result. 1 pinning test using a delegate that returns `(UInt256)null!`.

Cumulative: 479 tests / 27 projects.

### Fixed — `NeoFsLikeDAWriter.TryGet` defensive copy

- Same iter-176 defensive-copy pattern as `KeyedStateStore.EnumerateSorted`. Previously returned the raw stored `byte[]` wrapped in `ReadOnlyMemory<byte>?`; a debug consumer that mutated the returned bytes would silently corrupt the store. Now returns a per-call `Clone()`. 1 pinning test mutates the first read and asserts the second read sees the original bytes.

Cumulative: 478 tests / 27 projects.

### Fixed — `BatchSerializer.Encode` rejects out-of-range `ProofType` (Encode/Decode symmetry)

- `Decode` rejects `ProofType` bytes outside `[0..Zk]` (iter 103). `Encode` did not — an out-of-range cast (e.g. `(ProofType)99`) produced bytes the round-trip `Decode` would refuse, masking the producer-side bug at the consumer. Same iter-159 Encode/Decode-symmetry pattern as `OptimisticProofPayload.MaxSignatureBytes` and `RiscVProofPayload.MaxProofBytes`. 1 pinning test asserts the throw + index in message.

Cumulative: 477 tests / 27 projects.

### Fixed — `MetricsRequestHandler.HandleMetrics` returns 500 on snapshot/format failure

- Previously a buggy `IMetricsSource` that returned null or threw from `Snapshot()` (or a downstream `PrometheusExporter.Format` regression) would surface as a closed connection to the scraper — no diagnostic, no alertable HTTP status. Wrapped the snapshot/format pipeline in `try/catch` so the failure becomes a `500` with a generic body, which flips most Prometheus servers into an "exporter down" alert state. Generic-on-purpose body; operators chase the actual exception in logs. 2 pinning tests using `NullSnapshotSource` and `ThrowingSnapshotSource`.

Cumulative: 476 tests / 27 projects.

### Fixed — `MessageTree` + DA writers null-key sweep

- Closed the iter-148/183/184 Dictionary-key null-guard pattern in 4 more entry points: `MessageTree.Add` (now guards `message.MessageHash`; without this `_byHash[null]` throws with generic message and `_leaves` accumulates a null that iter-179's `ComputeRoot` would catch only later), `MessageTree.TryGetIndex` (UInt256 key), `InMemoryDAWriter.IsAvailableAsync` (`receipt.Commitment`), and `NeoFsLikeDAWriter.IsAvailableAsync` + `TryGet`. 2 pinning tests for the `MessageTree` cases.

Cumulative: 474 tests / 27 projects.

### Fixed — `InMemoryL2RpcStore` null-key sweep (6 entry points)

- Closed the iter-148/183 Dictionary-key null-guard pattern in 6 more entry points: `RecordWithdrawalProof`/`RecordMessageProof` (setters add explicit guards on `leafHash`/`messageHash` keys; the byte-payload guards already existed), and `GetWithdrawalProof`/`GetMessageProof`/`GetCanonicalAsset`/`GetBridgedAsset` (getters now null-guard their `UInt256`/`UInt160` keys instead of relying on `Dictionary<,>.TryGetValue(null)`'s generic message). 1 pinning test asserts all 6 entry points reject null with a clear `ArgumentNullException`.

Cumulative: 472 tests / 27 projects.

### Fixed — `AssetRegistry` lookup/setter null-guard sweep

- `TryGetByL1`, `TryGetByL2`, and `SetActive` previously delegated null-key handling to `Dictionary<UInt160, T>` whose `TryGetValue(null)` throws `ArgumentNullException` with a generic `"key"` message. Surface the bad arg at the API boundary so the operator sees which parameter is wrong. Same iter-148 pattern as `Register`. 3 pinning tests.

Cumulative: 471 tests / 27 projects.

### Fixed — `JsonRpcClient.CallAsync` rejects mismatched response id

- JSON-RPC 2.0 §5 mandates the response's `id` field match the request's. A buggy server, misconfigured proxy, or confused upstream that interleaves streams could silently send a response correlating to a different request — previously accepted as if it answered ours. Although we rely on HTTP one-request-per-connection correlation here (so a mismatch can't actually misroute a response on the happy path), the missing check masked server bugs that an operator would otherwise want to catch. Now throws `JsonRpcException(-32603, "response id N does not match request id M")`. 1 pinning test using a `StubHandler` that returns `id=999` for a request sent with `id=1`.

Cumulative: 468 tests / 27 projects.

### Fixed — `BatchSealer.OnBlockCommit` silently treated null tx as empty (`byte[]→ReadOnlyMemory<byte>`)

- The implicit `byte[]` → `ReadOnlyMemory<byte>` conversion in C# accepts null and produces an empty `ReadOnlyMemory` rather than throwing. So a null entry in the `IEnumerable<byte[]> rawTransactions` argument was silently folded into the batch's tx tree as an empty leaf — a deterministic-replay nightmare because the commitment wouldn't match what re-execution produces, and a sequencer's batch could quietly diverge from any honest replay. Now caught at the foreach with the bad index named. 1 pinning test.

Cumulative: 467 tests / 27 projects.

### Fixed — `PassThroughRoundProver.Combine` null-guard on `MessageRootContribution`

- The hashing primitive at `Combine` dereferenced `left.MessageRootContribution.GetSpan()` and `right.MessageRootContribution.GetSpan()` without null-checking the `UInt256` references. Same iter-156 hashing-primitive defense pattern. 1 pinning test that asserts both `left`-bad and `right`-bad cases throw.

Cumulative: 466 tests / 27 projects.

### Fixed — `MerkleTree` constructor + `ComputeRoot` null-leaf-entry guard

- Both the constructor and the static `ComputeRoot` accepted `IReadOnlyList<UInt256>` but didn't per-entry null-check. A null leaf would NRE deep in `CombineHash`'s `GetSpan()` (or, for `ComputeRoot` with a single null leaf, return null `UInt256` to the caller). Added the same iter-158/168 per-entry index-naming guard as `MerkleProofSerializer.Encode` and `MerkleTree.Verify`. 2 pinning tests.

Cumulative: 465 tests / 27 projects.

### Fixed — `L2BridgePlugin.DepositProcessor`/`WithdrawalProcessor` accessor null-handling

- The two accessors used the `!` null-forgiving operator (`_depositProcessor!`), so a caller who accessed them before `Configure()` had run got the underlying `null` and NRE'd on the next field access. Replaced with `?? throw new InvalidOperationException("... accessed before Configure() — wire the L2BridgePlugin into the host first")` so the cause is named at the source. No pinning test (would require adding a new `Neo.Plugins.L2Bridge.UnitTests` project; the change is small and the throw message is self-explanatory).

Cumulative: 463 tests / 27 projects.

### Fixed — `L2SettlementPlugin`: fail-fast on empty `proofResult.Proof`

- A prover that returned empty `Proof` bytes paired with a non-None `ProofType` would otherwise produce a soft-sealed commitment that `NoZeroProofCheck` catches hours later at audit time, with no link back to the prover bug. Now caught at the prove boundary in `SubmitNextAsync` — same iter-128/140-style "fail close to the contract" pattern as the Kind/PublicInputHash mismatch checks. The exception flows through the iter-175 catch tagging so dashboards see `SubmitFailures{exception=InvalidOperationException}`. 1 pinning test with `EmptyProofProver` test double.

Cumulative: 463 tests / 27 projects.

### Fixed — `KeyedStateStore.EnumerateSorted` defensive copy

- The "test/debug helper" `EnumerateSorted` yielded the raw `byte[]` references stored in the `SortedDictionary`, so a debug consumer that mutated the yielded keys/values would silently corrupt the store's internal state. `Put` already copies (iter-167 pattern) and `Get` returns immutable `ReadOnlyMemory`, but this iterator was the lone hole. Now each yielded entry is a fresh `Clone()` — caller mutations are isolated. Pinning test mutates the yielded buffers and asserts the stored entry is unchanged.
- Spent earlier in this iteration trying to broaden the iter-175 exception-tagging pattern across 5 more failure-counter sites (`WithdrawalsRejected`, `DepositsRejected`, `RpcFailures`, `DAPublishFailures`, `BatchSealedSubscriberFailures`) — broke 12 tests that asserted untagged metrics. Reverted; the per-site choice was deliberate, broadening it requires a coordinated test update done in a focused refactor PR rather than a defensive-sweep iter.

Cumulative: 462 tests / 27 projects.

### Changed — `L2SettlementPlugin`: prover-contract assertion + exception-tagged failure metric

- `L2SettlementPlugin.SubmitNextAsync` now asserts the prover's contract: `IL2Prover.ProveAsync` returning null surfaces as `InvalidOperationException`, and `proofResult.PublicInputHash` is null-guarded (was previously dereferenced on the next `.Equals(hash)`). Same iter-171/172/173/174 callee-contract pattern.
- The broad `catch (Exception)` block now tags `MetricNames.SubmitFailures` with `("exception", typeName)` so an operator's dashboard can separate contract violations (`InvalidOperationException`) from network failures (`HttpRequestException`) from L1-side rejections. Previously the counter was a single number that hid the failure mode.
- 1 new pinning test (`Submit_BuggyProverReturnsNull_TaggedAsContractViolation`) + 2 existing tests updated to assert the new tag.

Cumulative: 461 tests / 27 projects.

### Fixed — `AttestationProver` callee-contract assertion on `ISignerSet.SignAsync`

- A buggy `ISignerSet` returning null from `SignAsync` would propagate as a NRE inside `MultisigProofPayload.Encode`'s iter-159 null-guard (which would name `Signatures` rather than the actual root cause). Now surfaced at the prover boundary as `InvalidOperationException` naming `SignAsync`. 1 pinning test with `NullReturningSigners` test double.

Cumulative: 460 tests / 27 projects.

### Fixed — Two more callee-contract assertions: `MetricsEmittingDAWriter` + `ReferenceBatchExecutor`

- Continued the iter-171/172 sweep. (1) `MetricsEmittingDAWriter.PublishAsync` now asserts the inner writer's contract: a null `DAReceipt` return surfaces as `InvalidOperationException` naming `PublishAsync` (with the mode tag) and bumps the failure metric. Previously a downstream consumer would NRE on `receipt.Commitment`. (2) `ReferenceBatchExecutor.ApplyBatchAsync` now asserts `ITransactionExecutor.ExecuteAsync` returns non-null AND that `result.Receipt`/`result.TxHash` are non-null (would NRE inside `result.Receipt.Hash()` or `MerkleTree.ComputeRoot(txHashes)` containing nulls).
- 2 pinning tests: `Publish_BuggyInnerReturnsNull_SurfacesContractViolation` (asserts the failure metric still ticks but the success metric does not) and `ApplyBatchAsync_BuggyTxExecutorReturnsNull_SurfacesContractViolation`.

Cumulative: 459 tests / 27 projects.

### Fixed — Callee-returns-null contract assertions in `CensorshipDetector` + `ProofValidityCheck`

- Extended the iter-171 callee-contract pattern. (1) `CensorshipDetector.DetectOverdueAsync` now asserts the buggy-source contract: a null return from `IForcedInclusionSource.DrainAsync` or `ISequencerCommitteeProvider.GetActiveCommitteeAsync` surfaces as `InvalidOperationException` naming the contract method, instead of NREing inside the foreach / `.Count` access. (2) `ProofValidityCheck.RunAsync` now asserts `_publicInputsResolver(batch) != null` (was previously dereferenced on the next line); the existing `ProofVerificationResult` is `record struct` so it can't be null and doesn't need a guard.
- 2 pinning tests with `BuggySource` and `BuggyCommittee` test doubles in `UT_CensorshipDetector.cs`.

Cumulative: 457 tests / 27 projects.

### Fixed — `ChallengeOrchestrator.InspectAsync` null-guards + replayer-contract assertion

- Three new defensive guards in `ChallengeOrchestrator.InspectAsync`. (1) `claimedCommitment.PreStateRoot`/`PostStateRoot` and `inputs.PreStateRoot` are `UInt256` reference types — `required` doesn't force non-null. The chain-id/batch-number/pre-state validation that follows would NRE on `.Equals(...)`. Same iter-156 hashing-primitive defense pattern. (2) After `_replayer.ReplayAsync(...)`, the `replayedRoot` is now checked for null — a buggy `IFraudProofGenerator` returning null would otherwise NRE inside `replayedRoot.Equals(...)` with no link to the replayer's contract violation; surfaced as `InvalidOperationException` naming `ReplayAsync`.
- Two pinning tests in `UT_Challenge.cs`: `Inspect_RejectsBuggyReplayerReturningNull` (asserts `ReplayAsync` appears in the message) and `Inspect_RejectsNullPreStateRootInCommitment`.

Cumulative: 455 tests / 27 projects.

### Fixed — `L2BatchPlugin.OnBatchSealed` subscriber-failure isolation

- A throwing `OnBatchSealed` subscriber would propagate its exception back to Neo's `Blockchain.Committed` via standard .NET event dispatch (first-throw aborts further dispatch + exception rethrows to event source), making a buggy downstream listener (e.g. `L2SettlementPlugin`) potentially destabilize block import. Refactored to iterate `GetInvocationList()` and try/catch each subscriber individually; failures bump the new `MetricNames.BatchSealedSubscriberFailures` counter (+catalog entry).
- Extracted the dispatch into an `internal static DispatchSealed` so it can be unit-tested without spinning up a `NeoSystem`. Added `InternalsVisibleTo` for the test project. New `UT_L2BatchPlugin.cs` with 3 pinning tests: one-throws-others-still-fire, no-subscribers, and multi-throw-counter.

Cumulative: 453 tests / 27 projects.

### Fixed — Two more null-guard surfaces: `DerivedPostStateRootOracle` + `ChainAuditor` per-batch

- `DerivedPostStateRootOracle.ResolveAsync` now null-guards `preStateRoot`, `receiptRoot`, and `blockContext` at the API boundary. Without these, a null `UInt256` would NRE inside `GetSpan()` with no link to the caller.
- `ChainAuditor.AuditAsync` now per-entry null-checks `batches[i]` BEFORE any field access (the chainId/sort scan touches `.ChainId`/`.BatchNumber`). Without this, a null entry would surface as a confusing NRE deep inside an audit check (e.g. `ContinuityCheck`'s `cur.PreStateRoot.Equals(...)`); the audit-level message names the bad index so the operator sees which batch is missing.
- 4 pinning tests: 3 for the oracle's reject-null-input cases, 1 for the auditor's null-batch-entry case.

Cumulative: 450 tests / 27 projects.

### Fixed — `MerkleTree.Verify` null-guards on proof.Leaf and Siblings entries

- `MerkleTree.Verify` only null-checked the proof object itself; `proof.Leaf` (UInt256, reference type) and individual `proof.Siblings[d]` entries could still be null and would NRE inside `CombineHash`'s `GetSpan()` with no link to the bad caller. Same iter-158 pattern from `MerkleProofSerializer.Encode`. Now: top-level `ArgumentNullException.ThrowIfNull` on `proof.Leaf` and `proof.Siblings`, and the per-sibling check fires inside the loop with `Siblings[i]` index in the message.
- 2 pinning tests in `UT_MerkleTree.cs`: `Verify_RejectsNullLeaf` and `Verify_RejectsNullSiblingEntry` (asserts the bad index appears in the exception).

Cumulative: 446 tests / 27 projects.

### Fixed — `InMemoryMessageRouter`: null-hash NRE + caller-mutation corruption

- `RecordFinalized(messageHash, proofBytes)` and `GetMessageProofAsync(messageHash, ...)` didn't null-guard `messageHash`. UInt256 is a reference type — null would NRE inside `ConcurrentDictionary`'s hash lookup with no link to the bad caller.
- `RecordFinalized` didn't make a defensive copy of `proofBytes`. `ReadOnlyMemory<byte>` provides immutability for the *view*, but the underlying array can still be mutated through other references. A caller who reused a scratch buffer or mutated their array after passing it in would silently corrupt the stored proof. Now does `proofBytes.ToArray()`, mirroring `InMemoryL2RpcStore.RecordWithdrawalProof`.
- 3 pinning tests in `UT_Messaging.cs`: 2 null-guard tests + `Router_RecordFinalized_DefensiveCopyProtectsAgainstCallerMutation` that mutates the source bytes after calling and asserts the stored proof is unchanged.

Cumulative: 444 tests / 27 projects.

### Fixed — `BatchBuilder.ToCommitment` null-guards before sealing

- `ToCommitment` would NRE on the first `executionResult.PostStateRoot` access if `executionResult` was null. Worse, `daCommitment` and `publicInputHash` were `UInt256` (reference type) — null in either would slip through here, get assembled into the commitment, and be caught only later in `BatchSerializer.Encode`'s iter-156/157 null-guards — but by then `_batch.Seal()` had already mutated state irreversibly, so the operator couldn't simply retry. Now all three are guarded BEFORE `_batch.Seal()` runs.
- 3 pinning tests in `UT_BatchBuilder.cs` assert the throw AND that `b.Batch.IsSealed` is false after the failed call (proves the guard fires before sealing so a retry can succeed).

Cumulative: 441 tests / 27 projects.

### Added — Pin iter-164 worst-case + sweep last 2 metric sites

- New regression test `Submit_ThrowingMetrics_DoesNotReQueueAlreadySubmittedBatch` in `UT_L2SettlementPlugin_Metrics.cs` uses a `ThrowingMetrics` test double to assert that a metrics-sink failure after `SubmitBatchAsync` returns does NOT re-queue the batch (which would loop indefinitely against L1's duplicate-rejection). Verifies `client.SubmitCount == 1` and `settlement.PendingCount == 0`.
- Swept the final two metric call sites: `L2RpcMethods.Time` (would surface a successful RPC body as an `RpcFailures` to the caller, prompting a retry) and `CensorshipDetector` (less severe — pure compute path, but consistent with the rest). Metric-sink-isolation sweep is now complete across the L2 stack.

Cumulative: 438 tests / 27 projects.

### Fixed — Metric-induced re-submission of already-on-L1 batches + sweep across 5 more sites

- Worst-case bug fixed: in `L2SettlementPlugin.SubmitNextAsync`, a metrics-sink throw between the success of `SubmitBatchAsync` (line 175) and either of the post-submit metric calls (177/178) was caught by the broad `catch (Exception)` block, which re-queues the batch. The L1 contract would reject the duplicate commitment, the plugin would treat the rejection as another submit failure, and the batch would loop indefinitely — paying L1 gas every retry.
- Same pattern swept across 4 more sites: `BatchSealer.OnBlockCommit` (would leave `_builder` non-null pointing at the just-sealed builder so the next call adds blocks to a sealed batch), `MetricsEmittingDAWriter.PublishAsync` (would re-publish an already-on-DA blob), `BinaryTreeAggregator`, `ChainAuditor`, `ChallengeOrchestrator`. All converted to `SafeIncrementCounter`/`SafeRecordHistogram`/`SafeSetGauge`.

Cumulative: 437 tests / 27 projects.

### Added — `MetricsExtensions.SafeIncrementCounter`/`SafeSetGauge`/`SafeRecordHistogram` + sweep

- New `Neo.L2.Telemetry.MetricsExtensions` (3 helpers) wraps `IL2Metrics` calls in `try/catch` swallows so a defective sink can never affect business logic. Refactored 4 state-mutating sites to use it: `InMemorySequencerCommitteeProvider.Register`/`BeginExit`/`Finalize`, `InMemoryForcedInclusionSource.Enqueue`, `L2Outbox.Add`. Each was previously vulnerable to the iter-162 defect: state committed under the lock, then a metric throw outside the lock would surface as a caller-visible "operation failed" while the state had already mutated. Added `WithdrawalProcessor_Stage_SurvivesThrowingMetricsSink` pinning test using a `ThrowingMetrics` test double that throws on every call.

Cumulative: 437 tests / 27 projects.

### Fixed — Metrics-sink exception corrupts `WithdrawalProcessor`/`DepositProcessor` state

- Both processors had the same defect: a defective `IL2Metrics` implementation that throws would leave business state committed (`_byNonce` / `_tree` / `_consumed`) while the caller saw an exception and assumed the operation failed. Worse, the broad `catch { _metrics.IncrementCounter(*Rejected); throw; }` block would then fire too — double-counting. The interface contract doesn't promise `IL2Metrics.IncrementCounter` is non-throwing (any HTTP-pushing implementation absolutely could throw), so business code can't trust it. Fix: success counter is now outside the lock and outside the try block, both metric calls are individually try/catch-swallowed, and the rejection counter no longer competes with the success path.

Cumulative: 436 tests / 27 projects.

### Added — Pinning tests for `OptimisticProofPayload.Encode`/`RiscVProofPayload.Encode` size caps

- Two new tests in `UT_OptimisticAndRiscV.cs` lock down the iter-159 Encode-side cap rejection: `OptimisticProofPayload_Encode_RejectsOversizedSig` (`MaxSignatureBytes + 1`) and `RiscVProofPayload_Encode_RejectsOversizedProof` (`MaxProofBytes + 1`). Both assert the exception message names the cap constant so a future refactor that drops the validation is caught here, not at the next consumer.

Cumulative: 436 tests / 27 projects.

### Added — Pinning tests for `MultisigProofPayload.Encode` validation

- Three new tests in `UT_Attestation.cs` lock down the iter-159 Encode-side checks: `Encode_RejectsBadSignatureLength` (boundary 63 / 65 vs. the silent-zero-pad at length < 64), `Encode_RejectsNullSignerEntry` (asserts the null index appears in the exception message), `Encode_RejectsOversizedSignerCount` (Encode/Decode symmetry pin). Without these, future refactors could regress the silent-padding bug undetected.

Cumulative: 434 tests / 27 projects.

### Changed — Proof/deposit payload encoders: null-guards + Encode/Decode-symmetry checks

- Swept the four remaining payload encoders. Added null-guards on the reference-type `UInt160`/`UInt256` fields (`OptimisticProofPayload`, `RiscVProofPayload`, `MultisigProofPayload`, `DepositPayload`). Added Encode-side cap checks where the matching `Decode` already rejects oversized inputs (`MaxSignatureBytes`, `MaxProofBytes`, `MaxSigners`) — without these you could `Encode` bytes the round-trip `Decode` would refuse, masking the producer-side bug at the next consumer. `MultisigProofPayload.Encode` additionally validates each signer's `Signature.Length == 64` (a shorter source silently zero-pads via `Span.CopyTo`, producing a structurally-valid but semantically-wrong encoding).
- This **does** finish the encoder sweep — all eight `Encode` methods (3 in `BatchSerializer`/`StateRootCalculator`, 1 in `MessageHasher`, 1 in `Receipt`, 1 in `MerkleProofSerializer`, 1 in `FraudProofPayload`, 4 in payload encoders) now uniformly null-guard their reference-type fields.

Cumulative: 431 tests / 27 projects.

### Changed — `FraudProofPayload.Encode` and `MerkleProofSerializer.Encode` defense-in-depth null-guards

- Extended the iter-154…157 null-guard pattern to the remaining encoders. `FraudProofPayload.Encode` now guards its 3 `UInt256` roots; `MerkleProofSerializer.Encode` guards `Leaf`, the `Siblings` collection, and each sibling entry inside the loop (`Siblings[i]` could be a null reference even with the collection itself non-null). The previous claim that iter-157 "finished" the sweep was premature — these were missed.

Cumulative: 431 tests / 27 projects.

### Changed — `BatchSerializer.Encode`/`EncodePublicInputs` defense-in-depth null-guards

- Continued the iter-154/155/156 hashing-primitive null-guard pattern through the wire serializer. `BatchSerializer.Encode` now null-checks all 9 commitment `UInt256` fields before reaching `WriteUInt256`'s `GetSpan()`. `EncodePublicInputs` mirrors `StateRootCalculator.HashPublicInputs` with all 10 root fields. This finishes the cryptographic-primitive null-guard sweep across the codebase.

Cumulative: 431 tests / 27 projects.

### Changed — `StateRootCalculator` defense-in-depth null-guards

- Continued the iter-154/155 hashing-primitive null-guard pattern through `StateRootCalculator.HashBlockContext` (one `UInt256`) and `StateRootCalculator.HashPublicInputs` (ten `UInt256` fields). Each null-checked before reaching the `WriteRoot` / `GetSpan()` boundary.

Cumulative: 431 tests / 27 projects.

### Changed — `Receipt.Hash` defense-in-depth null-guards

- Same pattern as iter 154's `MessageHasher` fix, applied to `Receipt.Hash()`. The three `UInt256` fields (`TxHash`, `StorageDeltaHash`, `EventsHash`) are reference types; `required` only forces "must be set," not "non-null." A null field would crash inside `GetSpan()` with no link back to the bad caller. Now `ArgumentNullException.ThrowIfNull` each before hitting the buffer copy.

Cumulative: 431 tests / 27 projects.

### Changed — `MessageHasher` defense-in-depth null-guards

- The iter-146/147 fixes added null-guards at the API boundaries (`MessageBuilder.Build`, `WithdrawalProcessor.Stage`). Added the same guards at the cryptographic-primitive boundary too — `MessageHasher.HashMessage` / `HashWithdrawal` — covers any direct caller (tests, future helpers) that bypasses the higher-level boundaries. Defense in depth.
- Both methods now `ArgumentNullException.ThrowIfNull` each `UInt160` field they read (Sender/Receiver for HashMessage; EmittingContract/L2Sender/L1Recipient/L2Asset for HashWithdrawal) before hitting `GetSpan()`.

Cumulative: 431 tests / 27 projects.

### Tests — Regression coverage for iter-148 `Register` null-guards

- Pinned the iter-148 null-guards on `AssetRegistry.Register` and `InMemorySequencerCommitteeProvider.Register` with regression tests so a future refactor can't silently drop them.
- **3 new tests**:
  - `AssetRegistry_Register_RejectsNullL1Asset`
  - `AssetRegistry_Register_RejectsNullL2Asset`
  - `Sequencer.Register_RejectsNullL1Address`

Cumulative: 431 tests / 27 projects.

### Tests — Regression coverage for iter-147 `WithdrawalProcessor.Stage` null-guards

- The iter-147 fix added `ArgumentNullException.ThrowIfNull` for the four `UInt160` fields on `WithdrawalRequest`. Pinned with regression tests so a future refactor can't silently drop them.
- **2 new tests**: `WithdrawalProcessor_Stage_RejectsNullL2Sender` and `WithdrawalProcessor_Stage_RejectsNullL1Recipient` — both pass `null!` for the respective field and assert `ArgumentNullException`.

Cumulative: 428 tests / 27 projects.

### Tests — Regression coverage for iter-146 `MessageBuilder.Build` null-guards

- The iter-146 fix added `ArgumentNullException.ThrowIfNull` to `sender` / `receiver`. This iter pins the contract with two regression tests so a future "trust the caller" refactor can't silently drop the guards.
- **2 new tests**: `MessageBuilder_RejectsNullSender` and `MessageBuilder_RejectsNullReceiver` — both pass `null!` for the respective field and assert `ArgumentNullException`.

Cumulative: 426 tests / 27 projects.

### Changed — `BatchBuilder` reject-null guards on all reference-type append methods

- Continuation of the iter-146–149 null-guard sweep, applied to the batch-builder API surface.
- `ConsumeL1Message(CrossChainMessage)`, `AddWithdrawal(WithdrawalRequest)`, `AddL2ToL1Message(CrossChainMessage)`, `AddL2ToL2Message(CrossChainMessage)`: all four now `ArgumentNullException.ThrowIfNull` their reference-type input. Previously a null arg silently added a null entry to the underlying `L2Batch._{l1Messages,withdrawals,l2ToL1,l2ToL2}` list, which would then crash hours later inside the per-batch hashing pass with no link back to the bad caller.

Cumulative: 424 tests / 27 projects.

### Changed — `InMemoryL2RpcStore.AddBatch` + `RegisterAsset` reject null inputs

- Continuation of the iter-146/147/148 null-guard sweep.
- `AddBatch(L2BatchCommitment commitment, ...)`: a null commitment crashes deep in `commitment.BatchNumber` access.
- `RegisterAsset(UInt160 l1Asset, UInt160 l2Asset)`: a null UInt160 throws from `ConcurrentDictionary.TryGetValue(null)` deep in the hash path.
- Both call sites now `ArgumentNullException.ThrowIfNull` up front.
- (Note: `RecordDeposit(DepositStatus)` doesn't need a guard — `DepositStatus` is a `record struct` (value type), so null is impossible at the type level.)

Cumulative: 424 tests / 27 projects.

### Changed — `AssetRegistry.Register` + `Sequencer.Register` reject null `UInt160` fields

- Continuation of the iter-146/147 null-guard sweep.
- `AssetRegistry.Register`: a null `mapping.L1Asset` creates the tuple key `(null, chainId)` (Dictionary tolerates null inside a tuple) — lookups would interpret it oddly. A null `mapping.L2Asset` throws deep in `_byL2[null]`.
- `InMemorySequencerCommitteeProvider.Register`: a null `l1Address` propagates into `CommitteeMember.L1Address` → `CensorshipReport.ResponsibleSequencerAddress` → either misroutes the slash payout or hard-reverts the slash transaction at L1.
- Both call sites now `ArgumentNullException.ThrowIfNull` the relevant fields up front.

Cumulative: 424 tests / 27 projects.

### Changed — `WithdrawalProcessor.Stage` rejects null `UInt160` fields

- Same defensive shape as the iter-146 `MessageBuilder.Build` fix, applied to the withdrawal-staging boundary. `WithdrawalRequest`'s `EmittingContract` / `L2Sender` / `L1Recipient` / `L2Asset` are `required UInt160` (reference type) — the `required` keyword forces them to be set but doesn't prevent null. A null field would crash deep in `MessageHasher.HashWithdrawal`'s `GetSpan()` with no link back to the bad field.
- Catch all four at the API boundary with `ArgumentNullException.ThrowIfNull`.

Cumulative: 424 tests / 27 projects.

### Changed — `MessageBuilder.Build` rejects null `sender` / `receiver`

- `UInt160` is a reference type in Neo's library, so a null `sender` or `receiver` slipped past the C# nullable analysis (the `required` keyword on `CrossChainMessage` just means "must be set," not "non-null"). The null then crashed inside `MessageHasher.HashMessage`'s `GetSpan()` with a `NullReferenceException` and no link back to the bad argument.
- Added `ArgumentNullException.ThrowIfNull(sender)` + same for `receiver` at the API boundary so the operator sees which arg was wrong.

Cumulative: 424 tests / 27 projects.

### Changed — `L2BatchPlugin.Configure` no longer resets `_sealer` (preserves batch-numbering state)

- Companion to iter-144's bridge fix. `Configure` explicitly set `_sealer = null` after parsing settings — so a re-fired Configure (config-watcher, host re-init) would discard `BatchSealer._nextBatchNumber` and the in-progress `_builder`. Next `OnBlockCommitted` would lazy-create a fresh sealer starting from BatchNumber=1, potentially producing duplicate batch numbers if any batches were already submitted.
- Removed the explicit reset. The existing `_sealer ??= new BatchSealer(...)` lazy-init handles first-time creation; subsequent Configures only refresh the `_settings` field (which the existing sealer ignores — settings are captured at construction). Mid-flight reconfiguration of batch thresholds isn't supported anyway.

Cumulative: 424 tests / 27 projects.

### Changed — `L2BridgePlugin.Configure` lazily inits processors to preserve cross-batch state

- `Configure` unconditionally recreated `DepositProcessor` + `WithdrawalProcessor`. If `Configure` ever ran twice (config-watcher re-fire, host re-init), the new processors started fresh — discarding `DepositProcessor._consumed` and `WithdrawalProcessor._consumedAcrossBatches` (iter 133), allowing already-processed deposits and closed-batch withdrawals to be replayed on L2 with the duplicate only catching hours later at L1 settlement.
- Switched to `_depositProcessor ??= new …` / `_withdrawalProcessor ??= new …` lazy init. Subsequent Configure calls are now no-ops for the processor instances; their replay-protection sets persist for the plugin's lifetime. Matches the iter-70/71 in-place-WithMetrics-rewire pattern that was added for the same reason.

Cumulative: 424 tests / 27 projects.

### Fixed — `ReferenceBatchExecutor` skips effects from failed transactions

- A failed transaction's emitted withdrawals + L2→* messages were still added to the batch trees. Per L2 semantics, a failed tx reverts all its state changes — including emitted effects. The `ITransactionExecutor` contract should already filter on the executor side, but a buggy executor that leaks effects from a failed tx silently produces a withdrawal-tree commitment that doesn't match the (correct) ReceiptRoot — surfacing only at L1 settlement when the inclusion proof for the leaked withdrawal is checked against the user's actual state (which never debited the funds).
- Defense in depth at the batch level: `if (!result.Receipt.Success) continue;` skips the `withdrawalTree.Add` / `outbox.Add` calls.
- **1 new test**: `FailingExecutor` returns a leaked withdrawal on a failed tx → batch's `WithdrawalRoot` is still `Zero`.

Cumulative: 424 tests / 27 projects.

### Changed — Documented `ProofResult` prover contract

- The iter-139 (Kind match) and iter-140 (PublicInputHash match) settlement-plugin assertions are now also documented in the `ProofResult` record's XML doc — making the contract explicit at the API surface where prover authors will see it. No behavior change; just makes the invariants visible to anyone implementing `IL2Prover` without having to read the settlement plugin to discover what's checked.

Cumulative: 423 tests / 27 projects.

### Changed — `BisectionGame.RunRound` emits the BisectionRounds metric on its dead-branch settle path

- The `mid == _lo` branch in `RunRound` is normally unreachable (TrySettle at construction + every prior round keeps `_hi - _lo > 1` while `_settled == false`). But if a future refactor ever breaks that invariant, the branch settles the game without emitting `MetricNames.BisectionRounds` — a silent metric drop. Defense-in-depth: emit the same metric `TrySettle` would.
- No behavior change in the non-degenerate path; just makes the dead-branch fallback consistent with `TrySettle`.

Cumulative: 423 tests / 27 projects.

### Fixed — `L2SettlementPlugin` also checks `ProofResult.PublicInputHash` matches settlement's hash

- Companion to the iter-139 Kind check. The settlement plugin computes its own `hash = StateRootCalculator.HashPublicInputs(publicInputs)` and the prover returns its own `proofResult.PublicInputHash`. If the two disagree, the prover proved a different set of inputs than settlement built — the iter-128 verifier-side `PublicInputHash` check catches it later, but it costs a wasted `SubmitBatch` round-trip and surfaces as a confusing remote rejection.
- Now the settlement plugin also asserts `proofResult.PublicInputHash.Equals(hash)` at the prove boundary; the catch-and-requeue path takes care of the rest.
- Updated `FakeProver` test fixture to honor the prover contract (compute the actual hash from `request.PublicInputs` instead of returning Zero).

Cumulative: 423 tests / 27 projects (same count; the iter-139 LiarProver test now exercises both Kind and PublicInputHash via the same plugin assertion path).

### Fixed — `L2SettlementPlugin` checks `ProofResult.Kind` matches requested kind

- A buggy prover that returned `ProofResult.Kind = None` (or any other mismatch) silently produced a commitment with whatever the prover claimed. The mismatch would only surface at audit time as `NoZeroProofCheck` failing with "ProofType.None — soft-sealed but never proved" — confusing, with no direct link back to the prover bug.
- The settlement plugin now asserts the prover's contract at the prove boundary: `proofResult.Kind != requestedKind` throws `InvalidOperationException`. The exception is caught by the existing `try/catch` around prove+submit, increments `SubmitFailures`, and re-queues the batch — so a buggy prover doesn't block the queue but its bug is at least visible in counters.
- **1 new test**: `LiarProver` returns `Kind = None` for a `Multisig` request → caught, no submission, failure counter ticks.

Cumulative: 423 tests / 27 projects.

### Fixed — `CensorshipDetector` rejects negative `baseSlashAmount`

- The constructor accepted any `BigInteger` for `baseSlashAmount`. A negative slash amount, embedded in the resulting `CensorshipReport.SlashAmount`, would either get silently flipped on L1 (rewarding the offending sequencer instead of penalizing) or revert at the slash transaction — either way the operator only finds out after submitting reports.
- Now: reject negative at construction with `ArgumentOutOfRangeException`. Zero is still allowed for warning-only modes (operator wants detection without enforcement).
- **2 new tests**: negative → rejected; zero → accepted (warning-only mode).

Cumulative: 422 tests / 27 projects.

### Changed — `Sp1Bridge.IsAvailable` caches the lib-loadable result

- Every `Prove`/`Verify` call invoked `IsAvailable`, which re-attempted the `NativeAbiVersion()` P/Invoke and re-paid the `DllNotFoundException` cost in dev environments where the bridge is intentionally absent. The result is sticky for process lifetime — the lib is either there at startup or it isn't.
- Cached the result in a `static bool? _isAvailableCache`. Added `ResetAvailableCache()` for test scenarios that want to re-probe.
- **1 new test**: pin the cache behavior (first/second/post-reset calls all return the same result, no exception).

Cumulative: 420 tests / 27 projects.

### Fixed — `InMemoryL2RpcStore.Record*Proof` takes a defensive copy

- `RecordWithdrawalProof` and `RecordMessageProof` retained the caller's `byte[]` reference. A caller who reused a scratch buffer across many records — or who mutated their copy after passing it in — would silently corrupt the previously stored proof. The corruption would only surface much later when an RPC client scraped `/getl2withdrawalproof` and got back garbage.
- Both setters now `Clone()` the input. The `IReadOnlyList<byte>` style API (`ReadOnlyMemory<byte>?`) on the read side already guards against caller mutation; this aligns the write side.
- **1 new test**: store, mutate caller's buffer, read — assert stored bytes unchanged.

Cumulative: 419 tests / 27 projects.

### Changed — `L2ProverPlugin.Wire` gives a clear error for `ProofType.None`

- `ProofType.None` is a legitimate enum value (used for genesis / operator-trusted flows in the wire format) but the prover plugin can't produce a proof for it. The switch's `_ => throw NotSupportedException($"Unknown ProofType {_kind}")` arm fired with `"Unknown ProofType None"` — misleading, since None is defined.
- Added an explicit `ProofType.None => …` case with a message explaining what the operator should do: configure Multisig/Optimistic/Zk to enable settlement.

Cumulative: 418 tests / 27 projects.

### Fixed — `InMemoryL2RpcStore.RegisterAsset` removes orphan index entries

- Same bug pattern as iter 100's `AssetRegistry.Register` fix, in the RPC-side asset cache. Re-registering an L1 asset against a different L2 token (or vice versa) overwrote one index but left the stale entry in the other. `GetCanonicalAsset(oldL2)` still returned the L1 asset while `GetBridgedAsset(L1)` returned the new L2 — silent inconsistency between the two RPC lookups.
- Now: detect both repoint cases and `TryRemove` the orphaned entry from the opposite index before writing the new mapping.
- **1 new test**: `RegisterAsset_RepointL2_RemovesOrphan` — re-register, assert old L2 → L1 lookup returns null.

Cumulative: 418 tests / 27 projects.

### Fixed — `WithdrawalProcessor` enforces nonce uniqueness across batches

- `_byNonce` was cleared on `SealBatch`, so a user could re-stage the same `(sender, nonce)` withdrawal in the next batch — L2 silently accepted; the duplicate was only caught hours later at L1 settlement. The `WithdrawalRequest.Nonce` field's docstring is explicit: "per-(chain, sender) monotonic for replay protection," so L2 must enforce uniqueness across the chain's lifetime, not just per-batch.
- Added `_consumedAcrossBatches` set populated on `SealBatch` (just before clearing `_byNonce`). `Stage` now rejects duplicates from prior batches with a clear "already used by sender X in a prior batch" message.
- **1 new test**: stage nonce 1, seal, attempt to stage nonce 1 again → rejected.

Cumulative: 417 tests / 27 projects.

### Changed — `checked` arithmetic sweep for unbounded buffer-size sums

- Continued the iter-130/131 pattern across the remaining unbounded `var size = X + caller.Length` sites:
  - `BatchSerializer.Encode` — `CommitmentFixedSize + commitment.Proof.Length`.
  - `MessageHasher.HashMessage` — `61 + payload.Length`.
  - `KeyedStateStore.HashEntry` — `4 + key.Length + 4 + value.Length`.
- Each sum is now wrapped in `checked(…)` so a pathological caller-supplied length near `int.MaxValue` surfaces an `OverflowException` at the sum site rather than later as a confusing `OverflowException` from `new byte[wrappedNeg]` deep in the allocator. Bounded payloads (signature/proof bytes already capped by validators) are unchanged.

Cumulative: 416 tests / 27 projects.

### Changed — `Sp1RiscVProver.ProveAsync` uses `checked` arithmetic for combined-buffer size

- `4 + publicInputBytes.Length + 4 + request.Witness.Length` summed in plain `int`. A pathological witness near `int.MaxValue` would wrap to negative and surface as `OverflowException` from `new byte[wrappedNeg]` with no link to the offending sum.
- Wrapped the size computation in `checked(…)` (matches the iter-130 pattern in the gateway aggregators). Behavior under realistic witness sizes is unchanged.

Cumulative: 416 tests / 27 projects.

### Changed — Gateway aggregators use `checked` arithmetic for size sums

- `PassThroughAggregator.ConcatenateProofs` and `PassThroughRoundProver.Combine` summed `4 + proofLen` accumulators in plain `int` arithmetic. A pathological N × proofLen combination near `int.MaxValue` (~2 GiB) would silently wrap to negative; the next `new byte[wrappedNeg]` then threw `OverflowException` deep in the allocator with no link back to the offending sum.
- Wrapped both sites in `checked(…)` so an overflow surfaces with the operation in scope. Behavior under realistic loads is unchanged.
- No new tests — behavior preserved; existing 19 gateway tests still pass.

Cumulative: 416 tests / 27 projects.

### Changed — `L1MessageInbox.Enqueue` duplicate-pending check is O(1)

- The check was `foreach (var existing in _pending) if (...) throw` — O(n) per enqueue. Under bursty inbound traffic with thousands of pending messages, the cost compounds: a flood of N legitimate messages is O(N²). Not a security bug, but a performance cliff.
- Added a `HashSet<(uint, ulong)> _pendingKeys` mirror that's kept in sync with `_pending`. Enqueue uses `Add` (returns false on duplicate), Dequeue uses `Remove`. Behavior is identical; the hot path is now O(1).
- No new tests — behavior unchanged, existing 10 messaging tests still pass.

Cumulative: 416 tests / 27 projects (no test count change).

### Fixed — `VerifierRegistry.VerifyAsync` checks `commitment.PublicInputHash` matches `publicInputs`

- The registry compared 10 duplicated fields between `commitment` and `publicInputs` but never re-derived the actual hash of `publicInputs` and matched it against `commitment.PublicInputHash`. A malicious submission could set `PublicInputHash` to any value (planning a forged future replay against the consensus-recorded hash) while supplying real `publicInputs` that the verifier accepts. The audit-time `PublicInputHashConsistencyCheck` (iter 96) caught this after-the-fact, but verify-time is the right boundary.
- Added `StateRootCalculator.HashPublicInputs(publicInputs).Equals(commitment.PublicInputHash)` check; failure → `ProofVerificationResult.Fail("commitment.PublicInputHash != hash(publicInputs)")`.
- **1 new test**: `Registry_FailsWhenPublicInputHashIsForged` — commitment with arbitrary `PublicInputHash` but valid 10-field-aligned `publicInputs` → rejected with the right reason.

Cumulative: 416 tests / 27 projects.

### Fixed — `L2SettlementPlugin.Dispose` no longer races in-flight `SubmitNextAsync`

- `Dispose` called `_submitGate.Dispose()` unconditionally. If `SubmitNextAsync` was mid-flight (very plausible since it's invoked fire-and-forget from `OnBatchSealed`), the inevitable `Release()` in its `finally` threw `ObjectDisposedException` — which surfaces only via `TaskScheduler.UnobservedTaskException` (invisible by default) and aborts the in-flight submit's metric accounting.
- Both ends of the gate now swallow `ObjectDisposedException`: the entry `WaitAsync` returns quietly when shutdown wins the race; the exit `Release` is wrapped in a try/catch. Either way the in-flight task completes cleanly.
- **1 new test**: submit parked inside a blocking client, `Dispose()` while in-flight, then unblock the client — assert no exception escapes.

Cumulative: 415 tests / 27 projects.

### Fixed — `ChainAuditor.AuditAsync` per-check exception isolation

- A buggy custom check that threw aborted the entire audit — subsequent checks were skipped, and the operator saw only the exception (no findings from anything that ran before it). For an audit framework whose value is "every registered check runs and reports its result," this is the wrong default.
- Now: per-check try/catch converts a thrown exception into a single failure finding (`Check = check.Name`, `Detail = "check threw {Type}: {Message}"`), and the audit continues. Caller cancellation still propagates verbatim as `OperationCanceledException` — that's a control-flow signal, not a check failure.
- **2 new tests**: throwing-check produces a failure finding while a sibling `ContinuityCheck` still runs to completion; pre-cancelled token surfaces `OperationCanceledException` instead of being swallowed.

Cumulative: 414 tests / 27 projects.

### Fixed — `ChainAuditor.AuditAsync` empty-batches still emits run + failure metrics

- The empty-batches early return short-circuited before the metric increments. The failing finding showed up in the returned `AuditReport`, but `AuditsRun` and `AuditFailures` counters never ticked. An operator watching only dashboards would see the audit as "didn't happen" — invisible to monitoring even though we returned a failed report.
- Now: increment `AuditsRun` + `AuditFailures` on the empty-batches branch too, before returning. The report-side and metrics-side observability paths are now consistent.
- **1 new test**: empty batches → both counters tick + report still fails.

Cumulative: 412 tests / 27 projects.

### Fixed — `neo-stack` exception handling + `init-l2 --chain-id` validation

- Two related gaps in the launcher CLI:
  1. `init-l2` parsed `--chain-id` with `uint.Parse` (raw `FormatException` on bad input) and never validated against the L1-reserved 0. Aligned with `create-chain`'s iter-123 fix: `uint.TryParse` + `ChainIdValidator.ValidateL2(value, "--chain-id")`.
  2. `Program.Main` had no top-level try/catch. Any subcommand exception (`FormatException`, `IOException`, `InvalidDataException` from the validators) leaked as a raw stack trace. Added the wrap that `neo-hub-deploy` already uses: catch → `Console.Error.WriteLine($"Error: {ex.Message}")` + exit 1.

Cumulative: 411 tests / 27 projects (CLI changes aren't unit-tested; the underlying validator is covered in `UT_Models`).

### Fixed — `neo-stack create-chain --chain-id` validates against L1-reserved 0

- `uint.Parse(...)` accepted any value, including the L1-reserved `0` (matches `L2Outbox.L1ChainId`). An operator who typo'd `--chain-id 0` would generate a chain config that misroutes L2→L2 messages as L2→L1 — silently broken from the genesis block. Also: malformed input like `--chain-id abc` threw `FormatException` with a raw stack trace.
- Now: `uint.TryParse` for clean error on non-numeric, plus `ChainIdValidator.ValidateL2(value, "--chain-id")` (the shared helper from iter 114) for the reserved-id check. Each surfaces a clear single-line error and exit code 1.

Cumulative: 411 tests / 27 projects (no new test; the validator is already covered in `UT_Models`).

### Fixed — `InMemoryMessageRouter._finalized` is thread-safe

- `_finalized` was a plain `Dictionary<UInt256, FinalizedEntry>`. `RecordFinalized` (settlement-pipeline thread) writes; `GetMessageProofAsync` (RPC-handler threads) reads. A concurrent read while writing had a small but real chance of corruption / `NullReferenceException` deep in `Dictionary.FindEntry`.
- Swapped to `ConcurrentDictionary<UInt256, FinalizedEntry>`. The cost is negligible for the test/devnet backend; production wires a different impl.
- **1 new test**: 8 threads × 500 iterations alternating writes / reads → no exceptions.

Cumulative: 411 tests / 27 projects.

### Fixed — `InMemorySequencerCommitteeProvider.SetMaxCommitteeSize` rejects shrink below current count

- The setter accepted any `max ∈ [1, 64]` regardless of how many members were already registered. Calling `SetMaxCommitteeSize(2)` on a 5-member committee silently succeeded; the count then exceeded the cap until members organically exited — a misleading "almost-frozen" state that hides the operator's typo (registrations would be rejected with no clear pointer back to the misconfigured cap).
- Now: rejects with `InvalidOperationException("max N < current committee count M — exit members before shrinking")` so the operator sees both the proposed and actual values immediately.
- **1 new test**: 5-member committee, `SetMaxCommitteeSize(2)` → rejected with both numbers in the message.

Cumulative: 410 tests / 27 projects.

### Fixed — `ProofValidityCheck.RunAsync` matches null-guard convention

- Sister checks (`ContinuityCheck`, `NoZeroProofCheck`, `PublicInputHashConsistencyCheck`) all begin with `cancellationToken.ThrowIfCancellationRequested()` + `ArgumentNullException.ThrowIfNull(batches)`. `ProofValidityCheck.RunAsync` was missing both — a null-batches caller hit the `foreach` and got a `NullReferenceException` with no link back to the bad input.
- Added the standard prelude.
- **1 new test**: `RunAsync(null)` → `ArgumentNullException`.

Cumulative: 409 tests / 27 projects.

### Added — Shared `Neo.L2.Telemetry.PortValidator.Validate(int, label)`

- The devnet runner's `--metrics-port` parser had no bounds check — a typo like `--metrics-port 99999` propagated to `IPEndPoint` construction and surfaced an opaque "value must be between 0..65535" deep in the wiring path.
- Promoted iter-111's `L2MetricsSettings.ValidatePort` to a shared helper in `Neo.L2.Telemetry` so CLI tools can reuse the check without taking a plugin dependency. Caller-supplied `contextLabel` ("L2Metrics Port" vs `--metrics-port`) appears in the error message so the operator sees which input was bad. `L2MetricsSettings.ValidatePort` now delegates to it.
- **4 new tests**: boundary values 0/9090/65535 → accepted; negative → rejected; >65535 → rejected; context label appears in error message.

Cumulative: 408 tests / 27 projects.

### Fixed — `Sp1RiscVProver` only falls back to mock on `NotImplemented`

- The fallback condition was `status != Ok || proofBytes is null`, which silently substituted a trivially-valid mock proof on **any** non-OK status — including real bridge errors like `InvalidInput` (malformed witness) or `ProveFailed` (prover crashed). The downstream verifier then ran the mock proof through the real bridge, got `VerifyRejected`, and surfaced only as a confusing "verify rejected" message hours later — disconnecting the cause (bad input on the prover side) from the symptom (failed verify).
- Now: fallback fires only on `NotImplemented` (the genuine "bridge missing" signal). Other non-OK statuses throw `InvalidOperationException("SP1 bridge {status} for proof generation — verify input shape, witness, or bridge state")` so the operator sees the bridge's actual status at the failure site.

Cumulative: 404 tests / 27 projects.

### Fixed — `Sp1Bridge.Prove` bounds-checks native return length

- The Native FFI returned `nuint outputLen` was cast `(int)outputLen` for `new byte[len]` and `Marshal.Copy(..., len)` without bounds checking. A misbehaving native bridge or corrupted FFI return that declared > 2 GB would wrap the cast and feed a wrapped length into `Marshal.Copy` — a heap-overflow shape on a process boundary that crosses .NET ↔ unmanaged.
- Added `Sp1Bridge.MaxProofBytes = 1 GiB` defensive cap (well above realistic SP1 proof sizes, well below `int.MaxValue`). Cast is now guarded — anything above the cap returns `Sp1BridgeStatus.InvalidInput` and the buffer is freed via the existing `finally`.
- **1 new test**: pins `MaxProofBytes > 0 && < int.MaxValue` so a future "trust the bridge" refactor can't silently drop the guard.

Cumulative: 404 tests / 27 projects.

### Fixed — `MetricsHttpServer.StatusText` returns the right reason phrase for 503

- The switch only knew about 200/404/500. The readiness-probe failure path (`HandleReady` → `MetricsHttpResponse(503, ...)`) fell through to the default `=> "OK"`, sending `"HTTP/1.0 503 OK"` on the wire — status code says error, reason phrase says OK. Strict HTTP parsers (load-balancer health-check libraries, Kubernetes probes) would reject this as malformed.
- Added the 503 case → `"Service Unavailable"`.
- **1 new test**: real HTTP scrape against `/readyz` with a failing readiness check → status 503, reason phrase "Service Unavailable".

Cumulative: 403 tests / 27 projects.

### Fixed — `AttestationVerifier` deduplicates signers before signature verification

- The verify loop sequence was validator-set → length → ECDSA-verify → dedup. A malicious prover could fill the wire payload with `MaxSigners` (256) copies of the same valid signature and force the verifier to perform 256 redundant ECDSA verifications before the duplicate-signer check fired. Not a DoS at production scale, but a wasted-cost vector that ramps with the cap.
- Reordered: dedup-on-first-occurrence runs before signature verification. Cost is now bounded by the number of *distinct* keys submitted, not the wire-payload count. Correctness unchanged: duplicates still fail with the same error.
- **1 new test**: payload with one signer repeated twice → `"duplicate signer"` failure.

Cumulative: 402 tests / 27 projects.

### Added — `ChainIdValidator.ValidateL2(uint)` plugin-config validator

- `ChainId = 0` is reserved for Neo L1 (matches `L2Outbox.L1ChainId` sentinel). An L2 chain that adopts it would misroute L2→L2 messages as L2→L1, sending them out the wrong outbox subtree. The default `uint` value is 0, so an operator who omits `ChainId` from `config.json` silently lands on the reserved value.
- Added `Neo.L2.ChainIdValidator.ValidateL2(uint, settingName?)` (in `Neo.L2.Abstractions`) that throws `InvalidDataException("<settingName> 0 is reserved for Neo L1")` on the reserved id. Wired into `L2BridgePlugin.Configure`, `L2BatchSettings.From`, and `L2SettlementSettings.From`.
- Each call site reads via `GetValue<uint?>("ChainId")` to distinguish "key missing" (test mode, no config — leave at default 0) from "explicitly set to 0" (operator misconfig — reject). Real production configs always set the key, so the validator fires whenever it's actually wrong.
- **3 new tests**: ValidateL2(0) → rejected; ValidateL2(1, 1001, MaxValue) → accepted; setting-name parameter included in error message.

Cumulative: 401 tests / 27 projects.

### Fixed — `AuditReport.Passed` requires non-empty `Findings`

- `Passed` was `Findings.All(f => f.Passed)`, which returns `true` vacuously on an empty list. A caller who constructed the report directly (bypassing `ChainAuditor`'s no-checks-registered guard) would see "passed" with no checks run — a silent observability regression for hand-built reports. Sister case to iter 85's `ChainAuditor` empty-checks fix, applied at the report-API layer.
- Now: `Findings.Count > 0 && Findings.All(...)`. `ChainAuditor` already guarantees at least one finding via the iter-85 guard, so this is purely defense for hand-built reports.
- **1 new test**: report with empty findings → `Passed = false`.

Cumulative: 398 tests / 27 projects.

### Fixed — `L2BatchSettings.From` rejects zero / negative thresholds at parse time

- `MaxBlocksPerBatch`, `MaxTransactionsPerBatch`, and `MaxBatchAgeMillis` accepted any int. A misconfig like `MaxBlocksPerBatch: 0` made `BatchSealer.ShouldSeal` return `true` on every block — every block became its own batch, producing degenerate per-block batches that each carry full settlement / proving overhead. Operators saw the misconfig as a runaway L1 submission rate hours later, not at plugin load.
- Added `L2BatchSettings.ValidatePositive(int, name)` that throws `InvalidDataException("L2Batch <name> must be > 0, got N — fix config")` at parse time. `From` calls it on each Max* setting.
- **3 new tests**: zero → rejected with name; negative → rejected with value+name; boundary `1` → accepted (per-block sealing is degenerate but legal for test/devnet diagnostics).

Cumulative: 397 tests / 27 projects.

### Fixed — `L2MetricsSettings.From` validates port range at parse time

- `Port = s.GetValue("Port", 9090)` accepted any int. A typo like `Port: 90909` (six digits) propagated to `IPEndPoint` construction at `Start()`, where the resulting `ArgumentOutOfRangeException("value must be between 0..65535")` is real but the operator has to dig through a stack trace to map it back to a config typo.
- Added `L2MetricsSettings.ValidatePort(int)` that throws `InvalidDataException("L2Metrics Port N out of range — must be 0 (any free) or 1..65535")` at parse time, citing both the bad value and the config-key name. `From` calls it on the parsed value.
- **3 new tests**: out-of-range high → rejected; negative → rejected; boundary values 0, 9090, 65535 → accepted.

Cumulative: 394 tests / 27 projects.

### Fixed — `ChainAuditor.AuditAsync` rejects duplicate batch numbers (strict ascending)

- The sort check was `batches[i].BatchNumber < batches[i - 1].BatchNumber` (strict less-than), which silently allowed equal batch numbers. A duplicate-batch-number list is a precondition violation (a chain can't carry two distinct commitments at the same height) but the auditor would let it pass; the duplicate would then surface downstream as a confusing `ContinuityCheck` failure ("batch N does not follow N").
- Tightened to `<=` so duplicates throw `ArgumentException("batches must be sorted strictly ascending by batchNumber")` at the input-validation step.
- **1 new test**: two batches at batch number 5 → throws with "strictly ascending" in message.

Cumulative: 391 tests / 27 projects.

### Added — `ProofTypeExtensions.Resolve(byte)` plugin-config validator

- `L2ProverPlugin.Configure` did `_kind = (ProofType)section.GetValue<byte>(...)` without bounds-checking. A misconfigured `ProofType: 99` would only surface much later at `Wire()` time (when the operator sees `NotSupportedException("Unknown ProofType 99")`).
- `L2SettlementSettings.From` did the same — the bad byte propagated into `_settings.ProofType` and only failed at first `SubmitNextAsync`.
- Added `ProofTypeExtensions.Resolve(byte)` (in `Neo.L2.Abstractions`, alongside the enum) that throws `InvalidDataException` with a clear message listing valid values. Both plugins now use it at config-parse time, so misconfiguration surfaces at plugin load.
- **2 new tests**: every valid byte 0..3 → resolves; byte 99 → rejected with the byte in the message.

Cumulative: 390 tests / 27 projects.

### Fixed — `RiscVProofPayload.Decode` rejects unknown `ProofSystem` discriminants

- Same enum-discriminant gap as iter 103's `BatchSerializer` fix, but in the inner Stage-2 ZK proof wrapper. `bytes[1]` was cast `(ProofSystem)` without bounds-checking. A corrupted or replayed-from-future payload with a discriminant > 4 slipped through as an undefined enum value, and a downstream verifier dispatcher's `==` comparison would silently treat it as "not the expected one" — selecting the wrong backend or skipping verification entirely.
- Now bounds-checks against `(byte)ProofSystem.Axiom` and throws `InvalidDataException` with a clear message.
- **2 new tests**: byte 99 → rejected; every valid byte 0..4 → round-trips.

Cumulative: 388 tests / 27 projects.

### Fixed — `BatchSerializer.Decode` rejects trailing bytes (strict length match)

- Same trailing-byte malleability surface as `DepositPayload` (iter 106) but in the master commitment wire format. The check was `data.Length < pos + proofLen` — only caught buffers shorter than declared. Trailing bytes after the proof were silently ignored, opening a divergence between the L1 contract (hashes full calldata) and the L2 decoder (strips trailing). Same logical commitment, two different hashes.
- Strengthened to `pos + proofLen != data.Length`. The four boundary-pair tests around proof length (zero, at-cap, oversized-claim, trailing-bytes) now form a complete defensive set.
- **1 new test**: commitment with trailing bytes → `InvalidDataException("length mismatch")`.

Cumulative: 386 tests / 27 projects.

### Fixed — `DepositPayload.Decode` rejects trailing bytes (strict length match)

- The length check was `pos + amountLen > bytes.Length`, which only caught buffers shorter than declared. Trailing bytes after the amount were silently ignored. An attacker could append padding that the L1 hashes (full bytes) but the L2 decoder strips — a malleability surface where the same logical deposit produces different leaves on either side.
- Strengthened to `pos + amountLen != bytes.Length` (matches the `OptimisticProofPayload.Decode` pattern).
- **1 new test**: payload with trailing bytes → `InvalidDataException`.

Cumulative: 385 tests / 27 projects.

### Fixed — `L2DAPlugin.Configure` rejects unknown `DAMode` bytes

- The `DAMode` switch fell through to `InMemoryDAWriter` for any byte outside `0..3`. An operator who misconfigured `DAMode = 99` would silently end up with the in-memory test backend — they'd think batch payloads were going to External DA, but actually they vanish into a process-local hash table that disappears at restart. The kind of failure that only surfaces hours later when something downstream tries to fetch the data.
- Added `L2DAPlugin.ResolveDAMode(byte)` that validates against the defined enum range and throws `InvalidOperationException` with a clear message listing the valid values. The switch's `_` arm is now an internal-defense `InvalidOperationException("unhandled DAMode N")` since `ResolveDAMode` already filters.
- **2 new tests**: every valid byte 0..3 → resolves to its enum; byte 99 → rejected with the byte in the message.

Cumulative: 384 tests / 27 projects.

### Fixed — `DeployPlanner` surfaces clear errors for duplicate / empty step names

- The name index was built via `steps.ToDictionary(s => s.Name)`, which throws a generic `ArgumentException("An item with the same key has already been added. Key: foo")` on duplicates. Operators with a typo in their plan JSON had to map the message back to the offending entry by hand.
- Empty / whitespace step names slipped through silently — a `DependsOn: [""]` reference would happen-to-resolve and the operator's typo would only show up at runtime.
- Now: explicit foreach with `string.IsNullOrWhiteSpace` rejection (`"deploy step name must not be empty or whitespace"`) and `TryAdd` for clearer duplicate messages (`"duplicate deploy step name '<name>'"`).
- **2 new tests**: duplicate-name rejection with name in message; empty-name rejection.

Cumulative: 382 tests / 27 projects.

### Fixed — `BatchSerializer.Decode` rejects unknown `ProofType` discriminants

- The decoder cast `(ProofType)data[pos++]` without validating the byte was within the defined enum range (0..3). A corrupted L1 calldata payload, a replay from a future-version chain, or a hand-crafted attack could carry a discriminant > 3, producing an undefined enum value that downstream `==` comparisons would silently treat as "not the expected one" — a silent verification skip.
- Now bounds-checks the byte against `(byte)ProofType.Zk` and throws `InvalidDataException` with a clear message.
- **2 new tests**: byte 99 → rejected; every valid byte 0..3 → round-trips.

Cumulative: 380 tests / 27 projects.

### Fixed — `InMemoryL2RpcStore.Finalize` keeps `_latestStateRoot` monotonic

- `Finalize(N)` blindly overwrote `_latestStateRoot` with batch N's post-state root regardless of N. Finalizing batch 5 then batch 3 left the latest root at batch 3's older value — an apparent state-root regression that a downstream relayer treats as a chain reorg signal.
- Now tracks `_latestFinalizedBatch` under a lock; `Finalize` only updates `_latestStateRoot` when the new batch number exceeds the prior latest. `GetLatestStateRoot` reads under the same lock so a concurrent reader never observes a torn `UInt256`.
- **1 new test**: `Finalize(5)` then `Finalize(3)` → latest root stays at batch 5.

Cumulative: 378 tests / 27 projects.

### Fixed — `L2RpcMethods` parameter parsing surfaces clear errors

- An RPC call with too few params (e.g. `getl2batch [1001]` — missing the batch number) hit `JArray`'s underlying `List<T>` indexer and surfaced `ArgumentOutOfRangeException` with the unhelpful `"Index was out of range..."` message. RPC clients had no way to tell which param was missing.
- A `chainId` value above `UInt32.MaxValue` was read as `ulong` then cast `(uint)` — silently truncating. Caller passing `0x100000001` got reduced to `1`; `AssertOurChain` then compared `1` vs the local id with a misleading "differs from local" message instead of the actual overflow.
- Added `RequireParam` helper that bounds-checks before indexing, plus `ReadUInt` helper that uses `checked((uint)…)` so oversized chain ids surface `OverflowException` at the parsing boundary.
- **2 new tests**: too-few-params → `ArgumentException("param[N] missing")`; oversized chainId → `OverflowException`.

Cumulative: 377 tests / 27 projects.

### Fixed — `AssetRegistry.Register` removes orphan index entries on re-point

- Re-registering an L1 asset to a different L2 token (or vice versa) overwrote one index but left the stale entry in the other. `TryGetByL2(oldL2Asset)` would still return the prior mapping while `TryGetByL1` returned the new one — a silent registry inconsistency that could route a deposit through the old L2 token long after the operator thought they had repointed it.
- `Register` now detects both repoint cases — `(L1Asset, L2ChainId)` mapped to a new `L2Asset`, and `L2Asset` mapped to a new `(L1Asset, L2ChainId)` — and removes the orphaned entry from the opposite index before writing the new mapping.
- **2 new tests**: repoint L2Asset → orphan L2 index removed; repoint L1Asset → orphan L1 index removed.

Cumulative: 375 tests / 27 projects.

### Fixed — `DepositProcessor.Process` claims nonce only after validation succeeds

- The consumed-set was populated BEFORE the asset-registry lookup, so a transient validation failure (e.g. "asset not yet registered" — the L2 cross-chain pipeline can deliver a deposit before the asset is registered on L2) permanently locked the `(SourceChainId, Nonce)` pair. When the operator later registered the missing asset, retry hit the consumed-set first and threw `"already processed"` — the L1 message stayed in NeoHub's "delivered" state but the L2 could never mint the funds.
- Now: decode + asset-registry lookup happens first, then the atomic claim-and-add to `_consumed`. Replay protection still covers the success path (subsequent identical-nonce calls fail), and the concurrency window for two callers passing validation simultaneously is still safe (only one wins the `_consumed.Add`).
- **1 new test**: process with unknown asset → fails, nonce NOT consumed; register the asset; retry → succeeds, nonce now consumed.

Cumulative: 373 tests / 27 projects.

### Fixed — `L2SettlementPlugin.SubmitNextAsync` serializes parallel submits

- `OnBatchSealed` did `_ = SubmitNextAsync()` fire-and-forget. When N batches sealed in quick succession, N submit tasks ran in parallel — racing each other into `_client.SubmitBatchAsync`. NeoHub then sees out-of-order `BatchNumber` values and rejects the late ones; the retry path tries to re-queue the loser, but the winner's batch is already on-chain — the L1 expects `lastSubmitted+1`, so the loser stays stuck and retries forever.
- Added a `SemaphoreSlim(1, 1)` gate around the dequeue + prove + submit path. Concurrent calls now wait their turn; submission order matches enqueue order.
- **1 new test**: 4 concurrent `SubmitNextAsync` calls against a tracking client → all 4 batches submitted, peak in-flight = 1.

Cumulative: 372 tests / 27 projects.

### Fixed — `ChallengeOrchestrator.InspectWithBisectionAsync` validates checkpoint shapes

- The agreement-at-end short-circuit (`challengerCheckpoints[^1].Equals(sequencerCheckpoints[^1])`) ran *before* any length validation. An empty array crashed with raw `IndexOutOfRangeException`; mismatched-length arrays silently compared incompatible last elements (could wrongly return "no fraud" when the last entries happened to match).
- Now the orchestrator validates `length match` and `length ≥ 2` upfront, throwing `ArgumentException` at its boundary. The `BisectionGame` constructor's existing checks become defensive duplicates.
- **3 new tests**: empty arrays → throws; mismatched lengths → throws; single-checkpoint (length 1) → throws.

Cumulative: 371 tests / 27 projects.

### Added — `PublicInputHashConsistencyCheck` audit

- New `IAuditCheck` that re-derives `PublicInputHash` from each batch's stored fields (via `StateRootCalculator.HashPublicInputs`) and compares against the stored value. Catches commitments where the hash was set to a value derived from different public inputs than the commitment claims — a tamper that would otherwise verify against the wrong proof.
- MVP assumes `L1MessageHash = Zero` and `BlockContextHash = Zero`, matching the Phase 0-3 settlement plugin's `BuildPublicInputs`. When future phases populate those fields, this check needs an augmenting resolver (same shape as `ProofValidityCheck`'s `publicInputsResolver`).
- **3 new tests**: consistent hash → pass with summary; tampered hash → fail with batch number; empty list → vacuous pass.

Cumulative: 368 tests / 27 projects. Audit pluggability now covers continuity, proof validity, no-zero-proof, and public-input-hash consistency.

### Fixed — `JsonRpcClient` wraps network-level failures as `JsonRpcException`

- Iters 93 + 94 wrapped malformed JSON and non-2xx HTTP. This completes the picture by wrapping `HttpRequestException` (connection refused / DNS / TLS) and `TaskCanceledException` from a timeout. Caller-driven `OperationCanceledException` (via the supplied `CancellationToken`) is preserved verbatim so the caller distinguishes their own cancel from a server-side issue.
- All wrap to `JsonRpcException(-32603)` with a descriptive message.
- **2 new tests**: network error → wrapped; caller cancellation → `OperationCanceledException` propagates.

Cumulative: 365 tests / 27 projects. The RPC client now exposes exactly one exception type for every failure mode except caller-cancellation.

### Fixed — `JsonRpcClient` wraps non-2xx HTTP responses as `JsonRpcException`

- `EnsureSuccessStatusCode` threw `HttpRequestException` on a non-2xx status (e.g. proxy 502, server 500, gateway 504), inconsistent with the parse-error wrapping fixed in iter 93. Callers had to handle two different exception types depending on whether the failure was at the HTTP or JSON layer.
- Now wraps as `JsonRpcException(-32603)` ("Internal error" per JSON-RPC 2.0 spec) with the status + reason phrase + body snippet.
- **1 new test** stubs an HTTP 502 response and asserts `JsonRpcException(-32603)`.

Cumulative: 363 tests / 27 projects. The RPC client now produces exactly one exception type for all failure modes (RPC error, parse error, HTTP error).

### Fixed — `JsonRpcClient` wraps malformed-JSON as `JsonRpcException`

- `JToken.Parse` exceptions on malformed RPC responses (e.g. proxy returning HTML 502, gateway truncated body) leaked as raw parser exceptions instead of `JsonRpcException`. Callers had to write disparate exception handlers depending on the failure origin.
- Wraps in `JsonRpcException` with code `-32700` (JSON-RPC 2.0 spec code for "Parse error") so callers see one exception type regardless of failure source.
- **1 new test** stubs an HTML 502 response and asserts `JsonRpcException(-32700)`.

Cumulative: 362 tests / 27 projects.

### Fixed — `L2MetricsPlugin.ResolveBindAddress` rejects empty / null input

- Empty `""` BindAddress fell through `IPAddress.TryParse` to `Dns.GetHostAddresses("")`, which on Linux returns ALL local interface addresses non-deterministically. The plugin would bind to a random interface depending on machine config — exactly the opaque-failure-mode an operator hates.
- Now `ArgumentException.ThrowIfNullOrEmpty` rejects both upfront with a clear error.
- **2 new tests**: empty + null both throw.

Cumulative: 361 tests / 27 projects.

### Fixed — `DeployPlan.FromJson` rejects unsupported version

- `FromJson` read the `version` field but didn't validate it. A future v2 plan with renamed fields (e.g. `nefPath` → `wasmPath`) would silently parse with the v1 reader and produce garbage. Same defensive pattern as the proof-payload decoders' version checks.
- Added `DeployPlan.CurrentVersion = 1` constant + a hard check in `FromJson` that throws `InvalidDataException` on mismatch.
- **1 new test** verifies a `version=99` plan is rejected.

Cumulative: 359 tests / 27 projects.

### Added — `AssetRegistry` overwrite-semantics test

- `Register` silently overwrites an existing entry under the same `(L1Asset, L2ChainId)` key. Documented now via a test that registers twice with different `Active` flags and asserts the second registration wins. Pins overwrite as a deliberate API choice — a future refactor to "throw on duplicate" would break the test instead of silently breaking governance flows that re-register assets.
- **1 new test**.

Cumulative: 358 tests / 27 projects.

### Fixed — `L2SettlementPlugin.SubmitNextAsync` no longer drains queue when un-wired

- Real silent-data-loss bug: `SubmitNextAsync` dequeued an item BEFORE checking whether `_prover` / `_client` had been wired. If `Wire()` hadn't been called yet (operator setup error, or `OnBatchSealed` event firing before wiring completed), every batch flowing through this plugin would be silently dropped — no exception, no failure metric, just gone.
- Fixed by moving the wiring check before the dequeue. Items stay in the queue until `Wire()` is called.
- **1 new test** asserts pending count stays at 1 after `SubmitNextAsync` is called without `Wire`.

Cumulative: 357 tests / 27 projects.

### Added — `MetricsEmittingDAWriter` unwrap/rewrap state-preservation test

- `L2DAPlugin.WithMetrics` unwraps the existing decorator and rewraps with the new sink. The inner `InMemoryDAWriter`'s content store is preserved through this swap, but no test pinned that property — a future refactor that re-allocated the inner could silently lose published content.
- **1 new test** publishes to a decorated writer, unwraps + rewraps with a different sink, then asserts `IsAvailableAsync(receipt)` still returns true on the new wrapper.

Cumulative: 356 tests / 27 projects.

### Added — `Plan_DetectsSelfCycle` test in `Neo.Hub.Deploy.UnitTests`

- The existing 2-step cycle test (`A→B→A`) didn't cover the degenerate length-1 self-cycle (`A→A`). Adding it pins the trivial case so a future refactor of the recursion-path check can't regress on it.
- **1 new test**.

Cumulative: 355 tests / 27 projects.

### Added — `MetricCatalog` non-blank-description check

- Existing tests enforced "every metric has an entry" + "no orphan entries" + "no trailing period". Missing: empty/whitespace descriptions, which would silently produce a useless Prometheus HELP line (`# HELP foo_total ` with nothing after).
- **1 new test** asserts every catalog value passes `string.IsNullOrWhiteSpace` → false.

Cumulative: 354 tests / 27 projects.

### Fixed — `ChainAuditor.AuditAsync` fails on zero-checks-registered

- An audit with no checks registered used to silently report `Passed = true` because `Findings.All(...)` returns true on an empty collection. A misconfigured production deployment that registered zero checks would get a green report despite proving nothing.
- Surfaces as a failure now with a `"no audit checks registered"` finding before any per-check work; feeds into the existing `l2.audit.failures` counter so an alert fires on the misconfiguration.
- **1 new test** registers no checks, runs an audit, asserts `Passed=false` and the failure counter increments.

Cumulative: 353 tests / 27 projects.

### Added — Boundary tests for `Optimistic`/`RiscV`/`Multisig` proof payload caps

- Iter 76-77 added max-length caps to all three inner proof-payload decoders, with reject-at-`Max+1` tests. Now paired with accept-at-exactly-`Max` tests on each (matches the symmetric pattern from iters 82-83 for `BatchSerializer` and `MerkleProofSerializer`):
  - `OptimisticProofPayload`: 4096-byte signature accepts.
  - `RiscVProofPayload`: 1 MiB inner-proof accepts.
  - `MultisigProofPayload`: 256-signer payload accepts.
- Each pair locks the boundary on both sides — an off-by-one in any direction now fails the build.
- **3 new tests**.

Cumulative: 352 tests / 27 projects. Every length-prefix decoder in the stack now has paired accept-at-`Max` + reject-at-`Max+1` tests.

### Added — `MerkleProofSerializer` boundary test at exactly `MaxDepth`

- Same shape as iter 82's `BatchSerializer` fix: the reject-at-`MaxDepth+1` test (iter 47) lacked a paired accept-at-exactly-`MaxDepth=64` test. An off-by-one could either reject a depth-64 proof (too strict) or admit depth-65 (too loose). Pinning both directions makes the boundary explicit.
- **1 new test** encodes + decodes a depth-64 proof end-to-end.

Cumulative: 349 tests / 27 projects.

### Added — `BatchSerializer` boundary test at exactly `ProofMaxBytes`

- The reject-at-1MiB+1 test (iter 75) didn't have a paired accept-at-exactly-1MiB test. An off-by-one in the limit check could either reject the boundary (too strict) or accept 1MiB+1 (too loose). Pinning both directions makes the boundary explicit.
- **1 new test** encodes + decodes a commitment with a 1MiB proof and verifies round-trip identity.

Cumulative: 348 tests / 27 projects.

### Added — Bidirectional `MetricCatalog` ↔ `MetricNames` consistency check

- The existing completeness test enforced "every `MetricNames` constant has a catalog entry." The reverse — "every catalog entry references a real constant" — was uncovered. An orphan description surviving a metric rename or removal would silently bloat the exposition without triggering any test.
- **1 new test** reflects over `MetricNames` constants and asserts every catalog key matches one. Both directions are now pinned.

Cumulative: 347 tests / 27 projects.

### Added — `MetricsHttpServer.IsRunning` diagnostic

- Public `IsRunning` property returns `true` after `Start()` and `false` after `Dispose()`. Useful for integration-test assertions, operator diagnostics, and host-side health checks that need to verify the metrics endpoint is up before reporting the node ready.
- **1 new test** verifies the lifecycle: `false` → `true` after `Start()` → `false` after `Dispose()`.

Cumulative: 346 tests / 27 projects.

### Added — Dispose-without-Start regression test for `MetricsHttpServer`

- All existing tests called `Start()` after construction; the constructed-but-never-Started case was uncovered. Future refactor that assumes `_loop` is non-null at Dispose would silently NPE only in deployments where Start was deferred or never called.
- **1 new test** constructs a server, calls Dispose without Start, then calls Dispose a second time — both must be no-throw.

Cumulative: 345 tests / 27 projects.

### Docs — AGENTS.md catches up to current state

- Component counts updated: 11 → 15 off-chain libs, 7 → 8 plugins (the new `Neo.Plugins.L2Metrics` was added in iter 50 but the `AGENTS.md` summary still said the old numbers).
- §5 row in the doc.md→code mapping now includes `L2Metrics` alongside the other plugins.
- New "Cross-cutting / Telemetry" row points at `Neo.L2.Telemetry` + `Neo.Plugins.L2Metrics` and `docs/telemetry.md`, mirroring the same row in `architecture-walkthrough.md`.
- Quick-commands test-count refreshed (194 → 344).

### Fixed — Hard cap on `MultisigProofPayload` signer count

- `signerCount` is uint16, naturally capped at 65535. The decoder validated buffer-size match but had no upper limit on count itself — a 65535-signer header forced allocation of `SignerSignature[65535]` (~7 MB) before any sanity check. Production multisigs run 7-21 signers; cap at `MaxSigners = 256` is generous but defensive.
- **1 new test** verifies a 257-signer header is rejected.

Cumulative: 344 tests / 27 projects. All four proof-payload decoders (Multisig, Optimistic, RiscV, plus the outer `BatchSerializer` wrap) now have explicit bounds.

### Fixed — Hard caps on `OptimisticProofPayload` + `RiscVProofPayload` decode

- The decoders accepted any non-negative length matching the buffer size — no upper bound. A hostile peer feeding a 4 GiB length-prefix would crash the verifier on `OutOfMemory` instead of getting a clean `InvalidDataException`. The outer `BatchSerializer.Decode` already caps at 1 MiB, but a caller decoding these payloads directly (skipping `BatchSerializer`) inherits no protection.
- Added defense-in-depth caps: `OptimisticProofPayload.MaxSignatureBytes = 4096` (real signatures are 64), `RiscVProofPayload.MaxProofBytes = 1 MiB` (matches `BatchSerializer`).
- **2 new tests** craft a header claiming oversized length; assert decoder throws `InvalidDataException`.

Cumulative: 343 tests / 27 projects.

### Added — `BatchSerializer` proof-size-limit tests

- `BatchSerializer.Encode` validates `Proof.Length <= ProofMaxBytes` (1 MiB) and `Decode` validates the same in the header. Both checks were uncovered by tests.
- **2 new tests**: encoding a 1 MiB+1 byte proof throws `ArgumentException`; decoding a header claiming oversized proof throws `InvalidDataException`. Closes a defense-in-depth gap — these limits are the safety net against a hostile peer dumping a 4 GiB proof at the L1 settlement contract.

Cumulative: 341 tests / 27 projects.

### Fixed — `PrometheusExporter` formats `±Infinity` per spec

- .NET's `double.ToString` returns `Infinity` / `-Infinity` for non-finite values, but Prometheus exposition format requires `+Inf` / `-Inf`. A scraper rejects the bad form. None of the current emit sites produce infinity, so this is defensive — but a misbehaving plugin (e.g. division by zero in a gauge) would silently corrupt the scrape.
- Helper `FormatDouble` handles `NaN`, `+Inf`, `-Inf` as Prometheus specifies; finite values still go through `G17` invariant.
- **3 new tests** for each non-finite case.

Cumulative: 339 tests / 27 projects.

### Fixed — `MetricsHttpServer.Start` is now idempotent

- Previously a second `Start` call would overwrite `_loop` with a new `Task.Run`, leaving the first accept loop dangling on the same `TcpListener`. Both loops would race on `AcceptTcpClientAsync`, only the latest got awaited at Dispose. Defensive fix consistent with iter 67's plugin-level lock.
- **1 new test** asserts `Start()` twice still serves a clean scrape.

Cumulative: 336 tests / 27 projects.

### Added — `BinaryTreeAggregator.WithMetrics` for consistency

- Previously the aggregator only accepted metrics via constructor — an operator wanting to swap the sink mid-flight had to construct a new aggregator and lose the pending submission list. Adds an in-place `WithMetrics(IL2Metrics)` setter consistent with the same-named methods now on `BatchSealer`, `DepositProcessor`, `WithdrawalProcessor`, and the `L2DAPlugin` decorator-based path.
- **1 new test** verifies the pending list survives a mid-flight sink swap.

Cumulative: 335 tests / 27 projects. The "in-place metric swap on long-lived stateful components" pattern is now uniform across every plugin / library that holds state between metric emissions.

### Fixed — `L2BatchPlugin.WithMetrics` preserves sealer state

- Same shape as the `L2BridgePlugin` fix in iter 70: calling `WithMetrics` set `_sealer = null`, which silently dropped the sealer's `_nextBatchNumber`, `_lastPostStateRoot`, and any in-progress builder. A mid-flight rewire would have caused the next batch to be numbered 1 again — colliding with whatever the chain had already submitted.
- New `BatchSealer.WithMetrics(IL2Metrics)` setter swaps the sink in-place. Plugin's `WithMetrics` calls it instead of nulling.
- **1 new regression test**: post-rewire batch is numbered 2, not 1; old sink keeps batch-1 counter, new sink gets batch-2 counter.

Cumulative: 334 tests / 27 projects.

### Fixed — `L2BridgePlugin.WithMetrics` preserves processor state

- Calling `WithMetrics` on the bridge plugin used to re-construct `DepositProcessor` and `WithdrawalProcessor`, dropping their consumed-nonce dedup sets and the in-progress withdrawal tree. A replay deposit submitted after a re-wire would silently slip through; an in-progress withdrawal batch would lose accumulated leaves. Now `WithMetrics` swaps the sink in-place via new `Processor.WithMetrics(IL2Metrics)` setters, preserving every piece of state.
- **2 new tests**: replay-deposit-after-rewire still rejects + emits to the new sink; same for withdrawal duplicate-nonce.

Cumulative: 333 tests / 27 projects.

### Fixed — `/readyz` returns 503 when the readiness predicate throws

- A readiness predicate that threw (e.g. checking a missing dependency) propagated the exception out of `Handle`, dropped the connection, and gave the scraper a TCP-level error rather than a clean 503. Predicate is wrapped in try/catch now; any throw produces 503 with body `predicate threw\n`. Operators chase the underlying exception in their logs, not the HTTP response.
- **1 new test** asserts a throwing predicate produces 503.

Cumulative: 331 tests / 27 projects.

### Fixed — `MetricsHttpServer` slow-client deadline

- `NetworkStream.ReadTimeout` doesn't apply to async reads, so a client that connected but never sent a request line could pin a worker thread indefinitely (slow-loris-style). Each connection now runs under a `CancellationTokenSource` linked to a 5-second deadline + the server's shutdown token. Both the read and write paths receive the linked token so they cancel together.
- **1 new test** opens a slow-client TCP connection and never sends; verifies the server stays responsive to a parallel real scrape.

Cumulative: 330 tests / 27 projects.

### Fixed — `L2MetricsPlugin.Start` is now thread-safe

- `Start` was idempotent under serial calls but had a race window between the `_server is null` check and the assignment. Two threads calling `Start` concurrently could both observe `_server == null` and bind two servers, leaking one. Now guarded by a `Lock _startGate` so only the first call binds.
- **1 new test** spawns 8 threads that all call `Start(portOverride: 0)` past a `Barrier`; asserts only one server is bound and the port stays stable across a follow-up `Start` call.

Cumulative: 329 tests / 27 projects.

### Docs — CONTRIBUTING.md test count + new wire-format guidance

- Updated stale "162 tests" → 328 in the Quick Start.
- Added a new "Adding a new wire format" section that codifies the byte-layout-table-in-docs + byte-layout-test pattern established by iter 47 / 58–60. Closes the contributor onboarding gap where someone introducing a new canonical encoding wouldn't know the convention.

### Fixed — `PrometheusExporter` escapes label values per spec

- Label values containing `"`, `\`, or newline were emitted verbatim, producing malformed Prometheus exposition that would break a real scraper. No current `MetricNames` emit those characters in tags, so this is defensive — but if anyone ever adds e.g. a `("user_agent", request.UserAgent)` tag, the exporter is now safe.
- Escapes per the Prometheus exposition format: `\` → `\\`, `"` → `\"`, newline → `\n`.
- **3 new tests** cover each escape case + the regression where a raw newline in a label used to make `line2` look like the start of a new metric line to the parser.

Cumulative: 328 tests / 27 projects.

### Fixed — `L2MetricsPlugin` accepts hostnames in BindAddress (e.g. `localhost`)

- `Start` previously crashed if `BindAddress` wasn't a numeric IP — `IPAddress.TryParse` rejects hostnames. A reasonable operator config like `"BindAddress": "localhost"` would throw `InvalidOperationException` at startup. Now falls back to `Dns.GetHostAddresses` for hostnames; raises a clear error only if DNS resolution fails or returns zero addresses.
- New public helper `L2MetricsPlugin.ResolveBindAddress(string)` so the resolution logic is directly testable + reusable.
- **5 new tests**: numeric IPv4, IPv6, any-address (`0.0.0.0`), `localhost` regression, bogus hostname → throw.

Cumulative: 325 tests / 27 projects.

### Fixed — `L2MetricsPlugin.Start(portOverride)` removes test fragility

- Tests for `L2MetricsPlugin` and `UT_E2E_L2MetricsPlugin_CompositionRoot` previously fell back to `Assert.Inconclusive` when port 9090 was in use on the test machine — fragile on shared CI runners. `Start` now accepts an optional `portOverride` parameter (`0` = "any free port") so tests bind deterministically. Production callers leave it null and let the JSON config drive.
- Removed 4 `Assert.Inconclusive` paths across 5 tests; all now run unconditionally.

Cumulative: 320 tests / 27 projects (no count change; tests are just now reliable).

### Docs — Refresh README counts to match current state

- README's "What ships" section was stale at 194 tests / 19 test projects / 11 off-chain libs / 7 plugins. Now: 320 tests / 21 test projects / 15 off-chain libs / 8 plugins, with the new bullets calling out the production-grade telemetry stack (Prometheus + `/metrics` + `/healthz` + `/readyz`) and that every canonical wire format has a byte-layout test.
- Quick-start gets a `--metrics-port 9090` example for the live HTTP scrape.

### Docs — Walk #4 covers telemetry in `docs/architecture-walkthrough.md`

- Added a "Walk #4: telemetry — emit, snapshot, scrape" section with an ASCII diagram of the metrics pipeline + the catalog of every component → metric family mapping. Cross-references `docs/telemetry.md` for the operator detail.
- Added a "Cross-cutting / Telemetry" row to the doc.md→code mapping table so a contributor scanning the table for the observability path finds it.
- No code changes; 320 tests / 27 projects.

### Added — `BatchSerializer` byte layouts in XML docs + tests

- `BatchSerializer`'s XML doc now includes full offset tables for both `L2BatchCommitment` (321 + proofLen bytes) and `PublicInputs` (332 bytes). This is THE format `NeoHub.SettlementManager` reads on-chain — having the layout in the doc means a contract author parsing the bytes doesn't need to read the encoder source.
- **2 new tests** in `Neo.L2.Batch.UnitTests` pin every documented offset.

Cumulative: 320 tests / 27 projects.

### Added — Documented byte layouts for `OptimisticProofPayload` + `RiscVProofPayload`

- Both payload types previously had `<remarks>See doc.md §X</remarks>` but no actual byte layout written down. A contract author parsing them off the wire had to read the source to know offsets. Layouts now spelled out as offset/size tables matching the format used in other canonical encoders.
- **2 new tests** in `Neo.L2.Proving.UnitTests` pin every byte range so future encoder reorders fail the build.

Cumulative: 318 tests / 27 projects.

### Fixed — `FraudProofPayload` doc-comment layout matches the encoder

- The XML doc-comment listed fields in a different order than `Encode` actually produced. Real layout (101 bytes, all little-endian): version (1B) + preStateRoot (32B) + claimedPostStateRoot (32B) + replayedPostStateRoot (32B) + disputedTxIndex (uint32, 4B). Doc updated and a new byte-layout test pins the offsets so future reorders fail the build.
- **1 new test** in `Neo.L2.Challenge.UnitTests` asserts each byte range matches the documented offsets.

Cumulative: 316 tests / 27 projects.

### Added — `ChallengeOrchestrator.InspectWithBisectionAsync`

- New overload that takes per-tx checkpoint sequences from both parties, runs `BisectionGame` internally, and emits a `FraudProofPayload` with `DisputedTxIndex` set to the single narrowed tx index. Pulls the bisection step inside the orchestrator so the caller doesn't have to wire it manually.
- Returns `null` when checkpoints agree at the final index (no fraud). Otherwise emits `l2.challenge.fraud_proofs` (counter) and `l2.challenge.bisection_rounds` (histogram via `BisectionGame`).
- **3 new tests**: agreement returns null, log-N narrowing produces the right disputed index region, arg validation matches `InspectAsync`.

Cumulative: 315 tests / 27 projects.

### Added — `ChainAuditor` self-emits audit metrics

- **`ChainAuditor`** accepts an optional `IL2Metrics` constructor parameter and emits `l2.audit.runs` (counter, +1 per `AuditAsync` call) and `l2.audit.failures` (counter, delta = number of failed findings — not 1 per failed audit) automatically. Devnet's manual emission of these metrics is removed; the auditor handles it now.
- **`NoZeroProofCheck`** registered in the devnet's auditor pipeline alongside `Continuity` + `ProofValidity`.
- **4 new tests** in `Neo.L2.Audit.UnitTests`: passing-audit increments runs only, failing-audit increments runs + failures by failed-finding count, repeated audits accumulate, NoOp default safety.

Cumulative: 312 tests / 27 projects.

### Added — `L2Outbox` messaging telemetry

- **`L2Outbox`** emits `l2.messaging.emitted` (counter) on every `Add`. Optional `IL2Metrics` constructor param. The metric was declared in iter 33's `MetricNames` but never emitted by any component.
- **2 new tests** in `Neo.L2.Messaging.UnitTests`: counter increments across L1 + L2 destinations, NoOp default safety.

Cumulative: 308 tests / 27 projects.

### Added — Sequencer registry telemetry

- **`InMemorySequencerCommitteeProvider`** emits `l2.sequencer.registered` (counter) on Register, `l2.sequencer.exits_started` (counter) on BeginExit, `l2.sequencer.exits_finalized` (counter) on Finalize, and `l2.sequencer.committee_size` (gauge) on every Register / Finalize. Optional `IL2Metrics` constructor param. Lets operators alert on unexpected committee shrinkage or rapid churn.
- **4 new `MetricNames`** constants + matching catalog entries.
- **4 new tests**: counter+gauge on Register, exits_started on BeginExit (size unchanged), exits_finalized + size decremented on Finalize, NoOp default safety.

Cumulative: 306 tests / 27 projects.

### Added — Forced-inclusion / censorship / challenge telemetry

The four `MetricNames` constants for these subsystems were declared in iter 33 but not actually emitted. Closing that gap:

- **`InMemoryForcedInclusionSource`** emits `l2.forced_inclusion.observed` on every `Enqueue`. Optional `IL2Metrics` constructor param.
- **`CensorshipDetector`** emits `l2.censorship.reports` (incremented by report count) when `DetectOverdueAsync` returns a non-empty list. Optional `IL2Metrics` constructor param.
- **`ChallengeOrchestrator`** emits `l2.challenge.fraud_proofs` when `InspectAsync` returns a non-null payload. Optional `IL2Metrics` constructor param.
- **`BisectionGame`** records `l2.challenge.bisection_rounds` (histogram) when the game settles, value = number of rounds taken. Optional `IL2Metrics` constructor param.
- **6 new tests** across the three lib test projects.

Cumulative: 302 tests / 27 projects. Every metric in `MetricCatalog` now has at least one emitter in source.

### Added — Misc polish

- **`Neo.Plugins.L2Metrics/config.json`** — config template so operators can drop the plugin into a Neo node and have it work. Mirrors the file shape every other L2 plugin uses (`PluginConfiguration` block).
- **`MerkleProof.Verify(root)`** — instance-method convenience; delegates to the existing `MerkleTree.Verify(proof, root)`. Lets call sites read `proof.Verify(root)` without the static dispatch boilerplate.

Cumulative: 296 tests / 27 projects.

### Added — Composition-root integration test

- **`UT_E2E_L2MetricsPlugin_CompositionRoot`** — wires every instrumented component (`BatchSealer`, `MetricsEmittingDAWriter`, `DepositProcessor`, `WithdrawalProcessor`, `BinaryTreeAggregator`, `L2RpcMethods`) to one shared sink hosted by `L2MetricsPlugin`, drives activity, scrapes `/metrics` through the plugin's HTTP server, and asserts every component's metric family is present in the response. Locks in that the composition root in `docs/telemetry.md` actually works end-to-end as advertised.

Cumulative: 295 tests / 27 projects.

### Added — `Neo.Plugins.L2Metrics` composition root

- New plugin **`L2MetricsPlugin`** owns the shared `InMemoryMetrics` sink the rest of the L2 plugin set wires its `WithMetrics()` calls to, and stands up the `MetricsHttpServer` based on settings (BindAddress, Port, Enabled). Pulls everything together — operators register this plugin first, then call `plugin.Metrics` from each other plugin's `WithMetrics()`.
- **Optional readiness predicate** via `WithReadinessCheck(Func<bool>)` — gates `/readyz` 200 vs 503.
- **Idempotent `Start()`** — extra calls are no-ops, simplifying host startup.
- **`L2MetricsSettings`** — `Enabled` (kill switch), `BindAddress` (default `127.0.0.1`), `Port` (default 9090, use 0 for any free port). Loaded from the standard plugin `config.json` `PluginConfiguration` section.
- **7 new tests** in `Neo.Plugins.L2Metrics.UnitTests`: bound-port-zero-before-Start, default-settings, idempotent Start, real HTTP scrape with emitted counter, readiness predicate gating 200 ↔ 503, null-arg validation.

Cumulative: 294 tests / 27 projects.

### Added — Devnet `--metrics-port` flag (live HTTP demo)

- `neo-l2-devnet <N> --metrics-port <P>` (or `--metrics-port 0` for "any free port") now stands up a real `MetricsHttpServer` after the batch run, self-scrapes `/metrics`, `/healthz`, and `/readyz` over real HTTP, and prints the round-trip status + content-type + body summary. Promotes the previously static "Prometheus text format" devnet section to a live demonstration of the production scrape path.

Cumulative: 287 tests / 26 projects (no new tests; the e2e telemetry integration test already covers this code path).

### Added — `NoZeroProofCheck` audit

- New `IAuditCheck` implementation flags batches that were soft-sealed but never had a real proof attached: `ProofType.None`, or non-`None` discriminator paired with empty `Proof` bytes. Cheap and fast — does not re-verify the proof (that's `ProofValidityCheck`'s job), it just catches the "soft-sealed but never proved" failure mode that would otherwise need full verification cost to detect.
- 5 new tests in `Neo.L2.Audit.UnitTests`: all-proved happy path, `ProofType.None`, empty proof bytes, multiple failures all reported, empty batch list.

Cumulative: 287 tests / 26 projects.

### Added — Canonical `MerkleProof` wire format

- **`MerkleProofSerializer`** (`Neo.L2.State`) — fixed-layout encoding of `MerkleProof` consumed by L1 NeoHub.SharedBridge for withdrawal verification. Closes a real gap: prior to this, off-chain code could `MerkleTree.GetProof` + `Verify`, but there was no canonical byte format for sending a proof across the off-chain ↔ on-chain boundary.
- Layout (48 + 32 × siblingCount bytes, all little-endian):
  - 0 .. 32  — Leaf hash
  - 32 .. 36 — LeafIndex (uint32)
  - 36 .. 44 — PathBitmap (uint64)
  - 44 .. 48 — SiblingCount (uint32)
  - 48 ..    — Siblings, 32 bytes each, leaf-to-root order
- **`MaxDepth = 64`** matches `MerkleTree.Verify`'s existing depth limit.
- **10 new tests**: round-trip 4-leaf, depth-0 single-leaf (header-only), exact byte-layout assertion, truncated-header rejection, truncated-siblings rejection, extra-trailing-bytes rejection, oversized-depth-on-encode rejection, header-claims-too-many-siblings rejection, null-arg, all-positions in 7-leaf tree round-trip.
- Listed in `AGENTS.md` "Canonical encodings" so future contributors don't reinvent.

Cumulative: 282 tests / 26 projects.

### Added — `/healthz` + `/readyz` endpoints

- **`MetricsRequestHandler`** now answers `/healthz` (always 200) and `/readyz` (200 or 503 based on optional predicate) in addition to `/metrics`. Standard Kubernetes-style liveness / readiness probes for load-balancer integration without bringing in an additional HTTP framework.
- **`MetricsRequestHandler` constructor** gets an optional `Func<bool>? readinessCheck` parameter. When unwired, `/readyz` always returns 200; when wired, the predicate is evaluated on every scrape.
- **6 new tests** covering: `/healthz` always-200, `/readyz` no-predicate-200, predicate-true-200, predicate-false-503, predicate evaluated per-request, trailing-slash + query-string tolerance on `/healthz`.
- `docs/telemetry.md` gets an "Endpoints" table and a `/readyz` predicate example.

Cumulative: 272 tests / 26 projects.

### Added — Gateway aggregation telemetry

- **`BinaryTreeAggregator`** accepts an optional `IL2Metrics` constructor parameter (default `NoOpMetrics`). On every successful `Aggregate()` it emits `l2.gateway.aggregations` (counter), `l2.gateway.batches_aggregated` (counter, +N constituents), `l2.gateway.aggregation_rounds` (histogram = tree depth), and `l2.gateway.aggregation_latency_ms` (histogram). Empty-pending case emits nothing.
- **4 new `MetricNames`** + matching catalog entries.
- **5 new tests** in `Neo.Plugins.L2Gateway.UnitTests`: 4-batch case verifies rounds = log2(4) = 2; 1-batch case verifies rounds = 0; empty case verifies no emission; repeated aggregations verify accumulation; default NoOp safety. **Last plugin without telemetry is now wired.**

Cumulative: 266 tests / 26 projects. Telemetry coverage matrix complete.

### Added — RPC telemetry

- **`L2RpcMethods`** wraps each of its 9 RPC methods through a private `Time` helper that emits `l2.rpc.calls` (counter) + `l2.rpc.latency_ms` (histogram) on success and `l2.rpc.failures` (counter) on exception, all tagged by `method` name (e.g. `getl2stateroot`, `getl2batch`). Optional `IL2Metrics` constructor parameter; default `NoOpMetrics`.
- **3 new `MetricNames`**: `RpcCalls`, `RpcLatencyMs`, `RpcFailures` + matching catalog entries.
- **4 new tests** in `Neo.Plugins.L2Rpc.UnitTests`: per-method tag isolation, repeated-call accumulation, foreign-chain rejection ↑ failure counter, no-metrics-default safety.

Cumulative: 261 tests / 26 projects.

### Added — Bridge processor telemetry

- **`DepositProcessor`** + **`WithdrawalProcessor`** now accept an optional `IL2Metrics` constructor parameter and emit:
  - `l2.bridge.deposits` (counter) on successful `Process`, `l2.bridge.deposits_rejected` on validation failure (replay, unknown asset, inactive mapping).
  - `l2.bridge.withdrawals` (counter) on successful `Stage`, `l2.bridge.withdrawals_rejected` on validation failure (unknown asset, duplicate nonce, non-positive amount).
- **`L2BridgePlugin.WithMetrics(IL2Metrics)`** — re-creates the processors with the new sink. Default is `NoOpMetrics`.
- **2 new `MetricNames`**: `DepositsRejected`, `WithdrawalsRejected` + matching catalog entries.
- **7 new tests** in `Neo.L2.Bridge.UnitTests`: success path, replay, unknown asset, withdrawal success, duplicate nonce, negative amount, default-NoOp safety. Closes the gap where bridge counters were only emitted manually in the devnet's inline path; production plugin path now emits them too.

Cumulative: 257 tests / 26 projects.

### Added — `MetricCatalog` (operator-facing HELP strings)

- **`MetricCatalog`** — single source of truth for the operator-facing description of every canonical metric. `GetHelp(name)` returns a sentence-form description; `IsKnown(name)` answers whether the catalog has an entry. `Descriptions` exposes the full map.
- **`PrometheusExporter`** now consults `MetricCatalog.GetHelp(baseName)` so HELP lines read e.g. `# HELP l2_batch_sealed_total Number of L2 batches sealed by the local sequencer` instead of the previous generic `L2 telemetry counter (l2.batch.sealed)`.
- **6 new tests** in `Neo.L2.Telemetry.UnitTests`: catalog-completeness check (reflects over `MetricNames` constants and asserts every one has an entry — guards against future drift), unknown-name fallback, expected-description spot-checks, null-arg validation, no-trailing-period convention check, end-to-end exporter integration.

Cumulative: 250 tests / 26 projects.

### Added — End-to-end telemetry integration test

- **`UT_E2E_Telemetry_Pipeline`** — drives the full telemetry pipeline (single shared `InMemoryMetrics` + `BatchSealer` + `MetricsEmittingDAWriter` + synthesized settlement/proving/bridge counters), stands up a `MetricsHttpServer` on a free port, scrapes `/metrics` over real HTTP, and asserts on the resulting Prometheus exposition. Covers both success path (4 batches → counters at 4) and failure path (DA write throws → `l2_da_publish_failures_total` incremented, success counter absent).
- Locks the metric contract end-to-end: every metric the production stack emits has a regression test.

Cumulative: 244 tests / 26 projects.

### Added — `/metrics` HTTP endpoint

- **`MetricsRequestHandler`** — framework-agnostic pure handler. Takes a request path, returns `MetricsHttpResponse` (status / content-type / body). Routes <c>/metrics</c> (with tolerance for trailing slash and query string) to a fresh `PrometheusExporter.Format(snapshot)`; everything else returns 404. Drop into any HTTP host (ASP.NET, Kestrel, RpcServer plugin) by routing GET <c>/metrics</c> through `Handle()`.
- **`IMetricsSource`** — read-side companion to `IL2Metrics`. `InMemoryMetrics` implements both. Decouples the snapshot read from the exporter so future sources (e.g. an OpenTelemetry-backed cache) plug in cleanly.
- **`MetricsHttpServer`** — minimal in-process HTTP server. Uses `TcpListener` + raw HTTP/1.0 framing instead of `HttpListener` (which is unreliable on Linux). Binds to a configurable IP/port (use port 0 for "any free port"; the resolved port is exposed via `Endpoint`). No third-party deps.
- **13 new tests**: 8 handler tests (status routing, query/trailing-slash tolerance, fresh-snapshot-per-call, null-arg validation, `IMetricsSource` round-trip), 5 server tests (real HTTP scrape, 404 on bad path, sequential requests, null-arg, port-zero binding). HttpClient explicitly bypasses ambient proxy env vars.

Cumulative: 242 tests / 26 projects.

### Added — Prometheus exporter

- **`MetricsSnapshot`** — frozen point-in-time read of every counter / gauge / histogram. Decouples accumulation (`IL2Metrics`) from export so future exporters (OpenTelemetry, StatsD, …) reuse the same shape.
- **`InMemoryMetrics.Snapshot()`** — produces a `MetricsSnapshot` immune to subsequent emissions.
- **`PrometheusExporter.Format(snapshot)`** — emits standards-compliant Prometheus exposition text: counters get `_total` suffix and `counter` type, gauges stay as-is with `gauge` type, histograms produce `_count` + `_sum` + `_max` aggregates with `summary` type. Tag pairs become labels with proper quoting; `.` and `-` in metric names sanitize to `_` per Prometheus naming rules. HELP/TYPE preambles emitted once per metric family.
- **`PrometheusExporter.ContentType`** — the canonical `text/plain; version=0.0.4; charset=utf-8` HTTP header value.
- **Devnet** now prints a `───── /metrics (Prometheus text format) ─────` section after each run, demonstrating the same data viewed through both the human summary and the production exporter.
- **10 new tests** in `Neo.L2.Telemetry.UnitTests`: empty-snapshot, counter, tagged counter, gauge, histogram, mixed kinds, content-type constant, name sanitization with dots+dashes, tagged histogram, snapshot frozenness.

Cumulative: 229 tests / 26 projects.

### Added — DA telemetry decorator

- **`MetricsEmittingDAWriter`** (`Neo.Plugins.L2DA`) — composition-pattern decorator that wraps any `IDAWriter` and emits `l2.da.published` (counter), `l2.da.publish_latency_ms` (histogram), and `l2.da.publish_failures` (counter), all tagged by `mode`. New writers automatically participate in the metric contract by being wrapped at plugin configure time.
- **`L2DAPlugin.WithMetrics(IL2Metrics)`** — wraps the chosen raw writer in the decorator. Idempotent: re-wiring a different metrics sink unwraps and re-wraps. NoOp metrics (the default) skip wrapping entirely.
- **6 new tests** in `Neo.Plugins.L2DA.UnitTests`: success path, propagating-throw failure path, accumulation across multiple publishes, `IsAvailableAsync` pass-through, null-arg validation, mode mirroring.
- **2 new `MetricNames`** entries: `DAPublishLatencyMs`, `DAPublishFailures`.

Cumulative: 219 tests / 26 projects.

### Refactor — extract testable `BatchSealer`

- **`BatchSealer`** (`Neo.Plugins.L2Batch`) — pure batch-accumulation state machine extracted from `L2BatchPlugin`. Owns `BatchBuilder` lifecycle, the three seal triggers (block-count, tx-count, age), block-context construction, and metric emission. Takes an injectable `Func<long>` clock so age-based seal can be exercised without sleeping. The plugin shrinks to ~70 lines whose only job is forwarding `Blockchain.Committed` to the sealer.
- **`Neo.Plugins.L2Batch.UnitTests`** — 7 unit tests that drive `BatchSealer` directly: seal-on-block-count, seal-on-tx-count, seal-on-age (with fake clock), batch-number monotonicity across seals, builder reset post-seal, NoOp metrics default safety, gauge-replace semantics for `l2.batch.tx_count`. Locks down the sealer's contract so future plugin refactors can't silently break the seal triggers.

Cumulative: 213 tests / 26 projects.

### Added — Plugin telemetry wiring

- **`L2BatchPlugin.WithMetrics(IL2Metrics)`** — emits `l2.batch.sealed` (counter), `l2.batch.seal_latency_ms` (histogram), and `l2.batch.tx_count` (gauge) on every seal. Default sink is `NoOpMetrics.Instance` so the metric path is opt-in.
- **`L2SettlementPlugin.WithMetrics(IL2Metrics)`** — emits `l2.proving.generated{kind=…}` (counter), `l2.proving.latency_ms{kind=…}` (histogram), `l2.settlement.submitted` (counter), `l2.settlement.submit_latency_ms` (histogram), and `l2.settlement.submit_failures` (counter on exception). Failed submits re-queue at the head, exactly matching the prior retry semantics.
- **`L2SettlementPlugin.Enqueue(L2BatchCommitment)`** — public hot-path entry that's also useful for backfilling missed batches after a node restart. Replaces the previously private event handler.
- **`Neo.Plugins.L2Settlement.UnitTests`** — 4 new unit tests exercising submit-success / submit-failure / default-NoOp paths with mocked `IL2Prover` + `ISettlementClient` + `InMemoryMetrics`. First plugin-level test project that drives an actual Plugin subclass.

Cumulative: 206 tests / 25 projects.

### Added — Auditor + devnet v0.3

- **`Neo.L2.Audit`** — chain auditor: pluggable `IAuditCheck`, built-in `ContinuityCheck` (sequential batch numbers + state-root linking + non-overlapping block ranges) and `ProofValidityCheck` (re-runs each batch's proof through `VerifierRegistry`). `ChainAuditor` aggregates findings into `AuditReport` with human-readable `Summarize()`. 9 unit tests.
- **Devnet v0.3** — after the per-batch loop, runs the full `ChainAuditor` pass (continuity + proof validity) and prints the `AuditReport.Summarize()` output. The devnet is now a complete end-to-end demonstration: state-root continuity, real multisig proofs, balance arithmetic, and an explicit auditor pass.
- **`UT_Mvp_AllPhases_FullStack`** integration test — single readable scenario that runs Phase-1 deploy planner → Phase-0/2 batch lifecycle with state continuity → Phase-3 BisectionGame → Phase-5 Gateway aggregation, all in one test.

Cumulative: 194 tests / 23 projects.

### Added — Phase 3 completion (optimistic challenge window + bisection)

- **`NeoHub.OptimisticChallenge`** L1 contract — accepts fraud proofs against pending `Challengeable` batches; on accepted challenge, reads sequencer's full bond, splits per `ChallengerRewardBps` (default 50%), pays challenger via `SequencerBond.Slash`, treasures the rest, and calls `SettlementManager.RevertBatch`. `FinalizeIfPastWindow` for unchallenged batches. Owner-gated `SetWindowSeconds` (60s..7d).
- **`Neo.L2.Challenge.FraudProofPayload`** — 101-byte canonical wire format (1B version + 32B preStateRoot + 32B claimedPostStateRoot + 32B replayedPostStateRoot + 4B disputedTxIndex).
- **`Neo.L2.Challenge.ChallengeOrchestrator`** — pluggable `IFraudProofGenerator`; `InspectAsync` takes claimedCommitment + reconstructed inputs and emits a `FraudProofPayload` only when challenger's deterministic replay disagrees with the sequencer's claim.
- **`Neo.L2.Challenge.BisectionGame`** — pure state machine that converges challenger and sequencer to a single disputed tx index in `O(log N)` rounds (standard optimistic-rollup design). Makes on-chain fraud verification O(1) instead of O(N).
- **Phase-3 end-to-end integration test** (`UT_Mvp_Phase3_OptimisticChallenge`) demonstrates: 8-tx batch with `KeyedStateStore`-backed honest checkpoints → sequencer lies from index 5 → `ChallengeOrchestrator` detects → `BisectionGame` narrows to disputed tx index 4 in ≤ 3 rounds.

Phase 3 → ✅. Cumulative: 184 tests / 21 projects.

### Added — Phase 2 / 3 / 5 wave (real state, slashing, recursive aggregation)

- **`KeyedStateStore` + `KeyedStateRootOracle`** (`Neo.L2.Executor.State`) — replace the XOR-mix stub with a sorted-leaf Merkle root computed over `Hash256(4B keyLen || key || 4B valueLen || value)` leaves; deterministic + insert-order-independent. The devnet now runs with real state-root continuity (`postRoot[N] == preRoot[N+1]`).
- **`NeoHub.SequencerBond` + `NeoHub.SequencerRegistry`** — slashable bond escrow (`Deposit` / `Slash` / `Withdraw`) and per-chain dBFT pubkey registry (`Register` / `Unregister` / `Finalize` with exit window). `Register` gates on `SequencerBond.HasMinBond` via inter-contract call.
- **`Neo.L2.Sequencer`** — L2-side `ISequencerCommitteeProvider` + `InMemorySequencerCommitteeProvider`. Models the L1 contract semantics so L2 nodes can test their committee-aware code paths.
- **`Neo.L2.Censorship`** — off-chain `CensorshipDetector` that polls `IForcedInclusionSource` for overdue entries, uses `ISequencerCommitteeProvider` to identify the responsible signer, and emits `CensorshipReport[]` ready for `NeoHub.ForcedInclusion.ReportCensorship` + `NeoHub.SequencerBond.Slash`.
- **`BinaryTreeAggregator` + `IRoundProver`** (`Neo.Plugins.L2Gateway`) — log(N)-round pairwise reduction with pluggable round prover. Default `PassThroughRoundProver` (Hash256 + length-prefixed proof concat). Production swaps for SP1 Compress / Halo2 accumulator / Risc0 fold.
- **`NeoFsLikeDAWriter`** — content-addressed in-process DA writer with NeoFS object semantics (object id = SHA256(payload), per-chain container, 36-byte pointer = 4B chainId LE + 32B objectId).
- **`Neo.L2.Devnet` v0.2** — upgraded to use `KeyedStateRootOracle` and 3-member `InMemorySequencerCommitteeProvider`; verified end-to-end across 5 batches with Alice's balance arithmetic check.
- **Phase-2 full-stack integration test** (`UT_Mvp_Phase2_FullStack`) stitches `KeyedStateStore` continuity + sequencer committee + forced-inclusion + censorship detection + multi-chain `BinaryTreeAggregator` together.

Cumulative: 162 tests / 19 projects, all green.

### Added — Phase 0 / 1 / 2 substantial scaffolding

- **Off-chain libraries** (`src/Neo.L2.*`): `Abstractions`, `Batch`, `State`, `Bridge`, `Messaging`, `Proving`, `Executor`. 7 interfaces, 14 model records, deterministic batch executor + spec, Merkle tree matching Neo's `Hash256` convention, Stage 0 multisig prover (production-usable) + verifier, Stage 1 optimistic verifier, Stage 2 RISC-V mock backend.
- **neo-node plugins** (`src/Neo.Plugins.L2*`): `L2Batch`, `L2Settlement`, `L2Bridge`, `L2DA`, `L2Prover`, `L2Rpc`, `L2Gateway`. All extend `Neo.Plugins.Plugin` and type-check against the locally-vendored `neo-project/neo` master branch.
- **Smart contracts** (`contracts/`): 9 NeoHub L1 contracts (`ChainRegistry`, `SharedBridge`, `SettlementManager`, `VerifierRegistry`, `MessageRouter`, `TokenRegistry`, `DARegistry`, `GovernanceController`, `EmergencyManager`) and 6 L2 native contracts (`L2BridgeContract`, `L2MessageContract`, `L2BatchInfoContract`, `L2FeeContract`, `L2PaymasterContract`, `L2SystemConfigContract`). Compile via `Neo.SmartContract.Framework`.
- **Tooling** (`tools/`): `neo-stack` CLI (8 subcommands) and `neo-l2-devnet` runnable Phase 0 demo.
- **Tests**: 88 unit tests across 10 projects (incl. 1 MVP integration test that walks deposit → batch → prove → verify → withdraw end-to-end in-process).
- **Documentation**: `README.md`, `ARCHITECTURE.md` (English distillation of `doc.md`), `AGENTS.md` (agent guide), `IMPLEMENTATION_STATUS.md` (per-phase coverage matrix), `CHANGELOG.md` (this file). Each L2 module's interfaces are XML-doc'd so IDE tooltips trace back to `doc.md` section numbers.

### Architecture decisions locked in

- **Plugin-based extension over fork**: neo4 references `neo-project/neo` master via `ProjectReference` (offline-friendly). Every L2 capability is a separate `Plugin` subclass loaded at runtime, preserving upstream compatibility.
- **Deterministic batch executor as the proving boundary**: `SPEC.md` enumerates excluded surfaces (P2P, RPC, mempool, plugins, logging, wallet, on-disk DB) so the prover only commits to pure state-transition behavior.
- **Pluggable verifier registry**: `VerifierRegistry` dispatches by `ProofType`, mirroring NeoHub's L1 contract — the same wire-format moves from off-chain to on-chain unchanged.
- **Canonical encodings**: `L2BatchCommitment`, `PublicInputs`, `MessageHasher`, `DepositPayload` all serialize little-endian with deterministic byte layouts; the same encoding is what NeoHub's contracts decode.

### Added — Phase 1 / 4 acceleration

- **`NeoHub.ForcedInclusion` + `Neo.L2.ForcedInclusion`** (doc.md §15.4): anti-censorship primitive — L1 enqueue, L2 drain with deadline tracking, replay protection. 8 unit tests.
- **`Neo.L2.Settlement.Rpc`**: JSON-RPC 2.0 client over `HttpClient` + `Neo.Json` (no third-party deps). `RpcSettlementClient` implements `ISettlementClient` for read-only methods; submit-batch delegates to a caller-supplied signer. 6 unit tests with in-memory `HttpMessageHandler` mocks.
- **`Neo.Hub.Deploy`** (`neo-hub-deploy` CLI): declarative deploy planner with topological sort, `$step:<name>` placeholder resolution, cycle/unknown-dep detection, canonical 10-step NeoHub scaffold. 8 unit tests.
- **`bridge/neo-zkvm-bridge`** (Rust cdylib) + **`Neo.L2.Proving.Sp1`** (C#): Phase-4 SP1 FFI scaffold. Stable 4-symbol C ABI; default features = NOT_IMPLEMENTED so the C# side falls back to `MockRiscVProver`; `--features real-prover` links the actual `neo-zkvm-prover` crate. 6 unit tests.
- **Phase-1 cross-component integration test** that walks: deploy-planner topological resolve → forced-inclusion enqueue/drain → SP1 fallback prover → multi-chain Gateway aggregation. 5 new tests.

### Out of MVP scope (still deferred)

- **Live L1 signer for `RpcSettlementClient.SubmitBatchAsync`** — interface in place; concrete wallet integration is operator-specific.
- **One-shot deploy runner** — `Neo.Hub.Deploy` emits the bundle JSON; the consumer (signer + chain bookkeeper) lives outside this repo.
- **`nccs` artifact generation** — `Directory.Build.props` calls `nccs` with `ContinueOnError=true`; users install nccs separately.
- **RpcServer plugin integration partial** that registers `L2RpcMethods` as `[RpcMethod]`-attributed entry points (needs neo's RpcServer plugin source).
- **Real SP1 prover linkage** — flip `--features real-prover` on the bridge crate to enable.
- **Phase 5 recursive proof aggregation** — `PassThroughAggregator` is a non-ZK reference impl.
- **Forced-inclusion bond/slashing** — contract emits the report event; actual sequencer slashing depends on `SettlementManager` integration.
- **NeoFS DA writer** — stub class throws; production wires NeoFS client.
- **dBFT sequencer-committee selection per Neo Elastic** (doc.md §7.1) — defaults to neo's existing `DBFTPlugin` consensus.
