// CuteShell - CuteOS's own taskbar / Start menu / Explorer customization engine (Rust, Win32).
//
//   cuteshell.exe                 run the agent (Start menu + keeps the taskbar look after Explorer restarts)
//   cuteshell.exe status          what this Windows build supports + what is applied
//   cuteshell.exe apply [--restart-explorer]   apply cuteshell.ini (taskbar, Explorer, look)
//   cuteshell.exe set taskbar.style clear      change one setting (then run apply)
//   cuteshell.exe set-file FILE                change many settings at once, all or none (lines: section.key = value)
//   cuteshell.exe restore [--hard]             undo everything CuteShell changed (--hard: restart Explorer too)
//   cuteshell.exe start | quit                 open the Start menu / stop the agent
//   cuteshell.exe recover                      restart the agent; when that fails, give Windows its own functions back (Ctrl+Alt+F12)
//   cuteshell.exe repair-start                 register Windows' own Start again (the cause of its "Critical Error" when it is missing)
//   cuteshell.exe diag [FILE]                  diagnostic report
//   cuteshell.exe themes [FILE]                what was coloured in every open window
//   cuteshell.exe themer                       helper for windows that run as administrator (started by CuteTool, elevated)
//   cuteshell.exe snapshot-start FILE.bmp      render the Start menu to a picture (CI)
//   --out FILE                                 also write the answer to FILE (so two callers never read each other's answer)
//
// Exit codes of set, set-file, apply and restore: 0 done, 1 nothing was changed (see the error), 2 done in part (see "failed:").
//
// Never patches Windows files, no drivers, nothing in game processes. The taskbar look is applied by
// cuteshell_tap.dll, which Windows itself loads into Explorer through its XAML diagnostics API.
#![windows_subsystem = "windows"]
#![allow(clippy::missing_safety_doc)]

mod apps;
mod catcher;
mod cfg;
mod compat;
mod explorer;
mod files;
mod gfx;
mod history;
mod index;
mod keys;
mod look;
mod native;
mod palette;
mod panels;
mod query;
mod reg;
mod slots;
mod start;
mod taskbar;
mod theme;
mod win;

use std::cell::RefCell;
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, AtomicUsize, Ordering::*};
use win::*;

const WM_APP_RELOAD: u32 = 0x8001;
const WM_APP_TOGGLE: u32 = 0x8002;       // lParam = the monitor to open on (0 = the main taskbar's)
const WM_APP_FOREGROUND: u32 = 0x8003;
const WM_APP_THEME: u32 = 0x8004;        // wParam = a window or control that just appeared
const WM_APP_RUN: u32 = 0x8005;
const WM_APP_REPORT: u32 = 0x8006;       // write the theme report
const WM_APP_THEME_OFF: u32 = 0x8007;    // cuteshell.exe restore
const WM_APP_REPAIR: u32 = 0x8009;       // register Windows' own Start (needs normal rights)
const WM_HOOK_RENEW: u32 = 0x0401;       // to the hook thread; wParam 1 = also forget held keys

struct Agent {
    start: start::Start,
    cfg: cfg::Cfg,
    taskbar_created: u32,
    menu_busy: bool,
    catchers: Vec<catcher::Catcher>,
    theme: theme::Theme,
    ticks: u32,
    nudges: u32,
    beat: bool,
    starts: u32,
    slowest: u32,
}

thread_local! { static AGENT: RefCell<Option<Agent>> = const { RefCell::new(None) }; }
static AGENT_HWND: AtomicUsize = AtomicUsize::new(0);
fn main_window() -> HWND { AGENT_HWND.load(Relaxed) as HWND }

fn with<R>(f: impl FnOnce(&mut Agent) -> R) -> Option<R> {
    AGENT.with(|a| match a.try_borrow_mut() { Ok(mut g) => g.as_mut().map(f), Err(_) => None })
}

static OUT: std::sync::Mutex<Option<String>> = std::sync::Mutex::new(None);
fn out(lines: &[String]) {
    let text = lines.join("\r\n") + "\r\n";
    print!("{}", text);
    if let Some(p) = OUT.lock().ok().and_then(|o| o.clone()) { let _ = cfg::replace_file(&p, &text); }
    let _ = cfg::replace_file(&format!("{}\\cuteshell-last.txt", root()), &text);
}

// ---------------------------------------------------------------- Windows key
// A low-level keyboard hook on its own thread. The decisions are in keys.rs; this part only talks to Windows.
// Two processes can have one: the agent (normal rights) and the elevated helper. Windows does not show a normal program the keys
// that are pressed while an administrator window (CuteTool itself, Registry Editor...) is in front, so without the helper those
// presses went to Windows' own Start. The agent leaves a time stamp for every press it sees; the helper acts only when it is missing.
static START_KEY: AtomicBool = AtomicBool::new(false);
static RUN_KEY: AtomicBool = AtomicBool::new(false);
static HOOK_WANTED: AtomicBool = AtomicBool::new(false);
static HOOK_THREAD: AtomicU32 = AtomicU32::new(0);
static HOOK_ON: AtomicBool = AtomicBool::new(false);
static HOOK_AT: AtomicU64 = AtomicU64::new(0);
static IS_HELPER: AtomicBool = AtomicBool::new(false);
static PRESSES: AtomicU32 = AtomicU32::new(0);
static SHARED: AtomicUsize = AtomicUsize::new(0);   // address of the shared time stamp
thread_local! {
    static KEYS: RefCell<keys::Keys> = const { RefCell::new(keys::Keys { win: false, combo: false, ran: false, ctrl_esc: false }) };
    static HOOK: std::cell::Cell<isize> = const { std::cell::Cell::new(0) };
    static MINE: std::cell::Cell<u64> = const { std::cell::Cell::new(0) };
}

unsafe fn open_shared(create: bool) {
    if SHARED.load(Relaxed) != 0 { return; }
    let n = wide("Local\\CuteShellKeys");
    let m = if create { CreateFileMappingW(-1, std::ptr::null(), 4, 0, 8, n.as_ptr()) } else { OpenFileMappingW(6, 0, n.as_ptr()) };
    if m != 0 { SHARED.store(MapViewOfFile(m, 6, 0, 0, 8) as usize, Relaxed); }
}
unsafe fn stamp() -> Option<&'static AtomicU64> { let p = SHARED.load(Relaxed) as *const AtomicU64; if p.is_null() { None } else { Some(&*p) } }

unsafe fn send_keys(list: &[(u16, bool)]) {
    let ins: Vec<INPUT> = list.iter().map(|(vk, up)| INPUT { kind: 1, ki: KEYBDINPUT { wVk: *vk, wScan: 0, dwFlags: if *up { 2 } else { 0 }, time: 0, dwExtraInfo: keys::MARK }, _pad: [0; 8] }).collect();
    SendInput(ins.len() as u32, ins.as_ptr(), std::mem::size_of::<INPUT>() as i32);
}

