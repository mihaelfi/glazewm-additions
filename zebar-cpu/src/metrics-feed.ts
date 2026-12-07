import { createEffect, createSignal, on, onCleanup, onMount, type Accessor } from 'solid-js';
import { currentWidget, shellSpawn } from 'zebar';
import schema from './settings-schema.json';
import type { Timer } from './timer';

/** Seconds of history used when no setting is available. */
export const DEFAULT_HISTORY_SECONDS = 60;

export interface MemorySample {
  used: number;
  available: number;
  total: number;
}

/** Engine groups, in the order the collector reports `GpuSample.engines` (shared with `native/gpu.rs`). */
export const GPU_ENGINES: readonly string[] = schema.gpuEngines;

export interface GpuAdapter {
  name: string;
  dedicatedTotal: number;
  sharedTotal: number;
}

export interface GpuSample {
  usage: number;
  engines: number[];
  dedicatedUsed: number;
  sharedUsed: number;
  temperature?: number;
}

export interface DriveRate {
  read: number | null;
  write: number | null;
  /** Percent of the last second the disk was busy. Missing from older collectors. */
  busy?: number | null;
}

export type DriveRates = Partial<Record<string, DriveRate>>;

export interface DriveHistorySample {
  sequence: number;
  driveRates: DriveRates;
}

export type NetworkKind = 'ethernet' | 'wifi';

export interface NetworkAdapter {
  id: string;
  name: string;
  kind: NetworkKind;
  /** Negotiated link speeds in bits per second, when known. */
  receiveLinkSpeed?: number | null;
  transmitLinkSpeed?: number | null;
}

export interface NetworkThroughput {
  download: number | null;
  upload: number | null;
}

export type NetworkRates = Partial<Record<string, NetworkThroughput>>;

export interface NetworkHistorySample {
  sequence: number;
  rates: NetworkRates;
}

export interface NetworkSnapshot {
  adapters: NetworkAdapter[];
  rates: NetworkRates;
  total: NetworkThroughput;
}

export interface MetricsSample {
  sequence: number;
  total: number;
  usage: number[];
  memory?: MemorySample;
  /** One entry per adapter in `gpus`; the first is the largest discrete card. */
  gpu?: GpuSample[];
}

/** The bar's sample: the regular one plus disk and network rates for its mini graphs. */
export interface BarSample extends MetricsSample {
  driveRates?: DriveRates;
  networkRates?: NetworkRates;
}

export function memoryPercent(memory?: MemorySample): number | undefined {
  return memory?.total ? memory.used / memory.total * 100 : undefined;
}

interface MetricsHistory<Sample> {
  session: number;
  settingsVersion?: number;
  timer?: Timer | null;
  gpus?: GpuAdapter[];
  driveRates?: DriveRates;
  network?: NetworkSnapshot | null;
  samples: Sample[];
}

type FeedStatus = 'starting' | 'live' | 'unavailable';

/** A poll returns about one sample; a full window can be hundreds of KB on a busy machine. */
const POLL_TIMEOUT_MS = 900;
const FULL_FETCH_TIMEOUT_MS = 5000;

export async function requestMetrics<T>(path: string, timeoutMs = POLL_TIMEOUT_MS): Promise<T> {
  // Zebar's service worker caches cross-origin GET responses.
  const response = await fetch(`http://127.0.0.1:6128${path}`, {
    method: 'POST',
    signal: AbortSignal.timeout(timeoutMs),
  });
  if (!response.ok) throw new Error(`Metrics collector returned ${response.status}`);
  return response.json();
}

/**
 * Polls the collector once a second and keeps the last `historySeconds` samples.
 * The bar passes `startCollector` so it can start the collector when it isn't running.
 */
export function useMetricsFeed(
  startCollector = false,
  historySeconds: Accessor<number> = () => DEFAULT_HISTORY_SECONDS,
) {
  return useHistoryFeed<MetricsSample>(historySeconds, startCollector);
}

/** The bar's feed. It also starts the collector when it isn't running. */
export function useBarFeed(historySeconds: Accessor<number>) {
  return useHistoryFeed<BarSample>(historySeconds, true, '&view=bar');
}

export function useDriveHistoryFeed(historySeconds: Accessor<number>) {
  return useHistoryFeed<DriveHistorySample>(historySeconds, false, '&view=drives');
}

