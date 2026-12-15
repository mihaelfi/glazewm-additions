#![cfg_attr(windows, windows_subsystem = "windows")]

mod battery;
mod drive_io;
mod gpu;
mod log;
mod network;
mod pdh;
mod process_windows;
mod processes;
mod screens;
mod server;
mod settings;
mod state_file;
mod timer;
mod window;

use std::{
    collections::VecDeque,
    error::Error,
    io,
    time::{Duration, Instant, SystemTime, UNIX_EPOCH},
};

use serde::Serialize;
use sysinfo::{
    CpuRefreshKind, MemoryRefreshKind, RefreshKind, System,
};
use tiny_http::Server;

const ADDRESS: &str = "127.0.0.1:6128";
const SAMPLE_INTERVAL: Duration = Duration::from_secs(1);
const IDLE_TIMEOUT: Duration = Duration::from_secs(20);
const HISTORY_LENGTH: usize = settings::MAX_HISTORY_SECONDS;
const SAMPLER_RETRY: Duration = Duration::from_secs(30);
const DETACHED_FLAG: &str = "--detached";

#[derive(Serialize)]
struct Sample {
    sequence: u64,
    total: u8,
    usage: Vec<u8>,
    memory: Memory,
    gpu: Vec<gpu::GpuSample>,
    #[serde(skip)]
    drive_rates: drive_io::Rates,
    #[serde(skip)]
    network_rates: network::Rates,
}

#[derive(Serialize)]
struct Memory {
    used: u64,
    available: u64,
    total: u64,
}

struct State {
    session: u64,
    history: VecDeque<Sample>,
    system: System,
    processes: processes::ProcessSampler,
    gpu: Option<gpu::GpuSampler>,
    disk: Option<drive_io::Sampler>,
    network_sampler: network::Sampler,
    network: Option<network::Snapshot>,
    internet_connected: Option<bool>,
    battery: Option<battery::Battery>,
    /// Network reads that failed in a row; the last adapters are kept for a few.
    network_failures: u32,
    /// When to try again to build a GPU or disk sampler that failed to start.
    retry_samplers_at: Instant,
    settings: settings::SettingsStore,
    screens: screens::Watcher,
    timer: timer::TimerStore,
}

fn main() -> Result<(), Box<dyn Error + Send + Sync>> {
    match std::env::args().nth(1).as_deref() {
        Some("--probe") => return probe(),
        Some(DETACHED_FLAG) => {}
        // Started by Zebar: hand over to a copy that inherits nothing, then exit.
        _ if relaunch_detached().is_ok() => return Ok(()),
        _ => {}
    }

    let server = match Server::http(ADDRESS) {
        Ok(server) => server,
        Err(error)
            if error
                .downcast_ref::<io::Error>()
                .is_some_and(|error| error.kind() == io::ErrorKind::AddrInUse) =>
        {
            // Another bar can race to start the shared sampler.
            return Ok(());
        }
        Err(error) => return Err(error),
    };

    let mut state = State {
        session: SystemTime::now().duration_since(UNIX_EPOCH)?.as_millis() as u64,
        history: VecDeque::with_capacity(HISTORY_LENGTH),
        system: System::new_with_specifics(
            RefreshKind::nothing().with_cpu(CpuRefreshKind::nothing().with_cpu_usage()),
        ),
        processes: processes::ProcessSampler::new(
            HISTORY_LENGTH,
            std::thread::available_parallelism().map_or(1, usize::from),
        ),
        gpu: gpu::GpuSampler::new(HISTORY_LENGTH),
        disk: drive_io::Sampler::new(),
        network_sampler: network::Sampler::default(),
        network: None,
        internet_connected: None,
        battery: battery::read(),
        network_failures: 0,
        retry_samplers_at: Instant::now() + SAMPLER_RETRY,
        settings: settings::SettingsStore::load(),
        screens: screens::Watcher::default(),
        timer: timer::TimerStore::load(),
    };
    if state.gpu.is_none() || state.disk.is_none() {
        log::write(&format!("started without {}; retrying every {} s", missing_samplers(&state), SAMPLER_RETRY.as_secs()));
    }
    if !screens::use_physical_pixels() {
        log::write("could not make the collector per-monitor DPI aware; screen profile keys may use scaled sizes");
    }
    watch_screens(&mut state);
    let mut sample_at = Instant::now() + SAMPLE_INTERVAL;
    let mut last_client = Instant::now();
    state.timer.tick(state.settings.settings.repeat_timer_chime);

    while last_client.elapsed() < IDLE_TIMEOUT {
        let now = Instant::now();
        if now >= sample_at {
            tick(&mut state, now);
            sample_at = now + SAMPLE_INTERVAL;
        }

        let timeout = sample_at
            .saturating_duration_since(Instant::now())
            .min(IDLE_TIMEOUT.saturating_sub(last_client.elapsed()));
        // One bad request or socket error must not stop the collector every bar shares.
        match server.recv_timeout(timeout) {
            Ok(Some(request)) => match server::serve(request, &mut state) {
                Ok(true) => last_client = Instant::now(),
                Ok(false) => {}
                Err(error) => log::write(&format!("could not answer a request: {error}")),
            },
            Ok(None) => {}
            Err(error) => {
                log::write(&format!("could not receive a request: {error}"));
                std::thread::sleep(Duration::from_millis(100));
            }
        }
    }
    Ok(())
}

