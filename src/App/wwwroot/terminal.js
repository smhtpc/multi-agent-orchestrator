'use strict';
// The terminal tab. The keys go straight to PowerShell on this PC; nothing typed here is kept.
S.terminals = []; S.terminal = null;
let termLib = null;
const views = new Map(); // id: the drawn terminal
const termsOf = p => S.terminals.filter(t => t.projectId === p.id);

const loadTerm = () => termLib ??= new Promise((ok, fail) => {
  const css = document.createElement('link'); css.rel = 'stylesheet'; css.href = 'xterm/xterm.css'; document.head.append(css);
  const js = document.createElement('script'); js.src = 'xterm/xterm.js'; js.onload = ok; js.onerror = () => { termLib = null; fail(new Error(L("Terminal yüklenemedi"))); }; document.head.append(js);
});
const termColors = () => {
  const probe = document.createElement('i'); document.body.append(probe);
  const c = v => { probe.style.color = `var(--${v})`; return getComputedStyle(probe).color.replace(/^color\(srgb ([\d.]+) ([\d.]+) ([\d.]+).*/, (_, ...x) => `rgb(${x.slice(0, 3).map(n => Math.round(n * 255)).join(',')})`); };
  const dark = matchMedia('(prefers-color-scheme:dark)').matches && document.documentElement.dataset.theme !== 'light' || document.documentElement.dataset.theme === 'dark';
  const t = { background: c('bg'), foreground: c('ink'), cursor: c('ink'), cursorAccent: c('bg'), selectionBackground: dark ? '#4a5a78' : '#bcd3f5',
    ...(dark ? { brightBlack: '#a3a3a3' } : { black: '#171717', red: '#b3261e', green: '#17713a', yellow: '#8f5a00', blue: '#2456b8', magenta: '#8a3a9c', cyan: '#0b6f7d', white: '#6b6b6b', brightBlack: '#6b6b6b', brightRed: '#b3261e', brightGreen: '#17713a', brightYellow: '#8f5a00', brightBlue: '#2456b8', brightMagenta: '#8a3a9c', brightCyan: '#0b6f7d', brightWhite: '#171717' }) };
  probe.remove(); return t;
};

function fitTerm(v) {
  const cell = v.term._core?._renderService?.dimensions?.css?.cell, box = v.el; if (!cell?.width || !box.clientWidth || !box.clientHeight) return;
  const cols = Math.max(20, Math.floor((box.clientWidth - 14) / cell.width)), rows = Math.max(5, Math.floor(box.clientHeight / cell.height));
  if (cols === v.term.cols && rows === v.term.rows && v.sized) return;
  v.sized = true; v.term.resize(cols, rows);
  api('POST', `/api/terminals/${v.id}/size`, { columns: cols, rows }).catch(() => { });
}

/** Keys go out one after the other, so that fast typing keeps its order. */
function sendKeys(v, text) {
  v.keys += text; if (v.sending) return;
  v.sending = (async () => { try { while (v.keys) { const k = v.keys; v.keys = ''; await api('POST', `/api/terminals/${v.id}/keys`, { text: k }); } } catch (x) { v.keys = ''; toast(x.message); } finally { v.sending = null; } })();
}

async function viewTerm(id) {
  if (views.has(id)) return views.get(id);
  const el = document.createElement('div'); el.className = 'term'; el.dir = 'ltr';
  const v = { id, el, keys: '', at: -1, early: [] };
  v.term = new Terminal({ fontFamily: '"Cascadia Mono",Consolas,monospace', fontSize: 13, theme: termColors(), scrollback: 5000, allowProposedApi: false });
  views.set(id, v);
  v.term.onData(d => { if (!v.replay) sendKeys(v, d); }); // Old output can hold questions to the terminal that were answered long ago.
  v.term.attachCustomKeyEventHandler(e => {
    if (e.type !== 'keydown' || !e.ctrlKey || e.altKey) return true;
    // As in Windows: Ctrl+C copies when something is selected and otherwise stops the program.
    if (e.code === 'KeyC' && v.term.hasSelection()) { navigator.clipboard.writeText(v.term.getSelection()); v.term.clearSelection(); e.preventDefault(); return false; }
    return e.code !== 'KeyV'; // The browser pastes.
  });
  const shown = await api('GET', '/api/terminals/' + id);
  v.replay = true; v.term.write(shown.text, () => v.replay = false); v.at = shown.at;
  for (const m of v.early) feedTerm(v, m); v.early = [];
  return v;
}
const feedTerm = (v, m) => { if (m.at > v.at) { v.at = m.at; v.term.write(m.text); } };

function onTerminal(m) {
  if (m.type === 'terminal') { const v = views.get(m.id); if (v) v.at < 0 ? v.early.push(m) : feedTerm(v, m); return; }
  if (m.type === 'terminal.ask') { if (project()?.id === m.projectId) showTerminal(m.id, false); return; }
  S.terminals = m.terminals;
  for (const [id, v] of views) if (!S.terminals.some(t => t.id === id)) { v.term.dispose(); v.el.remove(); views.delete(id); }
  drawPanel();
}
function showTerminal(id, focus = true) {
  S.terminal = id; S.termFocus = focus; if (S.office) $("officeBtn").click();
  if (!S.tabs.includes('terminal')) setTabs([...S.tabs, 'terminal']);
  S.panel = true; pref('panel', '1'); selectTab('terminal');
}
async function newTerminal(p) { const t = await api('POST', `/api/projects/${p.id}/terminals`); S.terminal = t.id; S.termFocus = true; S.terminals = await api('GET', '/api/terminals'); drawPanel(); }

async function drawTerminal(p) {
  const box = $('tab-terminal'), all = termsOf(p);
  if (!all.length) {
    box.dataset.key = ''; box.innerHTML = `<div class="empty">${ic('terminal')}<b>${L("Açık terminal yok")}</b><p>${L("Komutları kendiniz çalıştırabilirsiniz. Ajanlar da terminal açıp sizden örneğin bir şifre isteyebilir.")}</p><div class="acts"><button class="btn" data-term="new">${L("Terminal aç")}</button></div></div>`;
    return;
  }
  const on = all.find(t => t.id === S.terminal) ?? all.at(-1); S.terminal = on.id;
  const state = t => t.ask ? '<i class="tdot wants"></i>' : t.running ? '<i class="tdot"></i>' : '';
  const head = `<div class="terms">${all.map(t => `<span class="termTab ${t === on ? 'on' : ''}"><button class="clip" data-term="show" data-id="${t.id}" aria-pressed="${t === on}">${state(t)}${esc(t.title)}</button><button class="icon" data-term="close" data-id="${t.id}" aria-label="${L("Kapat")}: ${esc(t.title)}">${ic('x')}</button></span>`).join('')}<button class="icon" data-term="new" data-tip="${L("Yeni terminal")}" aria-label="${L("Yeni terminal")}">${ic('plus')}</button></div>${on.ask ? `<div class="termAsk" role="status"><b>${esc(on.ask)}</b><span>${L("Terminale yazıp Enter'a basın. Ekranda görünmeyen şifreyi yapay zekâ da görmez.")}</span></div>` : ''}`;
  if (box.dataset.key !== head) {
    box.dataset.key = head;
    if (!box.querySelector('.termBox')) box.innerHTML = '<div class="termHead"></div><div class="termBox"></div>';
    box.querySelector('.termHead').innerHTML = head;
  }
  await loadTerm();
  const v = await viewTerm(on.id), hold = box.querySelector('.termBox'); if (S.terminal !== on.id || !hold) return;
  if (hold.firstChild !== v.el) { hold.replaceChildren(v.el); if (!v.open) { v.open = true; v.term.open(v.el); } }
  requestAnimationFrame(() => { fitTerm(v); if (S.termFocus) { S.termFocus = false; v.term.focus(); } });
}
$('tab-terminal').addEventListener('click', run(async e => {
  const b = e.target.closest('[data-term]'), p = project(); if (!b || !p) return;
  if (b.dataset.term === 'new') return newTerminal(p);
  if (b.dataset.term === 'show') { S.terminal = b.dataset.id; S.termFocus = true; return drawPanel(); }
  const t = S.terminals.find(t => t.id === b.dataset.id), close = () => api('DELETE', '/api/terminals/' + b.dataset.id);
  if (t?.running) return confirmDialog(L("Terminal kapatılsın mı?"), L("İçinde çalışan komut durur."), L("Kapat"), close);
  await close();
}));
new ResizeObserver(() => { const v = views.get(S.terminal); if (v && S.tab === 'terminal') fitTerm(v); }).observe($('tab-terminal'));
const recolor = () => { for (const v of views.values()) v.term.options.theme = termColors(); };
new MutationObserver(recolor).observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });
matchMedia('(prefers-color-scheme:dark)').addEventListener('change', recolor);
api('GET', '/api/terminals').then(t => { S.terminals = t; if (S.tab === 'terminal') drawPanel(); }).catch(() => { });
