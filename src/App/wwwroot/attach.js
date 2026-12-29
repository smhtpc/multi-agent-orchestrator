'use strict';
// Pictures and files added to a message: chosen, pasted or dropped. Each is uploaded at once and sent with the message.
let attached = [];
const MAX_FILES = 20, MAX_MB = 100;
const canSend = () => !!project() && (!!$('input').value.trim() || attached.length > 0);
const picture = f => /^image\/(png|jpeg|gif|webp)$/.test(f.type);
function drawAttached() {
  $('attached').hidden = !attached.length;
  $('attached').innerHTML = attached.map((a, i) => `<div class="att ${a.url ? 'pic' : ''}" title="${esc(a.name)}">${a.url ? `<img alt="${esc(a.name)}" src="${a.url}">` : `${ic('file')}<span class="clip">${esc(a.name)}</span>`}${a.id ? '' : '<span class="spin"></span>'}<button type="button" data-i="${i}" aria-label="${esc(L("{0} ekini kaldır", a.name))}">${ic('x')}</button></div>`).join('');
  $('send').disabled = !canSend();
}
function addFiles(list) {
  for (const f of list) {
    if (attached.length >= MAX_FILES) { toast(L("Bir mesaja en çok {0} dosya eklenebilir.", MAX_FILES)); break; }
    if (f.size > MAX_MB * 1048576) { toast(L("Bir dosya en çok {0} MB olabilir.", MAX_MB)); continue; }
    const a = { name: f.name || L("resim") + '.png', url: picture(f) ? URL.createObjectURL(f) : '' };
    attached.push(a);
    a.done = fetch('/api/attachments?name=' + encodeURIComponent(a.name), { method: 'POST', body: f }).then(async r => {
      const d = await r.json().catch(() => null);
      if (!r.ok) throw new Error(d?.error);
      a.id = d.id;
      if (!attached.includes(a)) api('DELETE', '/api/attachments/' + a.id).catch(() => { }); // Removed while it was uploading.
      drawAttached();
    }).catch(x => { // Also a dropped folder ends here: it cannot be read as a file.
      dropAttached(a);
      toast(L("{0} eklenemedi.", a.name) + (x instanceof TypeError || !x.message ? '' : ' ' + x.message));
    });
  }
  drawAttached();
}
function dropAttached(a) {
  attached = attached.filter(x => x !== a);
  if (a.url) URL.revokeObjectURL(a.url);
  drawAttached();
}
/** Waits for the uploads and gives the ids to send. */
async function uploaded() { await Promise.all(attached.map(a => a.done)); return attached.map(a => a.id); }
function clearAttached(ids) { for (const a of attached.filter(a => ids.includes(a.id))) dropAttached(a); }

const attachmentUrl = f => `/api/attachments/${S.conv.id}/${f.id}`;
const filesHtml = m => m.files?.length ? `<div class="files">${m.files.map(f => `<button class="att ${f.image ? 'pic' : ''}" data-act="attachment" data-id="${esc(f.id)}" data-name="${esc(f.name)}" ${f.image ? 'data-image' : ''} data-tip="${esc(f.name)}" aria-label="${esc(f.name)}">${f.image ? `<img alt="" src="${attachmentUrl(f)}">` : `${ic('file')}<span class="clip">${esc(f.name)}</span>`}</button>`).join('')}</div>` : '';
async function openAttachment(b) {
  const f = { id: b.dataset.id };
  if (!('image' in b.dataset)) return void await api('POST', attachmentUrl(f) + '/reveal');
  dialog(`<header><h2 class="clip">${esc(b.dataset.name)}</h2>${closeBtn}</header><div class="scroll shot"><img alt="${esc(b.dataset.name)}" src="${attachmentUrl(f)}"></div>`, {}, 'wide');
}

$('attach').innerHTML = ic('clip');
$('attach').onclick = () => $('filePick').click();
$('filePick').onchange = e => { addFiles([...e.target.files]); e.target.value = ''; $('input').focus(); };
$('attached').onclick = e => {
  const b = e.target.closest('button'), a = b && attached[+b.dataset.i]; if (!a) return;
  dropAttached(a);
  if (a.id) api('DELETE', '/api/attachments/' + a.id).catch(() => { });
};
document.addEventListener('paste', e => {
  const d = e.clipboardData, other = e.target.closest?.('input,textarea');
  // Office programs copy a picture of the text along with it. Then the text is what was meant.
  if (!d?.files.length || dlg.open || (other && other !== $('input')) || d.types.includes('text/plain')) return;
  e.preventDefault(); addFiles([...d.files]); $('input').focus();
});
const dragsFiles = e => e.dataTransfer?.types.includes('Files');
let dragTimer;
document.addEventListener('dragover', e => {
  if (!dragsFiles(e)) return;
  e.preventDefault();
  const ok = !dlg.open && !!project();
  e.dataTransfer.dropEffect = ok ? 'copy' : 'none';
  $('drop').hidden = !ok;
  clearTimeout(dragTimer); dragTimer = setTimeout(() => $('drop').hidden = true, 400); // dragover repeats while the files are held here.
});
document.addEventListener('drop', e => {
  if (!dragsFiles(e)) return;
  e.preventDefault(); $('drop').hidden = true;
  if (!dlg.open && project()) { addFiles([...e.dataTransfer.files]); $('input').focus(); }
});
