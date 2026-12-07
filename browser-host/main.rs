#![cfg_attr(windows, windows_subsystem = "windows")]
//! GlazeBrowserHost: the browser extension's native messaging host (docs/plugins.md, "Browser extension relay").
//!
//! Chrome and Edge start `GlazeBrowserHost.exe chrome-extension://<id>/ --parent-window=0` for the extension. It only
//! relays between the browser (stdin/stdout, each message a 4-byte little-endian length and UTF-8 JSON) and the
//! launcher's plugin pipe (one JSON message per line); the extension itself is the plugin. It lives as long as the
//! browser keeps the port open and connects to the pipe (again) whenever it can: `$/bridge/connected` tells the extension
//! to send `initialize`, `$/bridge/disconnected` that the launcher went away. No window, no settings, no log file
//! (errors go to stderr, which the browser keeps in its own log).
//!
//! It is a separate small exe, not the launcher, so a browser holding the port open never locks the launcher's files:
//! the launcher copies it to `%LOCALAPPDATA%\GlazeLauncher\browser-host\` and the host manifest points there.

use std::{
    io::{self, Read, Write},
    sync::{
        Arc, Mutex, MutexGuard,
        atomic::{AtomicBool, Ordering},
    },
    thread,
    time::Duration,
};

const PLUGIN_PIPE: &str = r"\\.\pipe\GlazeLauncher.Plugins";
const CONNECTED_METHOD: &str = "$/bridge/connected";
const DISCONNECTED_METHOD: &str = "$/bridge/disconnected";
/// Chrome refuses a message to the extension larger than 1 MB.
const MAX_TO_BROWSER: usize = 1024 * 1024;
/// The largest message accepted from the extension (the plugin pipe's own limit, `PluginParser.MaxMessageBytes`).
const MAX_FROM_BROWSER: usize = 8 * 1024 * 1024;
const FIRST_RETRY: Duration = Duration::from_secs(1);
const LAST_RETRY: Duration = Duration::from_secs(30);
/// How long one connection attempt waits for the launcher's pipe.
const CONNECT_WAIT_MS: u32 = 1000;

fn main() {
    let browser = win::browser_process();
    let info = BridgeInfo { browser_pid: browser.as_ref().map(|b| b.0), browser_exe: browser.and_then(|b| b.1) };
    let result = relay(io::stdin().lock(), io::stdout(), || win::connect(PLUGIN_PIPE, CONNECT_WAIT_MS), thread::sleep, &info);
    // The pipe side may still be waiting on the launcher; ending the process ends it.
    std::process::exit(match result {
        Ok(()) => 0,
        Err(e) => {
            eprintln!("GlazeBrowserHost: {e}");
            1
        }
    });
}

/// Sent with `$/bridge/connected`: the browser's process, so the extension can name it, and its exe for the plugin's icon.
#[derive(Default)]
struct BridgeInfo {
    browser_pid: Option<u32>,
    browser_exe: Option<String>,
}

impl BridgeInfo {
    fn connected_message(&self) -> Vec<u8> {
        let mut params = Vec::new();
        if let Some(pid) = self.browser_pid {
            params.push(format!("\"browserPid\":{pid}"));
        }
        if let Some(exe) = &self.browser_exe {
            params.push(format!("\"browserExe\":{}", json_string(exe)));
        }
        control_message(CONNECTED_METHOD, Some(&format!("{{{}}}", params.join(","))))
    }
}

fn control_message(method: &str, params: Option<&str>) -> Vec<u8> {
    let params = params.map(|p| format!(",\"params\":{p}")).unwrap_or_default();
    format!("{{\"jsonrpc\":\"2.0\",\"method\":{}{params}}}", json_string(method)).into_bytes()
}

fn json_string(text: &str) -> String {
    let mut out = String::with_capacity(text.len() + 2);
    out.push('"');
    for c in text.chars() {
        match c {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            c if (c as u32) < 0x20 => out.push_str(&format!("\\u{:04x}", c as u32)),
            c => out.push(c),
        }
    }
    out.push('"');
    out
}

