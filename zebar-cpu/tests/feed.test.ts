import assert from 'node:assert/strict';
import test from 'node:test';
import { collectorPath, mergeSamples } from '../src/metrics-feed';

test('a poll appends new samples, keeps the window, and a fresh response replaces it', () => {
  const kept = [1, 2, 3];
  assert.deepEqual(mergeSamples(kept, [4, 5], false, 4), [2, 3, 4, 5]);
  assert.deepEqual(mergeSamples(kept, [], false, 5), [1, 2, 3]);
  assert.deepEqual(mergeSamples(kept, [7, 8, 9], true, 2), [8, 9], 'a restarted collector or a longer window');
  assert.deepEqual(kept, [1, 2, 3], 'the previous list is not changed');
});

test('the bar finds the collector next to the pack, not in dist', () => {
  assert.equal(collectorPath('C:\\Users\\me\\.glzr\\zebar\\cpu-activity\\dist\\bar.html'),
    'C:\\Users\\me\\.glzr\\zebar\\cpu-activity\\zebar-cpu-collector.exe');
  assert.equal(collectorPath('D:/packs/cpu-activity/dist/bar.html'), 'D:/packs/cpu-activity\\zebar-cpu-collector.exe');
});
