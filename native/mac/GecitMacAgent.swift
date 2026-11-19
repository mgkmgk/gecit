import Foundation
import CoreGraphics
import ApplicationServices
import Carbon

// Geçit Native macOS Input Engine
// Derleme: swiftc -O native/mac/GecitMacAgent.swift -o native/mac/GecitMacAgent

func emit(_ line: String) {
    print(line)
    fflush(stdout)
}

let trusted = AXIsProcessTrusted()
emit("PERM|\(trusted ? 1 : 0)")

func getMainScreenBounds() -> CGRect {
    return CGDisplayBounds(CGMainDisplayID())
}

var screen = getMainScreenBounds()
var cx: Double = Double(screen.width) / 2.0
var cy: Double = Double(screen.height) / 2.0
var returnEdge: String = "left"
var active: Bool = false
var leftDown: Bool = false
var rightDown: Bool = false
var middleDown: Bool = false

// Double/triple-click tracking
var lastClickTime: TimeInterval = 0
var lastClickPos: CGPoint = .zero
var clickCount: Int64 = 1

// Active modifier flags
var modFlags: CGEventFlags = []

func updateModifierFlag(keyCode: UInt16, down: Bool) {
    let flag: CGEventFlags
    switch keyCode {
    case 55, 54: flag = .maskCommand       // Left/Right Command
    case 59, 62: flag = .maskControl       // Left/Right Control
    case 58, 61: flag = .maskAlternate     // Left/Right Option/Alt
    case 56, 60: flag = .maskShift         // Left/Right Shift
    case 57:     flag = .maskAlphaShift    // Caps Lock
    default: return
    }
    if down {
        modFlags.insert(flag)
    } else {
        modFlags.remove(flag)
    }
}

func postMouseMove(x: Double, y: Double) {
    let pt = CGPoint(x: x, y: y)
    let type: CGEventType
    let button: CGMouseButton
    if leftDown {
        type = .leftMouseDragged
        button = .left
    } else if rightDown {
        type = .rightMouseDragged
        button = .right
    } else if middleDown {
        type = .otherMouseDragged
        button = .center
    } else {
        type = .mouseMoved
        button = .left
    }

    if let ev = CGEvent(mouseEventSource: nil, mouseType: type, mouseCursorPosition: pt, mouseButton: button) {
        ev.flags = modFlags
        ev.post(tap: .cghidEventTap)
    }
    CGWarpMouseCursorPosition(pt)
}

func postMouseButton(buttonName: String, down: Bool) {
    let pt = CGPoint(x: cx, y: cy)
    let type: CGEventType
    let button: CGMouseButton

    switch buttonName {
    case "left":
        leftDown = down
        type = down ? .leftMouseDown : .leftMouseUp
        button = .left
    case "right":
        rightDown = down
        type = down ? .rightMouseDown : .rightMouseUp
        button = .right
    case "middle":
        middleDown = down
        type = down ? .otherMouseDown : .otherMouseUp
        button = .center
    default:
        return
    }

    if down && buttonName == "left" {
        let now = Date().timeIntervalSince1970
        let dist = hypot(pt.x - lastClickPos.x, pt.y - lastClickPos.y)
        if now - lastClickTime < 0.45 && dist < 8.0 {
            clickCount = min(clickCount + 1, 3)
        } else {
            clickCount = 1
        }
        lastClickTime = now
        lastClickPos = pt
    }

    if let ev = CGEvent(mouseEventSource: nil, mouseType: type, mouseCursorPosition: pt, mouseButton: button) {
        if buttonName == "left" {
            ev.setIntegerValueField(.mouseEventClickState, value: clickCount)
        }
        ev.flags = modFlags
        ev.post(tap: .cghidEventTap)
    }
}

func postScroll(dx: Int32, dy: Int32) {
    // Windows WHEEL_DELTA is 120 per notch; scale nicely for macOS lines
    let lineY: Int32 = dy != 0 ? (dy / 40) : 0
    let lineX: Int32 = dx != 0 ? (-dx / 40) : 0
    if let ev = CGEvent(scrollWheelEvent2Source: nil, units: .line, wheelCount: 2, wheel1: lineY, wheel2: lineX, wheel3: 0) {
        ev.flags = modFlags
        ev.post(tap: .cghidEventTap)
    }
}

// text: Windows klavye düzeninin bu tuş için ürettiği karakter(ler) (UTF-16).
// Verilmişse olay, Mac'in klavye düzeni ne olursa olsun tam olarak bu karakteri yazar.
func postKey(keyCode: UInt16, down: Bool, text: [UniChar]) {
    updateModifierFlag(keyCode: keyCode, down: down)
    if let ev = CGEvent(keyboardEventSource: nil, virtualKey: CGKeyCode(keyCode), keyDown: down) {
        ev.flags = modFlags
        if !text.isEmpty {
            ev.keyboardSetUnicodeString(stringLength: text.count, unicodeString: text)
        }
        ev.post(tap: .cghidEventTap)
    }
}

