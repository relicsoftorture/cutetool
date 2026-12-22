// Taskbar backend: Windows' own settings (registry / appbar API) + the look, done by the CuteShell
// Explorer module (cuteshell_tap.dll) through Windows' XAML diagnostics API - no hooks, no patching.
use crate::cfg::Cfg;
use crate::compat::Compat;
use crate::reg::{self, Val};
use crate::win::*;

const ADV: &str = "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced";
pub const TAP_CLSID: GUID = GUID { d1: 0x6C7A_3E2B, d2: 0x9F1D, d3: 0x4C58, d4: [0xA1, 0xE4, 0xC0, 0xFE, 0x5E, 0xA1, 0x1E, 0x01] };

pub fn rules_path() -> String { format!("{}\\cuteshell-taskbar.txt", root()) }

fn color(hex: &str, alpha_pct: i32) -> String {
    let h = hex.trim().trim_start_matches('#');
    let rgb = if h.len() >= 6 && u32::from_str_radix(&h[h.len() - 6..], 16).is_ok() { h[h.len() - 6..].to_uppercase() } else { "160F11".into() };
    format!("#{:02X}{}", (alpha_pct.clamp(0, 100) * 255 + 50) / 100, rgb)
}

/// The XAML rules the Explorer module applies. Element names checked on build 26100 (CI) - see the module log.
pub fn rules(c: &Cfg) -> Vec<String> {
    let mut r = Vec::new();
    let style = c.s("taskbar.style");
    let op = c.n("taskbar.opacity", 0, 100, 35);
    let fill = match style.as_str() {
        "glass" => Some(color("#160F11", op)),
        "tint" => Some(color(&c.raw("taskbar.tint"), op)),
        "clear" => Some("#00000000".to_string()),
        _ => None,
    };
    let fill_set = fill.is_some();
    if let Some(f) = fill { r.push(format!("Windows.UI.Xaml.Shapes.Rectangle#BackgroundFill | Fill | {}", f)); }
    if fill_set && c.s("taskbar.shape") == "floating" {
        r.push("Windows.UI.Xaml.Shapes.Rectangle#BackgroundFill | Margin | 8,4,8,4".into());
        r.push("Windows.UI.Xaml.Shapes.Rectangle#BackgroundFill | RadiusX | 12".into());
        r.push("Windows.UI.Xaml.Shapes.Rectangle#BackgroundFill | RadiusY | 12".into());
    }
    if let Some(i) = crate::look::hex(&c.raw("taskbar.indicator")) { r.push(format!("Windows.UI.Xaml.Shapes.Rectangle#RunningIndicator | Fill | #FF{:06X}", i)); }
    if style != "windows" && (c.on("taskbar.hide_line") || c.s("taskbar.shape") == "floating") { r.push("Windows.UI.Xaml.Shapes.Rectangle#BackgroundStroke | Visibility | Collapsed".into()); }
    // icon spacing / icon size: tested on 24H2 - Explorer lays the buttons out in native code, so XAML margins
    // push the Start button off-screen and icon Width/Height are refused. Not offered (would need patching Explorer).
    r
}

