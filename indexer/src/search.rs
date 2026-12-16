//! Name search over every volume: a parallel scan, case-insensitive, substring and word-start matches only.
//!
//! Every query word must appear in the name or in a folder above it, and at least one in the name itself, so
//! "dragon tooltips" finds `D:\Dragon Age Mods\Detailed Tooltips-248`. Ranking (from the probe's findings): exact name,
//! then name start, word start, anywhere; folders first; noisy places (node_modules, AppData, Windows, ...) and
//! hidden/system entries pushed down; shorter names and shallower paths first. With several words, the typed order earns
//! a bonus: the words in that order (folders above, then the name), and more when they're next to each other in the name.
//! Never letter by letter (measured as noise at this scale); a leading `*` (the launcher's loose search) is ignored.
//! A path fragment matches adjacent folders and the beginning of the result's name.
//!
//! Filters can come as fields or inside the query text: `*.zip` / `ext:zip,rar`, `file:` / `folder:`, `in:D:\Mods`
//! (`in:"D:\My Mods"` with spaces), and `sort:size` / `sort:modified`.

use std::sync::atomic::{AtomicU32, AtomicUsize, Ordering};

use crate::index::{Index, ASCII, DELETED, DIR, EXCLUDED, HIDDEN, NOISY, SYSTEM};

#[derive(Clone, Copy)]
pub struct Hit {
    /// What the results are sorted by (the score, a size or a time).
    pub key: i64,
    pub score: i32,
    pub volume: usize,
    pub entry: u32,
    /// The best-matching word's position in the name, in UTF-16 units, for highlighting.
    pub highlight: (u32, u32),
}

pub struct Outcome {
    pub hits: Vec<Hit>,
    pub matches: usize,
}

/// Queries shorter than this (letters, spaces not counted) return nothing unless a filter narrows them: at 3.8 M entries
/// they're all noise.
pub const MIN_QUERY: usize = 3;
const MAX_TERMS: usize = 8;

#[derive(Clone, Copy, PartialEq, Debug)]
pub enum Kind { Any, File, Folder }

#[derive(Clone, Copy, PartialEq, Debug)]
pub enum Sort { Score, Size, Modified }

impl Sort {
    /// The name in a search reply's `effectiveSort`.
    pub fn name(self) -> &'static str {
        match self { Sort::Score => "score", Sort::Size => "size", Sort::Modified => "modified" }
    }
}

struct PathParents {
    names: Vec<String>,
    /// A leading separator marks the start of the first folder name.
    starts_at_boundary: bool,
}

pub struct Request {
    /// Longest first (it filters best and decides the highlight).
    pub terms: Vec<String>,
    /// The same words in the typed order, for the order bonus.
    pub ordered: Vec<String>,
    /// A path fragment's folders in the typed order, with `terms` holding the final component.
    path_parents: Option<PathParents>,
    pub kind: Kind,
    /// Lower-case extensions without the dot.
    pub exts: Vec<String>,
    /// A folder to search under (a path); resolved by the engine.
    pub scope: Option<String>,
    pub sort: Sort,
    pub hidden: bool,
}

impl Request {
    /// What the results are really sorted by: without words there's no relevance, so the biggest come first.
    pub fn effective_sort(&self) -> Sort {
        if self.terms.is_empty() && self.sort == Sort::Score { Sort::Size } else { self.sort }
    }
}

