# Neo N4 functionality, architecture, performance and usability review

The [full Chinese report](../zh/audit/functional-ux-efficiency-audit-2026-12-12.md) records the work completed on 2026-12-12. This review preserved the pinned SP1 execution core, batch and gateway guests, VM dependency and Ethereum router. The canonical batch, message, proof and chain configuration formats and `NEO4*` identifiers stayed compatible.

## Protocol and settlement

- RollupHub checks local finalized batches for emergency withdrawals when the gateway is disabled. It requires positive, increasing global epochs and exposes `GetLatestGlobalEpoch()`. SharedBridge checks the target chain before deposits and messages. All 409 VM contract tests passed in the recorded run.
- The deployment tool registers the multisig verifier before locking the registry. A reserved forced-transaction queue head no longer stalls unrelated batches. A gap elsewhere in the queue still stops processing.
- The C# native adapter matches the V1 guest's bridged-token ownership rule. The RPC store accepts delayed permissionless exits. Committee selection uses GovernanceController by default. Hosts persist finalized message proofs and publish finalized batches through `IFinalizedBatchSink`.

## Runtime performance

Settlement rollback streams history and refreshes state iteratively. RocksDB writes changed keys only. Witness capture reads the current root, and hashing and serialization paths avoid redundant buffers. Gateway lookup uses a dictionary keyed by chain and batch. RPC readers share a read lock, and scanners fetch up to four application logs concurrently while preserving order.

The batch host reuses its CPU prover. The gateway caches up to 65,536 completed entries. The Ethereum watcher reuses encoded router and topic values and the effective head.

## Command-line tools

The CLIs gained consistent handling of `--flag=value`, unknown options and command help. Generated executors use relative project references and three-argument execution tests. The explorer handles one-based chains, the faucet indexes by chain and asset, and the devnet honors configuration and data directories. Deployment scripts now check configuration and genesis roots.

## RPC and SDKs

`getlatestbatchnumber` reports the highest known batch. The explorer falls back to binary search on `-32601`. Batch responses include `proofTypeName`. The C#, TypeScript, Python and Rust clients support latest-batch queries and finality polling. The .NET client compares batch views by value.

## Configuration and documentation

The settlement, DA, metrics and batch plugin schemas now cover network identifiers, local DA, dynamic ports, IPv6 binding and the full configuration fields. `UT_PluginConfigSchemaConformance` checks the schemas. The review also restored the [Chinese external bridge chapter](../zh/specification/14-external-bridge.md) and updated the four-pillar deployment and persistence instructions.
