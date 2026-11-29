//! The first index without admin rights: a parallel walk of the drive's folders, for the per-user mode.
//!
//! Each folder is listed with `GetFileInformationByHandleEx(FileIdBothDirectoryInfo)`, which returns its entries in
//! batches with their NTFS file IDs, sizes, times and attributes. The file ID's low 48 bits are the MFT record number,
//! so the result is the same index an MFT read builds, and the change journal applies to it unchanged.
//!
//! Differences from the MFT read: folders this user can't list are skipped (counted in `ScanStats::skipped`), links
//! that point elsewhere (junctions, symbolic links, mount points) are listed but not followed, and a file with several
//! hard links is kept under the first name the walk meets.

use std::ffi::c_void;
use std::ptr::null_mut;
use std::sync::{Condvar, Mutex};
use std::time::Instant;

use crate::index::{Index, DIR, HIDDEN, SYSTEM};
use crate::ntfs::{ScanStats, RECORD_MASK, ROOT_RECORD};
use crate::settings::Rules;
use crate::win::{self, OwnedHandle};

const ATTRIBUTE_DIRECTORY: u32 = 0x10;
const ATTRIBUTE_REPARSE_POINT: u32 = 0x400;
/// Reparse tags with this bit stand for another name (junctions, symbolic links); cloud placeholders don't have it.
const NAME_SURROGATE: u32 = 0x2000_0000;
const NONE: u32 = u32::MAX;

struct Item {
    parent: u32,
    record: u32,
    name_off: u32,
    name_len: u16,
    size: u64,
    modified: u64,
    flags: u8,
}

#[derive(Default)]
struct Found {
    items: Vec<Item>,
    names: Vec<u8>,
    skipped: usize,
}

struct Queue {
    /// Folders still to list: their path (`\\?\C:\...`) and record number.
    jobs: Vec<(String, u32)>,
    busy: usize,
    done: bool,
}

/// Walks the whole drive and builds its index (folder totals and flags included). Returns early with an error when
/// `stop` turns true.
pub fn scan(letter: char, rules: &Rules, stop: &(dyn Fn() -> bool + Sync)) -> Result<(Index, ScanStats), String> {
    let started = Instant::now();
    let root_path = format!("\\\\?\\{letter}:\\");
    let root_record = root_record(&root_path).unwrap_or(ROOT_RECORD as u32);

    let queue = Mutex::new(Queue { jobs: vec![(root_path, root_record)], busy: 0, done: false });
    let wake = Condvar::new();
    let threads = std::thread::available_parallelism().map(|n| n.get()).unwrap_or(4).clamp(2, 8);
    let results: Vec<Found> = std::thread::scope(|s| {
        let workers: Vec<_> = (0..threads).map(|_| s.spawn(|| worker(&queue, &wake, stop))).collect();
        workers.into_iter().map(|w| w.join().unwrap_or_default()).collect()
    });
    if stop() { return Err("stopped".into()); }

    // Entry 0 is the root; every other record gets the next entry number the first time the walk met it.
    let max = results.iter().flat_map(|f| f.items.iter().map(|i| i.record)).max().unwrap_or(0).max(root_record) as usize;
    let mut by_record = vec![NONE; max + 1];
    by_record[root_record as usize] = 0;
    let mut count = 1u32;
    for item in results.iter().flat_map(|f| &f.items) {
        if by_record[item.record as usize] == NONE {
            by_record[item.record as usize] = count;
            count += 1;
        }
    }
    let name_bytes: usize = results.iter().map(|f| f.names.len()).sum();
    let mut index = Index::with_capacity(letter, count as usize, name_bytes, 0);
    index.push(&[], 0, 0, 0, DIR, root_record);
    let mut expect = 1u32;
    for f in &results {
        for item in &f.items {
            // A later name of a file with several hard links: keep only the first, so sizes aren't counted twice.
            if by_record[item.record as usize] != expect { continue; }
            let parent = by_record.get(item.parent as usize).copied().filter(|&p| p != NONE).unwrap_or(0);
            let name = &f.names[item.name_off as usize..item.name_off as usize + item.name_len as usize];
            index.push(name, parent, item.size, item.modified, item.flags, item.record);
            expect += 1;
        }
    }
    let skipped = results.iter().map(|f| f.skipped).sum();
    drop(results);
    index.set_record_map(by_record);
    index.refresh(rules);
    let entries = index.len();
    Ok((index, ScanStats { entries, time: started.elapsed(), skipped }))
}

fn root_record(path: &str) -> Option<u32> {
    let wide = win::wide(path);
    let handle = unsafe {
        win::CreateFileW(wide.as_ptr(), win::FILE_READ_ATTRIBUTES, win::FILE_SHARE_ALL, null_mut(), win::OPEN_EXISTING, win::FILE_FLAG_BACKUP_SEMANTICS, 0)
    };
    if handle == win::INVALID_HANDLE { return None; }
    let handle = OwnedHandle(handle);
    win::file_id(handle.0).map(|id| (id & RECORD_MASK) as u32)
}

