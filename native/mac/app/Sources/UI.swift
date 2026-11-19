// Geçit — menü çubuğu uygulaması ve pencere (AppKit, kodla kurulur; xib yok)

import AppKit

// MARK: - Simge

enum Icons {
    /// Menü çubuğu simgesi: iki ekran arasında geçit (şablon görüntü, açık/koyu kipe uyar)
    static func statusIcon(connected: Bool, active: Bool) -> NSImage {
        let img = NSImage(size: NSSize(width: 20, height: 16), flipped: false) { _ in
            NSColor.black.setStroke()
            NSColor.black.setFill()
            let left = NSBezierPath(roundedRect: NSRect(x: 1, y: 4, width: 7.5, height: 9), xRadius: 1.5, yRadius: 1.5)
            let right = NSBezierPath(roundedRect: NSRect(x: 11.5, y: 4, width: 7.5, height: 9), xRadius: 1.5, yRadius: 1.5)
            left.lineWidth = 1.4
            right.lineWidth = 1.4
            left.stroke()
            if active { right.fill() } else { right.stroke() }
            let arrow = NSBezierPath()
            arrow.lineWidth = 1.4
            if connected {
                arrow.move(to: NSPoint(x: 7, y: 8.5)); arrow.line(to: NSPoint(x: 13, y: 8.5))
                arrow.move(to: NSPoint(x: 11, y: 10.5)); arrow.line(to: NSPoint(x: 13, y: 8.5)); arrow.line(to: NSPoint(x: 11, y: 6.5))
            } else {
                arrow.move(to: NSPoint(x: 8.5, y: 8.5)); arrow.line(to: NSPoint(x: 9.5, y: 8.5))
                arrow.move(to: NSPoint(x: 10.5, y: 8.5)); arrow.line(to: NSPoint(x: 11.5, y: 8.5))
            }
            arrow.stroke()
            NSBezierPath.fill(NSRect(x: 3, y: 1, width: 3.5, height: 1.4))
            NSBezierPath.fill(NSRect(x: 13.5, y: 1, width: 3.5, height: 1.4))
            return true
        }
        img.isTemplate = true
        return img
    }
}

// MARK: - Yerleşim görünümü (salt okunur)

final class LayoutView: NSView {
    var edge = "left"           // sunucunun bu Mac'e göre konumu
    var offset: Double = 0
    var local = (w: 1792, h: 1120)
    var remote = (w: 1920, h: 1080)
    var remoteName = "Windows"
    var connected = false
    var activeRemote = false

    override var isFlipped: Bool { true }

    override func draw(_ dirtyRect: NSRect) {
        let b = bounds.insetBy(dx: 8, dy: 8)
        // Mac ekranı ve sunucu ekranı ölçekli dikdörtgenler; sunucu "edge" tarafında
        let lw = Double(local.w), lh = Double(local.h), rw = Double(remote.w), rh = Double(remote.h)
        let horizontal = edge == "left" || edge == "right"
        let totalW = horizontal ? lw + rw : max(lw, rw)
        let totalH = horizontal ? max(lh, rh) : lh + rh
        let scale = min(Double(b.width) / (totalW * 1.15), Double(b.height) / (totalH * 1.25))
        let mW = lw * scale, mH = lh * scale, sW = rw * scale, sH = rh * scale
        let off = offset * (horizontal ? mH : mW)

        var mac = NSRect.zero, host = NSRect.zero
        switch edge {
        case "left":
            host = NSRect(x: 0, y: off, width: sW, height: sH)
            mac = NSRect(x: sW, y: 0, width: mW, height: mH)
        case "right":
            mac = NSRect(x: 0, y: 0, width: mW, height: mH)
            host = NSRect(x: mW, y: off, width: sW, height: sH)
        case "top":
            host = NSRect(x: off, y: 0, width: sW, height: sH)
            mac = NSRect(x: 0, y: sH, width: mW, height: mH)
        default:
            mac = NSRect(x: 0, y: 0, width: mW, height: mH)
            host = NSRect(x: off, y: mH, width: sW, height: sH)
        }
        let all = mac.union(host)
        let dx = Double(b.midX) - Double(all.midX), dy = Double(b.midY) - Double(all.midY)
        mac = mac.offsetBy(dx: dx, dy: dy)
        host = host.offsetBy(dx: dx, dy: dy)

        draw(rect: mac, title: "Bu Mac", sub: "\(local.w)×\(local.h)", highlight: activeRemote)
        draw(rect: host, title: connected ? remoteName : "Sunucu", sub: "\(remote.w)×\(remote.h)",
             highlight: connected && !activeRemote, dashed: !connected)
    }

