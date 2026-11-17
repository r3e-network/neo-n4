use neo_execution_core::{
    CanonicalStackValue, ExecutionError, L1Message, NativeExecutionOutputV1, ProofWitnessArtifact,
    SP1_STATEFUL_NEO_VM_V1_EXECUTION_SEMANTIC_ID, StateEntry, StorageDelta, StorageOperation,
    bridged_nep17_hash, contract_binding_hash, contract_binding_key, contract_management_key,
    encode_execution_payload, encode_native_execution_output, encode_proof_witness_artifact,
    encode_receipt, encode_state_witness, events_hash, forced_queue_binding, hash_l1_messages,
    hash160, hash256, inventory_hash, keyed_state_root, l2_bridge_hash, l2_message_hash,
    parse_native_execution_output, parse_proof_witness_artifact, parse_state_witness,
    storage_delta_hash, token_management_hash,
};

const FIXTURE_HEX: &str = include_str!("fixtures/stateful_batch_v1.hex");
const NATIVE_FIXTURE_HEX: &str = include_str!("fixtures/native_transition_v1.hex");

#[path = "../vk_manifest.rs"]
#[allow(dead_code)]
mod pinned;

fn fixture_bytes() -> Vec<u8> {
    hex::decode(FIXTURE_HEX.split_whitespace().collect::<String>()).expect("fixture hex")
}

fn fixture_artifact() -> ProofWitnessArtifact {
    parse_proof_witness_artifact(&fixture_bytes()).expect("fixture artifact")
}

fn native_fixture_bytes() -> Vec<u8> {
    hex::decode(NATIVE_FIXTURE_HEX.split_whitespace().collect::<String>())
        .expect("native fixture hex")
}

fn encode(artifact: &ProofWitnessArtifact) -> Vec<u8> {
    encode_proof_witness_artifact(artifact).expect("artifact encoding")
}

fn refresh_contract_binding(artifact: &mut ProofWitnessArtifact) {
    let contract = &artifact.state_witness.contracts[0];
    let key = contract_binding_key(&contract.hash);
    let value = contract_binding_hash(
        contract.id,
        &contract.hash,
        &contract.script,
        &contract.manifest_bytes,
    );
    let entry = artifact
        .state_witness
        .entries
        .iter_mut()
        .find(|entry| entry.key == key)
        .expect("contract binding entry");
    entry.value = value.to_vec();
}

fn recompute_claims(artifact: &mut ProofWitnessArtifact) {
    artifact.execution_payload.pre_state_root = keyed_state_root(&artifact.state_witness.entries);
    let mut computed =
        neo_zkvm_guest::compute_batch(&artifact.execution_payload, &artifact.state_witness)
            .expect("batch recomputation");
    artifact.payload_bytes =
        encode_execution_payload(&artifact.execution_payload).expect("payload encoding");
    artifact.da_commitment = hash256(&artifact.payload_bytes);
    computed.public_inputs.da_commitment = artifact.da_commitment;
    artifact.execution_result = computed.execution_result;
    artifact.effects = computed.effects;
    artifact.effects_bytes = computed.effects_bytes;
    artifact.public_inputs = computed.public_inputs;
}

fn migrate_legacy_fixture() -> ProofWitnessArtifact {
    // Test-only migration: authenticate the historical envelope, append the empty-queue binding
    // to its 352-byte public inputs, then replay the payload. Production parsing remains V2-only.
    const CONTENT_HASH_DOMAIN: &[u8] = b"neo-n4/proof-witness/v1\0";
    let legacy = fixture_bytes();
    if let Ok(mut current) = parse_proof_witness_artifact(&legacy) {
        recompute_claims(&mut current);
        return current;
    }
    let body_len = legacy.len().checked_sub(32).expect("legacy artifact body");
    let mut content = content_domain_with_body(CONTENT_HASH_DOMAIN, &legacy[..body_len]);
    assert_eq!(hash256(&content), legacy[body_len..]);
    assert_eq!(&legacy[legacy.len() - 36..body_len], &[0u8; 4]);
    let chain_id = u32::from_le_bytes(legacy[80..84].try_into().expect("chain id"));
    let mut body = legacy[..body_len].to_vec();
    body.extend_from_slice(&forced_queue_binding(chain_id, &[]).expect("empty queue binding"));
    content = content_domain_with_body(CONTENT_HASH_DOMAIN, &body);
    body.extend_from_slice(&hash256(&content));
    let mut artifact = parse_proof_witness_artifact(&body).expect("migrated artifact");
    recompute_claims(&mut artifact);
    artifact
}

fn content_domain_with_body(domain: &[u8], body: &[u8]) -> Vec<u8> {
    let mut content = Vec::with_capacity(domain.len() + body.len());
    content.extend_from_slice(domain);
    content.extend_from_slice(body);
    content
}

