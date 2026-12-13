# neo-n4-sdk for Python

Typed Python client for the Neo Elastic Network L2 RPC surface
(`doc.md` §14.1). It mirrors the .NET, TypeScript, and Rust SDKs: same
10 core RPC methods and latest-batch extension, same four-way error taxonomy, same chain-id
cross-checks.

The runtime uses only Python's standard library so operators can embed it in
deployment, health-check, and smoke-test scripts without carrying a dependency
stack.

## Install

```bash
cd sdk/python
python3 -m pip install .
python3 -m unittest discover -s tests
```

For source-tree development without installation:

```bash
PYTHONPATH=sdk/python python3 -m unittest discover -s sdk/python/tests
```

## Usage

```python
from neo_n4_sdk import L2RpcClient

client = L2RpcClient("http://node.example:30332", 1099)

root = client.get_latest_state_root()
batch = client.get_batch(7)
label = client.get_security_label()
latest = client.get_latest_batch_number()
selected = client.get_batch(latest) if latest is not None else None
if selected is not None:
    final = client.wait_for_commitment_finality(selected, timeout_seconds=120, poll_interval_seconds=0.5)
```

Use `client.get_commitment_status(selected)` for a single check.
Both methods require a node with `commitmentHash` support. Use
`client.wait_for_batch_finality(latest)` only if a replacement is acceptable.

## RPC surface

The synchronous client supports the core methods in `doc.md` §14.1 and one extension.

- `get_latest_batch_number()` → `getlatestbatchnumber` (extension, returns `None` on an empty chain)

- `get_batch(batch_number)` → `getl2batch`
- `get_batch_status(batch_number)` → `getl2batchstatus`
- `get_latest_state_root()` → `getl2stateroot`
- `get_state_root_at(batch_number)` → `getl2stateroot`
- `get_withdrawal_proof(leaf)` → `getl2withdrawalproof`
- `get_message_proof(message_hash)` → `getl2messageproof`
- `get_deposit_status(source_chain_id, nonce)` → `getl1depositstatus`
- `get_canonical_asset(l2_asset)` → `getcanonicalasset`
- `get_bridged_asset(l1_asset)` → `getbridgedasset`
- `get_security_level()` / `get_security_label()`

Batch numbers and nonces are encoded as JSON strings to preserve full u64
precision in every runtime and to match the TypeScript SDK's precision-safe
wire format.

## Error handling

Finality polling raises `TimeoutError` when its deadline expires. The built-in
transport caps the socket timeout by the remaining time. Synchronous I/O and
custom transports may finish late. Late confirmations are discarded.

RPC failures use four exception classes.

| Class | Retry? | When |
|-------|:------:|------|
| `L2RpcTransportError` | yes | HTTP timeout, connection refused, non-2xx |
| `L2RpcProtocolError` | no | Bad JSON, bad envelope, mismatched response id |
| `L2RpcServerError` | conditional | Server returned a JSON-RPC `error` field |
| `L2RpcMismatchedChainIdError` | no | A chainId other than the client's: returned by the server, or carried by a batch passed to a commitment method |

Tests inject a callable transport, so production HTTP behavior and in-process
unit tests use the same JSON-RPC envelope validation path.
