//! GlazeIndex's settings, `%LOCALAPPDATA%\GlazeIndex\settings.json`. GlazeIndex owns the file; clients change it through
//! the pipe (`settings.set`, `drive`, `exclude`), and every change is logged with who made it.

use std::path::Path;

use serde::{Deserialize, Serialize};

pub const DEFAULT_DEMOTED: &[&str] = &["node_modules", ".git", ".svn", ".hg", "appdata", "__pycache__", "site-packages",
    ".cargo", ".rustup", ".nuget", ".npm", ".gradle", ".m2", ".vs", ".venv", "$recycle.bin", "system volume information"];
pub const DEFAULT_DEMOTED_AT_ROOT: &[&str] = &["windows", "programdata", "recovery", "$windows.~ws", "$windows.~bt",
    "$winreagent", "msocache"];

#[derive(Serialize, Deserialize, Clone, PartialEq, Debug)]
#[serde(default)]
pub struct Settings {
    pub version: u32,
    /// Drives to index, by volume serial (8 hex digits). Nothing is indexed until a drive is turned on.
    pub drives: Vec<DriveSetting>,
    /// Folders whose contents never show (search, space map); their size still counts in their parents.
    pub excluded: Vec<String>,
    /// Folder names that push everything under them down in search, anywhere on a drive.
    pub demoted: Vec<String>,
    /// The same, only directly under a drive's root (Windows, ProgramData, ...).
    pub demoted_at_root: Vec<String>,
    /// Hidden and system files and folders show in search (pushed down) when true.
    pub search_hidden: bool,
}

#[derive(Serialize, Deserialize, Clone, PartialEq, Debug)]
pub struct DriveSetting {
    pub serial: String,
    /// The letter it had when last seen; informational only.
    #[serde(default)]
    pub label: String,
    pub enabled: bool,
}

impl Default for Settings {
    fn default() -> Self {
        Settings {
            version: 1,
            drives: Vec::new(),
            excluded: Vec::new(),
            demoted: DEFAULT_DEMOTED.iter().map(|s| s.to_string()).collect(),
            demoted_at_root: DEFAULT_DEMOTED_AT_ROOT.iter().map(|s| s.to_string()).collect(),
            search_hidden: true,
        }
    }
}

pub fn serial_text(serial: u32) -> String {
    format!("{serial:08X}")
}

/// What reading `settings.json` found.
#[derive(Debug)]
pub enum Loaded {
    Missing,
    Read(Settings),
    /// Read, but some values were wrong (wrong type, a bad serial or path) and fell back to their defaults or were
    /// dropped; the names of the fields that changed.
    Repaired(Settings, Vec<String>),
    /// Not JSON at all (or unreadable): the file is left alone.
    Unreadable(String),
}

impl Settings {
    /// Reads the file field by field, so one wrong value doesn't throw away every other choice.
    pub fn load(path: &Path) -> Loaded {
        let text = match std::fs::read_to_string(path) {
            Ok(t) => t,
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Loaded::Missing,
            Err(e) => return Loaded::Unreadable(format!("can't read {}: {e}", path.display())),
        };
        let value: serde_json::Value = match serde_json::from_str(text.trim_start_matches('\u{feff}')) {
            Ok(v) => v,
            Err(e) => return Loaded::Unreadable(format!("{} is not valid JSON: {e}", path.display())),
        };
        let Some(fields) = value.as_object() else { return Loaded::Unreadable(format!("{} is not a JSON object", path.display())) };
        let mut settings = Settings::default();
        let mut repaired = Vec::new();
        fn field<T: serde::de::DeserializeOwned>(value: &serde_json::Value, name: &str, slot: &mut T, repaired: &mut Vec<String>) {
            match serde_json::from_value(value.clone()) {
                Ok(v) => *slot = v,
                Err(_) => repaired.push(name.to_owned()),
            }
        }
        for (key, value) in fields {
            match key.as_str() {
                "version" => field(value, key, &mut settings.version, &mut repaired),
                "drives" => match value.as_array() {
                    Some(items) => settings.drives = items.iter().enumerate().filter_map(|(k, item)| {
                        serde_json::from_value(item.clone()).map_err(|_| repaired.push(format!("drives[{k}]"))).ok()
                    }).collect(),
                    None => repaired.push(key.clone()),
                },
                "excluded" => field(value, key, &mut settings.excluded, &mut repaired),
                "demoted" => field(value, key, &mut settings.demoted, &mut repaired),
                "demoted_at_root" => field(value, key, &mut settings.demoted_at_root, &mut repaired),
                "search_hidden" => field(value, key, &mut settings.search_hidden, &mut repaired),
                _ => {} // keys of older versions (create_journals) and unknown ones
            }
        }
        repaired.extend(settings.drop_invalid());
        settings.normalize().expect("valid after drop_invalid");
        if repaired.is_empty() { Loaded::Read(settings) } else { Loaded::Repaired(settings, repaired) }
    }

