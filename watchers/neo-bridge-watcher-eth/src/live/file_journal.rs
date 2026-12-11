//! File-backed `Journal` impl for the watcher daemon's restart safety.
//!
//! Two files in a single directory:
//! - `cursor.bin` — a single u64 LE: the highest block number we've
//!   processed. Atomic-renamed on update so a crash mid-write can't
//!   corrupt it.
//! - `consumed.log` — versioned append-only log with 4-byte `N4J2` magic
//!   header followed by 16-byte records:
//!   `[4B externalChainId LE][4B neoChainId LE][8B nonce LE]`. On startup we
//!   replay the file into an in-memory `HashSet`. New marks append-and-fsync.
//!
//! Why not `rocksdb` / `sled`: this watcher writes O(1) records per
//! event (typically dozens per day on a quiet bridge, hundreds on a
//! busy one). The append-only log is simpler, dependency-free, and
//! easier to inspect by an operator (`xxd consumed.log`).

use crate::journal::{Journal, JournalError};
use std::collections::HashSet;
use std::fs::{File, OpenOptions};
use std::io::{Read, Seek, SeekFrom, Write};
use std::path::{Path, PathBuf};

const CURSOR_FILE: &str = "cursor.bin";
const CONSUMED_FILE: &str = "consumed.log";
const JOURNAL_V2_MAGIC: [u8; 4] = *b"N4J2";
const RECORD_V2_LEN: usize = 16;
const LOCK_FILE: &str = ".lock";

pub struct FileJournal {
    dir: PathBuf,
    cursor: u64,
    submitted: HashSet<(u32, u32, u64)>,
    /// Open append-only handle. Held for the journal's lifetime so
    /// every `mark_submitted` call appends without re-opening.
    consumed_log: File,
    /// Exclusive-mode advisory lock sentinel file held for the journal's
    /// lifetime. The OS releases the lock on Drop or process exit
    /// (so a crashed previous instance never blocks restart). Prevents
    /// two watcher processes from racing on consumed.log.
    #[cfg(any(unix, windows))]
    _lock: File,
}

