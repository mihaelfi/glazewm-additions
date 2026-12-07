//! GPU sampling through the same sources Task Manager uses: DXGI for adapter
//! names and memory sizes, the "GPU Engine" / "GPU Adapter Memory" performance
//! counters for load and memory use, and D3DKMT perf data for temperature.

use std::{
    collections::HashMap,
    ptr,
    time::{Duration, Instant},
};

use serde::Serialize;
use windows::{
    Wdk::Graphics::Direct3D::{
        D3DKMT_ADAPTER_PERFDATA, D3DKMT_CLOSEADAPTER, D3DKMT_OPENADAPTERFROMLUID,
        D3DKMT_QUERYADAPTERINFO, D3DKMTCloseAdapter, D3DKMTOpenAdapterFromLuid,
        D3DKMTQueryAdapterInfo, KMTQAITYPE_ADAPTERPERFDATA,
    },
    Win32::{
        Foundation::{CloseHandle, LUID},
        Graphics::Dxgi::{CreateDXGIFactory1, DXGI_ADAPTER_FLAG_SOFTWARE, IDXGIFactory1},
        System::Diagnostics::ToolHelp::{
            CreateToolhelp32Snapshot, PROCESSENTRY32W, Process32FirstW, Process32NextW,
            TH32CS_SNAPPROCESS,
        },
        System::Performance::{PDH_FMT_DOUBLE, PDH_FMT_LARGE, PDH_HCOUNTER},
    },
    core::w,
};

use crate::{
    pdh::{Query, for_each_value},
    processes::Processes,
    window::{Window, hundredths},
};

