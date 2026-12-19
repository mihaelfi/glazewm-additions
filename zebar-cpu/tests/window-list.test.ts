import assert from 'node:assert/strict';
import test from 'node:test';
import type { Workspace } from 'glazewm';
import {
  checkChoice, filterRows, parseTarget, processChoiceProblem, processView, rowLabel, sameProcessName, targetRows, targetTitle, windowRows, type WindowRow,
} from '../src/window-list';
import { appsInWorkspace, describeWorkspace } from '../src/workspace-apps';

test('an exact process selection requires fresh proof of ownership at Enter', () => {
  assert.match(processChoiceProblem({ status: 'unavailable' }, 11, 'Edge')!, /retry/);
  assert.match(processChoiceProblem({ status: 'gone' }, 11, 'Edge')!, /ended/);
  assert.match(processChoiceProblem({ status: 'ok', handles: [22] }, 11, 'Edge')!, /any more/);
  assert.equal(processChoiceProblem({ status: 'ok', handles: [11] }, 11, 'Edge'), undefined);
});

let serial = 0;
const win = (processName: string, title: string, extra: Record<string, unknown> = {}) => ({
  type: 'window', id: `w${++serial}`, handle: 1000 + serial, processName, title, hasFocus: false,
  state: { type: 'tiling' }, ...extra,
});
const workspace = (name: string, children: unknown[], displayName: string | null = null) =>
  ({ type: 'workspace', id: `ws-${name}`, name, displayName, children }) as unknown as Workspace;
const split = (children: unknown[]) => ({ type: 'split', children });

function desk() {
  serial = 0;
  return [
    workspace('11', [win('Code', 'main.rs — collector'), split([win('msedge', 'Pull requests'), win('msedge', 'Docs')])]),
    workspace('12', [win('msedge', 'Inbox', { hasFocus: true }), win('chrome', 'Build', { state: { type: 'minimized' } })]),
    workspace('13', []),
  ];
}

test('a workspace button counts repeated apps and says so in its name', () => {
  const apps = appsInWorkspace(desk()[0]);
  assert.deepEqual(apps.map(app => [app.label, app.count]), [['Microsoft Edge', 2], ['Visual Studio Code', 1]]);
  assert.equal(describeWorkspace('11', apps), 'Workspace 11: Microsoft Edge (2 windows), Visual Studio Code');
  assert.equal(describeWorkspace('13', appsInWorkspace(desk()[2])), 'Workspace 13: empty');
});

test('rows follow GlazeWM order, through split containers, with state and focus', () => {
  const rows = windowRows(desk());
  assert.deepEqual(rows.map(row => [row.workspace, row.title]), [
    ['11', 'main.rs — collector'], ['11', 'Pull requests'], ['11', 'Docs'], ['12', 'Inbox'], ['12', 'Build'],
  ]);
  assert.equal(rows[4].state, 'minimized');
  assert.equal(rows[0].state, '', 'tiled windows have no state label');
  assert.ok(rows[3].focused);
  assert.equal(rows[4].app.label, 'Google Chrome');
});

test('a target lists its workspace, the app by name, an exact process or everything', () => {
  const rows = windowRows(desk());
  assert.deepEqual(targetRows(rows, { kind: 'workspace', workspace: '12' }).map(row => row.title), ['Inbox', 'Build']);
  assert.deepEqual(targetRows(rows, { kind: 'workspace', workspace: '13' }), []);
  assert.equal(targetRows(rows, { kind: 'all' }).length, 5);
  const edge = { kind: 'process', pid: 42, name: 'msedge.exe' } as const;
  assert.deepEqual(targetRows(rows, edge), [], 'nothing until the process is matched');
  assert.deepEqual(targetRows(rows, edge, { kind: 'app' }).map(row => row.title), ['Pull requests', 'Docs', 'Inbox']);
  assert.deepEqual(targetRows(rows, edge, { kind: 'exact', handles: new Set([rows[3].handle]) }).map(row => row.title), ['Inbox']);
  assert.ok(sameProcessName('MSEdge.EXE', 'msedge') && !sameProcessName('msedge', 'msedgewebview2'));
});

test('the filter needs every word somewhere in the title, app or workspace', () => {
  const rows = windowRows(desk());
  assert.deepEqual(filterRows(rows, 'edge docs').map(row => row.title), ['Docs']);
  assert.deepEqual(filterRows(rows, '  ').length, 5);
  assert.deepEqual(filterRows(rows, 'chrome 12').map(row => row.title), ['Build']);
  assert.deepEqual(filterRows(rows, 'nothing'), []);
});

