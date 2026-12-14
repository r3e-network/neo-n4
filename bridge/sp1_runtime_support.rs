#[allow(dead_code)]
#[cfg(any(
    test,
    all(unix, not(target_arch = "aarch64"), not(feature = "native-gnark"))
))]
pub const PINNED_SP1_GNARK_IMAGE: &str = "ghcr.io/succinctlabs/sp1-gnark@sha256:be8555f1ad90870acd8c6ec7fd3ba0b1a2133ea9cddf25e130665aa651129e54";

pub const DEFAULT_MEMORY_LIMIT_BYTES: u64 = 4 * 1024 * 1024 * 1024;
#[allow(dead_code)]
pub const MEMORY_LIMIT_ENV: &str = "SP1_MEMORY_LIMIT";
#[allow(dead_code)]
pub const SP1_NATIVE_MEMORY_LIMIT_ENV: &str = "MEMORY_LIMIT";

#[allow(dead_code)]
#[must_use]
pub fn resolve_memory_limit_bytes(
    sp1_memory_limit: Option<&str>,
    memory_limit: Option<&str>,
) -> u64 {
    if let Some(raw) = sp1_memory_limit {
        match raw.trim().parse::<u64>() {
            Ok(value) if value > 0 => return value,
            _ => eprintln!("warning: ignoring invalid or zero {MEMORY_LIMIT_ENV} value '{raw}'"),
        }
    }
    if let Some(raw) = memory_limit {
        match raw.trim().parse::<u64>() {
            Ok(value) if value > 0 => return value,
            _ => eprintln!(
                "warning: ignoring invalid or zero {SP1_NATIVE_MEMORY_LIMIT_ENV} value '{raw}'"
            ),
        }
    }
    DEFAULT_MEMORY_LIMIT_BYTES
}

#[allow(dead_code)]
#[must_use]
pub fn memory_limit_bytes() -> u64 {
    resolve_memory_limit_bytes(
        std::env::var(MEMORY_LIMIT_ENV).ok().as_deref(),
        std::env::var(SP1_NATIVE_MEMORY_LIMIT_ENV).ok().as_deref(),
    )
}

#[allow(dead_code)]
pub fn apply_memory_limit() -> u64 {
    let limit = memory_limit_bytes();
    // SAFETY: runs at daemon startup on the main thread before any prover work is scheduled.
    unsafe {
        std::env::set_var(SP1_NATIVE_MEMORY_LIMIT_ENV, limit.to_string());
    }
    limit
}

#[allow(dead_code)]
pub fn validate_gnark_backend() -> Result<(), String> {
    #[cfg(all(unix, target_arch = "aarch64", not(feature = "native-gnark")))]
    {
        Err(
            "the SP1 6.2.1 gnark image is amd64-only; aarch64 prover hosts must enable the upstream native-gnark feature"
                .into(),
        )
    }

    #[cfg(all(unix, not(target_arch = "aarch64"), not(feature = "native-gnark")))]
    {
        let image = std::env::var("SP1_GNARK_IMAGE").ok();
        validate_docker_image(image.as_deref())
    }

    #[cfg(any(not(unix), feature = "native-gnark"))]
    {
        Ok(())
    }
}

#[allow(dead_code)]
#[cfg(any(
    test,
    all(unix, not(target_arch = "aarch64"), not(feature = "native-gnark"))
))]
fn validate_docker_image(image: Option<&str>) -> Result<(), String> {
    match image {
        Some(PINNED_SP1_GNARK_IMAGE) => Ok(()),
        Some(actual) => Err(format!(
            "SP1_GNARK_IMAGE must equal the audited immutable image {PINNED_SP1_GNARK_IMAGE}, got {actual}"
        )),
        None => Err(format!(
            "SP1_GNARK_IMAGE must be set to the audited immutable image {PINNED_SP1_GNARK_IMAGE}"
        )),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn exact_gnark_image_digest_is_accepted() {
        assert_eq!(validate_docker_image(Some(PINNED_SP1_GNARK_IMAGE)), Ok(()));
    }

    #[test]
    fn mutable_or_missing_gnark_image_is_rejected() {
        assert!(validate_docker_image(None).is_err());
        assert!(validate_docker_image(Some("ghcr.io/succinctlabs/sp1-gnark:v6.1.0")).is_err());
    }

    #[test]
    fn resolve_memory_limit_bytes_prefers_sp1_then_memory_limit_then_default() {
        assert_eq!(
            resolve_memory_limit_bytes(None, None),
            DEFAULT_MEMORY_LIMIT_BYTES
        );
        assert_eq!(resolve_memory_limit_bytes(Some("8192"), Some("4096")), 8192);
        assert_eq!(resolve_memory_limit_bytes(Some("0"), Some("4096")), 4096);
        assert_eq!(
            resolve_memory_limit_bytes(Some("bad"), Some("0")),
            DEFAULT_MEMORY_LIMIT_BYTES
        );
    }
}
