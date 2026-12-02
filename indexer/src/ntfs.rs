//! NTFS access without admin: a handle to a drive's root folder, files opened by their ID, and the USN change journal
//! read through `FSCTL_READ_UNPRIVILEGED_USN_JOURNAL`.

use std::ffi::c_void;
use std::ptr::null_mut;
use std::time::Duration;

use crate::win::{self, OwnedHandle};

pub const RECORD_MASK: u64 = 0x0000_FFFF_FFFF_FFFF;
pub const ROOT_RECORD: usize = 5;
pub const EXTEND_RECORD: u32 = 11;

fn u16_at(b: &[u8], o: usize) -> u16 { u16::from_le_bytes([b[o], b[o + 1]]) }
fn u32_at(b: &[u8], o: usize) -> u32 { u32::from_le_bytes(b[o..o + 4].try_into().unwrap()) }
fn u64_at(b: &[u8], o: usize) -> u64 { u64::from_le_bytes(b[o..o + 8].try_into().unwrap()) }

/// A handle to a drive's root folder, which any user can open: enough to read the journal and open files by ID.
pub struct Volume {
    pub letter: char,
    handle: OwnedHandle,
}

// The handle is only used for synchronous ioctls and opens by ID, which are safe from any thread.
unsafe impl Send for Volume {}
unsafe impl Sync for Volume {}

impl Volume {
    pub fn open(letter: char) -> Result<Volume, String> {
        let path = win::wide(&format!("{letter}:\\"));
        let handle = unsafe {
            win::CreateFileW(path.as_ptr(), win::FILE_READ_ATTRIBUTES, win::FILE_SHARE_ALL, null_mut(), win::OPEN_EXISTING, win::FILE_FLAG_BACKUP_SEMANTICS, 0)
        };
        if handle == win::INVALID_HANDLE { return Err(format!("can't open {letter}:\\ (error {})", win::last_error())); }
        Ok(Volume { letter, handle: OwnedHandle(handle) })
    }

    pub fn ioctl(&self, code: u32, input: &[u8], output: &mut [u8]) -> Result<usize, u32> {
        let mut returned = 0u32;
        let ok = unsafe {
            win::DeviceIoControl(self.handle.0, code, input.as_ptr() as *const c_void, input.len() as u32,
                output.as_mut_ptr() as *mut c_void, output.len() as u32, &mut returned, null_mut())
        };
        if ok == 0 { Err(win::last_error()) } else { Ok(returned as usize) }
    }

    /// A file's current name (the last part of its path), size, last-write time and attributes, from one open by ID.
    /// None if it's gone or this user can't open it. The unprivileged journal leaves names out, so they're looked up here.
    pub fn file_details(&self, file_reference: u64) -> Option<(String, (u64, u64, u32))> {
        let handle = self.open_by_id(file_reference)?;
        let mut buffer = vec![0u32; 2048];
        loop {
            let bytes = (buffer.len() * 4) as u32;
            if unsafe { win::GetFileInformationByHandleEx(handle.0, win::FILE_NAME_INFO, buffer.as_mut_ptr() as *mut c_void, bytes) } != 0 { break; }
            if win::last_error() != win::ERROR_MORE_DATA || buffer.len() > 20_000 { return None; }
            buffer.resize(buffer.len() * 9, 0);
        }
        let length = (buffer[0] as usize / 2).min(buffer.len() * 2 - 2);
        let units = unsafe { std::slice::from_raw_parts((buffer.as_ptr() as *const u16).add(2), length) };
        let last = units.rsplit(|&c| c == b'\\' as u16).next().unwrap_or(units);
        if last.is_empty() { return None; }
        Some((String::from_utf16_lossy(last), Self::info_of(&handle)?))
    }

    fn open_by_id(&self, file_reference: u64) -> Option<OwnedHandle> {
        let id = win::FileIdDescriptor { size: 24, kind: 0, id: file_reference, pad: 0 };
        let handle = unsafe {
            win::OpenFileById(self.handle.0, &id, win::FILE_READ_ATTRIBUTES, win::FILE_SHARE_ALL, null_mut(), win::FILE_FLAG_BACKUP_SEMANTICS)
        };
        (handle != win::INVALID_HANDLE).then_some(OwnedHandle(handle))
    }

    fn info_of(handle: &OwnedHandle) -> Option<(u64, u64, u32)> {
        let mut basic = [0u8; 40];
        let mut standard = [0u8; 24];
        unsafe {
            if win::GetFileInformationByHandleEx(handle.0, 0, basic.as_mut_ptr() as *mut c_void, 40) == 0 { return None; }
            if win::GetFileInformationByHandleEx(handle.0, 1, standard.as_mut_ptr() as *mut c_void, 24) == 0 { return None; }
        }
        Some((u64_at(&standard, 8), u64_at(&basic, 16), u32_at(&basic, 32)))
    }
}

// ---- journal --------------------------------------------------------------------------------------------------------

#[derive(Clone, Copy)]
pub struct Journal {
    pub id: u64,
    pub first_usn: i64,
    pub next_usn: i64,
}

