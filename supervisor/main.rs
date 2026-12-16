#![cfg_attr(windows, windows_subsystem = "windows")]
//! GlazeSupervisor keeps GlazeLauncher running. GlazeWM starts it instead of the launcher.
//!
//! It starts `GlazeLauncher.exe --detached --supervised` from its own folder and waits on the process:
//! - exit code 0 (Quit, or `--quit` before a deploy): the supervisor exits too;
//! - exit code 3: the launcher found another launcher running that the supervisor didn't start (GlazeWM's `--ensure`
//!   during a restart wait); it's asked to quit (ended after 5 s) and a supervised one is started;
//! - any other exit (a crash, or killed): it starts the launcher again at once, with a growing delay
//!   if crashes repeat (2 s, 10 s, then 60 s within two minutes); after 10 crashes within 10 minutes it stops
//!   restarting, shows one notice and exits (Alt+Space still starts the launcher, unsupervised);
//! - every 2 s it asks Windows whether the launcher's main window is hung (`IsHungAppWindow`, which means
//!   no message processing for 5 s); three hung checks in a row end the process and it restarts.
//!
//! A launcher it starts again after a crash or a hang gets `--restarted` (`--restarted=hung`), so it can tell the user.
//! `--ensure` (GlazeWM's Alt+Space binding) and `--open` (the Start menu shortcut) are short jobs; see `ensure` and `open`.
//!
//! The hotkeys stay in the launcher, so key presses never pass through this process. A launcher that is
//! already running when the supervisor starts (started by hand, or the supervisor itself was restarted)
//! is asked to quit and replaced by a supervised one. Only launchers started from the supervisor's own
//! folder are replaced (matched by full path); one from elsewhere (a dev build) is left alone, and the
//! supervisor waits for it to exit before starting its own.
//! The log is `%LOCALAPPDATA%\GlazeLauncher\supervisor.log`.

use std::{
    fs::OpenOptions,
    io::Write,
    path::{Path, PathBuf},
    thread::sleep,
    time::{Duration, Instant},
};

use windows::{
    Win32::{
        Foundation::{CloseHandle, ERROR_ALREADY_EXISTS, GetLastError, HANDLE, HWND, LPARAM, WAIT_OBJECT_0},
        System::{
            Diagnostics::ToolHelp::{CreateToolhelp32Snapshot, PROCESSENTRY32W, Process32FirstW, Process32NextW, TH32CS_SNAPPROCESS},
            Pipes::GetNamedPipeServerProcessId,
            SystemInformation::GetLocalTime,
            Threading::{
                CREATE_NO_WINDOW, CreateMutexW, CreateProcessW, DETACHED_PROCESS, GetExitCodeProcess, INFINITE, OpenMutexW,
                OpenProcess, PROCESS_INFORMATION, PROCESS_NAME_WIN32, PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SYNCHRONIZE,
                PROCESS_TERMINATE, QueryFullProcessImageNameW, STARTUPINFOW, SYNCHRONIZATION_SYNCHRONIZE, TerminateProcess,
                WaitForSingleObject,
            },
        },
        UI::WindowsAndMessaging::{
            AllowSetForegroundWindow, EnumWindows, GetWindowTextW, GetWindowThreadProcessId, IsHungAppWindow, MB_ICONWARNING,
            MB_OK, MB_SETFOREGROUND, MB_TOPMOST, MessageBoxW,
        },
    },
    core::{BOOL, HSTRING, PCWSTR, PWSTR, w},
};

const DETACHED_FLAG: &str = "--detached";
/// GlazeWM's Alt+Space binding runs `GlazeSupervisor.exe --ensure` on every press: it costs a few milliseconds while the
/// launcher runs (the launcher opens on GlazeWM's binding-mode signal) and starts it when it doesn't.
const ENSURE_FLAG: &str = "--ensure";
/// The Start menu shortcut runs `GlazeSupervisor.exe --open`: it opens the launcher, starting it (supervised) first when
/// it isn't running.
const OPEN_FLAG: &str = "--open";
/// Passed to the supervisor by `--open`: its first launcher start opens the launcher.
const SHOW_FLAG: &str = "--show";
const LAUNCHER_EXE: &str = "GlazeLauncher.exe";
const LAUNCHER_MUTEX: PCWSTR = w!("Local\\GlazeLauncher.Instance");
const SUPERVISOR_MUTEX: PCWSTR = w!("Local\\GlazeLauncher.Supervisor");
const LAUNCHER_PIPE: &str = r"\\.\pipe\GlazeLauncher";
const CHECK_INTERVAL_MS: u32 = 2000;
const HUNG_CHECKS_BEFORE_KILL: u32 = 3;
const KILLED_HUNG_EXIT_CODE: u32 = 0xDEAD;
/// The launcher's exit code when it found another launcher running (`App.ExitAnotherInstance`): one started outside the
/// supervisor, e.g. by GlazeWM's `--ensure` while the supervisor waited to restart a crashed one.
const ANOTHER_INSTANCE_EXIT_CODE: u32 = 3;

