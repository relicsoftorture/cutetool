// Appearance engine: accent colour, the 31 system colours, effects (animations, transparency), fonts and metrics, and the
// CuteOS colour scheme for every console. Everything is a documented per-user Windows setting (registry values, SystemParametersInfo,
// the Windows Terminal settings file). Nothing is loaded into another program and no process is opened.
// Every registry value goes through reg::tweak (backed up, undone by `cuteshell.exe restore`); the SystemParametersInfo values are kept in
// look-backup.txt. Each setting is "keep" by default, which means CuteShell leaves Windows' own value alone.
use crate::cfg::Cfg;
use crate::reg::{self, Val};
use crate::win::*;
use std::collections::BTreeMap;
use std::ffi::c_void;

const COLORS: &str = "Control Panel\\Colors";
const PERSONALIZE: &str = "Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize";
const DWM: &str = "Software\\Microsoft\\Windows\\DWM";
const ACCENT: &str = "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Accent";

// ---------------------------------------------------------------- small helpers
/// "#RRGGBB" -> 0xRRGGBB (None for keep / anything else)
pub fn hex(s: &str) -> Option<u32> {
    let t = s.trim();
    if !t.starts_with('#') || t.len() != 7 { return None; }
    u32::from_str_radix(&t[1..], 16).ok()
}
fn rgb_str(c: u32) -> String { format!("{} {} {}", (c >> 16) & 255, (c >> 8) & 255, c & 255) }
fn colorref(c: u32) -> u32 { ((c >> 16) & 255) | (c & 0xFF00) | ((c & 255) << 16) }
fn lum(c: u32) -> f32 { (0.2126 * ((c >> 16) & 255) as f32 + 0.7152 * ((c >> 8) & 255) as f32 + 0.0722 * (c & 255) as f32) / 255.0 }
fn mix(a: u32, b: u32, t: f32) -> u32 {
    let ch = |s: u32| -> u32 { let (x, y) = (((a >> s) & 255) as f32, ((b >> s) & 255) as f32); (x + (y - x) * t).round().clamp(0.0, 255.0) as u32 };
    (ch(16) << 16) | (ch(8) << 8) | ch(0)
}

// ---------------------------------------------------------------- look-backup.txt (values that are not registry values)
fn bpath() -> String { format!("{}\\look-backup.txt", root()) }
fn bread() -> BTreeMap<String, String> {
    let mut m = BTreeMap::new();
    for l in std::fs::read_to_string(bpath()).unwrap_or_default().lines() { if let Some((k, v)) = l.split_once('=') { m.insert(k.to_string(), v.to_string()); } }
    m
}
fn bwrite(m: &BTreeMap<String, String>) {
    if m.is_empty() { let _ = std::fs::remove_file(bpath()); return; }
    let t: String = m.iter().map(|(k, v)| format!("{}={}\r\n", k, v)).collect();
    let _ = std::fs::write(bpath(), t);
}
fn to_hex(b: &[u8]) -> String { b.iter().map(|x| format!("{:02x}", x)).collect() }
fn from_hex(s: &str) -> Vec<u8> { (0..s.len() / 2).filter_map(|i| u8::from_str_radix(&s[i * 2..i * 2 + 2], 16).ok()).collect() }

// ---------------------------------------------------------------- A8: the 31 system colours
// (ini name, registry name, COLOR_ index)
pub const SYS_COLORS: [(&str, &str, i32); 31] = [
    ("scrollbar", "Scrollbar", 0), ("desktop", "Background", 1), ("active_title", "ActiveTitle", 2), ("inactive_title", "InactiveTitle", 3), ("menu", "Menu", 4),
    ("window", "Window", 5), ("window_frame", "WindowFrame", 6), ("menu_text", "MenuText", 7), ("window_text", "WindowText", 8), ("title_text", "TitleText", 9),
    ("active_border", "ActiveBorder", 10), ("inactive_border", "InactiveBorder", 11), ("workspace", "AppWorkSpace", 12), ("highlight", "Hilight", 13), ("highlight_text", "HilightText", 14),
    ("button_face", "ButtonFace", 15), ("button_shadow", "ButtonShadow", 16), ("gray_text", "GrayText", 17), ("button_text", "ButtonText", 18), ("inactive_title_text", "InactiveTitleText", 19),
    ("button_highlight", "ButtonHilight", 20), ("button_dark_shadow", "ButtonDkShadow", 21), ("button_light", "ButtonLight", 22), ("info_text", "InfoText", 23), ("info_window", "InfoWindow", 24),
    ("button_alt_face", "ButtonAlternateFace", 25), ("hot_tracking", "HotTrackingColor", 26), ("gradient_active", "GradientActiveTitle", 27), ("gradient_inactive", "GradientInactiveTitle", 28),
    ("menu_highlight", "MenuHilight", 29), ("menu_bar", "MenuBar", 30),
];

