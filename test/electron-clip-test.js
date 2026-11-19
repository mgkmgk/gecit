// Electron'un pano arayüzünü (src/clipboard-io.js) gerçek Electron içinde sınar.
// Kullanım: npx electron test/electron-clip-test.js   (çıkış kodu 0 = başarılı)
// Not: sınama sırasında pano değişir; sonunda eski metin geri konur.
const { app } = require('electron');
const zlib = require('zlib');
const clipIO = require('../src/clipboard-io');

// Elle üretilmiş küçük bir PNG (w×h, düz renk) — harici kütüphane yok
function makePng(width, height, rgb) {
  const crcTable = Array.from({ length: 256 }, (_, n) => {
    let c = n;
    for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
    return c >>> 0;
  });
  const crc = (buf) => {
    let c = 0xffffffff;
    for (const b of buf) c = crcTable[(c ^ b) & 0xff] ^ (c >>> 8);
    return (c ^ 0xffffffff) >>> 0;
  };
  const chunk = (type, data) => {
    const head = Buffer.alloc(8);
    head.writeUInt32BE(data.length, 0);
    head.write(type, 4, 'ascii');
    const tail = Buffer.alloc(4);
    tail.writeUInt32BE(crc(Buffer.concat([head.subarray(4), data])), 0);
    return Buffer.concat([head, data, tail]);
  };
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(width, 0);
  ihdr.writeUInt32BE(height, 4);
  ihdr[8] = 8; ihdr[9] = 2; // 8 bit, RGB
  const row = Buffer.concat([Buffer.from([0]), Buffer.alloc(width * 3, 0).map((_, i) => rgb[i % 3])]);
  const raw = Buffer.concat(Array.from({ length: height }, () => row));
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    chunk('IHDR', ihdr), chunk('IDAT', zlib.deflateSync(raw)), chunk('IEND', Buffer.alloc(0)),
  ]);
}

const results = [];
function check(name, ok, extra = '') {
  results.push(ok);
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${extra ? ' — ' + extra : ''}`);
}

app.whenReady().then(async () => {
  const before = await clipIO.readText();
  try {
    await clipIO.writeText('gecit-pano-sınaması ığüşöç €');
    check('Metin yaz + oku', (await clipIO.readText()) === 'gecit-pano-sınaması ığüşöç €');
    check('Metin varken görsel yok', (await clipIO.readPng()) === null);

    const png = makePng(320, 200, [16, 185, 129]);
    await clipIO.writePng(png);
    const back = await clipIO.readPng();
    const dims = back ? `${back.readUInt32BE(16)}x${back.readUInt32BE(20)}` : 'yok';
    check('Görsel yaz + PNG olarak geri oku (320x200)', dims === '320x200', `${dims}, ${back ? back.length : 0} bayt`);
    check('Görsel varken metin boş', (await clipIO.readText()) === '');
    const again = await clipIO.readPng();
    check('Aynı görsel iki okumada aynı veriyi veriyor (yinelenen gönderim olmaz)', !!back && !!again && back.equals(again));
  } catch (err) {
    check('Beklenmeyen hata', false, err.message);
  } finally {
    try { if (before) await clipIO.writeText(before); } catch {}
  }
  const failed = results.filter((r) => !r).length;
  console.log(`\n${results.length - failed}/${results.length} test geçti`);
  app.exit(failed ? 1 : 0);
});