/// Splits query text into words and the filters written into it.
pub fn parse(text: &str, hidden: bool) -> Request {
    let mut request = Request { terms: Vec::new(), ordered: Vec::new(), path_parents: None, kind: Kind::Any, exts: Vec::new(), scope: None, sort: Sort::Score, hidden };
    if let Some((leaf, parents, folder)) = path_fragment(text) {
        request.terms.push(leaf);
        request.path_parents = Some(parents);
        if folder { request.kind = Kind::Folder; }
        return request;
    }
    for token in tokens(text) {
        let lower = token.to_lowercase();
        if let Some(list) = lower.strip_prefix("ext:") {
            request.exts.extend(list.split(',').map(|e| e.trim_start_matches('.').to_string()).filter(|e| !e.is_empty()));
        } else if let Some(ext) = lower.strip_prefix("*.") {
            if !ext.is_empty() && !ext.contains(['*', '?']) { request.exts.push(ext.to_string()); }
        } else if lower == "file:" || lower == "kind:file" {
            request.kind = Kind::File;
        } else if lower == "folder:" || lower == "kind:folder" {
            request.kind = Kind::Folder;
        } else if lower.starts_with("in:") && token.len() > 3 {
            request.scope = Some(token[3..].trim_matches('"').to_string());
        } else if let Some(sort) = lower.strip_prefix("sort:") {
            request.sort = match sort { "size" => Sort::Size, "modified" | "date" => Sort::Modified, _ => Sort::Score };
        } else if let Some(word) = lower.strip_prefix('*') {
            // The launcher's loose prefix (`*base tfs`, `* base`): words match in any order here anyway.
            let word = word.trim_start_matches('*');
            if !word.is_empty() && request.terms.len() < MAX_TERMS { request.terms.push(word.to_string()); }
        } else if request.terms.len() < MAX_TERMS {
            request.terms.push(lower);
        }
    }
    request.ordered = request.terms.clone();
    // The longest word first: it filters best and decides the highlight.
    request.terms.sort_by_key(|t| std::cmp::Reverse(t.len()));
    request
}

/// A relative fragment pasted as a whole query. Spaces inside folder names are literal.
fn path_fragment(text: &str) -> Option<(String, PathParents, bool)> {
    let text = text.trim();
    let text = text.strip_prefix('"').and_then(|text| text.strip_suffix('"')).unwrap_or(text);
    let separators = ['\\', '/'];
    if !text.contains(separators) || text.contains([':', '"', '<', '>', '|', '?', '*'])
        || text.chars().any(char::is_control) { return None; }
    let starts_at_boundary = text.starts_with(separators);
    let text = text.strip_prefix(separators).unwrap_or(text);
    if text.starts_with(separators) { return None; } // UNC path
    let mut parts: Vec<_> = text.split(separators).filter(|part| !part.is_empty()).collect();
    if parts.iter().any(|part| matches!(*part, "." | "..")) { return None; }
    let leaf = parts.pop()?.to_lowercase();
    let parents = PathParents { names: parts.into_iter().map(str::to_lowercase).collect(), starts_at_boundary };
    Some((leaf, parents, text.ends_with(separators)))
}

/// Whitespace-separated tokens; `"…"` keeps spaces (only `in:"…"` needs it).
fn tokens(text: &str) -> Vec<String> {
    let mut out = Vec::new();
    let mut current = String::new();
    let mut quoted = false;
    for c in text.chars() {
        match c {
            '"' => { quoted = !quoted; current.push(c); }
            c if c.is_whitespace() && !quoted => { if !current.is_empty() { out.push(std::mem::take(&mut current)); } }
            c => current.push(c),
        }
    }
    if !current.is_empty() { out.push(current); }
    out
}

pub fn lower_into(buffer: &mut String, name: &str) {
    buffer.clear();
    if name.is_ascii() {
        buffer.push_str(name);
        buffer.make_ascii_lowercase();
    } else {
        for c in name.chars() { buffer.extend(c.to_lowercase()); }
    }
}

/// A lower-case query word, ready to find in names without copying them. `str::find` sets up its searcher on every call,
/// which was the biggest cost of a scan (about 8 ms per word over 2 M names).
struct Needle {
    bytes: Box<[u8]>,
    /// Per byte, 0x20 when it's an ASCII lower-case letter: `b | fold == byte` then also accepts the upper-case letter.
    fold: Box<[u8]>,
}

impl Needle {
    fn new(word: &str) -> Needle {
        let bytes: Box<[u8]> = word.as_bytes().into();
        let fold = bytes.iter().map(|b| if b.is_ascii_lowercase() { 0x20 } else { 0 }).collect();
        Needle { bytes, fold }
    }

    #[inline]
    fn matches_at(&self, hay: &[u8], at: usize) -> bool {
        hay[at..at + self.bytes.len()].iter().zip(self.fold.iter().zip(self.bytes.iter())).all(|(&h, (&f, &b))| h | f == b)
    }

