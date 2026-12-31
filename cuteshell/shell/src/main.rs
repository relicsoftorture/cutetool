// CuteShell - CuteOS's own taskbar / Start menu / Explorer customization engine (Rust, Win32).
//
//   cuteshell.exe                 run the agent (Start menu + keeps the taskbar look after Explorer restarts)
//   cuteshell.exe status          what this Windows build supports + what is applied
//   cuteshell.exe apply [--restart-explorer]   apply cuteshell.ini (taskbar, Explorer, look)
//   cuteshell.exe set taskbar.style clear      change one setting (then run apply)
//   cuteshell.exe restore [--hard]             undo everything CuteShell changed (--hard: restart Explorer too)
//   cuteshell.exe start | quit                 open the Start menu / stop the agent
//   cuteshell.exe themer                       theme-only helper for windows that run as administrator (started by CuteTool, elevated)
//   cuteshell.exe snapshot-start FILE.bmp      render the Start menu to a picture (CI)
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
mod look;
mod panels;
mod reg;
mod start;
mod taskbar;
mod theme;
mod win;

use std::cell::RefCell;
use win::*;

const WM_APP_RELOAD: u32 = 0x8001;
const WM_APP_TOGGLE: u32 = 0x8002;
const WM_APP_THEME: u32 = 0x8004;   // wParam = a window that just appeared
const WM_APP_RUN: u32 = 0x8005;

struct Agent {
    hwnd: HWND,
    start: start::Start,
    cfg: cfg::Cfg,
    hook: isize,
    taskbar_created: u32,
    layout_until: Option<std::time::Instant>,
    ticks: u32,
    menu_busy: bool,
    catcher: catcher::Catcher,
    theme: theme::Theme,
}

thread_local! { static AGENT: RefCell<Option<Agent>> = const { RefCell::new(None) }; }
static mut AGENT_HWND: HWND = 0;
static mut WIN_DOWN: bool = false;
// the Windows-key hook lives on its own thread (see hook_thread) and only reads this flag
static HOOK_WANTED: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);
const WM_APP_FOREGROUND: u32 = 0x8003;
static mut CTRL_ESC: bool = false;
static mut WIN_COMBO: bool = false;
static mut RUN_SWALLOWED: bool = false;
static START_KEY: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);
static RUN_KEY: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);

fn winrust_handoff() -> bool {
    std::env::var_os("ProgramData").map(|p| std::path::PathBuf::from(p).join("PUPPYOS").join("winrust-desktop.active").exists()).unwrap_or(false)
}

fn with<R>(f: impl FnOnce(&mut Agent) -> R) -> Option<R> {
    AGENT.with(|a| match a.try_borrow_mut() { Ok(mut g) => g.as_mut().map(f), Err(_) => None })
}

fn out(lines: &[String]) {
    let text = lines.join("\r\n");
    println!("{}", text);
    let _ = std::fs::write(format!("{}\\cuteshell-last.txt", root()), text + "\r\n");
}

// ---------------------------------------------------------------- Windows key (low-level hook)
// Only accessed by the dedicated hook thread.
// The physical Win-down was delivered. Replace its up with one serialized mask + matching up.
// Do not swallow the physical up if SendInput cannot queue the entire sequence (e.g. UIPI).
fn masked_release_inputs(k: &KBDLLHOOKSTRUCT) -> [INPUT; 3] {
    let ki = |vk: u16, scan: u16, flags: u32| INPUT { kind: 1, ki: KEYBDINPUT { wVk: vk, wScan: scan, dwFlags: flags, time: 0, dwExtraInfo: 0 }, _pad: [0; 8] };
    [ki(0xE8, 0, 0), ki(0xE8, 0, 2),
     ki(k.vkCode as u16, k.scanCode as u16, 2 | (k.flags & 1))]
}
unsafe fn mask_start_release(k: &KBDLLHOOKSTRUCT) -> bool {
    let ins = masked_release_inputs(k);
    SendInput(ins.len() as u32, ins.as_ptr(), std::mem::size_of::<INPUT>() as i32) == ins.len() as u32
}

#[cfg(test)]
mod start_key_tests {
    use super::*;
    #[test]
    fn mask_precedes_matching_extended_win_release() {
        for (vk, scan) in [(0x5B, 0x5B), (0x5C, 0x5C)] {
            let k = KBDLLHOOKSTRUCT { vkCode: vk, scanCode: scan, flags: 0x81, time: 0, dwExtraInfo: 0 };
            let seq = masked_release_inputs(&k);
            assert_eq!(seq.map(|e| (e.ki.wVk, e.ki.dwFlags)), [(0xE8, 0), (0xE8, 2), (vk as u16, 3)]);
            assert_eq!(seq[2].ki.wScan, scan as u16);
        }
    }
}


