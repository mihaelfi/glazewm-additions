//! Runs the index: the settings, one worker thread per turned-on drive (load or scan it, then follow its change journal),
//! and the shared state the pipe requests read.

use std::collections::HashMap;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{mpsc, Arc, Mutex, RwLock, Weak};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

use serde_json::{json, Value};

use crate::index::Index;
use crate::ntfs::{self, Change, ReadResult, Volume, REASON_DELETE};
use crate::settings::{serial_text, Loaded, Rules, Settings};
use crate::{log, qos, search, snapshot, volumes, walk, win};

/// The snapshot is written only when the index stops (`--stop`, the session ending, the drive going away) and right
/// after a walk: rewriting tens of MB every few minutes cost gigabytes of disk writes a day. A crash costs a walk.
/// Dead entries are reclaimed in memory this often instead.
const COMPACT_EVERY: Duration = Duration::from_secs(10 * 60);
/// Passed as the journal read's timeout, but Windows waits for a change regardless; stopping cancels the read instead.
const JOURNAL_WAIT_S: u64 = 2;

pub struct VolumeState {
    pub letter: char,
    pub serial: u32,
    pub index: RwLock<Option<Index>>,
    pub state: Mutex<String>,
    stop: AtomicBool,
    /// Set with `stop` when the drive was turned off: its snapshot is deleted, so the worker doesn't save.
    forget: AtomicBool,
    rescan: AtomicBool,
    worker: Mutex<Option<JoinHandle<()>>>,
    /// Windows asks the session window before it removes this drive (a safe eject), so the index can let go of it.
    removal: Mutex<Option<win::DeviceNotify>>,
}

enum Exit { Stopped, Restart }

/// Why a running drive's worker stops.
#[derive(Debug, PartialEq)]
enum StopReason {
    /// Turned off in the settings: its index and snapshot are dropped.
    TurnedOff,
    /// The drive is gone: its snapshot is saved for when it's back.
    Gone,
    /// The drive is present under another letter: saved, then started again under the new one.
    Moved(char),
}

/// What a drive check changes: the running drives (serial and letter) to stop, and the present drives to start.
#[derive(Debug, PartialEq)]
struct Plan {
    stop: Vec<(u32, StopReason)>,
    start: Vec<(u32, char)>,
}

/// Compares the running drives with the present ones and the settings. `released` are drives Windows is removing (their
/// worker already let go), which aren't started again while they're still listed.
fn plan(running: &[(u32, char)], drives: &[volumes::Drive], settings: &Settings, released: &[u32]) -> Plan {
    let mut stop = Vec::new();
    let mut kept = Vec::new();
    for &(serial, letter) in running {
        // The same serial can show under two letters (`subst`); the drive only moved when none of them is the old one.
        let letters: Vec<char> = drives.iter().filter(|d| d.serial == serial).map(|d| d.letter).collect();
        if !settings.drive_enabled(serial) {
            stop.push((serial, StopReason::TurnedOff));
        } else if letters.is_empty() {
            stop.push((serial, StopReason::Gone));
        } else if !letters.contains(&letter) {
            stop.push((serial, StopReason::Moved(letters[0])));
        } else {
            kept.push(serial);
        }
    }
    let mut start: Vec<(u32, char)> = Vec::new();
    for d in drives {
        if d.unsupported.is_some() || !settings.drive_enabled(d.serial) || released.contains(&d.serial) { continue; }
        if kept.contains(&d.serial) || start.iter().any(|&(s, _)| s == d.serial) { continue; }
        start.push((d.serial, d.letter));
    }
    Plan { stop, start }
}

pub struct Engine {
    volumes: RwLock<Vec<Arc<VolumeState>>>,
    settings: Mutex<Settings>,
    /// Held for the whole of a settings change (see `change_settings`).
    updating: Mutex<()>,
    /// The settings file wasn't JSON at start; it's kept as a `.bad-…` copy before the first change overwrites it.
    unreadable_file: AtomicBool,
    rules: RwLock<Arc<Rules>>,
    stop: AtomicBool,
    data: PathBuf,
    settings_path: PathBuf,
    /// The hidden window that hears about drive changes and removals (0 in tests, or when it couldn't be created).
    device_window: isize,
    /// Drives Windows asked to remove: their worker let go, and their removal notice is kept to hear the outcome.
    released: Mutex<Vec<Released>>,
    /// Wakes the thread that checks the drives (`true`: a volume came or went; `false`: some device changed).
    drives_changed: mpsc::Sender<bool>,
}

