# Ghost Cursor for Windows

Your touchpad gets its own cursor while a mouse is plugged in, so you can use both at once.
Needs Windows 11 and a laptop with a Precision Touchpad (most laptops from the last few years).

## Install

1. Double-click `GhostCursor.exe`.
2. Windows may say **"Windows protected your PC"**, because the app isn't from a known
   publisher. Click **More info**, then **Run anyway**.
3. Click **Install**. No admin needed; it installs just for you.

Ghost Cursor opens its window and from then on waits in the tray (the two arrows near the
clock). It starts with Windows by itself.

## Use

Plug in a mouse and a card at the top of the screen asks **Give the touchpad its own
cursor?** Click **Yes**, and while that mouse is plugged in:

- the mouse moves your normal cursor,
- the touchpad moves a second, coloured cursor of its own.

Tap to click, tap twice to double-click, tap and then touch again to drag, two fingers to
right-click or scroll. Unplug the mouse and the touchpad goes back to the normal cursor.

Click the tray icon (or find **Ghost Cursor** in Start) to open its window:

- **Touchpad cursor**: switch the whole thing off and on.
- **Mice**: turn each mouse on or off, whenever you like.
- **Start with Windows**: on by default.

## Uninstall

Open Ghost Cursor and click **Uninstall**, or use Settings → Apps → Installed apps →
Ghost Cursor → Uninstall. Either way the touchpad goes back to normal, and the app and its
settings are removed.

---

## For the curious

**How it switches.** While a mouse that said yes is plugged in, the app turns off Windows'
"Leave touchpad on when a mouse is connected" setting, so Windows stops the touchpad moving
the real cursor, and the app reads the touchpad's raw finger reports instead. A ghost clicks,
drags and scrolls by borrowing the real pointer: one `SendInput` batch moves it to the ghost,
clicks, and moves it back. When the mouse goes, or the app quits, the setting goes back to
what it was; after a crash, the next start puts it back. Windows does the switching itself,
so the touchpad can't get stuck. To fix it by hand anyway: Settings → Bluetooth & devices →
Touchpad.

**Where things go.** The app installs to `%LOCALAPPDATA%\Programs\GhostCursor`, and keeps its
settings in `%LOCALAPPDATA%\GhostCursor`: `answers.txt` holds one line per mouse, and
`log.txt` says what it saw this run (look for `touchpad reports are arriving` if the ghost
won't move). Installing adds a Start menu shortcut, an entry in Settings → Apps, and a
start-with-Windows entry. Uninstalling removes all of them.

**Building.** `build.cmd` compiles `GhostCursor.cs` (touchpad, gestures, ghost), `App.cs`
(engine, install, startup) and `Ui.cs` (the windows) with the C# compiler that ships with
Windows. The included `GhostCursor.exe` is the same source, built on Linux. Speed settings
are in `Feel` at the top of `GhostCursor.cs`.

**Limits.** Only the touchpad gets a ghost: Windows merges all mice into one cursor, so
extra mice share the real one.
