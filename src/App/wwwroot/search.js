'use strict';
// Search in all chats (Ctrl+K) and in the open one (Ctrl+F).
/** The same as Search.Fold on the server: case, accents and the Turkish i and ı do not matter, and every character keeps its place. */
const fold = s => { let out = ''; for (let i = 0; i < s.length; i++) { const c = s[i]; if (c < '\x80') { out += c.toLowerCase(); continue; } const f = c === 'ı' || c === 'İ' ? 'i' : c.normalize('NFD')[0].toLowerCase(); out += f.length === 1 ? f : c; } return out; };
const termsIn = q => q.split('"').flatMap((p, i) => i % 2 ? [p.trim()] : p.split(/\s+/)).filter(Boolean).map(fold);
/** Text as HTML with the words that were looked for marked. */
function marked(text, terms) {
  const f = fold(text), on = new Uint8Array(text.length);
  for (const t of terms) for (let i = f.indexOf(t); i >= 0; i = f.indexOf(t, i + t.length)) on.fill(1, i, i + t.length);
  let out = '';
  for (let i = 0, j; i < text.length; i = j) { for (j = i; j < text.length && on[j] === on[i]; j++); const s = esc(text.slice(i, j)); out += on[i] ? `<mark>${s}</mark>` : s; }
  return out;
}

// ---- all chats ----
let searchTurn = 0, searchTimer;
function searchDialog(text = '') {
  dialog(`<label class="find">${ic('search')}<input dir="auto" type="text" id="searchText" maxlength="200" autocomplete="off" placeholder="${L("Sohbetlerde ve projelerde ara")}" aria-label="${L("Sohbetlerde ve projelerde ara")}" role="combobox" aria-expanded="true" aria-controls="searchList"></label><div id="searchList" role="listbox" aria-label="${L("Sonuçlar")}"></div>`, {}, 'search');
  const input = $('searchText'), list = $('searchList');
  const go = b => {
    if (!b) return;
    const { project: pid, chat, message } = b.dataset, terms = termsIn(input.value);
    dlg.close(); S.wide = false;
    if (pid) return fresh(pid);
    return openConv(chat).then(() => message && showMessage(message, terms));
  };
  const pick = b => { for (const x of list.querySelectorAll('[aria-selected=true]')) x.setAttribute('aria-selected', 'false'); b?.setAttribute('aria-selected', 'true'); b?.scrollIntoView({ block: 'nearest' }); };
  const draw = html => { list.innerHTML = html; list.scrollTop = 0; pick(list.querySelector('.hit')); };
  const nameOf = id => S.projects.find(p => p.id === id)?.name ?? '';
  const row = (icon, data, title, side, sub) => `<button class="hit" role="option" tabindex="-1" aria-selected="false" ${data}>${ic(icon)}<span class="clip" dir="auto">${title}</span><span class="side clip">${side}</span>${sub ? `<span class="sub" dir="auto">${sub}</span>` : ''}</button>`;
  const group = (title, rows) => rows.length ? `<h2>${title}</h2>${rows.join('')}` : '';
  const chat = (c, terms) => row('edit', `data-chat="${esc(c.id)}"`, marked(c.title, terms), `${esc(nameOf(c.projectId))} · ${ago(c.updatedAt)}`);
  const look = async () => {
    const q = input.value.trim(), turn = ++searchTurn, terms = termsIn(q);
    if (!terms.length) return draw(group(L("Son sohbetler"), [...S.conversations].sort((a, b) => b.updatedAt.localeCompare(a.updatedAt)).slice(0, 8).map(c => chat(c, []))) || `<p class="dim small">${L("Henüz sohbet yok.")}</p>`);
    const r = await api('GET', '/api/search?q=' + encodeURIComponent(q));
    if (turn !== searchTurn || !list.isConnected) return;
    const by = m => m.author === 'user' ? L("Siz") : m.provider ? pname(m.provider) : '';
    draw(group(L("Projeler"), r.projects.map(p => row('folder', `data-project="${esc(p.id)}"`, marked(p.name, terms), `<bdi dir="ltr">${esc(p.path)}</bdi>`))) + group(L("Sohbetler"), r.chats.map(c => chat(c, terms)))
      + group(L("Mesajlar"), r.messages.map(m => row('list', `data-chat="${esc(m.conversationId)}" data-message="${esc(m.messageId)}"`, esc(m.title), `${esc(nameOf(m.projectId))} · ${ago(m.at)}`, (by(m) ? `<b>${esc(by(m))}:</b> ` : '') + marked(m.snippet, terms))))
      || `<p class="dim small">${L("Eşleşen bir şey yok.")}</p>`);
  };
  input.oninput = () => { clearTimeout(searchTimer); searchTimer = setTimeout(() => { searchTimer = null; run(look)(); }, 120); };
  input.onkeydown = run(async e => {
    if (e.isComposing) return;
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault(); const all = [...list.querySelectorAll('.hit')], i = all.findIndex(x => x.ariaSelected === 'true');
      if (all.length) pick(all[(i + (e.key === 'ArrowDown' ? 1 : -1) + all.length) % all.length]);
    }
    if (e.key === 'Enter') { e.preventDefault(); if (searchTimer) { clearTimeout(searchTimer); searchTimer = null; await look(); } await go(list.querySelector('[aria-selected=true]')); } // Enter may come before the results.
  });
  list.onmousemove = e => { const b = e.target.closest('.hit'); if (b && b.ariaSelected !== 'true') pick(b); };
  list.onclick = run(async e => { const b = e.target.closest('.hit'); if (b) await go(b); });
  input.value = text; input.focus(); input.select();
  run(look)();
}

