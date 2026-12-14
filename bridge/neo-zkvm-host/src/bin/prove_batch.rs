//! `prove-batch` — operator-facing CLI for the L2 prover.
//!
//! Three modes:
//! * One-shot execute: `prove-batch <hex>` — runs the guest in SP1's zkVM
//!   without proof generation. Fast, useful for development.
//! * One-shot prove:   `prove-batch --prove <hex> [--out proof.bin]` —
//!   generates a real ZK proof for a single batch and writes proof.bin
//!   + proof.vk + proof.public-values.bin to disk.
//! * Daemon:           `prove-batch daemon --watch <dir> [--archive <dir>]
//!                       [--poll-secs N]` — runs forever, watches `<dir>`
//!   for `*.batch.bin` files (each is a serialized ProofWitnessArtifactV1),
//!   generates a proof for each, writes `<name>.proof.bin` +
//!   `<name>.proof.vk` + `<name>.proof.public-values.bin` next to the input,
//!   and renames the input to
//!   `<name>.batch.bin.done` so it's not re-processed. This is the
//!   recommended production deployment shape: a separate prover process
//!   that the sequencer drops sealed batches into via filesystem (or any
//!   other queue you wire up).

use serde::Serialize;
use sha2::{Digest, Sha256};
use std::collections::HashMap;
use std::ffi::OsStr;
use std::fs::OpenOptions;
use std::io::{Read, Write};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::time::Duration;
use tracing::{error, info, warn};

/// Set by the SIGTERM/SIGINT handler. The daemon loop checks this at the
/// top of every iteration and inside `interruptible_sleep` so a shutdown
/// signal lands cleanly even mid-poll. Proofs in progress are NOT interrupted
/// — they complete first (proof time is bounded), and then the loop exits.
static SHUTDOWN_REQUESTED: AtomicBool = AtomicBool::new(false);
static TEMP_COUNTER: AtomicU64 = AtomicU64::new(0);
const GROTH16_PROOF_BYTES: usize = 356;
const VERIFICATION_KEY_BYTES: usize = 32;
const PUBLIC_VALUES_BYTES: usize = 33;
const RESULT_MANIFEST_SCHEMA_VERSION: u16 = 1;
const RESULT_MANIFEST_SUFFIX: &str = ".proof.result.json";
const SETTLEMENT_ACK_SUFFIX: &str = ".proof.ack";
const SUCCEEDED_STATUS: &str = "succeeded";
const DEFAULT_MAX_QUEUE_BYTES: u64 = 16 * 1024 * 1024 * 1024;
const DEFAULT_MAX_QUEUE_TASKS: usize = 64;
/// Default per-batch proof deadline. `0` disables the watchdog and keeps the
/// historical in-process proving behaviour byte-for-byte.
const DEFAULT_PROVE_TIMEOUT_SECS: u64 = 0;
const PROOF_ARTIFACT_RESERVE_BYTES: u64 = 64 * 1024;
const MAX_CONSECUTIVE_BATCH_FAILURES: u32 = 3;

#[derive(Default)]
struct DaemonState {
    consecutive_failures: HashMap<PathBuf, u32>,
}

