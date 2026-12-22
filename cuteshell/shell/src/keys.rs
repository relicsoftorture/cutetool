// Windows-key logic, without any Windows call, so every sequence can be tested (cargo test).
//
// Why this exists: Windows opens its own Start when it sees a Windows key go down and up alone. On a PC where Start was
// removed (CuteOS before 3.40.41 did that by default) Explorer then shows "Critical Error - Your Start menu isn't working".
// CuteShell therefore has to notice EVERY lone press. The old code kept one flag ("the key is down") and trusted that the
// release always arrives. It does not: after Win+L the release goes to the lock screen, after a UAC prompt or Ctrl+Alt+Del
// to the secure desktop. The flag stayed set, and the first press after unlocking went to Windows untouched.
// Now a press only counts as "still held" (auto-repeat) when Windows itself says the key is physically down.

pub const VK_LWIN: u32 = 0x5B;
pub const VK_RWIN: u32 = 0x5C;
const VK_ESC: u32 = 0x1B;
const VK_R: u32 = 0x52;
/// our own injected keys carry this mark and are always passed on untouched
pub const MARK: usize = 0x4355_5445;

#[derive(Clone, Copy, Default, Debug, PartialEq, Eq)]
pub struct Out { pub swallow: bool, pub mask: bool, pub toggle: bool, pub run: bool }

#[derive(Clone, Copy, Default, Debug)]
pub struct Mods { pub ctrl: bool, pub shift: bool, pub alt: bool }

#[derive(Default, Debug)]
pub struct Keys { pub win: bool, pub combo: bool, pub ran: bool, pub ctrl_esc: bool }

impl Keys {
    /// Forget what is held: session unlocked, PC woke up, hook renewed after a gap.
    pub fn reset(&mut self) { *self = Keys::default(); }

