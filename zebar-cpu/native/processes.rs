//! Per-process CPU, memory and I/O, read for all processes at once with
//! `NtQuerySystemInformation(SystemProcessInformation)`, the call Task Manager
//! uses. One system call per second replaces opening every process.
//!
//! Every second goes into a history window per measure, so the CPU, RAM, Storage and
//! Network panels can show each process's current, average and peak over the history
//! window, including spikes that already ended.

use std::{collections::HashMap, time::Instant};

use serde::Serialize;
use windows::Wdk::System::SystemInformation::{NtQuerySystemInformation, SystemProcessInformation};

use crate::{
    log,
    window::{Summary, Window, hundredths},
};

/// Processes below this share of total CPU are left out of a sample.
const MIN_USAGE: f64 = 0.05;
/// Processes below this many bytes per second of reads plus writes are left out of a sample.
const MIN_IO: u64 = 1024;
/// Processes with a smaller working set are left out of the memory history; none of them make a top list.
const MIN_MEMORY: u64 = 32 * 1024 * 1024;
/// The memory history keeps only this many of the largest working sets each second (about 0.9 MB for 15 minutes;
/// every process over `MIN_MEMORY` would be about 4 MB on a busy PC). The panel shows the top ten.
const MEMORY_KEPT: usize = 40;
/// Processes in a summary; the panels sort them by column and show the top few.
pub const RESPONSE_LIMIT: usize = 40;
const STATUS_INFO_LENGTH_MISMATCH: i32 = 0xC000_0004_u32 as i32;

// Byte offsets in SYSTEM_PROCESS_INFORMATION on 64-bit Windows.
const NEXT_ENTRY: usize = 0;
const CREATE_TIME: usize = 32;
const USER_TIME: usize = 40;
const KERNEL_TIME: usize = 48;
const IMAGE_NAME_LENGTH: usize = 56;
const IMAGE_NAME_BUFFER: usize = 64;
const PROCESS_ID: usize = 80;
const WORKING_SET: usize = 144;
const READ_TRANSFER: usize = 232;
const WRITE_TRANSFER: usize = 240;
/// The fixed part of a record: every field above fits in it.
const RECORD_SIZE: usize = WRITE_TRANSFER + 8;

/// A process instance: the PID plus its creation time, so a reused PID isn't merged with an old process.
type Key = (u32, i64);

/// One process over the history window: the latest second, the mean (seconds it was idle count as zero)
/// and the highest second. CPU and GPU values are percent of the whole, with one decimal.
#[derive(Serialize)]
pub struct HistoryProcess<V> {
    pub name: String,
    pub pid: u32,
    /// When the process started, in Unix milliseconds: with the PID it names this process, not a later one that
    /// reused the PID (`/process/windows` checks both).
    pub started: u64,
    pub current: V,
    pub average: V,
    pub peak: V,
}

#[derive(Serialize)]
pub struct Processes<P> {
    /// Seconds of history the averages cover.
    pub window: usize,
    pub processes: Vec<P>,
}

/// Reads plus writes in bytes per second, with each split into read and write. These are the counters behind
/// Task Manager's "I/O read/write bytes": every read and write call, so files, but also sockets, pipes and devices.
#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct IoProcess {
    name: String,
    pid: u32,
    started: u64,
    current: u64,
    average: u64,
    peak: u64,
    current_read: u64,
    current_write: u64,
    average_read: u64,
    average_write: u64,
    peak_read: u64,
    peak_write: u64,
}