struct ParsedBatchArtifact {
    request_id: String,
    expected_public_input_hash: [u8; 32],
    chain_id: u32,
    batch_number: u64,
    gas_consumed: i64,
    proof_system: u8,
    execution_semantic_id: [u8; 32],
    verification_key_id: [u8; 32],
    l1_message_hash: [u8; 32],
    block_context_hash: [u8; 32],
    forced_inclusion_count: u32,
    forced_queue_binding: [u8; 32],
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
struct BatchProofResultManifest {
    schema_version: u16,
    status: &'static str,
    request_id: String,
    request_sha256: String,
    artifact_content_hash: String,
    public_input_hash: String,
    proof_system: u8,
    execution_semantic_id: String,
    verification_key: String,
    request_file: String,
    proof_file: String,
    verification_key_file: String,
    public_values_file: String,
    proof_sha256: String,
    verification_key_sha256: String,
    public_values_sha256: String,
}

#[cfg(unix)]
extern "C" fn shutdown_signal_handler(_sig: i32) {
    SHUTDOWN_REQUESTED.store(true, Ordering::Release);
}

#[cfg(unix)]
fn install_shutdown_signal_handlers() {
    // SAFETY: sigaction is the POSIX-standard signal API (more portable than
    // signal(), which has SysV-vs-BSD reset differences). The handler is
    // marked `extern "C"` and only touches an AtomicBool (signal-safe).
    // SA_RESTART ensures interrupted syscalls (e.g. read from the prover
    // pipe) are transparently retried rather than failing with EINTR.
    unsafe {
        let mut sa: libc::sigaction = std::mem::zeroed();
        sa.sa_sigaction = shutdown_signal_handler as libc::sighandler_t;
        sa.sa_flags = libc::SA_RESTART;
        libc::sigemptyset(&mut sa.sa_mask);
        libc::sigaction(libc::SIGTERM, &sa, std::ptr::null_mut());
        libc::sigaction(libc::SIGINT, &sa, std::ptr::null_mut());
    }
}

#[cfg(not(unix))]
fn install_shutdown_signal_handlers() {}

/// Sleep up to `dur`, but wake every 100ms to check for shutdown.
fn interruptible_sleep(dur: Duration) {
    let step = Duration::from_millis(100);
    let mut remaining = dur;
    while remaining > Duration::ZERO {
        if SHUTDOWN_REQUESTED.load(Ordering::Acquire) {
            return;
        }
        let slice = remaining.min(step);
        std::thread::sleep(slice);
        remaining = remaining.saturating_sub(slice);
    }
}

fn main() {
    // Initialize tracing subscriber for structured logging
    tracing_subscriber::fmt()
        .with_env_filter(
            tracing_subscriber::EnvFilter::try_from_default_env()
                .unwrap_or_else(|_| tracing_subscriber::EnvFilter::new("info")),
        )
        .init();

    let args: Vec<String> = std::env::args().collect();
    if args.len() >= 2 && args[1] == "daemon" {
        run_daemon(&args[2..]);
        return;
    }
    run_oneshot(&args[1..]);
}

// ────────────── one-shot path ──────────────

fn run_oneshot(args: &[String]) {
    let _ = neo_zkvm_host::apply_memory_limit();
    let mut prove_mode = false;
    let mut out_path: Option<String> = None;
    let mut positional: Option<String> = None;
    let mut i = 0;
    while i < args.len() {
        match args[i].as_str() {
            "--prove" => prove_mode = true,
            "--out" => {
                i += 1;
                if i >= args.len() {
                    error!("--out requires a path");
                    std::process::exit(1);
                }
                out_path = Some(args[i].clone());
            }
            "-h" | "--help" => {
                print_usage();
                return;
            }
            other => {
                if positional.is_some() {
                    error!("unexpected argument: {}", other);
                    std::process::exit(1);
                }
                positional = Some(other.to_string());
            }
        }
        i += 1;
    }
    let Some(hex) = positional else {
        print_usage();
        std::process::exit(1);
    };
    let bytes = match hex_decode(&hex) {
        Ok(b) => b,
        Err(e) => {
            error!("invalid hex: {}", e);
            std::process::exit(1);
        }
    };
    if bytes.len() > neo_execution_core::MAX_PROOF_WITNESS_ARTIFACT_BYTES {
        error!(
            "proof witness exceeds {} bytes ({} bytes)",
            neo_execution_core::MAX_PROOF_WITNESS_ARTIFACT_BYTES,
            bytes.len()
        );
        std::process::exit(1);
    }
    let parsed = match parse_batch_artifact_once(&bytes) {
        Ok(p) => p,
        Err(e) => {
            error!("validate witness: {}", e);
            std::process::exit(1);
        }
    };
    if let Err(e) = enforce_artifact_gas_limit(parsed.gas_consumed) {
        error!("gas limit exceeded: {}", e);
        std::process::exit(1);
    }

    if prove_mode {
        let path = out_path.unwrap_or_else(|| "proof.bin".to_string());
        match prove_one(&bytes, Path::new(&path)) {
            Ok(written) => {
                info!(
                    "public_input_hash = 0x{}",
                    hex_encode(&written.public_input_hash)
                );
                info!("proof_bytes_len   = {}", written.proof_len);
                info!("vk_bytes_len      = {}", written.vk_len);
                info!("public_values_len = {}", written.public_values_len);
                info!("proof_path        = {}", written.proof_path.display());
                info!("vk_path           = {}", written.vk_path.display());
                info!(
                    "public_values_path= {}",
                    written.public_values_path.display()
                );
            }
            Err(e) => {
                error!("proof generation failed: {}", e);
                std::process::exit(1);
            }
        }
    } else {
        match neo_zkvm_host::execute(&bytes) {
            Ok(result) => {
                info!(
                    "public_input_hash = 0x{}",
                    hex_encode(&result.public_input_hash)
                );
                info!("cycles            = {}", result.cycles);
            }
            Err(e) => {
                error!("execution failed: {}", e);
                std::process::exit(1);
            }
        }
    }
}

// ────────────── daemon path ──────────────

struct DaemonConfig {
    watch: PathBuf,
    archive: Option<PathBuf>,
    gateway_sidecars: Option<PathBuf>,
    poll_secs: u64,
    max_queue_bytes: u64,
    max_queue_tasks: usize,
    /// Per-batch proof deadline in seconds. `0` proves in-process with no
    /// watchdog; a positive value proves in a child process the daemon kills
    /// once the deadline passes, so one wedged proof cannot block the queue.
    prove_timeout_secs: u64,
}

/// The single startup line an operator reads to confirm the daemon's effective
/// configuration. It must state whether the per-proof watchdog is armed: with
/// `--prove-timeout-secs 0` the daemon proves in-process and a wedged proof
/// blocks the queue forever, which is indistinguishable from a healthy slow
/// proof unless the startup log says so.
fn daemon_startup_summary(cfg: &DaemonConfig) -> String {
    let archive = cfg
        .archive
        .as_ref()
        .map(|p| p.display().to_string())
        .unwrap_or_else(|| "<rename in place>".to_string());
    let sidecars = cfg
        .gateway_sidecars
        .as_ref()
        .map(|path| path.display().to_string())
        .unwrap_or_else(|| "<disabled>".to_string());
    let watchdog = if cfg.prove_timeout_secs == 0 {
        "in-process, no deadline".to_string()
    } else {
        format!(
            "{}s deadline, child process killed at deadline",
            cfg.prove_timeout_secs
        )
    };
    format!(
        "prove-batch daemon: watching {} (poll every {}s, archive: {}, Gateway sidecars: {}, max bytes: {}, max tasks: {}, proof watchdog: {})",
        cfg.watch.display(),
        cfg.poll_secs,
        archive,
        sidecars,
        cfg.max_queue_bytes,
        cfg.max_queue_tasks,
        watchdog,
    )
}

fn run_daemon(args: &[String]) {
    let _ = neo_zkvm_host::apply_memory_limit();
    let cfg = parse_daemon_args(args).unwrap_or_else(|e| {
        error!("{}", e);
        print_usage();
        std::process::exit(1);
    });

    if let Err(error) = prepare_private_directory(&cfg.watch, "--watch") {
        error!("{}", error);
        std::process::exit(1);
    }
    if let Some(a) = &cfg.archive
        && let Err(error) = prepare_private_directory(a, "--archive")
    {
        error!("{}", error);
        std::process::exit(1);
    }
    if let Some(directory) = &cfg.gateway_sidecars
        && let Err(error) = prepare_private_directory(directory, "--gateway-sidecars")
    {
        error!("{}", error);
        std::process::exit(1);
    }

    info!("{}", daemon_startup_summary(&cfg));

    // Install SIGTERM/SIGINT handlers so a k8s/systemd shutdown lands
    // cleanly. An in-flight proof completes first (sp1 prove is bounded
    // wall-time, no interrupt point inside it); the next loop iteration
    // sees the flag and exits.
    install_shutdown_signal_handlers();

    // Single-instance guard: acquire an exclusive advisory flock on a sentinel
    // file inside --watch. Without this, two prove-batch daemons pointed at the
    // same dir would both pick up the same *.batch.bin and double-prove (the
    // rename-on-success is the only existing dedup; it races between the two
    // daemons). On Linux the OS releases the flock when the process exits, so
    // we just need to hold the File alive for the daemon lifetime.
    let _lock = match acquire_watch_lock(&cfg.watch) {
        Ok(file) => file,
        Err(e) => {
            error!("{}", e);
            std::process::exit(1);
        }
    };

    let mut state = DaemonState::default();
    loop {
        if SHUTDOWN_REQUESTED.load(Ordering::Acquire) {
            info!("prove-batch daemon: shutdown signal received — exiting cleanly");
            return;
        }
        match scan_once_with_state(&cfg, &mut state) {
            Ok(processed) => {
                if processed > 0 {
                    info!("processed {} batch(es) this tick", processed);
                }
            }
            Err(e) => {
                error!("scan error: {}", e);
            }
        }
        interruptible_sleep(Duration::from_secs(cfg.poll_secs));
    }
}

/// Acquire an exclusive advisory `flock` on `watch_dir/.prove-batch.lock`.
/// Returns the held `File` (released on Drop = process exit). Errors with a
/// clear message if another daemon already holds the lock.
#[cfg(unix)]
fn acquire_watch_lock(watch_dir: &Path) -> Result<std::fs::File, String> {
    use std::fs::OpenOptions;
    use std::os::fd::AsRawFd;
    use std::os::unix::fs::OpenOptionsExt;
    let lock_path = watch_dir.join(".prove-batch.lock");
    let lock_file = OpenOptions::new()
        .create(true)
        .write(true)
        .truncate(false)
        .custom_flags(libc::O_NOFOLLOW)
        .mode(0o600)
        .open(&lock_path)
        .map_err(|e| format!("open {} for flock: {}", lock_path.display(), e))?;
    if !lock_file
        .metadata()
        .map_err(|error| format!("inspect {}: {error}", lock_path.display()))?
        .file_type()
        .is_file()
    {
        return Err(format!(
            "prove-batch lock must be a regular file: {}",
            lock_path.display()
        ));
    }
    let fd = lock_file.as_raw_fd();
    // SAFETY: fd is a valid file descriptor we just obtained from a successful
    // open + held alive by `lock_file`. flock is signal-safe.
    let rc = unsafe { libc::flock(fd, libc::LOCK_EX | libc::LOCK_NB) };
    if rc != 0 {
        let err = std::io::Error::last_os_error();
        return Err(format!(
            "another prove-batch daemon already holds the lock on {} ({}). \
             Stop the other instance or pick a different --watch.",
            watch_dir.display(),
            err,
        ));
    }
    Ok(lock_file)
}

#[cfg(not(unix))]
fn acquire_watch_lock(_watch_dir: &Path) -> Result<std::fs::File, String> {
    // Non-Unix: skip the flock. Caller is responsible for not running two
    // daemons. (The watch loop's rename-on-success is best-effort dedup.)
    Err("prove-batch single-instance lock is currently Unix-only".into())
}

fn parse_daemon_args(args: &[String]) -> Result<DaemonConfig, String> {
    let mut watch: Option<PathBuf> = None;
    let mut archive: Option<PathBuf> = None;
    let mut gateway_sidecars: Option<PathBuf> = None;
    let mut poll_secs: u64 = 5;
    let mut max_queue_bytes = DEFAULT_MAX_QUEUE_BYTES;
    let mut max_queue_tasks = DEFAULT_MAX_QUEUE_TASKS;
    let mut prove_timeout_secs = DEFAULT_PROVE_TIMEOUT_SECS;
    let mut i = 0;
    while i < args.len() {
        match args[i].as_str() {
            "--watch" => {
                i += 1;
                if i >= args.len() {
                    return Err("--watch requires a path".into());
                }
                watch = Some(PathBuf::from(&args[i]));
            }
            "--archive" => {
                i += 1;
                if i >= args.len() {
                    return Err("--archive requires a path".into());
                }
                archive = Some(PathBuf::from(&args[i]));
            }
            "--gateway-sidecars" => {
                i += 1;
                if i >= args.len() {
                    return Err("--gateway-sidecars requires a path".into());
                }
                gateway_sidecars = Some(PathBuf::from(&args[i]));
            }
            "--poll-secs" => {
                i += 1;
                if i >= args.len() {
                    return Err("--poll-secs requires an integer".into());
                }
                poll_secs = args[i]
                    .parse()
                    .map_err(|error| format!("--poll-secs: {error}"))?;
                if poll_secs == 0 {
                    return Err("--poll-secs must be positive".into());
                }
            }
            "--max-queue-bytes" => {
                i += 1;
                if i >= args.len() {
                    return Err("--max-queue-bytes requires an integer".into());
                }
                max_queue_bytes = args[i]
                    .parse()
                    .map_err(|error| format!("--max-queue-bytes: {error}"))?;
                if max_queue_bytes == 0 {
                    return Err("--max-queue-bytes must be positive".into());
                }
            }
            "--max-queue-tasks" => {
                i += 1;
                if i >= args.len() {
                    return Err("--max-queue-tasks requires an integer".into());
                }
                max_queue_tasks = args[i]
                    .parse()
                    .map_err(|error| format!("--max-queue-tasks: {error}"))?;
                if max_queue_tasks == 0 {
                    return Err("--max-queue-tasks must be positive".into());
                }
            }
            "--prove-timeout-secs" => {
                i += 1;
                if i >= args.len() {
                    return Err("--prove-timeout-secs requires an integer".into());
                }
                prove_timeout_secs = args[i]
                    .parse()
                    .map_err(|error| format!("--prove-timeout-secs: {error}"))?;
            }
            "-h" | "--help" => {
                print_usage();
                std::process::exit(0);
            }
            other => return Err(format!("unexpected daemon argument: {other}")),
        }
        i += 1;
    }
    let watch = watch.ok_or_else(|| "daemon: --watch <dir> is required".to_string())?;
    Ok(DaemonConfig {
        watch,
        archive,
        gateway_sidecars,
        poll_secs,
        max_queue_bytes,
        max_queue_tasks,
        prove_timeout_secs,
    })
}

/// One pass over the watch dir: prove every `*.batch.bin` we find and
/// atomically rename it so we don't re-pick it up next tick.
#[allow(dead_code)]
fn scan_once(cfg: &DaemonConfig) -> Result<usize, String> {
    let mut state = DaemonState::default();
    scan_once_with_state(cfg, &mut state)
}

fn scan_once_with_state(cfg: &DaemonConfig, state: &mut DaemonState) -> Result<usize, String> {
    validate_non_symlink_directory(&cfg.watch, "watch directory")?;
    if let Some(archive) = &cfg.archive {
        validate_non_symlink_directory(archive, "archive directory")?;
    }
    if let Some(directory) = &cfg.gateway_sidecars {
        validate_non_symlink_directory(directory, "Gateway sidecar directory")?;
    }
    let pruned = prune_acknowledged(cfg)?;
    if pruned > 0 {
        info!(
            "pruned {} settlement-confirmed proof artifact set(s)",
            pruned
        );
    }
    ensure_queue_capacity(cfg)?;
    let mut processed = 0usize;
    let entries = std::fs::read_dir(&cfg.watch)
        .map_err(|e| format!("read_dir {}: {}", cfg.watch.display(), e))?;
    let mut batches = Vec::new();
    for entry in entries {
        let entry = match entry {
            Ok(entry) => entry,
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => continue,
            Err(error) => return Err(format!("read_dir entry: {error}")),
        };
        let path = entry.path();
        if path
            .file_name()
            .and_then(OsStr::to_str)
            .is_some_and(|name| !name.contains(".tmp-") && name.ends_with(".batch.bin"))
        {
            batches.push(path);
        }
    }
    // Sort so processing order is deterministic across hosts (lexical = batch-number
    // order if the sequencer names files like 00000042.batch.bin).
    batches.sort();
    for path in batches {
        if SHUTDOWN_REQUESTED.load(Ordering::Acquire) {
            info!("prove-batch daemon: shutdown signal received mid-scan — stopping batch loop");
            break;
        }
        ensure_queue_capacity(cfg)?;
        let name = path
            .file_name()
            .and_then(OsStr::to_str)
            .unwrap_or("<unnamed>")
            .to_string();
        let bytes = match read_private_regular_bounded(
            &path,
            neo_execution_core::MAX_PROOF_WITNESS_ARTIFACT_BYTES,
            "batch proof request",
        ) {
            Ok(b) => b,
            Err(e) => {
                error!("read {}: {}", path.display(), e);
                record_batch_failure(&path, state);
                continue;
            }
        };
        let parsed = match parse_batch_artifact_once(&bytes) {
            Ok(value) => value,
            Err(error) => {
                error!("validate {}: {}", path.display(), error);
                record_batch_failure(&path, state);
                continue;
            }
        };
        let expected_name = format!("{}.batch.bin", parsed.request_id);
        if name != expected_name {
            error!(
                "rejecting non-canonical batch filename {}: expected {}",
                name, expected_name
            );
            record_batch_failure(&path, state);
            continue;
        }
        if let Err(error) = enforce_artifact_gas_limit(parsed.gas_consumed) {
            error!("rejecting {} due to gas limit: {}", name, error);
            record_batch_failure(&path, state);
            continue;
        }
        let stem = parsed.request_id.as_str();
        let proof_path = path.with_file_name(format!("{stem}.proof.bin"));
        info!("proving {} ({} bytes)...", name, bytes.len());
        let t0 = std::time::Instant::now();
        let proof_result = match recover_or_clean_existing_proof_with_hash(
            parsed.expected_public_input_hash,
            &proof_path,
        ) {
            Ok(Some(written)) => {
                info!("  recovering verified proof artifacts for {}", name);
                Ok(written)
            }
            Ok(None) => {
                if cfg.prove_timeout_secs == 0 {
                    prove_one(&bytes, &proof_path)
                } else {
                    prove_one_bounded(
                        &bytes,
                        &proof_path,
                        parsed.expected_public_input_hash,
                        Duration::from_secs(cfg.prove_timeout_secs),
                    )
                }
            }
            Err(error) => Err(error),
        };
        match proof_result {
            Ok(written) => {
                if let Some(directory) = &cfg.gateway_sidecars
                    && let Err(error) =
                        publish_gateway_sidecar(&bytes, &parsed, &written, directory)
                {
                    error!("  ✗ {} Gateway sidecar failed: {}", name, error);
                    record_batch_failure(&path, state);
                    continue;
                }
                if let Err(error) =
                    publish_batch_result_manifest_with_parsed(&bytes, &parsed, &written)
                {
                    error!("  ✗ {} result manifest failed: {}", name, error);
                    record_batch_failure(&path, state);
                    continue;
                }
                state.consecutive_failures.remove(&path);
                info!(
                    "  ✓ {} → public_input_hash=0x{} proof={}B vk={}B public-values={}B in {:?}",
                    name,
                    hex_encode(&written.public_input_hash),
                    written.proof_len,
                    written.vk_len,
                    written.public_values_len,
                    t0.elapsed()
                );
                if let Err(e) = finalize_input(&path, cfg, &bytes) {
                    warn!("  failed to archive/rename {}: {}", path.display(), e);
                }
                processed += 1;
            }
            Err(e) => {
                error!("  ✗ {} failed: {}", name, e);
                record_batch_failure(&path, state);
            }
        }
    }
    Ok(processed)
}

fn enforce_artifact_gas_limit(gas_consumed: i64) -> Result<(), String> {
    let gas_u64 = u64::try_from(gas_consumed)
        .map_err(|_| format!("negative batch gas_consumed: {gas_consumed}"))?;
    neo_zkvm_host::enforce_batch_gas_limit(gas_u64)
}

fn record_batch_failure(path: &Path, state: &mut DaemonState) {
    let failures = state
        .consecutive_failures
        .entry(path.to_path_buf())
        .and_modify(|count| *count = count.saturating_add(1))
        .or_insert(1);
    if *failures < MAX_CONSECUTIVE_BATCH_FAILURES {
        return;
    }
    state.consecutive_failures.remove(path);
    let Some(file_name) = path.file_name().and_then(OsStr::to_str) else {
        return;
    };
    let quarantined = path.with_file_name(format!("{file_name}.quarantined"));
    match std::fs::rename(path, &quarantined) {
        Ok(()) => {
            if let Some(stem) = file_name.strip_suffix(".batch.bin") {
                for suffix in [
                    ".proof.bin",
                    ".proof.vk",
                    ".proof.public-values.bin",
                    RESULT_MANIFEST_SUFFIX,
                ] {
                    let _ = remove_private_regular_if_exists(
                        &path.with_file_name(format!("{stem}{suffix}")),
                        "quarantined batch partial artifact",
                    );
                }
            }
            let _ = sync_parent_directory(path);
            error!(
                "quarantined poison-pill batch after {} consecutive failures: {}",
                MAX_CONSECUTIVE_BATCH_FAILURES,
                quarantined.display()
            );
        }
        Err(error) => {
            error!(
                "failed to quarantine poison-pill batch {}: {}",
                path.display(),
                error
            );
        }
    }
}

fn parse_batch_artifact_once(request_bytes: &[u8]) -> Result<ParsedBatchArtifact, String> {
    let artifact = neo_execution_core::parse_proof_witness_artifact(request_bytes)
        .map_err(|error| format!("parse proof witness artifact: {error}"))?;
    let content_hash = request_bytes
        .get(request_bytes.len().saturating_sub(32)..)
        .filter(|bytes| bytes.len() == 32)
        .ok_or_else(|| "proof witness artifact has no content hash".to_string())?;
    let expected_public_input_hash = neo_execution_core::hash_public_inputs_v2(
        artifact.public_inputs.chain_id,
        artifact.public_inputs.batch_number,
        artifact.public_inputs.first_block,
        artifact.public_inputs.last_block,
        &artifact.public_inputs.pre_state_root,
        &artifact.public_inputs.post_state_root,
        &artifact.public_inputs.tx_root,
        &artifact.public_inputs.receipt_root,
        &artifact.public_inputs.withdrawal_root,
        &artifact.public_inputs.l2_to_l1_message_root,
        &artifact.public_inputs.l2_to_l2_message_root,
        &artifact.public_inputs.l1_message_hash,
        &artifact.public_inputs.da_commitment,
        &artifact.public_inputs.block_context_hash,
        artifact.public_inputs.forced_inclusion_count,
        &artifact.public_inputs.forced_queue_binding,
    );
    if artifact.proof_system != 1 {
        return Err(format!(
            "unsupported proof_system {} (expected 1 / SP1)",
            artifact.proof_system
        ));
    }
    if artifact.execution_semantic_id
        != neo_execution_core::SP1_STATEFUL_NEO_VM_V1_EXECUTION_SEMANTIC_ID
    {
        return Err(format!(
            "unexpected execution semantic id 0x{}",
            hex_encode(&artifact.execution_semantic_id)
        ));
    }
    if artifact.verification_key_id != neo_zkvm_host::NEO_ZKVM_GUEST_VK_BYTES32 {
        return Err(format!(
            "artifact verification_key_id 0x{} differs from pinned guest VK 0x{}",
            hex_encode(&artifact.verification_key_id),
            hex_encode(&neo_zkvm_host::NEO_ZKVM_GUEST_VK_BYTES32)
        ));
    }
    Ok(ParsedBatchArtifact {
        request_id: hex_encode(content_hash),
        expected_public_input_hash,
        chain_id: artifact.chain_id,
        batch_number: artifact.batch_number,
        gas_consumed: artifact.execution_result.gas_consumed,
        proof_system: artifact.proof_system,
        execution_semantic_id: artifact.execution_semantic_id,
        verification_key_id: artifact.verification_key_id,
        l1_message_hash: artifact.public_inputs.l1_message_hash,
        block_context_hash: artifact.public_inputs.block_context_hash,
        forced_inclusion_count: artifact.public_inputs.forced_inclusion_count,
        forced_queue_binding: artifact.public_inputs.forced_queue_binding,
    })
}

#[cfg(test)]
fn canonical_request_id(request_bytes: &[u8]) -> Result<String, String> {
    neo_execution_core::parse_proof_witness_artifact(request_bytes)
        .map_err(|error| format!("parse proof witness artifact: {error}"))?;
    let content_hash = request_bytes
        .get(request_bytes.len().saturating_sub(32)..)
        .filter(|bytes| bytes.len() == 32)
        .ok_or_else(|| "proof witness artifact has no content hash".to_string())?;
    Ok(hex_encode(content_hash))
}

fn publish_batch_result_manifest_with_parsed(
    request_bytes: &[u8],
    parsed: &ParsedBatchArtifact,
    terminal: &WrittenProof,
) -> Result<(), String> {
    let request_id = &parsed.request_id;
    let request_file = format!("{request_id}.batch.bin");
    let proof_file = format!("{request_id}.proof.bin");
    let verification_key_file = format!("{request_id}.proof.vk");
    let public_values_file = format!("{request_id}.proof.public-values.bin");
    require_file_name(&terminal.proof_path, &proof_file)?;
    require_file_name(&terminal.vk_path, &verification_key_file)?;
    require_file_name(&terminal.public_values_path, &public_values_file)?;

    let proof = read_regular_bounded(&terminal.proof_path, GROTH16_PROOF_BYTES)
        .map_err(|error| format!("read {}: {error}", terminal.proof_path.display()))?;
    let verification_key = read_regular_bounded(&terminal.vk_path, VERIFICATION_KEY_BYTES)
        .map_err(|error| format!("read {}: {error}", terminal.vk_path.display()))?;
    let public_values = read_regular_bounded(&terminal.public_values_path, PUBLIC_VALUES_BYTES)
        .map_err(|error| format!("read {}: {error}", terminal.public_values_path.display()))?;
    if proof.len() != GROTH16_PROOF_BYTES
        || verification_key.len() != VERIFICATION_KEY_BYTES
        || public_values.len() != PUBLIC_VALUES_BYTES
    {
        return Err("proof result artifacts have non-canonical lengths".into());
    }
    let expected_public_input_hash = parsed.expected_public_input_hash;
    if terminal.public_input_hash != expected_public_input_hash
        || public_values[0] != 0
        || public_values[1..] != expected_public_input_hash
    {
        return Err("proof result public values do not bind the canonical artifact".into());
    }
    if verification_key != parsed.verification_key_id {
        return Err("proof result verification key differs from the witness artifact".into());
    }

    let manifest = BatchProofResultManifest {
        schema_version: RESULT_MANIFEST_SCHEMA_VERSION,
        status: SUCCEEDED_STATUS,
        request_id: request_id.clone(),
        request_sha256: sha256_hex(request_bytes),
        artifact_content_hash: request_id.clone(),
        public_input_hash: hex_encode(&expected_public_input_hash),
        proof_system: parsed.proof_system,
        execution_semantic_id: hex_encode(&parsed.execution_semantic_id),
        verification_key: hex_encode(&verification_key),
        request_file,
        proof_file,
        verification_key_file,
        public_values_file,
        proof_sha256: sha256_hex(&proof),
        verification_key_sha256: sha256_hex(&verification_key),
        public_values_sha256: sha256_hex(&public_values),
    };
    let bytes = serde_json::to_vec(&manifest)
        .map_err(|error| format!("serialize proof result manifest: {error}"))?;
    let directory = terminal
        .proof_path
        .parent()
        .filter(|path| !path.as_os_str().is_empty())
        .unwrap_or_else(|| Path::new("."));
    publish_exact_atomic(
        &directory.join(format!("{request_id}{RESULT_MANIFEST_SUFFIX}")),
        &bytes,
    )
}

fn require_file_name(path: &Path, expected: &str) -> Result<(), String> {
    if path.file_name().and_then(OsStr::to_str) == Some(expected) {
        Ok(())
    } else {
        Err(format!(
            "proof result artifact has non-canonical filename: {}",
            path.display()
        ))
    }
}

fn sha256_hex(bytes: &[u8]) -> String {
    hex_encode(&Sha256::digest(bytes))
}

fn publish_gateway_sidecar(
    request_bytes: &[u8],
    parsed: &ParsedBatchArtifact,
    terminal: &WrittenProof,
    directory: &Path,
) -> Result<(), String> {
    validate_non_symlink_directory(directory, "Gateway sidecar directory")?;
    let expected_filename = neo_zkvm_gateway_guest::canonical_child_sidecar_filename(
        parsed.chain_id,
        parsed.batch_number,
        &parsed.expected_public_input_hash,
    );
    let sidecar_path = directory.join(&expected_filename);
    let existing_valid = (|| -> Result<bool, String> {
        let existing_bytes = read_private_regular_bounded(
            &sidecar_path,
            neo_zkvm_gateway_guest::MAX_CHILD_SIDECAR_BYTES,
            "existing Gateway sidecar",
        )?;
        let existing_sidecar = neo_zkvm_gateway_guest::parse_child_sidecar(&existing_bytes)
            .map_err(|e| format!("parse existing Gateway sidecar: {e}"))?;
        if existing_sidecar.chain_id != parsed.chain_id
            || existing_sidecar.batch_number != parsed.batch_number
            || existing_sidecar.public_input_hash != parsed.expected_public_input_hash
            || existing_sidecar.l1_message_hash != parsed.l1_message_hash
            || existing_sidecar.block_context_hash != parsed.block_context_hash
            || existing_sidecar.forced_inclusion_count != parsed.forced_inclusion_count
            || existing_sidecar.forced_queue_binding != parsed.forced_queue_binding
        {
            return Err("existing Gateway sidecar metadata differs".into());
        }
        neo_zkvm_host::verify_compressed_proof(
            &existing_sidecar.proof_bytes,
            &parsed.expected_public_input_hash,
        )?;
        Ok(true)
    })();
    if matches!(existing_valid, Ok(true)) {
        return Ok(());
    }
    // Remove any stale/corrupt regular non-symlink existing sidecar before regenerating.
    if let Ok(meta) = std::fs::symlink_metadata(&sidecar_path)
        && !meta.file_type().is_symlink()
        && meta.file_type().is_file()
    {
        let _ = std::fs::remove_file(&sidecar_path);
    }
    let recursive = neo_zkvm_host::prove_compressed(request_bytes)?;
    if recursive.public_input_hash != terminal.public_input_hash {
        return Err(
            "terminal and compressed proofs committed different public-input hashes".into(),
        );
    }
    let child = neo_zkvm_gateway_guest::RecursiveChildSidecar {
        chain_id: recursive.chain_id,
        batch_number: recursive.batch_number,
        public_input_hash: recursive.public_input_hash,
        l1_message_hash: recursive.l1_message_hash,
        block_context_hash: recursive.block_context_hash,
        forced_inclusion_count: recursive.forced_inclusion_count,
        forced_queue_binding: recursive.forced_queue_binding,
        proof_bytes: recursive.proof_bytes,
    };
    let sidecar = neo_zkvm_gateway_guest::encode_child_sidecar(&child)
        .map_err(|error| format!("encode recursive child sidecar: {error}"))?;
    let filename = neo_zkvm_gateway_guest::canonical_child_sidecar_filename(
        child.chain_id,
        child.batch_number,
        &child.public_input_hash,
    );
    publish_exact_atomic(&directory.join(filename), &sidecar)
}

fn publish_exact_atomic(path: &Path, bytes: &[u8]) -> Result<(), String> {
    match read_regular_bounded(path, bytes.len()) {
        Ok(existing) => {
            validate_private_regular_file(path, "existing idempotent artifact")?;
            if existing == bytes {
                return Ok(());
            }
            return Err(format!(
                "existing idempotent artifact differs: {}",
                path.display()
            ));
        }
        Err(error) if error.kind() != std::io::ErrorKind::NotFound => {
            return Err(format!("inspect existing {}: {error}", path.display()));
        }
        Err(_) => {}
    }

    let file_name = path
        .file_name()
        .and_then(OsStr::to_str)
        .ok_or_else(|| "artifact filename is not valid UTF-8".to_string())?;
    let suffix = TEMP_COUNTER.fetch_add(1, Ordering::Relaxed);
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
            .map_err(|error| format!("create {}: {error}", temporary.display()))?;
        file.write_all(bytes)
            .map_err(|error| format!("write {}: {error}", temporary.display()))?;
        file.sync_all()
            .map_err(|error| format!("sync {}: {error}", temporary.display()))?;
        match std::fs::hard_link(&temporary, path) {
            Ok(()) => {
                sync_parent_directory(path)?;
                Ok(())
            }
            Err(error) if error.kind() == std::io::ErrorKind::AlreadyExists => {
                validate_private_regular_file(path, "existing idempotent artifact")?;
                let existing = read_regular_bounded(path, bytes.len()).map_err(|read_error| {
                    format!("inspect existing {}: {read_error}", path.display())
                })?;
                if existing == bytes {
                    Ok(())
                } else {
                    Err(format!("publish {}: {error}", path.display()))
                }
            }
            Err(error) => Err(format!("publish {}: {error}", path.display())),
        }
    })();
    let _ = std::fs::remove_file(&temporary);
    result
}

