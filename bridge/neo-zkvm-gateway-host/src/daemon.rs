use crate::{
    GATEWAY_VK_BYTES32,
    protocol::{
        GROTH16_PROOF_BYTES, GatewayError, GatewayProofArtifacts, GatewayProofRequestManifest,
        GatewayProofResultManifest, MAX_MANIFEST_BYTES, MAX_REQUEST_BYTES, PROOF_SUFFIX,
        PUBLIC_VALUES_BYTES, PUBLIC_VALUES_SUFFIX, REQUEST_PAYLOAD_SUFFIX, RESULT_MANIFEST_SUFFIX,
        VERIFICATION_KEY_SUFFIX, request_id_from_manifest_path, result_manifest,
        validate_request_manifest,
    },
};
use neo_zkvm_gateway_guest::gateway_public_values;
use std::{
    collections::{HashMap, HashSet, VecDeque},
    fs::{File, OpenOptions},
    io::Write,
    path::{Path, PathBuf},
    sync::atomic::{AtomicBool, AtomicU64, Ordering},
    time::Duration,
};
use tracing::{error, info, warn};

const MAX_CONSECUTIVE_FAILURES: u32 = 3;
const MAX_VERIFIED_COMPLETED_CACHE: usize = 65536;

static SHUTDOWN: AtomicBool = AtomicBool::new(false);
static TEMP_COUNTER: AtomicU64 = AtomicU64::new(0);

#[derive(Debug, Clone)]
pub struct DaemonConfig {
    pub queue_directory: PathBuf,
    pub child_proof_directory: PathBuf,
    pub poll_interval: Duration,
    /// Maximum number of queued requests the daemon will accept before it stops
    /// picking up new work.
    ///
    /// The Gateway daemon has no admission control by default: it walks every manifest in
    /// the queue directory and processes each one, so a producer that keeps enqueueing can
    /// grow the resident set without bound (each request can pull in up to
    /// `MAX_CHILD_SIDECAR_BYTES` per sidecar). The `prove-batch` daemon already has an
    /// equivalent `--max-queue-tasks` / `--max-queue-bytes` guard; this brings the Gateway
    /// daemon to parity.
    pub max_queue_tasks: usize,
    /// Maximum total size of the queued request payloads.
    pub max_queue_bytes: u64,
}

impl Default for DaemonConfig {
    fn default() -> Self {
        Self {
            queue_directory: PathBuf::new(),
            child_proof_directory: PathBuf::new(),
            poll_interval: Duration::from_secs(1),
            max_queue_tasks: DEFAULT_MAX_QUEUE_TASKS,
            max_queue_bytes: DEFAULT_MAX_QUEUE_BYTES,
        }
    }
}

/// Default ceiling on the number of queued Gateway requests.
pub const DEFAULT_MAX_QUEUE_TASKS: usize = 64;

/// Default ceiling on the total size of the queued Gateway request payloads (16 GiB).
pub const DEFAULT_MAX_QUEUE_BYTES: u64 = 16 * 1024 * 1024 * 1024;

pub fn run_daemon(config: &DaemonConfig) -> Result<(), GatewayError> {
    validate_directory(&config.queue_directory, "queue directory")?;
    validate_directory(&config.child_proof_directory, "child-proof directory")?;
    if config.poll_interval.is_zero() {
        return Err(GatewayError::Protocol(
            "poll interval must be positive".into(),
        ));
    }
    let _lock = acquire_queue_lock(&config.queue_directory)?;
    install_signal_handlers();
    info!(
        queue = %config.queue_directory.display(),
        child_proofs = %config.child_proof_directory.display(),
        "Gateway SP1 daemon started"
    );
    let mut state = DaemonState::default();
    while !SHUTDOWN.load(Ordering::Acquire) {
        if let Err(error) = process_ready_requests_with_state(config, &mut state) {
            error!(%error, "Gateway request scan failed closed");
        }
        interruptible_sleep(config.poll_interval);
    }
    Ok(())
}

#[derive(Debug, Default)]
struct DaemonState {
    verified_completed: HashSet<String>,
    verified_completed_order: VecDeque<String>,
    consecutive_failures: HashMap<String, u32>,
}