unsafe extern "system" fn kb_hook(code: i32, w: usize, l: isize) -> isize {
    if code >= 0 {
        let k = &*(l as *const KBDLLHOOKSTRUCT);
        if matches!(k.vkCode, 0x5B | 0x5C | 0x52 | 0x1B) && winrust_handoff() {
            WIN_DOWN = false; WIN_COMBO = false; RUN_SWALLOWED = false; CTRL_ESC = false;
            return CallNextHookEx(0, code, w, l);
        }
        if k.flags & 0x10 == 0 {   // ignore injected input (including our own)
            let down = w == 0x100 || w == 0x104;
            let up = w == 0x101 || w == 0x105;
            // Ctrl+Esc invokes native Start too. Preserve Ctrl+Shift+Esc (Task Manager).
            if k.vkCode == 0x1B {
                if CTRL_ESC && (up || down) { if up { CTRL_ESC = false; } return 1; }
                if down && !WIN_DOWN && START_KEY.load(std::sync::atomic::Ordering::Relaxed)
                    && GetAsyncKeyState(0x11) < 0 && GetAsyncKeyState(0x10) >= 0 && GetAsyncKeyState(0x12) >= 0
                    && PostMessageW(AGENT_HWND, WM_APP_TOGGLE, 0, 0) != 0 {
                    CTRL_ESC = true;
                    return 1;
                }
            }
            if k.vkCode == 0x5B || k.vkCode == 0x5C {
                if down && !WIN_DOWN { WIN_DOWN = true; WIN_COMBO = false; }
                if up {
                    let start_key = START_KEY.load(std::sync::atomic::Ordering::Relaxed);
                    let toggle = WIN_DOWN && !WIN_COMBO && start_key;
                    let replace_release = WIN_DOWN && (toggle || RUN_SWALLOWED);
                    RUN_SWALLOWED = false;
                    WIN_DOWN = false;
                    // The old down-time mask could be queued before Windows observed Win-down.
                    // Queue a single ordered batch while Win is down, then consume the original up.
                    // Ordinary Win shortcuts have no synthetic input on their press or release.
                    if replace_release {
                        let masked = mask_start_release(k);
                        PostMessageW(AGENT_HWND, 0x8006, if masked { 1 } else { 0 }, 0);
                        if toggle { PostMessageW(AGENT_HWND, WM_APP_TOGGLE, 1, 0); }
                        if masked { return 1; }
                    }
                }
            } else if k.vkCode == 0x52 && WIN_DOWN && RUN_KEY.load(std::sync::atomic::Ordering::Relaxed) && (down || up) {
                // Win+R: CuteShell's own Run box (also from a game, like the Start menu)
                if down { if !RUN_SWALLOWED { PostMessageW(AGENT_HWND, WM_APP_RUN, 0, 0); } WIN_COMBO = true; RUN_SWALLOWED = true; }
                return 1;   // RUN_SWALLOWED stays set until the Windows key is released (see above)
            } else if down && WIN_DOWN { WIN_COMBO = true; }
        }
    }
    CallNextHookEx(0, code, w, l)
}

impl Agent {
    unsafe fn manage_hook(&mut self) {
        // also during games: if Windows' Start was removed, a Windows key that reaches Windows shows the
        // "Critical Error" sign-out box. The hook only looks at the Windows key and passes everything on.
        let start_key = self.cfg.on("start.enabled") && self.cfg.on("start.win_key");
        let run_key = self.cfg.on("system.run_box");
        START_KEY.store(start_key, std::sync::atomic::Ordering::SeqCst);
        RUN_KEY.store(run_key, std::sync::atomic::Ordering::SeqCst);
        HOOK_WANTED.store(start_key || run_key, std::sync::atomic::Ordering::SeqCst);
        let _ = self.hook;
    }
    fn reload(&mut self) {
        self.cfg = cfg::Cfg::load();
        self.start.load_pinned(&self.cfg);
        let off_now = self.theme.load(&self.cfg, compat::detect().build);
        unsafe { if off_now { self.theme.reset_all(); } else { self.theme.sweep(); } }
    }
}

