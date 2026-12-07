import assert from 'node:assert/strict';
import test from 'node:test';
import { pick, splitTitle, type IoProcess } from '../src/io-processes';
import { topProcesses } from '../src/process-history';

const io = (pid: number, read: number, write: number): IoProcess => ({
  name: `${pid}.exe`, pid,
  current: read + write, average: (read + write) / 2, peak: (read + write) * 2,
  currentRead: read, currentWrite: write, averageRead: read / 2, averageWrite: write / 2, peakRead: read * 2, peakWrite: write * 3,
});

test('process lists sort by the chosen column, ties by average, and keep the top rows', () => {
  const list = [io(1, 100, 0), io(2, 0, 300), io(3, 50, 50)];
  assert.deepEqual(topProcesses(list, 'average', 2).map(process => process.pid), [2, 1]);
  assert.deepEqual(topProcesses(list, 'peak', 5).map(process => process.pid), [2, 1, 3]);
  const tied = [{ ...io(4, 10, 0), current: 9 }, { ...io(5, 30, 0), current: 9 }];
  assert.deepEqual(topProcesses(tied, 'current', 2).map(process => process.pid), [5, 4], 'equal Now: higher average first');
  const extra = { label: 'Dedicated', title: '', value: (process: IoProcess) => -process.pid, format: String };
  assert.deepEqual(topProcesses(list, 'extra', 3, extra).map(process => process.pid), [1, 2, 3]);
  assert.equal(list[0].pid, 1, 'the input is not reordered');
});

test('the I/O list shows totals, reads or writes, and splits each value in its tooltip', () => {
  const process = io(7, 4000, 1000);
  assert.equal(pick(process, 'total'), process);
  assert.deepEqual([pick(process, 'read').current, pick(process, 'read').peak], [4000, 8000]);
  assert.deepEqual([pick(process, 'write').average, pick(process, 'write').peak], [500, 3000]);
  assert.equal(splitTitle(process, 'current'), 'Read 4 KB/s · Write 1 KB/s');
  assert.equal(splitTitle(process, 'peak'), 'Busiest second of each · Read 8 KB/s · Write 3 KB/s');
});
