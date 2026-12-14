from __future__ import annotations

import importlib.util
import json
import subprocess
import sys
import unittest
from pathlib import Path


CI_ROOT = Path(__file__).resolve().parents[1]
REPO_ROOT = CI_ROOT.parents[1]
MODULE = REPO_ROOT / "scripts" / "CoverageNormalization.psm1"
HARNESS = CI_ROOT / "tests" / "coverage_normalization_differential.ps1"


def _load_gate():
    specification = importlib.util.spec_from_file_location(
        "verify_script_syntax", CI_ROOT / "verify_script_syntax.py"
    )
    if specification is None or specification.loader is None:
        raise RuntimeError("cannot load verify_script_syntax")
    module = importlib.util.module_from_spec(specification)
    sys.modules["verify_script_syntax"] = module
    specification.loader.exec_module(module)
    return module


gate = _load_gate()


class CoverageNormalizationDifferentialTests(unittest.TestCase):

    @classmethod
    def setUpClass(cls) -> None:
        # Reuse the gate's resolver so both halves agree on what "a PowerShell
        # interpreter" means, including the NEO_N4_POWERSHELL override.
        interpreter = gate.resolve_powershell()
        completed = subprocess.run(
            [
                interpreter,
                "-NoProfile",
                "-NonInteractive",
                "-File",
                str(HARNESS),
                "-ModulePath",
                str(MODULE),
                "-RepositoryRoot",
                str(REPO_ROOT),
            ],
            check=False,
            capture_output=True,
            text=True,
        )
        if completed.returncode != 0:
            raise AssertionError(
                f"differential harness failed ({completed.returncode}):\n"
                f"{completed.stdout}\n{completed.stderr}"
            )
        cls.payload = json.loads(completed.stdout)
        cls.normalize = {row["name"]: row for row in cls.payload["normalize"]}

    def test_module_and_harness_exist(self) -> None:
        self.assertTrue(MODULE.is_file(), f"missing module: {MODULE}")
        self.assertTrue(HARNESS.is_file(), f"missing harness: {HARNESS}")

    def test_every_equivalent_case_matches_the_pre_extraction_implementation(self) -> None:
        equivalent = [row for row in self.payload["normalize"] if row["kind"] == "equivalent"]
        self.assertGreaterEqual(len(equivalent), 12, "matrix shrank; the gate is weaker")
        for row in equivalent:
            with self.subTest(name=row["name"]):
                self.assertIsNone(row["oldError"], row["oldError"])
                self.assertIsNone(row["newError"], row["newError"])
                self.assertEqual(row["oldValue"], row["newValue"])

    def test_short_form_still_collapses_onto_the_repository_relative_path(self) -> None:
        # The round-20 regression: a report carrying "Neo.L2.Sdk/Responses.cs"
        # instead of "src/Neo.L2.Sdk/Responses.cs" used to stay unnormalised,
        # splitting one file's lines across two keys and understating coverage.
        for name, expected in (
            ("Neo.L2.Sdk/Responses.cs", "src/Neo.L2.Sdk/Responses.cs"),
            ("Neo.L2.Batch/BatchBuilder.cs", "src/Neo.L2.Batch/BatchBuilder.cs"),
        ):
            with self.subTest(name=name):
                self.assertEqual(expected, self.normalize[name]["newValue"])

    def test_absolute_and_wsl_forms_strip_to_repository_relative(self) -> None:
        for name, expected in (
            ("D:\\Git\\neo-n4\\src\\Neo.L2.Sdk\\Responses.cs", "src/Neo.L2.Sdk/Responses.cs"),
            ("D:/Git/neo-n4/src/Neo.L2.Sdk/Responses.cs", "src/Neo.L2.Sdk/Responses.cs"),
            ("d:/git/neo-n4/src/Neo.L2.Sdk/Responses.cs", "src/Neo.L2.Sdk/Responses.cs"),
            ("/mnt/d/Git/neo-n4/src/Neo.L2.Batch/BatchBuilder.cs", "src/Neo.L2.Batch/BatchBuilder.cs"),
            ("mnt/d/Git/neo-n4/tools/Neo.Stack.Cli/Program.cs", "tools/Neo.Stack.Cli/Program.cs"),
        ):
            with self.subTest(name=name):
                self.assertEqual(expected, self.normalize[name]["newValue"])

    def test_unknown_paths_are_returned_unchanged_rather_than_merged(self) -> None:
        # A unique basename match may resolve; an unknown path must stay visible
        # in the summary instead of being folded into an unrelated file.
        self.assertEqual("src/Neo.L2.Unknown/Missing.cs", self.normalize["src/Neo.L2.Unknown/Missing.cs"]["newValue"])
        self.assertEqual("Missing.cs", self.normalize["Missing.cs"]["newValue"])

    def test_empty_name_fails_closed_on_both_sides(self) -> None:
        row = self.normalize[""]
        self.assertIsNotNone(row["oldError"], "old implementation was expected to fail")
        self.assertIsNotNone(row["newError"], "module must not accept an empty filename")
        self.assertIn("empty filename", row["newError"])

    def test_whitespace_name_is_rejected_by_the_module(self) -> None:
        # Intentional divergence. The old implementation returned the whitespace
        # unchanged and the caller then skipped the class, dropping its lines
        # from the coverage denominator — a silent weakening of the gate.
        row = self.normalize["   "]
        self.assertIsNone(row["oldError"])
        self.assertEqual("   ", row["oldValue"])
        self.assertIsNotNone(row["newError"])
        self.assertIn("empty filename", row["newError"])

    def test_root_only_and_separator_only_names_are_rejected(self) -> None:
        # Two distinct situations, both now fail-closed:
        #   * "D:/Git/neo-n4/" — the old implementation stripped the prefix and
        #     returned an empty string, which the caller skipped, dropping lines
        #     from the denominator. This is a real tightening.
        #   * "/" and "///" — these normalise to empty and the old implementation
        #     already failed inside Split-Path -Leaf. The module keeps that
        #     property with a message that names the actual problem.
        row = self.normalize["D:/Git/neo-n4/"]
        self.assertIsNone(row["oldError"], row["oldError"])
        self.assertEqual("", row["oldValue"])
        self.assertIsNotNone(row["newError"])
        self.assertIn("coverage denominator", row["newError"])

        for name in ("/", "///"):
            with self.subTest(name=name):
                row = self.normalize[name]
                self.assertIsNotNone(row["oldError"], "old implementation already failed here")
                self.assertIsNotNone(row["newError"])
                self.assertIn("coverage denominator", row["newError"])

    def test_source_root_membership(self) -> None:
        roots = {row["file"]: row for row in self.payload["roots"]}
        self.assertTrue(roots["src/Neo.L2.Sdk/Responses.cs"]["actual"])
        self.assertTrue(roots["samples/executors/Sample.CounterChainExecutor/Executor.cs"]["actual"])
        self.assertFalse(roots["tools/Neo.Stack.Cli/Program.cs"]["actual"])
        # A prefix match must not treat "srcfoo/" as living under "src/".
        self.assertFalse(roots["srcfoo/Bar.cs"]["actual"])
        self.assertFalse(roots["src"]["actual"])
        for row in self.payload["roots"]:
            with self.subTest(file=row["file"]):
                self.assertEqual(row["expected"], row["actual"])

    def test_prefixes_are_derived_from_the_repository_root(self) -> None:
        prefixes = {row["root"]: row["prefixes"] for row in self.payload["prefixes"]}
        self.assertEqual(
            ["D:/Git/neo-n4/", "mnt/d/Git/neo-n4/"], prefixes["D:\\Git\\neo-n4"]
        )
        self.assertEqual(
            ["D:/Git/neo-n4/", "mnt/d/Git/neo-n4/"], prefixes["D:/Git/neo-n4"]
        )
        # A Linux checkout must not inherit this machine's hardcoded prefixes.
        self.assertEqual(
            ["home/runner/work/neo-n4/neo-n4/"],
            prefixes["/home/runner/work/neo-n4/neo-n4"],
        )

    def test_coverage_script_imports_the_module_instead_of_redefining(self) -> None:
        script = (REPO_ROOT / "scripts" / "test-coverage.ps1").read_text(encoding="utf-8")
        self.assertIn("CoverageNormalization.psm1", script)
        self.assertNotIn("function Normalize-CoverageFile", script)
        self.assertNotIn("function Test-InSourceRoots", script)
        # The hardcoded machine paths must be gone from the gate script.
        self.assertNotIn('"mnt/d/Git/neo-n4/"', script)
        self.assertNotIn('"D:/Git/neo-n4/"', script)

    def test_coverage_script_cannot_silently_skip_a_class(self) -> None:
        # The old loop body skipped a class whose filename normalised to nothing,
        # dropping its lines from the denominator. The module now throws on every
        # such input, so the skip must be gone rather than left as a back door.
        script = (REPO_ROOT / "scripts" / "test-coverage.ps1").read_text(encoding="utf-8")
        self.assertNotIn("IsNullOrWhiteSpace($filename)) { continue }", script)


if __name__ == "__main__":
    unittest.main()