fn prune_acknowledged(cfg: &DaemonConfig) -> Result<usize, String> {
    let mut acknowledgements = Vec::new();
    for entry in std::fs::read_dir(&cfg.watch)
        .map_err(|error| format!("read_dir {}: {error}", cfg.watch.display()))?
    {
        let path = entry
            .map_err(|error| format!("read_dir {} entry: {error}", cfg.watch.display()))?
            .path();
        if path
            .file_name()
            .and_then(OsStr::to_str)
            .is_some_and(|name| name.ends_with(SETTLEMENT_ACK_SUFFIX))
        {
            acknowledgements.push(path);
        }
    }
    acknowledgements.sort();
    let mut pruned = 0usize;
    for acknowledgement in acknowledgements {
        let Some(name) = acknowledgement
            .file_name()
            .and_then(OsStr::to_str)
            .map(str::to_owned)
        else {
            warn!(
                "quarantining non-UTF8 settlement acknowledgement: {}",
                acknowledgement.display()
            );
            quarantine_bad_ack(&acknowledgement);
            continue;
        };
        let Some(request_id) = name.strip_suffix(SETTLEMENT_ACK_SUFFIX) else {
            quarantine_bad_ack(&acknowledgement);
            continue;
        };
        if request_id.len() != 64
            || !request_id
                .bytes()
                .all(|byte| byte.is_ascii_digit() || (b'a'..=b'f').contains(&byte))
        {
            warn!(
                "quarantining invalid settlement acknowledgement filename: {}",
                acknowledgement.display()
            );
            quarantine_bad_ack(&acknowledgement);
            continue;
        }
        let Ok(expected) = hex::decode(request_id) else {
            quarantine_bad_ack(&acknowledgement);
            continue;
        };
        let actual = match read_private_regular_bounded(
            &acknowledgement,
            32,
            "settlement acknowledgement",
        ) {
            Ok(bytes) => bytes,
            Err(error) => {
                warn!(
                    "quarantining unreadable acknowledgement {}: {error}",
                    acknowledgement.display()
                );
                quarantine_bad_ack(&acknowledgement);
                continue;
            }
        };
        if actual != expected {
            warn!(
                "quarantining mismatched acknowledgement bytes: {}",
                acknowledgement.display()
            );
            quarantine_bad_ack(&acknowledgement);
            continue;
        }

        for suffix in [
            ".batch.bin",
            ".batch.bin.done",
            ".proof.bin",
            ".proof.vk",
            ".proof.public-values.bin",
            RESULT_MANIFEST_SUFFIX,
        ] {
            let _ = remove_private_regular_if_exists(
                &cfg.watch.join(format!("{request_id}{suffix}")),
                "acknowledged SP1 artifact",
            )?;
        }
        if let Some(archive) = &cfg.archive {
            let removed = remove_private_regular_if_exists(
                &archive.join(format!("{request_id}.batch.bin")),
                "archived acknowledged SP1 request",
            )?;
            if removed {
                sync_directory(archive)?;
            }
        }
        std::fs::remove_file(&acknowledgement)
            .map_err(|error| format!("remove {}: {error}", acknowledgement.display()))?;
        sync_parent_directory(&acknowledgement)?;
        pruned += 1;
    }
    Ok(pruned)
}