/// The launcher's end of one pipe connection: lines come in on the reader, go out on the writer.
type Connection = (Box<dyn Read + Send>, Box<dyn Write + Send>);
type SharedWriter = Arc<Mutex<Option<Box<dyn Write + Send>>>>;

fn lock<T>(mutex: &Mutex<T>) -> MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(|poisoned| poisoned.into_inner())
}

/// The relay. Messages from the browser go to the pipe while connected (and are dropped otherwise: the extension waits for
/// `$/bridge/connected`); lines from the pipe go to the browser on a thread of their own. Returns when the browser closes
/// the port (end of stdin), or with an error for a message larger than the browser may send.
fn relay<R, W, C, S>(mut from_browser: R, to_browser: W, connect: C, sleep: S, info: &BridgeInfo) -> io::Result<()>
where
    R: Read,
    W: Write + Send + 'static,
    C: FnMut() -> io::Result<Connection> + Send + 'static,
    S: Fn(Duration) + Send + 'static,
{
    let pipe: SharedWriter = Arc::new(Mutex::new(None));
    let stop = Arc::new(AtomicBool::new(false));
    {
        let (pipe, stop, connected) = (pipe.clone(), stop.clone(), info.connected_message());
        thread::spawn(move || pipe_loop(to_browser, connect, sleep, pipe, stop, connected));
    }
    let result = (|| {
        while let Some(message) = read_native(&mut from_browser)? {
            if let Some(writer) = lock(&pipe).as_mut() {
                // A launcher that just went away: the pipe side notices too and reconnects.
                let _ = writer.write_all(&to_line(&message)).and_then(|()| writer.flush());
            }
        }
        Ok(())
    })();
    stop.store(true, Ordering::SeqCst);
    result
}

/// Pipe → browser: connect, relay lines until the launcher goes, tell the extension, then try again. Connection attempts
/// back off from 1 s to 30 s while the launcher isn't there. Ends when the relay stops or the browser can't be written to.
fn pipe_loop<W: Write, C, S>(mut to_browser: W, mut connect: C, sleep: S, pipe: SharedWriter, stop: Arc<AtomicBool>, connected: Vec<u8>)
where
    C: FnMut() -> io::Result<Connection>,
    S: Fn(Duration),
{
    let mut retry = FIRST_RETRY;
    while !stop.load(Ordering::SeqCst) {
        let (reader, writer) = match connect() {
            Ok(connection) => connection,
            Err(_) => {
                sleep(retry);
                retry = (retry * 2).min(LAST_RETRY);
                continue;
            }
        };
        retry = FIRST_RETRY;
        *lock(&pipe) = Some(writer);
        let mut lines = LineReader::new(reader, MAX_FROM_BROWSER);
        let mut browser_open = send_to_browser(&mut to_browser, &connected);
        while browser_open {
            match lines.next_line() {
                Ok(Some(line)) if !line.is_empty() => browser_open = send_to_browser(&mut to_browser, &line),
                Ok(Some(_)) => {}
                Ok(None) | Err(_) => break,
            }
        }
        *lock(&pipe) = None;
        drop(lines);
        if !browser_open || stop.load(Ordering::SeqCst) || !send_to_browser(&mut to_browser, &control_message(DISCONNECTED_METHOD, None)) {
            return;
        }
        sleep(FIRST_RETRY);
    }
}

/// Writes one native message; false when the browser's side is gone. A message too large for the browser is dropped.
fn send_to_browser(to_browser: &mut impl Write, json: &[u8]) -> bool {
    if json.len() > MAX_TO_BROWSER {
        eprintln!("GlazeBrowserHost: a {}-byte message is too large for the browser; dropped", json.len());
        return true;
    }
    let header = (json.len() as u32).to_le_bytes();
    to_browser.write_all(&header).and_then(|()| to_browser.write_all(json)).and_then(|()| to_browser.flush()).is_ok()
}

