// CuteOS About window (replaces winver) and Run box (replaces Win+R): own layered windows drawn with the
// same pixel helpers and CuteTool palette as the Start menu.
//   - About runs as its own short-lived process (cuteshell.exe about): Windows starts it in place of winver.exe.
//   - Run lives in the agent (like the Start menu), so it gets keyboard focus the same way.
use crate::gfx::{self, *};
use crate::reg::{self, Val};
use crate::start::{sparkle, ACCENT, BG, MUTED, PANEL_HI, TEXT};
use crate::win::*;
use std::cell::RefCell;

#[derive(PartialEq, Clone, Copy)]
enum Kind { About, Run }

struct Panel {
    kind: Kind, hwnd: HWND, w: i32, h: i32, s: f32, x: i32, y: i32,
    mem_dc: HDC, #[allow(dead_code)] bmp: isize, bits: *mut u32,
    text: String, err: String, hist: Vec<String>, hist_i: usize, hover_ok: bool, rows: Vec<(String, String)>,
}

thread_local! { static P: RefCell<Option<Panel>> = const { RefCell::new(None) }; }

const RUNMRU: &str = "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\RunMRU";
const CV: &str = "SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion";

fn label(s: &str, px: f32, scale: f32, weight: i32, color: u32) -> Img { tint(&unsafe { text_img(s, (px * scale).round() as i32, weight) }, rgb(color)) }

unsafe fn dpi_scale() -> f32 {
    let mut p = POINT::default();
    GetCursorPos(&mut p);
    let (mut x, mut y) = (96u32, 96u32);
    GetDpiForMonitor(MonitorFromPoint(p, 2), 0, &mut x, &mut y);
    (x as f32 / 96.0).max(1.0)
}

fn reg_str(name: &str) -> String { match reg::get(HKLM, CV, name) { Some(Val::Str(s)) => s, _ => String::new() } }

fn about_rows() -> Vec<(String, String)> {
    let build: u32 = reg_str("CurrentBuild").parse().unwrap_or(0);
    let ubr = reg::get_dword(HKLM, CV, "UBR").unwrap_or(0);
    let dv = reg_str("DisplayVersion");
    let ed = match reg_str("EditionID").as_str() { "Core" | "CoreN" | "CoreSingleLanguage" => "Home".to_string(), "Professional" => "Pro".to_string(), e => e.to_string() };
    let os = if build >= 22000 { "Windows 11" } else { "Windows 10" };
    let cute = std::fs::read_to_string(expand("%ProgramData%\\PUPPYOS\\PUPPYTOOL\\version.txt")).unwrap_or_default();
    let owner = reg_str("RegisteredOwner");
    let org = reg_str("RegisteredOrganization");
    let mut v = vec![
        ("Edition".to_string(), format!("{} {}", os, ed).trim().to_string()),
        ("Version".to_string(), format!("{} (OS Build {}.{})", dv, build, ubr)),
    ];
    if !cute.trim().is_empty() { v.push(("CuteOS".to_string(), cute.trim().to_string())); }
    let reg_to = [owner, org].iter().filter(|s| !s.is_empty()).cloned().collect::<Vec<_>>().join("  ·  ");
    if !reg_to.is_empty() { v.push(("Licensed to".to_string(), reg_to)); }
    v
}

impl Panel {
    unsafe fn new(kind: Kind) -> Panel {
        let s = dpi_scale();
        let (lw, lh) = if kind == Kind::About { (560.0, 380.0) } else { (540.0, 168.0) };
        let (w, h) = ((lw * s).round() as i32, (lh * s).round() as i32);
        let mut p = POINT::default();
        GetCursorPos(&mut p);
        let mut mi = MONITORINFO { cbSize: std::mem::size_of::<MONITORINFO>() as u32, rcMonitor: RECT::default(), rcWork: RECT::default(), dwFlags: 0 };
        GetMonitorInfoW(MonitorFromPoint(p, 2), &mut mi);
        let wk = mi.rcWork;
        let (x, y) = if kind == Kind::About { (wk.left + (wk.right - wk.left - w) / 2, wk.top + (wk.bottom - wk.top - h) / 2) }
                     else { (wk.left + (12.0 * s) as i32, wk.bottom - h - (12.0 * s) as i32) };
        let cls = register_class();
        let t = wide(if kind == Kind::About { "About CuteOS" } else { "Run" });
        // WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST, WS_POPUP
        let hwnd = CreateWindowExW(0x0008_0000 | 0x80 | 0x8, cls.as_ptr(), t.as_ptr(), 0x8000_0000, x, y, w, h, 0, 0, GetModuleHandleW(std::ptr::null()), std::ptr::null_mut());
        let mem_dc = CreateCompatibleDC(0);
        let (bmp, bits) = dib(mem_dc, w, h);
        if bmp != 0 { SelectObject(mem_dc, bmp); }
        Panel { kind, hwnd, w, h, s, x, y, mem_dc, bmp, bits, text: String::new(), err: String::new(), hist: Vec::new(), hist_i: 0, hover_ok: false, rows: Vec::new() }
    }

