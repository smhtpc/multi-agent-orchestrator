'use strict';
// The changes tab: the project's GitHub repository, as in an editor, and what the agents changed in this chat.
S.gitStamp = 0; S.unpicked = new Set(); S.commitText = '';
const repoUrl = u => u?.replace(/^git@github\.com:/, 'https://github.com/').replace(/\.git$/, '');
const gitOf = p => S.git?.project === p?.id ? S.git.state : null;
const FILE = { A: ['add', L("yeni")], M: ['', L("değişti")], D: ['del', L("silindi")], C: ['warnt', L("çakışma")] };
let gitFor = '', gitBusy = false;

async function drawChanges(p) {
  const want = [p.id, S.fileStamp, S.gitStamp].join('|');
  if (gitFor !== want) {
    gitFor = want;
    if (S.git?.project !== p.id) { S.git = { project: p.id, state: null }; S.unpicked.clear(); S.commitText = ''; }
    showChanges(p);
    await readGit(p, false);
    // The network answers later; the list of files must not wait for it.
    if (gitOf(p)?.url && gitFor === want) await readGit(p, true);
    return;
  }
  showChanges(p);
}
async function readGit(p, look) {
  try { const state = await api('GET', `/api/projects/${p.id}/git${look ? '?look=true' : ''}`); if (S.git.project === p.id && !gitBusy) S.git = { project: p.id, state }; }
  catch (x) { if (S.git.project === p.id && !gitBusy) S.git = { project: p.id, state: { failed: x.message } }; }
  if (project()?.id === p.id) drawPanel();
}
const chosenFiles = g => (g?.files ?? []).filter(f => !S.unpicked.has(f.path)).map(f => f.path);
function repoHtml(p) {
  const g = gitOf(p), off = gitBusy ? 'disabled' : '';
  if (!g) return `<p class="dim small"><span class="spin" style="display:inline-block;vertical-align:-3px;margin-inline-end:8px"></span>${L("Depo okunuyor")}</p>`;
  if (g.failed) return `<p class="err">${esc(g.failed)}</p>`;
  if (!g.git) return `<div class="note repoNone"><b>GitHub</b><span>${L("Klasörü bir GitHub deposuna bağlayın. Değişiklikleri buradan commit edip gönderirsiniz, başka yerde yapılanları buraya çekersiniz.")}</span></div><div class="acts"><button class="btn main" data-act="gConnect" ${off}>${L("Depoya bağla")}</button></div>`;
  const n = chosenFiles(g).length, files = g.files ?? [], counts = `${g.behind ? ` ↓${g.behind}` : ''}${g.ahead ? ` ↑${g.ahead}` : ''}`;
  return `<div class="repoBar"><button class="quiet" data-act="gBranch" aria-haspopup="menu" data-tip="${L("Dal")}" ${off}>${ic('branch')}<span class="clip" dir="ltr">${esc(g.branch ?? L("dal dışında"))}</span>${ic('down')}</button><span class="grow"></span>
      ${g.url ? `<button class="quiet" data-act="gSync" data-tip="${L("Önce yenileri çeker, sonra commit'lerinizi gönderir")}" ${off}>${gitBusy ? '<span class="spin"></span>' : ic('refresh')}${L("Eşitle")}${counts}</button>` : `<button class="quiet" data-act="gConnect" ${off}>${ic('plug')}${L("Depoya bağla")}</button>`}
      <button class="icon" data-act="gMenu" aria-haspopup="menu" aria-label="${L("Depo menüsü")}">${ic('dots')}</button></div>
    ${g.url ? `<div class="small dim clip" dir="ltr">${esc(repoUrl(g.url).replace('https://', ''))}</div>` : ''}
    ${g.error ? `<p class="small warnt">${esc(g.error)}</p>` : ''}${g.merging ? `<p class="small warnt">${L("Yarım kalmış bir birleştirme var. Ajanlardan bitirmelerini isteyebilirsiniz.")}</p>` : ''}
    ${files.length ? `<textarea dir="auto" id="commitText" class="box" rows="2" maxlength="4000" placeholder="${L("Ne değişti? (commit mesajı)")}" aria-label="${L("Commit mesajı")}"></textarea>
      <div class="acts" style="margin-top:8px"><button class="btn main" data-act="gCommit" ${off || !n ? 'disabled' : ''}>${L("Commit et")} (${n})</button>${g.url ? `<button class="btn" data-act="gCommitPush" ${off || !n ? 'disabled' : ''}>${L("Commit et ve gönder")}</button>` : ''}</div>
      <div class="fhead"><label class="pickAll"><input type="checkbox" data-pickall ${n === files.length ? 'checked' : ''}> <h2>${L("Commit edilmemiş")} · ${files.length + (g.hidden || 0)}</h2></label></div>
      ${files.map((f, i) => `<div class="gfile"><input type="checkbox" data-pick="${i}" ${S.unpicked.has(f.path) ? '' : 'checked'} aria-label="${esc(f.path)}"><button class="clip" data-act="gDiff" data-i="${i}" dir="ltr" data-tip="${esc(f.path)}">${esc(f.path.split('/').pop())} <span class="dim">${esc(f.path.split('/').slice(0, -1).join('/'))}</span></button><span class="small ${FILE[f.kind]?.[0] || 'dim'}">${FILE[f.kind]?.[1] ?? ''}</span></div>`).join('')}${g.hidden ? `<p class="dim small">${esc(L("{0} dosya daha var.", g.hidden))}</p>` : ''}`
      : `<p class="dim small">${g.ahead ? esc(L("Gönderilmeyi bekleyen {0} commit var.", g.ahead)) : L("Commit edilmemiş değişiklik yok.")}</p>`}`;
}
function showChanges(p) {
  const sets = (S.conv?.projectId === p.id ? S.conv.messages : []).filter(m => m.changes).reverse();
  const html = `<section id="repo">${repoHtml(p)}</section><h2 class="agentsHead">${L("Bu sohbette ajanların değiştirdikleri")}</h2>${sets.map(m => `<div class="small dim">${new Date(m.at).toLocaleString(uiLocale, { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })}</div>${changesHtml(m)}`).join('') || `<p class="dim small">${L("Henüz yok. Bir çalışma bitince değişen dosyalar burada görünür ve geri alınabilir.")}</p>`}`;
  const old = $('commitText'), at = old === document.activeElement ? old?.selectionStart : null;
  if (put('changes', html) && $('commitText')) { $('commitText').value = S.commitText; if (at != null) { $('commitText').focus(); $('commitText').setSelectionRange(at, at); } }
}

/** Runs one step on the repository and asks for what git misses. */
async function git(what, body = {}) {
  const p = project();
  if (gitBusy) return;
  gitBusy = true; showChanges(p);
  try { const state = await api('POST', `/api/projects/${p.id}/git/${what}`, { secrets: false, create: false, ...body }); if (S.git.project === p.id) S.git = { project: p.id, state }; return true; }
  catch (x) {
    if (x.need === 'author') return authorDialog(x.message, who => git(what, { ...body, ...who }).then(ok => ok && body.done?.()));
    if (x.need === 'secret') return void confirmDialog(L("Yine de commit edilsin mi?"), x.message, L("Commit et"), () => git(what, { ...body, secrets: true }).then(ok => ok && body.done?.()));
    throw x;
  } finally { gitBusy = false; S.fileStamp++; drawPanel(); }
}
function authorDialog(text, ok) {
  const owner = repoUrl(gitOf(project())?.url)?.split('/').at(-2) ?? '';
  dialog(`<header><h2>${L("Commit'lerdeki adınız")}</h2></header><p class="dim">${esc(text)}</p><label class="field">${L("Ad")}<input dir="auto" type="text" id="gName" maxlength="80" value="${esc(owner)}"></label><label class="field">${L("E-posta")}<input dir="ltr" type="text" id="gMail" maxlength="120" value="${owner ? esc(owner + '@users.noreply.github.com') : ''}"></label><div class="acts"><button class="btn" data-act="close">${L("Vazgeç")}</button><button class="btn main" data-act="ok">${L("Kaydet")}</button></div>`, {
    async ok() { const who = { name: $('gName').value.trim(), email: $('gMail').value.trim() }; if (!who.name || !who.email.includes('@')) return toast(L("Adınızı ve e-postanızı yazın.")); dlg.close(); await ok(who); } });
}
function connectDialog() {
  const p = project(), name = p.name.normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/\u0131/g, 'i').replace(/[^\w.-]+/g, '-').replace(/^-+|-+$/g, '').toLowerCase() || 'proje';
  dialog(`<header><h2>${L("GitHub deposuna bağla")}</h2>${closeBtn}</header><p class="dim">${L("Var olan bir deponun adresini yazın. Bu klasördeki dosyaların üzerine yazılmaz.")}</p><input dir="ltr" type="text" id="gUrl" spellcheck="false" placeholder="https://github.com/ad/depo" aria-label="${L("Depo adresi")}" value="${esc(repoUrl(gitOf(p)?.url) ?? '')}">
    <p class="small dim">${L("Deponuz yoksa GitHub'da yeni bir tane açın, sonra adresini buraya yapıştırın. GitHub girişi istenirse açılan pencerede tamamlayın.")} <a href="https://github.com/new?name=${encodeURIComponent(name)}&visibility=private" target="_blank" rel="noopener noreferrer">${L("Yeni özel depo aç")}</a></p>
    <div class="acts"><button class="btn" data-act="close">${L("Vazgeç")}</button><button class="btn main" data-act="ok">${L("Bağla")}</button></div>`, {
    async ok(b) { b.disabled = true; b.innerHTML = '<span class="spin"></span>'; try { await git('connect', { url: $('gUrl').value }); dlg.close(); toast(L("Klasör depoya bağlandı.")); } finally { b.disabled = false; b.textContent = L("Bağla"); } } });
  $('gUrl').focus();
}
function branchDialog() {
  dialog(`<header><h2>${L("Yeni dal")}</h2></header><p class="dim">${L("Bulunduğunuz yerden ayrılır. Commit edilmemiş değişiklikler sizinle gelir.")}</p><input dir="ltr" type="text" id="gNew" maxlength="100" aria-label="${L("Dalın adı")}" placeholder="${L("Dalın adı")}"><div class="acts"><button class="btn" data-act="close">${L("Vazgeç")}</button><button class="btn main" data-act="ok">${L("Oluştur")}</button></div>`, {
    async ok() { await git('switch', { branch: $('gNew').value, create: true }); dlg.close(); } });
  $('gNew').focus();
}
async function repoAct(act, b) {
  const p = project(), g = gitOf(p);
  if (act === 'gConnect') connectDialog();
  if (act === 'gSync') { await git('sync'); }
  if (act === 'gBranch') openMenu(b, () => [...(g.branches ?? []).map(x => ({ icon: 'branch', label: x, on: x === g.branch, act: () => x === g.branch ? null : git('switch', { branch: x }) })), ...(g.commits ? ['<hr>', { icon: 'plus', label: L("Yeni dal"), act: branchDialog }] : [])]);
  if (act === 'gMenu') openMenu(b, () => [{ icon: 'refresh', label: L("Yenile"), act: () => { S.gitStamp++; drawPanel(); } }, ...(g.url ? [
    { icon: 'down', label: L("Çek"), act: () => git('pull') }, { icon: 'up', label: L("Gönder"), act: () => git('push') }, '<hr>',
    { icon: 'open', label: L("GitHub'da aç"), act: () => window.open(repoUrl(g.url), '_blank', 'noopener') },
    { icon: 'pen', label: L("Depoyu değiştir"), act: connectDialog },
    { icon: 'trash', label: L("Bağlantıyı kes"), danger: true, act: () => confirmDialog(L("Bağlantı kesilsin mi?"), L("Dosyalar ve commit'ler burada kalır, GitHub'daki depo da değişmez."), L("Bağlantıyı kes"), () => git('disconnect')) }] : [])], 'end');
  if (act === 'gDiff') { const f = g.files[b.dataset.i], { diff } = await api('GET', `/api/projects/${p.id}/git/diff?path=${encodeURIComponent(f.path)}`); showDiff(f.path, diff, /^Binary files /m.test(diff)); }
  if (act === 'gCommit' || act === 'gCommitPush') {
    const done = async () => { S.commitText = ''; if ($('commitText')) $('commitText').value = ''; if (act === 'gCommitPush') { await git('sync'); toast(L("Commit edildi ve gönderildi.")); } else toast(L("Commit edildi.")); };
    if (!S.commitText.trim()) { $('commitText').focus(); return toast(L("Ne değiştiğini kısaca yazın.")); }
    if (await git('commit', { message: S.commitText, files: chosenFiles(g), done })) await done();
  }
}
$('panel').addEventListener('input', e => { if (e.target.id === 'commitText') S.commitText = e.target.value; });
$('panel').addEventListener('change', e => {
  const g = gitOf(project()), d = e.target.dataset;
  if ('pick' in d) { const f = g.files[d.pick].path; if (e.target.checked) S.unpicked.delete(f); else S.unpicked.add(f); }
  else if ('pickall' in d) { S.unpicked.clear(); if (!e.target.checked) for (const f of g.files) S.unpicked.add(f.path); }
  else return;
  shownPanel.changes = null; showChanges(project());
});
const lookAtRepo = () => { if (S.panel && S.tab === 'changes' && document.hasFocus() && !gitBusy && !menuFor && !dlg.open) { S.gitStamp++; drawPanel(); } };
setInterval(lookAtRepo, 20000); addEventListener('focus', lookAtRepo);