    /// Where the word first appears in `hay`, as `hay.to_lowercase().find(word)` would say. `hay` must be ASCII or
    /// already lower-case: only ASCII upper case is folded (no other character lower-cases to ASCII upper case).
    /// Looks for the first byte eight at a time; every candidate is checked in full, so a false candidate costs only time.
    #[inline]
    fn find(&self, hay: &[u8]) -> Option<usize> {
        const ONES: u64 = 0x0101_0101_0101_0101;
        const HIGHS: u64 = 0x8080_8080_8080_8080;
        let n = self.bytes.len();
        if n == 0 { return Some(0); }
        if n > hay.len() { return None; }
        let last_start = hay.len() - n;
        let (first, first_fold) = (ONES * self.bytes[0] as u64, ONES * self.fold[0] as u64);
        let mut at = 0;
        while at + 8 <= hay.len() {
            let word = u64::from_le_bytes(hay[at..at + 8].try_into().unwrap());
            let x = (word | first_fold) ^ first;
            // A high bit for every zero byte (the first exactly; ones after it may be false).
            let mut zeros = x.wrapping_sub(ONES) & !x & HIGHS;
            while zeros != 0 {
                let candidate = at + (zeros.trailing_zeros() / 8) as usize;
                if candidate > last_start { return None; }
                if self.matches_at(hay, candidate) { return Some(candidate); }
                zeros &= zeros - 1;
            }
            at += 8;
        }
        let (first, first_fold) = (self.bytes[0], self.fold[0]);
        (at..=last_start).find(|&at| hay[at] | first_fold == first && self.matches_at(hay, at))
    }

    #[inline]
    fn starts(&self, hay: &[u8]) -> bool { hay.len() >= self.bytes.len() && self.matches_at(hay, 0) }
}

/// Which of a query's words appear in each folder's name or a folder above it (below the root), worked out once per folder
/// and query instead of once per matching entry. A slot is 0 until known, then `KNOWN | levels << 8 | words`, where
/// `levels` counts the folders from this one up to the root.
struct FolderWords {
    slots: Vec<u32>,
}

const KNOWN: u32 = 1 << 31;
const LEVELS_MAX: u32 = (KNOWN >> 8) - 1;
/// `ancestors_lower` looks at most this many folders up; deeper paths take that slow route so the results stay the same.
const ANCESTORS_MAX: u32 = 512;

const _: () = assert!(size_of::<AtomicU32>() == size_of::<u32>() && align_of::<AtomicU32>() == align_of::<u32>());

impl FolderWords {
    fn new(len: usize) -> FolderWords {
        // A zeroed allocation: cheap even at millions of entries (a big one is fresh pages from the OS, already zero).
        FolderWords { slots: vec![0u32; len] }
    }

    fn slots(&self) -> &[AtomicU32] {
        // SAFETY: AtomicU32 has the same size, alignment and bit validity as u32 (asserted above), the borrow keeps the
        // Vec alive and unmoved, and every access while it's shared goes through these atomics.
        unsafe { std::slice::from_raw_parts(self.slots.as_ptr().cast::<AtomicU32>(), self.slots.len()) }
    }

    /// The words in `folder`'s path (itself and above, below the root), or None when that path is deeper than
    /// `ANCESTORS_MAX` or doesn't reach the root.
    fn of(&self, index: &Index, folder: u32, needles: &[Needle], chain: &mut Vec<u32>, buffer: &mut String) -> Option<u32> {
        let slots = self.slots();
        chain.clear();
        let mut at = folder;
        let (mut words, mut levels) = loop {
            if at == index.root { break (0, 0); }
            let slot = slots[at as usize].load(Ordering::Relaxed);
            if slot & KNOWN != 0 { break (slot & 0xFF, (slot >> 8) & LEVELS_MAX); }
            if chain.len() > ANCESTORS_MAX as usize { return None; }
            chain.push(at);
            at = index.parent[at as usize];
        };
        for &f in chain.iter().rev() {
            let name = index.name(f as usize);
            let hay = if index.flags[f as usize] & ASCII != 0 { name.as_bytes() } else { lower_into(buffer, name); buffer.as_bytes() };
            for (k, needle) in needles.iter().enumerate() {
                if words & (1 << k) == 0 && needle.find(hay).is_some() { words |= 1 << k; }
            }
            levels = (levels + 1).min(LEVELS_MAX);
            // Racing threads store the same value.
            slots[f as usize].store(KNOWN | levels << 8 | words, Ordering::Relaxed);
        }
        (levels <= ANCESTORS_MAX).then_some(words)
    }
}

