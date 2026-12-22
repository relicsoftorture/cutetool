// Win32 declarations CuteShell needs (no crates).
#![allow(non_snake_case, non_camel_case_types, dead_code, clippy::upper_case_acronyms)]
use std::ffi::c_void;

pub type HWND = isize;
pub type HDC = isize;
pub type HKEY = isize;

#[repr(C)] #[derive(Clone, Copy, Default, Debug)] pub struct POINT { pub x: i32, pub y: i32 }
#[repr(C)] #[derive(Clone, Copy, Default, Debug)] pub struct RECT { pub left: i32, pub top: i32, pub right: i32, pub bottom: i32 }
#[repr(C)] #[derive(Clone, Copy, Default)] pub struct SIZE { pub cx: i32, pub cy: i32 }
#[repr(C)] #[derive(Clone, Copy, Default, PartialEq, Eq)] pub struct GUID { pub d1: u32, pub d2: u16, pub d3: u16, pub d4: [u8; 8] }
#[repr(C)] pub struct WNDCLASSEXW {
    pub cbSize: u32, pub style: u32, pub lpfnWndProc: unsafe extern "system" fn(HWND, u32, usize, isize) -> isize,
    pub cbClsExtra: i32, pub cbWndExtra: i32, pub hInstance: isize, pub hIcon: isize, pub hCursor: isize, pub hbrBackground: isize,
    pub lpszMenuName: *const u16, pub lpszClassName: *const u16, pub hIconSm: isize,
}
#[repr(C)] pub struct MSG { pub hwnd: HWND, pub message: u32, pub wParam: usize, pub lParam: isize, pub time: u32, pub pt: POINT, pub lPrivate: u32 }
#[repr(C)] #[derive(Clone, Copy)] pub struct BITMAPINFOHEADER {
    pub biSize: u32, pub biWidth: i32, pub biHeight: i32, pub biPlanes: u16, pub biBitCount: u16, pub biCompression: u32,
    pub biSizeImage: u32, pub biXPelsPerMeter: i32, pub biYPelsPerMeter: i32, pub biClrUsed: u32, pub biClrImportant: u32,
}
#[repr(C)] pub struct BITMAPINFO { pub bmiHeader: BITMAPINFOHEADER, pub bmiColors: [u32; 4] }
#[repr(C)] pub struct ICONINFO { pub fIcon: i32, pub xHotspot: u32, pub yHotspot: u32, pub hbmMask: isize, pub hbmColor: isize }
#[repr(C)] pub struct BITMAP { pub bmType: i32, pub bmWidth: i32, pub bmHeight: i32, pub bmWidthBytes: i32, pub bmPlanes: u16, pub bmBitsPixel: u16, pub bmBits: *mut c_void }
#[repr(C)] pub struct MONITORINFO { pub cbSize: u32, pub rcMonitor: RECT, pub rcWork: RECT, pub dwFlags: u32 }
#[repr(C)] pub struct BLENDFUNCTION { pub BlendOp: u8, pub BlendFlags: u8, pub SourceConstantAlpha: u8, pub AlphaFormat: u8 }
#[repr(C)] pub struct SHFILEINFOW { pub hIcon: isize, pub iIcon: i32, pub dwAttributes: u32, pub szDisplayName: [u16; 260], pub szTypeName: [u16; 80] }
#[repr(C)] pub struct KBDLLHOOKSTRUCT { pub vkCode: u32, pub scanCode: u32, pub flags: u32, pub time: u32, pub dwExtraInfo: usize }
#[repr(C)] #[derive(Clone, Copy)] pub struct KEYBDINPUT { pub wVk: u16, pub wScan: u16, pub dwFlags: u32, pub time: u32, pub dwExtraInfo: usize }
#[repr(C)] #[derive(Clone, Copy)] pub struct INPUT { pub kind: u32, pub ki: KEYBDINPUT, pub _pad: [u8; 8] }
#[repr(C)] pub struct APPBARDATA { pub cbSize: u32, pub hWnd: HWND, pub uCallbackMessage: u32, pub uEdge: u32, pub rc: RECT, pub lParam: isize }
#[repr(C)] pub struct TRACKMOUSEEVENT { pub cbSize: u32, pub dwFlags: u32, pub hwndTrack: HWND, pub dwHoverTime: u32 }
#[repr(C)] #[derive(Clone, Copy)] pub struct VARIANT { pub vt: u16, pub r1: u16, pub r2: u16, pub r3: u16, pub val: usize, pub extra: usize }
#[repr(C)] pub struct PROCESSENTRY32W { pub dwSize: u32, pub cntUsage: u32, pub th32ProcessID: u32, pub th32DefaultHeapID: usize, pub th32ModuleID: u32, pub cntThreads: u32, pub th32ParentProcessID: u32, pub pcPriClassBase: i32, pub dwFlags: u32, pub szExeFile: [u16; 260] }
#[repr(C)] pub struct OSVERSIONINFOW { pub size: u32, pub major: u32, pub minor: u32, pub build: u32, pub platform: u32, pub csd: [u16; 128] }

