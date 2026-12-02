# PUPPYTOOL - notes for Claude

- C# 5 only (Windows' built-in csc v4.0.30319): no `$""`, `?.`, `=>` members, `nameof`, `out var`,
  auto-property initializers. Can't be compiled on Linux - check brackets/strings carefully.
- Never touch a game process at runtime (anti-cheat). Game-side changes only via Windows settings (IFEO,
  ReservedCpuSets, timer resolution, power plans).
- No kernel drivers from the web, no test signing, no MSR writes.
- Every release: bump PUPPYTOOL/version.txt (same number as the PUPPYOS playbook), commit to main with a
  user-facing first line (PUPPYTOOL shows the commit message as the update note). The installed apps
  update from main - never push half-done work to main; use a branch until it's finished.
- The user's preferences: answer first, concise, flag risks, confirm ToS-safety of changes.
