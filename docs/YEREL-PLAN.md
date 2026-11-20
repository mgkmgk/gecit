# Yerel Uygulamaya Geçiş Planı

Hedef: Electron'u kaldırmak. Windows'ta C#, macOS'ta Swift ile yazılmış, 1 MB'ın altında,
ek kurulum gerektirmeyen tepsi / menü çubuğu uygulamaları.

**Durum (2026-11-20): Electron depodan kaldırıldı.** Electron uygulaması (`src/main.js`,
`src/renderer/`, eski `GecitWinAgent.cs` / `GecitMacAgent.swift` ajanları) silindi; son hâli git
geçmişinde `3f74719` commit'inde durur. `src/` altında yalnızca protokolün Node başvuru
uygulaması (`network.js`, `blob.js`, `protocol.js`) kaldı: `test/` araçları bunu kullanır,
Node'un yerleşik modülleri dışında bir şey gerektirmez ve uygulamalarla dağıtılmaz.
Kablo protokolü değişmedi (bkz. [PROTOKOL.md](PROTOKOL.md)).

Aşağıdaki "gereksinimler" bölümleri geçiş sırasında yazıldı ve tarihçe olarak duruyor;
güncel durum için "Durum" ve "Bilinen sınırlar" bölümlerine bakın.

## Kapsam (1. aşama)

- Windows uygulaması yalnızca **sunucu** (fare/klavyenin sahibi) rolündedir.
- macOS uygulaması yalnızca **istemci** rolündedir.
- Rollerin tersine çevrilmesi (Mac sunucu, Windows istemci) sonraki aşamadır.

## İş bölümü

| | Windows oturumu | Mac oturumu |
|---|---|---|
| Klasör | `native/win/app/` | `native/mac/app/` |
| Dil / araç | C#, .NET Framework 4.8, WinForms | Swift, AppKit/SwiftUI, CryptoKit, `swiftc` |
| Rol | sunucu | istemci |
| Dal | `yerel-uygulama` | `yerel-uygulama` |

Kurallar:
- Herkes **yalnızca kendi klasörüne** yazar. `src/`, `docs/PROTOKOL.md` ve `test/` ortak alandır:
  değişiklik gerekiyorsa önce diğer tarafa haber verilir (kullanıcı üzerinden).
- Göndermeden önce `git pull --rebase origin yerel-uygulama`.
- Çalışma zamanında harici bağımlılık yok: yalnızca işletim sisteminin kendi kütüphaneleri.

## macOS uygulaması için gereksinimler

Mevcut `native/mac/GecitMacAgent.swift` (girdi enjeksiyonu) uygulamanın içine alınır;
ayrı süreç ve stdin protokolü kalkar.

1. **Ağ (istemci tarafı)** — PROTOKOL.md §1, §2, §5:
   UDP keşif, TCP bağlantı, el sıkışması (`pair` ve `trusted`), AES-256-GCM çerçeveler, ping.
   - X25519, HKDF, HMAC, AES-GCM: CryptoKit.
   - SPEKE için 2048 bit `modPow` gerekir; macOS'ta hazır büyük sayı API'si yok, küçük bir
     sabit genişlikli büyük sayı (32 bit uzuv) yazılmalı. `MODP14` sabiti `src/network.js` içinde.
   - `eph` alanı DER SPKI'dir (12 bayt önek + 32 bayt ham anahtar).
   - `transcript` JSON'u `JSON.stringify` ile bayt bayt aynı olmalı (boşluksuz).
2. **Girdi** — §3: `enter`, `leave`, `mm`, `mb`, `mw`, `kb` (+`c` metni), kenardan dönüşte `return`.
   Mevcut motorun davranışı aynen korunur.
3. **Bildirimler** — bağlanınca `info` (`screen`, `kb`), pano için `clip` (iki yön, 700 ms yoklama).
4. **Saklama** — cihaz kimliği ve `sunucu id → anahtar` Anahtar Zinciri'nde.
5. **Arayüz** — menü çubuğu simgesi; pencere: sunucu listesi, IP + PIN ile eşleşme, hatırlanan
   sunucular ("Unut"), yerleşim gösterimi (salt okunur), Erişilebilirlik izni uyarısı.
   Ayarlar: açılışta başlat, Dock'ta göster (varsayılan kapalı), ortak pano.