fn read_rgb(name: &str) -> Option<u32> {
    match reg::get(HKCU, COLORS, name) {
        Some(Val::Str(s)) => { let p: Vec<u32> = s.split_whitespace().filter_map(|x| x.parse().ok()).collect(); if p.len() == 3 { Some((p[0] << 16) | (p[1] << 8) | p[2]) } else { None } }
        _ => None,
    }
}

/// Make the running system use every colour that is now in the registry (no sign-out needed).
pub fn sync_all_colors() {
    let mut idx: Vec<i32> = Vec::new();
    let mut col: Vec<u32> = Vec::new();
    for (_, regname, i) in SYS_COLORS.iter() {
        if *i == 25 { continue; }   // ButtonAlternateFace has no live colour index
        if let Some(c) = read_rgb(regname) { idx.push(*i); col.push(colorref(c)); }
    }
    unsafe { SetSysColors(idx.len() as i32, idx.as_ptr(), col.as_ptr()); }
}

/// The accent colour in the shape the Start / taskbar / window code wants: 8 shades light -> dark.
fn palette(base: u32) -> [u32; 8] {
    if base == 0xFF796D { return [0xFFE8D8, 0xFFBFA8, 0xFF9886, 0xFF796D, 0xCC514A, 0x932F34, 0x602027, 0xF5C47E]; }
    [mix(base, 0xFFFFFF, 0.60), mix(base, 0xFFFFFF, 0.40), mix(base, 0xFFFFFF, 0.20), base, mix(base, 0x000000, 0.20), mix(base, 0x000000, 0.40), mix(base, 0x000000, 0.60), 0x4C4A48]
}

fn apply_colors(c: &Cfg, ch: &mut Vec<String>) -> bool {
    // lowest priority first: classic dark (when on), then the accent-derived selection colours, then explicit values
    let mut want: BTreeMap<&str, u32> = BTreeMap::new();
    if c.on("theme.classic_colors") { want.insert("Window", 0x241719); want.insert("WindowText", 0xFFF1D9); want.insert("GrayText", 0xD6B6AA); }
    if let Some(a) = hex(&c.raw("accent.color")) {
        if c.on("accent.highlight") {
            want.insert("Hilight", a); want.insert("HotTrackingColor", a); want.insert("MenuHilight", a);
            want.insert("HilightText", if lum(a) > 0.55 { 0x160F11 } else { 0xFFFFFF });
        }
    }
    for (key, regname, _) in SYS_COLORS.iter() { if let Some(v) = hex(&c.raw(&format!("syscolors.{}", key))) { want.insert(regname, v); } }
    let mut changed = false;
    for (_, regname, _) in SYS_COLORS.iter() {
        match want.get(regname) {
            Some(v) => { if reg::tweak(HKCU, COLORS, regname, Val::Str(rgb_str(*v))) { changed = true; } }
            None => {
                // not wanted any more: put Windows' own value back, but leave the three that classic_colors manages alone
                if !matches!(*regname, "Window" | "WindowText" | "GrayText") || !c.on("theme.classic_colors") { if reg::revert(HKCU, COLORS, regname) { changed = true; } }
            }
        }
    }
    if changed { sync_all_colors(); ch.push("system colours".into()); }
    changed
}

