//! The HTTP side: who may ask, which paths exist and what each returns. `route` holds
//! every decision and is tested; `serve` only moves bytes between it and tiny_http.

use std::io::Read;

use serde::Serialize;
use serde_json::Value;
use tiny_http::{Header, Request, Response};

use crate::{
    ADDRESS, HISTORY_LENGTH, Sample, State, battery, drive_io, gpu, network, now_millis, process_windows, processes,
    settings, timer,
};

/// Zebar serves its widgets from this origin; nothing else may use the collector.
const ZEBAR_ORIGIN: &str = "http://127.0.0.1:6124";
/// Seconds of history sent when a widget doesn't say.
const DEFAULT_LIMIT: usize = 60;
const MAX_BODY: u64 = 8 * 1024;

#[derive(Serialize)]
struct History<'a> {
    session: u64,
    #[serde(rename = "settingsVersion")]
    settings_version: u64,
    timer: Option<timer::Timer>,
    gpus: &'a [gpu::AdapterInfo],
    #[serde(rename = "driveRates")]
    drive_rates: &'a drive_io::Rates,
    network: &'a Option<network::Snapshot>,
    #[serde(rename = "internetConnected")]
    internet_connected: Option<bool>,
    /// `null` when there's no battery; collectors from before this field leave it out.
    battery: Option<&'a battery::Battery>,
    samples: HistorySamples<'a>,
}

