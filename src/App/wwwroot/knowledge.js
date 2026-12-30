// What a project's agents remember, and how many tokens its chats have used.

function memoryDialog(pid) {
  let editing = null;
  const p = () => S.projects.find(x => x.id === pid), url = '/api/projects/' + pid + '/memory';
  const draw = () => {
    const box = n => `<div class="mnote" data-id="${esc(n.id)}"><textarea dir="auto" class="box" rows="3" maxlength="600" aria-label="${L("Not")}">${esc(n.text)}</textarea><div class="acts"><button class="btn" data-act="cancel">${L("Vazgeç")}</button><button class="btn main" data-act="save">${L("Kaydet")}</button></div></div>`;
    const row = n => editing === n.id ? box(n) : `<div class="mnote" data-id="${esc(n.id)}"><div><p dir="auto">${esc(n.text)}</p><span class="small dim">${esc(n.by === 'user' ? L("Siz") : pname(n.by))} · ${ago(n.at)}</span></div><button class="icon" data-act="edit" data-tip="${L("Düzenle")}" aria-label="${L("Düzenle")}">${ic('pen')}</button><button class="icon" data-act="remove" data-tip="${L("Sil")}" aria-label="${L("Sil")}">${ic('trash')}</button></div>`;
    dialog(`<header><h2>${L("Hafıza")}</h2>${closeBtn}</header><p class="dim small">${L("Claude ve ChatGPT bu notları her yeni sohbette okur. Çalışırken öğrendiklerini buraya kendileri de yazar.")}</p>
      <div id="mlist">${p().memory.map(row).join('') || (editing === '' ? '' : `<p class="dim">${L("Henüz not yok.")}</p>`)}${editing === '' ? box({ id: '', text: '' }) : ''}</div>${editing === null ? `<div class="acts"><button class="btn" data-act="add">${ic('plus')} ${L("Not ekle")}</button></div>` : ''}`, {
      add() { editing = ''; draw(); }, edit(b) { editing = b.closest('.mnote').dataset.id; draw(); }, cancel() { editing = null; draw(); },
      async save(b) { await put(b.closest('.mnote').dataset.id, b.closest('.mnote').querySelector('textarea').value); },
      async remove(b) { await put(b.closest('.mnote').dataset.id, ''); },
    }, 'mid memory');
    const t = dlg.querySelector('.mnote textarea'); if (t) { t.focus(); t.setSelectionRange(t.value.length, t.value.length); }
  };
  const put = async (id, text) => { p().memory = await api('PUT', url, { id, text }); editing = null; draw(); };
  // Agents may add notes while the list is open.
  dlg.refreshMemory = () => { if (editing === null && dlg.open && dlg.classList.contains('memory') && p()) draw(); };
  draw();
}

const PARTS = [['input', () => L("Yeni okunan")], ['output', () => L("Yazılan")], ['written', () => L("Önbelleğe yazılan")], ['cached', () => L("Önbellekten okunan")]];
const partsOf = u => ({ input: Math.max(0, u.input - u.cached - (u.written ?? 0)), output: u.output, written: u.written ?? 0, cached: u.cached });
const totalOf = u => u.input + u.output;
const sumUsage = list => list.reduce((a, u) => ({ input: a.input + u.input, cached: a.cached + u.cached, output: a.output + u.output, written: a.written + (u.written ?? 0) }), { input: 0, cached: 0, output: 0, written: 0 });

/** With a chat: what its tasks used. Otherwise all chats of the project. */
async function usageDialog(pid, cid) {
  const d = await api('GET', `/api/projects/${pid}/usage` + (cid ? '?chat=' + cid : '')), all = sumUsage(d.providers.map(x => x.usage)), total = totalOf(all), parts = partsOf(all);
  const share = n => total ? percent.format(n / total) : '';
  const name = r => r.kind === 'rest' ? L("Tartışma, plan, denetim ve sorular") : r.title;
  const rows = d.rows.map(r => `<tr><td>${r.kind === 'chat' ? `<button class="link clip" data-act="chat" data-id="${esc(r.id)}">${esc(r.title)}</button>` : `<span class="clip">${esc(name(r))}</span>`}</td><td>${cid ? esc([r.provider && pname(r.provider), r.model && mname(r.provider, r.model)].filter(Boolean).join(' · ')) : num(r.files)}</td><td>${num(r.tokens)}</td><td>${share(r.tokens)}</td></tr>`).join('');
  dialog(`<header>${d.back ? `<button class="icon" data-act="back" aria-label="${L("Tüm sohbetler")}" data-tip="${L("Tüm sohbetler")}">${ic('back')}</button>` : ''}<h2 class="clip">${L("Kullanım")} · ${esc(d.title)}</h2>${closeBtn}</header>
    <div class="ustats">${cid ? `<div><b>${num(d.tasks)}</b><span>${L("Biten görev")}</span></div>` : `<div><b>${num(d.rows.length)}</b><span>${L("Sohbet")}</span></div>`}<div><b>${num(d.files)}</b><span>${L("Değişen dosya")}</span></div>${d.providers.map(x => `<div><b>${num(totalOf(x.usage))}</b><span>${mark(x.id)} ${esc(pname(x.id))}</span></div>`).join('')}</div>
    <div class="uhead"><b>${L("Token")}</b><span>${num(total)}</span></div>
    <div class="ubar" role="img" aria-label="${esc(PARTS.map(([k, l]) => `${l()}: ${num(parts[k])}`).join(', '))}">${PARTS.filter(([k]) => parts[k] > 0).map(([k]) => `<i class="u-${k}" style="flex-grow:${parts[k]}"></i>`).join('')}</div>
    <div class="ukeys">${PARTS.map(([k, l]) => `<span><i class="u-${k}"></i>${l()} <b>${num(parts[k])}</b></span>`).join('')}</div>
    ${rows ? `<table class="utable"><thead><tr><th>${cid ? L("Görev") : L("Sohbet")}</th><th>${cid ? L("Ajan") : L("Dosya")}</th><th>${L("Token")}</th><th>${L("Pay")}</th></tr></thead><tbody>${rows}</tbody></table>` : ''}
    <p class="small dim">${L("Önbellekten okunan, kotadan yeni okunandan çok daha az harcar. Süren adımlar ve silinen sohbetler sayılmaz.")}</p>`,
    { chat: b => usageDialog(pid, b.dataset.id), back: () => usageDialog(pid) }, 'mid usagebox');
}
