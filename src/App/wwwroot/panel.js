'use strict';
// The project panel: chats by state, context, scheduled work, pinned pages and the office.
const TABS = { threads: ['İşler', 'list'], context: ['Bağlam', 'book'], scheduled: ['Zamanlanmış', 'clock'], view: ['Özel görünüm', 'star'], office: ['Ofis', 'office'] };
const DAYS = [[1, 'Pzt'], [2, 'Sal'], [3, 'Çar'], [4, 'Per'], [5, 'Cum'], [6, 'Cmt'], [0, 'Paz']];
S.tabs = (pref('tabs') || Object.keys(TABS).join('.')).split('.').filter(t => TABS[t]);
S.fileStamp = 0; S.dir = ''; S.query = ''; S.fileQuery = null; S.viewId = null; S.keys = {};
const shownPanel = {};
function put(tab, html, key = html) {
  if (shownPanel[tab] === key) return false;
  shownPanel[tab] = key; $('tab-' + tab).innerHTML = html; return true;
}
const ago = iso => {
  const m = Math.floor((Date.now() - Date.parse(iso)) / 6e4);
  return m < 1 ? 'şimdi' : m < 60 ? m + ' dk' : m < 1440 ? Math.floor(m / 60) + ' sa' : m < 10080 ? Math.floor(m / 1440) + ' gün' : new Date(iso).toLocaleDateString('tr-TR', { day: 'numeric', month: 'short' });
};
const empty = (icon, title, text, buttons = '') => `<div class="empty">${ic(icon)}<b>${title}</b>${text ? `<p>${text}</p>` : ''}${buttons ? `<div class="acts">${buttons}</div>` : ''}</div>`;

function drawPanel() {
  const p = project(), show = S.panel && !!p, cl = document.body.classList;
  if (!S.tabs.includes(S.tab)) S.tab = S.tabs[0];
  cl.toggle('panel', show); cl.toggle('wide', show && !!S.wide);
  $('panelBtn').hidden = show || !p; $('panelBtn').setAttribute('aria-expanded', show);
  if (!show) { $('tab-office').innerHTML = ''; return; }
  const tabs = S.tabs.map(t => `<button role="tab" data-tab="${t}" data-tip="${TABS[t][0]}" aria-label="${TABS[t][0]}" aria-selected="${t === S.tab}">${ic(TABS[t][1])}<span>${TABS[t][0]}</span></button>`).join('');
  if ($('tabList').dataset.key !== tabs) { $('tabList').innerHTML = tabs; $('tabList').dataset.key = tabs; }
  $('panelWide').innerHTML = ic(S.wide ? 'narrow' : 'wide'); $('panelWide').dataset.tip = S.wide ? 'Paneli küçült' : 'Paneli genişlet'; $('panelWide').setAttribute('aria-label', $('panelWide').dataset.tip);
  for (const t in TABS) $('tab-' + t).hidden = t !== S.tab;
  // The office stops when it is not on screen.
  const frame = $('tab-office').querySelector('iframe');
  if (S.tab !== 'office') frame?.remove(); else if (!frame) $('tab-office').innerHTML = S.hasOffice ? '<iframe src="/office/index.html" title="Ajan ofisi"></iframe>' : empty('office', 'Ofis bu sürümde yok', '');
  ({ threads: drawThreads, context: drawContext, scheduled: drawScheduled, view: drawView })[S.tab]?.(p);
}

