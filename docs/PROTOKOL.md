# Geçit Protokolü v2

Bu belge iki tarafın (Windows sunucu, macOS istemci) uyması gereken kablo protokolünü tanımlar.
**Başvuru uygulaması `src/network.js` dosyasıdır** (Node, yalnızca sınama için; uygulamalarla
dağıtılmaz); bu belgeyle çelişirse kod geçerlidir.
Yerel (C# / Swift) uygulamalar bu protokolü **aynen** uygular; böylece birbirleriyle ve
`test/` altındaki sınama araçlarıyla karşılıklı çalışır.

## 1. Keşif (UDP)

- Her cihaz 2 sn'de bir `255.255.255.255:45889` adresine UDP yayını yapar.
- Yük (UTF-8 JSON, en çok 1024 bayt):
  ```json
  {"app":"gecit","v":2,"id":"<cihaz kimliği>","name":"<ad>","platform":"win32|darwin","role":"host|client","port":45890}
  ```
- Alıcı; kendi `id`'sini, yerel ağ dışı kaynakları ve 1024 bayttan büyük paketleri yok sayar.
  7 sn görülmeyen cihaz listeden düşer.
- `id` kalıcıdır (ilk açılışta üretilen UUID), en çok 64 karakter.
- Yerel ağ = `10/8`, `172.16/12`, `192.168/16`, `169.254/16`, `127/8`.

## 2. Bağlantı (TCP 45890)

Sunucu (`host`) dinler, istemci (`client`) bağlanır. Sunucu yerel ağ dışından gelen bağlantıyı kapatır.
El sıkışması bitene kadar bağlantı "beklemede"dir: etkin oturuma dokunamaz, 10 sn içinde
tamamlanmazsa kapatılır, aynı anda en çok 4 bekleyen bağlantı olur.

### 2.1 El sıkışması (düz metin, satır başına bir JSON, `\n` ile biter, satır ≤ 8192 bayt)

| # | Yön | Mesaj |
|---|-----|-------|
| 1 | İ→S | `{"t":"hello","v":2,"id","name","platform","mode":"pair"\|"trusted","nc","eph","spk"?}` |
| 2 | S→İ | `{"t":"hello_ack","v":2,"id","name","platform","nh","eph","spk"?}` |
| 3 | İ→S | `{"t":"confirm","mac"}` |
| 4 | S→İ | `{"t":"confirm_ok","mac"}` |

Herhangi bir adımda sunucu `{"t":"auth_err","reason":"...","code":"untrusted"?}` gönderip kapatabilir.

Alanlar:
- `nc`, `nh`: 16 rastgele bayt, base64.
- `eph`: geçici X25519 açık anahtarı, **DER SPKI** olarak base64. DER = sabit 12 baytlık önek
  `30 2a 30 05 06 03 2b 65 6e 03 21 00` + 32 baytlık ham açık anahtar (toplam 44 bayt).
- `spk`: yalnızca `mode:"pair"`. SPEKE açık değeri, 256 bayt big-endian, base64.
- `mode`: istemci PIN girdiyse `pair`, hatırlanan sunucuya bağlanıyorsa `trusted`.

### 2.2 SPEKE (yalnızca `pair`)

- `p` = RFC 3526 Grup 14 (2048 bit) asalı.
- `h` = HKDF-SHA512(ikm = PIN'in UTF-8 baytları, salt = boş, info = `"gecit-speke-v2"`, L = 256 bayt)
- `g` = (int_BE(h) mod p)² mod p; `g ≤ 1` ise `g = 4`.
- Gizli üs: 256 bit rastgele, en üst bit 1. Açık değer `g^üs mod p`.
- Ortak sır: `karşı_açık^üs mod p`, **256 bayta sıfırla doldurulmuş** big-endian.
- Karşı açık değer `≤ 1` veya `≥ p−1` ise reddedilir.
- PIN: 6 haneli rakam dizgisi (baştaki sıfırlar korunur).

### 2.3 Anahtar türetme

```
ecdh       = X25519(geçici_gizli, karşı_geçici_açık)                 (32 bayt)
auth       = pair    → SPEKE ortak sırrı (256 bayt)
             trusted → saklanan hatırlama anahtarı (32 bayt)
transcript = SHA-256( UTF-8( JSON ) )
JSON       = ["gecit-v2", mode, idİstemci, idSunucu, nc, nh, ephİ, ephS, spkİ, spkS]
okm        = HKDF-SHA256(ikm = ecdh || auth, salt = transcript, info = "gecit-v2-session", L = 96)
c2h = okm[0..32)   h2c = okm[32..64)   confirm = okm[64..96)
```

- `JSON`, JavaScript `JSON.stringify` çıktısıyla **bayt bayt aynı** olmalıdır: boşluk yok, alanlar
  kabloda gönderildiği dizgilerle aynı (base64 dizgileri yeniden kodlanmaz), `trusted` modda
  `spkİ` ve `spkS` boş dizgidir (`""`).
- `confirm.mac`    = base64( HMAC-SHA256(confirm, `"client"` || transcript) )
- `confirm_ok.mac` = base64( HMAC-SHA256(confirm, `"host"` || transcript) )
- MAC'ler sabit zamanlı karşılaştırılır. İstemci `confirm_ok.mac` yanlışsa bağlantıyı keser.

### 2.4 Şifreli çerçeveler

`confirm_ok` satırından sonra iki yönde de yalnızca ikili çerçeveler akar:

```
[4 bayt big-endian uzunluk N] [şifreli metin (N−16 bayt)] [16 bayt GCM etiketi]
```

- AES-256-GCM, AAD yok. İstemci→sunucu `c2h`, sunucu→istemci `h2c` anahtarı.
- Nonce (12 bayt) = 4 sıfır bayt + 8 bayt big-endian sayaç. Sayaç her yön için 0'dan başlar,
  her çerçevede 1 artar. Sayaç kabloda gönderilmez.
- `16 ≤ N ≤ 1 048 576`. Çözülemeyen çerçeve → bağlantı kapatılır.
- Düz metin: UTF-8 JSON nesnesi.

## 3. Şifreli mesajlar

| `t` | Yön | Alanlar | Anlam |
|-----|-----|---------|-------|
| `ping` / `pong` | ⇄ | `ts` | 2 sn'de bir ping; 8 sn hiçbir şey gelmezse bağlantı bırakılır |
| `trust` | S→İ | `key` (base64, 32 bayt) | Yalnızca `pair` sonrası: hatırlama anahtarı. İki taraf `karşı id → key` saklar |
| `info` | ⇄ | `screen:{w,h}`, `kb:"iso"\|"ansi"`, `caps:[...]`? | Bağlanınca ve ekran değişince. `kb` yalnızca Mac'ten anlamlıdır. `caps`: desteklenen ekler (bkz. §3.1) |
| `layout` | S→İ | `edge`, `offset` | Sunucudaki yerleşim (istemci yalnızca gösterir) |
| `enter` | S→İ | `edge`, `ratio` | İmleç istemci ekranına `edge` kenarından, `ratio` (0..1) konumundan girer |
| `leave` | S→İ | – | Sunucu kontrolü geri aldı |
| `mm` | S→İ | `dx`, `dy` | Göreli fare hareketi (tam sayı) |
| `mb` | S→İ | `b:"left"\|"right"\|"middle"`, `d:0\|1` | Fare düğmesi |
| `mw` | S→İ | `dx`, `dy` | Tekerlek (Windows birimi, çentik başına 120) |
| `kb` | S→İ | `k` (macOS tuş kodu), `d:0\|1`, `c`? | Tuş. `c`: tuşun sunucu klavye düzeninde ürettiği karakter(ler); varsa aynen yazılır |
| `return` | İ→S | `edge`, `ratio` | İmleç istemcide giriş kenarından geri çıktı |
| `clip` | ⇄ | `text` (≤ 200 000 karakter) | Pano metni |

Alıcı her alanı doğrular (tür, aralık); bilinmeyen `t` yok sayılır.

### 3.1 Ekler (`caps`) ve büyük veri aktarımı (`blob`)

Protokol sürümü değişmeden yeni özellik eklemek için her taraf `info.caps` dizisinde desteklediği
ekleri bildirir. Karşı taraf bir eki bildirmediyse o eke ait mesajlar **gönderilmez**.

**`"blob"` — görsel pano.** Tek çerçeveye sığmayan veri parçalanarak gönderilir:

| `t` | Alanlar |
|-----|---------|
| `blob_begin` | `id` (tam sayı), `kind:"clip-image"`, `mime:"image/png"`, `size` (bayt), `chunks` |
| `blob_chunk` | `id`, `i` (0'dan başlar, sırayla), `data` (base64) |
| `blob_end` | `id`, `sha256` (tüm verinin onaltılık özeti) |

- Parça boyutu ham **262 144 bayt** (256 KiB); son parça daha kısa olabilir.
  `chunks = ceil(size / 262144)`; uyuşmuyorsa aktarım reddedilir.
- `1 ≤ size ≤ 16 777 216` (16 MiB). Daha büyük görsel gönderilmez.
- Aynı anda tek gelen aktarım vardır: yeni `blob_begin` öncekini iptal eder. Sıra dışı parça,
  boyut aşımı ya da 30 sn'yi geçen aktarım iptal edilir.
- `blob_end`'de parça sayısı, toplam boyut ve `sha256` doğrulanır; yalnızca o zaman panoya yazılır.
- Alıcı veriyi panoya yazmadan önce PNG imzasını ve boyutlarını denetler
  (en çok 16384 × 16384 ve 64 milyon piksel).
- Gönderen, girdi olayları gecikmesin diye parçaları kuyruğu doldurmadan gönderir.
- Pano kuralı: panoda metin varsa `clip` (metin) gider; metin yoksa ve görsel varsa `blob` gider.
  Bir taraf karşıdan aldığı içeriği panoya yazdığında bunu **geri göndermez**.
- Bilinmeyen `kind` yok sayılır.

**`"file"` — dosya panosu.** Bir tarafta kopyalanan **tek dosya** karşıda yapıştırılabilir. Aynı
`blob_*` mesajları kullanılır; yalnızca `blob_begin` farklıdır:

```json
{"t":"blob_begin","id":7,"kind":"clip-file","mime":"application/octet-stream","size":700000,"chunks":3,"name":"rapor.pdf"}
```

- Yalnızca karşı taraf `caps` içinde `"file"` bildirdiyse gönderilir. Boyut sınırı aynıdır (16 MiB).
- Klasörler ve çoklu seçim gönderilmez.
- Pano önceliği: metin → dosya → görsel.
- **Alıcı `name` alanına güvenmez:** klasör bileşenleri (`/`, `\`, `..`), denetim karakterleri ve
  dosya sisteminde geçersiz karakterler atılır, uzunluk sınırlanır (120), boşsa `dosya` kullanılır,
  Windows'ta ayrılmış aygıt adlarının (CON, NUL, COM1 …) önüne `_` konur.
- Alıcı dosyayı kendi geçici "Gelen" klasöründe her aktarım için ayrı bir alt klasöre yazar ve panoya
  **dosya başvurusu** olarak koyar (Windows: dosya bırakma listesi; macOS: dosya URL'si). Dosya
  asla açılmaz ya da çalıştırılmaz. Bir günden eski gelen dosyalar silinir.

Başvuru: `native/win/app/ClipboardSync.cs` (`SafeFileName`, `PutFile`); sınama:
`test/clip-image-test.ps1` (13/13, kötü niyetli ad dahil) ve
`node test/interop-client.js <ip> <port> --send-file=<dosya> [--send-file-name=<ad>]`.

Başvuru: `src/blob.js` (JS), `native/win/app/ClipboardSync.cs` (C#).
Sınama: `pwsh test/clip-image-test.ps1 -Exe <Gecit.exe>`; istemci tarafı için
`node test/interop-client.js <ip> <port> [pin] --send-image=<png> --save-image=<dosya>`.

## 4. Sunucu kuralları

- PIN doğrulaması başarısızsa `auth_err`. 5 hatalı denemede PIN yenilenir ve `pair` 60 sn reddedilir.
- Başarılı `pair`: 32 rastgele bayt üret, sakla, `trust` ile gönder, **PIN'i yenile**.
- `trusted` modda `id` tanınmıyorsa `auth_err` + `code:"untrusted"`.
- Yeni bağlantı ancak el sıkışması bitince eski etkin bağlantının yerini alır.

## 5. İstemci kuralları

- Ağda hatırlanan bir sunucu görününce (keşif), bağlı değilse ve kullanıcı elle kesmediyse
  en çok 3 sn'de bir `trusted` modda kendiliğinden bağlanır.
- `code:"untrusted"` alınırsa o sunucuya otomatik deneme durur; kullanıcı PIN ile yeniden eşleşir.

## 6. Sınama araçları (Node gerekir)

- `node test/net-test.js src/network.js` — başvuru uygulamasının kendi testleri.
- `node test/interop-host.js [port]` — JS **sunucu** başlatır, PIN'i yazar. Yerel bir **istemciyi** sınamak için.
- `node test/interop-client.js <ip> <port> [pin]` — JS **istemci**. Yerel bir **sunucuyu** sınamak için.
  PIN verilmezse `trusted` modda bağlanır (anahtar `test/.interop-trust.json` içinde saklanır).
