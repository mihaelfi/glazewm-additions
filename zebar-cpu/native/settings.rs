//! Widget settings, kept in `settings.json` next to the collector exe (the
//! widget pack folder). The collector owns the file so every bar and popup
//! reads one copy, and the file can also be edited by hand.
//!
//! The bar layout and height are kept per screen setup (a screen profile, see
//! `screens.rs`). The file's top-level fields always hold the active setup's
//! layout, so an older collector still reads the last layout in use, and
//! `profiles` holds every remembered setup's layout.

use std::{
    collections::BTreeMap,
    io,
    path::{Path, PathBuf},
    time::{SystemTime, UNIX_EPOCH},
};

use serde::{Deserialize, Serialize, de::DeserializeOwned};
use serde_json::{Map, Value};
use crate::{log, screens, state_file};

/// History lengths offered in the Settings popup, in minutes.
pub const HISTORY_CHOICES: [u32; 4] = [1, 5, 10, 15];
/// Samples the collector keeps: enough for the longest choice.
pub const MAX_HISTORY_SECONDS: usize = 15 * 60;
const FILE_NAME: &str = "settings.json";
const MAX_ADAPTER_NAME: usize = 128;
const DEFAULT_CLOCK_FORMAT: &str = "yyyy-MM-dd HH:mm";
/// Longest custom clock format, in UTF-16 units (the widgets measure JavaScript string length).
const MAX_CLOCK_FORMAT: usize = 80;
const DEFAULT_BAR_HEIGHT: u32 = 38;
const MIN_BAR_HEIGHT: u32 = 34;
const MAX_BAR_HEIGHT: u32 = 52;
/// Screen setups remembered at most; the one unused longest goes first.
const MAX_PROFILES: usize = 16;
const DEFAULT_BAR_ORDER: [&str; 9] = [
    "battery", "storage", "ram", "cpu", "gpu", "tilingDirection", "weather", "language", "network",
];

#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Settings {
    /// How far back graphs, heatmaps and process averages look.
    pub history_minutes: u32,
    /// The bar layout and height, kept per screen setup.
    #[serde(flatten)]
    pub layout: Layout,
    /// Drive letters shown in storage. `None` shows every drive, including new ones.
    pub drives: Option<Vec<String>>,
    /// Bar activity modes by drive letter. Missing letters show capacity only.
    pub drive_activity: BTreeMap<String, DriveActivity>,
    /// Name of the GPU the bar follows. `None` picks the one with the most video memory.
    pub gpu_adapter: Option<String>,
    pub clock_format: String,
    pub repeat_timer_chime: bool,
    pub show_internet_status: bool,
    /// The bar keeps each monitor's displayed workspace in view when its workspace strip overflows.
    pub keep_workspace_in_view: bool,
    /// Right-click (or the Menu key) on a workspace button opens the window picker for that workspace.
    pub workspace_window_list: bool,
    /// A small window count beside a repeated app's icon on the workspace buttons.
    pub workspace_app_counts: bool,
    /// A Show windows button on the popups' process rows, opening the window picker for that process.
    pub process_window_list: bool,
}

/// What a screen profile keeps for its screen setup; everything else in `Settings` is shared.
/// The fields sit at the top level of `settings.json` and of each profile entry.
#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Layout {
    pub bar_height: u32,
    pub bar: BarItems,
    pub bar_order: Vec<String>,
    pub language_display: LanguageDisplay,
    pub battery_display: BatteryDisplay,
    /// Graph or compact, per metric card on the bar.
    pub metric_display: MetricDisplays,
}

#[derive(Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum DriveActivity {
    Marks,
    Rates,
    #[serde(other)]
    None,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum LanguageDisplay {
    Code,
    Flag,
    #[default]
    #[serde(other)]
    CodeAndFlag,
}

/// What the bar's battery card shows.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum BatteryDisplay {
    Number,
    Icon,
    #[default]
    #[serde(other)]
    Both,
}

/// A metric card on the bar: its history graph, or only its icon and value.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum MetricDisplay {
    Compact,
    #[default]
    #[serde(other)]
    Graph,
}

#[derive(Clone, Default, Serialize, Deserialize)]
#[serde(default)]
pub struct MetricDisplays {
    pub storage: MetricDisplay,
    pub ram: MetricDisplay,
    pub cpu: MetricDisplay,
    pub gpu: MetricDisplay,
    pub network: MetricDisplay,
}

#[derive(Clone, Serialize, Deserialize)]
#[serde(default)]
pub struct BarItems {
    pub storage: bool,
    pub ram: bool,
    pub cpu: bool,
    pub gpu: bool,
    pub network: bool,
    pub weather: bool,
    pub language: bool,
    pub battery: bool,
    #[serde(rename = "tilingDirection")]
    pub tiling_direction: bool,
}

impl Default for Settings {
    fn default() -> Self {
        Self {
            history_minutes: 1,
            layout: Layout::default(),
            drives: None,
            gpu_adapter: None,
            drive_activity: BTreeMap::new(),
            clock_format: DEFAULT_CLOCK_FORMAT.into(),
            repeat_timer_chime: true,
            show_internet_status: true,
            keep_workspace_in_view: true,
            workspace_window_list: true,
            workspace_app_counts: false,
            process_window_list: true,
        }
    }
}

