"""Typed Python client for the Neo Elastic Network L2 RPC surface.

The module mirrors the C#, TypeScript, and Rust SDKs, including the latest-batch
extension, the four-way error taxonomy and the chain-id cross-checks.
It intentionally uses only Python's standard library so operators can run it in
deployment scripts without vendoring a dependency stack.
"""

from __future__ import annotations

from dataclasses import dataclass
from enum import IntEnum
from importlib.metadata import PackageNotFoundError, version
import hashlib
import itertools
import json
import math
import re
import threading
import time
from typing import Any, Callable, Mapping
import urllib.error
import urllib.parse
import urllib.request

JsonObject = dict[str, Any]
Transport = Callable[[JsonObject], Mapping[str, Any]]

_U8_MAX = 0xFF
_U32_MAX = (1 << 32) - 1
_U64_MAX = (1 << 64) - 1
_HEX_RE = re.compile(r"^[0-9a-fA-F]*$")
_MAX_RESPONSE_BYTES = 16 * 1024 * 1024
_SOURCE_VERSION = "1.1.0"

try:
    __version__ = version("neo-n4-sdk")
except PackageNotFoundError:
    __version__ = _SOURCE_VERSION


class SecurityLevel(IntEnum):
    """doc.md §16.2 security-level dimension."""

    SIDECHAIN = 0
    SETTLED = 1
    OPTIMISTIC = 2
    VALIDITY = 3
    VALIDIUM = 4


class DAMode(IntEnum):
    """doc.md §16.2 data-availability dimension."""

    L1 = 0
    NEOFS = 1
    EXTERNAL = 2
    DAC = 3
    LOCAL = 255


class SequencerModel(IntEnum):
    """doc.md §16.2 sequencer-governance dimension."""

    CENTRALIZED = 0
    DBFT_COMMITTEE = 1
    DECENTRALIZED = 2


class ExitModel(IntEnum):
    """doc.md §16.2 withdrawal/exit dimension."""

    PERMISSIONLESS = 0
    DELAYED = 1
    OPERATOR_ASSISTED = 2


class ProofType(IntEnum):
    """Batch proof type returned by getl2batch."""

    NONE = 0
    MULTISIG = 1
    OPTIMISTIC = 2
    ZK = 3


class BatchStatus(IntEnum):
    """Batch lifecycle status returned by getl2batchstatus."""

    UNKNOWN = 0
    PENDING = 1
    CHALLENGEABLE = 2
    FINALIZED = 3
    REVERTED = 4


@dataclass(frozen=True)
class L2BatchView:
    chain_id: int
    batch_number: int
    first_block: int
    last_block: int
    pre_state_root: str
    post_state_root: str
    tx_root: str
    receipt_root: str
    withdrawal_root: str
    l2_to_l1_message_root: str
    l2_to_l2_message_root: str
    da_commitment: str
    public_input_hash: str
    proof_type: ProofType | int
    proof: str
    encoded: str


@dataclass(frozen=True)
class BatchStatusResponse:
    chain_id: int
    batch_number: int
    status: BatchStatus | int
    status_name: str


@dataclass(frozen=True)
class DepositStatusResponse:
    source_chain_id: int
    nonce: int
    consumed_on_l2: bool
    included_in_batch: int | None


@dataclass(frozen=True)
class SecurityLevelResponse:
    chain_id: int
    level: SecurityLevel | int


@dataclass(frozen=True)
class SecurityLabelResponse:
    chain_id: int
    security_level: SecurityLevel | int
    da_mode: DAMode | int
    gateway_enabled: bool
    sequencer: SequencerModel | int
    exit: ExitModel | int
    execution_profile: str | None = None


class L2RpcError(Exception):
    """Base class for all Neo N4 L2 RPC client errors."""

    def __init__(self, method: str, message: str) -> None:
        self.method = method
        super().__init__(f"{method}: {message}")


class L2RpcTransportError(L2RpcError):
    """HTTP-layer failure such as timeout, connection refused, or non-2xx."""


class L2RpcProtocolError(L2RpcError):
    """JSON-RPC envelope, parse, or response-shape failure."""


