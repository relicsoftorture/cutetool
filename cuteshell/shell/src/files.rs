// Start menu file search: when the index is read, and searching it without holding up the menu.
//   - the whole index (user folders, program folders, fixed and removable drives) is read once, 20 seconds after sign-in, on a
//     background-priority thread that waits while a game is in front. It is read again only when Start opens and it is over 6 hours old.
//   - the user's own folders are read again when Start opens (at most every 60 seconds), so a file saved a moment ago is found.
// Nothing runs while Start stays closed. Windows Search is not used. Only names are read, never contents.
use crate::index::{self, Found, Index};
use crate::win::*;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Condvar, Mutex};
use std::time::{Duration, Instant};

const MAX_RESULTS: usize = 200;
const MAX_FILES: usize = 1_500_000;

struct Store { all: Arc<Index>, near: Arc<Index>, all_at: Option<Instant>, near_at: Option<Instant> }
static STORE: Mutex<Option<Store>> = Mutex::new(None);
static BUSY_ALL: AtomicBool = AtomicBool::new(false);
static BUSY_NEAR: AtomicBool = AtomicBool::new(false);
static COUNT: AtomicU64 = AtomicU64::new(0);

fn store<R>(f: impl FnOnce(&mut Store) -> R) -> R {
    let mut g = STORE.lock().unwrap_or_else(|e| e.into_inner());
    f(g.get_or_insert_with(|| Store { all: Arc::new(Index::default()), near: Arc::new(Index::default()), all_at: None, near_at: None }))
}
fn background() { unsafe { SetThreadPriority(GetCurrentThread(), 0x0001_0000); } }   // THREAD_MODE_BACKGROUND_BEGIN: low CPU, disk and memory priority

fn env_dirs(keys: &[(&str, &str)]) -> Vec<PathBuf> {
    let mut v: Vec<PathBuf> = Vec::new();
    for (k, sub) in keys { if let Ok(b) = std::env::var(k) { let p = if sub.is_empty() { PathBuf::from(b) } else { PathBuf::from(b).join(sub) }; if p.is_dir() && !v.contains(&p) { v.push(p); } } }
    v
}
fn near_roots() -> Vec<PathBuf> {
    env_dirs(&[("USERPROFILE", "Desktop"), ("USERPROFILE", "Downloads"), ("USERPROFILE", "Documents"), ("USERPROFILE", "Pictures"), ("USERPROFILE", "Videos"), ("USERPROFILE", "Music"), ("USERPROFILE", "OneDrive"), ("PUBLIC", "Desktop")])
}
fn all_roots() -> Vec<PathBuf> {
    let mut v = env_dirs(&[("ProgramFiles", ""), ("ProgramFiles(x86)", ""), ("ProgramData", ""), ("LOCALAPPDATA", ""), ("APPDATA", ""), ("PUBLIC", ""), ("USERPROFILE", "")]);
    let mask = unsafe { GetLogicalDrives() };
    for n in 0..26u8 {
        if mask & (1 << n) == 0 { continue; }
        let r = format!("{}:\\", (b'A' + n) as char); let w = wide(&r);
        if matches!(unsafe { GetDriveTypeW(w.as_ptr()) }, 2 | 3) { v.push(PathBuf::from(r)); }   // removable and fixed; network and optical drives can hang
    }
    v
}

/// Wait while a game or video is fullscreen: reading the disk is never worth a frame.
fn pauser(count: bool) -> impl FnMut(&Index) -> bool {
    let mut n = 0u32;
    move |ix| { n += 1; if n % 128 == 0 { if count { COUNT.store(ix.len() as u64, Ordering::Relaxed); } while unsafe { fullscreen_busy() } { std::thread::sleep(Duration::from_secs(5)); } } false }
}

/// Agent start: read everything once, a little after sign-in.
pub fn start_indexer(delay: Duration) {
    if BUSY_ALL.swap(true, Ordering::SeqCst) { return; }
    let r = std::thread::Builder::new().name("CuteShell file index".into()).spawn(move || {
        std::thread::sleep(delay);
        background();
        let t = Instant::now();
        let near = index::build(&near_roots(), 200_000, 24, &mut pauser(true)); store(|s| { s.near = Arc::new(near); s.near_at = Some(Instant::now()); });
        let ix = index::build(&all_roots(), MAX_FILES, 40, &mut pauser(true));
        log(&format!("file index: {} names, {:.1} MB, read in {:.1} s", ix.len(), ix.bytes() as f64 / 1048576.0, t.elapsed().as_secs_f32()));
        COUNT.store(ix.len() as u64, Ordering::Relaxed);
        store(|s| { s.all = Arc::new(ix); s.all_at = Some(Instant::now()); });
        BUSY_ALL.store(false, Ordering::SeqCst);
        again();
    });
    if r.is_err() { BUSY_ALL.store(false, Ordering::SeqCst); }
}

