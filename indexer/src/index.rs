//! One volume's index: flat arrays, one slot per file or folder.
//!
//! Entry i's name is `names[name_off[i] .. name_off[i] + name_len[i]]` (UTF-8). Parents are entry numbers; the root is its
//! own parent. `size` is a file's size, or for a folder the total of everything under it; `files` is 1 for a file, or for
//! a folder the number of files under it. Both are kept current as changes come in. Deleted entries stay as tombstones
//! (DELETED) until the next compaction.

use std::collections::HashSet;

use crate::ntfs::{Change, EXTEND_RECORD, REASON_CLOSE, REASON_CREATE, REASON_DELETE, REASON_RENAME_NEW, ROOT_RECORD};
use crate::settings::Rules;

pub const DIR: u8 = 1;
pub const HIDDEN: u8 = 2;
pub const SYSTEM: u8 = 4;
/// Inside a place search pushes down (the settings' demoted names: node_modules, .git, AppData, Windows, ...).
pub const NOISY: u8 = 8;
pub const DELETED: u8 = 16;
/// Inside an excluded folder (or the excluded folder itself): never listed or found; its size still counts above it.
pub const EXCLUDED: u8 = 32;
/// The name is plain ASCII, so search can match it without lower-casing a copy. Kept by `push` and `set_name`, and set
/// again by `refresh` after a load (a snapshot from an older build doesn't have it).
pub const ASCII: u8 = 64;

const NONE: u32 = u32::MAX;

fn ascii_flag(flags: u8, name: &[u8]) -> u8 {
    if name.is_ascii() { flags | ASCII } else { flags & !ASCII }
}

pub struct Index {
    pub letter: char,
    pub names: Vec<u8>,
    pub name_off: Vec<u32>,
    pub name_len: Vec<u16>,
    pub parent: Vec<u32>,
    pub size: Vec<u64>,
    pub files: Vec<u32>,
    pub modified: Vec<u64>,
    pub flags: Vec<u8>,
    /// Entry -> MFT record number.
    pub record: Vec<u32>,
    /// MFT record number -> entry (NONE for none). Rebuilt from `record`, so not saved.
    pub by_record: Vec<u32>,
    pub root: u32,
    /// Name bytes and entries no longer in use; compaction reclaims them.
    pub garbage: usize,
    pub deleted: usize,
}

impl Index {
    pub fn with_capacity(letter: char, entries: usize, name_bytes: usize, root: u32) -> Index {
        Index {
            letter,
            names: Vec::with_capacity(name_bytes),
            name_off: Vec::with_capacity(entries),
            name_len: Vec::with_capacity(entries),
            parent: Vec::with_capacity(entries),
            size: Vec::with_capacity(entries),
            files: Vec::with_capacity(entries),
            modified: Vec::with_capacity(entries),
            flags: Vec::with_capacity(entries),
            record: Vec::with_capacity(entries),
            by_record: Vec::new(),
            root,
            garbage: 0,
            deleted: 0,
        }
    }

    /// Grows a full array by about 3% instead of letting Vec double it: right after a scan every array is exactly full,
    /// and doubling them on the first new file would add over half the index's memory.
    fn make_room(&mut self, name_bytes: usize) {
        let n = self.parent.len();
        if n == self.parent.capacity() {
            let more = n / 32 + 4096;
            self.name_off.reserve_exact(more);
            self.name_len.reserve_exact(more);
            self.parent.reserve_exact(more);
            self.size.reserve_exact(more);
            self.files.reserve_exact(more);
            self.modified.reserve_exact(more);
            self.flags.reserve_exact(more);
            self.record.reserve_exact(more);
        }
        if self.names.len() + name_bytes > self.names.capacity() {
            self.names.reserve_exact(name_bytes.max(self.names.len() / 32 + 65_536));
        }
    }

    pub fn push(&mut self, name: &[u8], parent: u32, size: u64, modified: u64, flags: u8, record: u32) -> u32 {
        self.make_room(name.len());
        let entry = self.parent.len() as u32;
        self.name_off.push(self.names.len() as u32);
        self.name_len.push(name.len() as u16);
        self.names.extend_from_slice(name);
        self.parent.push(parent);
        self.size.push(size);
        self.files.push(if flags & DIR != 0 { 0 } else { 1 });
        self.modified.push(modified);
        self.flags.push(ascii_flag(flags, name));
        self.record.push(record);
        entry
    }

    pub fn set_record_map(&mut self, by_record: Vec<u32>) {
        self.by_record = by_record;
    }