fn main() {
    let args: Vec<String> = std::env::args().skip(1).collect();
    if is_first(&args, ENSURE_FLAG) {
        ensure();
        return;
    }
    if is_first(&args, OPEN_FLAG) {
        open();
        return;
    }
    let show = args.iter().any(|arg| arg == SHOW_FLAG);

    // GlazeWM's shell-exec starts children with handle inheritance on. Like the launcher and the Zebar
    // collector, relaunch once without inherited handles so we never keep GlazeWM's sockets alive.
    if !args.iter().any(|arg| arg == DETACHED_FLAG) {
        let relaunch = if show { "--detached --show" } else { DETACHED_FLAG };
        if let Err(e) = start_detached(&std::env::current_exe().unwrap_or_default(), relaunch, true) {
            log(&format!("detached relaunch failed: {e}"));
        }
        return;
    }

    // One supervisor at a time. The handle stays open for the life of the process.
    let _mutex = unsafe { CreateMutexW(None, true, SUPERVISOR_MUTEX) };
    if unsafe { GetLastError() } == ERROR_ALREADY_EXISTS {
        return;
    }

    let launcher = launcher_path();
    trim_log();
    log(&format!("starting (pid {}), watching {}", std::process::id(), launcher.display()));

    replace_unsupervised(&launcher);

    let mut crashes: Vec<Instant> = Vec::new();
    let mut replaced_in_a_row = 0u32;
    let mut start = Start::First { show };
    loop {
        let process = match start_detached(&launcher, launcher_args(start), false) {
            Ok(process) => process,
            Err(e) => {
                log(&format!("could not start the launcher: {e}; retrying in 10 s"));
                sleep(Duration::from_secs(10));
                continue;
            }
        };
        log(&format!("launcher started (pid {}){}", process.dwProcessId, start.describe()));

        let code = watch(&process);
        unsafe {
            let _ = CloseHandle(process.hProcess);
            let _ = CloseHandle(process.hThread);
        }
        if code == 0 {
            log("launcher quit normally; supervisor exits");
            return;
        }
        if code == ANOTHER_INSTANCE_EXIT_CODE {
            // Not a crash: take over from the unsupervised launcher, then start a supervised one.
            start = start.after_replacement();
            replaced_in_a_row += 1;
            log("another launcher is running (started outside the supervisor); replacing it");
            if replace_unsupervised(&launcher) == Replaced::OnlyOthers {
                replaced_in_a_row = 0;
                wait_for_others(&launcher);
                continue;
            }
            if replaced_in_a_row >= 3 {
                log("it keeps coming back; trying again in 60 s");
                sleep(Duration::from_secs(60));
            }
            continue;
        }
        replaced_in_a_row = 0;
        start = Start::after_exit(code);

        match after_crash(&mut crashes, Instant::now()) {
            Next::Restart(delay) => {
                log(&format!(
                    "launcher ended with code 0x{code:X} ({} in the last 10 min); restarting in {} s",
                    crashes.len(),
                    delay.as_secs()
                ));
                sleep(delay);
            }
            Next::GiveUp => {
                log(&format!(
                    "launcher ended with code 0x{code:X}, its {GIVE_UP_AFTER}th crash in {} min; not restarting it again",
                    GIVE_UP_WINDOW.as_secs() / 60
                ));
                give_up_notice();
                return;
            }
        }
    }
}

fn launcher_path() -> PathBuf {
    std::env::current_exe()
        .ok()
        .and_then(|exe| exe.parent().map(|dir| dir.join(LAUNCHER_EXE)))
        .unwrap_or_else(|| PathBuf::from(LAUNCHER_EXE))
}

