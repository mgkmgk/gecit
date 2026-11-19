const { app, BrowserWindow, ipcMain, Tray, Menu, nativeImage, safeStorage, screen } = require('electron');
const clipIO = require('./clipboard-io');
const path = require('path');
const fs = require('fs');
const os = require('os');
const net = require('net');
const { GecitNetwork, isLanAddress } = require('./network');
const { AgentBridge } = require('./agent-bridge');
const crypto = require('crypto');
const { OPPOSITE_EDGE, mapWinKeyToMacKeyCode } = require('./protocol');
const { sendBlob, BlobReceiver, isBlobMessage, MAX_BLOB_BYTES } = require('./blob');

if (process.platform === 'win32') app.setAppUserModelId('com.gecit.app');

const gotLock = app.requestSingleInstanceLock();
if (!gotLock) {
  app.quit();
} else {
  app.on('second-instance', () => showWindow());
}

let mainWindow = null;
let tray = null;
let isQuitting = false;

// Açılışta (login item) --hidden ile başlatılırsa pencere gösterilmez, sadece tepsi simgesi olur
const startHidden = process.argv.includes('--hidden');

const network = new GecitNetwork();
const agent = new AgentBridge();

const EDGES = ['right', 'left', 'top', 'bottom'];
const MAX_CLIP_CHARS = 200000;

const state = {
  bridgeEnabled: true,
  // Uzak ekranın konumu: hangi kenarda ve o kenar boyunca ne kadar kaydırılmış
  // (offset, bu ekranın kenar uzunluğu cinsinden; 0 = üst/sol hizalı)
  layout: { edge: 'right', offset: 0 },
  localScreen: { w: 1920, h: 1080 },
  remoteScreen: { w: 1440, h: 900 },
  localKeyboard: 'ansi', // bu bilgisayarın fiziksel klavye tipi (macOS motoru bildirir)
  remoteKeyboard: 'ansi', // karşı bilgisayarın klavye tipi: 'iso' | 'ansi'
  activeTarget: 'local', // 'local' | 'remote'
  swapCtrlCmd: true,
  clipboardSync: true,
  mouseSensitivity: 1.0,
  edgeDelayMs: 0,
  agentReady: false,
  accessibilityGranted: true,
  lastError: null,
  launchAtLogin: true, // Bilgisayar açılınca arka planda başlat
  showInDock: false, // macOS: Dock'ta görünsün mü (kapalıyken sadece menü çubuğu simgesi)
  platform: process.platform,
};

// --- Kalıcı Ayarlar ---
const PERSISTED_KEYS = [
  'bridgeEnabled', 'swapCtrlCmd', 'clipboardSync',
  'mouseSensitivity', 'edgeDelayMs', 'launchAtLogin', 'showInDock',
];

function settingsPath() {
  return path.join(app.getPath('userData'), 'settings.json');
}

function clamp(value, min, max) {
  return Math.max(min, Math.min(max, value));
}

function toInt(value, min, max) {
  const n = Math.trunc(Number(value));
  return Number.isFinite(n) ? clamp(n, min, max) : 0;
}

// Tuşla birlikte gelen karakter: kısa olmalı ve denetim karakteri içermemeli
function cleanKeyText(value) {
  if (typeof value !== 'string' || value.length === 0 || value.length > 8) return '';
  for (let i = 0; i < value.length; i++) {
    const code = value.charCodeAt(i);
    if (code < 0x20 || code === 0x7f) return '';
  }
  return value;
}

function validScreen(s) {
  if (!s || typeof s !== 'object') return null;
  const w = Math.round(Number(s.w));
  const h = Math.round(Number(s.h));
  if (!Number.isFinite(w) || !Number.isFinite(h) || w < 200 || h < 200 || w > 20000 || h > 20000) return null;
  return { w, h };
}

function loadSettings() {
  try {
    const saved = JSON.parse(fs.readFileSync(settingsPath(), 'utf8'));
    for (const key of PERSISTED_KEYS) {
      if (key in saved && typeof saved[key] === typeof state[key]) state[key] = saved[key];
    }
    if (saved.layout && EDGES.includes(saved.layout.edge) && Number.isFinite(saved.layout.offset)) {
      state.layout = { edge: saved.layout.edge, offset: saved.layout.offset };
    } else if (EDGES.includes(saved.edge)) {
      state.layout = { edge: saved.edge, offset: 0 }; // eski sürüm ayarı
    }
    const remote = validScreen(saved.remoteScreen);
    if (remote) state.remoteScreen = remote;
  } catch {}
}

