// The Orbit palette: one list of colours for every CuteShell surface. CuteTool's Theme class holds the same values;
// ci/UiTest.cs compares the two lists, and the tests below check that text stays readable on every surface.
#![allow(dead_code)]
pub const BG: u32 = 0x160F11;
pub const CARD: u32 = 0x241719;
pub const PANEL: u32 = 0x322023;
pub const HOVER: u32 = 0x4B282B;
pub const ACCENT: u32 = 0xFF796D;
pub const ACCENT2: u32 = 0xF5C47E;
pub const TEXT: u32 = 0xFFF1D9;
pub const MUTED: u32 = 0xD6B6AA;
pub const BORDER: u32 = 0x61373A;
// meaning
pub const SUCCESS: u32 = 0x8FD8A8;
pub const WARNING: u32 = 0xF4C86E;
pub const ERROR: u32 = 0xFF9C8F;
pub const DISABLED: u32 = 0x9C827C;
pub const FOCUS: u32 = 0xF5C47E;
pub const SELECTION: u32 = 0x5A2D31;
pub const INACTIVE: u32 = 0x48282A;

pub const ALL: [(&str, u32); 16] = [("background", BG), ("card", CARD), ("panel", PANEL), ("hover", HOVER), ("accent", ACCENT), ("accent2", ACCENT2), ("text", TEXT), ("muted", MUTED), ("border", BORDER),
    ("success", SUCCESS), ("warning", WARNING), ("error", ERROR), ("disabled", DISABLED), ("focus", FOCUS), ("selection", SELECTION), ("inactive", INACTIVE)];

/// WCAG 2 contrast ratio of two colours (1..21).
pub fn contrast(a: u32, b: u32) -> f32 {
    let lin = |v: u32| { let c = v as f32 / 255.0; if c <= 0.03928 { c / 12.92 } else { ((c + 0.055) / 1.055).powf(2.4) } };
    let lum = |c: u32| 0.2126 * lin((c >> 16) & 255) + 0.7152 * lin((c >> 8) & 255) + 0.0722 * lin(c & 255);
    let (x, y) = (lum(a), lum(b));
    (x.max(y) + 0.05) / (x.min(y) + 0.05)
}
/// Black-ish or ivory text, whichever reads better on `bg`.
pub fn text_on(bg: u32) -> u32 { if contrast(TEXT, bg) >= contrast(BG, bg) { TEXT } else { BG } }

#[cfg(test)]
mod tests {
    use super::*;
    #[test] fn text_is_readable_on_every_surface() {
        for (n, s) in [("background", BG), ("card", CARD), ("panel", PANEL), ("hover", HOVER), ("selection", SELECTION), ("inactive", INACTIVE)] {
            for (t, c) in [("text", TEXT), ("muted", MUTED), ("success", SUCCESS), ("warning", WARNING), ("error", ERROR)] { assert!(contrast(c, s) >= 4.5, "{} on {}: {:.2}", t, n, contrast(c, s)); }
        }
        for s in [BG, CARD, PANEL] { assert!(contrast(DISABLED, s) >= 3.0, "disabled {:.2}", contrast(DISABLED, s)); assert!(contrast(FOCUS, s) >= 3.0); assert!(contrast(ACCENT, s) >= 4.5); }
        assert!(contrast(BG, ACCENT) >= 4.5 && contrast(BG, ACCENT2) >= 4.5, "dark text on accent buttons");
    }
    #[test] fn picks_the_readable_text() { assert_eq!(text_on(0xFFFFFF), BG); assert_eq!(text_on(BG), TEXT); assert_eq!(text_on(ACCENT), BG); }
}
