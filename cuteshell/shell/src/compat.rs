// What this Windows build supports - checked before anything is applied, and shown by `cuteshell status`.
use crate::win::*;

pub struct Compat {
    pub build: u32,
    pub ubr: u32,
    pub win11: bool,
    pub xaml_taskbar: bool,      // Windows 11 XAML taskbar present (the Explorer module can style it)
    pub never_combine: bool,     // "never combine" / app labels (22621.2361+ / 23H2)
    pub clock_seconds: bool,     // seconds in the taskbar clock (22621.1928+; shown as a switch in Windows Settings)
    pub gallery: bool,           // Gallery in the navigation pane
    pub classic_menu: bool,      // Windows 11 compact menu can be swapped for the classic one
}

pub fn detect() -> Compat {
    let (build, ubr) = build();
    let win11 = build >= 22000;
    let tb = taskbar();
    let bridge = wide("Windows.UI.Composition.DesktopWindowContentBridge");
    let xaml = tb != 0 && unsafe { FindWindowExW(tb, 0, bridge.as_ptr(), std::ptr::null()) } != 0;
    Compat {
        build, ubr, win11,
        xaml_taskbar: win11 && xaml,
        never_combine: build >= 22631 || (build == 22621 && ubr >= 2361),
        clock_seconds: build >= 22631 || (build == 22621 && ubr >= 1928),
        gallery: build >= 22621,
        classic_menu: win11,
    }
}

impl Compat {
    pub fn report(&self) -> Vec<String> {
        let yn = |b: bool| if b { "supported" } else { "NOT supported on this build" };
        vec![
            format!("Windows build {}.{} ({})", self.build, self.ubr, if self.win11 { "Windows 11" } else { "Windows 10 or older" }),
            format!("Taskbar look (glass / clear / tint, top line): {}", if self.xaml_taskbar { "supported (Windows 11 XAML taskbar found)" } else { "NOT available - no Windows 11 XAML taskbar running" }),
            format!("App labels / never combine: {}", yn(self.never_combine)),
            format!("Clock seconds: {}", yn(self.clock_seconds)),
            format!("Hide Gallery: {}", yn(self.gallery)),
            format!("Classic right-click menu: {}", yn(self.classic_menu)),
            "Alignment, auto-hide, multi-monitor, search, Task View: supported (Windows settings)".into(),
            "CuteShell Start menu: supported (own window; Windows key)".into(),
            "Taskbar on top / left / right: NOT supported on Windows 11 without patching Explorer - not offered".into(),
            "Taskbar icon size / spacing: NOT supported (Explorer positions icons natively; tested on 26100) - not offered".into(),
        ]
    }
}
