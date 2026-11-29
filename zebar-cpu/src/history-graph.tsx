import { createEffect, createSignal, onCleanup, onMount } from 'solid-js';
import { HEAT_RAMP, heatColor, withAlpha } from './heat';

export function useHistoryCanvas(draw: (context: CanvasRenderingContext2D, width: number, height: number) => void) {
  let canvas!: HTMLCanvasElement;
  const [bounds, setBounds] = createSignal({ width: 0, height: 0 });

  onMount(() => {
    const observer = new ResizeObserver(([entry]) => {
      setBounds({ width: entry.contentRect.width, height: entry.contentRect.height });
    });
    observer.observe(canvas);
    onCleanup(() => observer.disconnect());
  });

  createEffect(() => {
    const { width, height } = bounds();
    if (!width || !height) return;

    const scale = window.devicePixelRatio || 1;
    const pixelWidth = Math.round(width * scale);
    const pixelHeight = Math.round(height * scale);
    if (canvas.width !== pixelWidth) canvas.width = pixelWidth;
    if (canvas.height !== pixelHeight) canvas.height = pixelHeight;
    const context = canvas.getContext('2d');
    if (!context) return;
    context.setTransform(scale, 0, 0, scale, 0, 0);
    context.clearRect(0, 0, width, height);
    draw(context, width, height);
  });

  return (element: HTMLCanvasElement) => { canvas = element; };
}

/** Reads a colour custom property set on the canvas or its ancestors. */
export const graphColor = (context: CanvasRenderingContext2D, name: string, fallback: string) =>
  getComputedStyle(context.canvas).getPropertyValue(name).trim() || fallback;

export function horizontalRule(context: CanvasRenderingContext2D, y: number, width: number, color: string) {
  context.fillStyle = color;
  context.fillRect(0, Math.round(y) - 0.5, width, 1);
}

/** Latest-value marker with a ring in the plot colour so it reads on top of the line. */
export function graphDot(context: CanvasRenderingContext2D, x: number, y: number, radius: number, color: string, ring: string) {
  context.beginPath();
  context.arc(x, y, radius + 1.5, 0, 2 * Math.PI);
  context.fillStyle = ring;
  context.fill();
  context.beginPath();
  context.arc(x, y, radius, 0, 2 * Math.PI);
  context.fillStyle = color;
  context.fill();
}

/**
 * A 0–100 % utilisation history: area fill and line coloured by the heat ramp, so the height and the
 * colour both say how busy it is. At most a faint mid line and a baseline.
 */
export function HistoryGraph(props: {
  values: (number | undefined)[];
  /** Seconds the x axis covers; values fill it from the right. */
  length: number;
  compact?: boolean;
}) {
  const canvas = useHistoryCanvas((context, width, height) => {
    const values = props.values;
    const compact = props.compact;
    const pad = compact ? 1.5 : 3;
    const top = pad;
    const bottom = height - pad;
    const dotRadius = compact ? 1.6 : 2.5;
    const left = 0;
    const right = width - dotRadius - 2;
    horizontalRule(context, height - 0.5, width, graphColor(context, '--graph-baseline', 'rgb(140 180 220 / 16%)'));
    if (!compact) horizontalRule(context, height / 2, width, graphColor(context, '--graph-grid', 'rgb(140 180 220 / 7%)'));

    const line = new Path2D();
    const length = Math.max(2, props.length);
    const start = length - values.length;
    let firstX: number | undefined;
    let lastPoint: { x: number; y: number; value: number } | undefined;
    values.forEach((value, index) => {
      if (value === undefined) return;
      const x = left + (right - left) * (start + index) / (length - 1);
      const y = bottom - (bottom - top) * Math.max(0, Math.min(100, value)) / 100;
      if (lastPoint) {
        line.lineTo(x, y);
      } else {
        firstX = x;
        line.moveTo(x, y);
      }
      lastPoint = { x, y, value };
    });
    if (!lastPoint || firstX === undefined) return;

    // The fill under the line takes the ramp colour of each height, fading toward 0 %.
    const area = new Path2D(line);
    area.lineTo(lastPoint.x, height);
    area.lineTo(firstX, height);
    area.closePath();
    const field = context.createLinearGradient(0, height, 0, top);
    const stroke = context.createLinearGradient(0, bottom, 0, top);
    for (const [stop, color] of HEAT_RAMP) {
      field.addColorStop(stop / 100, withAlpha(color, 0.42 * (0.06 + 0.94 * stop / 100)));
      stroke.addColorStop(stop / 100, color);
    }
    context.fillStyle = field;
    context.fill(area);

    context.strokeStyle = stroke;
    context.lineWidth = 1.5;
    context.lineJoin = 'round';
    context.lineCap = 'round';
    context.stroke(line);
    graphDot(context, lastPoint.x, lastPoint.y, dotRadius, heatColor(lastPoint.value),
      graphColor(context, '--graph-dot-ring', '#0a1420'));
  });

  return <canvas ref={canvas} class={props.compact ? 'sparkline' : 'usage-graph'} aria-hidden="true" />;
}
