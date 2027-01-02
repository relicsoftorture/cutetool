# Performance lab and ThreadBoost protections

CPU > Performance lab exposes controlled, reboot-dependent comparisons for MMCSS responsiveness, lazy mode, idle detection, shared ready queues, global timers, HAGS, preemption and foreground quantum. The UI is built with existing CuteTool controls, not another window.

1. Enable Match report. Record at least five repeatable runs with the existing setting.
2. Select one setting and value, apply, restart and repeat the same workload. Do not change drivers, clocks, resolution or game settings between runs.
3. Home > Compare (also linked from Performance lab) groups the saved sessions by the selected setting. Unknown or absent historical samples are not treated as a configuration. Check p99, 1% lows, pacing and confidence, not only average FPS.
4. Restore original returns the recorded DWORD or removes the override if it did not exist. The journal is written before modifying the registry and is retained on verification failure. A changed Windows build or external edit prevents blind recovery. Do not run repair while a trial is pending.

The interrupt workload sampler measures DPC/ISR CPU time per logical processor over 12 seconds; it does not infer a device or change its affinity. Use Device affinity and the ISR/DPC trace for device-specific tests; do not assume that the coolest core is optimal. Never set every interrupt to high priority automatically.

ThreadBoost exclusions are exact executable names and are persisted. They prevent background CPU-set, priority, I/O and EcoQoS changes; game guidance, existing anti-cheat protections and the matching process's own settings remain separate. Existing focus restore, regression guard and hardware-aware topology detection are retained.

The values are candidates, not proven wins. They are not automatically inserted into Repair CuteOS or changing YURI. Build allowlist: 22631, 26100 and 26200. No KernelOS profile is included because a verified profile file was not available. ETW wakeup scheduling, automated per-device placement experiments, driver-specific advanced QoS and experimental audio / working-set changes require further engineering and real hardware validation.