// ---------------------------------------------------------------- A3: accent
fn apply_accent(c: &Cfg, ch: &mut Vec<String>) {
    let Some(a) = hex(&c.raw("accent.color")) else {
        // keep: undo what we set before
        let mut any = false;
        for (root, path, name) in [(HKCU, DWM, "AccentColor"), (HKCU, DWM, "ColorPrevalence"), (HKCU, ACCENT, "AccentColorMenu"), (HKCU, ACCENT, "StartColorMenu"), (HKCU, ACCENT, "AccentPalette"), (HKCU, PERSONALIZE, "ColorPrevalence")] {
            if reg::revert(root, path, name) { any = true; }
        }
        if any { broadcast_setting("ImmersiveColorSet"); ch.push("accent colour: Windows' own".into()); }
        return;
    };
    let abgr = 0xFF00_0000 | ((a & 255) << 16) | (a & 0xFF00) | ((a >> 16) & 255);
    let dark = mix(a, 0x000000, 0.35);
    let abgr_dark = 0xFF00_0000 | ((dark & 255) << 16) | (dark & 0xFF00) | ((dark >> 16) & 255);
    let mut bytes = Vec::with_capacity(32);
    for p in palette(a).iter() { bytes.extend_from_slice(&[((p >> 16) & 255) as u8, ((p >> 8) & 255) as u8, (p & 255) as u8, 0xFF]); }
    let mut changed = false;
    changed |= reg::tweak(HKCU, DWM, "AccentColor", Val::Dword(abgr));
    changed |= reg::tweak(HKCU, ACCENT, "AccentColorMenu", Val::Dword(abgr));
    changed |= reg::tweak(HKCU, ACCENT, "StartColorMenu", Val::Dword(abgr_dark));
    changed |= reg::tweak(HKCU, ACCENT, "AccentPalette", Val::Bin(bytes));
    // Start / taskbar use the accent when ColorPrevalence is 1 (the taskbar look from [taskbar] still decides how it is drawn)
    if c.on("accent.taskbar") { changed |= reg::tweak(HKCU, PERSONALIZE, "ColorPrevalence", Val::Dword(1)); }
    else { changed |= reg::revert(HKCU, PERSONALIZE, "ColorPrevalence"); }
    if changed { broadcast_setting("ImmersiveColorSet"); ch.push(format!("accent colour #{:06X}", a)); }
}

// ---------------------------------------------------------------- A7: effects
#[derive(Clone, Copy)]
enum Kind { PvBool, UiBool, Anim }
// (ini key, SPI get, SPI set, how the value is passed)
const EFFECTS: [(&str, u32, u32, Kind); 8] = [
    ("window_animation", 0x0048, 0x0049, Kind::Anim),
    ("menu_animation", 0x1002, 0x1003, Kind::PvBool),
    ("tooltip_animation", 0x1016, 0x1017, Kind::PvBool),
    ("client_animation", 0x1042, 0x1043, Kind::PvBool),
    ("combo_animation", 0x1004, 0x1005, Kind::PvBool),
    ("smooth_scroll", 0x1006, 0x1007, Kind::PvBool),
    ("selection_fade", 0x1014, 0x1015, Kind::PvBool),
    ("drag_contents", 0x0026, 0x0025, Kind::UiBool),
];

unsafe fn spi_get(get: u32, kind: Kind) -> Option<bool> {
    match kind {
        Kind::Anim => { let mut a = [8u32, 0u32]; if SystemParametersInfoW(get, 8, a.as_mut_ptr() as *mut c_void, 0) != 0 { Some(a[1] != 0) } else { None } }
        _ => { let mut v: i32 = 0; if SystemParametersInfoW(get, 0, &mut v as *mut i32 as *mut c_void, 0) != 0 { Some(v != 0) } else { None } }
    }
}
unsafe fn spi_set(set: u32, kind: Kind, on: bool) {
    match kind {
        Kind::Anim => { let mut a = [8u32, on as u32]; SystemParametersInfoW(set, 8, a.as_mut_ptr() as *mut c_void, 3); }
        Kind::PvBool => { SystemParametersInfoW(set, 0, (on as usize) as *mut c_void, 3); }
        Kind::UiBool => { SystemParametersInfoW(set, on as u32, std::ptr::null_mut(), 3); }
    }
}

