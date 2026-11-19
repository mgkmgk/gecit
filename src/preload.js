const { contextBridge, ipcRenderer } = require('electron');

contextBridge.exposeInMainWorld('gecit', {
  getState: () => ipcRenderer.invoke('gecit:get-state'),
  setRole: (role) => ipcRenderer.invoke('gecit:set-role', role),
  setEdge: (edge) => ipcRenderer.invoke('gecit:set-edge', edge),
  setSettings: (settings) => ipcRenderer.invoke('gecit:set-settings', settings),
  connect: (ip, pin) => ipcRenderer.invoke('gecit:connect', { ip, pin }),
  disconnect: () => ipcRenderer.invoke('gecit:disconnect'),
  regeneratePin: () => ipcRenderer.invoke('gecit:regenerate-pin'),
  forceLocal: () => ipcRenderer.invoke('gecit:force-local'),
  minimize: () => ipcRenderer.send('window:minimize'),
  closeToTray: () => ipcRenderer.send('window:close'),
  quitApp: () => ipcRenderer.send('window:quit'),
  onState: (cb) => ipcRenderer.on('gecit:state', (_e, data) => cb(data)),
  onLog: (cb) => ipcRenderer.on('gecit:log', (_e, entry) => cb(entry)),
});
