// Work on several PCs: whose turn it is, handing over and taking over.
const syncOf = p => p && S.sync?.enabled ? S.sync.projects[p.id] : null;
const away = () => { const p = project(), o = syncOf(p); return !!o && (!o.mine || S.sync.moving.includes(p.id)); };
function drawSync() {
  const p = project(), o = syncOf(p), moving = p && S.sync?.moving.includes(p.id), off = away();
  // Always there for an open project: before a chat repository is connected it leads to where one is.
  $('syncBtn').hidden = !p || off;
  $('syncBtn').innerHTML = ic('refresh') + `<span class="clip">${L("Öbür bilgisayara gönder")}</span>`;
  $('syncBtn').dataset.tip = S.sync?.enabled ? L("Çalışmayı durdurur, sohbeti ve dosyaları gönderir") : L("Önce Ayarlar > Eşitleme'den sohbet deponuzu bağlayın.");
  document.body.classList.toggle('away', off);
  $('away').hidden = !off;
  if (!off) return;
  if ($('resume')) $('resume').hidden = true;
  const text = moving ? L("Aktarılıyor. Dosyaların boyutuna göre birkaç dakika sürebilir.") : o.own ? L("Bu proje öbür bilgisayara bırakıldı.") : o.handed ? L("Bu projeyi {0} bilgisayarı size bıraktı.", o.name) : L("Bu proje şu anda {0} bilgisayarında. Sohbeti buradan okuyabilirsiniz.", o.name);
  $('away').innerHTML = `${moving ? '<span class="spin"></span>' : ''}<span class="grow">${esc(text)}</span>${moving ? '' : `<button type="button" class="btn ${o.handed ? 'main' : ''}">${L("Burada devam et")}</button>`}`;
}
const kept = r => { if (r?.kept) toast(L("Bu klasördeki farklı dosyalar git'te {0} dalında saklandı.", r.kept)); };
$('away').onclick = run(async e => {
  if (!e.target.closest('button')) return;
  const p = project(), o = syncOf(p), take = async force => kept(await api('POST', `/api/projects/${p.id}/take`, { force }));
  if (o.handed) return take(false);
  confirmDialog(L("Buradan devam edilsin mi?"), L("{0} bilgisayarı projeyi bırakmadı. Oradaki son dosya değişiklikleri buraya gelmez, orada süren çalışma durdurulur.", o.name), L("Burada devam et"), () => take(true));
});
$('syncBtn').onclick = run(() => {
  const p = project();
  if (!S.sync?.enabled) { settingsDialog('sync'); $('syncUrl')?.focus(); return; }
  const send = async body => {
    dlg.close();
    try { const { left } = await api('POST', `/api/projects/${p.id}/hand-over`, { allowPublic: false, ...body }); dialog(`<header><h2>${L("Gönderildi")}</h2></header><p>${esc(L("Hazır. Öbür bilgisayarda projeyi açıp Burada devam et düğmesine basın."))}</p><p class="dim">${esc(L("Yarım dosyalar GitHub'da orchestrator/devam adlı ayrı bir dala kondu, main değişmedi. Değişiklikler sekmesindeki Dallar bölümünde görebilirsiniz."))}</p>${left.length ? `<p class="dim small">${esc(L("Gönderilmeyenler:") + ' ' + left.join(', '))}</p>` : ''}<div class="acts"><button class="btn main" data-act="close">${L("Tamam")}</button></div>`, {}); }
    catch (x) {
      if (x.need === 'repo') return repoDialog(x.message, repo => send({ ...body, repo }));
      if (x.need === 'public') return confirmDialog(L("Yine de gönderilsin mi?"), x.message, L("Gönder"), () => send({ ...body, allowPublic: true }));
      throw x;
    }
  };
  dialog(`<header><h2>${L("Öbür bilgisayara gönderilsin mi?")}</h2></header><p class="dim">${esc(L("Bu projedeki çalışma durur. Sohbetler, plan ve bitmemiş dosyalar GitHub'daki özel depolarınıza gönderilir. Öbür bilgisayarda Burada devam et düğmesine basınca sürer."))}</p><p class="dim">${esc(L(".gitignore ile dışarıda bırakılan dosyalar ve şifre dosyaları gönderilmez."))}</p><div class="acts"><button class="btn" data-act="close">${L("Vazgeç")}</button><button class="btn main" data-act="ok">${L("Gönder")}</button></div>`, { ok: () => send({}) });
});
function repoDialog(text, ok) {
  dialog(`<header><h2>${L("Projenin GitHub deposu")}</h2></header><p class="dim">${esc(text)}</p><input dir="ltr" type="text" id="repoUrl" placeholder="https://github.com/ad/depo" aria-label="${L("Depo adresi")}"><div class="acts"><button class="btn" data-act="close">${L("Vazgeç")}</button><button class="btn main" data-act="ok">${L("Gönder")}</button></div>`, { ok: () => ok($('repoUrl').value) });
  $('repoUrl').focus();
}
// Projects of the other PCs that have no folder here yet.
const remoteHtml = () => !S.sync?.enabled ? '' : S.sync.available.map(p => `<div class="item proj remote" data-remote="${esc(p.id)}"><button data-act="getProject" data-id="${esc(p.id)}" data-side="right" data-tip="${esc(p.own ? L("Bu bilgisayardan kaldırdığınız proje. Geri almak için tıklayın.") : L("{0} bilgisayarından. Bu bilgisayara almak için tıklayın.", p.owner ?? '?'))}">${ic('plus')}<span class="clip">${esc(p.name)}</span></button><button class="icon" data-act="rmenu" aria-label="${esc(p.name)} ${L("menüsü")}" aria-haspopup="menu">${ic('dots')}</button></div>`).join('');
const hideProject = (id, hidden) => api('PUT', `/api/sync/projects/${id}/hidden`, { hidden });
const remoteMenu = (id, b) => openMenu(b, () => [{ icon: 'plus', label: L("Bu bilgisayara al"), act: () => getProject(id) },
  { icon: 'trash', label: L("Listeden kaldır"), sub: L("Hiçbir şey silinmez. Ayarlar > Eşitleme'den geri getirebilirsiniz."), act: () => hideProject(id, true) }]);
