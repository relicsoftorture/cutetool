// CuteShell taskbar module. Windows loads this into Explorer through InitializeXamlDiagnosticsEx
// (the XAML diagnostics API Visual Studio's Live Visual Tree uses). It does not hook or patch anything:
// it watches the taskbar's XAML tree and sets ordinary XAML properties (Fill, Visibility, Padding, ...)
// listed in %LOCALAPPDATA%\CuteOS\cuteshell-taskbar.txt. Clearing those properties restores Windows' look.
#![allow(non_snake_case)]

use std::cell::{Cell, RefCell};
use std::collections::HashSet;
use std::ffi::c_void;
use std::sync::Mutex;
use windows::core::*;
use windows::Win32::Foundation::*;
use windows::Win32::System::Com::*;
use windows::Win32::System::Ole::*;
use windows::Win32::UI::Xaml::Diagnostics::*;

const CLSID_TAP: GUID = GUID::from_u128(0x6C7A3E2B_9F1D_4C58_A1E4_C0FE5EA11E01);

struct Rule { ty: String, name: Option<String>, prop: String, value: String }

struct State { generation: u64, rules: Vec<Rule>, applied: Vec<(u64, u32)>, pending_clear: bool, seen: HashSet<String> }

static STATE: Mutex<State> = Mutex::new(State { generation: 0, rules: Vec::new(), applied: Vec::new(), pending_clear: false, seen: HashSet::new() });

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

fn pw(p: &PCWSTR) -> String { if p.is_null() { String::new() } else { unsafe { p.to_string().unwrap_or_default() } } }

/// Find `prop` on element `h`, create `value` with the property's own type, set it. Returns the property index.
unsafe fn set_prop(svc: &IVisualTreeService, h: u64, prop: &str, value: &str) -> std::result::Result<u32, String> {
    let mut sc = 0u32;
    let mut srcs: *mut PropertyChainSource = std::ptr::null_mut();
    let mut pc = 0u32;
    let mut props: *mut PropertyChainValue = std::ptr::null_mut();
    svc.GetPropertyValuesChain(h, &mut sc, &mut srcs, &mut pc, &mut props).map_err(|e| format!("GetPropertyValuesChain: {}", e))?;
    let mut found: Option<(u32, String)> = None;
    if !props.is_null() {
        for p in std::slice::from_raw_parts(props, pc as usize) {
            if pw(&p.PropertyName) == prop { found = Some((p.Index, pw(&p.ValueType))); break; }
        }
        CoTaskMemFree(Some(props as *const c_void));
    }
    if !srcs.is_null() { CoTaskMemFree(Some(srcs as *const c_void)); }
    let (idx, vt) = found.ok_or_else(|| format!("no property {}", prop))?;
    let mut types: Vec<String> = Vec::new();
    if vt.contains("Brush") { types.push("Windows.UI.Xaml.Media.SolidColorBrush".into()); }
    types.push(vt.clone());
    if !vt.contains('.') { types.push(format!("Windows.Foundation.{}", vt)); }
    let mut last = String::new();
    for t in &types {
        match svc.CreateInstance(&BSTR::from(t.as_str()), &BSTR::from(value)) {
            Ok(vh) => { svc.SetProperty(h, vh, idx).map_err(|e| format!("SetProperty {}: {}", prop, e))?; return Ok(idx); }
            Err(e) => last = format!("CreateInstance {} '{}': {}", t, value, e),
        }
    }
    Err(last)
}

#[implement(IObjectWithSite, IVisualTreeServiceCallback, IVisualTreeServiceCallback2)]
struct Tap { site: RefCell<Option<IUnknown>>, svc: RefCell<Option<IVisualTreeService>>, gen: Cell<u64> }

