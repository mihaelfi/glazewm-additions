import { PhysicalSize } from '@tauri-apps/api/dpi';
import { availableMonitors, currentMonitor } from '@tauri-apps/api/window';
import { onCleanup, onMount } from 'solid-js';
import { currentWidget, startWidget } from 'zebar';

/** Each popup's design height. The zpack.json presets repeat these, and openActivityPanel the widths (576, Clock 384): change both. */
export const panelHeights = {
  'cpu-activity': 780,
  'ram-activity': 620,
  'gpu-activity': 700,
  'storage-activity': 470,
  'network-activity': 470,
  clock: 492,
  settings: 660,
  windows: 460,
};
export type PanelName = keyof typeof panelHeights;
export type PanelHeight = number | ((width: number) => number);
/** The window picker's width; the other popups are 576 wide (Clock 384). */
export const WINDOWS_PANEL_WIDTH = 440;

// Storage and Network list one tile per drive or adapter below a fixed header and summary row.
const TILE_LIST_CHROME = 197;
const TILE_GAP = 7;

// Storage and Network have two tabs: their drive or adapter tiles, and the Top I/O Processes list. The bar opens
// them at the height of the tab shown last, and the popup resizes itself when the tab changes. Measured in Edge.
/** The tab bar and the gap below it. */
export const PANEL_TABS = 46;
/** The whole popup on its Processes tab: header, summary row, tabs and ten process rows. */
export const PROCESS_TAB_HEIGHT = 482;

/**
 * At least the default height; taller so `count` tiles of `tile` px (up to `max` tiles) fit without scrolling.
 */
const tileListHeight = (name: PanelName, count: number, tile: number, max: number) =>
  Math.max(panelHeights[name], TILE_LIST_CHROME + PANEL_TABS + Math.min(Math.max(count, 1), max) * (tile + TILE_GAP));

/** Storage: fits up to six drive tiles (more drives scroll), or the process list on the Processes tab. */
export function storagePanelHeight(drives: number, width: number, tab?: string) {
  if (tab === 'processes') return PROCESS_TAB_HEIGHT;
  if (drives !== 1) return tileListHeight('storage-activity', drives, 80, 6);
  // The graph moves below the drive details at the breakpoint in storage.css.
  return (width <= 440 ? 336 : 272) + PANEL_TABS;
}

/** Network: fits up to three adapter tiles (more adapters scroll), or the process list on the Processes tab. */
export const networkPanelHeight = (adapters: number, tab?: string) =>
  tab === 'processes' ? PROCESS_TAB_HEIGHT : tileListHeight('network-activity', adapters, 160, 3);

/** Popup side: resizes this popup's window, keeping its width and top edge, and stopping above the monitor's bottom. */
export async function resizeActivityPanel(height: number) {
  const panel = currentWidget().tauriWindow;
  const [monitor, position, size, scale] = await Promise.all([
    currentMonitor(), panel.outerPosition(), panel.innerSize(), panel.scaleFactor(),
  ]);
  let pixels = Math.round(height * scale);
  if (monitor) pixels = Math.min(pixels, monitor.position.y + monitor.size.height - position.y - Math.round(18 * scale));
  if (pixels > 0 && size.height !== pixels) await panel.setSize(new PhysicalSize(size.width, pixels));
}

// Widgets share an origin, so the bar and its panels can talk over a channel.
export type PanelMessage = { type: 'closed' | 'close'; name: string };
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

/**
 * Opens a popup at the top right of the monitor this widget is on, or with `left` (CSS pixels from the monitor's
 * left edge) under that point, kept on the monitor.
 */
export async function openActivityPanel(name: PanelName, barOffset?: number, preferredHeight: PanelHeight = panelHeights[name], left?: number) {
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
  const preferredWidth = name === 'clock' ? 384 : name === 'windows' ? WINDOWS_PANEL_WIDTH : 576;
  const monitorWidth = monitor ? Math.floor(monitor.size.width / monitor.scaleFactor) : undefined;
  const width = monitorWidth ? Math.min(preferredWidth, monitorWidth - 24) : preferredWidth;
  const requestedHeight = typeof preferredHeight === 'function' ? preferredHeight(width) : preferredHeight;
  const height = monitor
    ? Math.min(requestedHeight, Math.floor(monitor.size.height / monitor.scaleFactor) - offset - 18)
    : requestedHeight;
  const anchored = left === undefined
    ? { anchor: 'top_right' as const, offsetX: '-12px' }
    : { anchor: 'top_left' as const, offsetX: `${Math.round(Math.max(12, Math.min(left, (monitorWidth ?? Infinity) - width - 12)))}px` };

  return startWidget(name, {
    ...anchored,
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
  const placements = new Map<PanelName, number>();
  const toggle = createPanelToggle({
    post: message => channel.postMessage(message),
    now: () => performance.now(),
    open: (name, height) =>
      withTimeout(openActivityPanel(name, window.innerHeight + 6, height, placements.get(name)), OPEN_TIMEOUT_MS, `Opening ${name}`),
  });
  channel.onmessage = ({ data }: MessageEvent<PanelMessage>) => toggle.receive(data);
  onCleanup(() => channel.close());
  return {
    press: toggle.press,
    toggle: toggle.toggle,
    show: toggle.show,
    /** Opens `name` under this x position (CSS pixels from the bar's left edge) from now on. */
    place: (name: PanelName, left: number) => placements.set(name, left),
  };
}

/**
 * The toggle's state, apart from the browser: `post` sends to the panels, `receive` takes their messages, `now`
 * is a millisecond clock and `open` opens a panel. Exported for tests.
 */
export function createPanelToggle(io: {
  post: (message: PanelMessage) => void;
  now: () => number;
  open: (name: PanelName, height?: PanelHeight) => Promise<unknown>;
}) {
  const open = new Set<PanelName>();
  const closedAt = new Map<PanelName, number>();
  const waitingForClose = new Map<PanelName, () => void>();
  let pressed: { name: PanelName; wasOpen: boolean } | undefined;
  let opening = false;

  function receive(message: PanelMessage) {
    const name = message.name as PanelName;
    if (message.type !== 'closed') return;
    waitingForClose.get(name)?.();
    if (open.delete(name)) closedAt.set(name, io.now());
  }

  const isOpen = (name: PanelName) =>
    open.has(name) || io.now() - (closedAt.get(name) ?? -Infinity) < CLOSED_BY_CLICK_MS;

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
      io.post({ type: 'close', name });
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
      await io.open(name, height);
      open.add(name);
    } finally {
      opening = false;
    }
  }

  /**
   * Opens `name` whatever its state, for content that changed (the window picker's target): an open panel is
   * closed first, and one that the click itself just closed opens again.
   */
  async function show(name: PanelName, height?: PanelHeight) {
    pressed = undefined;
    closedAt.delete(name);
    if (open.has(name)) {
      await askToClose(name);
      open.delete(name);
    }
    if (opening) return;
    opening = true;
    try {
      await io.open(name, height);
      open.add(name);
    } finally {
      opening = false;
    }
  }

  return { press, toggle, show, receive };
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
