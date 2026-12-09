// CuteShell taskbar module. Windows loads this into Explorer through InitializeXamlDiagnosticsEx
// (the XAML diagnostics API Visual Studio's Live Visual Tree uses). It does not hook or patch anything:
// it watches the taskbar's XAML tree and sets ordinary XAML properties (Fill, Visibility, Padding, ...)
// listed in %LOCALAPPDATA%\CuteOS\cuteshell-taskbar.txt. Clearing those properties restores Windows' look.
//
// COM by hand (no crates): interface layouts and IIDs from the Windows SDK's xamlOM.h.
#![allow(non_snake_case, clippy::missing_safety_doc)]

use std::cell::Cell;
use std::ffi::c_void;
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering};

static HAS_TS2: AtomicBool = AtomicBool::new(false);
static GP_LOGGED: AtomicBool = AtomicBool::new(false);
use std::sync::Mutex;

#[repr(C)] #[derive(Clone, Copy, PartialEq, Eq)]
pub struct GUID { d1: u32, d2: u16, d3: u16, d4: [u8; 8] }
const fn guid(d1: u32, d2: u16, d3: u16, d4: [u8; 8]) -> GUID { GUID { d1, d2, d3, d4 } }

const IID_IUNKNOWN: GUID = guid(0x00000000, 0, 0, [0xC0, 0, 0, 0, 0, 0, 0, 0x46]);
const IID_ICLASSFACTORY: GUID = guid(0x00000001, 0, 0, [0xC0, 0, 0, 0, 0, 0, 0, 0x46]);
const IID_IOBJECTWITHSITE: GUID = guid(0xFC4801A3, 0x2BA9, 0x11CF, [0xA2, 0x29, 0x00, 0xAA, 0x00, 0x3D, 0x73, 0x52]);
const IID_CALLBACK: GUID = guid(0xAA7A8931, 0x80E4, 0x4FEC, [0x8F, 0x3B, 0x55, 0x3F, 0x87, 0xB4, 0x96, 0x6E]);
const IID_CALLBACK2: GUID = guid(0xBAD9EB88, 0xAE77, 0x4397, [0xB9, 0x48, 0x5F, 0xA2, 0xDB, 0x0A, 0x19, 0xEA]);
const IID_TREESERVICE: GUID = guid(0xA593B11A, 0xD17F, 0x48BB, [0x8F, 0x66, 0x83, 0x91, 0x07, 0x31, 0xC8, 0xA5]);
const IID_TREESERVICE2: GUID = guid(0x130F5136, 0xEC43, 0x4F61, [0x89, 0xC7, 0x98, 0x01, 0xA3, 0x6D, 0x2E, 0x95]);
const CLSID_TAP: GUID = guid(0x6C7A3E2B, 0x9F1D, 0x4C58, [0xA1, 0xE4, 0xC0, 0xFE, 0x5E, 0xA1, 0x1E, 0x01]);

const S_OK: i32 = 0;
const S_FALSE: i32 = 1;
const E_NOINTERFACE: i32 = 0x8000_4002u32 as i32;
const E_POINTER: i32 = 0x8000_4003u32 as i32;
const E_FAIL: i32 = 0x8000_4005u32 as i32;
const CLASS_E_NOAGGREGATION: i32 = 0x8004_0110u32 as i32;
const CLASS_E_CLASSNOTAVAILABLE: i32 = 0x8004_0111u32 as i32;

type BSTR = *const u16;

#[repr(C)] struct SourceInfo { FileName: BSTR, LineNumber: u32, ColumnNumber: u32, CharPosition: u32, Hash: BSTR }
#[repr(C)] pub struct ParentChildRelation { Parent: u64, Child: u64, ChildIndex: u32 }
#[repr(C)] pub struct VisualElement { Handle: u64, SrcInfo: SourceInfo, Type: BSTR, Name: BSTR, NumChildren: u32 }
#[repr(C)] struct PropertyChainSource { Handle: u64, TargetType: BSTR, Name: BSTR, Source: i32, SrcInfo: SourceInfo }
#[repr(C)] struct PropertyChainValue { Index: u32, Type: BSTR, DeclaringType: BSTR, ValueType: BSTR, ItemType: BSTR, Value: BSTR, Overridden: i32, MetadataBits: i64, PropertyName: BSTR, PropertyChainIndex: u32 }

