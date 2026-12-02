import { createMemo, Show, type JSX, type ParentProps } from 'solid-js';
import type { BatteryOutput, WeatherOutput } from 'zebar';
import { BarIcon } from './bar-icon';
import { keyboardFlag } from './keyboard-flag';
import type { BatteryDisplay, LanguageDisplay } from './settings';

/** `69` with a small `%`, or a dash. */
export function MetricValue(props: { value: number | undefined }) {
  return (
    <b class="metric-value">
      <Show when={props.value !== undefined} fallback="—">{Math.round(props.value!)}<small>%</small></Show>
    </b>
  );
}

/**
 * The RAM, CPU and GPU cards: icon, the graph passed as children (left out in compact mode), the value.
 * Pressing it opens or closes its popup.
 */
export function MetricCard(props: ParentProps<{
  icon: 'ram' | 'cpu' | 'gpu';
  compact: boolean;
  value: number | undefined;
  label: string;
  title: string;
  onPress: () => void;
  onToggle: () => void;
}>) {
  return (
    <button
      class={`metric-button ${props.icon}-button tone-${props.icon}`}
      classList={{ compact: props.compact }}
      aria-label={props.label}
      aria-haspopup="dialog"
      title={props.title}
      onPointerDown={() => props.onPress()}
      onClick={() => props.onToggle()}
    >
      <BarIcon name={props.icon} />
      <Show when={!props.compact}>{props.children}</Show>
      <MetricValue value={props.value} />
    </button>
  );
}

/** A metric card's tooltip: why it can't help, or `text`. `name` is `RAM`, `CPU` or `GPU`. */
export function metricTitle(name: string, failed: boolean, unavailable: boolean, text: string) {
  if (failed) return `${name} Activity could not open. Click to retry.`;
  if (unavailable) return `${name} data unavailable. Click for details.`;
  return `${text} Click for details.`;
}

export function BatteryCard(props: { charge: BatteryOutput; display: BatteryDisplay }) {
  const percent = () => Math.round(props.charge.chargePercent);
  const charging = () => props.charge.state === 'charging';
  const level = () => charging() ? 'charging' : percent() <= 15 ? 'critical' : percent() <= 30 ? 'low' : 'ok';
  return (
    <span class="bar-status-card battery" data-level={level()} data-display={props.display}
      title={`Battery ${percent()}%, ${props.charge.state}`}>
      <Show when={props.display !== 'number'}>
        <svg class="bar-icon battery-icon" viewBox="0 0 24 24" aria-hidden="true">
          <rect class="battery-fill" x="4" y="9" height="6" width={Math.max(1, 14 * percent() / 100)} />
          <path d="M2 7h18v10H2zm18 3h2v4h-2" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linejoin="round" />
          <Show when={charging()}><path class="battery-bolt" d="M12.5 8 9 12.5h3L10.5 16" /></Show>
        </svg>
      </Show>
      <Show when={props.display !== 'icon'}>
        <b class="metric-value">{percent()}<small>%</small></b>
      </Show>
    </span>
  );
}

export function WeatherCard(props: { forecast: WeatherOutput }) {
  return (
    <span class="bar-status-card weather" title={`Weather: ${props.forecast.status.replaceAll('_', ' ')}`}>
      <BarIcon name="thermometer" />
      {Math.round(props.forecast.celsiusTemp)}°C
    </span>
  );
}

/** The keyboard layout's language code, its region's flag, or both. */
export function LanguageCard(props: { layout: string; display: LanguageDisplay }): JSX.Element {
  const flag = createMemo(() => props.display === 'code' ? undefined : keyboardFlag(props.layout));
  const flagOnly = () => props.display === 'flag' && !!flag();
  return (
    <span class="bar-status-card input-language" classList={{ 'flag-only': flagOnly() }}
      title={`Input language: ${props.layout}`}>
      <Show when={!flagOnly()}><span>{props.layout.split('-', 1)[0].toUpperCase()}</span></Show>
      <Show when={flag()}>
        {src => <img class="keyboard-flag" src={src()} alt={flagOnly() ? props.layout : ''} />}
      </Show>
    </span>
  );
}
