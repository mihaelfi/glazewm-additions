import { createEffect, createMemo, For, Show } from 'solid-js';
import { render } from 'solid-js/web';
import { resizeActivityPanel, storagePanelHeight, useCloseActivityPanel } from './activity-panel';
import { GraphLegend, StatCell } from './activity-parts';
import { BarIcon } from './bar-icon';
import { DriveTile } from './drive-tile';
import { driveCeiling, driveRateParts, driveSizeParts, formatDriveRate, mostStressed, useDrives, type Drive } from './drives';
import { openInExplorer } from './explorer';
import { heatColor } from './heat';
import { IoProcesses } from './io-processes';
import { useDriveHistoryFeed } from './metrics-feed';
import { PanelHeader, PanelStatus } from './panel-header';
import { PanelSection } from './panel-section';
import { PanelTabs, usePanelTab } from './panel-tabs';
import { formatWindow, showsDrive, useSettings } from './settings';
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
  const { settings, historySeconds, sync } = useSettings();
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

  const [tab, selectTab] = usePanelTab('storage', tabs, next => void resizeActivityPanel(
    storagePanelHeight(drives().length, window.innerWidth, next),
  ).catch(error => console.error('Could not resize Storage', error)));

  function openDrive(drive: Drive) {
    void openInExplorer(drive.root)
      .then(close)
      .catch(error => console.error(`Could not open ${drive.root}`, error));
  }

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
        <StatCell label="Free" parts={drives().length ? driveSizeParts(totals().free) : undefined} key />
        <StatCell label="Total" parts={drives().length ? driveSizeParts(totals().total) : undefined} />
        <StatCell label="Read" parts={read() === undefined ? undefined : driveRateParts(read())} swatch="first" />
        <StatCell label="Write" parts={write() === undefined ? undefined : driveRateParts(write())} swatch="second" />
      </dl>

      <PanelTabs scope="storage" label="Storage views" tabs={tabs} selected={tab()} onSelect={selectTab} />

      <Show when={tab() === 'drives'}>
        <div id="storage-view-drives" role="tabpanel" aria-labelledby="storage-tab-drives">
          <PanelSection scope="storage" id="drives" label="Drives" class="popup-frame activity-card activity-scroll-card tile-card" detail={
            <span class="panel-section-detail graph-legends">
              <Show when={status() !== 'unavailable'} fallback={'Collector unavailable'}>
                <GraphLegend first="Read" second="Write" scale={formatDriveRate(ceiling())} window={formatWindow(historySeconds())} />
              </Show>
            </span>
          }>
            <Show when={drives().length} fallback={<p class="process-status" role="status">Loading drives…</p>}>
              <ul class="tile-list drive-tiles" aria-label="Drives" tabIndex={0}>
                <For each={drives()}>
                  {drive => (
                    <DriveTile drive={drive} rate={driveRates()?.[drive.letter]} samples={samples()} length={historySeconds()}
                      ceiling={ceiling()} live={status() === 'live'} onOpen={openDrive} />
                  )}
                </For>
              </ul>
            </Show>
          </PanelSection>
        </div>
      </Show>

      <Show when={tab() === 'processes'}>
        <div id="storage-view-processes" role="tabpanel" aria-labelledby="storage-tab-processes">
          <IoProcesses scope="storage" historySeconds={historySeconds()} showWindows={settings().processWindowList} />
        </div>
      </Show>
    </main>
  );
}

render(() => <StoragePanel />, document.getElementById('root')!);
