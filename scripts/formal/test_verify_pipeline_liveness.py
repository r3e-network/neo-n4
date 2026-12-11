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
        # 5 cross-component liveness + 3 negative controls.
        self.assertEqual(8, len(results))
        neg = [r for r in results if r["name"].startswith("negative_control_")]
        self.assertEqual(3, len(neg))
        self.assertTrue(all(r["actual"] is True and r["passed"] for r in neg))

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