#[link(name = "user32")]
extern "system" {
    pub fn RegisterClassExW(c: *const WNDCLASSEXW) -> u16;
    pub fn CreateWindowExW(ex: u32, cls: *const u16, name: *const u16, style: u32, x: i32, y: i32, w: i32, h: i32, parent: HWND, menu: isize, inst: isize, param: *mut c_void) -> HWND;
    pub fn DefWindowProcW(h: HWND, m: u32, w: usize, l: isize) -> isize;
    pub fn GetMessageW(m: *mut MSG, h: HWND, a: u32, b: u32) -> i32;
    pub fn PeekMessageW(m: *mut MSG, h: HWND, a: u32, b: u32, r: u32) -> i32;
    pub fn TranslateMessage(m: *const MSG) -> i32;
    pub fn DispatchMessageW(m: *const MSG) -> isize;
    pub fn PostQuitMessage(code: i32);
    pub fn SetTimer(h: HWND, id: usize, ms: u32, f: *const c_void) -> usize;
    pub fn KillTimer(h: HWND, id: usize) -> i32;
    pub fn GetCursorPos(p: *mut POINT) -> i32;
    pub fn MonitorFromPoint(p: POINT, flags: u32) -> isize;
    pub fn MonitorFromWindow(h: HWND, flags: u32) -> isize;
    pub fn GetMonitorInfoW(m: isize, mi: *mut MONITORINFO) -> i32;
    pub fn UpdateLayeredWindow(h: HWND, dst: HDC, pt: *const POINT, sz: *const SIZE, src: HDC, spt: *const POINT, key: u32, bf: *const BLENDFUNCTION, flags: u32) -> i32;
    pub fn ShowWindow(h: HWND, cmd: i32) -> i32;
    pub fn GetForegroundWindow() -> HWND;
    pub fn SetForegroundWindow(h: HWND) -> i32;
    pub fn GetWindowRect(h: HWND, r: *mut RECT) -> i32;
    pub fn GetWindowLongPtrW(h: HWND, i: i32) -> isize;
    pub fn GetClassNameW(h: HWND, s: *mut u16, n: i32) -> i32;
    pub fn GetDC(h: HWND) -> HDC;
    pub fn ReleaseDC(h: HWND, dc: HDC) -> i32;
    pub fn GetIconInfo(i: isize, ii: *mut ICONINFO) -> i32;
    pub fn DestroyIcon(i: isize) -> i32;
    pub fn CreatePopupMenu() -> isize;
    pub fn AppendMenuW(m: isize, f: u32, id: usize, s: *const u16) -> i32;
    pub fn TrackPopupMenu(m: isize, f: u32, x: i32, y: i32, r: i32, h: HWND, rc: *const c_void) -> i32;
    pub fn DestroyMenu(m: isize) -> i32;
    pub fn LoadCursorW(i: isize, n: *const u16) -> isize;
    pub fn SetCursor(c: isize) -> isize;
    pub fn SetProcessDpiAwarenessContext(c: isize) -> i32;
    pub fn FindWindowW(cls: *const u16, name: *const u16) -> HWND;
    pub fn FindWindowExW(parent: HWND, after: HWND, cls: *const u16, name: *const u16) -> HWND;
    pub fn PostMessageW(h: HWND, m: u32, w: usize, l: isize) -> i32;
    pub fn SendMessageTimeoutW(h: HWND, m: u32, w: usize, l: isize, f: u32, t: u32, r: *mut usize) -> isize;
    pub fn GetWindowThreadProcessId(h: HWND, pid: *mut u32) -> u32;
    pub fn RegisterWindowMessageW(s: *const u16) -> u32;
    pub fn SetWindowsHookExW(id: i32, f: unsafe extern "system" fn(i32, usize, isize) -> isize, inst: isize, tid: u32) -> isize;
    pub fn UnhookWindowsHookEx(h: isize) -> i32;
    pub fn CallNextHookEx(h: isize, code: i32, w: usize, l: isize) -> isize;
    pub fn SendInput(n: u32, inputs: *const INPUT, cb: i32) -> u32;
    pub fn GetKeyState(vk: i32) -> i16;
    pub fn GetAsyncKeyState(vk: i32) -> i16;
    pub fn LockWorkStation() -> i32;
    pub fn ExitWindowsEx(flags: u32, reason: u32) -> i32;
    pub fn SetCapture(h: HWND) -> HWND;
    pub fn ReleaseCapture() -> i32;
    pub fn TrackMouseEvent(t: *mut TRACKMOUSEEVENT) -> i32;
    pub fn SetWinEventHook(min: u32, max: u32, module: isize, f: unsafe extern "system" fn(isize, u32, HWND, i32, i32, u32, u32), pid: u32, tid: u32, flags: u32) -> isize;
    pub fn SetWindowPos(h: HWND, after: HWND, x: i32, y: i32, w: i32, hh: i32, flags: u32) -> i32;
    pub fn IsWindowVisible(h: HWND) -> i32;
    pub fn IsWindow(h: HWND) -> i32;
    pub fn IsHungAppWindow(h: HWND) -> i32;
    pub fn GetAncestor(h: HWND, f: u32) -> HWND;
    pub fn ClientToScreen(h: HWND, p: *mut POINT) -> i32;
    pub fn AllowSetForegroundWindow(pid: u32) -> i32;
    pub fn ChangeWindowMessageFilterEx(h: HWND, m: u32, action: u32, info: *mut c_void) -> i32;
    pub fn PostThreadMessageW(tid: u32, m: u32, w: usize, l: isize) -> i32;
    pub fn SetCoalescableTimer(h: HWND, id: usize, ms: u32, f: *const c_void, tol: u32) -> usize;
    pub fn EmptyClipboard() -> i32;
    pub fn SetClipboardData(fmt: u32, h: isize) -> isize;
    pub fn GetGUIThreadInfo(tid: u32, g: *mut c_void) -> i32;
    pub fn EnumWindows(f: unsafe extern "system" fn(HWND, isize) -> i32, l: isize) -> i32;
    pub fn EnumChildWindows(h: HWND, f: unsafe extern "system" fn(HWND, isize) -> i32, l: isize) -> i32;
    pub fn OpenClipboard(h: HWND) -> i32;
    pub fn CloseClipboard() -> i32;
    pub fn GetClipboardData(fmt: u32) -> isize;
    pub fn GetSystemMetrics(i: i32) -> i32;
    pub fn SetSysColors(n: i32, idx: *const i32, c: *const u32) -> i32;
    pub fn SystemParametersInfoW(action: u32, param: u32, pv: *mut c_void, win_ini: u32) -> i32;
    pub fn GetDpiForSystem() -> u32;
    pub fn InvalidateRect(h: HWND, r: *const RECT, erase: i32) -> i32;
}
#[link(name = "advapi32")]
extern "system" {
    pub fn OpenProcessToken(p: isize, access: u32, tok: *mut isize) -> i32;
    pub fn GetTokenInformation(tok: isize, class: u32, info: *mut c_void, len: u32, ret: *mut u32) -> i32;
}
#[link(name = "dwmapi")]
extern "system" {
    pub fn DwmGetWindowAttribute(h: HWND, attr: u32, v: *mut c_void, cb: u32) -> i32;
    pub fn DwmSetWindowAttribute(h: HWND, attr: u32, v: *const c_void, cb: u32) -> i32;
}
#[link(name = "uxtheme")]
extern "system" {
    pub fn SetWindowTheme(h: HWND, sub_app: *const u16, sub_ids: *const u16) -> i32;
}
#[link(name = "gdi32")]
extern "system" {
    pub fn CreateCompatibleDC(dc: HDC) -> HDC;
    pub fn CreateDIBSection(dc: HDC, bi: *const BITMAPINFO, usage: u32, bits: *mut *mut c_void, sec: isize, off: u32) -> isize;
    pub fn SelectObject(dc: HDC, o: isize) -> isize;
    pub fn DeleteObject(o: isize) -> i32;
    pub fn DeleteDC(dc: HDC) -> i32;
    pub fn GetDIBits(dc: HDC, bm: isize, start: u32, lines: u32, bits: *mut c_void, bi: *mut BITMAPINFO, usage: u32) -> i32;
    pub fn GetObjectW(o: isize, n: i32, out: *mut c_void) -> i32;
    pub fn CreateFontW(h: i32, w: i32, e: i32, o: i32, weight: i32, i: u32, u: u32, s: u32, cs: u32, op: u32, cp: u32, q: u32, pf: u32, face: *const u16) -> isize;
    pub fn SetTextColor(dc: HDC, c: u32) -> u32;
    pub fn SetBkMode(dc: HDC, m: i32) -> i32;
    pub fn TextOutW(dc: HDC, x: i32, y: i32, s: *const u16, n: i32) -> i32;
    pub fn GetTextExtentPoint32W(dc: HDC, s: *const u16, n: i32, sz: *mut SIZE) -> i32;
    pub fn GdiFlush() -> i32;
}
#[link(name = "shell32")]
extern "system" {
    pub fn ShellExecuteW(h: HWND, op: *const u16, file: *const u16, args: *const u16, dir: *const u16, show: i32) -> isize;
    pub fn SHDefExtractIconW(file: *const u16, index: i32, flags: u32, large: *mut isize, small: *mut isize, size: u32) -> i32;
    pub fn SHGetFileInfoW(path: *const u16, attr: u32, info: *mut SHFILEINFOW, cb: u32, flags: u32) -> usize;
    pub fn SHQueryUserNotificationState(state: *mut i32) -> i32;
    pub fn SHAppBarMessage(msg: u32, data: *mut APPBARDATA) -> usize;
    pub fn SHChangeNotify(ev: i32, flags: u32, a: *const c_void, b: *const c_void);
    pub fn SHCreateItemFromParsingName(path: *const u16, bc: *mut c_void, riid: *const GUID, out: *mut *mut c_void) -> i32;
}
#[link(name = "shcore")]
extern "system" { pub fn GetDpiForMonitor(m: isize, kind: i32, x: *mut u32, y: *mut u32) -> i32; }
#[link(name = "ole32")]
extern "system" {
    pub fn CoInitializeEx(r: *mut c_void, flags: u32) -> i32;
    pub fn CoTaskMemFree(p: *mut c_void);
    pub fn CoCreateInstance(clsid: *const GUID, outer: *mut c_void, ctx: u32, iid: *const GUID, out: *mut *mut c_void) -> i32;
}
#[link(name = "oleaut32")]
extern "system" {
    pub fn SysAllocString(s: *const u16) -> *const u16;
    pub fn SysFreeString(s: *const u16);
}
#[link(name = "advapi32")]
extern "system" {
    pub fn RegCreateKeyExW(k: HKEY, sub: *const u16, r: u32, cls: *const u16, opt: u32, sam: u32, sa: *const c_void, out: *mut HKEY, disp: *mut u32) -> i32;
    pub fn RegOpenKeyExW(k: HKEY, sub: *const u16, opt: u32, sam: u32, out: *mut HKEY) -> i32;
    pub fn RegQueryValueExW(k: HKEY, name: *const u16, r: *mut u32, ty: *mut u32, data: *mut u8, len: *mut u32) -> i32;
    pub fn RegSetValueExW(k: HKEY, name: *const u16, r: u32, ty: u32, data: *const u8, len: u32) -> i32;
    pub fn RegEnumKeyExW(k: HKEY, i: u32, name: *mut u16, n: *mut u32, r: *mut u32, cls: *mut u16, cn: *mut u32, ft: *mut c_void) -> i32;
    pub fn RegDeleteValueW(k: HKEY, name: *const u16) -> i32;
    pub fn RegDeleteTreeW(k: HKEY, sub: *const u16) -> i32;
    pub fn RegCloseKey(k: HKEY) -> i32;
}
#[link(name = "kernel32")]
extern "system" {
    pub fn CreateFileMappingW(f: isize, sa: *const c_void, prot: u32, hi: u32, lo: u32, name: *const u16) -> isize;
    pub fn OpenFileMappingW(access: u32, inherit: i32, name: *const u16) -> isize;
    pub fn MapViewOfFile(m: isize, access: u32, hi: u32, lo: u32, n: usize) -> *mut c_void;
    pub fn CreateMutexW(a: *const c_void, own: i32, name: *const u16) -> isize;
    pub fn GetLastError() -> u32;
    pub fn GetModuleHandleW(n: *const u16) -> isize;
    pub fn ExpandEnvironmentStringsW(src: *const u16, dst: *mut u16, n: u32) -> u32;
    pub fn LoadLibraryExW(n: *const u16, f: isize, flags: u32) -> isize;
    pub fn GetProcAddress(m: isize, n: *const u8) -> *const c_void;
    pub fn GetModuleFileNameW(m: isize, buf: *mut u16, n: u32) -> u32;
    pub fn Sleep(ms: u32);
    pub fn GetCurrentThread() -> isize;
    pub fn SetThreadPriority(thread: isize, priority: i32) -> i32;
    pub fn GetLogicalDrives() -> u32;
    pub fn GetDriveTypeW(root: *const u16) -> u32;
    pub fn GetCurrentProcess() -> isize;
    pub fn SetPriorityClass(p: isize, c: u32) -> i32;
    pub fn OpenProcess(access: u32, inherit: i32, pid: u32) -> isize;
    pub fn TerminateProcess(p: isize, code: u32) -> i32;
    pub fn CloseHandle(h: isize) -> i32;
    pub fn AttachConsole(pid: u32) -> i32;
    pub fn GlobalAlloc(f: u32, n: usize) -> isize;
    pub fn GetCurrentThreadId() -> u32;
    pub fn GetCurrentProcessId() -> u32;
    pub fn WaitForSingleObject(h: isize, ms: u32) -> u32;
    pub fn GetTickCount64() -> u64;
    pub fn GlobalLock(h: isize) -> *mut c_void;
    pub fn GlobalUnlock(h: isize) -> i32;
    pub fn CreateToolhelp32Snapshot(flags: u32, pid: u32) -> isize;
    pub fn Process32FirstW(snap: isize, e: *mut PROCESSENTRY32W) -> i32;
    pub fn Process32NextW(snap: isize, e: *mut PROCESSENTRY32W) -> i32;
}
#[link(name = "ntdll")]
extern "system" { pub fn RtlGetVersion(v: *mut OSVERSIONINFOW) -> i32; }
#[link(name = "wtsapi32")]
extern "system" { pub fn WTSRegisterSessionNotification(h: HWND, flags: u32) -> i32; }
#[link(name = "powrprof")]
extern "system" { pub fn SetSuspendState(hibernate: u8, force: u8, wake: u8) -> u8; }

