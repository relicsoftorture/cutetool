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