// --- Güvenilen cihaz deposu ---
// Cihaz kimliği ve hatırlama anahtarları işletim sisteminin kasasıyla şifrelenir
// (Windows: DPAPI, macOS: Anahtar Zinciri). Kasa yoksa yalnızca kullanıcının okuyabildiği dosyaya yazılır.
function makeTrustStore() {
  const encPath = path.join(app.getPath('userData'), 'trust.bin');
  const plainPath = path.join(app.getPath('userData'), 'trust.json');
  const canEncrypt = () => {
    try { return safeStorage.isEncryptionAvailable(); } catch { return false; }
  };
  return {
    load() {
      try {
        if (fs.existsSync(encPath) && canEncrypt()) {
          return JSON.parse(safeStorage.decryptString(fs.readFileSync(encPath)));
        }
      } catch {}
      try {
        if (fs.existsSync(plainPath)) return JSON.parse(fs.readFileSync(plainPath, 'utf8'));
      } catch {}
      return null;
    },
    save(data) {
      const json = JSON.stringify(data);
      fs.mkdirSync(path.dirname(encPath), { recursive: true });
      if (canEncrypt()) {
        fs.writeFileSync(encPath, safeStorage.encryptString(json), { mode: 0o600 });
        if (fs.existsSync(plainPath)) fs.unlinkSync(plainPath);
      } else {
        fs.writeFileSync(plainPath, json, { mode: 0o600 });
      }
    },
  };
}

// --- Ekran Yerleşimi Hesapları ---
function edgeLengths() {
  const vertical = state.layout.edge === 'left' || state.layout.edge === 'right';
  return {
    L: Math.max(1, vertical ? state.localScreen.h : state.localScreen.w),
    R: Math.max(1, vertical ? state.remoteScreen.h : state.remoteScreen.w),
  };
}

// İki ekranın en az bir miktar üst üste gelmesini sağla (aksi halde geçiş yapılamaz)
function clampOffset(offset) {
  const { L, R } = edgeLengths();
  const minOverlap = 0.15 * Math.min(L, R);
  return clamp(Number(offset) || 0, -(R - minOverlap) / L, (L - minOverlap) / L);
}

// Bu ekranın kenarında, uzak ekrana geçişin açık olduğu aralık (0..1)
function edgeRange() {
  const { L, R } = edgeLengths();
  const start = state.layout.offset * L;
  const a = Math.max(0, start);
  const b = Math.min(L, start + R);
  if (b <= a) return { min: 0, max: 1 };
  return { min: a / L, max: b / L };
}

function localToRemoteRatio(ratio) {
  const { L, R } = edgeLengths();
  return clamp((ratio * L - state.layout.offset * L) / R, 0, 1);
}

function remoteToLocalRatio(ratio) {
  const { L, R } = edgeLengths();
  return clamp((state.layout.offset * L + ratio * R) / L, 0.02, 0.98);
}

function refreshLocalScreen() {
  try {
    const { width, height } = screen.getPrimaryDisplay().size;
    state.localScreen = { w: width, h: height };
  } catch {}
}

// Bağlantı kurulunca: ekran boyutunu bildir; sunucu ayrıca yerleşimi gönderir
function sendScreenInfo() {
  if (!network.connected) return;
  // caps: desteklenen protokol ekleri ("blob" = görsel pano aktarımı)
  network.send({ t: 'info', screen: state.localScreen, kb: state.localKeyboard, caps: ['blob'] });
  if (network.role === 'host') {
    network.send({ t: 'layout', edge: state.layout.edge, offset: state.layout.offset });
  }
}

function saveSettings() {
  try {
    const out = {};
    for (const key of PERSISTED_KEYS) out[key] = state[key];
    if (network.role === 'host') {
      // İstemcide yerleşim sunucudan gelir; yalnızca sunucu kendi yerleşimini saklar
      out.layout = state.layout;
      out.remoteScreen = state.remoteScreen;
    }
    fs.mkdirSync(path.dirname(settingsPath()), { recursive: true });
    fs.writeFileSync(settingsPath(), JSON.stringify(out, null, 2));
  } catch {}
}

// --- Açılışta Başlat ---
const MAC_LAUNCH_AGENT = path.join(os.homedir(), 'Library', 'LaunchAgents', 'com.gecit.app.plist');

function loginArgs() {
  // Geliştirme modunda electron.exe'ye proje klasörü de verilmeli
  return app.isPackaged ? ['--hidden'] : [app.getAppPath(), '--hidden'];
}

