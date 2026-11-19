// Geçit — büyük veri aktarımı (görsel pano), PROTOKOL.md §3.1. Başvuru: src/blob.js

import Foundation
import CryptoKit
import ImageIO

let BLOB_CHUNK_BYTES = 256 * 1024
private let BLOB_TIMEOUT: TimeInterval = 30

enum BlobSender {
    private static var nextId: Int64 = 1

    /// send: şifreli kanala mesaj gönderir
    static func send(kind: String, mime: String, data: Data, name: String? = nil,
                     via send: ([(String, JV)]) -> Bool) -> Bool {
        if data.isEmpty || data.count > MAX_BLOB_BYTES { return false }
        let id = nextId
        nextId += 1
        let chunks = (data.count + BLOB_CHUNK_BYTES - 1) / BLOB_CHUNK_BYTES
        var begin: [(String, JV)] = [("t", .str("blob_begin")), ("id", .int(id)), ("kind", .str(kind)), ("mime", .str(mime)),
                                     ("size", .int(Int64(data.count))), ("chunks", .int(Int64(chunks)))]
        if let name = name { begin.append(("name", .str(name))) }
        guard send(begin) else { return false }
        for i in 0..<chunks {
            let lo = data.startIndex + i * BLOB_CHUNK_BYTES
            let hi = min(lo + BLOB_CHUNK_BYTES, data.endIndex)
            _ = send([("t", .str("blob_chunk")), ("id", .int(id)), ("i", .int(Int64(i))),
                      ("data", .str(data[lo..<hi].base64EncodedString()))])
        }
        let hex = SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
        return send([("t", .str("blob_end")), ("id", .int(id)), ("sha256", .str(hex))])
    }
}

final class BlobReceiver {
    private struct Transfer {
        let id: Int
        let kind: String
        let mime: String
        let name: String
        let size: Int
        let chunks: Int
        var data: Data
        var next: Int
        let startedAt: Date
    }

    private var cur: Transfer?
    private var timer: Timer?

    // Yarım kalan aktarım (16 MiB'ye kadar) bellekte beklemesin: parça gelmese de 30 sn'de atılır
    private func startTimer() {
        guard timer == nil else { return }
        timer = Timer.scheduledTimer(withTimeInterval: 5, repeats: true) { [weak self] _ in
            guard let self = self else { return }
            guard let c = self.cur else { self.stopTimer(); return }
            if Date().timeIntervalSince(c.startedAt) > BLOB_TIMEOUT {
                self.cur = nil
                Log.add("Yarım kalan aktarım zaman aşımıyla atıldı.")
            }
        }
    }

    private func stopTimer() {
        timer?.invalidate()
        timer = nil
    }

    static func isBlob(_ t: String?) -> Bool {
        t == "blob_begin" || t == "blob_chunk" || t == "blob_end"
    }

    func reset() { cur = nil }

    private static func exactInt(_ m: Msg, _ k: String) -> Int? {
        guard let d = m.num(k), d == d.rounded(), abs(d) < 9e15 else { return nil }
        return Int(d)
    }