impl FileJournal {
    /// Open or create a journal directory. Replays `consumed.log` into
    /// the in-memory `submitted` set + reads the cursor.
    ///
    /// Acquires an exclusive advisory lock on `.lock` first; if another
    /// process is already using this journal directory, returns
    /// `JournalError::Io` immediately rather than racing on the
    /// append-only log. The lock auto-releases on Drop (or process exit).
    pub fn open(dir: impl AsRef<Path>) -> Result<Self, JournalError> {
        let dir = dir.as_ref().to_path_buf();
        std::fs::create_dir_all(&dir).map_err(|e| JournalError::Io(format!("create_dir: {e}")))?;

        // Acquire the inter-process lock BEFORE touching any journal
        // file. If the lock acquisition fails — another instance has
        // it — we want to bail out without having mutated anything.
        #[cfg(any(unix, windows))]
        let lock_file = acquire_exclusive_lock(&dir.join(LOCK_FILE))?;

        // Replay consumed.log.
        let consumed_path = dir.join(CONSUMED_FILE);
        let consumed_existed = consumed_path.exists();
        let mut submitted = HashSet::new();
        let mut needs_v2_header = !consumed_existed;
        if consumed_existed {
            let mut f = File::open(&consumed_path)
                .map_err(|e| JournalError::Io(format!("open consumed: {e}")))?;
            let mut buf = Vec::new();
            f.read_to_end(&mut buf)
                .map_err(|e| JournalError::Io(format!("read consumed: {e}")))?;
            if buf.is_empty() {
                needs_v2_header = true;
            } else {
                if buf.len() < JOURNAL_V2_MAGIC.len() || buf[..4] != JOURNAL_V2_MAGIC {
                    return Err(JournalError::Io(
                        "consumed.log is missing N4J2 header (unsupported or corrupted format)"
                            .into(),
                    ));
                }
                let payload_len = buf.len() - JOURNAL_V2_MAGIC.len();
                let valid_payload_len = (payload_len / RECORD_V2_LEN) * RECORD_V2_LEN;
                let valid_len = JOURNAL_V2_MAGIC.len() + valid_payload_len;
                if valid_len != buf.len() {
                    drop(f);
                    let rw = OpenOptions::new()
                        .write(true)
                        .open(&consumed_path)
                        .map_err(|e| JournalError::Io(format!("open consumed for trim: {e}")))?;
                    rw.set_len(valid_len as u64)
                        .map_err(|e| JournalError::Io(format!("trim consumed partial tail: {e}")))?;
                    rw.sync_all()
                        .map_err(|e| JournalError::Io(format!("sync trimmed consumed: {e}")))?;
                }
                for chunk in buf[JOURNAL_V2_MAGIC.len()..valid_len].as_chunks::<16>().0 {
                    let ext_chain = u32::from_le_bytes([chunk[0], chunk[1], chunk[2], chunk[3]]);
                    let neo_chain = u32::from_le_bytes([chunk[4], chunk[5], chunk[6], chunk[7]]);
                    let nonce = u64::from_le_bytes([
                        chunk[8], chunk[9], chunk[10], chunk[11], chunk[12], chunk[13], chunk[14],
                        chunk[15],
                    ]);
                    submitted.insert((ext_chain, neo_chain, nonce));
                }
            }
        }

        // Read cursor.
        let cursor_path = dir.join(CURSOR_FILE);
        let cursor = if cursor_path.exists() {
            let mut f = File::open(&cursor_path)
                .map_err(|e| JournalError::Io(format!("open cursor: {e}")))?;
            let meta_len = f
                .metadata()
                .map_err(|e| JournalError::Io(format!("stat cursor: {e}")))?
                .len();
            if meta_len != 8 {
                return Err(JournalError::Io(format!(
                    "cursor.bin is {meta_len} bytes, expected 8 — journal corrupted"
                )));
            }
            let mut buf = [0u8; 8];
            f.read_exact(&mut buf)
                .map_err(|e| JournalError::Io(format!("read cursor: {e}")))?;
            u64::from_le_bytes(buf)
        } else {
            0
        };

        // Open consumed.log for append (read/write needed for set_len rollback on I/O error).
        let mut consumed_log = OpenOptions::new()
            .create(true)
            .read(true)
            .append(true)
            .open(&consumed_path)
            .map_err(|e| JournalError::Io(format!("open consumed for append: {e}")))?;
        if needs_v2_header {
            consumed_log
                .write_all(&JOURNAL_V2_MAGIC)
                .map_err(|e| JournalError::Io(format!("write consumed header: {e}")))?;
            consumed_log
                .sync_all()
                .map_err(|e| JournalError::Io(format!("sync consumed header: {e}")))?;
            sync_dir(&dir)?;
        } else if !consumed_existed {
            sync_dir(&dir)?;
        }

        Ok(Self {
            dir,
            cursor,
            submitted,
            consumed_log,
            #[cfg(any(unix, windows))]
            _lock: lock_file,
        })
    }
}

#[cfg(windows)]
fn acquire_exclusive_lock(lock_path: &Path) -> Result<File, JournalError> {
    use std::os::windows::io::AsRawHandle;

    #[repr(C)]
    #[derive(Default)]
    struct Overlapped {
        internal: usize,
        internal_high: usize,
        offset: u32,
        offset_high: u32,
        h_event: isize,
    }

    unsafe extern "system" {
        fn LockFileEx(
            h_file: isize,
            dw_flags: u32,
            dw_reserved: u32,
            n_bytes_low: u32,
            n_bytes_high: u32,
            lp_overlapped: *mut Overlapped,
        ) -> i32;
    }

    const LOCKFILE_FAIL_IMMEDIATELY: u32 = 0x0000_0001;
    const LOCKFILE_EXCLUSIVE_LOCK: u32 = 0x0000_0002;

    let lock_file = OpenOptions::new()
        .create(true)
        .write(true)
        .truncate(false)
        .open(lock_path)
        .map_err(|e| JournalError::Io(format!("open .lock: {e}")))?;
    let mut overlapped = Overlapped::default();
    let ok = unsafe {
        LockFileEx(
            lock_file.as_raw_handle() as isize,
            LOCKFILE_EXCLUSIVE_LOCK | LOCKFILE_FAIL_IMMEDIATELY,
            0,
            1,
            0,
            &mut overlapped,
        )
    };
    if ok == 0 {
        let err = std::io::Error::last_os_error();
        return Err(JournalError::Io(format!(
            "another watcher instance has this journal locked at {} (LockFileEx: {err})",
            lock_path.display()
        )));
    }
    Ok(lock_file)
}

