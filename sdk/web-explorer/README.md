# Neo N4 Web Explorer

Serve [index.html](./index.html) on a static host. The page contains the
TypeScript SDK and all application code. No installation or build is required
to use it. To preview from the repository root, run the following command and
open [the local explorer](http://127.0.0.1:8080/).

```bash
python -m http.server 8080 --bind 127.0.0.1 --directory sdk/web-explorer
```

## Connect to a node

Enter the URL of an L2 node running `Neo.Plugins.L2Rpc` and the registered L2
chain ID. Requests go directly from the browser to that URL. For cross-origin
requests, the endpoint must allow the page's origin and JSON POST requests.
Use an HTTPS endpoint from an HTTPS page. Use HTTPS or localhost for Web Crypto
and clipboard access. If copying is unavailable, select the command manually.

Batch details and withdrawal checks require a node supporting
`getl2batchstatus(chainId, batchNumber, true)`. The explorer checks the full
batch hash against the status response. If the batch disappeared or changed,
reload it and verify the new commitment and withdrawal root before proceeding.
If the node omits `commitmentHash`, connect to an updated node.

The explorer accepts decimal integers without leading zeros and preserves all
64 bits of batch numbers and nonces. Editing connection settings clears old
results and cancels outstanding requests. Each RPC has a 30-second timeout.

## Explore

Look up a batch by number or select **Latest batch**. The latest sealed batch
may still be pending. If the node lacks `getlatestbatchnumber`, enter a number
manually. Expand **Batch fields and proof** to inspect the typed fields and
encoded commitment. The SDK checks that they agree before displaying results.
**Latest finalized root** and **Security label** query the configured L2.

## Bridge

- **Track a deposit** with its source chain ID (0 for L1) and nonce from the
  deposit event. The page checks the destination with `getsecuritylevel` before
  querying the deposit. An absent record does not prove that L1 execution failed.
- **Verify a withdrawal** with the batch number and withdrawal leaf hash. A
  transaction hash cannot identify this leaf. The page checks the proof header,
  index, path and double-SHA256 Merkle root locally. To compare against L1,
  enter the withdrawal root obtained independently from the finalized commitment
  for this chain and batch. Without that input, the root comes from L2 alone.
  Inclusion, finality and prior payout are separate checks. Only the L2 node
  reports finality here. Use the [wallet guide](../../docs/wallet-integration.md)
  for simulation and claiming.
- **Prepare a deposit command** with the SharedBridge, asset and recipient
  hashes and the amount in L1 smallest units. Copy the command to a terminal
  with `neo-bridge` installed. The CLI builds the unsigned script. Review the
  asset mapping and signer scope before using the script in a wallet.

## Testnet faucet

Enter the L1 SharedBridge hash, L1 GAS hash and L2 recipient. The two generated
`neo-l2-faucet` commands assume an operator working directory containing the
existing `./faucet-journal` store. Use the correct journal location in both
commands. Check status first. Running `drip` checks the policy, records an
approved request and prints a deposit script for 1 GAS. It does not broadcast.

The optional one-hour reminder uses browser storage per chain, asset and
recipient. It cannot read the operator journal or establish eligibility.
Building or copying a command has no effect on the journal.

## Audit

Select the first batch and 2 to 1,000 consecutive batches per run. The explorer
checks each pre-state root against the previous post-state root. Missing batches,
inconsistent fields and broken links stop the audit. A successful audit establishes
continuity in the requested range only. It does not verify execution or finality.

## Maintaining the single-file build

Edit the HTML and CSS outside the generated module in `index.html`. The source
of the module is [main.ts](./main.ts), [explorer.ts](./explorer.ts) and the
[TypeScript SDK](../typescript/src/index.ts). From the repository root, use the
same Node.js and npm toolchain as the SDK CI job.

```bash
cd sdk/typescript
npm ci
npm run explorer:sync
npm run explorer:check
npm test
```

Commit the updated HTML with the sources. CI type-checks the explorer, verifies
that the generated module is self-contained and current, and runs the SDK and
explorer tests. The checked-in HTML is the only file needed for deployment.