fn ensure_queue_capacity(cfg: &DaemonConfig) -> Result<(), String> {
    let (queue_bytes, queue_tasks) = queue_usage(cfg)?;
    if queue_tasks > cfg.max_queue_tasks
        || queue_bytes.saturating_add(PROOF_ARTIFACT_RESERVE_BYTES) > cfg.max_queue_bytes
    {
        return Err(format!(
            "SP1 queue backpressure hard-stop: bytes={queue_bytes}/{} tasks={queue_tasks}/{}",
            cfg.max_queue_bytes, cfg.max_queue_tasks
        ));
    }
    Ok(())
}

fn queue_usage(cfg: &DaemonConfig) -> Result<(u64, usize), String> {
    let mut bytes = 0u64;
    let mut request_ids = std::collections::BTreeSet::new();
    let directories = std::iter::once(cfg.watch.as_path()).chain(cfg.archive.as_deref());
    for directory in directories {
        for entry in std::fs::read_dir(directory)
            .map_err(|error| format!("read_dir {}: {error}", directory.display()))?
        {
            let entry = match entry {
                Ok(entry) => entry,
                Err(error) if error.kind() == std::io::ErrorKind::NotFound => continue,
                Err(error) => return Err(format!("read_dir entry: {error}")),
            };
            let path = entry.path();
            if let Some(file_name) = path.file_name().and_then(OsStr::to_str)
                && (file_name.contains(".tmp-") || file_name.ends_with(".quarantined"))
            {
                continue;
            }
            let metadata = match std::fs::symlink_metadata(&path) {
                Ok(metadata) => metadata,
                Err(error) if error.kind() == std::io::ErrorKind::NotFound => continue,
                Err(error) => return Err(format!("inspect {}: {error}", path.display())),
            };
            if metadata.file_type().is_symlink() || !metadata.file_type().is_file() {
                return Err(format!(
                    "SP1 queue entries must be regular non-symlink files: {}",
                    path.display()
                ));
            }
            if let Some(name) = path.file_name().and_then(OsStr::to_str)
                && let Some(request_id) = canonical_artifact_request_id(name)
            {
                validate_private_regular_file_metadata(&metadata, &path, "SP1 queue artifact")?;
                bytes = bytes
                    .checked_add(metadata.len())
                    .ok_or_else(|| "SP1 queue byte count overflow".to_string())?;
                request_ids.insert(request_id.to_owned());
            } else {
                warn!("ignoring unrecognized queue file: {}", path.display());
            }
        }
    }
    Ok((bytes, request_ids.len()))
}

