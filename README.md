# PUPPYTOOL

The PUPPYOS tray app / HUD (power plans, Thread boost + core 0 isolation, adaptive Thread Director,
PUPPYTOOL Intelligence read-only diagnostics, timer resolution, match reports with input latency and
the settings diary, Aim Tuner, monitor profile, footstep EQ, driver modder, tools updater, GitHub self-update).

- `PUPPYTOOL/` - the app. `PUPPYTOOL.cs` and `AimTuner.cs` are compiled on the PC by Windows' own
  .NET Framework compiler (`Install-PUPPYTOOL.ps1`), so the repo holds source only.
- `CRU/` - XG270 EDID profiles. `Extras/` - Check PUPPYOS and the media bar (installed with updates).
- Release = push to `main` with a higher `PUPPYTOOL/version.txt`. Installed PUPPYTOOLs read that file,
  download the repo and run `PUPPYTOOL/Install-PUPPYTOOL.ps1 -FromUpdate` - within 6 hours (or tray >
  GitHub updates > Check), never during a game. A GitHub Action also attaches a zip to a Release.

Private repo: contains settings derived from the Vain playbook and references to third-party tools.