    pub fn rebuild_record_map(&mut self) {
        let max = self.record.iter().copied().max().unwrap_or(0) as usize;
        let mut map = vec![NONE; max + 1];
        for (entry, &r) in self.record.iter().enumerate() {
            if self.flags[entry] & DELETED == 0 { map[r as usize] = entry as u32; }
        }
        self.by_record = map;
    }

    pub fn len(&self) -> usize { self.parent.len() }

    pub fn live(&self) -> usize { self.len() - self.deleted }

    pub fn name(&self, i: usize) -> &str {
        let start = self.name_off[i] as usize;
        let bytes = &self.names[start..start + self.name_len[i] as usize];
        // SAFETY: names are written from Rust strings, and a loaded snapshot's are checked to be whole UTF-8
        // (`snapshot::names_valid`).
        unsafe { std::str::from_utf8_unchecked(bytes) }
    }

    pub fn path(&self, i: usize) -> String {
        let mut parts = Vec::new();
        let mut at = i as u32;
        for _ in 0..512 {
            if at == self.root { break; }
            parts.push(self.name(at as usize));
            at = self.parent[at as usize];
        }
        parts.reverse();
        format!("{}:\\{}", self.letter, parts.join("\\"))
    }

    pub fn depth(&self, i: usize) -> u32 {
        let (mut at, mut depth) = (i as u32, 0);
        while at != self.root && depth < 512 {
            at = self.parent[at as usize];
            depth += 1;
        }
        depth
    }

    /// Whether entry `i` is `ancestor` or below it.
    pub fn is_under(&self, i: usize, ancestor: u32) -> bool {
        if ancestor == self.root { return true; }
        let mut at = i as u32;
        for _ in 0..512 {
            if at == ancestor { return true; }
            if at == self.root { return false; }
            at = self.parent[at as usize];
        }
        false
    }

    pub fn entry_for_record(&self, record: u64) -> Option<u32> {
        self.by_record.get(record as usize).copied().filter(|&e| e != NONE)
    }

    /// The live entries directly inside folder `e` (a scan of the parent array: a few ms).
    pub fn children(&self, e: u32) -> Vec<u32> {
        (0..self.len() as u32)
            .filter(|&i| self.parent[i as usize] == e && i != self.root && self.flags[i as usize] & DELETED == 0)
            .collect()
    }

    /// The entry for a path on this drive (`D:\Games\Mods`, any case); the root for `D:\`.
    pub fn resolve(&self, path: &str) -> Option<u32> {
        let p = path.trim().replace('/', "\\");
        let mut chars = p.chars();
        if !chars.next()?.eq_ignore_ascii_case(&self.letter) || chars.next()? != ':' { return None; }
        let mut at = self.root;
        for component in p[2..].split('\\').filter(|c| !c.is_empty()) {
            at = (0..self.len() as u32).find(|&i| {
                self.parent[i as usize] == at && i != self.root && self.flags[i as usize] & DELETED == 0
                    && self.name(i as usize).eq_ignore_ascii_case(component)
            }).or_else(|| (0..self.len() as u32).find(|&i| {
                // Names outside ASCII: compare lower-cased.
                self.parent[i as usize] == at && i != self.root && self.flags[i as usize] & DELETED == 0
                    && self.name(i as usize).to_lowercase() == component.to_lowercase()
            }))?;
        }
        Some(at)
    }

    pub fn memory(&self) -> usize {
        self.names.capacity() + 4 * self.name_off.capacity() + 2 * self.name_len.capacity() + 4 * self.parent.capacity()
            + 8 * self.size.capacity() + 4 * self.files.capacity() + 8 * self.modified.capacity() + self.flags.capacity()
            + 4 * self.record.capacity() + 4 * self.by_record.capacity()
    }