fn canonical_artifact_request_id(name: &str) -> Option<&str> {
    const SUFFIXES: [&str; 7] = [
        ".batch.bin",
        ".batch.bin.done",
        ".proof.bin",
        ".proof.vk",
        ".proof.public-values.bin",
        RESULT_MANIFEST_SUFFIX,
        SETTLEMENT_ACK_SUFFIX,
    ];
    let request_id = SUFFIXES
        .iter()
        .find_map(|suffix| name.strip_suffix(suffix))?;
    (request_id.len() == 64
        && request_id
            .bytes()
            .all(|byte| byte.is_ascii_digit() || (b'a'..=b'f').contains(&byte)))
    .then_some(request_id)
}

fn remove_private_regular_if_exists(path: &Path, description: &str) -> Result<bool, String> {
    match std::fs::symlink_metadata(path) {
        Ok(metadata) => {
            if metadata.file_type().is_symlink() || !metadata.file_type().is_file() {
                return Err(format!(
                    "{description} must be a regular non-symlink file: {}",
                    path.display()
                ));
            }
            validate_private_regular_file_metadata(&metadata, path, description)?;
            std::fs::remove_file(path)
                .map_err(|error| format!("remove {}: {error}", path.display()))?;
            Ok(true)
        }
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => Ok(false),
        Err(error) => Err(format!("inspect {}: {error}", path.display())),
    }
}

fn finalize_input(path: &Path, cfg: &DaemonConfig, expected: &[u8]) -> Result<(), String> {
    let current = read_regular_bounded(path, expected.len())
        .map_err(|error| format!("re-read {} before finalization: {error}", path.display()))?;
    if current != expected {
        return Err(format!(
            "input changed while proving and will not be finalized: {}",
            path.display()
        ));
    }
    let name = path.file_name().ok_or("input path has no file name")?;
    if let Some(archive) = &cfg.archive {
        let dest = archive.join(name);
        finalize_exact_no_replace(path, &dest)?;
    } else {
        let mut dest = path.to_path_buf();
        let new_name = format!(
            "{}.done",
            path.file_name().and_then(OsStr::to_str).unwrap_or("")
        );
        dest.set_file_name(new_name);
        finalize_exact_no_replace(path, &dest)?;
    }
    Ok(())
}

fn validate_non_symlink_directory(path: &Path, description: &str) -> Result<(), String> {
    let metadata = std::fs::symlink_metadata(path)
        .map_err(|error| format!("inspect {description} {}: {error}", path.display()))?;
    if metadata.file_type().is_symlink() || !metadata.file_type().is_dir() {
        return Err(format!(
            "{description} must be a non-symlink directory: {}",
            path.display()
        ));
    }
    validate_private_directory_metadata(&metadata, path, description)?;
    Ok(())
}

fn quarantine_bad_ack(acknowledgement: &Path) {
    let Some(name) = acknowledgement.file_name().and_then(OsStr::to_str) else {
        return;
    };
    let quarantined = acknowledgement.with_file_name(format!("{name}.quarantined"));
    let _ = std::fs::rename(acknowledgement, &quarantined);
}

fn prepare_private_directory(path: &Path, description: &str) -> Result<(), String> {
    std::fs::create_dir_all(path)
        .map_err(|error| format!("create {description} {}: {error}", path.display()))?;
    #[cfg(unix)]
    {
        use std::os::unix::fs::{MetadataExt, OpenOptionsExt, PermissionsExt};
        let dir_meta = std::fs::symlink_metadata(path)
            .map_err(|error| format!("inspect {description} {}: {error}", path.display()))?;
        if dir_meta.file_type().is_symlink() || !dir_meta.file_type().is_dir() {
            return Err(format!(
                "{description} must be a non-symlink directory: {}",
                path.display()
            ));
        }
        // SAFETY: geteuid has no preconditions.
        let effective_uid = unsafe { libc::geteuid() };
        if dir_meta.uid() != effective_uid {
            return Err(format!(
                "{description} must be owned by daemon user: {}",
                path.display()
            ));
        }
        std::fs::set_permissions(path, std::fs::Permissions::from_mode(0o700))
            .map_err(|error| format!("secure {description} {}: {error}", path.display()))?;
        for entry in std::fs::read_dir(path)
            .map_err(|error| format!("read {description} {}: {error}", path.display()))?
        {
            let entry = entry.map_err(|error| format!("read {description} entry: {error}"))?;
            let metadata = entry
                .file_type()
                .map_err(|error| format!("inspect {}: {error}", entry.path().display()))?;
            if metadata.is_symlink() || !metadata.is_file() {
                return Err(format!(
                    "{description} entries must be regular non-symlink files: {}",
                    entry.path().display()
                ));
            }
            let file = OpenOptions::new()
                .read(true)
                .custom_flags(libc::O_NOFOLLOW)
                .open(entry.path())
                .map_err(|error| format!("open {}: {error}", entry.path().display()))?;
            file.set_permissions(std::fs::Permissions::from_mode(0o600))
                .map_err(|error| format!("secure {}: {error}", entry.path().display()))?;
        }
    }
    validate_non_symlink_directory(path, description)
}

fn validate_private_regular_file(path: &Path, description: &str) -> Result<(), String> {
    let metadata = std::fs::symlink_metadata(path)
        .map_err(|error| format!("inspect {description} {}: {error}", path.display()))?;
    if metadata.file_type().is_symlink() || !metadata.file_type().is_file() {
        return Err(format!(
            "{description} must be a regular non-symlink file: {}",
            path.display()
        ));
    }
    validate_private_regular_file_metadata(&metadata, path, description)
}

#[cfg(unix)]
fn validate_private_regular_file_metadata(
    metadata: &std::fs::Metadata,
    path: &Path,
    description: &str,
) -> Result<(), String> {
    use std::os::unix::fs::MetadataExt;
    // SAFETY: geteuid has no preconditions and does not dereference pointers.
    let effective_uid = unsafe { libc::geteuid() };
    if metadata.uid() != effective_uid || metadata.mode() & 0o777 != 0o600 {
        return Err(format!(
            "{description} must be owned by the daemon user with mode 0600: {}",
            path.display()
        ));
    }
    Ok(())
}

#[cfg(not(unix))]
fn validate_private_regular_file_metadata(
    _: &std::fs::Metadata,
    _: &Path,
    _: &str,
) -> Result<(), String> {
    Ok(())
}

#[cfg(unix)]
fn validate_private_directory_metadata(
    metadata: &std::fs::Metadata,
    path: &Path,
    description: &str,
) -> Result<(), String> {
    use std::os::unix::fs::MetadataExt;
    // SAFETY: geteuid has no preconditions and does not dereference pointers.
    let effective_uid = unsafe { libc::geteuid() };
    if metadata.uid() != effective_uid || metadata.mode() & 0o777 != 0o700 {
        return Err(format!(
            "{description} must be owned by the daemon user with mode 0700: {}",
            path.display()
        ));
    }
    Ok(())
}

#[cfg(not(unix))]
fn validate_private_directory_metadata(
    _: &std::fs::Metadata,
    _: &Path,
    _: &str,
) -> Result<(), String> {
    Ok(())
}

fn read_private_regular_bounded(
    path: &Path,
    max_bytes: usize,
    description: &str,
) -> Result<Vec<u8>, String> {
    let mut options = OpenOptions::new();
    options.read(true);
    #[cfg(unix)]
    {
        use std::os::unix::fs::OpenOptionsExt;
        options.custom_flags(libc::O_NOFOLLOW);
    }
    let mut file = options
        .open(path)
        .map_err(|error| format!("open {description} {}: {error}", path.display()))?;
    let metadata = file
        .metadata()
        .map_err(|error| format!("inspect {description} {}: {error}", path.display()))?;
    if !metadata.file_type().is_file() {
        return Err(format!(
            "{description} must be a regular non-symlink file: {}",
            path.display()
        ));
    }
    validate_private_regular_file_metadata(&metadata, path, description)?;
    if metadata.len() > max_bytes as u64 {
        return Err(format!(
            "{description} exceeds {max_bytes} bytes: {}",
            path.display()
        ));
    }
    let read_limit = u64::try_from(max_bytes)
        .ok()
        .and_then(|limit| limit.checked_add(1))
        .ok_or_else(|| "artifact size limit overflow".to_string())?;
    let mut bytes = Vec::with_capacity(metadata.len() as usize);
    (&mut file)
        .take(read_limit)
        .read_to_end(&mut bytes)
        .map_err(|error| format!("read {description} {}: {error}", path.display()))?;
    if bytes.len() > max_bytes || bytes.len() as u64 != metadata.len() {
        return Err(format!(
            "{description} changed while reading: {}",
            path.display()
        ));
    }
    Ok(bytes)
}

fn read_regular_bounded(path: &Path, max_bytes: usize) -> std::io::Result<Vec<u8>> {
    let mut options = OpenOptions::new();
    options.read(true);
    #[cfg(unix)]
    {
        use std::os::unix::fs::OpenOptionsExt;
        options.custom_flags(libc::O_NOFOLLOW);
    }
    let mut file = options.open(path)?;
    let metadata = file.metadata()?;
    if !metadata.file_type().is_file() {
        return Err(std::io::Error::new(
            std::io::ErrorKind::InvalidData,
            "artifact must be a regular non-symlink file",
        ));
    }
    if metadata.len() > max_bytes as u64 {
        return Err(std::io::Error::new(
            std::io::ErrorKind::InvalidData,
            format!("artifact exceeds {max_bytes} bytes"),
        ));
    }
    let read_limit = u64::try_from(max_bytes)
        .ok()
        .and_then(|limit| limit.checked_add(1))
        .ok_or_else(|| std::io::Error::other("artifact size limit overflow"))?;
    let mut bytes = Vec::with_capacity(metadata.len() as usize);
    (&mut file).take(read_limit).read_to_end(&mut bytes)?;
    if bytes.len() > max_bytes || bytes.len() as u64 != metadata.len() {
        return Err(std::io::Error::new(
            std::io::ErrorKind::InvalidData,
            "artifact changed while reading",
        ));
    }
    Ok(bytes)
}

