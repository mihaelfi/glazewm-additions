//! GlazeIndex: an Everything-style index of file and folder names and sizes on the drives you turn on, kept current from
//! the NTFS change journal, served over `\\.\pipe\GlazeIndex`. It runs as the logged-on user, without admin: it walks the
//! folders this user can read and keeps its data in %LOCALAPPDATA%\GlazeIndex. See docs/indexer.md.
//!
//!   GlazeIndex --user               start in the background (does nothing if it already runs)
//!   GlazeIndex --user-console       run it in this terminal instead (Enter stops it)
//!   GlazeIndex --stop               save and stop it
//! Requests to the running index (output is JSON):
//!   --status | --settings | --enable D: | --disable D: | --exclude <folder> | --unexclude <folder> | --rescan D:
//!   --search <text> | --children <folder> | --largest [folder] | --types [folder] | --recent [folder]
//!   --request '<json>'              any request, e.g. {"op":"children","path":"D:\\","sort":"name"}

mod api;
mod engine;
mod index;
mod log;
mod ntfs;
mod pipe;
mod query;
mod run;
mod search;
mod settings;
mod snapshot;
mod volumes;
mod walk;
mod win;

use std::io::{Read, Write};

use serde_json::{json, Value};

fn ask(request: &str) -> Result<String, String> {
    let mut pipe = std::fs::OpenOptions::new().read(true).write(true).open(pipe::NAME)
        .map_err(|e| format!("can't reach GlazeIndex on {} (start it with --user): {e}", pipe::NAME))?;
    pipe.write_all(format!("{request}\n").as_bytes()).map_err(|e| e.to_string())?;
    // Read to the end; older servers end the connection with "not connected" (233) instead of a broken pipe.
    let mut reply = Vec::new();
    let mut buffer = [0u8; 64 * 1024];
    loop {
        match pipe.read(&mut buffer) {
            Ok(0) => break,
            Ok(n) => reply.extend_from_slice(&buffer[..n]),
            Err(e) if e.raw_os_error() == Some(233) => break,
            Err(e) => return Err(e.to_string()),
        }
    }
    Ok(String::from_utf8_lossy(&reply).into_owned())
}

/// Sends a JSON request and prints the reply indented.
fn request(value: Value) -> Result<(), String> {
    let reply = ask(&value.to_string())?;
    match serde_json::from_str::<Value>(&reply) {
        Ok(v) => {
            println!("{}", serde_json::to_string_pretty(&v).unwrap_or(reply));
            if v["ok"] == json!(false) { return Err("GlazeIndex refused the request".into()); }
            Ok(())
        }
        Err(_) => { println!("{reply}"); Ok(()) }
    }
}

fn main() {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let arg = |i: usize| args.get(i).cloned();
    let rest = || args[1..].join(" ");
    let path_op = |op: &str| {
        let mut r = json!({ "op": op });
        if let Some(p) = arg(1) { r["path"] = json!(p); }
        request(r)
    };
    let result = match args.first().map(String::as_str) {
        Some(flag @ ("--service" | "--install" | "--uninstall" | "--console")) => Err(format!(
            "{flag}: the Windows service mode was removed; GlazeIndex runs as the user (--user). To move from the service, \
            see \"Moving from the service\" in docs/indexer.md")),
        Some("--user") => run::run(args.iter().any(|a| a == "--detached"), false),
        Some("--user-console") => run::run(true, true),
        Some("--stop") => request(json!({ "op": "quit" })),
        Some("--status") => request(json!({ "op": "status" })),
        Some("--settings") => request(json!({ "op": "settings" })),
        Some(flag @ ("--enable" | "--disable")) => match arg(1) {
            Some(d) => request(json!({ "op": "drive", "drive": d, "enabled": flag == "--enable" })),
            None => Err(format!("{flag} needs a drive, e.g. {flag} D:")),
        },
        Some(flag @ ("--exclude" | "--unexclude")) => match args.get(1) {
            Some(_) => request(json!({ "op": "exclude", "path": rest(), "excluded": flag == "--exclude" })),
            None => Err(format!("{flag} needs a folder")),
        },
        Some("--rescan") => match arg(1) {
            Some(d) => request(json!({ "op": "rescan", "drive": d })),
            None => Err("--rescan needs a drive".into()),
        },
        Some("--search") => request(json!({ "op": "search", "query": rest(), "limit": 20 })),
        Some("--children") => match args.get(1) {
            Some(_) => request(json!({ "op": "children", "path": rest(), "limit": 50 })),
            None => Err("--children needs a folder".into()),
        },
        Some("--largest") => path_op("largest"),
        Some("--types") => path_op("types"),
        Some("--recent") => path_op("recent"),
        Some("--request") => match serde_json::from_str::<Value>(&rest()) {
            Ok(v) => request(v),
            Err(e) => Err(format!("not JSON: {e}")),
        },
        _ => {
            println!("GlazeIndex --user | --user-console | --stop");
            println!("  --status | --settings | --enable D: | --disable D: | --exclude <folder> | --unexclude <folder> | --rescan D:");
            println!("  --search <text> | --children <folder> | --largest [folder] | --types [folder] | --recent [folder] | --request '<json>'");
            Ok(())
        }
    };
    if let Err(e) = result {
        eprintln!("GlazeIndex: {e}");
        std::process::exit(1);
    }
}
