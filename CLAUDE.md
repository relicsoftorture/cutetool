# PUPPYTOOL - notes for Claude

- C# 5 only (Windows' built-in csc v4.0.30319): no `$""`, `?.`, `=>` members, `nameof`, `out var`,
  auto-property initializers. Can't be compiled on Linux - check brackets/strings carefully.
- Never touch a game process at runtime (anti-cheat). Game-side changes only via Windows settings (IFEO,
  ReservedCpuSets, timer resolution, power plans).
- No kernel drivers from the web, no test signing, no MSR writes.
- Every release: bump PUPPYTOOL/version.txt (same number as the PUPPYOS playbook), ./build-release.sh,
  GitHub Release `v<version>` with the zip, release notes = user-facing changes.
- The user's preferences: answer first, concise, flag risks, confirm ToS-safety of changes.