class _NoRedirectHandler(urllib.request.HTTPRedirectHandler):
    def redirect_request(
        self,
        req: urllib.request.Request,
        fp: Any,
        code: int,
        msg: str,
        headers: Any,
        newurl: str,
    ) -> None:
        return None


_NO_REDIRECT_OPENER = urllib.request.build_opener(_NoRedirectHandler())


class L2RpcServerError(L2RpcError):
    """JSON-RPC server-side error carrying the integer error code."""

    def __init__(self, method: str, code: int, message: str, data: Any = None) -> None:
        self.code = code
        self.data = data
        detail = f"{message} - {data}" if data is not None else message
        super().__init__(method, f"server error {code}: {detail}")


class L2RpcMismatchedChainIdError(L2RpcError):
    """A chain id different from the client configuration.

    The server returned it, or the value named by ``subject`` carries it.
    """

    def __init__(self, method: str, expected: int, got: int, subject: str | None = None) -> None:
        self.expected = expected
        self.got = got
        detail = f"chainId {got}, expected {expected}"
        super().__init__(method, f"server returned {detail}" if subject is None else f"{subject} has {detail}")


class L2RpcClient:
    """Production JSON-RPC client for a Neo Elastic Network L2 node."""

    def __init__(
        self,
        endpoint: str,
        chain_id: int,
        *,
        transport: Transport | None = None,
        timeout: float = 30.0,
        headers: Mapping[str, str] | None = None,
    ) -> None:
        parsed = urllib.parse.urlparse(endpoint)
        if parsed.scheme not in {"http", "https"} or not parsed.netloc or not parsed.hostname:
            raise L2RpcProtocolError("<ctor>", "endpoint URL must be absolute http(s)")
        if parsed.username is not None or parsed.password is not None:
            raise L2RpcProtocolError("<ctor>", "endpoint URL must not contain userinfo credentials")
        if isinstance(timeout, bool) or not isinstance(timeout, (int, float)) or not math.isfinite(timeout) or timeout <= 0:
            raise L2RpcProtocolError("<ctor>", "timeout must be a positive finite number")
        self.chain_id = _require_uint(chain_id, "chain_id", _U32_MAX)
        if self.chain_id == 0:
            raise L2RpcProtocolError("<ctor>", "chainId 0 is reserved for L1")
        self.endpoint = endpoint
        self._transport = transport
        self._timeout = timeout
        self._headers: dict[str, str] = {}
        if headers is not None:
            for k, v in headers.items():
                if not isinstance(k, str) or not k.strip() or not isinstance(v, str):
                    raise L2RpcProtocolError("<ctor>", "headers must map non-empty string keys to string values")
                self._headers[k] = v
        self._id_lock = threading.Lock()
        self._id_counter = itertools.count(1)

    def get_batch(self, batch_number: int) -> L2BatchView | None:
        result = self._call("getl2batch", [self.chain_id, _u64_wire(batch_number, "batch_number")])
        if result is None:
            return None
        obj = _require_mapping(result, "getl2batch")
        self._assert_chain_id(obj, "getl2batch")
        batch = _parse_batch_view(obj, "getl2batch")
        if batch.batch_number != batch_number:
            raise L2RpcProtocolError(
                "getl2batch",
                f"response batchNumber {batch.batch_number} does not match request {batch_number}",
            )
        _validate_commitment(batch)
        return batch

    def get_batch_status(self, batch_number: int) -> BatchStatusResponse:
        return self._get_batch_status(batch_number, self._timeout)

    def _get_batch_status(
        self, batch_number: int, timeout: float, expected_hash: str | None = None,
    ) -> BatchStatusResponse:
        params: list[Any] = [self.chain_id, _u64_wire(batch_number, "batch_number")]
        if expected_hash is not None:
            params.append(True)
        result = self._call("getl2batchstatus", params, timeout=timeout)
        obj = _require_mapping(result, "getl2batchstatus")
        self._assert_chain_id(obj, "getl2batchstatus")
        status = _enum_field(BatchStatus, obj, "status", "getl2batchstatus")
        status_name = status.name.capitalize()
        if "statusName" in obj and obj["statusName"] != status_name:
            raise L2RpcProtocolError(
                "getl2batchstatus", f"statusName does not match status {status.value} ({status_name})"
            )
        response = BatchStatusResponse(
            chain_id=_int_field(obj, "chainId", "getl2batchstatus"),
            batch_number=_u64_field(obj, "batchNumber", "getl2batchstatus"),
            status=status,
            status_name=status_name,
        )
        if response.batch_number != batch_number:
            raise L2RpcProtocolError(
                "getl2batchstatus",
                f"response batchNumber {response.batch_number} does not match request {batch_number}",
            )
        if expected_hash is not None:
            if "commitmentHash" not in obj:
                raise L2RpcProtocolError("getl2batchstatus", "missing commitmentHash for exact finality")
            digest = obj["commitmentHash"]
            if status in (BatchStatus.UNKNOWN, BatchStatus.REVERTED):
                matches = digest is None
            else:
                matches = isinstance(digest, str) and digest.lower() == expected_hash
            if not matches:
                raise L2RpcProtocolError("getl2batchstatus", f"commitmentHash mismatch for batch {batch_number}")
        return response

    def get_latest_state_root(self) -> str:
        result = self._call("getl2stateroot", [self.chain_id])
        if not isinstance(result, str):
            raise L2RpcProtocolError("getl2stateroot", "expected string")
        return result

    def get_state_root_at(self, batch_number: int) -> str | None:
        result = self._call("getl2stateroot", [self.chain_id, _u64_wire(batch_number, "batch_number")])
        if result is None:
            return None
        if not isinstance(result, str):
            raise L2RpcProtocolError("getl2stateroot", "expected string")
        return result

    def get_withdrawal_proof(self, leaf: str) -> bytes | None:
        return self._get_optional_hex("getl2withdrawalproof", [self.chain_id, leaf])

    def get_message_proof(self, message_hash: str) -> bytes | None:
        return self._get_optional_hex("getl2messageproof", [self.chain_id, message_hash])

    def get_deposit_status(self, source_chain_id: int, nonce: int) -> DepositStatusResponse | None:
        source = _require_uint(source_chain_id, "source_chain_id", _U32_MAX)
        result = self._call("getl1depositstatus", [source, _u64_wire(nonce, "nonce")])
        if result is None:
            return None
        obj = _require_mapping(result, "getl1depositstatus")
        got = _int_field(obj, "sourceChainId", "getl1depositstatus")
        if got != source:
            raise L2RpcMismatchedChainIdError("getl1depositstatus", source, got)
        included = obj.get("includedInBatch")
        response = DepositStatusResponse(
            source_chain_id=got,
            nonce=_u64_field(obj, "nonce", "getl1depositstatus"),
            consumed_on_l2=_bool_field(obj, "consumedOnL2", "getl1depositstatus"),
            included_in_batch=(
                None
                if included is None
                else _parse_u64(included, "getl1depositstatus", "includedInBatch")
            ),
        )
        if response.nonce != nonce:
            raise L2RpcProtocolError(
                "getl1depositstatus",
                f"response nonce {response.nonce} does not match request {nonce}",
            )
        return response

    def get_latest_batch_number(self) -> int | None:
        result = self._call("getlatestbatchnumber", [self.chain_id])
        obj = _require_mapping(result, "getlatestbatchnumber")
        self._assert_chain_id(obj, "getlatestbatchnumber")
        if "latestBatchNumber" not in obj:
            raise L2RpcProtocolError("getlatestbatchnumber", "missing latestBatchNumber")
        raw = obj["latestBatchNumber"]
        if raw is None:
            return None
        return _parse_u64(raw, "getlatestbatchnumber", "latestBatchNumber")

    def wait_for_batch_finality(
        self,
        batch_number: int,
        *,
        timeout_seconds: float = 120.0,
        poll_interval_seconds: float = 0.5,
    ) -> BatchStatusResponse:
        return self._wait_for_finality(batch_number, timeout_seconds, poll_interval_seconds, None)

    def wait_for_commitment_finality(
        self,
        expected: L2BatchView,
        *,
        timeout_seconds: float = 120.0,
        poll_interval_seconds: float = 0.5,
    ) -> BatchStatusResponse:
        """Wait for the exact encoded batch, including its proof (doc.md §14.1)."""
        digest = self._commitment_hash(expected)
        return self._wait_for_finality(expected.batch_number, timeout_seconds, poll_interval_seconds, digest)

    def get_commitment_status(self, expected: L2BatchView) -> BatchStatusResponse:
        """Check status and commitment identity using one RPC request."""
        return self._get_batch_status(expected.batch_number, self._timeout, self._commitment_hash(expected))

    def _commitment_hash(self, expected: L2BatchView) -> str:
        if expected.chain_id != self.chain_id:
            raise L2RpcMismatchedChainIdError("getl2batch", self.chain_id, expected.chain_id, "batch")
        _validate_commitment(expected)
        encoded = re.sub(r"^0[xX]", "", expected.encoded)
        if len(encoded) % 2 or not re.fullmatch(r"[0-9a-fA-F]+", encoded):
            raise L2RpcProtocolError("getl2batch", "invalid encoded commitment")
        first = hashlib.sha256(bytes.fromhex(encoded)).digest()
        return "0x" + hashlib.sha256(first).digest()[::-1].hex()

    def _wait_for_finality(
        self, batch_number: int, timeout_seconds: float, poll_interval_seconds: float, expected_hash: str | None,
    ) -> BatchStatusResponse:
        if (
            isinstance(timeout_seconds, bool)
            or not isinstance(timeout_seconds, (int, float))
            or not math.isfinite(timeout_seconds)
            or timeout_seconds <= 0
        ):
            raise ValueError("timeout_seconds must be a positive finite number")
        if (
            isinstance(poll_interval_seconds, bool)
            or not isinstance(poll_interval_seconds, (int, float))
            or not math.isfinite(poll_interval_seconds)
            or poll_interval_seconds <= 0
        ):
            raise ValueError("poll_interval_seconds must be a positive finite number")

        deadline = time.monotonic() + timeout_seconds
        last_status = "no response"

        def expired() -> TimeoutError:
            return TimeoutError(
                f"batch {batch_number} did not reach Finalized within {timeout_seconds}s "
                f"(last status {last_status})"
            )

        while (remaining := deadline - time.monotonic()) > 0:
            try:
                status = self._get_batch_status(batch_number, min(self._timeout, remaining), expected_hash)
            except L2RpcTransportError as exc:
                if time.monotonic() >= deadline:
                    raise expired() from exc
                raise
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                break
            if status.status == BatchStatus.FINALIZED:
                return status
            if status.status == BatchStatus.REVERTED:
                raise L2RpcProtocolError(
                    "getl2batchstatus",
                    f"batch {batch_number} reached status Reverted before finality",
                )
            last_status = status.status_name or str(status.status)
            time.sleep(min(poll_interval_seconds, remaining))
        raise expired()

    def get_canonical_asset(self, l2_asset: str) -> str | None:
        return self._get_optional_string("getcanonicalasset", [l2_asset])

    def get_bridged_asset(self, l1_asset: str) -> str | None:
        return self._get_optional_string("getbridgedasset", [l1_asset, self.chain_id])

    def get_security_level(self) -> SecurityLevelResponse:
        result = self._call("getsecuritylevel", [self.chain_id])
        obj = _require_mapping(result, "getsecuritylevel")
        self._assert_chain_id(obj, "getsecuritylevel")
        return SecurityLevelResponse(
            chain_id=_int_field(obj, "chainId", "getsecuritylevel"),
            level=_enum_field(SecurityLevel, obj, "level", "getsecuritylevel"),
        )

    def get_security_label(self) -> SecurityLabelResponse:
        result = self._call("getsecuritylabel", [self.chain_id])
        obj = _require_mapping(result, "getsecuritylabel")
        self._assert_chain_id(obj, "getsecuritylabel")
        raw_profile = obj.get("executionProfile")
        execution_profile = (
            None
            if raw_profile is None
            else _string_field(obj, "executionProfile", "getsecuritylabel")
        )
        return SecurityLabelResponse(
            chain_id=_int_field(obj, "chainId", "getsecuritylabel"),
            security_level=_enum_field(SecurityLevel, obj, "securityLevel", "getsecuritylabel"),
            da_mode=_enum_field(DAMode, obj, "daMode", "getsecuritylabel"),
            gateway_enabled=_bool_field(obj, "gatewayEnabled", "getsecuritylabel"),
            sequencer=_enum_field(SequencerModel, obj, "sequencer", "getsecuritylabel"),
            exit=_enum_field(ExitModel, obj, "exit", "getsecuritylabel"),
            execution_profile=execution_profile,
        )

    def _get_optional_hex(self, method: str, params: list[Any]) -> bytes | None:
        result = self._call(method, params)
        if result is None:
            return None
        if not isinstance(result, str):
            raise L2RpcProtocolError(method, "expected hex string")
        clean = result[2:] if result.startswith(("0x", "0X")) else result
        if len(clean) % 2 or not _HEX_RE.fullmatch(clean):
            raise L2RpcProtocolError(method, "invalid hex string")
        return bytes.fromhex(clean)

    def _get_optional_string(self, method: str, params: list[Any]) -> str | None:
        result = self._call(method, params)
        if result is None:
            return None
        if not isinstance(result, str):
            raise L2RpcProtocolError(method, "expected string")
        return result

    def _assert_chain_id(self, obj: Mapping[str, Any], method: str) -> None:
        if "chainId" not in obj:
            raise L2RpcProtocolError(method, "response chainId is missing")
        got = _int_field(obj, "chainId", method)
        if got != self.chain_id:
            raise L2RpcMismatchedChainIdError(method, self.chain_id, got)

    def _call(self, method: str, params: list[Any], *, timeout: float | None = None) -> Any:
        with self._id_lock:
            request_id = next(self._id_counter)
        request: JsonObject = {
            "jsonrpc": "2.0",
            "method": method,
            "params": params,
            "id": request_id,
        }

        try:
            response = (
                self._transport(request)
                if self._transport is not None
                else self._http_call(request, method, self._timeout if timeout is None else timeout)
            )
        except L2RpcError:
            raise
        except (TimeoutError, OSError) as exc:
            raise L2RpcTransportError(method, f"request failed: {exc}") from exc

        envelope = _require_mapping(response, method)
        if envelope.get("jsonrpc") != "2.0":
            raise L2RpcProtocolError(method, "response jsonrpc must be '2.0'")
        response_id = envelope.get("id")
        if isinstance(response_id, bool) or not isinstance(response_id, int):
            raise L2RpcProtocolError(method, "response id must be a JSON integer")
        if response_id != request["id"]:
            raise L2RpcProtocolError(method, f"response id {response_id} does not match request id {request['id']}")

        error = envelope.get("error")
        if error is not None:
            if not isinstance(error, Mapping):
                raise L2RpcServerError(method, -32603, str(error))
            raw_code = error.get("code", -32603)
            code = (
                raw_code
                if not isinstance(raw_code, bool)
                and isinstance(raw_code, int)
                and -2147483648 <= raw_code <= 2147483647
                else -32603
            )
            raw_msg = error.get("message")
            message = raw_msg if isinstance(raw_msg, str) else "rpc error"
            raise L2RpcServerError(method, code, message, error.get("data"))

        if "result" not in envelope:
            raise L2RpcProtocolError(method, "response is missing result")
        return envelope["result"]

    def _http_call(self, request: JsonObject, method: str, timeout: float) -> Mapping[str, Any]:
        body = json.dumps(request, separators=(",", ":")).encode("utf-8")
        req_headers = {**self._headers, "Content-Type": "application/json", "Accept": "application/json"}
        http_request = urllib.request.Request(
            self.endpoint,
            data=body,
            headers=req_headers,
            method="POST",
        )
        try:
            with _NO_REDIRECT_OPENER.open(http_request, timeout=timeout) as response:
                status = response.status
                content_length = response.headers.get("Content-Length") if response.headers else None
                if content_length is not None:
                    try:
                        if int(content_length) > _MAX_RESPONSE_BYTES:
                            raise L2RpcProtocolError(
                                method, f"response exceeds {_MAX_RESPONSE_BYTES} bytes"
                            )
                    except ValueError:
                        pass
                raw = response.read(_MAX_RESPONSE_BYTES + 1)
                if len(raw) > _MAX_RESPONSE_BYTES:
                    raise L2RpcProtocolError(method, f"response exceeds {_MAX_RESPONSE_BYTES} bytes")
        except urllib.error.HTTPError as exc:
            try:
                snippet = exc.read(200).decode("utf-8", errors="replace")
            finally:
                exc.close()
            raise L2RpcTransportError(method, f"http {exc.code}: {snippet}") from exc
        except urllib.error.URLError as exc:
            raise L2RpcTransportError(method, f"http request failed: {exc.reason}") from exc

        if status < 200 or status >= 300:
            snippet = raw[:200].decode("utf-8", errors="replace")
            raise L2RpcTransportError(method, f"http {status}: {snippet}")
        try:
            parsed = json.loads(raw.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError) as exc:
            raise L2RpcProtocolError(method, f"parse error: {exc}") from exc
        return _require_mapping(parsed, method)


