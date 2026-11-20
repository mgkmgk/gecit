// Geçit — ana pencere. Windows uygulamasıyla (native/win/app/MainForm.cs) aynı tasarım:
// koyu tema, sabit 1040×640, solda ekran yerleşimi, sağda Bağlantı / Ayarlar sekmeleri.
// Tüm arayüz tek yüzeye elle çizilir; yalnız IP ve PIN alanları gerçek metin kutusudur.

import AppKit

// MARK: - Tema (MainForm.cs renkleri)

private func rgb(_ r: Int, _ g: Int, _ b: Int, _ a: Int = 255) -> NSColor {
    NSColor(srgbRed: CGFloat(r) / 255, green: CGFloat(g) / 255, blue: CGFloat(b) / 255, alpha: CGFloat(a) / 255)
}

private enum T {
    static let bg = rgb(9, 13, 20)
    static let header = rgb(15, 22, 34)
    static let surface = rgb(17, 24, 39)
    static let surface2 = rgb(22, 31, 48)
    static let canvas = rgb(11, 16, 27)
    static let border = rgb(148, 163, 184, 36)
    static let borderStrong = rgb(148, 163, 184, 64)
    static let text = rgb(241, 245, 249)
    static let muted = rgb(148, 163, 184)
    static let accent = rgb(16, 185, 129)
    static let accent2 = rgb(6, 182, 212)
    static let warn = rgb(245, 158, 11)
    static let danger = rgb(239, 68, 68)
    static let green = rgb(110, 231, 183)
    static let cyan = rgb(103, 232, 249)
    static let yellow = rgb(253, 230, 138)
    static let red = rgb(252, 165, 165)
    static let off = rgb(51, 65, 85)

    static func a(_ c: NSColor, _ alpha: Int) -> NSColor { c.withAlphaComponent(CGFloat(alpha) / 255) }

    static let brand = NSFont.systemFont(ofSize: 15, weight: .bold)
    static let title = NSFont.systemFont(ofSize: 14, weight: .semibold)
    static let body = NSFont.systemFont(ofSize: 12.5)
    static let bold = NSFont.systemFont(ofSize: 12.5, weight: .semibold)
    static let small = NSFont.systemFont(ofSize: 11.5)
    static let tiny = NSFont.systemFont(ofSize: 10.5)
    static let badge = NSFont.systemFont(ofSize: 9, weight: .bold)
    static let mono = NSFont.monospacedSystemFont(ofSize: 12, weight: .bold)
    static let pin = NSFont.monospacedSystemFont(ofSize: 15, weight: .bold)
    static let card = NSFont.systemFont(ofSize: 11, weight: .bold)
    static let big = NSFont.systemFont(ofSize: 19, weight: .bold)
}

private let W: CGFloat = 1040, H: CGFloat = 640

// MARK: - Metin kutusu (koyu, çerçevesiz; zemini görünüm çizer)

private final class DarkField: NSTextField {
    init(placeholder: String, font: NSFont) {
        super.init(frame: .zero)
        isBordered = false
        isBezeled = false
        drawsBackground = false
        focusRingType = .none
        textColor = T.text
        self.font = font
        usesSingleLineMode = true
        cell?.isScrollable = true
        cell?.wraps = false
        placeholderAttributedString = NSAttributedString(string: placeholder,
                                                         attributes: [.foregroundColor: T.a(T.muted, 160), .font: font])
    }
    required init?(coder: NSCoder) { fatalError() }
}

// MARK: - Çizim yüzeyi

final class GecitView: NSView {
    private struct Hit { let rect: NSRect; let action: () -> Void }

    private let ctl: Controller
    private var hits: [Hit] = []
    private var pressed: Int?
    private var tab = ProcessInfo.processInfo.environment["GECIT_UI_TAB"] == "1" ? 1 : 0 // 0 = Bağlantı, 1 = Ayarlar
    fileprivate let ipField = DarkField(placeholder: "192.168.1.20", font: T.mono)
    fileprivate let pinField = DarkField(placeholder: "000 000", font: T.pin)
    private var ipBox = NSRect.zero, pinBox = NSRect.zero

    /// Kurulum katmanı: Erişilebilirlik izni verilene kadar (ya da "şimdilik geç" denene kadar)
    var setupSkipped = false
    private var setupAsked = false
    /// GECIT_UI_SETUP=1 yalnız görsel sınama içindir (izin varken de katmanı gösterir)
    private let forceSetup = ProcessInfo.processInfo.environment["GECIT_UI_SETUP"] == "1"
    var setupVisible: Bool { (forceSetup || !InputEngine.accessibilityGranted) && !setupSkipped }

