// CuteOS dock - a tiny pastel launcher that drops down from the top edge of the screen.
//
// * Rest the mouse on the top edge (middle) for a moment, or press Ctrl+Alt+Space.
// * Click an app to open it; right-click the dock to edit the app list / reload / close.
// * Apps live in %LOCALAPPDATA%\CuteOS\dock.txt  (Name | program or link | arguments | icon file[,index])
// * Never shows over a fullscreen game or presentation, and never opens, reads or touches another
//   process - it only asks Windows whether something is fullscreen and launches what you click.
// * No dependencies: plain Win32 + GDI, per-pixel-alpha layered window, ~0 CPU while hidden.
//   `cutedock.exe --show` opens it at start, `cutedock.exe --quit` closes a running dock.
#![windows_subsystem = "windows"]
#![allow(non_snake_case, clippy::upper_case_acronyms)]

use std::cell::RefCell;
use std::ffi::c_void;
use std::time::SystemTime;

type HWND = isize;
type HDC = isize;

// ---------------------------------------------------------------- Win32
#[repr(C)] #[derive(Clone, Copy, Default)] struct POINT { x: i32, y: i32 }
#[repr(C)] #[derive(Clone, Copy, Default)] struct RECT { left: i32, top: i32, right: i32, bottom: i32 }
#[repr(C)] #[derive(Clone, Copy, Default)] struct SIZE { cx: i32, cy: i32 }
#[repr(C)] struct WNDCLASSEXW {
    cbSize: u32, style: u32, lpfnWndProc: unsafe extern "system" fn(HWND, u32, usize, isize) -> isize,
    cbClsExtra: i32, cbWndExtra: i32, hInstance: isize, hIcon: isize, hCursor: isize, hbrBackground: isize,
    lpszMenuName: *const u16, lpszClassName: *const u16, hIconSm: isize,
}
#[repr(C)] struct MSG { hwnd: HWND, message: u32, wParam: usize, lParam: isize, time: u32, pt: POINT, lPrivate: u32 }
#[repr(C)] #[derive(Clone, Copy)] struct BITMAPINFOHEADER {
    biSize: u32, biWidth: i32, biHeight: i32, biPlanes: u16, biBitCount: u16, biCompression: u32,
    biSizeImage: u32, biXPelsPerMeter: i32, biYPelsPerMeter: i32, biClrUsed: u32, biClrImportant: u32,
}
#[repr(C)] struct BITMAPINFO { bmiHeader: BITMAPINFOHEADER, bmiColors: [u32; 4] }
#[repr(C)] struct ICONINFO { fIcon: i32, xHotspot: u32, yHotspot: u32, hbmMask: isize, hbmColor: isize }
#[repr(C)] struct BITMAP { bmType: i32, bmWidth: i32, bmHeight: i32, bmWidthBytes: i32, bmPlanes: u16, bmBitsPixel: u16, bmBits: *mut c_void }
#[repr(C)] struct MONITORINFO { cbSize: u32, rcMonitor: RECT, rcWork: RECT, dwFlags: u32 }
#[repr(C)] struct BLENDFUNCTION { BlendOp: u8, BlendFlags: u8, SourceConstantAlpha: u8, AlphaFormat: u8 }
#[repr(C)] struct SHFILEINFOW { hIcon: isize, iIcon: i32, dwAttributes: u32, szDisplayName: [u16; 260], szTypeName: [u16; 80] }

