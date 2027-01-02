'use strict';
const $ = id => document.getElementById(id);
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const S = { accounts: [], projects: [], conversations: [], providers: [], settings: {}, models: {}, agents: new Map(), runs: new Map(), conv: null, projectId: null, tab: pref('tab') || 'threads', connections: [], schedules: [], toggled: new Map(), log: null, login: null, mode: 'team', panel: pref('panel') === '1' };

const TIER = { light: L("Hafif"), standard: L("Standart"), strong: L("Güçlü") };
const TASK = { pending: L("Sırada"), running: L("Çalışıyor"), asking: L("Yanıtınızı bekliyor"), waiting: L("Kota bekliyor"), done: L("Bitti"), failed: L("Tamamlanamadı"), skipped: L("İptal edildi") };
const MODE = { team: [L("Ekip"), L("Ajanlar tartışır, plan yapar ve işi paylaşır")], quick: [L("Hızlı yanıt"), L("Tek ajan yanıtlar, dosya değiştirmez")] };

const PATHS = {
  whip: 'M4 20l5.500-5.500M9.500 14.500C13 9 12 4.500 16 4.500s4 5.500 1.500 6.500-4-1.500-2-3.500',
  plus: 'M12 5v14M5 12h14', gear: 'M4 7h9M17 7h3M4 17h3M11 17h9M15 4.8v4.4M9 14.8v4.4', folder: 'M3.5 6.5a1.5 1.5 0 0 1 1.5-1.5h4l2 2.5h8a1.5 1.5 0 0 1 1.5 1.5v8.500a1.500 1.500 0 0 1-1.500 1.500H5a1.500 1.500 0 0 1-1.500-1.500z', addfolder: 'M12 19H5a1.500 1.500 0 0 1-1.500-1.500v-11A1.500 1.500 0 0 1 5 5h4l2 2.500h8A1.500 1.500 0 0 1 20.500 9v3M18 15v6M15 18h6',
  edit: 'M12 5H6a1.500 1.500 0 0 0-1.500 1.500V18A1.500 1.500 0 0 0 6 19.500h11.500A1.500 1.500 0 0 0 19 18v-6M10 14l.6-2.600L18.200 3.800l2 2-7.600 7.600z', panel: 'M4 5h16v14H4zM14.500 5v14', x: 'M6 6l12 12M18 6L6 18', check: 'M5 12.500l4.500 4.500L19 7.500', chev: 'M9 6l6 6-6 6', down: 'M6 9l6 6 6-6', up: 'M12 19V5M6 11l6-6 6 6', stop: 'M5 5h14v14H5z',
  user: 'M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4.500 20c.8-3.600 3.800-5.500 7.500-5.500s6.700 1.900 7.500 5.500', refresh: 'M19.500 12a7.500 7.500 0 1 1-2.200-5.300L20 9.300M20 4.500v4.800h-4.800', trash: 'M5 7h14M10 7V4.500h4V7M6.500 7l.8 12.500h9.400L17.500 7M10.200 10.500v5.500M13.800 10.500v5.500', pen: 'M4.500 19.500l1-4L16 5l3 3L8.500 18.500z', login: 'M13 4.500h5A1.500 1.500 0 0 1 19.500 6v12a1.500 1.500 0 0 1-1.500 1.500h-5M4 12h11M11 8l4 4-4 4',
  list: 'M8.500 6.500H20M8.500 12H20M8.500 17.500H20M4.200 6.500h.1M4.200 12h.1M4.200 17.500h.1', undo: 'M8.500 5L4.500 9l4 4M5 9h9a5.500 5.500 0 0 1 0 11h-3', redo: 'M15.500 5l4 4-4 4M19 9h-9a5.500 5.500 0 0 0 0 11h3', dots: 'M5.500 12h.1M12 12h.1M18.500 12h.1', open: 'M13.500 4.500h6v6M19.500 4.500L11 13M17 13.500V18a1.500 1.500 0 0 1-1.500 1.500H6A1.500 1.500 0 0 1 4.500 18V8.500A1.500 1.500 0 0 1 6 7h4.500',
  sun: 'M12 16a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM12 3v2M12 19v2M3 12h2M19 12h2M5.600 5.600l1.400 1.400M17 17l1.400 1.400M5.600 18.400L7 17M17 7l1.400-1.400', moon: 'M19.500 14.500A8 8 0 0 1 9.500 4.500a8 8 0 1 0 10 10z',
  clip: 'M19 11.500l-7.300 7.300a4.500 4.500 0 0 1-6.400-6.400l7.800-7.800a3 3 0 0 1 4.300 4.300l-7.800 7.800a1.500 1.500 0 0 1-2.200-2.200l7-7',
  team: 'M9 11.500a3.200 3.200 0 1 0 0-6.400 3.200 3.200 0 0 0 0 6.400zM3 19c.6-3 3-4.700 6-4.700s5.400 1.700 6 4.700M16 5.400a3.200 3.200 0 0 1 0 5.900M18 14.700c1.600.7 2.700 2.200 3 4.300', bolt: 'M13 3.500L5.500 13.500H12l-1 7 7.500-10H12z', circle: 'M12 19a7 7 0 1 0 0-14 7 7 0 0 0 0 14z', clock: 'M12 20a8 8 0 1 0 0-16 8 8 0 0 0 0 16zM12 7.500V12l3 2', ask: 'M9 9.300a3 3 0 1 1 4.300 2.700c-.9.500-1.300 1-1.300 2M12 17.500v.1', dash: 'M7 12h10',
  globe: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM3 12h18M12 3c2.500 2.500 3.500 5.500 3.500 9s-1 6.500-3.500 9c-2.500-2.500-3.500-5.500-3.500-9s1-6.500 3.500-9z',
  file: 'M13.500 4H7.500A1.500 1.500 0 0 0 6 5.500v13A1.500 1.500 0 0 0 7.500 20h9a1.500 1.500 0 0 0 1.500-1.500V8.500zM13.500 4v4.500H18', book: 'M12 6.500C10 5 7.500 4.700 4 5v13c3.500-.3 6 0 8 1.500 2-1.500 4.500-1.800 8-1.500V5c-3.500-.3-6 0-8 1.500zM12 6.500v13', star: 'M12 4l2.400 5 5.600.7-4.100 3.800 1.100 5.500-5-2.800-5 2.800 1.100-5.500L4 9.700 9.600 9z', office: 'M3 8l9-5 9 5-9 5zM3 8v9l9 5 9-5V8M12 13v9M7.5 5.5l9 5v4', search: 'M10.800 17a6.200 6.200 0 1 0 0-12.400 6.200 6.200 0 0 0 0 12.400zM15.500 15.500L20 20', wide: 'M14 4.500h5.500V10M19.500 4.500L13.500 10.500M10 19.500H4.500V14M4.500 19.500l6-6', narrow: 'M19.500 10H14V4.500M14 10l5.500-5.500M4.500 14H10v5.500M10 14l-5.500 5.500', pin: 'M9 4h6l-.8 6 3.300 3.500h-11L9.800 10zM12 13.500V20', play: 'M8 5.500v13l10-6.500z', plug: 'M9 4v5M15 4v5M6.500 9h11v2.500a5.500 5.500 0 0 1-11 0zM12 17v3.500',
  branch: 'M7 8.500v7M7 8.500a2 2 0 1 0 0-4 2 2 0 0 0 0 4zM7 19.500a2 2 0 1 0 0-4 2 2 0 0 0 0 4zM17 8.500a2 2 0 1 0 0-4 2 2 0 0 0 0 4zM17 8.500c0 4-6 3.500-9.300 5.800', terminal: 'M4 5.500h16v13H4zM7.500 9.500l2.500 2.500-2.500 2.500M12.500 15h4',
  memory: 'M7 3.500h10v17l-5-3.500-5 3.500zM10 8h4M10 11.500h4', chart: 'M4.500 4v15.500H20M8.500 16v-4M12.500 16V8M16.500 16v-6', back: 'M15 6l-6 6 6 6',
  copy: 'M9 8.500h9.500V20H9zM15 8.500V4.500H5.500V16H9', cut: 'M8.300 15.700L18 4.500M15.700 15.700L6 4.500M6.500 20a2.500 2.500 0 1 0 0-5 2.500 2.500 0 0 0 0 5zM17.500 20a2.500 2.500 0 1 0 0-5 2.500 2.500 0 0 0 0 5z', paste: 'M9 5H6v15h12V5h-3M9 3.500h6v3.500H9z', select: 'M4.500 8V4.500H8M16 4.500h3.500V8M19.500 16v3.500H16M8 19.500H4.500V16M8.500 9h7M8.500 12h7M8.500 15h4', chevUp: 'M6 15l6-6 6 6',
  claude: 'M12 3.500v17M3.500 12h17M6 6l12 12M18 6L6 18', codex: 'M8.5 14.02V6.4l5.1-2.95a5.4 5.4 0 0 1 7.48 7.19', gemini: 'M12 3c.7 5.300 3.700 8.300 9 9-5.300.7-8.300 3.700-9 9-.7-5.300-3.700-8.300-9-9 5.300-.7 8.300-3.700 9-9z', other: 'M12 19a7 7 0 1 0 0-14 7 7 0 0 0 0 14z',
};
const directionalIcons = new Set(['panel', 'chev', 'back', 'undo', 'redo']);
const chatGptIcon = `<svg viewBox="0 0 24 24" aria-hidden="true" style="stroke-width:1.55;fill:none">${Array.from({ length: 6 }, (_, i) => `<path transform="rotate(${i * 60} 12 12)" d="${PATHS.codex}"/>`).join('')}</svg>`;
const ic = n => n === 'codex' ? chatGptIcon : `<svg class="${directionalIcons.has(n) ? 'directional' : ''}" viewBox="0 0 24 24" aria-hidden="true"><path d="${PATHS[n]}"${n === 'dots' || n === 'list' ? ' stroke-width="2.2"' : ''}/></svg>`;
const mark = p => `<span class="mark" data-p="${esc(p ?? '')}">${ic(['claude', 'codex', 'gemini'].includes(p) ? p : 'other')}</span>`;

const pname = id => S.providers.find(p => p.id === id)?.name ?? id;
// The names and ranks of the agents in the 3D office. src/Core/People.cs gives out the same seats.
const NAMES = L("Ece|Mert|Defne|Selin|Kerem|Nil|Emre|Zeynep|Can|Elif|Deniz|Burak|Aslı|Ozan|Derya|Tolga|İpek|Barış|Ceren|Umut|Melis|Kaan|Ada|Efe|Duru|Arda|Lara|Ege|Mira|Rüzgar").split('|');
const RANK = { lead: L("Takım lideri"), reviewer: L("Denetçi"), helper: L("Yardımcı"), light: L("Uzman yardımcısı"), standard: L("Uzman"), strong: L("Kıdemli uzman") };
const memberSeat = p => ({ claude: 0, codex: 1 }[p] ?? 2);
const at = (seat, rank) => ({ name: NAMES[seat % 30], rank: RANK[rank] ?? RANK.standard });
/** Who an agent is on the screen, from its id; a provider without an agent is its lead. */
function personOf(id, provider) {
  const a = S.agents.get(id); if (a?.person) return { name: a.person, rank: a.rank };
  const helper = id?.match(/-h(\d+)$/); if (helper) return at(22 + (helper[1] - 1) % 8, 'helper');
  if (id?.endsWith('-review')) return at(3 + memberSeat(provider), 'reviewer');
  for (const m of S.conv?.messages ?? []) { const i = id && m.plan ? m.plan.tasks.findIndex(t => t.agentId === id) : -1; if (i >= 0) return at(6 + i % 16, m.plan.tasks[i].tier); }
  return at(memberSeat(provider), 'lead');
}
/** "claude-sonnet-4-6" as "Sonnet 4.6". The CLI reports Claude's models by id only. */
const claudeName = id => {
  const m = id.match(/^claude-([a-z]+)-(\d+)(?:-(\d{1,2}))?(?![\d])/), old = !m && id.match(/^claude-(\d+)(?:-(\d{1,2}))?-([a-z]+)/);
  const [family, ...no] = m ? [m[1], m[2], m[3]] : old ? [old[3], old[1], old[2]] : [];
  return family ? family[0].toUpperCase() + family.slice(1) + ' ' + no.filter(Boolean).join('.') : null;
};
const mname = (p, id) => {
  const known = S.models[p]?.models.find(m => m.id === id);
  return known?.current && claudeName(known.current) || known?.label || claudeName(id) || id;
};
const tierModel = (p, tier) => S.settings.tierModel?.[p + ':' + tier] || S.models[p]?.tiers[tier];
const live = c => ['running', 'approval', 'question'].includes(c?.status);
const busy = () => live(S.conv);
const compact = new Intl.NumberFormat(uiLocale, { notation: 'compact', maximumFractionDigits: 1 });
const percent = new Intl.NumberFormat(uiLocale, { style: 'percent' });
const num = n => compact.format(n);
const tokens = u => `${num(u.input)} ${L("token okudu")}${u.cached ? ` (${L("{0} önbellekten", num(u.cached))})` : ''}, ${num(u.output)} ${L("token yazdı")}`;