    fn u(&self, v: f32) -> f32 { v * self.s }

    fn ok_rect(&self) -> (f32, f32, f32, f32) { let (bw, bh) = (self.u(96.0), self.u(36.0)); (self.w as f32 - bw - self.u(28.0), self.h as f32 - bh - self.u(26.0), bw, bh) }

    fn compose(&self) -> Vec<u32> {
        let (w, h, s) = (self.w, self.h, self.s);
        let mut f = vec![0u32; (w * h) as usize];
        fill_rrect(&mut f, w, h, 0.0, 0.0, w as f32, h as f32, self.u(16.0), rgb(ACCENT), 0.55);
        fill_rrect(&mut f, w, h, s, s, w as f32 - 2.0 * s, h as f32 - 2.0 * s, self.u(15.0), rgb(BG), 0.98);
        if self.kind == Kind::About { self.compose_about(&mut f) } else { self.compose_run(&mut f) }
        f
    }

    fn compose_about(&self, f: &mut [u32]) {
        let (w, h, s) = (self.w, self.h, self.s);
        sparkle(f, w, h, self.u(70.0), self.u(78.0), self.u(30.0), rgb(ACCENT), 1.0);
        let t = label("CuteOS", 40.0, s, 600, TEXT);
        draw_img(f, w, h, &t, self.u(118.0) as i32, self.u(40.0) as i32, 1.0);
        let t = label("Windows, made cute.", 14.0, s, 400, MUTED);
        draw_img(f, w, h, &t, self.u(121.0) as i32, self.u(96.0) as i32, 1.0);
        fill_rrect(f, w, h, self.u(36.0), self.u(138.0), w as f32 - self.u(72.0), s.max(1.0), 0.0, rgb(PANEL_HI), 1.0);
        let mut y = self.u(160.0);
        for (k, v) in &self.rows {
            let a = label(k, 14.0, s, 600, MUTED);
            draw_img(f, w, h, &a, self.u(40.0) as i32, y as i32, 1.0);
            let b = label(v, 14.0, s, 400, TEXT);
            draw_img(f, w, h, &b, self.u(150.0) as i32, y as i32, 1.0);
            y += self.u(30.0);
        }
        let t = label("© Microsoft Corporation. All rights reserved.", 12.0, s, 400, MUTED);
        draw_img(f, w, h, &t, self.u(40.0) as i32, (h as f32 - self.u(74.0)) as i32, 1.0);
        let t = label("Windows is licensed under the Microsoft Software License Terms.", 12.0, s, 400, MUTED);
        draw_img(f, w, h, &t, self.u(40.0) as i32, (h as f32 - self.u(54.0)) as i32, 1.0);
        let (x, yy, bw, bh) = self.ok_rect();
        fill_rrect(f, w, h, x, yy, bw, bh, self.u(10.0), rgb(ACCENT), if self.hover_ok { 1.0 } else { 0.85 });
        let t = label("OK", 14.0, s, 600, BG);
        draw_img(f, w, h, &t, (x + (bw - t.w as f32) / 2.0) as i32, (yy + (bh - t.h as f32) / 2.0) as i32, 1.0);
    }

