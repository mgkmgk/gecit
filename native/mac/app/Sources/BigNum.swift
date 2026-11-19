// Geçit — 2048 bit sabit genişlikli büyük sayı (SPEKE için)
// Montgomery çarpımı (CIOS), 32 bit uzuvlar, küçük uçlu (limbs[0] en düşük).
// Harici kütüphane yoktur; yalnızca RFC 3526 Grup 14 asalı üzerinde çalışır.

import Foundation

struct ModP14 {
    static let limbCount = 64 // 64 x 32 = 2048 bit

    static let hex =
        "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD1" +
        "29024E088A67CC74020BBEA63B139B22514A08798E3404DD" +
        "EF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245" +
        "E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED" +
        "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3D" +
        "C2007CB8A163BF0598DA48361C55D39A69163FA8FD24CF5F" +
        "83655D23DCA3AD961C62F356208552BB9ED529077096966D" +
        "670C354E4ABC9804F1746C08CA18217C32905E462E36CE3B" +
        "E39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9" +
        "DE2BCBF6955817183995497CEA956AE515D2261898FA0510" +
        "15728E5A8AACAA68FFFFFFFFFFFFFFFF"

    static let p: [UInt32] = fromBytesBE(hexToBytes(hex))!
    static let pMinus1: [UInt32] = {
        var r = p
        r[0] -= 1 // düşük uzuv 0xFFFFFFFF, borç yok
        return r
    }()

    // -p^-1 mod 2^32
    static let n0inv: UInt32 = {
        let p0 = p[0]
        var x: UInt32 = 1
        for _ in 0..<5 { x = x &* (2 &- p0 &* x) } // Newton: x = p0^-1 mod 2^32
        return 0 &- x
    }()

    // R^2 mod p, R = 2^2048 — 1'i 4096 kez ikiye katlayarak (bölme gerekmez)
    static let r2: [UInt32] = {
        var x = [UInt32](repeating: 0, count: limbCount)
        x[0] = 1
        for _ in 0..<4096 { x = modDouble(x) }
        return x
    }()

    static let one: [UInt32] = {
        var x = [UInt32](repeating: 0, count: limbCount)
        x[0] = 1
        return x
    }()

    // MARK: - Dönüşümler

    static func hexToBytes(_ s: String) -> [UInt8] {
        var out: [UInt8] = []
        var chars = Array(s.utf8)
        if chars.count % 2 == 1 { chars.insert(UInt8(ascii: "0"), at: 0) }
        var i = 0
        while i < chars.count {
            let hi = hexVal(chars[i]), lo = hexVal(chars[i + 1])
            out.append(hi << 4 | lo)
            i += 2
        }
        return out
    }

    private static func hexVal(_ c: UInt8) -> UInt8 {
        switch c {
        case 48...57: return c - 48
        case 65...70: return c - 55
        case 97...102: return c - 87
        default: return 0
        }
    }

    /// Büyük uçlu baytlar (≤ 256) → uzuvlar
    static func fromBytesBE(_ bytes: [UInt8]) -> [UInt32]? {
        if bytes.count > limbCount * 4 { return nil }
        var limbs = [UInt32](repeating: 0, count: limbCount)
        var bi = bytes.count - 1
        var limb = 0
        while bi >= 0 {
            var v: UInt32 = 0
            for k in 0..<4 where bi - k >= 0 {
                v |= UInt32(bytes[bi - k]) << (8 * UInt32(k))
            }
            limbs[limb] = v
            limb += 1
            bi -= 4
        }
        return limbs
    }

    /// Uzuvlar → 256 bayt, büyük uçlu, başı sıfırla doldurulmuş
    static func toBytesBE(_ limbs: [UInt32]) -> [UInt8] {
        var out = [UInt8](repeating: 0, count: limbCount * 4)
        for i in 0..<limbCount {
            let v = limbs[i]
            let base = (limbCount - 1 - i) * 4
            out[base] = UInt8(v >> 24 & 0xFF)
            out[base + 1] = UInt8(v >> 16 & 0xFF)
            out[base + 2] = UInt8(v >> 8 & 0xFF)
            out[base + 3] = UInt8(v & 0xFF)
        }
        return out
    }

    // MARK: - Temel işlemler