    var onConnect: (() -> Void)?
    var onShowLog: (() -> Void)?

    init(controller: Controller) {
        ctl = controller
        super.init(frame: NSRect(x: 0, y: 0, width: W, height: H))
        for f in [ipField, pinField] { addSubview(f) }
        ipField.target = self
        ipField.action = #selector(fieldEnter)
        pinField.target = self
        pinField.action = #selector(fieldEnter)
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.mouseMoved, .activeInKeyWindow, .inVisibleRect],
                                       owner: self, userInfo: nil))
    }
    required init?(coder: NSCoder) { fatalError() }

    override var isFlipped: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    @objc private func fieldEnter() { onConnect?() }

    // MARK: Çizim yardımcıları

    private func fill(_ r: NSRect, _ radius: CGFloat, _ c: NSColor, border: NSColor? = nil, width: CGFloat = 1) {
        let p = NSBezierPath(roundedRect: r, xRadius: min(radius, r.width / 2, r.height / 2),
                             yRadius: min(radius, r.width / 2, r.height / 2))
        c.setFill()
        p.fill()
        if let b = border {
            b.setStroke()
            p.lineWidth = width
            p.stroke()
        }
    }

    private func label(_ s: String, _ f: NSFont, _ c: NSColor, _ x: CGFloat, _ y: CGFloat) {
        (s as NSString).draw(at: NSPoint(x: x, y: y), withAttributes: [.font: f, .foregroundColor: c])
    }

    /// Dikdörtgen içine metin; tek satırda dikey ortalı, wrap ise üstten akar
    private func text(_ s: String, _ f: NSFont, _ c: NSColor, _ r: NSRect,
                      align: NSTextAlignment = .left, wrap: Bool = false) {
        let p = NSMutableParagraphStyle()
        p.alignment = align
        p.lineBreakMode = wrap ? .byWordWrapping : .byTruncatingTail
        let attrs: [NSAttributedString.Key: Any] = [.font: f, .foregroundColor: c, .paragraphStyle: p]
        if wrap {
            (s as NSString).draw(with: r, options: [.usesLineFragmentOrigin, .truncatesLastVisibleLine], attributes: attrs)
        } else {
            let lh = ceil(f.ascender - f.descender + f.leading)
            (s as NSString).draw(in: NSRect(x: r.minX, y: r.midY - lh / 2, width: r.width, height: lh), withAttributes: attrs)
        }
    }

    private func measure(_ s: String, _ f: NSFont) -> CGFloat {
        ceil((s as NSString).size(withAttributes: [.font: f]).width)
    }

    private func hit(_ r: NSRect, _ action: @escaping () -> Void) { hits.append(Hit(rect: r, action: action)) }

    private func button(_ r: NSRect, _ title: String, _ f: NSFont, fill c: NSColor, border b: NSColor, text t: NSColor,
                        _ action: @escaping () -> Void) {
        fill(r, 7, c, border: b)
        text(title, f, t, r, align: .center)
        hit(r, action)
    }

    private func accentButton(_ r: NSRect, _ title: String, _ action: @escaping () -> Void) {
        button(r, title, T.bold, fill: T.a(T.accent, 36), border: T.a(T.accent, 115), text: T.green, action)
    }

    private func toggle(_ x: CGFloat, _ y: CGFloat, on: Bool, area: NSRect, _ action: @escaping () -> Void) {
        let r = NSRect(x: x, y: y, width: 34, height: 18)
        fill(r, 9, on ? T.accent : T.off)
        NSColor.white.setFill()
        NSBezierPath(ovalIn: NSRect(x: on ? r.maxX - 16 : r.minX + 2, y: r.minY + 2, width: 14, height: 14)).fill()
        hit(area, action)
    }

    /// Sağdan sola hap; yeni sağ kenarı döndürür
    @discardableResult
    private func pill(_ right: CGFloat, _ y: CGFloat, _ s: String, _ f: NSFont, fill c: NSColor, border b: NSColor,
                      text t: NSColor, dot: NSColor? = nil, action: (() -> Void)? = nil) -> CGFloat {
        let w = measure(s, f) + 22 + (dot != nil ? 13 : 0)
        let r = NSRect(x: right - w, y: y, width: w, height: 24)
        fill(r, 12, c, border: b)
        var tx = r.minX + 11
        if let d = dot {
            d.setFill()
            NSBezierPath(ovalIn: NSRect(x: tx, y: r.minY + 8.5, width: 7, height: 7)).fill()
            tx += 13
        }
        text(s, f, t, NSRect(x: tx, y: r.minY, width: r.maxX - tx - 8, height: r.height))
        if let a = action { hit(r, a) }
        return r.minX - 8
    }

    private func card(_ r: NSRect, _ title: String) -> CGFloat {
        fill(r, 12, T.surface, border: T.border)
        label(title, T.card, T.muted, r.minX + 14, r.minY + 12)
        return r.minY + 38
    }

    private func logo(_ r: NSRect) {
        NSGradient(starting: T.accent, ending: T.accent2)?.draw(in: NSBezierPath(ovalIn: r), angle: 0)
        let s = r.width / 24
        T.header.setFill()
        NSBezierPath(ovalIn: NSRect(x: r.minX + 5.5 * s, y: r.minY + 5.5 * s, width: 13 * s, height: 13 * s)).fill()
        T.accent.setFill()
        NSBezierPath(ovalIn: NSRect(x: r.minX + 9.5 * s, y: r.minY + 9.5 * s, width: 5 * s, height: 5 * s)).fill()
    }

    // MARK: Ana çizim

    override func draw(_ dirtyRect: NSRect) {
        T.bg.setFill()
        bounds.fill()
        hits.removeAll()

        drawHeader()
        drawStage(NSRect(x: 14, y: 60, width: 698, height: H - 74))
        drawPanel(NSRect(x: 726, y: 60, width: 300, height: H - 74))

        let showFields = tab == 0 && !setupVisible
        ipField.isHidden = !showFields
        pinField.isHidden = !showFields
        if showFields {
            ipField.frame = fieldFrame(in: ipBox, font: T.mono)
            pinField.frame = fieldFrame(in: pinBox, font: T.pin)
        }
        if setupVisible { drawSetup() }
    }

    private func fieldFrame(in box: NSRect, font: NSFont) -> NSRect {
        let h = ceil(font.ascender - font.descender + font.leading) + 2
        return NSRect(x: box.minX + 10, y: box.midY - h / 2, width: box.width - 20, height: h)
    }

    private func drawHeader() {
        T.header.setFill()
        NSRect(x: 0, y: 0, width: W, height: 48).fill()
        T.border.setFill()
        NSRect(x: 0, y: 48, width: W, height: 1).fill()
        logo(NSRect(x: 18, y: 12, width: 24, height: 24))
        label("Geçit", T.brand, T.text, 52, 7)
        label("Tek Fare · Tek Klavye", T.tiny, T.muted, 52, 27)

        var right = W - 16
        if let peer = ctl.peer {
            if let ms = ctl.latencyMs {
                right = pill(right, 12, "\(ms) ms", T.mono, fill: T.a(T.accent2, 26), border: T.a(T.accent2, 77), text: T.cyan)
            }
            right = pill(right, 12, "Şifreli", T.small, fill: T.a(T.accent2, 26), border: T.a(T.accent2, 77),
                         text: T.cyan, dot: T.accent2)
            right = pill(right, 12, "Bağlı · \(peer.name)", T.bold, fill: T.a(T.accent, 31), border: T.a(T.accent, 102),
                         text: T.green, dot: T.accent)
        } else if ctl.connecting {
            right = pill(right, 12, "Bağlanıyor…", T.bold, fill: T.a(T.muted, 26), border: T.border, text: T.yellow, dot: T.warn)
        } else {
            right = pill(right, 12, "Sunucu Bekleniyor", T.bold, fill: T.a(T.muted, 26), border: T.border, text: T.yellow, dot: T.warn)
        }
        if !InputEngine.accessibilityGranted {
            pill(right, 12, "Fare izni yok", T.bold, fill: T.a(T.danger, 36), border: T.a(T.danger, 115), text: T.red,
                 dot: T.danger) { [weak self] in self?.showSetup() }
        }
    }

    // MARK: Sol: ekran yerleşimi (yerleşimi sunucu belirler; burada salt görünür)

    private func drawStage(_ r: NSRect) {
        fill(r, 12, T.surface, border: T.border)
        label("Ekran Yerleşimi", T.title, T.text, r.minX + 16, r.minY + 12)
        label("Yerleşim Windows'taki Geçit penceresinden ayarlanır", T.small, T.muted, r.minX + 16, r.minY + 33)

        let where_ = ctl.remoteActive ? "İmleç bu Mac'te" : (ctl.connected ? "İmleç Windows'ta" : "")
        if !where_.isEmpty {
            pill(r.maxX - 16, r.minY + 17, where_, T.small, fill: T.a(T.accent, 31), border: T.a(T.accent, 102),
                 text: T.green, dot: T.accent)
        }
        T.border.setFill()
        NSRect(x: r.minX, y: r.minY + 58, width: r.width, height: 1).fill()

        let canvas = NSRect(x: r.minX + 1, y: r.minY + 59, width: r.width - 2, height: r.height - 59 - 41)
        T.canvas.setFill()
        canvas.fill()
        T.a(T.muted, 34).setFill()
        var y = canvas.minY + 10
        while y < canvas.maxY {
            var x = canvas.minX + 10
            while x < canvas.maxX { NSRect(x: x, y: y, width: 1.2, height: 1.2).fill(); x += 20 }
            y += 20
        }
        drawMonitors(canvas)
        text("Parlak çizgi geçiş noktasıdır · takılırsan Windows'ta Ctrl + Alt + Esc", T.tiny, T.a(T.muted, 150),
             NSRect(x: canvas.minX, y: canvas.maxY - 24, width: canvas.width, height: 18), align: .center)

        let footY = r.maxY - 40
        T.border.setFill()
        NSRect(x: r.minX, y: footY, width: r.width, height: 1).fill()
        let logW = measure("Günlük", T.tiny) + 24
        let logRect = NSRect(x: r.maxX - 12 - logW, y: footY + 8, width: logW, height: 24)
        button(logRect, "Günlük", T.tiny, fill: rgb(255, 255, 255, 10), border: T.border, text: T.muted) { [weak self] in
            self?.onShowLog?()
        }
        let last = ctl.lastError ?? Log.entries.last?.text ?? ""
        text(last, T.small, ctl.lastError != nil ? T.red : T.muted,
             NSRect(x: r.minX + 14, y: footY, width: logRect.minX - r.minX - 26, height: 40))
    }

    private func drawMonitors(_ canvas: NSRect) {
        let edge = ctl.layoutEdge, offset = CGFloat(ctl.layoutOffset)
        let gap: CGFloat = 8
        let w = canvas.width, h = canvas.height - 24
        let lw0 = CGFloat(ctl.localScreen.w), lh0 = CGFloat(ctl.localScreen.h)
        let rw0 = CGFloat(ctl.remoteScreen.w), rh0 = CGFloat(ctl.remoteScreen.h)
        let s = max(0.01, min(w / (lw0 + 2 * rw0), h / (lh0 + 2 * rh0)) * 0.96)
        let lw = lw0 * s, lh = lh0 * s, rw = rw0 * s, rh = rh0 * s
        let lx = canvas.minX + (w - lw) / 2, ly = canvas.minY + (h - lh) / 2
        var rx: CGFloat, ry: CGFloat
        switch edge {
        case "right": rx = lx + lw + gap; ry = ly + offset * lh
        case "left": rx = lx - rw - gap; ry = ly + offset * lh
        case "bottom": rx = lx + offset * lw; ry = ly + lh + gap
        default: rx = lx + offset * lw; ry = ly - rh - gap
        }
        let local = NSRect(x: lx, y: ly, width: lw, height: lh)
        let remote = NSRect(x: rx, y: ry, width: rw, height: rh)
        let connected = ctl.connected
        let vertical = edge == "left" || edge == "right"

        var seam = NSRect.zero
        if vertical {
            let top = max(local.minY, remote.minY), bottom = min(local.maxY, remote.maxY)
            let x = edge == "right" ? local.maxX + gap / 2 : local.minX - gap / 2
            seam = NSRect(x: x - 2, y: top + 4, width: 4, height: max(0, bottom - top - 8))
        } else {
            let left = max(local.minX, remote.minX), right = min(local.maxX, remote.maxX)
            let y = edge == "bottom" ? local.maxY + gap / 2 : local.minY - gap / 2
            seam = NSRect(x: left + 4, y: y - 2, width: max(0, right - left - 8), height: 4)
        }
        if seam.width > 0 && seam.height > 0 {
            let alpha = connected ? 255 : 90
            if connected { fill(seam.insetBy(dx: -3, dy: -3), 5, T.a(T.accent, 46)) }
            NSGradient(starting: T.a(T.accent, alpha), ending: T.a(T.accent2, alpha))?
                .draw(in: NSBezierPath(roundedRect: seam, xRadius: 2, yRadius: 2), angle: vertical ? 90 : 0)
        }

        let peer = ctl.peer
        monitor(local, os: "MAC", name: ctl.deviceName, role: "Bu Mac", active: ctl.remoteActive, tinted: false)
        monitor(remote, os: peer?.platform == "darwin" ? "MAC" : "WIN", name: peer?.name ?? "Windows",
                role: connected ? "Ana Bilgisayar" : "Bağlantı bekleniyor",
                active: connected && !ctl.remoteActive, tinted: connected)
    }

    private func monitor(_ r: NSRect, os: String, name: String, role: String, active: Bool, tinted: Bool) {
        if active { fill(r.insetBy(dx: -4, dy: -4), 12, T.a(T.accent, 34)) }
        let path = NSBezierPath(roundedRect: r, xRadius: 9, yRadius: 9)
        let top = tinted ? rgb(22, 40, 54) : rgb(26, 36, 54)
        let bottom = tinted ? rgb(15, 27, 41) : rgb(17, 24, 39)
        NSGradient(starting: top, ending: bottom)?.draw(in: path, angle: -60)
        (active ? T.accent : T.borderStrong).setStroke()
        path.lineWidth = 1.5
        path.stroke()

        let bw = measure(os, T.badge) + 10
        let br = NSRect(x: r.minX + 8, y: r.minY + 7, width: bw, height: 15)
        fill(br, 4, rgb(255, 255, 255, 20))
        text(os, T.badge, T.muted, br, align: .center)

        let compact = r.height < 86
        let nameY = compact ? r.midY - 9 : r.midY - (active ? 26 : 17)
        text(name, T.bold, T.text, NSRect(x: r.minX + 8, y: nameY, width: r.width - 16, height: 18), align: .center)
        if compact { return }
        text(role, T.tiny, T.muted, NSRect(x: r.minX + 8, y: nameY + 18, width: r.width - 16, height: 16), align: .center)
        if active {
            let l = "İmleç Burada"
            let w = measure(l, T.badge) + 16
            let b = NSRect(x: r.minX + (r.width - w) / 2, y: nameY + 39, width: w, height: 17)
            fill(b, 8.5, T.a(T.accent, 41))
            text(l, T.badge, T.green, b, align: .center)
        }
    }

    // MARK: Sağ panel

    private func drawPanel(_ r: NSRect) {
        let tabs = NSRect(x: r.minX, y: r.minY, width: r.width, height: 34)
        fill(tabs, 9, T.bg, border: T.border)
        for (i, name) in ["Bağlantı", "Ayarlar"].enumerated() {
            let t = NSRect(x: tabs.minX + 3 + CGFloat(i) * (tabs.width - 6) / 2, y: tabs.minY + 3,
                           width: (tabs.width - 6) / 2, height: tabs.height - 6)
            if tab == i { fill(t, 7, T.surface2) }
            text(name, T.bold, tab == i ? T.text : T.muted, t, align: .center)
            hit(t) { [weak self] in
                guard let self = self else { return }
                self.tab = i
                self.window?.makeFirstResponder(nil)
                self.needsDisplay = true
            }
        }
        if tab == 0 { drawConnection(r.minX, r.minY + 46, r.width, bottom: r.maxY) }
        else { drawSettings(r.minX, r.minY + 46, r.width, bottom: r.maxY) }
    }

    private struct ServerRow {
        let id: String, name: String, platform: String, ip: String, port: UInt16
        let discovered: Bool, trusted: Bool, connected: Bool
    }

    private func serverRows() -> [ServerRow] {
        var rows: [ServerRow] = []
        var seen = Set<String>()
        for h in ctl.hosts {
            seen.insert(h.id)
            rows.append(ServerRow(id: h.id, name: h.name, platform: h.platform, ip: h.ip, port: h.port, discovered: true,
                                  trusted: ctl.stored.trusted[h.id] != nil, connected: ctl.peer?.id == h.id))
        }
        for t in ctl.trustedList where !seen.contains(t.id) {
            rows.append(ServerRow(id: t.id, name: t.host.name, platform: t.host.platform, ip: t.host.lastIp, port: DATA_PORT,
                                  discovered: false, trusted: true, connected: ctl.peer?.id == t.id))
        }
        func rank(_ r: ServerRow) -> Int { r.connected ? 0 : r.trusted && r.discovered ? 1 : r.discovered ? 2 : 3 }
        return rows.sorted { rank($0) != rank($1) ? rank($0) < rank($1) : $0.name < $1.name }
    }

    private func drawConnection(_ x: CGFloat, _ y: CGFloat, _ w: CGFloat, bottom: CGFloat) {
        // Kart 1: yeni eşleşme (alanlar sabit konumda)
        let err = ctl.lastError
        let h1: CGFloat = 196 + (err != nil ? 38 : 0)
        var cy = card(NSRect(x: x, y: y, width: w, height: h1), "YENİ EŞLEŞME")

        label("Sunucu IP", T.body, T.muted, x + 14, cy + 6)
        ipBox = NSRect(x: x + w - 14 - 160, y: cy, width: 160, height: 28)
        fill(ipBox, 6, T.bg, border: T.border)
        cy += 36
        label("Eşleştirme PIN", T.body, T.muted, x + 14, cy + 6)
        pinBox = NSRect(x: x + w - 14 - 160, y: cy, width: 160, height: 28)
        fill(pinBox, 7, T.a(T.accent, 26), border: T.a(T.accent, 77))
        pinField.textColor = T.green
        cy += 40
        accentButton(NSRect(x: x + 14, y: cy, width: w - 28, height: 32), ctl.connecting ? "Bağlanıyor…" : "Bağlan") {
            [weak self] in self?.onConnect?()
        }
        cy += 40
        text("PIN, Windows'taki Geçit penceresinde görünür; yalnızca ilk eşleşmede gerekir.",
             T.small, T.muted, NSRect(x: x + 14, y: cy, width: w - 28, height: 34), wrap: true)
        if let e = err {
            text(e, T.small, T.red, NSRect(x: x + 14, y: cy + 38, width: w - 28, height: 34), wrap: true)
        }

        // Kart 2: sunucular (ağda görünen + hatırlanan)
        let y2 = y + h1 + 12
        let rows = serverRows()
        let maxRows = max(1, Int((bottom - y2 - 46) / 46))
        let shown = min(rows.count, maxRows)
        let listH: CGFloat = rows.isEmpty ? 40 : CGFloat(shown) * 46
        cy = card(NSRect(x: x, y: y2, width: w, height: min(bottom - y2, 46 + listH)), "SUNUCULAR")
        if rows.isEmpty {
            text("Ağda Geçit görünmüyor. İki bilgisayar aynı ağda mı?", T.small, T.muted,
                 NSRect(x: x + 14, y: cy - 4, width: w - 28, height: 32), align: .center)
            return
        }
        for row in rows.prefix(shown) {
            let rr = NSRect(x: x + 14, y: cy, width: w - 28, height: 40)
            fill(rr, 8, T.bg, border: row.connected ? T.a(T.accent, 102) : T.border)
            let plat = row.platform == "darwin" ? "macOS" : row.platform == "linux" ? "Linux" : "Windows"
            let state = row.connected ? "Bağlı" : row.trusted ? (row.discovered ? "hatırlanıyor" : "görünmüyor") : "yeni"
            let btnW: CGFloat = 52
            let nameW = rr.width - 20 - (row.trusted ? 2 * btnW + 12 : btnW + 6)
            text(row.name, T.bold, T.text, NSRect(x: rr.minX + 10, y: rr.minY + 4, width: nameW, height: 17))
            text("\(plat) · \(row.ip) · \(state)", T.tiny, row.connected ? T.green : T.muted,
                 NSRect(x: rr.minX + 10, y: rr.minY + 21, width: nameW, height: 15))
            var bx = rr.maxX - 8 - btnW
            let br = NSRect(x: bx, y: rr.minY + 9, width: btnW, height: 22)
            if row.connected {
                button(br, "Kes", T.tiny, fill: T.a(T.danger, 36), border: T.a(T.danger, 115), text: T.red) { [weak self] in
                    self?.ctl.disconnect(manual: true)
                }
            } else if row.trusted {
                button(br, "Bağlan", T.tiny, fill: T.a(T.accent, 36), border: T.a(T.accent, 115), text: T.green) { [weak self] in
                    self?.ctl.connect(ip: row.ip, pin: "", port: row.port)
                }
            } else {
                button(br, "Eşleş", T.tiny, fill: T.a(T.accent, 36), border: T.a(T.accent, 115), text: T.green) { [weak self] in
                    guard let self = self else { return }
                    self.ipField.stringValue = row.ip
                    self.window?.makeFirstResponder(self.pinField)
                }
            }
            if row.trusted {
                bx -= btnW + 6
                button(NSRect(x: bx, y: rr.minY + 9, width: btnW, height: 22), "Unut", T.tiny, fill: .clear,
                       border: T.border, text: T.muted) { [weak self] in self?.ctl.forget(row.id) }
            }
            cy += 46
        }
    }

    private func drawSettings(_ x: CGFloat, _ y: CGFloat, _ w: CGFloat, bottom: CGFloat) {
        let s = ctl.settings
        var cy = card(NSRect(x: x, y: y, width: w, height: 38 + 3 * 44 + 4), "AYARLAR")
        cy = toggleRow(x, cy, w, "Ortak Pano", "Metin, görsel ve tek dosya (16 MB)", s.clipboardSync) {
            s.clipboardSync.toggle()
        }
        cy = toggleRow(x, cy, w, "Açılışta Başlat", "Mac açılınca arka planda başlasın", s.launchAtLogin) {
            s.launchAtLogin.toggle()
            LoginItem.apply(s.launchAtLogin)
        }
        _ = toggleRow(x, cy, w, "Dock'ta Göster", "Kapalıyken yalnız menü çubuğunda durur", s.showInDock) {
            s.showInDock.toggle()
            AppDelegate.applyDock(s.showInDock)
        }

        let y2 = y + 38 + 3 * 44 + 4 + 12
        cy = card(NSRect(x: x, y: y2, width: w, height: 38 + 44 + 4), "İZİNLER")
        text("Erişilebilirlik", T.bold, T.text, NSRect(x: x + 14, y: cy, width: w - 120, height: 17))
        text("Windows faresi ve klavyesi için", T.tiny, T.muted, NSRect(x: x + 14, y: cy + 17, width: w - 120, height: 15))
        if InputEngine.accessibilityGranted {
            pill(x + w - 14, cy + 4, "Verildi", T.small, fill: T.a(T.accent, 31), border: T.a(T.accent, 102),
                 text: T.green, dot: T.accent)
        } else {
            button(NSRect(x: x + w - 14 - 76, y: cy + 4, width: 76, height: 24), "İzin Ver", T.tiny,
                   fill: T.a(T.warn, 36), border: T.a(T.warn, 115), text: T.yellow) { [weak self] in self?.showSetup() }
        }

        let ver = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "?"
        text("Geçit \(ver) · macOS", T.tiny, T.a(T.muted, 120), NSRect(x: x, y: bottom - 22, width: w, height: 18), align: .center)
    }

    private func toggleRow(_ x: CGFloat, _ y: CGFloat, _ w: CGFloat, _ name: String, _ desc: String, _ on: Bool,
                           _ action: @escaping () -> Void) -> CGFloat {
        text(name, T.bold, T.text, NSRect(x: x + 14, y: y, width: w - 76, height: 17))
        text(desc, T.tiny, T.muted, NSRect(x: x + 14, y: y + 17, width: w - 76, height: 15))
        toggle(x + w - 14 - 34, y + 7, on: on, area: NSRect(x: x + 8, y: y - 3, width: w - 16, height: 38)) { [weak self] in
            action()
            self?.needsDisplay = true
        }
        return y + 44
    }

    // MARK: Kurulum katmanı

    func showSetup() {
        setupSkipped = false
        needsDisplay = true
    }

    private func drawSetup() {
        hits.removeAll() // alttaki öğeler tıklanmasın
        rgb(0, 0, 0, 165).setFill()
        bounds.fill()

        let cw: CGFloat = 500, ch: CGFloat = 380
        let r = NSRect(x: (W - cw) / 2, y: (H - ch) / 2, width: cw, height: ch)
        fill(r, 14, T.surface, border: T.borderStrong)
        logo(NSRect(x: r.minX + 24, y: r.minY + 24, width: 34, height: 34))
        label("Kurulum · son adım", T.card, T.muted, r.minX + 72, r.minY + 24)
        label("Fare ve klavye izni", T.big, T.text, r.minX + 72, r.minY + 38)

        text("Windows'taki fare ve klavyenin bu Mac'i kullanabilmesi için macOS bir kez izin istiyor. "
             + "İzin olmadan imleç Mac'e geçmez; ortak pano yine çalışır.",
             T.body, T.muted, NSRect(x: r.minX + 24, y: r.minY + 80, width: cw - 48, height: 40), wrap: true)

        let steps = ["İzin Ver'e bas.",
                     "Açılan Sistem Ayarları'nda Geçit'in anahtarını aç (parola sorulabilir).",
                     "Hepsi bu. Geçit izni kendiliğinden fark eder ve devam eder."]
        var sy = r.minY + 136
        for (i, s) in steps.enumerated() {
            let n = NSRect(x: r.minX + 24, y: sy, width: 22, height: 22)
            fill(n, 11, T.a(T.accent, 41), border: T.a(T.accent, 102))
            text("\(i + 1)", T.badge, T.green, n, align: .center)
            text(s, T.body, T.text, NSRect(x: n.maxX + 10, y: sy + 2, width: cw - 80, height: 18))
            sy += 32
        }

        let bw: CGFloat = 220
        let b = NSRect(x: r.midX - bw / 2, y: r.minY + 246, width: bw, height: 40)
        fill(b, 9, T.accent)
        text(setupAsked ? "Ayarları Yeniden Aç" : "İzin Ver", NSFont.systemFont(ofSize: 14, weight: .bold),
             rgb(4, 30, 22), b, align: .center)
        hit(b) { [weak self] in
            self?.setupAsked = true
            InputEngine.requestAccessibility()
            if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") {
                NSWorkspace.shared.open(url)
            }
            self?.needsDisplay = true
        }
        if setupAsked {
            text("İzin bekleniyor…  Geçit listede zaten açık görünüyorsa anahtarı kapatıp yeniden aç.",
                 T.small, T.yellow, NSRect(x: r.minX + 24, y: b.maxY + 12, width: cw - 48, height: 32),
                 align: .center, wrap: true)
        }
        let skip = "Şimdilik geç"
        let sw = measure(skip, T.small) + 16
        let sr = NSRect(x: r.midX - sw / 2, y: r.maxY - 34, width: sw, height: 22)
        text(skip, T.small, T.muted, sr, align: .center)
        hit(sr) { [weak self] in
            self?.setupSkipped = true
            self?.needsDisplay = true
        }
    }

    // MARK: Fare

    private func hitIndex(_ p: NSPoint) -> Int? { hits.lastIndex { $0.rect.contains(p) } }

    override func mouseDown(with event: NSEvent) {
        let p = convert(event.locationInWindow, from: nil)
        pressed = hitIndex(p)
        if pressed == nil { window?.makeFirstResponder(nil) }
    }

    override func mouseUp(with event: NSEvent) {
        let p = convert(event.locationInWindow, from: nil)
        defer { pressed = nil }
        guard let i = pressed, i < hits.count, hits[i].rect.contains(p) else { return }
        hits[i].action()
    }

    override func mouseMoved(with event: NSEvent) {
        let p = convert(event.locationInWindow, from: nil)
        (hitIndex(p) != nil ? NSCursor.pointingHand : NSCursor.arrow).set()
    }
}