#[derive(Serialize)]
#[serde(untagged)]
enum HistorySamples<'a> {
    Metrics(Vec<&'a Sample>),
    Drives(Vec<DriveSample<'a>>),
    Network(Vec<NetworkSample<'a>>),
    Bar(Vec<BarSample<'a>>),
}

/// The regular sample plus disk and network rates, for the bar's mini graphs.
#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct BarSample<'a> {
    #[serde(flatten)]
    metrics: &'a Sample,
    drive_rates: &'a drive_io::Rates,
    network_rates: &'a network::Rates,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct DriveSample<'a> {
    sequence: u64,
    drive_rates: &'a drive_io::Rates,
}

#[derive(Serialize)]
struct NetworkSample<'a> {
    sequence: u64,
    rates: &'a network::Rates,
}

/// What to send back.
#[derive(Debug, PartialEq)]
pub struct Reply {
    status: u16,
    /// JSON, for a 200.
    body: Option<Vec<u8>>,
    /// Zebar may read it (every answer past the Origin and method checks).
    cors: bool,
    preflight: bool,
}

impl Reply {
    const fn bare(status: u16) -> Self {
        Self { status, body: None, cors: false, preflight: false }
    }

    const fn error(status: u16) -> Self {
        Self { status, body: None, cors: true, preflight: false }
    }

    fn json(body: Vec<u8>) -> Self {
        Self { status: 200, body: Some(body), cors: true, preflight: false }
    }
}

/// Answers one request. Returns whether it came from a widget, which keeps the collector running.
pub fn serve(mut request: Request, state: &mut State) -> Result<bool, serde_json::Error> {
    let headers: Vec<(String, String)> = request
        .headers()
        .iter()
        .map(|header| (header.field.as_str().as_str().to_owned(), header.value.as_str().to_owned()))
        .collect();
    let method = request.method().as_str().to_owned();
    let url = request.url().to_owned();
    let reply = route(&method, &url, &headers, request.as_reader(), state)?;

    let client = reply.cors && !reply.preflight;
    let mut response = Response::from_data(reply.body.unwrap_or_default()).with_status_code(reply.status);
    if reply.cors {
        response.add_header(http_header("Access-Control-Allow-Origin", ZEBAR_ORIGIN));
    }
    if reply.preflight {
        response.add_header(http_header("Access-Control-Allow-Methods", "POST"));
        // Lets a widget send `Content-Type: application/json` without failing the preflight.
        response.add_header(http_header("Access-Control-Allow-Headers", "Content-Type"));
        response.add_header(http_header("Access-Control-Max-Age", "600"));
    }
    if reply.status == 200 {
        response.add_header(http_header("Content-Type", "application/json"));
        response.add_header(http_header("Cache-Control", "no-store"));
    }
    let sent = request.respond(response);
    Ok(client && (reply.status != 200 || sent.is_ok()))
}

fn http_header(name: &str, value: &str) -> Header {
    Header::from_bytes(name, value).expect("valid HTTP header")
}

/// Everything the collector answers. `ENDPOINTS` maps paths to these, and `route` matches on them with no
/// catch-all arm, so a path can't be allowed without being handled (or handled without being allowed).
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Endpoint {
    History,
    CpuProcesses,
    MemoryProcesses,
    IoProcesses,
    GpuProcesses,
    Settings,
    SaveSettings,
    DeleteProfile,
    Timer,
    StartTimer,
    ClearTimer,
    ProcessWindows,
    PresentWorkspace,
    PresentWindow,
}

const ENDPOINTS: [(&str, Endpoint); 14] = [
    ("/history", Endpoint::History),
    ("/cpu/processes", Endpoint::CpuProcesses),
    ("/memory/processes", Endpoint::MemoryProcesses),
    ("/io/processes", Endpoint::IoProcesses),
    ("/gpu/processes", Endpoint::GpuProcesses),
    ("/settings", Endpoint::Settings),
    ("/settings/save", Endpoint::SaveSettings),
    ("/settings/profile/delete", Endpoint::DeleteProfile),
    ("/timer", Endpoint::Timer),
    ("/timer/start", Endpoint::StartTimer),
    ("/timer/clear", Endpoint::ClearTimer),
    ("/process/windows", Endpoint::ProcessWindows),
    ("/present/workspace", Endpoint::PresentWorkspace),
    ("/present/window", Endpoint::PresentWindow),
];

impl Endpoint {
    fn at(path: &str) -> Option<Self> {
        ENDPOINTS.iter().find(|(known, _)| *known == path).map(|(_, endpoint)| *endpoint)
    }
}

/// Best effort. The launcher creates these session-local events only when captions are enabled.
/// Never open a handle named by a request. Tests must not signal a real presentation.
#[cfg(not(test))]
fn present(endpoint: Endpoint) {
    use windows::Win32::Foundation::CloseHandle;
    use windows::Win32::System::Threading::{EVENT_MODIFY_STATE, OpenEventW, SetEvent};
    use windows::core::w;

    let name = match endpoint {
        Endpoint::PresentWorkspace => w!("Local\\GlazeLauncher.Bar.Workspace"),
        Endpoint::PresentWindow => w!("Local\\GlazeLauncher.Bar.Window"),
        Endpoint::StartTimer => w!("Local\\GlazeLauncher.Bar.Timer"),
        _ => return,
    };
    // SAFETY: static UTF-16 names, valid handle closed once after SetEvent.
    unsafe {
        if let Ok(handle) = OpenEventW(EVENT_MODIFY_STATE, false, name) {
            let _ = SetEvent(handle);
            let _ = CloseHandle(handle);
        }
    }
}

#[cfg(test)]
fn present(_: Endpoint) {}

pub fn route(
    method: &str,
    url: &str,
    headers: &[(String, String)],
    body: &mut dyn Read,
    state: &mut State,
) -> Result<Reply, serde_json::Error> {
    let (path, query) = url.split_once('?').unwrap_or((url, ""));
    let Some(endpoint) = Endpoint::at(path) else {
        return Ok(Reply::bare(404));
    };
    let header = |name: &str, value: &str| {
        headers.iter().any(|(field, content)| field.eq_ignore_ascii_case(name) && content == value)
    };
    if !header("Origin", ZEBAR_ORIGIN) || !header("Host", ADDRESS) {
        return Ok(Reply::bare(403));
    }
    if method == "OPTIONS" {
        return Ok(Reply { status: 204, body: None, cors: true, preflight: true });
    }
    // POST only: Zebar's service worker caches cross-origin GETs.
    if method != "POST" {
        return Ok(Reply::bare(405));
    }

    let parameter = |name| {
        query
            .split('&')
            .filter_map(|parameter| parameter.split_once('='))
            .find(|(key, _)| *key == name)
            .map(|(_, value)| value)
    };
    let read_parameter = |name| parameter(name).and_then(|value| value.parse::<u64>().ok());
    // Seconds of history a widget asked for, capped at what the collector keeps.
    let seconds = |name| read_parameter(name).map_or(DEFAULT_LIMIT, |seconds| seconds as usize).min(HISTORY_LENGTH);

    let json = match endpoint {
        Endpoint::History => {
            history(state, read_parameter("session"), read_parameter("after"), seconds("limit"), parameter("view"))?
        }
        Endpoint::MemoryProcesses => serde_json::to_vec(&state.processes.memory_summary(seconds("window")))?,
        Endpoint::IoProcesses => serde_json::to_vec(&state.processes.io_summary(seconds("window")))?,
        Endpoint::CpuProcesses => serde_json::to_vec(&state.processes.cpu_summary(seconds("window")))?,
        Endpoint::GpuProcesses => match state.gpu.as_mut() {
            Some(gpu) => serde_json::to_vec(&gpu.processes(seconds("window")))?,
            None => serde_json::to_vec(&processes::Processes::<()> { window: 0, processes: Vec::new() })?,
        },
        Endpoint::Settings => serde_json::to_vec(&state.settings.snapshot())?,
        Endpoint::SaveSettings | Endpoint::DeleteProfile => {
            if let Err(status) = change_settings(endpoint, body, state) {
                return Ok(Reply::error(status));
            }
            serde_json::to_vec(&state.settings.snapshot())?
        }
        Endpoint::Timer | Endpoint::StartTimer | Endpoint::ClearTimer => {
            let result = match endpoint {
                Endpoint::StartTimer => state.timer.start(read_parameter("seconds")),
                Endpoint::ClearTimer => state.timer.clear(read_parameter("deadline")),
                _ => Ok(()),
            };
            if let Err(status) = result {
                return Ok(Reply::error(status));
            }
            if endpoint == Endpoint::StartTimer {
                present(endpoint);
            }
            serde_json::to_vec(&state.timer.active)?
        }
        Endpoint::PresentWorkspace | Endpoint::PresentWindow => {
            present(endpoint);
            b"null".to_vec()
        }
        Endpoint::ProcessWindows => {
            // `?pid=…&started=…` (Unix ms, from a process row). 400 for a malformed request, 410 when that process
            // isn't running any more (or its PID now names another one).
            let pid = read_parameter("pid").and_then(|pid| u32::try_from(pid).ok()).filter(|pid| *pid != 0);
            let (Some(pid), Some(started)) = (pid, read_parameter("started")) else {
                return Ok(Reply::error(400));
            };
            if !process_windows::same_process(state.processes.started(pid), process_windows::system_start(pid), started) {
                return Ok(Reply::error(410));
            }
            serde_json::to_vec(&ProcessWindows { windows: process_windows::visible_windows(pid) })?
        }
    };
    Ok(Reply::json(json))
}

/// The answer to `/process/windows`: window handles, as GlazeWM reports them.
#[derive(Serialize)]
struct ProcessWindows {
    windows: Vec<isize>,
}

/// `/settings/save` (the settings, plus the screen profile the caller was showing) and
/// `/settings/profile/delete` (`{ "key": … }`).
fn change_settings(endpoint: Endpoint, body: &mut dyn Read, state: &mut State) -> Result<(), u16> {
    let mut text = String::new();
    let body = body
        .take(MAX_BODY)
        .read_to_string(&mut text)
        .ok()
        .and_then(|_| serde_json::from_str::<Value>(&text).ok());
    let Some(Value::Object(mut body)) = body else { return Err(400) };
    // The screen profile the caller was showing (save), or the one to delete; neither is a settings field.
    let field = if endpoint == Endpoint::SaveSettings { "profile" } else { "key" };
    let profile = match body.remove(field) {
        None => None,
        Some(Value::String(key)) => Some(key),
        Some(_) => return Err(400),
    };
    if endpoint == Endpoint::DeleteProfile {
        return state.settings.delete_profile(&profile.ok_or(400u16)?);
    }
    let new_settings = serde_json::from_value::<settings::Settings>(Value::Object(body)).map_err(|_| 400u16)?;
    let was_repeating = state.settings.settings.repeat_timer_chime;
    let saved = state.settings.save(new_settings, profile.as_deref(), now_millis());
    let repeat_chime = state.settings.settings.repeat_timer_chime;
    if was_repeating != repeat_chime {
        state.timer.tick(repeat_chime);
    }
    saved
}

/// New samples since `after` in the caller's session (all of them for another session), at most `limit`.
fn history(
    state: &State,
    session: Option<u64>,
    after: Option<u64>,
    limit: usize,
    view: Option<&str>,
) -> Result<Vec<u8>, serde_json::Error> {
    let after = if session == Some(state.session) { after.unwrap_or(0) } else { 0 };
    let first = state
        .history
        .partition_point(|sample| sample.sequence <= after)
        .max(state.history.len().saturating_sub(limit));
    let samples = state.history.range(first..);
    let samples = match view {
        Some("drives") => HistorySamples::Drives(
            samples.map(|sample| DriveSample { sequence: sample.sequence, drive_rates: &sample.drive_rates }).collect(),
        ),
        Some("network") => HistorySamples::Network(
            samples.map(|sample| NetworkSample { sequence: sample.sequence, rates: &sample.network_rates }).collect(),
        ),
        Some("bar") => HistorySamples::Bar(
            samples
                .map(|sample| BarSample {
                    metrics: sample,
                    drive_rates: &sample.drive_rates,
                    network_rates: &sample.network_rates,
                })
                .collect(),
        ),
        _ => HistorySamples::Metrics(samples.collect()),
    };
    let empty = drive_io::Rates::new();
    serde_json::to_vec(&History {
        session: state.session,
        settings_version: state.settings.version,
        timer: state.timer.active,
        gpus: state.gpu.as_ref().map_or(&[], |gpu| &gpu.adapters),
        drive_rates: state.history.back().map_or(&empty, |sample| &sample.drive_rates),
        network: &state.network,
        internet_connected: state.internet_connected,
        battery: state.battery.as_ref(),
        samples,
    })
}

#[cfg(test)]
mod tests {
    use std::{collections::VecDeque, path::PathBuf, time::Instant};

    use sysinfo::System;

    use super::*;
    use crate::{Memory, processes, screens};

    const LAPTOP: &str = "1920x1200@150";

    struct Fixture {
        state: State,
        files: Vec<PathBuf>,
    }

    impl Drop for Fixture {
        fn drop(&mut self) {
            for file in &self.files {
                let _ = std::fs::remove_file(file);
            }
        }
    }

    fn fixture() -> Fixture {
        use std::sync::atomic::{AtomicU32, Ordering};
        static NEXT: AtomicU32 = AtomicU32::new(0);
        let file = |name: &str| {
            std::env::temp_dir().join(format!(
                "zebar-server-test-{}-{}-{name}.json",
                std::process::id(),
                NEXT.fetch_add(1, Ordering::Relaxed)
            ))
        };
        let (settings_file, timer_file) = (file("settings"), file("timer"));
        let mut history = VecDeque::new();
        for sequence in 1..=3 {
            history.push_back(Sample {
                sequence,
                total: 10,
                usage: vec![10, 20],
                memory: Memory { used: 1, available: 1, total: 2 },
                gpu: Vec::new(),
                drive_rates: drive_io::Rates::new(),
                network_rates: network::Rates::new(),
            });
        }
        let state = State {
            session: 42,
            history,
            system: System::new(),
            processes: processes::ProcessSampler::new(HISTORY_LENGTH, 1),
            gpu: None,
            disk: None,
            network_sampler: network::Sampler::default(),
            network: None,
            internet_connected: None,
            battery: None,
            network_failures: 0,
            retry_samplers_at: Instant::now(),
            settings: settings::SettingsStore::at(settings_file.clone()),
            screens: screens::Watcher::default(),
            timer: timer::TimerStore::at(timer_file.clone()),
        };
        Fixture { state, files: vec![settings_file, timer_file] }
    }

    fn zebar() -> Vec<(String, String)> {
        vec![("origin".into(), ZEBAR_ORIGIN.into()), ("Host".into(), ADDRESS.into())]
    }

    fn post(fixture: &mut Fixture, url: &str, body: &str) -> Reply {
        route("POST", url, &zebar(), &mut body.as_bytes(), &mut fixture.state).unwrap()
    }

    fn json(reply: &Reply) -> Value {
        serde_json::from_slice(reply.body.as_deref().expect("a JSON body")).unwrap()
    }

    #[test]
    fn presentation_signals_are_closed_and_payload_free() {
        let mut fixture = fixture();
        for path in ["/present/workspace", "/present/window"] {
            assert_eq!(json(&post(&mut fixture, path, "private")), Value::Null);
        }
        assert_eq!(post(&mut fixture, "/present/private", ""), Reply::bare(404));
    }

    #[test]
    fn every_endpoint_is_answered_and_unknown_paths_are_not_history() {
        let mut fixture = fixture();
        for (path, endpoint) in ENDPOINTS {
            let reply = post(&mut fixture, path, "{}");
            assert_ne!(reply.status, 404, "{path} is in the table but not answered");
            if reply.status == 200 {
                let has_samples = json(&reply).get("samples").is_some();
                assert_eq!(has_samples, endpoint == Endpoint::History, "{path} answers with its own data");
            }
        }
        for unknown in ["/", "/histories", "/history/extra", "/settings/", "/timer/stop", "/HISTORY"] {
            assert_eq!(post(&mut fixture, unknown, ""), Reply::bare(404), "{unknown}");
        }
    }

    #[test]
    fn only_zebar_may_ask_and_only_with_post() {        let mut fixture = fixture();
        let mut ask = |method: &str, url: &str, headers: Vec<(String, String)>| {
            route(method, url, &headers, &mut &b""[..], &mut fixture.state).unwrap()
        };
        assert_eq!(ask("POST", "/nothing", zebar()), Reply::bare(404));
        assert_eq!(ask("POST", "/history", vec![("Host".into(), ADDRESS.into())]), Reply::bare(403));
        let other_site = vec![("Origin".into(), "http://example.com".into()), ("Host".into(), ADDRESS.into())];
        assert_eq!(ask("POST", "/history", other_site), Reply::bare(403));
        let rebound = vec![("Origin".into(), ZEBAR_ORIGIN.into()), ("Host".into(), "evil.test:6128".into())];
        assert_eq!(ask("POST", "/history", rebound), Reply::bare(403), "DNS rebinding");
        assert_eq!(ask("GET", "/history", zebar()), Reply::bare(405));
        let preflight = ask("OPTIONS", "/settings/save", zebar());
        assert!(preflight.preflight && preflight.cors && preflight.status == 204);
    }

    #[test]
    fn history_sends_new_samples_in_the_requested_view() {
        let mut fixture = fixture();
        let all = json(&post(&mut fixture, "/history?session=0&after=0&limit=60", ""));
        assert_eq!(all["session"], 42);
        assert_eq!(all["samples"].as_array().unwrap().len(), 3);
        assert_eq!(all["samples"][0]["usage"], serde_json::json!([10, 20]));

        let newer = json(&post(&mut fixture, "/history?session=42&after=2&limit=60", ""));
        assert_eq!(newer["samples"].as_array().unwrap().len(), 1, "only what came after");
        let other_session = json(&post(&mut fixture, "/history?session=7&after=2&limit=60", ""));
        assert_eq!(other_session["samples"].as_array().unwrap().len(), 3, "a new collector sends everything");
        let limited = json(&post(&mut fixture, "/history?session=0&after=0&limit=2", ""));
        assert_eq!(limited["samples"][0]["sequence"], 2);

        fixture.state.internet_connected = Some(false);
        let bar = json(&post(&mut fixture, "/history?limit=60&view=bar", ""));
        assert_eq!(all.get("internetConnected"), Some(&Value::Null));
        assert_eq!(bar["internetConnected"], false);
        assert_eq!(bar.get("battery"), Some(&Value::Null), "no battery is null, not missing");
        fixture.state.battery = battery::battery_from(
            Some(battery::PowerStatus { ac_line: 0, flag: 2, percent: 38, life_time: 8100 }),
            None,
        );
        let bar = json(&post(&mut fixture, "/history?limit=60&view=bar", ""));
        assert_eq!(bar["battery"]["percent"], 38);
        assert_eq!(bar["battery"]["state"], "discharging");
        assert_eq!(bar["battery"]["secondsLeft"], 8100);
        let sample = &bar["samples"][0];
        assert!(sample["usage"].is_array() && sample["driveRates"].is_object() && sample["networkRates"].is_object());
        let drives = json(&post(&mut fixture, "/history?limit=60&view=drives", ""));
        assert_eq!(drives["samples"][0], serde_json::json!({ "sequence": 1, "driveRates": {} }));
        let network = json(&post(&mut fixture, "/history?limit=60&view=network", ""));
        assert_eq!(network["samples"][0], serde_json::json!({ "sequence": 1, "rates": {} }));
    }

    #[test]
    fn settings_changes_check_their_body_and_profile() {
        let mut fixture = fixture();
        assert_eq!(post(&mut fixture, "/settings/save", "not json"), Reply::error(400));
        assert_eq!(post(&mut fixture, "/settings/save", "[]"), Reply::error(400));
        assert_eq!(post(&mut fixture, r#"/settings/save"#, r#"{"barHeight":"tall"}"#), Reply::error(400));
        assert_eq!(post(&mut fixture, "/settings/save", r#"{"profile":5}"#), Reply::error(400));
        let oversized = format!(r#"{{"clockFormat":"{}"}}"#, "x".repeat(MAX_BODY as usize));
        assert_eq!(post(&mut fixture, "/settings/save", &oversized), Reply::error(400), "cut at the limit");

        fixture.state.settings.use_screens(LAPTOP, 1).unwrap();
        let stale = post(&mut fixture, "/settings/save", r#"{"historyMinutes":5,"profile":"1920x1080@100"}"#);
        assert_eq!(stale, Reply::error(409));
        let saved = post(&mut fixture, "/settings/save",
            &format!(r#"{{"historyMinutes":5,"showInternetStatus":false,"profile":"{LAPTOP}"}}"#));
        assert_eq!(json(&saved)["settings"]["historyMinutes"], 5);
        assert_eq!(json(&saved)["settings"]["showInternetStatus"], false);
        assert!(!fixture.state.settings.settings.show_internet_status);
        assert_eq!(json(&saved)["profile"]["key"], LAPTOP);

        assert_eq!(post(&mut fixture, "/settings/profile/delete", "{}"), Reply::error(400));
        assert_eq!(post(&mut fixture, "/settings/profile/delete", r#"{"key":"1024x768@100"}"#), Reply::error(404));
        assert_eq!(post(&mut fixture, "/settings/profile/delete", &format!(r#"{{"key":"{LAPTOP}"}}"#)), Reply::error(409));
    }

    #[test]
    fn process_windows_needs_a_running_process_and_its_start_time() {
        let mut fixture = fixture();
        for bad in ["", "?pid=0&started=1", "?pid=4294967296&started=1", "?pid=12", "?started=5", "?pid=x&started=1"] {
            assert_eq!(post(&mut fixture, &format!("/process/windows{bad}"), ""), Reply::error(400), "{bad}");
        }
        let own = std::process::id();
        assert_eq!(post(&mut fixture, &format!("/process/windows?pid={own}&started=1"), ""), Reply::error(410),
            "not in a sample yet");
        fixture.state.processes.sample();
        let started = fixture.state.processes.started(own).expect("the test process is in the sample");
        assert_eq!(post(&mut fixture, &format!("/process/windows?pid={own}&started={}", started + 1), ""),
            Reply::error(410), "another process with the same PID");
        let reply = json(&post(&mut fixture, &format!("/process/windows?pid={own}&started={started}"), ""));
        assert_eq!(reply, serde_json::json!({ "windows": [] }), "a test process has no visible windows");
    }

    #[test]
    fn timer_requests_report_their_status() {
        let mut fixture = fixture();
        assert_eq!(json(&post(&mut fixture, "/timer", "")), Value::Null);
        assert_eq!(post(&mut fixture, "/timer/start", ""), Reply::error(400));
        let started = json(&post(&mut fixture, "/timer/start?seconds=60", ""));
        assert_eq!(started["durationSeconds"], 60);
        assert_eq!(post(&mut fixture, "/timer/start?seconds=60", ""), Reply::error(409));
        assert_eq!(post(&mut fixture, "/timer/clear?deadline=1", ""), Reply::error(409));
        let deadline = started["deadlineMs"].as_u64().unwrap();
        assert_eq!(json(&post(&mut fixture, &format!("/timer/clear?deadline={deadline}"), "")), Value::Null);
    }
}