function getProject(id) {
  const p = S.sync.available.find(p => p.id === id); if (!p) return;
  dialog(`<header><h2>${esc(L("{0} bu bilgisayara alınsın mı?", p.name))}</h2></header><p class="dim">${esc(p.repo ? L("Bir klasör seçin. Proje GitHub'dan bu klasörün içine indirilir. Zaten indirdiyseniz projenin kendi klasörünü seçin.") : L("Proje dosyaları henüz GitHub'da değil, yalnızca sohbetler gelir. Projenin bu bilgisayardaki klasörünü seçin."))}</p><div class="acts"><button class="btn" data-act="close">${L("Vazgeç")}</button><button class="btn main" data-act="ok">${L("Klasör seç")}</button></div>`, {
    async ok(b) {
      let back = showWork(b, L("Klasör seçiliyor"));
      try {
        const at = await api('POST', '/api/sync/pick'); back(); if (!at) return;
        back = showWork(b, p.repo ? L("Proje alınıyor") : L("Sohbetler alınıyor"));
        const r = await api('POST', '/api/sync/projects/' + id, { path: at.path });
        dlg.close(); await load(); fresh(r.id); kept(r);
      } finally { back(); }
    }
  });
}
const syncSettings = () => {
  const s = S.sync ?? {}, when = s.last ? new Date(s.last).toLocaleTimeString(uiLocale, { hour: '2-digit', minute: '2-digit' }) : '';
  return `<p class="small dim" style="margin:6px 0 10px">${esc(L("Sohbetler, planlar ve ekler özel bir GitHub deposunda eşitlenir. Hesap girişleri ve bu ayarlar her bilgisayarda ayrı kalır."))}</p>` + (s.enabled
    ? `<div class="set1"><div>${esc(s.url)}<div class="sub">${s.error ? `<span class="err">${esc(s.error)}</span>` : esc(when ? L("Son eşitleme: {0}", when) : L("Eşitleniyor"))}</div></div><button class="btn" data-act="syncNow">${L("Şimdi eşitle")}</button></div><div class="set1"><div>${L("Bu bilgisayarın adı")}</div><input dir="auto" type="text" id="syncName" maxlength="40" aria-label="${L("Bu bilgisayarın adı")}" value="${esc(s.name)}"></div>
      ${s.hidden.length ? `<h3>${L("Listeden kaldırılan projeler")}</h3>` + s.hidden.map(p => `<div class="set1"><div>${esc(p.name)}</div><button class="btn" data-act="unhide" data-id="${esc(p.id)}">${L("Geri getir")}</button></div>`).join('') : ''}<div class="acts" style="justify-content:flex-start"><button class="btn" data-act="syncOff">${L("Bağlantıyı kes")}</button></div>`
    : `<label class="field">${L("Sohbet deposunun adresi")}<input dir="ltr" type="text" id="syncUrl" placeholder="https://github.com/ad/depo"></label><label class="field">${L("Bu bilgisayarın adı")}<input dir="auto" type="text" id="syncName" maxlength="40" value="${esc(s.name ?? '')}"></label>
      <p class="small dim" style="margin-top:12px">${esc(L("GitHub girişi istenirse açılan pencerede tamamlayın. Herkese açık bir depoya sohbet gönderilmez."))}</p><div class="acts" style="justify-content:flex-start"><button class="btn main" data-act="syncOn">${L("Bağla")}</button></div>`);
};
const syncActs = {
  unhide: b => hideProject(b.dataset.id, false),
  async syncOn(b) { const back = showWork(b, L("Bağlanıyor")); try { await api('PUT', '/api/sync', { url: $('syncUrl').value, name: $('syncName').value }); await load(); settingsDialog('sync'); } finally { back(); } },
  async syncNow(b) { const back = showWork(b, L("Eşitleniyor")); try { await api('POST', '/api/sync/now'); } finally { back(); } },
  syncOff: () => confirmDialog(L("Bağlantı kesilsin mi?"), L("Hiçbir sohbet silinmez, yalnızca eşitleme durur."), L("Bağlantıyı kes"), async () => { await api('DELETE', '/api/sync'); await load(); }),
};
function onSync(m) {
  S.sync = m.sync; drawProjects(); drawTop(); drawPanel();
  if (dlg.open && S.section === 'sync' && S.sync.enabled && document.activeElement?.id !== 'syncName') settingsDialog('sync');
}
