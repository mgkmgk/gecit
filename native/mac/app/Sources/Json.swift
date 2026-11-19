// Geçit — sıralı JSON değeri ve JavaScript JSON.stringify ile bayt bayt aynı yazıcı
//
// JSONSerialization anahtar sırasını ve kaçış biçimini garanti etmez; el sıkışması
// transcript'i için çıktının JS ile birebir aynı olması gerekir.

import Foundation

indirect enum JV {
    case str(String)
    case int(Int64)
    case dbl(Double)
    case bool(Bool)
    case null
    case arr([JV])
    case obj([(String, JV)])

    func encoded() -> String {
        var out = ""
        write(into: &out)
        return out
    }

    func write(into out: inout String) {
        switch self {
        case .str(let s): JV.quote(s, into: &out)
        case .int(let i): out += String(i)
        case .dbl(let d): out += JV.number(d)
        case .bool(let b): out += b ? "true" : "false"
        case .null: out += "null"
        case .arr(let items):
            out += "["
            for (i, v) in items.enumerated() {
                if i > 0 { out += "," }
                v.write(into: &out)
            }
            out += "]"
        case .obj(let pairs):
            out += "{"
            for (i, (k, v)) in pairs.enumerated() {
                if i > 0 { out += "," }
                JV.quote(k, into: &out)
                out += ":"
                v.write(into: &out)
            }
            out += "}"
        }
    }

    /// JSON.stringify sayı biçimi (tam sayılar ondalıksız; sonlu olmayanlar null)
    static func number(_ d: Double) -> String {
        if !d.isFinite { return "null" }
        if d == d.rounded() && abs(d) < 1e15 { return String(Int64(d)) }
        return String(d)
    }

    /// JSON.stringify dizgi kaçışı: ", \, \b \f \n \r \t, diğer < 0x20 → \u00xx (küçük harf),
    /// eşsiz vekil (lone surrogate) → \udxxx. Diğer her şey olduğu gibi (UTF-8).
    static func quote(_ s: String, into out: inout String) {
        out += "\""
        let units = Array(s.utf16)
        var i = 0
        while i < units.count {
            let u = units[i]
            switch u {
            case 0x22: out += "\\\""
            case 0x5C: out += "\\\\"
            case 0x08: out += "\\b"
            case 0x0C: out += "\\f"
            case 0x0A: out += "\\n"
            case 0x0D: out += "\\r"
            case 0x09: out += "\\t"
            case 0x00..<0x20:
                out += String(format: "\\u%04x", u)
            case 0xD800...0xDBFF:
                if i + 1 < units.count, (0xDC00...0xDFFF).contains(units[i + 1]) {
                    out += String(utf16CodeUnits: [u, units[i + 1]], count: 2)
                    i += 1
                } else {
                    out += String(format: "\\u%04x", u)
                }
            case 0xDC00...0xDFFF:
                out += String(format: "\\u%04x", u)
            default:
                out += String(utf16CodeUnits: [u], count: 1)
            }
            i += 1
        }
        out += "\""
    }
}

/// Gelen JSON'dan güvenli alan okuma
struct Msg {
    let raw: [String: Any]

    init?(data: Data) {
        guard let obj = try? JSONSerialization.jsonObject(with: data, options: []),
              let dict = obj as? [String: Any] else { return nil }
        raw = dict
    }

    var t: String? { str("t") }

    func str(_ k: String) -> String? { raw[k] as? String }

    /// Sayı (bool değil)
    func num(_ k: String) -> Double? {
        guard let n = raw[k] as? NSNumber else { return nil }
        if CFGetTypeID(n) == CFBooleanGetTypeID() { return nil }
        let d = n.doubleValue
        return d.isFinite ? d : nil
    }

    func int(_ k: String, _ lo: Int, _ hi: Int) -> Int {
        guard let d = num(k) else { return 0 }
        let v = Int(d.rounded(.towardZero))
        return min(hi, max(lo, v))
    }

    func obj(_ k: String) -> [String: Any]? { raw[k] as? [String: Any] }
}
