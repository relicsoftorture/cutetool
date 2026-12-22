// Window colours for every program: title bar, border and title text in the CuteOS palette.
// Done from outside with DwmSetWindowAttribute (a documented Windows 11 call that works on any window):
// no code is loaded into other programs, no process handle is opened (program names come from the process
// list), and nothing is touched while a game or other fullscreen app is in front. Games, launchers and
// anti-cheat programs are never touched, whatever the settings say. Undo: cuteshell.exe restore.
//
// Event driven: windows are found when Windows says they appeared, became active or went away. Every attribute of every window
// keeps its own result (slots.rs): refused values get a few more tries, accepted ones are never written twice, and when a rule or
// program is taken out, what was there before comes back.
use crate::cfg::Cfg;
use crate::win::*;
use crate::slots::{self, Slots, State};
use std::collections::HashMap;
use std::time::{Duration, Instant};

const DWMWA_USE_IMMERSIVE_DARK_MODE: u32 = 20;
const DWMWA_BORDER_COLOR: u32 = 34;
const DWMWA_CAPTION_COLOR: u32 = 35;
const DWMWA_TEXT_COLOR: u32 = 36;
const DWMWA_CORNER: u32 = 33;
const DWMWA_BACKDROP: u32 = 38;
const ATTR: [u32; slots::N] = [DWMWA_USE_IMMERSIVE_DARK_MODE, DWMWA_CAPTION_COLOR, DWMWA_BORDER_COLOR, DWMWA_TEXT_COLOR, DWMWA_CORNER, DWMWA_BACKDROP];
const COLOR_DEFAULT: u32 = 0xFFFF_FFFF;
const COLOR_NONE: u32 = 0xFFFF_FFFE;   // DWMWA_COLOR_NONE: no border at all

// program-name prefixes that are never touched (lower case, without .exe)
const NEVER: &[&str] = &[
    "valorant", "vgc", "vgtray", "vanguard", "riotclient", "leagueclient", "league of legends", "fortnite", "easyanticheat", "beclient",
    "battleye", "epicgameslauncher", "epicwebhelper", "eosoverlay", "steam", "javaw", "minecraft", "cs2", "csgo", "gta5", "r5apex",
    "robloxplayer", "eldenring", "overwatch", "dota2", "modernwarfare", "blackops", "destiny2", "rainbowsix", "escapefromtarkov", "faceit", "esea",
];
const DEF: [u32; slots::N] = [0, COLOR_DEFAULT, COLOR_DEFAULT, COLOR_DEFAULT, 0, 0];   // Windows' own look
// window classes that are the desktop itself
const SKIP_CLASS: &[&str] = &["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland"];

/// A4: per-program window rule. Every field is optional (None = leave the general setting).
#[derive(Clone, Default)]
struct Rule { caption: Option<u32>, border: Option<u32>, text: Option<u32>, corner: Option<u32>, backdrop: Option<u32> }

/// One control CuteShell coloured, with the colours it had (list views can be asked; tree views and status bars go back to "default").
struct Pane { kind: u8, orig: [u32; 3] }
struct Win { pid: u32, tid: u32, class: String, name: String, slots: Slots, custom_frame: bool, host: bool, panes: HashMap<HWND, Pane>, refused: u32, logged: bool }