unsafe extern "system" fn agent_proc(h: HWND, m: u32, w: usize, l: isize) -> isize {
    // Reject queued Start/Run and stop the old agent even if handoff happened after launch.
    if matches!(m, 0x0113 | WM_APP_TOGGLE | WM_APP_RUN | WM_APP_RELOAD | WM_APP_FOREGROUND | 0x8007) && winrust_handoff() {
        HOOK_WANTED.store(false, std::sync::atomic::Ordering::SeqCst);
        win::PostQuitMessage(0);
        return 0;
    }
    match m {
        0x8007 => {
            with(|a| {
                if !a.cfg.on("start.enabled") || !a.cfg.on("start.taskbar_button") { return; }
                if a.layout_until.is_none() {
                    if SetTimer(h, 4, 40, std::ptr::null()) == 0 { return; }
                    a.catcher.raise();
                }
                a.layout_until=Some(std::time::Instant::now()+std::time::Duration::from_millis(360));
            });
            0
        }
        0x0113 => {   // WM_TIMER
            if w == 4 {
                with(|a| {
                    let want = a.cfg.on("start.enabled") && a.cfg.on("start.taskbar_button");
                    a.catcher.update(want);
                    if !want || !a.catcher.shown || a.layout_until.map_or(true,|t| std::time::Instant::now() >= t) {
                        KillTimer(h,4); a.layout_until=None;
                    }
                });
                return 0;
            }
            if w == 1 {
                with(|a| {
                    a.manage_hook();
                    a.ticks += 1;
                    let want = a.cfg.on("start.enabled") && a.cfg.on("start.taskbar_button");
                    a.catcher.update(want);
                    if a.ticks % 600 == 5 && !a.start.shown { a.start.refresh_apps(); }
                    if a.start.shown && a.start.refresh_search_if_updated() { a.start.render(); }
                    if a.ticks % 3 == 1 { unsafe { a.theme.old_tools(); } }   // new Explorer / Registry Editor panes
                    if a.ticks % 60 == 7 { a.theme.sweep(); }   // safety net; new windows are coloured as they appear   // app list: at start, then every 10 min
                });
            } else if w == 3 {
                with(|a| a.catcher.raise());   // cheap: keeps the Start button cover above the taskbar
            } else if w == 2 {
                KillTimer(h, 2);
                with(|a| { let want = a.cfg.on("start.enabled") && a.cfg.on("start.taskbar_button"); a.catcher.update(want); });
                if let Some((c, cp)) = with(|_a| (cfg::Cfg::load(), compat::detect())) {
                    match taskbar::apply_look(&c, &cp) { Ok(s) => log(&format!("agent: {}", s)), Err(e) => log(&format!("agent: {}", e)) }
                }
            }
            0
        }
        0x8006 => { log(if w == 1 { "Start key mask and replacement release queued (native suppression not confirmed)" } else { "Start key mask failed: physical release passed through; check session and integrity level" }); 0 }
        WM_APP_RELOAD => { with(|a| a.reload()); SetTimer(h, 2, 50, std::ptr::null()); 0 }
        WM_APP_THEME => { with(|a| a.theme.apply(w as HWND)); 0 }
        WM_APP_RUN => { panels::show_run(); 0 }   // always our own Run box (also from a game), like the Start menu
        WM_APP_FOREGROUND => {   // another window became active: show/hide/raise the Start button cover right away
            PostMessageW(h, 0x8007, 0, 0);
            with(|a| a.catcher.raise());
            with(|a| { let want = a.cfg.on("start.enabled") && a.cfg.on("start.taskbar_button"); a.catcher.update(want); a.catcher.raise(); });
            with(|a| { let fg = GetForegroundWindow(); a.theme.apply(fg); a.theme.focus_changed(fg); });
            0
        }
        WM_APP_TOGGLE => {
            with(|a| {
                if !a.cfg.on("start.enabled") { return; }
                if a.start.shown { a.start.hide(); } else { a.start.show(); }
                a.catcher.raise();   // like Windows' Start: also from a game
                if w == 1 { log(if a.start.shown { "Start key toggle processed: custom Start shown" } else { "Start key toggle processed: custom Start hidden" }); }
            });
            0
        }
        0x0010 => { win::PostQuitMessage(0); 0 }   // WM_CLOSE
        _ => {
            let tc = with(|a| a.taskbar_created).unwrap_or(0);
            if tc != 0 && m == tc {
                with(|a| {
                    a.catcher.root_reset();
                    let want = a.cfg.on("start.enabled") && a.cfg.on("start.taskbar_button");
                    a.catcher.update(want);
                });
                SetTimer(h, 2, 2500, std::ptr::null()); return 0; }   // Explorer restarted: re-apply the look
            DefWindowProcW(h, m, w, l)
        }
    }
}

