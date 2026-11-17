# B-2 Small-Scale Live-Network Acceptance Checklist — 2026-11-17

## Scope and status

Use this checklist on an **isolated Neo N3 testnet or a reviewed private network** to accept positive native-GAS fees for forced inclusion, complete transaction boundaries, RPC/CLI resource behavior, and node recovery. It is a manual execution and evidence-collection procedure, not evidence of completed live-network validation, and it does not close B-2, G-3, G-4, G-6, or G-7.

- This change only writes the checklist and runs local tests. It broadcasts no transactions, deploys nothing, spends no funds, triggers no CI, and runs no real SP1/Gateway proofs.
- Do not use mainnet funds. Do not flood a shared testnet, run concurrent stress, or exceed the approved budget.
- Real proofs are outside this checklist; B-2 fee acceptance does not replace the G-5 release gate for a candidate commit.
- The starting code baseline is `3f8a0f4ffc2dc22c1f0377623f4565baee4166c3`. Every later acceptance run must record its actual candidate commit; this baseline must not be presented as evidence for a different candidate.

## 1. Freeze the execution and resource budget

- [ ] Record the main-repository commit, every submodule commit, chain ID, network magic, RPC endpoints, RollupHub/SharedBridge hashes, and deployment-report path. Review every dirty submodule first and explicitly exclude or include it; never claim the workspace is clean.
- [ ] Record the exact hashes of the RollupHub NEF/manifest, compiler, native executor, and ELF/VK. Stop on any mismatch with the deployment readback.
- [ ] Use isolated, low-balance test accounts and a separate RPC quota. Record the operator, approved maximum GAS expenditure, maximum broadcasts, concurrency, duration, and deadline. Use keys only through a reviewed wallet/HSM boundary; never write them to logs or this checklist.
- [ ] Fix the initial smoke budget at **concurrency 1, at most 8 successful paid enqueues, and at most 10 minutes**. These initial runaway-prevention limits are not production-capacity or throughput claims.
- [ ] Before extending the load, separately approve the target rate, total transaction count, RPC rate limit, and fee cap; increase only one dimension at a time. Never automatically retry an unknown broadcast outcome, and never present local mock or placeholder load output as live-network stress evidence.
- [ ] Agree on stop conditions in advance: a hash, network, or chain-ID mismatch; unexpected charges; a nonce/txHash mismatch; discontinuous node state; an indeterminate broadcast outcome; two consecutive RPC transport failures; any budget limit; or observed impact on other users.

## 2. Read-only preflight (no broadcast)

- [ ] Confirm that RPC returns the approved network magic and that RollupHub `getFee` equals the approved **positive integer in datoshi**. The contract default of 0 cannot pass this acceptance.
- [ ] When using `neo-hub-deploy deploy-testnet --dry-run` to review the candidate deployment plan, provide `--expected-network`, an explicit `--forced-inclusion-fee`, and the governance and VK/replay-domain parameters. A dry-run validates only the plan; it cannot replace `getFee` readback from the deployed contract.
- [ ] Record the paying account, the RollupHub native-GAS balance, and the current queue head/tail. Store every balance as an integer in datoshi; do not reconcile with floating-point GAS amounts.
- [ ] Use a reviewed signer to construct the outer call `RollupHub.EnqueueForcedTransaction(chainId, encodedTx, txHash)`. Forced inclusion uses Neo's single-SHA-256 unsigned-transaction identifier, not an ordinary double-SHA-256 message digest.
- [ ] Simulate before broadcasting. Simulation must HALT, and the sender witness must satisfy the contract; nested GAS payment must use sufficient witness scope under the reviewed Neo wallet rules. Record the complete outer-transaction byte length, system fee, network fee, and VM gas, not just inner execution gas.
- [ ] Apply Neo core's **102400-byte** limit to the outer transaction. An inner encoded transaction may reach 102400 bytes, but that does not imply it remains broadcastable after outer parameters, witnesses, and signatures are added. If it does not fit, retain the failure evidence; never quietly shrink the sample and claim the boundary passed.

## 3. Funded positive case and atomic rollback