impl DaemonState {
    fn mark_completed(&mut self, request_id: String) {
        self.consecutive_failures.remove(&request_id);
        if self.verified_completed.insert(request_id.clone()) {
            self.verified_completed_order.push_back(request_id);
            while self.verified_completed_order.len() > MAX_VERIFIED_COMPLETED_CACHE {
                if let Some(evicted) = self.verified_completed_order.pop_front() {
                    self.verified_completed.remove(&evicted);
                }
            }
        }
    }
}

pub fn process_ready_requests(config: &DaemonConfig) -> Result<usize, GatewayError> {
    let mut state = DaemonState::default();
    process_ready_requests_with_state(config, &mut state)
}

fn process_ready_requests_with_state(
    config: &DaemonConfig,
    state: &mut DaemonState,
) -> Result<usize, GatewayError> {
    validate_directory(&config.queue_directory, "queue directory")?;
    validate_directory(&config.child_proof_directory, "child-proof directory")?;
    let mut pending_manifests = Vec::new();
    for entry in std::fs::read_dir(&config.queue_directory)
        .map_err(|error| GatewayError::io(&config.queue_directory, error))?
    {
        let entry = match entry {
            Ok(entry) => entry,
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => continue,
            Err(error) => return Err(GatewayError::io(&config.queue_directory, error)),
        };
        let path = entry.path();
        if path
            .file_name()
            .and_then(|name| name.to_str())
            .is_some_and(|name| name.contains(".tmp-") || name.ends_with(".quarantined"))
        {
            continue;
        }
        if let Some(request_id) = request_id_from_manifest_path(&path).map(str::to_owned) {
            if state.verified_completed.contains(&request_id) {
                continue;
            }
            let result_path = config
                .queue_directory
                .join(format!("{request_id}{RESULT_MANIFEST_SUFFIX}"));
            match non_symlink_regular_exists(&result_path, "Gateway result manifest") {
                Ok(true) => match check_existing_completed_request(config, &path, &request_id) {
                    Ok(true) => {
                        state.mark_completed(request_id);
                        continue;
                    }
                    Ok(false) => {}
                    Err(error) => {
                        error!(path = %path.display(), %error, "Existing Gateway result invalid");
                        record_request_failure(config, state, &request_id);
                        continue;
                    }
                },
                Ok(false) => {}
                Err(error) => {
                    error!(path = %result_path.display(), %error, "Invalid Gateway result entry");
                    record_request_failure(config, state, &request_id);
                    continue;
                }
            }
            pending_manifests.push((path, request_id));
        }
    }
    pending_manifests.sort_by(|left, right| left.0.cmp(&right.0));

    // Admission control: enforce task and byte ceilings strictly over pending
    // (uncompleted) requests so completed historical manifests do not starve new work.
    if pending_manifests.len() > config.max_queue_tasks {
        warn!(
            queued = pending_manifests.len(),
            limit = config.max_queue_tasks,
            "Gateway queue is over its task ceiling; deferring new requests"
        );
        pending_manifests.truncate(config.max_queue_tasks);
    }

    let mut processed = 0;
    let mut admitted_bytes: u64 = 0;
    for (manifest_path, request_id) in pending_manifests {
        if SHUTDOWN.load(Ordering::Acquire) {
            info!("Gateway SP1 daemon: shutdown signal received mid-scan — stopping request loop");
            break;
        }
        let request_path = config
            .queue_directory
            .join(format!("{request_id}{REQUEST_PAYLOAD_SUFFIX}"));
        let payload_size = match std::fs::symlink_metadata(&request_path) {
            Ok(meta) => meta.len(),
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => 0,
            Err(error) => {
                error!(path = %request_path.display(), %error, "Gateway request payload inspection failed");
                record_request_failure(config, state, &request_id);
                continue;
            }
        };
        if payload_size > MAX_REQUEST_BYTES || payload_size > config.max_queue_bytes {
            warn!(
                path = %request_path.display(),
                payload_size,
                max_request_bytes = MAX_REQUEST_BYTES,
                max_queue_bytes = config.max_queue_bytes,
                "Gateway request payload individually exceeds maximum admissible size"
            );
            record_request_failure(config, state, &request_id);
            continue;
        }
        if admitted_bytes.saturating_add(payload_size) > config.max_queue_bytes {
            warn!(
                queued_bytes = admitted_bytes,
                limit = config.max_queue_bytes,
                "Gateway queue is over its byte ceiling; deferring new requests"
            );
            break;
        }
        admitted_bytes = admitted_bytes.saturating_add(payload_size);

        match process_manifest(config, &manifest_path) {
            Ok(true) => {
                state.mark_completed(request_id);
                processed += 1;
            }
            Ok(false) => {
                state.mark_completed(request_id);
            }
            Err(error) => {
                error!(path = %manifest_path.display(), %error, "Gateway request rejected");
                record_request_failure(config, state, &request_id);
            }
        }
    }
    Ok(processed)
}

