import { createEffect, createMemo, createSignal, For, Show } from 'solid-js';
import { render } from 'solid-js/web';
import { useCloseActivityPanel } from './activity-panel';
import { BarIcon } from './bar-icon';
import { PanelHeader } from './panel-header';
import { PanelSection } from './panel-section';
import { formatWindow, gpuIndex, useSettings } from './settings';
import { HistoryGraph } from './history-graph';
import { SegmentMeter } from './meters';
import { formatMemory } from './memory-format';
import { GPU_ENGINES, type GpuSample } from './collector';
import { useMetricsFeed } from './metrics-feed';
import { formatShare, ProcessHistoryTable, useProcessHistory, type HistoryProcess } from './process-history';
import './widget.css';
import './activity-popup.css';
import './gpu-panel.css';

/** Busiest engine in percent (Now, Avg, Peak over the window) and dedicated memory, per adapter. */
interface GpuProcess extends HistoryProcess {
  adapter: number;
  dedicated: number;
}

const processTitles = {
  current: 'Busiest engine in the last second',
  average: 'Average of the busiest engine over the history window',
  peak: 'Highest one-second load in the history window',
};
const dedicatedColumn = {
  label: 'Dedicated',
  title: 'Dedicated GPU memory now',
  value: (process: GpuProcess) => process.dedicated,
  format: formatMemory,
};

const formatUsage = (value: number | undefined) => value === undefined ? '—' : `${value}%`;

/** A missing engine index means overall adapter load. */
const loadOf = (sample: GpuSample | undefined, index: number | undefined) =>
  index === undefined ? sample?.usage : sample?.engines[index];

