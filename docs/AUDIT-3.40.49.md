# CuteTool audit (3.40.49)

## Feature inventory (existing - reuse, don't duplicate)
| Area | Where |
|---|---|
| Power plans (Low Latency / Desktop), Auto mode | PUPPYTOOL.cs `Power`, PowerForm, PUPPYTOOL-Common.ps1 |
| Game detection, Thread boost (IFEO High), core-0 reservation, timer resolution | GameDetect, Booster, Core0, TimerRes |
| Match reports (PresentMon), Diary | PUPPYTOOL-PresentMon.ps1, report forms |
| Latency check (ETW / DPC) | LatencyForm |
| Hardware Hub (complete) | PUPPYTOOL-Hardware*.cs |
| Music EQ (Equalizer APO) | PUPPYTOOL-MusicEQ.ps1 |
| CRU, NVIDIA profile, driver modder, tools updater | Apply-CRU-Profile.ps1, DriverModder, PUPPYTOOL-Tools.ps1 |
| Repair / Clean / Backup | PUPPYTOOL-Repair.ps1, -Clean.ps1, -Backup.ps1 |
| Updater (GitHub, private repo), Trinity updater | GitHub class, Trinity class, Install-PUPPYTOOL.ps1 |

## Confirmed problems and status
| # | Problem | Fixed in 3.40.49 |
|---|---|---|
| 1 | Updater read version.txt from `main`, then downloaded `zipball/main` separately - main could move in between | Commit SHA resolved first; version + zip both from that SHA |
| 2 | Download not verified (truncated zip, wrong version, missing sources) | Length check, unzip in a fresh staging folder, version.txt + every compiled source checked before the installer runs |
| 3 | Failed build after an update left the PowerShell fallback, no rollback | Installer rolls back to PUPPYTOOL.prev automatically |
| 4 | No startup health check | CuteTool writes health.txt 15 s after start; installer waits up to 2 min, else rolls back; a rolled-back version is skipped by automatic checks |
| 5 | Install + Repair hard-set TargetReleaseVersionInfo=23H2 (older than a 24H2/25H2 install) | `PT-FeaturePin`: installed version by default, `windowsPin` setting (installed / off / NNHn), tray menu "Windows version lock", only touches a lock CuteTool (or the CuteOS playbook) set |
| 6 | C# Config.Save dropped keys it didn't know and wrote non-atomically; damaged file silently reset everything | Merge into existing file, temp file + File.Replace, .bak fallback, damaged file set aside |
| 7 | PS tray `PT-WriteConfig` dropped CuteTool-only keys (dock, musicEq, trinityDir, core0Owned, ...) | Merge-preserving, atomic |
| 8 | Backup: hard-coded hardware/BIOS notes, no manifest/hashes, restore = RawAccel + Afterburner only, Hub state not backed up | Format 1: manifest, SHA-256, live hardware + Hub summary, 8 categories, preview, selection, pre-restore snapshot, rollback, old format readable |

## Not done yet (later phases)
Tuning Lab (A/B on match reports), per-game profiles, Diagnostics Center, broader refactor/tests, UI polish, audio profiles.

## Known limits
- Windows Home may ignore TargetReleaseVersion policies (Microsoft documents them for Pro/Enterprise/Education).
- Rolling back to 3.40.48 or older runs that version's installer, which still writes the fixed 23H2 lock.
- Power plan restore replaces the CuteOS plans by GUID (switches to Balanced for a moment if one is active).
- NVIDIA profile, SCEWIN NVRAM and logs are backed up only; importing NVRAM is only safe on the same BIOS version.
