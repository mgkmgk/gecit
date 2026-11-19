// Geçit Ağ Katmanı (protokol v2)
//
// Güvenlik tasarımı — yalnızca Node'un yerleşik `crypto` modülü kullanılır, harici paket yoktur:
//  - İlk eşleşme: PIN ağda hiç gönderilmez. SPEKE (parola doğrulamalı anahtar değişimi) ile
//    iki taraf PIN'i bildiğini kanıtlar; ağı dinleyen biri PIN'i çevrimdışı deneyerek bulamaz.
//  - Hatırlanan cihazlar: eşleşme başarılı olunca sunucu 32 baytlık rastgele bir anahtar üretir,
//    iki taraf da saklar. Sonraki bağlantılarda PIN sorulmaz, bu anahtar kullanılır.
//  - Her bağlantıda geçici X25519 anahtar değişimi yapılır (ileriye dönük gizlilik).
//  - Kimlik doğrulamadan sonraki tüm trafik (tuşlar, fare, pano) AES-256-GCM ile şifrelenir;
//    sayaç tabanlı nonce sayesinde paketler değiştirilemez ve tekrar oynatılamaz.
//  - Hatalı PIN denemeleri sınırlıdır; yalnızca yerel ağ adresleri kabul edilir.

const EventEmitter = require('events');
const dgram = require('dgram');
const net = require('net');
const os = require('os');
const crypto = require('crypto');
const { DISCOVERY_PORT, DATA_PORT } = require('./protocol');

const PROTOCOL_VERSION = 2;
const HANDSHAKE_TIMEOUT_MS = 10000;
const MAX_HANDSHAKE_LINE = 8192;
const MAX_FRAME = 1024 * 1024;
const MAX_PENDING = 4;
const MAX_PEERS = 32;
const MAX_FAILED_PINS = 5;
const LOCKOUT_MS = 60000;
const PEER_TIMEOUT_MS = 8000;
const RECONNECT_INTERVAL_MS = 3000;
const PLATFORMS = ['win32', 'darwin', 'linux'];

// RFC 3526 Grup 14 — 2048 bit güvenli asal (SPEKE için)
const MODP14_HEX =
  'FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD1' +
  '29024E088A67CC74020BBEA63B139B22514A08798E3404DD' +
  'EF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245' +
  'E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED' +
  'EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3D' +
  'C2007CB8A163BF0598DA48361C55D39A69163FA8FD24CF5F' +
  '83655D23DCA3AD961C62F356208552BB9ED529077096966D' +
  '670C354E4ABC9804F1746C08CA18217C32905E462E36CE3B' +
  'E39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9' +
  'DE2BCBF6955817183995497CEA956AE515D2261898FA0510' +
  '15728E5A8AACAA68FFFFFFFFFFFFFFFF';
const MODP14 = BigInt('0x' + MODP14_HEX);

function modPow(base, exp, mod) {
  let result = 1n;
  let b = base % mod;
  let e = exp;
  while (e > 0n) {
    if (e & 1n) result = (result * b) % mod;
    b = (b * b) % mod;
    e >>= 1n;
  }
  return result;
}

function bigToB64(n) {
  return Buffer.from(n.toString(16).padStart(512, '0'), 'hex').toString('base64');
}

function b64ToBig(str) {
  const buf = Buffer.from(String(str), 'base64');
  if (buf.length === 0 || buf.length > 256) throw new Error('Geçersiz anahtar değeri');
  return BigInt('0x' + buf.toString('hex'));
}

// SPEKE üreteci: g = (H(PIN) mod p)^2 mod p
function spekeGenerator(pin) {
  const h = Buffer.from(crypto.hkdfSync('sha512', Buffer.from(String(pin), 'utf8'), Buffer.alloc(0), 'gecit-speke-v2', 256));
  let g = BigInt('0x' + h.toString('hex')) % MODP14;
  g = (g * g) % MODP14;
  if (g <= 1n) g = 4n;
  return g;
}

function spekeKeyPair(pin) {
  const g = spekeGenerator(pin);
  const priv = BigInt('0x' + crypto.randomBytes(32).toString('hex')) | (1n << 255n);
  return { priv, pub: modPow(g, priv, MODP14) };
}

