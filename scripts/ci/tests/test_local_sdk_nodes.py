from __future__ import annotations

import importlib.util
import io
import json
import unittest
from pathlib import Path
from unittest.mock import patch

SCRIPT = Path(__file__).resolve().parents[1] / "run_local_sdk_nodes.py"
SPEC = importlib.util.spec_from_file_location("run_local_sdk_nodes", SCRIPT)
if SPEC is None or SPEC.loader is None:
    raise RuntimeError(f"cannot load {SCRIPT}")
nodes = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(nodes)


ZERO_BYTE_HASH = "9a538906e6466ebd2617d321f71bc94e56056ce213d366773699e28158e00614"


class LocalSdkNodesTests(unittest.TestCase):
    def run_probe(self, mutate):
        def respond(request, timeout):
            body = json.loads(request.data)
            chain, number, *flags = body["params"]
            status = {"42": 3, "43": 2, "44": 1, "45": 4, "46": 0}[number]
            active = status in (1, 2, 3)
            reply = {"jsonrpc": "2.0", "id": 1}
            if body["method"] == "getl2batch":
                reply["result"] = ({"chainId": chain, "batchNumber": number, "encoded": "00",
                                    "postStateRoot": "root"} if active else None)
            elif body["method"] == "getl2stateroot":
                reply["result"] = "root" if active else None
            elif flags and (len(flags) != 1 or type(flags[0]) is not bool):
                reply["error"] = {"code": -32602}
            else:
                reply["result"] = {
                    "chainId": chain, "batchNumber": number, "status": status,
                    "statusName": ("Unknown", "Pending", "Challengeable", "Finalized", "Reverted")[status],
                }
                if flags and flags[0]:
                    reply["result"]["commitmentHash"] = (
                        "0x" + ZERO_BYTE_HASH if active else None
                    )
            mutate(body, reply)
            return io.BytesIO(json.dumps(reply).encode())

        with patch.object(nodes.urllib.request, "build_opener") as factory:
            factory.return_value.open.side_effect = respond
            return nodes.check_commitment_statuses("http://127.0.0.1/")

    def test_probe_checks_each_lifecycle_status(self):
        rows = self.run_probe(lambda body, reply: None)
        self.assertEqual([3, 2, 1, 4, 0], [row["status"] for row in rows])

    def test_probe_rejects_drift(self):
        for params, change in (
            (["42"], lambda r: r["result"].update(commitmentHash=None)),
            (["43", False], lambda r: r["result"].update(commitmentHash=None)),
            (["44", True], lambda r: r["result"].update(commitmentHash="0x" + "0" * 64)),
            (["45", True], lambda r: r["result"].pop("commitmentHash")),
            (["46", True], lambda r: r["result"].update(commitmentHash="0x" + "0" * 64)),
            (["42", None], lambda r: r["error"].update(code=-2147024809)),
        ):
            def mutate(body, reply):
                if body["method"] == "getl2batchstatus" and body["params"][1:] == params:
                    change(reply)

            with self.subTest(params=params), self.assertRaises(ValueError):
                self.run_probe(mutate)
