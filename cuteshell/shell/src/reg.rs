// Registry helpers + the CuteShell backup, so every change CuteShell makes can be undone.
use crate::win::*;

#[derive(PartialEq, Clone, Debug)]
pub enum Val { Dword(u32), Str(String), Bin(Vec<u8>) }

// values Windows refused; `apply` and `restore` report them instead of saying "changed"
static FAILED: std::sync::Mutex<Vec<String>> = std::sync::Mutex::new(Vec::new());
fn failed(root: HKEY, path: &str, name: &str, why: &str) { let t = format!("{}\\{}\\{}: {}", root_name(root), path, name, why); log(&format!("registry: {}", t)); if let Ok(mut f) = FAILED.lock() { if !f.contains(&t) { f.push(t); } } }
pub fn take_failures() -> Vec<String> { FAILED.lock().map(|mut f| std::mem::take(&mut *f)).unwrap_or_default() }
/// Set, then read back: true only when Windows really holds the value now.
fn put(root: HKEY, path: &str, name: &str, v: &Val) -> bool {
    if !set(root, path, name, v) { failed(root, path, name, "Windows refused the change"); return false; }
    if get(root, path, name).as_ref() != Some(v) { failed(root, path, name, "the value changed back at once"); return false; }
    true
}

fn open(root: HKEY, path: &str, write: bool) -> Option<HKEY> {
    let p = wide(path);
    let mut k: HKEY = 0;
    let r = unsafe {
        if write { RegCreateKeyExW(root, p.as_ptr(), 0, std::ptr::null(), 0, 0x0002_0006 | 0x0002_0019, std::ptr::null(), &mut k, std::ptr::null_mut()) }
        else { RegOpenKeyExW(root, p.as_ptr(), 0, 0x0002_0019, &mut k) }
    };
    if r == 0 { Some(k) } else { None }
}

pub fn get(root: HKEY, path: &str, name: &str) -> Option<Val> {
    let k = open(root, path, false)?;
    let n = wide(name);
    let mut ty = 0u32;
    let mut len = 0u32;
    let out = unsafe {
        if RegQueryValueExW(k, n.as_ptr(), std::ptr::null_mut(), &mut ty, std::ptr::null_mut(), &mut len) != 0 { None } else {
            let mut buf = vec![0u8; len as usize + 2];
            if RegQueryValueExW(k, n.as_ptr(), std::ptr::null_mut(), &mut ty, buf.as_mut_ptr(), &mut len) != 0 { None } else {
                buf.truncate(len as usize);
                match ty {
                    REG_DWORD if buf.len() >= 4 => Some(Val::Dword(u32::from_le_bytes([buf[0], buf[1], buf[2], buf[3]]))),
                    REG_SZ | 2 => {
                        let w: Vec<u16> = buf.chunks_exact(2).map(|c| u16::from_le_bytes([c[0], c[1]])).take_while(|&c| c != 0).collect();
                        Some(Val::Str(String::from_utf16_lossy(&w)))
                    }
                    _ => Some(Val::Bin(buf)),
                }
            }
        }
    };
    unsafe { RegCloseKey(k); }
    out
}

/// Names of the keys directly below a key. None when it cannot be opened.
pub fn sub_keys(root: HKEY, path: &str) -> Option<Vec<String>> {
    let k = open(root, path, false)?;
    let mut v = Vec::new();
    for i in 0..20_000u32 {
        let mut b = [0u16; 260]; let mut n = 260u32;
        if unsafe { RegEnumKeyExW(k, i, b.as_mut_ptr(), &mut n, std::ptr::null_mut(), std::ptr::null_mut(), std::ptr::null_mut(), std::ptr::null_mut()) } != 0 { break; }
        v.push(String::from_utf16_lossy(&b[..n as usize]));
    }
    unsafe { RegCloseKey(k); }
    Some(v)
}

pub fn get_dword(root: HKEY, path: &str, name: &str) -> Option<u32> { match get(root, path, name) { Some(Val::Dword(d)) => Some(d), _ => None } }

pub fn key_exists(root: HKEY, path: &str) -> bool { match open(root, path, false) { Some(k) => { unsafe { RegCloseKey(k); } true } None => false } }

pub fn set(root: HKEY, path: &str, name: &str, v: &Val) -> bool {
    let Some(k) = open(root, path, true) else { return false };
    let n = wide(name);
    let r = unsafe {
        match v {
            Val::Dword(d) => RegSetValueExW(k, n.as_ptr(), 0, REG_DWORD, d.to_le_bytes().as_ptr(), 4),
            Val::Str(s) => { let w = wide(s); RegSetValueExW(k, n.as_ptr(), 0, REG_SZ, w.as_ptr() as *const u8, (w.len() * 2) as u32) }
            Val::Bin(b) => RegSetValueExW(k, n.as_ptr(), 0, REG_BINARY, b.as_ptr(), b.len() as u32),
        }
    };
    unsafe { RegCloseKey(k); }
    r == 0
}

pub fn delete_value(root: HKEY, path: &str, name: &str) {
    let p = wide(path);
    let mut k: HKEY = 0;
    if unsafe { RegOpenKeyExW(root, p.as_ptr(), 0, 0x0002, &mut k) } == 0 { let n = wide(name); unsafe { RegDeleteValueW(k, n.as_ptr()); RegCloseKey(k); } }
}

/// Record whether a key existed before CuteShell first writes into it (undo removes keys CuteShell created).
pub fn guard_key(root: HKEY, path: &str) { remember(root, path, "", "key"); }

