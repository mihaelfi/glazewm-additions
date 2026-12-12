import { createMemo, createSignal, For, Index, onCleanup, onMount, Show, type JSX } from 'solid-js';
import { openActivityPanel } from './activity-panel';
import { requestMetrics } from './collector';
import { storeTarget } from './window-list';
import './process-table.css';

/** One process in a collector summary over the history window (`/cpu|memory|io|gpu/processes`). */
export interface HistoryProcess {
  name: string;
  pid: number;
  /** When it started, Unix ms; the GPU list and older collectors don't send it. */
  started?: number;
  current: number;
  average: number;
  peak: number;
}

/** Opens the window picker for a process row (roadmap W11); this popup closes on blur as the picker takes focus. */
export function showProcessWindows(process: Pick<HistoryProcess, 'name' | 'pid' | 'started'>) {
  storeTarget({ kind: 'process', pid: process.pid, name: process.name, started: process.started });
  void openActivityPanel('windows').catch(error => console.error('Could not open the window list', error));
}

export type HistoryColumn = 'current' | 'average' | 'peak';
export type SortKey = HistoryColumn | 'extra';
const columns: { key: HistoryColumn; label: string }[] = [
  { key: 'current', label: 'Now' },
  { key: 'average', label: 'Avg' },
  { key: 'peak', label: 'Peak' },
];
const ROWS = 8;

/** CPU and GPU shares: `37%`, `4.2%`. */
export const formatShare = (value: number) => value >= 10 ? `${Math.round(value)}%` : `${value.toFixed(1)}%`;

/** A column after Peak for a value only one popup has (GPU memory); it sorts like the others. */
export interface ExtraColumn<T> {
  label: string;
  title: string;
  value: (process: T) => number;
  format: (value: number) => string;
}
const REFRESH_MS = 2000;

const sortValue = <T extends HistoryProcess>(process: T, key: SortKey, extra?: ExtraColumn<T>) =>
  key === 'extra' ? extra?.value(process) ?? 0 : process[key];

/** The first `rows` processes by `key`, largest first; equal values go by average. */
export function topProcesses<T extends HistoryProcess>(processes: readonly T[], key: SortKey, rows: number, extra?: ExtraColumn<T>) {
  return [...processes]
    .sort((a, b) => sortValue(b, key, extra) - sortValue(a, key, extra) || b.average - a.average)
    .slice(0, rows);
}

/** Polls a process summary for the history window every 2 s while the popup is open. */
export function useProcessHistory<T extends HistoryProcess>(path: string, historySeconds: () => number) {
  const [processes, setProcesses] = createSignal<T[]>([]);
  const [window_, setWindow] = createSignal(0);
  const [status, setStatus] = createSignal<'loading' | 'live' | 'unavailable'>('loading');

  onMount(() => {
    let timer: number | undefined;
    let stopped = false;

    async function refresh() {
      try {
        const latest = await requestMetrics<{ window: number; processes: T[] }>(`${path}?window=${historySeconds()}`);
        if (stopped) return;
        setProcesses(latest.processes);
        setWindow(latest.window);
        setStatus('live');
      } catch {
        if (!stopped) setStatus('unavailable');
      } finally {
        if (!stopped) timer = window.setTimeout(refresh, REFRESH_MS);
      }
    }

    void refresh();
    onCleanup(() => {
      stopped = true;
      window.clearTimeout(timer);
    });
  });

  return { processes, window: window_, status };
}

/**
 * The top processes (eight unless `rows` says otherwise) with Now, Avg and Peak over the history window, sorted by
 * the clicked column (Avg first), with a meter in the sorted column. CPU, RAM, GPU, Storage and Network share it so
 * their lists read the same.
 */
