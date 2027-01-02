'use strict';
// The project panel: chats by state, context, scheduled work, pinned pages and the office.
const TABS = { threads: [L("İşler"), 'list'], context: [L("Bağlam"), 'book'], changes: [L("Değişiklikler"), 'branch'], terminal: [L("Terminal"), 'terminal'], browser: [L("Tarayıcı"), 'globe'], scheduled: [L("Zamanlanmış"), 'clock'], view: [L("Özel görünüm"), 'star'] };
const DAYS = [[1, L("Pzt")], [2, L("Sal")], [3, L("Çar")], [4, L("Per")], [5, L("Cum")], [6, L("Cmt")], [0, L("Paz")]];
S.tabs = (pref('tabs') || Object.keys(TABS).join('.')).split('.').filter(t => TABS[t]);
if (!S.tabs.length) S.tabs = Object.keys(TABS);
if (pref('tabsSeen') !== '3') { const newer = ['changes', 'terminal', 'browser'].slice(Number(pref('tabsSeen')) || 0); S.tabs = Object.keys(TABS).filter(t => newer.includes(t) || S.tabs.includes(t)); pref('tabs', S.tabs.join('.')); pref('tabsSeen', '3'); } // These tabs are newer than the choice.
S.fileStamp = 0; S.dir = ''; S.query = ''; S.fileQuery = null; S.viewId = null; S.keys = {};
const shownPanel = {};
function put(tab, html, key = html) {
  if (shownPanel[tab] === key) return false;
  shownPanel[tab] = key; $('tab-' + tab).innerHTML = html; return true;
}
const ago = iso => {
  const m = Math.floor((Date.now() - Date.parse(iso)) / 6e4);
  return m < 1 ? L("şimdi") : m < 60 ? m + (" " + L("dk")) : m < 1440 ? Math.floor(m / 60) + (" " + L("sa")) : m < 10080 ? Math.floor(m / 1440) + (" " + L("gün")) : new Date(iso).toLocaleDateString(uiLocale, { day: 'numeric', month: 'short' });
};
const empty = (icon, title, text, buttons = '') => `<div class="empty">${ic(icon)}<b>${title}</b>${text ? `<p>${text}</p>` : ''}${buttons ? `<div class="acts">${buttons}</div>` : ''}</div>`;

function drawPanel() {
  const p = project(), show = S.panel && !!p && !S.office, cl = document.body.classList;
  if (!S.tabs.includes(S.tab)) S.tab = S.tabs[0];
  cl.toggle('panel', show); cl.toggle('wide', show && !!S.wide);
  $('panelBtn').hidden = show || !p; $('panelBtn').setAttribute('aria-expanded', show);
  if (!show) return;
  const tabs = S.tabs.map(t => `<button role="tab" data-tab="${t}" data-tip="${TABS[t][0]}" aria-label="${TABS[t][0]}" aria-selected="${t === S.tab}">${ic(TABS[t][1])}<span>${TABS[t][0]}</span>${t === 'changes' && gitOf(p)?.files?.length ? `<i class="count">${gitOf(p).files.length + (gitOf(p).hidden || 0)}</i>` : ''}</button>`).join('');
  if ($('tabList').dataset.key !== tabs) { $('tabList').innerHTML = tabs; $('tabList').dataset.key = tabs; }
  $('panelWide').innerHTML = ic(S.wide ? 'narrow' : 'wide'); $('panelWide').dataset.tip = S.wide ? L("Paneli küçült") : L("Paneli genişlet"); $('panelWide').setAttribute('aria-label', $('panelWide').dataset.tip);
  for (const t in TABS) $('tab-' + t).hidden = t !== S.tab;
  ({ threads: drawThreads, context: drawContext, changes: drawChanges, terminal: drawTerminal, browser: drawBrowser, scheduled: drawScheduled, view: drawView })[S.tab]?.(p);
}

// ---- web ----
// The page is made once and kept, so that what is open stays while other tabs are looked at.
let webReady = false, webNext = null;
/** Shows an address in the browser tab beside the chat. */
function openWeb(to) {
  if (!S.tabs.includes('browser')) setTabs([...S.tabs, 'browser']);
  S.tab = 'browser'; webNext = to; setPanel(true); showWeb(null);
  if (webReady) { webNext = null; $('web').loadURL(to).catch(() => { }); }
}
// The agents' pages are kept outside the panel, so that they stay alive and can be worked in while something else is looked at.
// The chosen one is laid over the place of the user's page; the others wait behind the app.
const agentWebs = Object.assign(document.createElement('div'), { id: 'agentWebs' });
document.body.append(agentWebs);
let webShown = null; // The agent's page that is looked at; null for the user's own.
function placeAgents() {
  const at = $('web')?.getBoundingClientRect(), seen = S.panel && S.tab === 'browser' && !S.office && at?.width > 0;
  for (const w of agentWebs.children) {
    const on = seen && w.dataset.id === webShown;
    Object.assign(w.style, on ? { left: at.left + 'px', top: at.top + 'px', width: at.width + 'px', height: at.height + 'px', zIndex: 6, opacity: 1, pointerEvents: 'auto' }
      : { left: 0, top: 0, width: '1100px', height: '800px', zIndex: -1, opacity: .001, pointerEvents: 'none' });
  }
  if ($('web')) $('web').style.visibility = webShown ? 'hidden' : '';
  if ($('webForm')) $('webForm').style.display = webShown ? 'none' : ''; // The address bar belongs to the user's own page.
}
function drawWebTabs() {
  const box = $('webTabs'); if (!box) return;
  const pages = [...agentWebs.children];
  box.hidden = !pages.length;
  box.innerHTML = `<button data-web="" aria-pressed="${!webShown}">${L("Sizin sayfanız")}</button>` + pages.map(w => `<span><button data-web="${w.dataset.id}" aria-pressed="${webShown === w.dataset.id}" class="clip">${esc(w.dataset.title || L("Ajanın sayfası"))}</button><button class="icon" data-shut="${w.dataset.id}" aria-label="${L("Kapat")}">${ic('x')}</button></span>`).join('');
}
const showWeb = id => { webShown = id; drawWebTabs(); placeAgents(); };
const shutWeb = id => { agentWebs.querySelector(`[data-id="${id}"]`)?.remove(); if (webShown === id) webShown = null; drawWebTabs(); placeAgents(); };
function addAgentWeb(id) {
  const w = document.createElement('webview');
  w.dataset.id = id; w.setAttribute('partition', 'persist:agent'); w.setAttribute('allowpopups', ''); w.src = 'about:blank';
  w.addEventListener('page-title-updated', e => { w.dataset.title = e.title; drawWebTabs(); });
  agentWebs.append(w);
  while (agentWebs.children.length > 6) shutWeb(agentWebs.firstElementChild.dataset.id);
  lookAtWeb(id);
}
/** Brings an agent's page in front of the user, like a browser the agent uses beside the chat. */
function lookAtWeb(id) {
  webShown = id;
  if (project() && !S.office) { if (!S.tabs.includes('browser')) setTabs([...S.tabs, 'browser']); S.tab = 'browser'; setPanel(true); }
  drawWebTabs(); placeAgents();
}
window.appWindow?.onAgentTab(m => { if (m.add) addAgentWeb(m.add); else if (m.show && agentWebs.lastElementChild) lookAtWeb(webShown ?? agentWebs.lastElementChild.dataset.id); });
new MutationObserver(() => requestAnimationFrame(placeAgents)).observe(document.body, { attributes: true, attributeFilter: ['class'] });
addEventListener('resize', () => requestAnimationFrame(placeAgents));

