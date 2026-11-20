// Geçit — macOS istemci uygulaması giriş noktası

import AppKit

/// Tek kopya: aynı Mac'te iki Geçit aynı sunucuya bağlanıp birbirini düşürmesin.
/// flock süreç bitince kendiliğinden bırakılır (çökmede bayat kilit kalmaz).
func acquireSingleInstanceLock() -> Bool {
    let store = ProcessInfo.processInfo.environment["GECIT_STORE"].map { "-" + $0 } ?? ""
    let dir = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("com.gecit.mac", isDirectory: true)
    try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    let path = dir.appendingPathComponent("gecit\(store).lock").path
    let fd = open(path, O_CREAT | O_RDWR, 0o600)
    if fd < 0 { return true } // kilit dosyası açılamıyorsa engelleme
    return flock(fd, LOCK_EX | LOCK_NB) == 0 // fd bilerek kapatılmaz: süreç boyunca tutulur
}

let singleInstanceLocked = acquireSingleInstanceLock()
// Disk görüntüsünden açılan yeni sürüm, çalışan eski kopyayı kapatıp yerine kurulabilsin
if !singleInstanceLocked && !AppMover.isFromImage {
    FileHandle.standardError.write(Data("Geçit zaten çalışıyor.\n".utf8))
    let me = ProcessInfo.processInfo.processIdentifier
    if let other = NSRunningApplication.runningApplications(withBundleIdentifier: "com.gecit.mac")
        .first(where: { $0.processIdentifier != me }) {
        other.activate()
    }
    exit(0)
}

// SIGTERM/SIGINT (kill, oturum kapanışı betikleri) normal çıkış gibi işlensin:
// imleç bu Mac'teyse sunucuya return gider, basılı tuşlar bırakılır
var signalSources: [DispatchSourceSignal] = []
for sig in [SIGTERM, SIGINT] {
    signal(sig, SIG_IGN)
    let src = DispatchSource.makeSignalSource(signal: sig, queue: .main)
    src.setEventHandler { NSApp.terminate(nil) }
    src.resume()
    signalSources.append(src)
}

let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
app.run()
