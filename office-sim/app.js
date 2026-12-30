/* Sayfa: canlı akış (/events), demo modu ve yan panel. ?demo=1 doğrudan demoyu açar. */
(function () {
'use strict';
const $ = id => document.getElementById(id), S = OfficeSim, params = new URLSearchParams(location.search), sim = new S($('office'));
const canLive = /^https?:$/.test(location.protocol);
/* Uygulamanın içinde yalnızca gerçek ajanlar görünür; demo yalnızca sayfa tek başına açıldığında oynar. */
const embedded = window !== window.parent;
let mode = '', everLive = false, lost = false, es = null, timer = 0, tries = 0, demoT = 0, demoI = 0;
window.officeSim = sim;

/* ---- mod ---- */
function badge() {
  const s = mode === 'demo' ? 'demo' : mode !== 'live' ? 'wait' : lost ? 'lost' : 'live';
  $('badge').dataset.s = s; $('badge').textContent = { demo: 'Demo', wait: window.officeText("Bağlanıyor"), lost: window.officeText("Bağlantı koptu, yeniden deneniyor"), live: window.officeText("Canlı") }[s];
  $('demo').hidden = mode !== 'demo'; $('mode').hidden = embedded || !(everLive || mode === 'live'); $('mode').textContent = mode === 'demo' ? window.officeText("Canlıya dön") : window.officeText("Demoyu izle");
}
function clearScene() { sim.reset(); sim.speed = 1; sim.paused = false; $('log').textContent = ''; $('play').textContent = window.officeText("Duraklat"); $('speed').textContent = window.officeText("Hız 1x"); }
function startDemo() { mode = 'demo'; clearScene(); demoT = demoI = 0; badge(); }
sim.tickers.add(dt => {
  if (mode !== 'demo') return; const d = window.OFFICE_DEMO; demoT += dt;
  while (demoI < d.events.length && d.events[demoI][0] <= demoT) sim.push(d.events[demoI++][1]);
  if (demoT > d.length) { for (const id of [...sim.agents.keys()]) sim.push({ type: 'agent.removed', agentId: id }); demoT = -9; demoI = 0; }
});

/* Demo elle açıldıysa canlı akış kapalıdır; akışa hiç ulaşılamadıysa arka planda denemeye devam edilir. */
function connect() {
  clearTimeout(timer); if (es) es.close(); es = new EventSource('/events');
  es.onmessage = e => {
    let ev; try { ev = JSON.parse(e.data); } catch (_) { return; }
    if (ev && ev.type === 'hello') { tries = 0; everLive = true; lost = false; if (mode !== 'live') { mode = 'live'; clearScene(); } badge(); }
    if (mode === 'live') sim.push(ev);
  };
  es.onerror = () => { es.close(); if (mode === 'live') { lost = true; badge(); } else if (!mode && !embedded) startDemo(); timer = setTimeout(connect, Math.min(15000, 1000 * 2 ** tries++)); };
}
$('mode').onclick = () => { if (mode === 'demo') { mode = 'wait'; clearScene(); badge(); tries = 0; connect(); } else { clearTimeout(timer); es.close(); startDemo(); } };
$('play').onclick = () => { sim.paused = !sim.paused; $('play').textContent = sim.paused ? window.officeText("Devam et") : window.officeText("Duraklat"); };
$('speed').onclick = () => { sim.speed = sim.speed >= 4 ? 1 : sim.speed * 2; $('speed').textContent = (window.officeText("Hız") + " ") + sim.speed + 'x'; };
$('again').onclick = startDemo;

/* ---- panel ---- */
let kept = null; try { kept = embedded ? document.cookie.match(/(?:^|; )officeTeam=([^;]*)/)?.[1] : null; } catch (_) { /* Çerezsiz ortam. */ }
const closed = kept ? kept === '0' : innerWidth <= 560; const setPanel = c => { document.body.classList.toggle('closed', c); $('toggle').setAttribute('aria-expanded', String(!c)); };
setPanel(closed); $('toggle').onclick = () => {
  const c = !document.body.classList.contains('closed'); setPanel(c);
  if (embedded) document.cookie = `officeTeam=${c ? 0 : 1}; max-age=31536000; path=/; samesite=strict`;
};
/* Kimin hangi modelle çalıştığı, üzerine gelince yanında çıkar. */
const tip = $('tip'), modelOf = a => window.officeModel ? window.officeModel(a) : [[a.account || a.providerLabel, a.model], [a.effort, a.fast && 'Fast']];
function showTip(id, x, y, before) {
  const a = id && sim.agents.get(id); tip.hidden = !a; if (!a) return;
  tip.replaceChildren(...[[a.rank], ...modelOf(a), [(a.role === 'worker' || a.role === 'helper') && a.task]].map(l => l.filter(Boolean).join(' · ')).filter(Boolean).map(l => el('div', '', l))); const r = tip.getBoundingClientRect(), left = before || x + 16 + r.width > innerWidth ? x - r.width - 10 : x + 16;
  tip.style.left = Math.max(4, left) + 'px'; tip.style.top = Math.max(4, Math.min(innerHeight - r.height - 4, y - r.height / 2)) + 'px';
}
sim.on('hover', h => h ? showTip(h.id, h.x, h.y) : showTip(null));
const el = (t, c, x) => { const n = document.createElement(t); if (c) n.className = c; if (x != null) n.textContent = x; return n; };
const rows = new Map(); let dirty = true;
function roster() {
  dirty = false; $('empty').hidden = sim.agents.size > 0;
  for (const [id, r] of rows) if (!sim.agents.has(id)) { r.li.remove(); rows.delete(id); }
  for (const a of sim.agents.values()) {
    let r = rows.get(a.id);
    if (!r) { const li = el('li'), b = el('button'); r = { li, b, i: el('i'), n: el('span', 'n'), s: el('span'), t: el('span', 't') }; b.append(r.i, r.n, r.s, r.t); b.onclick = () => sim.select(embedded || sim.selected !== a.id ? a.id : null);
      const show = () => { const q = b.getBoundingClientRect(), rtl = document.documentElement.dir === 'rtl'; showTip(a.id, rtl ? q.right : q.left, q.top + q.height / 2, !rtl); };
      b.onmouseenter = b.onfocus = show; b.onmouseleave = b.onblur = () => showTip(null); li.append(b); rows.set(a.id, r); }
    if (!r.li.isConnected) $('roster').append(r.li);
    r.i.style.background = a.color; r.n.textContent = a.name; r.s.textContent = S.STATE_LABEL[a.state]; r.s.style.color = S.STATE_COLOR[a.state];
    r.t.textContent = [a.rank || S.ROLE_LABEL[a.role], a.said].filter(Boolean).join(' · '); r.b.setAttribute('aria-pressed', String(sim.selected === a.id));
  }
}
const mark = () => { if (!dirty) { dirty = true; requestAnimationFrame(roster); } };
sim.on('change', mark); sim.on('select', mark); roster();
sim.on('event', ev => {
  let who, what, col; if (ev.type === 'run') { who = S.PHASE_LABEL[ev.phase] || window.officeText("Çalışma"); what = ev.text; col = '#f2c14e'; }
  else if (ev.type === 'agent' && ev.text) { const a = sim.agents.get(String(ev.agentId)); who = a.name; what = ev.text; col = a.color; } else return;
  const key = who + '|' + what, last = $('log').firstChild; if (last && last.dataset.k === key) return;
  const li = el('li'), b = el('b', '', who); b.style.color = col; li.dataset.k = key; li.append(b, ' ' + (what || '')); $('log').prepend(li); while ($('log').children.length > 60) $('log').lastChild.remove();
});

badge();
if (params.get('demo') === '1' || !canLive) startDemo(); else { connect(); if (!embedded) setTimeout(() => { if (!mode) startDemo(); }, 3000); }
})();
