// One active adapter in Network Activity: name, link speed, address and actions, its download/upload graph, and
// its rates, link use and peak.
import { createMemo, createSignal, onCleanup, Show } from 'solid-js';
import { StatCell } from './activity-parts';
import { BarIcon } from './bar-icon';
import type { NetworkAdapter, NetworkHistorySample, NetworkThroughput } from './collector';
import { openInExplorer } from './explorer';
import { heatColor } from './heat';
import { Quantity, SegmentMeter, shareText } from './meters';
import {
  adapterAddresses, adapterSsid, formatLinkSpeed, linkUse, NetworkIcon, networkKindLabel, networkParts, networkPeak,
} from './network';
import type { NetworkOutput } from 'zebar';
import { formatSpan } from './settings';
import { MirrorGraph } from './throughput-graph';

const adapterSettings = {
  wifi: { page: 'Wi-Fi Settings', uri: 'ms-settings:network-wifi' },
  ethernet: { page: 'Ethernet Settings', uri: 'ms-settings:network-ethernet' },
};
const advancedSettings = { page: 'Advanced Network Settings', uri: 'ms-settings:network-advancedsettings' };
/** How long "Copied" or an error stays beside the buttons. */
const FEEDBACK_MS = 2400;

export function AdapterTile(props: {
  adapter: NetworkAdapter;
  /** The same adapter from the latest snapshot: link speeds change as Wi-Fi renegotiates. */
  live: NetworkAdapter;
  rates: NetworkThroughput | undefined;
  /** Zebar's network provider: addresses and the SSID. */
  details: NetworkOutput | null;
  samples: readonly NetworkHistorySample[];
  /** Seconds of history the graph covers. */
  length: number;
  ceiling: number;
  scale: string;
  /** Another active adapter is the same kind, so Settings opens the page that lists both. */
  sharesKind: boolean;
}) {
  const adapter = props.adapter;
  const ssid = () => adapterSsid(adapter, props.details);
  const addresses = createMemo(() => adapterAddresses(adapter, props.details));
  const use = () => linkUse(props.live, props.rates);
  const peak = createMemo(() => networkPeak(props.samples, [adapter.id]));
  const name = adapter.name || networkKindLabel(adapter.kind);
  const target = () => props.sharesKind ? advancedSettings : adapterSettings[adapter.kind];
  const [feedback, setFeedback] = createSignal('');
  let feedbackTimer: number | undefined;
  onCleanup(() => window.clearTimeout(feedbackTimer));

  function report(message: string) {
    window.clearTimeout(feedbackTimer);
    setFeedback(message);
    feedbackTimer = window.setTimeout(() => setFeedback(''), FEEDBACK_MS);
  }

  async function copyAddress() {
    const address = addresses()[0];
    if (!address) return;
    try {
      await navigator.clipboard.writeText(address);
      report('Copied');
    } catch {
      report('Couldn’t copy IP');
    }
  }

  async function openAdapterSettings() {
    try {
      await openInExplorer(target().uri);
    } catch {
      report('Couldn’t open Settings');
    }
  }

  return (
    <li class="network-adapter popup-frame activity-tile">
      <header class="network-adapter-header">
        <NetworkIcon kind={adapter.kind} />
        <h3 title={name}>{name}</h3>
        <Show when={formatLinkSpeed(props.live)}>
          {speed => <span class="network-link-chip popup-frame" title="Link speed">{speed()}</span>}
        </Show>
        <span class="network-adapter-details">
          <Show when={addresses().length} fallback={<span>IP address unavailable</span>}>
            <span class="network-ip" title={addresses().join('\n')}>{addresses()[0]}</span>
          </Show>
          <Show when={ssid()}>{value => <span title={value()}>{value()}</span>}</Show>
        </span>
        <div class="network-adapter-actions">
          <span class="network-action-status" role="status">{feedback()}</span>
          <button type="button" class="network-adapter-action network-copy-ip"
            title={addresses().length ? 'Copy IP address' : 'IP address unavailable'}
            aria-label={`Copy IP address for ${name}`}
            disabled={!addresses().length}
            onClick={() => void copyAddress()}>
            <BarIcon name={feedback() === 'Copied' ? 'check' : 'copy'} />
          </button>
          <button type="button" class="network-adapter-action network-open-settings"
            title={`Open Windows ${target().page}`}
            aria-label={`Open Windows ${target().page} for ${name}`}
            onClick={() => void openAdapterSettings()}>
            <BarIcon name="external" />
          </button>
        </div>
      </header>
      <div class="network-adapter-telemetry">
        <div class="network-adapter-plot">
          <div class="network-adapter-graph">
            <MirrorGraph class="tile-graph" samples={props.samples} length={props.length} ceiling={props.ceiling}
              up={sample => sample.rates?.[adapter.id]?.download}
              down={sample => sample.rates?.[adapter.id]?.upload} />
            <span class="graph-corner">{props.scale}</span>
          </div>
          <div class="network-adapter-time" aria-hidden="true">
            <span>−{formatSpan(props.length)}</span><span>−{formatSpan(props.length / 2)}</span><span>now</span>
          </div>
        </div>
        <dl class="network-adapter-rates">
          <StatCell label="Down" parts={networkParts(props.rates?.download)} swatch="first" />
          <StatCell label="Up" parts={networkParts(props.rates?.upload)} swatch="second" />
          <Show when={use() !== undefined}>
            <div class="network-link-use" title="Current rate as a share of the link speed">
              <dt>Link use</dt>
              <dd><Quantity value={shareText(use()!)} unit="%" color={heatColor(use()!)} /></dd>
              <SegmentMeter class="tile-meter" value={use()} segments={10} />
            </div>
          </Show>
          <StatCell label="Peak" parts={networkParts(peak())} />
        </dl>
      </div>
    </li>
  );
}
