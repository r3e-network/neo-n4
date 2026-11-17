use neo_execution_core::{ExecutionError, parse_transaction};

const VECTORS: &str = include_str!("../../../tests/Shared/neo_transaction_parser_vectors.hex");

#[test]
fn p256_rejects_non_curve_x_coordinate_one() {
    let mut point = [0u8; 33];
    point[0] = 2;
    point[32] = 1;
    assert!(p256::PublicKey::from_sec1_bytes(&point).is_err());
}

#[test]
fn transaction_parser_matches_neo_core_golden_vectors() {
    for line in VECTORS.lines().filter(|line| !line.starts_with('#')) {
        let mut columns = line.split('|');
        let name = columns.next().expect("name");
        let _neo_core_accepts = columns.next().expect("Neo core accepted");
        let accepted = columns.next().expect("N4 accepted") == "true";
        let bytes = decode_hex(columns.next().expect("bytes"));
        let result = parse_transaction(&bytes);
        assert_eq!(result.is_ok(), accepted, "{name}: {result:?}");
        if let Err(error) = result {
            let expected = match name {
                "nested_depth_4" => ExecutionError::Invalid("witness condition nesting"),
                "invalid_allowed_group" | "invalid_witness_group" | "invalid_called_by_group" => {
                    ExecutionError::Invalid("compressed secp256r1 point")
                }
                "truncated" => ExecutionError::Truncated,
                "noncanonical_varint" => ExecutionError::Invalid("non-canonical Neo varint"),
                _ => panic!("unexpected rejected vector {name}: {error}"),
            };
            assert_eq!(error, expected, "{name}");
        }
    }
}

fn decode_hex(value: &str) -> Vec<u8> {
    assert_eq!(value.len() % 2, 0);
    value
        .as_bytes()
        .chunks_exact(2)
        .map(|chunk| (nibble(chunk[0]) << 4) | nibble(chunk[1]))
        .collect()
}

fn nibble(value: u8) -> u8 {
    match value {
        b'0'..=b'9' => value - b'0',
        b'a'..=b'f' => value - b'a' + 10,
        _ => panic!("invalid hex digit {value}"),
    }
}