pub struct ProcessSampler {
    cores: f64,
    buffer: Vec<u64>,
    /// CPU time (100 ns units) per process at the previous sample.
    cpu_times: HashMap<Key, u64>,
    sampled_at: Option<Instant>,
    /// Working set per process at the latest sample, every process.
    memory: HashMap<Key, u64>,
    /// Bytes read and written so far per process at the previous sample.
    io_totals: HashMap<Key, (u64, u64)>,
    /// Processes that used CPU each second, in hundredths of a percent of total CPU.
    cpu_history: Window<Key, u16>,
    /// The `MEMORY_KEPT` largest working sets of at least `MIN_MEMORY` each second, in KiB.
    memory_history: Window<Key, u32>,
    /// Processes that read or wrote each second: bytes per second read and written.
    io_history: Window<Key, (u32, u32)>,
    names: HashMap<Key, String>,
    /// A damaged process list was logged already; it is logged once per collector run.
    logged_damage: bool,
}

impl ProcessSampler {
    pub fn new(capacity: usize, cores: usize) -> Self {
        Self {
            cores: cores.max(1) as f64,
            buffer: Vec::new(),
            cpu_times: HashMap::new(),
            sampled_at: None,
            memory: HashMap::new(),
            io_totals: HashMap::new(),
            cpu_history: Window::new(capacity),
            memory_history: Window::new(capacity),
            io_history: Window::new(capacity),
            names: HashMap::new(),
            logged_damage: false,
        }
    }

    pub fn sample(&mut self) {
        if !self.query() {
            return;
        }
        let now = Instant::now();
        // CPU times are in 100 ns units.
        let elapsed = self.sampled_at.map(|at| now.duration_since(at).as_nanos() as f64 / 100.0);
        self.sampled_at = Some(now);

        let mut cpu_times = HashMap::with_capacity(self.cpu_times.len());
        let mut memory = HashMap::with_capacity(self.memory.len());
        let mut usage = Vec::new();
        let mut large = Vec::new();
        let mut io_totals = HashMap::with_capacity(self.io_totals.len());
        let mut io_rates = Vec::new();
        let seconds = elapsed.map(|elapsed| elapsed / 10_000_000.0);
        let bytes = buffer_bytes(&self.buffer);
        let (records, damage) = records(bytes);
        if let Some(damage) = damage
            && !self.logged_damage
        {
            self.logged_damage = true;
            log::write(&format!("process list: {damage}; using the {} records before it", records.len()));
        }
        for record in &records {
            let key = (record.pid, record.create_time);
            // PID 0 is the idle process.
            if record.pid == 0 {
                continue;
            }
            self.names.entry(key).or_insert_with(|| record.image_name(bytes).unwrap_or_default());
            memory.insert(key, record.working_set);
            if record.working_set >= MIN_MEMORY {
                large.push((key, u32::try_from(record.working_set / 1024).unwrap_or(u32::MAX)));
            }
            if let (Some(elapsed), Some(previous)) = (elapsed, self.cpu_times.get(&key)) {
                let share = record.cpu_time.saturating_sub(*previous) as f64 / (elapsed * self.cores) * 100.0;
                if share >= MIN_USAGE {
                    usage.push((key, (share * 100.0).round().min(f64::from(u16::MAX)) as u16));
                }
            }
            cpu_times.insert(key, record.cpu_time);

            if let (Some(seconds), Some(previous)) = (seconds, self.io_totals.get(&key))
                && let Some(rates) = io_rates_between(*previous, record.io, seconds)
            {
                io_rates.push((key, rates));
            }
            io_totals.insert(key, record.io);
        }

        self.cpu_times = cpu_times;
        self.memory = memory;
        self.io_totals = io_totals;
        self.memory_history.push(largest(large, MEMORY_KEPT));
        if elapsed.is_some() {
            self.cpu_history.push(usage);
            self.io_history.push(io_rates);
        }
        self.forget_names();
    }

    /// Keeps names for running processes and for any still in a window.
    fn forget_names(&mut self) {
        let (running, cpu, memory, io) = (&self.cpu_times, &self.cpu_history, &self.memory_history, &self.io_history);
        self.names.retain(|key, _| {
            running.contains_key(key) || cpu.contains(key) || memory.contains(key) || io.contains(key)
        });
    }