pub fn delete_tree(root: HKEY, path: &str) {
    let p = wide(path);
    unsafe { RegDeleteTreeW(root, p.as_ptr()); }
    // RegDeleteTree leaves the (now empty) key itself; remove it from the parent
    if let Some((parent, leaf)) = path.rsplit_once('\\') {
        if let Some(k) = open(root, parent, true) { let l = wide(leaf); unsafe { RegDeleteTreeW(k, l.as_ptr()); RegCloseKey(k); } }
    }
}

fn root_name(r: HKEY) -> &'static str { if r == HKLM { "HKLM" } else { "HKCU" } }
fn root_from(s: &str) -> HKEY { if s == "HKLM" { HKLM } else { HKCU } }

fn backup_path() -> String { format!("{}\\cuteshell-backup.txt", root()) }

fn encode(v: &Option<Val>) -> String {
    match v {
        None => "absent".into(),
        Some(Val::Dword(d)) => format!("dword:{}", d),
        Some(Val::Str(s)) => format!("sz:{}", s.replace('\n', " ")),
        Some(Val::Bin(b)) => format!("bin:{}", b.iter().map(|x| format!("{:02X}", x)).collect::<String>()),
    }
}

fn decode(s: &str) -> Option<Val> {
    if let Some(d) = s.strip_prefix("dword:") { return d.parse().ok().map(Val::Dword); }
    if let Some(t) = s.strip_prefix("sz:") { return Some(Val::Str(t.to_string())); }
    if let Some(h) = s.strip_prefix("bin:") { return Some(Val::Bin((0..h.len() / 2).filter_map(|i| u8::from_str_radix(&h[i * 2..i * 2 + 2], 16).ok()).collect())); }
    None
}

/// Remember the original value the first time CuteShell changes it (one line per value, never overwritten).
fn remember(root: HKEY, path: &str, name: &str, kind: &str) {
    let id = format!("{}|{}\\{}|{}", kind, root_name(root), path, name);
    let text = std::fs::read_to_string(backup_path()).unwrap_or_default();
    if text.lines().any(|l| l.starts_with(&(id.clone() + "="))) { return; }
    let orig = if kind == "key" { if key_exists(root, path) { "present".to_string() } else { "absent".to_string() } } else { encode(&get(root, path, name)) };
    if let Err(e) = crate::cfg::replace_file(&backup_path(), &format!("{}{}={}\r\n", text, id, orig)) { failed(root, path, name, &format!("backup not written ({})", e)); }
}

/// Set a value, keeping a backup of what was there before. Returns true if it changed.
pub fn tweak(root: HKEY, path: &str, name: &str, v: Val) -> bool {
    if get(root, path, name).as_ref() == Some(&v) { return false; }
    remember(root, path, name, "val");
    put(root, path, name, &v)
}

/// Put ONE backed-up value back (and forget its backup line). Returns true if there was something to put back.
pub fn revert(root: HKEY, path: &str, name: &str) -> bool {
    let id = format!("val|{}\\{}|{}", root_name(root), path, name);
    let text = std::fs::read_to_string(backup_path()).unwrap_or_default();
    let (mut kept, mut hit) = (String::new(), None);
    for line in text.lines() {
        match line.strip_prefix(&(id.clone() + "=")) { Some(orig) => hit = Some(orig.to_string()), None => { kept.push_str(line); kept.push_str("\r\n"); } }
    }
    let Some(orig) = hit else { return false };
    // the backup line goes only when Windows' value is really back, so a refused undo can be tried again
    match decode(&orig) { Some(v) => { if !put(root, path, name, &v) { return false; } } None => { delete_value(root, path, name); if get(root, path, name).is_some() { failed(root, path, name, "could not be removed"); return false; } } }
    let _ = crate::cfg::replace_file(&backup_path(), &kept);
    true
}

/// Create (present=true) or remove a whole key, with backup.
pub fn tweak_key(root: HKEY, path: &str, present: bool, default_empty: bool) -> bool {
    if key_exists(root, path) == present { return false; }
    remember(root, path, "", "key");
    if present { set(root, path, "", &Val::Str(String::new())); if !default_empty { delete_value(root, path, ""); } }
    else { delete_tree(root, path); }
    true
}

/// Put every backed-up value back the way it was before CuteShell, then forget the backup.
pub fn restore_all() -> usize {
    let text = std::fs::read_to_string(backup_path()).unwrap_or_default();
    let mut n = 0;
    let mut kept: Vec<&str> = Vec::new();
    for line in text.lines().rev() {   // undo newest first
        let Some((id, orig)) = line.split_once('=') else { continue };
        let parts: Vec<&str> = id.splitn(3, '|').collect();
        if parts.len() != 3 { continue; }
        let (kind, full, name) = (parts[0], parts[1], parts[2]);
        let Some((r, path)) = full.split_once('\\') else { continue };
        let root = root_from(r);
        if kind == "key" {
            if orig == "present" && !key_exists(root, path) { set(root, path, "", &Val::Str(String::new())); }
            if orig == "absent" { delete_tree(root, path); }
        } else {
            let ok = match decode(orig) { Some(v) => put(root, path, name, &v), None => { delete_value(root, path, name); let gone = get(root, path, name).is_none(); if !gone { failed(root, path, name, "could not be removed"); } gone } };
            if !ok { kept.push(line); continue; }
        }
        n += 1;
    }
    if kept.is_empty() { let _ = std::fs::remove_file(backup_path()); }
    else { kept.reverse(); let _ = crate::cfg::replace_file(&backup_path(), &(kept.join("\r\n") + "\r\n")); }
    n
}
