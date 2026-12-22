// Start menu search: ranking with typo tolerance, built-in aliases and a small calculator. No Windows calls (cargo test).

/// How well `name` matches `q` (both lower case). None = no match; lower is better.
pub fn score(name: &str, q: &str) -> Option<u32> {
    if q.is_empty() || name.is_empty() { return None; }
    if name == q { return Some(0); }
    let len = name.chars().count() as u32;
    if name.starts_with(q) { return Some(10 + len.min(60)); }
    let words: Vec<&str> = name.split(|c: char| !c.is_alphanumeric()).filter(|w| !w.is_empty()).collect();
    if words.iter().any(|w| w.starts_with(q)) { return Some(100 + len.min(60)); }
    // every typed word starts a word: "vis stu" finds Visual Studio
    let qw: Vec<&str> = q.split_whitespace().collect();
    if qw.len() > 1 && qw.iter().all(|p| words.iter().any(|w| w.starts_with(p))) { return Some(170 + len.min(60)); }
    // initials: "vsc" finds Visual Studio Code
    let nq = q.chars().count();
    if nq >= 2 && words.len() >= nq { let ini: String = words.iter().filter_map(|w| w.chars().next()).collect(); if ini.starts_with(q) { return Some(240 + len.min(60)); } }
    if name.contains(q) { return Some(310 + len.min(60)); }
    if nq < 3 { return None; }
    // typos: one change for 3-5 letters, two for longer words, against the start of each word
    let max = if nq <= 5 { 1 } else { 2 };
    let mut best: Option<u32> = None;
    for w in words.iter().copied().chain(std::iter::once(name)) {
        if w.chars().next() != q.chars().next() && nq < 5 { continue; }   // short words: the first letter must be right
        if let Some(d) = prefix_distance(w, q, max) { let s = 400 + d * 100 + len.min(60); if best.map(|b| s < b).unwrap_or(true) { best = Some(s); } }
    }
    best
}

/// Smallest number of edits (swap of two neighbours counts as one) that turns `q` into a beginning of `w`.
fn prefix_distance(w: &str, q: &str, max: u32) -> Option<u32> {
    let (a, b): (Vec<char>, Vec<char>) = (q.chars().collect(), w.chars().take(q.chars().count() + max as usize).collect());
    if b.len() + (max as usize) < a.len() { return None; }
    let cols = b.len() + 1;
    let mut d = vec![0u32; (a.len() + 1) * cols];
    for (j, v) in d.iter_mut().enumerate().take(cols) { *v = j as u32; }
    for i in 1..=a.len() {
        d[i * cols] = i as u32;
        for j in 1..cols {
            let c = if a[i - 1] == b[j - 1] { 0 } else { 1 };
            let mut v = (d[(i - 1) * cols + j] + 1).min(d[i * cols + j - 1] + 1).min(d[(i - 1) * cols + j - 1] + c);
            if i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1] { v = v.min(d[(i - 2) * cols + j - 2] + 1); }
            d[i * cols + j] = v;
        }
    }
    let best = (0..cols).map(|j| d[a.len() * cols + j]).min()?;
    if best <= max { Some(best) } else { None }
}

