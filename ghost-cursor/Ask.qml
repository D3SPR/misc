import QtQuick
import QtQuick.Shapes
import Quickshell
import Quickshell.Wayland

// "Logitech G305 · own cursor?  [NO] [YES]" — an island-style pill hanging just
// below D3HUD's island. Mouse only, so it never takes the keyboard from what
// you're typing in. A hairline along the bottom runs out with the time left;
// ignore it and it goes away without remembering anything (asks again next plug).
PanelWindow {
    id: win

    property var request: null       // { id, name }
    property var cur: null           // what's on screen (kept while animating out)
    property color frame; property color ink; property color inkDim; property color inkFaint
    property color accent; property color accentInk
    readonly property int timeout: 20000
    signal answered(string id, string verdict)

    onRequestChanged: if (request) { cur = request; clock.restart(); drain.restart(); }
    readonly property bool shown: request !== null

    visible: shown || card.opacity > 0.01
    anchors.top: true
    margins.top: 54
    implicitWidth: card.width + 40
    implicitHeight: card.height + 40
    color: "transparent"
    exclusionMode: ExclusionMode.Ignore
    WlrLayershell.layer: WlrLayer.Overlay
    WlrLayershell.namespace: "ghost-cursor-ask"
    WlrLayershell.keyboardFocus: WlrKeyboardFocus.None
    mask: Region { item: card }

    function reply(verdict) {
        if (!win.request) return;
        clock.stop();
        drain.stop();
        win.answered(win.request.id, verdict);
    }

    Timer { id: clock; interval: win.timeout; onTriggered: win.reply("skip") }

    Rectangle {
        id: card
        x: (win.width - width) / 2
        y: win.shown ? 0 : -16
        width: row.implicitWidth + 28
        height: 40
        radius: height / 2
        color: win.frame
        border.width: 1
        border.color: win.inkFaint
        opacity: win.shown ? 1 : 0
        scale: win.shown ? 1 : 0.92
        Behavior on y { NumberAnimation { duration: 460; easing.type: Easing.OutBack; easing.overshoot: 1.15 } }
        Behavior on scale { NumberAnimation { duration: 460; easing.type: Easing.OutBack; easing.overshoot: 1.15 } }
        Behavior on opacity { NumberAnimation { duration: 160 } }
        Behavior on width { NumberAnimation { duration: 300; easing.type: Easing.OutCubic } }

        Row {
            id: row
            anchors.centerIn: parent
            spacing: 10

            // two little arrows: the one you have, and one more
            Item {
                width: 16; height: 15
                anchors.verticalCenter: parent.verticalCenter
                Arrow { x: 0; y: 0; fill: win.inkDim; edge: win.frame }
                Arrow { x: 6; y: 3; fill: win.accent; edge: win.frame }
            }
            Text {
                anchors.verticalCenter: parent.verticalCenter
                text: win.cur ? win.cur.name : ""
                color: win.ink
                font.family: "JetBrains Mono"; font.pixelSize: 13
                elide: Text.ElideRight
                width: Math.min(implicitWidth, 240)
            }
            Text {
                anchors.verticalCenter: parent.verticalCenter
                text: "· own cursor?"
                color: win.inkDim
                font.family: "JetBrains Mono"; font.pixelSize: 13
            }
            Item { width: 2; height: 1 }
            Choice { text: "no"; onPicked: win.reply("no") }
            Choice { text: "yes"; on: true; onPicked: win.reply("yes") }
        }

        // time left
        Rectangle {
            height: 1.5
            radius: 1
            color: win.accent
            opacity: 0.55
            anchors.bottom: parent.bottom
            anchors.bottomMargin: 3
            x: parent.radius
            NumberAnimation on width {
                id: drain
                running: false
                from: card.width - 2 * card.radius; to: 0
                duration: win.timeout
            }
        }
    }

    component Arrow: Shape {
        property color fill
        property color edge
        scale: 0.62
        transformOrigin: Item.TopLeft
        preferredRendererType: Shape.CurveRenderer
        ShapePath {
            fillColor: fill; strokeColor: edge; strokeWidth: 1.6
            joinStyle: ShapePath.RoundJoin
            startX: 0; startY: 0
            PathLine { x: 0; y: 18 }
            PathLine { x: 4.6; y: 13.8 }
            PathLine { x: 7.6; y: 20.6 }
            PathLine { x: 10.6; y: 19.3 }
            PathLine { x: 7.7; y: 12.7 }
            PathLine { x: 13.6; y: 12.7 }
            PathLine { x: 0; y: 0 }
        }
    }

    // Darkfield's Tag, made pressable: inverted accent block when on, outline when off
    component Choice: Rectangle {
        id: tag
        property string text
        property bool on: false
        signal picked()
        anchors.verticalCenter: parent.verticalCenter
        implicitWidth: label.implicitWidth + 14
        implicitHeight: 18
        color: on ? (hover.containsMouse ? Qt.lighter(win.accent, 1.12) : win.accent) : "transparent"
        border.width: on ? 0 : 1
        border.color: hover.containsMouse ? win.accent : win.inkFaint
        Behavior on color { ColorAnimation { duration: 120 } }
        Behavior on border.color { ColorAnimation { duration: 120 } }
        Text {
            id: label
            anchors.centerIn: parent
            text: tag.text
            color: tag.on ? win.accentInk : (hover.containsMouse ? win.ink : win.inkDim)
            font.family: "JetBrains Mono"; font.pixelSize: 11; font.weight: Font.Bold
            font.letterSpacing: 2; font.capitalization: Font.AllUppercase
        }
        MouseArea {
            id: hover
            anchors.fill: parent
            hoverEnabled: true
            cursorShape: Qt.PointingHandCursor
            onClicked: tag.picked()
        }
    }
}