struct Released {
    serial: u32,
    letter: char,
    notify: win::DeviceNotify,
}

impl Engine {
    pub fn start(base: PathBuf, data: PathBuf, device_window: isize) -> Arc<Engine> {
        let settings_path = base.join("settings.json");
        let mut unreadable = false;
        let settings = match Settings::load(&settings_path) {
            Loaded::Read(s) => s,
            Loaded::Missing => first_settings(&data, &settings_path),
            Loaded::Repaired(s, fields) => {
                let kept = keep_bad_copy(&settings_path).map(|p| format!("; the original is kept as {}", p.display())).unwrap_or_default();
                log!("settings repaired; reset or dropped: {}{kept}", fields.join(", "));
                if let Err(e) = s.save(&settings_path) { log!("settings: {e}"); }
                s
            }
            Loaded::Unreadable(e) => {
                // Left alone until a setting is changed: then it's kept as a .bad- copy and replaced.
                unreadable = true;
                let s = settings_from_snapshots(&data);
                log!("settings: {e}; using defaults with the drives that have snapshots until a setting is changed");
                s
            }
        };
        let (drives_changed, changes) = mpsc::channel();
        let engine = Arc::new(Engine {
            volumes: RwLock::new(Vec::new()),
            rules: RwLock::new(Arc::new(Rules::from(&settings))),
            settings: Mutex::new(settings),
            updating: Mutex::new(()),
            unreadable_file: AtomicBool::new(unreadable),
            stop: AtomicBool::new(false),
            data,
            settings_path,
            device_window,
            released: Mutex::new(Vec::new()),
            drives_changed,
        });
        engine.sync_volumes();
        let weak = Arc::downgrade(&engine);
        let watcher = std::thread::Builder::new().name("drives".into()).spawn(move || watch_drives(&weak, &changes));
        if let Err(e) = watcher { log!("can't start the drive watcher ({e}); drives added later wait for a restart"); }
        engine
    }

    /// A device change from the session window: `volume` when a drive letter came or went.
    pub fn drives_changed(&self, volume: bool) {
        let _ = self.drives_changed.send(volume);
    }

    /// Checks the drives again, one change at a time with the settings.
    fn refresh_drives(self: &Arc<Self>) {
        let _one_at_a_time = self.updating.lock().unwrap();
        self.sync_volumes();
    }

    /// Windows asks to remove the drive behind `notify` (a safe eject): save its index and close every handle on it, or
    /// the eject fails with "device in use". It isn't started again until the removal fails or the drive comes back.
    pub fn removal_requested(&self, notify: isize) {
        let _one_at_a_time = self.updating.lock().unwrap();
        let Some(v) = self.volume_by_notify(notify) else { return };
        log!("{}: Windows is removing the drive; saving and letting go of it", v.letter);
        let kept = v.removal.lock().unwrap().take();
        self.stop_volume(&v, false);
        if let Some(notify) = kept { self.released.lock().unwrap().push(Released { serial: v.serial, letter: v.letter, notify }); }
    }

    /// The removal of the drive behind `notify` was refused or cancelled: index it again.
    pub fn removal_failed(self: &Arc<Self>, notify: isize) {
        let _one_at_a_time = self.updating.lock().unwrap();
        let found = {
            let mut released = self.released.lock().unwrap();
            released.iter().position(|r| r.notify.0 == notify).map(|i| released.remove(i))
        };
        if let Some(r) = found {
            log!("{}: the drive wasn't removed; indexing it again", r.letter);
            drop(r);
            self.sync_volumes();
        }
    }

    /// The drive behind `notify` is gone (removed, or pulled out without an eject).
    pub fn removed(&self, notify: isize) {
        let _one_at_a_time = self.updating.lock().unwrap();
        let mut released = self.released.lock().unwrap();
        if let Some(i) = released.iter().position(|r| r.notify.0 == notify) {
            log!("{}: drive removed", released.remove(i).letter);
            return;
        }
        drop(released);
        if let Some(v) = self.volume_by_notify(notify) {
            log!("{}: the drive went away; indexing stopped", v.letter);
            self.stop_volume(&v, false);
        }
    }

    fn volume_by_notify(&self, notify: isize) -> Option<Arc<VolumeState>> {
        self.volumes.read().unwrap().iter().find(|v| v.removal.lock().unwrap().as_ref().is_some_and(|n| n.0 == notify)).cloned()
    }

