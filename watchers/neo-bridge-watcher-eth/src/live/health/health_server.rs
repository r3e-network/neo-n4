use std::net::TcpListener;
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};
use std::thread;

use super::{HealthState, handle_request};

const MAX_CONCURRENT_CONNECTIONS: usize = 8;

/// HTTP server exposing the health endpoints. Holds the listener +
/// background thread; teardown via `Drop` (sets a stop flag and waits
/// for the next accept-loop iteration to exit).
///
/// **Security note**: Endpoints are unauthenticated. In production, bind
/// to a private address (127.0.0.1 or ClusterIP) and front with a reverse
/// proxy or k8s network policy. The `/metrics` and `/info` endpoints expose
/// internal daemon state (cursor, submission count, last error).
pub struct HealthServer {
    /// Resolved bind address — useful for tests that bind to
    /// `127.0.0.1:0` and want to know which random port the OS assigned.
    pub bound_addr: std::net::SocketAddr,
    stop: Arc<AtomicBool>,
    _handle: Option<thread::JoinHandle<()>>,
}

impl HealthServer {
    /// Spawn the health server. The listener binds immediately
    /// (returns an io::Error on bind failure); the handler thread
    /// starts in the background.
    pub fn spawn(
        bind: &str,
        state: HealthState,
        healthy_threshold_secs: u64,
    ) -> std::io::Result<Self> {
        let listener = TcpListener::bind(bind)?;
        let bound_addr = listener.local_addr()?;
        listener.set_nonblocking(true)?;
        let stop = Arc::new(AtomicBool::new(false));
        let stop_c = stop.clone();
        let active_connections = Arc::new(AtomicUsize::new(0));
        let handle = thread::spawn(move || {
            while !stop_c.load(Ordering::Acquire) {
                match listener.accept() {
                    Ok((mut stream, _)) => {
                        let _ = stream.set_nonblocking(false);
                        let _ = stream.set_read_timeout(Some(std::time::Duration::from_secs(2)));
                        let _ = stream.set_write_timeout(Some(std::time::Duration::from_secs(2)));
                        if active_connections
                            .fetch_update(Ordering::AcqRel, Ordering::Acquire, |n| {
                                (n < MAX_CONCURRENT_CONNECTIONS).then_some(n + 1)
                            })
                            .is_err()
                        {
                            // At concurrency cap — drop connection immediately so
                            // slowloris peers cannot stall accept/liveness probes.
                            drop(stream);
                            continue;
                        }
                        let state_c = state.clone();
                        let active_c = active_connections.clone();
                        let spawned = thread::Builder::new()
                            .name("watcher-health-conn".into())
                            .spawn(move || {
                                struct Guard(Arc<AtomicUsize>);
                                impl Drop for Guard {
                                    fn drop(&mut self) {
                                        self.0.fetch_sub(1, Ordering::AcqRel);
                                    }
                                }
                                let _guard = Guard(active_c);
                                handle_request(&mut stream, &state_c, healthy_threshold_secs);
                            });
                        if spawned.is_err() {
                            active_connections.fetch_sub(1, Ordering::AcqRel);
                        }
                    }
                    Err(e) if e.kind() == std::io::ErrorKind::WouldBlock => {
                        thread::sleep(std::time::Duration::from_millis(50));
                    }
                    Err(e)
                        if matches!(
                            e.kind(),
                            std::io::ErrorKind::Interrupted | std::io::ErrorKind::ConnectionAborted
                        ) =>
                    {
                        continue;
                    }
                    Err(_) => {
                        thread::sleep(std::time::Duration::from_millis(50));
                    }
                }
            }
        });
        Ok(Self {
            bound_addr,
            stop,
            _handle: Some(handle),
        })
    }
}

impl Drop for HealthServer {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
        // Join the background thread to ensure it exits before the server is
        // dropped. The thread checks the stop flag every ~50ms, so the join
        // should complete quickly. This prevents the thread from outliving the
        // HealthServer struct and potentially competing on the same port.
        if let Some(handle) = self._handle.take() {
            let _ = handle.join();
        }
    }
}
