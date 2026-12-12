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
const COLOR_DEFAULT: u32 = 0xFFFF_FFFF;

// program-name prefixes that are never touched (lower case, without .exe)
const NEVER: &[&str] = &[
    "valorant", "vgc", "vgtray", "vanguard", "riotclient", "leagueclient", "league of legends", "fortnite", "easyanticheat", "beclient",
    "battleye", "epicgameslauncher", "epicwebhelper", "eosoverlay", "steam", "javaw", "minecraft", "cs2", "csgo", "gta5", "r5apex",
    "robloxplayer", "eldenring", "overwatch", "dota2", "modernwarfare", "blackops", "destiny2", "rainbowsix", "escapefromtarkov", "faceit", "esea",
];
// window classes that are the desktop itself
const SKIP_CLASS: &[&str] = &["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland"];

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
}

fn colorref(hex: u32) -> u32 { ((hex >> 16) & 255) | (hex & 0xFF00) | ((hex & 255) << 16) }

fn parse_hex(s: &str, def: u32) -> u32 {
    u32::from_str_radix(s.trim().trim_start_matches('#'), 16).map(|v| v & 0xFF_FFFF).unwrap_or(def)
}

thread_local! { static FOUND: std::cell::RefCell<Vec<HWND>> = const { std::cell::RefCell::new(Vec::new()) }; }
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
        Theme { on: false, dark: true, caption: 0, border: 0, text: 0, skip: Vec::new(), build: 0, done: HashSet::new(), names: HashMap::new(), names_at: None, logged: 0, nav: None }
    }

    /// (Re)load the settings. Returns true when the colours were on before and are off now (caller resets windows).
    pub fn load(&mut self, c: &Cfg, build: u32) -> bool {
        let was = self.on;
        self.on = c.on("theme.windows") && build >= 22000;
        self.dark = c.on("theme.dark");
        self.caption = colorref(parse_hex(&c.raw("theme.caption"), 0x18161D));
        self.border = colorref(parse_hex(&c.raw("theme.border"), 0xBEA9C7));
        self.text = colorref(parse_hex(&c.raw("theme.text"), 0xF1EDF3));
        self.skip = c.raw("theme.skip").split(';').map(|s| s.trim().to_lowercase().trim_end_matches(".exe").to_string()).filter(|s| !s.is_empty()).collect();
        self.build = build;
        self.nav = if c.on("theme.explorer_bg") { Some(colorref(parse_hex(&c.raw("theme.explorer_bg_color"), 0x0C0B10))) } else { None };
        self.done.clear();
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
        let mut hr = 0;
        for (attr, v) in [(DWMWA_CAPTION_COLOR, self.caption), (DWMWA_BORDER_COLOR, self.border), (DWMWA_TEXT_COLOR, self.text)] {
            hr |= DwmSetWindowAttribute(h, attr, &v as *const u32 as *const std::ffi::c_void, 4);
        }
        if c == "CabinetWClass" { self.explorer_panes(h, name.as_str()); }
        if self.logged < 40 { self.logged += 1; log(&format!("theme: {} coloured (result 0x{:08X})", name, hr as u32)); }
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

    fn all_windows() -> Vec<HWND> {
        FOUND.with(|f| f.borrow_mut().clear());
        unsafe { EnumWindows(collect, 0); }
        FOUND.with(|f| f.borrow().clone())
    }

    /// Colour every window that is open now.
    pub unsafe fn sweep(&mut self) {
        if !self.on || fullscreen_busy() { return; }
        for h in Self::all_windows() { self.apply(h); }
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
        }
    }
}