fn ancestors_lower(index: &Index, entry: usize, out: &mut String) {
    out.clear();
    let mut at = index.parent[entry];
    for _ in 0..512 {
        if at == index.root { break; }
        out.push('\\');
        for c in index.name(at as usize).chars() { out.extend(c.to_lowercase()); }
        at = index.parent[at as usize];
    }
}

/// Each separator corresponds to a folder boundary. An unmarked first component may start within a folder name.
fn path_parents_match(index: &Index, entry: usize, parents: &PathParents, buffer: &mut String) -> bool {
    let mut at = index.parent[entry];
    for (position, part) in parents.names.iter().enumerate().rev() {
        if at == index.root { return false; }
        lower_into(buffer, index.name(at as usize));
        if position == 0 && !parents.starts_at_boundary { return buffer.ends_with(part.as_str()); }
        if buffer.as_str() != part { return false; }
        at = index.parent[at as usize];
    }
    true
}

fn utf16_len(s: &str) -> u32 { s.encode_utf16().count() as u32 }

const MAX_ORDER_BONUS: i32 = 100;

/// The typed-order bonus for a hit with several words: +60 when they come in the typed order (folders from the top, then
/// the name), +40 more when, in the name, each follows the one before with only separators between. `folders` is the
/// lower-case folders above, nearest first (`ancestors_lower`), when some word isn't in the name.
pub(crate) fn order_bonus(ordered: &[String], name: &str, folders: Option<&str>) -> i32 {
    // Each word's place: (folder rank, offset, end in the name); the name ranks after every folder.
    let mut previous: Option<(i64, usize, Option<usize>)> = None;
    let mut adjacent = true;
    for term in ordered {
        let place = if let Some(at) = name.find(term.as_str()) {
            (i64::MAX, at, Some(at + term.len()))
        } else {
            let path = folders.unwrap_or("");
            let Some(at) = path.find(term.as_str()) else { return 0 };
            // `path` starts at the parent; one more backslash before a word is one folder further up.
            (-(path[..at].matches('\\').count() as i64), at, None)
        };
        if let Some((rank, offset, end)) = previous {
            if (place.0, place.1) <= (rank, offset) { return 0; }
            adjacent &= match (end, place.2) {
                (Some(end), Some(_)) => end <= place.1 && !name[end..place.1].bytes().any(|b| b.is_ascii_alphanumeric()),
                _ => false,
            };
        }
        previous = Some(place);
    }
    if adjacent { MAX_ORDER_BONUS } else { 60 }
}

/// A file name's extension, lower-cased into `buffer` (empty when there is none).
pub fn extension_into<'a>(name: &str, buffer: &'a mut [u8; 16]) -> &'a [u8] {
    let Some(dot) = name.rfind('.') else { return &buffer[..0] };
    let ext = &name.as_bytes()[dot + 1..];
    if ext.is_empty() || ext.len() > buffer.len() || dot == 0 { return &buffer[..0]; }
    for (k, b) in ext.iter().enumerate() { buffer[k] = b.to_ascii_lowercase(); }
    &buffer[..ext.len()]
}

