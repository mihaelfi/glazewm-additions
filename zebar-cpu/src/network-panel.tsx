import { createEffect, createMemo, createSignal, For, onCleanup, Show } from 'solid-js';
import { render } from 'solid-js/web';
import { networkPanelHeight, resizeActivityPanel, useCloseActivityPanel } from './activity-panel';
import { BarIcon } from './bar-icon';
import { openInExplorer } from './explorer';
import { IoProcesses } from './io-processes';
import { heatColor } from './heat';
import { Quantity, SegmentMeter, shareText } from './meters';
import type { NetworkAdapter, NetworkHistorySample } from './collector';
import { useNetworkHistoryFeed } from './metrics-feed';
import {
  adapterAddresses, adapterSsid, formatLinkSpeed, formatNetworkRate, linkUse, mainNetworkAdapter, networkCeiling,
  NetworkIcon, networkKindLabel, networkParts, useNetworkDetails,
} from './network';
import { PanelHeader, PanelStatus } from './panel-header';
import { PanelSection } from './panel-section';
import { PanelTabs, usePanelTab } from './panel-tabs';
import { formatWindow, useSettings } from './settings';
import { MirrorGraph } from './throughput-graph';
import './widget.css';
import './activity-popup.css';
import './network.css';

const adapterSettings = {
  wifi: { page: 'Wi-Fi Settings', uri: 'ms-settings:network-wifi' },
  ethernet: { page: 'Ethernet Settings', uri: 'ms-settings:network-ethernet' },
};
const advancedSettings = { page: 'Advanced Network Settings', uri: 'ms-settings:network-advancedsettings' };

/** `1 min`, `30 s`, `2.5 min`. */
const ago = (seconds: number) => seconds >= 60 ? `${Number((seconds / 60).toFixed(1))} min` : `${Math.round(seconds)} s`;

/** Highest download or upload rate in the window, in bytes per second. */
function peakRate(samples: readonly NetworkHistorySample[], ids: readonly string[]) {
  let peak: number | undefined;
  for (const sample of samples) {
    let download = 0;
    let upload = 0;
    let seen = false;
    for (const id of ids) {
      const rate = sample.rates?.[id];
      if (rate?.download != null) { download += rate.download; seen = true; }
      if (rate?.upload != null) { upload += rate.upload; seen = true; }
    }
    if (seen) peak = Math.max(peak ?? 0, download, upload);
  }
  return peak;
}

const tabs = [
  { id: 'adapters', label: 'Adapters', icon: 'network' },
  { id: 'processes', label: 'Processes', icon: 'list' },
] as const;