    /// Asks Windows to tell the session window before it removes `volume`'s drive (once per drive while it runs).
    fn watch_removal(&self, v: &VolumeState, volume: &Volume) {
        if self.device_window == 0 || v.removal.lock().unwrap().is_some() { return; }
        // Registered without holding the lock, which the session window's thread may want meanwhile; only this drive's
        // worker sets it.
        match win::DeviceNotify::for_handle(self.device_window, volume.handle()) {
            Ok(notify) => *v.removal.lock().unwrap() = Some(notify),
            Err(e) => log!("{}: can't watch for the drive's removal (error {e}); ejecting it may say it's in use", v.letter),
        }
    }

    /// Starts workers for turned-on drives that are present, and stops the others (a drive under a new letter restarts).
    /// Callers hold `updating`, except at start.
    fn sync_volumes(self: &Arc<Self>) {
        if self.stop.load(Ordering::SeqCst) { return; }
        let drives = volumes::detect();
        let settings = self.settings.lock().unwrap().clone();
        let released: Vec<u32> = {
            let mut released = self.released.lock().unwrap();
            // A drive that's gone without a removal notice (or came back) is no longer held back.
            released.retain(|r| drives.iter().any(|d| d.serial == r.serial));
            released.iter().map(|r| r.serial).collect()
        };
        let running: Vec<Arc<VolumeState>> = self.volumes.read().unwrap().clone();
        let running_ids: Vec<(u32, char)> = running.iter().map(|v| (v.serial, v.letter)).collect();
        let plan = plan(&running_ids, &drives, &settings, &released);
        for (serial, reason) in &plan.stop {
            let Some(v) = running.iter().find(|v| v.serial == *serial) else { continue };
            match reason {
                StopReason::TurnedOff => {}
                StopReason::Gone => log!("{}: the drive went away; indexing stopped", v.letter),
                StopReason::Moved(to) => log!("{}: the drive is now {to}:; indexing it again there", v.letter),
            }
            self.stop_volume(v, *reason == StopReason::TurnedOff);
        }
        for (serial, letter) in plan.start {
            let v = Arc::new(VolumeState {
                letter, serial, index: RwLock::new(None), state: Mutex::new("starting".into()),
                stop: AtomicBool::new(false), forget: AtomicBool::new(false), rescan: AtomicBool::new(false), worker: Mutex::new(None),
                removal: Mutex::new(None),
            });
            self.volumes.write().unwrap().push(v.clone());
            let (engine, v2) = (self.clone(), v.clone());
            match std::thread::Builder::new().name(format!("volume {letter}")).spawn(move || engine.run_volume(&v2)) {
                Ok(worker) => {
                    *v.worker.lock().unwrap() = Some(worker);
                    log!("{letter}: indexing on");
                }
                Err(e) => {
                    // Out of threads or memory: leave this drive off rather than end the process; the next settings
                    // change or drive change tries again.
                    self.volumes.write().unwrap().retain(|x| !Arc::ptr_eq(x, &v));
                    log!("{letter}: can't start its worker thread ({e}); indexing stays off for now");
                }
            }
        }
    }

    /// Stops a drive's worker (cancelling a blocked journal read) and drops its index. A drive that went away saves its
    /// snapshot first; `forget` (turned off) deletes it instead.
    fn stop_volume(&self, v: &Arc<VolumeState>, forget: bool) {
        v.forget.store(forget, Ordering::SeqCst);
        v.stop.store(true, Ordering::SeqCst);
        Self::join_workers(std::slice::from_ref(v), Duration::from_secs(25));
        self.volumes.write().unwrap().retain(|x| !Arc::ptr_eq(x, v));
        *v.index.write().unwrap() = None;
        if forget {
            match std::fs::remove_file(snapshot::path_for(&self.data, v.serial)) {
                Ok(()) => log!("{}: indexing off; index and snapshot dropped", v.letter),
                Err(e) if e.kind() == std::io::ErrorKind::NotFound => log!("{}: indexing off; index dropped (it had no snapshot)", v.letter),
                Err(e) => log!("{}: indexing off; index dropped, but its snapshot could not be deleted: {e}", v.letter),
            }
        }
    }

