// File-name index for the Start menu: names in one text block, folders as parent links.
// The first version kept four separate strings per file (name, path, lower-case name, lower-case path); on a PC with a few
// hundred thousand files that was hundreds of MB. Here one file costs its name plus 10 bytes. No Windows calls (cargo test).
use std::collections::HashSet;
use std::path::{Path, PathBuf};

const NONE: u32 = u32::MAX;

#[derive(Default)]
pub struct Index {
    text: String,                       // every name, back to back
    dirs: Vec<(u32, u32, u16)>,         // parent, name offset, name length (a root has the whole path as its name)
    files: Vec<(u32, u32, u16)>,        // folder, name offset, name length
}

#[derive(Clone, Debug, PartialEq)]
pub struct Found { pub name: String, pub path: String, pub dir: bool, pub score: u32 }

impl Index {
    fn put(&mut self, s: &str) -> Option<(u32, u16)> {
        if s.is_empty() || s.len() > u16::MAX as usize || self.text.len() + s.len() >= NONE as usize { return None; }
        let o = self.text.len() as u32; self.text.push_str(s); Some((o, s.len() as u16))
    }
    pub fn add_dir(&mut self, parent: Option<u32>, name: &str) -> Option<u32> {
        let (o, l) = self.put(name)?; self.dirs.push((parent.unwrap_or(NONE), o, l)); Some(self.dirs.len() as u32 - 1)
    }
    pub fn add_file(&mut self, dir: u32, name: &str) { if let Some((o, l)) = self.put(name) { self.files.push((dir, o, l)); } }
    pub fn len(&self) -> usize { self.files.len() }
    pub fn bytes(&self) -> usize { self.text.capacity() + (self.dirs.capacity() + self.files.capacity()) * 12 }
    pub fn shrink(&mut self) { self.text.shrink_to_fit(); self.dirs.shrink_to_fit(); self.files.shrink_to_fit(); }
    fn name(&self, e: (u32, u32, u16)) -> &str { &self.text[e.1 as usize..e.1 as usize + e.2 as usize] }
    fn dir_path(&self, mut d: u32) -> String {
        let mut parts: Vec<&str> = Vec::new();
        while d != NONE && parts.len() < 260 { let e = self.dirs[d as usize]; parts.push(self.name(e)); d = e.0; }
        parts.reverse();
        let mut s = String::new();
        for p in parts { if !s.is_empty() && !s.ends_with(std::path::MAIN_SEPARATOR) { s.push(std::path::MAIN_SEPARATOR); } s.push_str(p); }
        s
    }
    fn join(dir: &str, name: &str) -> String { if dir.ends_with(std::path::MAIN_SEPARATOR) { format!("{}{}", dir, name) } else { format!("{}{}{}", dir, std::path::MAIN_SEPARATOR, name) } }

    /// Best matches first. `stop` is asked now and then so a newer search can end this one early.
    pub fn search(&self, query: &str, max: usize, stop: &dyn Fn() -> bool) -> Vec<Found> {
        let q = query.trim().to_lowercase();
        if q.chars().count() < 2 { return Vec::new(); }
        let words: Vec<&str> = q.split_whitespace().collect();
        let mut hits: Vec<(u32, u32, bool)> = Vec::new();
        for (list, is_dir) in [(&self.dirs, true), (&self.files, false)] {
            for (i, e) in list.iter().enumerate() {
                if i & 0x3FFF == 0 && stop() { return Vec::new(); }
                if is_dir && e.0 == NONE { continue; }
                if let Some(s) = name_score(self.name(*e), &q, &words) { hits.push((s + if is_dir { 4 } else { 0 }, i as u32, is_dir)); }
            }
        }
        let key = |h: &(u32, u32, bool)| (h.0, if h.2 { self.dirs[h.1 as usize].2 } else { self.files[h.1 as usize].2 }, h.1);
        if hits.len() > max { hits.select_nth_unstable_by_key(max, key); hits.truncate(max); }
        hits.sort_unstable_by_key(key);
        hits.into_iter().map(|(s, i, d)| {
            let e = if d { self.dirs[i as usize] } else { self.files[i as usize] };
            let name = self.name(e).to_string();
            Found { path: Self::join(&self.dir_path(e.0), &name), name, dir: d, score: s }
        }).collect()
    }
}

/// Upper/lower case does not matter. ASCII names (nearly all) are compared without making a copy.
fn name_score(name: &str, q: &str, words: &[&str]) -> Option<u32> {
    if name.is_ascii() && q.is_ascii() { return if words.len() > 1 { many(name.as_bytes(), words) } else { ascii_score(name.as_bytes(), q.as_bytes()) }; }
    let n = name.to_lowercase();
    if words.len() > 1 { return many(n.as_bytes(), words); }
    ascii_score(n.as_bytes(), q.as_bytes())
}
fn many(n: &[u8], words: &[&str]) -> Option<u32> { let mut worst = 0; for w in words { worst = worst.max(ascii_score(n, w.as_bytes())?); } Some(worst + 10) }
fn ascii_score(n: &[u8], q: &[u8]) -> Option<u32> {
    if q.is_empty() || n.len() < q.len() { return None; }
    let first = q[0];
    let mut best = None;
    for i in 0..=n.len() - q.len() {
        if !n[i].eq_ignore_ascii_case(&first) || !n[i..i + q.len()].eq_ignore_ascii_case(q) { continue; }
        if i == 0 { return Some(if n.len() == q.len() || n[q.len()] == b'.' { 0 } else { 10 }); }
        if !n[i - 1].is_ascii_alphanumeric() && n[i - 1] < 128 { best = Some(20); } else if best.is_none() { best = Some(30); }
    }
    best
}