    /// After a scan, a load, or a settings change: the noisy and excluded flags (inherited down the tree), folder totals
    /// and file counts.
    pub fn refresh(&mut self, rules: &Rules) {
        let n = self.len();
        let excluded: HashSet<u32> = rules.excluded_on(self.letter).filter_map(|p| self.resolve(p)).collect();
        // Per entry: 0 unknown, else 1 | NOISY | EXCLUDED. Walk up to the first known ancestor, then assign down the walk.
        let mut state = vec![0u8; n];
        state[self.root as usize] = 1;
        let mut chain = Vec::new();
        for i in 0..n {
            let mut at = i as u32;
            chain.clear();
            while state[at as usize] == 0 && chain.len() < 512 {
                chain.push(at);
                at = self.parent[at as usize];
            }
            let mut inherited = state[at as usize] & (NOISY | EXCLUDED);
            for &e in chain.iter().rev() {
                let e = e as usize;
                if self.flags[e] & DIR != 0 && rules.demotes(self.name(e), self.parent[e] == self.root) { inherited |= NOISY; }
                if excluded.contains(&(e as u32)) { inherited |= EXCLUDED; }
                state[e] = 1 | inherited;
            }
        }
        for (i, (flags, s)) in self.flags.iter_mut().zip(&state).enumerate() {
            let start = self.name_off[i] as usize;
            let name = &self.names[start..start + self.name_len[i] as usize];
            *flags = ascii_flag((*flags & !(NOISY | EXCLUDED)) | (s & (NOISY | EXCLUDED)), name);
        }

        for i in 0..n {
            if self.flags[i] & DIR != 0 { self.size[i] = 0; self.files[i] = 0; } else { self.files[i] = 1; }
        }
        for i in 0..n {
            if self.flags[i] & (DIR | DELETED) != 0 { continue; }
            let bytes = self.size[i] as i64;
            self.add_to_ancestors(self.parent[i], bytes, 1);
        }
    }

    /// Adds to a folder's and every folder above it's totals.
    fn add_to_ancestors(&mut self, from: u32, bytes: i64, files: i64) {
        if bytes == 0 && files == 0 { return; }
        let mut at = from;
        for _ in 0..512 {
            let i = at as usize;
            self.size[i] = self.size[i].wrapping_add_signed(bytes);
            self.files[i] = (self.files[i] as i64 + files).max(0) as u32;
            if at == self.root { break; }
            at = self.parent[i];
        }
    }

    fn set_name(&mut self, entry: usize, name: &str) {
        if self.name(entry) == name { return; }
        self.garbage += self.name_len[entry] as usize;
        self.make_room(name.len());
        self.name_off[entry] = self.names.len() as u32;
        self.name_len[entry] = name.len() as u16;
        self.names.extend_from_slice(name.as_bytes());
        self.flags[entry] = ascii_flag(self.flags[entry], name.as_bytes());
    }

    /// The folder entry for a parent record, or None when it isn't indexed (e.g. `\$Extend\$Deleted`, where NTFS parks
    /// files that are deleted while still open; their names are hex file ids).
    fn parent_entry(&self, record: u64) -> Option<u32> {
        if record as usize == ROOT_RECORD { return Some(self.root); }
        self.entry_for_record(record).filter(|&e| self.flags[e as usize] & DIR != 0)
    }

    /// The noisy and excluded flags an entry gets from its parent, its own name and (folders) the excluded paths.
    fn inherited_flags(&self, entry: usize, rules: &Rules) -> u8 {
        let parent = self.parent[entry];
        let mut flags = self.flags[parent as usize] & (NOISY | EXCLUDED);
        if self.flags[entry] & DIR != 0 {
            if rules.demotes(self.name(entry), parent == self.root) { flags |= NOISY; }
            if flags & EXCLUDED == 0 && rules.excluded_on(self.letter).next().is_some() {
                let path = self.path(entry).to_lowercase();
                if rules.excluded_on(self.letter).any(|p| p == path) { flags |= EXCLUDED; }
            }
        }
        flags
    }

