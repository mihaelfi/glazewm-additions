//! How fast Windows runs GlazeIndex. Windows throttles a windowless background process on its own (EcoQoS: efficient
//! cores at a low clock on a hybrid CPU) unless it counts as part of a foreground app. Started by the launcher, GlazeIndex
//! counts as part of it; started by GlazeWM's `shell-exec`, it counts as part of GlazeWM, which never has a foreground
//! window, and searches took about twice as long. So the process opts out at start, and the threads that walk drives opt
//! back in while they work in background mode. See "Quality of service" in docs/indexer.md.

use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, Ordering};

use crate::win::{self, PowerThrottlingState};

const STATE_SIZE: u32 = size_of::<PowerThrottlingState>() as u32;

/// A throttling state that decides execution speed: EcoQoS when `eco`, full speed (HighQoS) otherwise.
pub const fn execution_speed(eco: bool) -> PowerThrottlingState {
    PowerThrottlingState {
        version: 1,
        control_mask: win::POWER_THROTTLING_EXECUTION_SPEED,
        state_mask: if eco { win::POWER_THROTTLING_EXECUTION_SPEED } else { 0 },
    }
}

/// The state that leaves the decision to Windows (a thread then follows its process).
pub const AUTOMATIC: PowerThrottlingState = PowerThrottlingState { version: 1, control_mask: 0, state_mask: 0 };

/// The priority class to raise an inherited one to: a process started by an idle or below-normal parent inherits that
/// class. Higher classes are left alone.
pub fn raised_priority_class(current: u32) -> Option<u32> {
    matches!(current, win::IDLE_PRIORITY_CLASS | win::BELOW_NORMAL_PRIORITY_CLASS).then_some(win::NORMAL_PRIORITY_CLASS)
}

/// At start: no power throttling, at least normal priority and normal memory priority, whoever started the process.
/// Returns a line for the log. A failure is reported there, not fatal.
pub fn full_speed() -> String {
    let process = win::GetCurrentProcess();
    let mut done = Vec::new();
    let state = execution_speed(false);
    // SAFETY: `process` is this process's pseudo handle, and in this function each info value lives for its call and is
    // passed with its size.
    let ok = unsafe { win::SetProcessInformation(process, win::PROCESS_POWER_THROTTLING, &state as *const _ as *const c_void, STATE_SIZE) };
    done.push(if ok != 0 { "power throttling off".to_string() } else { format!("power throttling: error {}", win::last_error()) });
    // SAFETY: see above.
    let class = unsafe { win::GetPriorityClass(process) };
    if let Some(raised) = raised_priority_class(class) {
        // SAFETY: see above.
        let ok = unsafe { win::SetPriorityClass(process, raised) };
        done.push(if ok != 0 { format!("priority class 0x{class:x} raised to normal") } else { format!("priority class: error {}", win::last_error()) });
    }
    let memory = win::MEMORY_PRIORITY_NORMAL;
    // SAFETY: see above.
    let ok = unsafe { win::SetProcessInformation(process, win::PROCESS_MEMORY_PRIORITY, &memory as *const _ as *const c_void, size_of::<u32>() as u32) };
    if ok == 0 { done.push(format!("memory priority: error {}", win::last_error())); }
    done.join(", ")
}

/// This thread does background work (walking a drive): lowest CPU and I/O priority, and EcoQoS so it stays on efficient
/// cores even though the process opted out.
pub fn background_begin() {
    // SAFETY: only this thread's pseudo handle; no pointers.
    let ok = unsafe { win::SetThreadPriority(win::GetCurrentThread(), win::THREAD_MODE_BACKGROUND_BEGIN) };
    report_failure("background priority", ok);
    report_failure("thread EcoQoS", set_thread(execution_speed(true)));
}

/// Ends `background_begin`: the thread follows the process again.
pub fn background_end() {
    report_failure("thread EcoQoS", set_thread(AUTOMATIC));
    // SAFETY: only this thread's pseudo handle; no pointers.
    let ok = unsafe { win::SetThreadPriority(win::GetCurrentThread(), win::THREAD_MODE_BACKGROUND_END) };
    report_failure("background priority", ok);
}

/// Sets this thread's power throttling; nonzero on success.
fn set_thread(state: PowerThrottlingState) -> i32 {
    // SAFETY: `state` lives for the call and STATE_SIZE is its size.
    unsafe { win::SetThreadInformation(win::GetCurrentThread(), win::THREAD_POWER_THROTTLING, &state as *const _ as *const c_void, STATE_SIZE) }
}

/// Logs the first failed thread setting: walks run often, and one line shows that Windows refused it.
fn report_failure(what: &str, ok: i32) {
    static REPORTED: AtomicBool = AtomicBool::new(false);
    if ok == 0 {
        let error = win::last_error();
        if !REPORTED.swap(true, Ordering::Relaxed) { crate::log!("quality of service: {what}: error {error}"); }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn process_state() -> PowerThrottlingState {
        let mut state = PowerThrottlingState { version: 1, ..Default::default() };
        // SAFETY: `state` is a PROCESS_POWER_THROTTLING_STATE of STATE_SIZE bytes.
        let ok = unsafe { win::GetProcessInformation(win::GetCurrentProcess(), win::PROCESS_POWER_THROTTLING, &mut state as *mut _ as *mut c_void, STATE_SIZE) };
        assert_ne!(ok, 0, "GetProcessInformation: error {}", win::last_error());
        state
    }

    fn thread_state() -> PowerThrottlingState {
        let mut state = PowerThrottlingState { version: 1, ..Default::default() };
        // SAFETY: `state` is a THREAD_POWER_THROTTLING_STATE of STATE_SIZE bytes.
        let ok = unsafe { win::GetThreadInformation(win::GetCurrentThread(), win::THREAD_POWER_THROTTLING, &mut state as *mut _ as *mut c_void, STATE_SIZE) };
        assert_ne!(ok, 0, "GetThreadInformation: error {}", win::last_error());
        state
    }

    #[test]
    fn full_speed_turns_power_throttling_off_for_the_process() {
        let line = full_speed();
        assert!(line.starts_with("power throttling off"), "{line}");
        assert_eq!(process_state(), execution_speed(false));
    }

    #[test]
    fn background_threads_opt_back_into_ecoqos_and_out_again() {
        std::thread::spawn(|| {
            background_begin();
            assert_eq!(thread_state(), execution_speed(true));
            background_end();
            assert_eq!(thread_state(), AUTOMATIC);
        }).join().unwrap();
    }

    #[test]
    fn only_an_idle_or_below_normal_class_is_raised() {
        assert_eq!(raised_priority_class(win::IDLE_PRIORITY_CLASS), Some(win::NORMAL_PRIORITY_CLASS));
        assert_eq!(raised_priority_class(win::BELOW_NORMAL_PRIORITY_CLASS), Some(win::NORMAL_PRIORITY_CLASS));
        assert_eq!(raised_priority_class(win::NORMAL_PRIORITY_CLASS), None);
        assert_eq!(raised_priority_class(0x80), None); // HIGH_PRIORITY_CLASS
    }
}
