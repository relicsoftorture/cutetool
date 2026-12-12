// cuteshell.ini - one file for every CuteShell setting. "keep" = CuteShell leaves Windows' value alone.
use crate::win::*;
use std::collections::BTreeMap;

pub const DEFAULT: &str = "\
; CuteShell settings (CuteTool > Tools > CuteShell edits this file).
; \"keep\" means CuteShell does not touch that Windows setting. Undo everything: cuteshell.exe restore

[taskbar]
; windows = Windows' own look | glass = dark see-through (CuteTool graphite) | clear = fully transparent | tint = solid colour at 'opacity'
style = glass
tint = #0C0B10
opacity = 35
; hide the thin line along the top of the taskbar (1/0)
hide_line = 1
; keep | left | center
alignment = keep
; keep | combine | when_full | never   (never = show app names next to icons)
labels = keep
; keep | on | off
autohide = keep
; keep | off | all | main_and_open | open   (taskbar on other monitors)
multimon = keep
; keep | hidden | icon | box
search = keep
; keep | on | off
taskview = keep

[start]
; CuteShell Start menu (1/0). The Windows key opens it; Windows' own Start stays installed.
enabled = 1
win_key = 1
; the taskbar's Start button opens CuteShell Start too (right-click still opens the Win+X menu)
taskbar_button = 1
; apps pinned at the top (Name | program, link, shell:AppsFolder\\id or ms-settings:)
pinned = File Explorer | %SystemRoot%\\explorer.exe ; Settings | ms-settings: ; Task Manager | %SystemRoot%\\System32\\Taskmgr.exe ; Notepad | %SystemRoot%\\System32\\notepad.exe

[theme]
; colour every program's title bar and border in the CuteOS palette (Windows 11). Done from outside with a documented
; Windows call: nothing is loaded into other programs, nothing is touched while a game or fullscreen app is in front,
; and games, launchers and anti-cheat programs are never touched. Undo: cuteshell.exe restore
windows = 1
caption = #18161D
border = #BEA9C7
text = #F1EDF3
dark = 1
; dark list / edit backgrounds in classic programs (Registry Editor, MMC...) by changing the system colours Window / WindowText / GrayText.
; A few old programs that paint their own white backgrounds can get unreadable text. Undo: set 0 and apply.
classic_colors = 1
; Explorer's folder tree (left pane) background in the CuteTool colour (sent as a normal window message). Undo: set 0, then reopen the window.
explorer_bg = 1
explorer_bg_color = #0C0B10
; programs to leave alone, separated by ;  (names without .exe)
skip =

[system]
; CuteShell's own Run box on Win+R (1/0). The About window is set with: cuteshell.exe winver on|off
run_box = 1

[explorer]
; keep | classic | modern   (right-click menu)
context_menu = keep
; keep | on | off  (tighter spacing in file lists)
compact = keep
; keep | show | hide  (file extensions)
extensions = keep
; keep | show | hide  (hidden files)
hidden_files = keep
; keep | on | off  (full folder path in the title bar)
full_path_title = keep
; keep | thispc | home  (where a new Explorer window opens)
launch_to = keep
; keep | show | hide  (Gallery / Home in the navigation pane)
gallery = keep
home = keep
";

pub struct Cfg { pub map: BTreeMap<String, String> }

pub fn path() -> String { format!("{}\\cuteshell.ini", root()) }

fn parse(text: &str, map: &mut BTreeMap<String, String>) {
    let mut sec = String::new();
    for line in text.lines() {
        let l = line.trim().trim_start_matches('\u{feff}');
        if l.is_empty() || l.starts_with(';') || l.starts_with('#') { continue; }
        if l.starts_with('[') && l.ends_with(']') { sec = l[1..l.len() - 1].trim().to_lowercase(); continue; }
        if let Some((k, v)) = l.split_once('=') { map.insert(format!("{}.{}", sec, k.trim().to_lowercase()), v.trim().to_string()); }
    }
}

impl Cfg {
    pub fn load() -> Cfg {
        let mut map = BTreeMap::new();
        parse(DEFAULT, &mut map);
        let p = path();
        match std::fs::read_to_string(&p) {
            Ok(t) => parse(&t, &mut map),
            Err(_) => { let _ = std::fs::create_dir_all(root()); let _ = std::fs::write(&p, DEFAULT.replace('\n', "\r\n")); }
        }
        Cfg { map }
    }
    pub fn s(&self, key: &str) -> String { self.map.get(key).cloned().unwrap_or_default().to_lowercase() }
    pub fn raw(&self, key: &str) -> String { self.map.get(key).cloned().unwrap_or_default() }
    pub fn n(&self, key: &str, lo: i32, hi: i32, def: i32) -> i32 { self.raw(key).parse::<i32>().map(|v| v.clamp(lo, hi)).unwrap_or(def) }
    pub fn on(&self, key: &str) -> bool { matches!(self.s(key).as_str(), "1" | "on" | "true" | "yes") }
}

/// cuteshell.exe set section.key value  - edits the file in place, keeping comments.
pub fn set(key: &str, value: &str) -> Result<(), String> {
    let Some((sec, name)) = key.to_lowercase().split_once('.').map(|(a, b)| (a.to_string(), b.to_string())) else { return Err("use section.key".into()) };
    let mut known = BTreeMap::new();
    parse(DEFAULT, &mut known);
    if !known.contains_key(&format!("{}.{}", sec, name)) { return Err(format!("unknown setting {}", key)); }
    let _ = Cfg::load();   // make sure the file exists
    let text = std::fs::read_to_string(path()).map_err(|e| e.to_string())?;
    let mut out = Vec::new();
    let (mut cur, mut done) = (String::new(), false);
    let lines: Vec<&str> = text.lines().collect();
    for (i, line) in lines.iter().enumerate() {
        let l = line.trim();
        if l.starts_with('[') && l.ends_with(']') {
            if cur == sec && !done { out.push(format!("{} = {}", name, value)); done = true; }
            cur = l[1..l.len() - 1].trim().to_lowercase();
        }
        if cur == sec && !done && !l.starts_with(';') {
            if let Some((k, _)) = l.split_once('=') {
                if k.trim().to_lowercase() == name { out.push(format!("{} = {}", name, value)); done = true; continue; }
            }
        }
        out.push(line.to_string());
        if i == lines.len() - 1 && cur == sec && !done { out.push(format!("{} = {}", name, value)); done = true; }
    }
    if !done { out.push(format!("[{}]", sec)); out.push(format!("{} = {}", name, value)); }
    std::fs::write(path(), out.join("\r\n") + "\r\n").map_err(|e| e.to_string())
}
