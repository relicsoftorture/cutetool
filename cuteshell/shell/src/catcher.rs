// Taskbar Start button -> CuteShell Start.
// Finds the Start button through UI Automation (AutomationId "StartButton", the same data screen readers use)
// and keeps an almost-invisible, non-activating window exactly over it. Clicks land on that window instead of
// Explorer's button, so Windows' Start (or its "Critical Error" when Start was removed) never opens.
// No hooks, nothing injected: if CuteShell Start is off or a fullscreen app runs, the window just hides.
use crate::gfx::{fill_rrect, pm, rgb, dib, over};
use crate::win::*;
use std::ffi::c_void;

const CLSID_CUIAUTOMATION: GUID = GUID { d1: 0xff48dba4, d2: 0x60ef, d3: 0x4201, d4: [0xaa, 0x87, 0x54, 0x10, 0x3e, 0xef, 0x59, 0x4e] };
const IID_IUIAUTOMATION: GUID = GUID { d1: 0x30cbe57d, d2: 0xd9d0, d3: 0x452a, d4: [0xab, 0x13, 0x7a, 0xc5, 0xac, 0x48, 0x25, 0xee] };
const UIA_AUTOMATIONID: i32 = 30011;

unsafe fn slot<T: Copy>(p: *mut c_void, i: usize) -> T { let vt = *(p as *const *const usize); std::mem::transmute_copy(&*vt.add(i)) }
unsafe fn release(p: *mut c_void) { if !p.is_null() { let f: unsafe extern "system" fn(*mut c_void) -> u32 = slot(p, 2); f(p); } }

// Flat five-petal blossom. Radial notches and a single ivory centre stay legible at 24px.
fn red_blossom(f: &mut [u32], w: i32, h: i32) {
    let scale = w.min(h) as f32 * 0.34;
    for y in 0..h { for x in 0..w {
        let mut petal = 0u32;
        let mut center = 0u32;
        for sy in 0..4 { for sx in 0..4 {
            let u = (x as f32 + (sx as f32+0.5)/4.0 - w as f32/2.0)/scale;
            let v = (y as f32 + (sy as f32+0.5)/4.0 - h as f32/2.0)/scale;
            let d = u.hypot(v);
            if d <= 0.19 { center+=1; continue; }
            if d>1.0 { continue; }
            let a = (u.atan2(-v)*5.0).cos().acos()/5.0;
            let across = d*a.sin();
            let along = d*a.cos();
            if across < 0.052 + 0.96*along*(1.0-along) + 0.09*along
                && along < 0.83 + 1.24*across { petal+=1; }
        }}
        let i=(y*w+x) as usize;
        let total=petal+center;
        if total>0 {
            let t=center as f32/total as f32;
            f[i]=over(f[i],pm([255.0,98.0+143.0*t,91.0+126.0*t],total as f32/16.0));
        }
    }}
}

pub struct Catcher {
    pub hwnd: HWND,
    uia: *mut c_void,
    cond: *mut c_void,
    root: *mut c_void,
    root_for: HWND,
    pub rect: RECT,
    pub shown: bool,
    pub hover: bool,
    covered_since: Option<std::time::Instant>,
    anchor: Option<(HWND, RECT, std::time::Instant)>,
    logged: bool,
    state: String,
    mem_dc: HDC, bmp: isize, old: isize, bits: *mut u32, bw: i32, bh: i32,
}

impl Catcher {
    pub unsafe fn new(hwnd: HWND) -> Catcher {
        let mut uia: *mut c_void = std::ptr::null_mut();
        let hr = CoCreateInstance(&CLSID_CUIAUTOMATION, std::ptr::null_mut(), 1, &IID_IUIAUTOMATION, &mut uia);
        if hr != 0 { log(&format!("Start button: UI Automation unavailable (0x{:08X})", hr as u32)); uia = std::ptr::null_mut(); }
        let mut cond: *mut c_void = std::ptr::null_mut();
        if !uia.is_null() {
            let id = wide("StartButton");
            let b = SysAllocString(id.as_ptr());
            let v = VARIANT { vt: 8, r1: 0, r2: 0, r3: 0, val: b as usize, extra: 0 };
            // IUIAutomation::CreatePropertyCondition (slot 23)
            let f: unsafe extern "system" fn(*mut c_void, i32, VARIANT, *mut *mut c_void) -> i32 = slot(uia, 23);
            if f(uia, UIA_AUTOMATIONID, v, &mut cond) != 0 { cond = std::ptr::null_mut(); }
            SysFreeString(b);
        }
        Catcher { hwnd, uia, cond, root: std::ptr::null_mut(), root_for: 0, rect: RECT::default(), shown: false, hover: false, covered_since: None, anchor: None, logged: false, state: String::new(),
                  mem_dc: CreateCompatibleDC(0), bmp: 0, old: 0, bits: std::ptr::null_mut(), bw: 0, bh: 0 }
    }