fn sync_parent_directory(path: &Path) -> Result<(), String> {
    let parent = path
        .parent()
        .filter(|value| !value.as_os_str().is_empty())
        .unwrap_or_else(|| Path::new("."));
    std::fs::File::open(parent)
        .and_then(|directory| directory.sync_all())
        .map_err(|error| format!("sync {}: {error}", parent.display()))
}

fn sync_directory(path: &Path) -> Result<(), String> {
    std::fs::File::open(path)
        .and_then(|directory| directory.sync_all())
        .map_err(|error| format!("sync {}: {error}", path.display()))
}

fn finalize_exact_no_replace(source: &Path, destination: &Path) -> Result<(), String> {
    match std::fs::hard_link(source, destination) {
        Ok(()) => sync_parent_directory(destination)?,
        Err(error) if error.kind() == std::io::ErrorKind::AlreadyExists => {
            if !same_file(source, destination)? {
                return Err(format!(
                    "finalized destination already exists with different content: {}",
                    destination.display()
                ));
            }
        }
        Err(error) if is_cross_device_error(&error) => {
            let source_bytes =
                read_regular_bounded(source, neo_execution_core::MAX_PROOF_WITNESS_ARTIFACT_BYTES)
                    .map_err(|read_error| {
                        format!("read {} for archive copy: {read_error}", source.display())
                    })?;
            publish_exact_atomic(destination, &source_bytes)?;
        }
        Err(error) => {
            return Err(format!(
                "link {} to {}: {error}",
                source.display(),
                destination.display()
            ));
        }
    }
    std::fs::remove_file(source)
        .map_err(|error| format!("remove finalized input {}: {error}", source.display()))?;
    sync_parent_directory(source)
}

fn is_cross_device_error(error: &std::io::Error) -> bool {
    if error.kind() == std::io::ErrorKind::CrossesDevices {
        return true;
    }
    #[cfg(unix)]
    if error.raw_os_error() == Some(libc::EXDEV) {
        return true;
    }
    false
}

#[cfg(unix)]
fn same_file(left: &Path, right: &Path) -> Result<bool, String> {
    use std::os::unix::fs::MetadataExt;
    let left = std::fs::symlink_metadata(left)
        .map_err(|error| format!("inspect {}: {error}", left.display()))?;
    let right = std::fs::symlink_metadata(right)
        .map_err(|error| format!("inspect {}: {error}", right.display()))?;
    Ok(left.file_type().is_file()
        && right.file_type().is_file()
        && left.dev() == right.dev()
        && left.ino() == right.ino())
}

#[cfg(not(unix))]
fn same_file(left: &Path, right: &Path) -> Result<bool, String> {
    let left_meta = std::fs::symlink_metadata(left)
        .map_err(|error| format!("inspect {}: {error}", left.display()))?;
    let right_meta = std::fs::symlink_metadata(right)
        .map_err(|error| format!("inspect {}: {error}", right.display()))?;
    if !left_meta.file_type().is_file() || !right_meta.file_type().is_file() {
        return Ok(false);
    }
    let left_canon = std::fs::canonicalize(left)
        .map_err(|error| format!("canonicalize {}: {error}", left.display()))?;
    let right_canon = std::fs::canonicalize(right)
        .map_err(|error| format!("canonicalize {}: {error}", right.display()))?;
    Ok(left_canon == right_canon)
}

// ────────────── shared ──────────────

#[derive(Debug)]
struct WrittenProof {
    public_input_hash: [u8; 32],
    proof_len: usize,
    vk_len: usize,
    public_values_len: usize,
    proof_path: PathBuf,
    vk_path: PathBuf,
    public_values_path: PathBuf,
}

fn proof_artifact_paths(proof_path: &Path) -> Result<(PathBuf, PathBuf), String> {
    let stem = proof_path
        .to_str()
        .ok_or("proof path is not valid UTF-8")?
        .trim_end_matches(".bin");
    Ok((
        PathBuf::from(format!("{stem}.vk")),
        PathBuf::from(format!("{stem}.public-values.bin")),
    ))
}

#[cfg(test)]
fn recover_or_clean_existing_proof(
    request_bytes: &[u8],
    proof_path: &Path,
) -> Result<Option<WrittenProof>, String> {
    recover_or_clean_existing_proof_inner(proof_path, || expected_public_input_hash(request_bytes))
}

fn recover_or_clean_existing_proof_with_hash(
    public_input_hash: [u8; 32],
    proof_path: &Path,
) -> Result<Option<WrittenProof>, String> {
    recover_or_clean_existing_proof_inner(proof_path, || Ok(public_input_hash))
}

fn recover_or_clean_existing_proof_inner<F>(
    proof_path: &Path,
    get_public_input_hash: F,
) -> Result<Option<WrittenProof>, String>
where
    F: FnOnce() -> Result<[u8; 32], String>,
{
    let (vk_path, public_values_path) = proof_artifact_paths(proof_path)?;
    let paths = [proof_path, vk_path.as_path(), public_values_path.as_path()];
    let existing = paths
        .iter()
        .map(|path| match std::fs::symlink_metadata(path) {
            Ok(_) => Ok(true),
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => Ok(false),
            Err(error) => Err(format!("inspect {}: {error}", path.display())),
        })
        .collect::<Result<Vec<_>, _>>()?;
    if existing.iter().all(|exists| !exists) {
        return Ok(None);
    }

    if existing.iter().all(|exists| *exists) {
        let validated = (|| {
            let proof_bytes = read_regular_bounded(proof_path, GROTH16_PROOF_BYTES)
                .map_err(|error| format!("read {}: {error}", proof_path.display()))?;
            let vk_bytes = read_regular_bounded(&vk_path, VERIFICATION_KEY_BYTES)
                .map_err(|error| format!("read {}: {error}", vk_path.display()))?;
            let public_values = read_regular_bounded(&public_values_path, PUBLIC_VALUES_BYTES)
                .map_err(|error| format!("read {}: {error}", public_values_path.display()))?;
            if proof_bytes.len() != GROTH16_PROOF_BYTES
                || vk_bytes.len() != VERIFICATION_KEY_BYTES
                || public_values.len() != PUBLIC_VALUES_BYTES
            {
                return Err("existing proof artifact set has non-canonical lengths".to_string());
            }
            let public_input_hash = get_public_input_hash()?;
            let mut expected_public_values = [0u8; PUBLIC_VALUES_BYTES];
            expected_public_values[1..].copy_from_slice(&public_input_hash);
            if public_values != expected_public_values {
                return Err(
                    "existing public values do not match the canonical witness artifact".into(),
                );
            }
            let vk_bytes: [u8; VERIFICATION_KEY_BYTES] =
                vk_bytes.try_into().expect("length checked above");
            neo_zkvm_host::verify(&proof_bytes, &vk_bytes, &public_input_hash)?;
            Ok(WrittenProof {
                public_input_hash,
                proof_len: proof_bytes.len(),
                vk_len: vk_bytes.len(),
                public_values_len: public_values.len(),
                proof_path: proof_path.to_path_buf(),
                vk_path: vk_path.clone(),
                public_values_path: public_values_path.clone(),
            })
        })();
        if let Ok(written) = validated {
            return Ok(Some(written));
        }
    }

    remove_orphan_proof_artifacts(&paths)?;
    Ok(None)
}

#[cfg(test)]
fn expected_public_input_hash(request_bytes: &[u8]) -> Result<[u8; 32], String> {
    let artifact = neo_execution_core::parse_proof_witness_artifact(request_bytes)
        .map_err(|error| format!("parse proof witness artifact: {error}"))?;
    Ok(neo_execution_core::hash_public_inputs_v2(
        artifact.public_inputs.chain_id,
        artifact.public_inputs.batch_number,
        artifact.public_inputs.first_block,
        artifact.public_inputs.last_block,
        &artifact.public_inputs.pre_state_root,
        &artifact.public_inputs.post_state_root,
        &artifact.public_inputs.tx_root,
        &artifact.public_inputs.receipt_root,
        &artifact.public_inputs.withdrawal_root,
        &artifact.public_inputs.l2_to_l1_message_root,
        &artifact.public_inputs.l2_to_l2_message_root,
        &artifact.public_inputs.l1_message_hash,
        &artifact.public_inputs.da_commitment,
        &artifact.public_inputs.block_context_hash,
        artifact.public_inputs.forced_inclusion_count,
        &artifact.public_inputs.forced_queue_binding,
    ))
}

fn remove_orphan_proof_artifacts(paths: &[&Path]) -> Result<(), String> {
    for path in paths {
        match std::fs::symlink_metadata(path) {
            Ok(metadata)
                if metadata.file_type().is_symlink() || !metadata.file_type().is_file() =>
            {
                return Err(format!(
                    "orphan proof artifact must be a regular non-symlink file: {}",
                    path.display()
                ));
            }
            Ok(_) => {}
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => {}
            Err(error) => return Err(format!("inspect {}: {error}", path.display())),
        }
    }
    let mut removed = false;
    for path in paths {
        match std::fs::remove_file(path) {
            Ok(()) => removed = true,
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => {}
            Err(error) => return Err(format!("remove {}: {error}", path.display())),
        }
    }
    if removed {
        sync_parent_directory(paths[0])?;
    }
    Ok(())
}

/// Generate a proof for `bytes` and write the exact on-chain proof, raw
/// program VK, and committed public values as three explicit artifacts.
fn prove_one(bytes: &[u8], proof_path: &Path) -> Result<WrittenProof, String> {
    let result = neo_zkvm_host::prove(bytes)?;
    publish_exact_atomic(proof_path, &result.proof_bytes)?;
    let (vk_path, public_values_path) = proof_artifact_paths(proof_path)?;
    publish_exact_atomic(&vk_path, &result.vk_bytes)?;
    publish_exact_atomic(&public_values_path, &result.public_values)?;
    Ok(WrittenProof {
        public_input_hash: result.public_input_hash,
        proof_len: result.proof_bytes.len(),
        vk_len: result.vk_bytes.len(),
        public_values_len: result.public_values.len(),
        proof_path: proof_path.to_path_buf(),
        vk_path,
        public_values_path,
    })
}