/// Whether the first argument is `flag` (`--ensure` from GlazeWM's Alt+Space binding, `--open` from the shortcut).
fn is_first(args: &[String], flag: &str) -> bool {
    args.first().is_some_and(|arg| arg == flag)
}

/// Why the supervisor starts the launcher this time, which decides its arguments.
#[derive(Clone, Copy, Debug, PartialEq)]
enum Start {
    /// The supervisor's first start; `show` when `--open` started the supervisor, so the launcher opens.
    First { show: bool },
    /// After a crash or another unexpected exit: the launcher tells the user it was restarted.
    AfterCrash,
    /// After the supervisor ended a hung launcher.
    AfterHang,
}

impl Start {
    fn after_exit(code: u32) -> Start {
        if code == KILLED_HUNG_EXIT_CODE { Start::AfterHang } else { Start::AfterCrash }
    }

    /// A launcher that found another one running is started again: a restart still tells the user, a first start no
    /// longer opens (the other launcher may have opened already).
    fn after_replacement(self) -> Start {
        match self {
            Start::First { .. } => Start::First { show: false },
            other => other,
        }
    }

    fn describe(self) -> &'static str {
        match self {
            Start::First { show: true } => ", opening it",
            Start::First { show: false } => "",
            Start::AfterCrash => " after a crash",
            Start::AfterHang => " after a hang",
        }
    }
}

/// The launcher's arguments. `--restarted` is new (2026-12-16); older launchers ignore it.
fn launcher_args(start: Start) -> &'static str {
    match start {
        Start::First { show: false } => "--detached --supervised",
        Start::First { show: true } => "--detached --supervised --show",
        Start::AfterCrash => "--detached --supervised --restarted",
        Start::AfterHang => "--detached --supervised --restarted=hung",
    }
}

fn mutex_exists(name: PCWSTR) -> bool {
    match unsafe { OpenMutexW(SYNCHRONIZATION_SYNCHRONIZE, false, name) } {
        Ok(mutex) => {
            unsafe {
                let _ = CloseHandle(mutex);
            }
            true
        }
        Err(_) => false,
    }
}

/// Alt+Space: nothing to do while the launcher runs (it holds `Local\GlazeLauncher.Instance` and opens on GlazeWM's
/// signal); otherwise start it opening (`--detached --ensure`, as the launcher's own `--ensure` start did) and leave.
/// No relaunch, mutex or log on the fast path: this runs on every press.
fn ensure() {
    if mutex_exists(LAUNCHER_MUTEX) {
        return;
    }
    start_unsupervised("--ensure");
}

fn start_unsupervised(flag: &str) {
    let launcher = launcher_path();
    match start_detached(&launcher, "--detached --ensure", true) {
        Ok(_) => log(&format!("{flag}: the launcher wasn't running; started {}", launcher.display())),
        Err(e) => log(&format!("{flag}: could not start the launcher: {e}")),
    }
}

/// The Start menu shortcut: a running launcher is told to show itself. Otherwise, without a supervisor, this starts one
/// that opens the launcher (so later crashes are restarted too); with a supervisor waiting to restart it (or for a dev
/// build to exit), it starts an unsupervised launcher that opens, as `--ensure` does, which the supervisor then replaces.
fn open() {
    if mutex_exists(LAUNCHER_MUTEX) {
        if !show_running() {
            log("--open: the launcher runs but didn't take \"show\" over its pipe");
        }
        return;
    }
    if mutex_exists(SUPERVISOR_MUTEX) {
        start_unsupervised("--open");
        return;
    }
    let exe = std::env::current_exe().unwrap_or_default();
    match start_detached(&exe, "--detached --show", true) {
        Ok(_) => log("--open: the launcher wasn't running; started the supervisor, which opens it"),
        Err(e) => {
            log(&format!("--open: could not start the supervisor: {e}"));
            start_unsupervised("--open");
        }
    }
}

/// Sends "show" to the running launcher, letting it take the foreground (this process has the right from the Start
/// menu click). Retries for about 3 s: a launcher that is just starting holds its mutex before its pipe is up.
fn show_running() -> bool {
    for _ in 0..10 {
        if let Ok(mut pipe) = OpenOptions::new().write(true).open(LAUNCHER_PIPE) {
            if let Some(pid) = pipe_server_pid(&pipe) {
                let _ = unsafe { AllowSetForegroundWindow(pid) };
            }
            return pipe.write_all(b"show\n").is_ok();
        }
        sleep(Duration::from_millis(300));
    }
    false
}

