# SDKs

Typed app-developer SDKs for the Neo Elastic Network L2 RPC surface
(`doc.md` §14.1). Four language bindings + one zero-build web app.
All wire-compatible with any node running `Neo.Plugins.L2Rpc`.

| Path | Language | Test framework |
|------|----------|----------------|
| [`../src/Neo.L2.Sdk/`](../src/Neo.L2.Sdk/) | C# / .NET | MSTest |
| [`typescript/`](./typescript/) | TypeScript | Vitest |
| [`rust/`](./rust/) | Rust | libtest + mockito |
| [`python/`](./python/) | Python | `unittest` |
| [`web-explorer/`](./web-explorer/) | static HTML with bundled TypeScript SDK | Vitest and bundle check |

All four typed SDKs follow the same shape:

- Constructor takes `(endpoint, chainId)`. ChainId is cross-checked against
  every response field that includes one — surfaces config errors early
  rather than silently consuming cross-chain data.
- 10 RPC methods matching `doc.md §14.1`: `getl2batch`, `getl2batchstatus`,
  `getl2stateroot`, `getl2withdrawalproof`, `getl2messageproof`,
  `getl1depositstatus`, `getcanonicalasset`, `getbridgedasset`,
  `getsecuritylevel`, `getsecuritylabel`.
- 4-class error taxonomy:
  - `Transport` — HTTP timeout, connection refused, non-2xx (retry-safe)
  - `Protocol` — bad envelope, parse error, mismatched id (don't retry)
  - `Server` — JSON-RPC `error` field with int code (caller decides)
  - `MismatchedChainId` — a chainId other than the client's: returned by the
    server, or carried by a batch passed to a commitment method (config error)

## Latest batch and finality

Nodes with the `getlatestbatchnumber` extension return the highest sealed batch
as a decimal string in `latestBatchNumber`, or explicit JSON `null` before the
first batch. A missing field is a protocol error. A legacy node can return
JSON-RPC error `-32601`. The highest sealed batch may still be pending.
The unqualified `getl2stateroot` query returns the latest **finalized** root.

For `getl2batchstatus`, the numeric `status` values 0 through 4 correspond
to `Unknown`, `Pending`, `Challengeable`, `Finalized` and `Reverted` in that
order. When `statusName` is absent, each SDK fills in the canonical name.
A supplied name must match exactly. Unknown codes, null names and conflicting
names are protocol errors, including while polling for finality.

After governance rollback, the built-in RPC store reports `Reverted` for
a previously published batch until a replacement appears at that height.
Batch and height-specific root lookups return `null` in the meantime.
A finality wait that sees `Reverted` stops. A replacement can arrive
between polls, so compare the returned commitment with the expected batch
before acting on a finalized height. Older deletions without a marker still
appear as `Unknown`.

| SDK | Highest sealed batch | Wait for a height |
| --- | --- | --- |
| C# | `GetLatestBatchNumberAsync` | `WaitForBatchFinalityAsync` |
| TypeScript | `getLatestBatchNumber` | `waitForBatchFinality` |
| Python | `get_latest_batch_number` | `wait_for_batch_finality` |
| Rust | `get_latest_batch_number` | `wait_for_batch_finality` |

Polling stops on finalization, revert, timeout or RPC error. The deadline
covers requests and delays. Python's synchronous transports can return
after the deadline, in which case a late success is discarded. An error the
node already answered with, such as a commitment mismatch, keeps its own
cause instead of becoming a timeout.

Each SDK checks the chain ID, height, block range, nine hashes, proof type,
length and bytes against the canonical `encoded` commitment from `getl2batch`.
A mismatch raises a protocol error. A matching response establishes internal
consistency only. It does not establish execution validity or finality.

### Check a specific batch

A height can be reused between polls. Keep the original typed batch from
`getl2batch` and pass it to one of the following methods (by reference in Rust).
For example, in TypeScript use `await client.waitForCommitmentFinality(batch)`
after checking that `batch` is present.

| SDK | Read once | Wait for this commitment |
| --- | --- | --- |
| C# | `GetCommitmentStatusAsync` | `WaitForCommitmentFinalityAsync` |
| TypeScript | `getCommitmentStatus` | `waitForCommitmentFinality` |
| Python | `get_commitment_status` | `wait_for_commitment_finality` |
| Rust | `get_commitment_status` | `wait_for_commitment_finality` |

These calls request `getl2batchstatus(chainId, batchNumber, true)`.
Each active status must include a matching `commitmentHash` from the same
snapshot. The hash covers the full canonical batch, including its proof.
A missing hash field or a replacement fails the check. Upgrade older nodes
before using these methods. TypeScript requires Web Crypto (`crypto.subtle`).
An explicit null hash is required for `Unknown` (keep waiting) and `Reverted`
(stop). This checks what the connected node reports at query time. Verify
L1 settlement separately before relying on a payout.

A batch that belongs to another chain raises `MismatchedChainId` in all four
SDKs before any request is sent. The error carries the client's chain ID and
the batch's chain ID.

The [Web Explorer](web-explorer/README.md) bundles this TypeScript client
into a single deployable HTML file. Operators can inspect batch status, check
deposit records, verify withdrawal inclusion and audit state-root continuity.

## Shared conformance

All four typed SDKs consume the same canonical vectors in
[`conformance/vectors/v1.json`](./conformance/vectors/v1.json). The shared
runner covers method shape, lossless integer serialization, hash endianness,
error mapping, cursor/page serialization, a real signed Neo N3 transaction, and
the `getlatestbatchnumber` extension.
It also provides explicit-skip and required-execution modes for real N3/N4
nodes. See [`conformance/README.md`](./conformance/README.md).

## Why four typed languages

dApp developers building on top of an L2 chain use whatever they're
already using. Forcing them onto one language stack costs adoption.
.NET / TS / Rust / Python covers the majority of contemporary dApp and
operator ecosystems; the wire format is fixed (JSON-RPC 2.0) so additional
languages are straightforward operator-supplied wrappers.

## Wallet integration

See [`../docs/wallet-integration.md`](../docs/wallet-integration.md)
for the patterns each SDK + the CLIs follow when actually signing +
broadcasting L1 transactions. None of the SDKs hold private keys; they
either emit canonical paste-into-wallet hex or accept a signing
delegate the operator wires.