    pub unsafe fn root_reset(&mut self) {
        self.hide();
        release(self.root);
        self.root = std::ptr::null_mut();
        self.root_for = 0;
        self.logged = false;
    }

    /// Screen rectangle of the taskbar's Start button (physical pixels), if it is on screen.
    pub unsafe fn find(&mut self) -> Option<RECT> {
        if self.uia.is_null() || self.cond.is_null() { return None; }
        let tb = taskbar();
        if tb == 0 { return None; }
        if self.root_for != tb || self.root.is_null() {
            release(self.root);
            self.root = std::ptr::null_mut();
            // IUIAutomation::ElementFromHandle (slot 6)
            let f: unsafe extern "system" fn(*mut c_void, HWND, *mut *mut c_void) -> i32 = slot(self.uia, 6);
            let hr = f(self.uia, tb, &mut self.root);
            if hr != 0 || self.root.is_null() { log(&format!("Start button: ElementFromHandle 0x{:08X}", hr as u32)); self.root = std::ptr::null_mut(); return None; }
            self.root_for = tb;
        }
        let mut el: *mut c_void = std::ptr::null_mut();
        // IUIAutomationElement::FindFirst (slot 5), TreeScope_Descendants = 4
        let ff: unsafe extern "system" fn(*mut c_void, i32, *mut c_void, *mut *mut c_void) -> i32 = slot(self.root, 5);
        let hr = ff(self.root, 4, self.cond, &mut el);
        if hr != 0 || el.is_null() { if !self.logged { log(&format!("Start button: not found (FindFirst 0x{:08X})", hr as u32)); self.logged = true; } self.root_for = 0; return None; }
        let mut r = RECT::default();
        // IUIAutomationElement::get_CurrentBoundingRectangle (slot 43)
        let gb: unsafe extern "system" fn(*mut c_void, *mut RECT) -> i32 = slot(el, 43);
        let hr = gb(el, &mut r);
        let ok = hr == 0;
        if !self.logged { log(&format!("Start button at {},{} - {},{} (0x{:08X})", r.left, r.top, r.right, r.bottom, hr as u32)); self.logged = true; }
        release(el);
        if ok && r.right > r.left && r.bottom > r.top { Some(r) } else { self.root_for = 0; None }
    }

    unsafe fn render(&mut self) -> bool {
        let (w, h) = (self.rect.right - self.rect.left, self.rect.bottom - self.rect.top);
        if w <= 0 || h <= 0 { return false; }
        if self.bw != w || self.bh != h {
            if self.bmp != 0 { SelectObject(self.mem_dc, self.old); DeleteObject(self.bmp); }
            let (bm, bits) = dib(self.mem_dc, w, h);
            self.bmp = bm; self.bits = bits; self.old = SelectObject(self.mem_dc, bm);
            self.bw = w; self.bh = h;
        }
        if self.bits.is_null() { return false; }
        // alpha 1/255 everywhere: invisible, but it still receives the mouse; a soft highlight on hover
        let mut f = vec![0x0100_0000u32; (w * h) as usize];
        let size = w.min(h) as f32;
        fill_rrect(&mut f, w, h, 0.0, 0.0, w as f32, h as f32, size * 0.22, rgb(0x160F11), 1.0);
        red_blossom(&mut f, w, h);
        if self.hover {
            let m = (h as f32 * 0.08).max(2.0);
            fill_rrect(&mut f, w, h, m, m, w as f32 - 2.0 * m, h as f32 - 2.0 * m, (h as f32) * 0.18, rgb(0xFFFFFF), 0.10);
            for p in f.iter_mut() { if *p >> 24 == 0 { *p = pm([0.0, 0.0, 0.0], 1.0 / 255.0); } }
        }
        std::ptr::copy_nonoverlapping(f.as_ptr(), self.bits, f.len());
        let (pt, sz, src) = (POINT { x: self.rect.left, y: self.rect.top }, SIZE { cx: w, cy: h }, POINT::default());
        let bf = BLENDFUNCTION { BlendOp: 0, BlendFlags: 0, SourceConstantAlpha: 255, AlphaFormat: 1 };
        let screen = GetDC(0);
        let painted = UpdateLayeredWindow(self.hwnd, screen, &pt, &sz, self.mem_dc, &src, 0, &bf, 2);
        ReleaseDC(0, screen);
        painted != 0
    }

