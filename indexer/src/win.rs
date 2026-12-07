//! The Win32 calls GlazeIndex uses, declared by hand (no dependencies).
#![allow(non_snake_case, clippy::upper_case_acronyms)]

use std::ffi::c_void;

pub type Handle = isize;
pub const INVALID_HANDLE: Handle = -1;

pub const FILE_SHARE_ALL: u32 = 7;
pub const OPEN_EXISTING: u32 = 3;
pub const FILE_READ_ATTRIBUTES: u32 = 0x80;
pub const FILE_FLAG_BACKUP_SEMANTICS: u32 = 0x0200_0000;
pub const FILE_LIST_DIRECTORY: u32 = 0x1;
pub const SYNCHRONIZE: u32 = 0x0010_0000;

pub const FSCTL_QUERY_USN_JOURNAL: u32 = 0x0009_00F4;
/// Reads the journal through a handle to any folder on the volume, without admin. Records come without names and only
/// for files the caller may access.
pub const FSCTL_READ_UNPRIVILEGED_USN_JOURNAL: u32 = 0x0009_03AB;

/// GetFileInformationByHandleEx classes.
pub const FILE_NAME_INFO: u32 = 2;
pub const FILE_ID_BOTH_DIRECTORY_INFO: u32 = 10;

pub const DETACHED_PROCESS: u32 = 0x8;
pub const CREATE_NEW_PROCESS_GROUP: u32 = 0x200;
pub const CREATE_NO_WINDOW: u32 = 0x0800_0000;

pub const ERROR_ACCESS_DENIED: u32 = 5;
pub const ERROR_MORE_DATA: u32 = 234;
pub const ERROR_ALREADY_EXISTS: u32 = 183;
pub const ERROR_PIPE_CONNECTED: u32 = 535;
pub const ERROR_PIPE_BUSY: u32 = 231;
pub const WAIT_OBJECT_0: u32 = 0;
pub const ERROR_JOURNAL_DELETE_IN_PROGRESS: u32 = 1178;
pub const ERROR_JOURNAL_NOT_ACTIVE: u32 = 1179;
pub const ERROR_JOURNAL_ENTRY_DELETED: u32 = 1181;

pub const DRIVE_REMOVABLE: u32 = 2;
pub const DRIVE_FIXED: u32 = 3;

pub const PIPE_ACCESS_DUPLEX: u32 = 3;
pub const FILE_FLAG_FIRST_PIPE_INSTANCE: u32 = 0x0008_0000;
pub const PIPE_REJECT_REMOTE_CLIENTS: u32 = 8;
pub const PIPE_UNLIMITED_INSTANCES: u32 = 255;

pub const THREAD_MODE_BACKGROUND_BEGIN: i32 = 0x0001_0000;
pub const THREAD_MODE_BACKGROUND_END: i32 = 0x0002_0000;

pub const NORMAL_PRIORITY_CLASS: u32 = 0x20;
pub const IDLE_PRIORITY_CLASS: u32 = 0x40;
pub const BELOW_NORMAL_PRIORITY_CLASS: u32 = 0x4000;
/// PROCESS_INFORMATION_CLASS / THREAD_INFORMATION_CLASS values.
pub const PROCESS_MEMORY_PRIORITY: i32 = 0;
pub const PROCESS_POWER_THROTTLING: i32 = 4;
pub const THREAD_POWER_THROTTLING: i32 = 3;
pub const MEMORY_PRIORITY_NORMAL: u32 = 5;
pub const POWER_THROTTLING_EXECUTION_SPEED: u32 = 1;

/// PROCESS_POWER_THROTTLING_STATE and THREAD_POWER_THROTTLING_STATE (the same layout, version 1).
#[repr(C)]
#[derive(Debug, Default, Clone, Copy, PartialEq, Eq)]
pub struct PowerThrottlingState {
    pub version: u32,
    pub control_mask: u32,
    pub state_mask: u32,
}

#[repr(C)]
pub struct SecurityAttributes {
    pub length: u32,
    pub descriptor: *mut c_void,
    pub inherit: i32,
}