#[link(name = "user32")]
extern "system" {
    fn RegisterClassExW(c: *const WNDCLASSEXW) -> u16;
    fn CreateWindowExW(ex: u32, cls: *const u16, name: *const u16, style: u32, x: i32, y: i32, w: i32, h: i32, parent: HWND, menu: isize, inst: isize, param: *mut c_void) -> HWND;
    fn DefWindowProcW(h: HWND, m: u32, w: usize, l: isize) -> isize;
    fn GetMessageW(m: *mut MSG, h: HWND, a: u32, b: u32) -> i32;
    fn TranslateMessage(m: *const MSG) -> i32;
    fn DispatchMessageW(m: *const MSG) -> isize;
    fn PostQuitMessage(code: i32);
    fn SetTimer(h: HWND, id: usize, ms: u32, f: *const c_void) -> usize;
    fn GetCursorPos(p: *mut POINT) -> i32;
    fn MonitorFromPoint(p: POINT, flags: u32) -> isize;
    fn MonitorFromWindow(h: HWND, flags: u32) -> isize;
    fn GetMonitorInfoW(m: isize, mi: *mut MONITORINFO) -> i32;
    fn UpdateLayeredWindow(h: HWND, dst: HDC, pt: *const POINT, sz: *const SIZE, src: HDC, spt: *const POINT, key: u32, bf: *const BLENDFUNCTION, flags: u32) -> i32;
    fn ShowWindow(h: HWND, cmd: i32) -> i32;
    fn RegisterHotKey(h: HWND, id: i32, mods: u32, vk: u32) -> i32;
    fn GetForegroundWindow() -> HWND;
    fn GetWindowRect(h: HWND, r: *mut RECT) -> i32;
    fn GetWindowLongPtrW(h: HWND, i: i32) -> isize;
    fn GetClassNameW(h: HWND, s: *mut u16, n: i32) -> i32;
    fn GetDC(h: HWND) -> HDC;
    fn ReleaseDC(h: HWND, dc: HDC) -> i32;
    fn GetIconInfo(i: isize, ii: *mut ICONINFO) -> i32;
    fn DestroyIcon(i: isize) -> i32;
    fn CreatePopupMenu() -> isize;
    fn AppendMenuW(m: isize, f: u32, id: usize, s: *const u16) -> i32;
    fn TrackPopupMenu(m: isize, f: u32, x: i32, y: i32, r: i32, h: HWND, rc: *const c_void) -> i32;
    fn DestroyMenu(m: isize) -> i32;
    fn SetForegroundWindow(h: HWND) -> i32;
    fn LoadCursorW(i: isize, n: *const u16) -> isize;
    fn SetCursor(c: isize) -> isize;
    fn GetAsyncKeyState(vk: i32) -> i16;
    fn SetProcessDpiAwarenessContext(c: isize) -> i32;
    fn FindWindowW(cls: *const u16, name: *const u16) -> HWND;
    fn PostMessageW(h: HWND, m: u32, w: usize, l: isize) -> i32;
}
#[link(name = "gdi32")]
extern "system" {
    fn CreateCompatibleDC(dc: HDC) -> HDC;
    fn CreateDIBSection(dc: HDC, bi: *const BITMAPINFO, usage: u32, bits: *mut *mut c_void, sec: isize, off: u32) -> isize;
    fn SelectObject(dc: HDC, o: isize) -> isize;
    fn DeleteObject(o: isize) -> i32;
    fn DeleteDC(dc: HDC) -> i32;
    fn GetDIBits(dc: HDC, bm: isize, start: u32, lines: u32, bits: *mut c_void, bi: *mut BITMAPINFO, usage: u32) -> i32;
    fn GetObjectW(o: isize, n: i32, out: *mut c_void) -> i32;
    fn CreateFontW(h: i32, w: i32, e: i32, o: i32, weight: i32, i: u32, u: u32, s: u32, cs: u32, op: u32, cp: u32, q: u32, pf: u32, face: *const u16) -> isize;
    fn SetTextColor(dc: HDC, c: u32) -> u32;
    fn SetBkMode(dc: HDC, m: i32) -> i32;
    fn TextOutW(dc: HDC, x: i32, y: i32, s: *const u16, n: i32) -> i32;
    fn GetTextExtentPoint32W(dc: HDC, s: *const u16, n: i32, sz: *mut SIZE) -> i32;
    fn GdiFlush() -> i32;
}
#[link(name = "shell32")]
extern "system" {
    fn ShellExecuteW(h: HWND, op: *const u16, file: *const u16, args: *const u16, dir: *const u16, show: i32) -> isize;
    fn SHDefExtractIconW(file: *const u16, index: i32, flags: u32, large: *mut isize, small: *mut isize, size: u32) -> i32;
    fn SHGetFileInfoW(path: *const u16, attr: u32, info: *mut SHFILEINFOW, cb: u32, flags: u32) -> usize;
    fn SHQueryUserNotificationState(state: *mut i32) -> i32;
}
#[link(name = "shcore")]
extern "system" { fn GetDpiForMonitor(m: isize, kind: i32, x: *mut u32, y: *mut u32) -> i32; }
#[link(name = "kernel32")]
extern "system" {
    fn CreateMutexW(a: *const c_void, own: i32, name: *const u16) -> isize;
    fn GetLastError() -> u32;
    fn GetModuleHandleW(n: *const u16) -> isize;
    fn ExpandEnvironmentStringsW(src: *const u16, dst: *mut u16, n: u32) -> u32;
    fn GetCurrentProcess() -> isize;
    fn SetPriorityClass(p: isize, c: u32) -> i32;
}

const WM_DESTROY: u32 = 0x0002;
const WM_SETCURSOR: u32 = 0x0020;
const WM_MOUSEACTIVATE: u32 = 0x0021;
const WM_TIMER: u32 = 0x0113;
const WM_HOTKEY: u32 = 0x0312;
const WM_LBUTTONUP: u32 = 0x0202;
const WM_RBUTTONUP: u32 = 0x0205;
const WM_CLOSE: u32 = 0x0010;
const TICK_FAST: u32 = 15;
const TICK_IDLE: u32 = 60;

fn wide(s: &str) -> Vec<u16> { s.encode_utf16().chain(std::iter::once(0)).collect() }

fn expand(s: &str) -> String {
    let src = wide(s);
    let mut buf = vec![0u16; 4096];
    let n = unsafe { ExpandEnvironmentStringsW(src.as_ptr(), buf.as_mut_ptr(), buf.len() as u32) } as usize;
    if n == 0 || n > buf.len() { return s.to_string(); }
    String::from_utf16_lossy(&buf[..n - 1])
}

// ---------------------------------------------------------------- pixels (premultiplied BGRA in u32)
#[derive(Clone)]
struct Img { w: i32, h: i32, px: Vec<u32> }

const PINK: [f32; 3] = [255.0, 90.0, 160.0];
const VIOLET: [f32; 3] = [155.0, 92.0, 255.0];

fn pm(c: [f32; 3], a: f32) -> u32 {
    let a = a.clamp(0.0, 1.0);
    let ch = |v: f32| ((v * a) + 0.5).clamp(0.0, 255.0) as u32;
    (((a * 255.0 + 0.5) as u32) << 24) | (ch(c[0]) << 16) | (ch(c[1]) << 8) | ch(c[2])
}
fn over(d: u32, s: u32) -> u32 {
    let sa = s >> 24;
    if sa == 255 { return s; }
    if sa == 0 { return d; }
    let inv = 255 - sa;
    let mut out = 0u32;
    for sh in [0u32, 8, 16, 24] {
        let v = ((s >> sh) & 255) + ((((d >> sh) & 255) * inv + 127) / 255);
        out |= v.min(255) << sh;
    }
    out
}
fn scale_px(p: u32, k: f32) -> u32 {
    if k >= 1.0 { return p; }
    let mut out = 0u32;
    for sh in [0u32, 8, 16, 24] { out |= ((((p >> sh) & 255) as f32 * k + 0.5) as u32).min(255) << sh; }
    out
}
fn lerp3(a: [f32; 3], b: [f32; 3], t: f32) -> [f32; 3] { [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t] }
fn smooth(e0: f32, e1: f32, x: f32) -> f32 { let t = ((x - e0) / (e1 - e0)).clamp(0.0, 1.0); t * t * (3.0 - 2.0 * t) }
fn sd_rrect(px: f32, py: f32, cx: f32, cy: f32, hx: f32, hy: f32, r: f32) -> f32 {
    let qx = (px - cx).abs() - (hx - r);
    let qy = (py - cy).abs() - (hy - r);
    let (ox, oy) = (qx.max(0.0), qy.max(0.0));
    (ox * ox + oy * oy).sqrt() + qx.max(qy).min(0.0) - r
}