/// Engine groups shown in the panel, in display order.
pub const ENGINE_GROUPS: [&str; 5] = ["3D", "Copy", "Video Decode", "Video Encode", "Compute"];
/// Processes per adapter in a summary; the panel sorts them by column and shows the top few.
const PROCESS_LIMIT: usize = 20;
/// Processes below this engine load (percent) are left out of a sample.
const MIN_LOAD: f64 = 0.5;
const MICROSOFT_VENDOR: u32 = 0x1414;
/// Per-process dedicated memory and names are read at most this often, and only while a GPU popup asks.
const MEMORY_REFRESH: Duration = Duration::from_secs(3);

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AdapterInfo {
    name: String,
    dedicated_total: u64,
    shared_total: u64,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct GpuSample {
    usage: u8,
    engines: [u8; ENGINE_GROUPS.len()],
    dedicated_used: u64,
    shared_used: u64,
    #[serde(skip_serializing_if = "Option::is_none")]
    temperature: Option<f32>,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct GpuProcess {
    adapter: usize,
    pid: u32,
    name: String,
    /// Busiest engine in percent: the latest second, the mean over the window (idle seconds count as zero)
    /// and the highest second.
    current: f32,
    average: f32,
    peak: f32,
    /// Dedicated memory in bytes, refreshed at most every `MEMORY_REFRESH`.
    dedicated: u64,
}

struct Adapter {
    /// `0x00000000_0x000160AD`, as it appears in counter instance names.
    luid_key: String,
    kmt: Option<u32>,
}

pub struct GpuSampler {
    pub adapters: Vec<AdapterInfo>,
    devices: Vec<Adapter>,
    query: Query,
    engine: PDH_HCOUNTER,
    dedicated: PDH_HCOUNTER,
    shared: PDH_HCOUNTER,
    process_query: Query,
    process_dedicated: PDH_HCOUNTER,
    process_refreshed_at: Option<Instant>,
    /// Busiest engine per (adapter, pid) each second, in hundredths of a percent.
    process_history: Window<(usize, u32), u16>,
    /// Dedicated memory per (adapter, pid) and process names, from the last refresh.
    process_memory: HashMap<(usize, u32), u64>,
    process_names: HashMap<u32, String>,
    buffer: Vec<u64>,
    /// Samples in a row where engine counters reported instances but none matched an adapter.
    unmatched_samples: u32,
}

/// After this many unmatched samples the adapters changed (a driver update or reset gives
/// the GPU a new LUID), and the sampler should be built again.
const STALE_AFTER: u32 = 10;

impl GpuSampler {
    /// Keeps `capacity` seconds of per-process load history.
    pub fn new(capacity: usize) -> Option<Self> {
        let (mut adapters, mut devices) = enumerate_adapters();
        let query = Query::open()?;
        let engine = query.add(w!("\\GPU Engine(*)\\Utilization Percentage"))?;
        let dedicated = query.add(w!("\\GPU Adapter Memory(*)\\Dedicated Usage"))?;
        let shared = query.add(w!("\\GPU Adapter Memory(*)\\Shared Usage"))?;
        // Rate counters need a first reading before they produce values.
        query.collect();

        // DXGI can list extra entries for one card (for example behind a virtual
        // display driver) that have no counters. Keep the adapters Windows tracks.
        let mut buffer = Vec::new();
        let mut tracked = Vec::new();
        for_each_value(dedicated, PDH_FMT_LARGE, &mut buffer, |name, _| tracked.push(name.to_owned()));
        if !tracked.is_empty() {
            let keep: Vec<bool> = devices
                .iter()
                .map(|device| tracked.iter().any(|name| name.contains(&device.luid_key)))
                .collect();
            let mut flags = keep.iter();
            adapters.retain(|_| *flags.next().unwrap());
            let mut flags = keep.iter();
            devices.retain(|_| *flags.next().unwrap());
        }
        if adapters.is_empty() {
            return None;
        }

        let process_query = Query::open()?;
        let process_dedicated = process_query.add(w!("\\GPU Process Memory(*)\\Dedicated Usage"))?;

        Some(Self {
            adapters,
            devices,
            query,
            engine,
            dedicated,
            shared,
            process_query,
            process_dedicated,
            process_refreshed_at: None,
            process_history: Window::new(capacity),
            process_memory: HashMap::new(),
            process_names: HashMap::new(),
            buffer,
            unmatched_samples: 0,
        })
    }

    /// True when the counters no longer describe the adapters this sampler was built for.
    pub fn is_stale(&self) -> bool {
        self.unmatched_samples >= STALE_AFTER
    }

    pub fn sample(&mut self) -> Vec<GpuSample> {
        let mut samples: Vec<_> = self
            .devices
            .iter()
            .map(|device| GpuSample {
                usage: 0,
                engines: [0; ENGINE_GROUPS.len()],
                dedicated_used: 0,
                shared_used: 0,
                temperature: device.kmt.and_then(temperature),
            })
            .collect();
        if !self.query.collect() {
            return samples;
        }

        // Each instance is one process on one engine. Sum processes per engine,
        // as Task Manager does, then report the busiest engine of each group.
        let mut engines: HashMap<(usize, u32, u32), (Option<usize>, f64)> = HashMap::new();
        let mut process_load = HashMap::new();
        let devices = &self.devices;
        let mut buffer = std::mem::take(&mut self.buffer);
        let (mut instances, mut matched) = (0u32, 0u32);
        for_each_value(self.engine, PDH_FMT_DOUBLE, &mut buffer, |name, value| {
            let value = unsafe { value.Anonymous.doubleValue };
            let Some(instance) = EngineInstance::parse(name) else { return };
            instances += 1;
            let Some(adapter) = devices.iter().position(|device| device.luid_key == instance.luid) else {
                return;
            };
            matched += 1;
            let entry = engines
                .entry((adapter, instance.phys, instance.engine))
                .or_insert((engine_group(instance.engine_type), 0.0));
            entry.1 += value;
            let process: &mut f64 = process_load.entry((adapter, instance.pid)).or_default();
            *process = process.max(value);
        });
        for ((adapter, _, _), (group, load)) in engines {
            let load = percent(load);
            let sample = &mut samples[adapter];
            sample.usage = sample.usage.max(load);
            if let Some(group) = group {
                sample.engines[group] = sample.engines[group].max(load);
            }
        }
        self.process_history.push(
            process_load
                .into_iter()
                .filter(|((_, pid), load)| *pid != 0 && *load >= MIN_LOAD)
                .map(|(key, load)| (key, (load.min(100.0) * 100.0).round() as u16))
                .collect(),
        );
        self.unmatched_samples = if instances > 0 && matched == 0 { self.unmatched_samples + 1 } else { 0 };

        for (counter, shared) in [(self.dedicated, false), (self.shared, true)] {
            for_each_value(counter, PDH_FMT_LARGE, &mut buffer, |name, value| {
                let bytes = unsafe { value.Anonymous.largeValue }.max(0) as u64;
                let Some(adapter) = devices.iter().position(|device| name.contains(&device.luid_key))
                else {
                    return;
                };
                let sample = &mut samples[adapter];
                if shared {
                    sample.shared_used += bytes;
                } else {
                    sample.dedicated_used += bytes;
                }
            });
        }
        self.buffer = buffer;
        samples
    }

    /// Processes using the GPU over the last `window` seconds, plus any holding dedicated memory, the top
    /// `PROCESS_LIMIT` per adapter by average load.
    pub fn processes(&mut self, window: usize) -> Processes<GpuProcess> {
        self.refresh_process_memory();
        let (window, summaries) = self.process_history.summarize(window, u64::from);
        let mut loads: HashMap<(usize, u32), (u64, u64, u64)> =
            summaries.into_iter().map(|summary| (summary.key, (summary.current, summary.average, summary.peak))).collect();
        for (key, bytes) in &self.process_memory {
            if *bytes > 0 && key.1 != 0 {
                loads.entry(*key).or_default();
            }
        }
        let mut ranked: Vec<_> = loads.into_iter().collect();
        let dedicated = |key: &(usize, u32)| self.process_memory.get(key).copied().unwrap_or(0);
        ranked.sort_unstable_by(|(a_key, a), (b_key, b)| {
            b.1.cmp(&a.1).then(b.2.cmp(&a.2)).then(dedicated(b_key).cmp(&dedicated(a_key))).then(a_key.cmp(b_key))
        });

        // Keep the top entries for each adapter, so the panel can show any of them.
        let mut kept = vec![0; self.adapters.len()];
        ranked.retain(|((adapter, _), _)| {
            kept[*adapter] += 1;
            kept[*adapter] <= PROCESS_LIMIT
        });
        let processes = ranked
            .into_iter()
            .map(|(key @ (adapter, pid), (current, average, peak))| GpuProcess {
                adapter,
                pid,
                name: self.process_names.get(&pid).cloned().unwrap_or_else(|| format!("PID {pid}")),
                current: hundredths(current),
                average: hundredths(average),
                peak: hundredths(peak),
                dedicated: dedicated(&key),
            })
            .collect();
        Processes { window, processes }
    }

    /// Reads dedicated memory per process and the process names, at most every `MEMORY_REFRESH`.
    fn refresh_process_memory(&mut self) {
        if self.process_refreshed_at.is_some_and(|last| last.elapsed() < MEMORY_REFRESH) {
            return;
        }
        self.process_refreshed_at = Some(Instant::now());

        let mut memory: HashMap<(usize, u32), u64> = HashMap::new();
        if self.process_query.collect() {
            let devices = &self.devices;
            let mut buffer = std::mem::take(&mut self.buffer);
            for_each_value(self.process_dedicated, PDH_FMT_LARGE, &mut buffer, |name, value| {
                let Some(pid) = parse_pid(name) else { return };
                let Some(adapter) = devices.iter().position(|device| name.contains(&device.luid_key))
                else {
                    return;
                };
                *memory.entry((adapter, pid)).or_default() +=
                    unsafe { value.Anonymous.largeValue }.max(0) as u64;
            });
            self.buffer = buffer;
        }
        self.process_memory = memory;
        // Keep names of processes that exited but are still in the window.
        let mut names = process_names();
        for (pid, name) in self.process_names.drain() {
            names.entry(pid).or_insert(name);
        }
        let history = &self.process_history;
        let memory = &self.process_memory;
        let adapters = self.adapters.len();
        names.retain(|pid, _| {
            (0..adapters).any(|adapter| history.contains(&(adapter, *pid)) || memory.contains_key(&(adapter, *pid)))
        });
        self.process_names = names;
    }
}

/// Executable names for all processes. A Toolhelp snapshot also names
/// protected processes such as dwm.exe, which can't be opened for querying.
fn process_names() -> HashMap<u32, String> {
    let mut names = HashMap::new();
    let Ok(snapshot) = (unsafe { CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) }) else {
        return names;
    };
    let mut entry = PROCESSENTRY32W { dwSize: size_of::<PROCESSENTRY32W>() as u32, ..Default::default() };
    let mut more = unsafe { Process32FirstW(snapshot, &mut entry) }.is_ok();
    while more {
        let length = entry.szExeFile.iter().position(|&c| c == 0).unwrap_or(entry.szExeFile.len());
        names.insert(entry.th32ProcessID, String::from_utf16_lossy(&entry.szExeFile[..length]));
        more = unsafe { Process32NextW(snapshot, &mut entry) }.is_ok();
    }
    let _ = unsafe { CloseHandle(snapshot) };
    names
}

impl Drop for GpuSampler {
    fn drop(&mut self) {
        for device in &self.devices {
            if let Some(handle) = device.kmt {
                let close = D3DKMT_CLOSEADAPTER { hAdapter: handle };
                let _ = unsafe { D3DKMTCloseAdapter(&close) };
            }
        }
    }
}

fn enumerate_adapters() -> (Vec<AdapterInfo>, Vec<Adapter>) {
    let mut found = Vec::new();
    let Ok(factory) = (unsafe { CreateDXGIFactory1::<IDXGIFactory1>() }) else {
        return (Vec::new(), Vec::new());
    };
    for index in 0.. {
        let Ok(adapter) = (unsafe { factory.EnumAdapters1(index) }) else { break };
        let Ok(desc) = (unsafe { adapter.GetDesc1() }) else { continue };
        if desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE.0 as u32 != 0 || desc.VendorId == MICROSOFT_VENDOR {
            continue;
        }
        let length = desc.Description.iter().position(|&c| c == 0).unwrap_or(desc.Description.len());
        let name = String::from_utf16_lossy(&desc.Description[..length]).trim().to_owned();
        found.push((desc.AdapterLuid, name, desc.DedicatedVideoMemory as u64, desc.SharedSystemMemory as u64));
    }
    // Largest dedicated memory first: on a desktop that's the discrete card.
    found.sort_by_key(|adapter| std::cmp::Reverse(adapter.2));
    found.dedup_by(|a, b| a.0 == b.0);

    found
        .into_iter()
        .map(|(luid, name, dedicated_total, shared_total)| {
            (
                AdapterInfo { name, dedicated_total, shared_total },
                Adapter { luid_key: luid_key(luid), kmt: open_kmt(luid) },
            )
        })
        .unzip()
}

fn luid_key(luid: LUID) -> String {
    // Counter instance names use upper-case hex digits.
    format!("0x{:08X}_0x{:08X}", luid.HighPart as u32, luid.LowPart)
}

fn open_kmt(luid: LUID) -> Option<u32> {
    let mut open = D3DKMT_OPENADAPTERFROMLUID { AdapterLuid: luid, hAdapter: 0 };
    let status = unsafe { D3DKMTOpenAdapterFromLuid(&mut open) };
    (status.is_ok() && temperature(open.hAdapter).is_some()).then_some(open.hAdapter).or_else(|| {
        if status.is_ok() {
            let close = D3DKMT_CLOSEADAPTER { hAdapter: open.hAdapter };
            let _ = unsafe { D3DKMTCloseAdapter(&close) };
        }
        None
    })
}

fn temperature(handle: u32) -> Option<f32> {
    let mut data = D3DKMT_ADAPTER_PERFDATA::default();
    let mut query = D3DKMT_QUERYADAPTERINFO {
        hAdapter: handle,
        Type: KMTQAITYPE_ADAPTERPERFDATA,
        pPrivateDriverData: ptr::from_mut(&mut data).cast(),
        PrivateDriverDataSize: size_of::<D3DKMT_ADAPTER_PERFDATA>() as u32,
    };
    let status = unsafe { D3DKMTQueryAdapterInfo(&mut query) };
    // Reported in tenths of a degree; zero means the driver doesn't provide it.
    (status.is_ok() && data.Temperature > 0).then(|| data.Temperature as f32 / 10.0)
}

struct EngineInstance<'a> {
    pid: u32,
    luid: &'a str,
    phys: u32,
    engine: u32,
    engine_type: &'a str,
}