    /// The top processes from per-process summaries, ranked by the first summary's average, then its peak.
    fn rank<const N: usize, P>(
        &self,
        summaries: Vec<[Summary<Key>; N]>,
        make: impl Fn(&[Summary<Key>; N], String) -> P,
    ) -> Vec<P> {
        let mut summaries = summaries;
        summaries.sort_unstable_by(|a, b| {
            let (a, b) = (&a[0], &b[0]);
            b.average.cmp(&a.average).then(b.peak.cmp(&a.peak)).then(a.key.0.cmp(&b.key.0))
        });
        summaries.truncate(RESPONSE_LIMIT);
        summaries.iter().map(|summary| make(summary, self.name(summary[0].key))).collect()
    }

    /// Current, average and peak share of total CPU per process over the last `window` seconds.
    pub fn cpu_summary(&self, window: usize) -> Processes<HistoryProcess<f32>> {
        let (window, summaries) = self.cpu_history.summarize_each(window, |value| [u64::from(value)]);
        let processes = self.rank(summaries, |[summary], name| HistoryProcess {
            name,
            pid: summary.key.0,
            started: unix_millis(summary.key.1),
            current: hundredths(summary.current),
            average: hundredths(summary.average),
            peak: hundredths(summary.peak),
        });
        Processes { window, processes }
    }

    /// Current, average and peak working set per process over the last `window` seconds, in bytes.
    /// The current value is exact; the history holds working sets of at least `MIN_MEMORY`.
    pub fn memory_summary(&self, window: usize) -> Processes<HistoryProcess<u64>> {
        let (window, summaries) = self.memory_history.summarize_each(window, |kib| [u64::from(kib) * 1024]);
        let processes = self.rank(summaries, |[summary], name| HistoryProcess {
            name,
            pid: summary.key.0,
            started: unix_millis(summary.key.1),
            current: self.memory.get(&summary.key).copied().unwrap_or(0),
            average: summary.average,
            peak: summary.peak,
        });
        Processes { window, processes }
    }

    /// Current, average and peak reads plus writes per process over the last `window` seconds, each also split.
    pub fn io_summary(&self, window: usize) -> Processes<IoProcess> {
        let (window, summaries) = self.io_history.summarize_each(window, |(read, write)| {
            let (read, write) = (u64::from(read), u64::from(write));
            [read + write, read, write]
        });
        let processes = self.rank(summaries, |[total, read, write], name| IoProcess {
            name,
            pid: total.key.0,
            started: unix_millis(total.key.1),
            current: total.current,
            average: total.average,
            peak: total.peak,
            current_read: read.current,
            current_write: write.current,
            average_read: read.average,
            average_write: write.average,
            peak_read: read.peak,
            peak_write: write.peak,
        });
        Processes { window, processes }
    }

    fn name(&self, key: Key) -> String {
        self.names.get(&key).cloned().unwrap_or_else(|| format!("PID {}", key.0))
    }

    /// When the process with this PID in the latest sample started (Unix milliseconds), or `None` when the PID
    /// wasn't running then.
    pub fn started(&self, pid: u32) -> Option<u64> {
        self.memory.keys().find(|key| key.0 == pid).map(|key| unix_millis(key.1))
    }

    /// Fills `buffer` with the process list. Returns false if the call failed.
    fn query(&mut self) -> bool {
        for _ in 0..4 {
            let size = (self.buffer.len() * size_of::<u64>()) as u32;
            let mut needed = 0;
            let status = unsafe {
                NtQuerySystemInformation(
                    SystemProcessInformation,
                    self.buffer.as_mut_ptr().cast(),
                    size,
                    &mut needed,
                )
            };
            if status.0 == STATUS_INFO_LENGTH_MISMATCH || (status.is_ok() && size == 0) {
                // Leave room for processes that start before the next call.
                let words = (needed as usize).div_ceil(size_of::<u64>());
                self.buffer.resize(words + words / 4 + 1024, 0);
                continue;
            }
            return status.is_ok();
        }
        false
    }
}

