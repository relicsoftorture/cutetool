# MMCSS scheduler profile

The global values shared by the four presets of [arsenzaaa/MMCSS-TWEAKER](https://github.com/arsenzaaa/MMCSS-TWEAKER/blob/main/src/MmcssTweaker.Core/Presets/Presets.cs) are configured by the CuteOS playbook and offered in CuteTool at **Tune → Optimizations → CPU → MMCSS scheduler profile**. This is an experimental profile, not a measured performance improvement.

| DWORD | Observed CuteOS baseline | New value |
|---|---:|---:|
| NetworkThrottlingIndex | 10 | 10 |
| SystemResponsiveness | 10 | 20 |
| MaxThreadsPerProcess | absent | 8 |
| MaxThreadsTotal | absent | 64 |
| NoLazyMode | 1 | 0 |
| SchedulerTimerResolution | absent | 10000 |
| LazyModeTimeout | absent | 0xFFFFFFFF |
| SchedulerPeriod | absent | 1000000 |
| IdleDetectionCycles | absent | 31 |

The baseline is the supplied registry export, not a claim about all Windows builds. The signed DWORD representation of `0xFFFFFFFF` in CuteTool is `-1`. The real Windows registry reports that as the same bit pattern.

Audio and Pro Audio task profiles, Games, DWM, and the CPU scheduler (0x2A) are unchanged. Microsoft's [MMCSS reference](https://learn.microsoft.com/en-us/windows/win32/procthread/multimedia-class-scheduler-service) identifies High as the category for pro-audio tasks; lowering their priority without measuring buffer underruns could make low latency worse. The registry export had no RX execution-profile key or NDIS ReceiveWorkerThreadPriority, and did not identify the active driver stack or a valid RSS target. Do not create RX profiles or change RSS/NDIS priority based solely on the Realtek adapter name.

On an existing installation, use **Use CuteOS value** and reboot. **Restore** restores recorded pre-apply values, including originally missing values. If freshly installed, the previous state was not recorded by CuteTool; Windows defaults are a separate operation. Re-test audio glitches and game frametime percentiles under matching conditions before deciding whether to keep the profile.
