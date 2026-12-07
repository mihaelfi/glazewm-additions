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

// SAFETY: the handle is only used for synchronous ioctls and opens by ID, which are safe from any thread.
unsafe impl Send for Volume {}
// SAFETY: as above; `&self` methods don't change the handle.
unsafe impl Sync for Volume {}

impl Volume {
    pub fn open(letter: char) -> Result<Volume, String> {
        let path = win::wide(&format!("{letter}:\\"));
        // SAFETY: `path` is NUL-terminated; no security attributes or template. The handle is owned below.
        let handle = unsafe {
            win::CreateFileW(path.as_ptr(), win::FILE_READ_ATTRIBUTES, win::FILE_SHARE_ALL, null_mut(), win::OPEN_EXISTING, win::FILE_FLAG_BACKUP_SEMANTICS, 0)
        };
        if handle == win::INVALID_HANDLE { return Err(format!("can't open {letter}:\\ (error {})", win::last_error())); }
        Ok(Volume { letter, handle: OwnedHandle(handle) })
    }

    /// The root folder's handle, for a removal notice on its drive.
    pub fn handle(&self) -> win::Handle { self.handle.0 }

    pub fn ioctl(&self, code: u32, input: &[u8], output: &mut [u8]) -> Result<usize, u32> {
        let mut returned = 0u32;
        // SAFETY: synchronous (no OVERLAPPED); `input` and `output` are live slices passed with their lengths.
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
            // SAFETY: `buffer` is 4-byte aligned (FILE_NAME_INFO's alignment) and `bytes` long.
            if unsafe { win::GetFileInformationByHandleEx(handle.0, win::FILE_NAME_INFO, buffer.as_mut_ptr() as *mut c_void, bytes) } != 0 { break; }
            if win::last_error() != win::ERROR_MORE_DATA || buffer.len() > 20_000 { return None; }
            buffer.resize(buffer.len() * 9, 0);
        }
        // FILE_NAME_INFO: the name's length in bytes, then the name (not NUL-terminated), clamped to the buffer.
        let length = (buffer[0] as usize / 2).min(buffer.len() * 2 - 2);
        // SAFETY: the name starts after the first u32 (2 u16 units) and `length` units fit in `buffer` (clamped above).
        let units = unsafe { std::slice::from_raw_parts((buffer.as_ptr() as *const u16).add(2), length) };
        let last = units.rsplit(|&c| c == b'\\' as u16).next().unwrap_or(units);
        if last.is_empty() { return None; }
        Some((String::from_utf16_lossy(last), Self::info_of(&handle)?))
    }

    fn open_by_id(&self, file_reference: u64) -> Option<OwnedHandle> {
        let id = win::FileIdDescriptor { size: 24, kind: 0, id: file_reference, pad: 0 };
        // SAFETY: `id` is a FILE_ID_DESCRIPTOR that lives for the call; the handle is owned below.
        let handle = unsafe {
            win::OpenFileById(self.handle.0, &id, win::FILE_READ_ATTRIBUTES, win::FILE_SHARE_ALL, null_mut(), win::FILE_FLAG_BACKUP_SEMANTICS)
        };
        (handle != win::INVALID_HANDLE).then_some(OwnedHandle(handle))
    }

    /// Size, last-write time and attributes from FILE_STANDARD_INFO and FILE_BASIC_INFO.
    fn info_of(handle: &OwnedHandle) -> Option<(u64, u64, u32)> {
        // u64 buffers: both structs hold 8-byte values and must be 8-byte aligned.
        let mut basic = [0u64; 5];
        let mut standard = [0u64; 3];
        // SAFETY: each buffer is the size of its struct (40 and 24 bytes) and aligned for it.
        unsafe {
            if win::GetFileInformationByHandleEx(handle.0, 0, basic.as_mut_ptr() as *mut c_void, size_of_val(&basic) as u32) == 0 { return None; }
            if win::GetFileInformationByHandleEx(handle.0, 1, standard.as_mut_ptr() as *mut c_void, size_of_val(&standard) as u32) == 0 { return None; }
        }
        // EndOfFile; LastWriteTime; FileAttributes (the low half of the fifth word).
        Some((standard[1], basic[2], basic[4] as u32))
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

#[cfg(test)]
mod tests {
    use super::*;

    /// A USN_RECORD_V2 with `name` at offset 60.
    fn record(version: u16, reference: u64, parent: u64, reason: u32, attributes: u32, name: &str) -> Vec<u8> {
        let units: Vec<u16> = name.encode_utf16().collect();
        let length = (60 + units.len() * 2).next_multiple_of(8);
        let mut r = vec![0u8; length];
        r[0..4].copy_from_slice(&(length as u32).to_le_bytes());
        r[4..6].copy_from_slice(&version.to_le_bytes());
        r[8..16].copy_from_slice(&reference.to_le_bytes());
        r[16..24].copy_from_slice(&parent.to_le_bytes());
        r[40..44].copy_from_slice(&reason.to_le_bytes());
        r[52..56].copy_from_slice(&attributes.to_le_bytes());
        r[56..58].copy_from_slice(&((units.len() * 2) as u16).to_le_bytes());
        r[58..60].copy_from_slice(&60u16.to_le_bytes());
        for (k, u) in units.iter().enumerate() { r[60 + 2 * k..62 + 2 * k].copy_from_slice(&u.to_le_bytes()); }
        r
    }

    fn output(next: i64, records: &[Vec<u8>]) -> Vec<u8> {
        let mut out = next.to_le_bytes().to_vec();
        for r in records { out.extend_from_slice(r); }
        out
    }

    #[test]
    fn parses_records_and_masks_the_sequence_number() {
        let out = output(4242, &[
            record(2, 0x0005_0000_0000_1234, 0x0001_0000_0000_0005, REASON_CREATE | REASON_CLOSE, 0x20, "Report.pdf"),
            record(2, 0x99, 0x5, REASON_DELETE, 0x10, "Mods"),
        ]);
        let (changes, next) = parse_usn_records(&out);
        assert_eq!(next, Some(4242));
        assert_eq!(changes.len(), 2);
        assert_eq!(changes[0].file_reference, 0x0005_0000_0000_1234);
        assert_eq!(changes[0].record, 0x1234);
        assert_eq!(changes[0].parent, 5);
        assert_eq!(changes[0].reason, REASON_CREATE | REASON_CLOSE);
        assert_eq!(changes[0].name, "Report.pdf");
        assert_eq!((changes[1].record, changes[1].attributes, changes[1].name.as_str()), (0x99, 0x10, "Mods"));
    }

    #[test]
    fn the_unprivileged_journal_has_no_names() {
        let (changes, _) = parse_usn_records(&output(1, &[record(2, 7, 5, REASON_RENAME_NEW, 0, "")]));
        assert_eq!(changes[0].name, "");
    }

    #[test]
    fn bad_records_are_skipped_or_end_the_batch() {
        assert_eq!(parse_usn_records(&[1, 2, 3]).1, None, "too short for the next USN");
        let (changes, next) = parse_usn_records(&output(9, &[]));
        assert!(changes.is_empty());
        assert_eq!(next, Some(9), "no records, only the next USN");

        // Version 3 records are skipped, the next one is still read.
        let (changes, _) = parse_usn_records(&output(1, &[record(3, 1, 5, 0, 0, "v3"), record(2, 2, 5, 0, 0, "v2")]));
        assert_eq!(changes.iter().map(|c| c.name.as_str()).collect::<Vec<_>>(), ["v2"]);

        // A name that points outside its record is skipped.
        let mut outside = record(2, 3, 5, 0, 0, "abc");
        outside[58..60].copy_from_slice(&200u16.to_le_bytes());
        let (changes, _) = parse_usn_records(&output(1, &[outside, record(2, 4, 5, 0, 0, "ok")]));
        assert_eq!(changes.iter().map(|c| c.record).collect::<Vec<_>>(), [4]);

        // A length that is too small or runs past the end stops parsing without a panic.
        let mut tiny = record(2, 5, 5, 0, 0, "x");
        tiny[0..4].copy_from_slice(&10u32.to_le_bytes());
        assert!(parse_usn_records(&output(1, &[tiny, record(2, 6, 5, 0, 0, "y")])).0.is_empty());
        let mut long = record(2, 5, 5, 0, 0, "x");
        long[0..4].copy_from_slice(&10_000u32.to_le_bytes());
        assert!(parse_usn_records(&output(1, &[long])).0.is_empty());
        let cut = output(1, &[record(2, 5, 5, 0, 0, "truncated")]);
        assert!(parse_usn_records(&cut[..cut.len() - 4]).0.is_empty());
    }

    #[test]
    fn a_file_opened_by_id_gives_its_name_and_size() {
        use std::os::windows::io::AsRawHandle;
        let path = std::env::temp_dir().join(format!("glazeindex-test-{}-by-id é.txt", std::process::id()));
        std::fs::write(&path, vec![b'x'; 1234]).unwrap();
        let file = std::fs::File::open(&path).unwrap();
        let id = win::file_id(file.as_raw_handle() as win::Handle).expect("file ID");
        let letter = path.to_string_lossy().chars().next().unwrap();
        let details = Volume::open(letter).unwrap().file_details(id);
        drop(file);
        let _ = std::fs::remove_file(&path);
        let (name, (size, modified, attributes)) = details.expect("opened by ID");
        assert_eq!(name, path.file_name().unwrap().to_string_lossy());
        assert_eq!(size, 1234);
        assert!(modified > 116_444_736_000_000_000, "a FILETIME after 1970");
        assert_eq!(attributes & 0x10, 0, "not a folder");
    }

    #[test]
    fn a_removal_notice_registers_on_the_root_folder() {
        // The system drive's root folder, the handle a worker holds; any top-level window receives the notice.
        let system = std::env::var("SystemDrive").unwrap_or_else(|_| "C:".into());
        let volume = Volume::open(system.chars().next().unwrap()).expect("open the system drive's root");
        std::thread::spawn(move || {
            let class = win::wide("STATIC");
            // SAFETY: a plain hidden window of a system class; it's destroyed with this thread.
            let window = unsafe {
                win::CreateWindowExW(0, class.as_ptr(), class.as_ptr(), 0, 0, 0, 0, 0, 0, 0, win::GetModuleHandleW(std::ptr::null()), null_mut())
            };
            assert_ne!(window, 0, "CreateWindow: error {}", win::last_error());
            let notify = win::DeviceNotify::for_handle(window, volume.handle());
            assert!(notify.is_ok(), "RegisterDeviceNotification: error {:?}", notify.err());
        }).join().unwrap();
    }
}