/// Milliseconds between 1601-01-01 (`FILETIME`'s start) and 1970-01-01.
const FILETIME_UNIX_OFFSET_MS: i64 = 11_644_473_600_000;

/// A `FILETIME` (100 ns units since 1601) as Unix milliseconds, which a widget can hold exactly as a number.
pub fn unix_millis(filetime: i64) -> u64 {
    u64::try_from(filetime / 10_000 - FILETIME_UNIX_OFFSET_MS).unwrap_or(0)
}

fn buffer_bytes(buffer: &[u64]) -> &[u8] {
    unsafe { std::slice::from_raw_parts(buffer.as_ptr().cast(), std::mem::size_of_val(buffer)) }
}

/// The fields the sampler uses from one `SYSTEM_PROCESS_INFORMATION` record.
#[derive(Debug, PartialEq)]
struct Record {
    pid: u32,
    create_time: i64,
    /// User plus kernel time, in 100 ns units.
    cpu_time: u64,
    working_set: u64,
    /// Bytes read and written since the process started.
    io: (u64, u64),
    /// Where the image name is (an address in the same buffer) and its length in bytes.
    name: (usize, usize),
}

impl Record {
    /// Reads the record at the start of `entry`, or `None` when it doesn't fit.
    fn parse(entry: &[u8]) -> Option<Self> {
        if entry.len() < RECORD_SIZE {
            return None;
        }
        Some(Self {
            // UniqueProcessId is a handle-sized field; process IDs fit in 32 bits.
            pid: field::<8>(entry, PROCESS_ID).map(u64::from_le_bytes)? as u32,
            create_time: field::<8>(entry, CREATE_TIME).map(i64::from_le_bytes)?,
            cpu_time: field::<8>(entry, USER_TIME).map(i64::from_le_bytes)?.max(0).cast_unsigned()
                + field::<8>(entry, KERNEL_TIME).map(i64::from_le_bytes)?.max(0).cast_unsigned(),
            working_set: field::<8>(entry, WORKING_SET).map(u64::from_le_bytes)?,
            io: (
                field::<8>(entry, READ_TRANSFER).map(u64::from_le_bytes)?,
                field::<8>(entry, WRITE_TRANSFER).map(u64::from_le_bytes)?,
            ),
            name: (
                usize::try_from(field::<8>(entry, IMAGE_NAME_BUFFER).map(u64::from_le_bytes)?).ok()?,
                usize::from(field::<2>(entry, IMAGE_NAME_LENGTH).map(u16::from_le_bytes)?),
            ),
        })
    }

    /// The image name, read only if it lies inside `buffer` (the system call points it there).
    fn image_name(&self, buffer: &[u8]) -> Option<String> {
        let (address, length) = self.name;
        if length == 0 {
            return Some(String::new());
        }
        let start = address.checked_sub(buffer.as_ptr() as usize)?;
        let bytes = buffer.get(start..start.checked_add(length)?)?;
        let units: Vec<u16> = bytes.chunks_exact(2).map(|unit| u16::from_le_bytes([unit[0], unit[1]])).collect();
        Some(String::from_utf16_lossy(&units))
    }
}

/// `N` bytes at `offset`, or `None` past the end.
fn field<const N: usize>(entry: &[u8], offset: usize) -> Option<[u8; N]> {
    entry.get(offset..offset.checked_add(N)?)?.try_into().ok()
}

/// Walks the records the system call wrote. A record that doesn't fit, or a link that points outside the buffer
/// or back into the record, ends the walk: the records before it are returned with a note of what was wrong.
fn records(bytes: &[u8]) -> (Vec<Record>, Option<&'static str>) {
    let mut records = Vec::new();
    let mut offset = 0;
    loop {
        let Some(record) = bytes.get(offset..).and_then(Record::parse) else {
            return (records, Some("a record runs past the end of the buffer"));
        };
        records.push(record);
        let next = field::<4>(&bytes[offset..], NEXT_ENTRY).map_or(0, u32::from_le_bytes) as usize;
        if next == 0 {
            return (records, None);
        }
        if next < RECORD_SIZE {
            return (records, Some("a record links into itself"));
        }
        offset += next;
    }
}