    /// Applies one journal record. Returns whether the index changed.
    pub fn apply(&mut self, change: &Change, rules: &Rules) -> bool {
        let record = change.record;
        if (record as usize) < 16 && record as usize != ROOT_RECORD { return false; }
        if change.parent as u32 == EXTEND_RECORD || ((change.parent as usize) < 16 && change.parent as usize != ROOT_RECORD) { return false; }

        if change.reason & REASON_DELETE != 0 {
            return self.remove_record(record);
        }

        let is_dir = change.attributes & 0x10 != 0;
        let entry = match self.entry_for_record(record) {
            Some(e) => {
                let e = e as usize;
                if change.reason & (REASON_RENAME_NEW | REASON_CREATE) != 0 {
                    // Moved somewhere we don't index (a delete of an open file moves it into \$Extend\$Deleted).
                    let Some(new_parent) = self.parent_entry(change.parent) else { return self.remove_record(record) };
                    if new_parent != self.parent[e] && new_parent as usize != e {
                        let (bytes, files) = (self.size[e] as i64, self.files[e] as i64);
                        self.add_to_ancestors(self.parent[e], -bytes, -files);
                        self.parent[e] = new_parent;
                        self.add_to_ancestors(new_parent, bytes, files);
                    }
                    self.set_name(e, &change.name);
                    let inherited = self.inherited_flags(e, rules);
                    self.flags[e] = (self.flags[e] & !(NOISY | EXCLUDED)) | inherited;
                }
                e
            }
            None => {
                // A file we haven't seen: created, renamed in, or its create came before our scan position.
                if change.reason & (REASON_CREATE | REASON_RENAME_NEW | REASON_CLOSE) == 0 { return false; }
                let Some(parent) = self.parent_entry(change.parent) else { return false };
                let e = self.push(change.name.as_bytes(), parent, 0, 0, if is_dir { DIR } else { 0 }, record as u32) as usize;
                let inherited = self.inherited_flags(e, rules);
                self.flags[e] |= inherited;
                if !is_dir { self.add_to_ancestors(parent, 0, 1); }
                if record as usize >= self.by_record.len() {
                    let needed = record as usize + 1;
                    if needed > self.by_record.capacity() {
                        self.by_record.reserve_exact(needed - self.by_record.len() + self.by_record.len() / 32 + 4096);
                    }
                    self.by_record.resize(needed, NONE);
                }
                self.by_record[record as usize] = e as u32;
                e
            }
        };

        let attributes = change.info.map(|(_, _, a)| a).unwrap_or(change.attributes);
        let mut flags = self.flags[entry] & !(HIDDEN | SYSTEM);
        if attributes & 2 != 0 { flags |= HIDDEN; }
        if attributes & 4 != 0 { flags |= SYSTEM; }
        self.flags[entry] = flags;

        if let Some((size, modified, _)) = change.info {
            self.modified[entry] = modified;
            if flags & DIR == 0 {
                let delta = size as i64 - self.size[entry] as i64;
                self.size[entry] = size;
                self.add_to_ancestors(self.parent[entry], delta, 0);
            }
        }
        true
    }

    fn remove_record(&mut self, record: u64) -> bool {
        let Some(e) = self.entry_for_record(record) else { return false };
        let e = e as usize;
        let (bytes, files) = (self.size[e] as i64, self.files[e] as i64);
        self.add_to_ancestors(self.parent[e], -bytes, -files);
        self.flags[e] |= DELETED;
        self.by_record[record as usize] = NONE;
        self.garbage += self.name_len[e] as usize;
        self.deleted += 1;
        true
    }

    /// Whether compaction would pay off (a tenth of entries or names are dead).
    pub fn needs_compaction(&self) -> bool {
        self.deleted * 10 > self.len() || self.garbage * 10 > self.names.len()
    }

    /// Drops tombstones and dead name bytes, renumbering entries.
    pub fn compact(&mut self) {
        let n = self.len();
        let mut remap = vec![NONE; n];
        let mut count = 0u32;
        for (r, flags) in remap.iter_mut().zip(&self.flags) {
            if flags & DELETED == 0 { *r = count; count += 1; }
        }
        let mut next = Index::with_capacity(self.letter, count as usize, self.names.len() - self.garbage, remap[self.root as usize]);
        for i in 0..n {
            if remap[i] == NONE { continue; }
            let p = remap[self.parent[i] as usize];
            let parent = if p == NONE { next.root } else { p };
            let start = self.name_off[i] as usize;
            let name = &self.names[start..start + self.name_len[i] as usize];
            let e = next.push(name, parent, self.size[i], self.modified[i], self.flags[i], self.record[i]);
            next.files[e as usize] = self.files[i];
        }
        next.rebuild_record_map();
        *self = next;
    }
}

/// A small drive for tests: `C:\Games\Mods\a.zip` (1000 bytes), `C:\Games\b.txt` (24) and `C:\node_modules\x.js` (10).
#[cfg(test)]
pub(crate) mod fixture {
    use super::*;
    use crate::settings::{Rules, Settings};

    pub const GAMES: u64 = 100;
    pub const MODS: u64 = 101;
    pub const NODE_MODULES: u64 = 102;
    pub const A_ZIP: u64 = 200;
    pub const B_TXT: u64 = 201;
    pub const X_JS: u64 = 202;

    pub fn rules() -> Rules { Rules::from(&Settings::default()) }