fn fill_rrect(dst: &mut [u32], dw: i32, dh: i32, x: f32, y: f32, w: f32, h: f32, r: f32, c: [f32; 3], a: f32) {
    let (cx, cy, hx, hy) = (x + w / 2.0, y + h / 2.0, w / 2.0, h / 2.0);
    for py in (y.floor() as i32).max(0)..((y + h).ceil() as i32).min(dh) {
        for px in (x.floor() as i32).max(0)..((x + w).ceil() as i32).min(dw) {
            let cov = (0.5 - sd_rrect(px as f32 + 0.5, py as f32 + 0.5, cx, cy, hx, hy, r)).clamp(0.0, 1.0);
            if cov > 0.0 { let i = (py * dw + px) as usize; dst[i] = over(dst[i], pm(c, a * cov)); }
        }
    }
}

fn draw_img(dst: &mut [u32], dw: i32, dh: i32, img: &Img, x: i32, y: i32, alpha: f32) {
    for iy in 0..img.h {
        let py = y + iy;
        if py < 0 || py >= dh { continue; }
        for ix in 0..img.w {
            let px = x + ix;
            if px < 0 || px >= dw { continue; }
            let s = scale_px(img.px[(iy * img.w + ix) as usize], alpha);
            let i = (py * dw + px) as usize;
            dst[i] = over(dst[i], s);
        }
    }
}

// bilinear, centred on (cx, cy), drawn `size` px wide/high
fn draw_scaled(dst: &mut [u32], dw: i32, dh: i32, img: &Img, cx: f32, cy: f32, size: f32) {
    let (x0, y0) = (cx - size / 2.0, cy - size / 2.0);
    let tex = |x: i32, y: i32| -> u32 { if x < 0 || y < 0 || x >= img.w || y >= img.h { 0 } else { img.px[(y * img.w + x) as usize] } };
    for py in (y0.floor() as i32).max(0)..((y0 + size).ceil() as i32 + 1).min(dh) {
        for px in (x0.floor() as i32).max(0)..((x0 + size).ceil() as i32 + 1).min(dw) {
            let u = (px as f32 + 0.5 - x0) / size * img.w as f32 - 0.5;
            let v = (py as f32 + 0.5 - y0) / size * img.h as f32 - 0.5;
            if u < -1.0 || v < -1.0 || u > img.w as f32 || v > img.h as f32 { continue; }
            let (iu, iv) = (u.floor() as i32, v.floor() as i32);
            let (fu, fv) = (u - iu as f32, v - iv as f32);
            let (a, b, c, d) = (tex(iu, iv), tex(iu + 1, iv), tex(iu, iv + 1), tex(iu + 1, iv + 1));
            let mut out = 0u32;
            for sh in [0u32, 8, 16, 24] {
                let g = |p: u32| ((p >> sh) & 255) as f32;
                let v = (g(a) * (1.0 - fu) + g(b) * fu) * (1.0 - fv) + (g(c) * (1.0 - fu) + g(d) * fu) * fv;
                out |= ((v + 0.5) as u32).min(255) << sh;
            }
            let i = (py * dw + px) as usize;
            dst[i] = over(dst[i], out);
        }
    }
}

// ---------------------------------------------------------------- GDI helpers
unsafe fn dib(dc: HDC, w: i32, h: i32) -> (isize, *mut u32) {
    let bi = BITMAPINFO {
        bmiHeader: BITMAPINFOHEADER { biSize: 40, biWidth: w, biHeight: -h, biPlanes: 1, biBitCount: 32, biCompression: 0, biSizeImage: 0, biXPelsPerMeter: 0, biYPelsPerMeter: 0, biClrUsed: 0, biClrImportant: 0 },
        bmiColors: [0; 4],
    };
    let mut bits: *mut c_void = std::ptr::null_mut();
    let bm = CreateDIBSection(dc, &bi, 0, &mut bits, 0, 0);
    (bm, bits as *mut u32)
}

/// White anti-aliased text; coverage becomes alpha.
unsafe fn text_img(s: &str, px: i32, weight: i32) -> Img {
    let dc = CreateCompatibleDC(0);
    let face = wide("Segoe UI");
    let font = CreateFontW(-px, 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 4, 0, face.as_ptr());
    let old_f = SelectObject(dc, font);
    let w: Vec<u16> = s.encode_utf16().collect();
    let mut sz = SIZE::default();
    GetTextExtentPoint32W(dc, w.as_ptr(), w.len() as i32, &mut sz);
    let (iw, ih) = (sz.cx.max(1) + 4, sz.cy.max(1) + 2);
    let (bm, bits) = dib(dc, iw, ih);
    let mut img = Img { w: iw, h: ih, px: vec![0; (iw * ih) as usize] };
    if bm != 0 && !bits.is_null() {
        let old_b = SelectObject(dc, bm);
        std::ptr::write_bytes(bits, 0, (iw * ih) as usize);
        SetBkMode(dc, 1);
        SetTextColor(dc, 0x00FF_FFFF);
        TextOutW(dc, 2, 1, w.as_ptr(), w.len() as i32);
        GdiFlush();
        let src = std::slice::from_raw_parts(bits, (iw * ih) as usize);
        for (o, p) in img.px.iter_mut().zip(src) { let c = (p >> 8) & 255; *o = (c << 24) | (c << 16) | (c << 8) | c; }
        SelectObject(dc, old_b);
        DeleteObject(bm);
    }
    SelectObject(dc, old_f);
    DeleteObject(font);
    DeleteDC(dc);
    img
}