    /// Stops every drive's worker together: each one's blocked journal read is cancelled (a read on a quiet drive waits
    /// for a change regardless of its timeout), repeatedly in case it was between reads, so they save in parallel.
    fn join_workers(volumes: &[Arc<VolumeState>], limit: Duration) {
        use std::os::windows::io::AsRawHandle;
        let workers: Vec<_> = volumes.iter().filter_map(|v| v.worker.lock().unwrap().take()).collect();
        let deadline = Instant::now() + limit;
        while workers.iter().any(|w| !w.is_finished()) && Instant::now() < deadline {
            for w in workers.iter().filter(|w| !w.is_finished()) {
                unsafe { win::CancelSynchronousIo(w.as_raw_handle() as win::Handle) };
            }
            std::thread::sleep(Duration::from_millis(50));
        }
        for w in workers {
            if w.is_finished() { let _ = w.join(); }
        }
    }

    pub fn shutdown(&self) {
        self.stop.store(true, Ordering::SeqCst);
        let running: Vec<Arc<VolumeState>> = self.volumes.read().unwrap().clone();
        Self::join_workers(&running, Duration::from_secs(25));
        log!("stopped");
    }

    fn stopping(&self, v: &VolumeState) -> bool {
        self.stop.load(Ordering::SeqCst) || v.stop.load(Ordering::SeqCst)
    }

    fn set_state(v: &VolumeState, state: &str) {
        *v.state.lock().unwrap() = state.to_owned();
    }

    fn rules(&self) -> Arc<Rules> { self.rules.read().unwrap().clone() }

    fn run_volume(&self, v: &VolumeState) {
        let mut failures = 0u32;
        while !self.stopping(v) {
            match self.follow_volume(v) {
                Ok(Exit::Stopped) => return,
                Ok(Exit::Restart) => failures = 0,
                Err(e) => {
                    failures += 1;
                    log!("{}: {e}", v.letter);
                    Self::set_state(v, &format!("error: {e}"));
                    // Back off: 5 s, 30 s, then every 5 minutes.
                    let wait = match failures { 1 => 5, 2 => 30, _ => 300 };
                    for _ in 0..wait { if self.stopping(v) || v.rescan.load(Ordering::SeqCst) { break; } std::thread::sleep(Duration::from_secs(1)); }
                }
            }
        }
    }

    /// Loads or scans the volume, then applies journal changes until stopped, a rescan is asked for, or the journal is lost.
    fn follow_volume(&self, v: &VolumeState) -> Result<Exit, String> {
        let volume = Volume::open(v.letter)?;
        self.watch_removal(v, &volume);
        let journal = ntfs::open_journal(&volume)?;
        let fresh = v.rescan.swap(false, Ordering::SeqCst);

        let loaded = if fresh { None } else {
            let saved = snapshot::load(&self.data, v.serial, v.letter);
            if saved.is_none() && snapshot::path_for(&self.data, v.serial).exists() {
                log!("{}: the snapshot can't be read (damaged, or from another version); walking the drive", v.letter);
            }
            saved.filter(|s| match snapshot_usable(s.journal_id, s.next_usn, &journal) {
                Ok(()) => true,
                Err(why) => { log!("{}: {why}; walking the drive", v.letter); false }
            })
        };
        let mut next = match loaded {
            Some(mut saved) => {
                saved.index.refresh(&self.rules());
                log!("{}: loaded the snapshot ({} entries); catching up from the journal", v.letter, saved.index.live());
                *v.index.write().unwrap() = Some(saved.index);
                saved.next_usn
            }
            None => {
                Self::set_state(v, "scanning");
                // Changes made during the scan are replayed from here afterwards.
                let start = journal.next_usn;
                qos::background_begin();
                let stop = || self.stopping(v) || v.rescan.load(Ordering::SeqCst);
                let scanned = walk::scan(v.letter, &self.rules(), &stop);
                qos::background_end();
                if self.stopping(v) { return Ok(Exit::Stopped); }
                if v.rescan.load(Ordering::SeqCst) { return Ok(Exit::Restart); }
                let (index, stats) = scanned?;
                let skipped = if stats.skipped > 0 { format!("; {} folders not readable by this user were skipped", stats.skipped) } else { String::new() };
                log!("{}: walked {} entries in {} ms ({:.0} MB){skipped}", v.letter, stats.entries, stats.time.as_millis(), index.memory() as f64 / 1_048_576.0);
                *v.index.write().unwrap() = Some(index);
                self.save(v, journal.id, start);
                start
            }
        };
        Self::set_state(v, "ready");

        let mut buffer = vec![0u8; 256 * 1024];
        let mut dirty = false;
        let mut last_compaction = Instant::now();
        let mut applied = 0u64;
        while !self.stopping(v) {
            let started = Instant::now();
            let (mut changes, after) = match ntfs::read_journal(&volume, journal.id, next, JOURNAL_WAIT_S, &mut buffer) {
                ReadResult::Changes(c, n) => (c, n),
                ReadResult::Lost(e) => {
                    // A read cancelled to stop or rescan (error 995) isn't a lost journal.
                    if self.stopping(v) { break; }
                    if v.rescan.load(Ordering::SeqCst) { return Ok(Exit::Restart); }
                    return Err(format!("{e}; rescanning"));
                }
            };
            if changes.is_empty() {
                // Guard against a journal read that returns at once instead of waiting.
                if started.elapsed() < Duration::from_millis(20) { std::thread::sleep(Duration::from_millis(250)); }
            } else {
                resolve_changes(&volume, &mut changes);
                let rules = self.rules();
                let mut guard = v.index.write().unwrap();
                if let Some(index) = guard.as_mut() {
                    for change in &changes {
                        if index.apply(change, &rules) { dirty = true; applied += 1; }
                    }
                }
            }
            next = after;
            // The snapshot is only written at stop (see `save`); dead entries are reclaimed in memory meanwhile.
            if last_compaction.elapsed() >= COMPACT_EVERY {
                last_compaction = Instant::now();
                if let Some(index) = v.index.write().unwrap().as_mut().filter(|i| i.needs_compaction()) { index.compact(); }
            }
        }
        // Stopped: save, unless the drive was turned off (its snapshot is being deleted).
        if dirty && !v.forget.load(Ordering::SeqCst) {
            log!("{}: {applied} changes applied since the snapshot was loaded or written", v.letter);
            self.save(v, journal.id, next);
        }
        Ok(Exit::Stopped)
    }