/// One native message, or None at the end of the stream. A length above `MAX_FROM_BROWSER` is an error.
fn read_native(stream: &mut impl Read) -> io::Result<Option<Vec<u8>>> {
    let mut header = [0u8; 4];
    if !read_exact_or_end(stream, &mut header)? {
        return Ok(None);
    }
    let length = i32::from_le_bytes(header);
    if length < 0 || length as usize > MAX_FROM_BROWSER {
        return Err(io::Error::new(io::ErrorKind::InvalidData, format!("a native message of {length} bytes")));
    }
    let mut body = vec![0u8; length as usize];
    Ok(if read_exact_or_end(stream, &mut body)? { Some(body) } else { None })
}

fn read_exact_or_end(stream: &mut impl Read, buffer: &mut [u8]) -> io::Result<bool> {
    let mut read = 0;
    while read < buffer.len() {
        match stream.read(&mut buffer[read..]) {
            Ok(0) => return Ok(false),
            Ok(n) => read += n,
            Err(e) if e.kind() == io::ErrorKind::Interrupted => {}
            Err(e) => return Err(e),
        }
    }
    Ok(true)
}

/// A JSON message as one pipe line. Raw line breaks can only be whitespace between JSON tokens (inside strings they are
/// escaped), so they become spaces.
fn to_line(json: &[u8]) -> Vec<u8> {
    let mut line: Vec<u8> = json.iter().map(|&b| if b == b'\n' || b == b'\r' { b' ' } else { b }).collect();
    line.push(b'\n');
    line
}

/// Reads newline-delimited messages (LF or CRLF); a line longer than the limit is skipped.
struct LineReader<R> {
    inner: R,
    buffer: Vec<u8>,
    start: usize,
    end: usize,
    line: Vec<u8>,
    skipping: bool,
    max_line: usize,
}

impl<R: Read> LineReader<R> {
    fn new(inner: R, max_line: usize) -> Self {
        Self { inner, buffer: vec![0; 64 * 1024], start: 0, end: 0, line: Vec::new(), skipping: false, max_line }
    }

    fn next_line(&mut self) -> io::Result<Option<Vec<u8>>> {
        loop {
            if let Some(at) = self.buffer[self.start..self.end].iter().position(|&b| b == b'\n') {
                let newline = self.start + at;
                if !self.skipping {
                    self.line.extend_from_slice(&self.buffer[self.start..newline]);
                }
                self.start = newline + 1;
                let skipped = std::mem::replace(&mut self.skipping, false);
                let mut line = std::mem::take(&mut self.line);
                if skipped {
                    continue;
                }
                if line.last() == Some(&b'\r') {
                    line.pop();
                }
                return Ok(Some(line));
            }
            if !self.skipping {
                self.line.extend_from_slice(&self.buffer[self.start..self.end]);
            }
            if self.line.len() > self.max_line {
                self.skipping = true;
                self.line.clear();
            }
            self.start = 0;
            self.end = 0;
            let n = loop {
                match self.inner.read(&mut self.buffer) {
                    Err(e) if e.kind() == io::ErrorKind::Interrupted => {}
                    other => break other?,
                }
            };
            if n == 0 {
                return Ok(None);
            }
            self.end = n;
        }
    }
}

/// The Windows side: the plugin pipe with overlapped I/O, and the browser's process.
mod win {
    use std::{
        io::{self, Read, Write},
        sync::Arc,
        thread,
        time::{Duration, Instant},
    };

    use windows::{
        Win32::{
            Foundation::{
                CloseHandle, ERROR_BROKEN_PIPE, ERROR_FILE_NOT_FOUND, ERROR_IO_PENDING, ERROR_PIPE_BUSY, ERROR_PIPE_NOT_CONNECTED,
                GENERIC_READ, GENERIC_WRITE, HANDLE, WIN32_ERROR,
            },
            Storage::FileSystem::{CreateFileW, FILE_FLAG_OVERLAPPED, FILE_SHARE_MODE, OPEN_EXISTING, ReadFile, WriteFile},
            System::{
                Diagnostics::ToolHelp::{CreateToolhelp32Snapshot, PROCESSENTRY32W, Process32FirstW, Process32NextW, TH32CS_SNAPPROCESS},
                IO::{GetOverlappedResult, OVERLAPPED},
                Pipes::WaitNamedPipeW,
                Threading::{CreateEventW, OpenProcess, PROCESS_NAME_WIN32, PROCESS_QUERY_LIMITED_INFORMATION, QueryFullProcessImageNameW},
            },
        },
        core::{HSTRING, PWSTR},
    };