#[repr(C)]
#[derive(Default)]
pub struct SystemTime {
    pub year: u16,
    pub month: u16,
    pub day_of_week: u16,
    pub day: u16,
    pub hour: u16,
    pub minute: u16,
    pub second: u16,
    pub milliseconds: u16,
}

/// FILE_ID_DESCRIPTOR with a 64-bit file ID (Type 0); the union is 16 bytes.
#[repr(C)]
pub struct FileIdDescriptor {
    pub size: u32,
    pub kind: u32,
    pub id: u64,
    pub pad: u64,
}

#[repr(C)]
#[derive(Default)]
pub struct MemoryCounters {
    pub cb: u32,
    pub page_fault_count: u32,
    pub peak_working_set: usize,
    pub working_set: usize,
    pub quota_peak_paged_pool: usize,
    pub quota_paged_pool: usize,
    pub quota_peak_non_paged_pool: usize,
    pub quota_non_paged_pool: usize,
    pub private_bytes: usize,
    pub peak_private_bytes: usize,
}

#[link(name = "kernel32")]
unsafe extern "system" {
    pub fn CreateFileW(name: *const u16, access: u32, share: u32, security: *mut c_void, disposition: u32, flags: u32, template: Handle) -> Handle;
    pub fn DeviceIoControl(handle: Handle, code: u32, input: *const c_void, input_size: u32, output: *mut c_void, output_size: u32, returned: *mut u32, overlapped: *mut c_void) -> i32;
    pub fn ReadFile(handle: Handle, buffer: *mut u8, size: u32, read: *mut u32, overlapped: *mut c_void) -> i32;
    pub fn WriteFile(handle: Handle, buffer: *const u8, size: u32, written: *mut u32, overlapped: *mut c_void) -> i32;
    pub fn CloseHandle(handle: Handle) -> i32;
    pub safe fn GetLastError() -> u32;
    pub safe fn GetLogicalDrives() -> u32;
    pub fn GetDriveTypeW(root: *const u16) -> u32;
    pub fn GetVolumeInformationW(root: *const u16, name: *mut u16, name_size: u32, serial: *mut u32, max_component: *mut u32, flags: *mut u32, fs_name: *mut u16, fs_name_size: u32) -> i32;
    pub fn OpenFileById(volume: Handle, id: *const FileIdDescriptor, access: u32, share: u32, security: *mut c_void, flags: u32) -> Handle;
    pub fn GetFileInformationByHandleEx(handle: Handle, class: u32, info: *mut c_void, size: u32) -> i32;
    pub fn CreateNamedPipeW(name: *const u16, open_mode: u32, pipe_mode: u32, max_instances: u32, out_size: u32, in_size: u32, timeout: u32, security: *const SecurityAttributes) -> Handle;
    pub fn ConnectNamedPipe(handle: Handle, overlapped: *mut c_void) -> i32;
    pub fn FlushFileBuffers(handle: Handle) -> i32;
    pub fn GetLocalTime(time: *mut SystemTime);
    /// A pseudo handle for the calling thread; nothing to close.
    pub safe fn GetCurrentThread() -> Handle;
    pub fn CancelSynchronousIo(thread: Handle) -> i32;
    pub fn OpenProcess(access: u32, inherit: i32, pid: u32) -> Handle;
    pub fn GetDiskFreeSpaceExW(root: *const u16, available: *mut u64, total: *mut u64, free: *mut u64) -> i32;
    pub fn GetNamedPipeClientProcessId(pipe: Handle, pid: *mut u32) -> i32;
    pub fn QueryFullProcessImageNameW(process: Handle, flags: u32, name: *mut u16, size: *mut u32) -> i32;
    pub fn FileTimeToLocalFileTime(utc: *const u64, local: *mut u64) -> i32;
    pub fn FileTimeToSystemTime(filetime: *const u64, time: *mut SystemTime) -> i32;
    pub fn SetThreadPriority(thread: Handle, priority: i32) -> i32;
    /// A pseudo handle for this process; nothing to close.
    pub safe fn GetCurrentProcess() -> Handle;
    pub fn GetPriorityClass(process: Handle) -> u32;
    pub fn SetPriorityClass(process: Handle, class: u32) -> i32;
    pub fn SetProcessInformation(process: Handle, class: i32, info: *const c_void, size: u32) -> i32;
    #[cfg(test)]
    pub fn GetProcessInformation(process: Handle, class: i32, info: *mut c_void, size: u32) -> i32;
    pub fn SetThreadInformation(thread: Handle, class: i32, info: *const c_void, size: u32) -> i32;
    #[cfg(test)]
    pub fn GetThreadInformation(thread: Handle, class: i32, info: *mut c_void, size: u32) -> i32;
    pub fn LocalFree(memory: *mut c_void) -> *mut c_void;
    pub fn K32GetProcessMemoryInfo(process: Handle, counters: *mut MemoryCounters, size: u32) -> i32;
    pub fn GetFileInformationByHandle(handle: Handle, info: *mut u8) -> i32;
    pub fn CreateMutexW(security: *const c_void, initial_owner: i32, name: *const u16) -> Handle;
    pub fn WaitForSingleObject(handle: Handle, milliseconds: u32) -> u32;
    pub fn GetExitCodeProcess(process: Handle, code: *mut u32) -> i32;
    pub fn CreateProcessW(application: *const u16, command_line: *mut u16, process_security: *const c_void, thread_security: *const c_void,
        inherit_handles: i32, flags: u32, environment: *const c_void, directory: *const u16, startup: *const c_void, info: *mut ProcessInformation) -> i32;
}

