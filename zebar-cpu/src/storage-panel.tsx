import { createEffect, createMemo, For, Show } from 'solid-js';
import { render } from 'solid-js/web';
import { resizeActivityPanel, storagePanelHeight, useCloseActivityPanel } from './activity-panel';
import { BarIcon } from './bar-icon';
import { openInExplorer } from './explorer';
import { IoProcesses } from './io-processes';
import { heatColor, STRESS_BUSY, STRESS_FULL } from './heat';
import { Quantity, SegmentMeter } from './meters';
import { useDriveHistoryFeed } from './metrics-feed';
import { PanelHeader, PanelStatus } from './panel-header';
import { PanelSection } from './panel-section';
import { PanelTabs, usePanelTab } from './panel-tabs';
import { formatWindow, showsDrive, useSettings } from './settings';
import {
  driveCeiling, driveRateParts, driveSizeParts, formatDriveRate, formatDriveSize, mostStressed, useDrives, type Drive,
} from './drives';
import { MirrorGraph } from './throughput-graph';
import './widget.css';
import './activity-popup.css';
import './storage.css';

function sum(values: (number | null | undefined)[]) {
  return values.some(value => value != null) ? values.reduce<number>((total, value) => total + (value ?? 0), 0) : undefined;
}

const tabs = [
  { id: 'drives', label: 'Drives', icon: 'storage' },
  { id: 'processes', label: 'Processes', icon: 'list' },
] as const;

