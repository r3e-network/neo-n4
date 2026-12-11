use serde::Deserialize;
use std::path::PathBuf;

use crate::health_config::HealthConfig;
use crate::poll_config::PollConfig;

#[derive(Deserialize, Debug)]
pub(crate) struct Config {
    pub(crate) external_chain_id: u32,
    pub(crate) eth_rpc_url: String,
    #[serde(deserialize_with = "deserialize_addr20")]
    pub(crate) eth_router_address: [u8; 20],
    pub(crate) neo_rpc_url: String,
    #[serde(deserialize_with = "deserialize_addr20")]
    pub(crate) neo_escrow_address: [u8; 20],
    #[serde(deserialize_with = "deserialize_addr20")]
    pub(crate) neo_signer_address: [u8; 20],
    pub(crate) signer_key_path: PathBuf,
    pub(crate) journal_dir: PathBuf,
    #[serde(default)]
    pub(crate) poll: PollConfig,
    #[serde(default)]
    pub(crate) health: HealthConfig,
}

impl Config {
    pub(crate) fn validate(&self) -> Result<(), String> {
        if self.external_chain_id & 0xFF00_0000 != 0xE000_0000 {
            return Err(format!(
                "external_chain_id 0x{:08X} must use 0xE0_xx_xx_xx foreign namespace",
                self.external_chain_id
            ));
        }
        if self.eth_router_address == [0u8; 20] {
            return Err("eth_router_address must not be the zero address".into());
        }
        if self.neo_escrow_address == [0u8; 20] {
            return Err("neo_escrow_address must not be the zero address".into());
        }
        if self.neo_signer_address == [0u8; 20] {
            return Err("neo_signer_address must not be the zero address".into());
        }
        validate_http_url("eth_rpc_url", &self.eth_rpc_url)?;
        validate_http_url("neo_rpc_url", &self.neo_rpc_url)?;
        const MAX_DURATION_SECS: u64 = 86_400;
        if self.poll.poll_interval_secs == 0 || self.poll.poll_interval_secs > MAX_DURATION_SECS {
            return Err(format!(
                "poll.poll_interval_secs must be in 1..={MAX_DURATION_SECS}"
            ));
        }
        if self.poll.backoff_initial_secs == 0 || self.poll.backoff_initial_secs > MAX_DURATION_SECS
        {
            return Err(format!(
                "poll.backoff_initial_secs must be in 1..={MAX_DURATION_SECS}"
            ));
        }
        if self.poll.backoff_max_secs < self.poll.backoff_initial_secs
            || self.poll.backoff_max_secs > MAX_DURATION_SECS
        {
            return Err(format!(
                "poll.backoff_max_secs ({}) must be in {}..={MAX_DURATION_SECS}",
                self.poll.backoff_max_secs, self.poll.backoff_initial_secs
            ));
        }
        if self.poll.eth_chunk_size == 0 {
            return Err("poll.eth_chunk_size must be greater than 0".into());
        }
        if self.poll.request_timeout_secs == 0
            || self.poll.request_timeout_secs > MAX_DURATION_SECS
        {
            return Err(format!(
                "poll.request_timeout_secs must be in 1..={MAX_DURATION_SECS}"
            ));
        }
        Ok(())
    }
}

fn validate_http_url(field: &str, url: &str) -> Result<(), String> {
    if url.is_empty() || url.trim() != url {
        return Err(format!("{field} must not be empty or contain leading/trailing whitespace"));
    }
    let parsed = reqwest::Url::parse(url).map_err(|e| format!("{field} invalid URL: {e}"))?;
    if !matches!(parsed.scheme(), "http" | "https") {
        return Err(format!("{field} must use http or https scheme"));
    }
    if parsed.host_str().is_none() {
        return Err(format!("{field} must contain a host"));
    }
    if !parsed.username().is_empty() || parsed.password().is_some() {
        return Err(format!("{field} must not contain userinfo credentials"));
    }
    Ok(())
}

fn deserialize_addr20<'de, D: serde::Deserializer<'de>>(d: D) -> Result<[u8; 20], D::Error> {
    use serde::de::Error;
    let s: String = Deserialize::deserialize(d)?;
    let s = s.strip_prefix("0x").or_else(|| s.strip_prefix("0X")).unwrap_or(&s);
    let bytes = hex::decode(s).map_err(D::Error::custom)?;
    if bytes.len() != 20 {
        return Err(D::Error::custom(format!(
            "address must be 20 bytes (got {})",
            bytes.len()
        )));
    }
    let mut out = [0u8; 20];
    out.copy_from_slice(&bytes);
    Ok(out)
}