pub const HKCU: HKEY = 0x8000_0001u32 as i32 as isize;
pub const HKLM: HKEY = 0x8000_0002u32 as i32 as isize;
pub const REG_SZ: u32 = 1;
pub const REG_DWORD: u32 = 4;
pub const REG_BINARY: u32 = 3;

pub fn wide(s: &str) -> Vec<u16> { s.encode_utf16().chain(std::iter::once(0)).collect() }

pub fn expand(s: &str) -> String {
    let src = wide(s);
    let mut buf = vec![0u16; 4096];
    let n = unsafe { ExpandEnvironmentStringsW(src.as_ptr(), buf.as_mut_ptr(), buf.len() as u32) } as usize;
    if n == 0 || n > buf.len() { return s.to_string(); }
    String::from_utf16_lossy(&buf[..n - 1])
}

pub fn from_wide_ptr(p: *const u16) -> String {
    if p.is_null() { return String::new(); }
    unsafe {
        let mut n = 0;
        while *p.add(n) != 0 { n += 1; }
        String::from_utf16_lossy(std::slice::from_raw_parts(p, n))
    }
}

/// Per-user CuteShell folder (settings, backups, logs, module copy). Per-user on purpose: the agent and
/// Explorer run as the normal user and must be able to write here.
pub fn root() -> String { expand("%LOCALAPPDATA%\\CuteOS") }