    use super::Connection;

    fn os_error(e: windows::core::Error) -> io::Error {
        io::Error::from_raw_os_error(e.code().0 & 0xFFFF)
    }

    fn is(e: &windows::core::Error, code: WIN32_ERROR) -> bool {
        e.code() == code.to_hresult()
    }

    /// A handle closed when dropped (for a pipe: when the last half of the connection goes).
    struct Owned(HANDLE);
    unsafe impl Send for Owned {}
    unsafe impl Sync for Owned {}
    impl Drop for Owned {
        fn drop(&mut self) {
            unsafe {
                let _ = CloseHandle(self.0);
            }
        }
    }

    /// One half of a pipe connection opened for overlapped I/O, so a read waiting for the launcher never blocks a write
    /// from the browser (synchronous handles serialize all I/O on the handle).
    pub struct PipeHalf(Arc<Owned>);

    enum Op<'a> {
        Read(&'a mut [u8]),
        Write(&'a [u8]),
    }

    impl PipeHalf {
        /// Starts the operation and waits for it; the end of the connection reads as 0 bytes.
        fn io(&self, op: Op) -> io::Result<usize> {
            let wait = || -> windows::core::Result<usize> {
                let event = Owned(unsafe { CreateEventW(None, true, false, None) }?);
                let mut overlapped = OVERLAPPED { hEvent: event.0, ..Default::default() };
                let pipe = self.0.0;
                let started = unsafe {
                    match op {
                        Op::Read(buffer) => ReadFile(pipe, Some(buffer), None, Some(&mut overlapped)),
                        Op::Write(buffer) => WriteFile(pipe, Some(buffer), None, Some(&mut overlapped)),
                    }
                };
                if let Err(e) = started
                    && !is(&e, ERROR_IO_PENDING)
                {
                    return Err(e);
                }
                let mut transferred = 0u32;
                unsafe { GetOverlappedResult(pipe, &overlapped, &mut transferred, true) }?;
                Ok(transferred as usize)
            };
            wait().or_else(|e| if is(&e, ERROR_BROKEN_PIPE) || is(&e, ERROR_PIPE_NOT_CONNECTED) { Ok(0) } else { Err(os_error(e)) })
        }
    }

    impl Read for PipeHalf {
        fn read(&mut self, buffer: &mut [u8]) -> io::Result<usize> {
            self.io(Op::Read(buffer))
        }
    }

    impl Write for PipeHalf {
        fn write(&mut self, buffer: &[u8]) -> io::Result<usize> {
            match self.io(Op::Write(buffer))? {
                0 if !buffer.is_empty() => Err(io::ErrorKind::BrokenPipe.into()),
                n => Ok(n),
            }
        }

        fn flush(&mut self) -> io::Result<()> {
            Ok(())
        }
    }

    /// Opens the launcher's plugin pipe, waiting up to `wait_ms` for it to exist or for a free instance.
    pub fn connect(name: &str, wait_ms: u32) -> io::Result<Connection> {
        let wide = HSTRING::from(name);
        let deadline = Instant::now() + Duration::from_millis(wait_ms.into());
        loop {
            let opened = unsafe {
                CreateFileW(&wide, (GENERIC_READ | GENERIC_WRITE).0, FILE_SHARE_MODE(0), None, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, None)
            };
            let left = deadline.saturating_duration_since(Instant::now());
            match opened {
                Ok(handle) => {
                    let pipe = Arc::new(Owned(handle));
                    return Ok((Box::new(PipeHalf(pipe.clone())), Box::new(PipeHalf(pipe))));
                }
                Err(e) if left.is_zero() => return Err(os_error(e)),
                Err(e) if is(&e, ERROR_PIPE_BUSY) => {
                    let _ = unsafe { WaitNamedPipeW(&wide, left.as_millis() as u32) };
                }
                Err(e) if is(&e, ERROR_FILE_NOT_FOUND) => thread::sleep(left.min(Duration::from_millis(100))),
                Err(e) => return Err(os_error(e)),
            }
        }
    }

    /// The browser that started this host, and its exe: the parent process, or its parent when the browser went through
    /// `cmd.exe` (Chrome and Edge start native hosts that way on Windows).
    pub fn browser_process() -> Option<(u32, Option<String>)> {
        let processes = processes();
        let parent_of = |pid: u32| processes.iter().find(|p| p.0 == pid).map(|p| p.1).filter(|&parent| parent != 0);
        let mut browser = parent_of(std::process::id())?;
        if processes.iter().any(|p| p.0 == browser && p.2.eq_ignore_ascii_case("cmd.exe")) {
            browser = parent_of(browser)?;
        }
        Some((browser, exe_of(browser)))
    }

    /// Every process as (id, parent id, exe name).
    fn processes() -> Vec<(u32, u32, String)> {
        let mut list = Vec::new();
        unsafe {
            let Ok(snapshot) = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) else { return list };
            let snapshot = Owned(snapshot);
            let mut entry = PROCESSENTRY32W { dwSize: size_of::<PROCESSENTRY32W>() as u32, ..Default::default() };
            let mut ok = Process32FirstW(snapshot.0, &mut entry).is_ok();
            while ok {
                let len = entry.szExeFile.iter().position(|&c| c == 0).unwrap_or(entry.szExeFile.len());
                list.push((entry.th32ProcessID, entry.th32ParentProcessID, String::from_utf16_lossy(&entry.szExeFile[..len])));
                ok = Process32NextW(snapshot.0, &mut entry).is_ok();
            }
        }
        list
    }

