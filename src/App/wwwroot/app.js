'use strict';
const $ = id => document.getElementById(id);
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const S = { accounts: [], projects: [], conversations: [], providers: [], settings: {}, models: {}, agents: new Map(), runs: new Map(), conv: null, projectId: null, tab: pref('tab') || 'threads', connections: [], schedules: [], toggled: new Map(), log: null, login: null, mode: 'team', panel: pref('panel') === '1' };
const EFFORT = { low: 'Düşük', medium: 'Orta', high: 'Yüksek', xhigh: 'Çok yüksek', max: 'En yüksek', ultra: 'Ultra' };
const TIER = { light: 'Hafif', standard: 'Standart', strong: 'Güçlü' };
const TASK = { pending: 'Sırada', running: 'Çalışıyor', asking: 'Yanıtınızı bekliyor', waiting: 'Kota bekliyor', done: 'Bitti', failed: 'Tamamlanamadı', skipped: 'İptal edildi' };
const MODE = { team: ['Ekip', 'Ajanlar tartışır, plan yapar ve işi paylaşır'], quick: ['Hızlı yanıt', 'Tek ajan yanıtlar, dosya değiştirmez'] };

const PATHS = {
  plus: 'M12 5v14M5 12h14', gear: 'M4 7h9M17 7h3M4 17h3M11 17h9M15 4.8v4.4M9 14.8v4.4', folder: 'M3.5 6.5a1.5 1.5 0 0 1 1.5-1.5h4l2 2.5h8a1.5 1.5 0 0 1 1.5 1.5v8.500a1.500 1.500 0 0 1-1.500 1.500H5a1.500 1.500 0 0 1-1.500-1.500z', addfolder: 'M12 19H5a1.500 1.500 0 0 1-1.500-1.500v-11A1.500 1.500 0 0 1 5 5h4l2 2.500h8A1.500 1.500 0 0 1 20.500 9v3M18 15v6M15 18h6',
  edit: 'M12 5H6a1.500 1.500 0 0 0-1.500 1.500V18A1.500 1.500 0 0 0 6 19.500h11.500A1.500 1.500 0 0 0 19 18v-6M10 14l.6-2.600L18.200 3.800l2 2-7.600 7.600z', panel: 'M4 5h16v14H4zM14.500 5v14', x: 'M6 6l12 12M18 6L6 18', check: 'M5 12.500l4.500 4.500L19 7.500', chev: 'M9 6l6 6-6 6', down: 'M6 9l6 6 6-6', up: 'M12 19V5M6 11l6-6 6 6', stop: 'M5 5h14v14H5z',
  user: 'M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4.500 20c.8-3.600 3.800-5.500 7.500-5.500s6.700 1.900 7.500 5.500', refresh: 'M19.500 12a7.500 7.500 0 1 1-2.200-5.300L20 9.300M20 4.500v4.800h-4.800', trash: 'M5 7h14M10 7V4.500h4V7M6.500 7l.8 12.500h9.400L17.500 7M10.200 10.500v5.500M13.800 10.500v5.500', pen: 'M4.500 19.500l1-4L16 5l3 3L8.500 18.500z', login: 'M13 4.500h5A1.500 1.500 0 0 1 19.500 6v12a1.500 1.500 0 0 1-1.500 1.500h-5M4 12h11M11 8l4 4-4 4',
  list: 'M8.500 6.500H20M8.500 12H20M8.500 17.500H20M4.200 6.500h.1M4.200 12h.1M4.200 17.500h.1', undo: 'M8.500 5L4.500 9l4 4M5 9h9a5.500 5.500 0 0 1 0 11h-3', redo: 'M15.500 5l4 4-4 4M19 9h-9a5.500 5.500 0 0 0 0 11h3', dots: 'M5.500 12h.1M12 12h.1M18.500 12h.1', open: 'M13.500 4.500h6v6M19.500 4.500L11 13M17 13.500V18a1.500 1.500 0 0 1-1.500 1.500H6A1.500 1.500 0 0 1 4.500 18V8.500A1.500 1.500 0 0 1 6 7h4.500',
  sun: 'M12 16a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM12 3v2M12 19v2M3 12h2M19 12h2M5.600 5.600l1.400 1.400M17 17l1.400 1.400M5.600 18.400L7 17M17 7l1.400-1.400', moon: 'M19.500 14.500A8 8 0 0 1 9.500 4.500a8 8 0 1 0 10 10z',
  team: 'M9 11.500a3.200 3.200 0 1 0 0-6.400 3.200 3.200 0 0 0 0 6.400zM3 19c.6-3 3-4.700 6-4.700s5.400 1.700 6 4.700M16 5.400a3.200 3.200 0 0 1 0 5.900M18 14.700c1.600.7 2.700 2.200 3 4.300', bolt: 'M13 3.500L5.500 13.500H12l-1 7 7.500-10H12z', circle: 'M12 19a7 7 0 1 0 0-14 7 7 0 0 0 0 14z', clock: 'M12 20a8 8 0 1 0 0-16 8 8 0 0 0 0 16zM12 7.500V12l3 2', ask: 'M9 9.300a3 3 0 1 1 4.300 2.700c-.9.500-1.300 1-1.300 2M12 17.500v.1', dash: 'M7 12h10',
  file: 'M13.500 4H7.500A1.500 1.500 0 0 0 6 5.500v13A1.500 1.500 0 0 0 7.500 20h9a1.500 1.500 0 0 0 1.500-1.500V8.500zM13.500 4v4.500H18', book: 'M12 6.500C10 5 7.500 4.700 4 5v13c3.500-.3 6 0 8 1.500 2-1.500 4.500-1.800 8-1.500V5c-3.500-.3-6 0-8 1.500zM12 6.500v13', star: 'M12 4l2.400 5 5.600.7-4.100 3.800 1.100 5.500-5-2.800-5 2.800 1.100-5.500L4 9.700 9.600 9z', office: 'M4 20V6.500L13 4v16M13 9l7 2v9M3 20h18M7.500 9.500h2M7.500 13h2M7.500 16.500h2M16 14h1.500M16 17h1.500', search: 'M10.800 17a6.200 6.200 0 1 0 0-12.400 6.200 6.200 0 0 0 0 12.400zM15.500 15.500L20 20', wide: 'M14 4.500h5.500V10M19.500 4.500L13.500 10.500M10 19.500H4.500V14M4.500 19.500l6-6', narrow: 'M19.500 10H14V4.500M14 10l5.500-5.500M4.500 14H10v5.500M10 14l-5.500 5.500', pin: 'M9 4h6l-.8 6 3.300 3.500h-11L9.800 10zM12 13.500V20', play: 'M8 5.500v13l10-6.500z', plug: 'M9 4v5M15 4v5M6.500 9h11v2.500a5.500 5.500 0 0 1-11 0zM12 17v3.500',
  claude: 'M12 3.500v17M3.500 12h17M6 6l12 12M18 6L6 18', codex: 'M5 7l5 5-5 5M12.500 17.500H19.500', gemini: 'M12 3c.7 5.300 3.700 8.300 9 9-5.300.7-8.300 3.700-9 9-.7-5.300-3.700-8.300-9-9 5.300-.7 8.300-3.700 9-9z', other: 'M12 19a7 7 0 1 0 0-14 7 7 0 0 0 0 14z',
};
const ic = n => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${PATHS[n]}"${n === 'dots' || n === 'list' ? ' stroke-width="2.2"' : ''}/></svg>`;
const mark = p => `<span class="mark" data-p="${esc(p ?? '')}">${ic(['claude', 'codex', 'gemini'].includes(p) ? p : 'other')}</span>`;

const pname = id => S.providers.find(p => p.id === id)?.name ?? id;
const mname = (p, id) => S.models[p]?.models.find(m => m.id === id)?.label ?? id;
const tierModel = (p, tier) => S.settings.tierModel?.[p + ':' + tier] || S.models[p]?.tiers[tier];
const live = c => ['running', 'approval', 'question'].includes(c?.status);
const busy = () => live(S.conv);
const num = n => n < 1000 ? String(n) : n < 1e6 ? (n / 1000).toLocaleString('tr-TR', { maximumFractionDigits: n < 1e4 ? 1 : 0 }) + ' bin' : (n / 1e6).toLocaleString('tr-TR', { maximumFractionDigits: 1 }) + ' milyon';
const tokens = u => `${num(u.input)} token okudu${u.cached ? ` (${num(u.cached)} önbellekten)` : ''}, ${num(u.output)} token yazdı`;