function xmlEscape(str) {
  return String(str).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
}

function applyLaunchAtLogin() {
  const enabled = !!state.launchAtLogin;
  try {
    if (process.platform === 'win32') {
      app.setLoginItemSettings({ openAtLogin: enabled, name: 'Gecit', path: process.execPath, args: loginArgs() });
    } else if (process.platform === 'darwin') {
      // LaunchAgent: hem geliştirme modunda (electron .) hem paketli uygulamada çalışır
      if (enabled) {
        const programArgs = [process.execPath, ...loginArgs()]
          .map((a) => `    <string>${xmlEscape(a)}</string>`)
          .join('\n');
        const plist = `<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key>
  <string>com.gecit.app</string>
  <key>ProgramArguments</key>
  <array>
${programArgs}
  </array>
  <key>RunAtLoad</key>
  <true/>
  <key>ProcessType</key>
  <string>Interactive</string>
</dict>
</plist>
`;
        fs.mkdirSync(path.dirname(MAC_LAUNCH_AGENT), { recursive: true });
        fs.writeFileSync(MAC_LAUNCH_AGENT, plist);
      } else if (fs.existsSync(MAC_LAUNCH_AGENT)) {
        fs.unlinkSync(MAC_LAUNCH_AGENT);
      }
    }
  } catch (err) {
    emitLog(`Açılışta başlatma ayarı uygulanamadı: ${err.message}`, 'error');
  }
}

// --- macOS Dock Görünürlüğü ---
function applyDock() {
  if (process.platform !== 'darwin' || !app.dock) return;
  if (state.showInDock) app.dock.show();
  else app.dock.hide();
}

function showWindow() {
  if (!mainWindow) return;
  if (mainWindow.isMinimized()) mainWindow.restore();
  mainWindow.show();
  mainWindow.focus();
  if (process.platform === 'darwin') app.focus({ steal: true });
}

let lastClipText = '';
let lastImageSig = '';
let imageTick = 0;
let clipTimer = null;
const blobReceiver = new BlobReceiver();

function createPortalIcon(size = 32, scaleFactor = 1) {
  const buf = Buffer.alloc(size * size * 4);
  const cx = (size - 1) / 2;
  const cy = (size - 1) / 2;
  const rOuter = size * 0.44;
  const rInner = size * 0.24;

  for (let y = 0; y < size; y++) {
    for (let x = 0; x < size; x++) {
      const dx = x - cx;
      const dy = y - cy;
      const d = Math.sqrt(dx * dx + dy * dy);
      const idx = (y * size + x) * 4;

      if (d <= rOuter && d >= rInner) {
        // Gradient emerald -> cyan (BGRA)
        const t = x / size;
        const r = Math.round(16 * (1 - t) + 6 * t);
        const g = Math.round(185 * (1 - t) + 182 * t);
        const b = Math.round(129 * (1 - t) + 212 * t);
        buf[idx] = b;
        buf[idx + 1] = g;
        buf[idx + 2] = r;
        buf[idx + 3] = 255;
      } else if (d < rInner) {
        // Dark core with subtle glow
        buf[idx] = 28;
        buf[idx + 1] = 22;
        buf[idx + 2] = 16;
        buf[idx + 3] = 240;
      } else {
        buf[idx + 3] = 0;
      }
    }
  }
  return nativeImage.createFromBitmap(buf, { width: size, height: size, scaleFactor });
}

function getFullState() {
  return {
    ...state,
    network: network.getStatus(),
  };
}

function broadcastState() {
  if (mainWindow && !mainWindow.isDestroyed()) {
    mainWindow.webContents.send('gecit:state', getFullState());
  }
  updateTrayTooltip();
}

function emitLog(message, level = 'info') {
  const entry = {
    time: new Date().toLocaleTimeString('tr-TR', { hour12: false }),
    level,
    message,
  };
  if (mainWindow && !mainWindow.isDestroyed()) {
    mainWindow.webContents.send('gecit:log', entry);
  }
  // Terminalden başlatıldığında günlük orada da görünsün (pano içeriği/tuşlar asla yazılmaz)
  console.log(`[${entry.time}] ${level}: ${message}`);
}

// GECIT_DEBUG=1: gelen/giden mesaj türleri terminale yazılır (içerik yazılmaz)
const DEBUG = process.env.GECIT_DEBUG === '1';
function debugLog(text) {
  if (DEBUG) console.log(`[hata ayıklama] ${text}`);
}

