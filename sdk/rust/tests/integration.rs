//! Integration tests using mockito for the in-process HTTP stub.
//! Mirrors the .NET / TS SDK test patterns: stub canned JSON-RPC responses,
//! exercise the full request/response cycle.

use mockito::Server;
use neo_n4_sdk::*;

fn rpc_response(id: i64, result: serde_json::Value) -> String {
    serde_json::json!({
        "jsonrpc": "2.0",
        "id": id,
        "result": result,
    })
    .to_string()
}

fn rpc_error(id: i64, code: i32, message: &str) -> String {
    serde_json::json!({
        "jsonrpc": "2.0",
        "id": id,
        "error": { "code": code, "message": message },
    })
    .to_string()
}

#[test]
fn ctor_rejects_zero_chain_id() {
    let err = L2RpcClient::new("http://x.example", 0).unwrap_err();
    assert!(matches!(err, L2RpcError::Protocol { .. }));
}

#[test]
fn ctor_rejects_non_http_scheme() {
    let err = L2RpcClient::new("ftp://x.example", 1).unwrap_err();
    assert!(matches!(err, L2RpcError::Protocol { .. }));
}

#[test]
fn ctor_rejects_invalid_url() {
    let err = L2RpcClient::new("not-a-url", 1).unwrap_err();
    assert!(matches!(err, L2RpcError::Protocol { .. }));
}

#[tokio::test]
async fn get_latest_state_root_returns_string() {
    let mut server = Server::new_async().await;
    let mock = server
        .mock("POST", "/")
        .with_status(200)
        .with_header("content-type", "application/json")
        .with_body(rpc_response(1, serde_json::json!("0xabc")))
        .create_async()
        .await;

    let client = L2RpcClient::new(server.url(), 1099).unwrap();
    let got = client.get_latest_state_root().await.unwrap();
    assert_eq!(got, "0xabc");
    mock.assert_async().await;
}

#[tokio::test]
async fn get_security_label_decodes_all_dimensions() {
    let mut server = Server::new_async().await;
    let _ = server
        .mock("POST", "/")
        .with_status(200)
        .with_body(rpc_response(
            1,
            serde_json::json!({
                "chainId": 1099,
                "securityLevel": 4,  // Validium
                "daMode": 1,          // NeoFS
                "gatewayEnabled": true,
                "sequencer": 1,       // DbftCommittee
                "exit": 1,            // Delayed
            }),
        ))
        .create_async()
        .await;

    let client = L2RpcClient::new(server.url(), 1099).unwrap();
    let label = client.get_security_label().await.unwrap();
    assert_eq!(label.security_level(), SecurityLevel::Validium);
    assert_eq!(label.da_mode(), DAMode::NeoFS);
    assert!(label.gateway_enabled);
    assert_eq!(label.sequencer(), SequencerModel::DbftCommittee);
    assert_eq!(label.exit(), ExitModel::Delayed);
    assert_eq!(label.execution_profile, None);
    assert_eq!(DAMode::from_u8(255), DAMode::Local);
    assert_eq!(SequencerModel::from_u8(2), SequencerModel::Decentralized);
}

#[tokio::test]
async fn get_security_label_decodes_execution_profile_and_nullable_state_root() {
    let mut server = Server::new_async().await;
    let _m1 = server
        .mock("POST", "/")
        .match_body(mockito::Matcher::PartialJson(serde_json::json!({
            "method": "getsecuritylabel"
        })))
        .with_status(200)
        .with_body(rpc_response(
            1,
            serde_json::json!({
                "chainId": 1099,
                "securityLevel": 3,
                "daMode": 255,
                "gatewayEnabled": false,
                "sequencer": 2,
                "exit": 0,
                "executionProfile": "sp1-stateful-neovm-v1",
            }),
        ))
        .create_async()
        .await;
    let _m2 = server
        .mock("POST", "/")
        .match_body(mockito::Matcher::PartialJson(serde_json::json!({
            "method": "getl2stateroot"
        })))
        .with_status(200)
        .with_body(rpc_response(2, serde_json::Value::Null))
        .create_async()
        .await;

    let client = L2RpcClient::new(server.url(), 1099).unwrap();
    let label = client.get_security_label().await.unwrap();
    assert_eq!(label.da_mode(), DAMode::Local);
    assert_eq!(label.sequencer(), SequencerModel::Decentralized);
    assert_eq!(
        label.execution_profile.as_deref(),
        Some("sp1-stateful-neovm-v1")
    );
    assert_eq!(client.get_state_root_at(999).await.unwrap(), None);
}