#[repr(C)]
#[derive(Default)]
pub struct ProcessInformation {
    pub process: Handle,
    pub thread: Handle,
    pub pid: u32,
    pub tid: u32,
}

#[link(name = "advapi32")]
unsafe extern "system" {
    pub fn ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl: *const u16, revision: u32, descriptor: *mut *mut c_void, size: *mut u32) -> i32;
    pub fn OpenProcessToken(process: Handle, access: u32, token: *mut Handle) -> i32;
    pub fn GetTokenInformation(token: Handle, class: u32, info: *mut c_void, length: u32, returned: *mut u32) -> i32;
    pub fn LookupAccountSidW(system: *const u16, sid: *mut c_void, name: *mut u16, name_size: *mut u32, domain: *mut u16, domain_size: *mut u32, kind: *mut u32) -> i32;
    pub fn ConvertSidToStringSidW(sid: *mut c_void, text: *mut *mut u16) -> i32;
    #[cfg(test)]
    pub fn GetSecurityInfo(handle: Handle, object_type: u32, info: u32, owner: *mut *mut c_void, group: *mut *mut c_void,
        dacl: *mut *mut c_void, sacl: *mut *mut c_void, descriptor: *mut *mut c_void) -> u32;
    #[cfg(test)]
    pub fn ConvertSecurityDescriptorToStringSecurityDescriptorW(descriptor: *mut c_void, revision: u32, info: u32,
        text: *mut *mut u16, length: *mut u32) -> i32;
}

/// The access list (DACL) of an open file or pipe as SDDL, e.g. `D:P(A;;FA;;;SY)`.
#[cfg(test)]
pub fn dacl_text(handle: Handle) -> Option<String> {
    const SE_FILE_OBJECT: u32 = 1;
    const DACL_SECURITY_INFORMATION: u32 = 4;
    let null = std::ptr::null_mut();
    let mut descriptor: *mut c_void = std::ptr::null_mut();
    // SAFETY: only `descriptor` is asked for; Windows allocates it and it's freed below.
    let error = unsafe { GetSecurityInfo(handle, SE_FILE_OBJECT, DACL_SECURITY_INFORMATION, null, null, null, null, &mut descriptor) };
    if error != 0 { return None; }
    let mut text: *mut u16 = std::ptr::null_mut();
    // SAFETY: `descriptor` is the valid descriptor from above; the text Windows allocates is read up to its NUL, then freed.
    unsafe {
        let ok = ConvertSecurityDescriptorToStringSecurityDescriptorW(descriptor, 1, DACL_SECURITY_INFORMATION, &mut text, std::ptr::null_mut());
        LocalFree(descriptor);
        if ok == 0 { return None; }
        let len = (0..).take_while(|&i| *text.add(i) != 0).count();
        let sddl = String::from_utf16_lossy(std::slice::from_raw_parts(text, len));
        LocalFree(text as *mut c_void);
        Some(sddl)
    }
}

