// JS başvuru İSTEMCİSİ: yerel (C# vb.) bir sunucuyu sınamak için.
// Kullanım: node test/interop-client.js <ip> <port> [pin] [--once]
//   pin verilmezse hatırlanan anahtarla (trusted) bağlanır.
//   --once: bağlanıp karşılıklı mesaj doğrulandıktan sonra çıkar (çıkış kodu 0 = başarılı).
const fs = require('fs');
const path = require('path');
const { GecitNetwork } = require('../src/network');

const crypto = require('crypto');
const { sendBlob, BlobReceiver, isBlobMessage } = require('../src/blob');

// --send-image=<png>: bağlanınca bu PNG'yi pano görseli olarak gönderir
// --save-image=<dosya>: karşıdan gelen pano görselini bu dosyaya yazar
const option = (name) => (process.argv.find((a) => a.startsWith(`--${name}=`)) || '').split('=').slice(1).join('=');
// --send-file=<dosya> [--send-file-name=<ad>]: bağlanınca dosyayı pano dosyası olarak gönderir
const sendFile = option('send-file');
const sendFileName = option('send-file-name');
const sendImage = option('send-image');
const saveImage = option('save-image');
const blobReceiver = new BlobReceiver();

const args = process.argv.slice(2).filter((a) => !a.startsWith('--'));
const once = process.argv.includes('--once');
const ip = args[0] || '127.0.0.1';
const port = parseInt(args[1], 10) || 45890;
const pin = args[2] || '';

const file = path.join(__dirname, '.interop-trust.json');
const store = {
  load: () => { try { return JSON.parse(fs.readFileSync(file, 'utf8')); } catch { return null; } },
  save: (d) => fs.writeFileSync(file, JSON.stringify(d, null, 2)),
};

const client = new GecitNetwork({ store, dataPort: port, role: 'client', deviceName: 'JS-CLIENT' });
const received = [];
client.on('log', (m) => console.log('[log]', m));
client.on('auth-error', (r) => { console.log('[reddedildi]', r); if (once) process.exit(2); });
client.on('disconnected', (r) => { console.log('[koptu]', r); if (once) process.exit(3); });
client.on('latency', (ms) => { if (!once) console.log('[gecikme]', ms, 'ms'); });
client.on('message', (m) => {
  if (isBlobMessage(m)) {
    // Görsel pano aktarımı: parçaları birleştir, tamamlanınca özetini yaz ve istenirse dosyaya kaydet
    const blob = blobReceiver.handle(m);
    if (blob) {
      const hash = crypto.createHash('sha256').update(blob.data).digest('hex');
      received.push('blob');
      console.log(`[görsel] ${blob.kind} ${blob.mime} ${blob.data.length} bayt sha256=${hash}${blob.name ? ' ad=' + blob.name : ''}`);
      if (saveImage) fs.writeFileSync(saveImage, blob.data);
    }
    return;
  }
  received.push(m.t);
  console.log('[mesaj]', JSON.stringify(m));
});
client.on('connected', (peer) => {
  console.log('[bağlandı]', JSON.stringify(peer));
  client.send({ t: 'info', screen: { w: 1512, h: 982 }, kb: 'iso', caps: ['blob', 'file'] });
  if (sendFile) {
    // Dosya panosu: dosya, verilen adla gönderilir (ad güvenliği alıcıda sınanır)
    const data = fs.readFileSync(sendFile);
    const ok = sendBlob((m) => client.send(m), 'clip-file', 'application/octet-stream', data, sendFileName || path.basename(sendFile));
    console.log(`[dosya gönderildi] ${ok} ${data.length} bayt`);
  }
  if (sendImage) {
    const data = fs.readFileSync(sendImage);
    const ok = sendBlob((m) => client.send(m), 'clip-image', 'image/png', data);
    console.log(`[görsel gönderildi] ${ok} ${data.length} bayt sha256=${crypto.createHash('sha256').update(data).digest('hex')}`);
  }
  // Görsel gönderiliyorsa metin gönderilmez (aksi halde metin panodaki görselin üzerine yazar)
  if (!sendImage && !sendFile) client.send({ t: 'clip', text: 'merhaba-sunucu-ığüşöç' });
  client.send({ t: 'return', edge: 'left', ratio: 0.5 });
  if (once) {
    setTimeout(() => {
      const trusted = Object.keys(client.trusted).length;
      console.log(`[özet] alınan mesajlar: ${received.join(',') || '-'} · hatırlanan sunucu: ${trusted} · gecikme: ${client.latencyMs} ms`);
      process.exit(client.connected && client.latencyMs != null ? 0 : 4);
    }, 3500);
  }
});

client.connectToHost(ip, pin, port);