pub fn query_journal(volume: &Volume) -> Result<Journal, u32> {
    let mut buffer = [0u8; 80];
    volume.ioctl(win::FSCTL_QUERY_USN_JOURNAL, &[], &mut buffer)?;
    Ok(Journal { id: u64_at(&buffer, 0), first_usn: u64_at(&buffer, 8) as i64, next_usn: u64_at(&buffer, 16) as i64 })
}

/// The volume's journal. Turning one on needs admin, so a drive without one says how to do that once.
pub fn open_journal(volume: &Volume) -> Result<Journal, String> {
    for attempt in 0..10 {
        match query_journal(volume) {
            Ok(j) => return Ok(j),
            Err(win::ERROR_JOURNAL_DELETE_IN_PROGRESS) => std::thread::sleep(Duration::from_secs(1 + attempt)),
            Err(win::ERROR_JOURNAL_NOT_ACTIVE) => return Err(format!(
                "no USN change journal, and turning one on needs admin: run once in an admin terminal: fsutil usn createjournal m=33554432 a=8388608 {}:",
                volume.letter)),
            Err(e) => return Err(format!("journal query failed: error {e}")),
        }
    }
    Err("the journal stayed in a delete".into())
}

/// One change from the journal (USN_RECORD_V2).
#[derive(Clone, Debug, Default)]
pub struct Change {
    pub file_reference: u64,
    pub record: u64,
    pub parent: u64,
    pub reason: u32,
    pub attributes: u32,
    /// Empty in the unprivileged journal's records; looked up by ID before the change is applied.
    pub name: String,
    /// Size, last-write time and attributes, looked up by ID.
    pub info: Option<(u64, u64, u32)>,
}

pub const REASON_CREATE: u32 = 0x100;
pub const REASON_DELETE: u32 = 0x200;
pub const REASON_RENAME_NEW: u32 = 0x2000;
pub const REASON_CLOSE: u32 = 0x8000_0000;

pub enum ReadResult {
    Changes(Vec<Change>, i64),
    /// The saved position is no longer in the journal (it wrapped, or was deleted): rescan.
    Lost(String),
}

/// Waits up to `timeout_s` for changes after `start` and returns them with the next position.
pub fn read_journal(volume: &Volume, journal_id: u64, start: i64, timeout_s: u64, buffer: &mut [u8]) -> ReadResult {
    let mut input = [0u8; 40];
    input[0..8].copy_from_slice(&start.to_le_bytes());
    input[8..12].copy_from_slice(&u32::MAX.to_le_bytes());
    input[16..24].copy_from_slice(&timeout_s.to_le_bytes());
    input[24..32].copy_from_slice(&1u64.to_le_bytes());
    input[32..40].copy_from_slice(&journal_id.to_le_bytes());
    match volume.ioctl(win::FSCTL_READ_UNPRIVILEGED_USN_JOURNAL, &input, buffer) {
        Ok(n) => {
            let (changes, next) = parse_usn_records(&buffer[..n.min(buffer.len())]);
            ReadResult::Changes(changes, next.unwrap_or(start))
        }
        Err(e @ (win::ERROR_JOURNAL_ENTRY_DELETED | win::ERROR_JOURNAL_NOT_ACTIVE | win::ERROR_JOURNAL_DELETE_IN_PROGRESS)) =>
            ReadResult::Lost(format!("journal error {e}")),
        Err(e) => ReadResult::Lost(format!("journal read failed: error {e}")),
    }
}

/// A journal read's output: the next USN (None when the output is too short to hold one) and its USN_RECORD_V2
/// records. Records with another version or a name outside the record are skipped; parsing stops at the first record
/// whose length doesn't fit.
pub fn parse_usn_records(output: &[u8]) -> (Vec<Change>, Option<i64>) {
    let n = output.len();
    if n < 8 { return (Vec::new(), None); }
    let next = u64_at(output, 0) as i64;
    let mut changes = Vec::new();
    let mut offset = 8;
    while offset + 60 <= n {
        let length = u32_at(output, offset) as usize;
        if length < 60 || offset + length > n { break; }
        let r = &output[offset..offset + length];
        if u16_at(r, 4) == 2 {
            let (name_length, name_offset) = (u16_at(r, 56) as usize, u16_at(r, 58) as usize);
            if name_offset + name_length <= length {
                let units: Vec<u16> = (0..name_length / 2).map(|k| u16_at(r, name_offset + 2 * k)).collect();
                let file_reference = u64_at(r, 8);
                changes.push(Change {
                    file_reference,
                    record: file_reference & RECORD_MASK,
                    parent: u64_at(r, 16) & RECORD_MASK,
                    reason: u32_at(r, 40),
                    attributes: u32_at(r, 52),
                    name: String::from_utf16_lossy(&units),
                    info: None,
                });
            }
        }
        offset += length;
    }
    (changes, Some(next))
}

pub struct ScanStats {
    pub entries: usize,
    pub time: Duration,
    /// Folders that couldn't be listed (access denied).
    pub skipped: usize,
}