fn apply_effects(c: &Cfg, ch: &mut Vec<String>) {
    let mut b = bread();
    let mut changed = false;
    for (key, get, set, kind) in EFFECTS.iter() {
        let want = match c.s(&format!("effects.{}", key)).as_str() { "on" => Some(true), "off" => Some(false), _ => None };
        let bk = format!("effects.{}", key);
        unsafe {
            let Some(cur) = spi_get(*get, *kind) else { continue };
            match want {
                Some(w) => { b.entry(bk).or_insert_with(|| (cur as u8).to_string()); if cur != w { spi_set(*set, *kind, w); changed = true; } }
                None => if let Some(orig) = b.remove(&bk) { let o = orig == "1"; if cur != o { spi_set(*set, *kind, o); changed = true; } },
            }
        }
    }
    // Windows 11 "transparency effects" (Settings > Personalization > Colours)
    match c.s("effects.transparency").as_str() {
        "on" => { if reg::tweak(HKCU, PERSONALIZE, "EnableTransparency", Val::Dword(1)) { changed = true; broadcast_setting("ImmersiveColorSet"); } }
        "off" => { if reg::tweak(HKCU, PERSONALIZE, "EnableTransparency", Val::Dword(0)) { changed = true; broadcast_setting("ImmersiveColorSet"); } }
        _ => { if reg::revert(HKCU, PERSONALIZE, "EnableTransparency") { changed = true; broadcast_setting("ImmersiveColorSet"); } }
    }
    // Windows dark mode: what actually darkens File Explorer's file list, command bar and menus (apps read it when they start)
    match c.s("effects.system_dark").as_str() {
        "on" | "off" => {
            let v = if c.s("effects.system_dark") == "on" { 0 } else { 1 };
            let a = reg::tweak(HKCU, PERSONALIZE, "AppsUseLightTheme", Val::Dword(v));
            let s = reg::tweak(HKCU, PERSONALIZE, "SystemUsesLightTheme", Val::Dword(v));
            if a || s { changed = true; broadcast_setting("ImmersiveColorSet"); }
        }
        _ => {
            let a = reg::revert(HKCU, PERSONALIZE, "AppsUseLightTheme");
            let s = reg::revert(HKCU, PERSONALIZE, "SystemUsesLightTheme");
            if a || s { changed = true; broadcast_setting("ImmersiveColorSet"); }
        }
    }
    bwrite(&b);
    if changed { ch.push("effects".into()); }
}

// ---------------------------------------------------------------- A6: fonts and metrics
#[repr(C)] #[derive(Clone, Copy)]
struct LogFont { height: i32, width: i32, esc: i32, orient: i32, weight: i32, italic: u8, underline: u8, strike: u8, charset: u8, out: u8, clip: u8, quality: u8, pitch: u8, face: [u16; 32] }
#[repr(C)] #[derive(Clone, Copy)]
struct NcMetrics {
    size: u32, border: i32, scroll_w: i32, scroll_h: i32, cap_w: i32, cap_h: i32, cap_font: LogFont, sm_cap_w: i32, sm_cap_h: i32, sm_cap_font: LogFont,
    menu_w: i32, menu_h: i32, menu_font: LogFont, status_font: LogFont, msg_font: LogFont, padded: i32,
}
#[repr(C)] #[derive(Clone, Copy)]
struct IconMetrics { size: u32, h_space: i32, v_space: i32, wrap: i32, font: LogFont }

fn set_font(f: &mut LogFont, spec: &str) {
    // "Segoe UI, 10"  (face, size in points; the size part is optional)
    let (face, pt) = match spec.rsplit_once(',') { Some((a, b)) => (a.trim(), b.trim().parse::<f32>().ok()), None => (spec.trim(), None) };
    if !face.is_empty() && !face.eq_ignore_ascii_case("keep") {
        let w: Vec<u16> = face.encode_utf16().take(31).collect();
        f.face = [0; 32];
        for (i, ch) in w.iter().enumerate() { f.face[i] = *ch; }
    }
    if let Some(p) = pt {
        let dpi = unsafe { GetDpiForSystem() }.max(96) as f32;
        f.height = -((p.clamp(6.0, 24.0) * dpi / 72.0).round() as i32);
    }
}

