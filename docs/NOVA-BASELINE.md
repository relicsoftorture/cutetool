# Nova-inspired baseline changes

No alternate preset or category is added. Existing default, repair and install paths share:
- MMCSS responsiveness 10, IdleDetectionCycles 1; retain multimedia service, task defaults and ThreadBoost.
- GameDVR fullscreen behavior settings 0 (Nova), without changing NVIDIA profiles.
- Gaming AC min state 100 on desktop; portable, battery and desktop/everyday plan preserved.
- Driver-advertised RX/TX targets 272/528/1040 based on negotiated link speed for confirmed NDIS drivers (PE import detection), two queues if supported and no explicit affinity pin, existing benchmark winners take priority. USO/UDP RSC enabled only if advertised. Connection/driver limitations may prevent any change.
- Multi-target corroborated IPv4 MTU reduction with readback/connectivity check and adapter-identity undo. DNS timing diagnostics record results without replacing configured local/VPN DNS.
- Confirmed HDD restores SysMain/prefetch/ReadyBoot; unknown or SSD storage is untouched, including cache flush and firmware protections.
- Appearance navigation retired except Wallpaper, WinRust and media/tray controls. Theme internals remain for existing shell/tray compatibility.
- Native CuteShell agent refuses active/pending WinRust handoff and ignores Start/Run events during handoff. Watchdog stops stray agents; theme-only executable stays available. WinRust rollback must release handoff before full CuteShell apply.

Not migrated in this pass: all remaining undocumented registry fields; ACL, update/recovery and security weakening; disabling MMCSS based on NIC driver; blanket device removal; full Nova power plan replacement; runtime throughput-based buffer selection; automatic DNS provider changes; AMD custom driver installation; VF/fan UI and audio mixer, disk usage browser. No proprietary executable or UI is copied. The 100% CPU minimum and undocumented MMCSS idle field are user-requested hypotheses, not claimed latency improvements.

Verification required before release: Windows CI, fresh install/upgrade/repair, actual Win+R/Win key and rollback under WinRust (including boot and taskbar restart), media/tray, Realtek network and HDD, portable behavior, game frametimes/audio. Static consistency checks only in Linux.

### Permission and graphics follow-up
- All 47 Nova app consent/privacy policies in the playbook and typed repair catalog; existing installations migrate once per SID and journal original values. Explicit webcam/microphone Deny is preserved on existing installs and repair. App privacy policies are not NTFS permissions; some Store app functionality may be restricted.
- Undo the migration using the elevated bundled `CuteOS-RepairBaseline.ps1 -Action Undo -PermissionMigration` under the same Windows account. The installer intentionally does not reapply the migration marker after undo; full repair reapplies the baseline except explicit privacy denials and recorded user choices. 
- 13 exact Nova graphics flags are exposed on the existing graphics settings page. Four validation/process-status flags are reference-only. Nine are NVIDIA-gated, journaled manual experiments, never applied on install or repair: actual effect is undocumented and no latency gain is claimed. NetAdapterCx IdleRestriction=1 is applied only on the confirmed driver model with an advertised property, through the existing backup and capability checks. They act on the Windows graphics stack globally, not just the NVIDIA device.
- Nova's BCD recoveryenabled=no, legacy boot menu and nx optin were already in CuteOS. Keep recovery partition, WinRE and restore points intact; do not broaden recovery disabling. No SYSTEM/TrustedInstaller deny ACLs, update binary renames, arbitrary driver validation bypass, or AMD driver changes.