- [ ] Broadcast one minimal valid transaction and retain the outer txHash, application log, and returned nonce. After the target finality depth, read `getForcedInclusion(chainId, nonce)` and compare the sender, txHash, complete canonical entry, and deadline byte for byte.
- [ ] Reconcile the RollupHub native-GAS balance increase to exactly `getFee`. The sender's total change additionally includes the system fee and network fee; record all three separately rather than combining them as a contract fee.
- [ ] Confirm that event `(chainId, nonce, sender, txHash)` matches queue storage and that the nonce advances exactly once. Queries for the same known txHash are idempotent. For an unknown broadcast outcome, query the transaction/queue first instead of directly rebroadcasting.
- [ ] Separately verify that an empty transaction, a 102401-byte transaction, an incorrect txHash, an incorrect/inactive chainId, and an unauthorized GAS payment are rejected with FAULT. After each failure, the queue head/tail, target nonce, and RollupHub fee balance must not advance.
- [ ] Reuse local real-NeoVM evidence for the 65475/65476-byte entry boundary and the 102400-byte inner transaction. Execute the maximum sample on the live network only if outer size, simulated gas, fees, and budget all pass; otherwise mark it unaccepted, not passed.

## 4. RPC/CLI and node recovery

- [ ] Execute the preflight and enqueue through the actual operator RPC/CLI paths, not only test doubles. Record request-size limits, response latency, timeouts, 429/5xx responses, RPC errors, and node-resource observations; do not invent a universal performance threshold in this checklist.
- [ ] Run serially within the initial budget first. Any sustained load requires separately approved rate and duration; retain raw time series and summaries, distinguishing success, FAULT, transport-unknown, and client cancellation.
- [ ] At a safe test point, restart the batcher/message-source processes. Verify the finalized cursor hash, rematerialization of unconsumed nonces, consumption reconciliation against committed artifacts, and a continuous L2 block checkpoint. Never delete the event store to manufacture a successful recovery.
- [ ] Retain separate evidence for failures before and after persistence: failure before a return may release the reservation for retry; failure after a returned confirmation must idempotently retry the same canonical batch. Recovery scanning currently grows linearly with history; this checklist makes no large-scale startup-performance claim.
- [ ] Stop immediately and preserve evidence on any missing message, duplicate slot, broken state-root chain, cursor on the wrong chain, or duplicate unknown-outcome broadcast.

## 5. Evidence and closure criteria

For each case, retain redacted JSON and the hash of the raw log, including at least:

```json
{
  "commit": "<exact-candidate-commit>",
  "networkMagic": "<expected-network>",
  "chainId": "<l2-chain-id>",
  "rollupHub": "<contract-hash>",
  "case": "<named-case>",
  "outerTxHash": "<transaction-hash-or-null>",
  "nonce": "<queue-nonce-or-null>",
  "feeReadbackDatoshi": "<integer>",
  "outerTxBytes": "<integer>",
  "systemFeeDatoshi": "<integer>",
  "networkFeeDatoshi": "<integer>",
  "vmState": "<HALT-or-FAULT>",
  "finalityObserved": false,
  "balanceDeltaDatoshi": "<integer-or-null>",
  "logSha256": "<sha256>"
}
```

Never include a WIF, private key, bearer token, complete wallet file, or RPC credential. Transaction hashes are not private keys, but the evidence directory remains subject to operator access controls.

B-2 can close only after all of the following are completed and signed off: positive fee readback; real payment and balance reconciliation; atomic rollback for negative cases; outer-transaction boundary determination; approved real RPC/CLI sustained-load results; restart and unknown-outcome handling; and the exact candidate commit with complete log/hash evidence. This checklist and local unit tests do not mean these items are complete.

## Local prerequisite gates

Run from the repository root in Windows PowerShell:

```powershell
dotnet test tests/Neo.L2.Messaging.UnitTests/Neo.L2.Messaging.UnitTests.csproj --no-restore -p:NuGetAudit=false --nologo
dotnet test tests/Neo.L2.Bridge.UnitTests/Neo.L2.Bridge.UnitTests.csproj --no-restore -p:NuGetAudit=false --nologo
dotnet test tests/Neo.Plugins.L2Batch.UnitTests/Neo.Plugins.L2Batch.UnitTests.csproj --no-restore -p:NuGetAudit=false --nologo
```

Local validation on 2026-11-17 confirmed that a source reserved but not confirmed before process reconstruction can recover: Messaging **74/74**, Bridge **106/106**. These results do not replace live-network restart, funded, or sustained-load evidence.