/// Crashes this close together mean restarting won't help (a broken build or settings): stop and say so once.
const GIVE_UP_AFTER: usize = 10;
const GIVE_UP_WINDOW: Duration = Duration::from_secs(10 * 60);

#[derive(Debug, PartialEq)]
enum Next {
    Restart(Duration),
    GiveUp,
}

/// Records a crash at `now` and decides what follows: a restart after a delay that grows with the crashes of the last
/// two minutes (none, 2 s, 10 s, then 60 s), or giving up after `GIVE_UP_AFTER` within `GIVE_UP_WINDOW`. With the
/// delays, a launcher that crashes right after every start reaches that in about 7 minutes; occasional crashes never do.
fn after_crash(crashes: &mut Vec<Instant>, now: Instant) -> Next {
    crashes.retain(|at| now.duration_since(*at) < GIVE_UP_WINDOW);
    crashes.push(now);
    if crashes.len() >= GIVE_UP_AFTER {
        return Next::GiveUp;
    }
    let recent = crashes.iter().filter(|at| now.duration_since(**at) < Duration::from_secs(120)).count();
    Next::Restart(Duration::from_secs(match recent {
        1 => 0,
        2 => 2,
        3 => 10,
        _ => 60,
    }))
}

/// The one notice when the supervisor gives up. It blocks until dismissed; the supervisor exits after it.
fn give_up_notice() {
    let text = HSTRING::from(format!(
        "GlazeLauncher crashed {GIVE_UP_AFTER} times in {} minutes, so GlazeSupervisor stopped restarting it.\n\n\
         To start it again: open GlazeLauncher from the Start menu, or restart GlazeWM (exit it and start it again; \
         reloading its config doesn't start the launcher).\n\n\
         Details: launcher.log and supervisor.log in %LOCALAPPDATA%\\GlazeLauncher.",
        GIVE_UP_WINDOW.as_secs() / 60
    ));
    unsafe {
        MessageBoxW(None, &text, w!("GlazeLauncher stopped"), MB_OK | MB_ICONWARNING | MB_SETFOREGROUND | MB_TOPMOST);
    }
}

/// Waits for the launcher to exit, checking for a hang every 2 s. Returns its exit code.
fn watch(process: &PROCESS_INFORMATION) -> u32 {
    let mut hung_checks = 0;
    loop {
        if unsafe { WaitForSingleObject(process.hProcess, CHECK_INTERVAL_MS) } == WAIT_OBJECT_0 {
            let mut code = 1u32;
            let _ = unsafe { GetExitCodeProcess(process.hProcess, &mut code) };
            return code;
        }

        if has_hung_window(process.dwProcessId) {
            hung_checks += 1;
            log(&format!("launcher not responding ({hung_checks}/{HUNG_CHECKS_BEFORE_KILL})"));
            if hung_checks >= HUNG_CHECKS_BEFORE_KILL {
                log("ending the hung launcher");
                let _ = unsafe { TerminateProcess(process.hProcess, KILLED_HUNG_EXIT_CODE) };
                let _ = unsafe { WaitForSingleObject(process.hProcess, 5000) };
                return KILLED_HUNG_EXIT_CODE;
            }
        } else {
            hung_checks = 0;
        }
    }
}

/// Whether the launcher's main window is "not responding" in Windows' sense, even while hidden.
fn has_hung_window(pid: u32) -> bool {
    struct Search {
        pid: u32,
        hung: bool,
    }

    unsafe extern "system" fn visit(hwnd: HWND, lparam: LPARAM) -> BOOL {
        let search = unsafe { &mut *(lparam.0 as *mut Search) };
        let mut owner = 0u32;
        unsafe { GetWindowThreadProcessId(hwnd, Some(&mut owner)) };
        if owner != search.pid {
            return BOOL(1);
        }
        // Windows can mark an unrelated IME window on a background thread hung while the UI is responsive.
        // Match the fixed title in MainWindow.xaml. Reading another process's caption does not send it a message.
        let mut caption = [0u16; 64];
        let length = unsafe { GetWindowTextW(hwnd, &mut caption) } as usize;
        let is_main_window = "GlazeLauncher".encode_utf16().eq(caption[..length].iter().copied());
        if is_main_window && unsafe { IsHungAppWindow(hwnd) }.as_bool() {
            search.hung = true;
            return BOOL(0); // stop
        }
        BOOL(1)
    }

    let mut search = Search { pid, hung: false };
    let _ = unsafe { EnumWindows(Some(visit), LPARAM(&mut search as *mut Search as isize)) };
    search.hung
}