    private func draw(rect: NSRect, title: String, sub: String, highlight: Bool, dashed: Bool = false) {
        let r = rect.insetBy(dx: 2, dy: 2)
        let path = NSBezierPath(roundedRect: r, xRadius: 6, yRadius: 6)
        (highlight ? NSColor.controlAccentColor.withAlphaComponent(0.18) : NSColor.quaternaryLabelColor).setFill()
        path.fill()
        (highlight ? NSColor.controlAccentColor : NSColor.secondaryLabelColor).setStroke()
        path.lineWidth = highlight ? 2 : 1
        if dashed { path.setLineDash([4, 3], count: 2, phase: 0) }
        path.stroke()
        let p = NSMutableParagraphStyle()
        p.alignment = .center
        p.lineBreakMode = .byTruncatingTail
        let t1: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: 12, weight: .semibold),
                                                 .foregroundColor: NSColor.labelColor, .paragraphStyle: p]
        let t2: [NSAttributedString.Key: Any] = [.font: NSFont.monospacedDigitSystemFont(ofSize: 10, weight: .regular),
                                                 .foregroundColor: NSColor.secondaryLabelColor, .paragraphStyle: p]
        let mid = r.midY
        (title as NSString).draw(in: NSRect(x: r.minX + 4, y: mid - 16, width: r.width - 8, height: 16), withAttributes: t1)
        (sub as NSString).draw(in: NSRect(x: r.minX + 4, y: mid + 1, width: r.width - 8, height: 14), withAttributes: t2)
    }
}

// MARK: - Pencere

final class MainWindowController: NSWindowController, NSWindowDelegate {
    private let ctl: Controller
    private let statusLabel = NSTextField(labelWithString: "")
    private let errorLabel = NSTextField(wrappingLabelWithString: "")
    private let permBox = NSStackView()
    private let hostsStack = NSStackView()
    private let trustedStack = NSStackView()
    private let ipField = NSTextField()
    private let pinField = NSTextField()
    private let connectButton = NSButton(title: "Bağlan", target: nil, action: nil)
    private let disconnectButton = NSButton(title: "Bağlantıyı Kes", target: nil, action: nil)
    private let layoutView = LayoutView()
    private let clipCheck = NSButton(checkboxWithTitle: "Ortak pano (metin ve görsel)", target: nil, action: nil)
    private let loginCheck = NSButton(checkboxWithTitle: "Açılışta başlat", target: nil, action: nil)
    private let dockCheck = NSButton(checkboxWithTitle: "Dock'ta göster", target: nil, action: nil)
    private let logView = NSTextView()

