# CI Resource-Aware Verification Handoff — 2026-11-17

## 1. Status and scope

This is a **read-only evidence handoff**, not a CI dispatch plan, release approval, or deployment record.

- Local code-verification baseline: `da63de7b93460d1cce5e0750d713bf0d95b212fa`.
- `external/neo-riscv-vm` at that baseline: `9bfc9fce847f7af69b06af71c69b05e92367af3e`.
- No workflow was dispatched, no schedule was added or changed, no remote branch or tag was pushed, and no deployment was performed while preparing this handoff.
- The only workflow-file follow-up is a comment correction from the historical 352-byte/hash-function description to the implemented 384-byte V2/`hash_public_inputs_v2` description. It does not change CI behavior.
- A later documentation commit does not retroactively turn the baseline into a clean, reviewed release candidate. Record the actual release commit separately when the release owner selects it.

The existing local evidence remains in [release-readiness gaps](./release-readiness-gaps-2026-11-16.md) and the `b1ForcedQueueClosure20261117` object in [release-readiness evidence](./release-readiness-evidence-2026-11-16.json). It includes the final .NET 2991/0/3 result out of 2994, the five-package Rust 136/0 result with three ignored proof tests separately executed, terminal proof 2/2, recursive Gateway proof 1/1, and scoped formal self-tests 91/91. Those are local results, not GitHub Actions results.

## 2. CI resource constraints

1. Do not dispatch `build`, `integration-tests`, `formal-model`, or `sdk-conformance` merely to manufacture a green handoff. No such dispatch is authorized by this document.
2. Do not add cron entries, expand proof matrices, enable automatic retries, or duplicate an already successful run for the same commit and required event.
3. Do not dispatch `build-watcher-image` as a verification shortcut: its dispatch path can publish an image and requires separate operational authorization.
4. Preserve fast compatibility gates and branch protection. The former nightly SP1 schedule was superseded on 2026-11-17 by the owner's explicit CI resource constraint: real-proof lanes now require manual dispatch, with no recurring proof schedule.
5. A resource constraint is not evidence that a gate passed. Ordinary push/PR runs intentionally skip `sp1-release-gates`; that skip must not be recorded as terminal or recursive Gateway proof success.
6. An existing manual run may be reused only when its `headSha`, event, workflow version, required jobs, and required steps all match the release checklist. A nightly or a run for another commit may be a useful technical signal but does not automatically close the candidate-specific release gate.
7. If no suitable existing run is found, leave the item open. Do not automatically queue a replacement. Any future expensive proof run requires a separate, explicit release-owner decision outside this handoff.

## 3. Read-only lookup of existing runs

The following commands **query or download existing records only**. They do not start workflows. They require GitHub CLI and appropriate read access; GitHub CLI was not installed on the preparation machine, so these commands were not executed here.

```bash
export REPO=r3e-network/neo-n4
export CANDIDATE=da63de7b93460d1cce5e0750d713bf0d95b212fa
mkdir -p artifacts/ci-readonly-$CANDIDATE

gh run list -R "$REPO" \
  --commit "$CANDIDATE" \
  --limit 50 \
  --json databaseId,workflowName,event,headSha,status,conclusion,createdAt,updatedAt,url \
  > "artifacts/ci-readonly-$CANDIDATE/runs.json"
```

An empty result means **no reusable run was found**, not failure and not success. Do not infer CI status from the local test totals.

For a run selected from that inventory, preserve its metadata before downloading any artifacts:

```bash
export RUN_ID=<existing-run-database-id>
export RUN_DIR="artifacts/ci-readonly-$CANDIDATE/$RUN_ID"
mkdir -p "$RUN_DIR"

gh run view -R "$REPO" "$RUN_ID" \
  --json attempt,databaseId,workflowName,event,headSha,headBranch,status,conclusion,createdAt,startedAt,updatedAt,url,jobs \
  > "$RUN_DIR/run.json"
gh run view -R "$REPO" "$RUN_ID" --log > "$RUN_DIR/run.log"
sha256sum "$RUN_DIR/run.json" "$RUN_DIR/run.log" > "$RUN_DIR/SHA256SUMS"
```

Only download artifacts belonging to that same run, and only when they are needed for review:

```bash
gh run download -R "$REPO" "$RUN_ID" -D "$RUN_DIR/artifacts"
```

Do not print repository secrets, live fixture contents, credentials, or operator keys into the evidence directory. Downloaded artifacts may contain sensitive operational data and must be handled under the repository's normal access controls.

## 4. Evidence review checklist

For every existing run considered for reuse, record the following without starting another run:

- [ ] `headSha` exactly equals the candidate commit; `databaseId`, `attempt`, `event`, URL, and timestamps are retained.
- [ ] The workflow file and direct submodule commits are recorded. For the local baseline, the direct gitlinks are `neo` `0a362a2bc7f3375c8f944c8bc4cf2d19edfff2d5`, `neo-devpack-dotnet` `82117c4799fde63e8c230e9e9696b66d794c6ed7`, `neo-riscv-vm` `9bfc9fce847f7af69b06af71c69b05e92367af3e`, `neo-vm-rs` `afc2de3401d437613b881f3482d052e59ebfb2ec`, and `neo-zkvm` `a428ff964699e3979c13e6e50876cad16f64d9e2`.
- [ ] A claimed SP1 release run has successful `SP1 workspace release`, `SP1 host real proof`, and `SP1 gateway recursive proof` jobs. The real-proof steps themselves completed successfully; skipped, missing, cancelled, or stale steps are not accepted.
- [ ] `SP1 compatibility and manual release proof gate` and `RISC-V guest blob freshness` are successful for the same relevant run and commit. A green aggregate produced by skipped release lanes on push/PR is not release-proof evidence.
- [ ] The terminal log identifies both `prove_and_verify_real_zk_proof` and `verify_rejects_mismatched_public_input_hash`; the Gateway log identifies `proves_and_host_verifies_real_recursive_gateway_groth16`.
- [ ] SDK reuse retains both offline and live JSON summaries. Live reports must show non-zero discovered/executed counts for all four languages; absent credentials or zero executed tests remain open.
- [ ] Integration artifacts are read from the same run. The optional `run-load-test` step currently prints placeholder messages only and is not performance, soak, or DoS acceptance evidence.
- [ ] Downloaded files and logs are hashed promptly because workflow artifacts have retention limits.
- [ ] Failed or cancelled records are preserved as failed/cancelled. No automatic retry, rerun, or new-candidate creation is implied by this checklist.

## 5. Handoff decision

| Item | Current handoff state |
| --- | --- |
| Local B-1 code/protocol repair | Locally implemented and verified as described in the linked evidence |
| GitHub Actions run URL for the baseline | Not collected; no remote run was requested |
| G-5 candidate CI closure | Open |
| Four-language live SDK closure | Open |
| Deployment rehearsal and independent audit | Open |
| Mainnet readiness | Not established |

This handoff intentionally stops here. It does not arrange expensive CI, weaken proof requirements, or convert local success into release approval. If a required gate has no acceptable existing evidence, its status remains open pending a separate owner decision.