/// What `replace_unsupervised` found.
#[derive(Debug, PartialEq)]
enum Replaced {
    /// No launcher at all (or none it could identify).
    Nothing,
    /// At least one launcher from the supervisor's folder, now gone.
    Ours,
    /// Only launchers from elsewhere (a dev build), left running.
    OnlyOthers,
}

/// Asks any launcher already running from `launcher`'s path to quit (over its pipe), and ends it if it hasn't after
/// 5 s. Launchers from other folders are left alone.
fn replace_unsupervised(launcher: &Path) -> Replaced {
    let (ours, others) = running_launchers(launcher);
    for (pid, path) in &others {
        log(&format!("a launcher from {} (pid {pid}) is running; leaving it alone", path.display()));
    }
    if ours.is_empty() {
        return if others.is_empty() { Replaced::Nothing } else { Replaced::OnlyOthers };
    }
    log(&format!("replacing {} running launcher(s) with a supervised one", ours.len()));

    if let Ok(mut pipe) = OpenOptions::new().write(true).open(LAUNCHER_PIPE) {
        // Only our launcher gets "quit": the pipe's server may be one from another folder.
        let server = pipe_server_pid(&pipe);
        if server.is_some_and(|pid| ours.contains(&pid)) || (server.is_none() && others.is_empty()) {
            let _ = pipe.write_all(b"quit\n");
        }
    }
    for pid in ours {
        let access = PROCESS_SYNCHRONIZE | PROCESS_TERMINATE | PROCESS_QUERY_LIMITED_INFORMATION;
        let Ok(handle) = (unsafe { OpenProcess(access, false, pid) }) else { continue };
        if unsafe { WaitForSingleObject(handle, 5000) } != WAIT_OBJECT_0 {
            log(&format!("launcher {pid} didn't quit; ending it"));
            let _ = unsafe { TerminateProcess(handle, 1) };
            let _ = unsafe { WaitForSingleObject(handle, 5000) };
        }
        let _ = unsafe { CloseHandle(handle) };
    }
    Replaced::Ours
}

/// Waits until no launcher from another folder runs, so the supervised one can start without ending a dev build.
fn wait_for_others(launcher: &Path) {
    loop {
        let (_, others) = running_launchers(launcher);
        let Some((pid, _)) = others.first() else { return };
        let Ok(handle) = (unsafe { OpenProcess(PROCESS_SYNCHRONIZE, false, *pid) }) else {
            sleep(Duration::from_secs(5));
            continue;
        };
        log(&format!("waiting for launcher {pid} to exit before starting a supervised one"));
        unsafe {
            WaitForSingleObject(handle, INFINITE);
            let _ = CloseHandle(handle);
        }
    }
}

/// The running `GlazeLauncher.exe` processes: those started from `launcher`'s path (pids), and the others (pid and
/// path). A process whose path can't be read counts as ours, as matching by name did before.
fn running_launchers(launcher: &Path) -> (Vec<u32>, Vec<(u32, PathBuf)>) {
    let (mut ours, mut others) = (Vec::new(), Vec::new());
    for pid in find_processes(LAUNCHER_EXE) {
        match process_path(pid) {
            Some(path) if !same_file(&path, launcher) => others.push((pid, path)),
            _ => ours.push(pid),
        }
    }
    (ours, others)
}

/// The full path of a process's exe.
fn process_path(pid: u32) -> Option<PathBuf> {
    let handle = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) }.ok()?;
    let mut buffer = [0u16; 1024];
    let mut len = buffer.len() as u32;
    let ok = unsafe { QueryFullProcessImageNameW(handle, PROCESS_NAME_WIN32, PWSTR(buffer.as_mut_ptr()), &mut len) };
    let _ = unsafe { CloseHandle(handle) };
    ok.ok()?;
    Some(PathBuf::from(String::from_utf16_lossy(&buffer[..len as usize])))
}

/// The process serving the named pipe this client handle is connected to.
fn pipe_server_pid(pipe: &std::fs::File) -> Option<u32> {
    use std::os::windows::io::AsRawHandle;
    let mut pid = 0u32;
    unsafe { GetNamedPipeServerProcessId(HANDLE(pipe.as_raw_handle()), &mut pid) }.ok()?;
    Some(pid)
}

