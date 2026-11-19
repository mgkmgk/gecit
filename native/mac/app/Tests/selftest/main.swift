import Foundation
import CryptoKit
// Kripto öz-sınaması: aynı girdilerle Node (test/swift-vectors.js değil, satır içi) çıktısıyla karşılaştırılır
let pin = CommandLine.arguments.count > 1 ? CommandLine.arguments[1] : "012345"
let privHex = "8" + String(repeating: "1f", count: 31) + "3"
let priv = ModP14.hexToBytes(privHex)
let g = GecitCrypto.spekeGenerator(pin: pin)
print("g=" + GecitCrypto.b64(ModP14.toBytesBE(g)))
print("pub=" + GecitCrypto.b64(ModP14.toBytesBE(ModP14.modPow(g, priv))))
let t = GecitCrypto.transcript(mode: "pair", idC: "a\"b\\c\u{1}ı", idH: "h", nc: "nc", nh: "nh", ephC: "e1", ephH: "e2", spkC: "", spkH: "")
print("tr=" + GecitCrypto.b64(t))
let k = GecitCrypto.deriveKeys(ecdh: [UInt8](repeating: 7, count: 32), auth: [UInt8](repeating: 9, count: 256), transcript: t)
print("mac=" + GecitCrypto.b64(GecitCrypto.confirmMac(k, label: "client", transcript: t)))
let f = try! GecitCrypto.seal(Data("{\"t\":\"ping\"}".utf8), key: k.c2h, counter: 5)
print("frame=" + f.base64EncodedString())
let start = Date(); _ = GecitCrypto.spekeKeyPair(pin: pin); print("ms=\(Int(Date().timeIntervalSince(start)*1000))")
