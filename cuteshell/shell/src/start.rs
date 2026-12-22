// CuteShell Start menu - CuteTool's design (Orbit surfaces and orbital mark).
// Pinned apps, every app (shell:AppsFolder), type-to-search, power menu. Per-pixel-alpha layered window.
use crate::apps::{self, App};
use crate::cfg::Cfg;
use crate::files;
use crate::gfx::{self, *};
use crate::win::*;

// CuteTool Theme.*
pub const BG: u32 = 0x160F11;
pub const PANEL: u32 = 0x241719;
pub const PANEL_HI: u32 = 0x4B282B;
pub const ACCENT: u32 = 0xFF796D;
#[allow(dead_code)]
pub const ACCENT2: u32 = 0xF5C47E;
pub const TEXT: u32 = 0xFFF1D9;
pub const MUTED: u32 = 0xD6B6AA;
#[allow(dead_code)]
pub const LINE: u32 = 0x61373A;

const COLS: usize = 6;
const ROWS: usize = 3;

pub struct Start {
    pub hwnd: HWND,
    pub pinned: Vec<App>,
    pub all: Vec<App>,
    pub all_loaded: bool,
    pub file_results: Vec<App>,
    pub query: String,
    pub results: Vec<SearchResult>,
    file_generation: u64,
    pub sel: usize,
    pub hover: Option<Hit>,
    pub scroll: i32,
    pub target: Option<i32>,
    pub s: f32,
    pub w: i32, pub h: i32,
    pub x: i32, pub y: i32,
    pub shown: bool,
    pub t: f32,
    mem_dc: HDC, bmp: isize, old_bmp: isize, bits: *mut u32, bw: i32, bh: i32,
    cache: Option<(f32, Vec<u32>)>,
    labels: std::collections::HashMap<(String, i32, u32), Img>,
}

#[derive(Clone, Copy, PartialEq, Debug)]
pub enum SearchResult { App(usize), File(usize) }

#[derive(Clone, Copy, PartialEq, Debug)]
pub enum Hit { Pinned(usize), Result(usize), All(usize), Shutdown, Restart, Search }

pub fn sparkle(dst: &mut [u32], dw: i32, dh: i32, cx: f32, cy: f32, r: f32, c: [f32; 3], a: f32) {
    // Supersampled Orbit emblem
    for py in ((cy - r) as i32).max(0)..((cy + r) as i32 + 1).min(dh) {
        for px in ((cx - r) as i32).max(0)..((cx + r) as i32 + 1).min(dw) {
            let mut cov = 0.0; let mut gold = 0.0; let mut tone = 0.0;
            for sy in 0..3 { for sx in 0..3 {
                let x = ((px as f32 + (sx as f32 + 0.5) / 3.0) - cx) / r;
                let y = ((py as f32 + (sy as f32 + 0.5) / 3.0) - cy) / r;
                let angle=x.atan2(-y);
                let radius=0.76+0.20*(5.0*angle).cos();
                let d=x*x+y*y;
                let dist=d.sqrt();
                let petal=(5.0*angle).cos();
                let edge=radius+0.07-0.09*petal.max(0.0).powi(10);
                if dist <= edge {
                    cov+=1.0/9.0;
                    tone+=(0.56+0.49*dist+0.09*petal-0.1*y)/9.0;
                    if d<0.022 || (r>8.0 && ((dist<0.40 && petal>0.966) ||
                        ((dist-0.40).powi(2)+0.0128*(1.0-petal)<0.004))) { gold+=1.0/9.0; }
                }
            } }
            if cov > 0.0 { let i = (py * dw + px) as usize; let mut ink=c;
                for k in 0..3 { ink[k]=(c[k]*tone/cov).min(255.0)*(1.0-gold/cov)+rgb(ACCENT2)[k]*gold/cov; }
                dst[i] = over(dst[i], pm(ink, a * cov)); }
        }
    }
}

