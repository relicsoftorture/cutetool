// CuteShell filesystem search index.
// Indexes all accessible file names on local fixed/removable volumes without reading file contents.
// The walker is detached, below-normal/background priority, and skips Windows-managed high-churn stores.
use crate::win::{wide, GetDriveTypeW, GetLogicalDrives, GetCurrentThread, SetThreadPriority};
use std::collections::HashSet;
use std::path::{Path, PathBuf};
use std::sync::{
    atomic::{AtomicBool, Ordering},
    Mutex, OnceLock, RwLock,
};
use std::time::{Duration, Instant};

const MAX_RESULTS: usize = 1000;
const BATCH_SIZE: usize = 128;
const PRIORITY_RESCAN_INTERVAL: Duration = Duration::from_secs(8);

#[derive(Clone, Debug)]
pub struct FileEntry {
    pub name: String,
    pub path: String,
    search_name: String,
}

#[derive(Default)]
struct Index {
    entries: Vec<FileEntry>,
    seen_paths: HashSet<String>,
    generation: u64,
    active_scans: usize,
}

static INDEX: OnceLock<RwLock<Index>> = OnceLock::new();
static STARTED: AtomicBool = AtomicBool::new(false);
static LAST_PRIORITY_SCAN: OnceLock<Mutex<Option<Instant>>> = OnceLock::new();

fn index() -> &'static RwLock<Index> {
    INDEX.get_or_init(|| RwLock::new(Index::default()))
}

fn begin_scan() {
    if let Ok(mut g) = index().write() {
        g.active_scans = g.active_scans.saturating_add(1);
    }
}

fn finish_scan() {
    if let Ok(mut g) = index().write() {
        g.active_scans = g.active_scans.saturating_sub(1);
        g.generation = g.generation.wrapping_add(1);
    }
}

fn mark_priority_scan_now() {
    let last = LAST_PRIORITY_SCAN.get_or_init(|| Mutex::new(None));
    if let Ok(mut g) = last.lock() {
        *g = Some(Instant::now());
    }
}

fn set_background_priority() {
    // THREAD_MODE_BACKGROUND_BEGIN lowers CPU, memory and I/O scheduling priority
    // for this worker. It exits when the indexer thread exits.
    unsafe {
        let _ = SetThreadPriority(GetCurrentThread(), 0x0001_0000);
    }
}

/// Start the initial background index. Safe to call more than once.
pub fn start_indexer() {
    if STARTED.compare_exchange(false, true, Ordering::AcqRel, Ordering::Acquire).is_err() {
        return;
    }
    mark_priority_scan_now();
    begin_scan();
    let spawned = std::thread::Builder::new()
        .name("CuteShell file index".into())
        .spawn(|| {
            set_background_priority();
            let mut roots = priority_roots();
            roots.extend(local_drive_roots());
            scan_roots(dedupe_roots(roots));
            finish_scan();
        });
    if spawned.is_err() {
        finish_scan();
        STARTED.store(false, Ordering::Release);
    }
}

/// Recheck common app/user locations when Start opens, so newly installed programs
/// (for example OBS under Program Files) appear even if the first full scan predates
/// their installation. Throttled to avoid repeated directory walks.
pub fn refresh_priority_roots() {
    start_indexer();
    // The full-drive scan already visits these locations first. Never pile up refresh scans.
    if status().1 { return; }
    let last = LAST_PRIORITY_SCAN.get_or_init(|| Mutex::new(None));
    let due = if let Ok(mut g) = last.lock() {
        let now = Instant::now();
        let due = g.map(|t| now.duration_since(t) >= PRIORITY_RESCAN_INTERVAL).unwrap_or(true);
        if due { *g = Some(now); }
        due
    } else {
        false
    };
    if !due { return; }

    begin_scan();
    let spawned = std::thread::Builder::new()
        .name("CuteShell priority file refresh".into())
        .spawn(|| {
            set_background_priority();
            scan_roots(priority_roots());
            finish_scan();
        });
    if spawned.is_err() {
        finish_scan();
    }
}

pub fn status() -> (usize, bool, u64) {
    match index().read() {
        Ok(g) => (g.entries.len(), g.active_scans > 0, g.generation),
        Err(e) => {
            let g = e.into_inner();
            (g.entries.len(), g.active_scans > 0, g.generation)
        }
    }
}

pub fn generation() -> u64 {
    status().2
}

/// Search indexed file names. Results are ranked and capped, but the UI can scroll
/// through the complete returned set. A two-character minimum prevents broad one-letter
/// queries from making the Start menu sluggish while the drive index is large.
pub fn search(query: &str) -> Vec<FileEntry> {
    let q = query.trim().to_lowercase();
    if q.chars().count() < 2 { return Vec::new(); }

    let guard = match index().read() {
        Ok(g) => g,
        Err(e) => e.into_inner(),
    };

    let mut hits: Vec<(u8, usize)> = Vec::new();
    for (i, entry) in guard.entries.iter().enumerate() {
        let n = entry.search_name.as_str();
        let rank = if n.starts_with(&q) {
            Some(0)
        } else if n.split(|c: char| !c.is_alphanumeric()).any(|part| part.starts_with(&q)) {
            Some(1)
        } else if n.contains(&q) {
            Some(2)
        } else {
            None
        };
        if let Some(rank) = rank {
            hits.push((rank, i));
        }
    }

    hits.sort_unstable_by(|a, b| {
        a.0.cmp(&b.0)
            .then(guard.entries[a.1].name.len().cmp(&guard.entries[b.1].name.len()))
            .then(guard.entries[a.1].path.len().cmp(&guard.entries[b.1].path.len()))
    });
    hits.truncate(MAX_RESULTS);
    hits.into_iter().map(|(_, i)| guard.entries[i].clone()).collect()
}

