// The app's window. MultiAgentOrchestrator.exe starts it and talks to it over a named pipe, one JSON object per line.
// The engine, the server and the tray icon are in that program: when the pipe closes, so does the window.
const { app, BrowserWindow, dialog, ipcMain, nativeImage, nativeTheme, screen, session } = require('electron');
const fs = require('fs'), net = require('net'), path = require('path');

const pipeName = process.env.MAO_WINDOW_PIPE;
delete process.env.MAO_WINDOW_PIPE;
if (!pipeName) app.exit(2);

let start, win, look, badge = null, crashes = [];
const pipe = net.connect('\\\\.\\pipe\\' + pipeName);
const tell = m => { if (pipe.writable) pipe.write(JSON.stringify(m) + '\n'); };
pipe.on('error', () => app.exit(3));
pipe.on('close', () => app.exit(0));
let rest = '';
pipe.setEncoding('utf8');
pipe.on('data', text => {
  const lines = (rest + text).split('\n');
  rest = lines.pop();
  for (const line of lines) receive(JSON.parse(line));
});

// The profile has to be set before Electron is ready, so the first message is waited for together with it.
let started;
const told = new Promise(done => started = done);
function receive(m) {
  if (m.type === 'start') { start = m; app.setPath('userData', m.profile); app.setPath('sessionData', m.profile); app.setAppUserModelId(m.appId); started(); return; }
  if (!win) return;
  if (m.type === 'front') { if (win.isMinimized()) win.restore(); win.show(); win.focus(); }
  if (m.type === 'close') win.close();
  if (m.type === 'load') win.loadURL(m.url);
  if (m.type === 'badge') { badge = m.png ? { image: nativeImage.createFromBuffer(Buffer.from(m.png, 'base64')), text: m.text } : null; showBadge(); }
  if (m.type === 'pick') pick(m);
  if (m.type === 'cdp') agentCall(JSON.parse(m.data));
}

// The agents' tabs in the browser tab of the panel. The app drives them with the same protocol as it drives Edge;
// the few messages about windows and tabs are answered here, the rest go to the page.
const agentTabs = new Map(); // id -> the page
let agentCount = 0, agentNext = Promise.resolve(), attaching = null;
const toApp = data => tell({ type: 'cdp', data });
function newAgentTab() {
  const id = 'agent' + ++agentCount;
  const made = agentNext.then(() => new Promise((done, failed) => {
    const late = setTimeout(() => { attaching = null; failed(new Error('The tab did not open.')); }, 15000);
    attaching = c => {
      clearTimeout(late); attaching = null;
      agentTabs.set(id, c);
      c.once('destroyed', () => { agentTabs.delete(id); toApp({ method: 'Target.targetDestroyed', params: { targetId: id } }); });
      c.once('dom-ready', () => {
        try {
          c.debugger.attach('1.3');
          c.debugger.on('message', (_, method, params) => toApp({ method, params, sessionId: id }));
          // A page without a background of its own is white in a browser, and in the agent's pictures of it too.
          c.debugger.sendCommand('Emulation.setDefaultBackgroundColorOverride', { color: { r: 255, g: 255, b: 255, a: 1 } }).then(() => done(id), failed);
        } catch (e) { failed(e); }
      });
    };
    win.webContents.send('agentTab', { add: id });
  }));
  agentNext = made.catch(() => { });
  return made;
}
async function agentCall({ id, sessionId, method, params }) {
  if (method === 'Panel.hello') return;
  if (method === 'Panel.show') { tell({ type: 'front' }); win.webContents.send('agentTab', { show: true }); return; }
  try {
    let result = {};
    if (method === 'Target.getTargets') result = { targetInfos: [] };
    else if (method === 'Target.createTarget') result = { targetId: await newAgentTab() };
    else if (method === 'Target.attachToTarget') result = { sessionId: params.targetId };
    else if (sessionId) {
      const c = agentTabs.get(sessionId);
      if (!c) throw new Error('The tab was closed.');
      // Typing and pictures go through the page's own calls: a tab that waits behind the app has no focus,
      // and the window must not take it from what the user is typing.
      if (method === 'Input.insertText') await c.insertText(params.text);
      else if (method === 'Page.captureScreenshot') {
        // The first picture of a page that waits behind the app can be the one from before its last change.
        await c.capturePage(undefined, { stayHidden: true });
        c.invalidate();
        await new Promise(done => setTimeout(done, 300));
        const picture = await c.capturePage(undefined, { stayHidden: true });
        if (picture.isEmpty()) throw new Error('No picture could be taken.');
        result = { data: picture.toJPEG(params.quality ?? 80).toString('base64') };
      } else result = await c.debugger.sendCommand(method, params);
    }
    toApp({ id, result });
  } catch (e) { toApp({ id, error: { message: String(e?.message ?? e) } }); }
}
const showBadge = () => win.setOverlayIcon(badge?.image ?? null, badge?.text ?? '');