    fn compose_run(&self, f: &mut [u32]) {
        let (w, h, s) = (self.w, self.h, self.s);
        sparkle(f, w, h, self.u(34.0), self.u(34.0), self.u(10.0), rgb(ACCENT), 1.0);
        let t = label("Run", 15.0, s, 600, TEXT);
        draw_img(f, w, h, &t, self.u(54.0) as i32, self.u(23.0) as i32, 1.0);
        let t = label("Type the name of a program, folder, document or website.", 12.5, s, 400, MUTED);
        draw_img(f, w, h, &t, self.u(54.0) as i32, self.u(46.0) as i32, 1.0);
        let (bx, by, bw, bh) = (self.u(24.0), self.u(76.0), w as f32 - self.u(48.0), self.u(42.0));
        fill_rrect(f, w, h, bx, by, bw, bh, self.u(10.0), rgb(ACCENT), 0.7);
        fill_rrect(f, w, h, bx + s, by + s, bw - 2.0 * s, bh - 2.0 * s, self.u(9.0), rgb(BG), 1.0);
        let avail = (bw - self.u(28.0)) as i32;
        let mut shown = self.text.clone() + "|";
        let mut img = label(&shown, 15.0, s, 400, TEXT);
        while img.w > avail && shown.chars().count() > 2 { shown = shown.chars().skip(1).collect(); img = label(&shown, 15.0, s, 400, TEXT); }
        draw_img(f, w, h, &img, (bx + self.u(14.0)) as i32, (by + (bh - img.h as f32) / 2.0) as i32, 1.0);
        let (msg, col) = if self.err.is_empty() { ("Enter to run   ·   Ctrl+Shift+Enter as administrator   ·   Esc to close".to_string(), MUTED) } else { (self.err.clone(), 0xE58FA8) };
        let t = label(&msg, 12.0, s, 400, col);
        draw_img(f, w, h, &t, self.u(26.0) as i32, (by + bh + self.u(14.0)) as i32, 1.0);
    }

    unsafe fn present(&self, alpha: u8) {
        if self.bits.is_null() { return; }
        let f = self.compose();
        std::ptr::copy_nonoverlapping(f.as_ptr(), self.bits, f.len());
        let pt = POINT { x: self.x, y: self.y };
        let (sz, src) = (SIZE { cx: self.w, cy: self.h }, POINT::default());
        let bf = BLENDFUNCTION { BlendOp: 0, BlendFlags: 0, SourceConstantAlpha: alpha, AlphaFormat: 1 };
        let screen = GetDC(0);
        UpdateLayeredWindow(self.hwnd, screen, &pt, &sz, self.mem_dc, &src, 0, &bf, 2);
        ReleaseDC(0, screen);
    }
}

unsafe fn register_class() -> Vec<u16> {
    let cls = wide("CuteShellPanel");
    let wc = WNDCLASSEXW {
        cbSize: std::mem::size_of::<WNDCLASSEXW>() as u32, style: 0, lpfnWndProc: panel_proc, cbClsExtra: 0, cbWndExtra: 0,
        hInstance: GetModuleHandleW(std::ptr::null()), hIcon: 0, hCursor: LoadCursorW(0, 32512 as *const u16), hbrBackground: 0,
        lpszMenuName: std::ptr::null(), lpszClassName: cls.as_ptr(), hIconSm: 0,
    };
    RegisterClassExW(&wc);
    cls
}

fn with<R>(f: impl FnOnce(&mut Panel) -> R) -> Option<R> {
    P.with(|p| match p.try_borrow_mut() { Ok(mut g) => g.as_mut().map(f), Err(_) => None })
}

// ---------------------------------------------------------------- Run box
fn load_history() -> Vec<String> {
    let order = match reg::get(HKCU, RUNMRU, "MRUList") { Some(Val::Str(s)) => s, _ => return Vec::new() };
    order.chars().filter_map(|c| match reg::get(HKCU, RUNMRU, &c.to_string()) { Some(Val::Str(s)) => Some(s.trim_end_matches("\\1").to_string()), _ => None }).collect()
}

fn save_history(cmd: &str, old: &[String]) {
    let mut list: Vec<String> = vec![cmd.to_string()];
    for o in old { if !o.eq_ignore_ascii_case(cmd) { list.push(o.clone()); } }
    list.truncate(26);
    let mut order = String::new();
    for (i, e) in list.iter().enumerate() {
        let c = (b'a' + i as u8) as char;
        reg::set(HKCU, RUNMRU, &c.to_string(), &Val::Str(format!("{}\\1", e)));
        order.push(c);
    }
    reg::set(HKCU, RUNMRU, "MRUList", &Val::Str(order));
}

