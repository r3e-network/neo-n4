//! Typed Rust client for the Neo Elastic Network L2 RPC surface
//! (`doc.md` §14.1). Mirrors the .NET reference SDK in `src/Neo.L2.Sdk/` —
//! same method names, same 4-way error taxonomy, same chainId cross-check.

mod batch_status_response;
mod deposit_status_response;
mod l2_batch_view;
mod security_label_response;
mod security_level_response;
mod wire;

use std::fmt;
use std::sync::Arc;
use std::sync::atomic::{AtomicI64, Ordering};
use std::time::Duration;
use thiserror::Error;
use tokio::time::{Instant, sleep_until, timeout_at};

pub use batch_status_response::BatchStatusResponse;
pub use deposit_status_response::DepositStatusResponse;
pub use l2_batch_view::L2BatchView;
pub use security_label_response::SecurityLabelResponse;
pub use security_level_response::SecurityLevelResponse;

// ─── enum mirrors of doc.md §16.2 ───────────────────────────────────
//
// Stored on the wire as u8 (Neo's native enum encoding). Response structs
// keep them as raw u8; helper conversion methods on the structs decode to
// these typed variants when the operator wants the named form.

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SecurityLevel {
    Sidechain,
    Settled,
    Optimistic,
    Validity,
    Validium,
    /// Unrecognized byte (forward-compat for future protocol additions).
    Unknown(u8),
}