/// Windows tools and settings pages people type by their short name: (words, shown name, target).
pub const TOOLS: &[(&str, &str, &str)] = &[
    ("cmd command prompt terminal", "Command Prompt", "cmd.exe"), ("powershell pwsh", "PowerShell", "powershell.exe"), ("regedit registry editor", "Registry Editor", "regedit.exe"),
    ("taskmgr task manager", "Task Manager", "taskmgr.exe"), ("devmgmt device manager", "Device Manager", "devmgmt.msc"), ("services", "Services", "services.msc"), ("eventvwr event viewer", "Event Viewer", "eventvwr.msc"),
    ("diskmgmt disk management partition", "Disk Management", "diskmgmt.msc"), ("compmgmt computer management", "Computer Management", "compmgmt.msc"), ("msinfo32 system information", "System Information", "msinfo32.exe"),
    ("resmon resource monitor", "Resource Monitor", "resmon.exe"), ("perfmon performance monitor", "Performance Monitor", "perfmon.exe"), ("control panel", "Control Panel", "control.exe"), ("appwiz programs features uninstall", "Programs and Features", "appwiz.cpl"),
    ("ncpa network connections adapter", "Network Connections", "ncpa.cpl"), ("mmsys sound devices", "Sound", "mmsys.cpl"), ("main.cpl mouse properties", "Mouse", "main.cpl"), ("powercfg power options plan", "Power Options", "powercfg.cpl"),
    ("sysdm environment variables", "System Properties", "sysdm.cpl"), ("calc calculator", "Calculator", "calc.exe"), ("notepad editor text", "Notepad", "notepad.exe"), ("mspaint paint", "Paint", "mspaint.exe"), ("snip screenshot", "Snipping Tool", "ms-screenclip:"),
    ("display resolution screen refresh", "Display settings", "ms-settings:display"), ("bluetooth", "Bluetooth settings", "ms-settings:bluetooth"), ("wifi wi-fi wireless", "Wi-Fi settings", "ms-settings:network-wifi"), ("ethernet", "Ethernet settings", "ms-settings:network-ethernet"),
    ("installed apps remove", "Installed apps", "ms-settings:appsfeatures"), ("default apps", "Default apps", "ms-settings:defaultapps"), ("windows update", "Windows Update", "ms-settings:windowsupdate"), ("personalization colours colors", "Personalization", "ms-settings:personalization"),
    ("sound volume settings", "Sound settings", "ms-settings:sound"), ("mouse settings", "Mouse settings", "ms-settings:mousetouchpad"), ("graphics gpu settings", "Graphics settings", "ms-settings:display-advancedgraphics"), ("game mode", "Game Mode settings", "ms-settings:gaming-gamemode"),
];
pub fn tool_score(words: &str, name: &str, q: &str) -> Option<u32> {
    if words.split(' ').any(|w| w == q) { return Some(5); }
    match (score(&name.to_lowercase(), q), score(words, q)) { (Some(a), Some(b)) => Some(a.min(b) + 20), (Some(a), None) => Some(a + 20), (None, Some(b)) if b < 400 => Some(b + 30), _ => None }
}