    fn exe_of(pid: u32) -> Option<String> {
        unsafe {
            let process = Owned(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid).ok()?);
            let mut buffer = [0u16; 1024];
            let mut size = buffer.len() as u32;
            QueryFullProcessImageNameW(process.0, PROCESS_NAME_WIN32, PWSTR(buffer.as_mut_ptr()), &mut size).ok()?;
            Some(String::from_utf16_lossy(&buffer[..size as usize]))
        }
    }

    #[cfg(test)]
    mod tests {
        use std::{
            io::{Read, Write},
            sync::mpsc,
            thread,
            time::Duration,
        };

        use windows::{
            Win32::{
                Storage::FileSystem::{PIPE_ACCESS_DUPLEX, ReadFile, WriteFile},
                System::Pipes::{ConnectNamedPipe, CreateNamedPipeW, PIPE_READMODE_BYTE, PIPE_TYPE_BYTE, PIPE_WAIT},
            },
            core::HSTRING,
        };

        use super::{Owned, connect};

        /// The reason for overlapped I/O: a read waiting on the launcher must not hold up a write from the browser.
        #[test]
        fn a_waiting_read_does_not_block_a_write() {
            let name = format!(r"\\.\pipe\GlazeBrowserHost.test.{}", std::process::id());
            let server = Owned(unsafe {
                CreateNamedPipeW(&HSTRING::from(&name), PIPE_ACCESS_DUPLEX, PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT, 1, 65536, 65536, 0, None)
            });
            assert!(!server.0.is_invalid());
            let (mut reader, mut writer) = connect(&name, 1000).expect("connects");
            let _ = unsafe { ConnectNamedPipe(server.0, None) };

            let (done, read) = mpsc::channel();
            thread::spawn(move || {
                let mut buffer = [0u8; 16];
                let n = reader.read(&mut buffer).unwrap();
                done.send(buffer[..n].to_vec()).unwrap();
            });
            thread::sleep(Duration::from_millis(100)); // the read is now waiting
            let (wrote, written) = mpsc::channel();
            thread::spawn(move || wrote.send(writer.write_all(b"hello\n").is_ok()).unwrap());
            assert!(written.recv_timeout(Duration::from_secs(5)).expect("the write isn't held up by the read"));

            let mut buffer = [0u8; 16];
            let mut n = 0u32;
            unsafe { ReadFile(server.0, Some(&mut buffer), Some(&mut n), None) }.unwrap();
            assert_eq!(&buffer[..n as usize], b"hello\n");
            unsafe { WriteFile(server.0, Some(b"x\n"), None, None) }.unwrap();
            assert_eq!(read.recv_timeout(Duration::from_secs(5)).unwrap(), b"x\n");
        }
    }
}

