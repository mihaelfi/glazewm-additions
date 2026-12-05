import { createMemo, createSignal, For } from 'solid-js';
import { formatDriveRate } from './drives';
import { ProcessHistoryTable, useProcessHistory, type HistoryColumn, type HistoryProcess } from './process-history';
import { formatWindow } from './settings';
import './io-processes.css';

/** Reads plus writes in bytes per second, each also split into reads and writes. */
interface IoProcess extends HistoryProcess {
  currentRead: number;
  currentWrite: number;
  averageRead: number;
  averageWrite: number;
  peakRead: number;
  peakWrite: number;
}

type Metric = 'total' | 'read' | 'write';
const metrics: { id: Metric; label: string; title: string }[] = [
  { id: 'total', label: 'Total', title: 'Reads plus writes' },
  { id: 'read', label: 'Read', title: 'Reads only' },
  { id: 'write', label: 'Write', title: 'Writes only' },
];
const ROWS = 10;

const caveats = {
  storage: {
    short: 'All I/O, incl. network',
    detail: 'Bytes each process read and wrote: the same counters as Task Manager\'s I/O read and write columns. '
      + 'Windows counts every read and write a process makes here: files on disk, but also network sockets, pipes '
      + 'and devices. A download or a busy local connection shows up too, so this list is not disk-only.',
  },
  network: {
    short: 'All I/O, incl. disk',
    detail: 'Bytes each process read and wrote: the same counters as Task Manager\'s I/O read and write columns. '
      + 'Windows counts every read and write a process makes here: network sockets, but also files on disk, pipes '
      + 'and devices. Copying a file shows up too, so this list is not network-only.',
  },
};

const titleFor = (metric: Metric) => {
  const what = metric === 'total' ? 'reads plus writes' : metric === 'read' ? 'reads' : 'writes';
  return {
    current: `${what[0].toUpperCase()}${what.slice(1)} in the last second`,
    average: `Average ${what} over the history window`,
    peak: `Highest one-second ${what} in the history window`,
  };
};

/** The values the table shows for a metric. */
function pick(process: IoProcess, metric: Metric): IoProcess {
  if (metric === 'read') return { ...process, current: process.currentRead, average: process.averageRead, peak: process.peakRead };
  if (metric === 'write') return { ...process, current: process.currentWrite, average: process.averageWrite, peak: process.peakWrite };
  return process;
}

function splitTitle(process: IoProcess, column: HistoryColumn) {
  const [read, write] = column === 'current' ? [process.currentRead, process.currentWrite]
    : column === 'average' ? [process.averageRead, process.averageWrite] : [process.peakRead, process.peakWrite];
  const busiest = column === 'peak' ? 'Busiest second of each · ' : '';
  return `${busiest}Read ${formatDriveRate(read)} · Write ${formatDriveRate(write)}`;
}

function savedMetric(scope: string): Metric {
  try {
    const saved = localStorage.getItem(`${scope}-popup:io-metric`);
    return metrics.some(metric => metric.id === saved) ? saved as Metric : 'total';
  } catch {
    return 'total';
  }
}

/** Top processes by I/O over the history window: the Processes tab of Storage and Network. */
export function IoProcesses(props: { scope: keyof typeof caveats; historySeconds: number }) {
  const { processes, window, status } = useProcessHistory<IoProcess>('/io/processes', () => props.historySeconds);
  const caveat = caveats[props.scope];
  const [metric, setMetric] = createSignal(savedMetric(props.scope));
  const shown = createMemo(() => processes().map(process => pick(process, metric())));

  function choose(next: Metric) {
    setMetric(next);
    try {
      localStorage.setItem(`${props.scope}-popup:io-metric`, next);
    } catch { /* Keeps the choice for this session. */ }
  }

  return (
    <section class="popup-frame activity-card activity-scroll-card io-processes" aria-labelledby={`${props.scope}-io-title`}>
      <header class="io-heading">
        <h2 id={`${props.scope}-io-title`}>Top I/O Processes</h2>
        <div class="io-metrics" role="group" aria-label="Values">
          <For each={metrics}>{option => (
            <button type="button" aria-pressed={metric() === option.id} title={option.title}
              onClick={() => choose(option.id)}>
              {option.label}
            </button>
          )}</For>
        </div>
        <span class="panel-section-detail io-caveat" title={caveat.detail}>
          <span class="io-caveat-text">{caveat.short}{window() ? ` · Last ${formatWindow(window())}` : ''}</span>
          <i class="io-info" aria-hidden="true">i</i>
        </span>
      </header>
      <div class="io-body">
        <ProcessHistoryTable
          class="io-process-table"
          processes={shown()}
          status={status()}
          unavailable="Process I/O data unavailable"
          titles={titleFor(metric())}
          format={formatDriveRate}
          meterFloor={1024}
          rows={ROWS}
          cellTitle={splitTitle}
        />
      </div>
    </section>
  );
}