unsafe extern "system" fn kb_hook(code: i32, w: usize, l: isize) -> isize {
    if code >= 0 {
        let k = &*(l as *const KBDLLHOOKSTRUCT);
        // only our own injected keys are skipped. Keys from mouse software, macro pads and remote desktop tools are "injected" too:
        // they used to be ignored, and their Windows key opened Windows' own Start.
        if k.dwExtraInfo != keys::MARK {
            let (down, up) = (w == 0x100 || w == 0x104, w == 0x101 || w == 0x105);
            let watched = matches!(k.vkCode, keys::VK_LWIN | keys::VK_RWIN | 0x11 | 0xA2 | 0xA3);
            if watched && down { let t = GetTickCount64(); MINE.with(|m| m.set(t)); if !IS_HELPER.load(Relaxed) { if let Some(s) = stamp() { s.store(t, Relaxed); } } }
            if down || up {
                let helper = IS_HELPER.load(Relaxed);
                // the agent saw this press itself: the helper keeps out of it
                let theirs = helper && { if SHARED.load(Relaxed) == 0 { open_shared(false); } stamp().map(|s| s.load(Relaxed) + 60 >= MINE.with(|m| m.get())).unwrap_or(false) };
                let held = GetAsyncKeyState(k.vkCode as i32) < 0;
                let m = keys::Mods { ctrl: GetAsyncKeyState(0x11) < 0, shift: GetAsyncKeyState(0x10) < 0, alt: GetAsyncKeyState(0x12) < 0 };
                let (start, run) = (START_KEY.load(Relaxed) && !theirs, RUN_KEY.load(Relaxed) && !theirs);
                let o = KEYS.with(|x| x.borrow_mut().event(k.vkCode, down, held, m, start, run));
                if o != keys::Out::default() {
                    let to = if helper { agent_window() } else { main_window() };
                    // nobody to open our Start: Windows' own Start may have the key (graceful fallback)
                    if to == 0 || (helper && IsHungAppWindow(to) != 0) { return CallNextHookEx(0, code, w, l); }
                    if o.mask { send_keys(&[(0xE8, false), (0xE8, true)]); }
                    if o.toggle || o.run {
                        PRESSES.fetch_add(1, Relaxed);
                        if helper { let mut pid = 0; GetWindowThreadProcessId(to, &mut pid); AllowSetForegroundWindow(pid); }
                        PostMessageW(to, if o.toggle { WM_APP_TOGGLE } else { WM_APP_RUN }, 0, 0);
                    }
                    if o.swallow { return 1; }
                }
            }
        }
    }
    CallNextHookEx(0, code, w, l)
}

fn set_keys(c: &cfg::Cfg) {
    // also during games: a Windows key that reaches Windows opens its own Start. The hook only looks at the keys above and passes everything on.
    START_KEY.store(c.on("start.enabled") && c.on("start.win_key"), SeqCst);
    RUN_KEY.store(c.on("system.run_box"), SeqCst);
    HOOK_WANTED.store(START_KEY.load(SeqCst) || RUN_KEY.load(SeqCst), SeqCst);
    renew_hook(false);
}
/// Ask the hook thread for a fresh hook. Windows drops a low-level hook that answers late and tells nobody, so it is renewed when
/// something happened that can cause this (unlock, resume, display change) and at most every 30 s while windows change.
fn renew_hook(forget: bool) { let t = HOOK_THREAD.load(SeqCst); if t != 0 { unsafe { PostThreadMessageW(t, WM_HOOK_RENEW, forget as usize, 0); } } }

unsafe fn install_hook() {
    let want = HOOK_WANTED.load(SeqCst);
    let old = HOOK.with(|h| h.get());
    if want {
        // the new hook is in place before the old one goes: no moment without one
        let next = SetWindowsHookExW(13, kb_hook, GetModuleHandleW(std::ptr::null()), 0);
        if next != 0 { HOOK.with(|h| h.set(next)); if old != 0 { UnhookWindowsHookEx(old); } }
    } else if old != 0 { UnhookWindowsHookEx(old); HOOK.with(|h| h.set(0)); KEYS.with(|k| k.borrow_mut().reset()); }
    let on = HOOK.with(|h| h.get()) != 0;
    HOOK_AT.store(GetTickCount64(), Relaxed);
    if on != HOOK_ON.swap(on, SeqCst) || (want && !on) { log(&format!("{}: {}", if IS_HELPER.load(Relaxed) { "helper" } else { "agent" }, if on { "Windows-key hook on (own thread, renewed on unlock, resume and window changes)" } else if want { "Windows-key hook FAILED to install" } else { "Windows-key hook off" })); }
}

fn hook_thread() {
    std::thread::spawn(|| unsafe {
        // The work per key is a few microseconds, so the highest normal priority costs nothing - and it is what keeps the hook
        // alive: at the agent's low priority a busy CPU made it answer late, and Windows removes hooks that do.
        SetThreadPriority(GetCurrentThread(), 15);
        let mut msg: MSG = std::mem::zeroed();
        PeekMessageW(&mut msg, 0, 0, 0, 0);   // makes the message queue before anyone posts to it
        HOOK_THREAD.store(GetCurrentThreadId(), SeqCst);
        install_hook();
        while GetMessageW(&mut msg, 0, 0, 0) > 0 {
            if msg.hwnd == 0 && msg.message == WM_HOOK_RENEW { if msg.wParam == 1 { KEYS.with(|k| k.borrow_mut().reset()); } install_hook(); }
            DispatchMessageW(&msg);
        }
    });
}