function syncAgentConfig() {
  if (process.platform === 'win32' && agent.ready) {
    const enabled = network.role === 'host' && network.connected && state.bridgeEnabled;
    const range = edgeRange();
    agent.configureEdge(state.layout.edge, enabled, state.edgeDelayMs, range.min, range.max);
  }
}

function updateTrayTooltip() {
  if (!tray) return;
  const connText = network.connected
    ? `Bağlı: ${network.peerInfo?.name || 'Cihaz'} (${state.activeTarget === 'remote' ? 'Uzak Ekran' : 'Bu Ekran'})`
    : 'Bağlantı bekleniyor';
  tray.setToolTip(`Geçit — ${connText}`);
}

function createWindow() {
  const icon = createPortalIcon(32);
  // Başlık çubuğu: Windows'ta yerel —/☐/✕ düğmeleri, macOS'ta yerel trafik ışıkları
  const platformChrome = process.platform === 'darwin'
    ? { titleBarStyle: 'hiddenInset', trafficLightPosition: { x: 18, y: 18 } }
    : {
        titleBarStyle: 'hidden',
        titleBarOverlay: { color: '#0f1622', symbolColor: '#94a3b8', height: 52 },
      };

  mainWindow = new BrowserWindow({
    // Sabit boyut: arayüz ve ekran çizimleri bu boyuta göre oranlanır
    width: 1040,
    height: 700,
    useContentSize: true,
    resizable: false,
    maximizable: false,
    fullscreenable: false,
    show: !startHidden,
    backgroundColor: '#0b0f17',
    icon,
    ...platformChrome,
    webPreferences: {
      preload: path.join(__dirname, 'preload.js'),
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: true,
    },
  });

  mainWindow.loadFile(path.join(__dirname, 'renderer', 'index.html'));

  // Arayüz yalnızca kendi yerel dosyasını gösterir: başka sayfaya gitme ve yeni pencere açma kapalı
  mainWindow.webContents.setWindowOpenHandler(() => ({ action: 'deny' }));
  mainWindow.webContents.on('will-navigate', (e) => e.preventDefault());

  mainWindow.on('close', (e) => {
    if (!isQuitting) {
      e.preventDefault();
      mainWindow.hide();
    }
  });
}

function buildTrayMenu() {
  if (!tray) return;
  const items = [
    { label: 'Geçit Penceresini Aç', click: () => showWindow() },
    { label: 'Kontrolü Bu Ekrana Geri Al', click: () => forceLocalControl() },
    { type: 'separator' },
    {
      label: 'Bilgisayar Açılınca Başlat',
      type: 'checkbox',
      checked: !!state.launchAtLogin,
      click: (item) => updateSettings({ launchAtLogin: item.checked }),
    },
  ];
  if (process.platform === 'darwin') {
    items.push({
      label: "Dock'ta Göster",
      type: 'checkbox',
      checked: !!state.showInDock,
      click: (item) => updateSettings({ showInDock: item.checked }),
    });
  }
  items.push(
    { type: 'separator' },
    {
      label: 'Çıkış',
      click: () => {
        isQuitting = true;
        app.quit();
      },
    },
  );
  tray.setContextMenu(Menu.buildFromTemplate(items));
}

function createTray() {
  // macOS menü çubuğu için retina (2x) simge
  tray = new Tray(process.platform === 'darwin' ? createPortalIcon(32, 2) : createPortalIcon(16));
  buildTrayMenu();
  if (process.platform === 'win32') {
    // Windows: tek tıkla pencereyi aç (sağ tık menüyü açar)
    tray.on('click', () => showWindow());
  }
  tray.on('double-click', () => showWindow());
  updateTrayTooltip();
}

function forceLocalControl() {
  state.activeTarget = 'local';
  if (process.platform === 'win32') {
    agent.setCapture(false);
  }
  if (network.connected) {
    network.send({ t: 'leave' });
  }
  emitLog('Kontrol bu bilgisayara geri alındı.', 'warn');
  broadcastState();
}

// Pano yoklaması. Electron 45'te pano arayüzü eşzamansızdır; aynı anda iki okuma olmasın diye
// "meşgul" bayrağı kullanılır.
let clipBusy = false;

async function startClipboardWatcher() {
  clipBusy = true;
  try {
    lastClipText = await clipIO.readText();
    lastImageSig = pngSignature(await clipIO.readPng());
  } finally {
    clipBusy = false;
  }
  clipTimer = setInterval(() => { pollClipboard(); }, 700);
}

