const EventEmitter = require('events');
const { spawn, execFileSync } = require('child_process');
const path = require('path');
const fs = require('fs');

class AgentBridge extends EventEmitter {
  constructor() {
    super();
    this.proc = null;
    this.ready = false;
    this.accessibilityGranted = true;
    this.screenSize = { width: 1920, height: 1080 };
    this.buffer = '';
  }

  start() {
    if (this.proc) return;
    const rootDir = path.join(__dirname, '..');

    if (process.platform === 'win32') {
      // Derlenmiş motor doğrudan çalıştırılır (PowerShell ve "ExecutionPolicy Bypass" kullanılmaz).
      const exePath = path.join(rootDir, 'native', 'win', 'GecitWinAgent.exe');
      const csPath = path.join(rootDir, 'native', 'win', 'GecitWinAgent.cs');

      let needsBuild = !fs.existsSync(exePath);
      try {
        // Kaynak kod motordan yeniyse yeniden derle
        if (!needsBuild) needsBuild = fs.statSync(csPath).mtimeMs > fs.statSync(exePath).mtimeMs;
      } catch {}

      if (needsBuild) {
        const csc = path.join(process.env.WINDIR || 'C:\\Windows', 'Microsoft.NET', 'Framework64', 'v4.0.30319', 'csc.exe');
        try {
          execFileSync(csc, ['/nologo', '/optimize+', '/target:exe', `/out:${exePath}`, csPath], { windowsHide: true });
        } catch (err) {
          if (!fs.existsSync(exePath)) {
            this.emit('error', `Windows motoru derlenemedi (.NET Framework 4 gerekli): ${err.message}`);
            return;
          }
        }
      }
      this._spawnAgent(exePath, []);
    } else if (process.platform === 'darwin') {
      const binPath = path.join(rootDir, 'native', 'mac', 'GecitMacAgent');
      const swiftPath = path.join(rootDir, 'native', 'mac', 'GecitMacAgent.swift');

      let needsBuild = !fs.existsSync(binPath);
      try {
        // Kaynak kod motordan yeniyse (güncelleme sonrası) yeniden derle
        if (!needsBuild) needsBuild = fs.statSync(swiftPath).mtimeMs > fs.statSync(binPath).mtimeMs;
      } catch {}

      if (needsBuild) {
        try {
          execFileSync('swiftc', ['-O', swiftPath, '-o', binPath]);
        } catch (err) {
          if (!fs.existsSync(binPath)) {
            this.emit('error', `macOS motoru derlenemedi (Xcode Command Line Tools gerekli): ${err.message}`);
            return;
          }
          this.emit('log', `macOS motoru yeniden derlenemedi, eski sürüm kullanılıyor: ${String(err.message).slice(0, 300)}`);
        }
      }
      this._spawnAgent(binPath, []);
    } else {
      this.emit('error', `Desteklenmeyen işletim sistemi: ${process.platform}`);
    }
  }

  _spawnAgent(binaryPath, args = []) {
    this.proc = spawn(binaryPath, args, {
      stdio: ['pipe', 'pipe', 'pipe'],
      windowsHide: true,
    });

    this.proc.stdout.on('data', (chunk) => {
      this.buffer += chunk.toString('utf8');
      let idx;
      while ((idx = this.buffer.indexOf('\n')) !== -1) {
        const line = this.buffer.slice(0, idx).trim();
        this.buffer = this.buffer.slice(idx + 1);
        if (line) this._parseLine(line);
      }
    });

    this.proc.stderr.on('data', (chunk) => {
      const text = chunk.toString('utf8').trim();
      if (text) this.emit('log', `[Motor] ${text}`);
    });

    this.proc.on('exit', (code) => {
      this.ready = false;
      this.proc = null;
      this.emit('exit', code);
    });
  }