function NetworkPanel() {
  const close = useCloseActivityPanel();
  const details = useNetworkDetails();
  const { settings, sync } = useSettings();
  const seconds = () => settings().historyMinutes * 60;
  const { samples, network, status, settingsVersion } = useNetworkHistoryFeed(seconds);
  createEffect(() => sync(settingsVersion()));
  const adapters = createMemo<readonly NetworkAdapter[]>(previous => network()?.adapters ?? previous, [], {
    equals: (left, right) => left.length === right.length && left.every((adapter, index) =>
      adapter.id === right[index].id && adapter.name === right[index].name && adapter.kind === right[index].kind),
  });
  // Link speeds change (Wi-Fi renegotiates), so read them from the latest snapshot.
  const live = (adapter: NetworkAdapter) => network()?.adapters.find(other => other.id === adapter.id) ?? adapter;
  const ceiling = createMemo(() => networkCeiling(samples(), adapters().map(adapter => adapter.id)));
  const totalPeak = createMemo(() => peakRate(samples(), adapters().map(adapter => adapter.id)));
  const main = createMemo(() => mainNetworkAdapter(adapters(), details()));
  const scale = () => formatNetworkRate(ceiling());
  const [tab, setTab] = usePanelTab('network', tabs);
  function selectTab(next: (typeof tabs)[number]['id']) {
    setTab(next);
    void resizeActivityPanel(networkPanelHeight(adapters().length, next))
      .catch(error => console.error('Could not resize Network', error));
  }

  const stat = (label: string, parts: () => { value: string; unit: string }, options: { swatch?: 'first' | 'second'; key?: boolean } = {}) => (
    <div classList={{ key: options.key }}>
      <dt><Show when={options.swatch}><i class="swatch" classList={{ second: options.swatch === 'second' }} /></Show>{label}</dt>
      <dd><Quantity value={parts().value} unit={parts().unit} /></dd>
    </div>
  );

  return (
    <main class="panel popup-frame activity-popup network-panel tone-network" aria-labelledby="network-title">
      <PanelHeader id="network-title" title="Network Activity" onClose={close} icon={<BarIcon name="network" />} status={
        <Show when={main()} fallback={<Show when={network()}><PanelStatus>No active connection</PanelStatus></Show>}>
          {adapter => (
            <PanelStatus title="Connection Windows uses by default">
              <i class="ok-dot" aria-hidden="true" />
              {adapter().name || networkKindLabel(adapter().kind)}
              <Show when={formatLinkSpeed(live(adapter()))}>{speed => <> · {speed()}</>}</Show>
            </PanelStatus>
          )}
        </Show>
      } />

      <dl class="popup-frame activity-stats" aria-label="All active adapters">
        {stat('Download', () => networkParts(network()?.total.download), { swatch: 'first', key: true })}
        {stat('Upload', () => networkParts(network()?.total.upload), { swatch: 'second' })}
        {stat('Peak', () => networkParts(totalPeak()))}
        {stat('Adapters', () => network() ? { value: String(adapters().length), unit: 'active' } : { value: '—', unit: '' })}
      </dl>

      <PanelTabs scope="network" label="Network views" tabs={tabs} selected={tab()} onSelect={selectTab} />

      <Show when={tab() === 'adapters'}>
        <div id="network-view-adapters" role="tabpanel" aria-labelledby="network-tab-adapters">
          <PanelSection scope="network" id="adapters" label="Adapters" class="popup-frame activity-card activity-scroll-card" detail={
            <span class="panel-section-detail graph-legends">
              <Show when={network()} fallback={'Network data unavailable'}>
                <span class="graph-legend"><i class="swatch" />Down</span>
                <span class="graph-legend"><i class="swatch second" />Up</span>
                <span class="graph-scale">±{scale()} · {formatWindow(seconds())}</span>
              </Show>
            </span>
          }>
            <Show when={adapters().length} fallback={
              <p class="process-status" role="status">
                {network() ? 'No active Wi-Fi or Ethernet adapters.' : status() === 'starting' ? 'Waiting for network data…' : 'Network data unavailable.'}
              </p>
            }>
              <ul class="network-adapters" aria-label="Active adapters" tabIndex={0}>
                <For each={adapters()}>
                  {adapter => {
                    const ssid = () => adapterSsid(adapter, details());
                    const addresses = createMemo(() => adapterAddresses(adapter, details()));
                    const rates = () => network()?.rates[adapter.id];
                    const use = () => linkUse(live(adapter), rates());
                    const peak = createMemo(() => peakRate(samples(), [adapter.id]));
                    const name = adapter.name || networkKindLabel(adapter.kind);
                    const target = () => adapters().filter(other => other.kind === adapter.kind).length > 1
                      ? advancedSettings : adapterSettings[adapter.kind];
                    const [feedback, setFeedback] = createSignal('');
                    let feedbackTimer: number | undefined;
                    onCleanup(() => window.clearTimeout(feedbackTimer));

                    function report(message: string) {
                      window.clearTimeout(feedbackTimer);
                      setFeedback(message);
                      feedbackTimer = window.setTimeout(() => setFeedback(''), 2400);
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

                    const rate = (label: string, bytes: () => number | null | undefined, swatch: 'first' | 'second') => {
                      const parts = () => networkParts(bytes());
                      return (
                        <div>
                          <dt><i class="swatch" classList={{ second: swatch === 'second' }} />{label}</dt>
                          <dd><Quantity value={parts().value} unit={parts().unit} /></dd>
                        </div>
                      );
                    };

                    return (
                      <li class="network-adapter popup-frame activity-tile">
                        <header class="network-adapter-header">
                          <NetworkIcon kind={adapter.kind} />
                          <h3 title={name}>{name}</h3>
                          <Show when={formatLinkSpeed(live(adapter))}>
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
                              <MirrorGraph class="network-history-graph" samples={samples()} length={seconds()} ceiling={ceiling()}
                                up={sample => sample.rates?.[adapter.id]?.download}
                                down={sample => sample.rates?.[adapter.id]?.upload} />
                              <span class="graph-corner">{scale()}</span>
                            </div>
                            <div class="network-adapter-time" aria-hidden="true">
                              <span>−{ago(seconds())}</span><span>−{ago(seconds() / 2)}</span><span>now</span>
                            </div>
                          </div>
                          <dl class="network-adapter-rates">
                            {rate('Down', () => rates()?.download, 'first')}
                            {rate('Up', () => rates()?.upload, 'second')}
                            <Show when={use() !== undefined}>
                              <div class="network-link-use" title="Current rate as a share of the link speed">
                                <dt>Link use</dt>
                                <dd><Quantity value={shareText(use()!)} unit="%" color={heatColor(use()!)} /></dd>
                                <SegmentMeter value={use()} segments={10} />
                              </div>
                            </Show>
                            <div>
                              <dt>Peak</dt>
                              <dd><Quantity value={networkParts(peak()).value} unit={networkParts(peak()).unit} /></dd>
                            </div>
                          </dl>
                        </div>
                      </li>
                    );
                  }}
                </For>
              </ul>
            </Show>
          </PanelSection>
        </div>
      </Show>

      <Show when={tab() === 'processes'}>
        <div id="network-view-processes" role="tabpanel" aria-labelledby="network-tab-processes">
          <IoProcesses scope="network" historySeconds={seconds()} />
        </div>
      </Show>
    </main>
  );
}

render(() => <NetworkPanel />, document.getElementById('root')!);
