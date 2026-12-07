//! Running GlazeIndex: a background process for the logged-on user, no admin and no service. Settings, log and snapshots
//! are in `%LOCALAPPDATA%\GlazeIndex` (only this user can read them).

use std::path::PathBuf;
use std::ptr::{null, null_mut};
use std::sync::{mpsc, Arc, Condvar, Mutex, OnceLock};
use std::time::{Duration, Instant};

use crate::engine::Engine;
use crate::pipe::{self, ClaimError};
use crate::{api, log, qos, win};

/// Exit codes of the background process, so `--user` can say what happened.
const EXIT_ALREADY_RUNNING: u32 = 3;
const EXIT_PIPE_TAKEN: u32 = 4;

/// The hidden window that hears about log-off and shutdown (WM_ENDSESSION).
pub const SESSION_WINDOW_CLASS: &str = "GlazeIndex.Session";

/// `%LOCALAPPDATA%\GlazeIndex`.
pub fn base_folder() -> PathBuf {
    PathBuf::from(std::env::var("LOCALAPPDATA").unwrap_or_else(|_| ".".into())).join("GlazeIndex")
}

/// Where the Windows service of earlier versions kept its settings (users can read them). A first start imports the
/// drives and folders chosen there, so moving from the service keeps them.
pub fn old_service_settings() -> PathBuf {
    PathBuf::from(std::env::var("ProgramData").unwrap_or_else(|_| r"C:\ProgramData".into())).join("GlazeIndex").join("settings.json")
}

static QUIT: Mutex<Option<mpsc::Sender<()>>> = Mutex::new(None);

/// Asks the running process to save and exit (the pipe's `quit`). False when nothing is listening for it.
pub fn request_quit() -> bool {
    QUIT.lock().unwrap().as_ref().is_some_and(|tx| tx.send(()).is_ok())
}

/// `--user`: starts the background process and reports whether it took over, was already running, or refused.
pub fn start() -> Result<(), String> {
    let log_path = base_folder().join("index.log");
    if pipe::ask(pipe::NAME, "ping").is_ok() {
        println!("GlazeIndex already answers on {} (it runs for this user, or an older GlazeIndex service has the pipe). Log: {}",
            pipe::NAME, log_path.display());
        return Ok(());
    }
    let (pid, process) = win::start_detached("--user --detached")?;
    let deadline = Instant::now() + Duration::from_secs(5);
    loop {
        // SAFETY: `process` is our open process handle; `code` is a valid out value.
        if unsafe { win::WaitForSingleObject(process.0, 100) } == win::WAIT_OBJECT_0 {
            let mut code = 0u32;
            // SAFETY: as above.
            unsafe { win::GetExitCodeProcess(process.0, &mut code) };
            return match code {
                EXIT_ALREADY_RUNNING => { println!("GlazeIndex is already running for this user."); Ok(()) }
                EXIT_PIPE_TAKEN => Err(format!("not started: another process serves {} (an older GlazeIndex service, or \
                    another user's GlazeIndex). See \"Moving from the service\" in docs/indexer.md", pipe::NAME)),
                code => Err(format!("GlazeIndex (pid {pid}) exited with code {code}; see {}", log_path.display())),
            };
        }
        if pipe::ask(pipe::NAME, "ping").is_ok() {
            println!("GlazeIndex started in the background for this user (pid {pid}). Log: {}", log_path.display());
            return Ok(());
        }
        if Instant::now() > deadline {
            println!("GlazeIndex is starting in the background (pid {pid}). Log: {}", log_path.display());
            return Ok(());
        }
    }
}