impl Default for Layout {
    fn default() -> Self {
        Self {
            bar_height: DEFAULT_BAR_HEIGHT,
            bar: BarItems::default(),
            bar_order: DEFAULT_BAR_ORDER.map(str::to_owned).into(),
            language_display: LanguageDisplay::default(),
            battery_display: BatteryDisplay::default(),
            metric_display: MetricDisplays::default(),
        }
    }
}

impl Default for BarItems {
    fn default() -> Self {
        Self {
            storage: true, ram: true, cpu: true, gpu: true, network: true, weather: true, language: true, battery: true,
            tiling_direction: true,
        }
    }
}

/// A screen setup's layout and when it was last used.
#[derive(Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Profile {
    #[serde(flatten)]
    pub layout: Layout,
    /// Unix milliseconds when this setup was last active.
    pub last_used: u64,
}

impl Profile {
    fn sanitized(self) -> Self {
        let settings = Settings { layout: self.layout, ..Settings::default() };
        settings.sanitized().profile(self.last_used)
    }
}

impl Settings {
    fn profile(&self, last_used: u64) -> Profile {
        Profile { layout: self.layout.clone(), last_used }
    }

    fn apply_profile(&mut self, profile: &Profile) {
        self.layout = profile.layout.clone();
    }

    /// Fixes values a hand edit or an old file could get wrong.
    fn sanitized(mut self) -> Self {
        self.layout.bar_height = self.layout.bar_height.clamp(MIN_BAR_HEIGHT, MAX_BAR_HEIGHT);
        if !HISTORY_CHOICES.contains(&self.history_minutes) {
            self.history_minutes = Settings::default().history_minutes;
        }
        let bar = &self.layout.bar;
        // Keep access to the metric popups independently of weather, language and battery.
        if !(bar.storage || bar.ram || bar.cpu || bar.gpu || bar.network) {
            self.layout.bar = BarItems {
                weather: bar.weather, language: bar.language, battery: bar.battery, tiling_direction: bar.tiling_direction,
                ..BarItems::default()
            };
        }
        // Layouts saved before the battery was movable keep it where it always was, at the left.
        if !self.layout.bar_order.is_empty() && !self.layout.bar_order.iter().any(|item| item == "battery") {
            self.layout.bar_order.insert(0, "battery".into());
        }
        let mut order = Vec::with_capacity(DEFAULT_BAR_ORDER.len());
        for item in self.layout.bar_order.into_iter().chain(DEFAULT_BAR_ORDER.map(str::to_owned)) {
            if DEFAULT_BAR_ORDER.contains(&item.as_str()) && !order.contains(&item) {
                order.push(item);
            }
        }
        self.layout.bar_order = order;
        if let Some(drives) = &mut self.drives {
            drives.retain(|letter| valid_drive_letter(letter));
            drives.sort();
            drives.dedup();
        }
        self.drive_activity.retain(|letter, mode| valid_drive_letter(letter) && *mode != DriveActivity::None);
        self.gpu_adapter = self
            .gpu_adapter
            .map(|name| name.trim().chars().take(MAX_ADAPTER_NAME).collect::<String>())
            .filter(|name| !name.is_empty());
        self.clock_format = self.clock_format.trim().to_owned();
        if self.clock_format.is_empty() || self.clock_format.encode_utf16().count() > MAX_CLOCK_FORMAT
            || self.clock_format.chars().any(char::is_control)
            || !self.clock_format.matches('\'').count().is_multiple_of(2)
        {
            self.clock_format = DEFAULT_CLOCK_FORMAT.into();
        }
        self
    }
}

fn valid_drive_letter(letter: &str) -> bool {
    matches!(letter.as_bytes(), [letter] if letter.is_ascii_uppercase())
}

#[derive(Serialize)]
pub struct Snapshot<'a> {
    version: u64,
    settings: &'a Settings,
    /// The active screen setup; `null` until the screens have been read.
    profile: Option<ProfileInfo>,
    /// Every remembered setup, most recently used first.
    profiles: Vec<ProfileInfo>,
    /// Set when `settings.json` couldn't be read as it was; Settings shows it.
    #[serde(skip_serializing_if = "Option::is_none")]
    notice: Option<&'a str>,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ProfileInfo {
    key: String,
    name: String,
    last_used: u64,
}

/// `settings.json` as written: the settings, then the profiles.
#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct StoredFile<'a> {
    #[serde(flatten)]
    settings: &'a Settings,
    #[serde(skip_serializing_if = "Option::is_none")]
    active_profile: Option<&'a str>,
    #[serde(skip_serializing_if = "BTreeMap::is_empty")]
    profiles: &'a BTreeMap<String, Profile>,
}

pub struct SettingsStore {
    path: Option<PathBuf>,
    pub settings: Settings,
    /// Changes on every save, so widgets know to fetch the settings again.
    pub version: u64,
    profiles: BTreeMap<String, Profile>,
    /// The screen setup in use; its profile always matches the layout in `settings`.
    active: Option<String>,
    /// The setup the file says was active when it was written.
    stored_active: Option<String>,
    /// Fields of the stored file that didn't fit and were reset, as `bar.gpu` or `profiles.<key>`.
    repaired: Vec<String>,
    /// The file couldn't be read at all: nothing is written until the user saves in Settings,
    /// so a file that can still be fixed by hand isn't replaced by defaults.
    hold_writes: bool,
    notice: Option<String>,
}

impl SettingsStore {
    pub fn load() -> Self {
        Self::open(state_file::beside_executable(FILE_NAME))
    }

    #[cfg(test)]
    pub fn at(path: PathBuf) -> Self {
        Self::open(Some(path))
    }