// ---------------------------------------------------------------- the agent
impl Agent {
    fn button_wanted(&self) -> bool { self.cfg.on("start.enabled") && self.cfg.on("start.taskbar_button") }
    /// One cover for every taskbar there is now.
    unsafe fn covers(&mut self) {
        let want = self.button_wanted();
        let bars = taskbars();
        while self.catchers.len() < bars.len() { let h = catcher_window(); if h == 0 { break; } self.catchers.push(catcher::Catcher::new(h)); }
        let plum = self.cfg.s("start.button_icon") != "windows";
        for (i, c) in self.catchers.iter_mut().enumerate() {
            let tb = bars.get(i).copied().unwrap_or(0);
            if c.tb != tb { c.root_reset(); c.tb = tb; }
            if c.plum != plum { c.plum = plum; c.hide(); }
            c.update(want);
        }
        // nothing to keep in place behind a fullscreen app: no timer runs then
        let beat = self.catchers.iter().any(|c| c.shown) || (want && bars.is_empty());
        if beat != self.beat { self.beat = beat; if beat { SetCoalescableTimer(main_window(), 1, 1000, std::ptr::null(), 250); } else { KillTimer(main_window(), 1); } }
    }
    /// Windows changed: look at the buttons now and twice more while the taskbar settles.
    unsafe fn nudge(&mut self) { self.nudges = 2; SetTimer(main_window(), 5, 300, std::ptr::null()); }
    unsafe fn reload(&mut self) {
        self.cfg = cfg::Cfg::load();
        set_keys(&self.cfg);
        self.start.load(&self.cfg);
        self.theme.load(&self.cfg, compat::detect().build);
        self.theme.sweep();
        self.later();
        self.covers();
    }
    unsafe fn later(&mut self) { if let Some(ms) = self.theme.pending() { SetTimer(main_window(), 4, ms, std::ptr::null()); } else { KillTimer(main_window(), 4); } }
    /// Animated? "auto" follows Windows' own switch and stays still while a game is in front.
    unsafe fn animate(&self) -> bool {
        match self.cfg.s("start.animation").as_str() { "on" => true, "off" => false, _ => { let mut v = 1i32; SystemParametersInfoW(0x1042, 0, &mut v as *mut i32 as *mut std::ffi::c_void, 0); v != 0 && !fullscreen_busy() } }
    }
    unsafe fn toggle(&mut self, mon: isize) {
        if !self.cfg.on("start.enabled") { return; }
        if self.start.shown { self.start.hide(); return; }
        let tb = taskbar();
        let mon = if mon != 0 { mon } else if tb != 0 { MonitorFromWindow(tb, 1) } else { MonitorFromPoint(POINT::default(), 1) };
        let a = self.animate();
        self.start.show(mon, a);
        self.starts += 1;
        if let Some((_, us)) = self.start.opened { self.slowest = self.slowest.max(us); }
    }
    /// Facts for the diagnostic report, written when asked.
    fn write_state(&self) {
        let t = format!("pid {}\r\nWindows-key hook: {}, renewed {} s ago, {} press(es) handled\r\nStart opened {} time(s), last {:.1} ms, slowest {:.1} ms until the first picture\r\nStart button covers: {} of {} taskbar(s)\r\npinned {}, apps {}, file names {}\r\n",
            std::process::id(), if HOOK_ON.load(Relaxed) { "on" } else { "OFF" }, unsafe { GetTickCount64() }.saturating_sub(HOOK_AT.load(Relaxed)) / 1000, PRESSES.load(Relaxed),
            self.starts, self.start.opened.map(|o| o.1).unwrap_or(0) as f32 / 1000.0, self.slowest as f32 / 1000.0, self.catchers.iter().filter(|c| c.shown).count(), taskbars().len(), self.start.pinned(), self.start.all.len(), files::status().0);
        let _ = cfg::replace_file(&format!("{}\\cuteshell-agent.txt", root()), &t);
        let _ = cfg::replace_file(&format!("{}\\cuteshell-themes.txt", root()), &self.theme.report());
    }
}

unsafe fn do_act(a: start::Act) {
    use start::Act::*;
    let stay = matches!(a, Pin(_) | Unpin(_) | TakeOut(_) | Forget(_) | ForgetAll);
    if !stay { with(|g| g.start.hide()); }
    let open = |t: &str, args: &str, verb: &str| match apps::open(t, args, verb) { Ok(_) | Err(1223) => {} Err(e) => log(&format!("start: {} {} did not open (Windows error {})", verb, t, e)) };
    match a {
        Open(i) => { open(&i.target, &i.args, "open"); with(|g| g.start.record(&i)); }
        Admin(i) => { open(&i.target, &i.args, "runas"); with(|g| g.start.record(&i)); }
        Location(i) => if let Some(p) = apps::location(&i.name, &i.target) { open("explorer.exe", &format!("/select,\"{}\"", p), "open"); },
        Pin(i) => { with(|g| g.start.pin(i)); } Unpin(t) => { with(|g| g.start.unpin(&t)); } TakeOut(t) => { with(|g| g.start.take_out(&t)); }
        Forget(t) => { with(|g| g.start.forget(Some(&t))); } ForgetAll => { with(|g| g.start.forget(None)); }
        Uninstall => open("ms-settings:appsfeatures", "", "open"),
        Copy(t) => { set_clipboard(Some(&t)); }
        ClearClipboard => { set_clipboard(None); }
        ClipboardHistory => send_keys(&[(0x5B, false), (0x56, false), (0x56, true), (0x5B, true)]),
        Cute(page) => cute_tool(page), EditPins => cute_tool("cuteshell"),
        Lock => { LockWorkStation(); } Sleep => { std::thread::spawn(|| { win::Sleep(400); SetSuspendState(0, 0, 0); }); }
        SignOut => open("shutdown.exe", "/l", "open"), Restart => start::power(true), Shutdown => start::power(false),
    }
    if stay { with(|g| g.start.render()); }
}
unsafe fn set_clipboard(t: Option<&str>) -> bool {
    if OpenClipboard(main_window()) == 0 { return false; }
    EmptyClipboard();
    let mut ok = true;
    if let Some(t) = t {
        let w = wide(t); let h = GlobalAlloc(2, w.len() * 2); let p = GlobalLock(h) as *mut u16;
        ok = !p.is_null();
        if ok { std::ptr::copy_nonoverlapping(w.as_ptr(), p, w.len()); GlobalUnlock(h); ok = SetClipboardData(13, h) != 0; }
    }
    CloseClipboard();
    ok
}
/// Open CuteTool, on a page if one is named (CuteTool reads command files from its folder; see CliCommands).
fn cute_tool(page: &str) {
    let dir = expand("%ProgramData%\\PUPPYOS");
    let exe = ["PUPPYTOOL.exe", "CuteTool.exe"].iter().map(|n| format!("{}\\PUPPYTOOL\\{}", dir, n)).find(|p| std::path::Path::new(p).exists());
    let Some(exe) = exe else { let _ = apps::open(&format!("{}\\PUPPYTOOL\\PUPPYTOOL.vbs", dir), "", "open"); return };
    if let Err(e) = apps::open(&exe, &format!("--cmd open {}", if page.is_empty() { "overview" } else { page }), "open") { log(&format!("start: CuteTool did not open (Windows error {})", e)); }
}