impl<'a> EngineInstance<'a> {
    /// Parses `pid_4772_luid_0x00000000_0x000160AD_phys_0_eng_2_engtype_VideoDecode` (upper-case hex, as in `luid_key`).
    fn parse(name: &'a str) -> Option<Self> {
        let rest = name.strip_prefix("pid_")?;
        let (pid, rest) = rest.split_once("_luid_")?;
        let (luid, rest) = rest.split_once("_phys_")?;
        let (phys, rest) = rest.split_once("_eng_")?;
        let (engine, engine_type) = rest.split_once("_engtype_")?;
        Some(Self {
            pid: pid.parse().ok()?,
            luid,
            phys: phys.parse().ok()?,
            engine: engine.parse().ok()?,
            engine_type,
        })
    }
}

fn parse_pid(name: &str) -> Option<u32> {
    name.strip_prefix("pid_")?.split_once('_')?.0.parse().ok()
}

fn engine_group(engine_type: &str) -> Option<usize> {
    let kind = engine_type.to_ascii_lowercase();
    let group = match kind.as_str() {
        "3d" => 0,
        "copy" => 1,
        "videodecode" => 2,
        "videoencode" => 3,
        _ if kind.starts_with("compute") || kind == "cuda" => 4,
        _ => return None,
    };
    Some(group)
}

