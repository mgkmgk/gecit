// JS başvuru İSTEMCİSİ: yerel (C# vb.) bir sunucuyu sınamak için.
// Kullanım: node test/interop-client.js <ip> <port> [pin] [--once]
//   pin verilmezse hatırlanan anahtarla (trusted) bağlanır.
//   --once: bağlanıp karşılıklı mesaj doğrulandıktan sonra çıkar (çıkış kodu 0 = başarılı).
const fs = require('fs');
const path = require('path');
const { GecitNetwork } = require('../src/network');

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
client.on('message', (m) => { received.push(m.t); console.log('[mesaj]', JSON.stringify(m)); });
client.on('connected', (peer) => {
  console.log('[bağlandı]', JSON.stringify(peer));
  client.send({ t: 'info', screen: { w: 1512, h: 982 }, kb: 'iso' });
  client.send({ t: 'clip', text: 'merhaba-sunucu-ığüşöç' });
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