unsafe extern "system" fn agent_proc(h: HWND, m: u32, w: usize, l: isize) -> isize {
    match m {
        0x0113 => {   // WM_TIMER
            match w {
                1 => { with(|a| { a.ticks = a.ticks.wrapping_add(1); if a.ticks % 10 == 0 { a.covers(); } else { for c in &a.catchers { c.raise(); } } }); }   // keeps the covers on their buttons
                2 => {
                    KillTimer(h, 2);
                    let (c, cp) = (cfg::Cfg::load(), compat::detect());
                    match taskbar::apply_look(&c, &cp) { Ok(s) => log(&format!("agent: {}", s)), Err(e) => log(&format!("agent: {}", e)) }
                    with(|a| a.nudge());
                }
                4 => { KillTimer(h, 4); with(|a| a.later()); }
                5 => { with(|a| { if a.nudges == 0 { KillTimer(h, 5); } else { a.nudges -= 1; SetTimer(h, 5, 900, std::ptr::null()); } a.covers(); }); }
                6 => { KillTimer(h, 6); with(|a| { a.start.warm(); while a.start.icons_waiting() { a.start.load_icons(); } }); }
                _ => {}
            }
            0
        }
        WM_APP_RELOAD => { with(|a| a.reload()); SetTimer(h, 2, 50, std::ptr::null()); 0 }
        WM_APP_THEME => { with(|a| { a.theme.appeared(w as HWND); a.later(); }); 0 }
        WM_APP_THEME_OFF => { with(|a| a.theme.off()); 0 }
        WM_APP_REPORT => { with(|a| a.write_state()); 0 }
        WM_APP_REPAIR => { std::thread::spawn(|| { let t = native::register_start(); log(&format!("repair: {}", t)); let _ = cfg::replace_file(&format!("{}\\cuteshell-repair.txt", root()), &t); }); 0 }
        WM_APP_RUN => { panels::show_run(); 0 }   // always our own Run box (also from a game), like the Start menu
        WM_APP_FOREGROUND => {   // another window became active
            with(|a| {
                a.theme.focus_changed(GetForegroundWindow()); a.later();
                for c in &a.catchers { c.raise(); }
                a.covers(); a.nudge();
                if GetTickCount64().saturating_sub(HOOK_AT.load(Relaxed)) > 30_000 { renew_hook(false); }
            });
            0
        }
        WM_APP_TOGGLE => { with(|a| a.toggle(l)); 0 }
        0x02B1 => { if matches!(w, 1 | 3 | 5 | 8) { renew_hook(true); with(|a| { a.start.hide(); for c in a.catchers.iter_mut() { c.root_reset(); } a.nudge(); a.theme.sweep(); a.later(); }); } 0 }   // signed in, reconnected, unlocked
        0x0218 => { if matches!(w, 7 | 0x12) { log("agent: PC resumed"); renew_hook(true); with(|a| { for c in a.catchers.iter_mut() { c.root_reset(); } a.nudge(); a.theme.sweep(); a.later(); }); } 1 }   // WM_POWERBROADCAST
        0x007E => { with(|a| { a.start.hide(); for c in a.catchers.iter_mut() { c.root_reset(); } a.nudge(); }); renew_hook(false); 0 }   // WM_DISPLAYCHANGE
        0x001A => {   // WM_SETTINGCHANGE: light / dark, high contrast, taskbar alignment
            let what = if l != 0 { from_wide_ptr(l as *const u16) } else { String::new() };
            if what == "ImmersiveColorSet" || w == 0x43 { with(|a| { a.theme.settings_changed(); a.later(); }); } else if what == "TraySettings" { with(|a| a.nudge()); }
            0
        }
        0x0010 => { win::PostQuitMessage(0); 0 }   // WM_CLOSE
        _ => {
            let tc = with(|a| a.taskbar_created).unwrap_or(0);
            if tc != 0 && m == tc {   // Explorer restarted: its new taskbar has Windows' look and new buttons
                log("agent: Explorer restarted");
                with(|a| { for c in a.catchers.iter_mut() { c.root_reset(); } a.covers(); a.nudge(); });
                renew_hook(false);
                SetTimer(h, 2, 2500, std::ptr::null()); return 0; }
            DefWindowProcW(h, m, w, l)
        }
    }
}

fn lparam_xy(l: isize) -> (i32, i32) { ((l & 0xFFFF) as i16 as i32, ((l >> 16) & 0xFFFF) as i16 as i32) }

unsafe extern "system" fn start_proc(h: HWND, m: u32, w: usize, l: isize) -> isize {
    let up = with(|a| a.start.shown).unwrap_or(false);
    match m {
        0x0006 => { if w & 0xFFFF == 0 { with(|a| if !a.menu_busy { a.start.hide(); }); } 0 }   // WM_ACTIVATE: clicked elsewhere
        0x0021 => 1,  // WM_MOUSEACTIVATE: activate
        0x0113 => {
            with(|a| {
                let s = &mut a.start;
                match w {
                    7 => if !s.step() { KillTimer(h, 7); },
                    8 => {
                        if let Some(goal) = s.target { let d = goal.clamp(0, s.max_scroll()) - s.scroll; s.scroll += if d.abs() <= 3 { d } else { d / 3 }; if d.abs() <= 3 { s.target = None; } s.render(); }
                        if s.target.is_none() { KillTimer(h, 8); }
                    }
                    9 => { let new = s.load_icons(); if !s.icons_waiting() { KillTimer(h, 9); } if new && s.shown { s.render(); } }
                    _ => {}
                }
            });
            0
        }
        start::WM_FILES => { with(|a| if a.start.files_ready() && a.start.shown { a.start.render(); }); 0 }
        start::WM_APPS => { with(|a| if a.start.apps_ready() { if a.start.shown { a.start.render(); } else { SetTimer(main_window(), 6, 1500, std::ptr::null()); } }); 0 }
        0x0200 if up => { let (x, y) = lparam_xy(l); with(|a| if a.start.point(x, y) { a.start.render(); }); 0 }   // WM_MOUSEMOVE
        0x0201 if up => { let (x, y) = lparam_xy(l); with(|a| a.start.press(x, y)); SetCapture(h); 0 }              // WM_LBUTTONDOWN
        0x0202 if up => {   // WM_LBUTTONUP
            let (x, y) = lparam_xy(l);
            ReleaseCapture();
            let act = with(|a| {
                if a.start.release(x, y) { a.start.render(); return None; }
                let Some(hit) = a.start.hit(x, y) else { if a.start.close_menu() { a.start.render(); } return None };
                let r = a.start.choose(hit, false); a.start.render(); r
            }).flatten();
            if let Some(x) = act { do_act(x); }
            0
        }
        0x0205 if up => { let (x, y) = lparam_xy(l); with(|a| { a.start.open_menu(Some((x, y))); a.start.render(); }); 0 }   // WM_RBUTTONUP
        0x020A if up => {   // WM_MOUSEWHEEL
            let delta = ((w >> 16) & 0xFFFF) as i16 as i32;
            with(|a| {
                let anim = a.animate();
                let s = &mut a.start; s.close_menu();
                let goal = (s.target.unwrap_or(s.scroll) - (delta as f32 * s.s * 84.0 / 120.0).round() as i32).clamp(0, s.max_scroll());
                if anim && SetTimer(h, 8, 15, std::ptr::null()) != 0 { s.target = Some(goal); } else { s.scroll = goal; s.render(); }
            });
            0
        }
        0x0100 | 0x0104 if up => {   // WM_KEYDOWN
            let (ctrl, shift) = (GetKeyState(0x11) < 0, GetKeyState(0x10) < 0);
            if w == 0x56 && ctrl { let t = panels::clipboard_text(); if !t.is_empty() { with(|a| { let q = format!("{}{}", a.start.query, t.trim()); a.start.set_query(q.chars().take(300).collect()); a.start.render(); }); } return 0; }
            if m == 0x0104 && w == 0x73 { with(|a| a.start.hide()); return 0; }   // Alt+F4
            let act = with(|a| { let r = a.start.key(w, ctrl, shift); if a.start.shown { a.start.render(); } r }).flatten();
            if let Some(x) = act { do_act(x); }
            0
        }
        0x0102 if up => {   // WM_CHAR
            with(|a| {
                let s = &mut a.start;
                let mut q = s.query.clone();
                if w == 8 { q.pop(); } else if w == 0x7F { let t = q.trim_end().to_string(); q = t.rsplit_once(' ').map(|x| format!("{} ", x.0)).unwrap_or_default(); }   // Ctrl+Backspace: one word
                else if w >= 0x20 { if let Some(c) = char::from_u32(w as u32) { if q.is_empty() && c == ' ' { return; } q.push(c); } } else { return; }
                s.set_query(q); s.render();
            });
            0
        }
        _ => DefWindowProcW(h, m, w, l),
    }
}

