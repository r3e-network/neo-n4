use base64::Engine as _;
use base64::engine::general_purpose::STANDARD;
use serde::Deserialize;
use std::sync::atomic::{AtomicU64, Ordering};

use crate::live::json_rpc_types::{JsonRpcRequest, read_json_rpc_response};
use crate::submitter::{InboundSubmission, NeoSubmitter, SubmitterError};

use super::invoke_function_result::InvokeFunctionResult;
use super::{NeoRpcError, NeoRpcSubmitterBuilder, SignAndSend};

/// Live `NeoSubmitter` impl backed by Neo JSON-RPC + an operator-supplied
/// signer.
pub struct NeoRpcSubmitter<S: SignAndSend> {
    pub(super) client: reqwest::blocking::Client,
    pub(super) rpc_url: String,
    pub(super) escrow_address: [u8; 20],
    pub(super) signer: [u8; 20],
    pub(super) sign_and_send: S,
    pub(super) next_request_id: AtomicU64,
}

impl<S: SignAndSend> NeoSubmitter for NeoRpcSubmitter<S> {
    fn submit_inbound(
        &mut self,
        submission: InboundSubmission,
    ) -> Result<[u8; 32], SubmitterError> {
        let req = self.build_invokefunction(&submission)?;
        let resp: InvokeFunctionResult = self.send_rpc("invokefunction", req)?;
        if resp.state != "HALT" {
            return Err(NeoRpcError::Fault(
                resp.exception
                    .unwrap_or_else(|| format!("VM state {} (no exception detail)", resp.state)),
            )
            .into());
        }
        let expected_script = self.build_expected_receive_script(&submission);
        let script_bytes = STANDARD
            .decode(resp.script.trim())
            .map_err(|e| NeoRpcError::Decode(format!("script base64: {e}")))?;
        if script_bytes != expected_script {
            return Err(NeoRpcError::Decode(
                "invokefunction returned script does not match expected receive invocation".into(),
            )
            .into());
        }

        let tx_hash = self.sign_and_send.sign_and_send(&expected_script)?;
        Ok(tx_hash)
    }

    fn is_inbound_consumed(
        &mut self,
        external_chain_id: u32,
        nonce: u64,
    ) -> Result<bool, SubmitterError> {
        let req = self.build_is_inbound_consumed(external_chain_id, nonce);
        let resp: InvokeFunctionResult = self.send_rpc("invokefunction", req)?;
        if resp.state != "HALT" {
            return Err(NeoRpcError::Fault(
                resp.exception
                    .unwrap_or_else(|| format!("VM state {} (no exception detail)", resp.state)),
            )
            .into());
        }
        resp.first_bool()
            .map_err(|e| NeoRpcError::Decode(format!("isInboundConsumed: {e}")).into())
    }
}

impl<S: SignAndSend> NeoRpcSubmitter<S> {
    pub fn builder(
        rpc_url: impl Into<String>,
        escrow_address: [u8; 20],
        signer: [u8; 20],
        sign_and_send: S,
    ) -> NeoRpcSubmitterBuilder<S> {
        NeoRpcSubmitterBuilder::new(rpc_url, escrow_address, signer, sign_and_send)
    }

    pub(super) fn build_expected_receive_script(&self, submission: &InboundSubmission) -> Vec<u8> {
        const CALL_FLAGS_ALL: u8 = 0x0F;
        // First 4 bytes of SHA-256("System.Contract.Call") in wire order.
        const SYSTEM_CONTRACT_CALL: [u8; 4] = [0x62, 0x7d, 0x5b, 0x52];
        let mut script = Vec::with_capacity(
            64 + submission.message_bytes.len() + submission.proof_bytes.len(),
        );
        emit_push_bytes(&mut script, &submission.proof_bytes);
        emit_push_bytes(&mut script, &submission.message_bytes);
        emit_push_u32(&mut script, submission.external_chain_id);
        script.push(0x13); // PUSH3 (arg count)
        script.push(0xC0); // PACK
        script.push(0x10 + CALL_FLAGS_ALL); // PUSH15 (CallFlags.All)
        emit_push_bytes(&mut script, b"receive");
        let escrow_le: [u8; 20] = {
            let mut le = self.escrow_address;
            le.reverse();
            le
        };
        emit_push_bytes(&mut script, &escrow_le);
        script.push(0x41); // SYSCALL
        script.extend_from_slice(&SYSTEM_CONTRACT_CALL);
        script
    }

