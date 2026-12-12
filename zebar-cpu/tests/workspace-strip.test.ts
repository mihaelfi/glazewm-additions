import assert from 'node:assert/strict';
import test from 'node:test';
import { clippedEdges, revealOffset, wheelScroll } from '../src/workspace-strip';

const strip = (scrollLeft: number, width: number, contentWidth: number) => ({ scrollLeft, width, contentWidth });

test('a strip that fits never scrolls', () => {
  assert.equal(revealOffset(strip(0, 300, 300), 250, 290, 16), 0);
  assert.equal(revealOffset(strip(0, 300, 300.4), 250, 300.4, 16), 0, 'fractional overflow under half a pixel');
  assert.deepEqual(clippedEdges(strip(0, 300, 300)), { start: false, end: false });
  assert.equal(wheelScroll(strip(0, 300, 300), { deltaX: 0, deltaY: 100, deltaMode: 0 }), null);
});

test('an item in view keeps a manual scroll position', () => {
  assert.equal(revealOffset(strip(120, 144, 931), 150, 210, 16), 120);
});

test('reveals a clipped item by the smallest offset, with its margin', () => {
  // The last workspace (871.4–939.4 at 150 %) on a 144 px strip of 931 px content: scroll to the end.
  assert.equal(revealOffset(strip(0, 144, 931), 863.4, 931, 16), 787);
  // A clipped final item part-way: only enough to show it and the margin, rounded up so no sliver stays hidden.
  assert.equal(revealOffset(strip(0, 300, 900), 280.3, 340.7, 16), 57);
  // Back to the first: scroll left, rounded down, and all the way when that's within the margin of the start.
  assert.equal(revealOffset(strip(787, 144, 931), 127.2, 194.9, 16), 111);
  assert.equal(revealOffset(strip(787, 144, 931), 27.2, 94.9, 16), 0, 'shows the brand mark too');
  assert.equal(revealOffset(strip(787, 144, 931), 8, 60, 16), 0, 'never past the start');
  assert.equal(revealOffset(strip(0, 144, 931), 840, 920, 16), 787, 'within the margin of the end: the end');
});

test('an item wider than the strip lines up its start', () => {
  assert.equal(revealOffset(strip(0, 100, 900), 400, 520, 16), 400);
  assert.equal(revealOffset(strip(0, 100, 900), 400, 490, 16), 395, 'centred when only the margins do not fit');
});

test('after a resize the same item needs a different offset', () => {
  assert.equal(revealOffset(strip(787, 144, 931), 863.4, 931, 16), 787);
  assert.equal(revealOffset(strip(787, 616, 931), 863.4, 931, 16), 315, 'the strip grew: clamped to the new end');
  assert.equal(revealOffset(strip(315, 616, 931), 27.2, 94.9, 16), 0);
});

test('clipped edges follow the scroll position', () => {
  assert.deepEqual(clippedEdges(strip(0, 144, 931)), { start: false, end: true });
  assert.deepEqual(clippedEdges(strip(300, 144, 931)), { start: true, end: true });
  assert.deepEqual(clippedEdges(strip(786.6, 144, 931)), { start: true, end: false });
});

test('the vertical wheel scrolls sideways only with room in that direction', () => {
  const wheel = (deltaY: number, deltaMode = 0, deltaX = 0) => ({ deltaX, deltaY, deltaMode });
  assert.equal(wheelScroll(strip(0, 144, 931), wheel(100)), 100);
  assert.equal(wheelScroll(strip(0, 144, 931), wheel(3, 1)), 36, 'lines are 12 px');
  assert.equal(wheelScroll(strip(0, 144, 931), wheel(1, 2)), 144, 'a page is the strip');
  assert.equal(wheelScroll(strip(780, 144, 931), wheel(100)), 787, 'clamped to the end');
  assert.equal(wheelScroll(strip(787, 144, 931), wheel(100)), null, 'at the end the wheel passes through');
  assert.equal(wheelScroll(strip(0, 144, 931), wheel(-100)), null, 'at the start too');
  assert.equal(wheelScroll(strip(100, 144, 931), wheel(-30)), 70);
  assert.equal(wheelScroll(strip(100, 144, 931), wheel(10, 0, 20)), null, 'a trackpad keeps its own scrolling');
});
