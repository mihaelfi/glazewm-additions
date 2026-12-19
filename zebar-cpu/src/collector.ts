// The collector's address, how to ask it, and the shapes it answers with. Every widget talks to it through here.
import schema from './settings-schema.json';

/** The shared collector (`native/`), one per machine for every bar and popup. */
export const COLLECTOR_URL = 'http://127.0.0.1:6128';

/** A poll returns about one sample; a full window can be hundreds of KB on a busy machine. */
const POLL_TIMEOUT_MS = 900;
export const FULL_FETCH_TIMEOUT_MS = 5000;

/**
 * Asks the collector. Always POST: Zebar's service worker caches cross-origin GET responses. No Content-Type
 * header, so a JSON `body` doesn't need a CORS preflight.
 */
export function postToCollector(path: string, body?: unknown, timeoutMs = POLL_TIMEOUT_MS) {
  return fetch(`${COLLECTOR_URL}${path}`, {
    method: 'POST',
    body: body === undefined ? undefined : JSON.stringify(body),
    signal: AbortSignal.timeout(timeoutMs),
  });
}

/** A successful bar action. No object names, click coordinates or user text cross this boundary. */
export function presentAction(action: 'workspace' | 'window') {
  void postToCollector('/present/' + action).catch(() => { /* Older or unavailable collector. */ });
}

/** Asks the collector and reads its JSON answer; rejects on any status but 200. */
export async function requestMetrics<T>(path: string, timeoutMs = POLL_TIMEOUT_MS): Promise<T> {
  const response = await postToCollector(path, undefined, timeoutMs);
  if (!response.ok) throw new Error(`Metrics collector returned ${response.status}`);
  return response.json();
}

/**
 * A process's visible top-level windows (`/process/windows`), checked by PID and start time: `gone` when that
 * process isn't running any more (or its PID now names another), `unavailable` for an older collector or none.
 */
export type ProcessWindows = { status: 'ok'; handles: number[] } | { status: 'gone' | 'unavailable' };

export async function processWindows(pid: number, started: number): Promise<ProcessWindows> {
  try {
    const response = await postToCollector(`/process/windows?pid=${pid}&started=${started}`, undefined, 2000);
    if (response.status === 410) return { status: 'gone' };
    if (!response.ok) return { status: 'unavailable' };
    const answer = await response.json() as { windows?: unknown };
    const handles = Array.isArray(answer.windows) ? answer.windows.filter(Number.isSafeInteger) as number[] : [];
    return { status: 'ok', handles };
  } catch {
    return { status: 'unavailable' };
  }
}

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