fn lparam_xy(l: isize) -> (i32, i32) { ((l & 0xFFFF) as i16 as i32, ((l >> 16) & 0xFFFF) as i16 as i32) }

unsafe extern "system" fn start_proc(h: HWND, m: u32, w: usize, l: isize) -> isize {
    match m {
        0x0006 => {   // WM_ACTIVATE
            if w & 0xFFFF == 0 { with(|a| if !a.menu_busy { a.start.hide(); }); }
            0
        }
        0x0021 => 1,  // WM_MOUSEACTIVATE: activate
        0x0113 if w == 8 => {
            with(|a| {
                let s = &mut a.start;
                if let Some(goal) = s.target {
                    let d = goal.clamp(0, s.max_scroll()) - s.scroll;
                    s.scroll += if d.abs() <= 3 { d } else { d / 3 };
                    if d.abs() <= 3 { s.target = None; }
                    s.render();
                }
                if s.target.is_none() { KillTimer(h, 8); }
            });
            0
        }
        0x0113 if w == 7 => {
            with(|a| {
                let s = &mut a.start;
                s.t = (s.t + 15.0 / 140.0).min(1.0);
                if s.t >= 1.0 { KillTimer(h, 7); }
                s.render();
            });
            0
        }
        0x0200 => {   // WM_MOUSEMOVE
            let (x, y) = lparam_xy(l);
            with(|a| { let hv = a.start.hit(x, y); if hv != a.start.hover { a.start.hover = hv; a.start.render(); } });
            0
        }
        0x0202 => {   // WM_LBUTTONUP
            let (x, y) = lparam_xy(l);
            let hit = with(|a| a.start.hit(x, y)).flatten();
            match hit {
                Some(start::Hit::Shutdown) => { with(|a| a.start.hide()); start::power(false); }
                Some(start::Hit::Restart) => { with(|a| a.start.hide()); start::power(true); }
                Some(hv) => { with(|a| if a.start.activate(hv) { a.start.hide(); }); }
                None => {}
            }
            0
        }
        0x020A => {   // WM_MOUSEWHEEL
            let delta = ((w >> 16) & 0xFFFF) as i16 as i32;
            with(|a| { let s = &mut a.start; let amount = (delta as f32 * s.s * 40.0 / 120.0).round() as i32; let goal = (s.target.unwrap_or(s.scroll) - amount).clamp(0, s.max_scroll());
                s.hover = None;
                if s.target.is_some() || SetTimer(h, 8, 15, std::ptr::null()) != 0 { s.target = Some(goal); }
                else { s.scroll = goal; s.render(); } });
            0
        }
        0x0100 => {   // WM_KEYDOWN
            with(|a| {
                let s = &mut a.start;
                match w {
                    0x1B => { if s.query.is_empty() { s.hide(); } else { s.set_query(String::new()); s.render(); } }
                    0x28 => { if !s.results.is_empty() { s.sel = (s.sel + 1).min(s.results.len() - 1); s.target = None; s.ensure_selected_visible(); s.hover = None; s.render(); } }
                    0x26 => { if !s.results.is_empty() { s.sel = s.sel.saturating_sub(1); s.target = None; s.ensure_selected_visible(); s.hover = None; s.render(); } }
                    0x0D => { if !s.results.is_empty() { let i = s.sel; if s.activate(start::Hit::Result(i)) { s.hide(); } } }
                    _ => {}
                }
            });
            0
        }
        0x0102 => {   // WM_CHAR
            with(|a| {
                let s = &mut a.start;
                let mut q = s.query.clone();
                if w == 8 { q.pop(); } else if w >= 0x20 && w != 0x7F { if let Some(c) = char::from_u32(w as u32) { q.push(c); } } else { return; }
                s.set_query(q);
                s.render();
            });
            0
        }
        _ => DefWindowProcW(h, m, w, l),
    }
}

// the click-catcher over the taskbar's Start button (see catcher.rs)
unsafe extern "system" fn catcher_proc(h: HWND, m: u32, w: usize, l: isize) -> isize {
    match m {
        0x0021 => 3,   // WM_MOUSEACTIVATE: MA_NOACTIVATE - never steal focus from the Start menu or apps
        0x0200 => 0,                                                        // leave native artwork unchanged
        0x0201 | 0x0204 => 0,                                                 // button down: swallowed
        0x0202 => { PostMessageW(AGENT_HWND, WM_APP_TOGGLE, 0, 0); 0 }       // left click: CuteShell Start
        0x0205 => {                                                           // right click: Windows' Win+X menu, as on the real button
            let k = |vk: u16, up: bool| INPUT { kind: 1, ki: KEYBDINPUT { wVk: vk, wScan: 0, dwFlags: if up { 2 } else { 0 }, time: 0, dwExtraInfo: 0 }, _pad: [0; 8] };
            let ins = [k(0x5B, false), k(0x58, false), k(0x58, true), k(0x5B, true)];
            SendInput(4, ins.as_ptr(), std::mem::size_of::<INPUT>() as i32);
            0
        }
        _ => DefWindowProcW(h, m, w, l),
    }
}