    /// Aktarım tamamlandıysa (kind, mime, ad (güvenilmez, ham), veri)
    func handle(_ m: Msg) -> (kind: String, mime: String, name: String, data: Data)? {
        switch m.t {
        case "blob_begin":
            cur = nil
            guard let kind = m.str("kind"), let mime = m.str("mime"),
                  let id = Self.exactInt(m, "id"), let size = Self.exactInt(m, "size"),
                  let chunks = Self.exactInt(m, "chunks"),
                  size >= 1, size <= MAX_BLOB_BYTES,
                  chunks == (size + BLOB_CHUNK_BYTES - 1) / BLOB_CHUNK_BYTES else { return nil }
            var d = Data()
            d.reserveCapacity(size)
            cur = Transfer(id: id, kind: String(kind.prefix(32)), mime: String(mime.prefix(64)),
                           name: String((m.str("name") ?? "").prefix(1024)), size: size, chunks: chunks, data: d, next: 0, startedAt: Date())
            startTimer()
            return nil
        case "blob_chunk":
            guard var t = cur, Self.exactInt(m, "id") == t.id else { return nil }
            cur = nil // t tek başvuru kalsın: append yerinde olur, 16 MiB kopyalanmaz
            guard Self.exactInt(m, "i") == t.next, let s = m.str("data"),
                  Date().timeIntervalSince(t.startedAt) <= BLOB_TIMEOUT,
                  let part = GecitCrypto.unb64(s), !part.isEmpty, part.count <= BLOB_CHUNK_BYTES,
                  t.data.count + part.count <= t.size else {
                return nil // aktarım iptal (cur zaten nil)
            }
            t.data.append(contentsOf: part)
            t.next += 1
            cur = t
            return nil
        case "blob_end":
            guard let c = cur, Self.exactInt(m, "id") == c.id else { return nil }
            cur = nil
            guard c.next == c.chunks, c.data.count == c.size,
                  Date().timeIntervalSince(c.startedAt) <= BLOB_TIMEOUT else { return nil }
            let hex = SHA256.hash(data: c.data).map { String(format: "%02x", $0) }.joined()
            guard let want = m.str("sha256"), want.lowercased() == hex else { return nil }
            return (c.kind, c.mime, c.name, c.data)
        default:
            return nil
        }
    }

    /// Karşıdan gelen dosya adı güvenilmez: klasör bileşenleri, "..", denetim ve geçersiz
    /// karakterler atılır, en çok 120 karakter, boşsa "dosya". Windows aygıt adlarına "_" eklenir.
    static func safeFileName(_ raw: String) -> String {
        var s = raw
        if let i = s.lastIndex(where: { $0 == "/" || $0 == "\\" }) { s = String(s[s.index(after: i)...]) }
        let bad = Set("<>:\"/\\|?*")
        s = String(String.UnicodeScalarView(s.unicodeScalars.filter { $0.value >= 0x20 && $0.value != 0x7f }))
        s = String(s.filter { !bad.contains($0) })
        s = s.trimmingCharacters(in: .whitespaces)
        while s.hasPrefix(".") { s.removeFirst() }
        while s.hasSuffix(".") || s.hasSuffix(" ") { s.removeLast() }
        if s.utf16.count > 120 {
            // uzantıyı koru
            let ext = (s as NSString).pathExtension
            let keepExt = !ext.isEmpty && ext.count <= 16
            let base = keepExt ? (s as NSString).deletingPathExtension : s
            let room = 120 - (keepExt ? ext.count + 1 : 0)
            var b = ""
            for ch in base { if (b + String(ch)).utf16.count > room { break }; b.append(ch) }
            s = keepExt ? b + "." + ext : b
        }
        if s.isEmpty { return "dosya" }
        let stem = String(s.split(separator: ".", maxSplits: 1, omittingEmptySubsequences: false).first ?? "")
            .trimmingCharacters(in: .whitespaces).uppercased()
        let digits = (0...9).map(String.init) + ["¹", "²", "³"]
        let reserved = Set<String>(["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$"])
            .union(digits.flatMap { ["COM\($0)", "LPT\($0)"] })
        if reserved.contains(stem) { s = "_" + s }
        return s
    }

    /// PNG imzası ve boyut denetimi (≤ 16384², ≤ 64 MP)
    static func isSafePNG(_ data: Data) -> Bool {
        let sig: [UInt8] = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]
        guard data.count > 24, [UInt8](data.prefix(8)) == sig else { return false }
        // IHDR: genişlik ve yükseklik 16. bayttan itibaren big-endian
        let b = [UInt8](data[data.startIndex + 16..<data.startIndex + 24])
        let w = Int(b[0]) << 24 | Int(b[1]) << 16 | Int(b[2]) << 8 | Int(b[3])
        let h = Int(b[4]) << 24 | Int(b[5]) << 16 | Int(b[6]) << 8 | Int(b[7])
        guard w > 0, h > 0, w <= 16384, h <= 16384, w * h <= 64_000_000 else { return false }
        // Görüntü çözülebilir mi (yalnızca başlık; tam çözme yok)
        guard let src = CGImageSourceCreateWithData(data as CFData, nil),
              CGImageSourceGetCount(src) >= 1 else { return false }
        return true
    }
}
