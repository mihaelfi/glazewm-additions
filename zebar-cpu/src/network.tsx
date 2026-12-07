import { createSignal, Match, onCleanup, Switch } from 'solid-js';
import { createProvider, type NetworkOutput } from 'zebar';
import type { NetworkAdapter, NetworkKind, NetworkRates, NetworkThroughput } from './collector';
import { RateRow } from './rate-rows';
import { throughputCeiling, throughputParts, withUnit } from './throughput';

const units = ['b/s', 'kb/s', 'Mb/s', 'Gb/s', 'Tb/s'];
/** Bytes per second shown as bits per second. */
export const networkParts = (bytes: number | null | undefined) => throughputParts(bytes == null ? bytes : bytes * 8, units);
export const formatNetworkRate = (bytes: number | null | undefined) => withUnit(networkParts(bytes));

/** 1 Gb/s, or undefined when the driver doesn't report a speed. */
export function formatLinkSpeed(adapter: NetworkAdapter) {
  const bits = Math.max(adapter.receiveLinkSpeed ?? 0, adapter.transmitLinkSpeed ?? 0);
  return bits ? withUnit(throughputParts(bits, units)) : undefined;
}

/** The busier direction as a percentage of its link speed. */
export function linkUse(adapter: NetworkAdapter, rates: NetworkThroughput | undefined) {
  const share = (bytes: number | null | undefined, bits: number | null | undefined) =>
    bytes == null || !bits ? undefined : bytes * 8 / bits * 100;
  const download = share(rates?.download, adapter.receiveLinkSpeed);
  const upload = share(rates?.upload, adapter.transmitLinkSpeed);
  return download === undefined && upload === undefined ? undefined : Math.max(download ?? 0, upload ?? 0);
}

/** Shared scale for network graphs in bytes per second: at least 1 kb/s, rounded up to 1, 2 or 5 bits. */
export const networkScale = (peakBytes: number) => throughputCeiling(Math.max(125, peakBytes) * 8) / 8;

/** The scale for per-adapter graphs: the busiest second of any one adapter in either direction. */
export function networkCeiling(samples: readonly { rates?: NetworkRates }[], ids: readonly string[]) {
  let peak = 0;
  for (const sample of samples) {
    for (const id of ids) {
      const rates = sample.rates?.[id];
      peak = Math.max(peak, rates?.download ?? 0, rates?.upload ?? 0);
    }
  }
  return networkScale(peak);
}

/** Download and upload summed over the adapters in `ids` (all of them when left out); a direction no adapter
 * reported is undefined. */
export function networkTotals(rates: NetworkRates | undefined, ids?: readonly string[]): NetworkThroughput {
  let download: number | null = null;
  let upload: number | null = null;
  for (const id of ids ?? Object.keys(rates ?? {})) {
    const rate = rates?.[id];
    if (rate?.download != null) download = (download ?? 0) + rate.download;
    if (rate?.upload != null) upload = (upload ?? 0) + rate.upload;
  }
  return { download, upload };
}

/** The busiest second in the window, download or upload, of the adapters in `ids` together; undefined with no data. */
export function networkPeak(samples: readonly { rates?: NetworkRates }[], ids: readonly string[]) {
  let peak: number | undefined;
  for (const sample of samples) {
    const { download, upload } = networkTotals(sample.rates, ids);
    if (download != null || upload != null) peak = Math.max(peak ?? 0, download ?? 0, upload ?? 0);
  }
  return peak;
}
export const networkKindLabel = (kind: NetworkKind) => kind === 'wifi' ? 'Wi-Fi' : 'Ethernet';

export function useNetworkDetails() {
  // Use Zebar's existing network provider for connection metadata. Throughput
  // comes from the shared collector, including when both views are open.
  const provider = createProvider({ type: 'network' });
  const [details, setDetails] = createSignal(provider.output);
  provider.onOutput(setDetails);
  onCleanup(() => { void provider.stop(); });
  return details;
}

function matchesAdapter(adapter: NetworkAdapter, detail: NetworkOutput['defaultInterface']) {
  if (!detail) return false;
  const guid = (name: string) => name.replace(/[{}]/g, '').toLowerCase();
  return guid(adapter.id) === guid(detail.name)
    || adapter.name === detail.friendlyName
    || adapter.name === detail.name;
}

export function mainNetworkAdapter(adapters: readonly NetworkAdapter[], details: NetworkOutput | null) {
  return adapters.find(adapter => matchesAdapter(adapter, details?.defaultInterface ?? null))
    ?? adapters.find(adapter => adapter.kind === 'ethernet')
    ?? adapters[0];
}

export function adapterSsid(adapter: NetworkAdapter, details: NetworkOutput | null) {
  return adapter.kind === 'wifi' && matchesAdapter(adapter, details?.defaultInterface ?? null)
    ? details?.defaultGateway?.ssid ?? undefined
    : undefined;
}

export function adapterAddresses(adapter: NetworkAdapter, details: NetworkOutput | null) {
  const detail = details?.interfaces.find(candidate => matchesAdapter(adapter, candidate));
  return detail ? [...detail.ipv4Addresses, ...detail.ipv6Addresses] : [];
}

export function NetworkIcon(props: { kind?: NetworkKind }) {
  return (
    <svg class="network-icon" data-kind={props.kind ?? 'disconnected'} viewBox="0 0 24 24"
      fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <Switch>
        <Match when={props.kind === 'wifi'}>
          <path d="M3 8.5a14 14 0 0 1 18 0M6.4 12a8.9 8.9 0 0 1 11.2 0m-7.8 3.6a4 4 0 0 1 4.4 0M12 19h.01" />
        </Match>
        <Match when={props.kind === 'ethernet'}>
          <path d="M4 6h16v11h-5v3H9v-3H4zM8 6v4m4-4v4m4-4v4" />
        </Match>
        <Match when={!props.kind}>
          <circle cx="12" cy="12" r="8" /><path d="m6.4 6.4 11.2 11.2" />
        </Match>
      </Switch>
    </svg>
  );
}

/** Download above upload on the bar, laid out like a drive's Live rates. */
export function NetworkBarRates(props: { throughput?: NetworkThroughput }) {
  return (
    <span class="bar-rates" aria-hidden="true">
      <RateRow label="↓" bytes={props.throughput?.download} parts={networkParts} labelClass="rate-down" />
      <RateRow label="↑" bytes={props.throughput?.upload} parts={networkParts} second labelClass="rate-up" />
    </span>
  );
}
