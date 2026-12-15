import { createEffect, createSignal, on, onCleanup, onMount, type Accessor } from 'solid-js';
import { currentWidget, shellSpawn } from 'zebar';
import {
  FULL_FETCH_TIMEOUT_MS, requestMetrics, type DriveRates, type GpuAdapter, type MetricsSample, type BarSample,
  type DriveHistorySample, type NetworkHistorySample, type NetworkSnapshot,
} from './collector';
import { liveBattery, type CollectorBattery } from './battery';
import type { Timer } from './timer';

interface MetricsHistory<Sample> {
  session: number;
  settingsVersion?: number;
  timer?: Timer | null;
  gpus?: GpuAdapter[];
  driveRates?: DriveRates;
  network?: NetworkSnapshot | null;
  internetConnected?: boolean | null;
  /** `null` when there's no battery; missing from collectors older than the field. */
  battery?: CollectorBattery | null;
  samples: Sample[];
}

type FeedStatus = 'starting' | 'live' | 'unavailable';

/** A live feed with no new sample for this long shows as unavailable. */
const STALE_AFTER_MS = 3000;
/** A failed poll this soon after the page loaded still shows "starting": the collector may be starting too. */
const STARTUP_GRACE_MS = 4000;
/** The bar starts the collector again at most this often while polls fail. */
const RESPAWN_EVERY_MS = 6000;

/** The collector exe in the pack folder, from a widget page's path (`…\pack\dist\bar.html`). */
export const collectorPath = (htmlPath: string) =>
  `${htmlPath.replace(/[\\/]dist[\\/][^\\/]+$/, '')}\\zebar-cpu-collector.exe`;

/**
 * The samples a feed keeps after a poll, at most `limit`: the response alone when it starts a new window (`fresh`:
 * the first fetch, a longer window, a restarted collector), else the response appended to what was there.
 */
export function mergeSamples<Sample>(previous: readonly Sample[], incoming: readonly Sample[], fresh: boolean, limit: number) {
  return (fresh ? incoming : [...previous, ...incoming]).slice(-limit);
}

/** Polls the collector once a second and keeps the last `historySeconds` samples (the CPU, RAM and GPU popups). */
export function useMetricsFeed(historySeconds: Accessor<number>) {
  return useHistoryFeed<MetricsSample>(historySeconds, false);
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
  const [internetConnected, setInternetConnected] = createSignal<boolean>();
  const [battery, setBattery] = createSignal<CollectorBattery | null | undefined>(undefined, {
    // It comes with every poll; the card updates only when something it shows changes.
    equals: (previous, next) => previous === next || (!!previous && !!next && previous.percent === next.percent
      && previous.state === next.state && previous.secondsLeft === next.secondsLeft
      && previous.secondsToFull === next.secondsToFull),
  });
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
        requestSession === 0 ? FULL_FETCH_TIMEOUT_MS : undefined,
      );
      if (stopped) return;
      setSettingsVersion(history.settingsVersion);
      setActiveTimer(history.timer ?? null);
      setGpus(history.gpus ?? []);

      cachedLimit = Math.min(limit, historySeconds());
      const fresh = requestSession === 0 || history.session !== session;
      if (fresh) {
        session = history.session;
        lastSequence = 0;
        lastSampleAt = 0;
      }
      if (fresh || history.samples.length) {
        setSamples(previous => mergeSamples(previous, history.samples, fresh, cachedLimit));
      }

      const newest = history.samples.at(-1);
      if (newest) {
        lastSequence = newest.sequence;
        lastSampleAt = performance.now();
        setDriveRates(history.driveRates);
        setNetwork(history.network ?? undefined);
        setInternetConnected(history.internetConnected ?? undefined);
        setBattery(history.battery);
        setStatus('live');
      } else if (lastSampleAt === 0 || performance.now() - lastSampleAt > STALE_AFTER_MS) {
        setStatus(lastSampleAt === 0 ? 'starting' : 'unavailable');
      }
    } catch {
      if (stopped) return;
      // `startedAt` counts from page load: a widget that has been open a while says so at once.
      if (lastSampleAt || startedAt > STARTUP_GRACE_MS) setStatus('unavailable');
      if (startCollector && startedAt >= retryAt) {
        retryAt = startedAt + RESPAWN_EVERY_MS;
        try {
          await shellSpawn(collectorPath(currentWidget().htmlPath), []);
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
    internetConnected: () => status() === 'live' ? internetConnected() : undefined,
    battery: () => liveBattery(status() === 'live', battery()),
  };
}
