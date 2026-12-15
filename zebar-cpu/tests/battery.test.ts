import assert from 'node:assert/strict';
import test from 'node:test';
import type { BatteryOutput } from 'zebar';
import { batteryTitle, formatBatteryTime, liveBattery, pickBattery, type CollectorBattery } from '../src/battery';

const windows: CollectorBattery = {
  percent: 38, state: 'discharging', acOnline: false, secondsLeft: 8100, secondsToFull: null, rateMilliwatts: -9500,
};
const zebar = {
  chargePercent: 80, state: 'discharging', isCharging: false, timeTillEmpty: 3_600_000, timeTillFull: null,
} as BatteryOutput;

test('the collector wins while its feed is live; no battery there hides the card', () => {
  assert.deepEqual(pickBattery(liveBattery(true, windows), zebar),
    { percent: 38, state: 'discharging', secondsLeft: 8100, secondsToFull: undefined });
  assert.equal(pickBattery(liveBattery(true, null), zebar), null, 'Zebar is not asked when Windows says no battery');
});

test('a stale feed or an old collector falls back to Zebar', () => {
  assert.equal(liveBattery(false, windows), undefined, 'not live: the old reading is not shown as current');
  assert.deepEqual(pickBattery(liveBattery(false, windows), zebar),
    { percent: 80, state: 'discharging', secondsLeft: 3600, secondsToFull: undefined });
  assert.equal(pickBattery(liveBattery(true, undefined), zebar)?.percent, 80, 'a collector without the field');
  assert.equal(pickBattery(undefined, null), null, "Zebar's provider failed too");
  assert.equal(pickBattery(undefined, { ...zebar, state: 'empty', timeTillEmpty: 0 })?.secondsLeft, undefined);
});

test('the tooltip names the state and the time Windows knows', () => {
  assert.equal(batteryTitle({ percent: 38, state: 'discharging', secondsLeft: 8100 }), 'Battery 38%, discharging · 2 h 15 min left');
  assert.equal(batteryTitle({ percent: 60.4, state: 'charging', secondsToFull: 2700 }), 'Battery 60%, charging · full in 45 min');
  assert.equal(batteryTitle({ percent: 80, state: 'notCharging' }), 'Battery 80%, plugged in, not charging');
  assert.equal(batteryTitle({ percent: 100, state: 'full', secondsToFull: 60 }), 'Battery 100%, full');
  assert.equal(batteryTitle({ percent: 50, state: 'discharging' }), 'Battery 50%, discharging', 'still estimating');
});

test('battery times read as hours and minutes', () => {
  assert.equal(formatBatteryTime(20), '1 min');
  assert.equal(formatBatteryTime(3600), '1 h');
  assert.equal(formatBatteryTime(3 * 3600 + 5 * 60), '3 h 5 min');
});