async function pick(m) {
  let file = null;
  try {
    const r = await dialog.showOpenDialog(win, { title: m.title, properties: m.folder ? ['openDirectory'] : ['openFile'], ...(m.filter ? { filters: [{ name: m.filter, extensions: ['exe'] }] } : {}) });
    file = r.canceled ? null : r.filePaths[0] ?? null;
  } finally { tell({ type: 'picked', id: m.id, path: file }); }
}

const own = url => url.startsWith(start.origin + '/');
function outside(url) { if (/^https?:\/\//i.test(url)) tell({ type: 'outside', url }); }

const web = url => /^https?:\/\//i.test(url) && !url.startsWith(start.origin);
/** The browser tab of the panel: ordinary web pages, apart from the app, with nothing of the app in them. */
function browserPage(c) {
  c.setWindowOpenHandler(({ url }) => { if (web(url)) c.loadURL(url); return { action: 'deny' }; });
  const keep = e => { if (!web(e.url) && e.url !== 'about:blank') e.preventDefault(); };
  c.on('will-navigate', keep);
  c.on('will-redirect', keep);
}
app.on('web-contents-created', (_, c) => {
  if (c.getType() === 'webview') return browserPage(c);
  c.setWindowOpenHandler(({ url }) => { outside(url); return { action: 'deny' }; });
  c.on('did-attach-webview', (_, page) => { if (page.session === session.fromPartition('persist:agent')) attaching?.(page); });
  // Pages that agents made are shown in frames; those stay inside too.
  c.on('will-frame-navigate', e => { if (own(e.url) || (!e.isMainFrame && /^(about|blob|data):/.test(e.url))) return; e.preventDefault(); if (e.isMainFrame) outside(e.url); });
  c.on('will-attach-webview', (e, prefs, params) => {
    if (!own(c.getURL()) || !['persist:browser', 'persist:agent'].includes(params.partition) || params.src !== 'about:blank') return e.preventDefault();
    delete prefs.preload;
    Object.assign(prefs, { nodeIntegration: false, nodeIntegrationInSubFrames: false, contextIsolation: true, sandbox: true, devTools: false });
  });
});

function readLook() {
  try { return JSON.parse(fs.readFileSync(start.look, 'utf8')); } catch { return null; }
}
function saveLook() {
  const b = screen.dipToScreenRect(win, win.getNormalBounds());
  try { fs.writeFileSync(start.look, JSON.stringify({ X: b.x, Y: b.y, Width: b.width, Height: b.height, Maximized: win.isMaximized(), Dark: look.dark, Color: look.color })); } catch { /* It then opens where it did last time. */ }
}
function place(old) {
  if (old) {
    const b = screen.screenToDipRect(null, { x: old.X, y: old.Y, width: old.Width, height: old.Height });
    // A monitor that is gone must not leave the window out of reach.
    if (screen.getAllDisplays().some(({ workArea: a }) => b.x + 40 < a.x + a.width && b.x + b.width - 40 > a.x && b.y + 30 > a.y && b.y < a.y + a.height)) return b;
  }
  const a = screen.getDisplayNearestPoint(screen.getCursorScreenPoint()).workArea, width = Math.min(a.width, 1440), height = Math.min(a.height, 920);
  return { x: Math.round(a.x + (a.width - width) / 2), y: Math.round(a.y + (a.height - height) / 2), width, height };
}

const zoom = by => { const c = win.webContents; c.setZoomLevel(by ? Math.max(-4, Math.min(6, c.getZoomLevel() + by)) : 0); };

Promise.all([told, app.whenReady()]).then(() => {
  const s = session.defaultSession;
  const allowed = new Set(['clipboard-read', 'clipboard-sanitized-write', 'fullscreen']); // full screen: a film in the chat or on a page of the browser tab
  s.setPermissionRequestHandler((c, permission, answer, d) => answer(allowed.has(permission) && d.isMainFrame && own(d.requestingUrl)));
  s.setPermissionCheckHandler((c, permission, origin, d) => allowed.has(permission) && d.isMainFrame && own(origin.replace(/\/?$/, '/')));
  // Windows checks the spelling itself. Word lists that Electron looks for besides that must not come from a Google server.
  s.setSpellCheckerDictionaryDownloadURL(start.origin + '/none/');
  s.on('will-download', e => e.preventDefault());

  // The user's tab and the agents' tabs keep their sign-ins apart.
  for (const name of ['persist:browser', 'persist:agent']) {
    const browser = session.fromPartition(name);
    browser.setPermissionRequestHandler((c, permission, answer) => answer(permission === 'fullscreen' || permission === 'clipboard-sanitized-write'));
    browser.setPermissionCheckHandler((c, permission) => permission === 'fullscreen');
    browser.on('will-download', e => e.preventDefault());
  }

  const old = readLook();
  look = old ? { dark: old.Dark, color: old.Color } : { dark: nativeTheme.shouldUseDarkColors, color: nativeTheme.shouldUseDarkColors ? '#181818' : '#f7f7f7' };
  nativeTheme.themeSource = old ? (old.Dark ? 'dark' : 'light') : 'system';
  win = new BrowserWindow({
    ...place(old), minWidth: 480, minHeight: 400, show: false, title: start.title, icon: start.icon, backgroundColor: look.color, autoHideMenuBar: true,
    webPreferences: { preload: path.join(__dirname, 'preload.js'), contextIsolation: true, sandbox: true, nodeIntegration: false, webviewTag: true, devTools: false, spellcheck: true },
  });
  win.removeMenu();
  win.setAppDetails({ appId: start.appId, appIconPath: start.icon, appIconIndex: 0, relaunchCommand: start.relaunch, relaunchDisplayName: start.title });
  // Windows makes a new taskbar button when Explorer restarts.
  win.hookWindowMessage(start.buttonCreated, () => { if (badge) showBadge(); });
  if (old?.Maximized) win.maximize(); else win.show();
  tell({ type: 'ready', window: win.getNativeWindowHandle().readBigUInt64LE().toString(), dark: look.dark, color: look.color });

  const c = win.webContents;
  win.on('close', saveLook);
  win.on('closed', () => { win = null; tell({ type: 'closed' }); app.quit(); });
  c.on('render-process-gone', (_, d) => {
    if (d.reason === 'clean-exit') return;
    crashes = [...crashes.filter(t => t > Date.now() - 60000), Date.now()];
    if (crashes.length < 4) tell({ type: 'reload' }); // Each address signs in once, so a new one is needed.
  });
  c.on('before-input-event', (e, k) => {
    if (k.type !== 'keyDown') return;
    const ctrl = k.control && !k.alt && !k.meta;
    if (ctrl && ['+', '=', 'Add'].includes(k.key)) zoom(.5);
    else if (ctrl && ['-', 'Subtract'].includes(k.key)) zoom(-.5);
    else if (ctrl && k.key === '0') zoom(0);
    else if (k.key === 'F5') c.reload();
    else return;
    e.preventDefault();
  });
  c.on('zoom-changed', (_, d) => zoom(d === 'in' ? .5 : -.5));
  // The page draws its own menus. For a text box it needs to know what only the browser knows.
  c.on('context-menu', (_, p) => {
    if (p.isEditable) c.send('spelling', { word: p.misspelledWord, suggestions: p.dictionarySuggestions });
  });
  c.loadURL(start.url);
  c.focus();
}).catch(e => { tell({ type: 'failed', text: String(e?.message ?? e) }); app.exit(1); });

ipcMain.on('page', (e, m) => {
  if (!win || e.senderFrame !== win.webContents.mainFrame || !own(e.senderFrame.url) || !m) return;
  if (typeof m.badge === 'number') tell({ type: 'count', count: m.badge });
  if (/^#[0-9a-f]{6}$/i.test(m.color)) {
    look = { dark: !!m.dark, color: m.color };
    nativeTheme.themeSource = ['dark', 'light'].includes(m.theme) ? m.theme : 'system';
    win.setBackgroundColor(m.color);
    tell({ type: 'look', ...look });
  }
  const edit = { undo: 'undo', redo: 'redo', cut: 'cut', copy: 'copy', paste: 'paste', selectAll: 'selectAll' }[m.edit];
  if (edit) win.webContents[edit]();
  if (typeof m.spelling === 'string') win.webContents.replaceMisspelling(m.spelling);
  if (typeof m.learn === 'string') session.defaultSession.addWordToSpellCheckerDictionary(m.learn);
});
app.on('window-all-closed', () => app.quit());