/// Runs `body(state, volume, index, entry)` over every entry of every index on all CPU threads; returns each thread's state.
pub fn parallel<T: Send>(indexes: &[&Index], init: impl Fn() -> T + Sync, body: impl Fn(&mut T, usize, &Index, usize) + Sync) -> Vec<T> {
    let threads = std::thread::available_parallelism().map(|n| n.get()).unwrap_or(4);
    let mut tasks = Vec::new();
    for (v, index) in indexes.iter().enumerate() {
        let step = index.len().div_ceil(threads * 4).max(1);
        let mut start = 0;
        while start < index.len() {
            tasks.push((v, start, (start + step).min(index.len())));
            start += step;
        }
    }
    let next = AtomicUsize::new(0);
    std::thread::scope(|scope| {
        let workers: Vec<_> = (0..threads.min(tasks.len()).max(1)).map(|_| scope.spawn(|| {
            let mut state = init();
            loop {
                let t = next.fetch_add(1, Ordering::Relaxed);
                let Some(&(v, start, end)) = tasks.get(t) else { break };
                for i in start..end { body(&mut state, v, indexes[v], i); }
            }
            state
        })).collect();
        workers.into_iter().map(|w| w.join().unwrap()).collect()
    })
}

/// Keeps the `limit` hits with the highest keys, sorted.
pub fn keep_top(best: &mut Vec<Hit>, hit: Hit, limit: usize) {
    if best.len() < limit || hit.key > best[best.len() - 1].key {
        let pos = best.partition_point(|h| h.key >= hit.key);
        best.insert(pos, hit);
        best.truncate(limit);
    }
}

pub fn merge(results: Vec<(Vec<Hit>, usize)>, limit: usize) -> Outcome {
    let mut hits: Vec<Hit> = results.iter().flat_map(|(b, _)| b.iter().copied()).collect();
    hits.sort_by(|a, b| b.key.cmp(&a.key).then(a.volume.cmp(&b.volume)).then(a.entry.cmp(&b.entry)));
    hits.truncate(limit);
    Outcome { hits, matches: results.iter().map(|(_, m)| m).sum() }
}