pub struct Theme {
    pub on: bool,
    dark: bool,
    caption: u32, border: u32, text: u32,
    skip: Vec<String>,
    wins: HashMap<HWND, Win>,
    names: HashMap<u32, String>,
    names_at: Option<Instant>,
    logged: u32,
    nav: Option<u32>,   // Explorer's folder tree background (COLORREF), None = Windows' own
    rules: HashMap<String, Rule>,
    focus_active: Option<u32>, focus_inactive: Option<u32>,   // A5: None = same as the general border
    last_fg: HWND,
    old_on: bool, old_apps: Vec<String>, old_bg: u32,
    contrast: bool,                      // Windows high contrast is on: hands off
    missed: bool,                        // windows appeared while a fullscreen app was in front
    retry: HashMap<HWND, u64>,           // windows with a value to try again, and when
    scan: HashMap<HWND, u64>,            // windows whose controls are to be looked at, and when
    t0: Instant,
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
fn dwm_get(h: HWND, attr: u32) -> Option<u32> { let mut v = 0u32; if unsafe { DwmGetWindowAttribute(h, attr, &mut v as *mut u32 as *mut std::ffi::c_void, 4) } == 0 { Some(v) } else { None } }
fn dwm_set(h: HWND, attr: u32, v: u32) -> i32 { unsafe { DwmSetWindowAttribute(h, attr, &v as *const u32 as *const std::ffi::c_void, 4) } }
fn class_of(h: HWND) -> String { let mut c = [0u16; 64]; let n = unsafe { GetClassNameW(h, c.as_mut_ptr(), 64) }.max(0) as usize; String::from_utf16_lossy(&c[..n]) }
pub fn high_contrast() -> bool {
    #[repr(C)] struct Hc { size: u32, flags: u32, scheme: *mut u16 }
    let mut h = Hc { size: std::mem::size_of::<Hc>() as u32, flags: 0, scheme: std::ptr::null_mut() };
    unsafe { SystemParametersInfoW(0x42, h.size, &mut h as *mut Hc as *mut std::ffi::c_void, 0) != 0 && h.flags & 1 != 0 }
}
unsafe extern "system" fn collect(h: HWND, _l: isize) -> i32 { FOUND.with(|f| f.borrow_mut().push(h)); 1 }

impl Theme {
    pub fn new() -> Theme {
        Theme { on: false, dark: true, caption: 0, border: 0, text: 0, skip: Vec::new(), wins: HashMap::new(), names: HashMap::new(), names_at: None, logged: 0, nav: None, rules: HashMap::new(), focus_active: None, focus_inactive: None, last_fg: 0,
            old_on: false, old_apps: Vec::new(), old_bg: 0, contrast: false, missed: false, retry: HashMap::new(), scan: HashMap::new(), t0: Instant::now() }
    }
    fn now(&self) -> u64 { self.t0.elapsed().as_millis() as u64 }