async function api(method, url, body) {
  const r = await fetch(url, { method, headers: body ? { 'Content-Type': 'application/json' } : {}, body: body ? JSON.stringify(body) : undefined });
  const text = await r.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch { data = text; }
  if (!r.ok) throw new Error(data?.error ?? 'İşlem başarısız oldu (' + r.status + ')');
  return data;
}
let toastTimer;
function toast(m) { $('toast').textContent = m; $('toast').hidden = false; clearTimeout(toastTimer); toastTimer = setTimeout(() => $('toast').hidden = true, 6000); }
const run = fn => async e => { try { await fn(e); } catch (x) { toast(x.message); } };
// Markdown subset. Everything is escaped first, so agent output can never become markup.
function md(src) {
  const blocks = [];
  let s = esc(src).replace(/```[^\n]*\n([\s\S]*?)(?:```|$)/g, (_, c) => '\n\u0001' + (blocks.push(`<pre><code>${c.replace(/\n$/, '')}</code></pre>`) - 1) + '\u0001\n');
  const inline = t => t.split(/(`[^`]+`)/).map(p => p.startsWith('`') && p.length > 2 ? `<code>${p.slice(1, -1)}</code>`
    : p.replace(/\*\*(.+?)\*\*/g, '<strong>$1</strong>').replace(/\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)/g, '<a href="$2" target="_blank" rel="noopener noreferrer">$1</a>')).join('');
  const out = [];
  let list = null, para = [];
  const flush = () => { if (para.length) out.push(`<p>${para.map(inline).join('<br>')}</p>`); para = []; if (list) out.push(`<${list.t}>${list.i.map(x => `<li>${inline(x)}</li>`).join('')}</${list.t}>`); list = null; };
  for (const line of s.split('\n')) {
    let m;
    if (m = line.match(/^\u0001(\d+)\u0001$/)) { flush(); out.push(blocks[+m[1]]); }
    else if (m = line.match(/^#{1,6}\s+(.*)/)) { flush(); out.push(`<h4>${inline(m[1])}</h4>`); }
    else if (m = line.match(/^\s*(?:([-*])|\d+[.)])\s+(.*)/)) { const t = m[1] ? 'ul' : 'ol'; if (para.length || (list && list.t !== t)) flush(); (list ??= { t, i: [] }).i.push(m[2]); }
    else if (!line.trim()) flush();
    else { if (list) flush(); para.push(line); }
  }
  flush();
  return `<div class="md">${out.join('')}</div>`;
}

// ---- limits ----
const left = w => w.resetsAt && Date.parse(w.resetsAt) <= Date.now() ? 100 : Math.max(0, Math.round(100 - w.usedPercent));
function until(iso) {
  if (!iso) return 'Sıfırlanma zamanı bilinmiyor';
  const m = Math.ceil((Date.parse(iso) - Date.now()) / 6e4);
  if (m <= 0) return 'Sıfırlandı';
  const d = Math.floor(m / 1440), h = Math.floor(m % 1440 / 60), at = new Date(iso);
  const span = d ? `${d} gün${h ? ` ${h} sa` : ''}` : h ? `${h} sa${m % 60 ? ` ${m % 60} dk` : ''}` : `${m} dk`;
  const clock = at.toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit' });
  return `${span} sonra sıfırlanır (${at.toDateString() === new Date().toDateString() ? clock : at.toLocaleDateString('tr-TR', { day: 'numeric', month: 'long' }) + ' ' + clock})`;
}
const wname = w => w.id === 'five_hour' || /5 saat/.test(w.label) ? '5 saatlik sınır' : w.label === 'Haftalık' ? 'Haftalık sınır' : w.label;
function quota(a) {
  const q = a.quota, ws = q?.windows ?? [], blocked = q?.blockedUntil && Date.parse(q.blockedUntil) > Date.now();
  const main = ws.filter(w => !w.scoped), tight = main.length ? Math.min(...main.map(left)) : null;
  return { ws, blocked, tight: blocked ? 0 : tight, until: q?.blockedUntil };
}
const accountTip = a => {
  const q = quota(a);
  if (a.status !== 'ready') return a.error ?? '';
  return [a.email, ...q.ws.map(w => `${wname(w)}: %${left(w)} kaldı, ${until(w.resetsAt)}`), q.blocked ? 'Kota dolu, ' + until(q.until) : '', q.ws.length ? '' : 'Kalan kota bilinmiyor'].filter(Boolean).join('\n');
};

// ---- menu and tooltip ----
const menu = $('menu');
let menuFor = null;
function openMenu(anchor, build, side) {
  const draw = () => {
    const parts = build();
    menu.innerHTML = parts.map((i, n) => typeof i === 'string' ? i : `<button class="mi ${i.danger ? 'danger' : ''}" role="menuitem" data-n="${n}">${i.icon ? ic(i.icon) : i.mark ? mark(i.mark) : '<span></span>'}<span class="clip">${esc(i.label)}</span>${i.on ? ic('check') : ''}${i.sub ? `<span class="sub">${esc(i.sub)}</span>` : ''}</button>`).join('');
    menu.onclick = run(async e => { const b = e.target.closest('.mi'); if (!b) return; menu.hidePopover(); await parts[+b.dataset.n].act(); });
  };
  if (menu.matches(':popover-open')) menu.hidePopover();
  hideTip(); draw(); menu.showPopover(); menuFor = { anchor, draw };
  anchor.setAttribute('aria-expanded', 'true');
  const a = anchor.getBoundingClientRect(), m = menu.getBoundingClientRect();
  const x = side === 'end' ? a.right - m.width : a.left, y = side === 'up' || a.bottom + 6 + m.height > innerHeight ? a.top - m.height - 6 : a.bottom + 4;
  menu.style.left = Math.max(8, Math.min(innerWidth - m.width - 8, x)) + 'px'; menu.style.top = Math.max(8, y) + 'px';
  menu.querySelector('.mi')?.focus({ focusVisible: false });
}
menu.addEventListener('toggle', e => { if (e.newState === 'closed') { menuFor?.anchor.setAttribute('aria-expanded', 'false'); menuFor = null; } });
menu.addEventListener('keydown', e => {
  if (!['ArrowDown', 'ArrowUp'].includes(e.key)) return;
  e.preventDefault(); const all = [...menu.querySelectorAll('.mi')], i = all.indexOf(document.activeElement);
  all[(i + (e.key === 'ArrowDown' ? 1 : -1) + all.length) % all.length]?.focus();
});
const tip = $('tip');
let tipTimer;
function hideTip() { clearTimeout(tipTimer); tip.hidden = true; }
function showTip(t) {
  // An open menu or dialog is in the browser's top layer, so the tip has to be inside it to be seen.
  (t.closest('dialog, #menu') ?? document.body).append(tip);
  tip.textContent = t.dataset.tip; tip.hidden = !t.dataset.tip;
  const a = t.getBoundingClientRect(), b = tip.getBoundingClientRect(), beside = t.dataset.side === 'right' && a.right + b.width + 12 < innerWidth;
  const x = beside ? a.right + 8 : Math.max(8, Math.min(innerWidth - b.width - 8, a.left + (a.width - b.width) / 2)), y = beside ? Math.max(8, Math.min(innerHeight - b.height - 8, a.top + (a.height - b.height) / 2)) : a.bottom + b.height + 8 > innerHeight ? a.top - b.height - 6 : a.bottom + 6;
  tip.style.left = x + 'px'; tip.style.top = y + 'px';
}
document.addEventListener('mouseover', e => { const t = e.target.closest?.('[data-tip]'); hideTip(); if (t) tipTimer = setTimeout(() => t.isConnected && showTip(t), t.dataset.side ? 120 : 400); });
document.addEventListener('focusin', e => { if (e.target.matches?.('[data-tip]:focus-visible')) showTip(e.target); else hideTip(); });
document.addEventListener('mousedown', hideTip, true); document.addEventListener('scroll', hideTip, true);

