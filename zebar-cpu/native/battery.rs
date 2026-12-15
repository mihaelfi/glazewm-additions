//! The battery as Windows reports it, read on every tick. Zebar's own battery provider keeps the battery's tag from
//! when it started and stops updating once that read fails (after sleep, for example); these two calls always
//! describe the battery as it is now.

use serde::Serialize;

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub enum State {
    Charging,
    Discharging,
    Full,
    /// On AC power but not charging (a charge limit, or the battery is being kept below full).
    NotCharging,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Battery {
    pub percent: u8,
    pub state: State,
    pub ac_online: Option<bool>,
    /// Windows' estimate of the time left on battery.
    pub seconds_left: Option<u32>,
    /// Time to full while charging, from the charge rate.
    pub seconds_to_full: Option<u32>,
    /// Positive while charging, negative while discharging.
    pub rate_milliwatts: Option<i32>,
}

/// `GetSystemPowerStatus`.
#[derive(Clone, Copy, Debug, Default)]
pub struct PowerStatus {
    /// 0 off, 1 on, 255 unknown.
    pub ac_line: u8,
    pub flag: u8,
    /// 255 unknown.
    pub percent: u8,
    /// Seconds, `u32::MAX` unknown.
    pub life_time: u32,
}

/// `CallNtPowerInformation(SystemBatteryState)`: every battery together.
#[derive(Clone, Copy, Debug, Default)]
pub struct BatteryState {
    pub ac_online: bool,
    pub present: bool,
    pub charging: bool,
    pub discharging: bool,
    /// mWh.
    pub max_capacity: u32,
    /// mWh.
    pub remaining_capacity: u32,
    /// mW, signed; `i32::MIN` unknown.
    pub rate: i32,
    /// Seconds, `u32::MAX` unknown.
    pub estimated_time: u32,
}

const FLAG_CHARGING: u8 = 8;
const FLAG_NO_BATTERY: u8 = 128;
const FLAG_UNKNOWN: u8 = 255;
const UNKNOWN_TIME: u32 = u32::MAX;
/// Longer than this isn't an estimate worth showing (a rate of a few mW right after plugging in).
const LONGEST_ESTIMATE: u32 = 48 * 3600;

/// The battery from what Windows reported, or `None` when there's none or Windows doesn't know its charge.
pub fn battery_from(status: Option<PowerStatus>, state: Option<BatteryState>) -> Option<Battery> {
    let flag = status.map_or(FLAG_UNKNOWN, |status| status.flag);
    if flag == FLAG_NO_BATTERY || state.is_some_and(|state| !state.present) {
        return None;
    }
    let percent = status
        .map(|status| status.percent)
        .filter(|percent| *percent <= 100)
        .or_else(|| {
            let state = state.filter(|state| state.max_capacity > 0)?;
            let ratio = f64::from(state.remaining_capacity) / f64::from(state.max_capacity);
            Some((ratio * 100.0).round().clamp(0.0, 100.0) as u8)
        })?;
    let ac_online = match status.map(|status| status.ac_line) {
        Some(0) => Some(false),
        Some(1) => Some(true),
        _ => state.map(|state| state.ac_online),
    };
    let charging = state.is_some_and(|state| state.charging) || (flag != FLAG_UNKNOWN && flag & FLAG_CHARGING != 0);
    let discharging = state.is_some_and(|state| state.discharging);
    let full = percent >= 100
        || state.is_some_and(|state| state.max_capacity > 0 && state.remaining_capacity >= state.max_capacity);
    let battery_state = if charging {
        State::Charging
    } else if discharging || ac_online != Some(true) {
        State::Discharging
    } else if full {
        State::Full
    } else {
        State::NotCharging
    };
    let rate = state.map(|state| state.rate).filter(|rate| *rate != i32::MIN && *rate != 0);
    let known = |seconds: u32| Some(seconds).filter(|seconds| *seconds != UNKNOWN_TIME && *seconds <= LONGEST_ESTIMATE);

    let seconds_left = (battery_state == State::Discharging)
        .then(|| {
            status.and_then(|status| known(status.life_time))
                .or_else(|| state.and_then(|state| known(state.estimated_time)).filter(|seconds| *seconds > 0))
        })
        .flatten();
    let seconds_to_full = match (battery_state, state, rate) {
        (State::Charging, Some(state), Some(rate)) if rate > 0 && state.max_capacity > state.remaining_capacity => {
            let missing = u64::from(state.max_capacity - state.remaining_capacity);
            u32::try_from(missing * 3600 / rate as u64).ok().and_then(known)
        }
        _ => None,
    };
    Some(Battery { percent, state: battery_state, ac_online, seconds_left, seconds_to_full, rate_milliwatts: rate })
}

/// Reads the battery now. Two cheap calls; Windows keeps these values current itself.
#[cfg(windows)]
pub fn read() -> Option<Battery> {
    use windows::Win32::System::Power::{
        CallNtPowerInformation, GetSystemPowerStatus, SYSTEM_BATTERY_STATE, SYSTEM_POWER_STATUS, SystemBatteryState,
    };

    let mut power = SYSTEM_POWER_STATUS::default();
    let status = unsafe { GetSystemPowerStatus(&mut power) }.ok().map(|()| PowerStatus {
        ac_line: power.ACLineStatus,
        flag: power.BatteryFlag,
        percent: power.BatteryLifePercent,
        life_time: power.BatteryLifeTime,
    });
    let mut battery = SYSTEM_BATTERY_STATE::default();
    let state = unsafe {
        CallNtPowerInformation(
            SystemBatteryState,
            None,
            0,
            Some((&raw mut battery).cast()),
            size_of::<SYSTEM_BATTERY_STATE>() as u32,
        )
    }
    .is_ok()
    .then_some(BatteryState {
        ac_online: battery.AcOnLine,
        present: battery.BatteryPresent,
        charging: battery.Charging,
        discharging: battery.Discharging,
        max_capacity: battery.MaxCapacity,
        remaining_capacity: battery.RemainingCapacity,
        rate: battery.Rate as i32,
        estimated_time: battery.EstimatedTime,
    });
    battery_from(status, state)
}

#[cfg(not(windows))]
pub fn read() -> Option<Battery> {
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    fn status(ac_line: u8, flag: u8, percent: u8, life_time: u32) -> Option<PowerStatus> {
        Some(PowerStatus { ac_line, flag, percent, life_time })
    }

    fn state(ac_online: bool, charging: bool, discharging: bool, remaining: u32, rate: i32) -> Option<BatteryState> {
        Some(BatteryState {
            ac_online,
            present: true,
            charging,
            discharging,
            max_capacity: 56_000,
            remaining_capacity: remaining,
            rate,
            estimated_time: UNKNOWN_TIME,
        })
    }

    #[test]
    fn no_battery_is_none() {
        assert_eq!(battery_from(status(1, FLAG_NO_BATTERY, 255, UNKNOWN_TIME), None), None);
        let absent = Some(BatteryState { present: false, ..Default::default() });
        assert_eq!(battery_from(status(1, 0, 100, UNKNOWN_TIME), absent), None, "a desktop that says 100%");
        assert_eq!(battery_from(None, None), None, "both calls failed");
        assert_eq!(battery_from(status(255, FLAG_UNKNOWN, 255, UNKNOWN_TIME), None), None, "no charge known");
    }

    #[test]
    fn discharging_uses_windows_percent_and_time_left() {
        let battery = battery_from(status(0, 2, 38, 8100), state(false, false, true, 21_295, -9_500)).unwrap();
        assert_eq!(battery, Battery {
            percent: 38,
            state: State::Discharging,
            ac_online: Some(false),
            seconds_left: Some(8100),
            seconds_to_full: None,
            rate_milliwatts: Some(-9_500),
        });
        let estimating = battery_from(status(0, 2, 38, UNKNOWN_TIME), state(false, false, true, 21_295, i32::MIN)).unwrap();
        assert_eq!((estimating.seconds_left, estimating.rate_milliwatts), (None, None), "right after unplugging");
    }

    #[test]
    fn charging_has_time_to_full() {
        let battery = battery_from(status(1, FLAG_CHARGING, 50, UNKNOWN_TIME), state(true, true, false, 28_000, 28_000));
        let battery = battery.unwrap();
        assert_eq!((battery.state, battery.ac_online), (State::Charging, Some(true)));
        assert_eq!((battery.seconds_left, battery.seconds_to_full), (None, Some(3600)));
        let trickle = battery_from(status(1, FLAG_CHARGING, 99, UNKNOWN_TIME), state(true, true, false, 55_000, 1)).unwrap();
        assert_eq!(trickle.seconds_to_full, None, "an estimate longer than two days isn't shown");
        let flag_only = battery_from(status(1, FLAG_CHARGING, 70, UNKNOWN_TIME), None).unwrap();
        assert_eq!(flag_only.state, State::Charging);
    }

    #[test]
    fn plugged_in_is_full_or_not_charging() {
        let full = battery_from(status(1, 1, 100, UNKNOWN_TIME), state(true, false, false, 56_000, 0)).unwrap();
        assert_eq!((full.state, full.rate_milliwatts), (State::Full, None));
        let held = battery_from(status(1, 1, 80, UNKNOWN_TIME), state(true, false, false, 44_800, 0)).unwrap();
        assert_eq!(held.state, State::NotCharging, "a charge limit");
        let drained = battery_from(status(1, 1, 80, UNKNOWN_TIME), state(true, false, true, 44_800, -2_000)).unwrap();
        assert_eq!(drained.state, State::Discharging, "a load bigger than the adapter");
    }

    #[test]
    fn missing_values_come_from_the_other_call() {
        let battery = battery_from(status(255, FLAG_UNKNOWN, 255, UNKNOWN_TIME), state(true, false, false, 28_000, 0)).unwrap();
        assert_eq!((battery.percent, battery.state, battery.ac_online), (50, State::NotCharging, Some(true)));
        let mut estimated = state(false, false, true, 28_000, -10_000).unwrap();
        estimated.estimated_time = 7200;
        let battery = battery_from(status(0, 0, 50, UNKNOWN_TIME), Some(estimated)).unwrap();
        assert_eq!(battery.seconds_left, Some(7200));
    }

    #[test]
    fn serializes_for_the_bar() {
        let battery = battery_from(status(1, 1, 80, UNKNOWN_TIME), state(true, false, false, 44_800, 0)).unwrap();
        assert_eq!(serde_json::to_value(&battery).unwrap(), serde_json::json!({
            "percent": 80,
            "state": "notCharging",
            "acOnline": true,
            "secondsLeft": null,
            "secondsToFull": null,
            "rateMilliwatts": null,
        }));
    }
}
