import type { BatteryOutput } from 'zebar';

export type BatteryState = 'charging' | 'discharging' | 'full' | 'notCharging' | 'unknown';

/** The battery as the collector reads it from Windows every second. */
export interface CollectorBattery {
  percent: number;
  state: Exclude<BatteryState, 'unknown'>;
  acOnline: boolean | null;
  secondsLeft: number | null;
  secondsToFull: number | null;
  rateMilliwatts: number | null;
}

/** What the battery card shows. */
export interface BatteryInfo {
  percent: number;
  state: BatteryState;
  secondsLeft?: number;
  secondsToFull?: number;
}

/**
 * The collector's battery while its feed is live, so an old value is never shown as current: `undefined` when the
 * feed is starting, stale or unavailable, or the collector is older than the battery field.
 */
export function liveBattery(live: boolean, battery: CollectorBattery | null | undefined) {
  return live ? battery : undefined;
}

const zebarStates: Record<BatteryOutput['state'], BatteryState> = {
  charging: 'charging',
  discharging: 'discharging',
  empty: 'discharging',
  full: 'full',
  unknown: 'unknown',
};

/**
 * The battery to show: the collector's (`null` there means no battery), or Zebar's provider when the collector
 * can't say. Zebar's provider stops updating after sleep, so it's only the fallback.
 */
export function pickBattery(collector: CollectorBattery | null | undefined, zebar: BatteryOutput | null | undefined): BatteryInfo | null {
  if (collector !== undefined) {
    if (!collector) return null;
    return {
      percent: collector.percent,
      state: collector.state,
      secondsLeft: collector.secondsLeft ?? undefined,
      secondsToFull: collector.secondsToFull ?? undefined,
    };
  }
  if (!zebar) return null;
  const seconds = (ms: number | null) => ms === null || !Number.isFinite(ms) || ms <= 0 ? undefined : Math.round(ms / 1000);
  return {
    percent: zebar.chargePercent,
    state: zebarStates[zebar.state] ?? 'unknown',
    secondsLeft: seconds(zebar.timeTillEmpty),
    secondsToFull: seconds(zebar.timeTillFull),
  };
}

/** `2 h 5 min`, `45 min`, `1 h`. */
export function formatBatteryTime(seconds: number) {
  const minutes = Math.max(1, Math.round(seconds / 60));
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  if (!hours) return `${rest} min`;
  return rest ? `${hours} h ${rest} min` : `${hours} h`;
}

const stateWords: Record<BatteryState, string> = {
  charging: 'charging',
  discharging: 'discharging',
  full: 'full',
  notCharging: 'plugged in, not charging',
  unknown: 'state unknown',
};

/** The card's tooltip: `Battery 38%, discharging · 2 h 15 min left`. */
export function batteryTitle(battery: BatteryInfo) {
  const time = battery.state === 'discharging' && battery.secondsLeft !== undefined
    ? ` · ${formatBatteryTime(battery.secondsLeft)} left`
    : battery.state === 'charging' && battery.secondsToFull !== undefined
      ? ` · full in ${formatBatteryTime(battery.secondsToFull)}`
      : '';
  return `Battery ${Math.round(battery.percent)}%, ${stateWords[battery.state]}${time}`;
}