impl Start {
    pub unsafe fn new(hwnd: HWND, cfg: &Cfg) -> Start {
        let mut st = Start {
            hwnd, pinned: Vec::new(), all: Vec::new(), all_loaded: false, file_results: Vec::new(), query: String::new(), results: Vec::new(), file_generation: 0, sel: 0, hover: None,
            scroll: 0, target: None, s: 1.0, w: 1, h: 1, x: 0, y: 0, shown: false, t: 0.0,
            mem_dc: CreateCompatibleDC(0), bmp: 0, old_bmp: 0, bits: std::ptr::null_mut(), bw: 0, bh: 0, cache: None,
            labels: std::collections::HashMap::new(),
        };
        st.load_pinned(cfg);
        files::start_indexer();
        st
    }

    pub fn load_pinned(&mut self, cfg: &Cfg) {
        self.pinned = cfg.raw("start.pinned").split(';').filter_map(|e| {
            let p: Vec<&str> = e.split('|').map(|x| x.trim()).collect();
            if p.len() >= 2 && !p[0].is_empty() && !p[1].is_empty() { Some(App::new(p[0], p[1], p.get(2).copied().unwrap_or(""))) } else { None }
        }).take(COLS * ROWS).collect();
    }

    fn u(&self, v: f32) -> f32 { v * self.s }
    fn ui(&self, v: f32) -> i32 { (v * self.s).round() as i32 }

    unsafe fn layout(&mut self) {
        let tb = taskbar();
        let mon = if tb != 0 { MonitorFromWindow(tb, 1) } else { MonitorFromPoint(POINT::default(), 1) };
        let mut mi = MONITORINFO { cbSize: std::mem::size_of::<MONITORINFO>() as u32, rcMonitor: RECT::default(), rcWork: RECT::default(), dwFlags: 0 };
        GetMonitorInfoW(mon, &mut mi);
        let (mut dx, mut dy) = (96u32, 96u32);
        if GetDpiForMonitor(mon, 0, &mut dx, &mut dy) != 0 { dx = 96; }
        let s = dx as f32 / 96.0;
        if (s - self.s).abs() > 0.01 { self.labels.clear(); for a in self.pinned.iter_mut().chain(self.all.iter_mut()).chain(self.file_results.iter_mut()) { a.icon = None; a.icon_tried = false; } }
        self.s = s;
        self.w = self.ui(600.0);
        self.h = self.ui(664.0);
        let left_aligned = crate::reg::get_dword(HKCU, "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced", "TaskbarAl").unwrap_or(1) == 0;
        let wk = mi.rcWork;
        let m = self.ui(12.0);
        self.x = if left_aligned { wk.left + m } else { (wk.left + wk.right) / 2 - self.w / 2 };
        self.y = wk.bottom - self.h - m;
        if self.bw != self.w || self.bh != self.h {
            if self.bmp != 0 { SelectObject(self.mem_dc, self.old_bmp); DeleteObject(self.bmp); }
            let (bm, bits) = dib(self.mem_dc, self.w, self.h);
            self.bmp = bm; self.bits = bits; self.old_bmp = SelectObject(self.mem_dc, bm);
            self.bw = self.w; self.bh = self.h;
            self.cache = None;
        }
    }

    fn label(&mut self, text: &str, px: f32, weight: i32, color: u32) -> Img {
        let key = (text.to_string(), (px * 10.0) as i32 + weight * 1000, color);
        if let Some(i) = self.labels.get(&key) { return i.clone(); }
        let img = tint(&unsafe { text_img(text, self.ui(px), weight) }, rgb(color));
        if self.labels.len() > 600 { self.labels.clear(); }
        self.labels.insert(key, img.clone());
        img
    }

    fn fit(&mut self, text: &str, px: f32, weight: i32, color: u32, max_w: i32) -> Img {
        let mut t = text.to_string();
        let mut img = self.label(&t, px, weight, color);
        while img.w > max_w && t.chars().count() > 3 {
            let n = t.chars().count();
            t = t.chars().take(n - 2).collect::<String>() + "…";
            img = self.label(&t, px, weight, color);
        }
        img
    }

