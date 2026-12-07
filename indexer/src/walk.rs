//! The first index of a drive, without admin rights: a parallel walk of its folders.
//!
//! Each folder is listed with `GetFileInformationByHandleEx(FileIdBothDirectoryInfo)`, which returns its entries in
//! batches with their NTFS file IDs, sizes, times and attributes. The file ID's low 48 bits are the MFT record number,
//! so the change journal's records find their entries by record number.
//!
//! Limits: folders this user can't list are skipped (counted in `ScanStats::skipped`), links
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
    let mut not_started = None;
    let results: Vec<Found> = std::thread::scope(|s| {
        let mut workers = Vec::new();
        for _ in 0..threads {
            // A thread that can't start makes the walk slower, not impossible; with none at all it fails and retries.
            match std::thread::Builder::new().name(format!("walk {letter}")).spawn_scoped(s, || worker(&queue, &wake, stop)) {
                Ok(w) => workers.push(w),
                Err(e) => { not_started = Some(e); break; }
            }
        }
        workers.into_iter().map(|w| w.join().unwrap_or_default()).collect()
    });
    if results.is_empty() {
        return Err(format!("can't start a walk thread: {}", not_started.map(|e| e.to_string()).unwrap_or_default()));
    }
    if let Some(e) = not_started { crate::log!("{letter}: walking with {} of {threads} threads ({e})", results.len()); }
    if stop() { return Err("stopped".into()); }
    let (index, skipped) = assemble(letter, root_record, results, rules);
    let entries = index.len();
    Ok((index, ScanStats { entries, time: started.elapsed(), skipped }))
}

/// Builds the index from every worker's findings. Entry 0 is the root; every other record gets the next entry number
/// the first time it's met.
fn assemble(letter: char, root_record: u32, results: Vec<Found>, rules: &Rules) -> (Index, usize) {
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
    (index, skipped)
}

fn root_record(path: &str) -> Option<u32> {
    let wide = win::wide(path);
    // SAFETY: `wide` is NUL-terminated; no security attributes or template. The handle is owned below.
    let handle = unsafe {
        win::CreateFileW(wide.as_ptr(), win::FILE_READ_ATTRIBUTES, win::FILE_SHARE_ALL, null_mut(), win::OPEN_EXISTING, win::FILE_FLAG_BACKUP_SEMANTICS, 0)
    };
    if handle == win::INVALID_HANDLE { return None; }
    let handle = OwnedHandle(handle);
    win::file_id(handle.0).map(|id| (id & RECORD_MASK) as u32)
}

fn worker(queue: &Mutex<Queue>, wake: &Condvar, stop: &(dyn Fn() -> bool + Sync)) -> Found {
    crate::qos::background_begin();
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
    crate::qos::background_end();
    found
}

fn u16_at(b: &[u8], o: usize) -> u16 { u16::from_le_bytes([b[o], b[o + 1]]) }
fn u32_at(b: &[u8], o: usize) -> u32 { u32::from_le_bytes(b[o..o + 4].try_into().unwrap()) }
fn u64_at(b: &[u8], o: usize) -> u64 { u64::from_le_bytes(b[o..o + 8].try_into().unwrap()) }

/// Lists one folder into `found`, queueing its subfolders in `children`.
fn list(path: &str, folder: u32, found: &mut Found, children: &mut Vec<(String, u32)>, buffer: &mut [u64]) {
    let wide = win::wide(path);
    // SAFETY: as in `root_record`.
    let handle = unsafe {
        win::CreateFileW(wide.as_ptr(), win::FILE_LIST_DIRECTORY | win::SYNCHRONIZE, win::FILE_SHARE_ALL, null_mut(),
            win::OPEN_EXISTING, win::FILE_FLAG_BACKUP_SEMANTICS, 0)
    };
    if handle == win::INVALID_HANDLE { found.skipped += 1; return; }
    let handle = OwnedHandle(handle);
    // SAFETY: the same memory as `buffer` (8 bytes per u64, any byte pattern valid for both), borrowed for this call only.
    let bytes = unsafe { std::slice::from_raw_parts_mut(buffer.as_mut_ptr() as *mut u8, buffer.len() * 8) };
    loop {
        // SAFETY: `bytes` is 8-byte aligned, as FILE_ID_BOTH_DIR_INFO needs, and passed with its length.
        let ok = unsafe { win::GetFileInformationByHandleEx(handle.0, win::FILE_ID_BOTH_DIRECTORY_INFO, bytes.as_mut_ptr() as *mut c_void, bytes.len() as u32) };
        if ok == 0 { break; } // ERROR_NO_MORE_FILES, or a folder that went away
        parse_entries(bytes, path, folder, found, children);
    }
}