unsafe fn icon_to_img(h: isize) -> Option<Img> {
    let mut ii = ICONINFO { fIcon: 0, xHotspot: 0, yHotspot: 0, hbmMask: 0, hbmColor: 0 };
    if GetIconInfo(h, &mut ii) == 0 { return None; }
    let mut out = None;
    if ii.hbmColor != 0 {
        let mut bm: BITMAP = std::mem::zeroed();
        GetObjectW(ii.hbmColor, std::mem::size_of::<BITMAP>() as i32, &mut bm as *mut _ as *mut c_void);
        let (w, hh) = (bm.bmWidth, bm.bmHeight.abs());
        if w > 0 && hh > 0 {
            let dc = GetDC(0);
            let mut bi = BITMAPINFO {
                bmiHeader: BITMAPINFOHEADER { biSize: 40, biWidth: w, biHeight: -hh, biPlanes: 1, biBitCount: 32, biCompression: 0, biSizeImage: 0, biXPelsPerMeter: 0, biYPelsPerMeter: 0, biClrUsed: 0, biClrImportant: 0 },
                bmiColors: [0; 4],
            };
            let mut px = vec![0u32; (w * hh) as usize];
            if GetDIBits(dc, ii.hbmColor, 0, hh as u32, px.as_mut_ptr() as *mut c_void, &mut bi, 0) != 0 {
                if px.iter().all(|p| p >> 24 == 0) {
                    // old-style icon: take transparency from the AND mask
                    let mut mask = vec![0u32; (w * hh) as usize];
                    bi.bmiHeader.biHeight = -hh;
                    if ii.hbmMask != 0 && GetDIBits(dc, ii.hbmMask, 0, hh as u32, mask.as_mut_ptr() as *mut c_void, &mut bi, 0) != 0 {
                        for (p, m) in px.iter_mut().zip(&mask) { *p = if m & 0xFF_FFFF == 0 { *p | 0xFF00_0000 } else { 0 }; }
                    } else {
                        for p in px.iter_mut() { *p |= 0xFF00_0000; }
                    }
                }
                for p in px.iter_mut() {   // straight -> premultiplied
                    let a = *p >> 24;
                    let f = |sh: u32| (((*p >> sh) & 255) * a + 127) / 255;
                    *p = (a << 24) | (f(16) << 16) | (f(8) << 8) | f(0);
                }
                out = Some(Img { w, h: hh, px });
            }
            ReleaseDC(0, dc);
        }
        DeleteObject(ii.hbmColor);
    }
    if ii.hbmMask != 0 { DeleteObject(ii.hbmMask); }
    out
}

unsafe fn load_icon(file: &str, index: i32, size: i32) -> Option<Img> {
    if file.is_empty() { return None; }
    let w = wide(file);
    let mut large: isize = 0;
    if SHDefExtractIconW(w.as_ptr(), index, 0, &mut large, std::ptr::null_mut(), (size as u32 & 0xFFFF) | (16 << 16)) == 0 && large != 0 {
        let img = icon_to_img(large);
        DestroyIcon(large);
        if img.is_some() { return img; }
    }
    // shortcuts, folders, documents: the shell's own (32 px) icon
    let mut fi: SHFILEINFOW = std::mem::zeroed();
    if SHGetFileInfoW(w.as_ptr(), 0, &mut fi, std::mem::size_of::<SHFILEINFOW>() as u32, 0x100) != 0 && fi.hIcon != 0 {
        let img = icon_to_img(fi.hIcon);
        DestroyIcon(fi.hIcon);
        return img;
    }
    None
}

/// Pastel bubble with the app's first letter - used when an app has no icon.
unsafe fn letter_icon(name: &str, size: i32) -> Img {
    const COLS: [[f32; 3]; 5] = [[255.0, 143.0, 190.0], [178.0, 140.0, 255.0], [255.0, 176.0, 150.0], [130.0, 214.0, 186.0], [140.0, 186.0, 255.0]];
    let hash = name.bytes().fold(7u32, |h, b| h.wrapping_mul(31).wrapping_add(b as u32));
    let mut img = Img { w: size, h: size, px: vec![0; (size * size) as usize] };
    let s = size as f32;
    fill_rrect(&mut img.px, size, size, s * 0.06, s * 0.06, s * 0.88, s * 0.88, s * 0.3, COLS[(hash % 5) as usize], 1.0);
    let ch: String = name.chars().next().unwrap_or('?').to_uppercase().collect();
    let t = text_img(&ch, (s * 0.5) as i32, 700);
    let (x, y) = ((size - t.w) / 2, (size - t.h) / 2);
    draw_img(&mut img.px, size, size, &t, x, y, 1.0);
    img
}

// ---------------------------------------------------------------- dock
struct Item { target: String, args: String, icon: Img, label: Img, scale: f32, pulse: f32 }

struct Dock {
    hwnd: HWND,
    items: Vec<Item>,
    s: f32, dpi: u32,
    cell: i32, pad: i32, margin: i32, pill_h: i32, label_h: i32, icon: i32,
    w: i32, h: i32,
    bg: Vec<u32>,
    mon: RECT, work: RECT,
    shown: bool, visible: bool, t: f32,
    hover: Option<usize>, dwell: u32, away: u32, hide_in: u32,
    menu_open: bool, cfg_time: Option<SystemTime>, fast: bool,
    mem_dc: HDC, bmp: isize, old_bmp: isize, bits: *mut u32, bw: i32, bh: i32,
}

fn cfg_path() -> String { expand("%LOCALAPPDATA%\\CuteOS\\dock.txt") }   // per-user: the dock runs as the normal user

