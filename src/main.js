const { app, BrowserWindow, ipcMain, Tray, Menu, clipboard, nativeImage } = require('electron');
const path = require('path');
const { GecitNetwork } = require('./network');
const { AgentBridge } = require('./agent-bridge');
const { OPPOSITE_EDGE, mapWinVkToMacKeyCode } = require('./protocol');

const gotLock = app.requestSingleInstanceLock();
if (!gotLock) {
  app.quit();
} else {
  app.on('second-instance', () => {
    if (mainWindow) {
      if (mainWindow.isMinimized()) mainWindow.restore();
      mainWindow.show();
      mainWindow.focus();
    }
  });
}

let mainWindow = null;
let tray = null;
let isQuitting = false;

const network = new GecitNetwork();
const agent = new AgentBridge();

const state = {
  bridgeEnabled: true,
  edge: 'right', // 'right' | 'left' | 'top' | 'bottom'
  activeTarget: 'local', // 'local' | 'remote'
  swapCtrlCmd: true,
  clipboardSync: true,
  mouseSensitivity: 1.0,
  edgeDelayMs: 0,
  agentReady: false,
  accessibilityGranted: true,
  lastError: null,
};

let lastClipText = '';
let clipTimer = null;

function createPortalIcon(size = 32) {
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
  return nativeImage.createFromBitmap(buf, { width: size, height: size });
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
}

function syncAgentConfig() {
  if (process.platform === 'win32' && agent.ready) {
    const enabled = network.role === 'host' && network.connected && state.bridgeEnabled;
    agent.configureEdge(state.edge, enabled, state.edgeDelayMs);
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
  mainWindow = new BrowserWindow({
    width: 900,
    height: 640,
    minWidth: 780,
    minHeight: 560,
    frame: false,
    backgroundColor: '#0b0f17',
    icon,
    webPreferences: {
      preload: path.join(__dirname, 'preload.js'),
      contextIsolation: true,
      nodeIntegration: false,
    },
  });

  mainWindow.loadFile(path.join(__dirname, 'renderer', 'index.html'));

  mainWindow.on('close', (e) => {
    if (!isQuitting) {
      e.preventDefault();
      mainWindow.hide();
    }
  });
}

function createTray() {
  tray = new Tray(createPortalIcon(16));
  const menu = Menu.buildFromTemplate([
    {
      label: 'Geçit Penceresini Aç',
      click: () => {
        if (mainWindow) {
          mainWindow.show();
          mainWindow.focus();
        }
      },
    },
    {
      label: 'Kontrolü Bu Ekrana Geri Al',
      click: () => forceLocalControl(),
    },
    { type: 'separator' },
    {
      label: 'Çıkış',
      click: () => {
        isQuitting = true;
        app.quit();
      },
    },
  ]);
  tray.setContextMenu(menu);
  tray.on('double-click', () => {
    if (mainWindow) {
      mainWindow.show();
      mainWindow.focus();
    }
  });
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

function startClipboardWatcher() {
  try { lastClipText = clipboard.readText() || ''; } catch { lastClipText = ''; }
  clipTimer = setInterval(() => {
    if (!state.clipboardSync || !network.connected) return;
    try {
      const current = clipboard.readText();
      if (current && current !== lastClipText && current.length <= 200000) {
        lastClipText = current;
        network.send({ t: 'clip', text: current });
      }
    } catch {}
  }, 700);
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
  network.send({ t: 'enter', edge: entryEdge, ratio });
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

agent.on('kb', ({ vk, down }) => {
  if (state.activeTarget === 'remote' && network.connected) {
    const macCode = mapWinVkToMacKeyCode(vk, state.swapCtrlCmd);
    if (macCode !== null) {
      network.send({ t: 'kb', k: macCode, d: down ? 1 : 0 });
    }
  }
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
  emitLog(`${peer.name} (${peer.platform === 'darwin' ? 'macOS' : 'Windows'}) ile geçit açıldı!`, 'ok');
  syncAgentConfig();
  broadcastState();
});

network.on('disconnected', (reason) => {
  if (state.activeTarget === 'remote' && process.platform === 'win32') {
    agent.setCapture(false);
  }
  state.activeTarget = 'local';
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
  if (msg.t === 'clip' && state.clipboardSync && typeof msg.text === 'string') {
    lastClipText = msg.text;
    try { clipboard.writeText(msg.text); } catch {}
    return;
  }

  // Host receives return from Client
  if (network.role === 'host') {
    if (msg.t === 'return') {
      state.activeTarget = 'local';
      agent.warp(state.edge, msg.ratio ?? 0.5);
      broadcastState();
    }
    return;
  }

  // Client receives input from Host (macOS)
  if (process.platform === 'darwin') {
    if (msg.t === 'enter') {
      state.activeTarget = 'remote';
      agent.macEnter(msg.edge || 'left', msg.ratio ?? 0.5);
      broadcastState();
    } else if (msg.t === 'leave') {
      state.activeTarget = 'local';
      agent.macLeave();
      broadcastState();
    } else if (msg.t === 'mm') {
      agent.macMouseMove(msg.dx, msg.dy);
    } else if (msg.t === 'mb') {
      agent.macMouseButton(msg.b, msg.d === 1);
    } else if (msg.t === 'mw') {
      agent.macMouseWheel(msg.dx, msg.dy);
    } else if (msg.t === 'kb') {
      agent.macKey(msg.k, msg.d === 1);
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

ipcMain.handle('gecit:set-edge', (_e, edge) => {
  if (['right', 'left', 'top', 'bottom'].includes(edge)) {
    state.edge = edge;
    syncAgentConfig();
    broadcastState();
  }
  return getFullState();
});

ipcMain.handle('gecit:set-settings', (_e, partial) => {
  if (typeof partial.bridgeEnabled === 'boolean') state.bridgeEnabled = partial.bridgeEnabled;
  if (typeof partial.swapCtrlCmd === 'boolean') state.swapCtrlCmd = partial.swapCtrlCmd;
  if (typeof partial.clipboardSync === 'boolean') state.clipboardSync = partial.clipboardSync;
  if (typeof partial.mouseSensitivity === 'number') {
    state.mouseSensitivity = Math.max(0.4, Math.min(2.5, partial.mouseSensitivity));
  }
  if (typeof partial.edgeDelayMs === 'number') {
    state.edgeDelayMs = Math.max(0, Math.min(400, partial.edgeDelayMs));
  }
  syncAgentConfig();
  broadcastState();
  return getFullState();
});

ipcMain.handle('gecit:connect', (_e, { ip, pin }) => {
  state.lastError = null;
  network.connectToHost(ip, pin);
  broadcastState();
  return getFullState();
});

ipcMain.handle('gecit:disconnect', () => {
  network.disconnect();
  broadcastState();
  return getFullState();
});

ipcMain.handle('gecit:regenerate-pin', () => {
  const newPin = String(Math.floor(1000 + Math.random() * 9000));
  network.setPin(newPin);
  emitLog(`Yeni eşleştirme PIN kodu oluşturuldu: ${newPin}`);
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
  createWindow();
  createTray();
  agent.start();
  network.start();
  startClipboardWatcher();
});

app.on('before-quit', () => {
  isQuitting = true;
  if (clipTimer) clearInterval(clipTimer);
  agent.stop();
  network.stop();
});

app.on('window-all-closed', () => {
  if (process.platform !== 'darwin' && isQuitting) {
    app.quit();
  }
});