// ---- one chat ----
/** The places of each term in the drawn text. Words may be split over bold parts and links, so whole blocks are looked at. */
function placesOf(root, terms) {
  const found = [], walk = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
  let block = null, nodes = [], text = '';
  const flush = () => {
    const f = fold(text), spots = terms.flatMap(t => { const a = []; for (let i = f.indexOf(t); i >= 0; i = f.indexOf(t, i + t.length)) a.push([i, i + t.length]); return a; }).sort((a, b) => a[0] - b[0]);
    const spot = (i, end) => { const n = nodes.findLast(n => end ? n.at < i : n.at <= i); return [n.node, i - n.at]; };
    for (const [a, b] of spots) { const r = new Range(); r.setStart(...spot(a)); r.setEnd(...spot(b, true)); found.push(r); }
    nodes = []; text = '';
  };
  for (let n; n = walk.nextNode();) {
    const own = n.parentElement.closest('p,li,h3,h4,pre,summary,button,option,textarea,div'); if (own.matches('option,textarea')) continue;
    if (own !== block) { flush(); block = own; }
    nodes.push({ node: n, at: text.length }); text += n.data;
  }
  flush();
  return found;
}
const paint = (all, on) => { CSS.highlights.set('found', new Highlight(...all)); CSS.highlights.set('foundHere', new Highlight(...(on ? [on] : []))); };
function goTo(range) {
  for (let d = range.startContainer.parentElement.closest('details:not([open])'); d; d = d.parentElement.closest('details:not([open])')) { d.open = true; if (d.dataset.key) S.toggled.set(d.dataset.key, true); }
  const log = $('log'), a = range.getBoundingClientRect(), b = log.getBoundingClientRect();
  if (a.top < b.top + 60 || a.bottom > b.bottom - 40) log.scrollTop += a.top - b.top - b.height / 3;
}
/** Scrolls to a message that was found and marks the words in it until something else is clicked. */
function showMessage(id, terms) {
  const box = $('msgs').querySelector(`[data-m="${CSS.escape(id)}"]`); if (!box) return;
  const all = placesOf(box, terms), r = all[0] ?? new Range(); if (!all.length) r.selectNodeContents(box);
  requestAnimationFrame(() => { goTo(r); paint(all, all[0]); addEventListener('mousedown', () => { if ($('findBar').hidden) paint([]); }, { once: true }); });
}

let found = [], foundAt = 0;
const findBar = $('findBar');
function findInChat(text) {
  if (!S.conv) return searchDialog(text);
  if (dlg.open) return;
  findBar.hidden = false;
  const t = $('findText'); if (text) t.value = text;
  t.focus(); t.select(); findAgain(true);
}
function findAgain(move) {
  const q = fold($('findText').value.trim());
  found = q ? placesOf($('msgs'), [q]) : [];
  foundAt = move ? 0 : Math.min(foundAt, Math.max(0, found.length - 1));
  showFound(move);
}
function showFound(move) {
  paint(found, found[foundAt]);
  $('findCount').textContent = found.length ? `${foundAt + 1}/${found.length}` : $('findText').value.trim() ? L("Yok") : '';
  $('findPrev').disabled = $('findNext').disabled = found.length < 2;
  if (move && found[foundAt]) goTo(found[foundAt]);
}
const stepFind = by => { if (!found.length) return; foundAt = (foundAt + by + found.length) % found.length; showFound(true); };
function closeFind() { findBar.hidden = true; found = []; paint([]); $('input').focus(); }
$('findText').placeholder = L("Bu sohbette bul"); $('findText').setAttribute('aria-label', L("Bu sohbette bul"));
for (const [id, icon, label, act] of [['findPrev', 'chevUp', L("Önceki"), () => stepFind(-1)], ['findNext', 'down', L("Sonraki"), () => stepFind(1)], ['findClose', 'x', L("Kapat"), closeFind]]) { $(id).innerHTML = ic(icon); $(id).dataset.tip = label; $(id).setAttribute('aria-label', label); $(id).onclick = act; }
$('findText').oninput = () => findAgain(true);
findBar.onkeydown = e => { if (e.key === 'Escape') { e.preventDefault(); closeFind(); } if (e.key === 'Enter' && e.target.id === 'findText' && !e.isComposing) { e.preventDefault(); stepFind(e.shiftKey ? -1 : 1); } };
// New messages and opened lists change where things are.
let findTimer;
new MutationObserver(() => { if (findBar.hidden) return; clearTimeout(findTimer); findTimer = setTimeout(() => { if (!S.conv) closeFind(); else findAgain(false); }, 150); }).observe($('msgs'), { childList: true, subtree: true });

$('searchBtn').innerHTML = `${ic('search')}<span class="grow">${L("Ara")}</span><kbd>Ctrl+K</kbd>`;
$('searchBtn').onclick = () => searchDialog();
document.addEventListener('keydown', e => {
  if (!e.ctrlKey || e.altKey || e.shiftKey || e.metaKey) return;
  // In the terminal these keys belong to the program that runs there.
  if (e.target.closest?.('.xterm')) return;
  if (e.code === 'KeyK' && (!dlg.open || dlg.className === 'search')) { e.preventDefault(); searchDialog(String(getSelection()).trim().slice(0, 100)); }
  if (e.code === 'KeyF') { e.preventDefault(); findInChat(String(getSelection()).trim().split('\n')[0].slice(0, 100)); }
});