fn apply_fonts(c: &Cfg, ch: &mut Vec<String>) {
    let keys = ["caption", "menu", "message", "status", "icon"];
    let spec: Vec<String> = keys.iter().map(|k| c.raw(&format!("fonts.{}", k))).collect();
    let font_wanted = spec.iter().any(|s| !s.is_empty() && !s.eq_ignore_ascii_case("keep"));
    let scroll = c.n("fonts.scrollbar_width", 0, 40, 0);   // 0 = keep
    let cap = c.n("fonts.caption_height", 0, 60, 0);
    let contrast = c.n("fonts.cleartype_contrast", 0, 2200, 0);
    let mut b = bread();
    let mut changed = false;
    unsafe {
        let mut ncm: NcMetrics = std::mem::zeroed(); ncm.size = std::mem::size_of::<NcMetrics>() as u32;
        let mut icm: IconMetrics = std::mem::zeroed(); icm.size = std::mem::size_of::<IconMetrics>() as u32;
        let ok = SystemParametersInfoW(0x29, ncm.size, &mut ncm as *mut NcMetrics as *mut c_void, 0) != 0 && SystemParametersInfoW(0x2D, icm.size, &mut icm as *mut IconMetrics as *mut c_void, 0) != 0;
        if ok {
            let wanted = font_wanted || scroll > 0 || cap > 0;
            let raw_n = std::slice::from_raw_parts(&ncm as *const NcMetrics as *const u8, ncm.size as usize);
            let raw_i = std::slice::from_raw_parts(&icm as *const IconMetrics as *const u8, icm.size as usize);
            if wanted && !b.contains_key("metrics.ncm") { b.insert("metrics.ncm".into(), to_hex(raw_n)); b.insert("metrics.icm".into(), to_hex(raw_i)); }
            // always start from the metrics Windows had before CuteShell, then apply the wanted changes
            let base_n = b.get("metrics.ncm").map(|h| from_hex(h)).filter(|v| v.len() == ncm.size as usize);
            let base_i = b.get("metrics.icm").map(|h| from_hex(h)).filter(|v| v.len() == icm.size as usize);
            if let (Some(bn), Some(bi)) = (base_n, base_i) {
                let mut n: NcMetrics = std::ptr::read_unaligned(bn.as_ptr() as *const NcMetrics);
                let mut i: IconMetrics = std::ptr::read_unaligned(bi.as_ptr() as *const IconMetrics);
                if wanted {
                    if !spec[0].is_empty() { set_font(&mut n.cap_font, &spec[0]); set_font(&mut n.sm_cap_font, &spec[0]); }
                    if !spec[1].is_empty() { set_font(&mut n.menu_font, &spec[1]); }
                    if !spec[2].is_empty() { set_font(&mut n.msg_font, &spec[2]); }
                    if !spec[3].is_empty() { set_font(&mut n.status_font, &spec[3]); }
                    if !spec[4].is_empty() { set_font(&mut i.font, &spec[4]); }
                    if scroll > 0 { n.scroll_w = scroll; n.scroll_h = scroll; }
                    if cap > 0 { n.cap_h = cap; n.cap_w = cap; n.sm_cap_h = (cap * 3 / 4).max(14); n.menu_h = cap.min(n.menu_h.max(cap)); }
                }
                let now_n = std::slice::from_raw_parts(&n as *const NcMetrics as *const u8, n.size as usize).to_vec();
                if now_n != raw_n.to_vec() {
                    SystemParametersInfoW(0x2A, n.size, &mut n as *mut NcMetrics as *mut c_void, 3);
                    SystemParametersInfoW(0x2E, i.size, &mut i as *mut IconMetrics as *mut c_void, 3);
                    changed = true;
                }
                if !wanted { b.remove("metrics.ncm"); b.remove("metrics.icm"); }
            }
        }
        // ClearType contrast (1000..2200)
        let mut cur: u32 = 0;
        if SystemParametersInfoW(0x200C, 0, &mut cur as *mut u32 as *mut c_void, 0) != 0 {
            if contrast >= 1000 {
                b.entry("metrics.contrast".into()).or_insert_with(|| cur.to_string());
                if cur != contrast as u32 { SystemParametersInfoW(0x200D, 0, contrast as usize as *mut c_void, 3); changed = true; }
            } else if let Some(o) = b.remove("metrics.contrast") {
                if let Ok(ov) = o.parse::<u32>() { if ov != cur { SystemParametersInfoW(0x200D, 0, ov as usize as *mut c_void, 3); changed = true; } }
            }
        }
    }
    bwrite(&b);
    if changed { ch.push("fonts and metrics".into()); }
}

