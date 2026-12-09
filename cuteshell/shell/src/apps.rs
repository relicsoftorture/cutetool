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

pub struct App { pub name: String, pub target: String, pub args: String, pub icon: Option<Img>, pub icon_tried: bool }

impl App {
    pub fn new(name: &str, target: &str, args: &str) -> App { App { name: name.into(), target: target.into(), args: args.into(), icon: None, icon_tried: false } }
    pub fn launch(&self) {
        let t = wide(&expand(&self.target));
        let a = wide(&expand(&self.args));
        let op = wide("open");
        unsafe { ShellExecuteW(0, op.as_ptr(), t.as_ptr(), if self.args.is_empty() { std::ptr::null() } else { a.as_ptr() }, std::ptr::null(), 1); }
    }
    pub fn ensure_icon(&mut self, size: i32) {
        if self.icon_tried { return; }
        self.icon_tried = true;
        let t = expand(&self.target);
        self.icon = unsafe { shell_image(&t, size).or_else(|| gfx::load_icon(&t, 0, size)) };
    }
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

/// Ranked search: starts-with, then word-start, then contains.
pub fn search(apps: &[App], q: &str) -> Vec<usize> {
    let q = q.trim().to_lowercase();
    if q.is_empty() { return Vec::new(); }
    let mut hits: Vec<(u8, usize)> = apps.iter().enumerate().filter_map(|(i, a)| {
        let n = a.name.to_lowercase();
        if n.starts_with(&q) { Some((0, i)) }
        else if n.split(|c: char| !c.is_alphanumeric()).any(|w| w.starts_with(&q)) { Some((1, i)) }
        else if n.contains(&q) { Some((2, i)) }
        else { None }
    }).collect();
    hits.sort_by(|a, b| a.0.cmp(&b.0).then(apps[a.1].name.len().cmp(&apps[b.1].name.len())));
    hits.into_iter().map(|h| h.1).take(8).collect()
}