unsafe fn execute(cmd: &str, admin: bool) -> Result<(), String> {
    let c = expand(cmd.trim());
    if c.is_empty() { return Err(String::new()); }

    // Match the normal Windows Run parsing rules: quoted executable/path first,
    // otherwise treat an existing full path as one item and split arguments only
    // at the first whitespace. Do not interpret dots as argument separators.
    let (mut file, mut args) = if let Some(rest) = c.strip_prefix('"') {
        match rest.find('"') {
            Some(i) => (rest[..i].to_string(), rest[i + 1..].trim().to_string()),
            None => return Err("The quoted path is missing its closing quote.".to_string()),
        }
    } else if std::path::Path::new(&c).exists() {
        (c.clone(), String::new())
    } else {
        match c.find(char::is_whitespace) {
            Some(i) => (c[..i].to_string(), c[i..].trim().to_string()),
            None => (c.clone(), String::new()),
        }
    };

    // Control Panel applets are .cpl libraries, not standalone executables.
    // Launch them through control.exe so powercfg.cpl, appwiz.cpl, sysdm.cpl,
    // ncpa.cpl, etc. work just like they do in the native Windows Run dialog.
    if file.to_ascii_lowercase().ends_with(".cpl") {
        let cpl = file;
        file = "control.exe".to_string();
        args = if args.is_empty() {
            format!("\\"{}\\" ", cpl).trim().to_string()
        } else {
            format!("\\"{}\\" {}", cpl, args)
        };
    }

    // MMC snap-ins are also document-like launch targets rather than EXEs.
    if file.to_ascii_lowercase().ends_with(".msc") {
        let msc = file;
        file = "mmc.exe".to_string();
        args = if args.is_empty() {
            format!("\\"{}\\" ", msc).trim().to_string()
        } else {
            format!("\\"{}\\" {}", msc, args)
        };
    }

    let op = wide(if admin { "runas" } else { "open" });
    let (f, a) = (wide(&file), wide(&args));
    let r = ShellExecuteW(0, op.as_ptr(), f.as_ptr(), if args.is_empty() { std::ptr::null() } else { a.as_ptr() }, std::ptr::null(), 1);
    if r > 32 {
        Ok(())
    } else {
        Err(format!("Windows cannot find '{}'. Check the name and try again.", file))
    }
}

unsafe fn clipboard_text() -> String {
    let mut out = String::new();
    if OpenClipboard(0) != 0 {
        let h = GetClipboardData(13);   // CF_UNICODETEXT
        if h != 0 {
            let p = GlobalLock(h) as *const u16;
            if !p.is_null() { out = from_wide_ptr(p); GlobalUnlock(h); }
        }
        CloseClipboard();
    }
    out.replace(['\r', '\n'], " ")
}

/// Open the Run box (agent process).
pub unsafe fn show_run() {
    let exists = P.with(|p| p.borrow().is_some());
    if !exists { let pn = Panel::new(Kind::Run); P.with(|p| *p.borrow_mut() = Some(pn)); }
    let hwnd = with(|p| {
        p.text.clear(); p.err.clear(); p.hist = load_history(); p.hist_i = 0;
        // the monitor / DPI can differ from last time: rebuild the bitmap when the size no longer fits
        p.present(255);
        p.hwnd
    }).unwrap_or(0);
    if hwnd != 0 { ShowWindow(hwnd, 5); SetForegroundWindow(hwnd); }
}

// ---------------------------------------------------------------- About
/// `cuteshell.exe about` - also what Windows starts in place of winver.exe.
pub unsafe fn run_about() -> i32 {
    let mut pn = Panel::new(Kind::About);
    pn.rows = about_rows();
    let hwnd = pn.hwnd;
    if hwnd == 0 { return 1; }
    pn.present(255);
    P.with(|p| *p.borrow_mut() = Some(pn));
    ShowWindow(hwnd, 5);
    SetForegroundWindow(hwnd);
    let mut msg: MSG = std::mem::zeroed();
    while GetMessageW(&mut msg, 0, 0, 0) > 0 { TranslateMessage(&msg); DispatchMessageW(&msg); }
    0
}

fn lparam_xy(l: isize) -> (i32, i32) { ((l & 0xFFFF) as i16 as i32, ((l >> 16) & 0xFFFF) as i16 as i32) }

unsafe fn close(h: HWND, kind: Kind) {
    if kind == Kind::About { PostQuitMessage(0); } else { ShowWindow(h, 0); }
}