    /// One keyboard event. `held` = Windows says this key was already physically down before the event
    /// (GetAsyncKeyState inside the hook still shows the state before it).
    pub fn event(&mut self, vk: u32, down: bool, held: bool, m: Mods, start: bool, run: bool) -> Out {
        let mut o = Out::default();
        if vk == VK_ESC {
            // Ctrl+Esc opens Windows' Start too; Ctrl+Shift+Esc (Task Manager) stays Windows' own
            if self.ctrl_esc { if down && held { o.swallow = true; return o; } if !down { self.ctrl_esc = false; o.swallow = true; return o; } self.ctrl_esc = false; }
            if down && !self.win && start && m.ctrl && !m.shift && !m.alt { self.ctrl_esc = true; o.swallow = true; o.toggle = true; return o; }
        }
        if vk == VK_LWIN || vk == VK_RWIN {
            if down {
                if !self.win || !held { self.win = true; self.combo = m.ctrl || m.shift || m.alt; self.ran = false; }
            } else {
                let alone = self.win && !self.combo;
                // a harmless unassigned key between down and up keeps Windows' own Start closed
                if (alone && start) || self.ran { o.mask = true; }
                if alone && start && !self.ran { o.toggle = true; }
                // the press was never seen (it happened on another desktop): Windows did not see it either, nothing to do
                self.win = false; self.combo = false; self.ran = false;
            }
            return o;
        }
        if self.win {
            if vk == VK_R && run && !m.ctrl && !m.shift && !m.alt {
                if down && !self.ran { o.run = true; self.ran = true; self.combo = true; }
                o.swallow = true;
                return o;
            }
            if down { self.combo = true; }
        }
        o
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    const N: Mods = Mods { ctrl: false, shift: false, alt: false };
    const L: u32 = 0x4C;

    // the logic as shipped up to 3.48.0, kept to show what it did
    #[derive(Default)] struct Old { win: bool, combo: bool, ran: bool }
    impl Old {
        fn event(&mut self, vk: u32, down: bool) -> (bool, bool) {   // (mask, toggle)
            if vk == VK_LWIN {
                if down && !self.win { self.win = true; self.combo = false; }
                if !down {
                    let mask = self.win && (!self.combo || self.ran); let toggle = self.win && !self.combo;
                    self.ran = false; self.win = false; return (mask, toggle);
                }
            } else if down && self.win { self.combo = true; }
            (false, false)
        }
    }

    #[test] fn old_logic_leaks_the_first_press_after_win_l() {
        let mut k = Old::default();
        k.event(VK_LWIN, true); k.event(L, true);                    // Win+L: both releases go to the lock screen
        k.event(VK_LWIN, true);
        assert_eq!(k.event(VK_LWIN, false), (false, false), "nothing was masked: Windows sees a lone Windows key");
    }
    #[test] fn first_press_after_win_l_opens_cuteshell() {
        let mut k = Keys::default();
        k.event(VK_LWIN, true, false, N, true, true); k.event(L, true, false, N, true, true);
        k.event(VK_LWIN, true, false, N, true, true);                // physically up before this press
        let o = k.event(VK_LWIN, false, true, N, true, true);
        assert!(o.mask && o.toggle);
    }
    #[test] fn lone_press_and_rapid_presses() {
        let mut k = Keys::default();
        for _ in 0..200 { assert_eq!(k.event(VK_LWIN, true, false, N, true, true), Out::default()); let o = k.event(VK_LWIN, false, true, N, true, true); assert!(o.mask && o.toggle && !o.swallow); }
    }
    #[test] fn auto_repeat_is_one_press() {
        let mut k = Keys::default();
        k.event(VK_LWIN, true, false, N, true, true); k.event(0x45, true, false, N, true, true);
        for _ in 0..30 { k.event(VK_LWIN, true, true, N, true, true); }
        let o = k.event(VK_LWIN, false, true, N, true, true); assert!(!o.toggle && !o.mask, "Win+E stays Win+E");
    }
    #[test] fn win_r_opens_run_once_and_never_native_start() {
        let mut k = Keys::default();
        k.event(VK_LWIN, true, false, N, true, true);
        let a = k.event(VK_R, true, false, N, true, true); assert!(a.run && a.swallow);
        let b = k.event(VK_R, true, true, N, true, true); assert!(!b.run && b.swallow);
        assert!(k.event(VK_R, false, true, N, true, true).swallow);
        let o = k.event(VK_LWIN, false, true, N, true, true); assert!(o.mask && !o.toggle, "Windows saw a lone Windows key: it must be masked");
    }
    #[test] fn run_off_or_start_off_pass_through() {
        let mut k = Keys::default();
        k.event(VK_LWIN, true, false, N, false, false); assert_eq!(k.event(VK_R, true, false, N, false, false), Out::default());
        assert_eq!(k.event(VK_LWIN, false, true, N, false, false), Out::default());
        k.event(VK_LWIN, true, false, N, false, true); assert_eq!(k.event(VK_LWIN, false, true, N, false, true), Out::default());
    }
    #[test] fn ctrl_esc_and_task_manager() {
        let mut k = Keys::default(); let c = Mods { ctrl: true, ..N };
        let o = k.event(VK_ESC, true, false, c, true, true); assert!(o.swallow && o.toggle);
        let o = k.event(VK_ESC, true, true, c, true, true); assert!(o.swallow && !o.toggle);
        assert!(k.event(VK_ESC, false, true, c, true, true).swallow);
        let s = Mods { ctrl: true, shift: true, alt: false }; assert_eq!(k.event(VK_ESC, true, false, s, true, true), Out::default());
        assert_eq!(k.event(VK_ESC, false, true, s, true, true), Out::default());
        assert_eq!(k.event(VK_ESC, true, false, N, true, true), Out::default(), "plain Esc belongs to the program");
    }
    #[test] fn ctrl_win_shortcuts_do_not_open_start() {
        let mut k = Keys::default(); let c = Mods { ctrl: true, ..N };
        k.event(VK_LWIN, true, false, c, true, true); let o = k.event(VK_LWIN, false, true, c, true, true); assert!(!o.toggle && !o.mask);
    }
    #[test] fn release_without_a_press_does_nothing() { let mut k = Keys::default(); assert_eq!(k.event(VK_LWIN, false, false, N, true, true), Out::default()); }
    #[test] fn reset_after_unlock() { let mut k = Keys::default(); k.event(VK_LWIN, true, false, N, true, true); k.reset(); assert_eq!(k.event(0x41, true, false, N, true, true), Out::default()); assert_eq!(k.event(VK_LWIN, false, true, N, true, true), Out::default()); }
}