/// The process itself (`--user --detached`), or in this terminal with `console` (Enter stops it).
pub fn run(console: bool) -> Result<(), String> {
    let refuse = |code: u32, message: String| -> Result<(), String> {
        if console { Err(message) } else { std::process::exit(code as i32) }
    };
    // One per user and session; the handle stays open for the life of the process.
    let name = win::wide("Local\\GlazeIndex.User");
    // SAFETY: `name` is NUL-terminated; no security attributes. The handle is never closed (see above).
    let _mutex = unsafe { win::CreateMutexW(null(), 0, name.as_ptr()) };
    if win::last_error() == win::ERROR_ALREADY_EXISTS {
        return refuse(EXIT_ALREADY_RUNNING, "already running for this user (GlazeIndex --stop ends it)".into());
    }
    let base = base_folder();
    let data = base.join("data");
    std::fs::create_dir_all(&data).map_err(|e| format!("can't create {}: {e}", data.display()))?;
    log::init(base.join("index.log"), console);
    // Claim the pipe before loading or walking anything: a process that can't serve it would only cost a walk.
    let sddl = pipe::user_sddl().ok_or("can't read this user's SID for the pipe's access list")?;
    let listener = match pipe::claim(pipe::NAME, &sddl) {
        Ok(l) => l,
        Err(ClaimError::Taken) => {
            let message = format!("{} is already served (an older GlazeIndex service, or another user's GlazeIndex); not starting", pipe::NAME);
            log!("{message}");
            return refuse(EXIT_PIPE_TAKEN, message);
        }
        Err(e) => {
            log!("pipe: {e}; not starting");
            return Err(format!("pipe: {e}"));
        }
    };
    log!("starting GlazeIndex {} for this user, build of {} (pid {})", crate::version(), win::build_time(), std::process::id());
    log!("quality of service: {}", qos::full_speed());

    let (tx, rx) = mpsc::channel();
    *QUIT.lock().unwrap() = Some(tx.clone());
    // The window first: the drives' workers register their removal notices with it as they start.
    let window = session_window();
    let engine = Engine::start(base, data, window);
    let _ = ENGINE.set(engine.clone());
    let for_pipe = engine.clone();
    let served = std::thread::Builder::new().name("pipe".into())
        .spawn(move || pipe::serve(listener, move |request, handle| api::handle(&for_pipe, request, &|| win::pipe_client(handle))));
    if let Err(e) = served {
        // Without the pipe nothing can reach the index: stop the drives cleanly and say why.
        log!("pipe: can't start the server thread ({e}); stopping");
        engine.shutdown();
        return Err(format!("can't start the pipe server thread: {e}"));
    }
    if console {
        println!("running for this user; press Enter to save and stop");
        let spawned = std::thread::Builder::new().name("console".into()).spawn(move || {
            let _ = std::io::stdin().read_line(&mut String::new());
            let _ = tx.send(());
        });
        if let Err(e) = spawned { log!("console: can't watch for Enter ({e}); stop it with GlazeIndex --stop"); }
    }
    let _ = rx.recv();
    log!("stop requested");
    engine.shutdown();
    *STOPPED.lock().unwrap() = true;
    STOPPED_CHANGED.notify_all();
    Ok(())
}

static STOPPED: Mutex<bool> = Mutex::new(false);
static STOPPED_CHANGED: Condvar = Condvar::new();
/// For the session window's device changes; set once the engine runs (earlier changes are covered by its first check).
static ENGINE: OnceLock<Arc<Engine>> = OnceLock::new();

