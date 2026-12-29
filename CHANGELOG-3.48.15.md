# 3.48.15 — update reliability
- CuteTool now installs the published stable release archive, validates the exact asset name, size, SHA-256 and staged version, and includes the built CuteShell binaries.
- The update page shows persistent status, installed version, token setup and release links. Token saving does not perform blocking network calls; CuteTool access and updates no longer depend on Trinity permissions or update completion.
- Existing game and network-test deferral and rollback remain. Update backup now preserves CuteShell binaries; installer reports health-check success or rollback.
- Users with a broken older updater can extract this release and run PUPPYTOOL/Install-PUPPYTOOL.ps1 -FromUpdate as administrator.
- Media bar: retain last good media session across short Windows timeouts, bound stale data, retry transient taskbar scans, preserve same-anchor layout for up to five seconds only, and distinguish maximized apps from fullscreen. No new polling loop.
- WinRust: minimal centered taskbar, hidden known notification icons, Seaside and other palette sync, and CuteShell's theme-only helper/Winver alongside the Rust bar.
- WinRust recovery: restore an owned Task Manager IFEO redirect, add a native Start shortcut, diagnose disabled-UAC compatibility, and leave unrelated debuggers untouched. WinRust programs no longer trigger game-mode detection.