// ---- chats ----
function statusLine(c) {
  if (c.status === 'approval') return 'Plan onayınızı bekliyor';
  if (c.status === 'question') return c.last || 'Yanıtınızı bekliyor';
  if (c.status !== 'running') return (c.status === 'interrupted' ? 'Yarım kaldı. ' : '') + (c.last ?? '');
  const act = [...S.agents.values()].filter(a => a.runId === c.run && ['thinking', 'debating', 'coding', 'reviewing'].includes(a.state)).sort((a, b) => a.ts < b.ts ? 1 : -1)[0];
  return act ? `${act.name}: ${act.text || 'çalışıyor'}` : S.runs.get(c.run)?.text ?? 'Başlıyor';
}
function teamHtml() {
  const pl = plan()?.plan, run = S.conversations.find(c => c.id === S.conv.id)?.run, agents = [...S.agents.values()].filter(a => a.runId === run);
  const row = (icon, title, text, id) => `<button class="agent" ${id ? `data-act="log" data-agent="${esc(id)}" data-name="${esc(title)}"` : 'disabled'}>${icon}<span>${esc(title)}</span>${text ? `<span class="meta">${esc(text)}</span>` : ''}</button>`;
  const lead = agents.filter(a => a.role !== 'worker').map(a => row(['idle', 'done', 'error'].includes(a.state) ? mark(a.provider) : `<span class="s" data-p="${esc(a.provider)}"><span class="spin"></span></span>`, a.name + (a.role === 'reviewer' ? ', denetim' : ''), a.text || { done: 'Bitirdi', error: 'Hata' }[a.state], a.agentId)).join('');
  const tasks = busy() || S.conv.status === 'interrupted' ? pl?.tasks.map(t => row(stateIcon(t.status), t.title, t.status === 'running' ? S.agents.get(t.agentId)?.text : TASK[t.status], t.agentId)).join('') ?? '' : '';
  return lead || tasks ? `<div class="team">${lead}${tasks}</div>` : '';
}
function drawThreads(p) {
  const q = S.query.toLocaleLowerCase('tr'), all = S.conversations.filter(c => c.projectId === p.id && (!q || (c.title + ' ' + (c.last ?? '')).toLocaleLowerCase('tr').includes(q))).sort((a, b) => b.updatedAt.localeCompare(a.updatedAt));
  const groups = [['Sizi bekliyor', c => ['approval', 'question'].includes(c.status)], ['Çalışıyor', c => c.status === 'running'], ['Boşta', c => !live(c)]];
  if (!$('threadList')) put('threads', `<label class="find">${ic('search')}<input type="text" id="threadFind" placeholder="İşlerde ara" aria-label="İşlerde ara"></label><div id="threadList"></div>`, 'frame');
  const html = groups.map(([name, is]) => {
    const list = all.filter(is); if (!list.length) return '';
    return `<h2>${name} · ${list.length}</h2>` + list.map(c => `<button class="thread" data-act="conv" data-id="${c.id}" aria-current="${S.conv?.id === c.id}"><span class="s" data-s="${live(c) && c.status !== 'running' ? 'asking' : ''}">${c.status === 'running' ? '<span class="spin"></span>' : live(c) ? '<span class="dot wait"></span>' : ic(c.status === 'interrupted' ? 'dash' : 'circle')}</span><span class="clip">${esc(c.title)}</span><time>${ago(c.updatedAt)}</time><span class="meta clip">${esc(statusLine(c))}</span></button>${S.conv?.id === c.id ? teamHtml() : ''}`).join('');
  }).join('') || (q ? '<p class="dim small">Eşleşen iş yok.</p>' : empty('list', 'Bu projede henüz iş yok', 'Yazdığınız her istek burada bir iş olarak görünür.'));
  if (S.threadHtml !== html || !$('threadList').innerHTML) { S.threadHtml = html; $('threadList').innerHTML = html; }
}

