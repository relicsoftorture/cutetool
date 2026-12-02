# PUPPYTOOL

The PUPPYOS tray app / HUD (power plans, Thread boost + core 0 isolation, timer resolution, match
reports with input latency and the settings diary, Aim Tuner, monitor profile, footstep EQ, driver
modder, tools updater, GitHub self-update).

- `PUPPYTOOL/` - the app. `PUPPYTOOL.cs` and `AimTuner.cs` are compiled on the PC by Windows' own
  .NET Framework compiler (`Install-PUPPYTOOL.ps1`), so the repo holds source only.
- `CRU/` - XG270 EDID profiles. `Extras/` - Check PUPPYOS and the media bar (installed with updates).
- Release: bump `PUPPYTOOL/version.txt`, run `./build-release.sh`, publish a GitHub Release tagged
  `v<version>` with `dist/puppytool-<version>.zip` attached. Installed PUPPYTOOLs pick it up within
  6 hours (or tray > GitHub updates > Check), never during a game.

Private repo: contains settings derived from the Vain playbook and references to third-party tools.
