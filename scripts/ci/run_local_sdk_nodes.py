#!/usr/bin/env python3
"""Run the four SDKs against isolated N3/N4 NeoSystem instances with seeded RPC data."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import socket
import subprocess
import sys
import tempfile
import time
import urllib.request
import zipfile
from contextlib import contextmanager
from pathlib import Path
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[2]
# L1 and L2 must use different builds of Neo. Keep the L2 submodule checkout intact.
N3_CORE = "0ac9442edfa022411b7e7d94d49f015f48f7eb2c"
N3_VM = "6dee5238d65f79def3cea5d60f7276c38ab2a059"
N3_RPC = "d1584fe074763d7da04a823ea1f8fc183afc3b26"


GENESIS = {
    "n3": "0x6d7630faf5013be1e660178b351fb62e46ecd6325ca4569925a28fdae357971d",
    "n4": "0x6063c7bc4de170180d1ac8051145df180dd5f20f432039d09e6ea0a5b9047ee7",
}


def export(source: Path, revision: str, destination: Path, *paths: str) -> None:
    destination.mkdir(parents=True, exist_ok=True)
    archive = destination / "snapshot.zip"
    if not source.is_dir():
        raise ValueError(f"Git checkout does not exist: {source}")
    try:
        subprocess.run(["git", "-C", str(source), "archive", "--format=zip",
                        "-o", str(archive), revision, *paths], check=True)
    except subprocess.CalledProcessError as exc:
        raise ValueError(f"Cannot export {revision} from {source}. Check the repository and clone depth.") from exc
    with zipfile.ZipFile(archive) as content:
        content.extractall(destination)
    archive.unlink()


def prepare_n3(work: Path, vm: Path, node: Path) -> Path:
    export(ROOT / "external/neo", N3_CORE, work, "src")
    export(vm, N3_VM, work / "vm", "src/Neo.VM")
    export(node, N3_RPC, work / "node", "plugins/RpcServer")
    # The old CI package is no longer available. Use the last 3.9.3 source
    # before the reference-counter API changed. Only edit temporary project files.
    core = work / "src/Neo/Neo.csproj"
    source = core.read_text(encoding="utf-8-sig")
    reference = '<PackageReference Include="Neo.VM" Version="3.9.3-CI00366" />'
    if source.count(reference) != 1:
        raise ValueError("unexpected Neo.VM dependency in the pinned N3 project")
    core.write_text(source.replace(reference, '<ProjectReference Include="../../vm/src/Neo.VM/Neo.VM.csproj" />'),
                    encoding="utf-8")
    (work / "node/plugins/Directory.Build.props").write_text("""
<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <RootNamespace>Neo.Plugins.RpcServer</RootNamespace>
  </PropertyGroup>
  <ItemGroup><ProjectReference Include="$(MSBuildThisFileDirectory)../../src/Neo/Neo.csproj" /></ItemGroup>
</Project>
""", encoding="utf-8")
    return work / "node/plugins/RpcServer/RpcServer.csproj"


def build(folder: Path, reference: Path, layer: str) -> Path:
    folder.mkdir()
    project = folder / "Node.csproj"
    host = Path(__file__).with_name("sdk_nodes") / "Program.cs"
    project.write_text(f"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <DefineConstants>{layer}</DefineConstants>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="{escape(str(host))}" />
    <ProjectReference Include="{escape(str(reference))}" />
  </ItemGroup>
</Project>
""", encoding="utf-8")
    command = ["dotnet", "build", str(project), "-c", "Release", "-m:3", "-p:NuGetAudit=false"]
    if layer == "N3":
        command.append("-p:NoWarn=CS1591")
    subprocess.run(command, cwd=folder, check=True)
    return folder / "bin/Release/net10.0/Node.dll"


@contextmanager
def serve(host: Path):
    with socket.socket() as reservation:
        reservation.bind(("127.0.0.1", 0))
        port = reservation.getsockname()[1]
    log = host.parent / "node.log"
    with log.open("wb") as output:
        process = subprocess.Popen(["dotnet", str(host), str(port)], cwd=host.parent,
                                   stdin=subprocess.PIPE, stdout=output, stderr=subprocess.STDOUT)
        try:
            deadline = time.monotonic() + 45
            while process.poll() is None and time.monotonic() < deadline:
                match = re.search(r"SDK_READY (0x[a-fA-F0-9]{64})", log.read_text(encoding="utf-8", errors="replace"))
                if match:
                    yield f"http://127.0.0.1:{port}/", match[1]
                    return
                time.sleep(0.1)
            raise RuntimeError(f"{host} failed to start\n{log.read_text(encoding='utf-8', errors='replace')[-3000:]}")
        finally:
            process.stdin.close()
            try:
                process.wait(timeout=10)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()