/// Windows' own taskbar settings. Returns what changed.
pub fn apply_settings(c: &Cfg, cp: &Compat) -> Vec<String> {
    let mut ch = Vec::new();
    let d = |ch: &mut Vec<String>, name: &str, v: u32, what: &str| { if reg::tweak(HKCU, ADV, name, Val::Dword(v)) { ch.push(what.to_string()); } };
    match c.s("taskbar.alignment").as_str() { "left" => d(&mut ch, "TaskbarAl", 0, "alignment left"), "center" => d(&mut ch, "TaskbarAl", 1, "alignment center"), _ => {} }
    let glom = match c.s("taskbar.labels").as_str() { "combine" => Some(0), "when_full" => Some(1), "never" => Some(2), _ => None };
    if let Some(g) = glom {
        if g > 0 && !cp.never_combine { ch.push("labels: not supported on this build - skipped".into()); }
        else { d(&mut ch, "TaskbarGlomLevel", g, "labels"); d(&mut ch, "MMTaskbarGlomLevel", g, "labels (other monitors)"); }
    }
    match c.s("taskbar.multimon").as_str() {
        "off" => d(&mut ch, "MMTaskbarEnabled", 0, "multi-monitor off"),
        "all" => { d(&mut ch, "MMTaskbarEnabled", 1, "multi-monitor on"); d(&mut ch, "MMTaskbarMode", 0, "multi-monitor: all windows"); }
        "main_and_open" => { d(&mut ch, "MMTaskbarEnabled", 1, "multi-monitor on"); d(&mut ch, "MMTaskbarMode", 1, "multi-monitor: main + where open"); }
        "open" => { d(&mut ch, "MMTaskbarEnabled", 1, "multi-monitor on"); d(&mut ch, "MMTaskbarMode", 2, "multi-monitor: where open"); }
        _ => {}
    }
    match c.s("taskbar.taskview").as_str() { "on" => d(&mut ch, "ShowTaskViewButton", 1, "Task View on"), "off" => d(&mut ch, "ShowTaskViewButton", 0, "Task View off"), _ => {} }
    if cp.clock_seconds { match c.s("taskbar.seconds").as_str() { "on" => d(&mut ch, "ShowSecondsInSystemClock", 1, "clock seconds on"), "off" => d(&mut ch, "ShowSecondsInSystemClock", 0, "clock seconds off"), _ => {} } }
    let search = match c.s("taskbar.search").as_str() { "hidden" => Some(0), "icon" => Some(1), "box" => Some(2), _ => None };
    if let Some(s) = search { if reg::tweak(HKCU, "Software\\Microsoft\\Windows\\CurrentVersion\\Search", "SearchboxTaskbarMode", Val::Dword(s)) { ch.push("search button".into()); } }
    match c.s("taskbar.autohide").as_str() { "on" => if set_autohide(true) { ch.push("auto-hide on".into()) }, "off" => if set_autohide(false) { ch.push("auto-hide off".into()) }, _ => {} }
    if !ch.is_empty() { broadcast_setting("TraySettings"); }
    ch
}

fn autohide_state() -> bool {
    let mut d = APPBARDATA { cbSize: std::mem::size_of::<APPBARDATA>() as u32, hWnd: taskbar(), uCallbackMessage: 0, uEdge: 0, rc: RECT::default(), lParam: 0 };
    unsafe { SHAppBarMessage(4, &mut d) & 1 == 1 }
}

fn set_autohide(on: bool) -> bool {
    if autohide_state() == on { return false; }
    let f = format!("{}\\cuteshell-autohide.txt", root());
    if !std::path::Path::new(&f).exists() { let _ = std::fs::write(&f, if autohide_state() { "1" } else { "0" }); }
    let mut d = APPBARDATA { cbSize: std::mem::size_of::<APPBARDATA>() as u32, hWnd: taskbar(), uCallbackMessage: 0, uEdge: 0, rc: RECT::default(), lParam: if on { 1 } else { 2 } };
    unsafe { SHAppBarMessage(10, &mut d); }
    true
}

pub fn restore_autohide() {
    let f = format!("{}\\cuteshell-autohide.txt", root());
    if let Ok(t) = std::fs::read_to_string(&f) { set_autohide(t.trim() == "1"); let _ = std::fs::remove_file(&f); }
}

/// Write the rules file and (re)load the Explorer module so it picks them up.
pub fn apply_look(c: &Cfg, cp: &Compat) -> Result<String, String> {
    let r = rules(c);
    let gen = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_millis()).unwrap_or(0);
    let body = format!("# CuteShell taskbar rules (written by cuteshell.exe) - Type#Name | Property | Value\r\n# generation {}\r\n{}\r\n", gen, r.join("\r\n"));
    std::fs::write(rules_path(), body).map_err(|e| e.to_string())?;
    if !cp.xaml_taskbar { return Err("no Windows 11 XAML taskbar running - taskbar look skipped".into()); }
    let loaded = tap_loaded();
    if r.is_empty() && !loaded { return Ok("Windows' own taskbar look (module not loaded)".into()); }
    inject().map(|n| format!("{} taskbar rule(s) sent to the Explorer module ({})", r.len(), n))
}

pub fn tap_loaded() -> bool { std::path::Path::new(&format!("{}\\cuteshell-tap.pid", root())).exists() && {
    let pid = std::fs::read_to_string(format!("{}\\cuteshell-tap.pid", root())).ok().and_then(|s| s.trim().parse::<u32>().ok()).unwrap_or(0);
    pid != 0 && pid == explorer_pid()
} }