// ---------------------------------------------------------------- calculator
/// "12*(3+4)%5", "2^10", "sqrt(2)", "15% of 80". None when it is not a calculation (a plain number or a name is not).
pub fn calc(s: &str) -> Option<f64> {
    let t = s.trim().trim_start_matches('=').trim().to_lowercase().replace(',', ".").replace('×', "*").replace('÷', "/").replace(" of ", "*");
    if t.is_empty() || t.len() > 200 { return None; }
    let ops = t.chars().skip(1).any(|c| "+-*/^%(".contains(c));
    if !ops || !t.chars().any(|c| c.is_ascii_digit() || t.contains("pi")) { return None; }
    let b: Vec<char> = t.chars().filter(|c| !c.is_whitespace()).collect();
    let mut p = P { c: &b, i: 0, depth: 0 };
    let v = p.sum()?;
    if p.i != b.len() || !v.is_finite() { return None; }
    Some(v)
}
pub fn show_number(v: f64) -> String {
    if v == v.trunc() && v.abs() < 1e15 { return format!("{}", v as i64); }
    let s = format!("{:.10}", v); let s = s.trim_end_matches('0').trim_end_matches('.'); if s == "0" || s == "-0" { format!("{:e}", v) } else { s.to_string() }
}
struct P<'a> { c: &'a [char], i: usize, depth: u32 }
impl P<'_> {
    fn at(&self) -> char { self.c.get(self.i).copied().unwrap_or('\0') }
    fn sum(&mut self) -> Option<f64> { self.depth += 1; if self.depth > 60 { return None; } let mut v = self.mul()?; loop { match self.at() { '+' => { self.i += 1; v += self.mul()?; } '-' => { self.i += 1; v -= self.mul()?; } _ => { self.depth -= 1; return Some(v); } } } }
    fn mul(&mut self) -> Option<f64> {
        let mut v = self.pow()?;
        loop {
            match self.at() {
                '*' => { self.i += 1; v *= self.pow()?; } '/' => { self.i += 1; let d = self.pow()?; if d == 0.0 { return None; } v /= d; }
                // 15% = 0.15, but 17%5 = 2
                '%' => { self.i += 1; if self.at().is_ascii_digit() || self.at() == '(' { let d = self.pow()?; if d == 0.0 { return None; } v %= d; } else { v /= 100.0; } }
                _ => return Some(v),
            }
        }
    }
    fn pow(&mut self) -> Option<f64> { let b = self.unary()?; if self.at() == '^' { self.i += 1; self.depth += 1; if self.depth > 60 { return None; } let e = self.pow()?; self.depth -= 1; return Some(b.powf(e)); } Some(b) }
    fn unary(&mut self) -> Option<f64> { match self.at() { '-' => { self.i += 1; self.depth += 1; if self.depth > 60 { return None; } let v = self.pow()?; self.depth -= 1; Some(-v) } '+' => { self.i += 1; self.unary() } _ => self.atom() } }
    fn atom(&mut self) -> Option<f64> {
        let c = self.at();
        if c == '(' { self.i += 1; let v = self.sum()?; if self.at() != ')' { return None; } self.i += 1; return Some(v); }
        if c.is_ascii_digit() || c == '.' { let s = self.i; while self.at().is_ascii_digit() || self.at() == '.' { self.i += 1; } return self.c[s..self.i].iter().collect::<String>().parse().ok(); }
        let s = self.i; while self.at().is_ascii_alphabetic() { self.i += 1; }
        let n: String = self.c[s..self.i].iter().collect();
        match n.as_str() { "pi" => return Some(std::f64::consts::PI), "e" => return Some(std::f64::consts::E), "" => return None, _ => {} }
        if self.at() != '(' { return None; }
        let v = self.atom()?;
        match n.as_str() { "sqrt" => Some(v.sqrt()), "sin" => Some(v.to_radians().sin()), "cos" => Some(v.to_radians().cos()), "tan" => Some(v.to_radians().tan()), "ln" => Some(v.ln()), "log" => Some(v.log10()), "abs" => Some(v.abs()), "round" => Some(v.round()), _ => None }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn rank<'a>(names: &[&'a str], q: &str) -> Vec<&'a str> { let mut v: Vec<(u32, &str)> = names.iter().filter_map(|n| score(&n.to_lowercase(), q).map(|s| (s, *n))).collect(); v.sort(); v.into_iter().map(|x| x.1).collect() }
    const APPS: &[&str] = &["Visual Studio Code", "Visual Studio 2022", "Discord", "Spotify", "Fortnite", "KovaaK's", "Notepad++", "Notepad", "Steam", "Google Chrome", "OBS Studio", "MSI Afterburner"];
    #[test] fn exact_prefix_word_initials() { assert_eq!(rank(APPS, "notepad")[0], "Notepad"); assert_eq!(rank(APPS, "chr")[0], "Google Chrome"); assert_eq!(rank(APPS, "vsc")[0], "Visual Studio Code"); assert_eq!(rank(APPS, "vis cod")[0], "Visual Studio Code"); assert_eq!(rank(APPS, "studio").len(), 3); }
    #[test] fn typos() { for (t, w) in [("spotfy", "Spotify"), ("dicsord", "Discord"), ("chorme", "Google Chrome"), ("fornite", "Fortnite"), ("kovak", "KovaaK's"), ("aftreburner", "MSI Afterburner"), ("staem", "Steam")] { assert_eq!(rank(APPS, t).first(), Some(&w), "{}", t); } }
    #[test] fn no_nonsense() { assert!(rank(APPS, "zzz").is_empty()); assert!(rank(APPS, "xy").is_empty()); assert!(score("", "a").is_none() && score("a", "").is_none()); }
    #[test] fn tools() { let best = |q: &str| TOOLS.iter().filter_map(|t| tool_score(t.0, t.1, q).map(|s| (s, t.1))).min().map(|x| x.1); assert_eq!(best("cmd"), Some("Command Prompt")); assert_eq!(best("regedit"), Some("Registry Editor")); assert_eq!(best("device man"), Some("Device Manager")); assert_eq!(best("bluetoth"), Some("Bluetooth settings")); }
    #[test] fn calculator() {
        for (q, v) in [("2+2*3", 8.0), ("(2+2)*3", 12.0), ("2^3^2", 512.0), ("-2^2", -4.0), ("10/4", 2.5), ("15% of 80", 12.0), ("17%5", 2.0), ("200*15%", 30.0), ("sqrt(16)+1", 5.0), ("=1,5*2", 3.0), ("2*pi", std::f64::consts::TAU), ("2^-1", 0.5)] { let r = calc(q); assert!(r.is_some() && (r.unwrap() - v).abs() < 1e-9, "{} -> {:?}", q, r); }
        for q in ["", "5", "7-zip", "notepad++", "1/0", "2+", "(1+2", "c++", "foo(2)", "a-b", "3.4.5+1"] { assert_eq!(calc(q), None, "{}", q); }
        assert_eq!(calc(&"(".repeat(500)), None); assert_eq!(calc(&("1+".to_string() + &"(".repeat(150) + "1")), None);
        assert_eq!(show_number(12.0), "12"); assert_eq!(show_number(0.1 + 0.2), "0.3"); assert_eq!(show_number(2.5), "2.5");
    }
}
