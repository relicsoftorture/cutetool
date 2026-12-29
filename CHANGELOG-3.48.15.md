# 3.48.15 — update reliability
- CuteTool now installs the published stable release archive, validates the exact asset name, size, SHA-256 and staged version, and includes the built CuteShell binaries.
- The update page shows persistent status, installed version, token setup and release links. Token saving does not perform blocking network calls; CuteTool access and updates no longer depend on Trinity permissions or update completion.
- Existing game and network-test deferral and rollback remain. Update backup now preserves CuteShell binaries; installer reports health-check success or rollback.
- Users with a broken older updater can extract this release and run PUPPYTOOL/Install-PUPPYTOOL.ps1 -FromUpdate as administrator.
