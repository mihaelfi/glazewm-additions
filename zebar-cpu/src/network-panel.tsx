import { createEffect, createMemo, For, Show } from 'solid-js';
import { render } from 'solid-js/web';
import { networkPanelHeight, resizeActivityPanel, useCloseActivityPanel } from './activity-panel';
import { GraphLegend, StatCell } from './activity-parts';
import { AdapterTile } from './adapter-tile';
import { BarIcon } from './bar-icon';
import type { NetworkAdapter } from './collector';
import { IoProcesses } from './io-processes';
import { useNetworkHistoryFeed } from './metrics-feed';
import {
  formatLinkSpeed, formatNetworkRate, mainNetworkAdapter, networkCeiling, networkKindLabel, networkParts, networkPeak,
  useNetworkDetails,
} from './network';
import { PanelHeader, PanelStatus } from './panel-header';
import { PanelSection } from './panel-section';
import { PanelTabs, usePanelTab } from './panel-tabs';
import { formatWindow, useSettings } from './settings';
import './widget.css';
import './activity-popup.css';
import './network.css';

const tabs = [
  { id: 'adapters', label: 'Adapters', icon: 'network' },
  { id: 'processes', label: 'Processes', icon: 'list' },
] as const;

function NetworkPanel() {
  const close = useCloseActivityPanel();
  const details = useNetworkDetails();
  const { settings, historySeconds: seconds, sync } = useSettings();
  const { samples, network, status, settingsVersion } = useNetworkHistoryFeed(seconds);
  createEffect(() => sync(settingsVersion()));
  const adapters = createMemo<readonly NetworkAdapter[]>(previous => network()?.adapters ?? previous, [], {
    equals: (left, right) => left.length === right.length && left.every((adapter, index) =>
      adapter.id === right[index].id && adapter.name === right[index].name && adapter.kind === right[index].kind),
  });
  // Link speeds change (Wi-Fi renegotiates), so read them from the latest snapshot.
  const live = (adapter: NetworkAdapter) => network()?.adapters.find(other => other.id === adapter.id) ?? adapter;
  const ceiling = createMemo(() => networkCeiling(samples(), adapters().map(adapter => adapter.id)));
  const totalPeak = createMemo(() => networkPeak(samples(), adapters().map(adapter => adapter.id)));
  const main = createMemo(() => mainNetworkAdapter(adapters(), details()));
  const scale = () => formatNetworkRate(ceiling());
  const [tab, selectTab] = usePanelTab('network', tabs, next => void resizeActivityPanel(networkPanelHeight(adapters().length, next))
    .catch(error => console.error('Could not resize Network', error)));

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
        <StatCell label="Download" parts={networkParts(network()?.total.download)} swatch="first" key />
        <StatCell label="Upload" parts={networkParts(network()?.total.upload)} swatch="second" />
        <StatCell label="Peak" parts={networkParts(totalPeak())} />
        <StatCell label="Adapters" parts={network() ? { value: String(adapters().length), unit: 'active' } : undefined} />
      </dl>

      <PanelTabs scope="network" label="Network views" tabs={tabs} selected={tab()} onSelect={selectTab} />

      <Show when={tab() === 'adapters'}>
        <div id="network-view-adapters" role="tabpanel" aria-labelledby="network-tab-adapters">
          <PanelSection scope="network" id="adapters" label="Adapters" class="popup-frame activity-card activity-scroll-card tile-card" detail={
            <span class="panel-section-detail graph-legends">
              <Show when={network()} fallback={'Network data unavailable'}>
                <GraphLegend first="Down" second="Up" scale={scale()} window={formatWindow(seconds())} />
              </Show>
            </span>
          }>
            <Show when={adapters().length} fallback={
              <p class="process-status" role="status">
                {network() ? 'No active Wi-Fi or Ethernet adapters.' : status() === 'starting' ? 'Waiting for network data…' : 'Network data unavailable.'}
              </p>
            }>
              <ul class="tile-list network-adapters" aria-label="Active adapters" tabIndex={0}>
                <For each={adapters()}>
                  {adapter => (
                    <AdapterTile adapter={adapter} live={live(adapter)} rates={network()?.rates[adapter.id]} details={details()}
                      samples={samples()} length={seconds()} ceiling={ceiling()} scale={scale()}
                      sharesKind={adapters().filter(other => other.kind === adapter.kind).length > 1} />
                  )}
                </For>
              </ul>
            </Show>
          </PanelSection>
        </div>
      </Show>

      <Show when={tab() === 'processes'}>
        <div id="network-view-processes" role="tabpanel" aria-labelledby="network-tab-processes">
          <IoProcesses scope="network" historySeconds={seconds()} showWindows={settings().processWindowList} />
        </div>
      </Show>
    </main>
  );
}

render(() => <NetworkPanel />, document.getElementById('root')!);
