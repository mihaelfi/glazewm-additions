//! Appends timestamped lines to `%LOCALAPPDATA%\GlazeIndex\index.log` (and stderr in console mode). Past 1 MB the file
//! becomes `index.log.old` (one older file is kept), checked as lines are written, so a process that runs for weeks
//! doesn't grow it without end.

use std::io::Write;
use std::path::{Path, PathBuf};
use std::sync::Mutex;

use crate::win;

struct Log {
    path: PathBuf,
    bytes: u64,
}

static LOG: Mutex<Option<Log>> = Mutex::new(None);
static ECHO: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);
const MAX_BYTES: u64 = 1 << 20;

pub fn init(path: PathBuf, echo: bool) {
    let mut bytes = std::fs::metadata(&path).map(|m| m.len()).unwrap_or(0);
    if bytes > MAX_BYTES { rotate(&path); bytes = 0; }
    *LOG.lock().unwrap() = Some(Log { path, bytes });
    ECHO.store(echo, std::sync::atomic::Ordering::Relaxed);
}

fn rotate(path: &Path) {
    let _ = std::fs::rename(path, path.with_extension("log.old"));
}

pub fn write(message: &str) {
    let mut t = win::SystemTime::default();
    // SAFETY: `t` is a SYSTEMTIME Windows fills.
    unsafe { win::GetLocalTime(&mut t) };
    let line = format!("{:04}-{:02}-{:02} {:02}:{:02}:{:02}.{:03} {message}\n",
        t.year, t.month, t.day, t.hour, t.minute, t.second, t.milliseconds);
    if ECHO.load(std::sync::atomic::Ordering::Relaxed) {
        eprint!("{line}");
    }
    let mut guard = LOG.lock().unwrap();
    let Some(log) = guard.as_mut() else { return };
    if log.bytes + line.len() as u64 > MAX_BYTES {
        rotate(&log.path);
        log.bytes = 0;
    }
    if let Ok(mut file) = std::fs::OpenOptions::new().create(true).append(true).open(&log.path)
        && file.write_all(line.as_bytes()).is_ok() {
        log.bytes += line.len() as u64;
    }
}

#[macro_export]
macro_rules! log {
    ($($arg:tt)*) => { $crate::log::write(&format!($($arg)*)) };
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rotates_while_running() {
        let dir = std::env::temp_dir().join(format!("glazeindex-test-{}-log", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("index.log");
        std::fs::write(&path, vec![b'x'; (MAX_BYTES - 100) as usize]).unwrap();
        init(path.clone(), false);
        write("first line, still fits");
        assert!(!path.with_extension("log.old").exists());
        write(&"y".repeat(200));
        assert!(path.with_extension("log.old").exists(), "the full file moved aside");
        assert!(std::fs::read_to_string(&path).unwrap().contains(&"y".repeat(200)));
        *LOG.lock().unwrap() = None;
        let _ = std::fs::remove_dir_all(&dir);
    }
}
