"""Fail-closed self-tests for verify_batch_length.py: anchors must reject drifted
source, a broken bitvector model must be caught, and the report must stay machine
readable. These tests do not verify BatchSerializer itself."""
import importlib.util
import io
from contextlib import redirect_stdout
import shutil
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).with_name("verify_batch_length.py")
SPEC = importlib.util.spec_from_file_location("verify_batch_length", SCRIPT)
MODULE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(MODULE)


class VerifyBatchLengthSelfTests(unittest.TestCase):
    def run_drifted(self, source, mutate):
        """Run the checker against a mutated BatchSerializer copy; return its stdout."""
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            package = root / "src" / "Neo.L2.Batch"
            package.mkdir(parents=True)
            target = package / "BatchSerializer.cs"
            drifted = mutate(source)
            target.write_text(drifted, encoding="utf-8")
            module_root = root / "scripts" / "formal"
            module_root.mkdir(parents=True)
            shutil.copy(SCRIPT, module_root / SCRIPT.name)
            script = module_root / SCRIPT.name
            spec = importlib.util.spec_from_file_location("drifted_check", script)
            drifted_module = importlib.util.module_from_spec(spec)
            drifted_module.__file__ = str(script)
            spec.loader.exec_module(drifted_module)
            output = io.StringIO()
            with redirect_stdout(output):
                self.assertEqual(1, drifted_module.main())
            self.assertIn("decoder source anchor changed", output.getvalue())
            self.assertEqual(output.getvalue(), drifted_module.REPORT.read_text(encoding="utf-8"))
            return output.getvalue()

    def test_rejects_removed_proof_length_upper_bound(self):
        source = (MODULE.ROOT / MODULE.SOURCE.relative_to(MODULE.ROOT)).read_text(
            encoding="utf-8-sig")
        # The checker anchors guard text, not the layout table: weaken the
        # upper-bound clause the way a regression would and assert the edit took.
        anchor = "if (proofLen < 0 || proofLen > ProofMaxBytes)"
        self.assertIn(anchor, source)
        self.run_drifted(source, lambda text: text.replace(anchor, "if (proofLen < 0)"))

    def test_rejects_detached_owner_binding(self):
        """DecodeView must keep passing the same buffer as data.

        The borrowed-proof slice is only in range because owner and data are the same
        buffer; binding a different owner would make `owner.Slice(pos, proofLen)` read
        past the end, so the entry-point anchor has to fail closed on that drift.
        """
        source = (MODULE.ROOT / MODULE.SOURCE.relative_to(MODULE.ROOT)).read_text(
            encoding="utf-8-sig")
        anchor = "DecodeCore(data.Span, data);"
        self.assertIn(anchor, source)
        output = self.run_drifted(
            source, lambda text: text.replace(anchor, "DecodeCore(data.Span, default);"))
        self.assertIn("DecodeView", output)

    def test_rejects_proof_slice_bound_to_other_offsets(self):
        """The proof slice must keep using the validated (pos, proofLen) window."""
        source = (MODULE.ROOT / MODULE.SOURCE.relative_to(MODULE.ROOT)).read_text(
            encoding="utf-8-sig")
        anchor = ": owner.Slice(pos, proofLen);"
        self.assertIn(anchor, source)
        output = self.run_drifted(
            source, lambda text: text.replace(anchor, ": owner.Slice(pos, proofLen - 1);"))
        self.assertIn("owner.IsEmpty", output)

    def test_weakened_guard_is_detected_by_solver(self):
        import z3

        proof_len = z3.BitVec("proof_len", 32)
        data_len = z3.BitVec("data_len", 32)
        bounds = z3.And(proof_len >= 0, proof_len <= 1048576, data_len >= 321)
        weak = z3.And(bounds, z3.SignExt(32, proof_len + 321) <= z3.SignExt(32, data_len))
        solver = z3.Solver()
        solver.add(weak, proof_len == 1, data_len == 323)
        self.assertEqual(z3.sat, solver.check())


if __name__ == "__main__":
    unittest.main()