pub fn log(msg: &str) {
    use std::io::Write;
    let line = format!("{}  {}\r\n", now_stamp(), msg);
    let path = format!("{}\\cuteshell.log", root());
    // keep the log under 1 MB in total: past 512 KB the current file becomes cuteshell.log.old (one generation) and a new one starts
    if std::fs::metadata(&path).map(|m| m.len() > 524_288).unwrap_or(false) {
        let _ = std::fs::remove_file(format!("{}.old", path));
        let _ = std::fs::rename(&path, format!("{}.old", path));
    }
    if let Ok(mut f) = std::fs::OpenOptions::new().create(true).append(true).open(&path) { let _ = f.write_all(line.as_bytes()); }
}

pub fn now_stamp() -> String {
    let s = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs()).unwrap_or(0);
    format!("t+{}", s)
}

/// Windows build and update revision (UBR).
pub fn build() -> (u32, u32) {
    let mut v = OSVERSIONINFOW { size: std::mem::size_of::<OSVERSIONINFOW>() as u32, major: 0, minor: 0, build: 0, platform: 0, csd: [0; 128] };
    unsafe { RtlGetVersion(&mut v); }
    let ubr = crate::reg::get_dword(HKLM, "SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion", "UBR").unwrap_or(0);
    (v.build, ubr)
}

