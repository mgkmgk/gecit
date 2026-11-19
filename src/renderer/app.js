const $ = (id) => document.getElementById(id);

document.body.classList.add(`platform-${window.gecit.platform}`);

const els = {
  statusPill: $('statusPill'),
  statusText: $('statusText'),
  latencyBadge: $('latencyBadge'),
  secureBadge: $('secureBadge'),
  permBanner: $('permBanner'),
  chkBridge: $('chkBridge'),
  layoutSubtitle: $('layoutSubtitle'),
  deskCanvas: $('deskCanvas'),
  canvasHint: $('canvasHint'),
  portalSeam: $('portalSeam'),
  localMonitor: $('localMonitor'),
  localOsBadge: $('localOsBadge'),
  localName: $('localName'),
  localRoleLabel: $('localRoleLabel'),
  remoteMonitor: $('remoteMonitor'),
  remoteOsBadge: $('remoteOsBadge'),
  remoteName: $('remoteName'),
  remoteStateLabel: $('remoteStateLabel'),
  logTicker: $('logTicker'),
  btnEscape: $('btnEscape'),

  btnRoleHost: $('btnRoleHost'),
  btnRoleClient: $('btnRoleClient'),
  hostCard: $('hostCard'),
  clientCard: $('clientCard'),
  hostIp: $('hostIp'),
  hostPin: $('hostPin'),
  pinLock: $('pinLock'),
  btnRegenPin: $('btnRegenPin'),
  btnHostDisconnect: $('btnHostDisconnect'),

  peersList: $('peersList'),
  trustedList: $('trustedList'),
  inpIp: $('inpIp'),
  inpPin: $('inpPin'),
  btnConnect: $('btnConnect'),
  btnClientDisconnect: $('btnClientDisconnect'),
  authError: $('authError'),

  chkSwap: $('chkSwap'),
  chkClip: $('chkClip'),
  chkLogin: $('chkLogin'),
  chkDock: $('chkDock'),
  rngSens: $('rngSens'),
  sensVal: $('sensVal'),
  rngDelay: $('rngDelay'),
  delayVal: $('delayVal'),
};

let lastState = null;

// ---------------------------------------------------------------------------
// Serbest ekran yerleşimi
// Bu ekran ortada sabit durur; uzak ekran çevresinde istenen kenara ve hizaya
// sürüklenir (Windows "Ekran ayarları"ndaki gibi). Ekranlar gerçek oranlarıyla çizilir.
// ---------------------------------------------------------------------------
const GAP = 8; // iki ekran arasındaki boşluk (px)
const MIN_OVERLAP = 0.15; // ana süreçteki clampOffset ile aynı
const SNAP = 0.04; // hizalama mıknatısı (kenar uzunluğunun oranı)
const EDGES = ['right', 'left', 'top', 'bottom'];

let drag = null; // { grabX, grabY, layout }
let geo = null; // son çizimin geometrisi

function isVertical(edge) {
  return edge === 'left' || edge === 'right';
}

function clampOffset(edge, offset, local, remote) {
  const L = isVertical(edge) ? local.h : local.w;
  const R = isVertical(edge) ? remote.h : remote.w;
  const minOverlap = MIN_OVERLAP * Math.min(L, R);
  return Math.max(-(R - minOverlap) / L, Math.min((L - minOverlap) / L, offset));
}

function computeGeometry(s, layout) {
  const W = els.deskCanvas.clientWidth;
  const H = els.deskCanvas.clientHeight - 24; // alttaki ipucu satırı için yer
  const local = s.localScreen;
  const remote = s.remoteScreen;
  // Uzak ekran hangi kenara giderse gitsin sığacak tek bir ölçek
  const scale = Math.max(0.01, Math.min(W / (local.w + 2 * remote.w), H / (local.h + 2 * remote.h)) * 0.96);

  const lw = local.w * scale;
  const lh = local.h * scale;
  const rw = remote.w * scale;
  const rh = remote.h * scale;
  const lx = (W - lw) / 2;
  const ly = (H - lh) / 2;

  let rx;
  let ry;
  if (layout.edge === 'right') { rx = lx + lw + GAP; ry = ly + layout.offset * lh; }
  else if (layout.edge === 'left') { rx = lx - rw - GAP; ry = ly + layout.offset * lh; }
  else if (layout.edge === 'bottom') { rx = lx + layout.offset * lw; ry = ly + lh + GAP; }
  else { rx = lx + layout.offset * lw; ry = ly - rh - GAP; }

  return { scale, lx, ly, lw, lh, rx, ry, rw, rh };
}

