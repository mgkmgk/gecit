// Geçit — ortak pano: metin ve görsel (PNG). NSPasteboard.changeCount ile 700 ms yoklama.

import AppKit
import CryptoKit

let MAX_CLIP_CHARS = 200_000
let MAX_BLOB_BYTES = 16 * 1024 * 1024

final class ClipboardWatcher {
    var onText: ((String) -> Void)?
    var onImage: ((Data) -> Void)?

    private let pb = NSPasteboard.general
    private var lastChange: Int
    private var lastText = ""
    private var lastImageHash = Data()
    private var timer: Timer?

    init() {
        lastChange = pb.changeCount
        lastText = pb.string(forType: .string) ?? ""
    }

    func start() {
        timer = Timer.scheduledTimer(withTimeInterval: 0.7, repeats: true) { [weak self] _ in self?.poll() }
    }

    /// Bağlanınca mevcut içeriği yeniden gönderme; yalnızca değişiklikler gider
    func resetBaseline() {
        lastChange = pb.changeCount
    }

    private func poll() {
        let cc = pb.changeCount
        if cc == lastChange { return }
        lastChange = cc

        if let s = pb.string(forType: .string), !s.isEmpty {
            if s != lastText && s.utf16.count <= MAX_CLIP_CHARS {
                lastText = s
                onText?(s)
            }
            return
        }
        if let png = Self.readPNG(pb) {
            let h = Data(SHA256.hash(data: png))
            if h != lastImageHash && png.count <= MAX_BLOB_BYTES {
                lastImageHash = h
                onImage?(png)
            }
        }
    }

    /// Panodaki görseli PNG olarak oku (PNG doğrudan; TIFF vb. dönüştürülür)
    static func readPNG(_ pb: NSPasteboard) -> Data? {
        if let d = pb.data(forType: .png) { return d }
        if let d = pb.data(forType: .tiff), let rep = NSBitmapImageRep(data: d) {
            return rep.representation(using: .png, properties: [:])
        }
        if let img = NSImage(pasteboard: pb), let tiff = img.tiffRepresentation,
           let rep = NSBitmapImageRep(data: tiff) {
            return rep.representation(using: .png, properties: [:])
        }
        return nil
    }

    func writeText(_ s: String) {
        lastText = s
        pb.clearContents()
        pb.setString(s, forType: .string)
        lastChange = pb.changeCount
    }

    func writePNG(_ png: Data) {
        lastImageHash = Data(SHA256.hash(data: png))
        pb.clearContents()
        let item = NSPasteboardItem()
        item.setData(png, forType: .png)
        // TIFF de koy: bazı eski uygulamalar yalnızca TIFF okur
        if let rep = NSBitmapImageRep(data: png), let tiff = rep.representation(using: .tiff, properties: [:]) {
            item.setData(tiff, forType: .tiff)
        }
        pb.writeObjects([item])
        lastChange = pb.changeCount
    }
}
