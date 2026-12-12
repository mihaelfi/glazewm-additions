import { createSignal, onCleanup, onMount } from 'solid-js';
import { DEFAULT_CLOCK_FORMAT, validClockFormat } from './clock';
import { postToCollector, requestMetrics } from './collector';
import { readStored, storageKeys, writeStored } from './local-store';
import schema from './settings-schema.json';

export const DRIVE_ACTIVITY_MODES = ['none', 'marks', 'rates'] as const;
export type DriveActivityMode = typeof DRIVE_ACTIVITY_MODES[number];

export const DEFAULT_BAR_ORDER = ['battery', 'storage', 'ram', 'cpu', 'gpu', 'tilingDirection', 'weather', 'language', 'network'] as const;
export type BarLayoutItem = typeof DEFAULT_BAR_ORDER[number];
export const PANEL_BAR_ITEMS = ['storage', 'ram', 'cpu', 'gpu', 'network'] as const;
export type BarItem = typeof PANEL_BAR_ITEMS[number] | 'weather' | 'language' | 'battery' | 'tilingDirection';
export const LANGUAGE_DISPLAY_MODES = ['code', 'codeAndFlag', 'flag'] as const;
export type LanguageDisplay = typeof LANGUAGE_DISPLAY_MODES[number];
export const BATTERY_DISPLAY_MODES = ['both', 'number', 'icon'] as const;
export type BatteryDisplay = typeof BATTERY_DISPLAY_MODES[number];
/** `graph` shows the card's history graph; `compact` shows only its icon and value. */
export const METRIC_DISPLAY_MODES = ['graph', 'compact'] as const;
export type MetricDisplay = typeof METRIC_DISPLAY_MODES[number];
export type MetricItem = typeof PANEL_BAR_ITEMS[number];

/**
 * Widget settings. The collector keeps them in `settings.json` in the widget
 * pack folder (see `native/settings.rs`), so every bar and popup shares one copy.
 */
export interface Settings {
  /** How far back graphs, heatmaps and process averages look. */
  historyMinutes: number;
  barHeight: number;
  bar: Record<BarItem, boolean>;
  barOrder: readonly BarLayoutItem[];
  languageDisplay: LanguageDisplay;
  /** What the bar's battery card shows. */
  batteryDisplay: BatteryDisplay;
  /** Graph or compact, per metric card on the bar. */
  metricDisplay: Record<MetricItem, MetricDisplay>;
  /** Drive letters to show. `null` shows every drive, including ones added later. */
  drives: string[] | null;
  /** Activity shown on the bar. Missing letters show capacity only. */
  driveActivity: Partial<Record<string, DriveActivityMode>>;
  /** Name of the GPU the bar follows. `null` picks the one with the most video memory. */
  gpuAdapter: string | null;
  clockFormat: string;
  repeatTimerChime: boolean;
  showInternetStatus: boolean;
  /** Scroll the workspace strip to keep this monitor's displayed workspace in view (and wheel it sideways). */
  keepWorkspaceInView: boolean;
  /** Right-click (or the Menu key) on a workspace lists its windows. */
  workspaceWindowList: boolean;
  /** A small count beside an app icon on a workspace button when the app has several windows there. */
  workspaceAppCounts: boolean;
  /** A Show windows button on the popups' process rows. */
  processWindowList: boolean;
}

// The defaults and limits come from `settings-schema.json`, which a collector test checks against
// `native/settings.rs`. The lists above stay here for their types; `settings.test.ts` checks them
// against the schema.
export const HISTORY_CHOICES: readonly number[] = schema.historyChoices;
export const MIN_BAR_HEIGHT = schema.barHeight.min;
export const MAX_BAR_HEIGHT = schema.barHeight.max;
export const DEFAULT_BAR_HEIGHT = schema.defaults.barHeight;

export const DEFAULT_SETTINGS = schema.defaults as Settings;
export { schema as SETTINGS_SCHEMA };

interface SettingsSnapshot {
  version: number;
  settings: Settings;
  /** The active screen setup; null until the collector has read the screens (or an older collector). */
  profile?: ScreenProfile | null;
  /** Every remembered setup, most recently used first. */
  profiles?: ScreenProfile[];
  /** Set when the collector had to repair or couldn't read `settings.json`. */
  notice?: string;
}

/**
 * A screen setup with its own bar layout and height. The collector picks it from the
 * connected monitors; the other settings are shared by every setup.
 */
