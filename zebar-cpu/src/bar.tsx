import { createEffect, createMemo, createSignal, For, onCleanup, Show, type JSX } from 'solid-js';
import { render } from 'solid-js/web';
import { createProvider } from 'zebar';
import { networkPanelHeight, storagePanelHeight, usePanelToggle, type PanelHeight, type PanelName } from './activity-panel';
import { BatteryCard, LanguageCard, MetricCard, metricTitle, NetworkCard, StorageCard, WeatherCard } from './bar-cards';
import { pickBattery } from './battery';
import { savedPanelTab } from './panel-tabs';
import { BarIcon } from './bar-icon';
import { useBarWindowHeight } from './bar-window';
import { formatClock, useClockTime } from './clock';
import { useDrives } from './drives';
import { ThermalHeatmap } from './heatmap';
import { formatPercent } from './meters';
import { HistoryGraph } from './history-graph';
import { memoryPercent, presentAction } from './collector';
import { useBarFeed } from './metrics-feed';
import { useNetworkDetails } from './network';
import { type BarItem, type BarLayoutItem, driveActivityMode, formatWindow, gpuIndex, isCompact, type MetricItem, showsDrive, useSettings } from './settings';
import { clearTimer, elapsedPercent, isOverdue, timerChanged, timerLabel } from './timer';
import { appsInWorkspace, describeWorkspace, watchWorkspaceApps, type WorkspaceApp } from './workspace-apps';
import { storeTarget } from './window-list';
import { clippedEdges, revealOffset, wheelScroll, type StripMetrics } from './workspace-strip';
import './widget.css';
import './bar.css';
import './workspace-icons.css';

function LiveWeather() {
  const weather = createProvider({ type: 'weather' });
  const [forecast, setForecast] = createSignal(weather.output);
  weather.onOutput(setForecast);
  onCleanup(() => { void weather.stop().catch(() => {}); });
  return <Show when={forecast()}>{value => <WeatherCard forecast={value()} />}</Show>;
}

/** Room kept beside the revealed workspace, so the clipped-edge fade never covers it. */
const STRIP_MARGIN = 16;

/**
 * Keeps this monitor's displayed workspace in view when the workspace strip overflows (roadmap W9). It reveals it
 * by the smallest scroll when the displayed workspace, the list or a size changes (the strip or a button: a display
 * resize, icons arriving), never on metric updates, so a manual scroll stays until something on the strip changes.
 * Marks clipped edges for the fade, and turns the vertical wheel sideways while there's room.
 */