def check_commitment_statuses(url: str) -> list[dict]:
    """Check the seeded N4 lifecycle over HTTP, independent of the SDK implementations."""
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))

    def call(method: str, params: list, *, invalid: bool = False):
        body = json.dumps({"jsonrpc": "2.0", "method": method, "params": params, "id": 1}).encode()
        request = urllib.request.Request(url, data=body, headers={"Content-Type": "application/json"})
        with opener.open(request, timeout=10) as response:
            reply = json.load(response)
        if not isinstance(reply, dict) or reply.get("jsonrpc") != "2.0" or reply.get("id") != 1:
            raise ValueError(f"invalid JSON-RPC envelope for {method}{params}")
        if invalid:
            if "result" in reply or not isinstance(reply.get("error"), dict) or reply["error"].get("code") != -32602:
                raise ValueError(f"expected InvalidParams for {method}{params}, got {reply}")
            return None
        if "error" in reply or "result" not in reply:
            raise ValueError(f"expected result for {method}{params}, got {reply}")
        return reply["result"]

    rows = []
    for number, status, name in (
        ("42", 3, "Finalized"), ("43", 2, "Challengeable"), ("44", 1, "Pending"),
        ("45", 4, "Reverted"), ("46", 0, "Unknown"),
    ):
        params = [1099, number]
        batch = call("getl2batch", params)
        root = call("getl2stateroot", params)
        digest = None
        if status in (1, 2, 3):
            if (not isinstance(batch, dict) or batch.get("chainId") != 1099 or batch.get("batchNumber") != number
                    or root is None or root != batch.get("postStateRoot") or not isinstance(batch.get("encoded"), str)):
                raise ValueError(f"inconsistent active batch {number}")
            encoded = bytes.fromhex(batch["encoded"])
            digest = "0x" + hashlib.sha256(hashlib.sha256(encoded).digest()).digest()[::-1].hex()
        elif batch is not None or root is not None:
            raise ValueError(f"{name} batch {number} unexpectedly exposes a batch or state root")
        legacy = {"chainId": 1099, "batchNumber": number, "status": status, "statusName": name}
        exact = dict(legacy, commitmentHash=digest)
        for suffix, expected in (([], legacy), ([False], legacy), ([True], exact)):
            result = call("getl2batchstatus", params + suffix)
            if result != expected or type(result["status"]) is not int:
                raise ValueError(f"unexpected status for {params + suffix}: expected {expected}, got {result}")
        rows.append(exact)

    for suffix in ([None], [1], ["true"], [True, False]):
        call("getl2batchstatus", [1099, "42", *suffix], invalid=True)
    return rows


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--neo-vm", required=True, type=Path, help="local neo-vm Git checkout")
    parser.add_argument("--neo-node", required=True, type=Path, help="local neo-node Git checkout")
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--solution", action="store_true", help="also run the .NET solution with both nodes")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="n4-sdk-") as scratch:
        work = Path(scratch)
        source = prepare_n3(work / "core", args.neo_vm, args.neo_node)
        n3 = build(work / "n3", source, "N3")
        n4 = build(work / "n4", ROOT / "src/Neo.Plugins.L2Rpc/Neo.Plugins.L2Rpc.csproj", "N4")
        with serve(n3) as (url3, genesis3), serve(n4) as (url4, genesis4):
            fixture = json.loads((ROOT / "sdk/conformance/live-fixture.example.json").read_text(encoding="utf-8"))
            if {"n3": genesis3, "n4": genesis4} != GENESIS:
                raise ValueError("unexpected local genesis hash, check node settings and core revisions")
            for layer, digest in GENESIS.items():
                fixture[layer]["genesisHash"] = digest
            path = work / "fixture.json"
            path.write_text(json.dumps(fixture), encoding="utf-8")
            env = dict(os.environ, NEO_SDK_LIVE="1", NEO_N3_RPC_URL=url3, NEO_N4_RPC_URL=url4,
                       NEO_N4_CHAIN_ID="1099", NEO_SDK_LIVE_FIXTURE=str(path))
            env.pop("GITHUB_STEP_SUMMARY", None)
            statuses = check_commitment_statuses(url4)
            matrix = work / "matrix.json"
            result = subprocess.run([sys.executable, "scripts/ci/run_sdk_conformance.py", "--mode", "live",
                                     "--require-live", "--require-all-languages", "--output", str(matrix)],
                                    cwd=ROOT, env=env)
            report = {
                "schema": "neo-n4-sdk-local-nodes/v1",
                "scope": "Local HTTP interoperability only, using isolated nodes with seeded RPC data.",
                "n3": {"core": N3_CORE, "vm": N3_VM, "rpc": N3_RPC, "genesisHash": genesis3},
                "n4": {"core": subprocess.check_output(["git", "rev-parse", "HEAD"],
                                                      cwd=ROOT / "external/neo", text=True).strip(),
                       "genesisHash": genesis4},
                "localCommitmentStatuses": statuses,
                "matrix": json.loads(matrix.read_text(encoding="utf-8")),
            }
            if result.returncode == 0 and args.solution:
                result = subprocess.run(["dotnet", "test", "Neo.L2.sln", "-m:3", "-p:NuGetAudit=false"],
                                        cwd=ROOT, env=env)
                report["solutionExitCode"] = result.returncode
            args.output.parent.mkdir(parents=True, exist_ok=True)
            args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
            return result.returncode


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (OSError, RuntimeError, ValueError, subprocess.CalledProcessError) as error:
        print(f"Local SDK run failed: {error}", file=sys.stderr)
        raise SystemExit(1) from None
