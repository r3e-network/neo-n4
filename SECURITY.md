# Security Policy

Thank you for taking the time to report a security issue. This document describes
how to disclose vulnerabilities in **Neo Elastic Network (`neo4`)** responsibly.

## Scope

In scope:

- Smart contracts in `contracts/` (the deployable NeoHub L1 suite) and N4 L2
  native contracts maintained in the r3e Neo core fork.
- Foreign-side on-chain code in `external/foreign-contracts/` (Solidity router,
  Solana Anchor program).
- Off-chain `.NET` libraries in `src/Neo.L2.*/` and plugins in `src/Neo.Plugins.L2*/`.
- Rust crates in `bridge/`, `watchers/`, and `sdk/rust/`.
- Tools in `tools/` (CLI surface that signs / submits transactions).
- Cryptographic primitives and wire-format encoders.
- Cross-chain bridge attack surface (replay protection, signature verification,
  asset accounting, message routing).

Out of scope:

- Unmodified upstream behavior inherited from
  [`neo-project/neo`](https://github.com/neo-project/neo) (report there
  directly). N4-specific deltas maintained in the
  [`r3e-network/neo`](https://github.com/r3e-network/neo) fork are in scope.
- Test fixtures (`tests/`, `samples/`) — these are not run in production paths.
- Third-party dependencies. Report upstream first; we'll bump after a fix lands.
- DoS via excessive resource consumption when the operator has disabled
  rate-limiting / fee gating that's available in the framework.
- Behavior of the `ExternalBridgeStubVerifier` (Phase-A devnet contract,
  `bridgeKind == 0` sentinel, documented as devnet-only and explicitly
  excluded from the production deploy bundle).

## Reporting a vulnerability

Please **do not file a public GitHub issue** for vulnerabilities. Instead:

1. Prefer GitHub's enabled
   [private vulnerability reporting form](https://github.com/r3e-network/neo-n4/security/advisories/new).
   If GitHub reporting is unavailable, email the **R3E Network security mailbox**
   at **security@reborn.com** with the subject line `neo4 security: <short description>`.
2. Include reproduction steps, affected commit hash, and your assessment of impact
   (e.g., funds at risk, censorship, liveness, data integrity).
3. If your finding requires demonstration code, prefer a small standalone reproducer.

You will receive an acknowledgement within **72 hours**. We aim to provide an
initial impact assessment within **7 calendar days** and a coordinated disclosure
timeline within **14 days**.

## Coordinated disclosure timeline

| Phase | Target |
|-------|--------|
| Acknowledgement | ≤ 72 hours |
| Impact assessment | ≤ 7 calendar days |
| Patch availability | ≤ 90 calendar days (sooner for actively-exploitable bugs) |
| Public disclosure | After patch is broadly deployed, or 90 days, whichever first |

If a reported issue is being actively exploited or trivially exploitable with
funds at risk, we move to expedited remediation (target: ≤ 7 days to patch).

## Severity guidance

We classify reports using the following rubric. The category determines the
remediation timeline and the reporter recognition.

**Critical** — direct theft of user funds; forged inbound messages or batch
commitments; bypass of the SharedBridge / ExternalBridge replay protection;
forged signatures accepted by an on-chain verifier; bypass of the optimistic-
challenge slashing flow.

**High** — denial of withdrawals; bypass of forced-inclusion guarantees;
sequencer-committee impersonation; bypass of `GovernanceController` admission
checks; cryptographic primitive misuse in production paths.

**Medium** — incorrect metric emission that misleads operators; race conditions
in non-financial state; persistence-layer corruption recoverable from L1.

**Low** — documentation drift, error-message confusion, minor information leaks
in non-sensitive surfaces.

## Operator security responsibilities

The framework provides the cryptographic primitives, replay protection, and
auth gates. Operators are responsible for:

- **L1 signer integration** — implement `INeoTransactionSigner` with a KMS / HSM
  or threshold wallet and use it through `RpcTransactionSender`. The bundled
  `LocalKeyTransactionSigner` is for controlled local/test deployments, not a
  production key-custody design. Production implementations available:
  `AwsKmsTransactionSigner` (AWS Cloud KMS), 
  `AzureKeyVaultTransactionSigner` (Azure Key Vault HSM), 
  `HsmCliTransactionSigner` (external HSM CLI). See 
  [`docs/wallet-integration.md`](docs/wallet-integration.md) for detailed setup.
- **Key management** — `neo-external-bridge genkey` writes private keys 0600
  on POSIX; rotate via committee-replacement governance proposals.
- **Production deployment refusal** — do NOT register
  `NeoHub.ExternalBridgeStubVerifier` with `ExternalBridgeRegistry`; the stub
  exists for devnet acceptance testing only and is excluded from
  `neo-hub-deploy`'s default bundle. Deploy CI should refuse a registration
  whose `bridgeKind == 0`.
- **Forced-inclusion anti-spam configuration** — development deployments may
  use RollupHub's default fee of zero, but production `neo-hub-deploy` requires a positive fee,
  sets it through `setFee`, and verifies it through `getFee` after deployment. The fee token is
  native GAS and funds remain in RollupHub; there is no configurable token or recipient. Its
  `OnNEP17Payment` accepts only the exact fee paid by the transaction sender. Large entries use
  continuation storage to respect Neo core's 65535-byte value limit. Operators must still measure
  funded target-network costs and outer-transaction fit before setting production fee policy.
- **Verifier-upgrade governance** — use `RegisterVerifierViaProposal` (with
  council threshold + timelock) rather than the owner-only `RegisterVerifier`
  for production upgrades.
- **`*WithProof` variants** — `SettlementManager.VerifyWithdrawalLeafWithProof`
  and `EmergencyManager.EscapeHatchExitWithProof` are the canonical multi-leaf
  verification paths. The non-`*WithProof` variants are single-leaf fast paths
  valid only when the tree collapses to a single leaf (root == leaf).
- **Audit before mainnet** — independent third-party audit of contracts and
  off-chain crypto paths is strongly recommended before any deployment that
  custody user funds.

## KMS and HSM security guidelines

When using cloud KMS or hardware security modules, operators must implement:

- **Least-privilege IAM** — KMS signing permissions should be scoped to exact key ARNs. Never use `*` wildcards in KeyId patterns. Separate signing keys from encryption keys and data decryption operations.
- **Key rotation policies** — Configure automatic rotation for AWS KMS (default 1 year) or Azure Key Vault lifecycle management (recommended 90 days). Verify new key material before deprecating old keys via `CheckKeyStatusAsync()`. Use signature cache invalidation (`InvalidateSignatureCache`) after successful migration.
- **Network partition tolerance** — All signers implement fallback strategies for temporary network unavailability:
  - Cached signatures reduce KMS dependency during transient outages
  - Command timeout configuration prevents indefinite blocking
  - Circuit breaker patterns prevent cascading failures
- **Audit trail requirements** — CloudWatch Logs (AWS) or Azure Monitor (Azure) must capture all KMS API calls. Retain logs for minimum 90 days for compliance review.
- **Disaster recovery procedures** — Document key export paths with proper authorization chains: multi-party approval (3-of-5 or 4-of-7 council) for production key exports. Test restoration procedures quarterly with simulated disaster scenarios.
- **Access control boundaries** — Separate dev/test/staging/production environments with distinct KMS instances or key aliases. Never share keys across accounts. Use separate managed identities for each environment.
- **Secret management hygiene** — Never store private keys in plaintext. WIF-based local testing (`LocalKeyTransactionSigner`) is production-prohibited. Rotate environment variable access tokens every 30 days.
- **Hardware security boundary** — HSM CLI integration must maintain memory-safe external processes. Validate JSON input/output with schema validation. Clear sensitive data from process memory space via secure cleanup routines.

For detailed operational procedures, see [`docs/wallet-integration.md`](docs/wallet-integration.md).

## Verifying releases

No production release tag has been published yet. The repository's `0.1.0`
package version is pre-release metadata, not evidence that a `v0.1.0` tag or
binary release exists. Until the first release, deploy only an explicitly
reviewed commit and record the superproject plus every submodule SHA.

The release policy requires signed tags and published maintainer keys. Once a
release exists, verify its actual tag with:

```bash
git tag --verify <published-tag>
```

Do not infer release authenticity from a version string or an unsigned archive.

## Known advisories without an available fix

GitHub reports three open Dependabot alerts on the default branch that the CI
`rust-audit` job does not see, because that job reads the RustSec database and
RustSec has no entry for them. They are recorded in
[`scripts/ci/known_advisories.json`](scripts/ci/known_advisories.json) and
checked on every pull request by `scripts/ci/verify_known_advisories.py`, which
fails when an entry stops matching the lockfile it names. Run it with `--live`
to diff the register against the open alerts.

| Advisory | Package | Severity | Reachability |
| --- | --- | --- | --- |
| [GHSA-vj64-rjf3-w3v7](https://github.com/advisories/GHSA-vj64-rjf3-w3v7) | `p3-challenger` 0.3.3-succinct | high | **reachable** |
| [GHSA-3g92-f9ch-qjcm](https://github.com/advisories/GHSA-3g92-f9ch-qjcm) | `p3-symmetric` 0.3.3-succinct | low | not reachable |
| [GHSA-rhfx-m35p-ff5j](https://github.com/advisories/GHSA-rhfx-m35p-ff5j) | `lru` 0.12.5 | low | not reachable |

The high-severity one matters. `MultiField32Challenger::duplexing` is not
collision resistant in the way Fiat-Shamir requires: partial-chunk aliasing on
absorb, a non-injective squeeze and high-bit truncation for BN254 digests let
distinct observation streams produce identical challenges. The pinned SP1 6.2.1
stack uses that challenger in its outer layer — `slop-bn254` declares it as its
`Challenger`, `slop-basefold` instantiates it, and `sp1-recursion-circuit`
mirrors it in-circuit — so the proofs `neo-zkvm-host` produces, which are the
ones the on-chain `Sp1Groth16Verifier` accepts, are produced under the affected
construction. For a chain that settles on a validity proof, that weakens the
guarantee against a malicious prover.

There is no in-tree mitigation: the challenger lives inside `sp1-sdk`, which is
pinned at `=6.2.1`, and nothing selects a different one. The affected crate is
also linked into the guest ELF, not only the host prover —
`cargo tree -p neo-zkvm-guest --edges normal,build` resolves
`sp1-zkvm 6.2.1 → slop-bn254 6.2.1 → slop-challenger 6.2.1 → p3-challenger 0.3.3-succinct`.

A fix exists upstream with a known minimal target: `sp1-sdk` 6.2.2 is the first
release whose `slop-challenger` pins `p3-challenger =0.4.3-succinct`. Bumping
only the host does not help, and does not stay guest-neutral either: the guest's
`slop-*` requirements are carets (`^6.2.1`) while the 6.2.2 host closure requires
`^6.2.2`, so cargo unifies them upward inside the guest tree and the reproducible
guest ELF changes. The fix is therefore a coordinated pin refresh to sp1 6.2.2 —
`sp1-zkvm` and `sp1-sdk` together — which cascades into `vk_manifest`, the
Gateway embedded batch VK words, the Gateway ELF/VK, the Groth16 release vectors
and the on-chain `ExpectedProgramVKey`. It belongs in the SP1 pin-refresh window,
with real proofs and an on-chain key update, never piecemeal.

The other two are recorded as not reachable, with the evidence in the register:
every sponge call site in the pinned stack hashes a fixed-length input, and the
only dependent of `lru` never constructs the affected `IterMut`.

## Related documentation

- [`docs/security-model.md`](docs/security-model.md) — full threat model and
  trust-boundary catalogue.
- [`docs/architecture-trust-boundaries.md`](docs/architecture-trust-boundaries.md) —
  per-component trust assumptions.
- [`docs/spec-gap-plan.md`](docs/spec-gap-plan.md) — known limitations
  tracked against the canonical spec.
