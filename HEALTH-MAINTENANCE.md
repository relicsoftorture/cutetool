# Health, diagnostics and experiments

Open CuteTool > Maintenance (or use Search). Reports and journals: `%ProgramData%\PUPPYOS\Health`.

- Stability: seven days of recent System/Application critical and error events and WHEA warnings (up to 500 records per queried log). Text and review-before-sharing ZIP. Raw messages, account names, machine names, paths and dumps are deliberately not included. Hardware models and event provider names remain visible.
- Configuration snapshot: selected registry and packet coalescing states, service start modes, Microsoft scheduled-task enabled states, bound driver information, power scheme and Windows build. Compare is read-only. CuteOS records a one-time baseline after the NIC bootstrap but before remaining tweaks. Standalone CuteTool compares with the oldest manually saved snapshot if no setup baseline exists. Not a complete stock image or general restore.
- Driver audit identifies older packages with matching provider/class/INF filename, higher version available and no CIM-reported binding. Boot-critical packages excluded. Disconnected devices may still need a package. Selective cleanup confirms one INF, rechecks candidates, exports a backup, uses PnPUtil without force or uninstall, then verifies removal. The backup remains for manual re-add.
- Latency experiments: explicit 38/42 scheduler priority separation and global packet coalescing on/off. Build numbers 22631, 26100 and 26200. No automatic application. Original value (including absence) journaled, read back, and reversible. Restore refuses unrelated intervening changes. Close games and benchmark separately.
- Optimizations: larger NTFS pool limits optional; avoid on memory-constrained PCs. Existing rollback is used.
- CuteOS sets GameDVR capture off consistent with its existing policies.

CPU Sets scheduling, MSI/affinity, FSO/MPO options, Autoruns, backups and benchmark tools already exist. No XOS source/assets copied. No blanket ACL, driver interrupt, security, service, timer or graphics defaults imported. No measured latency improvement claimed. Real hardware/game testing remains necessary.

References: Microsoft Learn CPU Sets, PnPUtil Command Syntax, Set-NetOffloadGlobalSetting, fsutil behavior.
