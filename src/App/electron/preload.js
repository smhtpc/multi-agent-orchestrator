// All that the page may ask of its window.
const { contextBridge, ipcRenderer } = require('electron');
contextBridge.exposeInMainWorld('appWindow', {
  send: m => ipcRenderer.send('page', m),
  onSpelling: f => ipcRenderer.on('spelling', (_, m) => f(m)),
  onAgentTab: f => ipcRenderer.on('agentTab', (_, m) => f(m)),
});