def _validate_commitment(batch: L2BatchView) -> None:
    """Read the BatchSerializer header and compare it to the typed RPC result."""
    def unprefixed(value: str) -> str:
        return value[2:] if value.startswith(("0x", "0X")) else value

    fixed = 321
    encoded = unprefixed(batch.encoded)
    proof = unprefixed(batch.proof)
    if len(proof) > 2 * 1024 * 1024 or len(encoded) != fixed * 2 + len(proof):
        raise L2RpcProtocolError("getl2batch", "encoded commitment has inconsistent proof length")
    header = bytes.fromhex(encoded[:fixed * 2])
    if (int.from_bytes(header[:4], "little") != batch.chain_id
            or int.from_bytes(header[4:12], "little") != batch.batch_number):
        raise L2RpcProtocolError("getl2batch", "encoded commitment does not match chain or batch number")
    if (batch.last_block < batch.first_block
            or int.from_bytes(header[12:20], "little") != batch.first_block
            or int.from_bytes(header[20:28], "little") != batch.last_block):
        raise L2RpcProtocolError("getl2batch", "encoded commitment does not match block range")
    offset = 28
    for name in (
        "pre_state_root", "post_state_root", "tx_root", "receipt_root", "withdrawal_root",
        "l2_to_l1_message_root", "l2_to_l2_message_root", "da_commitment", "public_input_hash",
    ):
        value = unprefixed(getattr(batch, name))
        if len(value) != 64 or value.lower() != header[offset:offset + 32][::-1].hex():
            raise L2RpcProtocolError("getl2batch", f"encoded commitment does not match {name}")
        offset += 32
    if header[offset] != batch.proof_type or int.from_bytes(header[offset + 1:], "little") != len(proof) // 2:
        raise L2RpcProtocolError("getl2batch", "encoded commitment does not match proof type or length")
    if not encoded.endswith(proof) and encoded[fixed * 2:].lower() != proof.lower():
        raise L2RpcProtocolError("getl2batch", "encoded commitment does not match proof bytes")


