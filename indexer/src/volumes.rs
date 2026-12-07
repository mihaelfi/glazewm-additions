//! The drives this PC has, found at runtime so it works on any PC: what each is, and whether it can be indexed (NTFS).
//! Which ones actually are is the user's choice in the settings (nothing by default).

use std::ptr::null_mut;

use crate::win;

#[derive(Clone)]
pub struct Drive {
    pub letter: char,
    pub serial: u32,
    pub label: String,
    pub file_system: String,
    pub removable: bool,
    pub total: u64,
    pub free: u64,
    /// Why it can't be indexed (not NTFS), or None.
    pub unsupported: Option<String>,
}

/// The drive letters in use, as a bit mask (A = bit 0). Cheap: it doesn't touch the drives.
pub fn letters() -> u32 {
    win::GetLogicalDrives()
}

/// Fixed and removable drives (not network, optical or RAM disks).
pub fn detect() -> Vec<Drive> {
    let mask = letters();
    let mut out = Vec::new();
    for bit in 0..26 {
        if mask & (1 << bit) == 0 { continue; }
        let letter = (b'A' + bit as u8) as char;
        let root = win::wide(&format!("{letter}:\\"));
        // SAFETY: `root` is NUL-terminated, and in this loop every out buffer is passed with its length.
        let kind = unsafe { win::GetDriveTypeW(root.as_ptr()) };
        if kind != win::DRIVE_FIXED && kind != win::DRIVE_REMOVABLE { continue; }
        let mut serial = 0u32;
        let mut label = [0u16; 64];
        let mut fs = [0u16; 32];
        // SAFETY: as above.
        let ok = unsafe {
            win::GetVolumeInformationW(root.as_ptr(), label.as_mut_ptr(), label.len() as u32, &mut serial, null_mut(), null_mut(), fs.as_mut_ptr(), fs.len() as u32)
        };
        if ok == 0 { continue; } // no medium (an empty card reader)
        let text = |b: &[u16]| String::from_utf16_lossy(&b[..b.iter().position(|&c| c == 0).unwrap_or(b.len())]);
        let file_system = text(&fs);
        let (mut available, mut total, mut free) = (0u64, 0u64, 0u64);
        // SAFETY: as above.
        unsafe { win::GetDiskFreeSpaceExW(root.as_ptr(), &mut available, &mut total, &mut free) };
        let unsupported = (file_system != "NTFS").then(|| format!("{file_system} isn't supported yet (NTFS only)"));
        out.push(Drive { letter, serial, label: text(&label), file_system, removable: kind == win::DRIVE_REMOVABLE, total, free, unsupported });
    }
    out
}