fn percent(value: f64) -> u8 {
    value.round().clamp(0.0, 100.0) as u8
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn engine_instances_parse_from_counter_names() {
        let instance = EngineInstance::parse("pid_4772_luid_0x00000000_0x000160AD_phys_0_eng_2_engtype_VideoDecode")
            .expect("a full instance name");
        assert_eq!((instance.pid, instance.luid, instance.phys, instance.engine), (4772, "0x00000000_0x000160AD", 0, 2));
        assert_eq!(engine_group(instance.engine_type), Some(2));
        for broken in ["", "luid_0x0_0x1_phys_0_eng_0_engtype_3D", "pid_x_luid_0x0_0x1_phys_0_eng_0_engtype_3D",
            "pid_1_luid_0x0_0x1_phys_0_engtype_3D"]
        {
            assert!(EngineInstance::parse(broken).is_none(), "{broken}");
        }
        assert_eq!(parse_pid("pid_1234_luid_0x00000000_0x000160AD_phys_0"), Some(1234));
        assert_eq!(parse_pid("luid_0x0"), None);
    }

    #[test]
    fn luid_keys_are_upper_case_like_counter_names() {
        let key = luid_key(LUID { LowPart: 0x0001_60ad, HighPart: 0 });
        assert_eq!(key, "0x00000000_0x000160AD");
    }

    #[test]
    fn engine_groups_follow_the_display_order() {
        let groups: Vec<_> = ["3D", "Copy", "VideoDecode", "VideoEncode", "Compute_0", "Cuda", "Security", "copy"]
            .into_iter()
            .map(engine_group)
            .collect();
        assert_eq!(groups, [Some(0), Some(1), Some(2), Some(3), Some(4), Some(4), None, Some(1)]);
        assert_eq!(ENGINE_GROUPS[2], "Video Decode");
        assert_eq!((percent(-3.0), percent(49.5), percent(250.0)), (0, 50, 100));
    }
}
