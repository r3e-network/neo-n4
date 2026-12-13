"""Check the bridge-conservation proof runner's fail-closed behavior and negative controls."""
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import z3
import verify_bridge as verification


class BridgeConservationModelTests(unittest.TestCase):
    def test_all_obligations_and_negative_controls(self):
        report = verification.run()
        self.assertEqual("passed", report["status"])
        self.assertEqual(0, report["exitCode"])
        self.assertFalse(report["wholeSystemVerified"])
        self.assertEqual(53, len(report["obligations"]))
        negative = [item for item in report["obligations"]
                    if item["name"].startswith("negative_control_")]
        self.assertEqual(5, len(negative))
        self.assertTrue(all(item["actual"] == "sat" and item.get("witness") for item in negative))

    def test_all_decimal_pairs_accept_largest_amount_and_reject_next_step(self):
        for source in range(19):
            for target in range(19):
                with self.subTest(source=source, target=target):
                    delta = target - source
                    step = 10 ** max(-delta, 0)
                    largest = ((1 << 128) * 10 ** source) // 10 ** target
                    for amount, expected in ((0, False), (step, True), (largest, True), (largest + step, False)):
                        result = z3.simplify(verification.mintable(z3.IntVal(amount), delta))
                        self.assertEqual(expected, z3.is_true(result))
                    if step > 1:
                        self.assertTrue(z3.is_false(z3.simplify(
                            verification.mintable(z3.IntVal(step + 1), delta))))

    def test_changed_source_requires_review(self):
        source = verification.CONTRACT.read_text(encoding="utf-8-sig")
        anchor = 'ExecutionEngine.Assert(currentBal >= amount, "withdrawal exceeds chain\'s escrowed balance");'
        self.assertIn(anchor, source)
        with tempfile.TemporaryDirectory() as directory:
            changed = Path(directory) / "SharedBridgeContract.cs"
            changed.write_text(source.replace(anchor, ""), encoding="utf-8")
            report = verification.run(changed)
        self.assertEqual(1, report["exitCode"])
        self.assertEqual([], report["obligations"])
        self.assertIn("re-review", report["error"])

    def test_line_endings_do_not_change_review_digest(self):
        text = verification.CONTRACT.read_text(encoding="utf-8-sig")
        with tempfile.TemporaryDirectory() as directory:
            target = Path(directory) / "source.cs"
            target.write_bytes(text.replace("\n", "\r\n").encode())
            self.assertEqual(verification.REVIEWED_SOURCE_SHA256, verification.check_source(target))

    def test_unknown_cannot_pass(self):
        with patch.object(z3.Solver, "check", return_value=z3.unknown):
            report = verification.run()
        self.assertEqual(1, report["exitCode"])
        self.assertTrue(all(not item["passed"] for item in report["obligations"]))

    def test_counterexample_in_proof_obligation_cannot_pass(self):
        with patch.object(verification, "obligations", return_value=iter([
                ("broken_invariant", z3.BoolVal(True), z3.unsat)])):
            report = verification.run()
        self.assertEqual(1, report["exitCode"])
        self.assertEqual("sat", report["obligations"][0]["actual"])


if __name__ == "__main__":
    unittest.main()