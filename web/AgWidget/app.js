(function () {
  'use strict';
  var $ = function (id) { return document.getElementById(id); };
  function post(m) { try { if (window.chrome && chrome.webview) chrome.webview.postMessage(m); } catch (e) {} }
  function esc(s) { return String(s == null ? '' : s).replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); }
  var info = {}, cfg = {}, tab = 'durum';

  // ---------- height reporting
  var lastH = 0;
  function reportH() { var h = Math.ceil($('card').getBoundingClientRect().height); if (h !== lastH) { lastH = h; post('h:' + h); } }
  new ResizeObserver(reportH).observe($('card'));

  // ---------- toast / tip
  var toastT;
  function toast(s, ms) { var t = $('toast'); t.textContent = s; t.classList.add('show'); clearTimeout(toastT); toastT = setTimeout(function () { t.classList.remove('show'); }, ms || 3500); }
  var tipT;
  function showTip(el) {
    var s = el.getAttribute('data-tip') || el.getAttribute('title'); if (!s) return;
    var t = $('tip'); t.textContent = s; t.classList.add('show');
    var r = el.getBoundingClientRect(), cr = $('card').getBoundingClientRect(), th = t.offsetHeight;
    var top = r.top - cr.top - th - 4; if (top < 2) top = r.bottom - cr.top + 4; t.style.top = top + 'px';
  }
  function hideTip() { $('tip').classList.remove('show'); }
  document.querySelectorAll('[data-tip]').forEach(function (el) {
    el.addEventListener('mouseenter', function () { clearTimeout(tipT); tipT = setTimeout(function () { showTip(el); }, 450); });
    el.addEventListener('mouseleave', function () { clearTimeout(tipT); hideTip(); });
  });

  function closeOv() { ['ov-menu', 'ov-login', 'ov-custom', 'ov-confirm', 'ov-name', 'ov-qr', 'ov-tpl', 'ov-wan'].forEach(function (id) { $(id).classList.remove('show'); }); $('gear').classList.remove('on'); $('qr-box').innerHTML = ''; }
  var confirmCb = null;
  function confirmBox(html, cb, yes) { closeOv(); $('confirmt').innerHTML = html; $('cf-yes').textContent = yes || 'Evet'; confirmCb = cb; $('ov-confirm').classList.add('show'); }
  $('cf-no').onclick = function () { closeOv(); confirmCb = null; };
  $('cf-yes').onclick = function () { var c = confirmCb; confirmCb = null; closeOv(); if (c) c(); };

  // ---------- formatting
  function gb(b) { if (b == null || b < 0) return '–'; if (b >= 1e9) return (b / 1e9).toFixed(1).replace('.', ',') + ' GB'; return Math.round(b / 1e6) + ' MB'; }
  function mb(b) { if (b >= 1e9) return (b / 1e9).toFixed(2).replace('.', ',') + ' GB'; if (b >= 1e6) return Math.round(b / 1e6) + ' MB'; return Math.max(0, Math.round(b / 1e3)) + ' KB'; }
  function dur(sec) { sec = Math.max(0, Math.floor(sec)); var d = Math.floor(sec / 86400), h = Math.floor(sec % 86400 / 3600), m = Math.floor(sec % 3600 / 60);
    if (d > 0) return d + 'g ' + h + 's'; if (h > 0) return h + 's ' + m + 'dk'; if (m > 0) return m + 'dk'; return sec + 'sn'; }
  function num(v, d) { return v == null ? '–' : Number(v).toFixed(d).replace('.', ','); }

  // ---------- live
  function live(l) {
    var dot = $('dot'); dot.className = 'dot ' + (l.up ? (l.vpnOn ? 'ok' : 'ok') : 'bad');
    $('conn').textContent = l.up ? ('Bağlı · ' + dur(l.since)) : ('Bağlantı yok · ' + dur(l.since));
    $('dn').textContent = '↓ ' + l.dn; $('up').textContent = '↑ ' + l.upr;
    $('ping').textContent = l.ping >= 0 ? (l.ping + ' ms') : '– ms';
    $('q').innerHTML = 'Kayıp <b>%' + (l.loss == null ? '–' : l.loss) + '</b> · Titreşim <b>' + (l.jitter == null ? '–' : l.jitter + ' ms') + '</b>';
    var p = l.pings || [], n = 60, max = 20; p.forEach(function (v) { if (v > max) max = v; }); max = Math.ceil(max * 1.15);
    var pts = []; for (var i = 0; i < p.length; i++) { var v = p[i] < 0 ? max : p[i]; pts.push((i * 240 / (n - 1)).toFixed(1) + ',' + (40 - v / max * 38).toFixed(1)); }
    $('pgl').setAttribute('points', pts.join(' '));
    $('m-game').classList.toggle('on', !!l.game); $('m-dl').classList.toggle('on', !!l.dl);
  }

  // ---------- info
  function render() {
    var i = info;
    var w = i.wifi || {};
    if (w.wired) $('bars').className.baseVal = 'bars l4';
    else if (w.ssid) $('bars').className.baseVal = 'bars l' + (w.sig >= 75 ? 4 : w.sig >= 50 ? 3 : w.sig >= 25 ? 2 : 1);
    else $('bars').className.baseVal = 'bars';
    renderNets(w);
    var ln = i.line || {};
    if (ln.on) {
      $('line-on').classList.remove('hide'); $('line-off').classList.add('hide');
      $('l-rate').textContent = (ln.down != null ? '↓ ' + num(ln.down / 1000, 1) + ' Mbps  ↑ ' + num(ln.up / 1000, 1) + ' Mbps' : (ln.state || ''));
      $('l-q').textContent = ln.err ? ln.err : ('SNR ' + num(ln.snrD, 1) + ' dB · Zayıflama ' + num(ln.attD, 1) + ' dB' + (ln.uptime ? ' · Modem ' + dur(ln.uptime) : ''));
    } else {
      $('line-on').classList.add('hide'); $('line-off').classList.remove('hide');
      // desteklenmeyen modem: soluk tek satır, tıklanınca giriş açılmaz
      var mn = !!i.modemNone && !ln.err;
      $('line-off').textContent = mn ? 'Modem bilgisi bu modelde alınamıyor' : (ln.err ? ln.err : 'Hat bilgisi için modem girişi yap');
      $('line-off').classList.toggle('link', !mn); $('line-off').classList.toggle('mut', mn);
    }
    $('ext').innerHTML = 'Dış IP <b>' + esc(i.ip || '–') + '</b>' + (i.city ? ' · ' + esc(i.city) : '');
    var u = i.use || {}; $('use').innerHTML = 'Bugün <b>' + gb(u.today) + '</b> · Bu ay <b>' + gb(u.month) + '</b>';
    renderDevs(); renderRooms();
    $('t-autowifi').classList.toggle('on', !!cfg.autoWifi); if (cfg.autoTh) $('aw-th').value = cfg.autoTh; if (cfg.autoGap) $('aw-gap').value = cfg.autoGap;
    $('t-newdev').classList.toggle('on', !!cfg.newDev); $('t-auto').classList.toggle('on', !!cfg.autoGame); $('t-dlshut').classList.toggle('on', !!cfg.dlShut);
    if (cfg.target) $('ptarget').value = cfg.target;
    // tools
    var v = i.vpn || {}; var tv = $('t-vpn');
    tv.classList.toggle('on', v.state === 'Connected'); tv.classList.toggle('busy', v.state === 'Connecting' || !!v.busy);
    $('vpnname').textContent = v.installed ? ('Cloudflare WARP' + (v.state === 'Connected' ? ' · açık' : v.state === 'Connecting' ? ' · bağlanıyor' : '')) : 'WARP kurulu değil';
    $('vpnbadge').classList.toggle('hide', v.state !== 'Connected');
    document.querySelectorAll('#dns button').forEach(function (b) { b.classList.toggle('on', b.getAttribute('data-d') === i.dns); });
    var h = i.hs || {}; $('t-hs').classList.toggle('on', h.state === 'On'); $('t-hs').classList.toggle('busy', h.state === 'InTransition' || !!h.busy);
    $('hsinfo').textContent = h.state === 'On' ? (h.ssid + ' · ' + h.clients + ' cihaz') : (h.cap && h.cap !== 'Enabled' ? 'kullanılamıyor' : '');
    var ml = !!i.modemLogged; $('mreboot').disabled = !ml; $('mreboot').title = ml ? '' : 'Önce modem girişi yap';
    var hn = $('helpnote'); if (!i.helper) { hn.classList.remove('hide'); hn.innerHTML = 'DNS, onarma ve engelleme için bir kez yönetici izni gerekli. <span class="link" id="helpinst">İzin ver</span>'; var hi = $('helpinst'); if (hi) hi.onclick = function () { post('helper:install'); toast('Windows onay penceresinde "Evet"e bas.'); }; } else hn.classList.add('hide');
    $('lg-forget').classList.toggle('hide', !i.modemSaved);
    renderApps(); renderHist();
  }
  function sc(v) { return v >= 60 ? 's-good' : v >= 35 ? 's-mid' : 's-bad'; }
  var wifiIco = '<svg class="ico14" viewBox="0 0 24 24"><path d="M2.5 9a14 14 0 0 1 19 0M5.5 12.3a9.5 9.5 0 0 1 13 0M8.6 15.5a5 5 0 0 1 6.8 0"/></svg>';
  function renderNets(w) {
    var n = info.nets || [], sw = info.switching || '', h = '';
    if (w.wired) h += '<div class="net">' + wifiIco + '<span class="nm"><b>Kablolu bağlantı</b><span class="ns">' + esc(w.name || '') + '</span></span></div>';
    n.forEach(function (x, k) {
      var sub = x.cur ? [w.band || '', w.ch ? 'Kanal ' + w.ch : ''].filter(Boolean).join(' · ') : (x.bands || '');
      var btn = x.cur ? '' : '<button class="mini go" data-k="' + k + '"' + (sw ? ' disabled' : '') + ' title="Bu ağa bağlan">' + (sw === x.ssid ? '…' : 'Geç') + '</button>';
      h += '<div class="net">' + wifiIco + '<span class="nm"><b>' + esc(x.ssid) + (x.cur ? '<span class="badge">Bağlı</span>' : '') + '</b><span class="ns">' + esc(x.label) + (sub ? ' · ' + esc(sub) : '') + '</span></span>' +
        '<span class="pct ' + (x.sig >= 0 ? sc(x.sig) : '') + '">' + (x.sig >= 0 ? '%' + x.sig : '–') + '</span>' + btn + '</div>';
    });
    if (!n.length && !w.wired) h = '<div class="note">' + (w.ssid ? esc(w.ssid) + ' · %' + w.sig : 'Wi-Fi bağlantısı yok') + '</div>';
    $('nets').innerHTML = h;
    $('qrbtns').innerHTML = (n.length ? n : []).map(function (x, k) { return '<button class="mini" data-k="' + k + '" title="' + esc(x.ssid) + ' şifresini QR kod olarak göster">' + esc(x.label) + ' QR</button>'; }).join('');
  }
  $('nets').addEventListener('click', function (e) {
    var b = e.target.closest('button'); if (!b || b.disabled) return; var x = (info.nets || [])[+b.getAttribute('data-k')]; if (!x) return;
    confirmBox('<b>' + esc(x.ssid) + '</b> ağına geçilsin mi? Bağlantı birkaç saniye kesilir.', function () { b.textContent = '…'; post('net:connect:' + x.ssid); }, 'Geç');
  });
  $('qrbtns').addEventListener('click', function (e) { var b = e.target.closest('button'); if (!b) return; var x = (info.nets || [])[+b.getAttribute('data-k')]; if (x) post('qr:' + x.ssid); });
  function showQr(q) {
    closeOv();
    try { var qr = qrcode(0, 'M'); qrcode.stringToBytes = qrcode.stringToBytesFuncs['UTF-8']; qr.addData(q.data, 'Byte'); qr.make(); $('qr-box').innerHTML = qr.createSvgTag({ cellSize: 4, margin: 0, scalable: true }); }
    catch (err) { $('qr-box').innerHTML = '<div class="note">QR oluşturulamadı</div>'; }
    q.data = null; $('qr-ssid').textContent = q.ssid; $('ov-qr').classList.add('show');
  }
  $('qr-x').onclick = function () { closeOv(); };
  function rate(b) { if (b == null) return ''; var m = b / 1e6; return '↕ ' + (m >= 1 ? m.toFixed(1).replace('.', ',') + ' Mb/s' : Math.round(b / 1e3) + ' Kb/s'); }
  function renderDevs() {
    var d = info.devs || [], t = info.tpl || {}; $('devt').textContent = 'Cihazlar (' + d.length + ')';
    var anyBehind = false, ml = !!info.modemLogged, tok = t.state === 'ok';
    $('devs').innerHTML = d.map(function (x, k) {
      if (x.net && x.net !== 'Modem' && !x.self) anyBehind = true;
      var cutT = x.cut ? 'Aç' : 'Kes', dis = !(x.canCut || x.cut);
      var why = x.self ? 'Bu bilgisayar' : x.modem ? 'Modemin kendisi' : x.router ? 'Router kesilirse bu bilgisayar da kesilir' : (x.net !== 'Modem' ? 'Router arkasındaki cihaz modemden tek tek kesilemez' : (!ml ? 'Önce modem girişi yap' : ''));
      var lim = x.limit || 0, hdis = !x.canLimit || !!t.busy;
      var hwhy = t.ap ? 'Router erişim noktası modunda, hız sınırı yok' : x.router ? 'Routerın kendisi' : x.modem || x.net === 'Modem' ? 'Modemdeki cihazlara hız sınırı konamaz' : (!t.saved ? 'Önce Router girişi yap (⚙)' : !tok ? 'Router oturumu yok' : '');
      return '<div class="dv' + (x.isNew ? ' new' : '') + (x.cut ? ' cut' : '') + '"><span class="dl"><span class="l1"><span class="dn2">' + esc(x.n) + (x.cut ? ' · kesik' : '') + '</span>' + (x.rate != null ? '<span class="spd">' + rate(x.rate) + '</span>' : '') + '</span><span class="dsub">' + esc(x.ip) + (x.v ? ' · ' + esc(x.v) : '') + (x.net ? ' · ' + esc(x.net) : '') + '</span></span>' +
        (x.mac ? '<button class="pen" data-k="' + k + '" data-a="nm" title="İsim ver">✎</button>' : '<span class="pen"></span>') +
        '<button class="mini' + (x.cut ? ' on' : '') + '" data-k="' + k + '" data-a="cut"' + (dis ? ' disabled title="' + esc(why) + '"' : ' title="Bu cihazın internetini modemden ' + (x.cut ? 'aç' : 'kes') + '"') + '>' + cutT + '</button>' +
        (t.ap ? '' : '<button class="mini hz' + (lim ? ' lim' : '') + '" data-k="' + k + '" data-a="hz"' + (hdis ? ' disabled title="' + esc(hwhy) + '"' : ' title="Hız sınırı: Sınırsız → 5 → 2 → 1 Mbit (Router)"') + '>' + (lim > 0 ? (lim / 1000) + ' Mb' : lim < 0 ? 'Sınırlı' : 'Hız') + '</button>') + '</div>';
    }).join('') || '<div class="note">Taranıyor…</div>';
    $('devnote').textContent = !ml ? 'Kes için modem girişi gerekli (⚙ → Modem girişi).' : (anyBehind ? 'Router arkasındaki cihazlar modemden tek tek kesilemez.' : '');
    $('devnote').classList.toggle('hide', !$('devnote').textContent);
    var tn = '';
    if (t.ap) tn = 'Router erişim noktası modunda: cihazlar modemde görünür, Kes hepsinde çalışır. Hız sınırı bu modda yok.';
    else if (!t.saved) tn = 'Hız göstergesi ve sınırı için ⚙ → Router girişi.';
    else if (t.state === 'bad') tn = 'Router şifresi reddedildi, otomatik denemiyorum. ⚙ → Router girişi.';
    else if (t.state === 'busy') tn = 'Router\'a başka oturum açık (tarayıcıdaki Router sayfası?). Kapatınca kendiliğinden bağlanır.';
    else if (t.state === 'paused') tn = 'Router sayfası için oturum duraklatıldı.';
    else if (t.state === 'wait' && t.err) tn = 'Router: ' + t.err;
    else if (t.state === 'ok' && t.statsOff) tn = 'Router istatistiği kapalı, hızlar görünmez. <span class="link" id="statson">Aç</span>';
    else if (t.state === 'ok') tn = 'Hız sınırı yalnızca Router\'daki cihazlara konur. Hız = birleşik indirme+yükleme.';
    $('tplnote').innerHTML = tn; $('tplnote').classList.toggle('hide', !tn);
    var so = $('statson'); if (so) so.onclick = function () { post('tpl:statson'); };
    var g = t.guest; $('gst').classList.toggle('hide', !(g && tok) || !!t.ap); if (g) { var gl = g.limit || 0; $('gst-b').textContent = gl > 0 ? 'Hız ' + (gl / 1000) + ' Mb' : 'Hız'; $('gst-b').className = 'mini' + (gl > 0 ? ' lim' : ''); }
  }
  $('gst-b').onclick = function () { var g = (info.tpl || {}).guest || {}, l = g.limit || 0, nx = !l ? 5000 : l === 5000 ? 2000 : l === 2000 ? 1000 : 0; confirmBox('Misafir ağı hız sınırı ' + (nx ? (nx / 1000) + ' Mbit' : 'kalksın') + ' olsun mu? Router\'ın misafir ayarı yeniden kaydedilir.', function () { post('tpl:guest:' + nx); }, 'Uygula'); };
  var nmMac = '';
  $('devs').addEventListener('click', function (e) {
    var b = e.target.closest('button'); if (!b || b.disabled) return; var x = (info.devs || [])[+b.getAttribute('data-k')]; if (!x) return;
    if (b.getAttribute('data-a') === 'nm') { closeOv(); nmMac = x.mac; $('nm-info').textContent = (x.orig || x.n) + ' · ' + x.mac; $('nm-in').value = x.custom ? x.n : ''; $('nm-in').placeholder = x.orig || x.n; $('ov-name').classList.add('show'); post('focus:1'); setTimeout(function () { $('nm-in').focus(); }, 80); }
    else if (b.getAttribute('data-a') === 'hz') {
      var l = x.limit || 0, nx = l <= 0 ? (l === 0 ? 5000 : 0) : l === 5000 ? 2000 : l === 2000 ? 1000 : 0;
      var go = function () { b.textContent = '…'; post('tpl:limit:' + x.mac + '|' + nx); };
      if (x.self && nx > 0) confirmBox('<b>Bu bilgisayarın</b> hızı ' + (nx / 1000) + ' Mbit ile sınırlanacak. Emin misin?', go, 'Sınırla'); else go();
    }
    else if (x.cut) { b.textContent = '…'; post('dev:uncut:' + x.mac); }
    else confirmBox('<b>' + esc(x.n) + '</b> cihazının interneti modemden kesilsin mi? (Tekrar "Aç" ile geri açılır.)', function () { b.textContent = '…'; post('dev:cut:' + x.mac); }, 'Kes');
  });
  $('nm-x').onclick = function () { closeOv(); post('focus:0'); };
  $('nm-ok').onclick = function () { post('dev:name:' + nmMac + '|' + $('nm-in').value.trim()); closeOv(); post('focus:0'); };
  $('nm-reset').onclick = function () { post('dev:name:' + nmMac + '|'); closeOv(); post('focus:0'); };
  $('nm-in').addEventListener('keydown', function (e) { if (e.key === 'Enter') $('nm-ok').click(); else if (e.key === 'Escape') $('nm-x').click(); });
  function renderRooms() {
    var r = info.rooms || [];
    $('rooms').innerHTML = r.map(function (x, k) {
      var v = x.v || {}, keys = Object.keys(v), best = null; keys.forEach(function (kk) { if (best === null || v[kk] > v[best]) best = kk; });
      return '<div class="rm" title="' + esc(x.t || '') + '"><span class="rn">' + esc(x.n) + '</span><span class="rv">' + keys.map(function (kk) { var t = esc(kk) + ' <span class="' + sc(v[kk]) + '">%' + v[kk] + '</span>'; return kk === best && keys.length > 1 ? '<b>' + t + '</b>' : t; }).join('') + '</span><button class="x" data-k="' + k + '" title="Sil">✕</button></div>';
    }).join('') || '<div class="note small">Odaya git, adını yaz, Ölç\'e bas. Hangi ağın orada daha iyi çektiği görünür.</div>';
  }
  $('rooms').addEventListener('click', function (e) { var b = e.target.closest('button'); if (!b) return; var x = (info.rooms || [])[+b.getAttribute('data-k')]; if (x) post('room:del:' + x.n); });
  var roomFocus = false;
  $('room-name').addEventListener('mousedown', function () { if (!roomFocus) { roomFocus = true; post('focus:1'); var el = this; setTimeout(function () { el.focus(); }, 80); } });
  function roomDone() { if (roomFocus) { roomFocus = false; $('room-name').blur(); post('focus:0'); } }
  $('room-go').onclick = function () { var n = $('room-name').value.trim(); if (!n) { toast('Önce oda adını yaz.'); return; } post('room:measure:' + n); $('room-name').value = ''; roomDone(); };
  $('room-name').addEventListener('keydown', function (e) { if (e.key === 'Enter') $('room-go').click(); else if (e.key === 'Escape') roomDone(); });
  $('t-autowifi').onclick = function () { cfg.autoWifi = !cfg.autoWifi; post('toggle:autowifi:' + (cfg.autoWifi ? 1 : 0)); render(); };
  $('aw-th').onchange = function () { cfg.autoTh = +this.value; post('autowifi:th:' + this.value); };
  $('aw-gap').onchange = function () { cfg.autoGap = +this.value; post('autowifi:gap:' + this.value); };
  var apps = [], hist = { outs: [], tests: [] };
  var NOTE_EDGE = 'Kapatma: Edge çekirdeği (WebView2) widget\'ların ve birçok uygulamanın internetini kullanır';
  var NOTE_PROT = 'Korunuyor: widget\'lar bunu kullanır';
  function exeName(path) { return String(path || '').replace(/\//g, '\\').split('\\').pop().toLowerCase(); }
  function isEdgeApp(a) { return exeName(a && a.path) === 'msedge.exe'; }
  function appHint(a) { return (a && a.prot) ? NOTE_PROT : (isEdgeApp(a) ? NOTE_EDGE : ''); }
  function renderApps() {
    var el = $('apps');
    if (!apps.length) { el.innerHTML = '<div class="note">' + (appsLoaded ? 'Bugün kayıt yok.' : 'Yükleniyor…') + '</div>'; }
    else el.innerHTML = apps.map(function (a, k) {
      var blk = a.blocked, lim = a.limit || 0, can = !!a.path && !!info.helper && !a.prot;
      var hint = appHint(a);
      var tip = hint || 'İnternet erişimini engelle / aç';
      return '<div class="ap' + (hint ? ' noted' : '') + '"><span class="an" title="' + esc((a.path || a.id || '') + (hint ? '\n' + hint : '')) + '">' + esc(a.name) + (hint ? '<span class="hint">' + esc(hint) + '</span>' : '') + '</span><span class="av">' + mb(a.r + a.s) + '</span>' +
        '<button class="mini' + (blk ? ' on' : '') + '" data-k="' + k + '" data-a="blk"' + (can ? '' : ' disabled') + ' title="' + esc(tip) + '">' + (blk ? 'Engelli' : 'Engelle') + '</button>' +
        '<button class="mini' + (lim ? ' lim' : '') + '" data-k="' + k + '" data-a="lim"' + (can ? '' : ' disabled') + ' title="' + esc(a.prot ? tip : 'Gönderme hızı sınırı: Sınırsız → 5 Mbit → 1 Mbit') + '">' + (lim ? (lim / 1000) + ' Mb' : 'Hız') + '</button></div>';
    }).join('');
    $('appclear').classList.toggle('hide', !(info.rules > 0));
  }
  var appsLoaded = false;
  $('apps').addEventListener('click', function (e) {
    var b = e.target.closest('button'); if (!b || b.disabled) return; var a = apps[+b.getAttribute('data-k')]; if (!a) return;
    if (b.getAttribute('data-a') === 'blk') {
      if (a.blocked) { post('app:unblock:' + a.path); b.textContent = '…'; }
      else confirmBox('<b>' + esc(a.name) + '</b> internete bağlanamasın mı?' + (isEdgeApp(a) ? '<div class="sub center" style="margin-top:8px">' + esc(NOTE_EDGE) + '</div>' : ''), function () { post('app:block:' + a.path); b.textContent = '…'; }, 'Engelle');
    } else { var nx = !a.limit ? 5000 : a.limit === 5000 ? 1000 : 0; post('app:limit:' + nx + ':' + a.path); b.textContent = '…'; }
  });
  function renderHist() {
    $('outs').innerHTML = (hist.outs || []).map(function (o) { return '<div><span>' + esc(o.t) + '</span><span>' + (o.d != null ? dur(o.d) : 'sürüyor') + '</span></div>'; }).join('') || '<div><span class="mut">Kesinti yok</span><span></span></div>';
    $('tests').innerHTML = (hist.tests || []).map(function (o) { return '<div><span>' + esc(o.t) + '</span><span>↓ ' + num(o.d, 1) + ' ↑ ' + num(o.u, 1) + ' Mbps · ' + o.p + ' ms</span></div>'; }).join('') || '<div><span class="mut">Henüz test yok</span><span></span></div>';
  }

  // ---------- messages from host
  window.chrome && chrome.webview && chrome.webview.addEventListener('message', function (e) {
    var m = e.data; if (typeof m !== 'string') return;
    var i = m.indexOf(':'), k = m.substring(0, i), v = m.substring(i + 1);
    try {
      if (k === 'live') live(JSON.parse(v));
      else if (k === 'info') { info = JSON.parse(v); render(); }
      else if (k === 'cfg') { cfg = JSON.parse(v); $('card').classList.toggle('open', !!cfg.expanded); setTab(cfg.tab || 'durum', true); render(); }
      else if (k === 'apps') { apps = JSON.parse(v); appsLoaded = true; renderApps(); }
      else if (k === 'hist') { hist = JSON.parse(v); renderHist(); }
      else if (k === 'toast') toast(v, 4500);
      else if (k === 'busy') { var o = JSON.parse(v); var el = $(o.id); if (el) el.classList.toggle('busy', !!o.on); }
      else if (k === 'speed') { $('speedres').textContent = v; }
      else if (k === 'login') { var r = JSON.parse(v); var lm = $('lg-msg'); lm.textContent = r.msg; lm.className = 'sub center ' + (r.ok ? 'ok' : 'err'); $('lg-save').classList.remove('busy'); if (r.ok) setTimeout(function () { closeOv(); post('focus:0'); }, 1200); }
      else if (k === 'loginform') { var f = JSON.parse(v); $('lg-user').value = f.user || 'admin'; $('lg-host').value = f.host || ''; $('lg-pass').value = ''; $('lg-pass').placeholder = f.saved ? '(kayıtlı, değiştirmek için yaz)' : ''; }
      else if (k === 'alert') { var a = JSON.parse(v); if (!a.text) { $('alert').classList.remove('show'); return; } $('alertt').textContent = a.text; $('alert-btn').textContent = a.btn || 'Tamam'; $('alert-btn').onclick = function () { post('alert:' + (a.act || 'close')); $('alert').classList.remove('show'); }; $('alert').classList.add('show'); }
      else if (k === 'edit') setEdit(v === '1', true);
      else if (k === 'qr') showQr(JSON.parse(v));
      else if (k === 'tplform') { var f = JSON.parse(v); $('tp-user').value = f.user || 'admin'; $('tp-host').value = f.host || '192.168.0.1'; $('tp-pass').value = ''; $('tp-pass').placeholder = f.saved && !f.bad ? '(kayıtlı, değiştirmek için yaz)' : ''; $('tp-forget').classList.toggle('hide', !f.saved); if (f.bad) { $('tp-msg').textContent = 'Kayıtlı şifre reddedildi. Yeni şifreyi yaz.'; $('tp-msg').className = 'sub center err'; } }
      else if (k === 'tpllogin') { var r = JSON.parse(v); $('tp-msg').textContent = r.msg; $('tp-msg').className = 'sub center ' + (r.ok ? 'ok' : 'err'); $('tp-save').classList.remove('busy'); if (r.ok) setTimeout(function () { closeOv(); post('focus:0'); }, 1500); }
      else if (k === 'tpl') { if (v === 'askwan') { closeOv(); $('ov-wan').classList.add('show'); post('focus:1'); setTimeout(function () { $('wan-d').focus(); }, 80); } }
    } catch (err) { }
  });

  // ---------- controls
  $('m-game').onclick = function () { post('mode:game'); this.classList.add('busy'); var b = this; setTimeout(function () { b.classList.remove('busy'); }, 2500); };
  $('m-dl').onclick = function () { post('mode:dl'); this.classList.add('busy'); var b = this; setTimeout(function () { b.classList.remove('busy'); }, 2500); };
  $('chev').onclick = function () { cfg.expanded = !$('card').classList.contains('open'); $('card').classList.toggle('open', cfg.expanded); closeOv(); hideTip(); post('drawer:' + (cfg.expanded ? 1 : 0)); };
  function setTab(t, quiet) {
    tab = t; document.querySelectorAll('#tabs button').forEach(function (b) { b.classList.toggle('on', b.getAttribute('data-t') === t); });
    ['durum', 'dev', 'apps', 'tools', 'hist'].forEach(function (x) { $('p-' + x).classList.toggle('hide', x !== t); });
    if (!quiet) post('tab:' + t);
  }
  document.querySelectorAll('#tabs button').forEach(function (b) { b.onclick = function () { setTab(b.getAttribute('data-t')); }; });
  $('line-off').onclick = function () { if (this.classList.contains('link')) openLogin(); };
  $('ptarget').onchange = function () { var v = this.value; if (v === 'custom') { closeOv(); $('cu-host').value = cfg.customHost || ''; $('ov-custom').classList.add('show'); post('focus:1'); setTimeout(function () { $('cu-host').focus(); }, 80); } else post('target:' + v); };
  $('cu-x').onclick = function () { closeOv(); post('focus:0'); $('ptarget').value = cfg.target || 'google'; };
  $('cu-ok').onclick = function () { var h = $('cu-host').value.trim(); if (!h) return; post('target:custom:' + h); closeOv(); post('focus:0'); };
  $('devscan').onclick = function () { post('devscan'); toast('Ağ taranıyor…'); };
  $('t-newdev').onclick = function () { cfg.newDev = !cfg.newDev; post('toggle:newdev:' + (cfg.newDev ? 1 : 0)); render(); };
  $('t-auto').onclick = function () { cfg.autoGame = !cfg.autoGame; post('toggle:auto:' + (cfg.autoGame ? 1 : 0)); render(); };
  $('t-dlshut').onclick = function () { cfg.dlShut = !cfg.dlShut; post('toggle:dlshut:' + (cfg.dlShut ? 1 : 0)); render(); };
  $('apprefresh').onclick = function () { post('apps:refresh'); };
  $('appclear').onclick = function () { confirmBox('Widget\'ın koyduğu tüm engeller ve hız sınırları kaldırılsın mı?', function () { post('app:clear'); }); };
  $('t-vpn').onclick = function () { var v = info.vpn || {}; if (!v.installed) { toast('Cloudflare WARP kurulu değil. Kurulum dosyasını yeniden çalıştır.'); return; } this.classList.add('busy'); post('vpn:' + (v.state === 'Connected' ? 'off' : 'on')); };
  document.querySelectorAll('#dns button').forEach(function (b) { b.onclick = function () { if (!info.helper) { toast('Önce yönetici izni gerekli (aşağıdaki "İzin ver").'); return; } $('dns').classList.add('busy'); post('dns:' + b.getAttribute('data-d')); setTimeout(function () { $('dns').classList.remove('busy'); }, 6000); }; });
  $('repair').onclick = function () { this.classList.add('busy'); post('repair'); toast('Bağlantı onarılıyor: DNS önbelleği temizleniyor, IP yenileniyor…', 6000); };
  $('speed').onclick = function () { if (this.classList.contains('busy')) return; this.classList.add('busy'); $('speedres').textContent = 'Test sürüyor… (~20 sn)'; post('speedtest'); };
  $('t-hs').onclick = function () { var h = info.hs || {}; if (h.cap && h.cap !== 'Enabled') { toast('Mobil hotspot bu bağlantıda kullanılamıyor.'); return; } this.classList.add('busy'); post('hotspot:' + (h.state === 'On' ? 'off' : 'on')); };
  $('mui').onclick = function () { post('modem:ui'); };
  $('mreboot').onclick = function () { if (this.disabled) return; confirmBox('Modem yeniden başlatılsın mı? İnternet 2–3 dakika kesilir.', function () { post('modem:reboot'); }, 'Yeniden başlat'); };

  // gear menu + login
  $('gear').onclick = function (e) { e.stopPropagation(); var open = $('ov-menu').classList.contains('show'); closeOv(); if (!open) { $('ov-menu').classList.add('show'); this.classList.add('on'); } };
  $('mi-modem').onclick = function () { openLogin(); };
  $('mi-edit').onclick = function () { closeOv(); setEdit(true); };
  function openLogin() { closeOv(); post('modem:form'); $('lg-msg').textContent = 'Şifre bu bilgisayarda şifreli saklanır.'; $('lg-msg').className = 'sub center'; $('ov-login').classList.add('show'); $('gear').classList.add('on'); setTimeout(function () { $('lg-pass').focus(); }, 80); post('focus:1'); }
  $('login-x').onclick = function () { closeOv(); post('focus:0'); };
  $('lg-eye').onclick = function () { var p = $('lg-pass'); p.type = p.type === 'password' ? 'text' : 'password'; };
  $('lg-save').onclick = function () {
    var o = { user: $('lg-user').value.trim(), pass: $('lg-pass').value, host: $('lg-host').value.trim() };
    if (!o.user) { $('lg-msg').textContent = 'Kullanıcı adı boş olamaz.'; $('lg-msg').className = 'sub center err'; return; }
    this.classList.add('busy'); $('lg-msg').textContent = 'Modeme bağlanılıyor…'; $('lg-msg').className = 'sub center';
    post('modem:login:' + JSON.stringify(o)); $('lg-pass').value = '';
  };
  $('lg-pass').addEventListener('keydown', function (e) { if (e.key === 'Enter') $('lg-save').click(); });
  $('lg-forget').onclick = function () { confirmBox('Kayıtlı modem girişi silinsin mi?', function () { post('modem:forget'); }); };
  function openTpl() { closeOv(); post('tpl:form'); $('tp-msg').textContent = 'Şifre bu bilgisayarda şifreli saklanır.'; $('tp-msg').className = 'sub center'; $('ov-tpl').classList.add('show'); $('gear').classList.add('on'); setTimeout(function () { $('tp-pass').focus(); }, 80); post('focus:1'); }
  $('mi-tpl').onclick = openTpl;
  $('tpl-x').onclick = function () { closeOv(); post('focus:0'); };
  $('tp-eye').onclick = function () { var p = $('tp-pass'); p.type = p.type === 'password' ? 'text' : 'password'; };
  $('tp-save').onclick = function () {
    if (this.classList.contains('busy')) return;
    var o = { user: $('tp-user').value.trim(), pass: $('tp-pass').value, host: $('tp-host').value.trim() };
    if (!o.user) { $('tp-msg').textContent = 'Kullanıcı adı boş olamaz.'; $('tp-msg').className = 'sub center err'; return; }
    this.classList.add('busy'); $('tp-msg').textContent = 'Router\'a tek deneme yapılıyor…'; $('tp-msg').className = 'sub center';
    post('tpl:login:' + JSON.stringify(o)); $('tp-pass').value = '';
  };
  $('tp-pass').addEventListener('keydown', function (e) { if (e.key === 'Enter') $('tp-save').click(); });
  $('tp-ui').onclick = function () { post('tpl:ui'); closeOv(); post('focus:0'); };
  $('tp-forget').onclick = function () { confirmBox('Kayıtlı Router girişi ve widget\'ın koyduğu hız kayıtları silinsin mi? (Router\'daki kurallar kalır.)', function () { post('tpl:forget'); }); };
  $('wan-x').onclick = function () { closeOv(); post('focus:0'); };
  $('wan-ok').onclick = function () { var d = parseInt($('wan-d').value, 10), u = parseInt($('wan-u').value, 10); if (!(d > 0 && u > 0)) { toast('İki sayı yaz (Mbit).'); return; } post('tpl:wan:' + d + '|' + u); closeOv(); post('focus:0'); };
  $('alert-x').onclick = function () { $('alert').classList.remove('show'); post('alert:close'); };
  document.addEventListener('mousedown', function (e) {
    if (roomFocus && !e.target.closest('.roomin')) roomDone();
    if (!e.target.closest('.ov') && !e.target.closest('#gear') && !e.target.closest('select')) { if ($('ov-login').classList.contains('show') || $('ov-custom').classList.contains('show') || $('ov-name').classList.contains('show') || $('ov-tpl').classList.contains('show') || $('ov-wan').classList.contains('show')) post('focus:0'); closeOv(); }
  });

  // ---------- edit mode
  function setEdit(on, quiet) { $('edit').classList.toggle('on', on); if (!quiet) post(on ? 'edit:on' : 'edit:off'); }
  $('edone').onclick = function (e) { e.stopPropagation(); setEdit(false); };
  $('edit').addEventListener('mousedown', function (e) { if (e.target.id === 'edone') return; var g = e.target.getAttribute('data-g'); post('grab:' + (g || 'move')); e.preventDefault(); });

  // ---------- test hook: report UI state
  window.__ui = function () {
    var o = { open: $('card').classList.contains('open'), tab: tab, conn: $('conn').textContent, net: $('dn').textContent + ' ' + $('up').textContent + ' ' + $('ping').textContent,
      q: $('q').textContent, ext: $('ext').textContent, use: $('use').textContent, nets: $('nets').innerText, autowifi: $('t-autowifi').classList.contains('on') + ' th=' + $('aw-th').value + ' gap=' + $('aw-gap').value, rooms: $('rooms').innerText, qrbtns: $('qrbtns').innerText, devnote: $('devnote').textContent,
      tpl: $('tplnote').innerText + ' | ov=' + $('ov-tpl').classList.contains('show') + ' tpmsg=' + $('tp-msg').textContent + ' | hz=' + [].map.call(document.querySelectorAll('#devs [data-a=hz]'), function (b) { return b.textContent + (b.disabled ? '(off:' + (b.title || '') + ')' : '(on)'); }).join(';') + ' gst=' + !$('gst').classList.contains('hide'),
      qr: $('ov-qr').classList.contains('show') ? ($('qr-ssid').textContent + ' svg=' + !!$('qr-box').querySelector('svg') + ' n=' + $('qr-box').querySelectorAll('rect,path').length) : '',
      line: $('line').innerText, devt: $('devt').textContent, devs: $('devs').innerText, apps: $('apps').innerText, vpn: $('vpnname').textContent + ' on=' + $('t-vpn').classList.contains('on'),
      dns: (document.querySelector('#dns .on') || {}).textContent, hs: $('hsinfo').textContent + ' on=' + $('t-hs').classList.contains('on'), speed: $('speedres').textContent,
      hist: $('p-hist').innerText, toast: $('toast').classList.contains('show') ? $('toast').textContent : '', help: $('helpnote').classList.contains('hide') ? '' : $('helpnote').innerText, game: $('m-game').classList.contains('on'), dl: $('m-dl').classList.contains('on'),
      login: $('ov-login').classList.contains('show') ? $('lg-msg').textContent : '', w: innerWidth, h: Math.ceil($('card').getBoundingClientRect().height) };
    post('ui:' + JSON.stringify(o));
  };
  post('ready');
})();
