from __future__ import annotations

import hashlib
import importlib.util
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch


RUNNER_PATH = Path(__file__).resolve().parents[1] / "run_sdk_conformance.py"
SPECIFICATION = importlib.util.spec_from_file_location("run_sdk_conformance", RUNNER_PATH)
if SPECIFICATION is None or SPECIFICATION.loader is None:
    raise RuntimeError(f"cannot load {RUNNER_PATH}")
runner = importlib.util.module_from_spec(SPECIFICATION)
sys.modules[SPECIFICATION.name] = runner
SPECIFICATION.loader.exec_module(runner)


class SdkConformanceRunnerTests(unittest.TestCase):
    def summary(self, **overrides):
        values = {
            "language": "rust",
            "discovered": 4,
            "executed": 4,
            "passed": 4,
            "failed": 0,
            "skipped": 0,
            "return_code": 0,
            "duration_seconds": 0.1,
            "command": ["cargo", "test"],
        }
        values.update(overrides)
        return runner.SuiteSummary(**values)

    def test_zero_discovered_tests_fail_closed(self) -> None:
        errors = runner.validation_errors(
            self.summary(discovered=0, executed=0, passed=0),
            "offline",
            True,
        )
        self.assertTrue(any("zero tests" in error for error in errors))

    def test_inconsistent_counters_fail_closed(self) -> None:
        errors = runner.validation_errors(
            self.summary(discovered=3, executed=2, passed=2, skipped=0),
            "offline",
            False,
        )
        self.assertTrue(any("inconsistent counters" in error for error in errors))

    def test_live_configuration_requires_all_four_test_groups(self) -> None:
        for configured in [False, True]:
            with self.subTest(configured=configured):
                count = 3 if configured else 0
                summary = self.summary(discovered=3, passed=count, executed=count, skipped=3-count)
                errors = runner.validation_errors(summary, "live", configured)
                self.assertTrue(any("at least four" in error for error in errors))
                self.assertFalse(any("inconsistent counters" in error for error in errors))

    def test_live_configuration_requires_real_execution(self) -> None:
        errors = runner.validation_errors(
            self.summary(executed=0, passed=0, skipped=4),
            "live",
            True,
        )
        self.assertTrue(any("executed tests" in error for error in errors))

    def test_missing_live_configuration_requires_explicit_skip(self) -> None:
        self.assertEqual(
            [],
            runner.validation_errors(
                self.summary(executed=0, passed=0, skipped=4),
                "live",
                False,
            ),
        )

    def test_missing_live_configuration_rejects_false_success(self) -> None:
        errors = runner.validation_errors(self.summary(), "live", False)
        self.assertTrue(any("executed without" in error for error in errors))

    def test_rust_parser_counts_ignored_tests_as_discovered(self) -> None:
        output = "test result: ok. 0 passed; 0 failed; 3 ignored; 0 measured; 0 filtered out"
        self.assertEqual((3, 0, 0, 0, 3), runner.parse_rust_result(output))

    def test_trx_parser_reports_selected_and_skipped_tests(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            path = Path(temporary_directory) / "result.trx"
            path.write_text(
                '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">'
                '<ResultSummary><Counters total="3" executed="0" passed="0" failed="0" '
                'notExecuted="3" /></ResultSummary></TestRun>',
                encoding="utf-8",
            )
            self.assertEqual((3, 0, 0, 0, 3), runner.parse_trx(path))

    def test_checked_in_canonical_vectors_pass_schema_validation(self) -> None:
        self.assertEqual([], runner.validate_canonical_vectors())

    def test_commitment_finality_coverage_and_wire_values_are_required(self) -> None:
        vectors = runner.VECTOR_PATH.read_text(encoding="utf-8")
        mutations = {
            "missing": lambda v: v.pop("commitmentFinality"),
            "empty": lambda v: v["commitmentFinality"]["cases"].clear(),
            "omitted": lambda v: v["commitmentFinality"]["cases"].pop(),
            "duplicate": lambda v: v["commitmentFinality"]["cases"].append(v["commitmentFinality"]["cases"][0]),
            "missing name": lambda v: v["commitmentFinality"]["cases"][0].pop("name"),
            "wrong reference": lambda v: v["commitmentFinality"].update(batchCase="other"),
            "chain": lambda v: v["commitmentFinality"]["params"].__setitem__(0, 1101),
            "precision": lambda v: v["commitmentFinality"]["params"].__setitem__(1, 9007199254740993),
            "option": lambda v: v["commitmentFinality"]["params"].__setitem__(2, 1),
            "status": lambda v: v["commitmentFinality"]["cases"][0]["steps"][0].update(status=False),
            "skipped state": lambda v: v["commitmentFinality"]["cases"][0]["steps"].pop(1),
            "missing null": lambda v: v["commitmentFinality"]["cases"][0]["steps"][0].pop("commitmentHash"),
            "hash": lambda v: v["commitmentFinality"]["cases"][0]["steps"][-1].update(commitmentHash="0x" + "00" * 32),
            "replacement": lambda v: v["commitmentFinality"]["cases"][2]["steps"][-1].update(commitmentHash="0x" + "11" * 32),
            "lost error": lambda v: v["commitmentFinality"]["cases"][2].update(error=""),
        }
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "vectors.json"
            for field, mutate in mutations.items():
                with self.subTest(field=field):
                    document = json.loads(vectors)
                    mutate(document)
                    path.write_text(json.dumps(document), encoding="utf-8")
                    errors = runner.validate_canonical_vectors(path)
                    self.assertTrue(any("commitmentFinality" in error for error in errors), errors)

    def test_bad_vector_file_produces_failed_report_without_starting_suites(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            vectors, report = root / "v1.json", root / "report.json"
            for content in (None, b"\xff", b"[]", b'{"rpc":{}}'):
                with (
                    self.subTest(content=content),
                    patch.object(runner, "REPOSITORY_ROOT", root),
                    patch.object(runner, "VECTOR_PATH", vectors),
                    patch.object(runner, "rust_suite") as suite,
                    patch.object(runner, "append_github_summary"),
                    patch("builtins.print"),
                ):
                    if content is not None:
                        vectors.write_bytes(content)
                    code = runner.main(["--mode", "offline", "--language", "rust", "--output", str(report)])
                    self.assertEqual(1, code)
                    suite.assert_not_called()
                    result = json.loads(report.read_text(encoding="utf-8"))
                    self.assertEqual("failed", result["status"])
                    self.assertTrue(result["errors"])
                    self.assertEqual(0, result["scenarioCounts"]["offlineCommitmentFinalityCases"])
                    self.assertEqual(content is None, result["vectorSha256"] is None)

    def test_vector_change_during_run_fails_and_keeps_original_digest(self) -> None:
        original = runner.VECTOR_PATH.read_bytes()
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            vectors, report = root / "v1.json", root / "report.json"
            vectors.write_bytes(original)

            def modify_vectors(*_):
                vectors.write_bytes(original + b"\n")
                return self.summary()

            with (
                patch.object(runner, "REPOSITORY_ROOT", root),
                patch.object(runner, "VECTOR_PATH", vectors),
                patch.object(runner, "rust_suite", side_effect=modify_vectors),
                patch.object(runner, "append_github_summary"),
                patch("builtins.print"),
            ):
                code = runner.main(["--mode", "offline", "--language", "rust", "--output", str(report)])
            self.assertEqual(1, code)
            result = json.loads(report.read_text(encoding="utf-8"))
            self.assertEqual("failed", result["status"])
            self.assertTrue(any("changed during" in error for error in result["errors"]))
            self.assertEqual(12, result["scenarioCounts"]["offlineCommitmentFinalityCases"])
            self.assertEqual(hashlib.sha256(original).hexdigest(), result["vectorSha256"])

    def test_long_height_reports_range_error_without_integer_conversion(self) -> None:
        value, errors = runner.parse_fixture_u64("9" * 5000, "batchNumber")
        self.assertIsNone(value)
        self.assertTrue(any("u64 range" in error for error in errors))

    def test_live_configuration_requires_explicit_switch_and_fixture(self) -> None:
        missing, errors, requested = runner.live_configuration({})
        self.assertFalse(requested)
        self.assertEqual([], errors)
        self.assertIn("NEO_SDK_LIVE", missing)
        self.assertIn("NEO_SDK_LIVE_FIXTURE", missing)

    def test_live_configuration_rejects_noncanonical_switch(self) -> None:
        fixture = runner.REPOSITORY_ROOT / "sdk" / "conformance" / "live-fixture.example.json"
        environment = {
            "NEO_SDK_LIVE": "true",
            "NEO_N3_RPC_URL": "https://n3.example",
            "NEO_N4_RPC_URL": "https://n4.example",
            "NEO_N4_CHAIN_ID": "1099",
            "NEO_SDK_LIVE_FIXTURE": str(fixture),
        }
        missing, errors, requested = runner.live_configuration(environment)
        self.assertTrue(requested)
        self.assertEqual([], missing)
        self.assertTrue(any("must equal 1" in error for error in errors))

    def test_example_live_fixture_passes_schema_validation(self) -> None:
        fixture = runner.REPOSITORY_ROOT / "sdk" / "conformance" / "live-fixture.example.json"
        self.assertEqual([], runner.validate_live_fixture(fixture, 1099))

    def test_live_fixture_chain_mismatch_fails_closed(self) -> None:
        fixture = runner.REPOSITORY_ROOT / "sdk" / "conformance" / "live-fixture.example.json"
        errors = runner.validate_live_fixture(fixture, 1101)
        self.assertTrue(any("does not match NEO_N4_CHAIN_ID" in error for error in errors))

    def test_live_fixture_rejects_noncanonical_batch_encoding(self) -> None:
        fixture = runner.REPOSITORY_ROOT / "sdk" / "conformance" / "live-fixture.example.json"
        value = json.loads(fixture.read_text(encoding="utf-8"))
        value["n4"]["cases"][0]["result"]["encoded"] = "00"
        with tempfile.TemporaryDirectory() as temporary_directory:
            path = Path(temporary_directory) / "fixture.json"
            path.write_text(json.dumps(value), encoding="utf-8")
            errors = runner.validate_live_fixture(path, 1099)
        self.assertTrue(any("canonical structured fields" in error for error in errors))

    def local_fixture(self):
        path = runner.REPOSITORY_ROOT / "sdk/conformance/live-fixture.example.json"
        return json.loads(path.read_bytes())

    def live_environment(self, path):
        return {
            "NEO_SDK_LIVE": "1",
            "NEO_N3_RPC_URL": "http://127.0.0.1:10001",
            "NEO_N4_RPC_URL": "http://127.0.0.1:10002",
            "NEO_N4_CHAIN_ID": "1099",
            "NEO_SDK_LIVE_FIXTURE": str(path),
        }

    def test_live_fixture_rejects_inconsistent_typed_results(self) -> None:
        changes = [
            ("batch", "proofTypeName", "Multisig"),
            ("security-level", "level", 3),
            ("security-level", "levelName", "Validity"),
            ("security-label", "chainId", 1100),
            ("security-label", "securityLevel", 3),
            ("security-label", "securityLevelName", "Validity"),
            ("security-label", "daModeName", "External"),
            ("security-label", "gatewayEnabled", 1),
            ("security-label", "sequencer", True),
            ("security-label", "exitName", "Unknown"),
            ("batch-status", "chainId", 1100),
            ("batch-status", "batchNumber", "43"),
            ("batch-status", "status", 2),
            ("batch-status", "statusName", "Pending"),
            ("deposit-status", "sourceChainId", True),
            ("deposit-status", "nonce", "8"),
            ("deposit-status", "consumedOnL2", 1),
        ]
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "fixture.json"
            for name, field, value in changes:
                with self.subTest(case=name, field=field):
                    fixture = self.local_fixture()
                    cases = {case["name"]: case for case in fixture["n4"]["cases"]}
                    cases[name]["result"][field] = value
                    path.write_text(json.dumps(fixture), encoding="utf-8")
                    self.assertTrue(runner.validate_live_fixture(path, 1099))

    def test_live_fixture_rejects_incoherent_same_chain_queries(self) -> None:
        changes = [
            ("batch-status", {"result": None}),
            ("historical-state-root", {"result": "0x" + "3" * 64}),
            ("latest-state-root", {"result": None}),
            ("security-level", {"result": {"chainId": 1099, "level": 3, "levelName": "Validity"}}),
            ("security-label", {"result": []}),
            ("withdrawal-proof", {"params": [1099, "bad"]}),
            ("message-proof", {"params": [1099, 1]}),
            ("canonical-asset", {"result": "bad"}),
            ("bridged-asset", {"result": "0x" + "1" * 40}),
            ("deposit-status", {"params": [True, "7"]}),
            ("batch", {"name": {}}),
        ]
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "fixture.json"
            for name, update in changes:
                with self.subTest(case=name):
                    fixture = self.local_fixture()
                    cases = {case["name"]: case for case in fixture["n4"]["cases"]}
                    cases[name].update(update)
                    path.write_text(json.dumps(fixture), encoding="utf-8")
                    self.assertTrue(runner.validate_live_fixture(path, 1099))

    def test_live_fixture_allows_unrelated_heights_and_assets(self) -> None:
        fixture = self.local_fixture()
        cases = {case["name"]: case for case in fixture["n4"]["cases"]}
        cases["historical-state-root"]["params"][1] = "41"
        cases["historical-state-root"]["result"] = "0x" + "5" * 64
        cases["bridged-asset"]["params"][0] = "0x" + "1" * 40
        cases["bridged-asset"]["result"] = "0x" + "2" * 40
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "fixture.json"
            path.write_text(json.dumps(fixture), encoding="utf-8")
            self.assertEqual([], runner.validate_live_fixture(path, 1099))

    def test_live_fixture_rejects_unsupported_da_and_non_integer_chain(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "fixture.json"
            fixture = self.local_fixture()
            cases = {case["name"]: case for case in fixture["n4"]["cases"]}
            cases["security-label"]["result"].update(daMode=0, daModeName="L1")
            cases["latest-state-root"]["params"] = [1099.0]
            path.write_text(json.dumps(fixture), encoding="utf-8")
            errors = runner.validate_live_fixture(path, 1099)
            self.assertTrue(any("Validium requires" in error for error in errors))
            self.assertTrue(any("JSON integer" in error for error in errors))

    def test_live_configuration_rejects_ambiguous_chain_id(self) -> None:
        for text in ["+1099", "1_099", "01099", "0", "4294967296", "9" * 5000]:
            with self.subTest(length=len(text)):
                _, issues, _ = runner.live_configuration({"NEO_N4_CHAIN_ID": text})
                self.assertTrue(issues)

    def test_live_configuration_errors_prevent_sdk_launch(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            path, report = root / "fixture.json", root / "report.json"
            path.write_text("{}", encoding="utf-8")
            with (
                patch.dict(os.environ, self.live_environment(path)),
                patch.object(runner, "rust_suite", return_value=self.summary()) as suite,
                patch.object(runner, "append_github_summary"),
                patch("builtins.print"),
            ):
                code = runner.main(["--mode", "live", "--language", "rust", "--output", str(report)])
            self.assertEqual(1, code)
            suite.assert_not_called()
            self.assertTrue(json.loads(report.read_text(encoding="utf-8"))["configurationErrors"])

    def test_live_fixture_change_or_removal_fails_and_keeps_original_digest(self) -> None:
        original = json.dumps(self.local_fixture()).encode()
        for remove in [False, True]:
            with self.subTest(remove=remove), tempfile.TemporaryDirectory() as directory:
                path, report = Path(directory) / "fixture.json", Path(directory) / "report.json"
                path.write_bytes(original)

                def change_fixture(*_):
                    if remove:
                        path.unlink()
                    else:
                        path.write_bytes(original + b"\n")
                    return self.summary()

                with (
                    patch.dict(os.environ, self.live_environment(path)),
                    patch.object(runner, "rust_suite", side_effect=change_fixture) as suite,
                    patch.object(runner, "append_github_summary"),
                    patch("builtins.print"),
                ):
                    code = runner.main(["--mode", "live", "--language", "rust", "--output", str(report)])
                suite.assert_called_once()
                self.assertEqual(1, code)
                result = json.loads(report.read_text(encoding="utf-8"))
                self.assertEqual("failed", result["status"])
                self.assertEqual(hashlib.sha256(original).hexdigest(), result["liveFixtureSha256"])

    def test_malformed_live_fixture_fails_closed(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            path = Path(temporary_directory) / "fixture.json"
            path.write_text("{}\n", encoding="utf-8")
            errors = runner.validate_live_fixture(path, 1099)
        self.assertTrue(any("schema" in error for error in errors))
        self.assertTrue(any(error.startswith("n4") for error in errors))

    def test_missing_executable_returns_failed_completed_process(self) -> None:
        with patch.object(runner.subprocess, "run", side_effect=FileNotFoundError("missing")), patch("builtins.print"):
            completed, _ = runner.run(
                ["missing-sdk-runner"],
                cwd=runner.REPOSITORY_ROOT,
                environment=os.environ,
            )
        self.assertEqual(127, completed.returncode)
        self.assertIn("cannot execute", completed.stdout)


if __name__ == "__main__":
    unittest.main()