fn priority_roots() -> Vec<PathBuf> {
    let mut roots = Vec::new();
    for key in [
        "ProgramFiles",
        "ProgramFiles(x86)",
        "ProgramW6432",
        "ProgramData",
        "LOCALAPPDATA",
        "APPDATA",
        "USERPROFILE",
        "PUBLIC",
    ] {
        if let Ok(value) = std::env::var(key) {
            let path = PathBuf::from(value);
            if path.is_dir() { roots.push(path); }
        }
    }
    dedupe_roots(roots)
}

fn local_drive_roots() -> Vec<PathBuf> {
    let mut roots = Vec::new();
    let mask = unsafe { GetLogicalDrives() };
    for n in 0..26 {
        if mask & (1u32 << n) == 0 { continue; }
        let letter = (b'A' + n as u8) as char;
        let root = format!("{}:\\", letter);
        let wide_root = wide(&root);
        let kind = unsafe { GetDriveTypeW(wide_root.as_ptr()) };
        // DRIVE_REMOVABLE=2, DRIVE_FIXED=3. Avoid network and optical devices,
        // which can stall a shell search when disconnected or slow.
        if kind == 2 || kind == 3 {
            roots.push(PathBuf::from(root));
        }
    }
    dedupe_roots(roots)
}

fn dedupe_roots(roots: Vec<PathBuf>) -> Vec<PathBuf> {
    let mut seen = HashSet::new();
    roots.into_iter().filter(|p| seen.insert(path_key(p))).collect()
}

fn path_key(path: &Path) -> String {
    path.to_string_lossy().replace('/', "\\").trim_end_matches('\\').to_lowercase()
}

fn should_skip_dir(path: &Path) -> bool {
    let key = path_key(path);
    let leaf = path.file_name().map(|s| s.to_string_lossy().to_lowercase()).unwrap_or_default();

    if matches!(leaf.as_str(),
        "$recycle.bin" | "system volume information" | "config.msi" | "$extend"
    ) {
        return true;
    }

    // Large OS servicing/security caches contain huge numbers of files that are not useful
    // in Start search. Other Windows and Program Files directories remain searchable.
    const SKIP_SUBTREES: &[&str] = &[
        "\\windows\\winsxs",
        "\\windows\\softwaredistribution",
        "\\windows\\installer",
        "\\windows\\system32\\config",
        "\\windows\\system32\\driverstore",
        "\\windows\\system32\\catroot2",
        "\\windows\\logs",
        "\\windows\\prefetch",
        "\\windows\\temp",
        "\\programdata\\microsoft\\windows defender",
        "\\appdata\\local\\temp",
    ];
    SKIP_SUBTREES.iter().any(|part| key.contains(part))
}

fn scan_roots(roots: Vec<PathBuf>) {
    let mut visited_dirs = HashSet::new();
    for root in roots {
        if root.is_dir() {
            walk(root, &mut visited_dirs);
        }
    }
}

fn walk(root: PathBuf, visited_dirs: &mut HashSet<String>) {
    let mut stack = vec![root];
    let mut batch: Vec<FileEntry> = Vec::with_capacity(BATCH_SIZE);

    while let Some(dir) = stack.pop() {
        if should_skip_dir(&dir) || !visited_dirs.insert(path_key(&dir)) {
            continue;
        }

        let Ok(read_dir) = std::fs::read_dir(&dir) else { continue };
        let mut child_dirs = Vec::new();

        for entry in read_dir.flatten() {
            let path = entry.path();
            let Ok(kind) = entry.file_type() else { continue };

            // Do not follow symlinks/junctions: that avoids loops and duplicate traversal.
            if kind.is_symlink() { continue; }

            if kind.is_dir() {
                if !should_skip_dir(&path) { child_dirs.push(path); }
            } else if kind.is_file() {
                let Some(file_name) = path.file_name() else { continue };
                let name = file_name.to_string_lossy().into_owned();
                if name.is_empty() { continue; }
                let search_name = name.to_lowercase();
                batch.push(FileEntry {
                    name,
                    path: path.to_string_lossy().into_owned(),
                    search_name,
                });
                if batch.len() >= BATCH_SIZE {
                    commit_batch(&mut batch);
                }
            }
        }

        // Stable ordering makes the scan deterministic; this worker is background priority.
        child_dirs.sort_by_key(|p| p.file_name().map(|s| s.to_string_lossy().to_lowercase()).unwrap_or_default());
        stack.extend(child_dirs);
    }

    commit_batch(&mut batch);
}

fn commit_batch(batch: &mut Vec<FileEntry>) {
    if batch.is_empty() { return; }
    let Ok(mut guard) = index().write() else { batch.clear(); return };

    let mut changed = false;
    for entry in batch.drain(..) {
        let key = entry.path.to_lowercase();
        if guard.seen_paths.insert(key) {
            guard.entries.push(entry);
            changed = true;
        }
    }
    if changed {
        guard.generation = guard.generation.wrapping_add(1);
    }
}
