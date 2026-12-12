//! `/process/windows`: the visible top-level windows of one process, for the bar's window picker (roadmap W11).
//! Asked only when someone picks Show windows on a process row; nothing here runs on a timer.
//!
//! A PID alone can name a later process that reused it, so the caller also sends when the process started (from the
//! process lists). The answer is given only when the latest sample, and the system when it lets us read the
//! process, agree on that start time.

use windows::Win32::{
    Foundation::{CloseHandle, FILETIME, HWND, LPARAM},
    System::Threading::{GetProcessTimes, OpenProcess, PROCESS_QUERY_LIMITED_INFORMATION},
    UI::WindowsAndMessaging::{EnumWindows, GetWindowThreadProcessId, IsWindowVisible},
};
use windows::core::BOOL;

use crate::processes::unix_millis;

/// Whether `started` (Unix ms, from a process row) is still the process with this PID: the latest sample must have
/// it, and when the system lets us read its start time (not for protected processes) that must agree too.
pub fn same_process(sampled: Option<u64>, system: Option<u64>, started: u64) -> bool {
    sampled == Some(started) && system.is_none_or(|system| system == started)
}

/// When the process started, from the system (Unix ms), or `None` when it can't be opened.
pub fn system_start(pid: u32) -> Option<u64> {
    unsafe {
        let process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid).ok()?;
        let (mut created, mut exited, mut kernel, mut user) =
            (FILETIME::default(), FILETIME::default(), FILETIME::default(), FILETIME::default());
        let read = GetProcessTimes(process, &mut created, &mut exited, &mut kernel, &mut user);
        let _ = CloseHandle(process);
        read.ok()?;
        let filetime = (i64::from(created.dwHighDateTime) << 32) | i64::from(created.dwLowDateTime);
        Some(unix_millis(filetime))
    }
}

/// The handles of the process's visible top-level windows (what GlazeWM reports as a window's `handle`).
pub fn visible_windows(pid: u32) -> Vec<isize> {
    struct Search {
        pid: u32,
        found: Vec<isize>,
    }

    unsafe extern "system" fn visit(window: HWND, data: LPARAM) -> BOOL {
        let search = unsafe { &mut *(data.0 as *mut Search) };
        let mut owner = 0;
        unsafe { GetWindowThreadProcessId(window, Some(&mut owner)) };
        if owner == search.pid && unsafe { IsWindowVisible(window) }.as_bool() {
            search.found.push(window.0 as isize);
        }
        true.into()
    }

    let mut search = Search { pid, found: Vec::new() };
    // An error only stops the walk early; the windows found so far are still this process's.
    let _ = unsafe { EnumWindows(Some(visit), LPARAM(&raw mut search as isize)) };
    search.found
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_process_is_the_same_only_when_its_start_time_agrees() {
        assert!(same_process(Some(1_765_550_000_123), Some(1_765_550_000_123), 1_765_550_000_123));
        assert!(same_process(Some(1_765_550_000_123), None, 1_765_550_000_123), "a protected process: the sample decides");
        assert!(!same_process(None, None, 1_765_550_000_123), "no longer running");
        assert!(!same_process(Some(1_765_560_000_000), Some(1_765_560_000_000), 1_765_550_000_123), "the PID was reused");
        assert!(!same_process(Some(1_765_550_000_123), Some(1_765_560_000_000), 1_765_550_000_123), "reused since the sample");
    }

    #[test]
    fn this_process_reads_its_own_start_and_has_no_visible_windows() {
        let started = system_start(std::process::id()).expect("a process can read its own times");
        let now = u64::try_from(std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap().as_millis()).unwrap();
        assert!(started <= now && now - started < 3_600_000, "started within the last hour: {started} vs {now}");
        assert!(visible_windows(std::process::id()).is_empty());
        assert_eq!(system_start(0), None, "the idle process can't be opened");
    }
}
