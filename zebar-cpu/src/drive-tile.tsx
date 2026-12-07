// One drive in Storage Activity: letter, name, capacity bar and free space, its read/write graph, and busy time with
// the current rates. Clicking it opens the drive in File Explorer.
import { createMemo, Show } from 'solid-js';
import type { DriveHistorySample, DriveRate } from './collector';
import { driveRateParts, driveSizeParts, formatDriveRate, formatDriveSize, type Drive } from './drives';
import { heatColor, STRESS_BUSY, STRESS_FULL } from './heat';
import { Quantity, SegmentMeter } from './meters';
import { MirrorGraph } from './throughput-graph';

export function DriveTile(props: {
  drive: Drive;
  rate: DriveRate | undefined;
  samples: readonly DriveHistorySample[];
  /** Seconds of history the graph covers. */
  length: number;
  ceiling: number;
  /** The feed is live, so a flat graph means the drive really was idle. */
  live: boolean;
  onOpen: (drive: Drive) => void;
}) {
  const drive = props.drive;
  const busy = () => props.rate?.busy ?? undefined;
  const lowSpace = () => drive.used >= STRESS_FULL;
  const idle = createMemo(() => props.samples.every(sample => {
    const history = sample.driveRates?.[drive.letter];
    return !history?.read && !history?.write;
  }));
  const free = () => driveSizeParts(drive.free);
  const readParts = () => driveRateParts(props.rate?.read);
  const writeParts = () => driveRateParts(props.rate?.write);
  return (
    <li>
      <button
        class="drive-tile popup-frame activity-tile"
        classList={{ 'low-space': lowSpace(), busy: !lowSpace() && (busy() ?? 0) >= STRESS_BUSY, idle: idle() }}
        style={{ '--full': heatColor(drive.used), '--busy': heatColor(busy() ?? 0) }}
        type="button"
        title={`Open ${drive.root} in File Explorer`}
        onClick={() => props.onOpen(drive)}
      >
        <span class="drive-tile-info">
          <span class="drive-tile-id">
            <b class="drive-letter chamfer">{drive.letter}:</b>
            <span class="drive-name" title={drive.label}>{drive.label}</span>
            <Show when={lowSpace()} fallback={
              <span class="drive-filesystem" title={drive.removable ? `${drive.fileSystem} · removable` : undefined}>
                {drive.fileSystem}
              </span>
            }>
              <span class="drive-flag">Low space</span>
            </Show>
          </span>
          <span class="drive-capacity">
            <SegmentMeter value={drive.used} segments={40} />
            <Quantity class="drive-used" value={Math.round(drive.used)} unit="%" color={heatColor(drive.used)} />
          </span>
          <span class="drive-free"><b>{free().value} {free().unit}</b> free of {formatDriveSize(drive.total)}</span>
        </span>
        <span class="drive-tile-graph">
          <MirrorGraph class="tile-graph" samples={props.samples} length={props.length} ceiling={props.ceiling}
            up={sample => sample.driveRates?.[drive.letter]?.read}
            down={sample => sample.driveRates?.[drive.letter]?.write} />
          <span class="graph-corner">{formatDriveRate(props.ceiling)}</span>
          <Show when={idle() && props.live}><span class="graph-idle">idle</span></Show>
        </span>
        <span class="drive-tile-rates">
          <Show when={busy() !== undefined}>
            <span class="drive-busy" title="Share of the last second the drive was busy">
              <span class="drive-key">Busy</span>
              <Quantity value={busy()!} unit="%" color={heatColor(busy()!)} />
              <SegmentMeter class="tile-meter" value={busy()} segments={10} />
            </span>
          </Show>
          <span class="drive-rate-line">
            <i class="swatch" /><span class="drive-key">Read</span>
            <Quantity value={readParts().value} unit={readParts().unit} />
          </span>
          <span class="drive-rate-line">
            <i class="swatch second" /><span class="drive-key">Write</span>
            <Quantity value={writeParts().value} unit={writeParts().unit} />
          </span>
        </span>
      </button>
    </li>
  );
}
