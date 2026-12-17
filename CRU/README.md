# Native CuteTool Display Manager

**CuteTool 3.43.0 adds a CRU-style editor** (Display > Display editor) that edits a monitor's own EDID directly: detailed, standard and established resolutions, a timing editor with CVT / reduced-blanking calculators, range limits, CTA-861 and DisplayID blocks (video modes, FreeSync range, HDMI, HDR), the device ID, import/export as .bin or .reg, and the same backup / driver restart / 20-second revert as the profile manager below. Display > Scaling & modes sets the Windows side: resolution, refresh rate, orientation, primary display, scaling and the GPU's scaling mode. The bundled profiles stay available under Display > Display profiles.

CuteTool now includes a native profile importer in Configuration → Display → Native Display Manager. It discovers profiles in this folder automatically and applies EDID / DisplayID bytes directly to the selected connected monitor. No profile conversion is performed.

Supported inputs: raw .bin and .dat; hexadecimal .txt and .csv; and INF files containing HKR,EDID_OVERRIDE byte data. The manager validates the EDID header, declared extension count, complete 128-byte blocks, and checksums. CTA and DisplayID extension blocks are preserved byte-for-byte; Type I and Type VII detailed timings are displayed.

Before applying, it checks the profile manufacturer/product against the selected monitor and warns on a mismatch. It then exports the monitor's existing EDID override. After the monitor restart, a 20-second confirmation window lets you keep the new mode; otherwise the previous override is restored automatically. Restore display backup can also undo the most recent kept change.

After writing the override, the manager restarts the graphics driver the way CRU's restart64.exe does (using restart64.exe when it is installed, otherwise Windows PnPUtil on the display adapter), because the driver only reads a new EDID when it loads; the screen goes dark for a few seconds. If neither works it restarts the monitor device. If Windows cannot restart anything, save your work and reboot to apply the profile. Keep the legacy CRU utility and these profile files as a fallback until the native workflow has been verified on your actual display.

---

# CRU - custom resolution (Hyyote's method)

> **3.46.0: the XG270 profile CuteOS applies by default is `fastscan-only`.** The `hyyote` profile (one DisplayID 2.0 timing, nothing in the base block) gave a black screen on the XG270, and CRU's main window shows nothing for it because DisplayID timings are only listed inside the block. The cause is not confirmed. Two suspects: the driver ignores a DisplayID-only EDID with no base timing, or the monitor cannot sync to the very short horizontal blanking (40 px; the numbers are from Hyyote's own monitor). To tell them apart, try `XG270-PUPPYOS-240-basetiming-test.bin` (Display > Display profiles): it holds the same timing in the DisplayID block **and** in the base block. If that works, the driver was the problem; if it also goes black, the monitor cannot do that timing. A black screen reverts by itself after 20 seconds.

From Hyyote's in-depth-Windows-tweaking guide ("Display scaling and custom resolutions"), credited
there to Proviise. The screenshot `CRU-Hyyote-example.png` is his.

## Download

- CRU 1.5.3 (ToastyX, official): https://www.monitortests.com/download/cru/cru-1.5.3.zip
- Forum thread / newer versions: https://www.monitortests.com/forum/Thread-Custom-Resolution-Utility-CRU
- Scaled Resolution Editor (SRE): https://www.monitortests.com/forum/Thread-Scaled-Resolution-Editor-SRE

Unzip anywhere. You run `CRU.exe`, then `restart64.exe` to apply. `reset-all.exe` undoes everything.

## Steps (as in the screenshot)

1. Run `CRU.exe` and pick your monitor marked **(active)** at the top.
2. Clear everything else on the main window:
   - Established resolutions: click **None** (untick all).
   - Detailed resolutions: **Delete all**.
   - Standard resolutions: **Delete all**.
   - Extension blocks: **Delete all**. NVIDIA ignores ALL your changes if a default extension block
     is left in place.