    /// Drops the entries `normalize` would refuse; returns where they were.
    fn drop_invalid(&mut self) -> Vec<String> {
        let mut dropped = Vec::new();
        self.drives.retain(|d| {
            let s = d.serial.trim();
            let ok = s.len() == 8 && u32::from_str_radix(s, 16).is_ok();
            if !ok { dropped.push(format!("drives ({})", d.serial)); }
            ok
        });
        self.excluded.retain(|p| {
            let ok = normalize_path(p).is_some();
            if !ok { dropped.push(format!("excluded ({p})")); }
            ok
        });
        for (name, list) in [("demoted", &mut self.demoted), ("demoted_at_root", &mut self.demoted_at_root)] {
            list.retain(|n| {
                let ok = !n.trim().is_empty() && !n.contains(['\\', '/']);
                if !ok { dropped.push(format!("{name} ({n})")); }
                ok
            });
        }
        dropped
    }

    /// Written to a temp file, flushed to disk, then renamed over the old one, so a power cut leaves either file whole.
    pub fn save(&self, path: &Path) -> Result<(), String> {
        use std::io::Write;
        let temp = path.with_extension("json.tmp");
        let text = serde_json::to_string_pretty(self).map_err(|e| e.to_string())?;
        let written = std::fs::File::create(&temp).and_then(|mut file| {
            file.write_all(text.as_bytes())?;
            file.sync_all()
        });
        if let Err(e) = written {
            let _ = std::fs::remove_file(&temp);
            return Err(format!("can't write {}: {e}", temp.display()));
        }
        std::fs::rename(&temp, path).map_err(|e| format!("can't replace {}: {e}", path.display()))
    }

    pub fn drive_enabled(&self, serial: u32) -> bool {
        let s = serial_text(serial);
        self.drives.iter().any(|d| d.enabled && d.serial.eq_ignore_ascii_case(&s))
    }

    pub fn set_drive(&mut self, serial: u32, letter: char, enabled: bool) {
        let s = serial_text(serial);
        let label = format!("{letter}:");
        match self.drives.iter_mut().find(|d| d.serial.eq_ignore_ascii_case(&s)) {
            Some(d) => { d.enabled = enabled; d.label = label; }
            None => self.drives.push(DriveSetting { serial: s, label, enabled }),
        }
    }

    /// Checks and tidies the values a client sent: paths absolute and without a trailing backslash, no duplicates.
    pub fn normalize(&mut self) -> Result<(), String> {
        for d in &mut self.drives {
            d.serial = d.serial.trim().to_ascii_uppercase();
            if d.serial.len() != 8 || u32::from_str_radix(&d.serial, 16).is_err() {
                return Err(format!("drive serial \"{}\" isn't 8 hex digits", d.serial));
            }
        }
        dedup(&mut self.drives, |d| d.serial.clone());
        let mut excluded = Vec::new();
        for p in &self.excluded {
            excluded.push(normalize_path(p).ok_or_else(|| format!("excluded path \"{p}\" must be a folder like D:\\Private (to skip a whole drive, turn the drive off)"))?);
        }
        dedup(&mut excluded, |p| p.to_lowercase());
        self.excluded = excluded;
        for list in [&mut self.demoted, &mut self.demoted_at_root] {
            for n in list.iter_mut() { *n = n.trim().to_string(); }
            if let Some(bad) = list.iter().find(|n| n.is_empty() || n.contains(['\\', '/'])) {
                return Err(format!("\"{bad}\" isn't a folder name"));
            }
            dedup(list, |n| n.to_lowercase());
        }
        Ok(())
    }
}