#[cfg(test)]
mod tests {
    use std::{
        io::{self, Read, Write},
        sync::{Arc, Mutex, mpsc},
        thread,
        time::Duration,
    };

    use super::*;

    fn write_native(stream: &mut impl Write, json: &str) {
        stream.write_all(&(json.len() as u32).to_le_bytes()).unwrap();
        stream.write_all(json.as_bytes()).unwrap();
        stream.flush().unwrap();
    }

    fn read_text(stream: &mut impl Read) -> String {
        String::from_utf8(read_native(stream).unwrap().expect("a message")).unwrap()
    }

    /// Runs the relay on a thread; the receiver gets its result.
    fn start<C>(
        from_browser: io::PipeReader, to_browser: io::PipeWriter, connect: C, waits: Arc<Mutex<Vec<Duration>>>, pid: Option<u32>,
    ) -> mpsc::Receiver<io::Result<()>>
    where
        C: FnMut() -> io::Result<Connection> + Send + 'static,
    {
        let (done, result) = mpsc::channel();
        thread::spawn(move || {
            let info = BridgeInfo { browser_pid: pid, browser_exe: Some(r"C:\Edge\msedge.exe".into()) };
            let sleep = move |wait| lock(&waits).push(wait);
            let _ = done.send(relay(from_browser, to_browser, connect, sleep, &info));
        });
        result
    }

    /// The launcher's ends of one connection, and the relay's.
    fn launcher_pipe() -> ((io::PipeReader, io::PipeWriter), Connection) {
        let (relay_reads, launcher_writes) = io::pipe().unwrap();
        let (launcher_reads, relay_writes) = io::pipe().unwrap();
        ((launcher_reads, launcher_writes), (Box::new(relay_reads), Box::new(relay_writes)))
    }