function drawBrowser() {
  if ($('tab-browser').firstChild) return;
  if (!window.appWindow) { $('tab-browser').innerHTML = empty('globe', L("Tarayıcı yalnızca uygulamanın penceresinde çalışır"), ''); return; }
  const button = (id, icon, name) => `<button class="icon" id="${id}" aria-label="${name}" data-tip="${name}">${ic(icon)}</button>`;
  $('tab-browser').innerHTML = `<div id="webTabs" hidden></div><form class="webBar" id="webForm">${button('webBack', 'back', L("Geri"))}${button('webForward', 'chev', L("İleri"))}${button('webReload', 'refresh', L("Yenile"))}<input dir="ltr" type="text" id="webUrl" spellcheck="false" autocomplete="off" placeholder="${L("Adres yazın ya da arayın")}" aria-label="${L("Adres")}">${button('webOut', 'open', L("Kendi tarayıcınızda açın"))}</form><webview id="web" partition="persist:browser" src="about:blank" allowpopups></webview>`;
  const web = $('web'), url = $('webUrl');
  $('webTabs').onclick = e => { const b = e.target.closest('button'); if (!b) return; if (b.dataset.shut) shutWeb(b.dataset.shut); else showWeb(b.dataset.web || null); };
  new ResizeObserver(() => placeAgents()).observe(web);
  drawWebTabs();
  let ready = false;
  const moved = () => { const at = web.getURL(); if (document.activeElement !== url) url.value = at === 'about:blank' ? '' : at; $('webBack').disabled = !web.canGoBack(); $('webForward').disabled = !web.canGoForward(); };
  web.addEventListener('dom-ready', () => { ready = webReady = true; if (webNext) { web.loadURL(webNext).catch(() => { }); webNext = null; } moved(); });
  for (const e of ['did-navigate', 'did-navigate-in-page']) web.addEventListener(e, () => ready && moved());
  $('webForm').onsubmit = e => {
    e.preventDefault();
    const to = url.value.trim(); if (!to || !ready) return;
    url.blur();
    web.loadURL(/^https?:\/\//i.test(to) ? to : /^(localhost|127\.0\.0\.1)(:|\/|$)/i.test(to) ? 'http://' + to : /^[^\s/]+\.[a-z]{2,}(:\d+)?(\/|$)/i.test(to) ? 'https://' + to : 'https://www.google.com/search?q=' + encodeURIComponent(to)).catch(() => { });
  };
  const press = (id, f) => $(id).addEventListener('click', e => { e.preventDefault(); if (ready) f(); });
  press('webBack', () => web.goBack()); press('webForward', () => web.goForward()); press('webReload', () => web.reload());
  press('webOut', () => /^https?:/.test(web.getURL()) && window.open(web.getURL(), '_blank', 'noopener'));
}

// ---- chats ----
function statusLine(c) {
  if (c.status === 'approval') return L("Plan onayınızı bekliyor");
  if (c.status === 'question') return c.last || L("Yanıtınızı bekliyor");
  if (c.status !== 'running') return (c.status === 'interrupted' ? (L("Yarım kaldı.") + " ") : '') + (c.last ?? '');
  const act = working(c.run).sort((a, b) => a.ts < b.ts ? 1 : -1)[0];
  return act ? `${accountOf(act)}: ${act.text || act.verb || L("çalışıyor")}` : S.runs.get(c.run)?.text ?? L("Başlıyor");
}
/** The plan of the open chat: what runs now is on top, what is over is folded away. */
function teamHtml(c) {
  const pl = S.conv.messages.findLast(m => m.plan?.approved)?.plan, tasks = pl?.tasks ?? [], agents = [...S.agents.values()].filter(a => a.runId === c.run);
  const no = t => L("Görev {0}", tasks.indexOf(t) + 1), of = is => tasks.filter(t => is.includes(t.status));
  const row = (icon, title, lines, id, cls = '') => `<button class="agent ${cls}" ${id ? `data-act="log" data-agent="${esc(id)}" data-name="${esc(title)}"` : 'disabled'}>${icon}<span>${esc(title)}</span>${lines.filter(Boolean).map(x => `<span class="meta">${esc(x)}</span>`).join('')}</button>`;
  const spin = p => `<span class="s" data-p="${esc(p)}"><span class="spin"></span></span>`, now = a => a ? [a.verb, a.on].filter(Boolean).join(' ') || a.text : '';
  const helpers = id => agents.filter(a => a.parent === id).map(a => row(WORKING.includes(a.state) ? spin(a.provider) : stateIcon('done'), `${L("Yardımcı")} · ${a.name}`, WORKING.includes(a.state) ? [runsOn(a), now(a)] : [], a.agentId, 'sub') + helpers(a.agentId)).join('');
  const title = t => `${no(t)} · ${t.title}`, group = (name, html) => html ? `<h3>${name}</h3>${html}` : '';
  const leads = agents.filter(a => a.role !== 'worker' && !a.parent && WORKING.includes(a.state)).map(a => row(spin(a.provider), a.role === 'reviewer' ? L("Sonucu denetliyor") : c.status === 'running' && of(['running']).length ? L("Ekibi yönetiyor") : L("Konuyu inceliyor"), [runsOn(a), now(a)], a.agentId) + helpers(a.agentId)).join('');
  const after = t => { const open = t.dependsOn.map(d => tasks.find(x => x.id === d)).filter(x => x && !['done', 'skipped'].includes(x.status)); return open.length ? L("Önce bitmesi gereken: {0}", open.map(no).join(', ')) : TASK[t.status]; };
  const over = (key, name, list) => list.length ? `<details class="over" data-key="${key}" ${isOpen(key) ? 'open' : ''}><summary>${ic('chev')}${name} · ${list.length}</summary>${list.map(t => row(stateIcon(t.status), title(t), [], t.agentId, 'short')).join('')}</details>` : '';
  const part = (is, lines) => of(is).map(t => row(t.status === 'running' ? spin(t.provider) : stateIcon(t.status), title(t), lines(t), t.agentId) + (['running', 'asking', 'failed'].includes(t.status) ? stepsHtml(t) : '') + (t.agentId ? helpers(t.agentId) : '')).join('');
  const html = group(L("Yanıtınızı bekliyor"), part(['asking'], t => [runsOn(taskRun(t))])) + group(L("Şu an çalışıyor"), part(['running'], t => [runsOn(taskRun(t)), now(S.agents.get(t.agentId))]) + leads)
    + group(L("Tamamlanamadı"), part(['failed'], t => [t.result])) + group(L("Sırada"), part(['pending', 'waiting'], t => [after(t)]))
    + over('over-done', L("Bitti"), of(['done']).reverse()) + over('over-skipped', L("İptal edildi"), of(['skipped']));
  return html ? `<div class="team">${html}</div>` : '';
}
const KINDS = [[L("Projeler"), c => c.work?.total > 1, 'list'], [L("Tek seferlik işler"), c => c.work && c.work.total <= 1, 'check'], [L("Sohbetler"), c => !c.work, 'circle']];
function threadHtml(c) {
  const w = c.work, open = S.conv?.id === c.id, wait = live(c) && c.status !== 'running', kind = KINDS.find(([, is]) => is(c));
  const icon = c.status === 'running' ? '<span class="spin"></span>' : wait ? '<span class="dot wait"></span>' : ic(c.status === 'interrupted' ? 'dash' : kind[2]);
  const bar = w?.total > 1 ? `${w.done < w.total || live(c) ? `<span class="prog"><i style="width:${Math.round(100 * w.done / w.total)}%"></i></span>` : ''}<span class="meta">${w.done === w.total ? L("Tüm görevler bitti") : L("{0} / {1} görev bitti", w.done, w.total)}${c.status === 'interrupted' ? ' · ' + L("Yarım kaldı") : ''}</span>` : '';
  const line = wait || !(w?.total > 1) ? `<span class="meta clip">${esc(statusLine(c))}</span>` : '';
  return `<button class="thread" data-act="conv" data-id="${c.id}" aria-current="${open}"><span class="s" data-s="${wait ? 'asking' : ''}">${icon}</span><span class="clip">${esc(w?.total > 1 ? w.title : c.title)}</span><time>${ago(c.updatedAt)}</time>${bar}${line}</button>${open ? teamHtml(c) : ''}`;
}
function drawThreads(p) {
  const q = S.query.toLocaleLowerCase(uiLocale), all = S.conversations.filter(c => c.projectId === p.id && (!q || [c.title, c.work?.title, c.last].join(' ').toLocaleLowerCase(uiLocale).includes(q))).sort((a, b) => b.updatedAt.localeCompare(a.updatedAt));
  const groups = [[L("Sizi bekliyor"), c => ['approval', 'question'].includes(c.status)], [L("Şu an"), c => c.status === 'running'], ...KINDS.map(([name, is]) => [name, c => !live(c) && is(c)])];
  if (!$('threadList')) put('threads', `<label class="find">${ic('search')}<input dir="auto" type="text" id="threadFind" placeholder="${L("İşlerde ara")}" aria-label="${L("İşlerde ara")}"></label><div id="threadList"></div>`, 'frame');
  const html = groups.map(([name, is]) => { const list = all.filter(is); return list.length ? `<h2>${name}</h2>` + list.map(threadHtml).join('') : ''; }).join('')
    || (q ? `<p class="dim small">${L("Eşleşen iş yok.")}</p>` : empty('list', L("Bu projede henüz iş yok"), L("Yazdığınız her istek burada bir iş olarak görünür.")));
  if (S.threadHtml !== html || !$('threadList').innerHTML) { S.threadHtml = html; $('threadList').innerHTML = html; }
}
$('panel').addEventListener('click', e => { const d = e.target.closest('summary')?.parentElement; if (d?.dataset.key) S.toggled.set(d.dataset.key, !d.open); });

// ---- context ----
const size = n => n < 1024 ? n + ' B' : n < 1048576 ? Math.round(n / 1024) + ' KB' : (n / 1048576).toLocaleString(uiLocale, { maximumFractionDigits: 1 }) + ' MB';
const ext = n => n.includes('.') ? n.split('.').pop().toLowerCase() : '', isImage = n => ['png', 'jpg', 'jpeg', 'gif', 'webp', 'svg'].includes(ext(n)), viewable = n => isImage(n) || ['html', 'htm', 'md', 'txt', 'csv'].includes(ext(n));
async function viewUrl(p, path) { const k = S.keys[p.id] ??= await api('POST', `/api/projects/${p.id}/view-key`); return `/view/${k}/${path.split('/').map(encodeURIComponent).join('/')}`; }
let filesFor = '';
async function drawContext(p) {
  const want = [p.id, S.dir, S.fileQuery ?? '', S.fileStamp].join('|');
  if (filesFor !== want) {
    filesFor = want;
    if (S.dirProject !== p.id) { S.dirProject = p.id; S.dir = ''; S.fileQuery = null; }
    try { S.files = await api('GET', `/api/projects/${p.id}/files?path=${encodeURIComponent(S.dir)}&q=${encodeURIComponent(S.fileQuery ?? '')}`); await viewUrl(p, ''); } catch (x) { S.files = []; toast(x.message); }
    if (S.tab !== 'context' || project()?.id !== p.id) { filesFor = ''; return; }
  }
  const row = (f, pinned) => `<div class="frow" draggable="${!f.dir}" data-path="${esc(f.path)}" ${f.dir ? 'data-dir' : ''}><button data-act="${f.dir ? 'dir' : 'file'}">${f.dir ? ic('folder') : isImage(f.name) && f.size < 5e6 ? `<img loading="lazy" alt="" src="/view/${S.keys[p.id]}/${esc(f.path.split('/').map(encodeURIComponent).join('/'))}">` : ic('file')}<span class="clip">${esc(S.fileQuery || pinned ? f.path : f.name)}</span></button><span class="meta">${f.dir || pinned ? '' : size(f.size)}</span><time>${pinned ? '' : ago(f.modified)}</time><button class="icon" data-act="fmenu" aria-label="${esc(f.name)} ${L("menüsü")}" aria-haspopup="menu">${ic('dots')}</button></div>`;
  const parts = S.dir ? S.dir.split('/') : [];
  const html = `<button class="note" data-act="instructions"><b>${L("Talimatlar")}</b><span class="clip3">${p.instructions ? esc(p.instructions) : L("Ajanların bu projede uyacağı kuralları yazın.")}</span></button>
    <button class="note" data-act="memory"><b>${L("Hafıza")}${p.memory.length ? ` · ${p.memory.length}` : ''}</b><span class="clip3">${p.memory.length ? esc(p.memory.at(-1).text) : L("Ajanların öğrendikleri burada birikir, yeni sohbetlerde de hatırlarlar.")}</span></button>
    <h2>${L("Sabitlenenler")}</h2><div id="pins" class="${p.pinned.length ? '' : 'none'}">${p.pinned.map(x => row({ path: x, name: x.split('/').pop() }, true)).join('') || L("Bir dosyayı buraya sürükleyin. Ajanlar sabitlediklerinize öncelik verir.")}</div>
    <div class="fhead"><h2 class="clip" dir="ltr"><button data-act="up" data-path="">${esc(p.name)}</button>${parts.map((x, i) => ` / <button data-act="up" data-path="${esc(parts.slice(0, i + 1).join('/'))}">${esc(x)}</button>`).join('')}</h2><button class="icon" data-act="fsearch" data-tip="${L("Dosya ara")}" aria-label="${L("Dosya ara")}">${ic('search')}</button><button class="icon" data-act="frefresh" data-tip="${L("Yenile")}" aria-label="${L("Yenile")}">${ic('refresh')}</button></div>
    ${S.fileQuery === null ? '' : `<label class="find">${ic('search')}<input dir="auto" type="text" id="fileFind" value="${esc(S.fileQuery)}" placeholder="${L("Dosyalarda ara")}" aria-label="${L("Dosyalarda ara")}"></label>`}
    <div>${(S.files ?? []).map(f => row(f)).join('') || `<p class="dim small">${S.fileQuery ? L("Eşleşen dosya yok.") : L("Klasör boş.")}</p>`}</div>`;
  const at = $('fileFind')?.selectionStart, typing = document.activeElement?.id === 'fileFind';
  if (put('context', html) && typing && $('fileFind')) { $('fileFind').focus(); $('fileFind').setSelectionRange(at, at); }
}
function instructionsDialog(p) {
  dialog(`<header><h2>${L("Talimatlar")}</h2>${closeBtn}</header><p class="dim small">${L("Her ajan işe başlarken bunu okur.")}</p><textarea dir="auto" id="insText" class="box" rows="12" maxlength="20000" aria-label="${L("Talimatlar")}" placeholder="${L("Örneğin: Arayüz metinleri Türkçe olsun. Yeni paket eklemeden önce sor.")}">${esc(p.instructions)}</textarea><div class="acts"><button class="btn" data-act="close">${L("Vazgeç")}</button><button class="btn main" data-act="save">${L("Kaydet")}</button></div>`,
    { async save() { await api('PATCH', '/api/projects/' + p.id, { instructions: $('insText').value }); dlg.close(); } }, 'mid');
}
async function contentHtml(p, path) {
  const n = path.split('/').pop();
  if (isImage(n)) return `<div class="scroll shot"><img alt="${esc(n)}" src="${esc(await viewUrl(p, path))}"></div>`;
  if (['html', 'htm'].includes(ext(n))) return `<iframe class="page" sandbox="allow-scripts" title="${esc(n)}" src="${esc(await viewUrl(p, path))}"></iframe>`;
  const { text } = await api('GET', `/api/projects/${p.id}/text?path=${encodeURIComponent(path)}`);
  return text === null ? `<p class="dim">${L("Bu dosya metin değil, içeriği gösterilemiyor.")}</p>` : ext(n) === 'md' ? `<div class="scroll">${md(text)}</div>` : `<div class="scroll"><pre class="plain">${esc(text)}</pre></div>`;
}
async function fileDialog(p, path) { dialog(`<header><h2 class="clip">${esc(path)}</h2>${closeBtn}</header>${await contentHtml(p, path)}`, {}, 'wide'); }
const pinFile = (p, path, on) => api('PATCH', '/api/projects/' + p.id, { pinned: on ? [...p.pinned.filter(x => x !== path), path] : p.pinned.filter(x => x !== path) });
function fileMenu(p, path, dir, anchor) {
  const pinned = p.pinned.includes(path);
  openMenu(anchor, () => [{ icon: dir ? 'folder' : 'file', label: L("Aç"), act: async () => { if (!dir) return fileDialog(p, path); S.dir = path; S.fileQuery = null; drawPanel(); } }, ...(dir ? [] : [{ icon: 'pin', label: pinned ? L("Sabitlemeyi kaldır") : L("Sabitle"), act: () => pinFile(p, path, !pinned) }]),
    ...(!dir && viewable(path) ? [{ icon: 'star', label: L("Özel görünümde göster"), act: () => pinView(p, path) }] : []),
    '<hr>', ...pathItems(p, path)], 'end');
}

// ---- scheduled ----
const when = s => `${!s.days.length || s.days.length === 7 ? L("Her gün") : s.days.join() === '1,2,3,4,5' ? L("Hafta içi") : DAYS.filter(([d]) => s.days.includes(d)).map(([, n]) => n).join(', ')} ${s.time}`;
const day = iso => { const d = new Date(iso), n = new Date(); n.setHours(0, 0, 0, 0); const k = Math.floor((d - n) / 864e5), t = d.toLocaleTimeString(uiLocale, { hour: '2-digit', minute: '2-digit' }); return (k <= 0 ? L("bugün") : k === 1 ? L("yarın") : d.toLocaleDateString(uiLocale, { weekday: 'long' })) + ' ' + t; };
function drawScheduled(p) {
  const list = S.schedules.filter(s => s.projectId === p.id);
  put('scheduled', list.length ? `<div class="fhead"><h2>${L("Zamanlanmış işler")}</h2><button class="icon" data-act="newSchedule" data-tip="${L("Zamanlanmış iş ekle")}" aria-label="${L("Zamanlanmış iş ekle")}">${ic('plus')}</button></div>` + list.map(s => `<div class="set1" data-schedule="${s.id}"><div><button class="link" data-act="editSchedule">${esc(s.title)}</button><div class="sub">${esc(when(s))}${s.enabled && s.nextAt ? (L(", sıradaki") + " ") + esc(day(s.nextAt)) : ''}</div></div><button class="icon" data-act="smenu" aria-label="${esc(s.title)} ${L("menüsü")}" aria-haspopup="menu">${ic('dots')}</button><input type="checkbox" class="switch" role="switch" data-act="toggleSchedule" aria-label="${esc(s.title)}" ${s.enabled ? 'checked' : ''}></div>`).join('') + `<p class="dim small">${L("Uygulama kapalıyken gelen iş, uygulama açılınca başlar.")}</p>`
    : empty('clock', L("Zamanlanmış iş yok"), L("Sohbette isteyin ya da buradan ekleyin. Örneğin her sabah bir özet ya da haftalık bir rapor."), `<button class="btn" data-act="newSchedule">${L("Ekle")}</button>`));
}
function scheduleDialog(p, s) {
  const x = s ?? { title: '', request: '', days: [1, 2, 3, 4, 5], time: '09:00', auto: false }, days = x.days.length ? x.days : DAYS.map(([d]) => d);
  dialog(`<header><h2>${s ? L("Zamanlanmış işi düzenle") : L("Zamanlanmış iş")}</h2>${closeBtn}</header><label class="field">${L("Ne yapılsın?")}<textarea dir="auto" id="sReq" class="box" rows="4" placeholder="${L("Örneğin: Dünden beri değişen dosyaları özetle.")}">${esc(x.request)}</textarea></label>
    <label class="field">${L("Ad")}<input dir="auto" type="text" id="sTitle" maxlength="60" value="${esc(x.title)}"></label>
    <div class="field">${L("Günler")}<div class="days">${DAYS.map(([d, n]) => `<label><input type="checkbox" value="${d}" ${days.includes(d) ? 'checked' : ''}><span>${n}</span></label>`).join('')}</div></div><label class="field">${L("Saat")}<input type="time" id="sTime" value="${esc(x.time)}"></label>
    <div class="set1"><div>${L("Planı sormadan başlat")}<div class="sub">${L("Kapalıysa dosya değiştirecek işler onayınızı bekler.")}</div></div><input type="checkbox" class="switch" role="switch" id="sAuto" aria-label="${L("Planı sormadan başlat")}" ${x.auto ? 'checked' : ''}></div>
    <div class="acts"><button class="btn" data-act="close">${L("Vazgeç")}</button><button class="btn main" data-act="save">${L("Kaydet")}</button></div>`, {
    async save() {
      const on = [...dlg.querySelectorAll('.days input:checked')].map(i => +i.value); if (!on.length) throw new Error(L("En az bir gün seçin."));
      await api('PUT', '/api/schedules', { ...(s ?? {}), projectId: p.id, title: $('sTitle').value, request: $('sReq').value, time: $('sTime').value, days: on.length === 7 ? [] : on, auto: $('sAuto').checked, enabled: s?.enabled ?? true }); dlg.close();
    },
  });
  $('sReq').focus();
}
const scheduleMenu = (p, s, b) => openMenu(b, () => [{ icon: 'play', label: L("Şimdi başlat"), act: () => runSchedule(s) }, ...(S.conversations.some(c => c.id === s.lastConversationId) ? [{ icon: 'open', label: L("Son çalışmayı aç"), act: () => openConv(s.lastConversationId) }] : []),
    { icon: 'pen', label: L("Düzenle"), act: () => scheduleDialog(p, s) }, { icon: 'trash', label: L("Sil"), danger: true, act: () => confirmDialog(L("Zamanlanmış iş silinsin mi?"), L("Önceki çalışmaların sohbetleri kalır."), L("Sil"), () => api('DELETE', '/api/schedules/' + s.id)) }], 'end');
const runSchedule = async s => openConv(await api('POST', `/api/schedules/${s.id}/run`));

// ---- pinned pages ----
async function pinView(p, path) { await api('POST', `/api/projects/${p.id}/views`, { path }); S.viewId = null; if (!S.tabs.includes('view')) setTabs([...S.tabs, 'view']); selectTab('view'); }
function openDoc(p, path) {
  S.doc = { project: p.id, path };
  if (!S.tabs.includes('view')) setTabs([...S.tabs, 'view']);
  S.tab = 'view'; shownPanel.view = null; setPanel(true);
}
async function drawView(p) {
  if (S.doc?.project === p.id) {
    const { path } = S.doc, key = [p.id, 'doc', path, S.fileStamp].join('|');
    if (shownPanel.view === key) return;
    shownPanel.view = key;
    let body; try { body = await contentHtml(p, path); } catch (x) { body = `<p class="dim" style="padding:0 18px">${esc(x.message)}</p>`; }
    if (shownPanel.view !== key) return;
    const button = (act, icon, label) => `<button class="icon" data-act="${act}" data-tip="${label}" aria-label="${label}">${ic(icon)}</button>`;
    return void ($('tab-view').innerHTML = `<div class="fhead"><b class="clip" dir="ltr" title="${esc(path)}">${esc(path.split('/').pop())}</b><span class="grow"></span>${button('docPin', 'star', L("Sabitle"))}${button('docShow', 'folder', L("Klasörde göster"))}${button('frefresh', 'refresh', L("Yenile"))}${button('docClose', 'x', L("Kapat"))}</div>${body}`);
  }
  const v = p.views.find(v => v.id === S.viewId) ?? p.views[0];
  if (!v) return void put('view', empty('star', L("Burada henüz bir şey yok"), L("Bir dosyayı sabitleyin ya da ajanlardan bir pano, kontrol listesi veya rapor isteyin."), `<button class="btn" data-act="pickView">${L("Dosya sabitle")}</button><button class="btn" data-act="askView">${L("Ajanlardan iste")}</button>`));
  const key = [p.id, v.id, v.title, S.fileStamp, p.views.length].join('|');
  if (shownPanel.view === key) return;
  shownPanel.view = key;
  let body; try { body = await contentHtml(p, v.path); } catch (x) { body = `<p class="dim" style="padding:0 18px">${esc(x.message)}</p>`; }
  if (shownPanel.view !== key) return;
  $('tab-view').innerHTML = `<div class="fhead"><button class="quiet" data-act="views" aria-haspopup="menu"><span class="clip">${esc(v.title)}</span>${ic('down')}</button><span class="grow"></span><button class="icon" data-act="frefresh" data-tip="${L("Yenile")}" aria-label="${L("Yenile")}">${ic('refresh')}</button><button class="icon" data-act="unview" data-id="${v.id}" data-tip="${L("Buradan kaldır")}" aria-label="${L("Buradan kaldır")}">${ic('x')}</button></div>${body}`;
}
async function pickView(p, anchor) {
  const files = (await api('GET', `/api/projects/${p.id}/files?q=.`)).filter(f => viewable(f.name)).slice(0, 12);
  if (!files.length) return toast(L("Projede gösterilebilecek bir dosya yok."));
  openMenu(anchor, () => files.map(f => ({ icon: isImage(f.name) ? 'star' : 'file', label: f.name, sub: f.path === f.name ? '' : f.path, act: () => pinView(p, f.path) })));
}

// ---- wiring ----
const selectTab = t => { S.tab = t; pref('tab', t); drawPanel(); };
const setTabs = t => { S.tabs = Object.keys(TABS).filter(k => t.includes(k)); pref('tabs', S.tabs.join('.')); drawPanel(); };
const setPanel = on => { S.panel = on; if (!on) S.wide = false; pref('panel', on ? '1' : ''); drawPanel(); };
$('panelClose').innerHTML = ic('panel'); $('tabAdd').innerHTML = ic('plus');
$('panelBtn').onclick = () => setPanel(true); $('panelClose').onclick = () => { hideTip(); setPanel(false); };
$('panelWide').onclick = () => { hideTip(); S.wide = !S.wide; drawPanel(); };
$('tabList').onclick = e => { const t = e.target.closest('[data-tab]')?.dataset.tab; if (t) { hideTip(); selectTab(t); } };
$('tabAdd').onclick = e => openMenu(e.currentTarget, () => Object.entries(TABS).map(([k, [l, i]]) => ({ icon: i, label: l, on: S.tabs.includes(k), act: () => {
  if (!S.tabs.includes(k)) { setTabs([...S.tabs, k]); selectTab(k); } else if (S.tabs.length > 1) setTabs(S.tabs.filter(t => t !== k));
} })));
$('panel').addEventListener('input', e => {
  if (e.target.id === 'threadFind') { S.query = e.target.value.trim(); drawPanel(); }
  if (e.target.id === 'fileFind') { S.fileQuery = e.target.value; clearTimeout(S.findTimer); S.findTimer = setTimeout(drawPanel, 200); }
});
$('panel').addEventListener('click', run(async e => {
  const b = e.target.closest('[data-act]'), act = b?.dataset.act, p = project(); if (!act) return;
  const path = b.closest('.frow')?.dataset.path, s = S.schedules.find(x => x.id === b.closest('[data-schedule]')?.dataset.schedule);
  if (act === 'log') await openLog(b);
  if (/^g[A-Z]/.test(act)) await repoAct(act, b);
  const m = S.conv?.messages.find(x => x.id === b.closest('[data-msg]')?.dataset.msg), f = m?.changes.files[b.closest('.file')?.dataset.i];
  if (act === 'diff') await diffDialog(m, f);
  if (act === 'undo' || act === 'redo') applyDialog(m, act === 'undo', f ? [f] : m.changes.files.filter(x => x.undone === (act === 'redo')));
  if (act === 'conv') { S.wide = false; await openConv(b.dataset.id); }
  if (act === 'instructions') instructionsDialog(p);
  if (act === 'memory') memoryDialog(p.id);
  if (act === 'dir') { S.dir = path; S.fileQuery = null; drawPanel(); }
  if (act === 'up') { S.dir = b.dataset.path; S.fileQuery = null; drawPanel(); }
  if (act === 'file') await fileDialog(p, path);
  if (act === 'fmenu') fileMenu(p, path, 'dir' in b.closest('.frow').dataset, b);
  if (act === 'fsearch') { S.fileQuery = S.fileQuery === null ? '' : null; await drawContext(p); $('fileFind')?.focus(); }
  if (act === 'frefresh') { S.fileStamp++; drawPanel(); }
  if (act === 'newSchedule') scheduleDialog(p);
  if (act === 'editSchedule') scheduleDialog(p, s);
  if (act === 'toggleSchedule') await api('PUT', '/api/schedules', { ...s, enabled: b.checked });
  if (act === 'smenu') scheduleMenu(p, s, b);
  if (act === 'pickView') await pickView(p, b);
  if (act === 'askView') { S.wide = false; fresh(p.id); $('input').value = (L("Bu proje için özel görünümde gösterilecek bir sayfa hazırla:") + " "); $('input').dispatchEvent(new Event('input')); $('input').focus(); }
  if (act === 'views') openMenu(b, () => [...p.views.map(v => ({ icon: 'star', label: v.title, on: v.id === (S.viewId ?? p.views[0].id), act: () => { S.viewId = v.id; drawPanel(); } })), '<hr>', { icon: 'plus', label: L("Başka dosya sabitle"), act: () => pickView(p, $('tabAdd')) }]);
  if (act === 'docClose') { S.doc = null; shownPanel.view = null; drawPanel(); }
  if (act === 'docShow') await reveal(p, S.doc.path);
  if (act === 'docPin') { const { path } = S.doc; S.doc = null; await pinView(p, path); }
  if (act === 'unview') { S.viewId = null; await api('DELETE', `/api/projects/${p.id}/views/${b.dataset.id}`); }
}));
$('panel').addEventListener('dragstart', e => { const f = e.target.closest?.('.frow'); if (f) { e.dataTransfer.setData('text/x-file', f.dataset.path); e.dataTransfer.effectAllowed = 'copy'; } });
$('panel').addEventListener('dragover', e => { const z = e.target.closest('#pins'); if (z && e.dataTransfer.types.includes('text/x-file')) { e.preventDefault(); z.classList.add('over'); } else $('pins')?.classList.remove('over'); });
$('panel').addEventListener('drop', run(async e => { const f = e.dataTransfer.getData('text/x-file'); $('pins')?.classList.remove('over'); if (e.target.closest('#pins') && f) { e.preventDefault(); await pinFile(project(), f, true); } }));
setInterval(() => { if (S.panel && !menuFor) { S.threadHtml = null; drawPanel(); } }, 60000);
connect();

// Office mode keeps the normal chat, including approval controls, beside the simulation.
const studio = $('studio');
const officeBtn = $('officeBtn');
async function selectAgent(id) {
  const agent = S.agents.get(id), conv = agent && S.conversations.find(c => c.run === agent.runId), member = memberOf(id);
  if (conv && S.conv?.id !== conv.id && !$('input').value.trim()) await openConv(conv.id);
  await logDialog(id, member ? pname(member) : agent?.name ?? id);
}
const activeAccounts = () => S.accounts.filter(a => a.active && a.status === 'ready');
let teamKey = '';
function drawOfficeQuota() {
  const box = $('officeQuota'); if (!box) return;
  put2(box, activeAccounts().map(a => { const n = quota(a).tight; return `<span class="quota" tabindex="0" data-tip="${esc(accountTip(a))}">${mark(a.provider)}${n == null ? L("bilinmiyor") : ringHtml(a)}</span>`; }).join(''));
  const team = activeAccounts().map(a => ({ provider: a.provider, name: personOf(null, a.provider).name, rank: RANK.lead, model: S.settings.leadModel?.[a.provider] || '', effort: S.settings.leadEffort?.[a.provider] || '', account: a.label, fast: !!S.settings.fast })), key = JSON.stringify(team), sim = $('scene')?.contentWindow?.officeSim;
  if (sim && teamKey !== key) { teamKey = key; sim.setMembers(team); }
}

function officeMode(on) {
  S.office = on;
  S.wide = false;
  document.body.classList.toggle('officeMode', on);
  officeBtn.setAttribute('aria-pressed', String(on));
  studio.hidden = !on;
  studio.replaceChildren();
  teamKey = '';
  if (on) {
    studio.innerHTML = `<header>${ic('office')}<b>${L("Ofis")}</b><span id="officeQuota"></span><span class="grow"></span><button class="quiet" id="whip" data-tip="${L("Şaklatınca hızlı mod açılır")}">${ic('whip')}${L("Kırbaç")}</button><button class="quiet" id="backChat">${L("Sohbete dön")}</button></header>
      <iframe id="scene" title="${L("Ajan ofisi")}"></iframe>
      <div class="dim" id="officeHint">${L("Birine tıklayın: adımlarını görün, soru sorun.")}</div>`;
    $('backChat').onclick = () => officeMode(false);
    const frame = $('scene');
    $('whip').onclick = run(async () => {
      frame.contentWindow.officeSim?.crack();
      if (S.settings.fast) toast(L("Hızlı mod zaten açık.")); else await setFast(true);
    });
    frame.onload = () => {
      if (!S.office || !frame.isConnected) return;
      const sim = frame.contentWindow.officeSim;
      if (!sim) return;
      frame.contentWindow.officeModel = m => [[accountOf(m), m.model && mname(m.provider, m.model)], [effortLabel(m.effort), m.fast && 'Fast']];
      sim.on('select', id => { if (id && S.member !== id) selectAgent(id).catch(e => toast(e.message)); });
      drawOfficeQuota();
    };
    frame.src = '/office/index.html';
    drawOfficeQuota();
    const current = S.conversations.find(c => live(c) && c.projectId === S.projectId);
    if (!S.conv && current && !$('input').value.trim()) openConv(current.id).catch(e => toast(e.message));
  }
  drawTop();
}
officeBtn.onclick = () => officeMode(!S.office);

// One choice for all the work of a provider: the debate, the tasks and the review. "mixed" means that Settings holds different ones.
const TIERS = ['light', 'standard', 'strong'];
function chosen(p) {
  const s = S.settings, one = v => new Set(v).size === 1 ? v[0] : 'mixed';
  return { model: one([s.leadModel[p] || '', ...TIERS.map(t => s.tierModel[p + ':' + t] || '')]), effort: one([s.leadEffort[p] || '', s.taskEffort?.[p] || '']) };
}
function drawEffort() {
  const on = onTeam();
  $('effortBtn').hidden = !on.length;
  $('effortBtn').dataset.tip = L("Model ve efor");
  $('effortBtn').setAttribute('aria-label', L("Model ve efor"));
  $('effortBtn').innerHTML = on.map(p => {
    const c = chosen(p), model = c.model === 'mixed' ? L("Özel") : c.model && mname(p, c.model), effort = c.effort === 'mixed' ? L("Özel") : effortLabel(c.effort);
    return mark(p) + `<span class="clip">${esc([...new Set([model, effort])].filter(Boolean).join(' · ') || L("Otomatik"))}</span>`;
  }).join('') + ic('down');
}
$('effortBtn').onclick = e => openMenu(e.currentTarget, () => [`<div class="models" role="group" aria-label="${L("Model ve efor")}">${onTeam().map(p => {
  const c = chosen(p), opt = (v, label, cur) => `<option value="${esc(v)}" ${v === cur ? 'selected' : ''} ${v === 'mixed' ? 'disabled' : ''}>${esc(label)}</option>`;
  const models = (S.models[p]?.models ?? []).map(m => [m.id, mname(p, m.id)]), efforts = supportedEfforts(p, c.model).map(x => [x, effortLabel(x)]);
  for (const [list, cur, name] of [[models, c.model, x => mname(p, x)], [efforts, c.effort, effortLabel]]) {
    if (cur === 'mixed') list.unshift(['mixed', L("Özel")]); else if (cur && !list.some(([v]) => v === cur)) list.push([cur, name(cur)]);
    list.unshift(['', L("Otomatik")]);
  }
  return `<div data-provider="${esc(p)}"><span class="who">${mark(p)}${esc(pname(p))}</span><select data-set="model" aria-label="${esc(pname(p))}, ${L("Model")}">${models.map(([v, l]) => opt(v, l, c.model)).join('')}</select><select data-set="effort" aria-label="${esc(pname(p))}, ${L("Efor")}">${efforts.map(([v, l]) => opt(v, l, c.effort)).join('')}</select></div>`;
}).join('')}<p>${L("Otomatikte her görevin modelini ve eforunu plan seçer. Yüksek efor daha çok kota harcar. Süren görevler değişmez, sonrakiler yeni ayarla başlar.")}</p></div>`], 'up');
$('menu').addEventListener('change', run(async e => {
  const kind = e.target.dataset.set, p = e.target.closest('[data-provider]')?.dataset.provider; if (!kind || !p) return;
  const s = structuredClone(S.settings), v = e.target.value, set = (box, k, x) => { if (x) box[k] = x; else delete box[k]; };
  s.taskEffort ??= {};
  if (kind === 'model') {
    set(s.leadModel, p, v); for (const t of TIERS) set(s.tierModel, p + ':' + t, v);
    // An effort that the new model does not have goes back to automatic.
    const known = supportedEfforts(p, v);
    for (const box of [s.leadEffort, s.taskEffort]) if (box[p] && !known.includes(box[p])) delete box[p];
  } else { set(s.leadEffort, p, v); set(s.taskEffort, p, v); }
  try { await api('PUT', '/api/settings', s); S.settings = s; drawTop(); drawLog(); }
  finally { menuFor?.draw(); }
}));

function installResize(element, variable, key, end) {
  const handle = document.createElement('div');
  handle.className = 'grip';
  handle.tabIndex = 0;
  handle.setAttribute('role', 'separator');
  handle.setAttribute('aria-orientation', 'vertical');
  handle.setAttribute('aria-label', L("Panel genişliği"));
  handle.setAttribute('aria-valuemin', '190');
  element.append(handle);
  const sign = () => (document.documentElement.dir === 'rtl' ? -1 : 1) * (end ? -1 : 1);
  function resize(width) {
    const size = Math.round(Math.max(190, Math.min(innerWidth * .72, width)));
    document.body.style.setProperty(variable, size + 'px');
    handle.setAttribute('aria-valuenow', size);
    pref(key, String(size));
  }
  handle.setAttribute('aria-valuenow', element.offsetWidth || 190);
  handle.setAttribute('aria-valuemax', Math.round(innerWidth * .72));
  if (+pref(key)) resize(+pref(key));
  handle.onpointerdown = e => {
    const x = e.clientX, initial = element.getBoundingClientRect().width;
    handle.setPointerCapture(e.pointerId);
    handle.onpointermove = m => resize(initial + sign() * (m.clientX - x));
    handle.onlostpointercapture = () => handle.onpointermove = null;
  };
  handle.onkeydown = e => {
    if (!['ArrowLeft','ArrowRight'].includes(e.key)) return;
    e.preventDefault();
    resize(element.offsetWidth + sign() * (e.key === 'ArrowRight' ? 16 : -16));
  };
  handle.ondblclick = () => { document.body.style.removeProperty(variable); pref(key, ''); };
}
installResize($('side'), '--navSize', 'navSize', false);
installResize($('panel'), '--panelSize', 'panelSize', true);
installResize(document.querySelector('main'), '--chatSize', 'chatSize', true);
