// Geçit — istemci bağlantısı: el sıkışması (pair / trusted) ve şifreli çerçeveler
// PROTOKOL.md §2, §5. Başvuru: src/network.js. Tüm geri çağrılar ana kuyrukta.

import Foundation
import Network
import CryptoKit

let PROTOCOL_VERSION = 2
private let HANDSHAKE_TIMEOUT: TimeInterval = 10
private let MAX_HANDSHAKE_LINE = 8192
private let MAX_FRAME = 1024 * 1024

struct PeerInfo {
    let id: String
    let name: String
    let platform: String
    let ip: String
}

final class Session {
    enum Mode: String { case pair, trusted }
    enum State { case connecting, awaitAck, awaitOk, secure, closed }

    let ip: String
    let port: UInt16
    let mode: Mode
    let auto: Bool
    private let pin: String
    private let deviceId: String
    private let deviceName: String
    private let trustedLookup: (String) -> TrustedHost?

    private(set) var state: State = .connecting
    private(set) var peer: PeerInfo?
    private let conn: NWConnection
    private var buf = Data()
    private var timer: Timer?

    // el sıkışması
    private var nc = ""
    private var eph = GecitCrypto.Ephemeral()
    private var speke: GecitCrypto.Speke?
    private var transcript: [UInt8] = []
    private var keys: GecitCrypto.SessionKeys?
    private var sendCtr: UInt64 = 0
    private var recvCtr: UInt64 = 0
    var lastRx = Date()

    // olaylar
    var onSecure: ((Session) -> Void)?
    var onMessage: ((Session, Msg) -> Void)?
    /// (oturum, neden, "untrusted" kodu mu, el sıkışması sırasında mı)
    var onClosed: ((Session, String?, Bool, Bool) -> Void)?

    init(ip: String, port: UInt16, pin: String, auto: Bool, deviceId: String, deviceName: String,
         trustedLookup: @escaping (String) -> TrustedHost?) {
        self.ip = ip
        self.port = port
        self.pin = pin
        self.mode = pin.isEmpty ? .trusted : .pair
        self.auto = auto
        self.deviceId = deviceId
        self.deviceName = deviceName
        self.trustedLookup = trustedLookup
        let tcp = NWProtocolTCP.Options()
        tcp.noDelay = true
        tcp.enableKeepalive = true
        tcp.keepaliveIdle = 5
        tcp.connectionTimeout = 6
        conn = NWConnection(host: NWEndpoint.Host(ip), port: NWEndpoint.Port(rawValue: port)!,
                            using: NWParameters(tls: nil, tcp: tcp))
    }

    func start() {
        timer = Timer.scheduledTimer(withTimeInterval: HANDSHAKE_TIMEOUT, repeats: false) { [weak self] _ in
            guard let self = self, self.state != .secure else { return }
            self.fail("Bağlantı zaman aşımına uğradı")
        }
        conn.stateUpdateHandler = { [weak self] st in
            guard let self = self else { return }
            switch st {
            case .ready: self.sendHello()
            case .failed(let err): self.fail("Bağlantı hatası: \(err.localizedDescription)")
            case .waiting(let err): self.fail("Bağlantı hatası: \(err.localizedDescription)")
            case .cancelled: self.closeInternal(reason: nil)
            default: break
            }
        }
        conn.start(queue: .main)
        receive()
    }

    private func receive() {
        conn.receive(minimumIncompleteLength: 1, maximumLength: 256 * 1024) { [weak self] data, _, isComplete, error in
            guard let self = self, self.state != .closed else { return }
            if let data = data, !data.isEmpty {
                self.buf.append(data)
                do { try self.drain() } catch {
                    self.fail(self.state == .secure ? "Bozuk veri alındı" : "\(error)")
                    return
                }
            }
            if isComplete || error != nil {
                self.closeInternal(reason: self.state == .secure ? "Bağlantı kapandı" : "Sunucu bağlantıyı kapattı")
                return
            }
            self.receive()
        }
    }

    private struct ProtoError: Error, CustomStringConvertible {
        let description: String
        init(_ s: String) { description = s }
    }