pub fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain([0]).collect()
}

pub fn last_error() -> u32 {
    GetLastError()
}

/// Cancels the blocking I/O `thread` is waiting in (a journal read on a quiet drive waits for a change regardless of its
/// timeout). Nothing happens if it isn't waiting.
pub fn cancel_blocking_io<T>(thread: &std::thread::JoinHandle<T>) {
    use std::os::windows::io::AsRawHandle;
    // SAFETY: the JoinHandle keeps the thread's handle open for this call; cancelling only makes its I/O fail (995).
    unsafe { CancelSynchronousIo(thread.as_raw_handle() as Handle) };
}

/// Owns a kernel handle and closes it.
pub struct OwnedHandle(pub Handle);

impl Drop for OwnedHandle {
    fn drop(&mut self) {
        if self.0 != INVALID_HANDLE && self.0 != 0 {
            // SAFETY: the handle is owned by this value and closed only here.
            unsafe { CloseHandle(self.0) };
        }
    }
}

/// A security descriptor from SDDL, freed with LocalFree.
pub struct Sddl(pub *mut c_void);

impl Sddl {
    pub fn new(sddl: &str) -> Option<Sddl> {
        let mut descriptor = std::ptr::null_mut();
        let text = wide(sddl);
        // SAFETY: `text` is NUL-terminated; Windows allocates the descriptor, which `Drop` frees.
        let ok = unsafe { ConvertStringSecurityDescriptorToSecurityDescriptorW(text.as_ptr(), 1, &mut descriptor, std::ptr::null_mut()) };
        (ok != 0).then_some(Sddl(descriptor))
    }

    pub fn attributes(&self) -> SecurityAttributes {
        SecurityAttributes { length: size_of::<SecurityAttributes>() as u32, descriptor: self.0, inherit: 0 }
    }
}

impl Drop for Sddl {
    fn drop(&mut self) {
        // SAFETY: the descriptor came from ConvertStringSecurityDescriptorToSecurityDescriptorW and is freed once.
        unsafe { LocalFree(self.0) };
    }
}

// SAFETY: the descriptor is never written after it's built, only read by CreateNamedPipeW (from any thread), and freed
// once in `Drop`.
unsafe impl Send for Sddl {}
// SAFETY: as above.
unsafe impl Sync for Sddl {}

/// "DOMAIN\user via program.exe (pid N)" for the process on the other end of a pipe, for the settings log.
pub fn pipe_client(pipe: Handle) -> String {
    let mut pid = 0u32;
    // SAFETY: `pipe` is the caller's connected pipe handle, open for this call; `pid` is a valid out value.
    if unsafe { GetNamedPipeClientProcessId(pipe, &mut pid) } == 0 { return "unknown client".into(); }
    // SAFETY: no pointers; the returned handle is owned by `OwnedHandle` below.
    let process = unsafe { OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, 0, pid) };
    if process == 0 { return format!("pid {pid}"); }
    let process = OwnedHandle(process);
    let mut exe = [0u16; 512];
    let mut exe_len = exe.len() as u32;
    // SAFETY: `exe` holds `exe_len` units; Windows writes at most that and sets `exe_len` to the length written.
    let program = if unsafe { QueryFullProcessImageNameW(process.0, 0, exe.as_mut_ptr(), &mut exe_len) } != 0 {
        let full = String::from_utf16_lossy(&exe[..exe_len as usize]);
        full.rsplit('\\').next().unwrap_or(&full).to_string()
    } else { "?".into() };
    let mut user = String::from("?");
    // SAFETY: each buffer is passed with its real size. TOKEN_USER starts with the SID pointer, read from an 8-byte
    // aligned buffer; the SID it points to lives inside `buffer`, which outlives its use.
    unsafe {
        let mut token = 0;
        if OpenProcessToken(process.0, 0x8 /* TOKEN_QUERY */, &mut token) != 0 {
            let token = OwnedHandle(token);
            let mut buffer = [0u64; 64];
            let mut returned = 0u32;
            if GetTokenInformation(token.0, 1 /* TokenUser */, buffer.as_mut_ptr() as *mut c_void, size_of_val(&buffer) as u32, &mut returned) != 0 {
                let sid = *(buffer.as_ptr() as *const *mut c_void);
                let (mut name, mut domain) = ([0u16; 128], [0u16; 128]);
                let (mut name_len, mut domain_len, mut kind) = (128u32, 128u32, 0u32);
                if LookupAccountSidW(std::ptr::null(), sid, name.as_mut_ptr(), &mut name_len, domain.as_mut_ptr(), &mut domain_len, &mut kind) != 0 {
                    user = format!("{}\\{}", String::from_utf16_lossy(&domain[..domain_len as usize]), String::from_utf16_lossy(&name[..name_len as usize]));
                }
            }
        }
    }
    format!("{user} via {program} (pid {pid})")
}

