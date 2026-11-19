// Geçit ağ katmanı testi: node net-test.js <network.js yolu>
const crypto = require('crypto');
const path = require('path');
const net = require('net');
const { GecitNetwork, isLanAddress } = require(path.resolve(process.argv[2]));

const results = [];
function check(name, ok, extra = '') {
  results.push(ok);
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${extra ? ' — ' + extra : ''}`);
}
const wait = (ms) => new Promise((r) => setTimeout(r, ms));
function once(emitter, event, ms = 4000) {
  return new Promise((resolve, reject) => {
    const t = setTimeout(() => reject(new Error(`timeout: ${event}`)), ms);
    emitter.once(event, (v) => { clearTimeout(t); resolve(v); });
  });
}
function memStore() {
  let data = null;
  return { load: () => data, save: (d) => { data = JSON.parse(JSON.stringify(d)); }, peek: () => data };
}

(async () => {
  // 1) Asal sabiti Node'un RFC 3526 modp14 değeriyle aynı mı?
  const src = require('fs').readFileSync(path.resolve(process.argv[2]), 'utf8');
  const hex = src.match(/const MODP14_HEX =([\s\S]*?);/)[1].replace(/[^0-9A-F]/g, '');
  const ref = crypto.getDiffieHellman('modp14').getPrime().toString('hex').toUpperCase();
  check('MODP14 asalı RFC 3526 ile aynı', hex === ref);

  check('LAN filtresi', isLanAddress('192.168.1.5') && isLanAddress('::ffff:10.0.0.2') && !isLanAddress('8.8.8.8') && !isLanAddress('172.32.0.1'));

  const PORT = 46890;
  const hostStore = memStore();
  const clientStore = memStore();
  const host = new GecitNetwork({ store: hostStore, dataPort: PORT, role: 'host', deviceName: 'HOST' });
  let client = new GecitNetwork({ store: clientStore, dataPort: PORT, role: 'client', deviceName: 'CLIENT' });
  host.on('log', () => {});
  host.startServer();
  await wait(200);

  // 2) Yanlış PIN reddedilmeli
  const wrong = host.pin === '000000' ? '111111' : '000000';
  let p = once(client, 'auth-error');
  client.connectToHost('127.0.0.1', wrong, PORT);
  const err = await p;
  check('Yanlış PIN reddedildi', /PIN/.test(err) && !host.connected, err);

  // 3) PIN'siz ve hatırlanan cihaz yokken bağlanma reddedilmeli
  p = once(client, 'auth-error');
  client.connectToHost('127.0.0.1', '', PORT);
  check('PIN yokken eşleşme istenir', /PIN/.test(await p));

  // 4) Doğru PIN ile eşleşme
  const pin = host.pin;
  const hc = once(host, 'connected');
  const cc = once(client, 'connected');
  client.connectToHost('127.0.0.1', pin, PORT);
  await Promise.all([hc, cc]);
  await wait(200);
  check('Doğru PIN ile bağlandı', host.connected && client.connected);
  check('PIN eşleşmeden sonra yenilendi', host.pin !== pin);
  const hKey = hostStore.peek().trusted[client.deviceId]?.key;
  const cKey = clientStore.peek().trusted[host.deviceId]?.key;
  check('İki taraf da cihazı hatırladı (aynı anahtar)', !!hKey && hKey === cKey);

  // 5) Şifreli mesaj alışverişi
  let got = once(client, 'message');
  host.send({ t: 'clip', text: 'gizli-şifre-ÇĞÖ' });
  check('Sunucu→istemci mesaj', (await got).text === 'gizli-şifre-ÇĞÖ');
  got = once(host, 'message');
  client.send({ t: 'return', edge: 'left', ratio: 0.5 });
  check('İstemci→sunucu mesaj', (await got).t === 'return');

  // 6) Hat üzerinde düz metin görünmemeli (araya dinleyici vekil koy)
  const captured = [];
  const proxy = net.createServer((a) => {
    const b = net.createConnection({ host: '127.0.0.1', port: PORT });
    a.on('data', (d) => { captured.push(d); b.write(d); });
    b.on('data', (d) => { captured.push(d); a.write(d); });
    a.on('close', () => b.destroy()); b.on('close', () => a.destroy());
    a.on('error', () => {}); b.on('error', () => {});
  });
  await new Promise((r) => proxy.listen(PORT + 1, '127.0.0.1', r));

  // 7) Yeniden başlatılan istemci PIN'siz bağlanmalı (hatırlanan cihaz)
  client.disconnect();
  await wait(200);
  client = new GecitNetwork({ store: clientStore, dataPort: PORT, role: 'client', deviceName: 'CLIENT' });
  const hc2 = once(host, 'connected');
  const cc2 = once(client, 'connected');
  client.connectToHost('127.0.0.1', '', PORT + 1);
  await Promise.all([hc2, cc2]);
  check('PIN sormadan yeniden bağlandı', host.connected && client.connected);

  got = once(client, 'message');
  host.send({ t: 'clip', text: 'cok-gizli-parola-12345' });
  await got;
  got = once(host, 'message');
  client.send({ t: 'kb', k: 12, d: 1, marker: 'tus-vurusu-isaret' });
  await got;
  const wire = Buffer.concat(captured).toString('latin1');
  check('Hatta düz metin yok', !wire.includes('cok-gizli-parola') && !wire.includes('tus-vurusu-isaret') && !wire.includes('"kb"'));
  check('Hatta PIN yok', !wire.includes(pin) && !wire.includes(host.pin));

  // 8) Kimliği doğrulanmamış bağlantı etkin oturumu düşürmemeli
  const rogue = net.createConnection({ host: '127.0.0.1', port: PORT });
  await wait(300);
  check('Yabancı bağlantı etkin oturumu düşürmedi', host.connected && client.connected);
  rogue.write('{"t":"mm","dx":999,"dy":999}\n');
  let leaked = false;
  host.once('message', () => { leaked = true; });
  await wait(300);
  check('Kimliksiz mesaj işlenmedi', !leaked && host.connected);
  rogue.destroy();

  // 9) Sahte şifreli çerçeve bağlantıyı kapatmalı, mesaj üretmemeli
  const rogue2 = net.createConnection({ host: '127.0.0.1', port: PORT });
  await wait(100);
  rogue2.write(Buffer.concat([Buffer.from([0, 0, 0, 32]), crypto.randomBytes(32)]));
  await wait(300);
  check('Sahte çerçeve etkisiz', host.connected);
  rogue2.destroy();

  // 10) Unutulan cihaz PIN'siz bağlanamamalı
  host.forgetDevice(client.deviceId);
  await wait(200);
  check('Unutulunca bağlantı kesildi', !host.connected);
  p = once(client, 'auth-error');
  client.connectToHost('127.0.0.1', '', PORT);
  check('Unutulan cihaz reddedildi', /PIN/.test(await p));

  // 11) Art arda hatalı PIN: kilitlenme ve PIN yenileme
  const before = host.pin;
  for (let i = 0; i < 5; i++) {
    p = once(client, 'auth-error');
    client.connectToHost('127.0.0.1', before === '123456' ? '654321' : '123456', PORT);
    await p;
  }
  check('5 hatalı denemede PIN yenilendi', host.pin !== before);
  p = once(client, 'auth-error');
  client.connectToHost('127.0.0.1', host.pin, PORT);
  check('Kilit süresince doğru PIN de reddedilir', /hatalı deneme/.test(await p));

  client.stop(); host.stop(); proxy.close();
  const failed = results.filter((r) => !r).length;
  console.log(`\n${results.length - failed}/${results.length} test geçti`);
  process.exit(failed ? 1 : 0);
})().catch((e) => { console.error('TEST HATASI', e); process.exit(1); });
