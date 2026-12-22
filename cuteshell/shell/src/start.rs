// CuteShell Start menu, Orbit look: search, pinned apps and folders, recent apps, every app, power.
// One layered window drawn with the pixel helpers in gfx.rs. Everything that can be clicked is a cell (rectangle + meaning);
// mouse, keyboard and drag and drop all work from the same list, so what you see is what you can reach.
use crate::apps::{self, App};
use crate::cfg::{self, Cfg};
use crate::files;
use crate::gfx::*;
use crate::history::History;
use crate::index::Found;
use crate::palette as pal;
use crate::query;
use crate::win::*;
use std::collections::HashMap;
use std::time::Instant;

pub const BG: u32 = pal::BG;
pub const PANEL_HI: u32 = pal::HOVER;
pub const ACCENT: u32 = pal::ACCENT;
pub const TEXT: u32 = pal::TEXT;
pub const MUTED: u32 = pal::MUTED;

pub const WM_FILES: u32 = 0x8010;   // files.rs has an answer
pub const WM_APPS: u32 = 0x8011;    // apps.rs has read the app list
const COLS: usize = 6;
const OPEN_MS: f32 = 150.0;
const CLOSE_MS: f32 = 120.0;
const ICONS: &str = "Segoe MDL2 Assets";   // on every Windows 10 and 11

type Rc = (f32, f32, f32, f32);