    fn background(&mut self) -> Vec<u32> {
        if let Some((s, b)) = &self.cache { if (*s - self.s).abs() < 0.01 { return b.clone(); } }
        let (w, h) = (self.w, self.h);
        let s = self.s;
        let mut f = vec![0u32; (w * h) as usize];
        let sh = self.u(14.0);
        let (x0, y0, pw, ph) = (sh, sh * 0.6, w as f32 - 2.0 * sh, h as f32 - sh * 1.6);
        let r = self.u(19.0);
        // soft shadow
        for py in 0..h { for px in 0..w {
            let d = sd_rrect(px as f32 + 0.5, py as f32 + 0.5 - 3.0 * s, x0 + pw / 2.0, y0 + ph / 2.0, pw / 2.0, ph / 2.0, r);
            let a = 0.45 * (1.0 - smooth(-2.0 * s, sh, d));
            if a > 0.0 { f[(py * w + px) as usize] = pm([0.0, 0.0, 0.0], a); }
        } }
        fill_rrect(&mut f, w, h, x0, y0, pw, ph, r, rgb(PANEL_HI), 1.0);                       // 1 px border
        fill_rrect(&mut f, w, h, x0 + s, y0 + s, pw - 2.0 * s, ph - 2.0 * s, r - s, rgb(PANEL), 0.98);
        // Cache the silk lantern and flowering twig in the gap above pinned apps.
        let x=x0+pw-38.0*s;
        let y=y0+85.0*s;
        let h_px=h;
        let mut stroke=|dx:f32,dy:f32,b:f32,h:f32,col:u32| {
            fill_rrect(&mut f,w,h_px,x+dx*s,y+dy*s,b*s,h*s,b.min(h)*s*0.45,rgb(col),1.0);
        };
        stroke(-0.6,-22.0,1.2,44.0,ACCENT2);
        stroke(-11.0,-11.0,22.0,22.0,0xC03832);
        stroke(-8.0,-10.0,16.0,20.0,ACCENT);
        stroke(-4.0,-10.0,8.0,20.0,ACCENT2);
        stroke(-1.0,-8.0,2.0,16.0,TEXT);
        for dy in [-11.0,9.0] { stroke(-6.0,dy,12.0,2.0,ACCENT2); }
        stroke(-1.5,15.0,3.0,6.0,ACCENT);
        for i in 0..72 {
            let t=i as f32;
            stroke(-88.0+t,6.0-0.19*t+(0.09*t).sin()*2.2,2.0,1.6,0xAD6751);
        }
        for (dx,dy,size) in [(-79.0,7.0,5.0),(-57.0,-1.0,11.0),(-42.0,-10.0,5.0),(-26.0,-6.0,7.0)] {
            sparkle(&mut f,w,h,x+dx*s,y+dy*s,size*s,rgb(ACCENT),1.0);
        }
        self.cache = Some((self.s, f.clone()));
        f
    }

    fn panel_box(&self) -> (f32, f32, f32, f32) { let sh = self.u(14.0); (sh, sh * 0.6, self.w as f32 - 2.0 * sh, self.h as f32 - sh * 1.6) }

