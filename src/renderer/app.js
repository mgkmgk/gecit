const $ = (id) => document.getElementById(id);

const els = {
  statusPill: $('statusPill'),
  statusText: $('statusText'),
  latencyBadge: $('latencyBadge'),
  permBanner: $('permBanner'),
  chkBridge: $('chkBridge'),
  localMonitor: $('localMonitor'),
  localOsBadge: $('localOsBadge'),
  localName: $('localName'),
  localRoleLabel: $('localRoleLabel'),
  logTicker: $('logTicker'),
  btnEscape: $('btnEscape'),

  btnRoleHost: $('btnRoleHost'),
  btnRoleClient: $('btnRoleClient'),
  hostCard: $('hostCard'),
  clientCard: $('clientCard'),
  hostIp: $('hostIp'),
  hostPin: $('hostPin'),
  btnRegenPin: $('btnRegenPin'),
  btnHostDisconnect: $('btnHostDisconnect'),

  peersList: $('peersList'),
  inpIp: $('inpIp'),
  inpPin: $('inpPin'),
  btnConnect: $('btnConnect'),
  btnClientDisconnect: $('btnClientDisconnect'),
  authError: $('authError'),

  chkSwap: $('chkSwap'),
  chkClip: $('chkClip'),
  rngSens: $('rngSens'),
  sensVal: $('sensVal'),
  rngDelay: $('rngDelay'),
  delayVal: $('delayVal'),
};

const slots = Array.from(document.querySelectorAll('.slot'));
const remoteTemplate = $('remoteMonitorTemplate');
let remoteMonitorEl = null;
let currentEdge = null;

function mountRemoteMonitor(edge) {
  if (currentEdge === edge && remoteMonitorEl) return;
  currentEdge = edge;

  slots.forEach((slot) => {
    slot.classList.remove('occupied');
    const existing = slot.querySelector('.monitor.remote');
    if (existing) existing.remove();
  });

  const targetSlot = slots.find((s) => s.dataset.edge === edge) || slots.find((s) => s.dataset.edge === 'right');
  const clone = remoteTemplate.content.cloneNode(true);
  targetSlot.appendChild(clone);
  targetSlot.classList.add('occupied');
  remoteMonitorEl = targetSlot.querySelector('.monitor.remote');
}

function renderState(s) {
  const net = s.network || {};
  const isHost = net.role === 'host';
  const isConnected = !!net.connected;

  // Status Pill
  els.statusPill.classList.toggle('connected', isConnected);
  els.statusPill.classList.toggle('waiting', !isConnected);
  els.statusText.textContent = isConnected
    ? `Bağlı · ${net.peer?.name || 'Cihaz'}`
    : isHost
      ? 'İstemci Bekleniyor'
      : 'Sunucu Bekleniyor';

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
  mountRemoteMonitor(s.edge || 'right');
  if (remoteMonitorEl) {
    const rOs = remoteMonitorEl.querySelector('#remoteOsBadge');
    const rName = remoteMonitorEl.querySelector('#remoteName');
    const rState = remoteMonitorEl.querySelector('#remoteStateLabel');

    remoteMonitorEl.classList.toggle('connected', isConnected);
    remoteMonitorEl.classList.toggle('active-cursor', isConnected && s.activeTarget === 'remote');

    if (isConnected && net.peer) {
      rOs.textContent = net.peer.platform === 'darwin' ? 'MAC' : 'WIN';
      rName.textContent = net.peer.name || 'Uzak Bilgisayar';
      rState.textContent = 'Geçit Açık';
    } else {
      rOs.textContent = net.platform === 'darwin' ? 'WIN' : 'MAC';
      rName.textContent = net.platform === 'darwin' ? 'Windows PC' : 'Mac PC';
      rState.textContent = 'Bağlantı bekleniyor';
    }
  }

  // Role toggle
  els.btnRoleHost.classList.toggle('active', isHost);
  els.btnRoleClient.classList.toggle('active', !isHost);
  els.hostCard.classList.toggle('hidden', !isHost);
  els.clientCard.classList.toggle('hidden', isHost);

  // Host info
  els.hostIp.textContent = (net.ips && net.ips.length > 0) ? net.ips[0] : '127.0.0.1';
  els.hostPin.textContent = net.pin || '----';
  els.btnHostDisconnect.classList.toggle('hidden', !isConnected);

  // Client peers
  const hostPeers = (net.peers || []).filter((p) => p.role === 'host');
  if (hostPeers.length === 0) {
    els.peersList.innerHTML = '<div class="empty-peers">Aynı ağda Geçit sunucusu aranıyor...</div>';
  } else {
    els.peersList.innerHTML = hostPeers
      .map(
        (p) => `
        <div class="peer-item" data-ip="${p.ip}">
          <div>
            <div class="peer-name">${escapeHtml(p.name)}</div>
            <div class="peer-ip">${escapeHtml(p.ip)} · ${p.platform === 'darwin' ? 'macOS' : 'Windows'}</div>
          </div>
          <span class="mono-val">Seç</span>
        </div>`
      )
      .join('');
    els.peersList.querySelectorAll('.peer-item').forEach((item) => {
      item.addEventListener('click', () => {
        els.inpIp.value = item.dataset.ip;
        els.inpPin.focus();
      });
    });
  }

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
  els.rngSens.value = String(s.mouseSensitivity ?? 1.0);
  els.sensVal.textContent = `${Number(s.mouseSensitivity ?? 1.0).toFixed(1)}x`;
  els.rngDelay.value = String(s.edgeDelayMs ?? 0);
  els.delayVal.textContent = `${s.edgeDelayMs ?? 0} ms`;
}

function escapeHtml(str) {
  return String(str || '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;');
}

// --- Event Listeners ---
$('btnMin').addEventListener('click', () => window.gecit.minimize());
$('btnTray').addEventListener('click', () => window.gecit.closeToTray());
$('btnQuit').addEventListener('click', () => window.gecit.quitApp());

slots.forEach((slot) => {
  slot.addEventListener('click', () => {
    if (slot.classList.contains('occupied')) return;
    window.gecit.setEdge(slot.dataset.edge);
  });
});

els.btnRoleHost.addEventListener('click', () => window.gecit.setRole('host'));
els.btnRoleClient.addEventListener('click', () => window.gecit.setRole('client'));
els.btnRegenPin.addEventListener('click', () => window.gecit.regeneratePin());
els.btnHostDisconnect.addEventListener('click', () => window.gecit.disconnect());
els.btnClientDisconnect.addEventListener('click', () => window.gecit.disconnect());
els.btnEscape.addEventListener('click', () => window.gecit.forceLocal());

els.btnConnect.addEventListener('click', () => {
  const ip = els.inpIp.value.trim();
  const pin = els.inpPin.value.trim();
  if (!ip) {
    els.authError.textContent = 'Lütfen sunucu IP adresini girin veya listeden seçin.';
    els.authError.classList.remove('hidden');
    return;
  }
  window.gecit.connect(ip, pin);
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
