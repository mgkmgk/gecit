# Geçit

**Geçit**, yan yana duran Windows ve macOS bilgisayarlar arasında **tek fare, tek klavye ve ortak pano** kullanmanı sağlayan hafif, sıfır gecikmeli bir yazılımsal KVM uygulamasıdır.

## Özellikler
- **Kenardan Geçiş (Edge Switching):** Windows ekranının sağ (veya seçtiğin sol/üst/alt) kenarına fareyi götürdüğünde imleç doğrudan Mac ekranına geçer.
- **Fare + Klavye Aktarımı:** Hareket, sol/sağ/orta tıklama, sürükle-bırak, çift tıklama, kaydırma tekerleği ve klavye aktarımı.
- **Akıllı `Ctrl ↔ Cmd` Eşleme:** Windows'ta `Ctrl+C / Ctrl+V` yaptığında Mac'te `Cmd+C / Cmd+V` olarak çalışır.
- **Ortak Pano (Clipboard Sync):** Windows'ta kopyaladığın metni Mac'te, Mac'te kopyaladığını Windows'ta anında yapıştırabilirsin.
- **Otomatik Yerel Ağ Keşfi + PIN ile Eşleşme:** Aynı Wi-Fi/Ethernet ağındaki cihazları otomatik bulur, 6 haneli PIN ile eşleşir.
- **Hatırlanan Cihazlar:** PIN yalnızca ilk eşleşmede sorulur. Eşleşen cihaz hatırlanır ve sonraki açılışlarda kendiliğinden bağlanır. İstenirse "Unut" ile silinir.
- **Serbest Ekran Yerleşimi:** Uzak ekranı sürükleyerek istediğin kenara ve hizaya bırak (Windows ekran ayarlarındaki gibi). İmleç iki ekran arasında doğru yükseklikten geçer.
- **Sistem Tepsisi + Açılışta Başlat:** Pencere kapatılınca tepside (macOS'ta menü çubuğunda) simge olarak çalışmaya devam eder; bilgisayar açılınca arka planda başlar. macOS'ta Dock simgesi isteğe bağlıdır.
- **Acil Kurtarma Kısayolu:** `Ctrl + Alt + Esc` ile kontrolü anında Windows'a geri alabilirsin.

## Güvenlik
- **Şifreli kanal:** Tuşlar, fare ve pano AES-256-GCM ile şifrelenir; her bağlantıda geçici X25519 anahtar değişimi yapılır.
- **PIN ağda gönderilmez:** İlk eşleşme SPEKE (parola doğrulamalı anahtar değişimi) ile yapılır; ağı dinleyen biri PIN'i deneyerek bulamaz. 5 hatalı denemede PIN yenilenir ve eşleşme 60 sn kilitlenir.
- **Yalnızca yerel ağ:** Yerel ağ dışından gelen bağlantılar reddedilir. Kimliği doğrulanmamış bağlantı etkin oturumu etkileyemez.
- **Harici bağımlılık yok:** Çalışma zamanında yalnızca Electron ve Node'un yerleşik `crypto` modülü kullanılır. Hatırlama anahtarları işletim sisteminin kasasıyla (Windows DPAPI / macOS Anahtar Zinciri) şifrelenir.
- **Sürüm uyumu:** Protokol v2'dir; iki bilgisayarda da aynı (güncel) sürüm çalışmalıdır.

---

## Yerel uygulamalar (Electron'suz)

Geçit, Electron yerine işletim sisteminin kendi araçlarıyla yazılmış yerel uygulamalara taşınıyor.
Çalışırken harici hiçbir şey gerekmez; iki sürüm de aynı protokolü ([docs/PROTOKOL.md](docs/PROTOKOL.md))
konuşur ve Electron sürümüyle karşılıklı çalışır.

| | Windows | macOS |
|---|---|---|
| Kaynak | `native/win/app/` (C#, .NET Framework 4.8) | `native/mac/app/` (Swift, AppKit, CryptoKit) |
| Rol | Sunucu (fare ve klavyenin sahibi) | İstemci |
| Boyut | tek dosya, ~115 KB | — |
| Paket | `pwsh native/win/app/paketle.ps1` → `dist/windows/` | `native/mac/app/build.sh` → `.app` + `.dmg` |

Yerel Windows uygulamasındaki ek özellikler:
- **Görsel pano:** Mac'te alınan ekran görüntüsü Windows'ta `Ctrl+V` ile yapıştırılır; tersi de geçerlidir.
- **Klavye düzeni uyumu:** Windows hangi karakteri yazacaksa Mac'e o karakter gider (Türkçe Q, AltGr dahil).
- **Kısayolla geçiş:** `Ctrl + Alt + ok tuşu` (uzak ekranın yönü) ile geç, ters okla geri dön.
- **Yanlışlıkla geçişi önleme:** Pencere sürüklerken, ekran köşelerinde ve tam ekran uygulama öndeyken geçmez.
- **Kendi kurulum programı:** `GecitKurulum.exe` yönetici yetkisi istemeden kurar; Ayarlar → Uygulamalar'dan kaldırılır.
- **Günlük:** `%LOCALAPPDATA%\Gecit\gecit.log` (pano içeriği ve tuşlar asla yazılmaz).

Sınamalar: `npm run test:net`, `pwsh test/clip-image-test.ps1 -Exe <Gecit.exe>`,
`pwsh test/ui-test.ps1 -Exe <Gecit.exe>`, `npx electron test/electron-clip-test.js`.

---

## Electron sürümü — Kurulum ve Çalıştırma

### 1. Windows Bilgisayarda (Ana PC / Sunucu)
```powershell
npm install
npm run build:win-agent
npm start
```
> **Not:** Windows Güvenlik Duvarı ilk açılışta izin sorarsa **Özel ağlar (Private networks)** için izin verin (Port `45889` UDP keşif ve `45890` TCP veri kanalı kullanılır).

### 2. macOS Bilgisayarda (Uzak PC / İstemci)
Bu proje klasörünü Mac bilgisayarına kopyala ve terminalde şu komutları çalıştır:
```bash
npm install
npm run build:mac-agent
npm start
```
> **macOS İzin Adımı (Tek Seferlik):** Mac'in fare ve klavyesini kontrol edebilmek için **Sistem Ayarları → Gizlilik ve Güvenlik → Erişilebilirlik (Accessibility)** bölümünden **Terminal** (veya **Electron / Geçit**) uygulamasına izin verin.

### 3. Eşleştirme
1. Windows'ta **Geçit** otomatik olarak **Ana PC (Sunucu)** modunda açılır ve 6 haneli bir **PIN** gösterir.
2. Mac'te **Geçit** otomatik olarak **Uzak PC (İstemci)** modunda açılır ve Windows bilgisayarını listede bulur.
3. Listeden Windows bilgisayarını seç, PIN kodunu gir ve **Bağlan**'a tıkla. Bu yalnızca ilk seferde gerekir.
4. Windows'ta **Ekran Yerleşimi** bölümünde Mac ekranını masandaki gerçek konumuna sürükle.
5. Fareyi o kenardan geçir — artık Mac'i yönetiyorsun!
