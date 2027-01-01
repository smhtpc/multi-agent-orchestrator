'use strict';
// The right-click menus. Each thing on the screen offers what can be done with it.
const copyText = async text => { await navigator.clipboard.writeText(text); toast(L("Kopyalandı.")); };
/** Puts text into the message box, below what is already there. */
function intoMessage(text) {
  const i = $('input'); if (dlg.open) dlg.close();
  i.value = i.value.trim() ? i.value.replace(/\s+$/, '') + '\n' + text : text;
  i.dispatchEvent(new Event('input')); i.focus(); i.setSelectionRange(i.value.length, i.value.length); i.scrollTop = i.scrollHeight;
}
const planText = p => [`# ${p.title}`, p.summary, ...p.tasks.map((t, i) => `${i + 1}. **${t.title}**\n${t.result || t.instructions}`)].filter(Boolean).join('\n\n');
const textOf = m => m.plan ? planText(m.plan) : [m.text, m.question?.answer && m.question.state === 'answered' && !m.question.choices ? `${L("Yanıtınız:")} ${m.question.answer}` : ''].filter(Boolean).join('\n\n');
const fullPath = (p, path) => p.path + '\\' + path.replaceAll('/', '\\');
const reveal = (p, path) => api('POST', `/api/projects/${p.id}/reveal`, { path });

function renameChat(cid) {
  const c = S.conversations.find(c => c.id === cid), save = async () => { await api('PATCH', '/api/conversations/' + cid, { title: $('chatName').value }); dlg.close(); };
  dialog(`<header><h2>${L("Sohbeti adlandır")}</h2></header><input dir="auto" type="text" id="chatName" maxlength="200" value="${esc(c.title)}" aria-label="${L("Ad")}"><div class="acts"><button class="btn" data-act="close">${L("Vazgeç")}</button><button class="btn main" data-act="save">${L("Kaydet")}</button></div>`, { save });
  $('chatName').select(); $('chatName').onkeydown = e => { if (e.key === 'Enter' && !e.isComposing) run(save)(); };
}

// ---- text boxes ----
let spelling = null;
window.appWindow?.onSpelling(m => { spelling = m; if (m.word && menuFor?.text) { menuFor.draw(); menuFor.place(); } });
/** Does what the keys would do. The browser does it itself in the app's window, so undoing and pasting files work as usual. */
async function edit(box, what) {
  box.focus();
  if (window.appWindow) return window.appWindow.send({ edit: what });
  if (what === 'paste') document.execCommand('insertText', false, await navigator.clipboard.readText()); else document.execCommand(what);
}
function textMenu(box) {
  const some = box.selectionStart !== box.selectionEnd, secret = box.type === 'password', fixed = box.readOnly || box.disabled;
  spelling = null;
  openMenu(box, () => [
    ...(spelling?.word ? [...spelling.suggestions.slice(0, 4).map(s => ({ icon: 'check', label: s, act: () => { box.focus(); window.appWindow.send({ spelling: s }); } })), { icon: 'book', label: L("Sözlüğe ekle"), act: () => window.appWindow.send({ learn: spelling.word }) }, '<hr>'] : []),
    { icon: 'undo', label: L("Geri al"), off: fixed, act: () => edit(box, 'undo') }, '<hr>',
    { icon: 'cut', label: L("Kes"), off: !some || secret || fixed, act: () => edit(box, 'cut') }, { icon: 'copy', label: L("Kopyala"), off: !some || secret, act: () => edit(box, 'copy') },
    { icon: 'paste', label: L("Yapıştır"), off: fixed, act: () => edit(box, 'paste') }, { icon: 'select', label: L("Tümünü seç"), off: !box.value, act: () => { box.focus(); box.select(); } }]);
  if (menuFor) menuFor.text = true;
}
function terminalMenu(box) {
  const v = [...views.values()].find(v => v.el.contains(box)); if (!v) return;
  const text = v.term.getSelection();
  openMenu(v.el, () => [{ icon: 'copy', label: L("Kopyala"), off: !text, act: () => { v.term.focus(); return copyText(text); } },
    { icon: 'paste', label: L("Yapıştır"), act: async () => { if (window.appWindow) { v.term.focus(); window.appWindow.send({ edit: 'paste' }); } else v.term.paste(await navigator.clipboard.readText()); } },
    { icon: 'select', label: L("Tümünü seç"), act: () => v.term.selectAll() }, ...(text ? ['<hr>', { icon: 'edit', label: L("Mesaja ekle"), act: () => intoMessage(text.trimEnd()) }] : []),
    '<hr>', { icon: 'trash', label: L("Ekranı temizle"), act: () => { v.term.clear(); v.term.focus(); } }]);
}

