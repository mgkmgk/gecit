# macOS istemcisi — devir notu (20.11)

Bu not, Geçit macOS işini yeni oturumda sürdürmek içindir. Kod: `native/mac/app/` (Swift, AppKit, CryptoKit; harici kütüphane yok).
İş bölümü: `native/mac/` bu oturumun; `src/`, `docs/PROTOKOL.md`, `test/`, `native/win/` Windows oturumunun ("Murat Hoca projesi indir", Remote Control). Göndermeden önce `git pull --rebase origin yerel-uygulama`. Kullanıcı onayı olmadan push yok.

## Durum
- Dal `yerel-uygulama`, GitHub ile eşit. Sürüm 2.1.1.
- Kurulu: `/Applications/Geçit.app` 2.1.1 (yapı 22, ad-hoc imza), disk görüntüsünden AppMover ile kuruldu (eski kopyayı kapatıp değiştirdi, görüntüyü çıkardı: çalıştı). Windows ROBOTIK1-DELL (192.168.1.109) ile eşleşmiş. Erişilebilirlik: eski kayıt `tccutil reset` ile silindi, kullanıcı Geçit'i listeye elle ekliyordu; verildiği DOĞRULANMADI.
- Yapı 17'de onarım damgası olmadığı için 2.1.0 → 2.1.1 geçişinde AccessibilityRepair devreye girmedi (beklenen); damga artık kayıtlı, sonraki güncellemede denenecek. Sıfırlamadan sonra "İzin Ver" Geçit'i listeye kendiliğinden eklemedi, + ile elle eklemek gerekti.
- Derleme: `./build.sh` (uygulama), `./build.sh --dmg` (kurulum dosyası). `GECIT_SIGN_ID` = imza kimliği, `GECIT_NOTARY_PROFILE` = notarytool profil adı (verilirse Apple onayı + staple).

## 2.1.0'da yapılanlar
- Pencere Windows `MainForm.cs` ile aynı tasarım (`Sources/Window.swift`).
- İlk açılışta Erişilebilirlik kurulum katmanı; izin 1 sn'de bir denetlenir, kendiliğinden kapanır.
- Disk görüntüsünden açılınca kendini `/Applications`'a kurar, eski kopyayı kapatıp çöpe atar (`Sources/AppMover.swift`).
- İzin yokken gelen `enter` hemen `return` ile geri verilir (imleç Mac'te mahsur kalmaz).
- İlk kurulumda açılışta başlat açık (Windows varsayılanı gibi).
- Sürüm değiştiyse ve izin yoksa eski TCC kaydı `tccutil reset` ile silinir (`AccessibilityRepair`, açılışta, izin sorulmadan önce).
- Görsel sınama: `GECIT_UI_SETUP=1` (kurulum katmanı), `GECIT_UI_TAB=1` (Ayarlar). Sınama örneği ayrı depo ile: `GECIT_STORE=ui GECIT_STORE_FILE=<dosya>`.

## Bekleyen
1. Kullanıcı: Xcode > Settings > Accounts > Manage Certificates > + > Developer ID Application (hesap sahibi gerekir). Şu an yalnız "Apple Development" kimliği var.
2. Kullanıcı: appleid'de uygulamaya özel parola, sonra kendi terminalinde
   `xcrun notarytool store-credentials gecit-noter --apple-id <e-posta> --team-id <takım>` (parolayı kullanıcı girer).
3. Sonra: `GECIT_SIGN_ID="Developer ID Application: …" GECIT_NOTARY_PROFILE=gecit-noter ./build.sh --dmg`, kur, izni bir kez ver; sonraki güncellemelerde izin kalmalı. Doğrula.
4. Denendi (20.11, yapı 17, kullanıcı elle, ROBOTIK1-DELL ile): kenar geçişi, Türkçe karakter, AltGr @, Ctrl+Alt+ok, Ctrl+Alt+Esc — hepsi çalıştı. Günlükte kopma ya da hata yok (günlük geçişleri/tuşları yazmaz, yalnız bağlantı olaylarını).
   Denenmedi: AppMover'ın eski kopyayı değiştirmesi, AccessibilityRepair'in gerçek güncellemede çalışması, arm64 dilimi (bu Mac Intel).
5. Bilinen sınır: imleç yalnız ana ekranda (ikinci ekran yok).
6. Ekran uyandırma (20.11): `Input.swift` girdi geldikçe `IOPMAssertionDeclareUserActivity` çağırıyor (en çok 2 sn'de bir, `enter`'da hemen). Sürüm 2.1.1, commit 35aa391, `yerel-uygulama`'ya gönderildi (`main`'e gönderilmedi). Kuruldu (yapı 22). Düzenek ayrı bir deneme programıyla doğrulandı (`pmset -g assertions` → UserIsActive); uykudaki ekranın gerçekten uyandığı ve kilit ekranında parolanın Windows klavyesinden yazılabildiği denenmedi. Prizdeyken sistem uykusunu engelleme (PreventUserIdleSystemSleep) yapılmadı, kullanıcı kararı.
7. GitHub v2.1.0 sürüm sayfasına `Gecit-2.1.0.dmg` yüklendi, not ve SHA-256 düzeltildi. 2.1.1 için sürüm sayfası yok; önce kurulup uyanma denenmeli.