// ---- sidebar ----
function drawAccounts() {
  $('accountList').innerHTML = S.accounts.map(a => {
    const q = quota(a), n = q.tight;
    const end = a.status === 'login' ? '<span class="spin"></span>' : a.status === 'signed_out' || a.status === 'error' ? '<span class="n warnt">Giriş gerekli</span>' : a.status === 'new' ? '<span class="spin"></span>' : !a.active ? '<span class="n">Kapalı</span>' : n == null ? '' : `<span class="n">%${n}</span><span class="ring ${n < 15 ? 'low' : ''}" style="--v:${n}%"></span>`;
    return `<button class="nav acc ${a.active ? '' : 'off'}" data-id="${a.id}" data-side="right" data-tip="${esc(accountTip(a))}" aria-haspopup="menu">${mark(a.provider)}<span class="grow">${esc(a.label)}</span>${end}</button>`;
  }).join('');
  if (menuFor?.anchor.dataset.id) { menuFor.draw(); menuFor.anchor = document.querySelector(`.acc[data-id="${menuFor.anchor.dataset.id}"]`) ?? menuFor.anchor; }
  drawLogin();
}
function accountMenu(id, anchor) {
  openMenu(anchor, () => {
    const a = S.accounts.find(x => x.id === id);
    if (!a) return [];
    const q = quota(a), others = S.accounts.some(x => x !== a && x.provider === a.provider);
    return [`<div class="mh">${esc([pname(a.provider) + (a.plan ? ' ' + a.plan[0].toUpperCase() + a.plan.slice(1) : ''), a.email].filter(Boolean).join('\n')).replace('\n', '<br>')}</div>`,
      ...(a.status === 'ready' ? q.ws.map(w => `<div class="q" tabindex="0" data-side="right" data-tip="${esc(until(w.resetsAt))}"><span>${esc(wname(w))}</span><span>%${left(w)} kaldı</span></div>`) : []),
      a.status === 'ready' && !q.ws.length ? '<div class="mh">Kalan kota bilinmiyor</div>' : '', q.blocked ? `<div class="mh warnt">Kota dolu, ${esc(until(q.until))}</div>` : '', a.error ? `<div class="mh warnt">${esc(a.error)}</div>` : '', '<hr>',
      ...(a.status === 'ready' ? [{ icon: 'team', label: 'Çalışmalarda kullan', on: a.active, sub: !a.active && others ? 'Aynı araçtan tek hesap etkin olur' : '', act: () => api('PATCH', '/api/accounts/' + id, { active: !a.active }) }] : []),
      { icon: 'pen', label: 'Yeniden adlandır', act: () => renameAccount(a) },
      ...(a.status === 'login' ? [{ icon: 'login', label: 'Giriş penceresini göster', act: () => loginDialog(id) }] : [{ icon: 'login', label: a.status === 'ready' ? 'Yeniden giriş yap' : 'Giriş yap', act: () => startLogin(id) }]),
      { icon: 'trash', label: 'Kaldır', danger: true, act: () => confirmDialog(`${a.label} kaldırılsın mı?`, a.home ? 'Bu hesabın uygulamadaki oturumu kapatılır.' : 'Yalnızca bu listeden çıkar. Bilgisayardaki oturumunuz açık kalır.', 'Kaldır', () => api('DELETE', '/api/accounts/' + id)) }].filter(Boolean);
  }, 'up');
  api('POST', `/api/accounts/${id}/refresh`).catch(() => { });
}
function drawProjects() {
  $('projectList').innerHTML = S.projects.map(p => {
    const cs = S.conversations.filter(c => c.projectId === p.id).sort((a, b) => b.updatedAt.localeCompare(a.updatedAt));
    return `<div class="item proj" data-project="${p.id}"><button data-act="new" data-side="right" data-tip="${esc(p.path)}">${ic('folder')}<span class="clip">${esc(p.name)}</span></button><button class="icon" data-act="pmenu" aria-label="${esc(p.name)} menüsü" aria-haspopup="menu">${ic('dots')}</button></div>` +
      cs.map(c => `<div class="item conv ${S.conv?.id === c.id ? 'on' : ''}" data-conv="${c.id}"><button data-act="open"><span class="clip">${esc(c.title)}</span>${live(c) ? `<span class="dot ${c.status === 'running' ? '' : 'wait'}"></span>` : ''}</button>${live(c) ? '' : `<button class="icon" data-act="rmconv" data-tip="Sohbeti sil" aria-label="Sohbeti sil">${ic('trash')}</button>`}</div>`).join('');
  }).join('') || '<p class="small dim" style="padding:0 8px;margin:4px 0">Bir klasör ekleyin.</p>';
}

// ---- conversation ----
const project = () => S.projects.find(p => p.id === (S.conv?.projectId ?? S.projectId));
const plan = () => S.conv?.messages.findLast(m => m.plan);
const logBtn = (id, name) => id ? `<button class="icon" data-act="log" data-agent="${esc(id)}" data-name="${esc(name)}" data-tip="Adımları göster" aria-label="${esc(name)}: adımları göster">${ic('list')}</button>` : '';
const isOpen = (key, auto) => S.toggled.get(key) ?? auto;
const byLine = (m, note) => `<div class="by">${mark(m.provider)}<b>${esc(m.name)}</b>${note ? `<span class="dim">${note}</span>` : ''}${logBtn(m.agentId, m.name)}</div>`;
const stateIcon = s => `<span class="s" data-s="${esc(s)}" data-tip="${TASK[s] ?? esc(s)}" role="img" aria-label="${TASK[s] ?? esc(s)}">${s === 'running' ? '<span class="spin"></span>' : ic({ done: 'check', failed: 'x', asking: 'ask', waiting: 'clock', skipped: 'dash' }[s] ?? 'circle')}</span>`;