function StoragePanel() {
  const close = useCloseActivityPanel();
  const { settings, sync } = useSettings();
  const historySeconds = () => settings().historyMinutes * 60;
  const { samples, status, driveRates, settingsVersion } = useDriveHistoryFeed(historySeconds);
  createEffect(() => sync(settingsVersion()));
  const allDrives = useDrives();
  const drives = createMemo(() => allDrives().filter(drive => showsDrive(settings(), drive.letter)));
  const totals = createMemo(() => drives().reduce(
    (total, drive) => ({ free: total.free + drive.free, total: total.total + drive.total }),
    { free: 0, total: 0 },
  ));
  const read = () => sum(drives().map(drive => driveRates()?.[drive.letter]?.read));
  const write = () => sum(drives().map(drive => driveRates()?.[drive.letter]?.write));
  const ceiling = createMemo(() => driveCeiling(samples(), drives().map(drive => drive.letter)));
  const stressed = createMemo(() => mostStressed(drives(), driveRates()));

  const [tab, setTab] = usePanelTab('storage', tabs);
  function selectTab(next: (typeof tabs)[number]['id']) {
    setTab(next);
    void resizeActivityPanel(storagePanelHeight(drives().length, window.innerWidth, next))
      .catch(error => console.error('Could not resize Storage', error));
  }

  function openDrive(drive: Drive) {
    void openInExplorer(drive.root)
      .then(close)
      .catch(error => console.error(`Could not open ${drive.root}`, error));
  }

  const stat = (label: string, parts: () => { value: string; unit: string } | undefined, swatch?: 'first' | 'second') => (
    <div classList={{ key: label === 'Free' }}>
      <dt><Show when={swatch}><i class="swatch" classList={{ second: swatch === 'second' }} /></Show>{label}</dt>
      <dd><Quantity value={parts()?.value ?? '—'} unit={parts()?.unit} /></dd>
    </div>
  );

  return (
    <main class="panel popup-frame activity-popup storage-panel tone-storage" aria-labelledby="storage-title">
      <PanelHeader id="storage-title" title="Storage Activity" onClose={close} icon={<BarIcon name="storage" />}
        status={
          <Show when={stressed()}>
            {drive => {
              const busy = () => driveRates()?.[drive().letter]?.busy;
              return (
                <PanelStatus alert title="This drive is nearly full or very busy">
                  <b>{drive().letter}:</b>
                  <span style={{ color: heatColor(drive().used) }}>{Math.round(drive().used)}% full</span>
                  <Show when={busy() != null}>
                    <i class="separator" aria-hidden="true">·</i>
                    <span style={{ color: heatColor(busy()!) }}>busy {busy()}%</span>
                  </Show>
                </PanelStatus>
              );
            }}
          </Show>
        } />

      <dl class="popup-frame activity-stats" aria-label="All shown drives">
        {stat('Free', () => drives().length ? driveSizeParts(totals().free) : undefined)}
        {stat('Total', () => drives().length ? driveSizeParts(totals().total) : undefined)}
        {stat('Read', () => read() === undefined ? undefined : driveRateParts(read()), 'first')}
        {stat('Write', () => write() === undefined ? undefined : driveRateParts(write()), 'second')}
      </dl>

      <PanelTabs scope="storage" label="Storage views" tabs={tabs} selected={tab()} onSelect={selectTab} />

      <Show when={tab() === 'drives'}>
        <div id="storage-view-drives" role="tabpanel" aria-labelledby="storage-tab-drives">
          <PanelSection scope="storage" id="drives" label="Drives" class="popup-frame activity-card activity-scroll-card" detail={
            <span class="panel-section-detail graph-legends">
              <Show when={status() !== 'unavailable'} fallback={'Collector unavailable'}>
                <span class="graph-legend"><i class="swatch" />Read</span>
                <span class="graph-legend"><i class="swatch second" />Write</span>
                <span class="graph-scale">±{formatDriveRate(ceiling())} · {formatWindow(historySeconds())}</span>
              </Show>
            </span>
          }>
            <Show when={drives().length} fallback={<p class="process-status" role="status">Loading drives…</p>}>
              <ul class="drive-tiles" aria-label="Drives" tabIndex={0}>
                <For each={drives()}>
                  {drive => {
                    const rate = () => driveRates()?.[drive.letter];
                    const busy = () => rate()?.busy ?? undefined;
                    const lowSpace = () => drive.used >= STRESS_FULL;
                    const idle = createMemo(() => samples().every(sample => {
                      const history = sample.driveRates?.[drive.letter];
                      return !history?.read && !history?.write;
                    }));
                    const free = () => driveSizeParts(drive.free);
                    const readParts = () => driveRateParts(rate()?.read);
                    const writeParts = () => driveRateParts(rate()?.write);
                    return (
                      <li>
                        <button
                          class="drive-tile popup-frame activity-tile"
                          classList={{ 'low-space': lowSpace(), busy: !lowSpace() && (busy() ?? 0) >= STRESS_BUSY, idle: idle() }}
                          style={{ '--full': heatColor(drive.used), '--busy': heatColor(busy() ?? 0) }}
                          type="button"
                          title={`Open ${drive.root} in File Explorer`}
                          onClick={() => openDrive(drive)}
                        >
                          <span class="drive-tile-info">
                            <span class="drive-tile-id">
                              <b class="drive-letter">{drive.letter}:</b>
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
                            <MirrorGraph class="drive-history-graph" samples={samples()} length={historySeconds()} ceiling={ceiling()}
                              up={sample => sample.driveRates?.[drive.letter]?.read}
                              down={sample => sample.driveRates?.[drive.letter]?.write} />
                            <span class="graph-corner">{formatDriveRate(ceiling())}</span>
                            <Show when={idle() && status() === 'live'}><span class="graph-idle">idle</span></Show>
                          </span>
                          <span class="drive-tile-rates">
                            <Show when={busy() !== undefined}>
                              <span class="drive-busy" title="Share of the last second the drive was busy">
                                <span class="drive-key">Busy</span>
                                <Quantity value={busy()!} unit="%" color={heatColor(busy()!)} />
                                <SegmentMeter value={busy()} segments={10} />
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
                  }}
                </For>
              </ul>
            </Show>
          </PanelSection>
        </div>
      </Show>

      <Show when={tab() === 'processes'}>
        <div id="storage-view-processes" role="tabpanel" aria-labelledby="storage-tab-processes">
          <IoProcesses scope="storage" historySeconds={historySeconds()} />
        </div>
      </Show>
    </main>
  );
}

render(() => <StoragePanel />, document.getElementById('root')!);
