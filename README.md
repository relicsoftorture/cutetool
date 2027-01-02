# CuteTool

CuteOS's control app (PUPPYTOOL) and CuteShell (taskbar, Start menu, window colors, Run box), including read-only CuteTool Intelligence diagnostics and safer adaptive Thread Director scheduling. It installs into CuteOS and updates itself from this repository.

## Credits

- **VainOS** - registry values and tool ideas.
- AME Wizard by Ameliorated; Eskezje's timer research; Nvidia Profile Inspector by Orbmu2k (MIT).

- **[lxeoz](https://github.com/lxeoz)** — [Kernel Profiler](https://github.com/lxeoz/kernel-profiler), [NvToolKit](https://github.com/lxeoz/NvToolKit), and [BiosEditor](https://github.com/lxeoz/BiosEditor). Distributed by their authors; CuteTool downloads their official release on demand.
- **[Maplespe](https://github.com/Maplespe)** — [ExplorerBlurMica](https://github.com/Maplespe/ExplorerBlurMica), optional Explorer acrylic preview.

## Background actions

Tools checks upstream releases when opened. Noninteractive actions run without a console; the result and both output streams are saved under the Desktop CuteOS Manual `logs` directory. Restore and advanced diagnostic menus use graphical prompts rather than a console when started from the dashboard. Firmware writes are never initiated automatically. Explorer glass is opt-in until Windows compatibility and performance have been tested.

- [RustyFiles](https://github.com/gelenmedya/rustyfiles) by gelenmedya — the installed HyperGlass file manager, downloaded from official stable releases. WinRust owns the taskbar. Confirm RustyFiles' native default-file-manager prompt once; leave its dock, shell and Open/Save integration disabled.
