"""End-to-end asset conservation invariant: L2 total supply <= L1 locked balance.

This cross-layer model proves via refutation (`And(premise, Not(inv')) -> unsat`) +
vacuity checks that the total circulating supply of any asset across all L2 chains
never exceeds the amount locked in the L1 SharedBridge, and that withdrawals cannot
overdraw locked balance. It composes:
- Bridge conservation (per-chain escrow accounting)
- Deposit/withdrawal flows with explicit `withdraw <= locked_balance` balance guards
- Multi-chain aggregation & L2-to-L2 transfers

Key invariant: forall asset: sum(L2[i].supply(asset)) <= SharedBridge.locked(asset)
All terms are normalized to L1 smallest units. The bridge model separately
checks the exact decimal conversion for every supported precision difference.

This is a handwritten composition over the bridge and settlement models, NOT verification
of C#/NeoVM runtime. See bridge-conservation-model.md.
"""
import argparse
import hashlib
import json
from pathlib import Path
import sys
from typing import Iterator, Tuple

try:
    import z3
except ImportError:
    print("z3-solver not installed; run: pip install z3-solver", file=sys.stderr)
    sys.exit(1)

ROOT = Path(__file__).resolve().parents[2]
BRIDGE_CONTRACT = ROOT / "contracts/NeoHub.SharedBridge/SharedBridgeContract.EscrowAndMessaging.cs"
ROLLUP_CONTRACT = ROOT / "contracts/NeoHub.RollupHub/RollupHubContract.cs"

# Reviewed source digests (must match current contracts)
REVIEWED_BRIDGE_SHA256 = "fb0f34e8be311a2d2927ae84c5eb01692a27241a8943adf6bba3f235d5012af9"
REVIEWED_ROLLUP_SHA256 = "e35266a1348450f607ad34c4abf556f06d89e480d284d2131fb4a156804ef2c6"


def source_digest(path: Path) -> str:
    """Compute SHA256 of contract source (normalized line endings)."""
    text = path.read_text(encoding="utf-8-sig").replace("\r\n", "\n")
    return hashlib.sha256(text.encode()).hexdigest()


def check_sources(bridge_contract: Path, rollup_contract: Path) -> None:
    """Verify contract sources match reviewed digests."""
    bridge_digest = source_digest(bridge_contract)
    rollup_digest = source_digest(rollup_contract)

    if bridge_digest != REVIEWED_BRIDGE_SHA256:
        raise ValueError(
            f"SharedBridge source changed; re-review model correspondence\n"
            f"Expected: {REVIEWED_BRIDGE_SHA256}\n"
            f"Actual:   {bridge_digest}"
        )

    if rollup_digest != REVIEWED_ROLLUP_SHA256:
        raise ValueError(
            f"RollupHub source changed; re-review model correspondence\n"
            f"Expected: {REVIEWED_ROLLUP_SHA256}\n"
            f"Actual:   {rollup_digest}"
        )


