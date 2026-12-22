// The app list CuteShell Start shows: everything in Windows' own shell:AppsFolder (desktop + Store apps),
// read through the shell's COM interfaces (raw vtables, no crates).
use crate::gfx::{self, Img};
use crate::win::*;
use std::ffi::c_void;

const IID_ISHELLITEM: GUID = GUID { d1: 0x43826d1e, d2: 0xe718, d3: 0x42ee, d4: [0xbc, 0x55, 0xa1, 0xe2, 0x61, 0xc3, 0x7b, 0xfe] };
const IID_IENUMSHELLITEMS: GUID = GUID { d1: 0x70629033, d2: 0xe363, d3: 0x4a28, d4: [0xa5, 0x67, 0x0d, 0xb7, 0x80, 0x06, 0xe6, 0xd7] };
const BHID_ENUMITEMS: GUID = GUID { d1: 0x94f60519, d2: 0x2850, d3: 0x4924, d4: [0xaa, 0x5a, 0xd1, 0x5e, 0x84, 0x86, 0x80, 0x39] };
const IID_IMAGEFACTORY: GUID = GUID { d1: 0xbcc18b79, d2: 0xba16, d3: 0x442f, d4: [0x80, 0xc4, 0x8a, 0x59, 0xc3, 0x0c, 0x46, 0x3b] };

#[repr(C)] struct UnkVtbl { qi: unsafe extern "system" fn(*mut c_void, *const GUID, *mut *mut c_void) -> i32, add_ref: unsafe extern "system" fn(*mut c_void) -> u32, release: unsafe extern "system" fn(*mut c_void) -> u32 }
#[repr(C)] struct ItemVtbl {
    unk: UnkVtbl,
    bind_to_handler: unsafe extern "system" fn(*mut c_void, *mut c_void, *const GUID, *const GUID, *mut *mut c_void) -> i32,
    get_parent: unsafe extern "system" fn(*mut c_void, *mut *mut c_void) -> i32,
    get_display_name: unsafe extern "system" fn(*mut c_void, u32, *mut *mut u16) -> i32,
}
#[repr(C)] struct EnumVtbl { unk: UnkVtbl, next: unsafe extern "system" fn(*mut c_void, u32, *mut *mut c_void, *mut u32) -> i32 }
#[repr(C)] struct FactoryVtbl { unk: UnkVtbl, get_image: unsafe extern "system" fn(*mut c_void, SIZE, u32, *mut isize) -> i32 }

unsafe fn vt<T>(p: *mut c_void) -> &'static T { &**(p as *const *const T) }
unsafe fn release(p: *mut c_void) { if !p.is_null() { (vt::<UnkVtbl>(p).release)(p); } }

pub struct App { pub name: String, pub target: String, pub args: String }
impl App { pub fn new(name: &str, target: &str, args: &str) -> App { App { name: name.into(), target: target.into(), args: args.into() } } }

/// Open something the way Explorer would. `verb`: open or runas. The error is Windows' own code (1223 = the UAC question was answered with No).
pub fn open(target: &str, args: &str, verb: &str) -> Result<(), i32> {
    let (t, a, op) = (wide(&expand(target)), wide(&expand(args)), wide(verb));
    let dir = Some(std::path::Path::new(&expand(target)).parent().filter(|p| p.is_dir()).map(|p| wide(&p.to_string_lossy())).unwrap_or_else(|| wide(&expand("%USERPROFILE%"))));
    let r = unsafe { ShellExecuteW(0, op.as_ptr(), t.as_ptr(), if args.is_empty() { std::ptr::null() } else { a.as_ptr() }, dir.as_ref().map(|d| d.as_ptr()).unwrap_or(std::ptr::null()), 1) };
    if r > 32 { Ok(()) } else { Err(unsafe { GetLastError() } as i32) }
}