pub fn explorer_pid() -> u32 { let mut pid = 0u32; unsafe { GetWindowThreadProcessId(taskbar(), &mut pid); } pid }

fn exe_dir() -> String {
    let mut buf = vec![0u16; 1024];
    let n = unsafe { GetModuleFileNameW(0, buf.as_mut_ptr(), 1024) } as usize;
    let p = String::from_utf16_lossy(&buf[..n]);
    p.rsplit_once('\\').map(|(d, _)| d.to_string()).unwrap_or_default()
}

/// Copy the module to a versioned name (so CuteTool updates never hit a file Explorer has open) and load it.
pub fn inject() -> Result<String, String> {
    let src = format!("{}\\cuteshell_tap.dll", exe_dir());
    let meta = std::fs::metadata(&src).map_err(|_| format!("module missing: {}", src))?;
    let stamp = meta.modified().ok().and_then(|t| t.duration_since(std::time::UNIX_EPOCH).ok()).map(|d| d.as_secs()).unwrap_or(0);
    let dir = format!("{}\\cuteshell", root());
    let _ = std::fs::create_dir_all(&dir);
    let dll = format!("{}\\tap-{}-{}.dll", dir, meta.len(), stamp);
    if !std::path::Path::new(&dll).exists() {
        std::fs::copy(&src, &dll).map_err(|e| format!("copy module: {}", e))?;
        // tidy older copies that are no longer loaded (a loaded one simply fails to delete)
        if let Ok(rd) = std::fs::read_dir(&dir) { for e in rd.flatten() { let p = e.path(); if p.to_string_lossy() != dll.as_str() { let _ = std::fs::remove_file(p); } } }
    }
    let pid = explorer_pid();
    if pid == 0 { return Err("Explorer's taskbar is not running".into()); }
    unsafe {
        let name = wide("Windows.UI.Xaml.dll");
        let lib = LoadLibraryExW(name.as_ptr(), 0, 0x0000_0800);
        if lib == 0 { return Err("Windows.UI.Xaml.dll not found".into()); }
        let f = GetProcAddress(lib, b"InitializeXamlDiagnosticsEx\0".as_ptr());
        if f.is_null() { return Err("InitializeXamlDiagnosticsEx not available".into()); }
        type Ixde = unsafe extern "system" fn(*const u16, u32, *const u16, *const u16, GUID, *const u16) -> i32;
        let ixde: Ixde = std::mem::transmute(f);
        let path = wide(&dll);
        let empty = wide("");
        let init = wide(&rules_path());
        let mut last = 0;
        for i in 1..=200 {
            let conn = wide(&format!("VisualDiagConnection{}", i));   // the XAML runtime's own endpoint names
            let hr = ixde(conn.as_ptr(), pid, empty.as_ptr(), path.as_ptr(), TAP_CLSID, init.as_ptr());
            if hr == 0 { log(&format!("module loaded into Explorer pid {} (connection {})", pid, i)); return Ok(format!("connection {}", i)); }
            last = hr;
            if hr as u32 != 0x8007_0490 && hr as u32 != 0x8007_00B7 { break; }   // NOT_FOUND / ALREADY_EXISTS -> try the next name
        }
        log(&format!("module load failed: 0x{:08X}", last as u32));
        Err(format!("loading the Explorer module failed (0x{:08X})", last as u32))
    }
}

/// Restart Explorer (Windows restarts it by itself). Only when a setting really needs it.
pub fn restart_explorer() {
    let pid = explorer_pid();
    if pid == 0 { return; }
    unsafe {
        let h = OpenProcess(0x0001, 0, pid);
        if h != 0 { TerminateProcess(h, 1); CloseHandle(h); }
        for _ in 0..75 { Sleep(200); if taskbar() != 0 && explorer_pid() != pid { break; } }   // Windows restarts the shell itself (AutoRestartShell)
        if taskbar() == 0 { let e = wide("explorer.exe"); let op = wide("open"); ShellExecuteW(0, op.as_ptr(), e.as_ptr(), std::ptr::null(), std::ptr::null(), 1); }
    }
}