#[tokio::test]
async fn get_withdrawal_proof_decodes_hex() {
    let mut server = Server::new_async().await;
    let _ = server
        .mock("POST", "/")
        .with_status(200)
        .with_body(rpc_response(1, serde_json::json!("CAFEBABE")))
        .create_async()
        .await;

    let client = L2RpcClient::new(server.url(), 1099).unwrap();
    let got = client
        .get_withdrawal_proof("0x1111111111111111111111111111111111111111111111111111111111111111")
        .await
        .unwrap();
    assert_eq!(got, Some(vec![0xca, 0xfe, 0xba, 0xbe]));
}

#[tokio::test]
async fn get_withdrawal_proof_null_returns_none() {
    let mut server = Server::new_async().await;
    let _ = server
        .mock("POST", "/")
        .with_status(200)
        .with_body(rpc_response(1, serde_json::Value::Null))
        .create_async()
        .await;

    let client = L2RpcClient::new(server.url(), 1099).unwrap();
    let got = client.get_withdrawal_proof("0x").await.unwrap();
    assert_eq!(got, None);
}

#[tokio::test]
async fn server_error_surfaces_with_code() {
    let mut server = Server::new_async().await;
    let _ = server
        .mock("POST", "/")
        .with_status(200)
        .with_body(rpc_error(1, -32000, "node not synced"))
        .create_async()
        .await;

    let client = L2RpcClient::new(server.url(), 1099).unwrap();
    let err = client.get_latest_state_root().await.unwrap_err();
    match err {
        L2RpcError::Server { code, message, .. } => {
            assert_eq!(code, -32000);
            assert!(message.contains("node not synced"));
        }
        other => panic!("expected Server error, got {other:?}"),
    }
}

#[tokio::test]
async fn http_502_surfaces_as_transport_error() {
    let mut server = Server::new_async().await;
    let _ = server
        .mock("POST", "/")
        .with_status(502)
        .with_body("upstream node unavailable")
        .create_async()
        .await;

    let client = L2RpcClient::new(server.url(), 1099).unwrap();
    let err = client.get_latest_state_root().await.unwrap_err();
    assert!(matches!(err, L2RpcError::Transport { .. }));
}

#[tokio::test]
async fn mismatched_chain_id_surfaces_as_mismatch_error() {
    let mut server = Server::new_async().await;
    let _ = server
        .mock("POST", "/")
        .with_status(200)
        .with_body(rpc_response(
            1,
            serde_json::json!({"chainId": 9999, "level": 2}),
        ))
        .create_async()
        .await;

    let client = L2RpcClient::new(server.url(), 1099).unwrap();
    let err = client.get_security_level().await.unwrap_err();
    match err {
        L2RpcError::MismatchedChainId { expected, got, .. } => {
            assert_eq!(expected, 1099);
            assert_eq!(got, 9999);
        }
        other => panic!("expected MismatchedChainId, got {other:?}"),
    }
}

#[tokio::test]
async fn rejects_userinfo_and_redacts_debug_and_validates_hex_in_batch_view() {
    assert!(L2RpcClient::new("https://user:secret@node.example:30332", 1099).is_err());
    let client = L2RpcClient::new("https://node.example:30332/?apiKey=secret", 1099).unwrap();
    let debug_str = format!("{client:?}");
    assert!(!debug_str.contains("apiKey=secret"));

    let mut server = Server::new_async().await;
    let zero_root = format!("0x{}", "00".repeat(32));
    let _ = server
        .mock("POST", "/")
        .with_status(200)
        .with_body(rpc_response(
            1,
            serde_json::json!({
                "chainId": 1099,
                "batchNumber": "1",
                "firstBlock": "1",
                "lastBlock": "2",
                "preStateRoot": zero_root,
                "postStateRoot": zero_root,
                "txRoot": zero_root,
                "receiptRoot": zero_root,
                "withdrawalRoot": zero_root,
                "l2ToL1MessageRoot": zero_root,
                "l2ToL2MessageRoot": zero_root,
                "daCommitment": zero_root,
                "publicInputHash": zero_root,
                "proofType": 0,
                "proof": "not hex!",
                "encoded": "0x"
            }),
        ))
        .create_async()
        .await;
    let rpc = L2RpcClient::new(server.url(), 1099).unwrap();
    assert!(matches!(
        rpc.get_batch(1).await,
        Err(L2RpcError::Protocol { .. })
    ));
}