/// The local time of a file's last write, "2026-11-28 11:31", to tell builds apart.
pub fn file_time(path: &std::path::Path) -> String {
    use std::os::windows::fs::MetadataExt;
    let Ok(meta) = std::fs::metadata(path) else { return "unknown".into() };
    let utc = meta.last_write_time();
    let (mut local, mut t) = (0u64, SystemTime::default());
    // SAFETY: FILETIMEs (u64) and a SYSTEMTIME on the stack, in and out.
    unsafe {
        if FileTimeToLocalFileTime(&utc, &mut local) == 0 || FileTimeToSystemTime(&local, &mut t) == 0 { return "unknown".into(); }
    }
    format!("{:04}-{:02}-{:02} {:02}:{:02}", t.year, t.month, t.day, t.hour, t.minute)
}

/// The running exe's build time (its file time).
pub fn build_time() -> String {
    std::env::current_exe().map(|p| file_time(&p)).unwrap_or_else(|_| "unknown".into())
}

pub fn private_memory() -> usize {
    let mut counters = MemoryCounters { cb: size_of::<MemoryCounters>() as u32, ..Default::default() };
    // SAFETY: `counters` is a PROCESS_MEMORY_COUNTERS of the size given in `cb`.
    unsafe { K32GetProcessMemoryInfo(GetCurrentProcess(), &mut counters, counters.cb) };
    counters.private_bytes
}


/// The SID of the user this process runs as, as text ("S-1-5-21-..."), for the per-user pipe's ACL.
pub fn current_user_sid() -> Option<String> {
    // SAFETY: the token buffer is 8-byte aligned and passed with its size; TOKEN_USER starts with the SID pointer, which
    // points into the buffer; the SID text Windows allocates is read up to its NUL, then freed.
    unsafe {
        let mut token = 0;
        if OpenProcessToken(GetCurrentProcess(), 0x8 /* TOKEN_QUERY */, &mut token) == 0 { return None; }
        let token = OwnedHandle(token);
        let mut buffer = [0u64; 64];
        let mut returned = 0u32;
        if GetTokenInformation(token.0, 1 /* TokenUser */, buffer.as_mut_ptr() as *mut c_void, size_of_val(&buffer) as u32, &mut returned) == 0 { return None; }
        let sid = *(buffer.as_ptr() as *const *mut c_void);
        let mut text: *mut u16 = std::ptr::null_mut();
        if ConvertSidToStringSidW(sid, &mut text) == 0 { return None; }
        let len = (0..).take_while(|&i| *text.add(i) != 0).count();
        let sid = String::from_utf16_lossy(std::slice::from_raw_parts(text, len));
        LocalFree(text as *mut c_void);
        Some(sid)
    }
}