/// `scope`: only under this (volume, entry).
pub fn search(indexes: &[&Index], request: &Request, scope: Option<(usize, u32)>, limit: usize) -> Outcome {
    let terms = &request.terms;
    let parents = request.path_parents.iter().flat_map(|path| &path.names);
    let letters: usize = terms.iter().chain(parents).map(|t| t.chars().count()).sum();
    let filtered = !request.exts.is_empty() || scope.is_some();
    if limit == 0 || (letters < MIN_QUERY && !filtered) || (terms.is_empty() && !filtered) {
        return Outcome { hits: Vec::new(), matches: 0 };
    }
    // Without words there's no relevance; list the biggest first.
    let sort = request.effective_sort();
    let needles: Vec<Needle> = terms.iter().map(|t| Needle::new(t)).collect();
    // A word with a backslash can span folders in `ancestors_lower`'s path, so it can't be looked up folder by folder.
    let folder_words: Vec<Option<FolderWords>> = indexes.iter().map(|index| {
        (terms.len() > 1 && request.path_parents.is_none() && !terms.iter().any(|t| t.contains('\\')))
            .then(|| FolderWords::new(index.len()))
    }).collect();

    let results = parallel(indexes, || (Vec::<Hit>::with_capacity(limit + 1), 0usize, String::new(), String::new(), Vec::new()),
        |(best, matches, name, path, chain), v, index, i| {
            let flags = index.flags[i];
            if flags & (DELETED | EXCLUDED) != 0 || i as u32 == index.root { return; }
            if !request.hidden && flags & (HIDDEN | SYSTEM) != 0 { return; }
            let is_dir = flags & DIR != 0;
            match request.kind {
                Kind::File if is_dir => return,
                Kind::Folder if !is_dir => return,
                _ => {}
            }
            if !request.exts.is_empty() {
                if is_dir { return; }
                let mut buffer = [0u8; 16];
                let ext = extension_into(index.name(i), &mut buffer);
                if !request.exts.iter().any(|e| e.as_bytes() == ext) { return; }
            }
            if let Some((sv, se)) = scope && (sv != v || !index.is_under(i, se)) { return; }

            let mut score = 0i32;
            let mut highlight = (0, 0);
            let mut missing = 0u32;
            // ASCII names are matched as they are (the needles fold case); others are lower-cased first, as before.
            let raw = index.name(i);
            let ascii = flags & ASCII != 0;
            if !terms.is_empty() {
                let hay: &str = if ascii { raw } else { lower_into(name, raw); name };
                let (k, at) = if let Some(parents) = &request.path_parents {
                    if !needles[0].starts(hay.as_bytes()) || !path_parents_match(index, i, parents, path) { return; }
                    (0, 0)
                } else {
                    let mut first: Option<(usize, usize)> = None;
                    for (k, needle) in needles.iter().enumerate() {
                        match needle.find(hay.as_bytes()) {
                            Some(at) => if first.is_none() { first = Some((k, at)); },
                            None => missing |= 1 << k,
                        }
                    }
                    let Some(first) = first else { return };
                    first
                };
                if missing != 0 {
                    let parent = index.parent[i];
                    let known = match &folder_words[v] {
                        Some(_) if parent == index.root => Some(0),
                        Some(words) => words.of(index, parent, &needles, chain, path),
                        None => None,
                    };
                    match known {
                        Some(words) => if missing & !words != 0 { return; },
                        None => {
                            ancestors_lower(index, i, path);
                            if terms.iter().enumerate().any(|(j, term)| missing & (1 << j) != 0 && !path.contains(term.as_str())) { return; }
                        }
                    }
                }
                let term = &terms[k];
                let bytes = hay.as_bytes();
                score = if hay.len() == term.len() { 1000 }
                    else if at == 0 { 800 }
                    else if !bytes[at - 1].is_ascii_alphanumeric() { 600 }
                    else { 400 };
                if missing == 0 && terms.len() > 1 { score += 100; }
                score -= (hay.len().min(120) / 2) as i32;
                highlight = (utf16_len(&hay[..at]), utf16_len(term));
            }
            *matches += 1;
            if is_dir { score += 100; }
            if flags & NOISY != 0 { score -= 350; }
            if flags & (HIDDEN | SYSTEM) != 0 { score -= 200; }

            // The order bonus only for a hit that could still make the top N (a broad query matches tens of thousands).
            let ordered = terms.len() > 1;
            let mut bonus = || {
                if ascii { lower_into(name, raw); }
                if missing != 0 { ancestors_lower(index, i, path); }
                order_bonus(&request.ordered, name, if missing != 0 { Some(path.as_str()) } else { None })
            };
            let key = match sort {
                Sort::Score => {
                    if best.len() == limit && (score + if ordered { MAX_ORDER_BONUS } else { 0 }) as i64 <= best[limit - 1].key { return; }
                    if ordered { score += bonus(); }
                    if best.len() == limit && (score as i64) <= best[limit - 1].key { return; }
                    score -= 4 * index.depth(i).min(30) as i32;
                    score as i64
                }
                Sort::Size | Sort::Modified => {
                    if ordered { score += bonus(); }
                    if sort == Sort::Size { index.size[i] as i64 } else { index.modified[i] as i64 }
                }
            };
            keep_top(best, Hit { key, score, volume: v, entry: i as u32, highlight }, limit);
        });
    merge(results.into_iter().map(|(b, m, ..)| (b, m)).collect(), limit)
}

#[cfg(test)]
#[path = "search_reference.rs"]
mod reference;

#[cfg(test)]
mod tests {
    use super::*;
    use crate::index::fixture::{entry, sample, A_ZIP, B_TXT, MODS, X_JS};

