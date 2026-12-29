# Dependency automation — 3.48.14

- Fresh CuteOS: a one-time elevated task at the first administrator sign-in repairs missing VC++ v14 x64/x86 packages and installs only the WinRust taskbar. Windows Explorer and Search are retained. The task deletes itself; failures are logged and require an explicit retry. Existing CuteOS/CuteTool upgrades never activate a replacement shell.
- Standalone CuteTool install/update: asynchronously checks missing runtimes and pre-caches the pinned, SHA-256-verified WinRust installer after the tray starts. No shell replacement, recurring download loop, new service, or delay in tray startup.
- Maintenance > Prepare missing dependencies / Dependency status: rerun setup without taking over the desktop; Desktop > WinRust > Install WinRust taskbar performs the explicit handoff.
- Spotify transfer can reuse a signed machine-wide Python interpreter or silently install a signed Python.org interpreter (3.14.11) inside Program Files with tkinter, no PATH changes or pip. Credentials remain manual.
- Enabled match reports recover a missing signed PresentMon download during preparation. Downloads retry using bounded timeouts. Tool downloads recover stale version markers; Windows tar can extract 7z where 7-Zip is absent.
- Logs: %ProgramData%\PUPPYOS\dependencies.log, puppytool.log and upstream WinRust install.log. Return to CuteShell is still available. No coercive repair or full Rust desktop is automatic. Software prerequisites are not a performance tweak.
