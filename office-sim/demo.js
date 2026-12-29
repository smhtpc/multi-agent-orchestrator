/* Demo senaryosu: ../docs/EVENTS.md biçimindeki olaylar. [saniye, olay] */
(function () {
'use strict';
const N = { cl: ['Claude', 'claude', 'lead'], cx: ['ChatGPT', 'codex', 'lead'], ge: ['Gemini', 'gemini', 'lead'], t1: [window.officeText("Claude alt 1"), 'claude', 'worker'], t2: [window.officeText("Claude alt 2"), 'claude', 'worker'], t3: [window.officeText("ChatGPT alt 1"), 'codex', 'worker'], t4: [window.officeText("ChatGPT alt 2"), 'codex', 'worker'], rv: [window.officeText("Denetçi"), 'gemini', 'reviewer'] };
const A = (id, state, text, taskId) => ({ v: 1, type: 'agent', runId: 'demo', agentId: 'demo-' + id, name: N[id][0], provider: N[id][1], role: N[id][2], state, text: text || '', taskId: taskId || null });
const X = id => ({ v: 1, type: 'agent.removed', runId: 'demo', agentId: 'demo-' + id }), R = (phase, text) => ({ v: 1, type: 'run', runId: 'demo', phase, text });
window.OFFICE_DEMO = { length: 118, events: [
  [0, R('propose', window.officeText("Hava durumu uygulaması"))], [.5, A('cl', 'idle')], [1.6, A('cx', 'idle')], [2.7, A('ge', 'idle')],
  [6, A('cl', 'thinking', window.officeText("Önce veri kaynağını seçmeliyiz."))], [7, A('cx', 'thinking', window.officeText("Tek sayfa, hızlı açılış…"))], [8, A('ge', 'thinking', window.officeText("Harita verisi büyük olabilir."))],
  [14, R('debate', window.officeText("Veriyi nerede saklayalım?"))], [14, A('cl', 'debating')], [14.3, A('cx', 'debating')], [14.6, A('ge', 'debating')],
  [20, A('cl', 'debating', window.officeText("SQLite öneriyorum. Kurulum istemez, çevrimdışı çalışır."))], [24.5, A('cx', 'debating', window.officeText("Yalnızca önbellek lazım. JSON dosyası yetmez mi?"))],
  [29, A('ge', 'debating', window.officeText("Saatlik veri birikince JSON yavaşlar."))], [33, A('cx', 'debating', window.officeText("Haklısın. SQLite olsun ama şemayı küçük tutalım."))], [37, A('cl', 'debating', window.officeText("Anlaştık: iki tablo, bir önbellek katmanı."))],
  [40, R('plan', window.officeText("SQLite, iki tablo, tek sayfa"))], [40.5, A('cl', 'thinking', window.officeText("İşi dört göreve bölüyorum."))], [43, R('approval', window.officeText("Plan onaylandı"))],
  [45, R('build', window.officeText("4 görev paylaşıldı"))], [45, A('cl', 'coding', window.officeText("Proje iskeleti hazırlanıyor"))], [45.5, A('cx', 'coding', window.officeText("Derleme ayarları"))], [46, A('ge', 'idle')],
  [49, A('t1', 'coding', window.officeText("Veritabanı şeması"), 't1')], [50, A('t2', 'coding', window.officeText("Tahmin servisi"), 't2')], [51, A('t3', 'coding', window.officeText("Arayüz bileşenleri"), 't3')], [52, A('t4', 'coding', window.officeText("Şehir arama kutusu"), 't4')],
  [60, A('cx', 'waiting_quota', window.officeText("Kotam doldu, şarja geçiyorum."))], [61, A('t4', 'waiting_quota', window.officeText("Ben de bekliyorum."), 't4')], [64, A('cl', 'coding', window.officeText("ChatGPT dolana kadar arama kutusunu ben alıyorum."))],
  [69, A('t1', 'done', window.officeText("Şema hazır!"), 't1')], [74, X('t1')], [75, A('t2', 'error', window.officeText("API anahtarı eksik, test kaldı."), 't2')], [80, A('t2', 'thinking', window.officeText("Ayar dosyasından okumalıyım."), 't2')], [84, A('t2', 'coding', window.officeText("Düzeltiyorum"), 't2')],
  [82, A('cx', 'coding', window.officeText("Kota yenilendi, devam!"))], [83, A('t4', 'coding', window.officeText("Arama kutusuna döndüm"), 't4')], [90, A('t3', 'done', window.officeText("Arayüz tamam!"), 't3')], [91, A('t2', 'done', window.officeText("Testler geçti!"), 't2')], [93, A('t4', 'done', window.officeText("Arama çalışıyor!"), 't4')],
  [95, X('t3')], [96, X('t2')], [96.5, R('review', window.officeText("Son denetim yapılıyor"))], [96.5, A('rv', 'reviewing', window.officeText("Değişiklikleri okuyorum"))], [97, X('t4')], [97, A('cl', 'idle')], [98, A('cx', 'idle')],
  [108, A('rv', 'done', window.officeText("Onaylandı!"))], [108.5, R('done', window.officeText("Uygulama teslim edildi"))], [109, A('cl', 'done', window.officeText("Harika iş çıkardık!"))], [109.4, A('cx', 'done', window.officeText("Teslim!"))], [109.8, A('ge', 'done', window.officeText("Kutlama zamanı!"))]
].sort((a, b) => a[0] - b[0]) };
})();
