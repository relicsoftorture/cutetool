# Orbit implementation checklist

Checked items describe source functionality on `feature/orbit`. The branch has no release or installer update. See [gaming setup](GAMING.md) for requirements, backup behavior and rollback.

## New or changed in Orbit

- [x] Nine fixed categories, adjacent page list and 68 registered destinations. Existing page identifiers remain available for shortcuts, history and search.
- [x] Overview with a live power mode banner, mode controls, six direct links, game automation and system controls.
- [x] Shared card, button, toggle, hover, tray mark and focus styling. Shorter transitions and motion suppression during gaming.
- [x] Orbit wallpaper, Start and Run surfaces, animated Start scrolling and taskbar button.
- [x] Start hook renewal, Ctrl+Esc handling, Explorer restart recovery and current-user Start diagnostics.
- [x] Native Explorer as the default on new installs. First installs migrate supported Files associations and remove the verified app for the current user.
- [x] Supported window frames, Explorer tree, classic tools, winver replacement, Terminal and classic console palette.
- [x] Preserve pending ThreadBoost game and DWM restore data when identity checks fail temporarily.
- [x] CuteOS keeps the boot diagnostics channel, rejects stale readings and checks audit policy backup success.
- [x] Fortnite settings preview, graphics import, competitive and balanced presets and last-change restore.
- [x] Roblox desktop quality presets and previous-value restore. Compatible Minecraft Java and Unreal config import.
- [x] KovaaK’s Orbit theme and optional pinned Southtowne import with asset verification, backup and undo.
- [x] Moondrop LAN Clarity, Air, original and restore. Preserve the EQ switch during boot enforcement.
- [x] Optional SoundCloud public likes to Spotify with reviewed matches and explicit save. Requires API access.
- [x] New Windows UI route checks, native screenshot capture and offline import fixtures.

## Full page inventory

Use Ctrl+1 through Ctrl+9 in the order below. Ctrl+K searches all pages. Alt+Left goes back.

- [x] **Home** — Overview, Welcome, System scan, Maintenance, Restore points, Settings packs, Settings, Updates
- [x] **Play** — Game profiles, Game library, Game rules, Clip organizer, Stream privacy, Discord input
- [x] **Tune** — Diagnostics, Driver latency, Power plans, CPU scheduler, Interrupts, Windows tweaks, Tweak history
- [x] **Devices** — Hardware Hub, NVIDIA & GPU, Screen modes, Display profiles, Display editor, Firmware
- [x] **Design** — Themes, Window colours, Wallpaper, Lock screen, Fonts and effects, Cursors, Icons, Colour picker, Sounds
- [x] **Desktop** — Start & Run, Taskbar, Tray icons, Media bar, Desktop icons, Snap & previews, Window actions, Folder views, Context menu, Notifications
- [x] **Media** — Music & EQ, Rich Presence, Edit presence, Presence extras
- [x] **Storage** — Storage map, Duplicate finder, Downloads, Bulk rename, Images, Hash and unblock, Locked files, Move & link
- [x] **System** — Startup, Apps & tools, Uninstaller, Windows features, Sign-in, Sleep timers, Environment, Hosts file, Port owners, Registry jump

## Existing capabilities retained

- [x] Adaptive ThreadBoost, CPU sets, power plans and interrupt tools.
- [x] PresentMon match reports, match diary, DPC and ISR measurements and timer tests.
- [x] Hardware Hub, NVIDIA profiles, CRU, monitor configuration, app startup and maintenance.
- [x] Game library, clip organizer, screenshots, Discord presence and media bar.
- [x] Ctrl+K search, file utilities, tweak history, restore points and settings packs.

## Pending or excluded

- [ ] Verify Fortnite and Roblox settings persistence and KovaaK’s visuals on real installations.
- [ ] Confirm the intermittent Start error on the affected Windows build and test sleep, fullscreen and multiple monitors.
- [ ] Test live streaming accounts, LAN listening and device attachment. No credentials are included.
- [ ] Benchmark repeated game captures on the target hardware. No FPS or input latency gain is claimed.
- [ ] No automatic device disabling, BIOS changes or new always-running benchmark service.
- [ ] Merge, release and deployment to the user’s PC.

## Native Explorer and current-user migration

New playbooks no longer install Files. The file utilities in CuteTool remain available. First-time setup backs up known Files folder redirects, restores Windows Explorer and uninstalls the verified Files app for the installing account. Save Files settings and finish transfers before installation. Custom handlers and ambiguous packages require manual review. Updates and rollbacks skip automatic migration.

For existing users, close Files and save any app settings first. Run Windows PowerShell as the affected user from the repository root. Preview with ` .\Restore-Explorer.ps1 ` and inspect the publisher and redirects. For Explorer alone use ` .\Restore-Explorer.ps1 -Apply `. To also uninstall the verified package for this account use ` .\Restore-Explorer.ps1 -Apply -UninstallFiles `. Removing the app can remove its local settings. No other user is targeted. The copied launcher directory is left untouched. If Files is not detected, check Settings > Apps. Sign out and back in if required. Test Win+E, ordinary folders and external drives. To revert, reinstall the same Files package first, verify the launcher exists and then import the saved REG files for this user.

Choose Appearance > Looks > Orbit and apply. CuteShell provides the existing About replacement for winver, frame colors, Explorer tree and classic list/tree tinting. Classic consoles inherit the palette. Windows Terminal explicit schemes and individual profile overrides take precedence. Existing named CuteOS palettes can be refreshed via the CuteOS look action, which also changes wallpaper, cursors and sounds. Back up Terminal settings before using it. System dark mode handles modern Explorer surfaces. Elevated windows may require the existing elevated themer. Custom drawing, protected windows and games remain outside full coverage.

## Start error

Run .\\Check-Start.ps1 as the affected user in non-elevated Windows PowerShell. It prints build, registration, manifest presence and recent CuteShell hook and button messages. If unregistered with the original Microsoft manifest still present, .\\Check-Start.ps1 -RegisterMissing attempts current-user registration. Skip this if you intentionally want the native package absent. It cannot replace missing system files. Do not use packages from unrelated builds. See https://learn.microsoft.com/en-us/troubleshoot/windows-client/shell-experience/troubleshoot-start-menu-errors

The source changes address hook renewal gaps, Ctrl+Esc and stale Start-button detection after Explorer restarts. They cannot cover another desktop, a stopped agent or every route to a removed native Start. CuteOS preserves native Start as a fallback.


## Orbit • Crimson Blossom

The static Crimson Blossom wallpaper features Hu Tao winking beneath red plum blossoms beside a gold butterfly. Select Orbit to restore its defaults after using a custom palette.

| Surface | Coverage |
|---|---|
| CuteShell | Start button and menu, taskbar styling, Run and the replacement About Windows panel |
| Explorer | Dark-mode preference and supported navigation trees |
| Classic utilities | Supported native controls in regedit, regedt32, mmc, msinfo32, resmon, perfmon, control, odbcad32, msconfig, dxdiag, charmap, cleanmgr, dfrgui, mstsc, netplwiz, systempropertiesadvanced, wbemtest, eudcedit and verifier |
| CMD and PowerShell | Console defaults and Terminal scheme. Profiles and shortcuts can override colors |
| Other eligible desktop apps | Standard window captions, borders and title text where supported |

Coverage depends on settings, permissions and the Windows build. Exclusions apply to games, anti-cheat, shell classes and user exclusions. Custom-drawn interiors and every Settings page cannot be guaranteed.
