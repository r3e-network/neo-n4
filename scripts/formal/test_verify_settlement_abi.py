"""Check the settlement-ABI correspondence runner's fail-closed behavior."""
import tempfile
import unittest
from pathlib import Path

import verify_settlement_abi as verification


class SettlementAbiModelTests(unittest.TestCase):
    def test_all_obligations(self):
        report = verification.run()
        self.assertEqual("passed", report["status"])
        self.assertEqual(0, report["exitCode"])
        self.assertFalse(report["wholeSystemVerified"])
        # 12 settlement methods, 3 revert/lock checks, 5 registry writes and 3 safe reads.
        self.assertEqual(23, len(report["obligations"]))
        self.assertTrue(all(o["actual"] is True for o in report["obligations"]))

    def test_update_chain_requires_both_arities_in_either_order(self):
        manifest = verification.manifest_from_artifacts()
        methods = manifest["abi"]["methods"]
        methods.reverse()
        self.assertTrue(all(fact == expected for _, fact, expected in verification.obligations(manifest)))
        for arity, name in [(1, "registry_legacy_updateChain"), (2, "registry_surface_present_updateChain")]:
            manifest["abi"]["methods"] = [
                m for m in methods if not (m["name"] == "updateChain" and len(m["parameters"]) == arity)]
            self.assertIn((name, False, True), list(verification.obligations(manifest)))

    def test_update_chain_requires_ordered_types(self):
        manifest = verification.manifest_from_artifacts()
        method = next(m for m in manifest["abi"]["methods"]
                      if m["name"] == "updateChain" and len(m["parameters"]) == 2)
        method["parameters"].reverse()
        self.assertIn(("registry_surface_present_updateChain", False, True),
                      list(verification.obligations(manifest)))

    def test_duplicate_arity_is_ambiguous(self):
        manifest = verification.manifest_from_artifacts()
        methods = manifest["abi"]["methods"]
        methods.append(next(m for m in methods if m["name"] == "updateChain"))
        with self.assertRaisesRegex(ValueError, "duplicate ABI entry"):
            list(verification.obligations(manifest))

    def test_readback_requires_safe_methods(self):
        manifest = verification.manifest_from_artifacts()
        method = next(m for m in manifest["abi"]["methods"] if m["name"] == "getChainConfig")
        method["safe"] = False
        self.assertIn(("registry_safe_read_getChainConfig", False, True), list(verification.obligations(manifest)))

    def test_mismatched_standalone_nef_fails_before_checking_abi(self):
        with tempfile.TemporaryDirectory() as directory:
            fixture = Path(directory) / verification.ARTIFACTS.name
            fixture.write_bytes(verification.ARTIFACTS.read_bytes())
            fixture.with_name("NeoHub.RollupHub.nef").write_bytes(b"stale")
            report = verification.run(artifacts=fixture)
        self.assertEqual(1, report["exitCode"])
        self.assertEqual([], report["obligations"])
        self.assertIn("standalone NEF differs", report["error"])

    def test_missing_method_fails_closed(self):
        manifest = verification.manifest_from_artifacts()
        # Drop revertBatch from a copy of the manifest's method table.
        manifest["abi"]["methods"] = [
            m for m in manifest["abi"]["methods"] if m["name"] != "revertBatch"]
        results = list(verification.obligations(manifest))
        broken = [r for r in results if r[0] == "doc_method_implemented_revertBatch"]
        self.assertEqual(1, len(broken))
        self.assertFalse(broken[0][1])
        report = {"obligations": [verification.solve(*o) for o in results]}
        self.assertFalse(all(o["passed"] for o in report["obligations"]))

    def test_run_against_missing_manifest_fails_closed(self):
        report = verification.run(artifacts=Path("Z:/nonexistent/artifacts.cs"))
        self.assertEqual(1, report["exitCode"])
        self.assertIn("error", report)


if __name__ == "__main__":
    unittest.main()