fn key(p: &Path) -> String { p.to_string_lossy().replace('/', "\\").trim_end_matches('\\').to_lowercase() }
pub fn skip_dir(p: &Path) -> bool {
    let k = key(p);
    let leaf = k.rsplit('\\').next().unwrap_or("");
    if matches!(leaf, "$recycle.bin" | "system volume information" | "config.msi" | "$extend" | "node_modules" | ".git" | "__pycache__" | "$windows.~bt" | "$windows.~ws") { return true; }
    // Windows' own servicing stores: very many files, nothing a person opens
    ["\\windows\\winsxs", "\\windows\\softwaredistribution", "\\windows\\installer", "\\windows\\system32\\config", "\\windows\\system32\\driverstore", "\\windows\\system32\\catroot2", "\\windows\\logs",
        "\\windows\\prefetch", "\\windows\\temp", "\\windows\\servicing", "\\windows\\assembly", "\\programdata\\microsoft\\windows defender", "\\programdata\\package cache", "\\appdata\\local\\temp", "\\appdata\\local\\packages"].iter().any(|s| k.contains(s))
}

/// Read the folders below `roots` once. `pause` is called after every folder (it may sleep; true = give up).
pub fn build(roots: &[PathBuf], max_files: usize, max_depth: u32, pause: &mut dyn FnMut(&Index) -> bool) -> Index {
    let mut ix = Index::default();
    let mut seen: HashSet<String> = roots.iter().map(|r| key(r)).collect();
    let mut stack: Vec<(PathBuf, u32, u32)> = Vec::new();
    for r in roots.iter().rev() { if let Some(id) = ix.add_dir(None, &r.to_string_lossy()) { stack.push((r.clone(), id, 0)); } }
    while let Some((dir, id, depth)) = stack.pop() {
        let Ok(rd) = std::fs::read_dir(&dir) else { continue };
        let mut subs: Vec<(PathBuf, String)> = Vec::new();
        for e in rd.flatten() {
            let Ok(t) = e.file_type() else { continue };
            if t.is_symlink() { continue; }   // links and junctions: no loops, nothing twice
            let name = e.file_name().to_string_lossy().into_owned();
            if t.is_dir() { let p = e.path(); if depth < max_depth && !skip_dir(&p) && !seen.contains(&key(&p)) { subs.push((p, name)); } } else if t.is_file() { ix.add_file(id, &name); }
        }
        if ix.len() >= max_files || pause(&ix) { break; }
        for (p, name) in subs { if let Some(c) = ix.add_dir(Some(id), &name) { stack.push((p, c, depth + 1)); } }
    }
    seen.clear();
    ix.shrink();
    ix
}

#[cfg(test)]
mod tests {
    use super::*;
    fn tree() -> PathBuf {
        let d = std::env::current_dir().unwrap().join("target").join(format!("index-test-{}-{}", std::process::id(), std::thread::current().name().unwrap_or("t").replace(':', "-")));
        let _ = std::fs::remove_dir_all(&d);
        for p in ["Documents/Work", "Pictures", "node_modules/x", "Ünï"] { std::fs::create_dir_all(d.join(p)).unwrap(); }
        for f in ["Documents/report.docx", "Documents/Work/Report final.pdf", "Documents/Work/old_report.txt", "Pictures/Spirit Butterfly.png", "node_modules/x/report.js", "Ünï/Übung.txt", "Pictures/xreportx.bmp"] { std::fs::write(d.join(f), "x").unwrap(); }
        d
    }
    #[test] fn finds_ranks_and_builds_real_paths() {
        let d = tree(); let ix = build(&[d.clone()], 10_000, 20, &mut |_| false);
        let r = ix.search("report", 50, &|| false);
        assert_eq!(r.iter().map(|x| x.name.as_str()).collect::<Vec<_>>(), ["report.docx", "Report final.pdf", "old_report.txt", "xreportx.bmp"]);
        assert!(r.iter().all(|x| Path::new(&x.path).is_file()), "{:?}", r);
        assert_eq!(ix.search("butterfly spirit", 5, &|| false)[0].name, "Spirit Butterfly.png");
        assert_eq!(ix.search("übung", 5, &|| false).len(), 1);
        let w = ix.search("work", 5, &|| false); assert!(w[0].dir && Path::new(&w[0].path).is_dir());
        assert_eq!(ix.search("report", 2, &|| false).len(), 2); assert!(ix.search("r", 5, &|| false).is_empty()); assert!(ix.search("report", 5, &|| true).is_empty());
        let _ = std::fs::remove_dir_all(d);
    }
    #[test] fn limits_and_nested_roots() {
        let d = tree();
        assert_eq!(build(&[d.clone(), d.join("Documents")], 10_000, 20, &mut |_| false).search("report.docx", 9, &|| false).len(), 1, "a root inside another root is read once");
        assert!(build(&[d.clone()], 1, 20, &mut |_| false).len() < 6); assert_eq!(build(&[d.clone()], 100, 0, &mut |_| false).len(), 0);
        let _ = std::fs::remove_dir_all(d);
    }
    #[test] fn large_index_is_small_and_fast() {
        let mut ix = Index::default(); let r = ix.add_dir(None, "C:\\Data").unwrap(); let mut dir = r;
        for i in 0..500_000u32 { if i % 40 == 0 { dir = ix.add_dir(Some(r), &format!("folder {}", i)).unwrap(); } ix.add_file(dir, &format!("some file name {}.dat", i)); }
        ix.shrink(); let mb = ix.bytes() as f64 / 1048576.0; let t = std::time::Instant::now(); let n = ix.search("name 4999", 200, &|| false).len(); let ms = t.elapsed().as_millis();
        println!("500k files: {:.1} MB, search {} ms, {} hits", mb, ms, n); assert!(mb < 40.0 && n > 100);
    }
}