// the click-catchers over the taskbars' Start buttons (see catcher.rs)
unsafe extern "system" fn catcher_proc(h: HWND, m: u32, w: usize, l: isize) -> isize {
    let me = |f: &mut dyn FnMut(&mut catcher::Catcher)| { with(|a| if let Some(c) = a.catchers.iter_mut().find(|c| c.hwnd == h) { f(c); }); };
    match m {
        0x0021 => 3,   // WM_MOUSEACTIVATE: MA_NOACTIVATE - never steal focus from the Start menu or apps
        0x0200 => { me(&mut |c| c.set_hover(true)); 0 }                 // WM_MOUSEMOVE
        0x02A3 => { me(&mut |c| c.set_hover(false)); 0 }                // WM_MOUSELEAVE
        0x0201 | 0x0204 => 0,                                            // button down: swallowed
        0x0202 => { PostMessageW(main_window(), WM_APP_TOGGLE, 0, MonitorFromWindow(h, 2)); 0 }   // left click: CuteShell Start on this monitor
        0x0205 => { send_keys(&[(0x5B, false), (0x58, false), (0x58, true), (0x5B, true)]); 0 }   // right click: Windows' Win+X menu, as on the real button
        _ => DefWindowProcW(h, m, w, l),
    }
}

unsafe extern "system" fn on_foreground(_h: isize, _ev: u32, _w: HWND, _o: i32, _c: i32, _t: u32, _ms: u32) { PostMessageW(main_window(), WM_APP_FOREGROUND, 0, 0); }
// a window or control appeared (0x8002) or went away (0x8001)
unsafe extern "system" fn on_window(_h: isize, ev: u32, w: HWND, obj: i32, child: i32, _t: u32, _ms: u32) {
    if obj != 0 || child != 0 || w == 0 { return; }
    if ev == 0x8002 { PostMessageW(main_window(), WM_APP_THEME, w as usize, 0); }
    else { with(|a| a.theme.forget(w)); with_themer(|t| t.theme.forget(w)); }
}
unsafe fn watch_windows() {
    SetWinEventHook(3, 3, 0, on_foreground, 0, 0, 0);             // EVENT_SYSTEM_FOREGROUND, out of context (no code in other processes)
    SetWinEventHook(0x8001, 0x8002, 0, on_window, 0, 0, 0);       // EVENT_OBJECT_DESTROY, EVENT_OBJECT_SHOW
}

unsafe fn make_class(name: &str, proc_: unsafe extern "system" fn(HWND, u32, usize, isize) -> isize) -> Vec<u16> {
    let cls = wide(name);
    let wc = WNDCLASSEXW {
        cbSize: std::mem::size_of::<WNDCLASSEXW>() as u32, style: 0, lpfnWndProc: proc_, cbClsExtra: 0, cbWndExtra: 0,
        hInstance: GetModuleHandleW(std::ptr::null()), hIcon: 0, hCursor: LoadCursorW(0, 32512 as *const u16), hbrBackground: 0,
        lpszMenuName: std::ptr::null(), lpszClassName: cls.as_ptr(), hIconSm: 0,
    };
    RegisterClassExW(&wc);
    cls
}
// ex styles: WS_EX_LAYERED 80000 | WS_EX_TOOLWINDOW 80 | WS_EX_TOPMOST 8 | WS_EX_NOACTIVATE 8000000; style WS_POPUP
unsafe fn popup(cls: &[u16], title: &str, ex: u32) -> HWND { let t = wide(title); CreateWindowExW(ex, cls.as_ptr(), t.as_ptr(), 0x8000_0000, 0, 0, 1, 1, 0, 0, GetModuleHandleW(std::ptr::null()), std::ptr::null_mut()) }
unsafe fn start_window() -> HWND { popup(&make_class("CuteShellStart", start_proc), "CuteShell Start", 0x0008_0088) }
unsafe fn catcher_window() -> HWND { popup(&make_class("CuteShellStartButton", catcher_proc), "CuteShell Start button", 0x0808_0088) }

unsafe fn run_agent() {
    let name = wide("Local\\CuteShellAgent");
    let mtx = CreateMutexW(std::ptr::null(), 0, name.as_ptr());
    if mtx == 0 || GetLastError() == 183 { return; }
    SetPriorityClass(GetCurrentProcess(), 0x4000);   // below normal: never competes with a game
    let c = cfg::Cfg::load();
    // the Windows key first: everything else may take a moment, and until then a press would reach Windows' own Start
    let hwnd = popup(&make_class("CuteShellAgent", agent_proc), "CuteShell", 0x80);
    if hwnd == 0 { return; }
    AGENT_HWND.store(hwnd as usize, SeqCst);
    open_shared(true);
    set_keys(&c);
    hook_thread();
    let sw = start_window();
    let tcm = wide("TaskbarCreated");
    let a = Agent { start: start::Start::new(sw, &c), cfg: c, taskbar_created: RegisterWindowMessageW(tcm.as_ptr()), menu_busy: false, catchers: Vec::new(), theme: theme::Theme::new(), ticks: 0, nudges: 0, beat: false, starts: 0, slowest: 0 };
    AGENT.with(|x| *x.borrow_mut() = Some(a));
    WTSRegisterSessionNotification(hwnd, 0);
    watch_windows();
    with(|a| { a.theme.load(&a.cfg, compat::detect().build); a.covers(); a.nudge(); });
    SetTimer(hwnd, 2, 3000, std::ptr::null());
    apps::refresh(sw, start::WM_APPS, true);
    files::start_indexer(std::time::Duration::from_secs(20));
    with(|a| { a.theme.sweep(); a.later(); });
    log(&format!("agent started; Windows' own Start: {}", native::start_state()));
    let mut msg: MSG = std::mem::zeroed();
    while GetMessageW(&mut msg, 0, 0, 0) > 0 { TranslateMessage(&msg); DispatchMessageW(&msg); }
    HOOK_WANTED.store(false, SeqCst);
    log("agent stopped");
}

// ---------------------------------------------------------------- elevated helper
// Windows (UIPI) keeps a normal-rights program away from windows that run as administrator: it can neither colour them nor see
// the keys typed into them. CuteTool is elevated already and starts this helper with `cuteshell.exe themer`. It colours those
// windows and passes a lone Windows key on to the agent. Start itself stays in the normal agent, so everything opened from it
// keeps normal rights.
struct Themer { cfg: cfg::Cfg, theme: theme::Theme }
thread_local! { static THEMER: RefCell<Option<Themer>> = const { RefCell::new(None) }; }

fn with_themer<R>(f: impl FnOnce(&mut Themer) -> R) -> Option<R> {
    THEMER.with(|t| match t.try_borrow_mut() { Ok(mut g) => g.as_mut().map(f), Err(_) => None })
}
fn is_elevated() -> bool {
    unsafe {
        let mut tok: isize = 0;
        if OpenProcessToken(GetCurrentProcess(), 0x8, &mut tok) == 0 { return false; }   // TOKEN_QUERY
        let mut elevated: u32 = 0;
        let mut got: u32 = 0;
        let ok = GetTokenInformation(tok, 20, &mut elevated as *mut u32 as *mut std::ffi::c_void, 4, &mut got);   // TokenElevation
        CloseHandle(tok);
        ok != 0 && elevated != 0
    }
}
impl Themer {
    unsafe fn reload(&mut self) { self.cfg = cfg::Cfg::load(); set_keys(&self.cfg); self.theme.load(&self.cfg, compat::detect().build); self.theme.sweep(); self.later(); }
    unsafe fn later(&mut self) { if let Some(ms) = self.theme.pending() { SetTimer(main_window(), 4, ms, std::ptr::null()); } else { KillTimer(main_window(), 4); } }
}

