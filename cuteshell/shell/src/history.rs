// Recent and frequent apps, from what was opened in CuteShell Start. One small file on this PC, written only when an app is opened.
use crate::cfg::replace_file;
use crate::win::*;

const MAX: usize = 60;
#[derive(Clone, Debug)]
pub struct Used { pub count: u32, pub last: u64, pub name: String, pub target: String, pub args: String }
#[derive(Default)]
pub struct History { list: Vec<Used>, path: String }

fn now() -> u64 { std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs()).unwrap_or(0) }
/// Half the weight for every two weeks without use.
fn weight(u: &Used, t: u64) -> f64 { u.count as f64 * 0.5f64.powf(t.saturating_sub(u.last) as f64 / (14.0 * 86400.0)) }

impl History {
    pub fn load() -> History { let path = format!("{}\\start-history.txt", root()); History { list: Self::parse(&std::fs::read_to_string(&path).unwrap_or_default()), path } }
    fn parse(t: &str) -> Vec<Used> {
        t.lines().filter_map(|l| { let p: Vec<&str> = l.split('\t').collect(); if p.len() < 4 || p[2].is_empty() || p[3].is_empty() { return None; } Some(Used { count: p[0].parse().ok()?, last: p[1].parse().ok()?, name: p[2].into(), target: p[3].into(), args: p.get(4).copied().unwrap_or("").into() }) }).take(MAX).collect()
    }
    fn save(&self) {
        let c = |s: &str| s.replace(['\t', '\r', '\n'], " ");
        let t: String = self.list.iter().map(|u| format!("{}\t{}\t{}\t{}\t{}\r\n", u.count, u.last, c(&u.name), c(&u.target), c(&u.args))).collect();
        if !self.path.is_empty() { if let Err(e) = replace_file(&self.path, &t) { log(&format!("recent apps not saved: {}", e)); } }
    }
    pub fn add(&mut self, name: &str, target: &str, args: &str) { self.add_at(name, target, args, now()); self.save(); }
    fn add_at(&mut self, name: &str, target: &str, args: &str, t: u64) {
        match self.list.iter_mut().find(|u| u.target.eq_ignore_ascii_case(target) && u.args == args) { Some(u) => { u.count += 1; u.last = t; u.name = name.into(); } None => self.list.push(Used { count: 1, last: t, name: name.into(), target: target.into(), args: args.into() }) }
        if self.list.len() > MAX { let k = (0..self.list.len()).min_by(|a, b| weight(&self.list[*a], t).total_cmp(&weight(&self.list[*b], t))).unwrap_or(0); self.list.remove(k); }
    }
    pub fn uses(&self, target: &str) -> u32 { self.list.iter().filter(|u| u.target.eq_ignore_ascii_case(target)).map(|u| u.count).sum() }
    pub fn forget(&mut self, target: Option<&str>) { match target { Some(t) => self.list.retain(|u| !u.target.eq_ignore_ascii_case(t)), None => self.list.clear() } self.save(); }
    /// The two apps opened last, then the ones used most.
    pub fn top(&self, n: usize, skip: &dyn Fn(&str) -> bool) -> Vec<&Used> { self.top_at(n, skip, now()) }
    fn top_at(&self, n: usize, skip: &dyn Fn(&str) -> bool, t: u64) -> Vec<&Used> {
        let mut v: Vec<&Used> = self.list.iter().filter(|u| !skip(&u.target)).collect();
        v.sort_by(|a, b| b.last.cmp(&a.last));
        if v.len() > 2 { v[2..].sort_by(|a, b| weight(b, t).total_cmp(&weight(a, t))); }
        v.truncate(n);
        v
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test] fn recent_first_then_frequent() {
        let mut h = History::default(); let d = 86400;
        for _ in 0..9 { h.add_at("Often", "often.exe", "", 100 * d); } for _ in 0..3 { h.add_at("Some", "some.exe", "", 100 * d + 1); }
        for _ in 0..12 { h.add_at("Old", "old.exe", "", 10 * d); } h.add_at("Last", "last.exe", "", 101 * d); h.add_at("Before", "before.exe", "", 101 * d - 5);
        let v: Vec<&str> = h.top_at(5, &|_| false, 101 * d).iter().map(|u| u.name.as_str()).collect();
        assert_eq!(v, ["Last", "Before", "Often", "Some", "Old"]); assert_eq!(h.uses("OFTEN.exe"), 9);
        assert_eq!(h.top_at(5, &|t| t == "last.exe", 101 * d)[0].name, "Before");
    }
    #[test] fn bounded_and_survives_a_damaged_file() {
        let mut h = History::default(); for i in 0..500 { h.add_at("a", &format!("{}.exe", i), "", i); } assert_eq!(h.list.len(), MAX);
        assert_eq!(History::parse("x\n3\t5\tName\tt.exe\t-a\n\t\t\t\n1\t2\t\tq\n").len(), 1);
    }
}
