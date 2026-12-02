//! The screen setup: how many monitors there are, and each one's resolution and
//! scaling. Settings keep one bar layout per setup (a screen profile), so the
//! collector, which every bar shares, decides which setup is active.

use std::cmp::Reverse;

/// Seconds a new setup must stay unchanged before its profile is applied, so the
/// in-between states Windows reports while docking, and a monitor that drops out
/// for a moment while it wakes, don't become profiles.
pub const STABLE_TICKS: u32 = 5;
const MAX_SCREENS: usize = 16;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Screen {
    /// Physical pixels.
    pub width: u32,
    pub height: u32,
    /// Windows display scaling in percent (100, 125, 150, …).
    pub scale: u32,
}

/// `2560x1440@100+1920x1080@100`: every screen, largest first. `None` for no screens.
pub fn key(screens: &[Screen]) -> Option<String> {
    if screens.is_empty() || screens.len() > MAX_SCREENS {
        return None;
    }
    let mut sorted = screens.to_vec();
    sorted.sort_by_key(|screen| {
        (Reverse(u64::from(screen.width) * u64::from(screen.height)), Reverse(screen.width), screen.height, screen.scale)
    });
    let parts: Vec<_> = sorted
        .iter()
        .map(|screen| format!("{}x{}@{}", screen.width, screen.height, screen.scale))
        .collect();
    Some(parts.join("+"))
}

/// The screens in a key, or `None` when it isn't a key `key` would write.
pub fn parse(key: &str) -> Option<Vec<Screen>> {
    let screens = key
        .split('+')
        .map(|part| {
            let (size, scale) = part.split_once('@')?;
            let (width, height) = size.split_once('x')?;
            Some(Screen { width: number(width)?, height: number(height)?, scale: number(scale)? })
        })
        .collect::<Option<Vec<_>>>()?;
    (self::key(&screens).as_deref() == Some(key)).then_some(screens)
}

fn number(text: &str) -> Option<u32> {
    if text.is_empty() || text.len() > 5 || text.starts_with('0') || !text.bytes().all(|byte| byte.is_ascii_digit()) {
        return None;
    }
    text.parse().ok()
}

/// `1 screen: 1920×1200 @150%`, `3 screens: 2560×1440, 1920×1080 ×2`.
pub fn name(key: &str) -> String {
    let Some(screens) = parse(key) else { return key.to_owned() };
    let mut groups: Vec<(Screen, usize)> = Vec::new();
    for screen in &screens {
        match groups.last_mut() {
            Some((last, count)) if last == screen => *count += 1,
            _ => groups.push((*screen, 1)),
        }
    }
    let parts: Vec<_> = groups
        .iter()
        .map(|(screen, count)| {
            let mut text = format!("{}×{}", screen.width, screen.height);
            if screen.scale != 100 {
                text.push_str(&format!(" @{}%", screen.scale));
            }
            if *count > 1 {
                text.push_str(&format!(" ×{count}"));
            }
            text
        })
        .collect();
    let count = screens.len();
    format!("{count} screen{}: {}", if count == 1 { "" } else { "s" }, parts.join(", "))
}

/// Waits until a new setup has been seen `STABLE_TICKS` times in a row.
#[derive(Default)]
pub struct Watcher {
    candidate: Option<String>,
    seen: u32,
}

impl Watcher {
    /// Feeds one reading. Returns the setup to switch to, once it's settled.
    /// A reading with no screens (lid closed, display off) is ignored.
    pub fn observe(&mut self, active: Option<&str>, detected: Option<String>) -> Option<String> {
        let Some(detected) = detected.filter(|key| active != Some(key.as_str())) else {
            self.candidate = None;
            self.seen = 0;
            return None;
        };
        if self.candidate.as_deref() == Some(detected.as_str()) {
            self.seen += 1;
        } else {
            self.candidate = Some(detected);
            self.seen = 1;
        }
        if active.is_none() || self.seen >= STABLE_TICKS {
            self.seen = 0;
            return self.candidate.take();
        }
        None
    }
}

/// The current setup's key, read from Windows. Call `use_physical_pixels` first.
pub fn current_key() -> Option<String> {
    key(&current())
}

/// Makes the process per-monitor DPI aware; without it Windows reports scaled sizes
/// and 96 DPI for every monitor. Returns whether the process is per-monitor aware.
pub fn use_physical_pixels() -> bool {
    use windows::Win32::UI::HiDpi::{
        AreDpiAwarenessContextsEqual, DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2, GetThreadDpiAwarenessContext,
        SetProcessDpiAwarenessContext,
    };
    unsafe {
        let _ = SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2).as_bool()
    }
}