    /// Compacts if worthwhile, then writes the snapshot.
    fn save(&self, v: &VolumeState, journal_id: u64, next_usn: i64) {
        {
            let mut guard = v.index.write().unwrap();
            if let Some(index) = guard.as_mut().filter(|i| i.needs_compaction()) { index.compact(); }
        }
        let guard = v.index.read().unwrap();
        let Some(index) = guard.as_ref() else { return };
        let started = Instant::now();
        match snapshot::save(&self.data, v.serial, index, journal_id, next_usn) {
            Ok(bytes) => log!("{}: snapshot saved ({:.0} MB, {} ms)", v.letter, bytes as f64 / 1_048_576.0, started.elapsed().as_millis()),
            Err(e) => log!("{}: snapshot save failed: {e}", v.letter),
        }
    }

    // ---- settings ------------------------------------------------------------------------------------------------

    pub fn settings(&self) -> Settings { self.settings.lock().unwrap().clone() }

    /// Changes the settings: `change` edits a copy of the current ones, then they're validated, saved and applied
    /// (drives turned on start indexing, drives turned off stop with their index and snapshot dropped, changed
    /// exclusions or demoted names are re-applied to every index). Changes run one at a time, so two clients changing
    /// settings together don't drop each other's change or start a drive twice.
    pub fn change_settings(self: &Arc<Self>, who: &str, change: impl FnOnce(&mut Settings) -> Result<(), String>) -> Result<Settings, String> {
        let _one_at_a_time = self.updating.lock().unwrap();
        let old = self.settings();
        let mut new = old.clone();
        change(&mut new)?;
        new.normalize()?;
        if new == old { return Ok(new); }
        if self.unreadable_file.swap(false, Ordering::SeqCst)
            && let Some(copy) = keep_bad_copy(&self.settings_path) {
            log!("settings: kept the unreadable file as {}", copy.display());
        }
        new.save(&self.settings_path)?;
        log!("settings changed by {who}: {}", describe_change(&old, &new));
        *self.settings.lock().unwrap() = new.clone();
        if (old.excluded.clone(), old.demoted.clone(), old.demoted_at_root.clone()) != (new.excluded.clone(), new.demoted.clone(), new.demoted_at_root.clone()) {
            let rules = Arc::new(Rules::from(&new));
            *self.rules.write().unwrap() = rules.clone();
            let started = Instant::now();
            for v in self.volumes.read().unwrap().iter() {
                if let Some(index) = v.index.write().unwrap().as_mut() { index.refresh(&rules); }
            }
            log!("re-applied exclusions and demoted names in {} ms", started.elapsed().as_millis());
        }
        if old.drives != new.drives { self.sync_volumes(); }
        Ok(new)
    }