fn worker(queue: &Mutex<Queue>, wake: &Condvar, stop: &(dyn Fn() -> bool + Sync)) -> Found {
    unsafe { win::SetThreadPriority(win::GetCurrentThread(), win::THREAD_MODE_BACKGROUND_BEGIN) };
    let mut found = Found::default();
    let mut buffer = vec![0u64; 8192]; // 64 KB, 8-byte aligned for the FILE_ID_BOTH_DIR_INFO records
    let mut children = Vec::new();
    loop {
        let job = {
            let mut q = queue.lock().unwrap();
            loop {
                if q.done { break None; }
                if let Some(job) = q.jobs.pop() { q.busy += 1; break Some(job); }
                if q.busy == 0 { q.done = true; wake.notify_all(); break None; }
                q = wake.wait(q).unwrap();
            }
        };
        let Some((path, record)) = job else { break };
        if !stop() { list(&path, record, &mut found, &mut children, &mut buffer); }
        let mut q = queue.lock().unwrap();
        q.busy -= 1;
        if stop() { q.jobs.clear(); children.clear(); }
        q.jobs.append(&mut children);
        if q.jobs.is_empty() && q.busy == 0 { q.done = true; }
        drop(q);
        wake.notify_all();
    }
    unsafe { win::SetThreadPriority(win::GetCurrentThread(), 0x0002_0000) }; // THREAD_MODE_BACKGROUND_END
    found
}

fn u16_at(b: &[u8], o: usize) -> u16 { u16::from_le_bytes([b[o], b[o + 1]]) }
fn u32_at(b: &[u8], o: usize) -> u32 { u32::from_le_bytes(b[o..o + 4].try_into().unwrap()) }
fn u64_at(b: &[u8], o: usize) -> u64 { u64::from_le_bytes(b[o..o + 8].try_into().unwrap()) }

/// Lists one folder into `found`, queueing its subfolders in `children`.
fn list(path: &str, folder: u32, found: &mut Found, children: &mut Vec<(String, u32)>, buffer: &mut [u64]) {
    let wide = win::wide(path);
    let handle = unsafe {
        win::CreateFileW(wide.as_ptr(), win::FILE_LIST_DIRECTORY | win::SYNCHRONIZE, win::FILE_SHARE_ALL, null_mut(),
            win::OPEN_EXISTING, win::FILE_FLAG_BACKUP_SEMANTICS, 0)
    };
    if handle == win::INVALID_HANDLE { found.skipped += 1; return; }
    let handle = OwnedHandle(handle);
    let bytes = unsafe { std::slice::from_raw_parts_mut(buffer.as_mut_ptr() as *mut u8, buffer.len() * 8) };
    loop {
        let ok = unsafe { win::GetFileInformationByHandleEx(handle.0, win::FILE_ID_BOTH_DIRECTORY_INFO, bytes.as_mut_ptr() as *mut c_void, bytes.len() as u32) };
        if ok == 0 { break; } // ERROR_NO_MORE_FILES, or a folder that went away
        let mut offset = 0usize;
        loop {
            // FILE_ID_BOTH_DIR_INFO: next 0, last write 24, end of file 40, attributes 56, name bytes 60,
            // EA size (the reparse tag for reparse points) 64, file ID 96, name 104.
            let e = &bytes[offset..];
            let next = u32_at(e, 0) as usize;
            let attributes = u32_at(e, 56);
            let name_units = u32_at(e, 60) as usize / 2;
            let id = u64_at(e, 96) & RECORD_MASK;
            let dot = name_units <= 2 && (0..name_units).all(|k| u16_at(e, 104 + 2 * k) == b'.' as u16);
            if !dot && id < NONE as u64 && 104 + 2 * name_units <= e.len() {
                let units: Vec<u16> = (0..name_units).map(|k| u16_at(e, 104 + 2 * k)).collect();
                let name = String::from_utf16_lossy(&units);
                let is_dir = attributes & ATTRIBUTE_DIRECTORY != 0;
                let mut flags = if is_dir { DIR } else { 0 };
                if attributes & 2 != 0 { flags |= HIDDEN; }
                if attributes & 4 != 0 { flags |= SYSTEM; }
                found.items.push(Item {
                    parent: folder,
                    record: id as u32,
                    name_off: found.names.len() as u32,
                    name_len: name.len() as u16,
                    size: if is_dir { 0 } else { u64_at(e, 40) },
                    modified: u64_at(e, 24),
                    flags,
                });
                found.names.extend_from_slice(name.as_bytes());
                let link = attributes & ATTRIBUTE_REPARSE_POINT != 0 && u32_at(e, 64) & NAME_SURROGATE != 0;
                if is_dir && !link {
                    let child = if path.ends_with('\\') { format!("{path}{name}") } else { format!("{path}\\{name}") };
                    children.push((child, id as u32));
                }
            }
            if next == 0 { break; }
            offset += next;
        }
    }
}