fn current() -> Vec<Screen> {
    use windows::{
        Win32::{
            Foundation::{LPARAM, RECT},
            Graphics::Gdi::{EnumDisplayMonitors, GetMonitorInfoW, HDC, HMONITOR, MONITORINFO},
            UI::HiDpi::{GetDpiForMonitor, MDT_EFFECTIVE_DPI},
        },
        core::BOOL,
    };

    unsafe extern "system" fn add(monitor: HMONITOR, _: HDC, _: *mut RECT, data: LPARAM) -> BOOL {
        let screens = unsafe { &mut *(data.0 as *mut Vec<Screen>) };
        let mut info = MONITORINFO { cbSize: size_of::<MONITORINFO>() as u32, ..Default::default() };
        let (mut dpi_x, mut dpi_y) = (0, 0);
        let found = unsafe { GetMonitorInfoW(monitor, &mut info) }.as_bool()
            && unsafe { GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, &mut dpi_x, &mut dpi_y) }.is_ok();
        let bounds = info.rcMonitor;
        let (width, height) = ((bounds.right - bounds.left).max(0) as u32, (bounds.bottom - bounds.top).max(0) as u32);
        if found && width > 0 && height > 0 && dpi_x > 0 {
            screens.push(Screen { width, height, scale: (dpi_x * 100 + 48) / 96 });
        }
        true.into()
    }

    let mut screens = Vec::new();
    unsafe {
        let _ = EnumDisplayMonitors(None, None, Some(add), LPARAM(&mut screens as *mut Vec<Screen> as isize));
    }
    screens
}

#[cfg(test)]
mod tests {
    use super::*;

    const fn screen(width: u32, height: u32, scale: u32) -> Screen {
        Screen { width, height, scale }
    }

    #[test]
    fn key_sorts_largest_first_and_ignores_monitor_order() {
        let docked = [screen(1920, 1080, 100), screen(2560, 1440, 100), screen(1920, 1080, 100)];
        let reordered = [screen(1920, 1080, 100), screen(1920, 1080, 100), screen(2560, 1440, 100)];
        assert_eq!(key(&docked).as_deref(), Some("2560x1440@100+1920x1080@100+1920x1080@100"));
        assert_eq!(key(&docked), key(&reordered));
        assert_eq!(key(&[]), None);
        assert_ne!(key(&[screen(1920, 1200, 150)]), key(&[screen(1920, 1200, 125)]));
    }

    #[test]
    fn names_group_identical_screens_and_show_scaling() {
        assert_eq!(name("1920x1200@150"), "1 screen: 1920×1200 @150%");
        assert_eq!(name("1920x1080@100+1920x1080@100+1920x1080@100"), "3 screens: 1920×1080 ×3");
        assert_eq!(
            name("2560x1440@100+1920x1080@125+1920x1080@125"),
            "3 screens: 2560×1440, 1920×1080 @125% ×2"
        );
    }

    #[test]
    fn parse_accepts_only_written_keys() {
        assert_eq!(parse("1920x1200@150"), Some(vec![screen(1920, 1200, 150)]));
        for bad in ["", "1920x1200", "1920x1200@150+", "1920x1080@100+2560x1440@100", "01920x1200@150", "0x0@100",
            "1920X1200@150", "a"] {
            assert_eq!(parse(bad), None, "{bad}");
        }
    }

    #[test]
    fn watcher_waits_for_a_stable_setup_and_ignores_no_screens() {
        let laptop = || Some("1920x1200@150".to_owned());
        let docked = || Some("1920x1080@100+1920x1080@100".to_owned());
        let mut watcher = Watcher::default();
        assert_eq!(watcher.observe(None, laptop()), laptop(), "the first setup applies at once");
        assert_eq!(watcher.observe(laptop().as_deref(), laptop()), None);
        assert_eq!(watcher.observe(laptop().as_deref(), docked()), None);
        assert_eq!(watcher.observe(laptop().as_deref(), None), None, "no screens resets the count");
        for _ in 1..STABLE_TICKS {
            assert_eq!(watcher.observe(laptop().as_deref(), docked()), None);
        }
        assert_eq!(watcher.observe(laptop().as_deref(), docked()), docked());
        assert_eq!(watcher.observe(docked().as_deref(), laptop()), None);
        assert_eq!(watcher.observe(docked().as_deref(), docked()), None, "a blip back resets the count");
        assert_eq!(watcher.observe(docked().as_deref(), laptop()), None);
    }
}