    fn open(path: Option<PathBuf>) -> Self {
        let stored = path.as_deref().map_or(state_file::Stored::Missing, state_file::read_value);
        let (stored, unreadable) = match stored {
            state_file::Stored::Missing => (Value::Null, None),
            state_file::Stored::Value(value @ Value::Object(_)) => (value, None),
            state_file::Stored::Value(_) => (Value::Null, Some("not a JSON object".to_owned())),
            state_file::Stored::Unreadable(reason) => (Value::Null, Some(reason)),
        };
        let mut store = Self::from_value(path, stored);
        if unreadable.is_none() && store.repaired.is_empty() {
            return store;
        }
        let copy = store.path.as_deref().and_then(keep_copy);
        let copy_name = copy.as_deref().and_then(Path::file_name).map(|name| name.to_string_lossy().into_owned());
        let kept = copy_name.as_ref().map_or(String::new(), |name| format!(" The original is kept as {name}."));
        if let Some(reason) = unreadable {
            store.hold_writes = true;
            log::write(&format!("settings.json unreadable ({reason}); using defaults, not writing until a save.{kept}"));
            store.notice = Some(format!(
                "settings.json couldn't be read, so the defaults are in use. The file is left as it is until you change a setting.{kept}"
            ));
        } else {
            let fields = store.repaired.join(", ");
            log::write(&format!("settings.json repaired; reset: {fields}.{kept}"));
            store.notice = Some(format!("Some values in settings.json were invalid and were reset: {fields}.{kept}"));
        }
        store
    }

    fn from_value(path: Option<PathBuf>, stored: Value) -> Self {
        let mut fields = match stored {
            Value::Object(fields) => fields,
            _ => Map::new(),
        };
        let mut repaired = Vec::new();
        let stored_profiles = fields.remove("profiles");
        let stored_active = match fields.remove("activeProfile") {
            None | Some(Value::Null) => None,
            Some(Value::String(key)) => Some(key),
            Some(_) => {
                repaired.push("activeProfile".to_owned());
                None
            }
        };
        let settings = lenient::<Settings>(fields, "", &mut repaired).sanitized();
        // A broken profile or key is dropped on its own; the others stay.
        let mut profiles = BTreeMap::new();
        match stored_profiles {
            None | Some(Value::Null) => {}
            Some(Value::Object(stored_profiles)) => {
                for (key, profile) in stored_profiles {
                    let Value::Object(profile) = profile else {
                        repaired.push(format!("profiles.{key}"));
                        continue;
                    };
                    if screens::parse(&key).is_none() {
                        repaired.push(format!("profiles.{key}"));
                        continue;
                    }
                    let profile = lenient::<Profile>(profile, &format!("profiles.{key}."), &mut repaired);
                    profiles.insert(key, profile.sanitized());
                }
            }
            Some(_) => repaired.push("profiles".to_owned()),
        }
        let mut store = Self {
            path,
            settings,
            // Unique per run, so bars that saw an earlier collector's version still refetch.
            version: SystemTime::now().duration_since(UNIX_EPOCH).map_or(1, |time| time.as_millis() as u64),
            profiles,
            active: None,
            stored_active,
            repaired,
            hold_writes: false,
            notice: None,
        };
        store.prune();
        store
    }

    pub fn active_profile(&self) -> Option<&str> {
        self.active.as_deref()
    }

    pub fn snapshot(&self) -> Snapshot<'_> {
        let info = |key: &String, profile: &Profile| ProfileInfo {
            key: key.clone(),
            name: screens::name(key),
            last_used: profile.last_used,
        };
        let mut profiles: Vec<_> = self.profiles.iter().map(|(key, profile)| info(key, profile)).collect();
        profiles.sort_by_key(|profile| std::cmp::Reverse(profile.last_used));
        Snapshot {
            version: self.version,
            settings: &self.settings,
            profile: self.active.as_ref().and_then(|key| Some(info(key, self.profiles.get(key)?))),
            profiles,
            notice: self.notice.as_deref(),
        }
    }

    /// Switches to the profile for a screen setup. A setup seen for the first time
    /// starts with the layout in use. The switch applies even if writing fails.
    pub fn use_screens(&mut self, key: &str, now: u64) -> io::Result<()> {
        if self.active.as_deref() == Some(key) {
            return Ok(());
        }
        let starting = self.active.is_none();
        if let Some(previous) = self.active.take()
            && let Some(profile) = self.profiles.get_mut(&previous)
        {
            profile.last_used = now;
        }
        // On start, the file's top-level layout is the latest one for the setup it was
        // written on (and may have been edited by hand), so it wins over the profile copy.
        let resuming = starting && self.stored_active.as_deref() == Some(key);
        if !resuming && let Some(profile) = self.profiles.get(key) {
            self.settings.apply_profile(profile);
        }
        self.profiles.insert(key.to_owned(), self.settings.profile(now));
        self.active = Some(key.to_owned());
        self.prune();
        self.version += 1;
        if self.hold_writes {
            return Ok(());
        }
        self.write()
    }

    /// Saves new settings; the layout goes to the active screen profile. `profile`
    /// is the one the caller was editing: a different one means the screens
    /// changed meanwhile, and the save is refused with 409.
    pub fn save(&mut self, settings: Settings, profile: Option<&str>, now: u64) -> Result<(), u16> {
        if profile.is_some() && profile != self.active.as_deref() {
            return Err(409);
        }
        let settings = settings.sanitized();
        let mut profiles = self.profiles.clone();
        if let Some(active) = &self.active {
            profiles.insert(active.clone(), settings.profile(now));
        }
        self.write_file(&settings, &profiles).map_err(|error| {
            log::write(&format!("settings save failed: {error}"));
            500u16
        })?;
        self.settings = settings;
        self.profiles = profiles;
        self.wrote_by_request();
        Ok(())
    }

    /// Forgets a screen setup other than the active one.
    pub fn delete_profile(&mut self, key: &str) -> Result<(), u16> {
        if self.active.as_deref() == Some(key) {
            return Err(409);
        }
        let mut profiles = self.profiles.clone();
        if profiles.remove(key).is_none() {
            return Err(404);
        }
        self.write_file(&self.settings, &profiles).map_err(|error| {
            log::write(&format!("settings save failed: {error}"));
            500u16
        })?;
        self.profiles = profiles;
        self.wrote_by_request();
        Ok(())
    }

    /// The user changed something in Settings, so the file now holds what they see.
    fn wrote_by_request(&mut self) {
        self.version += 1;
        self.hold_writes = false;
        self.notice = None;
    }

    fn prune(&mut self) {
        while self.profiles.len() > MAX_PROFILES {
            let oldest = self
                .profiles
                .iter()
                .filter(|(key, _)| self.active.as_ref() != Some(*key))
                .min_by_key(|(_, profile)| profile.last_used)
                .map(|(key, _)| key.clone());
            let Some(oldest) = oldest else { break };
            self.profiles.remove(&oldest);
        }
    }

    fn write(&mut self) -> io::Result<()> {
        self.write_file(&self.settings, &self.profiles)
    }

    fn write_file(&self, settings: &Settings, profiles: &BTreeMap<String, Profile>) -> io::Result<()> {
        let file = StoredFile { settings, active_profile: self.active.as_deref(), profiles };
        state_file::write(self.path.as_deref(), &file)
    }
}