function place(el, x, y, w, h) {
  el.style.left = `${Math.round(x)}px`;
  el.style.top = `${Math.round(y)}px`;
  el.style.width = `${Math.round(w)}px`;
  el.style.height = `${Math.round(h)}px`;
}

function renderLayout() {
  const s = lastState;
  if (!s || !s.localScreen || !s.remoteScreen) return;
  const layout = drag ? drag.layout : s.layout;
  const g = computeGeometry(s, layout);
  geo = g;

  place(els.localMonitor, g.lx, g.ly, g.lw, g.lh);
  place(els.remoteMonitor, g.rx, g.ry, g.rw, g.rh);

  // Geçiş çizgisi: iki ekranın ortak kenarında üst üste gelen kısım
  const thickness = 4;
  if (isVertical(layout.edge)) {
    const top = Math.max(g.ly, g.ry);
    const bottom = Math.min(g.ly + g.lh, g.ry + g.rh);
    const x = layout.edge === 'right' ? g.lx + g.lw + GAP / 2 : g.lx - GAP / 2;
    place(els.portalSeam, x - thickness / 2, top + 4, thickness, Math.max(0, bottom - top - 8));
  } else {
    const left = Math.max(g.lx, g.rx);
    const right = Math.min(g.lx + g.lw, g.rx + g.rw);
    const y = layout.edge === 'bottom' ? g.ly + g.lh + GAP / 2 : g.ly - GAP / 2;
    place(els.portalSeam, left + 4, y - thickness / 2, Math.max(0, right - left - 8), thickness);
  }
  els.portalSeam.classList.toggle('horizontal', !isVertical(layout.edge));
  els.deskCanvas.classList.toggle('compact', g.lh < 86 || g.rh < 86);
}

function canEditLayout() {
  return !!lastState && lastState.network && lastState.network.role === 'host';
}

// İmlecin bıraktığı konumdan en yakın kenarı ve o kenardaki hizayı hesapla
function layoutFromPosition(remoteLeft, remoteTop) {
  const g = geo;
  const s = lastState;
  const cx = remoteLeft + g.rw / 2;
  const cy = remoteTop + g.rh / 2;
  const ndx = (cx - (g.lx + g.lw / 2)) / ((g.lw + g.rw) / 2);
  const ndy = (cy - (g.ly + g.lh / 2)) / ((g.lh + g.rh) / 2);

  let edge;
  if (Math.abs(ndx) >= Math.abs(ndy)) edge = ndx >= 0 ? 'right' : 'left';
  else edge = ndy >= 0 ? 'bottom' : 'top';

  let offset = isVertical(edge) ? (remoteTop - g.ly) / g.lh : (remoteLeft - g.lx) / g.lw;

  // Mıknatıs: baştan hizalı, ortalı, sondan hizalı
  const L = isVertical(edge) ? s.localScreen.h : s.localScreen.w;
  const R = isVertical(edge) ? s.remoteScreen.h : s.remoteScreen.w;
  for (const target of [0, (L - R) / (2 * L), (L - R) / L]) {
    if (Math.abs(offset - target) < SNAP) {
      offset = target;
      break;
    }
  }
  return { edge, offset: clampOffset(edge, offset, s.localScreen, s.remoteScreen) };
}

function commitLayout(layout) {
  if (lastState) lastState.layout = layout; // sunucu yanıtı gelene kadar titremeyi önle
  renderLayout();
  window.gecit.setLayout(layout);
}

els.remoteMonitor.addEventListener('pointerdown', (e) => {
  if (!canEditLayout() || e.button !== 0 || !geo) return;
  const rect = els.remoteMonitor.getBoundingClientRect();
  drag = { grabX: e.clientX - rect.left, grabY: e.clientY - rect.top, layout: { ...lastState.layout } };
  els.remoteMonitor.setPointerCapture(e.pointerId);
  els.remoteMonitor.classList.add('dragging');
  e.preventDefault();
});

