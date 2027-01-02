// Window colours for every program: title bar, border and title text in the CuteOS palette.
// Done from outside with DwmSetWindowAttribute (a documented Windows 11 call that works on any window):
// no code is loaded into other programs, no process handle is opened (program names come from the process
// list), and nothing is touched while a game or other fullscreen app is in front. Games, launchers and
// anti-cheat programs are never touched, whatever the settings say. Undo: cuteshell.exe restore.
use crate::cfg::Cfg;
use crate::win::*;
use std::collections::{HashMap, HashSet};
use std::time::{Duration, Instant};

const DWMWA_USE_IMMERSIVE_DARK_MODE: u32 = 20;
const DWMWA_BORDER_COLOR: u32 = 34;
const DWMWA_CAPTION_COLOR: u32 = 35;
const DWMWA_TEXT_COLOR: u32 = 36;
const DWMWA_CORNER: u32 = 33;
const DWMWA_BACKDROP: u32 = 38;
const COLOR_DEFAULT: u32 = 0xFFFF_FFFF;
const COLOR_NONE: u32 = 0xFFFF_FFFE;   // DWMWA_COLOR_NONE: no border at all

// program-name prefixes that are never touched (lower case, without .exe)
const NEVER: &[&str] = &[
    "valorant", "vgc", "vgtray", "vanguard", "riotclient", "leagueclient", "league of legends", "fortnite", "easyanticheat", "beclient",
    "battleye", "epicgameslauncher", "epicwebhelper", "eosoverlay", "steam", "javaw", "minecraft", "cs2", "csgo", "gta5", "r5apex",
    "robloxplayer", "eldenring", "overwatch", "dota2", "modernwarfare", "blackops", "destiny2", "rainbowsix", "escapefromtarkov", "faceit", "esea",
];
// window classes that are the desktop itself
const SKIP_CLASS: &[&str] = &["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland"];

/// A4: per-program window rule. Every field is optional (None = leave the general setting).
#[derive(Clone, Default)]
struct Rule { caption: Option<u32>, border: Option<u32>, text: Option<u32>, corner: Option<u32>, backdrop: Option<u32> }

pub struct Theme {
    pub on: bool,
    dark: bool,
    caption: u32, border: u32, text: u32,
    skip: Vec<String>,
    build: u32,
    done: HashSet<HWND>,
    names: HashMap<u32, String>,
    names_at: Option<Instant>,
    logged: u32,
    nav: Option<u32>,   // Explorer's folder tree background (COLORREF), None = Windows' own
    rules: HashMap<String, Rule>,
    focus_active: Option<u32>, focus_inactive: Option<u32>,   // A5: None = same as the general border
    last_fg: HWND,
    wname: HashMap<HWND, String>,
    old_on: bool, old_apps: Vec<String>, old_bg: u32,
    panes: HashSet<HWND>,
}

fn colorref(hex: u32) -> u32 { ((hex >> 16) & 255) | (hex & 0xFF00) | ((hex & 255) << 16) }

fn parse_hex(s: &str, def: u32) -> u32 {
    u32::from_str_radix(s.trim().trim_start_matches('#'), 16).map(|v| v & 0xFF_FFFF).unwrap_or(def)
}