def obligations() -> Iterator[Tuple[str, z3.Solver, z3.BoolRef, z3.CheckSatResult]]:
    """Generate refutation obligations, feasibility checks, and negative controls."""
    N_CHAINS = 3
    solver = z3.Solver()

    locked_balance = z3.Int("locked_balance")
    l2_supplies = [z3.Int(f"l2_supply_{i}") for i in range(N_CHAINS)]
    total_l2_supply = z3.Sum(l2_supplies)

    base_nonneg = z3.And(locked_balance >= 0, *[s >= 0 for s in l2_supplies])
    solver.add(base_nonneg)

    # ---- Obligation 1: Initial state (empty) satisfies invariant ----
    init_prem = z3.And(locked_balance == 0, *[s == 0 for s in l2_supplies])
    yield "initial_state_feasible", solver, init_prem, z3.sat
    yield "initial_state_satisfies_invariant", solver, z3.And(
        init_prem, z3.Not(total_l2_supply <= locked_balance)
    ), z3.unsat

    # ---- Obligation 2: Deposit increases both L1 locked and L2 supply equally ----
    deposit_amount = z3.Int("deposit_amount")
    dep_prem = z3.And(deposit_amount > 0, total_l2_supply <= locked_balance)
    dep_locked = locked_balance + deposit_amount
    dep_supplies = [
        l2_supplies[i] + deposit_amount if i == 0 else l2_supplies[i]
        for i in range(N_CHAINS)
    ]
    dep_total = z3.Sum(dep_supplies)
    yield "deposit_feasible", solver, dep_prem, z3.sat
    yield "deposit_preserves_invariant", solver, z3.And(
        dep_prem, z3.Not(dep_total <= dep_locked)
    ), z3.unsat

    # ---- Obligation 3: Withdrawal decreases both L1 locked and L2 supply equally ----
    withdraw_amount = z3.Int("withdraw_amount")
    w_chain = 1
    wd_prem = z3.And(
        withdraw_amount > 0,
        withdraw_amount <= l2_supplies[w_chain],
        withdraw_amount <= locked_balance,
        total_l2_supply <= locked_balance,
    )
    wd_locked = locked_balance - withdraw_amount
    wd_supplies = [
        l2_supplies[i] - withdraw_amount if i == w_chain else l2_supplies[i]
        for i in range(N_CHAINS)
    ]
    wd_total = z3.Sum(wd_supplies)
    yield "withdrawal_feasible", solver, wd_prem, z3.sat
    yield "withdrawal_preserves_invariant", solver, z3.And(
        wd_prem, z3.Not(z3.And(wd_total <= wd_locked, wd_locked >= 0))
    ), z3.unsat

    # ---- Obligation 4: L2-to-L2 transfer preserves total & invariant ----
    transfer_amount = z3.Int("transfer_amount")
    tx_prem = z3.And(
        transfer_amount > 0,
        transfer_amount <= l2_supplies[0],
        total_l2_supply <= locked_balance,
    )
    tx_supplies = [
        l2_supplies[0] - transfer_amount,
        l2_supplies[1] + transfer_amount,
        l2_supplies[2],
    ]
    tx_total = z3.Sum(tx_supplies)
    yield "l2_to_l2_transfer_feasible", solver, tx_prem, z3.sat
    yield "l2_to_l2_transfer_preserves_total", solver, z3.And(
        tx_prem, z3.Not(tx_total == total_l2_supply)
    ), z3.unsat
    yield "l2_to_l2_transfer_preserves_invariant", solver, z3.And(
        tx_prem, z3.Not(tx_total <= locked_balance)
    ), z3.unsat

    # ---- Obligation 5: Multiple deposits accumulate correctly ----
    deposit1 = z3.Int("deposit1")
    deposit2 = z3.Int("deposit2")
    mdep_prem = z3.And(deposit1 > 0, deposit2 > 0, total_l2_supply <= locked_balance)
    mdep_locked = locked_balance + deposit1 + deposit2
    mdep_total = z3.Sum([l2_supplies[0] + deposit1, l2_supplies[1] + deposit2, l2_supplies[2]])
    yield "multiple_deposits_preserve_invariant", solver, z3.And(
        mdep_prem, z3.Not(mdep_total <= mdep_locked)
    ), z3.unsat

    # ---- Obligation 6: Equilibrium withdrawal maintains equality & non-negativity ----
    withdraw = z3.Int("withdraw")
    eq_prem = z3.And(
        total_l2_supply == locked_balance,
        withdraw > 0,
        withdraw <= l2_supplies[w_chain],
        withdraw <= locked_balance,
    )
    eq_locked = locked_balance - withdraw
    eq_supplies = [
        l2_supplies[i] - withdraw if i == w_chain else l2_supplies[i]
        for i in range(N_CHAINS)
    ]
    eq_total = z3.Sum(eq_supplies)
    yield "equilibrium_withdrawal_feasible", solver, eq_prem, z3.sat
    yield "equilibrium_withdrawal_maintains_equality", solver, z3.And(
        eq_prem, z3.Not(z3.And(eq_total == eq_locked, eq_locked >= 0))
    ), z3.unsat

    # ---- Obligation 7: Cannot create tokens from nothing at equilibrium ----
    supply_increase = z3.Int("supply_increase")
    mint_prem = z3.And(
        total_l2_supply == locked_balance,
        locked_balance > 0,
        supply_increase > 0,
    )
    mint_total = z3.Sum([l2_supplies[0] + supply_increase, l2_supplies[1], l2_supplies[2]])
    yield "cannot_mint_without_deposit", solver, z3.And(
        mint_prem, mint_total <= locked_balance
    ), z3.unsat

    # ---- Obligation 8: Zero-supply chain still respects conservation ----
    zero_prem = z3.And(
        l2_supplies[0] > 0,
        l2_supplies[1] > 0,
        l2_supplies[2] == 0,
        total_l2_supply <= locked_balance,
    )
    yield "zero_supply_chain_feasible", solver, zero_prem, z3.sat
    yield "zero_supply_chain_does_not_break_invariant", solver, z3.And(
        zero_prem, z3.Not(total_l2_supply <= locked_balance)
    ), z3.unsat

    # ---- Negative Control 1: Unchecked L2 mint without L1 deposit breaks invariant ----
    yield "negative_control_unchecked_mint_breaks_invariant", solver, z3.And(
        total_l2_supply <= locked_balance,
        supply_increase > 0,
        mint_total > locked_balance,
    ), z3.sat

    # ---- Negative Control 2: Over-withdrawal breaks locked >= 0 without balance check ----
    over_withdraw = z3.Int("over_withdraw")
    yield "negative_control_over_withdrawal_negative_locked", solver, z3.And(
        total_l2_supply <= locked_balance,
        locked_balance > 0,
        over_withdraw == locked_balance + 1,
        (locked_balance - over_withdraw) < 0,
    ), z3.sat

    # ---- Negative Control 3: Unlocking on L1 without corresponding L2 burn violates conservation ----
    yield "negative_control_unlock_without_l2_burn", solver, z3.And(
        total_l2_supply <= locked_balance,
        withdraw > 0,
        withdraw <= locked_balance,
        total_l2_supply > (locked_balance - withdraw),
    ), z3.sat