  _parseLine(line) {
    const parts = line.split('|');
    const cmd = parts[0];

    if (cmd === 'READY') {
      this.ready = true;
      this.screenSize = {
        width: parseInt(parts[1], 10) || 1920,
        height: parseInt(parts[2], 10) || 1080,
      };
      this.emit('ready', this.screenSize);
    } else if (cmd === 'PERM') {
      this.accessibilityGranted = parts[1] === '1';
      this.emit('permission', this.accessibilityGranted);
    } else if (cmd === 'EDGE') {
      this.emit('edge', { edge: parts[1], ratio: parseFloat(parts[2]) || 0.5 });
    } else if (cmd === 'RETURN') {
      this.emit('return', { edge: parts[1], ratio: parseFloat(parts[2]) || 0.5 });
    } else if (cmd === 'MM') {
      this.emit('mm', { dx: parseInt(parts[1], 10) || 0, dy: parseInt(parts[2], 10) || 0 });
    } else if (cmd === 'MB') {
      this.emit('mb', { button: parts[1], down: parts[2] === '1' });
    } else if (cmd === 'MW') {
      this.emit('mw', { dx: parseInt(parts[1], 10) || 0, dy: parseInt(parts[2], 10) || 0 });
    } else if (cmd === 'KB') {
      // parts[5]: tuşun Windows klavye düzeninde ürettiği karakter(ler), UTF-16 hex ("0131.0041")
      let text = '';
      if (parts[5]) {
        text = parts[5]
          .split('.')
          .map((h) => String.fromCharCode(parseInt(h, 16) || 0))
          .join('');
      }
      this.emit('kb', {
        vk: parseInt(parts[1], 10) || 0,
        scan: parseInt(parts[2], 10) || 0,
        down: parts[3] === '1',
        extended: parts[4] === '1',
        text,
      });
    } else if (cmd === 'KBTYPE') {
      this.emit('kbtype', parts[1] === 'iso' ? 'iso' : 'ansi');
    } else if (cmd === 'ESCAPE') {
      this.emit('escape');
    } else if (cmd === 'ERROR') {
      this.emit('error', parts.slice(1).join('|'));
    } else if (cmd === 'LOG') {
      this.emit('log', parts.slice(1).join('|'));
    }
  }

  send(line) {
    if (!this.proc || !this.proc.stdin || this.proc.stdin.destroyed) return;
    try {
      this.proc.stdin.write(line + '\n');
    } catch {}
  }

  // min/max: kenar boyunca geçişin açık olduğu aralık (0..1)
  configureEdge(edge, enabled, delayMs = 0, min = 0, max = 1) {
    this.send(`CONFIG|${edge}|${enabled ? 1 : 0}|${Math.round(delayMs)}|${Number(min).toFixed(4)}|${Number(max).toFixed(4)}`);
  }

  setCapture(enabled) {
    this.send(`CAPTURE|${enabled ? 1 : 0}`);
  }

  warp(edge, ratio) {
    this.send(`WARP|${edge}|${Number(ratio).toFixed(4)}`);
  }

  // macOS Client commands
  macEnter(entryEdge, ratio) {
    this.send(`ENTER|${entryEdge}|${Number(ratio).toFixed(4)}`);
  }

  macLeave() {
    this.send('LEAVE');
  }

  macMouseMove(dx, dy) {
    this.send(`MM|${dx}|${dy}`);
  }

  macMouseButton(button, down) {
    this.send(`MB|${button}|${down ? 1 : 0}`);
  }

  macMouseWheel(dx, dy) {
    this.send(`MW|${dx}|${dy}`);
  }

  // text: tuşla birlikte yazılacak karakter(ler). Hex olarak iletilir ki "|" ve satır sonu
  // gibi karakterler motor protokolünü bozamasın.
  macKey(keyCode, down, text = '') {
    const hex = Array.from({ length: text.length }, (_, i) => text.charCodeAt(i).toString(16).padStart(4, '0')).join('.');
    this.send(`KB|${keyCode}|${down ? 1 : 0}|${hex}`);
  }

  stop() {
    if (this.proc) {
      this.send('QUIT');
      setTimeout(() => {
        if (this.proc) {
          try { this.proc.kill(); } catch {}
        }
      }, 300);
    }
  }
}

module.exports = { AgentBridge };