fn refresh_da_claim(artifact: &mut ProofWitnessArtifact) {
    artifact.payload_bytes =
        encode_execution_payload(&artifact.execution_payload).expect("payload encoding");
    artifact.da_commitment = hash256(&artifact.payload_bytes);
    artifact.public_inputs.da_commitment = artifact.da_commitment;
}

fn refresh_pre_state_claim(artifact: &mut ProofWitnessArtifact) {
    artifact.execution_payload.pre_state_root = keyed_state_root(&artifact.state_witness.entries);
    artifact.public_inputs.pre_state_root = artifact.execution_payload.pre_state_root;
    refresh_da_claim(artifact);
}

#[test]
fn regen_stateful_fixture_in_fork_dialect() {
    // Explicit one-shot migration from the historical 352-byte empty-queue public-input domain.
    // The migrated claims come from a real execution, never from re-labelling a V1 artifact as V2.
    if std::env::var_os("NEO4_REGEN_FIXTURES").is_none() {
        return;
    }
    let mut artifact = migrate_legacy_fixture();
    // The fixture carries the guest program's VK id; refresh it from the pinned
    // manifest so the golden round-trip assertion tracks the current program.
    artifact.verification_key_id = pinned::PINNED_BATCH_VK_BYTES32;
    let encoded = encode(&artifact);
    std::fs::write(
        "tests/fixtures/stateful_batch_v1.hex",
        hex::encode(&encoded),
    )
    .expect("write stateful fixture");
}

#[test]
fn regen_native_output_fixture_in_fork_dialect() {
    // Companion to regen_stateful_fixture_in_fork_dialect: the C# golden-binding test
    // (UT_Sp1NativeExecutionOutputSerializer.RustGoldenFixture_...) pins the native
    // output fixture against the stateful batch fixture byte for byte, so both must
    // be regenerated from the same fork-dialect artifact. Run with
    // NEO4_REGEN_FIXTURES=1.
    if std::env::var_os("NEO4_REGEN_FIXTURES").is_none() {
        return;
    }
    let artifact = fixture_artifact();
    let payload_bytes = encode_execution_payload(&artifact.execution_payload).unwrap();
    let state_witness_bytes = encode_state_witness(&artifact.state_witness).unwrap();
    let transition = neo_zkvm_guest::compute_batch_transition(
        &artifact.execution_payload,
        &artifact.state_witness,
    )
    .unwrap();
    let output = NativeExecutionOutputV1 {
        request_payload_hash: hash256(&payload_bytes),
        request_state_witness_hash: hash256(&state_witness_bytes),
        execution_semantic_id: SP1_STATEFUL_NEO_VM_V1_EXECUTION_SEMANTIC_ID,
        execution_result: transition.batch.execution_result,
        effects_bytes: transition.batch.effects_bytes,
        post_state_witness_bytes: transition.post_state_witness_bytes,
        public_input_hash: transition.batch.public_input_hash,
    };
    let encoded = encode_native_execution_output(&output).unwrap();
    std::fs::write(
        "tests/fixtures/native_execution_output_v1.hex",
        hex::encode(&encoded),
    )
    .expect("write native output fixture");
}

#[test]
fn golden_fixture_round_trips_and_executes_statefully() {
    let bytes = fixture_bytes();
    let artifact = fixture_artifact();
    let result = neo_zkvm_guest::execute_batch(&bytes).expect("stateful fixture execution");
    assert_eq!(encode(&artifact), bytes);
    assert_eq!(
        artifact.verification_key_id,
        pinned::PINNED_BATCH_VK_BYTES32
    );
    assert_eq!(
        result.post_state_root,
        artifact.execution_result.post_state_root
    );
    assert_ne!(
        result.post_state_root,
        artifact.execution_payload.pre_state_root
    );
    assert_eq!(artifact.effects.transactions.len(), 1);
    let transaction = &artifact.effects.transactions[0];
    assert!(transaction.receipt.success);
    assert_eq!(encode_receipt(&transaction.receipt).len(), 105);
    assert_eq!(transaction.storage_deltas.len(), 2);
    assert_eq!(transaction.events.len(), 2);
    assert_eq!(
        transaction.storage_deltas[0].new_value.as_deref(),
        Some(b"one".as_slice())
    );
    assert_eq!(
        transaction.storage_deltas[1].old_value.as_deref(),
        Some(b"old".as_slice())
    );
    assert_eq!(
        transaction.storage_deltas[1].new_value.as_deref(),
        Some(b"new".as_slice())
    );
    assert_eq!(transaction.events[0].name, "Updated");
    assert_eq!(transaction.events[1].name, "Updated");
}