impl IObjectWithSite_Impl for Tap_Impl {
    fn SetSite(&self, punksite: Option<&IUnknown>) -> Result<()> {
        *self.site.borrow_mut() = punksite.cloned();
        let Some(site) = punksite else { return Ok(()) };
        let svc: IVisualTreeService = site.cast()?;
        {
            let mut st = STATE.lock().unwrap();
            st.generation += 1;
            st.rules = load_rules();
            st.pending_clear = true;
            self.gen.set(st.generation);
            log(&format!("module ready in Explorer pid {} (generation {}, {} rule(s))", std::process::id(), st.generation, st.rules.len()));
        }
        let _ = std::fs::write(format!("{}\\cuteshell-tap.pid", dir()), std::process::id().to_string());
        *self.svc.borrow_mut() = Some(svc.clone());
        let me: IVisualTreeServiceCallback = self.cast()?;
        let (svc_raw, me_raw) = (svc.into_raw() as usize, me.into_raw() as usize);
        // AdviseVisualTreeChange must not be called from inside SetSite (it would deadlock)
        std::thread::spawn(move || unsafe {
            let _ = CoInitializeEx(None, COINIT_MULTITHREADED);
            let svc = IVisualTreeService::from_raw(svc_raw as *mut c_void);
            let me = IVisualTreeServiceCallback::from_raw(me_raw as *mut c_void);
            if let Err(e) = svc.AdviseVisualTreeChange(&me) { log(&format!("AdviseVisualTreeChange failed: {}", e)); }
        });
        Ok(())
    }

    fn GetSite(&self, riid: *const GUID, ppvsite: *mut *mut c_void) -> Result<()> {
        match &*self.site.borrow() { Some(s) => unsafe { s.query(riid, ppvsite).ok() }, None => Err(E_FAIL.into()) }
    }
}

impl IVisualTreeServiceCallback_Impl for Tap_Impl {
    fn OnVisualTreeChange(&self, _relation: &ParentChildRelation, element: &VisualElement, mutationtype: VisualMutationType) -> Result<()> {
        if mutationtype != Add { return Ok(()); }
        let svc = match &*self.svc.borrow() { Some(s) => s.clone(), None => return Ok(()) };
        let mut st = match STATE.lock() { Ok(s) => s, Err(_) => return Ok(()) };
        if st.generation != self.gen.get() { return Ok(()); }   // an older module instance: the newest one is in charge
        if st.pending_clear {
            st.pending_clear = false;
            let old = std::mem::take(&mut st.applied);
            for (h, idx) in old { let _ = unsafe { svc.ClearProperty(h, idx) }; }
        }
        let ty = element.Type.to_string();
        let name = element.Name.to_string();
        // one-time map of the taskbar's element types, so rules can be checked against this Windows build
        let key = if name.is_empty() { ty.clone() } else { format!("{}#{}", ty, name) };
        if (ty.starts_with("Taskbar.") || ty.starts_with("SystemTray.") || name.starts_with("Background") || name == "Icon") && st.seen.len() < 400 && st.seen.insert(key.clone()) {
            log(&format!("element {}", key));
        }
        let todo: Vec<(String, String)> = st.rules.iter()
            .filter(|r| r.ty == ty && r.name.as_ref().map(|n| *n == name).unwrap_or(true))
            .map(|r| (r.prop.clone(), r.value.clone())).collect();
        for (prop, value) in todo {
            match unsafe { set_prop(&svc, element.Handle, &prop, &value) } {
                Ok(idx) => st.applied.push((element.Handle, idx)),
                Err(e) => log(&format!("rule {} {}={} failed: {}", key, prop, value, e)),
            }
        }
        Ok(())
    }
}

impl IVisualTreeServiceCallback2_Impl for Tap_Impl {
    fn OnElementStateChanged(&self, _element: u64, _elementstate: VisualElementState, _context: &PCWSTR) -> Result<()> { Ok(()) }
}

#[implement(IClassFactory)]
struct Factory;

impl IClassFactory_Impl for Factory_Impl {
    fn CreateInstance(&self, punkouter: Option<&IUnknown>, riid: *const GUID, ppvobject: *mut *mut c_void) -> Result<()> {
        if punkouter.is_some() { return Err(CLASS_E_NOAGGREGATION.into()); }
        let tap: IUnknown = Tap { site: RefCell::new(None), svc: RefCell::new(None), gen: Cell::new(0) }.into();
        unsafe { tap.query(riid, ppvobject).ok() }
    }
    fn LockServer(&self, _flock: BOOL) -> Result<()> { Ok(()) }
}

#[no_mangle]
pub unsafe extern "system" fn DllGetClassObject(rclsid: *const GUID, riid: *const GUID, ppv: *mut *mut c_void) -> HRESULT {
    if *rclsid != CLSID_TAP { return CLASS_E_CLASSNOTAVAILABLE; }
    let f: IClassFactory = Factory.into();
    f.query(riid, ppv)
}

#[no_mangle]
pub extern "system" fn DllCanUnloadNow() -> HRESULT { S_FALSE }   // stays loaded until Explorer restarts