def _parse_batch_view(obj: Mapping[str, Any], method: str) -> L2BatchView:
    return L2BatchView(
        chain_id=_int_field(obj, "chainId", method),
        batch_number=_u64_field(obj, "batchNumber", method),
        first_block=_u64_field(obj, "firstBlock", method),
        last_block=_u64_field(obj, "lastBlock", method),
        pre_state_root=_string_field(obj, "preStateRoot", method),
        post_state_root=_string_field(obj, "postStateRoot", method),
        tx_root=_string_field(obj, "txRoot", method),
        receipt_root=_string_field(obj, "receiptRoot", method),
        withdrawal_root=_string_field(obj, "withdrawalRoot", method),
        l2_to_l1_message_root=_string_field(obj, "l2ToL1MessageRoot", method),
        l2_to_l2_message_root=_string_field(obj, "l2ToL2MessageRoot", method),
        da_commitment=_string_field(obj, "daCommitment", method),
        public_input_hash=_string_field(obj, "publicInputHash", method),
        proof_type=_enum_field(ProofType, obj, "proofType", method),
        proof=_hex_field(obj, "proof", method),
        encoded=_hex_field(obj, "encoded", method),
    )


def _require_mapping(value: Any, method: str) -> Mapping[str, Any]:
    if not isinstance(value, Mapping):
        raise L2RpcProtocolError(method, "expected object response")
    return value