#[test]
fn native_execution_output_binds_request_and_complete_post_state() {
    let artifact = fixture_artifact();
    let payload_bytes = encode_execution_payload(&artifact.execution_payload).unwrap();
    let state_witness_bytes = encode_state_witness(&artifact.state_witness).unwrap();
    let transition = neo_zkvm_guest::compute_batch_transition(
        &artifact.execution_payload,
        &artifact.state_witness,
    )
    .unwrap();
    let output = NativeExecutionOutputV1 {
        request_payload_hash: hash256(&payload_bytes),
        request_state_witness_hash: hash256(&state_witness_bytes),
        execution_semantic_id: SP1_STATEFUL_NEO_VM_V1_EXECUTION_SEMANTIC_ID,
        execution_result: transition.batch.execution_result,
        effects_bytes: transition.batch.effects_bytes,
        post_state_witness_bytes: transition.post_state_witness_bytes,
        public_input_hash: transition.batch.public_input_hash,
    };

    let encoded = encode_native_execution_output(&output).unwrap();
    let decoded = parse_native_execution_output(&encoded).unwrap();
    let post_state = parse_state_witness(&decoded.post_state_witness_bytes).unwrap();

    assert_eq!(decoded, output);
    assert_eq!(
        keyed_state_root(&post_state.entries),
        decoded.execution_result.post_state_root
    );
    assert_ne!(
        decoded.execution_result.post_state_root,
        artifact.execution_payload.pre_state_root
    );

    let last = encoded.len() - 1;
    let mut tampered = encoded;
    tampered[last] ^= 1;
    assert!(matches!(
        parse_native_execution_output(&tampered),
        Err(ExecutionError::Invalid(
            "native execution output content hash"
        ))
    ));
}

#[test]
fn storage_and_event_v1_bind_order_and_full_parameters() {
    let artifact = fixture_artifact();
    let transaction = &artifact.effects.transactions[0];
    let mut reversed_deltas = transaction.storage_deltas.clone();
    reversed_deltas.reverse();
    assert_ne!(
        storage_delta_hash(&transaction.storage_deltas),
        storage_delta_hash(&reversed_deltas)
    );

    let mut reversed_events = transaction.events.clone();
    reversed_events.reverse();
    assert_ne!(
        events_hash(&transaction.events).unwrap(),
        events_hash(&reversed_events).unwrap()
    );
    let mut parameter_tamper = transaction.events.clone();
    parameter_tamper[0].state =
        CanonicalStackValue::Array(vec![CanonicalStackValue::ByteString(b"tampered".to_vec())]);
    assert_ne!(
        events_hash(&transaction.events).unwrap(),
        events_hash(&parameter_tamper).unwrap()
    );
}

#[test]
fn noncanonical_storage_order_is_rejected() {
    let mut artifact = fixture_artifact();
    artifact.effects.transactions[0].storage_deltas.reverse();
    let error = encode_proof_witness_artifact(&artifact).unwrap_err();
    assert!(matches!(error, ExecutionError::Invalid("storage delta")));
}

#[test]
fn event_order_and_parameter_tampering_are_rejected_by_execution() {
    let mut event_order = fixture_artifact();
    event_order.effects.transactions[0].events.reverse();
    let error = neo_zkvm_guest::execute_batch(&encode(&event_order)).unwrap_err();
    assert!(matches!(
        error,
        ExecutionError::ClaimMismatch("canonical effects")
    ));

    let mut event_parameter = fixture_artifact();
    event_parameter.effects.transactions[0].events[0].state =
        CanonicalStackValue::Array(vec![CanonicalStackValue::ByteString(b"tampered".to_vec())]);
    let error = neo_zkvm_guest::execute_batch(&encode(&event_parameter)).unwrap_err();
    assert!(matches!(
        error,
        ExecutionError::ClaimMismatch("canonical effects")
    ));
}

#[test]
fn pre_state_and_contract_witness_tampering_are_rejected() {
    let mut pre_state = fixture_artifact();
    let storage_entry = pre_state
        .state_witness
        .entries
        .iter_mut()
        .find(|entry| entry.key.ends_with(b"counter"))
        .expect("counter entry");
    storage_entry.value = b"forged".to_vec();
    let error = neo_zkvm_guest::execute_batch(&encode(&pre_state)).unwrap_err();
    assert!(matches!(error, ExecutionError::Invalid("pre-state root")));

    let mut code_witness = fixture_artifact();
    code_witness.state_witness.contracts[0].script[0] ^= 1;
    refresh_contract_binding(&mut code_witness);
    let error = neo_zkvm_guest::execute_batch(&encode(&code_witness)).unwrap_err();
    assert!(matches!(error, ExecutionError::Invalid("pre-state root")));
}