function planHtml(m) {
  const p = m.plan, wait = S.conv.status === 'approval' && plan() === m && !p.approved;
  return `<div class="plan">${byLine(m, 'planı hazırladı')}<h3>${esc(p.title)}</h3>${md(p.summary)}${p.decision ? `<p class="why">${esc(p.decision)}</p>` : ''}
    <div class="tasks">${p.tasks.map(t => taskHtml(t, wait)).join('')}</div>
    ${wait ? '<div class="acts"><button class="btn main" data-act="approve">Başlat</button><button class="btn" data-act="reject">Vazgeç</button><span class="small dim">Değişiklik için aşağıya yazın.</span></div>' : ''}</div>`;
}
function pickHtml(t) {
  const opt = (v, label, on) => `<option value="${esc(v)}" ${on ? 'selected' : ''}>${esc(label)}</option>`, pinned = t.preferredProvider !== 'any' && t.pinned ? t.preferredProvider : null, p = pinned ?? t.expectedProvider;
  const on = S.accounts.filter(a => a.active && a.status === 'ready').map(a => a.provider), known = S.models[p]?.models ?? [];
  const efforts = known.find(m => m.id === t.usedModel)?.efforts ?? [], levels = (efforts.length ? efforts : ['low', 'medium', 'high', 'xhigh', 'max']).filter(e => e !== 'ultra');
  if (!levels.includes(t.effort)) levels.push(t.effort);
  return `<div class="pick" data-task="${esc(t.id)}"><select data-k="provider" aria-label="Ajan">${opt('any', t.expectedProvider && !pinned ? pname(t.expectedProvider) + ' (otomatik)' : 'Otomatik', !pinned)}${[...new Set(on)].map(x => opt(x, pname(x), x === pinned)).join('')}</select>
    <select data-k="model" aria-label="Model">${Object.entries(TIER).map(([k, l]) => opt('tier:' + k, p && tierModel(p, k) ? `${mname(p, tierModel(p, k))}, ${l.toLocaleLowerCase('tr')}` : l, !t.model && t.tier === k)).join('')}${pinned && known.length ? `<optgroup label="Tüm modeller">${known.map(m => opt('model:' + m.id, m.label, t.model === m.id)).join('')}</optgroup>` : ''}</select>
    <select data-k="effort" aria-label="Efor">${levels.map(e => opt(e, (EFFORT[e] ?? e) + ' efor', e === t.effort)).join('')}</select></div>`;
}
function taskHtml(t, edit) {
  const by = t.provider ?? t.expectedProvider, line = (label, v) => v ? `<p><strong>${label}</strong> ${esc(v)}</p>` : '';
  const meta = [by && pname(by), by && t.usedModel && mname(by, t.usedModel), EFFORT[t.effort] && EFFORT[t.effort].toLocaleLowerCase('tr') + ' efor'].filter(Boolean).join(', ');
  return `<div class="task">${stateIcon(t.status)}<div><details data-key="${esc('t' + t.id)}" ${isOpen('t' + t.id) ? 'open' : ''}><summary><b>${esc(t.title)}</b>${edit ? '' : `<div class="meta">${esc(meta)}</div>`}</summary>
    <div class="body"><p>${esc(t.result || t.instructions)}</p>${t.result ? line('Talimat:', t.instructions) : ''}${t.warning ? `<p class="warnt">${esc(t.warning)}</p>` : ''}${line('Model ve efor:', t.why)}${line('Ajan:', t.assignReason)}${line('Sonradan gelen:', (t.notes ?? []).join(' '))}
    ${line('Dosyalar:', t.files.join(', '))}${line('Önce:', t.dependsOn.map(d => plan()?.plan.tasks.find(x => x.id === d)?.title ?? d).join(', '))}${t.usage ? line('Kullanım:', tokens(t.usage)) : ''}</div></details>${edit ? pickHtml(t) : ''}</div>${logBtn(t.agentId, t.title)}</div>`;
}
function questionHtml(m) {
  const q = m.question, open = q.state === 'open';
  if (q.choices) return `<div class="ask" data-msg="${m.id}">${byLine(m, (open ? 'soruyor' : 'sordu') + (q.taskTitle ? ': ' + esc(q.taskTitle) : ''))}${md(m.text)}
    ${open ? `<div class="acts">${q.choices.map((c, i) => `<button class="btn ${i ? '' : 'main'}" data-act="choose" data-id="${esc(c.id)}">${esc(c.label)}</button>`).join('')}</div>`
      : `<p class="why">${q.state === 'answered' ? 'Yanıtınız: ' + esc(q.choices.find(c => c.id === q.answer)?.label ?? q.answer) : 'Çalışma durduğu için yanıtlanmadı.'}</p>`}</div>`;
  return `<div class="ask" data-msg="${m.id}">${byLine(m, (open ? 'soruyor' : 'sordu') + (q.taskTitle ? ': ' + esc(q.taskTitle) : ''))}${md(m.text)}
    ${open ? `<div class="in"><textarea rows="1" data-draft="${m.id}" aria-label="Yanıtınız" placeholder="Yanıtınız"></textarea><button class="btn main" data-act="answer">Yanıtla</button></div><div class="acts" style="margin-top:8px"><button class="textlink" data-act="decide">Kararı ajana bırak</button></div>`
      : `<p class="why">${q.state === 'answered' ? (q.answer ? 'Yanıtınız: ' + esc(q.answer) : 'Kararı ajana bıraktınız.') : 'Çalışma durduğu için yanıtlanmadı.'}</p>`}</div>`;
}
function changesHtml(m) {
  const fs = m.changes.files, undone = fs.filter(f => f.undone).length, sum = k => fs.reduce((n, f) => n + (f[k] ?? 0), 0), off = busy() ? 'disabled' : '';
  const d = (a, r) => `${a ? `<span class="add">+${a}</span> ` : ''}${r ? `<span class="del">−${r}</span>` : ''}`;
  return `<div class="changes" data-msg="${m.id}"><div class="head"><b>${fs.length} dosya değişti</b><span class="d small">${d(sum('added'), sum('removed'))}</span><span class="grow"></span>${undone < fs.length ? `<button class="quiet" data-act="undo" ${off}>${ic('undo')}Geri al</button>` : ''}${undone ? `<button class="quiet" data-act="redo" ${off}>${ic('redo')}Yeniden uygula</button>` : ''}</div>
    ${fs.map((f, i) => `<div class="file ${f.undone ? 'undone' : ''}" data-i="${i}"><button class="name clip" data-act="diff">${esc(f.path)}</button><span class="small dim">${f.undone ? 'geri alındı' : { A: 'yeni', D: 'silindi' }[f.status] ?? ''}</span><span class="d">${d(f.added, f.removed)}</span><button class="icon" data-act="${f.undone ? 'redo' : 'undo'}" data-tip="${f.undone ? 'Yeniden uygula' : 'Bu dosyayı geri al'}" aria-label="${esc(f.path)}: ${f.undone ? 'yeniden uygula' : 'geri al'}" ${off}>${ic(f.undone ? 'redo' : 'undo')}</button></div>`).join('')}</div>`;
}
function debateHtml(ms, planned) {
  const key = 'd' + ms[0].id, who = [...new Set(ms.map(m => m.provider))], rounds = Math.max(0, ...ms.map(m => parseInt(m.tags[0]) || 0)), last = ms.filter(m => /tur$/.test(m.tags[0] ?? '')).slice(-who.length);
  const names = who.map(pname).join(' ve '), done = rounds && last.length && last.every(m => m.tags.includes('Uzlaştı'));
  const text = who.length < 2 ? `${names} yaklaşımını yazdı` : !rounds ? `${names} yaklaşımlarını yazdı` : `${names} ${rounds} tur tartıştı${done ? ' ve uzlaştı' : ''}`;
  return `<details class="debate" data-key="${key}" ${isOpen(key, !planned) ? 'open' : ''}><summary>${ic('chev')}${who.map(mark).join('')}<span>${esc(text)}</span></summary><div class="in">${ms.map(msgHtml).join('')}</div></details>`;
}
const NOTE = { 'Uzlaştı': 'uzlaştı', 'İtirazı var': 'itiraz etti', 'Düzeltme gerekiyor': 'düzeltme istedi', 'Açık sorunlar var': 'açık sorunlar var', 'Plan denetimi': 'planı denetledi' };
function msgHtml(m) {
  if (m.author === 'user') return `<div class="user"><div>${esc(m.text)}</div></div>`;
  if (m.plan) return planHtml(m);
  if (m.question) return questionHtml(m);
  if (m.kind === 'notice') return `<div class="notice">${md(m.text)}</div>`;
  if (m.kind === 'error') return `<div class="error">${md(m.text)}</div>`;
  const us = Object.entries(m.usage ?? {}), sum = us.reduce((n, [, u]) => n + u.input + u.output, 0);
  return `<div class="msg">${byLine(m, esc(m.tags.map(t => NOTE[t] ?? t).join(', ')))}${md(m.text)}${m.changes ? changesHtml(m) : ''}${sum ? `<span class="usage" tabindex="0" data-tip="${esc(us.map(([p, u]) => pname(p) + ': ' + tokens(u)).join('\n'))}">${num(sum)} token kullanıldı</span>` : ''}</div>`;
}
function drawLog(stick) {
  const log = $('log'), box = $('msgs');
  stick ??= log.scrollHeight - log.scrollTop - log.clientHeight < 120;
  const drafts = [...box.querySelectorAll('[data-draft]')].map(x => ({ k: x.dataset.draft, v: x.value, f: x === document.activeElement, s: x.selectionStart }));
  if (!S.conv) { S.drawn = null; box.innerHTML = ''; return drawHello(); }
  const ms = S.conv.messages, parts = [], talk = m => ['proposal', 'critique'].includes(m.kind);
  for (let i = 0; i < ms.length; i++) {
    if (!talk(ms[i])) { parts.push(msgHtml(ms[i])); continue; }
    const group = [];
    while (i < ms.length && talk(ms[i])) group.push(ms[i++]);
    i--; parts.push(debateHtml(group, i < ms.length - 1 || !busy()));
  }
  // Only blocks that changed are replaced, so that a click, a text selection or an open list elsewhere survives an update.
  if (S.drawn?.id !== S.conv.id) { box.innerHTML = ''; S.drawn = { id: S.conv.id, parts: [] }; }
  parts.forEach((h, i) => {
    if (S.drawn.parts[i] === h) return;
    const t = document.createElement('template'); t.innerHTML = h;
    if (box.children[i]) box.children[i].replaceWith(t.content.firstElementChild); else box.append(t.content.firstElementChild);
  });
  while (box.children.length > parts.length) box.lastChild.remove();
  S.drawn.parts = parts;
  for (const d of drafts) { const x = box.querySelector(`[data-draft="${d.k}"]`); if (x) { x.value = d.v; if (d.f) { x.focus(); x.setSelectionRange(d.s, d.s); } } }
  if (stick) log.scrollTop = log.scrollHeight;
}
function drawHello() {
  const acc = S.accounts.some(a => a.status === 'ready'), p = project();
  $('hello').innerHTML = !acc ? `<h2>Önce bir hesap bağlayın</h2><p>Giriş, aracın kendi sayfasında tarayıcınızda yapılır.</p><div class="choices">${S.providers.map(providerChoice).join('')}</div>`
    : !p ? `<h2>Bir proje klasörü seçin</h2><p>Ajanlar yalnızca bu klasörde çalışır.</p><div class="acts" style="justify-content:center"><button class="btn main" data-act="folder">Klasör seç</button></div>`
      : `<h2>Ne yapalım?</h2>`;
  document.body.classList.toggle('setup', !acc || !p);
}
function drawTop() {
  const p = project(), st = S.conv?.status, on = busy();
  document.body.classList.toggle('fresh', !S.conv); if (S.conv) document.body.classList.remove('setup');
  $('title').textContent = S.conv?.title ?? '';
  $('stop').hidden = !on || st === 'approval'; $('mode').hidden = on; $('resume').hidden = st !== 'interrupted'; $('folder').hidden = !p;
  $('folder').innerHTML = ic('folder') + `<span class="clip">${esc(p?.name)}</span>`; $('folder').dataset.tip = p?.path ?? '';
  $('mode').innerHTML = ic(S.mode === 'team' ? 'team' : 'bolt') + MODE[S.mode][0] + ic('down');
  $('send').disabled = !p || !$('input').value.trim();
  const r = [...S.runs.values()].at(-1), asks = S.conv?.messages.filter(m => m.question?.state === 'open').length ?? 0;
  const act = [...S.agents.values()].filter(a => ['thinking', 'debating', 'coding', 'reviewing'].includes(a.state)).sort((a, b) => a.ts < b.ts ? 1 : -1)[0];
  $('live').hidden = !on || st === 'approval' || (st === 'question' && !act);
  if (!$('live').hidden) $('live').innerHTML = `<span class="spin"></span><span class="clip">${esc(r?.text ?? 'Çalışıyor')}${act?.text && act.text !== r?.text ? ` <span class="dim">${esc(' · ' + act.name + ': ' + act.text)}</span>` : ''}</span>`;
  $('input').placeholder = on && asks === 1 && !plan()?.plan.approved ? 'Ajanın sorusunu yanıtlayın' : st === 'approval' ? 'Planda ne değişsin?' : on ? 'Çalışan ekibe mesaj yazın' : S.conv ? 'Yanıtlayın ya da yeni bir iş verin' : 'Ne yapılmasını istediğinizi yazın';
  drawPanel();
}
function draw() { drawProjects(); drawAccounts(); drawLog(); drawTop(); }
async function openConv(id) { S.conv = await api('GET', '/api/conversations/' + id); S.projectId = S.conv.projectId; draw(); drawLog(true); }
function fresh(pid) { S.conv = null; if (pid) S.projectId = pid; draw(); $('input').focus(); }