test('stored targets are checked before use', () => {
  assert.deepEqual(parseTarget('{"kind":"workspace","workspace":"12"}'), { kind: 'workspace', workspace: '12' });
  assert.deepEqual(parseTarget('{"kind":"process","pid":42,"name":"chrome.exe","started":1765550000123}'),
    { kind: 'process', pid: 42, name: 'chrome.exe', started: 1765550000123 });
  assert.deepEqual(parseTarget('{"kind":"process","pid":42,"name":"chrome.exe","started":"soon"}'),
    { kind: 'process', pid: 42, name: 'chrome.exe' }, 'a bad creation time leaves the app-level match');
  assert.deepEqual(parseTarget('{"kind":"all"}'), { kind: 'all' });
  for (const bad of [undefined, '', 'nope', 'null', '[]', '{"kind":"workspace","workspace":""}',
    '{"kind":"workspace","workspace":"a\\nb"}', `{"kind":"workspace","workspace":"${'9'.repeat(65)}"}`,
    '{"kind":"process","pid":-1,"name":"x"}', '{"kind":"process","pid":1.5,"name":"x"}',
    '{"kind":"process","pid":4294967296,"name":"x"}', '{"kind":"process","pid":4}', '{"kind":"window","id":"w1"}']) {
    assert.equal(parseTarget(bad), null, String(bad));
  }
});

test('Enter checks the window is still there and still on the workspace listed', () => {
  const before = windowRows(desk());
  const inbox = before[3];
  assert.deepEqual(checkChoice(before, inbox, { kind: 'workspace', workspace: '12' }), { ok: true });
  const moved: WindowRow[] = before.map(row => row.id === inbox.id ? { ...row, workspace: '13', workspaceLabel: '13' } : row);
  assert.deepEqual(checkChoice(moved, inbox, { kind: 'workspace', workspace: '12' }),
    { ok: false, reason: 'Microsoft Edge moved to workspace 13.' });
  assert.deepEqual(checkChoice(moved, inbox, { kind: 'all' }), { ok: true }, 'listing every window, a move is fine');
  assert.deepEqual(checkChoice(before.filter(row => row !== inbox), inbox, { kind: 'all' }),
    { ok: false, reason: 'Microsoft Edge closed.' });
});

test('a process row lists its own windows first and explains when it has none', () => {
  const rows = windowRows(desk());
  const edge = { kind: 'process', pid: 42, name: 'msedge.exe', started: 1765550000123 } as const;
  const inbox = rows[3];
  const own = processView(edge, { status: 'ok', handles: [inbox.handle] }, rows);
  assert.deepEqual(targetRows(rows, edge, own.match).map(row => row.title), ['Inbox']);
  assert.equal(own.note, undefined);
  assert.equal(own.offerApp, false);

  const plusHidden = processView(edge, { status: 'ok', handles: [inbox.handle, 99, 98] }, rows);
  assert.equal(plusHidden.note, '2 more not managed by GlazeWM.');

  const worker = processView(edge, { status: 'ok', handles: [] }, rows);
  assert.deepEqual(targetRows(rows, edge, worker.match), []);
  assert.equal(worker.note, 'msedge.exe (PID 42) has no windows of its own.');
  assert.ok(worker.offerApp, 'a browser worker offers the app’s windows');

  const unmanaged = processView(edge, { status: 'ok', handles: [99] }, rows);
  assert.equal(unmanaged.note, 'Its window isn’t managed by GlazeWM, so it can’t be focused from here.');
  assert.ok(unmanaged.offerApp);

  const ended = processView(edge, { status: 'gone' }, rows);
  assert.deepEqual(targetRows(rows, edge, ended.match), [], 'a reused PID never matches the new process');
  assert.equal(ended.note, 'msedge.exe (PID 42) has ended.');

  const byName = processView(edge, 'app', rows);
  assert.equal(targetRows(rows, edge, byName.match).length, 3);
  assert.match(byName.note!, /not only this process/);
  const unchecked = processView(edge, { status: 'unavailable' }, rows);
  assert.equal(targetRows(rows, edge, unchecked.match).length, 3, 'an older collector: by name, said so');
  assert.match(unchecked.note!, /couldn’t be checked/);
});

test('titles and row names', () => {
  const rows = windowRows(desk());
  assert.equal(targetTitle({ kind: 'workspace', workspace: '12' }), 'Windows on 12');
  assert.equal(targetTitle({ kind: 'workspace', workspace: '12' }, 'Mail'), 'Windows on Mail');
  assert.equal(targetTitle({ kind: 'process', pid: 4, name: 'chrome.exe' }), 'Windows of chrome.exe');
  assert.equal(targetTitle({ kind: 'all' }), 'All windows');
  assert.equal(rowLabel(rows[4], true), 'Build, Google Chrome, workspace 12, minimized');
  assert.equal(rowLabel(rows[3], false), 'Inbox, Microsoft Edge, focused');
});