/// The `limit` entries with the largest values.
fn largest<K>(mut entries: Vec<(K, u32)>, limit: usize) -> Vec<(K, u32)> {
    if entries.len() > limit {
        entries.select_nth_unstable_by(limit - 1, |a, b| b.1.cmp(&a.1));
        entries.truncate(limit);
    }
    entries
}

/// Read and write bytes per second between two counter readings, or `None` below `MIN_IO`.
/// A rate above 4 GB/s is stored as 4 GB/s.
fn io_rates_between(previous: (u64, u64), current: (u64, u64), seconds: f64) -> Option<(u32, u32)> {
    let rate = |before: u64, after: u64| (after.saturating_sub(before) as f64 / seconds.max(0.001)).round() as u64;
    let (read, write) = (rate(previous.0, current.0), rate(previous.1, current.1));
    let clamp = |rate: u64| u32::try_from(rate).unwrap_or(u32::MAX);
    (read + write >= MIN_IO).then(|| (clamp(read), clamp(write)))
}

#[cfg(test)]
mod tests {
    use super::*;

    /// A buffer laid out like the system call's: one record per `(pid, link)` (a link of 0 ends the list,
    /// `None` links to the next record), each record's name written right after it.
    fn process_list(records: &[(u32, Option<u32>, &str)]) -> Vec<u64> {
        const STRIDE: usize = RECORD_SIZE + 64;
        let mut buffer = vec![0_u64; records.len() * STRIDE / 8];
        let base = buffer.as_ptr() as usize;
        let bytes: &mut [u8] =
            unsafe { std::slice::from_raw_parts_mut(buffer.as_mut_ptr().cast(), std::mem::size_of_val(&buffer[..])) };
        for (index, (pid, link, name)) in records.iter().enumerate() {
            let record = &mut bytes[index * STRIDE..];
            let last = index + 1 == records.len();
            let next = link.unwrap_or(if last { 0 } else { STRIDE as u32 });
            record[NEXT_ENTRY..NEXT_ENTRY + 4].copy_from_slice(&next.to_le_bytes());
            record[PROCESS_ID..PROCESS_ID + 8].copy_from_slice(&u64::from(*pid).to_le_bytes());
            record[USER_TIME..USER_TIME + 8].copy_from_slice(&1_000_i64.to_le_bytes());
            record[KERNEL_TIME..KERNEL_TIME + 8].copy_from_slice(&(-5_i64).to_le_bytes());
            record[WORKING_SET..WORKING_SET + 8].copy_from_slice(&4_096_u64.to_le_bytes());
            record[READ_TRANSFER..READ_TRANSFER + 8].copy_from_slice(&7_u64.to_le_bytes());
            let units: Vec<u16> = name.encode_utf16().collect();
            let name_at = index * STRIDE + RECORD_SIZE;
            for (unit_index, unit) in units.iter().enumerate() {
                bytes[name_at + unit_index * 2..name_at + unit_index * 2 + 2].copy_from_slice(&unit.to_le_bytes());
            }
            let record = &mut bytes[index * STRIDE..];
            record[IMAGE_NAME_LENGTH..IMAGE_NAME_LENGTH + 2].copy_from_slice(&((units.len() * 2) as u16).to_le_bytes());
            record[IMAGE_NAME_BUFFER..IMAGE_NAME_BUFFER + 8].copy_from_slice(&((base + name_at) as u64).to_le_bytes());
        }
        buffer
    }