// ---------------------------------------------------------------- A18: every console in the CuteOS scheme
// Windows Terminal scheme (names as in its settings.json) and the classic console colour table (Windows order: black, blue, green, cyan, red, magenta, yellow, white)
const SCHEME: [(&str, u32); 16] = [
    ("black", 0x241719), ("red", 0xF77570), ("green", 0xA8D5BA), ("yellow", 0xF5C47E), ("blue", 0x9DB4E8), ("purple", 0xD3AECA), ("cyan", 0xA5D8E0), ("white", 0xECD7CB),
    ("brightBlack", 0x61373A), ("brightRed", 0xFFABA0), ("brightGreen", 0xC0E6CE), ("brightYellow", 0xF5E8C4), ("brightBlue", 0xB8C9F2), ("brightPurple", 0xF0B2CB), ("brightCyan", 0xC2E8EE), ("brightWhite", 0xFFF1D9),
];
const CONSOLE_ORDER: [usize; 16] = [0, 4, 2, 6, 1, 5, 3, 7, 8, 12, 10, 14, 9, 13, 11, 15];   // console colour i -> SCHEME index
const BEGIN: &str = "// CuteOS-begin";
const END: &str = "// CuteOS-end";

fn wt_settings() -> Vec<String> {
    let la = expand("%LOCALAPPDATA%");
    vec![
        format!("{}\\Packages\\Microsoft.WindowsTerminal_8wekyb3d8bbwe\\LocalState\\settings.json", la),
        format!("{}\\Packages\\Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe\\LocalState\\settings.json", la),
        format!("{}\\Microsoft\\Windows Terminal\\settings.json", la),
    ]
}
/// One marked block (own lines, so it can be removed exactly): "\r\n<begin>\r\n<content>\r\n<end>\r\n"
fn block(content: &str) -> String { format!("\r\n        {}\r\n{}\r\n        {}\r\n", BEGIN, content, END) }
fn scheme_json(trailing: bool) -> String {
    let mut s = String::from("        {\r\n            \"name\": \"CuteOS\",\r\n            \"background\": \"#160F11\",\r\n            \"foreground\": \"#FFF1D9\",\r\n            \"cursorColor\": \"#FF796D\",\r\n            \"selectionBackground\": \"#48282A\",\r\n");
    for (i, (n, c)) in SCHEME.iter().enumerate() { s.push_str(&format!("            \"{}\": \"#{:06X}\"{}\r\n", n, c, if i == 15 { "" } else { "," })); }
    s.push_str(if trailing { "        }," } else { "        }" });
    s
}
/// Remove every marked block, restoring the text exactly as it was before we added it.
fn strip_marked(text: &str) -> String {
    let mut t = text.to_string();
    while let Some(i) = t.find(BEGIN) {
        let Some(j) = t[i..].find(END).map(|x| x + i) else { break };
        let ls = t[..i].rfind('\n').unwrap_or(0);
        let start = if ls > 0 && t.as_bytes()[ls - 1] == b'\r' { ls - 1 } else { ls };
        let end = t[j..].find('\n').map(|x| x + j + 1).unwrap_or(t.len());
        t.replace_range(start..end, "");
    }
    t
}
/// Put the CuteOS scheme in the "schemes" list and make it the default for every profile. Text edits only: the file keeps its comments.
fn wt_apply(path: &str) -> Result<bool, String> {
    let orig = std::fs::read_to_string(path).map_err(|e| e.to_string())?;
    let t = wt_edit(&orig)?;
    finish_wt(path, &orig, t)
}
fn wt_edit(orig: &str) -> Result<String, String> {
    let mut t = strip_marked(orig);
    // the scheme object first (it sits later in the file, so the defaults edit below does not move it)
    // The setup script may already have written the palette. Keep a single named scheme.
    let has_scheme = t.split("\"name\"").skip(1).any(|tail| {
        tail.trim_start().strip_prefix(':').map_or(false, |v| v.trim_start().starts_with("\"CuteOS\""))
    });
    if !has_scheme { match t.find("\"schemes\"") {
        None => {
            let Some(f) = t.find('{') else { return Err("settings.json has no root object".into()) };
            t.insert_str(f + 1, &block(&format!("    \"schemes\": [\r\n{}\r\n    ],", scheme_json(false))));
        }
        Some(si) => {
            let Some(ob) = t[si..].find('[').map(|x| si + x) else { return Err("settings.json: schemes is not a list".into()) };
            let empty = t[ob + 1..].trim_start().starts_with(']');
            t.insert_str(ob + 1, &block(&scheme_json(!empty)));
        }
    }
    // default colour scheme for every profile
    }
    let Some(di) = t.find("\"defaults\"") else { return Err("no profiles.defaults in settings.json".into()) };
    let Some(open) = t[di..].find('{').map(|x| di + x) else { return Err("settings.json: defaults is not an object".into()) };
    let mut depth = 0i32; let mut close = None;
    for (i, ch) in t[open..].char_indices() { if ch == '{' { depth += 1; } else if ch == '}' { depth -= 1; if depth == 0 { close = Some(open + i); break; } } }
    let close = close.ok_or("settings.json: defaults is not closed")?;
    let body = t[open + 1..close].to_string();
    if body.contains("\"colorScheme\"") {
        log("terminal: profiles.defaults already has a colorScheme; the CuteOS scheme is added to the list but not made the default");
    } else {
        let more = !body.trim().is_empty();
        t.insert_str(open + 1, &block(&format!("            \"colorScheme\": \"CuteOS\"{}", if more { "," } else { "" })));
    }
    Ok(t)
}
fn finish_wt(path: &str, orig: &str, t: String) -> Result<bool, String> {
    if t == orig { return Ok(false); }
    let bak = format!("{}.cuteos-backup", path);
    if !std::path::Path::new(&bak).exists() { let _ = std::fs::write(&bak, orig); }
    std::fs::write(path, t).map_err(|e| e.to_string())?;
    Ok(true)
}
fn wt_remove(path: &str) -> bool {
    let Ok(orig) = std::fs::read_to_string(path) else { return false };
    if !orig.contains(BEGIN) { return false; }
    std::fs::write(path, strip_marked(&orig)).is_ok()
}