// ---- live updates ----
function onUi(e) {
  const m = JSON.parse(e.data);
  if (m.type === 'hello') return load();
  if (m.type === 'accounts') { S.accounts = m.accounts; drawAccounts(); if (!S.conv) { drawLog(); drawTop(); } }
  if (m.type === 'settings') S.settings = m.settings;
  if (m.type === 'models') { S.models[m.provider] = m.catalog; drawLog(); }
  if (m.type === 'toast') toast(m.text);
  if (m.type === 'connections') { S.connections = m.connections; if (dlg.open && S.section === 'connections') settingsDialog('connections'); }
  if (m.type === 'schedules') { S.schedules = m.schedules; drawPanel(); }
  if (m.type === 'log' && S.log === m.agentId && dlg.open) appendLog([m.entry]);
  if (m.type === 'projects') { S.projects = m.projects; if (S.conv && !project()) S.conv = null; draw(); }
  if (m.type === 'conversation' && !S.conversations.some(c => c.id === m.conversation.id)) { S.conversations.push(m.conversation); drawProjects(); }
  if (m.type === 'conversation.removed') { S.conversations = S.conversations.filter(c => c.id !== m.id); if (S.conv?.id === m.id) S.conv = null; draw(); }
  if (m.type === 'status' || m.type === 'message') {
    const c = S.conversations.find(c => c.id === m.conversationId);
    if (c) { c.title = m.title; if (m.status) c.status = m.status; if (m.updatedAt) c.updatedAt = m.updatedAt; if (m.run) c.run = m.run;
      const t = m.message; if (t && t.author !== 'user' && !['notice', 'changes'].includes(t.kind) && t.text) c.last = t.text.replaceAll('**', '').replace(/\s+/g, ' ').slice(0, 160);
      if (m.status && !live(c)) S.fileStamp++;
      drawProjects(); drawPanel(); }
    if (S.conv?.id !== m.conversationId) return;
    S.conv.title = m.title;
    if (m.status) S.conv.status = m.status;
    if (m.message) { const i = S.conv.messages.findIndex(x => x.id === m.message.id); if (i < 0) S.conv.messages.push(m.message); else S.conv.messages[i] = m.message; }
    drawLog(); drawTop();
  }
}
let panelQueued = false;
function onActivity(e) {
  const m = JSON.parse(e.data);
  if (m.type === 'hello') { S.agents.clear(); S.runs.clear(); }
  if (m.type === 'agent') S.agents.set(m.agentId, m);
  if (m.type === 'agent.removed') S.agents.delete(m.agentId);
  if (m.type === 'run') { S.runs.delete(m.runId); S.runs.set(m.runId, m); }
  if (!panelQueued) { panelQueued = true; setTimeout(() => { panelQueued = false; drawTop(); }, 120); }
}
async function load() {
  const s = await api('GET', '/api/state');
  Object.assign(S, { accounts: s.accounts, projects: s.projects, conversations: s.conversations, providers: s.providers, settings: s.settings, models: s.models, hasOffice: s.hasOffice, connections: s.connections, schedules: s.schedules });
  document.title = 'Multi-Agent Orchestrator' + (s.demo ? ' (demo)' : '');
  S.projectId ??= S.projects.at(-1)?.id;
  if (S.conv) await openConv(S.conv.id).catch(() => { S.conv = null; draw(); }); else draw();
}
function connect() {
  const es = new EventSource('/api/stream'), on = fn => e => { try { Promise.resolve(fn(e)).catch(x => toast(x.message)); } catch (x) { toast(x.message); } };
  es.onmessage = on(onUi); es.addEventListener('activity', on(onActivity));
  es.onopen = () => $('offline').hidden = true; es.onerror = () => $('offline').hidden = false;
}

// ---- dialogs ----
const dlg = $('dlg'), closeBtn = `<button class="icon" data-act="close" aria-label="Kapat">${ic('x')}</button>`;
function dialog(html, handlers, cls) {
  S.log = null; S.login = null; S.section = null;
  dlg.className = cls ?? ''; dlg.onchange = null;
  dlg.innerHTML = html;
  dlg.onclick = run(async e => { const b = e.target.closest('[data-act]'); if (e.target === dlg) return dlg.close(); if (!b) return; if (b.dataset.act === 'close') return dlg.close(); await handlers[b.dataset.act]?.(b); });
  if (!dlg.open) dlg.showModal();
}
dlg.addEventListener('close', () => { S.log = null; S.login = null; S.section = null; });
function confirmDialog(title, text, label, fn) {
  dialog(`<header><h2>${esc(title)}</h2></header><p class="dim">${esc(text)}</p><div class="acts"><button class="btn" data-act="close">Vazgeç</button><button class="btn bad" data-act="ok">${esc(label)}</button></div>`, { async ok() { dlg.close(); await fn(); } });
}
function renameAccount(a) {
  const save = async () => { await api('PATCH', '/api/accounts/' + a.id, { label: $('accLabel').value }); dlg.close(); };
  dialog(`<header><h2>Hesabı adlandır</h2></header><input type="text" id="accLabel" maxlength="40" value="${esc(a.label)}" aria-label="Ad"><div class="acts"><button class="btn" data-act="close">Vazgeç</button><button class="btn main" data-act="save">Kaydet</button></div>`, { save });
  $('accLabel').select(); $('accLabel').onkeydown = e => { if (e.key === 'Enter') run(save)(); };
}

// Signing in: the CLI opens the browser and waits there; this dialog only follows the account's state.
const providerChoice = p => p.installed ? `<button class="choice" data-act="provider" data-id="${p.id}">${mark(p.id)}<span>${esc(p.name)}</span>${ic('chev')}</button>`
  : `<a class="choice" style="color:inherit;text-decoration:none" href="${esc(p.installUrl)}" target="_blank" rel="noopener">${mark(p.id)}<span>${esc(p.name)}</span><span class="sub">Bu bilgisayarda kurulu değil</span>${ic('open')}</a>`;