    #[test]
    fn records_are_read_with_their_names() {
        let buffer = process_list(&[(0, None, ""), (4, None, "System"), (1234, None, "code.exe")]);
        let bytes = buffer_bytes(&buffer);
        let (records, damage) = records(bytes);
        assert_eq!(damage, None);
        assert_eq!(records.iter().map(|record| record.pid).collect::<Vec<_>>(), [0, 4, 1234]);
        assert_eq!(records[2].cpu_time, 1_000, "a negative time counts as zero");
        assert_eq!((records[2].working_set, records[2].io), (4_096, (7, 0)));
        assert_eq!(records[2].image_name(bytes).as_deref(), Some("code.exe"));
        assert_eq!(records[0].image_name(bytes).as_deref(), Some(""));
    }

    #[test]
    fn a_damaged_list_keeps_the_records_before_the_damage() {
        let past_the_end = process_list(&[(4, None, "System"), (8, Some(1 << 20), "a.exe"), (9, None, "b.exe")]);
        let (kept, damage) = records(buffer_bytes(&past_the_end));
        assert_eq!(kept.iter().map(|record| record.pid).collect::<Vec<_>>(), [4, 8]);
        assert!(damage.is_some());

        let into_itself = process_list(&[(4, Some(8), "System"), (8, None, "a.exe")]);
        let (kept, damage) = records(buffer_bytes(&into_itself));
        assert_eq!((kept.len(), damage.is_some()), (1, true));

        let full = process_list(&[(4, None, "System")]);
        let bytes = buffer_bytes(&full);
        assert_eq!(records(&bytes[..RECORD_SIZE - 1]).0.len(), 0, "a record cut short");
        assert!(records(&[]).1.is_some());
    }

    #[test]
    fn a_name_outside_the_buffer_is_not_read() {
        let buffer = process_list(&[(4, None, "System")]);
        let bytes = buffer_bytes(&buffer);
        let (mut records, _) = records(bytes);
        let record = &mut records[0];
        record.name = (bytes.as_ptr() as usize + bytes.len() - 2, 8);
        assert_eq!(record.image_name(bytes), None, "runs past the end");
        record.name = (16, 8);
        assert_eq!(record.image_name(bytes), None, "before the buffer");
        record.name = (usize::MAX - 1, 8);
        assert_eq!(record.image_name(bytes), None, "no overflow");
    }

    #[test]
    fn io_rates_are_per_second_and_skip_idle_processes() {
        assert_eq!(io_rates_between((100, 50), (100, 50), 1.0), None);
        assert_eq!(io_rates_between((0, 0), (500, 500), 1.0), None, "below the noise floor");
        assert_eq!(io_rates_between((0, 0), (3_000, 1_000), 2.0), Some((1_500, 500)));
        assert_eq!(io_rates_between((5_000, 0), (1_000, 2_000), 1.0), Some((0, 2_000)), "a smaller counter counts as zero");
        assert_eq!(io_rates_between((0, 0), (10_000_000_000, 0), 1.0), Some((u32::MAX, 0)));
    }

    #[test]
    fn io_summary_has_current_average_and_peak_with_the_split() {
        let mut sampler = ProcessSampler::new(3, 1);
        let (copy, gone) = ((7, 0), (9, 0));
        sampler.names.insert(copy, "copy.exe".into());
        sampler.io_history.push(vec![(gone, (6_000, 0))]);
        sampler.io_history.push(vec![(copy, (4_000, 2_000))]);
        sampler.io_history.push(vec![(copy, (0, 3_000))]);

        let summary = sampler.io_summary(2);
        assert_eq!(summary.window, 2);
        assert_eq!(summary.processes.len(), 1, "the older second is outside the window");
        let process = &summary.processes[0];
        assert_eq!((process.name.as_str(), process.pid), ("copy.exe", 7));
        assert_eq!((process.current, process.current_read, process.current_write), (3_000, 0, 3_000));
        assert_eq!((process.average, process.average_read, process.average_write), (4_500, 2_000, 2_500));
        assert_eq!((process.peak, process.peak_read, process.peak_write), (6_000, 4_000, 3_000));

        let summary = sampler.io_summary(900);
        assert_eq!(summary.window, 3, "capped at the samples kept");
        assert_eq!(summary.processes.iter().map(|process| process.pid).collect::<Vec<_>>(), [7, 9]);
        assert_eq!((summary.processes[1].name.as_str(), summary.processes[1].current), ("PID 9", 0));
    }