async function pollClipboard() {
    if (clipBusy || !state.clipboardSync || !network.connected) return;
    clipBusy = true;
    try {
      const current = await clipIO.readText();
      if (current) {
        // Metin varsa metin gider
        if (current !== lastClipText && current.length <= MAX_CLIP_CHARS) {
          lastClipText = current;
          // Kodlanmış hali tek çerçeveye (1 MiB) sığmalı; aksi halde karşı taraf bağlantıyı keser
          if (Buffer.byteLength(JSON.stringify({ t: 'clip', text: current })) > 1024 * 1024 - 64) {
            emitLog('Panodaki metin çok büyük, gönderilmedi.', 'warn');
            return;
          }
          if (network.send({ t: 'clip', text: current })) {
            emitLog(`Pano metni karşıya gönderildi (${current.length} karakter).`);
          }
        }
        return;
      }

      // Görsel: karşı taraf destekliyorsa. Görseli okumak pahalı olduğu için ~2 sn'de bir bakılır.
      if (!state.peerBlob || ++imageTick % 3 !== 0) return;
      const png = await clipIO.readPng();
      const sig = pngSignature(png);
      if (!sig || sig === lastImageSig) return;
      lastImageSig = sig;
      if (png.length > MAX_BLOB_BYTES) {
        emitLog('Panodaki görsel çok büyük, gönderilmedi.', 'warn');
        return;
      }
      if (sendBlob((m) => network.send(m), 'clip-image', 'image/png', png)) {
        emitLog(`Panodaki görsel karşıya gönderildi (${Math.max(1, Math.round(png.length / 1024))} KB).`);
      }
    } catch (err) {
      debugLog(`pano yoklama hatası: ${err.message}`);
    } finally {
      clipBusy = false;
    }
}

// PNG verisinin kısa imzası (panodaki görsel değişti mi diye bakmak için); veri yoksa ''
function pngSignature(png) {
  if (!png || png.length === 0) return '';
  return `${png.length}:${crypto.createHash('sha1').update(png).digest('hex')}`;
}

// Karşıdan gelen metni panoya yazar
async function putClipboardText(text) {
  lastClipText = text;
  clipBusy = true;
  try {
    await clipIO.writeText(text);
    emitLog(`Karşıdan gelen metin panoya alındı (${text.length} karakter).`);
  } catch (err) {
    emitLog(`Gelen metin panoya yazılamadı: ${err.message}`, 'error');
  } finally {
    clipBusy = false;
  }
}

// Karşıdan gelen PNG'yi panoya yazar (yalnızca gerçek ve makul boyutlu PNG kabul edilir)
async function putClipboardImage(png) {
  const magic = Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
  if (png.length < 33 || !png.subarray(0, 8).equals(magic)) return;
  const width = png.readUInt32BE(16);
  const height = png.readUInt32BE(20);
  if (width < 1 || height < 1 || width > 16384 || height > 16384 || width * height > 64e6) {
    emitLog('Gelen görsel çok büyük, panoya yazılmadı.', 'warn');
    return;
  }
  clipBusy = true;
  try {
    await clipIO.writePng(png);
    lastClipText = '';
    // Kendi yazdığımızı geri gönderme: işletim sistemi veriyi yeniden kodlayabileceği için
    // imza, panodan geri okunan veriden alınır
    lastImageSig = pngSignature(await clipIO.readPng()) || pngSignature(png);
    emitLog(`Karşıdan gelen görsel panoya alındı (${width}×${height}) — yapıştırılabilir.`, 'ok');
  } catch (err) {
    emitLog(`Gelen görsel panoya yazılamadı: ${err.message}`, 'error');
  } finally {
    clipBusy = false;
  }
}

// --- Native Agent Events ---
agent.on('ready', (size) => {
  state.agentReady = true;
  emitLog(`Yerel giriş motoru hazır (${size.width}×${size.height}).`, 'ok');
  syncAgentConfig();
  broadcastState();
});

agent.on('permission', (granted) => {
  state.accessibilityGranted = granted;
  if (!granted) {
    emitLog('macOS Erişilebilirlik izni gerekli: Sistem Ayarları > Gizlilik ve Güvenlik > Erişilebilirlik.', 'warn');
  }
  broadcastState();
});