/// The hidden top-level window (`GlazeIndex.Session`) on its own thread, and its handle (0 if it couldn't be created).
///
/// At log-off or shutdown Windows ends a background process without asking, so the snapshots would be lost and the next
/// start would walk every drive. The window hears WM_ENDSESSION first; its handler stops the index (which saves) and
/// returns only then, since the process may be ended as soon as it returns. It also hears drives come and go
/// (WM_DEVICECHANGE) and Windows asking before it removes an indexed drive.
fn session_window() -> isize {
    let (tx, rx) = mpsc::channel();
    // SAFETY: the class and window names are NUL-terminated and outlive the window (this thread runs its message loop
    // until the process ends); `session_proc` has the window procedure's signature; `message` is a valid MSG.
    let spawned = std::thread::Builder::new().name("session".into()).spawn(move || unsafe {
        let class_name = win::wide(SESSION_WINDOW_CLASS);
        let instance = win::GetModuleHandleW(null());
        let class = win::WndClassEx {
            size: size_of::<win::WndClassEx>() as u32, style: 0, window_proc: session_proc, class_extra: 0, window_extra: 0,
            instance, icon: 0, cursor: 0, background: 0, menu_name: null(), class_name: class_name.as_ptr(), icon_small: 0,
        };
        if win::RegisterClassExW(&class) == 0 {
            log!("session window: RegisterClass failed (error {})", win::last_error());
            let _ = tx.send(0);
            return;
        }
        // Top-level and never shown: message-only windows don't get the session and device broadcasts.
        let hwnd = win::CreateWindowExW(0, class_name.as_ptr(), class_name.as_ptr(), 0, 0, 0, 0, 0, 0, 0, instance, null_mut());
        if hwnd == 0 { log!("session window: CreateWindow failed (error {})", win::last_error()); }
        let _ = tx.send(hwnd);
        if hwnd == 0 { return; }
        let mut message = win::Msg::default();
        while win::GetMessageW(&mut message, 0, 0, 0) > 0 { win::DispatchMessageW(&message); }
    });
    if let Err(e) = spawned { log!("session window: {e}"); return 0; }
    rx.recv_timeout(Duration::from_secs(5)).unwrap_or(0)
}

/// A WM_DEVICECHANGE that matters to the index.
#[derive(Debug, PartialEq)]
enum DeviceEvent {
    /// A drive letter came or went.
    Volume,
    /// Some device was added or removed; the drives are checked if the letters changed.
    Devices,
    /// Windows asks before removing the device behind this removal notice (a safe eject).
    QueryRemove(isize),
    /// That removal was refused or cancelled.
    RemoveFailed(isize),
    /// The device behind this notice is being or has been removed.
    Removed(isize),
}

/// Reads a WM_DEVICECHANGE's event and data.
///
/// # Safety
/// `lparam` is 0 or points to the DEV_BROADCAST_* data Windows passed with the message.
unsafe fn device_event(wparam: usize, lparam: isize) -> Option<DeviceEvent> {
    if wparam == win::DBT_DEVNODES_CHANGED { return Some(DeviceEvent::Devices); }
    if lparam == 0 { return None; }
    // SAFETY: the caller passes Windows' data, which starts with a DEV_BROADCAST_HDR.
    let header = unsafe { &*(lparam as *const win::DevBroadcastHdr) };
    match header.device_type {
        win::DBT_DEVTYP_VOLUME if matches!(wparam, win::DBT_DEVICEARRIVAL | win::DBT_DEVICEREMOVECOMPLETE) => Some(DeviceEvent::Volume),
        win::DBT_DEVTYP_HANDLE if header.size as usize >= std::mem::offset_of!(win::DevBroadcastHandle, event_guid) => {
            // SAFETY: a handle event's data is a DEV_BROADCAST_HANDLE, at least up to the field read (checked above).
            let notify = unsafe { (*(lparam as *const win::DevBroadcastHandle)).notify };
            match wparam {
                win::DBT_DEVICEQUERYREMOVE => Some(DeviceEvent::QueryRemove(notify)),
                win::DBT_DEVICEQUERYREMOVEFAILED => Some(DeviceEvent::RemoveFailed(notify)),
                win::DBT_DEVICEREMOVEPENDING | win::DBT_DEVICEREMOVECOMPLETE => Some(DeviceEvent::Removed(notify)),
                _ => None,
            }
        }
        _ => None,
    }
}