const CONSOLE: &str = "Console";
const STARTUP: &str = "Console\\%%Startup";
fn apply_terminal(c: &Cfg, ch: &mut Vec<String>) {
    // Windows Terminal: the CuteOS scheme on every profile
    let want = c.on("terminal.scheme");
    for p in wt_settings() {
        if !std::path::Path::new(&p).exists() { continue; }
        if want { match wt_apply(&p) { Ok(true) => ch.push("Windows Terminal: CuteOS colour scheme".into()), Ok(false) => {}, Err(e) => log(&format!("terminal: {} ({})", e, p)) } }
        else if wt_remove(&p) { ch.push("Windows Terminal: CuteOS colour scheme removed".into()); }
    }
    // Windows Terminal as the default terminal (documented Windows setting; used by cmd, PowerShell, WSL and console programs)
    let installed = wt_settings().iter().any(|p| std::path::Path::new(p).exists());
    if c.on("terminal.default_terminal") && installed {
        let a = reg::tweak(HKCU, STARTUP, "DelegationConsole", Val::Str("{2EACA947-7F5F-4CFA-BA87-8F7FBEEFBE69}".into()));
        let b = reg::tweak(HKCU, STARTUP, "DelegationTerminal", Val::Str("{E12CFF52-A866-4C77-9A90-F570A7AA2C6B}".into()));
        if a || b { ch.push("Windows Terminal is the default terminal".into()); }
    } else {
        let a = reg::revert(HKCU, STARTUP, "DelegationConsole");
        let b = reg::revert(HKCU, STARTUP, "DelegationTerminal");
        if a || b { ch.push("default terminal: Windows' own".into()); }
    }
    // classic console windows (conhost) get the same 16 colours
    let names = ["ColorTable00", "ColorTable01", "ColorTable02", "ColorTable03", "ColorTable04", "ColorTable05", "ColorTable06", "ColorTable07", "ColorTable08", "ColorTable09", "ColorTable10", "ColorTable11", "ColorTable12", "ColorTable13", "ColorTable14", "ColorTable15"];
    let mut any = false;
    let mut vals: Vec<u32> = (0..16).map(|i| colorref(SCHEME[CONSOLE_ORDER[i]].1)).collect();
    vals[0] = colorref(0x160F11);   // colour 0 is the console background
    vals[7] = colorref(0xFFF1D9);   // colour 7 is the default text
    for (i, n) in names.iter().enumerate() {
        if c.on("terminal.console_colors") { if reg::tweak(HKCU, CONSOLE, n, Val::Dword(vals[i])) { any = true; } }
        else if reg::revert(HKCU, CONSOLE, n) { any = true; }
    }
    if any { ch.push(if c.on("terminal.console_colors") { "console window colours".into() } else { "console window colours: Windows' own".into() }); }
}