emit("READY|\(Int(screen.width))|\(Int(screen.height))")

// Fiziksel klavye tipi (ISO/ANSI): 1'in solundaki tuş ile Sol Shift yanındaki tuşun kodları buna göre değişir
let isISOKeyboard = Int(KBGetLayoutType(Int16(LMGetKbdType()))) == Int(kKeyboardISO)
emit("KBTYPE|\(isISOKeyboard ? "iso" : "ansi")")

while let line = readLine() {
    let trimmed = line.trimmingCharacters(in: .whitespacesAndNewlines)
    if trimmed.isEmpty { continue }
    let parts = trimmed.split(separator: "|", omittingEmptySubsequences: false).map(String.init)
    let cmd = parts[0]

    if cmd == "ENTER" && parts.count >= 3 {
        screen = getMainScreenBounds()
        let entryEdge = parts[1] // "left", "right", "top", "bottom"
        let ratio = max(0.02, min(0.98, Double(parts[2]) ?? 0.5))
        returnEdge = entryEdge
        active = true
        modFlags = []

        switch entryEdge {
        case "left":
            cx = Double(screen.minX) + 4.0
            cy = Double(screen.minY) + Double(screen.height) * ratio
        case "right":
            cx = Double(screen.maxX) - 5.0
            cy = Double(screen.minY) + Double(screen.height) * ratio
        case "top":
            cx = Double(screen.minX) + Double(screen.width) * ratio
            cy = Double(screen.minY) + 4.0
        case "bottom":
            cx = Double(screen.minX) + Double(screen.width) * ratio
            cy = Double(screen.maxY) - 5.0
        default:
            cx = Double(screen.midX)
            cy = Double(screen.midY)
        }
        postMouseMove(x: cx, y: cy)
    }
    else if cmd == "MM" && parts.count >= 3 {
        if !active { continue }
        let dx = Double(parts[1]) ?? 0
        let dy = Double(parts[2]) ?? 0
        cx += dx
        cy += dy

        // Check return edge crossing (only when not dragging)
        if !leftDown && !rightDown {
            if returnEdge == "left" && cx < Double(screen.minX) {
                active = false
                let ratio = (cy - Double(screen.minY)) / max(1.0, Double(screen.height))
                emit(String(format: "RETURN|left|%.4f", max(0.0, min(1.0, ratio))))
                continue
            } else if returnEdge == "right" && cx > Double(screen.maxX) - 1.0 {
                active = false
                let ratio = (cy - Double(screen.minY)) / max(1.0, Double(screen.height))
                emit(String(format: "RETURN|right|%.4f", max(0.0, min(1.0, ratio))))
                continue
            } else if returnEdge == "top" && cy < Double(screen.minY) {
                active = false
                let ratio = (cx - Double(screen.minX)) / max(1.0, Double(screen.width))
                emit(String(format: "RETURN|top|%.4f", max(0.0, min(1.0, ratio))))
                continue
            } else if returnEdge == "bottom" && cy > Double(screen.maxY) - 1.0 {
                active = false
                let ratio = (cx - Double(screen.minX)) / max(1.0, Double(screen.width))
                emit(String(format: "RETURN|bottom|%.4f", max(0.0, min(1.0, ratio))))
                continue
            }
        }

        cx = max(Double(screen.minX), min(Double(screen.maxX) - 1.0, cx))
        cy = max(Double(screen.minY), min(Double(screen.maxY) - 1.0, cy))
        postMouseMove(x: cx, y: cy)
    }
    else if cmd == "MB" && parts.count >= 3 {
        postMouseButton(buttonName: parts[1], down: parts[2] == "1")
    }
    else if cmd == "MW" && parts.count >= 3 {
        let dx = Int32(parts[1]) ?? 0
        let dy = Int32(parts[2]) ?? 0
        postScroll(dx: dx, dy: dy)
    }
    else if cmd == "KB" && parts.count >= 3 {
        if let code = UInt16(parts[1]) {
            // parts[3]: yazılacak karakterler, noktayla ayrılmış UTF-16 hex ("0131.0041")
            var text: [UniChar] = []
            if parts.count >= 4 && !parts[3].isEmpty {
                for hex in parts[3].split(separator: ".") {
                    if let unit = UInt16(hex, radix: 16) { text.append(unit) }
                }
            }
            postKey(keyCode: code, down: parts[2] == "1", text: text)
        }
    }
    else if cmd == "LEAVE" {
        active = false
        modFlags = []
    }
    else if cmd == "QUIT" {
        break
    }
}
