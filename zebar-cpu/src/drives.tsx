import { createMemo, For, Match, Switch } from 'solid-js';
import { createStore, reconcile } from 'solid-js/store';
import { createProvider, type Disk } from 'zebar';
import { heatColor, STRESS_BUSY, STRESS_FULL } from './heat';
import { CapacityRing } from './meters';
import type { DriveRate, DriveRates } from './metrics-feed';
import type { DriveActivityMode } from './settings';
import { throughputCeiling, throughputParts, withUnit } from './throughput';
import { MirrorGraph } from './throughput-graph';

// Free space changes slowly, so drives refresh once a minute rather than every second.
const REFRESH_MS = 60_000;
const gibibyte = 1024 ** 3;
const tebibyte = 1024 ** 4;
const rateUnits = ['B/s', 'KB/s', 'MB/s', 'GB/s', 'TB/s'];

/** Binary units with GB/TB labels, the way Explorer shows drive sizes. */
export function driveSizeParts(bytes: number) {
  if (bytes >= tebibyte) return { value: (bytes / tebibyte).toFixed(1), unit: 'TB' };
  if (bytes >= 10 * gibibyte) return { value: String(Math.round(bytes / gibibyte)), unit: 'GB' };
  return { value: (bytes / gibibyte).toFixed(1), unit: 'GB' };
}

export const formatDriveSize = (bytes: number) => withUnit(driveSizeParts(bytes));

export function formatDriveRate(bytes: number | null | undefined) {
  return withUnit(driveRateParts(bytes));
}

export interface Drive {
  /** `C` */
  letter: string;
  /** `C:\` */
  root: string;
  label: string;
  fileSystem: string;
  removable: boolean;
  free: number;
  total: number;
  used: number;
}

/** Nearly full, or busy most of the last second: the drive needs attention. */
export const isStressed = (drive: Drive, rate: DriveRate | undefined) =>
  drive.used >= STRESS_FULL || (rate?.busy ?? 0) >= STRESS_BUSY;

/** The fullest of the nearly full drives, else the busiest of the very busy ones. */
export function mostStressed(drives: readonly Drive[], rates: DriveRates | undefined) {
  const full = drives.filter(drive => drive.used >= STRESS_FULL).sort((a, b) => b.used - a.used)[0];
  if (full) return full;
  return drives
    .filter(drive => (rates?.[drive.letter]?.busy ?? 0) >= STRESS_BUSY)
    .sort((a, b) => (rates?.[b.letter]?.busy ?? 0) - (rates?.[a.letter]?.busy ?? 0))[0];
}

/** Shared scale for drive throughput graphs: at least 1 KB/s, rounded up to 1, 2 or 5. */
export function driveCeiling(samples: readonly { driveRates?: DriveRates }[], letters: readonly string[]) {
  let peak = 1000;
  for (const sample of samples) {
    for (const letter of letters) {
      const rate = sample.driveRates?.[letter];
      peak = Math.max(peak, rate?.read ?? 0, rate?.write ?? 0);
    }
  }
  return throughputCeiling(peak);
}

export const driveRateParts = (bytes: number | null | undefined) => throughputParts(bytes, rateUnits);

export const describeDrive = (drive: Drive) =>
  `${drive.letter}: ${formatDriveSize(drive.free)} free of ${formatDriveSize(drive.total)} (${Math.round(drive.used)}% used)`;

export function describeDriveActivity(rates: DriveRates[string]) {
  const busy = rates?.busy == null ? '' : ` · Busy ${rates.busy}%`;
  return `Read ${formatDriveRate(rates?.read)} · Write ${formatDriveRate(rates?.write)}${busy}`;
}

function toDrive(disk: Disk): Drive | null {
  const total = disk.totalSpace.bytes;
  if (!total) return null;
  const free = disk.availableSpace.bytes;
  const letter = disk.mountPoint.replace(/[:\\/]+$/, '').toUpperCase();
  return {
    letter,
    root: `${letter}:\\`,
    label: disk.name?.trim() || 'Local Disk',
    fileSystem: disk.fileSystem,
    removable: disk.isRemovable,
    free,
    total,
    used: (1 - free / total) * 100,
  };
}

