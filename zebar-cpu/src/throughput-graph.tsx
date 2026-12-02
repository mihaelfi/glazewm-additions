import { graphColor, graphDot, horizontalRule, useHistoryCanvas } from './history-graph';
import { withAlpha } from './heat';
import './throughput-graph.css';

type Rate<Sample> = (sample: Sample) => number | null | undefined;

/**
 * Two throughput series mirrored around a centre axis with one shared scale: the first
 * (read, download) above in `--c1`, the second (write, upload) below in `--c2`, both two
 * tones of the widget hue. Area fill and line; gaps where a reading is missing.
 */
export function MirrorGraph<Sample extends { sequence: number }>(props: {
  class: string;
  samples: readonly Sample[];
  /** Seconds the x axis covers; samples fill it from the right. */
  length: number;
  /** Rate at the top and bottom edges. */
  ceiling: number;
  up: Rate<Sample>;
  down: Rate<Sample>;
  compact?: boolean;
}) {
  const canvas = useHistoryCanvas((context, width, height) => {
    const compact = props.compact;
    const pad = compact ? 0.5 : 1;
    const mid = height / 2;
    const half = Math.max(1, mid - pad);
    const minimum = compact ? 1 : 1.2;
    const dotRadius = 2.2;
    const right = width - (compact ? 0.5 : dotRadius + 2);
    const latest = props.samples.at(-1)?.sequence;
    const steps = Math.max(1, props.length - 1);
    const offset = (rate: number) => rate <= 0 ? 0 : Math.max(minimum, half * Math.min(1, rate / props.ceiling));
    const ring = graphColor(context, '--graph-dot-ring', '#0a1420');

    const series = [
      { rate: props.up, sign: -1, color: graphColor(context, '--c1', '#75cfff') },
      { rate: props.down, sign: 1, color: graphColor(context, '--c2', '#a3c3d8') },
    ];
    for (const { rate, sign, color } of series) {
      if (latest === undefined) break;
      const line = new Path2D();
      const area = new Path2D();
      let run: [number, number][] = [];
      let active = false;
      let newest: [number, number] | undefined;
      const flush = () => {
        if (!run.length) return;
        const [firstX] = run[0];
        const [lastX] = run[run.length - 1];
        line.moveTo(...run[0]);
        if (run.length === 1) line.lineTo(run[0][0] + 0.01, run[0][1]);
        area.moveTo(firstX, mid);
        for (const point of run) {
          line.lineTo(...point);
          area.lineTo(...point);
        }
        area.lineTo(lastX, mid);
        area.closePath();
        run = [];
      };
      let previous: number | undefined;
      for (const sample of props.samples) {
        const age = latest - sample.sequence;
        const value = rate(sample);
        if (age > steps || value == null) {
          flush();
          previous = undefined;
          continue;
        }
        if (previous !== sample.sequence - 1) flush();
        const point: [number, number] = [right - right * age / steps, mid + sign * offset(value)];
        run.push(point);
        if (value > 0) active = true;
        if (age === 0) newest = point;
        previous = sample.sequence;
      }
      flush();

      const edge = sign < 0 ? mid - half : mid + half;
      const fill = context.createLinearGradient(0, edge, 0, mid);
      fill.addColorStop(0, withAlpha(color, 0.35));
      fill.addColorStop(1, withAlpha(color, 0.04));
      context.fillStyle = fill;
      context.fill(area);
      // An idle series stays on the axis instead of drawing over it.
      if (!active) continue;
      context.strokeStyle = color;
      context.lineWidth = compact ? 1.2 : 1.5;
      context.lineJoin = 'round';
      context.lineCap = 'round';
      context.stroke(line);
      if (newest && !compact) graphDot(context, newest[0], newest[1], dotRadius, color, ring);
    }
    horizontalRule(context, mid, width, graphColor(context, '--graph-axis', 'rgb(150 195 235 / 30%)'));
  });

  return <canvas ref={canvas} class={props.class} aria-hidden="true" />;
}