/// The 64-bit file ID (NTFS file reference number) of an open file or folder.
pub fn file_id(handle: Handle) -> Option<u64> {
    let mut info = [0u8; 52]; // BY_HANDLE_FILE_INFORMATION
    // SAFETY: `info` is the size of BY_HANDLE_FILE_INFORMATION, which Windows fills.
    if unsafe { GetFileInformationByHandle(handle, info.as_mut_ptr()) } == 0 { return None; }
    let part = |o: usize| u32::from_le_bytes(info[o..o + 4].try_into().unwrap()) as u64;
    Some(part(44) << 32 | part(48))
}

/// Starts this exe again with `args`, detached, without a window and without inheriting any handle (GlazeWM's
/// shell-exec starts children with handle inheritance on; a resident child must not keep its sockets alive). Returns its
/// pid and process handle.
pub fn start_detached(args: &str) -> Result<(u32, OwnedHandle), String> {
    let exe = std::env::current_exe().map_err(|e| e.to_string())?;
    let mut command_line = wide(&format!("\"{}\" {args}", exe.display()));
    let application = wide(&exe.to_string_lossy());
    let directory = exe.parent().map(|d| wide(&d.to_string_lossy()));
    let mut startup = [0u64; 13]; // STARTUPINFOW (104 bytes); cb is the low half of the first word
    startup[0] = 104;
    let mut info = ProcessInformation::default();
    // SAFETY: the strings are NUL-terminated and outlive the call (the command line writable, as Windows requires);
    // `startup` is a zeroed STARTUPINFOW with its size set, `info` a PROCESS_INFORMATION.
    let ok = unsafe {
        CreateProcessW(application.as_ptr(), command_line.as_mut_ptr(), std::ptr::null(), std::ptr::null(), 0,
            DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP | CREATE_NO_WINDOW, std::ptr::null(),
            directory.as_ref().map_or(std::ptr::null(), |d| d.as_ptr()), startup.as_ptr() as *const c_void, &mut info)
    };
    if ok == 0 { return Err(format!("CreateProcess failed: error {}", last_error())); }
    // SAFETY: the new thread's handle is ours and not used again.
    unsafe { CloseHandle(info.thread) };
    Ok((info.pid, OwnedHandle(info.process)))
}

pub const WM_QUERYENDSESSION: u32 = 0x0011;
pub const WM_ENDSESSION: u32 = 0x0016;
pub const WM_DEVICECHANGE: u32 = 0x0219;

/// WM_DEVICECHANGE events and the kinds of device they name.
pub const DBT_DEVNODES_CHANGED: usize = 0x0007;
pub const DBT_DEVICEARRIVAL: usize = 0x8000;
pub const DBT_DEVICEQUERYREMOVE: usize = 0x8001;
pub const DBT_DEVICEQUERYREMOVEFAILED: usize = 0x8002;
pub const DBT_DEVICEREMOVEPENDING: usize = 0x8003;
pub const DBT_DEVICEREMOVECOMPLETE: usize = 0x8004;
pub const DBT_DEVTYP_VOLUME: u32 = 2;
pub const DBT_DEVTYP_HANDLE: u32 = 6;

/// DEV_BROADCAST_HDR: the start of every device change's data.
#[repr(C)]
pub struct DevBroadcastHdr {
    pub size: u32,
    pub device_type: u32,
    pub reserved: u32,
}

/// DEV_BROADCAST_HANDLE: a removal notice for the device behind an open handle.
#[repr(C)]
pub struct DevBroadcastHandle {
    pub size: u32,
    pub device_type: u32,
    pub reserved: u32,
    pub handle: Handle,
    /// The registration this event belongs to (what `RegisterDeviceNotificationW` returned).
    pub notify: isize,
    pub event_guid: [u8; 16],
    pub name_offset: i32,
    pub data: [u8; 1],
}

/// A registered removal notice for one drive (`RegisterDeviceNotificationW` on a handle); unregistered when dropped.
pub struct DeviceNotify(pub isize);

