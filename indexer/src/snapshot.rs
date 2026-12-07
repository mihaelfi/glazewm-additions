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

/// Plain integers: every byte pattern is a valid value and there are no padding bytes, so they can be viewed as bytes and
/// built from them.
trait Plain: Copy + Default {}
impl Plain for u8 {}
impl Plain for u16 {}
impl Plain for u32 {}
impl Plain for u64 {}

fn bytes_of<T: Plain>(v: &[T]) -> &[u8] {
    // SAFETY: `T` has no padding (`Plain`), so all `size_of_val(v)` bytes of the slice are initialized.
    unsafe { std::slice::from_raw_parts(v.as_ptr() as *const u8, std::mem::size_of_val(v)) }
}

fn vec_of<T: Plain>(bytes: &[u8]) -> Option<Vec<T>> {
    let size = size_of::<T>();
    if !bytes.len().is_multiple_of(size) { return None; }
    let mut v = vec![T::default(); bytes.len() / size];
    // SAFETY: `v` holds exactly `bytes.len()` bytes (checked above), and any bytes are a valid `T` (`Plain`).
    unsafe { std::ptr::copy_nonoverlapping(bytes.as_ptr(), v.as_mut_ptr() as *mut u8, bytes.len()) };
    Some(v)
}

/// Whether every name (offset and length into `names`) is whole UTF-8: `Index::name` relies on it.
fn names_valid(names: &[u8], name_off: &[u32], name_len: &[u16]) -> bool {
    let Ok(text) = std::str::from_utf8(names) else { return false };
    name_off.iter().zip(name_len).all(|(&o, &l)| {
        let (start, end) = (o as usize, o as usize + l as usize);
        end <= text.len() && text.is_char_boundary(start) && text.is_char_boundary(end)
    })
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
    if !names_valid(&names, &name_off, &name_len) { return None; }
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
    fn a_name_that_splits_a_character_is_refused() {
        let names = "aé.txt".as_bytes(); // é takes bytes 1 and 2
        assert!(names_valid(names, &[0, 1], &[1, 6]));
        assert!(!names_valid(names, &[2], &[3]), "starts inside é");
        assert!(!names_valid(names, &[0], &[2]), "ends inside é");
        assert!(!names_valid(names, &[4], &[9]), "past the end");
        assert!(!names_valid(&[0xC3], &[], &[]), "not UTF-8");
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