function spekeSecret(priv, peerPubB64) {
  const peer = b64ToBig(peerPubB64);
  // Küçük alt grup değerlerini reddet
  if (peer <= 1n || peer >= MODP14 - 1n) throw new Error('Geçersiz eşleşme değeri');
  const secret = modPow(peer, priv, MODP14);
  return Buffer.from(secret.toString(16).padStart(512, '0'), 'hex');
}

function newEphemeral() {
  const { publicKey, privateKey } = crypto.generateKeyPairSync('x25519');
  return { privateKey, pub: publicKey.export({ type: 'spki', format: 'der' }).toString('base64') };
}

function ecdh(privateKey, peerPubB64) {
  const der = Buffer.from(String(peerPubB64), 'base64');
  if (der.length === 0 || der.length > 128) throw new Error('Geçersiz geçici anahtar');
  const publicKey = crypto.createPublicKey({ key: der, format: 'der', type: 'spki' });
  if (publicKey.asymmetricKeyType !== 'x25519') throw new Error('Geçersiz geçici anahtar türü');
  return crypto.diffieHellman({ privateKey, publicKey });
}

function deriveKeys(ecdhSecret, authSecret, transcript) {
  const okm = Buffer.from(
    crypto.hkdfSync('sha256', Buffer.concat([ecdhSecret, authSecret]), transcript, 'gecit-v2-session', 96)
  );
  return { c2h: okm.subarray(0, 32), h2c: okm.subarray(32, 64), confirm: okm.subarray(64, 96) };
}

function confirmMac(keys, label, transcript) {
  return crypto.createHmac('sha256', keys.confirm).update(label).update(transcript).digest('base64');
}

function safeEqualB64(a, b) {
  const ba = Buffer.from(String(a || ''), 'base64');
  const bb = Buffer.from(String(b || ''), 'base64');
  return ba.length === bb.length && ba.length > 0 && crypto.timingSafeEqual(ba, bb);
}

function generatePin() {
  return String(crypto.randomInt(0, 1000000)).padStart(6, '0');
}

function cleanText(value, max = 64) {
  return String(value == null ? '' : value).replace(/[\u0000-\u001f\u007f]/g, '').slice(0, max);
}

function normalizeIp(ip) {
  return String(ip || '').replace(/^::ffff:/, '');
}

// Yalnızca yerel ağ (özel) IPv4 adresleri kabul edilir
function isLanAddress(ip) {
  const parts = normalizeIp(ip).split('.').map((p) => parseInt(p, 10));
  if (parts.length !== 4 || parts.some((p) => !Number.isInteger(p) || p < 0 || p > 255)) return false;
  const [a, b] = parts;
  return (
    a === 10 ||
    a === 127 ||
    (a === 172 && b >= 16 && b <= 31) ||
    (a === 192 && b === 168) ||
    (a === 169 && b === 254)
  );
}

function getLocalIPs() {
  const nets = os.networkInterfaces();
  const ips = [];
  for (const name of Object.keys(nets)) {
    for (const iface of nets[name]) {
      if (iface.family === 'IPv4' && !iface.internal) {
        ips.push(iface.address);
      }
    }
  }
  return ips;
}

class GecitNetwork extends EventEmitter {
  /**
   * @param {object} [opts]
   * @param {{load: () => object|null, save: (data: object) => void}} [opts.store] Kalıcı depo (cihaz kimliği + güvenilen cihazlar)
   * @param {number} [opts.discoveryPort]
   * @param {number} [opts.dataPort]
   * @param {string} [opts.role]
   */
  constructor(opts = {}) {
    super();
    this.store = opts.store || null;
    this.discoveryPort = opts.discoveryPort || DISCOVERY_PORT;
    this.dataPort = opts.dataPort || DATA_PORT;

    this.deviceId = crypto.randomUUID();
    this.trusted = {}; // id -> { name, platform, key (base64), addedAt, lastIp }
    this.loadStore();

    this.deviceName = cleanText(opts.deviceName || os.hostname());
    this.platform = process.platform; // 'win32' | 'darwin'
    this.role = opts.role || (process.platform === 'win32' ? 'host' : 'client');
    this.pin = generatePin();
    this.failedPins = 0;
    this.lockUntil = 0;

    this.udpSocket = null;
    this.broadcastTimer = null;
    this.pruneTimer = null;
    this.pingTimer = null;

    this.tcpServer = null;
    this.conn = null; // kimliği doğrulanmış etkin bağlantı
    this.pending = new Set(); // el sıkışması süren bağlantılar
    this.peerInfo = null;
    this.connected = false;
    this.latencyMs = null;

    this.autoReconnect = true;
    this.lastAttempt = 0;
    this.blockedHosts = new Set(); // güveni reddeden sunucular (PIN ile yeniden eşleşene kadar)

    this.discoveredPeers = new Map(); // id -> { id, name, platform, role, ip, port, lastSeen }
  }

