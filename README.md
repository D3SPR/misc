# misc

Small finished things that don't need a repo of their own. Each folder stands alone and has its own README.

| folder | what |
| --- | --- |
| [`ghost-cursor`](ghost-cursor) | Ghost Pointer for Linux (niri + Quickshell, Python): every pointer device gets a cursor of its own |
| [`ghost-cursor-windows`](ghost-cursor-windows) | the same idea for Windows 11 (C#): your touchpad keeps its own cursor while a mouse is plugged in |

## Ghost Pointer

A stupid one-day project. Say you have a touchpad and plug in a mouse, and you want to click stuff in two places at once. Compositors only draw one real pointer, so this can't quite do that... but it gets close. The extra cursors are "ghosts": a ghost click, drag or scroll borrows the real pointer for the moment it takes, then teleports it back to where it was.

- **Linux**: `qs -p ghost-cursor/shell.qml` on niri. Needs a udev rule so it can read the touchpad without root; it's in that folder's README.
- **Windows**: grab `ghost-cursor-windows/GhostCursor.exe` and run it, or build it yourself with `build.cmd` (uses the C# compiler that ships with Windows). Needs a Precision Touchpad.

## License

Copyright (C) 2026 D3SPR

Everything here is [GPL-3.0-or-later](LICENSE): you can use, change and share it, as long as anything you distribute built from it is GPL too and comes with its source.