    // geometry (window coordinates)
    fn search_rect(&self) -> (f32, f32, f32, f32) { let (x0, y0, pw, _) = self.panel_box(); (x0 + self.u(22.0), y0 + self.u(22.0), pw - self.u(44.0), self.u(40.0)) }
    fn pinned_cell(&self, i: usize) -> (f32, f32, f32, f32) {
        let (x0, y0, pw, _) = self.panel_box();
        let cw = (pw - self.u(36.0)) / COLS as f32;
        (x0 + self.u(18.0) + (i % COLS) as f32 * cw, y0 + self.u(110.0) + (i / COLS) as f32 * self.u(86.0), cw, self.u(82.0))
    }
    fn list_top(&self) -> f32 { let (_, y0, _, _) = self.panel_box(); y0 + if self.query.is_empty() { self.u(110.0) + ROWS as f32 * self.u(86.0) + self.u(34.0) } else { self.u(84.0) } }
    fn list_bottom(&self) -> f32 { let (_, y0, _, ph) = self.panel_box(); y0 + ph - self.u(64.0) }
    fn row_h(&self) -> f32 { if self.query.is_empty() { self.u(38.0) } else { self.u(58.0) } }
    // two one-click buttons, no menu: Restart (left), Shut down (right)
    fn shutdown_rect(&self) -> (f32, f32, f32, f32) { let (x0, y0, pw, ph) = self.panel_box(); (x0 + pw - self.u(60.0), y0 + ph - self.u(52.0), self.u(40.0), self.u(40.0)) }
    fn restart_rect(&self) -> (f32, f32, f32, f32) { let r = self.shutdown_rect(); (r.0 - self.u(46.0), r.1, r.2, r.3) }

    pub fn hit(&self, x: i32, y: i32) -> Option<Hit> {
        let (fx, fy) = (x as f32, y as f32);
        let inside = |r: (f32, f32, f32, f32)| fx >= r.0 && fy >= r.1 && fx < r.0 + r.2 && fy < r.1 + r.3;
        if inside(self.shutdown_rect()) { return Some(Hit::Shutdown); }
        if inside(self.restart_rect()) { return Some(Hit::Restart); }
        if inside(self.search_rect()) { return Some(Hit::Search); }
        if self.query.is_empty() {
            for i in 0..self.pinned.len() { if inside(self.pinned_cell(i)) { return Some(Hit::Pinned(i)); } }
        }
        let (x0, _, pw, _) = self.panel_box();
        let (top, bot, rh) = (self.list_top(), self.list_bottom(), self.row_h());
        if fx >= x0 && fx < x0 + pw && fy >= top && fy < bot {
            let idx = ((fy - top + self.scroll as f32) / rh) as usize;
            if self.query.is_empty() { if idx < self.all.len() { return Some(Hit::All(idx)); } }
            else if idx < self.results.len() { return Some(Hit::Result(idx)); }
        }
        None
    }

