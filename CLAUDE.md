# PUPPYTOOL - notes for Claude

- C# 5 only (Windows' built-in csc v4.0.30319): no `$""`, `?.`, `=>` members, `nameof`, `out var`,
  auto-property initializers. Can't be compiled on Linux - check brackets/strings carefully.
- Never read, write or inject into a game's memory (anti-cheat). Scheduling-level calls on a game are the user's
  accepted risk (CPU sets, ideal processor, priority via IFEO); keep them out of anything new unless asked.
- No kernel drivers from the web, no test signing, no MSR writes.
- Every release: bump PUPPYTOOL/version.txt (same number as the PUPPYOS playbook), commit to main with a
  user-facing first line (PUPPYTOOL shows the commit message as the update note). The installed apps
  update from main - never push half-done work to main; use a branch until it's finished.
- The user's preferences: answer first, concise, flag risks, confirm ToS-safety of changes.
- Performance work (3.48): `PUPPYTOOL-Sched.cs` (thread hints, always read back and restored; off in anti-cheat games unless the user
  turns it on), `-Bench.cs` (frame statistics, in-match A/B), `-Inventory.cs` + `optimizations.json` (every setting with its evidence;
  update it when a value is added, changed or removed), `-Driver.cs` (NVIDIA package checks), `CuteOS-NicLib.ps1` (only values the
  driver offers, snapshot + recovery), `-PerfPages.cs`. New .cs files go into Install-PUPPYTOOL.ps1 twice and into build-check.yml.
- Never claim an effect without a measurement: no target-hardware benchmark exists yet for 3.48.