/// The one-second tick: the timer chime, screen profiles, samplers that need restarting, the network and battery,
/// then one sample of everything into the history.
fn tick(state: &mut State, now: Instant) {
    state.timer.tick(state.settings.settings.repeat_timer_chime);
    watch_screens(state);
    restart_samplers(state, now);
    sample_network(state);
    state.battery = battery::read();
    let State { system, history, gpu, disk, processes, network, .. } = state;
    system.refresh_cpu_usage();
    system.refresh_memory_specifics(MemoryRefreshKind::nothing().with_ram());
    processes.sample();
    let usage: Vec<_> = system.cpus().iter().map(|cpu| percent(cpu.cpu_usage())).collect();
    if usage.is_empty() {
        return;
    }
    if history.len() == HISTORY_LENGTH {
        history.pop_front();
    }
    history.push_back(Sample {
        sequence: history.back().map_or(1, |sample| sample.sequence + 1),
        total: percent(system.global_cpu_usage()),
        usage,
        memory: Memory {
            used: system.used_memory(),
            available: system.available_memory(),
            total: system.total_memory(),
        },
        gpu: gpu.as_mut().map(gpu::GpuSampler::sample).unwrap_or_default(),
        drive_rates: disk.as_mut().map(drive_io::Sampler::sample).unwrap_or_default(),
        network_rates: network.as_ref().map(|snapshot| snapshot.rates.clone()).unwrap_or_default(),
    });
}

fn missing_samplers(state: &State) -> String {
    let missing: Vec<_> = [(state.gpu.is_none(), "GPU counters"), (state.disk.is_none(), "disk counters")]
        .into_iter()
        .filter_map(|(missing, name)| missing.then_some(name))
        .collect();
    missing.join(" and ")
}

/// Builds again a GPU or disk sampler that couldn't start (counters can be missing right
/// after sign-in) or whose GPU went away (a driver update or reset gives it a new LUID).
fn restart_samplers(state: &mut State, now: Instant) {
    if state.gpu.as_ref().is_some_and(gpu::GpuSampler::is_stale) {
        log::write("GPU counters no longer match the adapters; reading the adapters again");
        state.gpu = gpu::GpuSampler::new(HISTORY_LENGTH);
    }
    if (state.gpu.is_some() && state.disk.is_some()) || now < state.retry_samplers_at {
        return;
    }
    state.retry_samplers_at = now + SAMPLER_RETRY;
    if state.gpu.is_none() && let Some(sampler) = gpu::GpuSampler::new(HISTORY_LENGTH) {
        log::write(&format!("GPU counters available ({} adapters)", sampler.adapters.len()));
        state.gpu = Some(sampler);
    }
    if state.disk.is_none() && let Some(sampler) = drive_io::Sampler::new() {
        log::write("disk counters available");
        state.disk = Some(sampler);
    }
}