/// Whether two paths name the same file: resolved when both exist, otherwise compared as text (Windows paths ignore
/// case, `/` is `\`, and a `\\?\` prefix doesn't matter).
fn same_file(a: &Path, b: &Path) -> bool {
    if let (Ok(a), Ok(b)) = (std::fs::canonicalize(a), std::fs::canonicalize(b)) {
        return normalized(&a) == normalized(&b);
    }
    normalized(a) == normalized(b)
}

fn normalized(path: &Path) -> String {
    let text = path.to_string_lossy().replace('/', "\\").to_lowercase();
    text.strip_prefix(r"\\?\").map(str::to_owned).unwrap_or(text)
}

fn find_processes(exe_name: &str) -> Vec<u32> {
    let mut pids = Vec::new();
    let Ok(snapshot) = (unsafe { CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) }) else { return pids };
    let mut entry = PROCESSENTRY32W { dwSize: size_of::<PROCESSENTRY32W>() as u32, ..Default::default() };
    let mut ok = unsafe { Process32FirstW(snapshot, &mut entry) }.is_ok();
    while ok {
        let len = entry.szExeFile.iter().position(|&c| c == 0).unwrap_or(entry.szExeFile.len());
        if String::from_utf16_lossy(&entry.szExeFile[..len]).eq_ignore_ascii_case(exe_name) {
            pids.push(entry.th32ProcessID);
        }
        ok = unsafe { Process32NextW(snapshot, &mut entry) }.is_ok();
    }
    let _ = unsafe { CloseHandle(snapshot) };
    pids
}

/// Starts `exe` with `args` and no inherited handles. With `close`, the handles are closed and a
/// zeroed PROCESS_INFORMATION is returned.
fn start_detached(exe: &Path, args: &str, close: bool) -> windows::core::Result<PROCESS_INFORMATION> {
    let exe_w = HSTRING::from(exe.as_os_str());
    let mut command_line: Vec<u16> = format!("\"{}\" {args}", exe.display()).encode_utf16().chain([0]).collect();
    let directory = exe.parent().map(|dir| HSTRING::from(dir.as_os_str()));
    let startup = STARTUPINFOW { cb: size_of::<STARTUPINFOW>() as u32, ..Default::default() };
    let mut process = PROCESS_INFORMATION::default();
    unsafe {
        CreateProcessW(
            &exe_w,
            Some(PWSTR(command_line.as_mut_ptr())),
            None,
            None,
            false,
            DETACHED_PROCESS | CREATE_NO_WINDOW,
            None,
            directory.as_ref().map_or(PCWSTR::null(), |dir| PCWSTR(dir.as_ptr())),
            &startup,
            &mut process,
        )?;
    }
    if close {
        unsafe {
            let _ = CloseHandle(process.hProcess);
            let _ = CloseHandle(process.hThread);
        }
        return Ok(PROCESS_INFORMATION::default());
    }
    Ok(process)
}

fn log_path() -> Option<PathBuf> {
    std::env::var_os("LOCALAPPDATA").map(|dir| PathBuf::from(dir).join("GlazeLauncher").join("supervisor.log"))
}

fn trim_log() {
    if let Some(path) = log_path()
        && std::fs::metadata(&path).is_ok_and(|meta| meta.len() > 256 * 1024)
    {
        let _ = std::fs::remove_file(path);
    }
}

fn log(message: &str) {
    let Some(path) = log_path() else { return };
    if let Some(dir) = path.parent() {
        let _ = std::fs::create_dir_all(dir);
    }
    if let Ok(mut file) = OpenOptions::new().create(true).append(true).open(path) {
        let _ = writeln!(file, "{} {message}", local_time());
    }
}

