use std::{
    fs::{self, File},
    io::{self, Write},
    path::{Path, PathBuf},
    time::Duration,
};

use serde::{Serialize, de::DeserializeOwned};
use serde_json::Value;

pub fn beside_executable(name: &str) -> Option<PathBuf> {
    std::env::current_exe()
        .ok()
        .map(|exe| exe.with_file_name(name))
}

pub fn read<T: DeserializeOwned>(path: Option<&Path>) -> Option<T> {
    match read_value(path?) {
        Stored::Value(value) => serde_json::from_value(value).ok(),
        _ => None,
    }
}

/// What a state file holds, telling a missing file apart from one that can't be read.
pub enum Stored {
    Missing,
    Value(Value),
    /// The file exists but couldn't be read or isn't JSON; the reason.
    Unreadable(String),
}

pub fn read_value(path: &Path) -> Stored {
    match fs::read_to_string(path) {
        Err(error) if error.kind() == io::ErrorKind::NotFound => Stored::Missing,
        Err(error) => Stored::Unreadable(error.to_string()),
        // Some editors (and PowerShell 5's `-Encoding utf8`) start the file with a BOM.
        Ok(text) => match serde_json::from_str(text.strip_prefix('\u{feff}').unwrap_or(&text)) {
            Ok(value) => Stored::Value(value),
            Err(error) => Stored::Unreadable(error.to_string()),
        },
    }
}

/// Writes through a temporary file and a rename, so a reader never sees half a file.
pub fn write(path: Option<&Path>, value: &impl Serialize) -> io::Result<()> {
    let path = path.ok_or_else(|| io::Error::other("state file path unknown"))?;
    let temp = path.with_extension("json.tmp");
    let result = write_temp(&temp, value).and_then(|()| {
        // An editor or a virus scanner can hold the file for a moment.
        fs::rename(&temp, path).or_else(|_| {
            std::thread::sleep(Duration::from_millis(50));
            fs::rename(&temp, path)
        })
    });
    if result.is_err() {
        let _ = fs::remove_file(&temp);
    }
    result
}

fn write_temp(temp: &Path, value: &impl Serialize) -> io::Result<()> {
    let mut file = File::create(temp)?;
    serde_json::to_writer_pretty(&mut file, value)?;
    file.write_all(b"\n")?;
    file.sync_all()
}