unsafe extern "system" fn themer_proc(h: HWND, m: u32, w: usize, l: isize) -> isize {
    match m {
        0x0113 => { KillTimer(h, 4); with_themer(|t| t.later()); 0 }
        WM_APP_THEME => { with_themer(|t| { t.theme.appeared(w as HWND); t.later(); }); 0 }
        WM_APP_FOREGROUND => { with_themer(|t| { t.theme.focus_changed(GetForegroundWindow()); t.later(); }); if GetTickCount64().saturating_sub(HOOK_AT.load(Relaxed)) > 30_000 { renew_hook(false); } 0 }
        WM_APP_RELOAD => { with_themer(|t| t.reload()); 0 }
        WM_APP_THEME_OFF => { with_themer(|t| t.theme.off()); 0 }
        WM_APP_REPORT => { with_themer(|t| { let _ = cfg::replace_file(&format!("{}\\cuteshell-themes-admin.txt", root()), &t.theme.report()); }); 0 }
        0x02B1 => { if matches!(w, 1 | 3 | 5 | 8) { renew_hook(true); } 0 }
        0x0218 => { if matches!(w, 7 | 0x12) { renew_hook(true); } 1 }
        0x001A => { let what = if l != 0 { from_wide_ptr(l as *const u16) } else { String::new() }; if what == "ImmersiveColorSet" || w == 0x43 { with_themer(|t| { t.theme.settings_changed(); t.later(); }); } 0 }
        0x0010 => { win::PostQuitMessage(0); 0 }   // WM_CLOSE
        _ => DefWindowProcW(h, m, w, l),
    }
}

unsafe fn run_themer() {
    if !is_elevated() { return; }   // a normal-rights copy would only repeat what the agent already does
    let name = wide("Local\\CuteShellThemer");
    let mtx = CreateMutexW(std::ptr::null(), 0, name.as_ptr());
    if mtx == 0 || GetLastError() == 183 { return; }
    SetPriorityClass(GetCurrentProcess(), 0x20);   // normal: colours a new admin window at once; the work is a few calls per window and it pauses during fullscreen apps
    IS_HELPER.store(true, SeqCst);
    let hwnd = popup(&make_class("CuteShellThemer", themer_proc), "CuteShell helper", 0x80);
    if hwnd == 0 { return; }
    AGENT_HWND.store(hwnd as usize, SeqCst);   // the shared callbacks post to this window
    for m in [WM_APP_RELOAD, WM_APP_REPORT, WM_APP_THEME_OFF, 0x0010] { ChangeWindowMessageFilterEx(hwnd, m, 1, std::ptr::null_mut()); }   // may come from normal-rights CuteShell
    let c = cfg::Cfg::load();
    set_keys(&c);
    hook_thread();
    let mut theme = theme::Theme::new();
    theme.load(&c, compat::detect().build);
    THEMER.with(|x| *x.borrow_mut() = Some(Themer { cfg: c, theme }));
    WTSRegisterSessionNotification(hwnd, 0);
    watch_windows();
    with_themer(|t| { t.theme.sweep(); t.later(); });
    log("theme helper started (elevated)");
    let mut msg: MSG = std::mem::zeroed();
    while GetMessageW(&mut msg, 0, 0, 0) > 0 { TranslateMessage(&msg); DispatchMessageW(&msg); }
    log("theme helper stopped");
}
fn themer_window() -> HWND { let c = wide("CuteShellThemer"); unsafe { FindWindowW(c.as_ptr(), std::ptr::null()) } }
/// Tell the agent and the helper.
fn tell(m: u32) -> bool { let a = agent_window(); for h in [a, themer_window()] { if h != 0 { unsafe { PostMessageW(h, m, 0, 0); } } } a != 0 }
/// Ask both for their reports and wait (up to 2 s) until the files are new.
fn fresh_reports() {
    let files = [(agent_window(), "cuteshell-agent.txt"), (agent_window(), "cuteshell-themes.txt"), (themer_window(), "cuteshell-themes-admin.txt")];
    for (_, f) in &files { let _ = std::fs::remove_file(format!("{}\\{}", root(), f)); }
    tell(WM_APP_REPORT);
    for _ in 0..40 { if files.iter().all(|(h, f)| *h == 0 || std::path::Path::new(&format!("{}\\{}", root(), f)).exists()) { return; } unsafe { win::Sleep(50); } }
}

fn agent_window() -> HWND { let c = wide("CuteShellAgent"); unsafe { FindWindowW(c.as_ptr(), std::ptr::null()) } }

fn cmd_status() -> i32 {
    let cp = compat::detect();
    let c = cfg::Cfg::load();
    let mut l = vec!["CuteShell 1.0".to_string()];
    l.extend(cp.report());
    l.push(format!("Agent: {}", if agent_window() != 0 { "running" } else { "not running" }));
    l.push(format!("Elevated helper: {}", if themer_window() != 0 { "running" } else { "not running" }));
    l.push(format!("Windows' own Start: {}", native::start_state()));
    let pidf = std::fs::read_to_string(format!("{}\\cuteshell-tap.pid", root())).ok().and_then(|s| s.trim().parse::<u32>().ok()).unwrap_or(0);
    l.push(format!("Explorer module: {}", if pidf != 0 && pidf == taskbar::explorer_pid() { "loaded" } else { "not loaded" }));
    l.push(format!("Taskbar style: {} ({}% opacity), top line {}", c.s("taskbar.style"), c.n("taskbar.opacity", 0, 100, 35), if c.on("taskbar.hide_line") { "hidden" } else { "shown" }));
    l.push(format!("Start menu: {}", if c.on("start.enabled") { "CuteShell Start (Windows key)" } else { "Windows Start" }));
    l.push(format!("Window colours: {} (title bars + borders), Run box: {}, classic dark colours: {}", if c.on("theme.windows") { "on" } else { "off" }, if c.on("system.run_box") { "on" } else { "off" }, if c.on("theme.classic_colors") { "on" } else { "off" }));
    l.push(format!("Appearance: accent {}, focus borders {}, effects {}, fonts/metrics {}, Terminal scheme {}, old-tool panes {}",
        if look::hex(&c.raw("accent.color")).is_some() { "set" } else { "keep" },
        if c.raw("focus.active_border").trim().eq_ignore_ascii_case("keep") && c.raw("focus.inactive_border").trim().eq_ignore_ascii_case("keep") { "keep" } else { "set" },
        if c.map.iter().any(|(k, v)| k.starts_with("effects.") && !v.trim().eq_ignore_ascii_case("keep")) { "set" } else { "keep" },
        if c.map.iter().any(|(k, v)| k.starts_with("fonts.") && !matches!(v.trim().to_lowercase().as_str(), "keep" | "0" | "")) { "set" } else { "keep" },
        if c.on("terminal.scheme") { "on" } else { "off" }, if c.on("theme.old_tools") { "on" } else { "off" }));
    let dbg = match reg::get(HKLM, IFEO, "Debugger") { Some(reg::Val::Str(s)) => s, _ => String::new() };
    l.push(format!("winver: {}", if dbg.is_empty() { "stock Windows window (run: cuteshell.exe winver on, as administrator)".to_string() } else { format!("CuteOS About window ({})", dbg) }));
    l.push(format!("Settings file: {}", cfg::path()));
    out(&l);
    0
}

