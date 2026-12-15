import { createMemo, Show, type JSX, type ParentProps } from 'solid-js';
import type { NetworkOutput, WeatherOutput } from 'zebar';
import { batteryTitle, type BatteryInfo } from './battery';
import { BarIcon } from './bar-icon';
import type { BarSample, DriveRates, NetworkSnapshot } from './collector';
import { describeDrive, describeDriveActivity, DriveBars, DriveUsage, type Drive } from './drives';
import { keyboardFlag } from './keyboard-flag';
import {
  adapterSsid, formatNetworkRate, mainNetworkAdapter, NetworkBarRates, NetworkIcon, networkKindLabel, networkScale,
  networkTotals,
} from './network';
import type { BatteryDisplay, DriveActivityMode, LanguageDisplay } from './settings';
import { MirrorGraph } from './throughput-graph';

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

export function BatteryCard(props: { battery: BatteryInfo; display: BatteryDisplay }) {
  const percent = () => Math.round(props.battery.percent);
  const charging = () => props.battery.state === 'charging';
  const level = () => charging() ? 'charging' : percent() <= 15 ? 'critical' : percent() <= 30 ? 'low' : 'ok';
  return (
    <span class="bar-status-card battery" data-level={level()} data-display={props.display}
      title={batteryTitle(props.battery)}>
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

/** What every popup card on the bar takes: whether opening its popup failed, and its press and click handlers. */
interface PopupCardProps {
  compact: boolean;
  failed: boolean;
  onPress: () => void;
  onToggle: () => void;
}

/**
 * The storage card: per drive a capacity ring and its activity display (graph mode), or each drive's used % (compact).
 */
export function StorageCard(props: PopupCardProps & {
  drives: Drive[];
  rates: DriveRates | undefined;
  samples: readonly BarSample[];
  length: number;
  mode: (letter: string) => DriveActivityMode;
}) {
  const label = () => props.drives.map(drive => props.compact || props.mode(drive.letter) === 'none'
    ? describeDrive(drive)
    : `${describeDrive(drive)}. ${describeDriveActivity(props.rates?.[drive.letter])}`).join('. ');
  const marks = () => !props.compact && props.drives.some(drive => props.mode(drive.letter) === 'marks');
  return (
    <button
      class="metric-button storage-button tone-storage"
      classList={{ compact: props.compact }}
      aria-label={`Storage. ${label()}. Open Storage Activity`}
      aria-haspopup="dialog"
      title={props.failed ? 'Storage Activity could not open. Click to retry.'
        : `${props.drives.map(describeDrive).join('\n')}${marks() ? '\nActivity marks: reads above the line, writes below.' : ''}\nClick for details.`}
      onPointerDown={() => props.onPress()}
      onClick={() => props.onToggle()}
    >
      <BarIcon name="storage" />
      <Show when={!props.compact} fallback={<DriveUsage drives={props.drives} rates={props.rates} />}>
        <DriveBars drives={props.drives} rates={props.rates} samples={props.samples} length={props.length} mode={props.mode} />
      </Show>
    </button>
  );
}

/** The network card: the connection's icon, a download/upload graph of all adapters together (graph mode), and both rates. */
export function NetworkCard(props: PopupCardProps & {
  network: NetworkSnapshot | undefined;
  internetConnected: boolean | undefined;
  showInternetStatus: boolean;
  /** Zebar's network provider: the default connection and its SSID. */
  connection: NetworkOutput | null;
  samples: readonly BarSample[];
  length: number;
}) {
  const adapter = createMemo(() => mainNetworkAdapter(props.network?.adapters ?? [], props.connection));
  const name = () => {
    const main = adapter();
    if (!main) return props.network ? 'No active Wi-Fi or Ethernet' : 'Network data unavailable';
    return adapterSsid(main, props.connection) ?? networkKindLabel(main.kind);
  };
  // One scale for the graph: the busiest second of all adapters together.
  const ceiling = createMemo(() => networkScale(Math.max(0, ...props.samples.map(sample => {
    const totals = networkTotals(sample.networkRates);
    return Math.max(totals.download ?? 0, totals.upload ?? 0);
  }))));
  const download = () => `Download ${formatNetworkRate(props.network?.total.download)}`;
  const upload = () => `Upload ${formatNetworkRate(props.network?.total.upload)}`;
  const internetStatus = () => {
    if (props.internetConnected === undefined) return 'unknown';
    return props.internetConnected ? 'online' : 'offline';
  };
  const internetLabels = { online: 'Internet available', offline: 'No internet access', unknown: 'Internet status unavailable' };
  const internetLabel = () => props.showInternetStatus ? internetLabels[internetStatus()] : '';
  return (
    <button
      class="metric-button network-button tone-network"
      classList={{ compact: props.compact }}
      aria-haspopup="dialog"
      aria-label={`${name()}. ${internetLabel() ? `${internetLabel()}. ` : ''}${download()}. ${upload()}. Open Network Activity.`}
      title={props.failed ? 'Network Activity could not open. Click to retry.'
        : `${name()}\n${internetLabel() ? `${internetLabel()}\n` : ''}${download()} · ${upload()}\n${props.compact ? '' : 'Graph: download above the line, upload below. '}Click for details.`}
      onPointerDown={() => props.onPress()}
      onClick={() => props.onToggle()}
    >
      <span class="network-card-icon">
        <NetworkIcon kind={adapter()?.kind} />
        <Show when={props.showInternetStatus}>
          <span class="internet-status" data-status={internetStatus()} aria-hidden="true" />
        </Show>
      </span>
      <Show when={!props.compact}>
        <MirrorGraph class="network-bar-graph" compact samples={props.samples} length={props.length} ceiling={ceiling()}
          up={sample => networkTotals(sample.networkRates).download} down={sample => networkTotals(sample.networkRates).upload} />
      </Show>
      <NetworkBarRates throughput={props.network?.total} />
    </button>
  );
}
