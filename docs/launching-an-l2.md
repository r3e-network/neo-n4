# Launching a new L2 chain on Neo Elastic Network

This guide walks an operator from `git clone` to a registered, batch-producing
L2 chain. It also documents every plug-in point where chain-specific logic can
be customized without forking the framework.

The framework treats each L2 as an independent execution kernel + a uniform
NeoHub registration. Custom chains differ in *config* (chain id, DA mode,
proof type, sequencer model) and *injected components* (transaction executor,
DA writer, prover, sequencer source). Everything else — settlement protocol,
message routing, withdrawal verification — is shared.

---

## Quickest path: the `new-l2` composite

```bash
# Single command: generates chain.config.json, initializes the node working
# directories (data/ logs/ Plugins/), and scaffolds a custom-executor project
# (csproj + executor skeleton + state seam + tx builder + KeyedStateStore
# adapter + README) PLUS a sibling MSTest project with 3 starter tests.
neo-stack new-l2 --name MyChain --chain-id 1099 --template rollup --output ./my-l2

# After the composite runs, the operator's "Next" output points at:
#   1. dotnet build + dotnet test for the executor scaffold
#   2. neo-stack validate for chain.config.json sanity-checks
#   3. dotnet run --project tools/Neo.L2.Devnet -- 5 --config ./my-l2/chain.config.json
#   4. edit MyChainExecutor.cs to replace the placeholder NoOp with real opcodes
```

