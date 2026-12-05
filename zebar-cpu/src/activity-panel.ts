import { availableMonitors, currentMonitor } from '@tauri-apps/api/window';
import { onCleanup, onMount } from 'solid-js';
import { currentWidget, startWidget } from 'zebar';

export const panelHeights = {
  'cpu-activity': 780,
  'ram-activity': 620,
  'gpu-activity': 700,
  'storage-activity': 470,
  'network-activity': 470,
  clock: 492,
  settings: 660,
};
export type PanelName = keyof typeof panelHeights;
export type PanelHeight = number | ((width: number) => number);

// Storage and Network list one tile per drive or adapter below a fixed header and summary row.
const TILE_LIST_CHROME = 197;
const TILE_GAP = 7;

/** At least the default height; taller so `count` tiles of `tile` px fit without scrolling, up to `max` tiles. */
const tileListHeight = (name: PanelName, count: number, tile: number, max: number) =>
  Math.max(panelHeights[name], TILE_LIST_CHROME + Math.min(Math.max(count, 1), max) * (tile + TILE_GAP));

/** Fits up to six drive tiles; more drives scroll. */
export function storagePanelHeight(drives: number, width: number) {
  if (drives !== 1) return tileListHeight('storage-activity', drives, 80, 6);
  // The graph moves below the drive details at the breakpoint in storage.css.
  return width <= 440 ? 336 : 272;
}

/** Fits up to three adapter tiles; more adapters scroll. */
export const networkPanelHeight = (adapters: number) => tileListHeight('network-activity', adapters, 160, 3);

// Widgets share an origin, so the bar and its panels can talk over a channel.
type PanelMessage = { type: 'closed' | 'close'; name: string };
const CHANNEL = 'cpu-activity-panels';
/** A panel that closed this recently was closed by the click that is now landing on the bar. */
const CLOSED_BY_CLICK_MS = 600;
/** A panel asked to close answers within this; one that doesn't is gone (it crashed or Zebar closed it). */
const CLOSE_REPLY_MS = 250;
/** Opening a panel that takes longer than this has failed; the next click tries again. */
const OPEN_TIMEOUT_MS = 5000;

/** Rejects when `promise` doesn't settle in time. */
function withTimeout<T>(promise: Promise<T>, ms: number, what: string) {
  let timer: ReturnType<typeof setTimeout> | undefined;
  const timeout = new Promise<never>((_, reject) => {
    timer = setTimeout(() => reject(new Error(`${what} took longer than ${ms} ms`)), ms);
  });
  return Promise.race([promise, timeout]).finally(() => clearTimeout(timer));
}

/** Opens a popup at the top right of the monitor this widget is on. */
export async function openActivityPanel(name: PanelName, barOffset?: number, preferredHeight: PanelHeight = panelHeights[name]) {
  const [monitor, monitors, position] = await Promise.all([
    currentMonitor(),
    availableMonitors(),
    barOffset === undefined ? currentWidget().tauriWindow.outerPosition().catch(() => undefined) : undefined,
  ]);
  const inheritedOffset = monitor && position ? (position.y - monitor.position.y) / monitor.scaleFactor : NaN;
  const offset = barOffset ?? (Number.isFinite(inheritedOffset) ? Math.max(0, Math.round(inheritedOffset)) : 44);
  monitors.sort((a, b) => a.position.x - b.position.x || a.position.y - b.position.y);
  const index = monitors.findIndex(candidate =>
    candidate.position.x === monitor?.position.x && candidate.position.y === monitor.position.y,
  );
  const preferredWidth = name === 'clock' ? 384 : 576;
  const width = monitor ? Math.min(preferredWidth, Math.floor(monitor.size.width / monitor.scaleFactor) - 24) : preferredWidth;
  const requestedHeight = typeof preferredHeight === 'function' ? preferredHeight(width) : preferredHeight;
  const height = monitor
    ? Math.min(requestedHeight, Math.floor(monitor.size.height / monitor.scaleFactor) - offset - 18)
    : requestedHeight;

  return startWidget(name, {
    anchor: 'top_right',
    offsetX: '-12px',
    offsetY: `${offset}px`,
    width: `${width}px`,
    height: `${height}px`,
    monitorSelection: index >= 0 ? { type: 'index', match: index } : { type: 'primary' },
    dockToEdge: { enabled: false, edge: null, windowMargin: '0px' },
  });
}