// ---- context ----
const size = n => n < 1024 ? n + ' B' : n < 1048576 ? Math.round(n / 1024) + ' KB' : (n / 1048576).toLocaleString('tr-TR', { maximumFractionDigits: 1 }) + ' MB';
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
  const row = (f, pinned) => `<div class="frow" draggable="${!f.dir}" data-path="${esc(f.path)}" ${f.dir ? 'data-dir' : ''}><button data-act="${f.dir ? 'dir' : 'file'}">${f.dir ? ic('folder') : isImage(f.name) && f.size < 5e6 ? `<img loading="lazy" alt="" src="/view/${S.keys[p.id]}/${esc(f.path.split('/').map(encodeURIComponent).join('/'))}">` : ic('file')}<span class="clip">${esc(S.fileQuery || pinned ? f.path : f.name)}</span></button><span class="meta">${f.dir || pinned ? '' : size(f.size)}</span><time>${pinned ? '' : ago(f.modified)}</time><button class="icon" data-act="fmenu" aria-label="${esc(f.name)} menüsü" aria-haspopup="menu">${ic('dots')}</button></div>`;
  const parts = S.dir ? S.dir.split('/') : [];
  const html = `<button class="note" data-act="instructions"><b>Talimatlar</b><span class="clip3">${p.instructions ? esc(p.instructions) : 'Ajanların bu projede uyacağı kuralları yazın.'}</span></button>
    <h2>Sabitlenenler</h2><div id="pins" class="${p.pinned.length ? '' : 'none'}">${p.pinned.map(x => row({ path: x, name: x.split('/').pop() }, true)).join('') || 'Bir dosyayı buraya sürükleyin. Ajanlar sabitlediklerinize öncelik verir.'}</div>
    <div class="fhead"><h2 class="clip"><button data-act="up" data-path="">${esc(p.name)}</button>${parts.map((x, i) => ` / <button data-act="up" data-path="${esc(parts.slice(0, i + 1).join('/'))}">${esc(x)}</button>`).join('')}</h2><button class="icon" data-act="fsearch" data-tip="Dosya ara" aria-label="Dosya ara">${ic('search')}</button><button class="icon" data-act="frefresh" data-tip="Yenile" aria-label="Yenile">${ic('refresh')}</button></div>
    ${S.fileQuery === null ? '' : `<label class="find">${ic('search')}<input type="text" id="fileFind" value="${esc(S.fileQuery)}" placeholder="Dosyalarda ara" aria-label="Dosyalarda ara"></label>`}
    <div>${(S.files ?? []).map(f => row(f)).join('') || `<p class="dim small">${S.fileQuery ? 'Eşleşen dosya yok.' : 'Klasör boş.'}</p>`}</div>`;
  const at = $('fileFind')?.selectionStart, typing = document.activeElement?.id === 'fileFind';
  if (put('context', html) && typing && $('fileFind')) { $('fileFind').focus(); $('fileFind').setSelectionRange(at, at); }
}
function instructionsDialog(p) {
  dialog(`<header><h2>Talimatlar</h2>${closeBtn}</header><p class="dim small">Her ajan işe başlarken bunu okur.</p><textarea id="insText" class="box" rows="12" maxlength="20000" aria-label="Talimatlar" placeholder="Örneğin: Arayüz metinleri Türkçe olsun. Yeni paket eklemeden önce sor.">${esc(p.instructions)}</textarea><div class="acts"><button class="btn" data-act="close">Vazgeç</button><button class="btn main" data-act="save">Kaydet</button></div>`,
    { async save() { await api('PATCH', '/api/projects/' + p.id, { instructions: $('insText').value }); dlg.close(); } }, 'mid');
}
async function contentHtml(p, path) {
  const n = path.split('/').pop();
  if (isImage(n)) return `<div class="scroll shot"><img alt="${esc(n)}" src="${esc(await viewUrl(p, path))}"></div>`;
  if (['html', 'htm'].includes(ext(n))) return `<iframe class="page" sandbox="allow-scripts" title="${esc(n)}" src="${esc(await viewUrl(p, path))}"></iframe>`;
  const { text } = await api('GET', `/api/projects/${p.id}/text?path=${encodeURIComponent(path)}`);
  return text === null ? '<p class="dim">Bu dosya metin değil, içeriği gösterilemiyor.</p>' : ext(n) === 'md' ? `<div class="scroll">${md(text)}</div>` : `<div class="scroll"><pre class="plain">${esc(text)}</pre></div>`;
}
async function fileDialog(p, path) { dialog(`<header><h2 class="clip">${esc(path)}</h2>${closeBtn}</header>${await contentHtml(p, path)}`, {}, 'wide'); }
const pinFile = (p, path, on) => api('PATCH', '/api/projects/' + p.id, { pinned: on ? [...p.pinned.filter(x => x !== path), path] : p.pinned.filter(x => x !== path) });
function fileMenu(p, path, dir, anchor) {
  const pinned = p.pinned.includes(path);
  openMenu(anchor, () => [...(dir ? [] : [{ icon: 'pin', label: pinned ? 'Sabitlemeyi kaldır' : 'Sabitle', act: () => pinFile(p, path, !pinned) }]),
    ...(!dir && viewable(path) ? [{ icon: 'star', label: 'Özel görünümde göster', act: () => pinView(p, path) }] : []),
    { icon: 'open', label: 'Klasörde göster', act: () => api('POST', `/api/projects/${p.id}/reveal`, { path }) }], 'end');
}