function useWorkspaceStrip(options: { enabled: () => boolean; displayed: () => string | undefined; workspaces: () => string }) {
  let strip: HTMLElement | undefined;
  const metrics = (element: HTMLElement): StripMetrics =>
    ({ scrollLeft: element.scrollLeft, width: element.clientWidth, contentWidth: element.scrollWidth });

  function markEdges() {
    if (!strip) return;
    const edges = enabled() ? clippedEdges(metrics(strip)) : { start: false, end: false };
    strip.toggleAttribute('data-clip-start', edges.start);
    strip.toggleAttribute('data-clip-end', edges.end);
  }

  function reveal() {
    const button = strip?.querySelector<HTMLElement>('.workspace.displayed');
    if (strip && button && enabled()) {
      const box = button.getBoundingClientRect();
      const start = box.left - strip.getBoundingClientRect().left + strip.scrollLeft;
      const next = revealOffset(metrics(strip), start, start + box.width, STRIP_MARGIN);
      if (Math.abs(next - strip.scrollLeft) > 0.5) strip.scrollLeft = next;
    }
    markEdges();
  }

  const resizes = new ResizeObserver(reveal);
  onCleanup(() => resizes.disconnect());
  // Memos, so the effect runs only when one of these really changes, not on every GlazeWM update.
  const enabled = createMemo(options.enabled);
  const displayed = createMemo(options.displayed);
  const workspaces = createMemo(options.workspaces);
  createEffect(() => {
    enabled();
    displayed();
    workspaces();
    reveal();
  });

  return {
    /** The strip itself. */
    ref(element: HTMLElement) {
      strip = element;
      resizes.observe(element);
    },
    /** Each workspace button, so a button that grows or shrinks keeps the displayed one in view. */
    button(element: HTMLElement) {
      resizes.observe(element);
      onCleanup(() => resizes.unobserve(element));
    },
    onScroll: markEdges,
    onWheel(event: WheelEvent) {
      if (!strip || !enabled()) return;
      const next = wheelScroll(metrics(strip), event);
      if (next !== null) strip.scrollLeft = next;
    },
  };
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
  const { settings, historySeconds, ready: settingsReady, loaded: settingsLoaded, sync } = useSettings();
  useBarWindowHeight(() => settings().barHeight);
  const { samples, status, gpus, settingsVersion, activeTimer, driveRates, network, internetConnected, battery: collectorBattery } =
    useBarFeed(historySeconds);
  const shownBattery = createMemo(() => pickBattery(collectorBattery(), charge()));
  const liveSamples = createMemo(() => status() === 'live' ? samples() : []);
  createEffect(() => sync(settingsVersion()));
  const panels = usePanelToggle();
  const allDrives = useDrives();
  const drives = createMemo(() => allDrives().filter(drive => showsDrive(settings(), drive.letter)));
  const activityMode = (letter: string) => driveActivityMode(settings(), letter);
  const compact = (item: MetricItem) => isCompact(settings(), item);
  const shows = (item: BarItem) => settings().bar[item];
  const windowLabel = () => `last ${formatWindow(historySeconds())}`;
  const strip = useWorkspaceStrip({
    enabled: () => settings().keepWorkspaceInView,
    displayed: () => wm()?.currentWorkspaces.find(workspace => workspace.isDisplayed)?.id,
    workspaces: () => wm()?.currentWorkspaces.map(workspace => workspace.id).join(' ') ?? '',
  });

  glazewm.onOutput(setWm);
  onCleanup(watchWorkspaceApps(setWorkspaceApps));
  keyboard.onOutput(setInputLanguage);
  battery.onOutput(setCharge);
  // Zebar's provider never finds the battery again once a read fails (it keeps the battery's tag; seen after sleep).
  // A stale value is worse than none, so the card hides until the collector says.
  battery.onError(() => setCharge(null));

  const latest = () => samples().at(-1);
  const cpuLabel = () => formatPercent(status() === 'live' ? latest()?.total : undefined);
  const ramValues = createMemo(() =>
    status() === 'live' ? samples().map(sample => memoryPercent(sample.memory)) : [],
  );
  const ramUsage = () => ramValues().at(-1);
  const ramLabel = () => formatPercent(ramUsage());

  // The GPU chosen in settings, or by default the one with the most video memory.
  const gpu = createMemo(() => gpuIndex(settings(), gpus()));
  const gpuValues = createMemo(() =>
    status() === 'live' ? samples().map(sample => sample.gpu?.[gpu()]?.usage) : [],
  );
  const gpuUsage = () => gpuValues().at(-1);
  const gpuLabel = () => formatPercent(gpuUsage());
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

  /** The window picker for a workspace, under its button; the same workspace again closes it. */
  let pickerWorkspace: string | undefined;
  async function showWorkspaceWindows(name: string, button: HTMLElement) {
    storeTarget({ kind: 'workspace', workspace: name });
    panels.place('windows', button.getBoundingClientRect().left);
    if (pickerWorkspace === name) {
      await togglePanel('windows');
      return;
    }
    pickerWorkspace = name;
    setPanelError(undefined);
    try {
      await panels.show('windows');
    } catch (error) {
      console.error('Could not open the window list', error);
      setPanelError('windows');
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
      <Show when={shows('battery') && shownBattery()}>
        {value => <BatteryCard battery={value()} display={settings().batteryDisplay} />}
      </Show>
    ),
    storage: () => (
      <Show when={shows('storage') && drives().length}>
        <StorageCard drives={drives()} rates={driveRates()} samples={liveSamples()} length={historySeconds()}
          compact={compact('storage')} mode={activityMode} failed={panelError() === 'storage-activity'}
          onPress={() => panels.press('storage-activity')}
          onToggle={() => void togglePanel('storage-activity', width => storagePanelHeight(drives().length, width, savedPanelTab('storage')))} />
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
        <NetworkCard network={network()} connection={connection()} samples={liveSamples()} length={historySeconds()}
          internetConnected={internetConnected()} showInternetStatus={settings().showInternetStatus}
          compact={compact('network')} failed={panelError() === 'network-activity'}
          onPress={() => panels.press('network-activity')}
          onToggle={() => void togglePanel('network-activity', networkPanelHeight(network()?.adapters.length ?? 1, savedPanelTab('network')))} />
      </Show>
    ),
  };

  return (
    <main class="bar" aria-label="Desktop status bar">
      <nav class="workspaces" aria-label="Workspaces" ref={strip.ref} onScroll={strip.onScroll} onWheel={strip.onWheel}>
        <span class="brand" aria-hidden="true"><i /><i /><i /><i /></span>
        <For each={wm()?.currentWorkspaces}>
          {workspace => {
            const apps = createMemo(() => workspaceApps()?.get(workspace.id) ?? appsInWorkspace(workspace));
            const label = workspace.displayName ?? workspace.name;
            const description = () => describeWorkspace(label, apps());

            return (
              <button
                ref={strip.button}
                class="workspace"
                classList={{ displayed: workspace.isDisplayed, focused: workspace.hasFocus }}
                aria-current={workspace.isDisplayed ? 'true' : undefined}
                aria-label={description()}
                aria-description={settings().workspaceWindowList ? 'Menu key: list its windows' : undefined}
                title={`${description()}${settings().workspaceWindowList ? ' · Right-click: list its windows' : ''}${
                  panelError() === 'windows' ? ' · The window list could not open. Try again' : ''}`}
                // GlazeWM keeps quotes as part of the name, so pass it bare.
                onClick={async () => {
                  const client = wm();
                  if (!client) return;
                  try {
                    await client.runCommand(`focus --workspace ${workspace.name}`);
                    presentAction('workspace');
                  } catch { /* GlazeWM disconnected. */ }
                }}
                onPointerDown={event => {
                  if (event.button === 2 && settings().workspaceWindowList) panels.press('windows');
                }}
                // A right-click, the Menu key or Shift+F10; left-click stays "focus this workspace".
                onContextMenu={event => {
                  if (!settings().workspaceWindowList) return;
                  event.preventDefault();
                  showWorkspaceWindows(workspace.name, event.currentTarget);
                }}
              >
                {label}
                <Show when={apps().length}>
                  <span class="workspace-apps" aria-hidden="true">
                    <For each={apps()}>
                      {app => (
                        <>
                          <Show when={app.glyph} fallback={<span class="workspace-app-initials">{app.initials}</span>}>
                            {glyph => <span class={`workspace-app-icon ${glyph()}`} />}
                          </Show>
                          <Show when={settings().workspaceAppCounts && (app.count ?? 1) > 1}>
                            <span class="workspace-app-count">{app.count}</span>
                          </Show>
                        </>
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
            <button class="bar-control" title="GlazeWM is paused. Click to resume"
              onClick={() => void wm()?.runCommand('wm-toggle-pause')}>Paused</button>
          </Show>
          <For each={wm()?.bindingModes}>
            {mode => (
              <button class="bar-control" title={`${mode.displayName ?? mode.name} mode is on. Click to leave it`}
                onClick={() => void wm()?.runCommand(`wm-disable-binding-mode --name ${mode.name}`)}>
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
