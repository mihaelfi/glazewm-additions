//! The named pipe `\\.\pipe\GlazeIndex`. One request line per connection, one JSON reply, then the server closes it.
//! The requests are in `api.rs` and docs/indexer.md.
//!
//! One process owns the name: GlazeIndex claims it (creates its first instance with FILE_FLAG_FIRST_PIPE_INSTANCE)
//! before it loads or walks anything, and doesn't start when another process already serves it. While it runs, a
//! listening instance always exists (the next one is created before a connected one is handed off), so the name can't
//! be taken over between connections. Only SYSTEM and the user GlazeIndex runs as may connect; remote clients are
//! refused.

use std::ptr::null_mut;

use crate::win::{self, Handle, OwnedHandle, Sddl};

pub const NAME: &str = r"\\.\pipe\GlazeIndex";
const MAX_REQUEST: usize = 64 * 1024;

/// The pipe's ACL: SYSTEM and the user it runs as.
pub fn user_sddl() -> Option<String> {
    win::current_user_sid().map(|sid| format!("D:P(A;;GA;;;SY)(A;;GA;;;{sid})"))
}

/// The claimed pipe name and its first, still unconnected instance.
pub struct Listener {
    name: Vec<u16>,
    descriptor: Sddl,
    first: OwnedHandle,
}

pub enum ClaimError {
    /// Another process serves the name (or it exists with an ACL that keeps this user out).
    Taken,
    Failed(String),
}

impl std::fmt::Display for ClaimError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            ClaimError::Taken => write!(f, "another process already serves the pipe"),
            ClaimError::Failed(e) => write!(f, "{e}"),
        }
    }
}

/// Claims `name` for this process.
pub fn claim(name: &str, sddl: &str) -> Result<Listener, ClaimError> {
    let descriptor = Sddl::new(sddl).ok_or_else(|| ClaimError::Failed(format!("bad pipe security descriptor (error {})", win::last_error())))?;
    let name = win::wide(name);
    match create(&name, &descriptor, true) {
        Ok(first) => Ok(Listener { name, descriptor, first }),
        Err(win::ERROR_ACCESS_DENIED | win::ERROR_PIPE_BUSY) => Err(ClaimError::Taken),
        Err(e) => Err(ClaimError::Failed(format!("can't create the pipe (error {e})"))),
    }
}

fn create(name: &[u16], descriptor: &Sddl, first: bool) -> Result<OwnedHandle, u32> {
    let attributes = descriptor.attributes();
    let mode = win::PIPE_ACCESS_DUPLEX | if first { win::FILE_FLAG_FIRST_PIPE_INSTANCE } else { 0 };
    // SAFETY: `name` is NUL-terminated and `attributes` points to the live descriptor in `descriptor`.
    let handle = unsafe {
        win::CreateNamedPipeW(name.as_ptr(), mode, win::PIPE_REJECT_REMOTE_CLIENTS, win::PIPE_UNLIMITED_INSTANCES,
            64 * 1024, 64 * 1024, 0, &attributes)
    };
    if handle == win::INVALID_HANDLE { Err(win::last_error()) } else { Ok(OwnedHandle(handle)) }
}

/// Answers connections forever, each on its own thread: `answer(request line, pipe handle)` returns the reply.
pub fn serve(listener: Listener, answer: impl Fn(&str, Handle) -> String + Send + Sync + 'static) {
    let answer = std::sync::Arc::new(answer);
    let Listener { name, descriptor, first } = listener;
    let mut listening = Some(first);
    loop {
        let pipe = match listening.take() {
            Some(p) => p,
            None => match create(&name, &descriptor, false) {
                Ok(p) => p,
                Err(e) => {
                    crate::log!("pipe: CreateNamedPipe failed (error {e}); retrying in 5 s");
                    std::thread::sleep(std::time::Duration::from_secs(5));
                    continue;
                }
            },
        };
        // SAFETY: `pipe` is an open pipe instance owned here. This file's pipe calls are synchronous (no OVERLAPPED) and
        // read or write live buffers of the length given.
        let connected = unsafe { win::ConnectNamedPipe(pipe.0, null_mut()) } != 0 || win::last_error() == win::ERROR_PIPE_CONNECTED;
        if !connected { continue; }
        // The next instance exists before this one is handed off, so the name never lapses.
        listening = create(&name, &descriptor, false).ok();
        let answer = answer.clone();
        let spawned = std::thread::Builder::new().name("pipe client".into()).spawn(move || reply(pipe, &*answer));
        if let Err(e) = spawned { crate::log!("pipe: can't start a client thread: {e}"); }
    }
}