// Windows starts "<Debugger> <original command line>" instead of winver.exe (Image File Execution Options),
// so winver opens the CuteOS About window. Needs administrator rights (HKLM). Removing it restores the stock winver.
const IFEO: &str = "SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\Image File Execution Options\\winver.exe";
fn cmd_winver(mode: &str) -> i32 {
    let exe = {
        let mut b = vec![0u16; 520];
        let n = unsafe { GetModuleFileNameW(0, b.as_mut_ptr(), 520) } as usize;
        String::from_utf16_lossy(&b[..n])
    };
    match mode.to_lowercase().as_str() {
        "on" => {
            if !std::path::Path::new(&exe).exists() { out(&["cuteshell.exe not found".into()]); return 1; }
            if reg::set(HKLM, IFEO, "Debugger", &reg::Val::Str(format!("\"{}\" about", exe))) { out(&["winver now opens the CuteOS About window".into()]); 0 }
            else { out(&["could not write the redirect (run as administrator)".into()]); 1 }
        }
        "off" => { reg::delete_value(HKLM, IFEO, "Debugger"); out(&["winver is the stock Windows window again".into()]); 0 }
        _ => { out(&["usage: cuteshell winver on|off".into()]); 1 }
    }
}

fn cmd_apply(restart: bool) -> i32 {
    let cp = compat::detect();
    let c = cfg::Cfg::load();
    let mut l = vec![format!("CuteShell apply on build {}.{}", cp.build, cp.ubr)];
    let tb = taskbar::apply_settings(&c, &cp);
    let (mut ex, mut need_restart) = explorer::apply(&c, &cp);
    ex.extend(look::apply(&c));
    // Explorer owns the taskbar's own brush; once the module changed it, only a restart brings Windows' look back exactly
    if taskbar::rules(&c).is_empty() && taskbar::tap_loaded() { need_restart = true; l.push("taskbar: back to Windows' own look after Explorer restarts".into()); }
    for x in tb.iter().chain(ex.iter()) { l.push(format!("changed: {}", x)); }
    if tell(WM_APP_RELOAD) { l.push("taskbar look: handed to the running agent".into()); }
    else { match taskbar::apply_look(&c, &cp) { Ok(s) => l.push(format!("taskbar look: {}", s)), Err(e) => l.push(format!("taskbar look: {}", e)) } }
    if need_restart {
        if restart { taskbar::restart_explorer(); l.push("Explorer restarted".into()); }
        else { l.push("RESTART_EXPLORER_RECOMMENDED".into()); }
    }
    if tb.is_empty() && ex.is_empty() { l.push("Windows settings: nothing to change".into()); }
    let bad = reg::take_failures();
    for x in &bad { l.push(format!("failed: {}", x)); }
    log(&l.join(" | "));
    out(&l);
    if bad.is_empty() { 0 } else { 2 }
}

fn cmd_repair_start() -> i32 {
    let f = format!("{}\\cuteshell-repair.txt", root());
    let _ = std::fs::remove_file(&f);
    let ag = agent_window();
    let t = if is_elevated() && ag != 0 {
        unsafe { PostMessageW(ag, WM_APP_REPAIR, 0, 0); }
        let mut t = "The agent did not finish the repair within 2 minutes.".to_string();
        for _ in 0..480 { unsafe { win::Sleep(250); } if let Ok(x) = std::fs::read_to_string(&f) { t = x; break; } }
        t
    } else { native::register_start() };
    out(&[t]);
    if native::start_registered() == Some(true) { 0 } else { 1 }
}
fn cmd_set(sets: Vec<(String, String)>) -> i32 {
    match cfg::set_many(&sets) { Ok(_) => { out(&sets.iter().map(|(k, v)| format!("{} = {}", k, v)).collect::<Vec<_>>()); 0 } Err(e) => { out(&[format!("error: {}", e)]); 1 } }
}
fn cmd_set_file(path: &str) -> i32 {
    let Ok(t) = std::fs::read_to_string(path) else { out(&[format!("error: cannot read {}", path)]); return 1 };
    cmd_set(t.lines().map(|l| l.trim().trim_start_matches('\u{feff}')).filter(|l| !l.is_empty() && !l.starts_with(';')).map(|l| l.split_once('=').map(|(a, b)| (a.trim().to_string(), b.trim().to_string())).unwrap_or((l.to_string(), String::new()))).collect())
}

/// The way out when Start does not answer (shortcut Ctrl+Alt+F12): a new agent; when even that does not start, Windows gets its keys back.
unsafe fn cmd_recover() -> i32 {
    let mut l = vec!["CuteShell recovery".to_string()];
    let old = agent_window();
    if old != 0 {
        let mut pid = 0; GetWindowThreadProcessId(old, &mut pid);
        PostMessageW(old, 0x0010, 0, 0);
        let p = OpenProcess(0x0010_0001, 0, pid);   // SYNCHRONIZE | TERMINATE: our own agent
        if p != 0 { if WaitForSingleObject(p, 2000) != 0 { TerminateProcess(p, 1); WaitForSingleObject(p, 2000); l.push("the agent did not answer and was ended".into()); } else { l.push("the agent was closed".into()); } CloseHandle(p); }
    } else { l.push("the agent was not running".into()); }
    let mut b = vec![0u16; 1024]; let n = GetModuleFileNameW(0, b.as_mut_ptr(), 1024) as usize;
    let exe = String::from_utf16_lossy(&b[..n]);
    let ok = std::process::Command::new(&exe).spawn().is_ok() && (0..60).any(|_| { win::Sleep(100); agent_window() != 0 });
    if ok { l.push("the agent runs again".into()); } else { l.push("the agent did not start: the Windows key and the Start button belong to Windows now".into()); }
    l.push(format!("Windows' own Start: {}", native::start_state()));
    log(&l.join(" | ")); out(&l);
    if ok { 0 } else { 1 }
}

fn cmd_winver_quiet_off() { reg::delete_value(HKLM, IFEO, "Debugger"); }

