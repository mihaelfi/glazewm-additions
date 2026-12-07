//! Saves an index with the journal position it's current to, so a restart replays only what changed since.
//! Files are `vol-<serial>.glix` in the data folder (keyed by volume serial, so a changed drive letter doesn't matter).

use std::io::{Read, Write};
use std::path::{Path, PathBuf};

use crate::index::Index;

const MAGIC: &[u8; 4] = b"GLIX";
const VERSION: u32 = 1;

pub struct Saved {
    pub index: Index,
    pub journal_id: u64,
    pub next_usn: i64,
}

pub fn path_for(folder: &Path, serial: u32) -> PathBuf {
    folder.join(format!("vol-{serial:08X}.glix"))
}

fn bytes_of<T: Copy>(v: &[T]) -> &[u8] {
    unsafe { std::slice::from_raw_parts(v.as_ptr() as *const u8, std::mem::size_of_val(v)) }
}

fn vec_of<T: Copy + Default>(bytes: &[u8]) -> Option<Vec<T>> {
    let size = size_of::<T>();
    if !bytes.len().is_multiple_of(size) { return None; }
    let mut v = vec![T::default(); bytes.len() / size];
    unsafe { std::ptr::copy_nonoverlapping(bytes.as_ptr(), v.as_mut_ptr() as *mut u8, bytes.len()) };
    Some(v)
}

pub fn save(folder: &Path, serial: u32, index: &Index, journal_id: u64, next_usn: i64) -> std::io::Result<u64> {
    let path = path_for(folder, serial);
    let temp = path.with_extension("tmp");
    {
        let mut file = std::io::BufWriter::with_capacity(1 << 20, std::fs::File::create(&temp)?);
        file.write_all(MAGIC)?;
        file.write_all(&VERSION.to_le_bytes())?;
        file.write_all(&(index.letter as u32).to_le_bytes())?;
        file.write_all(&serial.to_le_bytes())?;
        file.write_all(&journal_id.to_le_bytes())?;
        file.write_all(&next_usn.to_le_bytes())?;
        file.write_all(&index.root.to_le_bytes())?;
        file.write_all(&(index.garbage as u64).to_le_bytes())?;
        file.write_all(&(index.deleted as u64).to_le_bytes())?;
        for part in [bytes_of(&index.names), bytes_of(&index.name_off), bytes_of(&index.name_len), bytes_of(&index.parent),
            bytes_of(&index.size), bytes_of(&index.modified), bytes_of(&index.flags), bytes_of(&index.record)] {
            file.write_all(&(part.len() as u64).to_le_bytes())?;
            file.write_all(part)?;
        }
        file.into_inner().map_err(|e| e.into_error())?.sync_all()?;
    }
    std::fs::rename(&temp, &path)?;
    Ok(std::fs::metadata(&path)?.len())
}