fn default_cfg() -> String {
    let mut out = String::from(
        "# CuteOS dock - one app per line:\r\n\
         #   Name | program, link or ms-settings: page | arguments | icon file (optional, ,index allowed)\r\n\
         # %VARIABLES% work. Open the dock: rest the mouse on the top edge (middle) or press Ctrl+Alt+Space.\r\n\
         # Right-click the dock > Reload after saving this file.\r\n\r\n",
    );
    let cands: [(&str, &[&str], &str, &str); 11] = [
        ("File Explorer", &["%SystemRoot%\\explorer.exe"], "", ""),
        ("Settings", &["ms-settings:"], "", ""),
        ("Browser", &["%ProgramFiles%\\Google\\Chrome\\Application\\chrome.exe", "%ProgramFiles%\\BraveSoftware\\Brave-Browser\\Application\\brave.exe",
                      "%ProgramFiles%\\Mozilla Firefox\\firefox.exe", "%LOCALAPPDATA%\\Programs\\Opera GX\\opera.exe",
                      "%ProgramFiles(x86)%\\Microsoft\\Edge\\Application\\msedge.exe"], "", ""),
        ("Discord", &["%LOCALAPPDATA%\\Discord\\Update.exe"], "--processStart Discord.exe", "%LOCALAPPDATA%\\Discord\\app.ico"),
        ("Spotify", &["%APPDATA%\\Spotify\\Spotify.exe"], "", ""),
        ("Epic Games", &["%ProgramFiles(x86)%\\Epic Games\\Launcher\\Portal\\Binaries\\Win64\\EpicGamesLauncher.exe", "%ProgramFiles%\\Epic Games\\Launcher\\Portal\\Binaries\\Win64\\EpicGamesLauncher.exe"], "", ""),
        ("Riot Client", &["%SystemDrive%\\Riot Games\\Riot Client\\RiotClientServices.exe"], "", ""),
        ("Steam", &["%ProgramFiles(x86)%\\Steam\\steam.exe"], "", ""),
        ("Prism Launcher", &["%LOCALAPPDATA%\\Programs\\PrismLauncher\\prismlauncher.exe"], "", ""),
        ("Task Manager", &["%SystemRoot%\\System32\\Taskmgr.exe"], "", ""),
        ("Notepad", &["%SystemRoot%\\System32\\notepad.exe"], "", ""),
    ];
    for (name, targets, args, icon) in cands.iter() {
        let hit = targets.iter().find(|t| t.ends_with(':') || std::path::Path::new(&expand(t)).exists());
        if let Some(t) = hit {
            let name = if *name == "Browser" { browser_name(t) } else { name.to_string() };
            out.push_str(&format!("{} | {} | {} | {}\r\n", name, t, args, icon));
        }
    }
    out
}
fn browser_name(t: &str) -> String {
    let l = t.to_lowercase();
    (if l.contains("chrome") { "Chrome" } else if l.contains("brave") { "Brave" } else if l.contains("firefox") { "Firefox" } else if l.contains("opera") { "Opera GX" } else { "Edge" }).to_string()
}

fn read_cfg() -> Vec<(String, String, String, String)> {
    let p = cfg_path();
    if !std::path::Path::new(&p).exists() {
        let _ = std::fs::create_dir_all(expand("%LOCALAPPDATA%\\CuteOS"));
        let old = expand("%ProgramData%\\PUPPYOS\\dock.txt");   // CuteOS 3.40.40 kept it here
        if std::fs::copy(&old, &p).is_err() { let _ = std::fs::write(&p, default_cfg()); }
    }
    let text = std::fs::read(&p).map(|b| String::from_utf8_lossy(&b).into_owned()).unwrap_or_default();
    let mut v = Vec::new();
    for line in text.lines() {
        let line = line.trim().trim_start_matches('\u{feff}');
        if line.is_empty() || line.starts_with('#') { continue; }
        let parts: Vec<String> = line.split('|').map(|x| x.trim().to_string()).collect();
        if parts.len() < 2 || parts[0].is_empty() || parts[1].is_empty() { continue; }
        v.push((parts[0].clone(), parts[1].clone(), parts.get(2).cloned().unwrap_or_default(), parts.get(3).cloned().unwrap_or_default()));
        if v.len() >= 16 { break; }
    }
    v
}

fn cfg_mtime() -> Option<SystemTime> { std::fs::metadata(cfg_path()).and_then(|m| m.modified()).ok() }

fn ease(t: f32) -> f32 { 1.0 - (1.0 - t).powi(3) }

impl Dock {
    unsafe fn layout(&mut self, mon: isize) {
        let mut mi = MONITORINFO { cbSize: std::mem::size_of::<MONITORINFO>() as u32, rcMonitor: RECT::default(), rcWork: RECT::default(), dwFlags: 0 };
        GetMonitorInfoW(mon, &mut mi);
        let (mut dx, mut dy) = (96u32, 96u32);
        if GetDpiForMonitor(mon, 0, &mut dx, &mut dy) != 0 { dx = 96; }
        let mtime = cfg_mtime();
        let same = dx == self.dpi && mtime == self.cfg_time && !self.items.is_empty() && mi.rcMonitor.left == self.mon.left && mi.rcMonitor.top == self.mon.top;
        self.mon = mi.rcMonitor;
        self.work = mi.rcWork;
        if same { return; }
        self.dpi = dx;
        self.s = dx as f32 / 96.0;
        let s = self.s;
        self.cell = (64.0 * s).round() as i32;
        self.pad = (12.0 * s).round() as i32;
        self.margin = (16.0 * s).round() as i32;
        self.pill_h = self.cell + 2 * self.pad;
        self.label_h = (34.0 * s).round() as i32;
        self.icon = (44.0 * s).round() as i32;
        let ext = (self.icon as f32 * 1.32).round() as i32;
        let cfg = read_cfg();
        self.cfg_time = cfg_mtime();
        self.items = cfg.into_iter().map(|(name, target, args, icon)| {
            let (file, idx) = if !icon.is_empty() {
                match icon.rsplit_once(',') { Some((f, i)) if i.trim().parse::<i32>().is_ok() => (expand(f.trim()), i.trim().parse().unwrap_or(0)), _ => (expand(&icon), 0) }
            } else { (expand(&target), 0) };
            let img = load_icon(&file, idx, ext).unwrap_or_else(|| letter_icon(&name, ext));
            let short: String = if name.chars().count() > 24 { name.chars().take(23).collect::<String>() + "…" } else { name.clone() };
            let label = text_img(&short, (13.0 * s).round() as i32, 600);
            Item { target, args, icon: img, label, scale: 1.0, pulse: 0.0 }
        }).collect();
        if self.items.is_empty() {
            let label = text_img("Right-click > Edit dock apps", (13.0 * s).round() as i32, 600);
            self.items.push(Item { target: String::new(), args: String::new(), icon: letter_icon("+", ext), label, scale: 1.0, pulse: 0.0 });
        }
        self.w = self.items.len() as i32 * self.cell + 2 * self.pad + 2 * self.margin;
        self.h = self.margin + self.pill_h + self.label_h + self.margin / 2;
        self.build_bg();
        if self.bw != self.w || self.bh != self.h {
            if self.bmp != 0 { SelectObject(self.mem_dc, self.old_bmp); DeleteObject(self.bmp); }
            let (bm, bits) = dib(self.mem_dc, self.w, self.h);
            self.bmp = bm;
            self.bits = bits;
            self.old_bmp = SelectObject(self.mem_dc, bm);
            self.bw = self.w;
            self.bh = self.h;
        }
    }