export interface ScreenProfile {
  /** `1920x1080@100+1920x1080@100`: each screen's resolution and scaling. */
  key: string;
  /** `2 screens: 1920×1080 ×2`. */
  name: string;
  /** Unix milliseconds. */
  lastUsed: number;
}

/** Thrown by `save` when the screens changed after the settings were read. */
export class ScreensChangedError extends Error {
  constructor() {
    super('The screen setup changed before the settings were saved');
  }
}

/** `60 s`, `5 min`. */
export const formatWindow = (seconds: number) =>
  seconds >= 60 && seconds % 60 === 0 ? `${seconds / 60} min` : `${seconds} s`;

/** A span on a graph's time axis, which can be half a window: `30 s`, `1 min`, `2.5 min`. */
export const formatSpan = (seconds: number) =>
  seconds >= 60 ? `${Number((seconds / 60).toFixed(1))} min` : `${Math.round(seconds)} s`;

export const showsDrive = (settings: Settings, letter: string) =>
  settings.drives === null || settings.drives.includes(letter);

const ALL_DRIVE_LETTERS = Array.from({ length: 26 }, (_, index) => String.fromCharCode(65 + index));

/**
 * The `drives` setting after showing or hiding one drive. `null` shows every drive. Once a drive is
 * hidden the list holds every letter A–Z except the hidden ones, so hidden drives stay hidden while
 * they're unplugged and drives seen for the first time still show. A list written before this
 * (only drives that were connected) counts unlisted connected drives as hidden.
 */
export function toggledDrives(saved: readonly string[] | null, present: readonly string[], letter: string, shown: boolean) {
  const listsOnlyConnected = saved !== null && saved.every(other => present.includes(other));
  const hidden = new Set(saved === null ? []
    : listsOnlyConnected ? present.filter(other => !saved.includes(other))
    : ALL_DRIVE_LETTERS.filter(other => !saved.includes(other)));
  if (shown) hidden.delete(letter);
  else hidden.add(letter);
  return hidden.size ? ALL_DRIVE_LETTERS.filter(other => !hidden.has(other)) : null;
}

export const driveActivityMode = (settings: Settings, letter: string): DriveActivityMode =>
  settings.driveActivity[letter] ?? 'none';

export const isCompact = (settings: Settings, item: MetricItem) => settings.metricDisplay[item] === 'compact';

function normalizeMetricDisplay(saved: Partial<Record<MetricItem, MetricDisplay>> | undefined) {
  const display = { ...DEFAULT_SETTINGS.metricDisplay };
  for (const item of PANEL_BAR_ITEMS) {
    const mode = saved?.[item];
    if (mode && METRIC_DISPLAY_MODES.includes(mode)) display[item] = mode;
  }
  return display;
}

function normalizeBarOrder(order: readonly BarLayoutItem[] | undefined) {
  const known = Array.isArray(order)
    ? order.filter(item => DEFAULT_BAR_ORDER.includes(item))
    : [];
  // Layouts saved before the battery was movable: it stays where it always was, at the left.
  if (known.length && !known.includes('battery')) known.unshift('battery');
  return [...new Set([...known, ...DEFAULT_BAR_ORDER])];
}

/** Index of the GPU the bar follows in the collector's adapter list. */
export function gpuIndex(settings: Settings, adapters: { name: string }[]) {
  const index = settings.gpuAdapter === null ? -1 : adapters.findIndex(gpu => gpu.name === settings.gpuAdapter);
  return Math.max(0, index);
}

/** On/off settings: a value that isn't a boolean (an older collector, a damaged cache) is the default. */
const SWITCHES = ['showInternetStatus', 'keepWorkspaceInView', 'workspaceWindowList', 'workspaceAppCounts', 'processWindowList'] as const;

/** Settings as the collector sent them (or an older collector, or the cache), with every value usable. */
export function normalizeSettings(saved: Partial<Settings>): Settings {
  const format = saved.clockFormat ?? '';
  const switches = Object.fromEntries(SWITCHES.map(key =>
    [key, typeof saved[key] === 'boolean' ? saved[key] : DEFAULT_SETTINGS[key]]));
  return {
    ...DEFAULT_SETTINGS,
    ...saved,
    ...switches,
    barHeight: Math.max(MIN_BAR_HEIGHT, Math.min(MAX_BAR_HEIGHT, saved.barHeight ?? DEFAULT_BAR_HEIGHT)),
    bar: { ...DEFAULT_SETTINGS.bar, ...saved.bar },
    barOrder: normalizeBarOrder(saved.barOrder),
    languageDisplay: saved.languageDisplay && LANGUAGE_DISPLAY_MODES.includes(saved.languageDisplay)
      ? saved.languageDisplay : DEFAULT_SETTINGS.languageDisplay,
    batteryDisplay: saved.batteryDisplay && BATTERY_DISPLAY_MODES.includes(saved.batteryDisplay)
      ? saved.batteryDisplay : DEFAULT_SETTINGS.batteryDisplay,
    metricDisplay: normalizeMetricDisplay(saved.metricDisplay),
    clockFormat: validClockFormat(format) ? format : DEFAULT_CLOCK_FORMAT,
  };
}