// ---------------------------------------------------------------- entry points
/// Apply [accent], [syscolors], [effects], [fonts] and [terminal]. Returns what changed.
pub fn apply(c: &Cfg) -> Vec<String> {
    let mut ch: Vec<String> = Vec::new();
    apply_accent(c, &mut ch);
    apply_colors(c, &mut ch);
    apply_effects(c, &mut ch);
    apply_fonts(c, &mut ch);
    apply_terminal(c, &mut ch);
    ch
}

/// `cuteshell.exe restore`: put back what is not a registry value (those come back through reg::restore_all).
pub fn restore() -> usize {
    let mut n = 0;
    let b = bread();
    unsafe {
        for (key, get, set, kind) in EFFECTS.iter() {
            if let Some(v) = b.get(&format!("effects.{}", key)) { if let Some(cur) = spi_get(*get, *kind) { let o = v == "1"; if cur != o { spi_set(*set, *kind, o); } } n += 1; }
        }
        if let (Some(hn), Some(hi)) = (b.get("metrics.ncm"), b.get("metrics.icm")) {
            let (bn, bi) = (from_hex(hn), from_hex(hi));
            if bn.len() == std::mem::size_of::<NcMetrics>() && bi.len() == std::mem::size_of::<IconMetrics>() {
                let mut ncm: NcMetrics = std::ptr::read_unaligned(bn.as_ptr() as *const NcMetrics);
                let mut icm: IconMetrics = std::ptr::read_unaligned(bi.as_ptr() as *const IconMetrics);
                SystemParametersInfoW(0x2A, ncm.size, &mut ncm as *mut NcMetrics as *mut c_void, 3);
                SystemParametersInfoW(0x2E, icm.size, &mut icm as *mut IconMetrics as *mut c_void, 3);
                n += 1;
            }
        }
        if let Some(Ok(ov)) = b.get("metrics.contrast").map(|o| o.parse::<u32>()) { SystemParametersInfoW(0x200D, 0, ov as usize as *mut c_void, 3); n += 1; }
    }
    let _ = std::fs::remove_file(bpath());
    for p in wt_settings() { if wt_remove(&p) { n += 1; } }
    n
}
