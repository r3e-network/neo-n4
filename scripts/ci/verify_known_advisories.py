#!/usr/bin/env python3
"""Gate for the advisories cargo-audit cannot see.

`scripts/ci/known_advisories.json` records every open GitHub Dependabot alert
that the CI `rust-audit` job does not report. That job reads the RustSec
database, and RustSec has no entry for these three, so the job stays green
while GitHub reports them - one of them high severity and reachable in the
prover stack. This gate makes the register load-bearing instead of prose.

Static mode (always run in CI, no network):

* the register must parse, be non-empty and satisfy the schema, so it cannot
  pass by recording nothing;
* every entry's `package`@`version` must still be present in the lockfile it
  names, so a dependency bump that removes or renames the package fails the
  gate and forces a re-review instead of leaving a stale entry behind;
* an entry marked `not-reachable` must carry evidence, so "unreachable" is a
  claim with a citation rather than an assertion.

Live mode (`--live`) additionally queries the open alerts through `gh` and
fails when an open alert is missing from the register, or when a registered
advisory is no longer open. It needs an authenticated `gh`; it fails closed
when one is not available rather than skipping.
"""

from __future__ import annotations

import argparse
import json
import re
import shutil
import subprocess
import sys
from datetime import date
from pathlib import Path


REPO_ROOT = Path(__file__).resolve().parents[2]
DEFAULT_REGISTER = REPO_ROOT / "scripts" / "ci" / "known_advisories.json"
DEFAULT_REPOSITORY = "r3e-network/neo-n4"

SCHEMA_VERSION = 1
GHSA_PATTERN = re.compile(r"^GHSA-[a-z0-9]{4}-[a-z0-9]{4}-[a-z0-9]{4}$")
SEVERITIES = ("low", "moderate", "high", "critical")
REACHABILITY = ("not-reachable", "reachable")
STATUSES = (
    "accepted-not-reachable",
    "accepted-pending-sp1-pin-refresh",
    "accepted-pending-upstream-fix",
)
REQUIRED_FIELDS = (
    "ghsa",
    "package",
    "ecosystem",
    "manifest",
    "version",
    "severity",
    "title",
    "reachability",
    "status",
    "dependencyPath",
    "evidence",
    "impact",
    "fix",
    "mitigation",
    "reviewedOn",
)
LOCKFILE_PACKAGE = re.compile(r'^name = "([^"]+)"$', re.MULTILINE)
LOCKFILE_VERSION = re.compile(r'^version = "([^"]+)"$', re.MULTILINE)


class GateError(RuntimeError):
    """Raised when the gate cannot establish a trustworthy verdict."""


def load_register(path: Path = DEFAULT_REGISTER) -> dict:
    if not path.is_file():
        raise GateError(f"advisory register not found: {path}")
    try:
        register = json.loads(path.read_text(encoding="utf-8"))
    except json.JSONDecodeError as error:
        raise GateError(f"advisory register is not valid JSON: {error}") from error
    if not isinstance(register, dict):
        raise GateError("advisory register must be a JSON object")
    if register.get("schemaVersion") != SCHEMA_VERSION:
        raise GateError(
            f"unsupported schemaVersion {register.get('schemaVersion')!r}; expected {SCHEMA_VERSION}"
        )
    advisories = register.get("advisories")
    if not isinstance(advisories, list) or not advisories:
        raise GateError("advisory register carries no entries; a gate that records nothing is not a gate")
    return register


def lockfile_versions(path: Path) -> dict[str, set[str]]:
    """Map package name -> every version present in a Cargo.lock."""
    text = path.read_text(encoding="utf-8")
    versions: dict[str, set[str]] = {}
    for block in text.split("[[package]]")[1:]:
        name = LOCKFILE_PACKAGE.search(block)
        version = LOCKFILE_VERSION.search(block)
        if name and version:
            versions.setdefault(name.group(1), set()).add(version.group(1))
    return versions