    /// Throws a drive's index away and scans it again.
    pub fn rescan(&self, letter: char) -> Result<(), String> {
        let v = self.volumes.read().unwrap().iter().find(|v| v.letter.eq_ignore_ascii_case(&letter)).cloned()
            .ok_or_else(|| format!("{letter}: isn't being indexed"))?;
        v.rescan.store(true, Ordering::SeqCst);
        let worker = v.worker.lock().unwrap();
        if let Some(w) = worker.as_ref() {
            use std::os::windows::io::AsRawHandle;
            unsafe { win::CancelSynchronousIo(w.as_raw_handle() as win::Handle) };
        }
        log!("{}: rescan requested", v.letter);
        Ok(())
    }

    // ---- reading ----------------------------------------------------------------------------------------------

    /// Runs `f` with read access to every ready index (and the drive each belongs to).
    pub fn with_indexes<R>(&self, f: impl FnOnce(&[&Index]) -> R) -> R {
        let volumes = self.volumes.read().unwrap().clone();
        let guards: Vec<_> = volumes.iter().map(|v| v.index.read().unwrap()).collect();
        let indexes: Vec<&Index> = guards.iter().filter_map(|g| g.as_ref()).collect();
        f(&indexes)
    }

    pub fn all_ready(&self) -> bool {
        self.volumes.read().unwrap().iter().all(|v| v.index.read().unwrap().is_some())
    }

    pub fn status(&self) -> Value {
        let settings = self.settings();
        let running: HashMap<u32, Arc<VolumeState>> = self.volumes.read().unwrap().iter().map(|v| (v.serial, v.clone())).collect();
        let mut drives = Vec::new();
        let present = volumes::detect();
        for d in &present {
            let (state, entries, memory) = match running.get(&d.serial) {
                Some(v) => {
                    let guard = v.index.read().unwrap();
                    let (entries, memory) = guard.as_ref().map(|i| (i.live(), i.memory())).unwrap_or((0, 0));
                    (v.state.lock().unwrap().clone(), entries, memory)
                }
                None => ((if settings.drive_enabled(d.serial) { "not started" } else { "off" }).to_string(), 0, 0),
            };
            drives.push(json!({
                "drive": format!("{}:", d.letter), "label": d.label, "serial": serial_text(d.serial), "file_system": d.file_system,
                "removable": d.removable, "total": d.total, "free": d.free,
                "enabled": settings.drive_enabled(d.serial), "supported": d.unsupported.is_none(), "reason": d.unsupported,
                "state": state, "entries": entries, "memory": memory,
            }));
        }
        for s in settings.drives.iter().filter(|s| s.enabled) {
            if present.iter().any(|d| serial_text(d.serial) == s.serial) { continue; }
            drives.push(json!({ "drive": s.label, "serial": s.serial, "enabled": true, "state": "not connected" }));
        }
        json!({
            "ok": true,
            "version": crate::version(),
            "build": win::build_time(),
            "private_memory": win::private_memory(),
            "min_query": search::MIN_QUERY,
            "settings_file": self.settings_path.display().to_string(),
            "drives": drives,
        })
    }
}

/// The settings a first start writes: the old Windows service's choices when it left a settings file (moving from the
/// service keeps the drives and folders), otherwise nothing indexed, except that drives with a snapshot stay on.
fn first_settings(data: &std::path::Path, path: &std::path::Path) -> Settings {
    let old = crate::run::old_service_settings();
    if let Loaded::Read(imported) | Loaded::Repaired(imported, _) = Settings::load(&old) {
        match imported.save(path) {
            Ok(()) => log!("settings imported from {} (the GlazeIndex service's): drives {}", old.display(),
                imported.drives.iter().filter(|d| d.enabled).map(|d| d.label.as_str()).collect::<Vec<_>>().join(" ")),
            Err(e) => log!("settings: {e}"),
        }
        return imported;
    }
    let settings = settings_from_snapshots(data);
    match settings.save(path) {
        Ok(()) if settings.drives.is_empty() => log!("settings created; no drive is indexed until one is turned on"),
        Ok(()) => log!("settings created; kept indexing the drives that had snapshots: {}",
            settings.drives.iter().map(|d| d.label.as_str()).collect::<Vec<_>>().join(" ")),
        Err(e) => log!("settings: {e}"),
    }
    settings
}