/// Acquire an exclusive advisory `flock` on the lock-sentinel file.
///
/// Uses `LOCK_EX | LOCK_NB` so the call returns immediately rather than
/// blocking — operators want fast feedback if another instance is already
/// running, not a hang. The lock is released by the OS on FD close (Drop
/// or process exit), so a crashed previous instance can never block a
/// fresh start.
#[cfg(unix)]
fn acquire_exclusive_lock(lock_path: &Path) -> Result<File, JournalError> {
    use std::os::fd::AsRawFd;
    let lock_file = OpenOptions::new()
        .create(true)
        .write(true)
        .truncate(false)
        .open(lock_path)
        .map_err(|e| JournalError::Io(format!("open .lock: {e}")))?;
    let fd = lock_file.as_raw_fd();
    // SAFETY: fd is a valid file descriptor we just obtained from a
    // successful open + held alive by `lock_file`. flock is signal-safe
    // and has no aliasing concerns. The flags are POSIX-defined constants.
    let rc = unsafe { libc::flock(fd, libc::LOCK_EX | libc::LOCK_NB) };
    if rc != 0 {
        let err = std::io::Error::last_os_error();
        return Err(JournalError::Io(format!(
            "another watcher instance has this journal locked at {} \
             (flock LOCK_EX|LOCK_NB: {})",
            lock_path.display(),
            err
        )));
    }
    Ok(lock_file)
}

impl Journal for FileJournal {
    fn set_cursor(&mut self, block_number: u64) -> Result<(), JournalError> {
        if block_number <= self.cursor {
            return Ok(());
        }
        // Atomic rename for crash-safety: write to cursor.bin.tmp, then
        // rename over cursor.bin. POSIX rename is atomic within a
        // filesystem.
        let tmp_path = self.dir.join(format!("{CURSOR_FILE}.tmp"));
        let final_path = self.dir.join(CURSOR_FILE);
        {
            let mut f = File::create(&tmp_path)
                .map_err(|e| JournalError::Io(format!("create cursor.tmp: {e}")))?;
            f.write_all(&block_number.to_le_bytes())
                .map_err(|e| JournalError::Io(format!("write cursor: {e}")))?;
            f.sync_all()
                .map_err(|e| JournalError::Io(format!("sync cursor: {e}")))?;
        }
        std::fs::rename(&tmp_path, &final_path)
            .map_err(|e| JournalError::Io(format!("rename cursor: {e}")))?;
        sync_dir(&self.dir)?;
        self.cursor = block_number;
        Ok(())
    }

    fn cursor(&self) -> Result<u64, JournalError> {
        Ok(self.cursor)
    }

    fn mark_submitted(
        &mut self,
        external_chain_id: u32,
        neo_chain_id: u32,
        nonce: u64,
    ) -> Result<bool, JournalError> {
        if self
            .submitted
            .contains(&(external_chain_id, neo_chain_id, nonce))
        {
            return Ok(false);
        }
        // Append the 16-byte record + fsync BEFORE inserting into the
        // in-memory set so an I/O failure never poisons in-memory state.
        let mut record = [0u8; RECORD_V2_LEN];
        record[0..4].copy_from_slice(&external_chain_id.to_le_bytes());
        record[4..8].copy_from_slice(&neo_chain_id.to_le_bytes());
        record[8..16].copy_from_slice(&nonce.to_le_bytes());
        let pre_len = self
            .consumed_log
            .seek(SeekFrom::End(0))
            .map_err(|e| JournalError::Io(format!("seek end: {e}")))?;
        if let Err(e) = self.consumed_log.write_all(&record) {
            let _ = self.consumed_log.set_len(pre_len);
            return Err(JournalError::Io(format!("append consumed: {e}")));
        }
        if let Err(e) = self.consumed_log.sync_all() {
            let _ = self.consumed_log.set_len(pre_len);
            return Err(JournalError::Io(format!("sync consumed: {e}")));
        }
        self.submitted
            .insert((external_chain_id, neo_chain_id, nonce));
        Ok(true)
    }

    fn is_submitted(
        &self,
        external_chain_id: u32,
        neo_chain_id: u32,
        nonce: u64,
    ) -> Result<bool, JournalError> {
        Ok(self
            .submitted
            .contains(&(external_chain_id, neo_chain_id, nonce)))
    }
}

