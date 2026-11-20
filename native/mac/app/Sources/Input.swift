// Geçit — macOS girdi motoru (eski native/mac/GecitMacAgent.swift davranışı aynen)
// Ayrı süreç ve stdin protokolü yerine doğrudan çağrılır.

import Foundation
import CoreGraphics
import ApplicationServices
import Carbon
import IOKit.pwr_mgt

final class InputEngine {
    /// İmleç giriş kenarından geri çıktı: (kenar, oran)
    var onReturn: ((String, Double) -> Void)?

    private(set) var active = false
    private var screen = CGDisplayBounds(CGMainDisplayID())
    private var cx: Double = 0
    private var cy: Double = 0
    private var returnEdge = "left"
    private var leftDown = false
    private var rightDown = false
    private var middleDown = false
    private var lastClickTime: TimeInterval = 0
    private var lastClickPos = CGPoint.zero
    private var clickCount: Int64 = 1
    private var modFlags: CGEventFlags = []
    private var activityID: IOPMAssertionID = 0
    private var lastActivity: TimeInterval = 0

    /// macOS yapay (CGEvent) girdiyi kullanıcı etkinliği saymaz: uykudaki ekran uyanmaz, boşta sayacı
    /// sıfırlanmaz. Girdi geldikçe etkinliği kendimiz bildiririz (`caffeinate -u` ile aynı düzenek).
    /// Sık çağrılır; IOKit'e en çok 2 saniyede bir gidilir. `force`: karşıdan giriş anı, hemen bildir.
    private func noteActivity(force: Bool = false) {
        let now = ProcessInfo.processInfo.systemUptime
        if !force && now - lastActivity < 2 { return }
        lastActivity = now
        IOPMAssertionDeclareUserActivity("Geçit: uzaktan fare/klavye" as CFString, kIOPMUserActiveLocal, &activityID)
    }

    static var accessibilityGranted: Bool { AXIsProcessTrusted() }

    static func requestAccessibility() {
        let opts = [kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true] as CFDictionary
        _ = AXIsProcessTrustedWithOptions(opts)
    }

    /// Ana ekran boyutu (punto)
    static func mainScreenSize() -> (w: Int, h: Int) {
        let b = CGDisplayBounds(CGMainDisplayID())
        return (Int(b.width), Int(b.height))
    }

    /// Fiziksel klavye tipi: 1'in solundaki tuş ile Sol Shift yanındaki tuşun kodları buna göre değişir
    static func keyboardType() -> String {
        Int(KBGetLayoutType(Int16(LMGetKbdType()))) == Int(kKeyboardISO) ? "iso" : "ansi"
    }

    // MARK: - Komutlar

    func enter(edge: String, ratio rawRatio: Double) {
        screen = CGDisplayBounds(CGMainDisplayID())
        let ratio = max(0.02, min(0.98, rawRatio))
        returnEdge = edge
        active = true
        modFlags = []
        noteActivity(force: true)
        switch edge {
        case "left":
            cx = Double(screen.minX) + 4
            cy = Double(screen.minY) + Double(screen.height) * ratio
        case "right":
            cx = Double(screen.maxX) - 5
            cy = Double(screen.minY) + Double(screen.height) * ratio
        case "top":
            cx = Double(screen.minX) + Double(screen.width) * ratio
            cy = Double(screen.minY) + 4
        case "bottom":
            cx = Double(screen.minX) + Double(screen.width) * ratio
            cy = Double(screen.maxY) - 5
        default:
            cx = Double(screen.midX)
            cy = Double(screen.midY)
        }
        postMouseMove(x: cx, y: cy)
    }

    /// Şu anki imleç konumunun giriş kenarı boyunca oranı (çıkışta return için)
    func currentReturn() -> (edge: String, ratio: Double)? {
        guard active else { return nil }
        let vertical = returnEdge == "left" || returnEdge == "right"
        let r = vertical ? (cy - Double(screen.minY)) / max(1, Double(screen.height))
                         : (cx - Double(screen.minX)) / max(1, Double(screen.width))
        return (returnEdge, max(0, min(1, r)))
    }

    func leave() {
        active = false
        releaseAll()
    }

    /// Bağlantı kopunca basılı kalan tuş/düğme olmasın
    func releaseAll() {
        if leftDown { mouseButton("left", down: false) }
        if rightDown { mouseButton("right", down: false) }
        if middleDown { mouseButton("middle", down: false) }
        for code: UInt16 in [55, 54, 59, 62, 58, 61, 56, 60] where modIsDown(code) {
            key(code: code, down: false, text: [])
        }
        modFlags = []
        active = false
    }

    private func modIsDown(_ code: UInt16) -> Bool {
        switch code {
        case 55, 54: return modFlags.contains(.maskCommand)
        case 59, 62: return modFlags.contains(.maskControl)
        case 58, 61: return modFlags.contains(.maskAlternate)
        case 56, 60: return modFlags.contains(.maskShift)
        default: return false
        }
    }