els.remoteMonitor.addEventListener('pointermove', (e) => {
  if (!drag) return;
  const canvasRect = els.deskCanvas.getBoundingClientRect();
  drag.layout = layoutFromPosition(e.clientX - canvasRect.left - drag.grabX, e.clientY - canvasRect.top - drag.grabY);
  renderLayout();
});

function endDrag(e) {
  if (!drag) return;
  const layout = drag.layout;
  drag = null;
  els.remoteMonitor.classList.remove('dragging');
  try { els.remoteMonitor.releasePointerCapture(e.pointerId); } catch {}
  commitLayout(layout);
}
els.remoteMonitor.addEventListener('pointerup', endDrag);
els.remoteMonitor.addEventListener('pointercancel', endDrag);

// Klavyeyle yerleşim: kenar boyunca ok tuşları kaydırır, karşı yöndeki ok ekranı o kenara taşır
els.remoteMonitor.addEventListener('keydown', (e) => {
  if (!canEditLayout() || !lastState) return;
  const dir = { ArrowRight: 'right', ArrowLeft: 'left', ArrowUp: 'top', ArrowDown: 'bottom' }[e.key];
  if (!dir) return;
  e.preventDefault();
  const { edge, offset } = lastState.layout;
  const local = lastState.localScreen;
  const remote = lastState.remoteScreen;
  let next;
  if (isVertical(dir) === isVertical(edge)) {
    next = { edge: dir, offset: clampOffset(dir, offset, local, remote) };
  } else {
    const step = dir === 'top' || dir === 'left' ? -0.05 : 0.05;
    next = { edge, offset: clampOffset(edge, offset + step, local, remote) };
  }
  commitLayout(next);
});

new ResizeObserver(() => renderLayout()).observe(els.deskCanvas);

// ---------------------------------------------------------------------------
// Listeler (DOM API ile kurulur; ağdan gelen metin asla HTML olarak yorumlanmaz)
// ---------------------------------------------------------------------------
function el(tag, className, text) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text != null) node.textContent = text;
  return node;
}

function osName(platform) {
  return platform === 'darwin' ? 'macOS' : platform === 'linux' ? 'Linux' : 'Windows';
}

let peersSignature = '';
function renderPeers(net) {
  const hostPeers = (net.peers || []).filter((p) => p.role === 'host');
  const signature = JSON.stringify(hostPeers.map((p) => [p.id, p.name, p.ip, p.trusted]));
  if (signature === peersSignature) return;
  peersSignature = signature;

  els.peersList.replaceChildren();
  if (hostPeers.length === 0) {
    els.peersList.appendChild(el('div', 'empty-peers', 'Aynı ağda Geçit sunucusu aranıyor...'));
    return;
  }
  for (const p of hostPeers) {
    const item = el('div', 'peer-item');
    const info = el('div');
    info.appendChild(el('div', 'peer-name', p.name));
    info.appendChild(el('div', 'peer-ip', `${p.ip} · ${osName(p.platform)}`));
    item.appendChild(info);
    item.appendChild(el('span', 'mono-val', p.trusted ? 'Bağlan' : 'Seç'));
    item.title = p.trusted ? 'Hatırlanan sunucu — PIN gerekmez' : 'İlk eşleşme için PIN gerekir';
    item.addEventListener('click', () => {
      els.inpIp.value = p.ip;
      if (p.trusted) {
        els.inpPin.value = '';
        window.gecit.connect(p.ip, '');
      } else {
        els.inpPin.focus();
      }
    });
    els.peersList.appendChild(item);
  }
}

let trustedSignature = '';
function renderTrusted(net) {
  const list = net.trusted || [];
  const connectedId = net.connected && net.peer ? net.peer.id : null;
  const signature = JSON.stringify([list.map((d) => [d.id, d.name]), connectedId]);
  if (signature === trustedSignature) return;
  trustedSignature = signature;

  els.trustedList.replaceChildren();
  if (list.length === 0) {
    els.trustedList.appendChild(el('div', 'empty-peers', 'Henüz eşleşmiş cihaz yok.'));
    return;
  }
  for (const d of list) {
    const item = el('div', 'peer-item static');
    const info = el('div');
    info.appendChild(el('div', 'peer-name', d.name || 'Cihaz'));
    info.appendChild(el('div', 'peer-ip', `${osName(d.platform)}${d.id === connectedId ? ' · Bağlı' : ''}`));
    item.appendChild(info);
    const btn = el('button', 'link-btn', 'Unut');
    btn.title = 'Bu cihazı unut — yeniden bağlanmak için PIN gerekir';
    btn.addEventListener('click', () => window.gecit.forgetDevice(d.id));
    item.appendChild(btn);
    els.trustedList.appendChild(item);
  }
}

