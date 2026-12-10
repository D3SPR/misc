# ghost cursor

Every pointer device can have a cursor of its own, on niri.

```
qs -p shell.qml
```

Plug in a mouse and a pill asks **own cursor?** The answer is remembered per device.

| plugged in | cursors |
|---|---|
| no mouse said yes | one; niri runs everything as usual (the touchpad switches off for the mouse, as configured) |
| a mouse said yes | that mouse drives the real cursor; the touchpad gets a ghost and keeps working |
| more yes-mice | the first keeps the real cursor, each of the others gets a ghost too |

Unplug the mouse and the touchpad goes straight back to niri, so it can't get stuck.

A ghost clicks, drags and scrolls by borrowing the real pointer through niri's
`wlr-virtual-pointer`: it moves the real pointer onto the ghost, does the click and moves it back.
Touchpad ghosts do tap-to-click (1/2/3 fingers), physical clicks, and natural two-finger scrolling.

- `ghost.py`: the engine. Watches hotplug, grabs ghost devices, and runs a tiny Wayland client in plain Python. Speed settings are at the top.
- `shell.qml`, `Ghost.qml`, `Ask.qml`: the Quickshell overlay, the ghosts, and the ask popup. Colours come from D3HUD's `colors.json` (`~/.cache/d3hud`).
- Answers live in `~/.local/state/ghost-cursor/answers.json`. Delete a line to be asked again.

## Access

The engine reads devices directly, without root. It needs this udev rule
(`/etc/udev/rules.d/70-touchpad-uaccess.rules`):

```
SUBSYSTEM=="input", KERNEL=="event*", ENV{ID_INPUT_TOUCHPAD}=="1", TAG+="uaccess"
SUBSYSTEM=="input", KERNEL=="event*", ENV{ID_INPUT_MOUSE}=="1", ENV{ID_BUS}=="usb|bluetooth", TAG+="uaccess"
```

The first line is enough for the usual setup (mouse plus touchpad ghost). The second only matters
when a second mouse wants a ghost of its own.
