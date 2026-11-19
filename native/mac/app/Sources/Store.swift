// Geçit — kalıcı depo
// Cihaz kimliği ve hatırlanan sunucular (hatırlama anahtarları) Anahtar Zinciri'nde;
// gizli olmayan ayarlar UserDefaults'ta.

import Foundation
import Security

struct TrustedHost: Codable {
    var name: String
    var platform: String
    var key: String // base64, 32 bayt
    var addedAt: Double
    var lastIp: String
}

struct StoredState: Codable {
    var deviceId: String
    var trusted: [String: TrustedHost]
}

final class Store {
    let service: String
    private let account = "state"

    /// GECIT_STORE ortam değişkeni sınamada ayrı bir depo seçer
    init() {
        let suffix = ProcessInfo.processInfo.environment["GECIT_STORE"].map { "." + $0 } ?? ""
        service = "com.gecit.mac" + suffix
    }

    /// Yalnızca sınama: GECIT_STORE_FILE verilirse Anahtar Zinciri yerine bu dosya (ad-hoc imzalı
    /// her derleme Anahtar Zinciri onay penceresi açacağından otomatik sınamada kullanılır)
    private let testFile = ProcessInfo.processInfo.environment["GECIT_STORE_FILE"].map { URL(fileURLWithPath: $0) }

    func load() -> StoredState {
        if let f = testFile {
            if let data = try? Data(contentsOf: f), let st = try? JSONDecoder().decode(StoredState.self, from: data) {
                return st
            }
            let fresh = StoredState(deviceId: UUID().uuidString.lowercased(), trusted: [:])
            save(fresh)
            return fresh
        }
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
            kSecReturnData as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne,
        ]
        var item: CFTypeRef?
        if SecItemCopyMatching(query as CFDictionary, &item) == errSecSuccess,
           let data = item as? Data,
           let st = try? JSONDecoder().decode(StoredState.self, from: data),
           !st.deviceId.isEmpty, st.deviceId.count <= 64 {
            return st
        }
        let fresh = StoredState(deviceId: UUID().uuidString.lowercased(), trusted: [:])
        save(fresh)
        return fresh
    }

    func save(_ st: StoredState) {
        guard let data = try? JSONEncoder().encode(st) else { return }
        if let f = testFile {
            try? data.write(to: f, options: .atomic)
            return
        }
        let base: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
        ]
        let attrs: [String: Any] = [
            kSecValueData as String: data,
            kSecAttrAccessible as String: kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly,
        ]
        let rc = SecItemUpdate(base as CFDictionary, attrs as CFDictionary)
        if rc == errSecItemNotFound {
            var add = base
            for (k, v) in attrs { add[k] = v }
            add[kSecAttrLabel as String] = "Geçit"
            SecItemAdd(add as CFDictionary, nil)
        }
    }
}

final class Settings {
    private let d = UserDefaults.standard
    private let prefix: String

    init() {
        prefix = ProcessInfo.processInfo.environment["GECIT_STORE"].map { "gecit.\($0)." } ?? "gecit."
        d.register(defaults: [prefix + "clipboardSync": true, prefix + "showInDock": false,
                              prefix + "launchAtLogin": false])
    }

    var clipboardSync: Bool {
        get { d.bool(forKey: prefix + "clipboardSync") }
        set { d.set(newValue, forKey: prefix + "clipboardSync") }
    }
    var showInDock: Bool {
        get { d.bool(forKey: prefix + "showInDock") }
        set { d.set(newValue, forKey: prefix + "showInDock") }
    }
    var launchAtLogin: Bool {
        get { d.bool(forKey: prefix + "launchAtLogin") }
        set { d.set(newValue, forKey: prefix + "launchAtLogin") }
    }
}
