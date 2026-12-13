# Shared SDK conformance vectors

`vectors/v1.json` is the language-neutral contract consumed by the .NET,
Rust, TypeScript, and Python SDK conformance suites. A change to RPC wire
semantics must update this file and all four consumers in one review.

The vectors pin:

- all ten public L2 RPC methods, the historical state-root overload, and the
  `getlatestbatchnumber` extension (an empty chain and a batch number above `2^53`);
- `commitmentFinality` checks the same-snapshot status and full batch Hash256
  above JavaScript's safe integer range, including proof-only replacement,
  inactive states and legacy responses missing the hash field;
- JSON string encoding for every `u64`, including `u64::MAX`;
- strict JSON-RPC 2.0 envelopes and the common error taxonomy;
- agreement between structured batch fields and the canonical commitment,
  including a nonuniform withdrawal root to exercise UInt256 byte order;
- batch status codes, optional canonical names and rejection of conflicting responses;
- numeric response-id echo plus chain and request-identity binding;
- Neo `UInt256` little-endian bytes versus reversed RPC display text;
- lossless cursor/page serialization above JavaScript's safe-integer limit;
- a complete Neo N3 P-256 single-signature transaction, including unsigned
  bytes, txid, network-bound sign data, witness scripts, and raw transaction.
- explicit L1/L2 chain-domain values and fail-closed malformed-response cases.

The runner validates all 12 commitment finality scenarios before launching
any language suite. It derives the two expected hashes from the complete
batch and a copy with the last proof bit toggled. It also checks the status
sequence, JSON types, explicit nulls and expected errors. For a valid set,
`scenarioCounts.offlineCommitmentFinalityCases` is 12. This counts the
shared cases once. Each SDK may group them into a different number of tests.

Each language's live suite contains four tests: the N3 base node, the N4 base
node, the typed L2 queries with wrong-chain failure mapping, and commitment
finality. The runner requires all four to be discovered and, for a configured
run, executed.

A missing or invalid vector file produces a failed report with no suite
executions. The report records the SHA-256 of the bytes checked before the
run. A different digest at the end fails the matrix. Restore the intended
file and rerun all four languages together.

Real-node execution additionally consumes one operator-owned fixture matching
[`live-fixture.example.json`](./live-fixture.example.json). The fixture pins the
N3/N4 network magic and genesis hashes plus exact, non-empty results for batch,
proof, bridge, message, state, and security queries. It is deployment evidence,
so the checked-in example is a schema template and must never be reported as a
successful live run.

The transaction uses the public test key for private scalar `1`. It is a
deterministic interoperability fixture, not an account for holding funds.

Run the complete matrix through
[`scripts/ci/run_sdk_conformance.py`](../../scripts/ci/run_sdk_conformance.py).

## Commands

```bash
python3 scripts/ci/run_sdk_conformance.py \
  --mode offline \
  --require-all-languages \
  --output artifacts/sdk-conformance-offline.json
```

Live execution requires an explicit switch, both endpoints, the N4 chain ID,
and an operator-owned deployment fixture. The checked-in example is never
selected automatically:

```bash
export NEO_SDK_LIVE=1
export NEO_N3_RPC_URL='https://n3-node.example'
export NEO_N4_RPC_URL='https://n4-node.example'
export NEO_N4_CHAIN_ID='1099'
export NEO_SDK_LIVE_FIXTURE='/secure/path/neo-sdk-live-fixture.json'

python3 scripts/ci/run_sdk_conformance.py \
  --mode live \
  --require-live \
  --require-all-languages \
  --output artifacts/sdk-conformance-live.json
```

Without that complete environment, local live suites report all discovered
tests as skipped. `--require-live` converts missing configuration into a
non-zero failure. Scheduled runs, version tags, and manual dispatches in
`.github/workflows/sdk-conformance.yml` always use required-live mode and
materialize `NEO_SDK_LIVE_FIXTURE_JSON` from repository secrets.

For an isolated HTTP run with both local NeoSystem processes, follow the
[local node instructions](../../docs/sdk-conformance.md#isolated-n3-and-n4-nodes).
The sample fixture includes the official batch `proofTypeName` field. Its two
security queries must describe the same chain and security level. Before
starting the SDKs, the runner checks the five seeded lifecycle statuses over
HTTP and requires JSON-RPC `Invalid params` (`-32602`) for a malformed third
status argument or an extra positional argument.

## Specification alignment

The vectors now pin the canonical `doc.md` §14.1 surface: optional historical
state-root selection, chain-bound proof queries, `(sourceChainId, nonce)` deposit
identity, chain-bound bridged-asset lookup, and the §16.2 `getsecuritylabel`
method. All four SDKs send the same parameters, require decimal-string `u64`
fields, and fail closed on JSON-RPC version/id, chain-id, batch-number, and
deposit-identity mismatches. See
[`docs/audit/p1-1-rpc-sdk-abi.md`](../../docs/audit/p1-1-rpc-sdk-abi.md).