  // --- Kalıcı depo ---
  loadStore() {
    if (!this.store) return;
    try {
      const saved = this.store.load();
      if (saved && typeof saved.deviceId === 'string' && saved.deviceId.length <= 64) {
        this.deviceId = saved.deviceId;
      }
      if (saved && saved.trusted && typeof saved.trusted === 'object') {
        this.trusted = saved.trusted;
      }
    } catch {}
    this.persist();
  }

  persist() {
    if (!this.store) return;
    try {
      this.store.save({ deviceId: this.deviceId, trusted: this.trusted });
    } catch {}
  }

  getTrustedList() {
    return Object.entries(this.trusted).map(([id, rec]) => ({
      id,
      name: rec.name,
      platform: rec.platform,
      addedAt: rec.addedAt,
    }));
  }

  forgetDevice(id) {
    if (!this.trusted[id]) return;
    const name = this.trusted[id].name;
    delete this.trusted[id];
    this.persist();
    if (this.peerInfo && this.peerInfo.id === id) this.disconnect();
    this.emit('log', `${name || 'Cihaz'} hatırlanan cihazlardan silindi.`);
    this.emit('state-changed');
  }

  // --- Rol / PIN ---
  setRole(role) {
    if (this.role === role) return;
    this.disconnect();
    this.stopServer();
    this.role = role;
    this.autoReconnect = true;
    if (this.role === 'host') {
      this.startServer();
    }
    this.emit('state-changed');
  }

  regeneratePin() {
    this.pin = generatePin();
    this.failedPins = 0;
    this.lockUntil = 0;
    return this.pin;
  }

  start() {
    this.startDiscovery();
    if (this.role === 'host') {
      this.startServer();
    }
  }

  stop() {
    this.disconnect();
    this.stopServer();
    if (this.broadcastTimer) clearInterval(this.broadcastTimer);
    if (this.pruneTimer) clearInterval(this.pruneTimer);
    this.broadcastTimer = null;
    this.pruneTimer = null;
    if (this.udpSocket) {
      try { this.udpSocket.close(); } catch {}
      this.udpSocket = null;
    }
  }

  // --- Keşif (UDP yayın) ---
  startDiscovery() {
    if (this.udpSocket) return;
    const sock = dgram.createSocket({ type: 'udp4', reuseAddr: true });
    this.udpSocket = sock;

    sock.on('error', (err) => {
      this.emit('log', `Keşif soketi uyarısı: ${err.message}`);
    });

    sock.on('message', (msg, rinfo) => {
      if (msg.length > 1024 || !isLanAddress(rinfo.address)) return;
      try {
        const data = JSON.parse(msg.toString('utf8'));
        if (!data || data.app !== 'gecit' || data.id === this.deviceId) return;
        if (typeof data.id !== 'string' || data.id.length === 0 || data.id.length > 64) return;
        if (data.role !== 'host' && data.role !== 'client') return;
        const port = Number.isInteger(data.port) && data.port > 0 && data.port < 65536 ? data.port : this.dataPort;
        if (!this.discoveredPeers.has(data.id) && this.discoveredPeers.size >= MAX_PEERS) return;

        this.discoveredPeers.set(data.id, {
          id: data.id,
          name: cleanText(data.name) || 'Bilinmeyen cihaz',
          platform: PLATFORMS.includes(data.platform) ? data.platform : 'win32',
          role: data.role,
          ip: rinfo.address,
          port,
          trusted: !!this.trusted[data.id],
          lastSeen: Date.now(),
        });
        this.emit('peers-updated', Array.from(this.discoveredPeers.values()));
        this._maybeAutoReconnect(data.id, data.role, rinfo.address, port);
      } catch {}
    });

    sock.bind(this.discoveryPort, () => {
      try {
        sock.setBroadcast(true);
      } catch {}
    });

    this.broadcastTimer = setInterval(() => {
      const payload = Buffer.from(JSON.stringify({
        app: 'gecit',
        v: PROTOCOL_VERSION,
        id: this.deviceId,
        name: this.deviceName,
        platform: this.platform,
        role: this.role,
        port: this.dataPort,
      }));
      try {
        sock.send(payload, 0, payload.length, this.discoveryPort, '255.255.255.255');
      } catch {}
    }, 2000);

    this.pruneTimer = setInterval(() => {
      const now = Date.now();
      let changed = false;
      for (const [id, peer] of this.discoveredPeers.entries()) {
        if (now - peer.lastSeen > 7000) {
          this.discoveredPeers.delete(id);
          changed = true;
        }
      }
      if (changed) {
        this.emit('peers-updated', Array.from(this.discoveredPeers.values()));
      }
    }, 3000);
  }

