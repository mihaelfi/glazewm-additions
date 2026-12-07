import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import test from 'node:test';
import {
  networkPanelHeight, PANEL_TABS, panelHeights, PROCESS_TAB_HEIGHT, storagePanelHeight,
} from '../src/activity-panel';
import { driveCeiling, driveRateParts, driveSizeParts, formatDriveSize, mostStressed, type Drive } from '../src/drives';
import { HEAT_RAMP, heatColor, withAlpha } from '../src/heat';
import { shareText } from '../src/meters';
import type { NetworkAdapter as NetworkAdapterLike } from '../src/collector';
import {
  adapterAddresses, adapterSsid, formatLinkSpeed, formatNetworkRate, linkUse, mainNetworkAdapter, networkCeiling, networkParts,
  networkPeak, networkTotals,
} from '../src/network';
import type { NetworkOutput } from 'zebar';
import { throughputCeiling, throughputParts, withUnit } from '../src/throughput';
import { elapsedPercent, isOverdue, timerLabel, type Timer } from '../src/timer';
import { appForProcess } from '../src/workspace-apps';

const GiB = 1024 ** 3;
const TiB = 1024 ** 4;

test('heat colours follow the ramp and clamp out-of-range values', () => {
  assert.equal(heatColor(0), HEAT_RAMP[0][1]);
  assert.equal(heatColor(100), HEAT_RAMP.at(-1)![1]);
  assert.equal(heatColor(-20), heatColor(0));
  assert.equal(heatColor(250), heatColor(100));
  assert.equal(heatColor(Number.NaN), heatColor(0));
  assert.equal(heatColor(75), '#e6c75a', 'a stop is exact');
  assert.equal(withAlpha('#ff5c5c', 2), 'rgb(255 92 92 / 1)');
});