thread_local! { static FOUND: std::cell::RefCell<Vec<HWND>> = const { std::cell::RefCell::new(Vec::new()) }; }
// control kinds: 1 tree view, 2 list view, 3 status bar, 4 list header, 5 edit / combo box / list box, 6 scroll bar
thread_local! { static CTRLS: std::cell::RefCell<Vec<(HWND, u8)>> = const { std::cell::RefCell::new(Vec::new()) }; }
unsafe extern "system" fn collect_ctrls(h: HWND, _l: isize) -> i32 {
    let mut cls = [0u16; 40];
    let n = GetClassNameW(h, cls.as_mut_ptr(), 40).max(0) as usize;
    let c = String::from_utf16_lossy(&cls[..n]);
    let kind = match c.as_str() {
        "SysTreeView32" => 1, "SysListView32" => 2, "msctls_statusbar32" => 3, "SysHeader32" => 4,
        "Edit" | "ComboBox" | "ComboLBox" | "ListBox" | "RichEdit20W" | "RICHEDIT50W" => 5, "ScrollBar" => 6, _ => 0,
    };
    if kind != 0 { CTRLS.with(|f| f.borrow_mut().push((h, kind))); }
    1
}
// the programs whose tree / list panes are always themed (added to the list in the config)
const OLD_DEFAULT: &[&str] = &["regedit", "regedt32", "mmc", "msinfo32", "resmon", "perfmon", "control", "odbcad32", "msconfig", "dxdiag", "charmap", "cleanmgr", "dfrgui", "mstsc", "netplwiz", "systempropertiesadvanced", "wbemtest", "eudcedit", "verifier"];
fn theme_name(kind: u8, explorer: bool) -> Option<&'static str> {
    match kind { 1 | 2 | 6 => Some("DarkMode_Explorer"), 4 => Some("DarkMode_ItemsView"), 5 => if explorer { None } else { Some("DarkMode_CFD") }, _ => None }
}
fn corner_value(s: &str) -> Option<u32> { match s { "default" => Some(0), "square" | "donotround" => Some(1), "round" => Some(2), "small" => Some(3), _ => None } }
fn backdrop_value(s: &str) -> Option<u32> { match s { "default" | "auto" => Some(0), "none" => Some(1), "mica" => Some(2), "acrylic" => Some(3), "tabbed" => Some(4), _ => None } }
fn focus_value(s: &str) -> Option<u32> {
    let t = s.trim().to_lowercase();
    if t == "none" { Some(COLOR_NONE) } else { crate::look::hex(&t).map(colorref) }
}
unsafe extern "system" fn collect(h: HWND, _l: isize) -> i32 { FOUND.with(|f| f.borrow_mut().push(h)); 1 }

impl Theme {
    pub fn new() -> Theme {
        Theme { on: false, dark: true, caption: 0, border: 0, text: 0, skip: Vec::new(), build: 0, done: HashSet::new(), names: HashMap::new(), names_at: None, logged: 0, nav: None, rules: HashMap::new(), focus_active: None, focus_inactive: None, last_fg: 0, wname: HashMap::new(), old_on: false, old_apps: Vec::new(), old_bg: 0, panes: HashSet::new() }
    }

    /// (Re)load the settings. Returns true when the colours were on before and are off now (caller resets windows).
    pub fn load(&mut self, c: &Cfg, build: u32) -> bool {
        let was = self.on;
        self.on = c.on("theme.windows") && build >= 22000;
        self.dark = c.on("theme.dark");
        self.caption = colorref(parse_hex(&c.raw("theme.caption"), 0x241719));
        self.border = colorref(parse_hex(&c.raw("theme.border"), 0xFF796D));
        if c.on("accent.sync_border") { if let Some(a) = crate::look::hex(&c.raw("accent.color")) { self.border = colorref(a); } }   // A3: one accent
        self.text = colorref(parse_hex(&c.raw("theme.text"), 0xFFF1D9));
        self.skip = c.raw("theme.skip").split(';').map(|s| s.trim().to_lowercase().trim_end_matches(".exe").to_string()).filter(|s| !s.is_empty()).collect();
        self.build = build;
        self.nav = if c.on("theme.explorer_bg") { Some(colorref(parse_hex(&c.raw("theme.explorer_bg_color"), 0x160F11))) } else { None };
        self.focus_active = focus_value(&c.raw("focus.active_border"));
        self.focus_inactive = focus_value(&c.raw("focus.inactive_border"));
        self.rules.clear();
        for (k, v) in c.map.iter() {
            let Some(name) = k.strip_prefix("rules.") else { continue };
            let mut r = Rule::default();
            for tok in v.split(|ch: char| ch.is_whitespace() || ch == ';').filter(|t| !t.is_empty()) {
                let Some((a, b)) = tok.split_once('=') else { continue };
                let b = b.trim().to_lowercase();
                match a.trim().to_lowercase().as_str() {
                    "caption" => r.caption = crate::look::hex(&b).map(colorref),
                    "border" => r.border = if b == "none" { Some(COLOR_NONE) } else { crate::look::hex(&b).map(colorref) },
                    "text" => r.text = crate::look::hex(&b).map(colorref),
                    "corner" => r.corner = corner_value(&b),
                    "backdrop" => r.backdrop = backdrop_value(&b),
                    _ => {}
                }
            }
            self.rules.insert(name.trim().to_lowercase().trim_end_matches(".exe").to_string(), r);
        }
        // Seaside Glass uses only documented DWM attributes for apps that support them.
        // Explicit per-app overrides always win. Other styles reset the preset backdrop.
        if build >= 22621 {
            let seaside = c.s("cutetool.style") == "seaside";
            for name in ["explorer", "taskmgr", "systemsettings"] {
                self.rules.entry(name.to_string()).or_insert_with(|| Rule {
                    caption: if seaside { Some(COLOR_DEFAULT) } else { None },
                    backdrop: Some(if seaside { 3 } else { 0 }),
                    ..Rule::default()
                });
            }
        }
        self.old_on = c.on("theme.old_tools") && build >= 22000;
        self.old_apps = c.raw("theme.old_tools_apps").split(';').map(|s| s.trim().to_lowercase().trim_end_matches(".exe").to_string()).filter(|s| !s.is_empty()).collect();
        for d in OLD_DEFAULT { if !self.old_apps.iter().any(|a| a == d) { self.old_apps.push(d.to_string()); } }
        self.old_bg = colorref(parse_hex(&c.raw("theme.old_tools_bg"), 0x241719));
        // Migrate only the former Seaside palette defaults, not user custom colors.
        if c.s("cutetool.style") == "seaside" {
            if self.caption == colorref(0x26293D) { self.caption = colorref(0x171318); }
            if self.nav == Some(colorref(0x191B2A)) { self.nav = Some(colorref(0x09090B)); }
            if self.old_bg == colorref(0x26293D) { self.old_bg = colorref(0x171318); }
            if self.focus_inactive == Some(colorref(0x605575)) { self.focus_inactive = Some(colorref(0x392530)); }
        }
        self.done.clear(); self.wname.clear(); self.panes.clear();
        was && !self.on
    }

