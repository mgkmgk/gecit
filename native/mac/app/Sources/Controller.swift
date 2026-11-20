// Geçit — istemci denetleyicisi: keşif, bağlantı, kendiliğinden yeniden bağlanma, ping,
// gelen girdi/pano mesajları. Arayüzden bağımsızdır; tüm işler ana kuyrukta.

import Foundation
import AppKit

enum Log {
    struct Entry { let time: String; let text: String }
    static var entries: [Entry] = []
    static var onChange: (() -> Void)?
    private static let fmt: DateFormatter = {
        let f = DateFormatter()
        f.dateFormat = "HH:mm:ss"
        return f
    }()

    static func add(_ text: String) {
        let e = Entry(time: fmt.string(from: Date()), text: text)
        entries.append(e)
        if entries.count > 200 { entries.removeFirst(entries.count - 200) }
        FileHandle.standardError.write(Data("[\(e.time)] \(text)\n".utf8))
        onChange?()
    }
}

let OPPOSITE_EDGE = ["left": "right", "right": "left", "top": "bottom", "bottom": "top"]
let EDGES = ["left", "right", "top", "bottom"]

final class Controller {
    let store = Store()
    let settings = Settings()
    private(set) var stored: StoredState
    let deviceName: String

    let input = InputEngine()
    let clipboard = ClipboardWatcher()
    private let blobRx = BlobReceiver()
    private(set) var discovery: Discovery!

    private(set) var session: Session?   // etkin (güvenli) bağlantı
    private var pending: Session?        // el sıkışması süren bağlantı
    private(set) var peer: PeerInfo?
    private(set) var latencyMs: Int?
    private(set) var remoteActive = false // imleç şu an bu Mac'te mi
    private(set) var lastError: String?
    private(set) var peerCaps: Set<String> = []

    // sunucunun yerleşimi (bu Mac'in bakış açısıyla) ve ekranları
    private(set) var layoutEdge = "left"
    private(set) var layoutOffset: Double = 0
    private(set) var remoteScreen = (w: 1920, h: 1080)
    private(set) var localScreen = InputEngine.mainScreenSize()
    let localKeyboard = InputEngine.keyboardType()

    private var autoReconnect = true
    private var lastAttempt = Date.distantPast
    private var blockedHosts = Set<String>()
    private var pingTimer: Timer?

    var onChange: (() -> Void)?
    /// Karşı taraf imleci göndermek istedi ama Erişilebilirlik izni yok
    var onNeedsPermission: (() -> Void)?
    private var lastPermNotice = Date.distantPast

    var connected: Bool { session != nil }
    var connecting: Bool { pending != nil }

    init() {
        stored = store.load()
        let raw = Host.current().localizedName ?? ProcessInfo.processInfo.hostName
        deviceName = cleanText(raw).isEmpty ? "Mac" : cleanText(raw)
    }

    func start() {
        discovery = Discovery { [weak self] in
            guard let self = self else { return "{}" }
            return JV.obj([("app", .str("gecit")), ("v", .int(Int64(PROTOCOL_VERSION))),
                           ("id", .str(self.stored.deviceId)), ("name", .str(self.deviceName)),
                           ("platform", .str("darwin")), ("role", .str("client")),
                           ("port", .int(Int64(DATA_PORT)))]).encoded()
        }
        discovery.ownId = stored.deviceId
        discovery.onPeersChanged = { [weak self] in self?.onChange?() }
        discovery.onPeerSeen = { [weak self] p in self?.maybeAutoReconnect(p) }
        discovery.start()

        input.onReturn = { [weak self] edge, ratio in
            guard let self = self else { return }
            self.remoteActive = false
            self.send([("t", .str("return")), ("edge", .str(edge)), ("ratio", .dbl(ratio))])
            self.onChange?()
        }

        clipboard.onText = { [weak self] text in
            guard let self = self, self.settings.clipboardSync, self.connected else { return }
            if !self.send([("t", .str("clip")), ("text", .str(text))]) {
                Log.add("Pano metni çok büyük, gönderilmedi (\(text.utf16.count) karakter).")
            }
        }
        clipboard.onImage = { [weak self] png in
            guard let self = self, self.settings.clipboardSync, self.connected, self.peerCaps.contains("blob") else { return }
            let ok = BlobSender.send(kind: "clip-image", mime: "image/png", data: png) { self.send($0) }
            if ok { Log.add("Panodaki görsel gönderildi (\(png.count / 1024) KB).") }
        }
        clipboard.onFile = { [weak self] url in
            guard let self = self, self.settings.clipboardSync, self.connected, self.peerCaps.contains("file") else { return }
            guard let data = try? Data(contentsOf: url, options: .mappedIfSafe), !data.isEmpty,
                  data.count <= MAX_BLOB_BYTES else { return }
            let name = url.lastPathComponent
            let ok = BlobSender.send(kind: "clip-file", mime: "application/octet-stream", data: data, name: name) { self.send($0) }
            if ok { Log.add("Panodaki dosya gönderildi: \(name) (\(Self.kb(data.count)))") }
        }
        clipboard.start()
        Incoming.cleanup()

        NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification,
                                               object: nil, queue: .main) { [weak self] _ in
            guard let self = self else { return }
            self.localScreen = InputEngine.mainScreenSize()
            self.sendInfo()
            self.onChange?()
        }