    pub fn compose(&mut self) -> Vec<u32> {
        let (w, h) = (self.w, self.h);
        let mut f = self.background();
        let (x0, y0, pw, ph) = self.panel_box();
        // search box
        let (sx, sy, sw, shh) = self.search_rect();
        let focus = matches!(self.hover, Some(Hit::Search)) || !self.query.is_empty();
        fill_rrect(&mut f, w, h, sx, sy, sw, shh, self.u(10.0), rgb(if focus { ACCENT } else { PANEL_HI }), if focus { 0.55 } else { 1.0 });
        fill_rrect(&mut f, w, h, sx + self.s, sy + self.s, sw - 2.0 * self.s, shh - 2.0 * self.s, self.u(9.0), rgb(BG), 1.0);
        sparkle(&mut f, w, h, sx + self.u(20.0), sy + shh / 2.0, self.u(6.5), rgb(ACCENT), 0.95);
        let q = if self.query.is_empty() { self.label("Find apps and files", 14.0, 400, MUTED) } else { let t = self.query.clone() + "|"; self.fit(&t, 14.0, 400, TEXT, (sw - self.u(52.0)) as i32) };
        draw_img(&mut f, w, h, &q, (sx + self.u(38.0)) as i32, (sy + (shh - q.h as f32) / 2.0) as i32, 1.0);

        let icon_px = self.ui(36.0);
        if self.query.is_empty() {
            let hd = self.label("Pinned apps", 12.5, 600, MUTED);
            draw_img(&mut f, w, h, &hd, (x0 + self.u(26.0)) as i32, (y0 + self.u(80.0)) as i32, 1.0);
            for i in 0..self.pinned.len() {
                let (cx, cy, cw, chh) = self.pinned_cell(i);
                if self.hover == Some(Hit::Pinned(i)) { fill_rrect(&mut f, w, h, cx + self.u(3.0), cy, cw - self.u(6.0), chh, self.u(10.0), rgb(PANEL_HI), 1.0); }
                self.pinned[i].ensure_icon(icon_px);
                let ic = self.pinned[i].icon.clone().unwrap_or_else(|| unsafe { letter_icon(&self.pinned[i].name, icon_px) });
                draw_scaled(&mut f, w, h, &ic, cx + cw / 2.0, cy + self.u(26.0), icon_px as f32);
                let name = self.pinned[i].name.clone();
                let lb = self.fit(&name, 12.0, 400, TEXT, (cw - self.u(10.0)) as i32);
                draw_img(&mut f, w, h, &lb, (cx + (cw - lb.w as f32) / 2.0) as i32, (cy + self.u(52.0)) as i32, 1.0);
            }
            let hd = self.label("All apps", 12.5, 600, MUTED);
            draw_img(&mut f, w, h, &hd, (x0 + self.u(26.0)) as i32, (self.list_top() - self.u(26.0)) as i32, 1.0);
            if !self.all_loaded { let l = self.label("Loading apps…", 12.5, 400, MUTED); draw_img(&mut f, w, h, &l, (x0 + self.u(26.0)) as i32, self.list_top() as i32 + self.ui(6.0), 1.0); }
        }
        // list (all apps or search results), clipped to the list area
        let (top, bot, rh) = (self.list_top(), self.list_bottom(), self.row_h());
        let n = if self.query.is_empty() { self.all.len() } else { self.results.len() };
        let first = (self.scroll as f32 / rh) as usize;
        let mut clip = vec![0u32; (w * h) as usize];
        let small = if self.query.is_empty() { self.ui(24.0) } else { self.ui(32.0) };
        for row in first..n {
            let ry = top + row as f32 * rh - self.scroll as f32;
            if ry > bot { break; }
            let hovered = if self.query.is_empty() {
                self.hover == Some(Hit::All(row))
            } else {
                self.hover == Some(Hit::Result(row))
                    || (self.hover.is_none() && row == self.sel)
                    || matches!(self.hover, Some(Hit::Search)) && row == self.sel
            };
            if hovered {
                fill_rrect(&mut clip, w, h, x0 + self.u(14.0), ry + self.u(2.0), pw - self.u(28.0), rh - self.u(4.0), self.u(8.0), rgb(PANEL_HI), 1.0);
                if !self.query.is_empty() {
                    fill_rrect(&mut clip, w, h, x0 + self.u(16.0), ry + rh * 0.3, self.u(3.0), rh * 0.4, self.u(1.5), rgb(ACCENT), 1.0);
                }
            }

            let (name, detail, icon) = if self.query.is_empty() {
                self.all[row].ensure_icon(small);
                (self.all[row].name.clone(), String::new(), self.all[row].icon.clone())
            } else {
                match self.results[row] {
                    SearchResult::App(i) => {
                        self.all[i].ensure_icon(small);
                        (self.all[i].name.clone(), "Application".to_string(), self.all[i].icon.clone())
                    }
                    SearchResult::File(i) => {
                        self.file_results[i].ensure_icon(small);
                        (self.file_results[i].name.clone(), self.file_results[i].target.clone(), self.file_results[i].icon.clone())
                    }
                }
            };

            let ic = icon.unwrap_or_else(|| unsafe { letter_icon(&name, small) });
            draw_scaled(&mut clip, w, h, &ic, x0 + self.u(30.0) + small as f32 / 2.0, ry + if self.query.is_empty() { rh / 2.0 } else { self.u(18.0) + small as f32 / 2.0 }, small as f32);

            if self.query.is_empty() {
                let lb = self.fit(&name, 13.0, 400, TEXT, (pw - self.u(110.0)) as i32);
                draw_img(&mut clip, w, h, &lb, (x0 + self.u(42.0)) as i32 + small, (ry + (rh - lb.h as f32) / 2.0) as i32, 1.0);
            } else {
                let lb = self.fit(&name, 13.0, 500, TEXT, (pw - self.u(112.0)) as i32);
                draw_img(&mut clip, w, h, &lb, (x0 + self.u(42.0)) as i32 + small, (ry + self.u(7.0)) as i32, 1.0);
                let sub = self.fit(&detail, 10.0, 400, MUTED, (pw - self.u(112.0)) as i32);
                draw_img(&mut clip, w, h, &sub, (x0 + self.u(42.0)) as i32 + small, (ry + self.u(31.0)) as i32, 1.0);
            }
        }
        if !self.query.is_empty() && self.results.is_empty() {
            let (indexed, scanning, _) = files::status();
            let message = if scanning {
                format!("Searching files… ({} indexed)", indexed)
            } else if self.query.chars().count() < 2 {
                "Type at least 2 characters to search files".to_string()
            } else {
                "No apps or files match".to_string()
            };
            let l = self.label(&message, 12.5, 400, MUTED);
            draw_img(&mut clip, w, h, &l, (x0 + self.u(30.0)) as i32, top as i32 + self.ui(8.0), 1.0);
        }
        for py in (top.max(0.0) as i32)..(bot.min(h as f32) as i32) {
            // fade the last rows into the panel
            let fade = ((bot - py as f32) / self.u(18.0)).clamp(0.0, 1.0);
            for px in 0..w { let i = (py * w + px) as usize; if clip[i] != 0 { f[i] = over(f[i], scale_px(clip[i], fade)); } }
        }
        // A slim visible thumb makes it clear that long app/file result lists can be scrolled.
        let total_h = n as f32 * rh;
        let visible_h = bot - top;
        if total_h > visible_h && visible_h > self.u(28.0) {
            let tx = x0 + pw - self.u(8.0);
            let ty = top + self.u(3.0);
            let track_h = visible_h - self.u(6.0);
            let thumb_h = (track_h * visible_h / total_h).max(self.u(22.0)).min(track_h);
            fill_rrect(&mut f, w, h, tx, ty, self.u(3.0), track_h, self.u(2.0), rgb(PANEL_HI), 0.55);
            let max_scroll = self.max_scroll().max(1) as f32;
            let thumb_y = ty + (track_h - thumb_h) * (self.scroll as f32 / max_scroll).clamp(0.0, 1.0);
            fill_rrect(&mut f, w, h, tx, thumb_y, self.u(3.0), thumb_h, self.u(2.0), rgb(ACCENT), 0.82);
        }
        // bottom bar: user + power
        let by = y0 + ph - self.u(58.0);
        fill_rrect(&mut f, w, h, x0 + self.u(18.0), by, pw - self.u(36.0), self.s, 0.0, rgb(PANEL_HI), 1.0);
        let user = std::env::var("USERNAME").unwrap_or_else(|_| "You".into());
        let av = self.ui(28.0);
        fill_rrect(&mut f, w, h, x0 + self.u(26.0), by + self.u(15.0), av as f32, av as f32, av as f32 / 2.0, rgb(ACCENT), 1.0);
        let ch: String = user.chars().next().unwrap_or('?').to_uppercase().collect();
        let li = self.label(&ch, 13.0, 700, BG);
        draw_img(&mut f, w, h, &li, (x0 + self.u(26.0) + (av - li.w) as f32 / 2.0) as i32, (by + self.u(15.0) + (av - li.h) as f32 / 2.0) as i32, 1.0);
        let un = self.fit(&user, 13.0, 600, TEXT, self.ui(300.0));
        draw_img(&mut f, w, h, &un, (x0 + self.u(64.0)) as i32, (by + self.u(15.0) + (av - un.h) as f32 / 2.0) as i32, 1.0);
        for (rect, hit, label) in [(self.restart_rect(), Hit::Restart, "Restart"), (self.shutdown_rect(), Hit::Shutdown, "Shut down")] {
            let (qx, qy, qw, qh) = rect;
            let hov = self.hover == Some(hit);
            if hov {
                fill_rrect(&mut f, w, h, qx, qy, qw, qh, self.u(10.0), rgb(PANEL_HI), 1.0);
                let lb = self.label(label, 12.0, 600, MUTED);
                let lx = self.restart_rect().0 - self.u(10.0) - lb.w as f32;
                draw_img(&mut f, w, h, &lb, lx as i32, (qy + (qh - lb.h as f32) / 2.0) as i32, 1.0);
            }
            let (pcx, pcy, pr) = (qx + qw / 2.0, qy + qh / 2.0, self.u(8.0));
            let thick = self.u(1.8);
            let col = if hov { rgb(ACCENT) } else { rgb(TEXT) };
            for py in (pcy - pr - 4.0) as i32..(pcy + pr + 4.0) as i32 { for px in (pcx - pr - 4.0) as i32..(pcx + pr + 4.0) as i32 {
                if px < 0 || py < 0 || px >= w || py >= h { continue; }
                let (dx, dy) = (px as f32 + 0.5 - pcx, py as f32 + 0.5 - pcy);
                let d = (dx * dx + dy * dy).sqrt();
                let ring_cov = (thick / 2.0 + 0.5 - (d - pr).abs()).clamp(0.0, 1.0);
                let a = if hit == Hit::Shutdown {
                    // power: ring with a gap at the top + a bar
                    let ring = ring_cov * if dy < 0.0 && dx.abs() < pr * 0.45 { 0.0 } else { 1.0 };
                    let bar = if dx.abs() < thick / 2.0 + 0.5 && dy < -pr * 0.05 && dy > -pr - thick { (thick / 2.0 + 0.5 - dx.abs()).clamp(0.0, 1.0) } else { 0.0 };
                    ring.max(bar)
                } else {
                    // restart: open ring (gap at the top right) with an arrow head at its end
                    let ang = dy.atan2(dx).to_degrees();              // -180..180, 0 = right, -90 = top
                    let ring = if ang > -80.0 && ang < -20.0 { 0.0 } else { ring_cov };
                    let (ax, ay) = (pcx + pr * (-80f32).to_radians().cos(), pcy + pr * (-80f32).to_radians().sin());
                    let (hx, hy) = (px as f32 + 0.5 - ax, py as f32 + 0.5 - ay);
                    // small triangle pointing right (clockwise) at the arc end
                    let s = self.u(3.6);
                    let head = if hx > -s * 0.3 && hx < s && hy.abs() < s - hx.max(0.0) * 0.9 { 1.0 } else { 0.0 };
                    f32::max(ring, head)
                };
                if a > 0.0 { let i = (py * w + px) as usize; f[i] = over(f[i], pm(col, a * 0.9)); }
            } }
        }
        f
    }