// Windows-key hook on its own thread with nothing else to do, so it always answers instantly.
// (Windows silently removes a low-level hook that is late to answer - that used to happen while the
// agent thread was busy, and then the key reached Windows' removed Start.) Re-installed every 3 s
// in case Windows dropped it anyway.
unsafe extern "system" fn hook_timer(_h: HWND, _m: u32, _id: usize, _t: u32) {
    static mut HOOK: isize = 0;
    let want = HOOK_WANTED.load(std::sync::atomic::Ordering::SeqCst);
    // A hook must own the complete press/release sequence, including Win+R.
    if want && HOOK != 0 && (WIN_DOWN || CTRL_ESC) &&
        (GetAsyncKeyState(0x5B)<0 || GetAsyncKeyState(0x5C)<0 || GetAsyncKeyState(0x1B)<0) { return; }
    // Never leave an uncovered interval on renewal. Keep a working hook on install failure.
    if want {
        let next = SetWindowsHookExW(13, kb_hook, GetModuleHandleW(std::ptr::null()), 0);
        if next != 0 {
            let previous = HOOK;
            HOOK = next;
            if previous != 0 { UnhookWindowsHookEx(previous); }
        }
    } else {
        if HOOK != 0 { UnhookWindowsHookEx(HOOK); HOOK = 0; }
        WIN_DOWN = false; WIN_COMBO = false; RUN_SWALLOWED = false; CTRL_ESC = false;
    }
    static mut LAST: i32 = -1;
    let now = if !want { 0 } else if HOOK != 0 { 1 } else { 2 };
    if now != LAST { LAST = now; log(match now { 0 => "agent: Windows-key hook off", 1 => "agent: Windows-key hook on (own thread, renewed every 3 s)", _ => "agent: Windows-key hook FAILED to install" }); }
}

fn hook_thread() {
    std::thread::spawn(|| unsafe {
        hook_timer(0, 0, 0, 0);
        let f: unsafe extern "system" fn(HWND, u32, usize, u32) = hook_timer;
        SetTimer(0, 0, 3000, f as *const std::ffi::c_void);
        let mut msg: MSG = std::mem::zeroed();
        while GetMessageW(&mut msg, 0, 0, 0) > 0 { DispatchMessageW(&msg); }
    });
}

unsafe extern "system" fn on_foreground(_h: isize, _ev: u32, _w: HWND, _o: i32, _c: i32, _t: u32, _ms: u32) {
    PostMessageW(AGENT_HWND, WM_APP_FOREGROUND, 0, 0);
}

// a window appeared: colour it (EVENT_OBJECT_SHOW, window itself only)
unsafe extern "system" fn on_layout(_hook:isize, _ev:u32, w:HWND, obj:i32, child:i32, _tid:u32, _ms:u32) {
    // Limit to external top-level windows with taskbar buttons.
    if obj==0 && child==0 && w!=0 && GetWindowLongPtrW(w,-16) & 0x40000000 == 0
        && GetWindowLongPtrW(w,-20) & 0x80 == 0 {
        PostMessageW(AGENT_HWND, 0x8007, 0, 0);
    }
}