def run(bridge_contract: Path = BRIDGE_CONTRACT, rollup_contract: Path = ROLLUP_CONTRACT) -> dict:
    """Run all verification obligations and return report."""
    report = {
        "schema": "neo-n4/end-to-end-conservation/v1",
        "wholeSystemVerified": False,
        "scope": "End-to-end asset conservation: L2 total supply <= L1 locked balance",
        "obligations": [],
        "status": "failed",
        "trustedAssumptions": [
            "handwritten composition of bridge and settlement models",
            "refutation proofs (And(premise, Not(inv')) -> unsat) over N=3 L2 chains",
            "models deposit/withdrawal/transfer operations abstractly with withdraw <= locked_balance",
            "supply and escrow use common L1 units after exact conversion",
            "assumes per-operation atomicity (transaction isolation)",
            "does not model concurrent operations or Byzantine actors",
            "does not verify C#/NeoVM runtime or cryptographic proofs",
        ],
        "contracts": {
            "SharedBridge": str(bridge_contract.resolve()),
            "RollupHub": str(rollup_contract.resolve()),
        },
        "reviewedDigests": {
            "SharedBridge": REVIEWED_BRIDGE_SHA256,
            "RollupHub": REVIEWED_ROLLUP_SHA256,
        },
    }

    try:
        check_sources(bridge_contract, rollup_contract)

        for name, solver, formula, expected in obligations():
            solver.push()
            solver.add(formula)
            result = solver.check()
            actual = str(result)
            passed = actual == str(expected)

            obligation = {
                "name": name,
                "expected": str(expected),
                "actual": actual,
                "passed": passed,
            }

            if name.startswith("negative_control_") and result == z3.sat:
                model = solver.model()
                obligation["witness"] = {decl.name(): str(model[decl]) for decl in model.decls()}

            report["obligations"].append(obligation)
            solver.pop()

        if report["obligations"] and all(o["passed"] for o in report["obligations"]):
            report["status"] = "passed"

    except ValueError as e:
        report["error"] = str(e)
        report["exitCode"] = 1
        return report
    except Exception as e:
        report["error"] = f"{type(e).__name__}: {e}"

    report["exitCode"] = 0 if report["status"] == "passed" else 1
    return report


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--output",
        type=Path,
        default=Path(__file__).with_name("end-to-end-conservation-result.json"),
        help="Output JSON report path",
    )
    args = parser.parse_args()

    report = run()
    args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")

    for o in report["obligations"]:
        status = "PASS" if o["passed"] else "FAIL"
        print(f"[{status}] {o['name']}: {o['actual']} (expected {o['expected']})")

    print(f"\nStatus: {report['status']}")
    print(f"Exit code: {report['exitCode']}")
    print(f"Report: {args.output}")

    if "error" in report:
        print(f"Error: {report['error']}", file=sys.stderr)

    return report["exitCode"]


if __name__ == "__main__":
    sys.exit(main())
