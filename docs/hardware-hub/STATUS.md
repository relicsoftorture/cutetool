# Hardware Hub - status (CuteTool 3.40.47)

Sources: `PUPPYTOOL/PUPPYTOOL-Hardware.cs` (discovery, health checks, BIOS advisor, window),
`PUPPYTOOL/PUPPYTOOL-HardwareTune.cs` (changes) and `PUPPYTOOL/PUPPYTOOL-HardwareLow.cs` (memory timings via PawnIO
IntelMCHBAR - downloaded from the official release on request; ITE Super I/O sensors via PawnIO LpcIO 0.2.11; network page). Test: `ci/HardwareTest.cs` (build-check CI).
Opened from HUD > Configuration > Hardware > Hardware Hub.

## Reads
CPU (registry, topology, ISA, microcode; MSRs via the TraySense PawnIO session - reads only), RAM (SMBIOS), board/BIOS,
PCI/PCIe links (SetupAPI), GPU (NVML), storage (NVMe SMART log), USB, displays (DisplayConfig, HDR, DDC/CI), power plan,
event log (WHEA, Kernel-Power 41, TDR 4101), BIOS settings via SCEWIN export (CuteOS Manual copy).

## Changes (all recorded in C:\ProgramData\PUPPYOS\hardware-hub.json, read back after writing, reversible)
- GPU power limit + core/memory clock offsets (NVML, runtime only). States: testing -> validated after 120 gaming minutes
  without TDR / WHEA / Kernel-Power 41; any of those while testing undoes it (5-min check, and at startup). Shift at
  start skips re-apply. GPU/VBIOS fingerprint must match. Profiles; active profile is stamped into match reports.
- USB input devices: "allow the computer to turn off this device" off (MSPower_DeviceEnable), originals backed up.
- BIOS (SCEWIN): allow-list only - XMP Profile 1; Above 4G + Re-Size BAR + CSM off (UEFI boot only). Full export as
  backup first, partial script import, immediate read-back, verification after the next restart. Protected keywords
  (thermal monitor, PROCHOT, machine check, TPM, Secure Boot, voltage, ratio, power/current limits...) are never written.
  Refuses while Fortnite/Valorant/EAC/BattlEye/Minecraft run.

## Not verified on real hardware yet (first run on the user's PC is the test)
MSR reads through PawnIO, NVML writes and their units, PCIe link properties, DDC/CI, MSPower_DeviceEnable writes,
SCEWIN export/import on the Z790 EAGLE AX (setting names, partial import), CSM/ReBAR option labels.

## Spec table
Intel Default Settings: i9 253/253 W/307 A verified; i7 (253/253/307 A) and i5 (181/181/200 A) from memory.

## Not done
Automatic GPU clock search (needs a stress test), SPD/XMP table and DIMM temperatures (SmbusI801), tRRD/tFAW (TC_ACT
bit layout unverified), command rate, SATA SMART. Fan control deliberately left to the BIOS (all fans on one CPU_FAN hub).
IntelMCHBAR may not be in a signed PawnIO.Modules release yet - the Hub says so if the download finds none.

## 3.40.48
- `PUPPYTOOL/PUPPYTOOL-HardwareRam.cs`: DDR5 module temperatures (PawnIO SmbusI801 0.2.11, SMBus read-word of SPD5118
  MR49:MR50 only), in-app stress test (4 patterns, ~85% of free RAM, all cores), latency/bandwidth benchmark, and the
  RAM auto-tuner (one timing per restart through SCEWIN; verifies the BIOS kept it and the memory controller runs it;
  stress test + WHEA + crash detection; failed step -> back to the last passing value; BIOS reset -> stops; final long
  test). Never writes voltages or the memory frequency. State: C:\ProgramData\PUPPYOS\ram-tuner.json.
- New grouped sidebar (HwNavItem), page headers, overview tiles. CI renders every page to shots/hub-*.png.
- Unverified on real hardware: Gigabyte SCEWIN names of the timing questions (the plan lists what it found and skips the
  rest), whether IntelMCHBAR is in a signed release, DIMM sensor answers on this board.
