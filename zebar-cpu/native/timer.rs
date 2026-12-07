use std::{
    path::PathBuf,
    time::{Duration, Instant, SystemTime, UNIX_EPOCH},
};

use serde::{Deserialize, Serialize};

use crate::state_file;

const MAX_SECONDS: u64 = 1_000 * 60 * 60 - 1;
const CHIME_INTERVAL: Duration = Duration::from_secs(4);

#[derive(Clone, Copy, Debug, PartialEq, Eq, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Timer {
    deadline_ms: u64,
    duration_seconds: u64,
    alarm_at_ms: Option<u64>,
}

pub struct TimerStore {
    path: Option<PathBuf>,
    pub active: Option<Timer>,
    next_chime_at: Option<Instant>,
}

/// The two clocks the timer reads: wall time for deadlines, a monotonic one for repeats.
#[derive(Clone, Copy)]
struct Now {
    ms: u64,
    instant: Instant,
}

impl Now {
    fn real() -> Self {
        let ms = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_millis() as u64;
        Self { ms, instant: Instant::now() }
    }
}

impl TimerStore {
    pub fn load() -> Self {
        Self::open(state_file::beside_executable("timer.json"))
    }

    #[cfg(test)]
    pub fn at(path: PathBuf) -> Self {
        Self::open(Some(path))
    }

    fn open(path: Option<PathBuf>) -> Self {
        let active = state_file::read::<Timer>(path.as_deref()).filter(|timer| {
            (1..=MAX_SECONDS).contains(&timer.duration_seconds)
                && (1..=8_640_000_000_000_000).contains(&timer.deadline_ms)
        });
        Self {
            path,
            active,
            next_chime_at: None,
        }
    }

    pub fn start(&mut self, seconds: Option<u64>) -> Result<(), u16> {
        self.start_at(seconds, Now::real())
    }

    fn start_at(&mut self, seconds: Option<u64>, now: Now) -> Result<(), u16> {
        let seconds = seconds
            .filter(|seconds| (1..=MAX_SECONDS).contains(seconds))
            .ok_or(400_u16)?;
        if self.active.is_some() {
            return Err(409);
        }
        self.save(Some(Timer {
            deadline_ms: now.ms + seconds * 1_000,
            duration_seconds: seconds,
            alarm_at_ms: None,
        }))
    }

    pub fn clear(&mut self, deadline_ms: Option<u64>) -> Result<(), u16> {
        let deadline_ms = deadline_ms.ok_or(400_u16)?;
        let Some(timer) = self.active else {
            return Ok(());
        };
        if timer.deadline_ms != deadline_ms {
            return Err(409);
        }
        self.save(None)?;
        self.next_chime_at = None;
        if timer.alarm_at_ms.is_some() {
            stop_chime();
        }
        Ok(())
    }

    pub fn tick(&mut self, repeat_chime: bool) {
        self.tick_at(repeat_chime, Now::real());
    }

    fn tick_at(&mut self, repeat_chime: bool, now: Now) {
        if !repeat_chime && self.next_chime_at.take().is_some() {
            stop_chime();
        }
        let Some(mut timer) = self.active else { return };
        let first_chime = timer.alarm_at_ms.is_none();
        if first_chime {
            if now.ms < timer.deadline_ms {
                return;
            }
            timer.alarm_at_ms = Some(now.ms);
            // Persist the first expiry only. Keep the repeat schedule in memory.
            let _ = self.save(Some(timer));
            self.active = Some(timer);
        }

        if first_chime || (repeat_chime && self.next_chime_at.is_none_or(|next| now.instant >= next)) {
            play_chime();
            self.next_chime_at = repeat_chime.then_some(now.instant + CHIME_INTERVAL);
        }
    }

    fn save(&mut self, timer: Option<Timer>) -> Result<(), u16> {
        state_file::write(self.path.as_deref(), &timer).map_err(|_| 500_u16)?;
        self.active = timer;
        Ok(())
    }
}

#[cfg(not(test))]
fn play_chime() {
    use windows::{Win32::Media::Audio::{PlaySoundW, SND_ALIAS, SND_ASYNC}, core::w};
    let _ = unsafe { PlaySoundW(w!("SystemExclamation"), None, SND_ALIAS | SND_ASYNC) };
}

#[cfg(not(test))]
fn stop_chime() {
    use windows::{Win32::Media::Audio::{PlaySoundW, SND_FLAGS}, core::PCWSTR};
    let _ = unsafe { PlaySoundW(PCWSTR::null(), None, SND_FLAGS(0)) };
}

#[cfg(test)]
thread_local! {
    /// Chimes played and stopped, instead of sounds, in tests.
    static CHIMES: std::cell::Cell<(u32, u32)> = const { std::cell::Cell::new((0, 0)) };
}