    private func drain() throws {
        while state != .closed {
            if state != .secure {
                guard let idx = buf.firstIndex(of: 10) else {
                    if buf.count > MAX_HANDSHAKE_LINE { throw ProtoError("El sıkışması çok uzun") }
                    return
                }
                if idx - buf.startIndex > MAX_HANDSHAKE_LINE { throw ProtoError("El sıkışması çok uzun") }
                let line = buf[buf.startIndex..<idx]
                buf = Data(buf[(idx + 1)...])
                let trimmed = String(decoding: line, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
                if trimmed.isEmpty { continue }
                guard let m = Msg(data: Data(trimmed.utf8)) else { throw ProtoError("Geçersiz mesaj") }
                try handleHandshake(m)
            } else {
                if buf.count < 4 { return }
                let b = [UInt8](buf.prefix(4))
                let len = Int(UInt32(b[0]) << 24 | UInt32(b[1]) << 16 | UInt32(b[2]) << 8 | UInt32(b[3]))
                if len < 16 || len > MAX_FRAME { throw ProtoError("Geçersiz çerçeve") }
                if buf.count < 4 + len { return }
                let frame = Data(buf[(buf.startIndex + 4)..<(buf.startIndex + 4 + len)])
                buf = Data(buf[(buf.startIndex + 4 + len)...])
                let plain = try GecitCrypto.open(frame, key: keys!.h2c, counter: recvCtr)
                recvCtr += 1
                lastRx = Date()
                if let m = Msg(data: plain) { onMessage?(self, m) }
            }
        }
    }

    private func sendLine(_ v: JV) {
        conn.send(content: Data((v.encoded() + "\n").utf8), completion: .contentProcessed { _ in })
    }

    private func sendHello() {
        guard state == .connecting else { return }
        nc = GecitCrypto.b64(GecitCrypto.randomBytes(16))
        var fields: [(String, JV)] = [
            ("t", .str("hello")), ("v", .int(Int64(PROTOCOL_VERSION))), ("id", .str(deviceId)),
            ("name", .str(deviceName)), ("platform", .str("darwin")), ("mode", .str(mode.rawValue)),
            ("nc", .str(nc)), ("eph", .str(eph.pubDerB64)),
        ]
        if mode == .pair {
            let s = GecitCrypto.spekeKeyPair(pin: pin)
            speke = s
            fields.append(("spk", .str(s.pubB64)))
        }
        state = .awaitAck
        sendLine(.obj(fields))
    }

    private func handleHandshake(_ m: Msg) throws {
        if m.t == "auth_err" {
            let reason = cleanText(m.str("reason"), max: 200)
            fail(reason.isEmpty ? "Yetkilendirme hatası" : reason, untrusted: m.str("code") == "untrusted")
            return
        }
        if state == .awaitAck && m.t == "hello_ack" {
            guard let v = m.num("v"), Int(v) == PROTOCOL_VERSION else {
                fail("Sürüm uyumsuz — iki bilgisayarda da Geçit güncel olmalı."); return
            }
            guard let hid = m.str("id"), !hid.isEmpty, hid.count <= 64 else {
                fail("Sunucu kimliği geçersiz"); return
            }
            let pname = cleanText(m.str("name"))
            let plat = m.str("platform") ?? ""
            peer = PeerInfo(id: hid, name: pname.isEmpty ? "Ana Bilgisayar" : pname,
                            platform: ["win32", "darwin", "linux"].contains(plat) ? plat : "win32", ip: ip)

            let auth: [UInt8]
            var spkC = "", spkH = ""
            if mode == .pair {
                guard let s = speke, let spk = m.str("spk") else { throw ProtoError("Geçersiz eşleşme değeri") }
                auth = try GecitCrypto.spekeSecret(priv: s.priv, peerB64: spk)
                spkC = s.pubB64
                spkH = spk
            } else {
                guard let rec = trustedLookup(hid), let k = GecitCrypto.unb64(rec.key) else {
                    fail("Bu sunucu hatırlanmıyor — PIN kodunu girerek eşleştirin."); return
                }
                auth = k
            }
            guard let nh = m.str("nh"), let ephH = m.str("eph") else { throw ProtoError("Geçersiz yanıt") }
            transcript = GecitCrypto.transcript(mode: mode.rawValue, idC: deviceId, idH: hid, nc: nc, nh: nh,
                                                ephC: eph.pubDerB64, ephH: ephH, spkC: spkC, spkH: spkH)
            let shared = try GecitCrypto.ecdh(eph, peerDerB64: ephH)
            keys = GecitCrypto.deriveKeys(ecdh: shared, auth: auth, transcript: transcript)
            state = .awaitOk
            let mac = GecitCrypto.confirmMac(keys!, label: "client", transcript: transcript)
            sendLine(.obj([("t", .str("confirm")), ("mac", .str(GecitCrypto.b64(mac)))]))
            return
        }
        if state == .awaitOk && m.t == "confirm_ok" {
            let expect = GecitCrypto.confirmMac(keys!, label: "host", transcript: transcript)
            guard let got = m.str("mac").flatMap(GecitCrypto.unb64), GecitCrypto.safeEqual(got, expect) else {
                fail("Sunucu doğrulanamadı — bağlantı güvenli değil, kesildi."); return
            }
            timer?.invalidate()
            state = .secure
            lastRx = Date()
            onSecure?(self)
            return
        }
        throw ProtoError("Beklenmeyen el sıkışma mesajı")
    }

    // MARK: - Gönderme / kapatma

    @discardableResult
    func send(_ fields: [(String, JV)]) -> Bool {
        guard state == .secure, let k = keys else { return false }
        let plain = Data(JV.obj(fields).encoded().utf8)
        // Şifreli çerçeve (düz metin + 16 bayt etiket) 1 MiB'yi aşamaz; aşan mesaj gönderilmez,
        // yoksa karşı taraf bağlantıyı keser. (Pano metninde \u00XX kaçışları boyutu büyütebilir.)
        if plain.count + 16 > MAX_FRAME - 48 { return false }
        do {
            let frame = try GecitCrypto.seal(plain, key: k.c2h, counter: sendCtr)
            sendCtr += 1
            conn.send(content: frame, completion: .contentProcessed { _ in })
            return true
        } catch { return false }
    }

    private func fail(_ reason: String, untrusted: Bool = false) {
        guard state != .closed else { return }
        let wasHandshake = state != .secure
        state = .closed
        timer?.invalidate()
        conn.cancel()
        onClosed?(self, reason, untrusted, wasHandshake)
    }

    private func closeInternal(reason: String?) {
        guard state != .closed else { return }
        let wasHandshake = state != .secure
        state = .closed
        timer?.invalidate()
        conn.cancel()
        onClosed?(self, reason, false, wasHandshake)
    }

    /// Sessizce kapat (olay yok)
    func close() {
        guard state != .closed else { return }
        state = .closed
        timer?.invalidate()
        conn.cancel()
    }
}