test('the heat stops the CSS uses are the ramp’s', () => {
  const css = readFileSync(join(process.cwd(), 'src', 'widget.css'), 'utf8');
  const stops = [...css.matchAll(/--heat-(\d+):\s*(#[0-9a-f]{6})/gi)];
  assert.ok(stops.length >= 3);
  for (const [, stop, color] of stops) {
    assert.equal(color.toLowerCase(), HEAT_RAMP.find(([at]) => at === Number(stop))?.[1], `--heat-${stop}`);
  }
});

test('throughput values keep three significant digits and step units at 1000', () => {
  const units = ['B/s', 'KB/s', 'MB/s'];
  assert.deepEqual(throughputParts(null, units), { value: '—', unit: '' });
  assert.deepEqual(throughputParts(0, units), { value: '0', unit: 'B/s' });
  assert.deepEqual(throughputParts(999.4, units), { value: '999', unit: 'B/s' });
  assert.deepEqual(throughputParts(999.5, units), { value: '1', unit: 'KB/s' });
  assert.deepEqual(throughputParts(123_456, units), { value: '123', unit: 'KB/s' });
  assert.deepEqual(throughputParts(5e12, units), { value: '999+', unit: 'MB/s' });
  assert.equal(withUnit({ value: '—', unit: '' }), '—');
  assert.deepEqual([1, 1.5, 3, 7, 10, 4_100].map(throughputCeiling), [1, 2, 5, 10, 10, 5_000]);
});

test('drive sizes read like Explorer', () => {
  assert.equal(formatDriveSize(9.95 * GiB), '9.9 GB');
  assert.equal(formatDriveSize(443.4 * GiB), '443 GB');
  assert.equal(formatDriveSize(3.64 * TiB), '3.6 TB');
  assert.deepEqual(driveSizeParts(16 * TiB), { value: '16.0', unit: 'TB' });
});

test('the stressed drive is the fullest one over 90 %, else the busiest one over 60 %', () => {
  const drive = (letter: string, used: number) => ({ letter, used } as Drive);
  const drives = [drive('C', 50), drive('D', 95), drive('E', 98), drive('F', 10)];
  assert.equal(mostStressed(drives, {})?.letter, 'E');
  const rates = { C: { read: 0, write: 0, busy: 70 }, F: { read: 0, write: 0, busy: 90 } };
  assert.equal(mostStressed([drives[0], drives[3]], rates)?.letter, 'F');
  assert.equal(mostStressed([drive('C', 50)], { C: { read: 0, write: 0, busy: 59 } }), undefined);
  assert.equal(driveCeiling([{ driveRates: { C: { read: 3_500, write: 10 } } }], ['C']), 5_000);
  assert.equal(driveCeiling([], ['C']), 1_000, 'at least 1 KB/s');
});

test('network rates are shown in bits and link use takes the busier direction', () => {
  assert.equal(formatNetworkRate(125_000), '1 Mb/s');
  assert.equal(formatNetworkRate(undefined), '—');
  const adapter: NetworkAdapterLike = { id: 'a', name: 'Ethernet', kind: 'ethernet', receiveLinkSpeed: 1e9, transmitLinkSpeed: 1e8 };
  assert.equal(formatLinkSpeed(adapter), '1 Gb/s');
  assert.equal(linkUse(adapter, { download: 12_500_000, upload: 6_250_000 }), 50, 'upload is half its 100 Mb/s link');
  assert.equal(linkUse({ ...adapter, receiveLinkSpeed: null, transmitLinkSpeed: null }, { download: 1, upload: 1 }), undefined);
  assert.equal(networkCeiling([], ['a']), 125, 'at least 1 kb/s');
});

test('network totals, peaks and the default adapter', () => {
  const rates = { a: { download: 100, upload: null }, b: { download: 50, upload: 20 } };
  assert.deepEqual(networkTotals(rates), { download: 150, upload: 20 });
  assert.deepEqual(networkTotals(rates, ['a']), { download: 100, upload: null }, 'a direction nobody reported');
  assert.equal(networkPeak([{ rates }, { rates: { a: { download: 400, upload: 0 } } }], ['a', 'b']), 400);
  assert.equal(networkPeak([{ rates: {} }], ['a']), undefined);

  const ethernet: NetworkAdapterLike = { id: '{AB-12}', name: 'Ethernet 2', kind: 'ethernet' };
  const wifi: NetworkAdapterLike = { id: '{CD-34}', name: 'Wi-Fi', kind: 'wifi' };
  const details = (name: string) => ({
    defaultInterface: { name, friendlyName: 'Wi-Fi' },
    defaultGateway: { ssid: 'Home' },
    interfaces: [{ name: '{cd-34}', friendlyName: 'Wi-Fi', ipv4Addresses: ['10.0.0.7'], ipv6Addresses: ['fe80::7'] }],
  }) as unknown as NetworkOutput;
  assert.equal(mainNetworkAdapter([ethernet, wifi], details('cd-34')), wifi, 'GUIDs match without braces or case');
  assert.equal(mainNetworkAdapter([wifi, ethernet], null), ethernet, 'no default route: Ethernet first');
  assert.equal(adapterSsid(wifi, details('{CD-34}')), 'Home');
  assert.equal(adapterSsid(ethernet, details('{CD-34}')), undefined);
  assert.deepEqual(adapterAddresses(wifi, details('{CD-34}')), ['10.0.0.7', 'fe80::7']);
});

test('shares stay readable at tiny values', () => {
  assert.deepEqual([0, 0.04, 4.24, 37.4, 140].map(shareText), ['0', '<0.1', '4.2', '37', '100']);
});

// The bar's stacked rate rows give the value 4.5ch and the unit 4.15ch, so neither may grow past four characters.
test('every bar rate fits the fixed-width rate columns', () => {
  const samples = [null, 0, 1, 9.99, 99.96, 999.4, 999.6, 12_345, 987_654, 1.5e9, 12.3e9, 999.9e12, 5e15];
  for (const parts of [networkParts, driveRateParts]) {
    for (const bytes of samples) {
      const { value, unit } = parts(bytes);
      assert.ok(value.length <= 4, `${bytes}: value "${value}"`);
      assert.ok(unit.length <= 4, `${bytes}: unit "${unit}"`);
    }
  }
  assert.deepEqual(networkParts(1_250_000), { value: '10', unit: 'Mb/s' });
  assert.deepEqual(networkParts(undefined), { value: '—', unit: '' });
});

test('timer labels count down, then up once overdue', () => {
  const timer: Timer = { deadlineMs: 100_000, durationSeconds: 100, alarmAtMs: null };
  assert.equal(timerLabel(timer, 0), '01:40');
  assert.equal(timerLabel(timer, 99_001), '00:01');
  assert.equal(timerLabel(timer, 103_500), '−00:03');
  assert.equal(timerLabel({ ...timer, deadlineMs: 4_000_000 }, 0), '1:06:40');
  assert.equal(elapsedPercent(timer, 50_000), 50);
  assert.ok(!isOverdue(timer, 99_999) && isOverdue(timer, 100_000));
  assert.ok(isOverdue({ ...timer, alarmAtMs: 1 }, 0), 'an alarm counts even with a clock that is behind');
});

test('Storage and Network popups fit their tiles or their Processes tab', () => {
  assert.equal(storagePanelHeight(1, 576), 272 + PANEL_TABS, 'one drive opens a compact popup');
  assert.equal(storagePanelHeight(1, 440), 336 + PANEL_TABS, 'the stacked graph has more room');
  assert.equal(storagePanelHeight(0, 576), panelHeights['storage-activity'], 'default while drives are loading');
  assert.equal(storagePanelHeight(2, 576), panelHeights['storage-activity']);
  assert.ok(storagePanelHeight(6, 576) > storagePanelHeight(5, 576));
  assert.equal(storagePanelHeight(9, 576), storagePanelHeight(6, 576), 'more drives scroll');
  assert.equal(storagePanelHeight(1, 576, 'processes'), PROCESS_TAB_HEIGHT, 'the tab shown last decides');
  assert.equal(storagePanelHeight(6, 576, 'drives'), storagePanelHeight(6, 576));
  assert.equal(networkPanelHeight(0), panelHeights['network-activity']);
  assert.equal(networkPanelHeight(5), networkPanelHeight(3));
  assert.equal(networkPanelHeight(3, 'processes'), PROCESS_TAB_HEIGHT);
});

test('workspace apps: known apps by process, initials for the rest', () => {
  assert.equal(appForProcess('chrome.exe')?.glyph !== undefined, true);
  assert.equal(appForProcess('  '), null);
  assert.equal(appForProcess('some-utility.exe')?.initials, 'SU');
  assert.equal(appForProcess('Foobar.exe')?.initials, 'FO');
  assert.equal(appForProcess('_.exe')?.initials, '?');
});