fn cmd_restore(hard: bool) -> i32 {
    let n = reg::restore_all() + look::restore();
    explorer::sync_sys_colors();
    look::sync_all_colors();
    broadcast_setting("ImmersiveColorSet");
    cmd_winver_quiet_off();
    taskbar::restore_autohide();
    let _ = std::fs::write(taskbar::rules_path(), "# CuteShell restore: no rules\r\n");
    let mut l = vec![format!("restored {} Windows setting(s) to their pre-CuteShell values", n)];
    if tell(WM_APP_THEME_OFF) { l.push("window colours reset".into()); }
    if hard { taskbar::restart_explorer(); l.push("Explorer restarted (module unloaded, Windows' own taskbar look)".into()); }
    else if taskbar::tap_loaded() { l.push("RESTART_EXPLORER_RECOMMENDED".into()); }
    else if taskbar::explorer_pid() != 0 && std::path::Path::new(&format!("{}\\cuteshell-tap.pid", root())).exists() {
        match taskbar::inject() { Ok(_) => l.push("taskbar look reset".into()), Err(e) => l.push(format!("taskbar look: {}", e)) }
    }
    broadcast_setting("TraySettings");
    let bad = reg::take_failures();
    for x in &bad { l.push(format!("failed: {}", x)); }
    log(&l.join(" | "));
    out(&l);
    if bad.is_empty() { 0 } else { 2 }
}

fn write_bmp(path: &str, w: i32, h: i32, px: &[u32], back: u32) {
    let stride = ((w * 3 + 3) / 4 * 4) as usize;
    let size = 54 + stride * h as usize;
    let mut o = Vec::with_capacity(size);
    o.extend_from_slice(b"BM"); o.extend_from_slice(&(size as u32).to_le_bytes()); o.extend_from_slice(&[0; 4]); o.extend_from_slice(&54u32.to_le_bytes());
    o.extend_from_slice(&40u32.to_le_bytes()); o.extend_from_slice(&w.to_le_bytes()); o.extend_from_slice(&h.to_le_bytes());
    o.extend_from_slice(&1u16.to_le_bytes()); o.extend_from_slice(&24u16.to_le_bytes()); o.extend_from_slice(&[0u8; 24]);
    for y in (0..h).rev() {
        for x in 0..w { let p = gfx::over(0xFF00_0000 | back, px[(y * w + x) as usize]); o.extend_from_slice(&[(p & 255) as u8, ((p >> 8) & 255) as u8, ((p >> 16) & 255) as u8]); }
        for _ in 0..(stride - (w * 3) as usize) { o.push(0); }
    }
    let _ = std::fs::write(path, o);
}

/// Every page of the Start menu as pictures, drawn by the same code that draws it on screen. Optional: scale in percent, work area.
unsafe fn cmd_snapshot(path: &str, scale: i32, ww: i32, wh: i32) -> i32 {
    let sw = start_window();
    let mut s = start::Start::new(sw, &cfg::Cfg::load());
    apps::refresh(sw, 0, true);
    for _ in 0..200 { win::Sleep(50); if s.apps_ready() { break; } }
    s.prepare_snapshot(scale as f32 / 100.0, RECT { left: 0, top: 0, right: ww, bottom: wh });
    let mut n = 0;
    let mut shot = |s: &mut start::Start, name: &str| { s.compose(); while s.icons_waiting() { s.load_icons(); } let t = std::time::Instant::now(); let f = s.compose(); let ms = t.elapsed().as_secs_f32() * 1000.0; write_bmp(&path.replace(".bmp", &format!("-{}.bmp", name)), s.w, s.h, &f, palette::INACTIVE); n += 1; ms };
    s.cur = Some(start::Hit::Restart);
    let home = shot(&mut s, "home");
    s.cur = None; s.key(0x28, false, false); shot(&mut s, "keyboard");
    let (tx, ty) = (s.w / 6, s.ui_at(150)); s.open_menu(Some((tx, ty))); shot(&mut s, "menu"); s.close_menu();
    s.choose(start::Hit::AllApps, false); let all = shot(&mut s, "all");
    s.set_query("no".into()); let find = shot(&mut s, "search");
    s.set_query("(18+4)*2.5".into()); shot(&mut s, "calculator");
    s.set_query("qzxv no such thing".into()); for _ in 0..60 { win::Sleep(30); if s.files_ready() { break; } } shot(&mut s, "nothing");
    out(&[format!("{} apps found; {} pictures written; drawing {:.1} ms (first page), {:.1} ms (all apps), {:.1} ms (search)", s.all.len(), n, home, all, find)]);
    0
}

fn main() {
    let mut args: Vec<String> = std::env::args().skip(1).collect();
    if let Some(i) = args.iter().position(|a| a == "--out") { if i + 1 < args.len() { *OUT.lock().unwrap() = Some(args[i + 1].clone()); args.drain(i..i + 2); } }
    let cmd = args.first().map(|s| s.to_lowercase()).unwrap_or_default();
    let flag = |f: &str| args.iter().any(|a| a.eq_ignore_ascii_case(f));
    unsafe {
        let _ = std::fs::create_dir_all(root());
        SetProcessDpiAwarenessContext(-4);
        CoInitializeEx(std::ptr::null_mut(), 0x2);   // STA (shell COM)
        if !cmd.is_empty() && cmd != "agent" && cmd != "themer" { AttachConsole(0xFFFF_FFFF); }
        let code = match cmd.as_str() {
            "" | "agent" => { run_agent(); 0 }
            "themer" => { run_themer(); 0 }
            "status" => cmd_status(),
            "apply" => cmd_apply(flag("--restart-explorer")),
            "restore" => cmd_restore(flag("--hard")),
            "set" if args.len() >= 3 => cmd_set(vec![(args[1].clone(), args[2..].join(" "))]),
            "set-file" if args.len() >= 2 => cmd_set_file(&args[1]),
            "recover" => cmd_recover(),
            "repair-start" => cmd_repair_start(),
            "diag" => { fresh_reports(); let l = native::report(agent_window()); if let Some(f) = args.get(1) { if let Err(e) = cfg::replace_file(f, &(l.join("\r\n") + "\r\n")) { out(&[format!("error: {}", e)]); std::process::exit(1); } } out(&l); 0 }
            "themes" => { fresh_reports(); let mut l = Vec::new(); for f in ["cuteshell-themes.txt", "cuteshell-themes-admin.txt"] { if let Ok(t) = std::fs::read_to_string(format!("{}\\{}", root(), f)) { l.extend(t.lines().map(|x| x.to_string())); } } if l.is_empty() { l.push("agent not running".into()); } out(&l); 0 }
            "start" => { let a = agent_window(); if a != 0 { PostMessageW(a, WM_APP_TOGGLE, 0, 0); 0 } else { out(&["agent not running".into()]); 1 } }
            "quit" => { let a = agent_window(); if a != 0 { PostMessageW(a, 0x0010, 0, 0); } 0 }
            "inject" => match taskbar::inject() { Ok(s) => { out(&[s]); 0 } Err(e) => { out(&[e]); 1 } },
            "about" => panels::run_about(),
            "winver" if args.len() >= 2 => cmd_winver(&args[1]),
            "snapshot-panels" if args.len() >= 2 => { panels::snapshot(&args[1]); out(&["panels rendered".into()]); 0 }
            "snapshot-start" if args.len() >= 2 => { let n = |i: usize, d: i32| args.get(i).and_then(|a| a.parse().ok()).unwrap_or(d); cmd_snapshot(&args[1], n(2, 100), n(3, 1920), n(4, 1032)) }
            _ => { out(&["usage: cuteshell [agent|themer|status|apply [--restart-explorer]|set section.key value|set-file FILE|restore [--hard]|recover|diag [FILE]|themes|start|quit] [--out FILE]".into()]); 1 }
        };
        std::process::exit(code);
    }
}
