# Settlement method-surface correspondence model — 2026-09-18

Spec-to-implementation correspondence model for doc.md §3.2's settlement method surface
versus the deployed RollupHub contract manifest (parsed from the regenerated
TestingArtifacts — the same NEF/manifest the VmTests execute against). A handwritten
abstraction, **not** a C#/NeoVM verifier.

## What this model caught and now pins

Running this check surfaced a real doc↔code discrepancy: doc.md §3.2 declared
`revertBatch(chainId, batchNumber)` and `lockGovernance()`, but the contract implemented
neither. Both are now implemented (see CHANGELOG), and the model pins the closed surface:

- **Every doc-declared settlement method exists with the doc-declared parameter count**:
  legacy `submitBatch(4)` and `submitAndFinalizeBatch(4)`, current `submitBatchV2(4)` and
  `submitAndFinalizeBatchV2(4)`, `finalizeBatch(2)`, `revertBatch(2)`,
  `publishGatewayGlobalRoot` (long tail, existence-checked), `setGovernanceController(1)`,
  `lockGovernance(0)`, `isGovernanceLocked(0)`, `getCanonicalStateRoot(1)`, and
  `isProofTypeCompatible(2)`. V1 rejects non-zero forced counts. V2 seals the count and the
  L1-storage-derived queue binding into the 384-byte public-inputs domain (batch-spec model).
- Revert/lock invariants: `revertBatch` takes (chainId, batchNumber); `lockGovernance` is
  parameterless; `isGovernanceLocked` is queryable.
- The registry writes must accept `registerChain(chainId, configBytes, genesisStateRoot)`,
  `updateChain(chainId, configBytes)`, `pauseChain(chainId)` and `resumeChain(chainId)`.
  The single-argument `updateChain(configBytes)` remains available to existing callers.
  The model checks ordered parameter types and return types and rejects duplicate
  name/arity pairs. The three registration reads, `isActive`, `getChainConfig`
  and `getGenesisStateRoot`, must be marked safe.

The model checks 23 obligations. `settlement-abi-result.json` records the results,
hashes and trusted assumptions. Before checking methods it verifies the standalone
NEF matches the typed fixture byte for byte. Eight self-tests cover mismatched bytecode,
the current manifest, missing methods, reversed overload order and missing
overloads, wrong parameter order, duplicate signatures, an unsafe read and a
missing manifest.

## Boundary and limits

This models the **method-surface correspondence** — that the doc-declared settlement ABI is
implemented with the declared arity. It does not model the bodies' execution semantics, the
GovernanceController relay-proposal machinery, signature/witness verification, or the bridge
ABI (separate obligations). Post-lock authorization relies on `Runtime.CheckWitness` of the
GovernanceController contract; the relay path's execution semantics live in
GovernanceController.

## Reproduce

```sh
.venv-formal/bin/python -m unittest discover -s scripts/formal -p 'test_*.py' -v
.venv-formal/bin/python scripts/formal/verify_settlement_abi.py
```

On Windows use `.venv-formal/Scripts/python`.