    pub unsafe fn render(&mut self) {
        if self.bits.is_null() { return; }
        let f = self.compose();
        std::ptr::copy_nonoverlapping(f.as_ptr(), self.bits, f.len());
        let e = 1.0 - (1.0 - self.t).powi(3);
        let pt = POINT { x: self.x, y: self.y + ((1.0 - e) * self.u(24.0)) as i32 };
        let (sz, src) = (SIZE { cx: self.w, cy: self.h }, POINT::default());
        let bf = BLENDFUNCTION { BlendOp: 0, BlendFlags: 0, SourceConstantAlpha: (255.0 * e) as u8, AlphaFormat: 1 };
        let screen = GetDC(0);
        UpdateLayeredWindow(self.hwnd, screen, &pt, &sz, self.mem_dc, &src, 0, &bf, 2);
        ReleaseDC(0, screen);
    }

    pub unsafe fn show(&mut self) {
        self.layout();
        if !self.all_loaded { self.refresh_apps(); }
        files::refresh_priority_roots();
        self.query.clear(); self.results.clear(); self.file_results.clear(); self.sel = 0; self.scroll = 0; self.target = None; self.hover = None;
        self.shown = true;
        self.t = 0.0;
        self.render();
        ShowWindow(self.hwnd, 5);
        SetForegroundWindow(self.hwnd);
        SetTimer(self.hwnd, 7, 15, std::ptr::null());
    }