agent.on('edge', ({ edge, ratio }) => {
  if (!network.connected || network.role !== 'host') {
    agent.setCapture(false);
    return;
  }
  state.activeTarget = 'remote';
  const entryEdge = OPPOSITE_EDGE[edge] || 'left';
  network.send({ t: 'enter', edge: entryEdge, ratio: localToRemoteRatio(ratio) });
  broadcastState();
});

agent.on('mm', ({ dx, dy }) => {
  if (state.activeTarget === 'remote' && network.connected) {
    const sdx = Math.round(dx * state.mouseSensitivity);
    const sdy = Math.round(dy * state.mouseSensitivity);
    if (sdx !== 0 || sdy !== 0) {
      network.send({ t: 'mm', dx: sdx, dy: sdy });
    }
  }
});

agent.on('mb', ({ button, down }) => {
  if (state.activeTarget === 'remote' && network.connected) {
    network.send({ t: 'mb', b: button, d: down ? 1 : 0 });
  }
});

agent.on('mw', ({ dx, dy }) => {
  if (state.activeTarget === 'remote' && network.connected) {
    network.send({ t: 'mw', dx, dy });
  }
});

agent.on('kb', ({ vk, scan, extended, down, text }) => {
  if (state.activeTarget === 'remote' && network.connected) {
    const macCode = mapWinKeyToMacKeyCode(vk, scan, extended, state.swapCtrlCmd, state.remoteKeyboard);
    if (macCode !== null) {
      const msg = { t: 'kb', k: macCode, d: down ? 1 : 0 };
      // c: Windows klavye düzeninin bu tuş için ürettiği karakter — Mac'te aynen yazılır
      if (down && text) msg.c = text;
      network.send(msg);
    }
  }
});

// macOS: fiziksel klavye tipi (ISO/ANSI) sunucuya bildirilir
agent.on('kbtype', (type) => {
  state.localKeyboard = type;
  sendScreenInfo();
});

agent.on('escape', () => {
  state.activeTarget = 'local';
  if (network.connected) network.send({ t: 'leave' });
  emitLog('Acil kurtarma (Ctrl+Alt+Esc) kullanıldı — kontrol geri alındı.', 'warn');
  broadcastState();
});

agent.on('return', ({ edge, ratio }) => {
  // macOS client edge crossed back to Windows host
  state.activeTarget = 'local';
  if (network.connected) {
    network.send({ t: 'return', edge, ratio });
  }
  broadcastState();
});

agent.on('error', (msg) => {
  state.lastError = msg;
  emitLog(msg, 'error');
  broadcastState();
});

agent.on('log', (msg) => emitLog(msg));

// --- Network Events ---
network.on('peers-updated', () => broadcastState());
network.on('latency', () => broadcastState());
network.on('state-changed', () => {
  syncAgentConfig();
  broadcastState();
});

network.on('connected', (peer) => {
  state.lastError = null;
  state.activeTarget = 'local';
  emitLog(`${peer.name} (${peer.platform === 'darwin' ? 'macOS' : 'Windows'}) ile şifreli geçit açıldı!`, 'ok');
  sendScreenInfo();
  syncAgentConfig();
  broadcastState();
});

network.on('disconnected', (reason) => {
  if (state.activeTarget === 'remote' && process.platform === 'win32') {
    agent.setCapture(false);
  }
  state.activeTarget = 'local';
  state.peerBlob = false;
  blobReceiver.reset();
  emitLog(`Bağlantı kesildi${reason ? ': ' + reason : ''}.`, 'warn');
  syncAgentConfig();
  broadcastState();
});

network.on('auth-error', (reason) => {
  state.lastError = reason;
  emitLog(`Eşleştirme reddedildi: ${reason}`, 'error');
  broadcastState();
});

network.on('log', (msg) => emitLog(msg));