#[test]
fn root_receipt_and_transaction_tampering_are_rejected() {
    let mut post_root = fixture_artifact();
    post_root.execution_result.post_state_root[0] ^= 1;
    post_root.public_inputs.post_state_root = post_root.execution_result.post_state_root;
    let error = neo_zkvm_guest::execute_batch(&encode(&post_root)).unwrap_err();
    assert!(matches!(
        error,
        ExecutionError::ClaimMismatch("execution result")
    ));

    let mut receipt = fixture_artifact();
    receipt.effects.transactions[0].receipt.gas_consumed += 1;
    let error = neo_zkvm_guest::execute_batch(&encode(&receipt)).unwrap_err();
    assert!(matches!(
        error,
        ExecutionError::ClaimMismatch("canonical effects")
    ));

    let mut transaction = fixture_artifact();
    let bytes = &mut transaction.execution_payload.transactions[0];
    let position = bytes
        .windows(5)
        .position(|window| window == b"store")
        .expect("method name");
    // Tampering the script changes the unsigned preimage, which invalidates the signer's
    // signature — the tampered transaction is rejected at witness verification (fatal), not
    // merely at execution-result comparison.
    bytes[position] = b'S';
    refresh_da_claim(&mut transaction);
    let error = neo_zkvm_guest::execute_batch(&encode(&transaction)).unwrap_err();
    assert!(matches!(
        error,
        ExecutionError::Invalid("transaction witness")
    ));
}

#[test]
fn malformed_full_transaction_terminates_the_batch() {
    let mut artifact = fixture_artifact();
    artifact.execution_payload.transactions[0].pop();
    refresh_da_claim(&mut artifact);
    let error = neo_zkvm_guest::execute_batch(&encode(&artifact)).unwrap_err();
    assert!(matches!(error, ExecutionError::Truncated));
}

#[test]
fn fault_rolls_back_storage_and_events() {
    let mut artifact = fixture_artifact();
    artifact.state_witness.contracts[0].script = fault_after_write_script();
    refresh_contract_binding(&mut artifact);
    recompute_claims(&mut artifact);
    let encoded = encode(&artifact);
    let result = neo_zkvm_guest::execute_batch(&encoded).expect("FAULT batch is valid");
    let effects = &artifact.effects.transactions[0];

    assert!(!effects.receipt.success);
    assert!(effects.storage_deltas.is_empty());
    assert!(effects.events.is_empty());
    assert_eq!(effects.receipt.storage_delta_hash, [0u8; 32]);
    assert_eq!(effects.receipt.events_hash, [0u8; 32]);
    assert_eq!(
        result.post_state_root,
        artifact.execution_payload.pre_state_root
    );
}

#[test]
fn unknown_consensus_syscall_fails_closed() {
    let mut artifact = fixture_artifact();
    artifact.state_witness.contracts[0].script = vec![0x41, 0xde, 0xad, 0xbe, 0xef, 0x40];
    refresh_contract_binding(&mut artifact);
    recompute_claims(&mut artifact);
    let encoded = encode(&artifact);
    neo_zkvm_guest::execute_batch(&encoded).expect("fail-closed receipt is provable");
    assert!(!artifact.effects.transactions[0].receipt.success);
    assert_eq!(
        artifact.execution_result.post_state_root,
        artifact.execution_payload.pre_state_root
    );
}

