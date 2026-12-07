import { createEffect, createMemo, createSignal, For, onCleanup, Show, type JSX } from 'solid-js';
import { render } from 'solid-js/web';
import { createProvider } from 'zebar';
import { networkPanelHeight, storagePanelHeight, usePanelToggle, type PanelHeight, type PanelName } from './activity-panel';
import { BatteryCard, LanguageCard, MetricCard, metricTitle, WeatherCard } from './bar-cards';
import { savedPanelTab } from './panel-tabs';
import { BarIcon } from './bar-icon';
import { useBarWindowHeight } from './bar-window';
import { formatClock, useClockTime } from './clock';
import { describeDrive, describeDriveActivity, DriveBars, DriveUsage, useDrives } from './drives';
import { ThermalHeatmap } from './heatmap';
import { HistoryGraph } from './history-graph';
import { memoryPercent, type BarSample } from './collector';
import { useBarFeed } from './metrics-feed';
import { adapterSsid, formatNetworkRate, mainNetworkAdapter, NetworkBarRates, NetworkIcon, networkKindLabel, useNetworkDetails } from './network';
import { type BarItem, type BarLayoutItem, driveActivityMode, formatWindow, gpuIndex, isCompact, type MetricItem, showsDrive, useSettings } from './settings';
import { throughputCeiling } from './throughput';
import { MirrorGraph } from './throughput-graph';
import { clearTimer, elapsedPercent, isOverdue, timerChanged, timerLabel } from './timer';
import { appsInWorkspace, watchWorkspaceApps, type WorkspaceApp } from './workspace-apps';
import './widget.css';
import './bar.css';
import './workspace-icons.css';

/** Sum of one direction over every adapter in a sample; undefined when none reported it. */
function networkTotal(sample: BarSample, direction: 'download' | 'upload') {
  let total: number | undefined;
  for (const rates of Object.values(sample.networkRates ?? {})) {
    const value = rates?.[direction];
    if (value != null) total = (total ?? 0) + value;
  }
  return total;
}

function LiveWeather() {
  const weather = createProvider({ type: 'weather' });
  const [forecast, setForecast] = createSignal(weather.output);
  weather.onOutput(setForecast);
  onCleanup(() => { void weather.stop().catch(() => {}); });
  return <Show when={forecast()}>{value => <WeatherCard forecast={value()} />}</Show>;
}