function addAccount(anchor) {
  openMenu(anchor, () => S.providers.map(p => ({ mark: p.id, label: p.name, sub: p.installed ? '' : 'Kurulu değil, kurulum sayfasını açar', act: () => p.installed ? addProvider(p.id) : void window.open(p.installUrl, '_blank', 'noopener') })), 'up');
}
async function addProvider(provider) {
  const p = S.providers.find(x => x.id === provider), create = async existing => {
    const id = await api('POST', '/api/accounts', { provider, label: null, existing });
    if (!existing) loginDialog(id); else dlg.close();
  };
  if (S.accounts.some(a => a.provider === provider && !a.home)) return create(false);
  dialog(`<header><h2>${esc(p.name)} hesabı ekle</h2>${closeBtn}</header>
    <button class="choice" data-act="existing">${ic('user')}<span>Bu bilgisayardaki oturumu kullan</span><span class="sub">Zaten giriş yapılmışsa hemen eklenir</span></button>
    <button class="choice" data-act="login">${ic('login')}<span>Başka bir hesapla giriş yap</span><span class="sub">Tarayıcıda ${esc(p.name)} giriş sayfası açılır</span></button>`, { existing: () => create(true), login: () => create(false) });
}
async function startLogin(id) { await api('POST', `/api/accounts/${id}/login`); loginDialog(id); }
function loginDialog(id) {
  dialog('<div class="login"></div>', {
    async cancel() { dlg.close(); await api('POST', `/api/accounts/${id}/cancel-login`); },
    async reopen() { await api('POST', `/api/accounts/${id}/restart-login`); toast('Giriş sayfası tarayıcıda yeniden açılıyor.'); },
    async retry() { await api('POST', `/api/accounts/${id}/login`); },
  });
  S.login = id; S.loginDrawn = null; drawLogin();
}
function drawLogin() {
  if (!S.login || !dlg.open) return;
  const a = S.accounts.find(x => x.id === S.login), box = dlg.querySelector('.login'); if (!box) return;
  if (!a) { if (S.loginDrawn) dlg.close(); return; }
  const key = a.status + a.error + a.email; if (S.loginDrawn === key) return; S.loginDrawn = key;
  const p = S.providers.find(x => x.id === a.provider);
  box.innerHTML = a.status === 'ready' && !a.error?.startsWith('Giriş') ? `<div class="big" style="color:var(--good)">${ic('check')}</div><h2>Hesap bağlandı</h2><p class="dim">${esc(a.email ?? a.label)}</p>${a.error ? `<p class="warnt small">${esc(a.error)}</p>` : ''}<div class="acts"><button class="btn main" data-act="close">Tamam</button></div>`
    : a.status === 'login' || a.status === 'new' ? `<div class="big" data-p="${esc(a.provider)}"><span class="spin"></span></div><h2>${p.console ? 'Açılan pencerede girişi tamamlayın' : 'Tarayıcıda girişi tamamlayın'}</h2><p class="dim">${p.console ? `${esc(p.name)} girişi kendi penceresinde soruyor.` : `${esc(p.name)} giriş sayfası açıldı. İşiniz bitince burası kendiliğinden güncellenir. Farklı bir hesap ekliyorsanız tarayıcıda önce o hesaba geçin.`}</p><div class="acts"><button class="btn" data-act="cancel">Vazgeç</button><button class="btn" data-act="reopen">Sayfayı yeniden aç</button></div>`
      : `<div class="big" style="color:var(--bad)">${ic('x')}</div><h2>Giriş tamamlanmadı</h2><p class="dim">${esc((a.error ?? '').replace(/^Giriş tamamlanmadı\.\s*/, ''))}${a.status === 'ready' ? ' Önceki oturum açık kaldı.' : ''}</p><div class="acts"><button class="btn" data-act="close">Kapat</button><button class="btn main" data-act="retry">Yeniden dene</button></div>`;
}

