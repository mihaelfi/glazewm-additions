// The one heat ramp for every utilisation and fullness value (CPU, RAM, GPU, drive fullness and busy time,
// network link use), 0 to 100 %.
export const HEAT_RAMP: readonly (readonly [stop: number, color: string])[] = [
  [0, '#2b6cb0'],
  [35, '#3fa7e0'],
  [55, '#5fd4d0'],
  [75, '#e6c75a'],
  [88, '#f08c4a'],
  [100, '#ff5c5c'],
];

/** Drives that need attention: nearly full, or busy most of the time. */
export const STRESS_FULL = 90;
export const STRESS_BUSY = 60;

const channels = (hex: string) => [1, 3, 5].map(index => parseInt(hex.slice(index, index + 2), 16));
const toHex = (values: number[]) => `#${values.map(value => Math.round(value).toString(16).padStart(2, '0')).join('')}`;

const table = Array.from({ length: 101 }, (_, value) => {
  const next = HEAT_RAMP.findIndex(([stop]) => stop >= value);
  if (next <= 0) return HEAT_RAMP[0][1];
  const [fromStop, fromColor] = HEAT_RAMP[next - 1];
  const [toStop, toColor] = HEAT_RAMP[next];
  const fraction = (value - fromStop) / (toStop - fromStop);
  const from = channels(fromColor);
  const to = channels(toColor);
  return toHex(from.map((channel, index) => channel + (to[index] - channel) * fraction));
});

/** Ramp colour of a 0–100 value, as `#rrggbb`. */
export const heatColor = (value: number) => table[Math.round(Math.max(0, Math.min(100, value || 0)))];

/** `#rrggbb` with an alpha, for canvas gradients. */
export function withAlpha(hex: string, alpha: number) {
  const [red, green, blue] = channels(hex.trim());
  return `rgb(${red} ${green} ${blue} / ${Math.max(0, Math.min(1, alpha))})`;
}