  // Hatırlanan bir sunucu ağda görününce PIN sormadan kendiliğinden bağlan
  _maybeAutoReconnect(id, role, ip, port) {
    if (this.role !== 'client' || role !== 'host') return;
    if (!this.autoReconnect || this.conn || this.pending.size > 0) return;
    if (!this.trusted[id] || this.blockedHosts.has(id)) return;
    if (Date.now() - this.lastAttempt < RECONNECT_INTERVAL_MS) return;
    this.connectToHost(ip, '', port, { auto: true });
  }

  // --- Sunucu (TCP) ---
  startServer() {
    if (this.tcpServer) return;
    const server = net.createServer((sock) => {
      // Yalnızca yerel ağdan gelen bağlantılar; el sıkışması bitmeden etkin bağlantıya dokunulmaz
      if (!isLanAddress(sock.remoteAddress) || this.pending.size >= MAX_PENDING) {
        sock.destroy();
        return;
      }
      this._attachSocket(sock, true, {});
    });

    server.on('error', (err) => {
      this.emit('log', `Sunucu hatası: ${err.message}`);
    });

    server.listen(this.dataPort, '0.0.0.0', () => {
      this.emit('log', `Sunucu hazır (Port ${this.dataPort}) — IP: ${getLocalIPs().join(', ') || 'yerel'}`);
    });

    this.tcpServer = server;
  }

  stopServer() {
    if (this.tcpServer) {
      try { this.tcpServer.close(); } catch {}
      this.tcpServer = null;
    }
    for (const conn of this.pending) this._close(conn);
  }

  // --- İstemci ---
  connectToHost(ip, pin, port = this.dataPort, opts = {}) {
    const auto = !!opts.auto;
    const pinStr = String(pin || '').trim();
    const mode = pinStr ? 'pair' : 'trusted';

    if (!auto) {
      this.autoReconnect = true;
      this.blockedHosts.clear();
    }
    if (mode === 'trusted' && Object.keys(this.trusted).length === 0) {
      this.emit('auth-error', 'Bu sunucuyla ilk kez eşleşmek için PIN kodunu girin.');
      return;
    }

    this._dropActive();
    for (const conn of this.pending) this._close(conn);
    this.lastAttempt = Date.now();
    if (!auto) this.emit('log', `${ip}:${port} adresine bağlanılıyor...`);

    const sock = net.createConnection({ host: ip, port });
    const hs = { mode, pin: pinStr, auto, ip };
    const conn = this._attachSocket(sock, false, hs);

    sock.on('connect', () => {
      try {
        hs.nc = crypto.randomBytes(16).toString('base64');
        hs.eph = newEphemeral();
        const hello = {
          t: 'hello',
          v: PROTOCOL_VERSION,
          id: this.deviceId,
          name: this.deviceName,
          platform: this.platform,
          mode,
          nc: hs.nc,
          eph: hs.eph.pub,
        };
        if (mode === 'pair') {
          hs.speke = spekeKeyPair(pinStr);
          hello.spk = bigToB64(hs.speke.pub);
        }
        hs.state = 'await_ack';
        this._sendLine(conn, hello);
      } catch (err) {
        this._failHandshake(conn, `Bağlantı kurulamadı: ${err.message}`);
      }
    });

    sock.on('error', (err) => {
      if (!auto) {
        this.emit('log', `Bağlantı hatası: ${err.message}`);
        this.emit('disconnected', err.message);
      }
    });
  }