const SECTIONS = { general: 'Genel', connections: 'Bağlantılar', models: 'Modeller', team: 'Ekip çalışması' };
const SOURCE = { claude: 'Claude Code ayarından', desktop: 'Claude uygulamasından', codex: 'Codex ayarından', custom: 'Sizin eklediğiniz', agent: 'Ajanların yazdığı' };
const ADVISED = { debateRounds: 2, reviewRounds: 1, maxParallel: 3, maxPerProvider: 2 };
function settingsDialog(tab = 'general') {
  const s = S.settings, here = S.providers.filter(p => p.installed);
  const line = (t, sub, control) => `<div class="set1"><div>${esc(t)}${sub ? `<div class="sub">${esc(sub)}</div>` : ''}</div>${control}</div>`;
  const sw = (k, t) => `<input type="checkbox" class="switch" role="switch" data-k="${k}" aria-label="${esc(t)}" ${s[k] ? 'checked' : ''}>`;
  const sel = (k, t, opts, cur) => `<select data-k="${esc(k)}" aria-label="${esc(t)}">${opts.map(([v, l]) => `<option value="${esc(v)}" ${String(v) === String(cur ?? '') ? 'selected' : ''}>${esc(l)}</option>`).join('')}</select>`;
  const level = (k, t, sub, names) => line(t, sub, sel(k, t, names.map((n, i) => [i, n + (i === ADVISED[k] ? ' (önerilen)' : '')]).filter(Boolean), s[k]));
  const models = p => { const c = S.models[p.id], own = [...Object.entries(s.tierModel).filter(([k]) => k.startsWith(p.id + ':')).map(([, v]) => v), s.leadModel[p.id]].filter(Boolean); return [...new Set([...(c?.models.map(m => m.id) ?? []), ...own])].map(id => [id, mname(p.id, id)]); };
  const body = {
    general: () => line('Görünüm', '', `<select id="themeSel" aria-label="Görünüm">${[['', 'Windows ile aynı'], ['light', 'Açık'], ['dark', 'Koyu']].map(([v, l]) => `<option value="${v}" ${pref('theme') === v ? 'selected' : ''}>${l}</option>`).join('')}</select>`) +
      line('Planı önce bana göster', 'Kapalıysa ajanlar planı onayınızı beklemeden uygular.', sw('approvePlan', 'Planı önce bana göster')) +
      line('Komut çalıştırma', 'Otomatikte riskli komutları aracın kendi denetimi engeller. Sınırlıda Claude yalnızca dosya düzenler.', sel('permission', 'Komut çalıştırma', [['auto', 'Otomatik'], ['edits', 'Sınırlı']], s.permission)) +
      line('Codex internete erişebilsin', 'Paket kurması gereken işlerde açın.', sw('codexNetwork', 'Codex internete erişebilsin')),
    connections: () => `<p class="small dim" style="margin:6px 0 4px">Açtığınız bağlantıları (MCP) Claude Code ve Codex, bütün hesaplarda birlikte kullanır.</p>` +
      S.connections.map(c => {
        const state = c.state === 'error' ? `<span class="err">${esc(c.error)}</span>` : esc([SOURCE[c.source], c.state === 'ready' ? `${c.tools} araç` : c.state === 'starting' ? 'başlatılıyor' : c.detail].filter(Boolean).join(', '));
        return `<div class="set1 conn" data-id="${esc(c.id)}"><div><span>${esc(c.name)}</span><div class="sub">${state}</div>${c.enabled && c.state !== 'error' ? `<select data-trust aria-label="${esc(c.name)}, izin"><option value="">Değişiklikten önce sorsun</option><option value="1" ${c.trusted ? 'selected' : ''}>Sormadan kullansın</option></select>` : ''}</div>
          ${['custom', 'agent'].includes(c.source) ? `<button class="icon" data-act="delConn" data-tip="Kaldır" aria-label="${esc(c.name)}: kaldır">${ic('trash')}</button>` : ''}<input type="checkbox" class="switch" role="switch" data-conn aria-label="${esc(c.name)}" ${c.enabled ? 'checked' : ''}></div>`;
      }).join('') + (S.connections.length ? '' : '<p class="dim" style="margin:18px 0">Bu bilgisayarda kurulu bağlantı bulunamadı.</p>') +
      `<div class="acts" style="justify-content:flex-start"><button class="btn" data-act="addConn">Bağlantı ekle</button><button class="btn" data-act="scanConn">Yeniden tara</button></div>`,
    models: () => `<p class="small dim" style="margin:6px 0 0">Plan her görev için bir seviye seçer. Seviyelerin hangi modeli kullanacağını buradan değiştirebilirsiniz.</p>` + here.map(p => `<h3>${mark(p.id)}${esc(p.name)}</h3>` +
      Object.entries(TIER).map(([k, l]) => line(l, '', sel(`tierModel.${p.id}:${k}`, `${p.name}, ${l}`, [['', 'Otomatik' + (S.models[p.id]?.tiers[k] ? ` (${mname(p.id, S.models[p.id].tiers[k])})` : '')], ...models(p)], s.tierModel[p.id + ':' + k]))).join('') +
      line('Tartışma ve denetim', '', sel(`leadModel.${p.id}`, `${p.name}, tartışma modeli`, [['', 'Aracın varsayılanı'], ...models(p)], s.leadModel[p.id])) +
      line('Tartışma eforu', '', sel(`leadEffort.${p.id}`, `${p.name}, tartışma eforu`, [['', 'Aracın varsayılanı'], ...['low', 'medium', 'high', 'xhigh', 'max'].map(e => [e, EFFORT[e]])], s.leadEffort[p.id]))).join(''),
    team: () => level('debateRounds', 'Plan öncesi tartışma', 'Ajanlar plandan önce birbirinin fikrini eleştirir. Anlaşırlarsa erken biter.', ['Tartışmasınlar', ...[1, 2, 3, 4, 5].map(n => `En çok ${n} tur`)]) +
      level('reviewRounds', 'Biten işi denetleme', 'Bir ajan sonucu denetler, sorun bulursa düzelttirir. Her düzeltme biraz daha kota harcar.', ['Denetlemesinler', ...[1, 2, 3].map(n => `En çok ${n} düzeltme`)]) +
      level('maxParallel', 'Aynı anda çalışan ajan', 'Çok ajan işi hızlandırır, kotayı da daha çabuk bitirir.', [, ...[1, 2, 3, 4, 5, 6, 7, 8].map(n => `En çok ${n} ajan`)]) +
      level('maxPerProvider', 'Aynı araçtan çalışan ajan', 'Yukarıdaki sayının içinde, örneğin en çok kaç Claude Code çalışsın.', [, ...[1, 2, 3, 4, 5, 6].map(n => `En çok ${n} ajan`)]) +
      (Object.keys(ADVISED).some(k => s[k] !== ADVISED[k]) ? '<div class="acts" style="justify-content:flex-start;margin-top:14px"><button class="textlink" data-act="advised">Önerilen ayarlara dön</button></div>' : '') +
      S.providers.filter(p => !p.installed || s.cliPath[p.id]).map(p => line(p.name, p.installed ? 'Seçtiğiniz program kullanılıyor.' : 'Bu bilgisayarda bulunamadı.', p.installed ? `<button class="btn" data-act="unpick" data-id="${p.id}">Seçimi kaldır</button>`
        : `<div class="row"><a class="btn" href="${esc(p.installUrl)}" target="_blank" rel="noopener">Kur</a><button class="btn" data-act="pick" data-id="${p.id}">Dosyayı seç</button></div>`)).join(''),
  };
  dialog(`<div class="setnav" role="tablist"><h2>Ayarlar</h2>${Object.entries(SECTIONS).map(([k, l]) => `<button role="tab" data-act="tab" data-k="${k}" aria-selected="${k === tab}">${l}</button>`).join('')}</div><div class="setbody"><header><h2>${SECTIONS[tab]}</h2>${closeBtn}</header>${body[tab]()}</div>`, {
    tab: b => settingsDialog(b.dataset.k),
    addConn: () => connectionDialog(),
    async scanConn() { await api('POST', '/api/connections/refresh'); },
    delConn: b => { const c = S.connections.find(c => c.id === b.closest('.conn').dataset.id); confirmDialog(`${c.name} kaldırılsın mı?`, 'Ajanlar bu bağlantıyı artık kullanamaz.', 'Kaldır', async () => { await api('DELETE', '/api/connections/' + encodeURIComponent(c.id)); settingsDialog('connections'); }); },
    async advised() { await api('PUT', '/api/settings', { ...S.settings, ...ADVISED }); await load(); settingsDialog('team'); },
    async pick(b) { await api('POST', `/api/providers/${b.dataset.id}/pick`); await load(); settingsDialog('team'); },
    async unpick(b) { const n = structuredClone(S.settings); delete n.cliPath[b.dataset.id]; await api('PUT', '/api/settings', n); await load(); settingsDialog('team'); },
  }, 'set');
  S.section = tab;
  $('themeSel')?.addEventListener('change', e => { e.stopPropagation(); setTheme(e.target.value); });
  // Every change is saved at once.
  dlg.onchange = run(async e => {
    const conn = e.target.closest('.conn');
    if (conn) return void await api('PATCH', '/api/connections/' + encodeURIComponent(conn.dataset.id), 'conn' in e.target.dataset ? { enabled: e.target.checked } : { trusted: !!e.target.value });
    const [k, sub] = e.target.dataset.k.split(/\.(.*)/s), n = structuredClone(S.settings), v = e.target.type === 'checkbox' ? e.target.checked : e.target.value.trim();
    if (sub === undefined) n[k] = typeof n[k] === 'number' ? +v : v; else if (v) n[k][sub] = v; else delete n[k][sub];
    await api('PUT', '/api/settings', n); S.settings = n;
    if (k in ADVISED) settingsDialog('team');
  });
}
function connectionDialog() {
  dialog(`<header><h2>Bağlantı ekle</h2>${closeBtn}</header><label class="field">Adres ya da komut<input type="text" id="cTarget" spellcheck="false" placeholder="https://ornek.com/mcp"></label><label class="field">Ad<input type="text" id="cName" maxlength="40"></label>
    <label class="field" id="cKeyRow">Erişim anahtarı, sunucu istiyorsa<input type="password" id="cKey" autocomplete="off"></label><div class="acts"><button class="btn" data-act="back">Vazgeç</button><button class="btn main" data-act="save">Ekle</button></div>`, {
    back: () => settingsDialog('connections'),
    async save(b) { b.disabled = true; try { await api('POST', '/api/connections', { target: $('cTarget').value, name: $('cName').value, key: $('cKey').value }); settingsDialog('connections'); } finally { b.disabled = false; } },
  });
  const key = () => $('cKeyRow').hidden = !/^https?:/i.test($('cTarget').value.trim()); $('cTarget').oninput = key; key(); $('cTarget').focus();
}
async function diffDialog(m, f) {
  const { diff } = await api('GET', `/api/conversations/${S.conv.id}/diff?message=${m.id}&path=${encodeURIComponent(f.path)}`);
  let a = 0, b = 0;
  const rows = diff.split('\n').slice(Math.max(0, diff.split('\n').findIndex(l => l.startsWith('@@')))).filter((l, i, all) => l || i < all.length - 1).map(l => {
    const h = l.match(/^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@(.*)/);
    if (h) { a = +h[1]; b = +h[2]; return `<tr class="hunk"><td colspan="2"></td><td>Satır ${b || a}</td></tr>`; }
    const k = l[0], text = esc(l.slice(1).replace(/\r$/, ''));
    if (k === '+') return `<tr class="p"><td></td><td>${b++}</td><td><i>+</i>${text}</td></tr>`;
    if (k === '-') return `<tr class="m"><td>${a++}</td><td></td><td><i>−</i>${text}</td></tr>`;
    if (k === ' ') return `<tr><td>${a++}</td><td>${b++}</td><td><i> </i>${text}</td></tr>`;
    return l.startsWith('\\') ? '' : `<tr><td></td><td></td><td>${esc(l)}</td></tr>`;
  }).join('');
  dialog(`<header><h2 class="clip">${esc(f.path)}</h2>${closeBtn}</header>${f.added == null ? '<p class="dim">Bu dosya metin değil, içeriği gösterilemiyor.</p>' : rows.includes('<tr') && diff.includes('@@') ? `<div class="scroll"><table class="diff">${rows}</table></div>` : '<p class="dim">Dosyanın içeriği boş.</p>'}`, {}, 'wide');
}
function applyDialog(m, undo, files) {
  const go = async () => {
    const { skipped } = await api('POST', `/api/conversations/${S.conv.id}/apply`, { messageId: m.id, paths: files.map(f => f.path), undo });
    if (skipped.length) toast('Sonradan değiştirildiği için dokunulmadı: ' + skipped.join(', '));
  };
  const what = files.length === 1 ? files[0].path : files.length + ' dosya';
  confirmDialog(undo ? 'Değişiklikler geri alınsın mı?' : 'Değişiklikler yeniden uygulansın mı?', `${what} ${undo ? 'çalışmadan önceki haline döner. Yeniden uygulayabilirsiniz.' : 'çalışmanın bıraktığı hale döner.'} Sonradan düzenlenmiş dosyalara dokunulmaz.`, undo ? 'Geri al' : 'Uygula', go);
}
const KIND = { prompt: 'Verilen talimat', user: 'Sizden gelen mesaj', text: '', tool: 'Araç', edit: 'Dosya', output: 'Çıktı', model: 'Model', result: 'Yanıt', error: 'Hata' };
function entryHtml(e) {
  const at = `<time>${new Date(e.at).toLocaleTimeString('tr-TR')}</time>`;
  if (e.kind === 'usage') { try { return `<div class="entry dim">${at}<div>${esc(tokens(JSON.parse(e.text)))}</div></div>`; } catch { return ''; } }
  let body = esc(e.text);
  if (e.kind === 'result') try { body = esc(JSON.stringify(JSON.parse(e.text), null, 2)); } catch { }
  const lines = e.text.split('\n').length, fold = ['prompt', 'result'].includes(e.kind) || (e.kind === 'output' && (lines > 6 || e.text.length > 500));
  if (!e.text.trim()) return '';
  return `<div class="entry" data-k="${esc(e.kind)}">${at}<div>${fold ? `<details><summary>${KIND[e.kind]}${e.kind === 'output' ? `, ${lines} satır` : ''}</summary><pre>${body}</pre></details>` : e.kind === 'output' ? `<pre>${body}</pre>` : e.kind === 'text' ? md(e.text) : `<span class="k">${KIND[e.kind] ?? esc(e.kind)}</span> ${body}`}</div></div>`;
}
function appendLog(entries) {
  const box = $('entries'), end = box.scrollHeight - box.scrollTop - box.clientHeight < 80;
  box.insertAdjacentHTML('beforeend', entries.map(entryHtml).join(''));
  if (end) box.scrollTop = box.scrollHeight;
}
async function logDialog(id, name) {
  const entries = await api('GET', '/api/logs/' + encodeURIComponent(id));
  dialog(`<header><h2 class="clip">${esc(name)}</h2>${closeBtn}</header><div id="entries" class="scroll" tabindex="0">${entries.length ? '' : '<p class="dim">Bu ajan henüz bir adım atmadı.</p>'}</div>`, {}, 'wide');
  S.log = id;
  appendLog(entries);
}

