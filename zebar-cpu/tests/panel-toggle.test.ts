import assert from 'node:assert/strict';
import test from 'node:test';
import { createPanelToggle, type PanelMessage, type PanelName } from '../src/activity-panel';

/** A toggle with a hand-set clock; panels that answer "close" with "closed" unless `answers` is false. */
function setup(options: { answers?: boolean } = {}) {
  let now = 1000;
  const opened: PanelName[] = [];
  const posted: PanelMessage[] = [];
  let release: (() => void) | undefined;
  const toggle = createPanelToggle({
    now: () => now,
    post: message => {
      posted.push(message);
      if (options.answers !== false) queueMicrotask(() => toggle.receive({ type: 'closed', name: message.name }));
    },
    open: async name => {
      opened.push(name);
      if (holdOpen) await new Promise<void>(resolve => { release = resolve; });
    },
  });
  let holdOpen = false;
  return {
    toggle, opened, posted,
    at: (ms: number) => { now = ms; },
    hold: () => { holdOpen = true; },
    release: () => release?.(),
    click: (name: PanelName) => { toggle.press(name); return toggle.toggle(name); },
  };
}

test('a click opens a closed panel and the next click closes it', async () => {
  const bar = setup();
  await bar.click('cpu-activity');
  assert.deepEqual(bar.opened, ['cpu-activity']);
  await bar.click('cpu-activity');
  assert.deepEqual(bar.posted, [{ type: 'close', name: 'cpu-activity' }]);
  assert.deepEqual(bar.opened, ['cpu-activity'], 'closed, not opened again');
  bar.at(3000);
  await bar.click('cpu-activity');
  assert.deepEqual(bar.opened, ['cpu-activity', 'cpu-activity'], 'a third click opens it again');
});

test('a panel that closed on blur just before the click is not reopened by it', async () => {
  const bar = setup();
  await bar.click('ram-activity');
  bar.at(5000);
  bar.toggle.receive({ type: 'closed', name: 'ram-activity' });
  bar.at(5300);
  await bar.click('ram-activity');
  assert.deepEqual(bar.opened, ['ram-activity'], 'the click that took focus closed it');
  bar.at(7000);
  await bar.click('ram-activity');
  assert.equal(bar.opened.length, 2, 'a later click opens it');
});

test('a panel that went away without saying so opens again with one click', async () => {
  const bar = setup({ answers: false });
  await bar.click('gpu-activity');
  await bar.click('gpu-activity');
  assert.deepEqual(bar.opened, ['gpu-activity', 'gpu-activity']);
});

test('the keyboard toggles by the known state, and a second click while opening is ignored', async () => {
  const bar = setup();
  await bar.toggle.toggle('clock');
  await bar.toggle.toggle('clock');
  assert.deepEqual(bar.posted, [{ type: 'close', name: 'clock' }]);

  bar.hold();
  const first = bar.click('settings');
  await bar.click('network-activity');
  bar.release();
  await first;
  assert.deepEqual(bar.opened, ['clock', 'settings']);
});