/// Defaults, with the drives that have a snapshot turned on.
fn settings_from_snapshots(data: &std::path::Path) -> Settings {
    let mut settings = Settings::default();
    let snapshots: Vec<u32> = std::fs::read_dir(data).into_iter().flatten().flatten()
        .filter_map(|e| e.file_name().to_str().and_then(|n| n.strip_prefix("vol-")?.strip_suffix(".glix").map(str::to_owned)))
        .filter_map(|s| u32::from_str_radix(&s, 16).ok())
        .collect();
    let drives = volumes::detect();
    for serial in &snapshots {
        let letter = drives.iter().find(|d| d.serial == *serial).map(|d| d.letter).unwrap_or('?');
        settings.set_drive(*serial, letter, true);
    }
    settings
}

/// The drive watcher: after a device change, waits for a quiet second (Windows sends several messages per change, and a
/// new drive may not answer at once), then checks the drives when a volume came or went or the drive letters changed.
fn watch_drives(engine: &Weak<Engine>, changes: &mpsc::Receiver<bool>) {
    let mut letters = volumes::letters();
    while let Ok(mut volume) = changes.recv() {
        while let Ok(more) = changes.recv_timeout(Duration::from_secs(1)) { volume |= more; }
        let now = volumes::letters();
        if !volume && now == letters { continue; }
        letters = now;
        let Some(engine) = engine.upgrade() else { return };
        engine.refresh_drives();
    }
}

/// Copies a settings file that needed repair to `settings.json.bad-<unix ms>` beside it.
fn keep_bad_copy(path: &std::path::Path) -> Option<PathBuf> {
    let millis = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).ok()?.as_millis();
    let copy = path.with_file_name(format!("{}.bad-{millis}", path.file_name()?.to_string_lossy()));
    std::fs::copy(path, &copy).ok().map(|_| copy)
}

fn describe_change(old: &Settings, new: &Settings) -> String {
    let mut parts = Vec::new();
    for d in &new.drives {
        let before = old.drives.iter().find(|o| o.serial == d.serial).map(|o| o.enabled).unwrap_or(false);
        if before != d.enabled { parts.push(format!("{} {} ({})", if d.enabled { "turned on" } else { "turned off" }, d.label, d.serial)); }
    }
    let list = |a: &Vec<String>, b: &Vec<String>, what: &str, parts: &mut Vec<String>| {
        for x in b.iter().filter(|x| !a.contains(x)) { parts.push(format!("{what} + {x}")); }
        for x in a.iter().filter(|x| !b.contains(x)) { parts.push(format!("{what} - {x}")); }
    };
    list(&old.excluded, &new.excluded, "excluded", &mut parts);
    list(&old.demoted, &new.demoted, "demoted", &mut parts);
    list(&old.demoted_at_root, &new.demoted_at_root, "demoted at root", &mut parts);
    if old.search_hidden != new.search_hidden { parts.push(format!("search_hidden = {}", new.search_hidden)); }
    if parts.is_empty() { "no effective change".into() } else { parts.join("; ") }
}

/// A file's name and its (size, last-write time, attributes).
type FileDetails = (String, (u64, u64, u32));

/// The unprivileged journal's records have no names: looks each changed file up by ID once for its current name, size,
/// time and attributes. Records of files that are already gone again (or that this user can't open) are dropped,
/// except deletes, which only need the record number.
fn resolve_changes(volume: &Volume, changes: &mut Vec<Change>) {
    let mut details: HashMap<u64, Option<FileDetails>> = HashMap::new();
    for c in changes.iter() {
        if c.reason & REASON_DELETE == 0 && !details.contains_key(&c.file_reference) {
            details.insert(c.file_reference, volume.file_details(c.file_reference));
        }
    }
    changes.retain_mut(|c| {
        if c.reason & REASON_DELETE != 0 { return true; }
        match details.get(&c.file_reference) {
            Some(Some((name, info))) => {
                c.name = name.clone();
                c.info = Some(*info);
                true
            }
            _ => false,
        }
    });
}