    fn refresh_names(&mut self) {
        if let Some(t) = self.names_at { if t.elapsed() < Duration::from_millis(1500) { return; } }
        self.names_at = Some(Instant::now());
        self.names.clear();
        unsafe {
            let snap = CreateToolhelp32Snapshot(0x2, 0);   // TH32CS_SNAPPROCESS: the process list only, no process is opened
            if snap == -1 || snap == 0 { return; }
            let mut e: PROCESSENTRY32W = std::mem::zeroed();
            e.dwSize = std::mem::size_of::<PROCESSENTRY32W>() as u32;
            let mut ok = Process32FirstW(snap, &mut e);
            while ok != 0 {
                let n = e.szExeFile.iter().position(|&c| c == 0).unwrap_or(260);
                self.names.insert(e.th32ProcessID, String::from_utf16_lossy(&e.szExeFile[..n]).to_lowercase());
                ok = Process32NextW(snap, &mut e);
            }
            CloseHandle(snap);
        }
    }

    fn name_of(&mut self, pid: u32) -> String {
        if !self.names.contains_key(&pid) { self.names_at = None; self.refresh_names(); } else { self.refresh_names(); }
        self.names.get(&pid).cloned().unwrap_or_default()
    }

    fn blocked(&self, exe: &str) -> bool {
        let n = exe.trim_end_matches(".exe");
        NEVER.iter().any(|p| n.starts_with(p)) || self.skip.iter().any(|s| n == s)
    }