    fn build_bg(&mut self) {
        let (w, h, s) = (self.w, self.h, self.s);
        let m = self.margin as f32;
        let (pw, ph) = (w as f32 - 2.0 * m, self.pill_h as f32);
        let (cx, cy, hx, hy) = (w as f32 / 2.0, m + ph / 2.0, pw / 2.0, ph / 2.0);
        let r = (26.0 * s).min(ph / 2.0);
        let bwid = 2.0 * s;
        self.bg = vec![0; (w * h) as usize];
        for py in 0..h {
            for px in 0..w {
                let (x, y) = (px as f32 + 0.5, py as f32 + 0.5);
                let ds = sd_rrect(x, y - 3.0 * s, cx, cy, hx, hy, r);
                let sh_a = 0.20 * (1.0 - smooth(-2.0 * s, m * 0.9, ds));
                let mut out = pm([90.0, 40.0, 140.0], sh_a);
                let d = sd_rrect(x, y, cx, cy, hx, hy, r);
                let cov = (0.5 - d).clamp(0.0, 1.0);
                if cov > 0.0 {
                    let wb = (d + bwid + 0.5).clamp(0.0, 1.0);
                    let grad = lerp3(PINK, VIOLET, ((x - (cx - hx)) / pw).clamp(0.0, 1.0));
                    let fill = lerp3([255.0, 255.0, 255.0], [246.0, 236.0, 255.0], ((y - (cy - hy)) / ph).clamp(0.0, 1.0));
                    let col = lerp3(fill, grad, wb);
                    out = over(out, pm(col, (0.88 + 0.12 * wb) * cov));
                }
                self.bg[(py * w + px) as usize] = out;
            }
        }
    }

    fn item_center(&self, i: usize) -> (f32, f32) {
        ((self.margin + self.pad) as f32 + (i as f32 + 0.5) * self.cell as f32, (self.margin + self.pad) as f32 + self.cell as f32 / 2.0)
    }

    fn pos(&self) -> (i32, i32) {
        let x = (self.mon.left + self.mon.right) / 2 - self.w / 2;
        let shown = self.work.top + (6.0 * self.s) as i32 - self.margin;
        let hidden = self.mon.top - self.h;
        (x, hidden + ((shown - hidden) as f32 * ease(self.t)).round() as i32)
    }

    fn compose(&self) -> Vec<u32> {
        let (w, h) = (self.w, self.h);
        let mut f = self.bg.clone();
        for i in 0..self.items.len() {
            let (cx, cy) = self.item_center(i);
            let it = &self.items[i];
            let size = self.icon as f32 * (it.scale + 0.12 * (it.pulse * std::f32::consts::PI).sin());
            draw_scaled(&mut f, w, h, &it.icon, cx, cy, size);
        }
        if let Some(i) = self.hover {
            let (cx, _) = self.item_center(i);
            let s = self.s;
            let dot_y = (self.margin + self.pill_h) as f32 - 7.0 * s;
            fill_rrect(&mut f, w, h, cx - 3.0 * s, dot_y, 6.0 * s, 4.0 * s, 2.0 * s, VIOLET, 0.9);
            let lb = &self.items[i].label;
            let (bw, bh) = (lb.w as f32 + 18.0 * s, lb.h as f32 + 8.0 * s);
            let bx = (cx - bw / 2.0).clamp(2.0, w as f32 - bw - 2.0);
            let by = (self.margin + self.pill_h) as f32 + 6.0 * s;
            fill_rrect(&mut f, w, h, bx, by, bw, bh, bh / 2.0, VIOLET, 0.95);
            draw_img(&mut f, w, h, lb, (bx + 9.0 * s).round() as i32, (by + 4.0 * s).round() as i32, 1.0);
        }
        f
    }

    /// --snapshot FILE.bmp: the open dock (2nd app hovered) on a light and a dark backdrop - used by CI.
    fn snapshot(&mut self, path: &str) {
        self.t = 1.0;
        self.hover = if self.items.len() > 1 { Some(1) } else { Some(0) };
        if let Some(i) = self.hover { self.items[i].scale = 1.24; }
        let f = self.compose();
        let (w, h) = (self.w, self.h);
        let rows = 2 * h;
        let stride = ((w * 3 + 3) / 4 * 4) as usize;
        let mut out = Vec::with_capacity(54 + stride * rows as usize);
        let size = 54 + stride * rows as usize;
        out.extend_from_slice(b"BM");
        out.extend_from_slice(&(size as u32).to_le_bytes());
        out.extend_from_slice(&[0, 0, 0, 0]);
        out.extend_from_slice(&54u32.to_le_bytes());
        out.extend_from_slice(&40u32.to_le_bytes());
        out.extend_from_slice(&w.to_le_bytes());
        out.extend_from_slice(&rows.to_le_bytes());
        out.extend_from_slice(&1u16.to_le_bytes());
        out.extend_from_slice(&24u16.to_le_bytes());
        out.extend_from_slice(&[0u8; 24]);
        for r in (0..rows).rev() {   // bottom-up
            let (y, back) = if r < h { (r, 0xFFF4_F1F8u32) } else { (r - h, 0xFF1E_1B26u32) };
            for x in 0..w {
                let p = over(back, f[(y * w + x) as usize]);
                out.extend_from_slice(&[(p & 255) as u8, ((p >> 8) & 255) as u8, ((p >> 16) & 255) as u8]);
            }
            for _ in 0..(stride - (w * 3) as usize) { out.push(0); }
        }
        let _ = std::fs::write(path, out);
    }

    unsafe fn render(&mut self) {
        if self.bits.is_null() { return; }
        let (w, h) = (self.w, self.h);
        let f = self.compose();
        std::ptr::copy_nonoverlapping(f.as_ptr(), self.bits, f.len());
        let (x, y) = self.pos();
        let (pt, sz, src) = (POINT { x, y }, SIZE { cx: w, cy: h }, POINT::default());
        let bf = BLENDFUNCTION { BlendOp: 0, BlendFlags: 0, SourceConstantAlpha: (255.0 * ease(self.t)).round() as u8, AlphaFormat: 1 };
        let screen = GetDC(0);
        UpdateLayeredWindow(self.hwnd, screen, &pt, &sz, self.mem_dc, &src, 0, &bf, 2);
        ReleaseDC(0, screen);
    }

