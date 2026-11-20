# Geçit

**Geçit**, yan yana duran Windows ve macOS bilgisayarlar arasında **tek fare, tek klavye ve ortak pano** kullanmanı sağlayan hafif bir yazılımsal KVM uygulamasıdır.

İki tarafta da işletim sisteminin kendi araçlarıyla yazılmış yerel bir uygulama çalışır: Windows'ta C#, macOS'ta Swift. Çalışırken harici hiçbir şey gerekmez.

| | Windows | macOS |
|---|---|---|
| Rol | Sunucu (fare ve klavyenin sahibi) | İstemci |
| Kaynak | `native/win/app/` (C#, .NET Framework 4.8, WinForms) | `native/mac/app/` (Swift, AppKit, CryptoKit) |
| Paket | `GecitKurulum.exe`, ~125 KB | `Gecit-<sürüm>.dmg`, ~465 KB (universal) |
| Gereksinim | Windows 10 / 11 | macOS 12 ve üstü |

## Özellikler
- **Kenardan geçiş:** Fareyi Windows ekranının seçtiğin kenarına götürdüğünde imleç Mac ekranına geçer; geldiğin kenardan geri döner.
- **Fare ve klavye aktarımı:** Hareket, tıklama, sürükle-bırak, kaydırma tekerleği ve klavye.
- **Klavye düzeni uyumu:** Windows hangi karakteri yazacaksa Mac'e o karakter gider (Türkçe Q, AltGr dahil).
- **`Ctrl ↔ Cmd` eşleme:** Windows'taki `Ctrl+C / Ctrl+V`, Mac'te `Cmd+C / Cmd+V` olarak çalışır.
- **Ortak pano:** Metin, görsel (ekran görüntüsü dahil) ve tek dosya (16 MiB'a kadar) iki yönde eşitlenir. Mac'te alınan ekran görüntüsü Windows'ta `Ctrl+V` ile yapıştırılır; tersi de geçerlidir.
- **Serbest ekran yerleşimi:** Uzak ekranı sürükleyerek istediğin kenara ve hizaya bırak. İmleç iki ekran arasında doğru yükseklikten geçer.
- **Hatırlanan cihazlar:** PIN yalnızca ilk eşleşmede sorulur; sonraki açılışlarda kendiliğinden bağlanır. "Unut" ile silinir.
- **Kısayollar:** `Ctrl + Alt + ok tuşu` (uzak ekranın yönü) ile geç, ters okla geri dön. `Ctrl + Alt + Esc` kontrolü her durumda Windows'a geri alır.
- **Yanlışlıkla geçişi önleme:** Pencere sürüklerken, ekran köşelerinde ve tam ekran uygulama öndeyken geçmez.
- **Tepsi / menü çubuğu:** Pencere kapatılınca simge olarak çalışmaya devam eder; bilgisayar açılınca arka planda başlar.

## Güvenlik
- **Şifreli kanal:** Tuşlar, fare ve pano AES-256-GCM ile şifrelenir; her bağlantıda geçici X25519 anahtar değişimi yapılır.
- **PIN ağda gönderilmez:** İlk eşleşme SPEKE (parola doğrulamalı anahtar değişimi) ile yapılır; ağı dinleyen biri PIN'i deneyerek bulamaz. 5 hatalı denemede PIN yenilenir ve eşleşme 60 sn kilitlenir.
- **Yalnızca yerel ağ:** Yerel ağ dışından gelen bağlantılar reddedilir. Kimliği doğrulanmamış bağlantı etkin oturumu etkileyemez.
- **Harici bağımlılık yok:** Yalnızca işletim sisteminin kendi kütüphaneleri kullanılır. Hatırlama anahtarları işletim sisteminin kasasıyla (Windows DPAPI / macOS Anahtar Zinciri) korunur.
- **Gelen dosyalar açılmaz:** Karşıdan gelen dosya yalnızca ayrı bir klasöre yazılır ve panoya konur; adı temizlenir, hiçbir zaman çalıştırılmaz.
- **Günlük:** `%LOCALAPPDATA%\Gecit\gecit.log`; pano içeriği ve tuşlar asla yazılmaz.

## Kurulum

### Windows (sunucu)
1. `GecitKurulum.exe`'yi çalıştır. Yönetici yetkisi istemez; yalnızca bu kullanıcı için kurar.
2. Windows Güvenlik Duvarı izin sorarsa **Özel ağlar** için izin ver (UDP `45889` keşif, TCP `45890` veri).
3. Kaldırmak için: Ayarlar → Uygulamalar → Geçit.

### macOS (istemci)
1. `Gecit-<sürüm>.dmg`'yi aç, Geçit'i Uygulamalar'a sürükle.
2. İlk açılışta Geçit'e sağ tıkla → **Aç** (paket Apple Developer ID ile imzalı değildir).
3. **Sistem Ayarları → Gizlilik ve Güvenlik → Erişilebilirlik** bölümünden Geçit'e izin ver; yerel ağ izni sorarsa izin ver.

Ayrıntı: [native/mac/app/BENIOKU.txt](native/mac/app/BENIOKU.txt).

### Eşleştirme
1. Windows'ta Geçit penceresi 6 haneli bir **PIN** gösterir.
2. Mac'te menü çubuğundaki Geçit simgesi → **Geçit'i Aç**; listeden Windows bilgisayarını seç, PIN'i gir, **Bağlan**'a bas. Bu yalnızca ilk seferde gerekir.
3. Windows'ta **Ekran Yerleşimi** bölümünde Mac ekranını masandaki gerçek konumuna sürükle.
4. Fareyi o kenardan geçir.

## Kaynaktan derleme

| | Komut | Çıktı |
|---|---|---|
| Windows | `pwsh native/win/app/paketle.ps1` (.NET SDK gerekir) | `dist/windows/` |
| macOS | `native/mac/app/build.sh --dmg` (Xcode komut satırı araçları gerekir) | `native/mac/app/dist/` |

## Depo düzeni
- `native/win/app/` — Windows uygulaması.
- `native/mac/app/` — macOS uygulaması.
- `docs/PROTOKOL.md` — iki uygulamanın konuştuğu kablo protokolü (v2).
- `docs/YEREL-PLAN.md` — iş bölümü, durum ve bilinen sınırlar.
- `src/`, `test/` — protokolün Node ile yazılmış başvuru uygulaması ve sınama araçları. Yalnızca geliştirirken kullanılır; Node'un yerleşik modülleri dışında bir şey gerektirmez, uygulamalarla birlikte dağıtılmaz.

Sınamalar: `node test/net-test.js src/network.js`, `pwsh test/clip-image-test.ps1 -Exe <Gecit.exe>`, `pwsh test/ui-test.ps1 -Exe <Gecit.exe>`.

## Geçmiş
Geçit ilk olarak Electron ile yazılmıştı (özgün proje: [mgkmgk/gecit](https://github.com/mgkmgk/gecit)). 2.0.0 sürümüyle Electron tümüyle kaldırıldı; Electron sürümünün son hâli git geçmişinde, `3f74719` commit'inde durur.