/// "yyyy-MM-dd HH:mm:ss" in local time, without pulling in a date crate.
fn local_time() -> String {
    let t = unsafe { GetLocalTime() };
    format!("{:04}-{:02}-{:02} {:02}:{:02}:{:02}", t.wYear, t.wMonth, t.wDay, t.wHour, t.wMinute, t.wSecond)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn occasional_crashes_restart_with_a_growing_delay() {
        let t0 = Instant::now();
        let mut crashes = Vec::new();
        let at = |s: u64| t0 + Duration::from_secs(s);
        assert_eq!(after_crash(&mut crashes, at(0)), Next::Restart(Duration::ZERO));
        assert_eq!(after_crash(&mut crashes, at(5)), Next::Restart(Duration::from_secs(2)));
        assert_eq!(after_crash(&mut crashes, at(12)), Next::Restart(Duration::from_secs(10)));
        assert_eq!(after_crash(&mut crashes, at(27)), Next::Restart(Duration::from_secs(60)));
        // Calm again: one crash an hour later restarts at once.
        assert_eq!(after_crash(&mut crashes, at(3600)), Next::Restart(Duration::ZERO));
    }

    #[test]
    fn a_crash_loop_gives_up_once_ten_fall_within_ten_minutes() {
        let t0 = Instant::now();
        let mut crashes = Vec::new();
        // Crashing 5 s after every start, with the supervisor's delays in between.
        let mut now = t0;
        let mut restarts = 0;
        while let Next::Restart(delay) = after_crash(&mut crashes, now) {
            restarts += 1;
            now += delay + Duration::from_secs(5);
        }
        assert_eq!(restarts, GIVE_UP_AFTER - 1);
        assert!(now.duration_since(t0) < GIVE_UP_WINDOW, "gave up after {:?}", now.duration_since(t0));

        // One crash every two minutes never gets there.
        let mut crashes = Vec::new();
        for k in 0..60 {
            assert!(matches!(after_crash(&mut crashes, t0 + Duration::from_secs(120 * k)), Next::Restart(_)), "crash {k}");
        }
    }

    #[test]
    fn launcher_paths_match_whole_paths_in_any_case() {
        let ours = Path::new(r"C:\Users\Someone\.glzr\launcher\GlazeLauncher.exe");
        assert!(same_file(ours, Path::new(r"c:\users\someone\.GLZR\launcher\glazelauncher.EXE")));
        assert!(same_file(ours, Path::new(r"\\?\C:\Users\Someone\.glzr\launcher\GlazeLauncher.exe")));
        assert!(same_file(ours, Path::new("C:/Users/Someone/.glzr/launcher/GlazeLauncher.exe")));
        assert!(!same_file(ours, Path::new(r"C:\src\launcher\bin\Release\GlazeLauncher.exe")), "a dev build elsewhere");
    }

    #[test]
    fn an_existing_file_matches_itself_through_another_spelling() {
        let exe = std::env::current_exe().unwrap();
        let upper = PathBuf::from(exe.to_string_lossy().to_uppercase());
        assert!(same_file(&exe, &upper));
    }

    #[test]
    fn only_a_first_argument_takes_the_short_paths() {
        let args = |list: &[&str]| list.iter().map(|s| s.to_string()).collect::<Vec<_>>();
        assert!(is_first(&args(&["--ensure"]), ENSURE_FLAG));
        assert!(!is_first(&args(&[]), ENSURE_FLAG));
        assert!(!is_first(&args(&["--detached"]), ENSURE_FLAG), "the supervisor's own relaunch");
        assert!(!is_first(&args(&["--detached", "--ensure"]), ENSURE_FLAG));
        assert!(!is_first(&args(&["--Ensure"]), ENSURE_FLAG));
        assert!(is_first(&args(&["--open"]), OPEN_FLAG));
        assert!(!is_first(&args(&["--detached", "--show"]), OPEN_FLAG), "the supervisor --open started");
        assert!(!is_first(&args(&["--open"]), ENSURE_FLAG));
    }

    #[test]
    fn only_restarts_after_a_crash_or_a_hang_tell_the_launcher() {
        assert_eq!(launcher_args(Start::First { show: false }), "--detached --supervised");
        assert_eq!(launcher_args(Start::First { show: true }), "--detached --supervised --show");
        assert_eq!(launcher_args(Start::after_exit(0xE0434352)), "--detached --supervised --restarted");
        assert_eq!(launcher_args(Start::after_exit(1)), "--detached --supervised --restarted", "killed");
        assert_eq!(launcher_args(Start::after_exit(KILLED_HUNG_EXIT_CODE)), "--detached --supervised --restarted=hung");
        // Another launcher was running (exit code 3): a restart keeps its notice, a first start no longer opens.
        assert_eq!(Start::AfterCrash.after_replacement(), Start::AfterCrash);
        assert_eq!(Start::AfterHang.after_replacement(), Start::AfterHang);
        assert_eq!(Start::First { show: true }.after_replacement(), Start::First { show: false });
    }
}