    fn once(connection: Connection) -> impl FnMut() -> io::Result<Connection> + Send + 'static {
        let mut connection = Some(connection);
        move || connection.take().ok_or_else(|| io::ErrorKind::NotFound.into())
    }

    #[test]
    fn messages_cross_both_ways_after_the_extension_is_told_the_launcher_is_there() {
        let (relay_in, mut browser_out) = io::pipe().unwrap();
        let (mut browser_in, relay_out) = io::pipe().unwrap();
        let ((launcher_in, mut launcher_out), connection) = launcher_pipe();
        let done = start(relay_in, relay_out, once(connection), Arc::default(), Some(4242));

        assert_eq!(
            read_text(&mut browser_in),
            r#"{"jsonrpc":"2.0","method":"$/bridge/connected","params":{"browserPid":4242,"browserExe":"C:\\Edge\\msedge.exe"}}"#
        );

        // A pretty-printed message still becomes one line.
        write_native(&mut browser_out, "{\"jsonrpc\":\"2.0\",\n \"method\":\"initialize\",\"params\":{\"text\":\"a\\nb\"}}");
        let line = LineReader::new(launcher_in, 1 << 20).next_line().unwrap().unwrap();
        assert_eq!(String::from_utf8(line).unwrap(), "{\"jsonrpc\":\"2.0\",  \"method\":\"initialize\",\"params\":{\"text\":\"a\\nb\"}}");

        launcher_out.write_all(b"{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{}}\r\n").unwrap();
        assert_eq!(read_text(&mut browser_in), r#"{"jsonrpc":"2.0","id":1,"result":{}}"#);

        // The browser closing the port ends the relay.
        drop(browser_out);
        assert!(done.recv_timeout(Duration::from_secs(5)).unwrap().is_ok());
    }

    #[test]
    fn the_relay_waits_for_the_launcher_and_reconnects_after_it_goes() {
        let (relay_in, mut browser_out) = io::pipe().unwrap();
        let (mut browser_in, relay_out) = io::pipe().unwrap();
        let ((_first_in, first_out), first) = launcher_pipe();
        let ((second_in, _second_out), second) = launcher_pipe();
        let mut connections = vec![second, first];
        let mut attempts = 0;
        // The launcher isn't running for the first two attempts.
        let connect = move || {
            attempts += 1;
            if attempts <= 2 { Err(io::ErrorKind::NotFound.into()) } else { connections.pop().ok_or_else(|| io::ErrorKind::NotFound.into()) }
        };
        let waits = Arc::new(Mutex::new(Vec::new()));
        let done = start(relay_in, relay_out, connect, waits.clone(), None);

        assert!(read_text(&mut browser_in).contains(CONNECTED_METHOD));
        assert_eq!(*lock(&waits), [Duration::from_secs(1), Duration::from_secs(2)]);

        // The launcher quits: the extension hears about it, and the next launcher gets a new connection.
        drop(first_out);
        assert!(read_text(&mut browser_in).contains(DISCONNECTED_METHOD));
        assert!(read_text(&mut browser_in).contains(CONNECTED_METHOD));
        assert_eq!(lock(&waits).last(), Some(&FIRST_RETRY));

        write_native(&mut browser_out, r#"{"jsonrpc":"2.0","method":"log","params":{}}"#);
        let line = LineReader::new(second_in, 1 << 20).next_line().unwrap().unwrap();
        assert!(String::from_utf8(line).unwrap().contains("\"log\""));
        drop(browser_out);
        assert!(done.recv_timeout(Duration::from_secs(5)).unwrap().is_ok());
    }

    #[test]
    fn lines_too_large_for_the_browser_are_dropped() {
        let (relay_in, browser_out) = io::pipe().unwrap();
        let (mut browser_in, relay_out) = io::pipe().unwrap();
        let ((_launcher_in, mut launcher_out), connection) = launcher_pipe();
        let _done = start(relay_in, relay_out, once(connection), Arc::default(), None);
        read_text(&mut browser_in);

        let huge = format!("{{\"x\":\"{}\"}}\n{{\"id\":2}}\n", "a".repeat(MAX_TO_BROWSER));
        thread::spawn(move || launcher_out.write_all(huge.as_bytes()));
        assert_eq!(read_text(&mut browser_in), r#"{"id":2}"#);
        drop(browser_out);
    }

    #[test]
    fn a_message_larger_than_the_browser_may_send_ends_the_relay_with_an_error() {
        let (relay_in, mut browser_out) = io::pipe().unwrap();
        let (_browser_in, relay_out) = io::pipe().unwrap();
        let done = start(relay_in, relay_out, || Err(io::ErrorKind::NotFound.into()), Arc::default(), None);
        browser_out.write_all(&((MAX_FROM_BROWSER + 1) as u32).to_le_bytes()).unwrap();
        let error = done.recv_timeout(Duration::from_secs(5)).unwrap().unwrap_err();
        assert_eq!(error.kind(), io::ErrorKind::InvalidData);
    }

    #[test]
    fn lines_split_on_lf_or_crlf_and_overlong_ones_are_skipped() {
        struct Trickle<'a>(&'a [u8]);
        impl Read for Trickle<'_> {
            fn read(&mut self, buffer: &mut [u8]) -> io::Result<usize> {
                let n = self.0.len().min(4).min(buffer.len());
                buffer[..n].copy_from_slice(&self.0[..n]);
                self.0 = &self.0[n..];
                Ok(n)
            }
        }
        let mut lines = LineReader::new(Trickle(b"one\r\ntwo\n0123456789abcdef\nok\n"), 8);
        assert_eq!(lines.next_line().unwrap().unwrap(), b"one");
        assert_eq!(lines.next_line().unwrap().unwrap(), b"two");
        assert_eq!(lines.next_line().unwrap().unwrap(), b"ok");
        assert_eq!(lines.next_line().unwrap(), None);
    }

    #[test]
    fn strings_are_escaped_for_json() {
        assert_eq!(json_string("C:\\a \"b\"\n"), r#""C:\\a \"b\"\u000a""#);
        assert_eq!(control_message(DISCONNECTED_METHOD, None), br#"{"jsonrpc":"2.0","method":"$/bridge/disconnected"}"#);
        assert_eq!(BridgeInfo::default().connected_message(), br#"{"jsonrpc":"2.0","method":"$/bridge/connected","params":{}}"#);
    }
}