3. Extension blocks -> **Add...** -> Type **DisplayID 2.0**.
4. Inside it: Data blocks -> **Add...** -> **Detailed resolutions** -> **Add...**
5. Detailed Resolution window:
   - Timing: **Manual**
   - Active: your native resolution (screenshot: 1920 x 1080)
   - **Horizontal total lower, vertical total higher.** Front porch and sync width can go low.
     The screenshot uses: horizontal front porch 1, sync 4, back porch 35 (total 1960);
     vertical front porch 1, sync 1, back porch 163 (total 1245).
   - Refresh rate: **exactly 240.000 Hz** (not 239.980). "Actual" under it must show 240.000.
6. OK out of every window.
7. Optional, as in the screenshot: the monitor's **Edit...** button -> Device ID, change the ID
   (he uses AAAAAAA). Windows then treats it as a new monitor without old cached settings.
8. Run **`restart64.exe`** (or reboot).
9. Check: Settings -> Display -> Advanced display shows 240 Hz, and the **monitor's own menu**
   shows the active resolution. If the monitor shows it, scaling is done by the display.

**Those timing numbers are for his monitor, not yours.** Copy the method, not the numbers. Some panels
refuse very small blanking. If the screen stays black for 15 seconds after `restart64.exe`, press
**F8**: recovery mode unloads the overrides without deleting them. To remove them for good, run
`reset-all.exe` and reboot (it also works from Safe Mode).

## Display scaling (registry, also from his guide)

`HKLM\SYSTEM\ControlSet001\Control\GraphicsDrivers\Configuration\<DisplayID>\00\00` -> `Scaling`
- 1 = identity, **2 = no scaling (his pick)**, 3 = full-screen, 4 = aspect ratio

With a CRU custom resolution the output is display-scaled anyway. He sets 2 too. This changes how
**non-native** resolutions look: if you play stretched in Fortnite or Valorant, test it there
before keeping it.

Then remove every GPU-scaled resolution with **SRE** (link above).

## Not in PUPPYOS on purpose

- His bcdedit block - you chose to keep the CuteOS one.
- RWEverything MSR writes (CPU power limits off, SpeedStep and thermal throttling off). On a 14th-gen
  i7 that is the voltage/degradation path.
- "Disable unnecessary devices" (PCI Express Root Ports, Motherboard resources...): disabling a
  root port disables everything behind it. Only do this by hand, one device at a time.
- Write-cache buffer flushing off (Device Manager -> disk -> Policies): faster, but a power cut can
  corrupt data.

## Ready-made profiles for the ViewSonic XG270 (built from its own EDID)

**Default since 3.40.51: `XG270-PUPPYOS-240-hyyote.bin`** - Hyyote's method exactly: base block without
detailed resolutions (the monitor's range limits 48-240 Hz stay, so G-SYNC keeps its range), one
DisplayID 2.0 extension with a single Type VII timing: 1920x1080, horizontal 1 / 4 / 35 (total 1960),
vertical 1 / 1 / 163 (total 1245), pixel clock 585.648 MHz = **exactly 240.000 Hz** (DisplayID stores
the clock in 1 kHz steps; a normal EDID timing in 10 kHz steps can't hit 240.000 with these totals).
No 60 / 144 Hz modes. The CTA block is gone, so audio over DisplayPort (the monitor's headphone jack) stops.
CuteTool applies it with a keep/revert window: no click within 20 s -> `XG270-PUPPYOS-240-fastscan-only.bin`
(the older fastscan 240 Hz timing alone, also no 60 / 144 Hz) -> if that isn't kept either, whatever
you had before comes back.

Import in CRU (Import...), then run `restart64.exe`. Choose 240 Hz in Settings > Display > Advanced display.
- `XG270-PUPPYOS-240-standard.bin` - 1920x1080 @ exactly 240.000 Hz with the monitor's own blanking (start here).
- `XG270-PUPPYOS-240-fastscan.bin` - same, with more vertical blanking (Hyyote: vertical total higher):
  scans each frame out ~0.2 ms faster. Experimental - if the screen stays black, press F8.
Both keep 1080p60 and 1080p144 as fallbacks, so a rejected mode drops to normal 1080p, never 4:3.
Established/standard resolutions and the TV mode list are removed, as in Hyyote's guide.