    /// Colour one window if it is an ordinary program window (title bar, visible, not a game).
    pub unsafe fn apply(&mut self, h: HWND) {
        if !self.on || h == 0 || self.done.contains(&h) || IsWindowVisible(h) == 0 { return; }
        let st = GetWindowLongPtrW(h, -16);
        if st & 0x00C0_0000 != 0x00C0_0000 || st & 0x4000_0000 != 0 { return; }   // needs a real title bar, top level
        let mut cls = [0u16; 64];
        let n = GetClassNameW(h, cls.as_mut_ptr(), 64).max(0) as usize;
        let c = String::from_utf16_lossy(&cls[..n]);
        if c.starts_with("CuteShell") || SKIP_CLASS.contains(&c.as_str()) { return; }
        if fullscreen_busy() { if self.logged < 40 { self.logged += 1; log("theme: paused, a fullscreen app is in front"); } return; }   // touch nothing (retried later)
        let mut pid = 0u32;
        GetWindowThreadProcessId(h, &mut pid);
        let name = self.name_of(pid);
        if name.is_empty() || self.blocked(&name) { return; }
        if self.dark { let v: i32 = 1; DwmSetWindowAttribute(h, DWMWA_USE_IMMERSIVE_DARK_MODE, &v as *const i32 as *const std::ffi::c_void, 4); }
        let key = name.trim_end_matches(".exe").to_string();
        let rule = self.rules.get(&key).cloned().unwrap_or_default();
        let active = GetForegroundWindow() == h;
        let mut hr = 0;
        for (attr, v) in [(DWMWA_CAPTION_COLOR, rule.caption.unwrap_or(self.caption)), (DWMWA_BORDER_COLOR, self.border_for(&rule, active)), (DWMWA_TEXT_COLOR, rule.text.unwrap_or(self.text))] {
            hr |= DwmSetWindowAttribute(h, attr, &v as *const u32 as *const std::ffi::c_void, 4);
        }
        if let Some(v) = rule.corner { DwmSetWindowAttribute(h, DWMWA_CORNER, &v as *const u32 as *const std::ffi::c_void, 4); }
        if let Some(v) = rule.backdrop { DwmSetWindowAttribute(h, DWMWA_BACKDROP, &v as *const u32 as *const std::ffi::c_void, 4); }
        if self.wname.len() > 3000 { self.wname.clear(); }
        self.wname.insert(h, key);
        if c == "CabinetWClass" { self.panes_in(h, "explorer", true); }
        if self.logged < 40 { self.logged += 1; log(&format!("theme: {} coloured (result 0x{:08X}){}", name, hr as u32, if self.rules.contains_key(name.trim_end_matches(".exe")) { " with its window rule" } else { "" })); }
        if self.done.len() > 3000 { self.done.clear(); }
        self.done.insert(h);
    }

    fn border_for(&self, rule: &Rule, active: bool) -> u32 {
        if let Some(b) = rule.border { return b; }
        (if active { self.focus_active } else { self.focus_inactive }).unwrap_or(self.border)
    }

    /// A5: another window became active - the previous one gets the inactive border, the new one the active border.
    pub unsafe fn focus_changed(&mut self, fg: HWND) {
        let prev = self.last_fg;
        self.last_fg = fg;
        if !self.on || (self.focus_active.is_none() && self.focus_inactive.is_none()) || fullscreen_busy() { return; }
        for h in [prev, fg] {
            if h == 0 || !self.done.contains(&h) { continue; }
            let rule = self.wname.get(&h).and_then(|n| self.rules.get(n)).cloned().unwrap_or_default();
            let v = self.border_for(&rule, h == fg);
            DwmSetWindowAttribute(h, DWMWA_BORDER_COLOR, &v as *const u32 as *const std::ffi::c_void, 4);
        }
    }

    /// Dark colours for the ordinary controls inside one program window, sent as plain window messages from outside
    /// (TVM_ / LVM_ / SB_ colour messages) plus the dark control themes. Controls are remembered, so a pane that Explorer or a
    /// tool creates later (the folder tree appears after the window) is picked up by the next scan. A refused message
    /// (a program running as administrator while CuteShell is not: Windows blocks it) is written to the log once.
    unsafe fn panes_in(&mut self, top: HWND, label: &str, explorer: bool) {
        if explorer && self.nav.is_none() { return; }
        CTRLS.with(|f| f.borrow_mut().clear());
        EnumChildWindows(top, collect_ctrls, 0);
        let list = CTRLS.with(|f| f.borrow().clone());
        let (bg, fg) = (if explorer { self.nav.unwrap_or(self.old_bg) } else { self.old_bg } as isize, self.text as isize);
        let mut themed = 0;
        for (c, kind) in list {
            if explorer && kind != 1 { continue; }   // Explorer's file list is drawn by its own DirectUI: Windows dark mode darkens that
            if self.panes.contains(&c) { continue; }
            let mut out = 0usize;
            let mut sent = 1isize;
            match kind {
                1 => {
                    sent = SendMessageTimeoutW(c, 0x111D, 0, bg, 0x0002, 200, &mut out);   // TVM_SETBKCOLOR
                    SendMessageTimeoutW(c, 0x111E, 0, fg, 0x0002, 200, &mut out);          // TVM_SETTEXTCOLOR
                    SendMessageTimeoutW(c, 0x1128, 0, 0x3A3761, 0x0002, 200, &mut out);    // TVM_SETLINECOLOR
                }
                2 => {
                    sent = SendMessageTimeoutW(c, 0x1001, 0, bg, 0x0002, 200, &mut out);   // LVM_SETBKCOLOR
                    SendMessageTimeoutW(c, 0x1026, 0, bg, 0x0002, 200, &mut out);          // LVM_SETTEXTBKCOLOR
                    SendMessageTimeoutW(c, 0x1024, 0, fg, 0x0002, 200, &mut out);          // LVM_SETTEXTCOLOR
                }
                3 => { sent = SendMessageTimeoutW(c, 0x2001, 0, bg, 0x0002, 200, &mut out); }   // SB_SETBKCOLOR
                _ => {}
            }
            if sent == 0 {
                if self.logged < 60 { self.logged += 1; log(&format!("theme: {} control refused the colour message (error {}) - a program running as administrator cannot be coloured by a CuteShell that is not; start CuteShell as administrator", label, std::io::Error::last_os_error().raw_os_error().unwrap_or(0))); }
            } else {
                if self.dark { if let Some(t) = theme_name(kind, explorer) { let w = wide(t); SetWindowTheme(c, w.as_ptr(), std::ptr::null()); } }
                InvalidateRect(c, std::ptr::null(), 1);
                themed += 1;
            }
            if self.panes.len() > 3000 { self.panes.clear(); }
            self.panes.insert(c);
        }
        if themed > 0 {
            if self.dark && !explorer { let w = wide("DarkMode_Explorer"); SetWindowTheme(top, w.as_ptr(), std::ptr::null()); }
            if self.logged < 60 { self.logged += 1; log(&format!("theme: {} - {} control(s) themed", label, themed)); }
        }
    }

