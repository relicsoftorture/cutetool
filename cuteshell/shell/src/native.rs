// Windows' own Start: is it there, is it broken? And the diagnostic report.
// "Critical Error - Your Start menu isn't working" is Explorer's message when it is asked to open Start and the package
// Microsoft.Windows.StartMenuExperienceHost is not registered for the user. CuteOS before 3.40.41 removed that package by default.
use crate::reg;
use crate::win::*;

const REPO: &str = "Software\\Classes\\Local Settings\\Software\\Microsoft\\Windows\\CurrentVersion\\AppModel\\Repository\\Packages";
const PKG: &str = "Microsoft.Windows.StartMenuExperienceHost_";

/// Registered for this user? None when Windows' package list cannot be read (then nothing is claimed).
pub fn start_registered() -> Option<bool> { let k = reg::sub_keys(HKCU, REPO)?; if k.is_empty() { return None; } Some(k.iter().any(|n| n.starts_with(PKG))) }
pub fn start_files() -> bool { std::path::Path::new(&expand("%SystemRoot%\\SystemApps\\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\\AppxManifest.xml")).is_file() }
pub fn start_state() -> &'static str {
    match (start_registered(), start_files()) {
        (Some(true), true) => "installed", (Some(false), true) => "not registered for this user (repair: CuteTool > CuteShell > Repair Windows Start)",
        (_, false) => "removed from this Windows (its files are gone)", (None, true) => "files are there; the registration could not be read",
    }
}

/// Register Windows' own Start again for this user. This is the real repair for the critical error; it needs the package's files, and
/// it has to run with normal rights (the agent does it when an elevated CuteTool asks). Returns what happened.
pub fn register_start() -> String {
    if start_registered() == Some(true) { return "Windows' own Start is installed. Nothing to repair.".into(); }
    if !start_files() { return "The files of Windows' own Start are gone from this Windows, so it cannot be registered. A repair install of Windows (Settings > System > Recovery) brings them back. CuteShell Start keeps working without them.".into(); }
    use std::os::windows::process::CommandExt;
    let cmd = "$ErrorActionPreference='Stop'; Add-AppxPackage -DisableDevelopmentMode -Register -Path (Join-Path $env:windir 'SystemApps\\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\\AppxManifest.xml')";
    let r = std::process::Command::new(expand("%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe")).args(["-NoProfile", "-NonInteractive", "-Command", cmd]).creation_flags(0x0800_0000).output();
    match r {
        Ok(o) if o.status.success() && start_registered() != Some(false) => "Windows' own Start is registered again. Sign out once so Windows uses it.".into(),
        Ok(o) => { let e = String::from_utf8_lossy(&o.stderr).lines().map(|l| l.trim()).filter(|l| !l.is_empty()).take(2).collect::<Vec<_>>().join(" "); format!("Windows did not accept the registration. {}", e) }
        Err(e) => format!("PowerShell did not start: {}", e),
    }
}

/// Everything needed to find out why Start failed. No personal files, no program list.
pub fn report(agent: HWND) -> Vec<String> {
    let mut l = vec![format!("CuteShell diagnostic report {}", now_stamp())];
    l.extend(crate::compat::detect().report());
    l.push(String::new());
    l.push(format!("Windows' own Start: {}", start_state()));
    l.push(format!("CuteShell agent: {}", if agent == 0 { "NOT running" } else if unsafe { IsHungAppWindow(agent) } != 0 { "running but NOT answering" } else { "running" }));
    let h = |n: &str| { let c = wide(n); (unsafe { FindWindowW(c.as_ptr(), std::ptr::null()) }) != 0 };
    l.push(format!("Elevated helper: {}", if h("CuteShellThemer") { "running" } else { "not running (Windows key and colours do not work while a program with administrator rights is in front)" }));
    l.push(format!("Taskbar: {}", if taskbar() != 0 { "found" } else { "NOT found (Explorer is not running)" }));
    let c = crate::cfg::Cfg::load();
    l.push(format!("Settings: start.enabled={} win_key={} taskbar_button={} taskbar.style={} theme.windows={}", c.s("start.enabled"), c.s("start.win_key"), c.s("start.taskbar_button"), c.s("taskbar.style"), c.s("theme.windows")));
    for (title, file, n) in [("Agent state", "cuteshell-agent.txt", 40), ("Last apply", "cuteshell-last.txt", 40), ("Log", "cuteshell.log", 80), ("Explorer module log", "cuteshell-tap.log", 25)] {
        l.push(String::new()); l.push(format!("== {}", title));
        match std::fs::read(format!("{}\\{}", root(), file)) { Ok(b) => { let t = String::from_utf8_lossy(&b).into_owned(); let v: Vec<&str> = t.lines().collect(); l.extend(v[v.len().saturating_sub(n)..].iter().map(|s| s.to_string())); } Err(_) => l.push("(no file)".into()) }
    }
    l
}
