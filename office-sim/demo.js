/* Demo senaryosu: ../docs/EVENTS.md biçimindeki olaylar. [saniye, olay] */
(function () {
'use strict';
const N = { cl: ['Claude', 'claude', 'lead'], cx: ['Codex', 'codex', 'lead'], ge: ['Gemini', 'gemini', 'lead'], t1: ['Claude alt 1', 'claude', 'worker'], t2: ['Claude alt 2', 'claude', 'worker'], t3: ['Codex alt 1', 'codex', 'worker'], t4: ['Codex alt 2', 'codex', 'worker'], rv: ['Denetçi', 'gemini', 'reviewer'] };
const A = (id, state, text, taskId) => ({ v: 1, type: 'agent', runId: 'demo', agentId: 'demo-' + id, name: N[id][0], provider: N[id][1], role: N[id][2], state, text: text || '', taskId: taskId || null });
const X = id => ({ v: 1, type: 'agent.removed', runId: 'demo', agentId: 'demo-' + id }), R = (phase, text) => ({ v: 1, type: 'run', runId: 'demo', phase, text });
window.OFFICE_DEMO = { length: 118, events: [
  [0, R('propose', 'Hava durumu uygulaması')], [.5, A('cl', 'idle')], [1.6, A('cx', 'idle')], [2.7, A('ge', 'idle')],
  [6, A('cl', 'thinking', 'Önce veri kaynağını seçmeliyiz.')], [7, A('cx', 'thinking', 'Tek sayfa, hızlı açılış…')], [8, A('ge', 'thinking', 'Harita verisi büyük olabilir.')],
  [14, R('debate', 'Veriyi nerede saklayalım?')], [14, A('cl', 'debating')], [14.3, A('cx', 'debating')], [14.6, A('ge', 'debating')],
  [20, A('cl', 'debating', 'SQLite öneriyorum. Kurulum istemez, çevrimdışı çalışır.')], [24.5, A('cx', 'debating', 'Yalnızca önbellek lazım. JSON dosyası yetmez mi?')],
  [29, A('ge', 'debating', 'Saatlik veri birikince JSON yavaşlar.')], [33, A('cx', 'debating', 'Haklısın. SQLite olsun ama şemayı küçük tutalım.')], [37, A('cl', 'debating', 'Anlaştık: iki tablo, bir önbellek katmanı.')],
  [40, R('plan', 'SQLite, iki tablo, tek sayfa')], [40.5, A('cl', 'thinking', 'İşi dört göreve bölüyorum.')], [43, R('approval', 'Plan onaylandı')],
  [45, R('build', '4 görev paylaşıldı')], [45, A('cl', 'coding', 'Proje iskeleti hazırlanıyor')], [45.5, A('cx', 'coding', 'Derleme ayarları')], [46, A('ge', 'idle')],
  [49, A('t1', 'coding', 'Veritabanı şeması', 't1')], [50, A('t2', 'coding', 'Tahmin servisi', 't2')], [51, A('t3', 'coding', 'Arayüz bileşenleri', 't3')], [52, A('t4', 'coding', 'Şehir arama kutusu', 't4')],
  [60, A('cx', 'waiting_quota', 'Kotam doldu, şarja geçiyorum.')], [61, A('t4', 'waiting_quota', 'Ben de bekliyorum.', 't4')], [64, A('cl', 'coding', 'Codex dolana kadar arama kutusunu ben alıyorum.')],
  [69, A('t1', 'done', 'Şema hazır!', 't1')], [74, X('t1')], [75, A('t2', 'error', 'API anahtarı eksik, test kaldı.', 't2')], [80, A('t2', 'thinking', 'Ayar dosyasından okumalıyım.', 't2')], [84, A('t2', 'coding', 'Düzeltiyorum', 't2')],
  [82, A('cx', 'coding', 'Kota yenilendi, devam!')], [83, A('t4', 'coding', 'Arama kutusuna döndüm', 't4')], [90, A('t3', 'done', 'Arayüz tamam!', 't3')], [91, A('t2', 'done', 'Testler geçti!', 't2')], [93, A('t4', 'done', 'Arama çalışıyor!', 't4')],
  [95, X('t3')], [96, X('t2')], [96.5, R('review', 'Son denetim yapılıyor')], [96.5, A('rv', 'reviewing', 'Değişiklikleri okuyorum')], [97, X('t4')], [97, A('cl', 'idle')], [98, A('cx', 'idle')],
  [108, A('rv', 'done', 'Onaylandı!')], [108.5, R('done', 'Uygulama teslim edildi')], [109, A('cl', 'done', 'Harika iş çıkardık!')], [109.4, A('cx', 'done', 'Teslim!')], [109.8, A('ge', 'done', 'Kutlama zamanı!')]
].sort((a, b) => a[0] - b[0]) };
})();