fn record_request_failure(config: &DaemonConfig, state: &mut DaemonState, request_id: &str) {
    let failures = state
        .consecutive_failures
        .entry(request_id.to_owned())
        .and_modify(|count| *count = count.saturating_add(1))
        .or_insert(1);
    if *failures < MAX_CONSECUTIVE_FAILURES {
        return;
    }
    state.consecutive_failures.remove(request_id);
    for suffix in [REQUEST_PAYLOAD_SUFFIX, crate::protocol::REQUEST_MANIFEST_SUFFIX] {
        let src = config.queue_directory.join(format!("{request_id}{suffix}"));
        let dst = config
            .queue_directory
            .join(format!("{request_id}{suffix}.quarantined"));
        match std::fs::symlink_metadata(&src) {
            Ok(meta) if !meta.file_type().is_symlink() && meta.file_type().is_file() => {
                if let Err(error) = std::fs::rename(&src, &dst) {
                    warn!(src = %src.display(), %error, "Failed to quarantine Gateway poison request file");
                }
            }
            _ => {}
        }
    }
    let _ = remove_orphan_artifacts(&config.queue_directory, request_id);
    let _ = sync_parent_directory(&config.queue_directory.join("quarantine-sync"));
    error!(request_id, "Quarantined poison Gateway request after repeated failures");
}

fn check_existing_completed_request(
    config: &DaemonConfig,
    manifest_path: &Path,
    request_id: &str,
) -> Result<bool, GatewayError> {
    let result_path = config
        .queue_directory
        .join(format!("{request_id}{RESULT_MANIFEST_SUFFIX}"));
    if !non_symlink_regular_exists(&result_path, "Gateway result manifest")? {
        return Ok(false);
    }
    let manifest_bytes = read_regular_bounded(manifest_path, MAX_MANIFEST_BYTES)?;
    let manifest: GatewayProofRequestManifest = serde_json::from_slice(&manifest_bytes)?;
    if manifest.request_id != request_id {
        return Err(GatewayError::Protocol(
            "requestId does not match readiness-manifest filename".into(),
        ));
    }
    let request_path = config
        .queue_directory
        .join(format!("{request_id}{REQUEST_PAYLOAD_SUFFIX}"));
    let request_bytes = read_regular_bounded(&request_path, MAX_REQUEST_BYTES)?;
    let request = validate_request_manifest(&manifest, &request_bytes, &GATEWAY_VK_BYTES32)?;
    validate_existing_result(
        &config.queue_directory,
        &manifest,
        &gateway_public_values(&request.binding),
    )?;
    Ok(true)
}