unsafe extern "system" fn session_proc(hwnd: isize, message: u32, wparam: usize, lparam: isize) -> isize {
    match message {
        win::WM_QUERYENDSESSION => 1,
        win::WM_ENDSESSION => {
            if wparam != 0 {
                log!("Windows is ending the session; saving and stopping");
                if request_quit() {
                    let stopped = STOPPED.lock().unwrap();
                    let _ = STOPPED_CHANGED.wait_timeout_while(stopped, Duration::from_secs(25), |done| !*done);
                }
            }
            0
        }
        win::WM_DEVICECHANGE => {
            // SAFETY: Windows passes the event's DEV_BROADCAST_* data (or nothing) in lparam.
            if let (Some(engine), Some(event)) = (ENGINE.get(), unsafe { device_event(wparam, lparam) }) {
                match event {
                    DeviceEvent::Volume => engine.drives_changed(true),
                    DeviceEvent::Devices => engine.drives_changed(false),
                    // Returns only once the drive's handles are closed; returning TRUE lets the removal go ahead.
                    DeviceEvent::QueryRemove(notify) => engine.removal_requested(notify),
                    DeviceEvent::RemoveFailed(notify) => engine.removal_failed(notify),
                    DeviceEvent::Removed(notify) => engine.removed(notify),
                }
            }
            1
        }
        // SAFETY: passes Windows' own message on unchanged.
        _ => unsafe { win::DefWindowProcW(hwnd, message, wparam, lparam) },
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn handle_event(notify: isize) -> win::DevBroadcastHandle {
        win::DevBroadcastHandle {
            size: size_of::<win::DevBroadcastHandle>() as u32, device_type: win::DBT_DEVTYP_HANDLE, reserved: 0, handle: 0,
            notify, event_guid: [0; 16], name_offset: -1, data: [0],
        }
    }

    #[test]
    fn device_changes_are_read_from_windows_data() {
        // DEV_BROADCAST_VOLUME: the header, then the drive letter mask and flags.
        let volume: [u32; 5] = [20, win::DBT_DEVTYP_VOLUME, 0, 1 << 4, 0];
        let at = |data: *const u8| data as isize;
        // SAFETY: every pointer is to a live, aligned local laid out like Windows' DEV_BROADCAST_* data.
        unsafe {
            assert_eq!(device_event(win::DBT_DEVICEARRIVAL, at(volume.as_ptr().cast())), Some(DeviceEvent::Volume));
            assert_eq!(device_event(win::DBT_DEVICEREMOVECOMPLETE, at(volume.as_ptr().cast())), Some(DeviceEvent::Volume));
            assert_eq!(device_event(win::DBT_DEVICEQUERYREMOVE, at(volume.as_ptr().cast())), None);
            assert_eq!(device_event(win::DBT_DEVNODES_CHANGED, 0), Some(DeviceEvent::Devices));
            assert_eq!(device_event(win::DBT_DEVICEARRIVAL, 0), None);
            let handle = handle_event(0x1234);
            let handle = at((&raw const handle).cast());
            assert_eq!(device_event(win::DBT_DEVICEQUERYREMOVE, handle), Some(DeviceEvent::QueryRemove(0x1234)));
            assert_eq!(device_event(win::DBT_DEVICEQUERYREMOVEFAILED, handle), Some(DeviceEvent::RemoveFailed(0x1234)));
            assert_eq!(device_event(win::DBT_DEVICEREMOVEPENDING, handle), Some(DeviceEvent::Removed(0x1234)));
            assert_eq!(device_event(win::DBT_DEVICEREMOVECOMPLETE, handle), Some(DeviceEvent::Removed(0x1234)));
            assert_eq!(device_event(win::DBT_DEVICEARRIVAL, handle), None, "custom events on the handle are ignored");
            let mut short = handle_event(0x1234);
            short.size = 12;
            assert_eq!(device_event(win::DBT_DEVICEQUERYREMOVE, at((&raw const short).cast())), None, "too short to hold the notice");
        }
    }
}
