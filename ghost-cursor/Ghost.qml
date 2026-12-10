import QtQuick
import QtQuick.Shapes

// One ghost: an arrow in its colour with a frame-black edge. Rings bloom from
// the tip on a click (two for a right click, three for middle); it fades back
// after a while untouched and comes forward again on movement.
Item {
    id: g

    property color fill
    property color edge
    property bool idle: false

    function wake() { idle = false; rest.restart(); }
    function bloom(n) { wake(); for (let i = 0; i < rings.count; i++) rings.itemAt(i).go(i < n); }

    opacity: idle ? 0.35 : 1
    Behavior on opacity { NumberAnimation { duration: g.idle ? 900 : 120; easing.type: Easing.OutCubic } }
    Timer { id: rest; interval: 4000; running: true; onTriggered: g.idle = true }

    // fade in when it appears
    scale: 0.4
    Component.onCompleted: scale = 1
    Behavior on scale { NumberAnimation { duration: 260; easing.type: Easing.OutBack; easing.overshoot: 2 } }
    transformOrigin: Item.TopLeft

    Repeater {
        id: rings
        model: 3
        Rectangle {
            id: ring
            required property int index
            property real r: 0
            function go(on) { if (on) bloom.restart(); }
            width: 2 * r; height: 2 * r; radius: r
            x: -r; y: -r
            color: "transparent"
            border.color: g.fill
            border.width: 1.5
            opacity: 0
            SequentialAnimation {
                id: bloom
                PauseAnimation { duration: ring.index * 90 }
                ParallelAnimation {
                    NumberAnimation { target: ring; property: "r"; from: 2; to: 18; duration: 380; easing.type: Easing.OutCubic }
                    NumberAnimation { target: ring; property: "opacity"; from: 0.9; to: 0; duration: 380; easing.type: Easing.InQuad }
                }
            }
        }
    }

    Shape {
        preferredRendererType: Shape.CurveRenderer
        ShapePath {
            fillColor: g.fill
            strokeColor: g.edge
            strokeWidth: 1.4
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
}
