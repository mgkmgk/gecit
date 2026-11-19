// JS başvuru SUNUCUSU: yerel (Swift vb.) bir istemciyi sınamak için.
// Kullanım: node test/interop-host.js [port]
const fs = require('fs');
const path = require('path');
const { GecitNetwork } = require('../src/network');

const port = parseInt(process.argv[2], 10) || 45890;
const file = path.join(__dirname, '.interop-host-trust.json');
const store = {
  load: () => { try { return JSON.parse(fs.readFileSync(file, 'utf8')); } catch { return null; } },
  save: (d) => fs.writeFileSync(file, JSON.stringify(d, null, 2)),
};

const host = new GecitNetwork({ store, dataPort: port, role: 'host', deviceName: 'JS-HOST' });
host.on('log', (m) => console.log('[log]', m));
host.on('state-changed', () => console.log('[pin]', host.pin));
host.on('connected', (peer) => {
  console.log('[bağlandı]', JSON.stringify(peer));
  host.send({ t: 'info', screen: { w: 1920, h: 1080 } });
  host.send({ t: 'layout', edge: 'right', offset: 0 });
  host.send({ t: 'clip', text: 'merhaba-istemci-ığüşöç' });
});
host.on('disconnected', (r) => console.log('[koptu]', r, '— yeni PIN:', host.pin));
host.on('message', (m) => console.log('[mesaj]', JSON.stringify(m)));

host.start();
console.log(`JS sunucu ${port} portunda dinliyor. PIN: ${host.pin}`);
