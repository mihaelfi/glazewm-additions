import { For, Show } from 'solid-js';
import { heatColor } from './heat';

const clamp = (value: number) => Math.max(0, Math.min(100, value));

/** Segmented 0–100 meter; lit segments take the heat colour of the value. */
export function SegmentMeter(props: { value: number | undefined; segments: number; class?: string }) {
  const lit = () => props.value === undefined ? 0 : Math.round(clamp(props.value) / 100 * props.segments);
  return (
    <span class={`segment-meter ${props.class ?? ''}`} aria-hidden="true"
      style={{ '--segment-color': heatColor(props.value ?? 0) }}>
      <For each={Array.from({ length: props.segments }, (_, index) => index)}>
        {index => <i classList={{ on: index < lit() }} />}
      </For>
    </span>
  );
}

/** Capacity ring for tight spaces (the bar), heat-coloured by fullness. */
export function CapacityRing(props: { used: number; label: string }) {
  return (
    <span class="capacity-ring" style={{ '--ring-color': heatColor(props.used) }}>
      <svg viewBox="0 0 32 32" aria-hidden="true">
        <circle class="capacity-ring-track" cx="16" cy="16" r="13" />
        <Show when={props.used > 0}>
          <circle class="capacity-ring-fill" cx="16" cy="16" r="13" pathLength="100"
            stroke-dasharray={`${clamp(props.used)} 100`} transform="rotate(-90 16 16)" />
        </Show>
      </svg>
      <small>{props.label}</small>
    </span>
  );
}

/** A value with a smaller unit, the way every popup number is shown. */
export function Quantity(props: { value: string | number; unit?: string; class?: string; color?: string }) {
  return (
    <b class={`quantity ${props.class ?? ''}`} style={props.color ? { color: props.color } : undefined}>
      {props.value}<Show when={props.unit}><small>{props.unit}</small></Show>
    </b>
  );
}

/** Share of a total, readable at tiny values: `0`, `<0.1`, `4.2`, `37`. */
export function shareText(value: number) {
  if (value <= 0) return '0';
  if (value < 0.1) return '<0.1';
  if (value < 10) return value.toFixed(1);
  return String(Math.round(Math.min(value, 100)));
}

/** A whole percentage, `37%`, or a dash when there is no value. */
export const formatPercent = (value: number | undefined) => value === undefined ? '—' : `${Math.round(value)}%`;

/** The highest value in a history, ignoring gaps; undefined when it has no values. */
export function peakOf(values: readonly (number | undefined)[]) {
  let peak: number | undefined;
  for (const value of values) {
    if (value !== undefined) peak = Math.max(peak ?? value, value);
  }
  return peak;
}
