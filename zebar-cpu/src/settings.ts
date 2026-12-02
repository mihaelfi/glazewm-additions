import { createSignal, onMount } from 'solid-js';
import { DEFAULT_CLOCK_FORMAT, validClockFormat } from './clock';
import { requestMetrics } from './metrics-feed';

export type DriveActivityMode = 'none' | 'marks' | 'rates';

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
}

export const HISTORY_CHOICES = [1, 5, 10, 15];
export const MIN_BAR_HEIGHT = 34;
export const MAX_BAR_HEIGHT = 52;
export const DEFAULT_BAR_HEIGHT = 38;

export const DEFAULT_SETTINGS: Settings = {
  historyMinutes: 1,
  barHeight: DEFAULT_BAR_HEIGHT,
  bar: { storage: true, ram: true, cpu: true, gpu: true, network: true, weather: true, language: true, battery: true, tilingDirection: true },
  barOrder: DEFAULT_BAR_ORDER,
  languageDisplay: 'codeAndFlag',
  batteryDisplay: 'both',
  metricDisplay: { storage: 'graph', ram: 'graph', cpu: 'graph', gpu: 'graph', network: 'graph' },
  drives: null,
  driveActivity: {},
  gpuAdapter: null,
  clockFormat: DEFAULT_CLOCK_FORMAT,
  repeatTimerChime: true,
};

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

export const showsDrive = (settings: Settings, letter: string) =>
  settings.drives === null || settings.drives.includes(letter);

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

/**
 * Current settings. Long-lived widgets pass the `settingsVersion` the collector
 * reports with each history poll to `sync`, which refetches when it changes.
 */
export function useSettings() {
  const [settings, setSettings] = createSignal<Settings>(DEFAULT_SETTINGS);
  const [profile, setProfile] = createSignal<ScreenProfile | null>(null);
  const [profiles, setProfiles] = createSignal<ScreenProfile[]>([]);
  const [notice, setNotice] = createSignal<string>();
  const [loaded, setLoaded] = createSignal(false);
  let version = 0;
  let fetching = false;

  function apply(snapshot: SettingsSnapshot) {
    version = snapshot.version;
    setProfile(snapshot.profile ?? null);
    setProfiles(snapshot.profiles ?? []);
    setNotice(snapshot.notice);
    const format = snapshot.settings.clockFormat ?? '';
    setSettings({
      ...DEFAULT_SETTINGS,
      ...snapshot.settings,
      barHeight: Math.max(MIN_BAR_HEIGHT, Math.min(MAX_BAR_HEIGHT, snapshot.settings.barHeight ?? DEFAULT_BAR_HEIGHT)),
      bar: { ...DEFAULT_SETTINGS.bar, ...snapshot.settings.bar },
      barOrder: normalizeBarOrder(snapshot.settings.barOrder),
      languageDisplay: LANGUAGE_DISPLAY_MODES.includes(snapshot.settings.languageDisplay)
        ? snapshot.settings.languageDisplay : DEFAULT_SETTINGS.languageDisplay,
      batteryDisplay: BATTERY_DISPLAY_MODES.includes(snapshot.settings.batteryDisplay)
        ? snapshot.settings.batteryDisplay : DEFAULT_SETTINGS.batteryDisplay,
      metricDisplay: normalizeMetricDisplay(snapshot.settings.metricDisplay),
      clockFormat: validClockFormat(format) ? format : DEFAULT_CLOCK_FORMAT,
    });
  }

  async function refresh() {
    if (fetching) return;
    fetching = true;
    try {
      const snapshot = await requestMetrics<SettingsSnapshot>('/settings');
      apply(snapshot);
      setLoaded(true);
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
    const response = await fetch(`http://127.0.0.1:6128${path}`, {
      method: 'POST',
      body: JSON.stringify(body),
      signal: AbortSignal.timeout(2000),
    });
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

  onMount(() => void refresh());

  return { settings, profile, profiles, notice, loaded, sync, save, deleteProfile, refresh };
}