/// Whether a snapshot saved at `next_usn` of journal `journal_id` can be brought up to date from `journal`, or why not.
fn snapshot_usable(journal_id: u64, next_usn: i64, journal: &ntfs::Journal) -> Result<(), String> {
    if journal_id != journal.id {
        return Err("the change journal was recreated since the snapshot was written".into());
    }
    if next_usn < journal.first_usn {
        return Err(format!("the snapshot is older than the change journal reaches back ({} MB of changes were dropped since)",
            (journal.first_usn - next_usn) / 1_048_576));
    }
    if next_usn > journal.next_usn {
        return Err("the snapshot is ahead of the change journal".into());
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn concurrent_settings_changes_all_land() {
        let base = std::env::temp_dir().join(format!("glazeindex-test-{}-engine-settings", std::process::id()));
        let _ = std::fs::remove_dir_all(&base);
        std::fs::create_dir_all(base.join("data")).unwrap();
        // A settings file with no drive on, so no drive is indexed and nothing is imported.
        Settings::default().save(&base.join("settings.json")).unwrap();
        let engine = Engine::start(base.clone(), base.join("data"), 0);
        let threads: Vec<_> = (0..16).map(|k| {
            let engine = engine.clone();
            std::thread::spawn(move || engine.change_settings("test", |s| { s.excluded.push(format!(r"Z:\Folder{k}")); Ok(()) }).unwrap())
        }).collect();
        for t in threads { t.join().unwrap(); }
        assert_eq!(engine.settings().excluded.len(), 16);
        match Settings::load(&base.join("settings.json")) {
            Loaded::Read(saved) => assert_eq!(saved.excluded.len(), 16),
            other => panic!("{other:?}"),
        }
        assert!(engine.change_settings("test", |s| { s.excluded.push("relative".into()); Ok(()) }).is_err());
        assert_eq!(engine.settings().excluded.len(), 16, "a refused change leaves the settings alone");
        let _ = std::fs::remove_dir_all(&base);
    }
    #[test]
    fn a_snapshot_is_usable_only_inside_the_same_journal() {
        let journal = ntfs::Journal { id: 7, first_usn: 1_000, next_usn: 5_000 };
        assert!(snapshot_usable(7, 1_000, &journal).is_ok());
        assert!(snapshot_usable(7, 5_000, &journal).is_ok(), "nothing changed since");
        assert!(snapshot_usable(8, 2_000, &journal).unwrap_err().contains("recreated"));
        assert!(snapshot_usable(7, 999, &journal).unwrap_err().contains("older"));
        assert!(snapshot_usable(7, 5_001, &journal).unwrap_err().contains("ahead"));
    }

    fn drive(letter: char, serial: u32, file_system: &str) -> volumes::Drive {
        volumes::Drive {
            letter, serial, label: String::new(), file_system: file_system.into(), removable: false, total: 0, free: 0,
            unsupported: (file_system != "NTFS").then(|| "not NTFS".into()),
        }
    }

    fn settings_with(on: &[u32]) -> Settings {
        let mut s = Settings::default();
        for &serial in on { s.set_drive(serial, '?', true); }
        s
    }

    #[test]
    fn a_new_drive_starts_when_it_is_turned_on_and_ntfs() {
        let drives = [drive('C', 1, "NTFS"), drive('E', 2, "NTFS"), drive('F', 3, "exFAT"), drive('G', 4, "NTFS")];
        let p = plan(&[(1, 'C')], &drives, &settings_with(&[1, 2, 3]), &[]);
        assert_eq!(p, Plan { stop: vec![], start: vec![(2, 'E')] }, "C runs, F isn't NTFS, G is off");
    }

    #[test]
    fn running_drives_stop_when_turned_off_gone_or_moved() {
        let drives = [drive('C', 1, "NTFS"), drive('F', 3, "NTFS")];
        let running = [(1, 'C'), (2, 'E'), (3, 'D'), (4, 'G')];
        let p = plan(&running, &drives, &settings_with(&[1, 2, 3]), &[]);
        assert_eq!(p.stop, vec![(2, StopReason::Gone), (3, StopReason::Moved('F')), (4, StopReason::TurnedOff)]);
        assert_eq!(p.start, vec![(3, 'F')], "a moved drive starts again under its new letter");
    }

    #[test]
    fn a_drive_seen_under_two_letters_runs_once() {
        // `subst X: C:\Work` shows C's serial under X too.
        let drives = [drive('C', 1, "NTFS"), drive('X', 1, "NTFS")];
        assert_eq!(plan(&[(1, 'C')], &drives, &settings_with(&[1]), &[]), Plan { stop: vec![], start: vec![] });
        assert_eq!(plan(&[], &drives, &settings_with(&[1]), &[]).start, vec![(1, 'C')]);
    }

    #[test]
    fn a_drive_being_removed_is_not_started_again() {
        let drives = [drive('E', 2, "NTFS")];
        assert!(plan(&[], &drives, &settings_with(&[2]), &[2]).start.is_empty());
        assert_eq!(plan(&[], &drives, &settings_with(&[2]), &[]).start, vec![(2, 'E')]);
    }
}