Use the [`new-l2` composite](#quickest-path-the-new-l2-composite) when you want
the simplest path to a buildable + testable + devnet-previewable starter. Use
the [5-command path below](#quick-path-5-commands-to-a-running-l2) when you
want fine-grained control (e.g. skipping the executor scaffold for chains that
will use `ReferenceTransactionExecutor`).

### Reusing a chain directory and checking genesis

Run the preview from the repository root. It uses the built-in reference executor.
The generated project has its own tests. To run custom logic, wire the executor
into your host and use a proof profile that covers that logic. Template settings
alone establish no throughput or confirmation-time guarantee.

- `new-l2` needs empty executor and test directories. `create-chain` preserves
  an existing matching config and refuses to overwrite edits. To continue from
  an edited config, use `validate` and `init-l2`. Initialization reads `daMode`
  from the config. An explicit `--da` must agree with it. The default `rollup`
  uses NeoFS, while `zk-rollup` uses L1. `Local` is reserved for local storage.
  If supplied, `milestonePerBlockMs` must be a positive 32-bit unsigned integer
  and `validators` must be an array of nonempty public key strings. An empty
  array is valid for scaffolding. Check the keys and committee against the
  reviewed node configuration before launching a sequencer.
- Run `neo-stack bootstrap-genesis --chain-id 1099 --output ./my-l2` after
  reviewing the config. Check `genesis-manifest.json` against your trusted
  deployment record. Registration automatically reads the local manifest
  unless you specify `--genesis-manifest`. Any explicit `--genesis-state-root`
  must match the selected manifest.
- Registration and both settlement factories require a matching nonzero
  `chainId` in a manifest. For a legacy root-only file, verify the root and
  chain identity independently before adding the ID. The reader accepts
  camelCase or PascalCase, rejects duplicate or ambiguous fields, and accepts
  only version 1 when `schemaVersion` is present.
- Stop the node before rechecking with `--force`. An existing manifest protects
  a database whose root has moved past genesis. If a nonempty RocksDB has no
  manifest, `--force` can replace its contents after saving a checkpoint at
  `data/state.before-genesis-<id>`. Check that this is the intended directory
  before proceeding. `--ephemeral` writes a manifest without persisting the
  state and refuses a nonempty `data/state` directory.

### Importing a deployment report

`init-l2 --from-deploy-report` and `register-chain --from-deploy-report` can
both install files by default. For a read-only preview, pass
`register-chain --dry-run --from-deploy-report <file>`. With a report,
an explicit network magic, registry, verifier, bridge or message adapter must
match the report. You can choose another RPC endpoint on the same network.
To use independent contract settings, omit the report and provide all four
hashes. Verify the report against the intended network and chain first. It needs a matching
`l2ChainId`, an HTTP(S) RPC URL and a single deployment entry per contract.
A missing or null `blockIndex` means the deployment height is unknown.

A report marked `dryRun: true` or containing a simulated deployment is usable
only for `register-chain` previews. The preview writes no deployment files.
`init-l2` and `register-chain --broadcast` reject simulated reports.

For live reports the importer compares the generated JSON with existing
`l1.deployed.json`, `l1.wireproduction-notes.json`, and each plugin's
`config.json` and `config.from-deploy.json`. It reuses equivalent files
without rewriting them. If a file differs, import into a fresh chain directory
using a copy of the reviewed `chain.config.json` and compare the result with
the active files. Keep overrides such as metrics ports and finality settings
under operator review. Do not remove active settings to force an import.

Missing files are staged beside their destinations and installed individually
without overwriting existing files. If the process stops while publishing, keep
the node stopped and repeat the same command with unchanged inputs to complete
the set. Publication is atomic per file. A report alone does not establish that
the contracts are live or that a registration transaction succeeded.

## Quick path: 5 commands to a running L2

```bash
# 1. Generate config from a template (rollup / zk-rollup / validium / sidechain).
neo-stack create-chain --chain-id 1099 --template rollup --output ./my-l2
# Use a single named value per enum, for example L2RollupMode.
# Registration checks --chain-id against this file even in plan-only mode.
neo-stack validate ./my-l2/chain.config.json

# 2. Review a Neo.CLI protocol config whose ValidatorsCount and genesis
#    StandbyCommittee match chain.config.json validators, then initialize the
#    sequencer/batcher/prover state directories without overwriting that config.
neo-stack init-l2 --chain-id 1099 --output ./my-l2 \
    --node-config /secure/reviewed/sequencer-config.json \
    --batcher-node-config /secure/reviewed/batcher-config.json

# 3. Print the L1 registration plan (run during permissioned admission phase
#    or governance-approved semi-permissionless / permissionless modes).
#    Without --operator/--verifier/--bridge/--message: prints plan-only.
#    With those four UInt160 hashes plus the reviewed non-zero genesis state root:
#    emits the canonical 91-byte configBytes and immutable root you submit together.
neo-stack register-chain --chain-id 1099 --output ./my-l2 \
    --operator <hash> --verifier <hash> --bridge <hash> --message <hash> \
    --genesis-state-root <authenticated-non-zero-UInt256>

# 4. Print the bridge adapter deploy plan (one-time per new chain).
neo-stack deploy-bridge-adapter --chain-id 1099 --output ./my-l2

# 5. Put a reviewed Neo.CLI + DBFTPlugin deployment under ./my-l2/node and the
#    release prove-batch binary under ./my-l2/prover. Each command supervises a
#    real child process and remains attached, so start these in separate service
#    units or terminals rather than pasting them sequentially into one shell.
#
# Terminal / service A: dBFT sequencer node.
neo-stack start-sequencer --chain-id 1099 --output ./my-l2 \
    --neo-cli ./my-l2/node/Neo.CLI.dll

# Terminal / service B: separate SP1 prover daemon.
neo-stack start-prover --chain-id 1099 --output ./my-l2 \
    --prover ./my-l2/prover/prove-batch

# Terminal / service C (optional): dedicated batcher follower. Use a separate
# Neo.CLI deployment root and data directory; never point two node processes at
# the same database.
neo-stack start-batcher --chain-id 1099 --output ./my-l2 \
    --neo-cli ./my-l2/batcher-node/Neo.CLI.dll \
    --data-dir ./my-l2/batcher-data
```

Wallet-gated steps (#3, #4, and `submit-batch`) retain deterministic plan mode.
For `--broadcast`, supply `--rpc <url>` and `--expected-network <magic>` or
their chain-specific bridge equivalents. The sender checks the network,
simulates the invocation, calculates fees, obtains a signature and broadcasts
the signed transaction. It waits for every execution to report HALT.
After a confirmation timeout, check the transaction hash before resubmitting.
The built-in CLI signer reads a WIF from `NEO_N4_OPERATOR_WIF`. For production
HSM/KMS integration see the [signer-command protocol](./operator-signer-command-protocol.md).

### Signed Operations: Complete Wallet Integration Walkthrough

The Phase-6 CLI wallet integration enables **fully automated L1 operations**
for chain registration, bridge deployment, and batch submission. All three
commands support two signing modes:

1. **WIF mode** — Simple development/testing with `--wif-env NEO_N4_OPERATOR_WIF`
2. **Signer-command mode** — Production-grade external HSM/KMS integration via `--signer-command`

---

#### 1. Chain Registration (`neo-stack register-chain --broadcast`)

Register your L2 chain on L1 `NeoHub.RollupHub` (Lean NeoHub Pillar 1):

```bash
# Step 1: Prepare the operator's private key
export NEO_N4_OPERATOR_WIF="<your WIF string>"

# Step 2: Generate config and genesis manifest
neo-stack create-chain --chain-id 1099 --template rollup --output ./my-l2
neo-stack bootstrap-genesis --chain-id 1099 --output ./my-l2

# Preview the registration and its RollupHub target without writing files
neo-stack register-chain --dry-run \
    --chain-id 1099 \
    --output ./my-l2 \
    --operator <sequencer-operator-hash> \
    --verifier <zk-verifier-hash> \
    --bridge <shared-bridge-hash> \
    --message <shared-bridge-hash> \
    --genesis-state-root <root-from-genesis-manifest> \
    --rollup-hub <rollup-hub-hash>

# Step 4: Broadcast with wallet integration
neo-stack register-chain \
    --chain-id 1099 \
    --output ./my-l2 \
    --operator <sequencer-operator-hash> \
    --verifier <zk-verifier-hash> \
    --bridge <shared-bridge-hash> \
    --message <shared-bridge-hash> \
    --genesis-state-root <root-from-genesis-manifest> \
    --rollup-hub <rollup-hub-hash> \
    --broadcast \
    --rpc https://your-l1-rpc.example:10332 \
    --expected-network 894710606

# Successful readback includes these lines
#   Chain state     : active, 91 configuration bytes matched
# RollupHub registration for chain 1099 verified.
```

After HALT, the CLI runs one read-only script against RollupHub. It checks
`isActive`, `getGenesisStateRoot` and the complete `getChainConfig` result
in one VM snapshot. A later governance update can change the configuration
while leaving the genesis root intact. If verification fails, inspect the
printed transaction hash and current state before resubmitting.

| Exit code | Registration readback |
| --- | --- |
| 15 | Chain is inactive or absent. |
| 16 | Genesis root differs from the submitted root. |
| 17 | Read failed or the response was malformed. |
| 18 | Stored configuration differs from the submitted 91 bytes. |

For a configuration change on a hub that supports the §3.2 ABI, use
`updateChain(chainId, configBytes)` with the same chain ID in both arguments.
The one-argument form reads the ID from the configuration. Both direct methods
require the owner and are unavailable after governance lock. Neither changes
the genesis root. Check your deployed manifest before choosing an overload.

#### Registration labels and data availability

`validate` and `register-chain` reject DA settings that RollupHub cannot register.
Validity requires L1. Validium requires NeoFS, External or DAC. Sidechain,
Settled and Optimistic allow all four public tiers. Local storage cannot be
registered as public DA. These checks concern the security label and DA tier.
Check [proof support](#choosing-a-proof-for-the-deployed-hub) separately.

#### 2. Bridge Adapter Deployment (`neo-stack deploy-bridge-adapter --broadcast`)

Run `neo-stack deploy-bridge-adapter --chain-id 1099` to list the five built-in
L2 token IDs and decimal pairs. Supply all five mapping fields to preview
one canonical 50-byte mapping. Use the L1 token hash from your deployment.

Use `Nep17`, `Stablecoin` or `Rwa` for generic assets with 0–18 decimals on
each side. Platform mappings require the exact L1 and L2 decimal pair
shown by the CLI. SharedBridge checks these pairs on registration and when
building a governance action. All three flags must be encoded as 0 or 1.
Before upgrading an existing deployment, check stored mappings with
`getMapping` and `AssetMappingSerializer.Decode`. The upgrade does not rewrite
existing records. A registration can refresh flags, but cannot change the
L2 token, asset type or decimals of a stored L1 mapping on that chain.

For example, set `L1_USDT` to that hash and preview the platform USDT mapping.

```bash
neo-stack deploy-bridge-adapter --chain-id 1099 --side both --dry-run \
    --l1-asset "$L1_USDT" --l2-asset 0x694b40fda0e039baced2037593504862d7724024 \
    --asset-type PlatformUsdt --l1-decimals 6 --l2-decimals 6
```

Offline mode runs without network access or signing. For a devnet broadcast,
provide the SharedBridge hash, both RPC URLs and both network magic values.
The two `--*-wif-env` arguments name local environment variables.

```bash
neo-stack deploy-bridge-adapter --chain-id 1099 --side both --broadcast \
    --bridge "$SHARED_BRIDGE" \
    --l1-rpc "$L1_RPC" --l1-expected-network "$L1_MAGIC" --l1-wif-env L1_OPERATOR_WIF \
    --l2-rpc "$L2_RPC" --l2-expected-network "$L2_MAGIC" --l2-wif-env L2_OPERATOR_WIF \
    --l1-asset "$L1_USDT" --l2-asset 0x694b40fda0e039baced2037593504862d7724024 \
    --asset-type PlatformUsdt --l1-decimals 6 --l2-decimals 6
```

Add `--l2-owner` and `--l2-system-account` together only to configure the native
bridge before registration. Both chains must pass simulation and fee checks
before either signature is requested. Both signatures precede the first send.
The CLI confirms L1 and checks the SharedBridge mapping and reverse index before sending L2.
It then checks both native asset lookups and both decimal values.

**The transactions settle independently.** If a confirmation or readback fails,
inspect the printed transaction hash and on-chain mapping first. If only L2 is
missing, repeat the mapping fields with `--side l2` and the L2 connection and
signer options. Omit `--bridge` and the L1 connection and signer options.
Use `--side l1` for L1 alone. Each side still needs both asset IDs and decimal pairs.

##### Check a deposit before signing

Set `MAPPING_HEX` to the current 50-byte SharedBridge `getMapping` result in hex.
For an offline rehearsal, use the hex after `Canonical SharedBridge mapping` in
the adapter preview. With the platform USDT mapping above, 1,000,000 L1 units
produce 1,000,000 L2 units.

```bash
neo-bridge deposit --bridge "$BRIDGE" --asset "$L1_USDT" --target-chain 1099 \
    --recipient "$L2_RECIPIENT" --amount 1000000 --mapping "$MAPPING_HEX"
```

`--mapping` checks the asset, target chain, active flag and exact conversion offline.
Omit it to build the same invocation without a mapping-specific estimate. Confirm
both chains' current mappings before signing. The supplied hex is not sent to L1.

SharedBridge checks the amount before allocating a nonce or requesting a transfer.
For 8→6 decimals, use a multiple of 100 L1 units. A deposit of 101 would lose one
unit and is rejected. The N4 genesis V1 limit is `2^128` **L2 smallest units per
mint**. Split larger deposits into exactly representable amounts. A withdrawal
record already carries the L1 payout, so use it unchanged when claiming.

#### 3. Batch Submission (`neo-stack submit-batch --broadcast`)

`neo-stack submit-batch --file <path>` decodes the commitment offline and prints
the planned method. A successful inspection does not verify the proof or check
live hub state. Zk uses `submitAndFinalizeBatchV2`. Multisig uses `submitBatchV2`
and leaves a pending batch unless you add `--atomic-finalize`.

RollupHub limits the entire encoded commitment to 65,535 bytes, including its
321-byte header. An otherwise decodable batch can exceed this limit. The CLI
reports the reason in inspection mode and stops before signing in broadcast mode.

```bash
# Inspect the batch and the planned method offline
neo-stack submit-batch --file ./my-l2/batches/batch-00000042.bin

# Check the V2 inputs against the commitment without contacting L1
neo-stack submit-batch --dry-run \
    --file ./my-l2/batches/batch-00000042.bin \
    --public-inputs ./my-l2/batches/batch-00000042.inputs.bin

# Broadcast with ZK proof (atomic finalize automatically triggered)
neo-stack submit-batch \
    --file ./my-l2/batches/batch-00000042.bin \
    --broadcast \
    --rpc https://your-l1-rpc.example:10332 \
    --expected-network 894710606 \
    --rollup-hub <rollup-hub-hash> \
    --l1-message-hash <l1-message-commitment> \
    --block-context-hash <block-context-commitment> \
    --forced-inclusion-count 0

# Success output:
# ✓ Batch 42 submitted to L1 RollupHub:
#   Method           : submitAndFinalizeBatchV2
#   Chain ID         : 1099
#   Block range      : 100-150
#   Pre-state root   : 0x...
#   Post-state root  : 0x...
#   Proof type       : Zk
#   Atomic finalize  : true
```

Use one of the following input sources in either inspection or broadcast mode.

- `--public-inputs <path>` takes the exact 384 bytes returned by
  `BatchSerializer.EncodePublicInputs(artifact.PublicInputs)`. Save these bytes
  to a separate file from the same batch. The CLI checks the 12 shared fields,
  queue count and binding consistency, and the complete V2 digest. It extracts
  the two hashes and count for the usual four-argument contract call.
- With `--l1-message-hash` and `--block-context-hash`, the CLI reconstructs
  the V2 inputs locally when the forced count is zero. For a non-empty queue
  the count alone cannot identify its entries. Use the file for offline checking
  or let the required pre-signing simulation check the live queue on RollupHub.

Combining a file with individual fields, supplying a legacy 352-byte file,
or providing mismatched inputs fails with exit code 6. Offline validation cannot
establish which transactions are currently at the L1 queue head. Never combine
`--dry-run` with `--broadcast`.

`--settlement-manager` remains accepted as a CLI alias for `--rollup-hub`, and `--l1-message-hash` permits the zero hash (`0x00...00`) when no L1->L2 messages are swept into the batch. L2RPC nodes also expose `getlatestbatchnumber` (`get_latest_batch_number` / `getLatestBatchNumber` in all four SDKs) for O(1) head discovery without binary probing.

`--forced-inclusion-count` defaults to `0` and accepts at most 256 entries. Production
broadcasts use the four-argument `submitBatchV2` / `submitAndFinalizeBatchV2` ABI:
`commitmentBytes`, `l1MessageHash`, `blockContextHash`, and `forcedInclusionCount`.
RollupHub derives the forced-queue binding from its own validated storage entries; the signer
never supplies that binding. Legacy V1 methods are migration-only and reject non-zero counts.

### Security Best Practices

**Key management:**

```
Development (test networks only):
  NEO_N4_OPERATOR_WIF="<plaintext-wif>"
  ⚠️ Never commit WIF to version control!
  ⚠️ Never use mainnet keys in dev environments!

Production (HSM/KMS required):
  --signer-command /path/to/signer-daemon
    --signer-account 0x...
    --signer-verification-script 0x...
    --signer-placeholder-invocation-script 0x...
  ✨ Key never leaves HSM
  ✨ Deterministic script shape verification
```

**Preflight validations:**

All commands validate RPC URLs (HTTP(S) only), network magic matching, non-zero hashes,
and proper configuration BEFORE any signature attempt. Invalid inputs are rejected early
with descriptive error messages.

**Common exit codes:**

- 0: Success
- 1-6: Command-specific validation errors
- 10: Invalid RPC endpoint format
- 12: Missing or invalid wallet configuration (WIF/signer-command)
- 13: Transaction failed after broadcast (VM state check)
- 130: User cancellation

For complete error code documentation, see each command's usage help.

### Production settlement composition

`L2SettlementPlugin.WireProduction(...)` is the production composition root for L1
settlement. It consumes the plugin's `PluginConfiguration` and constructs one shared
`JsonRpcClient`, a network-pinned `RpcTransactionSender`, `RpcSettlementClient`,
`RpcForcedInclusionEventScanner`, `RpcForcedInclusionFinalizationClient`, and
`RpcForcedInclusionSource`. When `SharedBridgeHash` is set, it also constructs an owned
`RpcSharedBridgeDepositSource` (unless the host passes an explicit `depositSource`). When
`MessageRouterHash` is set, it constructs an owned `RpcMessageRouter` with a durable
`L1ToL2Enqueued` event scanner (unless the host passes an explicit `messageRouter`). Both
are installed on the batcher via `WireL1MessageInbox` before the sealed-batch sink.
When `OptimisticChallengeHash` is set, it constructs an `RpcSettlementWindowFinalizer`
so the settlement reconcile cadence finalizes expired challenge windows.
Forced-inclusion scanner, source, and finalizer are always wired as one production unit;
custom/test DI remains available through `Wire(...)`.

Configure every production identity explicitly in
`Plugins/Neo.Plugins.L2Settlement/config.json` before calling `WireProduction`:

```jsonc
{
  "PluginConfiguration": {
    "ChainId": 1099,
    "L1RpcEndpoint": "https://reviewed-l1-rpc.example:10331",
    "ExpectedNetwork": <l1-network-magic>,
    "SettlementManagerHash": "<real non-zero SettlementManager UInt160>",
    "ForcedInclusionHash": "<real non-zero ForcedInclusion UInt160>",
    "OptimisticChallengeHash": "",
    "SharedBridgeHash": "<real non-zero SharedBridge UInt160>",
    "L2BridgeHash": "",
    "MessageRouterHash": "<real non-zero MessageRouter UInt160>",
    "ProofType": 3,
    "Enabled": true
  }
}
```

Empty `L2BridgeHash` defaults to `NativeContract.L2Bridge.Hash` for N4 L2s.
Empty `MessageRouterHash` leaves MessageRouter caller-supplied (or omitted).
Leave `OptimisticChallengeHash` empty for the shipped RollupHub. The optional
finalizer supports separate deployments with an existing challenge window.
Setting a hash cannot enable optimistic submissions on RollupHub.

The checked-in sample intentionally leaves the network and contract hashes unset.
Production wiring rejects missing or relative/non-HTTP endpoints, missing network magic,
malformed/zero/equal contract hashes, a zero signer account, and any WIF/private-key field
in plugin configuration. Pass an `INeoTransactionSigner` instance from the host instead;
the plugin never reads, stores, logs, or disposes signer key material.

For the SP1 validity profile, build the complete execution/proving dependency stack before
calling `WireProduction`. The state store, signer, DA writer, witness store, and queue directories
remain caller-owned:

```csharp
using var state = new RocksDbKeyValueStore("/var/lib/neo-l2/state");

// First deployment only: bootstrap the reviewed Neo protocol settings into this exact store.
NeoVMGenesisBootstrap.Run(state, reviewedProtocolSettings);
var observedInitialRoot =
    Sp1StateWitnessSource.InitializeGenesisContractBindings(state);

// Persist this non-zero root in the signed deployment manifest before batch 1. On every
// restart, load the persisted value and reject any mismatch rather than adopting a new root.
if (!observedInitialRoot.Equals(operatorManifest.InitialStateRoot))
    throw new InvalidDataException("SP1 genesis state root differs from the deployment manifest");

// Register this exact value atomically with the ChainRegistry config. The ZK profile,
// signed deployment manifest, and L1 trust anchor must never use different roots.

var sp1 = Sp1SettlementExecutionStack.Create(
    chainId: 1099,
    state,
    operatorManifest.InitialStateRoot,
    executorPath: "/opt/neo-n4/bin/neo-zkvm-executor",
    executorSha256: Convert.FromHexString(operatorManifest.ExecutorSha256Hex),
    executorScratchDirectory: "/var/lib/neo-l2/executor-scratch",
    proverQueueDirectory: "/var/lib/neo-l2/batches",
    verificationKeyId: operatorManifest.BatchVerificationKeyId);

var forcedSource = settlementPlugin.WireProduction(
    batchPlugin,
    sp1.Executor,
    daWriter,
    proofWitnessStore,
    sp1.Prover,
    sp1.Profile,
    hsmOrKmsSigner,
    forcedInclusionEventRocksDbStore,
    forcedInclusionDeploymentHeight,
    forcedInclusionFinalityDepth: 1,
    knownForcedInclusionNonces: migrationSeed,
    maxAutomaticRetries: 3,
    l1FinalizedHeight: () => operatorL1FinalizedHeight,
    sequencerCommitteeHash: () => operatorCommitteeHash,
    sharedBridgeDepositEventStore: sharedBridgeDepositEventRocksDbStore,
    sharedBridgeDeploymentHeight: sharedBridgeDeployBlock,
    messageRouterEventStore: messageRouterEventRocksDbStore,
    messageRouterDeploymentHeight: messageRouterDeployBlock);
// With SharedBridgeHash configured, batchPlugin.DepositSource is the owned
// RpcSharedBridgeDepositSource (ScanAndDrainAsync at seal). With MessageRouterHash
// configured, WireProduction owns RpcMessageRouter + L1ToL2Enqueued scanner.
```

`ExecutorSha256Hex` must come from a reviewed/signed release manifest, not be calculated from the
same mutable path at process startup. Each invocation copies the executable into a private scratch
directory while hashing it, executes only that digest-matched copy, validates the complete
`NEO4EXR1` request/result/post-state/public-input binding, and atomically replaces the full state.
N4 genesis V1 rejects contract descriptor add/remove/replace operations and unsupported native or
consensus behavior. Expanding that profile requires a coordinated guest/VK/verifier protocol
upgrade; it is not a runtime flag.

The prover queue is a security boundary, not a temporary scratch directory. On Unix the queue and
archive directories are forced to `0700`, every artifact is `0600`, and symlinks or foreign-owned
entries fail closed. Defaults cap the combined watch/archive footprint at 16 GiB and 64
content-addressed tasks; operators may lower the limits with `--max-queue-bytes` and
`--max-queue-tasks`. Do not configure a TTL. After the durable proof manifest records
`SettlementFinalized`, the settlement pipeline writes `<content-hash>.proof.ack`; the daemon checks
its 32-byte body and only then prunes the matching request and proof set.

`forcedInclusionDeploymentHeight` is the block that deployed the configured contract. The
caller-owned event store must be durable in production. `knownForcedInclusionNonces` and
`RegisterNonce` are recovery/migration hooks only; normal operation discovers
`ForcedTxEnqueued` from finalized L1 blocks through `getblock` + `getapplicationlog`.

Every settlement transaction is preflighted, signed for `ExpectedNetwork`, broadcast, and
confirmed with a `HALT` application log before the durable pipeline records success; zero
transaction hashes are rejected. `L2SettlementPlugin.Dispose()` releases only the RPC stack
created by `WireProduction`. The signer and all dependencies supplied to either wiring API
remain caller-owned and must be disposed by the host in its normal shutdown order.

Settlement reconciliation is strictly ordered by canonical batch number. A missing predecessor,
permanently invalid proof/artifact, reverted batch, unresolved transaction status, DA failure, or
forced-inclusion finalization failure increments a durable per-artifact retry checkpoint. After the
configured bound (default 3, allowed range 1–100), the earliest artifact becomes `Poisoned`; later
batches remain durable but cannot be proved or submitted around it. Restarts preserve the exact
batch number, artifact content hash, retry count, and last bounded error.

Monitor `GetRecoveryStatusAsync()` plus `l2.settlement.pending`,
`l2.settlement.confirmation_lag_batches`,
`l2.settlement.retries`, and `l2.settlement.poisoned`. Recovery is deliberately explicit: correct
the prover/DA/RPC/L1 state first, verify the displayed content hash, reset that exact artifact, then
run reconciliation again:

```csharp
var status = await settlementPlugin.GetRecoveryStatusAsync();
if (status.State == SettlementRecoveryState.Poisoned)
{
    await settlementPlugin.RecoverPoisonedBatchAsync(
        status.BlockedBatchNumber!.Value,
        status.ArtifactContentHash!);
    await settlementPlugin.ReconcileAsync();
}
```

Recovery retains the canonical artifact, proof, known L1 transaction hash, and forced-inclusion
reservations, so normal idempotent L1 reconciliation still decides whether a broadcast must be
observed, replaced, or left untouched. There is no operator "skip" or local terminal-rejection
button: defining a protocol-safe terminal rejection requires an explicit chain-governance policy
for state-root continuity, deposits, messages, withdrawals, and forced inclusions.

### Neo.CLI bundle and dBFT committee state

`r3e-network/neo-node` is not published, so this repository deliberately does
not fabricate or auto-download a mutable node distribution. Build the mature
Neo.CLI and DBFTPlugin sources you have reviewed against the pinned
`r3e-network/neo` core, then deploy each role with plugins adjacent to the
Neo.CLI entry assembly:

```text
my-l2/node/
├── Neo.CLI.dll
├── config.json
└── Plugins/
    └── DBFTPlugin/
        ├── DBFTPlugin.dll
        └── DBFTPlugin.json
```

`config.json` must live beside the Neo.CLI entry assembly. Its
`ApplicationConfiguration.Storage.Path` must resolve to the role's isolated data
directory; the sequencer config must also enable `UnlockWallet.IsActive`, name an
existing wallet, and pair with `DBFTPlugin.json` where
`PluginConfiguration.AutoStart=true`. The batcher has its own deployment root,
`config.json`, database, and `Neo.Plugins.L2Batch` config with the same `ChainId`.
`neo-stack` intentionally does not pass Neo.CLI `--config` or `--db-path`
overrides: current Neo.CLI option binding reconstructs wallet settings and can
drop the auto-unlock flag, leaving DBFTPlugin loaded but consensus stopped.

The DBFTPlugin remains unmodified. Its existing call to
`NativeContract.NEO.GetNextBlockValidators` now reads the canonical validator
set stored by `L2SystemConfigContract`. The genesis committee authorizes initial
configuration; subsequent committee rotation is an owner-authorized native
transaction, not an off-chain callback:

```bash
neo-stack start-sequencer --chain-id 1099 --output ./my-l2 \
    --node-config ./my-l2/node/config.json \
    --sync-only --broadcast --rpc http://existing-l2-rpc:10332 \
    --expected-network <magic>
```

The command parses and canonicalizes `chain.config.json.validators`, checks its
count against the node's `ValidatorsCount`, simulates the native call, signs,
broadcasts, and confirms the pending rotation. The old committee then commits the
new `NextConsensus` at the next deterministic committee-refresh block; only after
that block does native state promote pending to active. `neo-stack` polls
`getSequencerValidators` until that activation (bounded by
`--committee-activation-timeout-seconds`). A genesis-matching set can start without
RPC; a rotated set must either complete this scheduled activation or already match
finalized native state queried through `--rpc`.

For a fully in-process demo without L1, see `tools/Neo.L2.Devnet`:

```bash
dotnet run --project tools/Neo.L2.Devnet -- 5
# 5 batches end-to-end, real KeyedStateStore continuity, post-run audit pass

# Or preview your operator-template config end-to-end (the post-run RPC
# snapshot's getsecuritylabel will reflect the JSON's §16.2 dimensions):
dotnet run --project tools/Neo.L2.Devnet -- 5 --config ./my-l2/chain.config.json

# Sanity-check the JSON before running anything against L1:
neo-stack validate ./my-l2/chain.config.json
# ✅ valid: chainId=1099 securityLevel=Optimistic daMode=NeoFS ...
# (or ❌ pointing at exactly the field that's wrong)
```

---

## Adding custom chain logic (optional)

Most L2 chains specialize how transactions execute on their chain — gaming
rollups want fast counter increments, exchange validiums want orderbook ops,
privacy sidechains want proof-verification opcodes. The framework's seam is
[`ITransactionExecutor`](../src/Neo.L2.Executor/ITransactionExecutor.cs) — one
method, deterministic per [`SPEC.md`](../src/Neo.L2.Executor/SPEC.md), wired
into the standard pipeline so sealing / proving / settlement / fraud-proof
all just work without further plumbing.

```bash
# 1. Scaffold a starter custom-executor project (csproj + executor skeleton +
#    state seam + tx builder + KeyedStateStore adapter + README in one go).
#    Add --with-tests to also emit a sibling tests project that pins the
#    placeholder opcodes (3 starter tests: NoOp success + empty-tx failed +
#    unknown-opcode failed).
neo-stack scaffold-executor --name MyChain --chain-id 1099 --with-tests

# Output (default ./samples/executors/MyChainExecutor):
#   MyChainExecutor.csproj
#   MyChainExecutor.cs              ← ITransactionExecutor with a NoOp placeholder
#   IMyChainState.cs                ← state seam + InMemory impl
#   MyChainTxBuilder.cs             ← canonical tx-byte builders
#   MyChainKeyedStateStoreAdapter.cs← production bridge to KeyedStateStore
#   README.md                       ← 5-step customization checklist
#
# With --with-tests, also: ./samples/executors/MyChainExecutor.UnitTests/
#   MyChainExecutor.UnitTests.csproj
#   Usings.cs
#   UT_MyChainExecutor.cs           ← 3 starter tests (NoOp success + edge cases)

# 2. The scaffold compiles + tests pass as-is. Build + test:
dotnet build samples/executors/MyChainExecutor /p:NuGetAudit=false
dotnet test  samples/executors/MyChainExecutor.UnitTests /p:NuGetAudit=false

# 3. Edit MyChainExecutor.cs — replace Opcode.NoOp with your chain's opcodes
#    (IncrementCounter, EmitWithdrawal, EmitMessage, AppSpecificOp, …).
#    Each opcode is one byte at offset 0; the rest is opcode-specific body.
#    Mirror new opcodes' tests in UT_MyChainExecutor.cs as you add them.
```

Working reference for what a "real" custom executor looks like:
[`samples/executors/Sample.CounterChainExecutor`](../samples/executors/Sample.CounterChainExecutor) —
3 opcodes (IncrementCounter / EmitWithdrawal / EmitMessage), per-sender state
mutation, withdrawal emission, L2→L2 messaging via canonical
`MessageBuilder.Build`, full SPEC.md determinism. End-to-end-tested
through `ReferenceBatchExecutor` + `KeyedStateRootOracle` + multisig
prover/verifier in
[`tests/Neo.L2.IntegrationTests/UT_E2E_CustomExecutor_FullStack.cs`](../tests/Neo.L2.IntegrationTests/UT_E2E_CustomExecutor_FullStack.cs).

The scaffold's `KeyedStateStoreAdapter` is the bridge that lets your
executor's writes participate in the post-state-root oracle. With it wired,
`BatchExecutionResult.PostStateRoot` reflects the actual mutations (not a
synthetic XOR of the receipt root) — see
[`UT_KeyedStateStoreAdapter.cs`](../tests/Sample.CounterChainExecutor.UnitTests/UT_KeyedStateStoreAdapter.cs)
for the parity pin against direct `KeyedStateStore` writes.

To see a custom executor running through the full devnet pipeline (deposits +
state mutations + receipts + withdrawals + DA + proving + verification + audit):

```bash
# Run the in-process devnet with the Sample.CounterChainExecutor wired in.
# Each batch adds a deposit (as before) PLUS three Counter txs that exercise
# IncrementCounter (state mutation), EmitWithdrawal (withdrawal channel),
# EmitMessage (L2→L2 cross-chain channel).
dotnet run --project tools/Neo.L2.Devnet -- 5 --executor counter

# Look for the "[exec]" line per batch — gas + txRoot + L2-to-L2 root all
# come from the Counter executor's actual outputs. The post-run RPC
# snapshot's "state entries" count includes the Counter writes alongside
# the deposit-induced bridge balance.
```

---

## Templates

`neo-stack create-chain --template <name>` picks one of eleven starting points:
four general-purpose base templates plus the seven official elastic chains.
Each writes a different `chain.config.json` (chainMode + daMode + proofType +
security label set per `doc.md` §6 + §16.2):

| Template     | chainMode        | daMode    | proofType  | SecurityLevel | Exit             |
|--------------|------------------|-----------|------------|---------------|------------------|
| `rollup`     | L2RollupMode     | NeoFS     | Zk         | Optimistic    | Delayed          |
| `zk-rollup`  | L2RollupMode     | L1        | Zk         | Validity      | Permissionless   |
| `validium`   | L2ValidiumMode   | NeoFS     | Zk         | Validium      | Delayed          |
| `sidechain`  | SidechainMode    | NeoFS     | Multisig   | Sidechain     | Permissionless   |
| `dex`        | L2ValidiumMode   | NeoFS     | Zk         | Validium      | Delayed          |
| `gaming`     | L2RollupMode     | NeoFS     | Zk         | Optimistic    | Delayed          |
| `defi`       | L2RollupMode     | L1        | Zk         | Validity      | Permissionless   |
| `social`     | L2RollupMode     | NeoFS     | Zk         | Optimistic    | Delayed          |
| `nft`        | L2ValidiumMode   | NeoFS     | Zk         | Validium      | Delayed          |
| `payment`    | L2RollupMode     | L1        | Zk         | Validity      | Permissionless   |
| `enterprise` | SidechainMode    | NeoFS     | Multisig   | Sidechain     | OperatorAssisted |

`RollupHub.IsProofTypeCompatible` enforces the security label in NeoHub §3.2.
`ProofRouting.AcceptsProofType` mirrors that rule. No label accepts `proofType: None`.
`neo-stack validate` also checks the routes in the default deployment plan.
Warnings are informational, so check the output even when the command exits zero.

All templates default to `sequencerModel: DbftCommittee` (Neo-native one-block
finality). All can be edited post-`create-chain` — the JSON is operator
property.

For ready-to-run sample configs covering distinct use cases (general-purpose
DeFi rollup / gaming chain / DEX validium / privacy sidechain), see
[`samples/`](../samples/README.md). Each sample is verified end-to-end via
`neo-l2-devnet --config samples/<name>.config.json`.

### Choosing a proof for the deployed hub

The default `Neo.Hub.Deploy` plan registers two routes on `ZkVerifier`. Check
the actual deployment before submitting a batch, especially for custom plans.

- **Zk** uses `Sp1Groth16Verifier`. Check the program verification key against
  the release manifest. `start-prover` launches the SP1 daemon. The `rollup`
  template can keep `securityLevel: Optimistic` while submitting Zk proofs.
- **Multisig** uses `MultisigVerifier` for Sidechain or Settled. Check the
  registered sequencers and the configured quorum. Use committee attestations
  for the `sidechain` and `enterprise` templates. The SP1 daemon cannot produce them.

**Optimistic commitments are for local experiments.** The label table permits
them for Sidechain, Settled and Optimistic. The current `RollupHub.SubmitBatchCore`
rejects them before verification because no challenge window is wired. Adding a
verifier alone cannot enable settlement. Use `OptimisticLocalHostComposition` to
exercise the local workflow. A production rollout would require a hub that opens
a challenge window, adjudicates disputes and enforces its deadline at finalization.

## Architecture: where custom logic plugs in

The framework's extension surface is a set of interfaces that each L2 wires
to its own implementation. The sample wiring lives in
`tools/Neo.L2.Devnet/Program.cs`; production deployments substitute their own
classes at the same call sites.

```
┌─────────────────────────────────────────────────────────────────┐
│ Settlement (NeoHub)                — operator-shared, immutable │
│   ChainRegistry · SharedBridge · SettlementManager · ...        │
└──────────────────┬──────────────────────────────────────────────┘
                   │  IL2BatchExecutor.ApplyBatchAsync
                   │  ITransactionExecutor.ExecuteAsync
                   │  IL2Prover.ProveAsync       ──► IL2ProofVerifier
                   │  IDAWriter.PublishAsync     ──► IDAWriter.IsAvailableAsync
                   │  ISequencerCommitteeProvider.GetActiveCommitteeAsync
                   │  IForcedInclusionSource.DequeueOverdueAsync
                   │  IL2Metrics.IncrementCounter / RecordHistogram / SetGauge
                   ▼
┌─────────────────────────────────────────────────────────────────┐
│ Per-L2 plug-in (you implement / configure)                      │
└─────────────────────────────────────────────────────────────────┘
```

### Six extension points operators commonly customize

- **`ITransactionExecutor`** — Default: `ReferenceTransactionExecutor`.
  Swap for domain-specific opcodes; `neo-stack scaffold-executor`
  emits a starter, [`Sample.CounterChainExecutor`](../samples/executors/Sample.CounterChainExecutor)
  is the working reference.
- **`IL2Prover`** / **`IL2ProofVerifier`** — Default: Multisig /
  Optimistic / Mock-RiscV. Swap for Stage 2 (ZK validity):
  `prove-batch daemon` (out-of-process Rust prover at
  `bridge/neo-zkvm-host/`).
- **`IDAWriter`** — Development default: NeoFS simulation (`NeoFsLikeDAWriter`)
  or a persistent local store when `--data-dir` is set; `External` uses
  `InMemoryDAWriter` for tests/demos. Production requires
  `WithProductionBackend` with `NeoFsRestDAWriter` + `NeoFsRestDAReader`
  (or an equivalent reviewed adapter) and independent retrieval validation;
  L1 mode uses `JsonRpcL1DAWriter` with a signed-transaction confirm path.
- **L1 deposit drain** — Production: prefer
  `L2SettlementPlugin.Wire(..., depositSource:, messageRouter:, l1FinalizedHeight:, sequencerCommitteeHash:)`
  or `WireProduction(...)` with the same optional args; settlement installs the inbox on the batcher
  via `WireL1MessageInbox` before the sealed-batch sink. Lifecycle is **Drain (reserve) → durable
  seal → ConfirmConsumed**; failed persist releases reservations. Local/devnet:
  `InMemorySharedBridgeDepositSource` with the same reserve/confirm contract.
- **`ISequencerCommitteeProvider`** — Registry/source abstraction for discovering
  the desired set. Production consensus does not call an external provider during
  a dBFT round; use `SequencerCommitteeTransactionBuilder` to atomically commit the
  selected set into native consensus state.
- **`IRoundProver`** (Phase 5 only) — Default: `PassThroughRoundProver`.
  Use `MultisigRoundProver` / `MerklePathRoundProver` for non-recursive rounds;
  the bundled recursive terminal path is `bridge/neo-zkvm-gateway-{guest,host}`.
  Halo2/Risc0 remain optional alternatives.

All of these accept ctor injection. The plugin host is the single composition
root; see `Neo.Plugins.L2Metrics.L2MetricsPlugin` for the canonical pattern of
"plugin-A exposes a sink, plugin-B reads it via `WithMetrics(plugin.Metrics)`".

### Concrete customization recipe

```csharp
// 1. Build your custom transaction executor. Either fork the working
//    sample (samples/executors/Sample.CounterChainExecutor — has 3
//    real opcodes already) or scaffold a fresh one:
//
//      neo-stack scaffold-executor --name MyChain --chain-id 1099
//
//    For the canonical N4 path, wire RiscVTransactionExecutor / NeoVM2-RISC-V.
//    ApplicationEngine is only the legacy NeoVM compatibility path.
var stateStore = new KeyedStateStore();              // production: rocksdb-backed
var stateAdapter = new MyChainKeyedStateStoreAdapter(stateStore);
var myExecutor = new MyChainExecutor(
    chainId: 1099,
    state: stateAdapter,                              // executor's writes flow into…
    emittingContract: emittingContractHash);

// 2. Wire it into the batch executor that the plugin host instantiates.
var keyedStateOracle = new KeyedStateRootOracle(stateStore);  // …the same store the oracle hashes
var batchExecutor = new ReferenceBatchExecutor(
    txExecutor: myExecutor,                          // ← injected
    postStateRootOracle: keyedStateOracle,
    l1Processor: depositProcessor);

// 3. Inject your DA writer (e.g. real NeoFS SDK adapter you wrote).
plugin.WithWriter(new MyNeoFsAdapter(neoFsClient));

// 4. Wire metrics so all your custom components emit through the same sink.
plugin.WithMetrics(metricsPlugin.Metrics);
```

Every plug-in point has the same shape: an interface in `Neo.L2.Abstractions`,
a default implementation in `Neo.L2.*` (in-memory / mock), and an injection
hook on the plugin (`WithWriter`, `WithMetrics`, ctor parameter).

End-to-end test for the full custom-executor pipeline (this exact wiring
shape):
[`tests/Neo.L2.IntegrationTests/UT_E2E_CustomExecutor_FullStack.cs`](../tests/Neo.L2.IntegrationTests/UT_E2E_CustomExecutor_FullStack.cs).

### Worked example: writing a custom `IDAWriter`

To support a new DA tier (e.g. Celestia, Avail, or your own off-chain blob
service), implement `IDAWriter` and pass it to `L2DAPlugin.WithWriter()`.
Anatomy of the smallest viable implementation:

```csharp
using Neo.L2;

public sealed class CelestiaLikeDAWriter : IDAWriter
{
    private readonly ICelestiaClient _client;

    public CelestiaLikeDAWriter(ICelestiaClient client) => _client = client;

    // Pick the DAMode discriminant that matches your tier (External=2 for
    // generic third-party DA layers per Neo.L2.DAMode).
    public DAMode Mode => DAMode.External;

    public async ValueTask<DAReceipt> PublishAsync(
        DAPublishRequest request,
        CancellationToken cancellationToken = default)
    {
        // 1. Submit the payload to the DA layer; capture the layer's pointer
        //    (Celestia: namespace + height + index; NeoFS: container+object id).
        var pointer = await _client.SubmitBlobAsync(
            request.Payload, cancellationToken);

        // 2. Compute the cross-tier commitment. Always Hash256(payload) so
        //    DAAvailabilityCheck can compare across tiers without knowing
        //    the underlying layer's native commitment scheme.
        var commitment = Crypto.Hash256(request.Payload.Span);

        // 3. Return the receipt — Pointer must round-trip through your
        //    own layer's "fetch by pointer" RPC.
        return new DAReceipt
        {
            Commitment = new UInt256(commitment),
            Layer = Mode,
            Pointer = pointer.AsMemory(),
        };
    }

    public async ValueTask<bool> IsAvailableAsync(
        DAReceipt receipt,
        CancellationToken cancellationToken = default)
    {
        // Your layer's "is this still retrievable" check. Many layers expose
        // a HEAD-style endpoint that returns 200 if the blob's still pinned.
        return await _client.HeadAsync(receipt.Pointer, cancellationToken);
    }
}
```

Then wire it at the plugin host:

```csharp
var dapw = new L2DAPlugin();
dapw.WithWriter(new CelestiaLikeDAWriter(myCelestiaClient));
dapw.WithMetrics(metricsPlugin.Metrics);  // emits l2.da.published / l2.da.errors
```

The framework's `MetricsEmittingDAWriter` (composed automatically when
`WithMetrics` is called) wraps whatever writer you passed in, so your
custom layer gets the same telemetry as the built-in writers without any
extra plumbing.

Reference implementations that follow this exact shape:
- `Neo.Plugins.L2DA.InMemoryDAWriter` — the simplest possible (dev/test only)
- `Neo.Plugins.L2DA.NeoFsLikeDAWriter` — content-addressed local simulator (dev only)
- `Neo.Plugins.L2DA.NeoFsRestDAWriter` / `NeoFsRestDAReader` — production NeoFS REST path
  via `WithProductionBackend` (credentials + independent retrieval required)
- `Neo.Plugins.L2DA.JsonRpcL1DAWriter` — submits to an L1 NEP-17-style contract
- `Neo.Plugins.L2DA.PersistentDAWriter` — RocksDB-backed local store
- `Neo.Plugins.L2DA.CommitteeAttestedDAWriter` — DAC committee multisig

### Worked example: writing a custom `ISequencerCommitteeProvider`

If your chain uses a non-dBFT sequencer model (centralized, PoS-rotated,
oracle-selected, etc.), implement `ISequencerCommitteeProvider` to feed
your selection logic into the L2 node:

```csharp
using Neo.Cryptography.ECC;
using Neo.L2.Sequencer;

public sealed class StakeWeightedSequencerProvider : ISequencerCommitteeProvider
{
    private readonly IStakeOracle _stakes;
    private readonly int _maxSize;

    public uint ChainId { get; }

    public StakeWeightedSequencerProvider(uint chainId, IStakeOracle stakes, int maxSize)
    {
        ChainId = chainId;
        _stakes = stakes;
        _maxSize = maxSize;
    }

    public async ValueTask<IReadOnlyList<CommitteeMember>> GetActiveCommitteeAsync(
        CancellationToken cancellationToken = default)
    {
        // Pull the current top-N stakers from your stake oracle. The framework
        // doesn't care HOW you select — it just expects a list of CommitteeMember
        // records, each with PublicKey + L1Address + Status (1=Active) + ExitsAt.
        var top = await _stakes.GetTopByStakeAsync(_maxSize, cancellationToken);
        return top.Select(s => new CommitteeMember
        {
            PublicKey = s.PublicKey,
            L1Address = s.L1Address,
            Status = 1,                 // Active
            ExitsAtUnixSeconds = 0,     // Active members have no exit window
        }).ToList();
    }

    public ValueTask<int> GetMaxCommitteeSizeAsync(CancellationToken cancellationToken = default)
        => new ValueTask<int>(_maxSize);

    public ValueTask<bool> IsRegisteredAsync(ECPoint sequencerKey,
        CancellationToken cancellationToken = default)
        => _stakes.HasStakeAsync(sequencerKey, cancellationToken);
}
```

Use the provider to compute the intended active set, then pass those keys through
`SequencerCommitteeTransactionBuilder.BuildSetValidatorsScript` and submit the
result under L2 governance. The dBFT plugin reads only the finalized native state,
which keeps every validator deterministic even if an L1 RPC endpoint is unavailable
or two operators observe registry events at different times. NeoHub's
`SequencerRegistry` remains the admission source; the confirmed L2 transaction is
the consensus activation boundary.

### Worked example: writing a custom `IL2Prover` + `IL2ProofVerifier`

Phase 4 (ZK validity proofs) lets operators bring their own proof system —
SP1 ships as the reference, but a chain that wants Halo2, Plonky3, or Risc0
just implements the prover/verifier pair and registers the verifier with
`NeoHub.VerifierRegistry` on L1.

Both interfaces live in `Neo.L2.Abstractions`. The pair must agree on
the same wire format — what the prover emits in `ProofResult.Proof` is
what the verifier later decodes:

```csharp
using Neo.L2;

// Prover side: runs on the sequencer, produces proofs.
public sealed class Halo2Prover : IL2Prover
{
    private readonly IHalo2BackendClient _backend;

    public Halo2Prover(IHalo2BackendClient backend) => _backend = backend;

    public ProofType Kind => ProofType.Zk;  // shares ProofType.Zk with SP1; on-chain
                                            // dispatch by VerificationKeyId distinguishes them.

    public async ValueTask<ProofResult> ProveAsync(
        ProofRequest request, CancellationToken cancellationToken = default)
    {
        // 1. Serialize public inputs in the canonical format VerifierRegistry expects.
        var publicInputBytes = Neo.L2.Batch.BatchSerializer.EncodePublicInputs(
            request.PublicInputs);

        // 2. Hand off to your proof-system backend with the witness (request.Witness).
        var proofBytes = await _backend.ProveAsync(
            publicInputBytes, request.Witness, cancellationToken);

        // 3. Wrap in the canonical RiscVProofPayload envelope. ProofSystem byte
        //    distinguishes Sp1 / Halo2 / etc. so the verifier knows which decoder to use.
        var payload = new Neo.L2.Proving.RiscVZk.RiscVProofPayload
        {
            ProofSystem = Neo.L2.Proving.RiscVZk.ProofSystem.Halo2,  // or your registered tag
            ProofBytes = proofBytes,
            VerificationKeyId = _backend.VerificationKeyId,
        };

        return new ProofResult
        {
            Proof = payload.Encode(),
            Kind = ProofType.Zk,
            PublicInputHash = Neo.L2.State.StateRootCalculator.HashPublicInputs(
                request.PublicInputs),
        };
    }
}

// Verifier side: runs on L1 (off-chain pre-flight) and is mirrored on-chain in the
// VerifierRegistry-registered NeoVM contract that does the actual cryptographic check.
public sealed class Halo2Verifier : IL2ProofVerifier
{
    private readonly UInt256 _expectedVkId;
    private readonly IHalo2BackendClient _backend;

    public Halo2Verifier(UInt256 expectedVkId, IHalo2BackendClient backend)
    {
        _expectedVkId = expectedVkId;
        _backend = backend;
    }

    public ProofType Kind => ProofType.Zk;

    public async ValueTask<ProofVerificationResult> VerifyAsync(
        PublicInputs publicInputs, ReadOnlyMemory<byte> proof,
        CancellationToken cancellationToken = default)
    {
        // 1. Decode the canonical envelope. Bad bytes → fail with a clear reason.
        Neo.L2.Proving.RiscVZk.RiscVProofPayload payload;
        try
        {
            payload = Neo.L2.Proving.RiscVZk.RiscVProofPayload.Decode(proof.Span);
        }
        catch (Exception ex)
        {
            return ProofVerificationResult.Fail($"decode: {ex.Message}");
        }

        // 2. VK pin: caller's expected vk must match what the prover declared.
        if (!payload.VerificationKeyId.Equals(_expectedVkId))
            return ProofVerificationResult.Fail("vk mismatch");

        // 3. Hand off to your verifier backend.
        var ok = await _backend.VerifyAsync(
            publicInputs, payload.ProofBytes, cancellationToken);
        return ok ? ProofVerificationResult.Ok : ProofVerificationResult.Fail("halo2 reject");
    }
}
```

The reference for Stage-2 ZK validity is `bridge/neo-zkvm-host/` — the
production prover daemon (`prove-batch daemon --watch <dir>`). For
in-process testing, `Neo.L2.Proving.RiscVZk.MockRiscVProver` provides a
deterministic placeholder. Wire the verifier into the chain's boot
sequence; register the matching on-chain verifier contract via
`NeoHub.VerifierRegistry.RegisterVerifier(proofType, verifierHash)` so the
canonical settlement path picks it up.

---

## Lifecycle in one diagram

```
User:    ──► Deposit on L1 (SharedBridge.Deposit)
                                 ↓
L1:      locks asset, stores GetDeposit record, emits DepositEnqueued
                                 ↓
L2:      RpcSharedBridgeDepositSource scans DepositEnqueued + getDeposit
         materializes CrossChainMessage(DepositPayload) for L2Bridge
         BatchSealer L1 drain includes the message → DepositProcessor / native mint
                                 ↓
         User submits L2 tx → Sequencer orders → Batcher accumulates
                                 ↓
         Batch sealed → StateRootGenerator computes 7 roots
                                 ↓
         DAWriter publishes batch payload → DAReceipt → daCommitment
                                 ↓
         Prover produces proof (Multisig / Optimistic / ZK)
                                 ↓
L1:      SettlementManager.SubmitBatchV2(commitmentBytes, l1MessageHash, blockContextHash, forcedInclusionCount)
                                 ↓
         Verifier dispatches → finalize → updates canonical state root
                                 ↓
User:    Withdrawal: SharedBridge.FinalizeWithdrawalWithProof(...)
         (or EmergencyManager.EscapeHatchExitWithProof if L2 stalled)
```

Each arrow is a contract or a plugin method already present in the codebase.
For the spec mapping see `AGENTS.md` "Mapping doc.md to code" or
`docs/architecture-walkthrough.md`.

---

## Extending vs forking

This framework is designed for *extension*, not forking. Patterns:

- **New chain type** (e.g. a privacy chain) → add a `--template` entry in
  `CreateChainCommand.cs` with the right defaults; everything else reuses the
  shared NeoHub.
- **New proof system** (e.g. Halo2) → implement `IL2Prover` + `IL2ProofVerifier`,
  register with `VerifierRegistry`, point the L2's chain config at it.
- **New DA tier** (e.g. Celestia, Avail) → implement `IDAWriter`, wire via
  `L2DAPlugin.WithWriter()`, document the `daMode` byte you claim.
- **New sequencer model** (e.g. PoS-rotated) → implement
  `ISequencerCommitteeProvider`, wire via `L2BridgePlugin` ctor.

Each path keeps the chain inside the Neo Elastic Network — same SharedBridge,
same settlement, same message routing — while letting the chain's *internals*
be whatever the operator needs.

---

## Going to L1: deploying NeoHub

Before `register-chain` works, the 6 production NeoHub contracts must be
deployed on the target L1. The `neo-hub-deploy` tool emits a deploy
bundle that names each contract, its dependencies, and the resolved hashes
after a topological sort:

```bash
# 1. Scaffold a starter plan (6 production NeoHub deploy steps in dependency
#    order: Sp1Groth16Verifier, ZkVerifier, MultisigVerifier, GovernanceController,
#    RollupHub, SharedBridge).
dotnet run --project tools/Neo.Hub.Deploy -- scaffold \
    --output ./my-l2/deploy-plan.json

# 2. Review OWNER_REPLACE_ME, GOVERNANCE_COUNCIL_REPLACE_ME and
#    GOVERNANCE_THRESHOLD_REPLACE_ME. Supply real values for deployment.
# 3. Preview the dependency order and print the post-deployment checklist.
dotnet run --project tools/Neo.Hub.Deploy -- plan \
    --plan ./my-l2/deploy-plan.json \
    --output ./my-l2/deploy-bundle.json

# Or run the guarded live testnet deployer. Governance is explicit M-of-N:
# 2..64 distinct compressed secp256r1 keys, threshold >= 2.
dotnet run --project tools/Neo.Hub.Deploy -- deploy-testnet \
    --rpc https://your-reviewed-n3-rpc.example \
    --expected-network <network-magic> \
    --l2-chain-id 1099 \
    --sp1-program-vkey <32-byte-raw-vkey-or-file> \
    --fraud-replay-domain <32-byte-non-zero-domain> \
    --gateway-program-vkey <32-byte-raw-vkey-or-file> \
    --gateway-replay-domain <32-byte-non-zero-domain> \
    --governance-council <pubkey1,pubkey2,pubkey3> \
    --governance-threshold 2 \
    --emergency-council <separate-account-or-script-hash>
```

The live deployer requires an explicit governance council and threshold.
It records both in the deployment report and checks them on chain.
The batch and Gateway program keys have separate configuration locks.
Supply the Gateway guest key and replay domain that the Gateway host will use.
The required `--fraud-replay-domain` argument does not enable an Optimistic
challenge window.

`plan` writes a preview with deterministic placeholder hashes. Resolve the
real contract hashes before signing. The ordered checklist appears on standard
output, separately from the JSON bundle. Invalid wiring leaves the prior output
file intact. Use different files for `--plan` and `--output`.

For the default six contracts, the checklist follows the live deployer's order.
It covers the forced-inclusion fee, both directions of the RollupHub and
SharedBridge binding, governance targets, batch and Gateway verification keys,
and committee quorum. Verify both proof routes and keys before locking the
registry. The live command also sets the separately supplied emergency council.
Use its deployment evidence and the signed genesis root to prepare registration.

```bash
# Offline rehearsal with a historical report. Verify current deployment details separately.
neo-stack create-chain --chain-id 20260716 --output ./my-l2 --template zk-rollup
neo-stack init-l2 --chain-id 20260716 --output ./my-l2 \
    --from-deploy-report docs/audit/testnet-deployment-20260716-live.json
# Installs l1.deployed.json, l1.wireproduction-notes.json and configs for
# L2Settlement, L2Batch, L2Bridge, L2Prover, L2Metrics, L2DA and L2Gateway
# under Plugins/, node/Plugins/ and batcher-node/Plugins/.
neo-stack bootstrap-genesis --chain-id 20260716 --output ./my-l2
# Writes data/state (RocksDB) + genesis-manifest.json with the SP1 initialStateRoot.
neo-stack register-chain --chain-id 20260716 --output ./my-l2 \
    --from-deploy-report docs/audit/testnet-deployment-20260716-live.json
# genesis-manifest.json is auto-detected; prints the canonical 91-byte configBytes hex.

# Or pass the four hashes explicitly:
neo-stack register-chain --chain-id 1099 --output ./my-l2 \
    --operator <deployer script hash or multisig> \
    --verifier <ZkVerifier hash> \
    --bridge <SharedBridge hash> \
    --message <SharedBridge hash> \
    --genesis-state-root <non-zero root from the signed deployment manifest>
```

That emits the canonical 91-byte `configBytes` and immutable genesis root your wallet submits to
`registerChain(chainId, configBytes, genesisStateRoot)`. The root must equal the value observed
after reviewed genesis bootstrap and pinned in the signed deployment manifest; batch 1 is rejected
unless its `preStateRoot` equals this on-chain trust anchor. It cannot be changed by config updates.
RollupHub handles registration under the admission policy set by
`GovernanceController`. Verify registration on chain, then start the sequencer,
batcher and proof service appropriate to the selected proof type. Registration
itself does not launch any process.

---

## Verifying your chain registered

```bash
# Devnet
dotnet run --project tools/Neo.L2.Devnet -- 3 --metrics-port 9090
curl http://127.0.0.1:9090/metrics | grep l2_batch_sealed

# After register-chain on L1, query NeoHub:
neo-cli invoke <ChainRegistryHash> getChainConfig <chainId>
# → returns 91 bytes (encoded L2ChainConfig per §16.2); empty = not registered
neo-cli invoke <ChainRegistryHash> getGenesisStateRoot <chainId>
# → returns the immutable non-zero batch-1 pre-state trust anchor

# Or query the 5-dimension §16.2 security label as a single object:
neo-cli invoke <ChainRegistryHash> getSecurityLevel <chainId>
neo-cli invoke <ChainRegistryHash> getSequencerModel <chainId>
neo-cli invoke <ChainRegistryHash> getExitModel <chainId>
neo-cli invoke <ChainRegistryHash> getDAMode <chainId>
neo-cli invoke <ChainRegistryHash> getGatewayEnabled <chainId>
neo-cli invoke <ChainRegistryHash> getPermissionlessExit <chainId>
```

A registered, batch-producing chain emits `l2.batch.sealed`,
`l2.settlement.submitted`, `l2.proving.generated`, and `l2.bridge.deposits`.
The audit framework (`Neo.L2.Audit.ChainAuditor`) runs 6 invariant checks
post-run; the devnet runs them automatically and prints a final ✅ / ❌.

---

## Prover deployment (Stage 2 ZK validity)

If your chain runs in Stage-2 (RISC-V ZK validity) mode, the prover should
be a **separate process** from the sequencer — same architecture every
mainstream zk-rollup uses (Optimism's op-batcher/op-proposer split,
Arbitrum's BoLD provers, ZKsync's prover subsystem). Provers are
multi-GB, multi-CPU/GPU workloads with their own SLA; coupling them to
the sequencer process is fragile and doesn't scale.

The framework ships **two** SP1 integrations. Pick one:

### Recommended: out-of-process Rust prover daemon

**This is the production path.** Modern sp1-sdk 6.2.1, simpler dep graph,
matches industry-standard L2 layout.

```bash
# Build the production native executor and both prover daemons (from the repository root):
cargo build --release --locked \
    -p neo-zkvm-guest --bin neo-zkvm-executor \
    -p neo-zkvm-host -p neo-zkvm-gateway-host
# → target/release/neo-zkvm-executor + prove-batch + prove-gateway

# Record neo-zkvm-executor's SHA-256 in the signed operator release manifest.
# Linux: sha256sum target/release/neo-zkvm-executor
# macOS: shasum -a 256 target/release/neo-zkvm-executor

# Wire the sequencer to drop sealed batches into a queue dir
# (e.g. /var/lib/neo-l2/batches/) — each file is the canonical
# ProofWitnessArtifactV1 written to <batch-number>.batch.bin.

# Run the daemon (typically under systemd / k8s):
prove-batch daemon \
    --watch /var/lib/neo-l2/batches \
    --archive /var/lib/neo-l2/proven \
    --gateway-sidecars /var/lib/neo-l2/gateway-children \
    --poll-secs 5 \
    --max-queue-bytes 17179869184 \
    --max-queue-tasks 64 \
    --prove-timeout-secs 1800

# Run only when Gateway aggregation is enabled. The .NET Sp1GatewayProofProver
# writes canonical request + readiness manifests into --queue.
prove-gateway daemon \
    --queue /var/lib/neo-l2/gateway-queue \
    --child-proofs /var/lib/neo-l2/gateway-children \
    --poll-ms 1000

# Equivalent supervised launch from the chain directory:
neo-stack start-prover --chain-id 1099 --output ./my-l2 \
    --prover ./my-l2/prover/prove-batch -- --poll-secs 5
```

The batch daemon polls `--watch` for `*.batch.bin`, generates a real ZK proof
for each, writes `<name>.proof.bin` (the on-chain submission artifact)
+ `<name>.proof.vk` (the verifying key, stable per guest ELF), and atomically
publishes a canonical compressed child sidecar when `--gateway-sidecars` is set.
`--watch`, `--archive`, and the sidecar directory must reside on filesystems that
support hard links; the archive path must be on the same filesystem as `--watch`.
Failures leave the input in place and log loudly so monitoring catches poison-pill batches.
Successful proof generation also retains all content-addressed evidence. Pruning starts only after
the .NET settlement pipeline has durably observed L1 settlement and published the matching
`*.proof.ack`; deletion is crash-idempotent across both watch and archive directories.

`--prove-timeout-secs N` bounds each proof in wall-clock time by proving in a one-shot child
process that the daemon kills at the deadline, reclaiming the queue slot and removing any partial
artifact so a later attempt cannot adopt it. The default `0` keeps in-process proving with no
deadline, so existing deployments are unchanged until they opt in — but at `0` a single wedged
proof blocks the queue indefinitely. Size the deadline to the worst-case batch. The daemon states
the effective setting on its startup line (`proof watchdog: ...`), so a stalled queue is
diagnosable as bounded or unbounded from the log alone. `neo-stack start-prover` forwards the flag
after the `--` separator (`neo-stack start-prover ... -- --prove-timeout-secs 1800`); that
supervisor accepts only `--poll-secs <1..3600>` and `--prove-timeout-secs <0..86400>` after the
separator and rejects every other forwarded token, so the daemon's queue and archive paths cannot
be overridden through it.

The Gateway daemon accepts only the tuple-derived sidecar filename, reconstructs the full
384-byte V2 public inputs from the commitment plus the sidecar's two missing hashes, forced count,
and forced queue binding, recursively
verifies every compressed batch proof against the compiled batch VK, and emits a host-verified
356-byte Gateway Groth16 proof with the result manifest published last. On restart, a complete
result is skipped only after exact manifest/artifact checks and terminal Groth16 re-verification;
without a result marker, only regular non-symlink orphan outputs are removed before re-proving.
The batch daemon applies the same fail-closed policy to its proof/VK/public-values triplet.

The proof-bound RPC publisher queries `MessageRouter.GetGlobalRoot*` for reconciliation but signs
and submits `SettlementManager.PublishGatewayGlobalRoot(epoch,references,globalRoot,
constituentRoot,count,backend,proofSystem,vkId,replayDomain,proof)`. `references` is the exact
strictly ordered packed list of `chainId:uint32 LE || batchNumber:uint64 LE` entries (1..4096).
SettlementManager revalidates current finality/Gateway admission, reconstructs both roots from
stored finalized records, advances non-revertible per-chain watermarks, and atomically invokes
Router. Verify post-deploy readback of both MessageRouter's SettlementManager constructor binding
and `SettlementManager.GetMessageRouter`; a direct Router call is expected to fail witness checks.
`MessageRouter.publishGlobalRoot` additionally refuses its first publication until
`LockGlobalRootGovernance` has run, so `deploy-testnet` registers and locks the profile with the
same proof system (SP1 = `1`), aggregation backend (`0xC2` recursive), verification-key id and
replay domain the Gateway host publishes. After the lock, changing that profile requires
`SetGlobalRootVerifierViaProposal` with council approval.

What it actually proves: the sequencer first invokes the SHA-256-pinned
`neo-zkvm-executor` with canonical `NEO4EXEC` and complete pre-state `NEO4STW1`.
That binary and the SP1 guest call the same `neo-execution-core` and vendored
`neo-vm-rs` stateful N4 V1 runtime. The native result is canonical `NEO4EXR1`; C#
validates its exact request hashes, semantic id, roots, gas, effects, complete post-state,
and public-input hash before atomic state commit. The resulting `NEO4PWIT` is then
re-executed inside SP1. The proof therefore binds HALT/FAULT behavior, gas, receipts,
storage/event effects, post-state, withdrawal/message roots, and settlement public inputs.
Tampering with any bound byte breaks native validation or proof verification.

The host packs the SP1 proof and verification key ID into the canonical batch
commitment. `RollupHub.SubmitAndFinalizeBatchV2` verifies it through `ZkVerifier`
and the registered SP1 verifier before finalizing.

### Verifying a proof off-chain before submission

The framework ships a public `verify()` so an operator can sanity-check
a proof before paying L1 gas:

```rust
use neo_zkvm_host;

let proof = std::fs::read("00000042.proof.bin")?;
let vk    = std::fs::read("00000042.proof.vk")?;
let expected_pi_hash: [u8; 32] = /* from BatchExecutionRequest */;

neo_zkvm_host::verify(&proof, &vk, &expected_pi_hash)?;
```

Verification is ~42 s on a beefy CPU for the current circuit size.
Fold this into your prover daemon's pre-submission check if you want
belt-and-braces (the daemon doesn't run it by default — the prover
already produced the proof, so verification only catches bugs in the
prover itself).

---

## Reference

- Spec: [`doc.md`](../doc.md) (Chinese, authoritative)
- Architecture: [`ARCHITECTURE.md`](../ARCHITECTURE.md) (English distillation)
- Per-component: [`IMPLEMENTATION_STATUS.md`](../IMPLEMENTATION_STATUS.md)
- Walkthroughs: [`docs/architecture-walkthrough.md`](architecture-walkthrough.md)
- Telemetry: [`docs/telemetry.md`](telemetry.md)
- Persistence: [`docs/persistence.md`](persistence.md)
- Security model: [`docs/security-model.md`](security-model.md)
- Spec-gap plan: [`docs/spec-gap-plan.md`](spec-gap-plan.md)