// ---- what is on the screen ----
const selectionItems = text => [{ icon: 'copy', label: L("Kopyala"), act: () => copyText(text) }, { icon: 'edit', label: L("Mesaja ekle"), act: () => intoMessage(text.split('\n').map(l => '> ' + l).join('\n') + '\n\n') },
  { icon: 'search', label: L("Sohbetlerde ara"), act: () => searchDialog(text.replace(/\s+/g, ' ').trim().slice(0, 100)) }];
/** A picture as PNG, which is what other programs take from the clipboard. */
async function copyPicture(img) {
  const canvas = Object.assign(document.createElement('canvas'), { width: img.naturalWidth, height: img.naturalHeight });
  canvas.getContext('2d').drawImage(img, 0, 0);
  const png = await new Promise(done => canvas.toBlob(done, 'image/png'));
  await navigator.clipboard.write([new ClipboardItem({ 'image/png': png })]);
  toast(L("Kopyalandı."));
}
function saveAs(url, name) { Object.assign(document.createElement('a'), { href: url, download: name }).click(); }
/** For a picture or a film on the screen. */
function mediaItems(el) {
  const img = el.matches('img') ? el : el.querySelector('img'), url = (img ?? el).src, named = el.closest('[title]')?.title || img?.alt || el.dataset.name || '';
  const name = named.split(/[\\/]/).pop() || (img ? 'resim.png' : 'video.mp4'), path = named.includes('\\') || named.includes('/') ? named : null;
  return [...(img ? [{ icon: 'copy', label: L("Resmi kopyala"), act: () => copyPicture(img) }] : []), { icon: 'folder', label: L("Farklı kaydet"), act: () => saveAs(url, name) },
    ...(path ? [{ icon: 'open', label: L("Klasörde göster"), act: () => reveal(project(), path) }, { icon: 'copy', label: L("Yolu kopyala"), act: () => copyText(path) }] : [])];
}
const linkItems = a => [{ icon: 'open', label: L("Bağlantıyı aç"), act: () => a.click() }, ...(window.appWindow && /^https?:/.test(a.href) ? [{ icon: 'globe', label: L("Kendi tarayıcınızda açın"), act: () => window.open(a.href, '_blank', 'noopener') }] : []), { icon: 'copy', label: L("Bağlantıyı kopyala"), act: () => copyText(a.href) }];
function messageItems(m) {
  const text = textOf(m);
  return [...(text ? [{ icon: 'copy', label: L("Mesajı kopyala"), act: () => copyText(text) }] : []),
    ...(m.author === 'user' && m.text ? [{ icon: 'pen', label: L("Yazı kutusuna al"), act: () => intoMessage(m.text) }] : []),
    ...(m.agentId ? [{ icon: 'list', label: L("Adımları göster"), act: () => logDialog(m.agentId, m.provider ? pname(m.provider) : m.name) }] : [])];
}
const findItem = () => ({ icon: 'search', label: L("Bu sohbette bul"), act: () => findInChat() });
/** For a file of the project that is named by its path. `gone` when it is no longer there. */
const pathItems = (p, path, gone) => [...(gone ? [] : [{ icon: 'open', label: L("Klasörde göster"), act: () => reveal(p, path) }]), { icon: 'copy', label: L("Yolu kopyala"), act: () => copyText(fullPath(p, path)) },
  { icon: 'edit', label: L("Mesaja ekle"), act: () => intoMessage('`' + path + '`') }];