6. **Paket** — `swiftc` ile derlenen `.app` (Info.plist'te `LSUIElement`), derleme betiği
   `native/mac/app/build.sh`.

Sınama: Windows'taki Electron sunucusu çalışıyor; gerçek bağlantı onunla denenir.
Ağ katmanı ayrıca `node test/interop-host.js` ile yerelde sınanabilir.

## Windows uygulaması için gereksinimler

Mevcut `native/win/GecitWinAgent.cs` (fare/klavye kancaları) uygulamanın içine alınır.

1. Ağ (sunucu tarafı), 2. kancalar + klavye düzeni çevirisi, 3. serbest ekran yerleşimi,
4. tepsi simgesi, sabit boyutlu pencere, açılışta başlat, 5. ayarlar ve hatırlanan cihazlar (DPAPI).

Sınama: `node test/interop-client.js 127.0.0.1 <port> <pin>` ve gerçek Mac (Electron istemci).

## Durum

Bu bölümü her oturum kendi satırı için günceller.

- **Windows:** sürüm 2.1.1 — `native/win/app/`, tek dosya ~125 KB, .NET Framework 4.8.
  (2.1.0 ve 2.1.1, 2.0.0 ile aynı koddur; sürüm numarası macOS uygulamasıyla eşitlendi.)
  - Paket: `pwsh native/win/app/paketle.ps1` → `dist/windows/` (`GecitKurulum.exe`, `Gecit.exe`,
    `SHA256.txt`, `OKUBENI.txt`). Kurulum programı uygulamanın kendisidir (harici araç yok).
  - Özellikler: şifreli sunucu, hatırlanan cihazlar, serbest ekran yerleşimi, klavye düzeni
    çevirisi, metin + görsel pano, sürükleme/köşe/tam ekran korumaları, tepsi, açılışta başlat,
    kurulum/kaldırma, günlük dosyası.
  - Otomatik sınamalar: `test/clip-image-test.ps1` (pano, 13/13), `test/ui-test.ps1` (arayüz, 19/19),
    kur–doğrula–kaldır döngüsü (15/15), `node test/net-test.js src/network.js` (19/19).
  - Gerçek Mac (Electron istemci) ile doğrulandı: eşleşme, PIN'siz yeniden bağlanma, PC→Mac metin.
  - Henüz sınanmadı: gerçek kullanıcıyla fare/klavye aktarımı (motor yapay girdiyi yok sayar),
    tepsi menüsü, tam ekran / köşe korumalarının gerçek kullanımı.
  - Sınama ortamı: `GECIT_PORT`, `GECIT_DATA_DIR`, `GECIT_DEBUG=1`.
  - Gerçek Mac'in Swift uygulamasıyla doğrulandı (2026-11-20): eşleşme, PIN'siz yeniden bağlanma,
    metin, görsel ve dosya panosu iki yönde (özetler aynı).
  - Bağımsız kod denetimi yapıldı; bulgular düzeltildi (takılı girdi, düğme bırakma, oturum
    değişimi, depo, pano sınırları, kaldırma komutu).
- **macOS:** sürüm 2.1.1 (ayrıntı: [native/mac/DEVIR.md](../native/mac/DEVIR.md)) — `native/mac/app/` (Swift, AppKit, CryptoKit), yalnız istemci.
  - Paket: `native/mac/app/build.sh --dmg` → `native/mac/app/dist/Gecit-<sürüm>.dmg` (universal,
    ad-hoc imza). Aşağıdaki doğrulamalar 2.0.0 ile yapıldı.
  - Doğrulandı: kripto Node ile bayt bayt aynı; JS sunucu ve gerçek Windows sunucusuyla eşleşme,
    yeniden bağlanma, metin/görsel/dosya panosu iki yönde; ad temizleme 19/19.
  - Sınanmadı: fare/klavye enjeksiyonu, Erişilebilirlik istek akışı, Anahtar Zinciri deposu,
    arm64 dilimi, Finder'dan açılış.

## Bilinen sınırlar ve sonraki adımlar

- Fare/klavye aktarımı iki yerel uygulama arasında henüz gerçek kullanıcıyla sınanmadı.
- **Mac uyurken geçiş (2026-11-20, macOS 2.1.1'de düzeltildi, gerçek uykuda doğrulanmadı):**
  Mac'in ekranı uykudayken Windows'tan geçilince ekran uyanmıyordu. Neden: `Input.swift` girdiyi
  `CGEvent.post` ile veriyor; macOS yapay olayları kullanıcı etkinliği saymaz, ekranı uyandırmaz.
  - Düzeltme (commit `35aa391`): `enter` gelince ve girdi sürerken (en çok 2 sn'de bir)
    `IOPMAssertionDeclareUserActivity(..., kIOPMUserActiveLocal, &id)` çağrılır (`IOKit.pwr_mgt`);
    `caffeinate -u` ile aynı düzenek, ekranı uyandırır ve boşta sayacını sıfırlar.
  - Mac tümüyle uyursa (yalnız ekran değil) TCP bağlantısı kopar; Windows geçiş yapmaz ve
    uyandıracak bir yol kalmaz. Seçenek: bağlıyken ve prizdeyken
    `kIOPMAssertionTypePreventUserIdleSystemSleep` tutmak (ekran kapanır, bağlantı yaşar).
  - Sınanmalı: uyanınca kilit ekranı çıkıyorsa parolanın Windows klavyesinden yazılıp yazılamadığı.
- Çok ekran: Mac'te imleç yalnız ana ekranda dolaşır.
- İmza: Windows paketi imzasız (SmartScreen uyarır), Mac paketi ad-hoc imzalı (Gatekeeper uyarır;
  her derlemede Erişilebilirlik izni sıfırlanır). Dağıtım için kod imzalama sertifikaları gerekir.
- Windows güvenlik duvarı kuralı dosya yoluna bağlıdır: kurulan kopya ilk açılışta izin sorar.
- Roller sabit: Windows sunucu, Mac istemci. Tersine çevirme sonraki aşama.
- Pano: tek dosya (16 MiB) ve PNG; klasör, çoklu seçim, zengin metin yok.