// MARK: - Pencere

final class MainWindowController: NSWindowController, NSWindowDelegate {
    private let ctl: Controller
    let view: GecitView
    private var logPanel: NSPanel?
    private let logView = NSTextView()

    init(controller: Controller) {
        ctl = controller
        view = GecitView(controller: controller)
        let win = NSWindow(contentRect: NSRect(x: 0, y: 0, width: W, height: H),
                           styleMask: [.titled, .closable, .miniaturizable], backing: .buffered, defer: false)
        win.title = "Geçit"
        win.appearance = NSAppearance(named: .darkAqua)
        win.titlebarAppearsTransparent = true
        win.backgroundColor = T.header
        win.isReleasedWhenClosed = false
        win.contentView = view
        super.init(window: win)
        win.delegate = self
        view.onConnect = { [weak self] in self?.connectTapped() }
        view.onShowLog = { [weak self] in self?.showLog() }
        win.center()
    }

    required init?(coder: NSCoder) { fatalError() }

    func refresh() {
        view.needsDisplay = true
    }

    func refreshLog() {
        view.needsDisplay = true
        guard let panel = logPanel, panel.isVisible else { return }
        logView.string = Log.entries.suffix(200).map { "[\($0.time)] \($0.text)" }.joined(separator: "\n")
        logView.scrollToEndOfDocument(nil)
    }

