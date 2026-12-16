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
thread_local! { static CTRLS: std::cell::RefCell<Vec<(HWND, bool)>> = const { std::cell::RefCell::new(Vec::new()) }; }   // (control, is a tree view)
unsafe extern "system" fn collect_ctrls(h: HWND, _l: isize) -> i32 {
    let mut cls = [0u16; 32];
    let n = GetClassNameW(h, cls.as_mut_ptr(), 32).max(0) as usize;
    let c = String::from_utf16_lossy(&cls[..n]);
    if c == "SysTreeView32" { CTRLS.with(|f| f.borrow_mut().push((h, true))); }
    else if c == "SysListView32" { CTRLS.with(|f| f.borrow_mut().push((h, false))); }
    1
}
fn corner_value(s: &str) -> Option<u32> { match s { "default" => Some(0), "square" | "donotround" => Some(1), "round" => Some(2), "small" => Some(3), _ => None } }
fn backdrop_value(s: &str) -> Option<u32> { match s { "default" | "auto" => Some(0), "none" => Some(1), "mica" => Some(2), "acrylic" => Some(3), "tabbed" => Some(4), _ => None } }
fn focus_value(s: &str) -> Option<u32> {
    let t = s.trim().to_lowercase();
    if t == "none" { Some(COLOR_NONE) } else { crate::look::hex(&t).map(colorref) }
}
thread_local! { static TREES: std::cell::RefCell<Vec<HWND>> = std::cell::RefCell::new(Vec::new()); }
unsafe extern "system" fn collect_trees(h: HWND, _l: isize) -> i32 {
    let mut cls = [0u16; 32];
    let n = GetClassNameW(h, cls.as_mut_ptr(), 32).max(0) as usize;
    if String::from_utf16_lossy(&cls[..n]) == "SysTreeView32" { TREES.with(|f| f.borrow_mut().push(h)); }
    1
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
        self.caption = colorref(parse_hex(&c.raw("theme.caption"), 0x18161D));
        self.border = colorref(parse_hex(&c.raw("theme.border"), 0xBEA9C7));
        if c.on("accent.sync_border") { if let Some(a) = crate::look::hex(&c.raw("accent.color")) { self.border = colorref(a); } }   // A3: one accent
        self.text = colorref(parse_hex(&c.raw("theme.text"), 0xF1EDF3));
        self.skip = c.raw("theme.skip").split(';').map(|s| s.trim().to_lowercase().trim_end_matches(".exe").to_string()).filter(|s| !s.is_empty()).collect();
        self.build = build;
        self.nav = if c.on("theme.explorer_bg") { Some(colorref(parse_hex(&c.raw("theme.explorer_bg_color"), 0x0C0B10))) } else { None };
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
        self.old_on = c.on("theme.old_tools") && build >= 22000;
        self.old_apps = c.raw("theme.old_tools_apps").split(';').map(|s| s.trim().to_lowercase().trim_end_matches(".exe").to_string()).filter(|s| !s.is_empty()).collect();
        self.old_bg = colorref(parse_hex(&c.raw("theme.old_tools_bg"), 0x18161D));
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
        if c == "CabinetWClass" { self.explorer_panes(h, name.as_str()); }
        if self.logged < 40 { self.logged += 1; log(&format!("theme: {} coloured (result 0x{:08X}){}", name, hr as u32, if self.rules.contains_key(name.trim_end_matches(".exe")) { " with its window rule" } else { "" })); }
        if self.done.len() > 3000 { self.done.clear(); }
        self.done.insert(h);
    }

    /// File Explorer's folder tree (left pane) is an ordinary tree-view control: the documented TVM_SETBKCOLOR message
    /// sets its background. A plain window message, nothing is loaded into Explorer. (The file list itself is drawn by
    /// Explorer's own DirectUI and cannot be reached this way.)
    unsafe fn explorer_panes(&mut self, h: HWND, name: &str) {
        let col = match self.nav { Some(c) => c, None => return };
        if name != "explorer" { return; }
        TREES.with(|f| f.borrow_mut().clear());
        EnumChildWindows(h, collect_trees, 0);
        let list = TREES.with(|f| f.borrow().clone());
        for t in list.iter() {
            let mut out = 0usize;
            SendMessageTimeoutW(*t, 0x111D, 0, col as isize, 0x0002, 200, &mut out);   // TVM_SETBKCOLOR, SMTO_ABORTIFHUNG
        }
        if self.logged < 40 { self.logged += 1; log(&format!("theme: Explorer folder tree background set on {} control(s)", list.len())); }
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

    /// A19: old-style Windows tools (Registry Editor, MMC...). Their tree and list panes are ordinary controls: the documented
    /// TVM_/LVM_ colour messages set background and text. Sent from outside, once per control; menus, scrollbars and headers stay as Windows draws them.
    unsafe fn old_tools(&mut self) {
        if !self.old_on || self.old_apps.is_empty() { return; }
        for h in Self::all_windows() {
            if IsWindowVisible(h) == 0 { continue; }
            let mut pid = 0u32;
            GetWindowThreadProcessId(h, &mut pid);
            let name = self.name_of(pid);
            let n = name.trim_end_matches(".exe");
            if name.is_empty() || self.blocked(&name) || !self.old_apps.iter().any(|a| a == n) { continue; }
            CTRLS.with(|f| f.borrow_mut().clear());
            EnumChildWindows(h, collect_ctrls, 0);
            let list = CTRLS.with(|f| f.borrow().clone());
            for (c, tree) in list {
                if self.panes.contains(&c) { continue; }
                let mut out = 0usize;
                let (bg, fg) = (self.old_bg as isize, self.text as isize);
                if tree {
                    SendMessageTimeoutW(c, 0x111D, 0, bg, 0x0002, 200, &mut out);   // TVM_SETBKCOLOR
                    SendMessageTimeoutW(c, 0x111E, 0, fg, 0x0002, 200, &mut out);   // TVM_SETTEXTCOLOR
                } else {
                    SendMessageTimeoutW(c, 0x1001, 0, bg, 0x0002, 200, &mut out);   // LVM_SETBKCOLOR
                    SendMessageTimeoutW(c, 0x1026, 0, bg, 0x0002, 200, &mut out);   // LVM_SETTEXTBKCOLOR
                    SendMessageTimeoutW(c, 0x1024, 0, fg, 0x0002, 200, &mut out);   // LVM_SETTEXTCOLOR
                }
                InvalidateRect(c, std::ptr::null(), 1);
                if self.panes.len() > 3000 { self.panes.clear(); }
                self.panes.insert(c);
                if self.logged < 40 { self.logged += 1; log(&format!("theme: {} pane themed ({})", n, if tree { "tree" } else { "list" })); }
            }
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