/// Reads `stored` as a `#[serde(default)]` struct, dropping only the fields that don't fit;
/// for an object field (such as `bar`), only its entries that don't fit. Their names go to `dropped`.
fn lenient<T: DeserializeOwned + Default>(stored: Map<String, Value>, prefix: &str, dropped: &mut Vec<String>) -> T {
    let fits = |fields: &Map<String, Value>| serde_json::from_value::<T>(Value::Object(fields.clone())).is_ok();
    if fits(&stored) {
        return serde_json::from_value(Value::Object(stored)).unwrap_or_default();
    }
    let mut accepted = Map::new();
    for (key, value) in stored {
        accepted.insert(key.clone(), value.clone());
        if fits(&accepted) {
            continue;
        }
        accepted.insert(key.clone(), Value::Object(Map::new()));
        if let Value::Object(entries) = value
            && fits(&accepted)
        {
            let mut kept = Map::new();
            for (entry, entry_value) in entries {
                kept.insert(entry.clone(), entry_value);
                accepted.insert(key.clone(), Value::Object(kept.clone()));
                if !fits(&accepted) {
                    kept.remove(&entry);
                    dropped.push(format!("{prefix}{key}.{entry}"));
                }
            }
            accepted.insert(key, Value::Object(kept));
            continue;
        }
        accepted.remove(&key);
        dropped.push(format!("{prefix}{key}"));
    }
    serde_json::from_value(Value::Object(accepted)).unwrap_or_default()
}