    /// File Explorer windows and the old-style tools (Registry Editor, MMC, System Information...): every scan themes the controls
    /// that did not exist before. Menus and title buttons stay as Windows draws them.
    pub unsafe fn old_tools(&mut self) {
        if !self.on { return; }
        for h in Self::all_windows() {
            if IsWindowVisible(h) == 0 { continue; }
            let mut cls = [0u16; 64];
            let n = GetClassNameW(h, cls.as_mut_ptr(), 64).max(0) as usize;
            let c = String::from_utf16_lossy(&cls[..n]);
            let mut pid = 0u32;
            GetWindowThreadProcessId(h, &mut pid);
            let name = self.name_of(pid);
            if name.is_empty() || self.blocked(&name) { continue; }
            let n = name.trim_end_matches(".exe").to_string();
            if (c == "CabinetWClass" || c == "ExploreWClass") && n == "explorer" { self.panes_in(h, "explorer", true); continue; }
            if self.old_on && self.old_apps.iter().any(|a| *a == n) { self.panes_in(h, &n, false); }
        }
    }

    fn all_windows() -> Vec<HWND> {
        FOUND.with(|f| f.borrow_mut().clear());
        unsafe { EnumWindows(collect, 0); }
        FOUND.with(|f| f.borrow().clone())
    }

    /// Colour every window that is open now.
    pub unsafe fn sweep(&mut self) {
        if !self.on || fullscreen_busy() { return; }
        for h in Self::all_windows() { self.apply(h); }
        self.old_tools();
    }

    /// Back to Windows' own title bar colours (not during a fullscreen app).
    pub unsafe fn reset_all(&mut self) {
        self.done.clear();
        if fullscreen_busy() { return; }
        for h in Self::all_windows() {
            if IsWindowVisible(h) == 0 { continue; }
            let st = GetWindowLongPtrW(h, -16);
            if st & 0x00C0_0000 != 0x00C0_0000 { continue; }
            let mut pid = 0u32;
            GetWindowThreadProcessId(h, &mut pid);
            let name = self.name_of(pid);
            if name.is_empty() || self.blocked(&name) { continue; }
            for attr in [DWMWA_CAPTION_COLOR, DWMWA_BORDER_COLOR, DWMWA_TEXT_COLOR] {
                DwmSetWindowAttribute(h, attr, &COLOR_DEFAULT as *const u32 as *const std::ffi::c_void, 4);
            }
            if self.rules.contains_key(name.trim_end_matches(".exe")) {
                let zero = 0u32;
                for attr in [DWMWA_CORNER, DWMWA_BACKDROP] { DwmSetWindowAttribute(h, attr, &zero as *const u32 as *const std::ffi::c_void, 4); }
            }
        }
    }
}