        // Geliştirme: GECIT_PAIR_IP + GECIT_PAIR_PIN verilirse açılışta o sunucuya o PIN ile bağlan
        let env = ProcessInfo.processInfo.environment
        if let ip = env["GECIT_PAIR_IP"]?.trimmingCharacters(in: .whitespaces), !ip.isEmpty {
            let pin = String((env["GECIT_PAIR_PIN"] ?? "").filter(\.isNumber).prefix(6))
            let port = UInt16(env["GECIT_PAIR_PORT"] ?? "") ?? DATA_PORT
            DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { [weak self] in
                Log.add("Geliştirme: \(ip):\(port) adresine otomatik eşleşme")
                self?.connect(ip: ip, pin: pin, port: port)
            }
        }
    }

    // MARK: - Hatırlanan sunucular

    var trustedList: [(id: String, host: TrustedHost)] {
        stored.trusted.map { ($0.key, $0.value) }.sorted { $0.host.addedAt < $1.host.addedAt }
    }

    func forget(_ id: String) {
        guard let rec = stored.trusted.removeValue(forKey: id) else { return }
        store.save(stored)
        if peer?.id == id { disconnect(manual: true) }
        Log.add("\(rec.name) hatırlanan cihazlardan silindi.")
        onChange?()
    }

    private func persist() { store.save(stored) }

    // MARK: - Bağlantı

    private func maybeAutoReconnect(_ p: Peer) {
        guard p.role == "host", autoReconnect, session == nil, pending == nil,
              stored.trusted[p.id] != nil, !blockedHosts.contains(p.id),
              Date().timeIntervalSince(lastAttempt) >= 3 else { return }
        connect(ip: p.ip, pin: "", port: p.port, auto: true)
    }

    func connect(ip: String, pin: String, port: UInt16 = DATA_PORT, auto: Bool = false) {
        let pinStr = pin.trimmingCharacters(in: .whitespaces)
        if !auto {
            autoReconnect = true
            blockedHosts.removeAll()
            lastError = nil
        }
        if pinStr.isEmpty && stored.trusted.isEmpty {
            setError("Bu sunucuyla ilk kez eşleşmek için PIN kodunu girin.")
            return
        }
        guard isLanAddress(ip) else {
            setError("Yalnızca yerel ağ adresleri kullanılabilir (ör. 192.168.x.x).")
            return
        }
        dropActive()
        pending?.close()
        lastAttempt = Date()
        if !auto { Log.add("\(ip):\(port) adresine bağlanılıyor...") }

        let s = Session(ip: ip, port: port, pin: pinStr, auto: auto, deviceId: stored.deviceId,
                        deviceName: deviceName) { [weak self] id in self?.stored.trusted[id] }
        s.onSecure = { [weak self] s in self?.promote(s) }
        s.onMessage = { [weak self] s, m in self?.handle(s, m) }
        s.onClosed = { [weak self] s, reason, untrusted, wasHandshake in
            self?.closed(s, reason: reason, untrusted: untrusted, wasHandshake: wasHandshake)
        }
        pending = s
        s.start()
        onChange?()
    }

    private func promote(_ s: Session) {
        guard s === pending else { s.close(); return }
        pending = nil
        if let old = session, old !== s {
            old.close()
            input.releaseAll() // eski oturumda basılı kalan düğme/tuş kalmasın
        }
        session = s
        peer = s.peer
        latencyMs = nil
        peerCaps = []
        remoteActive = false
        blobRx.reset()
        clipboard.resetBaseline()
        lastError = nil
        if let p = s.peer, var rec = stored.trusted[p.id] {
            rec.name = p.name
            rec.lastIp = p.ip
            stored.trusted[p.id] = rec
            persist()
        }
        startPing()
        Log.add("\(s.peer?.name ?? "Sunucu") (\(s.peer?.platform == "darwin" ? "macOS" : "Windows")) ile şifreli geçit açıldı!")
        sendInfo()
        onChange?()
    }

    private func closed(_ s: Session, reason: String?, untrusted: Bool, wasHandshake: Bool) {
        if s === pending {
            pending = nil
            if untrusted {
                // Sunucu bizi tanımıyor: bu oturumda otomatik denemeyi bırak, kullanıcı PIN girsin
                if let id = s.peer?.id { blockedHosts.insert(id) }
                for p in discovery.peers.values where p.ip == s.ip { blockedHosts.insert(p.id) }
            }
            if let r = reason {
                if s.auto { Log.add(r) } else { setError(r) }
            }
            onChange?()
            return
        }
        if s === session {
            session = nil
            peer = nil
            latencyMs = nil
            peerCaps = []
            remoteActive = false
            input.releaseAll()
            blobRx.reset()
            pingTimer?.invalidate()
            pingTimer = nil
            Log.add("Bağlantı kesildi\(reason.map { ": " + $0 } ?? "").")
            onChange?()
        }
    }

    private func dropActive() {
        pingTimer?.invalidate()
        pingTimer = nil
        if let s = session {
            session = nil
            s.close()
            input.releaseAll()
        }
        peer = nil
        latencyMs = nil
        remoteActive = false
    }

    /// Uygulama kapanırken: imleç bu Mac'teyse kontrolü sunucuya geri ver (return), tuşları bırak.
    /// true dönerse gönderim yapıldı; çağıran kısa süre bekleyip çıkmalı.
    func prepareForQuit() -> Bool {
        var sent = false
        if remoteActive, connected, let r = input.currentReturn() {
            sent = send([("t", .str("return")), ("edge", .str(r.edge)), ("ratio", .dbl(r.ratio))])
        }
        remoteActive = false
        input.releaseAll()
        return sent
    }

    func disconnect(manual: Bool) {
        if manual { autoReconnect = false }
        let had = session != nil
        dropActive()
        pending?.close()
        pending = nil
        if had { Log.add("Bağlantı kesildi.") }
        onChange?()
    }

    private func setError(_ s: String) {
        lastError = s
        Log.add("Eşleştirme reddedildi: \(s)")
        onChange?()
    }

    private func startPing() {
        pingTimer?.invalidate()
        pingTimer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in
            guard let self = self, let s = self.session else { return }
            // Karşı taraf yanıt vermiyorsa (uyku, ağ kopması) bağlantıyı bırak ki girdi takılı kalmasın
            if Date().timeIntervalSince(s.lastRx) > 8 {
                s.close()
                self.closed(s, reason: "Sunucu yanıt vermiyor", untrusted: false, wasHandshake: false)
                return
            }
            self.send([("t", .str("ping")), ("ts", .int(Int64(Date().timeIntervalSince1970 * 1000)))])
        }
    }

    @discardableResult
    func send(_ fields: [(String, JV)]) -> Bool {
        session?.send(fields) ?? false
    }

    private func sendInfo() {
        guard connected else { return }
        send([("t", .str("info")),
              ("screen", .obj([("w", .int(Int64(localScreen.w))), ("h", .int(Int64(localScreen.h)))])),
              ("kb", .str(localKeyboard)),
              ("caps", .arr([.str("blob"), .str("file")]))])
    }

    // MARK: - Gelen mesajlar

    private func handle(_ s: Session, _ m: Msg) {
        guard s === session else { return }
        switch m.t {
        case "ping":
            if let ts = m.num("ts") { send([("t", .str("pong")), ("ts", .dbl(ts))]) }
            else { send([("t", .str("pong")), ("ts", .null)]) }
        case "pong":
            if let ts = m.num("ts") {
                latencyMs = max(1, Int(((Date().timeIntervalSince1970 * 1000) - ts) / 2))
                onChange?()
            }
        case "trust":
            // Sunucu, ilk eşleşmeden sonra hatırlama anahtarını şifreli kanaldan gönderir
            guard s.mode == .pair, let p = s.peer, let key = m.str("key"),
                  let kb = GecitCrypto.unb64(key), kb.count == 32 else { return }
            stored.trusted[p.id] = TrustedHost(name: p.name, platform: p.platform, key: key,
                                               addedAt: Date().timeIntervalSince1970 * 1000, lastIp: p.ip)
            persist()
            Log.add("\(p.name) hatırlandı — bir daha PIN sorulmayacak.")
            onChange?()
        case "info":
            if let caps = m.raw["caps"] as? [Any] {
                peerCaps = Set(caps.compactMap { $0 as? String }.filter { $0.count <= 32 }.prefix(16))
            }
            if let sc = m.obj("screen"), let w = (sc["w"] as? NSNumber)?.doubleValue,
               let h = (sc["h"] as? NSNumber)?.doubleValue, w.isFinite, h.isFinite,
               w >= 200, h >= 200, w <= 20000, h <= 20000 {
                remoteScreen = (Int(w.rounded()), Int(h.rounded()))
            }
            onChange?()
        case "layout":
            if let edge = m.str("edge"), EDGES.contains(edge), let off = m.num("offset") {
                let vertical = edge == "left" || edge == "right"
                let hostLen = Double(max(1, vertical ? remoteScreen.h : remoteScreen.w))
                let myLen = Double(max(1, vertical ? localScreen.h : localScreen.w))
                layoutEdge = OPPOSITE_EDGE[edge]!
                layoutOffset = max(-10, min(10, (-off * hostLen) / myLen))
                onChange?()
            }
        case "clip":
            if settings.clipboardSync, let text = m.str("text"), text.utf16.count <= MAX_CLIP_CHARS {
                clipboard.writeText(text)
            }
        case "enter":
            let edge = m.str("edge").flatMap { EDGES.contains($0) ? $0 : nil } ?? "left"
            let ratio = m.num("ratio").map { max(0, min(1, $0)) } ?? 0.5
            // İzin yoksa imleç Mac'e alınmaz: macOS hareketi uygular ama tıklama ve tuşları yutar,
            // kullanıcı Mac'te mahsur kalırdı. İmleç hemen Windows'a geri verilir.
            if !InputEngine.accessibilityGranted {
                send([("t", .str("return")), ("edge", .str(edge)), ("ratio", .dbl(ratio))])
                if Date().timeIntervalSince(lastPermNotice) > 10 {
                    lastPermNotice = Date()
                    Log.add("İmleç bu Mac'e alınmadı: Erişilebilirlik izni yok.")
                    onNeedsPermission?()
                }
                return
            }
            remoteActive = true
            input.enter(edge: edge, ratio: ratio)
            onChange?()
        case "leave":
            remoteActive = false
            input.leave()
            onChange?()
        case "mm":
            input.mouseMove(dx: m.int("dx", -10000, 10000), dy: m.int("dy", -10000, 10000))
        case "mb":
            if let b = m.str("b"), ["left", "right", "middle"].contains(b) {
                input.mouseButton(b, down: m.num("d") == 1)
            }
        case "mw":
            input.wheel(dx: m.int("dx", -12000, 12000), dy: m.int("dy", -12000, 12000))
        case "kb":
            let down = m.num("d") == 1
            input.key(code: UInt16(m.int("k", 0, 255)), down: down, text: down ? Self.cleanKeyText(m.str("c")) : [])
        default:
            if BlobReceiver.isBlob(m.t) {
                guard let r = blobRx.handle(m), settings.clipboardSync else { return }
                if r.kind == "clip-image" && r.mime == "image/png" {
                    if BlobReceiver.isSafePNG(r.data) {
                        clipboard.writePNG(r.data)
                        Log.add("Karşıdan görsel geldi ve panoya kondu (\(Self.kb(r.data.count))).")
                    } else {
                        Log.add("Gelen görsel reddedildi (PNG değil ya da çok büyük).")
                    }
                } else if r.kind == "clip-file" {
                    let name = BlobReceiver.safeFileName(r.name)
                    if let url = Incoming.store(r.data, name: name) {
                        clipboard.writeFile(url)
                        Log.add("Karşıdan dosya geldi ve panoya kondu: \(name) (\(Self.kb(r.data.count))) — Finder'da Cmd+V ile yapıştırın.")
                    } else {
                        Log.add("Gelen dosya kaydedilemedi: \(name)")
                    }
                }
            }
        }
    }

    static func kb(_ bytes: Int) -> String {
        bytes < 1024 * 1024 ? "\(max(1, bytes / 1024)) KB" : String(format: "%.1f MB", Double(bytes) / 1048576)
    }

    /// Tuşla birlikte gelen karakter: kısa olmalı, denetim karakteri içermemeli
    static func cleanKeyText(_ s: String?) -> [UniChar] {
        guard let s = s else { return [] }
        let u = Array(s.utf16)
        if u.isEmpty || u.count > 8 { return [] }
        if u.contains(where: { $0 < 0x20 || $0 == 0x7f }) { return [] }
        return u
    }

    // MARK: - Durum özeti

    var statusLine: String {
        if let p = peer {
            let lat = latencyMs.map { " · \($0) ms" } ?? ""
            return "\(p.name) ile bağlı\(lat)"
        }
        if pending != nil { return "Bağlanıyor..." }
        return "Bağlı değil"
    }

    var hosts: [Peer] {
        discovery.peers.values.filter { $0.role == "host" }.sorted { $0.name < $1.name }
    }
}


