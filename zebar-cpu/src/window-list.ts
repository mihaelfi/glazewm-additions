// The window picker's data (roadmap W10, W11): which windows to list for a workspace or a process, the filter, and
// the checks before focusing one. Pure, so it's tested without GlazeWM.
import type { SplitContainer, Window, Workspace } from 'glazewm';
import { readStored, storageKeys, writeStored } from './local-store';
import { appForProcess, isWindow, type WorkspaceApp } from './workspace-apps';

/** What the picker lists. The bar or a process row stores it before opening the picker. */
export type PickerTarget =
  | { kind: 'workspace'; workspace: string }
  /** `started`: the process's creation time from the collector (Unix ms); without it only the app-level match is offered. */
  | { kind: 'process'; pid: number; name: string; started?: number }
  | { kind: 'all' };

/** One managed window, in GlazeWM's order (workspaces as GlazeWM lists them, then the tiling tree). */
export interface WindowRow {
  id: string;
  /** The window handle, to match a process's windows. */
  handle: number;
  title: string;
  processName: string;
  app: WorkspaceApp;
  /** The workspace's name (what `focus --workspace` takes) and the label the bar shows. */
  workspace: string;
  workspaceLabel: string;
  /** `minimized`, `floating`, `fullscreen`, or empty for a tiled window. */
  state: string;
  focused: boolean;
}

export function windowRows(workspaces: readonly Workspace[]): WindowRow[] {
  const rows: WindowRow[] = [];
  for (const workspace of workspaces) {
    const visit = (container: SplitContainer | Window) => {
      if (!isWindow(container)) {
        container.children.forEach(visit);
        return;
      }
      const state = String(container.state?.type ?? '');
      rows.push({
        id: container.id,
        handle: container.handle,
        title: container.title?.trim() || container.processName,
        processName: container.processName,
        app: appForProcess(container.processName) ?? { key: '', label: container.processName, initials: '?' },
        workspace: workspace.name,
        workspaceLabel: workspace.displayName || workspace.name,
        state: state === 'tiling' ? '' : state,
        focused: container.hasFocus,
      });
    };
    workspace.children.forEach(visit);
  }
  return rows;
}

const MAX_NAME = 64;
const MAX_PID = 0xffffffff;
// Names, process names and PIDs come from local storage, written by the bar or a popup; anything else is ignored.
const plainText = (value: unknown, max = MAX_NAME): value is string =>
  typeof value === 'string' && value.length > 0 && value.length <= max && !/[\u0000-\u001f\u007f]/.test(value);

/** The stored target, checked; `null` when it's missing or malformed (the picker then lists every window). */
export function parseTarget(text: string | undefined): PickerTarget | null {
  let value: Record<string, unknown>;
  try {
    value = JSON.parse(text ?? '') as Record<string, unknown>;
  } catch {
    return null;
  }
  if (!value || typeof value !== 'object') return null;
  switch (value.kind) {
    case 'all': return { kind: 'all' };
    case 'workspace':
      return plainText(value.workspace) ? { kind: 'workspace', workspace: value.workspace } : null;
    case 'process': {
      const { pid, name, started } = value;
      if (typeof pid !== 'number' || !Number.isInteger(pid) || pid <= 0 || pid > MAX_PID || !plainText(name)) return null;
      return typeof started === 'number' && Number.isSafeInteger(started) && started > 0
        ? { kind: 'process', pid, name, started }
        : { kind: 'process', pid, name };
    }
    default: return null;
  }
}

/** `chrome.exe` and GlazeWM's `chrome` are the same app; names compare without `.exe` and case. */
export const sameProcessName = (left: string, right: string) =>
  left.trim().replace(/\.exe$/i, '').toLowerCase() === right.trim().replace(/\.exe$/i, '').toLowerCase();

/** Hands the target to the picker that is about to open (every widget shares Zebar's local storage). */
export const storeTarget = (target: PickerTarget) => writeStored(storageKeys.windowPicker, JSON.stringify(target));
export const storedTarget = () => parseTarget(readStored(storageKeys.windowPicker));

/**
 * How a process's windows were found: `exact` from its own windows (PID and creation time checked by the collector),
 * `app` by its executable's name (a worker, an older collector or no creation time).
 */
export type ProcessMatch = { kind: 'exact'; handles: ReadonlySet<number> } | { kind: 'app' };

/** The rows a target lists, before the text filter. */
export function targetRows(rows: readonly WindowRow[], target: PickerTarget, match?: ProcessMatch): WindowRow[] {
  switch (target.kind) {
    case 'all': return [...rows];
    case 'workspace': return rows.filter(row => row.workspace === target.workspace);
    case 'process':
      if (match?.kind === 'exact') return rows.filter(row => match.handles.has(row.handle));
      return match?.kind === 'app' ? rows.filter(row => sameProcessName(row.processName, target.name)) : [];
  }
}

/** Rows whose title, app, process or workspace contain every typed word. */
export function filterRows(rows: readonly WindowRow[], text: string): WindowRow[] {
  const words = text.toLowerCase().split(/\s+/).filter(Boolean);
  if (!words.length) return [...rows];
  return rows.filter(row => {
    const haystack = `${row.title} ${row.app.label} ${row.processName} ${row.workspaceLabel}`.toLowerCase();
    return words.every(word => haystack.includes(word));
  });
}

/** What Enter does with a chosen row, checked against GlazeWM's answer at that moment. */
export type ChoiceCheck = { ok: true } | { ok: false; reason: string };

export function checkChoice(fresh: readonly WindowRow[], chosen: WindowRow, target: PickerTarget): ChoiceCheck {
  const now = fresh.find(row => row.id === chosen.id);
  if (!now) return { ok: false, reason: `${chosen.app.label} closed.` };
  if (target.kind === 'workspace' && now.workspace !== target.workspace) {
    return { ok: false, reason: `${now.app.label} moved to workspace ${now.workspaceLabel}.` };
  }
  return { ok: true };
}

/** The picker's heading: `Windows on 12`, `Windows of chrome.exe`, `All windows`. */
export function targetTitle(target: PickerTarget, workspaceLabel?: string) {
  switch (target.kind) {
    case 'all': return 'All windows';
    case 'workspace': return `Windows on ${workspaceLabel ?? target.workspace}`;
    case 'process': return `Windows of ${target.name}`;
  }
}

/** A row's accessible name: title, app, where it is and its state. */
export function rowLabel(row: WindowRow, showWorkspace: boolean) {
  const parts = [row.title];
  if (row.app.label !== row.title) parts.push(row.app.label);
  if (showWorkspace) parts.push(`workspace ${row.workspaceLabel}`);
  if (row.state) parts.push(row.state);
  if (row.focused) parts.push('focused');
  return parts.join(', ');
}
