'use strict';
// The changes tab: the project's GitHub repository, as in an editor, and what the agents changed in this chat.
S.gitStamp = 0; S.unpicked = new Set(); S.rest = true; /* The files beyond the list go into the commit. */ S.commitText = ''; S.commits = null; S.logCount = 30; S.openCommits = new Map(); S.openLines = new Map();
const repoUrl = u => u?.replace(/^git@github\.com:/, 'https://github.com/').replace(/\.git$/, '');
const gitOf = p => S.git?.project === p?.id ? S.git.state : null;
const FILE = { A: ['add', L("yeni")], M: ['mod', L("değişti")], D: ['del', L("silindi")], C: ['del', L("çakışma")] };
let gitFor = '', gitBusy = false, writing = false;

async function drawChanges(p) {
  const want = [p.id, S.fileStamp, S.gitStamp].join('|');
  if (gitFor !== want) {
    gitFor = want;
    if (S.git?.project !== p.id) { S.git = { project: p.id, state: null }; S.unpicked.clear(); S.rest = true; S.commitText = ''; S.commits = null; S.logCount = 30; S.openCommits.clear(); S.openLines.clear(); }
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
  if (gitOf(p)?.commits) await readLog(p); else if (S.git.project === p.id) S.commits = null;
  if (project()?.id === p.id) drawPanel();
}
async function readLog(p) {
  try { const log = await api('GET', `/api/projects/${p.id}/git/log?count=${S.logCount}`); if (S.git.project === p.id) S.commits = log; } catch { /* The list of files is worth showing without it. */ }
}
/** The history as VS Code draws it: a lane for each line of work, a dot for each commit. */
function graphHtml(g) {
  if (!S.commits?.length) return '';
  const W = 11, H = 24, x = i => 8 + i * W, tone = n => `var(--${['gemini', 'claude', 'codex', 'other'][n % 4]})`;
  let lanes = [], used = 0;
  const rows = S.commits.map(c => {
    let at = lanes.findIndex(l => l.hash === c.hash); const start = at < 0;
    const before = lanes; if (start) { at = lanes.length; }
    const mine = start ? used++ : before[at].tone, after = [], parts = [], [first, ...others] = c.parents;
    const line = (a, b, y1, y2, t) => parts.push(`<path d="${a === b ? `M${x(a)} ${y1}V${y2}` : `M${x(a)} ${y1}C${x(a)} ${(y1 + y2) / 2} ${x(b)} ${(y1 + y2) / 2} ${x(b)} ${y2}`}" stroke="${tone(t)}"/>`);
    before.forEach((l, i) => {
      if (l.hash === c.hash) { line(i, at, 0, H / 2, l.tone); if (i === at && first) { line(at, after.length, H / 2, H, mine); after.push({ hash: first, tone: mine }); } }
      else { line(i, after.length, 0, H, l.tone); after.push(l); }
    });
    if (start && first) { line(at, after.length, H / 2, H, mine); after.push({ hash: first, tone: mine }); }
    for (const h of others) { let i = after.findIndex(l => l.hash === h); if (i < 0) { i = after.length; after.push({ hash: h, tone: used++ }); } line(at, i, H / 2, H, after[i].tone); }
    lanes = after;
    const width = x(Math.max(before.length, after.length, at + 1) - 1) + 8, head = c.refs.some(r => r.startsWith('HEAD'));
    const refs = c.refs.map(r => r.replace(/^HEAD -> /, '')).filter(r => r !== 'HEAD').map(r => `<span class="ref ${r === 'refs/heads/' + g.branch ? 'on' : ''}" dir="ltr">${esc(r.replace(/^(tag: )?refs\/(heads|remotes|tags)\//, ''))}</span>`).join('');
    const files = S.openCommits.get(c.hash), tip = `${c.subject}\n${c.author}, ${new Date(c.at).toLocaleString(uiLocale, { dateStyle: 'medium', timeStyle: 'short' })}\n${c.hash.slice(0, 7)}`;
    return `<button class="gcommit" data-act="gCommitOpen" data-id="${c.hash}" aria-expanded="${!!files}" data-tip="${esc(tip)}"><svg style="width:${width}px;height:${H}px" aria-hidden="true">${parts.join('')}<circle cx="${x(at)}" cy="${H / 2}" r="${head ? 4 : 3.2}" fill="${head ? 'var(--bg)' : tone(mine)}" stroke="${tone(mine)}"/></svg><span class="clip ${head ? 'here' : ''}" dir="auto">${esc(c.subject)}</span>${refs ? `<span class="refs">${refs}</span>` : ''}<time>${ago(c.at)}</time></button>${files ? `<div class="gcfiles" style="padding-left:${x(after.length) + 6}px">${after.map((l, i) => `<i style="left:${x(i) - .8}px;background:${tone(l.tone)}"></i>`).join('')}${files.map((f, i) => fileRow(f, `data-act="gCommitDiff" data-id="${c.hash}" data-i="${i}"`)).join('') || `<p class="dim small">${L("Dosya değişikliği yok.")}</p>`}</div>` : ''}`;
  }).join('');
  return `<h2 class="agentsHead">${L("Geçmiş")}</h2><div class="graph" id="gGraph">${rows}${S.commits.length >= S.logCount ? `<button class="textlink small" data-act="gMore">${L("Daha fazla göster")}</button>` : ''}</div>`;
}
const fileRow = (f, act, pick = '') => `<div class="gfile ${FILE[f.kind]?.[0] ?? ''} ${f.kind === 'D' ? 'gone' : ''}">${pick}<button class="clip" ${act} dir="ltr" data-tip="${esc(f.path)}">${esc(f.path.split('/').pop())} <span class="dim">${esc(f.path.split('/').slice(0, -1).join('/'))}</span></button><span class="kind" data-tip="${FILE[f.kind]?.[1] ?? ''}">${f.kind === 'C' ? '!' : f.kind}</span></div>`;
// What a branch differs in changes when it moves and when main takes it in.
const lineKey = l => [l.name, l.tip, l.ahead].join(' ');
/** Which branches there are, what each is for and how it differs from main. */
function linesHtml(g, off) {
  if (!g.lines?.length) return '';
  const main = g.main, rows = g.lines.map(l => {
    const about = l.kind === 'main' ? L("Projenin asıl hâli") : l.kind === 'devam' ? L("Yarım işi öbür bilgisayara taşıyan kopya. Uygulama açtı.") : l.kind === 'kept' ? L("Devralmadan önce burada olan işin yedeği. Uygulama açtı.") : L("Yan dal");
    const state = l.kind === 'main'
      ? !l.remote ? L("Yalnızca bu bilgisayarda") : !l.ahead && !l.behind ? L("GitHub ile aynı") : [l.ahead ? L("GitHub'a gönderilmemiş {0} commit var", l.ahead) : '', l.behind ? L("GitHub'da burada olmayan {0} commit var", l.behind) : ''].filter(Boolean).join(' · ')
      : [l.ahead ? L("{0} dalından {1} commit ileride, {2} dosya farklı", main, l.ahead, l.files) : L("İçindekilerin hepsi {0} dalında", main), l.ahead && l.behind ? L("{0} dalında bunda olmayan {1} commit var", main, l.behind) : ''].filter(Boolean).join(' · ');
    const files = S.openLines.get(lineKey(l)), can = l.kind !== 'main';
    const head = `<span class="lineName">${ic('branch')}<b class="clip" dir="ltr">${esc(l.name)}</b>${l.here ? `<em>${L("Buradasınız")}</em>` : ''}</span><span>${esc(about)}</span><span class="dim">${esc(state)}</span>`;
    if (!can) return `<div class="line">${head}</div>`;
    const more = files && `<div class="lineMore">${files.map((f, i) => fileRow(f, `data-act="gLineDiff" data-id="${esc(l.name)}" data-i="${i}" data-key="${esc(lineKey(l))}"`)).join('')}${l.kind === 'devam' ? `<p class="dim small">${esc(L("Bunu elle birleştirmeniz gerekmez. Dosyaları Burada devam et getirir, {0} dalına da Commit et ile yazarsınız.", main))}</p>` : l.ahead ? `<div class="acts"><button class="btn" data-act="gMerge" data-id="${esc(l.name)}" ${off}>${esc(L("{0} dalına birleştir", main))}</button></div>` : ''}</div>`;
    return `<div class="line"><button class="lineHead" data-act="gLineOpen" data-id="${esc(l.name)}" aria-expanded="${!!files}">${head}</button>${more || ''}</div>`;
  }).join('');
  return `<h2 class="agentsHead">${L("Dallar")}</h2><p class="dim small">${esc(L("{0} projenin asıl hâlidir. Yan dallar ondan ayrılan kopyalardır, birleştirmedikçe {0} değişmez.", main))}</p><div class="lines">${rows}</div>`;
}
function mergeDialog(name) {
  const g = gitOf(project()), l = g.lines.find(l => l.name === name), main = g.main;
  const done = () => toast(L("Birleştirildi. GitHub'a göndermek için Eşitle düğmesine basın."));
  const run = keep => git('merge', { branch: name, keep, done }).then(ok => ok && done());
  dialog(`<header><h2>${esc(L("{0} dalına birleştirilsin mi?", main))}</h2></header><p class="dim">${esc(L("{1} dalındaki {2} commit {0} dalına eklenir. GitHub'a ayrıca Eşitle ile gönderirsiniz.", main, name, l.ahead))}</p><div class="acts"><button class="btn" data-act="close">${L("Vazgeç")}</button><button class="btn main" data-act="ok">${L("Birleştir")}</button></div>`, { async ok() { dlg.close(); await run(null); } });
}
function conflictDialog(text, body) {
  const main = gitOf(project())?.main ?? 'main';
  const pick = keep => async () => { dlg.close(); if (await git('merge', { ...body, keep })) body.done?.(); };
  dialog(`<header><h2>${L("Çakışma var")}</h2></header><p class="dim">${esc(text)}</p><p class="dim small">${esc(L("Yalnızca çakışan satırlarda seçtiğiniz taraf kalır. İkisini harmanlamak için Vazgeç deyip ajanlara yazın."))}</p><div class="acts"><button class="btn" data-act="close">${L("Vazgeç")}</button><button class="btn" data-act="mine">${esc(L("{0} kalsın", main))}</button><button class="btn" data-act="theirs">${esc(L("{0} kalsın", body.branch))}</button></div>`, { mine: pick('main'), theirs: pick('branch') });
}
const chosenFiles = g => (g?.files ?? []).filter(f => !S.unpicked.has(f.path)).map(f => f.path);
function repoHtml(p) {
  const g = gitOf(p), o = syncOf(p), left = away(), off = gitBusy || left ? 'disabled' : '';
  if (!g) return `<p class="dim small"><span class="spin" style="display:inline-block;vertical-align:-3px;margin-inline-end:8px"></span>${L("Depo okunuyor")}</p>`;
  if (g.failed) return `<p class="err">${esc(g.failed)}</p>`;
  if (!g.git) return `<div class="note repoNone"><b>GitHub</b><span>${L("Klasörü bir GitHub deposuna bağlayın. Değişiklikleri buradan commit edip gönderirsiniz, başka yerde yapılanları buraya çekersiniz.")}</span></div><div class="acts"><button class="btn main" data-act="gConnect" ${off}>${L("Depoya bağla")}</button></div>`;
  const files = g.files ?? [], n = chosenFiles(g).length + (S.rest ? g.hidden || 0 : 0), counts = `${g.behind ? ` ↓${g.behind}` : ''}${g.ahead ? ` ↑${g.ahead}` : ''}`;
  return `<div class="repoBar"><button class="quiet" data-act="gBranch" aria-haspopup="menu" data-tip="${L("Dal")}" ${off}>${ic('branch')}<span class="clip" dir="ltr">${esc(g.branch ?? L("dal dışında"))}</span>${ic('down')}</button><span class="grow"></span>
      ${g.url ? `<button class="quiet" data-act="gSync" data-tip="${L("Önce yenileri çeker, sonra commit'lerinizi gönderir")}" ${off}>${gitBusy ? '<span class="spin"></span>' : ic('refresh')}${L("Eşitle")}${counts}</button>` : `<button class="quiet" data-act="gConnect" ${off}>${ic('plug')}${L("Depoya bağla")}</button>`}
      <button class="icon" data-act="gMenu" aria-haspopup="menu" aria-label="${L("Depo menüsü")}">${ic('dots')}</button></div>
    ${g.url ? `<div class="small dim clip" dir="ltr">${esc(repoUrl(g.url).replace('https://', ''))}</div>` : ''}
    ${g.error ? `<p class="small warnt">${esc(g.error)}</p>` : ''}${g.merging ? `<p class="small warnt">${L("Yarım kalmış bir birleştirme var. Ajanlardan bitirmelerini isteyebilirsiniz.")}</p>` : ''}
    ${left && files.length ? `<div class="note"><span>${esc(o.own && o.files ? L("Bu dosyalar öbür bilgisayara gönderildi. Commit etmeniz gerekmez.") : L("Bu proje şu anda burada kilitli. Commit etmek için önce Burada devam et düğmesine basın."))}</span></div>` : ''}
    ${files.length ? `${left ? '' : `<div class="commitHead"><span class="small dim">${L("Commit mesajı")}</span><button class="quiet" data-act="gWrite" data-tip="${L("Seçili değişiklikleri okuyup mesajı yazar. Küçük bir model kullanır.")}" ${off || !n || writing ? 'disabled' : ''}>${writing ? '<span class="spin"></span>' : ic('gemini')}${writing ? L("Yazıyor") : L("Commit mesajı üret")}</button></div>
      <textarea dir="auto" id="commitText" class="box" rows="4" maxlength="4000" placeholder="${L("Ne değişti? (commit mesajı)")}" aria-label="${L("Commit mesajı")}"></textarea>
      <div class="acts" style="margin-top:8px"><button class="btn main" data-act="gCommit" ${off || !n ? 'disabled' : ''}>${L("Commit et")} (${n})</button>${g.url ? `<button class="btn" data-act="gCommitPush" ${off || !n ? 'disabled' : ''}>${L("Commit et ve gönder")}</button>` : ''}</div>`}
      <div class="fhead"><label class="pickAll"><input type="checkbox" data-pickall ${n === files.length + (g.hidden || 0) ? 'checked' : ''}> <h2>${L("Commit edilmemiş")} · ${files.length + (g.hidden || 0)}</h2></label></div>
      <div class="gfiles" id="gFiles">${files.map((f, i) => fileRow(f, `data-act="gDiff" data-i="${i}"`, `<input type="checkbox" data-pick="${i}" ${S.unpicked.has(f.path) ? '' : 'checked'} aria-label="${esc(f.path)}">`)).join('')}</div>${g.hidden ? `<p class="dim small">${esc(S.rest ? L("Listede görünmeyen {0} dosya da commit'e girer.", g.hidden) : L("Listede görünmeyen {0} dosya commit'e girmez.", g.hidden))}</p>` : ''}`
      : `<p class="dim small">${g.ahead ? esc(L("Gönderilmeyi bekleyen {0} commit var.", g.ahead)) : L("Commit edilmemiş değişiklik yok.")}</p>`}${linesHtml(g, off)}${graphHtml(g)}`;
}
function showChanges(p) {
  const sets = (S.conv?.projectId === p.id ? S.conv.messages : []).filter(m => m.changes).reverse();
  const html = `<section id="repo">${repoHtml(p)}</section><h2 class="agentsHead">${L("Bu sohbette ajanların değiştirdikleri")}</h2>${sets.map(m => `<div class="small dim">${new Date(m.at).toLocaleString(uiLocale, { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })}</div>${changesHtml(m)}`).join('') || `<p class="dim small">${L("Henüz yok. Bir çalışma bitince değişen dosyalar burada görünür ve geri alınabilir.")}</p>`}`;
  const scrolled = ['gFiles', 'gGraph'].map(id => [id, $(id)?.scrollTop ?? 0]);
  const old = $('commitText'), at = old === document.activeElement ? old?.selectionStart : null;
  const drawn = put('changes', html);
  if (drawn) for (const [id, top] of scrolled) if ($(id)) $(id).scrollTop = top;
  if (drawn && $('commitText')) { $('commitText').value = S.commitText; if (at != null) { $('commitText').focus(); $('commitText').setSelectionRange(at, at); } }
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
    if (x.need === 'conflict') return void conflictDialog(x.message, body);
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
    async ok(b) { const back = showWork(b, L("Bağlanıyor")); try { await git('connect', { url: $('gUrl').value }); dlg.close(); toast(L("Klasör depoya bağlandı.")); } finally { back(); } } });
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
  if (act === 'gCommitDiff') { const f = S.openCommits.get(b.dataset.id)[b.dataset.i], { diff } = await api('GET', `/api/projects/${p.id}/git/diff?path=${encodeURIComponent(f.path)}&commit=${b.dataset.id}`); showDiff(f.path, diff, /^Binary files /m.test(diff)); }
  if (act === 'gCommitOpen') { const h = b.dataset.id; if (!S.openCommits.delete(h)) S.openCommits.set(h, await api('GET', `/api/projects/${p.id}/git/commit?hash=${h}`)); showChanges(p); }
  if (act === 'gLineOpen') {
    const name = b.dataset.id, key = lineKey(g.lines.find(l => l.name === name));
    if (!S.openLines.delete(key)) S.openLines.set(key, await api('GET', `/api/projects/${p.id}/git/branch?name=${encodeURIComponent(name)}`));
    showChanges(p);
  }
  if (act === 'gLineDiff') { const f = S.openLines.get(b.dataset.key)[b.dataset.i], { diff } = await api('GET', `/api/projects/${p.id}/git/branch?name=${encodeURIComponent(b.dataset.id)}&path=${encodeURIComponent(f.path)}`); showDiff(f.path, diff, /^Binary files /m.test(diff)); }
  if (act === 'gMerge') mergeDialog(b.dataset.id);
  if (act === 'gMore') { S.logCount += 50; await readLog(p); showChanges(p); }
  if (act === 'gWrite') {
    if (writing) return;
    writing = true; showChanges(p);
    try { const { message } = await api('POST', `/api/projects/${p.id}/git/message`, { files: chosenFiles(g), secrets: false, create: false }); if (S.git.project === p.id) S.commitText = message; }
    finally { writing = false; shownPanel.changes = null; if (project()?.id === p.id && S.tab === 'changes') showChanges(project()); }
  }
  if (act === 'gCommit' || act === 'gCommitPush') {
    const done = async () => { S.commitText = ''; if ($('commitText')) $('commitText').value = ''; if (act === 'gCommitPush') { await git('sync'); toast(L("Commit edildi ve gönderildi.")); } else toast(L("Commit edildi.")); };
    if (!S.commitText.trim()) { $('commitText').focus(); return toast(L("Ne değiştiğini kısaca yazın.")); }
    if (await git('commit', { message: S.commitText, files: chosenFiles(g), except: g.hidden && S.rest ? [...S.unpicked] : null, done })) await done();
  }
}
$('panel').addEventListener('input', e => { if (e.target.id === 'commitText') S.commitText = e.target.value; });
$('panel').addEventListener('change', e => {
  const g = gitOf(project()), d = e.target.dataset;
  if ('pick' in d) { const f = g.files[d.pick].path; if (e.target.checked) S.unpicked.delete(f); else S.unpicked.add(f); }
  else if ('pickall' in d) { S.rest = e.target.checked; S.unpicked.clear(); if (!e.target.checked) for (const f of g.files) S.unpicked.add(f.path); }
  else return;
  shownPanel.changes = null; showChanges(project());
});
const lookAtRepo = () => { if (S.panel && S.tab === 'changes' && document.hasFocus() && !gitBusy && !menuFor && !dlg.open) { S.gitStamp++; drawPanel(); } };
setInterval(lookAtRepo, 20000); addEventListener('focus', lookAtRepo);