    #[test]
    fn parse_reads_filters_out_of_the_text() {
        let r = parse(r#"Dragon *.ZIP ext:.rar,7z folder: in:"D:\My Mods" sort:size tooltips"#, true);
        assert_eq!(r.terms, ["tooltips", "dragon"], "lower-cased, longest first");
        assert_eq!(r.exts, ["zip", "rar", "7z"]);
        assert_eq!(r.kind, Kind::Folder);
        assert_eq!(r.scope.as_deref(), Some(r"D:\My Mods"));
        assert_eq!(r.sort, Sort::Size);
        assert!(r.hidden);

        let r = parse("*base TFS", true);
        assert_eq!(r.terms, ["base", "tfs"], "the loose * is dropped");
        assert_eq!(r.ordered, ["base", "tfs"], "the typed order is kept");
        assert_eq!(parse("* base", true).terms, ["base"]);
        assert_eq!(parse("*.zip", true).exts, ["zip"], "*.ext is still the extension filter");

        let r = parse("file: sort:date *. *.t?t", false);
        assert_eq!((r.kind, r.sort), (Kind::File, Sort::Modified));
        assert!(r.exts.is_empty() && r.terms.is_empty() && !r.hidden);
        assert_eq!(parse("a b c d e f g h i j", true).terms.len(), MAX_TERMS);
    }

    #[test]
    fn short_queries_need_a_filter() {
        let index = sample();
        assert!(search(&[&index], &parse("zi", true), None, 10).hits.is_empty());
        let outcome = search(&[&index], &parse("*.zip", true), None, 10);
        assert_eq!(outcome.hits.iter().map(|h| h.entry as usize).collect::<Vec<_>>(), [entry(&index, A_ZIP)]);
    }

    #[test]
    fn ranks_exact_names_and_folders_first_and_finds_words_in_folders() {
        let index = sample();
        let hits = search(&[&index], &parse("mods", true), None, 10).hits;
        assert_eq!(hits[0].entry as usize, entry(&index, MODS), "an exact folder name comes first");
        assert_eq!(hits[0].highlight, (0, 4));

        // "games txt": "txt" in the name, "games" in a folder above it.
        let hits = search(&[&index], &parse("games txt", true), None, 10).hits;
        assert_eq!(hits.iter().map(|h| h.entry as usize).collect::<Vec<_>>(), [entry(&index, B_TXT)]);

        // A noisy place is pushed down.
        let hits = search(&[&index], &parse(".js", true), None, 10).hits;
        assert_eq!(hits[0].entry as usize, entry(&index, X_JS));
        assert!(hits[0].score <= 400 - 350, "the noisy penalty applies");
    }

    #[test]
    fn path_fragments_match_consecutive_folders_and_the_start_of_the_name() {
        let mut index = Index::with_capacity('C', 12, 256, 0);
        index.push(b"", 0, 0, 0, DIR, crate::ntfs::ROOT_RECORD as u32);
        let project = index.push(b"Example Project", 0, 0, 0, DIR, 100);
        let tools = index.push(b"Tools", project, 0, 0, DIR, 101);
        let wanted = index.push(b"Release Notes.txt", tools, 0, 0, 0, 102);
        index.push(b"Old Release Notes.txt", tools, 0, 0, 0, 103);
        let archive = index.push(b"Archive", project, 0, 0, DIR, 104);
        let archived_tools = index.push(b"Tools", archive, 0, 0, DIR, 105);
        index.push(b"Release Notes.txt", archived_tools, 0, 0, 0, 106);
        index.push(b"Release Notes.txt", project, 0, 0, 0, 107);
        index.rebuild_record_map();
        index.refresh(&crate::index::fixture::rules());

        for query in [r"Example Project\Tools\Release Notes.txt", "project/tools/Release Notes", r#""Project\\Tools\Release""#] {
            let outcome = search(&[&index], &parse(query, true), None, 1);
            assert_eq!(outcome.matches, 1, "{query}");
            assert_eq!(outcome.hits[0].entry, wanted, "{query}");
            assert_eq!(outcome.hits[0].highlight.0, 0, "the highlight starts at the file name");
        }
        assert_eq!(search(&[&index], &parse(r"project\tools\r", true), None, 1).hits[0].highlight, (0, 1));
        for query in [r"\Example Project\Tools\Release Notes.txt", "/Example Project/Tools/Release Notes"] {
            assert_eq!(search(&[&index], &parse(query, true), None, 1).hits[0].entry, wanted, "{query}");
        }
        assert_eq!(search(&[&index], &parse(r"\Project\Tools\Release", true), None, 1).matches, 0,
            "a leading separator marks the first folder boundary");
        assert_eq!(search(&[&index], &parse(r"Tools\Project\Release", true), None, 1).matches, 0);
        assert_eq!(search(&[&index], &parse("Release Notes.txt", true), None, 10).matches, 4);
    }

    #[test]
    fn a_trailing_separator_finds_the_folder_and_rooted_paths_keep_their_existing_syntax() {
        let index = sample();
        let outcome = search(&[&index], &parse(r"Games\Mods\", true), None, 5);
        assert_eq!(outcome.matches, 1);
        assert_eq!(outcome.hits[0].entry as usize, entry(&index, MODS));
        for rooted in [r"C:\Games\Mods", r".\Games\Mods", r"\\server\share\Mods", "//server/share/Mods", r#"in:"C:\Games\Mods""#] {
            assert!(parse(rooted, true).path_parents.is_none(), "{rooted}");
        }
    }

    #[test]
    fn words_in_the_typed_order_rank_higher() {
        let mut index = Index::with_capacity('C', 8, 128, 0);
        index.push(b"", 0, 0, 0, DIR, crate::ntfs::ROOT_RECORD as u32);
        let reversed = index.push(b"a base tfs.txt", 0, 0, 0, 0, 100);
        let ordered = index.push(b"a tfs base.txt", 0, 0, 0, 0, 101);
        let apart = index.push(b"a tfs b base.txt", 0, 0, 0, 0, 102);
        index.rebuild_record_map();
        index.refresh(&crate::index::fixture::rules());

        let hits = search(&[&index], &parse("tfs base", true), None, 10).hits;
        assert_eq!(hits.iter().map(|h| h.entry).collect::<Vec<_>>(), [ordered, apart, reversed],
            "next to each other, then in order, then reversed");
        assert_eq!(hits[0].score - hits[2].score, 100, "the full bonus over a reversed name of the same length");
    }

    #[test]
    fn the_order_bonus_counts_folders_from_the_top() {
        let words = |w: &[&str]| w.iter().map(|s| s.to_string()).collect::<Vec<_>>();
        // D:\Dragon Age Mods\Detailed Tooltips: the folders above come nearest first.
        assert_eq!(order_bonus(&words(&["dragon", "tooltips"]), "detailed tooltips", Some(r"\dragon age mods")), 60);
        assert_eq!(order_bonus(&words(&["tooltips", "dragon"]), "detailed tooltips", Some(r"\dragon age mods")), 0);
        assert_eq!(order_bonus(&words(&["games", "mods"]), "a.zip", Some(r"\mods\games")), 60, "the higher folder first");
        assert_eq!(order_bonus(&words(&["mods", "games"]), "a.zip", Some(r"\mods\games")), 0);
        assert_eq!(order_bonus(&words(&["tfs", "base"]), "tfs-base", None), 100);
    }

    #[test]
    fn needles_find_what_lowercase_find_finds() {
        let hays = ["", "a", "Tooltips", "detailed TOOLTIPS-248.zip", "aaaaaaaab", "xxxxxxxtoo", "toolTIPStooltips", "a.b-c d_e",
            "Café über STRASSE", "\u{212A}elvin İzmir", "日本語 launcher.CS", "launcher search cs launcher search cs", "ab\u{0}ab"];
        let words = ["a", "b", "ab", "too", "tooltips", "ips", "s", "cs", "café", "über", "kelvin", "i̇zmir", "日本", ".cs",
            "-c d", "\u{0}", "aaaaaaaab", "launcher search cs launcher"];
        for hay in hays {
            for pad in 0..10 {
                let hay = format!("{}{hay}", "z".repeat(pad));
                let lower = hay.to_lowercase();
                let input = if hay.is_ascii() { hay.as_bytes() } else { lower.as_bytes() };
                for word in words {
                    let needle = Needle::new(word);
                    assert_eq!(needle.find(input), lower.find(word), "{word:?} in {hay:?}");
                    assert_eq!(needle.starts(input), lower.starts_with(word), "{word:?} starts {hay:?}");
                }
            }
        }
    }

    #[test]
    fn scope_and_kind_filters_apply() {
        let index = sample();
        let games = index.resolve(r"C:\Games").unwrap();
        let mut request = parse("*.zip", true);
        request.kind = Kind::File;
        assert_eq!(search(&[&index], &request, Some((0, games)), 10).hits.len(), 1);
        let node = index.resolve(r"C:\node_modules").unwrap();
        assert!(search(&[&index], &request, Some((0, node)), 10).hits.is_empty());
        request.kind = Kind::Folder;
        assert!(search(&[&index], &request, None, 10).hits.is_empty(), "extensions only match files");
    }
}