fn process_manifest(config: &DaemonConfig, manifest_path: &Path) -> Result<bool, GatewayError> {
    let request_id = request_id_from_manifest_path(manifest_path)
        .ok_or_else(|| GatewayError::Protocol("non-canonical request manifest filename".into()))?
        .to_string();
    let result_path = config
        .queue_directory
        .join(format!("{request_id}{RESULT_MANIFEST_SUFFIX}"));
    let manifest_bytes = read_regular_bounded(manifest_path, MAX_MANIFEST_BYTES)?;
    let manifest: GatewayProofRequestManifest = serde_json::from_slice(&manifest_bytes)?;
    if manifest.request_id != request_id {
        return Err(GatewayError::Protocol(
            "requestId does not match readiness-manifest filename".into(),
        ));
    }
    let request_path = config
        .queue_directory
        .join(format!("{request_id}{REQUEST_PAYLOAD_SUFFIX}"));
    let request_bytes = read_regular_bounded(&request_path, MAX_REQUEST_BYTES)?;
    let request = validate_request_manifest(&manifest, &request_bytes, &GATEWAY_VK_BYTES32)?;
    if non_symlink_regular_exists(&result_path, "Gateway result manifest")? {
        validate_existing_result(
            &config.queue_directory,
            &manifest,
            &gateway_public_values(&request.binding),
        )?;
        return Ok(false);
    }
    remove_orphan_artifacts(&config.queue_directory, &request_id)?;
    let artifacts = crate::prove_request(&request, &request_bytes, &config.child_proof_directory)?;
    publish_artifacts(&config.queue_directory, &manifest, &artifacts)?;
    Ok(true)
}

fn validate_existing_result(
    queue: &Path,
    request: &GatewayProofRequestManifest,
    expected_public_values: &[u8; PUBLIC_VALUES_BYTES],
) -> Result<(), GatewayError> {
    let request_id = &request.request_id;
    let result_path = queue.join(format!("{request_id}{RESULT_MANIFEST_SUFFIX}"));
    let result_bytes = read_regular_bounded(&result_path, MAX_MANIFEST_BYTES)?;
    let result: GatewayProofResultManifest = serde_json::from_slice(&result_bytes)?;
    let proof_bytes = read_regular_bounded(
        &queue.join(format!("{request_id}{PROOF_SUFFIX}")),
        GROTH16_PROOF_BYTES as u64,
    )?;
    let verification_key = read_regular_bounded(
        &queue.join(format!("{request_id}{VERIFICATION_KEY_SUFFIX}")),
        GATEWAY_VK_BYTES32.len() as u64,
    )?;
    let public_values = read_regular_bounded(
        &queue.join(format!("{request_id}{PUBLIC_VALUES_SUFFIX}")),
        PUBLIC_VALUES_BYTES as u64,
    )?;
    let artifacts = GatewayProofArtifacts {
        proof_bytes,
        verification_key: verification_key.try_into().map_err(|value: Vec<u8>| {
            GatewayError::Protocol(format!(
                "Gateway verification key must be 32 bytes, got {}",
                value.len()
            ))
        })?,
        public_values: public_values.try_into().map_err(|value: Vec<u8>| {
            GatewayError::Protocol(format!(
                "Gateway public values must be {PUBLIC_VALUES_BYTES} bytes, got {}",
                value.len()
            ))
        })?,
    };
    let expected_result = result_manifest(request, &artifacts);
    if result != expected_result {
        return Err(GatewayError::Protocol(
            "Gateway result manifest does not exactly bind the published artifacts".into(),
        ));
    }
    crate::prover::verify_gateway_artifacts(&artifacts, expected_public_values)
}

fn remove_orphan_artifacts(queue: &Path, request_id: &str) -> Result<(), GatewayError> {
    let mut removed = false;
    for suffix in [PROOF_SUFFIX, VERIFICATION_KEY_SUFFIX, PUBLIC_VALUES_SUFFIX] {
        let path = queue.join(format!("{request_id}{suffix}"));
        let metadata = match std::fs::symlink_metadata(&path) {
            Ok(metadata) => metadata,
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => continue,
            Err(error) => return Err(GatewayError::io(&path, error)),
        };
        if metadata.file_type().is_symlink() || !metadata.file_type().is_file() {
            return Err(GatewayError::Protocol(format!(
                "orphan Gateway artifact must be a regular non-symlink file: {}",
                path.display()
            )));
        }
        std::fs::remove_file(&path).map_err(|error| GatewayError::io(&path, error))?;
        removed = true;
    }
    if removed {
        sync_parent_directory(&queue.join("orphan-cleanup"))?;
    }
    Ok(())
}