pub fn load(folder: &Path, serial: u32, letter: char) -> Option<Saved> {
    let mut data = Vec::new();
    std::fs::File::open(path_for(folder, serial)).ok()?.read_to_end(&mut data).ok()?;
    let mut at = 0usize;
    let mut take = |n: usize| -> Option<&[u8]> {
        let slice = data.get(at..at + n)?;
        at += n;
        Some(slice)
    };
    if take(4)? != MAGIC { return None; }
    let u32_of = |b: &[u8]| u32::from_le_bytes(b.try_into().unwrap());
    let u64_of = |b: &[u8]| u64::from_le_bytes(b.try_into().unwrap());
    if u32_of(take(4)?) != VERSION { return None; }
    let _letter = u32_of(take(4)?);
    if u32_of(take(4)?) != serial { return None; }
    let journal_id = u64_of(take(8)?);
    let next_usn = u64_of(take(8)?) as i64;
    let root = u32_of(take(4)?);
    let garbage = u64_of(take(8)?) as usize;
    let deleted = u64_of(take(8)?) as usize;
    let mut part = || -> Option<&[u8]> { let n = u64_of(take(8)?) as usize; take(n) };
    let names: Vec<u8> = part()?.to_vec();
    let name_off: Vec<u32> = vec_of(part()?)?;
    let name_len: Vec<u16> = vec_of(part()?)?;
    let parent: Vec<u32> = vec_of(part()?)?;
    let size: Vec<u64> = vec_of(part()?)?;
    let modified: Vec<u64> = vec_of(part()?)?;
    let flags: Vec<u8> = part()?.to_vec();
    let record: Vec<u32> = vec_of(part()?)?;
    let n = parent.len();
    if [name_off.len(), name_len.len(), size.len(), modified.len(), flags.len(), record.len()].iter().any(|&l| l != n) { return None; }
    if root as usize >= n || parent.iter().any(|&p| p as usize >= n) { return None; }
    if name_off.iter().zip(&name_len).any(|(&o, &l)| o as usize + l as usize > names.len()) { return None; }
    if std::str::from_utf8(&names).is_err() { return None; }
    drop(data);
    // File counts aren't saved: Index::refresh (run after every load) recomputes them with the totals.
    let files = vec![0u32; n];
    let mut index = Index { letter, names, name_off, name_len, parent, size, files, modified, flags, record, by_record: Vec::new(), root, garbage, deleted };
    index.rebuild_record_map();
    Some(Saved { index, journal_id, next_usn })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::index::fixture::{sample, A_ZIP};

    fn folder(name: &str) -> PathBuf {
        let dir = std::env::temp_dir().join(format!("glazeindex-test-{}-{name}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        dir
    }

    #[test]
    fn round_trip_keeps_the_index_and_journal_position() {
        let dir = folder("snapshot-round-trip");
        let index = sample();
        save(&dir, 0xABCD_1234, &index, 77, 123_456).unwrap();
        let saved = load(&dir, 0xABCD_1234, 'C').unwrap();
        assert_eq!((saved.journal_id, saved.next_usn), (77, 123_456));
        assert_eq!(saved.index.len(), index.len());
        assert_eq!(saved.index.names, index.names);
        assert_eq!(saved.index.parent, index.parent);
        assert_eq!(saved.index.size, index.size);
        assert_eq!(saved.index.record, index.record);
        let e = saved.index.entry_for_record(A_ZIP).unwrap() as usize;
        assert_eq!(saved.index.path(e), r"C:\Games\Mods\a.zip");
        assert!(!path_for(&dir, 0xABCD_1234).with_extension("tmp").exists(), "the temp file is renamed");
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn damaged_or_foreign_files_are_refused() {
        let dir = folder("snapshot-damaged");
        save(&dir, 1, &sample(), 1, 1).unwrap();
        let path = path_for(&dir, 1);
        let good = std::fs::read(&path).unwrap();
        assert!(load(&dir, 2, 'C').is_none(), "no file for that serial");
        std::fs::copy(&path, path_for(&dir, 2)).unwrap();
        assert!(load(&dir, 2, 'C').is_none(), "saved for another volume");

        for cut in [0, 3, 20, good.len() / 2, good.len() - 1] {
            std::fs::write(&path, &good[..cut]).unwrap();
            assert!(load(&dir, 1, 'C').is_none(), "truncated at {cut}");
        }
        let mut bad = good.clone();
        bad[0] = b'X';
        std::fs::write(&path, &bad).unwrap();
        assert!(load(&dir, 1, 'C').is_none(), "wrong magic");
        let mut bad = good.clone();
        bad[4] = 9;
        std::fs::write(&path, &bad).unwrap();
        assert!(load(&dir, 1, 'C').is_none(), "unknown version");
        std::fs::write(&path, &good).unwrap();
        assert!(load(&dir, 1, 'C').is_some());
        let _ = std::fs::remove_dir_all(&dir);
    }
}
