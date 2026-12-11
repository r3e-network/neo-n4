//! Shared JSON-RPC request/response types and hex utilities used by both Eth and Neo RPC modules.

use serde::{Deserialize, Serialize};
use std::io::Read;

/// Maximum JSON-RPC HTTP response size (16 MiB) accepted from an upstream node.
pub const MAX_RPC_RESPONSE_BYTES: u64 = 16 * 1024 * 1024;

/// JSON-RPC 2.0 request envelope.
#[derive(Serialize)]
pub struct JsonRpcRequest<'a> {
    pub jsonrpc: &'static str,
    pub id: u64,
    pub method: &'a str,
    pub params: serde_json::Value,
}

/// JSON-RPC 2.0 error object.
#[derive(Deserialize)]
pub struct JsonRpcError {
    pub code: i64,
    pub message: String,
}

/// JSON-RPC 2.0 response envelope.
#[derive(Deserialize)]
pub struct JsonRpcResponse<T> {
    pub id: Option<u64>,
    pub result: Option<T>,
    pub error: Option<JsonRpcError>,
}

/// Read and parse a bounded JSON-RPC HTTP response, failing cleanly on non-2xx
/// HTTP status codes or payloads exceeding [`MAX_RPC_RESPONSE_BYTES`].
pub fn read_json_rpc_response<T: for<'de> Deserialize<'de>>(
    response: reqwest::blocking::Response,
) -> Result<JsonRpcResponse<T>, String> {
    let status = response.status();
    if !status.is_success() {
        return Err(format!("http status {status}"));
    }
    let mut limited = response.take(MAX_RPC_RESPONSE_BYTES + 1);
    let mut buf = Vec::new();
    limited
        .read_to_end(&mut buf)
        .map_err(|e| format!("read response: {e}"))?;
    if buf.len() as u64 > MAX_RPC_RESPONSE_BYTES {
        return Err(format!(
            "response body exceeded {MAX_RPC_RESPONSE_BYTES} byte limit"
        ));
    }
    serde_json::from_slice(&buf).map_err(|e| format!("response json: {e}"))
}

/// Decode hex string with optional "0x"/"0X" prefix into bytes.
pub fn decode_hex_bytes(s: &str) -> Result<Vec<u8>, String> {
    let s = s.strip_prefix("0x").or_else(|| s.strip_prefix("0X")).unwrap_or(s);
    hex::decode(s).map_err(|e| format!("hex: {e}"))
}

/// Decode hex string into exactly 32 bytes.
pub fn decode_hex32(s: &str) -> Result<[u8; 32], String> {
    let bytes = decode_hex_bytes(s)?;
    if bytes.len() != 32 {
        return Err(format!("expected 32 bytes, got {}", bytes.len()));
    }
    let mut out = [0u8; 32];
    out.copy_from_slice(&bytes);
    Ok(out)
}

/// Decode hex-encoded u64.
pub fn decode_hex_u64(s: &str) -> Result<u64, String> {
    let s = s.strip_prefix("0x").or_else(|| s.strip_prefix("0X")).unwrap_or(s);
    u64::from_str_radix(s, 16).map_err(|e| format!("u64 parse: {e}"))
}