    pub fn sample() -> Index {
        let mut index = Index::with_capacity('C', 8, 64, 0);
        index.push(b"", 0, 0, 0, DIR, ROOT_RECORD as u32);
        let games = index.push(b"Games", 0, 0, 0, DIR, GAMES as u32);
        let mods = index.push(b"Mods", games, 0, 0, DIR, MODS as u32);
        let node = index.push(b"node_modules", 0, 0, 0, DIR, NODE_MODULES as u32);
        index.push(b"a.zip", mods, 1000, 20, 0, A_ZIP as u32);
        index.push(b"b.txt", games, 24, 30, 0, B_TXT as u32);
        index.push(b"x.js", node, 10, 10, 0, X_JS as u32);
        index.rebuild_record_map();
        index.refresh(&rules());
        index
    }

    pub fn entry(index: &Index, record: u64) -> usize { index.entry_for_record(record).unwrap() as usize }
}

#[cfg(test)]
mod tests {
    use super::fixture::*;
    use super::*;
    use crate::ntfs::Change;

    fn change(record: u64, parent: u64, reason: u32, name: &str, size: u64) -> Change {
        Change { file_reference: record, record, parent, reason, attributes: 0, name: name.into(), info: Some((size, 99, 0)) }
    }

    fn folder_change(record: u64, parent: u64, reason: u32, name: &str) -> Change {
        Change { attributes: 0x10, info: Some((0, 99, 0x10)), ..change(record, parent, reason, name, 0) }
    }

    #[test]
    fn refresh_adds_up_folders_and_marks_noisy_places() {
        let index = sample();
        assert_eq!(index.size[index.root as usize], 1034);
        assert_eq!(index.files[index.root as usize], 3);
        assert_eq!(index.size[entry(&index, GAMES)], 1024);
        assert_eq!(index.files[entry(&index, GAMES)], 2);
        assert_ne!(index.flags[entry(&index, X_JS)] & NOISY, 0, "inherited from node_modules");
        assert_eq!(index.flags[entry(&index, A_ZIP)] & NOISY, 0);
        assert_eq!(index.path(entry(&index, A_ZIP)), r"C:\Games\Mods\a.zip");
    }

    #[test]
    fn the_ascii_flag_follows_the_name_and_comes_back_after_a_load() {
        let mut index = sample();
        let rules = rules();
        assert_ne!(index.flags[entry(&index, A_ZIP)] & ASCII, 0);
        assert!(index.apply(&change(A_ZIP, MODS, REASON_RENAME_NEW, "ä.zip", 1000), &rules));
        assert_eq!(index.flags[entry(&index, A_ZIP)] & ASCII, 0, "renamed outside ASCII");
        assert!(index.apply(&change(A_ZIP, MODS, REASON_RENAME_NEW, "a.zip", 1000), &rules));
        assert_ne!(index.flags[entry(&index, A_ZIP)] & ASCII, 0);
        // A snapshot from an older build has no ASCII bits.
        for flags in &mut index.flags { *flags &= !ASCII; }
        index.refresh(&rules);
        assert!((0..index.len()).all(|i| index.flags[i] & ASCII != 0));
    }

    #[test]
    fn excluded_folder_is_flagged_but_still_counts() {
        let mut index = sample();
        let settings = crate::settings::Settings { excluded: vec![r"C:\Games\Mods".into()], ..Default::default() };
        index.refresh(&crate::settings::Rules::from(&settings));
        assert_ne!(index.flags[entry(&index, A_ZIP)] & EXCLUDED, 0);
        assert_eq!(index.flags[entry(&index, B_TXT)] & EXCLUDED, 0);
        assert_eq!(index.size[index.root as usize], 1034);
    }

    #[test]
    fn create_grow_move_and_delete_keep_totals() {
        let mut index = sample();
        let rules = rules();
        let root = index.root as usize;

        assert!(index.apply(&change(300, MODS, REASON_CREATE | REASON_CLOSE, "c.zip", 500), &rules));
        assert_eq!(index.size[entry(&index, MODS)], 1500);
        assert_eq!(index.files[entry(&index, MODS)], 2);
        assert_eq!((index.size[root], index.files[root]), (1534, 4));

        assert!(index.apply(&change(300, MODS, 0x2 | REASON_CLOSE, "c.zip", 800), &rules));
        assert_eq!(index.size[entry(&index, MODS)], 1800);
        assert_eq!(index.size[root], 1834);

        assert!(index.apply(&change(300, GAMES, REASON_RENAME_NEW, "d.zip", 800), &rules));
        assert_eq!(index.size[entry(&index, MODS)], 1000);
        assert_eq!(index.size[entry(&index, GAMES)], 1824);
        assert_eq!(index.path(entry(&index, 300)), r"C:\Games\d.zip");
        assert_eq!(index.size[root], 1834, "a move inside the drive doesn't change its total");

        assert!(index.apply(&change(300, GAMES, REASON_DELETE, "", 0), &rules));
        assert_eq!(index.entry_for_record(300), None);
        assert_eq!((index.size[root], index.files[root]), (1034, 3));
        assert_eq!(index.live(), index.len() - 1);
    }