function changedFileItems(row) {
  const m = S.conv?.messages.find(x => x.id === row.closest('[data-msg]')?.dataset.msg), f = m?.changes.files[row.dataset.i]; if (!f) return [];
  return [{ icon: 'list', label: L("Farkı göster"), act: () => diffDialog(m, f) }, ...pathItems(project(), f.path, f.status === 'D' ? !f.undone : f.status === 'A' && f.undone), '<hr>',
    { icon: f.undone ? 'redo' : 'undo', label: f.undone ? L("Yeniden uygula") : L("Bu dosyayı geri al"), off: busy(), act: () => applyDialog(m, !f.undone, [f]) }];
}
function commitItems(row) {
  const g = gitOf(project()), c = S.commits?.find(c => c.hash === row.dataset.id); if (!c) return [];
  return [{ icon: 'list', label: S.openCommits.has(c.hash) ? L("Dosyaları gizle") : L("Dosyaları göster"), act: () => row.isConnected && row.click() }, { icon: 'copy', label: L("Commit mesajını kopyala"), act: () => copyText(c.subject) },
    { icon: 'copy', label: L("Commit kimliğini kopyala"), act: () => copyText(c.hash) }, ...(/^https:\/\/github\.com\//.test(repoUrl(g?.url) ?? '') ? [{ icon: 'open', label: L("GitHub'da aç"), act: () => window.open(`${repoUrl(g.url)}/commit/${c.hash}`, '_blank', 'noopener') }] : [])];
}
function repoFileItems(row) {
  const b = row.querySelector('[data-act]'), f = b.dataset.act === 'gDiff' ? gitOf(project())?.files[b.dataset.i] : S.openCommits.get(b.dataset.id)?.[b.dataset.i]; if (!f) return [];
  return [{ icon: 'list', label: L("Farkı göster"), act: () => repoAct(b.dataset.act, b) }, ...pathItems(project(), f.path, f.kind === 'D')];
}

document.addEventListener('contextmenu', e => {
  const at = q => e.target.closest?.(q), stop = () => e.preventDefault();
  if (at('#menu')) return stop();
  menuAt = { x: e.clientX, y: e.clientY };
  try {
    const box = at('input:not([type=checkbox],[type=radio],[type=file],[type=time]),textarea');
    if (at('.xterm')) { stop(); return terminalMenu(e.target); }
    // The app's window tells about the spelling only when the event goes its way; it has no menu of its own.
    if (box) { if (!window.appWindow) stop(); return textMenu(box); }
    stop();
    // Only a click on the selection itself is about it. The browser also reports what is selected in a text box.
    const s = getSelection(), on = s.rangeCount && !s.isCollapsed && [...s.getRangeAt(0).getClientRects()].some(r => e.clientX >= r.left && e.clientX <= r.right && e.clientY >= r.top && e.clientY <= r.bottom);
    const text = on ? String(s).trim() : '', row = at('.item,.acc');
    if (text) return openMenu(e.target, () => selectionItems(text));
    if (row) {
      const { project: pid, conv: cid, id, remote } = row.dataset;
      return remote ? remoteMenu(remote, row) : pid ? projectMenu(pid, row) : cid ? chatMenu(cid, row) : id ? accountMenu(id, row) : null;
    }
    const p = project(), show = (el, items) => { items = items.filter((x, i, a) => x !== '<hr>' || (i && i < a.length - 1 && a[i - 1] !== '<hr>')); if (items.length) openMenu(el, () => items); };
    const media = at('.gallery img, .gallery video, .shot img, .gallery .shot, .att.pic');
    if (media) return show(media, [...mediaItems(media), ...(media.matches('.att') ? [{ icon: 'open', label: L("Aç"), act: () => openAttachment(media) }] : [])]);
    if (at('.thread')) return chatMenu(at('.thread').dataset.id, at('.thread'));
    if (at('#title') && S.conv) return chatMenu(S.conv.id, $('title'));
    if (at('#folder') && p) return projectMenu(p.id, $('folder'));
    if (at('.frow')) return fileMenu(p, at('.frow').dataset.path, 'dir' in at('.frow').dataset, at('.frow'));
    if (at('[data-schedule]')) return scheduleMenu(p, S.schedules.find(s => s.id === at('[data-schedule]').dataset.schedule), at('[data-schedule]'));
    if (at('.changes .file')) return show(at('.file'), changedFileItems(at('.file')));
    if (at('.gfile')) return show(at('.gfile'), repoFileItems(at('.gfile')));
    if (at('.gcommit')) return show(at('.gcommit'), commitItems(at('.gcommit')));
    const a = at('a[href]:not([data-file])'), pre = at('pre'), m = S.conv?.messages.find(m => m.id === at('[data-m]')?.dataset.m), att = at('.files .att');
    const items = [...(a ? linkItems(a) : []), ...(pre ? [{ icon: 'copy', label: pre.closest('.md') ? L("Kodu kopyala") : L("Kopyala"), act: () => copyText(pre.textContent) }] : []),
      ...(att ? [{ icon: 'open', label: L("Aç"), act: () => openAttachment(att) }, { icon: 'folder', label: L("Klasörde göster"), act: () => api('POST', attachmentUrl({ id: att.dataset.id }) + '/reveal') }] : [])];
    if (at('#log')) return show(e.target, [...items, '<hr>', ...(m ? messageItems(m) : []), '<hr>', findItem()]);
    if (at('#side') && !at('button')) return show($('side'), [{ icon: 'edit', label: L("Yeni sohbet"), act: () => fresh() }, { icon: 'addfolder', label: L("Klasör ekle"), act: pickFolder }, { icon: 'search', label: L("Ara"), act: () => searchDialog() }]);
    show(e.target, items);
  } finally { menuAt = null; }
});