/** Drives from Zebar's disk provider, sorted by letter. Each drive keeps its object across
 * refreshes (only its values change), so lists keyed by drive don't rebuild every minute. */
export function useDrives() {
  const disk = createProvider({ type: 'disk', refreshInterval: REFRESH_MS });
  const [drives, setDrives] = createStore<Drive[]>([]);
  const update = (output: typeof disk.output) => setDrives(reconcile(
    (output?.disks ?? [])
      .map(toDrive)
      .filter((drive): drive is Drive => drive !== null)
      .sort((left, right) => left.letter.localeCompare(right.letter)),
    { key: 'letter' },
  ));
  update(disk.output);
  disk.onOutput(update);
  return () => drives;
}

function DriveRateRow(props: { direction: 'R' | 'W'; bytes: number | null | undefined }) {
  const parts = createMemo(() => driveRateParts(props.bytes));
  return (
    <span class="drive-rate" classList={{ idle: !props.bytes }}>
      <b class={props.direction === 'R' ? 'drive-rate-read' : 'drive-rate-write'}>{props.direction}</b>
      <span class="drive-rate-value">{parts().value}</span>
      <span class="drive-rate-unit">{parts().unit}</span>
    </span>
  );
}

/** Compact storage: each drive's letter and used %, heat-coloured by fullness. */
export function DriveUsage(props: { drives: Drive[]; rates?: DriveRates }) {
  return (
    <span class="drive-usage" aria-hidden="true">
      <For each={props.drives}>
        {drive => (
          <span class="drive-usage-item" classList={{ stress: isStressed(drive, props.rates?.[drive.letter]) }}
            style={{ '--full': heatColor(drive.used) }}>
            <b class="drive-usage-letter">{drive.letter}</b>
            <span class="drive-usage-value">{Math.round(drive.used)}<small>%</small></span>
          </span>
        )}
      </For>
    </span>
  );
}

/**
 * Per drive: a heat-coloured capacity ring, then the drive's bar display: a mirrored read/write
 * mini graph (Activity marks), live rates, or nothing.
 */
export function DriveBars<Sample extends { sequence: number; driveRates?: DriveRates }>(props: {
  drives: Drive[];
  rates?: DriveRates;
  samples: readonly Sample[];
  length: number;
  mode: (letter: string) => DriveActivityMode;
}) {
  const ceiling = createMemo(() => driveCeiling(
    props.samples,
    props.drives.filter(drive => props.mode(drive.letter) === 'marks').map(drive => drive.letter),
  ));
  return (
    <span class="drive-bars" aria-hidden="true">
      <For each={props.drives}>
        {drive => {
          const mode = () => props.mode(drive.letter);
          const read = createMemo(() => props.rates?.[drive.letter]?.read);
          const write = createMemo(() => props.rates?.[drive.letter]?.write);
          return (
            <span class="drive-bar" classList={{ stress: isStressed(drive, props.rates?.[drive.letter]) }}
              style={{ '--full': heatColor(drive.used) }}>
              <CapacityRing used={drive.used} label={drive.letter} />
              <Switch>
                <Match when={mode() === 'marks'}>
                  <MirrorGraph class="drive-bar-graph" compact samples={props.samples} length={props.length}
                    ceiling={ceiling()}
                    up={sample => sample.driveRates?.[drive.letter]?.read}
                    down={sample => sample.driveRates?.[drive.letter]?.write} />
                </Match>
                <Match when={mode() === 'rates'}>
                  <span class="drive-bar-rates">
                    <DriveRateRow direction="R" bytes={read()} />
                    <DriveRateRow direction="W" bytes={write()} />
                  </span>
                </Match>
              </Switch>
            </span>
          );
        }}
      </For>
    </span>
  );
}