/// Start opened.
pub fn refresh() {
    let (all_old, near_old) = store(|s| (s.all_at.map(|t| t.elapsed() > Duration::from_secs(6 * 3600)).unwrap_or(false), s.near_at.map(|t| t.elapsed() > Duration::from_secs(60)).unwrap_or(false)));
    if all_old { start_indexer(Duration::ZERO); return; }
    if !near_old || BUSY_ALL.load(Ordering::SeqCst) || BUSY_NEAR.swap(true, Ordering::SeqCst) { return; }
    let r = std::thread::Builder::new().name("CuteShell recent files".into()).spawn(|| {
        background();
        let ix = index::build(&near_roots(), 200_000, 24, &mut pauser(false));
        store(|s| { s.near = Arc::new(ix); s.near_at = Some(Instant::now()); });
        BUSY_NEAR.store(false, Ordering::SeqCst);
        again();
    });
    if r.is_err() { BUSY_NEAR.store(false, Ordering::SeqCst); }
}

/// (names known so far, first read still running)
pub fn status() -> (usize, bool) { (COUNT.load(Ordering::Relaxed) as usize, BUSY_ALL.load(Ordering::SeqCst) && store(|s| s.all_at.is_none())) }

// ---------------------------------------------------------------- searching on a worker thread
// The menu asks and goes on drawing. A newer question ends the running search. The answer is posted to the menu's window.
struct Ask { q: String, hwnd: HWND, msg: u32 }
static ASK: Mutex<Option<Ask>> = Mutex::new(None);
static WAKE: Condvar = Condvar::new();
static GEN: AtomicU64 = AtomicU64::new(0);
static ANSWER: Mutex<Option<(String, Vec<Found>)>> = Mutex::new(None);
static LAST: Mutex<Option<(String, HWND, u32)>> = Mutex::new(None);
static WORKER: AtomicBool = AtomicBool::new(false);

pub fn search_now(q: &str, stop: &dyn Fn() -> bool) -> Vec<Found> {
    let (all, near) = store(|s| (s.all.clone(), s.near.clone()));
    let mut v = near.search(q, MAX_RESULTS, stop);
    let have: std::collections::HashSet<String> = v.iter().map(|f| f.path.to_lowercase()).collect();
    v.extend(all.search(q, MAX_RESULTS, stop).into_iter().filter(|f| !have.contains(&f.path.to_lowercase())));
    v.sort_by_key(|f| (f.score, f.name.len()));
    v.truncate(MAX_RESULTS);
    v.retain(|f| std::path::Path::new(&f.path).exists());   // deleted since it was read
    v
}
pub fn ask(q: &str, hwnd: HWND, msg: u32) {
    GEN.fetch_add(1, Ordering::SeqCst);
    *LAST.lock().unwrap_or_else(|e| e.into_inner()) = Some((q.to_string(), hwnd, msg));
    *ASK.lock().unwrap_or_else(|e| e.into_inner()) = Some(Ask { q: q.to_string(), hwnd, msg });
    if !WORKER.swap(true, Ordering::SeqCst) && std::thread::Builder::new().name("CuteShell search".into()).spawn(worker).is_err() { WORKER.store(false, Ordering::SeqCst); }
    WAKE.notify_one();
}
pub fn cancel() { GEN.fetch_add(1, Ordering::SeqCst); *LAST.lock().unwrap_or_else(|e| e.into_inner()) = None; *ASK.lock().unwrap_or_else(|e| e.into_inner()) = None; }
fn again() { let l = LAST.lock().unwrap_or_else(|e| e.into_inner()).clone(); if let Some((q, h, m)) = l { ask(&q, h, m); } }   // the index got newer while a search is on screen
pub fn answer() -> Option<(String, Vec<Found>)> { ANSWER.lock().unwrap_or_else(|e| e.into_inner()).take() }
fn worker() {
    loop {
        let a = { let mut g = ASK.lock().unwrap_or_else(|e| e.into_inner()); loop { if let Some(a) = g.take() { break a; } g = WAKE.wait(g).unwrap_or_else(|e| e.into_inner()); } };
        let mine = GEN.load(Ordering::SeqCst);
        let v = search_now(&a.q, &|| GEN.load(Ordering::SeqCst) != mine);
        if GEN.load(Ordering::SeqCst) != mine { continue; }
        *ANSWER.lock().unwrap_or_else(|e| e.into_inner()) = Some((a.q, v));
        unsafe { PostMessageW(a.hwnd, a.msg, 0, 0); }
    }
}