unsafe extern "system" fn on_show(_h: isize, _ev: u32, w: HWND, obj: i32, child: i32, _t: u32, _ms: u32) {
    if obj == 0 && child == 0 && w != 0 { PostMessageW(AGENT_HWND, WM_APP_THEME, w as usize, 0); }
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

unsafe fn start_window() -> HWND {
    let cls = make_class("CuteShellStart", start_proc);
    let t = wide("CuteShell Start");
    // WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST, WS_POPUP
    CreateWindowExW(0x0008_0000 | 0x80 | 0x8, cls.as_ptr(), t.as_ptr(), 0x8000_0000, 0, 0, 1, 1, 0, 0, GetModuleHandleW(std::ptr::null()), std::ptr::null_mut())
}

unsafe fn run_agent() {
    if winrust_handoff() { log("agent suppressed: WinRust owns desktop"); return; }
    let name = wide("Local\\CuteShellAgent");
    let mtx = CreateMutexW(std::ptr::null(), 0, name.as_ptr());
    if mtx == 0 || GetLastError() == 183 { return; }
    SetPriorityClass(GetCurrentProcess(), 0x4000);   // below normal: never competes with a game
    let cls = make_class("CuteShellAgent", agent_proc);
    let t = wide("CuteShell");
    let hwnd = CreateWindowExW(0x80, cls.as_ptr(), t.as_ptr(), 0x8000_0000, 0, 0, 0, 0, 0, 0, GetModuleHandleW(std::ptr::null()), std::ptr::null_mut());
    if hwnd == 0 { return; }
    AGENT_HWND = hwnd;
    let c = cfg::Cfg::load();
    let start_key = c.on("start.enabled") && c.on("start.win_key");
    let run_key = c.on("system.run_box");
    START_KEY.store(start_key, std::sync::atomic::Ordering::SeqCst);
    RUN_KEY.store(run_key, std::sync::atomic::Ordering::SeqCst);
    HOOK_WANTED.store(start_key || run_key, std::sync::atomic::Ordering::SeqCst);
    hook_thread();
    let sw = start_window();
    let ccls = make_class("CuteShellStartButton", catcher_proc);
    let ct = wide("CuteShell Start button");
    // WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE, WS_POPUP
    let cw = CreateWindowExW(0x0008_0000 | 0x80 | 0x8 | 0x0800_0000, ccls.as_ptr(), ct.as_ptr(), 0x8000_0000, 0, 0, 1, 1, 0, 0, GetModuleHandleW(std::ptr::null()), std::ptr::null_mut());
    let tcm = wide("TaskbarCreated");
    let a = Agent { hwnd, start: start::Start::new(sw, &c), cfg: c, hook: 0, taskbar_created: RegisterWindowMessageW(tcm.as_ptr()), layout_until: None, ticks: 0, menu_busy: false, catcher: catcher::Catcher::new(cw), theme: theme::Theme::new() };
    let _ = a.hwnd;
    AGENT.with(|x| *x.borrow_mut() = Some(a));
    with(|a| a.manage_hook());
    with(|a| { a.theme.load(&a.cfg, compat::detect().build); });
    with(|a| { let want = a.cfg.on("start.enabled") && a.cfg.on("start.taskbar_button"); a.catcher.update(want); });
    SetWinEventHook(0x8002, 0x8003, 0, on_layout, 0, 0, 2); // SHOW/HIDE, skip our own windows
    SetWinEventHook(3, 3, 0, on_foreground, 0, 0, 0);
    SetWinEventHook(0x8002, 0x8002, 0, on_show, 0, 0, 0);   // EVENT_OBJECT_SHOW, also out of context   // EVENT_SYSTEM_FOREGROUND, out of context (no code in other processes)
    SetTimer(hwnd, 1, 1000, std::ptr::null());
    SetTimer(hwnd, 2, 3000, std::ptr::null());
    SetTimer(hwnd, 3, 400, std::ptr::null());
    with(|a| a.theme.sweep());
    log("agent started");
    let mut msg: MSG = std::mem::zeroed();
    while GetMessageW(&mut msg, 0, 0, 0) > 0 { TranslateMessage(&msg); DispatchMessageW(&msg); }
    HOOK_WANTED.store(false, std::sync::atomic::Ordering::SeqCst);
    log("agent stopped");
}

// ---------------------------------------------------------------- elevated theme helper
// Windows (UIPI) stops a normal-rights program from colouring windows that run as administrator: Registry Editor,
// Terminal or Explorer opened "as administrator". CuteTool is elevated already and starts this helper with `cuteshell.exe themer`.
// It does the theming only. Start, the taskbar and the Windows key stay in the normal agent, so everything opened from the
// Start menu keeps normal rights (an elevated Start menu would make every app it launches elevated).
struct Themer { cfg: cfg::Cfg, theme: theme::Theme, ticks: u32, stamp: Option<std::time::SystemTime> }
thread_local! { static THEMER: RefCell<Option<Themer>> = const { RefCell::new(None) }; }

fn with_themer<R>(f: impl FnOnce(&mut Themer) -> R) -> Option<R> {
    THEMER.with(|t| match t.try_borrow_mut() { Ok(mut g) => g.as_mut().map(f), Err(_) => None })
}
fn cfg_stamp() -> Option<std::time::SystemTime> { std::fs::metadata(cfg::path()).and_then(|m| m.modified()).ok() }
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
    fn reload(&mut self) {
        self.cfg = cfg::Cfg::load();
        let off_now = self.theme.load(&self.cfg, compat::detect().build);
        unsafe { if off_now { self.theme.reset_all(); } else { self.theme.sweep(); } }
        self.stamp = cfg_stamp();
    }
}