#[test]
fn non_empty_l1_inbox_executes_native_deposit_and_rejects_tampering() {
    let mut artifact = fixture_artifact();
    let binding = artifact
        .state_witness
        .entries
        .iter()
        .find(|entry| {
            entry
                .key
                .starts_with(neo_execution_core::CONTRACT_BINDING_KEY_PREFIX)
        })
        .expect("fixture contract binding")
        .clone();
    artifact.state_witness.entries = deposit_state_entries();
    artifact.state_witness.entries.push(binding);
    artifact
        .state_witness
        .entries
        .sort_by(|left, right| left.key.cmp(&right.key));
    artifact.execution_payload.l1_messages = vec![deposit_message()];
    artifact.execution_payload.transactions = vec![transaction(
        vec![0x40],
        artifact.execution_payload.block_context.network,
    )];
    recompute_claims(&mut artifact);

    assert_eq!(
        artifact.execution_payload.pre_state_root,
        hex32("97a91f19828e53b4b04e2a012fa5879f04fe2216efa7b1c857b0e2ccb9817a7a")
    );
    assert_eq!(
        artifact.execution_result.post_state_root,
        hex32("b4e6a5f1d64e621a0ebea61187c65de599416d59a8db3147989d0d62f22670eb")
    );
    assert_ne!(artifact.public_inputs.l1_message_hash, [0u8; 32]);
    let result = neo_zkvm_guest::execute_batch(&encode(&artifact)).expect("deposit executes");
    assert_eq!(
        result.post_state_root,
        artifact.execution_result.post_state_root
    );

    let mut replay = artifact.clone();
    replay.state_witness.entries.push(StateEntry {
        key: native_key(-104, 0x02, &[&0u32.to_le_bytes(), &7u64.to_le_bytes()]),
        value: vec![1],
    });
    replay
        .state_witness
        .entries
        .sort_by(|left, right| left.key.cmp(&right.key));
    refresh_pre_state_claim(&mut replay);
    assert!(matches!(
        neo_zkvm_guest::execute_batch(&encode(&replay)),
        Err(ExecutionError::Invalid("deposit replay"))
    ));

    let mut wrong_source = artifact.clone();
    wrong_source.execution_payload.l1_messages[0].source_chain_id = 1;
    assert!(matches!(
        encode_execution_payload(&wrong_source.execution_payload),
        Err(ExecutionError::Invalid("L1 message routing"))
    ));

    let mut mapping = artifact.clone();
    let mapping_entry = mapping
        .state_witness
        .entries
        .iter_mut()
        .find(|entry| entry.key.starts_with(&(-104i32).to_le_bytes()) && entry.key[4] == 0x01)
        .expect("mapping entry");
    mapping_entry.value[21] = 19;
    refresh_pre_state_claim(&mut mapping);
    assert!(matches!(
        neo_zkvm_guest::execute_batch(&encode(&mapping)),
        Err(ExecutionError::Invalid("L2 bridge asset mapping"))
    ));

    let mut message_hash = artifact.clone();
    message_hash.public_inputs.l1_message_hash[0] ^= 1;
    assert!(matches!(
        encode_proof_witness_artifact(&message_hash),
        Err(ExecutionError::Invalid("public input claims"))
    ));

    let mut unsupported = artifact.clone();
    unsupported.execution_payload.l1_messages[0].message_type = 2;
    unsupported.public_inputs.l1_message_hash =
        hash_l1_messages(&unsupported.execution_payload.l1_messages);
    refresh_da_claim(&mut unsupported);
    assert!(matches!(
        neo_zkvm_guest::execute_batch(&encode(&unsupported)),
        Err(ExecutionError::Unsupported("L1 inbox message type V1"))
    ));
}

#[test]
fn native_message_execution_produces_nonzero_bound_outbox_root() {
    let mut artifact = fixture_artifact();
    artifact.state_witness.entries.extend([
        StateEntry {
            key: contract_management_key(&l2_message_hash()),
            value: b"native".to_vec(),
        },
        StateEntry {
            key: native_key(-103, 0x03, &[]),
            value: vec![0x4b, 0x04],
        },
    ]);
    artifact
        .state_witness
        .entries
        .sort_by(|left, right| left.key.cmp(&right.key));
    artifact.execution_payload.transactions = vec![transaction(
        native_message_script(),
        artifact.execution_payload.block_context.network,
    )];
    recompute_claims(&mut artifact);

    let effects = &artifact.effects.transactions[0];
    assert!(effects.receipt.success);
    assert_eq!(effects.events.len(), 1);
    assert_eq!(effects.events[0].script_hash, l2_message_hash());
    assert_eq!(effects.events[0].name, "MessageEmitted");
    assert_ne!(artifact.execution_result.l2_to_l1_message_root, [0u8; 32]);
    assert_eq!(artifact.execution_result.l2_to_l2_message_root, [0u8; 32]);
    neo_zkvm_guest::execute_batch(&encode(&artifact)).expect("native message executes");

    let mut tampered = artifact.clone();
    tampered.execution_result.l2_to_l1_message_root[0] ^= 1;
    tampered.public_inputs.l2_to_l1_message_root = tampered.execution_result.l2_to_l1_message_root;
    assert!(matches!(
        neo_zkvm_guest::execute_batch(&encode(&tampered)),
        Err(ExecutionError::ClaimMismatch("execution result"))
    ));
}

