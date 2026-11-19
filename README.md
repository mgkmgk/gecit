# Geçit

**Geçit**, yan yana duran Windows ve macOS bilgisayarlar arasında **tek fare, tek klavye ve ortak pano** kullanmanı sağlayan hafif, sıfır gecikmeli bir yazılımsal KVM uygulamasıdır.

## Özellikler
- **Kenardan Geçiş (Edge Switching):** Windows ekranının sağ (veya seçtiğin sol/üst/alt) kenarına fareyi götürdüğünde imleç doğrudan Mac ekranına geçer.
- **Fare + Klavye Aktarımı:** Hareket, sol/sağ/orta tıklama, sürükle-bırak, çift tıklama, kaydırma tekerleği ve klavye aktarımı.
- **Akıllı `Ctrl ↔ Cmd` Eşleme:** Windows'ta `Ctrl+C / Ctrl+V` yaptığında Mac'te `Cmd+C / Cmd+V` olarak çalışır.
- **Ortak Pano (Clipboard Sync):** Windows'ta kopyaladığın metni Mac'te, Mac'te kopyaladığını Windows'ta anında yapıştırabilirsin.
- **Otomatik Yerel Ağ Keşfi + PIN Güvenliği:** Aynı Wi-Fi/Ethernet ağındaki cihazları otomatik bulur, 4 haneli PIN ile güvenli eşleşir.
- **Acil Kurtarma Kısayolu:** `Ctrl + Alt + Esc` ile kontrolü anında Windows'a geri alabilirsin.

---

## Kurulum ve Çalıştırma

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
1. Windows'ta **Geçit** otomatik olarak **Ana PC (Sunucu)** modunda açılır ve 4 haneli bir **PIN** gösterir.
2. Mac'te **Geçit** otomatik olarak **Uzak PC (İstemci)** modunda açılır ve Windows bilgisayarını listede bulur.
3. Listeden Windows bilgisayarını seç, PIN kodunu gir ve **Bağlan**'a tıkla.
4. Fareyi Windows ekranının sağ kenarından geçir — artık Mac'i yönetiyorsun!