#[cfg(test)]
fn play_chime() {
    CHIMES.with(|chimes| chimes.set((chimes.get().0 + 1, chimes.get().1)));
}

#[cfg(test)]
fn stop_chime() {
    CHIMES.with(|chimes| chimes.set((chimes.get().0, chimes.get().1 + 1)));
}

#[cfg(test)]
mod tests {
    use std::path::Path;

    use super::*;

    const START: u64 = 1_800_000_000_000;

    struct Clock {
        base: Instant,
    }

    impl Clock {
        fn at(&self, seconds: u64) -> Now {
            Now { ms: START + seconds * 1_000, instant: self.base + Duration::from_secs(seconds) }
        }
    }

    fn store() -> (TimerStore, PathBuf, Clock) {
        use std::sync::atomic::{AtomicU32, Ordering};
        static NEXT: AtomicU32 = AtomicU32::new(0);
        let path = std::env::temp_dir().join(format!(
            "zebar-timer-test-{}-{}.json",
            std::process::id(),
            NEXT.fetch_add(1, Ordering::Relaxed)
        ));
        let _ = std::fs::remove_file(&path);
        CHIMES.with(|chimes| chimes.set((0, 0)));
        (TimerStore::open(Some(path.clone())), path, Clock { base: Instant::now() })
    }

    fn chimes() -> (u32, u32) {
        CHIMES.with(std::cell::Cell::get)
    }

    fn saved(path: &Path) -> Option<Timer> {
        state_file::read::<Option<Timer>>(Some(path)).flatten()
    }

    #[test]
    fn only_one_timer_runs_and_durations_are_checked() {
        let (mut store, path, clock) = store();
        assert_eq!(store.start_at(None, clock.at(0)), Err(400));
        assert_eq!(store.start_at(Some(0), clock.at(0)), Err(400));
        assert_eq!(store.start_at(Some(MAX_SECONDS + 1), clock.at(0)), Err(400));
        store.start_at(Some(60), clock.at(0)).unwrap();
        assert_eq!(store.start_at(Some(60), clock.at(1)), Err(409));
        assert_eq!(saved(&path).map(|timer| timer.deadline_ms), Some(START + 60_000));
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn a_stale_clear_is_refused() {
        let (mut store, path, clock) = store();
        store.start_at(Some(60), clock.at(0)).unwrap();
        assert_eq!(store.clear(None), Err(400));
        assert_eq!(store.clear(Some(START)), Err(409), "another timer's deadline");
        store.clear(Some(START + 60_000)).unwrap();
        assert!(store.active.is_none() && saved(&path).is_none());
        assert_eq!(store.clear(Some(START + 60_000)), Ok(()), "clearing nothing is fine");
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn the_alarm_is_saved_once_and_repeats_every_four_seconds() {
        let (mut store, path, clock) = store();
        store.start_at(Some(10), clock.at(0)).unwrap();
        store.tick_at(true, clock.at(9));
        assert_eq!(chimes(), (0, 0));
        store.tick_at(true, clock.at(10));
        assert_eq!(chimes(), (1, 0));
        let alarm = saved(&path).unwrap().alarm_at_ms;
        assert_eq!(alarm, Some(START + 10_000));
        store.tick_at(true, clock.at(13));
        assert_eq!(chimes(), (1, 0));
        store.tick_at(true, clock.at(14));
        assert_eq!(chimes(), (2, 0));
        assert_eq!(saved(&path).unwrap().alarm_at_ms, alarm, "repeats aren't written");

        // Turning repeat off during the alarm stops it.
        store.tick_at(false, clock.at(15));
        assert_eq!(chimes(), (2, 1));
        store.tick_at(false, clock.at(30));
        assert_eq!(chimes(), (2, 1));
        let _ = std::fs::remove_file(path);
    }

    #[test]
    fn a_restored_alarm_repeats_only_when_repeat_is_on() {
        let (mut store, path, clock) = store();
        store.start_at(Some(10), clock.at(0)).unwrap();
        store.tick_at(false, clock.at(10));
        assert_eq!(chimes(), (1, 0));

        let mut restored = TimerStore::open(Some(path.clone()));
        restored.tick_at(false, clock.at(100));
        assert_eq!(chimes(), (1, 0), "a single chime isn't played again after a restart");
        restored.tick_at(true, clock.at(101));
        assert_eq!(chimes(), (2, 0), "a repeating alarm resumes");
        restored.clear(Some(START + 10_000)).unwrap();
        assert_eq!(chimes(), (2, 1));
        let _ = std::fs::remove_file(path);
    }
}