    pub unsafe fn hide(&mut self) { self.anchor = None; self.hover = false; if self.shown { ShowWindow(self.hwnd, 0); self.shown = false; } }

    /// Called every couple of seconds (and after Explorer restarts): follow the Start button.
    fn note(&mut self, st: String) { if st != self.state { log(&format!("Start button catcher: {}", st)); self.state = st; } }

    pub unsafe fn update(&mut self, wanted: bool) {
        let tb = taskbar();
        let fs = taskbar_covered();
        // A transition window can briefly fill the monitor during launch or close.
        if !fs { self.covered_since = None; }
        if wanted && self.shown && tb != 0 && IsWindowVisible(tb) != 0 && fs {
            let since = self.covered_since.get_or_insert_with(std::time::Instant::now);
            if since.elapsed().as_millis() < 90 { return; }
        }
        if !wanted || tb == 0 || IsWindowVisible(tb) == 0 || fs {
            self.note(format!("idle (wanted={} taskbar={} visible={} fullscreen={})", wanted, tb != 0, tb != 0 && IsWindowVisible(tb) != 0, fs));
            self.hide(); return;
        }
        let mut bar = RECT::default();
        if GetWindowRect(tb, &mut bar) == 0 { self.hide(); return; }
        let found = self.find().filter(|r| r.left >= bar.left && r.top >= bar.top && r.right <= bar.right && r.bottom <= bar.bottom);
        if found.is_some() {
            self.anchor = Some((tb, bar, std::time::Instant::now()));
        } else if let Some((id, old, since)) = self.anchor {
            // Explorer may temporarily drop the UIA element during hover/layout.
            // Never reuse bounds on another taskbar or after a geometry change.
            if self.shown && id == tb && old.left == bar.left && old.top == bar.top
                && old.right == bar.right && old.bottom == bar.bottom && since.elapsed().as_millis() < 2200 {
                self.raise();
                self.note("temporary UIA miss, holding verified bounds".into());
                return;
            }
        }
        match found {
            Some(r) => {
                let moved = r.left != self.rect.left || r.top != self.rect.top || r.right != self.rect.right || r.bottom != self.rect.bottom;
                self.rect = r;
                if (moved || !self.shown) && !self.render() { self.hide(); self.note("Start render failed".into()); return; }
                // stay above the taskbar (both are topmost; re-assert order), never take focus
                let ok = SetWindowPos(self.hwnd, -1, r.left, r.top, r.right - r.left, r.bottom - r.top, 0x0010 | 0x0040);   // NOACTIVATE | SHOWWINDOW
                self.shown = ok != 0 && IsWindowVisible(self.hwnd) != 0;
                if !self.shown { self.note("Start placement failed, retrying".into()); return; }
                self.note(format!("over the Start button {},{} - {},{} (hwnd {} pos {} visible {})", r.left, r.top, r.right, r.bottom, self.hwnd, ok, IsWindowVisible(self.hwnd)));
            }
            None => { self.note("Start button not found".into()); self.hide() }
        }
    }

    /// Keep the cover above the taskbar (the taskbar re-raises itself when you click it or use it).
    pub unsafe fn raise(&self) {
        if self.shown { SetWindowPos(self.hwnd, -1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); }   // NOSIZE | NOMOVE | NOACTIVATE
    }

    pub unsafe fn set_hover(&mut self, on: bool) {
        if self.hover == on { return; }
        self.hover = on;
        if on {
            let mut t = TRACKMOUSEEVENT { cbSize: std::mem::size_of::<TRACKMOUSEEVENT>() as u32, dwFlags: 2, hwndTrack: self.hwnd, dwHoverTime: 0 };
            TrackMouseEvent(&mut t);
        }
        if !self.render() { self.note("Start hover render failed".into()); }
        self.raise();
    }
}