network.on('message', (msg) => {
  // Ağdan gelen her alan doğrulanır/sayıya çevrilir: yerel motora ham metin asla iletilmez
  if (msg.t !== 'mm' && msg.t !== 'blob_chunk') debugLog(`gelen mesaj: ${msg.t}`);

  if (msg.t === 'clip') {
    if (state.clipboardSync && typeof msg.text === 'string' && msg.text.length <= MAX_CLIP_CHARS) {
      putClipboardText(msg.text);
    }
    return;
  }

  if (isBlobMessage(msg)) {
    if (!state.clipboardSync) return;
    const blob = blobReceiver.handle(msg);
    if (blob && blob.kind === 'clip-image' && blob.mime === 'image/png') putClipboardImage(blob.data);
    return;
  }

  if (msg.t === 'info') {
    state.remoteKeyboard = msg.kb === 'iso' ? 'iso' : 'ansi';
    state.peerBlob = Array.isArray(msg.caps) && msg.caps.includes('blob');
    const remote = validScreen(msg.screen);
    if (remote) {
      state.remoteScreen = remote;
      if (network.peerInfo) network.peerInfo.screen = remote;
      if (network.role === 'host') {
        state.layout.offset = clampOffset(state.layout.offset);
        saveSettings();
        syncAgentConfig();
        network.send({ t: 'layout', edge: state.layout.edge, offset: state.layout.offset });
      }
      broadcastState();
    }
    return;
  }

  // Host receives return from Client
  if (network.role === 'host') {
    if (msg.t === 'return') {
      const ratio = Number(msg.ratio);
      state.activeTarget = 'local';
      agent.warp(state.layout.edge, remoteToLocalRatio(Number.isFinite(ratio) ? clamp(ratio, 0, 1) : 0.5));
      broadcastState();
    }
    return;
  }

  // İstemci: sunucunun yerleşimini kendi bakış açısına çevirip göster (salt okunur)
  if (msg.t === 'layout') {
    const offset = Number(msg.offset);
    if (EDGES.includes(msg.edge) && Number.isFinite(offset)) {
      const vertical = msg.edge === 'left' || msg.edge === 'right';
      const hostLen = Math.max(1, vertical ? state.remoteScreen.h : state.remoteScreen.w);
      const myLen = Math.max(1, vertical ? state.localScreen.h : state.localScreen.w);
      state.layout = { edge: OPPOSITE_EDGE[msg.edge], offset: clamp((-offset * hostLen) / myLen, -10, 10) };
      broadcastState();
    }
    return;
  }

  // Client receives input from Host (macOS)
  if (process.platform === 'darwin') {
    if (msg.t === 'enter') {
      const ratio = Number(msg.ratio);
      state.activeTarget = 'remote';
      agent.macEnter(EDGES.includes(msg.edge) ? msg.edge : 'left', Number.isFinite(ratio) ? clamp(ratio, 0, 1) : 0.5);
      broadcastState();
    } else if (msg.t === 'leave') {
      state.activeTarget = 'local';
      agent.macLeave();
      broadcastState();
    } else if (msg.t === 'mm') {
      agent.macMouseMove(toInt(msg.dx, -10000, 10000), toInt(msg.dy, -10000, 10000));
    } else if (msg.t === 'mb') {
      if (['left', 'right', 'middle'].includes(msg.b)) agent.macMouseButton(msg.b, msg.d === 1);
    } else if (msg.t === 'mw') {
      agent.macMouseWheel(toInt(msg.dx, -12000, 12000), toInt(msg.dy, -12000, 12000));
    } else if (msg.t === 'kb') {
      agent.macKey(toInt(msg.k, 0, 255), msg.d === 1, msg.d === 1 ? cleanKeyText(msg.c) : '');
    }
  }
});

// --- IPC Handlers ---
ipcMain.handle('gecit:get-state', () => getFullState());

ipcMain.handle('gecit:set-role', (_e, role) => {
  if (role === 'host' || role === 'client') {
    network.setRole(role);
    emitLog(`Mod değiştirildi: ${role === 'host' ? 'Ana Bilgisayar (Sunucu)' : 'Bağlı Bilgisayar (İstemci)'}`);
    syncAgentConfig();
    broadcastState();
  }
  return getFullState();
});

ipcMain.handle('gecit:set-layout', (_e, layout) => {
  // Yerleşimi yalnızca sunucu (ana bilgisayar) belirler
  if (network.role === 'host' && layout && EDGES.includes(layout.edge) && Number.isFinite(Number(layout.offset))) {
    state.layout.edge = layout.edge;
    state.layout.offset = clampOffset(layout.offset);
    saveSettings();
    syncAgentConfig();
    sendScreenInfo();
    broadcastState();
  }
  return getFullState();
});

ipcMain.handle('gecit:forget-device', (_e, id) => {
  if (typeof id === 'string') network.forgetDevice(id);
  return getFullState();
});

ipcMain.handle('gecit:set-settings', (_e, partial) => updateSettings(partial || {}));