type QI = unsafe extern "system" fn(*mut c_void, *const GUID, *mut *mut c_void) -> i32;
type AR = unsafe extern "system" fn(*mut c_void) -> u32;

#[repr(C)] struct UnkVtbl { qi: QI, add_ref: AR, release: AR }
#[repr(C)] struct TreeServiceVtbl {
    unk: UnkVtbl,
    advise: unsafe extern "system" fn(*mut c_void, *mut c_void) -> i32,
    unadvise: unsafe extern "system" fn(*mut c_void, *mut c_void) -> i32,
    get_enums: unsafe extern "system" fn(*mut c_void, *mut u32, *mut *mut c_void) -> i32,
    create_instance: unsafe extern "system" fn(*mut c_void, BSTR, BSTR, *mut u64) -> i32,
    get_property_values_chain: unsafe extern "system" fn(*mut c_void, u64, *mut u32, *mut *mut PropertyChainSource, *mut u32, *mut *mut PropertyChainValue) -> i32,
    set_property: unsafe extern "system" fn(*mut c_void, u64, u64, u32) -> i32,
    clear_property: unsafe extern "system" fn(*mut c_void, u64, u32) -> i32,
    get_collection_count: unsafe extern "system" fn(*mut c_void, u64, *mut u32) -> i32,
    get_collection_elements: unsafe extern "system" fn(*mut c_void, u64, u32, *mut u32, *mut *mut c_void) -> i32,
    add_child: unsafe extern "system" fn(*mut c_void, u64, u64, u32) -> i32,
    remove_child: unsafe extern "system" fn(*mut c_void, u64, u32) -> i32,
    clear_children: unsafe extern "system" fn(*mut c_void, u64) -> i32,
    // IVisualTreeService2
    get_property_index: unsafe extern "system" fn(*mut c_void, u64, *const u16, *mut u32) -> i32,
    get_property: unsafe extern "system" fn(*mut c_void, u64, u32, *mut u64) -> i32,
}

#[link(name = "oleaut32")]
extern "system" { fn SysAllocString(s: *const u16) -> BSTR; fn SysFreeString(s: BSTR); }
#[link(name = "ole32")]
extern "system" { fn CoInitializeEx(r: *mut c_void, f: u32) -> i32; fn CoTaskMemFree(p: *mut c_void); }

unsafe fn vt<T>(p: *mut c_void) -> &'static T { &**(p as *const *const T) }
unsafe fn add_ref(p: *mut c_void) { if !p.is_null() { (vt::<UnkVtbl>(p).add_ref)(p); } }
unsafe fn release(p: *mut c_void) { if !p.is_null() { (vt::<UnkVtbl>(p).release)(p); } }

fn bstr_to_string(b: BSTR) -> String {
    if b.is_null() { return String::new(); }
    unsafe { let mut n = 0; while *b.add(n) != 0 { n += 1; } String::from_utf16_lossy(std::slice::from_raw_parts(b, n)) }
}
struct Bstr(BSTR);
impl Bstr { fn new(s: &str) -> Bstr { let w: Vec<u16> = s.encode_utf16().chain(std::iter::once(0)).collect(); Bstr(unsafe { SysAllocString(w.as_ptr()) }) } }
impl Drop for Bstr { fn drop(&mut self) { unsafe { SysFreeString(self.0) } } }

// ---------------------------------------------------------------- shared state (all module instances)
struct Rule { ty: String, name: Option<String>, prop: String, value: String }
struct State { generation: u64, rules: Vec<Rule>, applied: Vec<(u64, u32, u64)>, originals: Vec<(u64, u32, u64)>, pending_clear: bool, seen: Vec<String>, ok: u32, fail: u32 }
static STATE: Mutex<State> = Mutex::new(State { generation: 0, rules: Vec::new(), applied: Vec::new(), originals: Vec::new(), pending_clear: false, seen: Vec::new(), ok: 0, fail: 0 });

fn dir() -> String { format!("{}\\CuteOS", std::env::var("LOCALAPPDATA").unwrap_or_else(|_| "C:\\ProgramData".into())) }

