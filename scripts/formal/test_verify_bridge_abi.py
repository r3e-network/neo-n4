"""Check the bridge-ABI correspondence runner's fail-closed behavior."""
from tempfile import TemporaryDirectory
import unittest
from pathlib import Path

import verify_bridge_abi as verification


class BridgeAbiModelTests(unittest.TestCase):
    def test_all_obligations(self):
        report = verification.run()
        self.assertEqual("passed", report["status"])
        self.assertEqual(0, report["exitCode"])
        self.assertFalse(report["wholeSystemVerified"])
        # 16 surface checks and 10 complete mapping signatures.
        self.assertEqual(26, len(report["obligations"]))
        self.assertTrue(all(o["actual"] is True for o in report["obligations"]))

    def test_missing_method_fails_closed(self):
        manifest = verification.manifest_from_artifacts()
        manifest["abi"]["methods"] = [
            m for m in manifest["abi"]["methods"] if m["name"] != "sendMessage"]
        results = list(verification.obligations(manifest))
        broken = [r for r in results if r[0] == "bridge_method_implemented_sendMessage"]
        self.assertEqual(1, len(broken))
        self.assertFalse(broken[0][1])

    def test_rename_drift_is_caught(self):
        # Re-introducing the stale doc-era name (isMessageConsumed) is flagged as drift.
        manifest = verification.manifest_from_artifacts()
        manifest["abi"]["methods"].append({"name": "isMessageConsumed", "parameters": [], "safe": True})
        results = list(verification.obligations(manifest))
        renamed = [r for r in results if r[0] == "renamed_message_consumed_pinned"]
        self.assertEqual(1, len(renamed))
        self.assertFalse(renamed[0][1])

    def test_other_native_contract_cannot_supply_missing_bridge_methods(self):
        text = verification.L2_BRIDGE.read_text(encoding="utf-8-sig")
        prefix, marker, bridge = text.partition("public sealed class L2BridgeContract")
        self.assertTrue(marker)
        with TemporaryDirectory() as directory:
            source = Path(directory) / "Native.cs"
            for method in ("GetL1Asset", "GetL2Asset", "GetL1Decimals", "GetL2Decimals", "RegisterMapping"):
                with self.subTest(method=method):
                    modified = prefix + marker + bridge.replace(f" {method}(", f" Missing{method}(", 1)
                    self.assertNotEqual(text, modified)
                    source.write_text(modified, encoding="utf-8")
                    self.assertFalse(verification.l2_bridge_anchors_present(source))

            modified = bridge.replace("CallFlags.ReadStates)]\n    public UInt160 GetL1Asset(",
                                      "CallFlags.States)]\n    public UInt160 GetL1Asset(", 1)
            self.assertNotEqual(bridge, modified)
            source.write_text(prefix + marker + modified, encoding="utf-8")
            self.assertFalse(verification.l2_bridge_anchors_present(source))

    def test_mapping_abi_checks_parameters_return_and_read_only_flag(self):
        for field, value in (("parameters", [{"type": "Integer"}, {"type": "Hash160"}]),
                             ("returntype", "Hash160"), ("safe", False)):
            with self.subTest(field=field):
                manifest = verification.manifest_from_artifacts()
                method = next(m for m in manifest["abi"]["methods"] if m["name"] == "getMapping")
                method[field] = value
                self.assertIn(("mapping_abi_getMapping", False, True),
                              list(verification.obligations(manifest)))

    def test_method_resolution_is_by_unique_name_and_arity(self):
        manifest = verification.manifest_from_artifacts()
        methods = manifest["abi"]["methods"]
        methods.append({"name": "deposit", "parameters": []})
        self.assertIn(("deposit_arity_matches_doc", True, True), list(verification.obligations(manifest)))
        methods.append(next(m for m in methods if m["name"] == "getL1Asset"))
        self.assertIn(("mapping_abi_getL1Asset", False, True), list(verification.obligations(manifest)))

    def test_finalize_variant_requires_its_own_arity(self):
        manifest = verification.manifest_from_artifacts()
        variant = next(m for m in manifest["abi"]["methods"] if m["name"] == "finalizeWithdrawalAt")
        variant["parameters"].pop()
        self.assertIn(("finalize_variant_present_finalizeWithdrawalAt", False, True),
                      list(verification.obligations(manifest)))

    def test_run_against_missing_manifest_fails_closed(self):
        report = verification.run(artifacts=Path("Z:/nonexistent/artifacts.cs"))
        self.assertEqual(1, report["exitCode"])
        self.assertIn("error", report)


if __name__ == "__main__":
    unittest.main()