/// Every taskbar: the main one first, then those on other monitors.
pub fn taskbars() -> Vec<HWND> {
    let mut v = Vec::new();
    let t = taskbar(); if t != 0 { v.push(t); }
    let c = wide("Shell_SecondaryTrayWnd"); let mut h = 0;
    while v.len() < 16 { h = unsafe { FindWindowExW(0, h, c.as_ptr(), std::ptr::null()) }; if h == 0 { break; } v.push(h); }
    v
}
pub fn taskbar() -> HWND { let c = wide("Shell_TrayWnd"); unsafe { FindWindowW(c.as_ptr(), std::ptr::null()) } }

/// Is the taskbar hidden behind a fullscreen window right now? (geometry only - so the Start button
/// cover comes back the moment you alt-tab, unlike Windows' "a fullscreen app is running" state)
pub unsafe fn taskbar_covered() -> bool { covered(taskbar()) }
pub unsafe fn covered(tb: HWND) -> bool {
    let fg = GetForegroundWindow();
    if fg == 0 { return false; }
    let mut cls = [0u16; 64];
    let n = GetClassNameW(fg, cls.as_mut_ptr(), 64).max(0) as usize;
    let c = String::from_utf16_lossy(&cls[..n]);
    if c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd" || c.starts_with("CuteShell") { return false; }
    if GetWindowLongPtrW(fg, -16) & 0x00C0_0000 == 0x00C0_0000 { return false; }
    if tb == 0 || MonitorFromWindow(fg, 2) != MonitorFromWindow(tb, 2) { return false; }
    let mut wr = RECT::default();
    GetWindowRect(fg, &mut wr);
    let mut mi = MONITORINFO { cbSize: std::mem::size_of::<MONITORINFO>() as u32, rcMonitor: RECT::default(), rcWork: RECT::default(), dwFlags: 0 };
    GetMonitorInfoW(MonitorFromWindow(fg, 2), &mut mi);
    let m = mi.rcMonitor;
    wr.left <= m.left && wr.top <= m.top && wr.right >= m.right && wr.bottom >= m.bottom
}