export function ProcessHistoryTable<T extends HistoryProcess>(props: {
  processes: T[];
  status: 'loading' | 'live' | 'unavailable';
  /** Shown when the collector can't be reached. */
  unavailable: string;
  /** Shown when the collector has no processes to list. */
  empty?: string;
  rows?: number;
  extra?: ExtraColumn<T>;
  /** Header tooltips, one per column. */
  titles: Record<HistoryColumn, string>;
  format: (value: number) => string;
  /** Smallest value the meters scale to, so a nearly idle list doesn't show full meters. */
  meterFloor: number;
  cellTitle?: (process: T, column: HistoryColumn) => string | undefined;
  class?: string;
  /** A Show windows button on each row (Settings › Workspaces). */
  showWindows?: boolean;
}): JSX.Element {
  const [sortKey, setSortKey] = createSignal<SortKey>('average');
  const value = (process: T, key: SortKey) => sortValue(process, key, props.extra);
  const sorted = createMemo(() => topProcesses(props.processes, sortKey(), props.rows ?? ROWS, props.extra));
  const largest = () => Math.max(
    sortKey() === 'extra' ? 1 : props.meterFloor,
    ...sorted().map(process => value(process, sortKey())),
  );
  const meter = (process: T, key: SortKey) => (
    <Show when={sortKey() === key}>
      <span class="process-meter" aria-hidden="true" style={{ '--share': `${100 * value(process, key) / largest()}%` }} />
    </Show>
  );
  const sortButton = (key: SortKey, label: string, title: string) => (
    <th scope="col" aria-sort={sortKey() === key ? 'descending' : 'none'}>
      <button class="sort-button" classList={{ active: sortKey() === key }} title={`${title}. Click to sort.`}
        onClick={() => setSortKey(key)}>
        {label}
      </button>
    </th>
  );

  return (
    <Show
      when={props.status === 'live' && sorted().length}
      fallback={<p class="process-status" role="status">
        {props.status === 'loading' ? 'Loading processes…'
          : props.status === 'live' ? props.empty ?? 'Collecting process samples…'
          : props.unavailable}
      </p>}
    >
      <table class={`process-table history-process-table ${props.class ?? ''}`} classList={{ 'has-extra': !!props.extra }}>
        <thead>
          <tr>
            <th scope="col">Process</th>
            <th scope="col">PID</th>
            <For each={columns}>
              {column => sortButton(column.key, column.label, props.titles[column.key])}
            </For>
            <Show when={props.extra}>{extra => sortButton('extra', extra().label, extra().title)}</Show>
          </tr>
        </thead>
        <tbody>
          <Index each={sorted()}>
            {process => (
              <tr>
                <td title={process().name}>
                  <Show when={props.showWindows} fallback={process().name}>
                    <span class="process-name-cell">
                      <span class="process-name">{process().name}</span>
                      <button type="button" class="process-windows" title="Show its windows"
                        aria-label={`Show windows of ${process().name}, PID ${process().pid}`}
                        onClick={() => showProcessWindows(process())}>
                        <svg viewBox="0 0 16 16" aria-hidden="true">
                          <rect x="1.5" y="4.5" width="10" height="9" rx="1" />
                          <path d="M4.5 4.5v-2a1 1 0 0 1 1-1h8a1 1 0 0 1 1 1v7a1 1 0 0 1-1 1h-2" />
                        </svg>
                      </button>
                    </span>
                  </Show>
                </td>
                <td>{process().pid}</td>
                <For each={columns}>
                  {column => (
                    <td classList={{ sorted: sortKey() === column.key }} title={props.cellTitle?.(process(), column.key)}>
                      {meter(process(), column.key)}
                      {props.format(process()[column.key])}
                    </td>
                  )}
                </For>
                <Show when={props.extra}>
                  {extra => (
                    <td classList={{ sorted: sortKey() === 'extra' }}>
                      {meter(process(), 'extra')}
                      {extra().format(extra().value(process()))}
                    </td>
                  )}
                </Show>
              </tr>
            )}
          </Index>
        </tbody>
      </table>
    </Show>
  );
}
