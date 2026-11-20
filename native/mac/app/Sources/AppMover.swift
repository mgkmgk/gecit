// Geçit — disk görüntüsünden (dmg) ya da karantina kopyasından açıldıysa kendini
// /Applications'a kopyalar ve oradan yeniden açılır. Kullanıcı sürükle-bırak yapmak zorunda kalmaz.

import AppKit

enum AppMover {
    static let destination = "/Applications/Geçit.app"

    static var isFromImage: Bool {
        let p = Bundle.main.bundlePath
        return p.hasPrefix("/Volumes/") || p.contains("/AppTranslocation/")
    }

    /// true: taşındı ve yeni kopya açılıyor; bu süreç kapanmalı
    static func moveIfNeeded() -> Bool {
        let src = Bundle.main.bundlePath
        let fromImage = src.hasPrefix("/Volumes/")
        let translocated = src.contains("/AppTranslocation/")
        guard fromImage || translocated else { return false }

        NSApp.activate(ignoringOtherApps: true)
        let alert = NSAlert()
        alert.messageText = "Geçit'i Uygulamalar klasörüne kurayım mı?"
        alert.informativeText = "Geçit kendini Uygulamalar klasörüne kopyalar ve oradan açılır. "
            + "Disk görüntüsünü sonra çıkarabilirsin."
        alert.addButton(withTitle: "Kur ve Aç")
        alert.addButton(withTitle: "Buradan Çalıştır")
        guard alert.runModal() == .alertFirstButtonReturn else {
            if !singleInstanceLocked { exit(0) } // başka bir Geçit zaten çalışıyor
            return false
        }

        let fm = FileManager.default
        do {
            if fm.fileExists(atPath: destination) {
                // Yalnız eski bir Geçit'in üzerine yazılır
                let id = Bundle(path: destination)?.bundleIdentifier
                guard id == Bundle.main.bundleIdentifier else {
                    fail("Uygulamalar klasöründe aynı adda başka bir uygulama var.")
                    return false
                }
                if let running = NSRunningApplication.runningApplications(withBundleIdentifier: id ?? "")
                    .first(where: { $0.bundleURL?.path == destination }) {
                    running.terminate()
                    Thread.sleep(forTimeInterval: 1)
                }
                try fm.trashItem(at: URL(fileURLWithPath: destination), resultingItemURL: nil)
            }
            try fm.copyItem(atPath: src, toPath: destination)
        } catch {
            fail(error.localizedDescription)
            return false
        }
        // Kullanıcı uygulamayı zaten açmayı onayladı: kopyadaki karantina işareti kaldırılır,
        // yoksa macOS yeni konumda aynı uyarıyı yeniden gösterir
        removeQuarantine(destination)

        // Bu süreç kapanınca (tek kopya kilidi bırakılınca) yeni kopyayı aç; dmg ise çıkar
        var script = "sleep 1; /usr/bin/open \"$1\""
        var args = ["-c", "", "sh", destination]
        if fromImage {
            let parts = src.split(separator: "/", omittingEmptySubsequences: true)
            if parts.count >= 2 {
                script += "; /usr/bin/hdiutil detach \"$2\" -quiet"
                args.append("/Volumes/" + parts[1])
            }
        }
        args[1] = script
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/bin/sh")
        p.arguments = args
        do { try p.run() } catch {
            fail(error.localizedDescription)
            return false
        }
        exit(0)
    }

    private static func fail(_ why: String) {
        let a = NSAlert()
        a.messageText = "Geçit Uygulamalar klasörüne kopyalanamadı"
        a.informativeText = why + "\n\nGeçit'i disk görüntüsünden Uygulamalar klasörüne elle sürükleyebilirsin."
        a.runModal()
    }

    private static func removeQuarantine(_ path: String) {
        let name = "com.apple.quarantine"
        removexattr(path, name, XATTR_NOFOLLOW)
        guard let e = FileManager.default.enumerator(atPath: path) else { return }
        for case let rel as String in e {
            removexattr(path + "/" + rel, name, XATTR_NOFOLLOW)
        }
    }
}