unsafe extern "system" fn panel_proc(h: HWND, m: u32, w: usize, l: isize) -> isize {
    let kind = with(|p| p.kind).unwrap_or(Kind::Run);
    match m {
        0x0021 => 1,   // WM_MOUSEACTIVATE
        0x0084 => {    // WM_NCHITTEST: About drags by its body (the OK button stays a button)
            if kind == Kind::About {
                let (x, y) = lparam_xy(l);
                let mut r = RECT::default();
                GetWindowRect(h, &mut r);
                let (cx, cy) = ((x - r.left) as f32, (y - r.top) as f32);
                let over_ok = with(|p| { let (a, b, c, d) = p.ok_rect(); cx >= a && cx <= a + c && cy >= b && cy <= b + d }).unwrap_or(false);
                return if over_ok { 1 } else { 2 };
            }
            1
        }
        0x0200 => {    // WM_MOUSEMOVE
            if kind == Kind::About {
                let (x, y) = lparam_xy(l);
                with(|p| { let (a, b, c, d) = p.ok_rect(); let hv = (x as f32) >= a && (x as f32) <= a + c && (y as f32) >= b && (y as f32) <= b + d; if hv != p.hover_ok { p.hover_ok = hv; p.present(255); } });
            }
            0
        }
        0x0202 => {    // WM_LBUTTONUP
            if kind == Kind::About {
                let (x, y) = lparam_xy(l);
                let hit = with(|p| { let (a, b, c, d) = p.ok_rect(); (x as f32) >= a && (x as f32) <= a + c && (y as f32) >= b && (y as f32) <= b + d }).unwrap_or(false);
                if hit { close(h, kind); }
            }
            0
        }
        0x0006 => {    // WM_ACTIVATE: the Run box closes when you click elsewhere
            if kind == Kind::Run && w & 0xFFFF == 0 { ShowWindow(h, 0); }
            0
        }
        0x0100 => {    // WM_KEYDOWN
            match w {
                0x1B => close(h, kind),
                0x0D => {
                    if kind == Kind::About { close(h, kind); } else {
                        let admin = GetKeyState(0x11) < 0 && GetKeyState(0x10) < 0;
                        let (cmd, old) = with(|p| (p.text.clone(), p.hist.clone())).unwrap_or_default();
                        match execute(&cmd, admin) {
                            Ok(()) => { save_history(&cmd, &old); ShowWindow(h, 0); }
                            Err(e) => { with(|p| { p.err = e; p.present(255); }); }
                        }
                    }
                }
                0x26 | 0x28 if kind == Kind::Run => {
                    with(|p| {
                        if p.hist.is_empty() { return; }
                        // hist_i 0 = nothing chosen, i = the i-th most recent command
                        if w == 0x26 { p.hist_i = (p.hist_i + 1).min(p.hist.len()); } else { p.hist_i = p.hist_i.saturating_sub(1); }
                        p.text = if p.hist_i == 0 { String::new() } else { p.hist[p.hist_i - 1].clone() };
                        p.err.clear();
                        p.present(255);
                    });
                }
                0x56 if kind == Kind::Run && GetKeyState(0x11) < 0 => {   // Ctrl+V
                    let t = clipboard_text();
                    with(|p| { p.text.push_str(&t); p.err.clear(); p.present(255); });
                }
                _ => {}
            }
            0
        }
        0x0102 if kind == Kind::Run => {   // WM_CHAR
            with(|p| {
                if w == 8 { p.text.pop(); }
                else if w >= 0x20 && w != 0x7F { if let Some(c) = char::from_u32(w as u32) { p.text.push(c); } }
                else { return; }
                p.err.clear();
                p.present(255);
            });
            0
        }
        _ => DefWindowProcW(h, m, w, l),
    }
}

/// CI: render both panels to pictures.
pub unsafe fn snapshot(path: &str) {
    let mut a = Panel::new(Kind::About);
    a.rows = about_rows();
    let mut r = Panel::new(Kind::Run);
    r.text = "winver".to_string();
    for (p, suffix) in [(&a, "-about"), (&r, "-run")] {
        let f = p.compose();
        crate::write_bmp(&path.replace(".bmp", &format!("{}.bmp", suffix)), p.w, p.h, &f, 0x2A2530);
    }
}

#[allow(dead_code)]
fn unused(_: &gfx::Img) {}
