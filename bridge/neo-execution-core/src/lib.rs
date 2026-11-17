#![no_std]

extern crate alloc;

mod batch;
/// Canonical hashing primitives (transaction ids, state roots, Merkle roots, the
/// 384-byte V2 public-input preimage).
///
/// Public so the SP1 Gateway guest can use the AUTHORITATIVE implementation as
/// the oracle in its cross-crate test: a guest that validated its own public-input
/// reconstruction against a mirror of itself could never notice a layout
/// divergence — that mirror trap is exactly the defect class the 2026-10-21
/// audit found in the 348-vs-352 byte preimage.
pub mod hashing;
mod manifest;
mod native;
mod transaction;
mod types;
mod wire;
mod witness;

pub use batch::{
    compute_batch_transition_with, compute_batch_with, verify_artifact_with,
    verify_decoded_artifact_with,
};
pub use hashing::{
    CONTRACT_BINDING_HASH_DOMAIN, CONTRACT_BINDING_KEY_PREFIX, EVENTS_HASH_DOMAIN,
    FORCED_QUEUE_BINDING_DOMAIN, MAX_FORCED_INCLUSIONS_PER_BATCH, STACK_STATE_MAGIC,
    STORAGE_DELTA_HASH_DOMAIN, contract_binding_hash, contract_binding_key, encode_receipt,
    encode_stack_state, events_hash, forced_queue_binding, hash_block_context, hash_l1_message,
    hash_l1_messages, hash_public_inputs, hash_public_inputs_v1, hash_public_inputs_v2,
    hash_public_inputs_with_forced, hash160, hash256, inventory_hash, keyed_state_root,
    keyed_state_root_from_map, merkle_root, normalize_signed_le, receipt_hash, state_leaf_hash,
    storage_delta_hash,
};
pub use native::{
    NativeCallContextV1, NativeTransitionV1, apply_l1_inbox_v1, bridged_nep17_hash,
    contract_management_key, derive_outbound_roots_v1, governance_hash, l2_bridge_hash,
    l2_message_hash, native_contract_hash, native_emit_message_v1, native_initiate_withdrawal_v1,
    token_management_hash, withdrawal_leaf_preimage,
};
pub use transaction::parse_transaction;
pub use types::*;
pub use wire::{
    CHAIN_CONFIG_SIZE, COMMITMENT_FIXED_SIZE, MAX_EXECUTION_PAYLOAD_BYTES, MAX_MERKLE_DEPTH,
    MAX_NATIVE_EXECUTION_OUTPUT_BYTES, MAX_PROOF_BYTES, MAX_PROOF_WITNESS_ARTIFACT_BYTES,
    MAX_STATE_WITNESS_BYTES, MERKLE_PROOF_HEADER_SIZE, encode_batch_effects, encode_chain_config,
    encode_commitment, encode_execution_payload, encode_merkle_proof,
    encode_native_execution_output, encode_proof_witness_artifact, encode_state_witness,
    parse_batch_effects, parse_chain_config, parse_commitment, parse_execution_payload,
    parse_merkle_proof, parse_native_execution_output, parse_proof_witness_artifact,
    parse_state_witness, verify_merkle_proof,
};
pub use witness::verify_transaction_witnesses;