    /// a ? b  → -1, 0, 1
    static func compare(_ a: [UInt32], _ b: [UInt32]) -> Int {
        var i = limbCount - 1
        while i >= 0 {
            if a[i] != b[i] { return a[i] < b[i] ? -1 : 1 }
            i -= 1
        }
        return 0
    }

    /// a - b (a ≥ b varsayılır)
    static func sub(_ a: [UInt32], _ b: [UInt32]) -> [UInt32] {
        var r = [UInt32](repeating: 0, count: limbCount)
        var borrow: UInt64 = 0
        for i in 0..<limbCount {
            let d = UInt64(a[i]) &- UInt64(b[i]) &- borrow
            r[i] = UInt32(truncatingIfNeeded: d)
            borrow = (d >> 63) & 1
        }
        return r
    }

    /// x < p için 2x mod p
    static func modDouble(_ x: [UInt32]) -> [UInt32] {
        var r = [UInt32](repeating: 0, count: limbCount)
        var carry: UInt32 = 0
        for i in 0..<limbCount {
            r[i] = (x[i] << 1) | carry
            carry = x[i] >> 31
        }
        if carry == 1 || compare(r, p) >= 0 {
            // 2^2048 taşması varsa da p çıkarmak doğru sonucu verir (mod 2^2048 aritmetik)
            return sub(r, p)
        }
        return r
    }

    /// x mod p (x < 2^2048 < 2p olduğundan tek çıkarma yeter)
    static func reduce(_ x: [UInt32]) -> [UInt32] {
        return compare(x, p) >= 0 ? sub(x, p) : x
    }

    // MARK: - Montgomery

    /// a·b·R^-1 mod p (a, b < p)
    static func montMul(_ a: [UInt32], _ b: [UInt32]) -> [UInt32] {
        let s = limbCount
        var t = [UInt32](repeating: 0, count: s + 2)
        let n = p
        a.withUnsafeBufferPointer { ap in
            b.withUnsafeBufferPointer { bp in
                n.withUnsafeBufferPointer { np in
                    t.withUnsafeMutableBufferPointer { tp in
                        for i in 0..<s {
                            var c: UInt64 = 0
                            let bi = UInt64(bp[i])
                            for j in 0..<s {
                                let v = UInt64(tp[j]) + UInt64(ap[j]) * bi + c
                                tp[j] = UInt32(truncatingIfNeeded: v)
                                c = v >> 32
                            }
                            var v = UInt64(tp[s]) + c
                            tp[s] = UInt32(truncatingIfNeeded: v)
                            tp[s + 1] = UInt32(truncatingIfNeeded: v >> 32)

                            let m = UInt64(tp[0] &* n0inv)
                            v = UInt64(tp[0]) + m * UInt64(np[0])
                            c = v >> 32
                            for j in 1..<s {
                                v = UInt64(tp[j]) + m * UInt64(np[j]) + c
                                tp[j - 1] = UInt32(truncatingIfNeeded: v)
                                c = v >> 32
                            }
                            v = UInt64(tp[s]) + c
                            tp[s - 1] = UInt32(truncatingIfNeeded: v)
                            tp[s] = tp[s + 1] &+ UInt32(truncatingIfNeeded: v >> 32)
                        }
                    }
                }
            }
        }
        var r = Array(t[0..<s])
        if t[s] != 0 || compare(r, p) >= 0 { r = sub(r, p) }
        return r
    }

    static func toMont(_ x: [UInt32]) -> [UInt32] { montMul(x, r2) }
    static func fromMont(_ x: [UInt32]) -> [UInt32] { montMul(x, one) }

    /// base^exp mod p; exp büyük uçlu baytlar
    static func modPow(_ base: [UInt32], _ expBE: [UInt8]) -> [UInt32] {
        let bm = toMont(reduce(base))
        var acc = toMont(one)
        for byte in expBE {
            for bit in stride(from: 7, through: 0, by: -1) {
                acc = montMul(acc, acc)
                if (byte >> UInt8(bit)) & 1 == 1 { acc = montMul(acc, bm) }
            }
        }
        return fromMont(acc)
    }

    static func modSquare(_ x: [UInt32]) -> [UInt32] {
        let m = toMont(reduce(x))
        return fromMont(montMul(m, m))
    }

    static func isLE1(_ x: [UInt32]) -> Bool {
        for i in 1..<limbCount where x[i] != 0 { return false }
        return x[0] <= 1
    }
}