fn dedup<T>(list: &mut Vec<T>, key: impl Fn(&T) -> String) {
    let mut seen = std::collections::HashSet::new();
    list.retain(|item| seen.insert(key(item)));
}

/// `d:/Games/` -> `D:\Games`. None for anything that isn't a folder below a drive root.
pub fn normalize_path(path: &str) -> Option<String> {
    let p = path.trim().replace('/', "\\");
    let p = p.trim_end_matches('\\');
    let bytes = p.as_bytes();
    if bytes.len() < 4 || !bytes[0].is_ascii_alphabetic() || bytes[1] != b':' || bytes[2] != b'\\' { return None; }
    if p[3..].split('\\').any(|c| c.is_empty() || c == "." || c == "..") { return None; }
    Some(format!("{}{}", (bytes[0] as char).to_ascii_uppercase(), &p[1..]))
}

/// The lower-cased rules the index applies (from the settings).
#[derive(Default)]
pub struct Rules {
    pub demoted: Vec<String>,
    pub demoted_at_root: Vec<String>,
    /// Lower-cased excluded paths.
    pub excluded: Vec<String>,
}

impl Rules {
    pub fn from(settings: &Settings) -> Rules {
        Rules {
            demoted: settings.demoted.iter().map(|s| s.to_lowercase()).collect(),
            demoted_at_root: settings.demoted_at_root.iter().map(|s| s.to_lowercase()).collect(),
            excluded: settings.excluded.iter().map(|s| s.to_lowercase()).collect(),
        }
    }

    pub fn demotes(&self, name: &str, at_root: bool) -> bool {
        self.demoted.iter().any(|n| name.eq_ignore_ascii_case(n)) || (at_root && self.demoted_at_root.iter().any(|n| name.eq_ignore_ascii_case(n)))
    }