    private func connectTapped() {
        let ip = view.ipField.stringValue.trimmingCharacters(in: .whitespaces)
        let pin = String(view.pinField.stringValue.filter(\.isNumber).prefix(6))
        if ip.isEmpty {
            window?.makeFirstResponder(view.ipField)
            return
        }
        if !pin.isEmpty && pin.count != 6 {
            ctl.connect(ip: ip, pin: "", port: 0) // geçersiz: hata göster
            return
        }
        ctl.connect(ip: ip, pin: pin)
        view.pinField.stringValue = ""
        window?.makeFirstResponder(nil)
    }

    private func showLog() {
        if logPanel == nil {
            let p = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 640, height: 360),
                            styleMask: [.titled, .closable, .resizable, .utilityWindow], backing: .buffered, defer: false)
            p.title = "Geçit Günlüğü"
            p.appearance = NSAppearance(named: .darkAqua)
            p.isReleasedWhenClosed = false
            let scroll = NSScrollView(frame: p.contentView!.bounds)
            scroll.autoresizingMask = [.width, .height]
            scroll.hasVerticalScroller = true
            logView.frame = scroll.bounds
            logView.autoresizingMask = [.width]
            logView.isEditable = false
            logView.font = .monospacedSystemFont(ofSize: 11, weight: .regular)
            logView.backgroundColor = T.bg
            logView.textColor = T.text
            logView.textContainerInset = NSSize(width: 8, height: 8)
            scroll.documentView = logView
            p.contentView?.addSubview(scroll)
            if let w = window { p.setFrameTopLeftPoint(NSPoint(x: w.frame.minX + 40, y: w.frame.maxY - 60)) }
            logPanel = p
        }
        logPanel?.makeKeyAndOrderFront(nil)
        refreshLog()
    }
}