  // --- Bağlantı yönetimi ---
  _attachSocket(sock, isServerSide, hs) {
    sock.setNoDelay(true);
    sock.setKeepAlive(true, 5000);
    const conn = {
      sock,
      isServerSide,
      hs,
      buf: Buffer.alloc(0),
      secure: false,
      closed: false,
      keys: null,
      sendCtr: 0,
      recvCtr: 0,
      lastRx: Date.now(),
      peer: null,
      timer: null,
    };
    if (isServerSide) hs.state = 'await_hello';
    this.pending.add(conn);

    conn.timer = setTimeout(() => {
      if (!conn.secure) this._close(conn);
    }, HANDSHAKE_TIMEOUT_MS);

    sock.on('data', (chunk) => {
      if (conn.closed) return;
      conn.buf = conn.buf.length === 0 ? chunk : Buffer.concat([conn.buf, chunk]);
      try {
        this._drain(conn);
      } catch {
        // Bozuk/sahte veri: bağlantıyı kapat
        this._close(conn);
      }
    });

    sock.on('close', () => this._onClosed(conn));
    sock.on('error', () => {
      // close olayı temizleyecek
    });
    return conn;
  }

  _drain(conn) {
    for (;;) {
      if (conn.closed) return;
      if (!conn.secure) {
        const idx = conn.buf.indexOf(10);
        if (idx === -1) {
          if (conn.buf.length > MAX_HANDSHAKE_LINE) throw new Error('El sıkışması çok uzun');
          return;
        }
        if (idx > MAX_HANDSHAKE_LINE) throw new Error('El sıkışması çok uzun');
        const line = conn.buf.subarray(0, idx).toString('utf8').trim();
        conn.buf = conn.buf.subarray(idx + 1);
        if (!line) continue;
        const msg = JSON.parse(line);
        if (!msg || typeof msg !== 'object') throw new Error('Geçersiz mesaj');
        this._handleHandshake(conn, msg);
      } else {
        if (conn.buf.length < 4) return;
        const len = conn.buf.readUInt32BE(0);
        if (len < 16 || len > MAX_FRAME) throw new Error('Geçersiz çerçeve');
        if (conn.buf.length < 4 + len) return;
        const frame = conn.buf.subarray(4, 4 + len);
        conn.buf = conn.buf.subarray(4 + len);
        const msg = this._open(conn, frame);
        conn.lastRx = Date.now();
        if (msg && typeof msg === 'object') this._handleMessage(conn, msg);
      }
    }
  }

  _nonce(counter) {
    const nonce = Buffer.alloc(12);
    nonce.writeBigUInt64BE(BigInt(counter), 4);
    return nonce;
  }

  _seal(conn, obj) {
    const key = conn.isServerSide ? conn.keys.h2c : conn.keys.c2h;
    const cipher = crypto.createCipheriv('aes-256-gcm', key, this._nonce(conn.sendCtr++));
    const body = Buffer.concat([cipher.update(JSON.stringify(obj), 'utf8'), cipher.final(), cipher.getAuthTag()]);
    const head = Buffer.alloc(4);
    head.writeUInt32BE(body.length, 0);
    return Buffer.concat([head, body]);
  }

  _open(conn, frame) {
    const key = conn.isServerSide ? conn.keys.c2h : conn.keys.h2c;
    const decipher = crypto.createDecipheriv('aes-256-gcm', key, this._nonce(conn.recvCtr++));
    decipher.setAuthTag(frame.subarray(frame.length - 16));
    const plain = Buffer.concat([decipher.update(frame.subarray(0, frame.length - 16)), decipher.final()]);
    return JSON.parse(plain.toString('utf8'));
  }

  _sendLine(conn, obj) {
    if (conn.closed || conn.sock.destroyed) return;
    try { conn.sock.write(JSON.stringify(obj) + '\n'); } catch {}
  }

  _transcript(hs, idC, idH) {
    return crypto
      .createHash('sha256')
      .update(JSON.stringify(['gecit-v2', hs.mode, idC, idH, hs.nc, hs.nh, hs.ephC, hs.ephH, hs.spkC || '', hs.spkH || '']))
      .digest();
  }