fn log(msg: &str) {
    use std::io::Write;
    let _ = std::fs::create_dir_all(dir());
    if let Ok(mut f) = std::fs::OpenOptions::new().create(true).append(true).open(format!("{}\\cuteshell-tap.log", dir())) {
        let _ = f.write_all(format!("{}\r\n", msg).as_bytes());
    }
}

fn load_rules() -> Vec<Rule> {
    let text = std::fs::read_to_string(format!("{}\\cuteshell-taskbar.txt", dir())).unwrap_or_default();
    text.lines().filter_map(|l| {
        let l = l.trim();
        if l.is_empty() || l.starts_with('#') { return None; }
        let p: Vec<&str> = l.split('|').map(|x| x.trim()).collect();
        if p.len() != 3 { return None; }
        let (ty, name) = match p[0].split_once('#') { Some((t, n)) => (t.to_string(), Some(n.to_string())), None => (p[0].to_string(), None) };
        Some(Rule { ty, name, prop: p[1].to_string(), value: p[2].to_string() })
    }).collect()
}

fn type_for(prop: &str) -> Option<&'static str> {
    match prop {
        "Fill" | "Stroke" | "Background" | "Foreground" | "BorderBrush" => Some("Windows.UI.Xaml.Media.SolidColorBrush"),
        "Visibility" => Some("Windows.UI.Xaml.Visibility"),
        "Margin" | "Padding" | "BorderThickness" => Some("Windows.UI.Xaml.Thickness"),
        "CornerRadius" => Some("Windows.UI.Xaml.CornerRadius"),
        _ => None,
    }
}

/// Index and declared value type of `prop` on element `h`, from the property chain.
unsafe fn chain_info(svc: *mut c_void, h: u64, prop: &str) -> Option<(u32, String, u64)> {
    let v = vt::<TreeServiceVtbl>(svc);
    let (mut sc, mut pc) = (0u32, 0u32);
    let mut srcs: *mut PropertyChainSource = std::ptr::null_mut();
    let mut props: *mut PropertyChainValue = std::ptr::null_mut();
    if (v.get_property_values_chain)(svc, h, &mut sc, &mut srcs, &mut pc, &mut props) != S_OK { return None; }
    let mut found: Option<(u32, String)> = None;
    let mut orig = 0u64;
    if !props.is_null() {
        for p in std::slice::from_raw_parts(props, pc as usize) {
            let t = bstr_to_string(p.ValueType);
            if bstr_to_string(p.PropertyName) == prop {
                let better = match &found { None => true, Some((_, ft)) => ft.ends_with("Object") && !t.ends_with("Object") };
                if better { found = Some((p.Index, t)); }
                // the effective value (not overridden); when it is an object the chain gives its handle
                if p.Overridden == 0 && orig == 0 && p.MetadataBits & 0x41 != 0 { orig = bstr_to_string(p.Value).trim().parse::<u64>().unwrap_or(0); }
            }
            for b in [p.Type, p.DeclaringType, p.ValueType, p.ItemType, p.Value, p.PropertyName] { if !b.is_null() { SysFreeString(b); } }
        }
        CoTaskMemFree(props as *mut c_void);
    }
    if !srcs.is_null() {
        for s in std::slice::from_raw_parts(srcs, sc as usize) { for b in [s.TargetType, s.Name, s.SrcInfo.FileName, s.SrcInfo.Hash] { if !b.is_null() { SysFreeString(b); } } }
        CoTaskMemFree(srcs as *mut c_void);
    }
    found.map(|(i, t)| (i, t, orig))
}