    pub(super) fn build_invokefunction(
        &self,
        submission: &InboundSubmission,
    ) -> Result<serde_json::Value, NeoRpcError> {
        let escrow_hex = format!("0x{}", hex::encode(self.escrow_address));
        let signer_hex = format!("0x{}", hex::encode(self.signer));

        Ok(serde_json::json!([
            escrow_hex,
            "receive",
            [
                { "type": "Integer", "value": submission.external_chain_id.to_string() },
                { "type": "ByteArray", "value": STANDARD.encode(&submission.message_bytes) },
                { "type": "ByteArray", "value": STANDARD.encode(&submission.proof_bytes) },
            ],
            [
                {
                    "account": signer_hex,
                    "scopes": "CalledByEntry",
                }
            ]
        ]))
    }

    pub(super) fn build_is_inbound_consumed(
        &self,
        external_chain_id: u32,
        nonce: u64,
    ) -> serde_json::Value {
        let escrow_hex = format!("0x{}", hex::encode(self.escrow_address));

        serde_json::json!([
            escrow_hex,
            "isInboundConsumed",
            [
                { "type": "Integer", "value": external_chain_id.to_string() },
                { "type": "Integer", "value": nonce.to_string() },
            ],
        ])
    }

    fn send_rpc<T: for<'de> Deserialize<'de>>(
        &self,
        method: &str,
        params: serde_json::Value,
    ) -> Result<T, NeoRpcError> {
        let req_id = self.next_request_id.fetch_add(1, Ordering::Relaxed);
        let req = JsonRpcRequest {
            jsonrpc: "2.0",
            id: req_id,
            method,
            params,
        };
        let http_resp = self
            .client
            .post(&self.rpc_url)
            .json(&req)
            .send()
            .map_err(|e| NeoRpcError::Http(format!("send: {e}")))?;
        let resp = read_json_rpc_response::<T>(http_resp).map_err(NeoRpcError::Decode)?;
        if let Some(err) = resp.error {
            return Err(NeoRpcError::Rpc {
                code: err.code,
                message: err.message,
            });
        }
        if resp.id != Some(req_id) {
            return Err(NeoRpcError::Decode(format!(
                "response id {:?} != request id {}",
                resp.id, req_id
            )));
        }
        resp.result
            .ok_or_else(|| NeoRpcError::Decode("response has no result and no error".into()))
    }
}

fn emit_push_bytes(out: &mut Vec<u8>, data: &[u8]) {
    let len = data.len();
    if let Ok(n) = u8::try_from(len) {
        out.push(0x0C); // PUSHDATA1
        out.push(n);
    } else if let Ok(n) = u16::try_from(len) {
        out.push(0x0D); // PUSHDATA2
        out.extend_from_slice(&n.to_le_bytes());
    } else {
        out.push(0x0E); // PUSHDATA4
        out.extend_from_slice(&(len as u32).to_le_bytes());
    }
    out.extend_from_slice(data);
}

fn emit_push_u32(out: &mut Vec<u8>, value: u32) {
    if value <= 16 {
        out.push(0x10 + value as u8); // PUSH0..PUSH16
    } else if value <= i8::MAX as u32 {
        out.push(0x00); // PUSHINT8
        out.push(value as u8);
    } else if value <= i16::MAX as u32 {
        out.push(0x01); // PUSHINT16
        out.extend_from_slice(&(value as u16).to_le_bytes());
    } else if value <= i32::MAX as u32 {
        out.push(0x02); // PUSHINT32
        out.extend_from_slice(&value.to_le_bytes());
    } else {
        out.push(0x03); // PUSHINT64 (bit 31 set requires 64-bit signed int)
        out.extend_from_slice(&(value as u64).to_le_bytes());
    }
}