/// Fullscreen game / video / presentation in front?
pub unsafe fn fullscreen_busy() -> bool {
    let mut st = 0i32;
    if SHQueryUserNotificationState(&mut st) == 0 && (st == 2 || st == 3 || st == 4) { return true; }
    let fg = GetForegroundWindow();
    if fg == 0 { return false; }
    let mut cls = [0u16; 64];
    let n = GetClassNameW(fg, cls.as_mut_ptr(), 64).max(0) as usize;
    let c = String::from_utf16_lossy(&cls[..n]);
    if c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd" || c.starts_with("CuteShell") { return false; }
    if GetWindowLongPtrW(fg, -16) & 0x00C0_0000 == 0x00C0_0000 { return false; }
    let mut wr = RECT::default();
    GetWindowRect(fg, &mut wr);
    let mut mi = MONITORINFO { cbSize: std::mem::size_of::<MONITORINFO>() as u32, rcMonitor: RECT::default(), rcWork: RECT::default(), dwFlags: 0 };
    GetMonitorInfoW(MonitorFromWindow(fg, 2), &mut mi);
    let m = mi.rcMonitor;
    wr.left <= m.left && wr.top <= m.top && wr.right >= m.right && wr.bottom >= m.bottom
}

pub fn broadcast_setting(area: &str) {
    let w = wide(area);
    let mut r = 0usize;
    unsafe { SendMessageTimeoutW(0xFFFF, 0x001A, 0, w.as_ptr() as isize, 2, 2000, &mut r); }
}
