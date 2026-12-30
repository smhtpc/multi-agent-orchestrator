/*!
 * office-sim — çoklu ajan orkestratörü için piksel izometrik ofis.
 * Bağımlılığı yoktur. Klasik <script> olarak yüklenir, window.OfficeSim tanımlar.
 * Olay biçimi: ../docs/EVENTS.md, kullanım: README.md
 * Tuval yazı tipi Tiny5'ten üretildi (SIL OFL 1.1, fonts/OFL-Tiny5.txt).
 */
(function (root) {
'use strict';

/* ------------------------------------------------------------------ sabitler */
const GW = 16, GH = 13, WALL = 54;
const STATES = ['idle', 'thinking', 'debating', 'coding', 'reviewing', 'waiting_quota', 'done', 'error'];
// When embedded, use the host's language. Standalone demos retain Turkish.
window.officeText = key => key;
if (window.parent !== window) {
  try {
    if (window.parent.localizeMarkup) {
      window.parent.localizeMarkup(document);
      window.officeText = window.parent.L;
    }
  } catch { /* A cross-origin host has no shared language settings. */ }
}
const STATE_LABEL = {
  idle: window.officeText("Molada"), thinking: window.officeText("Düşünüyor"), debating: window.officeText("Tartışıyor"), coding: window.officeText("Kod yazıyor"), reviewing: window.officeText("İnceliyor"),
  waiting_quota: window.officeText("Kota bekliyor"), done: window.officeText("Tamamladı"), error: window.officeText("Hata"), offline: window.officeText("Çevrimdışı")
};
const STATE_COLOR = {
  idle: '#8fa3b8', thinking: '#f2c14e', debating: '#e86a92', coding: '#4cc9a0', reviewing: '#6aa9ff',
  waiting_quota: '#ff9f43', done: '#8bd450', error: '#ff5a5f', offline: '#5b6577'
};
const ROLE_LABEL = { lead: window.officeText("Lider"), worker: window.officeText("Alt ajan"), reviewer: window.officeText("Denetçi"), helper: window.officeText("Yardımcı") };
const PHASES = ['propose', 'debate', 'plan', 'approval', 'build', 'review', 'done'];
const PHASE_LABEL = { propose: window.officeText("Öneriler"), debate: window.officeText("Tartışma"), plan: window.officeText("Planlama"), approval: window.officeText("Onay"), build: window.officeText("Geliştirme"), review: window.officeText("Denetim"), done: window.officeText("Tamamlandı"), cancelled: window.officeText("İptal edildi"), failed: window.officeText("Başarısız") };
const PROVIDERS = {
  claude: { label: 'Claude', color: '#d9774f', cloth: '#d9774f', hat: 'beanie', hatColor: '#f0a07c', mark: 'spark' },
  codex: { label: 'ChatGPT', color: '#35c48d', cloth: '#2c3a42', hat: 'phones', hatColor: '#35c48d', mark: 'prompt' },
  gemini: { label: 'Gemini', color: '#5b8cff', cloth: '#4a74e0', hat: 'cap', hatColor: '#a98bff', mark: 'star' }
};
const EXTRA_COLORS = ['#c86bd6', '#e0b23c', '#4fb8d8', '#e8637a', '#7fbf5a', '#b98a5e', '#8c7bf0', '#3fae9a'];

const FONT = {"0":"34,3s,34,0","1":"g,6w,0,0","2":"5k,4o,40,0","3":"3s,4o,28,0","4":"2o,28,6w,0","5":"54,4o,20,0","6":"34,4o,20,0","7":"8,6g,o,0","8":"28,4o,28,0","9":"40,4o,34,0"," ":"0,0","!":"54,0","\"":"o,0,o,0","#":"28,6w,28,6w,28,0","$":"4g,c8,28,0","%":"40,1s,w,40,0","&":"28,4o,28,3k,0","'":"o,0","(":"34,3s,0",")":"3s,34,0","*":"28,1k,28,0","+":"w,34,w,0",",":"ao,0","-":"w,w,w,0",".":"3k,0","/":"68,o,0",":":"40,0",";":"b4,0","<":"w,28,3s,0","=":"28,28,28,0",">":"3s,28,w,0","?":"8,4o,g,0","@":"34,3s,4o,1c,0","A":"6o,14,14,6o,0","B":"6w,4o,4o,28,0","C":"34,3s,3s,28,0","D":"6w,3s,3s,34,0","E":"6w,4o,4o,3s,0","F":"6w,14,14,8,0","G":"34,3s,4o,6g,0","H":"6w,w,w,6w,0","I":"6w,0","J":"1s,3k,3c,0","K":"6w,w,28,3s,0","L":"6w,3k,3k,3k,0","M":"6w,g,w,g,6w,0","N":"6w,g,w,6w,0","O":"34,3s,3s,34,0","P":"6w,14,14,g,0","Q":"34,3s,3s,a8,0","R":"6w,14,14,5s,0","S":"40,4o,4o,20,0","T":"8,6w,8,0","U":"3c,3k,3k,3c,0","V":"8,1c,5c,1c,8,0","W":"1k,5c,1k,5c,1k,0","X":"3s,28,w,28,3s,0","Y":"8,g,68,g,8,0","Z":"5k,4o,48,3s,0","[":"6w,3s,0","\\":"o,68,0","]":"3s,6w,0","^":"g,8,g,0","_":"3k,3k,3k,0","`":"4,8,0","a":"2o,40,6o,0","b":"6w,40,2o,0","c":"2o,40,40,0","d":"2o,40,6w,0","e":"2o,4w,4g,0","f":"6o,14,0","g":"9s,b4,6o,0","h":"6w,g,68,0","i":"6s,0","j":"74,6s,0","k":"6w,w,5s,0","l":"6w,0","m":"6o,g,6o,g,68,0","n":"6o,g,68,0","o":"2o,40,2o,0","p":"ds,40,2o,0","q":"2o,40,ds,0","r":"6o,g,0","s":"4g,4w,28,0","t":"3c,40,0","u":"34,3k,6o,0","v":"1c,5c,1c,0","w":"1c,5c,1c,5c,1c,0","x":"5s,w,5s,0","y":"a8,3k,34,0","z":"5s,4w,40,0","{":"w,60,3s,0","|":"6w,0","}":"3s,60,w,0","~":"1s,w,1s,w,0","ç":"gw,b4,40,0","ğ":"9u,b8,6q,0","ı":"6o,0","ö":"2s,40,2s,0","ş":"io,c0,28,0","ü":"38,3k,6s,0","Ç":"34,i0,aw,28,0","Ğ":"34,3t,4q,6h,0","İ":"6y,0","Ö":"34,3u,3s,36,0","Ş":"40,iw,bs,20,0","Ü":"3c,3m,3k,3e,0","â":"2s,42,6s,0","î":"6q,4","û":"38,3m,6s,0","Â":"6o,16,15,6q,0","Î":"6x,2","Û":"3c,3m,3l,3e,0","é":"2o,50,4i,0","è":"2q,50,4g,0","ê":"2s,4y,4k,0","ë":"2s,4w,4k,0","á":"2o,44,6q,0","à":"2q,44,6o,0","ä":"2s,40,6s,0","ã":"2s,42,6s,2","å":"2q,45,6q,0","í":"6s,2","ì":"6s,0","ï":"6o,4","ó":"2o,44,2q,0","ò":"2q,44,2o,0","ô":"2s,42,2s,0","õ":"2s,42,2s,2","ú":"34,3o,6q,0","ù":"36,3o,6o,0","ñ":"6s,i,6c,2","ß":"6o,4o,28,0","É":"6w,4q,4p,3s,0","È":"6w,4p,4q,3s,0","Á":"6o,16,15,6o,0","À":"6o,15,16,6o,0","Ä":"6o,16,14,6q,0","Å":"6o,15,16,6p,0","Ó":"34,3u,3t,34,0","Ò":"34,3t,3u,34,0","Ô":"34,3u,3t,36,0","Ú":"3c,3m,3l,3c,0","Ñ":"6y,h,y,6x,0","–":"w,w,w,w,0","—":"w,w,w,w,w,0","…":"3k,0,3k,0,3k,0","·":"w,0","•":"w,34,w,0","“":"o,0,o,0","”":"o,0,o,0","‘":"o,0","’":"o,0","«":"w,28,0,w,28,0","»":"28,w,0,28,w,0","°":"g,14,g,0","×":"28,w,28,0","€":"w,34,54,3s,28,0","₺":"6w,40,3k,1s,0"};

/* ------------------------------------------------------------------ yardımcılar */
const clamp = (v, a, b) => v < a ? a : v > b ? b : v;
const rnd = (a, b) => a + Math.random() * (b - a);
const pick = a => a[Math.random() * a.length | 0];
function hash(s) { let h = 2166136261; for (let i = 0; i < s.length; i++) { h ^= s.charCodeAt(i); h = Math.imul(h, 16777619); } return h >>> 0; }
function shade(hex, f) {
  const n = parseInt(hex.slice(1), 16), c = [n >> 16, n >> 8 & 255, n & 255].map(v => Math.round(f > 1 ? v + (255 - v) * (f - 1) : v * f));
  return '#' + c.map(v => clamp(v, 0, 255).toString(16).padStart(2, '0')).join('');
}
function mkCanvas(w, h) { const c = document.createElement('canvas'); c.width = Math.max(1, w); c.height = Math.max(1, h); return c; }
const SX = (x, y) => (x - y) * 16, SY = (x, y, z) => (x + y) * 8 - (z || 0);

/* Kenar yumuşatması olmayan çokgen; tuvalin kendi fill'i pikselleri bulanıklaştırır. */
function poly(ctx, pts, color) {
  ctx.fillStyle = color;
  let y0 = Infinity, y1 = -Infinity;
  for (const p of pts) { y0 = Math.min(y0, p[1]); y1 = Math.max(y1, p[1]); }
  for (let y = Math.floor(y0); y < Math.ceil(y1); y++) {
    const cy = y + .5, xs = [];
    for (let i = 0; i < pts.length; i++) {
      const a = pts[i], b = pts[(i + 1) % pts.length];
      if ((a[1] <= cy) !== (b[1] <= cy)) xs.push(a[0] + (cy - a[1]) * (b[0] - a[0]) / (b[1] - a[1]));
    }
    xs.sort((a, b) => a - b);
    for (let i = 0; i + 1 < xs.length; i += 2) {
      const l = Math.round(xs[i]), r = Math.round(xs[i + 1]);
      if (r > l) ctx.fillRect(l, y, r - l, 1);
    }
  }
}
function outline(cv, color) {
  const w = cv.width, h = cv.height, ctx = cv.getContext('2d'), d = ctx.getImageData(0, 0, w, h).data;
  ctx.fillStyle = color;
  const on = (x, y) => x >= 0 && y >= 0 && x < w && y < h && d[(y * w + x) * 4 + 3] > 0;
  for (let y = 0; y < h; y++) for (let x = 0; x < w; x++)
    if (!on(x, y) && (on(x - 1, y) || on(x + 1, y) || on(x, y - 1) || on(x, y + 1))) ctx.fillRect(x, y, 1, 1);
}

/* ------------------------------------------------------------------ yazı */
const glyphs = {};
for (const k in FONT) glyphs[k] = FONT[k].split(',').map(v => parseInt(v, 36));
const glyph = ch => glyphs[ch] || glyphs[ch.normalize('NFD')[0]] || glyphs['?'] || [0];
// Measure and draw whole runs so the browser can shape Arabic and Devanagari.
const needsShaping = /[\u0600-\u06ff\u0900-\u097f\u3400-\u9fff]/;
let measureContext;
function textW(s) {
  if (needsShaping.test(s)) {
    measureContext ??= document.createElement('canvas').getContext('2d');
    measureContext.font = '10px sans-serif';
    return Math.ceil(measureContext.measureText(s).width);
  }
  let w = 0; for (const ch of s) w += glyph(ch).length; return w; }
/* skew: harf harf iniş (+1) ya da çıkış (-1), harflerin içi eğilmez ki okunaklı kalsın; duvar ve zemin yazıları için */
function drawText(ctx, s, x, y, color, skew) {
  ctx.fillStyle = color;
  if (needsShaping.test(s)) {
    ctx.save();
    ctx.font = '10px sans-serif';
    ctx.direction = /[\u0600-\u06ff]/.test(s) ? 'rtl' : 'ltr';
    ctx.textAlign = 'left';
    ctx.translate(x, y);
    if (skew) ctx.transform(1, skew / 2, 0, 1, 0, 0);
    ctx.fillText(s, 0, 9);
    ctx.restore();
    return;
  }
  let cx = 0;
  for (const ch of s) {
    const oy = skew ? Math.floor(cx / 2) * skew : 0;
    if (!glyphs[ch] && /[А-Яа-яЁё]/.test(ch)) {
      ctx.font = '9px sans-serif';
      ctx.fillText(ch, x + cx, y + oy + 9, glyph(ch).length);
      cx += glyph(ch).length;
      continue;
    }
    for (const m of glyph(ch)) { for (let j = 0; j < 11; j++) if (m >> j & 1) ctx.fillRect(x + cx, y + j + oy, 1, 1); cx++; }
  }
}
function wrap(s, maxW, maxLines) {
  const out = []; let line = '';
  for (let word of String(s).replace(/\s+/g, ' ').trim().split(' ')) {
    while (textW(word) > maxW) {
      let i = 1; while (textW(word.slice(0, i + 1)) <= maxW) i++;
      if (line) { out.push(line); line = ''; }
      out.push(word.slice(0, i)); word = word.slice(i);
    }
    const t = line ? line + ' ' + word : word;
    if (textW(t) > maxW) { out.push(line); line = word; } else line = t;
  }
  if (line) out.push(line);
  if (out.length > maxLines) { out.length = maxLines; let l = out[maxLines - 1]; while (l && textW(l + '…') > maxW) l = l.slice(0, -1); out[maxLines - 1] = l.trimEnd() + '…'; }
  return out;
}

/* ------------------------------------------------------------------ mobilya pişirme */
function box(x, y, z, w, d, h, color, o) { return Object.assign({ x, y, z, w, d, h, color }, o); }
/* Yüzeye yapışık dikdörtgen. 'y' yüzü sola bakar (sağa doğru iner), 'x' yüzü sağa bakar (sola doğru iner). */
function faceRect(ctx, face, bx, by, u, v, w, h, color) {
  ctx.fillStyle = color;
  for (let i = u; i < u + w; i++) {
    if (face === 'y') ctx.fillRect(bx + i, by + Math.floor(i / 2) - v - h, 1, h);
    else ctx.fillRect(bx - i - 1, by + Math.floor(i / 2) - v - h, 1, h);
  }
}
function bake(def) {
  let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
  const a = { x0: Infinity, y0: Infinity, z0: Infinity, x1: -Infinity, y1: -Infinity, z1: -Infinity };
  for (const b of def.boxes) {
    a.x0 = Math.min(a.x0, b.x); a.x1 = Math.max(a.x1, b.x + b.w); a.y0 = Math.min(a.y0, b.y); a.y1 = Math.max(a.y1, b.y + b.d);
    a.z0 = Math.min(a.z0, b.z); a.z1 = Math.max(a.z1, b.z + b.h);
    x0 = Math.min(x0, SX(b.x, b.y + b.d)); x1 = Math.max(x1, SX(b.x + b.w, b.y));
    y0 = Math.min(y0, SY(b.x, b.y, b.z + b.h)); y1 = Math.max(y1, SY(b.x + b.w, b.y + b.d, b.z));
  }
  const pad = def.pad || 2, ox = Math.floor(x0) - pad, oy = Math.floor(y0) - pad;
  const cv = mkCanvas(Math.ceil(x1) - ox + pad, Math.ceil(y1) - oy + pad), ctx = cv.getContext('2d', { willReadFrequently: true });
  const P = (x, y, z) => [Math.round(SX(x, y)) - ox, Math.round(SY(x, y, z)) - oy];
  for (const b of def.boxes) {
    const X = b.x + b.w, Y = b.y + b.d, Z = b.z + b.h;
    poly(ctx, [P(b.x, Y, Z), P(X, Y, Z), P(X, Y, b.z), P(b.x, Y, b.z)], b.left || shade(b.color, .84));
    poly(ctx, [P(X, Y, Z), P(X, b.y, Z), P(X, b.y, b.z), P(X, Y, b.z)], b.right || shade(b.color, .66));
    poly(ctx, [P(b.x, b.y, Z), P(X, b.y, Z), P(X, Y, Z), P(b.x, Y, Z)], b.top || b.color);
    if (b.h > 3 && !b.flat) { // ön üst kenar ışığı
      const l = P(b.x, Y, Z), r = P(X, Y, Z), c = shade(b.top || b.color, 1.25);
      ctx.fillStyle = c; for (let i = 0; i < r[0] - l[0]; i++) ctx.fillRect(l[0] + i, l[1] + Math.floor(i / 2), 1, 1);
    }
  }
  if (def.decor) def.decor(ctx, P);
  outline(cv, def.line || '#1c1b2b');
  return Object.assign(a, { img: cv, ox, oy, draw: def.draw, sx0: ox, sy0: oy, sx1: ox + cv.width, sy1: oy + cv.height });
}

/* ------------------------------------------------------------------ karakter çizimi */
const HEAD_F = ['....HHHHHH....', '..HHHHHHHHHH..', '..HHHHHHHHHH..', '.HHHHHHHHHHHH.', '.HHHHhSSSShHH.', '.HHHhSSSSSSSh.',
  '.HHhsSSESSES..', '.hHhsSSESSES..', '..hssSSSSSSS..', '...ssSSMMSS...', '....ssssss....'];
const HEAD_B = ['....HHHHHH....', '..HHHHHHHHHH..', '..HHHHHHHHHH..', '.HHHHHHHHHHHH.', '.HHHHHHHHHHHH.', '.HHHHHHHHHHHH.',
  '.hHHHHHHHHHHs.', '.hHHHHHHHHHss.', '..hHHHHHHHHs..', '..hhHHHHHHh...', '....hhhhhh....'];
const BODY = ['....CCCCCC....', '...CCCCCCLC...', '...cCCCCLCC...', '...cCCCCCCC...', '...cCCCCCCC...', '...ccCCCCCC...'];
const MARKS = { spark: ['.#.', '###', '.#.'], prompt: ['#..', '.#.', '#..'], star: ['.#.', '###', '.#.'], dot: ['##.', '##.', '...'], you: ['#.#', '###', '.#.'] };
const HAIR = ['#3a2a24', '#5a3a28', '#23212e', '#8a5a34', '#c9a15a', '#6b3230'], SKIN = ['#f3c9a4', '#e0a97e', '#b97d56', '#8a5a3c', '#f7d8bd'];
const SPR_W = 22, SPR_H = 32, BASE_Y = 29;
const spriteCache = new Map();

function stamp(ctx, rows, x, y, map) {
  rows.forEach((r, j) => { for (let i = 0; i < r.length; i++) { const c = map[r[i]]; if (c) { ctx.fillStyle = c; ctx.fillRect(x + i, y + j, 1, 1); } } });
}
/* look: {key,cloth,hair,skin,pants,hat,hatColor,mark,small}; dir: SE|SW|NE|NW */
function sprite(look, dir, pose, fr) {
  const key = look.key + dir + pose + fr; let cv = spriteCache.get(key); if (cv) return cv;
  if (spriteCache.size > 1500) spriteCache.clear();
  const back = dir === 'NE' || dir === 'NW', flip = dir === 'SW' || dir === 'NW';
  const c = mkCanvas(SPR_W, SPR_H), x = c.getContext('2d', { willReadFrequently: true }), L = 4;
  const R = (col, a, b, w, h) => { x.fillStyle = col; x.fillRect(L + a, b, w, h); };
  const C = look.cloth, cd = shade(C, .72), P = look.pants, pd = shade(P, .7), S = look.skin, sh = '#e9e4d8';
  const sit = pose === 'sit' || pose === 'type', walk = pose === 'walk', legH = sit ? 3 : look.small ? 3 : 5;
  const bob = walk && fr % 2 ? 1 : 0;
  const bodyRows = look.small ? BODY.slice(0, 2).concat(BODY.slice(4)) : BODY;
  const legTop = BASE_Y - legH, bodyTop = legTop - bodyRows.length + bob * -1, headTop = bodyTop - 10;
  // bacaklar
  if (sit) {
    if (back) { R(pd, 4, legTop, 6, 2); }
    else { R(P, 6, legTop, 6, 2); R(pd, 9, legTop + 1, 3, 2); R(P, 6, legTop + 1, 3, 2); R(sh, 6, legTop + 3, 3, 1); R(sh, 9, legTop + 3, 3, 1); }
  } else {
    const l = walk && fr === 0 ? 2 : 0, r = walk && fr === 2 ? 2 : 0;
    R(pd, 4, legTop - bob, 3, legH - l + bob); R(P, 7, legTop - bob, 3, legH - r + bob);
    R(sh, 4 + (back ? 0 : 1), BASE_Y - 1 - l, 3, 1); R(sh, 7 + (back ? 0 : 1), BASE_Y - 1 - r, 3, 1);
  }
  const armH = look.small ? 3 : 4;
  const arm = (ax, ay, col) => { R(col, ax, ay, 2, armH); R(S, ax, ay + armH, 2, 1); };
  const armUp = (ax, col) => { R(col, ax, bodyTop - 3, 2, 5); R(S, ax, bodyTop - 5, 2, 2); };
  if (pose === 'cheer') { armUp(1, cd); }
  else if (pose === 'type') { if (back) R(cd, 2, bodyTop + 1, 2, 3); }
  else arm(2, bodyTop + 1 + (walk ? (fr === 0 ? -1 : fr === 2 ? 1 : 0) : 0), cd);
  stamp(x, bodyRows, L, bodyTop, { C, c: cd, L: shade(C, 1.25) });
  const mk = MARKS[look.mark] || MARKS.dot, mc = look.markColor;
  stamp(x, mk, L + 6, bodyTop + (look.small ? 1 : 2), { '#': mc });
  if (pose === 'cheer') armUp(11, C);
  else if (pose === 'talk') { R(C, 10, bodyTop + 1, 2, 2); R(C, 11, bodyTop - 1 + fr, 2, 2); R(S, 12, bodyTop - 3 + fr, 2, 2); }
  else if (pose === 'type') { R(C, 10, bodyTop + 1, 3, 2); R(S, 12, bodyTop + (fr ? 0 : 1), 2, 2); if (back) R(S, 1, bodyTop + (fr ? 1 : 0), 2, 2); }
  else arm(10, bodyTop + 1 + (walk ? (fr === 0 ? 1 : fr === 2 ? -1 : 0) : 0), C);
  // baş
  const H = look.hair, blink = pose === 'blink';
  stamp(x, back ? HEAD_B : HEAD_F, L, headTop, { H, h: shade(H, .72), S, s: shade(S, .82), E: blink ? shade(S, .7) : '#231f2b', M: shade(S, .7) });
  const K = look.hatColor, kd = shade(K || '#888888', .75);
  if (look.hat === 'beanie') {
    R(K, 4, headTop - 1, 6, 1); R(K, 2, headTop, 10, 3); R(kd, 1, headTop + 3, 12, 1); R(kd, 1, headTop + 2, 12, 1); R(shade(K, 1.4), 6, headTop - 3, 2, 2);
  } else if (look.hat === 'phones') {
    R(K, 3, headTop - 1, 8, 1); R(K, 1, headTop, 2, 5); R(K, 11, headTop, 2, back ? 5 : 3); R(K, 1, headTop + 5, 3, 4); R(kd, 1, headTop + 8, 3, 1);
    if (back) { R(K, 11, headTop + 5, 3, 4); R(kd, 11, headTop + 8, 3, 1); }
  } else if (look.hat === 'cap') {
    R(K, 3, headTop - 1, 8, 1); R(K, 2, headTop, 10, 3); R(K, 1, headTop + 2, 12, 2);
    if (!back) R(kd, 6, headTop + 4, 9, 1); else R(kd, 5, headTop + 3, 4, 1);
  } else if (look.hat === 'crown') {
    R(K, 3, headTop - 1, 8, 2); R(K, 3, headTop - 3, 2, 2); R(K, 6, headTop - 3, 2, 2); R(K, 9, headTop - 3, 2, 2);
  }
  outline(c, '#1c1b2b');
  if (flip) { cv = mkCanvas(SPR_W, SPR_H); const f = cv.getContext('2d'); f.translate(SPR_W, 0); f.scale(-1, 1); f.drawImage(c, 0, 0); } else cv = c;
  cv.headTop = headTop; spriteCache.set(key, cv); return cv;
}

const CAT = {
  walk0: ['.........o.o', 'o........ooo', 'o........owo', '.oooooooooo.', '.ooooooooo..', '.oooooooo...', '.o.o...o.o..'],
  walk1: ['.........o.o', '.o.......ooo', 'o........owo', '.oooooooooo.', '.ooooooooo..', '.oooooooo...', '..oo...oo...'],
  sleep: ['............', '............', '....oooo....', '..oooooooo..', '.oooooooo.o.', '.ooooooooooo', '..ooooooooo.']
};
const catCache = {};
function catSprite(k, flip) {
  const id = k + flip; if (catCache[id]) return catCache[id];
  const c = mkCanvas(16, 11), x = c.getContext('2d', { willReadFrequently: true });
  if (flip) { x.translate(16, 0); x.scale(-1, 1); }
  stamp(x, CAT[k], 2, 2, { o: '#e9a04b', w: '#fff3df' });
  x.setTransform(1, 0, 0, 1, 0, 0); outline(c, '#1c1b2b'); return catCache[id] = c;
}

const ICONS = {
  idle: ['.......', '.####..', '.#####.', '.####.#', '.#####.', '..##...', '.......'],
  thinking: ['.......', '.......', '.......', '#..#..#', '.......', '.......', '.......'],
  debating: ['#####..', '#...#..', '#.####.', '###...#', '..#...#', '..####.', '.....#.'],
  coding: ['.......', '..#.#..', '.#...#.', '#.....#', '.#...#.', '..#.#..', '.......'],
  reviewing: ['.###...', '#...#..', '#...#..', '#...#..', '.####..', '.....#.', '......#'],
  waiting_quota: ['#######', '.#...#.', '..###..', '...#...', '..#.#..', '.#.#.#.', '#######'],
  done: ['.......', '......#', '.....#.', '#...#..', '.#.#...', '..#....', '.......'],
  error: ['...#...', '...#...', '...#...', '...#...', '.......', '...#...', '.......'],
  offline: ['.......', '.#...#.', '..#.#..', '...#...', '..#.#..', '.#...#.', '.......']
};
function drawIcon(ctx, k, x, y, col) { stamp(ctx, ICONS[k] || ICONS.idle, x, y, { '#': col }); }

/* ------------------------------------------------------------------ yerleşim */
const DESKS = [];
for (const y of [1, 4, 7]) for (const x of [7, 10, 13]) DESKS.push({ x, y });
const PODS = [8, 10, 12, 14];
const spot = (key, tx, ty, px, py, face, pose, z) => ({ key, tx, ty, px, py, face, pose, z });
const SPOTS = {
  desk: DESKS.map((d, i) => spot('desk' + i, d.x + 1, d.y + 1, d.x + .95, d.y + 1.42, 'NE', 'sit', 5)),
  meet: [
    spot('m0', 1, 2, 1.45, 2.45, 'SE', 'sit', 5), spot('m1', 4, 2, 4.6, 2.45, 'NW', 'sit', 5),
    spot('m2', 1, 3, 1.45, 3.45, 'SE', 'sit', 5), spot('m3', 4, 3, 4.6, 3.45, 'NW', 'sit', 5),
    spot('m4', 1, 4, 1.45, 4.45, 'SE', 'sit', 5), spot('m5', 4, 4, 4.6, 4.45, 'NW', 'sit', 5),
    spot('m6', 2, 1, 3, 1.4, 'SW', 'sit', 5), spot('m7', 2, 5, 3, 5.6, 'NE', 'sit', 5)],
  pod: PODS.map((x, i) => spot('pod' + i, x, 11, x + .5, 11.5, 'SW', 'stand', 3)),
  lounge: [
    spot('s0', 1, 9, .62, 9.5, 'SE', 'sit', 6), spot('s1', 1, 10, .62, 10.5, 'SE', 'sit', 6), spot('s2', 1, 11, .62, 11.5, 'SE', 'sit', 6),
    spot('c0', 1, 7, 1.45, 7.5, 'NW', 'stand', 0), spot('b0', 4, 9, 4.5, 9.5, 'SW', 'sit', 4), spot('b1', 4, 11, 4.5, 11.5, 'NW', 'sit', 4),
    spot('c1', 1, 8, 1.45, 8.4, 'NW', 'stand', 0), spot('w0', 3, 7, 3.5, 7.5, 'SE', 'stand', 0), spot('w1', 5, 7, 5.5, 7.5, 'SW', 'stand', 0)]
};
const DOOR = { x: .5, y: 6.5 };

function buildScene() {
  const blocked = Array.from({ length: GH }, () => new Array(GW).fill(false)), cost = blocked.map(r => r.map(() => 0));
  const block = (x, y, w, d) => { for (let j = y; j < y + d; j++) for (let i = x; i < x + w; i++) if (blocked[j]) blocked[j][i] = true; };
  const items = [], add = def => { const s = bake(def); if (def.id) s.id = def.id; items.push(s); return s; };
  const plant = (x, y) => { block(Math.floor(x), Math.floor(y), 1, 1); add({ pad: 8, boxes: [box(x + .28, y + .28, 0, .44, .44, 8, '#c4694a')], decor(c, P) {
    const [px, py] = P(x + .5, y + .5, 8); [[0, -6, 5, '#3f8f58'], [-4, -3, 4, '#357a4d'], [4, -4, 4, '#4fa567'], [1, -11, 4, '#5cb874'], [-2, -8, 3, '#46995f']].forEach(([a, b, r, col]) => {
      c.fillStyle = col; for (let j = -r; j <= r; j++) { const w = Math.round(Math.sqrt(r * r - j * j)); c.fillRect(px + a - w, Math.max(0, py + b + j), w * 2, 1); } }); } }); };

  // masalar
  DESKS.forEach((d, i) => {
    block(d.x, d.y, 2, 1); cost[d.y + 1][d.x] = cost[d.y + 1][d.x + 1] = 4;
    const wood = '#d9a066', leg = '#8a5a3c', m = { x: d.x + .75, y: d.y + .25 };
    add({ boxes: [box(d.x + .05, d.y + .1, 0, .12, .8, 10, leg), box(d.x + 1.4, d.y + .1, 0, .5, .8, 10, '#b57f4e'), box(d.x, d.y + .05, 10, 2, .9, 3, wood),
      box(m.x + .45, m.y - .05, 13, .3, .25, 2, '#4a4f63'), box(m.x, m.y, 15, 1.25, .12, 13, '#3a3f52')],
      decor(c, P) {
        let p = P(d.x + 1.4, d.y + .9, 0); faceRect(c, 'y', p[0], p[1], 2, 6, 4, 1, '#7a5030'); faceRect(c, 'y', p[0], p[1], 2, 2, 4, 1, '#7a5030');
        p = P(d.x + .62, d.y + .72, 13); poly(c, [[p[0], p[1]], [p[0] + 14, p[1] + 7], [p[0] + 10, p[1] + 9], [p[0] - 4, p[1] + 2]], '#eceff4');
        p = P(d.x + .22, d.y + .4, 13);
        if (i % 3 === 0) { c.fillStyle = '#e8637a'; c.fillRect(p[0] - 2, p[1] - 4, 4, 5); c.fillStyle = '#5a2f2a'; c.fillRect(p[0] - 1, p[1] - 4, 2, 1); }
        else if (i % 3 === 1) poly(c, [[p[0], p[1] - 3], [p[0] + 8, p[1] + 1], [p[0], p[1] + 5], [p[0] - 8, p[1] + 1]], '#fff6de');
        else { c.fillStyle = '#c4694a'; c.fillRect(p[0] - 2, p[1] - 2, 4, 3); c.fillStyle = '#5cb874'; c.fillRect(p[0] - 3, p[1] - 6, 2, 4); c.fillRect(p[0], p[1] - 7, 2, 5); }
      },
      draw(ctx, ox, oy, sim) { drawScreen(ctx, ox + Math.round(SX(m.x, m.y + .12)), oy + Math.round(SY(m.x, m.y + .12, 15)), sim, i); } });
    add({ boxes: [box(d.x + .85, d.y + 1.3, 0, .2, .2, 4, '#3a3f52'), box(d.x + .62, d.y + 1.1, 3, .66, .6, 3, '#56607a')] });
    add({ boxes: [box(d.x + .66, d.y + 1.76, 6, .58, .1, 5, '#6b7694')] });
  });

  // toplantı masası ve tabureler
  block(2, 2, 2, 3);
  add({ boxes: [box(2.7, 3, 0, .6, 1, 9, '#6b4a38'), box(2, 2, 9, 2, 3, 3, '#a8694a')], decor(c, P) {
    [[2.35, 2.5], [3.45, 2.6], [2.35, 4.3], [3.5, 4.4]].forEach(([x, y], k) => { const p = P(x, y, 12); poly(c, [[p[0], p[1] - 2], [p[0] + 6, p[1] + 1], [p[0], p[1] + 4], [p[0] - 6, p[1] + 1]], k % 2 ? '#fff6de' : '#dfe7f2'); });
    const p = P(3, 3.5, 12); c.fillStyle = '#4cc9a0'; c.fillRect(p[0] - 1, p[1] - 5, 3, 6); c.fillStyle = '#e86a92'; c.fillRect(p[0] - 2, p[1] - 8, 5, 3);
  } });
  SPOTS.meet.forEach(s => { cost[s.ty][s.tx] = 5; add({ boxes: [box(s.px - .12, s.py - .12, 0, .24, .24, 4, '#3a3f52'), box(s.px - .28, s.py - .28, 4, .56, .56, 2, '#e8637a')] }); });

  // sunucu dolabı
  block(6, 0, 1, 1);
  add({ boxes: [box(6.05, .08, 0, .85, .8, 44, '#39405a')], decor(c, P) {
    const p = P(6.05, .88, 0); for (let k = 0; k < 6; k++) faceRect(c, 'y', p[0], p[1], 2, 4 + k * 6, 10, 4, '#1f2438');
  }, draw(ctx, ox, oy, sim) {
    const bx = ox + Math.round(SX(6.05, .88)), by = oy + Math.round(SY(6.05, .88, 0)), t = sim.time * 3 | 0;
    for (let k = 0; k < 6; k++) for (let j = 0; j < 4; j++) if ((hash(k + ':' + j + ':' + (t + j)) & 3) !== 0) faceRect(ctx, 'y', bx, by, 3 + j * 2, 6 + k * 6, 1, 1, j === 3 && sim.hasError ? '#ff5a5f' : ['#4cc9a0', '#6aa9ff', '#f2c14e', '#4cc9a0'][j]);
  } });

  // mutfak tezgâhı
  block(0, 7, 1, 2);
  add({ boxes: [box(.05, 7.05, 0, .8, 1.9, 13, '#7fb0a8', { top: '#f0e6d2' }), box(.15, 7.2, 13, .5, .6, 13, '#c94f4f'), box(.2, 8.3, 13, .4, .4, 5, '#dfe7f2')], decor(c, P) {
    let p = P(.85, 7.05, 0); faceRect(c, 'x', p[0], p[1], 14, 2, 1, 8, '#4f7f78'); faceRect(c, 'x', p[0], p[1], 11, 7, 1, 2, '#f0e6d2'); faceRect(c, 'x', p[0], p[1], 17, 7, 1, 2, '#f0e6d2');
    p = P(.65, 7.2, 13); faceRect(c, 'x', p[0], p[1], 2, 1, 5, 6, '#3a1f24'); faceRect(c, 'x', p[0], p[1], 3, 1, 3, 2, '#fff6de'); faceRect(c, 'x', p[0], p[1], 2, 9, 2, 2, '#f2c14e');
  }, draw(ctx, ox, oy, sim) { const x = ox + SX(.6, 7.5) | 0, y = oy + SY(.6, 7.5, 28) | 0; ctx.fillStyle = 'rgba(255,255,255,.55)'; for (let k = 0; k < 3; k++) { const u = (sim.time * .5 + k / 3) % 1; ctx.fillRect(x + Math.round(Math.sin(u * 7 + k) * 2), y - Math.round(u * 10), 1, 2); } } });

  // koltuk, sehpa, puflar
  block(0, 9, 1, 3);
  add({ boxes: [box(.02, 9, 0, .22, 3, 18, '#46689c')] });
  add({ boxes: [box(.26, 9, 0, .74, 3, 7, '#5d84bd')], decor(c, P) { const p = P(1, 9, 0); faceRect(c, 'x', p[0], p[1], 16, 1, 1, 5, '#2f4a75'); faceRect(c, 'x', p[0], p[1], 32, 1, 1, 5, '#2f4a75'); } });
  block(2, 10, 1, 1);
  add({ boxes: [box(2.45, 10.4, 0, .2, .2, 6, '#6b4a38'), box(2.1, 10.05, 6, .9, .9, 2, '#d9a066')], decor(c, P) { const p = P(2.5, 10.5, 8); poly(c, [[p[0], p[1] - 3], [p[0] + 6, p[1]], [p[0], p[1] + 3], [p[0] - 6, p[1]]], '#e86a92'); c.fillStyle = '#fff6de'; c.fillRect(p[0] - 2, p[1] - 1, 4, 1); } });
  [[4, 9, '#e0b23c'], [4, 11, '#9a7bd0']].forEach(([x, y, col]) => { cost[y][x] = 5; add({ boxes: [box(x + .12, y + .12, 0, .76, .76, 3, shade(col, .85)), box(x + .2, y + .2, 3, .6, .6, 2, col)] }); });

  // şarj istasyonu
  PODS.forEach((x, i) => {
    block(x, 10, 1, 1); cost[11][x] = 5;
    add({ boxes: [box(x + .12, 10.4, 0, .76, .3, 34, '#4a5270')], decor(c, P) { const p = P(x + .12, 10.7, 0); faceRect(c, 'y', p[0], p[1], 2, 11, 9, 19, '#1f2438'); faceRect(c, 'y', p[0], p[1], 4, 30, 5, 1, '#1f2438'); },
      draw(ctx, ox, oy, sim) {
        const bx = ox + Math.round(SX(x + .12, 10.7)), by = oy + Math.round(SY(x + .12, 10.7, 0)), id = sim.occ['pod' + i], a = id && sim.agents.get(id), on = a && a.arrived;
        const col = on ? '#ff9f43' : '#3c6f66', n = on ? 1 + (sim.time * 1.5 | 0) % 5 : 5;
        for (let k = 0; k < 5; k++) faceRect(ctx, 'y', bx, by, 3, 12 + k * 3.5 | 0, 7, 2, k < n ? col : '#2b3150');
      } });
    add({ boxes: [box(x + .08, 11.08, 0, .84, .84, 3, '#59628a', { top: '#7b86b5' })] });
  });

  plant(0, 0); plant(5, 0); plant(0, 12); plant(15, 9.98); plant(6, 12);
  return { items, blocked, cost };
}

function drawScreen(ctx, bx, by, sim, i) {
  const id = sim.occ['desk' + i], a = id && sim.agents.get(id), on = a && a.arrived, W = 18, H = 11, R = (u, v, w, h, c) => faceRect(ctx, 'y', bx, by, u + 1, v + 1, w, h, c);
  if (!on) { R(0, 0, W, H, '#232840'); if (id) R(W - 2, 0, 1, 1, '#4cc9a0'); return; }
  const t = sim.time;
  if (a.state === 'error') { R(0, 0, W, H, (t * 3 | 0) % 2 ? '#7a2230' : '#5a1a28'); R(8, 5, 2, 5, '#ffd9d9'); R(8, 2, 2, 2, '#ffd9d9'); return; }
  R(0, 0, W, H, a.state === 'thinking' ? '#2a2f4e' : '#14182a');
  if (a.state === 'thinking') { for (let k = 0; k < 3; k++) R(4 + k * 4, 4 + ((t * 4 | 0) % 3 === k ? 1 : 0), 2, 2, '#f2c14e'); return; }
  const sc = a.state === 'coding' ? t * 2.2 | 0 : 0, cols = [a.color, '#e9e4d8', '#6aa9ff', '#f2c14e', '#8fa3b8'];
  for (let r = 0; r < 5; r++) {
    const h = hash(i + ':' + (r + sc)); let u = 1 + (h & 3) * 2; const last = r === 4, segs = 1 + (h >> 3 & 1);
    for (let s = 0; s <= segs; s++) { let w = 2 + (h >> (5 + s * 3) & 3); if (last && a.state === 'coding') w = Math.min(w, Math.max(0, ((t * 2.2) % 1 * 14 | 0) - u + 2)); if (w > 0 && u + w < W) R(u, H - 2 - r * 2, w, 1, cols[h >> (9 + s * 2) & 3]); u += w + 1; }
  }
  if (a.state === 'reviewing') R(0, H - 2 - ((t * 2 | 0) % 5) * 2, W, 1, 'rgba(106,169,255,.45)');
}

/* ------------------------------------------------------------------ zemin ve duvar */
function bakeRoom(hour) {
  const ox = -GH * 16 - 12, oy = -WALL - 14, cv = mkCanvas((GW + GH) * 16 + 24, (GW + GH) * 8 + WALL + 40), c = cv.getContext('2d', { willReadFrequently: true });
  const P = (x, y, z) => [Math.round(SX(x, y)) - ox, Math.round(SY(x, y, z)) - oy];
  const quad = (x, y, w, d, col) => poly(c, [P(x, y, 0), P(x + w, y, 0), P(x + w, y + d, 0), P(x, y + d, 0)], col);
  // döşeme kalınlığı
  poly(c, [P(0, GH, 0), P(GW, GH, 0), P(GW, GH, -9), P(0, GH, -9)], '#6b4a48'); poly(c, [P(GW, GH, 0), P(GW, 0, 0), P(GW, 0, -9), P(GW, GH, -9)], '#543a40');
  // ahşap
  quad(0, 0, GW, GH, '#c99a6b');
  for (let y = 0; y < GH * 2; y++) for (let x = -(y % 3); x < GW; x += 3) {
    const a = Math.max(0, x), b = Math.min(GW, x + 3); if (b > a) quad(a, y / 2, b - a, .5, ['#c99a6b', '#c29263', '#cfa274', '#c79768'][hash(x + '.' + y) & 3]);
  }
  const zone = (x, y, w, d, a, b, edge) => { quad(x - .08, y - .08, w + .16, d + .16, edge); for (let j = 0; j < d; j++) for (let i = 0; i < w; i++) quad(x + i, y + j, 1, 1, (i + j) % 2 ? a : b); };
  zone(1, 1, 4, 5, '#5f7f9c', '#597895', '#46627d');
  zone(1, 9, 5, 4, '#d9c7a5', '#cfbb95', '#b39b72');
  zone(7, 10, 9, 3, '#5a5f80', '#54597a', '#3f4464');
  for (let k = 0; k < 18; k++) quad(7 + k / 2, 12.72, .25, .28, '#f2c14e');
  { const p = P(7.4, 12.05, 0); drawText(c, window.officeText("ŞARJ İSTASYONU"), p[0], p[1] - 1, '#aeb5dc', 1); }
  // duvarlar
  const lw = '#d8cdb4', rw = '#eadfc6';
  poly(c, [P(0, GH, WALL), P(0, 0, WALL), P(0, 0, 0), P(0, GH, 0)], lw); poly(c, [P(0, 0, WALL), P(GW, 0, WALL), P(GW, 0, 0), P(0, 0, 0)], rw);
  poly(c, [P(0, GH, 14), P(0, 0, 14), P(0, 0, 0), P(0, GH, 0)], '#6f9a97'); poly(c, [P(0, 0, 14), P(GW, 0, 14), P(GW, 0, 0), P(0, 0, 0)], '#82aeaa');
  poly(c, [P(0, GH, 15), P(0, 0, 15), P(0, 0, 13), P(0, GH, 13)], '#567d7b'); poly(c, [P(0, 0, 15), P(GW, 0, 15), P(GW, 0, 13), P(0, 0, 13)], '#648c89');
  const T = .35;
  poly(c, [P(-T, -T, WALL), P(GW, -T, WALL), P(GW, 0, WALL), P(0, 0, WALL)], '#fff6e2'); poly(c, [P(-T, -T, WALL), P(0, 0, WALL), P(0, GH, WALL), P(-T, GH, WALL)], '#f3e8d0');
  poly(c, [P(-T, GH, WALL), P(0, GH, WALL), P(0, GH, -9), P(-T, GH, -9)], '#b3a688'); poly(c, [P(GW, 0, WALL), P(GW, -T, WALL), P(GW, -T, -9), P(GW, 0, -9)], '#a89a7e');
  // pencereler
  const night = hour < 6 || hour >= 20, dusk = !night && (hour < 8 || hour >= 17), sky = night ? ['#1b2148', '#2a3263'] : dusk ? ['#f2a679', '#e8839a'] : ['#8fd0ef', '#bfe6f5'];
  [7.2, 10.2, 13.2].forEach((wx, n) => {
    const b = P(wx, 0, 0), R = (u, v, w, h, col) => faceRect(c, 'y', b[0], b[1], u, v, w, h, col);
    R(0, 20, 36, 28, '#8a6a52'); R(2, 22, 32, 24, sky[1]); R(2, 34, 32, 12, sky[0]);
    if (night) for (let k = 0; k < 7; k++) R(3 + hash('s' + n + k) % 29, 36 + hash('t' + n + k) % 9, 1, 1, '#fff6de');
    for (let k = 0; k < 6; k++) { const h = 5 + hash('b' + n + k) % 11; R(2 + k * 5, 22, k === 5 ? 7 : 5, h, night ? ['#141936', '#1c2247'][k & 1] : ['#7fa3bd', '#93b5cb'][k & 1]);
      for (let j = 0; j < h - 2; j += 2) if (hash(n + 'w' + k + j) & 1) R(3 + k * 5 + (j & 2), 23 + j, 1, 1, night ? '#f2c14e' : '#d6ebf5'); }
    R(17, 22, 1, 24, '#8a6a52'); R(-1, 18, 38, 2, '#a98465');
    if (!night) { c.globalAlpha = .13; quad(wx + .5, 1.5, 2, 3, dusk ? '#ffc27a' : '#fff4c4'); c.globalAlpha = 1; }
  });
  // kapı
  { const b = P(0, 5.9, 0), R = (u, v, w, h, col) => faceRect(c, 'x', b[0], b[1], u, v, w, h, col);
    R(0, 0, 19, 37, '#6b4a38'); R(2, 0, 15, 35, '#3d2f3a'); R(2, 0, 11, 35, '#a8694a'); R(4, 19, 7, 12, '#c48a63'); R(4, 4, 7, 11, '#c48a63'); R(11, 16, 1, 3, '#f2c14e'); }
  // tahta ve ekran çerçeveleri
  { const b = P(0, .7, 0); faceRect(c, 'x', b[0], b[1], 0, 17, 78, 31, '#7f8aa3'); faceRect(c, 'x', b[0], b[1], 2, 19, 74, 27, '#f7f9fb'); }
  { const b = P(1, 0, 0); faceRect(c, 'y', b[0], b[1], 0, 19, 62, 29, '#2b3150'); faceRect(c, 'y', b[0], b[1], 2, 21, 58, 25, '#171c33'); }
  outline(cv, '#15162a');
  return { cv, ox, oy };
}

/* ------------------------------------------------------------------ simülasyon */
class OfficeSim {
  /**
   * @param {HTMLElement} el Sahnenin yerleşeceği kap (genişlik ve yüksekliği olmalı)
   * @param {{player?:boolean, labels?:boolean, hour?:number, zoom?:number}} [opts]
   */
  constructor(el, opts) {
    this.opts = Object.assign({ player: true, labels: true }, opts);
    this.el = el; this.agents = new Map(); this.occ = {}; this.home = {}; this.time = 0; this.speed = 1; this.paused = false;
    this.listeners = {}; this.particles = []; this.selected = null; this.hasError = false; this.zoom = this.opts.zoom || 0; this.pan = { x: 0, y: 0 };
    this.members = []; this.hold = Infinity; this.settled = 0;
    this.run = { phase: '', text: '' }; this.keys = new Set(); this.served = 0; this.tickers = new Set();
    const s = buildScene(); this.scene = s;
    this.canvas = mkCanvas(1, 1); this.canvas.style.cssText = 'display:block;image-rendering:pixelated;touch-action:none;position:absolute;left:0;top:0';
    this.canvas.setAttribute('role', 'img'); this.canvas.setAttribute('aria-label', window.officeText("Ajanların çalıştığı piksel ofis"));
    this.ctx = this.canvas.getContext('2d');
    if (getComputedStyle(el).position === 'static') el.style.position = 'relative';
    el.style.overflow = 'hidden'; if (!el.hasAttribute('tabindex')) el.tabIndex = 0; el.appendChild(this.canvas);
    this.cat = { x: 3.5, y: 9.5, mode: 'sleep', t: 6, path: [], flip: false };
    if (this.opts.player) this.player = { x: 5.5, y: 8.5, dir: 'SE', anim: 0, path: [], coffee: false, moving: false,
      look: { key: 'you', cloth: '#f4f1e8', hair: '#3a2a24', skin: SKIN[0], pants: '#3a4a7a', hat: 'crown', hatColor: '#f2c14e', mark: 'you', markColor: '#e86a92' } };
    this._refreshRoom(); this._drawBoards(); this._bind(); this._resize();
    this._last = performance.now(); const loop = now => { if (this.destroyed) return; this._raf = requestAnimationFrame(loop); this._frame(Math.min(.1, (now - this._last) / 1000)); this._last = now; };
    this._raf = requestAnimationFrame(loop);
  }

  /* ---- dışarıya açık arayüz ---- */
  on(type, fn) { (this.listeners[type] = this.listeners[type] || []).push(fn); return () => { this.listeners[type] = this.listeners[type].filter(f => f !== fn); }; }
  _emit(type, data) { for (const f of this.listeners[type] || []) f(data); }

  /** Tek olay (nesne ya da JSON metni) alır. Tanınmayan ya da bozuk olayı yok sayar ve false döner. */
  push(ev) {
    if (typeof ev === 'string') { try { ev = JSON.parse(ev); } catch (e) { return false; } }
    if (!ev || typeof ev !== 'object') return false;
    let ok = true;
    if (ev.type === 'hello') this._resync();
    else if (ev.type === 'agent') ok = this._agentEvent(ev);
    else if (ev.type === 'agent.removed') { const a = this.agents.get(String(ev.agentId)); if (!a) return false; this._setState(a, 'offline'); }
    else if (ev.type === 'run') { if (PHASE_LABEL[ev.phase]) this.run.phase = ev.phase; this.run.text = String(ev.text || ''); this._drawBoards(); }
    else return false;
    if (ok) this._emit('event', ev);
    return ok;
  }
  /* hello: tam liste arkadan gelir. Sahneyi hemen silmek her yeniden bağlanmada herkesi kapıdan
     yeniden sokardı; bunun yerine kısa süre içinde yeniden bildirilmeyen ajanlar çıkarılır. */
  _resync() {
    this.run = { phase: '', text: '' }; this._drawBoards(); for (const a of this.agents.values()) if (!a.member) a.stale = true;
    // Ofis açıldığında çalışanlar zaten yerlerindedir; kapıdan yalnızca sonradan gelenler girer.
    this.settled = performance.now() + 1200; this.hold = performance.now() + 300; setTimeout(() => this._syncMembers(), 320);
    clearTimeout(this._syncT); this._syncT = setTimeout(() => { for (const a of [...this.agents.values()]) if (a.stale) { this._leaveSpot(a); this._freeHome(a); this._drop(a); } this._syncMembers(); }, 1500);
  }
  reset() { clearTimeout(this._syncT); this.agents.clear(); this.occ = {}; this.home = {}; this.particles = []; this.hasError = false; this.select(null); this.run = { phase: '', text: '' }; this._drawBoards(); this._emit('change'); }
  /** Çalışma yokken de ofiste duran ekip: [{ provider, name, model, effort }]. */
  setMembers(list) { this.members = list; this._syncMembers(); }
  _syncMembers() {
    if (performance.now() < this.hold) return;
    const all = [...this.agents.values()], busy = p => all.some(a => !a.member && !a.small && a.provider === p && a.state !== 'offline');
    for (const a of all) if (a.member && !this.members.some(m => m.provider === a.provider)) this._setState(a, 'offline');
    for (const m of this.members) if (!busy(m.provider)) {
      const a = this.agents.get('member-' + m.provider);
      if (a && a.state !== 'offline') { Object.assign(a, { name: m.name, rank: m.rank, model: m.model, effort: m.effort, account: m.account, fast: m.fast }); this._emit('change'); }
      else this._agentEvent({ ...m, agentId: 'member-' + m.provider, role: '', state: 'idle' }, true);
    }
  }
  /** Kırbacı şaklatır: yalnızca görseldir. */
  crack() { this.whip = 0; }
  select(id) { this.selected = id != null && this.agents.has(id) ? id : null; this._emit('select', this.selected); }
  setZoom(z) { this.zoom = z; this._resize(); }
  destroy() { this.destroyed = true; clearTimeout(this._syncT); cancelAnimationFrame(this._raf); this._ro.disconnect(); this._off.forEach(f => f()); this.canvas.remove(); }

  /* ---- olay işleme ---- */
  _agentEvent(ev, member) {
    if (ev.agentId == null || ev.agentId === '') return false;
    const id = String(ev.agentId), state = STATES.includes(ev.state) ? ev.state : null, text = String(ev.text || '');
    let a = this.agents.get(id); if (a && a.state === 'offline') { this._drop(a); a = null; }
    if (!a) { a = this._spawn(id, ev); a.member = !!member; }
    a.stale = false; if (ev.model) a.model = String(ev.model); if (ev.effort) a.effort = String(ev.effort); if (ev.account) a.account = String(ev.account); if (ev.fast != null) a.fast = !!ev.fast; if (ev.person || ev.name) a.name = String(ev.person || ev.name); if (ev.person) a.task = String(ev.name || ''); if (ev.rank) a.rank = String(ev.rank); if (ROLE_LABEL[ev.role]) a.role = ev.role; a.taskId = ev.taskId == null ? null : String(ev.taskId);
    if (state && (state !== a.state || a.fresh)) this._setState(a, state); else if (a.fresh) this._route(a);
    if (a.fresh && performance.now() < this.settled) this._seat(a);
    if (text !== a.said) { a.said = text; if (text) this._say(a, text, a.state === 'thinking' ? 'think' : 'say'); else a.textT = 0; }   // tam durum tekrar gelirse balon yinelenmez
    a.fresh = false; this._emit('change'); return true;
  }
  _spawn(id, ev) {
    const prov = String(ev.provider || 'other').toLowerCase(), h = hash(id), known = Object.prototype.hasOwnProperty.call(PROVIDERS, prov) ? PROVIDERS[prov] : null, runId = ev.runId == null ? '' : String(ev.runId);
    const col = known ? known.color : EXTRA_COLORS[hash(prov) % EXTRA_COLORS.length], p = known || { label: String(ev.provider || window.officeText("Ajan")), color: col, cloth: col, hat: '', mark: 'dot' };
    const small = ev.role === 'worker' || ev.role === 'helper', leads = small ? [...this.agents.values()].filter(b => b.role === 'lead' && b.runId === runId && b.state !== 'offline') : [], parent = (ev.parent && this.agents.get(String(ev.parent))) || leads.find(b => b.provider === prov) || leads[0] || null;
    // Bekleyen ekip üyesi işi üstlenir: yerinden kalkar, kapıdan ikinci biri girmez.
    const waiting = small ? null : this.agents.get('member-' + prov), start = waiting || (parent ? this._nearFree(parent) : DOOR);
    const a = { id, provider: prov, providerLabel: p.label, color: p.color, name: p.label, role: '', runId, taskId: null, said: '', parent: parent ? parent.id : null,
      state: 'idle', x: start.x, y: start.y, z: 0, dir: 'SE', path: [], spot: null, arrived: true, anim: Math.random() * 9, text: '', textT: 0, since: this.time, wander: 0, fresh: true, cheer: 0, small,
      look: { key: prov + (h % 30) + (small ? 's' : ''), cloth: p.cloth, hair: HAIR[h % 6], skin: SKIN[h % 5], pants: ['#3a4a7a', '#4a4038', '#59628a'][h % 3], hat: p.hat, hatColor: p.hatColor, mark: p.mark, markColor: prov === 'codex' ? p.color : '#fff6de', small } };
    if (waiting) { a.look = waiting.look; a.entry = waiting.entry; this._leaveSpot(waiting); this._freeHome(waiting); this._drop(waiting); }
    this.agents.set(id, a); if (parent && performance.now() >= this.settled) this._poof(a.x, a.y, a.color); return a;
  }
  _seat(a) { if (!a.path.length) return; const d = a.dest; a.path = []; a.x = d.px; a.y = d.py; a.arrived = true; a.dir = d.face; a.z = d.z; }
  _nearFree(p) {
    let best = DOOR, bd = 1e9; for (let y = 0; y < GH; y++) for (let x = 0; x < GW; x++) if (!this.scene.blocked[y][x] && !this.scene.cost[y][x]) { const d = Math.hypot(x + .5 - p.x, y + .5 - p.y) + Math.random() * .6; if (d < bd) { bd = d; best = { x: x + .5, y: y + .5 }; } }
    return best;
  }
  _setState(a, st) {
    // Çalışması biten lider odadan çıkmaz, ekibin parçası olarak dinlenmeye geçer.
    if (st === 'offline' && !a.small && !a.member && this.members.some(m => m.provider === a.provider) && !this.agents.has('member-' + a.provider)) {
      this._leaveSpot(a); this._freeHome(a); this._drop(a); this._syncMembers();
      const m = this.agents.get('member-' + a.provider); if (m) { Object.assign(m, { x: a.x, y: a.y, look: a.look, entry: a.entry, arrived: false, z: 0 }); this._walk(m, m.spot); }
      return;
    }
    a.state = st; a.since = this.time; a.textT = 0; a.cheer = 0;
    this.hasError = [...this.agents.values()].some(b => b.state === 'error');
    if (st === 'offline') { this._leaveSpot(a); this._freeHome(a); if (a.small) { this._poof(a.x, a.y, a.color); this._drop(a); } else this._walk(a, { tx: 0, ty: 6, px: DOOR.x, py: DOOR.y, face: 'NW', pose: 'stand', z: 0 }); this._emit('change'); return; }
    if (st === 'done' && performance.now() >= this.settled) { a.cheer = 3.2; this._confetti(a); }
    else this._route(a);
    this._emit('change');
  }
  _drop(a) { this.agents.delete(a.id); if (this.selected === a.id) this.select(null); this.hasError = [...this.agents.values()].some(b => b.state === 'error'); this._emit('change'); }
  _say(a, text, kind) { a.text = String(text).slice(0, 400); a.textKind = kind; a.textAt = this.time; a.textT = clamp(a.text.length * .09, 4, 11); a.bubble = null; }

  /* ---- yer seçimi ---- */
  _leaveSpot(a) { if (a.spot && this.occ[a.spot.key] === a.id) delete this.occ[a.spot.key]; a.spot = null; }
  _freeHome(a) { for (const k in this.home) if (this.home[k] === a.id) delete this.home[k]; }
  _desk(a) {
    const free = SPOTS.desk.filter(s => !this.occ[s.key]), mine = free.find(s => this.home[s.key] === a.id); if (mine) return mine;
    const clean = free.filter(s => !this.home[s.key] || !this.agents.has(this.home[s.key])), pool = clean.length ? clean : free; if (!pool.length) return null;
    const par = a.parent && this.agents.get(a.parent), ph = par && SPOTS.desk.find(s => this.home[s.key] === par.id);
    const s = ph ? pool.slice().sort((p, q) => Math.hypot(p.px - ph.px, p.py - ph.py) - Math.hypot(q.px - ph.px, q.py - ph.py))[0] : pool[0];
    this._freeHome(a); this.home[s.key] = a.id; return s;
  }
  _route(a) {
    const kind = a.spot ? a.spot.key.replace(/\d+$/, '') : '', st = a.state; let s = null;
    if (st === 'thinking' && kind === 'm') return;                       // tartışma masasında düşünmeye devam
    if (st === 'debating') { if (kind === 'm') return; s = SPOTS.meet.find(m => !this.occ[m.key]); }
    else if (st === 'coding' || st === 'thinking' || st === 'reviewing' || st === 'error') { if (kind === 'desk') return; s = this._desk(a); }
    else if (st === 'waiting_quota') { if (kind === 'pod') return; s = SPOTS.pod.find(m => !this.occ[m.key]); }
    if (!s && (st === 'idle' || st === 'done' || st === 'waiting_quota')) { const f = SPOTS.lounge.filter(m => !this.occ[m.key]); s = f.length ? pick(f) : null; a.wander = this.time + rnd(12, 26); }
    if (!s) s = this._freeSpot(a, st);
    this._leaveSpot(a); a.spot = s; this.occ[s.key] = a.id; this._walk(a, s);
  }
  _freeSpot(a, st) {
    const c = st === 'debating' ? [3, 6.5] : [6.5, 9.5], out = [];
    for (let y = 1; y < GH; y++) for (let x = 1; x < GW; x++) if (!this.scene.blocked[y][x] && !this.scene.cost[y][x] && !this.occ['t' + x + '_' + y]) out.push([Math.hypot(x + .5 - c[0], y + .5 - c[1]), x, y]);
    out.sort((p, q) => p[0] - q[0]); const [, x, y] = out[0] || [0, 6, 6];
    return spot('t' + x + '_' + y, x, y, x + .5, y + .5, st === 'debating' ? 'NW' : 'SW', 'stand', 0);
  }

  /* ---- hareket ---- */
  _tileOf(o) { const x = clamp(Math.floor(o.x), 0, GW - 1), y = clamp(Math.floor(o.y), 0, GH - 1); return this.scene.blocked[y][x] ? (o.entry || [6, 6]) : [x, y]; }
  _find(sx, sy, tx, ty) {
    const N = GW * GH, dist = new Float64Array(N).fill(1e9), prev = new Int16Array(N).fill(-1), seen = new Uint8Array(N), id = (x, y) => y * GW + x, { blocked, cost } = this.scene;
    dist[id(sx, sy)] = 0;
    for (;;) {
      let u = -1, b = 1e9; for (let i = 0; i < N; i++) if (!seen[i] && dist[i] < b) { b = dist[i]; u = i; }
      if (u < 0 || u === id(tx, ty)) break; seen[u] = 1; const x = u % GW, y = u / GW | 0;
      for (const [dx, dy] of [[1, 0], [0, 1], [-1, 0], [0, -1]]) {
        const nx = x + dx, ny = y + dy; if (nx < 0 || ny < 0 || nx >= GW || ny >= GH || blocked[ny][nx]) continue;
        const pu = prev[u], turn = pu >= 0 && (x - pu % GW !== dx || y - (pu / GW | 0) !== dy) ? .2 : 0, d = b + 1 + cost[ny][nx] + turn, v = id(nx, ny); if (d < dist[v]) { dist[v] = d; prev[v] = u; }
      }
    }
    const out = []; let u = id(tx, ty); if (dist[u] >= 1e9) return null; while (u >= 0) { out.unshift([u % GW + .5, (u / GW | 0) + .5]); u = prev[u]; } return out;
  }
  _walk(a, s) {
    const [cx, cy] = this._tileOf(a), p = this._find(cx, cy, s.tx, s.ty) || [[s.tx + .5, s.ty + .5]];
    if (p.length > 1 && Math.hypot(a.x - p[1][0], a.y - p[1][1]) < 1) p.shift();       // geri adım atma
    p.push([s.px, s.py]); a.path = p; a.arrived = false; a.z = 0; a.dest = s; a.entry = [s.tx, s.ty];
  }
  _step(o, dt, speed) {
    let left = dt * speed;
    while (left > 0 && o.path.length) {
      const [tx, ty] = o.path[0], dx = tx - o.x, dy = ty - o.y, d = Math.hypot(dx, dy);
      if (d > .01) o.dir = Math.abs(dx) >= Math.abs(dy) ? (dx > 0 ? 'SE' : 'NW') : (dy > 0 ? 'SW' : 'NE');
      if (d <= left) { o.x = tx; o.y = ty; o.path.shift(); left -= d; } else { o.x += dx / d * left; o.y += dy / d * left; left = 0; }
    }
    return !o.path.length;
  }

  _frame(rdt) {
    if (!this.paused) {
      const dt = rdt * this.speed; this.time += dt; for (const f of this.tickers) f(dt);
      for (const a of [...this.agents.values()]) this._tickAgent(a, dt);
      this._tickCat(dt); this._tickParticles(dt);
    }
    if (this.player) this._tickPlayer(rdt);
    if (this.whip != null) { const was = this.whip; this.whip += rdt; if (was < .28 && this.whip >= .28) for (const a of this.agents.values()) a.hop = .4; if (this.whip > 1.1) this.whip = null; }
    if (this.time > this._roomT) this._refreshRoom();
    this._render();
  }
  _tickAgent(a, dt) {
    a.anim += dt; if (a.hop > 0) a.hop -= dt;
    if (a.textT > 0) a.textT -= dt;
    if (a.cheer > 0) { a.cheer -= dt; if (a.cheer <= 0) this._route(a); else if (!a.path.length) return; }
    if (a.path.length) { if (this._step(a, dt, a.small ? 3.6 : 3)) { if (a.state === 'offline') { this._drop(a); return; } a.arrived = true; a.dir = a.dest.face; a.z = a.dest.z; } }
    else if ((a.state === 'idle' || a.state === 'done') && this.time > a.wander) this._route(a);
    if (a.state === 'error' && a.arrived && Math.random() < dt * 5) this._part(a.x, a.y, 26, rnd(-4, 4), rnd(-16, -9), 1.2, pick(['#5b6577', '#8fa3b8']), 2);
    if (a.state === 'waiting_quota' && a.arrived && Math.random() < dt * .8) this._part(a.x + .2, a.y - .2, 26, 5, -9, 1.6, '#dfe7f2', 'z');
  }
  _tickCat(dt) {
    const c = this.cat; c.t -= dt;
    if (c.path.length) { const ox = SX(c.x, c.y); this._step(c, dt, 1.6); const d = SX(c.x, c.y) - ox; if (d) c.flip = d < 0; if (!c.path.length) { c.mode = 'sleep'; c.t = rnd(8, 22); } }
    else if (c.t <= 0) { const t = this._nearFree({ x: rnd(1, 15), y: rnd(6, 12) }), [x, y] = this._tileOf(c); c.path = this._find(x, y, Math.floor(t.x), Math.floor(t.y)) || []; c.mode = 'walk'; c.t = 5; }
  }
  _tickPlayer(dt) {
    const p = this.player, k = this.keys; let dx = 0, dy = 0;
    if (k.has('up')) { dx--; dy--; } if (k.has('down')) { dx++; dy++; } if (k.has('left')) { dx--; dy++; } if (k.has('right')) { dx++; dy--; }
    p.moving = false; p.anim += dt;
    if (dx || dy) {
      p.path = []; const l = Math.hypot(dx, dy), s = dt * 4.2, free = (x, y) => [[-.22, -.22], [.22, -.22], [-.22, .22], [.22, .22]].every(([a, b]) => { const r = this.scene.blocked[Math.floor(y + b)]; return r && r[Math.floor(x + a)] === false; });
      const nx = p.x + dx / l * s, ny = p.y + dy / l * s; if (free(nx, p.y)) { p.x = nx; p.moving = true; } if (free(p.x, ny)) { p.y = ny; p.moving = true; }
      p.dir = k.has('up') ? (k.has('right') || (!k.has('left') && /E$/.test(p.dir)) ? 'NE' : 'NW') : k.has('left') ? 'SW' : k.has('right') ? 'SE' : /E$/.test(p.dir) ? 'SE' : 'SW';
    } else if (p.path.length) { p.moving = true; this._step(p, dt, 4.2); }
    // en yakın etkileşim
    let best = null, bd = 1.7; const near = (kind, x, y, o) => { const d = Math.hypot(x - p.x, y - p.y); if (d < bd) { bd = d; best = { kind, o }; } };
    for (const a of this.agents.values()) if (!a.path.length) near('agent', a.x, a.y, a);
    near('cat', this.cat.x, this.cat.y); if (!p.coffee) near('coffee', 1.2, 7.5); this.near = best;
  }
  /** Oyuncunun yanındaki şeyle etkileşim (E tuşu). */
  interact() {
    const n = this.near, p = this.player; if (!n) return;
    if (n.kind === 'cat') { this._part(this.cat.x, this.cat.y, 12, 0, -12, 1.4, '#ff6b8b', 'h'); this.cat.t = 6; this.catText = this.time + 2; }
    else if (n.kind === 'coffee') { p.coffee = true; }
    else {
      const a = n.o;
      if (p.coffee) { p.coffee = false; this.served++; this._part(a.x, a.y, 28, 0, -12, 1.5, '#ff6b8b', 'h'); this._say(a, pick([window.officeText("Kahve için teşekkürler!"), window.officeText("Tam zamanında geldi!"), window.officeText("Bu iyi geldi, sağ ol!")]), 'say'); this._emit('coffee', this.served); }
      else this._say(a, (ROLE_LABEL[a.role] ? ROLE_LABEL[a.role] + ' · ' : '') + STATE_LABEL[a.state] + (a.taskId ? (" " + window.officeText("· görev") + " ") + a.taskId : ''), 'say');
      this.select(a.id);
    }
  }

  /* ---- parçacıklar ---- */
  _part(x, y, z, vx, vy, life, color, size) { if (this.particles.length < 260) this.particles.push({ x: SX(x, y), y: SY(x, y, z), vx, vy, life, max: life, color, size, g: 0 }); }
  _poof(x, y, color) { for (let i = 0; i < 14; i++) { const t = i / 14 * 6.28; this._part(x, y, 8, Math.cos(t) * rnd(10, 24), Math.sin(t) * rnd(6, 14), rnd(.4, .8), i % 3 ? '#f4f1e8' : color, 2); } }
  _confetti(a) { for (let i = 0; i < 26; i++) { this._part(a.x, a.y, 28, rnd(-30, 30), rnd(-55, -20), rnd(1, 1.9), pick(['#e86a92', '#f2c14e', '#4cc9a0', '#6aa9ff', '#fff6de']), i % 2 + 1); this.particles[this.particles.length - 1].g = 70; } }
  _tickParticles(dt) { for (const p of this.particles) { p.life -= dt; p.vy += p.g * dt; p.x += p.vx * dt; p.y += p.vy * dt; } this.particles = this.particles.filter(p => p.life > 0); }

  /* ---- çizim ---- */
  _refreshRoom() { const h = this.opts.hour != null ? this.opts.hour : new Date().getHours(); if (h !== this._hour) { this._hour = h; this.room = bakeRoom(h); } this._roomT = this.time + 60; }
  _drawBoards() {
    const cv = this.boards = mkCanvas(170, 130), c = cv.getContext('2d'), ox = 90, oy = 60, rn = this.run; this.boardO = [ox, oy];   // (0,0) köşesi
    // beyaz tahta: sol duvar, metin yukarı doğru tırmanır
    const bx = ox + SX(0, .7) - 76, by = oy + SY(0, .7, 0), Y = v => Math.round(by - v + 38);
    drawText(c, window.officeText("GÜNDEM"), bx + 3, Y(48), '#e86a92', -1);
    const lines = wrap(rn.text || window.officeText("Henüz yok"), 68, 2); lines.forEach((l, i) => drawText(c, l, bx + 3, Y(39 - i * 9), rn.text ? '#33405e' : '#a9b3c6', -1));
    // ekran: sağ duvar
    const tx = ox + SX(1, 0), ty = oy + SY(1, 0, 0), T = (u, v, s, col) => drawText(c, s, tx + u, ty - v + Math.floor(u / 2), col, 1);
    const i = PHASES.indexOf(rn.phase), bad = rn.phase === 'cancelled' || rn.phase === 'failed', n = PHASES.length;
    T(4, 48, window.officeText("AŞAMA"), '#8fa3b8'); T(4, 39, PHASE_LABEL[rn.phase] || window.officeText("Bekleniyor"), bad ? '#ff8a8d' : '#f4f1e8');
    for (let k = 0; k < n; k++) faceRect(c, 'y', tx, ty, 5 + k * 7.5 | 0, 23, 6, 3, bad ? '#7a2230' : k < i || rn.phase === 'done' ? '#4cc9a0' : k === i ? '#f2c14e' : '#2b3150');
  }
  _resize() {
    const r = this.el.getBoundingClientRect(), dpr = root.devicePixelRatio || 1, W = Math.max(1, Math.round(r.width * dpr)), H = Math.max(1, Math.round(r.height * dpr));
    this.fit = Math.max(1, Math.floor(Math.min(W / 440, H / 276))); const s = this.scale = clamp(this.zoom || this.fit, 1, 12);
    this.vw = Math.ceil(W / s); this.vh = Math.ceil(H / s); this.canvas.width = this.vw; this.canvas.height = this.vh; this.canvas.style.width = this.vw * s / dpr + 'px'; this.canvas.style.height = this.vh * s / dpr + 'px'; this.px = s / dpr;
    const mx = Math.max(0, 260 - this.vw / 2 + 40), my = Math.max(0, 180 - this.vh / 2 + 40); this.pan.x = clamp(this.pan.x, -mx, mx); this.pan.y = clamp(this.pan.y, -my, my);
    this._render();
  }
  _render() {
    const ctx = this.ctx, W = this.vw, H = this.vh, ox = this.ox = Math.round(W / 2 - 24 + this.pan.x), oy = this.oy = Math.round(H / 2 - 76 + this.pan.y);
    ctx.clearRect(0, 0, W, H); ctx.drawImage(this.room.cv, ox + this.room.ox, oy + this.room.oy); ctx.drawImage(this.boards, ox - this.boardO[0], oy - this.boardO[1]);
    // çizilecekler
    const list = this.scene.items.slice();
    for (const a of this.agents.values()) list.push(this._agentItem(a));
    if (this.player) list.push(this._playerItem());
    list.push(this._catItem()); 
    for (const it of this._sort(list)) { if (it.img) { ctx.drawImage(it.img, ox + it.ox, oy + it.oy); if (it.draw) it.draw(ctx, ox, oy, this); } }
    for (const p of this.particles) {
      const x = Math.round(ox + p.x), y = Math.round(oy + p.y); ctx.globalAlpha = Math.min(1, p.life / p.max * 2);
      if (p.size === 'z') drawText(ctx, 'z', x, y, p.color); else if (p.size === 'h') stamp(ctx, ['.#.#.', '#####', '#####', '.###.', '..#..'], x - 2, y, { '#': p.color }); else { ctx.fillStyle = p.color; ctx.fillRect(x, y, p.size, p.size); }
    }
    ctx.globalAlpha = 1; this._overlay(ctx, ox, oy, W, H);
  }
  _charItem(x, y, z, look, dir, pose, fr, lift, sz) {
    const img = sprite(look, dir, pose, fr), px = Math.round(SX(x, y)), py = Math.round(SY(x, y, z + lift)), z0 = sz ? 8 : 0;
    return { img, ox: px - SPR_W / 2, oy: py - BASE_Y, x0: x - .28, x1: x + .28, y0: y - .28, y1: y + .28, z0, z1: z0 + 24, sx0: px - 11, sx1: px + 11, sy0: py - 30, sy1: py + 4, headY: py - BASE_Y + img.headTop };
  }
  _agentItem(a) {
    let pose = 'stand', fr = 0, lift = 0; const seated = a.arrived && a.dest && a.dest.pose === 'sit', t = a.anim;
    if (a.path.length) { pose = 'walk'; fr = (t * 9 | 0) % 4; }
    else if (a.cheer > 0) { pose = 'cheer'; lift = Math.round(Math.abs(Math.sin(t * 7)) * 5); }
    else if (a.state === 'coding' && seated) { pose = 'type'; fr = (t * 8 | 0) % 2; }
    else if (a.state === 'debating' && a.textT > 0 && !seated) { pose = 'talk'; fr = (t * 5 | 0) % 2; }
    else if (seated) { pose = 'sit'; if (a.state === 'debating' && a.textT > 0) lift = (t * 5 | 0) % 2; if (a.state === 'error') lift = (t * 12 | 0) % 2; }
    else if (t % 4 < .14 || a.state === 'waiting_quota') pose = 'blink';
    if (a.hop > 0) lift += Math.round(Math.sin(a.hop / .4 * Math.PI) * 6);
    const it = this._charItem(a.x, a.y, a.arrived ? a.z : 0, a.look, a.dir, pose, fr, lift, a.arrived && a.z > 0); a.screen = it; return it;
  }
  _playerItem() {
    const p = this.player, it = this._charItem(p.x, p.y, 0, p.look, p.dir, p.moving ? 'walk' : p.anim % 4 < .14 ? 'blink' : 'stand', p.moving ? (p.anim * 10 | 0) % 4 : 0, 0, false);
    if (p.coffee) it.draw = (ctx, ox, oy) => { ctx.fillStyle = '#1c1b2b'; ctx.fillRect(ox + it.ox + 14, oy + it.oy + 19, 6, 6); ctx.fillStyle = '#fff6de'; ctx.fillRect(ox + it.ox + 15, oy + it.oy + 20, 4, 4); };
    this.playerItem = it; return it;
  }
  _catItem() {
    const c = this.cat, img = catSprite(c.mode === 'sleep' ? 'sleep' : 'walk' + ((this.time * 6 | 0) % 2), c.flip), px = Math.round(SX(c.x, c.y)), py = Math.round(SY(c.x, c.y));
    return this.catItem = { img, ox: px - 8, oy: py - 9, x0: c.x - .25, x1: c.x + .25, y0: c.y - .25, y1: c.y + .25, z0: 0, z1: 8, sx0: px - 8, sx1: px + 8, sy0: py - 9, sy1: py + 2 };
  }
  /* İzometrik sıralama: ekranda çakışan kutular arasında topolojik sıra */
  _sort(list) {
    const E = .001, before = (a, b) => a.x1 <= b.x0 + E || a.y1 <= b.y0 + E || a.z1 <= b.z0 + E;
    for (const o of list) { o.k = (o.x0 + o.x1 + o.y0 + o.y1) / 2; o.v = 0; o.dep = []; } list.sort((a, b) => a.k - b.k);
    for (let i = 0; i < list.length; i++) for (let j = i + 1; j < list.length; j++) {
      const a = list[i], b = list[j]; if (a.sx1 <= b.sx0 || b.sx1 <= a.sx0 || a.sy1 <= b.sy0 || b.sy1 <= a.sy0) continue;
      const ab = before(a, b), ba = before(b, a); if (ab && !ba) b.dep.push(a); else if (ba && !ab) a.dep.push(b); else b.dep.push(a);
    }
    const out = [], visit = o => { if (o.v) return; o.v = 1; for (const d of o.dep) visit(d); out.push(o); }; list.forEach(visit); return out;
  }

  _bubble(a) {
    if (a.bubble) return a.bubble;
    const think = a.textKind === 'think', lines = wrap(a.text, 116, 3), w = Math.max(...lines.map(textW)) + 9, h = lines.length * 9 + 7, c = mkCanvas(w, h), x = c.getContext('2d');
    x.fillStyle = '#1c1b2b'; x.fillRect(1, 0, w - 2, h); x.fillRect(0, 1, w, h - 2); x.fillStyle = think ? '#e4ecff' : '#fffdf6'; x.fillRect(1, 1, w - 2, h - 2); x.fillStyle = a.color; x.fillRect(1, h - 2, w - 2, 1);
    lines.forEach((l, i) => drawText(x, l, 5, 2 + i * 9, '#262438')); return a.bubble = c;
  }
  _overlay(ctx, ox, oy, W, H) {
    const placed = [], hit = r => placed.find(p => r.x < p.x + p.w + 1 && p.x < r.x + r.w + 1 && r.y < p.y + p.h + 1 && p.y < r.y + r.h + 1);
    const ags = [...this.agents.values()].filter(a => a.screen).sort((a, b) => b.screen.headY - a.screen.headY);
    // isim etiketleri
    for (const a of ags) {
      const cx = ox + a.screen.ox + SPR_W / 2, top = oy + a.screen.headY; a.head = { x: cx, y: top };
      const sel = this.selected === a.id, name = this.opts.labels || sel ? wrap(a.name, 70, 1)[0] || '' : '', w = 11 + (name ? textW(name) + 2 : 0);
      const r = { x: Math.round(cx - w / 2), y: top - 15, w, h: 10 }; let g = 0, o; while ((o = hit(r)) && g++ < 6) r.y = o.y - r.h - 1; placed.push(r); a.tag = r;
      if (sel) { ctx.fillStyle = '#fff6de'; ctx.fillRect(r.x - 1, r.y - 1, w + 2, 12); }
      ctx.fillStyle = 'rgba(24,24,42,.88)'; ctx.fillRect(r.x, r.y, w, 10); ctx.fillStyle = a.color; ctx.fillRect(r.x, r.y + 9, w, 1);
      const blink = a.state === 'error' || a.state === 'waiting_quota' ? (this.time * 3 | 0) % 2 : 1; drawIcon(ctx, a.state, r.x + 2, r.y + 1, blink ? STATE_COLOR[a.state] : '#fff6de'); if (name) drawText(ctx, name, r.x + 11, r.y - 1, '#fff6de');
    }
    // konuşma balonları: en yeni 4 tanesi
    const talk = ags.filter(a => a.text && a.textT > 0 && a.state !== 'offline').sort((a, b) => b.textAt - a.textAt).slice(0, 4).sort((a, b) => b.head.y - a.head.y);
    for (const a of talk) {
      const b = this._bubble(a), r = { x: Math.round(clamp(a.head.x - b.width / 2, 2, Math.max(2, W - b.width - 2))), y: a.tag.y - b.height - 4, w: b.width, h: b.height + 3 };
      let g = 0, o; while ((o = hit(r)) && g++ < 12) r.y = o.y - r.h - 1; r.y = Math.max(2, r.y); placed.push(r);
      const tx = clamp(a.head.x, r.x + 4, r.x + r.w - 5), ty = r.y + b.height, end = a.tag.y - 1;
      if (end - ty > 5) { ctx.fillStyle = a.color; for (let y = ty; y < end; y += 2) ctx.fillRect(tx, y, 1, 1); }
      ctx.drawImage(b, r.x, r.y); ctx.fillStyle = '#1c1b2b'; ctx.fillRect(tx - 2, ty, 5, 1); ctx.fillRect(tx - 1, ty + 1, 3, 1); ctx.fillRect(tx, ty + 2, 1, 1); ctx.fillStyle = a.textKind === 'think' ? '#e4ecff' : '#fffdf6'; ctx.fillRect(tx - 1, ty - 1, 3, 1); ctx.fillRect(tx, ty, 1, 1);
    }
    if (this.whip != null) this._drawWhip(ctx, ox, oy);
    if (this.catText > this.time) this._hint(ctx, ox + this.catItem.ox + 8, oy + this.catItem.oy - 6, window.officeText("Miyav!"));
    if (this.player && this.near && this.focused) { const n = this.near, o = n.kind === 'cat' ? this.catItem : n.kind === 'agent' ? n.o.screen : null, x = o ? ox + (o.sx0 + o.sx1) / 2 : ox + SX(.6, 7.5), y = o ? oy + o.sy1 + 3 : oy + SY(.6, 7.5, 44);
      this._hint(ctx, Math.round(x), Math.round(y), 'E: ' + (n.kind === 'cat' ? window.officeText("sev") : n.kind === 'coffee' ? window.officeText("kahve al") : this.player.coffee ? window.officeText("kahve ver") : window.officeText("konuş"))); }
  }
  _drawWhip(ctx, ox, oy) {
    const p = this.playerItem, t = this.whip; if (!p) return;
    const x0 = ox + p.ox + SPR_W / 2 + 6, y0 = oy + p.headY + 12, x1 = ox + SX(6.5, 4.5), y1 = oy + SY(6.5, 4.5, 30), k = Math.min(1, t / .28), end = t > .5 ? Math.max(0, 1 - (t - .5) / .3) : 1;
    for (let i = 0, n = 90; i <= n * k * end; i++) {
      const u = i / n, wave = Math.sin(u * 9 - t * 22) * 13 * (1 - k * .8) * u, x = Math.round(x0 + (x1 - x0) * u), y = Math.round(y0 + (y1 - y0) * u - Math.sin(u * Math.PI) * 38 + wave);
      ctx.fillStyle = '#1c1b2b'; ctx.fillRect(x, y + 1, 2, 1); ctx.fillStyle = u < .12 ? '#6b4a38' : '#c48a63'; ctx.fillRect(x, y, u < .12 ? 3 : 2, u < .5 ? 2 : 1);
    }
    if (t >= .28 && t < 1.1) {
      if (t < .5) for (let i = 0; i < 8; i++) { const a = i / 8 * 6.283, r = 6 + (t - .28) * 60; ctx.fillStyle = i % 2 ? '#f2c14e' : '#fff6de'; ctx.fillRect(Math.round(x1 + Math.cos(a) * r), Math.round(y1 + Math.sin(a) * r * .7), 2, 2); }
      this._hint(ctx, Math.round(x1), Math.round(y1) - 24, window.officeText("ŞAK!"));
    }
  }
  _hint(ctx, x, y, s) { const w = textW(s) + 6; ctx.fillStyle = '#1c1b2b'; ctx.fillRect(x - (w >> 1), y, w, 10); ctx.fillStyle = '#f2c14e'; ctx.fillRect(x - (w >> 1), y + 9, w, 1); drawText(ctx, s, x - (w >> 1) + 3, y, '#fff6de'); }

  /* ---- girdi ---- */
  _bind() {
    const el = this.el, off = this._off = [], L = (t, e, f, o) => { t.addEventListener(e, f, o); off.push(() => t.removeEventListener(e, f, o)); };
    const KEY = { ArrowUp: 'up', KeyW: 'up', ArrowDown: 'down', KeyS: 'down', ArrowLeft: 'left', KeyA: 'left', ArrowRight: 'right', KeyD: 'right' };
    L(el, 'focus', () => { this.focused = true; }); L(el, 'blur', () => { this.focused = false; this.keys.clear(); });
    L(el, 'keydown', e => { if (e.target !== el || e.ctrlKey || e.metaKey || e.altKey) return; const k = KEY[e.code]; if (k && this.player) { this.keys.add(k); e.preventDefault(); } else if (e.code === 'KeyE' && this.player && !e.repeat) { this.interact(); e.preventDefault(); } else if (e.code === 'Escape') this.select(null); });
    L(el, 'keyup', e => { const k = KEY[e.code]; if (k) this.keys.delete(k); });
    let drag = null; const cv = this.canvas, pos = e => { const r = cv.getBoundingClientRect(); return [(e.clientX - r.left) / this.px, (e.clientY - r.top) / this.px]; };
    L(cv, 'pointerdown', e => { if (e.button) return; el.focus({ preventScroll: true }); cv.setPointerCapture(e.pointerId); drag = { x: e.clientX, y: e.clientY, px: this.pan.x, py: this.pan.y, moved: false }; });
    L(cv, 'pointerleave', () => this._emit('hover', null));
    L(cv, 'pointermove', e => { if (!drag) { const a = this._hitAgent(...pos(e)); cv.style.cursor = a ? 'pointer' : 'default'; this._emit('hover', a ? { id: a.id, x: e.clientX, y: e.clientY } : null); return; } const dx = e.clientX - drag.x, dy = e.clientY - drag.y; if (Math.hypot(dx, dy) > 5) drag.moved = true; if (drag.moved) { this.pan.x = drag.px + dx / this.px; this.pan.y = drag.py + dy / this.px; const mx = Math.max(0, 300 - this.vw / 2), my = Math.max(0, 220 - this.vh / 2); this.pan.x = clamp(this.pan.x, -mx, mx); this.pan.y = clamp(this.pan.y, -my, my); } });
    L(cv, 'pointercancel', () => { drag = null; });
    L(cv, 'pointerup', e => { const d = drag; drag = null; if (!d || d.moved) return; const [x, y] = pos(e), a = this._hitAgent(x, y); if (a) { this.select(a.id); return; } this.select(null); if (this.player) this._playerTo(x, y); });
    L(cv, 'wheel', e => { e.preventDefault(); const n = clamp(this.scale + (e.deltaY < 0 ? 1 : -1), 1, 8); if (performance.now() - (this._wz || 0) < 90) return; this._wz = performance.now(); this.setZoom(n); }, { passive: false });
    this._ro = new ResizeObserver(() => this._resize()); this._ro.observe(el);
  }
  _hitAgent(x, y) { x -= this.ox; y -= this.oy; let best = null; for (const a of this.agents.values()) { const s = a.screen; if (s && x >= s.sx0 && x <= s.sx1 && y >= s.headY - 14 && y <= s.sy1 && (!best || s.sy1 > best.screen.sy1)) best = a; } return best; }
  _playerTo(px, py) { const u = (px - this.ox) / 16, v = (py - this.oy) / 8, x = Math.floor((u + v) / 2), y = Math.floor((v - u) / 2); if (x < 0 || y < 0 || x >= GW || y >= GH || this.scene.blocked[y][x]) return; const [cx, cy] = this._tileOf(this.player); this.player.path = this._find(cx, cy, x, y) || []; }
}

OfficeSim.STATES = STATES; OfficeSim.STATE_LABEL = STATE_LABEL; OfficeSim.STATE_COLOR = STATE_COLOR; OfficeSim.PROVIDERS = PROVIDERS; OfficeSim.ROLE_LABEL = ROLE_LABEL; OfficeSim.PHASE_LABEL = PHASE_LABEL;
root.OfficeSim = OfficeSim;
if (typeof module === 'object' && module.exports) module.exports = OfficeSim;
})(typeof window !== 'undefined' ? window : globalThis);