fn reply(pipe: OwnedHandle, answer: &dyn Fn(&str, Handle) -> String) {
    let Some(request) = read_line(&pipe) else { return };
    let mut bytes = answer(&request, pipe.0).into_bytes();
    bytes.push(b'\n');
    let mut written_total = 0usize;
    while written_total < bytes.len() {
        let mut written = 0u32;
        let chunk = &bytes[written_total..];
        // SAFETY: see `serve`; at most `chunk.len()` bytes are read from `chunk`.
        let ok = unsafe { win::WriteFile(pipe.0, chunk.as_ptr(), chunk.len().min(1 << 20) as u32, &mut written, null_mut()) };
        if ok == 0 || written == 0 { break; }
        written_total += written as usize;
    }
    // Wait until the client has read everything, then close (dropping `pipe`). Closing rather than
    // DisconnectNamedPipe gives the client a normal end of data (broken pipe) instead of "not connected".
    // SAFETY: see `serve`.
    unsafe { win::FlushFileBuffers(pipe.0) };
}

fn read_line(pipe: &OwnedHandle) -> Option<String> {
    let mut data = Vec::new();
    let mut buffer = [0u8; 4096];
    while data.len() < MAX_REQUEST {
        let mut read = 0u32;
        // SAFETY: see `serve`; at most `buffer.len()` bytes are written to `buffer`.
        let ok = unsafe { win::ReadFile(pipe.0, buffer.as_mut_ptr(), buffer.len() as u32, &mut read, null_mut()) };
        if ok == 0 || read == 0 { break; }
        data.extend_from_slice(&buffer[..read as usize]);
        if data.contains(&b'\n') { break; }
    }
    let end = data.iter().position(|&b| b == b'\n').unwrap_or(data.len());
    let line = String::from_utf8_lossy(&data[..end]).trim_end_matches('\r').to_owned();
    (!line.is_empty()).then_some(line)
}

/// Sends one request line to the pipe `name` and returns the reply.
pub fn ask(name: &str, request: &str) -> std::io::Result<String> {
    use std::io::{Read, Write};
    let mut pipe = std::fs::OpenOptions::new().read(true).write(true).open(name)?;
    pipe.write_all(format!("{request}\n").as_bytes())?;
    let mut reply = Vec::new();
    let mut buffer = [0u8; 64 * 1024];
    loop {
        match pipe.read(&mut buffer) {
            Ok(0) => break,
            Ok(n) => reply.extend_from_slice(&buffer[..n]),
            // Older servers end the connection with "not connected" (233) instead of a broken pipe.
            Err(e) if e.raw_os_error() == Some(233) || e.kind() == std::io::ErrorKind::BrokenPipe => break,
            Err(e) => return Err(e),
        }
    }
    Ok(String::from_utf8_lossy(&reply).into_owned())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn test_name(what: &str) -> String {
        format!(r"\\.\pipe\GlazeIndex.test-{}-{what}", std::process::id())
    }

    #[test]
    fn only_one_process_claims_the_name() {
        let name = test_name("claim");
        let sddl = user_sddl().unwrap();
        let first = claim(&name, &sddl).ok().expect("first claim");
        assert!(matches!(claim(&name, &sddl), Err(ClaimError::Taken)));
        drop(first);
        assert!(claim(&name, &sddl).is_ok(), "free again once the owner is gone");
    }

    #[test]
    fn only_system_and_this_user_may_open_the_pipe() {
        let name = test_name("acl");
        let listener = claim(&name, &user_sddl().unwrap()).ok().unwrap();
        let sid = win::current_user_sid().unwrap();
        // Protected (P: nothing inherited), full access for SYSTEM and this user, nobody else.
        assert_eq!(win::dacl_text(listener.first.0).as_deref(), Some(format!("D:P(A;;FA;;;SY)(A;;FA;;;{sid})").as_str()));
    }

    #[test]
    fn serves_many_requests_and_keeps_the_name() {
        let name = test_name("serve");
        let sddl = user_sddl().unwrap();
        let listener = claim(&name, &sddl).ok().unwrap();
        std::thread::spawn(move || serve(listener, |request, _| format!("echo {request}")));
        for k in 0..20 {
            assert_eq!(ask(&name, &format!("ping {k}")).unwrap(), format!("echo ping {k}\n"));
            assert!(matches!(claim(&name, &sddl), Err(ClaimError::Taken)), "taken between connections ({k})");
        }
    }
}