/// A failed read keeps the adapters with unknown rates for a few seconds, so the bar
/// doesn't flash "unavailable" for one bad second.
fn sample_network(state: &mut State) {
    let settings = &state.settings.settings;
    state.internet_connected = if settings.show_internet_status && settings.layout.bar.network {
        state.network_sampler.internet_connected()
    } else {
        None
    };

    const KEEP_ADAPTERS_FOR: u32 = 3;
    match state.network_sampler.sample() {
        Some(snapshot) => {
            state.network = Some(snapshot);
            state.network_failures = 0;
        }
        None => {
            state.network_failures += 1;
            state.network = state
                .network
                .take()
                .filter(|_| state.network_failures <= KEEP_ADAPTERS_FOR)
                .map(network::Snapshot::without_rates);
        }
    }
}

fn percent(value: f32) -> u8 {
    value.round().clamp(0.0, 100.0) as u8
}

fn now_millis() -> u64 {
    SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |time| time.as_millis() as u64)
}

/// Applies the screen profile for the current monitors once they've settled.
/// Bars pick the change up through `settingsVersion`.
fn watch_screens(state: &mut State) {
    let detected = screens::current_key();
    if let Some(key) = state.screens.observe(state.settings.active_profile(), detected) {
        log::write(&format!("screen setup: {}", screens::name(&key)));
        // A failed write still switches; the next save or switch writes the file again.
        if let Err(error) = state.settings.use_screens(&key, now_millis()) {
            log::write(&format!("settings write failed after the screen change: {error}"));
        }
    }
}

/// `zebar-cpu-collector.exe --probe > probe.json` prints what the GPU sampler
/// sees and the I/O processes over one second, for checking a machine without the bar.
fn probe() -> Result<(), Box<dyn Error + Send + Sync>> {
    let mut processes = processes::ProcessSampler::new(2, 1);
    processes.sample();
    let mut gpu = gpu::GpuSampler::new(HISTORY_LENGTH);
    let started = Instant::now();
    std::thread::sleep(SAMPLE_INTERVAL);
    processes.sample();
    let io_processes = serde_json::to_value(processes.io_summary(1))?;
    let Some(gpu) = gpu.as_mut() else {
        println!("{}", serde_json::to_string_pretty(&serde_json::json!({ "gpu": null, "ioProcesses": io_processes }))?);
        return Ok(());
    };
    let sample = gpu.sample();
    let sample_time = started.elapsed() - SAMPLE_INTERVAL;
    let gpu_processes = serde_json::to_value(gpu.processes(1))?;
    println!(
        "{}",
        serde_json::to_string_pretty(&serde_json::json!({
            "sampleMillis": sample_time.as_secs_f64() * 1000.0,
            "adapters": gpu.adapters,
            "sample": &sample,
            "processes": gpu_processes,
            "ioProcesses": io_processes,
        }))?
    );
    Ok(())
}

/// Zebar starts the collector with handle inheritance on, so the collector
/// would otherwise hold a copy of Zebar's own server socket (127.0.0.1:6124).
/// That copy outlives Zebar and stops a restarted Zebar from serving its
/// widgets (the bar shows up as a grey error page). Starting a second copy
/// with inheritance off, and exiting this one, drops every inherited handle.
fn relaunch_detached() -> windows::core::Result<()> {
    use windows::{
        Win32::{
            Foundation::CloseHandle,
            System::Threading::{
                CREATE_NO_WINDOW, CreateProcessW, DETACHED_PROCESS, PROCESS_INFORMATION,
                STARTUPINFOW,
            },
        },
        core::{HSTRING, PCWSTR, PWSTR},
    };

    let exe = std::env::current_exe().map_err(|_| windows::core::Error::from_thread())?;
    let exe = HSTRING::from(exe.as_os_str());
    let mut command_line: Vec<u16> = format!("\"{exe}\" {DETACHED_FLAG}")
        .encode_utf16()
        .chain([0])
        .collect();
    let startup = STARTUPINFOW { cb: size_of::<STARTUPINFOW>() as u32, ..Default::default() };
    let mut process = PROCESS_INFORMATION::default();
    unsafe {
        CreateProcessW(
            &exe,
            Some(PWSTR(command_line.as_mut_ptr())),
            None,
            None,
            false,
            DETACHED_PROCESS | CREATE_NO_WINDOW,
            None,
            PCWSTR::null(),
            &startup,
            &mut process,
        )?;
        let _ = CloseHandle(process.hThread);
        let _ = CloseHandle(process.hProcess);
    }
    Ok(())
}