function updateSettings(partial) {
  if (typeof partial.launchAtLogin === 'boolean' && partial.launchAtLogin !== state.launchAtLogin) {
    state.launchAtLogin = partial.launchAtLogin;
    applyLaunchAtLogin();
    emitLog(state.launchAtLogin ? 'Geçit bilgisayar açılınca otomatik başlayacak.' : 'Açılışta otomatik başlatma kapatıldı.');
  }
  if (typeof partial.showInDock === 'boolean' && partial.showInDock !== state.showInDock) {
    state.showInDock = partial.showInDock;
    applyDock();
  }
  if (typeof partial.bridgeEnabled === 'boolean') state.bridgeEnabled = partial.bridgeEnabled;
  if (typeof partial.swapCtrlCmd === 'boolean') state.swapCtrlCmd = partial.swapCtrlCmd;
  if (typeof partial.clipboardSync === 'boolean') state.clipboardSync = partial.clipboardSync;
  if (typeof partial.mouseSensitivity === 'number') {
    state.mouseSensitivity = Math.max(0.4, Math.min(2.5, partial.mouseSensitivity));
  }
  if (typeof partial.edgeDelayMs === 'number') {
    state.edgeDelayMs = Math.max(0, Math.min(400, partial.edgeDelayMs));
  }
  saveSettings();
  buildTrayMenu();
  syncAgentConfig();
  broadcastState();
  return getFullState();
}

ipcMain.handle('gecit:connect', (_e, target) => {
  const ip = String((target && target.ip) || '').trim();
  const pin = String((target && target.pin) || '').replace(/\D/g, '').slice(0, 6);
  state.lastError = null;
  if (net.isIPv4(ip) && isLanAddress(ip)) {
    network.connectToHost(ip, pin);
  } else {
    state.lastError = 'Geçerli bir yerel ağ IP adresi girin (örn. 192.168.1.25).';
  }
  broadcastState();
  return getFullState();
});

ipcMain.handle('gecit:disconnect', () => {
  // Kullanıcı kesti: kontrolü geri al ve kendiliğinden yeniden bağlanma
  if (process.platform === 'win32') agent.setCapture(false);
  state.activeTarget = 'local';
  network.disconnect({ manual: true });
  emitLog('Bağlantı kesildi.', 'warn');
  syncAgentConfig();
  broadcastState();
  return getFullState();
});

ipcMain.handle('gecit:regenerate-pin', () => {
  network.regeneratePin();
  emitLog('Yeni eşleştirme PIN kodu oluşturuldu.');
  broadcastState();
  return getFullState();
});

ipcMain.handle('gecit:force-local', () => {
  forceLocalControl();
  return getFullState();
});

ipcMain.on('window:minimize', () => mainWindow && mainWindow.minimize());
ipcMain.on('window:close', () => mainWindow && mainWindow.hide());
ipcMain.on('window:quit', () => {
  isQuitting = true;
  app.quit();
});

// --- App Lifecycle ---
app.whenReady().then(() => {
  loadSettings();
  refreshLocalScreen();
  screen.on('display-metrics-changed', () => {
    refreshLocalScreen();
    sendScreenInfo();
    syncAgentConfig();
    broadcastState();
  });
  // Cihaz kimliği ve hatırlanan cihazlar (işletim sistemi kasasıyla şifreli)
  network.store = makeTrustStore();
  network.loadStore();
  applyDock();
  applyLaunchAtLogin(); // Her açılışta kaydı tazele (klasör taşınırsa yol güncellenir)
  createWindow();
  createTray();
  agent.start();
  network.start();
  startClipboardWatcher();

  // Yalnızca geliştirme/sınama: arayüze tıklamadan eşleşme.
  // GECIT_PAIR_IP ve GECIT_PAIR_PIN verilirse açılışta o sunucuya o PIN ile bağlanır.
  const pairIp = String(process.env.GECIT_PAIR_IP || '').trim();
  const pairPin = String(process.env.GECIT_PAIR_PIN || '').replace(/\D/g, '').slice(0, 6);
  if (pairIp && pairPin && net.isIPv4(pairIp) && isLanAddress(pairIp)) {
    setTimeout(() => {
      if (network.role === 'client' && !network.connected) {
        emitLog(`Ortam değişkeniyle eşleşme deneniyor: ${pairIp}`);
        network.connectToHost(pairIp, pairPin);
      }
    }, 1500);
  }
});

app.on('before-quit', () => {
  isQuitting = true;
  if (clipTimer) clearInterval(clipTimer);
  agent.stop();
  network.stop();
});

// macOS: Dock simgesine tıklanınca pencereyi göster
app.on('activate', () => showWindow());

app.on('window-all-closed', () => {
  if (process.platform !== 'darwin' && isQuitting) {
    app.quit();
  }
});