/** The last settings any widget saw (they share local storage), usable as they are. */
function cachedSettings(): Settings | undefined {
  const text = readStored(storageKeys.settings);
  try {
    return text ? normalizeSettings(JSON.parse(text) as Partial<Settings>) : undefined;
  } catch {
    return undefined;
  }
}

const rememberSettings = (settings: Settings) => writeStored(storageKeys.settings, JSON.stringify(settings));

/** How long a widget with no cached settings waits for the collector before showing the defaults. */
const DEFAULTS_AFTER_MS = 3000;

/**
 * Current settings. Long-lived widgets pass the `settingsVersion` the collector
 * reports with each history poll to `sync`, which refetches when it changes.
 *
 * They start from the last settings seen (cached in local storage), so the bar doesn't show the
 * default layout while the collector starts. `ready` turns true once there's something better
 * than a guess: the cache, the collector's answer, or after `DEFAULTS_AFTER_MS` the defaults.
 */
export function useSettings() {
  const cached = cachedSettings();
  const [settings, setSettings] = createSignal<Settings>(cached ?? DEFAULT_SETTINGS);
  const [ready, setReady] = createSignal(cached !== undefined);
  const [profile, setProfile] = createSignal<ScreenProfile | null>(null);
  const [profiles, setProfiles] = createSignal<ScreenProfile[]>([]);
  const [notice, setNotice] = createSignal<string>();
  const [loaded, setLoaded] = createSignal(false);
  /** Seconds of history every graph, heatmap and process list covers. */
  const historySeconds = () => settings().historyMinutes * 60;
  let version = 0;
  let fetching = false;

  function apply(snapshot: SettingsSnapshot) {
    version = snapshot.version;
    setProfile(snapshot.profile ?? null);
    setProfiles(snapshot.profiles ?? []);
    setNotice(snapshot.notice);
    setSettings(normalizeSettings(snapshot.settings));
    rememberSettings(snapshot.settings);
  }

  async function refresh() {
    if (fetching) return;
    fetching = true;
    try {
      const snapshot = await requestMetrics<SettingsSnapshot>('/settings');
      apply(snapshot);
      setLoaded(true);
      setReady(true);
    } catch {
      // Keep the current settings; the next sync tries again.
    } finally {
      fetching = false;
    }
  }

  function sync(collectorVersion: number | undefined) {
    if (collectorVersion !== undefined && collectorVersion !== version) void refresh();
  }

  async function post(path: string, body: unknown) {
    const response = await postToCollector(path, body, 2000);
    if (response.status === 409) throw new ScreensChangedError();
    if (!response.ok) throw new Error(`${path} failed with ${response.status}`);
    apply(await response.json() as SettingsSnapshot);
  }

  /** Saves to the active screen profile; rejects with `ScreensChangedError` if the screens changed meanwhile. */
  async function save(next: Settings) {
    const previous = settings();
    setSettings(next);
    try {
      const key = profile()?.key;
      await post('/settings/save', key ? { ...next, profile: key } : next);
    } catch (error) {
      setSettings(previous);
      // Show the new setup's profile.
      if (error instanceof ScreensChangedError) await refresh();
      throw error;
    }
  }

  /** Forgets a screen setup other than the active one. */
  async function deleteProfile(key: string) {
    try {
      await post('/settings/profile/delete', { key });
    } catch (error) {
      if (error instanceof ScreensChangedError) await refresh();
      throw error;
    }
  }

  onMount(() => {
    void refresh();
    const timer = setTimeout(() => setReady(true), DEFAULTS_AFTER_MS);
    onCleanup(() => clearTimeout(timer));
  });

  return { settings, historySeconds, ready, profile, profiles, notice, loaded, sync, save, deleteProfile, refresh };
}
