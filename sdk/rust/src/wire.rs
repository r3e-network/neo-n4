use serde::{Deserialize, Deserializer, de::Error};

fn parse_u64<E: Error>(value: String) -> Result<u64, E> {
    if value == "0" || (!value.starts_with('0') && value.bytes().all(|byte| byte.is_ascii_digit()))
    {
        return value.parse().map_err(E::custom);
    }
    Err(E::custom("u64 must be a canonical decimal JSON string"))
}

pub(crate) fn deserialize_u64<'de, D: Deserializer<'de>>(deserializer: D) -> Result<u64, D::Error> {
    parse_u64(String::deserialize(deserializer)?)
}

pub(crate) fn deserialize_optional_u64<'de, D: Deserializer<'de>>(
    deserializer: D,
) -> Result<Option<u64>, D::Error> {
    Option::<String>::deserialize(deserializer)?
        .map(parse_u64)
        .transpose()
}

pub(crate) fn unprefixed_hex(raw: &str) -> &str {
    raw.strip_prefix("0x")
        .or_else(|| raw.strip_prefix("0X"))
        .unwrap_or(raw)
}

pub(crate) fn deserialize_hex<'de, D: Deserializer<'de>>(
    deserializer: D,
) -> Result<String, D::Error> {
    let raw = String::deserialize(deserializer)?;
    let clean = unprefixed_hex(&raw);
    if clean.len() % 2 != 0 || !clean.bytes().all(|b| b.is_ascii_hexdigit()) {
        return Err(D::Error::custom("field must be an even-length hex string"));
    }
    Ok(raw)
}