impl SecurityLevel {
    pub fn from_u8(b: u8) -> Self {
        match b {
            0 => Self::Sidechain,
            1 => Self::Settled,
            2 => Self::Optimistic,
            3 => Self::Validity,
            4 => Self::Validium,
            other => Self::Unknown(other),
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum DAMode {
    L1,
    NeoFS,
    External,
    DAC,
    Local,
    Unknown(u8),
}

impl DAMode {
    pub fn from_u8(b: u8) -> Self {
        match b {
            0 => Self::L1,
            1 => Self::NeoFS,
            2 => Self::External,
            3 => Self::DAC,
            255 => Self::Local,
            other => Self::Unknown(other),
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SequencerModel {
    Centralized,
    DbftCommittee,
    Decentralized,
    Unknown(u8),
}

impl SequencerModel {
    pub fn from_u8(b: u8) -> Self {
        match b {
            0 => Self::Centralized,
            1 => Self::DbftCommittee,
            2 => Self::Decentralized,
            other => Self::Unknown(other),
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ExitModel {
    Permissionless,
    Delayed,
    OperatorAssisted,
    Unknown(u8),
}

impl ExitModel {
    pub fn from_u8(b: u8) -> Self {
        match b {
            0 => Self::Permissionless,
            1 => Self::Delayed,
            2 => Self::OperatorAssisted,
            other => Self::Unknown(other),
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ProofType {
    None,
    Multisig,
    Optimistic,
    Zk,
    Unknown(u8),
}

impl ProofType {
    pub fn from_u8(b: u8) -> Self {
        match b {
            0 => Self::None,
            1 => Self::Multisig,
            2 => Self::Optimistic,
            3 => Self::Zk,
            other => Self::Unknown(other),
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum BatchStatus {
    Unknown,
    Pending,
    Challengeable,
    Finalized,
    Reverted,
    Unrecognized(u8),
}

impl BatchStatus {
    pub fn from_u8(b: u8) -> Self {
        match b {
            0 => Self::Unknown,
            1 => Self::Pending,
            2 => Self::Challengeable,
            3 => Self::Finalized,
            4 => Self::Reverted,
            other => Self::Unrecognized(other),
        }
    }
}

// ─── typed RPC responses ────────────────────────────────────────────

// ─── error taxonomy ────────────────────────────────────────────────

#[derive(Debug, Error)]
pub enum L2RpcError {
    /// HTTP-layer failure (timeout, connection refused, non-2xx). Retry-safe.
    #[error("transport: {method}: {message}")]
    Transport { method: String, message: String },

    /// JSON-RPC envelope or parse failure (bad shape, mismatched id). NOT retry-safe.
    #[error("protocol: {method}: {message}")]
    Protocol { method: String, message: String },

    /// Server returned a JSON-RPC error response.
    #[error("server: {method}: code {code}: {message}")]
    Server {
        method: String,
        code: i32,
        message: String,
    },

    /// Server's chainId differs from the client's. Config error — don't retry.
    #[error("mismatched chainId: {method}: expected {expected}, got {got}")]
    MismatchedChainId {
        method: String,
        expected: u32,
        got: u32,
    },
}

pub type Result<T> = std::result::Result<T, L2RpcError>;

// ─── client ────────────────────────────────────────────────────────

#[derive(Clone)]
pub struct L2RpcClient {
    endpoint: String,
    chain_id: u32,
    http: reqwest::Client,
    next_id: Arc<AtomicI64>,
}

impl fmt::Debug for L2RpcClient {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        let redacted = match reqwest::Url::parse(&self.endpoint) {
            Ok(mut url) => {
                let _ = url.set_username("");
                let _ = url.set_password(None);
                url.set_query(None);
                url.set_fragment(None);
                url.to_string()
            }
            Err(_) => "<redacted>".to_string(),
        };
        f.debug_struct("L2RpcClient")
            .field("endpoint", &redacted)
            .field("chain_id", &self.chain_id)
            .field("next_id", &self.next_id)
            .finish_non_exhaustive()
    }
}

impl L2RpcClient {
    pub fn new(endpoint: impl Into<String>, chain_id: u32) -> Result<Self> {
        Self::with_timeout(endpoint, chain_id, Duration::from_secs(30))
    }

    pub fn with_timeout(
        endpoint: impl Into<String>,
        chain_id: u32,
        timeout: Duration,
    ) -> Result<Self> {
        Self::with_headers(
            endpoint,
            chain_id,
            timeout,
            reqwest::header::HeaderMap::new(),
        )
    }

    /// Set default HTTP request headers for this client and its clones.
    pub fn with_headers(
        endpoint: impl Into<String>,
        chain_id: u32,
        timeout: Duration,
        headers: reqwest::header::HeaderMap,
    ) -> Result<Self> {
        let endpoint = endpoint.into();
        if chain_id == 0 {
            return Err(L2RpcError::Protocol {
                method: "<ctor>".to_string(),
                message: "chainId 0 is reserved for L1".to_string(),
            });
        }
        if timeout.is_zero() {
            return Err(L2RpcError::Protocol {
                method: "<ctor>".to_string(),
                message: "timeout must be positive".to_string(),
            });
        }
        // Validate URL via reqwest's parsing — keeps the dep tree minimal vs
        // adding a top-level `url` crate.
        let parsed = reqwest::Url::parse(&endpoint).map_err(|error| L2RpcError::Protocol {
            method: "<ctor>".to_string(),
            message: format!("invalid endpoint URL: {error}"),
        })?;
        if parsed.scheme() != "http" && parsed.scheme() != "https" {
            return Err(L2RpcError::Protocol {
                method: "<ctor>".to_string(),
                message: format!("endpoint scheme '{}' must be http(s)", parsed.scheme()),
            });
        }
        if parsed.host_str().is_none() {
            return Err(L2RpcError::Protocol {
                method: "<ctor>".to_string(),
                message: "endpoint URL must contain a host".to_string(),
            });
        }
        if !parsed.username().is_empty() || parsed.password().is_some() {
            return Err(L2RpcError::Protocol {
                method: "<ctor>".to_string(),
                message: "endpoint URL must not contain userinfo credentials".to_string(),
            });
        }
        let http = reqwest::Client::builder()
            .default_headers(headers)
            .timeout(timeout)
            .redirect(reqwest::redirect::Policy::none())
            .build()
            .map_err(|error| L2RpcError::Transport {
                method: "<ctor>".to_string(),
                message: format!("http client init: {error}"),
            })?;
        Ok(Self {
            endpoint,
            chain_id,
            http,
            next_id: Arc::new(AtomicI64::new(0)),
        })
    }

    pub fn endpoint(&self) -> &str {
        &self.endpoint
    }

    pub fn chain_id(&self) -> u32 {
        self.chain_id
    }

    pub async fn get_latest_batch_number(&self) -> Result<Option<u64>> {
        #[derive(serde::Deserialize)]
        #[serde(rename_all = "camelCase")]
        struct LatestBatchResponse {
            chain_id: u32,
            #[serde(deserialize_with = "crate::wire::deserialize_optional_u64")]
            latest_batch_number: Option<u64>,
        }
        let value = self
            .call("getlatestbatchnumber", serde_json::json!([self.chain_id]))
            .await?;
        let resp: LatestBatchResponse =
            serde_json::from_value(value).map_err(|error| L2RpcError::Protocol {
                method: "getlatestbatchnumber".to_string(),
                message: format!("decode failed: {error}"),
            })?;
        if resp.chain_id != self.chain_id {
            return Err(L2RpcError::MismatchedChainId {
                method: "getlatestbatchnumber".to_string(),
                expected: self.chain_id,
                got: resp.chain_id,
            });
        }
        Ok(resp.latest_batch_number)
    }

    pub async fn wait_for_batch_finality(
        &self,
        batch_number: u64,
        timeout: Duration,
        poll_interval: Duration,
    ) -> Result<BatchStatusResponse> {
        self.wait_for_finality(batch_number, timeout, poll_interval, None)
            .await
    }

    /// Wait for the exact encoded batch, including its proof (doc.md §14.1).
    pub async fn wait_for_commitment_finality(
        &self,
        expected: &L2BatchView,
        timeout: Duration,
        poll_interval: Duration,
    ) -> Result<BatchStatusResponse> {
        let hash = self.commitment_hash(expected)?;
        self.wait_for_finality(expected.batch_number, timeout, poll_interval, Some(&hash))
            .await
    }

    /// Query status with an atomic identity check for a particular encoded batch.
    pub async fn get_commitment_status(
        &self,
        expected: &L2BatchView,
    ) -> Result<BatchStatusResponse> {
        let hash = self.commitment_hash(expected)?;
        self.read_batch_status(expected.batch_number, Some(&hash))
            .await
    }

    fn commitment_hash(&self, expected: &L2BatchView) -> Result<String> {
        use sha2::{Digest, Sha256};

        if expected.chain_id != self.chain_id {
            return Err(L2RpcError::MismatchedChainId {
                method: "getl2batch".to_owned(),
                expected: self.chain_id,
                got: expected.chain_id,
            });
        }
        let invalid = |field: &str| L2RpcError::Protocol {
            method: "getl2batch".to_owned(),
            message: format!("invalid commitment: {field}"),
        };
        if !expected.encoded.is_ascii() {
            return Err(invalid("encoded"));
        }
        expected.validate_commitment().map_err(invalid)?;
        let raw =
            hex::decode(wire::unprefixed_hex(&expected.encoded)).map_err(|_| invalid("encoded"))?;
        let mut digest = Sha256::digest(Sha256::digest(raw));
        digest.reverse();
        Ok(format!("0x{}", hex::encode(digest)))
    }

    async fn wait_for_finality(
        &self,
        batch_number: u64,
        timeout: Duration,
        poll_interval: Duration,
        expected_hash: Option<&str>,
    ) -> Result<BatchStatusResponse> {
        if timeout.is_zero() || poll_interval.is_zero() {
            return Err(L2RpcError::Protocol {
                method: "getl2batchstatus".to_string(),
                message: "timeout and poll_interval must be positive".to_string(),
            });
        }
        let deadline = Instant::now()
            .checked_add(timeout)
            .ok_or_else(|| L2RpcError::Protocol {
                method: "getl2batchstatus".to_string(),
                message: "timeout exceeds the supported timer range".to_string(),
            })?;
        let mut last_status = "no response".to_string();
        while Instant::now() < deadline {
            let Ok(result) = timeout_at(
                deadline,
                self.read_batch_status(batch_number, expected_hash),
            )
            .await
            else {
                break;
            };
            let now = Instant::now();
            // A late reply cannot extend the deadline, but an error the node already
            // answered with, such as a commitment mismatch, keeps its own cause.
            let status = match result {
                Ok(status) if now >= deadline => break,
                Err(L2RpcError::Transport { .. }) if now >= deadline => break,
                result => result?,
            };
            match status.status() {
                BatchStatus::Finalized => return Ok(status),
                BatchStatus::Reverted => {
                    return Err(L2RpcError::Protocol {
                        method: "getl2batchstatus".to_string(),
                        message: format!(
                            "batch {batch_number} reached status Reverted before finality"
                        ),
                    });
                }
                _ => last_status = status.status_name,
            }
            sleep_until(now + (deadline - now).min(poll_interval)).await;
        }
        Err(L2RpcError::Transport {
            method: "getl2batchstatus".to_string(),
            message: format!(
                "batch {batch_number} did not reach Finalized within {timeout:?} (last status {last_status})"
            ),
        })
    }

    pub async fn get_batch(&self, batch_number: u64) -> Result<Option<L2BatchView>> {
        let value = self
            .call(
                "getl2batch",
                serde_json::json!([self.chain_id, u64_wire(batch_number)]),
            )
            .await?;
        if value.is_null() {
            return Ok(None);
        }
        let batch: L2BatchView =
            serde_json::from_value(value).map_err(|error| L2RpcError::Protocol {
                method: "getl2batch".to_string(),
                message: format!("decode failed: {error}"),
            })?;
        if batch.chain_id != self.chain_id {
            return Err(L2RpcError::MismatchedChainId {
                method: "getl2batch".to_string(),
                expected: self.chain_id,
                got: batch.chain_id,
            });
        }
        if batch.batch_number != batch_number {
            return Err(L2RpcError::Protocol {
                method: "getl2batch".to_string(),
                message: format!(
                    "response batchNumber {} does not match request {}",
                    batch.batch_number, batch_number
                ),
            });
        }
        batch
            .validate_commitment()
            .map_err(|field| L2RpcError::Protocol {
                method: "getl2batch".to_string(),
                message: format!("encoded commitment does not match {field}"),
            })?;
        Ok(Some(batch))
    }

    pub async fn get_batch_status(&self, batch_number: u64) -> Result<BatchStatusResponse> {
        self.read_batch_status(batch_number, None).await
    }

    async fn read_batch_status(
        &self,
        batch_number: u64,
        expected_hash: Option<&str>,
    ) -> Result<BatchStatusResponse> {
        let params = if expected_hash.is_some() {
            serde_json::json!([self.chain_id, u64_wire(batch_number), true])
        } else {
            serde_json::json!([self.chain_id, u64_wire(batch_number)])
        };
        let mut value = self.call("getl2batchstatus", params).await?;
        let commitment_hash = value.get_mut("commitmentHash").map(serde_json::Value::take);
        let has_name = value.get("statusName").is_some();
        let mut resp: BatchStatusResponse =
            serde_json::from_value(value).map_err(|error| L2RpcError::Protocol {
                method: "getl2batchstatus".to_string(),
                message: format!("decode failed: {error}"),
            })?;
        if resp.chain_id != self.chain_id {
            return Err(L2RpcError::MismatchedChainId {
                method: "getl2batchstatus".to_string(),
                expected: self.chain_id,
                got: resp.chain_id,
            });
        }
        if resp.batch_number != batch_number {
            return Err(L2RpcError::Protocol {
                method: "getl2batchstatus".to_string(),
                message: format!(
                    "response batchNumber {} does not match request {}",
                    resp.batch_number, batch_number
                ),
            });
        }
        let name = match resp.status() {
            BatchStatus::Unknown => "Unknown",
            BatchStatus::Pending => "Pending",
            BatchStatus::Challengeable => "Challengeable",
            BatchStatus::Finalized => "Finalized",
            BatchStatus::Reverted => "Reverted",
            BatchStatus::Unrecognized(code) => {
                return Err(L2RpcError::Protocol {
                    method: "getl2batchstatus".to_string(),
                    message: format!("unknown batch status {code}"),
                });
            }
        };
        if !has_name {
            resp.status_name = name.to_owned();
        } else if resp.status_name != name {
            return Err(L2RpcError::Protocol {
                method: "getl2batchstatus".to_string(),
                message: format!("statusName does not match status {} ({name})", resp.status),
            });
        }
        if let Some(expected) = expected_hash {
            let hash = commitment_hash.ok_or_else(|| L2RpcError::Protocol {
                method: "getl2batchstatus".to_owned(),
                message: "missing commitmentHash for exact finality".to_owned(),
            })?;
            let matches = match resp.status() {
                BatchStatus::Unknown | BatchStatus::Reverted => hash.is_null(),
                _ => hash
                    .as_str()
                    .is_some_and(|v| v.eq_ignore_ascii_case(expected)),
            };
            if !matches {
                return Err(L2RpcError::Protocol {
                    method: "getl2batchstatus".to_owned(),
                    message: format!("commitmentHash mismatch for batch {batch_number}"),
                });
            }
        }
        Ok(resp)
    }

    pub async fn get_latest_state_root(&self) -> Result<String> {
        let value = self
            .call("getl2stateroot", serde_json::json!([self.chain_id]))
            .await?;
        value
            .as_str()
            .map(String::from)
            .ok_or_else(|| L2RpcError::Protocol {
                method: "getl2stateroot".to_string(),
                message: "expected string".to_string(),
            })
    }

    pub async fn get_state_root_at(&self, batch_number: u64) -> Result<Option<String>> {
        let value = self
            .call(
                "getl2stateroot",
                serde_json::json!([self.chain_id, u64_wire(batch_number)]),
            )
            .await?;
        if value.is_null() {
            return Ok(None);
        }
        value
            .as_str()
            .map(|s| Some(s.to_string()))
            .ok_or_else(|| L2RpcError::Protocol {
                method: "getl2stateroot".to_string(),
                message: "expected string".to_string(),
            })
    }

    pub async fn get_withdrawal_proof(&self, leaf: &str) -> Result<Option<Vec<u8>>> {
        let value = self
            .call(
                "getl2withdrawalproof",
                serde_json::json!([self.chain_id, leaf]),
            )
            .await?;
        if value.is_null() {
            return Ok(None);
        }
        let hex = value.as_str().ok_or_else(|| L2RpcError::Protocol {
            method: "getl2withdrawalproof".to_string(),
            message: "expected hex string".to_string(),
        })?;
        Ok(Some(hex_decode(hex).map_err(|error| {
            L2RpcError::Protocol {
                method: "getl2withdrawalproof".to_string(),
                message: format!("invalid hex: {error}"),
            }
        })?))
    }

    pub async fn get_message_proof(&self, message_hash: &str) -> Result<Option<Vec<u8>>> {
        let value = self
            .call(
                "getl2messageproof",
                serde_json::json!([self.chain_id, message_hash]),
            )
            .await?;
        if value.is_null() {
            return Ok(None);
        }
        let hex = value.as_str().ok_or_else(|| L2RpcError::Protocol {
            method: "getl2messageproof".to_string(),
            message: "expected hex string".to_string(),
        })?;
        Ok(Some(hex_decode(hex).map_err(|error| {
            L2RpcError::Protocol {
                method: "getl2messageproof".to_string(),
                message: format!("invalid hex: {error}"),
            }
        })?))
    }

    pub async fn get_deposit_status(
        &self,
        source_chain_id: u32,
        nonce: u64,
    ) -> Result<Option<DepositStatusResponse>> {
        let value = self
            .call(
                "getl1depositstatus",
                serde_json::json!([source_chain_id, u64_wire(nonce)]),
            )
            .await?;
        if value.is_null() {
            return Ok(None);
        }
        let resp: DepositStatusResponse =
            serde_json::from_value(value).map_err(|error| L2RpcError::Protocol {
                method: "getl1depositstatus".to_string(),
                message: format!("decode failed: {error}"),
            })?;
        // Cross-check the requested source-chain matches what came back. A misbehaving
        // server returning another L1's deposit would otherwise sail through and the
        // caller would consume the wrong consumed/included status.
        if resp.source_chain_id != source_chain_id {
            return Err(L2RpcError::MismatchedChainId {
                method: "getl1depositstatus".to_string(),
                expected: source_chain_id,
                got: resp.source_chain_id,
            });
        }
        if resp.nonce != nonce {
            return Err(L2RpcError::Protocol {
                method: "getl1depositstatus".to_string(),
                message: format!(
                    "response nonce {} does not match request {}",
                    resp.nonce, nonce
                ),
            });
        }
        Ok(Some(resp))
    }

    pub async fn get_canonical_asset(&self, l2_asset: &str) -> Result<Option<String>> {
        let value = self
            .call("getcanonicalasset", serde_json::json!([l2_asset]))
            .await?;
        if value.is_null() {
            return Ok(None);
        }
        Ok(Some(value.as_str().map(String::from).ok_or_else(|| {
            L2RpcError::Protocol {
                method: "getcanonicalasset".to_string(),
                message: "expected string".to_string(),
            }
        })?))
    }

    pub async fn get_bridged_asset(&self, l1_asset: &str) -> Result<Option<String>> {
        let value = self
            .call(
                "getbridgedasset",
                serde_json::json!([l1_asset, self.chain_id]),
            )
            .await?;
        if value.is_null() {
            return Ok(None);
        }
        Ok(Some(value.as_str().map(String::from).ok_or_else(|| {
            L2RpcError::Protocol {
                method: "getbridgedasset".to_string(),
                message: "expected string".to_string(),
            }
        })?))
    }

    pub async fn get_security_level(&self) -> Result<SecurityLevelResponse> {
        let value = self
            .call("getsecuritylevel", serde_json::json!([self.chain_id]))
            .await?;
        let resp: SecurityLevelResponse =
            serde_json::from_value(value).map_err(|error| L2RpcError::Protocol {
                method: "getsecuritylevel".to_string(),
                message: format!("decode failed: {error}"),
            })?;
        if resp.chain_id != self.chain_id {
            return Err(L2RpcError::MismatchedChainId {
                method: "getsecuritylevel".to_string(),
                expected: self.chain_id,
                got: resp.chain_id,
            });
        }
        Ok(resp)
    }

    pub async fn get_security_label(&self) -> Result<SecurityLabelResponse> {
        let value = self
            .call("getsecuritylabel", serde_json::json!([self.chain_id]))
            .await?;
        let resp: SecurityLabelResponse =
            serde_json::from_value(value).map_err(|error| L2RpcError::Protocol {
                method: "getsecuritylabel".to_string(),
                message: format!("decode failed: {error}"),
            })?;
        if resp.chain_id != self.chain_id {
            return Err(L2RpcError::MismatchedChainId {
                method: "getsecuritylabel".to_string(),
                expected: self.chain_id,
                got: resp.chain_id,
            });
        }
        Ok(resp)
    }

    async fn call(&self, method: &str, params: serde_json::Value) -> Result<serde_json::Value> {
        let id = self.next_id.fetch_add(1, Ordering::Relaxed) + 1;
        let body = serde_json::json!({
            "jsonrpc": "2.0",
            "method": method,
            "params": params,
            "id": id,
        });

        let mut response = self
            .http
            .post(&self.endpoint)
            .json(&body)
            .send()
            .await
            .map_err(|error| L2RpcError::Transport {
                method: method.to_string(),
                message: format!("send failed: {error}"),
            })?;

        let status = response.status();
        if !status.is_success() {
            const MAX_ERROR_SNIPPET_BYTES: usize = 4096;
            let mut snippet_bytes = Vec::new();
            while let Ok(Some(chunk)) = response.chunk().await {
                let remaining = MAX_ERROR_SNIPPET_BYTES - snippet_bytes.len();
                if remaining == 0 {
                    break;
                }
                let take = chunk.len().min(remaining);
                snippet_bytes.extend_from_slice(&chunk[..take]);
                if snippet_bytes.len() >= MAX_ERROR_SNIPPET_BYTES {
                    break;
                }
            }
            let text = if snippet_bytes.is_empty() {
                "<no body>".to_string()
            } else {
                String::from_utf8_lossy(&snippet_bytes).into_owned()
            };
            let snippet = truncate_utf8(&text, 200);
            return Err(L2RpcError::Transport {
                method: method.to_string(),
                message: format!("http {status}: {snippet}"),
            });
        }

        const MAX_RESPONSE_BYTES: usize = 16 * 1024 * 1024;
        if let Some(len) = response.content_length() {
            if len > MAX_RESPONSE_BYTES as u64 {
                return Err(L2RpcError::Protocol {
                    method: method.to_string(),
                    message: format!("response exceeds {MAX_RESPONSE_BYTES} bytes"),
                });
            }
        }
        let mut raw = Vec::new();
        while let Some(chunk) = response
            .chunk()
            .await
            .map_err(|error| L2RpcError::Transport {
                method: method.to_string(),
                message: format!("read failed: {error}"),
            })?
        {
            if raw.len().saturating_add(chunk.len()) > MAX_RESPONSE_BYTES {
                return Err(L2RpcError::Protocol {
                    method: method.to_string(),
                    message: format!("response exceeds {MAX_RESPONSE_BYTES} bytes"),
                });
            }
            raw.extend_from_slice(&chunk);
        }

        let envelope: serde_json::Value =
            serde_json::from_slice(&raw).map_err(|error| L2RpcError::Protocol {
                method: method.to_string(),
                message: format!("parse error: {error}"),
            })?;
        if envelope.get("jsonrpc").and_then(|value| value.as_str()) != Some("2.0") {
            return Err(L2RpcError::Protocol {
                method: method.to_string(),
                message: "response jsonrpc must be '2.0'".to_string(),
            });
        }
        let response_id = envelope.get("id").and_then(|v| v.as_i64()).unwrap_or(-1);
        if response_id != id {
            return Err(L2RpcError::Protocol {
                method: method.to_string(),
                message: format!("response id {response_id} does not match request id {id}"),
            });
        }
        if let Some(error) = envelope.get("error").filter(|v| !v.is_null()) {
            let Some(err_obj) = error.as_object() else {
                let scalar = error
                    .as_str()
                    .map(|s| s.to_string())
                    .unwrap_or_else(|| error.to_string());
                return Err(L2RpcError::Server {
                    method: method.to_string(),
                    code: -32603,
                    message: scalar,
                });
            };
            let code = err_obj
                .get("code")
                .and_then(|v| v.as_i64())
                .and_then(|c| i32::try_from(c).ok())
                .unwrap_or(-32603);
            let msg = err_obj
                .get("message")
                .and_then(|v| v.as_str())
                .unwrap_or("rpc error")
                .to_string();
            let message = match err_obj.get("data").filter(|v| !v.is_null()) {
                Some(data) => {
                    let data_str = data
                        .as_str()
                        .map(|s| s.to_string())
                        .unwrap_or_else(|| data.to_string());
                    format!("{msg} - {data_str}")
                }
                None => msg,
            };
            return Err(L2RpcError::Server {
                method: method.to_string(),
                code,
                message,
            });
        }
        envelope
            .get("result")
            .cloned()
            .ok_or_else(|| L2RpcError::Protocol {
                method: method.to_string(),
                message: "response is missing result".to_string(),
            })
    }
}

fn truncate_utf8(s: &str, max_bytes: usize) -> &str {
    if s.len() <= max_bytes {
        return s;
    }
    let mut end = max_bytes;
    while end > 0 && !s.is_char_boundary(end) {
        end -= 1;
    }
    &s[..end]
}

fn u64_wire(value: u64) -> String {
    value.to_string()
}

fn hex_decode(s: &str) -> std::result::Result<Vec<u8>, String> {
    let s = s
        .strip_prefix("0x")
        .or_else(|| s.strip_prefix("0X"))
        .unwrap_or(s);
    hex::decode(s).map_err(|e| format!("invalid hex: {e}"))
}