#[cfg(unix)]
fn sync_dir(dir: &Path) -> Result<(), JournalError> {
    let handle = File::open(dir).map_err(|e| JournalError::Io(format!("open dir: {e}")))?;
    handle
        .sync_all()
        .map_err(|e| JournalError::Io(format!("sync dir: {e}")))
}

#[cfg(not(unix))]
fn sync_dir(_dir: &Path) -> Result<(), JournalError> {
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn temp_dir(label: &str) -> PathBuf {
        let mut p = std::env::temp_dir();
        // Use both a label + a nanosecond timestamp so parallel cargo
        // test invocations don't collide.
        let ns = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap()
            .as_nanos();
        p.push(format!("neo-bridge-watcher-eth-{label}-{ns}"));
        let _ = std::fs::remove_dir_all(&p);
        p
    }

    #[test]
    fn empty_journal_returns_zero_cursor() {
        let dir = temp_dir("empty");
        let j = FileJournal::open(&dir).unwrap();
        assert_eq!(j.cursor().unwrap(), 0);
        assert!(!j.is_submitted(0xE0000001, 1099, 1).unwrap());
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn cursor_round_trip_across_reopen() {
        let dir = temp_dir("cursor-roundtrip");
        {
            let mut j = FileJournal::open(&dir).unwrap();
            j.set_cursor(1234).unwrap();
            assert_eq!(j.cursor().unwrap(), 1234);
        }
        {
            let j = FileJournal::open(&dir).unwrap();
            assert_eq!(j.cursor().unwrap(), 1234);
        }
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn cursor_does_not_regress() {
        let dir = temp_dir("cursor-monotone");
        let mut j = FileJournal::open(&dir).unwrap();
        j.set_cursor(100).unwrap();
        j.set_cursor(50).unwrap(); // lower — should be ignored
        assert_eq!(j.cursor().unwrap(), 100);
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn mark_submitted_persists_across_reopen() {
        let dir = temp_dir("submitted-persists");
        {
            let mut j = FileJournal::open(&dir).unwrap();
            assert!(j.mark_submitted(0xE0000001, 1099, 7).unwrap());
            assert!(j.mark_submitted(0xE0000001, 1099, 8).unwrap());
            assert!(j.mark_submitted(0xE0000010, 1099, 7).unwrap()); // diff ext chain
            assert!(j.mark_submitted(0xE0000001, 2002, 7).unwrap()); // diff neo chain
            assert!(!j.mark_submitted(0xE0000001, 1099, 7).unwrap()); // duplicate
        }
        {
            let j = FileJournal::open(&dir).unwrap();
            assert!(j.is_submitted(0xE0000001, 1099, 7).unwrap());
            assert!(j.is_submitted(0xE0000001, 1099, 8).unwrap());
            assert!(j.is_submitted(0xE0000010, 1099, 7).unwrap());
            assert!(j.is_submitted(0xE0000001, 2002, 7).unwrap());
            assert!(!j.is_submitted(0xE0000010, 1099, 8).unwrap());
        }
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn truncated_consumed_log_is_replayed_safely() {
        // Simulate a crash mid-append: write 11 bytes (instead of 12)
        // for the second record; reopen should drop the partial record.
        let dir = temp_dir("truncated-replay");
        std::fs::create_dir_all(&dir).unwrap();
        let consumed_path = dir.join(CONSUMED_FILE);
        let mut f = std::fs::File::create(&consumed_path).unwrap();
        f.write_all(&JOURNAL_V2_MAGIC).unwrap();
        // First record: ext 0xE0000001, neo 1099, nonce 7 (valid 16 bytes).
        f.write_all(&0xE0000001u32.to_le_bytes()).unwrap();
        f.write_all(&1099u32.to_le_bytes()).unwrap();
        f.write_all(&7u64.to_le_bytes()).unwrap();
        // Second record: 15 bytes (truncated by 1).
        f.write_all(&0xE0000001u32.to_le_bytes()).unwrap();
        f.write_all(&1099u32.to_le_bytes()).unwrap();
        f.write_all(&8u64.to_le_bytes()[..7]).unwrap();
        drop(f);

        let j = FileJournal::open(&dir).unwrap();
        assert!(
            j.is_submitted(0xE0000001, 1099, 7).unwrap(),
            "first complete record must replay"
        );
        assert!(
            !j.is_submitted(0xE0000001, 1099, 8).unwrap(),
            "truncated record dropped silently — replay-safe"
        );
        let _ = std::fs::remove_dir_all(&dir);
    }

    /// Pin replay correctness + performance at production-realistic
    /// scale. A busy bridge hits ~500 inbounds/day; over a year that's
    /// ~180k records. The reopen scan must complete in well under a
    /// second so a watcher restart is fast. 5000 records ≈ 60 KB,
    /// representative without making the test slow.
    #[test]
    fn large_consumed_log_replays_correctly() {
        let dir = temp_dir("large-replay");
        const N: u64 = 5_000;

        // Write phase: 5000 marks across 4 chains.
        {
            let mut j = FileJournal::open(&dir).unwrap();
            for i in 0..N {
                let chain = match i % 4 {
                    0 => 0xE000_0001, // Eth
                    1 => 0xE000_0010, // Tron
                    2 => 0xE000_0030, // BSC
                    _ => 0xE000_0040, // Polygon
                };
                assert!(
                    j.mark_submitted(chain, 1099, i).unwrap(),
                    "mark {i} on chain 0x{chain:08X} should be new"
                );
            }
            j.set_cursor(N).unwrap();
        }

        // Replay phase: reopen + verify every record + cursor.
        let start = std::time::Instant::now();
        let j = FileJournal::open(&dir).unwrap();
        let elapsed = start.elapsed();
        assert!(
            elapsed.as_millis() < 500,
            "replay of {N} records took {elapsed:?} — too slow"
        );
        assert_eq!(j.cursor().unwrap(), N);
        for i in 0..N {
            let chain = match i % 4 {
                0 => 0xE000_0001,
                1 => 0xE000_0010,
                2 => 0xE000_0030,
                _ => 0xE000_0040,
            };
            assert!(
                j.is_submitted(chain, 1099, i).unwrap(),
                "mark {i} on chain 0x{chain:08X} did not replay"
            );
        }
        // Sanity: a record that was NEVER written stays unmarked.
        assert!(!j.is_submitted(0xE000_0001, 1099, N + 100).unwrap());
        let _ = std::fs::remove_dir_all(&dir);
    }

    /// A corrupt cursor.bin (less than 8 bytes — could happen if the
    /// disk filled mid-write before the atomic rename, leaving a
    /// partial cursor.bin from a previous deployment) must surface a
    /// typed error at reopen — not silently fall back to 0, which
    /// would re-process every event since genesis on the next tick.
    #[test]
    fn corrupt_short_cursor_returns_error() {
        let dir = temp_dir("corrupt-cursor");
        std::fs::create_dir_all(&dir).unwrap();
        let cursor_path = dir.join(CURSOR_FILE);
        // 4 bytes — too short for a u64.
        std::fs::write(&cursor_path, [0xAA; 4]).unwrap();

        let result = FileJournal::open(&dir);
        match result {
            Err(JournalError::Io(msg)) => assert!(
                msg.contains("cursor"),
                "error should name the cursor field, got: {msg}"
            ),
            Ok(_) => panic!(
                "must NOT silently succeed with a corrupt cursor.bin — \
                 would re-process every event since genesis"
            ),
        }
        let _ = std::fs::remove_dir_all(&dir);
    }

    /// `set_cursor` uses an atomic rename; cursor.bin.tmp must NOT
    /// remain in the directory after a successful set. A leak would
    /// indicate the rename pattern was bypassed (and the next set
    /// would race with the leftover handle).
    #[test]
    fn set_cursor_does_not_leak_tmp_file() {
        let dir = temp_dir("no-tmp-leak");
        let mut j = FileJournal::open(&dir).unwrap();
        for n in 1..=10 {
            j.set_cursor(n * 100).unwrap();
        }
        // Drop the journal so any held handles are released.
        drop(j);

        let tmp = dir.join(format!("{CURSOR_FILE}.tmp"));
        assert!(
            !tmp.exists(),
            "cursor.bin.tmp should not survive successful set_cursor — atomic rename invariant"
        );
        let cursor = dir.join(CURSOR_FILE);
        assert!(cursor.exists(), "cursor.bin should exist after writes");
        let bytes = std::fs::read(&cursor).unwrap();
        assert_eq!(
            bytes.len(),
            8,
            "cursor.bin must be exactly 8 bytes (one u64 LE)"
        );
        assert_eq!(
            u64::from_le_bytes(bytes[..8].try_into().unwrap()),
            1000,
            "cursor.bin must hold the final cursor value"
        );
        let _ = std::fs::remove_dir_all(&dir);
    }

    /// Concurrent-instance detection: two `FileJournal::open` calls on
    /// the same directory cannot both succeed. Without this defense,
    /// two watcher processes pointed at the same journal would
    /// interleave 12-byte appends to consumed.log and corrupt every
    /// future replay (records misaligned by 1+ bytes parse as garbage
    /// chain ids / nonces).
    #[cfg(unix)]
    #[test]
    fn second_open_on_same_dir_fails_with_lock_error() {
        let dir = temp_dir("concurrent-open");
        let first = FileJournal::open(&dir).expect("first open succeeds");

        let result = FileJournal::open(&dir);
        match result {
            Err(JournalError::Io(msg)) => {
                assert!(
                    msg.contains("locked") || msg.contains("flock"),
                    "lock-failure message must name the lock mechanism: got '{msg}'"
                );
            }
            Ok(_) => panic!("second open MUST fail while the first instance holds the lock"),
        }

        // After the first instance drops, the lock is released and a
        // fresh open succeeds — operators can restart cleanly.
        drop(first);
        let _ = FileJournal::open(&dir).expect("reopen after first instance closes");
        let _ = std::fs::remove_dir_all(&dir);
    }

    /// Stress test: interleave cursor advances with marks across
    /// multiple chains. After drop + reopen, every mark replays AND
    /// the cursor matches the highest set value. Pins that the
    /// cursor.bin and consumed.log are independent (one's writes don't
    /// stomp the other's).
    #[test]
    fn interleaved_cursor_and_marks_persist_independently() {
        let dir = temp_dir("interleaved");
        const STEPS: u64 = 100;

        // Mixed sequence: at each step bump cursor, mark on chain A,
        // then mark on chain B.
        {
            let mut j = FileJournal::open(&dir).unwrap();
            for step in 1..=STEPS {
                j.set_cursor(step * 10).unwrap();
                assert!(j.mark_submitted(0xE000_0001, 1099, step).unwrap());
                assert!(j.mark_submitted(0xE000_0030, 1099, step).unwrap());
            }
        }

        // Reopen + verify both axes.
        let j = FileJournal::open(&dir).unwrap();
        assert_eq!(
            j.cursor().unwrap(),
            STEPS * 10,
            "cursor must hold the final value across reopen"
        );
        for step in 1..=STEPS {
            assert!(
                j.is_submitted(0xE000_0001, 1099, step).unwrap(),
                "Eth mark step {step} dropped"
            );
            assert!(
                j.is_submitted(0xE000_0030, 1099, step).unwrap(),
                "BSC mark step {step} dropped"
            );
        }
        // Cross-chain isolation: BSC mark for step S doesn't show up as
        // an Eth mark for the same nonce.
        assert!(!j.is_submitted(0xE000_0040, 1099, 1).unwrap());
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn partial_trailing_record_is_truncated_before_subsequent_appends() {
        let dir = temp_dir("partial-tail-trim");
        std::fs::create_dir_all(&dir).unwrap();

        let consumed_path = dir.join(CONSUMED_FILE);
        let mut raw = Vec::new();
        raw.extend_from_slice(&JOURNAL_V2_MAGIC);
        raw.extend_from_slice(&0xE000_0001u32.to_le_bytes());
        raw.extend_from_slice(&1099u32.to_le_bytes());
        raw.extend_from_slice(&10u64.to_le_bytes());
        // Trailing 5-byte partial crash tail.
        raw.extend_from_slice(&[0xDE, 0xAD, 0xBE, 0xEF, 0x01]);
        std::fs::write(&consumed_path, &raw).unwrap();

        {
            let mut j = FileJournal::open(&dir).unwrap();
            assert!(j.is_submitted(0xE000_0001, 1099, 10).unwrap());
            assert_eq!(std::fs::metadata(&consumed_path).unwrap().len(), 4 + 16);
            assert!(j.mark_submitted(0xE000_0001, 1099, 11).unwrap());
            assert_eq!(std::fs::metadata(&consumed_path).unwrap().len(), 4 + 32);
        }

        let reopened = FileJournal::open(&dir).unwrap();
        assert!(reopened.is_submitted(0xE000_0001, 1099, 10).unwrap());
        assert!(reopened.is_submitted(0xE000_0001, 1099, 11).unwrap());
        let _ = std::fs::remove_dir_all(&dir);
    }
}
