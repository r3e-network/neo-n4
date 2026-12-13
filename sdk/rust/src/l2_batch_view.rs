use serde::Deserialize;

use crate::ProofType;

#[derive(Debug, Clone, Deserialize)]
pub struct L2BatchView {
    #[serde(rename = "chainId")]
    pub chain_id: u32,
    #[serde(
        rename = "batchNumber",
        deserialize_with = "crate::wire::deserialize_u64"
    )]
    pub batch_number: u64,
    #[serde(
        rename = "firstBlock",
        deserialize_with = "crate::wire::deserialize_u64"
    )]
    pub first_block: u64,
    #[serde(
        rename = "lastBlock",
        deserialize_with = "crate::wire::deserialize_u64"
    )]
    pub last_block: u64,
    #[serde(rename = "preStateRoot")]
    pub pre_state_root: String,
    #[serde(rename = "postStateRoot")]
    pub post_state_root: String,
    #[serde(rename = "txRoot")]
    pub tx_root: String,
    #[serde(rename = "receiptRoot")]
    pub receipt_root: String,
    #[serde(rename = "withdrawalRoot")]
    pub withdrawal_root: String,
    #[serde(rename = "l2ToL1MessageRoot")]
    pub l2_to_l1_message_root: String,
    #[serde(rename = "l2ToL2MessageRoot")]
    pub l2_to_l2_message_root: String,
    #[serde(rename = "daCommitment")]
    pub da_commitment: String,
    #[serde(rename = "publicInputHash")]
    pub public_input_hash: String,
    #[serde(rename = "proofType")]
    pub proof_type: u8,
    #[serde(deserialize_with = "crate::wire::deserialize_hex")]
    pub proof: String,
    #[serde(deserialize_with = "crate::wire::deserialize_hex")]
    pub encoded: String,
}

impl L2BatchView {
    /// Check BatchSerializer's fixed header without allocating a second copy of the proof.
    pub(crate) fn validate_commitment(&self) -> Result<(), &'static str> {
        const FIXED: usize = 321;
        let encoded = crate::wire::unprefixed_hex(&self.encoded);
        let proof = crate::wire::unprefixed_hex(&self.proof);
        if proof.len() > 2 * 1024 * 1024 || encoded.len() != FIXED * 2 + proof.len() {
            return Err("proof length");
        }
        // deserialize_hex has already checked that both strings are ASCII hex.
        let mut header = [0u8; FIXED];
        hex::decode_to_slice(&encoded[..FIXED * 2], &mut header).map_err(|_| "header")?;
        if header[..4] != self.chain_id.to_le_bytes()
            || header[4..12] != self.batch_number.to_le_bytes()
        {
            return Err("chain or batch number");
        }
        if self.last_block < self.first_block
            || header[12..20] != self.first_block.to_le_bytes()
            || header[20..28] != self.last_block.to_le_bytes()
        {
            return Err("block range");
        }
        let mut offset = 28;
        for (name, hash) in [
            ("preStateRoot", &self.pre_state_root),
            ("postStateRoot", &self.post_state_root),
            ("txRoot", &self.tx_root),
            ("receiptRoot", &self.receipt_root),
            ("withdrawalRoot", &self.withdrawal_root),
            ("l2ToL1MessageRoot", &self.l2_to_l1_message_root),
            ("l2ToL2MessageRoot", &self.l2_to_l2_message_root),
            ("daCommitment", &self.da_commitment),
            ("publicInputHash", &self.public_input_hash),
        ] {
            let mut bytes = [0u8; 32];
            hex::decode_to_slice(crate::wire::unprefixed_hex(hash), &mut bytes)
                .map_err(|_| name)?;
            bytes.reverse();
            if header[offset..offset + 32] != bytes {
                return Err(name);
            }
            offset += 32;
        }
        if matches!(self.proof_type(), ProofType::Unknown(_)) || header[offset] != self.proof_type {
            return Err("proof type");
        }
        if header[offset + 1..] != ((proof.len() / 2) as u32).to_le_bytes() {
            return Err("proof length");
        }
        if !encoded[FIXED * 2..].eq_ignore_ascii_case(proof) {
            return Err("proof bytes");
        }
        Ok(())
    }

    pub fn proof_type(&self) -> ProofType {
        ProofType::from_u8(self.proof_type)
    }
}