unsafe fn display_name(item: *mut c_void, sigdn: u32) -> String {
    let mut p: *mut u16 = std::ptr::null_mut();
    if (vt::<ItemVtbl>(item).get_display_name)(item, sigdn, &mut p) != 0 || p.is_null() { return String::new(); }
    let s = from_wide_ptr(p);
    CoTaskMemFree(p as *mut c_void);
    s
}

/// Every app Windows' Start knows about.
pub fn enumerate() -> Vec<App> {
    let mut out: Vec<App> = Vec::new();
    unsafe {
        let path = wide("shell:AppsFolder");
        let mut folder: *mut c_void = std::ptr::null_mut();
        if SHCreateItemFromParsingName(path.as_ptr(), std::ptr::null_mut(), &IID_ISHELLITEM, &mut folder) != 0 || folder.is_null() { return out; }
        let mut en: *mut c_void = std::ptr::null_mut();
        if (vt::<ItemVtbl>(folder).bind_to_handler)(folder, std::ptr::null_mut(), &BHID_ENUMITEMS, &IID_IENUMSHELLITEMS, &mut en) == 0 && !en.is_null() {
            loop {
                let mut child: *mut c_void = std::ptr::null_mut();
                let mut got = 0u32;
                if (vt::<EnumVtbl>(en).next)(en, 1, &mut child, &mut got) != 0 || got == 0 || child.is_null() { break; }
                let name = display_name(child, 0);                 // SIGDN_NORMALDISPLAY
                let id = display_name(child, 0x8005_8000);          // SIGDN_PARSINGNAME
                release(child);
                let lower = name.to_lowercase();
                if name.is_empty() || id.is_empty() || lower.starts_with("uninstall") || out.iter().any(|a| a.name == name) { continue; }
                out.push(App::new(&name, &format!("shell:AppsFolder\\{}", id), ""));
                if out.len() >= 2000 { break; }
            }
            release(en);
        }
        release(folder);
    }
    if out.is_empty() { out = scan_start_menu(); log("app list: shell:AppsFolder gave nothing - read the Start Menu folders instead"); }
    out.sort_by_key(|a| a.name.to_lowercase());
    out
}

/// Fallback: the .lnk / .url shortcuts in both Start Menu\Programs folders.
fn scan_start_menu() -> Vec<App> {
    let mut out: Vec<App> = Vec::new();
    let mut stack = vec![
        std::path::PathBuf::from(expand("%ProgramData%\\Microsoft\\Windows\\Start Menu\\Programs")),
        std::path::PathBuf::from(expand("%APPDATA%\\Microsoft\\Windows\\Start Menu\\Programs")),
    ];
    while let Some(d) = stack.pop() {
        let Ok(rd) = std::fs::read_dir(&d) else { continue };
        for e in rd.flatten() {
            let p = e.path();
            if p.is_dir() { if stack.len() < 400 { stack.push(p); } continue; }
            let ext = p.extension().map(|x| x.to_string_lossy().to_lowercase()).unwrap_or_default();
            if ext != "lnk" && ext != "url" { continue; }
            let name = p.file_stem().map(|x| x.to_string_lossy().to_string()).unwrap_or_default();
            if name.is_empty() || name.to_lowercase().starts_with("uninstall") || out.iter().any(|a| a.name == name) { continue; }
            out.push(App::new(&name, &p.to_string_lossy(), ""));
        }
    }
    out
}

/// The shell's own icon for anything (AppsFolder entries, .lnk, .exe) at `size` px.
pub unsafe fn shell_image(target: &str, size: i32) -> Option<Img> {
    let p = wide(target);
    let mut item: *mut c_void = std::ptr::null_mut();
    if SHCreateItemFromParsingName(p.as_ptr(), std::ptr::null_mut(), &IID_ISHELLITEM, &mut item) != 0 || item.is_null() { return None; }
    let mut fac: *mut c_void = std::ptr::null_mut();
    let mut img = None;
    if (vt::<UnkVtbl>(item).qi)(item, &IID_IMAGEFACTORY, &mut fac) == 0 && !fac.is_null() {
        let mut hb: isize = 0;
        // SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK
        if (vt::<FactoryVtbl>(fac).get_image)(fac, SIZE { cx: size, cy: size }, 0x4 | 0x1, &mut hb) == 0 && hb != 0 {
            img = gfx::hbitmap_to_img(hb);
            DeleteObject(hb);
        }
        release(fac);
    }
    release(item);
    img
}

