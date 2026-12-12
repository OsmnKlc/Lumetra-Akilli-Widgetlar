'use strict';
/* Hızlı Başlatıcı — UI */
const $ = s => document.querySelector(s);
const WV = window.chrome && window.chrome.webview;
// Konum: theme.json "loc" (Görünüm ayarları / Hava Durumu etiketi / harita tıklaması); hiç konum yoksa ilk kurulumda bir kez IP ile, o da olmazsa İstanbul
let LAT = 41.015, LON = 28.979, LOC_NAME = 'İstanbul';
function validLoc(l) { return !!l && isFinite(parseFloat(l.lat)) && isFinite(parseFloat(l.lon)) && Math.abs(l.lat) <= 90 && Math.abs(l.lon) <= 180; }
function useLoc(l) { LAT = +parseFloat(l.lat).toFixed(3); LON = +parseFloat(l.lon).toFixed(3); LOC_NAME = l.name || ''; }
async function autoLoc() {
  let c = null; try { c = JSON.parse(localStorage.getItem('wpAutoLoc') || 'null'); } catch (e) { }
  if (validLoc(c) && Date.now() - (c.ts || 0) < 864e5) return useLoc(c);
  const j = async u => { const r = await fetch(u, { cache: 'no-store' }); if (!r.ok) throw new Error('HTTP ' + r.status); return r.json(); };
  let l = null;
  try { const d = await j('https://ipapi.co/json/'); if (d && isFinite(d.latitude)) l = { name: d.city, lat: d.latitude, lon: d.longitude }; } catch (e) { }
  if (!l) try { const d = await j('https://ipwho.is/'); if (d && d.success !== false) l = { name: d.city, lat: d.latitude, lon: d.longitude }; } catch (e) { }
  if (validLoc(l)) { l.ts = Date.now(); try { localStorage.setItem('wpAutoLoc', JSON.stringify(l)); } catch (e) { } useLoc(l); } else if (validLoc(c)) useLoc(c);
}
// theme.json'daki loc her zaman önceliklidir. IP ile algılama yalnızca hiç konum kaydedilmemiş ilk kurulumda (Hava Durumu widget'ı konumu kaydetmeye fırsat bulamadıysa) bir kez çalışır.
let locSeen = false, locTimer = null;
window.addEventListener('wptheme', e => {
  const m = e.detail && e.detail.loc;
  if (validLoc(m)) { locSeen = true; clearTimeout(locTimer); useLoc(m); }
  else if (!locSeen && !locTimer) locTimer = setTimeout(() => { if (!locSeen) autoLoc(); }, 8000);
});

// ---------------------------------------------------------------- RPC
let RID = 0; const PEND = {};
function send(o) { try { WV.postMessage(JSON.stringify(o)); } catch (e) { } }
function rpc(t, o, timeout) {
  return new Promise(res => {
    const id = ++RID; PEND[id] = res;
    send(Object.assign({ t: t, rid: id }, o || {}));
    setTimeout(() => { if (PEND[id]) { delete PEND[id]; res(null); } }, timeout || 45000);
  });
}
function log(m) { send({ t: 'log', msg: String(m).slice(0, 600) }); }
window.onerror = (m, s, l, c) => { log('ERR ' + m + ' @' + l + ':' + c); };

// ---------------------------------------------------------------- state
const S = {
  cfg: { hk: 'Alt+Boşluk', hkOk: true, maxH: 900 }, open: false,
  apps: [], appsById: {}, appsReady: false, status: '',
  pins: null, shortcuts: null, notes: [], profiles: null, prefs: {}, usage: {}, timers: [], projCfg: { roots: [] },
  recent: null, recentAt: 0, projects: null, projAt: 0,
  qb: { v: '', c: 0, all: false },
  mode: null, sel: 0, items: [], selKey: null,
  ctx: null, form: null, confirm: null, drop: null, dragging: false,
  pvPath: null, toastT: 0, idleMsg: null
};
const PREF_DEF = { acc: 'buz', glass: 'normal', openCat: 'Oyunlar', showRecent: true, hk: null };