/// One batch of FILE_ID_BOTH_DIR_INFO records into `found`, queueing subfolders (not links) in `children`. `.` and `..`
/// are skipped; a record that doesn't fit in `bytes` ends the batch.
fn parse_entries(bytes: &[u8], path: &str, folder: u32, found: &mut Found, children: &mut Vec<(String, u32)>) {
    // FILE_ID_BOTH_DIR_INFO: next 0, last write 24, end of file 40, attributes 56, name bytes 60,
    // EA size (the reparse tag for reparse points) 64, file ID 96, name 104.
    const NAME: usize = 104;
    let mut offset = 0usize;
    while offset + NAME <= bytes.len() {
        let e = &bytes[offset..];
        let next = u32_at(e, 0) as usize;
        let attributes = u32_at(e, 56);
        let name_units = u32_at(e, 60) as usize / 2;
        if NAME + 2 * name_units > e.len() { break; }
        let units: Vec<u16> = (0..name_units).map(|k| u16_at(e, NAME + 2 * k)).collect();
        let dot = name_units <= 2 && units.iter().all(|&c| c == b'.' as u16);
        let id = u64_at(e, 96) & RECORD_MASK;
        if !dot && name_units > 0 && id < NONE as u64 {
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

#[cfg(test)]
mod tests {
    use super::*;
    use crate::index::NOISY;

    /// A FILE_ID_BOTH_DIR_INFO record; `next` is filled in by `batch`.
    fn entry(name: &str, id: u64, attributes: u32, tag: u32, size: u64, modified: u64) -> Vec<u8> {
        let units: Vec<u16> = name.encode_utf16().collect();
        let mut e = vec![0u8; (104 + units.len() * 2).next_multiple_of(8)];
        e[24..32].copy_from_slice(&modified.to_le_bytes());
        e[40..48].copy_from_slice(&size.to_le_bytes());
        e[56..60].copy_from_slice(&attributes.to_le_bytes());
        e[60..64].copy_from_slice(&((units.len() * 2) as u32).to_le_bytes());
        e[64..68].copy_from_slice(&tag.to_le_bytes());
        e[96..104].copy_from_slice(&id.to_le_bytes());
        for (k, u) in units.iter().enumerate() { e[104 + 2 * k..106 + 2 * k].copy_from_slice(&u.to_le_bytes()); }
        e
    }

    fn batch(entries: &[Vec<u8>]) -> Vec<u8> {
        let mut out = Vec::new();
        for (k, e) in entries.iter().enumerate() {
            let mut e = e.clone();
            let next = if k + 1 < entries.len() { e.len() as u32 } else { 0 };
            e[0..4].copy_from_slice(&next.to_le_bytes());
            out.extend_from_slice(&e);
        }
        out
    }

    fn names(found: &Found) -> Vec<&str> {
        found.items.iter().map(|i| std::str::from_utf8(&found.names[i.name_off as usize..(i.name_off + i.name_len as u32) as usize]).unwrap()).collect()
    }

    #[test]
    fn lists_entries_and_queues_real_subfolders() {
        let bytes = batch(&[
            entry(".", 5, ATTRIBUTE_DIRECTORY, 0, 0, 0),
            entry("..", 5, ATTRIBUTE_DIRECTORY, 0, 0, 0),
            entry("Games", 0x0003_0000_0000_0064, ATTRIBUTE_DIRECTORY, 0, 0, 7),
            entry("notes.txt", 0x65, 0x20 | 2, 0, 1234, 8),
            entry("Junction", 0x66, ATTRIBUTE_DIRECTORY | ATTRIBUTE_REPARSE_POINT, 0xA000_0003, 0, 0),
            entry("OneDrive", 0x67, ATTRIBUTE_DIRECTORY | ATTRIBUTE_REPARSE_POINT, 0x9000_601A, 0, 0),
            entry("pagefile.sys", 0x68, 2 | 4, 0, 99, 0),
        ]);
        let (mut found, mut children) = (Found::default(), Vec::new());
        parse_entries(&bytes, r"\\?\C:\", 5, &mut found, &mut children);

        assert_eq!(names(&found), ["Games", "notes.txt", "Junction", "OneDrive", "pagefile.sys"]);
        assert_eq!(found.items[0].record, 0x64, "the sequence number is masked off");
        assert_eq!(found.items[0].flags, DIR);
        assert_eq!((found.items[1].size, found.items[1].modified, found.items[1].flags), (1234, 8, HIDDEN));
        assert_eq!(found.items[4].flags, HIDDEN | SYSTEM);
        assert!(found.items.iter().all(|i| i.parent == 5));
        // The junction (a name surrogate) is listed but not followed; the cloud placeholder folder is walked.
        assert_eq!(children, [(r"\\?\C:\Games".to_owned(), 0x64), (r"\\?\C:\OneDrive".to_owned(), 0x67)]);
    }

    #[test]
    fn a_record_that_doesnt_fit_ends_the_batch() {
        let mut bytes = batch(&[entry("first", 0x70, 0, 0, 1, 0), entry("second-name", 0x71, 0, 0, 1, 0)]);
        bytes.truncate(bytes.len() - 6);
        let (mut found, mut children) = (Found::default(), Vec::new());
        parse_entries(&bytes, r"\\?\C:\Data", 9, &mut found, &mut children);
        assert_eq!(names(&found), ["first"]);
        parse_entries(&bytes[..50], r"\\?\C:\Data", 9, &mut found, &mut children);
        assert_eq!(found.items.len(), 1, "too short for a record at all");
    }

    #[test]
    fn assembly_maps_records_keeps_one_hard_link_and_adds_up() {
        let mut first = Found::default();
        let mut children = Vec::new();
        parse_entries(&batch(&[
            entry("Games", 100, ATTRIBUTE_DIRECTORY, 0, 0, 0),
            entry("node_modules", 102, ATTRIBUTE_DIRECTORY, 0, 0, 0),
        ]), r"\\?\C:\", 5, &mut first, &mut children);
        let mut second = Found::default();
        parse_entries(&batch(&[
            entry("game.exe", 200, 0, 0, 1000, 0),
            entry("hardlink.exe", 200, 0, 0, 1000, 0),
        ]), r"\\?\C:\Games", 100, &mut second, &mut children);
        parse_entries(&batch(&[entry("x.js", 201, 0, 0, 10, 0)]), r"\\?\C:\node_modules", 102, &mut second, &mut children);
        second.skipped = 3;

        let rules = crate::settings::Rules::from(&crate::settings::Settings::default());
        let (index, skipped) = assemble('C', 5, vec![first, second], &rules);
        assert_eq!(skipped, 3);
        assert_eq!(index.len(), 5, "root, two folders, one name per file");
        let exe = index.entry_for_record(200).unwrap() as usize;
        assert_eq!(index.path(exe), r"C:\Games\game.exe");
        assert_eq!(index.size[index.root as usize], 1010, "a hard link isn't counted twice");
        let js = index.entry_for_record(201).unwrap() as usize;
        assert_ne!(index.flags[js] & NOISY, 0);
    }
}
