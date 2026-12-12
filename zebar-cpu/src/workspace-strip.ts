// Keeps the displayed workspace in view on a workspace strip that overflows (roadmap W9).
// Pure helpers; bar.tsx applies them to the strip's scroll position.

/** Below this many pixels two positions count as the same (fractional layout at 125 % and 150 %). */
const EPSILON = 0.5;

/** The strip's scroll state: its scroll position, visible width and full content width, in CSS pixels. */
export interface StripMetrics {
  scrollLeft: number;
  width: number;
  contentWidth: number;
}

const maxScroll = ({ width, contentWidth }: StripMetrics) => Math.max(0, contentWidth - width);

/**
 * The scroll position that shows the item spanning `start`–`end` (content coordinates), moving as little as
 * possible. `margin` keeps a little of the neighbour in view, so a clipped-edge fade never covers the item.
 * An item already in view keeps the current position; a strip that doesn't overflow stays at the start.
 */
export function revealOffset(strip: StripMetrics, start: number, end: number, margin = 0): number {
  const max = maxScroll(strip);
  if (max <= EPSILON) return 0;
  const { width } = strip;
  const clamp = (value: number) => {
    // Near an end, go all the way, so the brand mark or the last button isn't left a few pixels short.
    const position = Math.min(max, Math.max(0, value));
    return position < margin ? 0 : position > max - margin ? max : position;
  };
  // A resize may leave the old position past the new end; the browser clamps it the same way.
  const scrollLeft = Math.min(max, Math.max(0, strip.scrollLeft));
  // Too wide to fit with its margins: line up its start.
  if (end - start + 2 * margin >= width) return clamp(Math.floor(start - Math.max(0, (width - (end - start)) / 2)));
  if (start - margin < scrollLeft - EPSILON) return clamp(Math.floor(start - margin));
  if (end + margin > scrollLeft + width + EPSILON) return clamp(Math.ceil(end + margin - width));
  return scrollLeft;
}

/** Which edges hide part of the strip, for the faint fade cues. */
export function clippedEdges(strip: StripMetrics) {
  const max = maxScroll(strip);
  return {
    start: max > EPSILON && strip.scrollLeft > EPSILON,
    end: max > EPSILON && strip.scrollLeft < max - EPSILON,
  };
}

/** Pixels per wheel line, as the metric cards scroll. */
const LINE_PIXELS = 12;

/**
 * The scroll position after a wheel turn over the strip, or `null` to leave the event alone: a horizontal (trackpad)
 * scroll keeps its native behaviour, and a strip that doesn't overflow or has no room left in that direction lets
 * the wheel through.
 */
export function wheelScroll(strip: StripMetrics, wheel: { deltaX: number; deltaY: number; deltaMode: number }): number | null {
  if (wheel.deltaX || !wheel.deltaY) return null;
  const max = maxScroll(strip);
  if (max <= EPSILON) return null;
  const pixels = wheel.deltaY * (wheel.deltaMode === 1 ? LINE_PIXELS : wheel.deltaMode === 2 ? strip.width : 1);
  if (pixels < 0 && strip.scrollLeft <= EPSILON) return null;
  if (pixels > 0 && strip.scrollLeft >= max - EPSILON) return null;
  return Math.min(max, Math.max(0, strip.scrollLeft + pixels));
}