/// Set `prop` = `value` on element `h`. Returns (property index, original value handle or 0).
unsafe fn set_prop(svc: *mut c_void, h: u64, prop: &str, value: &str) -> Result<(u32, u64), String> {
    let v = vt::<TreeServiceVtbl>(svc);
    let (idx, ctype, chain_orig) = chain_info(svc, h, prop).ok_or_else(|| format!("no property '{}'", prop))?;
    let mut orig = chain_orig;
    if orig == 0 && HAS_TS2.load(Ordering::SeqCst) {
        let hr = (v.get_property)(svc, h, idx, &mut orig);
        if hr != S_OK { orig = 0; if !GP_LOGGED.swap(true, Ordering::SeqCst) { log(&format!("GetProperty {} 0x{:08X} - this value is cleared on undo (restart Explorer for Windows' exact look)", prop, hr as u32)); } }
    }
    let mut types: Vec<String> = Vec::new();
    if let Some(t) = type_for(prop) { types.push(t.to_string()); }
    if !ctype.is_empty() && !ctype.ends_with("Object") { if !types.contains(&ctype) { types.push(ctype.clone()); } if !ctype.contains('.') { types.push(format!("Windows.Foundation.{}", ctype)); } }
    for t in ["Windows.Foundation.Double", "Double"] { if !types.iter().any(|x| x == t) { types.push(t.to_string()); } }
    let mut last = String::new();
    for t in &types {
        let (tn, val) = (Bstr::new(t), Bstr::new(value));
        let mut vh = 0u64;
        let hr = (v.create_instance)(svc, tn.0, val.0, &mut vh);
        if hr == S_OK {
            let hr = (v.set_property)(svc, h, vh, idx);
            if hr != S_OK { return Err(format!("SetProperty {} 0x{:08X}", prop, hr as u32)); }
            return Ok((idx, orig));
        }
        last = format!("CreateInstance {} '{}' 0x{:08X}", t, value, hr as u32);
    }
    Err(last)
}

// ---------------------------------------------------------------- the module object (IObjectWithSite + tree callback)
#[repr(C)]
struct Tap {
    site_vtbl: *const SiteVtbl,     // IUnknown / IObjectWithSite
    cb_vtbl: *const CallbackVtbl,   // IVisualTreeServiceCallback(2)
    refs: AtomicU32,
    site: Cell<*mut c_void>,
    svc: Cell<*mut c_void>,
    gen: Cell<u64>,
}

#[repr(C)] struct SiteVtbl {
    unk: UnkVtbl,
    set_site: unsafe extern "system" fn(*mut c_void, *mut c_void) -> i32,
    get_site: unsafe extern "system" fn(*mut c_void, *const GUID, *mut *mut c_void) -> i32,
}
#[repr(C)] struct CallbackVtbl {
    unk: UnkVtbl,
    on_change: unsafe extern "system" fn(*mut c_void, ParentChildRelation, VisualElement, i32) -> i32,
    on_state: unsafe extern "system" fn(*mut c_void, u64, i32, *const u16) -> i32,
}

const CB_OFFSET: usize = std::mem::size_of::<usize>();
unsafe fn from_site(p: *mut c_void) -> &'static Tap { &*(p as *const Tap) }
unsafe fn from_cb(p: *mut c_void) -> &'static Tap { &*((p as *mut u8).sub(CB_OFFSET) as *const Tap) }
fn site_ptr(t: &Tap) -> *mut c_void { t as *const Tap as *mut c_void }
fn cb_ptr(t: &Tap) -> *mut c_void { unsafe { (t as *const Tap as *mut u8).add(CB_OFFSET) as *mut c_void } }

unsafe fn tap_qi(t: &Tap, riid: *const GUID, ppv: *mut *mut c_void) -> i32 {
    if ppv.is_null() { return E_POINTER; }
    let r = *riid;
    let p = if r == IID_IUNKNOWN || r == IID_IOBJECTWITHSITE { site_ptr(t) } else if r == IID_CALLBACK || r == IID_CALLBACK2 { cb_ptr(t) } else { *ppv = std::ptr::null_mut(); return E_NOINTERFACE; };
    t.refs.fetch_add(1, Ordering::SeqCst);
    *ppv = p;
    S_OK
}
unsafe fn tap_release(t: &Tap) -> u32 {
    let n = t.refs.fetch_sub(1, Ordering::SeqCst) - 1;
    if n == 0 { release(t.site.get()); release(t.svc.get()); drop(Box::from_raw(t as *const Tap as *mut Tap)); }
    n
}

unsafe extern "system" fn s_qi(p: *mut c_void, r: *const GUID, o: *mut *mut c_void) -> i32 { tap_qi(from_site(p), r, o) }
unsafe extern "system" fn s_add(p: *mut c_void) -> u32 { from_site(p).refs.fetch_add(1, Ordering::SeqCst) + 1 }
unsafe extern "system" fn s_rel(p: *mut c_void) -> u32 { tap_release(from_site(p)) }
unsafe extern "system" fn c_qi(p: *mut c_void, r: *const GUID, o: *mut *mut c_void) -> i32 { tap_qi(from_cb(p), r, o) }
unsafe extern "system" fn c_add(p: *mut c_void) -> u32 { from_cb(p).refs.fetch_add(1, Ordering::SeqCst) + 1 }
unsafe extern "system" fn c_rel(p: *mut c_void) -> u32 { tap_release(from_cb(p)) }

