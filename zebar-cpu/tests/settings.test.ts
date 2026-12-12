import assert from 'node:assert/strict';
import test from 'node:test';
import { DEFAULT_CLOCK_FORMAT, MAX_CLOCK_FORMAT, validClockFormat } from '../src/clock';
import {
  BATTERY_DISPLAY_MODES, DEFAULT_BAR_ORDER, DEFAULT_SETTINGS, DRIVE_ACTIVITY_MODES, HISTORY_CHOICES, LANGUAGE_DISPLAY_MODES,
  MAX_BAR_HEIGHT, METRIC_DISPLAY_MODES, MIN_BAR_HEIGHT, normalizeSettings, PANEL_BAR_ITEMS, SETTINGS_SCHEMA, showsDrive,
  toggledDrives, type Settings,
} from '../src/settings';

const ALL = Array.from({ length: 26 }, (_, index) => String.fromCharCode(65 + index));
const allBut = (...hidden: string[]) => ALL.filter(letter => !hidden.includes(letter));

test('the lists the widgets type against match the shared schema', () => {
  assert.deepEqual([...DEFAULT_BAR_ORDER], SETTINGS_SCHEMA.defaults.barOrder);
  assert.deepEqual([...LANGUAGE_DISPLAY_MODES], SETTINGS_SCHEMA.modes.languageDisplay);
  assert.deepEqual([...BATTERY_DISPLAY_MODES], SETTINGS_SCHEMA.modes.batteryDisplay);
  assert.deepEqual([...METRIC_DISPLAY_MODES], SETTINGS_SCHEMA.modes.metricDisplay);
  assert.deepEqual([...DRIVE_ACTIVITY_MODES], SETTINGS_SCHEMA.modes.driveActivity);
  assert.deepEqual([...PANEL_BAR_ITEMS], Object.keys(SETTINGS_SCHEMA.defaults.metricDisplay));
  assert.equal(DEFAULT_CLOCK_FORMAT, SETTINGS_SCHEMA.defaults.clockFormat);
  assert.deepEqual(HISTORY_CHOICES, [1, 5, 10, 15]);
  assert.deepEqual([MIN_BAR_HEIGHT, MAX_BAR_HEIGHT], [34, 52]);
});

test('clock formats are checked by the same rules as the collector', () => {
  const { maxLength, valid, invalid } = SETTINGS_SCHEMA.clockFormat;
  assert.equal(MAX_CLOCK_FORMAT, maxLength);
  for (const format of [...valid, 'H'.repeat(maxLength)]) assert.ok(validClockFormat(format), JSON.stringify(format));
  for (const format of [...invalid, 'H'.repeat(maxLength + 1)]) assert.ok(!validClockFormat(format), JSON.stringify(format));
});

test('hiding a drive keeps every other letter, connected or not', () => {
  const present = ['C', 'D', 'F'];
  const hiddenD = toggledDrives(null, present, 'D', false);
  assert.deepEqual(hiddenD, allBut('D'));
  // E is unplugged: hiding F later doesn't hide it, and a new drive H still shows.
  const hiddenF = toggledDrives(hiddenD, ['C', 'D'], 'F', false);
  assert.deepEqual(hiddenF, allBut('D', 'F'));
  assert.ok(showsDrive({ ...DEFAULT_SETTINGS, drives: hiddenF }, 'H'));
  assert.ok(!showsDrive({ ...DEFAULT_SETTINGS, drives: hiddenF }, 'F'));
});

test('a hidden drive that is unplugged stays hidden when others change', () => {
  const hiddenG = toggledDrives(null, ['C', 'D', 'G'], 'G', false);
  const withoutD = toggledDrives(hiddenG, ['C', 'D'], 'D', false);
  const backToOne = toggledDrives(withoutD, ['C', 'D'], 'D', true);
  assert.deepEqual(backToOne, allBut('G'), 'showing every connected drive no longer means "all"');
  assert.equal(toggledDrives(backToOne, ['C', 'D', 'G'], 'G', true), null, 'nothing hidden is "all" again');
});

test('a list from before counts unlisted connected drives as hidden', () => {
  // Written by the older Settings: only C and D shown, with E connected at the time.
  assert.deepEqual(toggledDrives(['C', 'D'], ['C', 'D', 'E'], 'D', false), allBut('D', 'E'));
  assert.equal(toggledDrives(['C', 'D'], ['C', 'D', 'E'], 'E', true), null);
});

test('settings from the collector, an older one or the cache come out usable', () => {
  const settings = normalizeSettings({
    barHeight: 99,
    barOrder: ['gpu', 'unknown', 'ram'] as unknown as Settings['barOrder'],
    languageDisplay: 'sparkles' as Settings['languageDisplay'],
    metricDisplay: { ram: 'compact', cpu: 'bogus' } as unknown as Settings['metricDisplay'],
    clockFormat: "HH:mm 'open",
    bar: { gpu: false } as Settings['bar'],
    showInternetStatus: false,
    keepWorkspaceInView: 'yes' as unknown as boolean,
  });
  assert.equal(settings.barHeight, MAX_BAR_HEIGHT);
  assert.deepEqual(settings.barOrder.slice(0, 3), ['battery', 'gpu', 'ram'], 'older layouts keep the battery at the left');
  assert.equal(settings.barOrder.length, DEFAULT_BAR_ORDER.length);
  assert.equal(settings.languageDisplay, 'codeAndFlag');
  assert.deepEqual(settings.metricDisplay, { storage: 'graph', ram: 'compact', cpu: 'graph', gpu: 'graph', network: 'graph' });
  assert.equal(settings.clockFormat, DEFAULT_CLOCK_FORMAT);
  assert.ok(!settings.bar.gpu && settings.bar.cpu);
  assert.equal(settings.showInternetStatus, false);
  assert.equal(normalizeSettings({}).showInternetStatus, true);
  assert.equal(settings.keepWorkspaceInView, true, 'a value that is not a boolean is the default');
  assert.equal(normalizeSettings({ keepWorkspaceInView: false }).keepWorkspaceInView, false);
  assert.deepEqual(normalizeSettings({}), DEFAULT_SETTINGS);
});