def _int_field(obj: Mapping[str, Any], key: str, method: str = "<decode>", max_value: int = _U32_MAX) -> int:
    try:
        value = obj[key]
        if isinstance(value, bool) or not isinstance(value, int) or value < 0 or value > max_value:
            raise ValueError("integer out of range")
        return value
    except (KeyError, TypeError, ValueError) as exc:
        raise L2RpcProtocolError(method, f"field {key} must be an unsigned integer in 0..{max_value}") from exc


def _parse_u64(value: Any, method: str, key: str) -> int:
    if isinstance(value, str) and (
        value == "0" or (value.isascii() and value.isdigit() and not value.startswith("0"))
    ):
        parsed = int(value)
    else:
        raise L2RpcProtocolError(method, f"field {key} must be a canonical decimal u64 string")
    if parsed < 0 or parsed > _U64_MAX:
        raise L2RpcProtocolError(method, f"field {key} must be a canonical decimal u64 string")
    return parsed


def _u64_field(obj: Mapping[str, Any], key: str, method: str) -> int:
    if key not in obj:
        raise L2RpcProtocolError(method, f"field {key} is missing")
    return _parse_u64(obj[key], method, key)


def _string_field(obj: Mapping[str, Any], key: str, method: str) -> str:
    value = obj.get(key)
    if not isinstance(value, str):
        raise L2RpcProtocolError(method, f"field {key} must be a string")
    return value


