//! The search as it was before the faster matching (2026-12-16), kept to prove the results didn't change: the test
//! compares both on a generated index for many queries.

use super::*;
pub(super) fn search_reference(indexes: &[&Index], request: &Request, scope: Option<(usize, u32)>, limit: usize) -> Outcome {
    let terms = &request.terms;
    let parents = request.path_parents.iter().flat_map(|path| &path.names);
    let letters: usize = terms.iter().chain(parents).map(|t| t.chars().count()).sum();
    let filtered = !request.exts.is_empty() || scope.is_some();
    if limit == 0 || (letters < MIN_QUERY && !filtered) || (terms.is_empty() && !filtered) {
        return Outcome { hits: Vec::new(), matches: 0 };
    }
    // Without words there's no relevance; list the biggest first.
    let sort = request.effective_sort();

    let results = parallel(indexes, || (Vec::<Hit>::with_capacity(limit + 1), 0usize, String::new(), String::new()),
        |(best, matches, name, path), v, index, i| {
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
            if !terms.is_empty() {
                lower_into(name, index.name(i));
                let (k, at) = if let Some(parents) = &request.path_parents {
                    if !name.starts_with(terms[0].as_str()) || !path_parents_match(index, i, parents, path) { return; }
                    (0, 0)
                } else {
                    let mut first: Option<(usize, usize)> = None;
                    for (k, term) in terms.iter().enumerate() {
                        match name.find(term.as_str()) {
                            Some(at) => if first.is_none() { first = Some((k, at)); },
                            None => missing |= 1 << k,
                        }
                    }
                    let Some(first) = first else { return };
                    first
                };
                if missing != 0 {
                    ancestors_lower(index, i, path);
                    if terms.iter().enumerate().any(|(j, term)| missing & (1 << j) != 0 && !path.contains(term.as_str())) { return; }
                }
                let term = &terms[k];
                let bytes = name.as_bytes();
                score = if name.len() == term.len() { 1000 }
                    else if at == 0 { 800 }
                    else if !bytes[at - 1].is_ascii_alphanumeric() { 600 }
                    else { 400 };
                if missing == 0 && terms.len() > 1 { score += 100; }
                score -= (name.len().min(120) / 2) as i32;
                highlight = (utf16_len(&name[..at]), utf16_len(term));
            }
            *matches += 1;
            if is_dir { score += 100; }
            if flags & NOISY != 0 { score -= 350; }
            if flags & (HIDDEN | SYSTEM) != 0 { score -= 200; }

            // The order bonus only for a hit that could still make the top N (a broad query matches tens of thousands).
            let ordered = terms.len() > 1;
            let bonus = |name: &str, path: &str| order_bonus(&request.ordered, name, if missing != 0 { Some(path) } else { None });
            let key = match sort {
                Sort::Score => {
                    if best.len() == limit && (score + if ordered { MAX_ORDER_BONUS } else { 0 }) as i64 <= best[limit - 1].key { return; }
                    if ordered { score += bonus(name, path); }
                    if best.len() == limit && (score as i64) <= best[limit - 1].key { return; }
                    score -= 4 * index.depth(i).min(30) as i32;
                    score as i64
                }
                Sort::Size | Sort::Modified => {
                    if ordered { score += bonus(name, path); }
                    if sort == Sort::Size { index.size[i] as i64 } else { index.modified[i] as i64 }
                }
            };
            keep_top(best, Hit { key, score, volume: v, entry: i as u32, highlight }, limit);
        });
    merge(results.into_iter().map(|(b, m, _, _)| (b, m)).collect(), limit)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::index::fixture::rules;

    /// A small xorshift generator, so the index and the queries are the same on every run.
    struct Random(u64);
    impl Random {
        fn next(&mut self) -> u64 { self.0 ^= self.0 << 13; self.0 ^= self.0 >> 7; self.0 ^= self.0 << 17; self.0 }
        fn below(&mut self, n: usize) -> usize { (self.next() % n as u64) as usize }
        fn pick<'a>(&mut self, items: &[&'a str]) -> &'a str { items[self.below(items.len())] }
    }

    const WORDS: &[&str] = &[
        "Launcher", "launcher", "SEARCH", "Search", "src", "Tools", "tools", "tfs", "Base", "BASE", "tooltips", "ToolTips",
        "Program Files", "Microsoft", "node_modules", "AppData", "Windows", ".git", "docs", "cs", "Rep", "Reports", "x",
        "Café", "ÜBER", "über", "Straße", "İzmir", "\u{212A}elvin", "Σίσυφος", "日本語", "glaze", "GlazeLauncher", "Release Notes",
        "Mods", "Detailed Tooltips", "a", "readme", "README", "setup", "Setup",
    ];
    const SEPARATORS: &[&str] = &["", " ", "-", "_", ".", " - "];
    const EXTENSIONS: &[&str] = &["", ".cs", ".txt", ".dll", ".json", ".md", ".ZIP", ".exe", ".Cs"];

    fn name(random: &mut Random, folder: bool) -> String {
        let mut name = random.pick(WORDS).to_string();
        for _ in 0..random.below(3) {
            name.push_str(random.pick(SEPARATORS));
            name.push_str(random.pick(WORDS));
        }
        if !folder { name.push_str(random.pick(EXTENSIONS)); }
        name
    }

    fn generated(letter: char, seed: u64, entries: usize) -> Index {
        let mut random = Random(seed);
        let mut index = Index::with_capacity(letter, entries + 700, entries * 24, 0);
        index.push(b"", 0, 0, 0, DIR, crate::ntfs::ROOT_RECORD as u32);
        let mut folders = vec![0u32];
        let mut record = 100u32;
        let mut add = |index: &mut Index, name: &str, parent: u32, flags: u8, random: &mut Random| {
            record += 1;
            index.push(name.as_bytes(), parent, random.below(1 << 20) as u64, random.below(1 << 30) as u64, flags, record)
        };
        // A path deeper than ancestors_lower looks (512 folders), with matching names at the top and the bottom.
        let mut deep = add(&mut index, "Launcher Deep", 0, DIR, &mut random);
        for level in 0..600 { deep = add(&mut index, if level == 300 { "search" } else { "deep" }, deep, DIR, &mut random); }
        add(&mut index, "cs deep launcher.txt", deep, 0, &mut random);
        add(&mut index, "deep.cs", deep, 0, &mut random);
        for _ in 0..entries {
            let folder = random.below(5) == 0;
            // Mostly under recent folders, so paths get deep.
            let parent = folders[folders.len() - 1 - random.below(folders.len().min(40))];
            let mut flags = if folder { DIR } else { 0 };
            if random.below(20) == 0 { flags |= HIDDEN; }
            if random.below(40) == 0 { flags |= SYSTEM; }
            let entry = add(&mut index, &name(&mut random, folder), parent, flags, &mut random);
            if folder { folders.push(entry); }
        }
        index.rebuild_record_map();
        index.refresh(&rules());
        for i in 1..index.len() {
            if index.flags[i] & DIR == 0 && random.below(50) == 0 { index.flags[i] |= DELETED; index.deleted += 1; }
            if random.below(200) == 0 { index.flags[i] |= EXCLUDED; }
        }
        index
    }

    fn queries(random: &mut Random) -> Vec<String> {
        let mut out: Vec<String> = [
            "tfs base", "base tfs", "tooltips", "glaze launcher", "launcher search cs", "program files microsoft", "rep",
            "src/tools", r"launcher\search", r"\Tools\setup", r"tools\", "/launcher/", r"Program Files\Microsoft\a",
            "café über", "CAFÉ", "straße", "STRASSE", "izmir", "i̇zmir", "kelvin", "\u{212A}elvin", "σίσυφος", "日本",
            "deep launcher", "launcher deep cs", "search cs launcher", "cs", "*base tfs", "* launcher", "*.cs launcher",
            "ext:cs,json search", "file: launcher tools", "folder: tools src", "sort:size readme", "sort:modified setup x",
            r"tools\launcher x:", r"launcher\ search", "notes release", "release notes", "detailed tooltips mods",
            "a b c d e f g h i", "x x", "tfs tfs base", "ex", "ab", "*.zip", "in:C:\\Launcher readme", "",
        ].iter().map(|q| q.to_string()).collect();
        let parts = ["launcher", "search", "tools", "src", "tfs", "base", "tip", "cs", "rep", "ion", "s", "a", ".c", "-b", "über",
            "café", "e ", "ze", "Glaze", "LAUNCHER", "sort:size", "sort:modified", "file:", "folder:", "ext:txt", "*.md"];
        for _ in 0..160 {
            let mut q = String::new();
            for k in 0..1 + random.below(4) {
                if k > 0 { q.push(' '); }
                q.push_str(parts[random.below(parts.len())]);
            }
            out.push(q);
        }
        for _ in 0..40 {
            let sep = if random.below(2) == 0 { '\\' } else { '/' };
            let mut q = if random.below(3) == 0 { sep.to_string() } else { String::new() };
            for k in 0..1 + random.below(3) {
                if k > 0 { q.push(sep); }
                q.push_str(&WORDS[random.below(WORDS.len())].to_lowercase());
            }
            if random.below(4) == 0 { q.push(sep); }
            out.push(q);
        }
        out
    }

    type Row = (i64, i32, usize, u32, (u32, u32));
    fn rows(outcome: &Outcome) -> (Vec<Row>, usize) {
        (outcome.hits.iter().map(|h| (h.key, h.score, h.volume, h.entry, h.highlight)).collect(), outcome.matches)
    }

    #[test]
    fn the_faster_search_finds_exactly_what_the_old_one_did() {
        let c = generated('C', 0x9E37_79B9_7F4A_7C15, 6_000);
        let d = generated('D', 0xD1B5_4A32_D192_ED03, 2_000);
        let indexes = [&c, &d];
        let mut random = Random(0x2545_F491_4F6C_DD1D);
        let scopes = [None, Some((0, c.resolve(r"C:\Launcher Deep").unwrap())), Some((0, c.parent[c.len() - 1])), Some((1, d.parent[d.len() / 2]))];
        let mut compared = 0;
        let mut found = 0;
        for query in queries(&mut random) {
            for hidden in [false, true] {
                let request = parse(&query, hidden);
                for (limit, scope) in [(20, scopes[0]), (1, scopes[0]), (500, scopes[0]), (7, scopes[1 + random.below(3)])] {
                    let new = rows(&search(&indexes, &request, scope, limit));
                    let old = rows(&search_reference(&indexes, &request, scope, limit));
                    assert_eq!(new, old, "query {query:?}, hidden {hidden}, limit {limit}, scope {scope:?}");
                    compared += 1;
                    if new.1 > 0 { found += 1; }
                }
            }
        }
        assert!(compared > 1500 && found > compared / 3, "{found} of {compared} searches found something");
    }
}
