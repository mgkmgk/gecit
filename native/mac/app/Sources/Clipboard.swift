// Geçit — ortak pano: metin ve görsel (PNG). NSPasteboard.changeCount ile 700 ms yoklama.

import AppKit
import CryptoKit

let MAX_CLIP_CHARS = 200_000
let MAX_BLOB_BYTES = 16 * 1024 * 1024

final class ClipboardWatcher {
    var onText: ((String) -> Void)?
    var onImage: ((Data) -> Void)?
    /// Panoda tek bir dosya var (Finder'da Cmd+C)
    var onFile: ((URL) -> Void)?

    private let pb = NSPasteboard.general
    private var lastChange: Int
    private var lastText = ""
    private var lastImageHash = Data()
    private var lastFileKey = ""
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

        // Finder dosya kopyalayınca panoya dosya adını metin olarak da koyar: dosya URL'si varsa
        // metin yerine dosya gider (pano önceliği metin → dosya → görsel bu istisnayla)
        let urls = (pb.readObjects(forClasses: [NSURL.self],
                                   options: [.urlReadingFileURLsOnly: true]) as? [URL]) ?? []
        if !urls.isEmpty {
            // Klasör, çoklu seçim ve 16 MiB'den büyük dosya gönderilmez (adı da gönderilmez)
            guard urls.count == 1, let key = Self.fileKey(urls[0]) else { return }
            if key != lastFileKey {
                lastFileKey = key
                onFile?(urls[0])
            }
            return
        }

        if let s = pb.string(forType: .string), !s.isEmpty {
            if s != lastText && s.utf16.count <= MAX_CLIP_CHARS {
                lastText = s
                onText?(s)
            }
            return
        }
        // PNG doğrudan varsa çözme gerekmez; yoksa (TIFF vb.) dönüştürme arka planda yapılır
        if let png = pb.data(forType: .png) {
            offerImage(png, change: cc)
        } else if let raw = pb.data(forType: .tiff) {
            DispatchQueue.global(qos: .utility).async { [weak self] in
                let png = NSBitmapImageRep(data: raw)?.representation(using: .png, properties: [:])
                DispatchQueue.main.async { if let png = png { self?.offerImage(png, change: cc) } }
            }
        }
    }

    private func offerImage(_ png: Data, change: Int) {
        // Dönüştürme sürerken pano yeniden değiştiyse eski görseli gönderme
        guard change == pb.changeCount, png.count <= MAX_BLOB_BYTES else { return }
        let h = Data(SHA256.hash(data: png))
        if h != lastImageHash {
            lastImageHash = h
            onImage?(png)
        }
    }

    /// Düzenli dosya ve ≤ 16 MiB ise yol + boyut + değişiklik zamanı anahtarı
    static func fileKey(_ url: URL) -> String? {
        guard let v = try? url.resourceValues(forKeys: [.isRegularFileKey, .fileSizeKey, .contentModificationDateKey]),
              v.isRegularFile == true, let size = v.fileSize, size > 0, size <= MAX_BLOB_BYTES else { return nil }
        return "\(url.path)|\(size)|\(v.contentModificationDate?.timeIntervalSince1970 ?? 0)"
    }

    func writeFile(_ url: URL) {
        lastFileKey = Self.fileKey(url) ?? ""
        pb.clearContents()
        pb.writeObjects([url as NSURL])
        lastChange = pb.changeCount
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
        // Yalnızca PNG yazılır: çözme yok, ana iş parçacığı donmaz (macOS uygulamaları PNG okur)
        let item = NSPasteboardItem()
        item.setData(png, forType: .png)
        pb.writeObjects([item])
        lastChange = pb.changeCount
    }
}