// ---------------------------------------------------------------- helpers
function esc(s) { return String(s == null ? '' : s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c])); }
const TRM = { 'ç': 'c', 'ğ': 'g', 'ı': 'i', 'ö': 'o', 'ş': 's', 'ü': 'u', 'â': 'a', 'î': 'i', 'û': 'u' };
function norm(s) { return String(s || '').toLocaleLowerCase('tr').replace(/[çğıöşüâîû]/g, c => TRM[c]).replace(/i̇/g, 'i'); }
function trLower(s) { return String(s).toLocaleLowerCase('tr'); }
function trUpper(s) { return String(s).toLocaleUpperCase('tr'); }
function trTitle(s) { return trLower(s).replace(/(^|[\s\-(/"'])(\S)/g, (m, a, b) => a + trUpper(b)); }
function fmtNum(n, d) { return Number(n).toLocaleString('tr-TR', { maximumFractionDigits: d == null ? 6 : d }); }
function fmtSize(b) { if (b == null) return ''; const u = ['B', 'KB', 'MB', 'GB', 'TB']; let i = 0; while (b >= 1024 && i < 4) { b /= 1024; i++; } return fmtNum(b, i ? 1 : 0) + ' ' + u[i]; }
function ago(ms) {
  if (!ms) return ''; const s = (Date.now() - ms) / 1000;
  if (s < 60) return 'az önce'; if (s < 3600) return Math.floor(s / 60) + ' dk önce'; if (s < 86400) return Math.floor(s / 3600) + ' sa önce';
  const d = Math.floor(s / 86400); if (d === 1) return 'dün'; if (d < 30) return d + ' gün önce';
  return new Date(ms).toLocaleDateString('tr-TR', { day: 'numeric', month: 'short', year: d > 300 ? 'numeric' : undefined });
}
function shortPath(p) {
  if (!p) return ''; const u = (S.cfg.home || '') + '\\';
  let s = p; if (u.length > 4 && s.toLowerCase().startsWith(u.toLowerCase())) s = '~\\' + s.slice(u.length);
  s = s.replace(/^~\\OneDrive\\/i, 'OneDrive\\'); return s;
}
function hilite(name, q) {
  if (!q) return esc(name);
  const n = norm(name), nq = norm(q).trim(); if (!nq) return esc(name);
  const i = n.indexOf(nq);
  if (i >= 0 && n.length === name.length) return esc(name.slice(0, i)) + '<b>' + esc(name.slice(i, i + nq.length)) + '</b>' + esc(name.slice(i + nq.length));
  return esc(name);
}
function deb(fn, ms) { let t; return function () { const a = arguments; clearTimeout(t); t = setTimeout(() => fn.apply(null, a), ms); }; }
function uid() { return Date.now().toString(36) + Math.random().toString(36).slice(2, 6); }

// fuzzy score
function score(name, q, extra) {
  const n = norm(name), nq = norm(q).trim(); if (!nq) return 0;
  let s = 0;
  if (n === nq) s = 100;
  else if (n.startsWith(nq)) s = 90 - Math.min(10, n.length - nq.length) * .3;
  else {
    const words = n.split(/[\s\-_.:()\[\]]+/).filter(Boolean);
    if (words.some(w => w.startsWith(nq))) s = 78;
    else if (words.length > 1 && words.map(w => w[0]).join('').startsWith(nq) && nq.length >= 2) s = 70;
    else if (n.indexOf(nq) >= 0) s = 58;
    else if (extra && norm(extra).indexOf(nq) >= 0) s = 44;
    else if (nq.length >= 3) { let j = 0; for (let i = 0; i < n.length && j < nq.length; i++) if (n[i] === nq[j]) j++; if (j === nq.length) s = 26; }
  }
  return s;
}

// ---------------------------------------------------------------- data
async function loadKey(k, def) {
  const r = await rpc('load', { key: k }, 8000);
  if (r) { try { return JSON.parse(r); } catch (e) { } }
  return def;
}
const saveTimers = {};
function save(k) {
  clearTimeout(saveTimers[k]);
  saveTimers[k] = setTimeout(() => {
    const v = { pins: S.pins, shortcuts: S.shortcuts, notes: S.notes, profiles: S.profiles, prefs: S.prefs, usage: S.usage, timers: S.timers, projects: S.projCfg }[k];
    send({ t: 'save', key: k, json: JSON.stringify(v) });
  }, 250);
}
function defShortcuts() {
  return [
    { k: 'yt', n: 'YouTube', t: 'https://www.youtube.com' },
    { k: 'gm', n: 'Gmail', t: 'https://mail.google.com' },
    { k: 'wa', n: 'WhatsApp Web', t: 'https://web.whatsapp.com' },
    { k: 'pc', n: 'Play Console', t: 'https://play.google.com/console' },
    { k: 'ind', n: 'İndirilenler', t: S.cfg.dl || '' },
    { k: 'mas', n: 'Masaüstü', t: S.cfg.desk || '' },
    { k: 'bel', n: 'Belgeler', t: S.cfg.docs || '' },
    { k: 'res', n: 'Resimler', t: S.cfg.pics || '' }
  ];
}
function defProfiles() {
  return [{ id: uid(), n: 'Oyun modu', steps: 'Discord; Steam', ic: 'gamepad' },
  { id: uid(), n: 'Çalışma', steps: 'Cursor; https://mail.google.com', ic: 'code' }];
}
function bumpUsage(key) {
  const u = S.usage[key] || { c: 0, t: 0 }; u.c++; u.t = Date.now(); S.usage[key] = u;
  const keys = Object.keys(S.usage); if (keys.length > 600) { keys.sort((a, b) => S.usage[a].t - S.usage[b].t).slice(0, 100).forEach(k => delete S.usage[k]); }
  save('usage');
}
function usageBoost(key, app) {
  const u = S.usage[key]; let b = 0;
  if (u) { b += Math.log(1 + u.c) * 7; const d = (Date.now() - u.t) / 864e5; if (d < 2) b += 6; else if (d < 14) b += 3; }
  if (app) { b += Math.log(1 + (app.cnt || 0)) * 2.2; if (app.last) { const d = (Date.now() - app.last) / 864e5; if (d < 7) b += 3; } }
  return b;
}

// ---------------------------------------------------------------- text buffer
function bufInsert(b, s) { if (b.all) { b.v = ''; b.c = 0; b.all = false; } b.v = b.v.slice(0, b.c) + s + b.v.slice(b.c); b.c += s.length; }
function bufKey(b, k, ctrl, shift) {
  // returns true if handled
  if (ctrl && k === 65) { b.all = b.v.length > 0; return true; }
  if (k === 8) {
    if (b.all) { b.v = ''; b.c = 0; b.all = false; return true; }
    if (b.c === 0) return false;
    if (ctrl) { let i = b.c; while (i > 0 && b.v[i - 1] === ' ') i--; while (i > 0 && b.v[i - 1] !== ' ') i--; b.v = b.v.slice(0, i) + b.v.slice(b.c); b.c = i; }
    else { b.v = b.v.slice(0, b.c - 1) + b.v.slice(b.c); b.c--; }
    return true;
  }
  if (k === 46) { if (b.all) { b.v = ''; b.c = 0; b.all = false; return true; } if (b.c < b.v.length) { b.v = b.v.slice(0, b.c) + b.v.slice(b.c + 1); return true; } return false; }
  if (k === 37) { if (b.all) { b.all = false; b.c = 0; return true; } if (b.c > 0) { b.c--; if (ctrl) { while (b.c > 0 && b.v[b.c - 1] !== ' ') b.c--; } return true; } return false; }
  if (k === 39) { if (b.all) { b.all = false; b.c = b.v.length; return true; } if (b.c < b.v.length) { b.c++; if (ctrl) { while (b.c < b.v.length && b.v[b.c] !== ' ') b.c++; } return true; } return false; }
  if (k === 36) { b.all = false; b.c = 0; return true; }
  if (k === 35) { b.all = false; b.c = b.v.length; return true; }
  return false;
}
function bufHtml(b, ph, prefixLen) {
  if (!b.v) return ph != null ? '<span class="caret"></span><span class="ph">' + esc(ph) + '</span>' : '<span class="caret"></span>';
  if (b.all) return '<span class="sel">' + esc(b.v) + '</span><span class="caret"></span>';
  const v = b.v, c = b.c, pl = prefixLen || 0;
  const part = (s, from) => { // color prefix
    if (!pl || from >= pl) return esc(s);
    const cut = Math.max(0, Math.min(s.length, pl - from));
    return '<span class="pre">' + esc(s.slice(0, cut)) + '</span>' + esc(s.slice(cut));
  };
  return part(v.slice(0, c), 0) + '<span class="caret"></span>' + part(v.slice(c), c);
}
// ---------------------------------------------------------------- actions
function launch(target, mode, args) { if (!target) return; send({ t: 'launch', target: target, mode: mode || '', args: args || '' }); }
function reveal(p) { send({ t: 'reveal', path: p }); }
function copyText(s, msg) { rpc('copy', { text: String(s) }); toast(msg || 'Panoya kopyalandı'); }
function closeL() { send({ t: 'close' }); }
function webUrl(u) { return /^[a-z]+:/i.test(u) ? u : 'https://' + u; }
function isUrl(q) { return /^(https?:\/\/)?(www\.)?[\w-]+(\.[\w-]+)*\.[a-z]{2,}(:\d+)?(\/\S*)?$/i.test(q) && !/\s/.test(q); }

function runApp(a, mode) {
  if (!a) return;
  bumpUsage('a:' + a.id);
  if (mode === 'folder') { if (a.target && /^[a-z]:\\/i.test(a.target)) reveal(a.target); else toast('Bu uygulamanın klasörü yok (Mağaza uygulaması)'); return; }
  if (mode === 'admin') { const t = a.target && /\.exe$/i.test(a.target) ? a.target : a.launch; launch(t, 'admin'); return; }
  launch(a.launch);
}
function runPath(p, dir, mode) {
  bumpUsage('p:' + p);
  if (mode === 'folder') { reveal(p); return; }
  if (mode === 'admin') { launch(p, 'admin'); return; }
  if (mode === 'cursor') { launch(p, 'cursor'); return; }
  launch(p);
}
function resolveStep(s) {
  s = s.trim(); if (!s) return null;
  if (s[0] === '>' || /^[a-z]+:/i.test(s) || /^[a-z]:\\/i.test(s) || /^\\\\/.test(s)) return s;
  if (isUrl(s)) return webUrl(s);
  const sc = (S.shortcuts || []).find(x => norm(x.k) === norm(s)); if (sc) return sc.t;
  let best = null, bs = 0;
  for (const a of S.apps) { if (a.hidden) continue; const sc2 = score(a.name, s); if (sc2 > bs) { bs = sc2; best = a; } }
  return best && bs >= 58 ? best.launch : s;
}
function runProfile(p) {
  const steps = String(p.steps || '').split(/[;\n]/).map(resolveStep).filter(Boolean);
  if (!steps.length) { toast('Profilde adım yok'); return; }
  bumpUsage('pr:' + p.id);
  send({ t: 'launch', target: '', mode: 'chain', steps: steps });
  toast(p.n + ' başlatılıyor…');
}

// ---------------------------------------------------------------- icons for items
const CAT = {
  'Oyunlar': { g: ['#9b7dff', '#6b4ce0'], r: '155,125,255', i: 'gamepad' },
  'Programlar': { g: ['#6cc4f0', '#3d97d6'], r: '108,196,240', i: 'app' },
  'Geliştirme': { g: ['#3fd2b0', '#1a8f78'], r: '63,210,176', i: 'code' },
  'İnternet': { g: ['#7fd0f5', '#2a6fa8'], r: '127,208,245', i: 'globe' },
  'Medya': { g: ['#ff7aa2', '#c43a6a'], r: '255,122,162', i: 'play' },
  'Ofis': { g: ['#f0c27a', '#c4892a'], r: '240,194,122', i: 'doc' },
  'Sistem araçları': { g: ['#8a94a6', '#4a5568'], r: '138,148,166', i: 'gear' },
  'Market': { g: ['#8b7cf5', '#4c3cc7'], r: '139,124,245', i: 'bag' }
};
const CAT_ORDER = ['Oyunlar', 'Programlar', 'Geliştirme', 'İnternet', 'Medya', 'Ofis', 'Sistem araçları', 'Market'];
function grad(a, b) { return 'background:linear-gradient(145deg,' + a + ',' + b + ')'; }
function tintIco(name, g, sm) { return '<div class="ico tint' + (sm ? ' sm' : '') + '" style="' + grad(g[0], g[1]) + '">' + IC.svg(name) + '</div>'; }
const T = { // tints
  blue: ['#7fd0f5', '#3d97d6'], violet: ['#9b7dff', '#6b4ce0'], teal: ['#3fd2b0', '#1a8f78'], pink: ['#ff7aa2', '#c43a6a'],
  amber: ['#f0c27a', '#c4892a'], gray: ['#8a94a6', '#4a5568'], red: ['#ff8a7a', '#d0453b'], green: ['#7ee08a', '#2f9e52'], indigo: ['#8b7cf5', '#4c3cc7']
};
function appIco(a, sm) {
  if (!a) return tintIco('app', T.gray, sm);
  if (a.cover && S.cfg.steam && sm) return '<div class="ico sm cov"><img src="https://hbs.local/' + esc(a.cover) + '" onerror="this.parentNode.classList.remove(\'cov\');this.remove()"></div>';
  if (a.ic) return '<div class="ico app' + (sm ? ' sm' : '') + '"><img src="https://hbc.local/icons/' + esc(a.ic) + '" loading="lazy"></div>';
  const c = CAT[a.cat] || CAT['Programlar'];
  return '<div class="ico tint' + (sm ? ' sm' : '') + '" style="' + grad(c.g[0], c.g[1]) + '"><span class="let">' + esc((a.name || '?')[0].toLocaleUpperCase('tr')) + '</span></div>';
}
const EXT = {
  image: ['.png', '.jpg', '.jpeg', '.gif', '.webp', '.bmp', '.svg', '.ico', '.psd', '.tif', '.tiff', '.heic'],
  video: ['.mp4', '.mkv', '.avi', '.mov', '.webm', '.wmv', '.flv'],
  audio: ['.mp3', '.wav', '.flac', '.ogg', '.m4a', '.aac'],
  archive: ['.zip', '.rar', '.7z', '.tar', '.gz', '.iso'],
  code: ['.cs', '.js', '.ts', '.py', '.json', '.html', '.css', '.xml', '.gd', '.lua', '.cpp', '.h', '.c', '.java', '.kt', '.ps1', '.bat', '.cmd', '.sh', '.yml', '.yaml', '.sql', '.uproject', '.sln', '.csproj'],
  pdf: ['.pdf'],
  doc: ['.doc', '.docx', '.txt', '.md', '.rtf', '.odt', '.xls', '.xlsx', '.csv', '.ppt', '.pptx', '.log', '.ini'],
  exe: ['.exe', '.msi', '.lnk', '.apk', '.aab', '.appx']
};
function extKind(ext) { for (const k in EXT) if (EXT[k].indexOf(ext) >= 0) return k; return 'file'; }
const KIND_T = { image: T.pink, video: T.violet, audio: T.pink, archive: T.amber, code: T.teal, pdf: T.red, doc: T.blue, exe: T.indigo, file: T.gray };
function fileIco(f, sm) {
  if (f.dir) return tintIco('folder', T.amber, sm);
  const k = extKind(f.ext || ''); return tintIco(k === 'file' ? 'file' : k, KIND_T[k], sm);
}
const isCodeLike = f => f.dir || ['code', 'doc'].indexOf(extKind(f.ext || '')) >= 0;

// ---------------------------------------------------------------- pins
function pinKey(p) { return p.a ? 'a:' + p.a : 'p:' + p.p; }
function isPinned(key) { return (S.pins || []).some(p => pinKey(p) === key); }
function togglePin(pin) {
  const k = pinKey(pin); const i = S.pins.findIndex(p => pinKey(p) === k);
  if (i >= 0) { S.pins.splice(i, 1); toast('Sabitleme kaldırıldı'); } else { S.pins.push(pin); toast('Sabitlendi'); }
  save('pins'); render();
}
function defaultPins() {
  const l = S.apps.filter(a => !a.hidden && a.cat !== 'Sistem araçları').slice().sort((a, b) => (b.cnt || 0) - (a.cnt || 0) || (b.last || 0) - (a.last || 0));
  return l.slice(0, 8).map(a => ({ a: a.id }));
}

// ---------------------------------------------------------------- item builders
// item: {key, html (row/tile/etc), act(mode), ctx:[...], prev:{path,dir}, pin}
function ctxApp(a) {
  const l = [{ n: 'Aç', i: 'play', k: '↵', f: () => runApp(a) },
  { n: 'Yönetici olarak çalıştır', i: 'shield', k: 'Ctrl+Shift+↵', f: () => runApp(a, 'admin') }];
  if (a.target && /^[a-z]:\\/i.test(a.target)) { l.push({ n: 'Dosya konumunu aç', i: 'folderOpen', k: 'Ctrl+↵', f: () => runApp(a, 'folder') }); l.push({ n: 'Yolu kopyala', i: 'copy', f: () => copyText(a.target) }); }
  l.push({ sep: 1 });
  l.push(isPinned('a:' + a.id) ? { n: 'Sabitlemeyi kaldır', i: 'unpin', k: 'Ctrl+P', f: () => togglePin({ a: a.id }) } : { n: 'Sabitle', i: 'pin', k: 'Ctrl+P', f: () => togglePin({ a: a.id }) });
  if (a.src === 'start' || a.store) l.push({ n: 'Kaldır…', i: 'trash', f: () => send({ t: 'uninstall' }) });
  return l;
}
function isProtectedPath(p) {
  const n = String(p || '').replace(/\//g, '\\').toLowerCase();
  const roots = ['c:\\windows', 'c:\\program files', 'c:\\program files (x86)'];
  return roots.some(r => n === r || n.startsWith(r + '\\'));
}
function notGone(f) { return f && f.path && !(S.gone && S.gone[String(f.path).toLowerCase()]); }
function previewFile(f) { if (window.hpvPreview) window.hpvPreview(f); }
async function trashFile(f) {
  if (!f || f.dir || isProtectedPath(f.path)) return;
  const r = await rpc('recycle', { path: f.path }, 20000);
  if (!r || !r.ok) { toast((r && r.err) || 'Silinemedi'); return; }
  S.gone = S.gone || {}; S.gone[String(f.path).toLowerCase()] = f;
  closeCtx(); render(true);
  trashToast(f);
}
function trashToast(f) {
  const el = $('#toast');
  el.className = 'undo on';
  el.innerHTML = '<span class="ut">Dosya silindi</span><span class="us">·</span><button class="ub" type="button">Geri al</button>';
  const hide = () => { el.classList.remove('on'); clearTimeout(S.toastT); };
  const undo = async () => {
    hide();
    const r = await rpc('unrecycle', { path: f.path }, 20000);
    if (!r || !r.ok) { toast((r && r.err) || 'Geri alınamadı'); return; }
    if (S.gone) delete S.gone[String(f.path).toLowerCase()];
    render(true);
  };
  const btn = el.querySelector('.ub');
  if (btn) btn.onclick = ev => { ev.preventDefault(); ev.stopPropagation(); undo(); };
  clearTimeout(S.toastT);
  S.toastT = setTimeout(hide, 5000);
}
function ctxPath(f) {
  if (f.dir) {
    const l = [{ n: 'Aç', i: 'folderOpen', k: '↵', f: () => runPath(f.path, true) },
    { n: 'Üst klasörde göster', i: 'folder', k: 'Ctrl+↵', f: () => runPath(f.path, true, 'folder') },
    { n: 'Yolu kopyala', i: 'copy', f: () => copyText(f.path) },
    { n: 'Önizle', i: 'eye', k: 'Boşluk', f: () => previewFile(f) }];
    if (isCodeLike(f)) l.push({ n: "Cursor'da aç", i: 'code', f: () => runPath(f.path, true, 'cursor') });
    l.push({ n: 'Burada terminal aç', i: 'terminal', f: () => launch('cd /d "' + f.path + '"', 'cmdwin') });
    l.push({ sep: 1 });
    l.push({ n: 'Sil', i: 'trash', danger: 1, dis: 1, f: () => {} });
    return l;
  }
  const prot = isProtectedPath(f.path);
  return [
    { n: 'Aç', i: 'play', k: '↵', f: () => runPath(f.path, false) },
    { n: 'Dosya konumunu aç', i: 'folderOpen', k: 'Ctrl+↵', f: () => runPath(f.path, false, 'folder') },
    { n: 'Yolu kopyala', i: 'copy', f: () => copyText(f.path) },
    { n: 'Önizle', i: 'eye', k: 'Boşluk', f: () => previewFile(f) },
    { sep: 1 },
    { n: 'Sil', i: 'trash', danger: 1, dis: prot ? 1 : 0, f: prot ? () => {} : () => trashFile(f) }
  ];
}
function row(o) { // {ico, name, q, sub, right, tag, cls}
  return '<div class="row' + (o.cls ? ' ' + o.cls : '') + '">' + (o.ico || '') + '<div class="rt"><div class="n">' + (o.nameHtml || hilite(o.name, o.q)) + '</div>' +
    (o.sub ? '<div class="p">' + esc(o.sub) + '</div>' : '') + '</div>' + (o.tag ? '<span class="tag' + (o.tagCls ? ' ' + o.tagCls : '') + '">' + esc(o.tag) + '</span>' : '') +
    (o.right ? '<span class="ra' + (o.rightAlways ? ' always' : '') + '">' + esc(o.right) + '</span>' : '') + '</div>';
}
function appItem(a, q) {
  const srcLbl = a.src === 'steam' ? 'Steam' : a.src === 'epic' ? 'Epic Games' : a.store ? 'Mağaza uygulaması' : '';
  return {
    key: 'a:' + a.id, act: m => runApp(a, m), ctx: ctxApp(a), pin: { a: a.id },
    html: row({ ico: appIco(a, true), name: a.name, q: q, sub: [a.cat, srcLbl].filter(Boolean).join(' · '), right: 'Aç ↵' })
  };
}
function fileItem(f, q, extraSub) {
  const it = {
    key: 'p:' + f.path, act: m => runPath(f.path, f.dir, m), ctx: ctxPath(f), pin: { p: f.path, n: f.name, dir: !!f.dir, ext: f.ext || '' }, prev: f,
    html: row({ ico: fileIco(f, true), name: f.name, q: q, sub: (extraSub ? extraSub + ' · ' : '') + shortPath(f.parent || ''), right: f.mt ? ago(f.mt) : '', rightAlways: !!f.mt })
  };
  if (!f.dir && !isProtectedPath(f.path)) it.del = () => trashFile(f);
  return it;
}
function simpleItem(key, icoName, tint, name, sub, act, o) {
  o = o || {};
  return Object.assign({ key: key, act: act, html: row({ ico: tintIco(icoName, tint, true), name: name, nameHtml: o.nameHtml, q: o.q, sub: sub, right: o.right || '', tag: o.tag, tagCls: o.tagCls, rightAlways: o.rightAlways }) }, o.extra || {});
}

// ---------------------------------------------------------------- command catalog
function confirmRun(id, label, fn) {
  if (S.confirm && S.confirm.id === id && Date.now() - S.confirm.t < 4000) { S.confirm = null; fn(); return; }
  S.confirm = { id: id, t: Date.now() }; toast('Onaylamak için tekrar bas: ' + label); render();
}
const CMDS = [
  { id: 'ip', n: 'IP adresim', k: 'ip adres public yerel local', i: 'network', t: T.blue, run: () => enterTool('ip') },
  { id: 'ping', n: 'Ping testi', k: 'ping gecikme latency', i: 'gauge', t: T.teal, run: () => setQuery('ping ') },
  { id: 'wifi', n: 'Wi-Fi şifresi', k: 'wifi kablosuz sifre password', i: 'wifi', t: T.blue, run: () => enterTool('wifi') },
  { id: 'speed', n: 'İnternet hız testi', k: 'hiz testi speed test internet', i: 'gauge', t: T.green, run: () => enterTool('speed') },
  { id: 'ipconfig', n: 'ipconfig', k: 'ipconfig ag network', i: 'terminal', t: T.gray, run: () => enterTool('ipconfig') },
  { id: 'ipconfigall', n: 'ipconfig /all', k: 'ipconfig all ayrinti', i: 'terminal', t: T.gray, run: () => enterTool('ipconfigall') },
  { id: 'flushdns', n: 'DNS önbelleğini temizle', k: 'dns temizle flush', i: 'broom', t: T.teal, run: () => enterTool('flushdns') },
  { id: 'procs', n: 'İşlemler (en çok RAM)', k: 'islemler ram bellek process gorev', i: 'cpu', t: T.violet, run: () => setMode('procs') },
  { id: 'taskmgr', n: 'Görev Yöneticisi', k: 'gorev yoneticisi task manager', i: 'cpu', t: T.gray, run: () => launch('taskmgr.exe') },
  { id: 'bin', n: 'Geri dönüşüm kutusunu boşalt', k: 'cop geri donusum bosalt recycle', i: 'trash', t: T.red, run: () => confirmRun('bin', 'Çöpü boşalt', () => { rpc('cmd', { name: 'emptybin' }); toast('Geri dönüşüm kutusu boşaltıldı'); }) },
  { id: 'logoff', n: 'Oturumu kapat', k: 'oturumu kapat logoff cikis', i: 'logout', t: T.gray, run: () => confirmRun('logoff', 'Oturumu kapat', () => send({ t: 'power', name: 'logoff' })) },
  { id: 'ssfull', n: 'Ekran görüntüsü (tam ekran)', k: 'ss ekran goruntusu screenshot tam', i: 'camera', t: T.pink, run: () => send({ t: 'shot', full: true }) },
  { id: 'ssreg', n: 'Ekran görüntüsü (bölge seç)', k: 'ss ekran goruntusu bolge alan screenshot', i: 'crop', t: T.pink, run: () => send({ t: 'shot', full: false }) },
  { id: 'settings', n: 'Windows Ayarları', k: 'ayarlar settings windows', i: 'gear', t: T.gray, run: () => launch('ms-settings:') },
  { id: 'control', n: 'Denetim Masası', k: 'denetim masasi control panel', i: 'sliders', t: T.gray, run: () => launch('control.exe') },
  { id: 'devmgmt', n: 'Aygıt Yöneticisi', k: 'aygit yoneticisi device manager surucu', i: 'cpu', t: T.gray, run: () => launch('devmgmt.msc') },
  { id: 'services', n: 'Hizmetler', k: 'hizmetler services', i: 'gear', t: T.gray, run: () => launch('services.msc') },
  { id: 'diskmgmt', n: 'Disk Yönetimi', k: 'disk yonetimi partition', i: 'archive', t: T.gray, run: () => launch('diskmgmt.msc') },
  { id: 'regedit', n: 'Kayıt Defteri', k: 'kayit defteri regedit registry', i: 'hash', t: T.gray, run: () => launch('regedit.exe') },
  { id: 'cmd', n: 'Komut İstemi', k: 'cmd komut istemi terminal', i: 'terminal', t: T.gray, run: () => launch('cmd.exe') },
  { id: 'ps', n: 'PowerShell', k: 'powershell terminal', i: 'terminal', t: T.blue, run: () => launch('powershell.exe') },
  { id: 'sound', n: 'Ses ayarları', k: 'ses ayarlari sound', i: 'audio', t: T.gray, run: () => launch('ms-settings:sound') },
  { id: 'display', n: 'Ekran ayarları', k: 'ekran ayarlari display cozunurluk', i: 'window', t: T.gray, run: () => launch('ms-settings:display') },
  { id: 'bt', n: 'Bluetooth', k: 'bluetooth', i: 'network', t: T.blue, run: () => launch('ms-settings:bluetooth') },
  { id: 'ncpa', n: 'Ağ bağlantıları', k: 'ag baglantilari network adapter ncpa', i: 'network', t: T.gray, run: () => launch('ncpa.cpl') },
  { id: 'apps', n: 'Uygulamaları kaldır', k: 'uygulama kaldir uninstall programlar', i: 'trash', t: T.gray, run: () => launch('ms-settings:appsfeatures') },
  { id: 'startup', n: 'Başlangıç uygulamaları', k: 'baslangic startup', i: 'rocket', t: T.gray, run: () => launch('ms-settings:startupapps') },
  { id: 'wu', n: 'Windows Update', k: 'windows update guncelleme', i: 'restart', t: T.blue, run: () => launch('ms-settings:windowsupdate') },
  { id: 'temp', n: 'Temp klasörünü aç', k: 'temp gecici dosyalar', i: 'folder', t: T.amber, run: () => send({ t: 'launch', target: '', mode: 'chain', steps: ['>start "" "%TEMP%"'] }) },
  { id: 'unused', n: 'Kullanılmayan uygulamalar', k: 'kullanilmayan uygulamalar unused', i: 'broom', t: T.amber, run: () => setMode('unused') },
  { id: 'recent', n: 'Son dosyalar', k: 'son dosyalar recent', i: 'history', t: T.blue, run: () => setMode('recent') },
  { id: 'projects', n: 'Projeler', k: 'proje projeler project', i: 'project', t: T.teal, run: () => setMode('projects') },
  { id: 'notes', n: 'Notlar ve yapılacaklar', k: 'not notlar yapilacak todo', i: 'note', t: T.amber, run: () => setMode('notes') },
  { id: 'shortcuts', n: 'Kısayollar', k: 'kisayol kisayollar alias', i: 'shortcut', t: T.blue, run: () => setMode('shortcuts') },
  { id: 'profiles', n: 'Başlatma profilleri', k: 'profil profiller oyun modu', i: 'rocket', t: T.violet, run: () => setMode('profiles') },
  { id: 'emoji', n: 'Emoji ara', k: 'emoji', i: 'smile', t: T.amber, run: () => setMode('emoji') },
  { id: 'hbset', n: 'Başlatıcı ayarları', k: 'baslatici ayarlar tema renk kisayol tusu', i: 'gear', t: T.blue, run: () => setMode('settings') },
  { id: 'reindex', n: 'Dosyaları yeniden dizinle', k: 'yeniden dizinle index tara', i: 'restart', t: T.teal, run: () => { rpc('reindex'); toast('Dizinleme başladı'); } },
  { id: 'help', n: 'Yardım: neler yazabilirim?', k: 'yardim help', i: 'help', t: T.blue, run: () => setMode('help') }
];
function cmdItem(c, q) {
  const conf = S.confirm && S.confirm.id === c.id && Date.now() - S.confirm.t < 4000;
  return simpleItem('c:' + c.id, c.i, c.t, c.n, conf ? 'Onaylamak için tekrar ↵' : 'Komut', () => c.run(), { q: q, tag: conf ? 'Onay' : null, tagCls: 'warn', right: 'Çalıştır ↵' });
}

// ---------------------------------------------------------------- async cache
const AC = new Map();
function getA(key, fn, delay) {
  const e = AC.get(key);
  if (e) { e.t = Date.now(); return e.st === 'd' ? e.v : undefined; }
  const ent = { st: 'p', v: undefined, t: Date.now() }; AC.set(key, ent);
  const go = () => Promise.resolve(fn()).then(v => { ent.st = 'd'; ent.v = v; if (S.open) render(true); }, () => { ent.st = 'd'; ent.v = null; if (S.open) render(true); });
  if (delay) setTimeout(() => { if (AC.get(key) === ent) go(); }, delay); else go();
  if (AC.size > 200) { const ks = [...AC.keys()]; ks.slice(0, 60).forEach(k => AC.delete(k)); }
  return undefined;
}
function dropA(prefix) { for (const k of [...AC.keys()]) if (k.startsWith(prefix)) AC.delete(k); }
// ---------------------------------------------------------------- answers
function answerHtml(big, small, extra) {
  return '<div class="answer">' + (extra || '') + '<div style="flex:1;min-width:0"><div class="big">' + big + '</div>' + (small ? '<div class="small">' + small + '</div>' : '') + '</div></div>';
}
function answerItem(key, big, small, act, extra) { return { key: key, ans: true, act: act, html: answerHtml(big, small, extra) }; }

// calculator
function calc(q) {
  let s = q.trim(); if (s[0] === '=') s = s.slice(1);
  s = s.replace(/×/g, '*').replace(/÷/g, '/').replace(/(\d)\s*x\s*(\d)/gi, '$1*$2');
  if (!/\d/.test(s)) return null;
  if (!/[+\-*/^%()]|sqrt|kok|kök|pi/i.test(s) && q.trim()[0] !== '=') return null;
  if (/^-?\d+([.,]\d+)?$/.test(s.trim())) return null;
  let e = s.replace(/,/g, '.').replace(/kök|kok|sqrt/gi, 'Math.sqrt').replace(/\bpi\b/gi, 'Math.PI').replace(/\^/g, '**')
    .replace(/(\d+(?:\.\d+)?)%/g, '($1/100)');
  if (!/^[\d\s+\-*/().]*$/.test(e.replace(/Math\.sqrt|Math\.PI|\*\*/g, ''))) return null;
  try { const v = Function('"use strict";return (' + e + ')')(); if (typeof v !== 'number' || !isFinite(v)) return null; return v; } catch (x) { return null; }
}

// units
const UNITS = {
  len: { mm: .001, cm: .01, m: 1, metre: 1, km: 1000, inc: .0254, inç: .0254, in: .0254, inch: .0254, ft: .3048, feet: .3048, fit: .3048, ayak: .3048, yd: .9144, yarda: .9144, mil: 1609.344, mi: 1609.344, mile: 1609.344, deniz: 1852, nmi: 1852 },
  mass: { mg: .001, g: 1, gr: 1, gram: 1, kg: 1000, kilo: 1000, ton: 1e6, lb: 453.592, lbs: 453.592, pound: 453.592, libre: 453.592, oz: 28.3495, ons: 28.3495 },
  vol: { ml: .001, cl: .01, l: 1, lt: 1, litre: 1, gal: 3.78541, galon: 3.78541, bardak: .24, floz: .0295735 },
  data: { b: 1, bayt: 1, byte: 1, kb: 1024, mb: 1048576, gb: 1073741824, tb: 1099511627776 },
  time: { ms: .001, sn: 1, s: 1, saniye: 1, dk: 60, dakika: 60, min: 60, sa: 3600, saat: 3600, h: 3600, gun: 86400, gün: 86400, hafta: 604800, ay: 2629800, yil: 31557600, yıl: 31557600 },
  speed: { kmh: 1, 'km/h': 1, kmsa: 1, 'km/sa': 1, mph: 1.609344, ms_: 3.6, knot: 1.852, kt: 1.852, deniz_mili: 1.852 },
  area: { m2: 1, 'm²': 1, km2: 1e6, 'km²': 1e6, dönüm: 1000, donum: 1000, hektar: 10000, ha: 10000, ft2: .092903, acre: 4046.86, dekar: 1000 }
};
const TEMPS = { c: 'C', '°c': 'C', celsius: 'C', santigrat: 'C', f: 'F', '°f': 'F', fahrenheit: 'F', k: 'K', kelvin: 'K' };
const CUR = { usd: 'USD', dolar: 'USD', '$': 'USD', eur: 'EUR', euro: 'EUR', avro: 'EUR', '€': 'EUR', tl: 'TRY', try: 'TRY', lira: 'TRY', '₺': 'TRY', gbp: 'GBP', sterlin: 'GBP', '£': 'GBP', jpy: 'JPY', yen: 'JPY', chf: 'CHF', frank: 'CHF', rub: 'RUB', ruble: 'RUB', cad: 'CAD', aud: 'AUD', cny: 'CNY', yuan: 'CNY', sar: 'SAR', riyal: 'SAR', aed: 'AED', dirhem: 'AED', azn: 'AZN', manat: 'AZN', sek: 'SEK', nok: 'NOK', dkk: 'DKK', pln: 'PLN', kwd: 'KWD', btc: null };
function findUnit(u) {
  u = trLower(u).replace(/\.$/, ''); if (u === 'm/s') u = 'ms_';
  for (const g in UNITS) if (UNITS[g][u] != null) return { g: g, f: UNITS[g][u], u: u };
  if (TEMPS[u]) return { g: 'temp', u: TEMPS[u] };
  if (CUR[u]) return { g: 'cur', u: CUR[u] };
  return null;
}
function convert(q) {
  const m = q.trim().match(/^(-?[\d.,]+)\s*([^\d\s]+?)\s*(?:->|=>|=|to|in|ise|kaç|kac|\s)\s*([^\d\s?]+)\s*\??$/i)
    || q.trim().match(/^([$€£₺])\s*(-?[\d.,]+)\s+(?:to\s+|->\s*)?([^\d\s?]+)\s*\??$/i);
  if (!m) return null;
  let num, from, to;
  if (/^[$€£₺]$/.test(m[1])) { num = m[2]; from = m[1]; to = m[3]; } else { num = m[1]; from = m[2]; to = m[3]; }
  const v = parseFloat(num.replace(/\.(?=\d{3}(\D|$))/g, '').replace(',', '.')); if (isNaN(v)) return null;
  const a = findUnit(from), b = findUnit(to); if (!a || !b || a.g !== b.g) return null;
  if (a.g === 'temp') {
    const toC = { C: x => x, F: x => (x - 32) * 5 / 9, K: x => x - 273.15 }[a.u](v);
    const r = { C: x => x, F: x => x * 9 / 5 + 32, K: x => x + 273.15 }[b.u](toC);
    return { v: v, r: r, fu: '°' + a.u, tu: '°' + b.u };
  }
  if (a.g === 'cur') return { cur: true, v: v, from: a.u, to: b.u };
  if (a.g === 'speed' || a.g !== 'speed') return { v: v, r: v * a.f / b.f, fu: from, tu: to };
}

// translate
const LANGS = { en: 'İngilizce', tr: 'Türkçe', de: 'Almanca', fr: 'Fransızca', es: 'İspanyolca', it: 'İtalyanca', ru: 'Rusça', ar: 'Arapça', ja: 'Japonca', ko: 'Korece', zh: 'Çince', pt: 'Portekizce', nl: 'Felemenkçe', az: 'Azerice' };
function looksTurkish(s) { return /[çğışöüÇĞİŞÖÜ]/.test(s) || /\b(ve|bir|bu|ne|nasıl|merhaba|teşekkür|için|ile|değil|evet|hayır|ben|sen|var|yok|güzel|nerede|kaç)\b/i.test(s); }

// password
function genPass(n) {
  n = Math.max(6, Math.min(64, n || 16));
  const sets = ['ABCDEFGHJKLMNPQRSTUVWXYZ', 'abcdefghijkmnopqrstuvwxyz', '23456789', '!@#$%&*?-_=+'];
  const all = sets.join(''); const r = new Uint32Array(n + 4); crypto.getRandomValues(r);
  const out = sets.map((s, i) => s[r[i] % s.length]);
  for (let i = 4; out.length < n; i++) out.push(all[r[i] % all.length]);
  for (let i = out.length - 1; i > 0; i--) { const j = r[i % r.length] % (i + 1);[out[i], out[j]] = [out[j], out[i]]; }
  return out.join('');
}
const passCache = {};

// colors
function parseColor(q) {
  let m = q.trim().match(/^#([0-9a-f]{3}|[0-9a-f]{6}|[0-9a-f]{8})$/i);
  let r, g, b, a = 1;
  if (m) {
    let h = m[1]; if (h.length === 3) h = h.split('').map(c => c + c).join('');
    r = parseInt(h.slice(0, 2), 16); g = parseInt(h.slice(2, 4), 16); b = parseInt(h.slice(4, 6), 16); if (h.length === 8) a = parseInt(h.slice(6, 8), 16) / 255;
  } else {
    m = q.trim().match(/^rgba?\(\s*(\d+)\s*[, ]\s*(\d+)\s*[, ]\s*(\d+)\s*(?:[,/]\s*([\d.]+))?\s*\)$/i);
    if (!m) return null; r = +m[1]; g = +m[2]; b = +m[3]; if (m[4]) a = +m[4];
    if (r > 255 || g > 255 || b > 255) return null;
  }
  const hex = '#' + [r, g, b].map(x => x.toString(16).padStart(2, '0')).join('').toUpperCase();
  const rr = r / 255, gg = g / 255, bb = b / 255, mx = Math.max(rr, gg, bb), mn = Math.min(rr, gg, bb); let hh = 0, ss = 0; const ll = (mx + mn) / 2;
  if (mx !== mn) { const d = mx - mn; ss = ll > .5 ? d / (2 - mx - mn) : d / (mx + mn); hh = mx === rr ? (gg - bb) / d + (gg < bb ? 6 : 0) : mx === gg ? (bb - rr) / d + 2 : (rr - gg) / d + 4; hh *= 60; }
  return { hex: hex, rgb: 'rgb(' + r + ', ' + g + ', ' + b + ')', hsl: 'hsl(' + Math.round(hh) + ', ' + Math.round(ss * 100) + '%, ' + Math.round(ll * 100) + '%)', css: 'rgba(' + r + ',' + g + ',' + b + ',' + a + ')' };
}

// clocks
const CITIES = { istanbul: 'Europe/Istanbul', londra: 'Europe/London', london: 'Europe/London', berlin: 'Europe/Berlin', paris: 'Europe/Paris', amsterdam: 'Europe/Amsterdam', moskova: 'Europe/Moscow', dubai: 'Asia/Dubai', tokyo: 'Asia/Tokyo', pekin: 'Asia/Shanghai', seul: 'Asia/Seoul', 'new york': 'America/New_York', newyork: 'America/New_York', 'los angeles': 'America/Los_Angeles', chicago: 'America/Chicago', toronto: 'America/Toronto', sidney: 'Australia/Sydney', sydney: 'Australia/Sydney', bakü: 'Asia/Baku', baku: 'Asia/Baku', riyad: 'Asia/Riyadh', delhi: 'Asia/Kolkata', utc: 'UTC' };

// weather (Open-Meteo, Windy widget konumu)
const WMO = { 0: 'Açık', 1: 'Az bulutlu', 2: 'Parçalı bulutlu', 3: 'Kapalı', 45: 'Sisli', 48: 'Kırağılı sis', 51: 'Hafif çisenti', 53: 'Çisenti', 55: 'Yoğun çisenti', 61: 'Hafif yağmur', 63: 'Yağmurlu', 65: 'Şiddetli yağmur', 66: 'Dondurucu yağmur', 67: 'Dondurucu yağmur', 71: 'Hafif kar', 73: 'Karlı', 75: 'Yoğun kar', 77: 'Kar taneleri', 80: 'Sağanak', 81: 'Sağanak', 82: 'Şiddetli sağanak', 85: 'Kar sağanağı', 86: 'Kar sağanağı', 95: 'Gök gürültülü fırtına', 96: 'Dolu ile fırtına', 99: 'Dolu ile fırtına' };
function dirName(d) { return ['K', 'KD', 'D', 'GD', 'G', 'GB', 'B', 'KB'][Math.round(((d % 360) + 360) % 360 / 45) % 8]; }
async function fetchWeather() {
  const out = {};
  try {
    const r = await fetch('https://api.open-meteo.com/v1/forecast?latitude=' + LAT + '&longitude=' + LON + '&current=temperature_2m,apparent_temperature,weather_code,wind_speed_10m,wind_direction_10m,wind_gusts_10m,relative_humidity_2m&daily=temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=1&wind_speed_unit=kmh');
    const j = await r.json(); out.cur = j.current; out.day = j.daily;
  } catch (e) { out.err = String(e); }
  try { const st = await rpc('weather', {}, 4000); if (st) { const m = st.match(/sun=(\S+)/), mo = st.match(/moon=(.+?)\s+\w+=/); out.sun = m && m[1]; out.moon = mo && mo[1]; } } catch (e) { }
  return out;
}

// timers
function parseTimer(q) {
  let m = q.trim().match(/^(\d+(?:[.,]\d+)?)\s*(dk|dakika|d|m|min|sn|saniye|s|sa|saat|h)\b\s*(.*)$/i);
  if (m) {
    const n = parseFloat(m[1].replace(',', '.')), u = m[2].toLowerCase();
    const sec = /^(sn|saniye|s)$/.test(u) ? n : /^(sa|saat|h)$/.test(u) ? n * 3600 : n * 60;
    if (sec < 1 || sec > 86400 * 2) return null;
    const lbl = m[3].trim();
    return { end: Date.now() + sec * 1000, label: lbl, desc: (u.startsWith('s') && !/^sa/.test(u) ? fmtNum(n) + ' saniye' : /^(sa|saat|h)$/.test(u) ? fmtNum(n) + ' saat' : fmtNum(n) + ' dakika') };
  }
  m = q.trim().match(/^(?:hatırlat|hatirlat|alarm)\s+(\d{1,2})[:.](\d{2})\s*(.*)$/i);
  if (m) {
    const d = new Date(); d.setHours(+m[1], +m[2], 0, 0); if (d.getTime() <= Date.now()) d.setDate(d.getDate() + 1);
    return { end: d.getTime(), label: m[3].trim(), desc: 'Saat ' + m[1].padStart(2, '0') + ':' + m[2], at: true };
  }
  return null;
}
function addTimer(t) {
  S.timers.push({ id: uid(), end: t.end, label: t.label || (t.at ? 'Hatırlatma' : 'Zamanlayıcı'), ring: false });
  save('timers'); toast((t.at ? 'Hatırlatma kuruldu: ' : 'Zamanlayıcı kuruldu: ') + t.desc); renderPill();
}
function fmtLeft(ms) {
  const s = Math.max(0, Math.round(ms / 1000)); const h = Math.floor(s / 3600), m = Math.floor(s % 3600 / 60), x = s % 60;
  return h ? h + ':' + String(m).padStart(2, '0') + ':' + String(x).padStart(2, '0') : m + ':' + String(x).padStart(2, '0');
}
function tickTimers() {
  let ch = false;
  for (const t of S.timers) if (!t.ring && t.end <= Date.now()) { t.ring = true; ch = true; send({ t: 'ring' }); toast('Süre doldu: ' + t.label); }
  if (ch) save('timers');
  if (S.timers.length) renderPill();
}
function dismissTimers() { const n = S.timers.length; S.timers = S.timers.filter(t => !t.ring); if (S.timers.length !== n) { save('timers'); renderPill(); return true; } return false; }
// ---------------------------------------------------------------- search
const WEB = {
  g: { n: 'Google', u: 'https://www.google.com/search?q=', i: 'search', t: T.blue, logo: 'https://www.google.com' },
  yt: { n: 'YouTube', u: 'https://www.youtube.com/results?search_query=', i: 'yt', t: T.red, logo: 'https://www.youtube.com' },
  wiki: { n: 'Vikipedi', u: 'https://tr.wikipedia.org/w/index.php?search=', i: 'book', t: T.gray, logo: 'https://tr.wikipedia.org' },
  harita: { n: 'Google Haritalar', u: 'https://www.google.com/maps/search/', i: 'map', t: T.green, logo: 'https://maps.google.com' },
  play: { n: 'Play Store', u: 'https://play.google.com/store/search?c=apps&q=', i: 'play', t: T.teal, logo: 'https://play.google.com' },
  gh: { n: 'GitHub', u: 'https://github.com/search?q=', i: 'gh', t: T.gray, logo: 'https://github.com' },
  ceviri: { n: 'Google Çeviri', u: 'https://translate.google.com/?sl=auto&tl=tr&text=', i: 'translate', t: T.blue, logo: 'https://translate.google.com' }
};
function webItem(key, w, text) {
  const it = simpleItem('w:' + key + ':' + text, w.i, w.t, w.n + "'da ara: " + text, 'Web' + ' · tarayıcıda açılır', () => { launch(w.u + encodeURIComponent(text)); }, { right: 'Aç ↵' });
  const lg = logoFor(w.logo || w.u);
  if (lg) it.html = it.html.replace(tintIco(w.i, w.t, true), logoIco(lg, w.i, w.t, true, logoLetter(w.u || w.logo || '')));
  return it;
}
function group(title, items, note) { return { title: title, items: items, note: note }; }

function searchModel(raw) {
  const q = raw.trim(), nq = norm(q), groups = [];
  let answer = null;
  const top = [];
  const lc = trLower(q);
  let m;

  // web prefixes
  m = q.match(/^(\?|g\s)\s*(.*)$/i);
  if (m) {
    const t = m[2].trim();
    return { answer: null, groups: [group('Web', t ? [webItem('g', WEB.g, t)] : [simpleItem('hint:g', 'search', T.blue, 'Google\'da aramak için yazmaya devam et', '? veya g ile başla', () => { })])] };
  }
  m = q.match(/^(yt|wiki|harita|play|gh)\s+(.+)$/i);
  if (m) groups.push(group('Web', [webItem(m[1].toLowerCase(), WEB[m[1].toLowerCase()], m[2].trim())]));
  if (/^play$/i.test(q)) top.push(simpleItem('w:pc', 'play', T.teal, 'Play Console', 'play.google.com/console', () => launch('https://play.google.com/console'), { right: 'Aç ↵' }));

  // shortcut aliases (exact)
  for (const s of S.shortcuts || []) if (norm(s.k) === nq) top.push(shortcutItem(s, q, true));

  // command mode
  if (q[0] === '>') {
    const t = q.slice(1).trim();
    const l = CMDS.map(c => ({ c: c, s: t ? Math.max(score(c.n, t), score(c.k, t) - 4) : 1 })).filter(x => x.s > 0).sort((a, b) => b.s - a.s).map(x => cmdItem(x.c, t));
    if (t) l.push(simpleItem('run:' + t, 'terminal', T.gray, 'Komut İstemi\'nde çalıştır: ' + t, 'cmd /k · pencere açık kalır', () => launch(t, 'cmdwin'), { right: 'Çalıştır ↵' }));
    return { answer: null, groups: [group('Komutlar', l)] };
  }

  // content search
  m = q.match(/^(?:\*|içerik\s+|icerik\s+)(.+)$/i);
  if (m) return { answer: null, groups: contentGroups(m[1].trim()), content: true };

  // ---- answers
  const cv = convert(q);
  if (cv) {
    if (cv.cur) {
      const r = getA('fx:' + cv.from, () => rpc('fx', { base: cv.from }), 0);
      if (r === undefined) answer = answerItem('ans', '<span class="spin"></span>Kur alınıyor…', cv.from + ' → ' + cv.to, () => { });
      else if (r && r.rates && r.rates[cv.to]) {
        const v = cv.v * r.rates[cv.to];
        answer = answerItem('ans', esc(fmtNum(v, 2)) + ' ' + cv.to, fmtNum(cv.v) + ' ' + cv.from + ' · 1 ' + cv.from + ' = ' + fmtNum(r.rates[cv.to], 4) + ' ' + cv.to + ' · open.er-api.com · ↵ kopyala', () => copyText(v.toFixed(2)));
      } else answer = answerItem('ans', 'Kur alınamadı', 'İnternet bağlantısını kontrol et', () => { });
    } else answer = answerItem('ans', esc(fmtNum(cv.r, 4)) + ' ' + esc(cv.tu), fmtNum(cv.v) + ' ' + esc(cv.fu) + ' · ↵ kopyala', () => copyText(String(+cv.r.toFixed(6))));
  }
  if (!answer) {
    const c = calc(q);
    if (c != null) answer = answerItem('ans', esc(fmtNum(c, 10)), esc(q.replace(/^=/, '')) + ' = · ↵ kopyala', () => copyText(String(c)), tintIco('calc', T.blue));
  }
  m = q.match(/^(?:çevir|cevir|translate|tr)\s+(?:([a-z]{2})\s+)?(.+)$/i);
  if (!answer && m && (m[1] == null || LANGS[m[1].toLowerCase()])) {
    const text = m[2].trim(); let to = m[1] ? m[1].toLowerCase() : null; const from = looksTurkish(text) ? 'tr' : 'en';
    if (!to) to = from === 'tr' ? 'en' : 'tr';
    const src = from === to ? (to === 'tr' ? 'en' : 'tr') : from, pair = src + '|' + to;
    const r = getA('tr:' + pair + ':' + text, () => rpc('translate', { text: text, pair: pair }), 350);
    if (r === undefined) answer = answerItem('ans', '<span class="spin"></span>Çevriliyor…', LANGS[src] + ' → ' + LANGS[to], () => { }, tintIco('translate', T.blue));
    else if (r && r.text) answer = answerItem('ans', esc(r.text), LANGS[src] + ' → ' + LANGS[to] + ' · ' + (r.src || 'çeviri') + ' · ↵ kopyala', () => copyText(r.text), tintIco('translate', T.blue));
    else answer = answerItem('ans', 'Çeviri alınamadı', esc((r && r.err) || 'bağlantı yok'), () => { });
    groups.push(group('Web', [webItem('ceviri', WEB.ceviri, text)]));
  }
  const col = parseColor(q);
  if (col) answer = answerItem('ans', esc(col.hex), esc(col.rgb) + ' · ' + esc(col.hsl) + ' · ↵ HEX kopyala', () => copyText(col.hex), '<div class="sw" style="background:' + col.css + '"></div>');
  m = q.match(/^(?:şifre|sifre|parola|password)(?:\s+(\d+))?$/i);
  if (m) {
    const n = m[1] ? +m[1] : 16; const k = q; if (!passCache[k]) passCache[k] = genPass(n);
    answer = answerItem('ans', '<span style="font-family:Cascadia Mono,Consolas,monospace;font-size:21px">' + esc(passCache[k]) + '</span>', passCache[k].length + ' karakter · güçlü · ↵ kopyala · tekrar yazınca yenisi', () => { copyText(passCache[k], 'Şifre kopyalandı'); delete passCache[k]; }, tintIco('key', T.amber));
  }
  m = q.match(/^(büyük|buyuk|küçük|kucuk|başlık|baslik)\s+(.+)$/i);
  if (m) {
    const k = norm(m[1]), r = k === 'buyuk' ? trUpper(m[2]) : k === 'kucuk' ? trLower(m[2]) : trTitle(m[2]);
    answer = answerItem('ans', esc(r), (k === 'buyuk' ? 'BÜYÜK HARF' : k === 'kucuk' ? 'küçük harf' : 'Başlık Biçimi') + ' · ↵ kopyala', () => copyText(r), tintIco('text', T.gray));
  }
  m = lc.match(/^(saat|tarih|bugün|bugun)(?:\s+(.+))?$/);
  if (m && (!m[2] || CITIES[norm(m[2])])) {
    const now = new Date(), tz = m[2] ? CITIES[norm(m[2])] : undefined;
    const t = now.toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit', timeZone: tz });
    const d = now.toLocaleDateString('tr-TR', { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric', timeZone: tz });
    const start = new Date(now.getFullYear(), 0, 1), wk = Math.ceil(((now - start) / 864e5 + start.getDay() + 1) / 7);
    answer = m[1] === 'saat'
      ? answerItem('ans', esc(t) + (tz ? ' <span style="font-size:14px;color:var(--mut)">' + esc(trTitle(m[2])) + '</span>' : ''), esc(d) + ' · ↵ kopyala', () => copyText(t), tintIco('clock', T.blue))
      : answerItem('ans', esc(d), 'Yılın ' + wk + '. haftası · ↵ kopyala', () => copyText(d), tintIco('clock', T.blue));
  }
  if (/^(hava|hava durumu|weather)$/.test(lc)) {
    const w = getA('wx:' + Math.floor(Date.now() / 600000), fetchWeather, 0);
    if (w === undefined) answer = answerItem('ans', '<span class="spin"></span>Hava durumu alınıyor…', esc(LOC_NAME), () => { }, tintIco('cloud', T.blue));
    else if (w && w.cur) {
      const c = w.cur, d = w.day;
      answer = answerItem('ans', Math.round(c.temperature_2m) + '° · ' + esc(WMO[c.weather_code] || ''),
        'Rüzgar ' + Math.round(c.wind_speed_10m) + ' km/sa ' + dirName(c.wind_direction_10m) + ' (hamle ' + Math.round(c.wind_gusts_10m) + ') · nem %' + c.relative_humidity_2m +
        (d ? ' · en yüksek ' + Math.round(d.temperature_2m_max[0]) + '° / en düşük ' + Math.round(d.temperature_2m_min[0]) + '°' : '') + (w.sun ? ' · güneş ' + esc(w.sun.replace('-', '–')) : '') + (w.moon ? ' · ay: ' + esc(w.moon) : '') + ' · ↵ Windy',
        () => launch('https://www.windy.com/' + LAT + '/' + LON + '?' + LAT + ',' + LON + ',10'), tintIco(c.weather_code <= 1 ? 'sun' : 'cloud', T.blue));
    } else answer = answerItem('ans', 'Hava durumu alınamadı', 'Bağlantı yok', () => { });
  }
  const tm = parseTimer(q);
  if (tm) top.push(simpleItem('timer', tm.at ? 'bell' : 'timer', T.amber, (tm.at ? 'Hatırlatma kur: ' : 'Zamanlayıcı kur: ') + tm.desc + (tm.label ? ' — ' + tm.label : ''), 'Süre dolunca bar açılır ve ses çalar', () => { addTimer(tm); clearQuery(); }, { right: 'Kur ↵' }));

  // notes quick add
  m = q.match(/^(not|yap|todo)\s+(.+)$/i);
  if (m) {
    const todo = !/^not$/i.test(m[1]);
    top.push(simpleItem('addnote', todo ? 'check' : 'note', T.amber, (todo ? 'Yapılacak ekle: ' : 'Not ekle: ') + m[2], 'Notlar ve yapılacaklar', () => { addNote(m[2], todo); clearQuery(); }, { right: 'Ekle ↵' }));
  }
  // process kill
  m = q.match(/^(?:kill|sonlandır|sonlandir)\s+(.+)$/i);
  if (m) {
    const name = m[1].trim().replace(/\.exe$/i, '');
    const r = getA('fp:' + name, () => rpc('cmd', { name: 'findproc', arg: name }), 150);
    const l = [];
    if (r === undefined) l.push(simpleItem('fp', 'cpu', T.gray, 'İşlemler aranıyor…', '', () => { }));
    else if (r && r.list && r.list.length) r.list.forEach(p => l.push(procItem(p)));
    else l.push(simpleItem('fp0', 'cpu', T.gray, 'Çalışan "' + name + '" işlemi yok', '', () => { }));
    groups.push(group('İşlemi sonlandır', l));
  }
  m = lc.match(/^ping(?:\s+(\S+))?$/);
  if (m) top.push(simpleItem('ping', 'gauge', T.teal, 'Ping: ' + (m[1] || '8.8.8.8'), '4 paket gönderilir', () => enterTool('ping', m[1] || ''), { right: 'Başlat ↵' }));

  // emoji quick
  let emo = null;
  if (q[0] === ':' && q.length > 1) emo = emojiFind(q.slice(1), 20);
  else if (q.length >= 4 && !answer) { const e = emojiFind(q, 10); if (e.length && e.length <= 10) emo = e; }

  // ---- apps
  const apps = [];
  if (q.length >= 1) {
    for (const a of S.apps) {
      if (a.hidden && q.length < 4) continue;
      let s = score(a.name, q, a.cat);
      if (s <= 0) continue;
      s += usageBoost('a:' + a.id, a) * (s >= 58 ? 1 : .3) - (a.hidden ? 30 : 0);
      apps.push({ a: a, s: s });
    }
    apps.sort((x, y) => y.s - x.s);
  }
  const appItems = apps.slice(0, 6).map(x => appItem(x.a, q));
  // ---- commands
  const cmds = q.length >= 2 ? CMDS.map(c => ({ c: c, s: Math.max(score(c.n, q), score(c.k, q) - 8) })).filter(x => x.s >= 44).sort((a, b) => b.s - a.s).slice(0, 4).map(x => cmdItem(x.c, q)) : [];
  // ---- shortcuts (fuzzy)
  const scs = (S.shortcuts || []).filter(s => norm(s.k) !== nq && (score(s.n, q) >= 58 || norm(s.k).startsWith(nq))).slice(0, 3).map(s => shortcutItem(s, q));
  // ---- profiles
  const prs = (S.profiles || []).filter(p => score(p.n, q) >= 58).slice(0, 2).map(p => profileItem(p, q));
  // ---- projects
  const pjs = (S.projects || []).map(p => ({ p: p, s: score(p.name, q) })).filter(x => x.s >= 58).sort((a, b) => b.s - a.s).slice(0, 3).map(x => projectItem(x.p, q));
  // ---- notes
  const nts = q.length >= 3 ? S.notes.filter(n => norm(n.t).indexOf(nq) >= 0).slice(0, 3).map(n => noteItem(n, q)) : [];
  // ---- files (async)
  let fileItems = [], dirItems = [], filesPending = false, engine = '';
  if (q.length >= 2 && !/^[=#:]/.test(q) && !answer && !tm && !/^ping\b/.test(lc)) {
    const r = getA('f:' + q, () => rpc('files', { q: q }), 35);
    if (r === undefined) filesPending = true;
    else if (r && r.items) {
      engine = r.engine;
      r.items.filter(notGone).forEach(f => { if (f.dir) { if (dirItems.length < 5) dirItems.push(fileItem(f, q)); } else if (fileItems.length < 7) fileItems.push(fileItem(f, q)); });
    }
  }

  // ---- assemble (best group first)
  const topApp = apps.length && apps[0].s >= 78;
  if (top.length) groups.unshift(group('', top));
  if (appItems.length && topApp) groups.push(group('Uygulamalar', appItems));
  if (cmds.length) groups.push(group('Komutlar', cmds));
  if (appItems.length && !topApp) groups.push(group('Uygulamalar', appItems));
  if (scs.length) groups.push(group('Kısayollar', scs));
  if (prs.length) groups.push(group('Profiller', prs));
  if (pjs.length) groups.push(group('Projeler', pjs));
  if (fileItems.length) groups.push(group('Dosyalar', fileItems, engine === 'Everything' ? 'Everything' : ''));
  if (dirItems.length) groups.push(group('Klasörler', dirItems));
  if (filesPending) groups.push(group('Dosyalar', [], 'aranıyor'));
  if (nts.length) groups.push(group('Notlar', nts));
  if (emo && emo.length) groups.push({ title: 'Emoji', emoji: emo });
  const web = [];
  if (isUrl(q)) web.push(simpleItem('url', 'globe', T.blue, 'Siteyi aç: ' + q.replace(/^https?:\/\//, ''), webUrl(q), () => launch(webUrl(q)), { right: 'Aç ↵' }));
  if (!/^(yt|wiki|harita|play|gh)\s/i.test(q)) web.push(webItem('g', WEB.g, q));
  if (q.length >= 3) web.push(simpleItem('ct:' + q, 'search', T.gray, 'Dosya içeriklerinde ara: "' + q + '"', 'Windows Arama dizini', () => setQuery('* ' + q)));
  groups.push(group('Web ve daha fazlası', web));
  return { answer: answer, groups: groups };
}

function contentGroups(t) {
  if (t.length < 2) return [group('Dosya içeriği', [simpleItem('ct0', 'search', T.gray, 'En az 2 harf yaz', 'Örnek: * fatura', () => { })])];
  const r = getA('ct:' + t, () => rpc('content', { q: t }, 20000), 300);
  if (r === undefined) return [group('Dosya içeriği', [], 'aranıyor')];
  if (!r || !r.items || !r.items.length) return [group('Dosya içeriği', [simpleItem('ct-', 'search', T.gray, 'İçerikte "' + t + '" geçen dosya bulunamadı', r && r.err ? 'Windows Arama hatası: ' + r.err : 'Sadece Windows Arama dizinindeki klasörler taranır', () => { })])];
  const vis = (r.items || []).filter(notGone); return [group('Dosya içeriği · ' + vis.length + ' sonuç', vis.map(f => fileItem(f, '')))];
}
function emojiFind(q, max) {
  const nq = norm(q).trim(); if (!nq) return EMOJI.slice(0, max);
  const out = [];
  for (const e of EMOJI) { const k = norm(e.k); if (k.split(' ').some(w => w.startsWith(nq)) || (nq.length > 3 && k.indexOf(nq) >= 0)) { out.push(e); if (out.length >= max) break; } }
  return out;
}
function shortcutItem(s, q, exact) {
  const isWeb = /^https?:/i.test(s.t), isDir = /^[a-z]:\\/i.test(s.t) && !/\.[a-z0-9]{2,5}$/i.test(s.t);
  return {
    key: 's:' + s.k, act: m => { bumpUsage('s:' + s.k); if (m === 'folder' && !isWeb) reveal(s.t); else launch(s.t); },
    ctx: [{ n: 'Aç', i: 'play', f: () => launch(s.t) }, { n: 'Düzenle', i: 'edit', f: () => editShortcut(s) }, { n: 'Hedefi kopyala', i: 'copy', f: () => copyText(s.t) }, { n: 'Sil', i: 'trash', f: () => delShortcut(s) }],
    html: '<div class="row">' + (isWeb ? logoIco(logoFor(s.t), 'globe', T.blue, true, logoLetter(s.t)) : tintIco(isDir ? 'folder' : 'shortcut', isDir ? T.amber : T.indigo, true)) +
      '<div class="rt"><div class="n">' + hilite(s.n, q) + '</div><div class="p">' + esc(isWeb ? s.t.replace(/^https?:\/\//, '') : shortPath(s.t)) + '</div></div>' +
      '<span class="alias">' + esc(s.k) + '</span>' + (exact ? '<span class="tag">Kısayol</span>' : '') + '</div>'
  };
}
function profileItem(p, q) {
  return {
    key: 'pr:' + p.id, act: () => runProfile(p),
    ctx: [{ n: 'Başlat', i: 'rocket', f: () => runProfile(p) }, { n: 'Düzenle', i: 'edit', f: () => editProfile(p) }, { n: 'Sil', i: 'trash', f: () => delProfile(p) }],
    html: row({ ico: tintIco(p.ic && IC.has(p.ic) ? p.ic : 'rocket', T.violet, true), name: p.n, q: q, sub: String(p.steps || '').split(/[;\n]/).map(s => s.trim()).filter(Boolean).join('  →  '), right: 'Başlat ↵' })
  };
}
function projectItem(p, q) {
  const f = { path: p.path, name: p.name, dir: true, parent: '' };
  return {
    key: 'pj:' + p.path, act: m => { bumpUsage('pj:' + p.path); if (m === 'folder') launch(p.path); else launch(p.path, 'cursor'); }, prev: f,
    pin: { p: p.path, n: p.name, dir: true },
    ctx: [{ n: "Cursor'da aç", i: 'code', k: '↵', f: () => launch(p.path, 'cursor') }, { n: 'Klasörü aç', i: 'folderOpen', k: 'Ctrl+↵', f: () => launch(p.path) },
    { n: "Son build'i göster", i: 'build', f: () => lastBuild(p, false) }, { n: "Son build'i çalıştır", i: 'play', f: () => lastBuild(p, true) },
    { n: 'Burada terminal aç', i: 'terminal', f: () => launch('cd /d "' + p.path + '"', 'cmdwin') }, { n: 'Yolu kopyala', i: 'copy', f: () => copyText(p.path) }, { sep: 1 },
    isPinned('p:' + p.path) ? { n: 'Sabitlemeyi kaldır', i: 'unpin', f: () => togglePin({ p: p.path, n: p.name, dir: true }) } : { n: 'Sabitle', i: 'pin', f: () => togglePin({ p: p.path, n: p.name, dir: true }) }],
    html: row({ ico: tintIco('project', T.teal, true), name: p.name, q: q, sub: p.kind + ' · ' + shortPath(p.path), tag: p.kind !== 'Klasör' ? p.kind : '', right: ago(p.mt), rightAlways: true })
  };
}
async function lastBuild(p, run) {
  toast('Son build aranıyor…');
  const r = await rpc('lastbuild', { path: p.path }, 15000);
  if (!r || !r.path) { toast('Bu projede build bulunamadı (Build, Builds, Binaries, Export, dist…)'); return; }
  if (run && /\.exe$/i.test(r.path)) launch(r.path); else reveal(r.path);
}
function procItem(p) {
  const conf = S.confirm && S.confirm.id === 'k:' + p.name && Date.now() - S.confirm.t < 4000;
  return simpleItem('k:' + p.name, 'cpu', p.prot ? T.gray : T.violet, p.name + (p.n > 1 ? '  ×' + p.n : ''), fmtNum(p.mb) + ' MB RAM' + (p.prot ? ' · sistem işlemi, korunuyor' : ''),
    () => {
      if (p.prot) { toast('Bu işlem korunuyor'); return; }
      confirmRun('k:' + p.name, p.name + ' kapatılsın', async () => {
        const k = await rpc('kill', { name: p.name });
        toast(k && k.err ? k.err : (k ? k.killed + ' işlem kapatıldı' + (k.failed ? ', ' + k.failed + ' kapatılamadı' : '') : 'Kapatılamadı'));
        dropA('fp:'); dropA('procs'); render(true);
      });
    }, { tag: conf ? 'Onay' : (p.prot ? 'Korumalı' : null), tagCls: conf ? 'warn' : '', right: p.prot ? '' : 'Sonlandır ↵' });
}
// ---------------------------------------------------------------- modes
const MODES = {
  shortcuts: { label: 'Kısayollar', ic: 'shortcut', ph: 'Kısayollarda ara…' },
  profiles: { label: 'Profiller', ic: 'rocket', ph: 'Profillerde ara…' },
  notes: { label: 'Notlar', ic: 'note', ph: 'Yaz ve ↵ ile not ekle…' },
  projects: { label: 'Projeler', ic: 'project', ph: 'Projelerde ara…' },
  settings: { label: 'Ayarlar', ic: 'gear', ph: '' },
  recent: { label: 'Son dosyalar', ic: 'history', ph: 'Son dosyalarda ara…' },
  unused: { label: 'Kullanılmayanlar', ic: 'broom', ph: 'Ara…' },
  procs: { label: 'İşlemler', ic: 'cpu', ph: 'İşlem ara…' },
  folder: { label: '', ic: 'folder', ph: 'Bu klasörde ara…' },
  emoji: { label: 'Emoji', ic: 'smile', ph: 'Emoji ara (kalp, ateş, gülme…)' },
  drop: { label: '', ic: 'drop', ph: 'Hedef klasör ara…' },
  help: { label: 'Yardım', ic: 'help', ph: '' },
  tool: { label: '', ic: 'terminal', ph: '' }
};
function setMode(id, data) {
  S.userNav = false; S.mode = { id: id, data: data || null }; S.qb = { v: '', c: 0, all: false }; S.sel = 0; S.selKey = null; S.ctx = null;
  if (id === 'recent') loadRecent(true);
  if (id === 'projects') loadProjects(true);
  if (id === 'procs') dropA('procs');
  if (id === 'unused') dropA('unused');
  render();
}
function exitMode() { if (S.mode && S.mode.id === 'drop') S.drop = null; S.mode = null; S.qb = { v: '', c: 0, all: false }; S.sel = 0; S.selKey = null; render(); }
function setQuery(v) { S.mode = null; S.qb = { v: v, c: v.length, all: false }; S.sel = 0; S.selKey = null; render(); }
function clearQuery() { S.qb = { v: '', c: 0, all: false }; S.sel = 0; S.selKey = null; render(); }
function enterTool(name, arg) { S.mode = { id: 'tool', data: { name: name, arg: arg || '', key: 'tool:' + name + ':' + (arg || '') + ':' + Date.now() } }; S.qb = { v: '', c: 0, all: false }; S.sel = 0; render(); }

async function loadRecent(force) {
  if (!force && S.recent && Date.now() - S.recentAt < 60000) return;
  S.recentAt = Date.now(); const r = await rpc('recent', {}, 20000); if (Array.isArray(r)) { S.recent = r; if (S.open) render(true); }
}
async function loadProjects(force) {
  if (!force && S.projects && Date.now() - S.projAt < 300000) return;
  S.projAt = Date.now(); const r = await rpc('projects', { roots: S.projCfg.roots || [] }, 20000); if (Array.isArray(r)) { S.projects = r; if (S.open) render(true); }
}
function addNote(t, todo) { S.notes.unshift({ id: uid(), t: t, todo: !!todo, done: false, at: Date.now() }); save('notes'); toast(todo ? 'Yapılacak eklendi' : 'Not eklendi'); }
function noteItem(n, q) {
  return {
    key: 'n:' + n.id, act: () => { if (n.todo) { n.done = !n.done; save('notes'); render(true); } else copyText(n.t, 'Not kopyalandı'); },
    del: () => confirmRun('dn:' + n.id, 'Not silinsin', () => { S.notes = S.notes.filter(x => x !== n); save('notes'); render(true); }),
    ctx: [{ n: n.todo ? (n.done ? 'Yapılmadı olarak işaretle' : 'Tamamlandı olarak işaretle') : 'Kopyala', i: n.todo ? 'check' : 'copy', f: () => { if (n.todo) { n.done = !n.done; save('notes'); render(true); } else copyText(n.t); } },
    { n: 'Düzenle', i: 'edit', f: () => openForm({ title: 'Notu düzenle', fields: [{ k: 't', l: 'Not', v: n.t }], ok: v => { n.t = v.t || n.t; save('notes'); } }) },
    { n: 'Metni kopyala', i: 'copy', f: () => copyText(n.t) }, { n: 'Sil', i: 'trash', k: 'Del', f: () => { S.notes = S.notes.filter(x => x !== n); save('notes'); render(true); } }],
    html: '<div class="row' + (n.done ? ' done' : '') + '">' + tintIco(n.todo ? (n.done ? 'check' : 'box') : 'note', n.todo ? (n.done ? T.green : T.amber) : T.amber, true) +
      '<div class="rt"><div class="n">' + hilite(n.t, q) + '</div><div class="p">' + (n.todo ? (n.done ? 'Tamamlandı' : 'Yapılacak') : 'Not') + ' · ' + ago(n.at) + '</div></div>' +
      (S.confirm && S.confirm.id === 'dn:' + n.id ? '<span class="tag warn">Silmek için tekrar Del</span>' : '<span class="ra">' + (n.todo ? 'İşaretle ↵' : 'Kopyala ↵') + '</span>') + '</div>'
  };
}
function openForm(f) { f.f = 0; f.bufs = f.fields.map(x => ({ v: x.v || '', c: (x.v || '').length, all: false })); S.form = f; render(); }
function editShortcut(s) {
  openForm({
    title: s ? 'Kısayolu düzenle' : 'Yeni kısayol',
    fields: [{ k: 'k', l: 'Kısaltma', v: s ? s.k : '', ph: 'ör. yt' }, { k: 'n', l: 'Ad', v: s ? s.n : '', ph: 'ör. YouTube' }, { k: 't', l: 'Hedef (site, klasör, dosya veya program)', v: s ? s.t : '', ph: 'ör. https://youtube.com veya C:\\Oyunlar\\oyun.exe' }],
    hint: 'Kısaltmayı yazıp ↵ basınca hedef açılır.',
    ok: v => {
      if (!v.k || !v.t) { toast('Kısaltma ve hedef gerekli'); return false; }
      const t = v.t.trim(); const obj = { k: v.k.trim().toLowerCase(), n: (v.n || v.k).trim(), t: /^[a-z]:\\|^\\\\|^[a-z][a-z0-9+.-]*:/i.test(t) ? t : (isUrl(t) ? webUrl(t) : t) };
      if (s) Object.assign(s, obj); else S.shortcuts.push(obj); save('shortcuts'); toast('Kısayol kaydedildi');
    }
  });
}
function delShortcut(s) { S.shortcuts = S.shortcuts.filter(x => x !== s); save('shortcuts'); toast('Kısayol silindi'); render(true); }
function editProfile(p) {
  openForm({
    title: p ? 'Profili düzenle' : 'Yeni başlatma profili',
    fields: [{ k: 'n', l: 'Profil adı', v: p ? p.n : '', ph: 'ör. Oyun modu' }, { k: 'steps', l: 'Adımlar (; ile ayır)', v: p ? p.steps : '', ph: 'ör. Discord; Steam; https://twitch.tv; >komut' }],
    hint: 'Uygulama adı, site, dosya yolu veya > ile başlayan komut yazabilirsin. Sırayla açılır.',
    ok: v => {
      if (!v.n || !v.steps) { toast('Ad ve adımlar gerekli'); return false; }
      if (p) { p.n = v.n; p.steps = v.steps; } else S.profiles.push({ id: uid(), n: v.n, steps: v.steps, ic: 'rocket' }); save('profiles'); toast('Profil kaydedildi');
    }
  });
}
function delProfile(p) { S.profiles = S.profiles.filter(x => x !== p); save('profiles'); toast('Profil silindi'); render(true); }

const ACCENTS = { buz: ['#7fd0f5', '#3d97d6', '127,208,245', 'Buz mavisi'], mor: ['#a993ff', '#6b4ce0', '169,147,255', 'Mor'], yesil: ['#5fe0bf', '#1a8f78', '95,224,191', 'Yeşil'], pembe: ['#ff8fb3', '#c43a6a', '255,143,179', 'Pembe'], turuncu: ['#ffc27a', '#d08a2a', '255,194,122', 'Turuncu'], kirmizi: ['#ff8a80', '#d0453b', '255,138,128', 'Kırmızı'] };
const GLASS = { seffaf: [.80, .84, .88, 'Şeffaf'], normal: [.94, .96, .97, 'Normal'], koyu: [.985, .99, .995, 'Koyu'] };
const HOTKEYS = [{ l: 'Alt+Boşluk', m: 1, v: 0x20 }, { l: 'Ctrl+Boşluk', m: 2, v: 0x20 }, { l: 'Ctrl+Alt+Boşluk', m: 3, v: 0x20 }, { l: 'Alt+Q', m: 1, v: 0x51 }, { l: 'Ctrl+Shift+Boşluk', m: 6, v: 0x20 }];
function applyPrefs() {
  const a = ACCENTS[S.prefs.acc] || ACCENTS.buz, g = GLASS[S.prefs.glass] || GLASS.normal, r = document.documentElement.style;
  r.setProperty('--acc', a[0]); r.setProperty('--acc2', a[1]); r.setProperty('--accR', a[2]);
  r.setProperty('--g1', g[0]); r.setProperty('--g2', g[1]); r.setProperty('--g3', g[2]);
}

// mode bodies -> {groups, answer, grid}
function modeModel(mo, q) {
  const id = mo.id, nq = norm(q);
  const filt = (arr, f) => q ? arr.filter(x => norm(f(x)).indexOf(nq) >= 0) : arr;
  if (id === 'shortcuts') {
    const l = [simpleItem('newsc', 'plus', T.blue, 'Yeni kısayol ekle', 'Kısaltma → site, klasör, dosya veya program', () => editShortcut(null))];
    filt(S.shortcuts, s => s.k + ' ' + s.n + ' ' + s.t).forEach(s => { const it = shortcutItem(s, q); it.del = () => confirmRun('ds:' + s.k, 'Kısayol silinsin', () => delShortcut(s)); l.push(it); });
    return { groups: [group('Kısayollar · ' + S.shortcuts.length, l)], hints: [['↵', 'Aç'], ['Tab', 'Düzenle/Sil'], ['Del', 'Sil']] };
  }
  if (id === 'profiles') {
    const l = [simpleItem('newpr', 'plus', T.violet, 'Yeni profil oluştur', 'Birden çok uygulama/siteyi tek seferde aç', () => editProfile(null))];
    filt(S.profiles, p => p.n + ' ' + p.steps).forEach(p => { const it = profileItem(p, q); it.del = () => confirmRun('dp:' + p.id, 'Profil silinsin', () => delProfile(p)); l.push(it); });
    return { groups: [group('Başlatma profilleri', l)], hints: [['↵', 'Başlat'], ['Tab', 'Düzenle/Sil']], note: 'Fan/performans modu gibi donanım ayarları profillerle değiştirilemez.' };
  }
  if (id === 'notes') {
    const l = [];
    if (q) { l.push(simpleItem('addn', 'note', T.amber, 'Not ekle: ' + q, '', () => { addNote(q, false); clearQuery(); }, { right: '↵' })); l.push(simpleItem('addt', 'check', T.amber, 'Yapılacak ekle: ' + q, '', () => { addNote(q, true); clearQuery(); }, { right: 'Ctrl+↵' })); l[0].act = m => { addNote(q, m === 'folder'); clearQuery(); }; }
    const todos = filt(S.notes.filter(n => n.todo), n => n.t), notes = filt(S.notes.filter(n => !n.todo), n => n.t);
    const g = [group('', l)];
    g.push(group('Yapılacaklar · ' + todos.filter(n => !n.done).length + ' açık', todos.sort((a, b) => a.done - b.done).map(n => noteItem(n, q))));
    g.push(group('Notlar', notes.map(n => noteItem(n, q))));
    if (!S.notes.length && !q) g.push(group('', [simpleItem('nn', 'note', T.gray, 'Henüz not yok', 'Yazıp ↵ ile not, Ctrl+↵ ile yapılacak ekle · her yerden "not …" veya "yap …"', () => { })]));
    return { groups: g, hints: [['↵', q ? 'Not ekle' : 'İşaretle/Kopyala'], ['Ctrl+↵', 'Yapılacak ekle'], ['Del', 'Sil']] };
  }
  if (id === 'projects') {
    if (!S.projects) return { groups: [group('Projeler', [], 'aranıyor')] };
    const l = filt(S.projects, p => p.name + ' ' + p.kind).map(p => projectItem(p, q));
    l.push(simpleItem('addroot', 'plus', T.teal, 'Proje klasörü ekle', (S.projCfg.roots || []).length ? 'Ekli: ' + S.projCfg.roots.map(shortPath).join(', ') : 'Varsayılan: Projects, Belgeler\\projeler, Unity/Unreal Projects, source\\repos', () => openForm({
      title: 'Proje kök klasörü ekle', fields: [{ k: 'p', l: 'Klasör yolu', v: '', ph: 'ör. D:\\Projeler' }], hint: 'Bu klasörün alt klasörleri proje olarak listelenir.',
      ok: v => { if (!v.p) return false; S.projCfg.roots = (S.projCfg.roots || []).concat([v.p.trim()]); save('projects'); loadProjects(true); }
    })));
    return { groups: [group('Projeler · ' + S.projects.length, l.length > 1 ? l : [simpleItem('np', 'project', T.gray, 'Proje klasörü bulunamadı', 'Aşağıdan kök klasör ekleyebilirsin', () => { })].concat(l))], hints: [['↵', "Cursor'da aç"], ['Ctrl+↵', 'Klasör'], ['Tab', 'Son build…']] };
  }
  if (id === 'recent') {
    if (!S.recent) return { groups: [group('Son dosyalar', [], 'yükleniyor')] };
    const by = {}; filt(S.recent, f => f.name + ' ' + f.app).forEach(f => { (by[f.app] = by[f.app] || []).push(f); });
    const g = Object.keys(by).sort((a, b) => by[b][0].mt - by[a][0].mt).map(k => group(k, by[k].filter(notGone).slice(0, 8).map(f => fileItem(f, q))));
    return { groups: g.length ? g : [group('', [simpleItem('nr', 'history', T.gray, 'Son dosya yok', '', () => { })])] };
  }
  if (id === 'unused') {
    const r = getA('unused', () => rpc('cmd', { name: 'unused' }, 15000), 0);
    if (r === undefined) return { groups: [group('Kullanılmayan uygulamalar', [], 'hesaplanıyor')] };
    const l = filt((r && r.list) || [], a => a.name).sort((a, b) => (b.days < 0 ? 1e9 : b.days) - (a.days < 0 ? 1e9 : a.days)).map(a => ({
      key: 'u:' + a.id, act: () => send({ t: 'uninstall' }),
      ctx: [{ n: 'Aç', i: 'play', f: () => launch(a.launch) }, { n: 'Kaldır… (Windows Ayarları)', i: 'trash', f: () => send({ t: 'uninstall' }) }],
      html: row({ ico: appIco(a, true), name: a.name, q: q, sub: a.cat + ' · ' + (a.days < 0 ? 'hiç açılmamış (kayıt yok)' : a.days + ' gündür açılmadı'), right: 'Kaldır… ↵' })
    }));
    return { groups: [group('90+ gündür açılmayan · ' + l.length, l)], note: 'Windows yalnızca Başlat/Explorer üzerinden açılışları kaydeder; başka yoldan açtıkların burada yanlışlıkla görünebilir. Kaldırma Windows Ayarları\'nda yapılır.' };
  }
  if (id === 'procs') {
    const r = getA('procs', () => rpc('cmd', { name: 'procs' }), 0);
    if (r === undefined) return { groups: [group('İşlemler', [], 'yükleniyor')] };
    const l = filt((r && r.list) || [], p => p.name).map(procItem);
    return { groups: [group('En çok RAM kullananlar', l)], hints: [['↵ ↵', 'Sonlandır (iki kez)'], ['Esc', 'Geri']] };
  }
  if (id === 'folder') {
    const cat = mo.data; const games = cat === 'Oyunlar';
    let l = S.apps.filter(a => a.cat === cat && !a.hidden);
    if (q) l = l.filter(a => score(a.name, q) > 0);
    l.sort((a, b) => games ? ((b.last || 0) - (a.last || 0) || a.name.localeCompare(b.name, 'tr')) : (usageBoost('a:' + b.id, b) - usageBoost('a:' + a.id, a)) || a.name.localeCompare(b.name, 'tr'));
    return { tiles: l, games: games, title: cat + ' · ' + l.length };
  }
  if (id === 'emoji') return { emoji: emojiFind(q, 200), title: q ? 'Sonuçlar' : 'Emoji', hints: [['↵', 'Kopyala'], ['Ok tuşları', 'Gez']] };
  if (id === 'drop') {
    const files = S.drop || [];
    const dests = [];
    const add = (p, n, sub) => { if (p && !dests.some(d => d.p.toLowerCase() === p.toLowerCase())) dests.push({ p: p, n: n, sub: sub }); };
    add(S.cfg.desk, 'Masaüstü'); add(S.cfg.dl, 'İndirilenler'); add(S.cfg.docs, 'Belgeler'); add(S.cfg.pics, 'Resimler');
    (S.pins || []).filter(p => p.p && p.dir).forEach(p => add(p.p, p.n, 'Sabitlenmiş'));
    (S.recent || []).filter(f => f.dir).slice(0, 6).forEach(f => add(f.path, f.name, 'Son kullanılan'));
    let l = dests.filter(d => !q || norm(d.n + ' ' + d.p).indexOf(nq) >= 0);
    if (q.length >= 2) { const r = getA('f:' + q, () => rpc('files', { q: q }), 35); if (r && r.items) r.items.filter(f => f.dir).forEach(f => { if (!l.some(d => d.p === f.path)) l.push({ p: f.path, n: f.name, sub: 'Arama' }); }); }
    const items = l.map(d => ({
      key: 'd:' + d.p, act: m => { send({ t: 'fileop', op: m === 'folder' ? 'move' : 'copy', files: files, dest: d.p }); toast((m === 'folder' ? 'Taşınıyor → ' : 'Kopyalanıyor → ') + d.n); S.drop = null; S.mode = null; },
      html: row({ ico: tintIco('folder', T.amber, true), name: d.n, q: q, sub: (d.sub ? d.sub + ' · ' : '') + shortPath(d.p), right: '↵ Kopyala · Ctrl+↵ Taşı' })
    }));
    return { groups: [group('Nereye?', items)], dropFiles: files, hints: [['↵', 'Kopyala'], ['Ctrl+↵', 'Taşı'], ['Esc', 'Vazgeç']] };
  }
  if (id === 'help') {
    const H = [['>', 'Komutlar (ipconfig, kapat, kilitle…)'], ['? / g ', 'Google\'da ara'], ['yt / wiki / harita / play / gh ', 'Sitede ara'], ['çevir ', 'Çeviri (çevir hello · çevir de merhaba)'],
    ['= ', 'Hesap makinesi (=12*3,5 · 150*%18)'], ['10 km mil', 'Birim / kur çevirme (100 usd tl)'], ['25dk çay', 'Zamanlayıcı · hatırlat 18:30 ilaç'], ['not / yap ', 'Not veya yapılacak ekle'],
    ['kill ', 'İşlem kapat (kill chrome)'], ['işlemler', 'En çok RAM kullananlar'], ['ip / ping / wifi / hız testi', 'Ağ araçları'], [':', 'Emoji (:kalp)'], ['şifre 20', 'Güçlü şifre üret'],
    ['#7fd0f5', 'Renk kodu önizleme'], ['büyük / küçük / başlık ', 'Harf dönüştürme'], ['saat / tarih / hava', 'Küçük cevaplar (saat tokyo)'], ['ss', 'Ekran görüntüsü'],
    ['proje', 'Projeler (Cursor, son build)'], ['son', 'Son dosyalar (uygulamaya göre)'], ['* ', 'Dosya içeriğinde ara'], ['kullanılmayan', 'Kullanılmayan uygulamalar'], ['30 dk sonra kapat', 'Zamanlı kapatma']];
    const l = H.filter(h => !q || norm(h.join(' ')).indexOf(nq) >= 0).map(h => ({ key: 'h:' + h[0], act: () => { const v = h[0].replace(/ \/.*$/, ''); setQuery(/\s$/.test(h[0]) || v.length <= 2 ? v.replace(/\s*$/, ' ').replace(/^([>?:*=]) $/, '$1') : v); }, html: '<div class="row"><span class="alias" style="min-width:auto;padding:0 10px">' + esc(h[0].trim()) + '</span><div class="rt"><div class="n" style="font-weight:500">' + esc(h[1]) + '</div></div><span class="ra">Dene ↵</span></div>' }));
    const k = [['Alt+1…8', 'Sabitlenmiş uygulamayı aç'], ['Ctrl+↵', 'Dosya konumunu aç'], ['Ctrl+Shift+↵', 'Yönetici olarak çalıştır'], ['Tab / sağ tık', 'Menü'], ['Ctrl+P', 'Sabitle'], ['Ctrl+sürükle', 'Barı taşı'], ['Dosya sürükle', 'Kopyala / taşı']];
    return { groups: [group('Yazabileceklerin', l), group('Tuşlar', k.map(x => ({ key: 'hk:' + x[0], act: () => { }, html: '<div class="row"><span class="alias" style="min-width:auto;padding:0 10px">' + esc(x[0]) + '</span><div class="rt"><div class="n" style="font-weight:500">' + esc(x[1]) + '</div></div></div>' })))] };
  }
  if (id === 'tool') return toolModel(mo.data);
  if (id === 'settings') return settingsModel();
  return { groups: [] };
}

function toolModel(d) {
  const r = getA(d.key, () => d.name === 'ip' ? rpc('cmd', { name: 'ip' }, 15000) : rpc('cmd', { name: d.name, arg: d.arg }, 40000), 0);
  const titles = { ip: 'IP adresi', ping: 'Ping ' + (d.arg || '8.8.8.8'), wifi: 'Wi-Fi şifresi', speed: 'İnternet hız testi', ipconfig: 'ipconfig', ipconfigall: 'ipconfig /all', flushdns: 'DNS önbelleği' };
  MODES.tool.label = titles[d.name] || d.name;
  if (r === undefined) return { answer: answerItem('ans', '<span class="spin"></span>' + (d.name === 'speed' ? 'Ölçülüyor… (en fazla 20 sn)' : 'Çalışıyor…'), esc(titles[d.name] || ''), () => { }), groups: [] };
  if (!r) return { answer: answerItem('ans', 'Yanıt alınamadı', '', () => { }), groups: [] };
  if (r.err) return { answer: answerItem('ans', esc(r.err), titles[d.name], () => { }), groups: [] };
  const again = simpleItem('again', 'restart', T.gray, 'Tekrar çalıştır', '', () => enterTool(d.name, d.arg));
  if (d.name === 'ip') {
    const l = (r.local || []).map(s => { const p = s.split('|'); return simpleItem('ip:' + p[1], 'network', T.blue, p[1], 'Yerel · ' + p[0], () => copyText(p[1]), { right: 'Kopyala ↵' }); });
    return { answer: answerItem('ans', esc(r.public || 'alınamadı'), 'Genel IP (internete görünen) · ↵ kopyala', () => r.public && copyText(r.public), tintIco('globe', T.blue)), groups: [group('Yerel adresler', l.concat([again]))] };
  }
  if (d.name === 'ping') return { answer: answerItem('ans', r.ok ? r.avg + ' ms' : 'Yanıt yok', esc(r.host) + ' · ' + r.ok + '/4 yanıt' + (r.ok ? ' · en az ' + r.min + ' ms · en çok ' + r.max + ' ms' : '') + (r.lost ? ' · ' + r.lost + ' kayıp' : ''), () => { }, tintIco('gauge', T.teal)), groups: [group('', [again])] };
  if (d.name === 'wifi') return { answer: answerItem('ans', '<span style="font-family:Cascadia Mono,Consolas,monospace">' + esc(r.key) + '</span>', 'Ağ: ' + esc(r.ssid) + ' · ↵ kopyala', () => copyText(r.key, 'Wi-Fi şifresi kopyalandı'), tintIco('wifi', T.blue)), groups: [] };
  if (d.name === 'speed') return { answer: answerItem('ans', fmtNum(r.mbps, 1) + ' Mbps', 'İndirme · ' + fmtNum(r.mb, 1) + ' MB / ' + fmtNum(r.sec, 1) + ' sn' + (r.ping != null ? ' · ping ' + r.ping + ' ms' : '') + ' · Cloudflare', () => { }, tintIco('gauge', T.green)), groups: [group('', [again])] };
  return { out: r.out || '', groups: [group('', [simpleItem('cp', 'copy', T.gray, 'Çıktıyı kopyala', '', () => copyText(r.out || '')), again])] };
}

function settingsModel() {
  const P = S.prefs, g = [];
  const chk = on => on ? '<span class="tag" style="color:var(--acc);border-color:rgba(var(--accR),.4)">Seçili</span>' : '';
  g.push(group('Kısayol tuşu' + (S.cfg.hkOk ? '' : ' · kaydedilemedi'), HOTKEYS.map(h => ({
    key: 'hk:' + h.l, act: async () => { const ok = await rpc('hotkey', { mods: h.m, vk: h.v, label: h.l }); toast(ok ? 'Kısayol: ' + h.l : h.l + ' başka bir program tarafından kullanılıyor'); },
    html: '<div class="row">' + tintIco('key', T.blue, true) + '<div class="rt"><div class="n">' + esc(h.l) + '</div></div>' + chk(S.cfg.hk === h.l) + '</div>'
  }))));
  g.push({ title: 'Vurgu rengi', swatches: Object.keys(ACCENTS).map(k => ({ key: 'acc:' + k, sw: ACCENTS[k], on: (P.acc || 'buz') === k, act: () => { P.acc = k; save('prefs'); applyPrefs(); render(true); } })) });
  g.push(group('Cam yoğunluğu', Object.keys(GLASS).map(k => ({ key: 'gl:' + k, act: () => { P.glass = k; save('prefs'); applyPrefs(); render(true); }, html: '<div class="row">' + tintIco('sliders', T.gray, true) + '<div class="rt"><div class="n">' + GLASS[k][3] + '</div></div>' + chk((P.glass || 'normal') === k) + '</div>' }))));
  g.push(group('Görünüm ve konum', [
    { key: 'sr', act: () => { P.showRecent = !P.showRecent; save('prefs'); render(true); }, html: '<div class="row">' + tintIco('history', T.blue, true) + '<div class="rt"><div class="n">Ana ekranda son dosyaları göster</div></div>' + (P.showRecent ? '<span class="tag">Açık</span>' : '<span class="tag">Kapalı</span>') + '</div>' },
    simpleItem('posedit', 'move', T.gray, 'Konumu düzenle', 'Barı sürükle, bitince bara bir kez tıkla', () => { send({ t: 'edit', on: true }); }),
    simpleItem('center', 'move', T.gray, 'Barı ortala (varsayılan konum)', 'Yalnızca konum düzenleme modunda taşınır', () => { send({ t: 'resetpos' }); toast('Bar ortalandı'); }),
    simpleItem('rpins', 'pin', T.gray, 'Sabitlemeleri sıfırla', 'En çok kullandığın 8 uygulama', () => confirmRun('rpins', 'Sabitlemeler sıfırlansın', () => { S.pins = defaultPins(); save('pins'); toast('Sıfırlandı'); }))
  ]));
  const st = getA('status:' + Math.floor(Date.now() / 5000), () => rpc('status'), 0);
  g.push(group('Dizin', [simpleItem('reidx', 'restart', T.teal, 'Yeniden dizinle', st ? (st.apps + ' uygulama · ' + fmtNum(st.files) + ' dosya/klasör' + (st.status ? ' · ' + st.status : '')) : '…', () => { rpc('reindex'); toast('Dizinleme başladı'); dropA('status'); })]));
  g.push(group('Kaldırma', [simpleItem('unin', 'trash', T.red, 'Kaldırma dosyasını göster', 'Uninstall.cmd çalıştırınca her şey silinir, başlangıçtan çıkarılır', () => reveal((S.cfg.lad || '') + '\\HizliBaslatici\\Uninstall.cmd'))]));
  return { groups: g };
}
// ---------------------------------------------------------------- home
function homeModel() {
  const H = { home: true };
  if (!S.pins) S.pins = [];
  H.pins = S.pins.map(p => {
    if (p.a) { const a = S.appsById[p.a]; return a ? { key: 'a:' + a.id, name: a.name, ico: appIco(a), act: m => runApp(a, m), ctx: ctxApp(a), pin: p } : null; }
    const f = { path: p.p, name: p.n, dir: p.dir, ext: p.ext || '' };
    return { key: 'p:' + p.p, name: p.n, ico: '<div class="ico tint" style="' + grad.apply(null, f.dir ? T.amber : KIND_T[extKind(f.ext)]) + '">' + IC.svg(f.dir ? 'folder' : (extKind(f.ext) === 'file' ? 'file' : extKind(f.ext))) + '</div>', act: m => runPath(p.p, p.dir, m), ctx: ctxPath(f), pin: p, prev: f };
  }).filter(Boolean).slice(0, 16);
  const cats = {}; S.apps.forEach(a => { if (!a.hidden) (cats[a.cat] = cats[a.cat] || []).push(a); });
  H.cats = CAT_ORDER.filter(c => cats[c] && cats[c].length).map(c => ({ c: c, l: cats[c] }));
  let oc = S.prefs.openCat; if (oc && !cats[oc]) oc = H.cats.length ? H.cats[0].c : null; H.openCat = oc;
  if (oc) {
    const l = cats[oc].slice(); const games = oc === 'Oyunlar';
    l.sort((a, b) => games ? ((b.last || 0) - (a.last || 0) || (b.cnt || 0) - (a.cnt || 0)) : (usageBoost('a:' + b.id, b) - usageBoost('a:' + a.id, a)));
    H.openList = l.slice(0, games ? 6 : 7); H.games = games;
  }
  if (S.prefs.showRecent !== false) H.recent = (S.recent || []).filter(f => !f.dir && notGone(f)).slice(0, 4);
  return H;
}
function tileHtml(a, games) {
  if (a._sfTile) return a._sfTile;
  if (games) {
    const cov = a.cover && S.cfg.steam ? '<img src="https://hbs.local/' + esc(a.cover) + '" loading="lazy">' : '<div class="ci" style="' + grad('#3a3f6b', '#1d2140') + '">' + (a.ic ? '<img src="https://hbc.local/icons/' + esc(a.ic) + '">' : IC.svg('gamepad')) + '</div>';
    return '<div class="tile"><div class="cover">' + cov + '</div><span>' + esc(a.name) + '</span></div>';
  }
  return '<div class="tile">' + appIco(a) + '<span>' + esc(a.name) + '</span></div>';
}

// ---------------------------------------------------------------- render
let lastModelKey = '';
function render(keepSel) {
  renderPill();
  const sheet = $('#sheet'), view = $('#view');
  if (!S.open) { sheet.classList.remove('on', 'show', 'split'); postH(); return; }
  sheet.classList.add('on', 'show');
  const prevKey = keepSel || S.selKey ? (S.items[S.sel] && S.items[S.sel].key) || S.selKey : null;
  const items = []; S.items = items;
  const add = it => { items.push(it); return items.length - 1; };
  const q = S.qb.v; let html = '', hints = null, note = null;

  if (S.form) {
    const f = S.form;
    html += '<div class="form"><div class="sech"><span class="secl">' + esc(f.title) + '</span></div>';
    f.fields.forEach((x, i) => {
      const isT = x.k === 't' && /k[ıi]sayol/i.test(f.title || '');
      let prev = '';
      if (isT) {
        const tv = (f.bufs[i].v || '').trim();
        const web = !!(tv && (isUrl(tv) || /^https?:\/\//i.test(tv)));
        if (web) requestFormLogo(tv);
        const src = web ? logoPeek(webUrl(tv)) : null;
        const letter = web ? logoLetter(tv) : (tv ? (tv[0] || '?').toLocaleUpperCase('tr') : '?');
        prev = '<div class="webprev">' + (src ? '<img src="' + esc(src) + '" alt="">' : '<span class="let">' + esc(letter) + '</span>') + '</div>';
      }
      html += '<div class="fld' + (isT ? ' fld-t' : '') + '"><label>' + esc(x.l) + '</label>' + (isT ? '<div class="trow">' + prev : '') + '<div class="inp' + (i === f.f ? ' f' : '') + '" data-fi="' + i + '">' + '<input class="finp" data-fi="' + i + '" value="' + esc(f.bufs[i].v) + '" placeholder="' + esc(x.ph || '') + '" autocomplete="off" spellcheck="false"></div>' + (isT ? '</div>' : '') + '</div>';
    });
    if (f.hint) html += '<div class="fhint">' + esc(f.hint) + '</div>';
    html += '<div class="btns"><div class="btn" data-fb="x">Vazgeç</div><div class="btn acc" data-fb="ok">' + IC.svg('check') + 'Kaydet</div></div></div>';
    view.innerHTML = html; sheet.classList.remove('split');
    const fi = view.querySelector('.finp[data-fi="' + f.f + '"]'); if (fi) { try { fi.focus({ preventScroll: true }); const b = f.bufs[f.f]; fi.setSelectionRange(b.c, b.c); } catch (e) { } }
    setHints([['Tab', 'Sonraki alan'], ['↵', 'Kaydet'], ['Esc', 'Vazgeç']]);
    fitView(); postH(); return;
  }

  let model;
  if (S.mode) model = modeModel(S.mode, q.trim());
  else if (!q.trim()) model = homeModel();
  else model = searchModel(q);
  hints = model.hints || null; note = model.note || null;

  if (model.home) {
    const H = model;
    html += '<div class="sec"><div class="sech"><span class="secl">Sabitlenenler</span><span class="secr" data-act="help">Neler yazabilirim?</span></div>';
    if (H.pins.length) {
      html += '<div class="pins">';
      H.pins.forEach((p, i) => { const ix = add(p); html += '<div class="pin" data-i="' + ix + '">' + (i < 8 ? '<span class="num">' + (i + 1) + '</span>' : '') + p.ico + '<span>' + esc(p.name) + '</span></div>'; });
      html += '</div>';
    } else html += '<div class="empty">Bir sonucu sabitlemek için Ctrl+P veya sağ tık → Sabitle</div>';
    html += '</div>';
    if (H.cats.length) {
      html += '<div class="sec"><div class="sech"><span class="secl">Akıllı klasörler</span></div><div class="folders">';
      H.cats.forEach(c => {
        const C = CAT[c.c]; const open = c.c === H.openCat;
        const ix = add({ key: 'cat:' + c.c, act: () => { S.prefs.openCat = open ? '' : c.c; save('prefs'); render(true); }, ctx: [{ n: 'Tümünü göster', i: 'folderOpen', f: () => setMode('folder', c.c) }] });
        html += '<div class="folder" data-i="' + ix + '"' + (open ? ' style="border-color:rgba(' + C.r + ',.45);background:rgba(' + C.r + ',.12)"' : '') + '><div class="fic" style="' + grad(C.g[0], C.g[1]) + '">' + IC.svg(C.i) + '</div><div style="min-width:0"><div class="fn">' + esc(c.c) + '</div><div class="fc">' + c.l.length + ' öğe</div></div></div>';
      });
      html += '</div>';
      if (H.openCat) {
        const C = CAT[H.openCat];
        html += '<div class="fold-open" style="--fr:' + C.r + ';margin-top:7px"><div class="tiles' + (H.games ? ' games' : '') + '" style="margin-top:0">';
        H.openList.forEach(a => { const ix = add(a._sfIt || { key: 'a:' + a.id, act: m => runApp(a, m), ctx: ctxApp(a), pin: { a: a.id } }); html += tileHtml(a, H.games).replace(/<div class="tile(?=[ "])/, '<div class="tile" data-i="' + ix + '"'); });
        const ixAll = add({ key: 'all:' + H.openCat, act: () => setMode('folder', H.openCat) });
        html += '</div><div style="display:flex;justify-content:flex-end;margin-top:6px"><span class="secr" data-i="' + ixAll + '" style="display:inline-flex;align-items:center;gap:4px">Tümü (' + (H.cats.find(c => c.c === H.openCat) || { l: [] }).l.length + ')' + IC.svg('chevR').replace('<svg', '<svg style="width:12px;height:12px"') + '</span></div></div>';
      }
      html += '</div>';
    } else if (!S.appsReady) html += '<div class="empty"><span class="spin"></span>Uygulamalar taranıyor…</div>';
    if (H.recent && H.recent.length) {
      html += '<div class="sec"><div class="sech"><span class="secl">Son dosyalar</span><span class="secr" data-act="recent">Tümü</span></div>';
      H.recent.forEach(f => { const it = fileItem(f, ''); html += it.html.replace('<div class="row', '<div data-i="' + add(it) + '" class="row'); });
      html += '</div>';
    }
    // footer
    const fb = (id, ic, lbl, act) => { const ix = add({ key: 'fb:' + id, act: act, fb: true }); return '<div class="fb' + (lbl ? '' : ' ico-only') + '" data-i="' + ix + '" title="' + esc(lbl || id) + '">' + IC.svg(ic) + (lbl ? '<span>' + lbl + '</span>' : '') + '</div>'; };
    html += '<div class="foot">' + fb('sc', 'shortcut', 'Kısayollar', () => setMode('shortcuts')) + fb('pr', 'rocket', 'Profiller', () => setMode('profiles')) + fb('nt', 'note', 'Notlar', () => setMode('notes')) +
      fb('pj', 'project', 'Projeler', () => setMode('projects')) + fb('st', 'gear', '', () => setMode('settings')) + '</div>';
    hints = [['↵', 'Aç'], ['Alt+1…8', 'Sabitlenen'], ['Tab', 'Menü'], ['Esc', 'Kapat']];
  } else {
    if (model.dropFiles) html += '<div class="dropfiles">' + model.dropFiles.slice(0, 6).map(f => '<span>' + esc(f.split('\\').pop()) + '</span>').join('') + (model.dropFiles.length > 6 ? '<span>+' + (model.dropFiles.length - 6) + '</span>' : '') + '</div>';
    if (model.answer) { const ix = add(model.answer); html += model.answer.html.replace('<div class="answer"', '<div class="answer" data-i="' + ix + '"'); }
    if (model.out != null) html += '<pre class="out">' + esc(model.out) + '</pre>';
    if (model.tiles) {
      html += '<div class="sech"><span class="secl">' + esc(model.title) + '</span></div><div class="tiles' + (model.games ? ' games' : '') + '" style="margin-top:0">';
      model.tiles.forEach(a => { const ix = add(a._sfIt || { key: 'a:' + a.id, act: m => runApp(a, m), ctx: ctxApp(a), pin: { a: a.id } }); html += tileHtml(a, model.games).replace(/<div class="tile(?=[ "])/, '<div class="tile" data-i="' + ix + '"'); });
      html += '</div>'; if (!model.tiles.length) html += '<div class="empty">Sonuç yok</div>';
    }
    if (model.emoji) {
      html += '<div class="sech"><span class="secl">' + esc(model.title) + '</span></div><div class="emo">';
      model.emoji.forEach(e => { const ix = add({ key: 'e:' + e.e, act: () => { copyText(e.e, e.e + ' kopyalandı'); }, emo: e }); html += '<div class="e" data-i="' + ix + '" title="' + esc(e.k) + '">' + e.e + '</div>'; });
      html += '</div>'; if (!model.emoji.length) html += '<div class="empty">Emoji bulunamadı</div>';
    }
    (model.groups || []).forEach(g => {
      if (g.emoji) {
        html += '<div class="grp"><div class="grph">Emoji <em>↵ kopyalar</em></div><div class="emo" style="padding:0 4px">';
        g.emoji.forEach(e => { const ix = add({ key: 'e:' + e.e, act: () => copyText(e.e, e.e + ' kopyalandı'), emo: e }); html += '<div class="e" data-i="' + ix + '" title="' + esc(e.k) + '">' + e.e + '</div>'; });
        html += '</div></div>'; return;
      }
      if (g.swatches) {
        html += '<div class="grp"><div class="grph">' + esc(g.title) + '</div><div style="display:flex;gap:8px;padding:2px 10px 6px">';
        g.swatches.forEach(s => { const ix = add({ key: s.key, act: s.act, fb: true }); html += '<div class="fb ico-only" data-i="' + ix + '" title="' + esc(s.sw[3]) + '" style="width:40px;height:40px;border-radius:12px;' + grad(s.sw[0], s.sw[1]) + (s.on ? ';box-shadow:0 0 0 2px #fff inset' : '') + '"></div>'; });
        html += '</div></div>'; return;
      }
      if (!g.items.length && !g.note) return;
      html += '<div class="grp">' + (g.title ? '<div class="grph">' + esc(g.title) + (g.note ? '<em>' + (g.note === 'aranıyor' || g.note === 'yükleniyor' || g.note === 'hesaplanıyor' ? '<span class="spin"></span>' : '') + esc(g.note) + '</em>' : '') + '</div>' : '');
      g.items.forEach(it => { const ix = add(it); html += it.html.replace(/^<div class="(row|answer)/, '<div data-i="' + ix + '" class="$1'); });
      html += '</div>';
    });
    if (!items.length && !model.out && !(model.groups || []).some(g => g.note)) html += '<div class="empty">Sonuç yok</div>';
    if (note) html += '<div class="fhint" style="margin:4px 10px 8px">' + esc(note) + '</div>';
  }
  const st = view.scrollTop; view.innerHTML = html; if (keepSel) view.scrollTop = st; else view.scrollTop = 0;
  // selection restore
  let si = 0;
  if (prevKey) { const k = items.findIndex(i => i.key === prevKey); if (k >= 0) si = k; else si = Math.min(S.sel, items.length - 1); }
  if (!keepSel && !S.selKey && model.home) si = 0;
  if (!S.userNav && !model.home) si = 0;
  S.sel = Math.max(0, si); S.selKey = null;
  paintSel(false);
  setHints(hints);
  fitView(); postH();
}
function paintSel(scroll) {
  const view = $('#view');
  view.querySelectorAll('.s').forEach(e => e.classList.remove('s'));
  const el = view.querySelector('[data-i="' + S.sel + '"]');
  if (el) { el.classList.add('s'); el.querySelectorAll('.num').forEach(() => { }); if (scroll !== false) el.scrollIntoView({ block: 'nearest' }); }
  view.querySelectorAll('.pin').forEach(p => p.classList.toggle('s', p.getAttribute('data-i') == S.sel));
  schedulePreview();
}
function setHints(h) {
  const el = $('#hints'); h = h || [['↵', 'Aç'], ['Ctrl+↵', 'Konum'], ['Tab', 'Menü'], ['Esc', S.qb.v || S.mode ? 'Geri' : 'Kapat']];
  let s = h.map(x => '<span class="hint"><span class="k">' + esc(x[0]) + '</span>' + esc(x[1]) + '</span>').join('');
  const r = S.cfg.hkOk ? S.cfg.hk : 'Kısayol tuşu kaydedilemedi';
  s += '<span class="hint right' + (S.cfg.hkOk ? '' : ' warn') + '">' + IC.svg('key').replace('<svg', '<svg style="width:12px;height:12px"') + esc(r) + '</span>';
  el.innerHTML = s;
}
function fitView() {
  const max = Math.max(260, Math.min(640, (S.cfg.maxH || 900) - (6 + 54 + 8 + 24 + 36 + 4)));
  $('#view').style.maxHeight = max + 'px'; $('#pane').style.maxHeight = max + 'px';
}
let lastH = 0;
function postH() {
  requestAnimationFrame(() => {
    const h = Math.ceil($('#wrap').getBoundingClientRect().height);
    if (h !== lastH) { lastH = h; send({ t: 'h', h: h }); }
  });
}

// ---------------------------------------------------------------- pill
function renderPill() {
  const mo = S.mode; const md = $('#mode');
  if (mo && S.open) {
    const M = MODES[mo.id]; let lbl = M.label;
    if (mo.id === 'folder') lbl = mo.data; if (mo.id === 'drop') lbl = (S.drop || []).length + ' dosya';
    md.innerHTML = IC.svg(M.ic).replace('<svg', '<svg style="width:13px;height:13px"') + esc(lbl) + '<i>Esc</i>'; md.classList.add('on');
  } else md.classList.remove('on');
  const qel = $('#qm'), qi = $('#qi');
  if (qi) {
    const want = (!S.open || S.form) ? '' : S.qb.v;
    if (qi.value !== want) qi.value = want;
    if (S.open && !S.form && !S.nativeSel) {
      try {
        if (document.activeElement !== qi) qi.focus({ preventScroll: true });
        if (S.qb.all) qi.select(); else qi.setSelectionRange(S.qb.c, S.qb.c);
      } catch (e) { }
    }
    S.nativeSel = false;
    qi.placeholder = !S.open ? (S.idleMsg || 'Ara: uygulama, dosya, komut…') : S.form ? S.form.title : (S.mode ? MODES[S.mode.id].ph : 'Bir şey yaz…   > komut · ? web · = hesap · : emoji');
  }
  if (!S.open || S.form) {
    qel.innerHTML = '';
  } else {
    const v = S.qb.v; let pl = 0;
    const m = v.match(/^(>|\?|g |yt |wiki |harita |play |gh |çevir |cevir |not |yap |kill |sonlandır |\* |içerik |=|:)/i); if (m && !mo) pl = m[0].length;
    const ph = mo ? MODES[mo.id].ph : 'Bir şey yaz…   > komut · ? web · = hesap · : emoji';
    const mirror = bufHtml(S.qb, null, pl).replace('<span class="ph"></span>', '');
    // hide the fake caret; the native input draws its own
    qel.innerHTML = S.qb.v ? mirror.replace('<span class="caret"></span>', '') : '';
  }
  $('#sic').innerHTML = IC.svg(S.qb.v[0] === '>' && !mo ? 'prompt' : 'search');
  let ch = '';
  for (const t of S.timers) ch += '<span class="tchip' + (t.ring ? ' ring' : '') + '" data-tm="' + t.id + '" title="' + esc(t.label) + '">' + IC.svg(t.ring ? 'bell' : 'timer') + (t.ring ? esc(t.label.slice(0, 14)) : fmtLeft(t.end - Date.now())) + '</span>';
  if (!S.open) ch += '<span class="kbd">' + esc(S.cfg.hkOk ? S.cfg.hk : '—') + '</span>';
  $('#chips').innerHTML = ch;
}
function toast(msg) {
  const el = $('#toast');
  if (!S.open) { S.idleMsg = msg; renderPill(); clearTimeout(S.toastT); S.toastT = setTimeout(() => { S.idleMsg = null; renderPill(); }, 3200); return; }
  el.textContent = msg; el.classList.add('on'); clearTimeout(S.toastT); S.toastT = setTimeout(() => el.classList.remove('on'), 2300);
}

// ---------------------------------------------------------------- preview
let pvT = 0;
function schedulePreview() {
  clearTimeout(pvT);
  const it = S.items[S.sel]; const p = it && it.prev;
  if (!p || S.form) { hidePreview(); return; }
  pvT = setTimeout(() => showPreview(p), S.pvPath ? 30 : 110);
}
function hidePreview() { S.pvPath = null; $('#sheet').classList.remove('split'); }
function showPreview(f) {
  const r = getA('pv:' + f.path, () => rpc('preview', { path: f.path }, 10000), 0);
  S.pvPath = f.path; const pane = $('#pane'); $('#sheet').classList.add('split');
  if (r === undefined) { pane.innerHTML = '<div class="pv-img"><span class="spin"></span></div><div class="pv-n">' + esc(f.name) + '</div>'; return; }
  if (!r) { pane.innerHTML = '<div class="pv-n">' + esc(f.name) + '</div><div class="pv-m">Önizleme yok</div>'; return; }
  let h = '<div class="pv-img">' + (r.img ? '<img src="' + r.img + '">' : (f.dir ? tintIco('folder', T.amber) : fileIco(f))) + '</div><div class="pv-n">' + esc(f.name) + '</div><div class="pv-m">';
  if (f.dir) h += (r.count != null ? fmtNum(r.count) + ' öğe' : '') + '<br>' + esc(shortPath(f.path));
  else h += [fmtSize(r.size), r.app, r.mt ? new Date(r.mt).toLocaleString('tr-TR', { dateStyle: 'medium', timeStyle: 'short' }) : '', r.cloud ? 'Yalnızca bulutta (OneDrive)' : ''].filter(Boolean).map(esc).join('<br>');
  h += '</div>';
  if (r.text) h += '<div class="pv-t">' + esc(r.text.slice(0, 900)) + '</div>';
  if (r.kids && r.kids.length) h += '<div class="pv-k">' + r.kids.map(k => '• ' + esc(k)).join('<br>') + (r.count > r.kids.length ? '<br>…' : '') + '</div>';
  pane.innerHTML = h;
}
// ---------------------------------------------------------------- context menu
function openCtx(ix, x, y) {
  const it = S.items[ix]; if (!it || !it.ctx || !it.ctx.length) return false;
  S.sel = ix; paintSel(false);
  const el = $('#view').querySelector('[data-i="' + ix + '"]'); const wrap = $('#wrap').getBoundingClientRect();
  const m = $('#ctx'); S.ctx = { items: it.ctx, sel: it.ctx.findIndex(c => !c.sep) };
  m.innerHTML = it.ctx.map((c, i) => c.sep ? '<div class="sep"></div>' : '<div class="mi' + (c.danger ? ' danger' : '') + (c.dis ? ' dis' : '') + '" data-ci="' + i + '">' + IC.svg(c.i || 'chevR') + '<span>' + esc(c.n) + '</span>' + (c.k ? '<span class="kk">' + esc(c.k) + '</span>' : '') + '</div>').join('');
  m.classList.add('on');
  const mw = m.offsetWidth, mh = m.offsetHeight;
  if (x == null) { const r = el ? el.getBoundingClientRect() : { left: 60, bottom: 120, right: 260, top: 100 }; x = Math.min(r.left + 40, r.right - mw); y = r.bottom + 4; }
  const W = document.documentElement.clientWidth;
  x = Math.max(28, Math.min(x, W - mw - 28));
  const maxY = $('#sheet').getBoundingClientRect().bottom - mh - 6; if (y > maxY) y = Math.max(70, (el ? el.getBoundingClientRect().top : y) - mh - 4);
  m.style.left = (x - wrap.left) + 'px'; m.style.top = (y - wrap.top) + 'px';
  paintCtx(); return true;
}
function paintCtx() { $('#ctx').querySelectorAll('.mi').forEach(e => e.classList.toggle('s', +e.getAttribute('data-ci') === S.ctx.sel)); }
function closeCtx() { S.ctx = null; $('#ctx').classList.remove('on'); }
function ctxMove(d) { const l = S.ctx.items; let i = S.ctx.sel; do { i = (i + d + l.length) % l.length; } while (l[i].sep); S.ctx.sel = i; paintCtx(); }
function ctxRun(i) { const c = S.ctx.items[i]; closeCtx(); if (c && c.f && !c.dis) c.f(); }

// ---------------------------------------------------------------- form
function formSubmit() {
  const f = S.form; const v = {}; f.fields.forEach((x, i) => v[x.k] = f.bufs[i].v.trim());
  if (f.ok(v) === false) return; S.form = null; render(true);
}

// ---------------------------------------------------------------- navigation
function spatial(dir) {
  S.userNav = true;
  const view = $('#view'); const cur = view.querySelector('[data-i="' + S.sel + '"]');
  const all = [...view.querySelectorAll('[data-i]')];
  if (!cur) { if (all.length) { S.sel = +all[0].getAttribute('data-i'); paintSel(); } return; }
  const r = cur.getBoundingClientRect(), cx = r.left + r.width / 2, cy = r.top + r.height / 2;
  let best = null, bd = 1e9;
  for (const e of all) {
    if (e === cur) continue; const b = e.getBoundingClientRect(), x = b.left + b.width / 2, y = b.top + b.height / 2;
    const dx = x - cx, dy = y - cy; let d;
    if (dir === 'down') { if (b.top < r.bottom - 4) continue; d = dy + Math.abs(dx) * 2.2; }
    else if (dir === 'up') { if (b.bottom > r.top + 4) continue; d = -dy + Math.abs(dx) * 2.2; }
    else if (dir === 'right') { if (b.left < r.right - 4 || Math.abs(dy) > r.height * .6) continue; d = dx; }
    else { if (b.right > r.left + 4 || Math.abs(dy) > r.height * .6) continue; d = -dx; }
    if (d < bd) { bd = d; best = e; }
  }
  if (best) { S.sel = +best.getAttribute('data-i'); paintSel(); }
  else if (dir === 'down' || dir === 'up') { const n = S.items.length; if (n) { S.sel = dir === 'down' ? 0 : n - 1; paintSel(); } }
}
function isGridSel() { const el = $('#view').querySelector('[data-i="' + S.sel + '"]'); return el && /\b(pin|tile|folder|e|fb|secr)\b/.test(el.className); }
function runSel(mode) {
  const it = S.items[S.sel]; if (!it) { if (!S.qb.v && S.mode) return; return; }
  if (mode === 'folder' && it.actFolder) { it.actFolder(); return; }
  it.act && it.act(mode || '');
  if (S.open && !S.form && /^(c:|fb:)/.test(it.key) === false) { }
}

// ---------------------------------------------------------------- keyboard (from host)
function onKey(code) {
  const k = code & 0xFFFF, shift = !!(code & 0x10000), ctrl = !!(code & 0x20000), alt = !!(code & 0x40000);
  if (!S.open) return;
  // ringing timers: any Esc dismisses
  if (k === 27 && dismissTimers()) return;
  if (S.ctx) {
    if (k === 38) ctxMove(-1); else if (k === 40 || k === 9) ctxMove(1); else if (k === 13) ctxRun(S.ctx.sel); else if (k === 27 || k === 37 || k === 93) closeCtx();
    return;
  }
  if (S.form) {
    const f = S.form, b = f.bufs[f.f];
    if (k === 27) { S.form = null; render(true); return; }
    if (k === 13) { formSubmit(); return; }
    if (k === 9 || k === 40) { f.f = (f.f + (shift ? f.fields.length - 1 : 1)) % f.fields.length; render(true); return; }
    if (k === 38) { f.f = (f.f + f.fields.length - 1) % f.fields.length; render(true); return; }
    if (ctrl && k === 67) { copyText(b.v); return; }
    if (bufKey(b, k, ctrl, shift)) render(true);
    return;
  }
  const b = S.qb;
  if (alt && k >= 49 && k <= 56) { const pins = homeModel().pins; const p = pins[k - 49]; if (p) p.act(''); return; }
  if (k === 27) {
    if (b.v) { clearQuery(); return; }
    if (S.mode) { exitMode(); return; }
    closeL(); return;
  }
  if (k === 13) { runSel(ctrl && shift ? 'admin' : ctrl ? 'folder' : ''); return; }
  if (k === 9 || k === 93) { if (!openCtx(S.sel)) { } return; }
  if (ctrl && k === 80) { const it = S.items[S.sel]; if (it && it.pin) togglePin(it.pin); return; }
  if (ctrl && k === 67) {
    if (b.all && b.v) { copyText(b.v); return; }
    const it = S.items[S.sel]; if (it) { if (it.emo) copyText(it.emo.e); else if (it.prev) copyText(it.prev.path, 'Yol kopyalandı'); else if (it.ans) it.act(); }
    return;
  }
  if (k === 46 && !b.v) { const it = S.items[S.sel]; if (it && it.del) { it.del(); return; } }
  if (k === 40 || k === 38) { spatial(k === 40 ? 'down' : 'up'); return; }
  if ((k === 37 || k === 39) && (isGridSel() || !b.v)) { spatial(k === 39 ? 'right' : 'left'); return; }
  if (k === 33 || k === 34) { $('#view').scrollBy(0, (k === 34 ? 1 : -1) * 300); return; }
  if (k === 8 && !b.v && S.mode) { exitMode(); return; }
  if (bufKey(b, k, ctrl, shift)) { S.sel = 0; S.selKey = null; onQueryChanged(); return; }
}
function onChar(c) {
  if (!S.open) return;
  const ch = String.fromCharCode(c);
  if (S.ctx) closeCtx();
  if (S.form) { bufInsert(S.form.bufs[S.form.f], ch); render(true); return; }
  bufInsert(S.qb, ch); S.sel = 0; onQueryChanged();
}
function onPaste(t) {
  if (!S.open) return; t = t.replace(/\r?\n/g, ' ').slice(0, 2000);
  if (S.form) { bufInsert(S.form.bufs[S.form.f], t); render(true); return; }
  bufInsert(S.qb, t); onQueryChanged();
}
function onQueryChanged() { S.confirm = null; S.userNav = false; render(false); }

// ---------------------------------------------------------------- mouse
function bindMouse() {
  const view = $('#view');
  view.addEventListener('mousemove', e => {
    const el = e.target.closest('[data-i]'); if (!el || S.ctx) return;
    const i = +el.getAttribute('data-i'); if (i !== S.sel) { S.sel = i; S.userNav = true; paintSel(false); }
  });
  view.addEventListener('click', e => {
    if (S.ctx) { closeCtx(); return; }
    const fi = e.target.closest('[data-fi]'); if (fi && S.form) { S.form.f = +fi.getAttribute('data-fi'); render(true); return; }
    const fb = e.target.closest('[data-fb]'); if (fb && S.form) { if (fb.getAttribute('data-fb') === 'ok') formSubmit(); else { S.form = null; render(true); } return; }
    const a = e.target.closest('[data-act]'); if (a) { const v = a.getAttribute('data-act'); if (v === 'help') setMode('help'); else if (v === 'recent') setMode('recent'); return; }
    const el = e.target.closest('[data-i]'); if (!el) return;
    S.sel = +el.getAttribute('data-i'); runSel(e.ctrlKey && e.shiftKey ? 'admin' : e.ctrlKey ? 'folder' : '');
  });
  document.addEventListener('contextmenu', e => {
    e.preventDefault();
    if (e.target.closest && e.target.closest('[data-qa]')) return;   // idle bar icon: deniz.js shows the bar menu
    const el = e.target.closest && e.target.closest('#view [data-i]'); if (!el) { closeCtx(); return; }
    openCtx(+el.getAttribute('data-i'), e.clientX, e.clientY);
  });
  $('#ctx').addEventListener('click', e => { const mi = e.target.closest('[data-ci]'); if (mi) ctxRun(+mi.getAttribute('data-ci')); });
  $('#ctx').addEventListener('mousemove', e => { const mi = e.target.closest('[data-ci]'); if (mi && S.ctx) { S.ctx.sel = +mi.getAttribute('data-ci'); paintCtx(); } });
  document.addEventListener('mousedown', e => { if (S.ctx && !e.target.closest('#ctx')) closeCtx(); });
  const pill = $('#pill');
  pill.addEventListener('mousedown', e => {
    if (e.button !== 0) return;
    const tc = e.target.closest('[data-tm]');
    if (tc) { const t = S.timers.find(x => x.id === tc.getAttribute('data-tm')); if (t) { if (t.ring || confirmTimer(t)) { S.timers = S.timers.filter(x => x !== t); save('timers'); renderPill(); } } e.preventDefault(); return; }
    if (S.editing) { send({ t: 'grab' }); e.preventDefault(); return; }   // posfix: drag only in position edit mode
    if (!S.open) send({ t: 'open' });
  });
  pill.addEventListener('dblclick', e => { if (S.open && S.qb.v) { S.qb.all = true; renderPill(); } });
}
function confirmTimer(t) {
  if (S.confirm && S.confirm.id === 'tm:' + t.id && Date.now() - S.confirm.t < 4000) { S.confirm = null; toast('Zamanlayıcı iptal edildi'); return true; }
  S.confirm = { id: 'tm:' + t.id, t: Date.now() }; toast('İptal için tekrar tıkla: ' + t.label + ' (' + fmtLeft(t.end - Date.now()) + ')'); return false;
}

// ---------------------------------------------------------------- host events
async function refreshApps() {
  const r = await rpc('apps', {}, 20000); if (!r) return;
  S.apps = (r.apps || []).map(a => { a.cnt = a.cnt || 0; a.last = a.last || 0; return a; });
  // aynı uygulamanın kopyalarını birleştir (ör. Steam kaydı + Başlat menüsü kısayolu)
  const seen = {}, remap = {}, pref = x => (x.src === 'steam' || x.src === 'epic' ? 2 : 0) + (x.cover ? 1 : 0) + (x.ic ? .5 : 0);
  S.apps.forEach(a => {
    if (a.hidden) return; const k = norm(a.name).replace(/[^a-z0-9]/g, ''); if (!k) return; const o = seen[k]; if (!o) { seen[k] = a; return; }
    let keep = o, drop = a; if (pref(a) > pref(o) || (pref(a) === pref(o) && (a.cnt || 0) > (o.cnt || 0))) { keep = a; drop = o; seen[k] = a; }
    keep.cnt = Math.max(keep.cnt || 0, drop.cnt || 0); keep.last = Math.max(keep.last || 0, drop.last || 0); if (!keep.ic && drop.ic) keep.ic = drop.ic;
    drop.hidden = true; drop.dup = true; remap[drop.id] = keep.id;
  });
  S.apps = S.apps.filter(a => !a.dup);
  S.appsById = {}; S.apps.forEach(a => S.appsById[a.id] = a);
  for (const id in remap) if (!S.appsById[id]) S.appsById[id] = S.appsById[remap[id]];
  if (S.pins && S.pins.length) {
    const ks = {}, np = [];
    S.pins.forEach(p => { const q = p.a && remap[p.a] ? { a: remap[p.a] } : p; const k = pinKey(q); if (!ks[k]) { ks[k] = 1; np.push(q); } });
    if (np.length !== S.pins.length || np.some((p, i) => pinKey(p) !== pinKey(S.pins[i]))) {
      const extra = defaultPins().filter(p => !ks[pinKey(p)]); while (np.length < 8 && extra.length) np.push(extra.shift());
      S.pins = np; save('pins');
    }
  }
  S.appsReady = !!r.ready; S.status = r.status || '';
  if (S.pins && !S.pins.length && S.apps.length && !S.prefs.pinsInit) { S.pins = defaultPins(); S.prefs.pinsInit = true; save('pins'); save('prefs'); }
  if (!S.appsReady) setTimeout(refreshApps, 2000);
  if (S.open) render(true); else renderPill();
}
function onEv(d) {
  switch (d.e) {
    case 'cfg': S.cfg = Object.assign(S.cfg, d); if (d.open && !S.open) { S.open = true; render(); } else { renderPill(); if (S.open) setHints(null); fitView(); } break;
    case 'open': {
      S.open = true; if (d.maxH) S.cfg.maxH = d.maxH;
      // keep characters typed before the host confirmed the open (avoids losing the first letter)
      const qi0 = $('#qi'); const typed = (!S.drop && qi0) ? qi0.value : '';
      if (!S.drop) { S.mode = null; S.qb = { v: typed, c: typed.length, all: false }; }
      if (typed) { S.sel = 0; S.selKey = null; S.form = null; closeCtx(); hidePreview(); loadRecent(false); loadProjects(false); render(); onQueryChanged(); break; }
    }
      S.form = null; S.sel = 0; S.selKey = null; closeCtx(); hidePreview(); dropA('f:'); dropA('pv:');
      loadRecent(false); loadProjects(false);
      render(); break;
    case 'edit': S.editing = !!d.on; document.documentElement.classList.toggle('editing', S.editing); break;
    case 'close': S.open = false; closeCtx(); S.form = null; S.confirm = null; hidePreview(); if (S.mode && S.mode.id !== 'drop') S.mode = null; $('#toast').classList.remove('on'); render(); break;
    case 'index': refreshApps(); dropA('f:'); break;
    case 'dragover': $('#pill').classList.add('drag'); break;
    case 'dragleave': $('#pill').classList.remove('drag'); break;
    case 'drop':
      $('#pill').classList.remove('drag');
      if (d.files && d.files.length) { S.drop = d.files; S.mode = { id: 'drop' }; S.qb = { v: '', c: 0, all: false }; S.sel = 0; send({ t: 'open' }); if (S.open) render(); }
      break;
    case 'toast': toast(d.text); break;
    case 'logo': if (d.host && d.url) { logoCache[d.host] = d.url; dropA('logo:' + d.host); render(true); } break;
    case 'focus': focusInput(); break;
    case 'type': {
      const qi1 = $('#qi'); if (qi1 && d.s && !qi1.value.endsWith(d.s)) { S.qb.v += d.s; S.qb.c = S.qb.v.length; S.qb.all = false; if (qi1) qi1.value = S.qb.v; S.sel = 0; onQueryChanged(); }
      focusInput(); break;
    }
  }
}
if (WV) WV.addEventListener('message', ev => {
  const s = typeof ev.data === 'string' ? ev.data : '';
  try {
    if (s.startsWith('rpc:')) { const o = JSON.parse(s.slice(4)); const f = PEND[o.rid]; if (f) { delete PEND[o.rid]; f(o.data); } }
    else if (s.startsWith('ev:')) onEv(JSON.parse(s.slice(3)));
    else if (s.startsWith('kd:')) onKey(parseInt(s.slice(3), 10));
    else if (s.startsWith('ch:')) onChar(parseInt(s.slice(3), 10));
    else if (s.startsWith('paste:')) onPaste(s.slice(6));
  } catch (e) { log('msg ' + e + ' ' + (e.stack || '')); }
});

// ---------------------------------------------------------------- init
async function init() {
  bindMouse(); bindInput(); renderPill();
  new ResizeObserver(postH).observe($('#wrap'));
  send({ t: 'ready' });
  const [pins, sc, notes, pr, prefs, usage, timers, pj] = await Promise.all([
    loadKey('pins', []), loadKey('shortcuts', null), loadKey('notes', []), loadKey('profiles', null), loadKey('prefs', {}), loadKey('usage', {}), loadKey('timers', []), loadKey('projects', { roots: [] })]);
  S.pins = Array.isArray(pins) ? pins : []; S.notes = Array.isArray(notes) ? notes : []; S.prefs = Object.assign({}, PREF_DEF, prefs || {});
  S.usage = usage || {}; S.timers = Array.isArray(timers) ? timers : []; S.projCfg = pj || { roots: [] };
  // wait a moment for cfg (folders) before default shortcuts
  setTimeout(() => {
    if (!Array.isArray(sc)) { S.shortcuts = defShortcuts().filter(s => s.t); save('shortcuts'); } else S.shortcuts = sc;
    if (!Array.isArray(pr)) { S.profiles = defProfiles(); save('profiles'); } else S.profiles = pr;
    backfillLogos();
  }, 400);
  S.shortcuts = Array.isArray(sc) ? sc : []; S.profiles = Array.isArray(pr) ? pr : [];
  backfillLogos();
  applyPrefs();
  await refreshApps();
  setInterval(tickTimers, 1000); tickTimers();
  setInterval(() => { if (!S.open) loadRecent(false); }, 120000);
  setTimeout(() => loadRecent(true), 3000);
  setTimeout(() => loadProjects(true), 5000);
}
init();
// ---------------------------------------------------------------- native input sync (real <input> in the pill)
function syncBufFromInput(qi) {
  const b = S.qb;
  b.v = qi.value;
  b.c = qi.selectionStart == null ? b.v.length : qi.selectionStart;
  b.all = qi.selectionStart != null && qi.selectionEnd != null && qi.selectionEnd > qi.selectionStart && (qi.selectionEnd - qi.selectionStart) === b.v.length && b.v.length > 0;
}
let composing = false;
function bindInput() {
  const qi = $('#qi'); if (!qi) return;
  qi.addEventListener('compositionstart', () => { composing = true; });
  qi.addEventListener('compositionend', () => { composing = false; syncBufFromInput(qi); if (!S.mode || true) { S.sel = 0; S.userNav = false; } onQueryChanged(); });
  qi.addEventListener('input', () => {
    if (composing) return;
    if (!S.open) { // typed on the idle pill: open the panel with this text
      const v = qi.value; send({ t: 'open' });
      setTimeout(() => { S.qb = { v: v, c: v.length, all: false }; onQueryChanged(); focusInput(); }, 0);
      return;
    }
    if (S.form) return;
    syncBufFromInput(qi); S.sel = 0; S.userNav = false; onQueryChanged();
  });
  const nat = () => { if (S.open && !S.form && !composing) { S.nativeSel = true; syncBufFromInput(qi); renderPill(); } };
  qi.addEventListener('select', nat);
  qi.addEventListener('keyup', e => { if (['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(e.key)) nat(); });
  qi.addEventListener('mouseup', nat);
  qi.addEventListener('mousedown', e => {
    if (e.ctrlKey || e.button !== 0) return;
    if (!S.open) { send({ t: 'open' }); }
  });
  // navigation / command keys typed natively (when WebView2 has keyboard focus)
  qi.addEventListener('keydown', e => {
    const map = { ArrowDown: 40, ArrowUp: 38, ArrowLeft: 37, ArrowRight: 39, Enter: 13, Escape: 27, Tab: 9, Delete: 46, Home: 36, End: 35, PageDown: 34, PageUp: 33, Backspace: 8, ContextMenu: 93 };
    const k = map[e.key];
    if (k == null) {
      if (e.altKey && !e.ctrlKey && /^[1-8]$/.test(e.key)) { e.preventDefault(); onKey(48 + (+e.key) + 0x40000); }
      else if (e.ctrlKey && e.key.toLowerCase() === 'p') { e.preventDefault(); onKey(80 + 0x20000); }
      return;
    }
    // editing keys are handled natively by the input; navigation keys by us
    if (k === 8 || k === 46 || k === 37 || k === 39 || k === 36 || k === 35) {
      if ((k === 37 || k === 39) && (isGridSel() && !S.qb.v)) { e.preventDefault(); spatial(k === 39 ? 'right' : 'left'); return; }
      if (k === 8 && !qi.value && S.mode) { e.preventDefault(); exitMode(); }
      if (k === 46 && !qi.value) { const it = S.items[S.sel]; if (it && it.del) { e.preventDefault(); it.del(); } }
      return;
    }
    e.preventDefault();
    const code = k | (e.shiftKey ? 0x10000 : 0) | (e.ctrlKey ? 0x20000 : 0) | (e.altKey ? 0x40000 : 0);
    onKey(code);
  });
}
function focusInput() {
  const qi = $('#qi'); if (!qi || !S.open) return;
  try { qi.focus({ preventScroll: true }); const n = qi.value.length; qi.setSelectionRange(n, n); } catch (e) { }
}

// ---------------------------------------------------------------- logos
const LOGO_HOSTS = [
  [/^(www\.)?youtube\.com$|^youtu\.be$/, 'youtube'], [/^mail\.google\.com$/, 'gmail'], [/^(www\.)?google\.[a-z.]+$/, 'google'],
  [/(^|\.)wikipedia\.org$/, 'wikipedia'], [/^maps\.google\./, 'googlemaps'], [/^play\.google\.com$/, 'googleplay'], [/^translate\.google\./, 'googletranslate'],
  [/(^|\.)github\.com$/, 'github'], [/(^|\.)whatsapp\.com$/, 'whatsapp'], [/(^|\.)discord\.com$/, 'discord'], [/(^|\.)twitch\.tv$/, 'twitch'],
  [/(^|\.)instagram\.com$/, 'instagram'], [/(^|\.)reddit\.com$/, 'reddit'], [/(^|\.)spotify\.com$/, 'spotify'], [/(^|\.)netflix\.com$/, 'netflix'],
  [/(^|\.)steampowered\.com$|^steamcommunity\.com$/, 'steam'], [/(^|\.)epicgames\.com$/, 'epicgames'], [/^x\.com$|(^|\.)twitter\.com$/, 'x'], [/(^|\.)opera\.com$/, 'operagx']
];
const logoCache = {};
function hostOf(u) { try { return new URL(webUrl(u)).hostname.toLowerCase(); } catch (e) { return ''; } }
function logoLetter(u) {
  const h = hostOf(u || '');
  if (h) return (h.replace(/^www\./, '')[0] || '?').toLocaleUpperCase('tr');
  const s = String(u || '').trim();
  return (s[0] || '?').toLocaleUpperCase('tr');
}
let formLogoT = 0;
function requestFormLogo(t) {
  if (!t) return;
  const u = webUrl(t); const h = hostOf(u); if (!h) return;
  if (logoCache[h]) return;
  clearTimeout(formLogoT);
  formLogoT = setTimeout(() => { logoFor(u); }, 500);
}
function logoPeek(u) {
  const h = hostOf(u); if (!h) return null;
  if (logoCache[h]) return logoCache[h];
  for (const [re, n] of LOGO_HOSTS) if (re.test(h)) return 'logos/' + n + '.svg';
  return null;
}
function logoFor(u) {
  if (!/^https?:\/\//i.test(u || '') && !isUrl(u || '') && !/^[\w-]+(\.[\w-]+)+/.test(u || '')) return null;
  const h = hostOf(u); if (!h) return null;
  if (logoCache[h]) return logoCache[h];
  const r = getA('logo:' + h, () => rpc('logo', { host: h }, 20000), 0);
  if (r) { logoCache[h] = r; return r; }
  for (const [re, n] of LOGO_HOSTS) if (re.test(h)) return 'logos/' + n + '.svg';
  return null;
}
function logoIco(src, fallbackName, tint, sm, letter) {
  const lettr = letter || '?';
  if (!src) return '<div class="ico logo webico letter' + (sm ? ' sm' : '') + '"><span class="let">' + esc(lettr) + '</span></div>';
  return '<div class="ico logo webico' + (sm ? ' sm' : '') + '"><img src="' + esc(src) + '" alt="" onerror="this.replaceWith(Object.assign(document.createElement(\'span\'),{className:\'let\',textContent:\'' + lettr.replace(/'/g, '') + '\'}))"></div>';
}
function backfillLogos() {
  (S.shortcuts || []).forEach(s => { if (s && s.t && (isUrl(s.t) || /^https?:\/\//i.test(s.t))) logoFor(s.t); });
}

// form fields: native inputs
document.addEventListener('input', e => {
  const el = e.target; if (!el.classList || !el.classList.contains('finp') || !S.form) return;
  const i = +el.getAttribute('data-fi'); S.form.bufs[i].v = el.value; S.form.bufs[i].c = el.selectionStart == null ? el.value.length : el.selectionStart; S.form.bufs[i].all = false;
}, true);
document.addEventListener('focusin', e => {
  const el = e.target; if (el.classList && el.classList.contains('finp') && S.form) { const i = +el.getAttribute('data-fi'); if (S.form.f !== i) { S.form.f = i; document.querySelectorAll('.inp').forEach(x => x.classList.toggle('f', +x.getAttribute('data-fi') === i)); } }
});
document.addEventListener('keydown', e => {
  const el = e.target; if (!el.classList || !el.classList.contains('finp') || !S.form) return;
  if (e.key === 'Enter') { e.preventDefault(); formSubmit(); }
  else if (e.key === 'Escape') { e.preventDefault(); S.form = null; render(true); }
  else if (e.key === 'Tab') { e.preventDefault(); const f = S.form; f.bufs[f.f].c = el.selectionStart || 0; f.f = (f.f + (e.shiftKey ? f.fields.length - 1 : 1)) % f.fields.length; render(true); }
}, true);