    #[test]
    fn moving_a_folder_moves_its_totals() {
        let mut index = sample();
        let rules = rules();
        assert!(index.apply(&folder_change(MODS, NODE_MODULES, REASON_RENAME_NEW, "Mods"), &rules));
        assert_eq!(index.size[entry(&index, GAMES)], 24);
        assert_eq!(index.files[entry(&index, GAMES)], 1);
        assert_eq!(index.size[entry(&index, NODE_MODULES)], 1010);
        assert_eq!(index.files[entry(&index, NODE_MODULES)], 2);
        assert_ne!(index.flags[entry(&index, MODS)] & NOISY, 0, "the folder itself takes its new place's flag");
    }

    #[test]
    fn changes_outside_the_index_are_ignored_or_dropped() {
        let mut index = sample();
        let rules = rules();
        // A create in a folder that isn't indexed (one this user can't list) is ignored.
        assert!(!index.apply(&change(301, 9_999, REASON_CREATE, "secret", 5), &rules));
        // NTFS metafiles and \$Extend are never indexed.
        assert!(!index.apply(&change(7, ROOT_RECORD as u64, REASON_CREATE, "$Boot", 5), &rules));
        assert!(!index.apply(&change(302, EXTEND_RECORD as u64, REASON_CREATE, "x", 5), &rules));
        // A known file moved somewhere that isn't indexed (\$Extend\$Deleted for a file deleted while open) is removed.
        assert!(index.apply(&change(A_ZIP, 9_999, REASON_RENAME_NEW, "0005000000276C86", 1000), &rules));
        assert_eq!(index.entry_for_record(A_ZIP), None);
        assert_eq!(index.size[index.root as usize], 34);
        // A change to a file the index doesn't know, without a create or rename, is ignored.
        assert!(!index.apply(&change(303, GAMES, 0x2, "y", 5), &rules));
    }

    #[test]
    fn records_past_the_record_map_grow_it() {
        let mut index = sample();
        assert!(index.apply(&change(50_000, GAMES, REASON_CREATE | REASON_CLOSE, "far.bin", 1), &rules()));
        assert_eq!(index.path(entry(&index, 50_000)), r"C:\Games\far.bin");
    }

    #[test]
    fn compaction_drops_tombstones_and_keeps_totals_and_paths() {
        let mut index = sample();
        let rules = rules();
        index.apply(&change(B_TXT, GAMES, REASON_DELETE, "", 0), &rules);
        index.apply(&change(A_ZIP, MODS, REASON_RENAME_NEW, "renamed-to-a-longer-name.zip", 1000), &rules);
        let (size, files) = (index.size[index.root as usize], index.files[index.root as usize]);
        index.compact();
        assert_eq!(index.deleted, 0);
        assert_eq!(index.garbage, 0);
        assert_eq!(index.len(), 6);
        assert_eq!((index.size[index.root as usize], index.files[index.root as usize]), (size, files));
        assert_eq!(index.path(entry(&index, A_ZIP)), r"C:\Games\Mods\renamed-to-a-longer-name.zip");
        assert_eq!(index.entry_for_record(B_TXT), None);
    }

    #[test]
    fn resolve_finds_paths_in_any_case() {
        let index = sample();
        assert_eq!(index.resolve("c:"), Some(index.root));
        assert_eq!(index.resolve(r"C:\"), Some(index.root));
        assert_eq!(index.resolve(r"c:/games/MODS/A.ZIP").map(|e| e as usize), Some(entry(&index, A_ZIP)));
        assert_eq!(index.resolve(r"C:\Games\nope"), None);
        assert_eq!(index.resolve(r"D:\Games"), None);
        assert!(index.is_under(entry(&index, A_ZIP), entry(&index, GAMES) as u32));
        assert!(!index.is_under(entry(&index, X_JS), entry(&index, GAMES) as u32));
        let mut kids: Vec<_> = index.children(entry(&index, GAMES) as u32).into_iter().map(|k| index.name(k as usize).to_owned()).collect();
        kids.sort();
        assert_eq!(kids, ["Mods", "b.txt"]);
    }
}