unsafe extern "system" fn themer_proc(h: HWND, m: u32, w: usize, l: isize) -> isize {
    match m {
        0x0113 => {   // WM_TIMER, once a second
            with_themer(|t| {
                t.ticks += 1;
                if cfg_stamp() != t.stamp { t.reload(); }                    // settings changed (CuteTool Apply)
                if t.ticks % 3 == 1 { unsafe { t.theme.old_tools(); } }      // new Explorer / Registry Editor panes
                if t.ticks % 60 == 7 { t.theme.sweep(); }                    // safety net
            });
            0
        }
        WM_APP_THEME => { with_themer(|t| t.theme.apply(w as HWND)); 0 }
        WM_APP_FOREGROUND => { with_themer(|t| { let fg = GetForegroundWindow(); t.theme.apply(fg); t.theme.focus_changed(fg); }); 0 }
        WM_APP_RELOAD => { with_themer(|t| t.reload()); 0 }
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
    let cls = make_class("CuteShellThemer", themer_proc);
    let t = wide("CuteShell theme helper");
    let hwnd = CreateWindowExW(0x80, cls.as_ptr(), t.as_ptr(), 0x8000_0000, 0, 0, 0, 0, 0, 0, GetModuleHandleW(std::ptr::null()), std::ptr::null_mut());
    if hwnd == 0 { return; }
    AGENT_HWND = hwnd;   // the shared WinEvent callbacks post to this window
    let c = cfg::Cfg::load();
    let mut theme = theme::Theme::new();
    theme.load(&c, compat::detect().build);
    THEMER.with(|x| *x.borrow_mut() = Some(Themer { cfg: c, theme, ticks: 0, stamp: cfg_stamp() }));
    SetWinEventHook(3, 3, 0, on_foreground, 0, 0, 0);        // EVENT_SYSTEM_FOREGROUND
    SetWinEventHook(0x8002, 0x8002, 0, on_show, 0, 0, 0);    // EVENT_OBJECT_SHOW
    SetTimer(hwnd, 1, 1000, std::ptr::null());
    with_themer(|t| t.theme.sweep());
    log("theme helper started (elevated)");
    let mut msg: MSG = std::mem::zeroed();
    while GetMessageW(&mut msg, 0, 0, 0) > 0 { TranslateMessage(&msg); DispatchMessageW(&msg); }
    log("theme helper stopped");
}

fn agent_window() -> HWND { let c = wide("CuteShellAgent"); unsafe { FindWindowW(c.as_ptr(), std::ptr::null()) } }

fn cmd_status() -> i32 {
    let cp = compat::detect();
    let c = cfg::Cfg::load();
    let mut l = vec!["CuteShell 1.0".to_string()];
    l.extend(cp.report());
    l.push(format!("Agent: {}", if agent_window() != 0 { "running" } else { "not running" }));
    let pidf = std::fs::read_to_string(format!("{}\\cuteshell-tap.pid", root())).ok().and_then(|s| s.trim().parse::<u32>().ok()).unwrap_or(0);
    l.push(format!("Explorer module: {}", if pidf != 0 && pidf == taskbar::explorer_pid() { "loaded" } else { "not loaded" }));
    l.push(format!("Taskbar style: {} ({}% opacity), top line {}", c.s("taskbar.style"), c.n("taskbar.opacity", 0, 100, 35), if c.on("taskbar.hide_line") { "hidden" } else { "shown" }));
    l.push(format!("Start menu: {}", if c.on("start.enabled") { "CuteShell Start (Windows key)" } else { "Windows Start" }));
    l.push(format!("Windows key interception configured: {}", c.on("start.enabled") && c.on("start.win_key")));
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

// Shared appearance only: do not touch WinRust's taskbar, restart Explorer or start CuteShell.
fn cmd_apply_look() -> i32 {
    let c = cfg::Cfg::load();
    let mut lines = vec!["Windows appearance applied (shell unchanged)".to_string()];
    lines.extend(look::apply(&c));
    log(&lines.join(" | "));
    out(&lines);
    0
}

fn cmd_apply(restart: bool) -> i32 {
    if winrust_handoff() { return cmd_apply_look(); }
    let cp = compat::detect();
    let c = cfg::Cfg::load();
    let mut l = vec![format!("CuteShell apply on build {}.{}", cp.build, cp.ubr)];
    let tb = taskbar::apply_settings(&c, &cp);
    let (mut ex, mut need_restart) = explorer::apply(&c, &cp);
    ex.extend(look::apply(&c));
    // Explorer owns the taskbar's own brush; once the module changed it, only a restart brings Windows' look back exactly
    if taskbar::rules(&c).is_empty() && taskbar::tap_loaded() { need_restart = true; l.push("taskbar: back to Windows' own look after Explorer restarts".into()); }
    for x in tb.iter().chain(ex.iter()) { l.push(format!("changed: {}", x)); }
    let ag = agent_window();
    if ag != 0 { unsafe { PostMessageW(ag, WM_APP_RELOAD, 0, 0); } l.push("taskbar look: handed to the running agent".into()); }
    else { match taskbar::apply_look(&c, &cp) { Ok(s) => l.push(format!("taskbar look: {}", s)), Err(e) => l.push(format!("taskbar look: {}", e)) } }
    if need_restart {
        if restart { taskbar::restart_explorer(); l.push("Explorer restarted".into()); }
        else { l.push("RESTART_EXPLORER_RECOMMENDED".into()); }
    }
    if tb.is_empty() && ex.is_empty() { l.push("Windows settings: nothing to change".into()); }
    log(&l.join(" | "));
    out(&l);
    0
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
    let ag = agent_window();
    if hard { taskbar::restart_explorer(); l.push("Explorer restarted (module unloaded, Windows' own taskbar look)".into()); }
    else if taskbar::tap_loaded() { l.push("RESTART_EXPLORER_RECOMMENDED".into()); }
    else if ag != 0 { unsafe { PostMessageW(ag, WM_APP_RELOAD, 0, 0); } l.push("taskbar look reset by the agent".into()); }
    else if taskbar::explorer_pid() != 0 && std::path::Path::new(&format!("{}\\cuteshell-tap.pid", root())).exists() {
        match taskbar::inject() { Ok(_) => l.push("taskbar look reset".into()), Err(e) => l.push(format!("taskbar look: {}", e)) }
    }
    broadcast_setting("TraySettings");
    log(&l.join(" | "));
    out(&l);
    0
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

unsafe fn cmd_snapshot(path: &str) -> i32 {
    let sw = start_window();
    let c = cfg::Cfg::load();
    let mut s = start::Start::new(sw, &c);
    s.refresh_apps();
    s.prepare_snapshot();
    s.hover = Some(start::Hit::Restart);   // show the hover label on the power buttons
    let f = s.compose();
    s.hover = None;
    write_bmp(&path.replace(".bmp", "-home.bmp"), s.w, s.h, &f, 0x48282A);
    s.set_query("no".into());
    let f = s.compose();
    write_bmp(&path.replace(".bmp", "-search.bmp"), s.w, s.h, &f, 0x48282A);
    out(&[format!("{} apps found; {} match \"no\"; snapshots written", s.all.len(), s.results.len())]);
    0
}

fn main() {
    let args: Vec<String> = std::env::args().skip(1).collect();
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
            "apply-look" => cmd_apply_look(),
            "restore" => cmd_restore(flag("--hard")),
            "set" if args.len() >= 3 => match cfg::set(&args[1], &args[2..].join(" ")) { Ok(_) => { out(&[format!("{} = {}", args[1], args[2..].join(" "))]); 0 } Err(e) => { out(&[format!("error: {}", e)]); 1 } },
            "start" if winrust_handoff() => { out(&["Start belongs to WinRust".into()]); 0 }
            "start" => { let a = agent_window(); if a != 0 { PostMessageW(a, WM_APP_TOGGLE, 0, 0); 0 } else { out(&["agent not running".into()]); 1 } }
            "quit" => { let a = agent_window(); if a != 0 { PostMessageW(a, 0x0010, 0, 0); } 0 }
            "inject" if winrust_handoff() => { out(&["Taskbar belongs to WinRust".into()]); 0 }
            "inject" => match taskbar::inject() { Ok(s) => { out(&[s]); 0 } Err(e) => { out(&[e]); 1 } },
            "about" => panels::run_about(),
            "winver" if args.len() >= 2 => cmd_winver(&args[1]),
            "snapshot-panels" if args.len() >= 2 => { panels::snapshot(&args[1]); out(&["panels rendered".into()]); 0 }
            "snapshot-start" if args.len() >= 2 => cmd_snapshot(&args[1]),
            _ => { out(&["usage: cuteshell [agent|themer|status|apply [--restart-explorer]|set section.key value|restore [--hard]|start|quit]".into()]); 1 }
        };
        std::process::exit(code);
    }
}