  _handleHandshake(conn, msg) {
    const hs = conn.hs;

    // ---------- Sunucu tarafı ----------
    if (conn.isServerSide) {
      if (hs.state === 'await_hello' && msg.t === 'hello') {
        if (msg.v !== PROTOCOL_VERSION) {
          return this._reject(conn, 'Sürüm uyumsuz — iki bilgisayarda da Geçit güncel olmalı.');
        }
        if (typeof msg.id !== 'string' || msg.id.length === 0 || msg.id.length > 64 || msg.id === this.deviceId) {
          return this._reject(conn, 'Geçersiz cihaz kimliği');
        }
        if (typeof msg.nc !== 'string' || msg.nc.length > 64 || typeof msg.eph !== 'string') {
          return this._reject(conn, 'Geçersiz istek');
        }
        hs.mode = msg.mode === 'pair' ? 'pair' : 'trusted';
        conn.peer = {
          id: msg.id,
          name: cleanText(msg.name) || 'Uzak Bilgisayar',
          platform: PLATFORMS.includes(msg.platform) ? msg.platform : 'darwin',
          ip: normalizeIp(conn.sock.remoteAddress),
        };

        let authSecret;
        if (hs.mode === 'pair') {
          if (Date.now() < this.lockUntil) {
            const wait = Math.ceil((this.lockUntil - Date.now()) / 1000);
            return this._reject(conn, `Çok fazla hatalı deneme. ${wait} sn sonra yeni PIN ile tekrar deneyin.`);
          }
          const speke = spekeKeyPair(this.pin);
          authSecret = spekeSecret(speke.priv, msg.spk);
          hs.spkC = String(msg.spk);
          hs.spkH = bigToB64(speke.pub);
        } else {
          const rec = this.trusted[msg.id];
          if (!rec) {
            return this._reject(conn, 'Bu cihaz hatırlanmıyor — PIN ile yeniden eşleştirin.', 'untrusted');
          }
          authSecret = Buffer.from(rec.key, 'base64');
        }

        const eph = newEphemeral();
        hs.nc = msg.nc;
        hs.nh = crypto.randomBytes(16).toString('base64');
        hs.ephC = msg.eph;
        hs.ephH = eph.pub;
        hs.transcript = this._transcript(hs, msg.id, this.deviceId);
        conn.keys = deriveKeys(ecdh(eph.privateKey, msg.eph), authSecret, hs.transcript);
        hs.state = 'await_confirm';

        const ack = {
          t: 'hello_ack',
          v: PROTOCOL_VERSION,
          id: this.deviceId,
          name: this.deviceName,
          platform: this.platform,
          nh: hs.nh,
          eph: hs.ephH,
        };
        if (hs.mode === 'pair') ack.spk = hs.spkH;
        this._sendLine(conn, ack);
        return;
      }

      if (hs.state === 'await_confirm' && msg.t === 'confirm') {
        if (!safeEqualB64(msg.mac, confirmMac(conn.keys, 'client', hs.transcript))) {
          if (hs.mode === 'pair') {
            this._registerFailedPin(conn.peer.name);
            return this._reject(conn, 'PIN kodu hatalı');
          }
          return this._reject(conn, 'Kayıtlı anahtar eşleşmiyor — PIN ile yeniden eşleştirin.', 'untrusted');
        }
        this._sendLine(conn, { t: 'confirm_ok', mac: confirmMac(conn.keys, 'host', hs.transcript) });
        this._promote(conn);

        if (hs.mode === 'pair') {
          // Eşleşme başarılı: cihazı hatırla, PIN'i yenile (tek kullanımlık)
          const key = crypto.randomBytes(32).toString('base64');
          this.trusted[conn.peer.id] = {
            name: conn.peer.name,
            platform: conn.peer.platform,
            key,
            addedAt: Date.now(),
            lastIp: conn.peer.ip,
          };
          this.persist();
          this.send({ t: 'trust', key });
          this.regeneratePin();
          this.emit('log', `${conn.peer.name} hatırlanan cihazlara eklendi — bir daha PIN sorulmayacak.`);
        } else if (this.trusted[conn.peer.id]) {
          this.trusted[conn.peer.id].name = conn.peer.name;
          this.trusted[conn.peer.id].lastIp = conn.peer.ip;
          this.persist();
        }
        this.emit('connected', this.peerInfo);
        return;
      }

      throw new Error('Beklenmeyen el sıkışma mesajı');
    }

    // ---------- İstemci tarafı ----------
    if (msg.t === 'auth_err') {
      const reason = cleanText(msg.reason, 200) || 'Yetkilendirme hatası';
      if (msg.code === 'untrusted' && hs.hostId) this.blockedHosts.add(hs.hostId);
      if (msg.code === 'untrusted') {
        // Sunucu bizi tanımıyor: bu oturumda otomatik denemeyi bırak, kullanıcı PIN girsin
        for (const peer of this.discoveredPeers.values()) {
          if (peer.ip === hs.ip) this.blockedHosts.add(peer.id);
        }
      }
      return this._failHandshake(conn, reason);
    }

    if (hs.state === 'await_ack' && msg.t === 'hello_ack') {
      if (msg.v !== PROTOCOL_VERSION) {
        return this._failHandshake(conn, 'Sürüm uyumsuz — iki bilgisayarda da Geçit güncel olmalı.');
      }
      if (typeof msg.id !== 'string' || msg.id.length === 0 || msg.id.length > 64) {
        return this._failHandshake(conn, 'Sunucu kimliği geçersiz');
      }
      hs.hostId = msg.id;
      conn.peer = {
        id: msg.id,
        name: cleanText(msg.name) || 'Ana Bilgisayar',
        platform: PLATFORMS.includes(msg.platform) ? msg.platform : 'win32',
        ip: normalizeIp(conn.sock.remoteAddress),
      };

      let authSecret;
      if (hs.mode === 'pair') {
        authSecret = spekeSecret(hs.speke.priv, msg.spk);
        hs.spkC = bigToB64(hs.speke.pub);
        hs.spkH = String(msg.spk);
      } else {
        const rec = this.trusted[msg.id];
        if (!rec) {
          return this._failHandshake(conn, 'Bu sunucu hatırlanmıyor — PIN kodunu girerek eşleştirin.');
        }
        authSecret = Buffer.from(rec.key, 'base64');
      }

      hs.nh = String(msg.nh);
      hs.ephC = hs.eph.pub;
      hs.ephH = String(msg.eph);
      hs.transcript = this._transcript(hs, this.deviceId, msg.id);
      conn.keys = deriveKeys(ecdh(hs.eph.privateKey, msg.eph), authSecret, hs.transcript);
      hs.state = 'await_ok';
      this._sendLine(conn, { t: 'confirm', mac: confirmMac(conn.keys, 'client', hs.transcript) });
      return;
    }

    if (hs.state === 'await_ok' && msg.t === 'confirm_ok') {
      if (!safeEqualB64(msg.mac, confirmMac(conn.keys, 'host', hs.transcript))) {
        return this._failHandshake(conn, 'Sunucu doğrulanamadı — bağlantı güvenli değil, kesildi.');
      }
      this._promote(conn);
      if (this.trusted[conn.peer.id]) {
        this.trusted[conn.peer.id].name = conn.peer.name;
        this.trusted[conn.peer.id].lastIp = conn.peer.ip;
        this.persist();
      }
      this.emit('connected', this.peerInfo);
      return;
    }

    throw new Error('Beklenmeyen el sıkışma mesajı');
  }