// MARK: - Gelen dosyalar

/// Karşıdan gelen dosyalar: ~/Library/Caches/com.gecit.mac/Gelen/<aktarım>/<ad>.
/// Dosya asla açılmaz/çalıştırılmaz; bir günden eskiler silinir.
enum Incoming {
    static var root: URL {
        let caches = FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask)[0]
        return caches.appendingPathComponent("com.gecit.mac/Gelen", isDirectory: true)
    }

    static func store(_ data: Data, name: String) -> URL? {
        cleanup()
        let dir = root.appendingPathComponent(UUID().uuidString.lowercased(), isDirectory: true)
        let url = dir.appendingPathComponent(name, isDirectory: false)
        // Ad temizlendikten sonra bile hedef klasör dışına çıkılamadığını doğrula
        guard url.standardizedFileURL.deletingLastPathComponent().path == dir.standardizedFileURL.path else { return nil }
        do {
            try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true,
                                                    attributes: [.posixPermissions: 0o700])
            try data.write(to: url, options: [.withoutOverwriting])
            // İndirilmiş dosya gibi işaretle: açılırsa Gatekeeper denetler
            let q = "0081;\(String(format: "%08x", Int(Date().timeIntervalSince1970)));Gecit;"
            _ = url.withUnsafeFileSystemRepresentation { path in
                q.withCString { v in setxattr(path, "com.apple.quarantine", v, strlen(v), 0, 0) }
            }
            return url
        } catch {
            return nil
        }
    }

    static func cleanup() {
        let fm = FileManager.default
        guard let items = try? fm.contentsOfDirectory(at: root, includingPropertiesForKeys: [.creationDateKey]) else { return }
        let limit = Date().addingTimeInterval(-24 * 3600)
        for item in items {
            let created = (try? item.resourceValues(forKeys: [.creationDateKey]))?.creationDate ?? .distantPast
            if created < limit { try? fm.removeItem(at: item) }
        }
    }
}