    unsafe fn timer(&mut self, ms: u32) {
        let fast = ms == TICK_FAST;
        if fast != self.fast { SetTimer(self.hwnd, 1, ms, std::ptr::null()); self.fast = fast; }
    }

    unsafe fn show(&mut self, mon: isize) {
        if self.shown { return; }
        self.layout(mon);
        self.shown = true;
        self.away = 0;
        self.hide_in = 0;
        if !self.visible {
            self.t = 0.0;
            self.render();
            ShowWindow(self.hwnd, 4);   // SW_SHOWNOACTIVATE
            self.visible = true;
        }
        self.timer(TICK_FAST);
    }

    unsafe fn hide(&mut self) { self.shown = false; self.hover = None; }

    unsafe fn hover_at(&self, pt: POINT) -> (Option<usize>, bool) {
        let (x, y) = self.pos();
        let (rx, ry) = (pt.x - x, pt.y - y);
        let tol = (10.0 * self.s) as i32;
        let near = rx >= self.margin - tol && rx < self.w - self.margin + tol && ry >= 0 && ry < self.margin + self.pill_h + tol;
        let lx = rx - self.margin - self.pad;
        let inside = ry >= self.margin && ry < self.margin + self.pill_h && lx >= 0 && lx < self.items.len() as i32 * self.cell;
        (if inside { Some((lx / self.cell) as usize) } else { None }, near)
    }

    unsafe fn tick(&mut self) {
        let mut pt = POINT::default();
        GetCursorPos(&mut pt);
        if !self.shown && !self.visible {
            // hidden: watch the top edge (middle third of the screen the mouse is on)
            if GetAsyncKeyState(0x01) as u16 & 0x8000 != 0 || GetAsyncKeyState(0x02) as u16 & 0x8000 != 0 { self.dwell = 0; return; }
            let mon = MonitorFromPoint(pt, 2);
            let mut mi = MONITORINFO { cbSize: std::mem::size_of::<MONITORINFO>() as u32, rcMonitor: RECT::default(), rcWork: RECT::default(), dwFlags: 0 };
            GetMonitorInfoW(mon, &mut mi);
            let r = mi.rcMonitor;
            let mid = (r.left + r.right) / 2;
            let half = (r.right - r.left) / 6;
            if pt.y <= r.top && (pt.x - mid).abs() <= half { self.dwell += 1; } else { self.dwell = 0; }
            if self.dwell * TICK_IDLE >= 240 {
                self.dwell = 0;
                if !fullscreen_busy() { self.show(mon); }
            }
            return;
        }
        let mut changed = false;
        let target = if self.shown { 1.0 } else { 0.0 };
        if self.t != target {
            let step = TICK_FAST as f32 / if self.shown { 190.0 } else { 140.0 };
            self.t = if self.shown { (self.t + step).min(1.0) } else { (self.t - step).max(0.0) };
            changed = true;
        }
        if !self.shown && self.t <= 0.0 {
            ShowWindow(self.hwnd, 0);
            self.visible = false;
            self.timer(TICK_IDLE);
            return;
        }
        let (hov, near) = if self.shown { self.hover_at(pt) } else { (None, true) };
        if hov != self.hover { self.hover = hov; changed = true; }
        if self.shown && !self.menu_open {
            if near { self.away = 0; } else { self.away += 1; }
            if self.away * TICK_FAST >= 450 { self.hide(); changed = true; }
        }
        if self.hide_in > 0 { self.hide_in -= 1; if self.hide_in == 0 { self.hide(); changed = true; } }
        for i in 0..self.items.len() {
            let tgt = match self.hover { Some(h) if h == i => 1.24, Some(h) if (h as i32 - i as i32).abs() == 1 => 1.07, _ => 1.0 };
            let it = &mut self.items[i];
            if (it.scale - tgt).abs() > 0.002 { it.scale += (tgt - it.scale) * 0.28; changed = true; } else { it.scale = tgt; }
            if it.pulse > 0.0 { it.pulse = (it.pulse - TICK_FAST as f32 / 320.0).max(0.0); changed = true; }
        }
        if changed { self.render(); }
    }
}

/// Fullscreen game / video / presentation in front? Then the dock stays away.
unsafe fn fullscreen_busy() -> bool {
    let mut st = 0i32;
    if SHQueryUserNotificationState(&mut st) == 0 && (st == 2 || st == 3 || st == 4) { return true; }
    let fg = GetForegroundWindow();
    if fg == 0 { return false; }
    let mut cls = [0u16; 64];
    let n = GetClassNameW(fg, cls.as_mut_ptr(), 64).max(0) as usize;
    let c = String::from_utf16_lossy(&cls[..n]);
    if c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" { return false; }
    if GetWindowLongPtrW(fg, -16) & 0x00C0_0000 == 0x00C0_0000 { return false; }   // has a title bar
    let mut wr = RECT::default();
    GetWindowRect(fg, &mut wr);
    let mut mi = MONITORINFO { cbSize: std::mem::size_of::<MONITORINFO>() as u32, rcMonitor: RECT::default(), rcWork: RECT::default(), dwFlags: 0 };
    GetMonitorInfoW(MonitorFromWindow(fg, 2), &mut mi);
    let m = mi.rcMonitor;
    wr.left <= m.left && wr.top <= m.top && wr.right >= m.right && wr.bottom >= m.bottom
}

thread_local! { static DOCK: RefCell<Option<Dock>> = const { RefCell::new(None) }; }

fn with<R>(f: impl FnOnce(&mut Dock) -> R) -> Option<R> {
    DOCK.with(|d| match d.try_borrow_mut() { Ok(mut g) => g.as_mut().map(f), Err(_) => None })
}

unsafe fn launch(hwnd: HWND, target: &str, args: &str) {
    let (t, a) = (wide(&expand(target)), wide(&expand(args)));
    let op = wide("open");
    ShellExecuteW(hwnd, op.as_ptr(), t.as_ptr(), if args.is_empty() { std::ptr::null() } else { a.as_ptr() }, std::ptr::null(), 1);
}

