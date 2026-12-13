# Wallet integration

For a deposit or withdrawal, use `neo-bridge` to prepare a SharedBridge
invocation and review it in your wallet. The CLI never signs or broadcasts.
For operator transactions, see [Operator signing](#operator-signing).

## Prepare a deposit

The Bash examples assume the CLI is on your path and the variables refer to
your deployment. From a checkout, run
`dotnet run --project tools/Neo.L2.Bridge.Cli -- withdraw --help` for the
withdrawal options. Substitute any subcommand for `withdraw`.

Use hexadecimal `UInt160` script hashes for contracts, assets and accounts.
`BRIDGE` is the L1 SharedBridge hash. `CHAIN_ID` is the registered L2 ID.
Amounts are integers in the L1 asset's smallest units. To preview the exact L2
mint amount offline, supply the current 50-byte SharedBridge `getMapping`
result as hexadecimal `MAPPING_HEX`. Omitting `--mapping` skips that check.

```bash
neo-bridge deposit --bridge "$BRIDGE" --asset "$L1_ASSET" \
  --target-chain "$CHAIN_ID" --recipient "$L2_RECIPIENT" \
  --amount "$DEPOSIT_AMOUNT" --mapping "$MAPPING_HEX"
```

The transaction sender is the depositor. Check that its witness scope covers
both SharedBridge and the asset contract called by the bridge. Check the
mapping and target account, then follow [Wallet review](#wallet-review).
After the L1 transaction succeeds, use the deposit nonce from its event to
query the destination L2. Source ID `0` denotes L1.

```bash
neo-bridge query-deposit --endpoint "$L2_RPC" --chain-id "$CHAIN_ID" \
  --source-chain 0 --nonce "$DEPOSIT_NONCE"
```

Read `consumedOnL2` and `includedInBatch` separately. An untracked deposit
does not establish that the L1 transaction failed. Check its receipt before
considering another deposit.

## Check a withdrawal

Use the withdrawal leaf and batch number from the L2 record. Obtain
`WITHDRAWAL_ROOT` independently from the finalized L1 commitment for this
chain and batch. Both hashes use hexadecimal `UInt256` format.

```bash
neo-bridge audit-withdrawal --endpoint "$L2_RPC" --chain-id "$CHAIN_ID" \
  --leaf "$LEAF" --batch "$BATCH" --withdrawal-root "$WITHDRAWAL_ROOT"
```

- With only `--leaf` and the connection options, the audit checks the leaf
  and proof structure. It cannot establish inclusion without a root.
- `--batch` verifies inclusion against the L2 batch and reports its status.
  An inclusion check can succeed while a batch is still pending.
- `--withdrawal-root` verifies inclusion against the supplied root. With
  `--batch`, both roots must agree. A root alone cannot establish finality.

Deposit queries and audits without a batch also call `getsecuritylevel` to
check the L2 identity. The deposit and proof responses omit the destination ID.

## Prepare a withdrawal

Use the emitting contract, sender, L2 asset and withdrawal nonce from the
same withdrawal. `L1_AMOUNT` is the payout after precision conversion.
`L1_MAGIC` is the network magic of the N3 RPC endpoint. It serves a different
purpose from `CHAIN_ID`.

```bash
neo-bridge withdraw --bridge "$BRIDGE" --chain-id "$CHAIN_ID" --batch "$BATCH" \
  --emitting-contract "$EMITTER" --l2-sender "$L2_SENDER" --l2-asset "$L2_ASSET" \
  --withdrawal-nonce "$WITHDRAWAL_NONCE" --asset "$L1_ASSET" \
  --recipient "$L1_RECIPIENT" --amount "$L1_AMOUNT" --proof-endpoint "$L2_RPC" \
  --withdrawal-root "$WITHDRAWAL_ROOT" --l1-rpc "$L1_RPC" \
  --l1-expected-network "$L1_MAGIC"
```

The CLI requires the L2 RPC to report `Finalized`, reconstructs the leaf,
and verifies the Merkle path against the batch withdrawal root. It derives
the leaf index from the proof. Optional `--leaf` and `--leaf-index` values
must match. Two additional checks are shown above.

1. `--withdrawal-root` pins the expected root. Without it, the batch status
   and root come from the L2 endpoint. Compare the printed root with the
   finalized L1 commitment before signing.
2. Supply `--l1-rpc` and `--l1-expected-network` together to check `getversion`
   and run the exact unsigned script with `invokescript`. The response must
   echo the script and report `HALT` without an exception. Omit both options
   to skip simulation. A valid proof can still refer to a paid withdrawal.
   State may change between simulation and execution.

## Wallet review

1. On success, copy only the final hex line into a wallet that supports
   invocation scripts. Review the decoded call, network, bridge, chain,
   assets, recipient, amounts and fees. Check the batch and nonce for a withdrawal.
2. If the wallet cannot display the intended call, stop and verify the bytes
   before signing. After submission, retain the transaction hash and check the
   execution result and events before retrying.

| Exit | How to proceed |
| --- | --- |
| 0 | Review the script or read the reported query or audit result. |
| 1 | Check arguments with the subcommand's `--help`. |
| 2 | Check the record, batch status, leaf, path and root. Wait if finalization is pending. |
| 3 | Inspect the RPC or simulation error. Verify endpoint, network and prior payout status. |

## Operator signing

`neo-stack register-chain`, `deploy-bridge-adapter` and `submit-batch` can
broadcast with explicit `--broadcast`. Review the plan first. For a devnet,
`--wif-env` names an environment variable. For an external signer, use
`--signer-command`, `--signer-account`, `--signer-verification-script` and
`--signer-placeholder-invocation-script`. Use the appropriate `--l1-*` and
`--l2-*` options for the two sides of a bridge deployment.
See the [operator signer protocol](./operator-signer-command-protocol.md)
and [launch guide](./launching-an-l2.md) for parameters and network checks.

The two process interfaces have different response formats.

| Caller | What the adapter returns |
| --- | --- |
| `neo-stack --signer-command` | Base64 `invocationScript` containing the complete witness invocation script, matching the placeholder's serialized size. |
| `HsmCliTransactionSigner` in `Neo.L2.Settlement.Rpc` | JSON with `success` and a Base64 `signature` containing 64 bytes of raw P-256 signature data, or `success: false` and `error`. |

The .NET HSM client sends `signData` (Base64), `network` and `timestamp`
(Unix seconds) on stdin and verifies the signature locally. Applications
can also use `LocalKeyTransactionSigner` or implement `INeoTransactionSigner`.
This build excludes `AwsKmsTransactionSigner` and has no built-in Azure
Key Vault signer. A provider-specific adapter can implement the operator protocol.