impl DeviceNotify {
    /// Asks Windows to send `window` WM_DEVICECHANGE before and after the device behind `handle` is removed. Stays
    /// registered after `handle` is closed, so the outcome of a removal is still heard. Err is the Windows error.
    pub fn for_handle(window: isize, handle: Handle) -> Result<DeviceNotify, u32> {
        let filter = DevBroadcastHandle {
            size: size_of::<DevBroadcastHandle>() as u32, device_type: DBT_DEVTYP_HANDLE, reserved: 0, handle, notify: 0,
            event_guid: [0; 16], name_offset: 0, data: [0],
        };
        // DEVICE_NOTIFY_WINDOW_HANDLE (0): events go to `window`'s procedure.
        // SAFETY: `filter` is a filled DEV_BROADCAST_HANDLE that lives for the call; Windows copies what it needs.
        let notify = unsafe { RegisterDeviceNotificationW(window, &filter as *const _ as *const c_void, 0) };
        if notify == 0 { Err(last_error()) } else { Ok(DeviceNotify(notify)) }
    }
}

impl Drop for DeviceNotify {
    fn drop(&mut self) {
        // SAFETY: the registration is owned by this value and unregistered only here.
        unsafe { UnregisterDeviceNotification(self.0) };
    }
}

// SAFETY: the registration is a plain token, not tied to a thread: any thread may unregister it.
unsafe impl Send for DeviceNotify {}
// SAFETY: shared references only read the token.
unsafe impl Sync for DeviceNotify {}

pub type WndProc = unsafe extern "system" fn(hwnd: isize, message: u32, wparam: usize, lparam: isize) -> isize;

/// WNDCLASSEXW.
#[repr(C)]
pub struct WndClassEx {
    pub size: u32,
    pub style: u32,
    pub window_proc: WndProc,
    pub class_extra: i32,
    pub window_extra: i32,
    pub instance: Handle,
    pub icon: Handle,
    pub cursor: Handle,
    pub background: Handle,
    pub menu_name: *const u16,
    pub class_name: *const u16,
    pub icon_small: Handle,
}

/// MSG.
#[repr(C)]
#[derive(Default)]
pub struct Msg {
    pub hwnd: isize,
    pub message: u32,
    pub wparam: usize,
    pub lparam: isize,
    pub time: u32,
    pub x: i32,
    pub y: i32,
    pub private: u32,
}

#[link(name = "user32")]
unsafe extern "system" {
    pub fn RegisterClassExW(class: *const WndClassEx) -> u16;
    pub fn CreateWindowExW(ex_style: u32, class: *const u16, name: *const u16, style: u32, x: i32, y: i32, width: i32, height: i32,
        parent: isize, menu: isize, instance: Handle, param: *mut c_void) -> isize;
    pub fn GetMessageW(message: *mut Msg, hwnd: isize, min: u32, max: u32) -> i32;
    pub fn DispatchMessageW(message: *const Msg) -> isize;
    pub fn DefWindowProcW(hwnd: isize, message: u32, wparam: usize, lparam: isize) -> isize;
    pub fn RegisterDeviceNotificationW(recipient: isize, filter: *const c_void, flags: u32) -> isize;
    pub fn UnregisterDeviceNotification(notify: isize) -> i32;
}

#[link(name = "kernel32")]
unsafe extern "system" {
    pub fn GetModuleHandleW(name: *const u16) -> Handle;
}

// The structs above are passed to Windows by pointer: their sizes must match the 64-bit SDK's.
const _: () = assert!(size_of::<FileIdDescriptor>() == 24);
const _: () = assert!(size_of::<SecurityAttributes>() == 24);
const _: () = assert!(size_of::<SystemTime>() == 16);
const _: () = assert!(size_of::<MemoryCounters>() == 72); // PROCESS_MEMORY_COUNTERS
const _: () = assert!(size_of::<ProcessInformation>() == 24);
const _: () = assert!(size_of::<WndClassEx>() == 80);
const _: () = assert!(size_of::<Msg>() == 48);
const _: () = assert!(size_of::<DevBroadcastHdr>() == 12);
const _: () = assert!(size_of::<DevBroadcastHandle>() == 56);
