const EventEmitter = require('events');
const dgram = require('dgram');
const net = require('net');
const os = require('os');
const { DISCOVERY_PORT, DATA_PORT } = require('./protocol');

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
  constructor() {
    super();
    this.deviceId = `${os.hostname()}-${Math.random().toString(36).slice(2, 7)}`;
    this.deviceName = os.hostname();
    this.platform = process.platform; // 'win32' | 'darwin'
    this.role = process.platform === 'win32' ? 'host' : 'client';
    this.pin = String(Math.floor(1000 + Math.random() * 9000));

    this.udpSocket = null;
    this.broadcastTimer = null;
    this.pruneTimer = null;
    this.pingTimer = null;

    this.tcpServer = null;
    this.socket = null;
    this.peerInfo = null;
    this.connected = false;
    this.latencyMs = null;

    this.discoveredPeers = new Map(); // id -> { id, name, platform, role, ip, port, lastSeen }
  }

  setRole(role) {
    if (this.role === role) return;
    this.disconnect();
    this.stopServer();
    this.role = role;
    if (this.role === 'host') {
      this.startServer();
    }
    this.emit('state-changed');
  }

  setPin(pin) {
    this.pin = String(pin || '').trim();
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
    if (this.udpSocket) {
      try { this.udpSocket.close(); } catch {}
      this.udpSocket = null;
    }
  }

  startDiscovery() {
    if (this.udpSocket) return;
    const sock = dgram.createSocket({ type: 'udp4', reuseAddr: true });
    this.udpSocket = sock;

    sock.on('error', (err) => {
      this.emit('log', `Keşif soketi uyarısı: ${err.message}`);
    });

    sock.on('message', (msg, rinfo) => {
      try {
        const data = JSON.parse(msg.toString('utf8'));
        if (data.app !== 'gecit' || data.id === this.deviceId) return;
        this.discoveredPeers.set(data.id, {
          id: data.id,
          name: data.name,
          platform: data.platform,
          role: data.role,
          ip: rinfo.address,
          port: data.port || DATA_PORT,
          lastSeen: Date.now(),
        });
        this.emit('peers-updated', Array.from(this.discoveredPeers.values()));
      } catch {}
    });

    sock.bind(DISCOVERY_PORT, () => {
      try {
        sock.setBroadcast(true);
      } catch {}
    });

    this.broadcastTimer = setInterval(() => {
      const payload = Buffer.from(JSON.stringify({
        app: 'gecit',
        id: this.deviceId,
        name: this.deviceName,
        platform: this.platform,
        role: this.role,
        port: DATA_PORT,
      }));
      try {
        sock.send(payload, 0, payload.length, DISCOVERY_PORT, '255.255.255.255');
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

  startServer() {
    if (this.tcpServer) return;
    const server = net.createServer((sock) => {
      if (this.socket) {
        // Sadece tek aktif istemciye izin ver
        try { this.socket.destroy(); } catch {}
      }
      this._attachSocket(sock, true);
    });

    server.on('error', (err) => {
      this.emit('log', `Sunucu hatası: ${err.message}`);
    });

    server.listen(DATA_PORT, '0.0.0.0', () => {
      this.emit('log', `Sunucu hazır (Port ${DATA_PORT}) — IP: ${getLocalIPs().join(', ') || 'yerel'}`);
    });

    this.tcpServer = server;
  }

  stopServer() {
    if (this.tcpServer) {
      try { this.tcpServer.close(); } catch {}
      this.tcpServer = null;
    }
  }

  connectToHost(ip, pin, port = DATA_PORT) {
    this.disconnect();
    this.emit('log', `${ip}:${port} adresine bağlanılıyor...`);
    const sock = net.createConnection({ host: ip, port }, () => {
      this._attachSocket(sock, false);
      this.send({
        t: 'hello',
        name: this.deviceName,
        platform: this.platform,
        pin: String(pin || '').trim(),
      });
    });

    sock.on('error', (err) => {
      this.emit('log', `Bağlantı hatası: ${err.message}`);
      this.emit('disconnected', err.message);
    });
  }

  _attachSocket(sock, isServerSide) {
    sock.setNoDelay(true);
    sock.setKeepAlive(true, 5000);
    this.socket = sock;
    let buffer = '';

    sock.on('data', (chunk) => {
      buffer += chunk.toString('utf8');
      let idx;
      while ((idx = buffer.indexOf('\n')) !== -1) {
        const line = buffer.slice(0, idx).trim();
        buffer = buffer.slice(idx + 1);
        if (!line) continue;
        try {
          const msg = JSON.parse(line);
          this._handleMessage(msg, isServerSide);
        } catch {}
      }
    });

    sock.on('close', () => {
      if (this.socket === sock) {
        const wasConnected = this.connected;
        this.socket = null;
        this.connected = false;
        this.peerInfo = null;
        this.latencyMs = null;
        if (this.pingTimer) {
          clearInterval(this.pingTimer);
          this.pingTimer = null;
        }
        if (wasConnected) {
          this.emit('disconnected', 'Bağlantı kapandı');
        }
      }
    });

    sock.on('error', () => {
      // close olayı temizleyecek
    });
  }

  _handleMessage(msg, isServerSide) {
    if (msg.t === 'hello' && isServerSide) {
      if (this.pin && msg.pin !== this.pin) {
        this.send({ t: 'auth_err', reason: 'PIN kodu hatalı' });
        setTimeout(() => {
          try { if (this.socket) this.socket.end(); } catch {}
        }, 100);
        this.emit('log', `${msg.name || 'Bilinmeyen cihaz'} hatalı PIN ile bağlanmayı denedi.`);
        return;
      }
      this.connected = true;
      this.peerInfo = {
        name: msg.name || 'Uzak Bilgisayar',
        platform: msg.platform || 'darwin',
        ip: this.socket ? this.socket.remoteAddress : '',
      };
      this.send({
        t: 'auth_ok',
        name: this.deviceName,
        platform: this.platform,
      });
      this._startPing();
      this.emit('connected', this.peerInfo);
      return;
    }

    if (msg.t === 'auth_ok' && !isServerSide) {
      this.connected = true;
      this.peerInfo = {
        name: msg.name || 'Ana Bilgisayar',
        platform: msg.platform || 'win32',
        ip: this.socket ? this.socket.remoteAddress : '',
      };
      this._startPing();
      this.emit('connected', this.peerInfo);
      return;
    }

    if (msg.t === 'auth_err' && !isServerSide) {
      this.emit('auth-error', msg.reason || 'Yetkilendirme hatası');
      this.disconnect();
      return;
    }

    if (msg.t === 'ping') {
      this.send({ t: 'pong', ts: msg.ts });
      return;
    }

    if (msg.t === 'pong') {
      const rtt = Math.max(1, Math.round((Date.now() - msg.ts) / 2));
      this.latencyMs = rtt;
      this.emit('latency', rtt);
      return;
    }

    this.emit('message', msg);
  }

  _startPing() {
    if (this.pingTimer) clearInterval(this.pingTimer);
    this.pingTimer = setInterval(() => {
      if (this.connected) {
        this.send({ t: 'ping', ts: Date.now() });
      }
    }, 2000);
  }

  send(obj) {
    if (!this.socket || this.socket.destroyed) return false;
    try {
      this.socket.write(JSON.stringify(obj) + '\n');
      return true;
    } catch {
      return false;
    }
  }

  disconnect() {
    if (this.pingTimer) {
      clearInterval(this.pingTimer);
      this.pingTimer = null;
    }
    if (this.socket) {
      try { this.socket.destroy(); } catch {}
      this.socket = null;
    }
    this.connected = false;
    this.peerInfo = null;
    this.latencyMs = null;
  }

  getStatus() {
    return {
      deviceId: this.deviceId,
      deviceName: this.deviceName,
      platform: this.platform,
      role: this.role,
      pin: this.pin,
      ips: getLocalIPs(),
      port: DATA_PORT,
      connected: this.connected,
      peer: this.peerInfo,
      latencyMs: this.latencyMs,
      peers: Array.from(this.discoveredPeers.values()),
    };
  }
}

module.exports = { GecitNetwork, getLocalIPs };
