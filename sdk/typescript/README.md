# @neo-n4/sdk

Typed TypeScript client for the Neo Elastic Network L2 RPC surface
(`doc.md` §14.1). Mirrors the .NET reference SDK in `src/Neo.L2.Sdk/` —
same method names, same 4-way exception taxonomy, same chainId cross-check.

## Install

```bash
npm install
npm run build
npm test
```

## Usage

```ts
import { L2RpcClient } from "@neo-n4/sdk";

const client = new L2RpcClient({
  endpoint: "http://node.example:30332",
  chainId: 1099,
});

// Core queries from doc.md §14.1
const root = await client.getLatestStateRoot();
const batch = await client.getBatch(7n);
const label = await client.getSecurityLabel();
const latest = await client.getLatestBatchNumber();
const selected = latest === null ? null : await client.getBatch(latest);
if (selected !== null) {
  const final = await client.waitForCommitmentFinality(selected, {
    timeoutMs: 120_000,
    pollIntervalMs: 500,
    signal: AbortSignal.timeout(60_000),
  });
  console.log(final.statusName);
}
```

This example requires Web Crypto and a node with `commitmentHash` support.
Use `getCommitmentStatus(selected)` for one check. Use `waitForBatchFinality(latest)`
only if any finalized batch at that height is acceptable.

## Error handling

The optional abort signal can stop polling before its deadline. A sealed batch
can still revert. Handle cancellation and timeout separately from a reverted batch.

| Class | Retry? | When |
|-------|:------:|------|
| `L2RpcTransportError` | ✅ | HTTP timeout, connection refused, non-2xx |
| `L2RpcProtocolError` | ❌ | Bad JSON, mismatched response id |
| `L2RpcServerError` | conditional | Server returned `error` field with code |
| `L2RpcMismatchedChainIdError` | ❌ | A chainId other than the client's: returned by the server, or carried by a batch passed to a commitment method (config error) |

## Tests

`npm test` runs vitest against an in-process stub fetch — same pattern
as the .NET SDK's `StubHttpHandler` tests.
