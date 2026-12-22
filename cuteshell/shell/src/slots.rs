// What CuteShell has done to one window: every attribute has its own state, so one refusal never hides behind another's success.
// The old code marked a window as finished before it knew whether Windows accepted anything. No Windows calls (cargo test).
pub const N: usize = 6;
#[allow(dead_code)]
pub const DARK: usize = 0;
pub const CAPTION: usize = 1;
pub const BORDER: usize = 2;
pub const TEXT: usize = 3;
#[allow(dead_code)]
pub const CORNER: usize = 4;
#[allow(dead_code)]
pub const BACKDROP: usize = 5;
pub const NAMES: [&str; N] = ["dark", "caption", "border", "text", "corner", "backdrop"];
const MAX_TRIES: u8 = 4;
/// Pause before the next try after the 1st, 2nd and 3rd failure (ms).
const WAIT: [u64; 3] = [250, 1000, 4000];

#[derive(Clone, Copy, Default, Debug)]
struct Slot { set: Option<u32>, orig: Option<u32>, tries: u8, next: u64, hr: i32, aim: Option<u32>, dirty: bool }
#[derive(Clone, Default, Debug)]
pub struct Slots { s: [Slot; N] }

#[derive(Clone, Copy, PartialEq, Debug)]
pub enum State { Unused, Done, Waiting, Refused(i32) }

impl Slots {
    /// Bring the window to `want`. `get` reads a value before the first change, `put` writes (HRESULT back), `def` is Windows' default.
    /// Returns the time of the next retry, if one is due later.
    pub fn step(&mut self, want: &[Option<u32>; N], now: u64, def: &[u32; N], get: &mut dyn FnMut(usize) -> Option<u32>, put: &mut dyn FnMut(usize, u32) -> i32) -> Option<u64> {
        let mut later: Option<u64> = None;
        for i in 0..N {
            let s = &mut self.s[i];
            if s.aim != want[i] { s.aim = want[i]; s.tries = 0; s.next = 0; s.hr = 0; }
            // nothing wanted and nothing changed, or already right: no call at all
            let v = match (want[i], s.set) { (Some(w), Some(h)) if w == h && !s.dirty => continue, (None, None) => continue, (Some(w), _) => w, (None, Some(_)) => s.orig.unwrap_or(def[i]) };
            if s.tries >= MAX_TRIES { continue; }
            if now < s.next { later = Some(later.map_or(s.next, |l| l.min(s.next))); continue; }
            if want[i].is_some() && s.set.is_none() && s.orig.is_none() { s.orig = get(i); }
            let hr = put(i, v);
            s.hr = hr;
            if hr >= 0 { s.set = want[i]; s.tries = 0; s.dirty = false; if want[i].is_none() { s.orig = None; } }
            else { s.tries += 1; if s.tries < MAX_TRIES { s.next = now + WAIT[(s.tries - 1) as usize]; later = Some(later.map_or(s.next, |l| l.min(s.next))); } }
        }
        later
    }
    /// The window may have changed its own colours (theme switch): write once more, and give refused values a new chance.
    pub fn again(&mut self) { for s in self.s.iter_mut() { s.tries = 0; s.next = 0; s.dirty = s.set.is_some(); } }
    pub fn state(&self, i: usize) -> State {
        let s = &self.s[i];
        match (s.aim, s.set) { (Some(a), Some(b)) if a == b => State::Done, (None, None) => State::Unused, _ if s.tries >= MAX_TRIES => State::Refused(s.hr), _ => State::Waiting }
    }
    pub fn touched(&self) -> bool { self.s.iter().any(|s| s.set.is_some()) }
}

#[cfg(test)]
mod tests {
    use super::*;
    const DEF: [u32; N] = [0, 9, 9, 9, 0, 0];
    fn w(c: Option<u32>, k: Option<u32>) -> [Option<u32>; N] { [None, c, None, None, k, None] }
    fn run(s: &mut Slots, want: &[Option<u32>; N], now: u64, fail: &[usize], log: &mut Vec<(usize, u32)>) -> Option<u64> {
        s.step(want, now, &DEF, &mut |i| if i == CORNER { Some(3) } else { None }, &mut |i, v| { log.push((i, v)); if fail.contains(&i) { -5 } else { 0 } })
    }
    #[test] fn a_refusal_is_not_success() {
        let (mut s, mut l) = (Slots::default(), Vec::new());
        assert_eq!(run(&mut s, &w(Some(1), Some(2)), 0, &[CAPTION], &mut l), Some(250));
        assert_eq!(s.state(CAPTION), State::Waiting); assert_eq!(s.state(CORNER), State::Done);
        l.clear(); run(&mut s, &w(Some(1), Some(2)), 300, &[], &mut l);
        assert_eq!(l, [(CAPTION, 1)], "only the refused value is written again"); assert_eq!(s.state(CAPTION), State::Done);
    }
    #[test] fn tries_are_bounded() {
        let (mut s, mut l, mut t) = (Slots::default(), Vec::new(), 0);
        while let Some(n) = run(&mut s, &w(Some(1), None), t, &[CAPTION], &mut l) { t = n; }
        assert_eq!(l.len(), 4); assert_eq!(s.state(CAPTION), State::Refused(-5));
        run(&mut s, &w(Some(1), None), t + 99999, &[CAPTION], &mut l); assert_eq!(l.len(), 4);
        run(&mut s, &w(Some(7), None), t + 99999, &[], &mut l); assert_eq!(s.state(CAPTION), State::Done, "a new colour is a new try");
    }
    #[test] fn unchanged_values_are_not_written_again() { let (mut s, mut l) = (Slots::default(), Vec::new()); for i in 0..50 { run(&mut s, &w(Some(1), Some(2)), i, &[], &mut l); } assert_eq!(l.len(), 2); }
    #[test] fn a_removed_rule_puts_back_what_was_there() {
        let (mut s, mut l) = (Slots::default(), Vec::new());
        run(&mut s, &w(Some(1), Some(2)), 0, &[], &mut l); l.clear();
        run(&mut s, &w(Some(1), None), 1, &[], &mut l); assert_eq!(l, [(CORNER, 3)]); assert!(s.touched());
        l.clear(); run(&mut s, &w(None, None), 2, &[], &mut l); assert_eq!(l, [(CAPTION, 9)]); assert!(!s.touched()); assert_eq!(s.state(CAPTION), State::Unused);
        l.clear(); run(&mut s, &w(None, None), 3, &[], &mut l); assert!(l.is_empty());
    }
    #[test] fn after_a_theme_change_everything_is_written_once() {
        let (mut s, mut l) = (Slots::default(), Vec::new());
        run(&mut s, &w(Some(1), Some(2)), 0, &[], &mut l); l.clear(); s.again();
        run(&mut s, &w(Some(1), Some(2)), 1, &[], &mut l); run(&mut s, &w(Some(1), Some(2)), 2, &[], &mut l); assert_eq!(l.len(), 2);
        l.clear(); run(&mut s, &w(None, None), 3, &[], &mut l); assert_eq!(l, [(CAPTION, 9), (CORNER, 3)], "the first original is kept");
    }
}