  _registerFailedPin(name) {
    this.failedPins += 1;
    this.emit('log', `${name || 'Bilinmeyen cihaz'} hatalı PIN ile bağlanmayı denedi (${this.failedPins}/${MAX_FAILED_PINS}).`);
    if (this.failedPins >= MAX_FAILED_PINS) {
      this.pin = generatePin();
      this.failedPins = 0;
      this.lockUntil = Date.now() + LOCKOUT_MS;
      this.emit('log', 'Çok fazla hatalı deneme: PIN yenilendi, eşleşme 60 sn kilitlendi.');
    }
    this.emit('state-changed');
  }

  _reject(conn, reason, code) {
    this._sendLine(conn, { t: 'auth_err', reason, code });
    setTimeout(() => this._close(conn), 100);
    conn.hs.state = 'rejected';
  }

  _failHandshake(conn, reason) {
    const auto = conn.hs && conn.hs.auto;
    this._close(conn);
    if (!auto) this.emit('auth-error', reason);
    else this.emit('log', reason);
  }

  // El sıkışması tamamlanan bağlantıyı etkin bağlantı yap
  _promote(conn) {
    clearTimeout(conn.timer);
    this.pending.delete(conn);
    if (this.conn && this.conn !== conn) {
      const old = this.conn;
      this.conn = null;
      this._close(old);
    }
    conn.secure = true;
    conn.lastRx = Date.now();
    this.conn = conn;
    this.connected = true;
    this.peerInfo = { ...conn.peer, screen: null };
    this._startPing();
  }

