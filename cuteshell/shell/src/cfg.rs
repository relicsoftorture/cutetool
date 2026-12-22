// cuteshell.ini - one file for every CuteShell setting. "keep" = CuteShell leaves Windows' value alone.
use crate::win::*;
use std::collections::BTreeMap;

pub const DEFAULT: &str = "\
; CuteShell settings (CuteTool > Tools > CuteShell edits this file).
; \"keep\" means CuteShell does not touch that Windows setting. Undo everything: cuteshell.exe restore

[taskbar]
; windows = Windows' own look | glass = dark see-through (CuteTool graphite) | clear = fully transparent | tint = solid colour at 'opacity'
style = tint
tint = #160F11
opacity = 86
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
; seconds in the taskbar clock (Windows 11 22H2 with updates, and newer): keep | on | off
seconds = keep
; full | floating  (floating = the background becomes a rounded bar; needs a style other than windows)
shape = full
; colour of the line under running apps: keep | #RRGGBB
indicator = keep

[start]
; CuteShell Start menu (1/0). The Windows key opens it; Windows' own Start stays installed.
enabled = 1
win_key = 1
; plum | windows  - the picture on the Start button (windows = Windows' own logo stays visible)
button_icon = plum
; the taskbar's Start button opens CuteShell Start too (right-click still opens the Win+X menu)
taskbar_button = 1
; recent and frequent apps on the first page (1/0); clearing the list: Start > right-click a recent app
recent = 1
; what the search box looks through besides apps (1/0)
search_files = 1
search_tools = 1
calculator = 1
; auto (follows Windows' animation setting, none while a game runs) | on | off
animation = auto
; apps pinned at the top (Name | program, link, shell:AppsFolder\\id or ms-settings: | arguments | folder), separated by ;
pinned = File Explorer | %SystemRoot%\\explorer.exe ; Settings | ms-settings: ; Task Manager | %SystemRoot%\\System32\\Taskmgr.exe ; Notepad | %SystemRoot%\\System32\\notepad.exe

[theme]
; colour every program's title bar and border in the CuteOS palette (Windows 11). Done from outside with a documented
; Windows call: nothing is loaded into other programs, nothing is touched while a game or fullscreen app is in front,
; and games, launchers and anti-cheat programs are never touched. Undo: cuteshell.exe restore
windows = 1
caption = #241719
border = #FF796D
text = #FFF1D9
dark = 1
; dark list / edit backgrounds in classic programs (Registry Editor, MMC...) by changing the system colours Window / WindowText / GrayText.
; A few old programs that paint their own white backgrounds can get unreadable text. Undo: set 0 and apply.
classic_colors = 1
; Explorer's folder tree (left pane) background in the CuteTool colour (sent as a normal window message). Undo: set 0, then reopen the window.
explorer_bg = 1
explorer_bg_color = #160F11
; old-style Windows tools (Registry Editor, MMC, System Information...): their tree and list panes get the dark colours, sent as normal window messages from outside (1/0)
old_tools = 1
old_tools_apps = regedit;mmc;msinfo32;resmon;perfmon;control;odbcad32;msconfig;dxdiag;regedt32;charmap;cleanmgr;dfrgui;mstsc;netplwiz;systempropertiesadvanced;wbemtest;eudcedit;verifier
old_tools_bg = #241719
; programs to leave alone, separated by ;  (names without .exe)
skip =

[system]
; CuteShell's own Run box on Win+R (1/0). The About window is set with: cuteshell.exe winver on|off
run_box = 1

[accent]
; keep | #RRGGBB  - one accent for Windows (title bars, Start, taskbar accent, selection) and the CuteShell window border
color = #FF796D
; use it for the selection / highlight colours in classic programs (1/0)
highlight = 0
; Start and the taskbar use the accent colour (1/0)
taskbar = 0
; the CuteShell window border follows it (1/0)
sync_border = 1

[focus]
; border colour of the focused / other windows (Windows 11). keep | #RRGGBB | none
active_border = keep
inactive_border = #48282A

[effects]
; keep | on | off  - Windows' own animation and transparency settings
window_animation = keep
menu_animation = keep
tooltip_animation = keep
client_animation = keep
combo_animation = keep
smooth_scroll = keep
selection_fade = keep
drag_contents = keep
transparency = keep
; Windows' own dark mode for apps and the system (Explorer's file list and command bar, Settings, context menus). keep | on | off
system_dark = keep

[fonts]
; keep | Face, size   e.g.  Segoe UI Variable Text, 10   (new XAML apps such as Settings ignore these)
caption = keep
menu = keep
message = keep
status = keep
icon = keep
; 0 = keep (pixels)
scrollbar_width = 0
caption_height = 0
; 0 = keep, 1000..2200
cleartype_contrast = 0

[syscolors]
; the 31 classic system colours: keep | #RRGGBB
scrollbar = keep
desktop = keep
active_title = keep
inactive_title = keep
menu = keep
window = keep
window_frame = keep
menu_text = keep
window_text = keep
title_text = keep
active_border = keep
inactive_border = keep
workspace = keep
highlight = keep
highlight_text = keep
button_face = keep
button_shadow = keep
gray_text = keep
button_text = keep
inactive_title_text = keep
button_highlight = keep
button_dark_shadow = keep
button_light = keep
info_text = keep
info_window = keep
button_alt_face = keep
hot_tracking = keep
gradient_active = keep
gradient_inactive = keep
menu_highlight = keep
menu_bar = keep

[terminal]
; the CuteOS colour scheme on every Windows Terminal profile (1/0)
scheme = 1
; Windows Terminal becomes the default terminal for cmd, PowerShell, WSL and console programs (1/0)
default_terminal = 0
; classic console windows (conhost) get the CuteOS 16 colours (1/0)
console_colors = 1

[rules]
; per-program window rules (Windows 11). One line per program, name without .exe:
;   discord = caption=#241719 border=#FF796D text=#FFF1D9 corner=round backdrop=mica
; corner: default | round | small | square     backdrop: default | none | mica | acrylic | tabbed
; Games, launchers and anti-cheat programs are never touched, and nothing is touched while a fullscreen app is in front.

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

/// What a setting accepts. Checked before anything is written, so a typing mistake never reaches the file.
pub fn check(key: &str, v: &str) -> Result<(), String> {
    if v.contains(['\r', '\n']) || v.len() > 8000 { return Err(format!("{}: not a single line", key)); }
    let l = v.trim().to_lowercase();
    let one = |set: &[&str]| if set.contains(&l.as_str()) { Ok(()) } else { Err(format!("{} = {}: use one of {}", key, v, set.join(", "))) };
    let num = |lo: i32, hi: i32| match l.parse::<i32>() { Ok(n) if n >= lo && n <= hi => Ok(()), _ => Err(format!("{} = {}: use a number from {} to {}", key, v, lo, hi)) };
    let col = |words: &[&str]| if words.contains(&l.as_str()) || crate::look::hex(&l).is_some() { Ok(()) } else { Err(format!("{} = {}: use #RRGGBB{}", key, v, if words.is_empty() { String::new() } else { format!(" or {}", words.join(", ")) })) };
    const SW: &[&str] = &["0", "1", "on", "off", "true", "false", "yes", "no"];
    const KEEP: &[&str] = &["keep", "on", "off"];
    let (sec, name) = key.split_once('.').unwrap_or((key, ""));
    match key {
        "taskbar.style" => one(&["windows", "glass", "clear", "tint"]), "taskbar.tint" => col(&[]), "taskbar.opacity" => num(0, 100), "taskbar.alignment" => one(&["keep", "left", "center"]),
        "taskbar.labels" => one(&["keep", "combine", "when_full", "never"]), "taskbar.multimon" => one(&["keep", "off", "all", "main_and_open", "open"]), "taskbar.search" => one(&["keep", "hidden", "icon", "box"]),
        "taskbar.autohide" | "taskbar.taskview" | "taskbar.seconds" => one(KEEP), "taskbar.shape" => one(&["full", "floating"]), "taskbar.indicator" => col(&["keep"]),
        "taskbar.hide_line" | "start.enabled" | "start.win_key" | "start.taskbar_button" | "start.recent" | "start.search_files" | "start.search_tools" | "start.calculator" | "theme.windows" | "theme.dark" | "theme.classic_colors"
            | "theme.explorer_bg" | "theme.old_tools" | "system.run_box" | "accent.highlight" | "accent.taskbar" | "accent.sync_border" | "terminal.scheme" | "terminal.default_terminal" | "terminal.console_colors" => one(SW),
        "start.button_icon" => one(&["plum", "windows"]), "start.animation" => one(&["auto", "on", "off"]),
        "theme.caption" | "theme.border" | "theme.text" | "theme.explorer_bg_color" | "theme.old_tools_bg" => col(&[]), "accent.color" => col(&["keep"]),
        "focus.active_border" | "focus.inactive_border" => col(&["keep", "none"]), "fonts.scrollbar_width" => num(0, 40), "fonts.caption_height" => num(0, 60), "fonts.cleartype_contrast" => num(0, 2200),
        "explorer.context_menu" => one(&["keep", "classic", "modern"]), "explorer.compact" | "explorer.full_path_title" => one(KEEP), "explorer.launch_to" => one(&["keep", "thispc", "home"]),
        "explorer.extensions" | "explorer.hidden_files" | "explorer.gallery" | "explorer.home" => one(&["keep", "show", "hide"]),
        _ => match sec { "effects" => one(KEEP), "syscolors" => col(&["keep"]), "rules" => { if name.is_empty() || name.contains(['=', '[', ']', ';']) { Err(format!("{}: not a program name", key)) } else { Ok(()) } } _ => Ok(()) },
    }
}

/// The file's text with every pair in `sets` changed. Comments and everything else stay as they are. An empty rules.* value removes that line.
pub fn edit(text: &str, sets: &[(String, String)]) -> Result<String, String> {
    let mut known = BTreeMap::new();
    parse(DEFAULT, &mut known);
    let mut lines: Vec<String> = text.lines().map(|l| l.to_string()).collect();
    for (key, value) in sets {
        let key = key.trim().to_lowercase();
        let Some((sec, name)) = key.split_once('.') else { return Err(format!("{}: use section.key", key)) };
        if sec != "rules" && !known.contains_key(&key) { return Err(format!("unknown setting {}", key)); }
        check(&key, value)?;
        let remove = sec == "rules" && value.trim().is_empty();
        let (mut cur, mut at, mut end) = (String::new(), None, None);
        for (i, line) in lines.iter().enumerate() {
            let l = line.trim().trim_start_matches('\u{feff}');
            if l.starts_with('[') && l.ends_with(']') { cur = l[1..l.len() - 1].trim().to_lowercase(); if cur == sec { end = Some(i); } continue; }
            if cur != sec { continue; }
            if !l.is_empty() { end = Some(i); }
            if l.starts_with(';') || l.starts_with('#') { continue; }
            if let Some((k, _)) = l.split_once('=') { if k.trim().to_lowercase() == name { at = Some(i); } }   // the last one counts, as when reading
        }
        match (at, end) {
            (Some(i), _) => if remove { lines.remove(i); } else { lines[i] = format!("{} = {}", name, value.trim()); },
            (None, _) if remove => {}
            (None, Some(e)) => lines.insert(e + 1, format!("{} = {}", name, value.trim())),
            (None, None) => { lines.push(format!("[{}]", sec)); lines.push(format!("{} = {}", name, value.trim())); }
        }
    }
    Ok(lines.join("\r\n") + "\r\n")
}

/// Replace a file in one step: the new text is written beside it, read back, and only then takes its place.
/// A crash or a full disk leaves the old file as it was.
pub fn replace_file(path: &str, text: &str) -> Result<(), String> {
    use std::io::Write;
    let tmp = format!("{}.{}.new", path, std::process::id());
    let r = (|| -> Result<(), String> {
        let mut f = std::fs::File::create(&tmp).map_err(|e| e.to_string())?;
        f.write_all(text.as_bytes()).and_then(|_| f.sync_all()).map_err(|e| e.to_string())?;
        drop(f);
        if std::fs::read(&tmp).map_err(|e| e.to_string())? != text.as_bytes() { return Err("the written file does not read back the same".into()); }
        let mut last = String::new();
        for _ in 0..5 { match std::fs::rename(&tmp, path) { Ok(_) => return Ok(()), Err(e) => last = e.to_string() } std::thread::sleep(std::time::Duration::from_millis(60)); }   // an editor may hold it for a moment
        Err(last)
    })();
    if r.is_err() { let _ = std::fs::remove_file(&tmp); }
    r
}

/// Change several settings: all of them or none.
pub fn set_many(sets: &[(String, String)]) -> Result<(), String> {
    let _ = Cfg::load();   // make sure the file exists
    let text = std::fs::read_to_string(path()).map_err(|e| format!("cannot read {}: {}", path(), e))?;
    let new = edit(&text, sets)?;
    if new != text { replace_file(&path(), &new).map_err(|e| format!("cannot write {}: {}", path(), e))?; }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    fn p(k: &str, v: &str) -> (String, String) { (k.into(), v.into()) }
    fn read(t: &str) -> BTreeMap<String, String> { let mut m = BTreeMap::new(); parse(t, &mut m); m }
    #[test] fn every_default_is_valid() { for (k, v) in read(DEFAULT) { assert_eq!(check(&k, &v), Ok(()), "{}", k); } }
    #[test] fn changes_only_what_was_asked() {
        let t = DEFAULT.replace('\n', "\r\n");
        let n = edit(&t, &[p("taskbar.opacity", "40"), p("start.enabled", "0"), p("rules.discord", "caption=#241719 corner=round")]).unwrap();
        let (a, b) = (read(&t), read(&n));
        assert_eq!(b["taskbar.opacity"], "40"); assert_eq!(b["start.enabled"], "0"); assert_eq!(b["rules.discord"], "caption=#241719 corner=round");
        for (k, v) in &a { if k != "taskbar.opacity" && k != "start.enabled" { assert_eq!(&b[k], v); } }
        assert_eq!(b.len(), a.len() + 1); assert_eq!(n.matches(';').count(), t.matches(';').count(), "comments stay");
        let m = edit(&n, &[p("rules.discord", "")]).unwrap(); assert!(!read(&m).contains_key("rules.discord"));
        assert_eq!(edit(&n, &[]).unwrap(), n);
    }
    #[test] fn one_bad_value_changes_nothing() {
        for bad in [p("taskbar.opacity", "140"), p("taskbar.opacity", ""), p("taskbar.style", "blur"), p("nope.key", "1"), p("theme.caption", "red"), p("start.pinned", "a\nb"), p("rules.a=b", "x"), p("noseparator", "1")] { assert!(edit(DEFAULT, &[p("start.enabled", "0"), bad.clone()]).is_err(), "{:?}", bad); }
    }
    #[test] fn missing_section_and_duplicates() {
        let n = edit("[start]\r\nenabled = 1\r\nenabled = 0", &[p("start.enabled", "1"), p("taskbar.style", "glass")]).unwrap();
        let m = read(&n); assert_eq!(m["start.enabled"], "1"); assert_eq!(m["taskbar.style"], "glass");
    }
    #[test] fn replacing_is_all_or_nothing() {
        let d = std::env::temp_dir().join(format!("cuteshell-cfg-{}", std::process::id())); std::fs::create_dir_all(&d).unwrap();
        let f = d.join("a.ini"); let fs = f.to_string_lossy().to_string();
        replace_file(&fs, "one").unwrap(); replace_file(&fs, "two").unwrap(); assert_eq!(std::fs::read_to_string(&f).unwrap(), "two");
        assert!(replace_file(&d.join("no/such/a.ini").to_string_lossy(), "x").is_err());
        assert_eq!(std::fs::read_dir(&d).unwrap().count(), 1, "no left-overs"); let _ = std::fs::remove_dir_all(d);
    }
}