    /// Excluded paths on one drive, lower-cased.
    pub fn excluded_on(&self, letter: char) -> impl Iterator<Item = &str> {
        let prefix = format!("{}:\\", letter.to_ascii_lowercase());
        self.excluded.iter().filter(move |p| p.starts_with(&prefix)).map(String::as_str)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn normalize_path_accepts_folders_below_a_root_only() {
        assert_eq!(normalize_path(" d:/Games/Mods/ ").as_deref(), Some(r"D:\Games\Mods"));
        assert_eq!(normalize_path(r"C:\Users\me").as_deref(), Some(r"C:\Users\me"));
        for bad in ["", "D:", r"D:\", "Games", r"\\server\share", r"D:\a\..\b", r"D:\a\\b", r"1:\x"] {
            assert_eq!(normalize_path(bad), None, "{bad}");
        }
    }

    #[test]
    fn normalize_tidies_and_rejects() {
        let mut s = Settings {
            drives: vec![
                DriveSetting { serial: " 3c9474d9 ".into(), label: "C:".into(), enabled: true },
                DriveSetting { serial: "3C9474D9".into(), label: "C:".into(), enabled: false },
            ],
            excluded: vec![r"c:\private\".into(), r"C:\Private".into()],
            demoted: vec![" build ".into(), "Build".into()],
            ..Default::default()
        };
        s.normalize().unwrap();
        assert_eq!(s.drives.len(), 1);
        assert_eq!(s.drives[0].serial, "3C9474D9");
        assert!(s.drive_enabled(0x3C94_74D9));
        assert_eq!(s.excluded, [r"C:\private"]);
        assert_eq!(s.demoted, ["build"]);

        let mut bad = Settings { drives: vec![DriveSetting { serial: "XYZ".into(), label: String::new(), enabled: true }], ..Default::default() };
        assert!(bad.normalize().is_err());
        let mut bad = Settings { excluded: vec!["D:".into()], ..Default::default() };
        assert!(bad.normalize().is_err());
        let mut bad = Settings { demoted: vec![r"a\b".into()], ..Default::default() };
        assert!(bad.normalize().is_err());
    }

    #[test]
    fn set_drive_adds_or_updates_by_serial() {
        let mut s = Settings::default();
        s.set_drive(0xAB, 'E', true);
        s.set_drive(0xAB, 'F', false);
        assert_eq!(s.drives.len(), 1);
        assert_eq!((s.drives[0].serial.as_str(), s.drives[0].label.as_str(), s.drives[0].enabled), ("000000AB", "F:", false));
    }

    #[test]
    fn rules_match_names_in_any_case() {
        let s = Settings { excluded: vec![r"D:\Private".into()], ..Default::default() };
        let rules = Rules::from(&s);
        assert!(rules.demotes("Node_Modules", false));
        assert!(rules.demotes("Windows", true));
        assert!(!rules.demotes("Windows", false));
        assert_eq!(rules.excluded_on('d').collect::<Vec<_>>(), [r"d:\private"]);
        assert_eq!(rules.excluded_on('C').count(), 0);
    }

    fn temp_file(name: &str, text: Option<&str>) -> std::path::PathBuf {
        let dir = std::env::temp_dir().join(format!("glazeindex-test-{}-settings-{name}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("settings.json");
        if let Some(text) = text { std::fs::write(&path, text).unwrap(); }
        path
    }

    #[test]
    fn load_reads_saved_settings_and_ignores_old_keys() {
        let path = temp_file("read", None);
        assert!(matches!(Settings::load(&path), Loaded::Missing));
        let mut s = Settings::default();
        s.set_drive(0x3C94_74D9, 'C', true);
        s.excluded = vec![r"C:\Private".into()];
        s.save(&path).unwrap();
        assert!(!path.with_extension("json.tmp").exists());
        match Settings::load(&path) { Loaded::Read(read) => assert_eq!(read, s), other => panic!("{other:?}") }

        // A file from the service era, with a BOM and its create_journals key.
        std::fs::write(&path, "\u{feff}{\"drives\":[{\"serial\":\"0000ABCD\",\"enabled\":true}],\"create_journals\":false}").unwrap();
        match Settings::load(&path) {
            Loaded::Read(read) => { assert!(read.drive_enabled(0xABCD)); assert!(read.search_hidden); }
            other => panic!("{other:?}"),
        }
        let _ = std::fs::remove_dir_all(path.parent().unwrap());
    }

    #[test]
    fn one_wrong_value_doesnt_reset_the_rest() {
        let path = temp_file("repair", Some(r#"{
            "drives": [{"serial":"3C9474D9","enabled":true}, {"serial":"nope","enabled":true}, 42],
            "excluded": ["D:\\Private", "relative"],
            "demoted": "not a list",
            "search_hidden": false
        }"#));
        match Settings::load(&path) {
            Loaded::Repaired(s, fields) => {
                assert!(s.drive_enabled(0x3C94_74D9));
                assert_eq!(s.drives.len(), 1);
                assert_eq!(s.excluded, [r"D:\Private"]);
                assert_eq!(s.demoted, Settings::default().demoted, "back to the default");
                assert!(!s.search_hidden, "kept");
                assert_eq!(fields.len(), 4, "{fields:?}");
            }
            other => panic!("{other:?}"),
        }
        let _ = std::fs::remove_dir_all(path.parent().unwrap());
    }

    #[test]
    fn a_file_that_isnt_json_is_unreadable() {
        for (name, text) in [("garbage", "{ drives: oops"), ("empty", ""), ("array", "[1, 2]")] {
            let path = temp_file(name, Some(text));
            assert!(matches!(Settings::load(&path), Loaded::Unreadable(_)), "{name}");
            let _ = std::fs::remove_dir_all(path.parent().unwrap());
        }
    }
}