// Explorer + right-click menu backend (per-user registry, every change backed up).
use crate::cfg::Cfg;
use crate::compat::Compat;
use crate::reg::{self, Val};
use crate::win::*;

const ADV: &str = "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced";
const CLASSIC_CLSID: &str = "Software\\Classes\\CLSID\\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
const CLASSIC_MENU: &str = "Software\\Classes\\CLSID\\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\\InprocServer32";
const GALLERY: &str = "Software\\Classes\\CLSID\\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}";
const HOME: &str = "Software\\Classes\\CLSID\\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}";

const COLORS: &str = "Control Panel\\Colors";

/// Make the running system use the colours now in the registry (Window / WindowText / GrayText), without a sign-out.
pub fn sync_sys_colors() {
    let rgb = |name: &str, def: u32| -> u32 {
        match reg::get(HKCU, COLORS, name) {
            Some(Val::Str(s)) => { let p: Vec<u32> = s.split_whitespace().filter_map(|x| x.parse().ok()).collect(); if p.len() == 3 { p[0] | (p[1] << 8) | (p[2] << 16) } else { def } }
            _ => def,
        }
    };
    let idx = [5i32, 8, 17];   // COLOR_WINDOW, COLOR_WINDOWTEXT, COLOR_GRAYTEXT
    let col = [rgb("Window", 0xFFFFFF), rgb("WindowText", 0), rgb("GrayText", 0x6D6D6D)];
    unsafe { SetSysColors(3, idx.as_ptr(), col.as_ptr()); }
}

/// Returns (changes, explorer_restart_needed).
pub fn apply(c: &Cfg, cp: &Compat) -> (Vec<String>, bool) {
    let mut ch: Vec<String> = Vec::new();
    let mut restart = false;
    let dword = |name: &str, v: u32| reg::tweak(HKCU, ADV, name, Val::Dword(v));
    match c.s("explorer.compact").as_str() { "on" => if dword("UseCompactMode", 1) { ch.push("compact view on".into()) }, "off" => if dword("UseCompactMode", 0) { ch.push("compact view off".into()) }, _ => {} }
    match c.s("explorer.extensions").as_str() { "show" => if dword("HideFileExt", 0) { ch.push("file extensions shown".into()) }, "hide" => if dword("HideFileExt", 1) { ch.push("file extensions hidden".into()) }, _ => {} }
    match c.s("explorer.hidden_files").as_str() { "show" => if dword("Hidden", 1) { ch.push("hidden files shown".into()) }, "hide" => if dword("Hidden", 2) { ch.push("hidden files hidden".into()) }, _ => {} }
    match c.s("explorer.launch_to").as_str() { "thispc" => if dword("LaunchTo", 1) { ch.push("opens This PC".into()) }, "home" => if dword("LaunchTo", 2) { ch.push("opens Home".into()) }, _ => {} }
    match c.s("explorer.full_path_title").as_str() {
        "on" => if reg::tweak(HKCU, "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\CabinetState", "FullPath", Val::Dword(1)) { ch.push("full path in title".into()) },
        "off" => if reg::tweak(HKCU, "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\CabinetState", "FullPath", Val::Dword(0)) { ch.push("folder name in title".into()) },
        _ => {}
    }
    if cp.classic_menu {
        match c.s("explorer.context_menu").as_str() {
            "classic" => { reg::guard_key(HKCU, CLASSIC_CLSID); if reg::tweak_key(HKCU, CLASSIC_MENU, true, true) { ch.push("classic right-click menu".into()); restart = true; } }
            "modern" => if reg::tweak_key(HKCU, CLASSIC_CLSID, false, true) { ch.push("Windows 11 right-click menu".into()); restart = true; },
            _ => {}
        }
    }
    let mut pin = |key: &str, show: bool, what: &str| {
        reg::guard_key(HKCU, key);
        if reg::tweak(HKCU, key, "System.IsPinnedToNameSpaceTree", Val::Dword(if show { 1 } else { 0 })) { ch.push(what.to_string()); restart = true; }
    };
    if cp.gallery {
        match c.s("explorer.gallery").as_str() { "hide" => pin(GALLERY, false, "Gallery hidden"), "show" => pin(GALLERY, true, "Gallery shown"), _ => {} }
    }
    if cp.win11 {
        match c.s("explorer.home").as_str() { "hide" => pin(HOME, false, "Home hidden"), "show" => pin(HOME, true, "Home shown"), _ => {} }
    }
    // classic controls (Registry Editor, MMC and other old programs): list / edit backgrounds and text follow the system colours
    let dark = [("Window", "24 22 29", "255 255 255"), ("WindowText", "241 237 243", "0 0 0"), ("GrayText", "171 164 177", "109 109 109")];
    let mut cc = false;
    for (name, d, def) in dark.iter() {
        let cur = match reg::get(HKCU, COLORS, name) { Some(Val::Str(s)) => s, _ => String::new() };
        if c.on("theme.classic_colors") { if reg::tweak(HKCU, COLORS, name, Val::Str(d.to_string())) { cc = true; } }
        else if cur == *d { reg::set(HKCU, COLORS, name, &Val::Str(def.to_string())); cc = true; }   // only our own value is put back
    }
    if cc { sync_sys_colors(); ch.push(if c.on("theme.classic_colors") { "dark colours for classic controls".to_string() } else { "classic controls: Windows colours".to_string() }); }
    if !ch.is_empty() {
        unsafe { SHChangeNotify(0x0800_0000, 0, std::ptr::null(), std::ptr::null()); }   // SHCNE_ASSOCCHANGED: open windows refresh
        broadcast_setting("ShellState");
    }
    (ch, restart)
}