#[test]
fn native_withdrawal_execution_burns_native_balance_and_binds_root() {
    let script = native_withdrawal_script();
    let sender = hash160(&script);
    let l2_asset = bridged_asset();
    let l1_asset = [0x22; 20];
    let mut entries = native_contract_entries();
    entries.extend([
        StateEntry {
            key: native_key(-109, 0xfe, &[]),
            value: l2_bridge_hash().to_vec(),
        },
        StateEntry {
            key: native_key(-104, 0x04, &[&l2_asset]),
            value: [l1_asset.as_slice(), &[6, 8]].concat(),
        },
        StateEntry {
            key: native_key(-12, 0x0a, &[&l2_asset]),
            value: token_state_bytes(20_000),
        },
        StateEntry {
            key: native_key(-12, 0x0c, &[&sender, &l2_asset]),
            value: account_state_bytes(12_300),
        },
    ]);
    entries.sort_by(|left, right| left.key.cmp(&right.key));

    let mut artifact = fixture_artifact();
    let binding = artifact
        .state_witness
        .entries
        .iter()
        .find(|entry| {
            entry
                .key
                .starts_with(neo_execution_core::CONTRACT_BINDING_KEY_PREFIX)
        })
        .expect("fixture contract binding")
        .clone();
    entries.push(binding);
    entries.sort_by(|left, right| left.key.cmp(&right.key));
    artifact.state_witness.entries = entries;
    artifact.execution_payload.l1_messages.clear();
    artifact.execution_payload.transactions = vec![transaction(
        script,
        artifact.execution_payload.block_context.network,
    )];
    recompute_claims(&mut artifact);

    let effects = &artifact.effects.transactions[0];
    assert!(effects.receipt.success);
    assert_eq!(effects.events.len(), 2);
    assert_eq!(effects.events[1].script_hash, l2_bridge_hash());
    assert_eq!(effects.events[1].name, "WithdrawalEmitted");
    assert_ne!(artifact.execution_result.withdrawal_root, [0u8; 32]);
    assert!(effects.storage_deltas.iter().any(|delta| {
        delta.key == native_key(-12, 0x0c, &[&sender, &l2_asset]) && delta.new_value.is_none()
    }));
    neo_zkvm_guest::execute_batch(&encode(&artifact)).expect("native withdrawal executes");

    let mut tampered = artifact.clone();
    tampered.execution_result.withdrawal_root[0] ^= 1;
    tampered.public_inputs.withdrawal_root = tampered.execution_result.withdrawal_root;
    assert!(matches!(
        neo_zkvm_guest::execute_batch(&encode(&tampered)),
        Err(ExecutionError::ClaimMismatch("execution result"))
    ));
}

#[test]
fn native_batch_fixture_executes_non_empty_inbox_and_outboxes() {
    let artifact = native_batch_artifact();
    let encoded = encode(&artifact);
    if std::env::var_os("NEO4_REGEN_FIXTURES").is_some() {
        std::fs::write(
            "tests/fixtures/native_transition_v1.hex",
            hex::encode(&encoded),
        )
        .expect("write native_transition fixture");
        return;
    }
    assert_eq!(encoded, native_fixture_bytes());
    neo_zkvm_guest::execute_batch(&encoded).expect("native fixture executes");
    assert_ne!(artifact.execution_result.withdrawal_root, [0u8; 32]);
    assert_ne!(artifact.execution_result.l2_to_l1_message_root, [0u8; 32]);
    assert_ne!(artifact.public_inputs.l1_message_hash, [0u8; 32]);
}

fn fault_after_write_script() -> Vec<u8> {
    let mut script = vec![0x0c, 3];
    script.extend_from_slice(b"bad");
    script.extend_from_slice(&[0x0c, 7]);
    script.extend_from_slice(b"counter");
    script.extend_from_slice(&[0x41, 0x39, 0x0c, 0xe3, 0x0a]);
    script.push(0x38);
    script
}

#[test]
fn storage_transition_hash_binds_presence_and_operation() {
    let original = StorageDelta {
        key: b"key".to_vec(),
        operation: StorageOperation::Update,
        old_value: Some(b"old".to_vec()),
        new_value: Some(b"new".to_vec()),
    };
    let mut changed = original.clone();
    changed.operation = StorageOperation::Add;
    changed.old_value = None;
    assert_ne!(
        storage_delta_hash(&[original]),
        storage_delta_hash(&[changed])
    );
}

fn deposit_state_entries() -> Vec<StateEntry> {
    let l1_asset = [0x22; 20];
    let l2_asset = bridged_asset();
    let mut entries = native_contract_entries();
    entries.extend([
        StateEntry {
            key: native_key(-109, 0xfe, &[]),
            value: l2_bridge_hash().to_vec(),
        },
        StateEntry {
            key: native_key(-104, 0x01, &[&l1_asset]),
            value: [l2_asset.as_slice(), &[6, 8]].concat(),
        },
        StateEntry {
            key: native_key(-12, 0x0a, &[&l2_asset]),
            value: token_state_bytes(5),
        },
    ]);
    entries.sort_by(|left, right| left.key.cmp(&right.key));
    entries
}