/// Prove `bytes` under a hard wall-clock deadline by delegating to a child
/// `prove-batch --prove` process the daemon kills once `timeout` elapses.
///
/// `sp1 prove` has no interrupt point, so an in-process proof cannot be
/// abandoned. Running it in a child keeps the queue live: the daemon reclaims
/// the slot, and the operator sees a recorded failure instead of a wedged
/// daemon. The child's artifacts are never trusted directly — they are
/// re-validated through the same
/// [`recover_or_clean_existing_proof_with_hash`] path that adopts an
/// interrupted run's leftovers, so a truncated or foreign artifact set is
/// rejected exactly as before.
fn prove_one_bounded(
    bytes: &[u8],
    proof_path: &Path,
    expected_public_input_hash: [u8; 32],
    timeout: Duration,
) -> Result<WrittenProof, String> {
    let executable =
        std::env::current_exe().map_err(|error| format!("resolve current executable: {error}"))?;
    prove_one_bounded_with_command(
        &executable,
        &[
            "--prove",
            &hex_encode(bytes),
            "--out",
            &proof_path.to_string_lossy(),
        ],
        proof_path,
        expected_public_input_hash,
        timeout,
    )
}

fn prove_one_bounded_with_command(
    executable: &Path,
    args: &[&str],
    proof_path: &Path,
    expected_public_input_hash: [u8; 32],
    timeout: Duration,
) -> Result<WrittenProof, String> {
    let mut child = std::process::Command::new(executable)
        .args(args)
        .stdin(std::process::Stdio::null())
        .stdout(std::process::Stdio::null())
        .stderr(std::process::Stdio::inherit())
        .spawn()
        .map_err(|error| format!("spawn bounded prover: {error}"))?;

    let deadline = std::time::Instant::now() + timeout;
    loop {
        match child
            .try_wait()
            .map_err(|error| format!("await bounded prover: {error}"))?
        {
            Some(status) => {
                if !status.success() {
                    // Clean up anything the failed child may have published so
                    // the next attempt cannot adopt a partial artifact set.
                    let (vk_path, public_values_path) = proof_artifact_paths(proof_path)?;
                    remove_orphan_proof_artifacts(&[proof_path, &vk_path, &public_values_path])?;
                    return Err(format!(
                        "bounded prover exited with {}",
                        status
                            .code()
                            .map_or_else(|| "a signal".to_string(), |code| format!("code {code}"))
                    ));
                }
                break;
            }
            None if std::time::Instant::now() >= deadline => {
                let _ = child.kill();
                let _ = child.wait();
                // A killed child may leave partial artifacts behind. Remove
                // them so the next attempt starts from a clean slate and the
                // adopt-existing path cannot mistake a partial set for a
                // completed one.
                let (vk_path, public_values_path) = proof_artifact_paths(proof_path)?;
                remove_orphan_proof_artifacts(&[proof_path, &vk_path, &public_values_path])?;
                return Err(format!(
                    "proof exceeded the {}s deadline and was aborted",
                    timeout.as_secs()
                ));
            }
            None => std::thread::sleep(Duration::from_millis(100)),
        }
    }

    // The child may have exited 0 without publishing anything (or published a
    // set that does not bind to this witness). Re-validate rather than trust.
    match recover_or_clean_existing_proof_with_hash(expected_public_input_hash, proof_path)? {
        Some(written) => Ok(written),
        None => Err("bounded prover exited successfully without publishing a proof".into()),
    }
}

fn print_usage() {
    info!("usage:");
    info!("  prove-batch <hex>                                     # one-shot execute (no proof)");
    info!(
        "  prove-batch --prove <hex> [--out proof.bin]           # one-shot prove + verify-key emit"
    );
    info!("  prove-batch daemon --watch <dir> [--archive <dir>]    # production prover daemon");
    info!("              [--gateway-sidecars <dir>] [--poll-secs N]");
    info!("              [--max-queue-bytes N] [--max-queue-tasks N]");
    info!("              [--prove-timeout-secs N]");
    info!("");
    info!("daemon mode:");
    info!("  watches <dir> for *.batch.bin (raw ProofWitnessArtifactV1 bytes), proves each,");
    info!("  emits <name>.proof.bin + <name>.proof.vk + <name>.proof.public-values.bin.");
    info!("  --prove-timeout-secs bounds each proof in wall-clock time by proving in a child");
    info!("  process the daemon kills at the deadline (default 0 = in-process, no deadline).");
    info!("  With --gateway-sidecars, also emits one atomically published, tuple-bound SP1");
    info!("  compressed child sidecar containing the missing public-input hash fields.");
    info!("  All queue/archive directories use 0700 and artifacts use 0600. The daemon");
    info!("  hard-stops at configured byte/task limits instead of filling the filesystem.");
    info!("  After a successful proof, the input is renamed or archived. The three outputs");
    info!("  are the exact artifacts consumed by ContractZkVerifier/Sp1Groth16Verifier.");
    info!("  The input is renamed to *.batch.bin.done (or moved into --archive if set)");
    info!("  and is pruned with its proof set only after a matching *.proof.ack is durable.");
    info!("  so it isn't re-processed. Failures leave the input in place and log loudly so a");
    info!("  monitoring system can alert on repeated failures (poison-pill batches).");
}

fn hex_decode(s: &str) -> Result<Vec<u8>, String> {
    let s = s.strip_prefix("0x").unwrap_or(s);
    hex::decode(s).map_err(|e| format!("invalid hex: {e}"))
}

fn hex_encode(b: &[u8]) -> String {
    hex::encode(b)
}

#[cfg(test)]
mod tests {
    use super::*;

    const FIXTURE_HEX: &str =
        include_str!("../../../neo-zkvm-guest/tests/fixtures/stateful_batch_v1.hex");

    fn fixture_bytes() -> Vec<u8> {
        hex::decode(FIXTURE_HEX.split_whitespace().collect::<String>()).unwrap()
    }