    func mouseMove(dx: Int, dy: Int) {
        if !active { return }
        noteActivity()
        cx += Double(dx)
        cy += Double(dy)

        if !leftDown && !rightDown {
            let w = max(1.0, Double(screen.width)), h = max(1.0, Double(screen.height))
            var crossed = false
            var ratio = 0.5
            if returnEdge == "left" && cx < Double(screen.minX) {
                crossed = true; ratio = (cy - Double(screen.minY)) / h
            } else if returnEdge == "right" && cx > Double(screen.maxX) - 1 {
                crossed = true; ratio = (cy - Double(screen.minY)) / h
            } else if returnEdge == "top" && cy < Double(screen.minY) {
                crossed = true; ratio = (cx - Double(screen.minX)) / w
            } else if returnEdge == "bottom" && cy > Double(screen.maxY) - 1 {
                crossed = true; ratio = (cx - Double(screen.minX)) / w
            }
            if crossed {
                active = false
                onReturn?(returnEdge, max(0, min(1, ratio)))
                return
            }
        }

        cx = max(Double(screen.minX), min(Double(screen.maxX) - 1, cx))
        cy = max(Double(screen.minY), min(Double(screen.maxY) - 1, cy))
        postMouseMove(x: cx, y: cy)
    }

    private func postMouseMove(x: Double, y: Double) {
        let pt = CGPoint(x: x, y: y)
        let type: CGEventType
        let button: CGMouseButton
        if leftDown { type = .leftMouseDragged; button = .left }
        else if rightDown { type = .rightMouseDragged; button = .right }
        else if middleDown { type = .otherMouseDragged; button = .center }
        else { type = .mouseMoved; button = .left }
        if let ev = CGEvent(mouseEventSource: nil, mouseType: type, mouseCursorPosition: pt, mouseButton: button) {
            ev.flags = modFlags
            ev.post(tap: .cghidEventTap)
        }
        CGWarpMouseCursorPosition(pt)
    }

    func mouseButton(_ name: String, down: Bool) {
        let pt = CGPoint(x: cx, y: cy)
        let type: CGEventType
        let button: CGMouseButton
        switch name {
        case "left": leftDown = down; type = down ? .leftMouseDown : .leftMouseUp; button = .left
        case "right": rightDown = down; type = down ? .rightMouseDown : .rightMouseUp; button = .right
        case "middle": middleDown = down; type = down ? .otherMouseDown : .otherMouseUp; button = .center
        default: return
        }
        if down { noteActivity() }
        if down && name == "left" {
            let now = Date().timeIntervalSince1970
            let dist = hypot(pt.x - lastClickPos.x, pt.y - lastClickPos.y)
            clickCount = (now - lastClickTime < 0.45 && dist < 8) ? min(clickCount + 1, 3) : 1
            lastClickTime = now
            lastClickPos = pt
        }
        if let ev = CGEvent(mouseEventSource: nil, mouseType: type, mouseCursorPosition: pt, mouseButton: button) {
            if name == "left" { ev.setIntegerValueField(.mouseEventClickState, value: clickCount) }
            ev.flags = modFlags
            ev.post(tap: .cghidEventTap)
        }
    }

    /// Windows WHEEL_DELTA çentik başına 120; macOS satır birimine ölçeklenir
    func wheel(dx: Int, dy: Int) {
        noteActivity()
        let lineY = Int32(dy != 0 ? dy / 40 : 0)
        let lineX = Int32(dx != 0 ? -dx / 40 : 0)
        if let ev = CGEvent(scrollWheelEvent2Source: nil, units: .line, wheelCount: 2, wheel1: lineY, wheel2: lineX, wheel3: 0) {
            ev.flags = modFlags
            ev.post(tap: .cghidEventTap)
        }
    }

    /// text: Windows klavye düzeninin bu tuş için ürettiği karakter(ler); verilmişse aynen yazılır
    func key(code: UInt16, down: Bool, text: [UniChar]) {
        updateModifier(code, down)
        if down { noteActivity() }
        if let ev = CGEvent(keyboardEventSource: nil, virtualKey: CGKeyCode(code), keyDown: down) {
            ev.flags = modFlags
            if !text.isEmpty { ev.keyboardSetUnicodeString(stringLength: text.count, unicodeString: text) }
            ev.post(tap: .cghidEventTap)
        }
    }

    private func updateModifier(_ code: UInt16, _ down: Bool) {
        let flag: CGEventFlags
        switch code {
        case 55, 54: flag = .maskCommand
        case 59, 62: flag = .maskControl
        case 58, 61: flag = .maskAlternate
        case 56, 60: flag = .maskShift
        case 57: flag = .maskAlphaShift
        default: return
        }
        if down { modFlags.insert(flag) } else { modFlags.remove(flag) }
    }
}