fn native_batch_artifact() -> ProofWitnessArtifact {
    let message_script = native_message_script();
    let withdrawal_script = native_withdrawal_script();
    let withdrawal_sender = hash160(&withdrawal_script);
    let l2_asset = bridged_asset();
    let l1_asset = [0x22; 20];
    let mut artifact = fixture_artifact();
    let binding = artifact
        .state_witness
        .entries
        .iter()
        .find(|entry| {
            entry
                .key
                .starts_with(neo_execution_core::CONTRACT_BINDING_KEY_PREFIX)
        })
        .expect("fixture contract binding")
        .clone();
    let mut entries = deposit_state_entries();
    entries
        .iter_mut()
        .find(|entry| entry.key.starts_with(&(-12i32).to_le_bytes()) && entry.key[4] == 0x0a)
        .expect("token state")
        .value = token_state_bytes(20_000);
    entries.extend([
        binding,
        StateEntry {
            key: contract_management_key(&l2_message_hash()),
            value: b"native".to_vec(),
        },
        StateEntry {
            key: native_key(-103, 0x03, &[]),
            value: vec![0x4b, 0x04],
        },
        StateEntry {
            key: native_key(-104, 0x04, &[&l2_asset]),
            value: [l1_asset.as_slice(), &[6, 8]].concat(),
        },
        StateEntry {
            key: native_key(-12, 0x0c, &[&withdrawal_sender, &l2_asset]),
            value: account_state_bytes(12_300),
        },
    ]);
    entries.sort_by(|left, right| left.key.cmp(&right.key));
    artifact.state_witness.entries = entries;
    artifact.execution_payload.l1_messages = vec![deposit_message()];
    artifact.execution_payload.transactions = vec![
        transaction(
            message_script,
            artifact.execution_payload.block_context.network,
        ),
        transaction_with_nonce(
            withdrawal_script,
            8,
            artifact.execution_payload.block_context.network,
        ),
    ];
    artifact.da_evidence = b"native_transition_v1-evidence-v1".to_vec();
    recompute_claims(&mut artifact);
    artifact
}

fn native_contract_entries() -> Vec<StateEntry> {
    [
        l2_bridge_hash(),
        bridged_nep17_hash(),
        token_management_hash(),
    ]
    .into_iter()
    .map(|hash| StateEntry {
        key: contract_management_key(&hash),
        value: b"native".to_vec(),
    })
    .collect()
}

fn deposit_message() -> L1Message {
    let amount = [0x40, 0xe2, 0x01];
    let mut payload = [0x22; 20].to_vec();
    payload.extend_from_slice(&[0x33; 20]);
    payload.extend_from_slice(&(amount.len() as i32).to_le_bytes());
    payload.extend_from_slice(&amount);
    L1Message {
        source_chain_id: 0,
        target_chain_id: 1099,
        nonce: 7,
        sender: [0x11; 20],
        receiver: l2_bridge_hash(),
        message_type: 0,
        payload,
    }
}

fn native_message_script() -> Vec<u8> {
    let mut script = Vec::new();
    push_bytes(&mut script, b"guest-message");
    push_integer(&mut script, 2);
    push_bytes(&mut script, &[0x55; 20]);
    push_integer(&mut script, 0);
    push_integer(&mut script, 4);
    script.push(0xc0);
    push_integer(&mut script, 15);
    push_bytes(&mut script, b"emitMessage");
    push_bytes(&mut script, &l2_message_hash());
    script.extend_from_slice(&[0x41, 0x62, 0x7d, 0x5b, 0x52, 0x40]);
    script
}

fn native_withdrawal_script() -> Vec<u8> {
    let mut script = Vec::new();
    push_bytes(&mut script, &[0x77; 20]);
    push_integer(&mut script, 12_300);
    push_bytes(&mut script, &bridged_asset());
    push_integer(&mut script, 3);
    script.push(0xc0);
    push_integer(&mut script, 15);
    push_bytes(&mut script, b"initiateWithdrawal");
    push_bytes(&mut script, &l2_bridge_hash());
    script.extend_from_slice(&[0x41, 0x62, 0x7d, 0x5b, 0x52, 0x40]);
    script
}

fn transaction(script: Vec<u8>, network: u32) -> Vec<u8> {
    transaction_with_nonce(script, 7, network)
}

/// Deterministic test signing key (scalar 42) — fixed so regenerated fixtures stay stable.
fn signing_key() -> p256::ecdsa::SigningKey {
    p256::ecdsa::SigningKey::from_bytes(&[42u8; 32].into()).expect("valid signing key")
}