/// Copies a file that needed repair to `settings.json.bad-<unix ms>` beside it.
fn keep_copy(path: &Path) -> Option<PathBuf> {
    let millis = SystemTime::now().duration_since(UNIX_EPOCH).ok()?.as_millis();
    let name = format!("{}.bad-{millis}", path.file_name()?.to_string_lossy());
    let copy = path.with_file_name(name);
    std::fs::copy(path, &copy).ok().map(|_| copy)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn older_settings_keep_the_default_order_and_existing_visibility() {
        let settings = serde_json::from_str::<Settings>(r#"{"bar":{"gpu":false,"network":false}}"#)
            .unwrap()
            .sanitized();
        assert_eq!(settings.layout.bar_order, DEFAULT_BAR_ORDER);
        assert!(!settings.layout.bar.gpu && !settings.layout.bar.network);
        assert!(settings.layout.bar.weather && settings.layout.bar.language);
        assert_eq!(settings.layout.language_display, LanguageDisplay::CodeAndFlag);
    }

    #[test]
    fn language_display_round_trips_and_falls_back_for_unknown_modes() {
        for (stored, mode) in [
            ("code", LanguageDisplay::Code),
            ("flag", LanguageDisplay::Flag),
            ("codeAndFlag", LanguageDisplay::CodeAndFlag),
            ("unknown", LanguageDisplay::CodeAndFlag),
        ] {
            let input = serde_json::json!({ "languageDisplay": stored, "bar": { "language": false } });
            let settings = serde_json::from_value::<Settings>(input).unwrap().sanitized();
            assert_eq!(settings.layout.language_display, mode);
            assert!(!settings.layout.bar.language);
            let saved = serde_json::to_value(&settings).unwrap();
            let restored = serde_json::from_value::<Settings>(saved).unwrap();
            assert_eq!(restored.layout.language_display, mode);
        }
    }

    #[test]
    fn bar_order_ignores_unknown_items_and_restores_missing_ones() {
        let settings = serde_json::from_str::<Settings>(
            r#"{"barOrder":["language","gpu","network","gpu","unknown"],"bar":{"language":false}}"#,
        )
        .unwrap()
        .sanitized();
        assert_eq!(
            settings.layout.bar_order,
            ["battery", "language", "gpu", "network", "storage", "ram", "cpu", "tilingDirection", "weather"]
        );
        assert!(!settings.layout.bar.language);
    }

    #[test]
    fn layouts_saved_before_network_was_movable_append_it() {
        let settings = serde_json::from_str::<Settings>(
            r#"{"barOrder":["language","gpu","storage","ram","cpu","tilingDirection","weather"]}"#,
        )
        .unwrap()
        .sanitized();
        assert_eq!(
            settings.layout.bar_order,
            ["battery", "language", "gpu", "storage", "ram", "cpu", "tilingDirection", "weather", "network"]
        );
    }

    #[test]
    fn battery_keeps_its_place_and_display_falls_back() {
        let settings = serde_json::from_str::<Settings>(
            r#"{"barOrder":["storage","battery","ram"],"batteryDisplay":"icon","bar":{"battery":false}}"#,
        )
        .unwrap()
        .sanitized();
        assert_eq!(settings.layout.bar_order[..3], ["storage", "battery", "ram"]);
        assert_eq!(settings.layout.battery_display, BatteryDisplay::Icon);
        assert!(!settings.layout.bar.battery);
        let unknown = serde_json::from_str::<Settings>(r#"{"batteryDisplay":"sparkles"}"#).unwrap().sanitized();
        assert_eq!(unknown.layout.battery_display, BatteryDisplay::Both);
        assert!(unknown.layout.bar.battery);
    }

    #[test]
    fn metric_display_defaults_to_graph_round_trips_and_falls_back() {
        let old = serde_json::from_str::<Settings>(r#"{"batteryDisplay":"icon"}"#).unwrap().sanitized();
        for mode in [old.layout.metric_display.storage, old.layout.metric_display.ram, old.layout.metric_display.cpu,
            old.layout.metric_display.gpu, old.layout.metric_display.network] {
            assert_eq!(mode, MetricDisplay::Graph);
        }
        let settings = serde_json::from_str::<Settings>(
            r#"{"metricDisplay":{"ram":"compact","cpu":"sparkles","network":"compact","unknown":"compact"}}"#,
        )
        .unwrap()
        .sanitized();
        let saved = serde_json::to_value(&settings).unwrap();
        assert_eq!(
            saved["metricDisplay"],
            serde_json::json!({ "storage": "graph", "ram": "compact", "cpu": "graph", "gpu": "graph", "network": "compact" })
        );
        let restored = serde_json::from_value::<Settings>(saved).unwrap();
        assert_eq!(restored.layout.metric_display.ram, MetricDisplay::Compact);
        assert_eq!(restored.layout.metric_display.cpu, MetricDisplay::Graph);
    }

    #[test]
    fn keeping_metric_panels_accessible_preserves_indicator_visibility() {
        let settings = serde_json::from_str::<Settings>(
            r#"{"bar":{"storage":false,"ram":false,"cpu":false,"gpu":false,"network":false,"weather":false,"language":false}}"#,
        )
        .unwrap()
        .sanitized();
        assert!(settings.layout.bar.storage && settings.layout.bar.ram && settings.layout.bar.cpu && settings.layout.bar.gpu && settings.layout.bar.network);
        assert!(!settings.layout.bar.weather && !settings.layout.bar.language);
        let hidden = serde_json::from_str::<Settings>(
            r#"{"bar":{"storage":false,"ram":false,"cpu":false,"gpu":false,"network":false,"tilingDirection":false}}"#,
        )
        .unwrap()
        .sanitized();
        assert!(hidden.layout.bar.cpu && !hidden.layout.bar.tiling_direction);
    }

    #[test]
    fn tiling_direction_is_shown_unless_hidden_in_old_files_and_profiles() {
        let mut stored = old_file();
        stored["profiles"] = serde_json::json!({
            LAPTOP: { "bar": { "battery": false } },
            DOCKED: { "bar": { "tilingDirection": false } },
        });
        let (mut store, path) = store_with(Some(stored));
        assert!(store.settings.layout.bar.tiling_direction, "an old file shows it");
        store.use_screens(LAPTOP, 10).unwrap();
        assert!(store.settings.layout.bar.tiling_direction && !store.settings.layout.bar.battery, "a profile without the key shows it");
        store.use_screens(DOCKED, 20).unwrap();
        assert!(!store.settings.layout.bar.tiling_direction);
        let saved = file(&path);
        assert_eq!(saved["bar"]["tilingDirection"], false);
        assert_eq!(saved["profiles"][LAPTOP]["bar"]["tilingDirection"], true);
        remove(&path);
    }

    const LAPTOP: &str = "1920x1200@150";
    const DOCKED: &str = "1920x1080@100+1920x1080@100+1920x1080@100";

    /// A store backed by its own temporary file.
    fn store_with(file: Option<Value>) -> (SettingsStore, PathBuf) {
        use std::sync::atomic::{AtomicU32, Ordering};
        static NEXT: AtomicU32 = AtomicU32::new(0);
        let path = std::env::temp_dir().join(format!(
            "zebar-settings-test-{}-{}.json",
            std::process::id(),
            NEXT.fetch_add(1, Ordering::Relaxed)
        ));
        let _ = std::fs::remove_file(&path);
        if let Some(file) = file {
            std::fs::write(&path, serde_json::to_vec(&file).unwrap()).unwrap();
        }
        (reload(&path), path)
    }

    fn reload(path: &Path) -> SettingsStore {
        SettingsStore::open(Some(path.to_path_buf()))
    }

    /// The widgets read their defaults and choices from this file; it must say what the collector does.
    #[test]
    fn the_shared_schema_matches_the_collector() {
        let schema: Value = serde_json::from_str(include_str!("../src/settings-schema.json")).unwrap();
        assert_eq!(schema["defaults"], serde_json::to_value(Settings::default()).unwrap());
        assert_eq!(schema["historyChoices"], serde_json::json!(HISTORY_CHOICES));
        assert_eq!(schema["barHeight"], serde_json::json!({ "min": MIN_BAR_HEIGHT, "max": MAX_BAR_HEIGHT }));
        fn round_trips<T: DeserializeOwned + Serialize>(modes: &Value) -> usize {
            let modes = modes.as_array().unwrap();
            for mode in modes {
                let parsed: T = serde_json::from_value(mode.clone()).unwrap();
                assert_eq!(&serde_json::to_value(parsed).unwrap(), mode, "a mode the collector doesn't know");
            }
            modes.len()
        }
        assert_eq!(round_trips::<LanguageDisplay>(&schema["modes"]["languageDisplay"]), 3);
        assert_eq!(round_trips::<BatteryDisplay>(&schema["modes"]["batteryDisplay"]), 3);
        assert_eq!(round_trips::<MetricDisplay>(&schema["modes"]["metricDisplay"]), 2);
        assert_eq!(round_trips::<DriveActivity>(&schema["modes"]["driveActivity"]), 3);
        assert_eq!(schema["gpuEngines"], serde_json::json!(crate::gpu::ENGINE_GROUPS), "the order of GPU sample engines");
    }

    /// The widgets check a custom clock format before saving with the same examples (`settings.test.ts`).
    #[test]
    fn clock_formats_follow_the_shared_rules() {
        let schema: Value = serde_json::from_str(include_str!("../src/settings-schema.json")).unwrap();
        let rules = &schema["clockFormat"];
        assert_eq!(rules["maxLength"], MAX_CLOCK_FORMAT);
        let sanitized = |format: &str| Settings { clock_format: format.into(), ..Settings::default() }.sanitized().clock_format;
        let examples = |name: &str| rules[name].as_array().unwrap().iter().map(|format| format.as_str().unwrap().to_owned());
        let longest = "H".repeat(MAX_CLOCK_FORMAT);
        for format in examples("valid").chain([longest.clone()]) {
            assert_eq!(sanitized(&format), format.trim(), "{format:?} is kept");
        }
        for format in examples("invalid").chain([longest + "H"]) {
            assert_eq!(sanitized(&format), DEFAULT_CLOCK_FORMAT, "{format:?} is replaced");
        }
    }

    /// Removes a test file and any `.bad-…` copies of it.
    fn remove(path: &Path) {
        let name = path.file_name().unwrap().to_string_lossy().into_owned();
        for entry in std::fs::read_dir(path.parent().unwrap()).unwrap().flatten() {
            if entry.file_name().to_string_lossy().starts_with(&name) {
                let _ = std::fs::remove_file(entry.path());
            }
        }
    }

    fn bad_copies(path: &Path) -> Vec<PathBuf> {
        let prefix = format!("{}.bad-", path.file_name().unwrap().to_string_lossy());
        std::fs::read_dir(path.parent().unwrap())
            .unwrap()
            .flatten()
            .filter(|entry| entry.file_name().to_string_lossy().starts_with(&prefix))
            .map(|entry| entry.path())
            .collect()
    }

    #[test]
    fn a_wrong_typed_field_resets_only_that_field_and_keeps_a_copy() {
        let mut stored = old_file();
        stored["barHeight"] = "44".into();
        stored["bar"]["gpu"] = "no".into();
        stored["driveActivity"] = serde_json::json!({ "C": "rates", "D": 5 });
        stored["activeProfile"] = LAPTOP.into();
        stored["profiles"] = serde_json::json!({ LAPTOP: { "barHeight": 40, "metricDisplay": { "ram": 3 }, "lastUsed": 1 } });
        let (mut store, path) = store_with(Some(stored));
        assert_eq!(store.repaired, ["bar.gpu", "barHeight", "driveActivity.D", "profiles.1920x1200@150.metricDisplay.ram"]);
        assert_eq!(store.settings.history_minutes, 5);
        assert_eq!(store.settings.clock_format, "HH:mm");
        assert_eq!(store.settings.drives.as_deref(), Some(&["C".to_owned()][..]));
        assert!(!store.settings.layout.bar.weather && store.settings.layout.bar.gpu, "the other bar items keep their values");
        assert_eq!(store.settings.layout.bar_height, DEFAULT_BAR_HEIGHT);
        assert!(store.settings.drive_activity.contains_key("C"));
        assert_eq!(bad_copies(&path).len(), 1);
        assert!(serde_json::to_value(store.snapshot()).unwrap()["notice"].as_str().unwrap().contains("barHeight"));

        // The repaired file is written as usual.
        store.use_screens(LAPTOP, 10).unwrap();
        assert_eq!(file(&path)["historyMinutes"], 5);
        assert_eq!(file(&path)["barHeight"], DEFAULT_BAR_HEIGHT);
        remove(&path);
    }

    #[test]
    fn a_file_that_isnt_json_is_kept_until_the_user_saves() {
        let (_, path) = store_with(None);
        let broken = "{ \"historyMinutes\": 15, }";
        std::fs::write(&path, broken).unwrap();
        let mut store = reload(&path);
        assert!(store.hold_writes);
        assert_eq!(store.settings.history_minutes, 1);
        store.use_screens(LAPTOP, 10).unwrap();
        store.use_screens(DOCKED, 20).unwrap();
        assert_eq!(std::fs::read_to_string(&path).unwrap(), broken, "screen switches don't overwrite it");
        assert_eq!(std::fs::read_to_string(&bad_copies(&path)[0]).unwrap(), broken);
        assert!(store.snapshot().notice.is_some());

        let mut settings = store.settings.clone();
        settings.history_minutes = 10;
        store.save(settings, Some(DOCKED), 30).unwrap();
        assert_eq!(file(&path)["historyMinutes"], 10, "an explicit save writes the file");
        assert!(store.snapshot().notice.is_none() && !store.hold_writes);
        remove(&path);
    }

    #[test]
    fn a_file_with_a_byte_order_mark_still_loads() {
        let (_, path) = store_with(None);
        std::fs::write(&path, format!("\u{feff}{}", old_file())).unwrap();
        let store = reload(&path);
        assert_eq!(store.settings.history_minutes, 5);
        assert!(store.repaired.is_empty() && !store.hold_writes && bad_copies(&path).is_empty());
        remove(&path);
    }

    #[test]
    fn each_run_starts_from_a_new_version() {
        let (store, path) = store_with(Some(old_file()));
        assert!(store.version > 1_600_000_000_000, "milliseconds, so a restart never repeats an earlier version");
        remove(&path);
    }

    fn file(path: &Path) -> Value {
        serde_json::from_slice(&std::fs::read(path).unwrap()).unwrap()
    }

    fn compact_ram(store: &SettingsStore) -> Settings {
        let mut settings = store.settings.clone();
        settings.layout.metric_display.ram = MetricDisplay::Compact;
        settings.layout.bar.battery = false;
        settings.layout.bar_height = 44;
        settings
    }

    fn old_file() -> Value {
        serde_json::json!({
            "historyMinutes": 5, "barHeight": 40,
            "bar": { "storage": true, "ram": true, "cpu": true, "gpu": true, "network": true,
                "weather": false, "language": true, "battery": true },
            "barOrder": ["storage", "ram", "cpu", "gpu", "weather", "tilingDirection", "battery", "language", "network"],
            "languageDisplay": "flag", "batteryDisplay": "icon",
            "drives": ["C"], "driveActivity": { "C": "rates" }, "gpuAdapter": null,
            "clockFormat": "HH:mm", "repeatTimerChime": false
        })
    }

    #[test]
    fn an_old_file_loads_unchanged_and_becomes_the_first_profile() {
        let (mut store, path) = store_with(Some(old_file()));
        let before = serde_json::to_value(&store.settings).unwrap();
        assert!(store.snapshot().profile.is_none());
        store.use_screens(LAPTOP, 10).unwrap();
        assert_eq!(serde_json::to_value(&store.settings).unwrap(), before, "same settings after the first detection");
        let saved = file(&path);
        assert_eq!(saved["activeProfile"], LAPTOP);
        assert_eq!(saved["barHeight"], 40);
        let profile = &saved["profiles"][LAPTOP];
        for field in ["barHeight", "bar", "barOrder", "languageDisplay", "batteryDisplay", "metricDisplay"] {
            assert_eq!(profile[field], before[field], "{field}");
        }
        assert_eq!(profile["lastUsed"], 10);
        assert!(profile.get("historyMinutes").is_none() && profile.get("drives").is_none());
        let snapshot = serde_json::to_value(store.snapshot()).unwrap();
        assert_eq!(snapshot["profile"], serde_json::json!({ "key": LAPTOP, "name": "1 screen: 1920×1200 @150%", "lastUsed": 10 }));
        // An older collector ignores the profiles and reads the same layout.
        let old_reader = serde_json::from_value::<Settings>(saved).unwrap().sanitized();
        assert_eq!(serde_json::to_value(&old_reader).unwrap(), before);
        remove(&path);
    }

    #[test]
    fn a_new_setup_copies_the_last_layout_and_each_setup_keeps_its_own() {
        let (mut store, path) = store_with(Some(old_file()));
        store.use_screens(LAPTOP, 10).unwrap();
        let laptop = serde_json::to_value(&store.settings).unwrap();

        store.use_screens(DOCKED, 20).unwrap();
        assert_eq!(serde_json::to_value(&store.settings).unwrap(), laptop, "docked starts as a copy");
        let version = store.version;
        let mut docked = compact_ram(&store);
        docked.history_minutes = 10;
        docked.clock_format = "HH:mm:ss".into();
        store.save(docked, Some(DOCKED), 30).unwrap();
        assert!(store.version > version);

        store.use_screens(LAPTOP, 40).unwrap();
        assert_eq!(store.settings.layout.metric_display.ram, MetricDisplay::Graph);
        assert!(store.settings.layout.bar.battery);
        assert_eq!(store.settings.layout.bar_height, 40);
        assert_eq!(store.settings.history_minutes, 10, "shared settings follow every setup");
        assert_eq!(store.settings.clock_format, "HH:mm:ss");

        store.use_screens(DOCKED, 50).unwrap();
        assert_eq!(store.settings.layout.metric_display.ram, MetricDisplay::Compact);
        assert!(!store.settings.layout.bar.battery);
        assert_eq!(store.settings.layout.bar_height, 44);

        let names: Vec<_> = store.snapshot().profiles.into_iter().map(|profile| (profile.name, profile.last_used)).collect();
        assert_eq!(names, [("3 screens: 1920×1080 ×3".into(), 50), ("1 screen: 1920×1200 @150%".into(), 50)],
            "a setup was last used when it was left");
        remove(&path);
    }

    #[test]
    fn restarting_restores_the_detected_setup_and_keeps_hand_edits_to_the_active_one() {
        let (mut store, path) = store_with(Some(old_file()));
        store.use_screens(LAPTOP, 10).unwrap();
        store.use_screens(DOCKED, 20).unwrap();
        store.save(compact_ram(&store), Some(DOCKED), 30).unwrap();

        // Restarting on the laptop applies the laptop profile, not the docked top level.
        let mut restarted = reload(&path);
        assert_eq!(restarted.settings.layout.bar_height, 44);
        restarted.use_screens(LAPTOP, 40).unwrap();
        assert_eq!(restarted.settings.layout.bar_height, 40);
        assert_eq!(file(&path)["barHeight"], 40, "the top level mirrors the active profile");

        // A hand edit to the top level of the setup that is still connected survives a restart.
        let mut edited = file(&path);
        edited["barHeight"] = 50.into();
        std::fs::write(&path, serde_json::to_vec(&edited).unwrap()).unwrap();
        let mut restarted = reload(&path);
        restarted.use_screens(LAPTOP, 50).unwrap();
        assert_eq!(restarted.settings.layout.bar_height, 50);
        assert_eq!(file(&path)["profiles"][LAPTOP]["barHeight"], 50);
        remove(&path);
    }

    #[test]
    fn saves_for_another_setup_are_refused_and_saves_without_a_profile_still_work() {
        let (mut store, path) = store_with(None);
        let unchanged = compact_ram(&store);
        assert_eq!(store.save(unchanged.clone(), Some(LAPTOP), 5), Err(409), "no setup known yet");
        store.save(unchanged.clone(), None, 5).unwrap();
        assert!(file(&path).get("profiles").is_none(), "no profiles before the screens are read");

        store.use_screens(LAPTOP, 10).unwrap();
        store.use_screens(DOCKED, 20).unwrap();
        let version = store.version;
        let mut stale = store.settings.clone();
        stale.layout.bar_height = 34;
        assert_eq!(store.save(stale.clone(), Some(LAPTOP), 30), Err(409));
        assert_eq!(store.version, version);
        assert_eq!(store.settings.layout.bar_height, 44);
        store.save(stale, None, 30).unwrap();
        assert_eq!(file(&path)["profiles"][DOCKED]["barHeight"], 34, "a client without profiles saves to the active one");
        assert_eq!(file(&path)["profiles"][LAPTOP]["barHeight"], 44);
        remove(&path);
    }

    #[test]
    fn deleting_keeps_the_active_profile() {
        let (mut store, path) = store_with(None);
        store.use_screens(LAPTOP, 10).unwrap();
        store.use_screens(DOCKED, 20).unwrap();
        assert_eq!(store.delete_profile(DOCKED), Err(409));
        assert_eq!(store.delete_profile("2560x1440@100"), Err(404));
        store.delete_profile(LAPTOP).unwrap();
        let saved = file(&path);
        assert_eq!(saved["profiles"].as_object().unwrap().len(), 1);
        assert!(saved["profiles"].get(DOCKED).is_some());
        remove(&path);
    }

    #[test]
    fn stored_profiles_are_cleaned_capped_and_bad_ones_dropped() {
        let mut stored = old_file();
        let mut profiles = serde_json::Map::new();
        for index in 0..20u64 {
            profiles.insert(format!("{}x1080@100", 1000 + index), serde_json::json!({ "lastUsed": index }));
        }
        profiles.insert("not a key".into(), serde_json::json!({}));
        profiles.insert("1280x720@100".into(), serde_json::json!("not a profile"));
        profiles.insert("1024x768@100".into(), serde_json::json!({
            "barHeight": 99, "bar": { "storage": false, "ram": false, "cpu": false, "gpu": false, "network": false },
            "barOrder": ["gpu"], "batteryDisplay": "sparkles", "lastUsed": 100,
        }));
        stored["profiles"] = profiles.into();
        let (mut store, path) = store_with(Some(stored));
        assert_eq!(store.profiles.len(), MAX_PROFILES);
        assert!(!store.profiles.contains_key("1000x1080@100"), "the least recently used go first");
        assert!(!store.profiles.contains_key("not a key") && !store.profiles.contains_key("1280x720@100"));

        store.use_screens("1024x768@100", 200).unwrap();
        assert_eq!(store.settings.layout.bar_height, 52);
        assert!(store.settings.layout.bar.cpu, "a metric card stays on");
        assert_eq!(store.settings.layout.bar_order[..2], ["battery", "gpu"]);
        assert_eq!(store.settings.layout.battery_display, BatteryDisplay::Both);
        assert_eq!(store.settings.history_minutes, 5, "shared settings are untouched");

        store.use_screens("3840x2160@150", 300).unwrap();
        assert_eq!(store.profiles.len(), MAX_PROFILES);
        assert!(store.profiles.contains_key("3840x2160@150") && store.profiles.contains_key("1024x768@100"));
        assert!(!store.profiles.contains_key("1005x1080@100"));
        remove(&path);
    }
}