export function useNetworkHistoryFeed(historySeconds: Accessor<number>) {
  return useHistoryFeed<NetworkHistorySample>(historySeconds, false, '&view=network');
}

function useHistoryFeed<Sample extends { sequence: number }>(
  historySeconds: Accessor<number>,
  startCollector: boolean,
  query = '',
) {
  const [samples, setSamples] = createSignal<Sample[]>([]);
  const [status, setStatus] = createSignal<FeedStatus>('starting');
  const [gpus, setGpus] = createSignal<GpuAdapter[]>([], {
    // The list comes with every poll; only a real change (a GPU added or rebuilt) updates it.
    equals: (previous, next) => previous.length === next.length && previous.every((gpu, index) =>
      gpu.name === next[index].name && gpu.dedicatedTotal === next[index].dedicatedTotal),
  });
  const [driveRates, setDriveRates] = createSignal<DriveRates>();
  const [network, setNetwork] = createSignal<NetworkSnapshot>();
  const [settingsVersion, setSettingsVersion] = createSignal<number>();
  const [activeTimer, setActiveTimer] = createSignal<Timer | null>(null, {
    equals: (previous, next) => previous?.deadlineMs === next?.deadlineMs
      && previous?.alarmAtMs === next?.alarmAtMs && previous?.durationSeconds === next?.durationSeconds,
  });
  let session = 0;
  let cachedLimit = 0;
  let lastSequence = 0;
  let lastSampleAt = 0;
  let retryAt = 0;
  let timer: number | undefined;
  let stopped = false;

  async function poll() {
    const startedAt = performance.now();
    try {
      const limit = historySeconds();
      const requestSession = limit > cachedLimit ? 0 : session;
      const history = await requestMetrics<MetricsHistory<Sample>>(
        `/history?session=${requestSession}&after=${lastSequence}&limit=${limit}${query}`,
        requestSession === 0 ? FULL_FETCH_TIMEOUT_MS : POLL_TIMEOUT_MS,
      );
      if (stopped) return;
      setSettingsVersion(history.settingsVersion);
      setActiveTimer(history.timer ?? null);
      setGpus(history.gpus ?? []);

      cachedLimit = Math.min(limit, historySeconds());
      if (requestSession === 0 || history.session !== session) {
        session = history.session;
        lastSequence = 0;
        lastSampleAt = 0;
        setSamples(history.samples.slice(-cachedLimit));
      } else if (history.samples.length) {
        setSamples(previous => [...previous, ...history.samples].slice(-cachedLimit));
      }

      const newest = history.samples.at(-1);
      if (newest) {
        lastSequence = newest.sequence;
        lastSampleAt = performance.now();
        setDriveRates(history.driveRates);
        setNetwork(history.network ?? undefined);
        setStatus('live');
      } else if (lastSampleAt === 0 || performance.now() - lastSampleAt > 3000) {
        setStatus(lastSampleAt === 0 ? 'starting' : 'unavailable');
      }
    } catch {
      if (stopped) return;
      if (lastSampleAt || startedAt > 4000) setStatus('unavailable');
      if (startCollector && startedAt >= retryAt) {
        retryAt = startedAt + 6000;
        try {
          const packPath = currentWidget().htmlPath.replace(/[\\/]dist[\\/][^\\/]+$/, '');
          const executable = `${packPath}\\zebar-cpu-collector.exe`;
          await shellSpawn(executable, []);
        } catch (error) {
          console.error('Could not start the metrics collector', error);
          setStatus('unavailable');
        }
      }
    } finally {
      if (!stopped) {
        timer = window.setTimeout(poll, Math.max(100, 1000 - (performance.now() - startedAt)));
      }
    }
  }

  createEffect(on(historySeconds, seconds => {
    cachedLimit = Math.min(cachedLimit, seconds);
    setSamples(current => current.slice(-seconds));
  }, { defer: true }));

  onMount(() => void poll());
  onCleanup(() => {
    stopped = true;
    window.clearTimeout(timer);
  });

  return {
    samples,
    status,
    gpus,
    settingsVersion,
    activeTimer,
    driveRates: () => status() === 'live' ? driveRates() : undefined,
    network: () => status() === 'live' ? network() : undefined,
  };
}