// ---------------------------------------------------------------------------
// Durum çizimi
// ---------------------------------------------------------------------------
function renderState(s) {
  lastState = s;
  const net = s.network || {};
  const isHost = net.role === 'host';
  const isConnected = !!net.connected;

  document.body.classList.toggle('role-host', isHost);
  document.body.classList.toggle('role-client', !isHost);

  // Status Pill
  els.statusPill.classList.toggle('connected', isConnected);
  els.statusPill.classList.toggle('waiting', !isConnected);
  els.statusText.textContent = isConnected
    ? `Bağlı · ${net.peer?.name || 'Cihaz'}`
    : isHost
      ? 'İstemci Bekleniyor'
      : 'Sunucu Bekleniyor';

  els.secureBadge.classList.toggle('hidden', !isConnected);
  if (isConnected && net.latencyMs != null) {
    els.latencyBadge.textContent = `${net.latencyMs} ms`;
    els.latencyBadge.classList.remove('hidden');
  } else {
    els.latencyBadge.classList.add('hidden');
  }

  // macOS Accessibility Banner
  els.permBanner.classList.toggle('hidden', s.accessibilityGranted !== false);

  // Local Monitor
  els.localOsBadge.textContent = net.platform === 'darwin' ? 'MAC' : 'WIN';
  els.localName.textContent = net.deviceName || 'Bu Bilgisayar';
  els.localRoleLabel.textContent = isHost ? 'Ana Bilgisayar' : 'Bağlı Bilgisayar';
  els.localMonitor.classList.toggle('active-cursor', s.activeTarget === 'local');

  // Remote Monitor
  els.remoteMonitor.classList.toggle('connected', isConnected);
  els.remoteMonitor.classList.toggle('active-cursor', isConnected && s.activeTarget === 'remote');
  els.portalSeam.classList.toggle('connected', isConnected);
  if (isConnected && net.peer) {
    els.remoteOsBadge.textContent = net.peer.platform === 'darwin' ? 'MAC' : 'WIN';
    els.remoteName.textContent = net.peer.name || 'Uzak Bilgisayar';
    els.remoteStateLabel.textContent = 'Geçit Açık';
  } else {
    els.remoteOsBadge.textContent = net.platform === 'darwin' ? 'WIN' : 'MAC';
    els.remoteName.textContent = net.platform === 'darwin' ? 'Windows PC' : 'Mac';
    els.remoteStateLabel.textContent = 'Bağlantı bekleniyor';
  }

  els.layoutSubtitle.textContent = isHost
    ? 'Uzak ekranı sürükle: masandaki gerçek konumuna bırak'
    : 'Yerleşim ana bilgisayardan ayarlanır';
  els.canvasHint.textContent = isHost
    ? 'Sürükle veya ok tuşlarını kullan · parlak çizgi geçiş noktasıdır'
    : 'Parlak çizgi geçiş noktasıdır';
  if (!drag) renderLayout();

  // Role toggle
  els.btnRoleHost.classList.toggle('active', isHost);
  els.btnRoleClient.classList.toggle('active', !isHost);
  els.hostCard.classList.toggle('hidden', !isHost);
  els.clientCard.classList.toggle('hidden', isHost);

  // Host info
  els.hostIp.textContent = (net.ips && net.ips.length > 0) ? net.ips[0] : '127.0.0.1';
  const pin = String(net.pin || '');
  els.hostPin.textContent = pin.length === 6 ? `${pin.slice(0, 3)} ${pin.slice(3)}` : (pin || '--- ---');
  els.btnHostDisconnect.classList.toggle('hidden', !isConnected);
  if (net.pinLockedUntil) {
    els.pinLock.textContent = 'Çok fazla hatalı deneme: eşleşme kısa süreliğine kilitlendi ve PIN yenilendi.';
    els.pinLock.classList.remove('hidden');
  } else {
    els.pinLock.classList.add('hidden');
  }

  // Lists
  renderPeers(net);
  renderTrusted(net);

  els.btnClientDisconnect.classList.toggle('hidden', !isConnected);
  els.btnConnect.textContent = isConnected ? 'Bağlı' : 'Bağlan';
  els.btnConnect.disabled = isConnected;

  if (s.lastError) {
    els.authError.textContent = s.lastError;
    els.authError.classList.remove('hidden');
  } else {
    els.authError.classList.add('hidden');
  }

  // Settings
  els.chkBridge.checked = !!s.bridgeEnabled;
  els.chkSwap.checked = !!s.swapCtrlCmd;
  els.chkClip.checked = !!s.clipboardSync;
  els.chkLogin.checked = !!s.launchAtLogin;
  els.chkDock.checked = !!s.showInDock;
  els.rngSens.value = String(s.mouseSensitivity ?? 1.0);
  els.sensVal.textContent = `${Number(s.mouseSensitivity ?? 1.0).toFixed(1)}x`;
  els.rngDelay.value = String(s.edgeDelayMs ?? 0);
  els.delayVal.textContent = `${s.edgeDelayMs ?? 0} ms`;
}