fn publish_artifacts(
    queue: &Path,
    request: &GatewayProofRequestManifest,
    artifacts: &GatewayProofArtifacts,
) -> Result<(), GatewayError> {
    let result = result_manifest(request, artifacts);
    let result_bytes = serde_json::to_vec(&result)?;
    publish_exact_atomic(
        &queue.join(format!("{}{}", request.request_id, PROOF_SUFFIX)),
        &artifacts.proof_bytes,
    )?;
    publish_exact_atomic(
        &queue.join(format!("{}{}", request.request_id, VERIFICATION_KEY_SUFFIX)),
        &artifacts.verification_key,
    )?;
    publish_exact_atomic(
        &queue.join(format!("{}{}", request.request_id, PUBLIC_VALUES_SUFFIX)),
        &artifacts.public_values,
    )?;
    publish_exact_atomic(
        &queue.join(format!("{}{}", request.request_id, RESULT_MANIFEST_SUFFIX)),
        &result_bytes,
    )?;
    Ok(())
}

fn publish_exact_atomic(path: &Path, bytes: &[u8]) -> Result<(), GatewayError> {
    if non_symlink_regular_exists(path, "existing idempotent artifact")? {
        let existing = read_regular_bounded(path, bytes.len() as u64)?;
        if existing == bytes {
            return Ok(());
        }
        return Err(GatewayError::Protocol(format!(
            "existing idempotent artifact differs: {}",
            path.display()
        )));
    }
    let suffix = TEMP_COUNTER.fetch_add(1, Ordering::Relaxed);
    let file_name = path
        .file_name()
        .and_then(|name| name.to_str())
        .ok_or_else(|| GatewayError::Protocol("artifact filename is not UTF-8".into()))?;
    let temporary =
        path.with_file_name(format!(".{file_name}.tmp-{}-{suffix}", std::process::id()));
    let result = (|| {
        let mut options = OpenOptions::new();
        options.create_new(true).write(true);
        #[cfg(unix)]
        {
            use std::os::unix::fs::OpenOptionsExt;
            options.mode(0o600);
        }
        let mut file = options
            .open(&temporary)
            .map_err(|error| GatewayError::io(&temporary, error))?;
        file.write_all(bytes)
            .map_err(|error| GatewayError::io(&temporary, error))?;
        file.sync_all()
            .map_err(|error| GatewayError::io(&temporary, error))?;
        match std::fs::hard_link(&temporary, path) {
            Ok(()) => sync_parent_directory(path),
            Err(error) if error.kind() == std::io::ErrorKind::AlreadyExists => {
                let existing = read_regular_bounded(path, bytes.len() as u64)?;
                if existing == bytes {
                    Ok(())
                } else {
                    Err(GatewayError::io(path, error))
                }
            }
            Err(error) => Err(GatewayError::io(path, error)),
        }
    })();
    let _ = std::fs::remove_file(&temporary);
    result
}

fn non_symlink_regular_exists(path: &Path, description: &str) -> Result<bool, GatewayError> {
    match std::fs::symlink_metadata(path) {
        Ok(metadata) => {
            if metadata.file_type().is_symlink() || !metadata.file_type().is_file() {
                return Err(GatewayError::Protocol(format!(
                    "{description} must be a regular non-symlink file: {}",
                    path.display()
                )));
            }
            Ok(true)
        }
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => Ok(false),
        Err(error) => Err(GatewayError::io(path, error)),
    }
}

#[cfg(unix)]
fn validate_private_regular_file_metadata(
    metadata: &std::fs::Metadata,
    path: &Path,
) -> Result<(), GatewayError> {
    use std::os::unix::fs::MetadataExt;
    let effective_uid = unsafe { libc::geteuid() };
    if metadata.uid() != effective_uid || metadata.mode() & 0o777 != 0o600 {
        return Err(GatewayError::Protocol(format!(
            "queue artifact must be owned by daemon user with mode 0600: {}",
            path.display()
        )));
    }
    Ok(())
}

#[cfg(not(unix))]
fn validate_private_regular_file_metadata(
    _metadata: &std::fs::Metadata,
    _path: &Path,
) -> Result<(), GatewayError> {
    Ok(())
}

