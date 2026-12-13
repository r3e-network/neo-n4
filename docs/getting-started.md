# Getting Started

> 5-minute walkthrough from clone to running devnet.

## Prerequisites

- .NET 10 SDK (`dotnet --version` ≥ `10.0.0`).
- The [`r3e-network/neo`](https://github.com/r3e-network/neo) Neo core fork, vendored
  as a git submodule at `external/neo` on branch `r3e/neo-n4-core` (the
  `NeoCorePath` property in `Directory.Build.props` defaults to the submodule path).
  L1 core work uses the same fork's `r3e/neo-n3-core` branch, based on upstream
  `master-n3`; do not replace the default L2 submodule pointer for normal `neo-n4`
  builds.
  Run `git clone --recurse-submodules` or `git submodule update --init --recursive`
  after a regular clone.

## Step 1 — Clone and check the toolchain

```bash
git clone --recurse-submodules https://github.com/r3e-network/neo-n4
cd neo-n4
dotnet --version            # expect 10.0.x
ls external/neo/src/Neo     # confirm the r3e-network/neo submodule
```

If you forgot `--recurse-submodules` at clone time:

```bash
git submodule update --init --recursive
```

## Step 2 — Run the test suite

```bash
dotnet test Neo.L2.sln /p:NuGetAudit=false
```

Expected: the complete current solution test inventory passes. The runner reports
the exact test count; do not use a documentation snapshot as a release gate.

If your machine doesn't have network access, `/p:NuGetAudit=false` is what suppresses the
audit hop to nuget.org.

## Step 3 — Run the devnet demo

```bash
dotnet run --project tools/Neo.L2.Devnet -- 5
```

You should see:

```
Neo Elastic Network — devnet runner (chainId=1001, batches=5)
[persist] in-memory stores (devnet default — data lost on restart)

[wire] asset registry: 5 platform mappings (NEO 0→8, GAS/USDT/USDC/BTC fixed decimals; sample GAS L1=0x11111111…1111 → L2=0xf684fdbd…ee28)
[wire] route = Optimistic (sequencer-signed attestation over the canonical public inputs)
[wire] keyed state store + oracle (0 initial entries)
[wire] sequencer committee: 3 active members
[wire] DA writer = NeoFsLikeDAWriter (mode=NeoFS)
[wire] tx executor = ReferenceTransactionExecutor (no-op smoke-test default — pass --executor riscv for NeoVM2/RISC-V, --executor counter for the sample custom-executor demo, or --executor neovm for legacy NeoVM compatibility)
[wire] in-memory metrics (l2. canonical naming)

────── batch #1 ──────
  [deposit] minted 1000000 → Alice (nonce=1) via SharedBridgeDepositRecord
  [withdraw] staged 10000 from Alice → Bob (nonce=1)
  [DA]   layer=NeoFS commitment=0xc7a1cb54…7819b6
  [seal] preRoot=0x00000000…000000 postRoot=0xb27e9548…51d165 verify=True
[…]
✅ devnet run complete.
```

What just happened:

- **3 sequencers** registered into a committee (in-memory backing for `NeoHub.SequencerRegistry`).
- **5 batches** ran — each containing a deposit + withdrawal — through `ReferenceBatchExecutor`.
- **5 platform asset mappings** were registered: NEO maps 0→8, GAS maps 8→8,
  USDT/USDC map 6→6, and BTC maps 8→8. The L2 asset ids for this catalog are
  built into the r3e N4 core fork so L1↔L2 and L2↔L2 routes use the same symbols
  and decimal policy.
- The **`KeyedStateStore`** held real (asset, holder) → balance entries; each batch's
  `preStateRoot` equals the previous `postStateRoot` (state-root continuity guaranteed).
- Each batch published its payload to the **DA writer**; the resulting commitment was
  bound into the proof's public inputs.
- The **Optimistic** route signs the canonical public inputs with the sequencer key.
  `OptimisticVerifier` checks the signature. The sidechain template uses 3-of-4 multisig.
  The ZK template uses a mock prover for the preview.
- **Alice's net balance** was checked against the expected sum at the end.

### Persistent devnet (state survives restart)

Add `--data-dir <path>` to swap every store to RocksDB:

```bash
dotnet run --project tools/Neo.L2.Devnet -- 5 --data-dir /tmp/neo-l2-devnet1
# Check all saved batches and the current state in read-only mode
dotnet run --project tools/Neo.L2.Devnet -- 0 --data-dir /tmp/neo-l2-devnet1
# [persist] verified batch 5, last block 5, root ...

# Append batches 6 and 7
dotnet run --project tools/Neo.L2.Devnet -- 2 --data-dir /tmp/neo-l2-devnet1
#   alice balance:    27720000 (expected 27720000)
```

Use a fresh directory for the first run. In PowerShell use `"$env:TEMP\neo-l2-devnet1"`
for all three commands. Keep the same `--config` and `--executor` across runs.
Stop the writer before verification. A zero count requires `--data-dir` and
checks the saved workload against each batch's roots. The runner replays the
Reference and Counter demos in memory and checks the fixed NeoVM and RISC-V
`RET` transaction without launching the VM. The post-run RPC snapshot prints
the latest verified withdrawal leaf. See [recovery instructions](./persistence.md)
for older directories, missing proofs and interrupted writes.

### Check a chain configuration

Run `neo-stack validate <path>/chain.config.json` after editing the file. Use the
same nonzero `chainId` for `init-l2`, `register-chain`, `start-*` and a directory-specific
`deploy-bridge-adapter` plan. Each JSON key must occur only once in its object.
For a devnet preview, omit an optional label to use its default. An explicit label
must match a single enum name, including case. The CLI reports invalid fields before
opening the devnet stores. On Windows, `init-l2` accepts UTF-8 node configuration
files with or without a BOM and preserves the original bytes.

Read `[configured preview] getsecuritylabel` as a preview of the chain configuration.
The adjacent `devnet DA` line reports the writer's mode, receipt kind and storage.
With `--data-dir`, the runner uses Local DA in RocksDB. Without it, the runner
keeps data in memory and simulates NeoFS unless the configuration requests Local DA.
The devnet does not publish to an external DA network.

## Step 4 — Generate a NeoHub deploy bundle

```bash
dotnet run --project tools/Neo.Hub.Deploy -- scaffold \
    --output deploy-plan.json
dotnet run --project tools/Neo.Hub.Deploy -- plan \
    --plan deploy-plan.json --output bundle.json
```

`bundle.json` is a topologically-sorted, dependency-resolved sequence of deploy
invocations for the Lean NeoHub pillars (`Sp1Groth16Verifier`, `ZkVerifier`,
`GovernanceController`, `RollupHub`, `SharedBridge`, plus optional `MultisigVerifier`)
with `$step:<name>` placeholders substituted by deterministic stub hashes.
Production deployments feed the bundle to a wallet-equipped runner that signs + sends each invocation.

The `plan` command also prints required post-deploy actions when the bundle does not
fully wire the system on its own — e.g.:

```
Required post-deploy actions:
  - RollupHub.SetGovernanceController(GovernanceController)
      # enable §16.1 admission & governance policy
  - SharedBridge.SetSettlementManager(RollupHub)
      # bind L1 escrow settlement hub
  - RollupHub.SetSharedBridge(SharedBridge)
      # enable atomic L1<->L2 bridge commitments
  - ZkVerifier.RegisterVerificationKey(...)
      # register pinned SP1 program vkey & verifier bindings
```

## Step 5 — Build a smart contract

```bash
dotnet build contracts/NeoHub.RollupHub/NeoHub.RollupHub.csproj /p:NuGetAudit=false
nccs contracts/NeoHub.RollupHub/NeoHub.RollupHub.csproj \
    --output contracts/NeoHub.RollupHub/bin/sc
```

`dotnet build` type-checks the C# contract surface. `nccs` emits the deployable
`.nef` and `.manifest.json` artifacts consumed by deploy tooling and CI. Keep
the two steps explicit so a local rehearsal matches the production pipeline.

## Where to go next

- **`ARCHITECTURE.md`** — English distillation of the master spec (`doc.md`).
- **`docs/architecture-walkthrough.md`** — narrative tour mapping `doc.md` sections to code.
- **`IMPLEMENTATION_STATUS.md`** — per-phase coverage matrix and out-of-scope list.
- **`AGENTS.md`** — guide for AI-assisted contributors.
- **`CONTRIBUTING.md`** — code style, naming, PR checklist.
- **Source XML docs** — every public type points at a `doc.md` section; IDE tooltips
  become navigation aids.

## Troubleshooting

**Build fails with `NU1900` / nuget audit errors.**
Add `/p:NuGetAudit=false` to your build command. The repo's `Directory.Build.props` already
sets `NuGetAudit=false`, but some restore code paths re-evaluate the property.

**`dotnet test` reports `Could not find external/neo/src/Neo/Neo.csproj`.**
The r3e-network/neo submodule isn't initialized. Run
`git submodule update --init --recursive` from the repo root, or re-clone with
`git clone --recurse-submodules`. To point at a different checkout, override on the
command line: `dotnet build /p:NeoCorePath=/path/to/neo/src`.

**Contracts don't emit `.nef` files.**
Run `nccs <contract.csproj> --output <contract>/bin/sc` explicitly after the
contract type-check. If `nccs` is unavailable, install it from
`r3e-network/neo-devpack-dotnet` or with `dotnet tool install -g Neo.Compiler.CSharp`.

**Want real ZK proofs (Stage-2 validity)?**
Build the Rust prover daemon: `CPATH=~/.local/include cargo build --release -p neo-zkvm-host`
(needs the SP1 toolchain — install via `sp1up`). Run it as
`target/release/prove-batch daemon --watch <queue-dir>`; the .NET sequencer drops sealed
batches into the queue dir and the daemon emits matching `*.proof.bin` + `*.proof.vk` for
L1 submission. See `docs/launching-an-l2.md` § "Prover deployment".
