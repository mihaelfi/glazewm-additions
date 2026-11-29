//! Logical disk throughput in bytes per second and busy time, keyed by drive letter.

use std::collections::BTreeMap;

use serde::Serialize;
use windows::{
    Win32::System::Performance::{PDH_FMT, PDH_FMT_DOUBLE, PDH_FMT_LARGE, PDH_HCOUNTER},
    core::w,
};

use crate::pdh::{Query, for_each_value};

// pdh.h flags missing from the windows bindings. Keep the rate in bytes/sec.
const PDH_FMT_NOSCALE: u32 = 0x1000;
const PDH_FMT_NOCAP100: u32 = 0x8000;
const RATE_FORMAT: PDH_FMT = PDH_FMT(PDH_FMT_LARGE.0 | PDH_FMT_NOSCALE | PDH_FMT_NOCAP100);

#[derive(Default, Serialize)]
pub struct DriveRates {
    read: Option<u64>,
    write: Option<u64>,
    /// Percent of the last second the disk was busy (100 - "% Idle Time"), like Task Manager's active time.
    busy: Option<u8>,
}

pub type Rates = BTreeMap<char, DriveRates>;

pub struct Sampler {
    query: Query,
    read: PDH_HCOUNTER,
    write: PDH_HCOUNTER,
    idle: Option<PDH_HCOUNTER>,
    buffer: Vec<u64>,
}

impl Sampler {
    pub fn new() -> Option<Self> {
        let query = Query::open()?;
        let read = query.add(w!("\\LogicalDisk(*)\\Disk Read Bytes/sec"))?;
        let write = query.add(w!("\\LogicalDisk(*)\\Disk Write Bytes/sec"))?;
        // Optional: rates still work if a system lacks the idle counter.
        let idle = query.add(w!("\\LogicalDisk(*)\\% Idle Time"));
        // The first reading is the baseline for the first one-second sample.
        query.collect();
        Some(Self {
            query,
            read,
            write,
            idle,
            buffer: Vec::new(),
        })
    }

    pub fn sample(&mut self) -> Rates {
        let mut rates = Rates::new();
        if !self.query.collect() {
            return rates;
        }

        for_each_value(self.read, RATE_FORMAT, &mut self.buffer, |name, value| {
            let rate = u64::try_from(unsafe { value.Anonymous.largeValue }).ok();
            if let Some(letter) = drive_letter(name) {
                rates.entry(letter).or_default().read = rate;
            }
        });
        for_each_value(self.write, RATE_FORMAT, &mut self.buffer, |name, value| {
            let rate = u64::try_from(unsafe { value.Anonymous.largeValue }).ok();
            if let Some(letter) = drive_letter(name) {
                rates.entry(letter).or_default().write = rate;
            }
        });
        if let Some(idle) = self.idle {
            for_each_value(idle, PDH_FMT_DOUBLE, &mut self.buffer, |name, value| {
                if let Some(letter) = drive_letter(name) {
                    rates.entry(letter).or_default().busy = busy_percent(unsafe { value.Anonymous.doubleValue });
                }
            });
        }
        rates
    }
}

fn busy_percent(idle: f64) -> Option<u8> {
    idle.is_finite().then(|| (100.0 - idle).round().clamp(0.0, 100.0) as u8)
}

fn drive_letter(instance: &str) -> Option<char> {
    match instance.as_bytes() {
        [letter, b':'] if letter.is_ascii_alphabetic() => Some(letter.to_ascii_uppercase().into()),
        _ => None,
    }
}

#[cfg(test)]
mod tests {
    use super::busy_percent;

    #[test]
    fn busy_is_the_complement_of_idle_time_within_bounds() {
        assert_eq!(busy_percent(100.0), Some(0));
        assert_eq!(busy_percent(28.6), Some(71));
        // The idle counter can drift past its bounds between samples.
        assert_eq!(busy_percent(104.0), Some(0));
        assert_eq!(busy_percent(-3.0), Some(100));
        assert_eq!(busy_percent(f64::NAN), None);
    }
}