    #[test]
    fn memory_summary_reports_the_exact_current_working_set() {
        let mut sampler = ProcessSampler::new(2, 1);
        let browser = (4, 134_100_237_001_234_567);
        sampler.memory_history.push(vec![(browser, 300 * 1024)]);
        sampler.memory_history.push(vec![(browser, 100 * 1024)]);
        sampler.memory.insert(browser, 20 * 1024 * 1024);
        let process = &sampler.memory_summary(60).processes[0];
        assert_eq!(process.current, 20 * 1024 * 1024, "below the history floor, still reported");
        assert_eq!((process.average, process.peak), (200 * 1024 * 1024, 300 * 1024 * 1024));
        // 2025-12-12T14:35:00.123Z, which a widget can hold exactly; the FILETIME itself is past 2^53.
        assert_eq!(process.started, 1_765_550_100_123);
        assert_eq!(sampler.started(4), Some(1_765_550_100_123));
        assert_eq!(sampler.started(5), None);
        assert_eq!(unix_millis(0), 0, "before 1970 reads as 0");
    }

    #[test]
    fn memory_history_keeps_the_largest() {
        let kept = largest((0..100_u32).map(|value| (value, value)).collect(), 3);
        let mut values: Vec<_> = kept.into_iter().map(|(_, value)| value).collect();
        values.sort_unstable();
        assert_eq!(values, [97, 98, 99]);
        assert_eq!(largest(vec![(1, 5)], 3).len(), 1);
    }

    #[test]
    fn cpu_summary_is_in_percent_with_one_decimal() {
        let mut sampler = ProcessSampler::new(4, 1);
        sampler.cpu_history.push(vec![((3, 0), 1_250)]);
        sampler.cpu_history.push(vec![((3, 0), 50)]);
        let process = &sampler.cpu_summary(2).processes[0];
        assert_eq!((process.current, process.average, process.peak), (0.5, 6.5, 12.5));
    }

    #[test]
    fn names_stay_while_a_process_is_running_or_in_a_window() {
        let mut sampler = ProcessSampler::new(2, 1);
        let (gone_early, gone_late, running, io_only) = ((1, 0), (2, 0), (3, 0), (4, 0));
        for key in [gone_early, gone_late, running, io_only] {
            sampler.names.insert(key, format!("{}.exe", key.0));
        }
        sampler.cpu_times.insert(running, 0);
        sampler.cpu_history.push(vec![(gone_early, 100), (gone_late, 100)]);
        sampler.cpu_history.push(vec![(gone_late, 100)]);
        sampler.io_history.push(vec![(io_only, (2_000, 0))]);
        sampler.forget_names();
        assert_eq!(sampler.names.len(), 4, "the exited processes are still in a window");

        sampler.cpu_history.push(vec![]);
        sampler.forget_names();
        assert!(!sampler.names.contains_key(&gone_early), "it left the window");
        assert!(sampler.names.contains_key(&gone_late) && sampler.names.contains_key(&running));
        assert!(sampler.names.contains_key(&io_only), "still in the I/O window");
        assert_eq!(sampler.cpu_history.count(&gone_late), Some(1));

        sampler.cpu_history.push(vec![]);
        sampler.io_history.push(vec![]);
        sampler.io_history.push(vec![]);
        sampler.forget_names();
        assert_eq!(sampler.names.keys().copied().collect::<Vec<_>>(), [running]);
        assert!(sampler.cpu_history.is_empty() && sampler.io_history.is_empty());
    }
}