unsafe extern "system" fn set_site(p: *mut c_void, site: *mut c_void) -> i32 {
    let t = from_site(p);
    release(t.site.get());
    t.site.set(std::ptr::null_mut());
    if site.is_null() { return S_OK; }
    add_ref(site);
    t.site.set(site);
    let mut svc: *mut c_void = std::ptr::null_mut();
    let mut hr = (vt::<UnkVtbl>(site).qi)(site, &IID_TREESERVICE2, &mut svc);
    HAS_TS2.store(hr == S_OK && !svc.is_null(), Ordering::SeqCst);
    if hr != S_OK || svc.is_null() { log("IVisualTreeService2 missing - Windows values are cleared instead of restored"); hr = (vt::<UnkVtbl>(site).qi)(site, &IID_TREESERVICE, &mut svc); }
    if hr != S_OK || svc.is_null() { log(&format!("no IVisualTreeService (0x{:08X})", hr as u32)); return E_FAIL; }
    t.svc.set(svc);
    {
        let mut st = STATE.lock().unwrap();
        st.generation += 1;
        st.rules = load_rules();
        st.pending_clear = true;
        st.ok = 0; st.fail = 0;
        t.gen.set(st.generation);
        log(&format!("module ready in Explorer pid {} (generation {}, {} rule(s))", std::process::id(), st.generation, st.rules.len()));
    }
    let _ = std::fs::write(format!("{}\\cuteshell-tap.pid", dir()), std::process::id().to_string());
    // AdviseVisualTreeChange must not run inside SetSite (it would deadlock): do it from a worker thread
    add_ref(svc);
    t.refs.fetch_add(1, Ordering::SeqCst);
    let (svc_u, cb_u) = (svc as usize, cb_ptr(t) as usize);
    std::thread::spawn(move || unsafe {
        let (svc, cb) = (svc_u as *mut c_void, cb_u as *mut c_void);
        CoInitializeEx(std::ptr::null_mut(), 0);
        let hr = (vt::<TreeServiceVtbl>(svc).advise)(svc, cb);
        if hr != S_OK { log(&format!("AdviseVisualTreeChange failed 0x{:08X}", hr as u32)); }
        release(svc);
        c_rel(cb);
    });
    S_OK
}

unsafe extern "system" fn get_site(p: *mut c_void, riid: *const GUID, ppv: *mut *mut c_void) -> i32 {
    let s = from_site(p).site.get();
    if s.is_null() { *ppv = std::ptr::null_mut(); return E_FAIL; }
    (vt::<UnkVtbl>(s).qi)(s, riid, ppv)
}

unsafe extern "system" fn on_change(p: *mut c_void, _rel: ParentChildRelation, el: VisualElement, mutation: i32) -> i32 {
    if mutation != 0 { return S_OK; }   // Add only
    let t = from_cb(p);
    let svc = t.svc.get();
    if svc.is_null() { return S_OK; }
    let mut st = match STATE.lock() { Ok(s) => s, Err(_) => return S_OK };
    if st.generation != t.gen.get() { return S_OK; }   // an older instance: the newest one is in charge
    if st.pending_clear {
        st.pending_clear = false;
        let old = std::mem::take(&mut st.applied);
        for (h, idx, _) in old.into_iter().rev() {
            let v = vt::<TreeServiceVtbl>(svc);
            // Windows' own value back: the first original ever seen for this element/property
            let orig = st.originals.iter().find(|o| o.0 == h && o.1 == idx).map(|o| o.2).unwrap_or(0);
            if orig != 0 && (v.set_property)(svc, h, orig, idx) == S_OK { continue; }
            (v.clear_property)(svc, h, idx);
        }
    }
    let ty = bstr_to_string(el.Type);
    let name = bstr_to_string(el.Name);
    let key = if name.is_empty() { ty.clone() } else { format!("{}#{}", ty, name) };
    if (ty.starts_with("Taskbar.") || ty.starts_with("SystemTray.") || name.starts_with("Background") || name == "Icon") && st.seen.len() < 400 && !st.seen.contains(&key) {
        st.seen.push(key.clone());
        log(&format!("element {}", key));
    }
    let todo: Vec<(String, String)> = st.rules.iter()
        .filter(|r| r.ty == ty && r.name.as_ref().map(|n| *n == name).unwrap_or(true))
        .map(|r| (r.prop.clone(), r.value.clone())).collect();
    for (prop, value) in todo {
        match set_prop(svc, el.Handle, &prop, &value) {
            Ok((idx, orig)) => {
                if orig != 0 && !st.originals.iter().any(|o| o.0 == el.Handle && o.1 == idx) { st.originals.push((el.Handle, idx, orig)); }
                st.applied.push((el.Handle, idx, orig)); st.ok += 1; if st.ok <= 12 { log(&format!("set {} {} = {} (original {})", key, prop, value, if orig != 0 { "kept" } else { "already kept" })); }
            }
            Err(e) => { st.fail += 1; if st.fail <= 12 { log(&format!("rule {} {} = {} failed: {}", key, prop, value, e)); } }
        }
    }
    S_OK
}