unsafe fn edit_cfg(hwnd: HWND) {
    let _ = read_cfg();   // make sure it exists
    launch(hwnd, "%SystemRoot%\\System32\\notepad.exe", &format!("\"{}\"", cfg_path()));
}

unsafe extern "system" fn wndproc(h: HWND, m: u32, w: usize, l: isize) -> isize {
    match m {
        WM_TIMER => { with(|d| d.tick()); 0 }
        WM_HOTKEY => {
            with(|d| {
                if d.shown { d.hide(); return; }
                let mut pt = POINT::default();
                GetCursorPos(&mut pt);
                if !fullscreen_busy() { d.show(MonitorFromPoint(pt, 2)); }
            });
            0
        }
        WM_MOUSEACTIVATE => 3,   // MA_NOACTIVATE
        WM_SETCURSOR => {
            let hand = with(|d| d.hover.is_some()).unwrap_or(false);
            SetCursor(LoadCursorW(0, (if hand { 32649 } else { 32512 }) as *const u16));
            1
        }
        WM_LBUTTONUP => {
            let job = with(|d| {
                let i = d.hover?;
                d.items[i].pulse = 1.0;
                d.hide_in = 18;
                Some((d.items[i].target.clone(), d.items[i].args.clone()))
            }).flatten();
            match job {
                Some((t, _)) if t.is_empty() => edit_cfg(h),
                Some((t, a)) => launch(h, &t, &a),
                None => {}
            }
            0
        }
        WM_RBUTTONUP => {
            with(|d| d.menu_open = true);
            let menu = CreatePopupMenu();
            for (id, text) in [(1usize, "Edit dock apps..."), (2, "Reload"), (0, ""), (3, "Close dock")] {
                let t = wide(text);
                AppendMenuW(menu, if id == 0 { 0x800 } else { 0 }, id, if id == 0 { std::ptr::null() } else { t.as_ptr() });
            }
            let mut pt = POINT::default();
            GetCursorPos(&mut pt);
            SetForegroundWindow(h);
            let cmd = TrackPopupMenu(menu, 0x100 | 0x2, pt.x, pt.y, 0, h, std::ptr::null());
            DestroyMenu(menu);
            with(|d| { d.menu_open = false; d.away = 0; });
            match cmd {
                1 => { with(|d| d.hide()); edit_cfg(h); }
                2 => { with(|d| { d.cfg_time = None; d.items.clear(); let mon = MonitorFromWindow(d.hwnd, 2); d.shown = false; d.layout(mon); d.shown = true; d.render(); }); }
                3 => { PostMessageW(h, WM_CLOSE, 0, 0); }
                _ => {}
            }
            0
        }
        WM_DESTROY => { PostQuitMessage(0); 0 }
        _ => DefWindowProcW(h, m, w, l),
    }
}

fn main() {
    unsafe {
        let args: Vec<String> = std::env::args().skip(1).map(|a| a.to_lowercase()).collect();
        let cls = wide("CuteOSDock");
        if args.iter().any(|a| a == "--quit") {
            let h = FindWindowW(cls.as_ptr(), std::ptr::null());
            if h != 0 { PostMessageW(h, WM_CLOSE, 0, 0); }
            return;
        }
        let snap = std::env::args().skip_while(|a| a.to_lowercase() != "--snapshot").nth(1);
        let name = wide("Local\\CuteOSDock");
        SetProcessDpiAwarenessContext(-4);                    // per-monitor v2
        if snap.is_none() {
            let mtx = CreateMutexW(std::ptr::null(), 0, name.as_ptr());
            if mtx == 0 || GetLastError() == 183 { return; }   // already running
        }
        SetPriorityClass(GetCurrentProcess(), 0x4000);        // below normal: never competes with a game
        let inst = GetModuleHandleW(std::ptr::null());
        let wc = WNDCLASSEXW {
            cbSize: std::mem::size_of::<WNDCLASSEXW>() as u32, style: 0, lpfnWndProc: wndproc, cbClsExtra: 0, cbWndExtra: 0,
            hInstance: inst, hIcon: 0, hCursor: LoadCursorW(0, 32512 as *const u16), hbrBackground: 0,
            lpszMenuName: std::ptr::null(), lpszClassName: cls.as_ptr(), hIconSm: 0,
        };
        RegisterClassExW(&wc);
        let title = wide("CuteOS dock");
        // WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE, WS_POPUP
        let hwnd = CreateWindowExW(0x0008_0000 | 0x80 | 0x8 | 0x0800_0000, cls.as_ptr(), title.as_ptr(), 0x8000_0000, 0, 0, 1, 1, 0, 0, inst, std::ptr::null_mut());
        if hwnd == 0 { return; }
        let mut d = Dock {
            hwnd, items: Vec::new(), s: 1.0, dpi: 0, cell: 64, pad: 12, margin: 16, pill_h: 88, label_h: 34, icon: 44, w: 1, h: 1,
            bg: Vec::new(), mon: RECT::default(), work: RECT::default(), shown: false, visible: false, t: 0.0,
            hover: None, dwell: 0, away: 0, hide_in: 0, menu_open: false, cfg_time: None, fast: true,
            mem_dc: CreateCompatibleDC(0), bmp: 0, old_bmp: 0, bits: std::ptr::null_mut(), bw: 0, bh: 0,
        };
        let mut pt = POINT::default();
        GetCursorPos(&mut pt);
        d.layout(MonitorFromPoint(pt, 1));
        if let Some(p) = snap { d.snapshot(&p); return; }
        d.timer(TICK_IDLE);
        RegisterHotKey(hwnd, 1, 0x0001 | 0x0002 | 0x4000, 0x20);   // Ctrl+Alt+Space, no repeat
        let start_shown = args.iter().any(|a| a == "--show");
        DOCK.with(|c| *c.borrow_mut() = Some(d));
        if start_shown { with(|d| d.show(MonitorFromPoint(pt, 1))); }
        let mut msg: MSG = std::mem::zeroed();
        while GetMessageW(&mut msg, 0, 0, 0) > 0 {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }
}
