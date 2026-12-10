# Hardware Hub - status

Branch `hardware-hub`. Source: `PUPPYTOOL/PUPPYTOOL-Hardware.cs`, test: `ci/HardwareTest.cs` (runs in build-check CI).
Opened from HUD > Configuration > Hardware > Hardware Hub (`TrayApp.Action("hardware")`).

## Done (phase 1-2 of the master prompt): read-only
- Discovery: CPU (registry, topology, ISA, microcode), CPU registers via the existing TraySense PawnIO session
  (`Ts.ReadMsr`, IntelMSR module, reads only: 0x1A2, 0x606, 0x610, 0x601, 0x64F, 0x1B1, 0xCE, 0x1AD), RAM (SMBIOS/WMI),
  board/BIOS, PCI + PCIe link (SetupAPI DEVPKEY_PciDevice_*), GPU (PCI subsystem + NVML reads), storage (MSFT_PhysicalDisk +
  NVMe SMART log via IOCTL_STORAGE_QUERY_PROPERTY), USB (+ MSPower_DeviceEnable), displays (DisplayConfig, HDR, DDC/CI
  brightness read), active power plan, event log (WHEA, Kernel-Power 41, TDR 4101).
- Health checks (`HwAdvisor.Analyze`, pure, unit-tested) and BIOS advisor (`HwAdvisor.Bios`).
- Spec table `HwSpec` is offline. Intel Default Settings values: i9 253/253/307 A verified; i7 (253/253/307 A) and i5
  (181/181/200 A) are from memory - check against Intel's published table before trusting them.

## Verified where
- CI (Azure VM, AMD EPYC, no GPU): scan, every section, window layout, NVMe SMART read, decoders, rules on mock hardware.
- NOT yet verified on real Intel/NVIDIA/Gigabyte hardware: MSR reads through PawnIO, NVML fields, PCIe link properties,
  DDC/CI, MSPower_DeviceEnable mapping. First run on the user's PC is the real test.

## Not done (later phases)
- Any write path (NVML power limit / offsets / fans, device power policy), transaction + rollback + boot-loop guard,
  profiles, PresentMon A/B measurement of changes.
- RAM active timings and SPD (needs a memory-controller / SMBus PawnIO module - not shipped), Super I/O fans/VRM temps.
- SATA SMART.
- Sync to the cuteos repo (Executables/PUPPYTOOL + its puppytool-build.yml compile line) when merging to main.