    /// (Re)load the settings. The caller then calls `sweep`, which brings every window to the new settings: added, changed and removed.
    pub unsafe fn load(&mut self, c: &Cfg, build: u32) {
        self.on = c.on("theme.windows") && build >= 22000;
        self.dark = c.on("theme.dark");
        self.contrast = high_contrast();
        self.caption = colorref(parse_hex(&c.raw("theme.caption"), 0x241719));
        self.border = colorref(parse_hex(&c.raw("theme.border"), 0xFF796D));
        if c.on("accent.sync_border") { if let Some(a) = crate::look::hex(&c.raw("accent.color")) { self.border = colorref(a); } }   // A3: one accent
        self.text = colorref(parse_hex(&c.raw("theme.text"), 0xFFF1D9));
        self.skip = c.raw("theme.skip").split(';').map(|s| s.trim().to_lowercase().trim_end_matches(".exe").to_string()).filter(|s| !s.is_empty()).collect();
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
        self.old_on = c.on("theme.old_tools") && build >= 22000;
        self.old_apps = c.raw("theme.old_tools_apps").split(';').map(|s| s.trim().to_lowercase().trim_end_matches(".exe").to_string()).filter(|s| !s.is_empty()).collect();
        for d in OLD_DEFAULT { if !self.old_apps.iter().any(|a| a == d) { self.old_apps.push(d.to_string()); } }
        self.old_bg = colorref(parse_hex(&c.raw("theme.old_tools_bg"), 0x241719));
        // the controls get their colours again with the new settings
        let hosts: Vec<HWND> = self.wins.iter().filter(|(_, w)| !w.panes.is_empty()).map(|(h, _)| *h).collect();
        for h in hosts { self.panes_back(h); }
        self.retry.clear(); self.scan.clear();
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

    fn never(n: &str) -> bool { NEVER.iter().any(|p| n.starts_with(p)) }
    fn skipped(&self, n: &str) -> bool { self.skip.iter().any(|s| n == s) }
    fn is_host(&self, w_class: &str, n: &str) -> bool { ((w_class == "CabinetWClass" || w_class == "ExploreWClass") && n == "explorer") || self.old_apps.iter().any(|a| a == n) }

    /// What the settings say about one window right now.
    fn wanted(&self, n: &str, active: bool) -> [Option<u32>; slots::N] {
        if !self.on || self.contrast || self.skipped(n) { return [None; slots::N]; }
        let r = self.rules.get(n).cloned().unwrap_or_default();
        [if self.dark { Some(1) } else { None }, Some(r.caption.unwrap_or(self.caption)), Some(self.border_for(&r, active)), Some(r.text.unwrap_or(self.text)), r.corner, r.backdrop]
    }

    /// A window went away (or its number belongs to a new window now).
    pub fn forget(&mut self, h: HWND) { if self.wins.remove(&h).is_some() { self.retry.remove(&h); self.scan.remove(&h); } }

    /// Something appeared: a program window, or a control inside a window whose controls are coloured.
    pub unsafe fn appeared(&mut self, h: HWND) {
        if h == 0 { return; }
        if GetWindowLongPtrW(h, -16) & 0x4000_0000 != 0 {   // a child: Explorer's folder tree is made after its window
            let root = GetAncestor(h, 2);
            let t = self.now() + 200;
            if self.wins.get(&root).map(|w| w.host).unwrap_or(false) { self.scan.entry(root).or_insert(t); }
            return;
        }
        self.apply(h);
    }

    /// Bring one window to the settings, if it is an ordinary program window (title bar, visible, not a game).
    pub unsafe fn apply(&mut self, h: HWND) {
        if h == 0 || (!self.on && self.wins.is_empty()) { return; }
        let mut pid = 0u32;
        let tid = GetWindowThreadProcessId(h, &mut pid);
        if tid == 0 { self.forget(h); return; }
        if self.wins.get(&h).map(|w| w.pid != pid || w.tid != tid || w.class != class_of(h)).unwrap_or(false) { self.forget(h); }   // the number was used again by another window
        if !self.wins.contains_key(&h) {
            if !self.on || self.contrast || IsWindowVisible(h) == 0 { return; }
            let st = GetWindowLongPtrW(h, -16);
            if st & 0x00C0_0000 != 0x00C0_0000 || st & 0x4000_0000 != 0 { return; }   // needs a real title bar, top level
            let class = class_of(h);
            if class.starts_with("CuteShell") || SKIP_CLASS.contains(&class.as_str()) { return; }
            if fullscreen_busy() { if self.logged < 40 && !self.missed { self.logged += 1; log("theme: paused, a fullscreen app is in front"); } self.missed = true; return; }   // done when it is left
            let exe = self.name_of(pid);
            let name = exe.trim_end_matches(".exe").to_string();
            if name.is_empty() || Self::never(&name) || self.skipped(&name) { return; }
            let host = self.is_host(&class, &name);
            // a program that draws its own title bar has its contents where the title bar would be: only the border is Windows'
            let (mut r, mut p) = (RECT::default(), POINT::default());
            GetWindowRect(h, &mut r); ClientToScreen(h, &mut p);
            let iconic = r.left <= -30000;
            self.wins.insert(h, Win { pid, tid, class, name, slots: Slots::default(), custom_frame: !iconic && p.y - r.top < 12, host, panes: HashMap::new(), refused: 0, logged: false });
        } else if fullscreen_busy() { self.missed = true; return; }
        self.bring(h);
    }

    unsafe fn bring(&mut self, h: HWND) {
        let (now, active) = (self.now(), GetForegroundWindow() == h);
        let Some(name) = self.wins.get(&h).map(|w| w.name.clone()) else { return };
        let want = self.wanted(&name, active);
        let ruled = self.rules.contains_key(&name);
        let Some(w) = self.wins.get_mut(&h) else { return };
        let next = w.slots.step(&want, now, &DEF, &mut |i| dwm_get(h, ATTR[i]).filter(|v| want[i] != Some(*v)), &mut |i, v| dwm_set(h, ATTR[i], v));
        let frame = [slots::CAPTION, slots::BORDER, slots::TEXT];
        let bad = frame.iter().find_map(|i| match w.slots.state(*i) { State::Refused(hr) => Some(hr), _ => None });
        let done = frame.iter().all(|i| w.slots.state(*i) == State::Done);
        if !w.logged && (done || bad.is_some()) && self.logged < 60 {
            w.logged = true; self.logged += 1;
            log(&format!("theme: {}.exe {} (result 0x{:08X}){}", name, if done { "coloured" } else { "refused" }, bad.unwrap_or(0) as u32, if ruled { " with its window rule" } else { "" }));
        }
        match next { Some(t) => { self.retry.insert(h, t); } None => { self.retry.remove(&h); } }
        if want == [None; slots::N] { self.panes_back(h); if let Some(w) = self.wins.get(&h) { if !w.slots.touched() { self.forget(h); } } }
        else if self.wins.get(&h).map(|w| w.host).unwrap_or(false) { self.panes_in(h); }
    }

    /// Work that was put off: refused values and new controls. Returns the pause until the next piece (ms), or None when nothing waits.
    pub unsafe fn pending(&mut self) -> Option<u32> {
        if self.retry.is_empty() && self.scan.is_empty() { return None; }
        if fullscreen_busy() { self.missed = true; self.retry.clear(); self.scan.clear(); return None; }
        let now = self.now();
        let due: Vec<HWND> = self.retry.iter().filter(|(_, t)| **t <= now).map(|(h, _)| *h).collect();
        for h in due { self.retry.remove(&h); self.apply(h); }
        let due: Vec<HWND> = self.scan.iter().filter(|(_, t)| **t <= now).map(|(h, _)| *h).collect();
        for h in due { self.scan.remove(&h); self.panes_in(h); }
        self.retry.values().chain(self.scan.values()).min().map(|t| (t.saturating_sub(now) as u32).clamp(15, 10_000))
    }

    fn border_for(&self, rule: &Rule, active: bool) -> u32 {
        if let Some(b) = rule.border { return b; }
        (if active { self.focus_active } else { self.focus_inactive }).unwrap_or(self.border)
    }

    /// A5: another window became active - the previous one gets the inactive border, the new one the active border.
    pub unsafe fn focus_changed(&mut self, fg: HWND) {
        let prev = std::mem::replace(&mut self.last_fg, fg);
        if fullscreen_busy() { return; }
        if self.missed { self.missed = false; self.sweep(); return; }   // back from a game: catch up once
        for h in [prev, fg] { if h != 0 && self.wins.contains_key(&h) { self.apply(h); } }
        if prev != fg && !self.wins.contains_key(&fg) { self.apply(fg); }
    }

    /// Windows' own colours changed (light / dark, high contrast, another theme): programs may have set theirs again.
    pub unsafe fn settings_changed(&mut self) {
        self.contrast = high_contrast();
        for w in self.wins.values_mut() { w.slots.again(); }
        self.sweep();
    }

    /// Dark colours for the ordinary controls inside one program window, sent as plain window messages from outside
    /// (TVM_ / LVM_ / SB_ colour messages) plus the dark control themes. A refused message (a program running as administrator while
    /// CuteShell is not: Windows blocks it) is counted and written to the log once; the elevated helper colours those windows.
    unsafe fn panes_in(&mut self, top: HWND) {
        let Some(name) = self.wins.get(&top).map(|w| w.name.clone()) else { return };
        let explorer = name == "explorer";
        if !self.on || self.contrast || self.skipped(&name) || (explorer && self.nav.is_none()) || (!explorer && !self.old_on) || fullscreen_busy() { return; }
        CTRLS.with(|f| f.borrow_mut().clear());
        EnumChildWindows(top, collect_ctrls, 0);
        let list = CTRLS.with(|f| std::mem::take(&mut *f.borrow_mut()));
        let (bg, fg) = (if explorer { self.nav.unwrap_or(self.old_bg) } else { self.old_bg } as isize, self.text as isize);
        let dark = self.dark;
        let Some(w) = self.wins.get_mut(&top) else { return };
        let alive: std::collections::HashSet<HWND> = list.iter().map(|x| x.0).collect();
        w.panes.retain(|h, _| alive.contains(h));
        let (mut themed, mut refused) = (0, 0);
        for (c, kind) in list {
            if explorer && kind != 1 { continue; }   // Explorer's file list is drawn by its own DirectUI: Windows dark mode darkens that
            if w.panes.contains_key(&c) { continue; }
            let send = |m: u32, l: isize| -> Option<usize> { let mut out = 0usize; if SendMessageTimeoutW(c, m, 0, l, 0x0002, 200, &mut out) == 0 { None } else { Some(out) } };
            let mut orig = [0u32; 3];
            let ok = match kind {
                1 => { let r = send(0x111D, bg); send(0x111E, fg); send(0x1128, 0x3A3761); r.is_some() }   // TVM_SETBKCOLOR, TEXTCOLOR, LINECOLOR
                2 => {
                    for (i, m) in [0x1000u32, 0x1025, 0x1023].iter().enumerate() { orig[i] = send(*m, 0).unwrap_or(0) as u32; }   // LVM_GETBKCOLOR, GETTEXTBKCOLOR, GETTEXTCOLOR
                    let r = send(0x1001, bg); send(0x1026, bg); send(0x1024, fg); r.is_some()
                }
                3 => send(0x2001, bg).is_some(),   // SB_SETBKCOLOR
                _ => true,
            };
            if !ok { refused += 1; continue; }
            if dark { if let Some(t) = theme_name(kind, explorer) { let t = wide(t); SetWindowTheme(c, t.as_ptr(), std::ptr::null()); } }
            InvalidateRect(c, std::ptr::null(), 1);
            themed += 1;
            w.panes.insert(c, Pane { kind, orig });
        }
        if refused > 0 && w.refused == 0 && self.logged < 60 { self.logged += 1; log(&format!("theme: {} refused {} colour message(s) - it runs as administrator; the elevated helper colours it when CuteTool is running", name, refused)); }
        w.refused = refused;
        if themed > 0 {
            if dark && !explorer { let t = wide("DarkMode_Explorer"); SetWindowTheme(top, t.as_ptr(), std::ptr::null()); }
            if self.logged < 60 { self.logged += 1; log(&format!("theme: {} - {} control(s) themed", name, themed)); }
        }
    }

    /// The controls of one window get their own colours back.
    unsafe fn panes_back(&mut self, top: HWND) {
        let Some(w) = self.wins.get_mut(&top) else { return };
        if w.panes.is_empty() { return; }
        let explorer = w.name == "explorer";
        for (c, p) in std::mem::take(&mut w.panes) {
            let send = |m: u32, l: isize| { let mut out = 0usize; SendMessageTimeoutW(c, m, 0, l, 0x0002, 200, &mut out); };
            match p.kind {
                1 => { send(0x111D, -1); send(0x111E, -1); send(0x1128, 0xFF00_0000); }
                2 => { send(0x1001, p.orig[0] as isize); send(0x1026, p.orig[1] as isize); send(0x1024, p.orig[2] as isize); }
                3 => send(0x2001, 0xFF00_0000), _ => {}
            }
            if explorer { let t = wide("Explorer"); SetWindowTheme(c, t.as_ptr(), std::ptr::null()); } else { SetWindowTheme(c, std::ptr::null(), std::ptr::null()); }
            InvalidateRect(c, std::ptr::null(), 1);
        }
        if !explorer { SetWindowTheme(top, std::ptr::null(), std::ptr::null()); }
    }

    fn all_windows() -> Vec<HWND> {
        FOUND.with(|f| f.borrow_mut().clear());
        unsafe { EnumWindows(collect, 0); }
        FOUND.with(|f| std::mem::take(&mut *f.borrow_mut()))
    }

    /// Look at every open window once: agent start, new settings, back from a game, resume.
    pub unsafe fn sweep(&mut self) {
        if fullscreen_busy() { self.missed = true; return; }
        let gone: Vec<HWND> = self.wins.keys().copied().filter(|h| IsWindow(*h) == 0).collect();
        for h in gone { self.forget(h); }
        for h in Self::all_windows() { self.apply(h); }
    }

    /// `cuteshell.exe restore`: every window back to what it had, also windows coloured by an earlier run of CuteShell.
    pub unsafe fn off(&mut self) {
        self.on = false;
        let known: Vec<HWND> = self.wins.keys().copied().collect();
        for h in &known { self.bring(*h); }
        if fullscreen_busy() { return; }
        for h in Self::all_windows() {
            if known.contains(&h) || IsWindowVisible(h) == 0 || GetWindowLongPtrW(h, -16) & 0x00C0_0000 != 0x00C0_0000 { continue; }
            let mut pid = 0u32;
            GetWindowThreadProcessId(h, &mut pid);
            let name = self.name_of(pid); let n = name.trim_end_matches(".exe");
            if n.is_empty() || Self::never(n) || self.skipped(n) { continue; }
            for i in [slots::CAPTION, slots::BORDER, slots::TEXT] { dwm_set(h, ATTR[i], COLOR_DEFAULT); }
        }
    }

    /// What was reached, one line per window (tab separated): exe, pid, window, class, frame, attribute states, controls, refused controls.
    /// The App Themes page shows its coverage badges from this and nothing else.
    pub fn report(&self) -> String {
        let mut o = format!("on={}\tcontrast={}\twindows={}\r\n", self.on as u8, self.contrast as u8, self.wins.len());
        for (h, w) in &self.wins {
            let st: Vec<String> = (0..slots::N).map(|i| format!("{}={}", slots::NAMES[i], match w.slots.state(i) { State::Unused => "off".into(), State::Done => "ok".into(), State::Waiting => "wait".into(), State::Refused(e) => format!("0x{:08X}", e as u32) })).collect();
            o.push_str(&format!("{}\t{}\t{}\t{}\t{}\t{}\t{}\t{}\r\n", w.name, w.pid, h, w.class, if w.custom_frame { "own" } else { "windows" }, st.join(","), w.panes.len(), w.refused));
        }
        o
    }
}