#[tokio::test]
async fn latest_batch_requires_explicit_null_and_clones_preserve_headers() {
    use reqwest::header::{HeaderMap, HeaderValue};
    use std::time::Duration;

    let mut server = Server::new_async().await;
    let mut headers = HeaderMap::new();
    headers.insert("x-client", HeaderValue::from_static("indexer"));
    let client =
        L2RpcClient::with_headers(server.url(), 1099, Duration::from_secs(5), headers).unwrap();
    let missing = server
        .mock("POST", "/")
        .match_header("x-client", "indexer")
        .match_body(mockito::Matcher::Regex(r#""id":1[,}]"#.into()))
        .with_body(rpc_response(1, serde_json::json!({"chainId": 1099})))
        .create_async()
        .await;
    assert!(matches!(
        client.clone().get_latest_batch_number().await,
        Err(L2RpcError::Protocol { .. })
    ));
    missing.assert_async().await;
    let empty = server
        .mock("POST", "/")
        .match_header("x-client", "indexer")
        .match_body(mockito::Matcher::Regex(r#""id":2[,}]"#.into()))
        .with_body(rpc_response(
            2,
            serde_json::json!({"chainId": 1099, "latestBatchNumber": null}),
        ))
        .create_async()
        .await;
    assert_eq!(client.get_latest_batch_number().await.unwrap(), None);
    empty.assert_async().await;
}

#[tokio::test]
async fn finality_deadline_prevents_an_extra_poll() {
    use std::time::Duration;

    let mut server = Server::new_async().await;
    let pending = server
        .mock("POST", "/")
        .with_body(rpc_response(
            1,
            serde_json::json!({"chainId": 1099, "batchNumber": "7", "status": 1, "statusName": "Pending"}),
        ))
        .expect(1)
        .create_async()
        .await;
    let client = L2RpcClient::new(server.url(), 1099).unwrap();
    let err = client
        .wait_for_batch_finality(7, Duration::from_millis(200), Duration::from_secs(1))
        .await
        .unwrap_err();
    assert!(
        matches!(err, L2RpcError::Transport { ref message, .. } if message.contains("did not reach Finalized"))
    );
    pending.assert_async().await;
}

#[tokio::test]
async fn get_latest_batch_number_wait_for_finality_and_clone_work() {
    let mut server = Server::new_async().await;
    let _m1 = server
        .mock("POST", "/")
        .match_body(mockito::Matcher::Regex(r#""id":1[,}]"#.into()))
        .with_status(200)
        .with_body(rpc_response(
            1,
            serde_json::json!({"chainId": 1099, "latestBatchNumber": "9"}),
        ))
        .expect(1)
        .create_async()
        .await;
    let _m2 = server
        .mock("POST", "/")
        .match_body(mockito::Matcher::Regex(r#""id":2[,}]"#.into()))
        .with_status(200)
        .with_body(rpc_response(
            2,
            serde_json::json!({"chainId": 1099, "batchNumber": "9", "status": 1, "statusName": "Pending"}),
        ))
        .expect(1)
        .create_async()
        .await;
    let _m3 = server
        .mock("POST", "/")
        .match_body(mockito::Matcher::Regex(r#""id":3[,}]"#.into()))
        .with_status(200)
        .with_body(rpc_response(
            3,
            serde_json::json!({"chainId": 1099, "batchNumber": "9", "status": 3, "statusName": "Finalized"}),
        ))
        .expect(1)
        .create_async()
        .await;

    let client =
        L2RpcClient::with_timeout(server.url(), 1099, std::time::Duration::from_secs(5)).unwrap();
    let cloned = client.clone();
    assert_eq!(cloned.endpoint(), server.url());
    assert_eq!(client.get_latest_batch_number().await.unwrap(), Some(9));
    let final_status = cloned
        .wait_for_batch_finality(
            9,
            std::time::Duration::from_secs(2),
            std::time::Duration::from_millis(5),
        )
        .await
        .unwrap();
    assert_eq!(final_status.batch_number, 9);
    assert_eq!(final_status.status_name, "Finalized");
}
