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
        // Disk görüntüsünden açıldıysa Uygulamalar'a taşı ve oradan yeniden aç
        if AppMover.moveIfNeeded() { return }
        if !singleInstanceLocked { exit(0) }
        AccessibilityRepair.runIfNeeded()
        // İlk kurulum: Windows'taki gibi açılışta başlat varsayılan açık
        if Bundle.main.bundlePath.hasPrefix("/Applications/"),
           !UserDefaults.standard.bool(forKey: "gecit.installed") {
            UserDefaults.standard.set(true, forKey: "gecit.installed")
            ctl.settings.launchAtLogin = true
            LoginItem.apply(true)
        }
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
        permTimer = Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { [weak self] _ in
            guard let self = self else { return }
            let now = InputEngine.accessibilityGranted
            if now != self.lastPerm {
                self.lastPerm = now
                Log.add(now ? "Erişilebilirlik izni verildi — Geçit hazır." : "Erişilebilirlik izni kaldırıldı.")
                self.refresh()
                // İzin Sistem Ayarları'nda verildi: kurulum bitti, Geçit penceresini öne getir
                if now && self.windowController.window?.isVisible == true { self.showWindow() }
            }
        }
        ctl.onNeedsPermission = { [weak self] in
            self?.windowController.view.showSetup()
            self?.showWindow()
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

// MARK: - Güncelleme sonrası izin kaydı

/// İmzası değişen yeni sürüm (ad-hoc imza her derlemede değişir) macOS'a başka bir uygulama
/// gibi görünür: Erişilebilirlik listesindeki eski kayıt açık görünür ama işe yaramaz ve yeni
/// sürüm listeye eklenmez. Sürüm değiştiyse ve izin yoksa eski kayıt, uygulama izin sormadan
/// ÖNCE silinir; böylece "İzin Ver" yeni sürümü listeye ekler. Developer ID imzalı sürümlerde
/// izin güncellemeden sonra da geçerli kalır, bu durumda hiçbir şey yapılmaz.
enum AccessibilityRepair {
    static func runIfNeeded() {
        let info = Bundle.main.infoDictionary
        let ver = info?["CFBundleShortVersionString"] as? String ?? ""
        let build = info?["CFBundleVersion"] as? String ?? ""
        let attrs = try? FileManager.default.attributesOfItem(atPath: Bundle.main.executablePath ?? "")
        let mtime = (attrs?[.modificationDate] as? Date)?.timeIntervalSince1970 ?? 0
        let stamp = "\(ver)-\(build)-\(Int(mtime))"
        let key = "gecit.lastBuildStamp"
        let d = UserDefaults.standard
        defer { d.set(stamp, forKey: key) }
        guard let last = d.string(forKey: key), last != stamp, !InputEngine.accessibilityGranted else { return }
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/bin/tccutil")
        p.arguments = ["reset", "Accessibility", Bundle.main.bundleIdentifier ?? "com.gecit.mac"]
        do {
            try p.run()
            p.waitUntilExit()
            Log.add("Yeni sürüm: eski Erişilebilirlik kaydı temizlendi, izin yeniden istenecek.")
        } catch {}
    }
}