  _handleMessage(conn, msg) {
    if (conn !== this.conn) return;

    if (msg.t === 'ping') {
      this.send({ t: 'pong', ts: msg.ts });
      return;
    }

    if (msg.t === 'pong') {
      const ts = Number(msg.ts);
      if (Number.isFinite(ts)) {
        const rtt = Math.max(1, Math.round((Date.now() - ts) / 2));
        this.latencyMs = rtt;
        this.emit('latency', rtt);
      }
      return;
    }

    // Sunucu, ilk eşleşmeden sonra hatırlama anahtarını şifreli kanaldan gönderir
    if (msg.t === 'trust' && !conn.isServerSide && conn.hs.mode === 'pair') {
      if (typeof msg.key === 'string' && Buffer.from(msg.key, 'base64').length === 32) {
        this.trusted[conn.peer.id] = {
          name: conn.peer.name,
          platform: conn.peer.platform,
          key: msg.key,
          addedAt: Date.now(),
          lastIp: conn.peer.ip,
        };
        this.persist();
        this.emit('log', `${conn.peer.name} hatırlandı — bir daha PIN sorulmayacak.`);
        this.emit('state-changed');
      }
      return;
    }

    this.emit('message', msg);
  }

  _startPing() {
    if (this.pingTimer) clearInterval(this.pingTimer);
    this.pingTimer = setInterval(() => {
      const conn = this.conn;
      if (!conn) return;
      // Karşı taraf yanıt vermiyorsa (uyku, ağ kopması) bağlantıyı bırak ki klavye/fare takılı kalmasın
      if (Date.now() - conn.lastRx > PEER_TIMEOUT_MS) {
        this._close(conn);
        return;
      }
      this.send({ t: 'ping', ts: Date.now() });
    }, 2000);
  }

  send(obj) {
    const conn = this.conn;
    if (!conn || !conn.secure || conn.closed || conn.sock.destroyed) return false;
    try {
      conn.sock.write(this._seal(conn, obj));
      return true;
    } catch {
      return false;
    }
  }

  _close(conn) {
    if (conn.closed) return;
    try { conn.sock.destroy(); } catch {}
    this._onClosed(conn);
  }

  _onClosed(conn) {
    if (conn.closed) return;
    conn.closed = true;
    clearTimeout(conn.timer);
    this.pending.delete(conn);
    if (this.conn === conn) {
      this.conn = null;
      this.connected = false;
      this.peerInfo = null;
      this.latencyMs = null;
      if (this.pingTimer) {
        clearInterval(this.pingTimer);
        this.pingTimer = null;
      }
      this.emit('disconnected', 'Bağlantı kapandı');
    }
  }

  _dropActive() {
    if (this.pingTimer) {
      clearInterval(this.pingTimer);
      this.pingTimer = null;
    }
    const conn = this.conn;
    this.conn = null;
    this.connected = false;
    this.peerInfo = null;
    this.latencyMs = null;
    if (conn) {
      conn.closed = true;
      clearTimeout(conn.timer);
      try { conn.sock.destroy(); } catch {}
    }
  }

  /** @param {{manual?: boolean}} [opts] manual: kullanıcı kesti — kendiliğinden yeniden bağlanma */
  disconnect(opts = {}) {
    if (opts.manual) this.autoReconnect = false;
    this._dropActive();
    for (const conn of this.pending) this._close(conn);
  }

  getStatus() {
    return {
      deviceId: this.deviceId,
      deviceName: this.deviceName,
      platform: this.platform,
      role: this.role,
      pin: this.pin,
      pinLockedUntil: this.lockUntil > Date.now() ? this.lockUntil : 0,
      ips: getLocalIPs(),
      port: this.dataPort,
      connected: this.connected,
      peer: this.peerInfo,
      latencyMs: this.latencyMs,
      autoReconnect: this.autoReconnect,
      peers: Array.from(this.discoveredPeers.values()).map((p) => ({ ...p, trusted: !!this.trusted[p.id] })),
      trusted: this.getTrustedList(),
    };
  }
}

module.exports = { GecitNetwork, getLocalIPs, isLanAddress };
