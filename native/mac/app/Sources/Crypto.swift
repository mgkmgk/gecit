// Geçit — protokol v2 kriptografisi (CryptoKit + kendi büyük sayı aritmetiğimiz)
// Bkz. docs/PROTOKOL.md §2.2–2.4

import Foundation
import CryptoKit
import Security

enum GecitCrypto {
    static let derPrefix: [UInt8] = [0x30, 0x2a, 0x30, 0x05, 0x06, 0x03, 0x2b, 0x65, 0x6e, 0x03, 0x21, 0x00]

    static func randomBytes(_ n: Int) -> [UInt8] {
        var b = [UInt8](repeating: 0, count: n)
        let rc = SecRandomCopyBytes(kSecRandomDefault, n, &b)
        precondition(rc == errSecSuccess, "Rastgele sayı üretilemedi")
        return b
    }

    static func b64(_ bytes: [UInt8]) -> String { Data(bytes).base64EncodedString() }
    static func b64(_ data: Data) -> String { data.base64EncodedString() }

    /// Node Buffer.from(str,'base64') gibi hoşgörülü çözme (boşluk/dolgu eksikliği)
    static func unb64(_ s: String) -> [UInt8]? {
        var t = s.filter { !$0.isWhitespace }
        t = t.replacingOccurrences(of: "-", with: "+").replacingOccurrences(of: "_", with: "/")
        while t.count % 4 != 0 { t += "=" }
        guard let d = Data(base64Encoded: t) else { return nil }
        return [UInt8](d)
    }

    // MARK: - SPEKE

    static func spekeGenerator(pin: String) -> [UInt32] {
        let h = HKDF<SHA512>.deriveKey(
            inputKeyMaterial: SymmetricKey(data: Data(pin.utf8)),
            salt: Data(),
            info: Data("gecit-speke-v2".utf8),
            outputByteCount: 256
        )
        let hb = h.withUnsafeBytes { [UInt8]($0) }
        let hv = ModP14.fromBytesBE(hb)!
        var g = ModP14.modSquare(hv)
        if ModP14.isLE1(g) {
            g = [UInt32](repeating: 0, count: ModP14.limbCount)
            g[0] = 4
        }
        return g
    }

    struct Speke {
        let priv: [UInt8] // 32 bayt büyük uçlu, en üst bit 1
        let pub: [UInt32]
        var pubB64: String { b64(ModP14.toBytesBE(pub)) }
    }

    static func spekeKeyPair(pin: String) -> Speke {
        var priv = randomBytes(32)
        priv[0] |= 0x80
        let g = spekeGenerator(pin: pin)
        return Speke(priv: priv, pub: ModP14.modPow(g, priv))
    }

    enum CryptoError: Error, CustomStringConvertible {
        case invalid(String)
        var description: String { if case .invalid(let s) = self { return s }; return "" }
    }

    static func spekeSecret(priv: [UInt8], peerB64: String) throws -> [UInt8] {
        guard let buf = unb64(peerB64), !buf.isEmpty, buf.count <= 256,
              let peer = ModP14.fromBytesBE(buf) else {
            throw CryptoError.invalid("Geçersiz anahtar değeri")
        }
        if ModP14.isLE1(peer) || ModP14.compare(peer, ModP14.pMinus1) >= 0 {
            throw CryptoError.invalid("Geçersiz eşleşme değeri")
        }
        return ModP14.toBytesBE(ModP14.modPow(peer, priv))
    }

    // MARK: - X25519

    struct Ephemeral {
        let key = Curve25519.KeyAgreement.PrivateKey()
        var pubDerB64: String { b64(derPrefix + [UInt8](key.publicKey.rawRepresentation)) }
    }

    static func ecdh(_ eph: Ephemeral, peerDerB64: String) throws -> [UInt8] {
        guard let der = unb64(peerDerB64), der.count == 44, Array(der[0..<12]) == derPrefix else {
            throw CryptoError.invalid("Geçersiz geçici anahtar")
        }
        let pub = try Curve25519.KeyAgreement.PublicKey(rawRepresentation: Data(der[12..<44]))
        let shared = try eph.key.sharedSecretFromKeyAgreement(with: pub)
        let bytes = shared.withUnsafeBytes { [UInt8]($0) }
        if bytes.allSatisfy({ $0 == 0 }) { throw CryptoError.invalid("Geçersiz geçici anahtar") }
        return bytes
    }

    // MARK: - Anahtar türetme

    struct SessionKeys {
        let c2h: SymmetricKey
        let h2c: SymmetricKey
        let confirm: SymmetricKey
    }

    static func transcript(mode: String, idC: String, idH: String, nc: String, nh: String,
                           ephC: String, ephH: String, spkC: String, spkH: String) -> [UInt8] {
        let json = JV.arr([.str("gecit-v2"), .str(mode), .str(idC), .str(idH), .str(nc), .str(nh),
                           .str(ephC), .str(ephH), .str(spkC), .str(spkH)]).encoded()
        return [UInt8](SHA256.hash(data: Data(json.utf8)))
    }

    static func deriveKeys(ecdh: [UInt8], auth: [UInt8], transcript: [UInt8]) -> SessionKeys {
        let okm = HKDF<SHA256>.deriveKey(
            inputKeyMaterial: SymmetricKey(data: ecdh + auth),
            salt: Data(transcript),
            info: Data("gecit-v2-session".utf8),
            outputByteCount: 96
        ).withUnsafeBytes { [UInt8]($0) }
        return SessionKeys(
            c2h: SymmetricKey(data: okm[0..<32]),
            h2c: SymmetricKey(data: okm[32..<64]),
            confirm: SymmetricKey(data: okm[64..<96])
        )
    }

    static func confirmMac(_ keys: SessionKeys, label: String, transcript: [UInt8]) -> [UInt8] {
        var h = HMAC<SHA256>(key: keys.confirm)
        h.update(data: Data(label.utf8))
        h.update(data: transcript)
        return [UInt8](h.finalize())
    }

    static func safeEqual(_ a: [UInt8], _ b: [UInt8]) -> Bool {
        if a.count != b.count || a.isEmpty { return false }
        var diff: UInt8 = 0
        for i in 0..<a.count { diff |= a[i] ^ b[i] }
        return diff == 0
    }

    // MARK: - Çerçeveler

    static func nonce(_ counter: UInt64) -> AES.GCM.Nonce {
        var n = [UInt8](repeating: 0, count: 12)
        for i in 0..<8 { n[4 + i] = UInt8((counter >> (8 * UInt64(7 - i))) & 0xFF) }
        return try! AES.GCM.Nonce(data: n)
    }

    /// [4 bayt uzunluk][şifreli][16 bayt etiket]
    static func seal(_ plain: Data, key: SymmetricKey, counter: UInt64) throws -> Data {
        let box = try AES.GCM.seal(plain, using: key, nonce: nonce(counter))
        let body = box.ciphertext + box.tag
        var len = UInt32(body.count).bigEndian
        var out = Data(bytes: &len, count: 4)
        out.append(body)
        return out
    }

    static func open(_ frame: Data, key: SymmetricKey, counter: UInt64) throws -> Data {
        let ct = frame.prefix(frame.count - 16)
        let tag = frame.suffix(16)
        let box = try AES.GCM.SealedBox(nonce: nonce(counter), ciphertext: ct, tag: tag)
        return try AES.GCM.open(box, using: key)
    }
}