function Bar() {
  const glazewm = createProvider({ type: 'glazewm' });
  const keyboard = createProvider({ type: 'keyboard', refreshInterval: 1000 });
  const connection = useNetworkDetails();
  const battery = createProvider({ type: 'battery' });
  const [wm, setWm] = createSignal(glazewm.output);
  const [workspaceApps, setWorkspaceApps] = createSignal<Map<string, WorkspaceApp[]> | null>(null);
  const now = useClockTime();
  const [inputLanguage, setInputLanguage] = createSignal(keyboard.output);
  // Zebar on Windows includes the locale's terminating NUL.
  const keyboardLayout = createMemo(() => inputLanguage()?.layout.split('\0', 1)[0].trim().replaceAll('_', '-'));
  const [charge, setCharge] = createSignal(battery.output);
  const [panelError, setPanelError] = createSignal<PanelName>();
  const [timerError, setTimerError] = createSignal(false);
  const [acknowledging, setAcknowledging] = createSignal(false);
  const { settings, ready: settingsReady, loaded: settingsLoaded, sync } = useSettings();
  useBarWindowHeight(() => settings().barHeight);
  const historySeconds = () => settings().historyMinutes * 60;
  const { samples, status, gpus, settingsVersion, activeTimer, driveRates, network } = useBarFeed(historySeconds);
  const liveSamples = createMemo(() => status() === 'live' ? samples() : []);
  const networkCeiling = createMemo(() => {
    let peak = 125;
    for (const sample of liveSamples()) {
      peak = Math.max(peak, networkTotal(sample, 'download') ?? 0, networkTotal(sample, 'upload') ?? 0);
    }
    return throughputCeiling(peak * 8) / 8;
  });
  createEffect(() => sync(settingsVersion()));
  const panels = usePanelToggle();
  const allDrives = useDrives();
  const drives = createMemo(() => allDrives().filter(drive => showsDrive(settings(), drive.letter)));
  const activityMode = (letter: string) => driveActivityMode(settings(), letter);
  const compact = (item: MetricItem) => isCompact(settings(), item);
  const storageLabel = () => drives().map(drive => compact('storage') || activityMode(drive.letter) === 'none'
    ? describeDrive(drive)
    : `${describeDrive(drive)}. ${describeDriveActivity(driveRates()?.[drive.letter])}`).join('. ');
  const shows = (item: BarItem) => settings().bar[item];
  const windowLabel = () => `last ${formatWindow(historySeconds())}`;
  const networkAdapter = createMemo(() => mainNetworkAdapter(network()?.adapters ?? [], connection()));
  const networkTitle = () => {
    const adapter = networkAdapter();
    if (!adapter) return network() ? 'No active Wi-Fi or Ethernet' : 'Network data unavailable';
    return adapterSsid(adapter, connection()) ?? networkKindLabel(adapter.kind);
  };

  glazewm.onOutput(setWm);
  onCleanup(watchWorkspaceApps(setWorkspaceApps));
  keyboard.onOutput(setInputLanguage);
  battery.onOutput(setCharge);

  const latest = () => samples().at(-1);
  const cpuLabel = () => status() === 'live' ? `${latest()?.total}%` : '—';
  const ramValues = createMemo(() =>
    status() === 'live' ? samples().map(sample => memoryPercent(sample.memory)) : [],
  );
  const ramUsage = () => ramValues().at(-1);
  const ramLabel = () => {
    const usage = ramUsage();
    return usage === undefined ? '—' : `${Math.round(usage)}%`;
  };

  // The GPU chosen in settings, or by default the one with the most video memory.
  const gpu = createMemo(() => gpuIndex(settings(), gpus()));
  const gpuValues = createMemo(() =>
    status() === 'live' ? samples().map(sample => sample.gpu?.[gpu()]?.usage) : [],
  );
  const gpuUsage = () => gpuValues().at(-1);
  const gpuLabel = () => {
    const usage = gpuUsage();
    return usage === undefined ? '—' : `${usage}%`;
  };
  const gpuTitle = () => {
    const temperature = samples().at(-1)?.gpu?.[gpu()]?.temperature;
    const name = gpus()[gpu()]?.name ?? 'GPU';
    return metricTitle('GPU', panelError() === 'gpu-activity',
      status() === 'unavailable' || (status() === 'live' && gpuUsage() === undefined),
      `${name}${temperature === undefined ? '' : ` · ${Math.round(temperature)}°C`}, ${windowLabel()}.`);
  };

  async function togglePanel(name: PanelName, height?: PanelHeight) {
    setPanelError(undefined);
    try {
      await panels.toggle(name, height);
    } catch (error) {
      console.error(`Could not open ${name}`, error);
      setPanelError(name);
    }
  }

  const clockLabel = createMemo(() => formatClock(now(), settings().clockFormat));
  const clockParts = createMemo(() => {
    const text = clockLabel();
    const combined = /^(\d{4}-\d{2}-\d{2}) (.+)$/.exec(text);
    return combined ? { date: combined[1], time: combined[2] } : { time: text };
  });
  const countdown = createMemo(() => {
    const timer = activeTimer();
    return timer ? timerLabel(timer, now()) : '';
  });
  const overdue = createMemo(() => {
    const timer = activeTimer();
    return timer !== null && isOverdue(timer, now());
  });
  const clockAction = () => timerError() && overdue() ? 'Could not dismiss timer. Click to retry.'
    : overdue() ? 'Dismiss timer alarm'
    : panelError() === 'clock' ? 'Calendar could not open. Click to retry.' : 'Open calendar and timer';

  async function clickClock() {
    const timer = activeTimer();
    if (!timer || !isOverdue(timer, now())) {
      await togglePanel('clock');
      return;
    }
    if (acknowledging()) return;
    setTimerError(false);
    setAcknowledging(true);
    try {
      await clearTimer(timer);
      timerChanged();
    } catch {
      setTimerError(true);
    } finally {
      setAcknowledging(false);
    }
  }

  const renderBarItem: Record<BarLayoutItem, () => JSX.Element> = {
    battery: () => (
      <Show when={shows('battery') && charge()}>
        {value => <BatteryCard charge={value()} display={settings().batteryDisplay} />}
      </Show>
    ),
    storage: () => (
      <Show when={shows('storage') && drives().length}>
        <button
          class="metric-button storage-button tone-storage"
          classList={{ compact: compact('storage') }}
          aria-label={`Storage. ${storageLabel()}. Open Storage Activity`}
          aria-haspopup="dialog"
          title={panelError() === 'storage-activity' ? 'Storage Activity could not open. Click to retry.'
            : `${drives().map(describeDrive).join('\n')}${!compact('storage') && drives().some(drive => activityMode(drive.letter) === 'marks')
              ? '\nActivity marks: reads above the line, writes below.' : ''}\nClick for details.`}
          onPointerDown={() => panels.press('storage-activity')}
          onClick={() => void togglePanel('storage-activity', width => storagePanelHeight(drives().length, width, savedPanelTab('storage')))}
        >
          <BarIcon name="storage" />
          <Show when={!compact('storage')} fallback={<DriveUsage drives={drives()} rates={driveRates()} />}>
            <DriveBars drives={drives()} rates={driveRates()} samples={liveSamples()} length={historySeconds()} mode={activityMode} />
          </Show>
        </button>
      </Show>
    ),
    ram: () => (
      <Show when={shows('ram')}>
        <MetricCard icon="ram" compact={compact('ram')} value={ramUsage()}
          label={ramUsage() === undefined ? 'Open RAM Activity' : `RAM ${ramLabel()}. Open RAM Activity`}
          title={metricTitle('RAM', panelError() === 'ram-activity', status() === 'unavailable',
            compact('ram') ? `RAM usage ${ramLabel()}.` : `RAM usage, ${windowLabel()}.`)}
          onPress={() => panels.press('ram-activity')} onToggle={() => void togglePanel('ram-activity')}>
          <HistoryGraph values={ramValues()} length={historySeconds()} compact />
        </MetricCard>
      </Show>
    ),
    cpu: () => (
      <Show when={shows('cpu')}>
        <MetricCard icon="cpu" compact={compact('cpu')} value={status() === 'live' ? latest()?.total : undefined}
          label={status() === 'live' ? `CPU ${cpuLabel()}. Open CPU Activity` : 'Open CPU Activity'}
          title={metricTitle('CPU', panelError() === 'cpu-activity', status() === 'unavailable', compact('cpu')
            ? `CPU load ${cpuLabel()}.`
            : `CPU load, ${windowLabel()}. Heatmap rows group logical processors by peak load when needed.`)}
          onPress={() => panels.press('cpu-activity')} onToggle={() => void togglePanel('cpu-activity')}>
          <ThermalHeatmap samples={liveSamples()} length={historySeconds()} />
        </MetricCard>
      </Show>
    ),
    gpu: () => (
      <Show when={shows('gpu') && (status() !== 'live' || gpus().length)}>
        <MetricCard icon="gpu" compact={compact('gpu')} value={gpuUsage()}
          label={gpuUsage() === undefined ? 'Open GPU Activity' : `GPU ${gpuLabel()}. Open GPU Activity`}
          title={gpuTitle()}
          onPress={() => panels.press('gpu-activity')} onToggle={() => void togglePanel('gpu-activity')}>
          <HistoryGraph values={gpuValues()} length={historySeconds()} compact />
        </MetricCard>
      </Show>
    ),
    tilingDirection: () => (
      <Show when={shows('tilingDirection') && wm()}>
        {state => (
          <button
            class="bar-control layout-control"
            aria-label={`Tiling ${state().tilingDirection}. Switch tiling direction`}
            title={`Tiling ${state().tilingDirection}`}
            onClick={() => void state().runCommand('toggle-tiling-direction')}
          >
            {state().tilingDirection === 'horizontal' ? <BarIcon name="tilingHorizontal" /> : <BarIcon name="tilingVertical" />}
          </button>
        )}
      </Show>
    ),
    weather: () => (
      <Show when={settingsLoaded() && shows('weather')}><LiveWeather /></Show>
    ),
    language: () => (
      <Show when={shows('language') && keyboardLayout()}>
        {layout => <LanguageCard layout={layout()} display={settings().languageDisplay} />}
      </Show>
    ),
    network: () => (
      <Show when={shows('network')}>
        <button
          class="metric-button network-button tone-network"
          classList={{ compact: compact('network') }}
          aria-haspopup="dialog"
          aria-label={`${networkTitle()}. Download ${formatNetworkRate(network()?.total.download)}. Upload ${formatNetworkRate(network()?.total.upload)}. Open Network Activity.`}
          title={panelError() === 'network-activity' ? 'Network Activity could not open. Click to retry.'
            : `${networkTitle()}\nDownload ${formatNetworkRate(network()?.total.download)} · Upload ${formatNetworkRate(network()?.total.upload)}\n${compact('network') ? '' : 'Graph: download above the line, upload below. '}Click for details.`}
          onPointerDown={() => panels.press('network-activity')}
          onClick={() => void togglePanel('network-activity', networkPanelHeight(network()?.adapters.length ?? 1, savedPanelTab('network')))}
        >
          <NetworkIcon kind={networkAdapter()?.kind} />
          <Show when={!compact('network')}>
            <MirrorGraph class="network-bar-graph" compact samples={liveSamples()} length={historySeconds()} ceiling={networkCeiling()}
              up={sample => networkTotal(sample, 'download')} down={sample => networkTotal(sample, 'upload')} />
          </Show>
          <NetworkBarRates throughput={network()?.total} />
        </button>
      </Show>
    ),
  };

  return (
    <main class="bar" aria-label="Desktop status bar">
      <nav class="workspaces" aria-label="Workspaces">
        <span class="brand" aria-hidden="true"><i /><i /><i /><i /></span>
        <For each={wm()?.currentWorkspaces}>
          {workspace => {
            const apps = createMemo(() => workspaceApps()?.get(workspace.id) ?? appsInWorkspace(workspace));
            const label = workspace.displayName ?? workspace.name;
            const description = () => `Workspace ${label}: ${apps().map(app => app.label).join(', ') || 'empty'}`;

            return (
              <button
                class="workspace"
                classList={{ displayed: workspace.isDisplayed, focused: workspace.hasFocus }}
                aria-current={workspace.isDisplayed ? 'true' : undefined}
                aria-label={description()}
                title={description()}
                // GlazeWM keeps quotes as part of the name, so pass it bare.
                onClick={() => void wm()?.runCommand(`focus --workspace ${workspace.name}`)}
              >
                {label}
                <Show when={apps().length}>
                  <span class="workspace-apps" aria-hidden="true">
                    <For each={apps()}>
                      {app => (
                        <Show when={app.glyph} fallback={<span class="workspace-app-initials">{app.initials}</span>}>
                          {glyph => <span class={`workspace-app-icon ${glyph()}`} />}
                        </Show>
                      )}
                    </For>
                  </span>
                </Show>
              </button>
            );
          }}
        </For>
      </nav>
      <div class="bar-status">
        <div class="bar-metrics" onWheel={event => {
          const scroller = event.currentTarget;
          if (!event.deltaX && scroller.scrollWidth > scroller.clientWidth) {
            scroller.scrollLeft += event.deltaY * (event.deltaMode === WheelEvent.DOM_DELTA_LINE ? 12 : 1);
          }
        }}>
          <Show when={wm()?.isPaused}>
            <button class="bar-control" onClick={() => void wm()?.runCommand('wm-toggle-pause')}>Paused</button>
          </Show>
          <For each={wm()?.bindingModes}>
            {mode => (
              <button class="bar-control" onClick={() => void wm()?.runCommand(`wm-disable-binding-mode --name ${mode.name}`)}>
                {mode.displayName ?? mode.name}
              </button>
            )}
          </For>
          {/* Not the default layout while the collector starts: the cached one, or nothing for a moment. */}
          <Show when={settingsReady()}>
            <For each={settings().barOrder}>{item => renderBarItem[item]()}</For>
          </Show>
        </div>
        <button
          class="clock-button"
          classList={{ 'clock-timer-active': !!activeTimer(), 'clock-overdue': overdue() }}
          aria-haspopup={overdue() ? undefined : 'dialog'}
          aria-label={`${clockLabel()}${countdown() ? `. Timer ${countdown()}` : ''}. ${clockAction()}`}
          title={`${clockLabel()} · ${clockAction()}`}
          disabled={acknowledging()}
          onPointerDown={() => panels.press('clock')}
          onClick={() => void clickClock()}
        >
          <BarIcon name="clock" />
          <time dateTime={new Date(now()).toISOString()}>
            <Show when={clockParts().date}>{date => <span class="clock-date">{date()}</span>}</Show>
            <span class="clock-time">{clockParts().time}</span>
          </time>
          <Show when={activeTimer()}>
            {timer => (
              <span class="clock-timer">
                <BarIcon name="timer" />
                <span class="clock-countdown">{countdown()}</span>
                <span class="clock-progress" aria-hidden="true"
                  style={{ '--time-elapsed': `${elapsedPercent(timer(), now())}%` }} />
              </span>
            )}
          </Show>
        </button>
      </div>
    </main>
  );
}

render(() => <Bar />, document.getElementById('root')!);