    pub unsafe fn hide(&mut self) {
        if !self.shown { return; }
        self.shown = false;
        KillTimer(self.hwnd, 7); KillTimer(self.hwnd, 8); self.target = None;
        ShowWindow(self.hwnd, 0);
    }

    pub unsafe fn prepare_snapshot(&mut self) { self.layout(); self.t = 1.0; }

    /// Re-read the app list (agent does this in the background every few minutes while the menu is closed).
    pub fn refresh_apps(&mut self) { self.all = apps::enumerate(); self.all_loaded = true; }

    pub fn max_scroll(&self) -> i32 {
        let n = if self.query.is_empty() { self.all.len() } else { self.results.len() };
        ((n as f32 * self.row_h()) - (self.list_bottom() - self.list_top())).max(0.0) as i32
    }

    fn rebuild_results(&mut self) {
        self.results = apps::search(&self.all, &self.query)
            .into_iter()
            .map(SearchResult::App)
            .collect();
        self.file_results.clear();

        if self.query.chars().count() >= 2 {
            for file in files::search(&self.query) {
                let index = self.file_results.len();
                self.file_results.push(App::new(&file.name, &file.path, ""));
                self.results.push(SearchResult::File(index));
            }
        }
        self.file_generation = files::generation();
    }

    pub fn set_query(&mut self, q: String) {
        self.query = q;
        self.rebuild_results();
        self.sel = 0;
        self.scroll = 0; self.target = None;
    }