// --- Sağ panel sekmeleri ---
function selectTab(name) {
  const settings = name === 'settings';
  $('pageConn').classList.toggle('hidden', settings);
  $('pageSettings').classList.toggle('hidden', !settings);
  $('tabConn').classList.toggle('active', !settings);
  $('tabSettings').classList.toggle('active', settings);
  $('tabConn').setAttribute('aria-selected', String(!settings));
  $('tabSettings').setAttribute('aria-selected', String(settings));
}
$('tabConn').addEventListener('click', () => selectTab('conn'));
$('tabSettings').addEventListener('click', () => selectTab('settings'));

// --- Event Listeners ---
$('btnMin').addEventListener('click', () => window.gecit.minimize());
$('btnTray').addEventListener('click', () => window.gecit.closeToTray());
$('btnQuit').addEventListener('click', () => window.gecit.quitApp());

els.btnRoleHost.addEventListener('click', () => window.gecit.setRole('host'));
els.btnRoleClient.addEventListener('click', () => window.gecit.setRole('client'));
els.btnRegenPin.addEventListener('click', () => window.gecit.regeneratePin());
els.btnHostDisconnect.addEventListener('click', () => window.gecit.disconnect());
els.btnClientDisconnect.addEventListener('click', () => window.gecit.disconnect());
els.btnEscape.addEventListener('click', () => window.gecit.forceLocal());

function connectFromForm() {
  const ip = els.inpIp.value.trim();
  const pin = els.inpPin.value.trim();
  if (!ip) {
    els.authError.textContent = 'Lütfen sunucu IP adresini girin veya listeden seçin.';
    els.authError.classList.remove('hidden');
    return;
  }
  window.gecit.connect(ip, pin);
}

els.btnConnect.addEventListener('click', connectFromForm);
els.inpPin.addEventListener('keydown', (e) => {
  if (e.key === 'Enter') connectFromForm();
});

els.chkBridge.addEventListener('change', () => {
  window.gecit.setSettings({ bridgeEnabled: els.chkBridge.checked });
});

els.chkSwap.addEventListener('change', () => {
  window.gecit.setSettings({ swapCtrlCmd: els.chkSwap.checked });
});

els.chkClip.addEventListener('change', () => {
  window.gecit.setSettings({ clipboardSync: els.chkClip.checked });
});

els.chkLogin.addEventListener('change', () => {
  window.gecit.setSettings({ launchAtLogin: els.chkLogin.checked });
});

els.chkDock.addEventListener('change', () => {
  window.gecit.setSettings({ showInDock: els.chkDock.checked });
});

els.rngSens.addEventListener('input', () => {
  const val = parseFloat(els.rngSens.value);
  els.sensVal.textContent = `${val.toFixed(1)}x`;
  window.gecit.setSettings({ mouseSensitivity: val });
});

els.rngDelay.addEventListener('input', () => {
  const val = parseInt(els.rngDelay.value, 10);
  els.delayVal.textContent = `${val} ms`;
  window.gecit.setSettings({ edgeDelayMs: val });
});

window.gecit.onState((s) => renderState(s));
window.gecit.onLog((entry) => {
  els.logTicker.textContent = `[${entry.time}] ${entry.message}`;
});

// İlk yükleme
window.gecit.getState().then(renderState);
