//! Running GlazeIndex: a background process for the logged-on user, no admin and no service. Settings, log and snapshots
//! are in `%LOCALAPPDATA%\GlazeIndex` (only this user can read them).

use std::path::PathBuf;
use std::ptr::null;
use std::sync::{mpsc, Mutex};

use crate::engine::Engine;
use crate::{log, pipe, win};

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

/// Without `detached` it starts itself again in the background (no window, no inherited handles) and returns;
/// `console` runs it in this terminal instead (Enter stops it).
pub fn run(detached: bool, console: bool) -> Result<(), String> {
    if !detached && !console {
        let pid = win::start_detached("--user --detached")?;
        println!("GlazeIndex started in the background for this user (pid {pid}). Log: {}", base_folder().join("index.log").display());
        return Ok(());
    }
    // One per user and session; the handle stays open for the life of the process.
    let name = win::wide("Local\\GlazeIndex.User");
    let _mutex = unsafe { win::CreateMutexW(null(), 0, name.as_ptr()) };
    if win::last_error() == win::ERROR_ALREADY_EXISTS {
        return if console { Err("already running for this user (GlazeIndex --stop ends it)".into()) } else { Ok(()) };
    }
    let base = base_folder();
    let data = base.join("data");
    std::fs::create_dir_all(&data).map_err(|e| format!("can't create {}: {e}", data.display()))?;
    log::init(base.join("index.log"), console);
    // Something else (an older GlazeIndex service, another user's process) already answers on the pipe.
    if std::fs::OpenOptions::new().read(true).write(true).open(pipe::NAME).is_ok() {
        log!("{} is already served (an older GlazeIndex service?); not starting", pipe::NAME);
        return Err(format!("{} is already served (an older GlazeIndex service?); not starting", pipe::NAME));
    }
    let sddl = pipe::user_sddl().ok_or("can't read this user's SID for the pipe's access list")?;
    log!("starting GlazeIndex {} for this user, build of {} (pid {})", env!("CARGO_PKG_VERSION"), win::build_time(), std::process::id());

    let (tx, rx) = mpsc::channel();
    *QUIT.lock().unwrap() = Some(tx.clone());
    let engine = Engine::start(base, data);
    let for_pipe = engine.clone();
    std::thread::Builder::new().name("pipe".into()).spawn(move || pipe::serve(for_pipe, &sddl)).expect("spawn pipe server");
    if console {
        println!("running for this user; press Enter to save and stop");
        std::thread::spawn(move || {
            let _ = std::io::stdin().read_line(&mut String::new());
            let _ = tx.send(());
        });
    }
    let _ = rx.recv();
    log!("stop requested");
    engine.shutdown();
    Ok(())
}