async function api(method, url, body) {
  const r = await fetch(url, { method, headers: body ? { 'Content-Type': 'application/json' } : {}, body: body ? JSON.stringify(body) : undefined });
  const text = await r.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch { data = text; }
  if (!r.ok) throw Object.assign(new Error(data?.error ?? L("İşlem başarısız oldu (") + r.status + ')'), { need: data?.need });
  return data;
}
let toastTimer;
function toast(m) { $('toast').textContent = m; $('toast').hidden = false; clearTimeout(toastTimer); toastTimer = setTimeout(() => $('toast').hidden = true, 6000); }
/** Shows on a button what it is doing. It keeps its place and never gets smaller. Returns what puts it back. */
const showWork = (b, text) => {
  const old = b.innerHTML; b.style.minWidth = b.offsetWidth + 'px'; b.disabled = true; b.classList.add('works'); b.innerHTML = `<span class="spin"></span>${esc(text)}`;
  return () => { b.innerHTML = old; b.disabled = false; b.classList.remove('works'); b.style.minWidth = ''; };
};
const run = fn => async e => { try { await fn(e); } catch (x) { toast(x.message); } };
// A web address opens in the browser; a file of the project is opened by the app itself.
const PICTURE = /\.(png|jpe?g|gif|webp)$/i, FILM = /\.(mp4|webm)$/i, DOCUMENT = /\.(md|html?|csv|svg)(:\d+)*$/i, SHOWN = /\.(md|html?|csv|svg|txt|json|log|ya?ml|toml|xml|ini|cs|js|ts|py|ps1|sh|css)(:\d+)*$/i;
const unesc = s => s.replace(/&(amp|lt|gt|quot|#39);/g, (_, c) => ({ amp: '&', lt: '<', gt: '>', quot: '"', '#39': "'" })[c]);
const fileLink = (path, label) => `<a href="#" data-file="${path}" title="${path}">${label}</a>`;
const link = (all, text, angled, plain) => {
  const to = angled ?? plain;
  return /^https?:\/\//.test(to) ? `<a href="${to}" target="_blank" rel="noopener noreferrer">${text}</a>`
    : /^([A-Za-z]:[\\/]|[^:#&]+$)/.test(to) ? fileLink(to, text) : all;
};
// What agents write as code or as plain text is often a file: a full path, or in code also a path inside the project.
const codeHtml = c => /^([A-Za-z]:[\\/][^:*?|\n]+|[\w .()-]+([\\/][\w .()-]+)+\.\w{1,8}|[\w()-]+\.(png|jpe?g|gif|webp|mp4|webm))$/.test(c) ? fileLink(c, `<code>${c}</code>`) : `<code>${c}</code>`;
const barePaths = html => html.split(/(<a [^>]*>.*?<\/a>)/).map((p, i) => i % 2 ? p
  : p.replace(/(^|[\s(>])([A-Za-z]:\\[^:*?|\n<>]*?\.[A-Za-z0-9]{1,8})(?=$|[\s),;<]|\.(\s|$))/g, (_, before, path) => before + fileLink(path, path))).join('');
/** Pictures and films that a text names, shown under it; several pictures make an album. */
function gallery(paths) {
  const p = project();
  if (!p || !paths.length) return '';
  const url = path => `/api/projects/${p.id}/media?conv=${S.conv?.id ?? ''}&path=${encodeURIComponent(unesc(path))}`;
  return `<div class="gallery ${paths.length > 1 ? 'album' : ''}">${paths.slice(0, 24).map(path => FILM.test(path) ? `<video controls preload="metadata" src="${url(path)}" title="${path}"></video>`
    : `<button class="shot" data-picture="${url(path)}" title="${path}"><img alt="${path}" src="${url(path)}"></button>`).join('')}</div>`;
}
/** A card for each document a text names; it opens beside the chat. */
function documents(html) {
  const paths = [...new Set([...html.matchAll(/data-file="([^"]*)"/g)].map(m => m[1]).filter(p => DOCUMENT.test(p)))];
  return paths.length ? `<div class="docs">${paths.slice(0, 8).map(p => `<a href="#" class="att" data-file="${p}" title="${p}">${ic('file')}<span class="clip">${p.split(/[\\/]/).pop().replace(/(:\d+)+$/, '')}</span></a>`).join('')}</div>` : '';
}
/** The path inside the project, or null for a file elsewhere. */
function inProject(path) {
  const p = project(), full = path.replace(/(:\d+)+$/, '').replaceAll('\\', '/'), root = p.path.replaceAll('\\', '/').replace(/\/$/, '') + '/';
  return full.toLowerCase().startsWith(root.toLowerCase()) ? full.slice(root.length) : /^([A-Za-z]:|\/)|(^|\/)\.\.(\/|$)/.test(full) ? null : full.replace(/^\.\//, '');
}
// Markdown subset. Everything is escaped first, so agent output can never become markup.
function md(src) {
  const blocks = [];
  let s = esc(src).replace(/```[^\n]*\n([\s\S]*?)(?:```|$)/g, (_, c) => '\n\u0001' + (blocks.push(`<pre><code>${c.replace(/\n$/, '')}</code></pre>`) - 1) + '\u0001\n');
  const shown = new Set(), note = html => { for (const [, path] of html.matchAll(/data-file="([^"]*)"/g)) if (PICTURE.test(path) || FILM.test(path)) shown.add(path); return html; };
  const inline = t => note(t.split(/(`[^`]+`)/).map(p => p.startsWith('`') && p.length > 2 ? codeHtml(p.slice(1, -1))
    : barePaths(p.replace(/\*\*(.+?)\*\*/g, '<strong>$1</strong>').replace(/!?\[([^\]]*)\]\((?:&lt;(.+?)&gt;|([^\s)]+|[A-Za-z]:[\\/][^)]*))\)/g, link))).join(''));
  const out = [];
  let list = null, para = [];
  const flush = () => { if (para.length) out.push(`<p>${para.map(inline).join('<br>')}</p>`); para = []; if (list) out.push(`<${list.t}>${list.i.map(x => `<li>${inline(x)}</li>`).join('')}</${list.t}>`); list = null; };
  const lines = s.split('\n'), cells = l => l.trim().replace(/^\|/, '').replace(/(^|[^\\])\|$/, '$1').split(/(?<!\\)\|/).map(c => c.trim().replaceAll('\\|', '|'));
  for (let n = 0; n < lines.length; n++) {
    const line = lines[n], rule = lines[n + 1] ?? '';
    let m;
    if (line.includes('|') && rule.includes('|') && /^[\s|:-]*-[\s|:-]*$/.test(rule) && cells(line).length === cells(rule).length) {
      flush();
      const side = cells(rule).map(c => c.endsWith(':') ? c.startsWith(':') ? ' style="text-align:center"' : ' style="text-align:end"' : ''), row = (l, t) => { const c = cells(l); return `<tr>${side.map((a, i) => `<${t}${a}>${inline(c[i] ?? '')}</${t}>`).join('')}</tr>`; };
      let body = '';
      for (n++; lines[n + 1]?.includes('|'); n++) body += row(lines[n + 1], 'td');
      out.push(`<div class="table" tabindex="0"><table><thead>${row(line, 'th')}</thead><tbody>${body}</tbody></table></div>`);
    }
    else if (m = line.match(/^\u0001(\d+)\u0001$/)) { flush(); out.push(blocks[+m[1]]); }
    else if (m = line.match(/^#{1,6}\s+(.*)/)) { flush(); out.push(`<h4>${inline(m[1])}</h4>`); }
    else if (m = line.match(/^\s*(?:([-*])|\d+[.)])\s+(.*)/)) { const t = m[1] ? 'ul' : 'ol'; if (para.length || (list && list.t !== t)) flush(); (list ??= { t, i: [] }).i.push(m[2]); }
    else if (!line.trim()) flush();
    else { if (list) flush(); para.push(line); }
  }
  flush();
  return `<div class="md">${out.join('')}${gallery([...shown])}${documents(out.join(''))}</div>`;
}

// ---- limits ----
const left = w => w.resetsAt && Date.parse(w.resetsAt) <= Date.now() ? 100 : Math.max(0, Math.round(100 - w.usedPercent));
function until(iso) {
  if (!iso) return L("Sıfırlanma zamanı bilinmiyor");
  const m = Math.ceil((Date.parse(iso) - Date.now()) / 6e4);
  if (m <= 0) return L("Sıfırlandı");
  const d = Math.floor(m / 1440), h = Math.floor(m % 1440 / 60);
  const span = d ? `${d} ${L("gün")}${h ? ` ${h} ${L("sa")}` : ''}` : h ? `${h} ${L("sa")}${m % 60 ? ` ${m % 60} ${L("dk")}` : ''}` : `${m} ${L("dk")}`;

  return L("{0} sonra sıfırlanır", span);
}
const quotaLine = w => `${limitName(w)} · ${L("{0} kaldı", percent.format(left(w) / 100))} · ${until(w.resetsAt)}`;
function wname(w) {
  if (['daily', 'one_day', 'day'].includes(w.id)) return L("Günlük");
  if (w.id === 'five_hour') return L("5 saatlik");
  if (w.id === 'seven_day') return L("Haftalık");
  return w.label;
}
function quota(a) {
  const q = a.quota, ws = q?.windows ?? [], blocked = q?.blockedUntil && Date.parse(q.blockedUntil) > Date.now();
  const main = ws.filter(w => !w.scoped), tight = main.length ? Math.min(...main.map(left)) : null;
  return { ws, blocked, tight: blocked ? 0 : tight, until: q?.blockedUntil };
}
/** One ring for both limits: the upper half is what is left of the 5-hour limit, the lower half of the weekly one. */
function ringHtml(a) {
  const q = quota(a), find = id => q.ws.find(w => w.id === id), five = find('five_hour'), week = find('seven_day'), rest = q.ws.find(w => !w.scoped && w !== five && w !== week);
  if (q.tight == null) return '';
  const half = (w, d) => { const n = w ? left(w) : 0; return `<path class="track" d="${d}"/>${n > 0 ? `<path class="${n < 15 || q.blocked ? 'low' : ''}" d="${d}" pathLength="100" stroke-dasharray="${n} 200"/>` : ''}`; };
  return `<svg class="limits ${q.tight <= 0 ? 'none' : ''}" viewBox="0 0 20 20" aria-hidden="true">${half(five ?? (week ? null : rest), 'M2.600 8.300A7.600 7.600 0 0 1 17.400 8.300')}${half(week ?? (five ? rest : null), 'M2.600 11.700A7.600 7.600 0 0 0 17.400 11.700')}</svg>`;
}
const limitName = w => w.id === 'five_hour' ? L("5 saatlik limit") : w.id === 'seven_day' ? L("Haftalık limit") : wname(w);
const limitLine = w => `${limitName(w)} · ${L("{0} kaldı", percent.format(left(w) / 100))}`;
// Entries that hold the same account, best first: that one stays when they are merged.
const copies = a => a.key ? S.accounts.filter(x => x.provider === a.provider && x.key === a.key && x.status !== 'login').sort((x, y) => (y.status === 'ready') - (x.status === 'ready') || y.active - x.active) : [a];
const accountNote = a => a.error || (copies(a).length > 1 ? L("Bu hesap listede birden fazla kez var.") : '');
const accountTip = a => {
  const q = quota(a);
  if (a.status !== 'ready') return a.error ?? '';
  return [a.email, a.active ? '' : L("Çalışmalarda kullanılmıyor. Değiştirmek için tıklayın."), ...q.ws.map(limitLine), q.blocked ? (L("Kota dolu,") + " ") + until(q.until) : '', q.ws.length ? '' : L("Kalan kota bilinmiyor")].filter(Boolean).join('\n');
};

// ---- menu and tooltip ----
const menu = $('menu');
let pressed = null; // The button whose menu was open when the mouse went down on it.
addEventListener('pointerdown', e => { pressed = menuFor?.anchor.contains(e.target) ? menuFor.anchor : null; }, true);
addEventListener('keydown', () => { pressed = null; }, true);
let menuFor = null, menuAt = null; // Where a right click asked for it.
function openMenu(anchor, build, side) {
  // The press already closed the menu of this button; the click must not open it again.
  if (pressed === anchor && !menuAt) { pressed = null; return; }
  const at = menuAt, draw = () => {
    const parts = build();
    menu.innerHTML = parts.map((i, n) => typeof i === 'string' ? i : `<button class="mi ${i.danger ? 'danger' : ''}" role="menuitem" data-n="${n}" ${i.off ? 'disabled' : ''}>${i.icon ? ic(i.icon) : i.mark ? mark(i.mark) : '<span></span>'}<span class="clip">${esc(i.label)}</span>${i.on ? ic('check') : ''}${i.sub ? `<span class="sub">${esc(i.sub)}</span>` : ''}</button>`).join('');
    menu.onclick = run(async e => { const b = e.target.closest('.mi'); if (!b) return; menu.hidePopover(); await parts[+b.dataset.n].act(); });
  };
  if (menu.matches(':popover-open')) menu.hidePopover();
  // What is outside of an open dialog cannot be clicked.
  const home = dlg.open ? dlg : document.body; if (menu.parentElement !== home) home.append(menu);
  const place = () => {
    const rtl = document.documentElement.dir === 'rtl', a = at ? { left: at.x, right: at.x, top: at.y + 6, bottom: at.y - 4 } : anchor.getBoundingClientRect(), m = menu.getBoundingClientRect();
    const x = (side === 'end' && !at) !== rtl ? a.right - m.width : a.left, y = side === 'up' && !at || a.bottom + 6 + m.height > innerHeight ? a.top - m.height - 6 : a.bottom + 4;
    menu.style.left = Math.max(8, Math.min(innerWidth - m.width - 8, x)) + 'px'; menu.style.top = Math.max(8, Math.min(innerHeight - m.height - 8, y)) + 'px';
  };
  hideTip(); draw(); menu.showPopover(); menuFor = { anchor, draw, place };
  if (at) anchor.classList.add('held'); else anchor.setAttribute('aria-expanded', 'true');
  place();
  (at ? menu : menu.querySelector('.mi:not(:disabled)') ?? menu).focus({ focusVisible: false });
}
menu.addEventListener('toggle', e => { if (e.newState === 'closed') { menuFor?.anchor.classList.remove('held'); if (menuFor?.anchor.hasAttribute('aria-expanded')) menuFor.anchor.setAttribute('aria-expanded', 'false'); menuFor = null; } });
menu.addEventListener('keydown', e => {
  if (!['ArrowDown', 'ArrowUp'].includes(e.key)) return;
  e.preventDefault(); const all = [...menu.querySelectorAll('.mi:not(:disabled)')], i = all.indexOf(document.activeElement);
  all[(i < 0 && e.key === 'ArrowUp' ? all.length - 1 : i + (e.key === 'ArrowDown' ? 1 : -1) + all.length) % all.length]?.focus();
});
const tip = $('tip');
let tipTimer;
function hideTip() { clearTimeout(tipTimer); tip.hidden = true; }
function showTip(t) {
  // An open menu or dialog is in the browser's top layer, so the tip has to be inside it to be seen.
  (t.closest('dialog, #menu') ?? document.body).append(tip);
  tip.textContent = t.dataset.tip; tip.hidden = !t.dataset.tip;
  const a = t.getBoundingClientRect(), b = tip.getBoundingClientRect(), rtl = document.documentElement.dir === 'rtl';
  const fits = [a.left > b.width + 12, a.right + b.width + 12 < innerWidth], onLeft = rtl ? fits[0] : !fits[1], beside = t.dataset.side === 'right' && (fits[0] || fits[1]);
  const x = beside ? (onLeft ? a.left - b.width - 8 : a.right + 8) : Math.max(8, Math.min(innerWidth - b.width - 8, a.left + (a.width - b.width) / 2)), y = beside ? Math.max(8, Math.min(innerHeight - b.height - 8, a.top + (a.height - b.height) / 2)) : a.bottom + b.height + 8 > innerHeight ? a.top - b.height - 6 : a.bottom + 6;
  tip.style.left = x + 'px'; tip.style.top = y + 'px';
}
// A redraw under a mouse that rests where it clicked is no new visit, so no tip follows a click.
let clicked = null;
document.addEventListener('mouseover', e => { const t = e.target.closest?.('[data-tip]'); hideTip(); if (clicked && Math.hypot(e.clientX - clicked.x, e.clientY - clicked.y) < 4) return; clicked = null; if (t) tipTimer = setTimeout(() => t.isConnected && showTip(t), t.dataset.side ? 120 : 400); });
document.addEventListener('focusin', e => { if (e.target.matches?.('[data-tip]:focus-visible')) showTip(e.target); else hideTip(); });
document.addEventListener('mousedown', e => { clicked = { x: e.clientX, y: e.clientY }; hideTip(); }, true); document.addEventListener('scroll', hideTip, true);

// ---- sidebar ----
function drawAccounts() {
  $('accountList').innerHTML = S.accounts.map(a => {
    const q = quota(a), n = q.tight;
    const end = a.status === 'login' ? '<span class="spin"></span>' : a.status === 'signed_out' || a.status === 'error' ? `<span class="n warnt">${L("Giriş gerekli")}</span>` : a.status === 'new' ? '<span class="spin"></span>' : !a.active ? `<span class="n">${copies(a).length > 1 ? L("Kopya") : L("Kapalı")}</span>` : n == null ? '' : ringHtml(a);
    return `<button class="nav acc ${a.active ? '' : 'off'}" data-id="${a.id}" data-side="right" data-tip="${esc(accountTip(a))}" aria-haspopup="menu">${mark(a.provider)}<span class="grow">${esc(a.label)}</span>${end}</button>`;
  }).join('');
  if (menuFor?.anchor.dataset.id) { menuFor.draw(); menuFor.anchor = document.querySelector(`.acc[data-id="${menuFor.anchor.dataset.id}"]`) ?? menuFor.anchor; }
  drawLogin(); drawOfficeQuota();
}
function accountMenu(id, anchor) {
  openMenu(anchor, () => {
    const a = S.accounts.find(x => x.id === id);
    if (!a) return [];
    const q = quota(a), others = S.accounts.some(x => x !== a && x.provider === a.provider), same = copies(a);
    const workspace = a.workspaceName && S.accounts.some(x => x.provider === a.provider && x.email === a.email && x.key !== a.key) ? a.workspaceName : '';
    return [`<div class="mh">${esc([pname(a.provider) + (a.plan ? ' ' + a.plan[0].toUpperCase() + a.plan.slice(1) : ''), a.email, workspace].filter(Boolean).join('\n')).replaceAll('\n', '<br>')}</div>`,
      ...(a.status === 'ready' ? q.ws.map(w => `<div class="q" tabindex="0"><span>${esc(quotaLine(w))}</span></div>`) : []),
      a.status === 'ready' && !q.ws.length ? `<div class="mh">${L("Kalan kota bilinmiyor")}</div>` : '', q.blocked ? `<div class="mh warnt">${L("Kota dolu,")} ${esc(until(q.until))}</div>` : '', accountNote(a) ? `<div class="mh warnt">${esc(accountNote(a))}</div>` : '', '<hr>',
      ...(same.length > 1 && same[0].status === 'ready' ? [{ icon: 'check', label: L("Kopyaları birleştir"), act: () => confirmDialog(L("Kopyalar birleştirilsin mi?"), L("{0} kalır, diğer kopyalar listeden çıkar. Sohbetleriniz ve ayarlarınız değişmez.", same[0].label), L("Birleştir"), () => api('POST', `/api/accounts/${id}/merge`)) }] : []),
      ...(a.status === 'ready' ? [{ icon: 'team', label: L("Çalışmalarda kullan"), on: a.active, sub: !a.active && others ? L("Aynı araçtan tek hesap etkin olur") : '', act: () => api('PATCH', '/api/accounts/' + id, { active: !a.active }) }] : []),
      { icon: 'pen', label: L("Yeniden adlandır"), act: () => renameAccount(a) },
      ...(a.status === 'login' ? [{ icon: 'login', label: L("Giriş penceresini göster"), act: () => loginDialog(id) }] : [{ icon: 'login', label: a.status === 'ready' ? L("Yeniden giriş yap") : L("Giriş yap"), act: () => startLogin(id) }]),
      { icon: 'trash', label: L("Kaldır"), danger: true, act: () => confirmDialog(L("{0} kaldırılsın mı?", a.label), a.home ? L("Bu hesabın uygulamadaki oturumu kapatılır.") : L("Yalnızca bu listeden çıkar. Bilgisayardaki oturumunuz açık kalır."), L("Kaldır"), () => api('DELETE', '/api/accounts/' + id)) }].filter(Boolean);
  }, 'up');
  api('POST', `/api/accounts/${id}/refresh`).catch(() => { });
}
function drawProjects() {
  $('projectList').innerHTML = S.projects.map(p => {
    const cs = S.conversations.filter(c => c.projectId === p.id).sort((a, b) => b.updatedAt.localeCompare(a.updatedAt));
    return `<div class="item proj" data-project="${p.id}"><button data-act="new" data-side="right" data-tip="${esc(p.path)}">${ic('folder')}<span class="clip">${esc(p.name)}</span></button><button class="icon" data-act="pmenu" aria-label="${esc(p.name)} ${L("menüsü")}" aria-haspopup="menu">${ic('dots')}</button></div>` +
      cs.map(c => `<div class="item conv ${S.conv?.id === c.id ? 'on' : ''}" data-conv="${c.id}"><button data-act="open"><span class="clip">${esc(c.title)}</span>${live(c) ? `<span class="dot ${c.status === 'running' ? '' : 'wait'}"></span>` : unseen.has(c.id) ? `<span class="dot new" role="img" aria-label="${L("Yeni sonuç var")}"></span>` : ''}</button>${live(c) ? '' : `<button class="icon" data-act="rmconv" data-tip="${L("Sohbeti sil")}" aria-label="${L("Sohbeti sil")}">${ic('trash')}</button>`}</div>`).join('');
  }).join('') + remoteHtml() || `<p class="small dim" style="padding:0 8px;margin:4px 0">${L("Bir klasör ekleyin.")}</p>`;
}

// ---- conversation ----
const project = () => S.projects.find(p => p.id === (S.conv?.projectId ?? S.projectId));
const workOf = p => ({ title: p.title, total: p.tasks.filter(t => t.status !== 'skipped').length, done: p.tasks.filter(t => t.status === 'done').length });
const plan = () => S.conv?.messages.findLast(m => m.plan);
const logBtn = (id, name) => id ? `<button class="icon" data-act="log" data-agent="${esc(id)}" data-name="${esc(name)}" data-tip="${L("Adımları göster")}" aria-label="${esc(name)}: ${L("adımları göster")}">${ic('list')}</button>` : '';
const isOpen = (key, auto) => S.toggled.get(key) ?? auto;
const supportedEfforts = (id, model) => {
  const catalog = S.models[id]?.models ?? [];
  const selected = catalog.find(m => m.id === model);
  if (selected) return [...selected.efforts];
  const levels = new Set(catalog.flatMap(m => m.efforts ?? []));
  return levels.size ? [...levels] : ['low', 'medium', 'high'];
};
const effortNames = { low: 'Low', medium: 'Medium', high: 'High', xhigh: 'XHigh', max: 'Max', ultra: 'Ultra' };
const effortLabel = e => effortNames[e] ?? e;
/** Earlier versions left the effort to the provider and stored "default". Then its own default for the model was in use. */
const usedEffort = m => m.effort === 'default' ? S.models[m.provider]?.models.find(x => x.id === m.model)?.defaultEffort ?? '' : m.effort;
const modelInfo = m => [m.model && mname(m.provider, m.model), effortLabel(usedEffort(m))].filter(Boolean).join(' · ');
/** The account that works, such as "Claude 1". What does not say follows the account in use. */
const accountOf = m => m.account || S.accounts.find(a => a.active && a.provider === m.provider)?.label || pname(m.provider);
const fastTag = m => m.fast ? '<span class="fast">Fast</span>' : '';
const runsOn = m => [accountOf(m), modelInfo(m), m.fast && 'Fast'].filter(Boolean).join(' · ');
/** Who does a task and how. Before it starts, this is what the settings and the plan say. */
const taskRun = t => {
  const provider = t.provider ?? t.expectedProvider, a = S.agents.get(t.agentId), waits = ['pending', 'waiting'].includes(t.status), own = provider === 'claude' && t.chosenByUser;
  const fast = waits ? !!S.settings.fast && !own : !!t.usedFast, effort = effortOf(t), slower = { max: 'xhigh', xhigh: 'high', high: 'medium' };
  return { provider, account: waits ? null : t.assignedTo, model: modelOf(t), effort: a?.effort ?? (waits && fast && provider === 'claude' ? slower[effort] ?? 'low' : effort), fast };
};
const taskOf = id => { for (const m of S.conv?.messages ?? []) { const i = id && m.plan ? m.plan.tasks.findIndex(t => t.agentId === id) : -1; if (i >= 0) return i + 1; } return 0; };
const byLine = (m, note, title) => {
  const name = m.provider ? (m.author ? m.account || pname(m.provider) : accountOf(m)) : m.name, no = taskOf(m.agentId);
  return `<div class="by">${mark(m.provider)}<b>${esc(name)}</b><span class="modelInfo clip">${esc(modelInfo(m))}</span>${fastTag(m)}${no ? `<span class="no">${L("Görev {0}", no)}</span>` : ''}${note ? `<span class="dim">${note}</span>` : ''}${logBtn(m.agentId, name)}</div>${title ? `<div class="about">${esc(title)}</div>` : ''}`;
};
const stateIcon = s => `<span class="s" data-s="${esc(s)}" data-tip="${TASK[s] ?? esc(s)}" role="img" aria-label="${TASK[s] ?? esc(s)}">${s === 'running' ? '<span class="spin"></span>' : ic({ done: 'check', failed: 'x', asking: 'ask', waiting: 'clock', skipped: 'dash' }[s] ?? 'circle')}</span>`;

function planHtml(m) {
  const p = m.plan, wait = S.conv.status === 'approval' && plan() === m && !p.approved;
  return `<div class="plan">${byLine(m, L("planı hazırladı"))}<h3>${esc(p.title)}</h3>${md(p.summary)}${p.decision ? `<p class="why">${esc(p.decision)}</p>` : ''}
    <div class="tasks">${p.tasks.map((t, i) => taskHtml(t, wait, i + 1)).join('')}</div>
    ${wait ? `<div class="acts"><button class="btn main" data-act="approve">${L("Başlat")}</button><button class="btn" data-act="reject">${L("Vazgeç")}</button><span class="small dim">${L("Değişiklik için aşağıya yazın.")}</span></div>` : ''}</div>`;
}
function pickHtml(t) {
  const opt = (v, label, on) => `<option value="${esc(v)}" ${on ? 'selected' : ''}>${esc(label)}</option>`, pinned = t.preferredProvider !== 'any' && t.pinned ? t.preferredProvider : null, p = pinned ?? t.expectedProvider;
  const on = S.accounts.filter(a => a.active && a.status === 'ready').map(a => a.provider), known = S.models[p]?.models ?? [];
  const levels = supportedEfforts(p, t.model || t.usedModel).filter(e => ['low', 'medium', 'high', 'xhigh', 'max'].includes(e));
  if (!levels.includes(effortOf(t))) levels.push(effortOf(t));
  return `<div class="pick" data-task="${esc(t.id)}"><select data-k="provider" aria-label="${L("Ajan")}">${opt('any', t.expectedProvider && !pinned ? pname(t.expectedProvider) + (" " + L("(otomatik)")) : L("Otomatik"), !pinned)}${[...new Set(on)].map(x => opt(x, pname(x), x === pinned)).join('')}</select>
    <select data-k="model" aria-label="${L("Model")}">${Object.entries(TIER).map(([k, l]) => opt('tier:' + k, p && tierModel(p, k) ? `${mname(p, tierModel(p, k))}, ${l.toLocaleLowerCase(uiLocale)}` : l, !t.model && t.tier === k)).join('')}${pinned && known.length ? `<optgroup label="${L("Tüm modeller")}">${known.map(m => opt('model:' + m.id, mname(p, m.id), t.model === m.id)).join('')}</optgroup>` : ''}</select>
    <select data-k="effort" aria-label="${L("Efor")}">${levels.map(e => opt(e, effortLabel(e), e === effortOf(t))).join('')}</select></div>`;
}
// Until a task starts, its model and effort follow the settings, unless the user chose them in the plan.
const effortOf = t => t.usedEffort || !t.chosenByUser && S.settings.taskEffort?.[t.provider ?? t.expectedProvider] || t.effort;
const modelOf = t => { const p = t.provider ?? t.expectedProvider; return ['pending', 'waiting'].includes(t.status) && !t.chosenByUser && p && tierModel(p, t.tier) || t.usedModel; };
function taskHtml(t, edit, no) {
  const by = t.provider ?? t.expectedProvider, line = (label, v) => v ? `<p><strong>${label}</strong> ${esc(v)}</p>` : '';
  const meta = t.status === 'skipped' ? TASK.skipped : by ? runsOn(taskRun(t)) : effortLabel(effortOf(t));
  return `<div class="task">${stateIcon(t.status)}<div><details data-key="${esc('t' + t.id)}" ${isOpen('t' + t.id) ? 'open' : ''}><summary><b><span class="no">${L("Görev {0}", no)}</span> ${esc(t.title)}</b>${edit ? '' : `<div class="meta">${esc(meta)}</div>`}</summary>
    <div class="body"><p>${esc(t.result || t.instructions)}</p>${t.result ? line(L("Talimat:"), t.instructions) : ''}${t.warning ? `<p class="warnt">${esc(t.warning)}</p>` : ''}${line(L("Model ve efor:"), t.why)}${line(L("Ajan:"), t.assignReason)}${line(L("Sonradan gelen:"), (t.notes ?? []).join(' '))}
    ${line(L("Dosyalar:"), t.files.join(', '))}${line(L("Önce:"), t.dependsOn.map(d => plan()?.plan.tasks.find(x => x.id === d)?.title ?? d).join(', '))}${t.usage ? line(L("Kullanım:"), tokens(t.usage)) : ''}</div></details>${['running', 'asking', 'failed'].includes(t.status) ? stepsHtml(t) : t.steps?.length ? `<details class="over" data-key="${esc('s' + t.id)}" ${isOpen('s' + t.id) ? 'open' : ''}><summary>${ic('chev')}${L("Adımlar")} · ${t.steps.filter(s => s.status === 'done').length}/${t.steps.length}</summary>${stepsHtml(t)}</details>` : ''}${edit ? pickHtml(t) : ''}</div>${logBtn(t.agentId, t.title)}</div>`;
}
/** The steps an agent keeps for its task: done, running and still to come. */
const stepsHtml = t => t.steps?.length ? `<ul class="steps">${t.steps.map(s => { const now = s.status === 'doing' && t.status === 'running'; return `<li data-s="${s.status}">${s.status === 'done' ? ic('check') : now ? '<span class="spin"></span>' : ic('circle')}<span>${esc(s.text)}</span></li>`; }).join('')}</ul>` : '';
const stepOf = t => t?.steps?.find(s => s.status === 'doing')?.text ?? '';
const picked = new Map(); // Ticked options of open questions; the chat is redrawn while the user thinks.
/** A question of an unfinished task stays open after the run stopped; its answer goes on with the work. */
const waits = m => m.question.state === 'closed' && !m.question.choices && !busy() && !!m.agentId && !!S.conv.messages.findLast(x => x.plan?.approved)?.plan.tasks.some(t => !['done', 'skipped'].includes(t.status) && t.agentId === m.agentId);
function questionHtml(m) {
  const q = m.question, open = q.state === 'open' || waits(m);
  if (q.choices) return `<div class="ask" data-msg="${m.id}">${byLine(m, open ? L("soruyor") : L("sordu"), q.taskTitle)}${md(m.text)}
    ${open ? `<div class="acts">${q.choices.map((c, i) => `<button class="btn ${i ? '' : 'main'}" data-act="choose" data-id="${esc(c.id)}">${esc(c.label)}</button>`).join('')}</div>`
      : `<p class="why">${q.state === 'answered' ? (L("Yanıtınız:") + " ") + esc(q.choices.find(c => c.id === q.answer)?.label ?? q.answer) : q.state === 'skipped' ? L("Yanıt gelmediği için bu adım atlandı.") : L("Çalışma durduğu için yanıtlanmadı.")}</p>`}</div>`;
  return `<div class="ask" data-msg="${m.id}">${byLine(m, open ? L("soruyor") : L("sordu"), q.taskTitle)}${md(m.text)}
    ${open && q.options ? `<div class="options">${q.options.map((o, i) => { const text = `<span dir="auto">${esc(o.label)}${o.recommended ? `<em>(${L("Önerilen")})</em>` : ''}${o.description ? `<small>${esc(o.description)}</small>` : ''}</span>`; return q.multiple ? `<label class="option"><input type="checkbox" data-i="${i}" ${picked.get(m.id)?.has(i) ? 'checked' : ''}>${text}</label>` : `<button class="option" data-act="option" data-i="${i}"><i>${i + 1}</i>${text}</button>`; }).join('')}</div>` : ''}
    ${open ? `<div class="in"><textarea dir="auto" rows="1" data-draft="${m.id}" aria-label="${L("Yanıtınız")}" placeholder="${q.multiple ? L("Eklemek istediğinizi yazın") : q.options ? L("Ya da kendi yanıtınızı yazın") : L("Yanıtınız")}"></textarea><button class="btn main" data-act="answer">${L("Yanıtla")}</button></div><div class="acts" style="margin-top:8px"><button class="textlink" data-act="decide">${L("Kararı ajana bırak")}</button></div>`
      : `<p class="why">${q.state === 'answered' ? (q.answer ? (L("Yanıtınız:") + " ") + esc(q.answer.split('\n').join(', ')) : L("Kararı ajana bıraktınız.")) : L("Çalışma durduğu için yanıtlanmadı.")}</p>`}</div>`;
}
function changesHtml(m) {
  const fs = m.changes.files, undone = fs.filter(f => f.undone).length, sum = k => fs.reduce((n, f) => n + (f[k] ?? 0), 0), off = busy() ? 'disabled' : '';
  const d = (a, r) => `${a ? `<span class="add">+${a}</span> ` : ''}${r ? `<span class="del">−${r}</span>` : ''}`;
  return `<div class="changes" data-msg="${m.id}"><div class="head"><b>${fs.length === 1 ? L("1 dosya değişti") : fs.length + " " + L("dosya değişti")}</b><span class="d small">${d(sum('added'), sum('removed'))}</span><span class="grow"></span>${undone < fs.length ? `<button class="quiet" data-act="undo" ${off}>${ic('undo')}${L("Geri al")}</button>` : ''}${undone ? `<button class="quiet" data-act="redo" ${off}>${ic('redo')}${L("Yeniden uygula")}</button>` : ''}</div>
    ${fs.map((f, i) => `<div class="file ${f.undone ? 'undone' : ''}" data-i="${i}"><button class="name clip" dir="ltr" data-act="diff">${esc(f.path)}</button><span class="small dim">${f.undone ? L("geri alındı") : { A: L("yeni"), D: L("silindi") }[f.status] ?? ''}</span><span class="d">${d(f.added, f.removed)}</span><button class="icon" data-act="${f.undone ? 'redo' : 'undo'}" data-tip="${f.undone ? L("Yeniden uygula") : L("Bu dosyayı geri al")}" aria-label="${esc(f.path)}: ${f.undone ? L("yeniden uygula") : L("geri al")}" ${off}>${ic(f.undone ? 'redo' : 'undo')}</button></div>`).join('')}</div>`;
}
function debateHtml(ms, planned) {
  const key = 'd' + ms[0].id, who = [...new Set(ms.map(m => m.provider))], rounds = Math.max(0, ...ms.map(m => parseInt(m.tags[0]) || 0)), last = ms.filter(m => /^\d/.test(m.tags[0] ?? '')).slice(-who.length);
  const names = who.map(pname).join(" " + L("ve") + " "), done = rounds && last.length && last.every(m => m.tags.includes(L("Uzlaştı")));
  const text = who.length < 2 ? `${names} ${L("yaklaşımını yazdı")}` : !rounds ? `${names} ${L("yaklaşımlarını yazdı")}` : `${names} ${rounds === 1 ? L("bir tur tartıştı") : L("{0} tur tartıştı", rounds)}${done ? (" " + L("ve uzlaştı")) : ''}`;
  return `<details class="debate" data-key="${key}" ${isOpen(key, !planned) ? 'open' : ''}><summary>${ic('chev')}${who.map(mark).join('')}<span>${esc(text)}</span></summary><div class="in">${ms.map(msgHtml).join('')}</div></details>`;
}
const NOTE = { [L("Uzlaştı")]: L("uzlaştı"), [L("İtirazı var")]: L("itiraz etti"), [L("Düzeltme gerekiyor")]: L("düzeltme istedi"), [L("Açık sorunlar var")]: L("açık sorunlar var"), [L("Plan denetimi")]: L("planı denetledi") };
// A question to one member runs beside the work; the server gives up on it after ten minutes.
const awaited = m => !!m.target && m.author === 'user' && Date.now() - Date.parse(m.at) < 63e4 && !S.conv.messages.some(x => x.replyTo === m.id);
/** The web addresses of what the user wrote, as links. */
const linked = html => html.replace(/https?:\/\/[^\s<]+[^\s<.,;:!?)\]'"]/g, u => /&(quot|#39|lt|gt);/.test(u) ? u : `<a href="${u}" target="_blank" rel="noopener noreferrer">${u}</a>`);
const msgHtml = m => messageHtml(m).replace('<div', () => `<div data-m="${esc(m.id)}"`);
function messageHtml(m) {
  if (m.author === 'user') return `<div class="user">${m.target ? `<span class="to">${mark(m.provider)}${esc(L("Yalnızca {0}", m.name))}</span>` : ''}${filesHtml(m)}${m.text ? `<div>${linked(esc(m.text))}</div>` : ''}${awaited(m) ? `<span class="to"><span class="spin"></span>${esc(L("{0} yanıtlıyor", m.name))}</span>` : ''}</div>`;
  if (m.plan) return planHtml(m);
  if (m.question) return questionHtml(m);
  if (m.kind === 'report') return `<div class="msg">${byLine(m, esc(m.tags.join(', ')), S.conv.messages.flatMap(x => x.plan?.tasks ?? []).find(t => t.agentId === m.agentId)?.title)}${md(m.text)}</div>`;
  if (m.kind === 'notice') return `<div class="notice">${md(m.text)}</div>`;
  if (m.kind === 'error') return `<div class="error">${md(m.text)}</div>`;
  const us = Object.entries(m.usage ?? {}), sum = us.reduce((n, [, u]) => n + u.input + u.output, 0);
  return `<div class="msg ${m.target ? 'private' : ''}">${byLine(m, esc([...(m.target ? [L("Yalnızca size")] : []), ...m.tags.map(t => NOTE[t] ?? t)].join(', ')))}${md(m.text)}${filesHtml(m)}${sum ? `<span class="usage" tabindex="0" data-tip="${esc(us.map(([p, u]) => pname(p) + ': ' + tokens(u)).join('\n'))}">${num(sum)} ${L("token kullanıldı")}</span>` : ''}</div>`;
}
function drawLog(stick) {
  const log = $('log'), box = $('msgs');
  stick ??= log.scrollHeight - log.scrollTop - log.clientHeight < 120;
  const drafts = [...box.querySelectorAll('[data-draft]')].map(x => ({ k: x.dataset.draft, v: x.value, f: x === document.activeElement, s: x.selectionStart }));
  if (!S.conv) { S.drawn = null; box.innerHTML = ''; return drawHello(); }
  // What changed has a tab of its own.
  const ms = S.conv.messages.filter(m => m.kind !== 'changes'), parts = [], talk = m => ['proposal', 'critique'].includes(m.kind);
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
  $('hello').innerHTML = !acc ? `<h2>${L("Önce bir hesap bağlayın")}</h2><p>${L("Giriş, aracın kendi sayfasında tarayıcınızda yapılır.")}</p><div class="choices">${S.providers.map(providerChoice).join('')}</div>`
    : !p ? `<h2>${L("Bir proje klasörü seçin")}</h2><p>${L("Ajanlar yalnızca bu klasörde çalışır.")}</p><div class="acts" style="justify-content:center"><button class="btn main" data-act="folder">${L("Klasör seç")}</button></div>`
      : `<h2>${L("Ne yapalım?")}</h2>`;
  document.body.classList.toggle('setup', !acc || !p);
}
function drawTop() {
  const p = project(), st = S.conv?.status, on = busy();
  $('officeBtn').hidden = !S.hasOffice;
  $('officeBtn').innerHTML = ic('office') + (S.office ? L("Sohbet") : L("Ofis"));
  drawEffort();
  document.body.classList.toggle('fresh', !S.conv); if (S.conv) document.body.classList.remove('setup');
  $('title').textContent = S.conv?.title ?? '';
  $('stop').hidden = !on || st === 'approval'; $('resume').hidden = st !== 'interrupted'; $('folder').hidden = !p;
  $('folder').innerHTML = ic('folder') + `<span class="clip">${esc(p?.name)}</span>`; $('folder').dataset.tip = p?.path ?? '';
  const to = askTo();
  if (S.mode.startsWith('ask:') && !to) S.mode = 'team';
  $('mode').hidden = on && !onTeam().length;
  $('mode').innerHTML = to ? mark(to) + esc(L("Yalnızca {0}", pname(to))) + ic('down') : ic(S.mode === 'team' || on ? 'team' : 'bolt') + MODE[on ? 'team' : S.mode][0] + ic('down');
  drawFast();
  $('send').disabled = !canSend();
  const activeRun = S.conversations.find(c => c.id === S.conv?.id)?.run;
  const r = S.runs.get(activeRun), asks = S.conv?.messages.filter(m => m.question?.state === 'open').length ?? 0;
  const act = working(activeRun);
  $('live').hidden = !on || st === 'approval' || (st === 'question' && !act.length);
  if (!$('live').hidden) { put2($('live'), act.length ? act.map(nowHtml).join('') : `<div class="now"><span class="spin"></span><span class="clip">${esc(r?.text ?? L("Çalışıyor"))}</span></div>`); tick(); }
  $('input').placeholder = to ? L("{0} için sorunuzu yazın", pname(to)) : on && asks === 1 && !plan()?.plan.approved ? L("Ajanın sorusunu yanıtlayın") : st === 'approval' ? L("Planda ne değişsin?") : on ? L("Çalışan ekibe mesaj yazın") : S.conv ? L("Yanıtlayın ya da yeni bir iş verin") : L("Ne yapılmasını istediğinizi yazın");
  drawSync();
  drawPanel();
}
const WORKING = ['thinking', 'debating', 'coding', 'reviewing'];
/** The agents of a run that do something now, each followed by the helpers it called. */
function working(run) {
  const all = [...S.agents.values()].filter(a => a.runId === run && WORKING.includes(a.state)), of = id => all.filter(a => a.parent === id).flatMap(a => [a, ...of(a.agentId)]);
  return all.filter(a => !a.parent || !all.some(x => x.agentId === a.parent)).flatMap(a => [a, ...of(a.agentId)]);
}
const ACT = { web: 'search', find: 'search', page: 'book', read: 'file', run: 'terminal', edit: 'pen', image: 'star', skill: 'star', tool: 'plug', step: 'plug', plan: 'list', wait: 'clock', sleep: 'clock', team: 'team', compact: 'narrow', retry: 'refresh' };
const doing = a => { const verb = a.verb || (a.act ? '' : a.text), on = a.on || ''; return (ACT[a.act] ? ic(ACT[a.act]) : '') + `<span class="clip"><b>${esc(verb)}</b>${verb && on ? ' ' : ''}${esc(on)}</span>`; };
const taskNo = id => id ? (plan()?.plan.tasks.findIndex(t => t.id === id) ?? -1) + 1 : 0;
const nowHtml = a => `<button class="now ${a.parent ? 'sub' : ''}" data-act="log" data-agent="${esc(a.agentId)}" data-name="${esc(a.name)}" data-tip="${esc([a.role === 'worker' || a.role === 'helper' ? a.name : '', L("Adımları göster")].filter(Boolean).join('\n'))}"><span class="spin" data-p="${esc(a.provider)}"></span><span class="who clip">${mark(a.provider)}<strong>${esc(accountOf(a))}</strong><span class="modelInfo clip">${esc(modelInfo(a))}</span>${fastTag(a)}${taskNo(a.taskId) ? `<span class="no">${L("Görev {0}", taskNo(a.taskId))}</span>` : a.role === 'helper' ? `<span class="no">${L("Yardımcı")}</span>` : ''}</span><span class="doing">${doing(a)}<time aria-hidden="true" data-since="${esc(a.since)}" data-now="${esc(a.act)}"></time></span>${step(a)}</button>`;
/** The step of its task that the agent is at, in its own words: what a long command is for. */
const step = a => { const text = a.parent ? '' : stepOf(plan()?.plan.tasks.find(t => t.id === a.taskId)); return text ? `<span class="step">${esc(text)}</span>` : ''; };
/** How long the current step has been going on. Only the numbers change, so nothing is drawn anew. */
function tick() {
  for (const t of document.querySelectorAll('time[data-since]')) { const s = Math.floor((Date.now() - Date.parse(t.dataset.since)) / 1000); t.textContent = s < 3 ? '' : s < 60 ? `${s} ${L("sn")}` : `${Math.floor(s / 60)} ${L("dk")} ${s % 60} ${L("sn")}`;
    // The model has sent nothing for a while, so "thinking" would be a guess.
    if (t.dataset.now === 'think' && s >= 120) t.previousElementSibling.firstElementChild.textContent = L("Modelin yanıtını bekliyor"); }
}
setInterval(tick, 1000);
function draw() { drawProjects(); drawAccounts(); drawLog(); drawTop(); }
async function openConv(id) { S.conv = await api('GET', '/api/conversations/' + id); seen(); S.projectId = S.conv.projectId; draw(); drawLog(true); }
function fresh(pid) { S.conv = null; if (pid) S.projectId = pid; draw(); $('input').focus(); }

// ---- one member, speed and news ----
const onTeam = () => S.accounts.filter(a => a.active && a.status === 'ready').map(a => a.provider);
const askTo = () => { const p = S.mode.startsWith('ask:') && S.mode.slice(4); return p && onTeam().includes(p) ? p : null; };
/** Puts a question to one provider, about an agent when its id is given. */
async function ask(to, agentId, text, files = []) {
  const run = S.agents.get(agentId)?.runId, c = run && S.conversations.find(c => c.run === run);
  if (c && S.conv?.id !== c.id) await openConv(c.id);
  if (!S.conv) await openConv(await api('POST', '/api/conversations', { projectId: project().id }));
  await api('POST', `/api/conversations/${S.conv.id}/messages`, { text, mode: 'team', files, to, agentId });
}
const FAST = () => onTeam().map(p => p === 'codex' ? L("ChatGPT daha hızlı yanıt verir ama kotası daha çabuk biter.") : p === 'claude' ? L("Claude daha az düşünür, zor işlerde hata payı artabilir.") : '').filter(Boolean).join(' ');
function drawFast() {
  const on = !!S.settings.fast;
  $('speedBtn').hidden = !onTeam().length; $('speedBtn').classList.toggle('on', on);
  $('speedBtn').innerHTML = ic('bolt') + (on ? 'Fast' : ''); $('speedBtn').setAttribute('aria-pressed', on);
  $('speedBtn').setAttribute('aria-label', L("Hızlı mod")); $('speedBtn').dataset.tip = L("Hızlı mod") + ': ' + FAST();
  $('fastNote').hidden = !on || S.fastNote === false;
  $('fastNote').firstElementChild.textContent = L("Hızlı mod açık.") + ' ' + onTeam().map(p => p === 'codex' ? L("ChatGPT kotası daha çabuk biter.") : p === 'claude' ? L("Claude daha az düşünür.") : '').filter(Boolean).join(' '); $('fastNote').firstElementChild.dataset.tip = FAST(); $('fastNote').lastElementChild.textContent = L("Normale dön");
}
async function setFast(on) {
  const { told } = await api('POST', '/api/speed', { fast: on });
  S.settings.fast = on; S.fastNote = true; drawTop();
  toast(!on ? L("Normal hıza dönüldü.") : L("Hızlı mod açık.") + (told ? ' ' + L("Çalışan ajanlara da acele etmeleri söylendi.") : ''));
}
// Chats that ended while nobody was looking. Together with the ones that wait for an answer they make the number on the taskbar.
const unseen = new Set(pref('unseen').split('.').filter(Boolean));
function badge() {
  pref('unseen', [...unseen].slice(-40).join('.')); if (document.hasFocus()) pref('seenAt', String(Date.now()));
  window.appWindow?.send({ badge: S.conversations.filter(c => unseen.has(c.id) || ['approval', 'question'].includes(c.status)).length });
}
function seen() { if (S.conv && document.hasFocus() && unseen.delete(S.conv.id)) drawProjects(); badge(); }
function news(id) { if (S.conv?.id !== id || !document.hasFocus()) unseen.add(id); }
addEventListener('focus', seen);

// ---- live updates ----
function onUi(e) {
  const m = JSON.parse(e.data);
  if (m.type === 'hello') return load();
  if (m.type === 'accounts') { S.accounts = m.accounts; drawAccounts(); if (!S.conv) drawLog(); drawTop(); }
  if (m.type === 'account.known') { if (S.login === m.from && dlg.open) knownDialog(m.id); else toast(L("Bu hesap zaten ekli")); }
  if (m.type === 'settings') { S.settings = m.settings; drawTop(); }
  if (m.type === 'models') { S.models[m.provider] = m.catalog; drawLog(); drawTop(); }
  if (m.type === 'open') return load();
  if (m.type === 'sync') return onSync(m);
  if (m.type.startsWith('terminal')) return onTerminal(m);
  if (m.type === 'conversation.replaced') {
    const c = S.conversations.find(c => c.id === m.conversation.id);
    if (c) Object.assign(c, m.conversation); else S.conversations.push(m.conversation);
    if (S.conv?.id === m.conversation.id) return openConv(S.conv.id);
    return drawProjects();
  }
  if (m.type === 'install') return onInstall(m.install);
  if (m.type === 'toast') toast(m.text);
  if (m.type === 'connections') { S.connections = m.connections; if (dlg.open && S.section === 'connections') settingsDialog('connections'); }
  if (m.type === 'schedules') { S.schedules = m.schedules; drawPanel(); }
  if (m.type === 'log' && S.log === m.agentId && dlg.open) appendLog([m.entry]);
  if (m.type === 'projects') { S.projects = m.projects; if (S.conv && !project()) S.conv = null; draw(); dlg.refreshMemory?.(); }
  if (m.type === 'conversation' && !S.conversations.some(c => c.id === m.conversation.id)) { S.conversations.push(m.conversation); drawProjects(); }
  if (m.type === 'conversation.removed') { unseen.delete(m.id); S.conversations = S.conversations.filter(c => c.id !== m.id); if (S.conv?.id === m.id) S.conv = null; draw(); badge(); }
  if (m.type === 'status' || m.type === 'message') {
    const c = S.conversations.find(c => c.id === m.conversationId);
    if (c) { c.title = m.title; if (m.status && live(c) && !live(m) || m.message?.replyTo) news(c.id); if (m.status) c.status = m.status; if (m.updatedAt) c.updatedAt = m.updatedAt; if (m.run) c.run = m.run;
      const t = m.message; if (t && t.author !== 'user' && !['notice', 'changes'].includes(t.kind) && t.text) c.last = t.text.replaceAll('**', '').replace(/\s+/g, ' ').slice(0, 160);
      if (t?.plan?.approved) c.work = workOf(t.plan);
      if (m.status && !live(c)) S.fileStamp++;
      drawProjects(); drawPanel(); badge(); }
    if (S.conv?.id !== m.conversationId) return;
    S.conv.title = m.title;
    if (m.status) S.conv.status = m.status;
    if (m.message) { const i = S.conv.messages.findIndex(x => x.id === m.message.id); if (i < 0) S.conv.messages.push(m.message); else S.conv.messages[i] = m.message; }
    drawLog(); drawTop(); drawAgent();
  }
}
let panelQueued = false;
function onActivity(e) {
  const m = JSON.parse(e.data);
  if (m.type === 'hello') { S.agents.clear(); S.runs.clear(); }
  if (m.type === 'agent') S.agents.set(m.agentId, m);
  if (m.type === 'agent.removed') {
    // A helper that is done stays in the list, with its steps, as long as the agent that called it.
    const gone = S.agents.get(m.agentId);
    if (gone?.parent && S.agents.has(gone.parent)) S.agents.set(m.agentId, { ...gone, state: 'done', act: '', verb: '', on: '', text: '' });
    else { S.agents.delete(m.agentId); for (const [id, a] of S.agents) if (a.parent === m.agentId) S.agents.delete(id); }
  }
  if (m.type === 'run') { S.runs.delete(m.runId); S.runs.set(m.runId, m); }
  if (!panelQueued) { panelQueued = true; setTimeout(() => { panelQueued = false; drawTop(); drawAgent(); }, 120); }
}
async function load() {
  const s = await api('GET', '/api/state');
  Object.assign(S, { accounts: s.accounts, projects: s.projects, conversations: s.conversations, providers: s.providers, settings: s.settings, models: s.models, hasOffice: s.hasOffice, connections: s.connections, schedules: s.schedules, sync: s.sync });
  document.title = 'Multi-Agent Orchestrator' + (s.demo ? ' (demo)' : '');
  const restore = JSON.parse(sessionStorage.getItem('languageSwitch') || 'null');
  if (restore) {
    sessionStorage.removeItem('languageSwitch');
    S.projectId = restore.projectId;
  }
  if (s.open) { S.projectId = s.open; S.conv = null; } // Chosen in the taskbar menu.
  const last = +pref('seenAt'); // What ended while the window was closed.
  if (last) for (const c of S.conversations) if (!live(c) && c.last && Date.parse(c.updatedAt) > last) unseen.add(c.id);
  for (const id of unseen) if (!S.conversations.some(c => c.id === id)) unseen.delete(id);
  badge();
  S.projectId ??= S.projects.at(-1)?.id;
  const activeId = restore?.id ?? S.conv?.id;
  if (activeId) await openConv(activeId).catch(() => { S.conv = null; draw(); }); else draw();
  if (restore) {
    $('input').value = restore.input;
    $('input').dispatchEvent(new Event('input'));
    const drafts = new Map(restore.drafts);
    for (const t of document.querySelectorAll('textarea[data-draft]')) t.value = drafts.get(t.dataset.draft) ?? '';
    settingsDialog();
  }
}
function connect() {
  const es = new EventSource('/api/stream'), on = fn => e => { try { Promise.resolve(fn(e)).catch(x => toast(x.message)); } catch (x) { toast(x.message); } };
  es.onmessage = on(onUi); es.addEventListener('activity', on(onActivity));
  es.onopen = () => $('offline').hidden = true; es.onerror = () => $('offline').hidden = false;
}

// ---- dialogs ----
const dlg = $('dlg'), closeBtn = `<button class="icon" data-act="close" aria-label="${L("Kapat")}">${ic('x')}</button>`;
function dialog(html, handlers, cls) {
  S.log = null; S.member = null; S.login = null; S.install = null; S.section = null;
  if (menu.parentElement === dlg) { document.body.append(menu); menuFor = null; }
  dlg.className = cls ?? ''; dlg.onchange = null;
  dlg.innerHTML = html;
  dlg.onclick = run(async e => { const b = e.target.closest('[data-act]'); if (e.target === dlg) return dlg.close(); if (!b) return; if (b.dataset.act === 'close') return dlg.close(); await handlers[b.dataset.act]?.(b); });
  if (!dlg.open) dlg.showModal();
}
dlg.addEventListener('close', () => { S.log = null; S.member = null; if (S.office) $('scene')?.contentWindow?.officeSim?.select(null); S.login = null; S.install = null; S.section = null; });
function confirmDialog(title, text, label, fn) {
  dialog(`<header><h2>${esc(title)}</h2></header><p class="dim">${esc(text)}</p><div class="acts"><button class="btn" data-act="close">${L("Vazgeç")}</button><button class="btn bad" data-act="ok">${esc(label)}</button></div>`, { async ok() { dlg.close(); await fn(); } });
}
function renameAccount(a) {
  const save = async () => { await api('PATCH', '/api/accounts/' + a.id, { label: $('accLabel').value }); dlg.close(); };
  dialog(`<header><h2>${L("Hesabı adlandır")}</h2></header><input dir="auto" type="text" id="accLabel" maxlength="40" value="${esc(a.label)}" aria-label="${L("Ad")}"><div class="acts"><button class="btn" data-act="close">${L("Vazgeç")}</button><button class="btn main" data-act="save">${L("Kaydet")}</button></div>`, { save });
  $('accLabel').select(); $('accLabel').onkeydown = e => { if (e.key === 'Enter') run(save)(); };
}

// Signing in: the CLI opens the browser and waits there; this dialog only follows the account's state.
const installing = p => p.install?.state === 'running';
const providerSub = p => p.installed ? '' : installing(p) ? L("Kuruluyor") : L("Bu bilgisayarda kurulu değil. Tıklayınca kurulur.");
const providerChoice = p => `<button class="choice" data-act="provider" data-id="${p.id}">${mark(p.id)}<span>${esc(p.name)}</span>${p.installed ? '' : `<span class="sub">${providerSub(p)}</span>`}${ic(p.installed ? 'chev' : 'plus')}</button>`;
function addAccount(anchor) {
  openMenu(anchor, () => S.providers.map(p => ({ mark: p.id, label: p.name, sub: providerSub(p), act: () => addProvider(p.id) })), 'up');
}
async function createAccount(provider, existing) {
  const { id, known } = await api('POST', '/api/accounts', { provider, label: null, existing });
  if (known) knownDialog(id); else if (existing) dlg.close(); else loginDialog(id);
}
// The account that signed in was in the list before, so no second entry was made.
function knownDialog(id) {
  const a = S.accounts.find(x => x.id === id); if (!a) return;
  dialog(`<div class="login"><div class="big" style="color:var(--good)">${ic('check')}</div><h2>${L("Bu hesap zaten ekli")}</h2><p class="dim">${esc(a.email ?? '')}</p><p class="dim">${esc(L("{0} olarak listede. Başka bir hesap eklemek için tarayıcıda önce o hesaba geçin.", a.label))}</p><div class="acts"><button class="btn" data-act="other">${L("Başka bir hesapla giriş yap")}</button><button class="btn main" data-act="close">${L("Tamam")}</button></div></div>`, { other: () => createAccount(a.provider, false) });
}
async function addProvider(provider) {
  if (!S.providers.find(x => x.id === provider).installed) return installProvider(provider);
  const p = S.providers.find(x => x.id === provider), create = existing => createAccount(provider, existing);
  if (S.accounts.some(a => a.provider === provider && !a.home)) return create(false);
  // The session of this PC is offered only when there is one to use. Otherwise the browser sign-in starts at once.
  dialog(`<div class="login"><div class="big" data-p="${esc(p.id)}"><span class="spin"></span></div><h2>${L("Bu bilgisayardaki oturum aranıyor")}</h2></div>`, {});
  const box = dlg.firstChild, session = await api('GET', `/api/providers/${provider}/session`);
  if (!dlg.open || dlg.firstChild !== box) return; // Closed, or something else was opened meanwhile.
  if (!session.found) return create(false);
  dialog(`<header><h2>${esc(L("{0} hesabı ekle", p.name))}</h2>${closeBtn}</header>
    <button class="choice" data-act="existing">${ic('user')}<span>${L("Bu bilgisayardaki oturumu kullan")}</span><span class="sub">${esc(session.email ?? L("Hemen eklenir"))}</span></button>
    <button class="choice" data-act="login">${ic('login')}<span>${L("Başka bir hesapla giriş yap")}</span><span class="sub">${esc(L("Tarayıcıda {0} giriş sayfası açılır", p.name))}</span></button>`, { existing: () => create(true), login: () => create(false) });
}
// The server runs the provider's own installer. Closing this dialog leaves it running; when it ends here, sign-in follows.
async function installProvider(id) {
  const start = () => api('POST', `/api/providers/${id}/install`);
  if (!installing(S.providers.find(p => p.id === id))) await start();
  dialog('<div class="login"></div>', {
    async cancel() { dlg.close(); await api('POST', `/api/providers/${id}/cancel-install`); },
    retry: start,
  });
  S.install = id; drawInstall();
}
function drawInstall() {
  const p = S.providers.find(x => x.id === S.install), box = dlg.open && dlg.querySelector('.login'); if (!p || !box) return;
  const i = p.install;
  box.innerHTML = i?.state === 'error' ? `<div class="big" style="color:var(--bad)">${ic('x')}</div><h2>${esc(L("{0} kurulamadı", p.name))}</h2><p class="dim" dir="auto">${esc(i.error)}</p><div class="acts"><button class="btn" data-act="close">${L("Kapat")}</button><button class="btn main" data-act="retry">${L("Yeniden dene")}</button></div>`
    : `<div class="big" data-p="${esc(p.id)}"><span class="spin"></span></div><h2>${esc(L("{0} kuruluyor", p.name))}</h2><p class="dim">${L("Bağlantınıza göre birkaç dakika sürebilir. Bitince giriş adımına geçilir.")}</p><p class="dim small">${i?.megabytes ? L("{0} MB indirildi", i.megabytes) : '&nbsp;'}</p><div class="acts"><button class="btn" data-act="cancel">${L("Vazgeç")}</button></div>`;
}
async function onInstall(i) {
  const p = S.providers.find(x => x.id === i.provider), was = p?.install?.state; if (!p) return;
  p.install = i;
  if (i.state === 'done') { const next = S.install === i.provider && dlg.open; await load(); if (next) await addProvider(i.provider); return; }
  if (S.install === i.provider) drawInstall();
  if (was !== i.state && !S.conv) drawHello();
}
async function startLogin(id) { await api('POST', `/api/accounts/${id}/login`); loginDialog(id); }
function loginDialog(id) {
  dialog('<div class="login"></div>', {
    async cancel() { dlg.close(); await api('POST', `/api/accounts/${id}/cancel-login`); },
    async reopen() { await api('POST', `/api/accounts/${id}/restart-login`); toast(L("Giriş sayfası tarayıcıda yeniden açılıyor.")); },
    async retry() { await api('POST', `/api/accounts/${id}/login`); },
    async use() { dlg.close(); await api('PATCH', '/api/accounts/' + id, { active: true }); },
  });
  S.login = id; S.loginDrawn = null; drawLogin();
}
function drawLogin() {
  if (!S.login || !dlg.open) return;
  const a = S.accounts.find(x => x.id === S.login), box = dlg.querySelector('.login'); if (!box) return;
  if (!a) { if (S.loginDrawn) dlg.close(); return; }
  const note = accountNote(a), used = a.active ? null : S.accounts.find(x => x.provider === a.provider && x.active);
  const key = a.status + note + a.email + a.loginFailed + used?.label; if (S.loginDrawn === key) return; S.loginDrawn = key;
  const p = S.providers.find(x => x.id === a.provider);
  box.innerHTML = a.status === 'ready' && !a.loginFailed ? `<div class="big" style="color:var(--good)">${ic('check')}</div><h2>${L("Hesap bağlandı")}</h2><p class="dim">${esc(a.email ?? a.label)}</p>${note ? `<p class="warnt small">${esc(note)}</p>` : ''}${used ? `<p class="dim">${esc(L("Çalışmalarda {0} kullanılıyor.", used.label))}</p>` : ''}<div class="acts">${used ? `<button class="btn" data-act="use">${L("Bunu kullan")}</button>` : ''}<button class="btn main" data-act="close">${L("Tamam")}</button></div>`
    : a.status === 'login' || a.status === 'new' ? `<div class="big" data-p="${esc(a.provider)}"><span class="spin"></span></div><h2>${p.console ? L("Açılan pencerede girişi tamamlayın") : L("Tarayıcıda girişi tamamlayın")}</h2><p class="dim">${p.console ? `${esc(p.name)} ${L("girişi kendi penceresinde soruyor.")}` : `${esc(p.name)} ${L("giriş sayfası açıldı. İşiniz bitince burası kendiliğinden güncellenir. Farklı bir hesap ekliyorsanız tarayıcıda önce o hesaba geçin.")}`}</p><div class="acts"><button class="btn" data-act="cancel">${L("Vazgeç")}</button><button class="btn" data-act="reopen">${L("Sayfayı yeniden aç")}</button></div>`
      : `<div class="big" style="color:var(--bad)">${ic('x')}</div><h2>${L("Giriş tamamlanmadı")}</h2><p class="dim">${esc((a.error ?? '').replace(L("Giriş tamamlanmadı."), '').trim())}${a.status === 'ready' ? (" " + L("Önceki oturum açık kaldı.")) : ''}</p><div class="acts"><button class="btn" data-act="close">${L("Kapat")}</button><button class="btn main" data-act="retry">${L("Yeniden dene")}</button></div>`;
}

const SECTIONS = { general: L("Genel"), connections: L("Bağlantılar"), models: L("Modeller"), team: L("Ekip çalışması"), sync: L("Eşitleme") };
const SOURCE = { claude: L("Claude ayarından"), desktop: L("Claude uygulamasından"), codex: L("ChatGPT ayarından"), custom: L("Sizin eklediğiniz"), agent: L("Ajanların yazdığı") };
const ADVISED = { debateRounds: 2, reviewRounds: 1, maxParallel: 3, maxPerProvider: 2 };
function settingsDialog(tab = 'general') {
  const s = S.settings, here = S.providers.filter(p => p.installed);
  const line = (t, sub, control) => `<div class="set1"><div>${esc(t)}${sub ? `<div class="sub">${esc(sub)}</div>` : ''}</div>${control}</div>`;
  const sw = (k, t) => `<input type="checkbox" class="switch" role="switch" data-k="${k}" aria-label="${esc(t)}" ${s[k] ? 'checked' : ''}>`;
  const sel = (k, t, opts, cur) => `<select data-k="${esc(k)}" aria-label="${esc(t)}">${opts.map(([v, l]) => `<option value="${esc(v)}" ${String(v) === String(cur ?? '') ? 'selected' : ''}>${esc(l)}</option>`).join('')}</select>`;
  const level = (k, t, sub, names) => line(t, sub, sel(k, t, names.map((n, i) => [i, n + (i === ADVISED[k] ? (" " + L("(önerilen)")) : '')]).filter(Boolean), s[k]));
  const models = p => { const c = S.models[p.id], own = [...Object.entries(s.tierModel).filter(([k]) => k.startsWith(p.id + ':')).map(([, v]) => v), s.leadModel[p.id]].filter(Boolean); return [...new Set([...(c?.models.map(m => m.id) ?? []), ...own])].map(id => [id, mname(p.id, id)]); };
  const body = {
    sync: syncSettings,
    general: () => line(L("Dil"), '', sel('language', L("Dil"), [['', L("Windows ile aynı")], ...Object.entries(languages)], s.language || '')) +
      line(L("Görünüm"), '', `<select id="themeSel" aria-label="${L("Görünüm")}">${[['', L("Windows ile aynı")], ['light', L("Açık")], ['dark', L("Koyu")]].map(([v, l]) => `<option value="${v}" ${pref('theme') === v ? 'selected' : ''}>${l}</option>`).join('')}</select>`) +
      line(L("Planı önce bana göster"), L("Kapalıysa ajanlar planı onayınızı beklemeden uygular."), sw('approvePlan', L("Planı önce bana göster"))) +
      line(L("Hızlı mod"), FAST(), sw('fast', L("Hızlı mod"))) +
      line(L("Komut çalıştırma"), L("Otomatikte riskli komutları aracın kendi denetimi engeller. Sınırlıda Claude yalnızca dosya düzenler."), sel('permission', L("Komut çalıştırma"), [['auto', L("Otomatik")], ['edits', L("Sınırlı")]], s.permission)) +
      line(L("Ajanlar program kullanabilsin"), L("Ekranınızda program açar, pencereye bakar ve kullanır. Fareyi siz durunca alır, oynatınca bırakır."), sw('desktop', L("Ajanlar program kullanabilsin"))),
    connections: () => `<p class="small dim" style="margin:6px 0 4px">${L("Açtığınız bağlantıları (MCP) Claude ve ChatGPT, bütün hesaplarda birlikte kullanır.")}</p>` +
      S.connections.map(c => {
        const state = c.state === 'error' ? `<span class="err">${esc(c.error)}</span>` : esc([SOURCE[c.source], c.state === 'ready' ? `${c.tools} ${L("araç")}` : c.state === 'starting' ? L("başlatılıyor") : c.detail].filter(Boolean).join(', '));
        return `<div class="set1 conn" data-id="${esc(c.id)}"><div><span>${esc(c.name)}</span><div class="sub">${state}</div>${c.enabled && c.state !== 'error' ? `<select data-trust aria-label="${esc(c.name)}, ${L("izin")}"><option value="">${L("Tehlikeli işlemden önce sorsun")}</option><option value="1" ${c.trusted ? 'selected' : ''}>${L("Sormadan kullansın")}</option></select>` : ''}</div>
          ${['custom', 'agent'].includes(c.source) ? `<button class="icon" data-act="delConn" data-tip="${L("Kaldır")}" aria-label="${esc(c.name)}: ${L("Kaldır")}">${ic('trash')}</button>` : ''}<input type="checkbox" class="switch" role="switch" data-conn aria-label="${esc(c.name)}" ${c.enabled ? 'checked' : ''}></div>`;
      }).join('') + (S.connections.length ? '' : `<p class="dim" style="margin:18px 0">${L("Bu bilgisayarda kurulu bağlantı bulunamadı.")}</p>`) +
      `<div class="acts" style="justify-content:flex-start"><button class="btn" data-act="addConn">${L("Bağlantı ekle")}</button><button class="btn" data-act="scanConn">${L("Yeniden tara")}</button></div>`,
    models: () => `<p class="small dim" style="margin:6px 0 0">${L("Plan her görev için bir seviye seçer. Seviyelerin hangi modeli kullanacağını buradan değiştirebilirsiniz.")}</p>` + here.map(p => `<h3>${mark(p.id)}${esc(p.name)}</h3>` +
      Object.entries(TIER).map(([k, l]) => line(l, '', sel(`tierModel.${p.id}:${k}`, `${p.name}, ${l}`, [['', L("Otomatik") + (S.models[p.id]?.tiers[k] ? ` (${mname(p.id, S.models[p.id].tiers[k])})` : '')], ...models(p)], s.tierModel[p.id + ':' + k]))).join('') +
      line(L("Tartışma ve denetim"), '', sel(`leadModel.${p.id}`, `${p.name}${L(", tartışma modeli")}`, [['', L("Otomatik") + (S.models[p.id]?.tiers.lead ?? S.models[p.id]?.tiers.strong ? ` (${mname(p.id, S.models[p.id].tiers.lead ?? S.models[p.id].tiers.strong)})` : '')], ...models(p)], s.leadModel[p.id])) +
      line(L("Tartışma eforu"), '', sel(`leadEffort.${p.id}`, `${p.name}${L(", tartışma eforu")}`, [['', L("Otomatik") + ' (High)'], ...supportedEfforts(p.id, s.leadModel[p.id]).map(e => [e, effortLabel(e)])], s.leadEffort[p.id])) +
      line(L("Görev eforu"), '', sel(`taskEffort.${p.id}`, `${p.name}${L(", görev eforu")}`, [['', L("Otomatik")], ...supportedEfforts(p.id).map(e => [e, effortLabel(e)])], s.taskEffort?.[p.id]))).join(''),
    team: () => level('debateRounds', L("Plan öncesi tartışma"), L("Ajanlar plandan önce birbirinin fikrini eleştirir. Anlaşırlarsa erken biter."), [L("Tartışmasınlar"), ...[1, 2, 3, 4, 5].map(n => `${L("En çok")} ${n} ${L("tur")}`)]) +
      level('reviewRounds', L("Biten işi denetleme"), L("Bir ajan sonucu denetler, sorun bulursa düzelttirir. Her düzeltme biraz daha kota harcar."), [L("Denetlemesinler"), ...[1, 2, 3].map(n => `${L("En çok")} ${n} ${L("düzeltme")}`)]) +
      level('maxParallel', L("Aynı anda çalışan ajan"), L("Çok ajan işi hızlandırır, kotayı da daha çabuk bitirir."), [, ...[1, 2, 3, 4, 5, 6, 7, 8].map(n => `${L("En çok")} ${n} ${L("ajan")}`)]) +
      level('maxPerProvider', L("Aynı araçtan çalışan ajan"), L("Yukarıdaki sayının içinde, örneğin en çok kaç Claude çalışsın."), [, ...[1, 2, 3, 4, 5, 6].map(n => `${L("En çok")} ${n} ${L("ajan")}`)]) +
      line(L("Boştaki ajan yardım etsin"), L("Biri çalışırken diğeri boştaysa süren görevden bir parça alır. İş hızlanır, toplam kullanım biraz artar."), sw('help', L("Boştaki ajan yardım etsin"))) +
      (Object.keys(ADVISED).some(k => s[k] !== ADVISED[k]) ? `<div class="acts" style="justify-content:flex-start;margin-top:14px"><button class="textlink" data-act="advised">${L("Önerilen ayarlara dön")}</button></div>` : '') +
      S.providers.filter(p => !p.installed || s.cliPath[p.id]).map(p => line(p.name, p.installed ? L("Seçtiğiniz program kullanılıyor.") : L("Bu bilgisayarda bulunamadı."), p.installed ? `<button class="btn" data-act="unpick" data-id="${p.id}">${L("Seçimi kaldır")}</button>`
        : `<div class="row"><button class="btn" data-act="install" data-id="${p.id}">${L("Kur")}</button><button class="btn" data-act="pick" data-id="${p.id}">${L("Dosyayı seç")}</button></div>`)).join(''),
  };
  dialog(`<div class="setnav" role="tablist"><h2>${L("Ayarlar")}</h2>${Object.entries(SECTIONS).map(([k, l]) => `<button role="tab" data-act="tab" data-k="${k}" aria-selected="${k === tab}">${l}</button>`).join('')}</div><div class="setbody"><header><h2>${SECTIONS[tab]}</h2>${closeBtn}</header>${body[tab]()}</div>`, {
    ...syncActs,
    tab: b => settingsDialog(b.dataset.k),
    addConn: () => connectionDialog(),
    async scanConn() { await api('POST', '/api/connections/refresh'); },
    delConn: b => { const c = S.connections.find(c => c.id === b.closest('.conn').dataset.id); confirmDialog(L("{0} kaldırılsın mı?", c.name), L("Ajanlar bu bağlantıyı artık kullanamaz."), L("Kaldır"), async () => { await api('DELETE', '/api/connections/' + encodeURIComponent(c.id)); settingsDialog('connections'); }); },
    async advised() { await api('PUT', '/api/settings', { ...S.settings, ...ADVISED }); await load(); settingsDialog('team'); },
    install: b => installProvider(b.dataset.id),
    async pick(b) { await api('POST', `/api/providers/${b.dataset.id}/pick`); await load(); settingsDialog('team'); },
    async unpick(b) { const n = structuredClone(S.settings); delete n.cliPath[b.dataset.id]; await api('PUT', '/api/settings', n); await load(); settingsDialog('team'); },
  }, 'set');
  S.section = tab;
  $('themeSel')?.addEventListener('change', e => { e.stopPropagation(); setTheme(e.target.value); });
  // Every change is saved at once.
  dlg.onchange = run(async e => {
    const conn = e.target.closest('.conn');
    if (conn) return void await api('PATCH', '/api/connections/' + encodeURIComponent(conn.dataset.id), 'conn' in e.target.dataset ? { enabled: e.target.checked } : { trusted: !!e.target.value });
    if (e.target.id === 'syncName') return void await api('PATCH', '/api/sync', { name: e.target.value });
    if (!e.target.dataset.k) return; // Such as the address of the chat repository, which its own button sends.
    const [k, sub] = e.target.dataset.k.split(/\.(.*)/s), n = structuredClone(S.settings), v = e.target.type === 'checkbox' ? e.target.checked : e.target.value.trim();
    if (k === 'fast') return void await setFast(v);
    if (sub === undefined) n[k] = typeof n[k] === 'number' ? +v : v; else if (v) n[k][sub] = v; else delete n[k][sub];
    await api('PUT', '/api/settings', n); S.settings = n;
    if (k === 'language') {
      const drafts = [...document.querySelectorAll('textarea[data-draft]')].map(t => [t.dataset.draft, t.value]);
      sessionStorage.setItem('languageSwitch', JSON.stringify({ projectId: S.projectId, id: S.conv?.id, input: $('input').value, drafts }));
      location.reload();
      return;
    }
    if (k in ADVISED) settingsDialog('team');
  });
}
function connectionDialog() {
  dialog(`<header><h2>${L("Bağlantı ekle")}</h2>${closeBtn}</header><label class="field">${L("Adres ya da komut")}<input dir="ltr" type="text" id="cTarget" spellcheck="false" placeholder="https://example.com/mcp"></label><label class="field">${L("Ad")}<input dir="auto" type="text" id="cName" maxlength="40"></label>
    <label class="field" id="cKeyRow">${L("Erişim anahtarı, sunucu istiyorsa")}<input type="password" id="cKey" autocomplete="off"></label><div class="acts"><button class="btn" data-act="back">${L("Vazgeç")}</button><button class="btn main" data-act="save">${L("Ekle")}</button></div>`, {
    back: () => settingsDialog('connections'),
    async save(b) { const back = showWork(b, L("Bağlanıyor")); try { await api('POST', '/api/connections', { target: $('cTarget').value, name: $('cName').value, key: $('cKey').value }); settingsDialog('connections'); } finally { back(); } },
  });
  const key = () => $('cKeyRow').hidden = !/^https?:/i.test($('cTarget').value.trim()); $('cTarget').oninput = key; key(); $('cTarget').focus();
}
async function diffDialog(m, f) {
  const { diff } = await api('GET', `/api/conversations/${S.conv.id}/diff?message=${m.id}&path=${encodeURIComponent(f.path)}`);
  showDiff(f.path, diff, f.added == null);
}
function showDiff(path, diff, binary) {
  let a = 0, b = 0;
  const rows = diff.split('\n').slice(Math.max(0, diff.split('\n').findIndex(l => l.startsWith('@@')))).filter((l, i, all) => l || i < all.length - 1).map(l => {
    const h = l.match(/^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@(.*)/);
    if (h) { a = +h[1]; b = +h[2]; return `<tr class="hunk"><td colspan="2"></td><td>${L("Satır")} ${b || a}</td></tr>`; }
    const k = l[0], text = esc(l.slice(1).replace(/\r$/, ''));
    if (k === '+') return `<tr class="p"><td></td><td>${b++}</td><td><i>+</i>${text}</td></tr>`;
    if (k === '-') return `<tr class="m"><td>${a++}</td><td></td><td><i>−</i>${text}</td></tr>`;
    if (k === ' ') return `<tr><td>${a++}</td><td>${b++}</td><td><i> </i>${text}</td></tr>`;
    return l.startsWith('\\') ? '' : `<tr><td></td><td></td><td>${esc(l)}</td></tr>`;
  }).join('');
  dialog(`<header><h2 class="clip" dir="ltr">${esc(path)}</h2>${closeBtn}</header>${binary ? `<p class="dim">${L("Bu dosya metin değil, içeriği gösterilemiyor.")}</p>` : rows.includes('<tr') && diff.includes('@@') ? `<div class="scroll"><table class="diff">${rows}</table></div>` : `<p class="dim">${L("Dosyanın içeriği boş.")}</p>`}`, {}, 'wide');
}
function applyDialog(m, undo, files) {
  const go = async () => {
    const { skipped } = await api('POST', `/api/conversations/${S.conv.id}/apply`, { messageId: m.id, paths: files.map(f => f.path), undo });
    if (skipped.length) toast((L("Sonradan değiştirildiği için dokunulmadı:") + " ") + skipped.join(', '));
  };
  const what = files.length === 1 ? files[0].path : files.length + (" " + L("dosya"));
  confirmDialog(undo ? L("Değişiklikler geri alınsın mı?") : L("Değişiklikler yeniden uygulansın mı?"), `${what} ${undo ? L("çalışmadan önceki haline döner. Yeniden uygulayabilirsiniz.") : L("çalışmanın bıraktığı hale döner.")} ${L("Sonradan düzenlenmiş dosyalara dokunulmaz.")}`, undo ? L("Geri al") : L("Uygula"), go);
}
const KIND = { prompt: L("Verilen talimat"), user: L("Sizden gelen mesaj"), text: '', tool: L("Araç"), edit: L("Dosya"), output: L("Çıktı"), model: L("Model"), result: L("Yanıt"), error: L("Hata") };
function entryHtml(e) {
  const at = `<time>${new Date(e.at).toLocaleTimeString(uiLocale)}</time>`;
  if (e.kind === 'usage') { try { return `<div class="entry dim">${at}<div>${esc(tokens(JSON.parse(e.text)))}</div></div>`; } catch { return ''; } }
  let body = esc(e.text);
  if (e.kind === 'result') try { body = esc(JSON.stringify(JSON.parse(e.text), null, 2)); } catch { }
  const lines = e.text.split('\n').length, fold = ['prompt', 'result'].includes(e.kind) || (e.kind !== 'text' && (lines > 2 || e.text.length > 110));
  // Only the first line of a long command shows; opening it gives the whole text.
  const brief = ['tool', 'edit', 'error'].includes(e.kind) ? ' ' + esc(e.text.trim().split('\n')[0].slice(0, 200)) : e.kind === 'output' ? `, ${lines} ${L("satır")}` : '';
  if (!e.text.trim()) return '';
  return `<div class="entry" data-k="${esc(e.kind)}">${at}<div>${fold ? `<details><summary class="clip"><b>${KIND[e.kind] ?? esc(e.kind)}</b>${brief}</summary><pre>${body}</pre></details>` : e.kind === 'output' ? `<pre>${body}</pre>` : e.kind === 'text' ? md(e.text) : `<span class="k">${KIND[e.kind] ?? esc(e.kind)}</span> ${body}`}</div></div>`;
}
function appendLog(entries) {
  const box = $('entries'), end = box.scrollHeight - box.scrollTop - box.clientHeight < 80;
  box.insertAdjacentHTML('beforeend', entries.map(entryHtml).join(''));
  if (end) box.scrollTop = box.scrollHeight;
}
async function logDialog(id, name) {
  const provider = memberOf(id), entries = provider ? [] : await api('GET', '/api/logs/' + encodeURIComponent(id)), to = agentInfo(id).provider;
  const steps = provider ? '' : `<div id="entries" class="scroll" tabindex="0">${entries.length ? '' : `<p class="dim">${L("Bu ajan henüz bir adım atmadı.")}</p>`}</div>`;
  const form = onTeam().includes(to) && project() ? `<div class="in askOne"><textarea dir="auto" rows="1" id="askText" placeholder="${esc(L("{0} için sorunuzu yazın", pname(to)))}" aria-label="${esc(L("{0} için sorunuzu yazın", pname(to)))}"></textarea><button class="btn main" data-act="ask">${L("Sor")}</button><button class="btn" data-act="toTeam">${L("Ekibe gönder")}</button></div><p class="small dim">${esc(L("Yalnızca {0} yanıtlar ve onun kotasından gider. Süren iş etkilenmez.", pname(to)))}</p>` : '';
  const send = async () => {
    const box = $('askText'), text = box.value.trim(); if (!text || box.disabled) return box.focus();
    box.disabled = true;
    try { await ask(to, provider ? null : id, text); box.value = ''; drawAgent(true); } finally { box.disabled = false; box.focus(); }
  };
  const task = /-(lead-\w+|review|ask)$/.test(id) || provider ? '' : name;
  const toTeam = async () => {
    const box = $('askText'), text = box.value.trim(); if (!text || box.disabled) return box.focus();
    box.disabled = true;
    try { if (!S.conv) await openConv(await api('POST', '/api/conversations', { projectId: project().id })); await api('POST', `/api/conversations/${S.conv.id}/messages`, { text, mode: 'team' }); box.value = ''; dlg.close(); }
    finally { box.disabled = false; }
  };
  dialog(`<header>${to ? mark(to) : ''}<h2 class="clip">${esc(to ? pname(to) : name)}${to && task ? ` <span class="dim">${esc(task)}</span>` : ''}</h2>${closeBtn}</header><div id="agentInfo"></div>${steps}<div id="asked"></div>${form}`, { ask: send, toTeam }, provider ? 'mid' : 'wide');
  S.log = S.member = id;
  if (entries.length) appendLog(entries);
  drawAgent(true);
  if ($('entries')) $('entries').scrollTop = $('entries').scrollHeight;
  if (form) { $('askText').onkeydown = e => { if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); run(send)(); } }; if (provider) $('askText').focus(); }
}
// The office shows the signed-in providers even when they have nothing to do. They have no log, only an account.
const memberOf = id => id.startsWith('member-') ? id.slice(7) : null;
function agentInfo(id) {
  const p = memberOf(id); if (p) return { provider: p };
  const a = S.agents.get(id), ms = S.conv?.messages ?? [], t = ms.flatMap(m => m.plan?.tasks ?? []).findLast(t => t.agentId === id), m = ms.findLast(m => m.agentId === id);
  return { a, t, m, provider: a?.provider ?? t?.provider ?? m?.provider, model: a?.model ?? t?.usedModel ?? m?.model, effort: a?.effort ?? (t && effortOf(t)) ?? m?.effort,
    account: a?.account ?? (t ? taskRun(t).account : m && (m.account || pname(m.provider))), fast: a?.fast ?? (t ? taskRun(t).fast : m?.fast) };
}
function drawAgent(end) {
  const id = S.member, box = id && dlg.open && $('agentInfo'); if (!box) return;
  const i = agentInfo(id), member = memberOf(id), acc = S.accounts.find(a => a.active && a.provider === i.provider);
  const question = S.conv?.messages.findLast(m => m.agentId === id && m.question?.state === 'open');
  const state = question ? TASK.asking : i.t && i.t.status !== 'running' ? TASK[i.t.status] : i.a ? $('scene')?.contentWindow?.OfficeSim?.STATE_LABEL?.[i.a.state] ?? '' : '';
  const line = [runsOn(i), state].filter(Boolean).join(' · ');
  put2(box, `<p class="dim small">${esc(line)}</p>${member && acc ? quota(acc).ws.map(w => `<p>${esc(quotaLine(w))}</p>`).join('') : ''}${question ? `<p class="warnt">${esc(question.text)}</p>` : ''}${i.t ? `<details class="small"><summary class="dim">${L("Görev")}</summary><p>${esc(i.t.instructions)}</p></details>${i.t.warning ? `<p class="warnt small">${esc(i.t.warning)}</p>` : ''}` : ''}`);
  const target = member ?? id, list = (S.conv?.messages ?? []).filter(m => m.target === target).slice(-12);
  if (put2($('asked'), list.map(m => m.author === 'user' ? `<div class="user"><div>${esc(m.text)}</div>${awaited(m) ? `<span class="to"><span class="spin"></span>${esc(L("{0} yanıtlıyor", m.name))}</span>` : ''}</div>` : m.kind === 'error' ? `<div class="error">${md(m.text)}</div>` : md(m.text)).join('')) || end) $('asked').scrollTop = $('asked').scrollHeight;
}
/** Replaces the content only when it differs, so that an open list or a selection survives. */
function put2(box, html) { if (box.drawn === html) return false; box.drawn = html; const open = !!box.querySelector('details')?.open; box.innerHTML = html; if (open && box.querySelector('details')) box.querySelector('details').open = true; return true; }

// ---- wiring ----
$('newChat').innerHTML = ic('edit') + L("Yeni sohbet"); $('addProject').innerHTML = ic('addfolder'); $('addAccount').innerHTML = ic('plus') + L("Hesap ekle"); $('settingsBtn').innerHTML = ic('gear') + L("Ayarlar");
$('panelBtn').innerHTML = ic('panel'); $('send').innerHTML = ic('up'); $('stop').innerHTML = ic('stop');
$('newChat').onclick = () => fresh();
$('addAccount').onclick = e => addAccount(e.currentTarget);
$('settingsBtn').onclick = () => settingsDialog();
function setTheme(t) { if (t !== undefined) pref('theme', t); applyTheme(); const d = isDark(), l = d ? L("Açık görünüme geç") : L("Koyu görünüme geç"); $('themeBtn').innerHTML = ic(d ? 'sun' : 'moon'); $('themeBtn').dataset.tip = l; $('themeBtn').setAttribute('aria-label', l); }
$('themeBtn').onclick = () => { hideTip(); setTheme(isDark() ? 'light' : 'dark'); };
sysDark.addEventListener('change', () => setTheme()); setTheme();
const pickFolder = run(async () => { const p = await api('POST', '/api/projects/pick'); if (p) fresh(p.id); });
$('addProject').onclick = pickFolder;
$('hello').onclick = run(async e => { const b = e.target.closest('[data-act]'); if (b?.dataset.act === 'folder') await pickFolder(); if (b?.dataset.act === 'provider') await addProvider(b.dataset.id); });
$('accountList').onclick = e => { const b = e.target.closest('.acc'); if (b) accountMenu(b.dataset.id, b); };
const openFolder = id => api('POST', `/api/projects/${id}/open`);
$('folder').onclick = e => openMenu(e.currentTarget, () => S.conv ? [{ icon: 'open', label: L("Klasörü aç"), act: () => openFolder(project().id) }]
  : [...S.projects.map(p => ({ icon: 'folder', label: p.name, on: p.id === S.projectId, act: () => fresh(p.id) })), '<hr>', { icon: 'addfolder', label: L("Başka klasör seç"), act: pickFolder }], 'up');
const setMode = k => () => { S.mode = k; drawTop(); $('input').focus(); };
$('mode').onclick = e => openMenu(e.currentTarget, () => [...Object.entries(MODE).filter(([k]) => k === 'team' || !busy()).map(([k, [l, sub]]) => ({ icon: k === 'team' ? 'team' : 'bolt', label: l, sub, on: S.mode === k || busy() && !askTo(), act: setMode(k) })),
  ...new Set(onTeam())].map(x => typeof x === 'string' ? { mark: x, label: L("Yalnızca {0}", pname(x)), sub: L("Sorunuzu tek başına yanıtlar, onun kotasından gider"), on: S.mode === 'ask:' + x, act: setMode('ask:' + x) } : x), 'up');
$('speedBtn').onclick = run(() => setFast(!S.settings.fast));
$('fastNote').lastElementChild.onclick = run(() => setFast(false));
const projectMenu = (pid, b) => openMenu(b, () => [{ icon: 'edit', label: L("Yeni sohbet"), act: () => fresh(pid) }, { icon: 'open', label: L("Klasörü aç"), act: () => openFolder(pid) },
    { icon: 'copy', label: L("Yolu kopyala"), act: () => copyText(S.projects.find(p => p.id === pid).path) }, { icon: 'book', label: L("Talimatlar"), act: () => instructionsDialog(S.projects.find(p => p.id === pid)) },
    { icon: 'memory', label: L("Hafıza"), act: () => memoryDialog(pid) }, { icon: 'chart', label: L("Kullanım"), act: () => usageDialog(pid) }, '<hr>',
    { icon: 'trash', label: L("Listeden kaldır"), danger: true, act: () => confirmDialog(L("Proje listeden kaldırılsın mı?"), L("Sohbetleri ve geri alma kayıtları silinir. Klasördeki dosyalara dokunulmaz."), L("Kaldır"), () => api('DELETE', '/api/projects/' + pid)) }]);
const deleteChat = cid => confirmDialog(L("Sohbet silinsin mi?"), L("Geri getirilemez. Proje dosyaları etkilenmez."), L("Sil"), () => api('DELETE', '/api/conversations/' + cid));
const chatMenu = (cid, b) => openMenu(b, () => [...(S.conv?.id === cid ? [] : [{ icon: 'open', label: L("Sohbeti aç"), act: () => openConv(cid) }]),
  { icon: 'pen', label: L("Adını değiştir"), act: () => renameChat(cid) }, ...(S.conv?.id === cid ? [{ icon: 'search', label: L("Bu sohbette bul"), act: () => findInChat() }] : []),
  { icon: 'chart', label: L("Kullanım"), act: () => usageDialog(S.conversations.find(c => c.id === cid).projectId, cid) }, ...(live(S.conversations.find(c => c.id === cid)) ? [] : ['<hr>', { icon: 'trash', label: L("Sohbeti sil"), danger: true, act: () => deleteChat(cid) }])]);
$('projectList').onclick = run(async e => {
  const b = e.target.closest('[data-act]'), act = b?.dataset.act, pid = e.target.closest('[data-project]')?.dataset.project, cid = e.target.closest('[data-conv]')?.dataset.conv;
  if (act === 'open') await openConv(cid);
  if (act === 'new') fresh(pid);
  if (act === 'getProject') getProject(b.dataset.id);
  if (act === 'pmenu') projectMenu(pid, b);
  if (act === 'rmenu') remoteMenu(e.target.closest('[data-remote]').dataset.remote, b);
  if (act === 'rmconv') deleteChat(cid);
});
const openLog = b => logDialog(b.dataset.agent, b.dataset.name);
$('log').onclick = run(async e => {
  const b = e.target.closest('[data-act]'), act = b?.dataset.act; if (!act) return;
  if (act === 'log') return openLog(b);
  if (act === 'attachment') return openAttachment(b);
  const url = '/api/conversations/' + S.conv.id, box = b.closest('[data-msg]'), m = box && S.conv.messages.find(x => x.id === box.dataset.msg);
  if (act === 'approve' || act === 'reject') await api('POST', url + '/decide', { ok: act === 'approve', feedback: '' });
  if (act === 'choose') {
    if (b.dataset.id.startsWith('terminal:')) return showTerminal(b.dataset.id.slice(9));
    if (b.dataset.id === 'show') return void await api('POST', '/api/browser/show');
    await api('POST', url + '/answer', { messageId: m.id, text: b.dataset.id });
  }
  if (act === 'option') { for (const o of box.querySelectorAll('.option')) o.disabled = true; try { await api('POST', url + '/answer', { messageId: m.id, text: m.question.options[b.dataset.i].label }); } catch (x) { for (const o of box.querySelectorAll('.option')) o.disabled = false; throw x; } }
  if (act === 'answer' || act === 'decide') {
    const t = box.querySelector('textarea'), ticks = [...box.querySelectorAll('.option input:checked')].map(x => m.question.options[x.dataset.i].label);
    const text = act === 'answer' ? [...ticks, t.value.trim()].filter(Boolean).join('\n') : '';
    if (act === 'answer' && !text) { t.focus(); return toast(m.question.multiple ? L("Önce seçin ya da yazın.") : L("Önce yanıtınızı yazın.")); }
    await api('POST', url + '/answer', { messageId: m.id, text });
  }
});
$('log').onchange = run(async e => {
  if (e.target.matches('.option input')) return void picked.set(e.target.closest('.ask').dataset.msg, new Set([...e.target.closest('.options').querySelectorAll('input:checked')].map(x => +x.dataset.i)));
  const box = e.target.closest('.pick'); if (!box) return;
  const v = k => box.querySelector(`[data-k=${k}]`).value, t = plan().plan.tasks.find(t => t.id === box.dataset.task);
  const [kind, id] = [v('model').slice(0, v('model').indexOf(':')), v('model').slice(v('model').indexOf(':') + 1)];
  // A model belongs to one agent, so changing the agent goes back to the level.
  const model = kind === 'model' && e.target.dataset.k !== 'provider' ? id : null;
  try { await api('PATCH', `/api/conversations/${S.conv.id}/tasks/${encodeURIComponent(t.id)}`, { provider: v('provider'), tier: kind === 'tier' ? id : t.tier, model, effort: v('effort') }); }
  catch (x) { drawLog(); throw x; }
});
$('log').onkeydown = e => { if (e.key === 'Enter' && !e.shiftKey && !e.isComposing && e.target.dataset.draft) { e.preventDefault(); e.target.closest('.ask').querySelector('[data-act=answer]').click(); } };
// A web link of the chat opens in the app's own browser. With Ctrl or Shift it opens in the user's.
document.addEventListener('click', e => {
  const a = e.target.closest('.md a[href^="http"], .user a[href^="http"]');
  if (!a || e.ctrlKey || e.shiftKey || !window.appWindow || S.office || dlg.open || !project()) return;
  e.preventDefault(); openWeb(a.href);
});
// Only the person's own clicks count: the browser also reports a block that was drawn open.
document.addEventListener('click', run(async e => {
  const a = e.target.closest('a[data-file]');
  if (!a) return;
  e.preventDefault();
  if (PICTURE.test(a.dataset.file)) return pictureDialog(a.dataset.file.split(/[\\/]/).pop(), `/api/projects/${project().id}/media?conv=${S.conv?.id ?? ''}&path=${encodeURIComponent(a.dataset.file)}`);
  const inside = SHOWN.test(a.dataset.file) ? inProject(a.dataset.file) : null;
  // A document opens beside the chat; where there is no panel, in a window of its own.
  if (inside) try { await api('GET', `/api/projects/${project().id}/text?path=${encodeURIComponent(inside)}`); return S.office || dlg.open ? fileDialog(project(), inside) : openDoc(project(), inside); } catch { }
  await api('POST', `/api/projects/${project().id}/reveal`, { path: a.dataset.file.replace(/(:\d+)+$/, ''), open: true });
}));
const pictureDialog = (name, url) => dialog(`<header><h2 class="clip">${esc(name)}</h2>${closeBtn}</header><div class="scroll shot"><img alt="${esc(name)}" src="${esc(url)}"></div>`, {}, 'wide');
document.addEventListener('click', e => { const b = e.target.closest('[data-picture]'); if (b) pictureDialog(b.title.split(/[\\/]/).pop(), b.dataset.picture); });
// A path that names no file here shows nothing.
document.addEventListener('error', e => { if (e.target.closest?.('.gallery')) (e.target.closest('.shot') ?? e.target).hidden = true; }, true);
$('msgs').addEventListener('click', e => { const d = e.target.closest('summary')?.parentElement; if (d?.dataset.key) S.toggled.set(d.dataset.key, !d.open); });
$('composer').onsubmit = run(async e => {
  e.preventDefault();
  const text = $('input').value.trim(), p = project();
  if (!canSend() || S.sending) return;
  S.sending = true;
  try {
    const files = await uploaded();
    const to = askTo();
    if (to) await ask(to, null, text, files);
    else {
      if (!S.conv) await openConv(await api('POST', '/api/conversations', { projectId: p.id }));
      await api('POST', `/api/conversations/${S.conv.id}/messages`, { text, mode: S.mode, files });
    }
    clearAttached(files);
    $('input').value = ''; $('input').style.height = '';
    drawTop(); drawLog(true);
  } finally { S.sending = false; }
});
$('composer').onclick = e => { if (e.target === $('composer') || e.target.classList.contains('grow')) $('input').focus(); };
$('input').onkeydown = e => { if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); $('composer').requestSubmit(); } };
$('input').oninput = e => { e.target.style.height = 'auto'; e.target.style.height = Math.min(220, e.target.scrollHeight) + 'px'; $('send').disabled = !canSend(); };
$('stop').onclick = run(() => api('POST', `/api/conversations/${S.conv.id}/stop`));
$('resume').onclick = run(() => api('POST', `/api/conversations/${S.conv.id}/resume`));
setInterval(() => { if (!menuFor) drawAccounts(); }, 60000);