function GpuPanel() {
  const close = useCloseActivityPanel();
  const { settings, loaded, sync } = useSettings();
  const historySeconds = () => settings().historyMinutes * 60;
  const { samples, status, gpus, settingsVersion } = useMetricsFeed(historySeconds);
  createEffect(() => sync(settingsVersion()));
  const [adapter, setAdapter] = createSignal(0);
  // Start on the GPU the bar follows, until the user picks a tab.
  let picked = false;
  createEffect(() => {
    const available = gpus();
    if (available.length && ((!picked && loaded()) || adapter() >= available.length)) {
      setAdapter(gpuIndex(settings(), available));
    }
  });
  const [engine, setEngine] = createSignal<number>();
  const { processes, window: processWindow, status: processStatus } =
    useProcessHistory<GpuProcess>('/gpu/processes', historySeconds);

  const info = () => gpus()[adapter()];
  const current = () => status() === 'live' ? samples().at(-1)?.gpu?.[adapter()] : undefined;
  const adapterHistory = createMemo(() =>
    status() === 'live' ? samples().map(sample => sample.gpu?.[adapter()]) : [],
  );
  const history = createMemo(() => adapterHistory().map(sample => loadOf(sample, engine())));
  const peak = createMemo(() => history().reduce<number | undefined>(
    (highest, value) => value === undefined ? highest : Math.max(highest ?? 0, value),
    undefined,
  ));
  const selectedLoad = () => loadOf(current(), engine());
  const historyTitle = () => {
    const selected = engine();
    return selected === undefined ? 'GPU Usage' : `${GPU_ENGINES[selected]} Usage`;
  };
  const temperature = () => {
    const value = current()?.temperature;
    return value === undefined ? '—' : `${Math.round(value)}°C`;
  };
  const dedicatedShare = () => {
    const total = info()?.dedicatedTotal;
    const used = current()?.dedicatedUsed;
    return total && used !== undefined ? Math.min(100, used / total * 100) : 0;
  };
  const adapterProcesses = createMemo(() => processes().filter(process => process.adapter === adapter()));

  return (
    <main class="panel popup-frame activity-popup gpu-panel tone-gpu" aria-labelledby="gpu-title">
      <PanelHeader id="gpu-title" title="GPU Activity" onClose={close} icon={<BarIcon name="gpu" />} />

      <Show when={gpus().length > 1} fallback={
        <Show when={info()}>{gpu => <p class="gpu-adapter-name">{gpu().name}</p>}</Show>
      }>
        <div class="gpu-adapter-tabs" role="group" aria-label="Graphics adapter">
          <For each={gpus()}>
            {(gpu, index) => (
              <button
                type="button"
                aria-pressed={adapter() === index()}
                title={gpu.name}
                onClick={() => {
                  picked = true;
                  setAdapter(index());
                }}
              >
                {gpu.name}
              </button>
            )}
          </For>
        </div>
      </Show>

      <PanelSection scope="gpu" id="usage" label={historyTitle()} class="popup-frame activity-card gpu-usage-card" detail={
        <>
          <strong class="gpu-usage">{formatUsage(selectedLoad())}</strong>
          <Show when={peak() !== undefined}>
            <span class="panel-section-detail">Peak {formatUsage(peak())}</span>
          </Show>
        </>
      }>
        <dl class="gpu-capacity">
          <div>
            <dt>Dedicated Memory</dt>
            <dd>{formatMemory(current()?.dedicatedUsed)} <small>/ {formatMemory(info()?.dedicatedTotal)}</small></dd>
            <SegmentMeter class="gpu-vram-meter" value={dedicatedShare()} segments={20} />
          </div>
          <div><dt>Shared Memory</dt><dd>{formatMemory(current()?.sharedUsed)}</dd></div>
          <div><dt>Temperature</dt><dd>{temperature()}</dd></div>
        </dl>
        <div class="chart-body">
          <div class="chart-scale" aria-hidden="true"><span>100%</span><span>50%</span><span>0%</span></div>
          <HistoryGraph values={history()} length={historySeconds()} />
          <Show when={selectedLoad() === undefined}>
            <p class="chart-status" role="status">
              {status() === 'starting' ? 'Waiting for GPU samples…'
                : current() ? 'Engine data unavailable' : 'GPU data unavailable'}
            </p>
          </Show>
        </div>
        <div class="chart-time"><span>{formatWindow(historySeconds())} ago</span><span>Now</span></div>
      </PanelSection>

      <PanelSection scope="gpu" id="engines" label="Engines" class="popup-frame activity-card gpu-engines" detail={
        <span class="panel-section-detail">Last {formatWindow(historySeconds())} · 0–100%</span>
      }>
        <div class="gpu-engine-grid">
          <For each={GPU_ENGINES}>
            {(name, index) => {
              const selected = () => engine() === index();
              const values = createMemo(() => adapterHistory().map(sample => loadOf(sample, index())));
              const load = () => formatUsage(loadOf(current(), index()));
              return (
                <button
                  type="button"
                  class="popup-frame activity-tile gpu-engine-tile"
                  aria-pressed={selected()}
                  aria-label={`${name} ${load()}`}
                  aria-controls="gpu-usage-body"
                  title={selected() ? 'Show overall GPU history above' : `Show larger ${name} history above`}
                  onClick={() => setEngine(selected() ? undefined : index())}
                >
                  <span>{name.replace('Video ', '')}</span>
                  <strong>{load()}</strong>
                  <HistoryGraph compact values={values()} length={historySeconds()} />
                </button>
              );
            }}
          </For>
        </div>
      </PanelSection>

      <PanelSection scope="gpu" id="processes" label="Top Processes" class="popup-frame activity-card gpu-processes" detail={
        <span class="panel-section-detail">{processWindow() ? `Last ${formatWindow(processWindow())}` : ''}</span>
      }>
        <ProcessHistoryTable
          class="gpu-process-table"
          processes={adapterProcesses()}
          status={processStatus()}
          unavailable="GPU process data unavailable"
          empty="No processes are using this GPU"
          titles={processTitles}
          format={formatShare}
          meterFloor={0.1}
          extra={dedicatedColumn}
        />
      </PanelSection>
    </main>
  );
}

render(() => <GpuPanel />, document.getElementById('root')!);