def _hex_field(obj: Mapping[str, Any], key: str, method: str) -> str:
    value = _string_field(obj, key, method)
    clean = value[2:] if value.startswith(("0x", "0X")) else value
    if len(clean) % 2 or not _HEX_RE.fullmatch(clean):
        raise L2RpcProtocolError(method, f"field {key} must be an even-length hex string")
    return value


def _bool_field(obj: Mapping[str, Any], key: str, method: str) -> bool:
    value = obj.get(key)
    if not isinstance(value, bool):
        raise L2RpcProtocolError(method, f"field {key} must be a boolean")
    return value


def _enum_field(enum_type: type[IntEnum], obj: Mapping[str, Any], key: str, method: str = "<decode>") -> IntEnum:
    value = _int_field(obj, key, method, _U8_MAX)
    try:
        return enum_type(value)
    except ValueError as exc:
        raise L2RpcProtocolError(method, f"unknown {enum_type.__name__} value {value}") from exc


def _u64_wire(value: int, name: str) -> str:
    return str(_require_uint(value, name, _U64_MAX))


def _require_uint(value: int, name: str, max_value: int) -> int:
    if isinstance(value, bool) or not isinstance(value, int):
        raise L2RpcProtocolError("<arg>", f"{name} must be an integer")
    if value < 0 or value > max_value:
        raise L2RpcProtocolError("<arg>", f"{name} must be in range 0..{max_value}")
    return value


__all__ = [
    "BatchStatus",
    "BatchStatusResponse",
    "DAMode",
    "DepositStatusResponse",
    "ExitModel",
    "L2BatchView",
    "L2RpcClient",
    "L2RpcError",
    "L2RpcMismatchedChainIdError",
    "L2RpcProtocolError",
    "L2RpcServerError",
    "L2RpcTransportError",
    "ProofType",
    "SecurityLabelResponse",
    "SecurityLevel",
    "SecurityLevelResponse",
    "SequencerModel",
    "__version__",
]
