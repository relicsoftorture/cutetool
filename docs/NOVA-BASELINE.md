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