unsafe extern "system" fn on_state(_p: *mut c_void, _e: u64, _s: i32, _c: *const u16) -> i32 { S_OK }

static SITE_VTBL: SiteVtbl = SiteVtbl { unk: UnkVtbl { qi: s_qi, add_ref: s_add, release: s_rel }, set_site, get_site };
static CB_VTBL: CallbackVtbl = CallbackVtbl { unk: UnkVtbl { qi: c_qi, add_ref: c_add, release: c_rel }, on_change, on_state };

// ---------------------------------------------------------------- class factory
#[repr(C)] struct FactoryVtbl {
    unk: UnkVtbl,
    create_instance: unsafe extern "system" fn(*mut c_void, *mut c_void, *const GUID, *mut *mut c_void) -> i32,
    lock_server: unsafe extern "system" fn(*mut c_void, i32) -> i32,
}
#[repr(C)] struct Factory { vtbl: *const FactoryVtbl }
unsafe impl Sync for Factory {}

unsafe extern "system" fn f_qi(p: *mut c_void, r: *const GUID, o: *mut *mut c_void) -> i32 {
    if *r == IID_IUNKNOWN || *r == IID_ICLASSFACTORY { *o = p; S_OK } else { *o = std::ptr::null_mut(); E_NOINTERFACE }
}
unsafe extern "system" fn f_ref(_p: *mut c_void) -> u32 { 1 }
unsafe extern "system" fn f_create(_p: *mut c_void, outer: *mut c_void, riid: *const GUID, ppv: *mut *mut c_void) -> i32 {
    if !outer.is_null() { return CLASS_E_NOAGGREGATION; }
    let t = Box::into_raw(Box::new(Tap { site_vtbl: &SITE_VTBL, cb_vtbl: &CB_VTBL, refs: AtomicU32::new(1), site: Cell::new(std::ptr::null_mut()), svc: Cell::new(std::ptr::null_mut()), gen: Cell::new(0) }));
    let hr = tap_qi(&*t, riid, ppv);
    tap_release(&*t);
    hr
}
unsafe extern "system" fn f_lock(_p: *mut c_void, _l: i32) -> i32 { S_OK }

static FACTORY_VTBL: FactoryVtbl = FactoryVtbl { unk: UnkVtbl { qi: f_qi, add_ref: f_ref, release: f_ref }, create_instance: f_create, lock_server: f_lock };
static FACTORY: Factory = Factory { vtbl: &FACTORY_VTBL };

#[no_mangle]
pub unsafe extern "system" fn DllGetClassObject(rclsid: *const GUID, riid: *const GUID, ppv: *mut *mut c_void) -> i32 {
    if ppv.is_null() { return E_POINTER; }
    *ppv = std::ptr::null_mut();
    if *rclsid != CLSID_TAP { return CLASS_E_CLASSNOTAVAILABLE; }
    f_qi(&FACTORY as *const Factory as *mut c_void, riid, ppv)
}

#[no_mangle]
pub extern "system" fn DllCanUnloadNow() -> i32 { S_FALSE }   // stays loaded until Explorer restarts