    /// Refresh visible search results when the background filesystem index adds entries.
    pub fn refresh_search_if_updated(&mut self) -> bool {
        if self.query.is_empty() || files::generation() == self.file_generation {
            return false;
        }
        self.rebuild_results();
        self.sel = self.sel.min(self.results.len().saturating_sub(1));
        self.scroll = self.scroll.clamp(0, self.max_scroll());
        true
    }

    /// Keep keyboard selection visible while paging through long app/file result lists.
    pub fn ensure_selected_visible(&mut self) {
        if self.query.is_empty() || self.results.is_empty() { return; }
        let rh = self.row_h();
        let visible = self.list_bottom() - self.list_top();
        let row_top = self.sel as f32 * rh;
        let row_bottom = row_top + rh;
        if row_top < self.scroll as f32 {
            self.scroll = row_top as i32;
        } else if row_bottom > self.scroll as f32 + visible {
            self.scroll = (row_bottom - visible).ceil() as i32;
        }
        self.scroll = self.scroll.clamp(0, self.max_scroll());
    }

    /// Launch what the user picked. Returns true when the menu should close.
    pub fn activate(&mut self, h: Hit) -> bool {
        match h {
            Hit::Pinned(i) => { if let Some(a) = self.pinned.get(i) { a.launch(); } true }
            Hit::All(i) => { if let Some(a) = self.all.get(i) { a.launch(); } true }
            Hit::Result(i) => {
                match self.results.get(i).copied() {
                    Some(SearchResult::App(k)) => { if let Some(a) = self.all.get(k) { a.launch(); } }
                    Some(SearchResult::File(k)) => { if let Some(a) = self.file_results.get(k) { a.launch(); } }
                    None => {}
                }
                true
            }
            _ => false,
        }
    }
}

/// One click, no menu: restart or shut down right away (shutdown.exe, the standard Windows command).
/// Apps with unsaved work may still ask before closing - Windows does that, nothing is forced.
pub unsafe fn power(restart: bool) {
    let e = wide("shutdown.exe");
    let a = wide(if restart { "/r /t 0" } else { "/s /t 0" });
    let op = wide("open");
    ShellExecuteW(0, op.as_ptr(), e.as_ptr(), a.as_ptr(), std::ptr::null(), 0);
}

#[allow(unused)]
pub fn unused(_: &gfx::Img) {}