    fn test_directory(name: &str) -> PathBuf {
        let directory = std::env::temp_dir().join(format!(
            "neo-zkvm-host-{name}-{}-{}",
            std::process::id(),
            TEMP_COUNTER.fetch_add(1, Ordering::Relaxed)
        ));
        std::fs::create_dir(&directory).unwrap();
        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt;
            std::fs::set_permissions(&directory, std::fs::Permissions::from_mode(0o700)).unwrap();
        }
        directory
    }

    fn write_private(path: &Path, bytes: &[u8]) {
        std::fs::write(path, bytes).unwrap();
        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt;
            std::fs::set_permissions(path, std::fs::Permissions::from_mode(0o600)).unwrap();
        }
    }

    #[test]
    fn atomic_publication_is_exact_and_no_clobber() {
        let directory = test_directory("publish");
        let artifact = directory.join("artifact");
        publish_exact_atomic(&artifact, b"exact").unwrap();
        publish_exact_atomic(&artifact, b"exact").unwrap();
        assert_eq!(std::fs::read(&artifact).unwrap(), b"exact");
        assert!(publish_exact_atomic(&artifact, b"different").is_err());
        std::fs::remove_dir_all(directory).unwrap();
    }

    #[test]
    fn canonical_request_id_is_the_authenticated_content_hash() {
        let bytes = fixture_bytes();
        assert_eq!(
            canonical_request_id(&bytes).unwrap(),
            hex_encode(&bytes[bytes.len() - 32..])
        );
    }

    #[test]
    fn daemon_limits_parse_and_reject_zero() {
        let config = parse_daemon_args(&[
            "--watch".into(),
            "/tmp/queue".into(),
            "--max-queue-bytes".into(),
            "4096".into(),
            "--max-queue-tasks".into(),
            "7".into(),
        ])
        .unwrap();
        assert_eq!(config.max_queue_bytes, 4096);
        assert_eq!(config.max_queue_tasks, 7);
        assert!(
            parse_daemon_args(&[
                "--watch".into(),
                "/tmp/queue".into(),
                "--max-queue-bytes".into(),
                "0".into(),
            ])
            .is_err()
        );
    }

    #[test]
    fn prove_timeout_parses_and_defaults_to_unbounded() {
        let default = parse_daemon_args(&["--watch".into(), "/tmp/queue".into()]).unwrap();
        assert_eq!(default.prove_timeout_secs, DEFAULT_PROVE_TIMEOUT_SECS);
        assert_eq!(
            default.prove_timeout_secs, 0,
            "the default must keep in-process proving so existing deployments are unchanged"
        );

        let bounded = parse_daemon_args(&[
            "--watch".into(),
            "/tmp/queue".into(),
            "--prove-timeout-secs".into(),
            "900".into(),
        ])
        .unwrap();
        assert_eq!(bounded.prove_timeout_secs, 900);

        assert!(
            parse_daemon_args(&[
                "--watch".into(),
                "/tmp/queue".into(),
                "--prove-timeout-secs".into(),
                "not-a-number".into(),
            ])
            .is_err()
        );
        assert!(
            parse_daemon_args(&[
                "--watch".into(),
                "/tmp/queue".into(),
                "--prove-timeout-secs".into(),
            ])
            .is_err(),
            "a missing value must fail closed rather than silently disable the deadline"
        );
    }

    #[test]
    fn startup_summary_states_whether_the_proof_watchdog_is_armed() {
        // An operator diagnosing a stalled queue must be able to tell an armed
        // watchdog from an unbounded in-process prover from the startup log
        // alone. Asserting only that the field is present would not catch a
        // summary that reports every configuration identically, so pin the two
        // states against each other as well.
        let unbounded = parse_daemon_args(&["--watch".into(), "/tmp/queue".into()]).unwrap();
        let bounded = parse_daemon_args(&[
            "--watch".into(),
            "/tmp/queue".into(),
            "--prove-timeout-secs".into(),
            "900".into(),
        ])
        .unwrap();

        let unbounded_summary = daemon_startup_summary(&unbounded);
        let bounded_summary = daemon_startup_summary(&bounded);

        assert!(
            unbounded_summary.contains("proof watchdog: in-process, no deadline"),
            "the unbounded daemon must say it has no deadline: {unbounded_summary}"
        );
        assert!(
            bounded_summary.contains("proof watchdog: 900s deadline"),
            "the bounded daemon must state its deadline: {bounded_summary}"
        );
        assert_ne!(
            unbounded_summary, bounded_summary,
            "arming the watchdog must be visible in the startup log"
        );

        // The rest of the effective configuration must stay on the same line so
        // the existing operator runbooks keep reading one line.
        for summary in [&unbounded_summary, &bounded_summary] {
            assert!(summary.contains("watching /tmp/queue"), "{summary}");
            assert!(summary.contains("max bytes:"), "{summary}");
            assert!(summary.contains("max tasks:"), "{summary}");
            assert!(summary.contains("archive: <rename in place>"), "{summary}");
            assert!(
                summary.contains("Gateway sidecars: <disabled>"),
                "{summary}"
            );
        }
    }

    #[test]
    fn bounded_prover_kills_a_child_that_outlives_the_deadline() {
        // Proving a real batch needs SP1 + a pinned guest ELF, so exercise the
        // watchdog with a child that genuinely outlives the deadline. The
        // contract under test is the kill path: it must reclaim the slot,
        // leave no adoptable artifact behind, and report the deadline rather
        // than blocking the queue.
        let directory = test_directory("bounded-prover-kill");
        let proof_path = directory.join("child.proof.bin");
        // Publish a partial artifact set so the timeout path must also clean
        // up; an unwiped leftover would be adoptable by the next attempt.
        std::fs::write(&proof_path, b"partial").unwrap();
        let (vk_path, public_values_path) = proof_artifact_paths(&proof_path).unwrap();
        std::fs::write(&vk_path, b"partial").unwrap();
        std::fs::write(&public_values_path, b"partial").unwrap();

        let started = std::time::Instant::now();
        let result = prove_one_bounded_with_command(
            Path::new("sleep"),
            &["30"],
            &proof_path,
            [7u8; 32],
            Duration::from_secs(1),
        );
        let elapsed = started.elapsed();

        let error = result.expect_err("a child that outlives the deadline must fail");
        assert!(
            error.contains("deadline"),
            "the failure must name the deadline, got: {error}"
        );
        assert!(
            elapsed < Duration::from_secs(20),
            "the watchdog must reclaim the slot promptly, took {elapsed:?}"
        );
        assert!(
            !proof_path.exists() && !vk_path.exists() && !public_values_path.exists(),
            "a killed child must not leave an adoptable partial artifact set behind"
        );
        std::fs::remove_dir_all(directory).unwrap();
    }

    #[test]
    fn bounded_prover_rejects_a_child_that_publishes_nothing() {
        let directory = test_directory("bounded-prover-empty");
        let proof_path = directory.join("child.proof.bin");
        // `true` exits 0 without publishing anything, so the adopt-existing
        // re-validation must reject the empty result rather than report success.
        let result = prove_one_bounded_with_command(
            Path::new("true"),
            &[],
            &proof_path,
            [9u8; 32],
            Duration::from_secs(30),
        );
        let error = result.expect_err("a child that exits 0 without a proof must fail");
        assert!(
            error.contains("without publishing a proof"),
            "the failure must name the missing proof, got: {error}"
        );
        assert!(
            !proof_path.exists(),
            "a failed child must not leave an adoptable proof artifact behind"
        );
        std::fs::remove_dir_all(directory).unwrap();
    }

    #[test]
    fn bounded_prover_cleans_up_after_a_child_that_fails() {
        let directory = test_directory("bounded-prover-fail");
        let proof_path = directory.join("child.proof.bin");
        std::fs::write(&proof_path, b"partial").unwrap();
        let (vk_path, public_values_path) = proof_artifact_paths(&proof_path).unwrap();
        std::fs::write(&vk_path, b"partial").unwrap();
        std::fs::write(&public_values_path, b"partial").unwrap();

        let result = prove_one_bounded_with_command(
            Path::new("false"),
            &[],
            &proof_path,
            [3u8; 32],
            Duration::from_secs(30),
        );
        assert!(result.is_err());
        assert!(
            !proof_path.exists() && !vk_path.exists() && !public_values_path.exists(),
            "a failed child must not leave a partial artifact set the next attempt could adopt"
        );
        std::fs::remove_dir_all(directory).unwrap();
    }

    #[test]
    fn settlement_ack_prunes_watch_and_archive_idempotently() {
        let watch = test_directory("ack-watch");
        let archive = test_directory("ack-archive");
        let request_id = "11".repeat(32);
        for suffix in [
            ".proof.bin",
            ".proof.vk",
            ".proof.public-values.bin",
            RESULT_MANIFEST_SUFFIX,
        ] {
            write_private(&watch.join(format!("{request_id}{suffix}")), b"artifact");
        }
        write_private(&archive.join(format!("{request_id}.batch.bin")), b"witness");
        publish_exact_atomic(
            &watch.join(format!("{request_id}{SETTLEMENT_ACK_SUFFIX}")),
            &hex::decode(&request_id).unwrap(),
        )
        .unwrap();
        let config = DaemonConfig {
            watch: watch.clone(),
            archive: Some(archive.clone()),
            gateway_sidecars: None,
            poll_secs: 1,
            max_queue_bytes: DEFAULT_MAX_QUEUE_BYTES,
            max_queue_tasks: DEFAULT_MAX_QUEUE_TASKS,
            prove_timeout_secs: DEFAULT_PROVE_TIMEOUT_SECS,
        };

        assert_eq!(prune_acknowledged(&config).unwrap(), 1);
        assert_eq!(prune_acknowledged(&config).unwrap(), 0);
        assert!(std::fs::read_dir(&watch).unwrap().next().is_none());
        assert!(std::fs::read_dir(&archive).unwrap().next().is_none());
        std::fs::remove_dir_all(watch).unwrap();
        std::fs::remove_dir_all(archive).unwrap();
    }

    #[test]
    fn queue_usage_counts_archive_and_content_addressed_tasks() {
        let watch = test_directory("usage-watch");
        let archive = test_directory("usage-archive");
        let first = "22".repeat(32);
        let second = "33".repeat(32);
        write_private(&watch.join(format!("{first}.proof.bin")), b"proof");
        write_private(&archive.join(format!("{second}.batch.bin")), b"witness");
        let config = DaemonConfig {
            watch: watch.clone(),
            archive: Some(archive.clone()),
            gateway_sidecars: None,
            poll_secs: 1,
            max_queue_bytes: DEFAULT_MAX_QUEUE_BYTES,
            max_queue_tasks: DEFAULT_MAX_QUEUE_TASKS,
            prove_timeout_secs: DEFAULT_PROVE_TIMEOUT_SECS,
        };

        assert_eq!(queue_usage(&config).unwrap(), (12, 2));
        std::fs::remove_dir_all(watch).unwrap();
        std::fs::remove_dir_all(archive).unwrap();
    }

    #[test]
    fn partial_proof_artifacts_are_removed_before_retry() {
        let directory = test_directory("orphan-proof");
        let proof_path = directory.join("0001.proof.bin");
        std::fs::write(&proof_path, b"partial").unwrap();

        assert!(
            recover_or_clean_existing_proof(b"not-needed-for-partial-cleanup", &proof_path)
                .unwrap()
                .is_none()
        );
        assert!(!proof_path.exists());
        std::fs::remove_dir_all(directory).unwrap();
    }

    #[cfg(unix)]
    #[test]
    fn proof_recovery_rejects_symlink_artifacts() {
        use std::os::unix::fs::symlink;
        let directory = test_directory("orphan-proof-symlink");
        let proof_path = directory.join("0001.proof.bin");
        let target = directory.join("target");
        std::fs::write(&target, b"partial").unwrap();
        symlink(&target, &proof_path).unwrap();

        assert!(
            recover_or_clean_existing_proof(b"request", &proof_path)
                .unwrap_err()
                .contains("non-symlink")
        );
        assert!(target.exists());
        std::fs::remove_dir_all(directory).unwrap();
    }

    #[cfg(unix)]
    #[test]
    fn bounded_reader_and_lock_reject_symlinks() {
        use std::os::unix::fs::symlink;
        let directory = test_directory("symlink");
        let target = directory.join("target");
        let input = directory.join("input.batch.bin");
        let lock = directory.join(".prove-batch.lock");
        std::fs::write(&target, b"payload").unwrap();
        symlink(&target, &input).unwrap();
        symlink(&target, &lock).unwrap();
        assert!(read_regular_bounded(&input, 32).is_err());
        assert!(acquire_watch_lock(&directory).is_err());
        std::fs::remove_dir_all(directory).unwrap();
    }

    #[cfg(unix)]
    #[test]
    fn finalization_recovers_idempotently_after_link_only_crash() {
        let directory = test_directory("finalize");
        let source = directory.join("batch.bin");
        let destination = directory.join("batch.bin.done");
        std::fs::write(&source, b"payload").unwrap();
        std::fs::hard_link(&source, &destination).unwrap();
        finalize_exact_no_replace(&source, &destination).unwrap();
        assert!(!source.exists());
        assert_eq!(std::fs::read(&destination).unwrap(), b"payload");
        std::fs::remove_dir_all(directory).unwrap();
    }

    #[test]
    fn queue_usage_ignores_tmp_files() {
        let watch = test_directory("usage-tmp");
        let first = "44".repeat(32);
        write_private(&watch.join(format!("{first}.batch.bin")), b"witness");
        write_private(
            &watch.join(format!(".{first}.batch.bin.tmp-1-0")),
            b"partial-tmp",
        );
        let config = DaemonConfig {
            watch: watch.clone(),
            archive: None,
            gateway_sidecars: None,
            poll_secs: 1,
            max_queue_bytes: DEFAULT_MAX_QUEUE_BYTES,
            max_queue_tasks: DEFAULT_MAX_QUEUE_TASKS,
            prove_timeout_secs: DEFAULT_PROVE_TIMEOUT_SECS,
        };
        assert_eq!(queue_usage(&config).unwrap(), (7, 1));
        std::fs::remove_dir_all(watch).unwrap();
    }

    #[test]
    fn scan_once_quarantines_poison_pill_batch_after_cap() {
        let watch = test_directory("poison");
        let bad = watch.join(format!("{}.batch.bin", "55".repeat(32)));
        write_private(&bad, b"corrupt-witness");
        let config = DaemonConfig {
            watch: watch.clone(),
            archive: None,
            gateway_sidecars: None,
            poll_secs: 1,
            max_queue_bytes: DEFAULT_MAX_QUEUE_BYTES,
            max_queue_tasks: DEFAULT_MAX_QUEUE_TASKS,
            prove_timeout_secs: DEFAULT_PROVE_TIMEOUT_SECS,
        };
        let mut state = DaemonState::default();
        for _ in 0..MAX_CONSECUTIVE_BATCH_FAILURES {
            assert_eq!(scan_once_with_state(&config, &mut state).unwrap(), 0);
        }
        assert!(!bad.exists());
        assert!(
            watch
                .join(format!("{}.batch.bin.quarantined", "55".repeat(32)))
                .exists()
        );
        std::fs::remove_dir_all(watch).unwrap();
    }

    #[test]
    fn same_file_identifies_identical_regular_file() {
        let directory = test_directory("same-file");
        let file = directory.join("item.bin");
        write_private(&file, b"ok");
        assert!(same_file(&file, &file).unwrap());
        std::fs::remove_dir_all(directory).unwrap();
    }
}
