Competitive NVIDIA profiles for CuteTool and CuteOS 3.48.3

The optional CuteOS-v2-3060Ti.nip in PUPPYTOOL targets a desktop RTX 3060 Ti with an i7-14700KF. It preserves all 164 v2 setting IDs, including undocumented overrides. Seven values change. Use highest available refresh, application-controlled antialiasing, automatic Vulkan/OpenGL presentation, default DLSS SR and RR mode selection, no driver frame generation override and a bounded shader disk cache (16384). V-Sync and G-SYNC remain off. The legacy one-frame render queue and maximum performance power mode remain. This global profile can increase idle power, reduce filtering quality and cause tearing.

Export your current profiles before importing. Import the optional file manually in NVIDIA Profile Inspector, apply and check game-specific overrides. Enable Reflex where available. No fixed FPS cap is imposed. Compare uncapped against a sustainable in-game cap with GPU headroom using the same warmed replay and at least three alternating captures. Compare p99 and p99.9 frame times separately from measured latency. No hardware performance improvement has been verified. Reimport your backup to undo.

CuteOS uses a 26-setting subset for its standard import with driver-controlled power. CuteTool updates copy the optional profile without importing it. Importing a subset may leave previous overrides in place.