def validate_entry(entry: object, index: int) -> list[str]:
    label = f"advisories[{index}]"
    if not isinstance(entry, dict):
        return [f"{label}: entry must be an object"]
    failures: list[str] = []
    for field in REQUIRED_FIELDS:
        if field not in entry:
            failures.append(f"{label}: missing field '{field}'")
    if failures:
        return failures

    ghsa = entry["ghsa"]
    if not isinstance(ghsa, str) or not GHSA_PATTERN.match(ghsa):
        failures.append(f"{label}: ghsa {ghsa!r} is not a GHSA identifier")
    if entry["severity"] not in SEVERITIES:
        failures.append(f"{label}: severity {entry['severity']!r} not in {SEVERITIES}")
    if entry["reachability"] not in REACHABILITY:
        failures.append(f"{label}: reachability {entry['reachability']!r} not in {REACHABILITY}")
    if entry["status"] not in STATUSES:
        failures.append(f"{label}: status {entry['status']!r} not in {STATUSES}")

    evidence = entry["evidence"]
    if not isinstance(evidence, list) or not evidence:
        failures.append(f"{label}: evidence must be a non-empty list")
    elif any(not isinstance(item, str) or not item.strip() for item in evidence):
        failures.append(f"{label}: every evidence item must be a non-empty string")
    elif entry["reachability"] == "not-reachable" and len(evidence) < 2:
        failures.append(
            f"{label}: a not-reachable claim needs at least two evidence items, "
            "one of which must be the dependency path"
        )

    for field in ("package", "ecosystem", "manifest", "version", "title", "dependencyPath", "impact", "fix", "mitigation"):
        value = entry[field]
        if not isinstance(value, str) or not value.strip():
            failures.append(f"{label}: field '{field}' must be a non-empty string")

    reviewed = entry["reviewedOn"]
    if not isinstance(reviewed, str):
        failures.append(f"{label}: reviewedOn must be a string")
    else:
        try:
            date.fromisoformat(reviewed)
        except ValueError:
            failures.append(f"{label}: reviewedOn {reviewed!r} is not an ISO date")
    return failures


def check_manifest(entry: dict, repository: Path) -> list[str]:
    manifest = repository / entry["manifest"]
    if not manifest.is_file():
        return [f"{entry['ghsa']}: manifest {entry['manifest']} does not exist"]
    if not manifest.name.endswith("Cargo.lock"):
        return []
    versions = lockfile_versions(manifest)
    present = versions.get(entry["package"])
    if present is None:
        return [
            f"{entry['ghsa']}: {entry['package']} is no longer in {entry['manifest']}; "
            "the advisory no longer applies and the entry must be re-reviewed"
        ]
    if entry["version"] not in present:
        return [
            f"{entry['ghsa']}: {entry['package']} is pinned at {sorted(present)} in "
            f"{entry['manifest']}, not {entry['version']}; re-review the entry"
        ]
    return []


def collect_failures(register: dict, repository: Path = REPO_ROOT) -> list[str]:
    failures: list[str] = []
    seen: set[str] = set()
    for index, entry in enumerate(register["advisories"]):
        failures += validate_entry(entry, index)
        if not isinstance(entry, dict):
            continue
        ghsa = entry.get("ghsa")
        if isinstance(ghsa, str):
            if ghsa in seen:
                failures.append(f"advisories[{index}]: duplicate ghsa {ghsa}")
            seen.add(ghsa)
        if all(field in entry for field in REQUIRED_FIELDS):
            failures += check_manifest(entry, repository)
    return failures


def open_alert_ids(repository: str = DEFAULT_REPOSITORY) -> list[str]:
    gh = shutil.which("gh")
    if gh is None:
        raise GateError("live mode needs the GitHub CLI (gh); none was found")
    completed = subprocess.run(
        [
            gh,
            "api",
            f"repos/{repository}/dependabot/alerts?state=open&per_page=100",
            "--paginate",
            "--jq",
            ".[].security_advisory.ghsa_id",
        ],
        check=False,
        capture_output=True,
        text=True,
    )
    if completed.returncode != 0:
        detail = (completed.stderr or completed.stdout).strip()
        raise GateError(f"gh could not list Dependabot alerts: {detail}")
    return sorted({line.strip() for line in completed.stdout.splitlines() if line.strip()})


def compare_live(registered: set[str], open_alerts: set[str]) -> tuple[list[str], list[str]]:
    missing = sorted(open_alerts - registered)
    stale = sorted(registered - open_alerts)
    return missing, stale


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--register", type=Path, default=DEFAULT_REGISTER)
    parser.add_argument("--repository-root", type=Path, default=REPO_ROOT)
    parser.add_argument("--repository", default=DEFAULT_REPOSITORY)
    parser.add_argument("--live", action="store_true", help="also check the open Dependabot alerts")
    arguments = parser.parse_args()

    register = load_register(arguments.register)
    failures = collect_failures(register, arguments.repository_root)

    registered = {entry["ghsa"] for entry in register["advisories"]}
    if arguments.live:
        missing, stale = compare_live(registered, set(open_alert_ids(arguments.repository)))
        for ghsa in missing:
            failures.append(f"{ghsa}: open Dependabot alert is not in the register")
        for ghsa in stale:
            failures.append(f"{ghsa}: registered advisory is no longer an open alert")

    print(f"advisories registered: {len(registered)}")
    for entry in register["advisories"]:
        print(f"  {entry['ghsa']} {entry['package']} {entry['version']} [{entry['severity']}] {entry['reachability']}")
    if failures:
        print("FAIL: advisory register problems:", file=sys.stderr)
        for failure in failures:
            print(f"  {failure}", file=sys.stderr)
        return 1
    print("OK: every registered advisory is well-formed and still present in its lockfile")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
