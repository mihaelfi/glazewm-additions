// The window picker (roadmap W10, W11): a workspace's or a process's windows, to choose one to focus. Opened by a
// right-click on a workspace button or a process row's Show windows button; never moves or closes a window.
import { WmClient, type Workspace } from 'glazewm';
import { createEffect, createMemo, createSignal, For, onCleanup, onMount, Show } from 'solid-js';
import { render } from 'solid-js/web';
import { useCloseActivityPanel } from './activity-panel';
import { storageKeys } from './local-store';
import { PanelHeader } from './panel-header';
import {
  checkChoice, filterRows, rowLabel, storedTarget, targetRows, targetTitle, windowRows,
  type PickerTarget, type ProcessMatch, type WindowRow,
} from './window-list';
import { watchWorkspaces } from './workspace-apps';
import './widget.css';
import './activity-popup.css';
import './workspace-icons.css';
import './windows-panel.css';

function WindowsPanel() {
  const close = useCloseActivityPanel();
  const client = new WmClient();
  /** `undefined` until GlazeWM first answers, `null` while it can't be reached. */
  const [workspaces, setWorkspaces] = createSignal<Workspace[] | null>();
  const [target, setTarget] = createSignal<PickerTarget>(storedTarget() ?? { kind: 'all' });
  const [match, setMatch] = createSignal<ProcessMatch>();
  const [filter, setFilter] = createSignal('');
  const [selectedId, setSelectedId] = createSignal<string>();
  const [notice, setNotice] = createSignal<string>();
  const [choosing, setChoosing] = createSignal(false);
  let input: HTMLInputElement | undefined;
  let list: HTMLUListElement | undefined;

  onCleanup(watchWorkspaces(setWorkspaces, client));

  const rows = createMemo(() => windowRows(workspaces() ?? []));
  const scoped = createMemo(() => targetRows(rows(), target(), match()));
  const shown = createMemo(() => filterRows(scoped(), filter()));
  const selected = createMemo(() => shown().find(row => row.id === selectedId()) ?? shown()[0]);
  const scopedWorkspace = createMemo(() => {
    const current = target();
    return current.kind === 'workspace' ? workspaces()?.find(workspace => workspace.name === current.workspace) : undefined;
  });
  /** The workspace's label as the bar shows it, or the stored name when it isn't open. */
  const workspaceLabel = () => {
    const current = target();
    return current.kind === 'workspace' ? scopedWorkspace()?.displayName || current.workspace : '';
  };
  const title = () => targetTitle(target(), workspaceLabel() || undefined);
  const scopeLabel = () => {
    const current = target();
    return current.kind === 'workspace' ? `Workspace ${workspaceLabel()}` : current.kind === 'process' ? current.name : '';
  };
  const showsWorkspace = () => target().kind !== 'workspace';

  function retarget(next: PickerTarget) {
    setTarget(next);
    setMatch(undefined);
    setFilter('');
    setNotice(undefined);
    setSelectedId(undefined);
  }
  const showAll = () => {
    retarget({ kind: 'all' });
    input?.focus();
  };

  // A bar on another monitor, or a process row, can hand over a new target while this one is open.
  onMount(() => {
    const follow = (event: StorageEvent) => {
      if (event.key === storageKeys.windowPicker) retarget(storedTarget() ?? { kind: 'all' });
    };
    window.addEventListener('storage', follow);
    onCleanup(() => window.removeEventListener('storage', follow));
    input?.focus();
  });

  createEffect(() => {
    const row = selected();
    if (row) list?.querySelector(`#${CSS.escape(`window-${row.id}`)}`)?.scrollIntoView({ block: 'nearest' });
  });

  /** Focuses a window after checking with GlazeWM that it's still there (and still on the workspace listed). */
  async function choose(row: WindowRow | undefined) {
    if (!row || choosing()) return;
    setChoosing(true);
    setNotice(undefined);
    try {
      const fresh = await client.queryWorkspaces().then(answer => answer.workspaces, () => null);
      if (!fresh) {
        setNotice('GlazeWM isn’t answering, so nothing was focused.');
        return;
      }
      setWorkspaces(fresh);
      const check = checkChoice(windowRows(fresh), row, target());
      if (!check.ok) {
        setNotice(check.reason);
        return;
      }
      await client.runCommand(`focus --container-id ${row.id}`);
      close();
    } catch {
      setNotice(`Couldn’t focus ${row.app.label}.`);
    } finally {
      setChoosing(false);
    }
  }

  function moveSelection(step: number) {
    const all = shown();
    if (!all.length) return;
    const index = all.findIndex(row => row.id === selected()?.id);
    setSelectedId(all[Math.min(all.length - 1, Math.max(0, index + step))].id);
  }

  function onKeyDown(event: KeyboardEvent) {
    switch (event.key) {
      case 'ArrowDown': moveSelection(1); break;
      case 'ArrowUp': moveSelection(-1); break;
      case 'PageDown': moveSelection(8); break;
      case 'PageUp': moveSelection(-8); break;
      case 'Enter': void choose(selected()); break;
      case 'Escape':
        // Esc clears the filter first; with an empty filter it closes the picker (useCloseActivityPanel).
        if (!filter()) return;
        setFilter('');
        event.stopPropagation();
        break;
      case 'Backspace':
        // Back out of the workspace or process to every window, like leaving a scope.
        if (filter() || target().kind === 'all') return;
        showAll();
        break;
      default: return;
    }
    event.preventDefault();
  }

  const empty = () => {
    const current = target();
    if (workspaces() === undefined) return 'Loading windows…';
    if (workspaces() === null) return 'GlazeWM isn’t answering, so its windows can’t be listed.';
    if (current.kind === 'workspace' && !scopedWorkspace()) return `Workspace ${current.workspace} isn’t open any more.`;
    if (!scoped().length) {
      return current.kind === 'workspace' ? `Workspace ${workspaceLabel()} has no windows.`
        : current.kind === 'process' ? `No windows of ${current.name} are open.`
        : 'No windows are open.';
    }
    return `No windows match “${filter().trim()}”.`;
  };
  const count = () => shown().length;
  const status = () => notice() ?? (count() ? `${count()} ${count() === 1 ? 'window' : 'windows'}` : empty());

  return (
    <main class="panel popup-frame activity-popup windows-panel" aria-labelledby="windows-title">
      <PanelHeader id="windows-title" title={title()} onClose={close} />
      <div class="windows-filter">
        <Show when={target().kind !== 'all'}>
          <button type="button" class="windows-scope popup-frame" title="Show every window (Backspace)"
            aria-label={`${title()}. Show every window instead`} onClick={showAll}>
            <span>{scopeLabel()}</span>
            <span aria-hidden="true">×</span>
          </button>
        </Show>
        <input ref={input} type="text" class="windows-search" placeholder="Filter windows" spellcheck={false}
          role="combobox" aria-label="Filter windows" aria-controls="windows-list" aria-expanded="true"
          aria-autocomplete="list" aria-activedescendant={selected() ? `window-${selected()!.id}` : undefined}
          value={filter()} onInput={event => { setFilter(event.currentTarget.value); setSelectedId(undefined); }}
          onKeyDown={onKeyDown} />
      </div>
      <ul ref={list} id="windows-list" class="windows-list" role="listbox" aria-label={title()}>
        <For each={shown()}>
          {row => (
            <li id={`window-${row.id}`} role="option" class="windows-row" aria-selected={selected()?.id === row.id}
              aria-label={rowLabel(row, showsWorkspace())} title={rowLabel(row, showsWorkspace())}
              onMouseMove={() => setSelectedId(row.id)} onClick={() => void choose(row)}>
              <Show when={row.app.glyph} fallback={<span class="workspace-app-initials" aria-hidden="true">{row.app.initials}</span>}>
                {glyph => <span class={`workspace-app-icon ${glyph()}`} aria-hidden="true" />}
              </Show>
              <span class="windows-row-text" aria-hidden="true">
                <span class="windows-row-title">{row.title}</span>
                <span class="windows-row-detail">
                  {row.app.label}
                  <Show when={showsWorkspace()}><span class="windows-badge">{row.workspaceLabel}</span></Show>
                  <Show when={row.state}><span class="windows-state">{row.state}</span></Show>
                  <Show when={row.focused}><span class="windows-state">focused</span></Show>
                </span>
              </span>
            </li>
          )}
        </For>
      </ul>
      <div class="windows-footer">
        <p class="windows-status" classList={{ 'popup-error': !!notice() }} role="status">{status()}</p>
        <Show when={!count() && target().kind !== 'all' && workspaces()}>
          <button type="button" class="popup-button" onClick={showAll}>Show all windows</button>
        </Show>
      </div>
    </main>
  );
}

render(() => <WindowsPanel />, document.getElementById('root')!);
