#!/usr/bin/env python3
"""Static syntax gate for every tracked shell and PowerShell script.

Until this gate existed, `bash -n` covered exactly one file
(`scripts/ci/cargo-prove-locked.sh`) and no PowerShell file was parsed at all:
the other ten tracked shell scripts and all six tracked PowerShell files could
carry a syntax error that only surfaced when an operator actually ran them —
frequently against a real network, in `scripts/deploy/deploy.sh` or
`scripts/private-network/Test-PrivateNetwork.ps1`.

Both halves are fail-closed:

* an empty file list is an error, so the gate can never pass by finding nothing
  (e.g. a `git ls-files` invocation that silently stopped matching);
* a missing interpreter is an error, so the PowerShell half is never silently
  skipped on a runner that happens to lack `pwsh`.

Set `NEO_N4_POWERSHELL` to point at a specific interpreter (PowerShell 7's
`pwsh` or Windows PowerShell's `powershell`); otherwise `pwsh` is preferred and
`powershell` is the fallback. Both expose the same
`[System.Management.Automation.Language.Parser]::ParseFile` surface.
"""

from __future__ import annotations

import os
import shutil
import subprocess
import sys
from pathlib import Path


REPO_ROOT = Path(__file__).resolve().parents[2]

# Floors, not exact counts: adding a script must not require editing this gate,
# but a collapse to (near) zero must fail loudly instead of passing vacuously.
MIN_SHELL_SCRIPTS = 8
MIN_POWERSHELL_FILES = 4

# Sentinels prove the globs are hitting the intended tree rather than an empty
# or relocated subtree.
REQUIRED_SHELL = ("scripts/ci/cargo-prove-locked.sh", "scripts/deploy/deploy.sh")
REQUIRED_POWERSHELL = ("scripts/test-coverage.ps1", "scripts/ci/verify_riscv_zkvm_local.ps1")

POWERSHELL_PARSE_SCRIPT = r"""
$ErrorActionPreference = 'Stop'
$files = $env:NEO_N4_PS_FILES -split "`n" | Where-Object { $_.Trim() -ne '' }
foreach ($file in $files) {
    $tokens = $null
    $errors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($file, [ref]$tokens, [ref]$errors)
    foreach ($parseError in $errors) {
        $line = $parseError.Extent.StartLineNumber
        $message = $parseError.Message -replace "`r?`n", ' '
        Write-Output ("PSPARSE`t" + $file + "`t" + $line + "`t" + $message)
    }
}
"""


class GateError(RuntimeError):
    """Raised when the gate cannot establish a trustworthy verdict."""


def tracked_files(*patterns: str, repository: Path = REPO_ROOT) -> list[str]:
    """Every script matching `patterns` that git would consider part of the repo.

    `--cached --others --exclude-standard` rather than plain `git ls-files`: a
    script added in a working tree is checked before it is committed, so a
    syntax error cannot wait until a later PR to surface. Ignored paths (build
    output, node_modules, coverage/) stay excluded, and `--others` does not
    descend into submodules, so vendored trees never enter the gate.
    """
    completed = subprocess.run(
        [
            "git",
            "-C",
            str(repository),
            "ls-files",
            "--cached",
            "--others",
            "--exclude-standard",
            "--",
            *patterns,
        ],
        check=False,
        capture_output=True,
        text=True,
    )
    if completed.returncode != 0:
        detail = completed.stderr.strip() or completed.stdout.strip()
        raise GateError(f"git ls-files {' '.join(patterns)} failed: {detail}")
    return sorted({line for line in completed.stdout.splitlines() if line.strip()})


def resolve_powershell() -> str:
    override = os.environ.get("NEO_N4_POWERSHELL")
    if override:
        if not Path(override).is_file():
            raise GateError(f"NEO_N4_POWERSHELL does not point at a file: {override}")
        return override
    for candidate in ("pwsh", "powershell"):
        resolved = shutil.which(candidate)
        if resolved:
            return resolved
    raise GateError(
        "no PowerShell interpreter found; install pwsh or set NEO_N4_POWERSHELL"
    )


def check_shell_scripts(paths: list[str], repository: Path = REPO_ROOT) -> list[str]:
    bash = shutil.which("bash")
    if bash is None:
        raise GateError("bash is required to syntax-check shell scripts")
    failures: list[str] = []
    for relative in paths:
        completed = subprocess.run(
            [bash, "-n", str(repository / relative)],
            check=False,
            capture_output=True,
            text=True,
        )
        if completed.returncode != 0:
            detail = (completed.stderr or completed.stdout).strip()
            failures.append(f"{relative}: {detail}")
    return failures


def check_powershell_files(paths: list[str], repository: Path = REPO_ROOT) -> list[str]:
    interpreter = resolve_powershell()
    environment = os.environ.copy()
    environment["NEO_N4_PS_FILES"] = "\n".join(str(repository / p) for p in paths)
    completed = subprocess.run(
        [interpreter, "-NoProfile", "-NonInteractive", "-Command", POWERSHELL_PARSE_SCRIPT],
        check=False,
        capture_output=True,
        text=True,
        env=environment,
    )
    if completed.returncode != 0:
        detail = (completed.stderr or completed.stdout).strip()
        raise GateError(f"PowerShell parser invocation failed: {detail}")
    failures: list[str] = []
    for line in completed.stdout.splitlines():
        if not line.startswith("PSPARSE\t"):
            continue
        _, path, number, message = line.split("\t", 3)
        try:
            relative = str(Path(path).resolve().relative_to(repository.resolve())).replace(os.sep, "/")
        except ValueError:
            relative = path
        failures.append(f"{relative}:{number}: {message}")
    return failures


def require_inventory(paths: list[str], minimum: int, required: tuple[str, ...], label: str) -> None:
    if len(paths) < minimum:
        raise GateError(
            f"{label}: expected at least {minimum} tracked files, found {len(paths)}: {paths}"
        )
    missing = [name for name in required if name not in paths]
    if missing:
        raise GateError(f"{label}: expected tracked files are absent: {missing}")


def collect_failures(repository: Path = REPO_ROOT) -> tuple[list[str], list[str], list[str]]:
    """Return (shell paths, PowerShell paths, failures) for the tracked tree."""
    shell_paths = tracked_files("*.sh", repository=repository)
    powershell_paths = tracked_files("*.ps1", "*.psm1", repository=repository)
    require_inventory(shell_paths, MIN_SHELL_SCRIPTS, REQUIRED_SHELL, "shell scripts")
    require_inventory(
        powershell_paths, MIN_POWERSHELL_FILES, REQUIRED_POWERSHELL, "PowerShell files"
    )
    failures = check_shell_scripts(shell_paths, repository)
    failures += check_powershell_files(powershell_paths, repository)
    return shell_paths, powershell_paths, failures


def main() -> int:
    shell_paths, powershell_paths, failures = collect_failures()

    print(f"shell scripts checked: {len(shell_paths)}")
    print(f"PowerShell files checked: {len(powershell_paths)}")
    if failures:
        print("FAIL: script syntax errors:", file=sys.stderr)
        for failure in failures:
            print(f"  {failure}", file=sys.stderr)
        return 1
    print("OK: every tracked shell and PowerShell script parses cleanly")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
