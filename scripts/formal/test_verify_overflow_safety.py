"""Check the overflow-safety runner's fail-closed source check, Concat key proofs, and negative controls."""
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import z3
import verify_overflow_safety as v


class OverflowSafetyModelTests(unittest.TestCase):
    def test_all_obligations_and_negative_controls(self):
        report = v.run()
        self.assertEqual("passed", report["status"], report.get("error"))
        self.assertEqual(0, report["exitCode"])
        self.assertFalse(report["wholeSystemVerified"])
        results = report["obligations"]
        self.assertEqual(11, len(results))
        neg = [r for r in results if r["name"].startswith("negative_control_")]
        self.assertEqual(2, len(neg))
        self.assertTrue(all(r["actual"] == "sat" and r["passed"] for r in neg))
        refutations = [
            r for r in results
            if not r["name"].startswith("negative_control_")
            and not r["name"].endswith("_feasible")
        ]
        self.assertEqual(7, len(refutations))
        self.assertTrue(all(r["actual"] == "unsat" and r["passed"] for r in refutations))

    def test_changed_source_requires_review(self):
        source = v.CONTRACT.read_text(encoding="utf-8-sig")
        with tempfile.TemporaryDirectory() as directory:
            modified = Path(directory) / "RollupHubContract.cs"
            modified.write_text(source + "\n// drift\n", encoding="utf-8")
            report = v.run(modified)
        self.assertEqual(1, report["exitCode"])
        self.assertIn("re-review", report["error"])

    def test_unknown_cannot_pass(self):
        with patch.object(z3.Solver, "check", return_value=z3.unknown):
            report = v.run()
        self.assertEqual(1, report["exitCode"])
        self.assertTrue(all(not o["passed"] for o in report["obligations"]))

    def test_z3_importable(self):
        from z3 import Solver, BitVec
        self.assertTrue(callable(Solver))


if __name__ == "__main__":
    unittest.main()
