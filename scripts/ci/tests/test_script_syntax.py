from __future__ import annotations

import importlib.util
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


CI_ROOT = Path(__file__).resolve().parents[1]
REPO_ROOT = CI_ROOT.parents[1]


def load_module(name: str):
    specification = importlib.util.spec_from_file_location(name, CI_ROOT / f"{name}.py")
    if specification is None or specification.loader is None:
        raise RuntimeError(f"cannot load {name}")
    module = importlib.util.module_from_spec(specification)
    sys.modules[name] = module
    specification.loader.exec_module(module)
    return module


gate = load_module("verify_script_syntax")


class TrackedInventoryTests(unittest.TestCase):

    def test_repository_inventory_meets_the_declared_floors(self) -> None:
        shell_paths = gate.tracked_files("*.sh")
        powershell_paths = gate.tracked_files("*.ps1", "*.psm1")

        self.assertGreaterEqual(len(shell_paths), gate.MIN_SHELL_SCRIPTS)
        self.assertGreaterEqual(len(powershell_paths), gate.MIN_POWERSHELL_FILES)
        for required in gate.REQUIRED_SHELL:
            self.assertIn(required, shell_paths)
        for required in gate.REQUIRED_POWERSHELL:
            self.assertIn(required, powershell_paths)

    def test_inventory_never_includes_submodule_content(self) -> None:
        # `git ls-files` in the superproject lists gitlinks, not submodule file
        # contents. Asserting it explicitly keeps a future `--recurse-submodules`
        # or path-pattern change from silently pulling vendored trees (whose
        # scripts we neither own nor want to gate) into this check.
        for relative in gate.tracked_files("*.sh", "*.ps1", "*.psm1"):
            self.assertFalse(
                relative.startswith("external/"),
                f"vendored script leaked into the gate: {relative}",
            )

    def test_inventory_includes_uncommitted_scripts(self) -> None:
        # A script added in a working tree must be checked before it is
        # committed, otherwise a syntax error waits for a later PR to surface.
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            subprocess.run(["git", "init", "-q", str(root)], check=True)
            (root / "committed.sh").write_text("echo hi\n", encoding="utf-8")
            subprocess.run(["git", "-C", str(root), "add", "committed.sh"], check=True)
            (root / "uncommitted.sh").write_text("echo hi\n", encoding="utf-8")
            (root / "ignored.sh").write_text("echo hi\n", encoding="utf-8")
            (root / ".gitignore").write_text("ignored.sh\n", encoding="utf-8")

            found = gate.tracked_files("*.sh", repository=root)

            self.assertIn("committed.sh", found)
            self.assertIn("uncommitted.sh", found)
            self.assertNotIn("ignored.sh", found)

    def test_empty_inventory_is_rejected(self) -> None:
        with self.assertRaises(gate.GateError):
            gate.require_inventory([], gate.MIN_SHELL_SCRIPTS, gate.REQUIRED_SHELL, "shell")

    def test_missing_sentinel_is_rejected(self) -> None:
        filler = [f"filler-{index}.sh" for index in range(gate.MIN_SHELL_SCRIPTS)]
        with self.assertRaises(gate.GateError) as raised:
            gate.require_inventory(filler, gate.MIN_SHELL_SCRIPTS, gate.REQUIRED_SHELL, "shell")
        self.assertIn("scripts/ci/cargo-prove-locked.sh", str(raised.exception))

    def test_below_floor_inventory_is_rejected(self) -> None:
        with self.assertRaises(gate.GateError) as raised:
            gate.require_inventory(
                list(gate.REQUIRED_SHELL), gate.MIN_SHELL_SCRIPTS, gate.REQUIRED_SHELL, "shell"
            )
        self.assertIn("expected at least", str(raised.exception))


class ShellSyntaxTests(unittest.TestCase):

    def setUp(self) -> None:
        if shutil.which("bash") is None:
            self.skipTest("bash is required to exercise the shell half of the gate")

    def test_clean_script_passes_and_broken_script_fails(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            (root / "ok.sh").write_text("echo hi\n", encoding="utf-8")
            (root / "bad.sh").write_text("if [ 1 = 1 ]; then\n", encoding="utf-8")

            failures = gate.check_shell_scripts(["ok.sh", "bad.sh"], root)

            self.assertEqual(1, len(failures), failures)
            self.assertIn("bad.sh", failures[0])
            self.assertNotIn("ok.sh", failures[0])


class PowerShellSyntaxTests(unittest.TestCase):

    def setUp(self) -> None:
        # Fail rather than skip: a gate half that silently does nothing on a
        # runner is exactly the defect this gate exists to remove.
        gate.resolve_powershell()

    def test_clean_file_passes_and_broken_files_fail(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            (root / "ok.ps1").write_text('Write-Host "hi"\n', encoding="utf-8")
            (root / "bad.ps1").write_text("function Broken( {\n", encoding="utf-8")
            (root / "bad.psm1").write_text("function AlsoBroken( {\n", encoding="utf-8")

            failures = gate.check_powershell_files(["ok.ps1", "bad.ps1", "bad.psm1"], root)

            self.assertEqual(2, len(failures), failures)
            reported = " ".join(failures)
            self.assertIn("bad.ps1", reported)
            self.assertIn("bad.psm1", reported)
            self.assertNotIn("ok.ps1", reported)

    def test_parse_failure_is_reported_with_a_line_number(self) -> None:
        with tempfile.TemporaryDirectory() as temporary_directory:
            root = Path(temporary_directory)
            (root / "bad.ps1").write_text(
                'Write-Host "ok"\nfunction Broken( {\n', encoding="utf-8"
            )

            failures = gate.check_powershell_files(["bad.ps1"], root)

            self.assertEqual(1, len(failures), failures)
            self.assertIn("bad.ps1:2:", failures[0])

    def test_missing_interpreter_override_is_rejected(self) -> None:
        previous = os.environ.get("NEO_N4_POWERSHELL")
        os.environ["NEO_N4_POWERSHELL"] = str(Path(tempfile.gettempdir()) / "no-such-pwsh")
        try:
            with self.assertRaises(gate.GateError):
                gate.resolve_powershell()
        finally:
            if previous is None:
                os.environ.pop("NEO_N4_POWERSHELL", None)
            else:
                os.environ["NEO_N4_POWERSHELL"] = previous


class EndToEndGateTests(unittest.TestCase):

    def test_repository_passes_the_gate(self) -> None:
        shell_paths, powershell_paths, failures = gate.collect_failures()

        self.assertEqual([], failures)
        self.assertGreaterEqual(len(shell_paths), gate.MIN_SHELL_SCRIPTS)
        self.assertGreaterEqual(len(powershell_paths), gate.MIN_POWERSHELL_FILES)

    def test_gate_script_runs_as_a_command(self) -> None:
        completed = subprocess.run(
            [sys.executable, str(CI_ROOT / "verify_script_syntax.py")],
            check=False,
            capture_output=True,
            text=True,
            cwd=str(REPO_ROOT),
        )
        self.assertEqual(0, completed.returncode, completed.stderr)
        self.assertIn("OK: every tracked shell and PowerShell script parses cleanly", completed.stdout)


if __name__ == "__main__":
    unittest.main()