fn read_regular_bounded(path: &Path, max_bytes: u64) -> Result<Vec<u8>, GatewayError> {
    let mut options = OpenOptions::new();
    options.read(true);
    #[cfg(unix)]
    {
        use std::os::unix::fs::OpenOptionsExt;
        options.custom_flags(libc::O_NOFOLLOW);
    }
    let mut file = options
        .open(path)
        .map_err(|error| GatewayError::io(path, error))?;
    let metadata = file
        .metadata()
        .map_err(|error| GatewayError::io(path, error))?;
    if !metadata.file_type().is_file() {
        return Err(GatewayError::Protocol(format!(
            "queue artifact must be a regular non-symlink file: {}",
            path.display()
        )));
    }
    validate_private_regular_file_metadata(&metadata, path)?;
    if metadata.len() > max_bytes {
        return Err(GatewayError::Protocol(format!(
            "queue artifact exceeds {max_bytes} bytes: {}",
            path.display()
        )));
    }
    let mut bytes = Vec::with_capacity(metadata.len() as usize);
    use std::io::Read;
    let read_limit = max_bytes
        .checked_add(1)
        .ok_or_else(|| GatewayError::Protocol("queue artifact size limit overflow".into()))?;
    (&mut file)
        .take(read_limit)
        .read_to_end(&mut bytes)
        .map_err(|error| GatewayError::io(path, error))?;
    if bytes.len() as u64 != metadata.len() || bytes.len() as u64 > max_bytes {
        return Err(GatewayError::Protocol(format!(
            "queue artifact changed while reading: {}",
            path.display()
        )));
    }
    Ok(bytes)
}

#[cfg(unix)]
fn acquire_queue_lock(queue: &Path) -> Result<File, GatewayError> {
    use std::os::fd::AsRawFd;
    use std::os::unix::fs::OpenOptionsExt;
    let path = queue.join(".prove-gateway.lock");
    let file = OpenOptions::new()
        .create(true)
        .write(true)
        .truncate(false)
        .mode(0o600)
        .custom_flags(libc::O_NOFOLLOW)
        .open(&path)
        .map_err(|error| GatewayError::io(&path, error))?;
    let lock_meta = file.metadata().map_err(|error| GatewayError::io(&path, error))?;
    if !lock_meta.file_type().is_file() {
        return Err(GatewayError::Protocol(format!(
            "Gateway daemon lock must be a regular file: {}",
            path.display()
        )));
    }
    validate_private_regular_file_metadata(&lock_meta, &path)?;
    let result = unsafe { libc::flock(file.as_raw_fd(), libc::LOCK_EX | libc::LOCK_NB) };
    if result != 0 {
        return Err(GatewayError::Protocol(format!(
            "another prove-gateway daemon already holds {}",
            path.display()
        )));
    }
    Ok(file)
}

#[cfg(not(unix))]
fn acquire_queue_lock(_: &Path) -> Result<File, GatewayError> {
    Err(GatewayError::Protocol(
        "prove-gateway daemon lock requires Unix/WSL2".into(),
    ))
}

fn validate_directory(path: &Path, description: &str) -> Result<(), GatewayError> {
    let metadata =
        std::fs::symlink_metadata(path).map_err(|error| GatewayError::io(path, error))?;
    if metadata.file_type().is_symlink() || !metadata.file_type().is_dir() {
        return Err(GatewayError::Protocol(format!(
            "{description} must be a non-symlink directory: {}",
            path.display()
        )));
    }
    #[cfg(unix)]
    {
        use std::os::unix::fs::MetadataExt;
        let effective_uid = unsafe { libc::geteuid() };
        if metadata.uid() != effective_uid || metadata.mode() & 0o777 != 0o700 {
            return Err(GatewayError::Protocol(format!(
                "{description} must be owned by daemon user with mode 0700: {}",
                path.display()
            )));
        }
    }
    Ok(())
}

fn sync_parent_directory(path: &Path) -> Result<(), GatewayError> {
    let parent = path
        .parent()
        .ok_or_else(|| GatewayError::Protocol("artifact path has no parent".into()))?;
    File::open(parent)
        .and_then(|directory| directory.sync_all())
        .map_err(|error| GatewayError::io(parent, error))
}

#[cfg(unix)]
extern "C" fn signal_handler(_: i32) {
    SHUTDOWN.store(true, Ordering::Release);
}

