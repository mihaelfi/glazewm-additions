import { createEffect, createMemo, Show } from 'solid-js';
import { render } from 'solid-js/web';
import { useCloseActivityPanel } from './activity-panel';
import { BarIcon } from './bar-icon';
import { PanelHeader } from './panel-header';
import { PanelSection } from './panel-section';
import { formatWindow, useSettings } from './settings';
import { HistoryGraph } from './history-graph';
import { SegmentMeter } from './meters';
import { formatMemory } from './memory-format';
import { memoryPercent } from './collector';
import { useMetricsFeed } from './metrics-feed';
import { ProcessHistoryTable, useProcessHistory } from './process-history';
import './widget.css';
import './activity-popup.css';
import './ram-panel.css';

const processTitles = {
  current: 'Working set now',
  average: 'Average working set over the history window',
  peak: 'Largest working set in the history window',
};

const formatUsage = (value: number | undefined) => value === undefined ? '—' : `${Math.round(value)}%`;

function RamPanel() {
  const close = useCloseActivityPanel();
  const { settings, sync } = useSettings();
  const historySeconds = () => settings().historyMinutes * 60;
  const { samples, status, settingsVersion } = useMetricsFeed(historySeconds);
  createEffect(() => sync(settingsVersion()));
  const { processes, window: processWindow, status: processStatus } = useProcessHistory('/memory/processes', historySeconds);

  const memory = () => status() === 'live' ? samples().at(-1)?.memory : undefined;
  const usage = () => memoryPercent(memory());
  const history = createMemo(() =>
    status() === 'live' ? samples().map(sample => memoryPercent(sample.memory)) : [],
  );
  const peak = createMemo(() => history().reduce<number | undefined>(
    (highest, value) => value === undefined ? highest : Math.max(highest ?? 0, value),
    undefined,
  ));
  return (
    <main class="panel popup-frame activity-popup ram-panel tone-ram" aria-labelledby="ram-title">
      <PanelHeader id="ram-title" title="RAM Activity" onClose={close} icon={<BarIcon name="ram" />} />

      <PanelSection scope="ram" id="memory" label="Memory Usage" class="popup-frame activity-card ram-memory" detail={
        <>
          <strong class="ram-usage">{formatUsage(usage())}</strong>
          <Show when={peak() !== undefined}>
            <span class="panel-section-detail">Peak {formatUsage(peak())}</span>
          </Show>
        </>
      }>
        <dl class="ram-capacity">
          <div><dt>Used</dt><dd>{formatMemory(memory()?.used)}</dd></div>
          <div><dt>Available</dt><dd>{formatMemory(memory()?.available)}</dd></div>
          <div><dt>Total</dt><dd>{formatMemory(memory()?.total)}</dd></div>
        </dl>
        <div class="ram-meter" aria-hidden="true">
          <SegmentMeter value={usage()} segments={20} />
          <span><b>{formatMemory(memory()?.used)}</b> of {formatMemory(memory()?.total)}</span>
        </div>
        <div class="chart-body">
          <div class="chart-scale" aria-hidden="true"><span>100%</span><span>50%</span><span>0%</span></div>
          <HistoryGraph values={history()} length={historySeconds()} />
          <Show when={usage() === undefined}>
            <p class="chart-status" role="status">
              {status() === 'starting' ? 'Waiting for RAM samples…' : 'RAM data unavailable'}
            </p>
          </Show>
        </div>
        <div class="chart-time"><span>{formatWindow(historySeconds())} ago</span><span>Now</span></div>
      </PanelSection>

      <PanelSection scope="ram" id="processes" label="Top Processes" class="popup-frame activity-card ram-processes" detail={
        <span class="panel-section-detail">{processWindow() ? `Last ${formatWindow(processWindow())}` : ''}</span>
      }>
        <ProcessHistoryTable
          class="ram-process-table"
          processes={processes()}
          status={processStatus()}
          unavailable="Process memory data unavailable"
          titles={processTitles}
          format={formatMemory}
          meterFloor={1}
          rows={10}
        />
      </PanelSection>
    </main>
  );
}

render(() => <RamPanel />, document.getElementById('root')!);