// ---- wiring ----
$('newChat').innerHTML = ic('edit') + 'Yeni sohbet'; $('addProject').innerHTML = ic('addfolder'); $('addAccount').innerHTML = ic('plus') + 'Hesap ekle'; $('settingsBtn').innerHTML = ic('gear') + 'Ayarlar';
$('panelBtn').innerHTML = ic('panel'); $('send').innerHTML = ic('up'); $('stop').innerHTML = ic('stop');
$('newChat').onclick = () => fresh();
$('addAccount').onclick = e => addAccount(e.currentTarget);
$('settingsBtn').onclick = () => settingsDialog();
function setTheme(t) { if (t !== undefined) pref('theme', t); applyTheme(); const d = isDark(), l = d ? 'Açık görünüme geç' : 'Koyu görünüme geç'; $('themeBtn').innerHTML = ic(d ? 'sun' : 'moon'); $('themeBtn').dataset.tip = l; $('themeBtn').setAttribute('aria-label', l); }
$('themeBtn').onclick = () => { hideTip(); setTheme(isDark() ? 'light' : 'dark'); };
sysDark.addEventListener('change', () => setTheme()); setTheme();
const pickFolder = run(async () => { const p = await api('POST', '/api/projects/pick'); if (p) fresh(p.id); });
$('addProject').onclick = pickFolder;
$('hello').onclick = run(async e => { const b = e.target.closest('[data-act]'); if (b?.dataset.act === 'folder') await pickFolder(); if (b?.dataset.act === 'provider') await addProvider(b.dataset.id); });
$('accountList').onclick = e => { const b = e.target.closest('.acc'); if (b) accountMenu(b.dataset.id, b); };
const openFolder = id => api('POST', `/api/projects/${id}/open`);
$('folder').onclick = e => openMenu(e.currentTarget, () => S.conv ? [{ icon: 'open', label: 'Klasörü aç', act: () => openFolder(project().id) }]
  : [...S.projects.map(p => ({ icon: 'folder', label: p.name, on: p.id === S.projectId, act: () => fresh(p.id) })), '<hr>', { icon: 'addfolder', label: 'Başka klasör seç', act: pickFolder }], 'up');
$('mode').onclick = e => openMenu(e.currentTarget, () => Object.entries(MODE).map(([k, [l, sub]]) => ({ icon: k === 'team' ? 'team' : 'bolt', label: l, sub, on: S.mode === k, act: () => { S.mode = k; drawTop(); $('input').focus(); } })), 'up');
$('projectList').onclick = run(async e => {
  const b = e.target.closest('[data-act]'), act = b?.dataset.act, pid = e.target.closest('[data-project]')?.dataset.project, cid = e.target.closest('[data-conv]')?.dataset.conv;
  if (act === 'open') await openConv(cid);
  if (act === 'new') fresh(pid);
  if (act === 'pmenu') openMenu(b, () => [{ icon: 'edit', label: 'Yeni sohbet', act: () => fresh(pid) }, { icon: 'open', label: 'Klasörü aç', act: () => openFolder(pid) },
    { icon: 'trash', label: 'Listeden kaldır', danger: true, act: () => confirmDialog('Proje listeden kaldırılsın mı?', 'Sohbetleri ve geri alma kayıtları silinir. Klasördeki dosyalara dokunulmaz.', 'Kaldır', () => api('DELETE', '/api/projects/' + pid)) }]);
  if (act === 'rmconv') confirmDialog('Sohbet silinsin mi?', 'Geri getirilemez. Proje dosyaları etkilenmez.', 'Sil', () => api('DELETE', '/api/conversations/' + cid));
});
const openLog = b => logDialog(b.dataset.agent, b.dataset.name);
$('log').onclick = run(async e => {
  const b = e.target.closest('[data-act]'), act = b?.dataset.act; if (!act) return;
  if (act === 'log') return openLog(b);
  const url = '/api/conversations/' + S.conv.id, box = b.closest('[data-msg]'), m = box && S.conv.messages.find(x => x.id === box.dataset.msg);
  if (act === 'approve' || act === 'reject') await api('POST', url + '/decide', { ok: act === 'approve', feedback: '' });
  if (act === 'choose') {
    if (b.dataset.id === 'show') return void await api('POST', '/api/browser/show');
    await api('POST', url + '/answer', { messageId: m.id, text: b.dataset.id });
  }
  if (act === 'answer' || act === 'decide') {
    const t = box.querySelector('textarea'), text = act === 'answer' ? t.value.trim() : '';
    if (act === 'answer' && !text) { t.focus(); return toast('Önce yanıtınızı yazın.'); }
    await api('POST', url + '/answer', { messageId: m.id, text });
  }
  const i = b.closest('.file')?.dataset.i, f = i && m.changes.files[i];
  if (act === 'diff') await diffDialog(m, f);
  if (act === 'undo' || act === 'redo') applyDialog(m, act === 'undo', f ? [f] : m.changes.files.filter(x => x.undone === (act === 'redo')));
});
$('log').onchange = run(async e => {
  const box = e.target.closest('.pick'); if (!box) return;
  const v = k => box.querySelector(`[data-k=${k}]`).value, t = plan().plan.tasks.find(t => t.id === box.dataset.task);
  const [kind, id] = [v('model').slice(0, v('model').indexOf(':')), v('model').slice(v('model').indexOf(':') + 1)];
  // A model belongs to one agent, so changing the agent goes back to the level.
  const model = kind === 'model' && e.target.dataset.k !== 'provider' ? id : null;
  try { await api('PATCH', `/api/conversations/${S.conv.id}/tasks/${encodeURIComponent(t.id)}`, { provider: v('provider'), tier: kind === 'tier' ? id : t.tier, model, effort: v('effort') }); }
  catch (x) { drawLog(); throw x; }
});
$('log').onkeydown = e => { if (e.key === 'Enter' && !e.shiftKey && !e.isComposing && e.target.dataset.draft) { e.preventDefault(); e.target.closest('.ask').querySelector('[data-act=answer]').click(); } };
// Only the person's own clicks count: the browser also reports a block that was drawn open.
$('msgs').addEventListener('click', e => { const d = e.target.closest('summary')?.parentElement; if (d?.dataset.key) S.toggled.set(d.dataset.key, !d.open); });
$('composer').onsubmit = run(async e => {
  e.preventDefault();
  const text = $('input').value.trim(), p = project();
  if (!text || !p || S.sending) return;
  S.sending = true;
  try {
    if (!S.conv) await openConv(await api('POST', '/api/conversations', { projectId: p.id }));
    await api('POST', `/api/conversations/${S.conv.id}/messages`, { text, mode: S.mode });
    $('input').value = ''; $('input').style.height = '';
    drawTop(); drawLog(true);
  } finally { S.sending = false; }
});
$('composer').onclick = e => { if (e.target === $('composer') || e.target.classList.contains('grow')) $('input').focus(); };
$('input').onkeydown = e => { if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); $('composer').requestSubmit(); } };
$('input').oninput = e => { e.target.style.height = 'auto'; e.target.style.height = Math.min(220, e.target.scrollHeight) + 'px'; $('send').disabled = !project() || !e.target.value.trim(); };
$('stop').onclick = run(() => api('POST', `/api/conversations/${S.conv.id}/stop`));
$('resume').onclick = run(() => api('POST', `/api/conversations/${S.conv.id}/resume`));
setInterval(() => { if (!menuFor) drawAccounts(); }, 60000);
