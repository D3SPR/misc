// Ghost cursor: every pointer device can have a cursor of its own.
// ghost.py watches devices and drives the ghosts; this draws them, asks about
// new mice (Ask.qml), and finds the real pointer when a ghost needs to borrow
// it, by briefly taking input so the compositor tells us where it is.
// Run: qs -p shell.qml
import QtQuick
import Quickshell
import Quickshell.Io
import Quickshell.Wayland

ShellRoot {
    id: root

    readonly property var scr: Quickshell.screens[0]
    property bool probing: false
    property var asks: []            // [{ id, name }], oldest first

    // Darkfield's neutrals, and D3HUD's wallpaper colours when matugen has run
    readonly property color frame: "#0b0c0b"
    readonly property color ink: "#d5d8d2"
    readonly property color inkDim: "#80857c"
    readonly property color inkFaint: "#4a4e47"
    property color accent: ink
    property color accentInk: frame
    property var slots: [ink, ink, ink]      // one colour per ghost

    FileView {
        path: Quickshell.env("HOME") + "/.cache/d3hud/colors.json"
        watchChanges: true
        printErrors: false
        onFileChanged: reload()
        onLoaded: {
            try {
                const c = JSON.parse(text());
                root.accent = c.primary ?? root.ink;
                root.accentInk = c.onPrimary ?? root.frame;
                root.slots = [c.primary ?? root.ink, c.tertiary ?? root.ink, c.green ?? root.ink];
            } catch (e) {}
        }
    }

    ListModel { id: ghosts }         // gid, slot, gx, gy
    function at(gid) {
        for (let i = 0; i < ghosts.count; i++) if (ghosts.get(i).gid === gid) return i;
        return -1;
    }

    Process {
        id: engine
        running: true
        stdinEnabled: true
        command: ["python3", Qt.resolvedUrl("ghost.py").toString().replace("file://", ""),
                  String(root.scr.width), String(root.scr.height)]
        stdout: SplitParser {
            onRead: line => {
                const p = line.split(" ");
                const i = root.at(p[1]);
                switch (p[0]) {
                case "m":
                    if (i >= 0) { ghosts.setProperty(i, "gx", +p[2]); ghosts.setProperty(i, "gy", +p[3]); cursors.itemAt(i)?.wake(); }
                    break;
                case "c":
                    if (i >= 0) cursors.itemAt(i)?.bloom(+p[2]);
                    break;
                case "g+":
                    if (i < 0) ghosts.append({ gid: p[1], slot: +p[2], gx: root.scr.width / 2, gy: root.scr.height / 2 });
                    break;
                case "g-":
                    if (i >= 0) ghosts.remove(i);
                    break;
                case "p":
                    root.probing = true;
                    break;
                case "ask":
                    root.asks = root.asks.filter(a => a.id !== p[1]).concat([{ id: p[1], name: p.slice(2).join(" ") }]);
                    break;
                case "unask":
                    root.asks = root.asks.filter(a => a.id !== p[1]);
                    break;
                }
            }
        }
        stderr: SplitParser { onRead: line => console.info(line) }
        onExited: code => { console.warn("ghost engine exited", code); Qt.quit(); }
    }

    PanelWindow {
        id: overlay
        screen: root.scr
        anchors { top: true; bottom: true; left: true; right: true }
        color: "transparent"
        exclusionMode: ExclusionMode.Ignore
        WlrLayershell.layer: WlrLayer.Overlay
        WlrLayershell.namespace: "ghost-cursor"
        WlrLayershell.keyboardFocus: WlrKeyboardFocus.None
        mask: Region { item: root.probing ? catcher : null }

        // Takes input only while probing; the first enter says where the real pointer is.
        MouseArea {
            id: catcher
            anchors.fill: parent
            hoverEnabled: true
            onEntered: if (root.probing) answer.start()
            onPositionChanged: if (root.probing && !answer.running) answer.start()
        }
        // Drop the input region first and give it a frame to land, so the
        // borrowed click reaches the window under the ghost, not us.
        Timer {
            id: answer
            interval: 40
            property real ax
            property real ay
            onRunningChanged: if (running) { ax = catcher.mouseX; ay = catcher.mouseY; root.probing = false; }
            onTriggered: engine.write("r " + ax + " " + ay + "\n")
        }

        Repeater {
            id: cursors
            model: ghosts
            Ghost {
                required property string gid
                required property int slot
                required property real gx
                required property real gy
                x: gx; y: gy
                fill: root.slots[slot % root.slots.length]
                edge: root.frame
            }
        }
    }

    Ask {
        screen: root.scr
        request: root.asks.length ? root.asks[0] : null
        frame: root.frame; ink: root.ink; inkDim: root.inkDim; inkFaint: root.inkFaint
        accent: root.accent; accentInk: root.accentInk
        onAnswered: (id, verdict) => {
            engine.write(verdict + " " + id + "\n");
            root.asks = root.asks.filter(a => a.id !== id);
        }
    }
}
