"""Check the pipeline-liveness runner's fail-closed source check, CTL obligations, and negative controls."""
import tempfile
import unittest
from pathlib import Path

import verify_pipeline_liveness as v


class PipelineLivenessModelTests(unittest.TestCase):
    def test_all_obligations_and_negative_controls(self):
        report = v.run()
        self.assertEqual("passed", report["status"], report.get("error"))
        self.assertEqual(0, report["exitCode"])
        self.assertFalse(report["wholeSystemVerified"])
        results = report["obligations"]
        # 8 cross-component liveness/rollback + 5 negative controls.
        self.assertEqual(13, len(results))
        neg = [r for r in results if r["name"].startswith("negative_control_")]
        self.assertEqual(5, len(neg))
        self.assertTrue(all(r["actual"] is True and r["passed"] for r in neg))

    def test_rollback_obligations_are_load_bearing(self):
        """The restore obligations must fail when rollback drops the carried transactions.

        A model whose rollback edge silently discards forced transactions would still pass
        the liveness obligations, so pin that the restore property actually discriminates.
        """
        from pyModelChecking.CTL import (And, AtomicProposition, EX, Imply, Not, AG)

        C1 = AtomicProposition("c1")
        IDLE = AtomicProposition("idle")
        Q1 = AtomicProposition("q1")
        restores_one = AG(Imply(And(C1, Not(IDLE)), EX(And(IDLE, Q1))))
        self.assertTrue(v.holds(v.kripke(), restores_one))
        self.assertFalse(v.holds(v.kripke(rollback_drops=True), restores_one))
        self.assertFalse(v.holds(v.kripke(with_rollback=False), restores_one))

    def test_rollback_cannot_invent_queue_depth(self):
        """A restore must never queue more than the reverted batch carried."""
        base = v.kripke()
        for source, target in base.transitions():
            source_carried = int(source.rsplit("_", 1)[1])
            if not source.startswith("idle"):
                self.assertLessEqual(int(target.rsplit("_", 1)[0].split("_")[1]), source_carried)

    def test_every_collecting_depth_is_initial(self):
        """A node restarted onto a restored queue may start at any queue depth."""
        self.assertEqual(
            {"idle_0_0", "idle_1_0", "idle_2_0"},
            set(v.kripke().S0),
        )

    def test_changed_source_requires_review(self):
        source = v.CONTRACT.read_text(encoding="utf-8-sig")
        with tempfile.TemporaryDirectory() as directory:
            modified = Path(directory) / "InMemoryForcedInclusionSource.cs"
            modified.write_text(source + "\n// drift\n", encoding="utf-8")
            report = v.run(modified)
        self.assertEqual(1, report["exitCode"])
        self.assertIn("re-review", report["error"])

    def test_tool_importable(self):
        import pyModelChecking
        self.assertTrue(hasattr(pyModelChecking, "CTL"))


if __name__ == "__main__":
    unittest.main()