// ---- scheduled ----
const when = s => `${!s.days.length || s.days.length === 7 ? 'Her gün' : s.days.join() === '1,2,3,4,5' ? 'Hafta içi' : DAYS.filter(([d]) => s.days.includes(d)).map(([, n]) => n).join(', ')} ${s.time}`;
const day = iso => { const d = new Date(iso), n = new Date(); n.setHours(0, 0, 0, 0); const k = Math.floor((d - n) / 864e5), t = d.toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit' }); return (k <= 0 ? 'bugün' : k === 1 ? 'yarın' : d.toLocaleDateString('tr-TR', { weekday: 'long' })) + ' ' + t; };
function drawScheduled(p) {
  const list = S.schedules.filter(s => s.projectId === p.id);
  put('scheduled', list.length ? `<div class="fhead"><h2>Zamanlanmış işler</h2><button class="icon" data-act="newSchedule" data-tip="Zamanlanmış iş ekle" aria-label="Zamanlanmış iş ekle">${ic('plus')}</button></div>` + list.map(s => `<div class="set1" data-schedule="${s.id}"><div><button class="link" data-act="editSchedule">${esc(s.title)}</button><div class="sub">${esc(when(s))}${s.enabled && s.nextAt ? ', sıradaki ' + esc(day(s.nextAt)) : ''}</div></div><button class="icon" data-act="smenu" aria-label="${esc(s.title)} menüsü" aria-haspopup="menu">${ic('dots')}</button><input type="checkbox" class="switch" role="switch" data-act="toggleSchedule" aria-label="${esc(s.title)}" ${s.enabled ? 'checked' : ''}></div>`).join('') + '<p class="dim small">Uygulama kapalıyken gelen iş, uygulama açılınca başlar.</p>'
    : empty('clock', 'Zamanlanmış iş yok', 'Sohbette isteyin ya da buradan ekleyin. Örneğin her sabah bir özet ya da haftalık bir rapor.', '<button class="btn" data-act="newSchedule">Ekle</button>'));
}
function scheduleDialog(p, s) {
  const x = s ?? { title: '', request: '', days: [1, 2, 3, 4, 5], time: '09:00', auto: false }, days = x.days.length ? x.days : DAYS.map(([d]) => d);
  dialog(`<header><h2>${s ? 'Zamanlanmış işi düzenle' : 'Zamanlanmış iş'}</h2>${closeBtn}</header><label class="field">Ne yapılsın?<textarea id="sReq" class="box" rows="4" placeholder="Örneğin: Dünden beri değişen dosyaları özetle.">${esc(x.request)}</textarea></label>
    <label class="field">Ad<input type="text" id="sTitle" maxlength="60" value="${esc(x.title)}"></label>
    <div class="field">Günler<div class="days">${DAYS.map(([d, n]) => `<label><input type="checkbox" value="${d}" ${days.includes(d) ? 'checked' : ''}><span>${n}</span></label>`).join('')}</div></div><label class="field">Saat<input type="time" id="sTime" value="${esc(x.time)}"></label>
    <div class="set1"><div>Planı sormadan başlat<div class="sub">Kapalıysa dosya değiştirecek işler onayınızı bekler.</div></div><input type="checkbox" class="switch" role="switch" id="sAuto" aria-label="Planı sormadan başlat" ${x.auto ? 'checked' : ''}></div>
    <div class="acts"><button class="btn" data-act="close">Vazgeç</button><button class="btn main" data-act="save">Kaydet</button></div>`, {
    async save() {
      const on = [...dlg.querySelectorAll('.days input:checked')].map(i => +i.value); if (!on.length) throw new Error('En az bir gün seçin.');
      await api('PUT', '/api/schedules', { ...(s ?? {}), projectId: p.id, title: $('sTitle').value, request: $('sReq').value, time: $('sTime').value, days: on.length === 7 ? [] : on, auto: $('sAuto').checked, enabled: s?.enabled ?? true }); dlg.close();
    },
  });
  $('sReq').focus();
}
const runSchedule = async s => openConv(await api('POST', `/api/schedules/${s.id}/run`));

// ---- pinned pages ----
async function pinView(p, path) { await api('POST', `/api/projects/${p.id}/views`, { path }); S.viewId = null; if (!S.tabs.includes('view')) setTabs([...S.tabs, 'view']); selectTab('view'); }
async function drawView(p) {
  const v = p.views.find(v => v.id === S.viewId) ?? p.views[0];
  if (!v) return void put('view', empty('star', 'Burada henüz bir şey yok', 'Bir dosyayı sabitleyin ya da ajanlardan bir pano, kontrol listesi veya rapor isteyin.', '<button class="btn" data-act="pickView">Dosya sabitle</button><button class="btn" data-act="askView">Ajanlardan iste</button>'));
  const key = [p.id, v.id, v.title, S.fileStamp, p.views.length].join('|');
  if (shownPanel.view === key) return;
  shownPanel.view = key;
  let body; try { body = await contentHtml(p, v.path); } catch (x) { body = `<p class="dim" style="padding:0 18px">${esc(x.message)}</p>`; }
  if (shownPanel.view !== key) return;
  $('tab-view').innerHTML = `<div class="fhead"><button class="quiet" data-act="views" aria-haspopup="menu"><span class="clip">${esc(v.title)}</span>${ic('down')}</button><span class="grow"></span><button class="icon" data-act="frefresh" data-tip="Yenile" aria-label="Yenile">${ic('refresh')}</button><button class="icon" data-act="unview" data-id="${v.id}" data-tip="Buradan kaldır" aria-label="Buradan kaldır">${ic('x')}</button></div>${body}`;
}
async function pickView(p, anchor) {
  const files = (await api('GET', `/api/projects/${p.id}/files?q=.`)).filter(f => viewable(f.name)).slice(0, 12);
  if (!files.length) return toast('Projede gösterilebilecek bir dosya yok.');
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
  if (act === 'conv') { S.wide = false; await openConv(b.dataset.id); }
  if (act === 'instructions') instructionsDialog(p);
  if (act === 'dir') { S.dir = path; S.fileQuery = null; drawPanel(); }
  if (act === 'up') { S.dir = b.dataset.path; S.fileQuery = null; drawPanel(); }
  if (act === 'file') await fileDialog(p, path);
  if (act === 'fmenu') fileMenu(p, path, 'dir' in b.closest('.frow').dataset, b);
  if (act === 'fsearch') { S.fileQuery = S.fileQuery === null ? '' : null; await drawContext(p); $('fileFind')?.focus(); }
  if (act === 'frefresh') { S.fileStamp++; drawPanel(); }
  if (act === 'newSchedule') scheduleDialog(p);
  if (act === 'editSchedule') scheduleDialog(p, s);
  if (act === 'toggleSchedule') await api('PUT', '/api/schedules', { ...s, enabled: b.checked });
  if (act === 'smenu') openMenu(b, () => [{ icon: 'play', label: 'Şimdi başlat', act: () => runSchedule(s) }, ...(S.conversations.some(c => c.id === s.lastConversationId) ? [{ icon: 'open', label: 'Son çalışmayı aç', act: () => openConv(s.lastConversationId) }] : []),
    { icon: 'pen', label: 'Düzenle', act: () => scheduleDialog(p, s) }, { icon: 'trash', label: 'Sil', danger: true, act: () => confirmDialog('Zamanlanmış iş silinsin mi?', 'Önceki çalışmaların sohbetleri kalır.', 'Sil', () => api('DELETE', '/api/schedules/' + s.id)) }], 'end');
  if (act === 'pickView') await pickView(p, b);
  if (act === 'askView') { S.wide = false; fresh(p.id); $('input').value = 'Bu proje için özel görünümde gösterilecek bir sayfa hazırla: '; $('input').dispatchEvent(new Event('input')); $('input').focus(); }
  if (act === 'views') openMenu(b, () => [...p.views.map(v => ({ icon: 'star', label: v.title, on: v.id === (S.viewId ?? p.views[0].id), act: () => { S.viewId = v.id; drawPanel(); } })), '<hr>', { icon: 'plus', label: 'Başka dosya sabitle', act: () => pickView(p, $('tabAdd')) }]);
  if (act === 'unview') { S.viewId = null; await api('DELETE', `/api/projects/${p.id}/views/${b.dataset.id}`); }
}));
$('panel').addEventListener('dragstart', e => { const f = e.target.closest?.('.frow'); if (f) { e.dataTransfer.setData('text/x-file', f.dataset.path); e.dataTransfer.effectAllowed = 'copy'; } });
$('panel').addEventListener('dragover', e => { const z = e.target.closest('#pins'); if (z && e.dataTransfer.types.includes('text/x-file')) { e.preventDefault(); z.classList.add('over'); } else $('pins')?.classList.remove('over'); });
$('panel').addEventListener('drop', run(async e => { const f = e.dataTransfer.getData('text/x-file'); $('pins')?.classList.remove('over'); if (e.target.closest('#pins') && f) { e.preventDefault(); await pinFile(project(), f, true); } }));
setInterval(() => { if (S.panel && !menuFor) { S.threadHtml = null; drawPanel(); } }, 60000);
connect();