/**
 * Bar side: clicking a metric opens its panel, and clicking it again closes it.
 *
 * Pressing the mouse on the bar takes focus from an open panel, which closes it
 * on blur before the click arrives. So the state is read on pointerdown, and a
 * panel that closed in the last moment counts as open.
 */
export function usePanelToggle() {
  const channel = new BroadcastChannel(CHANNEL);
  const open = new Set<PanelName>();
  const closedAt = new Map<PanelName, number>();
  const waitingForClose = new Map<PanelName, () => void>();
  let pressed: { name: PanelName; wasOpen: boolean } | undefined;
  let opening = false;

  channel.onmessage = ({ data }: MessageEvent<PanelMessage>) => {
    const name = data.name as PanelName;
    if (data.type !== 'closed') return;
    waitingForClose.get(name)?.();
    if (open.delete(name)) closedAt.set(name, performance.now());
  };
  onCleanup(() => channel.close());

  const isOpen = (name: PanelName) =>
    open.has(name) || performance.now() - (closedAt.get(name) ?? -Infinity) < CLOSED_BY_CLICK_MS;

  function press(name: PanelName) {
    pressed = { name, wasOpen: isOpen(name) };
  }

  /** Asks an open panel to close. False when it didn't answer, so it wasn't really open. */
  function askToClose(name: PanelName) {
    return new Promise<boolean>(resolve => {
      const timer = setTimeout(() => {
        waitingForClose.delete(name);
        resolve(false);
      }, CLOSE_REPLY_MS);
      waitingForClose.set(name, () => {
        clearTimeout(timer);
        waitingForClose.delete(name);
        resolve(true);
      });
      channel.postMessage({ type: 'close', name } satisfies PanelMessage);
    });
  }

  async function toggle(name: PanelName, height?: PanelHeight) {
    // Keyboard activation has no pointerdown, so fall back to the current state.
    const wasOpen = pressed?.name === name ? pressed.wasOpen : open.has(name);
    pressed = undefined;
    if (wasOpen) {
      closedAt.delete(name);
      if (!open.has(name) || await askToClose(name)) return;
      // The panel went away without saying so: open it again with this click.
      open.delete(name);
    }
    if (opening) return;
    opening = true;
    try {
      await withTimeout(openActivityPanel(name, window.innerHeight + 6, height), OPEN_TIMEOUT_MS, `Opening ${name}`);
      open.add(name);
    } finally {
      opening = false;
    }
  }

  return { press, toggle };
}

/** Panel side: close on Esc, on blur, or when the bar asks, and tell the bar. */
export function useCloseActivityPanel() {
  const widget = currentWidget();
  const channel = new BroadcastChannel(CHANNEL);
  let closing = false;

  function close() {
    if (closing) return;
    closing = true;
    channel.postMessage({ type: 'closed', name: widget.name } satisfies PanelMessage);
    void widget.close().catch(error => {
      closing = false;
      console.error('Could not close activity panel', error);
    });
  }

  channel.onmessage = ({ data }: MessageEvent<PanelMessage>) => {
    if (data.type === 'close' && data.name === widget.name) close();
  };

  onMount(() => {
    const handleKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape') close();
    };
    window.addEventListener('keydown', handleKey);
    onCleanup(() => {
      window.removeEventListener('keydown', handleKey);
      channel.close();
    });
    void widget.tauriWindow.listen('tauri://blur', close).catch(console.error);
  });

  return close;
}