    init(controller: Controller) {
        ctl = controller
        let win = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 460, height: 640),
                           styleMask: [.titled, .closable, .miniaturizable], backing: .buffered, defer: false)
        win.title = "Geçit"
        win.isReleasedWhenClosed = false
        super.init(window: win)
        win.delegate = self
        build()
        win.center()
    }

    required init?(coder: NSCoder) { fatalError() }

    private func section(_ title: String) -> NSTextField {
        let l = NSTextField(labelWithString: title.uppercased())
        l.font = .systemFont(ofSize: 11, weight: .semibold)
        l.textColor = .secondaryLabelColor
        return l
    }

    private func build() {
        guard let content = window?.contentView else { return }
        let root = NSStackView()
        root.orientation = .vertical
        root.alignment = .leading
        root.spacing = 10
        root.edgeInsets = NSEdgeInsets(top: 16, left: 16, bottom: 16, right: 16)
        root.translatesAutoresizingMaskIntoConstraints = false
        content.addSubview(root)
        NSLayoutConstraint.activate([
            root.leadingAnchor.constraint(equalTo: content.leadingAnchor),
            root.trailingAnchor.constraint(equalTo: content.trailingAnchor),
            root.topAnchor.constraint(equalTo: content.topAnchor),
            root.bottomAnchor.constraint(equalTo: content.bottomAnchor),
        ])

        statusLabel.font = .systemFont(ofSize: 15, weight: .semibold)
        root.addArrangedSubview(statusLabel)

        errorLabel.textColor = .systemRed
        errorLabel.font = .systemFont(ofSize: 12)
        root.addArrangedSubview(errorLabel)

        // Erişilebilirlik uyarısı
        permBox.orientation = .horizontal
        permBox.spacing = 8
        let warn = NSTextField(wrappingLabelWithString: "Fare ve klavyeyi bu Mac'te kullanabilmek için Erişilebilirlik izni gerekli.")
        warn.font = .systemFont(ofSize: 12)
        warn.textColor = .systemOrange
        warn.preferredMaxLayoutWidth = 280
        let permButton = NSButton(title: "İzin Ver…", target: self, action: #selector(openAccessibility))
        permBox.addArrangedSubview(warn)
        permBox.addArrangedSubview(permButton)
        root.addArrangedSubview(permBox)

        layoutView.translatesAutoresizingMaskIntoConstraints = false
        layoutView.heightAnchor.constraint(equalToConstant: 120).isActive = true
        layoutView.widthAnchor.constraint(equalToConstant: 428).isActive = true
        root.addArrangedSubview(layoutView)

        root.addArrangedSubview(section("Ağdaki sunucular"))
        hostsStack.orientation = .vertical
        hostsStack.alignment = .leading
        hostsStack.spacing = 4
        root.addArrangedSubview(hostsStack)

        root.addArrangedSubview(section("Yeni eşleşme"))
        let row = NSStackView()
        row.orientation = .horizontal
        row.spacing = 8
        ipField.placeholderString = "Sunucu IP (ör. 192.168.1.109)"
        ipField.widthAnchor.constraint(equalToConstant: 200).isActive = true
        pinField.placeholderString = "PIN (6 hane)"
        pinField.widthAnchor.constraint(equalToConstant: 100).isActive = true
        connectButton.target = self
        connectButton.action = #selector(connectTapped)
        connectButton.keyEquivalent = "\r"
        row.addArrangedSubview(ipField)
        row.addArrangedSubview(pinField)
        row.addArrangedSubview(connectButton)
        root.addArrangedSubview(row)
        let hint = NSTextField(wrappingLabelWithString: "PIN, Windows'taki Geçit penceresinde görünür. Eşleştikten sonra bir daha sorulmaz.")
        hint.font = .systemFont(ofSize: 11)
        hint.textColor = .secondaryLabelColor
        hint.preferredMaxLayoutWidth = 420
        root.addArrangedSubview(hint)

        disconnectButton.target = self
        disconnectButton.action = #selector(disconnectTapped)
        root.addArrangedSubview(disconnectButton)

        root.addArrangedSubview(section("Hatırlanan sunucular"))
        trustedStack.orientation = .vertical
        trustedStack.alignment = .leading
        trustedStack.spacing = 4
        root.addArrangedSubview(trustedStack)

        root.addArrangedSubview(section("Ayarlar"))
        for (box, sel) in [(clipCheck, #selector(clipToggled)), (loginCheck, #selector(loginToggled)), (dockCheck, #selector(dockToggled))] {
            box.target = self
            box.action = sel
            root.addArrangedSubview(box)
        }

        root.addArrangedSubview(section("Günlük"))
        let scroll = NSScrollView()
        scroll.hasVerticalScroller = true
        scroll.borderType = .bezelBorder
        scroll.translatesAutoresizingMaskIntoConstraints = false
        scroll.heightAnchor.constraint(greaterThanOrEqualToConstant: 80).isActive = true
        scroll.widthAnchor.constraint(equalToConstant: 428).isActive = true
        logView.isEditable = false
        logView.font = .monospacedSystemFont(ofSize: 10, weight: .regular)
        logView.autoresizingMask = [.width]
        scroll.documentView = logView
        root.addArrangedSubview(scroll)

        let footer = NSTextField(labelWithString: "Takılırsan Windows'ta Ctrl + Alt + Esc kontrolü geri alır.")
        footer.font = .systemFont(ofSize: 11)
        footer.textColor = .tertiaryLabelColor
        root.addArrangedSubview(footer)
    }

    func refresh() {
        guard isWindowLoaded else { return }
        statusLabel.stringValue = ctl.statusLine
        errorLabel.stringValue = ctl.lastError ?? ""
        errorLabel.isHidden = ctl.lastError == nil
        permBox.isHidden = InputEngine.accessibilityGranted
        disconnectButton.isEnabled = ctl.connected || ctl.connecting
        connectButton.isEnabled = !ctl.connecting

        layoutView.edge = ctl.layoutEdge
        layoutView.offset = ctl.layoutOffset
        layoutView.local = ctl.localScreen
        layoutView.remote = ctl.remoteScreen
        layoutView.remoteName = ctl.peer?.name ?? "Sunucu"
        layoutView.connected = ctl.connected
        layoutView.activeRemote = ctl.remoteActive
        layoutView.needsDisplay = true

        hostsStack.arrangedSubviews.forEach { $0.removeFromSuperview() }
        let hosts = ctl.hosts
        if hosts.isEmpty {
            let l = NSTextField(labelWithString: "Henüz sunucu görünmüyor — iki bilgisayar aynı ağda mı?")
            l.textColor = .secondaryLabelColor
            l.font = .systemFont(ofSize: 12)
            hostsStack.addArrangedSubview(l)
        }
        for h in hosts {
            let row = NSStackView()
            row.orientation = .horizontal
            row.spacing = 8
            let trusted = ctl.stored.trusted[h.id] != nil
            let isCurrent = ctl.peer?.id == h.id
            let name = NSTextField(labelWithString: "\(h.name)  ·  \(h.ip)\(trusted ? "  · hatırlanıyor" : "")")
            name.font = .systemFont(ofSize: 12, weight: isCurrent ? .semibold : .regular)
            name.lineBreakMode = .byTruncatingTail
            name.widthAnchor.constraint(lessThanOrEqualToConstant: 320).isActive = true
            let b = NSButton(title: isCurrent ? "Bağlı" : (trusted ? "Bağlan" : "Seç"), target: self, action: #selector(hostTapped(_:)))
            b.identifier = NSUserInterfaceItemIdentifier(h.id)
            b.isEnabled = !isCurrent
            b.controlSize = .small
            row.addArrangedSubview(name)
            row.addArrangedSubview(b)
            hostsStack.addArrangedSubview(row)
        }

        trustedStack.arrangedSubviews.forEach { $0.removeFromSuperview() }
        let list = ctl.trustedList
        if list.isEmpty {
            let l = NSTextField(labelWithString: "Yok")
            l.textColor = .secondaryLabelColor
            l.font = .systemFont(ofSize: 12)
            trustedStack.addArrangedSubview(l)
        }
        for t in list {
            let row = NSStackView()
            row.orientation = .horizontal
            row.spacing = 8
            let name = NSTextField(labelWithString: "\(t.host.name)  ·  \(t.host.lastIp)")
            name.font = .systemFont(ofSize: 12)
            let b = NSButton(title: "Unut", target: self, action: #selector(forgetTapped(_:)))
            b.identifier = NSUserInterfaceItemIdentifier(t.id)
            b.controlSize = .small
            row.addArrangedSubview(name)
            row.addArrangedSubview(b)
            trustedStack.addArrangedSubview(row)
        }

        clipCheck.state = ctl.settings.clipboardSync ? .on : .off
        loginCheck.state = ctl.settings.launchAtLogin ? .on : .off
        dockCheck.state = ctl.settings.showInDock ? .on : .off
    }

    func refreshLog() {
        guard isWindowLoaded else { return }
        let text = Log.entries.suffix(100).map { "[\($0.time)] \($0.text)" }.joined(separator: "\n")
        logView.string = text
        logView.scrollToEndOfDocument(nil)
    }

    // MARK: Eylemler

    @objc private func openAccessibility() {
        InputEngine.requestAccessibility()
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") {
            NSWorkspace.shared.open(url)
        }
    }

    @objc private func connectTapped() {
        let ip = ipField.stringValue.trimmingCharacters(in: .whitespaces)
        let pin = String(pinField.stringValue.filter(\.isNumber).prefix(6))
        if ip.isEmpty { return }
        if !pin.isEmpty && pin.count != 6 {
            ctl.connect(ip: ip, pin: "", port: 0) // geçersiz: hata göster
            return
        }
        ctl.connect(ip: ip, pin: pin)
        pinField.stringValue = ""
    }

    @objc private func disconnectTapped() { ctl.disconnect(manual: true) }

    @objc private func hostTapped(_ sender: NSButton) {
        guard let id = sender.identifier?.rawValue, let h = ctl.hosts.first(where: { $0.id == id }) else { return }
        if ctl.stored.trusted[id] != nil {
            ctl.connect(ip: h.ip, pin: "", port: h.port)
        } else {
            ipField.stringValue = h.ip
            window?.makeFirstResponder(pinField)
        }
    }

    @objc private func forgetTapped(_ sender: NSButton) {
        guard let id = sender.identifier?.rawValue else { return }
        ctl.forget(id)
    }

    @objc private func clipToggled() { ctl.settings.clipboardSync = clipCheck.state == .on }
    @objc private func loginToggled() {
        ctl.settings.launchAtLogin = loginCheck.state == .on
        LoginItem.apply(ctl.settings.launchAtLogin)
    }
    @objc private func dockToggled() {
        ctl.settings.showInDock = dockCheck.state == .on
        AppDelegate.applyDock(ctl.settings.showInDock)
    }
}

// MARK: - Açılışta başlat (LaunchAgent; harici araç yok)

enum LoginItem {
    static let label = "com.gecit.mac"
    static var plistURL: URL {
        FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/LaunchAgents/\(label).plist")
    }

    static func apply(_ enabled: Bool) {
        do {
            if enabled {
                let exe = Bundle.main.executablePath ?? CommandLine.arguments[0]
                let plist: [String: Any] = [
                    "Label": label,
                    "ProgramArguments": [exe, "--hidden"],
                    "RunAtLoad": true,
                    "ProcessType": "Interactive",
                ]
                let data = try PropertyListSerialization.data(fromPropertyList: plist, format: .xml, options: 0)
                try FileManager.default.createDirectory(at: plistURL.deletingLastPathComponent(), withIntermediateDirectories: true)
                try data.write(to: plistURL)
            } else if FileManager.default.fileExists(atPath: plistURL.path) {
                try FileManager.default.removeItem(at: plistURL)
            }
        } catch {
            Log.add("Açılışta başlatma ayarı uygulanamadı: \(error.localizedDescription)")
        }
    }
}

// MARK: - Uygulama

final class AppDelegate: NSObject, NSApplicationDelegate {
    private let ctl = Controller()
    private var statusItem: NSStatusItem!
    private var windowController: MainWindowController!
    private let menu = NSMenu()
    private let statusMenuItem = NSMenuItem(title: "", action: nil, keyEquivalent: "")
    private var permTimer: Timer?
    private var lastPerm = InputEngine.accessibilityGranted

    static func applyDock(_ show: Bool) {
        NSApp.setActivationPolicy(show ? .regular : .accessory)
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        Self.applyDock(ctl.settings.showInDock)
        setupMainMenu()

        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        statusItem.button?.image = Icons.statusIcon(connected: false, active: false)
        statusItem.button?.toolTip = "Geçit"
        statusMenuItem.isEnabled = false
        menu.addItem(statusMenuItem)
        menu.addItem(.separator())
        menu.addItem(NSMenuItem(title: "Geçit'i Aç", action: #selector(showWindow), keyEquivalent: "o"))
        menu.addItem(NSMenuItem(title: "Bağlantıyı Kes", action: #selector(disconnect), keyEquivalent: ""))
        menu.addItem(.separator())
        menu.addItem(NSMenuItem(title: "Çıkış", action: #selector(quit), keyEquivalent: "q"))
        for item in menu.items { item.target = self }
        statusItem.menu = menu

        windowController = MainWindowController(controller: ctl)
        ctl.onChange = { [weak self] in self?.refresh() }
        Log.onChange = { [weak self] in self?.windowController.refreshLog() }
        ctl.start()
        Log.add("Geçit başladı — \(ctl.deviceName), ekran \(ctl.localScreen.w)×\(ctl.localScreen.h), klavye \(ctl.localKeyboard).")

        if !InputEngine.accessibilityGranted {
            Log.add("macOS Erişilebilirlik izni gerekli: Sistem Ayarları > Gizlilik ve Güvenlik > Erişilebilirlik.")
        }
        // İzin uygulama açıkken verilebilir: değişikliği izle
        permTimer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in
            guard let self = self else { return }
            let now = InputEngine.accessibilityGranted
            if now != self.lastPerm {
                self.lastPerm = now
                Log.add(now ? "Erişilebilirlik izni verildi." : "Erişilebilirlik izni kaldırıldı.")
                self.refresh()
            }
        }

        refresh()
        if !CommandLine.arguments.contains("--hidden") {
            showWindow()
        }
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        showWindow()
        return true
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        // İmleç bu Mac'teyse sunucuya return gönder; şifreli çerçevenin gitmesi için kısa bekle
        if ctl.prepareForQuit() {
            // .terminateLater sırasında AppKit modal döngüde bekler; ana kuyruk blokları orada
            // çalışmaz, bu yüzden tüm kiplerde çalışan zamanlayıcı kullanılır
            let t = Timer(timeInterval: 0.2, repeats: false) { _ in sender.reply(toApplicationShouldTerminate: true) }
            RunLoop.main.add(t, forMode: .common)
            RunLoop.main.add(t, forMode: .modalPanel)
            return .terminateLater
        }
        return .terminateNow
    }

    func applicationWillTerminate(_ notification: Notification) {
        ctl.disconnect(manual: true)
    }

    private func setupMainMenu() {
        // Dock'ta gösterilirken Cmd+Q / Cmd+W / kopyala-yapıştır çalışsın
        let main = NSMenu()
        let appItem = NSMenuItem()
        main.addItem(appItem)
        let appMenu = NSMenu()
        appMenu.addItem(NSMenuItem(title: "Geçit'i Gizle", action: #selector(NSApplication.hide(_:)), keyEquivalent: "h"))
        appMenu.addItem(NSMenuItem(title: "Çıkış", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q"))
        appItem.submenu = appMenu
        let editItem = NSMenuItem()
        main.addItem(editItem)
        let edit = NSMenu(title: "Düzen")
        edit.addItem(NSMenuItem(title: "Kes", action: #selector(NSText.cut(_:)), keyEquivalent: "x"))
        edit.addItem(NSMenuItem(title: "Kopyala", action: #selector(NSText.copy(_:)), keyEquivalent: "c"))
        edit.addItem(NSMenuItem(title: "Yapıştır", action: #selector(NSText.paste(_:)), keyEquivalent: "v"))
        edit.addItem(NSMenuItem(title: "Tümünü Seç", action: #selector(NSText.selectAll(_:)), keyEquivalent: "a"))
        editItem.submenu = edit
        let winItem = NSMenuItem()
        main.addItem(winItem)
        let win = NSMenu(title: "Pencere")
        win.addItem(NSMenuItem(title: "Kapat", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w"))
        winItem.submenu = win
        NSApp.mainMenu = main
    }

    private func refresh() {
        statusItem.button?.image = Icons.statusIcon(connected: ctl.connected, active: ctl.remoteActive)
        statusItem.button?.toolTip = "Geçit — \(ctl.statusLine)"
        statusMenuItem.title = ctl.statusLine
        windowController.refresh()
    }

    @objc func showWindow() {
        windowController.showWindow(nil)
        windowController.refresh()
        windowController.refreshLog()
        NSApp.activate(ignoringOtherApps: true)
        windowController.window?.makeKeyAndOrderFront(nil)
    }

    @objc private func disconnect() { ctl.disconnect(manual: true) }
    @objc private func quit() { NSApp.terminate(nil) }
}