#[derive(Clone, PartialEq, Debug)]
pub enum View { Home, All, Folder(String), Results }
#[derive(Clone, Copy, PartialEq, Debug)]
pub enum Hit { Search, Tile(usize), Recent(usize), All(usize), Result(usize), AllApps, Back, Cute, More, Restart, Shutdown, Menu(usize) }
/// Something to open.
#[derive(Clone, PartialEq, Debug)]
pub struct Item { pub name: String, pub target: String, pub args: String }
#[derive(Clone, PartialEq, Debug)]
pub enum Act { Open(Item), Admin(Item), Location(Item), Pin(Item), Unpin(String), TakeOut(String), Uninstall, Copy(String), Forget(String), ForgetAll, Cute(&'static str), EditPins, Lock, Sleep, SignOut, Restart, Shutdown, ClearClipboard, ClipboardHistory }
#[derive(Clone, Debug)]
enum Res { App(Item), Tool(Item), File(Found), Act(Act, String, String, char) }
#[derive(Clone)]
struct Pin { item: Item, folder: String }
#[derive(Clone, PartialEq)]
enum Tile { App(usize), Folder(String, Vec<usize>) }
struct Menu { rect: Rc, rows: Vec<(char, String, Act)>, w: f32 }
struct Drag { tile: usize, x: i32, y: i32, live: bool }

pub struct Start {
    pub hwnd: HWND,
    pins: Vec<Pin>,
    pub all: Vec<App>,
    pub all_loaded: bool,
    hist: History,
    pub query: String,
    pub view: View,
    results: Vec<Res>,
    found: Vec<Found>,
    waiting: bool,
    pub cur: Option<Hit>,
    keys: bool,                 // the last move came from the keyboard: show the focus ring
    menu: Option<Menu>,
    drag: Option<Drag>,
    cells: Vec<(Hit, Rc, bool)>,   // bool: scrolls with the content
    content_h: f32,
    pub scroll: i32,
    pub target: Option<i32>,
    pub s: f32,
    pub w: i32, pub h: i32,
    pub x: i32, pub y: i32,
    lh: f32,                    // panel height in logical pixels
    pub shown: bool,
    pub t: f32,
    step_at: Instant,
    animate: bool,
    opts: (bool, bool, bool, bool),   // recent, files, tools, calculator
    mem_dc: HDC, bmp: isize, old_bmp: isize, bits: *mut u32, bw: i32, bh: i32,
    cache: Option<(i32, i32, Vec<u32>)>,
    labels: HashMap<(String, i32, u32), Img>,
    icons: HashMap<(String, i32), Option<Img>>,
    want: Vec<(String, i32)>,
    pub opened: Option<(Instant, u32)>,   // when the last opening was asked for; ms until it was on screen
}

pub fn sparkle(dst: &mut [u32], dw: i32, dh: i32, cx: f32, cy: f32, r: f32, c: [f32; 3], a: f32) {
    // the plum blossom, 3x3 samples per pixel
    for py in ((cy - r) as i32).max(0)..((cy + r) as i32 + 1).min(dh) {
        for px in ((cx - r) as i32).max(0)..((cx + r) as i32 + 1).min(dw) {
            let mut cov = 0.0;
            for sy in 0..3 { for sx in 0..3 {
                let x = ((px as f32 + (sx as f32 + 0.5) / 3.0) - cx) / r;
                let y = ((py as f32 + (sy as f32 + 0.5) / 3.0) - cy) / r;
                let radius = 0.76 + 0.20 * (5.0 * x.atan2(-y)).cos();
                let d = x * x + y * y;
                if d <= radius * radius && d > 0.025 { cov += 1.0 / 9.0; }
            } }
            if cov > 0.0 { let i = (py * dw + px) as usize; dst[i] = over(dst[i], pm(c, a * cov)); }
        }
    }
}

fn clean(s: &str) -> String { s.replace([';', '|', '\r', '\n'], " ").trim().to_string() }
fn item_of(a: &App) -> Item { Item { name: a.name.clone(), target: a.target.clone(), args: a.args.clone() } }
fn same(a: &str, b: &str) -> bool { expand(a).eq_ignore_ascii_case(&expand(b)) }

impl Start {
    pub unsafe fn new(hwnd: HWND, c: &Cfg) -> Start {
        let mut st = Start {
            hwnd, pins: Vec::new(), all: Vec::new(), all_loaded: false, hist: History::load(), query: String::new(), view: View::Home, results: Vec::new(), found: Vec::new(), waiting: false,
            cur: None, keys: false, menu: None, drag: None, cells: Vec::new(), content_h: 0.0, scroll: 0, target: None, s: 1.0, w: 1, h: 1, x: 0, y: 0, lh: 600.0, shown: false, t: 0.0, step_at: Instant::now(), animate: true,
            opts: (true, true, true, true), mem_dc: CreateCompatibleDC(0), bmp: 0, old_bmp: 0, bits: std::ptr::null_mut(), bw: 0, bh: 0, cache: None, labels: HashMap::new(), icons: HashMap::new(), want: Vec::new(), opened: None,
        };
        st.load(c);
        st
    }

    pub fn load(&mut self, c: &Cfg) {
        self.pins = c.raw("start.pinned").split(';').filter_map(|e| {
            let p: Vec<&str> = e.split('|').map(|x| x.trim()).collect();
            if p.len() < 2 || p[0].is_empty() || p[1].is_empty() { return None; }
            Some(Pin { item: Item { name: p[0].into(), target: p[1].into(), args: p.get(2).copied().unwrap_or("").into() }, folder: p.get(3).copied().unwrap_or("").into() })
        }).take(200).collect();
        self.opts = (c.on("start.recent"), c.on("start.search_files"), c.on("start.search_tools"), c.on("start.calculator"));
        if let View::Folder(f) = &self.view { if !self.pins.iter().any(|p| p.folder == *f) { self.view = View::Home; } }
    }
    fn save_pins(&self) {
        let t: Vec<String> = self.pins.iter().map(|p| {
            let mut s = format!("{} | {}", clean(&p.item.name), clean(&p.item.target));
            if !p.item.args.is_empty() || !p.folder.is_empty() { s.push_str(&format!(" | {}", clean(&p.item.args))); }
            if !p.folder.is_empty() { s.push_str(&format!(" | {}", clean(&p.folder))); }
            s
        }).collect();
        if let Err(e) = cfg::set_many(&[("start.pinned".into(), t.join(" ; "))]) { log(&format!("pinned apps not saved: {}", e)); }
    }
    pub fn pinned(&self) -> usize { self.pins.len() }

    fn tiles(&self) -> Vec<Tile> {
        let mut v: Vec<Tile> = Vec::new();
        match &self.view {
            View::Folder(f) => for (i, p) in self.pins.iter().enumerate() { if p.folder == *f { v.push(Tile::App(i)); } },
            _ => for (i, p) in self.pins.iter().enumerate() {
                if p.folder.is_empty() { v.push(Tile::App(i)); continue; }
                match v.iter_mut().find_map(|t| match t { Tile::Folder(n, l) if *n == p.folder => Some(l), _ => None }) { Some(l) => l.push(i), None => v.push(Tile::Folder(p.folder.clone(), vec![i])) }
            },
        }
        v
    }
    fn tiles_home(&self) -> usize { let mut f: Vec<&str> = Vec::new(); self.pins.iter().filter(|p| p.folder.is_empty() || !f.contains(&p.folder.as_str()) && { f.push(&p.folder); true }).count() }
    fn recents(&self) -> Vec<Item> {
        if !self.opts.0 { return Vec::new(); }
        self.hist.top(6, &|t| self.pins.iter().any(|p| same(&p.item.target, t))).into_iter().map(|h| Item { name: h.name.clone(), target: h.target.clone(), args: h.args.clone() }).collect()
    }

    fn u(&self, v: f32) -> f32 { v * self.s }
    pub fn ui_at(&self, v: i32) -> i32 { self.ui(v as f32) }
    fn ui(&self, v: f32) -> i32 { (v * self.s).round() as i32 }

    /// Size and place for a monitor. The panel gets shorter on small screens; it never leaves the work area.
    unsafe fn layout(&mut self, mon: isize) {
        let mut mi = MONITORINFO { cbSize: std::mem::size_of::<MONITORINFO>() as u32, rcMonitor: RECT::default(), rcWork: RECT::default(), dwFlags: 0 };
        GetMonitorInfoW(mon, &mut mi);
        let (mut dx, mut dy) = (96u32, 96u32);
        if GetDpiForMonitor(mon, 0, &mut dx, &mut dy) != 0 { dx = 96; }
        let wk = mi.rcWork;
        let left = crate::reg::get_dword(HKCU, "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced", "TaskbarAl").unwrap_or(1) == 0;
        self.size_to(dx as f32 / 96.0, wk, left);
    }
    pub unsafe fn size_to(&mut self, s: f32, wk: RECT, left: bool) {
        // a very small screen at a high scale: draw smaller rather than cut something off
        let s = s.min((wk.right - wk.left) as f32 / 600.0).min((wk.bottom - wk.top) as f32 / 440.0).max(0.5);
        if (s - self.s).abs() > 0.01 { self.labels.clear(); self.icons.clear(); }
        self.s = s;
        // as high as the first page needs, within limits: a few pinned apps do not leave a large empty panel
        let rows = self.tiles_home().div_ceil(COLS) as f32 * 84.0;
        let rec = self.recents().len().div_ceil(2) as f32;
        let need = 20.0 + 42.0 + 14.0 + 30.0 + rows + if rec > 0.0 { 38.0 + rec * 46.0 } else { 0.0 } + 16.0 + 62.0;
        self.lh = need.clamp(480.0, 604.0).min((wk.bottom - wk.top) as f32 / s - 16.0);
        self.w = self.ui(588.0);
        self.h = self.ui(self.lh + 28.0);
        self.x = if left { wk.left } else { (wk.left + wk.right) / 2 - self.w / 2 };
        self.y = wk.bottom - self.h + self.ui(6.0);
        if self.bw != self.w || self.bh != self.h {
            if self.bmp != 0 { SelectObject(self.mem_dc, self.old_bmp); DeleteObject(self.bmp); }
            let (bm, bits) = dib(self.mem_dc, self.w, self.h);
            self.bmp = bm; self.bits = bits; self.old_bmp = SelectObject(self.mem_dc, bm);
            self.bw = self.w; self.bh = self.h;
        }
        self.arrange();
    }

    // ---------------------------------------------------------------- geometry
    fn panel(&self) -> Rc { (self.u(14.0), self.u(10.0), self.w as f32 - self.u(28.0), self.u(self.lh)) }
    fn search_rect(&self) -> Rc { let p = self.panel(); (p.0 + self.u(20.0), p.1 + self.u(20.0), p.2 - self.u(40.0), self.u(42.0)) }
    fn head_y(&self) -> f32 { self.search_rect().1 + self.u(42.0 + 14.0) }
    /// Top and bottom of the scrolling part.
    fn area(&self) -> (f32, f32) {
        let p = self.panel();
        (if self.view == View::Results { self.head_y() } else { self.head_y() + self.u(30.0) }, p.1 + p.3 - self.u(62.0))
    }
    fn arrange(&mut self) {
        let p = self.panel();
        let (top, bot) = self.area();
        let mut c: Vec<(Hit, Rc, bool)> = vec![(Hit::Search, self.search_rect(), false)];
        let by = p.1 + p.3 - self.u(50.0);
        let hy = self.head_y() - self.u(2.0);
        let (lx, lw) = (p.0 + self.u(14.0), p.2 - self.u(28.0));
        let mut y = 0.0f32;
        let grid = |c: &mut Vec<(Hit, Rc, bool)>, n: usize, y: f32, s: f32| { let cw = lw / COLS as f32; for i in 0..n { c.push((Hit::Tile(i), (lx + (i % COLS) as f32 * cw, y + (i / COLS) as f32 * 84.0 * s, cw, 82.0 * s), true)); } n.div_ceil(COLS) as f32 * 84.0 * s };
        match self.view.clone() {
            View::Home => {
                c.push((Hit::AllApps, (p.0 + p.2 - self.u(114.0), hy, self.u(94.0), self.u(28.0)), false));
                y += grid(&mut c, self.tiles().len(), y, self.s);
                let n = self.recents().len();
                if n > 0 { y += self.u(38.0); for i in 0..n { c.push((Hit::Recent(i), (lx + (i % 2) as f32 * lw / 2.0, y + (i / 2) as f32 * self.u(46.0), lw / 2.0, self.u(44.0)), true)); } y += n.div_ceil(2) as f32 * self.u(46.0); }
            }
            View::Folder(_) => { c.push((Hit::Back, (p.0 + self.u(18.0), hy, self.u(72.0), self.u(28.0)), false)); y += grid(&mut c, self.tiles().len(), y, self.s); }
            View::All => { c.push((Hit::Back, (p.0 + self.u(18.0), hy, self.u(72.0), self.u(28.0)), false)); for i in 0..self.all.len() { c.push((Hit::All(i), (lx, y, lw, self.u(40.0)), true)); y += self.u(40.0); } }
            View::Results => for i in 0..self.results.len() { c.push((Hit::Result(i), (lx, y, lw, self.u(50.0)), true)); y += self.u(50.0); },
        }
        let r = p.0 + p.2 - self.u(20.0);
        c.push((Hit::Cute, (p.0 + self.u(18.0), by, self.u(118.0), self.u(38.0)), false));
        c.push((Hit::More, (r - self.u(126.0), by, self.u(38.0), self.u(38.0)), false));
        c.push((Hit::Restart, (r - self.u(82.0), by, self.u(38.0), self.u(38.0)), false));
        c.push((Hit::Shutdown, (r - self.u(38.0), by, self.u(38.0), self.u(38.0)), false));
        self.cells = c;
        self.content_h = y;
        self.scroll = self.scroll.clamp(0, (y - (bot - top)).max(0.0) as i32);
        if let Some(h) = self.cur { if !matches!(h, Hit::Menu(_)) && !self.cells.iter().any(|x| x.0 == h) { self.cur = None; } }
        if self.view == View::Results && self.cur.is_none() && !self.results.is_empty() { self.cur = Some(Hit::Result(0)); }
    }
    pub fn max_scroll(&self) -> i32 { let (t, b) = self.area(); (self.content_h - (b - t)).max(0.0) as i32 }
    /// Where a cell is on the window right now.
    fn at(&self, c: &(Hit, Rc, bool)) -> Rc { if c.2 { let (t, _) = self.area(); (c.1 .0, c.1 .1 + t - self.scroll as f32, c.1 .2, c.1 .3) } else { c.1 } }
    fn rect_of(&self, h: Hit) -> Option<Rc> { self.cells.iter().find(|c| c.0 == h).map(|c| self.at(c)) }

    pub fn hit(&self, x: i32, y: i32) -> Option<Hit> {
        let (fx, fy) = (x as f32, y as f32);
        let inside = |r: Rc| fx >= r.0 && fy >= r.1 && fx < r.0 + r.2 && fy < r.1 + r.3;
        if let Some(m) = &self.menu {
            if !inside(m.rect) { return None; }
            let i = ((fy - m.rect.1 - self.u(6.0)) / self.u(34.0)).floor();
            return if i >= 0.0 && (i as usize) < m.rows.len() { Some(Hit::Menu(i as usize)) } else { None };
        }
        let (t, b) = self.area();
        self.cells.iter().find(|c| inside(self.at(c)) && (!c.2 || (fy >= t && fy < b))).map(|c| c.0)
    }
    pub fn point(&mut self, x: i32, y: i32) -> bool {
        if let Some(d) = &mut self.drag {
            if !d.live && ((x - d.x).abs() > 6 || (y - d.y).abs() > 6) { d.live = true; }
            if d.live { d.x = x; d.y = y; return true; }
        }
        let h = self.hit(x, y);
        if h == self.cur || (h.is_none() && self.keys) || (h.is_none() && self.view == View::Results && self.menu.is_none()) { return false; }   // the first result stays chosen
        self.cur = h; self.keys = false; true
    }

    // ---------------------------------------------------------------- drawing
    fn label(&mut self, text: &str, px: f32, weight: i32, color: u32) -> Img { self.lab(text, px, weight, color, "Segoe UI") }
    fn glyph(&mut self, c: char, px: f32, color: u32) -> Img { self.lab(&c.to_string(), px, 400, color, ICONS) }
    fn lab(&mut self, text: &str, px: f32, weight: i32, color: u32, face: &str) -> Img {
        let key = (text.to_string(), (px * 10.0) as i32 + weight * 1000, color);
        if let Some(i) = self.labels.get(&key) { return i.clone(); }
        let img = tint(&unsafe { text_img_face(text, self.ui(px), weight, face) }, rgb(color));
        if self.labels.len() > 500 { self.labels.clear(); }
        self.labels.insert(key, img.clone());
        img
    }
    fn fit(&mut self, text: &str, px: f32, weight: i32, color: u32, max_w: f32) -> Img {
        let img = self.label(text, px, weight, color);
        if img.w as f32 <= max_w { return img; }
        // first guess from the width, then letter by letter
        let ch: Vec<char> = text.chars().collect();
        let mut n = ((ch.len() as f32 * max_w / img.w as f32) as usize + 2).min(ch.len());
        loop {
            n = n.saturating_sub(1);
            let t: String = ch[..n].iter().collect::<String>().trim_end().to_string() + "…";
            let img = tint(&unsafe { text_img(&t, self.ui(px), weight) }, rgb(color));
            if img.w as f32 <= max_w || n <= 1 { return img; }
        }
    }
    fn put(&self, f: &mut [u32], img: &Img, x: f32, cy: f32) { draw_img(f, self.w, self.h, img, x.round() as i32, (cy - img.h as f32 / 2.0).round() as i32, 1.0); }
    fn box_(&self, f: &mut [u32], r: Rc, rad: f32, c: u32, a: f32) { fill_rrect(f, self.w, self.h, r.0, r.1, r.2, r.3, self.u(rad), rgb(c), a); }
    fn ring(&self, f: &mut [u32], r: Rc, rad: f32, inner: u32) { let t = self.u(2.0); self.box_(f, r, rad, pal::FOCUS, 1.0); self.box_(f, (r.0 + t, r.1 + t, r.2 - 2.0 * t, r.3 - 2.0 * t), rad - 2.0, inner, 1.0); }

    /// An icon if it is loaded; otherwise the letter tile now and the icon a moment later (opening never waits for icons).
    fn icon(&mut self, name: &str, target: &str, size: i32) -> Img {
        let key = (target.to_string(), size);
        if target.starts_with("ms-settings:") { self.icons.entry(key.clone()).or_insert(None); }
        match self.icons.get(&key) { Some(Some(i)) => return i.clone(), Some(None) => {} None => if !self.want.contains(&key) { self.want.push(key); } }
        let lk = (format!("\u{1}{}", name), size, 0);
        if let Some(i) = self.labels.get(&lk) { return i.clone(); }
        let i = if target.starts_with("ms-settings:") { self.gear(size) } else { unsafe { letter_icon(name, size) } };
        self.labels.insert(lk, i.clone());
        i
    }
    /// Windows has no picture for settings pages: a gear on the palette's panel colour.
    fn gear(&mut self, size: i32) -> Img {
        let mut img = Img { w: size, h: size, px: vec![0; (size * size) as usize] };
        let z = size as f32;
        fill_rrect(&mut img.px, size, size, z * 0.04, z * 0.04, z * 0.92, z * 0.92, z * 0.26, rgb(pal::BORDER), 1.0);
        let g = tint(&unsafe { text_img_face("\u{E713}", (z * 0.56) as i32, 400, ICONS) }, rgb(pal::ACCENT2));
        draw_img(&mut img.px, size, size, &g, (size - g.w) / 2, (size - g.h) / 2, 1.0);
        img
    }
    /// Load icons for about 10 ms. True when something new can be drawn.
    pub fn load_icons(&mut self) -> bool {
        let t = Instant::now();
        let mut any = false;
        while let Some((target, size)) = if self.want.is_empty() { None } else { Some(self.want.remove(0)) } {
            let e = expand(&target);
            let img = unsafe { apps::shell_image(&e, size).or_else(|| load_icon(&e, 0, size)) };
            if self.icons.len() > 400 { self.icons.clear(); }
            any |= img.is_some();
            self.icons.insert((target, size), img);
            if t.elapsed().as_millis() >= 10 { break; }
        }
        any
    }
    pub fn icons_waiting(&self) -> bool { !self.want.is_empty() }
    /// While the menu is closed: get the first page ready.
    pub fn warm(&mut self) { let (a, b) = (self.ui(36.0), self.ui(28.0)); for i in 0..self.pins.len().min(24) { let t = self.pins[i].item.target.clone(); if !self.icons.contains_key(&(t.clone(), a)) { self.want.push((t, a)); } } for r in self.recents() { if !self.icons.contains_key(&(r.target.clone(), b)) { self.want.push((r.target, b)); } } }

    fn background(&mut self) -> Vec<u32> {
        if let Some((w, h, b)) = &self.cache { if *w == self.w && *h == self.h { return b.clone(); } }
        let (w, h) = (self.w, self.h);
        let mut f = vec![0u32; (w * h) as usize];
        let (p, s) = (self.panel(), self.s);
        let r = self.u(16.0);
        for py in 0..h { for px in 0..w {
            let d = sd_rrect(px as f32 + 0.5, py as f32 + 0.5 - 3.0 * s, p.0 + p.2 / 2.0, p.1 + p.3 / 2.0, p.2 / 2.0, p.3 / 2.0, r);
            let a = 0.42 * (1.0 - smooth(-2.0 * s, self.u(14.0), d));
            if a > 0.0 { f[(py * w + px) as usize] = pm([0.0, 0.0, 0.0], a); }
        } }
        self.box_(&mut f, p, 16.0, pal::BORDER, 1.0);
        self.box_(&mut f, (p.0 + s, p.1 + s, p.2 - 2.0 * s, p.3 - 2.0 * s), 15.0, pal::CARD, 1.0);
        // footer: a calmer strip for the buttons
        let fy = p.1 + p.3 - self.u(62.0);
        for y in fy as i32..h { for x in 0..w { let i = (y * w + x) as usize; if f[i] >> 24 == 255 && f[i] & 0xFF_FFFF == pal::CARD { f[i] = 0xFF00_0000 | pal::BG; } } }
        self.cache = Some((w, h, f.clone()));
        f
    }

    fn button(&mut self, f: &mut [u32], h: Hit, g: char) {
        let Some(r) = self.rect_of(h) else { return };
        let on = self.cur == Some(h);
        if on { if self.keys { self.ring(f, r, 10.0, pal::HOVER); } else { self.box_(f, r, 10.0, pal::HOVER, 1.0); } }
        let i = self.glyph(g, 16.0, if on { ACCENT } else { TEXT });
        self.put(f, &i, r.0 + (r.2 - i.w as f32) / 2.0, r.1 + r.3 / 2.0);
    }
    fn tile(&mut self, f: &mut [u32], t: &Tile, r: Rc, on: bool, base: u32) {
        let px = self.ui(36.0);
        let inner = (r.0 + self.u(3.0), r.1, r.2 - self.u(6.0), r.3 - self.u(2.0));
        if on { if self.keys { self.ring(f, inner, 10.0, pal::HOVER); } else { self.box_(f, inner, 10.0, pal::HOVER, 1.0); } }
        let (cx, cy) = (r.0 + r.2 / 2.0, r.1 + self.u(29.0));
        let name = match t {
            Tile::App(i) => { let it = self.pins[*i].item.clone(); let ic = self.icon(&it.name, &it.target, px); draw_scaled(f, self.w, self.h, &ic, cx, cy, px as f32); it.name }
            Tile::Folder(n, l) => {
                let q = self.u(44.0);
                self.box_(f, (cx - q / 2.0, cy - q / 2.0, q, q), 10.0, if on { pal::BORDER } else { base }, 1.0);
                for (k, i) in l.iter().take(4).enumerate() { let it = self.pins[*i].item.clone(); let ic = self.icon(&it.name, &it.target, px); let d = self.u(9.5); draw_scaled(f, self.w, self.h, &ic, cx + if k % 2 == 0 { -d } else { d }, cy + if k < 2 { -d } else { d }, self.u(16.0)); }
                n.clone()
            }
        };
        let lb = self.fit(&name, 12.0, 400, TEXT, r.2 - self.u(12.0));
        self.put(f, &lb, r.0 + (r.2 - lb.w as f32) / 2.0, r.1 + self.u(64.0));
    }
    fn row(&mut self, f: &mut [u32], r: Rc, on: bool) { if on { let q = (r.0, r.1 + self.u(1.0), r.2, r.3 - self.u(2.0)); if self.keys { self.ring(f, q, 8.0, pal::HOVER); } else { self.box_(f, q, 8.0, pal::HOVER, 1.0); } } }

    pub fn compose(&mut self) -> Vec<u32> {
        let (w, h) = (self.w, self.h);
        let mut f = self.background();
        let p = self.panel();
        // search box
        let sr = self.search_rect();
        let on = !self.query.is_empty() || self.cur == Some(Hit::Search);
        self.box_(&mut f, sr, 11.0, if on { ACCENT } else { pal::BORDER }, 1.0);
        let s = self.s;
        self.box_(&mut f, (sr.0 + s, sr.1 + s, sr.2 - 2.0 * s, sr.3 - 2.0 * s), 10.0, BG, 1.0);
        let g = self.glyph('\u{E721}', 15.0, if on { ACCENT } else { MUTED });
        let cy = sr.1 + sr.3 / 2.0;
        self.put(&mut f, &g, sr.0 + self.u(14.0), cy);
        let tx = sr.0 + self.u(42.0);
        if self.query.is_empty() { let q = self.label("Search apps, files and settings", 14.0, 400, MUTED); self.put(&mut f, &q, tx, cy); }
        else {
            // long text: the end stays visible
            let room = sr.2 - self.u(60.0);
            let mut t = self.query.clone();
            let mut q = tint(&unsafe { text_img(&t, self.ui(14.0), 400) }, rgb(TEXT));
            while q.w as f32 > room && t.chars().count() > 1 { t = t.chars().skip(1 + ((q.w as f32 - room) / self.u(12.0)) as usize).collect(); q = tint(&unsafe { text_img(&t, self.ui(14.0), 400) }, rgb(TEXT)); }
            self.put(&mut f, &q, tx, cy);
            self.box_(&mut f, (tx + q.w as f32 - self.u(1.0), cy - self.u(9.0), self.u(1.5), self.u(18.0)), 0.5, ACCENT, 1.0);
        }
        // heading line
        let hy = self.head_y() + self.u(12.0);
        match self.view.clone() {
            View::Home => {
                let t = self.label("Pinned", 13.0, 600, TEXT); self.put(&mut f, &t, p.0 + self.u(24.0), hy);
                let r = self.rect_of(Hit::AllApps).unwrap_or_default();
                let on = self.cur == Some(Hit::AllApps);
                if on && self.keys { self.ring(&mut f, r, 8.0, pal::HOVER); } else { self.box_(&mut f, r, 8.0, if on { pal::HOVER } else { pal::PANEL }, 1.0); }
                let t = self.label("All apps", 12.0, 600, TEXT); self.put(&mut f, &t, r.0 + self.u(12.0), r.1 + r.3 / 2.0);
                let g = self.glyph('\u{E76C}', 9.0, MUTED); self.put(&mut f, &g, r.0 + r.2 - self.u(20.0), r.1 + r.3 / 2.0);
            }
            View::All | View::Folder(_) => {
                let r = self.rect_of(Hit::Back).unwrap_or_default();
                let on = self.cur == Some(Hit::Back);
                if on && self.keys { self.ring(&mut f, r, 8.0, pal::HOVER); } else { self.box_(&mut f, r, 8.0, if on { pal::HOVER } else { pal::PANEL }, 1.0); }
                let g = self.glyph('\u{E76B}', 9.0, MUTED); self.put(&mut f, &g, r.0 + self.u(10.0), r.1 + r.3 / 2.0);
                let t = self.label("Back", 12.0, 600, TEXT); self.put(&mut f, &t, r.0 + self.u(26.0), r.1 + r.3 / 2.0);
                let n = match &self.view { View::Folder(n) => n.clone(), _ => "All apps".into() };
                let t = self.fit(&n, 13.0, 600, TEXT, p.2 - self.u(130.0)); self.put(&mut f, &t, p.0 + self.u(104.0), hy);
            }
            View::Results => {}
        }
        // the scrolling part goes to its own layer and is cut at the edges
        let (top, bot) = self.area();
        let mut l = vec![0u32; (w * h) as usize];
        let tiles = self.tiles();
        let recents = if self.view == View::Home { self.recents() } else { Vec::new() };
        let visible: Vec<(Hit, Rc)> = self.cells.iter().filter(|c| c.2).map(|c| (c.0, self.at(c))).filter(|c| c.1 .1 < bot && c.1 .1 + c.1 .3 > top).collect();
        let live = self.drag.as_ref().filter(|d| d.live).map(|d| (d.tile, d.x, d.y));
        let mut last_letter = ' ';
        for (hit, r) in visible {
            let on = self.cur == Some(hit) && live.is_none();
            match hit {
                Hit::Tile(i) => { if live.map(|d| d.0) == Some(i) { continue; } if let Some(t) = tiles.get(i) { self.tile(&mut l, t, r, on, pal::PANEL); } }
                Hit::Recent(i) => {
                    let Some(it) = recents.get(i).cloned() else { continue };
                    if i == 0 { let t = self.label("Recent", 13.0, 600, TEXT); self.put(&mut l, &t, p.0 + self.u(24.0), r.1 - self.u(17.0)); }
                    self.row(&mut l, r, on);
                    let px = self.ui(28.0); let ic = self.icon(&it.name, &it.target, px); draw_scaled(&mut l, w, h, &ic, r.0 + self.u(26.0), r.1 + r.3 / 2.0, px as f32);
                    let t = self.fit(&it.name, 13.0, 400, TEXT, r.2 - self.u(62.0)); self.put(&mut l, &t, r.0 + self.u(48.0), r.1 + r.3 / 2.0);
                }
                Hit::All(i) => {
                    let (n, t) = (self.all[i].name.clone(), self.all[i].target.clone());
                    self.row(&mut l, r, on);
                    let first = |s: &str| s.chars().next().map(|c| if c.is_alphabetic() { c.to_uppercase().next().unwrap_or('#') } else { '#' }).unwrap_or('#');
                    let c = first(&n);
                    if c != last_letter && (i == 0 || first(&self.all[i - 1].name) != c || r.1 <= top) { let g = self.label(&c.to_string(), 12.0, 600, pal::ACCENT2); self.put(&mut l, &g, r.0 + self.u(12.0), r.1 + r.3 / 2.0); }
                    last_letter = c;
                    let px = self.ui(24.0); let ic = self.icon(&n, &t, px); draw_scaled(&mut l, w, h, &ic, r.0 + self.u(48.0), r.1 + r.3 / 2.0, px as f32);
                    let t = self.fit(&n, 13.0, 400, TEXT, r.2 - self.u(90.0)); self.put(&mut l, &t, r.0 + self.u(70.0), r.1 + r.3 / 2.0);
                }
                Hit::Result(i) => {
                    let Some(res) = self.results.get(i).cloned() else { continue };
                    self.row(&mut l, r, on);
                    let px = self.ui(28.0); let cy = r.1 + r.3 / 2.0; let ix = r.0 + self.u(28.0);
                    let (name, detail, kind) = match &res {
                        Res::App(it) => { let ic = self.icon(&it.name, &it.target, px); draw_scaled(&mut l, w, h, &ic, ix, cy, px as f32); (it.name.clone(), String::new(), "App") }
                        Res::Tool(it) => { let ic = self.icon(&it.name, &it.target, px); draw_scaled(&mut l, w, h, &ic, ix, cy, px as f32); (it.name.clone(), String::new(), if it.target.starts_with("ms-settings") { "Setting" } else { "Tool" }) }
                        Res::File(x) => { let ic = self.icon(&x.name, &x.path, px); draw_scaled(&mut l, w, h, &ic, ix, cy, px as f32); (x.name.clone(), x.path.rsplit_once('\\').map(|a| a.0.to_string()).unwrap_or_default(), if x.dir { "Folder" } else { "File" }) }
                        Res::Act(_, n, d, g) => { let gi = self.glyph(*g, 18.0, ACCENT); self.put(&mut l, &gi, ix - gi.w as f32 / 2.0, cy); (n.clone(), d.clone(), "") }
                    };
                    let k = self.label(kind, 11.0, 400, MUTED);
                    let room = r.2 - self.u(74.0) - k.w as f32;
                    let t = self.fit(&name, 13.5, 600, TEXT, room);
                    if detail.is_empty() { self.put(&mut l, &t, r.0 + self.u(52.0), cy); } else { self.put(&mut l, &t, r.0 + self.u(52.0), cy - self.u(9.0)); let d = self.fit(&detail, 11.0, 400, MUTED, room); self.put(&mut l, &d, r.0 + self.u(52.0), cy + self.u(9.0)); }
                    self.put(&mut l, &k, r.0 + r.2 - self.u(12.0) - k.w as f32, cy);
                }
                _ => {}
            }
        }
        // empty states say what to do next
        let empty = match self.view {
            View::Home if tiles.is_empty() => Some("Nothing pinned yet. Open All apps, right-click an app and choose Pin.".to_string()),
            View::All if self.all.is_empty() => Some(if self.all_loaded { "Windows returned no apps.".into() } else { "Reading your apps…".to_string() }),
            View::Results if self.results.is_empty() => { let (n, busy) = files::status(); Some(if self.waiting { "Searching…".into() } else if busy { format!("Nothing yet. Still reading file names ({} so far).", n) } else { "No match. Try another word.".to_string() }) }
            _ => None,
        };
        if let Some(t) = empty { let t = self.fit(&t, 13.0, 400, MUTED, p.2 - self.u(48.0)); self.put(&mut l, &t, p.0 + self.u(24.0), top + self.u(20.0)); }
        for y in (top as i32).max(0)..(bot as i32).min(h) {
            let y0 = y as f32;
            let fade = (((bot - y0) / self.u(14.0)).min(if self.scroll > 0 { (y0 - top + 1.0) / self.u(8.0) } else { 1.0 })).clamp(0.0, 1.0);
            for x in 0..w { let i = (y * w + x) as usize; if l[i] != 0 { f[i] = over(f[i], scale_px(l[i], fade)); } }
        }
        let max = self.max_scroll();
        if max > 0 {
            let (tx, th) = (p.0 + p.2 - self.u(9.0), bot - top - self.u(4.0));
            let k = (th * (bot - top) / self.content_h).max(self.u(28.0));
            self.box_(&mut f, (tx, top + (th - k) * self.scroll as f32 / max as f32, self.u(4.0), k), 2.0, pal::BORDER, 1.0);
        }
        // footer
        let r = self.rect_of(Hit::Cute).unwrap_or_default();
        let on = self.cur == Some(Hit::Cute);
        if on { if self.keys { self.ring(&mut f, r, 10.0, pal::HOVER); } else { self.box_(&mut f, r, 10.0, pal::HOVER, 1.0); } }
        sparkle(&mut f, w, h, r.0 + self.u(20.0), r.1 + r.3 / 2.0, self.u(9.0), rgb(ACCENT), 1.0);
        let t = self.label("CuteTool", 13.0, 600, TEXT); self.put(&mut f, &t, r.0 + self.u(36.0), r.1 + r.3 / 2.0);
        self.button(&mut f, Hit::More, '\u{E712}');
        self.button(&mut f, Hit::Restart, '\u{E777}');
        self.button(&mut f, Hit::Shutdown, '\u{E7E8}');
        let tip = match self.cur { Some(Hit::More) => "Lock, sleep, sign out", Some(Hit::Restart) => "Restart", Some(Hit::Shutdown) => "Shut down", _ => "" };
        if !tip.is_empty() { let t = self.label(tip, 12.0, 400, MUTED); let x = self.rect_of(Hit::More).unwrap_or_default().0; self.put(&mut f, &t, x - self.u(10.0) - t.w as f32, r.1 + r.3 / 2.0); }
        // the tile being dragged, and where it would go
        if let Some((i, x, y)) = live {
            if let Some((r, join)) = self.drop_mark(x, y) { if join { self.ring(&mut f, r, 10.0, pal::PANEL); } else { self.box_(&mut f, r, 1.5, pal::FOCUS, 1.0); } }
            if let Some(t) = tiles.get(i).cloned() { let q = self.u(84.0); let r = (x as f32 - q / 2.0, y as f32 - q / 2.0, q, self.u(82.0)); self.box_(&mut f, r, 10.0, pal::HOVER, 0.96); self.tile(&mut f, &t, r, false, pal::PANEL); }
        }
        // right-click menu
        if let Some(m) = self.menu.take() {
            let r = m.rect;
            self.box_(&mut f, r, 10.0, pal::BORDER, 1.0);
            self.box_(&mut f, (r.0 + s, r.1 + s, r.2 - 2.0 * s, r.3 - 2.0 * s), 9.0, pal::PANEL, 1.0);
            for (i, (g, t, _)) in m.rows.iter().enumerate() {
                let q = (r.0 + self.u(6.0), r.1 + self.u(6.0) + i as f32 * self.u(34.0), r.2 - self.u(12.0), self.u(34.0));
                let on = self.cur == Some(Hit::Menu(i));
                if on { self.box_(&mut f, q, 7.0, pal::HOVER, 1.0); }
                let gi = self.glyph(*g, 14.0, if on { ACCENT } else { MUTED }); self.put(&mut f, &gi, q.0 + self.u(10.0), q.1 + q.3 / 2.0);
                let ti = self.fit(t, 13.0, 400, TEXT, m.w); self.put(&mut f, &ti, q.0 + self.u(36.0), q.1 + q.3 / 2.0);
            }
            self.menu = Some(m);
        }
        f
    }

    pub unsafe fn render(&mut self) {
        if self.bits.is_null() { return; }
        let f = self.compose();
        std::ptr::copy_nonoverlapping(f.as_ptr(), self.bits, f.len());
        self.present();
        if !self.want.is_empty() { SetTimer(self.hwnd, 9, 15, std::ptr::null()); }
    }
    /// Put the drawn picture on screen at the current point of the opening / closing movement.
    unsafe fn present(&mut self) {
        let e = 1.0 - (1.0 - self.t).powi(3);
        let pt = POINT { x: self.x, y: self.y + ((1.0 - e) * self.u(14.0)) as i32 };
        let (sz, src) = (SIZE { cx: self.w, cy: self.h }, POINT::default());
        let bf = BLENDFUNCTION { BlendOp: 0, BlendFlags: 0, SourceConstantAlpha: (255.0 * e) as u8, AlphaFormat: 1 };
        let screen = GetDC(0);
        UpdateLayeredWindow(self.hwnd, screen, &pt, &sz, self.mem_dc, &src, 0, &bf, 2);
        ReleaseDC(0, screen);
    }

    // ---------------------------------------------------------------- open and close
    pub unsafe fn show(&mut self, mon: isize, animate: bool) {
        let t0 = Instant::now();
        self.query.clear(); self.results.clear(); self.found.clear(); self.view = View::Home; self.scroll = 0; self.target = None; self.cur = None; self.keys = false; self.menu = None; self.drag = None; self.waiting = false;
        self.layout(mon);
        self.animate = animate;
        self.shown = true;
        if !animate { self.t = 1.0; }
        else if self.t <= 0.0 { self.t = 0.12; }   // the first frame is already visible; an interrupted closing goes on from where it is
        self.step_at = Instant::now();
        self.render();
        ShowWindow(self.hwnd, 5);
        SetForegroundWindow(self.hwnd);
        self.opened = Some((t0, t0.elapsed().as_micros() as u32));
        if self.t < 1.0 { SetTimer(self.hwnd, 7, 10, std::ptr::null()); }
        files::refresh();
        apps::refresh(self.hwnd, WM_APPS, false);
    }
    pub unsafe fn hide(&mut self) {
        if !self.shown { return; }
        self.shown = false;
        self.drag = None; self.menu = None; self.target = None;
        files::cancel();
        KillTimer(self.hwnd, 8); KillTimer(self.hwnd, 9);
        self.step_at = Instant::now();
        if self.animate && self.t > 0.0 { SetTimer(self.hwnd, 7, 10, std::ptr::null()); } else { self.t = 0.0; KillTimer(self.hwnd, 7); ShowWindow(self.hwnd, 0); }
    }
    /// One step of the opening or closing movement, by the clock: a late timer never makes it longer. False when it is finished.
    pub unsafe fn step(&mut self) -> bool {
        let ms = self.step_at.elapsed().as_secs_f32() * 1000.0;
        self.step_at = Instant::now();
        self.t = if self.shown { (self.t + ms / OPEN_MS).min(1.0) } else { (self.t - ms / CLOSE_MS).max(0.0) };
        self.present();
        if !self.shown && self.t <= 0.0 { ShowWindow(self.hwnd, 0); return false; }
        !(self.shown && self.t >= 1.0)
    }
    pub unsafe fn prepare_snapshot(&mut self, s: f32, wk: RECT) { self.size_to(s, wk, false); self.t = 1.0; }

    pub fn apps_ready(&mut self) -> bool {
        let Some(v) = apps::take() else { return false };
        self.all = v; self.all_loaded = true;
        if self.view == View::Results { self.rebuild(); }
        self.arrange();
        true
    }

    // ---------------------------------------------------------------- search
    pub fn set_query(&mut self, q: String) {
        self.query = q;
        self.menu = None; self.scroll = 0; self.target = None; self.cur = None; self.keys = false;
        if self.query.trim().is_empty() { self.view = View::Home; self.results.clear(); self.found.clear(); self.waiting = false; files::cancel(); self.arrange(); return; }
        self.view = View::Results;
        self.found.clear();
        self.waiting = self.opts.1 && self.query.trim().chars().count() >= 2;
        if self.waiting { files::ask(self.query.trim(), self.hwnd, WM_FILES); }
        self.rebuild();
        self.arrange();
    }
    pub fn files_ready(&mut self) -> bool {
        let Some((q, v)) = files::answer() else { return false };
        if self.view != View::Results || q != self.query.trim() { return false; }
        self.found = v; self.waiting = false;
        let keep = self.cur;
        self.rebuild(); self.arrange();
        if keep.is_some() { self.cur = keep; self.arrange(); }
        true
    }
    fn rebuild(&mut self) {
        let q = self.query.trim().to_lowercase();
        let mut top: Vec<Res> = Vec::new();
        if self.opts.3 { if let Some(v) = query::calc(&self.query) { let t = query::show_number(v); top.push(Res::Act(Act::Copy(t.clone()), format!("= {}", t), "Enter copies the result".into(), '\u{E8EF}')); } }
        let raw = self.query.trim().trim_matches('"').to_string();
        let looks_path = raw.starts_with("\\\\") || raw.contains(":\\") || raw.starts_with('%');
        if looks_path && !raw.starts_with("\\\\") { let e = expand(&raw); if std::path::Path::new(&e).exists() { top.push(Res::Act(Act::Open(Item { name: raw.clone(), target: e.clone(), args: String::new() }), format!("Open {}", raw), e, '\u{E838}')); } }
        else if !raw.contains(' ') && (q.starts_with("http://") || q.starts_with("https://") || q.starts_with("www.")) { let u = if q.starts_with("www.") { format!("https://{}", raw) } else { raw.clone() }; top.push(Res::Act(Act::Open(Item { name: u.clone(), target: u.clone(), args: String::new() }), format!("Open {}", u), "Your browser".into(), '\u{E774}')); }
        let mut hits: Vec<(u32, Res)> = Vec::new();
        for a in &self.all { if let Some(s) = query::score(&a.name.to_lowercase(), &q) { let used = self.hist.uses(&a.target); hits.push((s.saturating_sub(used.min(8) * 8), Res::App(item_of(a)))); } }
        if self.opts.2 {
            for (words, name, target) in query::TOOLS { if let Some(s) = query::tool_score(words, name, &q) { if !self.all.iter().any(|a| a.name.eq_ignore_ascii_case(name)) { hits.push((s, Res::Tool(Item { name: name.to_string(), target: target.to_string(), args: String::new() }))); } } }
            for (words, name, page) in CUTE_PAGES { if q.chars().count() >= 3 { if let Some(s) = query::tool_score(words, name, &q) { if s < 400 { hits.push((s + 60, Res::Act(Act::Cute(page), format!("{} in CuteTool", name), String::new(), '\u{E90F}'))); } } } }
            if q.chars().count() >= 4 {
                for (words, name, act, g) in [("lock computer", "Lock this PC", Act::Lock, '\u{E72E}'), ("sleep suspend", "Sleep", Act::Sleep, '\u{E708}'), ("sign out logout logoff", "Sign out", Act::SignOut, '\u{F3B1}'), ("restart reboot", "Restart this PC", Act::Restart, '\u{E777}'), ("shutdown shut down power off", "Shut down this PC", Act::Shutdown, '\u{E7E8}'),
                    ("clear clipboard empty", "Clear the clipboard", Act::ClearClipboard, '\u{E77F}'), ("clipboard history", "Clipboard history", Act::ClipboardHistory, '\u{E77F}')] {
                    if words.split(' ').any(|w| w.starts_with(&q)) || name.to_lowercase().starts_with(&q) || words.starts_with(&q) { hits.push((60, Res::Act(act, name.into(), String::new(), g))); }
                }
            }
        }
        hits.sort_by_key(|h| h.0);
        // near misses (typing errors) only fill in when nothing matched properly
        let good = hits.iter().any(|h| h.0 < 400);
        self.results = top;
        self.results.extend(hits.into_iter().filter(|h| !good || h.0 < 400).take(40).map(|h| h.1));
        self.results.extend(self.found.iter().cloned().map(Res::File));
    }

    // ---------------------------------------------------------------- keyboard
    fn see(&mut self, h: Hit) {
        let Some(c) = self.cells.iter().find(|c| c.0 == h).copied() else { return };
        if !c.2 { return; }
        let (t, b) = self.area();
        let (y0, y1) = (c.1 .1, c.1 .1 + c.1 .3);
        if y0 < self.scroll as f32 { self.scroll = (y0 - if matches!(h, Hit::Recent(0 | 1)) { self.u(38.0) } else { 0.0 }) as i32; } else if y1 > self.scroll as f32 + (b - t) - self.u(8.0) { self.scroll = (y1 - (b - t) + self.u(10.0)) as i32; }
        self.scroll = self.scroll.clamp(0, self.max_scroll());
        self.target = None;
    }
    /// Arrow keys: the nearest cell in that direction.
    fn arrow(&mut self, dx: i32, dy: i32) {
        self.keys = true;
        if let Some(m) = &self.menu { let n = m.rows.len(); let i = match self.cur { Some(Hit::Menu(i)) => (i as i32 + dy).rem_euclid(n as i32) as usize, _ => if dy < 0 { n - 1 } else { 0 } }; self.cur = Some(Hit::Menu(i)); return; }
        let list: Vec<(Hit, Rc)> = self.cells.iter().map(|c| (c.0, self.at(c))).collect();
        let Some(from) = self.cur.and_then(|h| list.iter().find(|c| c.0 == h)).map(|c| c.1) else {
            self.cur = self.cells.iter().find(|c| c.2).or(self.cells.first()).map(|c| c.0); if let Some(h) = self.cur { self.see(h); } return;
        };
        let mid = |r: Rc| (r.0 + r.2 / 2.0, r.1 + r.3 / 2.0);
        let (cx, cy) = mid(from);
        let mut best: Option<(f32, Hit)> = None;
        for (h, r) in &list {
            if Some(*h) == self.cur { continue; }
            let (x, y) = mid(*r);
            let (along, across) = if dx != 0 { ((x - cx) * dx as f32, (y - cy).abs()) } else { ((y - cy) * dy as f32, ((r.0 - cx).max(cx - r.0 - r.2)).max(0.0)) };
            if along < self.u(6.0) || (dx != 0 && across > self.u(20.0)) { continue; }
            let d = along + across * 3.0;
            if best.map(|b| d < b.0).unwrap_or(true) { best = Some((d, *h)); }
        }
        if let Some((_, h)) = best { self.cur = Some(h); self.see(h); }
    }
    fn tab(&mut self, back: bool) {
        // Tab goes from part to part: search, page, buttons
        self.keys = true; self.menu = None;
        let part = |h: Hit| match h { Hit::Search => 0, Hit::AllApps | Hit::Back => 1, Hit::Tile(_) | Hit::All(_) | Hit::Result(_) => 2, Hit::Recent(_) => 3, Hit::Cute => 4, _ => 5 };
        let mut parts: Vec<(i32, Hit)> = Vec::new();
        for c in &self.cells { let p = part(c.0); if !parts.iter().any(|x| x.0 == p) { parts.push((p, c.0)); } }
        parts.sort_by_key(|p| p.0);
        let now = self.cur.map(part).unwrap_or(0);
        let i = parts.iter().position(|p| p.0 == now).unwrap_or(0) as i32;
        let h = parts[(i + if back { -1 } else { 1 }).rem_euclid(parts.len() as i32) as usize].1;
        self.cur = Some(h); self.see(h);
    }
    /// A key was pressed. Returns something to do, if it chose something.
    pub fn key(&mut self, vk: usize, ctrl: bool, shift: bool) -> Option<Act> {
        match vk {
            0x1B => { if self.menu.take().is_some() { self.cur = None; } else if !self.query.is_empty() { self.set_query(String::new()); } else if self.view != View::Home { self.go(View::Home); } else { unsafe { self.hide(); } } }
            0x25 if self.query.is_empty() || self.menu.is_some() => self.arrow(-1, 0), 0x27 if self.query.is_empty() || self.menu.is_some() => self.arrow(1, 0),
            0x26 => self.arrow(0, -1), 0x28 => self.arrow(0, 1), 0x09 => self.tab(shift),
            0x21 | 0x22 => { let (t, b) = self.area(); let d = ((b - t) * 0.9) as i32; self.scroll = (self.scroll + if vk == 0x21 { -d } else { d }).clamp(0, self.max_scroll()); self.target = None; }
            0x24 | 0x23 if self.query.is_empty() => { let c: Vec<Hit> = self.cells.iter().filter(|c| c.2).map(|c| c.0).collect(); self.keys = true; if let Some(h) = if vk == 0x24 { c.first() } else { c.last() } { self.cur = Some(*h); self.see(*h); } }
            0x5D => self.open_menu(None), 0x79 if shift => self.open_menu(None),
            0x2E if self.query.is_empty() => if let Some(Hit::Tile(i)) = self.cur { if let Some(Tile::App(p)) = self.tiles().get(i) { return Some(Act::Unpin(self.pins[*p].item.target.clone())); } },
            0x0D => { let h = self.cur?; return self.choose(h, ctrl && shift); }
            0x43 if ctrl => if let Some(Hit::Result(i)) = self.cur { return match self.results.get(i) { Some(Res::File(f)) => Some(Act::Copy(f.path.clone())), Some(Res::Act(Act::Copy(t), ..)) => Some(Act::Copy(t.clone())), _ => None }; },
            _ => {}
        }
        None
    }
    fn go(&mut self, v: View) { self.view = v; self.scroll = 0; self.target = None; self.cur = None; self.menu = None; self.arrange(); }

    /// Mouse click or Enter on a cell. Moving around inside the menu happens here; everything else is returned.
    pub fn choose(&mut self, h: Hit, admin: bool) -> Option<Act> {
        let open = |i: Item| if admin { Act::Admin(i) } else { Act::Open(i) };
        if let Hit::Menu(i) = h { let m = self.menu.take()?; self.cur = None; return m.rows.get(i).map(|r| r.2.clone()); }
        self.menu = None;
        match h {
            Hit::Tile(i) => match self.tiles().get(i)?.clone() { Tile::App(p) => Some(open(self.pins[p].item.clone())), Tile::Folder(n, _) => { let k = self.keys; self.go(View::Folder(n)); if k { self.arrow(0, 1); } None } },
            Hit::Recent(i) => self.recents().get(i).cloned().map(open),
            Hit::All(i) => self.all.get(i).map(|a| open(item_of(a))),
            Hit::Result(i) => match self.results.get(i)?.clone() { Res::App(it) | Res::Tool(it) => Some(open(it)), Res::File(f) => Some(open(Item { name: f.name, target: f.path, args: String::new() })), Res::Act(a, ..) => Some(a) },
            Hit::AllApps => { let k = self.keys; self.go(View::All); if k { self.arrow(0, 1); } None }
            Hit::Back => { self.go(View::Home); None }
            Hit::Cute => Some(Act::Cute("")), Hit::More => { self.open_power(); None }
            Hit::Restart => Some(Act::Restart), Hit::Shutdown => Some(Act::Shutdown), Hit::Search | Hit::Menu(_) => None,
        }
    }

    // ---------------------------------------------------------------- right-click menu
    fn show_menu(&mut self, x: f32, y: f32, rows: Vec<(char, String, Act)>) {
        if rows.is_empty() { return; }
        let mut w = 0f32;
        for r in &rows { w = w.max(self.label(&r.1, 13.0, 400, TEXT).w as f32); }
        let w = w.min(self.u(260.0));
        let (mw, mh) = (w + self.u(64.0), rows.len() as f32 * self.u(34.0) + self.u(12.0));
        let p = self.panel();
        let g = self.u(6.0);
        self.menu = Some(Menu { rect: (x.min(p.0 + p.2 - mw - g).max(p.0 + g), y.min(p.1 + p.3 - mh - g).max(p.1 + g), mw, mh), rows, w });
        self.cur = if self.keys { Some(Hit::Menu(0)) } else { None };
    }
    fn open_power(&mut self) {
        let r = self.rect_of(Hit::More).unwrap_or_default();
        self.show_menu(r.0 - self.u(60.0), r.1 - self.u(120.0), vec![('\u{E72E}', "Lock".into(), Act::Lock), ('\u{E708}', "Sleep".into(), Act::Sleep), ('\u{F3B1}', "Sign out".into(), Act::SignOut)]);
    }
    pub fn open_menu(&mut self, at: Option<(i32, i32)>) {
        let h = match at { Some((x, y)) => { self.menu = None; self.keys = false; self.hit(x, y) } None => { self.keys = true; self.cur } };
        let Some(h) = h else { return };
        self.cur = Some(h);
        let r = self.rect_of(h).unwrap_or_default();
        let (x, y) = at.map(|p| (p.0 as f32, p.1 as f32)).unwrap_or((r.0 + r.2 * 0.3, r.1 + r.3 * 0.7));
        let mut v: Vec<(char, String, Act)> = Vec::new();
        let (item, file) = match h {
            Hit::Tile(i) => match self.tiles().get(i) { Some(Tile::App(p)) => (Some(self.pins[*p].item.clone()), false), _ => (None, false) },
            Hit::Recent(i) => (self.recents().get(i).cloned(), false), Hit::All(i) => (self.all.get(i).map(item_of), false),
            Hit::Result(i) => match self.results.get(i) { Some(Res::App(it) | Res::Tool(it)) => (Some(it.clone()), false), Some(Res::File(f)) => (Some(Item { name: f.name.clone(), target: f.path.clone(), args: String::new() }), true), Some(Res::Act(Act::Copy(t), ..)) => { v.push(('\u{E8C8}', "Copy".into(), Act::Copy(t.clone()))); (None, false) } _ => (None, false) },
            Hit::Search => { if !self.query.is_empty() { v.push(('\u{E8C8}', "Copy".into(), Act::Copy(self.query.clone()))); } (None, false) }
            _ => (None, false),
        };
        if let Some(it) = item {
            let packaged = it.target.contains('!'); let uri = it.target.contains(':') && !it.target.contains(":\\") && !it.target.starts_with("shell:");
            let pinned = self.pins.iter().any(|p| same(&p.item.target, &it.target));
            v.push(('\u{E8A7}', "Open".into(), Act::Open(it.clone())));
            let low = it.target.to_lowercase();
            if !packaged && !uri && (!file || [".exe", ".bat", ".cmd", ".msi", ".msc", ".lnk"].iter().any(|e| low.ends_with(e))) { v.push(('\u{E7EF}', "Run as administrator".into(), Act::Admin(it.clone()))); }
            if !uri && (file || apps::location(&it.name, &it.target).is_some()) { v.push(('\u{E838}', "Open file location".into(), Act::Location(it.clone()))); }
            if file { v.push(('\u{E8C8}', "Copy path".into(), Act::Copy(it.target.clone()))); }
            if pinned { v.push(('\u{E77A}', "Unpin".into(), Act::Unpin(it.target.clone()))); } else { v.push(('\u{E718}', "Pin".into(), Act::Pin(it.clone()))); }
            if matches!(self.view, View::Folder(_)) { v.push(('\u{E8DE}', "Take out of the folder".into(), Act::TakeOut(it.target.clone()))); }
            if matches!(h, Hit::Recent(_)) { v.push(('\u{E711}', "Remove from recent".into(), Act::Forget(it.target.clone()))); v.push(('\u{E74D}', "Clear recent apps".into(), Act::ForgetAll)); }
            else if it.target.starts_with("shell:AppsFolder") { v.push(('\u{E74D}', "Uninstall".into(), Act::Uninstall)); }
        }
        if matches!(h, Hit::Tile(_)) { v.push(('\u{E70F}', "Edit pinned apps".into(), Act::EditPins)); }
        self.show_menu(x, y, v);
    }

    // ---------------------------------------------------------------- pins
    pub fn pin(&mut self, it: Item) { if !self.pins.iter().any(|p| same(&p.item.target, &it.target)) { self.pins.push(Pin { item: it, folder: String::new() }); self.save_pins(); } self.arrange(); }
    pub fn unpin(&mut self, target: &str) { self.pins.retain(|p| !same(&p.item.target, target)); self.tidy(); }
    pub fn take_out(&mut self, target: &str) { for p in self.pins.iter_mut() { if same(&p.item.target, target) { p.folder.clear(); } } self.tidy(); }
    fn tidy(&mut self) { if let View::Folder(f) = &self.view { if !self.pins.iter().any(|p| p.folder == *f) { self.view = View::Home; } } self.cur = None; self.save_pins(); self.arrange(); }
    pub fn record(&mut self, it: &Item) { if self.opts.0 { self.hist.add(&it.name, &it.target, &it.args); } }
    pub fn forget(&mut self, target: Option<&str>) { self.hist.forget(target); self.cur = None; self.arrange(); }

    pub fn press(&mut self, x: i32, y: i32) { self.keys = false; if self.menu.is_none() { if let Some(Hit::Tile(i)) = self.hit(x, y) { self.drag = Some(Drag { tile: i, x, y, live: false }); } } }
    /// Mouse button released. True when it ended a drag (so it is not a click).
    pub fn release(&mut self, x: i32, y: i32) -> bool {
        let Some(d) = self.drag.take() else { return false };
        if !d.live { return false; }
        self.drop_tile(d.tile, x, y);
        self.cur = None; self.arrange();
        true
    }
    pub fn close_menu(&mut self) -> bool { let m = self.menu.take().is_some(); if m { self.cur = None; } m }
    /// The tile under a point and whether the middle (join) or a side (move) is meant.
    fn drop_at(&self, x: i32, y: i32) -> Option<(usize, bool, bool)> {
        let Some(Hit::Tile(i)) = self.hit(x, y) else { return None };
        let r = self.rect_of(Hit::Tile(i))?;
        let k = (x as f32 - r.0) / r.2;
        Some((i, k > 0.28 && k < 0.72 && self.view == View::Home, k >= 0.5))
    }
    fn drop_mark(&self, x: i32, y: i32) -> Option<(Rc, bool)> {
        if self.hit(x, y) == Some(Hit::Back) { return self.rect_of(Hit::Back).map(|r| (r, true)); }
        let (i, join, after) = self.drop_at(x, y)?;
        let src = self.drag.as_ref()?.tile;
        if i == src { return None; }
        let r = self.rect_of(Hit::Tile(i))?;
        let t = self.tiles();
        if join && matches!(t.get(src), Some(Tile::App(_))) { return Some(((r.0 + self.u(3.0), r.1, r.2 - self.u(6.0), r.3 - self.u(2.0)), true)); }
        Some(((if after { r.0 + r.2 } else { r.0 } - self.u(1.5), r.1 + self.u(8.0), self.u(3.0), r.3 - self.u(18.0)), false))
    }
    fn drop_tile(&mut self, src: usize, x: i32, y: i32) {
        let t = self.tiles();
        let Some(from) = t.get(src).cloned() else { return };
        if self.hit(x, y) == Some(Hit::Back) { if let Tile::App(p) = from { self.pins[p].folder.clear(); self.tidy(); } return; }
        let Some((i, join, after)) = self.drop_at(x, y) else { return };
        if i == src { return; }
        if join {
            if let Tile::App(p) = from {
                let name = match &t[i] { Tile::Folder(n, _) => n.clone(), Tile::App(q) => { let mut k = 1; let n = loop { let n = if k == 1 { "Folder".to_string() } else { format!("Folder {}", k) }; if !self.pins.iter().any(|x| x.folder == n) { break n; } k += 1; }; self.pins[*q].folder = n.clone(); n } };
                // the moved app goes behind the others of that folder
                let mut pin = self.pins.remove(p); pin.folder = name.clone();
                let at = self.pins.iter().rposition(|x| x.folder == name).map(|a| a + 1).unwrap_or(self.pins.len());
                self.pins.insert(at, pin); self.save_pins();
                return;
            }
        }
        // move: rebuild the list in the new tile order; pins of other folders stay where they are
        let ids = |t: &Tile| match t { Tile::App(p) => vec![*p], Tile::Folder(_, l) => l.clone() };
        let mut order: Vec<usize> = (0..t.len()).filter(|k| *k != src).collect();
        let pos = order.iter().position(|k| *k == i).unwrap_or(0) + after as usize;
        order.insert(pos, src);
        let shown: Vec<usize> = order.iter().flat_map(|k| ids(&t[*k])).collect();
        let rest: Vec<usize> = (0..self.pins.len()).filter(|k| !shown.contains(k)).collect();
        self.pins = shown.into_iter().chain(rest).map(|k| self.pins[k].clone()).collect();
        self.save_pins();
    }
    #[cfg(test)]
    pub fn folder_names(&self) -> Vec<(String, String)> { self.pins.iter().map(|p| (p.item.name.clone(), p.folder.clone())).collect() }
}

/// CuteTool pages that can be opened straight from the search: (words, name, page id).
const CUTE_PAGES: &[(&str, &str, &str)] = &[("overview home status", "Overview", "overview"), ("system monitor sensors temperature", "System Monitor", "monitor"), ("now playing media music bar", "Now Playing", "nowplaying"), ("cuteshell start taskbar", "CuteShell", "cuteshell"),
    ("themes colours colors windows", "App Themes", "appthemes"), ("threadboost games boost", "ThreadBoost", "threadboost"), ("display resolution cru", "Display Presets", "display"), ("equalizer eq audio", "Equalizer", "audio"), ("network adapter latency", "Network", "network"), ("discord status presence rpc", "Discord Status", "rpc"), ("wallpaper background", "Wallpaper", "wallpaper")];

/// shutdown.exe, the standard Windows command. Programs with unsaved work may still ask before closing: nothing is forced.
pub unsafe fn power(restart: bool) {
    let (e, a, op) = (wide("shutdown.exe"), wide(if restart { "/r /t 0" } else { "/s /t 0" }), wide("open"));
    ShellExecuteW(0, op.as_ptr(), e.as_ptr(), a.as_ptr(), std::ptr::null(), 0);
}