/// Is there a file to show for this app? Desktop apps in shell:AppsFolder are named by their path, often starting with a known folder id.
pub fn location(name: &str, target: &str) -> Option<String> {
    let mut t = expand(target.strip_prefix("shell:AppsFolder\\").unwrap_or(target));
    for (id, dir) in [("{6D809377-6AF0-444B-8957-A3773F02200E}", "%ProgramW6432%"), ("{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", "%ProgramFiles(x86)%"), ("{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", "%SystemRoot%\\System32"), ("{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}", "%SystemRoot%\\SysWOW64"), ("{F38BF404-1D43-42F2-9305-67DE0B28FC23}", "%SystemRoot%")] {
        if t.len() > id.len() && t[..id.len().min(t.len())].eq_ignore_ascii_case(id) { t = format!("{}{}", expand(dir), &t[id.len()..]); break; }
    }
    if t.contains(":\\") && std::path::Path::new(&t).exists() { return Some(t); }
    if !target.contains('\\') { let p = expand(&format!("%SystemRoot%\\System32\\{}", target)); if std::path::Path::new(&p).is_file() { return Some(p); } }
    // otherwise its shortcut in the Start Menu folders, as Windows does
    scan_start_menu().into_iter().find(|a| a.name.eq_ignore_ascii_case(name)).map(|a| a.target)
}

// ---------------------------------------------------------------- reading the list on its own thread
// Asking the shell for every app takes a few hundred ms; the menu must not wait for that.
static NEW: std::sync::Mutex<Option<Vec<App>>> = std::sync::Mutex::new(None);
static BUSY: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);
static LAST: std::sync::Mutex<Option<(std::time::Instant, u64)>> = std::sync::Mutex::new(None);

/// A number that changes when shortcuts were added to or removed from the Start Menu folders.
fn stamp() -> u64 {
    let mut n = 0u64;
    for d in ["%ProgramData%\\Microsoft\\Windows\\Start Menu\\Programs", "%APPDATA%\\Microsoft\\Windows\\Start Menu\\Programs", "%LOCALAPPDATA%\\Packages"] {
        if let Ok(t) = std::fs::metadata(expand(d)).and_then(|m| m.modified()) { n = n.wrapping_mul(31).wrapping_add(t.duration_since(std::time::UNIX_EPOCH).map(|x| x.as_millis() as u64).unwrap_or(0)); }
    }
    n
}
/// Read the app list again if something was installed or removed, or the list is older than 30 minutes. `msg` is posted when it is ready.
pub fn refresh(hwnd: HWND, msg: u32, force: bool) {
    use std::sync::atomic::Ordering::SeqCst;
    let st = stamp();
    { let l = LAST.lock().unwrap_or_else(|e| e.into_inner()); if !force { if let Some((t, s)) = *l { if s == st && t.elapsed().as_secs() < 1800 { return; } } } }
    if BUSY.swap(true, SeqCst) { return; }
    let r = std::thread::Builder::new().name("CuteShell apps".into()).spawn(move || {
        unsafe { CoInitializeEx(std::ptr::null_mut(), 0x2); }
        let v = enumerate();
        if !v.is_empty() { *NEW.lock().unwrap_or_else(|e| e.into_inner()) = Some(v); *LAST.lock().unwrap_or_else(|e| e.into_inner()) = Some((std::time::Instant::now(), st)); }
        BUSY.store(false, SeqCst);
        unsafe { PostMessageW(hwnd, msg, 0, 0); }
    });
    if r.is_err() { BUSY.store(false, SeqCst); }
}
pub fn take() -> Option<Vec<App>> { NEW.lock().unwrap_or_else(|e| e.into_inner()).take() }