/// A standard-account transaction: the signer is a real EOA whose account is Hash160 of the
/// single-signature verification script, and the invocation carries a valid ECDSA/secp256r1
/// signature over `SHA256(network ‖ txHash)` (the Neo sign data). The acting contract stays the
/// transaction script (`hash160(script)`), independent of the signer, matching how a user
/// authorizes a contract call on Neo N3.
fn transaction_with_nonce(script: Vec<u8>, nonce: u32, network: u32) -> Vec<u8> {
    use sha2::Digest;
    let key = signing_key();
    let pubkey = key
        .verifying_key()
        .to_encoded_point(true)
        .as_bytes()
        .to_vec();

    // Fork-VM dialect witness: PUSHDATA1(0x0C) length-prefixed push (the fork replaced
    // stock-N3 PUSHBYTES1..75 with PUSHDATA1/2/4, so 0x21 is NOP here — see
    // witness.rs for the dialect anchor against the C# ScriptBuilder output).
    let mut verification = Vec::with_capacity(40);
    verification.push(0x0C);
    verification.push(0x21); // length: 33
    verification.extend_from_slice(&pubkey);
    verification.push(0x41);
    verification.extend_from_slice(&[0x56, 0xe7, 0xb3, 0x27]); // System.Crypto.CheckSig
    let account = hash160(&verification);

    let mut unsigned = Vec::new();
    unsigned.push(0);
    unsigned.extend_from_slice(&nonce.to_le_bytes());
    unsigned.extend_from_slice(&0i64.to_le_bytes());
    unsigned.extend_from_slice(&0i64.to_le_bytes());
    unsigned.extend_from_slice(&5000u32.to_le_bytes());
    unsigned.push(1);
    unsigned.extend_from_slice(&account);
    unsigned.push(0x80);
    unsigned.push(0);
    unsigned.push(u8::try_from(script.len()).expect("test script length"));
    unsigned.extend_from_slice(&script);

    let mut hasher = sha2::Sha256::new();
    hasher.update(network.to_le_bytes());
    hasher.update(inventory_hash(&unsigned));
    let (signature, _) = key
        .sign_prehash_recoverable(&hasher.finalize())
        .expect("sign");

    let mut transaction = unsigned;
    // Invocation frame in the fork dialect: PUSHDATA1 0x40 <64-byte signature>.
    transaction.extend_from_slice(&[1, 66, 0x0C, 0x40]);
    let sig_bytes: [u8; 64] = signature.to_bytes().into();
    transaction.extend_from_slice(&sig_bytes);
    transaction.push(verification.len() as u8);
    transaction.extend_from_slice(&verification);
    transaction
}

fn push_bytes(script: &mut Vec<u8>, value: &[u8]) {
    script.extend_from_slice(&[0x0c, u8::try_from(value.len()).expect("test byte string")]);
    script.extend_from_slice(value);
}

fn push_integer(script: &mut Vec<u8>, value: i16) {
    if (0..=16).contains(&value) {
        script.push(0x10 + value as u8);
    } else if (-128..=127).contains(&value) {
        script.extend_from_slice(&[0x00, value as i8 as u8]);
    } else {
        script.push(0x01);
        script.extend_from_slice(&value.to_le_bytes());
    }
}

fn bridged_asset() -> [u8; 20] {
    let mut preimage = bridged_nep17_hash().to_vec();
    preimage.extend_from_slice(b"Wrapped GAS");
    hash160(&preimage)
}

fn token_state_bytes(total_supply: u64) -> Vec<u8> {
    let mut bytes = vec![0x41, 7];
    append_integer(&mut bytes, 1);
    append_bytes(&mut bytes, &bridged_nep17_hash());
    append_bytes(&mut bytes, b"Wrapped GAS");
    append_bytes(&mut bytes, b"WGAS");
    append_integer(&mut bytes, 8);
    append_integer(&mut bytes, total_supply);
    append_integer(&mut bytes, 1_000_000_000);
    bytes
}

fn account_state_bytes(balance: u64) -> Vec<u8> {
    let mut bytes = vec![0x41, 1];
    append_integer(&mut bytes, balance);
    bytes
}

fn append_integer(bytes: &mut Vec<u8>, value: u64) {
    let mut encoded = value.to_le_bytes().to_vec();
    while encoded.len() > 1 && encoded.last() == Some(&0) && encoded[encoded.len() - 2] & 0x80 == 0
    {
        encoded.pop();
    }
    bytes.push(0x21);
    bytes.push(encoded.len() as u8);
    bytes.extend_from_slice(&encoded);
}

fn append_bytes(bytes: &mut Vec<u8>, value: &[u8]) {
    bytes.extend_from_slice(&[0x28, value.len() as u8]);
    bytes.extend_from_slice(value);
}

fn native_key(contract_id: i32, prefix: u8, parts: &[&[u8]]) -> Vec<u8> {
    let mut key = contract_id.to_le_bytes().to_vec();
    key.push(prefix);
    for part in parts {
        key.extend_from_slice(part);
    }
    key
}

fn hex32(value: &str) -> [u8; 32] {
    hex::decode(value)
        .expect("test hash")
        .try_into()
        .expect("32-byte hash")
}