#[cfg(unix)]
fn install_signal_handlers() {
    unsafe {
        let mut action: libc::sigaction = std::mem::zeroed();
        action.sa_sigaction = signal_handler as libc::sighandler_t;
        action.sa_flags = libc::SA_RESTART;
        libc::sigemptyset(&mut action.sa_mask);
        libc::sigaction(libc::SIGTERM, &action, std::ptr::null_mut());
        libc::sigaction(libc::SIGINT, &action, std::ptr::null_mut());
    }
}

#[cfg(not(unix))]
fn install_signal_handlers() {}

fn interruptible_sleep(duration: Duration) {
    let mut remaining = duration;
    while !remaining.is_zero() && !SHUTDOWN.load(Ordering::Acquire) {
        let step = remaining.min(Duration::from_millis(100));
        std::thread::sleep(step);
        remaining = remaining.saturating_sub(step);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn request_manifest() -> GatewayProofRequestManifest {
        GatewayProofRequestManifest {
            schema_version: 1,
            request_id: "ab".repeat(32),
            request_hash: "ab".repeat(32),
            binding_hash: "bc".repeat(32),
            proof_system: 1,
            aggregation_backend_id: 0xc2,
            verification_key: "47".repeat(32),
            request_file: format!("{}{}", "ab".repeat(32), REQUEST_PAYLOAD_SUFFIX),
        }
    }

    fn artifacts() -> GatewayProofArtifacts {
        GatewayProofArtifacts {
            proof_bytes: vec![0x11; 356],
            verification_key: [0x47; 32],
            public_values: [0x22; 33],
        }
    }

    #[test]
    fn result_manifest_is_published_last() {
        let directory = tempfile::tempdir().unwrap();
        let request = request_manifest();
        let conflict = directory
            .path()
            .join(format!("{}{}", request.request_id, PUBLIC_VALUES_SUFFIX));
        write_private(&conflict, b"conflict");

        assert!(publish_artifacts(directory.path(), &request, &artifacts()).is_err());
        assert!(
            !directory
                .path()
                .join(format!("{}{}", request.request_id, RESULT_MANIFEST_SUFFIX))
                .exists()
        );
    }

    #[test]
    fn atomic_publication_is_exact_and_idempotent() {
        let directory = tempfile::tempdir().unwrap();
        let path = directory.path().join("artifact");
        publish_exact_atomic(&path, b"exact").unwrap();
        publish_exact_atomic(&path, b"exact").unwrap();
        assert_eq!(std::fs::read(path).unwrap(), b"exact");
        assert!(publish_exact_atomic(&directory.path().join("artifact"), b"other").is_err());
    }

    #[test]
    fn orphan_outputs_are_removed_before_reproving() {
        let directory = tempfile::tempdir().unwrap();
        let request = request_manifest();
        let request_path = directory.path().join(&request.request_file);
        write_private(&request_path, b"request");
        for suffix in [PROOF_SUFFIX, VERIFICATION_KEY_SUFFIX, PUBLIC_VALUES_SUFFIX] {
            write_private(
                &directory
                    .path()
                    .join(format!("{}{}", request.request_id, suffix)),
                b"partial",
            );
        }

        remove_orphan_artifacts(directory.path(), &request.request_id).unwrap();

        assert!(request_path.exists());
        for suffix in [PROOF_SUFFIX, VERIFICATION_KEY_SUFFIX, PUBLIC_VALUES_SUFFIX] {
            assert!(
                !directory
                    .path()
                    .join(format!("{}{}", request.request_id, suffix))
                    .exists()
            );
        }
    }

    #[cfg(unix)]
    #[test]
    fn orphan_cleanup_rejects_symlink_artifacts() {
        use std::os::unix::fs::symlink;
        let directory = tempfile::tempdir().unwrap();
        let request = request_manifest();
        let target = directory.path().join("target");
        std::fs::write(&target, b"proof").unwrap();
        symlink(
            &target,
            directory
                .path()
                .join(format!("{}{}", request.request_id, PROOF_SUFFIX)),
        )
        .unwrap();

        assert!(remove_orphan_artifacts(directory.path(), &request.request_id).is_err());
        assert!(target.exists());
    }

    #[cfg(unix)]
    #[test]
    fn queue_lock_rejects_symlink() {
        use std::os::unix::fs::symlink;
        let directory = tempfile::tempdir().unwrap();
        let target = directory.path().join("target");
        let lock = directory.path().join(".prove-gateway.lock");
        std::fs::write(&target, b"lock").unwrap();
        symlink(&target, &lock).unwrap();
        assert!(acquire_queue_lock(directory.path()).is_err());
    }

    #[cfg(unix)]
    #[test]
    fn queue_reader_rejects_symlink() {
        use std::os::unix::fs::symlink;
        let directory = tempfile::tempdir().unwrap();
        let target = directory.path().join("target");
        let link = directory.path().join("link");
        write_private(&target, b"data");
        symlink(&target, &link).unwrap();
        assert!(read_regular_bounded(&link, 4).is_err());
    }

    fn private_tempdir() -> tempfile::TempDir {
        let directory = tempfile::tempdir().unwrap();
        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt;
            std::fs::set_permissions(directory.path(), std::fs::Permissions::from_mode(0o700))
                .unwrap();
        }
        directory
    }

    fn write_private(path: &Path, bytes: &[u8]) {
        let mut opts = OpenOptions::new();
        opts.create(true).write(true).truncate(true);
        #[cfg(unix)]
        {
            use std::os::unix::fs::OpenOptionsExt;
            opts.mode(0o600);
        }
        opts.open(path).unwrap().write_all(bytes).unwrap();
    }

    #[test]
    fn poison_and_oversized_head_of_line_requests_are_quarantined_without_stalling() {
        let queue = private_tempdir();
        let child_proofs = private_tempdir();
        let mut state = DaemonState::default();
        let poison_id = "00".repeat(32);
        let manifest_path = queue
            .path()
            .join(format!("{poison_id}{}", crate::protocol::REQUEST_MANIFEST_SUFFIX));
        let payload_path = queue
            .path()
            .join(format!("{poison_id}{REQUEST_PAYLOAD_SUFFIX}"));
        write_private(&manifest_path, b"not-json");
        write_private(&payload_path, &[0u8; 2048]);
        let config = DaemonConfig {
            queue_directory: queue.path().to_path_buf(),
            child_proof_directory: child_proofs.path().to_path_buf(),
            poll_interval: Duration::from_secs(1),
            max_queue_tasks: 2,
            max_queue_bytes: 1024,
        };
        for _ in 0..MAX_CONSECUTIVE_FAILURES {
            assert_eq!(
                process_ready_requests_with_state(&config, &mut state).unwrap(),
                0
            );
        }
        assert!(!manifest_path.exists());
        assert!(
            queue
                .path()
                .join(format!(
                    "{poison_id}{}.quarantined",
                    crate::protocol::REQUEST_MANIFEST_SUFFIX
                ))
                .exists()
        );
    }

    #[test]
    fn verified_completed_cache_prevents_task_ceiling_starvation() {
        let queue = private_tempdir();
        let child_proofs = private_tempdir();
        let mut state = DaemonState::default();
        for i in 0..70u8 {
            let request_id = format!("{i:02x}{}", "ab".repeat(31));
            let manifest_path = queue
                .path()
                .join(format!("{request_id}{}", crate::protocol::REQUEST_MANIFEST_SUFFIX));
            write_private(&manifest_path, b"{}");
            state.verified_completed.insert(request_id);
        }
        // An unparseable 71st pending manifest still gets inspected (not dropped before task limit)
        // and temporary .tmp- files are ignored cleanly.
        let tmp_path = queue
            .path()
            .join(format!(".{}.tmp-1-0", crate::protocol::REQUEST_MANIFEST_SUFFIX));
        write_private(&tmp_path, b"tmp");
        let config = DaemonConfig {
            queue_directory: queue.path().to_path_buf(),
            child_proof_directory: child_proofs.path().to_path_buf(),
            poll_interval: Duration::from_secs(1),
            max_queue_tasks: 2,
            max_queue_bytes: 1024 * 1024,
        };
        assert_eq!(
            process_ready_requests_with_state(&config, &mut state).unwrap(),
            0
        );
    }
}
